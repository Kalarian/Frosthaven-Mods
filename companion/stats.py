"""The Stats tab's data: the mod's battle records (FrosthavenMods\\stats\\runs\\<campaign>\\*.json.gz, one per finished
scenario, and live-<campaign>.json.gz during one), each boiled down to a compact summary the page charts.

A record holds the game's own per-scenario event lists for every character, the summon pool and the monsters (see
plugins/FrosthavenMods/src/StatsExport.cs). Only finished scenarios are ever recorded (wins, losses, resigns; never
restarts), so every file here counts. Summaries are cached by file (path, size, time), so the page stays quick as a
campaign grows. Names (classes, monsters, ability cards, scenarios) come from the game's own Base.ruleset.
"""
import bisect
import datetime as dt
import glob
import gzip
import io
import json
import os
import re
import threading
import zipfile
from collections import Counter, defaultdict
from pathlib import Path

import fh_ruleset
import game
import scenario_map

# conditions, as the game names the abilities that apply them: buffs help their target, debuffs hurt it
BUFFS = ("Bless", "Strengthen", "Invisible", "Regenerate", "Ward", "Safeguard", "Shield", "Retaliate")
DEBUFFS = ("Poison", "Wound", "Muddle", "Immobilize", "Disarm", "Stun", "Curse", "Brittle", "Bane", "Impair",
           "Infect", "Rupture")
CONDITIONS = BUFFS + DEBUFFS

NULL_X2_WORTH = 3       # what a null (and a x2) is worth in modifier points: about a typical attack's damage

# the engine's actor types (ScenarioRuleLibrary CActor.EType: Player, Enemy, HeroSummon, Ally, Enemy2, Neutral,
# Unknown). Enemy and Enemy2 are two monster factions (Algox Offensive: the Algox and the hounds/priests, who also fight
# each other); Neutral monsters are hostile too. Ally = a scenario's own allies (City Guards, an escort). A hero's
# companion summon (the Wildfury's bear) and a controlled monster can carry type Player: who it is decides, not the type.
MONSTER_TYPES = ("Enemy", "Enemy2", "Neutral", "Unknown")
FRIENDLY_TYPES = ("Player", "HeroSummon")
# fields a newer export may put on a row done by a monster a hero controls (StatsExport: credited to the controller)
CONTROLLER_FIELDS = ("ControlledBy", "ControlledByClassID", "ControllerClassID", "Controller")

_lock = threading.Lock()
_cache = {}             # path -> (key, summary)
_names = {"key": None}


# ---- names from the game's data

def _humanize(s):
    return re.sub(r"(?<=[a-z])(?=[A-Z])|(?<=[A-Za-z])(?=\d)", " ", s or "").strip()


def class_name(cid):
    """'BannerSpearID' -> 'Banner Spear', 'AlgoxGuardEliteID' -> 'Algox Guard (elite)'."""
    s = (cid or "").removesuffix("ID")
    elite = s.endswith("Elite")
    s = _humanize(s.removesuffix("Elite"))
    s = re.sub(r"\s*S\s*0*(\d+)$", "", s)          # "CityGuardS01" (a scenario's own variant) -> "City Guard"
    return s + (" (elite)" if elite else "")


def names():
    """{'cards': {id: {'name', 'class', 'init'}}, 'scen': {number: name}, 'classes': {id: {'name', 'edition'}},
    'summons': {id: name}} from Base.ruleset (and the content packs' strings), re-read when it changes."""
    ruleset = game.ruleset_path()
    key = (ruleset, os.path.getmtime(ruleset)) if ruleset and os.path.exists(ruleset) else None
    with _lock:
        if _names["key"] == key and key is not None:
            return _names
        cards, scen, locs = {}, {}, {}
        if key:
            for e in fh_ruleset.read_ruleset(Path(ruleset).read_bytes()):
                kind = fh_ruleset.PARSER_TYPES.get(e["parser"])
                if kind not in ("AbilityCard", "FHScenario", "Character", "HeroSummon") or e["binary"]:
                    continue
                if kind in ("Character", "HeroSummon"):
                    text = e["data"].decode("utf-8-sig", "replace")
                    m_id = re.search(r"^ID:[ \t]*(\w+)", text, re.M)
                    m_loc = re.search(r"^LocKey:[ \t]*(\S+)", text, re.M)
                    if m_id:
                        locs[(kind, m_id.group(1))] = m_loc.group(1) if m_loc else ""
                    continue
                text = e["data"].decode("utf-8-sig", "replace")
                head = dict(re.findall(r"^(\w+):[ \t]*(.*?)\s*$", text, re.M))
                if kind == "AbilityCard" and head.get("ID", "").isdigit():
                    prefab = head.get("Prefab", "")
                    nm = _humanize(prefab.split("_", 2)[2]) if prefab.count("_") >= 2 else head.get("Name", "")
                    cards[int(head["ID"])] = {"name": nm, "class": head.get("Character", ""),
                                              "init": int(head["Initiative"]) if head.get("Initiative", "").isdigit() else None}
                elif kind == "FHScenario" and head.get("ID", "").isdigit():
                    scen[int(head["ID"])] = head.get("Name") or re.sub(r"^FS_\d+_", "", head.get("LevelID", "")).replace("_", " ")
        # cards of an installed content pack (the Gloomhaven classes) have no prefab and name their card by a text key
        # ("$ABILITY_CARD_EyeforanEye$") that the pack's own strings.tsv answers, not the game's text (the stats
        # page showed the raw keys, 2026-10-27)
        pack, edition_of = _pack_strings(ruleset)
        for c in cards.values():
            m = re.fullmatch(r"\$([^$]+)\$", c["name"] or "")
            if m:
                k = m.group(1)
                c["name"] = pack.get(k) or _humanize(re.sub(r"^ABILITY_CARD_", "", k))
        # classes and summons: a pack's own LocKey ('$Elementalist2$', '$GH2E_SUMMON_WildfuryBear$') is answered by its
        # strings.tsv ('Elementalist', 'Bear'); Frosthaven's own keys need the game's text, so they keep the ID's words
        classes, summons = {}, {}
        for (kind, cid), loc in locs.items():
            m = re.fullmatch(r"\$([^$]+)\$", loc or "")
            k = m.group(1) if m else ""
            nm = pack.get(k) if k else None
            if kind == "Character":
                classes[cid] = {"name": nm or class_name(cid), "edition": edition_of.get(k)}
            else:
                summons[cid] = nm or class_name(cid)
        _names.update(key=key, cards=cards, scen=scen, classes=classes, summons=summons)
        return _names


def _pack_strings(ruleset):
    """({key: English text}, {key: the pack's edition}) from every installed content pack's strings.tsv and pack.json
    (<game>/FrosthavenMods/packs/*/). The edition is the pack.json 'edition' (2 for the 2nd edition pack, else 1)."""
    out, edition = {}, {}
    if not ruleset:
        return out, edition
    gdir = Path(ruleset).parents[3]   # <game>/Frosthaven_Data/StreamingAssets/Rulebase/Base.ruleset
    for f in sorted((gdir / "FrosthavenMods" / "packs").glob("*/strings.tsv")):
        try:
            meta = json.loads((f.parent / "pack.json").read_text(encoding="utf-8-sig"))
            ed = int(meta.get("edition") or 1)
        except (OSError, ValueError, TypeError, AttributeError):
            ed = 1
        try:
            for line in f.read_text(encoding="utf-8-sig", errors="replace").splitlines():
                k, sep, v = line.partition("\t")
                if sep and k and k not in out:
                    out[k] = v.replace("\\n", " ").strip()
                    edition[k] = ed
        except OSError:
            continue
    return out, edition


def display_name(cid, nm=None):
    """Any actor's name: a hero class or summon by its own (pack) name, a monster by its ID's words."""
    nm = nm or names()
    if cid in (nm.get("classes") or {}):
        return nm["classes"][cid]["name"]
    if cid in (nm.get("summons") or {}):
        return nm["summons"][cid]
    return class_name(cid)


# ---- one record -> one summary

def _plain(s):
    return re.sub(r"<[^>]+>", "", s or "").strip()


def _value(card):
    """A modifier as drawn ('<b>+1</b>', '<sprite name=Wound>  <sprite name=Rolling>', 'x2 <sprite name=Shuffle>') or
    in a deck ('+1', '-2', '*2', '*0', 'R+1') -> (label, points, kind). kind: 'num', 'x2', 'null', or 'rolling' (a
    rolling card, numbered or not: the Elementalist's 'infuse any element' is a blank rolling card worth 0). A
    non-rolling card with no number (a drawn '<sprite name=Heal> ') is a +0 with an effect."""
    raw = card or ""
    rolling = "name=rolling" in raw.lower().replace(" ", "")
    c = _plain(raw).lower()
    if not rolling and re.match(r"r[+\-*x]?\d", c.replace(" ", "")):
        rolling, c = True, c.replace(" ", "")[1:]
    tok = re.search(r"[x*]\s?\d|[+-]\d+|null|miss", c)
    t = tok.group(0).replace(" ", "").replace("*", "x") if tok else ""
    if rolling:
        m = re.fullmatch(r"[+-]\d+", t)
        if m:
            return t, int(t), "rolling"
        effect = re.search(r"name=(\w[\w-]*)", raw.replace("name=Rolling", ""))
        return (effect.group(1) if effect else "rolling"), 0, "rolling"
    if t == "x2":
        return "x2", NULL_X2_WORTH, "x2"
    if t in ("x0", "null", "miss"):
        return "null", -NULL_X2_WORTH, "null"
    if re.fullmatch(r"[+-]\d+", t):
        return t, int(t), "num"
    return "+0", 0, "num"


def _deck(cards):
    """A deck's size (settling cards), average settling card, and what its rolling cards add to a draw on average:
    each rolling card comes out ahead of the first settling card with chance 1/(n+1), so the expected draw is the
    settling average plus the rolling cards' sum / (n+1)."""
    vals = [_value(c) for c in cards or []]
    settling = [v for v in vals if v[2] != "rolling"]
    roll = sum(v[1] for v in vals if v[2] == "rolling")
    n = len(settling)
    mean = sum(v[1] for v in settling) / n if n else 0
    return {"n": n, "mean": round(mean, 3), "rolling": len(vals) - n,
            "expected": round(mean + roll / (n + 1), 3) if n else 0,
            "nulls": sum(v[2] == "null" for v in settling), "x2s": sum(v[2] == "x2" for v in settling)}


def _draws(row, deck):
    """One modifier-draw row -> the draws in it. The rules: rolling cards add to the next card, and only the final,
    non-rolling card is 'the draw'; its luck counts the rolling cards it carried, against the deck's expected draw.
    A row of only rolling cards (no settling card recorded) is no draw."""
    out, rolled, pts = [], [], 0
    cards = row.get("Modifier") or []
    # the mods' export (format 3, later builds) adds Value: what each card counted for ("+0", "*2"), parallel to
    # Modifier; a 2e element card is drawn as icons only ("+0 Fire or Air"), so its text has no number to read
    values = row.get("Value") if isinstance(row.get("Value"), list) and len(row.get("Value")) == len(cards) else None
    for i, card in enumerate(cards):
        label, p, kind = _value(card)
        if values and values[i]:
            vl, vp, vk = _value(values[i])
            if kind == "rolling":
                if vk == "num":          # a rolling card stays rolling (effect label kept unless it has a number)
                    p = vp
                    if vp:
                        label = vl
            else:
                label, p, kind = vl, vp, vk
        if kind == "rolling":
            rolled.append(label)
            pts += p
            continue
        exp = deck.get("expected", deck.get("mean", 0)) if deck else 0
        d = {"r": row.get("Round"), "o": row.get("EventOrder"), "v": label, "kind": kind,
             "luck": round(pts + p - exp, 3)}
        if rolled:
            d["rolling"] = rolled
        out.append(d)
        rolled, pts = [], 0
    return out


def _per_round(events, rounds, amount):
    out = [0] * max(rounds, 1)
    for e in events:
        r = e.get("Round", 1) or 1
        if 1 <= r <= len(out):
            out[r - 1] += amount(e)
    return out


def _hand(abilities, rounds):
    """Cards still available each round (hand + discard pile, after that round's two were picked), from the
    character's first ability of the round: the game records both counts on every ability (its Hand list holds only
    the scenario's end). Resting moves cards between the two, so only losses lower the total; under 2, exhaustion."""
    first = {}
    for e in sorted(abilities, key=lambda e: e.get("EventOrder") or 0):
        r = e.get("Round")
        if r and r not in first and e.get("CardsInHandCount") is not None and not e.get("PerformedBySummons"):
            first[r] = (e["CardsInHandCount"], e.get("CardsInDiscardCount") or 0)
    return [{"r": r, "hand": first[r][0], "discard": first[r][1], "available": sum(first[r])}
            for r in sorted(first) if r <= max(rounds, 1)]


def _card_damage(dealt, cards, nm=None):
    """Damage by where it came from: each ability card (split top / bottom: the game names the half, TAttack / BAttack),
    the basic Attack 2 (DefaultAttack), each summon's own attacks, and anything else (retaliate, traps, effects)."""
    out = {}
    for e in dealt:
        amt = e.get("FinalDamageAmount", 0) or 0
        cid, act = e.get("CardID") or 0, (e.get("ActingAbilityName") or "")
        if e.get("AddedByMod") == "ControlledActor":
            key, half = "controlled", "other"
            name = "Monsters it controlled"
        elif e.get("PerformedBySummons") and act == "DefaultAttack":
            sid = e.get("ActorWhoDealtDamageClassID") or ""
            key, half = "summon:" + sid, "other"
            name = (display_name(sid, nm) if sid else "Summons") + "'s own attacks (summon)"
        elif cid and cid != 2147483647 and e.get("CardType") == "CharacterAbility":
            key, name = str(cid), (cards.get(cid) or {}).get("name") or f"card {cid}"
            half = "top" if act.startswith("T") else "bottom" if act.startswith("B") else "other"
        elif act == "DefaultAttack":
            key, name, half = "basic", "Basic attack (Attack 2)", "other"
        else:
            key, name, half = "other", "Other (retaliate, traps, effects)", "other"
        d = out.setdefault(key, {"name": name, "top": 0, "bottom": 0, "other": 0, "hits": 0})
        d[half] += amt
        d["hits"] += 1
    return out


def _turn_order(actors, rounds):
    """Each round's turns in the order they happened (every actor's turn start, by event order): for each party member,
    its place in that order, out of how many turns, and its two cards' initiatives (stored low to high, so which one
    led isn't known: a Blinkblade that went slow, say)."""
    turns = defaultdict(list)
    for who, a in actors.items():
        for e in a.get("StartTurn", []):
            if e.get("Round"):
                turns[e["Round"]].append((e.get("EventOrder") or 0, who, e.get("MainActorClassID"), e.get("RoundCardsInitiative") or []))
    out = defaultdict(list)
    for r, ts in turns.items():
        ts.sort()
        for pos, (_, who, cls, inits) in enumerate(ts, 1):
            if not who.startswith("_") and cls == who:
                out[who].append({"r": r, "pos": pos, "of": len(ts), "inits": inits})
    return {k: sorted(v, key=lambda x: x["r"]) for k, v in out.items()}


def _element_flow(actors, party_ids):
    """Who fed whom: each time a party member consumed an element, the last infusion of that element before it, by
    anyone (a party member, a summon, a monster). [{'from', 'to', 'element', 'n'}]."""
    events = []
    for who, a in actors.items():
        src = who if who in party_ids else "_summons" if who == "_summons" else "_monsters"
        for e in a.get("Infusions", []):
            events.append((e.get("EventOrder") or 0, 0, e.get("Element"), src))
        for e in a.get("Consumed", []):
            events.append((e.get("EventOrder") or 0, 1, e.get("Element"), src))
    last, flow = {}, Counter()
    for _, consumed, el, who in sorted(events):
        if not consumed:
            last[el] = who
        elif who in party_ids:
            flow[(last.get(el, "_unknown"), who, el)] += 1
    return [{"from": f, "to": t, "element": el, "n": n} for (f, t, el), n in flow.most_common()]


def run_key(rec):
    """One play-through, the same on every PC that recorded it: the scenario, its random seed (shared in co-op),
    rounds, outcome, the party and its totals. (Files differ between PCs: a few event timestamps are local times.)"""
    sc = rec.get("scenario") or {}
    actors = rec.get("actors") or {}
    party = sorted(p.get("class") or "" for p in rec.get("party") or [])
    totals = []
    for cls in party:
        a = actors.get(cls) or {}
        totals.append(sum(e.get("FinalDamageAmount", 0) or 0 for e in a.get("DamageDealt", [])))
        totals.append(sum(e.get("FinalDamageAmount", 0) or 0 for e in a.get("DamageReceived", [])))
        totals.append(len(a.get("Modifiers", [])))
    return "|".join(str(x) for x in [sc.get("id"), sc.get("seed"), sc.get("rounds"), rec.get("outcome"), ",".join(party), *totals])


def _summon_ids(actors, party_ids, nm):
    """Every summon class in the record: typed HeroSummon, a summon the ruleset knows, or the actor of a hero's
    PerformedBySummons row (a companion summon such as the Wildfury's bear is typed Player)."""
    out = set(nm.get("summons") or {})
    pre = ("MainActor", "SecondaryActor", "ActorWhoReceivedDamage", "ActorWhoDealtDamage", "ActorWhoDied", "ActorWhoKilled")
    for who, a in actors.items():
        for name, lst in a.items():
            if not isinstance(lst, list):
                continue
            for e in lst:
                if not isinstance(e, dict):
                    continue
                for p in pre:
                    if e.get(p + "Type") == "HeroSummon" and e.get(p + "ClassID"):
                        out.add(e[p + "ClassID"])
                if e.get("PerformedBySummons") and who in party_ids:
                    for f in ("ActorWhoDealtDamageClassID", "ActorWhoReceivedDamageClassID", "ActorWhoKilledClassID"):
                        if e.get(f) and e[f] != who:
                            out.add(e[f])
    return out - set(party_ids)


def _conditions(actors, party_ids, summons=(), nm=None):
    """Conditions applied, from every ability that applies one (cards, and attack-modifier perks: those show as the
    game's 'dummy' cards). Per party member: what they applied, split by target (an enemy of either monster faction,
    themselves, an ally, a summon), and what they received, with who applied it (a monster type, a hero as
    'ally:<class>', a summon, a scenario ally, themselves)."""
    applied = {c: defaultdict(lambda: defaultdict(int)) for c in party_ids}
    received = {c: defaultdict(lambda: defaultdict(int)) for c in party_ids}
    for who, a in actors.items():
        for e in a.get("Abilities", []):
            cond = e.get("AbilityType")
            if cond not in CONDITIONS:
                continue
            caster, target = e.get("MainActorClassID"), e.get("SecondaryActorClassID")
            ttype, ctype = e.get("SecondaryActorType"), e.get("MainActorType")
            if who in party_ids and caster == who:
                kind = ("self" if target == who else "summon" if ttype == "HeroSummon" or target in summons
                        else "enemy" if ttype in MONSTER_TYPES else "ally" if ttype in ("Player", "Ally") else "other")
                applied[who][cond][kind] += 1
            if ttype == "Player" and target in party_ids:
                if caster == target:
                    src = "self"
                elif caster in party_ids:
                    src = "ally:" + caster
                elif ctype == "HeroSummon" or caster in summons:
                    src = display_name(caster, nm) + " (summon)"
                elif ctype == "Ally":
                    src = display_name(caster, nm) + " (ally)"
                elif ctype in MONSTER_TYPES:
                    src = display_name(caster, nm)
                else:                       # a monster a hero controls (typed Player), or no caster at all
                    src = display_name(caster, nm) + " (controlled)" if caster else "unknown"
                received[target][cond][src] += 1
    plain = lambda d: {k: dict(v) for k, v in d.items()}
    return {c: {"applied": plain(applied[c]), "received": plain(received[c])} for c in party_ids}


def _turn_of(actors, party_ids):
    """A function: event order -> the party member whose turn it was then (None between turns or in another actor's
    turn): every actor's StartTurn, by event order."""
    starts = sorted((e.get("EventOrder") or 0, who if who in party_ids else None)
                    for who, a in actors.items() for e in a.get("StartTurn", []) if e.get("EventOrder") is not None)
    orders = [s[0] for s in starts]

    def turn(order):
        if order is None:
            return None
        i =bisect.bisect_right(orders, order) - 1
        return starts[i][1] if i >= 0 else None
    return turn


def _controlled(actors, party_ids, summons, nm):
    """Rows done by monsters a hero controls, credited to that hero: {hero: {'dealt', 'kills', 'hits', 'by': {name: n},
    'draws': [modifier rows]}}. A newer export names the controller on the row (CONTROLLER_FIELDS, in any bucket, an
    extra '_controlled' one say); older records file such rows under _monsters with the monster typed 'Player', and
    the controller is the hero whose turn it was."""
    turn = _turn_of(actors, party_ids)
    out = {}

    def slot(h):
        return out.setdefault(h, {"dealt": 0, "kills": 0, "hits": 0, "by": Counter(), "draws": []})

    def controller(e, actor_field):
        for f in CONTROLLER_FIELDS:
            v = e.get(f)
            if v in party_ids:
                return v
            if isinstance(v, str) and v + "ID" in party_ids:
                return v + "ID"
        if e.get(actor_field + "Type") == "Player" and e.get(actor_field + "ClassID") not in party_ids \
                and e.get(actor_field + "ClassID") not in summons and not e.get("PerformedBySummons"):
            return turn(e.get("EventOrder"))
        return None

    for who, a in actors.items():
        if who in party_ids or who == "_summons":
            continue
        for e in a.get("Modifiers", []):
            h = controller(e, "MainActor")
            if h:
                slot(h)["draws"].append(e)
        for e in a.get("DamageDealt", []):
            if e.get("ActorWhoReceivedDamageType") in FRIENDLY_TYPES:
                continue
            h = controller(e, "ActorWhoDealtDamage")
            if h:
                s = slot(h)
                amt = e.get("FinalDamageAmount", 0) or 0
                s["dealt"] += amt
                s["hits"] += amt > 0
                s["by"][display_name(e.get("ActorWhoDealtDamageClassID"), nm)] += amt
        for e in a.get("Kills", []):
            if e.get("ActorWhoDiedType") in FRIENDLY_TYPES:
                continue
            h = controller(e, "ActorWhoKilled")
            if h:
                slot(h)["kills"] += 1
    return out


def summarize(rec, path=None):
    nm = names()
    sc = rec.get("scenario") or {}
    sid = sc.get("id") or ""
    m = re.match(r"FS_0*(\d+)", sid)
    num = int(m.group(1)) if m else None
    rounds = sc.get("rounds") or 0
    actors = rec.get("actors") or {}
    party = []
    for p in rec.get("party") or []:
        a = actors.get(p.get("class")) or {}
        info = (nm.get("classes") or {}).get(p.get("class")) or {}
        party.append({"cls": p.get("class"), "className": info.get("name") or class_name(p.get("class")),
                      "edition": info.get("edition"), "name": p.get("name"),
                      "level": p.get("level"), "maxHp": p.get("maxHp"), "xp": p.get("xp"),
                      "exhausted": bool(p.get("exhausted")), "survived": bool(a.get("survived", not p.get("exhausted"))),
                      "deck": _deck(p.get("deck"))})
    decks = {p["cls"]: p["deck"] for p in party}
    party_ids = {p["cls"] for p in party}
    summons = _summon_ids(actors, party_ids, nm)
    fields = (rec.get("format") or 1) >= 2      # format 1 records lack the events' fields (melee, shields, poison)
    only = lambda v: v if fields else None
    ctrl = _controlled(actors, party_ids, summons, nm)
    amount = lambda e: e.get("FinalDamageAmount", 0) or 0

    chars = {}
    for p in party:
        cls = p["cls"]
        a = actors.get(cls) or {}
        dealt = [e for e in a.get("DamageDealt", []) if e.get("ActorWhoReceivedDamageType") not in FRIENDLY_TYPES]
        # the hero's DamageReceived also holds his summons' damage taken (PerformedBySummons rows): kept apart
        is_summon = lambda e, f: bool(e.get("PerformedBySummons")) or (e.get(f) not in (None, "", cls))
        all_taken = a.get("DamageReceived", [])
        taken = [e for e in all_taken if not is_summon(e, "ActorWhoReceivedDamageClassID")]
        summon_taken = [e for e in all_taken if is_summon(e, "ActorWhoReceivedDamageClassID")]
        kills = [k for k in a.get("Kills", []) if k.get("ActorWhoDiedType") not in FRIENDLY_TYPES]
        deck = decks.get(cls) or {"mean": 0}
        # the hero's own draws, as the game files them (format 3 adds the draws on 0-damage hits the game never
        # logged: AddedByMod NoDamageDraw, the game's own row shape). A monster he controls drawing from his deck is
        # not his draw (statscheck: luck counts the hero's own draws)
        draws = [d for row in a.get("Modifiers", []) for d in _draws(row, deck)]
        # monsters he controlled: format 3 copies their hits and kills into his own lists (AddedByMod ControlledActor,
        # counted in his damage and kills); older records leave them under _monsters (found by turn, listed apart)
        c_dealt = [e for e in dealt if e.get("AddedByMod") == "ControlledActor"]
        c_kills = [k for k in kills if k.get("AddedByMod") == "ControlledActor"]
        if c_dealt or c_kills or (rec.get("format") or 1) >= 3:
            mine = {"dealt": sum(amount(e) for e in c_dealt), "kills": len(c_kills), "hits": sum(amount(e) > 0 for e in c_dealt),
                    "by": Counter(), "included": True}
            for e in c_dealt:
                mine["by"][display_name(e.get("ActorWhoDealtDamageClassID"), nm)] += amount(e)
        else:
            mine = dict(ctrl.get(cls) or {}, included=False)
        own_dealt = [e for e in dealt if e.get("AddedByMod") != "ControlledActor"]
        cards = defaultdict(lambda: {"plays": 0, "lost": 0})
        for e in a.get("DiscardCard", []):
            cid = e.get("DiscardedCardID")
            if cid is None:
                continue
            c = cards[cid]
            c["plays"] += 1
            c["lost"] += e.get("Pile") == "Lost"
        overkill = sum(max(0, (k.get("LastDamageAmount") or 0) - (k.get("PreDamageHealth") or 0)) for k in kills)
        # each summon by name: what it dealt (counted in the owner's damage too), took, and killed
        sm = {}

        def srow(sid_):
            return sm.setdefault(sid_ or "?", {"name": display_name(sid_, nm) if sid_ else "Summons",
                                               "dealt": 0, "taken": 0, "kills": 0, "hits": 0})
        for e in dealt:
            if e.get("PerformedBySummons"):
                s = srow(e.get("ActorWhoDealtDamageClassID"))
                s["dealt"] += amount(e)
                s["hits"] += amount(e) > 0
        for e in summon_taken:
            srow(e.get("ActorWhoReceivedDamageClassID"))["taken"] += amount(e)
        for k in kills:
            if k.get("PerformedBySummons") or k.get("ActorWhoKilledClassID") in summons:
                srow(k.get("ActorWhoKilledClassID"))["kills"] += 1
        chars[cls] = {
            "dealt": sum(amount(e) for e in dealt),
            "taken": sum(amount(e) for e in taken),
            "summonsTaken": sum(amount(e) for e in summon_taken),
            "healed": sum(e.get("HealAmount", 0) for e in a.get("Heals", [])),
            "kills": len(kills),
            "hits": sum(1 for e in dealt if amount(e) > 0),
            "biggest": max((amount(e) for e in dealt), default=0),
            "biggestTaken": max((amount(e) for e in taken), default=0),
            "overkill": overkill,
            "shielded": only(sum(e.get("Shielded", 0) or 0 for e in taken)),
            "melee": only(sum(amount(e) for e in own_dealt if e.get("IsMelee") and not e.get("PerformedBySummons"))),
            "ranged": only(sum(amount(e) for e in own_dealt if not e.get("IsMelee") and not e.get("PerformedBySummons"))),
            "summons": sum(amount(e) for e in dealt if e.get("PerformedBySummons")),
            "summonList": sorted(sm.values(), key=lambda s: -(s["dealt"] + s["taken"])),
            "controlled": {"dealt": mine.get("dealt", 0), "kills": mine.get("kills", 0), "hits": mine.get("hits", 0),
                           "by": dict(mine.get("by") or {}), "included": mine["included"]},
            "poison": only(sum(e.get("PoisonDamage", 0) or 0 for e in dealt)),
            "byRound": {
                "dealt": _per_round(dealt, rounds, amount),
                "taken": _per_round(taken, rounds, amount),
                "summonsTaken": _per_round(summon_taken, rounds, amount),
                "healed": _per_round(a.get("Heals", []), rounds, lambda e: e.get("HealAmount", 0)),
                "kills": _per_round(kills, rounds, lambda e: 1),
            },
            "draws": draws,
            "infused": dict(Counter(e.get("Element") for e in a.get("Infusions", []) if e.get("Element"))),
            "consumed": dict(Counter(e.get("Element") for e in a.get("Consumed", []) if e.get("Element"))),
            "hand": _hand(a.get("Abilities", []), rounds),
            "initiative": [{"r": s.get("Round"), "cards": s.get("RoundCardsInitiative") or []}
                           for s in a.get("StartTurn", []) if s.get("RoundCardsInitiative")],
            "cards": {str(cid): {**v, "name": (nm["cards"].get(cid) or {}).get("name") or f"card {cid}"}
                      for cid, v in cards.items()},
            "cardDamage": _card_damage(dealt, nm["cards"], nm),
            "lostToAvoid": len(a.get("LoseCards", [])),
            "items": [e.get("ItemName") for e in a.get("Items", []) if e.get("ItemName")],
            "xpEarned": sum(e.get("XPEarned", 0) for e in a.get("XP", [])),
        }

    # monsters (both factions, Enemy and Enemy2, and neutrals): who hurt the party (from each character's damage
    # taken: the hero's own, and his summons' apart), who died
    nemesis, nemesis_summons = Counter(), Counter()
    for p in party:
        cls = p["cls"]
        for e in (actors.get(cls) or {}).get("DamageReceived", []):
            if e.get("ActorWhoDealtDamageType") in FRIENDLY_TYPES or not e.get("ActorWhoDealtDamageClassID") or amount(e) <= 0:
                continue
            mon = display_name(e.get("ActorWhoDealtDamageClassID"), nm)
            if e.get("PerformedBySummons") or e.get("ActorWhoReceivedDamageClassID") not in (None, "", cls):
                nemesis_summons[(mon, cls, display_name(e.get("ActorWhoReceivedDamageClassID"), nm))] += amount(e)
            else:
                nemesis[(mon, cls)] += amount(e)
    deaths = (actors.get("_monsters") or {}).get("Deaths", [])
    killed = Counter(display_name(k.get("ActorWhoDiedClassID"), nm) for k in deaths
                     if k.get("ActorWhoDiedType") in MONSTER_TYPES)
    # every monster death, by who killed it: the party (heroes and their summons: the heroes' own Kills lists),
    # monsters a hero controlled, the other monsters (the two factions kill each other), scenario allies, and the rest
    # (traps, hazards, no killer)
    mon_deaths = [k for k in deaths if k.get("ActorWhoDiedType") in MONSTER_TYPES]
    by_party = sum(c["kills"] for c in chars.values())
    by_ctrl = sum(1 for k in mon_deaths if k.get("ActorWhoKilledType") == "Player"
                  and k.get("ActorWhoKilledClassID") not in party_ids and k.get("ActorWhoKilledClassID") not in summons)
    # (format 3: those kills are in the controller's own Kills already, so in by_party)
    by_ctrl = max(0, by_ctrl - sum(c["controlled"]["kills"] for c in chars.values() if c["controlled"]["included"]))
    by_mon = sum(1 for k in mon_deaths if k.get("ActorWhoKilledType") in MONSTER_TYPES)
    by_ally = sum(1 for k in mon_deaths if k.get("ActorWhoKilledType") == "Ally")
    death_split = {"total": len(mon_deaths), "party": by_party, "controlled": by_ctrl, "monsters": by_mon,
                   "allies": by_ally, "other": max(0, len(mon_deaths) - by_party - by_ctrl - by_mon - by_ally)}
    allies_lost = Counter(display_name(k.get("ActorWhoDiedClassID"), nm) for k in deaths if k.get("ActorWhoDiedType") == "Ally")
    monster_draws = []
    mdeck = _deck(rec.get("monsterDeck"))
    controlled_rows = {id(r) for c in ctrl.values() for r in c["draws"]}
    for d in (actors.get("_monsters") or {}).get("Modifiers", []):
        if id(d) in controlled_rows or d.get("MainActorType") in FRIENDLY_TYPES:
            continue
        monster_draws += [{"r": x["r"], "v": x["v"], "kind": x["kind"], "luck": x["luck"]} for x in _draws(d, mdeck)]
    summon_dealt = sum(amount(e) for e in (actors.get("_summons") or {}).get("DamageDealt", [])
                       if e.get("ActorWhoReceivedDamageType") not in FRIENDLY_TYPES)

    order = _turn_order(actors, rounds)
    conds = _conditions(actors, party_ids, summons, nm)
    for cls, c in chars.items():
        c["turnOrder"] = order.get(cls, [])
        c["conditions"] = conds.get(cls, {"applied": {}, "received": {}})

    key = run_key(rec)

    return {
        "key": key,
        "elementFlow": _element_flow(actors, set(chars)),
        "file": os.path.basename(path) if path else None,
        "live": bool(rec.get("inProgress")),
        "id": sid, "num": num, "name": nm["scen"].get(num) or re.sub(r"^FS_\d+_", "", sid).replace("_", " "),
        "level": sc.get("level"), "rounds": rounds, "outcome": rec.get("outcome"), "written": rec.get("written"),
        "week": rec.get("week"), "party": party, "chars": chars,
        "monsters": {"hurt": [{"monster": k[0], "target": k[1], "damage": v} for k, v in nemesis.most_common()],
                     "hurtSummons": [{"monster": k[0], "owner": k[1], "summon": k[2], "damage": v}
                                     for k, v in nemesis_summons.most_common()],
                     "killed": dict(killed), "deaths": death_split, "alliesLost": dict(allies_lost), "deck": mdeck, "draws": monster_draws},
        "summonPoolDamage": summon_dealt,
    }


# ---- files

def _read(path):
    opener = gzip.open if path.endswith(".gz") else open
    with opener(path, "rt", encoding="utf-8") as f:
        return json.load(f)


def _summary(path):
    try:
        st = os.stat(path)
    except OSError:
        return None
    key = (st.st_size, st.st_mtime)
    with _lock:
        hit = _cache.get(path)
        if hit and hit[0] == key:
            return hit[1]
    try:
        s = summarize(_read(path), path)
    except Exception as ex:
        s = {"file": os.path.basename(path), "error": f"{type(ex).__name__}: {ex}"}
    with _lock:
        _cache[path] = (key, s)
    return s


def _folder(campaign):
    d = game.mods_dir()
    if not d or not campaign:
        return None, None
    stats = os.path.join(d, "stats")
    want = game._key(campaign)
    runs = next((f for f in glob.glob(os.path.join(stats, "runs", "*")) if game._key(os.path.basename(f)) == want), None)
    live = next((f for f in glob.glob(os.path.join(stats, "live-*.json*"))
                 if game._key(re.sub(r"^live-|\.json(\.gz)?$", "", os.path.basename(f))) == want), None)
    return runs, live


def campaign_stats(campaign):
    """{'runs': [summary, ...] oldest first, 'live': summary or None} for a campaign."""
    runs_dir, live = _folder(campaign)
    files = sorted(glob.glob(os.path.join(runs_dir, "*.json*"))) if runs_dir else []
    runs, seen = [], set()
    for s in (_summary(f) for f in files if not f.endswith(".tmp")):
        if not s or (s.get("key") and s["key"] in seen):
            continue                     # the same play-through recorded twice (an import of a friend's copy, say)
        seen.add(s.get("key"))
        runs.append(s)
    runs.sort(key=lambda r: r.get("written") or "")
    live_s = _summary(live) if live else None
    runs, live_s = _mark_editions(runs, live_s)
    return {"campaign": campaign, "runs": runs, "live": live_s}


def _mark_editions(runs, live):
    """Two Gloomhaven editions' classes of one name in one campaign (the 1st edition Elementalist and the 2nd's): the
    2nd edition one becomes 'Elementalist (2e)' (on copies: the cached summaries stay as they are). A class whose name
    is shared with no other class keeps its plain name."""
    allr = [r for r in runs + ([live] if live else []) if r and not r.get("error")]
    ids = defaultdict(set)
    for r in allr:
        for p in r.get("party") or []:
            ids[p.get("className")].add(p.get("cls"))
    clash = {n for n, s in ids.items() if len(s) > 1}
    if not clash:
        return runs, live

    def fix(r):
        if not r or r.get("error") or not any(p.get("className") in clash for p in r.get("party") or []):
            return r
        party = [dict(p, className=p["className"] + " (2e)") if p.get("className") in clash and p.get("edition") == 2
                 else p for p in r["party"]]
        return dict(r, party=party)
    return [fix(r) for r in runs], fix(live)


def stamp(campaign):
    """Changes whenever a record or the live snapshot is written (the page reloads its data then)."""
    runs_dir, live = _folder(campaign)
    files = glob.glob(os.path.join(runs_dir, "*.json*")) if runs_dir else []
    return f"{len(files)}:{max((os.path.getmtime(f) for f in files), default=0)}:{os.path.getmtime(live) if live else 0}"


# ---- sharing records between players (Stats tab: Export / Import)

MAX_IMPORT = 200 * 1024 * 1024     # bytes a zip may unpack to


def _safe(name):
    return re.sub(r'[<>:"/\\|?*]', "_", name or "").strip() or "campaign"


def export_zip(campaign):
    """Every finished-scenario record of a campaign, as one zip in the Downloads folder. Returns its path."""
    runs_dir, _ = _folder(campaign)
    files = sorted(glob.glob(os.path.join(runs_dir, "*.json*"))) if runs_dir else []
    files = [f for f in files if not f.endswith(".tmp")]
    if not files:
        raise ValueError("This campaign has no recorded scenarios to export yet.")
    out_dir = os.path.join(os.environ.get("USERPROFILE", ""), "Downloads")
    if not os.path.isdir(out_dir):
        out_dir = os.path.expanduser("~")
    path = os.path.join(out_dir, f"Frosthaven stats - {_safe(campaign)} - {dt.date.today():%Y-%m-%d}.zip")
    with zipfile.ZipFile(path, "w", zipfile.ZIP_STORED) as z:          # the records are gzipped already
        for f in files:
            z.write(f, os.path.basename(f))
    return path, len(files)


def _records_in(data, filename):
    """(name, record) for each record in an upload: a zip of records, or one .json.gz / .json record."""
    def parse(name, raw):
        try:
            if raw[:2] == b"\x1f\x8b":
                raw = gzip.decompress(raw)
            rec = json.loads(raw.decode("utf-8"))
        except (OSError, ValueError, EOFError):
            raise ValueError("not a readable battle record") from None
        if not isinstance(rec, dict) or not rec.get("scenario") or not rec.get("actors"):
            raise ValueError("not a battle record")
        if rec.get("inProgress"):
            raise ValueError("an unfinished scenario")
        return rec
    if data[:2] == b"PK":
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            if sum(i.file_size for i in z.infolist()) > MAX_IMPORT:
                raise ValueError("That zip is too big to be battle records.")
            for info in z.infolist():
                base = os.path.basename(info.filename.replace("\\", "/"))
                if info.is_dir() or not (base.endswith(".json.gz") or base.endswith(".json")):
                    continue
                try:
                    yield base, parse(base, z.read(info))
                except Exception as ex:
                    yield base, ex
    else:
        base = os.path.basename(filename or "record.json.gz")
        try:
            yield base, parse(base, data)
        except Exception as ex:
            yield base, ex


def import_records(campaign, data, filename):
    """Adds the records in an upload to a campaign, skipping play-throughs it already has. Returns a summary."""
    if not campaign:
        raise ValueError("Pick a campaign at the top first.")
    d = game.mods_dir()
    if not d:
        raise ValueError("Frosthaven wasn't found.")
    runs_dir, _ = _folder(campaign)
    runs_dir = runs_dir or os.path.join(d, "stats", "runs", _safe(campaign))
    os.makedirs(runs_dir, exist_ok=True)
    have = {s.get("key") for s in campaign_stats(campaign)["runs"]}
    added, skipped, bad, other = [], 0, [], set()
    for name, rec in _records_in(data, filename):
        if isinstance(rec, Exception):
            bad.append(f"{name}: {rec}")
            continue
        key = run_key(rec)
        if key in have:
            skipped += 1
            continue
        if rec.get("campaign") and game._key(rec["campaign"]) != game._key(campaign):
            other.add(rec["campaign"])
        base = re.sub(r"\.json(\.gz)?$", "", name)
        target = os.path.join(runs_dir, "imported-" + _safe(base) + ".json.gz")
        with gzip.open(target, "wt", encoding="utf-8") as f:
            json.dump(rec, f, separators=(",", ":"))
        have.add(key)
        s = summarize(rec)
        added.append(f"#{s.get('num') or '?'} {s.get('name')} ({s.get('outcome')})")
    return {"added": added, "skipped": skipped, "bad": bad, "otherCampaigns": sorted(other)}

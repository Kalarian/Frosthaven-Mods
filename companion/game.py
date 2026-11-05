"""The game install and the mod pack's state: where Frosthaven is, whether it's running, which pack version is
installed, which one GitHub has, and the campaigns the Scenario map file rule has written. Mirrors the installer's
own lookups (installer\\Program.cs: FindGameFolder, SteamLibraries, Updater.Check) so both agree on the answers."""
import glob
import json
import os
import re
import string
import struct
import subprocess
import threading
import time
import urllib.request

GAME_EXE = "Frosthaven.exe"
PROCESS = "Frosthaven.exe"
STEAM_FOLDER = "Frosthaven"
REPO = "Kalarian/Frosthaven-Mods"
RELEASES_PAGE = f"https://github.com/{REPO}/releases/latest"
API = f"https://api.github.com/repos/{REPO}/releases/latest"
LATEST_TTL = 600            # seconds a GitHub answer is reused (the API allows 60 unauthenticated calls an hour)


def _steam_libraries():
    libs = []
    steam = None
    try:
        import winreg
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as k:
                steam = winreg.QueryValueEx(k, "SteamPath")[0]
        except OSError:
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam") as k:
                steam = winreg.QueryValueEx(k, "InstallPath")[0]
    except (OSError, ImportError):
        pass
    if not steam:
        return libs
    steam = steam.replace("/", "\\")
    libs.append(steam)
    vdf = os.path.join(steam, "steamapps", "libraryfolders.vdf")
    try:
        with open(vdf, encoding="utf-8", errors="replace") as f:
            for m in re.finditer(r'"path"\s+"([^"]+)"', f.read()):
                p = m.group(1).replace("\\\\", "\\")
                if os.path.isdir(p) and p.lower() not in (x.lower() for x in libs):
                    libs.append(p)
    except OSError:
        pass
    return libs


_game_dir = None


def game_dir():
    """The Frosthaven folder (Steam libraries first, then the usual places on each fixed drive), or None."""
    global _game_dir
    if _game_dir and os.path.exists(os.path.join(_game_dir, GAME_EXE)):
        return _game_dir
    candidates = [os.path.join(lib, "steamapps", "common", STEAM_FOLDER) for lib in _steam_libraries()]
    for drive in string.ascii_uppercase:
        root = f"{drive}:\\"
        if not os.path.exists(root):
            continue
        for rel in (r"Program Files (x86)\Steam", r"Program Files\Steam", "Steam", "SteamLibrary", r"Games\Steam",
                    r"Games\SteamLibrary"):
            candidates.append(os.path.join(root, rel, "steamapps", "common", STEAM_FOLDER))
    for c in candidates:
        if os.path.exists(os.path.join(c, GAME_EXE)):
            _game_dir = os.path.realpath(c)       # the folder's real letter case (Steam's registry path is lowercase)
            return _game_dir
    return None


def mods_dir(gdir=None):
    gdir = gdir or game_dir()
    return os.path.join(gdir, "FrosthavenMods") if gdir else None


def ruleset_path(gdir=None):
    gdir = gdir or game_dir()
    return os.path.join(gdir, "Frosthaven_Data", "StreamingAssets", "Rulebase", "Base.ruleset") if gdir else None


def is_running():
    """Whether Frosthaven.exe is running (tasklist, no console window)."""
    try:
        out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {PROCESS}", "/NH", "/FO", "CSV"], capture_output=True,
                             text=True, timeout=10, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout
        return PROCESS.lower() in out.lower()
    except Exception:
        return False


def installed_version(gdir=None):
    """The pack version the installer last installed (FrosthavenMods\\state.json), or None when it isn't installed."""
    d = mods_dir(gdir)
    if not d:
        return None
    try:
        with open(os.path.join(d, "state.json"), encoding="utf-8") as f:
            state = json.load(f)
    except (OSError, ValueError):
        return None
    plugin = os.path.join(gdir or game_dir(), "BepInEx", "plugins", "FrosthavenMods", "frosthaven.mods.dll")
    return state.get("version") if os.path.exists(plugin) else None


def version_key(v):
    """'0.6.8' -> (0, 6, 8) for comparing; anything unreadable sorts first."""
    try:
        return tuple(int(x) for x in str(v).strip().lstrip("vV").split("."))
    except ValueError:
        return ()


_latest = {"at": 0.0, "value": None}
_latest_lock = threading.Lock()


def latest_release(force=False):
    """{'version', 'notes', 'url', 'published', 'assets': {name: url}} for GitHub's latest release, or
    {'error': ...} when it can't be reached. Reused for LATEST_TTL seconds unless forced."""
    with _latest_lock:
        if not force and _latest["value"] and time.time() - _latest["at"] < LATEST_TTL:
            return _latest["value"]
        try:
            req = urllib.request.Request(API, headers={"User-Agent": "FrosthavenCompanion",
                                                       "Accept": "application/vnd.github+json",
                                                       "Cache-Control": "no-cache"})
            with urllib.request.urlopen(req, timeout=15) as r:
                data = json.load(r)
            value = {
                "version": str(data.get("tag_name", "")).lstrip("vV"),
                "notes": data.get("body") or "",
                "url": data.get("html_url") or RELEASES_PAGE,
                "published": data.get("published_at") or "",
                "assets": {a.get("name"): a.get("browser_download_url") for a in data.get("assets", [])},
            }
        except Exception as ex:
            value = {"error": f"{type(ex).__name__}: {ex}"}
            # an error is retried sooner than an answer
            _latest.update(at=time.time() - LATEST_TTL + 60, value=value)
            return value
        _latest.update(at=time.time(), value=value)
        return value


def campaigns(gdir=None):
    """The campaigns with a progress file (the Scenario map file rule), newest first: [{'name', 'path', 'mtime'}]."""
    d = mods_dir(gdir)
    folder = os.path.join(d, "scenarios") if d else None
    if not folder or not os.path.isdir(folder):
        return []
    out = []
    for name in os.listdir(folder):
        if name.startswith("progress-") and name.endswith(".txt"):
            path = os.path.join(folder, name)
            out.append({"name": name[len("progress-"):-len(".txt")], "path": path, "mtime": os.path.getmtime(path)})
    return sorted(out, key=lambda c: -c["mtime"])


# ---- campaigns (each one is a folder of saves; every tab shows one campaign at a time)

SAVE_ROOT = os.path.join(os.environ.get("USERPROFILE", ""), "AppData", "LocalLow", "Snapshot Games Inc", "Frosthaven")
NAME_AT, NAME_LEN, RULES_AT = 20, 128, 720     # in a save's header (after "SSGK"): the party name, the house rules number

# The mod pack's house rules, by their bit in the campaign's rules number (plugins/FrosthavenMods/src/ModRules.cs).
# Since 2026-11-05 they sit at bits 14-30, with bit 31 marking that layout (LAYOUT_BIT); before, at bits 12-30
# (OLD_BITS). The game's own House Rules use bits 0-10 (GAME_RULES).
LAYOUT_BIT = 31
MOD_RULES = {
    30: "Gloomhaven classes (1st edition) [WIP]", 29: "Gloomhaven classes (2nd edition) [WIP]",
    28: "Gloomhaven classes: all open at once", 27: "Tradeable resources and equipment", 26: "Trade duplicate loot",
    25: "Reveal event outcomes", 24: "Show personal quest rewards", 23: "Dwarf's balance changes",
    22: "Masteries carry over", 21: "More story events", 20: "Game bug fixes", 18: "Milestone saves",
    17: "Battle stats", 16: "Easier item reward window", 15: "Modifier deck odds", 14: "Scenario map file",
}
# Rules that are on by default: their bit means "switched off" (ModRules.Rule.Inverted).
MOD_RULES_OFF = {19: "Stacking attack bonuses"}
# Each switch's bit before the 2026-11-05 layout -> its bit now (ModRules.OldBits; old bits 25 and 27 meant nothing).
OLD_BITS = {12: 19, 13: 29, 14: 28, 15: 30, 16: 22, 17: 24, 18: 21, 19: 14, 20: 15, 21: 16, 22: 17, 23: 18,
            24: 27, 26: 26, 28: 25, 29: 23, 30: 20}
OLD_RANGE = 0x7FFFF000  # bits 12-30
# The game's own House Rules (ERulesFlag), as its screen names them.
GAME_RULES = {
    0: "Reduced Randomness", 6: "Unlearn All Ability Cards", 7: "Temporary Enhancements",
    8: "Unlock Previous Characters", 9: "Trade Quest Loot", 10: "Optional Healing",
}


def migrate(rules):
    """A rules number in the current layout (ModRules.Migrate): one with the marker is unchanged; otherwise the game's
    bits are kept, each old switch bit moves to its new place and the marker is added. The game saves the migrated
    number the next time it saves the campaign, so until then the save's header still has the old one."""
    if rules >> LAYOUT_BIT & 1:
        return rules
    out = (rules & ~OLD_RANGE & 0xFFFFFFFF) | 1 << LAYOUT_BIT
    for old, new in OLD_BITS.items():
        if rules >> old & 1:
            out |= 1 << new
    return out


def rules_on(rules):
    """The names of the mod rules on in a campaign's rules number (either layout)."""
    rules = migrate(rules)
    on = [(b, n) for b, n in MOD_RULES.items() if rules >> b & 1]
    on += [(b, n) for b, n in MOD_RULES_OFF.items() if not rules >> b & 1]
    return [n for b, n in sorted(on)]


def game_rules_on(rules):
    """The names of the game's own House Rules on in a campaign's rules number."""
    return [n for b, n in sorted(GAME_RULES.items()) if rules >> b & 1]


# A content pack is data the game loads at startup (FrosthavenMods\packs\<name>\pack.json); its house rule bit unlocks it
# in a campaign. Packs by their rule bit:
PACK_RULES = {"gloomhaven": 30, "gloomhaven2e": 29}


def installed_packs(gdir=None):
    """The content packs installed in the game: [{'name', 'title', 'version', 'classes', 'rule'}] from each pack.json."""
    d = mods_dir(gdir)
    out = []
    for path in sorted(glob.glob(os.path.join(d, "packs", "*", "pack.json"))) if d else []:
        try:
            with open(path, encoding="utf-8") as f:
                p = json.load(f)
        except (OSError, ValueError):
            continue
        name = p.get("name") or os.path.basename(os.path.dirname(path))
        out.append({"name": name, "title": p.get("title") or name, "version": p.get("version"),
                    "classes": p.get("classes") or [], "rule": MOD_RULES.get(PACK_RULES.get(name))})
    return out


def _header(path):
    """(party name, rules number) from a save file's header, or (None, None)."""
    try:
        with open(path, "rb") as f:
            d = f.read(RULES_AT + 4)
        if d[:4] != b"SSGK" or len(d) < RULES_AT + 4:
            return None, None
        name = d[NAME_AT:NAME_AT + NAME_LEN].split(b"\0", 1)[0].decode("utf-8", "replace").strip()
        return name or None, struct.unpack_from("<I", d, RULES_AT)[0]
    except OSError:
        return None, None


def _key(name):
    return re.sub(r"[\s_]+", " ", (name or "").strip()).lower()


def all_campaigns(gdir=None):
    """Every campaign: the game's save folders (newest save gives the name and the house rules), plus any campaign the
    mod has written progress or battle records for. [{'name', 'lastPlayed', 'rules', 'hasMap', 'records'}], most
    recently played first."""
    found = {}
    for folder in glob.glob(os.path.join(SAVE_ROOT, "*", "*", "Campaign", "*")):
        saves = sorted(glob.glob(os.path.join(folder, "*.dat")), key=os.path.getmtime, reverse=True)
        if not saves:
            continue
        name, rules = _header(saves[0])
        name = name or os.path.basename(folder).replace("_", " ")
        found[_key(name)] = {"name": name, "lastPlayed": os.path.getmtime(saves[0]),
                             "rules": rules_on(rules) if rules is not None else None,
                             "gameRules": game_rules_on(rules) if rules is not None else None, "hasMap": False, "records": 0}
    for c in campaigns(gdir):
        e = found.setdefault(_key(c["name"]), {"name": c["name"], "lastPlayed": c["mtime"], "rules": None, "records": 0})
        e["hasMap"], e["mapSaved"] = True, c["mtime"]
    d = mods_dir(gdir)
    for folder in glob.glob(os.path.join(d, "stats", "runs", "*")) if d else []:
        name = os.path.basename(folder)
        e = found.setdefault(_key(name), {"name": name, "lastPlayed": os.path.getmtime(folder), "rules": None,
                                          "hasMap": False, "records": 0})
        e["records"] = len(glob.glob(os.path.join(folder, "*.json")))
    return sorted(found.values(), key=lambda c: -c["lastPlayed"])


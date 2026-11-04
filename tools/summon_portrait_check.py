"""Summon portrait measurements: Frosthaven's own summon blocks vs ours, from card images + carddumps.

Frosthaven draws a summon as a small cut-out figure inside the angled portrait mask (Incendiary Throw's Torch Bearer:
head to body, margins around it). This measures, on Frosthaven's own cards (C:\\Claude\\Frosthaven\\local\\cardshots +
_dumps), the mask's rect and the figure's visible box inside it (pixels clearly brighter or more coloured than the dark
panel behind the figure), as fractions of the mask: width, height, left/right/top/bottom margins, head (top) position.
The same is measured on our captures; any of ours outside Frosthaven's range (min..max over its cards, widened by
TOL) fails. The block's other rects (title band, row frames, stat cells, third cell) are compared from the dumps.

    python tools/summon_portrait_check.py [--ours DIR] [--dumps DIR] [--sheet OUT.png]
Exit 1 when a portrait or a block rect is outside Frosthaven's range.
"""
import argparse
import re
import sys
from pathlib import Path

from PIL import Image, ImageDraw

L = Path(r"C:\Claude\Frosthaven\local")
FH_SHOTS = L / "cardshots"
FH_DUMPS = L / "cardshots" / "_dumps"
FH_CARDS = ["BannerSpear/Incendiary Throw", "BannerSpear/Air Support", "BannerSpear/Lead from Afar", "BannerSpear/Let Them Come",
            "BannerSpear/Rallying Cry", "BannerSpear/Barricade", "Boneshaper/Returned Servant", "Boneshaper/Angry Spirits",
            "Boneshaper/Endless Numbers", "HIVE/Hunter-Killer", "Deathwalker/Sunless Apparition", "Snowdancer/Birds in a Tempest"]
import json as _json
_PL = Path(__file__).resolve().parent.parent / "mods" / "gloomhaven" / "art" / "summons" / "placement.json"
PLACEMENT = _json.loads(_PL.read_text(encoding="utf-8")) if _PL.exists() else None
TOL = 0.06   # a fraction of the mask either side of Frosthaven's own range
INSET, SLANT = 7, 0.80   # the frame outline band left out at the mask's edges, and where its slanted right edge starts
LINE = re.compile(r"^(?P<ind>\s*)(?P<name>[^|]+?) \| (?P<on>on|off) \| (?P<w>-?\d+)x(?P<h>-?\d+) \| at=(?P<x>-?\d+),(?P<y>-?\d+)(?P<rest>.*)$")


def dump_rects(path):
    """{name path: (x, y, w, h)} of the summon block's pieces in a carddump (first block only)."""
    rects, stack, inblock, base = {}, [], False, None
    for raw in Path(path).read_text(encoding="utf-8", errors="replace").splitlines():
        m = LINE.match(raw)
        if not m:
            continue
        ind = len(m["ind"])
        name = m["name"].strip()
        while stack and stack[-1][0] >= ind:
            stack.pop()
        stack.append((ind, name))
        if name in ("FH_UI_HUD_CARD_Summon_BASE", "FHSummon") and m["on"] == "on" and not inblock:
            inblock, base = True, ind
        elif inblock and ind <= base:
            break
        if inblock and m["on"] == "on":
            key = "/".join(n for i, n in stack if i > base)
            rects.setdefault(key or "block", (int(m["x"]), int(m["y"]), int(m["w"]), int(m["h"])))
    return rects


def mask_rect(rects):
    for k, r in rects.items():
        if k.endswith("SummonIcon/Mask"):
            return r
    return None


def figure_box(img, mask):
    """The figure's visible box inside the mask: pixels whose brightest channel is over 70 or whose saturation is high
    (the panel behind the figure is near black), opened with a 7 px min/max filter so the frame's thin outline and its
    slanted edge (2-3 px lines in the class colour) drop out and only the figure's body is left; as (x0, y0, x1, y1)."""
    from PIL import ImageFilter
    x, y, w, h = mask
    crop = img.crop((x, y, x + w, y + h)).convert("RGB")
    px = crop.load()
    bw = Image.new("L", (w, h), 0)
    bp = bw.load()
    for j in range(h):
        for i in range(w):
            r, g, b = px[i, j]
            mx, mn = max(r, g, b), min(r, g, b)
            if mx > 32:   # the panel behind the figure measures 14-25 (Rallying Cry, Returned Servant)
                bp[i, j] = 255
    # the frame's own outline runs along the mask's left, top and bottom edges (4-5 px of the class colour) and its
    # slanted right edge from about 80% of the width: those bands are left out
    ImageDraw.Draw(bw).rectangle([0, 0, w - 1, INSET - 1], fill=0)
    ImageDraw.Draw(bw).rectangle([0, h - INSET, w - 1, h - 1], fill=0)
    ImageDraw.Draw(bw).rectangle([0, 0, INSET - 1, h - 1], fill=0)
    ImageDraw.Draw(bw).rectangle([int(w * SLANT), 0, w - 1, h - 1], fill=0)
    opened = bw.filter(ImageFilter.MinFilter(7)).filter(ImageFilter.MaxFilter(7))
    bb = opened.getbbox()
    if bb is None:
        return None
    return (x + bb[0], y + bb[1], x + bb[2], y + bb[3])


def exempt(fr):
    """Measures Frosthaven's own figures don't cover: a staff (a figure over 3 times as tall as wide: Frosthaven has
    none, its narrowest is a banner at 0.31) is checked by its height and top/bottom only; a wide machine drawn whole
    (over 1.4 times as wide as tall: Frosthaven's widest, the Hunter-Killer, is upright-ish) by its width and sides."""
    wpx, hpx = fr["width"] * 115, fr["height"] * 127
    if hpx > 3 * wpx:
        return {"width", "left", "right"}
    if wpx > 1.4 * hpx:
        return {"height", "top", "bottom"}
    return set()


# an object drawn whole (a machine with its legs, a totem with its antenna, a sphere: gh_summon_art kind "object") is by
# design not figure-sized: only its margins are checked (the dark bands above and beside it)
OBJECT_EXEMPT = {"width", "height", "left", "right", "top", "bottom"}


def card_kinds(ours):
    """{'Class/Card': kind} for our capture: the card's summon model from the plugin's log lines ("summon block
    ABILITY_CARD_<Name>/... (<Model>, ...") and the model's kind from art/summons_figure/placement.json."""
    import re
    fig = Path(__file__).resolve().parent.parent / "mods" / "gloomhaven" / "art" / "summons_figure" / "placement.json"
    if not fig.exists():
        return {}
    kinds = {m: v.get("kind") for m, v in _json.loads(fig.read_text(encoding="utf-8")).get("models", {}).items()}
    model_of = {}
    for log in ours.glob("bepinex*.log"):
        for m in re.finditer(r"summon block ABILITY_CARD_(\w+)/\w+ button \"[^\"]*\" \((\w+),", log.read_text(encoding="utf-8", errors="replace")):
            model_of.setdefault(m.group(1).lower(), m.group(2))
    out = {}
    for d in ours.iterdir():
        if d.is_dir():
            for f in d.glob("*.png"):
                key = re.sub(r"[^a-z0-9]", "", f.stem.lower())
                for k in (key, key.replace("ether", "aether")):
                    if k in model_of:
                        out[f"{d.name}/{f.stem}"] = kinds.get(model_of[k])
    return out


def fractions(mask, box):
    x, y, w, h = mask
    x0, y0, x1, y1 = box
    return {"width": (x1 - x0) / w, "height": (y1 - y0) / h, "left": (x0 - x) / w, "right": (x + w - x1) / w,
            "top": (y0 - y) / h, "bottom": (y + h - y1) / h}


def measure(shots, dumps, cards):
    rows = []
    for c in cards:
        img_p, dump_p = shots / f"{c}.png", dumps / f"{c}.txt"
        if not img_p.exists() or not dump_p.exists():
            continue
        rects = dump_rects(dump_p)
        m = mask_rect(rects)
        if m is None:
            continue
        img = Image.open(img_p)
        box = figure_box(img, m)
        if box:
            rows.append((c, m, box, fractions(m, box), rects))
    return rows


# the block's pieces compared with Frosthaven's, relative to the block (x, y as fractions of its width / height from
# its top left, w, h as fractions): the reference is Returned Servant with no third cell, Air Support with an icon one
# (80 px), Endless Numbers' text one is 120 px wide but a compact 96 px row, so only the third cell's width is taken
PIECES = ["SummonIconTittle", "Summon", "Summon/SummonIcon/Mask", "Summon/SummonStatistics", "Summon/SummonStatistics/Frame",
          "Summon/SummonStatistics/HealthIconNumber", "Summon/SummonStatistics/AttackIconNumber",
          "Summon/SummonStatistics/MoveIconNumber", "Summon/SummonStatistics/RangeIconNumber", "Summon/AdditionalStats"]
GEO_TOL = 0.012   # about 5.6 px across the block, 2 px down its 159


def relative(rects):
    bx, by, bw, bh = rects["block"]
    head = rects.get("SummonIconTittle", (bx, by, bw, 32))
    rowh = rects.get("Summon", (bx, by + 31, bw, 127))
    full = head[3] + rowh[3] - 1    # the block's title band + row (a special line under it doesn't count)
    out = {}
    for k in PIECES:
        if k in rects:
            x, y, w, h = rects[k]
            out[k] = ((x - bx) / bw, (y - by) / full, w / bw, h / full)
    return out


def geometry(ours_dumps, cards):
    """Our blocks' pieces vs Frosthaven's (same third-cell kind). Returns the number of pieces out of tolerance."""
    ref = {"none": relative(dump_rects(FH_DUMPS / "Boneshaper/Returned Servant.txt")),
           "icon": relative(dump_rects(FH_DUMPS / "BannerSpear/Air Support.txt"))}
    text_w = dump_rects(FH_DUMPS / "Boneshaper/Endless Numbers.txt").get("Summon/AdditionalStats", (0, 0, 120, 0))[2] / 466
    bad = 0
    print("block geometry vs Frosthaven (fractions of the block; tolerance %.3f):" % GEO_TOL)
    for c in cards:
        p = ours_dumps / f"{c}.txt"
        if not p.exists():
            continue
        r = dump_rects(p)
        if "block" not in r:
            continue
        mine = relative(r)
        third = mine.get("Summon/AdditionalStats")
        kind = "none" if third is None else ("icon" if abs(third[2] - 80 / 466) < 0.02 else "text")
        base = ref["icon" if kind == "text" else kind]
        outs = []
        for k, v in mine.items():
            if k not in base:
                continue
            want = list(base[k])
            if kind == "text" and k in ("Summon/AdditionalStats",):
                want[0], want[2] = 1 - text_w, text_w
            if kind == "text" and k.startswith("Summon/SummonStatistics"):
                continue   # the stats narrow by the wider third cell: checked through the third cell's width
            d = [abs(a - b) for a, b in zip(v, want)]
            if max(d) > GEO_TOL:
                outs.append(f"{k.split('/')[-1]} {'xywh'[d.index(max(d))]} {max(d):+.3f}")
        bad += bool(outs)
        print(f"  {c:38} third cell {kind:4}  " + ("ok" if not outs else "OUT: " + "; ".join(outs)))
    return bad


def margins(img, mask, place):
    """Our portrait's margins as placed (tools/gh_summon_art.py: Frosthaven's median figure height and top, centred
    between the outline band and the slant): the bands above it and left of it inside the mask must be the dark panel
    (bright pixels under MARGIN_BRIGHT of the band). A portrait that covers the mask (the zoomed head of 2026-11-04)
    fills them and fails. Returns (top band bright share, left band bright share)."""
    x, y, w, h = mask
    k = w / 115.0
    top = place["top"] * h
    fig_h = place["height"] * h
    fig_w = fig_h * 94 / 118 * 0.979   # the portraits' visible box, 92 x 114 of 94 x 118 (their 2 px frame trimmed)
    left = (INSET * k + SLANT * w) / 2 - fig_w / 2
    crop = img.convert("RGB").crop((x, y, x + w, y + h))
    px = crop.load()

    def share(x0, y0, x1, y1):
        n = b = 0
        for j in range(max(0, int(y0)), min(h, int(y1))):
            for i in range(max(0, int(x0)), min(w, int(x1))):
                n += 1
                b += max(px[i, j]) > 32
        return b / n if n else 0.0
    return (share(INSET * k, INSET * k, SLANT * w, top - 3 * k), share(INSET * k, top + 3 * k, left - 3 * k, top + fig_h - 3 * k))


MARGIN_BRIGHT = 0.05


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ours", type=Path, help="our capture folder (cards as <Class>/<Card>.png)")
    ap.add_argument("--dumps", type=Path, help="carddumps of our capture (<Class>/<Card>.txt)")
    ap.add_argument("--cards", nargs="*", default=[], help="our cards to check, <Class>/<Card> (default: every dump with a summon block)")
    ap.add_argument("--sheet", type=Path, help="write a debug sheet with the measured boxes")
    a = ap.parse_args()
    fh = measure(FH_SHOTS, FH_DUMPS, FH_CARDS)
    keys = ["width", "height", "left", "right", "top", "bottom"]
    print("Frosthaven portrait figure, fractions of the 115x127 mask:")
    print(f"  {'card':38} " + " ".join(f"{k:>7}" for k in keys))
    for c, m, box, fr, _ in fh:
        print(f"  {c:38} " + " ".join(f"{fr[k]:7.2f}" for k in keys) + f"   mask {m[2]}x{m[3]}")
    rng = {k: (min(r[3][k] for r in fh) - TOL, max(r[3][k] for r in fh) + TOL) for k in keys}
    print("  range (with tolerance)                 " + " ".join(f"{rng[k][0]:.2f}-{rng[k][1]:.2f}"[:7].rjust(7) for k in keys))
    bad = 0
    ours = []
    if a.ours and a.dumps:
        if not a.cards:
            a.cards = sorted(f"{p.parent.name}/{p.stem}" for p in a.dumps.glob("*/*.txt")
                             if "FHSummon |" in p.read_text(encoding="utf-8", errors="replace"))
        ours = measure(a.ours, a.dumps, a.cards)
        place = PLACEMENT["frosthaven"] if PLACEMENT else {"height": 0.85, "top": 0.094}
        print(f"ours (figure box as above; then the margins above and left of the portrait, bright share, max {MARGIN_BRIGHT}):")
        kinds = card_kinds(a.ours)
        for c, m, box, fr, _ in ours:
            skip = exempt(fr) | (OBJECT_EXEMPT if kinds.get(c) == "object" else set())
            out = [k for k in keys if k not in skip and not rng[k][0] <= fr[k] <= rng[k][1]]
            tb, lb = margins(Image.open(a.ours / f"{c}.png"), m, place)
            if tb > MARGIN_BRIGHT:
                out.append(f"top margin filled {tb:.2f}")
            if lb > MARGIN_BRIGHT:
                out.append(f"left margin filled {lb:.2f}")
            bad += bool(out)
            print(f"  {c:38} " + " ".join(f"{fr[k]:7.2f}" for k in keys) + f"  margins {tb:.2f} {lb:.2f}" + ("   OUT: " + ", ".join(out) if out else "   ok"))
    if a.ours and a.dumps:
        bad += geometry(a.dumps, a.cards)
    if a.sheet:
        tiles = []
        for c, m, box, fr, _ in fh + ours:
            img = Image.open((FH_SHOTS if (c, m, box, fr, _) in fh else a.ours) / f"{c}.png").convert("RGB")
            x, y, w, h = m
            t = img.crop((x - 10, y - 10, x + w + 10, y + h + 10)).resize(((w + 20) * 2, (h + 20) * 2))
            d = ImageDraw.Draw(t)
            d.rectangle([20, 20, 20 + 2 * w, 20 + 2 * h], outline=(0, 255, 0))
            d.rectangle([(box[0] - x + 10) * 2, (box[1] - y + 10) * 2, (box[2] - x + 10) * 2, (box[3] - y + 10) * 2], outline=(255, 0, 255))
            d.text((4, 4), c.split("/")[-1][:24], fill=(255, 255, 0))
            tiles.append(t)
        if tiles:
            tw, th = tiles[0].size
            sheet = Image.new("RGB", (6 * tw, ((len(tiles) + 5) // 6) * th))
            for i, t in enumerate(tiles):
                sheet.paste(t, ((i % 6) * tw, (i // 6) * th))
            sheet.save(a.sheet)
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()

"""Summon portraits for the ported classes' summon blocks, from the player's OWN Gloomhaven install.

Frosthaven draws a summon on its card in a portrait block (Returned Servant, Air Support): the summon's picture in an
angled frame at the left, its four stats beside it. Gloomhaven digital has a portrait per summon model, the one its
initiative track shows (actor_portrats_assets_portrait_<model>.bundle: Portrait_<Model>, 94x118; Jaws of the Lion's
in dlc_dlc1_misc_gui_assets_all.bundle). This writes one PNG per summon model used by either pack to
mods/gloomhaven/art/summons/<Model>.png (the art folder both packs share); the plugin (GHCardStyle.Summons) draws it
filling the block's portrait mask and falls back to the game's own summon portrait for a model with no file.

Each PNG is the mask (115 x 127 px, drawn at 2x) with the portrait placed in it as Frosthaven places its figures,
measured on Frosthaven's own summon cards by tools/summon_portrait_check.py (the figure's box as fractions of the
mask: median height and top margin; centred in the part of the mask clear of the frame's outline and slanted edge).
Gloomhaven's portraits are opaque close-ups, not cut-out figures, so the portrait's own visible box (its picture
inside any dark border rows/columns) is scaled to that height and its edges fade into the dark panel over FEATHER px,
as a cut-out's would. The numbers per model go to summons/placement.json.

    python tools/gh_summon_art.py            (needs UnityPy and Pillow: pip install UnityPy Pillow)
    python tools/gh_summon_art.py --renders DIR

With --renders: DIR holds cut-out renders of the summons' 3D models (the plugin's GHSummonRender, a capture step:
transparent PNGs). Each is placed by its own alpha box at Frosthaven's figure height and top margin (narrowed when the
figure would be wider than the mask's clear part), no fading (a real cut-out), into mods/gloomhaven/art/summons_figure,
which the plugin prefers; the close-up set in art/summons stays as the fallback.
"""

import re
import sys
from pathlib import Path

try:
    import UnityPy
except ImportError as e:  # pragma: no cover
    raise ImportError("gh_summon_art needs UnityPy and Pillow (pip install UnityPy Pillow)") from e

sys.path.insert(0, str(Path(__file__).resolve().parent))
from gh_art import BUNDLES, _sprites  # noqa: E402
from gh_port import find_gloomhaven  # noqa: E402
import json  # noqa: E402
from PIL import Image, ImageChops  # noqa: E402
import summon_portrait_check as spc  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
PACKS = [ROOT / "mods" / "gloomhaven", ROOT / "mods" / "gloomhaven2e"]
OUT = ROOT / "mods" / "gloomhaven" / "art" / "summons"
MASK_W, MASK_H, SCALE = 115, 127, 2   # Frosthaven's portrait mask (Returned Servant), the PNG at 2x
FEATHER = 10                         # px (mask scale) over which a portrait's edge fades into the panel
# Frosthaven's figure placement when its cards can't be measured here (median of 11 summon cards, 2026-11-04)
FALLBACK = {"height": 0.825, "top": 0.09}


def frosthaven_placement():
    """Median figure height and top margin over Frosthaven's own summon cards, as fractions of the mask."""
    rows = spc.measure(spc.FH_SHOTS, spc.FH_DUMPS, spc.FH_CARDS)
    rows = [r for r in rows if r[1][3] == MASK_H]   # the full-height block (Endless Numbers' compact one differs)
    if len(rows) < 4:
        return dict(FALLBACK), 0
    med = lambda k: sorted(r[3][k] for r in rows)[len(rows) // 2]
    return {"height": med("height"), "top": med("top")}, len(rows)


def visible_box(img):
    """The portrait's picture inside any near-black border rows/columns (they have a 2 px frame of 12-15)."""
    lum = img.convert("L")
    return lum.point(lambda v: 255 if v > 20 else 0).getbbox() or (0, 0, img.width, img.height)


def compose(img, place):
    """The mask-sized PNG with the portrait placed and its edges faded (see the module summary), and its numbers."""
    x0, y0, x1, y1 = visible_box(img)
    pic = img.crop((x0, y0, x1, y1)).convert("RGBA")
    h = place["height"] * MASK_H
    w = h * pic.width / pic.height
    top = place["top"] * MASK_H
    lo, hi = spc.INSET, spc.SLANT * MASK_W   # between the frame's left outline band and its slanted right edge
    left = (lo + hi) / 2 - w / 2
    W, H = MASK_W * SCALE, MASK_H * SCALE
    pw, ph = max(1, round(w * SCALE)), max(1, round(h * SCALE))
    pic = pic.resize((pw, ph), Image.LANCZOS)
    f = FEATHER * SCALE
    ramp = Image.new("L", (pw, ph), 0)
    px = ramp.load()
    for j in range(ph):
        for i in range(pw):
            d = min(i, j, pw - 1 - i, ph - 1 - j)
            v = min(1.0, (d + 0.5) / f)
            px[i, j] = int(255 * v * v * (3 - 2 * v))   # smoothstep
    pic.putalpha(ImageChops.multiply(pic.split()[3], ramp))
    out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    out.alpha_composite(pic, (round(left * SCALE), round(top * SCALE)))
    nums = {"source_box": [x0, y0, x1, y1], "left": round(left / MASK_W, 3), "top": round(top / MASK_H, 3),
            "width": round(w / MASK_W, 3), "height": round(h / MASK_H, 3)}
    return out, nums


def summon_models():
    """Every summon model either pack's HeroSummons name."""
    models = set()
    for pack in PACKS:
        for f in sorted((pack / "files" / "Global" / "HeroSummons").glob("*.yml")):
            m = re.search(r"^Model:\s*(\S+)", f.read_text(encoding="utf-8"), re.M)
            if m:
                models.add(m.group(1))
    return sorted(models)


FIGURES = ROOT / "mods" / "gloomhaven" / "art" / "summons_figure"


# Frosthaven's figures (summon_portrait_check over its 12 summon cards): mean luminance of the figure's pixels 63-122,
# median 103, over a panel of 10-15; a render is brightened (or darkened) towards the median, within these limits
FIG_LUM, LUM_MIN, LUM_MAX, GAIN_MIN, GAIN_MAX = 103.0, 80.0, 125.0, 1.0, 2.4   # only brightened: a bright spike darkened a dark body below the panel's reach
BUST_HEADS = 3.0     # a bust is about 3 heads tall (Torch Bearer: head in the top third); the head bone sits at the base of the skull, so top-to-bone is about one head
HEAD_CENTRE = 0.13   # an upright figure's head bone (base of the skull) from its top, as a share of its height, when the render names none
BEAST_WINDOW = 0.62  # a beast's window: this share of its height, the box's shape, its head at BEAST_HEAD_AT from the top
BEAST_HEAD_AT = 0.38
FRAME_TOP = 0.6      # a frame of thin poles (no solid body): its top part
FRAME_SOLID = 0.16   # under this share of its outline solid (at the check's scale), an object is a frame of poles (the Spirit Banner: 0.14)
ALPHA_SOLID, ALPHA_GAIN = 200, 1.8   # a figure whose mean alpha is under ALPHA_SOLID is a glow/ghost: alpha raised this much
OUTLINE = (34, 26, 18, 255)
FIG_WMIN_BEAST = 0.5 # a thin beast (a snake) at least this wide: its head large
FIG_WMIN = 0.38      # Frosthaven's narrowest figure (its banners: 0.31 of the mask's width, measured), with a margin: a thinner one is drawn larger, cut below


def _lum(p):
    return 0.2126 * p[0] + 0.7152 * p[1] + 0.0722 * p[2]


def frame(img, meta):
    """The part of a cut-out render shown, as Frosthaven frames its summons. Returns (box, cut_at_bottom, kind).
      - an upright figure with a head: a bust, from the top of its head to about BUST_HEADS heads down (head in the top
        third), no wider than the box's shape, centred on the head (kind "bust");
      - a beast (a head, not upright): its head and the front of its body, a window BEAST_WINDOW of its height in the
        box's shape with the head in its upper part, so the head is large and inside the box (kind "beast": rats, hawks);
      - anything without a head bone (a machine, a totem, a staff, a sphere): whole, like Frosthaven's Monolith-type
        objects; a frame of thin poles (the Spirit Banner) from closer: its top part (kind "object" / "frame")."""
    from PIL import ImageFilter
    alpha = img.split()[3].point(lambda v: 255 if v > 16 else 0)
    full = alpha.getbbox()
    if full is None:
        return None, False, None
    n = max(3, (img.width // 40) | 1)   # about the check's 7 px at the mask's scale
    body = alpha.filter(ImageFilter.MinFilter(n)).filter(ImageFilter.MaxFilter(n))
    bb = body.getbbox()
    full_area = (full[2] - full[0]) * (full[3] - full[1])
    solid = sum(1 for v in body.getdata() if v) if bb else 0
    head = meta.get("head") if meta else None
    x0, y0, x1, y1 = full
    w, h = x1 - x0, y1 - y0
    upright = meta.get("upright") if meta and "upright" in meta else h > 1.15 * w
    # a figure that stands tall in the picture though its model is long on the ground (a raised snake) is framed as a bust
    upright = upright or h > 0.9 * w
    clear = (spc.SLANT * MASK_W - spc.INSET) / (FALLBACK["height"] * MASK_H)   # the box's own shape, 0.79
    if not head:
        if (bb is None or solid < FRAME_SOLID * full_area) and upright and h < 2.5 * w:
            # a frame of thin poles: its top part (the cross bar and what hangs from it), poles thickened later
            return (x0, y0, x1, int(y0 + FRAME_TOP * h)), True, "frame"
        return full, False, "object"
    if bb is not None and solid >= 0.08 * full_area:
        alpha = body
        x0, y0, x1, y1 = bb
        w, h = x1 - x0, y1 - y0
    hx, hy = head
    if upright:
        hy = hy if y0 < hy < y1 else y0 + HEAD_CENTRE * h
        bottom = min(y1, y0 + max(BUST_HEADS * (hy - y0), 0.35 * h))
        band = alpha.crop((0, y0, img.width, int(bottom))).getbbox()
        if band:
            x0, x1 = band[0], band[2]
        bh = int(bottom) - y0
        if x1 - x0 > clear * bh:
            # centred on the bust's own mass (the head bone is at the neck: a snake's head sits off it)
            band = alpha.crop((x0, y0, x1, int(bottom)))
            cols = [sum(1 for j in range(band.height) if band.getpixel((i, j))) for i in range(0, band.width, 2)]
            tot = sum(cols)
            hx = x0 + 2 * sum(i * c for i, c in enumerate(cols)) / tot if tot else (x0 + x1) / 2
            ww = clear * bh
            left = min(max(x0, hx - ww / 2), x1 - ww)
            x0, x1 = int(left), int(left + ww)
        return (x0, y0, x1, int(bottom)), bottom < y1 - 2, "bust"
    # a beast: the head in the window's upper part, the window over the whole outline (the body box can drop a thin
    # head: the snakes'), centred on the mass above the head bone (the bone is at the neck; a snake's head sits off it)
    fx0, fy0, fx1, fy1 = full
    fw, fh = fx1 - fx0, fy1 - fy0
    wh = BEAST_WINDOW * fh
    ww = min(fw, clear * wh)
    hx = hx if fx0 <= hx <= fx1 else (fx0 + fx1) / 2
    hy = hy if fy0 <= hy <= fy1 else fy0 + 0.3 * fh
    bx0, bx1 = int(max(fx0, hx - ww)), int(min(fx1, hx + ww))
    band = img.split()[3].crop((bx0, int(fy0), bx1, int(max(fy0 + 2, hy))))
    cols = [sum(1 for j in range(0, band.height, 2) if band.getpixel((i, j)) > 16) for i in range(0, band.width, 2)]
    if sum(cols):
        mass = bx0 + 2 * sum(i * c for i, c in enumerate(cols)) / sum(cols)
        hx = min(max(mass, hx - 0.5 * ww), hx + 0.5 * ww)   # within half a window of the bone (spread wings pulled it off)
    top = min(max(fy0, hy - BEAST_HEAD_AT * wh), fy1 - wh)
    left = min(max(fx0, hx - ww / 2), fx1 - ww)
    return (int(left), int(top), int(left + ww), int(top + wh)), top + wh < fy1 - 2, "beast"


def boost_alpha(fig):
    """A glow or ghost material (fire, translucent bodies, particles) renders with little alpha, and its colour already
    multiplied by it, so on the dark panel it washes out (Doppelganger, Burning Avatar, Mystic Ally, Ember Sprite): when
    the figure's mean alpha is under ALPHA_SOLID, the colour is divided back out and the alpha raised."""
    a = fig.split()[3]
    px = [p for p in fig.getdata() if p[3] > 16]
    if not px or sum(p[3] for p in px) / len(px) >= ALPHA_SOLID or sum(_lum(p) for p in px) / len(px) >= LUM_MAX:
        return fig, False   # solid, or already as bright as Frosthaven's brightest figure (the Mana Sphere's glow)
    r, g, b, a = fig.split()
    ap = a.load()
    rs, gs, bs = r.load(), g.load(), b.load()
    for j in range(fig.height):
        for i in range(fig.width):
            av = ap[i, j]
            if av <= 4:
                continue
            k = (255.0 / av) ** 0.5   # half way out of the alpha: all the way blew a ghost out to a flat grey
            rs[i, j], gs[i, j], bs[i, j] = min(255, int(rs[i, j] * k)), min(255, int(gs[i, j] * k)), min(255, int(bs[i, j] * k))
            ap[i, j] = min(255, int(av * ALPHA_GAIN))
    return Image.merge("RGBA", (r, g, b, a)), True


def thicken(fig, px):
    """Thin poles drawn with a dark outline px wide (at the picture's own scale) under them, so they read at the box's size."""
    from PIL import ImageFilter
    n = max(3, int(px) | 1)
    a = fig.split()[3].point(lambda v: 255 if v > 16 else 0).filter(ImageFilter.MaxFilter(n))
    outline = Image.new("RGBA", fig.size, OUTLINE)
    outline.putalpha(a)
    outline.alpha_composite(fig)
    return outline


def light(fig):
    """The figure's brightness towards Frosthaven's median (FIG_LUM), kept within its measured range."""
    px = [p for p in fig.getdata() if p[3] > 128]
    if not px:
        return fig, 1.0
    mean = sum(_lum(p) for p in px) / len(px)
    target = min(LUM_MAX, max(LUM_MIN, mean)) if LUM_MIN <= mean <= LUM_MAX else FIG_LUM
    gain = min(GAIN_MAX, max(GAIN_MIN, target / max(mean, 1.0)))
    if abs(gain - 1.0) < 0.02:
        return fig, 1.0
    r, g, b, a = fig.split()
    r, g, b = (ch.point(lambda v, k=gain: min(255, int(v * k + 0.5))) for ch in (r, g, b))
    return Image.merge("RGBA", (r, g, b, a)), gain


def compose_figure(img, place, meta=None):
    """A cut-out render framed (frame), lit (light) and placed at Frosthaven's figure height and top margin, centred
    clear of the slant, narrowed to the clear width when wider; a bust runs to the mask's bottom edge, as Frosthaven's."""
    img = img.convert("RGBA")
    box, cut, kind = frame(img, meta)
    if box is None:
        return None, None
    fig, boosted = boost_alpha(img.crop(box))
    if kind == "frame":
        fig = thicken(fig, fig.width / 40)
    fig, gain = light(fig)
    lo, hi = spc.INSET, spc.SLANT * MASK_W
    top = place["top"] * MASK_H
    h = (MASK_H - top) if cut else place["height"] * MASK_H
    w = h * fig.width / fig.height
    if w > hi - lo:
        w = hi - lo
        h = w * fig.height / fig.width
    wmin = FIG_WMIN_BEAST if kind == "beast" else FIG_WMIN
    if w < wmin * MASK_W and kind != "object":   # a thin bust, beast or frame: at least Frosthaven's narrowest figure, cut below
        w = wmin * MASK_W
        h = w * fig.height / fig.width
        cut = True
    if not cut:
        # a wide figure stands on the same floor; an object drawn whole sits in the middle of the figure's box (a sphere,
        # a bot: on the floor they left the box's top empty)
        top = place["top"] * MASK_H + (place["height"] * MASK_H - h) * (0.5 if kind == "object" else 1.0)
    left = (lo + hi) / 2 - w / 2
    W, H = MASK_W * SCALE, MASK_H * SCALE
    fig = fig.resize((max(1, round(w * SCALE)), max(1, round(h * SCALE))), Image.LANCZOS)
    ox, oy = round(left * SCALE), round(top * SCALE)
    fig = fig.crop((0, 0, min(fig.width, W - ox), min(fig.height, H - oy)))   # what runs past the mask's bottom is cut
    out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    out.alpha_composite(fig, (ox, oy))
    h = min(h, MASK_H - top)
    return out, {"window": list(box), "kind": kind, "cut": cut, "alpha_boost": boosted, "gain": round(gain, 2), "left": round(left / MASK_W, 3),
                 "top": round(top / MASK_H, 3), "width": round(w / MASK_W, 3), "height": round(h / MASK_H, 3)}


def self_check(out, rng, kind=None):
    """The composed figure measured as the capture check will (summon_portrait_check.figure_box on the dark panel, at the
    mask's scale): None when inside Frosthaven's range, else why not (a frame of thin poles reads as almost nothing)."""
    panel = Image.new("RGBA", (MASK_W, MASK_H), (16, 11, 5, 255))
    panel.alpha_composite(out.resize((MASK_W, MASK_H), Image.LANCZOS))
    box = spc.figure_box(panel, (0, 0, MASK_W, MASK_H))
    if box is None:
        return "nothing measurable"
    fr = spc.fractions((0, 0, MASK_W, MASK_H), box)
    skip = spc.exempt(fr) | (spc.OBJECT_EXEMPT if kind == "object" else set())
    out_of = [k for k, (lo, hi) in rng.items() if k not in skip and not lo <= fr[k] <= hi]
    return ("outside Frosthaven's range: " + ", ".join(f"{k} {fr[k]:.2f}" for k in out_of)) if out_of else None


def figures(renders):
    place, n = frosthaven_placement()
    fh = spc.measure(spc.FH_SHOTS, spc.FH_DUMPS, spc.FH_CARDS)
    keys = ["width", "height", "left", "right", "top", "bottom"]
    rng = {k: (min(r[3][k] for r in fh) - spc.TOL, max(r[3][k] for r in fh) + spc.TOL) for k in keys} if fh else {}
    FIGURES.mkdir(parents=True, exist_ok=True)
    placement = {"frosthaven": place, "cards_measured": n, "models": {}}
    for f in sorted(Path(renders).glob("*.png")):
        meta_p = f.with_suffix(".json")
        meta = json.loads(meta_p.read_text(encoding="utf-8")) if meta_p.exists() else None
        out, nums = compose_figure(Image.open(f), place, meta)
        reason = "no solid figure" if out is None else self_check(out, rng, nums.get("kind"))
        if reason:
            print(f"  {f.stem}: {reason}, keeps the close-up portrait")
            (FIGURES / f.name).unlink(missing_ok=True)
            continue
        out.save(FIGURES / f.name)
        placement["models"][f.stem] = nums
        print(f"  {f.stem}: box {nums['left']:.2f},{nums['top']:.2f} {nums['width']:.2f}x{nums['height']:.2f}")
    (FIGURES / "placement.json").write_text(json.dumps(placement, indent=1), encoding="utf-8")
    print(f"{len(placement['models'])} figures written to {FIGURES}")


def main():
    if "--renders" in sys.argv:
        figures(sys.argv[sys.argv.index("--renders") + 1])
        return
    gh, _build = find_gloomhaven()   # exits when Gloomhaven isn't installed
    models = summon_models()
    want = {f"Portrait_{m}".lower(): m for m in models}
    found, source = {}, {}
    bundles = sorted((gh / BUNDLES).glob("actor_portrats_assets_portrait_*.bundle")) + sorted((gh / BUNDLES).glob("dlc_*_misc_gui_assets_all*.bundle"))
    for path in bundles:
        env = UnityPy.load(str(path))
        names = {o.read_typetree()["m_Name"] for o in env.objects if o.type.name == "Sprite"}
        hits = {n for n in names if n.lower() in want and want[n.lower()] not in found}
        if not hits:
            continue
        for name, img in _sprites(env, hits).items():
            found[want[name.lower()]] = img
            source[want[name.lower()]] = f"{path.name} : {name}"
    OUT.mkdir(parents=True, exist_ok=True)
    place, n = frosthaven_placement()
    print(f"Frosthaven's figure placement ({n} cards measured): height {place['height']:.3f}, top {place['top']:.3f} of the mask")
    placement = {"frosthaven": place, "cards_measured": n, "models": {}}
    for model, img in sorted(found.items()):
        composed, nums = compose(img, place)
        composed.save(OUT / f"{model}.png")
        placement["models"][model] = dict(nums, source=source[model])
        print(f"  {model}.png <- {source[model]}  box {nums['left']:.2f},{nums['top']:.2f} {nums['width']:.2f}x{nums['height']:.2f}")
    (OUT / "placement.json").write_text(json.dumps(placement, indent=1), encoding="utf-8")
    print(f"{len(found)} of {len(models)} summon portraits written to {OUT}")
    for m in models:
        if m not in found:
            print(f"  no Gloomhaven portrait for {m} (the plugin uses the game's own)")


if __name__ == "__main__":
    main()

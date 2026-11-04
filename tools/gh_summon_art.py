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


def compose_figure(img, place):
    """A cut-out render placed by its alpha box: Frosthaven's median figure height and top margin, centred clear of the
    slant; narrowed to the clear width when wider."""
    img = img.convert("RGBA")
    bb = img.split()[3].point(lambda v: 255 if v > 16 else 0).getbbox()
    if bb is None:
        return None, None
    fig = img.crop(bb)
    lo, hi = spc.INSET, spc.SLANT * MASK_W
    h = place["height"] * MASK_H
    w = h * fig.width / fig.height
    if w > hi - lo:
        w = hi - lo
        h = w * fig.height / fig.width
    top = place["top"] * MASK_H + (place["height"] * MASK_H - h)   # a wide figure (bird, beast) stands on the same floor
    left = (lo + hi) / 2 - w / 2
    W, H = MASK_W * SCALE, MASK_H * SCALE
    fig = fig.resize((max(1, round(w * SCALE)), max(1, round(h * SCALE))), Image.LANCZOS)
    out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    out.alpha_composite(fig, (round(left * SCALE), round(top * SCALE)))
    return out, {"alpha_box": list(bb), "left": round(left / MASK_W, 3), "top": round(top / MASK_H, 3),
                 "width": round(w / MASK_W, 3), "height": round(h / MASK_H, 3)}


def figures(renders):
    place, n = frosthaven_placement()
    FIGURES.mkdir(parents=True, exist_ok=True)
    placement = {"frosthaven": place, "cards_measured": n, "models": {}}
    for f in sorted(Path(renders).glob("*.png")):
        out, nums = compose_figure(Image.open(f), place)
        if out is None:
            print(f"  {f.stem}: empty render, skipped")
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

"""Summon portraits for the ported classes' summon blocks, from the player's OWN Gloomhaven install.

Frosthaven draws a summon on its card in a portrait block (Returned Servant, Air Support): the summon's picture in an
angled frame at the left, its four stats beside it. Gloomhaven digital has a portrait per summon model, the one its
initiative track shows (actor_portrats_assets_portrait_<model>.bundle: Portrait_<Model>, 94x118; Jaws of the Lion's
in dlc_dlc1_misc_gui_assets_all.bundle). This writes one PNG per summon model used by either pack to
mods/gloomhaven/art/summons/<Model>.png (the art folder both packs share); the plugin (GHCardStyle.Summons) loads
them and falls back to the game's own summon portrait for a model with no file.

    python tools/gh_summon_art.py            (needs UnityPy and Pillow: pip install UnityPy Pillow)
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

ROOT = Path(__file__).resolve().parent.parent
PACKS = [ROOT / "mods" / "gloomhaven", ROOT / "mods" / "gloomhaven2e"]
OUT = ROOT / "mods" / "gloomhaven" / "art" / "summons"


def summon_models():
    """Every summon model either pack's HeroSummons name."""
    models = set()
    for pack in PACKS:
        for f in sorted((pack / "files" / "Global" / "HeroSummons").glob("*.yml")):
            m = re.search(r"^Model:\s*(\S+)", f.read_text(encoding="utf-8"), re.M)
            if m:
                models.add(m.group(1))
    return sorted(models)


def main():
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
    for model, img in sorted(found.items()):
        img.save(OUT / f"{model}.png")
        print(f"  {model}.png <- {source[model]}")
    print(f"{len(found)} of {len(models)} summon portraits written to {OUT}")
    for m in models:
        if m not in found:
            print(f"  no Gloomhaven portrait for {m} (the plugin uses the game's own)")


if __name__ == "__main__":
    main()

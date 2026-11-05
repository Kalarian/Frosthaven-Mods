"""Check the icons of our House Rules rows against the game's own icon list.

Our rows (ModRules.cs, `Icon = "..."`) take their sprite from UIInfoTools.genericIcons, the Sprite[] the game's own
House Rules rows use (GameSettingsService.GetRuleDTO -> UIInfoTools.GetGenericIcon). A name that isn't in that array
shows the game's pink "WIP" missing-sprite diamond (bench 2026-11-05: 11 of 17 rows did, because the names were picked
from every sprite in the bundle instead of from this array). This reads the array straight from the game's
misc_globalsettings bundle (the UIInfoTools MonoBehaviour has no type tree there, so the raw data is scanned for the
sprite array that holds the game's FH_Icon_CampaignRule_* sprites) and checks every name ModRules.cs uses.

  python tools/rule_icons.py           check (exit 1 on a missing name)
  python tools/rule_icons.py --list    print the array's names
"""

import re
import struct
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(Path(__file__).resolve().parent))


def generic_icons(game=None):
    """The sprite names of UIInfoTools.genericIcons, in array order (empty when the game or UnityPy is missing)."""
    try:
        import UnityPy
        import fh_mods
    except ImportError:
        return []
    bundle = Path(game or fh_mods.GAME) / "Frosthaven_Data" / "StreamingAssets" / "AssetBundles" / "Base" / "misc_globalsettings"
    if not bundle.exists():
        return []
    env = UnityPy.load(str(bundle))
    sprites = {o.path_id: o.read().m_Name for o in env.objects if o.type.name == "Sprite"}
    marker = {pid for pid, n in sprites.items() if n == "FH_Icon_CampaignRule_ReducedRandomness"}
    for o in env.objects:
        if o.type.name != "MonoBehaviour":
            continue
        raw = o.get_raw_data()
        if not any(struct.pack("<q", m) in raw for m in marker):
            continue
        # a Sprite[] is an int32 count, then count PPtrs (int32 file id, int64 path id)
        for i in range(0, len(raw) - 4, 4):
            n = struct.unpack_from("<i", raw, i)[0]
            if not 1 <= n <= 2000 or i + 4 + 12 * n > len(raw):
                continue
            ids = [struct.unpack_from("<q", raw, i + 8 + 12 * k)[0] for k in range(n)]
            if all(p in sprites for p in ids) and marker & set(ids):
                return [sprites[p] for p in ids]
    return []


def used_names():
    src = (ROOT / "plugins" / "FrosthavenMods" / "src" / "ModRules.cs").read_text(encoding="utf-8")
    return re.findall(r'Icon = "([^"]+)"', src)


def main():
    names = generic_icons()
    if not names:
        print("rule_icons: the game's icon list could not be read (game or UnityPy missing): nothing checked")
        return 0
    if "--list" in sys.argv:
        print("\n".join(names))
        return 0
    have = set(names)
    used = used_names()
    missing = [n for n in used if n not in have]
    for n in missing:
        print(f"MISSING {n}: not in UIInfoTools.genericIcons (the row would show the WIP diamond)")
    twice = sorted({n for n in used if used.count(n) > 1})
    for n in twice:
        print(f"TWICE {n}: two rows share this icon")
    print(f"rule_icons: {len(used)} row icons, {len(names)} sprites in genericIcons, {len(missing)} missing, {len(twice)} shared")
    return 1 if missing or twice else 0


if __name__ == "__main__":
    sys.exit(main())

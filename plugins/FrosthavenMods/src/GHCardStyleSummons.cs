using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ScenarioRuleLibrary;
using ScenarioRuleLibrary.YML;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FrosthavenMods
{
    /// <summary>
    /// A ported class's summon in Frosthaven's portrait block (deferred from 1.0; the user's card review). The card
    /// generator draws a summon as a title ("Summon Battle Bot") over a grey 2x2 grid of stats; Frosthaven's own summon
    /// cards (Returned Servant, Air Support, Let Them Come) draw the summon icon and its name in small capitals on a dark
    /// band, then the summon's picture in an angled frame at the left and its four stats in the class-coloured outline
    /// beside it, a short special (flying, wound, retaliate) in a third cell at the right.
    ///
    /// Frosthaven's block is a part of its hand-made card prefabs, so it is taken from one of them (the first Frosthaven
    /// card whose summon block has the third cell: Air Support) and copied, without its behaviour (localisation, tooltips,
    /// enhancement buttons, the colouriser): the picture is the summon's Gloomhaven portrait (tools/gh_summon_art.py,
    /// art\summons\&lt;Model&gt;.png; the game's own summon portrait when there is no file), the stats are the generator's,
    /// and the generator's own enhancement slots (the card's real ones, which the enhancer uses) are moved into the
    /// block where Frosthaven's sit. A special too long for the third cell is a text line under the row, as Frosthaven's Rallying Cry. A
    /// container this can't style (no Frosthaven block found, a summon shown without its stats) keeps the generator's.
    /// </summary>
    internal static partial class GHCardStyle
    {
        private const string SummonBlockName = "FHSummon";
        // Frosthaven's block (Returned Servant, Air Support): 466 wide, a 32 px title band over a 127 px row; the stats cell
        // 338 wide with no third cell, less the third cell's width with one (80 for an icon, 120 for a short text:
        // Endless Numbers)
        private const float SummonWidth = 466f, SummonTitle = 32f, SummonRow = 127f, SummonStats = 338f, SummonCellIcon = 80f,
            SummonCellText = 120f;
        // Frosthaven's text sizes in its summon blocks (carddump: Returned Servant, Air Support, Endless Numbers, Rallying Cry):
        // the name 16, the stats 18, an icon special 24, a text special 16 (down to 5 in the third cell, 13 under the row).
        // They are card sizes: in the block (whose units are card pixels) each is divided by the block's scale (set as
        // stored, they drew at the block's 63%: the 2026-11-04 capture)
        // Frosthaven's figure in the 115 x 127 mask (tools/summon_portrait_check.py over 11 of its summon cards: median
        // height 0.85, top 0.094; centred between the frame's 7 px outline band and its slanted edge at 80% of the width):
        // for a portrait with no pack file (the pack's files have it built in)
        private const float FigureHeight = 0.85f, FigureTop = 0.094f, FigureInset = 7f, FigureSlant = 0.80f;
        private const float SummonTitleText = 16f, SummonValueText = 18f, SummonIconText = 24f, SummonSpecialText = 16f,
            SummonCellMin = 5f, SummonLineMin = 13f;

        private static GameObject _fhSummon;
        private static float _fhSummonRetry;

        /// <summary>Frosthaven's summon block from its own card prefabs, copied once without its behaviour and kept
        /// inactive as the template every ported summon block is copied from.</summary>
        private static GameObject FHSummonTemplate()
        {
            if (_fhSummon != null) return _fhSummon;
            if (Time.realtimeSinceStartup < _fhSummonRetry) return null;
            _fhSummonRetry = Time.realtimeSinceStartup + 30f;   // a miss is cached for 30 s (no search per card)
            List<CharacterConfigUI> configs = UIInfoTools.Instance?.characterConfigsUI;
            if (configs == null) return null;
            SummonCardUI best = null;
            foreach (CharacterConfigUI cfg in configs)
            {
                if (cfg?.Cards == null) continue;
                foreach (CharacterConfigUI.AbilityCardConfigUI card in cfg.Cards)
                {
                    if (card.Prefab == null) continue;
                    foreach (SummonCardUI s in card.Prefab.GetComponentsInChildren<SummonCardUI>(true))
                    {
                        Transform cell = s.transform.Find("Summon/AdditionalStats");
                        if (s.transform.Find("Summon/SummonIcon/Mask") == null || s.transform.Find("Summon/SummonStatistics") == null || cell == null) continue;
                        if (best == null) best = s;
                        if (cell.Find("FH_UI_HUD_CARD_NonLocalizedText") != null) { best = s; break; }
                    }
                    if (best != null && best.transform.Find("Summon/AdditionalStats/FH_UI_HUD_CARD_NonLocalizedText") != null) break;
                }
                if (best != null && best.transform.Find("Summon/AdditionalStats/FH_UI_HUD_CARD_NonLocalizedText") != null) break;
            }
            // Frosthaven build 26406455 builds its own cards on a generic prefab: its configs' card prefabs may no longer
            // be referenced, so any loaded summon block will do (one lookup per 30 s at most, as above)
            if (best == null)
                best = Resources.FindObjectsOfTypeAll<SummonCardUI>().Where(s => s != null && s.transform.Find("Summon/SummonIcon/Mask") != null
                        && s.transform.Find("Summon/SummonStatistics") != null && s.transform.Find("Summon/AdditionalStats") != null)
                    .OrderByDescending(s => s.transform.Find("Summon/AdditionalStats/FH_UI_HUD_CARD_NonLocalizedText") != null).FirstOrDefault();
            if (best == null)
            {
                if (Reported.Add("summon-template")) Plugin.Log.LogWarning("Gloomhaven card style: no Frosthaven summon block found; summons keep the generator's grid");
                return null;
            }
            var holder = new GameObject("GHSummonTemplateHolder");
            holder.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(holder);
            GameObject copy = UnityEngine.Object.Instantiate(best.gameObject, holder.transform, false);
            copy.name = SummonBlockName;
            Strip(copy);
            _fhSummon = copy;
            Plugin.Log.LogInfo($"Gloomhaven card style: summon blocks copy Frosthaven's from {best.transform.root.name}");
            return _fhSummon;
        }

        /// <summary>Everything but the look goes: Frosthaven's listeners would write its own summon's name and stats back
        /// (localisation), its enhancement buttons and tooltips expect its card, its colouriser its class.</summary>
        private static void Strip(GameObject root)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true).ToList())
                if (t != null && t.name.EndsWith("'s Shadow", StringComparison.Ordinal)) UnityEngine.Object.DestroyImmediate(t.gameObject);
            // dependants first (a layout element on a text, a shadow on an image): repeat until nothing more goes
            for (int pass = 0; pass < 4; pass++)
                foreach (Component c in root.GetComponentsInChildren<Component>(true).ToList())
                {
                    // the layout groups go too: the block is laid out here, to Frosthaven's measured geometry (copied, its
                    // groups re-laid it out for their old sizes: a 20 px title band, a 72 px portrait, the 2026-11-04 capture)
                    if (c == null || c is Transform || c is CanvasRenderer || c is Graphic || c is TMP_SubMeshUI
                        || c is Mask || c is RectMask2D || c is CanvasGroup) continue;
                    try { UnityEngine.Object.DestroyImmediate(c); } catch (Exception) { }
                }
        }

        /// <summary>Each summon block of the half in Frosthaven's portrait block (see the class summary).</summary>
        private static void Summons(RectTransform half, RectTransform rows, float f, Color tint, CAction act)
        {
            var containers = rows.GetComponentsInChildren<SummonContainer>(true).ToList();
            if (containers.Count == 0) return;
            GameObject template = FHSummonTemplate();
            if (template == null) return;
            List<HeroSummonYMLData> summons = new List<HeroSummonYMLData>();
            try
            {
                if (act != null)
                    summons = CAbilityCard.GetActionAbilities(act).OfType<CAbilitySummon>().Select(a => a.SelectedSummonYMLData).Where(d => d != null).ToList();
            }
            catch (Exception) { }
            for (int i = 0; i < containers.Count; i++)
            {
                try { SummonBlock(containers[i], half, rows, f, tint, template, i < summons.Count ? summons[i] : summons.LastOrDefault()); }
                catch (Exception e) { if (Reported.Add("summon:" + _cardName)) Plugin.Log.LogWarning($"Gloomhaven card style: summon block {_cardName}: {e}"); }
            }
        }

        private static readonly Regex SummonTags = new Regex(@"<(/?size[^>]*|line-height[^>]*|align[^>]*|voffset[^>]*|pos[^>]*|/?nobr|br)>");
        private static readonly Regex FirstSprite = new Regex(@"<sprite name=""?\w+""?>");

        private static void SummonBlock(SummonContainer sc, RectTransform half, RectTransform rows, float f, Color tint, GameObject template, HeroSummonYMLData data)
        {
            var root = (RectTransform)sc.transform;
            Transform old = root.Find(SummonBlockName);
            if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
            Transform boxes = sc.SummonLT != null ? sc.SummonLT.transform.parent?.parent : null;   // SummonBoxesHolder
            if (boxes == null || !boxes.gameObject.activeSelf || sc.SummonLB == null || sc.SummonMT == null || sc.SummonMB == null) return;   // a summon shown without stats

            // what the generator wrote: the name after "Summon", each stat's value (the generator's text without its icon),
            // the special's rows
            string name = sc.SummonNameText != null ? sc.SummonNameText.text ?? "" : "";
            string prefix = CreateLayout.LocaliseText("$Summon$", skipWarnings: true);
            if (!string.IsNullOrEmpty(prefix) && name.StartsWith(prefix + " ", StringComparison.Ordinal)) name = name.Substring(prefix.Length + 1);
            string Value(GameObject cell)
            {
                TMP_Text t = cell.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(x => x.name == "Text Container");
                string s = SummonTags.Replace((t?.text ?? "").Replace("\n", " "), "");
                return FirstSprite.Replace(s, "", 1).Trim();
            }
            var special = new List<string>();
            if (sc.SummonR != null && sc.SummonR.activeSelf)
                foreach (TMP_Text t in sc.SummonR.GetComponentsInChildren<TMP_Text>(true))
                {
                    string s = SummonTags.Replace(t.text ?? "", "").Trim();
                    if (s.Length > 0) special.Add(s);
                }
            string specialText = string.Join("\n", special);
            string plain = Regex.Replace(Regex.Replace(specialText, "<sprite[^>]*>", "XX"), "<[^>]+>", "");
            // at most two icon rows in the third cell, as Frosthaven's Angry Spirits (flying, shield 2): three ran into the
            // badges (Lava Golem, the 4K capture)
            bool iconsOnly = special.Count > 0 && special.Count <= 2 && !Regex.IsMatch(plain.Replace("XX", ""), "[A-Za-z]") && special.All(s => Regex.Replace(Regex.Replace(s, "<sprite[^>]*>", "XX"), "<[^>]+>", "").Trim().Length <= 6);
            bool shortText = !iconsOnly && special.Count > 0 && plain.Replace("\n", " ").Trim().Length <= 20;   // Endless Numbers' "+1 attack for each bone shield": 18
            float cellW = iconsOnly ? SummonCellIcon : shortText ? SummonCellText : 0f;
            // a special too long for the third cell: a text line under the row, the block's full width (Frosthaven's
            // Rallying Cry, Barricade, Take No Prisoners: FH_UI_HUD_CARD_SimpleText 466 wide, 1 px under the row, 16 down to 13)
            bool below = special.Count > 0 && cellW == 0f;

            // the block, scaled to the half (its units are Frosthaven's card pixels, 466 wide)
            GameObject block = UnityEngine.Object.Instantiate(template, root, false);
            block.name = SummonBlockName;
            block.SetActive(true);   // the template is kept inactive
            var brt = (RectTransform)block.transform;
            float unit = root.InverseTransformVector(half.TransformVector(new Vector3(f, 0, 0))).magnitude;   // container units per measured px
            // the block's own size is Frosthaven's 466 x 159 (in its prefab the root is stretched by the card's layout,
            // so its rect there says nothing: the first capture scaled a 0-wide root 466 times)
            brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 0.5f);
            brt.pivot = new Vector2(0.5f, 1f);
            brt.sizeDelta = new Vector2(SummonWidth, SummonTitle + SummonRow);
            float k = unit;
            brt.localScale = new Vector3(k, k, 1f);
            TMP_SpriteAsset sprites = sc.SummonNameText != null ? sc.SummonNameText.spriteAsset : null;

            // title band: Frosthaven's summon icon and the name
            // sizes set outright: the copied texts drew at 60% of Frosthaven's (their stored sizes aren't what its prefab shows)
            if (block.transform.Find("SummonIconTittle/SummonTitle")?.GetComponent<TMP_Text>() is TMP_Text title)
            {
                title.enableAutoSizing = false;
                title.fontSize = SummonTitleText / k;
                title.text = name;
                title.ForceMeshUpdate();
            }
            if (block.transform.Find("SummonIconTittle/Status") is Transform status) status.gameObject.SetActive(false);

            // the picture: a pack portrait is the mask itself (tools/gh_summon_art.py placed the portrait in it as
            // Frosthaven places its figures, measured by tools/summon_portrait_check.py), so it fills the mask; the game's
            // own portrait (no pack file) gets the same measured box. Before: the portrait covered the mask and ran out of
            // it, a zoomed head (the user, 2026-11-04)
            if (block.transform.Find("Summon/SummonIcon/Mask/Icon")?.GetComponent<Image>() is Image pic && pic.transform.parent is RectTransform mask)
            {
                Sprite portrait = SummonPortrait(data, out bool composed);
                pic.gameObject.SetActive(portrait != null);
                if (portrait != null)
                {
                    pic.sprite = portrait;
                    pic.preserveAspect = false;
                    pic.color = Color.white;
                    Box(mask, 0f, 0f, 115f, SummonRow);
                    var prt = pic.rectTransform;
                    prt.localScale = Vector3.one;
                    if (composed) Box(pic.transform, 0f, 0f, 115f, SummonRow);
                    else
                    {
                        float h = FigureHeight * SummonRow, w = h * portrait.rect.width / Mathf.Max(1f, portrait.rect.height);
                        Box(pic.transform, (FigureInset + FigureSlant * 115f) / 2f - w / 2f, FigureTop * SummonRow, w, h);
                    }
                }
            }

            // the stats: values, and the card's own slots where Frosthaven's placeholder slot is
            Transform stats = block.transform.Find("Summon/SummonStatistics");
            void Stat(string cellName, GameObject from)
            {
                Transform cell = stats?.Find(cellName);
                if (cell == null) return;
                if (cell.Find("Text (TMP)")?.GetComponent<TMP_Text>() is TMP_Text value)
                {
                    if (sprites != null) value.spriteAsset = sprites;
                    value.enableAutoSizing = false;
                    value.fontSize = SummonValueText / k;
                    value.text = Value(from);
                    // centred in its 36 px box on the cell's middle line, as Frosthaven's: a left alignment put the digit and the
                    // "-" against the icon (the 2026-11-04 03:30 capture), a baseline put the "-" low like "_"
                    value.alignment = TextAlignmentOptions.Midline;
                    value.enableWordWrapping = false;
                    value.overflowMode = TextOverflowModes.Overflow;
                    value.ForceMeshUpdate();
                }
                Transform slot = cell.Find("FH_UI_HUD_CARD_Enhancement");
                RectTransform mine = from.transform.Find("EnhancementContainer") as RectTransform;
                bool hasSlot = mine != null && mine.Cast<Transform>().Any(c => c.gameObject.activeSelf);
                if (slot == null) { if (mine != null) mine.gameObject.SetActive(false); return; }
                slot.gameObject.SetActive(hasSlot);
                foreach (Graphic g in slot.GetComponents<Graphic>()) g.enabled = false;   // Frosthaven's empty frame: the card's own goes in it
                if (!hasSlot) return;
                Box(slot, 62f, 0f, 32f, 48f);
                Vector3 was = mine.lossyScale;   // the generator's slot on the card, before the move
                mine.SetParent(slot, false);
                mine.anchorMin = mine.anchorMax = new Vector2(0f, 0.5f);
                mine.pivot = new Vector2(0f, 0.5f);
                mine.anchoredPosition = Vector2.zero;
                // the block's units are Frosthaven's card pixels: Frosthaven's 32 px slot for the generator's 26
                // Frosthaven's 32 px slot for the generator's 26: its size on the card times that, whatever the block's scale
                Vector3 ps = slot.lossyScale;
                mine.localScale = new Vector3(was.x * SlotSize / GeneratorSlot / Mathf.Max(0.0001f, ps.x), was.y * SlotSize / GeneratorSlot / Mathf.Max(0.0001f, ps.y), 1f);
                var le = mine.GetComponent<LayoutElement>() ?? mine.gameObject.AddComponent<LayoutElement>();
                le.ignoreLayout = true;
            }
            Stat("HealthIconNumber", sc.SummonLT);
            Stat("AttackIconNumber", sc.SummonLB);
            Stat("MoveIconNumber", sc.SummonMT);
            Stat("RangeIconNumber", sc.SummonMB);
            // Frosthaven's health icon is its max-life heart (the generator's was the heal drop; the cell's own icon is kept)

            // the class colour on the outline and the third cell's frame, as Frosthaven's colouriser paints its own
            if (stats?.Find("Frame")?.GetComponent<Image>() is Image frame) frame.color = tint;
            Transform third = block.transform.Find("Summon/AdditionalStats");
            if (third?.Find("Frame")?.GetComponent<Image>() is Image thirdFrame) thirdFrame.color = tint;
            float statsW = SummonStats - cellW;
            if (stats?.GetComponent<LayoutElement>() is LayoutElement sle) { sle.preferredWidth = statsW; sle.minWidth = statsW; }
            if (stats is RectTransform srt) srt.sizeDelta = new Vector2(statsW, srt.sizeDelta.y);
            if (third != null)
            {
                third.gameObject.SetActive(cellW > 0f);
                if (cellW > 0f)
                {
                    if (third.GetComponent<LayoutElement>() is LayoutElement tle) { tle.preferredWidth = cellW; tle.minWidth = cellW; }
                    if (third is RectTransform trt) trt.sizeDelta = new Vector2(cellW, trt.sizeDelta.y);
                    TMP_Text text = third.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
                    if (text != null)
                    {
                        if (sprites != null) text.spriteAsset = sprites;
                        text.text = specialText;
                        text.enableWordWrapping = !iconsOnly;
                        text.enableAutoSizing = false;
                        text.fontSize = (iconsOnly ? SummonIconText : SummonSpecialText) / k;
                        text.alignment = TextAlignmentOptions.Center;
                        if (!iconsOnly)
                        {
                            text.enableAutoSizing = true;
                            text.fontSizeMax = SummonSpecialText / k;
                            text.fontSizeMin = SummonCellMin / k;   // Frosthaven's own cell text goes down to 5
                        }
                        text.ForceMeshUpdate();
                    }
                }
            }
            float height = SummonTitle + SummonRow;
            if (block.transform.Find("FH_UI_HUD_CARD_SimpleText") is Transform simple) simple.gameObject.SetActive(false);
            if (below)
            {
                // a copy of the third cell's text (that one draws; the prefab's own line under the row didn't draw at all in
                // the capture), in the card font, white, centred, at Frosthaven's size
                TMP_Text cellText = block.transform.Find("Summon/AdditionalStats")?.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
                GameObject go = cellText != null ? UnityEngine.Object.Instantiate(cellText.gameObject, block.transform, false)
                    : new GameObject("GHSummonText", typeof(RectTransform), typeof(TextMeshProUGUI));
                go.name = "GHSummonText";
                go.SetActive(true);
                if (go.transform.parent != block.transform) go.transform.SetParent(block.transform, false);
                var t = go.GetComponent<TMP_Text>();
                if (_font != null) t.font = _font;
                if (sprites != null) t.spriteAsset = sprites;
                t.color = Color.white;
                t.raycastTarget = false;
                t.enableWordWrapping = true;
                t.overflowMode = TextOverflowModes.Overflow;
                t.alignment = TextAlignmentOptions.Top;
                t.enableAutoSizing = false;
                t.fontSize = SummonSpecialText / k;
                // one running text, as Frosthaven's line ("All allies within 2 add +1 attack to one of their attacks each
                // turn"): the generator's rows one per line made Conjured Aid's "Performs / heal 2 / range 2 / at end of
                // turn" four lines down to the half's bottom (the 4K capture)
                string line = string.Join(" ", special);
                t.text = line;
                float th = t.GetPreferredValues(line, SummonWidth - 8f, float.PositiveInfinity).y;
                // a long one is set smaller (to 13, as Frosthaven's line) before it takes a fourth line
                if (th > 3.2f * t.fontSize * 1.2f)
                {
                    t.fontSize = SummonLineMin / k;
                    th = t.GetPreferredValues(line, SummonWidth - 8f, float.PositiveInfinity).y;
                }
                Box(go.transform, 4f, height + 1f, SummonWidth - 8f, th);
                t.ForceMeshUpdate();
                height += 1f + th;
            }
            LayoutBlock(block.transform, name, cellW, statsW);
            // a sliced or tiled picture's border is drawn in its own units: the block's are card pixels (scale k), not the
            // card units Frosthaven's prefab was drawn in, so its frame's border (the portrait panel and its slant: 65 px
            // where Frosthaven's is 105, cutting the portrait's right side, capture 8), the third cell's 4 px border and
            // the title band drew at k. Each multiplier is scaled by k, as the texts are (the copy is fresh each time)
            foreach (Image img in block.GetComponentsInChildren<Image>(true))
                if (img.type == Image.Type.Sliced || img.type == Image.Type.Tiled)
                    img.pixelsPerUnitMultiplier *= k;
            brt.sizeDelta = new Vector2(SummonWidth, height);

            // the generator's pieces go; the container is the block's size (Relayout stacks it by its rect)
            if (sc.SummonNameText != null) sc.SummonNameText.gameObject.SetActive(false);
            boxes.gameObject.SetActive(false);
            foreach (LayoutGroup g in root.GetComponents<LayoutGroup>()) g.enabled = false;
            foreach (ContentSizeFitter c in root.GetComponents<ContentSizeFitter>()) c.enabled = false;
            root.sizeDelta = new Vector2(root.sizeDelta.x, height * unit);
            // centred on the half, from the container's top (the container itself sat off centre: the first capture)
            Rect cr = In(root, half);
            brt.localPosition = root.InverseTransformPoint(half.TransformPoint(new Vector3(half.rect.center.x, cr.yMax, 0f)));
            if (Reported.Add($"summonblock:{_cardName}:{half.name}:{name}"))
                Plugin.Log.LogInfo($"Gloomhaven card style: summon block {_cardName}/{half.name} \"{name}\" ({data?.Model ?? "no data"}, picture {(SummonPortrait(data) != null ? "yes" : "none")}), special {(iconsOnly ? "icons" : shortText ? "text cell" : below ? "below" : "none")}, scale {k:0.###}");
        }

        /// <summary>A piece at x, y (from its parent's top left) and w x h, in the block's units (Frosthaven's card px).</summary>
        private static void Box(Transform t, float x, float y, float w, float h)
        {
            if (!(t is RectTransform rt)) return;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            // its own scale is kept (Frosthaven's texts are scaled in its prefab: reset, they drew at 60%), the size in it
            Vector3 sc = rt.localScale;
            rt.sizeDelta = new Vector2(w / Mathf.Max(0.0001f, Mathf.Abs(sc.x)), h / Mathf.Max(0.0001f, Mathf.Abs(sc.y)));
            rt.anchoredPosition = new Vector2(x, -y);
        }

        /// <summary>Frosthaven's block laid out by hand, to Returned Servant / Air Support measured (carddump, block at 19,221
        /// on the card): a 32 px title band, the summon icon and name centred 9 px apart; the 127 px row from y 31: the
        /// picture 115 wide (its shadow 147), the stats from x 128, the outline from the block's left, each stat cell 8 px in
        /// (16 narrower than half the stats), 64 px apart: its icon 26x40, the value 25 px in, the slot 62 px in; a third cell
        /// after the stats.</summary>
        private static void LayoutBlock(Transform block, string name, float cellW, float statsW)
        {
            Transform band = block.Find("SummonIconTittle");
            Box(band, 0f, 0f, SummonWidth, SummonTitle);
            TMP_Text title = band?.Find("SummonTitle")?.GetComponent<TMP_Text>();
            float tw = title != null ? Mathf.Min(SummonWidth - 60f, title.GetPreferredValues(name, float.PositiveInfinity, float.PositiveInfinity).x + 2f) : 200f;
            float x0 = (SummonWidth - (32f + 9f + tw)) / 2f;
            Box(band?.Find("SummonIcon"), x0, 0f, 32f, 32f);
            if (title != null) { Box(title.transform, x0 + 41f, 0f, tw, SummonTitle); title.enableWordWrapping = false; title.alignment = TextAlignmentOptions.Left; }
            Transform row = block.Find("Summon");
            Box(row, 0f, SummonTitle - 1f, SummonWidth, SummonRow);
            Box(row?.Find("Static"), 0f, 0f, SummonWidth, SummonRow);
            Box(row?.Find("Static/Background"), 0f, 5f, SummonWidth, SummonRow - 9f);
            Box(row?.Find("SummonIcon"), 0f, 0f, 115f, SummonRow);
            Box(row?.Find("SummonIcon/Image"), 0f, 0f, 147f, SummonRow);
            Transform stats = row?.Find("SummonStatistics");
            Box(stats, 128f, 0f, statsW, SummonRow);
            Box(stats?.Find("Frame"), -128f, 0f, statsW + 128f, SummonRow);
            float cw = statsW / 2f - 16f;
            var cells = new[] { ("HealthIconNumber", 8f, 8f), ("AttackIconNumber", 8f, 72f), ("MoveIconNumber", statsW / 2f + 8f, 8f), ("RangeIconNumber", statsW / 2f + 8f, 72f) };
            foreach (var (cellName, cx, cy) in cells)
            {
                Transform cell = stats?.Find(cellName);
                if (cell == null) continue;
                Box(cell, cx, cy, cw, 48f);
                Box(cell.Find("IconContainer"), 0f, 0f, 26f, 48f);
                bool wide = cellName == "AttackIconNumber" || cellName == "RangeIconNumber";
                Box(cell.Find("IconContainer/Icon"), wide ? -3f : 0f, 4f, wide ? 32f : 26f, 40f);
                Box(cell.Find("Text (TMP)"), 25f, 0f, 36f, 48f);
            }
            if (cellW > 0f && row?.Find("AdditionalStats") is Transform third)
            {
                Box(third, 128f + statsW, 0f, cellW, SummonRow);
                Box(third.Find("Frame"), 0f, 5f, cellW, SummonRow - 9f);
                foreach (TMP_Text t in third.GetComponentsInChildren<TMP_Text>(true)) Box(t.transform, 4f, 0f, cellW - 8f, SummonRow);
            }
        }

        private static readonly Dictionary<string, Sprite> SummonPortraits = new Dictionary<string, Sprite>();

        /// <summary>The summon's picture: its Gloomhaven portrait (art\summons\&lt;Model&gt;.png in a pack), else the game's
        /// own summon portrait (what its initiative token shows).</summary>
        private static readonly HashSet<string> ComposedPortraits = new HashSet<string>();

        private static Sprite SummonPortrait(HeroSummonYMLData data) => SummonPortrait(data, out _);

        private static Sprite SummonPortrait(HeroSummonYMLData data, out bool composed)
        {
            composed = false;
            if (data == null) return null;
            string key = data.Model ?? data.ID ?? "";
            if (SummonPortraits.TryGetValue(key, out Sprite cached)) { composed = ComposedPortraits.Contains(key); return cached; }
            Sprite sprite = null;
            // the rendered whole figure (art\summons_figure, tools/gh_summon_art.py --renders) first, else the close-up
            // portrait (art\summons); both are composed to the mask
            if (!string.IsNullOrEmpty(data.Model))
                foreach (string folder in new[] { "summons_figure", "summons" })
                {
                    foreach (GHClasses.Pack pack in GHClasses.Packs)
                    {
                        string dir = Path.Combine(pack.Folder, "art", folder);
                        if (!File.Exists(Path.Combine(dir, data.Model + ".png"))) continue;
                        sprite = GHClasses.Picture(dir, data.Model, null);
                        if (sprite != null) { ComposedPortraits.Add(key); composed = true; break; }
                    }
                    if (sprite != null) break;
                }
            if (sprite == null)
                try { sprite = UIInfoTools.GetSummonPortrait(data.ID, data.Model, out _); } catch (Exception) { }
            SummonPortraits[key] = sprite;
            return sprite;
        }
    }
}

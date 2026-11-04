using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using FHGUI;
using FHGUI.DTO;
using FHGUI.Elements;
using FHGUI.Services;
using HarmonyLib;
using ScenarioRuleLibrary;
using UnityEngine;
using UnityEngine.UI;

namespace FrosthavenMods
{
    /// <summary>
    /// Campaign-long battle stats: every scenario's numbers (the game's 8 rows and ours) are added to a running total per
    /// character, and the Statistics page gets "This scenario" / "Campaign" buttons to switch the table. A scenario is
    /// staged when its results screen opens and counted when the game commits the outcome (where StatsExport writes the
    /// battle record), so the totals count exactly the scenarios that have a record.
    ///
    /// Storage: FrosthavenMods\stats\campaign-&lt;campaign name&gt;.txt in the game folder, one per campaign, plain lines
    /// ("scenario &lt;key&gt;" for each scenario already counted, "stat &lt;character&gt; &lt;name&gt; &lt;value&gt;"). Not beside the
    /// save: the game only reaches its save folder asynchronously, and a co-op client doesn't have the host's save. Each
    /// player keeps their own totals. A character is "class|name", so a retired character and a later one of the same
    /// class stay apart. The game's own lifetime records (CPlayerRecords) are never updated by the game (its UpdateStats
    /// has no callers), so there was nothing to seed from: totals start with the first scenario played with the mod.
    ///
    /// History, for tools/campaign_stats.py (the campaign stats page): each scenario also gets a "game" line (key, time,
    /// level ID, result, rounds, scenario level) and one "perf" line per character and row (key, character, character
    /// level, row, numerator, denominator). "label" lines name the game's own rows; "row" lines (rewritten on every save)
    /// describe our rows: section, how they add up over a campaign, number format, whether they're a ratio.
    /// </summary>
    [HarmonyPatch]
    internal static class CampaignStats
    {
        private const string Played = "scenarios", Vanilla = "v:";

        private static string _file;
        private static readonly HashSet<string> Counted = new HashSet<string>();
        private static readonly Dictionary<string, Dictionary<string, double>> Totals = new Dictionary<string, Dictionary<string, double>>();
        private static readonly List<string> History = new List<string>();
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>();
        private static EResult _outcome;

        /// <summary>The scenario's result, as the game passes it when it builds the results screen.</summary>
        [HarmonyPatch(typeof(ScenarioResultViewService), nameof(ScenarioResultViewService.GetBattleResultDTO))]
        [HarmonyPrefix]
        private static void RememberOutcome(EResult outcome) => _outcome = outcome;

        // The current Statistics page: its columns and the game's own rows, to build the campaign table from.
        private static List<string> _characters = new List<string>();
        private static List<DebriefingTableDTO.Header> _columnHeaders = new List<DebriefingTableDTO.Header>();
        private static List<DebriefingTableDTO.Header> _vanillaHeaders = new List<DebriefingTableDTO.Header>();
        private static List<string> _vanillaKeys = new List<string>();

        // ---- recording

        /// <summary>One scenario's numbers, waiting for the game to commit the outcome: what it adds to each character's
        /// totals, its history lines and labels. Built when the results screen opens, counted at commit.</summary>
        private sealed class Pending
        {
            public string File, Key;
            public EResult Outcome;
            public ScenarioState State;
            public readonly List<(string Character, string Name, double Value, BattleStats.Agg Agg)> Adds = new List<(string, string, double, BattleStats.Agg)>();
            public readonly List<string> History = new List<string>();
            public readonly Dictionary<string, string> Labels = new Dictionary<string, string>();
        }

        private static Pending _pending;

        /// <summary>Called by BattleStats while the scenario table is built (before our rows are added to it). The scenario
        /// is staged here, not counted: the game commits an outcome later (SaveData.EndScenario), and quitting or crashing
        /// on the results screen commits nothing, so it is counted only then (Commit, called where StatsExport writes the
        /// scenario's battle record), and totals and records stay in step.</summary>
        internal static void Record(BattleResultDTO results, List<CPlayerStatsScenario> columns, DebriefingTableDTO vanillaTable)
        {
            try
            {
                Load();
                _characters = results.IndividualRewards.Select(h => CharacterKey(h.BattleStats?.CharacterID ?? h.ClassID)).ToList();
                _columnHeaders = vanillaTable.ColumHeaders.ToList();
                _vanillaHeaders = vanillaTable.RowHeaders.ToList();
                _vanillaKeys = results.IndividualRewards.FirstOrDefault()?.BattleStats?.GetBattleStats().Select(b => b.NameKey).ToList() ?? new List<string>();

                string key = ScenarioKey(columns);
                if (_file == null || Counted.Contains(key) || (_pending != null && _pending.Key == key && _pending.File == _file)) return; // the page is built more than once per scenario
                var p = new Pending { File = _file, Key = key, Outcome = _outcome, State = ScenarioManager.CurrentScenarioState };
                for (int c = 0; c < _characters.Count; c++)
                {
                    CPlayerStatsScenario s = c < columns.Count ? columns[c] : null;
                    if (s == null) continue;
                    string ch = _characters[c];
                    p.Adds.Add((ch, Played, 1, BattleStats.Agg.Sum));
                    foreach (HeroBattleStatDTO.BattleStat b in results.IndividualRewards[c].BattleStats?.GetBattleStats() ?? Enumerable.Empty<HeroBattleStatDTO.BattleStat>())
                        p.Adds.Add((ch, Vanilla + b.NameKey, b.Current, BattleStats.Agg.Sum));
                    foreach (BattleStats.Row row in BattleStats.AllRows.Where(r => !r.Section))
                    {
                        p.Adds.Add((ch, row.Label, row.Num(s), row.Agg));
                        if (row.Den != null) p.Adds.Add((ch, row.Label + "/den", row.Den(s), BattleStats.Agg.Sum));
                    }
                }
                AddHistory(p, key, results, columns);
                _pending = p;
                Plugin.Log.LogInfo($"Battle stats: scenario ({_outcome}) staged for the campaign totals; counted once the game commits it");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Battle stats: could not update the campaign totals: " + e);
            }
        }

        /// <summary>The game committed an outcome (called by StatsExport where it writes the battle record: SaveData.
        /// EndScenario, or a lost scenario retried from its results screen): the staged scenario is added to the campaign
        /// totals when the outcome is the staged one; any other outcome drops it.</summary>
        internal static void Commit(EResult result, string why, bool retry = false)
        {
            Pending p = _pending;
            _pending = null;
            if (p == null) return;
            try
            {
                // a retry counts only the loss of the scenario being retried (as StatsExport's record)
                if (result != p.Outcome || (retry && !ReferenceEquals(ScenarioManager.CurrentScenarioState, p.State)))
                {
                    Plugin.Log.LogInfo($"Battle stats: staged campaign totals ({p.Outcome}) dropped (the scenario ended as {result})");
                    return;
                }
                Load();
                if (_file == null || _file != p.File || Counted.Contains(p.Key)) return;
                foreach (var a in p.Adds) Add(For(a.Character), a.Name, a.Value, a.Agg);
                History.AddRange(p.History);
                foreach (var l in p.Labels) Labels[l.Key] = l.Value;
                Counted.Add(p.Key);
                Save();
                Plugin.Log.LogInfo($"Battle stats: scenario added to the campaign totals ({why}; {Counted.Count} so far)");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Battle stats: could not update the campaign totals: " + e);
            }
        }

        private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

        private static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

        private static void AddHistory(Pending p, string key, BattleResultDTO results, List<CPlayerStatsScenario> columns)
        {
            ScenarioState state = ScenarioManager.CurrentScenarioState;
            p.History.Add(string.Join("\t", "game", key, DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Clean(state?.ID), _outcome.ToString(), state?.RoundNumber ?? 0, state?.Level ?? 0));
            for (int i = 0; i < _vanillaHeaders.Count && i < _vanillaKeys.Count; i++)
                p.Labels[Vanilla + _vanillaKeys[i]] = Clean(_vanillaHeaders[i].Text);
            for (int c = 0; c < _characters.Count; c++)
            {
                CPlayerStatsScenario s = c < columns.Count ? columns[c] : null;
                if (s == null) continue;
                string ch = _characters[c], level = (results.IndividualRewards[c].CharacterDTO?.Level ?? 0).ToString(CultureInfo.InvariantCulture);
                void Perf(string row, double num, double? den) =>
                    p.History.Add(string.Join("\t", "perf", key, ch, level, row, Num(num), den.HasValue ? Num(den.Value) : ""));
                foreach (HeroBattleStatDTO.BattleStat b in results.IndividualRewards[c].BattleStats?.GetBattleStats() ?? Enumerable.Empty<HeroBattleStatDTO.BattleStat>())
                    Perf(Vanilla + b.NameKey, b.Current, null);
                foreach (BattleStats.Row row in BattleStats.AllRows.Where(r => !r.Section))
                    Perf(row.Label, row.Num(s), row.Den != null ? row.Den(s) : (double?)null);
            }
        }

        private static void Add(Dictionary<string, double> t, string name, double value, BattleStats.Agg agg)
        {
            t.TryGetValue(name, out double old);
            t[name] = agg == BattleStats.Agg.Max ? Math.Max(old, value) : old + value;
        }

        private static Dictionary<string, double> For(string character)
        {
            if (!Totals.TryGetValue(character, out Dictionary<string, double> t)) Totals[character] = t = new Dictionary<string, double>();
            return t;
        }

        /// <summary>"class|name" of the party member with this class.</summary>
        private static string CharacterKey(string classID)
        {
            var c = ScenarioResultViewService.Party?.SelectedCharacters?.FirstOrDefault(m => m.CharacterID == classID);
            return (classID ?? "?") + "|" + (c?.CharacterName ?? "");
        }

        /// <summary>Tells scenarios apart: the scenario, its seed and length, and how much happened in it.</summary>
        private static string ScenarioKey(List<CPlayerStatsScenario> columns)
        {
            ScenarioState state = ScenarioManager.CurrentScenarioState;
            string what = string.Join(",", columns.Where(s => s != null).Select(s => $"{s.CharacterID}:{s.RoundsPlayed}:{s.DamageDealt?.Count ?? 0}:{s.Abilities?.Count ?? 0}"));
            return $"{state?.ID}/{state?.Seed}/{state?.RoundNumber}/{what}".Replace(' ', '_');
        }

        // ---- the file

        private static void Load()
        {
            string campaign = SaveData.Instance?.Global?.CurrentAdventureData?.PartyName;
            if (string.IsNullOrEmpty(campaign)) { _file = null; return; }
            string safe = new string(campaign.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
            string file = Path.Combine(Paths.GameRootPath, "FrosthavenMods", "stats", "campaign-" + safe + ".txt");
            if (file == _file) return;
            _file = file;
            Counted.Clear();
            Totals.Clear();
            History.Clear();
            Labels.Clear();
            if (!File.Exists(file)) return;
            foreach (string line in File.ReadAllLines(file))
            {
                string[] p = line.Split('\t');
                if (p.Length == 2 && p[0] == "scenario") Counted.Add(p[1]);
                else if (p[0] == "game" || p[0] == "perf") History.Add(line);
                else if (p.Length == 3 && p[0] == "label") Labels[p[1]] = p[2];
                else if (p.Length == 4 && p[0] == "stat" && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    For(p[1])[p[2]] = v;
            }
        }

        private static void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            var sb = new StringBuilder();
            sb.AppendLine("# Frosthaven Mods campaign battle stats (written by the mod; one line per value)");
            foreach (string key in Counted) sb.Append("scenario\t").AppendLine(key);
            foreach (var character in Totals)
                foreach (var stat in character.Value)
                    sb.Append("stat\t").Append(character.Key).Append('\t').Append(stat.Key).Append('\t')
                        .AppendLine(stat.Value.ToString(CultureInfo.InvariantCulture));
            foreach (var label in Labels) sb.Append("label\t").Append(label.Key).Append('\t').AppendLine(label.Value);
            string section = "";
            foreach (BattleStats.Row row in BattleStats.AllRows)
            {
                if (row.Section) { section = row.Label; continue; }
                sb.AppendLine(string.Join("\t", "row", row.Label, section, row.Agg.ToString(), row.Format, row.Den != null ? "ratio" : "count"));
            }
            foreach (string line in History) sb.AppendLine(line);
            File.WriteAllText(_file, sb.ToString());
        }

        // ---- the campaign table

        /// <summary>A character's campaign total, with the staged scenario folded in when it belongs to this campaign file
        /// (the Campaign view on a results screen includes the scenario on screen; it is saved only at commit).</summary>
        private static double Get(string character, string name)
        {
            double v = Totals.TryGetValue(character, out Dictionary<string, double> t) && t.TryGetValue(name, out double x) ? x : 0;
            Pending p = _pending;
            if (p != null && p.File == _file && !Counted.Contains(p.Key))
                foreach (var a in p.Adds)
                    if (a.Character == character && a.Name == name) v = a.Agg == BattleStats.Agg.Max ? Math.Max(v, a.Value) : v + a.Value;
            return v;
        }

        private static DebriefingTableDTO BuildCampaignTable()
        {
            Load();
            var played = new BattleStats.Row { Label = "Scenarios played" };
            var rows = new List<(DebriefingTableDTO.Header Header, BattleStats.Row Row, Func<string, double?> Value)>
            {
                (new DebriefingTableDTO.Header { Text = played.Label, Icon = UIInfoTools.Instance.GetBattleStatIcon("XPGained") }, played, ch => Get(ch, Played)),
            };
            for (int i = 0; i < _vanillaHeaders.Count && i < _vanillaKeys.Count; i++)
            {
                string name = Vanilla + _vanillaKeys[i];
                rows.Add((_vanillaHeaders[i], new BattleStats.Row { Label = _vanillaHeaders[i].Text }, ch => Get(ch, name)));
            }
            foreach (BattleStats.Row row in BattleStats.AllRows)
            {
                BattleStats.Row r = row;
                rows.Add((new DebriefingTableDTO.Header { Text = r.Label, Icon = BattleStats.IconOf(r) }, r,
                    ch => r.Section ? null : r.Value(Get(ch, r.Label), Get(ch, r.Label + "/den"))));
            }
            var table = new DebriefingTableDTO
            {
                ColumHeaders = _columnHeaders.ToList(),
                RowHeaders = rows.Select(x => x.Header).ToList(),
                Cells = new DebriefingTableDTO.Cell[rows.Count, _columnHeaders.Count],
            };
            for (int r = 0; r < rows.Count; r++)
                BattleStats.FillRow(table.Cells, r, rows[r].Row, Enumerable.Range(0, _columnHeaders.Count)
                    .Select(c => c < _characters.Count ? rows[r].Value(_characters[c]) : null).ToList());
            return table;
        }

        // ---- "This scenario" / "Campaign" buttons on the Statistics page

        private const string ScenarioButton = "FrosthavenMods_StatsScenario", CampaignButton = "FrosthavenMods_StatsCampaign";
        private const float Scale = 0.55f, Gap = 10f, Right = 30f, InactiveAlpha = 0.45f;

        private static DebriefingTableDTO _scenarioTable;
        private static bool _switching;

        [HarmonyPatch(typeof(UIDebriefingBattleStats), nameof(UIDebriefingBattleStats.Init))]
        [HarmonyPostfix]
        private static void AddButtons(UIDebriefingBattleStats __instance, UIDebriefingBattleStats.Params @params)
        {
            if (_switching || !ModRules.IsOn(ModRules.BattleStats)) return;
            GiveResourcesPatches.Safe("add the campaign stats buttons", () =>
            {
                _scenarioTable = @params.TableData; // a new Statistics page always opens on this scenario
                Transform header = __instance.transform.Find("Header");
                if (header == null) return;
                FHButton scenario = Button(__instance, header, ScenarioButton, "This scenario", 1);
                FHButton campaign = Button(__instance, header, CampaignButton, "Campaign", 0);
                Show(__instance, campaign: false);
            });
        }

        private static FHButton Button(UIDebriefingBattleStats page, Transform header, string name, string text, int slot)
        {
            Transform existing = header.Find(name);
            FHButton button = existing != null ? existing.GetComponent<FHButton>() : null;
            if (button == null)
            {
                FHButton template = Template(page);
                button = ButtonCopy.Make(template, header, name, text, () => { });
                if (button == null) return null;
                var layout = button.GetComponent<LayoutElement>() ?? button.gameObject.AddComponent<LayoutElement>();
                layout.ignoreLayout = true;
                var rt = (RectTransform)button.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
                rt.pivot = new Vector2(1f, 0.5f);
                rt.localScale = new Vector3(Scale, Scale, 1f);
                float width = rt.rect.width * Scale;
                rt.anchoredPosition = new Vector2(-Right - slot * (width + Gap), 0f);
                UiDump.Once("Statistics page header (with buttons)", header);
            }
            bool isCampaign = name == CampaignButton;
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => GiveResourcesPatches.Safe("switch the stats view", () => Show(page, isCampaign)));
            return button;
        }

        /// <summary>A text button to copy: the debrief screen's own footer button ("FH_ButtonBar_Common"). When the page
        /// is set up, that part of the screen is still switched off, so the search includes inactive objects, then any
        /// loaded copy of that button, then any text button on the screen.</summary>
        private static FHButton Template(Component near)
        {
            bool Bar(FHButton b) => b != null && b.name.StartsWith("FH_ButtonBar_Common");
            FHButton[] onScreen = near.transform.root.GetComponentsInChildren<FHButton>(true);
            FHButton template = onScreen.FirstOrDefault(Bar)
                ?? Resources.FindObjectsOfTypeAll<FHButton>().FirstOrDefault(Bar)
                ?? onScreen.FirstOrDefault(b => b.GetComponentInChildren<TMPro.TextMeshProUGUI>(true) != null);
            Plugin.Log.LogInfo("Battle stats: toggle buttons copied from " + (template != null ? template.name : "nothing"));
            return template;
        }

        private static void Show(UIDebriefingBattleStats page, bool campaign)
        {
            DebriefingTableDTO table = campaign ? BuildCampaignTable() : _scenarioTable;
            if (table == null) return;
            if (campaign || page.Data.TableData != _scenarioTable)
            {
                _switching = true;
                try { page.Init(new UIDebriefingBattleStats.Params { TableData = table }); }
                finally { _switching = false; }
                var scroll = page.PersonalRewardsTable?.GetComponentInChildren<ScrollRect>(true);
                if (scroll != null) scroll.verticalNormalizedPosition = 1f;
            }
            Transform header = page.transform.Find("Header");
            Dim(header?.Find(ScenarioButton), campaign);
            Dim(header?.Find(CampaignButton), !campaign);
        }

        private static void Dim(Transform button, bool dim)
        {
            if (button == null) return;
            var group = button.GetComponent<CanvasGroup>() ?? button.gameObject.AddComponent<CanvasGroup>();
            group.alpha = dim ? InactiveAlpha : 1f;
            group.interactable = true;
            group.blocksRaycasts = true;
        }
    }
}

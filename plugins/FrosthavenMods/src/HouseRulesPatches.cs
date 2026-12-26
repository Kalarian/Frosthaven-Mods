using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using FHGUI;
using FHGUI.DTO;
using HarmonyLib;
using UnityEngine;

namespace FrosthavenMods
{
    /// <summary>
    /// Our switches on the game's House Rules screen (Options > House Rules in a campaign, and the new-campaign window's
    /// settings). Since Steam build 26406455 (2026-11-04) the game shows that screen itself, with its own rules
    /// (Temporary Enhancements and Unlock Previous Characters as "campaign specific", then Reduced Randomness, Unlearn
    /// All Ability Cards, Trade Quest Loot and Optional Healing); we append a "Mod pack rules" caption and our rows to its
    /// "general" list. (Until that build the screen was unreachable and we forced it on, and the game never read the
    /// rules back from the save; both patches went when the game did it itself.)
    ///
    /// Also, under "Game bug fixes", guards for the game's own rows (finding 6 of the 2026-11-05 official-rules review):
    /// the game makes its general rules interactable for anyone outside a scenario, a co-op client included, and lets
    /// Optional Healing change during online scenarios, outside the lockstep; and its "Restore defaults" button calls
    /// every row's callback, greyed or not.
    /// </summary>
    [HarmonyPatch]
    internal static class HouseRulesPatches
    {
        // DTOs we created, so GetSettingsDTO can give them a callback that reads the rules at click time.
        private static readonly ConditionalWeakTable<CampaignSettingDTO, ModRules.Rule> Ours = new ConditionalWeakTable<CampaignSettingDTO, ModRules.Rule>();

        // The game's own rows, by their rule (GetRuleDTO builds them).
        private sealed class Official { public ERulesFlag Flag; }
        private static readonly ConditionalWeakTable<CampaignSettingDTO, Official> Theirs = new ConditionalWeakTable<CampaignSettingDTO, Official>();

        /// <summary>Append our rules to the "general" (changeable mid-campaign) list. Used by the in-game screen and the
        /// new-campaign window alike.</summary>
        [HarmonyPatch(typeof(GameSettingsService), nameof(GameSettingsService.PopulateSettingsDTO))]
        [HarmonyPostfix]
        private static void AddOurRules(ERulesFlag rules, bool interactable, Action<ERulesFlag, bool> onRuleChangeCallback, ref UICampaignSettingsWindow.Params __result)
        {
            try
            {
                if (__result.General == null) __result.General = new List<CampaignSettingDTO>();
                if (__result.CampaignSpecific == null) __result.CampaignSpecific = new List<CampaignSettingDTO>();
                __result.General.Add(new CampaignSettingDTO { NameLocalized = "Mod pack rules", IsCaption = true });
                __result.General.Add(new CampaignSettingDTO
                {
                    NameLocalized = "Everyone in a co-op game needs the same mod pack version. Only the host can change these.",
                    IsDescription = true,
                });
                // listed by name, whatever order they're defined in
                foreach (ModRules.Rule rule in ModRules.All.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    ModRules.Rule r = rule;
                    bool isOn = r.OnIn(rules);
                    string blocked = Blocked(r, !isOn);
                    var dto = new CampaignSettingDTO
                    {
                        NameLocalized = r.Name,
                        DescriptionLocalized = r.Description + Note(blocked),
                        TooltipLocalized = r.Description + Note(blocked),
                        // the default is what "Restore defaults" puts back: on for a rule that is on by default
                        Value = new CampaignSettingDTO.SettingValue(isOn, r.DefaultOn),
                        Icon = IconOf(r),
                        Interactable = interactable && blocked == null,
                        OnValueChange = result =>
                        {
                            if (!(result is bool on) || Blocked(r, on) != null) return;
                            // the new-campaign window collects the number bit by bit: stamp it with our layout marker too
                            onRuleChangeCallback?.Invoke(ModRules.Layout, true);
                            onRuleChangeCallback?.Invoke(r.Flag, on != r.Inverted);
                        },
                    };
                    Ours.Add(dto, r);
                    __result.General.Add(dto);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("House rules: could not add the mod rules to the settings screen: " + e);
            }
        }

        /// <summary>Our row's icon: the sprite of that exact name in UIInfoTools.genericIcons, the array the game's own rows
        /// take theirs from (tools/rule_icons.py checks every name against the game's bundle). Not GetGenericIcon: its
        /// match is a loose substring one and a miss returns the pink "WIP" missing-sprite diamond. Null if absent.</summary>
        private static Sprite IconOf(ModRules.Rule r)
        {
            if (string.IsNullOrEmpty(r.Icon)) return null;
            try
            {
                Sprite[] icons = UIInfoTools.Instance?.genericIcons;
                Sprite found = icons?.FirstOrDefault(s => s != null && string.Equals(s.name, r.Icon, StringComparison.OrdinalIgnoreCase));
                if (found == null && MissingIcons.Add(r.Icon)) Plugin.Log.LogWarning($"House rules: no icon '{r.Icon}' in the game's icon list (row '{r.Name}')");
                return found;
            }
            catch { return null; }
        }

        private static readonly HashSet<string> MissingIcons = new HashSet<string>();

        /// <summary>Remember which rule each of the game's own rows is for.</summary>
        [HarmonyPatch(typeof(GameSettingsService), "GetRuleDTO")]
        [HarmonyPostfix]
        private static void TagOfficial(ERulesFlag rule, CampaignSettingDTO __result)
        {
            // (a new DTO each call; Add, not AddOrUpdate, which the game's Mono runtime may lack)
            if (__result != null && !Theirs.TryGetValue(__result, out _)) Theirs.Add(__result, new Official { Flag = rule });
        }

        /// <summary>The game only allows house-rule changes on the map/outpost, but the prologue is scenarios back to back.
        /// Our rules only matter in the outpost and travel as a side action outside the scenario's lockstep state, so
        /// they can change any time in a game: solo, or by the host while nobody is joining (the game's own conditions
        /// minus the map-only one).</summary>
        private static bool CanChangeOurRulesNow()
        {
            if (SaveData.Instance?.Global == null || SaveData.Instance.Global.CurrentGameState == EGameState.None) return false;
            if (FFSNetwork.IsShuttingDown || FFSNetwork.IsStartingUp) return false;
            if (!FFSNetwork.IsOnline) return true;
            return FFSNetwork.IsHost && FFSNet.PlayerRegistry.JoiningPlayers.Count == 0 && FFSNet.PlayerRegistry.ConnectingUsers.Count == 0;
        }

        /// <summary>In a scenario of an online game. Rules that change play are locked then: a rule change travels outside
        /// the scenario's lockstep, so it could take effect at different moments on different PCs.</summary>
        private static bool OnlineScenario()
        {
            try { return FFSNetwork.IsOnline && SaveData.Instance?.Global?.CurrentGameState == EGameState.Scenario; }
            catch { return false; }
        }

        private static bool InScenario()
        {
            try { return SaveData.Instance?.Global?.CurrentGameState == EGameState.Scenario; }
            catch { return false; }
        }

        /// <summary>Whether the game's own rule <paramref name="flag"/> may change now, with "Game bug fixes" on: the game's
        /// "campaign specific" rules only in the new-campaign window (never through the in-game screen); its general rules
        /// only by the host or a solo player (the game's own host check, which it drops for them), not in a scenario
        /// (the game's own rule), and the two the game allows in scenarios (Optional Healing, monster movement ties), not in
        /// an online one.</summary>
        private static bool OfficialChangeAllowed(ERulesFlag flag)
        {
            if (flag == ERulesFlag.TemporaryEnhancements || flag == ERulesFlag.UnlockPreviouslyUnlockedCharacters) return false;
            if (!CanChangeOurRulesNow()) return false;
            if (ChangesInScenarios(flag)) return !OnlineScenario();
            return !InScenario();
        }

        /// <summary>The game's own rules it lets a player change in the middle of a scenario (GameSettingsService.
        /// IsValidToChangeInScenarios): online they travel as a side action, outside the scenario lockstep.</summary>
        private static bool ChangesInScenarios(ERulesFlag flag) =>
            flag == ERulesFlag.OptionalLongRestRegenHeal || flag == ERulesFlag.PlayersResolveMonsterMoveTies;

        /// <summary>Our switches read the current rules at click time (the game's own callback in this screen captures the
        /// rules from when the window was built; the game fixed that for its own rows in 26406455, NEW
        /// GameSettingsService.cs:23-34, but our rows keep their own callback for the lock, guard and backup logic), and
        /// they work only for the host or a solo player, also when "Restore defaults" calls them. With "Game bug fixes" on,
        /// the game's own rows get the same host-only guard (see OfficialChangeAllowed).</summary>
        [HarmonyPatch(typeof(GameSettingsService), nameof(GameSettingsService.GetSettingsDTO))]
        [HarmonyPostfix]
        private static void FreshCallbacks(ref UICampaignSettingsWindow.Params __result)
        {
            if (__result.General == null) return;
            bool canChange = CanChangeOurRulesNow();
            bool onlineScenario = OnlineScenario();
            bool fixes = ModRules.IsOn(ModRules.BugFixes);
            foreach (CampaignSettingDTO dto in __result.General.Concat(__result.CampaignSpecific ?? Enumerable.Empty<CampaignSettingDTO>()))
            {
                if (dto == null) continue;
                if (Theirs.TryGetValue(dto, out Official official))
                {
                    if (fixes) GuardOfficial(dto, official.Flag);
                    continue;
                }
                if (!Ours.TryGetValue(dto, out ModRules.Rule r)) continue;
                bool locked = r.AffectsScenarios && onlineScenario;
                string blocked = locked ? null : Blocked(r, !r.OnIn(ModRules.Current));
                dto.Interactable = canChange && !locked && blocked == null;
                // AddOurRules built these texts from the rules as they were then; rebuild them for now
                string note = locked ? ModRules.LockedNote : Note(blocked);
                dto.DescriptionLocalized = r.Description + note;
                dto.TooltipLocalized = r.Description + note;
                dto.OnValueChange = result =>
                {
                    if (!(result is bool on)) return;
                    if (!CanChangeOurRulesNow()) return;                  // host or solo only ("Restore defaults" too)
                    if (r.AffectsScenarios && OnlineScenario()) return; // locked (see ModRules.Rule.AffectsScenarios)
                    if (Blocked(r, on) != null) return;                  // greyed out (see ModRules.Rule.Blocked)
                    if (on == r.OnIn(ModRules.Current)) return;          // already so ("Restore defaults" calls every row)
                    Change(r, on);
                };
            }
        }

        private static void GuardOfficial(CampaignSettingDTO dto, ERulesFlag flag)
        {
            bool allowed = OfficialChangeAllowed(flag);
            if (dto.Interactable && !allowed)
            {
                dto.Interactable = false;
                if (ChangesInScenarios(flag) && OnlineScenario())
                {
                    dto.DescriptionLocalized += ModRules.LockedNote;
                    dto.TooltipLocalized += ModRules.LockedNote;
                }
                else if (FFSNetwork.IsOnline && !FFSNetwork.IsHost)
                {
                    string note = "\n\n" + ModRules.Red("(Only the host can change this.)");
                    dto.DescriptionLocalized += note;
                    dto.TooltipLocalized += note;
                }
            }
            Action<object> game = dto.OnValueChange;
            dto.OnValueChange = result =>
            {
                if (!OfficialChangeAllowed(flag))
                {
                    if (result is bool b && b != ModRules.IsOn(flag))
                        CoopLog.Write($"OFFICIAL RULE {flag} -> {(b ? "on" : "off")} refused here (Game bug fixes: host only / locked now) role={CoopLog.Role()}");
                    return;
                }
                game?.Invoke(result);
            };
        }

        /// <summary>Why <paramref name="r"/> can't be switched to <paramref name="wantOn"/> now, or null (never throws).</summary>
        private static string Blocked(ModRules.Rule r, bool wantOn)
        {
            try { return r.Blocked?.Invoke(wantOn); }
            catch (Exception e)
            {
                Plugin.Log.LogError($"House rules: the guard of '{r.Name}' failed: {e}");
                return "This switch can't be checked right now.";
            }
        }

        private static string Note(string blocked) => blocked == null ? "" : "\n\n" + ModRules.Red("(" + blocked + ")");

        /// <summary>Flip a rule in the current campaign, after the backup save a rule may ask for when it goes on.</summary>
        private static async void Change(ModRules.Rule r, bool on)
        {
            try
            {
                PartyAdventureData data = SaveData.Instance?.Global?.CurrentAdventureData;
                if (data == null) return;
                if (on && r.BackupBeforeOn != null && !data.IsIronMan)
                {
                    try
                    {
                        await SaveData.Instance.ManualSaveCurrentAdventureData(r.BackupBeforeOn);
                        CoopLog.Write($"BACKUP SAVE '{r.BackupBeforeOn}' before '{r.Name}' goes on");
                    }
                    catch (Exception e) { Plugin.Log.LogWarning($"House rules: the backup save before '{r.Name}' failed: {e.Message}"); }
                    data = SaveData.Instance?.Global?.CurrentAdventureData;
                    if (data == null) return;
                }
                ERulesFlag next = r.Switch(data.Rules, on) | ModRules.Layout;
                CoopLog.Write($"RULES CHANGED here: '{r.Name}' -> {(on ? "on" : "off")} (rules {(int)data.Rules:X} -> {(int)next:X}: {ModRules.Describe(next)}) role={CoopLog.Role()}");
                data.ChangeCampaignRules(next);
                CoopLog.Snapshot("after rule change");
            }
            catch (Exception e) { Plugin.Log.LogError($"House rules: could not change '{r.Name}': {e}"); }
        }

        /// <summary>Clients get rule changes through this network action; log them so a co-op test can be checked.</summary>
        [HarmonyPatch(typeof(HouseRulesSettings), nameof(HouseRulesSettings.ProxySetHouseRuleSettings))]
        [HarmonyPostfix]
        private static void LogReceived()
        {
            ERulesFlag now = ModRules.Current;
            CoopLog.Write($"RULES RECEIVED from the host: rules {(int)now:X}: {ModRules.Describe(now)}");
            CoopLog.Snapshot("after rules received");
        }

        /// <summary>Game bug (still in 26406455: UICampaignSettingsWindow.cs is unchanged): the settings window destroys its
        /// rows on every rebuild but never empties its row list, so the list grows with destroyed objects each time a
        /// switch is flipped.</summary>
        [HarmonyPatch(typeof(UICampaignSettingsWindow), "ClearSettingsContainer")]
        [HarmonyPostfix]
        private static void ClearRowList(List<GameObject> ___m_SettingRows)
        {
            ___m_SettingRows?.Clear();
        }
    }
}

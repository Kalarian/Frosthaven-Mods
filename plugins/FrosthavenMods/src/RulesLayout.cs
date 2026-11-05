using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;

namespace FrosthavenMods
{
    /// <summary>
    /// Moves a campaign's mod switches to the current bit layout (ModRules: bits 14-30 plus the marker bit 31, since
    /// 2026-11-05; before that bits 12-30, right next to the game's own rules at bits 0-10). Every campaign object the
    /// game builds goes through PartyAdventureData.ApplyHeader, which since Steam build 26406455 reads the rules number
    /// back from the save header (a load, the Load list's previews, a joining client's copy of the host's save), so a
    /// postfix there rewrites a number without the marker in memory; the next save writes it back in the new layout.
    /// Clients never meet an old number: the host's copy is migrated before anyone joins, and the join token carries
    /// the migrated number (PackGate migrates it too, for its check). ModRules.Migrate keeps the game's own bits and is
    /// idempotent (the marker), so a second pass changes nothing.
    ///
    /// Our own writes keep the marker: switch changes start from the campaign's (migrated) number, and the new-campaign
    /// window's rows set it with each of our switches (HouseRulesPatches.AddOurRules). A brand-new campaign whose
    /// creator touched none of our switches has only official bits, which migrate to themselves plus the marker.
    /// </summary>
    [HarmonyPatch]
    internal static class RulesLayout
    {
        private static readonly System.Reflection.MethodInfo SetRules = AccessTools.PropertySetter(typeof(PartyAdventureData), nameof(PartyAdventureData.Rules));

        [HarmonyPatch(typeof(PartyAdventureData), "ApplyHeader")]
        [HarmonyPostfix]
        private static void MigrateOnLoad(PartyAdventureData __instance, PartyAdventureData.Header header)
        {
            try
            {
                ERulesFlag before = __instance.Rules;
                ERulesFlag after = ModRules.Migrate(before);
                if (after != before)
                {
                    SetRules.Invoke(__instance, new object[] { after });
                    // a vanilla campaign only gains the marker: not worth a line
                    if (((int)before & 0x7FFFF000) != 0)
                        CoopLog.Write($"RULES LAYOUT migrated '{header.CampaignName}': {(int)before:X8} -> {(int)after:X8} ({ModRules.Describe(after)})");
                }
                PackSwitchesFromCharacters(__instance, header.CampaignName);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("House rules: could not move the campaign's mod switches to the current bit layout: " + e);
            }
        }

        /// <summary>The campaign state arrives after ApplyHeader on a normal load: PartyAdventureData.Load reads the save's
        /// game state and then calls CreateDefaultMapStateIfNeeded (line 970), before the map, the House Rules screen or
        /// character creation can look at the rules (bench 2026-11-05 round 3: at ApplyHeader the state was still null, so
        /// the pack switch only appeared after the first save re-ran ApplyHeader). The same call follows the state in the
        /// FH-save constructor (line 330, before that constructor sets Rules; its ApplyHeader follows) and a new
        /// campaign's default state (no characters: nothing to do).</summary>
        [HarmonyPatch(typeof(PartyAdventureData), "CreateDefaultMapStateIfNeeded")]
        [HarmonyPostfix]
        private static void StateLoaded(PartyAdventureData __instance)
        {
            try
            {
                if (__instance?.FrosthavenSaveData?.GameState == null) return;
                ERulesFlag before = __instance.Rules, after = ModRules.Migrate(before);
                if (after != before) SetRules.Invoke(__instance, new object[] { after });
                PackSwitchesFromCharacters(__instance, __instance.PartyName);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("House rules: could not check the pack switches against the campaign's characters: " + e);
            }
        }

        /// <summary>A pack's switch is on whenever the campaign has a character of one of its classes (playing, benched or
        /// retired). The old layout had no 2nd edition bit to carry over for a campaign that got its 2e classes another
        /// way (bench 2026-11-05: "GH Mods" plays four 2e classes with the 2e row INACTIVE), and a switch can't be turned
        /// off while such a character exists (GHClassesRule.WhyBlocked), so a campaign with one and the switch off is
        /// inconsistent: set the bit. Runs on every load with the campaign state (the Load list's header-only previews have
        /// none), on every PC from the same state, so they agree; never clears a bit. Needs the pack installed to know its
        /// classes (without it the switch is refused anyway).</summary>
        private static void PackSwitchesFromCharacters(PartyAdventureData data, string campaign)
        {
            FHRL.CampaignState state = data.FrosthavenSaveData?.GameState;
            if (state == null) return;
            var ids = new HashSet<string>();
            if (state.AllCharacters != null) foreach (FHRL.CharacterState c in state.AllCharacters) if (c != null) ids.Add(c.ClassID.ID);
            if (state.RetiredCharacters != null) foreach (FHRL.CharacterState c in state.RetiredCharacters) if (c != null) ids.Add(c.ClassID.ID);
            if (ids.Count == 0) return;
            ERulesFlag rules = data.Rules, next = rules;
            foreach (int edition in new[] { 1, 2 })
            {
                ERulesFlag flag = GHClassesRule.FlagOf(edition);
                if ((next & flag) != 0) continue;
                List<string> used = GHClasses.PackClasses(edition).Select(c => c.ID).Where(id => id != null && ids.Contains(id)).ToList();
                if (used.Count == 0) continue;
                next |= flag;
                CoopLog.Write($"RULES PACK SWITCH '{campaign}': Gloomhaven classes ({(edition == 2 ? "2nd" : "1st")} edition) turned on: the campaign has characters of {string.Join(",", used)}");
            }
            if (next != rules) SetRules.Invoke(data, new object[] { next });
        }

        /// <summary>Every rules number that reaches the game's rules change is in the current layout (it was built from
        /// the campaign's migrated number, by our switches, or by the host), so it keeps the marker: this also stamps a
        /// brand-new campaign, whose number the game passes through here once at its start.</summary>
        [HarmonyPatch(typeof(PartyAdventureData), nameof(PartyAdventureData.ChangeCampaignRules))]
        [HarmonyPrefix]
        private static void KeepMarker(ref ERulesFlag rules) => rules |= ModRules.Layout;
    }
}

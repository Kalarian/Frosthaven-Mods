using System;
using System.Collections.Generic;
using System.Linq;
using FHRL;
using HarmonyLib;

namespace FrosthavenMods
{
    /// <summary>
    /// House rule "Trade duplicate loot" (named "Share duplicate loot" until 2026-11-05). Board game (p. 32): a character who loots a copy of an item they already own
    /// gives it to another character or sells it. The digital game always sells it: at the end of a scenario each
    /// looted item goes through CharacterController.Action_GainItem(..., "scenario_loot"), which turns an item the
    /// character can't own into its sell value in gold.
    ///
    /// With the rule on, such a duplicate goes into the game's own "items to gain" list instead, the same list event and
    /// quest item rewards use, so the outpost opens the usual item reward window and the party picks who gets it (each
    /// player for their own characters, the party leader confirms, all through the game's synced commands). This runs
    /// in the end-of-scenario bookkeeping, which every copy of the campaign replays the same way, and reads campaign
    /// state only. When nobody else in the party can take the item (or the reward window could not hand out every
    /// item), the game's auto-sell happens as before.
    ///
    /// The game's own Trade Quest Loot (Steam build 26406455) covers part of this: with it on, a looted item that two or
    /// more party members could own goes to the same reward window before Action_GainItem is ever called, so this
    /// never sees it. A duplicate that exactly one other character can own still reaches the auto-sell (the usual case
    /// with two heroes), and that is the case this switch adds ("Trade duplicate loot", the complement of Trade Quest
    /// Loot; with Trade Quest Loot off it covers every duplicate). The two can't take the same copy. The window's
    /// capacity check counts the items Trade Quest Loot adds at the end of the same scenario.
    /// </summary>
    [HarmonyPatch]
    internal static class DuplicateLoot
    {
        [HarmonyPatch(typeof(CharacterController), "Action_GainItem", new[] { typeof(CharacterState), typeof(ItemDef), typeof(string) })]
        [HarmonyPrefix]
        private static bool OfferDuplicate(CharacterController __instance, CharacterState character, ItemDef item, string source)
        {
            if (source != "scenario_loot" || item == null || character == null) return true;
            if (!ModRules.IsOn(ModRules.ShareDuplicateLoot)) return true;
            try
            {
                if (__instance.CanHaveItem(character, item)) return true; // not a duplicate
                CampaignController campaign = __instance.CampaignController;
                CampaignState state = campaign.State;
                string what = $"{GiveRules.Name(character)} looted a second {item.Name} (item {item.ID.ID})";
                string why = WhyNotOffer(campaign, state, character, item);
                if (why != null)
                {
                    CoopLog.Write($"DUPLICATE LOOT sold: {what}: {why}");
                    return true;
                }
                state.AddUniqueUnresolvedAction(CampaignInteractionType.GainItem);
                state.ItemToGainIDs.Add(item.ID);
                CoopLog.Write($"DUPLICATE LOOT offered to the party: {what}");
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Trade duplicate loot: falling back to the game's auto-sell: " + e);
                return true;
            }
        }

        /// <summary>Null when the party's item reward window can take this item, else why not.</summary>
        private static string WhyNotOffer(CampaignController campaign, CampaignState state, CharacterState looter, ItemDef item)
        {
            if (!campaign.IsItemValid(item)) return "not a valid item in this game";
            if (campaign.CountItemInstancesInCharacters(item) >= item.Quantity) return "every copy is already owned";
            if (state.ItemToGainIDs.Contains(item.ID)) return "already waiting in the reward window";
            if (!state.PartyCharacters.Any(c => c != looter && campaign.CharacterController.CanHaveItem(c, item)))
                return "nobody else in the party can own it";
            // The reward window gives each character at most one item and must hand out all of them, so make sure the
            // game's own default split still works with this item added (other rewards may be waiting too, and the
            // items Trade Quest Loot sends there at the end of this same scenario, which the game adds only after its
            // loot loop, ScenarioController.cs:1216-1222).
            List<ItemDef> official = TradeQuestLootItems(campaign, state);
            var items = state.ItemsToGain.Concat(official).Concat(new[] { item }).ToList();
            List<CharacterItemDistribution> split;
            RewardWindowPatches.Probing = true; // the real split, not the window's "start unassigned" one
            try { split = state.GenerateDefaultGainItemDistirubtion(items, campaign); }
            finally { RewardWindowPatches.Probing = false; }
            if (split == null || split.Count(d => d.Item != null) < items.Count)
                return "the reward window could not hand it out" + (official.Count > 0 ? $" (with the {official.Count} item(s) Trade Quest Loot sends there)" : "");
            return null;
        }

        // ------------------------------------------------------------------ the official Trade Quest Loot's items

        private static ScenarioResult _ending;   // the scenario result being applied, while CompleteActiveScenario runs

        [HarmonyPatch(typeof(ScenarioController), nameof(ScenarioController.CompleteActiveScenario))]
        [HarmonyPrefix]
        private static void ScenarioEnding(ScenarioResult result) => _ending = result;

        [HarmonyPatch(typeof(ScenarioController), nameof(ScenarioController.CompleteActiveScenario))]
        [HarmonyFinalizer]
        private static Exception ScenarioEnded(Exception __exception)
        {
            _ending = null;
            return __exception;
        }

        /// <summary>The looted items of the scenario now ending that the game's Trade Quest Loot sends to the reward window:
        /// with the rule on, every one (item 245 excepted) that more than one party member can own, judged the way
        /// ScenarioController.CompleteActiveScenario does (lines 1165-1190), on the campaign as it is now. Empty when the
        /// rule is off or no scenario is ending.</summary>
        private static List<ItemDef> TradeQuestLootItems(CampaignController campaign, CampaignState state)
        {
            var list = new List<ItemDef>();
            ScenarioResult result = _ending;
            if (result?.Characters == null || state.Settings == null || !state.Settings.TradeItemsObtainedInQuests) return list;
            foreach (ScenarioResult.CharacterResult c in result.Characters)
            {
                if (c?.NewItemIDs == null) continue;
                foreach (ItemID id in c.NewItemIDs)
                {
                    if (id.ID == 245 || !campaign.DefRepository.Items.TryGetValue(id, out ItemDef def) || def == null) continue;
                    if (state.PartyCharacters.Count(p => campaign.CharacterController.CanHaveItem(p, def)) > 1) list.Add(def);
                }
            }
            return list;
        }
    }
}

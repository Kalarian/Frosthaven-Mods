using System;
using System.Collections.Generic;
using System.Linq;
using FHGUI;
using HarmonyLib;
using ScenarioRuleLibrary;
using ScenarioRuleLibrary.YML;
using UnityEngine;

namespace FrosthavenMods
{
    /// <summary>
    /// The game's own Reduced Randomness house rule (Steam build 26406455, 2026-11-04; until then this mod offered it as a
    /// switch of its own, on the same ERulesFlag bit). Two jobs are left for the mods:
    ///
    /// 1. The allied and neutral monster decks (under "Game bug fixes"). The game gives the reduced monster pool only to
    ///    the Enemy and Enemy2 decks (UnityGameEditorRuntime.cs:665-670, through FHGlue's MonsterAttackModsToSet). The Ally
    ///    and Neutral decks, and any monster deck rebuilt without a pool (MonsterClassManager.Reset/ResetAttackModifiers, a
    ///    new EnemyClassManager at scenario load, an empty deck at draw time), build it in
    ///    CMonsterAttackModifierDeck.LoadCardPool(null), which reads ScenarioManager.HouseRulesSettings: a Gloomhaven-era
    ///    flag Frosthaven never sets. So under the official rule, scenario allies and neutral monsters still drew nulls
    ///    and x2s. Before each pool-less build this puts the flag in step with the scenario's own setting
    ///    (ScenarioSetup.ReducedRandomness, which the game copies from the campaign at scenario start and also uses for
    ///    blesses and curses), or the campaign's setting while no scenario state exists yet. That alone isn't enough: at
    ///    scenario load the Ally and Neutral decks are restored from the scenario's deck state, so they are also rebuilt
    ///    from the reduced deck after ApplyMapData, where the game sets the enemy decks (AlliedDecks below). Every PC
    ///    reads the same synced state, and the switch is locked during online scenarios.
    ///    (The bless, curse and character-deck hooks this file had are gone: the game reads ScenarioSetup for blesses and
    ///    curses, AttackModifiersYML.cs:357/369, and names every character's deck at scenario start, FHGlue.cs:214-224.)
    ///
    /// 2. Campaigns from before that update (a repair, always on). A campaign that had our old switch on has the rule bit
    ///    set, so the game's screen shows the rule on, but the game's new per-campaign field
    ///    CampaignSettings.ReducedRandomness loads false (no save migration sets it) and the game syncs the two only when
    ///    the rules number changes (PartyAdventureData.ChangeCampaignRules). Those campaigns played standard decks. When
    ///    the map is shown, the host (or solo player) finds the mismatch and runs the game's own sync, by changing the
    ///    rules number away and back through ChangeCampaignRules (two side actions, so connected players repair the same
    ///    way; a player joining later gets the repaired campaign). Not while a scenario is entered (the sync resets the
    ///    character decks).
    /// </summary>
    [HarmonyPatch]
    internal static class ReducedRandomness
    {
        // ------------------------------------------------------------------ 1. allied and neutral monster decks

        private static bool _loggedThisScenario;

        /// <summary>The scenario's own Reduced Randomness setting; the campaign's while no scenario state exists.</summary>
        private static bool ScenarioWants()
        {
            FHScenarioSetup setup = ScenarioManager.CurrentScenarioState?.ScenarioSetup;
            if (setup != null) return setup.ReducedRandomness;
            return SaveData.Instance?.Global?.CurrentAdventureData?.FrosthavenSaveData?.GameState?.Settings?.ReducedRandomness == true;
        }

        [HarmonyPatch(typeof(CMonsterAttackModifierDeck), nameof(CMonsterAttackModifierDeck.LoadCardPool))]
        [HarmonyPrefix]
        private static void BeforeMonsterDeck(IEnumerable<AttackModifierYMLData> cardPool)
        {
            if (cardPool != null) return;   // the game handed it a pool (the enemy decks): the flag isn't read
            try
            {
                bool want = ModRules.IsOn(ModRules.BugFixes) && ScenarioWants();
                Set(want);
                if (want && !_loggedThisScenario)
                {
                    _loggedThisScenario = true;
                    Plugin.Log.LogInfo("Game bug fixes: Reduced Randomness: a monster deck built without a pool (allies, neutrals, a rebuild) uses the reduced deck");
                }
            }
            catch (Exception e) { Report(e); }
        }

        // The flag above only covers rebuilds that start from an empty deck state. At scenario load the Ally and Neutral
        // decks come from the scenario's EnemyClassManagerState (CMonsterAttackModifierDeck.ResetAttackModifiers returns
        // right after LoadCardPool when that state already lists the cards, and LoadAttackModifierDeck then puts the
        // state's standard pool and cards back): bench 2026-11-05 saw *0 and *2 in both decks while the enemy decks
        // were reduced. So, right where the game sets the enemy decks' pool (UnityGameEditorRuntime.ApplyMapData), the
        // Ally and Neutral decks are put on the reduced monster deck whenever they still hold a card it lacks.
        //
        // Round 2 of the bench (2026-11-05) found every load still restoring the standard deck, even from a save written
        // after the fix, and ApplyMapData running twice per load (FastReload calls it again), so a full rebuild
        // reshuffled the deck and dropped its discards at every load. Now the change is a swap in place, card for card:
        // each card only the standard deck has (the null AMC_Basic_T0, the x2 AMC_Basic_T2) becomes the card only the
        // reduced deck has in the same place (AMC_Basic_M2_Shuffle, AMC_Basic_P2_Shuffle; paired in deck-file order) in
        // the pool, the draw pile and the discards. No dice are used and the draw order and discards are kept, so doing it
        // again on a later load changes nothing else; the scenario's deck state (EnemyClassManagerState, what saves and
        // Load() use) is written from the swapped deck too. Logged once per deck per scenario. If the two decks ever stop
        // pairing up one for one, it falls back to the earlier full rebuild.

        [HarmonyPatch(typeof(UnityGameEditorRuntime), nameof(UnityGameEditorRuntime.ApplyMapData))]
        [HarmonyPrefix]
        private static void BeforeMapData(out bool __state)
        {
            __state = false;
            try { __state = ScenarioManager.CurrentScenarioState?.IsFirstLoad == true; } catch { }
        }

        [HarmonyPatch(typeof(UnityGameEditorRuntime), nameof(UnityGameEditorRuntime.ApplyMapData))]
        [HarmonyPostfix]
        private static void AlliedDecks(bool __state)
        {
            try
            {
                if (!ModRules.IsOn(ModRules.BugFixes) || !ScenarioWants()) return;
                EnemyClassManagerState decks = ScenarioManager.CurrentScenarioState?.EnemyClassManager;
                if (decks == null) return;
                AttackModifierDeckYMLData reducedDeck = null, standardDeck = null;
                foreach (AttackModifierDeckYMLData d in ScenarioRuleClient.SRLYML.AttackModifierDecks)
                {
                    if (!d.IsMonsterDeck) continue;
                    if (d.IsReducedRandomnessDeck) reducedDeck = reducedDeck ?? d;
                    else standardDeck = standardDeck ?? d;
                }
                if (reducedDeck == null) return;
                List<AttackModifierYMLData> pool = reducedDeck.GetAllAttackModifiers;
                List<AttackModifierYMLData> standard = standardDeck?.GetAllAttackModifiers ?? new List<AttackModifierYMLData>();
                var reducedNames = new HashSet<string>(pool.Select(c => c.Name));
                var standardNames = new HashSet<string>(standard.Select(c => c.Name));
                // the cards only one of the two decks has, in deck-file order, paired by place
                List<string> standardOnly = standard.Select(c => c.Name).Where(n => !reducedNames.Contains(n)).Distinct().ToList();
                List<AttackModifierYMLData> reducedOnly = pool.Where(c => !standardNames.Contains(c.Name)).GroupBy(c => c.Name).Select(g => g.First()).ToList();
                Dictionary<string, AttackModifierYMLData> swap = standardOnly.Count == reducedOnly.Count
                    ? standardOnly.Select((n, i) => new { n, c = reducedOnly[i] }).ToDictionary(x => x.n, x => x.c)
                    : null;
                Fix("Ally", MonsterClassManager.AlliedMonsterAttackModifierDeck, decks.AlliedMonsterAttackModifierDeck, pool, new HashSet<string>(standardOnly), swap, __state);
                Fix("Neutral", MonsterClassManager.NeutralMonsterAttackModifierDeck, decks.NeutralMonsterAttackModifierDeck, pool, new HashSet<string>(standardOnly), swap, __state);
            }
            catch (Exception e) { Report(e); }
        }

        private static readonly HashSet<string> _deckLogged = new HashSet<string>();   // "Ally"/"Neutral", per scenario

        private static void Fix(string which, CMonsterAttackModifierDeck deck, AttackModifierDeckState state, List<AttackModifierYMLData> pool,
                                HashSet<string> standardOnly, Dictionary<string, AttackModifierYMLData> swap, bool firstLoad)
        {
            if (deck == null) return;
            int inPool = deck.AttackModifierCardsPool.Count(c => c != null && standardOnly.Contains(c.Name));
            int inDraw = deck.AttackModifierCards.Count(c => c != null && standardOnly.Contains(c.Name));
            int inDiscard = deck.DiscardedAttackModifierCards.Count(c => c != null && standardOnly.Contains(c.Name));
            if (inPool + inDraw + inDiscard == 0) return;   // already reduced
            string how;
            if (swap != null)
            {
                Swap(deck.AttackModifierCardsPool, swap);
                Swap(deck.AttackModifierCards, swap);
                Swap(deck.DiscardedAttackModifierCards, swap);
                how = $"swapped in place: {inPool} in the pool, {inDraw} in the draw pile, {inDiscard} in the discards";
            }
            else
            {
                deck.SetPoolAndLoadCards(state, pool, shuffle: true, forceResetAvailable: true);
                how = "rebuilt and shuffled (the two decks don't pair up card for card)";
            }
            state?.SaveMonster(deck);   // the scenario's deck state, which saves and Load() use
            if (_deckLogged.Add(which))
                Plugin.Log.LogInfo($"Game bug fixes: Reduced Randomness: the {which} monster deck uses the reduced deck ({how}; " +
                                   (firstLoad ? "scenario start)" : "loaded with the standard deck)"));
        }

        private static void Swap(List<AttackModifierYMLData> cards, Dictionary<string, AttackModifierYMLData> swap)
        {
            if (cards == null) return;
            for (int i = 0; i < cards.Count; i++)
                if (cards[i] != null && swap.TryGetValue(cards[i].Name, out AttackModifierYMLData to)) cards[i] = to;
        }

        [HarmonyPatch(typeof(ScenarioManager), nameof(ScenarioManager.Unload))]
        [HarmonyPostfix]
        private static void ScenarioUnloaded()
        {
            _loggedThisScenario = false;
            _deckLogged.Clear();
            try { Set(false); } catch (Exception e) { Report(e); }
        }

        /// <summary>Puts the flag into the scenario rules' house rules (or takes it out), keeping any other bits.</summary>
        private static void Set(bool on)
        {
            StateShared.EHouseRulesFlag now = ScenarioManager.HouseRulesSettings;
            StateShared.EHouseRulesFlag next = on
                ? now | StateShared.EHouseRulesFlag.ReducedRandomness
                : now & ~StateShared.EHouseRulesFlag.ReducedRandomness;
            if (next != now) ScenarioManager.HouseRulesSettings = next;
        }

        private static bool _reported;

        private static void Report(Exception e)
        {
            if (_reported) return;
            _reported = true;
            Plugin.Log.LogError("Reduced randomness: could not set the scenario house rule: " + e);
        }

        // ------------------------------------------------------------------ 2. repair of campaigns from before 26406455

        private static bool _repairDue;
        private static float _nextTry;
        private static int _tries;

        [HarmonyPatch(typeof(FHMapView), nameof(FHMapView.InitUI))]
        [HarmonyPostfix]
        private static void MapShown()
        {
            _repairDue = true;
            _tries = 0;
            _nextTry = 0f;
        }

        [HarmonyPatch(typeof(InputFHManager), "LateUpdate")]
        [HarmonyPostfix]
        private static void Poll()
        {
            if (!_repairDue || Time.unscaledTime < _nextTry) return;
            _nextTry = Time.unscaledTime + 1f;
            try
            {
                if (Repair() || ++_tries >= 120) _repairDue = false;   // done, or give up after about two minutes
            }
            catch (Exception e)
            {
                _repairDue = false;
                Plugin.Log.LogError("Reduced randomness: the campaign repair failed: " + e);
            }
        }

        /// <summary>True when there is nothing (more) for this PC to do.</summary>
        private static bool Repair()
        {
            PartyAdventureData data = SaveData.Instance?.Global?.CurrentAdventureData;
            FHRL.CampaignState state = data?.FrosthavenSaveData?.GameState;
            if (state == null) return false;
            bool bit = (data.Rules & ERulesFlag.ReducedRandomness) != 0;
            if (state.Settings.ReducedRandomness == bit) return true;
            if (SaveData.Instance.Global.CurrentGameState != EGameState.Map) return false;
            if (FFSNetwork.IsOnline && !FFSNetwork.IsHost) return true;   // the host repairs for everyone
            FHMapChoreographer map = Singleton<FHMapChoreographer>.InstanceFast;
            if (map?.View == null || !map.View.HasInit || !GHClassesRule.CanIssueNow(map)) return false;
            ERulesFlag rules = data.Rules;
            CoopLog.Write($"RULES REPAIR '{data.PartyName}': Reduced Randomness is {(bit ? "on" : "off")} in the rules but {(bit ? "off" : "on")} in the game's campaign setting (a campaign from before Steam build 26406455): running the game's own sync role={CoopLog.Role()}");
            data.ChangeCampaignRules(rules ^ ERulesFlag.ReducedRandomness);   // the setting already matches this one: nothing changes
            data.ChangeCampaignRules(rules);                                   // differs from the setting: the game syncs decks and setting
            Plugin.Log.LogInfo($"Reduced randomness: campaign repaired: the game's setting is now {(state.Settings.ReducedRandomness ? "on" : "off")}, like its rules");
            return true;
        }
    }
}

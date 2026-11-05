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
        // were reduced. So, right where the game sets the enemy decks' pool (UnityGameEditorRuntime.ApplyMapData,
        // SetPoolAndLoadCards with the campaign's monster deck), the Ally and Neutral decks get the same treatment with
        // the reduced monster deck, whenever the deck still holds a card the reduced deck lacks (at the scenario's
        // first load, or a later load of a save made before this fix). ApplyMapData runs on every PC at scenario load,
        // from the same synced state and scenario dice, as the game's own enemy-deck call does.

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
                var reducedNames = new HashSet<string>(pool.Select(c => c.Name));
                var standardOnly = new HashSet<string>((standardDeck?.GetAllAttackModifiers ?? new List<AttackModifierYMLData>())
                    .Select(c => c.Name).Where(n => !reducedNames.Contains(n)));
                Rebuild("Ally", MonsterClassManager.AlliedMonsterAttackModifierDeck, decks.AlliedMonsterAttackModifierDeck, pool, standardOnly, __state);
                Rebuild("Neutral", MonsterClassManager.NeutralMonsterAttackModifierDeck, decks.NeutralMonsterAttackModifierDeck, pool, standardOnly, __state);
            }
            catch (Exception e) { Report(e); }
        }

        private static void Rebuild(string which, CMonsterAttackModifierDeck deck, AttackModifierDeckState state, List<AttackModifierYMLData> pool,
                                    HashSet<string> standardOnly, bool firstLoad)
        {
            if (deck == null) return;
            bool stale = deck.AttackModifierCardsPool.Concat(deck.AttackModifierCards).Concat(deck.DiscardedAttackModifierCards)
                .Any(c => c != null && standardOnly.Contains(c.Name));
            if (!stale) return;   // already reduced (the flag above built it so, or an earlier load did)
            deck.SetPoolAndLoadCards(state, pool, shuffle: true, forceResetAvailable: true);
            Plugin.Log.LogInfo($"Game bug fixes: Reduced Randomness: the {which} monster deck uses the reduced deck ({deck.AttackModifierCards.Count} cards" +
                               (firstLoad ? ", scenario start)" : ", rebuilt: the save had the standard deck)"));
        }

        [HarmonyPatch(typeof(ScenarioManager), nameof(ScenarioManager.Unload))]
        [HarmonyPostfix]
        private static void ScenarioUnloaded()
        {
            _loggedThisScenario = false;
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

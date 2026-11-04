using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ScenarioRuleLibrary;
using UnityEngine;

namespace FrosthavenMods
{
    /// <summary>
    /// A pack hero's summon always gets its 3D model (2026-11-04 long play, A Town in Flames round 18: the Doomstalker
    /// (2e)'s Staunch Garralev, summoned by Walking Bastion top the round before, had no model; on its first turn the
    /// Heel perk's move found no GameObject ("ActorHasMoved currentActorGameObject is Null! Movement not performed.") and
    /// the turn hung on a disabled "Confirm Movement").
    ///
    /// Cause, in the game's own code: for a summoner whose summon animation state carries no SummonSMB (the Doomstalker,
    /// the Soultether) the model is made at the summon ability's end, in Choreographer.Handle_AbilityEndUpdateCombatLog
    /// (Summon case: FindClientActor null -> SummonSMB.SummonCharacters). That case first looks up the summon's own
    /// SEventAbilitySummon "AbilityEnded" event and the last ActionNextStep in the event log, and quietly does nothing when
    /// either is missing. The event is queued by the rules thread (SEventLogMessageHandler, flushed at the top of its work
    /// loop) and the round's events are cleared at each round end, so when the main thread handles the end message before
    /// the rules thread flushed the queue, the lookup finds nothing and no model is made. Walking Bastion top starts its
    /// next ability (the long-rest Ward bonus) in the same step, so the flush came after the client's handler (event at
    /// 1341.444 s, handler at 1341.443 s; for the Green Snake, which worked, the event was logged 5 ms before). A reload
    /// makes every model from the save, which is why the relaunch from the round 18 autosave played on.
    ///
    /// Two nets, both client-side (each PC places its own models from its own messages, so co-op stays in step):
    ///   - SummonEnd: after Handle_AbilityEndUpdateCombatLog for a summon ability that happened, each actor it summoned
    ///     that is still without a model gets one (SummonSMB.SummonCharacters, the game's own path).
    ///   - TurnStart: before Handle_StartTurn, a summon with no model gets one (any other path that missed it); placed on
    ///     the summon's current hex.
    /// Only summons of a pack hero (a Gloomhaven class: its model is one of Gloomhaven's or Jaws of the Lion's): inert
    /// without the packs. Logs "GHRule SummonModel card 0 ...".
    /// </summary>
    [HarmonyPatch]
    internal static class GHSummonModel
    {
        private static void Log(string detail) => Plugin.Log.LogInfo($"GHRule SummonModel card 0 {detail}");

        private static CPlayerActor SummonerOf(CActor a) =>
            a is CHeroSummonActor s ? s.Summoner : a is CEnemyActor e ? e.PlayerSummoner : null;

        private static bool IsPackSummon(CActor a)
        {
            CPlayerActor summoner = SummonerOf(a);
            return summoner?.CharacterClass != null && GHClasses.IsGloomhavenClass(summoner.CharacterClass.CharacterModel.ToString(), out _);
        }

        private static bool NeedsModel(CActor a) =>
            a != null && !a.IsDead && !a.PhasedOut && ScenarioManager.Scenario != null && ScenarioManager.Scenario.HasActor(a)
            && Choreographer.s_Choreographer != null && Choreographer.s_Choreographer.FindClientActorGameObject(a) == null && IsPackSummon(a);

        /// <summary>Places the models of <paramref name="actors"/> the game's way, then moves each onto its current hex
        /// (the game places a summon on the hex it was summoned in). Returns the names of those still without one.</summary>
        private static List<string> Place(List<CActor> actors)
        {
            SummonSMB.SummonCharacters(actors);
            var failed = new List<string>();
            foreach (CActor a in actors)
            {
                GameObject go = Choreographer.s_Choreographer.FindClientActorGameObject(a);
                if (go == null) { failed.Add(GHPlague.NameOf(a)); continue; }
                if (a.ArrayIndex.X != a.StartArrayIndex.X || a.ArrayIndex.Y != a.StartArrayIndex.Y)
                {
                    CClientTile tile = ClientScenarioManager.s_ClientScenarioManager?.ClientTileArray[a.ArrayIndex.X, a.ArrayIndex.Y];
                    if (tile?.m_GameObject != null) go.transform.position = tile.m_GameObject.transform.position;
                }
            }
            return failed;
        }

        [HarmonyPatch(typeof(Choreographer), "Handle_AbilityEndUpdateCombatLog")]
        [HarmonyPostfix]
        private static void SummonEnd(CMessageData message)
        {
            try
            {
                if (!(message is CAbilityEndUpdateCombatLog_MessageData m) || m.m_AbilityType != CAbility.EAbilityType.Summon) return;
                if (!(m.m_Ability is CAbilitySummon summon) || !summon.AbilityHasHappened || summon.SummonedActors == null) return;
                List<CActor> missing = summon.SummonedActors.Where(NeedsModel).ToList();
                if (missing.Count == 0) return;
                List<string> failed = Place(missing);
                Log($"summon ability {summon.Name}: the game made no model for {string.Join(", ", missing.Select(GHPlague.NameOf))} at the ability's end"
                    + $" (its summon event was not logged yet); placed{(failed.Count == 0 ? "" : $"; FAILED: still no model for {string.Join(", ", failed)}")}");
            }
            catch (Exception e) { if (GHClasses.Reported.Add("summon model end")) Plugin.Log.LogError("Summon model (ability end): " + e); }
        }

        [HarmonyPatch(typeof(Choreographer), "Handle_StartTurn")]
        [HarmonyPrefix]
        private static void TurnStart(CMessageData message)
        {
            try
            {
                CActor a = message?.m_ActorSpawningMessage;
                if (!(a is CHeroSummonActor) && !(a is CEnemyActor)) return;
                if (!NeedsModel(a)) return;
                List<string> failed = Place(new List<CActor> { a });
                Log($"{GHPlague.NameOf(a)} starts its turn with no model; placed{(failed.Count == 0 ? "" : "; FAILED: still no model")}");
            }
            catch (Exception e) { if (GHClasses.Reported.Add("summon model turn")) Plugin.Log.LogError("Summon model (turn start): " + e); }
        }
    }
}

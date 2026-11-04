using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ScenarioRuleLibrary;

namespace FrosthavenMods
{
    /// <summary>
    /// Round-1 starting hexes for a hero with a companion summon (the 2nd edition Wildfury's Bear, the 1st edition
    /// Beast Tyrant's Bear; only pack data sets CompanionSummonData, so without the packs this file is inert).
    ///
    /// The engine summons the companion next to its hero after round-1 card selection, so while a companion hero has no
    /// empty walkable hex next to it, InitiativeTrack.CheckRoundAbilityCardsOrLongRestSelected keeps End Selection
    /// disabled (Choreographer.AnyPlayersInInvalidStartingPositionsForCompanionSummons) and returns before it refreshes
    /// the button. The game assigns starting hexes in party order (Choreographer.SetPlayerPositionsAroundEntrance), so in
    /// a tight start area (FH001 slot 1, FH002 slot 2) the hero lands boxed in by the other heroes and the walls; the
    /// warning that explains it only shows after a manual placement move, so the player sees a dead End Selection
    /// button with every hero's two cards picked (harness long plays 14 and 16, 2026-11-04).
    ///
    /// Fix: when round-1 card selection opens, a companion hero with no free neighbour swaps starting hexes with the
    /// first other hero whose hex has one (or moves to the first empty starting hex of a group that stays legal),
    /// through the game's own placement methods (the same calls a right-click swap makes). Every peer reaches this
    /// handler from the same synced state and picks the same swap (party order, tile order, no randomness), so co-op
    /// stays in step. Logs "GHRule CompanionStartHex card 0 ...".
    /// </summary>
    [HarmonyPatch]
    internal static class GHCompanionStart
    {
        [HarmonyPatch(typeof(Choreographer), "Handle_PlayerToSelectAbilityCardsOrLongRest")]
        [HarmonyPostfix]
        private static void AfterSelectionOpens(Choreographer __instance)
        {
            try
            {
                if (ScenarioManager.CurrentScenarioState == null || ScenarioManager.CurrentScenarioState.RoundNumber > 1) return;
                if (PhaseManager.PhaseType != CPhase.PhaseType.SelectAbilityCardsOrLongRest) return;
                if (!ScenarioManager.Scenario.PlayerActors.Any(p => p.CharacterClass?.CompanionSummonData != null)) return;
                if (!__instance.AnyPlayersInInvalidStartingPositionsForCompanionSummons) return;
                foreach (CPlayerActor hero in __instance.PlayersInInvalidStartingPositionsForCompanionSummons())
                    Relocate(__instance, hero);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("GHCompanionStart: " + e);
            }
        }

        private static void Relocate(Choreographer ch, CPlayerActor hero)
        {
            ClientScenarioManager csm = ClientScenarioManager.s_ClientScenarioManager;
            if (csm == null) return;
            CClientTile from = csm.ClientTileArray[hero.ArrayIndex.X, hero.ArrayIndex.Y];
            string name = hero.CharacterClass.ID;

            // 1. Swap with another hero standing on a hex with a free neighbour (counts per start group unchanged).
            foreach (CPlayerActor other in ScenarioManager.Scenario.PlayerActors)
            {
                if (other == hero || other.IsDead) continue;
                CTile otherTile = ScenarioManager.Tiles[other.ArrayIndex.X, other.ArrayIndex.Y];
                if (!ScenarioManager.StartingTiles.Contains(otherTile)) continue;
                if (!HasFreeNeighbour(otherTile)) continue;
                // the other hero ends up on the boxed-in hex: fine unless it needs room for a companion too
                if (other.CharacterClass?.CompanionSummonData != null && !HasFreeNeighbour(from.m_Tile)) continue;
                CClientTile to = csm.ClientTileArray[other.ArrayIndex.X, other.ArrayIndex.Y];
                AccessTools.Method(typeof(Choreographer), "SwapActorsAtRoundStart")
                    .Invoke(ch, new object[] { hero, from, other, to });
                Plugin.Log.LogInfo($"GHRule CompanionStartHex card 0 {name} had no empty hex for its companion at " +
                    $"{from.m_Tile.m_ArrayIndex.X},{from.m_Tile.m_ArrayIndex.Y}: swapped starting hexes with {other.CharacterClass.ID}");
                return;
            }

            // 2. Move to an empty starting hex, keeping every start group within the game's per-group limit.
            List<List<CClientTile>> groups = csm.PossibleStartingTiles;
            int alive = ScenarioManager.Scenario.PlayerActors.Count(p => !p.IsDead);
            int limit = Math.Max(1, (int)Math.Round((double)alive / Math.Max(1, groups.Count), MidpointRounding.ToEven));
            foreach (List<CClientTile> group in groups)
            {
                bool sameGroup = group.Contains(from);
                int inGroup = group.Count(t => ScenarioManager.Scenario.FindPlayerAt(t.m_Tile.m_ArrayIndex) != null);
                if (!sameGroup && inGroup + 1 > limit) continue;
                foreach (CClientTile t in group)
                {
                    if (t == from || ScenarioManager.Scenario.FindActorAt(t.m_Tile.m_ArrayIndex) != null) continue;
                    if (!IsFree(t.m_Tile)) continue;
                    bool adjacentToOld = ScenarioManager.GetAllAdjacentTiles(t.m_Tile).Contains(from.m_Tile);
                    if (!HasFreeNeighbour(t.m_Tile) && !(adjacentToOld && IsWalkable(from.m_Tile))) continue;
                    AccessTools.Method(typeof(Choreographer), "PlaceActorAtRoundStart")
                        .Invoke(ch, new object[] { hero, t });
                    Plugin.Log.LogInfo($"GHRule CompanionStartHex card 0 {name} had no empty hex for its companion at " +
                        $"{from.m_Tile.m_ArrayIndex.X},{from.m_Tile.m_ArrayIndex.Y}: moved to empty starting hex " +
                        $"{t.m_Tile.m_ArrayIndex.X},{t.m_Tile.m_ArrayIndex.Y}");
                    return;
                }
            }
            Plugin.Log.LogInfo($"GHRule CompanionStartHex card 0 {name} has no empty hex for its companion and no " +
                "starting hex would give it one: move a hero by hand (right-click)");
        }

        // The engine's own test (Choreographer.PlayersInInvalidStartingPositionsForCompanionSummons).
        private static bool HasFreeNeighbour(CTile tile) =>
            ScenarioManager.GetAllAdjacentTiles(tile).Any(IsFree);

        private static bool IsWalkable(CTile t)
        {
            var node = ScenarioManager.PathFinder.Nodes[t.m_ArrayIndex.X, t.m_ArrayIndex.Y];
            return node.Walkable && !node.Blocked;
        }

        private static bool IsFree(CTile t) =>
            IsWalkable(t) && CAbilityFilter.IsValidTile(t, CAbilityFilter.EFilterTile.EmptyHex);
    }
}

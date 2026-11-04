using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using AStar;
using HarmonyLib;
using ScenarioRuleLibrary;

namespace FrosthavenMods
{
    /// <summary>
    /// The Gloomhaven 2nd edition Nightshroud's Tears go only on walkable hexes (the user's decision 2026-11-04: follow
    /// Frosthaven's build 26406455, which keeps its own terrain placement to walkable hexes; a Tear on a wall or an
    /// obstacle would do nothing).
    ///
    /// Every Tear the pack places is a Frosthaven CreateShadow ability performed by the Nightshroud: her card halves (range
    /// placements, Tear hexes of an area, "adjacent to the target", Terror Blade's two Tears), the Slice Through / Claws of
    /// the Night Tear in a killed enemy's hex (an on-death active bonus that triggers a CreateShadow), the Rift Opener
    /// perk, and the Torn Veil attack modifier (run by GHModifierAbilities.cs as a stacked CreateShadow). None of them has
    /// an area or is an inline sub-ability, so all of them choose their hexes in the engine's
    /// CAbilityCreateShadow.Perform, state SelectShadowPositions (range or Custom targeting; GHTears.TearHexTargets fills
    /// the Custom Tear-hex list there). That step already keeps out hexes with a wall (EPropType.WallObstacle), void /
    /// non-walkable path nodes, unrevealed rooms, obstacles that ignore flying and jumping, the scenario's
    /// "cannot stop on top of" hexes and hexes that already hold a shadow; it does NOT keep out ordinary obstacles (their
    /// path node is Blocked, not unwalkable). Here the step's last tile filter (its call to
    /// SharedAbilityTargeting.RemoveInvalidTilesForAbilityMirrored, before the list is offered to the player, auto-picked
    /// when one hex is left, or auto-placed) is followed by <see cref="Walkable"/> for a Nightshroud's CreateShadow, so a
    /// non-walkable hex is never offered or placed in. If no hex is left, the ability places nothing: it goes straight to
    /// the engine's own "no tiles" end (the path a Deathwalker's shadow mark takes with no hex), never an empty choice.
    /// Only CreateShadow abilities whose performer is a Nightshroud2 hero are touched: inert without the 2e pack, a
    /// Deathwalker's shadows are unchanged.
    /// Logs "GHRule TearWalkable card {id} {ability}: ..." when a hex is dropped or nothing is left.
    /// </summary>
    [HarmonyPatch]
    internal static class GHTearWalkable
    {
        private static readonly MethodInfo EngineFilter =
            AccessTools.Method(typeof(SharedAbilityTargeting), nameof(SharedAbilityTargeting.RemoveInvalidTilesForAbilityMirrored));

        private static readonly HashSet<CAbilityCreateShadow> NoHexLeft = new HashSet<CAbilityCreateShadow>();

        private static void Log(int card, string detail) => Plugin.Log.LogInfo($"GHRule TearWalkable card {card} {detail}");

        /// <summary>A hex a Tear may go in: revealed, its path node walkable and not blocked by an obstacle, no wall or
        /// obstacle prop on it, and not one of the scenario's "cannot stop on top of" hexes (the engine's own shadow-hex
        /// test plus ordinary obstacles).</summary>
        public static bool Walkable(CTile t)
        {
            if (t == null || t.m_HexMap == null || !t.m_HexMap.Revealed) return false;
            CNode node = ScenarioManager.PathFinder?.GetNode(t.m_ArrayIndex);
            if (node == null || !node.Walkable || node.Blocked) return false;
            if (t.FindPropOfTypes(EPropType.WallObstacle) != null) return false;
            if (t.m_Props.Any(p => p is CObjectObstacle)) return false;
            if (ScenarioScript.current?.TilesCannotStopOnTopOf()?.Contains(t) == true) return false;
            return true;
        }

        /// <summary>Drops the non-walkable hexes from a Nightshroud CreateShadow's tile list; returns how many went.</summary>
        public static int Filter(CAbility ability, List<CTile> tiles, string why)
        {
            if (tiles == null || !(ability is CAbilityCreateShadow) || !GHNightshroud.Is(ability.TargetingActor)) return 0;
            List<CTile> dropped = tiles.Where(t => !Walkable(t)).ToList();
            if (dropped.Count == 0) return 0;
            tiles.RemoveAll(dropped.Contains);
            Log(GHNightshroud.CardId(ability), $"{ability.Name}: {why}: {dropped.Count} hex(es) not walkable, not offered ({string.Join(" ", dropped.Select(d => d.m_ArrayIndex.ToString()))}); {tiles.Count} left");
            return dropped.Count;
        }

        // ------------------------------------------------------------------ the engine's shadow-hex step

        [HarmonyPatch(typeof(CAbilityCreateShadow), nameof(CAbilityCreateShadow.Perform))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> HexStep(IEnumerable<CodeInstruction> code)
        {
            int swapped = 0;
            foreach (CodeInstruction c in code)
            {
                if (c.Calls(EngineFilter))
                {
                    swapped++;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(GHTearWalkable), nameof(EngineFilterThenWalkable)))
                        .WithLabels(c.labels).WithBlocks(c.blocks);
                    continue;
                }
                yield return c;
            }
            if (swapped == 0) Plugin.Log.LogWarning("Nightshroud Tears: walkable-hex filter not applied (the game's CreateShadow code changed)");
        }

        /// <summary>Stands in for each RemoveInvalidTilesForAbilityMirrored call in CAbilityCreateShadow.Perform: the
        /// engine's call first, then (only in the hex-choosing step, not the shadow counting of PreCreateShadow) the
        /// walkable test for a Nightshroud's Tear.</summary>
        private static void EngineFilterThenWalkable(List<CTile> tiles, CAbility ability)
        {
            SharedAbilityTargeting.RemoveInvalidTilesForAbilityMirrored(tiles, ability);
            try
            {
                if (!(ability is CAbilityCreateShadow cs) || cs.m_State != CAbilityCreateShadow.CreateShadowState.SelectShadowPositions) return;
                if (!GHNightshroud.Is(cs.TargetingActor) || tiles == null) return;
                Filter(cs, tiles, "place a Tear");
                if (tiles.Count == 0 && !cs.FromShadowMark && cs.MiscAbilityData?.AutotriggerAbility != true)
                {
                    // the step then reads "no tiles and FromShadowMark" and ends the ability with nothing placed (its own
                    // shadow-mark exit); the flag is put back after this Perform (TakeBack)
                    cs.FromShadowMark = true;
                    NoHexLeft.Add(cs);
                }
                if (tiles.Count == 0) Log(GHNightshroud.CardId(cs), $"{cs.Name}: no walkable hex to place a Tear in: places nothing");
            }
            catch (Exception e)
            {
                if (GHClasses.Reported.Add("GHTearWalkable")) Plugin.Log.LogError("Nightshroud Tears: walkable hexes: " + e);
            }
        }

        [HarmonyPatch(typeof(CAbilityCreateShadow), nameof(CAbilityCreateShadow.Perform))]
        [HarmonyFinalizer]
        private static Exception TakeBack(CAbilityCreateShadow __instance, Exception __exception)
        {
            if (__instance != null && NoHexLeft.Remove(__instance)) __instance.FromShadowMark = false;
            return __exception;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScenarioRuleLibrary;

namespace FrosthavenMods
{
    /// <summary>
    /// A Gloomhaven class's summon that infuses "any element" or "Fire, Air or Dark" (2nd edition Prismatic Unicorn,
    /// Elemental Conduit; 1st edition Mana Sphere, Burning Avatar...) lets its summoner pick, as printed. Until Steam build
    /// 26406455 (2026-11-04) Frosthaven showed the element picker for every figure; that build gives every non-player
    /// figure (monsters and hero summons alike) a random element from the scenario dice instead (CAbilityInfuse.Perform,
    /// state ShowPicker: "TargetingActor.Type != Player" -> Infusing, DoInfuse picks with ScenarioRNG). For a summon of a
    /// pack class (its summoner a player of a Gloomhaven class) the picker is shown again, exactly as before: the two
    /// "Type != Player" tests of the ShowPicker state read the summon as a player. DoInfuse already takes the picked
    /// element for a hero summon with a summoner. Frosthaven's own classes' summons keep the game's new behaviour.
    /// Logs "GHRule SummonInfusePicker card 0 ...".
    /// </summary>
    [HarmonyPatch]
    internal static class GHSummonInfusePicker
    {
        private static readonly MethodInfo GetType_ = AccessTools.PropertyGetter(typeof(CActor), nameof(CActor.Type));
        private static readonly ConstructorInfo FocusMessage = AccessTools.FirstConstructor(typeof(CActorIsSelectingTargetingFocus_MessageData), c => true);

        [HarmonyPatch(typeof(CAbilityInfuse), nameof(CAbilityInfuse.Perform))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            // only the Type reads of the ShowPicker state: those between the state switch and that state's "select a
            // target" message (the stunned/asleep branch is emitted before the switch, the Infusing state after it)
            int swapped = 0;
            bool started = false, done = false;
            foreach (CodeInstruction ins in code)
            {
                if (!started && ins.opcode == OpCodes.Switch) started = true;
                if (!done && ins.opcode == OpCodes.Newobj && Equals(ins.operand, FocusMessage)) done = true;
                if (started && !done && (ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && Equals(ins.operand, GetType_))
                {
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(GHSummonInfusePicker), nameof(PickerType))).MoveLabelsFrom(ins);
                    swapped++;
                    continue;
                }
                yield return ins;
            }
            if (swapped != 2) Plugin.Log.LogWarning($"Gloomhaven summons: element picker not restored (the game's code changed: {swapped} reads)");
        }

        private static CActor.EType PickerType(CActor actor)
        {
            CActor.EType type = actor.Type;
            try
            {
                if (type == CActor.EType.HeroSummon && actor is CHeroSummonActor summon && summon.Summoner is CPlayerActor player
                    && player.CharacterClass != null && GHClasses.IsGloomhavenClass(player.CharacterClass.AbilityCardArt, out _))
                {
                    Plugin.Log.LogInfo($"GHRule SummonInfusePicker card 0 {summon.Class?.ID ?? "summon"} of {player.CharacterClass.ID}: the summoner picks the element");
                    return CActor.EType.Player;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Gloomhaven summons: element picker check: " + e.Message); }
            return type;
        }
    }
}

using System;
using HarmonyLib;
using ScenarioRuleLibrary;

namespace FrosthavenMods
{
    /// <summary>
    /// "Instead set your current hit point value to N" must be the hit points the figure ends the damage with. The fixes
    /// for the engine's set-to-N step (GHBerserker2e.DefyDeath, always; BugFixes.SetHealthAfter, Boneshaper perk 6 and
    /// the Cracked Idol under Game bug fixes) correct the hit points right after the step, but other prevent bonuses
    /// toggled on the same hit run after it in the same loop (GameState.ContinueActorDamagedAfterSelectingPlayerActorToBurnCards)
    /// and hand their prevented damage back: Numb the Pain (CPreventDamageActiveBonus_PreventPartialDamage) heals its 1
    /// point, so the bench (2026-11-05 round 6) saw Defy Death end at 2. The hit was lethal anyway and the set-to-N
    /// replaces its damage, so nothing may be handed back afterwards: each fix pins the figure to N for the current
    /// damage resolution, and just before the game finishes it (GameState.FinishActorDamaged: the "takes X damage and is
    /// now at Y health" line, the on-damaged listeners) the hit points are put to exactly N. Only for the damage data the
    /// pin was made in; a pin left from an aborted resolution is dropped at the next finish.
    /// </summary>
    [HarmonyPatch]
    internal static class SetHealthPin
    {
        private static object _damage;   // the GameState.CurrentDamageData the pin belongs to
        private static CActor _actor;
        private static int _value;
        private static string _who;

        /// <summary>Pin <paramref name="actor"/> to <paramref name="value"/> hit points at the end of the current damage
        /// resolution; <paramref name="who"/> starts the log line (e.g. "GHRule DefyDeath card 0 perk Defy Death").</summary>
        internal static void Pin(CActor actor, int value, string who)
        {
            _damage = GameState.CurrentDamageData;
            _actor = actor;
            _value = value;
            _who = who;
        }

        [HarmonyPatch(typeof(GameState), nameof(GameState.FinishActorDamaged))]
        [HarmonyPrefix]
        private static void BeforeFinish()
        {
            if (_actor == null) return;
            CActor actor = _actor;
            object pinned = _damage;
            int value = _value;
            string who = _who;
            try
            {
                object damage = GameState.CurrentDamageData;
                if (!ReferenceEquals(damage, pinned)) { _actor = null; _damage = null; return; }   // stale: drop it
                _actor = null;
                _damage = null;
                if (!ReferenceEquals(GameState.CurrentDamageData.ActorDamaged, actor) || actor.IsDead || actor.Health == value) return;
                int was = actor.Health;
                actor.Health = value;
                Plugin.Log.LogInfo($"{who}: hit points {was} -> {actor.Health} at the end of the damage (a prevent toggled with it handed damage back after the set to {value})");
            }
            catch (Exception e) { Plugin.Log.LogError("Set hit points pin: " + e); }
        }
    }
}

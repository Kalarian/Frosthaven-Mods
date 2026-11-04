using System;
using System.Collections.Generic;
using System.Linq;
using FHRL;
using HarmonyLib;
using MapRuleLibrary.YML.Shared;
using ScenarioRuleLibrary;

namespace FrosthavenMods
{
    /// <summary>
    /// The 2nd edition Elementalist's printed rules that are not card data (card-accuracy pass, 2026-11-02):
    ///   - "... if you consume two or more elements" (Malleable Evocation top, Shaping the Ether top, Prismatic Barrage
    ///     bottom, Eye of the Hurricane bottom): the bonus is the card's element-less consume named <c>?CTwo</c>. It is
    ///     never a button (hidden from the consume bar): it switches on by itself when the action's toggled element
    ///     consumes reach two and off again when they drop below two, on every peer alike (CPhaseAction's own toggle,
    ///     called from inside the toggle every peer runs). "GHRule TwoOrMoreConsumes".
    ///   - Pulsing Cores bottom (card 32809): "at the end of this and your next five turns, in order: Fire/Ice, Air/Earth,
    ///     Light/Dark" (twice): the end-of-turn infuse offers only the pair for the bonus's slot (slot 1 and 4 Fire/Ice,
    ///     2 and 5 Air/Earth, 3 and 6 Light/Dark). "GHRule PulsingCores".
    ///   - Lingering Essence top (card 32811, a persistent marker): "Whenever an enemy consumes an element, you may infuse
    ///     that element": asked when a monster hostile to the holder consumes (ElementInfusionBoardManager.EnemyConsume);
    ///     on yes the element is infused for the holder, strong at the end of that monster's turn (Frosthaven's pending
    ///     infusions, processed when the monster set finishes). "GHRule LingeringEssence".
    ///   - Class rule, mixed and wild infusions: "you choose which element you are infusing at the end of that turn": an
    ///     Elementalist's picker infusion of two or more elements (or any element) during her own turn is noted, not
    ///     asked; at the end of the turn the picker comes for each noted infusion and the element goes straight to the
    ///     strong column. "GHRule DeferredInfusion".
    ///   - Primed (perk Elementalist210): "At the start of each scenario, you may infuse any": an optional infuse-any with
    ///     the picker among the scenario-start abilities (Frosthaven's own StartScenarioAbilities queue, HIVE's mode
    ///     choice), strong at once. "GHRule Primed" when queued, and again naming the element infused (or "declined":
    ///     the picker's Skip clears the pick, which is the printed "may" declined).
    ///   - Elemental Mastery (perk Elementalist212): Fire, Ice, Air and Earth do not wane at the end of the round; Light
    ///     and Dark do (Frosthaven's ElementsDontWane holds all six). "GHRule ElementalMastery".
    ///   - Masteries: FrosthavenMods_ConsumesInOneTurn (Value turns with Amount or more element consumes, from the element
    ///     records) and FrosthavenMods_AllSixElementsInScenarios (all six elements strong or waning at once, in Value
    ///     different scenarios). The second is seen as it happens (a hidden resource GH2EAllSixElements on the
    ///     Elementalist, saved with the scenario) and counted per character across scenarios in synced campaign state,
    ///     a marker in CampaignState.LootedChestTreasureTableIDs ("FHMODS:AllSix:&lt;character id&gt;=&lt;scenario ids&gt;", as
    ///     DwarfTweaks' Boneshaper count), at the scenario result every peer receives.
    /// Gated on the pack's Elementalist2ID class, card IDs 32801-32829 and perk IDs: inert without the 2nd edition pack.
    /// </summary>
    [HarmonyPatch]
    internal static class GHElementalist2e
    {
        internal const string ClassId = "Elementalist2ID";
        private const int FirstCard = 32801, LastCard = 32829;
        private const int PulsingCores = 32809, LingeringEssence = 32811;
        private const string Primed = "Elementalist210", ElementalMastery = "Elementalist212";
        private const string AllSixResource = "GH2EAllSixElements";
        private const string AllSixMarker = "FHMODS:AllSix:";
        private static readonly MasteryID AllSixMastery = new MasteryID("Elementalist2_MASTERY_2");
        internal const string ConsumesTag = "FrosthavenMods_ConsumesInOneTurn";
        internal const string AllSixTag = "FrosthavenMods_AllSixElementsInScenarios";

        private static readonly ElementInfusionBoardManager.EElement[] Six =
        {
            ElementInfusionBoardManager.EElement.Fire, ElementInfusionBoardManager.EElement.Ice, ElementInfusionBoardManager.EElement.Air,
            ElementInfusionBoardManager.EElement.Earth, ElementInfusionBoardManager.EElement.Light, ElementInfusionBoardManager.EElement.Dark,
        };

        private static readonly HashSet<string> Reported = new HashSet<string>();

        private static void Report(string what, Exception e)
        {
            if (Reported.Add(what)) Plugin.Log.LogError($"Gloomhaven 2e Elementalist: {what} failed: {e}");
        }

        private static int CardId(CAbility a, CActor actor = null)
        {
            try { return a?.GetAbilityBaseCard(actor)?.ID ?? 0; } catch { return 0; }
        }

        /// <summary>The card id a GHRule line names: a pack card's id, else 0 (an attack modifier's, item's or dummy card's id
        /// is a hash or a negative running number, not a card the reader can look up).</summary>
        private static int LogId(CBaseCard c) => c != null && c.ID >= 20000 && c.ID <= 39999 ? c.ID : 0;

        /// <summary>Where an infusion came from, for the log: the card's name, or its kind when it is not a pack card.</summary>
        private static string Source(CBaseCard c) =>
            c == null ? "no card" : LogId(c) != 0 ? c.StrictName
            : c.CardType == CBaseCard.ECardType.AttackModifier ? "attack modifier" : c.CardType.ToString();

        private static bool IsElementalist(CActor a) => a is CPlayerActor p && p.CharacterClass?.ID == ClassId;

        // ================================================================== two or more consumes

        private static bool IsTwoBonus(CActionAugmentation a, int cardId) =>
            a != null && cardId >= FirstCard && cardId <= LastCard && (a.Elements == null || a.Elements.Count == 0)
            && a.Name != null && a.Name.EndsWith("CTwo", StringComparison.Ordinal);

        private static bool s_Syncing;

        private static void SyncTwo(CPhaseAction phase)
        {
            if (s_Syncing || phase == null) return;
            // (2026-11-03 sweep: GameState.CurrentAction is null while the action runs, so this never synced: the phase's own)
            GameState.CurrentActorAction current = GHCurrentAction.Get(phase);
            int cardId = current?.BaseCard?.ID ?? 0;
            if (cardId < FirstCard || cardId > LastCard || current.Action?.Augmentations == null) return;
            CActionAugmentation two = current.Action.Augmentations.FirstOrDefault(a => IsTwoBonus(a, cardId));
            if (two == null) return;
            List<CActionAugmentation> toConsume = phase.ActionAugmentationsToConsume ?? new List<CActionAugmentation>();
            List<CActionAugmentation> consumed = phase.ActionAugmentationsConsumed ?? new List<CActionAugmentation>();
            if (consumed.Any(a => a?.Name == two.Name)) return;   // already spent with its action
            int elements = toConsume.Concat(consumed).Where(a => a?.Elements != null && a.Elements.Count > 0 && !IsTwoBonus(a, cardId))
                .Select(a => a.Name).Distinct().Count();
            CActionAugmentation on = toConsume.FirstOrDefault(a => a?.Name == two.Name);
            if ((elements >= 2) == (on != null)) return;
            s_Syncing = true;
            try { phase.ToggleActionAugmentation(on ?? two); }
            finally { s_Syncing = false; }
            Plugin.Log.LogInfo($"GHRule TwoOrMoreConsumes card {cardId} {two.Name} {(on == null ? "on" : "off")}: {elements} element consume(s) toggled");
        }

        [HarmonyPatch(typeof(CPhaseAction), nameof(CPhaseAction.ToggleActionAugmentation))]
        [HarmonyPostfix]
        private static void AfterToggle(CPhaseAction __instance)
        {
            try { SyncTwo(__instance); } catch (Exception e) { Report("two or more consumes", e); }
        }

        [HarmonyPatch(typeof(CPhaseAction), nameof(CPhaseAction.RefreshConsumeBar))]
        [HarmonyPostfix]
        private static void AfterRefresh(CPhaseAction __instance)
        {
            try { SyncTwo(__instance); } catch (Exception e) { Report("two or more consumes (refresh)", e); }
        }

        /// <summary>The bonus is never a button of its own: the plugin switches it.</summary>
        [HarmonyPatch(typeof(UIUseAugmentationsBar), nameof(UIUseAugmentationsBar.Show))]
        [HarmonyPrefix]
        private static void HideTwoButton(List<UIUseAugmentationsBar.ConsumeAugmentationParam> consumes)
        {
            try
            {
                int cardId = GHCurrentAction.Get()?.BaseCard?.ID ?? 0;   // (GameState.CurrentAction is null in the action phase)
                if (cardId < FirstCard || cardId > LastCard || consumes == null) return;
                consumes.RemoveAll(c => IsTwoBonus(c.Augmentation, cardId));
            }
            catch (Exception e) { Report("two or more consumes (bar)", e); }
        }

        // ================================================================== Pulsing Cores, deferred infusions

        private static readonly ElementInfusionBoardManager.EElement[][] CorePairs =
        {
            new[] { ElementInfusionBoardManager.EElement.Fire, ElementInfusionBoardManager.EElement.Ice },
            new[] { ElementInfusionBoardManager.EElement.Air, ElementInfusionBoardManager.EElement.Earth },
            new[] { ElementInfusionBoardManager.EElement.Light, ElementInfusionBoardManager.EElement.Dark },
        };

        private struct Deferred { public CActor Actor; public List<ElementInfusionBoardManager.EElement> Elements; public CBaseCard Card; }
        private static readonly List<Deferred> s_Deferred = new List<Deferred>();
        /// <summary>Infusions noted at Start, waiting for their Perform: only a performed infusion is deferred to the turn's
        /// end (an infuse started, undone and replayed is noted once; one undone for good is never asked).</summary>
        private static readonly Dictionary<CAbilityInfuse, Deferred> s_Skip = new Dictionary<CAbilityInfuse, Deferred>();
        /// <summary>The end-of-turn infuse abilities queued for noted infusions, with the note (its source card, for the log).</summary>
        private static readonly Dictionary<CAbility, Deferred> s_EndOfTurn = new Dictionary<CAbility, Deferred>();
        private static object s_DeferredState;
        private static readonly AccessTools.FieldRef<CAbility, bool> CanUndo = AccessTools.FieldRefAccess<CAbility, bool>("m_CanUndo");

        private static void NewScenarioCheck()
        {
            if (ReferenceEquals(s_DeferredState, ScenarioManager.CurrentScenarioState)) return;
            s_DeferredState = ScenarioManager.CurrentScenarioState;
            s_Deferred.Clear();
            s_Skip.Clear();
            s_EndOfTurn.Clear();
        }

        [HarmonyPatch(typeof(CAbilityInfuse), nameof(CAbilityInfuse.Start))]
        [HarmonyPrefix]
        private static void BeforeInfuseStart(CAbilityInfuse __instance, CActor targetActor)
        {
            try
            {
                // The prefix runs before Start sets TargetingActor: an end-of-turn bonus's infuse is a fresh full copy of the
                // bonus's AddAbility (PhaseManager.NextActiveBonusOrScenarioModifier), whose TargetingActor is null until
                // Start, so the actor (and the card lookup that needs it) comes from Start's own argument.
                CActor actor = targetActor ?? __instance?.TargetingActor;
                if (actor == null || __instance.ElementsToInfuse == null) return;
                if (__instance.ElementsToInfuse.Contains(ElementInfusionBoardManager.EElement.Any))
                {
                    CActiveBonus cores = PulsingCoresBonus(__instance, actor);
                    if (cores != null) { PulsingCoresPair(__instance, cores); return; }
                }
                CBaseCard baseCard = null;
                try { baseCard = __instance.GetAbilityBaseCard(actor); } catch { }
                int card = baseCard?.ID ?? 0;
                if (card == PulsingCores) return;   // its infuse with no bonus found: left as the card data has it
                if (!IsElementalist(actor) || !__instance.ShowPicker || __instance.InfuseOnlyWaning) return;
                if (__instance.GetMiscVar("GH2E_DeferredInfuse").GetBool()) return;
                // a start/end-of-turn bonus's own infuse already runs at its moment (the end-of-turn step has been collected)
                if (GameState.PendingStartEndTurnAbilityBonusTriggers?.Any(b =>
                        (b is CEndTurnAbilityActiveBonus e && ReferenceEquals(e.AddAbility, __instance))
                        || (b is CStartTurnAbilityActiveBonus st && ReferenceEquals(st.AddAbility, __instance))) == true) return;
                if (!(__instance.ElementsToInfuse.Contains(ElementInfusionBoardManager.EElement.Any) || __instance.ElementsToInfuse.Count > 1)) return;
                if (GameState.TurnActor != actor || !(PhaseManager.CurrentPhase is CPhaseAction)) return;
                // an extra turn whose end the engine doesn't scan for end-of-turn bonuses (PhaseManager EndTurn: only
                // BothActionsLater / SingleCardAnyActionAtTheEndOfTurn) has no place to ask at its end: the noted infusion
                // would wait a round, or be lost. The element is picked now instead (it still infuses at the turn's end).
                CActor taker = actor;
                if (taker.IsTakingExtraTurn && taker.TakingExtraTurnOfType != CAbilityExtraTurn.EExtraTurnType.BothActionsLater
                    && taker.TakingExtraTurnOfType != CAbilityExtraTurn.EExtraTurnType.SingleCardAnyActionAtTheEndOfTurn)
                {
                    Plugin.Log.LogInfo($"GHRule DeferredInfusion card {LogId(baseCard)} {string.Join("/", __instance.ElementsToInfuse)} ({Source(baseCard)}): extra turn ({taker.TakingExtraTurnOfType}) with no end-of-turn step: the element is picked now");
                    return;
                }
                NewScenarioCheck();
                s_Skip[__instance] = new Deferred
                {
                    Actor = actor,
                    Elements = __instance.ElementsToInfuse.ToList(),
                    Card = baseCard ?? __instance.ParentBaseCard,
                };
            }
            catch (Exception e) { Report("infuse start", e); }
        }

        [HarmonyPatch(typeof(CAbilityInfuse), nameof(CAbilityInfuse.Perform))]
        [HarmonyPrefix]
        private static bool BeforeInfusePerform(CAbilityInfuse __instance, ref bool __result)
        {
            if (__instance == null || !s_Skip.TryGetValue(__instance, out Deferred d)) return true;
            s_Skip.Remove(__instance);
            try
            {
                NewScenarioCheck();
                s_Deferred.Add(d);
                Plugin.Log.LogInfo($"GHRule DeferredInfusion card {LogId(d.Card)} {string.Join("/", d.Elements)} ({Source(d.Card)}): the element is chosen at the end of the turn (one picker for this infusion)");
                __instance.AbilityHasHappened = true;
                CanUndo(__instance) = false;
                PhaseManager.NextStep();
            }
            catch (Exception e) { Report("deferred infuse skip", e); }
            __result = true;
            return false;
        }

        /// <summary>The Pulsing Cores bonus whose end-of-turn infuse this is: the pending end-turn trigger whose AddAbility is
        /// this very ability (PhaseManager sets it to the copy it runs), else, when the running action is the bonus's own
        /// (its CurrentActorAction carries the bonus's card) or the ability resolves to the card, the actor's bonus.</summary>
        private static CActiveBonus PulsingCoresBonus(CAbilityInfuse infuse, CActor me)
        {
            List<CActiveBonus> pending = GameState.PendingStartEndTurnAbilityBonusTriggers;
            CActiveBonus bonus = pending?.OfType<CEndTurnAbilityActiveBonus>()
                .FirstOrDefault(b => ReferenceEquals(b.AddAbility, infuse) && b.BaseCard?.ID == PulsingCores);
            if (bonus != null) return bonus;
            if (GHCurrentAction.Get()?.BaseCard?.ID != PulsingCores && CardId(infuse, me) != PulsingCores) return null;
            return pending?.OfType<CEndTurnAbilityActiveBonus>().FirstOrDefault(b => b.BaseCard?.ID == PulsingCores && b.Actor == me)
                ?? me.ActiveBonuses?.FirstOrDefault(b => b?.BaseCard?.ID == PulsingCores && b.HasBehaviour(CActiveBonus.EActiveBonusBehaviourType.EndTurnAbility));
        }

        private static void PulsingCoresPair(CAbilityInfuse infuse, CActiveBonus bonus)
        {
            int slot = Math.Max(0, bonus.TrackerIndex);          // not yet advanced: the action's end advances it
            var pair = CorePairs[slot % 3];
            infuse.ElementsToInfuse = pair.ToList();
            Plugin.Log.LogInfo($"GHRule PulsingCores card {PulsingCores} slot {slot + 1} of 6: infuse {pair[0]} or {pair[1]}");
        }

        private static CPhase s_LastEnd;

        /// <summary>PhaseManager collects the turn actor's end-of-turn bonuses with this call (inside CPhaseEndTurn, after
        /// it cleared the pending lists): the noted infusions are queued here (GHTinkerer queues its own the same way).</summary>
        [HarmonyPatch(typeof(CActiveBonus), nameof(CActiveBonus.FindApplicableActiveBonuses),
            new[] { typeof(CActor), typeof(CAbility.EAbilityType), typeof(CActiveBonus.EActiveBonusBehaviourType), typeof(bool) })]
        [HarmonyPostfix]
        private static void AfterFindBonuses(CActor actor, CAbility.EAbilityType type, CActiveBonus.EActiveBonusBehaviourType behaviourType)
        {
            if (type != CAbility.EAbilityType.AddActiveBonus || actor == null || actor != GameState.InternalCurrentActor) return;
            if (behaviourType != CActiveBonus.EActiveBonusBehaviourType.EndTurnAbility) return;
            try
            {
                if (!(PhaseManager.CurrentPhase is CPhaseEndTurn end) || end.m_SentEndTurnMessage || ReferenceEquals(end, s_LastEnd)) return;
                s_LastEnd = end;
                NewScenarioCheck();
                if (s_Deferred.Count == 0 || GameState.PendingScenarioModifierAbilities == null) return;
                foreach (Deferred d in s_Deferred.Where(d => d.Actor == actor).ToList())
                {
                    s_Deferred.Remove(d);
                    if (d.Actor.IsDead) continue;
                    // No parent base card (2026-11-03 crash fix): the picker (UIUseAbilitiesBar.GetInfusions) reads a set
                    // ParentBaseCard as "an enhancement's wild infuse on this hand card" and looks the card up in the hand: an
                    // attack modifier's card is not there (null -> "Could not process Show Element Picker"), and even a hand
                    // card would offer only its enhancement buttons. The engine sets it only on enhancement infuses; without
                    // it the ability's own elements are the picker's choices, as for a printed "Fire/Ice" or wild infuse.
                    CAbility infuse = CAbility.CreateAbility(CAbility.EAbilityType.Infuse, CAbilityFilterContainer.CreateDefaultFilter(), isMonster: false, isTargetedAbility: false,
                        elementsToInfuse: d.Elements.ToList(), showElementPicker: true);
                    if (infuse == null) continue;
                    s_EndOfTurn[infuse] = d;
                    infuse.SetMiscVar("GH2E_DeferredInfuse", new TValue(true));
                    infuse.SetMiscVar("InfuseAsStrong", new TValue(true));
                    infuse.SkipAnim = true;
                    GameState.PendingScenarioModifierAbilities.Add(new Tuple<CAbility, CActor>(infuse, actor));
                    Plugin.Log.LogInfo($"GHRule DeferredInfusion card {LogId(d.Card)} end of turn: {GHPlague.NameOf(actor)} picks {string.Join("/", d.Elements)} ({Source(d.Card)}) now (strong)");
                }
            }
            catch (Exception e) { Report("deferred infusion at turn end", e); }
        }

        // ================================================================== Lingering Essence

        [HarmonyPatch(typeof(ElementInfusionBoardManager), nameof(ElementInfusionBoardManager.EnemyConsume))]
        [HarmonyPostfix]
        private static void AfterEnemyConsume(ElementInfusionBoardManager.EElement element, CActor actor)
        {
            try
            {
                if (actor == null || element == ElementInfusionBoardManager.EElement.Any || ScenarioManager.Scenario?.PlayerActors == null) return;
                foreach (CPlayerActor p in ScenarioManager.Scenario.PlayerActors.ToList())
                {
                    if (p == null || p.IsDead || !CActor.AreActorsEnemies(p.Type, actor.Type, p, actor)) continue;
                    if (p.ActiveBonuses == null || !p.ActiveBonuses.Any(b => b?.BaseCard?.ID == LingeringEssence)) continue;
                    if (!GHPlague.Ask(p, false, "FHMODS_ELEM2_LINGER", "FHMODS_ELEM2_INFUSE", "FHMODS_ELEM2_NO", GHPlague.NameOf(actor), element.ToString(), GHPlague.NameOf(p)))
                    {
                        Plugin.Log.LogInfo($"GHRule LingeringEssence card {LingeringEssence} {GHPlague.NameOf(actor)} consumed {element}: {GHPlague.NameOf(p)} declined");
                        continue;
                    }
                    ElementInfusionBoardManager.Infuse(element, p);
                    Plugin.Log.LogInfo($"GHRule LingeringEssence card {LingeringEssence} {GHPlague.NameOf(actor)} consumed {element}: {GHPlague.NameOf(p)} infuses it (strong at the end of that monster's turn)");
                }
            }
            catch (Exception e) { Report("Lingering Essence", e); }
        }

        // ================================================================== Primed

        [HarmonyPatch(typeof(PhaseManager), nameof(PhaseManager.SetNextPhase))]
        [HarmonyPostfix]
        private static void AfterSetPhase(CPhase.PhaseType type)
        {
            if (type != CPhase.PhaseType.StartScenarioEffects) return;
            try
            {
                if (GameState.PendingScenarioModifierAbilities == null || ScenarioManager.Scenario?.PlayerActors == null) return;
                foreach (CPlayerActor p in ScenarioManager.Scenario.PlayerActors)
                {
                    if (!GHPerks.HasPerk(p, Primed)) continue;
                    CAbility infuse = CAbility.CreateAbility(CAbility.EAbilityType.Infuse, CAbilityFilterContainer.CreateDefaultFilter(), isMonster: false, isTargetedAbility: false,
                        elementsToInfuse: new List<ElementInfusionBoardManager.EElement> { ElementInfusionBoardManager.EElement.Any }, showElementPicker: true);
                    if (infuse == null) continue;
                    infuse.SetMiscVar("InfuseAsStrong", new TValue(true));
                    infuse.SetMiscVar("GH2E_DeferredInfuse", new TValue(true));
                    infuse.SetMiscVar("GH2E_Primed", new TValue(true));
                    infuse.SkipAnim = true;
                    GameState.PendingScenarioModifierAbilities.Add(new Tuple<CAbility, CActor>(infuse, p));
                    Plugin.Log.LogInfo($"GHRule Primed card 0 Primed: {GHPlague.NameOf(p)} may infuse any element at the start of the scenario");
                }
            }
            catch (Exception e) { Report("Primed", e); }
        }

        /// <summary>The outcome of a Primed or end-of-turn (deferred) infusion, named: the element picked and its column
        /// now (strong), or "declined" when the picker was skipped (Skip clears the pick: the "may" is declined).</summary>
        [HarmonyPatch(typeof(CAbilityInfuse), nameof(CAbilityInfuse.AbilityEnded))]
        [HarmonyPostfix]
        private static void AfterInfuseEnded(CAbilityInfuse __instance)
        {
            try
            {
                if (__instance == null || !__instance.GetMiscVar("GH2E_DeferredInfuse").GetBool()) return;
                bool primed = __instance.GetMiscVar("GH2E_Primed").GetBool();
                string who = GHPlague.NameOf(__instance.TargetingActor);
                var picked = (__instance.SelectedElementsToInfuse ?? new List<ElementInfusionBoardManager.EElement>())
                    .Where(e => e != ElementInfusionBoardManager.EElement.Any).Distinct().ToList();
                string what = __instance.HasInfusedAnElement && picked.Count > 0
                    ? "infuses " + string.Join("/", picked.Select(e => $"{e} ({ElementInfusionBoardManager.ElementColumn(e)})"))
                    : "declined (no element infused)";
                // Stats: an "as strong" infusion (ElementInfusionBoardManager.Infuse(..., asStrong: true)) only sets the
                // column (SetElementInstantly) and adds no SEventElement, the event StatsDataStorage.ScrapeEventLog turns
                // into the hero's Infusions row (the queued path, ProcessEndTurnInfusions, adds one per element). Add
                // the same event the queued path adds. Runs on every client's rules thread like the infusion itself.
                if (__instance.HasInfusedAnElement && __instance.TargetingActor != null)
                {
                    CActor a = __instance.TargetingActor;
                    foreach (var e in picked.Where(e => ElementInfusionBoardManager.ElementColumn(e) == ElementInfusionBoardManager.EColumn.Strong))
                        SEventLogMessageHandler.AddEventLogMessage(new SEventElement(ESESubTypeElement.Infused, e, a.Class?.ID, a.Type, false,
                            a.Tokens?.CheckPositiveTokens, a.Tokens?.CheckNegativeTokens));
                }
                if (primed) Plugin.Log.LogInfo($"GHRule Primed card 0 Primed: {who} {what}");
                else
                {
                    s_EndOfTurn.TryGetValue(__instance, out Deferred d);
                    s_EndOfTurn.Remove(__instance);
                    Plugin.Log.LogInfo($"GHRule DeferredInfusion card {LogId(d.Card)} end of turn: {who} {what} ({Source(d.Card)})");
                }
            }
            catch (Exception e) { Report("infusion outcome", e); }
        }

        // ================================================================== Elemental Mastery

        private static readonly ElementInfusionBoardManager.EElement[] Held =
        {
            ElementInfusionBoardManager.EElement.Fire, ElementInfusionBoardManager.EElement.Ice,
            ElementInfusionBoardManager.EElement.Air, ElementInfusionBoardManager.EElement.Earth,
        };

        [HarmonyPatch(typeof(ElementInfusionBoardManager), nameof(ElementInfusionBoardManager.EndRound))]
        [HarmonyPrefix]
        private static void BeforeEndRound(CActor.EType lastActorType, out List<ElementInfusionBoardManager.EElement> __state)
        {
            __state = null;
            try
            {
                CPlayerActor holder = ScenarioManager.Scenario?.PlayerActors?.FirstOrDefault(p => p != null && !p.IsDead && GHPerks.HasPerk(p, ElementalMastery));
                if (holder == null) return;
                ElementInfusionBoardManager.ProcessEndTurnInfusions(lastActorType);   // the round's pending infusions first (EndRound's own call then finds none)
                __state = Held.Where(e => ElementInfusionBoardManager.ElementColumn(e) == ElementInfusionBoardManager.EColumn.Strong).ToList();
            }
            catch (Exception e) { Report("Elemental Mastery", e); }
        }

        [HarmonyPatch(typeof(ElementInfusionBoardManager), nameof(ElementInfusionBoardManager.EndRound))]
        [HarmonyPostfix]
        private static void AfterEndRound(List<ElementInfusionBoardManager.EElement> __state)
        {
            if (__state == null || __state.Count == 0) return;
            try
            {
                foreach (var e in __state) ElementInfusionBoardManager.SetElementInstantly(e, ElementInfusionBoardManager.EColumn.Strong);
                Plugin.Log.LogInfo($"GHRule ElementalMastery card 0 Elemental Mastery: {string.Join(", ", __state)} stay strong at the end of the round");
            }
            catch (Exception e) { Report("Elemental Mastery (restore)", e); }
        }

        // ================================================================== all six elements strong or waning (mastery 2)

        private static void CheckAllSix(string why)
        {
            if (ScenarioManager.Scenario?.PlayerActors == null) return;
            if (!Six.All(e => ElementInfusionBoardManager.ElementColumn(e) != ElementInfusionBoardManager.EColumn.Inert)) return;
            foreach (CPlayerActor p in ScenarioManager.Scenario.PlayerActors)
            {
                if (!IsElementalist(p) || p.GetCharacterResourceAmount(AllSixResource) > 0) continue;
                p.AddCharacterResource(AllSixResource, 1);
                Plugin.Log.LogInfo($"GHRule AllSixElements card 0 mastery: all six elements strong or waning at once ({why}); scenario noted for {GHPlague.NameOf(p)}");
            }
        }

        [HarmonyPatch(typeof(ElementInfusionBoardManager), nameof(ElementInfusionBoardManager.ProcessEndTurnInfusions))]
        [HarmonyPostfix]
        private static void AfterProcessInfusions()
        {
            try { CheckAllSix("end-of-turn infusions"); } catch (Exception e) { Report("all six elements", e); }
        }

        [HarmonyPatch(typeof(ElementInfusionBoardManager), nameof(ElementInfusionBoardManager.SetElementInstantly))]
        [HarmonyPostfix]
        private static void AfterSetInstantly()
        {
            try { CheckAllSix("element set strong"); } catch (Exception e) { Report("all six elements", e); }
        }

        private static List<string> SeenScenarios(CampaignState state, string characterId, out string old)
        {
            string prefix = AllSixMarker + characterId + "=";
            old = state?.LootedChestTreasureTableIDs?.FirstOrDefault(s => s != null && s.StartsWith(prefix, StringComparison.Ordinal));
            return old == null ? new List<string>() : old.Substring(prefix.Length).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        private static bool NotedThisScenario()
        {
            CScenario s = ScenarioManager.Scenario;
            if (s == null) return false;
            return s.PlayerActors.Concat(s.ExhaustedPlayers ?? new List<CPlayerActor>())
                .Any(p => IsElementalist(p) && p.GetCharacterResourceAmount(AllSixResource) > 0);
        }

        [HarmonyPatch(typeof(ScenarioController), nameof(ScenarioController.CompleteActiveScenario))]
        [HarmonyPrefix]
        private static void CountAllSix(ScenarioController __instance, ScenarioResult result)
        {
            if (result == null || result.isRestarting) return;
            try
            {
                CampaignState state = __instance.CampaignController?.State;
                if (state == null) return;
                // copied when the scenario ended (GHScenarioEnd): the scenario may be gone by now
                string scenarioId = GHScenarioEnd.ScenarioId(out string idFrom);
                int flag = GHScenarioEnd.Resource(ClassId, AllSixResource, out string flagFrom);
                bool noted = flag > 0;
                if (result.Characters.Any(r => r.Character?.ID.ID == ClassId))
                    Plugin.Log.LogInfo($"GHRule AllSixElements card 0 mastery: read all-six flag {flag} from {flagFrom}, scenario {scenarioId} from {idFrom}");
                foreach (ScenarioResult.CharacterResult r in result.Characters)
                {
                    if (r.Character?.ID.ID != ClassId) continue;
                    CharacterState c = state.PartyCharacters.FirstOrDefault(p => p.ClassDef == r.Character);
                    if (c == null || c.CompletedMasteryIDs.Contains(AllSixMastery)) continue;
                    List<string> seen = SeenScenarios(state, c.ID.ID.ToString(), out string old);
                    if (noted && !seen.Contains(scenarioId))
                    {
                        seen.Add(scenarioId);
                        if (old != null) state.LootedChestTreasureTableIDs.Remove(old);
                        state.LootedChestTreasureTableIDs.Add(AllSixMarker + c.ID.ID.ToString() + "=" + string.Join(";", seen));
                    }
                    Plugin.Log.LogInfo($"GHRule AllSixElements card 0 mastery: {seen.Count} of 3 different scenarios with all six elements strong or waning{(noted ? " (this one counted)" : "")}");
                    if (seen.Count >= 3 && result.ScenarioWon && !r.MasteriesCompleted.Contains(AllSixMastery))
                        r.MasteriesCompleted.Add(AllSixMastery);
                }
            }
            catch (Exception e) { Report("all six elements (career count)", e); }
        }

        // ================================================================== mastery tags

        [HarmonyPatch(typeof(CUnlockCondition), "CheckUnlockConditionTarget")]
        [HarmonyPrefix]
        private static bool Answer(CUnlockConditionTarget unlockConditionTarget, List<CPlayerStats> comparePlayerStats,
                                   ref int totalConditions, ref int conditionsMet, ref bool __result)
        {
            List<string> tags = unlockConditionTarget?.TargetEnemyFamilies;
            if (tags == null || !(tags.Contains(ConsumesTag) || tags.Contains(AllSixTag))) return true;
            List<CPlayerStats> stats = (comparePlayerStats ?? new List<CPlayerStats>()).Where(s => s != null).ToList();
            try
            {
                if (tags.Contains(ConsumesTag))
                {
                    int needed = Math.Max(1, unlockConditionTarget.Value), per = Math.Max(1, unlockConditionTarget.Amount);
                    var byRound = new Dictionary<int, int>();
                    foreach (CPlayerStats s in stats)
                        foreach (CPlayerStatsElement e in s.Consumed ?? Enumerable.Empty<CPlayerStatsElement>())
                            if (e != null && e.Round > 0) byRound[e.Round] = (byRound.TryGetValue(e.Round, out int n) ? n : 0) + 1;
                    int turns = byRound.Values.Count(v => v >= per);
                    totalConditions = needed; conditionsMet = Math.Min(turns, needed); __result = turns >= needed;
                    GHMasteryProgress.Once("ConsumesInOneTurn", $"mastery: {turns} turn(s) with {per}+ element consumes (needs {needed}){(__result ? ": met" : "")}");
                }
                else
                {
                    int needed = Math.Max(1, unlockConditionTarget.Value);
                    CampaignState state = GHClassesRule.LiveState;
                    CharacterState c = state?.PartyCharacters?.FirstOrDefault(p => p?.ClassDef?.ID.ID == ClassId);
                    List<string> seen = c != null ? SeenScenarios(state, c.ID.ID.ToString(), out _) : new List<string>();
                    string id = ScenarioManager.CurrentScenarioState?.ID ?? "?";
                    int count = seen.Count + (NotedThisScenario() && !seen.Contains(id) ? 1 : 0);
                    totalConditions = needed; conditionsMet = Math.Min(count, needed); __result = count >= needed;
                }
            }
            catch (Exception e)
            {
                Report("mastery " + string.Join(",", tags), e);
                totalConditions = Math.Max(1, unlockConditionTarget.Value); conditionsMet = 0; __result = false;
            }
            return false;
        }

        // ================================================================== text

        private static readonly Dictionary<string, string> Strings = new Dictionary<string, string>
        {
            ["FHMODS_ELEM2_LINGER"] = "Lingering Essence: {0} consumed {1}. Should {2} infuse {1}?",
            ["FHMODS_ELEM2_INFUSE"] = "Infuse",
            ["FHMODS_ELEM2_NO"] = "No",
        };

        [HarmonyPatch(typeof(GLOOM.LocalizationManager), nameof(GLOOM.LocalizationManager.GetTranslation))]
        [HarmonyPostfix]
        private static void Translate(string term, ref string __result)
        {
            if (term != null && term.StartsWith("FHMODS_ELEM2_", StringComparison.Ordinal) && Strings.TryGetValue(term, out string text)) __result = text;
        }
    }
}

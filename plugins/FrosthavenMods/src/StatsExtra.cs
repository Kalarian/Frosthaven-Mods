using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScenarioRuleLibrary;

namespace FrosthavenMods
{
    /// <summary>
    /// Part of the Battle stats rule (its switch gates the recording): rows the game's own scenario stats miss, added to
    /// the exported battle record only (StatsExport). The game's stats (ScenarioState.Stats, the in-game Statistics rows)
    /// are never changed.
    ///   - Modifier draws on hits that did no damage. The game logs a draw (SEventAttackModifier) only inside the damage
    ///     path (GameState.HandleFinishedTogglingShield, reached only when the attack deals damage), so a null or a curse
    ///     that took the hit to 0 never reached the stats: luck read too high. Each draw (CAttackSummary.TargetSummary.
    ///     DrawAttackModifiers) is noted; at the end of the turn every noted draw the game did not log becomes a Modifiers
    ///     row (the game's own CPlayerStatsModifiers, filed as the game files a draw: under the player whose turn it is,
    ///     else summons, else monsters), marked AddedByMod = "NoDamageDraw".
    ///   - Damage and kills by a controlled figure (ControlActor: Mindthief Domination and the like; the figure's
    ///     MindControlAbility names the controller). The game credits a damage or a kill to the dealer's class or to the
    ///     class whose turn it is; a controlled monster acting in its own turn is neither, so the hit went to no hero.
    ///     Such a hit is added to the controlling hero's DamageDealt / Kills (the game's own row types, as for a hero's
    ///     hit), marked AddedByMod = "ControlledActor" and ControlledBy = the hero's class. The rows stay in _monsters
    ///     too, as the game files them (like the summons' RolledIntoSummoner rows). A controlled hero summon is left
    ///     out: the game already rolls its hits into its summoner's lists (PerformedBySummons).
    ///   - Hit points set by a pack rule whose printed text sets or reduces them without damage or a heal (Berserker2
    ///     Glass Hammer / From the Brink, the Wildfury's Life Bond perk): no game event exists, so each change becomes a
    ///     "Healed" row (the game's own health-changed record, OldHealth -> NewHealth), marked AddedByMod = "SetHitPoints".
    /// Valid data only, as the record's design requires: the rows live with the StatsState they belong to and are saved
    /// with it (an extra string entry in StatsState's serialized data, which the game's reader skips: a save stays
    /// loadable without the mod), copied with it (StatsState's copy constructor, used for the scenario's round copies),
    /// and a load restores the saved rows, a restart starts with none (a new StatsState).
    /// </summary>
    [HarmonyPatch]
    internal static class StatsExtra
    {
        private const string SaveKey = "FHModsStatsExtra";
        private static bool On => ModRules.IsOn(ModRules.BattleStats);

        private sealed class Extra { public readonly List<JObject> Rows = new List<JObject>(); }
        private static readonly ConditionalWeakTable<StatsState, Extra> Table = new ConditionalWeakTable<StatsState, Extra>();
        private static readonly object Lock = new object();

        private sealed class Pending { public SEventAttackModifier Event; public StatsState Stats; }
        private static readonly List<Pending> Draws = new List<Pending>();
        private static readonly HashSet<string> Logged = new HashSet<string>();

        private static StatsState Current => ScenarioManager.CurrentScenarioState?.Stats;

        private static void Add(StatsState stats, string to, string list, JObject row)
        {
            if (stats == null || row == null) return;
            lock (Lock) Table.GetValue(stats, _ => new Extra()).Rows.Add(new JObject { ["to"] = to, ["list"] = list, ["row"] = row });
        }

        /// <summary>The added rows of these stats: (actor key, list name, row).</summary>
        internal static List<(string to, string list, JObject row)> RowsOf(StatsState stats)
        {
            var outRows = new List<(string, string, JObject)>();
            if (stats == null) return outRows;
            lock (Lock)
            {
                if (!Table.TryGetValue(stats, out Extra e)) return outRows;
                foreach (JObject r in e.Rows)
                    if (r["row"] is JObject row) outRows.Add(((string)r["to"], (string)r["list"], (JObject)row.DeepClone()));
            }
            return outRows;
        }

        // ---- saved and copied with the stats

        [HarmonyPatch(typeof(StatsState), nameof(StatsState.GetObjectData))]
        [HarmonyPostfix]
        private static void Save(StatsState __instance, SerializationInfo info)
        {
            try
            {
                string text = null;
                lock (Lock)
                    if (Table.TryGetValue(__instance, out Extra e) && e.Rows.Count > 0) text = new JArray(e.Rows).ToString(Formatting.None);
                if (text != null) info.AddValue(SaveKey, text);
            }
            catch (Exception e) { Warn("save", e); }
        }

        [HarmonyPatch(typeof(StatsState), MethodType.Constructor, new[] { typeof(SerializationInfo), typeof(StreamingContext) })]
        [HarmonyPostfix]
        private static void Load(StatsState __instance, SerializationInfo info)
        {
            try
            {
                foreach (SerializationEntry entry in info)
                {
                    if (entry.Name != SaveKey || !(entry.Value is string text)) continue;
                    var e = new Extra();
                    foreach (JToken t in JArray.Parse(text)) if (t is JObject o) e.Rows.Add(o);
                    lock (Lock) { Table.Remove(__instance); Table.Add(__instance, e); }
                }
            }
            catch (Exception e) { Warn("load", e); }
        }

        [HarmonyPatch(typeof(StatsState), MethodType.Constructor, new[] { typeof(StatsState) })]
        [HarmonyPostfix]
        private static void Copy(StatsState __instance, StatsState original)
        {
            try
            {
                if (original == null) return;
                lock (Lock)
                {
                    if (!Table.TryGetValue(original, out Extra from) || from.Rows.Count == 0) return;
                    var e = new Extra();
                    foreach (JObject r in from.Rows) e.Rows.Add((JObject)r.DeepClone());
                    Table.Remove(__instance);
                    Table.Add(__instance, e);
                }
            }
            catch (Exception e) { Warn("copy", e); }
        }

        // ---- modifier draws the game did not log

        [HarmonyPatch(typeof(CAttackSummary.TargetSummary), nameof(CAttackSummary.TargetSummary.DrawAttackModifiers))]
        [HarmonyPostfix]
        private static void Drawn(CAttackSummary.TargetSummary __instance)
        {
            try
            {
                if (!On || __instance?.AttackModifierEvent == null || Current == null) return;
                lock (Lock) Draws.Add(new Pending { Event = __instance.AttackModifierEvent, Stats = Current });
            }
            catch (Exception e) { Warn("draw", e); }
        }

        /// <summary>A draw's identity (a target summary refreshed after a toggle carries a serialized copy of its event,
        /// and that copy is the one the game logs): round, order, drawer, target, attack index, cards used.</summary>
        private static string KeyOf(SEventAttackModifier m) =>
            $"{m.Round}|{m.EventOrder}|{m.MainActorClass}|{m.TargetActorID}|{m.AttackIndex}|" +
            string.Join(",", (m.UsedAttackModifierInfo ?? new List<SEventAttackModifier.ModifierInfo>()).Select(x => x.ModifierWithNoLocalization));

        [HarmonyPatch(typeof(SEventLogMessageHandler), nameof(SEventLogMessageHandler.AddEventLogMessage))]
        [HarmonyPostfix]
        private static void EventLogged(SEvent sEvent)
        {
            if (!On || sEvent == null) return;
            try
            {
                switch (sEvent)
                {
                    case SEventAttackModifier m:
                        lock (Lock) { Logged.Add(KeyOf(m)); }
                        NoteValues(m);
                        break;
                    case SEventActorDamaged d when IsMonster(d.MainActorType):
                        CreditControlled(d, "DamageDealt", (party, id, main) =>
                            CPlayerStatsDamage.CreateDamageStat(d, party, id, string.Empty, main, CActor.EType.Player.ToString(), d.MainActorClassID, d.SecondaryActorClassID));
                        break;
                    case SEventActor a when a.ActorSubType == ESESubTypeActor.ActorOnDeath && IsMonster(a.MainActorType):
                        CreditControlled(a, "Kills", (party, id, main) =>
                            CPlayerStatsKill.CreateKillStat(a, party, id, string.Empty, main, CActor.EType.Player.ToString()));
                        break;
                }
            }
            catch (Exception e) { Warn("event", e); }
        }

        /// <summary>Every noted draw the game did not log becomes a row (end of each turn, and before a record is built).</summary>
        [HarmonyPatch(typeof(PhaseManager), nameof(PhaseManager.SetNextPhase))]
        [HarmonyPostfix]
        private static void PhaseSet(CPhase.PhaseType type)
        {
            if (type == CPhase.PhaseType.EndTurn || type == CPhase.PhaseType.EndRound) Flush();
        }

        internal static void Flush()
        {
            List<Pending> missed;
            lock (Lock)
            {
                if (Draws.Count == 0) { Logged.Clear(); return; }
                missed = Draws.Where(p => !Logged.Contains(KeyOf(p.Event))).ToList();
                Draws.Clear();
                Logged.Clear();
            }
            foreach (Pending p in missed)
            {
                try
                {
                    SEventAttackModifier m = p.Event;
                    if (!ReferenceEquals(p.Stats, Current)) continue;   // a load or a restart since: not this play
                    string to = FileDraw(m, p.Stats);
                    if (to == null) continue;
                    var stat = CPlayerStatsModifiers.CreateAttackModifierStat(m, Party(), ScenarioId(), string.Empty,
                        TypeString(m.MainActorType, m.MainActorIsEnemySummon), TypeString(m.SecondaryActorType, m.SecondaryActorIsSummon));
                    JObject row = StatsExport.Flatten(stat, 0);
                    row["AddedByMod"] = "NoDamageDraw";
                    row["Value"] = Values(m);
                    Add(p.Stats, to, "Modifiers", row);
                    Plugin.Log.LogInfo($"Battle stats: {m.MainActorClass}'s draw on a hit that did no damage added (round {m.Round}: " +
                                       string.Join(", ", (m.UsedAttackModifierInfo ?? new List<SEventAttackModifier.ModifierInfo>()).Select(x => x.ModifierWithNoLocalization)) + ")");
                }
                catch (Exception e) { Warn("draw row", e); }
            }
        }

        // ---- each draw's card values (the game's rows keep only the cards' log text)

        internal const string ValuesList = "_ModifierValues";

        /// <summary>The value each used card counted for (ModifierInfo.ModifierValue: the card's MathModifier as used,
        /// "+1", "-2", "*2", "*0", after any rewrite), in the order of the row's Modifier list.</summary>
        private static JArray Values(SEventAttackModifier m) =>
            new JArray((m.UsedAttackModifierInfo ?? new List<SEventAttackModifier.ModifierInfo>()).Select(x => (object)(x.ModifierValue ?? "")).ToArray());

        /// <summary>A logged draw's card values, kept with the stats (an entry with no actor, which the record builder
        /// doesn't add as a row): the game writes a 2e element card ("+0 Fire or Air") as icons only, so the record's
        /// Modifiers row can't say what it was worth. StatsExport copies the values onto the game's matching row (same
        /// round, event order and cards) as a Value field.</summary>
        private static void NoteValues(SEventAttackModifier m)
        {
            StatsState stats = Current;
            if (stats == null || m.UsedAttackModifierInfo == null || m.UsedAttackModifierInfo.Count == 0) return;
            Add(stats, string.Empty, ValuesList, new JObject
            {
                ["Round"] = m.Round,
                ["EventOrder"] = m.EventOrder,
                ["Modifier"] = new JArray(m.UsedAttackModifierInfo.Select(x => (object)(x.ModifierWithNoLocalization ?? "")).ToArray()),
                ["Value"] = Values(m),
            });
        }

        /// <summary>Where the game files a draw (StatsDataStorage.ScrapeEventLog): the player whose turn it is, else the
        /// summons when a hero summon drew, else the monsters. Null: the game would drop it (a player not in the stats).</summary>
        private static string FileDraw(SEventAttackModifier m, StatsState stats)
        {
            PlayerState ps = ScenarioManager.CurrentScenarioState?.Players?.SingleOrDefault(x => x.ActorGuid == m.CurrentPhaseActorGuid);
            if (ps != null)
                return ps.ClassID != null && stats.m_PlayerStats != null && stats.m_PlayerStats.ContainsKey(ps.ClassID) ? ps.ClassID : null;
            if (CActor.EType.HeroSummon.ToString().Contains(TypeString(m.MainActorType, m.MainActorIsEnemySummon))) return "_summons";
            return "_monsters";
        }

        // ---- controlled figures' damage and kills

        private static bool IsMonster(CActor.EType t) => t == CActor.EType.Enemy || t == CActor.EType.Enemy2 || t == CActor.EType.Ally;

        private static void CreditControlled(SEventActor ev, string list, Func<string, string, string, object> make)
        {
            StatsState stats = Current;
            if (stats?.m_PlayerStats == null || string.IsNullOrEmpty(ev.SecondaryActorGUID)) return;
            // the game already credits a hero: the dealer's own class, or the class whose turn it is (GetPlayer)
            if (ev.SecondaryActorClassID != null && stats.m_PlayerStats.ContainsKey(ev.SecondaryActorClassID)) return;
            if (ev.CurrentPhaseActorName != null && stats.m_PlayerStats.ContainsKey(ev.CurrentPhaseActorName)) return;
            // a hero summon's hit: the game rolls it into its summoner's lists (PerformedBySummons, through
            // SecondaryActorSummonerID), even when a hero commands it (Doomstalker2 Feral Aid on its own boar)
            if (ev.SecondaryActorType == CActor.EType.HeroSummon) return;
            if (!string.IsNullOrEmpty(ev.SecondaryActorSummonerID) && stats.m_PlayerStats.ContainsKey(ev.SecondaryActorSummonerID)) return;
            CActor dealer = ScenarioManager.FindActor(ev.SecondaryActorGUID);
            if (dealer == null || dealer is CPlayerActor || dealer is CHeroSummonActor) return;
            CActor controller = dealer.MindControlAbility?.TargetingActor;
            if (controller is CHeroSummonActor hs) controller = hs.Summoner;
            if (!(controller is CPlayerActor hero) || hero.Class?.ID == null || !stats.m_PlayerStats.ContainsKey(hero.Class.ID)) return;
            string main = TypeString(ev.MainActorType, ev.MainActorEnemySummon);
            JObject row = StatsExport.Flatten(make(Party(), ScenarioId(), main), 0);
            row["AddedByMod"] = "ControlledActor";
            row["ControlledBy"] = hero.Class.ID;
            Add(stats, hero.Class.ID, list, row);
            Plugin.Log.LogInfo($"Battle stats: {ev.SecondaryActorClassID} (controlled by {hero.Class.ID}) {(list == "Kills" ? "killed" : "damaged")} {ev.MainActorClassID}: credited to {hero.Class.ID}");
        }

        // ---- hit points set by a card rule (not damage, not a heal)

        /// <summary>A pack rule set a figure's hit points directly, as its printed text says (Berserker2 Glass Hammer /
        /// From the Brink "set your hit point value to ...", the Wildfury's Life Bond "reduce your current hit point value
        /// by X"): no damage or heal event exists, so the game's stats never see it. Call right after the change. The row
        /// is the game's own health-changed record (CPlayerStatsActorHealthChanged, which the game files in the "Healed"
        /// list for every heal), with OldHealth and NewHealth, marked AddedByMod = "SetHitPoints" and Rule = the rule.
        /// Heroes file under their class, hero summons under _summons; anything else is left out.</summary>
        internal static void HealthSet(CActor actor, int before, CAbility ability, string rule)
        {
            if (!On || actor == null || actor.Health == before) return;
            try
            {
                StatsState stats = Current;
                if (stats?.m_PlayerStats == null) return;
                string to = null;
                if (actor is CPlayerActor p && p.Class?.ID != null && stats.m_PlayerStats.ContainsKey(p.Class.ID)) to = p.Class.ID;
                else if (actor is CHeroSummonActor && stats.m_HeroSummonStats != null) to = "_summons";
                if (to == null) return;
                var ev = new SEventActorHealthChanged(before, new SEventActor.SEventActorBaseData(ESESubTypeActor.None, actor, actor, ability));
                string type = actor is CHeroSummonActor ? CActor.EType.HeroSummon.ToString() : CActor.EType.Player.ToString();
                var stat = CPlayerStatsActorHealthChanged.CreateHealthChangedStat(ev, Party(), ScenarioId(), string.Empty, type, type,
                    to == "_summons" ? null : to);
                JObject row = StatsExport.Flatten(stat, 0);
                row["NewHealth"] = actor.Health;
                row["AddedByMod"] = "SetHitPoints";
                row["Rule"] = rule;
                Add(stats, to, "Healed", row);
                Plugin.Log.LogInfo($"Battle stats: {to}'s hit points set {before} -> {actor.Health} by {rule} added (round {ev.Round})");
            }
            catch (Exception e) { Warn("hit points set", e); }
        }

        // ---- helpers

        private static string TypeString(CActor.EType? t, bool enemySummon) =>
            (t == CActor.EType.Enemy || t == CActor.EType.Enemy2) && enemySummon ? "EnemySummon" : t.ToString();

        private static string Party()
        {
            try { return SaveData.Instance.Global.CurrentAdventureData.PartyName; } catch { return string.Empty; }
        }

        private static string ScenarioId()
        {
            try { return SaveData.Instance.Global.CurrentAdventureData.AdventureMapState.CurrentMapScenarioState.CurrentState.ID; }
            catch { return string.Empty; }
        }

        private static void Warn(string what, Exception e)
        {
            if (GHClasses.Reported.Add("stats extra " + what)) Plugin.Log.LogWarning($"Battle stats ({what}): {e}");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace FrosthavenMods
{
    /// <summary>
    /// Our house rules live in the game's own campaign rules number (PartyAdventureData.Rules, an ERulesFlag) as extra
    /// bits. The game saves that number in the save header and sends it to every co-op player (join token +
    /// ChangeHouseRuleSettings action), so our rules ride along for free. The vanilla game ignores bits it does not know,
    /// so a save stays loadable without the mod.
    ///
    /// Bit layout (2026-11-05): the game's own rules grow upward from bit 0 (bits 0-10 since Steam build 26406455), so
    /// ours sit at the top of the 32-bit number: bit 31 is the layout marker (set in every rules number the mods have
    /// touched) and the 17 switches use bits 14-30, which leaves bits 11-13 free for the game's next rules. Until then
    /// our switches used bits 12-30 (OldBits); RulesLayout.cs migrates a number without the marker on load.
    /// </summary>
    internal static class ModRules
    {
        public sealed class Rule
        {
            public ERulesFlag Flag;
            public string Name;
            public string Description;

            /// <summary>Changes what happens inside scenarios (or at their end). A rule change reaches each co-op player
            /// outside the scenario's lockstep, so these are locked during online scenarios (a change landing at
            /// different moments on different PCs would desync them). Display-only and outpost-only rules aren't.</summary>
            public bool AffectsScenarios;

            /// <summary>Why the switch can't be moved to <c>wantOn</c> right now (it is shown greyed, with the reason), or
            /// null. Content packs use it: the pack must be installed to turn on, and nothing in the campaign may still
            /// use it to turn off.</summary>
            public Func<bool, string> Blocked;

            /// <summary>A named save the host's game makes just before this rule goes on (a point to go back to when the
            /// rule commits the campaign to something, as a content pack does).</summary>
            public string BackupBeforeOn;

            /// <summary>The bit means OFF: a rule that is on by default (in every campaign, old ones included) stores
            /// "switched off" instead, so a campaign that never touched it has it on.</summary>
            public bool Inverted;

            /// <summary>The row's icon on the rules screen: a sprite name from the game's own generic icon list
            /// (UIInfoTools.GetGenericIcon, the list its own House Rules rows take their icons from).</summary>
            public string Icon;

            /// <summary>The switch's default position (what the screen's "Restore defaults" puts it back to).</summary>
            public bool DefaultOn => Inverted;

            public bool OnIn(ERulesFlag rules) => Inverted ? (rules & Flag) == 0 : (rules & Flag) == Flag;

            /// <summary>The rules number with this rule switched to <paramref name="on"/>.</summary>
            public ERulesFlag Switch(ERulesFlag rules, bool on) => on != Inverted ? rules | Flag : rules & ~Flag;
        }

        /// <summary>The note added to a locked rule's description while it is locked.</summary>
        public static readonly string LockedNote = "\n\n" + Red("(Locked during online scenarios: change it in the outpost.)");

        /// <summary>Text in the warning red the rules screen uses for "can't change this now" notes (TextMeshPro rich text).</summary>
        public static string Red(string text) => "<color=#FF6B6B>" + text + "</color>";

        // The layout marker: set in every rules number the mods have written since the 2026-11-05 layout (RulesLayout.cs).
        public const ERulesFlag Layout = (ERulesFlag)(1 << 31);
        public const ERulesFlag GloomhavenClasses = (ERulesFlag)(1 << 30);
        // the Gloomhaven 2nd edition classes pack (2026-11-01); one edition per campaign, so it refuses while the 1st is on
        public const ERulesFlag GloomhavenClasses2e = (ERulesFlag)(1 << 29);
        // under the pack rule: every pack class open at once instead of one envelope per retirement (2026-10-27)
        public const ERulesFlag AllGloomhavenClassesOpen = (ERulesFlag)(1 << 28);
        public const ERulesFlag Trading = (ERulesFlag)(1 << 27);
        public const ERulesFlag ShareDuplicateLoot = (ERulesFlag)(1 << 26);
        public const ERulesFlag RevealEvents = (ERulesFlag)(1 << 25);
        public const ERulesFlag QuestRewards = (ERulesFlag)(1 << 24);
        public const ERulesFlag DwarfTweaks = (ERulesFlag)(1 << 23);
        public const ERulesFlag KeepMasteries = (ERulesFlag)(1 << 22);
        public const ERulesFlag StoryEvents = (ERulesFlag)(1 << 21);
        public const ERulesFlag BugFixes = (ERulesFlag)(1 << 20);
        // "Stacking attack bonuses" (2026-11-02), on by default: the bit means it was switched OFF (Rule.Inverted)
        public const ERulesFlag StackingAttackBonusesOff = (ERulesFlag)(1 << 19);
        public const ERulesFlag MilestoneSaves = (ERulesFlag)(1 << 18);
        public const ERulesFlag BattleStats = (ERulesFlag)(1 << 17);
        public const ERulesFlag RewardWindow = (ERulesFlag)(1 << 16);
        public const ERulesFlag DeckOdds = (ERulesFlag)(1 << 15);
        public const ERulesFlag ScenarioMap = (ERulesFlag)(1 << 14);

        /// <summary>Each switch's bit before the 2026-11-05 layout (old bit -> new flag). Old bits 25 ("Item trading",
        /// merged into Trading) and 27 ("Always allocate scenario loot", removed 2026-10-20) meant nothing any more and are
        /// dropped by the migration. Bit 24 was first released as "Shared gold", then "Give resources": Trading.</summary>
        public static readonly KeyValuePair<int, ERulesFlag>[] OldBits =
        {
            new KeyValuePair<int, ERulesFlag>(12, StackingAttackBonusesOff),
            new KeyValuePair<int, ERulesFlag>(13, GloomhavenClasses2e),
            new KeyValuePair<int, ERulesFlag>(14, AllGloomhavenClassesOpen),
            new KeyValuePair<int, ERulesFlag>(15, GloomhavenClasses),
            new KeyValuePair<int, ERulesFlag>(16, KeepMasteries),
            new KeyValuePair<int, ERulesFlag>(17, QuestRewards),
            new KeyValuePair<int, ERulesFlag>(18, StoryEvents),
            new KeyValuePair<int, ERulesFlag>(19, ScenarioMap),
            new KeyValuePair<int, ERulesFlag>(20, DeckOdds),
            new KeyValuePair<int, ERulesFlag>(21, RewardWindow),
            new KeyValuePair<int, ERulesFlag>(22, BattleStats),
            new KeyValuePair<int, ERulesFlag>(23, MilestoneSaves),
            new KeyValuePair<int, ERulesFlag>(24, Trading),
            new KeyValuePair<int, ERulesFlag>(26, ShareDuplicateLoot),
            new KeyValuePair<int, ERulesFlag>(28, RevealEvents),
            new KeyValuePair<int, ERulesFlag>(29, DwarfTweaks),
            new KeyValuePair<int, ERulesFlag>(30, BugFixes),
        };

        /// <summary>The old layout's range (bits 12-30): everything in it is a mod bit of that layout.</summary>
        private const int OldRange = 0x7FFFF000;

        /// <summary>A rules number in the current layout: unchanged when it carries the marker; otherwise the game's own
        /// bits (0-11) are kept, each old switch bit moves to its new place, and the marker is added. A number the mods
        /// never touched (a vanilla campaign: bits 0-10 only) just gains the marker.</summary>
        public static ERulesFlag Migrate(ERulesFlag rules)
        {
            int v = (int)rules;
            if ((v & (int)Layout) != 0) return rules;
            int next = (v & ~OldRange) | (int)Layout;
            foreach (KeyValuePair<int, ERulesFlag> b in OldBits)
                if ((v & (1 << b.Key)) != 0) next |= (int)b.Value;
            return (ERulesFlag)next;
        }

        // The game's own rule bit. Until Steam build 26406455 (2026-11-04) the game never showed it and this mod offered it
        // (as its own switch); the game now lists it in its own House Rules. ReducedRandomness.cs repairs campaigns from
        // before that update and fixes the allied/neutral monster decks under it ("Game bug fixes"). (Its
        // CanRespecCharacters bit was offered as "Respec without the Library" for a day and dropped, 2026-10-25; the game
        // now offers it as Unlearn All Ability Cards.)
        public const ERulesFlag ReducedRandomness = ERulesFlag.ReducedRandomness;

        public static readonly List<Rule> All = new List<Rule>
        {
            new Rule
            {
                Flag = GloomhavenClasses,
                Icon = "FH_Filter_Head_OFF",
                Name = "Gloomhaven classes (1st edition) [WIP]",
                Description = "Adds Gloomhaven's 21 classes to this campaign: the 17 from Gloomhaven and the four from " +
                              "Jaws of the Lion, each with its own cards, 3D model, animations and sounds. [WIP]: the classes " +
                              "play in full, but some of their visual effects are still stand-ins. The four Jaws of the Lion " +
                              "classes open the moment this is turned on (in a solo scenario, at the next outpost). The " +
                              "others wait in envelopes: each retirement in the campaign opens one, and the party picks one " +
                              "of two classes to unlock, on the game's own class-choice screen. " +
                              "\"Gloomhaven classes: all open at once\" opens them all instead. These are " +
                              "the classes of Gloomhaven's first edition; its second edition's classes are a separate pack " +
                              "with a switch of its own, which a campaign uses instead of this one, not alongside it.\n\n" +
                              "This is a content pack, not a rule: everyone in the game needs the same version of the mods " +
                              "(the companion installs the pack with them). A player without it is refused when they try to join; " +
                              "a player without the mod at all only sees their join window reset, so tell them. Once a " +
                              "character of one of these classes has been created, the campaign needs the pack for good: " +
                              "this switch locks on, and the campaign must never be opened in a game without the pack (the " +
                              "game would move the save to its corrupted folder). The host's game makes a backup save the " +
                              "moment this is turned on.\n\n" +
                              "The way out: \"Copy without content packs\" (in the Save Game window here, or on any campaign " +
                              "in Load game) saves a copy of the campaign as a new campaign without the pack's characters and " +
                              "unlocks, which any game loads. It needs the mods, not the pack.",
                Blocked = on => GHClassesRule.WhyBlocked(1, on),
                BackupBeforeOn = "Mod backup - before Gloomhaven classes",
            },
            new Rule
            {
                Flag = GloomhavenClasses2e,
                Icon = "FH_Filter_Body_OFF",
                Name = "Gloomhaven classes (2nd edition) [WIP]",
                Description = "Adds the classes of Gloomhaven's second edition to this campaign: the Bruiser, Cragheart, " +
                              "Mindthief, Silent Knife, Spellweaver and Tinkerer open the moment this is turned on, and the " +
                              "others arrive in envelopes, one per retirement, like the first edition's (\"Gloomhaven classes: " +
                              "all open at once\" opens them all). They use the first edition's 3D models, animations and " +
                              "sounds, so the first edition pack must be installed too (17 summons use stand-in models). [WIP]: " +
                              "every card is checked against the printed card, but the pack hasn't been played in co-op " +
                              "yet.\n\n" +
                              "A campaign uses one edition: this can't go on while \"Gloomhaven classes (1st edition)\" is " +
                              "on, and the other way round. Everything said there about content packs applies here too: " +
                              "everyone needs the same pack, a campaign that has had a character of one of these classes " +
                              "needs it for good, and \"Copy without content packs\" is the way out.",
                Blocked = on => GHClassesRule.WhyBlocked(2, on),
                BackupBeforeOn = "Mod backup - before Gloomhaven classes 2e",
            },
            new Rule
            {
                Flag = AllGloomhavenClassesOpen,
                Icon = "FH_Icon_CampaignRule_UnlockPreviouslyUnlockedCharacters",
                Name = "Gloomhaven classes: all open at once (mod)",
                Description = "With the Gloomhaven classes pack on: every installed Gloomhaven class is open for new " +
                              "characters at once, instead of arriving one envelope per retirement. For testing the " +
                              "classes, or a party that wants the whole roster from the start.\n\n" +
                              "Turning it off again: every class that has been used stays open, which means one someone has " +
                              "a character of (playing or retired), one a retirement already unlocked, or one with enhanced " +
                              "cards. Every other class this switch opened goes back into the envelopes, and later " +
                              "retirements deal them out again.\n\n" +
                              "Example: the four Jaws of the Lion classes are open and a retirement unlocked the Berserker. " +
                              "You turn this on, and someone makes a Cragheart. Turning it off leaves those six open and " +
                              "puts the other 15 back into the envelopes.",
                Blocked = GHClassesRule.WhyAllOpenBlocked,
            },
            new Rule
            {
                Flag = Trading,
                Icon = "FH_ICO_Merc_Selected",
                Name = "Tradeable resources and equipment (mod)",
                Description = "In the outpost, Ctrl+click a character's portrait in the party column (or use the GIVE " +
                              "button under their name) to give their gold, lumber, metal, hide or items to another " +
                              "party member. Gold and materials can also go to a character being created.\n\n" +
                              "Herbs are already shared in this game. Nobody can own two copies of an item.\n" +
                              "Board game rule bent: gold, resources and items normally can't be transferred between characters.",
            },
            new Rule
            {
                Flag = ShareDuplicateLoot,
                AffectsScenarios = true,
                Icon = "FH_Filter_Any_OFF",
                Name = "Trade duplicate loot (mod)",
                Description = "Covers what the game's own Trade Quest Loot leaves out. When a character loots a copy of an " +
                              "item they already own, the game sells it automatically. Trade Quest Loot sends a looted item " +
                              "to the item reward window only when at least two party members could own it, so a duplicate " +
                              "that just one other character can take (the usual case with two heroes) is still sold. With " +
                              "this on, that duplicate goes to the item reward window too, and the party picks who gets it. " +
                              "It works with Trade Quest Loot on or off.\n\n" +
                              "Still sold: when nobody else in the party can own it, or when the reward window couldn't hand " +
                              "it out (it gives each character at most one item, counting the items Trade Quest Loot and " +
                              "other rewards send there at the same time).\n" +
                              "Board game rule restored: the looter gives it to another character or sells it. To sell, " +
                              "the new owner sells it in Downtime for the same gold.",
            },
            new Rule
            {
                Flag = RevealEvents,
                Icon = "FH_ICO_FX_Range",
                Name = "Reveal event outcomes (mod)",
                Description = "On town, road and boat events, each option shows what it will do for your party (gold, " +
                              "damage, morale, choices you'll make, an outpost attack) before you pick it. Hover over an " +
                              "option for its outcome text. Random outcomes show the roll you would actually get.\n\n" +
                              "Board game rule bent: you normally read only the outcome of the option you chose.",
            },
            new Rule
            {
                Flag = QuestRewards,
                Icon = "UI_ICONS_NewBuilding",
                Name = "Show personal quest rewards (mod)",
                Description = "When a new character picks a personal quest (or a retirement draws an extra one), each " +
                              "quest card shows the building it unlocks when that character retires, what it unlocks " +
                              "instead if that building is unlocked first, and whether another party member's quest " +
                              "would unlock the same building.\n\n" +
                              "Board game rule restored: the quest card lists the building envelopes it unlocks. " +
                              "Display only: it changes nothing in play.",
            },
            new Rule
            {
                Flag = DwarfTweaks,
                Icon = "FH_ICO_Craft__Selected",
                AffectsScenarios = true,
                Name = "Dwarf's balance changes (mod)",
                Description = "Tweaks from Dwarf74's Unofficial Frosthaven Campaign Tweaks (he maintains the official FAQ " +
                              "and was a main campaign playtester):\n" +
                              "- Personal quests: once one per party member is complete (2 to 4), the ones that unlock the Tavern (74) and the " +
                              "Stables (88) are dealt first, and new deals prefer quests that still unlock something new.\n" +
                              "- Early Barracks: in Winter of year 1 (from week 2, every 2 weeks), with morale 10+ and " +
                              "the Barracks at level 1, the outpost event is WO-20, the Barracks upgrade event.\n" +
                              "- PQ 07 (Aesther Outpost): its two 6-week waits are 5 weeks. PQ 15: the goal is 60 gold.\n" +
                              "- Scenario 14: also kill all Abael Herders to win; Piranha Pigs spawn only on odd rounds " +
                              "and Lightning Eels only on even rounds, alternating spawn points.\n" +
                              "- Boneshaper's first mastery (kill 15 of your summons) counts over any number of scenarios.",
            },
            new Rule
            {
                Flag = KeepMasteries,
                Icon = "FH_ICO_Level",
                AffectsScenarios = true,
                Name = "Masteries carry over (mod)",
                Description = "Once a character earns a mastery, every later character of that class starts with it " +
                              "already completed and gets its perk mark when created. Only masteries earned while this " +
                              "rule is on count.\n\n" +
                              "Board game rule bent: masteries belong to the character who earned them.",
            },
            new Rule
            {
                Flag = StoryEvents,
                Icon = "FH_UI_Icon_TownProsperityLevel",
                Name = "More story events (mod)",
                Description = "When the week's town event is drawn, if none of its options could unlock anything new (a " +
                              "scenario, a section, another event, a building, an item, a quest...), it goes to the " +
                              "bottom of the deck and the next card is drawn instead. Only once a week: the second card " +
                              "is kept, whatever it is. Outpost attacks are never put back.\n\n" +
                              "Roughly half of summer weeks and a quarter of winter weeks bring something new, instead " +
                              "of about a third and a seventh.\n" +
                              "Board game rule bent: the top card of the event deck is always the one you read.",
            },
            new Rule
            {
                Flag = BugFixes,
                Icon = "FH_UI_ICO_Buildings_Status_Repair",
                AffectsScenarios = true,
                Name = "Game bug fixes (mod)",
                Description = "Fixes for bugs in the game's own code:\n" +
                              "- Fair attack modifier shuffles. The game's shuffle is off by one (a card can never stay " +
                              "where it was) and new decks always put a +0 at the bottom, which makes nulls and x2s " +
                              "slightly more frequent (about 6.25% of draws each instead of 6%). With this on, player " +
                              "and monster decks are shuffled fairly.\n" +
                              "- Co-op desync fixes: a failed outpost command no longer freezes that player's outpost; " +
                              "the Strategy favor draws the same cards for everyone; a Restful Slippers short rest no " +
                              "longer puts the players' dice out of step.\n" +
                              "- The game's own House Rules: only the host can change them (the game let a co-op player " +
                              "switch Reduced Randomness, Unlearn All Ability Cards and Trade Quest Loot in the outpost), " +
                              "Optional Healing and the monster movement ties rule can't change during an online scenario (they would take effect at different " +
                              "moments on different PCs), and \"Restore defaults\" leaves the rules that can't change now as " +
                              "they are. Under Reduced Randomness, scenario allies and neutral monsters draw from the reduced " +
                              "deck too (the game gives it only to the enemies).\n" +
                              "- Gameplay fixes: rebuilding costs no extra morale; morale can't go below 0; the Jeweler " +
                              "discount is charged as shown; PQ 14 needs five different areas; the last week of a season " +
                              "counts as week 10 (not 0); SO-10's delivery arrives in later years too; rolling modifiers " +
                              "aren't duplicated by a mid-attack reshuffle; the loot deck gets its fair share of " +
                              "\"+2 at 2-3 players\" material cards, and Restful Slippers offers fairly picked cards; \"set hit points to 1\" " +
                              "saves (Boneshaper perk 6, the Cracked Idol) leave the figure at 1 hit point (the game could " +
                              "take the damage off twice, so the figure died anyway).\n" +
                              "- Outpost attacks: events that give a target order (WO-33, WO-34, WO-35, WO-71) follow it, " +
                              "SO-23 spares odd-numbered buildings, and WO-33's threat cards go back into the town guard " +
                              "deck instead of being lost for the campaign.\n" +
                              "- Save list: the Load window's preview shows each hero's current level and gold (the game " +
                              "showed what they had when they last went on a scenario).",
            },
            // ("Reduced randomness (mod)" was listed here until Steam build 26406455, 2026-11-04: Frosthaven now offers the
            // same rule, on the same ERulesFlag bit, in its own House Rules list. ReducedRandomness.cs repairs campaigns that
            // had ours on and fixes the allied/neutral monster decks under it.)
            new Rule
            {
                Flag = StackingAttackBonusesOff,
                Icon = "FH_ICO_MeleeAttack",
                Inverted = true,
                AffectsScenarios = true,
                Name = "Stacking attack bonuses (mod)",
                Description = "The official rule of the physical game (rulebook p.25): every bonus that applies to an " +
                              "attack adds up. The digital game already adds almost every bonus; it keeps only the largest " +
                              "of the bonuses written for \"your default attack\" (of Frosthaven's cards only the " +
                              "Versatile Dagger's). With this on (the default), those add up too. Card bonuses (Frosthaven's " +
                              "and the Gloomhaven packs') are not affected: they already add.\n\n" +
                              "Board game rule kept: every attack bonus adds.",
            },
            new Rule
            {
                Flag = MilestoneSaves,
                Icon = "FH_UI_QuestBriefing_TreasureChest",
                Name = "Milestone saves (mod)",
                Description = "The host's game makes a named save at the start of each scenario and when the outpost opens " +
                              "after one (\"Mod backup - week 23 - scenario 14 start\", \"Mod backup - week 23 - after scenario 14\"). They are " +
                              "in the usual Load list. The newest " + FrosthavenMods.MilestoneSaves.Keep + " are kept; your own " +
                              "named saves and the game's autosaves are never touched.\n\n" +
                              "The game keeps only its last 15 autosaves (about the last hour or two of play). To go back " +
                              "in co-op, the host loads a backup on their own, then hosts again. Not available in Iron Man.",
            },
            new Rule
            {
                Flag = BattleStats,
                Icon = "FH_ICO_Retaliate",
                Name = "Battle stats (mod)",
                Description = "After each scenario, the Statistics tab gets about 40 more rows (offense, defense, support, " +
                              "luck, cards and elements, exploration), with summons counted for their owner, and a " +
                              "Campaign button with each character's totals over every scenario played with this on.\n" +
                              "Each finished scenario's full battle record is also saved for the companion app's Stats " +
                              "tab (wins, losses and resigns; never restarts or unfinished runs).\n\n" +
                              "Display only: it changes nothing in play.",
            },
            new Rule
            {
                Flag = RewardWindow,
                Icon = "FH_UI_QuestBriefing_RandomItem",
                Name = "Easier item reward window (mod)",
                Description = "The window that hands out item rewards (events, quests, Trade Quest Loot, duplicate loot) opens with " +
                              "nothing assigned, so you choose who gets each item, and left-clicking another character " +
                              "moves an assigned item to them in one click (instead of right-click, then left-click).\n\n" +
                              "Every item still has to be assigned before Done.",
            },
            new Rule
            {
                Flag = DeckOdds,
                Icon = "FH_UI_Icon_Target",
                Name = "Modifier deck odds (mod)",
                Description = "In scenarios, right-click a character: under Attack Modifiers (which already shows how many " +
                              "of each card are left), it also shows the odds of their next draw: null, -1/-2, +0, +1 or " +
                              "more, x2 and a rolling bonus, plus each card's own chance on its icon. Right-click a monster for the monster deck. It notes when a " +
                              "deck will reshuffle at the end of the round. Curses count as nulls and blesses as x2s (as -2 and +2 under Reduced randomness).\n\n" +
                              "Display only: it changes nothing in play, and it only does the math on the counts the " +
                              "game already shows.",
            },
            new Rule
            {
                Flag = ScenarioMap,
                Icon = "FH_ICO_FX_Move",
                Name = "Scenario map file (mod)",
                Description = "Each time the game autosaves, writes this campaign's scenario progress (completed, available " +
                              "and locked-out scenarios, read sections, the calendar, puzzles, personal quests) to a file " +
                              "in the game folder, under FrosthavenMods\\scenarios. The mod's scenario map page " +
                              "(tools/scenario_map.py) uses it to colour the unlock map and to show what each choice " +
                              "still leaves open.\n\n" +
                              "Display only: it changes nothing in play. The map shows every scenario's name (spoilers).",
            },
        };

        public static ERulesFlag Mask => All.Aggregate((ERulesFlag)0, (m, r) => m | r.Flag);

        /// <summary>The current campaign's rules (None outside a campaign).</summary>
        public static ERulesFlag Current => (SaveData.Instance?.Global?.CurrentAdventureData?.Rules).GetValueOrDefault();

        public static bool IsOn(ERulesFlag flag) => (Current & flag) == flag;

        /// <summary>Stacking attack bonuses (on unless switched off: its bit means off).</summary>
        public static bool StackingAttackBonuses => (Current & StackingAttackBonusesOff) == 0;

        /// <summary>The Give window (Ctrl+click, the GIVE button, the hint line) is there while the trading rule is on.</summary>
        public static bool GiveOn => IsOn(Trading);

        public static string Describe(ERulesFlag rules)
        {
            var on = All.Where(r => r.OnIn(rules)).Select(r => r.Name).ToArray();
            return on.Length == 0 ? "none on" : string.Join(", ", on);
        }

        public static string Describe() => All.Count + " defined";

        /// <summary>Runs exactly once per rule change on every PC, host and clients, after the campaign's rules number
        /// changed (RuleChangePatches in GHClassesRule.cs). Features that must react to a change hook in here.</summary>
        public static void Applied(ERulesFlag before, ERulesFlag after)
        {
            if (before == after) return;
            CoopLog.Write($"RULES APPLIED here: {(int)before:X} -> {(int)after:X} ({Describe(after)}) role={CoopLog.Role()}");
            GHClassesRule.OnRulesApplied(before, after);
        }
    }
}

using System;
using System.Collections.Generic;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// One goal profile's knobs (docs/plans/ai-faction-goals-proposal.md section 5.4). Defaults are in
    /// <see cref="FactionAiSettings"/>; every number is a placeholder for Tweaker.
    /// </summary>
    public class FactionAiProfile
    {
        public FactionAiProfileKind Kind;

        /// <summary>Days between the faction's passes at Normal difficulty.</summary>
        public double IntervalDays = 30;

        /// <summary>Commands a pass at Normal difficulty, for every goal but Survive and Research.</summary>
        public int CommandsPerPass = 3;

        /// <summary>Base weight of each goal the profile has. A goal not listed is off. Survive is always on and always first.</summary>
        public Dictionary<FactionGoalType, double> Weights = new();

        /// <summary>Lab runway guard (Q6): labs run only while the money lasts this many months with them running.</summary>
        public double LabRunwayMonths = 12;

        /// <summary>New buildings and buys for them only with this many months of runway without the labs.</summary>
        public double BuildRunwayMonths = 12;

        /// <summary>Share of the funds never spent on building or research.</summary>
        public double ReserveShare = 0.1;

        /// <summary>Building jobs the Economy goal may start in one pass.</summary>
        public int BuildsPerPass = 1;

        /// <summary>Days a building may wait for its materials before the brain gives it up and releases the buys.</summary>
        public double BuildAbandonDays = 180;

        /// <summary>Techs kept queued on each lab, so a lab keeps working between passes.</summary>
        public int TechsQueuedPerLab = 2;

        /// <summary>Labs the faction builds up to (it never builds more than this many).</summary>
        public int MaxLabs = 2;

        /// <summary>Survive acts when a colony that eats from stock has fewer days of food or water than this.</summary>
        public double FoodWaterDays = 90;

        /// <summary>Expand: no colony founded before this many days after the brain started, then at most one every <see cref="ExpandEveryDays"/>.</summary>
        public double ExpandNotBeforeDays = 365;
        public double ExpandEveryDays = 365;

        /// <summary>Tech categories this profile prefers (a lower score, so picked sooner).</summary>
        public List<string> PreferredTechCategories = new();

        public double Weight(FactionGoalType goal) => Weights.TryGetValue(goal, out var w) ? w : 0;

        public bool Has(FactionGoalType goal) => goal == FactionGoalType.Survive || Weight(goal) > 0;
    }

    /// <summary>
    /// The brain's numbers, defaults in code (like <see cref="Pulsar4X.Thrumbrood.ThrumbroodSettings"/>). A test may replace
    /// <see cref="Profiles"/> entries or the pirate numbers. Difficulty changes only pace, commands a pass and scoring (Q2).
    /// </summary>
    public static class FactionAiSettings
    {
        /// <summary>Decisions kept on each faction's <see cref="FactionAiDB.Log"/>.</summary>
        public const int LogSize = 200;

        /// <summary>A refused command is not sent again for this many days (Q1: not retried blindly).</summary>
        public const double RefusalCooldownDays = 90;

        /// <summary>Survive's own command allowance a pass (the guard and the food run must not wait on the profile's budget).</summary>
        public const int SurviveCommandsPerPass = 4;

        /// <summary>
        /// Research's own command allowance a pass, for every profile with the Research goal: enough to staff a lab and queue a tech,
        /// whatever Economy spends of the profile's budget.
        /// </summary>
        public const int ResearchCommandsPerPass = 2;

        /// <summary>A brain faction's first pass comes within this many days of the start, staggered by faction id.</summary>
        public const int StaggerDays = 30;

        /// <summary>Concrete kept on hand by a Make target on a colony with a refinery.</summary>
        public const long ConcreteMake = 20_000;

        /// <summary>Laboratory Instruments kept on hand for each lab, kg: a month at 10 kg a day.</summary>
        public const long InstrumentsMakePerLab = 300;

        /// <summary>A colony whose farms feed it wants another farm only below this share of the food its farms grow up to.</summary>
        public const double FoodCapShare = 0.75;

        /// <summary>A colony at this share of its population cap wants more infrastructure.</summary>
        public const double InfrastructureFullShare = 0.9;

        // -------- readiness: how much a goal can do this pass, whatever its need (IFactionGoalPlanner.Readiness)
        /// <summary>It can finish its next step this pass.</summary>
        public const double CanFinish = 1.25;
        /// <summary>It can start its next step now.</summary>
        public const double CanStart = 1;
        /// <summary>Something is in the way: the site is busy, or every suitable ship is out.</summary>
        public const double InTheWay = 0.5;
        /// <summary>Nothing useful to do yet: no yard, no design, or no money for it.</summary>
        public const double NothingYet = 0.25;

        /// <summary>Added to a goal's weight factor for each pass in a row it was passed over. Uncapped, so every goal gets its turn.</summary>
        public const double NeglectPerPass = 0.25;

        // -------- pirates (Q10, Q11)
        public static bool PiratesEnabled = true;
        /// <summary>No pirate before this many days into the game.</summary>
        public static double PirateFirstDay = 720;
        /// <summary>Days between rolls.</summary>
        public static double PirateEveryDays = 180;
        /// <summary>Chance of a pirate on each roll.</summary>
        public static double PirateChance = 0.25;
        /// <summary>Pirate factions alive at once.</summary>
        public static int PirateMaxAlive = 1;
        /// <summary>Pirates only while the faction count stays this far under the 32-faction mask.</summary>
        public static int PirateFactionHeadroom = 4;
        public static string PirateShipDesignId = "default-ship-design-gunship";
        public static string PirateFuelId = "ntp";
        public static uint PirateFuel = 20_000_000;

        public static readonly Dictionary<FactionAiProfileKind, FactionAiProfile> Profiles = Defaults();

        public static Dictionary<FactionAiProfileKind, FactionAiProfile> Defaults() => new()
        {
            // Q3, Q4: slow, conservative bureaucracies. A long interval, two commands, big reserves, very slow expansion.
            [FactionAiProfileKind.BureaucraticBloc] = new FactionAiProfile
            {
                Kind = FactionAiProfileKind.BureaucraticBloc,
                IntervalDays = 120,
                CommandsPerPass = 2,
                Weights = new()
                {
                    [FactionGoalType.Economy] = 1.0,
                    [FactionGoalType.Research] = 0.6,
                    [FactionGoalType.Explore] = 0.2,
                    [FactionGoalType.Expand] = 0.1,
                    [FactionGoalType.Defend] = 0.5,
                },
                LabRunwayMonths = 36,
                BuildRunwayMonths = 36,
                ReserveShare = 0.4,
                BuildsPerPass = 1,
                BuildAbandonDays = 360,
                TechsQueuedPerLab = 3,
                MaxLabs = 2,
                FoodWaterDays = 90,
                ExpandNotBeforeDays = 5 * 365.25,
                ExpandEveryDays = 10 * 365.25,
                PreferredTechCategories = new() { "tech-category-construction-production", "tech-category-bureaucracy" },
            },
            // Q5: Luna-Ceres economy. Survive first, then a small economy; no expansion.
            [FactionAiProfileKind.ColonyEconomy] = new FactionAiProfile
            {
                Kind = FactionAiProfileKind.ColonyEconomy,
                IntervalDays = 30,
                CommandsPerPass = 4,
                Weights = new()
                {
                    [FactionGoalType.Economy] = 1.0,
                    [FactionGoalType.Research] = 0.3,
                    [FactionGoalType.Defend] = 0.3,
                },
                LabRunwayMonths = 12,
                BuildRunwayMonths = 12,
                ReserveShare = 0.2,
                BuildsPerPass = 1,
                BuildAbandonDays = 180,
                TechsQueuedPerLab = 1,
                MaxLabs = 1,
                FoodWaterDays = 120,
            },
            // A narrow company: its own good. Survive, economy and a little research.
            [FactionAiProfileKind.NarrowCompany] = new FactionAiProfile
            {
                Kind = FactionAiProfileKind.NarrowCompany,
                IntervalDays = 30,
                CommandsPerPass = 3,
                Weights = new()
                {
                    [FactionGoalType.Economy] = 1.0,
                    [FactionGoalType.Research] = 0.3,
                },
                LabRunwayMonths = 12,
                BuildRunwayMonths = 9,
                ReserveShare = 0.2,
                BuildsPerPass = 1,
                BuildAbandonDays = 180,
                TechsQueuedPerLab = 1,
                MaxLabs = 1,
                FoodWaterDays = 90,
            },
            // A wider nimble faction: short interval, more commands, explores and expands.
            [FactionAiProfileKind.NimbleExpansion] = new FactionAiProfile
            {
                Kind = FactionAiProfileKind.NimbleExpansion,
                IntervalDays = 20,
                CommandsPerPass = 5,
                Weights = new()
                {
                    [FactionGoalType.Economy] = 1.0,
                    [FactionGoalType.Research] = 0.6,
                    [FactionGoalType.Explore] = 0.6,
                    [FactionGoalType.Expand] = 0.6,
                    [FactionGoalType.Defend] = 0.4,
                    // A shipyard, then a belt miner with a passive sensor, prospecting the belt (ProspectPlanner).
                    [FactionGoalType.Prospect] = 0.5,
                },
                LabRunwayMonths = 9,
                BuildRunwayMonths = 9,
                ReserveShare = 0.15,
                BuildsPerPass = 2,
                BuildAbandonDays = 120,
                TechsQueuedPerLab = 2,
                MaxLabs = 2,
                FoodWaterDays = 120,
                ExpandNotBeforeDays = 365.25,
                ExpandEveryDays = 365.25,
                PreferredTechCategories = new() { "tech-category-mining", "tech-category-sensors", "tech-category-power-propulsion" },
            },
            [FactionAiProfileKind.Pirate] = new FactionAiProfile
            {
                Kind = FactionAiProfileKind.Pirate,
                IntervalDays = 10,
                CommandsPerPass = 2,
                Weights = new() { [FactionGoalType.Raid] = 1.0 },
                LabRunwayMonths = double.MaxValue,
                BuildRunwayMonths = double.MaxValue,
            },
            // Hook only: the Thrumbrood keep ThrumbroodAI; the brain never runs a pass for them.
            [FactionAiProfileKind.Creature] = new FactionAiProfile
            {
                Kind = FactionAiProfileKind.Creature,
                IntervalDays = double.MaxValue,
                CommandsPerPass = 0,
            },
        };

        public static FactionAiProfile Profile(FactionAiProfileKind kind)
            => Profiles.TryGetValue(kind, out var p) ? p : Profiles[FactionAiProfileKind.ColonyEconomy];

        /// <summary>The pass interval at a difficulty: Easy × 1.5, Hard × 0.75.</summary>
        public static double IntervalDays(FactionAiProfile profile, FactionAiDifficulty difficulty) => difficulty switch
        {
            FactionAiDifficulty.Easy => profile.IntervalDays * 1.5,
            FactionAiDifficulty.Hard => profile.IntervalDays * 0.75,
            _ => profile.IntervalDays,
        };

        /// <summary>Commands a pass at a difficulty: Easy − 1 (at least 1), Hard + 2.</summary>
        public static int CommandsPerPass(FactionAiProfile profile, FactionAiDifficulty difficulty)
        {
            if (profile.CommandsPerPass <= 0)
                return 0;
            return difficulty switch
            {
                FactionAiDifficulty.Easy => Math.Max(1, profile.CommandsPerPass - 1),
                FactionAiDifficulty.Hard => profile.CommandsPerPass + 2,
                _ => profile.CommandsPerPass,
            };
        }

        /// <summary>Hard scores research with a lookahead: a tech that unlocks something is worth this much more.</summary>
        public static double UnlockBonus(FactionAiDifficulty difficulty) => difficulty == FactionAiDifficulty.Hard ? 0.5 : 0;
    }
}

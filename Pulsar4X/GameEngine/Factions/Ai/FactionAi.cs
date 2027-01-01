using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Names;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>One planner per <see cref="FactionGoalType"/>. It reads the pass's situation and acts only through <see cref="FactionAiContext.Issue"/>.</summary>
    internal interface IFactionGoalPlanner
    {
        FactionGoalType Goal { get; }

        /// <summary>0 to 1: how much the goal is needed, however easy it is. 0 leaves it out of this pass.</summary>
        double Urgency(FactionAiContext ctx);

        /// <summary>
        /// How much the goal can do this pass, however much it is needed: <see cref="FactionAiSettings.CanFinish"/> down to
        /// <see cref="FactionAiSettings.NothingYet"/>. Survive is a gate and is never asked.
        /// </summary>
        double Readiness(FactionAiContext ctx) => FactionAiSettings.CanStart;

        void Plan(FactionAiContext ctx);
    }

    /// <summary>
    /// The faction brain (docs/plans/ai-faction-goals-proposal.md section 5). <see cref="Tick"/> runs on the simulation thread after
    /// every step, once the systems have run (<see cref="MasterTimePulse"/>): it attaches a brain to each computer faction that has
    /// none, rolls for pirates, and runs one pass for each faction whose interval is up, in faction id order. A pass builds the
    /// situation once, reads what happened since the last pass into its memory, runs Survive first, then the profile's goals by
    /// weight, each inside the pass's command budget, and last Research with an allowance of its own.
    /// </summary>
    public static class FactionAi
    {
        /// <summary>Where ship designs come from (Q7). Swap for a runtime designer later.</summary>
        public static IAiShipDesignSource ShipDesigns { get; set; } = new CatalogShipDesignSource();

        static readonly IFactionGoalPlanner Survive = new SurvivePlanner();

        static readonly IFactionGoalPlanner[] Planners =
        {
            new EconomyPlanner(),
            new ResearchPlanner(),
            new ExplorePlanner(),
            new ExpandPlanner(),
            new DefendPlanner(),
            new RaidPlanner(),
            new ProspectPlanner(),
        };

        /// <summary>The faction runs a brain (and so <see cref="NpcGeoPlan"/> leaves its research and building alone).</summary>
        public static bool HasBrain(Game game, int factionId)
            => game.Settings.FactionAiEnabled
               && !game.IsHumanFaction(factionId)
               && game.Factions.TryGetValue(factionId, out var faction)
               && faction.TryGetDataBlob<FactionAiDB>(out var db)
               && db.Kind != FactionAiProfileKind.Creature;

        /// <summary>Gives <paramref name="faction"/> a brain of <paramref name="kind"/> (replacing any), first pass staggered by faction id.</summary>
        public static FactionAiDB Attach(Game game, Entity faction, FactionAiProfileKind kind)
        {
            var now = game.TimePulse.GameGlobalDateTime;
            var db = new FactionAiDB(kind, now)
            {
                NextPass = now.AddDays(faction.Id % FactionAiSettings.StaggerDays),
            };
            faction.SetDataBlob(db);
            return db;
        }

        /// <summary>
        /// The profile a computer faction gets when the scenario names none: a chartered company is a Narrow Company, a large
        /// self-taxing colony (the Earth blocs) a Bureaucratic Bloc, any other colony owner a Luna-Ceres Economy, a faction with
        /// ships only a Narrow Company. Null for a player (any human faction), the space master, the Thrumbrood and factions that are not computer run.
        /// </summary>
        public static FactionAiProfileKind? DefaultProfile(Game game, Entity faction)
        {
            if (game.IsHumanFaction(faction.Id) || faction.Id == game.GameMasterFaction?.Id)
                return null;
            if (faction.HasDataBlob<ThrumbroodFactionDB>())
                return null;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || !info.AutoHires)
                return null;
            if (game.NpcCompanies?.Spawned != null && game.NpcCompanies.Spawned.Any(c => c.FactionId == faction.Id))
                return FactionAiProfileKind.NarrowCompany;
            long people = info.Colonies.Where(c => c != null && c.IsValid).Sum(ColonyNeeds.People);
            if (info.Colonies.Count == 0)
                return FactionAiProfileKind.NarrowCompany;
            if (info.NpcEconomy && people >= BlocPeople)
                return FactionAiProfileKind.BureaucraticBloc;
            return FactionAiProfileKind.ColonyEconomy;
        }

        /// <summary>A self-taxing faction with this many people or more is run as a bloc.</summary>
        public const long BlocPeople = 250_000;

        /// <summary>Parses a scenario's <c>AiProfile</c> name (case-insensitive); null for an empty or unknown name.</summary>
        public static FactionAiProfileKind? ParseProfile(string? name)
            => !string.IsNullOrWhiteSpace(name) && Enum.TryParse<FactionAiProfileKind>(name, true, out var kind) ? kind : null;

        /// <summary>The brain's hook, after each step on the simulation thread.</summary>
        public static void Tick(Game game, DateTime now)
        {
            if (game == null || !game.Settings.FactionAiEnabled || !game.HasHumanFaction)
                return;
            AttachMissing(game);
            Pulsar4X.GroundCombat.NpcGroundCombatAi.Tick(game, now);
            PirateSpawner.Tick(game, now);
            foreach (var id in game.Factions.Keys.OrderBy(k => k).ToList())
            {
                // A faction a human took over keeps its brain's memory, but the brain no longer runs.
                if (game.IsHumanFaction(id) || !game.Factions.TryGetValue(id, out var faction) || !faction.IsValid
                    || !faction.TryGetDataBlob<FactionAiDB>(out var db) || db.Kind == FactionAiProfileKind.Creature
                    || (faction.TryGetDataBlob<FactionInfoDB>(out var fi) && fi.IsDormant))
                    continue;
                if (now < db.NextPass)
                    continue;
                RunPass(game, faction, now);
            }
        }

        static void AttachMissing(Game game)
        {
            foreach (var faction in game.Factions.Values.OrderBy(f => f.Id).ToList())
            {
                if (!faction.IsValid || faction.HasDataBlob<FactionAiDB>())
                    continue;
                if (DefaultProfile(game, faction) is { } kind)
                    Attach(game, faction, kind);
            }
        }

        /// <summary>One pass for one faction now, whatever its interval (tests and the dev panel's SM use). Returns the pass's context.</summary>
        internal static FactionAiContext? RunPass(Game game, Entity faction, DateTime now)
        {
            if (!faction.TryGetDataBlob<FactionAiDB>(out var db) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            var watch = Stopwatch.StartNew();
            var profile = db.Profile;
            var difficulty = game.Settings.FactionAiDifficulty;
            long logBefore = db.TotalDecisions;
            var random = new Pcg32Random(SeedTree.Derive(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "faction-ai", faction.Id), "pass", db.Passes));
            var situation = FactionSituation.Build(game, faction, info, db, now);
            var ctx = new FactionAiContext(game, faction, info, db, profile, difficulty, situation, random);
            db.PruneCooldowns(now);

            try
            {
                FactionMemory.Look(faction, info, db, now);

                // Survive is a gate: it runs first with its own allowance and may stop research and building this pass.
                ctx.Goal = FactionGoalType.Survive;
                ctx.CommandsLeft = FactionAiSettings.SurviveCommandsPerPass;
                double surviveUrgency = Survive.Urgency(ctx);
                db.Weights[FactionGoalType.Survive] = new GoalChoice { Job = nameof(FactionGoalType.Survive), Urgency = surviveUrgency };
                if (surviveUrgency > 0)
                    Survive.Plan(ctx);

                ctx.CommandsLeft = FactionAiSettings.CommandsPerPass(profile, difficulty);
                var ranked = Planners
                    .Where(p => profile.Has(p.Goal))
                    .Select(p =>
                    {
                        ctx.Goal = p.Goal;
                        double urgency = p.Urgency(ctx);
                        return (Planner: p, Weight: new GoalChoice
                        {
                            Job = p.Goal.ToString(),
                            Base = profile.Weight(p.Goal),
                            Urgency = urgency,
                            Convenience = urgency > 0 ? p.Readiness(ctx) : FactionAiSettings.NothingYet,
                            Neglect = 1 + FactionAiSettings.NeglectPerPass * db.PassedOver.GetValueOrDefault(p.Goal),
                        });
                    })
                    .ToList();
                foreach (var (planner, weight) in ranked)
                    db.Weights[planner.Goal] = weight;
                foreach (var (planner, _) in ranked.Where(r => r.Weight.Score > 0 && r.Planner.Goal != FactionGoalType.Research)
                             .OrderByDescending(r => r.Weight.Score).ThenBy(r => r.Planner.Goal))
                {
                    if (ctx.CommandsLeft <= 0)
                    {
                        db.PassedOver[planner.Goal] = db.PassedOver.GetValueOrDefault(planner.Goal) + 1;
                        continue;
                    }
                    db.PassedOver.Remove(planner.Goal);
                    ctx.Goal = planner.Goal;
                    planner.Plan(ctx);
                }

                // Research has its own allowance, so Economy cannot use up the whole pass. Survive's gate and the lab runway guard still hold it.
                if (ranked.FirstOrDefault(r => r.Planner.Goal == FactionGoalType.Research && r.Weight.Score > 0).Planner is { } research)
                {
                    db.PassedOver.Remove(FactionGoalType.Research);
                    int shared = ctx.CommandsLeft;
                    ctx.Goal = FactionGoalType.Research;
                    ctx.CommandsLeft = FactionAiSettings.ResearchCommandsPerPass;
                    research.Plan(ctx);
                    ctx.CommandsLeft = shared;
                }

                // Last, so the brain's own orders go to ships that are still idle.
                ctx.LetCaptainsChoose();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A brain fault must not stop the clock: it is logged on the faction (and the SM log), and the next pass tries again.
                db.Faults++;
                ctx.Note("fault", ex.GetType().Name + ": " + ex.Message);
            }

            db.Passes++;
            db.NextPass = now.AddDays(FactionAiSettings.IntervalDays(profile, difficulty));
            watch.Stop();
            db.LastPassMicroseconds = watch.Elapsed.TotalMilliseconds * 1000;
            db.TotalPassMicroseconds += db.LastPassMicroseconds;
            Publish(game, faction, db, logBefore, now);
            return ctx;
        }

        /// <summary>One SM-log line a pass (Q8): the event carries the AI faction's id only, so no other faction's log shows it.</summary>
        static void Publish(Game game, Entity faction, FactionAiDB db, long logBefore, DateTime now)
        {
            int added = (int)Math.Min(db.Log.Count, db.TotalDecisions - logBefore);
            if (added == 0)
                return;
            var lines = db.Log.Skip(db.Log.Count - added).Select(d => d.ToString());
            if (!faction.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string name = nameDB.DefaultName;
            game.Events.Publish(Event.Create(
                EventType.FactionAiDecision,
                now,
                $"{name} AI ({db.Kind}): " + string.Join("; ", lines),
                faction.Id));
        }
    }
}

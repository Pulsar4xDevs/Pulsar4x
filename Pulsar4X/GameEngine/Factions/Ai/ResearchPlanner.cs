using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Research (proposal 5.5): staff empty lab chairs (a free scientist, else a lab technician hired from the colony's
    /// candidates), and keep each lab's queue at the profile's depth while the runway with that lab running stays above
    /// the profile's months (Q6: same lab costs as the player, plus the guard). The pick is <see cref="NpcGeoPlan.NextTech"/>
    /// first, then the cheapest researchable tech, preferred categories a third cheaper; ties by id.
    /// </summary>
    internal sealed class ResearchPlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Research;

        /// <summary>A preferred category's tech counts at this share of its cost.</summary>
        internal const double PreferredFactor = 0.66;

        public double Urgency(FactionAiContext ctx)
            => ctx.Situation.Labs.Any(l => Short(ctx, l.TryGetDataBlob<ResearcherDB>(out var researcherDB) ? researcherDB : throw new KeyNotFoundException(nameof(ResearcherDB)))) ? 1 : 0;

        public double Readiness(FactionAiContext ctx)
        {
            if (ctx.SurviveActive || ctx.LabsStopped)
                return FactionAiSettings.NothingYet;
            double best = FactionAiSettings.NothingYet;
            foreach (var lab in ctx.Situation.Labs)
            {
                if (!lab.TryGetDataBlob<ResearcherDB>(out var r)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (!Short(ctx, r))
                    continue;
                // An idle lab costs money once it runs. Plan works out how much; this is near enough to order the goals by.
                if (!r.TechQueue.TryPeek(out _) && ctx.Situation.RunwayWithLabs < ctx.Profile.LabRunwayMonths)
                    continue;
                best = Math.Max(best, r.ScientistId >= 0 ? FactionAiSettings.CanFinish : FactionAiSettings.CanStart);
            }
            return best;
        }

        static bool Short(FactionAiContext ctx, ResearcherDB r) => r.ScientistId < 0 || r.TechQueue.Count < ctx.Profile.TechsQueuedPerLab;

        public void Plan(FactionAiContext ctx)
        {
            if (ctx.SurviveActive || ctx.LabsStopped)
            {
                ctx.Note("wait", "survive first: no new research this pass");
                return;
            }
            var s = ctx.Situation;
            decimal net = s.IncomePerMonth - s.OtherSpendPerMonth - s.LabCostPerMonth;
            var queuedNow = new HashSet<string>(s.Labs.SelectMany(l => (l.TryGetDataBlob<ResearcherDB>(out var lResearcherDB) ? lResearcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).TechQueue), StringComparer.Ordinal);

            foreach (var lab in s.Labs)
            {
                if (ctx.CommandsLeft <= 0)
                    return;
                if (!lab.TryGetDataBlob<ResearcherDB>(out var r)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (r.ScientistId < 0)
                    Staff(ctx, lab, r);

                bool idle = !r.TechQueue.TryPeek(out _);
                if (idle)
                {
                    decimal labMonth = r.CostPerDay.GetValue() * 30;
                    double runway = net - labMonth >= 0 ? FactionSituation.NoRunwayLimit
                        : s.Funds <= 0 ? 0 : (double)(s.Funds / -(net - labMonth));
                    if (runway < ctx.Profile.LabRunwayMonths)
                    {
                        ctx.Note("lab idle", $"runway {runway:0.#} months with this lab, needs {ctx.Profile.LabRunwayMonths:0.#}", lab.Id);
                        continue;
                    }
                    net -= labMonth;
                }
                while (r.TechQueue.Count < ctx.Profile.TechsQueuedPerLab && ctx.CommandsLeft > 0)
                {
                    string? tech = Pick(ctx, queuedNow);
                    if (tech == null)
                        return;
                    queuedNow.Add(tech);
                    var result = ctx.Issue(lab, new AddTechToQueueCommand(lab.Id, tech), Why(ctx, tech), key: "tech:" + lab.Id + ":" + tech);
                    if (result?.Accepted != true)
                        break;
                }
            }
        }

        string Why(FactionAiContext ctx, string techId)
        {
            var t = ctx.Info.Data.Techs[techId];
            return $"{t.Name} ({t.Category}, {Cost(t):N0} RP)";
        }

        static int Cost(Tech t) => t.ResearchCost > 0 ? t.ResearchCost : t.TechCostFormula();

        /// <summary>The next tech to queue: the geo tool's pick, else the best-scored researchable tech not queued anywhere.</summary>
        internal static string? Pick(FactionAiContext ctx, ICollection<string> queued)
        {
            var info = ctx.Info;
            var colonies = ctx.Situation.Colonies.Select(c => c.Colony).ToList();
            if (NpcGeoPlan.NextTech(info, colonies) is { } geo && !queued.Contains(geo) && Researchable(info, geo))
                return geo;

            double unlockBonus = FactionAiSettings.UnlockBonus(ctx.Difficulty);
            string? best = null;
            double bestScore = double.MaxValue;
            foreach (var (id, tech) in info.Data.Techs.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (queued.Contains(id) || tech.Level >= tech.MaxLevel || !Researchable(info, id))
                    continue;
                double score = Cost(tech);
                if (score <= 0)
                    continue;
                if (tech.Category != null && ctx.Profile.PreferredTechCategories.Contains(tech.Category))
                    score *= PreferredFactor;
                if (unlockBonus > 0 && tech.Unlocks != null && tech.Unlocks.TryGetValue(tech.Level + 1, out var unlocks) && unlocks.Count > 0)
                    score *= 1 - unlockBonus;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = id;
                }
            }
            return best;
        }

        static bool Researchable(FactionInfoDB info, string id)
            => AddTechToQueueOrder.QueueRefusal(info.Data, id) == null && info.Data.IsResearchable(id);

        /// <summary>A free scientist of the faction, else a lab technician from the colony's candidate pool (the player's hire).</summary>
        static void Staff(FactionAiContext ctx, Entity lab, ResearcherDB r)
        {
            var free = ctx.Game.Systems
                .SelectMany(sys => sys.GetAllEntitiesWithDataBlob<CommanderDB>())
                .Where(c => c.FactionOwnerID == ctx.Faction.Id)
                .Select(c => (Entity: c, Db: c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))))
                .Where(c => c.Db.Type == CommanderTypes.Scientist && c.Db.AssignedTo < 0)
                .OrderBy(c => c.Entity.Id)
                .Select(c => c.Entity)
                .FirstOrDefault();
            if (free != null)
            {
                ctx.Issue(lab, new AssignScientistCommand(lab.Id, free.Id), "seat a free scientist", key: "seat:" + lab.Id + ":" + free.Id);
                return;
            }
            if (lab.Manager == null || !lab.Manager.TryGetEntityById(r.LocationId, out var colony)
                || !colony.HasDataBlob<ColonyInfoDB>()
                || !colony.TryGetDataBlob<CandidatePoolDB>(out var pool)
                || pool.Candidates.Count == 0)
            {
                ctx.Note("lab unstaffed", "no free scientist and no candidate to hire", lab.Id);
                return;
            }
            int candidateId = pool.Candidates[0].Id;
            ctx.Issue(colony, new HireCandidateCommand(colony.Id, candidateId, Pulsar4X.Api.HireRole.LabTechnician), "hire a lab technician",
                key: "hire:" + colony.Id + ":" + candidateId);
        }
    }
}

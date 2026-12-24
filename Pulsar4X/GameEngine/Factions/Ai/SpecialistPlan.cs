using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Which industry v2/v3 buildings a brain faction would put up next (docs/plans/industry-progression.md): the sector specialist
    /// for work its plain lines already do, and the orbital facilities over a colony with a Spaceport. Read-only; the Economy
    /// planner queues them by the same rules as any other building.
    /// </summary>
    internal static class SpecialistPlan
    {
        /// <summary>A sector wants its specialist from this many days of work a month on the colony's plain lines: half their time.</summary>
        internal const double WorkDays = 15;

        /// <summary>The specialist building of each sector. Food is grown, not queued on a line: the farm option picks Hydroponics.</summary>
        static readonly (string Sector, string TemplateId)[] Specialists =
        {
            (Sectors.Smelting, "smelter-foundry"),
            (Sectors.Chemical, "chemical-plant"),
            (Sectors.Electronics, "electronics-fab"),
            (Sectors.Precision, "precision-works"),
            (Sectors.Bio, "bio-lab"),
            (Sectors.Construction, "construction-yard"),
            (Sectors.Munitions, "munitions-plant"),
        };

        const string ZeroGModule = "zero-g-module";
        const string Drydock = "orbital-drydock";
        const string Shipyard = "shipyard";

        /// <summary>
        /// Specialists for the sectors with <see cref="WorkDays"/> or more of work, busiest first: what is queued now plus what was
        /// made last month, in days of the colony's lines for that kind of work. One a sector a colony.
        /// </summary>
        internal static IEnumerable<(ComponentDesign Design, string Why)> Specialised(FactionInfoDB info, Entity colony)
        {
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                yield break;
            foreach (var (sector, days) in SectorDays(info, industry, colony.StarSysDateTime)
                         .Where(kv => kv.Value >= WorkDays).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (industry.ProductionLines.Values.Any(l => l.Sector == sector))
                    continue;
                var template = Specialists.FirstOrDefault(s => s.Sector == sector).TemplateId;
                if (template != null && FactionAiTools.DesignOfTemplate(info, template) is { } design)
                    yield return (design, $"{days:0} days of {sector} work a month on plain lines");
            }
        }

        /// <summary>
        /// Sector → days of work, queued now and finished last month, on the colony's lines of that industry type. A line in orbit does
        /// its zero-G bonus work faster. Work that needs zero-G is left out, as a specialist on the ground cannot do it.
        /// </summary>
        internal static Dictionary<string, double> SectorDays(FactionInfoDB info, IndustryAbilityDB industry, DateTime now)
        {
            var days = new Dictionary<string, double>(StringComparer.Ordinal);
            void Add(IConstructableDesign design, double points)
            {
                if (Sectors.SectorOf(design) is not { } sector || points <= 0 || Sectors.ZeroGOf(design) == Sectors.ZeroGRequired)
                    return;
                double rate = IndustryTools.EligibleLines(industry, design.IndustryTypeID, Sectors.ZeroGOf(design))
                    .Sum(l => l.Rate * (Sectors.HasZeroGBonus(industry.ProductionLines[l.LineId], design) ? Sectors.ZeroGPoints : 1));
                if (rate > 0)
                    days[sector] = days.GetValueOrDefault(sector) + points / rate;
            }
            foreach (var job in industry.ProductionLines.Values.SelectMany(l => l.Jobs))
                if (job.Refit == null && job.Recycle == null && info.IndustryDesigns.TryGetValue(job.ItemGuid ?? "", out var queued))
                    Add(queued, IndustryTools.RemainingIndustryPoints(job));
            foreach (var (id, units) in ProductionOutput.LastMonth(industry, now))
                if (info.IndustryDesigns.TryGetValue(id, out var made) && ProductionOutput.UnitsPerCompletion(made) is > 0 and var output)
                    Add(made, units / (double)output * made.IndustryPointCosts);
            return days;
        }

        /// <summary>The longest run of one recipe an idle station line is given at a time, days.</summary>
        const double StationRunDays = 30;

        static IEnumerable<Entity> StationsOf(FactionAiContext ctx) => ctx.Situation.Ships.Where(Stations.IsStation);

        /// <summary>
        /// True when a recipe the faction knows needs zero-G and none of <paramref name="lines"/> runs it, or, when it knows none yet,
        /// when none of them is a zero-G line.
        /// </summary>
        internal static bool LacksZeroG(FactionInfoDB info, IReadOnlyCollection<IndustryAbilityDB.ProductionLine> lines)
        {
            var required = info.IndustryDesigns.Values.Where(d => Sectors.ZeroGOf(d) == Sectors.ZeroGRequired).ToList();
            return required.Count == 0 ? !lines.Any(Sectors.IsZeroGLine) : required.Any(d => !lines.Any(l => IndustryTools.LineAccepts(l, d)));
        }

        /// <summary>
        /// Work for the idle zero-G lines of the faction's stations, from what each has in its hold and what its surface link can bring up
        /// (half the stock of the colony below): a recipe that needs zero-G before one that only gains from it, and the one the line does fastest
        /// first. A colony's lines work to its Make targets instead.
        /// </summary>
        internal static IEnumerable<(Entity Station, string LineId, ProcessedMaterial Recipe, int Batches)> StationWork(FactionAiContext ctx)
        {
            var recipes = ctx.Info.IndustryDesigns.Values.OfType<ProcessedMaterial>()
                .Where(m => m.IsValid && Sectors.ZeroGOf(m) != null && m.ResourceCosts is { Count: > 0 } && m.IndustryPointCosts > 0).ToList();
            foreach (var station in StationsOf(ctx))
            {
                if (!station.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                    continue;
                // What the lines given work this pass will use.
                var taken = new Dictionary<string, long>(StringComparer.Ordinal);
                var linked = station.TryGetDataBlob<SurfaceLinkDB>(out var link) && link.Enabled && SurfaceLink.ColonyOf(station) is { } colony
                    && SurfaceLink.LiftBlocker(station, colony) == null ? colony : null;
                foreach (var (lineId, line) in industry.ProductionLines.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (!Sectors.IsZeroGLine(line) || line.Jobs.Count > 0)
                        continue;
                    var pick = recipes.Where(m => IndustryTools.LineAccepts(line, m))
                        .Select(m => (Recipe: m, Batches: Batches(line, m)))
                        .Where(p => p.Batches > 0)
                        .OrderByDescending(p => Sectors.ZeroGOf(p.Recipe) == Sectors.ZeroGRequired)
                        .ThenByDescending(p => Sectors.PointFactor(line, p.Recipe)).ThenBy(p => p.Recipe.UniqueID, StringComparer.Ordinal)
                        .FirstOrDefault();
                    if (pick.Recipe == null)
                        continue;
                    foreach (var (id, units) in pick.Recipe.ResourceCosts)
                        taken[id] = taken.GetValueOrDefault(id) + units * pick.Batches;
                    yield return (station, lineId, pick.Recipe, pick.Batches);
                }

                int Batches(IndustryAbilityDB.ProductionLine line, ProcessedMaterial recipe)
                {
                    double held = recipe.ResourceCosts.Where(c => c.Value > 0)
                        .Min(c => Math.Floor((FactionAiTools.Stock(ctx.Info, station, c.Key) + LinkedStock(c.Key) - taken.GetValueOrDefault(c.Key)) / (double)c.Value));
                    double run = Math.Max(1, Math.Floor(StationRunDays * ColonyAutomation.Rate(line, recipe) / recipe.IndustryPointCosts));
                    return (int)Math.Clamp(Math.Min(held, run), 0, ushort.MaxValue);
                }

                // Half of what the colony below has: the rest is left for its own lines.
                long LinkedStock(string id) => linked != null ? FactionAiTools.Stock(ctx.Info, linked, id) / 2 : 0;
            }
        }

        /// <summary>
        /// Orbital facilities for a colony whose Spaceport can lift them, one of each a faction, its stations' lines counted with its
        /// colonies': a Zero-G Module for a faction with labs (its crystal and optics make their instruments) when a zero-G recipe it
        /// knows has no line, and an Orbital Drydock when it holds a hull no ground slip of its own takes.
        /// </summary>
        internal static IEnumerable<(ComponentDesign Design, string Why)> Orbital(FactionAiContext ctx, Entity colony)
        {
            if (!colony.TryGetDataBlob<LaunchComplexDB>(out var launch) || launch.Pads.Count == 0)
                yield break;
            var lines = ctx.Situation.Colonies.Select(c => c.Colony).Concat(StationsOf(ctx))
                .SelectMany(e => e.TryGetDataBlob<IndustryAbilityDB>(out var db)
                    ? db.ProductionLines.Values : Enumerable.Empty<IndustryAbilityDB.ProductionLine>()).ToList();

            if (ctx.Situation.Labs.Count > 0 && LacksZeroG(ctx.Info, lines)
                && FactionAiTools.DesignOfTemplate(ctx.Info, ZeroGModule) is { } module)
                yield return (module, "zero-g optics for the labs' instruments, and zero-g alloy");

            if (lines.Any(l => l.Orbital && IndustryTools.IsShipyardLine(l)) || FactionAiTools.DesignOfTemplate(ctx.Info, Drydock) is not { } dock)
                yield break;
            // What the ground holds follows the climb off each colony's body: a slip on Luna takes hulls one on Earth cannot.
            double yardSlip = FactionAiTools.DesignOfTemplate(ctx.Info, Shipyard) is { } yard ? SlipOf(yard) : 0;
            double ground = ctx.Situation.Colonies.SelectMany(c => (c.Colony.TryGetDataBlob<IndustryAbilityDB>(out var db)
                        ? db.ProductionLines.Values.Where(IndustryTools.IsShipyardLine).Select(l => SurfaceLimits.Slip_kg(c.Colony, l))
                        : Enumerable.Empty<double>())
                    .Append(SurfaceLimits.Limit_kg(c.Colony, yardSlip)))
                .Max();
            if (ground <= 0)
                yield break; // it builds no hulls: a shipyard comes first
            var heavy = ctx.Info.ShipDesigns.Values
                .Where(s => s != null && !s.IsObsolete && s.MassPerUnit > ground && s.MassPerUnit <= SlipOf(dock))
                .OrderBy(s => s.UniqueID, StringComparer.Ordinal).FirstOrDefault();
            if (heavy != null)
                yield return (dock, $"no ground slip of ours holds the {heavy.Name}");
        }

        static double SlipOf(ComponentDesign yard) => yard.TryGetAttribute<IndustryAtb>(out var atb) ? atb.MaxVolume : 0;
    }
}

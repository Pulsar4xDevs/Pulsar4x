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

        /// <summary>Sector → days of work, queued now and finished last month, on the colony's lines of that industry type.</summary>
        internal static Dictionary<string, double> SectorDays(FactionInfoDB info, IndustryAbilityDB industry, DateTime now)
        {
            var days = new Dictionary<string, double>(StringComparer.Ordinal);
            void Add(IConstructableDesign design, double points)
            {
                if (Sectors.SectorOf(design) is not { } sector || points <= 0 || Sectors.ZeroGOf(design) == Sectors.ZeroGRequired)
                    return;
                double rate = IndustryTools.EligibleLines(industry, design.IndustryTypeID, Sectors.ZeroGOf(design)).Sum(l => l.Rate);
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

        /// <summary>
        /// Orbital facilities for a colony whose Spaceport can lift them, one of each a faction: a Zero-G Module for a faction with
        /// labs (its crystal makes their instruments), and an Orbital Drydock when it holds a hull no ground slip of its own takes.
        /// </summary>
        internal static IEnumerable<(ComponentDesign Design, string Why)> Orbital(FactionAiContext ctx, Entity colony)
        {
            if (!colony.TryGetDataBlob<LaunchComplexDB>(out var launch) || launch.Pads.Count == 0)
                yield break;
            var lines = ctx.Situation.Colonies.SelectMany(c => c.Colony.TryGetDataBlob<IndustryAbilityDB>(out var db)
                ? db.ProductionLines.Values : Enumerable.Empty<IndustryAbilityDB.ProductionLine>()).ToList();

            if (ctx.Situation.Labs.Count > 0 && !lines.Any(Sectors.IsZeroGLine)
                && FactionAiTools.DesignOfTemplate(ctx.Info, ZeroGModule) is { } module)
                yield return (module, "zero-g crystal for the labs' instruments, and zero-g alloy");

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

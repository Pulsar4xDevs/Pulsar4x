using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>Distances and body lists for the ship goals. Read-only.</summary>
    internal static class AiGeography
    {
        internal static double Distance(Entity a, Entity b)
        {
            if (!a.TryGetDataBlob<PositionDB>(out var pa) || !b.TryGetDataBlob<PositionDB>(out var pb))
                return double.MaxValue;
            return (pa.AbsolutePosition - pb.AbsolutePosition).Length();
        }

        internal static IEnumerable<Entity> Bodies(StarSystem system)
            => system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(b => b.IsValid).OrderBy(b => b.Id);

        internal static bool HasWeapons(Entity ship) => ship.HasDataBlob<FireControlAbilityDB>();

        internal static bool Captained(Entity ship) => ship.TryGetDataBlob<ShipInfoDB>(out var info) && info.CommanderID >= 0;
    }

    /// <summary>
    /// Explore (proposal 5.5, 5.7): an idle, captained ship that can geo-survey goes to the nearest body in its system the
    /// faction has not surveyed (<see cref="GeoSurveyCommand"/>, a ship goal through the gate). With no survey ship and an
    /// own yard, one is ordered from the design source (Q7).
    /// </summary>
    internal sealed class ExplorePlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Explore;

        public double Urgency(FactionAiContext ctx) => Surveyors(ctx).Any(FactionAiTools.IsIdle) ? 1 : 0.2;

        static IEnumerable<Entity> Surveyors(FactionAiContext ctx)
            => ctx.Situation.Ships.Where(s => s.HasDataBlob<GeoSurveyAbilityDB>() && AiGeography.Captained(s));

        public void Plan(FactionAiContext ctx)
        {
            var targeted = new HashSet<int>();
            bool any = false;
            foreach (var ship in Surveyors(ctx))
            {
                any = true;
                if (!FactionAiTools.IsIdle(ship) || ship.Manager is not StarSystem system || ctx.CommandsLeft <= 0)
                    continue;
                var body = AiGeography.Bodies(system)
                    .Where(b => !targeted.Contains(b.Id)
                                && b.TryGetDataBlob<GeoSurveyableDB>(out var geo)
                                && GeoSurveyLevels.LayerNeedsSurvey(geo, ctx.Faction.Id, Pulsar4X.Api.DepositLayer.Crust, ctx.Game)
                                && !ctx.Db.CoolingDown("survey:" + b.Id, ctx.Now))
                    .OrderBy(b => AiGeography.Distance(ship, b))
                    .ThenBy(b => b.Id)
                    .FirstOrDefault();
                if (body == null)
                {
                    ctx.Note("explored", "every body in the system is surveyed", ship.Id);
                    continue;
                }
                targeted.Add(body.Id);
                var result = ctx.Issue(ship, new GeoSurveyCommand(ship.Id, body.Id), $"survey {body.GetDefaultName()}", key: "survey:" + ship.Id + ":" + body.Id);
                if (result?.Accepted == false)
                    ctx.Db.CoolDown("survey:" + body.Id, ctx.Now, FactionAiSettings.RefusalCooldownDays);
            }
            if (!any)
                OrderShip(ctx, AiShipRole.Surveyor, "no survey ship");
        }

        /// <summary>Queue one ship of <paramref name="role"/> at an own yard that can build it (real materials, the player's job).</summary>
        internal static void OrderShip(FactionAiContext ctx, AiShipRole role, string why)
        {
            if (ctx.SurviveActive || ctx.Situation.RunwayWithoutLabs < ctx.Profile.BuildRunwayMonths)
                return;
            var design = FactionAi.ShipDesigns.DesignFor(ctx.Game, ctx.Faction, role);
            if (design == null)
            {
                ctx.Note("no design", $"{why}: no {role} design held or in the catalog");
                return;
            }
            foreach (var cs in ctx.Situation.Colonies)
            {
                if (FactionAiTools.LineFor(cs.Colony, design) is not { } line)
                    continue;
                if (cs.Colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)
                    && industry.ProductionLines.Values.Any(l => l.Jobs.Any(j => j.ItemGuid == design.UniqueID)))
                    return; // already building one
                ctx.Issue(cs.Colony, new QueueIndustryJobCommand(cs.Colony.Id, line, design.UniqueID, 1, false, false),
                    $"{why}: build a {design.Name}", key: "ship:" + role + ":" + cs.Colony.Id);
                return;
            }
            ctx.Note("no yard", $"{why}: no own yard can build a {design.Name}");
        }
    }

    /// <summary>
    /// Expand (proposal 5.5, Q4): found a colony on the nearest body the faction has surface-surveyed and has no colony on,
    /// at the profile's pace (blocs: not before year 5, then one a decade). <see cref="CreateColonyCommand"/> on the faction.
    /// </summary>
    internal sealed class ExpandPlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Expand;

        public double Urgency(FactionAiContext ctx) => Due(ctx) ? 1 : 0;

        internal static bool Due(FactionAiContext ctx)
            => ctx.Situation.DaysSinceStart >= ctx.Profile.ExpandNotBeforeDays
               && (ctx.Db.LastExpand is not DateTime last || (ctx.Now - last).TotalDays >= ctx.Profile.ExpandEveryDays);

        public void Plan(FactionAiContext ctx)
        {
            if (!Due(ctx))
                return;
            if (ctx.SurviveActive || ctx.Situation.RunwayWithoutLabs < ctx.Profile.BuildRunwayMonths)
            {
                ctx.Note("wait", "no colony while the money or the food is short");
                return;
            }
            var homeColony = ctx.Situation.Colonies.FirstOrDefault()?.Colony;
            var home = homeColony != null && homeColony.TryGetDataBlob<ColonyInfoDB>(out var homeInfo) ? homeInfo.PlanetEntity : null;
            var owned = new HashSet<int>(ctx.Situation.Colonies.Select(c => (c.Colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity?.Id ?? -1));
            var known = new HashSet<string>(ctx.Info.KnownSystems, StringComparer.Ordinal);
            var body = ctx.Game.Systems
                .Where(s => known.Contains(s.ID))
                .OrderBy(s => s.ID, StringComparer.Ordinal)
                .SelectMany(AiGeography.Bodies)
                .Where(b => !owned.Contains(b.Id) && GeoSurveyLevels.CanFoundColony(b, ctx.Faction.Id) && !ctx.Db.CoolingDown("colony:" + b.Id, ctx.Now))
                .OrderBy(b => home != null ? AiGeography.Distance(home, b) : 0)
                .ThenBy(b => b.Id)
                .FirstOrDefault();
            if (body == null)
            {
                ctx.Note("nowhere", "no surveyed body to settle");
                return;
            }
            var result = ctx.Issue(ctx.Faction, new CreateColonyCommand(ctx.Faction.Id, body.Id), $"settle {body.GetDefaultName()}", key: "colony:" + body.Id);
            if (result?.Accepted == true)
                ctx.Db.LastExpand = ctx.Now;
        }
    }

    /// <summary>
    /// Defend, defence only (Q11): hostile ships in a system with an own colony send the faction's idle, armed, captained
    /// ships to that colony's body. It never changes a stance and never goes to a foreign colony.
    /// </summary>
    internal sealed class DefendPlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Defend;

        public double Urgency(FactionAiContext ctx) => ctx.Situation.Threats.Count > 0 ? 1 : 0;

        public void Plan(FactionAiContext ctx)
        {
            if (ctx.Situation.Threats.Count == 0)
                return;
            foreach (var threat in ctx.Situation.Threats)
            {
                string systemId = threat.Manager?.ManagerID ?? "";
                var colony = ctx.Situation.Colonies
                    .Select(c => c.Colony)
                    .Where(c => c.Manager?.ManagerID == systemId)
                    .OrderBy(c => AiGeography.Distance(c, threat))
                    .ThenBy(c => c.Id)
                    .FirstOrDefault();
                if (colony == null || (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity is not { } body)
                    continue;
                var guard = ctx.Situation.Ships
                    .Where(s => s.Manager?.ManagerID == systemId && AiGeography.HasWeapons(s) && AiGeography.Captained(s) && FactionAiTools.IsIdle(s))
                    .OrderBy(s => AiGeography.Distance(s, body))
                    .ThenBy(s => s.Id)
                    .FirstOrDefault();
                if (guard == null)
                {
                    ctx.Note("threat", $"hostile {threat.GetDefaultName()} near {colony.GetDefaultName()}: no armed ship free; planetary defence only", threat.Id);
                    continue;
                }
                ctx.Issue(guard, new MoveToBodyCommand(guard.Id, body.Id), $"guard {colony.GetDefaultName()} against {threat.GetDefaultName()}",
                    key: "guard:" + guard.Id + ":" + body.Id);
            }
        }
    }

    /// <summary>Raid (pirates only, Q11): idle pirate ships go to a seeded pick among the busiest foreign colonies in their system.</summary>
    internal sealed class RaidPlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Raid;

        public double Urgency(FactionAiContext ctx) => ctx.Situation.Ships.Any(FactionAiTools.IsIdle) ? 1 : 0;

        public void Plan(FactionAiContext ctx)
        {
            foreach (var ship in ctx.Situation.Ships.Where(s => AiGeography.Captained(s) && FactionAiTools.IsIdle(s)))
            {
                if (ship.Manager is not StarSystem system || ctx.CommandsLeft <= 0)
                    continue;
                var targets = system.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
                    .Where(c => c.FactionOwnerID != ctx.Faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity is { IsValid: true })
                    .OrderByDescending(ColonyNeeds.People)
                    .ThenBy(c => c.Id)
                    .Take(3)
                    .ToList();
                if (targets.Count == 0)
                {
                    ctx.Note("no prey", "no foreign colony in the system", ship.Id);
                    continue;
                }
                var target = targets[ctx.Random.Next(targets.Count)];
                if (!target.TryGetDataBlob<ColonyInfoDB>(out var targetColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                var body = targetColonyInfoDB.PlanetEntity!;
                ctx.Issue(ship, new MoveToBodyCommand(ship.Id, body.Id), $"raid near {target.GetDefaultName()}", key: "raid:" + ship.Id + ":" + body.Id + ":" + ctx.Db.Passes);
            }
        }
    }
}

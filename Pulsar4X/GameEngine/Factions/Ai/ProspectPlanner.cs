using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Prospect: the faction builds up to a belt miner and keeps it working the asteroid belt. In order, each step only once the one
    /// before is done:
    /// <list type="number">
    /// <item><description>No yard can build a belt miner: the Economy goal puts up a shipyard (<see cref="NeedsYard"/>).</description></item>
    /// <item><description>No belt miner: one is ordered at an own yard, from the design source (<see cref="AiShipRole.BeltMiner"/>:
    /// a passive sensor such as the S50 and an asteroid miner).</description></item>
    /// <item><description>An idle miner prospects the nearest belt body not worked lately, one stint of <see cref="StintDays"/> at a time,
    /// so over the years it works its way round the belt.</description></item>
    /// <item><description>When an odd rock our own sensors have been tracking (a doom asteroid we have detected and nobody has made
    /// public) comes back up into the belt on its confirming pass (<see cref="DoomAsteroidComms.PublicSightingFrom"/>), the miner
    /// goes to take a close look at it. Its passive sensor's sighting there is what makes the rock public
    /// (<see cref="DoomAsteroidComms.CheckBeltSighting"/>).</description></item>
    /// </list>
    /// A reaction-drive miner (no warp drive: the Early Tech start's Lunar Prospector) works differently. Its rockets have fuel for a
    /// couple of interplanetary legs and a transfer takes over a year, so it does no belt stints. Once our own sensors track an odd
    /// rock (<see cref="OddRock"/> with <c>early</c>) it climbs from its moon to the planet, since a reaction-drive transfer from a moon
    /// to the Sun's bodies is not planned (<see cref="MoonsPlanet"/>). It waits there until a transfer sent now would reach the rock on
    /// its confirming pass (<see cref="ArrivesOnTheConfirmingPass"/>), then goes. The rock has no gravity well to stop in, so the trip
    /// ends in a flyby, and its S50 sighting on the way past is what makes the rock public.
    /// </summary>
    internal sealed class ProspectPlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Prospect;

        /// <summary>The main belt, distance from the star, AU.</summary>
        public const double BeltInnerAU = 2.1;
        public const double BeltOuterAU = 3.3;

        /// <summary>Days a miner stays at a belt body before it moves on.</summary>
        public const double StintDays = 180;

        /// <summary>A miner this close to the rock is already looking at it, m.</summary>
        public const double CloseLookM = 1e9;

        const double MetresPerAU = 1.495978707e11;

        /// <summary>The belt is never worked out.</summary>
        public double Urgency(FactionAiContext ctx) => 1;

        public double Readiness(FactionAiContext ctx)
        {
            var miners = Miners(ctx).ToList();
            if (miners.Count == 0)
                return ExplorePlanner.OrderReadiness(ctx, AiShipRole.BeltMiner);
            var idle = miners.Where(FactionAiTools.IsIdle).ToList();
            if (idle.Count == 0)
                return FactionAiSettings.InTheWay;
            return idle.Any(ship => HasWork(ctx, ship)) ? FactionAiSettings.CanFinish : FactionAiSettings.NothingYet;
        }

        /// <summary>An idle miner has somewhere to go: an odd rock to look at, or the next belt body once its stint is over.</summary>
        static bool HasWork(FactionAiContext ctx, Entity ship)
        {
            bool warp = ship.HasDataBlob<WarpAbilityDB>();
            return (warp && !ctx.Db.CoolingDown("stint:" + ship.Id, ctx.Now))
                || (ship.Manager is StarSystem system && OddRock(ctx, system, early: !warp) != null);
        }

        /// <summary>The faction's captained belt miners.</summary>
        internal static IEnumerable<Entity> Miners(FactionAiContext ctx)
            => ctx.Situation.Ships.Where(s => IsBeltMiner(s) && AiGeography.Captained(s));

        /// <summary>The ship carries a passive sensor and an asteroid miner (<see cref="CatalogShipDesignSource.IsBeltMiner"/>).</summary>
        internal static bool IsBeltMiner(Entity ship)
            => ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
               && CatalogShipDesignSource.IsBeltMiner(parts.AllComponents.Values.Where(p => p.Design != null).Select(p => p.Design));

        /// <summary>
        /// True when the faction has a belt miner design (held or from the catalog) but none of its colonies has a line that can build it:
        /// the Economy goal then puts up a shipyard.
        /// </summary>
        internal static bool NeedsYard(FactionAiContext ctx)
        {
            if (Miners(ctx).Any())
                return false;
            var design = FactionAi.ShipDesigns.DesignFor(ctx.Game, ctx.Faction, AiShipRole.BeltMiner);
            return design != null && !ctx.Situation.Colonies.Any(c => FactionAiTools.LineFor(c.Colony, design) != null);
        }

        public void Plan(FactionAiContext ctx)
        {
            var miners = Miners(ctx).ToList();
            if (miners.Count == 0)
            {
                if (NeedsYard(ctx))
                    ctx.Note("wait", "no yard can build a belt miner: a shipyard first");
                else
                    ExplorePlanner.OrderShip(ctx, AiShipRole.BeltMiner, "no belt miner");
                return;
            }

            var targeted = new HashSet<int>();
            foreach (var ship in miners)
            {
                if (ctx.CommandsLeft <= 0)
                    break;
                if (!FactionAiTools.IsIdle(ship) || ship.Manager is not StarSystem system)
                    continue;

                bool warp = ship.HasDataBlob<WarpAbilityDB>();
                if (OddRock(ctx, system, early: !warp) is { } rock)
                {
                    if (AiGeography.Distance(ship, rock) <= CloseLookM)
                        continue;
                    string name = rock.GetName(ctx.Faction.Id);
                    if (warp)
                        ctx.Issue(ship, new MoveToBodyCommand(ship.Id, rock.Id),
                            $"a close look at {name}, the odd rock our sensors track, back in the belt",
                            key: "look:" + ship.Id + ":" + rock.Id);
                    else if (MoonsPlanet(ship) is { } planet)
                        ctx.Issue(ship, new MoveToBodyCommand(ship.Id, planet.Id),
                            $"out to {planet.GetDefaultName()} orbit, the first leg towards {name}, the odd rock our sensors track",
                            key: "climb:" + ship.Id + ":" + planet.Id);
                    else if (ArrivesOnTheConfirmingPass(ship, rock, ctx.Now))
                        ctx.Issue(ship, new MoveToBodyCommand(ship.Id, rock.Id),
                            $"out to meet {name}, the odd rock our sensors track, on its confirming pass",
                            key: "meet:" + ship.Id + ":" + rock.Id);
                    continue;
                }

                // A reaction-drive miner keeps its fuel for the odd rock: no belt stints.
                if (!warp)
                    continue;

                if (ctx.Db.CoolingDown("stint:" + ship.Id, ctx.Now))
                    continue;
                var body = BeltBodies(system)
                    .Where(b => !targeted.Contains(b.Id) && !ctx.Db.CoolingDown("prospected:" + b.Id, ctx.Now)
                                && !GoalMemory.Avoids(ship, b.Id, ctx.Now))
                    .OrderBy(b => AiGeography.Distance(ship, b) / FactionMemory.Appeal(ctx, b))
                    .ThenBy(b => b.Id)
                    .FirstOrDefault();
                if (body == null)
                {
                    ctx.Note("prospected", "every belt body has been worked lately", ship.Id);
                    continue;
                }
                targeted.Add(body.Id);
                var result = ctx.Issue(ship, new MoveToBodyCommand(ship.Id, body.Id), $"prospect {body.GetDefaultName()}",
                    key: "prospect:" + ship.Id + ":" + body.Id);
                if (result?.Accepted == true)
                {
                    ctx.Db.CoolDown("stint:" + ship.Id, ctx.Now, StintDays);
                    ctx.Db.CoolDown("prospected:" + body.Id, ctx.Now, StintDays * 4);
                }
            }
        }

        /// <summary>
        /// A doom asteroid our own sensors have picked up that nobody has made public yet, back in the belt on its confirming pass
        /// (from <see cref="DoomAsteroidComms.PublicSightingFrom"/>), or null. <paramref name="early"/> (a reaction-drive miner): any
        /// time from our first sighting, wherever it is, so the miner can be alongside it before the pass.
        /// </summary>
        internal static Entity? OddRock(FactionAiContext ctx, StarSystem system, bool early = false)
            => system.GetAllDataBlobsOfType<DoomsdayAsteroidDB>()
                .Where(d => d.IsThreat && d.LateDiscoveryBy == null && d.DetectedBy.ContainsKey(ctx.Faction.Id)
                            && (early || ctx.Now >= DoomAsteroidComms.PublicSightingFrom(d))
                            && d.OwningEntity is { IsValid: true } e && !e.HasDataBlob<DoomFragmentDB>()
                            && (early || SunDistanceAU(e) >= BeltInnerAU))
                .Select(d => d.OwningEntity!)
                .OrderBy(e => e.Id)
                .FirstOrDefault();

        /// <summary>
        /// True when the transfer <paramref name="ship"/> would fly to <paramref name="rock"/> if sent now is possible and arrives on the
        /// rock's confirming pass: from <see cref="DoomAsteroidComms.PublicSightingFrom"/> and before the late-discovery fallback
        /// (<see cref="DoomAsteroidComms.LateDiscoveryYears"/> before the impact). The rock has no gravity well to stop in, so the
        /// transfer ends in a flyby; timed like this, the flyby is the close look. From Earth orbit a transfer that arrives in that
        /// window turns up about three years before it opens, and again each launch window after.
        /// </summary>
        internal static bool ArrivesOnTheConfirmingPass(Entity ship, Entity rock, DateTime now)
        {
            if (!rock.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
            var trip = MovePlanner.Select(MovePlanner.Evaluate(ship, rock, now));
            if (!trip.Feasible || !double.IsFinite(trip.EtaSeconds) || trip.EtaSeconds > (doom.PredictedImpactDate - now).TotalSeconds)
                return false;
            var arrival = now.AddSeconds(trip.EtaSeconds);
            return arrival >= DoomAsteroidComms.PublicSightingFrom(doom)
                   && arrival < doom.PredictedImpactDate.AddDays(-365.25 * DoomAsteroidComms.LateDiscoveryYears);
        }

        /// <summary>
        /// The planet whose moon <paramref name="ship"/> is at (Earth, for a ship round Luna), or null when the ship's parent goes
        /// round the star itself.
        /// </summary>
        internal static Entity? MoonsPlanet(Entity ship)
        {
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var body = positionDB.Parent;
            var planet = body != null && body.TryGetDataBlob<PositionDB>(out var bodyPosition) ? bodyPosition.Parent : null;
            return planet != null && !planet.HasDataBlob<StarInfoDB>() ? planet : null;
        }

        /// <summary>The system's asteroids and dwarf planets in the main belt now, in id order (doom rocks left out).</summary>
        internal static IEnumerable<Entity> BeltBodies(StarSystem system)
            => AiGeography.Bodies(system).Where(b =>
                b.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.BodyType is BodyType.Asteroid or BodyType.DwarfPlanet
                && !b.HasDataBlob<DoomsdayAsteroidDB>()
                && SunDistanceAU(b) is >= BeltInnerAU and <= BeltOuterAU);

        /// <summary>Distance from the system's first star, AU; <see cref="double.MaxValue"/> without one.</summary>
        internal static double SunDistanceAU(Entity entity)
        {
            var star = entity.Manager?.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(s => s.Id).FirstOrDefault();
            return star == null ? double.MaxValue : AiGeography.Distance(entity, star) / MetresPerAU;
        }
    }
}

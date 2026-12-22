using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;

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

        public double Urgency(FactionAiContext ctx)
        {
            var miners = Miners(ctx).ToList();
            if (miners.Count == 0)
                return 0.6;
            return miners.Any(FactionAiTools.IsIdle) ? 1 : 0;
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

                if (OddRock(ctx, system) is { } rock)
                {
                    if (AiGeography.Distance(ship, rock) > CloseLookM)
                        ctx.Issue(ship, new MoveToBodyCommand(ship.Id, rock.Id),
                            $"a close look at {rock.GetName(ctx.Faction.Id)}, the odd rock our sensors track, back in the belt",
                            key: "look:" + ship.Id + ":" + rock.Id);
                    continue;
                }

                if (ctx.Db.CoolingDown("stint:" + ship.Id, ctx.Now))
                    continue;
                var body = BeltBodies(system)
                    .Where(b => !targeted.Contains(b.Id) && !ctx.Db.CoolingDown("prospected:" + b.Id, ctx.Now))
                    .OrderBy(b => AiGeography.Distance(ship, b))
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
        /// (from <see cref="DoomAsteroidComms.PublicSightingFrom"/>), or null.
        /// </summary>
        internal static Entity? OddRock(FactionAiContext ctx, StarSystem system)
            => system.GetAllDataBlobsOfType<DoomsdayAsteroidDB>()
                .Where(d => d.IsThreat && d.LateDiscoveryBy == null && d.DetectedBy.ContainsKey(ctx.Faction.Id)
                            && ctx.Now >= DoomAsteroidComms.PublicSightingFrom(d)
                            && d.OwningEntity is { IsValid: true } e && !e.HasDataBlob<DoomFragmentDB>()
                            && SunDistanceAU(e) >= BeltInnerAU)
                .Select(d => d.OwningEntity!)
                .OrderBy(e => e.Id)
                .FirstOrDefault();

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

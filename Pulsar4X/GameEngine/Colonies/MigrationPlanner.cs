using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// One species leaving one colony, with the fleet that will carry it.
    /// </summary>
    public sealed class MigrationMove
    {
        public Entity Fleet = null!;
        public Entity Origin = null!;
        public Entity Destination = null!;
        public int SpeciesId;
        public long Travelling;
    }

    /// <summary>
    /// One relocation: people of this species waiting at <see cref="Origin"/> to move to <see cref="Destination"/>,
    /// which has agreed to take them. <see cref="Pulsar4X.Logistics.MigrationBook"/> writes it into the origin's
    /// <see cref="ColonyMigrationDB"/>, where the Passengers goal finds it.
    /// </summary>
    public sealed class MigrationOffer
    {
        public Entity Origin = null!;
        public Entity Destination = null!;
        public int SpeciesId;
        /// <summary>People leaving because the origin does not fit them (overcrowded, unhappy or starving).</summary>
        public long Leaving;
        /// <summary>People leaving for the destination's better wages and open jobs, including those already waiting.</summary>
        public long Voluntary;
        /// <summary>People the destination will take (<see cref="Leaving"/> plus <see cref="Voluntary"/>), already reduced by the room it promised away.</summary>
        public long Accepted;
    }

    /// <summary>
    /// Automatic colonist migration between colonies that may trade: the same faction, or another
    /// faction with mutual <see cref="FactionStanceRules.CanTrade"/> grants. No offer, no request,
    /// no UI: every colony works out for itself who would leave and where they would go, and the
    /// ships in the same system with spare passenger berths move them.
    ///
    /// Willingness, the only thing this reads:
    ///   A species leaves a colony when its own support is short,
    ///   <see cref="PopulationProcessor"/>'s number, support divided by colony cost and by how many
    ///   species live there. A colony supports nobody of that species when its colony cost is
    ///   negative, <see cref="SpeciesDBExtensions.UNSURVIVABLE_COST"/>.
    ///   It attracts that species when it has room left, <see cref="PassengerAdapter.Room"/>,
    ///   which is the same support number capped by <see cref="ColonyLifeSupportDB.MaxPopulation"/>.
    ///   The most crowded colony is the origin; the roomiest colony in the same system is the
    ///   destination. Ties break by entity id, so a game that repeats gives the same answer.
    ///
    /// Availability, which is checked after willingness and never changes it:
    ///   a ship of the same faction, in the same system, with a passenger store and spare berths.
    ///   It is loaded with <see cref="GoalType.LoadGoods"/> and flown with
    ///   <see cref="GoalType.MoveGoods"/> to unload, both reused, so the people are taken off the
    ///   colony by the transfer escrow and put back by the destination's people on arrival.
    ///
    /// The planner only reads. It builds no actions and changes nobody.
    ///
    /// The live path is <see cref="Offers"/>: <see cref="Pulsar4X.Logistics.MigrationBook"/> writes it into each
    /// colony's passenger ledger once a day, and ships on the Passengers goal carry the people. It also counts
    /// voluntary migrants drawn by higher wages and open jobs. <see cref="Plan"/> is the older ship-claiming pass.
    /// </summary>
    public static class MigrationPlanner
    {
        /// <summary>Room in a colony that counts as full. Smaller gaps do not move people.</summary>
        public const long MinimumRoom = 1;

        public static List<MigrationMove> Plan(EntityManager manager)
        {
            var moves = new List<MigrationMove>();
            var colonies = manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>();
            if (colonies.Count < 2)
                return moves;

            var claimable = ClaimableShips(manager);
            var spokenFor = new List<Entity>();

            foreach (var origin in colonies.OrderBy(c => c.Id))
            {
                var outbound = SpeciesServed(origin);
                foreach (var (speciesId, crowded) in outbound.OrderBy(pair => pair.Key))
                {
                    if (crowded <= 0)
                        continue;

                    Entity? destination = null;
                    long bestRoom = MinimumRoom - 1;
                    int bestBand = int.MinValue;
                    foreach (var candidate in colonies)
                    {
                        if (candidate.Id == origin.Id || !CanRelocateBetween(origin, candidate))
                            continue;
                        if (candidate.Manager != origin.Manager)
                            continue;

                        long room = Room(candidate, speciesId);
                        if (room < MinimumRoom)
                            continue;
                        // Multi-faction phase 7a: destinations rank by satisfaction (10-point bands, starving last), then room.
                        int band = Band(candidate);
                        if (destination == null || band > bestBand
                            || (band == bestBand && (room > bestRoom || (room == bestRoom && candidate.Id < destination.Id))))
                        {
                            destination = candidate;
                            bestRoom = room;
                            bestBand = band;
                        }
                    }
                    if (destination == null)
                        continue;
                    if (!claimable.TryGetValue(origin.FactionOwnerID, out var ships))
                        continue;

                    // One fleet takes one load this pass.
                    Entity? fleet = null;
                    foreach (var candidate in ships)
                    {
                        if (candidate.Manager != origin.Manager || spokenFor.Contains(candidate))
                            continue;
                        if (FleetHasPassengerRoom(candidate))
                        {
                            fleet = candidate;
                            spokenFor.Add(candidate);
                            break;
                        }
                    }
                    if (fleet == null)
                        continue;

                    long travelling = Math.Min(bestRoom, Math.Min(crowded, Berths(fleet)));
                    if (travelling < MinimumRoom)
                        continue;

                    moves.Add(new MigrationMove
                    {
                        Fleet = fleet,
                        Origin = origin,
                        Destination = destination,
                        SpeciesId = speciesId,
                        Travelling = travelling,
                    });
                }
            }

            return moves;
        }

        /// <summary>
        /// Who wants to move this pass, for every colony in the manager. Two reasons to leave:
        ///
        /// Pushed: people of a species who do not fit their colony (<see cref="Crowded"/>: over support, unhappy or
        /// starving) all go to one destination, the best satisfaction band and then the most room.
        ///
        /// Voluntary (frontier wages): a colony whose migration pull (<see cref="ColonyNeeds.MigrationPull"/>, which
        /// carries the wage level) is higher than the origin's, and that has open jobs (<see cref="OpenJobs"/>) and
        /// room, draws a daily batch of the origin's civilians: <see cref="VoluntaryDailyShare"/> of them times the
        /// pull gain (0.5 for 200 % against 100 %). The batch adds to the people already waiting (read from the
        /// origin's <see cref="ColonyMigrationDB"/>) and stops at the destination's open jobs and room. With
        /// <paramref name="accrueVoluntary"/> false (a refresh between days) the batch is added only to a route with
        /// nobody voluntary waiting yet. With equal
        /// pull nobody signs up, so a comfortable colony does not empty out.
        ///
        /// Same system and trade-eligible factions only. No Logistics Office is needed at either end. The numbers
        /// already account for the room and jobs promised to earlier origins, so two origins cannot both claim the
        /// last bed. Read-only: <see cref="Pulsar4X.Logistics.MigrationBook"/> writes the ledgers.
        /// </summary>
        public static List<MigrationOffer> Offers(EntityManager manager, bool accrueVoluntary = true)
        {
            var offers = new List<MigrationOffer>();
            var colonies = manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>().OrderBy(c => c.Id).ToList();
            if (colonies.Count < 2)
                return offers;

            // Room already promised to another origin, per colony and species, and jobs promised per colony.
            var promised = new Dictionary<(int Colony, int Species), long>();
            var jobsPromised = new Dictionary<int, long>();

            foreach (var origin in colonies)
            {
                if (!origin.TryGetDataBlob<ColonyInfoDB>(out var originInfo))
                    continue;
                long total = NavalAcademyCourse.PopulationOf(originInfo);
                long civilians = Workforce.Civilians(origin);
                double originPull = ColonyNeeds.MigrationPull(origin);

                foreach (var (speciesId, crowded) in SpeciesServed(origin).OrderBy(pair => pair.Key))
                {
                    // Pushed: everyone who does not fit goes to the one best destination.
                    if (crowded >= MinimumRoom)
                    {
                        Entity? destination = null;
                        long bestRoom = MinimumRoom - 1;
                        int bestBand = int.MinValue;
                        foreach (var candidate in colonies)
                        {
                            long room = RoomLeft(origin, candidate, speciesId, promised);
                            if (room < MinimumRoom)
                                continue;
                            int band = Band(candidate);
                            if (destination == null || band > bestBand
                                || (band == bestBand && room > bestRoom))
                            {
                                destination = candidate;
                                bestRoom = room;
                                bestBand = band;
                            }
                        }
                        if (destination != null)
                        {
                            long leaving = Math.Min(crowded, bestRoom);
                            Promise(promised, destination.Id, speciesId, leaving);
                            Add(offers, origin, destination, speciesId).Leaving += leaving;
                        }
                        // People who do not fit are not also counted as wanting better wages.
                        continue;
                    }

                    // Voluntary: civilians of this species, in proportion to the colony's mix.
                    originInfo.Population.TryGetValue(speciesId, out var people);
                    long pool = total > 0 ? (long)Math.Floor((double)civilians * people / total) : 0;
                    foreach (var candidate in colonies)
                    {
                        if (pool < MinimumRoom)
                            break;
                        double gain = PullGain(originPull, candidate);
                        if (gain <= 0)
                            continue;
                        long jobs = OpenJobs(candidate) - (jobsPromised.TryGetValue(candidate.Id, out var hired) ? hired : 0);
                        long room = Math.Min(jobs, RoomLeft(origin, candidate, speciesId, promised));
                        if (room < MinimumRoom)
                            continue;

                        long batch = Math.Max(MinimumRoom, (long)Math.Floor(pool * VoluntaryDailyShare * Math.Min(1.0, gain)));
                        long already = VoluntaryWaiting(origin, candidate.Id, speciesId);
                        // Between daily passes only a route with nobody voluntary waiting gets its first batch.
                        if (!accrueVoluntary && already > 0)
                            batch = 0;
                        long waiting = Math.Min(room, Math.Min(pool, already + batch));
                        Promise(promised, candidate.Id, speciesId, waiting);
                        jobsPromised[candidate.Id] = (jobsPromised.TryGetValue(candidate.Id, out var before) ? before : 0) + waiting;
                        Add(offers, origin, candidate, speciesId).Voluntary += waiting;
                        pool -= waiting;
                    }
                }
            }

            foreach (var offer in offers)
                offer.Accepted = offer.Leaving + offer.Voluntary;
            return offers;
        }

        /// <summary>Share of an origin's civilians a day that sign up for a colony offering one whole level more pull.</summary>
        public const double VoluntaryDailyShare = 0.01;

        /// <summary>How much more a destination pulls than the origin: its pull over the origin's, less 1; 0 when it pulls no more.</summary>
        public static double PullGain(double originPull, Entity destination)
        {
            if (originPull <= 0)
                return 0;
            return Math.Max(0, ColonyNeeds.MigrationPull(destination) / originPull - 1);
        }

        /// <summary>
        /// Jobs a colony would fill with newcomers: its wanted staff (<see cref="ColonyWorkforceDB.Target"/>, else
        /// Required) less contract staff and less everyone already living there, who would be hired first. 0 with no
        /// workforce record.
        /// </summary>
        public static long OpenJobs(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyWorkforceDB>(out var db))
                return 0;
            long wanted = Math.Max(0, db.Target ?? db.Required);
            return Math.Max(0, wanted - db.CommuterTotal - Workforce.PopulationOf(colony));
        }

        /// <summary>Voluntary migrants already waiting at <paramref name="origin"/> for this destination and species.</summary>
        static long VoluntaryWaiting(Entity origin, int destinationId, int speciesId)
        {
            if (!origin.TryGetDataBlob<ColonyMigrationDB>(out var ledger))
                return 0;
            foreach (var row in ledger.Waiting)
            {
                if (row.DestinationId == destinationId && row.SpeciesId == speciesId)
                    return row.Voluntary;
            }
            return 0;
        }

        /// <summary>
        /// Room a candidate destination still has for this species, after earlier promises. 0 for the origin itself,
        /// a colony the origin may not send people to, another system, or a colony whose own people of that species
        /// do not fit there.
        /// </summary>
        static long RoomLeft(Entity origin, Entity candidate, int speciesId, Dictionary<(int Colony, int Species), long> promised)
        {
            if (candidate.Id == origin.Id || candidate.Manager != origin.Manager)
                return 0;
            if (!CanRelocateBetween(origin, candidate))
                return 0;
            if (Crowded(candidate, speciesId) > 0)
                return 0;
            long taken = promised.TryGetValue((candidate.Id, speciesId), out var used) ? used : 0;
            return Math.Max(0, Room(candidate, speciesId) - taken);
        }

        static void Promise(Dictionary<(int Colony, int Species), long> promised, int colonyId, int speciesId, long count)
        {
            var key = (colonyId, speciesId);
            promised[key] = (promised.TryGetValue(key, out var already) ? already : 0) + count;
        }

        static MigrationOffer Add(List<MigrationOffer> offers, Entity origin, Entity destination, int speciesId)
        {
            foreach (var offer in offers)
            {
                if (offer.Origin.Id == origin.Id && offer.Destination.Id == destination.Id && offer.SpeciesId == speciesId)
                    return offer;
            }
            var added = new MigrationOffer { Origin = origin, Destination = destination, SpeciesId = speciesId };
            offers.Add(added);
            return added;
        }

        /// <summary>
        /// Support for this species at this colony, the same shape <see cref="PopulationProcessor"/>
        /// uses to decide who dies. Zero means the colony supports none of that species and anyone
        /// there wants to leave.
        /// </summary>
        /// <summary>Satisfaction band for ranking destinations; a colony in shortage ranks last.</summary>
        internal static int Band(Entity colony)
            => ColonyNeeds.GrowthStopped(colony) ? -1 : (int)Math.Floor(ColonyNeeds.Satisfaction(colony) * ColonyNeeds.MigrationPull(colony) / 10);

        public static long Support(Entity colony, Entity species)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)
                || !colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return 0;
            if (!species.TryGetDataBlob<SpeciesDB>(out var speciesDb))
                return 0;
            if (info.PlanetEntity == null)
                return 0;

            double colonyCost = ColonyCostOrComfortable(speciesDb, info.PlanetEntity);
            // Unsurvivable. Nobody of this species can stay, and nobody can arrive.
            if (colonyCost < SpeciesDBExtensions.NO_COST)
                return 0;
            // A comfortable world (cost 0) is rated at its infrastructure, the same way a cost of 1 is.
            // Population growth on a cost of 0 is uncapped. Migration will not pack past the rating.
            if (colonyCost <= SpeciesDBExtensions.NO_COST)
                colonyCost = 1;

            long supportValue = instances.GetPopulationSupportValue(info.PlanetEntity);
            int sharing = SharingSpecies(colony, info, species, colonyCost);
            if (sharing == 0)
                return 0;

            double supported = (double)supportValue / sharing / colonyCost;
            if (supported <= 0)
                return 0;
            return (long)supported;
        }

        /// <summary>
        /// Colony cost, or <see cref="SpeciesDBExtensions.NO_COST"/> when the body is missing the
        /// blobs that cost needs. A test colony and an unfinished body are treated as comfortable
        /// rather than throwing out of the market pass.
        /// </summary>
        static double ColonyCostOrComfortable(SpeciesDB species, Entity planet)
        {
            if (planet == null || !planet.HasDataBlob<SystemBodyInfoDB>() || !planet.HasDataBlob<OrbitDB>())
                return SpeciesDBExtensions.NO_COST;
            return species.ColonyCost(planet);
        }

        /// <summary>
        /// Species who share the infrastructure rating, including a comfortable species (cost 0).
        /// The species being asked about counts even when it does not live here yet, so an empty
        /// colony still has room for the people who are coming.
        /// </summary>
        static int SharingSpecies(Entity colony, ColonyInfoDB info, Entity asked, double askedCost)
        {
            int sharing = 0;
            bool countedAsked = false;
            foreach (var (otherId, count) in info.Population)
            {
                if (count <= 0)
                    continue;
                if (!colony.Manager.TryGetGlobalEntityById(otherId, out var other))
                    continue;
                if (!other.TryGetDataBlob<SpeciesDB>(out var otherDb))
                    continue;
                double cost = ColonyCostOrComfortable(otherDb, info.PlanetEntity);
                if (cost < SpeciesDBExtensions.NO_COST)
                    continue;
                sharing++;
                if (otherId == asked.Id)
                    countedAsked = true;
            }
            if (!countedAsked && askedCost >= SpeciesDBExtensions.NO_COST)
                sharing++;
            return sharing;
        }

        /// <summary>
        /// People of one species who do not fit their colony's support. Zero when they do.
        /// </summary>
        public static long Crowded(Entity colony, int speciesId, bool includeLeaving = true)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return 0;
            if (!info.Population.TryGetValue(speciesId, out var people))
                return 0;
            if (!colony.Manager.TryGetGlobalEntityById(speciesId, out var species))
                return 0;

            long supported = Support(colony, species);
            if (supported <= 0)
                return people;
            long excess = Math.Max(0, people - supported);
            // Multi-faction phase 7a: a starving (day 30 on) or unhappy (< 30) colony counts as crowded by the leavers.
            if (includeLeaving)
            {
                long total = NavalAcademyCourse.PopulationOf(info);
                long leaving = total > 0 ? (long)Math.Floor((double)ColonyNeeds.Leaving(colony) * people / total) : 0;
                excess = Math.Max(excess, leaving);
            }
            return excess;
        }

        /// <summary>
        /// Room for one species at a colony: its capacity with the people it already has and the
        /// people on their way to it taken out. The same number <see cref="PassengerAdapter"/> uses.
        /// </summary>

        /// <summary>Same faction, or mutual trade grants between the two colony owners.</summary>
        static bool CanRelocateBetween(Entity origin, Entity candidate)
        {
            if (origin == null || candidate == null)
                return false;
            if (origin.FactionOwnerID == candidate.FactionOwnerID)
                return true;
            var game = origin.Manager?.Game ?? candidate.Manager?.Game;
            return game != null && FactionStanceRules.CanTrade(game, origin.FactionOwnerID, candidate.FactionOwnerID);
        }

        public static long Room(Entity colony, int speciesId)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return 0;
            if (!colony.Manager.TryGetGlobalEntityById(speciesId, out var species))
                return 0;

            info.Population.TryGetValue(speciesId, out var people);
            long capacity = Capacity(colony, species);
            // Nobody moves into a colony that supports none of that species.
            if (capacity <= 0)
                return 0;
            long room = capacity - people;
            return room > 0 ? room : 0;
        }

        /// <summary>
        /// How many of this species a colony can hold: its support, capped by the life support
        /// ceiling when a colony has one and no other species is counted against it.
        /// </summary>
        public static long Capacity(Entity colony, Entity species)
        {
            long supported = Support(colony, species);
            if (colony.TryGetDataBlob<ColonyLifeSupportDB>(out var lifeSupport)
                && lifeSupport.MaxPopulation > 0
                && lifeSupport.MaxPopulation < supported)
                return lifeSupport.MaxPopulation;
            return supported;
        }

        /// <summary>Spare berths in the passenger store of a fleet's ships.</summary>
        public static long Berths(Entity fleet)
        {
            long berths = 0;
            foreach (var ship in Ships(fleet))
            {
                if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold))
                    continue;
                if (!hold.TypeStores.TryGetValue(SpeciesCargo.CargoType, out var store))
                    continue;
                double volume = store.FreeVolume;
                if (volume <= 0)
                    continue;
                berths += (long)(volume / SpeciesCargo.VolumePerPerson);
            }
            return berths;
        }

        public static bool FleetHasPassengerRoom(Entity fleet)
        {
            return Berths(fleet) >= MinimumRoom;
        }

        static IEnumerable<Entity> Ships(Entity fleet)
        {
            if (fleet.TryGetDataBlob<FleetDB>(out var fleetDb))
                return fleetDb.Children.Where(child => child.HasDataBlob<ShipInfoDB>());
            return fleet.HasDataBlob<ShipInfoDB>() ? new[] { fleet } : Array.Empty<Entity>();
        }

        /// <summary>People of each species who do not fit their colony.</summary>
        static Dictionary<int, long> SpeciesServed(Entity colony)
        {
            var crowded = new Dictionary<int, long>();
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return crowded;
            foreach (var (speciesId, _) in info.Population)
                crowded[speciesId] = Crowded(colony, speciesId);
            return crowded;
        }

        /// <summary>
        /// Ships of each faction that are a fleet, or a lone ship with a captain, and have a
        /// passenger store. A fleet has no captain of its own, so its ships carry the berths.
        /// </summary>
        static Dictionary<int, List<Entity>> ClaimableShips(EntityManager manager)
        {
            var byFaction = new Dictionary<int, List<Entity>>();
            foreach (var fleet in manager.GetAllEntitiesWithDataBlob<FleetDB>())
            {
                Add(byFaction, fleet);
            }
            foreach (var ship in manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var info) || info.CommanderID < 0)
                    continue;
                if (ship.HasDataBlob<FleetDB>())
                    continue;
                if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold)
                    || !hold.TypeStores.ContainsKey(SpeciesCargo.CargoType))
                    continue;
                Add(byFaction, ship);
            }
            return byFaction;
        }

        static void Add(Dictionary<int, List<Entity>> byFaction, Entity fleet)
        {
            if (!byFaction.TryGetValue(fleet.FactionOwnerID, out var list))
            {
                list = new List<Entity>();
                byFaction.Add(fleet.FactionOwnerID, list);
            }
            if (!list.Contains(fleet))
                list.Add(fleet);
        }
    }
}

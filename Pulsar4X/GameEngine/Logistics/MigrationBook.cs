using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;

namespace Pulsar4X.Logistics;

/// <summary>
/// Keeps every colony's passenger ledger (<see cref="ColonyMigrationDB"/>) in step with who wants to move.
///
/// Migration is not a market (passengers and migration goal, 20 Dec 2026): no Logistics Office is needed at either
/// end, and Trade and Haul never carry people. One pass reads <see cref="MigrationPlanner.Offers"/> (people pushed out
/// by overcrowding, unhappiness or hunger, and people drawn by higher wages and open jobs) and writes, at each origin,
/// how many of each species are waiting for each destination. Ships on the Passengers goal board them from there and
/// are paid <see cref="SpeciesCargo.FareCreditsPerPerson"/> a head when they land.
///
/// Runs once a day from <see cref="WorkforceProcessor"/>, after the hire ramp, and without the daily batch after a save
/// loads and when a wage changes. Idempotent for pushed people; the voluntary queue grows by one daily batch a daily
/// pass and drops to zero when the wage gap or the open jobs go.
/// </summary>
public static class MigrationBook
{
    /// <summary>
    /// Refresh every colony's ledger in the manager. Returns how many people are waiting to move afterwards.
    /// <paramref name="accrueVoluntary"/> is true for the daily pass only, which adds one daily batch of voluntary
    /// migrants to each route. A refresh between days (a save loaded, a wage changed) recounts everything else and keeps
    /// the voluntary people already waiting, capped by room and open jobs; a route with nobody voluntary waiting yet gets
    /// its first batch, so repeated refreshes never add more than that one.
    /// </summary>
    /// <param name="signUp">False for a recount after a passenger order or pickup: no route gains a batch, not even its first.</param>
    public static long Refresh(EntityManager manager, bool accrueVoluntary = true, bool signUp = true)
    {
        RegisterSpecies(manager);

        var offers = MigrationPlanner.Offers(manager, accrueVoluntary, signUp);
        var colonies = manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>().OrderBy(c => c.Id).ToList();
        long waitingTotal = 0;
        foreach (var colony in colonies)
        {
            var ledger = Ensure(colony);
            ledger.Waiting.Clear();
            ledger.Accepting = 0;
            ledger.OpenJobs = MigrationPlanner.OpenJobs(colony);
        }

        var speciesOffered = new Dictionary<int, HashSet<int>>();
        var pushedOffered = new Dictionary<int, long>();
        foreach (var offer in offers)
        {
            if (offer.Leaving + offer.Voluntary < MigrationPlanner.MinimumRoom)
                continue;
            if (!manager.TryGetGlobalEntityById(offer.SpeciesId, out var species)
                || !species.HasDataBlob<Pulsar4X.People.SpeciesDB>())
                continue;

            // Both ends, and any faction that may carry for both, must resolve the species id as passenger cargo.
            EnsureSpecies(offer.Origin, species);
            EnsureSpecies(offer.Destination, species);
            EnsureCarriers(offer.Origin, offer.Destination, species);

            if (!offer.Origin.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
            colonyMigrationDB.Waiting.Add(new PassengerQueue
            {
                DestinationId = offer.Destination.Id,
                SpeciesId = offer.SpeciesId,
                Pushed = offer.Leaving,
                Voluntary = offer.Voluntary,
            });
            if (!offer.Destination.TryGetDataBlob<ColonyMigrationDB>(out var destinationColonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
            destinationColonyMigrationDB.Accepting += offer.Accepted;
            if (!speciesOffered.TryGetValue(offer.Destination.Id, out var kinds))
                speciesOffered[offer.Destination.Id] = kinds = new HashSet<int>();
            kinds.Add(offer.SpeciesId);
            pushedOffered[offer.Destination.Id] = (pushedOffered.TryGetValue(offer.Destination.Id, out var pushed) ? pushed : 0) + offer.Leaving;
            waitingTotal += offer.Leaving + offer.Voluntary;
        }

        // Several origins may each queue up to the same destination's places; the destination still only takes its
        // housing room, and for volunteers its open jobs, less the people already committed to it by orders and pickups.
        var committed = MigrationPlanner.Committed(manager);
        foreach (var colony in colonies)
        {
            if (!colony.TryGetDataBlob<ColonyMigrationDB>(out var ledger)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
            if (ledger.Accepting > 0 && speciesOffered.TryGetValue(colony.Id, out var kinds))
            {
                long room = long.MaxValue;
                foreach (var speciesId in kinds)
                    room = Math.Min(room, MigrationPlanner.Room(colony, speciesId) - committed.RoomAt(colony.Id, speciesId));
                room = Math.Max(0, room);
                long committedJobs = committed.JobsAt(colony.Id);
                long pushed = Math.Min(pushedOffered.TryGetValue(colony.Id, out var p) ? p : 0, room);
                long voluntaryRoom = Math.Min(room - pushed, Math.Max(0, ledger.OpenJobs - committedJobs - pushed));
                long voluntary = Math.Min(ledger.Accepting - (pushedOffered.TryGetValue(colony.Id, out var q) ? q : 0), Math.Max(0, voluntaryRoom));
                ledger.Accepting = pushed + Math.Max(0, voluntary);
            }
            ledger.Status = Status(colony, ledger, colonies);
        }
        return waitingTotal;
    }

    /// <summary>
    /// People of <paramref name="speciesId"/> waiting at <paramref name="origin"/> for <paramref name="destinationId"/>.
    /// </summary>
    public static long Waiting(Entity origin, int destinationId, int speciesId)
    {
        if (!origin.TryGetDataBlob<ColonyMigrationDB>(out var ledger))
            return 0;
        long waiting = 0;
        foreach (var row in ledger.Waiting)
        {
            if (row.DestinationId == destinationId && row.SpeciesId == speciesId)
                waiting += row.Waiting;
        }
        return waiting;
    }

    /// <summary>
    /// Take <paramref name="count"/> boarded people off the origin's queue for that destination: the pushed first,
    /// whom the next refresh recounts from the population anyway, then the voluntary.
    /// </summary>
    public static void Boarded(Entity origin, int destinationId, int speciesId, long count)
    {
        if (count <= 0 || !origin.TryGetDataBlob<ColonyMigrationDB>(out var ledger))
            return;
        foreach (var row in ledger.Waiting)
        {
            if (row.DestinationId != destinationId || row.SpeciesId != speciesId)
                continue;
            long pushed = Math.Min(row.Pushed, count);
            row.Pushed -= pushed;
            count -= pushed;
            long voluntary = Math.Min(row.Voluntary, count);
            row.Voluntary -= voluntary;
            count -= voluntary;
        }
        ledger.Waiting.RemoveAll(row => row.Waiting <= 0);
    }

    static ColonyMigrationDB Ensure(Entity colony)
    {
        if (colony.TryGetDataBlob<ColonyMigrationDB>(out var ledger))
            return ledger;
        ledger = new ColonyMigrationDB();
        colony.SetDataBlob(ledger);
        return ledger;
    }

    /// <summary>
    /// Plain words for the colony screens: who is moving, or why nobody is. An origin says why its people stay; a colony
    /// with room says why nobody comes.
    /// </summary>
    static string Status(Entity colony, ColonyMigrationDB ledger, List<Entity> colonies)
    {
        long waiting = ledger.Waiting.Sum(row => row.Waiting);
        if (waiting > 0 && ledger.Accepting > 0)
            return Count(waiting) + " waiting to leave; taking in " + Count(ledger.Accepting) + ".";
        if (waiting > 0)
            return Count(waiting) + " waiting to leave.";
        if (ledger.Accepting > 0)
            return "Taking in " + Count(ledger.Accepting) + " colonists.";

        var partners = colonies.Where(other => other.Id != colony.Id && other.Manager == colony.Manager
            && (other.FactionOwnerID == colony.FactionOwnerID
                || (colony.Manager?.Game is { } game && Factions.FactionStanceRules.CanTrade(game, colony.FactionOwnerID, other.FactionOwnerID))))
            .ToList();
        if (partners.Count == 0)
            return "Nobody is moving: no other colony in this system to move between.";

        double pull = ColonyNeeds.MigrationPull(colony);
        var parts = new List<string>();
        if (Workforce.PopulationOf(colony) > 0)
        {
            var higher = partners.Where(other => MigrationPlanner.PullGain(pull, other) > 0).ToList();
            if (higher.Count == 0)
                parts.Add("Nobody here wants to leave: no colony offering higher wages or open jobs (wages match other colonies), and nobody here is overcrowded or unhappy.");
            else if (higher.All(other => MigrationPlanner.OpenJobs(other) <= 0))
                parts.Add("Nobody here wants to leave: the colonies offering higher wages have no open jobs.");
            else
                parts.Add("Nobody here wants to leave: the colonies offering higher wages have no housing room.");
        }

        if (!HasRoom(colony, partners))
            parts.Add("No housing room here for newcomers.");
        else if (ledger.OpenJobs <= 0)
            parts.Add("No open jobs here to draw colonists.");
        else if (!partners.Any(other => Workforce.PopulationOf(other) > 0 && MigrationPlanner.PullGain(ColonyNeeds.MigrationPull(other), colony) > 0))
            parts.Add("Wages here match other colonies, so nobody moves for the open jobs. Raise the wage level to draw colonists.");
        else
            parts.Add("Nobody is free to move here yet.");
        return string.Join(" ", parts);
    }

    /// <summary>Room here for any species living at a partner colony.</summary>
    static bool HasRoom(Entity colony, List<Entity> partners)
    {
        foreach (var other in partners)
        {
            if (!other.TryGetDataBlob<ColonyInfoDB>(out var info))
                continue;
            foreach (var (speciesId, people) in info.Population)
            {
                if (people > 0 && MigrationPlanner.Room(colony, speciesId) >= MigrationPlanner.MinimumRoom)
                    return true;
            }
        }
        return false;
    }

    static string Count(long people) => people.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The player species is added after the faction is created, and an owned colony such as
    /// Luna Concord adds its own species the same way. Register here so a ship can resolve them
    /// even when that earlier step was missed. Register is idempotent.
    /// </summary>
    static void RegisterSpecies(EntityManager manager)
    {
        if (manager.Game != null)
        {
            foreach (var faction in manager.Game.Factions.Values)
                SpeciesCargo.RegisterOwned(faction);
        }
        foreach (var faction in manager.GetAllEntitiesWithDataBlob<Factions.FactionInfoDB>())
            SpeciesCargo.RegisterOwned(faction);
    }

    static void EnsureSpecies(Entity colony, Entity species)
    {
        if (colony?.Manager?.Game == null)
            return;
        if (!colony.Manager.Game.Factions.TryGetValue(colony.FactionOwnerID, out var faction))
            return;
        if (!faction.TryGetDataBlob<Factions.FactionInfoDB>(out var info))
            return;
        SpeciesCargo.Register(info.Data, new[] { species });
    }

    /// <summary>
    /// Register the species with every third-party faction that can trade with both the origin and the
    /// destination owner, so its ships can plan, board and land the migrants. Origin and destination are
    /// handled by <see cref="EnsureSpecies"/>; this adds only a cargo definition, not species ownership.
    /// </summary>
    static void EnsureCarriers(Entity origin, Entity destination, Entity species)
    {
        var game = origin?.Manager?.Game;
        if (game == null || destination == null)
            return;
        foreach (var (factionId, faction) in game.Factions)
        {
            if (factionId == origin.FactionOwnerID || factionId == destination.FactionOwnerID)
                continue;
            if (!Factions.FactionStanceRules.CanTrade(game, factionId, origin.FactionOwnerID)
                || !Factions.FactionStanceRules.CanTrade(game, factionId, destination.FactionOwnerID))
                continue;
            if (faction.TryGetDataBlob<Factions.FactionInfoDB>(out var info))
                SpeciesCargo.Register(info.Data, new[] { species });
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.GroundCombat;

/// <summary>Seats for soldiers, and vehicles and guns by weight: what an army needs aboard a flotilla, or what a flotilla has.</summary>
public readonly record struct SeaLift(int Seats, double DeckKg)
{
    public bool Holds(SeaLift needs) => Seats >= needs.Seats && DeckKg >= needs.DeckKg;
}

/// <summary>An army's way across the sea with a flotilla (<see cref="ArmyDB.Crossing"/>).</summary>
/// <param name="FlotillaId">The entity of the flotilla.</param>
/// <param name="Meet">The shore where the army goes aboard.</param>
/// <param name="Sea">From there to the shore where it lands; empty for an army that only goes aboard, or has no goal any more.</param>
/// <param name="Ashore">From that shore to its goal; empty like <paramref name="Sea"/>.</param>
/// <param name="Aboard">It is aboard; before that both are on their way to <paramref name="Meet"/>.</param>
/// <param name="Room">What all the vessels of the flotilla that were afloat had, when the army went aboard or after the last battle: what is lost of it is lost with whoever was in it.</param>
/// <param name="Done">When the last of it is aboard, or ashore, while it is going aboard at <paramref name="Meet"/> or ashore at the end of <paramref name="Sea"/>; null at any other time.</param>
public sealed record SeaCrossing(int FlotillaId, RoutePoint Meet, List<RoutePoint> Sea, List<RoutePoint> Ashore, bool Aboard = false, SeaLift Room = default, DateTime? Done = null);

/// <summary>
/// Armies that cross the sea aboard a flotilla. A flotilla is an army of its own, all of whose vehicles are vessels or hovercraft. An army with
/// orders to a place that no land leads to finds a free one with room for it; both go to the shore where they meet soonest, the army goes
/// aboard, is put ashore on the other side and marches on, and the flotilla is free again there.
/// <para>Going aboard and going ashore take hours each (<see cref="BoardingTime(SeaLift, int, GroundBattleRulesBlueprint)"/>), and count only when they are finished:
/// until then an army that goes aboard is on the shore, and one that goes ashore is aboard. Whatever breaks it off, a fight or another order, leaves it
/// so, and it begins afresh. Against an enemy on the coast an army lands under fire (<see cref="LandsAgainst"/>): it and its flotilla go into one battle, the army
/// aboard the vessels until they are at the beach.</para>
/// <para>The rule for what fits: an army crosses as a whole. What of it floats, hovers or swims goes alongside by itself. Each of its soldiers
/// who finds no seat in one of those needs a seat of the flotilla, also when they ride in trucks on land. Each other vehicle or gun, and each that
/// can no longer move, needs its whole weight on a vehicle deck; its crew stay in it. The weights are added up, and nobody looks at how they share
/// out over the decks. The flotilla's own soldiers keep their seats, and a vessel that cannot move takes nobody.</para>
/// </summary>
public static class SeaTransports
{
    static RoutePoint PlaceOf(Entity entity, DateTime at) => entity.Need<ArmyDB>().PlaceAt(at, GroundArmies.RulesOf(entity.Manager.Game), GroundArmies.RadiusM(GroundArmies.BodyOf(entity)));
    static string NameOf(Entity entity) => entity.Need<NameDB>().DefaultName;
    static bool Moves(GroupMembers m) => (m.Condition & GroundCondition.MobilityOut) == 0;

    // ----- what fits -----

    /// <summary>All its vehicles are vessels or hovercraft, and its own soldiers, if any, have seats aboard.</summary>
    internal static bool IsFlotilla(IReadOnlyCollection<GroupState> groups, ModDataStore data)
    {
        var vehicles = groups.SelectMany(GroundTransports.Living).Where(m => data.GroundDesigns[m.DesignId].Species == "").ToList();
        return vehicles.Count > 0 && vehicles.Select(m => m.DesignId).Distinct().All(id => GroundFloating.HasDeck(data.GroundDesigns[id].PartsIn(data).ToList())) && RoomOf(groups, data).Seats >= 0;
    }

    /// <summary>What a flotilla has room for: seats and deck of the vessels that can move, less the seats of its own soldiers.</summary>
    public static SeaLift RoomOf(IEnumerable<GroupState> groups, ModDataStore data) => Room(groups, data, Moves);

    static SeaLift Room(IEnumerable<GroupState> groups, ModDataStore data, Func<GroupMembers, bool> counts)
    {
        int seats = 0;
        double deck = 0;
        foreach (var m in groups.SelectMany(GroundTransports.Living))
        {
            var design = data.GroundDesigns[m.DesignId];
            if (design.Species != "")
                seats -= m.Count * GroundPowerArmour.SeatsFor(design, data);
            else if (counts(m))
            {
                var parts = design.GearIn(data).ToList();
                seats += m.Count * parts.Sum(p => p.Seats);
                deck += m.Count * parts.Sum(p => p.DeckKg);
            }
        }
        return new SeaLift(seats, deck);
    }

    /// <summary>What an army needs aboard a flotilla.</summary>
    public static SeaLift NeedsOf(IEnumerable<GroupState> groups, ModDataStore data)
    {
        int seats = 0;
        double deck = 0;
        foreach (var m in groups.SelectMany(GroundTransports.Living))
            if (data.GroundDesigns[m.DesignId] is { Species: not "" } person)
                seats += m.Count * GroundPowerArmour.SeatsFor(person, data);
            else if (GoesAlongside(m, data))
                seats -= m.Count * data.GroundDesigns[m.DesignId].GearIn(data).Sum(p => p.Seats);
            else
                deck += m.Count * data.GroundDesigns[m.DesignId].PartsIn(data).Sum(p => p.MassKg);
        return new SeaLift(Math.Max(0, seats), deck);
    }

    static bool GoesAlongside(GroupMembers m, ModDataStore data)
        => Moves(m) && data.GroundDesigns[m.DesignId].PartsIn(data).ToList() is var parts && (GroundFloating.HasDeck(parts) || GroundFloating.Swims(parts));

    internal static string Words(SeaLift lift)
        => string.Join(" and ", new[] { lift.Seats > 0 ? $"seats for {lift.Seats} soldiers" : "", lift.DeckKg > 0 ? FormattableString.Invariant($"{lift.DeckKg / 1000:0.0} t of vehicle deck") : "" }.Where(w => w != "").DefaultIfEmpty("no room"));

    /// <summary>
    /// Where an army of so many groups starts out that is raised at a place: there, unless it is all vessels, or vessels and hovercraft, and no water
    /// is near enough to go up from the sea. Those are taken to the nearest shore over land and launched there, or they would never get to the sea.
    /// </summary>
    internal static RoutePoint LaunchedAt(Entity body, RoutePoint site, IEnumerable<string> groups)
    {
        var game = body.Manager.Game;
        var data = game.StartingGameData;
        var designs = groups.SelectMany(g => data.GroundGroups[g].Members.Keys).Distinct().Select(id => data.GroundDesigns[id].PartsIn(data).ToList()).ToList();
        if (!designs.Any(GroundFloating.IsBoat) || !designs.All(GroundFloating.HasDeck))
            return site;
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules);
        return grid.Nearest(site, RouteOver.Water) != null ? site : SeaRoutes.NearestShore(grid, site) ?? site;
    }

    /// <summary>
    /// How long an army with such needs takes to go aboard so many vessels, and also to go ashore from them: the hours that any army takes, and those of the
    /// soldiers and of the vehicles, which all vessels share, up to the most there is. In whole minutes.
    /// </summary>
    public static TimeSpan BoardingTime(SeaLift needs, int vessels, GroundBattleRulesBlueprint rules)
    {
        double Hours(double load, double perVesselHour) => perVesselHour > 0 ? load / (perVesselHour * Math.Max(1, vessels)) : 0;
        double hours = rules.BoardingBaseHours + Hours(needs.Seats, rules.BoardingSoldiersPerVesselHour) + Hours(needs.DeckKg / 1000, rules.BoardingTonnesPerVesselHour);
        return TimeSpan.FromMinutes(Math.Ceiling(Math.Min(hours, rules.MostBoardingHours) * 60 - 1e-6));
    }

    internal static TimeSpan BoardingTime(ArmyDB army, ArmyDB flotilla, Game game)
        => BoardingTime(NeedsOf(army.Groups, game.StartingGameData), VesselsOf(flotilla.Groups, game.StartingGameData), GroundArmies.RulesOf(game));

    /// <summary>The vessels that can move and have seats or a deck.</summary>
    internal static int VesselsOf(IEnumerable<GroupState> groups, ModDataStore data)
        => groups.SelectMany(GroundTransports.Living).Where(m => Moves(m) && data.GroundDesigns[m.DesignId] is { Species: "" } design && design.GearIn(data).Any(p => p.Seats > 0 || p.DeckKg > 0)).Sum(m => m.Count);

    // ----- who is with whom -----

    /// <summary>The other one of an army and the flotilla that fetches or carries it.</summary>
    internal static Entity? PartnerOf(Entity entity)
        => entity.TryGetDataBlob<ArmyDB>(out var army) && entity.Manager.TryGetEntityById(army.Crossing?.FlotillaId ?? army.ServesId, out var other) && other.IsValid && other.HasDataBlob<ArmyDB>() ? other : null;

    /// <summary>The army that is aboard a flotilla.</summary>
    internal static Entity? CargoOf(Entity entity)
        => entity.TryGetDataBlob<ArmyDB>(out var army) && army.ServesId >= 0 && PartnerOf(entity) is { } cargo && cargo.Need<ArmyDB>().Aboard ? cargo : null;

    /// <summary>When a flotilla has an army all aboard or all ashore, while that goes on. The flotilla has the interrupt for it.</summary>
    internal static DateTime? DoneAt(Entity flotilla) => flotilla.Need<ArmyDB>().ServesId >= 0 ? PartnerOf(flotilla)?.Need<ArmyDB>().Crossing?.Done : null;

    /// <summary>The flotillas of an army's faction on its body, with their room, whether they are free or not.</summary>
    internal static List<(Entity Entity, ArmyDB Army, SeaLift Room)> FlotillasFor(Entity entity)
    {
        var data = entity.Manager.Game.StartingGameData;
        return GroundArmies.FreeArmies(GroundArmies.BodyOf(entity)).Where(a => a.Entity != entity && a.Entity.FactionOwnerID == entity.FactionOwnerID && IsFlotilla(a.Army.Groups, data))
            .Select(a => (a.Entity, a.Army, Room: RoomOf(a.Army.Groups, data))).Where(f => f.Room.Seats > 0 || f.Room.DeckKg > 0).ToList();
    }

    internal static bool IsIdle(ArmyDB flotilla) => flotilla is { Marching: false, ServesId: < 0, Crossing: null } && flotilla.Posture != ArmyPosture.Withdraw;

    /// <summary>
    /// They have nothing to do with each other any more, because one of them is gone, was beaten or has other orders. A flotilla that was on its
    /// way to the army stops and is free, an army that waited for one looks for another. An army that is aboard stays aboard, without a goal.
    /// </summary>
    internal static void GivesUp(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        if (CargoOf(entity) is { } cargo)
        {
            var aboard = cargo.Need<ArmyDB>();
            aboard.Crossing = aboard.Crossing! with { Sea = new(), Ashore = new(), Done = null };
            return;
        }
        if (army.Aboard)
            return;
        var other = PartnerOf(entity);
        bool waited = army.ServesId >= 0;
        (army.Crossing, army.ServesId) = (null, -1);
        if (other == null)
            return;
        var its = other.Need<ArmyDB>();
        RoutePoint? goal = its.Crossing is { Ashore.Count: > 0 } way ? way.Ashore[^1] : null;
        (its.Crossing, its.ServesId) = (null, -1);
        if (its.BattleId >= 0 || its.AssaultId >= 0)
        {
            its.GoesOnTo = goal;
            return;
        }
        string? refusal = goal is { } to ? Cross(other, to, at, without: entity) : "";
        if (refusal == null)
            return;
        GroundFuel.Settle(its, at, GroundArmies.BodyOf(other));
        its.StandAt(PlaceOf(other, at), at);
        if (waited)
            Tell(other, at, $"{NameOf(entity)} does not take {NameOf(other)} across, which stops where it is. {refusal}".TrimEnd());
        GroundArmies.Plan(other, at);
    }

    // ----- orders -----

    /// <summary>Sends an army over the sea with the best flotilla there is for it. Why that cannot be, or null; then nothing has changed.</summary>
    /// <param name="without">A flotilla that does not count.</param>
    internal static string? Cross(Entity entity, RoutePoint to, DateTime at, Entity? without = null)
    {
        var (refusal, flotilla, way) = Across(entity, to, at, without);
        if (refusal != null)
            return refusal;
        var army = entity.Need<ArmyDB>();
        if (way!.Approach.Count == 0)
            army.Crossing = army.Crossing! with { Sea = way.Sea, Ashore = way.Ashore };
        // One that still musters asks again when it is ready.
        else if (army.ReadyAt != null)
            army.GoesOnTo = to;
        else
            Book(entity, flotilla!, way, at);
        return null;
    }

    /// <summary>What every refusal of <see cref="Across"/> begins with.</summary>
    internal const string NoLand = "No way over land leads there, and ";

    /// <summary>
    /// The best flotilla there is to take an army over the sea, and the way; or why there is none. Changes nothing. The way has no approach for an army that is going
    /// aboard that flotilla already, and has another goal now: it goes on with that.
    /// </summary>
    internal static (string? Refusal, Entity? Flotilla, SeaWay? Way) Across(Entity entity, RoutePoint to, DateTime at, Entity? without = null)
    {
        static (string?, Entity?, SeaWay?) No(string why) => (NoLand + why, null, null);
        var game = entity.Manager.Game;
        var data = game.StartingGameData;
        var rules = GroundArmies.RulesOf(game);
        var army = entity.Need<ArmyDB>();
        var body = GroundArmies.BodyOf(entity);
        var place = PlaceOf(entity, at);
        var needs = NeedsOf(army.Groups, data);
        var all = FlotillasFor(entity).Where(f => f.Entity != without).ToList();
        if (all.Count == 0)
            return No($"you have no sea transports on {NameOf(body)}. Raise a Transport flotilla first. The army needs {Words(needs)}.");
        var free = all.Where(f => IsIdle(f.Army) || f.Entity.Id == army.Crossing?.FlotillaId).ToList();
        if (free.Count == 0)
            return No($"all your sea transports on {NameOf(body)} are busy. Wait until one is free, or raise another Transport flotilla. The army needs {Words(needs)}.");
        var fit = free.Where(f => f.Room.Holds(needs)).ToList();
        if (fit.Count == 0)
        {
            var most = free.OrderByDescending(f => f.Room.DeckKg).ThenByDescending(f => f.Room.Seats).First();
            return No($"no free flotilla has room for the army. It needs {Words(needs)}; {NameOf(most.Entity)} has {Words(most.Room)}. Raise a larger flotilla, or divide the army.");
        }
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(body), game.GroundCombat.Rules);
        double pace = GroundTransports.KmPerDay(army.Groups, data, rules);
        // One that is going aboard already, and now has another goal, goes on with that.
        if (army.Crossing is { Done: not null } boards && fit.FirstOrDefault(f => f.Entity.Id == boards.FlotillaId) is { Entity: not null } same
            && SeaRoutes.Find(grid, null, PlaceOf(same.Entity, at), RouteOver.Water, to, pace, GroundTransports.KmPerDay(same.Army.Groups, data, rules)) is { } on)
            return (null, same.Entity, on);
        foreach (var (flotilla, its, _) in fit.OrderByDescending(f => f.Entity.Id == army.Crossing?.FlotillaId).ThenBy(f => grid.Km(PlaceOf(f.Entity, at), place)).ThenBy(f => f.Entity.Id))
            if (SeaRoutes.Find(grid, place, PlaceOf(flotilla, at), GroundTransports.GoesOver(its.Groups, data, rules), to, pace, GroundTransports.KmPerDay(its.Groups, data, rules)) is { } way)
                return (null, flotilla, way);
        return No("none of your free sea transports finds a way over the sea from this shore to that one. A flotilla has to be at the coast itself.");
    }

    static void Book(Entity entity, Entity flotilla, SeaWay way, DateTime at)
    {
        var body = GroundArmies.BodyOf(entity);
        ArmyDB army = entity.Need<ArmyDB>(), its = flotilla.Need<ArmyDB>();
        if (army.Crossing != null && army.Crossing.FlotillaId != flotilla.Id)
            GivesUp(entity, at);
        army.Crossing = new SeaCrossing(flotilla.Id, way.Approach[^1], way.Sea, way.Ashore);
        its.ServesId = entity.Id;
        army.ReinforcesId = -1;
        GroundArmies.SetOut(army, way.Approach, at, body);
        GroundArmies.SetOut(its, way.Fetch, at, body);
        GroundArmies.Plan(flotilla, at);
        GroundArmies.Plan(entity, at);
    }

    /// <summary>An order to an army that is aboard: its flotilla takes it there, or to the shore from which it can march there.</summary>
    internal static string? Sail(Entity entity, RoutePoint to, DateTime at)
    {
        var (refusal, way, here) = FromAboard(entity, to, at);
        if (refusal != null)
            return refusal;
        var army = entity.Need<ArmyDB>();
        var flotilla = PartnerOf(entity)!;
        if (here)
        {
            GoAshore(entity, flotilla, way!.Sea[0], way.Ashore, at);
            return null;
        }
        army.Crossing = army.Crossing! with { Sea = way!.Sea, Ashore = way.Ashore, Done = null };
        GroundArmies.SetOut(flotilla.Need<ArmyDB>(), way.Sea, at, GroundArmies.BodyOf(entity));
        GroundArmies.Plan(flotilla, at);
        return null;
    }

    /// <summary>The way of an army that is aboard to a place, and whether it goes ashore for that where its flotilla is; or why there is none. Changes nothing.</summary>
    internal static (string? Refusal, SeaWay? Way, bool Here) FromAboard(Entity entity, RoutePoint to, DateTime at)
    {
        var game = entity.Manager.Game;
        var rules = GroundArmies.RulesOf(game);
        var army = entity.Need<ArmyDB>();
        var flotilla = PartnerOf(entity)!;
        var its = flotilla.Need<ArmyDB>();
        if (its.BattleId >= 0 || its.AssaultId >= 0)
            return ($"{NameOf(flotilla)}, which the army is aboard of, is fighting.", null, false);
        var place = PlaceOf(flotilla, at);
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(GroundArmies.BodyOf(entity)), game.GroundCombat.Rules);
        if (grid.IsLand(place) && grid.Find(place, to, RouteOver.Land) is { } ashore)
            return (null, new SeaWay(new(), new(), new() { place }, ashore), true);
        if (SeaRoutes.Find(grid, null, place, RouteOver.Water, to, GroundTransports.KmPerDay(army.Groups, game.StartingGameData, rules), GroundTransports.KmPerDay(its.Groups, game.StartingGameData, rules)) is not { } way)
            return ("No way over the sea leads there from where the flotilla is.", null, false);
        return (null, way, false);
    }

    /// <summary>An army that is aboard is to go ashore near its flotilla, and on from there. One that is doing that already goes on with it.</summary>
    static void GoAshore(Entity entity, Entity flotilla, RoutePoint shore, List<RoutePoint> ashore, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var place = PlaceOf(flotilla, at);
        var before = army.Crossing!;
        bool begun = before.Done != null && before.Sea[^1] == shore;
        var sea = place == shore ? new List<RoutePoint> { shore } : new() { place, shore };
        army.Crossing = before with { Sea = sea, Ashore = ashore, Done = begun ? before.Done : null };
        if (!begun)
            GroundArmies.SetOut(flotilla.Need<ArmyDB>(), new(sea), at, GroundArmies.BodyOf(entity));
        GroundArmies.Plan(flotilla, at);
    }

    /// <summary>Why an army cannot go aboard a flotilla, or null when it can: at once, or when the two have met at a shore.</summary>
    public static string? Refusal(Entity entity, Entity flotilla)
    {
        if (!entity.TryGetDataBlob<ArmyDB>(out var army) || !flotilla.TryGetDataBlob<ArmyDB>(out var its))
            return "Only an army goes aboard a flotilla.";
        var data = entity.Manager.Game.StartingGameData;
        if (entity == flotilla || flotilla.FactionOwnerID != entity.FactionOwnerID || flotilla.Manager != entity.Manager || GroundArmies.BodyOf(flotilla) != GroundArmies.BodyOf(entity))
            return "An army goes aboard a flotilla of its own faction on the same body.";
        if (army.BattleId >= 0 || army.AssaultId >= 0)
            return "The army is fighting.";
        if (army.ReadyAt != null)
            return "The army is still mustering.";
        if (army.Aboard)
            return "The army is aboard a flotilla.";
        if (army.Crossing?.Done != null)
            return "The army is going aboard already.";
        if (army.ServesId >= 0)
            return "The flotilla is taking another army across.";
        if (its.BattleId >= 0 || its.AssaultId >= 0)
            return "The flotilla is fighting.";
        if (its.ReadyAt != null)
            return "The flotilla is still mustering.";
        if (!IsFlotilla(its.Groups, data))
            return "Only an army of vessels and hovercraft takes others across the sea.";
        if (!IsIdle(its))
            return its.ServesId == entity.Id ? "The flotilla is on its way to the army." : "The flotilla is not free.";
        SeaLift needs = NeedsOf(army.Groups, data), room = RoomOf(its.Groups, data);
        return room.Holds(needs) ? null : $"The army needs {Words(needs)}; the flotilla has {Words(room)}.";
    }

    /// <summary>An army goes aboard a flotilla and stays there until it has other orders. When they are not at one place they meet at a shore first.</summary>
    public static string? Embark(Entity entity, Entity flotilla)
    {
        if (Refusal(entity, flotilla) is { } refusal)
            return refusal;
        var game = entity.Manager.Game;
        var rules = GroundArmies.RulesOf(game);
        var at = entity.Manager.ManagerSubpulses.NextSafeInterruptTime;
        ArmyDB army = entity.Need<ArmyDB>(), its = flotilla.Need<ArmyDB>();
        RoutePoint place = PlaceOf(entity, at), theirs = PlaceOf(flotilla, at);
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(GroundArmies.BodyOf(entity)), game.GroundCombat.Rules);
        var way = grid.Km(place, theirs) <= rules.ContactKm ? new SeaWay(new() { theirs }, new() { theirs }, new(), new())
            : SeaRoutes.Find(grid, place, theirs, GroundTransports.GoesOver(its.Groups, game.StartingGameData, rules), null, GroundTransports.KmPerDay(army.Groups, game.StartingGameData, rules),
                GroundTransports.KmPerDay(its.Groups, game.StartingGameData, rules));
        if (way == null)
            return "There is no shore that both the army and the flotilla can reach.";
        Book(entity, flotilla, way, at);
        return null;
    }

    /// <summary>An army leaves its flotilla: it begins to go ashore where that is, or no longer waits for it or goes aboard. Why that cannot be, or null.</summary>
    public static string? Disembark(Entity entity)
    {
        if (!entity.TryGetDataBlob<ArmyDB>(out var army) || army.Crossing == null || PartnerOf(entity) is not { } flotilla)
            return "The army is not aboard a flotilla.";
        var at = entity.Manager.ManagerSubpulses.NextSafeInterruptTime;
        if (army.BattleId >= 0)
            return "The army is fighting.";
        if (!army.Aboard)
        {
            GroundFuel.Settle(army, at, GroundArmies.BodyOf(entity));
            army.StandAt(PlaceOf(entity, at), at);
            GivesUp(entity, at);
            GroundArmies.Plan(entity, at);
            return null;
        }
        if (LandingRefusal(entity, at, out var shore) is { } refusal)
            return refusal;
        GoAshore(entity, flotilla, shore, army.Crossing.Ashore is { Count: > 1 } on && on[0] == shore ? on : new(), at);
        return null;
    }

    /// <summary>Why an army that is aboard cannot go ashore where its flotilla is, or null and the dry spot where it does.</summary>
    internal static string? LandingRefusal(Entity entity, DateTime at, out RoutePoint shore)
    {
        var flotilla = PartnerOf(entity)!;
        shore = PlaceOf(flotilla, at);
        if (flotilla.Need<ArmyDB>() is { BattleId: >= 0 } or { AssaultId: >= 0 })
            return "The flotilla is fighting.";
        if (entity.Need<ArmyDB>().Crossing!.Done != null)
            return "The army is going ashore already. To call that off, send it or its flotilla somewhere else.";
        var game = entity.Manager.Game;
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(GroundArmies.BodyOf(entity)), game.GroundCombat.Rules);
        var place = shore;
        double reachM = GroundArmies.RulesOf(game).ContactKm * 1000;
        // Where it is, or else all round it, near and then further off.
        var spots = new[] { 0, 0.5, 1 }.SelectMany(share => Enumerable.Range(0, share > 0 ? 16 : 1)
            .Select(i => Planetfall.Beside(place, reachM * share * Math.Cos(i * Math.PI / 8), reachM * share * Math.Sin(i * Math.PI / 8), grid.RadiusM)));
        if (spots.Where(grid.IsLand).Select(p => (RoutePoint?)p).FirstOrDefault() is not { } dry)
            return "The flotilla is at sea. Order the army or the flotilla to a place on land first.";
        shore = dry;
        return null;
    }

    // ----- what happens -----

    /// <summary>
    /// Looks whether an army and its flotilla have met, or are at the shore where the army lands, whenever one of them has a new plan. There the army
    /// begins to go aboard or ashore, and when the time for that is up it is. An army that is aboard is where the flotilla is.
    /// </summary>
    internal static void GoesOn(Entity entity, DateTime at)
    {
        if (PartnerOf(entity) is not { } other)
            return;
        var (army, flotilla) = entity.Need<ArmyDB>().Crossing != null ? (entity, other) : (other, entity);
        ArmyDB its = army.Need<ArmyDB>(), afloat = flotilla.Need<ArmyDB>();
        var crossing = its.Crossing!;
        if (crossing.Aboard)
            (its.Route, its.RouteStarted, its.KmPerDay, its.Profile) = (new(afloat.Route), afloat.RouteStarted, afloat.KmPerDay, afloat.Profile);
        bool fights = its.BattleId >= 0 || its.AssaultId >= 0 || afloat.BattleId >= 0 || afloat.AssaultId >= 0;
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(army));
        bool IsAt(ArmyDB one, RoutePoint place) => !one.Marching && LandRoutes.DistanceKm(one.Route[^1], place, radius) <= 1;
        bool there = crossing.Aboard ? crossing.Sea.Count > 0 && IsAt(afloat, crossing.Sea[^1]) : IsAt(its, crossing.Meet) && IsAt(afloat, crossing.Meet);
        if (fights || !there)
        {
            if (crossing.Done == null)
                return;
            its.Crossing = crossing with { Done = null };
            if (fights)
                Tell(army, at, crossing.Aboard ? $"A fight stops {NameOf(army)} from going ashore. It stays aboard {NameOf(flotilla)}."
                    : $"A fight stops {NameOf(army)} from going aboard {NameOf(flotilla)}. All of it is on the shore.");
            return;
        }
        var data = army.Manager.Game.StartingGameData;
        if (!crossing.Aboard && !RoomOf(afloat.Groups, data).Holds(NeedsOf(its.Groups, data)))
        {
            // It has lost vessels on the way.
            GivesUp(flotilla, at);
            return;
        }
        if (crossing.Done == null && BoardingTime(its, afloat, army.Manager.Game) is var time && time > TimeSpan.Zero)
        {
            its.Crossing = crossing with { Done = at + time };
            Tell(army, at, FormattableString.Invariant($"{NameOf(army)} begins to go {(crossing.Aboard ? "ashore from" : "aboard")} {NameOf(flotilla)}, and is done on {at + time:yyyy-MM-dd HH:mm}."));
            // The flotilla has the interrupt. When this is its own plan, that is made next.
            if (entity != flotilla)
                GroundArmies.Plan(flotilla, at);
            return;
        }
        if (crossing.Done > at)
            return;
        if (crossing.Aboard)
        {
            Land(army, flotilla, crossing.Sea[^1], at);
            return;
        }
        its.Crossing = crossing with { Aboard = true, Room = Room(afloat.Groups, data, _ => true), Done = null };
        its.NextEvent = null;
        its.NoContactBefore = default;
        Tell(army, at, $"{NameOf(army)} has gone aboard {NameOf(flotilla)}.");
        if (crossing.Sea.Count > 0)
            GroundArmies.SetOut(afloat, new(crossing.Sea), at, GroundArmies.BodyOf(army));
        GroundArmies.Plan(flotilla, at);
    }

    /// <summary>An army goes ashore from its flotilla at a place, and marches on to its goal when it has one. The flotilla is free there.</summary>
    internal static void Land(Entity entity, Entity flotilla, RoutePoint shore, DateTime at)
    {
        ArmyDB army = entity.Need<ArmyDB>(), its = flotilla.Need<ArmyDB>();
        var crossing = army.Crossing!;
        bool goesOn = crossing.Ashore.Count > 1 && crossing.Ashore[0] == shore;
        (army.Crossing, its.ServesId) = (null, -1);
        army.StandAt(shore, at);
        if (its.BattleId < 0 && its.AssaultId < 0)
            its.StandAt(PlaceOf(flotilla, at), at);
        if (goesOn)
            GroundArmies.SetOut(army, new(crossing.Ashore), at, GroundArmies.BodyOf(entity));
        Tell(entity, at, $"{NameOf(entity)} has gone ashore from {NameOf(flotilla)}{(goesOn ? " and marches on" : "")}.");
        GroundArmies.Plan(flotilla, at);
        GroundArmies.Plan(entity, at);
    }

    /// <summary>Where an army or a flotilla goes on to after a battle, because the other one is there or is to be landed there.</summary>
    internal static RoutePoint? GoalOf(Entity entity)
    {
        var crossing = entity.Need<ArmyDB>().Crossing ?? PartnerOf(entity)?.Need<ArmyDB>().Crossing;
        return crossing == null ? null : !crossing.Aboard ? crossing.Meet : crossing.Sea.Count > 0 ? crossing.Sea[^1] : null;
    }

    /// <summary>
    /// The way of a beaten flotilla to where it was launched, for when none leads to its home itself because that lies inland; null when it has no
    /// home, or no way there either.
    /// </summary>
    internal static List<RoutePoint>? WayHome(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        if (!IsFlotilla(army.Groups, game.StartingGameData) || !entity.Manager.TryGetEntityById(army.HomeColonyId, out var home) || !home.IsValid || home.FactionOwnerID != entity.FactionOwnerID
            || GroundArmies.SiteOf(home) is not { } site)
            return null;
        var body = GroundArmies.BodyOf(entity);
        return LandRoutes.Find(BodySurfaces.SurfaceFor(body), PlaceOf(entity, at), LaunchedAt(body, site, army.Groups.Select(g => g.GroupDesignId)), game.GroundCombat.Rules,
            GroundTransports.GoesOver(army.Groups, game.StartingGameData, GroundArmies.RulesOf(game)));
    }

    /// <summary>It is a flotilla that is about to put an army ashore, or does so already.</summary>
    internal static bool IsLanding(Entity entity, DateTime at)
        => CargoOf(entity)?.Need<ArmyDB>().Crossing is { Sea.Count: > 0 } crossing
            && LandRoutes.DistanceKm(PlaceOf(entity, at), crossing.Sea[^1], GroundArmies.RadiusM(GroundArmies.BodyOf(entity))) <= 2 * GroundArmies.RulesOf(entity.Manager.Game).ContactKm;

    /// <summary>A flotilla is to land an army where a hostile army that is no flotilla holds the shore, or comes to it.</summary>
    internal static bool LandsAgainst(Entity entity, Entity enemy, DateTime at)
        => IsLanding(entity, at) && !IsFlotilla(enemy.Need<ArmyDB>().Groups, entity.Manager.Game.StartingGameData);

    /// <summary>
    /// Who fights when an entity meets a battle: itself, unless it is a flotilla that is about to land an army there and the battle is one on land. Then the
    /// army goes ashore behind its friends, and the flotilla draws off. In a battle at the shore against others who land there, it does the same.
    /// </summary>
    internal static Entity Fighter(Entity entity, Entity met, DateTime at)
    {
        if (!met.TryGetDataBlob<GroundBattleDB>(out var fought) || !IsLanding(entity, at))
            return entity;
        var game = entity.Manager.Game;
        var side = GroundArmies.SideOf(game, fought, entity.FactionOwnerID);
        if (fought.Battle.Landing?.Side == side || fought.Battle.Armies.Where(a => !a.Gone && a.Side != side).All(a => IsFlotilla(a.Groups, game.StartingGameData)))
            return entity;
        var cargo = CargoOf(entity)!;
        entity.Need<ArmyDB>().NoContactBefore = at.AddHours(GroundArmies.RulesOf(game).HoursToBreakAway);
        Land(cargo, entity, cargo.Need<ArmyDB>().Crossing!.Sea[^1], at);
        return cargo;
    }

    /// <summary>Where the sea is as seen from a shore: the middle of all the ways to it within 100 km. 0 is east, 90 north.</summary>
    internal static double SeaDeg(Entity flotilla, RoutePoint shore)
    {
        var grid = new RouteGrid(BodySurfaces.SurfaceFor(GroundArmies.BodyOf(flotilla)), flotilla.Manager.Game.GroundCombat.Rules);
        double east = 0, north = 0;
        foreach (double km in new[] { 12.5, 25, 50, 100 })
            for (int i = 0; i < 36; i++)
            {
                double x = Math.Cos(i * Math.PI / 18), y = Math.Sin(i * Math.PI / 18);
                if (grid.IsSea(Planetfall.Beside(shore, km * 1000 * x, km * 1000 * y, grid.RadiusM)))
                    (east, north) = (east + x, north + y);
            }
        return Math.Atan2(north, east) * 180 / Math.PI;
    }

    /// <summary>An army and its flotilla come upon an enemy at the shore where it is to land, and go in all the same.</summary>
    internal static void GoesInUnderFire(Entity cargo, Entity flotilla, DateTime at)
    {
        var army = cargo.Need<ArmyDB>();
        army.Crossing = army.Crossing! with { Done = null };
        Tell(cargo, at, $"{NameOf(flotilla)} takes {NameOf(cargo)} in to the shore under fire: the enemy is there.");
    }

    /// <summary>An army has got ashore in a battle. It goes on to its goal after that, and its flotilla fights on by itself.</summary>
    internal static void IsAshore(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var crossing = army.Crossing!;
        if (PartnerOf(entity) is { } flotilla)
            flotilla.Need<ArmyDB>().ServesId = -1;
        army.Crossing = null;
        army.GoesOnTo = crossing.Ashore.Count > 1 ? crossing.Ashore[^1] : null;
        Tell(entity, at, $"{NameOf(entity)} has fought its way ashore.");
    }

    /// <summary>
    /// An army comes out of a battle still aboard. What it lost with its vessels it has lost there, vessel by vessel; with the last one all of it is lost. Its
    /// flotilla, which has come out before it, goes on with it or takes it home.
    /// </summary>
    internal static void StaysAboard(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var flotilla = PartnerOf(entity);
        if (flotilla == null || army.Groups.Count == 0)
        {
            Tell(entity, at, $"{NameOf(entity)} was lost before it got ashore.");
            if (flotilla != null)
                flotilla.Need<ArmyDB>().ServesId = -1;
            entity.Destroy();
            return;
        }
        army.Crossing = army.Crossing! with { Room = Room(flotilla.Need<ArmyDB>().Groups, entity.Manager.Game.StartingGameData, _ => true) };
        GroundArmies.Plan(flotilla, at);
    }

    /// <summary>
    /// What a battle that a flotilla comes out of has cost the army aboard: of its soldiers the share of the seats that went down, of its vehicles
    /// and guns the share of the vehicle deck. With the last vessel all of it is lost.
    /// </summary>
    internal static void CargoAfterBattle(Entity entity, DateTime at)
    {
        // One that was in the battle itself has had its losses there (StaysAboard).
        if (CargoOf(entity) is not { } cargo || cargo.Need<ArmyDB>().BattleId >= 0)
            return;
        var data = entity.Manager.Game.StartingGameData;
        var army = cargo.Need<ArmyDB>();
        var had = army.Crossing!.Room;
        var left = entity.Need<ArmyDB>().Groups.Count == 0 ? default : Room(entity.Need<ArmyDB>().Groups, data, _ => true);
        static double Share(double left, double had) => had > 0 ? Math.Clamp(1 - left / had, 0, 1) : 0;
        double seats = Share(left.Seats, had.Seats), deck = Share(left.DeckKg, had.DeckKg);
        // Those who have a seat in something that goes alongside are not in the flotilla's.
        int soldiers = army.Groups.SelectMany(GroundTransports.Living).Sum(m => m.Count * GroundPowerArmour.SeatsFor(data.GroundDesigns[m.DesignId], data));
        if (soldiers > 0)
            seats *= (double)NeedsOf(army.Groups, data).Seats / soldiers;
        if (entity.Need<ArmyDB>().Groups.Count == 0)
            (seats, deck) = (1, 1);

        // Evenly from all groups: every so many-th goes, and halves are rounded up.
        double soldiersDue = 0.5, vehiclesDue = 0.5;
        int lost = 0;
        int Take(int count, double share, ref double due)
        {
            due += count * share;
            int gone = Math.Min(count, (int)Math.Floor(due + 1e-9));
            due -= gone;
            lost += gone;
            return gone;
        }
        var groups = new List<GroupState>();
        foreach (var g in army.Groups)
        {
            var members = new List<GroupMembers>();
            foreach (var m in g.Members)
            {
                bool living = (m.Condition & GroundCondition.Out) == 0;
                int gone = !living ? 0 : data.GroundDesigns[m.DesignId].Species != "" ? Take(m.Count, seats, ref soldiersDue)
                    : GoesAlongside(m, data) ? entity.Need<ArmyDB>().Groups.Count == 0 ? Take(m.Count, 1, ref vehiclesDue) : 0 : Take(m.Count, deck, ref vehiclesDue);
                members.Add(m with { Count = m.Count - gone });
                members.Add(m with { Count = gone, Condition = m.Condition | GroundCondition.Out });
            }
            members = members.Where(m => m.Count > 0).GroupBy(m => (m.DesignId, m.Condition)).OrderBy(m => m.Key.DesignId, StringComparer.Ordinal).ThenBy(m => m.Key.Condition)
                .Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Sum(x => x.Count))).ToList();
            if (members.Any(m => (m.Condition & GroundCondition.Out) == 0))
                groups.Add(g with { Members = members });
        }
        army.Groups = groups;
        army.Crossing = army.Crossing with { Room = left };
        if (groups.Count > 0)
        {
            if (lost > 0)
                Tell(cargo, at, $"{NameOf(cargo)} has lost {lost} people and vehicles with the vessels of {NameOf(entity)} that went down.");
            return;
        }
        Tell(cargo, at, $"{NameOf(cargo)} was aboard {NameOf(entity)} and is lost with it.");
        entity.Need<ArmyDB>().ServesId = -1;
        cargo.Destroy();
    }

    /// <summary>Whoever has lost the other one in the save stands where it is.</summary>
    internal static void AfterLoad(Game game)
    {
        foreach (var system in game.Systems)
            foreach (var entity in system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid).OrderBy(e => e.Id).ToList())
            {
                var army = entity.Need<ArmyDB>();
                var other = PartnerOf(entity)?.Need<ArmyDB>();
                if (army.Crossing != null && other?.ServesId != entity.Id)
                {
                    army.Crossing = null;
                    if (army.BattleId < 0)
                        army.StandAt(PlaceOf(entity, system.StarSysDateTime), system.StarSysDateTime);
                }
                if (army.ServesId >= 0 && other?.Crossing?.FlotillaId != entity.Id)
                    army.ServesId = -1;
            }
    }

    internal static void Tell(Entity army, DateTime at, string what)
        => army.Manager.Game.Events.Publish(Event.Create(EventType.SeaTransport, at, what, army.FactionOwnerID, army.Manager.ManagerID, army.Id, new List<int> { army.FactionOwnerID }));
}

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.GroundCombat;

public enum PlanetfallKind
{
    /// <summary>Boats take an army up to a ship.</summary>
    Embark,
    /// <summary>Landers bring troops down to a quiet place, whole.</summary>
    Land,
    /// <summary>Pods throw them at a place, quickly and at a price, ready to attack.</summary>
    Drop,
}

/// <summary>Troops between a ship and the ground. It is an entity of its own, so what becomes of the ship meanwhile does not touch them.</summary>
public class PlanetfallDB : BaseDataBlob
{
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<GroupState> Groups { get; internal set; } = new();
    /// <summary>Of the army that they were or will be.</summary>
    [JsonProperty] public string Name { get; internal set; } = "";
    [JsonProperty] public PlanetfallKind Kind { get; internal set; }
    [JsonProperty] public int ShipId { get; internal set; } = -1;
    [JsonProperty] public int BodyId { get; internal set; } = -1;
    /// <summary>Where they left the ground, or are to come down.</summary>
    [JsonProperty] public RoutePoint Site { get; internal set; }
    /// <summary>When they get there. An interrupt of any other time is out of date.</summary>
    [JsonProperty] public DateTime NextEvent { get; internal set; }

    public PlanetfallDB() { }

    public override object Clone() => new PlanetfallDB { Groups = new(Groups), Name = Name, Kind = Kind, ShipId = ShipId, BodyId = BodyId, Site = Site, NextEvent = NextEvent };
}

/// <summary>
/// Armies aboard ships and down again (docs/design/ground-combat-planetfall.md). An army goes up to a ship of its faction in orbit and is
/// then troops aboard (<see cref="ShipTroopsDB"/>), who can also board other ships. Landers bring them down slowly to a quiet place; drop pods
/// throw them at any place in minutes, with losses from the air, the enemy and the ground. Either way they stand there as an army
/// (<see cref="GroundArmies"/>), which meets whoever is there by the same rules as one that marched.
/// </summary>
public static class Planetfall
{
    static GroundPlanetfallRulesBlueprint RulesOf(Game game) => game.GroundCombat.Rules.Planetfall!;

    static bool IsLiving(GroupMembers m) => (m.Condition & GroundCondition.Out) == 0;
    static string NameOf(Entity entity) => entity.Need<NameDB>().DefaultName;

    // ----- room aboard -----

    /// <summary>The room that groups take up, kilograms. The dead take none.</summary>
    internal static double BerthKg(Game game, IEnumerable<GroupState> groups)
    {
        var data = game.StartingGameData;
        double Each(string designId)
        {
            var design = data.GroundDesigns[designId];
            return design.Species != "" ? RulesOf(game).BerthKgPerPerson + (GroundPowerArmour.Is(design, data) ? design.PartsIn(data).Sum(c => c.MassKg) : 0) : design.PartsIn(data).Sum(c => c.MassKg);
        }
        return groups.SelectMany(g => g.Members).Where(IsLiving).Sum(m => m.Count * Each(m.DesignId));
    }

    /// <summary>All the room that a ship has for troops, kilograms.</summary>
    internal static double CapacityKg(Entity ship)
    {
        var rules = RulesOf(ship.Manager.Game);
        return Math.Max(rules.LeastBerthKg, ship.Need<MassVolumeDB>().MassDry / 1000 * rules.BerthKgPerShipTonne);
    }

    /// <summary>What is taken of it: by those aboard, and by those on their way up.</summary>
    internal static double TakenKg(Entity ship)
    {
        var groups = ship.TryGetDataBlob<ShipTroopsDB>(out var troops) ? troops.Groups.ToList() : new();
        foreach (var flight in ship.Manager.GetAllEntitiesWithDataBlob<PlanetfallDB>().Where(f => f.IsValid).Select(f => f.Need<PlanetfallDB>()))
            if (flight.Kind == PlanetfallKind.Embark && flight.ShipId == ship.Id)
                groups.AddRange(flight.Groups);
        return BerthKg(ship.Manager.Game, groups);
    }

    // ----- what can be done -----

    /// <summary>The body that boats go to and fro from a ship, or null with the reason.</summary>
    internal static Entity? BodyBelow(Entity ship, out string reason)
    {
        reason = "";
        if (ship.Manager.Game.GroundCombat.Rules.Planetfall is not { } rules)
            reason = "The rules of this game have no landings.";
        else if (!ship.HasDataBlob<ShipInfoDB>())
            reason = "Only a ship carries troops.";
        else if (ship.HasDataBlob<WarpMovingDB>())
            reason = "The ship is in warp.";
        else if (!ship.TryGetDataBlob<PositionDB>(out var position) || position.Parent is not { } body || !body.HasDataBlob<SystemBodyInfoDB>() || !body.HasDataBlob<MassVolumeDB>())
            reason = "The ship is not in orbit of a planet or moon.";
        else if ((position.RelativePosition.Length() - GroundArmies.RadiusM(body)) / 1000 > rules.MostAltitudeKm)
            reason = FormattableString.Invariant($"The ship is too high: boats, landers and pods reach {rules.MostAltitudeKm:N0} km.");
        else if (ShipBoarding.IsFoughtOver(ship))
            reason = "The ship is fought over.";
        else
            return body;
        return null;
    }

    static bool IsLand(Entity body, RoutePoint at)
        => body.Manager.Game.GroundCombat.Rules.Clash!.GroundSpeed.GetValueOrDefault(BodySurfaces.SurfaceFor(body).Sample(at.LatitudeDeg, at.LongitudeDeg).Kind, 1) > 0;

    static IEnumerable<Entity> ColoniesNear(Entity body, RoutePoint place, double km)
        => body.ColoniesOnBody().Where(c => c.IsValid && GroundArmies.SiteOf(c) is { } site && LandRoutes.DistanceKm(place, site, GroundArmies.RadiusM(body)) <= km);

    /// <summary>The groups of hostile armies within so many km of a place, those in a battle there too.</summary>
    static int HostileGroups(Entity body, int factionId, RoutePoint place, double km, DateTime at)
    {
        var game = body.Manager.Game;
        double radius = GroundArmies.RadiusM(body);
        int groups = 0;
        foreach (var entity in body.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.IsValid && GroundArmies.BodyOf(a) == body && GroundArmies.Hostile(game, factionId, a.FactionOwnerID)))
        {
            var army = entity.Need<ArmyDB>();
            if (LandRoutes.DistanceKm(army.PlaceAt(at, GroundArmies.RulesOf(game), radius), place, radius) <= km)
                groups += army.BattleId >= 0 && body.Manager.TryGetEntityById(army.BattleId, out var battle)
                    ? battle.Need<GroundBattleDB>().Battle.Armies.First(a => a.Number == army.NumberInBattle).Groups.Count(g => !g.Withdrawn) + army.HeldInside.Count : army.Groups.Count;
        }
        return groups;
    }

    static string? Unsafe(Entity body, int factionId, RoutePoint place, DateTime at)
    {
        double km = RulesOf(body.Manager.Game).LanderClearKm;
        return ColoniesNear(body, place, km).Any(c => GroundArmies.Hostile(body.Manager.Game, factionId, c.FactionOwnerID)) || HostileGroups(body, factionId, place, km, at) > 0
            ? FormattableString.Invariant($"The enemy is within {km:0} km of that place, too near for boats and landers.") : null;
    }

    /// <summary>Why an army cannot go aboard a ship, or null when it can.</summary>
    public static string? Refusal(Entity entity, Entity ship)
    {
        if (!entity.TryGetDataBlob<ArmyDB>(out var army))
            return "Only an army goes aboard.";
        if (BodyBelow(ship, out string reason) is not { } body)
            return reason;
        if (ship.FactionOwnerID != entity.FactionOwnerID)
            return "The ship and the army are not of the same faction.";
        if (entity.Manager != ship.Manager || GroundArmies.BodyOf(entity) != body)
            return "The ship does not orbit the body that the army stands on.";
        if (army.BattleId >= 0 || army.AssaultId >= 0)
            return "The army is fighting.";
        if (army.ReadyAt != null)
            return "The army is still mustering.";
        if (army.Aboard)
            return "The army is aboard a flotilla. It has to go ashore first.";
        if (SeaTransports.CargoOf(entity) != null)
            return "The flotilla has an army aboard, which has to go ashore first.";
        var game = ship.Manager.Game;
        double needs = BerthKg(game, army.Groups), room = CapacityKg(ship), free = Math.Max(0, room - TakenKg(ship));
        if (needs > free)
            return FormattableString.Invariant($"The army needs {needs / 1000:N1} t of berths, and {free / 1000:N1} t of the ship's {room / 1000:N1} t are free.");
        var at = ship.Manager.ManagerSubpulses.NextSafeInterruptTime;
        return Unsafe(body, entity.FactionOwnerID, army.PlaceAt(at, GroundArmies.RulesOf(game), GroundArmies.RadiusM(body)), at);
    }

    /// <summary>Why the troops aboard a ship cannot be sent down to a place on the body below, or null when they can.</summary>
    public static string? Refusal(Entity ship, PlanetfallKind kind, RoutePoint to)
    {
        if (BodyBelow(ship, out string reason) is not { } body)
            return reason;
        if (!ship.TryGetDataBlob<ShipTroopsDB>(out var troops) || ColonyAssaults.Living(troops.Groups) == 0)
            return "The ship has no troops aboard.";
        if (troops.NextEvent != null)
            return "The ship's troops are on their way to board another ship.";
        if (!(Math.Abs(to.LatitudeDeg) <= 90) || !(Math.Abs(to.LongitudeDeg) <= 180))
            return "A place has a latitude from -90 to 90 and a longitude from -180 to 180 degrees.";
        // A colony may stand on the shore.
        if (!IsLand(body, to) && !ColoniesNear(body, to, 0.001).Any())
            return "Nobody can stand there: it is water, lava or cloud.";
        return kind == PlanetfallKind.Land ? Unsafe(body, ship.FactionOwnerID, to, ship.Manager.ManagerSubpulses.NextSafeInterruptTime) : null;
    }

    // ----- on the way -----

    static void SetOut(Entity ship, Entity body, PlanetfallKind kind, string name, List<GroupState> groups, RoutePoint site, double minutes, DateTime at)
    {
        var flight = Entity.Create(ship.FactionOwnerID);
        var db = new PlanetfallDB { Groups = groups, Name = name, Kind = kind, ShipId = ship.Id, BodyId = body.Id, Site = site };
        ship.Manager.AddEntity(flight, new List<BaseDataBlob> { new NameDB(name, ship.FactionOwnerID, name), db });
        Book(flight, db, at, minutes);
    }

    static void Book(Entity flight, PlanetfallDB db, DateTime at, double minutes)
    {
        db.NextEvent = at.AddSeconds(Math.Max(1, Math.Round(60 * minutes)));
        flight.Manager.ManagerSubpulses.AddEntityInterupt(db.NextEvent, nameof(PlanetfallProcessor), flight);
    }

    /// <summary>An army leaves the ground for a ship (<see cref="Refusal(Entity, Entity)"/> was null).</summary>
    internal static void Embark(Entity entity, Entity ship)
    {
        var game = ship.Manager.Game;
        var at = ship.Manager.ManagerSubpulses.NextSafeInterruptTime;
        var army = entity.Need<ArmyDB>();
        var body = GroundArmies.BodyOf(entity);
        string name = NameOf(entity);
        var groups = army.Groups.Where(g => g.Members.Any(IsLiving)).Select(g => ColonyAssaults.Rested(g, army.RouteStarted, at, game.GroundCombat.Runner)).ToList();
        SeaTransports.GivesUp(entity, at);
        SetOut(ship, body, PlanetfallKind.Embark, name, groups, army.PlaceAt(at, GroundArmies.RulesOf(game), GroundArmies.RadiusM(body)), RulesOf(game).EmbarkMinutes, at);
        Tell(ship, at, $"{name} leaves {NameOf(body)} to go aboard {NameOf(ship)}.");
        entity.Destroy();
    }

    /// <summary>All troops aboard a ship go down (<see cref="Refusal(Entity, PlanetfallKind, RoutePoint)"/> was null).</summary>
    internal static void Launch(Entity ship, PlanetfallKind kind, RoutePoint to)
    {
        var game = ship.Manager.Game;
        var rules = RulesOf(game);
        var at = ship.Manager.ManagerSubpulses.NextSafeInterruptTime;
        var body = BodyBelow(ship, out _)!;
        var troops = ship.Need<ShipTroopsDB>();
        var groups = troops.Groups.Where(g => g.Members.Any(IsLiving)).Select((g, i) => ColonyAssaults.Rearmed(ColonyAssaults.Rested(g, troops.Since, at, game.GroundCombat.Runner), game.GroundCombat.Runner) with { Id = i + 1 }).ToList();
        string name = troops.ArmyName.Length > 0 ? troops.ArmyName : NameOf(ship) + " landing force";
        (troops.Groups, troops.ArmyName) = (new(), "");
        SetOut(ship, body, kind, name, groups, to, kind == PlanetfallKind.Drop ? rules.PodMinutes : rules.LanderMinutes, at);
        Tell(ship, at, $"{NameOf(ship)} {(kind == PlanetfallKind.Drop ? "drops" : "lands")} {name} on {NameOf(body)}: {ColonyAssaults.Living(groups)} people and vehicles.");
    }

    /// <summary>They are there: aboard, or on the ground.</summary>
    internal static void Arrive(Entity flight, DateTime at)
    {
        if (!flight.IsValid || !flight.TryGetDataBlob<PlanetfallDB>(out var db) || db.NextEvent != at)
            return;
        if (!flight.Manager.TryGetEntityById(db.BodyId, out var body) || !body.IsValid)
            flight.Destroy();
        else if (db.Kind == PlanetfallKind.Embark)
            ComeAboard(flight, db, body, at);
        else
            ComeDown(flight, db, body, at);
    }

    static void ComeAboard(Entity flight, PlanetfallDB db, Entity body, DateTime at)
    {
        if (!flight.Manager.TryGetEntityById(db.ShipId, out var ship) || !ship.IsValid || ship.FactionOwnerID != flight.FactionOwnerID || BodyBelow(ship, out _) != body)
        {
            // There is nothing to come aboard: back to where they started.
            db.Kind = PlanetfallKind.Land;
            Book(flight, db, at, RulesOf(flight.Manager.Game).LanderMinutes);
            Tell(flight, at, $"{db.Name} could not go aboard its ship and returns to {NameOf(body)}.");
            return;
        }
        var troops = ShipBoarding.TroopsOf(ship);
        if (troops.Groups.Count == 0)
            troops.ArmyName = db.Name;
        troops.Groups = SupportTrucks.Together(troops.Groups, db.Groups);
        troops.Since = at;
        Tell(ship, at, $"{db.Name} is aboard {NameOf(ship)}.");
        flight.Destroy();
    }

    /// <summary>So far from a place on the ground, east and north.</summary>
    internal static RoutePoint Beside(RoutePoint place, double eastM, double northM, double radiusM)
    {
        double latitude = Math.Clamp(place.LatitudeDeg + northM / radiusM * 180 / Math.PI, -89, 89);
        double longitude = place.LongitudeDeg + eastM / (radiusM * Math.Cos(latitude * Math.PI / 180)) * 180 / Math.PI;
        return new RoutePoint(latitude, longitude - 360 * Math.Floor((longitude + 180) / 360));
    }

    /// <summary>
    /// They stand on the ground as an army, near where they were sent. Those from pods go on to that place by themselves when they came down
    /// too far from it to meet whoever is there.
    /// </summary>
    static void ComeDown(Entity flight, PlanetfallDB db, Entity body, DateTime at)
    {
        var game = flight.Manager.Game;
        var rules = RulesOf(game);
        bool drop = db.Kind == PlanetfallKind.Drop;
        int factionId = flight.FactionOwnerID;
        double radius = GroundArmies.RadiusM(body);
        var random = new Pcg32Random(SeedTree.Derive(SeedTree.Derive(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "planetfall", at.Ticks), "body", NameOf(body)), "army", db.Name));

        // On a small moon no further than a small part of the way round it.
        var (east, north) = KineticBallistics.RollRounds(random, 1, Math.Min(1000 * (drop ? rules.PodScatterKm : rules.LanderScatterKm), radius / 20))[0];
        var place = Beside(db.Site, east, north, radius);
        // Whoever would come down in the water steers for the place itself as far as it takes.
        for (int i = 0; i < 6 && !IsLand(body, place); i++)
            place = Beside(db.Site, east /= 2, north /= 2, radius);
        if (!IsLand(body, place))
            place = db.Site;

        int before = ColonyAssaults.Living(db.Groups);
        var groups = drop ? Dropped(db.Groups, LossChance(body, factionId, db.Site, at), game, random) : db.Groups;
        var hostile = ColoniesNear(body, db.Site, rules.AntiAirKm).Select(c => c.FactionOwnerID).Where(f => GroundArmies.Hostile(game, factionId, f)).Distinct().ToList();
        string where = (ColoniesNear(body, db.Site, GroundArmies.RulesOf(game).ContactKm).OrderBy(c => c.Id).FirstOrDefault() is { } colony ? $"at {NameOf(colony)} " : "") + $"on {NameOf(body)}";
        flight.Destroy();
        if (groups.Count == 0)
        {
            Tell(body, at, $"Nobody of {db.Name} came down alive {where}.", factionId, hostile);
            return;
        }
        var home = body.ColoniesOnBody().Where(c => c.IsValid && c.FactionOwnerID == factionId && GroundArmies.SiteOf(c) != null)
            .OrderBy(c => LandRoutes.DistanceKm(place, GroundArmies.SiteOf(c)!.Value, radius)).ThenBy(c => c.Id).FirstOrDefault();
        var army = GroundArmies.Place(factionId, body, place, db.Name, groups, drop ? ArmyPosture.Attack : ArmyPosture.Defend, home?.Id ?? -1, at);
        double missedKm = LandRoutes.DistanceKm(place, db.Site, radius);
        Tell(army, at, drop
            ? FormattableString.Invariant($"{db.Name} has dropped {where}, {missedKm:0.0} km from its mark. It lost {before - ColonyAssaults.Living(groups)} of {before} people and vehicles on the way down.")
            : $"{db.Name} has landed {where}.", factionId, hostile);
        if (missedKm > GroundArmies.RulesOf(game).ContactKm)
            GroundArmies.March(army, db.Site, at);
    }

    /// <summary>The chance that one in a pod does not get down alive: the air, the fire of the enemy near the place, and the hard landing.</summary>
    internal static double LossChance(Entity body, int factionId, RoutePoint place, DateTime at)
    {
        const double earthAirKgM3 = 1.225;
        var game = body.Manager.Game;
        var rules = RulesOf(game);
        double colonies = ColoniesNear(body, place, rules.AntiAirKm).Count(c => GroundArmies.Hostile(game, factionId, c.FactionOwnerID));
        double fire = rules.AntiAirLossPerGroup * (HostileGroups(body, factionId, place, rules.AntiAirKm, at) + colonies * rules.AntiAirGroupsOfColony);
        double air = rules.PodAirLossChance * Math.Min(1, (EntryAir.Of(body)?.SurfaceDensityKgM3 ?? 0) / earthAirKgM3);
        return 1 - (1 - Math.Min(rules.MostAntiAirLossChance, fire)) * (1 - air) * (1 - rules.PodLossChance);
    }

    static List<GroupState> Dropped(List<GroupState> groups, double lossChance, Game game, Pcg32Random random)
    {
        var rules = RulesOf(game);
        double hurt = lossChance + (1 - lossChance) * rules.PodHurtChance;
        GroundCondition After(GroupMembers m)
        {
            double roll = random.NextDouble();
            return !IsLiving(m) || roll >= hurt ? m.Condition
                : m.Condition | (roll < lossChance ? GroundCondition.Out : game.StartingGameData.GroundDesigns[m.DesignId].Species != "" ? GroundCondition.CrewHurt : GroundCondition.MobilityOut);
        }
        return groups.Select(g => g with
        {
            Morale = Math.Max(0, g.Morale - rules.PodMoraleCost),
            Members = g.Members.SelectMany(m => Enumerable.Repeat(m, m.Count)).Select(m => (m.DesignId, Condition: After(m))).GroupBy(m => m)
                .OrderBy(m => m.Key.DesignId, StringComparer.Ordinal).ThenBy(m => m.Key.Condition).Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Count())).ToList(),
        }).Where(g => g.Members.Any(IsLiving)).Select(g => GroundRations.Carried(g, game.GroundCombat.Runner)).ToList();
    }

    static void Tell(Entity about, DateTime at, string what) => Tell(about, at, what, about.FactionOwnerID, new List<int>());

    /// <param name="others">Those besides the faction itself who see it happen.</param>
    static void Tell(Entity about, DateTime at, string what, int factionId, List<int> others)
        => about.Manager.Game.Events.Publish(Event.Create(EventType.Planetfall, at, what, factionId, about.Manager.ManagerID, about.Id, others.Prepend(factionId).ToList()));
}

/// <summary>Runs when troops come aboard or down (<see cref="PlanetfallDB.NextEvent"/>).</summary>
public class PlanetfallProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => Planetfall.Arrive(entity, atDateTime);
}

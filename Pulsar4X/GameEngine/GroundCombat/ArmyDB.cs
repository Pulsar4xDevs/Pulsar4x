using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// An army on a body's surface (its <see cref="Pulsar4X.Movement.PositionDB"/> parent). It stores the route it is on and when it set out;
/// where it is follows from the clock (<see cref="PlaceAt"/>). <see cref="GroundArmies"/> moves it from one event to the next.
/// </summary>
public class ArmyDB : BaseDataBlob
{
    /// <summary>The colony it belongs to and goes home to, or -1. Supplies it gets at any colony of its faction (<see cref="GroundFuel.ColonyAt(Entity, DateTime)"/>).</summary>
    [JsonProperty] public int HomeColonyId { get; internal set; } = -1;

    /// <summary>Its groups; none while they are in a battle (<see cref="BattleArmy.Groups"/>, and <see cref="HeldInside"/>).</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<GroupState> Groups { get; internal set; } = new();

    [JsonProperty] public ArmyPosture Posture { get; internal set; } = ArmyPosture.Defend;

    /// <summary>The points it marches through, from where it set out at <see cref="RouteStarted"/>; a single one is where it has stood since then.</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<RoutePoint> Route { get; internal set; } = new();
    [JsonProperty] public DateTime RouteStarted { get; internal set; }

    /// <summary>How fast it goes over open and level ground, fixed when it sets out (<see cref="GroundTransports.KmPerDay"/>); 0 for the pace on foot.</summary>
    [JsonProperty] public double KmPerDay { get; internal set; }

    /// <summary>How far along <see cref="Route"/> its vehicles have burnt fuel for (<see cref="GroundFuel.Settle"/>). Null in a save from before marches took fuel.</summary>
    [JsonProperty] public double? FuelPaidKm { get; internal set; }

    /// <summary>Until when its soldiers have eaten (<see cref="GroundFuel.Day"/>). Null before the first day.</summary>
    [JsonProperty] public DateTime? FedAt { get; internal set; }

    /// <summary>There is no colony of its faction on the body that it can reach, as of the last look (<see cref="ArmyHomes.Look"/>).</summary>
    [JsonProperty] public bool Homeless { get; internal set; }
    /// <summary>Its people are deserting, and how many are to go besides those who have: less than one, or than a vehicle's crew.</summary>
    [JsonProperty] public bool Deserting { get; internal set; }
    [JsonProperty] internal double DesertersDue { get; set; }

    /// <summary>
    /// How it gets on along <see cref="Route"/> over the ground there, fixed when it sets out (<see cref="GroundArmies.SetOut"/>). Null for one that
    /// stands, and for one that goes at <see cref="KmPerDay"/> all the way, as in a save or with data from before there was this.
    /// </summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public MarchProfile? Profile { get; internal set; }

    /// <summary>The road from its home to the battle it is in, or null when there is none.</summary>
    [JsonProperty("SupplyRoute"), JsonConverter(typeof(GroundBattleJson))] public List<RoutePoint>? RoadFromHome { get; internal set; }

    /// <summary>The entity of the battle it is in, or -1, and its number there (<see cref="BattleArmy.Number"/>).</summary>
    [JsonProperty] public int BattleId { get; internal set; } = -1;
    [JsonProperty] public int NumberInBattle { get; internal set; }

    /// <summary>The colony it is fighting in (<see cref="InteriorFightDB"/>), or -1. Its groups are meanwhile kept as they went in.</summary>
    [JsonProperty] public int AssaultId { get; internal set; } = -1;

    /// <summary>When it stands ready, while it is still mustering at its colony; until then it neither marches nor fights. Null for an army that is ready.</summary>
    [JsonProperty] public DateTime? ReadyAt { get; internal set; }

    /// <summary>Where it was going when it came to the battle, or will go when it is ready.</summary>
    [JsonProperty] public RoutePoint? GoesOnTo { get; internal set; }

    /// <summary>How it gets across the sea with a flotilla, from the order on until it is ashore (<see cref="SeaTransports"/>); null for one that needs none.</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public SeaCrossing? Crossing { get; internal set; }

    /// <summary>The army that this flotilla fetches or carries, or -1: the other end of its <see cref="Crossing"/>.</summary>
    [JsonProperty] public int ServesId { get; internal set; } = -1;

    /// <summary>The army that it is on its way to and becomes part of there, or will when it is ready (<see cref="Reinforcements"/>), or -1.</summary>
    [JsonProperty] public int ReinforcesId { get; internal set; } = -1;

    /// <summary>The colony that it has sallied out from, and goes back to when no enemy is left near that (<see cref="Garrisons"/>), or -1.</summary>
    [JsonProperty] public int SallyFromId { get; internal set; } = -1;

    /// <summary>While some of a garrison fight in positions outside its colony (<see cref="Garrisons.TakesPositions"/>): that colony, else -1.</summary>
    [JsonProperty] public int OutsideOf { get; internal set; } = -1;

    /// <summary>And the groups that are inside meanwhile, and in no battle. One whose vehicles are outside has the id of those there.</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<GroupState> HeldInside { get; internal set; } = new();

    /// <summary>The colony that its people have been driven back into from outside, and stay in while the enemy is there (<see cref="Garrisons.GoesOutAgain"/>), or -1.</summary>
    [JsonProperty] public int DrivenInAt { get; internal set; } = -1;

    /// <summary>It is aboard a flotilla. It is wherever that is, on the same route, and meets nobody.</summary>
    [JsonIgnore] public bool Aboard => Crossing is { Aboard: true };

    /// <summary>It has got away from a battle, and meets nobody before this.</summary>
    [JsonProperty] public DateTime NoContactBefore { get; internal set; }

    /// <summary>When something next happens to it. An interrupt of any other time is out of date.</summary>
    [JsonProperty] internal DateTime? NextEvent { get; set; }

    [JsonIgnore] public bool Marching => Route.Count > 1;

    internal double Pace(GroundBattleRulesBlueprint rules) => KmPerDay > 0 ? KmPerDay : rules.MarchKmPerDay;

    /// <summary>Km a day that it never goes faster than.</summary>
    internal double Fastest(GroundBattleRulesBlueprint rules) => Profile?.Fastest() ?? Pace(rules);

    /// <summary>It stands at a place from a time on, and is on no road any more.</summary>
    internal void StandAt(RoutePoint place, DateTime at) => (Route, RouteStarted, Profile, FuelPaidKm) = (new() { place }, at, null, 0);

    /// <summary>How far along the route it is. Past the end it can be more than the route is long.</summary>
    internal double MarchedKm(DateTime at, GroundBattleRulesBlueprint rules)
    {
        double days = Math.Max(0, (at - RouteStarted).TotalDays);
        return Profile?.KmAfter(days) ?? days * Pace(rules);
    }

    /// <summary>The inverse: how long it takes for so many km of the route.</summary>
    internal double DaysTo(double km, GroundBattleRulesBlueprint rules) => Profile?.DaysTo(km) ?? km / Pace(rules);

    public RoutePoint PlaceAt(DateTime at, GroundBattleRulesBlueprint rules, double radiusM) => LandRoutes.At(Route, MarchedKm(at, rules), radiusM);

    /// <summary>What it has yet to go of the route: from its place on, through the points ahead, to the end.</summary>
    internal List<RoutePoint> RouteLeft(DateTime at, GroundBattleRulesBlueprint rules, double radiusM) => LandRoutes.Rest(Route, MarchedKm(at, rules), radiusM);

    /// <summary>The whole second in which it reaches the end of its route.</summary>
    internal DateTime ArrivesAt(GroundBattleRulesBlueprint rules, double radiusM)
        => RouteStarted.AddSeconds(Math.Ceiling((Profile?.Days ?? LandRoutes.LengthKm(Route, radiusM) / Pace(rules)) * 86400));

    public ArmyDB() { }

    public override object Clone() => new ArmyDB
    {
        HomeColonyId = HomeColonyId, Groups = new(Groups), Posture = Posture, Route = new(Route), RouteStarted = RouteStarted, KmPerDay = KmPerDay, Profile = Profile,
        RoadFromHome = RoadFromHome == null ? null : new(RoadFromHome), BattleId = BattleId, NumberInBattle = NumberInBattle, GoesOnTo = GoesOnTo,
        NoContactBefore = NoContactBefore, NextEvent = NextEvent, ReadyAt = ReadyAt, AssaultId = AssaultId, Crossing = Crossing, ServesId = ServesId, ReinforcesId = ReinforcesId, SallyFromId = SallyFromId, FuelPaidKm = FuelPaidKm, FedAt = FedAt,
        Homeless = Homeless, Deserting = Deserting, DesertersDue = DesertersDue,
        OutsideOf = OutsideOf, HeldInside = new(HeldInside), DrivenInAt = DrivenInAt,
    };
}

/// <summary>A ground battle at a place on a body's surface. It belongs to nobody, and stays for a while after it is over, for its log.</summary>
public class GroundBattleDB : BaseDataBlob
{
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public GroundBattle Battle { get; internal set; } = new();
    [JsonProperty] public RoutePoint Site { get; internal set; }
    /// <summary>The faction that each side's first army was of.</summary>
    [JsonProperty] public int[] Factions { get; internal set; } = { -1, -1 };
    /// <summary>When its window next opens or closes, or, when it is over, when it is forgotten.</summary>
    [JsonProperty] internal DateTime? NextEvent { get; set; }
    /// <summary>Salvos that have come down on it: the next one's scatter is drawn with this.</summary>
    [JsonProperty] internal int SalvosLanded { get; set; }

    public GroundBattleDB() { }

    public override object Clone() => new GroundBattleDB
    {
        Battle = GroundBattleJson.Copy(Battle), Site = Site, Factions = (int[])Factions.Clone(), NextEvent = NextEvent, SalvosLanded = SalvosLanded,
    };
}

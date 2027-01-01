using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Api;

/// <summary>So many of something, by name.</summary>
public sealed record GroundCountView(string Name, int Count);

/// <summary>What a faction has on the ground and knows of there: its armies, the battles it has a side in, and what it can raise and send where.</summary>
/// <param name="Reason">Empty on success; why there is nothing otherwise.</param>
public sealed record GroundForcesView(IReadOnlyList<GroundArmyView> Armies, IReadOnlyList<GroundBattleView> Battles, IReadOnlyList<GroundSiteView> Sites,
    IReadOnlyList<GroundGroupDesignView> GroupDesigns, IReadOnlyList<GroundFleetView> Fleets, string Reason)
{
    public static GroundForcesView None(string reason) => new(Array.Empty<GroundArmyView>(), Array.Empty<GroundBattleView>(), Array.Empty<GroundSiteView>(),
        Array.Empty<GroundGroupDesignView>(), Array.Empty<GroundFleetView>(), reason);

    /// <summary>What an army can be raised from besides single groups.</summary>
    public IReadOnlyList<GroundFormationView> Formations { get; init; } = Array.Empty<GroundFormationView>();
    /// <summary>Colonies that are or were assaulted, lie in ruins or are occupied, and ships that are or were boarded: those still fought over first, then the latest.</summary>
    public IReadOnlyList<GroundSiegeView> Sieges { get; init; } = Array.Empty<GroundSiegeView>();
    /// <summary>The faction's ships with troops aboard, and those whose troops are away in another ship.</summary>
    public IReadOnlyList<GroundTroopShipView> TroopShips { get; init; } = Array.Empty<GroundTroopShipView>();
    /// <summary>Troops on their way up to a ship or down from one, the next to get there first.</summary>
    public IReadOnlyList<GroundFlightView> Flights { get; init; } = Array.Empty<GroundFlightView>();
    /// <summary>The faction's colonies that have an airfield.</summary>
    public IReadOnlyList<GroundAirbaseView> Airbases { get; init; } = Array.Empty<GroundAirbaseView>();
    public GroundRaisingView Raising { get; init; } = new(true, 0, 1, 1, 1, 1);
    /// <summary>What the unit designer has to choose from: components, the species a soldier can be of (id and name), and the designs there are.</summary>
    public IReadOnlyList<GroundComponentView> Components { get; init; } = Array.Empty<GroundComponentView>();
    /// <summary>What new ground kit can be made from.</summary>
    public IReadOnlyList<GroundKitTemplateView> KitTemplates { get; init; } = Array.Empty<GroundKitTemplateView>();
    /// <summary>What can be set on a component once it is in a design (<see cref="GroundComponentView.Fitting"/>).</summary>
    public IReadOnlyList<GroundKitTemplateView> Fittings { get; init; } = Array.Empty<GroundKitTemplateView>();
    public IReadOnlyList<(string Id, string Name)> Species { get; init; } = Array.Empty<(string, string)>();
    /// <summary>What the armour of a hull (<see cref="GroundCustomHullSpec"/>) can be made of, and why the faction cannot make it yet: the research that it lacks, empty when it can.</summary>
    public IReadOnlyList<(string Id, string Name, string Locked, bool OutOfSight)> HullMaterials { get; init; } = Array.Empty<(string, string, string, bool)>();
    /// <summary>The planets and moons that a design can be looked at for: the faction's homeworld first, then its other worlds, the standard ones, and the rest that it knows.</summary>
    public IReadOnlyList<GroundWorldView> Worlds { get; init; } = Array.Empty<GroundWorldView>();
    public IReadOnlyList<GroundDesignView> Designs { get; init; } = Array.Empty<GroundDesignView>();

    /// <summary>The slowest of some unit designs, by id: a group of them stays together, at its speed. Null when there is none of them.</summary>
    public GroundDesignView? Slowest(IEnumerable<string> units) => Designs.Where(d => units.Contains(d.Id)).MinBy(d => d.SpeedMs);

    /// <summary>How fast an army marches on the map when some of it walks, and when everybody rides or drives, in km a day.</summary>
    public double MarchKmPerDay { get; init; }
    public double MountedMarchKmPerDay { get; init; }

    /// <summary>The names of the goods that armies cost, by cargo id.</summary>
    public IReadOnlyDictionary<string, string> GoodNames { get; init; } = new Dictionary<string, string>();
}

/// <summary>A ship whose ground troops can be sent to board another.</summary>
/// <param name="Doing">What the troops do, in words.</param>
/// <param name="BoardsId">The ship they are in or on their way to, or -1.</param>
/// <param name="Targets">Hostile ships in sight, the nearest first.</param>
public sealed record GroundTroopShipView(int ShipId, string Name, IReadOnlyList<GroundCountView> Groups, int Fit, int Strength, string Doing, int BoardsId, IReadOnlyList<GroundBoardingTargetView> Targets)
{
    /// <summary>The body it orbits low enough for its troops to go down, or -1 with the reason.</summary>
    public int BodyId { get; init; } = -1;
    public string BodyName { get; init; } = "";
    public string NoLanding { get; init; } = "";
    /// <summary>Places there that are worth naming: colonies, battles and armies. They can go down anywhere else as well.</summary>
    public IReadOnlyList<GroundLandingView> Landings { get; init; } = Array.Empty<GroundLandingView>();
    /// <summary>The weight of troops and vehicles it can carry, and what is taken of it.</summary>
    public double RoomKg { get; init; }
    public double TakenKg { get; init; }
}

/// <summary>A place on a body that troops can be sent down to from orbit.</summary>
/// <param name="LandRefusal">Why landers cannot go there now; empty when they can. <paramref name="DropRefusal"/> the same for drop pods.</param>
/// <param name="DropLoss">The share of those in pods who are not expected to get down alive.</param>
public sealed record GroundLandingView(string Name, double LatitudeDeg, double LongitudeDeg, string LandRefusal, string DropRefusal, double DropLoss);

/// <summary>Troops between a ship and the ground.</summary>
/// <param name="Doing">What they are on their way to, in words.</param>
public sealed record GroundFlightView(int Id, string Name, string BodyName, string Doing, DateTime Arrives, IReadOnlyList<GroundCountView> Groups, int Strength);

/// <summary>A ship that could take an army aboard.</summary>
/// <param name="Refusal">Why it cannot now; empty when it can.</param>
public sealed record GroundEmbarkView(int ShipId, string Name, string Refusal);

/// <summary>A flotilla that could take an army across the sea.</summary>
/// <param name="Id">Of the army that it is itself.</param>
/// <param name="Seats">Soldiers it has room for, and <paramref name="DeckKg"/> the weight of vehicles and guns.</param>
/// <param name="Refusal">Why the army cannot go aboard now; empty when it can.</param>
public sealed record GroundFlotillaView(int Id, string Name, int Seats, double DeckKg, string Refusal);

/// <param name="Refusal">Why it cannot be boarded now; empty when it can.</param>
public sealed record GroundBoardingTargetView(int ShipId, string Name, double DistanceKm, string Refusal);

/// <summary>What raising an army takes besides the goods and people of its groups.</summary>
/// <param name="Free">Nothing at all, and it is ready at once: the Space Master's switch, or game data without a price.</param>
/// <param name="MostPeopleInGroup">Of a design that is a person; <paramref name="MostVehiclesInGroup"/> of any other.</param>
public sealed record GroundRaisingView(bool Free, double BaseDays, double KitTonnesPerDay, double MostShareOfPeople, int MostPeopleInGroup, int MostVehiclesInGroup)
{
    public int MostGroupsInArmy { get; init; } = 60;

    /// <summary>Until an army with this much kit is ready.</summary>
    public double Days(double kitKg) => Free ? 0 : BaseDays + kitKg / 1000 / KitTonnesPerDay;
}

/// <summary>What a ground component is. As the game data have it.</summary>
public enum GroundPartKind
{
    Hull,
    WornArmour,
    Engine,
    RunningGear,
    Gun,
    Ammunition,
    Crew,
    Cargo,
    Sensor,
    /// <summary>Optics, the gear of an observer, a medic or a mechanic, and supplies for others: what any unit can take along.</summary>
    Equipment,
    /// <summary>Wings, rotors or thrusters: with them it is an aircraft.</summary>
    Lift,
    /// <summary>A propeller or a jet exhaust.</summary>
    Propulsion,
    /// <summary>With it a person is power armour. This and those that follow, up to <see cref="WeaponMount"/>, are for power armour only.</summary>
    PoweredFrame,
    PowerPack,
    Actuators,
    PoweredShell,
    LifeSupport,
    WeaponMount,
    /// <summary>Fuel for the engine of a vehicle, or for other vehicles.</summary>
    FuelTank,
    /// <summary>What gives an electric motor its power.</summary>
    PowerSupply,
    /// <summary>What a beast has in place of a crew.</summary>
    Nerve,
}

/// <summary>What kind of engine a component is. The first three drive vehicles and turn propellers; the others are for aircraft.</summary>
public enum GroundDrive
{
    /// <summary>No engine, or one of a mod that is none of these.</summary>
    None,
    Combustion,
    GasTurbine,
    Electric,
    Jet,
    Turboshaft,
    /// <summary>It feeds lift thrusters.</summary>
    Rocket,
}

/// <summary>How a component moves a unit, or holds it up in the air.</summary>
public enum GroundMover
{
    /// <summary>Not at all, or as wheels and tracks do.</summary>
    None,
    Legs,
    Boat,
    HoverSkirt,
    ThrustFans,
    SwimDrive,
    Wings,
    Rotors,
    FanPods,
    FlappingWings,
    Thrusters,
    Propeller,
    JetExhaust,
}

/// <param name="ForSoldiers">A soldier wears or carries it; otherwise it goes in a vehicle.</param>
/// <param name="Text">What it does, in a line.</param>
/// <param name="WornOn">For worn armour, the areas of the body it covers, in words ("Head", "Torso and limbs"); empty for the rest.</param>
/// <param name="ComesWithGun">Rounds for a gun: a design that names none gets its guns' standard load (but see <see cref="GroundDesignSpec.AmmoPickedFor"/>).</param>
public sealed record GroundComponentView(string Id, string Name, GroundPartKind Kind, double MassKg, bool ForSoldiers, string Text, string WornOn = "", bool ComesWithGun = false)
{
    /// <summary>Power armour can have it: its own parts, what a soldier carries, and light guns of vehicles.</summary>
    public bool ForPowerArmour { get; init; }
    /// <summary>For a gun: the ids of the ammunition there is for it.</summary>
    public IReadOnlyList<string> Ammunition { get; init; } = Array.Empty<string>();
    /// <summary>For equipment: it makes its unit a forward observer.</summary>
    public bool Observer { get; init; }
    /// <summary>For equipment: what it holds for others.</summary>
    public double SupplyPoints { get; init; }
    /// <summary>For equipment: kilograms of food and water, for people only.</summary>
    public double RationsKg { get; init; }
    /// <summary>For equipment: how many people it lets a medic look after, and how many vehicles a mechanic.</summary>
    public double MedicalCare { get; init; }
    public double RepairSkill { get; init; }
    /// <summary>Its size in a vehicle: along, across and up, metres. All 0 for what a soldier has.</summary>
    public IReadOnlyList<double> SizeM { get; init; } = Array.Empty<double>();
    public double HitPoints { get; init; }
    /// <summary>What it is made of, by the id of the material; empty when that does not matter.</summary>
    public string Material { get; init; } = "";
    /// <summary>Designed by a player's faction and not part of the game data.</summary>
    public bool Yours { get; init; }
    /// <summary>
    /// The template and values of a designed weapon or engine; empty for all else. Its ammunition has no template. For a stock one the values are those that
    /// come nearest to it, and what it really is stands in <see cref="Facts"/>.
    /// </summary>
    public string Template { get; init; } = "";
    public IReadOnlyDictionary<string, double> TemplateValues { get; init; } = new Dictionary<string, double>();
    /// <summary>Which of <see cref="GroundForcesView.Fittings"/> it is adjusted by on a unit (<see cref="GroundDesignSpec.Fittings"/>); empty when there is nothing to adjust.</summary>
    public string Fitting { get; init; } = "";
    public GroundDrive Drive { get; init; }
    public GroundMover Mover { get; init; }
    /// <summary>For a gun: a machine gun beside the main gun of a vehicle.</summary>
    public bool Secondary { get; init; }
    /// <summary>For a shell of power armour: the ids of the areas of the body that it is on, each of which has one shell.</summary>
    public IReadOnlyList<string> Covers { get; init; } = Array.Empty<string>();
    /// <summary>It moves a unit on water.</summary>
    public bool ForWater { get; init; }
    /// <summary>An engine or a fuel cell that burns fuel from a tank beside it.</summary>
    public bool BurnsFuel { get; init; }
    /// <summary>An electric motor, which needs a power supply.</summary>
    public bool NeedsPower { get; init; }
    /// <summary>A tank whose fuel is for other vehicles.</summary>
    public bool ForOthers { get; init; }
    /// <summary>Another component does all that this one can, once it is adjusted: it is not offered, and designs that have it keep it.</summary>
    public bool Superseded { get; init; }
    /// <summary>Why the faction cannot build it yet: the research that it lacks. Empty when it can. A design can have it all the same, unless it is <see cref="OutOfSight"/>.</summary>
    public string Locked { get; init; } = "";
    /// <summary>It waits for a tech that is not in the faction's research list yet: no list shows it. Never so for one's own.</summary>
    public bool OutOfSight { get; init; }
    /// <summary>As <see cref="GroundDesignView.Deleted"/>.</summary>
    public bool Deleted { get; init; }
    /// <summary>As <see cref="GroundDesignView.Obsolete"/>.</summary>
    public bool Obsolete { get; init; }
    /// <summary>For one with a template: what it is, under the same names as <see cref="GroundKitStats.Facts"/>.</summary>
    public IReadOnlyList<GroundStatView> Facts { get; init; } = Array.Empty<GroundStatView>();
    /// <summary>What research does for it: each tech with the level that the faction has. <see cref="MedicalCare"/> and the others are with that.</summary>
    public IReadOnlyList<GroundStatView> Techs { get; init; } = Array.Empty<GroundStatView>();
    /// <summary>A weapon or engine of the game data that opens in the designer, to compare with and to make one's own from.</summary>
    public bool Stock => !Yours && Template.Length > 0;
}

/// <summary>What a kind of ground weapon can be made of, or what can be set on an engine or another part of a unit (<see cref="GroundKitSpec"/>).</summary>
/// <param name="Presets">Sets of values to start from.</param>
public sealed record GroundKitTemplateView(string Id, string Name, string Kind, string Description, IReadOnlyList<GroundKitPropertyView> Properties, IReadOnlyList<GroundKitPresetView> Presets)
{
    /// <summary>For the fitting of a component: the most that a design takes of it. Null: any number.</summary>
    public int? Most { get; init; }
    /// <summary>With <see cref="PairOnly"/>: the fewest that there is, and how many of it are the pair as it comes.</summary>
    public int Least { get; init; } = 1;
    public int Standard { get; init; } = 1;
    /// <summary>However many are taken, they are one pair, and more of them make it longer.</summary>
    public bool PairOnly { get; init; }
    /// <summary>What the slider for the number of it is called, and what it says; empty for none.</summary>
    public string CountName { get; init; } = "";
    public string CountText { get; init; } = "";
    /// <summary>As <see cref="GroundComponentView.Locked"/>, for all that is made from it.</summary>
    public string Locked { get; init; } = "";
    /// <summary>As <see cref="GroundComponentView.OutOfSight"/>.</summary>
    public bool OutOfSight { get; init; }
}

/// <param name="Options">For a choice: what there is to choose from, and the value is the place in this list. Empty for a slider.</param>
/// <param name="Toggle">It is off (0) or on (1).</param>
/// <param name="Log">Equal steps of the slider multiply the value.</param>
public sealed record GroundKitPropertyView(string Id, string Name, string Description, string Unit, double Min, double Max, double Step, double Default, bool Log, bool Toggle, IReadOnlyList<string> Options)
{
    /// <summary>Each of the part on a unit can have a value of its own (<see cref="GroundDesignSpec.OwnKey"/>).</summary>
    public bool Each { get; init; }
    /// <summary>The values that wait for research, those that ask for most first.</summary>
    public IReadOnlyList<GroundKitLockView> Locks { get; init; } = Array.Empty<GroundKitLockView>();

    /// <summary>Why the faction cannot build something with this value yet; empty when it can.</summary>
    public string LockedAt(double value) => Locks.FirstOrDefault(l => l.AppliesTo(value))?.Reason ?? "";

    /// <summary>The value cannot be set at all: it waits for a tech that is not in the faction's research list yet.</summary>
    public bool OutOfSightAt(double value) => Locks.Any(l => !l.InSight && l.AppliesTo(value));
}

/// <param name="Over">The values above this are locked.</param>
/// <param name="Option">For a choice: only this one is.</param>
/// <param name="Reason">"Calibre over 57 mm: Requires Heavy Ordnance (level 2)".</param>
public sealed record GroundKitLockView(double Over, int? Option, string Reason)
{
    /// <summary>The tech is in the faction's research list: the value can be set and the design saved, and it cannot be built yet.</summary>
    public bool InSight { get; init; }

    public bool AppliesTo(double value) => Option is { } option ? value == option : value > Over;
}

public sealed record GroundKitPresetView(string Name, IReadOnlyDictionary<string, double> Values);

/// <summary>A weapon or engine as a player has set it up.</summary>
/// <param name="Values">By <see cref="GroundKitPropertyView.Id"/>; one that is not here has its default.</param>
public sealed record GroundKitSpec(string Name, string Template, IReadOnlyDictionary<string, double> Values);

/// <summary>What a weapon or engine would be like.</summary>
/// <param name="Problem">Empty when it can be saved.</param>
/// <param name="ForSoldiers">A soldier can carry it; otherwise it goes in a vehicle.</param>
/// <param name="MassKg">Of a weapon alone, and of an engine with its fuel.</param>
/// <param name="Stats">In the section Kit, and for a weapon Rounds.</param>
/// <param name="Goods">What it takes to build, kilograms by cargo id.</param>
public sealed record GroundKitStats(string Problem, bool ForSoldiers, double MassKg, IReadOnlyList<GroundStatView> Stats, IReadOnlyDictionary<string, double> Goods)
{
    /// <summary>What each of its rounds does, in the order of the section Rounds: hits from ahead on <see cref="DamageTargets"/> in the open.</summary>
    public IReadOnlyList<GroundRoundDamageView> Damage { get; init; } = Array.Empty<GroundRoundDamageView>();
    public IReadOnlyList<GroundDamageTargetView> DamageTargets { get; init; } = Array.Empty<GroundDamageTargetView>();
    /// <summary>As <see cref="GroundComponentView.SizeM"/>.</summary>
    public IReadOnlyList<double> SizeM { get; init; } = Array.Empty<double>();
    /// <summary>The properties that this one cannot have, by <see cref="GroundKitPropertyView.Id"/>, such as the scope of a gun that no soldier can carry. What is set for them counts for nothing, and they are not to be shown.</summary>
    public IReadOnlyList<string> Hidden { get; init; } = Array.Empty<string>();
    /// <summary>As <see cref="GroundDesignStats.NeedsResearch"/>.</summary>
    public string NeedsResearch { get; init; } = "";
    /// <summary>What sets it beside a saved or stock one (<see cref="GroundComponentView.Facts"/>).</summary>
    public IReadOnlyList<GroundStatView> Facts { get; init; } = Array.Empty<GroundStatView>();

    public static GroundKitStats None(string problem) => new(problem, false, 0, Array.Empty<GroundStatView>(), new Dictionary<string, double>());
}

/// <summary>What a round does to what it hits.</summary>
/// <param name="Id">The same for one kind of round however the weapon is changed.</param>
/// <param name="Ready">False while it is being worked out, which goes on by itself: ask for the preview again a little later.</param>
/// <param name="Note">What the rows do not say, such as what its burst or its smoke does.</param>
/// <param name="Rows">By distance, the nearest first, then for a shell that bursts its fragments. None when it does no damage.</param>
/// <param name="Rough">Worked out by the Simple damage engine on flat plans, for want of one that takes ground targets, as battles then are too.</param>
public sealed record GroundRoundDamageView(string Id, bool Ready, string Note, IReadOnlyList<GroundDamageRowView> Rows, bool Rough = false)
{
    /// <summary>How far its burst reaches; null for one that does not burst. Known at once, whether it is <see cref="Ready"/> or not.</summary>
    public GroundBurstView? Burst { get; init; }
}

/// <summary>The radii of a burst, metres, by the numbers that battles go by: comparable from one shell to the next.</summary>
/// <param name="OpenM">Effective radius on people in the open, by all it does.</param>
/// <param name="DugInM">The same on people who are dug in as deep as they can.</param>
/// <param name="BlastM">Of its blast alone; 0 for none.</param>
/// <param name="FragmentsM">Of its fragments alone.</param>
public sealed record GroundBurstView(double OpenM, double DugInM, double BlastM, double FragmentsM)
{
    /// <summary>A radius as it is shown: "2.8 m", or "-" for none.</summary>
    public static string Metres(double radiusM) => radiusM <= 0 ? "-" : FormattableString.Invariant($"{radiusM:0.0} m");
}

/// <param name="When">The distance, in air as dense as Earth's, or "a fragment".</param>
/// <param name="On">By target, as <see cref="GroundKitStats.DamageTargets"/>.</param>
public sealed record GroundDamageRowView(string When, IReadOnlyList<GroundDamageShareView> On);

/// <param name="Out">Of the hits, the share (0 to 1) that put the target out of the fight.</param>
/// <param name="Hurt">The share that do less: wound somebody, or break a weapon or what the target drives on.</param>
public sealed record GroundDamageShareView(double Out, double Hurt);

/// <param name="Label">Short, for the head of a column.</param>
public sealed record GroundDamageTargetView(string Label, string Name);

/// <param name="Species">A soldier's; empty for a vehicle.</param>
/// <param name="Members">How many of it are in the group that has nothing else; 1 when there is none.</param>
/// <param name="Yours">Designed by this faction, not part of the game data.</param>
public sealed record GroundDesignView(string Id, string Name, string Species, IReadOnlyList<string> Components, int Members, bool Yours)
{
    /// <summary>Its faction deleted it. It is still here to be looked up by what was made with it, and no list is to offer it.</summary>
    public bool Deleted { get; init; }
    /// <summary>Its faction has marked it obsolete: a list can hide it, and what armies are raised from does not offer it.</summary>
    public bool Obsolete { get; init; }
    /// <summary>The hull that is wrapped round its parts, with the places of those that were put somewhere by hand; null for a soldier.</summary>
    public GroundCustomHullSpec? CustomHull { get; init; }
    /// <summary>As <see cref="GroundDesignSpec.Fittings"/>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Fittings { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, double>>();
    /// <summary>It is power armour: a person in a powered frame.</summary>
    public bool PowerArmour { get; init; }
    /// <summary>The seats that one of it takes in a transport or aboard a vessel; 0 for a vehicle.</summary>
    public int SeatsTaken { get; init; }
    /// <summary>For a person, the pace on the march against that of soldiers on foot.</summary>
    public double MarchShare { get; init; } = 1;
    /// <summary>It is an aircraft, and <see cref="SpeedMs"/> is how fast it flies.</summary>
    public bool Flies { get; init; }
    /// <summary>How fast it goes in a fight, in metres a second, with air enough for its engine.</summary>
    public double SpeedMs { get; init; }
    /// <summary>The same when it withdraws, when it goes round a flank unseen, and on the way to supplies or with them. As <see cref="SpeedMs"/> for soldiers, vessels, aircraft and guns.</summary>
    public double WithdrawMs { get; init; }
    public double FlankMs { get; init; }
    public double SupplyMs { get; init; }
    /// <summary>As <see cref="GroundMarchGroup.DriveShare"/>.</summary>
    public double DriveShare { get; init; }
    /// <summary>What it goes on, and how that fares over the ground. Null when the game data do not say.</summary>
    public GroundMobilityView? Mobility { get; init; }
    /// <summary>Soldiers it has room for besides its crew, for the march.</summary>
    public int Seats { get; init; }
    /// <summary>The weight of vehicles and guns that it takes across water on its vehicle decks.</summary>
    public double DeckKg { get; init; }
    /// <summary>It has an engine, so it drives and can tow a gun on the march.</summary>
    public bool HasEngine { get; init; }
    /// <summary>What its tanks hold, and what it burns for a kilometre across country; both 0 for one that needs no fuel.</summary>
    public double FuelKg { get; init; }
    public double FuelKgPerKm { get; init; }
    /// <summary>The fuel that it has for other vehicles.</summary>
    public double CargoFuelKg { get; init; }
    /// <summary>Why the faction cannot build it yet: the research that it lacks for some part of it. Empty when it can.</summary>
    public string Locked { get; init; } = "";
    /// <summary>As <see cref="GroundComponentView.OutOfSight"/>, for any part of it.</summary>
    public bool OutOfSight { get; init; }
}

/// <summary>How one kind of mobility fares over the ground in a fight.</summary>
/// <param name="Note">In a few words: "Tracks: good cross-country, slowest in woods and on ice".</param>
/// <param name="Going">By ground, in the same order for every kind.</param>
public sealed record GroundMobilityView(string Note, IReadOnlyList<GroundGoingView> Going);

/// <param name="Ground">"Sand", "Lowland, uphill 1 in 5".</param>
/// <param name="Share">Of the full speed.</param>
public sealed record GroundGoingView(string Ground, double Share);

/// <summary>A design as a player has put it together.</summary>
/// <param name="Species">A soldier's; empty for a vehicle.</param>
/// <param name="Components">Component ids, one entry each time one is taken. What a soldier wears, outermost first.</param>
/// <param name="Members">How many make a group that is saved with it; 0 for the design alone.</param>
/// <param name="TestAgainst">For its stats: a design to shoot at and be shot at by. Empty for none.</param>
public sealed record GroundDesignSpec(string Name, string Species, IReadOnlyList<string> Components, int Members, string TestAgainst = "")
{
    /// <summary>
    /// The guns that are to have just the ammunition in <see cref="Components"/>, even when that is none. Any other gun without ammunition there gets
    /// its standard load. It is only for the table of the designer: a design with an empty gun cannot be saved, so a saved one needs no such list.
    /// </summary>
    public IReadOnlyList<string> AmmoPickedFor { get; init; } = Array.Empty<string>();
    /// <summary>For a vehicle: the hull to wrap round its components. Null: one with the thicknesses that a new spec has.</summary>
    public GroundCustomHullSpec? CustomHull { get; init; }
    /// <summary>
    /// How its components are adjusted for it: by component id, and then by <see cref="GroundKitPropertyView.Id"/> of its <see cref="GroundComponentView.Fitting"/>.
    /// All of one kind are alike, but for what one of them has under its <see cref="OwnKey"/>. What is not here is as it comes.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Fittings { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, double>>();
    /// <summary>What a value in <see cref="Fittings"/> is kept under that only one of several has, where the property allows it (<see cref="GroundKitPropertyView.Each"/>). The others have that of the property itself.</summary>
    /// <param name="number">As <see cref="GroundPartPlace.Number"/>, from 1.</param>
    public static string OwnKey(string property, int number) => $"{property}.{number}";
    /// <summary>The number in an <see cref="OwnKey"/>; 0 for the value of all.</summary>
    public static int NumberIn(string key) => key.IndexOf('.') is >= 0 and var dot && int.TryParse(key.AsSpan(dot + 1), out int number) ? number : 0;
    /// <summary>The world to say how it does on (<see cref="GroundForcesView.Worlds"/>); empty, the first of them. For the figures only: it is not saved with the design.</summary>
    public string World { get; init; } = "";
}

/// <summary>A group as a player has put it together.</summary>
/// <param name="Id">The faction's own group that it changes; empty for a new one.</param>
/// <param name="Members">How many of each design, by its id.</param>
public sealed record GroundGroupSpec(string Id, string Name, IReadOnlyDictionary<string, int> Members);

/// <summary>A formation as a player has put it together.</summary>
/// <param name="Id">The faction's own formation that it changes; empty for a new one.</param>
/// <param name="Groups">How many of each group, by its id, and <paramref name="Formations"/> of each other formation.</param>
public sealed record GroundFormationSpec(string Id, string Name, IReadOnlyDictionary<string, int> Groups, IReadOnlyDictionary<string, int> Formations);

public sealed record GroundStatView(string Section, string Name, string Value)
{
    /// <summary>More about it, for a tooltip; empty for none.</summary>
    public string Tip { get; init; } = "";

    // How the Stats tab of the unit designer has it, which shows little at first and the rest in popups.

    /// <summary>The value in a few words; empty when <see cref="Value"/> is short enough.</summary>
    public string Brief { get; init; } = "";
    /// <summary>Its name there; empty for <see cref="Name"/>.</summary>
    public string Title { get; init; } = "";
    /// <summary>The section that it is in there; empty for <see cref="Section"/>.</summary>
    public string Place { get; init; } = "";
    /// <summary>The title of the stat in whose popup it is; empty when it has a row of its own.</summary>
    public string Under { get; init; } = "";
    /// <summary>It says what the stat that it is <see cref="Under"/> says already, and is left out there.</summary>
    public bool Repeats { get; init; }
    /// <summary>Something is wrong or worse than it could be.</summary>
    public bool Warns { get; init; }
}

/// <summary>What a design would be like. The price is that of one of it.</summary>
/// <param name="Problem">Empty when it can be built.</param>
public sealed record GroundDesignStats(string Problem, IReadOnlyList<GroundStatView> Stats, int People, double KitKg, IReadOnlyDictionary<string, double> Goods)
{
    /// <summary>The ammunition of each of its guns, the main one first.</summary>
    public IReadOnlyList<GroundAmmoView> Ammo { get; init; } = Array.Empty<GroundAmmoView>();
    /// <summary>The components of it that can be adjusted, as it has them.</summary>
    public IReadOnlyList<GroundFittedView> Fitted { get; init; } = Array.Empty<GroundFittedView>();
    /// <summary>The hull and where its parts are; null for a soldier.</summary>
    public GroundCustomHullView? Hull { get; init; }
    /// <summary>What limits the ammunition, and how much of that is used, in a sentence. Empty when nothing does.</summary>
    public string AmmoRoom { get; init; } = "";
    /// <summary>What has to be researched before it can be built, in a sentence. Empty for nothing. It can be saved all the same when there is no problem.</summary>
    public string NeedsResearch { get; init; } = "";
    /// <summary>Its full speed on land in a fight, on the world that was asked for: 0 where its engine does not run. 0 for aircraft and vessels.</summary>
    public double SpeedMs { get; init; }
    /// <summary>How it fares over the ground; null for what does not go on land.</summary>
    public GroundMobilityView? Mobility { get; init; }

    public static GroundDesignStats None(string problem) => new(problem, Array.Empty<GroundStatView>(), 0, 0, new Dictionary<string, double>());
}

/// <summary>How the crew of a vehicle or aircraft are at their posts.</summary>
public enum CrewPosture
{
    /// <summary>Leant back with the legs ahead, as the driver of a tank or the pilot of a jet.</summary>
    Reclining,
    Sitting,
    Standing,
}

/// <summary>A component as a design has it, with what is set on it (<see cref="GroundDesignSpec.Fittings"/>).</summary>
/// <param name="Id">Of the component.</param>
/// <param name="Text">For one that comes as a pair, what there is of it: "6 road wheels a side". Empty for any other.</param>
/// <param name="MassKg">Of all of it on the unit.</param>
public sealed record GroundFittedView(string Id, string Text, double MassKg, IReadOnlyList<GroundStatView> Facts);

/// <summary>The ammunition of a gun in a design.</summary>
/// <param name="RoundsPerBeat">Aimed rounds in a beat of a fight, which lasts <paramref name="BeatMinutes"/>.</param>
/// <param name="Packs">Each kind there is for the gun, also those that the design has none of.</param>
public sealed record GroundAmmoView(string GunId, string GunName, double RoundsPerBeat, double BeatMinutes, IReadOnlyList<GroundAmmoPackView> Packs)
{
    public int Rounds => Packs.Sum(p => p.Rounds);
    public double MassKg => Packs.Sum(p => p.Count * p.MassKg);
    public double SpaceM3 => Packs.Sum(p => p.Count * p.SpaceM3);
    /// <summary>How long so many rounds last when the gun fires without a pause.</summary>
    public double BeatsOf(int rounds) => RoundsPerBeat > 0 ? rounds / RoundsPerBeat : 0;
}

/// <summary>A kind of magazine, belt, rack or pack for a gun.</summary>
/// <param name="Id">Of the component.</param>
/// <param name="RoundsEach">In one of them. The weight and the space are those of one too.</param>
/// <param name="SpaceM3">0 for what a soldier carries.</param>
/// <param name="Count">How many the design has, and <paramref name="Standard"/> how many are in the gun's standard load.</param>
/// <param name="Most">How many it could have with all else as it is. Less than <paramref name="Count"/> when they do not fit.</param>
public sealed record GroundAmmoPackView(string Id, string Name, string Round, int RoundsEach, double MassKg, double SpaceM3, int Count, int Standard, int Most)
{
    /// <summary><see cref="Most"/> is not looked for beyond this.</summary>
    public const int MostShown = 100;
    public int Rounds => Count * RoundsEach;
}

/// <param name="BattleId">The battle it is in, or -1.</param>
/// <param name="Doing">What it is about, in words.</param>
/// <param name="Groups">Its groups by design.</param>
/// <param name="Fit">People and vehicles that are not out, of <paramref name="Strength"/>.</param>
public sealed record GroundArmyView(int Id, string Name, int BodyId, string BodyName, double LatitudeDeg, double LongitudeDeg, int BattleId, GroundPosture Posture, string Doing,
    IReadOnlyList<GroundCountView> Groups, int Fit, int Strength)
{
    /// <summary>It is no army at all, but a sandworm.</summary>
    public bool Sandworm { get; init; }
    /// <summary>While it musters: when it is ready.</summary>
    public DateTime? ReadyAt { get; init; }
    /// <summary>The colony it is fighting in, or -1.</summary>
    public int AssaultId { get; init; } = -1;
    /// <summary>How far it can march in a day over open and level ground, how many soldiers of it go on foot unless they ride, and the seats there are for them.</summary>
    public double KmPerDay { get; init; }
    public int OnFoot { get; init; }
    public int Seats { get; init; }
    /// <summary>What it weighs with its vehicles, aboard a ship.</summary>
    public double BerthKg { get; init; }
    /// <summary>The weight of vehicles and guns that its vessels take across the sea.</summary>
    public double DeckKg { get; init; }
    /// <summary>What it needs to cross the sea aboard a flotilla: seats, and weight on vehicle decks. What of it floats goes by itself.</summary>
    public int SeaSeats { get; init; }
    public double SeaDeckKg { get; init; }
    /// <summary>What it has to do with a crossing of the sea, in a few words: "Aboard 2nd Flotilla", or "Boarding 2nd Flotilla, 5 h 20 min left". Empty when nothing.</summary>
    public string Ferry { get; init; } = "";
    /// <summary>The flotilla that fetches or carries it, or -1, and whether it is aboard.</summary>
    public int FlotillaId { get; init; } = -1;
    public bool Aboard { get; init; }
    /// <summary>When it is all aboard or all ashore, or, for a flotilla, when the army that it loads or lands is; null while nobody goes aboard or ashore.</summary>
    public DateTime? BoardingEnds { get; init; }
    /// <summary>Why it cannot go ashore now; empty when it can, or is not aboard.</summary>
    public string NoLanding { get; init; } = "";
    /// <summary>It is a flotilla with an army aboard.</summary>
    public bool HasArmyAboard { get; init; }
    /// <summary>The faction's flotillas on the same body, for an army that is not one itself.</summary>
    public IReadOnlyList<GroundFlotillaView> Flotillas { get; init; } = Array.Empty<GroundFlotillaView>();
    /// <summary>The army that it is on its way to join, or will when it has mustered, or -1.</summary>
    public int ReinforcesId { get; init; } = -1;
    /// <summary>The other armies of its faction on the same body, which it could join.</summary>
    public IReadOnlyList<GroundReinforceView> Others { get; init; } = Array.Empty<GroundReinforceView>();
    /// <summary>The colony of its faction where it stands and can be given new groups (<see cref="RaiseArmyCommand.ForArmyId"/>), or -1.</summary>
    public int TakesGroupsAtId { get; init; } = -1;
    /// <summary>The faction's ships in orbit of the body it stands on.</summary>
    public IReadOnlyList<GroundEmbarkView> Ships { get; init; } = Array.Empty<GroundEmbarkView>();
    public int FactionId { get; init; } = -1;
    /// <summary>It is an army of the faction that asks; the Space Master sees everybody's.</summary>
    public bool Yours { get; init; }
    /// <summary>What it is about where it goes, or where it stands.</summary>
    public GroundMission Mission { get; init; }
    /// <summary>The colony of its own faction that it is the garrison of, as control over that counts it, or fights inside to hold; -1 for one in the field.</summary>
    public int GarrisonId { get; init; } = -1;
    /// <summary>Whether it is a garrison, and where, or what it does in the field, in a few words: "Garrisoned at Red Coast Base", "In the field, on the march".</summary>
    public string Station { get; init; } = "";
    /// <summary>For a garrison with orders to defend, which of its groups hold positions outside the colony, or would against an attack, and which the inside. Empty for any other army.</summary>
    public string Defence { get; init; } = "";
    /// <summary>It is on the road, to the last point of <see cref="Route"/>.</summary>
    public bool Marching { get; init; }
    /// <summary>Where it marches to, or will when it has mustered. Its own place when it goes nowhere.</summary>
    public double GoalLatitudeDeg { get; init; }
    public double GoalLongitudeDeg { get; init; }
    /// <summary>What is left of its way over land at <see cref="AsOf"/>: from where it is, through the bends, to its goal, joined by great circles. Empty when it does not march.</summary>
    public IReadOnlyList<GroundPlace> Route { get; init; } = Array.Empty<GroundPlace>();
    /// <summary>The time in the game that its place is of, and, while it marches, when it is there. How it gets on in between, <see cref="Progress"/> says.</summary>
    public DateTime AsOf { get; init; }
    public DateTime? ArrivesAt { get; init; }
    /// <summary>When it is how far along <see cref="Route"/>, by the ground there; between two of these it goes at one pace. Empty when it goes at one pace all the way.</summary>
    public IReadOnlyList<GroundProgress> Progress { get; init; } = Array.Empty<GroundProgress>();
    /// <summary>What the ground makes of its pace on this march, in a sentence. Empty when it makes nothing of it, or the army stands.</summary>
    public string Going { get; init; } = "";
}

/// <summary>An army that another one could join.</summary>
/// <param name="Refusal">Why it cannot; empty when it can. Whether a way leads there, only the order says.</param>
public sealed record GroundReinforceView(int ArmyId, string Name, string Refusal);

/// <summary>How far an army on the march is at a time, as a share of the way it had left, 0 to 1.</summary>
public readonly record struct GroundProgress(DateTime At, double Share);

/// <summary>A place on a body's surface, as a colony's site is given.</summary>
public readonly record struct GroundPlace(double LatitudeDeg, double LongitudeDeg);

/// <summary>What an army is about, for its icon on a map.</summary>
public enum GroundMission
{
    /// <summary>It has orders to attack, and goes to a place where it knows of no enemy.</summary>
    March,
    /// <summary>It has orders to attack, and goes to a hostile colony or a battle, or stands ready to.</summary>
    Attack,
    /// <summary>It holds a place, or goes there to hold it.</summary>
    Defend,
    /// <summary>The same at a colony of its own faction.</summary>
    Garrison,
    /// <summary>It fights inside a colony.</summary>
    Assault,
    /// <summary>It fights in a ground battle.</summary>
    Battle,
    /// <summary>It breaks off, and goes home.</summary>
    Withdraw,
    /// <summary>It is being raised at its colony.</summary>
    Muster,
}

/// <summary>What a missile is aimed at.</summary>
public enum AttackProfile
{
    /// <summary>Straight at the target, or for one from orbit at the ground it stands on, with its whole blast.</summary>
    Direct,
    /// <summary>Down onto the roof of a vehicle.</summary>
    TopAttack,
    /// <summary>Into the ground beside those who are dug in: what they have dug helps them less.</summary>
    BunkerBuster,
}

/// <summary>What an army is told to do.</summary>
public enum GroundPosture
{
    Attack,
    Defend,
    Withdraw,
}

/// <summary>What a battle is about, by how the armies met.</summary>
public enum GroundBattleType
{
    /// <summary>For a place on the field: at a colony, against an army that is dug in, at a landing. All battles from before there were other types are this.</summary>
    Objective,
    /// <summary>Two armies met in the open: one looks for the other.</summary>
    SearchAndDestroy,
    /// <summary>An army caught one that was on its way out.</summary>
    Pursuit,
}

/// <param name="Name">For the player, and with <paramref name="Goal"/> what each side is to do in it.</param>
/// <param name="HasObjective">There is a place on the field that both want. When not, the clash's objective is only the middle of the field.</param>
public sealed record GroundBattleTypeView(GroundBattleType Type, string Name, string Goal, bool HasObjective)
{
    public static readonly GroundBattleTypeView Unknown = new(GroundBattleType.Objective, "", "", true);
}

/// <param name="YourSide">0 or 1, or null for one who only looks on.</param>
/// <param name="Next">When its window next opens or closes; null when it is over.</param>
/// <param name="Clashes">Those that have been fought: each can be played back.</param>
/// <param name="Notes">What its log tells besides them.</param>
/// <param name="Supporters">Your ships with orders to support it.</param>
public sealed record GroundBattleView(int Id, string Name, string SystemId, int BodyId, string BodyName, IReadOnlyList<string> SideNames, int? YourSide, bool Over, string State,
    bool WindowOpen, DateTime? Next, IReadOnlyList<GroundClashSummary> Clashes, IReadOnlyList<string> Notes, IReadOnlyList<string> Supporters)
{
    public GroundBattleTypeView Type { get; init; } = GroundBattleTypeView.Unknown;
}

/// <param name="Text">What came of it, a line for each side.</param>
public sealed record GroundClashSummary(int Index, DateTime Opened, string Text);

/// <summary>A colony with a place on its body: an army can be raised at one's own, and sent to any on the same body.</summary>
public sealed record GroundSiteView(int ColonyId, string Name, int BodyId, string BodyName, bool Yours)
{
    /// <summary>For one's own: the people it can spare for one army, and the kilograms it has of each good that armies cost.</summary>
    public int PeopleToSpare { get; init; }
    /// <summary>Trained soldiers ready to be raised into standing armies at this colony.</summary>
    public int TrainedSoldiers { get; init; }
    /// <summary>Civilians currently in basic training at this colony's Ground Training Base(s).</summary>
    public int InTraining { get; init; }
    /// <summary>Total soldier housing and training capacity across Ground Training Bases on this colony.</summary>
    public int HousingCapacity { get; init; }
    public bool HasTrainingBase { get; init; }
    public IReadOnlyDictionary<string, double> StockKg { get; init; } = new Dictionary<string, double>();
    public double LatitudeDeg { get; init; }
    public double LongitudeDeg { get; init; }
}

/// <param name="Yours">Made by this faction, not part of the game data.</param>
/// <param name="GoodsKg">What a group costs, by cargo id, besides its <paramref name="People"/>. <paramref name="KitKg"/> is the weight of all but the people.</param>
public sealed record GroundGroupDesignView(string Id, string Name, int Members, bool Yours, int People, double KitKg, IReadOnlyDictionary<string, double> GoodsKg)
{
    /// <summary>How many of each design are in it, by design id.</summary>
    public IReadOnlyDictionary<string, int> Units { get; init; } = new Dictionary<string, int>();
    /// <summary>It has aircraft: it is raised at an airfield, and not with an army.</summary>
    public bool Flies { get; init; }
    /// <summary>As <see cref="GroundDesignView.Locked"/>, for any unit in it.</summary>
    public string Locked { get; init; } = "";
    /// <summary>As <see cref="GroundDesignView.OutOfSight"/>, for any unit in it.</summary>
    public bool OutOfSight { get; init; }
    /// <summary>As <see cref="GroundDesignView.Obsolete"/>.</summary>
    public bool Obsolete { get; init; }
    /// <summary>Which of <see cref="GroundForcesView.Fittings"/> it is adjusted by on a unit (<see cref="GroundDesignSpec.Fittings"/>); empty when there is nothing to adjust.</summary>
    public string Fitting { get; init; } = "";
    /// <summary>As <see cref="GroundDesignView.Deleted"/>.</summary>
    public bool Deleted { get; init; }
}

/// <summary>A company, battalion or the like.</summary>
/// <param name="Groups">How many of each group, by its id, it has itself, and <paramref name="Formations"/> of each other formation.</param>
/// <param name="AllGroups">How many of each group there are in it and in all that is in it. Empty when the game data have one that holds itself.</param>
public sealed record GroundFormationView(string Id, string Name, bool Yours, IReadOnlyDictionary<string, int> Groups, IReadOnlyDictionary<string, int> Formations,
    IReadOnlyDictionary<string, long> AllGroups);

/// <param name="SupportsBattleId">The battle a ship of it has orders to support, or -1.</param>
/// <param name="CanSupport">A ship of it has a gun or a ground attack missile, and a fire control.</param>
public sealed record GroundFleetView(int Id, string Name, string SystemId, int SupportsBattleId, bool CanSupport)
{
    /// <summary>A ship of it has missiles that can strike the ground, and what they are aimed at while it supports a battle.</summary>
    public bool HasMissiles { get; init; }
    public AttackProfile Profile { get; init; }
}

/// <summary>
/// A clash that has been fought, to play back: its ground, and every group at the start and after each beat. Both sides are shown whole.
/// </summary>
/// <param name="Frames">Frame 0 is the start and frame n the end of the n-th beat; in each, the groups in the order of <paramref name="Groups"/>.</param>
/// <param name="SuppressedAt">From this suppression on a group is suppressed, and from <paramref name="PinnedAt"/> it is pinned.</param>
/// <param name="Reason">Empty on success; why there is nothing otherwise.</param>
public sealed record GroundClashView(int BattleId, int Clash, DateTime Opened, double BeatMinutes, IReadOnlyList<string> SideNames, bool Coarse, GroundMapView Map,
    double ObjectiveXM, double ObjectiveYM, double ObjectiveRadiusM, double SuppressedAt, double PinnedAt, double DugInArcDeg, IReadOnlyList<GroundGroupView> Groups,
    IReadOnlyList<IReadOnlyList<GroundGroupFrame>> Frames, IReadOnlyList<GroundFireView> Fire, IReadOnlyList<GroundStrikeView> Strikes, IReadOnlyList<GroundLogLine> Log, string Reason)
{
    public static GroundClashView None(int battleId, int clash, string reason) => new(battleId, clash, default, 0, Array.Empty<string>(), false,
        GroundMapView.Empty, 0, 0, 0, 0, 0, 0,
        Array.Empty<GroundGroupView>(), Array.Empty<IReadOnlyList<GroundGroupFrame>>(), Array.Empty<GroundFireView>(), Array.Empty<GroundStrikeView>(), Array.Empty<GroundLogLine>(), reason);

    /// <summary>How many beats it has.</summary>
    public int Beats => Math.Max(0, Frames.Count - 1);

    /// <summary>The type of its battle.</summary>
    public GroundBattleTypeView Type { get; init; } = GroundBattleTypeView.Unknown;

    /// <summary>Where each army in it came onto the map, and leaves it when it falls back.</summary>
    public IReadOnlyList<GroundHomeView> Homes { get; init; } = Array.Empty<GroundHomeView>();

    public IReadOnlyList<GroundShellingView> Shelling { get; init; } = Array.Empty<GroundShellingView>();

    /// <summary>The air groups that flew in it, and their sorties in the order in which they came.</summary>
    public IReadOnlyList<GroundClashAirView> Air { get; init; } = Array.Empty<GroundClashAirView>();
    public IReadOnlyList<GroundSortieView> Sorties { get; init; } = Array.Empty<GroundSortieView>();

    /// <summary>What each group did, by side: in this clash, and in all clashes of the battle that had been fought when this was asked for.</summary>
    public IReadOnlyList<GroundSideReport> Report { get; init; } = Array.Empty<GroundSideReport>();
    public IReadOnlyList<GroundSideReport> BattleReport { get; init; } = Array.Empty<GroundSideReport>();

    /// <summary>The smoke that lies on the field at the end of a beat; no entry for a beat without any.</summary>
    public IReadOnlyList<GroundSmokeView> Smoke { get; init; } = Array.Empty<GroundSmokeView>();

    /// <summary>When sandworms were on top of the sand, in the order in which they came up.</summary>
    public IReadOnlyList<GroundBreachView> Breaches { get; init; } = Array.Empty<GroundBreachView>();
}

/// <summary>One side of a fight in the after-action report: its groups, those who did the most first, then its strikes from orbit, or who stayed out of it.</summary>
public sealed record GroundSideReport(string Name, IReadOnlyList<GroundGroupReport> Groups)
{
    /// <summary>How long it alone had fighters over the battlefield; null when neither side ever had any.</summary>
    public double? MinutesOfAirSuperiority { get; init; }
    /// <summary>Of the enemy's, from the ground and from the air.</summary>
    public int AircraftShotDown { get; init; }
}

/// <summary>What a group did in a fight, and what it cost. All of it is from the fight's log.</summary>
/// <param name="Id">The group's, or -1 for a row that is no group that fought.</param>
/// <param name="Force">The army, ship or militia it is of.</param>
/// <param name="Fired">Rounds, without smoke; strikes for those from orbit.</param>
/// <param name="Hits">On the enemy, also those that did nothing.</param>
/// <param name="PeopleOut">Enemies it put out of the fight, and <paramref name="VehiclesOut"/> their vehicles and guns.</param>
/// <param name="EnemyHurt">Enemies, people and vehicles, that it was the first to hurt, without putting them out.</param>
/// <param name="Note">What became of it and what else it did, in a line.</param>
public sealed record GroundGroupReport(int Id, string Name, string Force, int Fired, int Hits, int PeopleOut, int VehiclesOut, int EnemyHurt, string Note)
{
    /// <summary>People and vehicles that could fight at the start, and those still with it who can.</summary>
    public int Started { get; init; }
    public int Left { get; init; }
    /// <summary>Dead, down or knocked out: the log does not tell the dead from those who cannot go on.</summary>
    public int Out { get; init; }
    /// <summary>Wounded who were taken from the field between two clashes.</summary>
    public int CarriedOff { get; init; }
    public int Captured { get; init; }
    /// <summary>Wounded or damaged at the end, and not out.</summary>
    public int Hurt { get; init; }
    /// <summary>What it fired, the most effective first. Breaching charges have no rounds.</summary>
    public IReadOnlyList<GroundWeaponReport> Weapons { get; init; } = Array.Empty<GroundWeaponReport>();
    /// <summary>Who of it went out, by what did it.</summary>
    public IReadOnlyList<GroundCountView> LostTo { get; init; } = Array.Empty<GroundCountView>();
    /// <summary>The enemy had it in sight at some time.</summary>
    public bool Seen { get; init; } = true;
}

public sealed record GroundWeaponReport(string Name, int Rounds, int Hits, int Out);

/// <summary>The place on the map's edge that an army has its rear at.</summary>
public sealed record GroundHomeView(int Side, string Army, double XM, double YM);

/// <summary>Directions in words, for angles counted from the east: 90 is north.</summary>
public static class GroundCompass
{
    static readonly string[] _names = { "east", "north-east", "north", "north-west", "west", "south-west", "south", "south-east" };

    public static string Name(double deg) => _names[(int)Math.Round((deg % 360 + 360) % 360 / 45) % 8];

    public static string Name(double eastM, double northM) => Name(Math.Atan2(northM, eastM) * 180 / Math.PI);
}

/// <summary>Where a group is going, forwards or back.</summary>
public enum GroundMotion
{
    /// <summary>It holds, or hands out supplies.</summary>
    None,
    Advancing,
    /// <summary>It advances, and the nearest enemy that its side sees is falling back or running.</summary>
    Pursuing,
    /// <summary>In order, to its own edge.</summary>
    Withdrawing,
    /// <summary>It runs, to its own edge.</summary>
    Routing,
}

/// <summary>What there is in a cell of a battlefield for getting over it.</summary>
public enum GroundWay : byte
{
    None,
    Road,
    /// <summary>A road over water or lava.</summary>
    Bridge,
    /// <summary>Water that is shallow enough to go through, slowly.</summary>
    Ford,
}

/// <summary>The ground, in square cells by row from the south, west to east. X is east and Y north, in metres from the south-west corner.</summary>
/// <param name="Cover">Share of a target that is hidden there, 0..1.</param>
/// <param name="Trench">The deepest level dug there, 0..3.</param>
public sealed record GroundMapView(int Columns, int Rows, double CellM, float[] HeightM, float[] Cover, Surfaces.SurfaceKind[] Ground, float[] Trench, int[] Wrecks, int[] Craters)
{
    /// <summary>No ground. Over TCP it stands for the ground of a <see cref="ColonyGroundView"/> that this connection was sent already.</summary>
    public static readonly GroundMapView Empty = new(0, 0, 0, Array.Empty<float>(), Array.Empty<float>(), Array.Empty<Surfaces.SurfaceKind>(), Array.Empty<float>(), Array.Empty<int>(), Array.Empty<int>());

    /// <summary>Roads and crossings by cell; empty when there are none.</summary>
    public GroundWay[] Ways { get; init; } = Array.Empty<GroundWay>();
    /// <summary>How deep the water is by cell, 0 on land; empty in battles from before it was known.</summary>
    public float[] WaterDepthM { get; init; } = Array.Empty<float>();

    public double LengthM => Columns * CellM;
    public double WidthM => Rows * CellM;
    public GroundWay WayAt(int cell) => cell < Ways.Length ? Ways[cell] : GroundWay.None;
    /// <summary>How deep the water is at a place on the map, metres; 0 on land.</summary>
    public double DepthAt(double xM, double yM)
        => WaterDepthM.Length == 0 ? 0 : WaterDepthM[Math.Clamp((int)(yM / CellM), 0, Rows - 1) * Columns + Math.Clamp((int)(xM / CellM), 0, Columns - 1)];
}

/// <summary>
/// The ground round a colony's site: the ground that a battle fought there is given, as it is before anybody fights on it. The colony stands at
/// (<paramref name="SiteXM"/>, <paramref name="SiteYM"/>) on it, the battle's objective. <paramref name="Key"/> names the body and the place, so
/// that a client builds what it draws from it once. Owning faction only.
/// </summary>
public sealed record ColonyGroundView(GroundMapView Map, double SiteXM, double SiteYM, string Key) : IComponentView;

/// <summary>What a group's symbol on the map shows.</summary>
public enum GroundUnitKind
{
    Infantry,
    Armour,
    AntiTank,
    Supply,
    Artillery,
    /// <summary>Vehicles with guns that carry soldiers.</summary>
    Carrier,
    /// <summary>Vehicles without, that carry soldiers.</summary>
    TroopTruck,
    /// <summary>With guns or missiles for aircraft.</summary>
    AntiAir,
    PowerArmour,
    /// <summary>A beast of Arrakis that goes under the sand.</summary>
    Sandworm,
}

/// <summary>The body of a sandworm.</summary>
/// <param name="Rings">How many segments it has, one behind the other, with a joint between each two.</param>
/// <param name="Girth">From the mouth to the tail.</param>
public sealed record GroundBeastView(double LengthM, int Rings, IReadOnlyList<GroundGirthView> Girth)
{
    /// <summary>Where it began, turned and ended each time that it moved, in order, with the time in beats from the start of the clash.</summary>
    public IReadOnlyList<(double At, double XM, double YM)> Way { get; init; } = Array.Empty<(double, double, double)>();
}

/// <summary>Half of how thick a body is, so far behind its front.</summary>
public readonly record struct GroundGirthView(double BehindM, double RadiusM);

/// <summary>A sandworm on top of the sand: where it came up, at which group, and from when to when, in beats from the start of the clash.</summary>
/// <param name="To">Endless when it did not go down again.</param>
/// <param name="Taken">How many it swallowed and crushed.</param>
public sealed record GroundBreachView(int Group, int Target, double From, double To, double XM, double YM, int Taken);

/// <summary>How a group goes on water.</summary>
public enum GroundAfloat
{
    /// <summary>Not at all.</summary>
    No,
    /// <summary>In vessels, which go nowhere else.</summary>
    Vessel,
    Hovercraft,
    /// <summary>In vehicles that swim.</summary>
    Swims,
}

public sealed record GroundGroupView(int Id, string Name, string Design, int Side, GroundUnitKind Kind, int Members)
{
    /// <summary>Its army's place in <see cref="GroundClashView.Homes"/>, or -1.</summary>
    public int Home { get; init; } = -1;
    /// <summary>It has the gear of a forward observer.</summary>
    public bool Observer { get; init; }
    /// <summary>Soldiers its vehicles have room for.</summary>
    public int Seats { get; init; }
    public GroundAfloat Afloat { get; init; }
    /// <summary>How deep its deepest vessel or vehicle lies in the water; 0 for what does not float.</summary>
    public double DraftM { get; init; }
    /// <summary>For a sandworm, its body.</summary>
    public GroundBeastView? Beast { get; init; }
}

/// <summary>A group at one moment.</summary>
/// <param name="FacingDeg">0 is east, 90 north.</param>
/// <param name="Mood">Steady, shaken, routing or broken.</param>
/// <param name="DugIn">0 to 3; the part after the point is work on the next level.</param>
/// <param name="Members">By design and condition.</param>
/// <param name="Ammo">Rounds by name, supply points, and fuel and rations in kilograms.</param>
public sealed record GroundGroupFrame(double XM, double YM, double FacingDeg, bool OnMap, bool Spotted, bool Withdrawn, int Fit, double Suppression, double Morale, double DugIn,
    string Mood, string Action, IReadOnlyList<GroundCountView> Members, IReadOnlyList<GroundCountView> Ammo)
{
    /// <summary>What it did in the beat that ends with this frame.</summary>
    public GroundMotion Motion { get; init; }
    /// <summary>A sandworm that is under the sand: only its dust is to be seen.</summary>
    public bool Buried { get; init; }
    /// <summary>It has laid down its arms, and is out of the fight where it stands.</summary>
    public bool Surrendered { get; init; }
    /// <summary>The transport it sits in, by its place in <see cref="GroundClashView.Groups"/>, or -1. It is not on the map then.</summary>
    public int RidesIn { get; init; } = -1;
    /// <summary>How many soldiers sit in it.</summary>
    public int Passengers { get; init; }
    /// <summary>When in the beat that ends with this frame the enemy first found it, 0 to 1, or null when it did not in that beat. More than 0 when its fire gave it away.</summary>
    public double? FoundAt { get; init; }
}

/// <summary>Fire of one group at another in one beat; the groups by their place in <see cref="GroundClashView.Groups"/>.</summary>
public sealed record GroundFireView(int Beat, int From, int To, int Rounds, int Hits)
{
    /// <summary>For a laser, the share of its energy that got through air and smoke; null for anything else.</summary>
    public double? BeamShare { get; init; }
    /// <summary>A guided missile that came down on the roof.</summary>
    public bool FromAbove { get; init; }
}

/// <summary>Smoke by cell of the ground, 1 to 100.</summary>
public sealed record GroundSmokeView(int Beat, IReadOnlyList<int> Cells, IReadOnlyList<int> Levels)
{
    /// <summary>By the same cells, how much of it hides heat from thermal sights as well; null when none does.</summary>
    public IReadOnlyList<int>? BlocksThermal { get; init; }
}

/// <summary>Shells that artillery lobbed at a group in one beat.</summary>
/// <param name="Observer">The group of forward observers that directed it, by its place in <see cref="GroundClashView.Groups"/>, or -1.</param>
/// <param name="Landed">Where each came down.</param>
public sealed record GroundShellingView(int Beat, int From, int To, int Rounds, int Hits, int Observer, IReadOnlyList<(double XM, double YM)> Landed, double LethalRadiusM, double SuppressionRadiusM)
{
    /// <summary>The scout in the air that directed it, by its place in <see cref="GroundClashView.Air"/>, or -1.</summary>
    public int AirObserver { get; init; } = -1;
}

public sealed record GroundStrikeView(int Beat, double XM, double YM, double LethalRadiusM, double SuppressionRadiusM)
{
    /// <summary>The group of forward observers that directed it, by its place in <see cref="GroundClashView.Groups"/>, or -1.</summary>
    public int Observer { get; init; } = -1;
    /// <summary>As for a <see cref="GroundShellingView"/>.</summary>
    public int AirObserver { get; init; } = -1;
    public AttackProfile Profile { get; init; }
}

/// <param name="Group">The group it is about, by its place in <see cref="GroundClashView.Groups"/>, or -1.</param>
/// <param name="Target">The group it was done to, or -1.</param>
public sealed record GroundLogLine(int Beat, int Group, int Target, string Text, IReadOnlyList<GroundLogHit> Hits);

/// <param name="Event">Names the hit in <see cref="IGameServer.ReplayGroundHit"/>.</param>
/// <param name="DidHarm">It changed the condition of what it hit.</param>
/// <param name="CanReplay">False for a blast from orbit or an artillery shell, and for a battle that began before battles kept their shots.</param>
public sealed record GroundLogHit(int Event, string Text, bool DidHarm, bool CanReplay);

/// <summary>A hit of a clash's log, fired again at the same target, along the same line and with the same seed.</summary>
/// <param name="Weapon">The gun, and the design in the group that has it.</param>
/// <param name="Target">The design that was hit, and <paramref name="TargetGroup"/> the group it is of.</param>
/// <param name="From">Which side of the target it met, in words.</param>
/// <param name="BearingDeg">Where it came from as the target faces: 0 is ahead, 90 its left. <paramref name="ElevationDeg"/> is how far above the level.</param>
/// <param name="ImpactSpeedMs">How fast the round was in the clash; a fragment's is that of <paramref name="FiredSpeedMs"/>.</param>
/// <param name="FiredSpeedMs">The speed of the shot: that of its band in the duel tables.</param>
/// <param name="Logged">What the log says it did to an undamaged target, and <paramref name="Again"/> what it did now.</param>
/// <param name="Before">The member's condition before it, and <paramref name="After"/> after it.</param>
/// <param name="Parts">The parts and layers it damaged, with the share that is left of each.</param>
/// <param name="ReplaySequence">Its record in the hit replay viewer, with <paramref name="ReplayTargetId"/> and <paramref name="At"/>.</param>
/// <param name="Reason">Empty on success; why it cannot be fired again otherwise.</param>
public sealed record GroundHitView(int BattleId, int Clash, int Event, DateTime At, string Shooter, string Weapon, string Target, string TargetGroup, string Round, double RangeM, string From,
    double BearingDeg, double ElevationDeg, double ImpactSpeedMs, double FiredSpeedMs, ulong Seed, string Engine, string Logged, string Again, bool Matches, string Before, string After,
    IReadOnlyList<GroundPartView> Parts, long ReplaySequence, int ReplayTargetId, string Reason)
{
    /// <summary>For a laser, the energy of the pulse that was fired again, J; 0 for anything else. It has no speeds.</summary>
    public double BeamJ { get; init; }
    /// <summary>It was from an aircraft.</summary>
    public bool FromAir { get; init; }
    /// <summary>It was a missile from orbit.</summary>
    public bool FromOrbit { get; init; }

    public static GroundHitView None(int battleId, int clash, int hitEvent, string reason) => new(battleId, clash, hitEvent, default, "", "", "", "", "", 0, "", 0, 0, 0, 0, 0, "", "", "",
        false, "", "", Array.Empty<GroundPartView>(), -1, -1, reason);
}

public sealed record GroundPartView(string Name, double HealthLeft, bool Destroyed);

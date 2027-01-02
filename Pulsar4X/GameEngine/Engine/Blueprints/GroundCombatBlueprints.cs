using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;

// Ground combat's data (basemod groundCombat.json), read by GameEngine/GroundCombat. See docs/design/ground-combat-tables.md.
namespace Pulsar4X.Blueprints
{
    /// <summary>What a part does for its person or vehicle: what is lost with it.</summary>
    public enum GroundPartRole
    {
        /// <summary>A person: hurts. A vehicle: nothing of use in a fight (cargo).</summary>
        Minor,
        /// <summary>A person dies or drops without it.</summary>
        Vital,
        /// <summary>A person cannot use their weapon without it.</summary>
        WeaponArm,
        /// <summary>One of a vehicle's crew.</summary>
        Crew,
        Weapon,
        Mobility,
        /// <summary>Can go off and take the vehicle with it.</summary>
        Ammunition,
        /// <summary>The power pack or the actuators of power armour: it stands still without them, and its pilot is not hurt.</summary>
        Power,
        /// <summary>A fuel tank of a vehicle: what was in it runs out (<see cref="Pulsar4X.GroundCombat.GroundCondition.TankOut"/>).</summary>
        Fuel,
        /// <summary>A track of a vehicle that has several sets of them: it goes on, slower, as long as each side has one left (<see cref="Pulsar4X.GroundCombat.GroundCondition.TrackOut"/>). It is lost at the same damage as <see cref="Mobility"/>.</summary>
        Track,
        /// <summary>The head of a harvester: nothing is harvested without it (<see cref="Pulsar4X.GroundCombat.GroundCondition.HarvesterOut"/>). It is lost at the same damage as a <see cref="Weapon"/>.</summary>
        Harvester,
        /// <summary>The spice processor of a harvester: without it only raw sand goes home (<see cref="Pulsar4X.GroundCombat.GroundCondition.ProcessorOut"/>). It is lost at the same damage as a <see cref="Weapon"/>.</summary>
        Processor,
    }

    /// <summary>What a selectable ground component is: which bay takes it and what its loss means.</summary>
    public enum GroundComponentKind
    {
        /// <summary>A vehicle's body: its shape, armour and bays (<see cref="GroundHullBlueprint"/>). One per vehicle.</summary>
        Hull,
        /// <summary>Layers over a person's skin (<see cref="GroundLayerBlueprint"/>).</summary>
        WornArmour,
        Engine,
        /// <summary>Tracks, wheels, axles, legs.</summary>
        RunningGear,
        Gun,
        Ammunition,
        Crew,
        Cargo,
        /// <summary>What a unit sees further with. The name that optics had before <see cref="Equipment"/>; data and saves that use it still work.</summary>
        Sensor,
        /// <summary>
        /// An item that any unit can take along for what it adds: optics (<see cref="GroundComponentBlueprint.SpotsShare"/>), gear to direct
        /// fire (<see cref="GroundComponentBlueprint.Observer"/>), supplies for others (<see cref="GroundComponentBlueprint.SupplyPoints"/>), the
        /// gear of a medic (<see cref="GroundComponentBlueprint.MedicalCare"/>) or a mechanic (<see cref="GroundComponentBlueprint.RepairSkill"/>).
        /// </summary>
        Equipment,
        /// <summary>Wings, rotors or thrusters: what an aircraft has in place of tracks or wheels (<see cref="GroundComponentBlueprint.Lift"/>).</summary>
        Lift,
        /// <summary>What an engine pushes a winged aircraft with (<see cref="GroundComponentBlueprint.Propulsion"/>).</summary>
        Propulsion,
        /// <summary>The frame round a person that makes power armour (<see cref="Pulsar4X.GroundCombat.GroundPowerArmour"/>). This and those that follow, up to <see cref="WeaponMount"/>, are for power armour only.</summary>
        PoweredFrame,
        PowerPack,
        /// <summary>What moves the limbs of the frame: how much it carries, and its pace.</summary>
        Actuators,
        /// <summary>Armour on the frame, over areas of the body (<see cref="GroundLayerBlueprint.Area"/>).</summary>
        PoweredShell,
        /// <summary>Air, seals and cooling for a closed frame.</summary>
        LifeSupport,
        /// <summary>Holds a gun that is too large for the hands.</summary>
        WeaponMount,
        /// <summary>Of a vehicle: fuel for its own engine, or for others (<see cref="GroundComponentBlueprint.FuelForOthers"/>).</summary>
        FuelTank,
        /// <summary>Of a vehicle: a fuel cell or a reactor that gives an electric motor its power.</summary>
        PowerSupply,
        /// <summary>What a beast has in place of a crew: a knot of nerves. It is dead when it has lost all of them.</summary>
        Nerve,
    }

    /// <summary>What a unit goes over the ground on. How fast each is where, <see cref="GroundClashRulesBlueprint.Mobility"/> says.</summary>
    public enum GroundMobility
    {
        Feet,
        Wheels,
        /// <summary>Wheels in front and tracks behind.</summary>
        HalfTrack,
        Tracks,
        Legs,
        /// <summary>On a cushion of air: over water of any depth as over level ground, but not up what is steep nor through thick woods.</summary>
        Hover,
        /// <summary>A vessel. It goes nowhere but where the water is as deep as its draft (<see cref="Pulsar4X.GroundCombat.GroundFloating"/>).</summary>
        Boat,
        /// <summary>A sandworm: under the sand, and nearly helpless on top of it (<see cref="GroundBurrowRulesBlueprint"/>).</summary>
        Burrower,
    }

    /// <summary>A section of a body or hull at <see cref="XM"/>, metres: from feet to head, or from a vehicle's rear to its front.</summary>
    public class GroundStationBlueprint
    {
        public double XM { get; set; }
        public double HalfWidthM { get; set; }
        /// <summary>A person: half the depth from back to chest.</summary>
        public double HalfHeightM { get; set; }
    }

    /// <summary>A sheet of one material over one or more zones.</summary>
    public class GroundLayerBlueprint
    {
        /// <summary>A person: Bow the head, Dorsal the front, Ventral the back, Broadside the sides, Stern the feet. A vehicle: Bow the front, Dorsal the roof, Ventral the belly.</summary>
        public List<HullZone> Zones { get; set; } = new();
        /// <summary>
        /// Worn armour only: the area of the body it is on (<see cref="BodyAreaBlueprint"/>), in those of its <see cref="Zones"/> that the
        /// area has; no zones, all of them. Empty: its zones from neck to feet, so that a plate on the front also covers the legs.
        /// </summary>
        public string Area { get; set; } = "";
        /// <summary>A particle material (PartMat) id.</summary>
        public string Material { get; set; } = "";
        public double ThicknessMm { get; set; }
        /// <summary>Empty space behind it, up to the next layer in. Layers less than 1 mm apart are not told apart by DamageSim3D.</summary>
        public double GapMm { get; set; }
    }

    /// <summary>A part of a body.</summary>
    public class BodyPartBlueprint
    {
        public string Id { get; set; } = "";
        public GroundPartRole Role { get; set; }
        /// <summary>A particle material (PartMat) id.</summary>
        public string Material { get; set; } = "";
        public double MassKg { get; set; }
        /// <summary>Hit points in DamageSim3D's scale: a 5.56 mm rifle round does about 3.</summary>
        public double HitPoints { get; set; }
        /// <summary>Column (a box), Cylinder (along the body) or Sphere (an ellipsoid).</summary>
        public SolidForm Form { get; set; }
        /// <summary>Along the body from the feet, to the left side, and towards the chest, metres.</summary>
        public double[] CentreM { get; set; } = { 0, 0, 0 };
        /// <summary>Size along the same three directions, metres.</summary>
        public double[] SizeM { get; set; } = { 0, 0, 0 };
    }

    /// <summary>
    /// An area of the body that armour can be worn on alone: the head, the chest, the arms. Areas should not share any place, and their
    /// stretches should begin and end at the body's stations, because DamageSim3D armours whole facets.
    /// </summary>
    public class BodyAreaBlueprint
    {
        public class StretchBlueprint
        {
            public string Name { get; set; } = "";
            /// <summary>Height above the feet, metres.</summary>
            public double FromM { get; set; }
            public double ToM { get; set; }
            /// <summary>Which of its sides: at the height of the chest, the arms are the Broadside and the chest the rest.</summary>
            public List<HullZone> Zones { get; set; } = new();
        }

        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public List<StretchBlueprint> Stretches { get; set; } = new();
    }

    /// <summary>What a person of a species is made of, standing 1:1. A species that no body plan names cannot raise infantry.</summary>
    public class BodyPlanBlueprint : Blueprint
    {
        /// <summary>The species ids it is for.</summary>
        public List<string> Species { get; set; } = new();
        public List<GroundStationBlueprint> Stations { get; set; } = new();
        public string SkinMaterial { get; set; } = "";
        public double SkinMm { get; set; }
        public List<BodyPartBlueprint> Parts { get; set; } = new();
        public List<BodyAreaBlueprint> Areas { get; set; } = new();
        /// <summary>Height, metres, of the level cut that the Simple engine is given (the torso), and how tall a slab it stands for.</summary>
        public double SimpleCutM { get; set; }
        public double SimpleCutThicknessM { get; set; }
    }

    /// <summary>A round as it hits, before any loss of speed in the air.</summary>
    public class GroundRoundBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        public double CalibreMm { get; set; }
        /// <summary>What flies, not the cartridge.</summary>
        public double MassKg { get; set; }
        /// <summary>The whole cartridge, as a truck carries it.</summary>
        public double CartridgeKg { get; set; }
        public double MuzzleSpeedMs { get; set; }
        public double DragCoefficient { get; set; }
        /// <summary>
        /// For buckshot: how many pellets a cartridge throws. <see cref="CalibreMm"/>, <see cref="MassKg"/> and the duel tables are then those of one
        /// pellet, and <see cref="CartridgeKg"/> and what ammunition counts are of the whole cartridge.
        /// </summary>
        public int Pellets { get; set; } = 1;
        /// <summary>For buckshot: how far the pellets fly apart (one sigma, thousandths of a radian), on top of the spread of the gun.</summary>
        public double PatternMrad { get; set; }
        /// <summary>
        /// What armour takes out of it in the Simple engine, against plain steel shot of its calibre: less than 1 for a hard core that is thinner
        /// than the bore. DamageSim3D goes by <see cref="Material"/> and calibre and does not read it.
        /// </summary>
        public double ArmourShare { get; set; } = 1;
        /// <summary>
        /// What it does to the parts of a person, against plain steel shot of the same energy, in every damage engine: more than 1 for lead that
        /// flattens, less for a hard core that goes straight through. Nothing to vehicles.
        /// </summary>
        public double WoundShare { get; set; } = 1;
        /// <summary>A particle material (PartMat) id.</summary>
        public string Material { get; set; } = "";
        /// <summary>Multiplies the suppression of the gun that fires it (<see cref="GroundComponentBlueprint.SuppressionPerRound"/>).</summary>
        public double SuppressionShare { get; set; } = 1;
        /// <summary>For a shell that bursts where it lands: what it does to those near by. Null: solid shot, which only does what it hits.</summary>
        public GroundBurstBlueprint? Burst { get; set; }
        /// <summary>For a pulse of a laser: what comes out of it. It weighs nothing and has no speed; what a table's speed bands stand for is the share of its energy that gets there.</summary>
        public GroundBeamBlueprint? Beam { get; set; }
        /// <summary>No round at all: what a beast takes its prey with. It is here so that reports have a name for what was lost to it.</summary>
        public bool Jaws { get; set; }
        /// <summary>
        /// A smoke shell: the smoke (0 to 100) that one lays where it comes down (<see cref="GroundSmokeRulesBlueprint"/>). Artillery fires it at groups
        /// with lasers, and never straight at anybody.
        /// </summary>
        public double Smoke { get; set; }
        /// <summary>
        /// Its smoke hides heat as well (multispectral smoke): thermal sights see no more through it than plain eyes do. Ordinary smoke they see
        /// through in part (<see cref="GroundComponentBlueprint.SmokeSeeThrough"/>). Both weaken lasers.
        /// </summary>
        public bool BlocksThermal { get; set; }
        /// <summary>As <see cref="GroundDesignBlueprint.OwnerFactionId"/>, for a round of a weapon that a faction designed (<see cref="Pulsar4X.GroundCombat.GroundKitDesigner"/>).</summary>
        public int? OwnerFactionId { get; set; }
    }

    /// <summary>One pulse of a laser that soldiers or vehicles carry.</summary>
    public class GroundBeamBlueprint
    {
        /// <summary>As it leaves the lens.</summary>
        public double EnergyJ { get; set; }
        public double DurationS { get; set; }
        public double WavelengthNm { get; set; }
        /// <summary>Radius of the spot on the target.</summary>
        public double SpotRadiusM { get; set; }
        /// <summary>What air of Earth's density takes out of it: after a kilometre, e to minus this is left.</summary>
        public double ExtinctionPerKm { get; set; }
    }

    /// <summary>What the burst of a shell does, on top of what the shell does to what it hits directly.</summary>
    public class GroundBurstBlueprint
    {
        /// <summary>The ground round that stands for one of its fragments, or for its blast on one person. Its duel table says what each hit does.</summary>
        public string Fragment { get; set; } = "";
        /// <summary>
        /// Fragments that go through each square metre a member of the target group shows, whichever member it is, averaged over where the
        /// group stands and over how well its shooters place their shells.
        /// </summary>
        public double HitsPerM2 { get; set; }
        /// <summary>By dug-in level, 0 to 3: the share of that which still reaches a group dug in towards the shooter.</summary>
        public List<double> DugInShare { get; set; } = new();
        /// <summary>
        /// Its blast, in kilograms of TNT: strong close by, falls off steeply, and worth more in a small room
        /// (<see cref="GroundInteriorRulesBlueprint.EnclosedBlast"/>). A shell that a gun lobs (<see cref="GroundComponentBlueprint.Indirect"/>) goes by
        /// the rules of a strike from orbit (<see cref="BattleStrikeRulesBlueprint"/>), and with 0 it cannot be lobbed.
        /// <see cref="Pulsar4X.GroundCombat.GroundBursts"/> has how far it all reaches.
        /// </summary>
        public double BlastKg { get; set; }
    }

    /// <summary>A space inside a hull and what may go in it.</summary>
    public class GroundBayBlueprint
    {
        public string Id { get; set; } = "";
        public List<GroundComponentKind> Accepts { get; set; } = new();
        /// <summary>From the hull's middle: to the front, to the left, up; metres.</summary>
        public double[] CentreM { get; set; } = { 0, 0, 0 };
        public double[] SizeM { get; set; } = { 0, 0, 0 };
    }

    /// <summary>A level cut through a block: a rectangle at the height <see cref="ZM"/>, metres from the hull's middle.</summary>
    public class GroundLevelBlueprint
    {
        public double ZM { get; set; }
        public double RearM { get; set; }
        public double FrontM { get; set; }
        public double HalfWidthM { get; set; }
    }

    /// <summary>
    /// A body with flat sides: its levels from the bottom up, joined by straight plates, so that a front which is shorter at the top is a
    /// sloped one. Blocks may stand on or against one another, a turret on a hull; they must not go into one another.
    /// </summary>
    public class GroundBlockBlueprint
    {
        public string Name { get; set; } = "";
        public List<GroundLevelBlueprint> Levels { get; set; } = new();
        /// <summary>How far to the left of the middle it stands.</summary>
        public double CentreYM { get; set; }
        /// <summary>Open to the eye, such as the place of a gun's crew: views from outside show what is in it and not its thin skin.</summary>
        public bool Open { get; set; }
    }

    /// <summary>The body of a vehicle or emplacement.</summary>
    public class GroundHullBlueprint
    {
        /// <summary>Its shape: flat-sided blocks. Every side has the armour of the zone it faces, however far it leans.</summary>
        public List<GroundBlockBlueprint> Blocks { get; set; } = new();
        /// <summary>Its shape when it has no <see cref="Blocks"/>: a tube with eight sides. There a side that leans enough counts as roof.</summary>
        public List<GroundStationBlueprint> Stations { get; set; } = new();
        /// <summary>Its armour, outermost first. Every zone needs at least one layer: thin sheet where it is unarmoured.</summary>
        public List<GroundLayerBlueprint> Layers { get; set; } = new();
        /// <summary>Tried in this order for each selected component.</summary>
        public List<GroundBayBlueprint> Bays { get; set; } = new();
    }

    /// <summary>A component a ground design can be made of.</summary>
    public class GroundComponentBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        public GroundComponentKind Kind { get; set; }
        public double MassKg { get; set; }
        /// <summary>
        /// For a part placed in a bay: hit points in DamageSim3D's scale. A 75 mm shell does about 80. A rifle round does about 3, and about
        /// 4 with the splinters it tears from thin sheet.
        /// </summary>
        public double HitPoints { get; set; }
        /// <summary>For a part placed in a bay: along, across and up, metres.</summary>
        public double[] SizeM { get; set; } = { 0, 0, 0 };
        /// <summary>For a part placed in a bay: a particle material (PartMat) id.</summary>
        public string Material { get; set; } = "";
        /// <summary>Hull only.</summary>
        public GroundHullBlueprint? Hull { get; set; }
        /// <summary>Worn armour only, outermost first.</summary>
        public List<GroundLayerBlueprint> Layers { get; set; } = new();
        /// <summary>
        /// Running gear only: what kind it is. Null, as in data from before there were kinds: its vehicle goes by the speeds that all share
        /// (<see cref="GroundClashRulesBlueprint.GroundSpeed"/>).
        /// </summary>
        public GroundMobility? Mobility { get; set; }
        /// <summary>Gun: the round it is made for. Ammunition: the round it holds; empty, the one of the design's first gun.</summary>
        public string Round { get; set; } = "";
        /// <summary>Gun only: other rounds it can fire. In each beat its crew takes the one worth most against the target.</summary>
        public List<string> AlsoFires { get; set; } = new();
        /// <summary>
        /// Gun or ammunition: a machine gun beside the main one, or its belts. The vehicle still counts as armed without it, and the belts do
        /// not blow it up.
        /// </summary>
        public bool Secondary { get; set; }
        /// <summary>Gun only: aimed rounds in one beat of a clash, from a group that is neither suppressed nor moving.</summary>
        public double RoundsPerBeat { get; set; }
        /// <summary>The jaws of a sandworm, a gun that fires nothing: how far they reach from the middle of the mouth when it comes up under somebody.</summary>
        public double EngulfM { get; set; }
        /// <summary>The body of a beast: a shell with a smaller blast than this, in kilograms of TNT, does nothing to it.</summary>
        public double LeastBlastKg { get; set; }
        /// <summary>Gun only: nobody opens fire from further away.</summary>
        public double RangeM { get; set; }
        /// <summary>
        /// Gun only: it lobs its shells over hills at what others have spotted, from <see cref="MinRangeM"/> to <see cref="RangeM"/>. A group
        /// of such guns stays in the rear (<see cref="GroundIndirectFireRulesBlueprint"/>).
        /// </summary>
        public bool Indirect { get; set; }
        public double MinRangeM { get; set; }
        /// <summary>For an indirect gun: how near an enemy it can see must be for it to fire straight at them. 0: it never can.</summary>
        public double DirectRangeM { get; set; }
        /// <summary>For an indirect gun: how far its shells land from the target along each axis (one sigma), when no forward observer directs them.</summary>
        public double ScatterM { get; set; }
        /// <summary>
        /// For an indirect gun: how fast its shells cover the distance to the target, on average and over the ground. A target that moves gets
        /// away from where they were aimed while they fly. 0: they take no time.
        /// </summary>
        public double FlightSpeedMs { get; set; }
        /// <summary>Gun only: spread of its shots in a fight (one sigma, thousandths of a radian), aiming errors included.</summary>
        public double SpreadMrad { get; set; }
        /// <summary>Gun only: its <see cref="SpreadMrad"/> in a beat in which its group moves, when neither a bipod nor a scope is of use. 0: the same.</summary>
        public double MovingSpreadMrad { get; set; }
        /// <summary>
        /// Gun only: how far off its shooters are about where a target is that they hardly see, against plain sights
        /// (<see cref="GroundClashRulesBlueprint.PersonPlaceErrorM"/>). Less than 1 for a scope, and only from a halt.
        /// Equipment with less than 1 is a gunner's sight: it does the same for all guns of its vehicle (<see cref="Pulsar4X.GroundCombat.GroundGunMounts.IsSight"/>).
        /// </summary>
        public double PlaceErrorShare { get; set; } = 1;
        /// <summary>Kilograms of cargo goods that it takes on top of those that its weight does (<see cref="GroundRaisingRulesBlueprint.GoodsPerKg"/>): for fine work that weighs little.</summary>
        public Dictionary<string, double> ExtraGoods { get; set; } = new();
        /// <summary>Gun only: suppression (0 to 100) that one round adds to the group it is fired at from close by, hit or miss.</summary>
        public double SuppressionPerRound { get; set; }
        /// <summary>
        /// Gun only: how much its fire gives its shooters away, against the same gun without a suppressor: of the chance that those who are fired at spot them
        /// (<see cref="GroundFireRevealRulesBlueprint"/>), and of what <see cref="GroundClashRulesBlueprint.FiringSpotShare"/> adds.
        /// </summary>
        public double FireSeenShare { get; set; } = 1;
        /// <summary>
        /// Gun only: for guided missiles, the ways they can be flown at a target. In each beat the crew takes the one worth most against it. Empty
        /// for everything that flies straight.
        /// </summary>
        public List<AttackProfile> Profiles { get; set; } = new();
        /// <summary>
        /// Gun only: the ammunition components that the unit designer puts with it, the first needed most, as many of them as find room. None
        /// named: the lightest one that holds a round of its.
        /// </summary>
        public List<string> StandardLoad { get; set; } = new();
        /// <summary>Ammunition only: how many of its <see cref="Round"/>. One that has none is a crate of supplies, with a supply point for each kilogram of its mass.</summary>
        public int Rounds { get; set; }
        /// <summary>
        /// Fuel tank: what it holds. The engine of an aircraft: the fuel that goes with it. The engine of a ground vehicle has none, unless it is from before tanks were parts of their own.
        /// What an engine or a fuel cell burns across country, of plain fuel for one that takes it from a <see cref="GroundComponentKind.FuelTank"/>.
        /// </summary>
        public double FuelKg { get; set; }
        public double FuelKgPerKm { get; set; }
        /// <summary>Fuel tank only: how much of what is in it an engine burns, against plain fuel: far more when oxygen shares the tank.</summary>
        public double FuelBurnShare { get; set; } = 1;
        /// <summary>Fuel tank only: there is oxygen in it, so that an engine that has only such tanks needs none from the air.</summary>
        public bool OwnOxygen { get; set; }
        /// <summary>Fuel tank only: what is in it is for other vehicles.</summary>
        public bool FuelForOthers { get; set; }
        /// <summary>
        /// Engine only: the weight of a vehicle, itself included, that it drives at full speed. A heavier one is slower by as much
        /// (<see cref="Pulsar4X.GroundCombat.ClashRunner.SpeedOf"/>). 0: whatever it weighs.
        /// </summary>
        public double HaulsKg { get; set; }
        /// <summary>Engine and fuel cell only: the partial pressure of oxygen in the air that it needs to run. 0: it runs anywhere, in a vacuum too.</summary>
        public double NeedsOxygenKPa { get; set; }
        /// <summary>Lift only: how it holds its aircraft up. A design with such a part is an aircraft (<see cref="Pulsar4X.GroundCombat.GroundFlight"/>).</summary>
        public GroundLiftKind Lift { get; set; }
        /// <summary>Lift only: the weight it holds up in the air and the gravity at the ground of Earth. All those of an aircraft add up.</summary>
        public double LiftKg { get; set; }
        /// <summary>Lift only: in thinner air than this it holds nothing up. Air at the ground of Earth has 1.225 kg/m³. 0: it needs none.</summary>
        public double LeastAirKgM3 { get; set; }
        /// <summary>Lift: how fast the aircraft flies. Propeller: the fastest that it pulls one along.</summary>
        public double AirSpeedMs { get; set; }
        /// <summary>Propulsion only: how it turns the power of the engines into thrust (<see cref="Pulsar4X.GroundCombat.GroundPropulsion"/>). It is on the outside of the hull, and takes no room in it.</summary>
        public GroundPropulsionKind Propulsion { get; set; }
        /// <summary>
        /// Drive of a vessel, hover skirt and swim drive: how fast it goes on water in a fight, against wheels and tracks at full speed on good ground. 0: it is
        /// of no use on water.
        /// </summary>
        public double WaterPace { get; set; }
        /// <summary>Swim drive only: the weight that its floats hold up, on top of what the hull does.</summary>
        public double FloatsKg { get; set; }
        /// <summary>Propeller: the power that it makes full use of. An engine with more loses some of it, and one with less gains a little. Drive of a vessel: the most power that it can take.</summary>
        public double ShaftKw { get; set; }
        /// <summary>Jet exhaust: the thrust, the speed and the fuel burnt, against those of a plain one. A thrust fan has only the speed.</summary>
        public double ThrustShare { get; set; } = 1;
        public double SpeedShare { get; set; } = 1;
        public double FuelShare { get; set; } = 1;
        /// <summary>Jet exhaust only: how wide its nozzle is, against a plain one, and whether it has an afterburner.</summary>
        public double NozzleShare { get; set; } = 1;
        public bool Afterburner { get; set; }
        /// <summary>Lift only: the highest that the aircraft flies over a battlefield.</summary>
        public GroundAirBand Ceiling { get; set; } = GroundAirBand.High;
        /// <summary>
        /// Gun of an aircraft only: how far it reaches other aircraft, for which it has <see cref="AirRounds"/>, <see cref="AirHitChance"/> and
        /// <see cref="AirDeterrence"/>. One with no <see cref="RangeM"/> is of use for nothing else, and an aircraft with only such guns is a fighter.
        /// </summary>
        public double AirToAirRangeM { get; set; }
        /// <summary>Gun only: what is left of its chance to hit aircraft, by <see cref="GroundAirBand"/>, the lowest first. 0: it does not fire at them there. Empty: the same in all.</summary>
        public List<double> AirBandShare { get; set; } = new();
        /// <summary>Gun only: how far it reaches aircraft. 0: it does not fire at them. One with no <see cref="RangeM"/> fires at nothing else.</summary>
        public double AirRangeM { get; set; }
        /// <summary>Gun only: how many rounds it gets off at a sortie that comes within its reach.</summary>
        public int AirRounds { get; set; }
        /// <summary>Gun only: for a missile that homes on aircraft, the chance that it hits. 0: it is aimed, and its spread decides.</summary>
        public double AirHitChance { get; set; }
        /// <summary>Gun only: the chance that a sortie breaks off its attack because this gun fires at it.</summary>
        public double AirDeterrence { get; set; }
        /// <summary>From how far its unit is spotted, on top of its size: less than 1 for a low, quiet chassis. That of every component counts.</summary>
        public double SpottedShare { get; set; } = 1;
        /// <summary>How far its unit spots, against plain eyes. The best component counts, and nothing is worse than eyes.</summary>
        public double SpotsShare { get; set; }
        /// <summary>The same for the ground below an aircraft: cameras that look down from far away. 0: from the air it sees no further than <see cref="SpotsShare"/>.</summary>
        public double AirSpotsShare { get; set; }
        /// <summary>
        /// Thermal sights and their like: the share of ordinary smoke that its unit sees through, 0 to 1. 0 for optics that only magnify. The best
        /// component counts. Smoke that <see cref="GroundRoundBlueprint.BlocksThermal"/> hides things from it as from anybody.
        /// </summary>
        public double SmokeSeeThrough { get; set; }
        /// <summary>
        /// Equipment only: smoke with which a unit hides itself, such as the grenades of a soldier or the dischargers of a tank. It is a round with
        /// <see cref="GroundRoundBlueprint.Smoke"/>, and one that <see cref="GroundRoundBlueprint.BlocksThermal"/> hides from thermal sights too. When
        /// it is used, <see cref="GroundSmokeRulesBlueprint"/> says.
        /// </summary>
        public string SelfSmokeRound { get; set; } = "";
        /// <summary>How many of them it holds. They are filled up between the clashes of a battle, not in one.</summary>
        public int SelfSmokeCharges { get; set; }
        /// <summary>For a vehicle: it is fixed to the outside. It takes no room in the hull, and shots at the vehicle do not meet it.</summary>
        public bool Outside { get; set; }
        /// <summary>Its unit is a forward observer: what it sees, guns in the rear and ships in orbit hit far better.</summary>
        public bool Observer { get; set; }
        /// <summary>Equipment only: what it holds for others. A point is a kilogram of ammunition, spare parts, food or water. Fuel is not among them: tankers bring that.</summary>
        public double SupplyPoints { get; set; }
        /// <summary>
        /// Equipment only: kilograms of food and water, of which a colony fills it up. They feed people and are never spent on ammunition or repairs
        /// (<see cref="Pulsar4X.GroundCombat.GroundRations"/>). They are no <see cref="SupplyPoints"/>, so a fighting vehicle with them is no support vehicle.
        /// </summary>
        public double RationsKg { get; set; }
        /// <summary>
        /// Equipment only: it makes its unit a medic, who can look after so many people. In a clash some of those who would die stay alive, but
        /// out of it, and losses shake their group less (<see cref="GroundCareRulesBlueprint"/>). After it more of the wounded come back.
        /// </summary>
        public double MedicalCare { get; set; }
        /// <summary>Equipment only: it makes its unit a mechanic, who can look after so many vehicles. As <see cref="MedicalCare"/>, for vehicles.</summary>
        public double RepairSkill { get; set; }
        /// <summary>
        /// Equipment only: kilograms of spice that it harvests in a day, out of battle on a body with a spice deposit, before the deposit's
        /// accessibility (<see cref="Pulsar4X.GroundCombat.SpiceHarvesting"/>). A vehicle with it needs no gun.
        /// </summary>
        public double HarvestKgPerDay { get; set; }
        /// <summary>
        /// Equipment only: of the spice that the harvester head of its vehicle harvests in a day, how many kilograms it gets out in full. What is over that gives half as much
        /// (<see cref="Pulsar4X.GroundCombat.SpiceHarvesting.RawYieldShare"/>). It takes its <see cref="NeedsKw"/> from the engine.
        /// </summary>
        public double ProcessKgPerDay { get; set; }
        /// <summary>Worn armour only: a suit with air of its own. Its wearer can fight in a vacuum and in bad air.</summary>
        public bool Sealed { get; set; }
        /// <summary>Equipment only: the breaching charges it holds, for fights inside ships and buildings.</summary>
        public GroundChargeBlueprint? Charge { get; set; }
        /// <summary>Cargo only: soldiers it has room for besides the crew. A group on foot rides in a group of vehicles with seats for all of it (<see cref="Pulsar4X.GroundCombat.GroundTransports"/>).</summary>
        public int Seats { get; set; }
        /// <summary>
        /// Cargo of a vessel or a hovercraft only: the weight of vehicles and guns that it takes across water (<see cref="Pulsar4X.GroundCombat.SeaTransports"/>).
        /// It has to float, and lies in the water, with all of that aboard.
        /// </summary>
        public double DeckKg { get; set; }
        /// <summary>As <see cref="GroundDesignBlueprint.OwnerFactionId"/>, for a weapon with its ammunition, or an engine, that a faction designed (<see cref="Pulsar4X.GroundCombat.GroundKitDesigner"/>).</summary>
        public int? OwnerFactionId { get; set; }
        /// <summary>As <see cref="GroundDesignBlueprint.Deleted"/>, for a weapon with its ammunition, or an engine.</summary>
        public bool Deleted { get; set; }
        /// <summary>As <see cref="GroundDesignBlueprint.Obsolete"/>, for the same.</summary>
        public bool Obsolete { get; set; }
        /// <summary>The <see cref="GroundKitTemplateBlueprint"/> a designed weapon or engine was made from; empty for all else. A stock weapon or engine of
        /// the mod data may name one too, with the values that come nearest to it: its own figures count, and the values are what the designer starts from.</summary>
        public string Template { get; set; } = "";
        /// <summary>What its designer set, by <see cref="GroundKitPropertyBlueprint.Id"/>.</summary>
        public Dictionary<string, double> TemplateValues { get; set; } = new();
        /// <summary>
        /// The <see cref="GroundKitTemplateBlueprint"/> of kind <see cref="GroundKitTemplateBlueprint.FittingKind"/> by which it is adjusted on the unit that has
        /// it (<see cref="Pulsar4X.GroundCombat.GroundFittings"/>). Empty: it is what it is, but for an engine, which goes by its <see cref="Template"/>.
        /// </summary>
        public string Fitting { get; set; } = "";
        /// <summary>Another component does all that this one can, once it is adjusted: the unit designer offers that one. Designs that have this one keep it.</summary>
        public bool Superseded { get; set; }
        /// <summary>What research does for it (<see cref="Pulsar4X.GroundCombat.GroundTech"/>).</summary>
        public List<GroundTechEffectBlueprint> Techs { get; set; } = new();
        /// <summary>Running gear only: the road wheels of a track, or the wheels one behind the other on one side, and how wide across they are. 0: not said, and ground pressure then has no part in how it goes.</summary>
        public int Wheels { get; set; }
        public double WheelM { get; set; }
        /// <summary>A track only: how much longer it is than its road wheels need, 1 for no longer. They stand so much further apart, and it sags more between them.</summary>
        public double TrackStretch { get; set; } = 1;
        /// <summary>A track only, for its looks: the rollers under the top of it, and whether its sprocket is at the rear and not in front.</summary>
        public int Rollers { get; set; } = 3;
        public bool RearDrive { get; set; }
        /// <summary>How wide the tyres of an axle are. A track or a single wheel is as wide as its <see cref="SizeM"/> says.</summary>
        public double WheelWideM { get; set; }
        /// <summary>Rotors and propellers: the length of a blade. Fan pods: that of a blade in the duct. Flapping wings: the span of one from its root.</summary>
        public double BladeM { get; set; }
        /// <summary>Rotors, propellers and fan pods: how many blades it has. 0: not said.</summary>
        public int Blades { get; set; }
        /// <summary>Walker legs only: how many are on this side of the hull, and how high they hold its belly over the ground.</summary>
        public int Legs { get; set; }
        public double LegM { get; set; }
        /// <summary>Walker legs: the weight that those of both sides carry, the vehicle with it. Actuators: the same for power armour, without its pilot. Weapon mount: that of its gun.</summary>
        public double CarriesKg { get; set; }
        /// <summary>Power pack and power supply only: the power that it gives.</summary>
        public double PowerKw { get; set; }
        /// <summary>A part of power armour, an electric motor and a spice processor: the power that it needs.</summary>
        public double NeedsKw { get; set; }
        /// <summary>Powered frame only: the room between the pilot and the shell.</summary>
        public double StandoffM { get; set; }
        /// <summary>Powered frame only: with a shell all round it can keep air in. False: an open exoskeleton.</summary>
        public bool Closed { get; set; }
        /// <summary>Powered frame only: the seats of soldiers that one of its unit takes in a transport or aboard a vessel.</summary>
        public int SeatsTaken { get; set; }
        /// <summary>Running gear only: what it makes of the pull of the engines, against wheels and tracks. Legs lift a part of their load with each step.</summary>
        public double PullShare { get; set; } = 1;
        /// <summary>Running gear: the full speed of its vehicle in a fight, against that of wheels and tracks. Actuators: the pace in a fight and on the march, against that of soldiers on foot.</summary>
        public double PaceShare { get; set; } = 1;
        /// <summary>
        /// The faction needs this tech, at <see cref="NeedsTechLevel"/> or higher, to have it on a new design (<see cref="Pulsar4X.GroundCombat.GroundTech"/>). Empty: everybody can.
        /// What its <see cref="Template"/> and <see cref="Fitting"/> need comes on top, so a stock gun is locked by its calibre and not marked here.
        /// </summary>
        public string NeedsTech { get; set; } = "";
        public int NeedsTechLevel { get; set; } = 1;
        /// <summary>Worn armour only: multiplies the thickness of all its <see cref="Layers"/>.</summary>
        public double LayerShare { get; set; } = 1;
        /// <summary>Crew only: the aimed fire of their vehicle's guns, against that of an ordinary crew.</summary>
        public double CrewSkill { get; set; } = 1;
        /// <summary>Crew only: how they are at their posts. Its <see cref="SizeM"/> is the room for it.</summary>
        public CrewPosture Posture { get; set; } = CrewPosture.Sitting;
        /// <summary>Equipment only: how thick the smoke is that <see cref="SelfSmokeRound"/> lays, against what the round says.</summary>
        public double SelfSmokeShare { get; set; } = 1;

        internal GroundComponentBlueprint Copy() => (GroundComponentBlueprint)MemberwiseClone();
    }

    /// <summary>What a tech does for a ground component: for each level of it that the unit's faction has, one of its figures is so much more of what it was.</summary>
    public class GroundTechEffectBlueprint
    {
        public string Tech { get; set; } = "";
        /// <summary>One of <see cref="Pulsar4X.GroundCombat.GroundTech.Figures"/>.</summary>
        public string Property { get; set; } = "";
        /// <summary>0.1: a tenth more at each level.</summary>
        public double PerLevel { get; set; }
    }

    /// <summary>Charges that soldiers set against a door, a bulkhead or an outer wall, or throw into the next room.</summary>
    public class GroundChargeBlueprint
    {
        public int Count { get; set; }
        public double TntKg { get; set; }
        /// <summary>How much steel armour its shaped charge cuts through; 0 for blast alone.</summary>
        public double JetDepthMm { get; set; }
        public double JetDiameterMm { get; set; }
    }

    /// <summary>
    /// A soldier, vehicle or emplacement: a list of selected components, one entry each time one is taken. Pulsar places them
    /// and wraps the hull of a vehicle round them (<see cref="Pulsar4X.GroundCombat.GroundCustomHull"/>).
    /// </summary>
    public class GroundDesignBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        /// <summary>A soldier's species, whose body plan is used. Empty: a vehicle.</summary>
        public string Species { get; set; } = "";
        /// <summary>Ground component ids. A soldier's worn armour goes on in this order, the first outermost.</summary>
        public List<string> Components { get; set; } = new();
        /// <summary>
        /// How its components are adjusted for it, by component id and then by <see cref="GroundKitPropertyBlueprint.Id"/>, or by <see cref="Pulsar4X.Api.GroundDesignSpec.OwnKey"/> for one of several; what is not here is as it comes
        /// (<see cref="Pulsar4X.GroundCombat.GroundFittings"/>). Null for a design from before there was this, whose components are read one by one as they
        /// are listed: two tracks were a left and a right one then, and are one set now.
        /// </summary>
        public Dictionary<string, Dictionary<string, double>>? Fittings { get; set; }
        /// <summary>
        /// The <see cref="GroundComponentBlueprint.SizeM"/> of components that were smaller when its hull was wrapped round them, by component id: it keeps them
        /// so, and fights as it did. Null: all are as the game data have them.
        /// </summary>
        public Dictionary<string, double[]>? SizesBefore { get; set; }
        /// <summary>The faction that designed it in the game (<see cref="Pulsar4X.GroundCombat.GroundDesigner"/>); null for one of the mod data, which all can raise.</summary>
        public int? OwnerFactionId { get; set; }
        /// <summary>Its faction deleted it: no list offers it any more. It stays here, because armies, groups, battles and old reports name it.</summary>
        public bool Deleted { get; set; }
        /// <summary>Its faction has marked it obsolete: lists can hide it, and no more of the group that was saved with it is raised. It can be taken back into use. Of this game only: the profile library does not know it.</summary>
        public bool Obsolete { get; set; }
        /// <summary>
        /// A vehicle's hull, wrapped round its parts. The game data give only its <see cref="GroundCustomHullBlueprint.Spec"/>. Null for a
        /// soldier, and for a vehicle of an old game that has a Hull among its <see cref="Components"/>.
        /// </summary>
        public GroundCustomHullBlueprint? CustomHull { get; set; }
        /// <summary>
        /// What is wrong with it since its faction changed a weapon that it has (<see cref="Pulsar4X.GroundCombat.GroundDesigner.WithChangedPart"/>): none of it is
        /// raised until it is saved anew. Null when all is well.
        /// </summary>
        public string? Unfit { get; set; }

        internal GroundDesignBlueprint Copy() => (GroundDesignBlueprint)MemberwiseClone();
    }

    /// <summary>
    /// A hull made for one design, as <see cref="Pulsar4X.GroundCombat.GroundCustomHull"/> wrapped it round the parts. It is kept whole, so that a
    /// saved design stays what it was when the wrapping is changed.
    /// </summary>
    public class GroundCustomHullBlueprint
    {
        /// <summary>What its designer chose, with the places of only those parts that were put somewhere by hand. Null in games from before it was kept.</summary>
        public GroundCustomHullSpec? Asked { get; set; }
        /// <summary>The same with the places of all the parts, from the hull's floor.</summary>
        public GroundCustomHullSpec Spec { get; set; } = new();
        /// <summary>A component of kind Hull, with shape, armour and weight. It is in this design only, and not among the game's components.</summary>
        public GroundComponentBlueprint Hull { get; set; } = new();
        /// <summary>The hull's middle, from where the places are counted: a scene has its origin there.</summary>
        public double[] MiddleM { get; set; } = { 0, 0, 0 };
        /// <summary>What of its weight is the plates; the rest is the frame that carries them.</summary>
        public double PlatesKg { get; set; }
        /// <summary>The bearing, ring and drive of its gun mount. 0 for one without, and for hulls from before there were mounts.</summary>
        public double MountKg { get; set; }
        /// <summary>The surface of all its plates, and the room inside them.</summary>
        public double SurfaceM2 { get; set; }
        public double InsideM3 { get; set; }
    }

    /// <summary>The limits of custom hulls, and what their frames weigh (<see cref="Pulsar4X.GroundCombat.GroundCustomHull"/>).</summary>
    public class GroundCustomHullRulesBlueprint
    {
        /// <summary>Particle materials (PartMat ids) that the armour can be made of. An array, since a list would be added to by the data and not replaced.</summary>
        public string[] Materials { get; set; } = { "armour-steel", "hard-steel", "steel" };
        /// <summary>By material, the tech that a faction needs for a hull of it, at any level. One that is not here is open to everybody.</summary>
        public Dictionary<string, string> MaterialTechs { get; set; } = new();
        public double LeastPlateMm { get; set; } = 1;
        public double MostPlateMm { get; set; } = 400;
        public double MostSlopeDeg { get; set; } = 65;
        public double MostClearanceM { get; set; } = 0.5;
        /// <summary>No part is further from where the arranging began, along any axis.</summary>
        public double MostReachM { get; set; } = 15;
        /// <summary>The frame, floors, hatches and fittings, for each square metre of the hull's surface. These make a tank weigh about what tanks do.</summary>
        public double FrameKgPerM2 { get; set; } = 35;
        public double AircraftFrameKgPerM2 { get; set; } = 15;
        /// <summary>A gun mount that turns no further than this, to both sides together, is built into the hull. A wider one is a turret.</summary>
        public double CasemateArcDeg { get; set; } = 30;
        /// <summary>The narrowest arc that a mount can have.</summary>
        public double LeastArcDeg { get; set; } = 10;
        /// <summary>What a mount weighs for each kilogram of its guns, and what a ring and a drive that turn it all round weigh besides. A narrower arc has its share of those.</summary>
        public double MountKgPerGunKg { get; set; } = 0.1;
        public double RingKgPerGunKg { get; set; } = 0.35;
        /// <summary>
        /// What a kilowatt moves at full speed, for an engine whose data set no limit. A hull can be made
        /// as heavy as its designer likes, so here it has one. The engine templates of the kit designer have the same.
        /// </summary>
        public double HaulsKgPerKw { get; set; } = 100;
    }

    /// <summary>
    /// A company, a battalion or whatever its maker calls it: groups, and other formations with all that is in them. None may hold itself,
    /// directly or through others. It is what a player raises an army from; a battle knows only the groups.
    /// </summary>
    public class GroundFormationBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        /// <summary>How many of each ground group.</summary>
        public Dictionary<string, int> Groups { get; set; } = new();
        /// <summary>How many of each ground formation.</summary>
        public Dictionary<string, int> Formations { get; set; } = new();
        /// <summary>As <see cref="GroundDesignBlueprint.OwnerFactionId"/>.</summary>
        public int? OwnerFactionId { get; set; }
    }

    /// <summary>
    /// A group, the piece that moves in a clash: a section, a squad, a gun with its crew, or a mix. It keeps together, so it moves as fast
    /// as its slowest member, and is seen from as far as the one that shows most.
    /// </summary>
    public class GroundGroupBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        /// <summary>How many of each ground design.</summary>
        public Dictionary<string, int> Members { get; set; } = new();
        /// <summary>As <see cref="GroundDesignBlueprint.OwnerFactionId"/>.</summary>
        public int? OwnerFactionId { get; set; }
        /// <summary>As <see cref="GroundDesignBlueprint.Deleted"/>, for the group that was saved with a design and went with it.</summary>
        public bool Deleted { get; set; }
        /// <summary>As <see cref="GroundDesignBlueprint.Obsolete"/>: no more of it is raised, but as part of a formation that has it.</summary>
        public bool Obsolete { get; set; }
    }

    /// <summary>The numbers of a clash (<see cref="Pulsar4X.GroundCombat.ClashRunner"/>). Changing one does not make new duel tables.</summary>
    public class GroundClashRulesBlueprint
    {
        // ----- time and ending -----
        public int Beats { get; set; }
        public double BeatMinutes { get; set; }
        /// <summary>When a beat is fought in shorter steps. Data from before there were any: never.</summary>
        public GroundStepRulesBlueprint Steps { get; set; } = new();
        /// <summary>An attacker has the objective with a group within this distance of it that can fight, and no defender there who can.</summary>
        public double ObjectiveRadiusM { get; set; }
        /// <summary>No more groups of a side are on the map at once; the rest wait as reserves and enter when there is room, the steadiest first.</summary>
        public int MostGroupsPerSide { get; set; }

        // ----- suppression, 0 to 100 -----
        /// <summary>Multiplies every gun's suppression; 0 switches suppression off.</summary>
        public double SuppressionScale { get; set; }
        public double SuppressedAt { get; set; }
        public double PinnedAt { get; set; }
        public double SuppressionFallPerQuietBeat { get; set; }
        public double SuppressedMoveShare { get; set; }
        public double SuppressedFireShare { get; set; }
        public double PinnedFireShare { get; set; }
        /// <summary>What is left of a round's suppression at the gun's full range, falling evenly from 1 close by.</summary>
        public double SuppressionShareAtRange { get; set; }
        /// <summary>For groups of vehicles, against 1 for people.</summary>
        public double VehicleSuppressionShare { get; set; }

        // ----- morale, 0 to 100 -----
        /// <summary>A group with less morale than this is shaken: it fires less and does not go forward.</summary>
        public double ShakenBelow { get; set; }
        public double ShakenFireShare { get; set; }
        /// <summary>With less than this it routs: it runs home and does not fire.</summary>
        public double RoutsBelow { get; set; }
        /// <summary>A routing group that has this much again stops running and is only shaken.</summary>
        public double RalliesAt { get; set; }
        /// <summary>It gets morale back only after this many beats without anybody shooting at it.</summary>
        public int RallyQuietBeats { get; set; }
        public double MoralePerRallyBeat { get; set; }
        /// <summary>With less than this it is broken for good, and leaves the field.</summary>
        public double BreaksBelow { get; set; }
        /// <summary>And so it is when this share of its members are out, whatever its morale.</summary>
        public double ShatteredAtLossShare { get; set; }
        /// <summary>
        /// An army withdraws when the average morale of its groups with guns is less than this. Those that rout, are broken or have left
        /// count as 0. Counted are the groups that came to the clash able to fight.
        /// </summary>
        public double ArmyWithdrawsBelowMorale { get; set; }
        /// <summary>Morale lost when the whole group is lost; part of the group, part of this.</summary>
        public double MoralePerLoss { get; set; }
        /// <summary>
        /// The shock of losses that come at once: this times the square of the share of the group lost in one beat, on top of
        /// <see cref="MoralePerLoss"/>. The same losses spread over many beats cost far less.
        /// </summary>
        public double MoraleShock { get; set; }
        /// <summary>What a member counts for who was wounded, or lost a weapon or the power to move, against 1 for one who is out.</summary>
        public double HurtLossShare { get; set; }
        public double MoralePerPinnedBeat { get; set; }
        public double MoralePerSuppressedBeat { get; set; }
        /// <summary>Lost in a beat when all the fire on it comes from the side; part of the fire, part of this.</summary>
        public double MoralePerFlankedBeat { get; set; }
        /// <summary>And from behind.</summary>
        public double MoralePerRearBeat { get; set; }
        /// <summary>Lost in a beat for each group of its side near it that is running.</summary>
        public double MoralePerRoutingNeighbour { get; set; }
        public int MostRoutingNeighbours { get; set; }
        /// <summary>How near another group is a neighbour.</summary>
        public double NeighbourM { get; set; }
        /// <summary>Gained in a beat with a steady neighbour that is not pinned.</summary>
        public double MoralePerSupportedBeat { get; set; }
        /// <summary>Gained in a beat for each level it is dug in.</summary>
        public double MoralePerDugInLevel { get; set; }
        /// <summary>Gained in a beat by a steady group.</summary>
        public double MoralePerSteadyBeat { get; set; }
        /// <summary>Gained in a beat in which nobody shoots at it.</summary>
        public double MoralePerQuietBeat { get; set; }

        // ----- movement -----
        public double PersonSpeedMs { get; set; }
        /// <summary>In contact, over open country.</summary>
        public double VehicleSpeedMs { get; set; }
        /// <summary>A vehicle without an engine, pushed by its crew.</summary>
        public double PushedSpeedMs { get; set; }
        /// <summary>How much faster vehicles go when they do not advance on the enemy. Data from before there was this: no faster.</summary>
        public GroundHasteRulesBlueprint Haste { get; set; } = new();
        /// <summary>How groups on land cross the ground in dashes. Null, as in data from before there was this: all of them move all the time, at the speeds above.</summary>
        public GroundDashRulesBlueprint? Dash { get; set; }
        /// <summary>What groups do on contact, and how much the threat counts for their advance. Null, as in data from before there was this: they go on as ordered, every other beat near an enemy.</summary>
        public GroundDrillRulesBlueprint? Drill { get; set; }
        /// <summary>By kind of ground, on 1; 0 cannot be crossed, by anybody. The other values are for what <see cref="Mobility"/> says nothing of.</summary>
        public Dictionary<Pulsar4X.Api.Surfaces.SurfaceKind, double> GroundSpeed { get; set; } = new();
        /// <summary>A climb of 1 in 1 divides the speed by 1 plus this; less steep, less. For what <see cref="Mobility"/> says nothing of.</summary>
        public double ClimbSlowdown { get; set; }
        /// <summary>How each kind of mobility fares over the ground. One that is not here goes by <see cref="GroundSpeed"/> and <see cref="ClimbSlowdown"/>.</summary>
        public Dictionary<GroundMobility, GroundMobilityBlueprint> Mobility { get; set; } = new();
        /// <summary>
        /// How much ground pressure matters on a kind of ground, 0 to 1. A vehicle that presses harder than is usual for what it goes on
        /// (<see cref="GroundMobilityBlueprint.PressureKPa"/>) sinks in and is slower there, and one that presses less is faster.
        /// </summary>
        public Dictionary<Pulsar4X.Api.Surfaces.SurfaceKind, double> SoftGround { get; set; } = new();
        /// <summary>The same where there is cover enough for woods.</summary>
        public double SoftWoods { get; set; }
        /// <summary>What pressure leaves of the speed on ground that is as soft as can be: at the least and at the most.</summary>
        public double LeastPressureShare { get; set; } = 0.6;
        public double MostPressureShare { get; set; } = 1.15;
        /// <summary>Ground with at least this much cover counts as woods for <see cref="GroundMobilityBlueprint.WoodsSpeed"/>.</summary>
        public double WoodsAtCover { get; set; } = 0.3;

        // ----- digging in -----
        /// <summary>Beats of holding still, not suppressed, for one level. Levels go to 3.</summary>
        public double DigBeatsPerLevel { get; set; }
        /// <summary>Digging takes twice as long where the regolith or soil is thinner than this.</summary>
        public double DigDepthM { get; set; }
        /// <summary>Digging goes this many times faster where somebody has dug before, up to the level they left.</summary>
        public double TrenchDigFactor { get; set; }
        /// <summary>The arc in front in which digging in helps.</summary>
        public double DugInArcDeg { get; set; }
        /// <summary>By level, 0 to 3: how much can still be hit from the front, against the same group not dug in.</summary>
        public List<double> DugInExposure { get; set; } = new();
        /// <summary>By level, 0 to 3: how much of the suppression from the front counts.</summary>
        public List<double> DugInSuppression { get; set; } = new();

        // ----- being seen and hit -----
        /// <summary>From how far plain eyes always spot a moving person in the open within a few beats: the chance falls evenly to none there.</summary>
        public double SpotRangeM { get; set; }
        /// <summary>
        /// The size of that person, the mean of what they show from in front and from the side. What shows more is seen from further: the
        /// range grows with the size to this power. A third is a tank from two and a half times as far.
        /// </summary>
        public double SpotAreaM2 { get; set; }
        public double SpotAreaPower { get; set; }
        public double StillSpotShare { get; set; }
        /// <summary>For a group that fired in the beat before.</summary>
        public double FiringSpotShare { get; set; }
        /// <summary>The chance that those who are fired at spot the shooters by that. Null, as in data from before there was this: none, only <see cref="FiringSpotShare"/> at the next look.</summary>
        public GroundFireRevealRulesBlueprint? FireReveal { get; set; }
        /// <summary>How much of a standing person can be hit while they cross open ground, in rushes.</summary>
        public double MovingPersonExposure { get; set; }
        /// <summary>And while they stay in one place, lying or kneeling.</summary>
        public double StillPersonExposure { get; set; }
        /// <summary>Further share when their group is pinned, heads down.</summary>
        public double PinnedPersonExposure { get; set; }
        /// <summary>
        /// How far wrong shooters are (one sigma) about where in the smoke and grass each person of a group is. It adds to the gun's own
        /// spread, so that even the best gun seldom picks off single people far away. This is at <see cref="PersonPlaceErrorFullAtM"/> and beyond.
        /// </summary>
        public double PersonPlaceErrorM { get; set; }
        /// <summary>Nearer than this the error shrinks evenly with the distance, down to <see cref="PersonPlaceErrorLeastM"/>. 0: it is the same at any distance, as in data from before.</summary>
        public double PersonPlaceErrorFullAtM { get; set; }
        public double PersonPlaceErrorLeastM { get; set; }
        public double VehiclePlaceErrorM { get; set; }
        /// <summary>Fire of a group that moved this beat.</summary>
        public double MovingFireShare { get; set; }
        /// <summary>Only targets within this arc in front can be shot at.</summary>
        public double FireArcDeg { get; set; }

        // ----- the commander -----
        /// <summary>From an enemy it can see this near, a group moves every second beat while the others fire.</summary>
        public double ContactM { get; set; }
        /// <summary>No group attacks to nearer than this at an enemy in sight who is not pinned.</summary>
        public double StandOffM { get; set; }
        /// <summary>A group this much nearer the objective than the average of its task waits.</summary>
        public double WaitForOthersM { get; set; }
        /// <summary>How near the enemy the infantry of the pinning force stops to fire.</summary>
        public double PinFromM { get; set; }
        /// <summary>And its vehicles and guns, which reach further.</summary>
        public double VehiclePinFromM { get; set; }
        /// <summary>Share of an attacker's infantry groups, and of those of its vehicles with an engine, that go round; the rest pins.</summary>
        public double FlankShare { get; set; }
        /// <summary>How far to one side of the objective the flank march goes.</summary>
        public double FlankOutM { get; set; }
        /// <summary>A defender turns to an enemy outside its arc that is nearer than this share of the distance to those in front.</summary>
        public double TurnShare { get; set; }
        /// <summary>Defenders who are not suppressed turn on an enemy known to come round their side this near.</summary>
        public double ReactM { get; set; }
        /// <summary>And leave their posts by up to this much to meet it.</summary>
        public double ReserveM { get; set; }
        /// <summary>
        /// A group with less than this share of one of its rounds left is given more by whoever has supplies within <see cref="ResupplyWithinM"/>. With less
        /// than this of all it carries, it falls back to the trucks for more.
        /// </summary>
        public double ResupplyBelow { get; set; }
        public double ResupplyWithinM { get; set; }
        /// <summary>Where trucks and others without guns keep, and who goes back to them.</summary>
        public GroundSupplyRulesBlueprint Supply { get; set; } = new();

        /// <summary>What comes down on the battlefield from orbit.</summary>
        public BattleStrikeRulesBlueprint Strike { get; set; } = new();

        /// <summary>Smoke over the battlefield, and what it leaves of a laser. The curve is that of fights inside as well.</summary>
        public GroundSmokeRulesBlueprint Smoke { get; set; } = new();

        /// <summary>Guns that fire over hills, and those who direct them.</summary>
        public GroundIndirectFireRulesBlueprint IndirectFire { get; set; } = new();
        /// <summary>Soldiers who ride in vehicles.</summary>
        public GroundTransportRulesBlueprint Transport { get; set; } = new();
        /// <summary>An army that is landed from the sea against an enemy on the shore.</summary>
        public GroundLandingRulesBlueprint Landing { get; set; } = new();
        /// <summary>What medics and mechanics do while a clash lasts, and medics in a fight inside.</summary>
        public GroundCareRulesBlueprint Care { get; set; } = new();

        /// <summary>The share of its speed that anything keeps in a ford. A save from before there were any gets this number.</summary>
        public double FordSpeed { get; set; } = 0.4;
        /// <summary>A hovercraft gets up no slope that rises more metres for each one ahead, and through no more cover than this.</summary>
        public double HoverMostClimb { get; set; } = 0.2;
        public double HoverMostCover { get; set; } = 0.5;

        /// <summary>How an army looks for an enemy, or chases one.</summary>
        public GroundSearchRulesBlueprint Search { get; set; } = new();

        /// <summary>When a group in the open lays down its arms.</summary>
        public GroundSurrenderRulesBlueprint Surrender { get; set; } = new();

        /// <summary>Sandworms, and what others do about them.</summary>
        public GroundBurrowRulesBlueprint Burrow { get; set; } = new();

        // ----- the battlefield -----
        public BattleTerrainRulesBlueprint Terrain { get; set; } = new();
    }

    /// <summary>
    /// How sandworms fight (<see cref="GroundMobility.Burrower"/>): under the sand, where nobody sees or hits them, and up at whoever they hear. How fast they go there, their running gear and
    /// <see cref="GroundClashRulesBlueprint.Mobility"/> say. Saves and data from before there were any get these numbers.
    /// </summary>
    public class GroundBurrowRulesBlueprint
    {
        /// <summary>The ground that they can go under, where at least <see cref="LeastDepthM"/> of it is loose, in patches of at least <see cref="LeastCells"/> cells. They do not leave it. An array, since a list would be added to by the data and not replaced.</summary>
        public Pulsar4X.Api.Surfaces.SurfaceKind[] Grounds { get; set; } = { Pulsar4X.Api.Surfaces.SurfaceKind.Sand };
        public double LeastDepthM { get; set; } = 1;
        public int LeastCells { get; set; } = 40;
        /// <summary>The share of its speed that is left to one on top of the ground, where it lies when there is nothing to go under.</summary>
        public double SurfacePace { get; set; } = 0.1;
        /// <summary>How far one hears a group that moves or fires, and the share of that for one that keeps still.</summary>
        public double HearsM { get; set; } = 6000;
        public double StillHeardShare { get; set; } = 0.6;
        /// <summary>How near to somebody it has to be to come up at him. Also how far those who stand beside the sand are in danger.</summary>
        public double ReachM { get; set; } = 60;
        /// <summary>How long it lies on the sand before it goes down again, and the least time from one attack to the next.</summary>
        public double UpMinutes { get; set; } = 3;
        public double BetweenMinutes { get; set; } = 12;
        /// <summary>How likely it gets the one that it comes up under, and what share of those whom its body could come down on it crushes.</summary>
        public double TakesChance { get; set; } = 0.85;
        public double CrushShare { get; set; } = 0.25;
        /// <summary>The suppression that it adds to those who see it come up within this distance.</summary>
        public double SuppressionM { get; set; } = 200;
        public double Suppression { get; set; } = 50;
        /// <summary>When it has swallowed somebody in so many attacks, it has fed and goes away.</summary>
        public int MostMeals { get; set; } = 4;
        /// <summary>How high the dust stands over one that goes under the sand, and how far off that is seen.</summary>
        public double DustM { get; set; } = 12;
        public double DustSeenM { get; set; } = 4000;
        /// <summary>A group on the sand that has wormsign in sight goes to ground that no worm can get to, when there is some within this distance.</summary>
        public double RefugeM { get; set; } = 400;
    }

    /// <summary>How a side goes over the field in a battle without an objective. Saves and data from before there were any get these numbers.</summary>
    public class GroundSearchRulesBlueprint
    {
        /// <summary>The most that lies between two groups that sweep side by side. When there are too few for the whole field they go over it in several strips.</summary>
        public double LaneM { get; set; } = 500;
        /// <summary>A sweeping group turns to an enemy that its side sees, or to where it last saw one, when that is no further away than this.</summary>
        public double HuntWithinM { get; set; } = 2000;
    }

    /// <summary>
    /// When a group in the open surrenders: its will to fight is gone, or it is shaken and starving, out of ammunition or cut off; an enemy with more will to fight is upon it; it cannot get away from him, and no steady
    /// group of its own side is there to help. Saves and data from before there were any get these numbers.
    /// </summary>
    public class GroundSurrenderRulesBlueprint
    {
        /// <summary>How near the enemy has to be, and how near help. More than <see cref="GroundClashRulesBlueprint.StandOffM"/>, where attackers stop before one who still fights. 0: nobody surrenders.</summary>
        public double WithinM { get; set; } = 100;
        /// <summary>It is starving after so many days without food.</summary>
        public double HungryDays { get; set; } = 3;
        /// <summary>It is out of ammunition with less than this share of what its guns can have.</summary>
        public double AmmoShare { get; set; } = 0.1;
        /// <summary>It is cut off by an enemy this near who stands towards its way home, whatever it still has with it.</summary>
        public double CutOffWithinM { get; set; } = 500;
    }

    /// <summary>
    /// How aimed fire gives away who fires: the chance that a group spots another that fires at it for a whole beat at its full rate. It grows with the calibre and falls
    /// with the distance. Less fire is a smaller chance, by the rounds and not by the number of volleys, so that it does not matter in how many steps a beat is fought.
    /// </summary>
    public class GroundFireRevealRulesBlueprint
    {
        /// <summary>For a gun of this calibre, <see cref="Chance"/> is the chance from close by, and at <see cref="FallsOffM"/> some 37 % of that is left (e to the minus one).</summary>
        public double ReferenceMm { get; set; } = 20;
        public double Chance { get; set; }
        /// <summary>The chance from close by grows with the calibre to this power, up to <see cref="MostChance"/>.</summary>
        public double ChancePower { get; set; }
        public double MostChance { get; set; } = 1;
        public double FallsOffM { get; set; }
        /// <summary>The distance at which it falls off grows with the calibre to this power.</summary>
        public double FallsOffPower { get; set; }
        /// <summary>A laser, without flash or bang, gives itself away like a gun of this calibre when its pulse has <see cref="LaserKJ"/>. As with shells the calibre goes by the cube root of the energy.</summary>
        public double LaserMm { get; set; }
        public double LaserKJ { get; set; } = 100;
    }

    /// <summary>
    /// The steps that a beat is fought in while the two sides are in contact: groups decide, move, spot and fire in each. The rules stay per beat, whatever the number,
    /// and so do reports and their playback.
    /// </summary>
    public class GroundStepRulesBlueprint
    {
        /// <summary>1: a beat is always fought in one.</summary>
        public int PerBeat { get; set; } = 1;
        /// <summary>There is contact with a spotted enemy this near to a group, and after any shot from or at somebody on the ground.</summary>
        public double WithinM { get; set; }
        /// <summary>It lasts so many beats longer than that.</summary>
        public int HoldBeats { get; set; }
        /// <summary>
        /// What the suppression by fire on the ground counts in a step, against a whole beat. In that a group that fire stops goes on to where it was going first; in a step it stops
        /// at once, so with 1 the same fire would stop far more attacks.
        /// </summary>
        public double SuppressionShare { get; set; } = 1;
    }

    /// <summary>
    /// How many times <see cref="GroundClashRulesBlueprint.VehicleSpeedMs"/> vehicles with an engine do on land when they are not advancing on the enemy. Soldiers, guns
    /// that are pushed, and whatever is on water keep their speed.
    /// </summary>
    public class GroundHasteRulesBlueprint
    {
        /// <summary>Withdrawing and running away.</summary>
        public double WithdrawPace { get; set; } = 1;
        /// <summary>Going round the flank, and artillery that changes its place, while no enemy has spotted them.</summary>
        public double FlankPace { get; set; } = 1;
        /// <summary>Trucks that follow the line or fall back, and vehicles on the way to them and back.</summary>
        public double SupplyPace { get; set; } = 1;
        /// <summary>
        /// So near to an enemy it knows of or sees, a group goes on at the slow pace for the rest of the beat. For one that withdraws or is after supplies only enemies ahead of it count.
        /// </summary>
        public double WaryWithinM { get; set; }
        /// <summary>What the power of the engine makes of these speeds.</summary>
        public GroundPowerPaceBlueprint Power { get; set; } = new();
    }

    /// <summary>
    /// Fire and movement in a group on land: part of it goes in short dashes with pauses between, while the rest stay and cover. On average it gets on by the speed of a dash,
    /// times the share of its members that move, times the share of their time in which they run. Guns that are pushed and whatever is on water move as they did, and so does whoever is in a group with them.
    /// </summary>
    public class GroundDashRulesBlueprint
    {
        /// <summary>The speed in a dash on good ground: of a person, and of a vehicle with <see cref="GroundPowerPaceBlueprint.Usual"/> power and usual running gear.</summary>
        public double PersonMs { get; set; }
        public double VehicleMs { get; set; }
        public GroundPowerPaceBlueprint Power { get; set; } = new();
        /// <summary>When no contact is to be expected, and for all who withdraw, run away, march round a flank unseen or drive for supplies.</summary>
        public GroundDashShareBlueprint Unlikely { get; set; } = new();
        /// <summary>With a known enemy within <see cref="PossibleWithinM"/>, when it is spotted itself, and for an attacker so near to the objective.</summary>
        public GroundDashShareBlueprint Possible { get; set; } = new();
        /// <summary>When it was shot at within the last beat.</summary>
        public GroundDashShareBlueprint UnderFire { get; set; } = new();
        public double PossibleWithinM { get; set; }
        /// <summary>The fire of those whose turn it is to move, on that of the others. They aim as on the move.</summary>
        public double MovingFireShare { get; set; }
        /// <summary>How much of a standing person can be hit in a dash, and while they cover the others or rest between two dashes.</summary>
        public double DashingPersonExposure { get; set; } = 1;
        public double CoveringPersonExposure { get; set; } = 1;
        /// <summary>How far wrong shooters are about where one in a dash will be, as a share of the way it goes while the round flies. Nothing for lasers and guided missiles.</summary>
        public double LeadErrorShare { get; set; }
    }

    /// <summary>
    /// The contact drill of a fighting group on land: it wins the firefight, then assaults or breaks off, and reorganises when that is over. Each group goes by its own situation.
    /// Defenders and those who pin the enemy from the front fire as the others do, but neither assault nor break off.
    /// </summary>
    public class GroundDrillRulesBlueprint
    {
        /// <summary>On contact it halts for so long, if it is not a defender, and fires so many times its usual rounds.</summary>
        public double FirefightMinutes { get; set; }
        public double FirefightFireShare { get; set; } = 1;
        /// <summary>After so long an attacker who is neither suppressed nor losing goes on in any case.</summary>
        public double MostFirefightMinutes { get; set; }
        /// <summary>
        /// The odds are what it can do to the enemy it can hurt most, over what all who can fire at it do to it, each of them sharing its fire out among all it sees. From these on it assaults.
        /// </summary>
        public double AssaultOdds { get; set; }
        /// <summary>The same when the enemy it fires at is suppressed.</summary>
        public double SuppressedEnemyOdds { get; set; }
        /// <summary>
        /// It is losing with odds as bad as this, when it is also shaken, has lost this share of those who were fit at the contact, or is still suppressed after <see cref="MostFirefightMinutes"/>.
        /// </summary>
        public double LosingOdds { get; set; }
        public double LosingLossShare { get; set; } = 1;
        /// <summary>So long it stays in an assault before fire that suppresses it makes it take up the firefight again.</summary>
        public double LeastAssaultMinutes { get; set; }
        /// <summary>How far it goes back when it breaks off, and how often it does so in a clash before it gives up the fight instead.</summary>
        public double BreakOffM { get; set; }
        public int MostBreakOffs { get; set; }
        /// <summary>Contact is over when it has fired at nobody for so long, and nobody at it.</summary>
        public double ContactLostMinutes { get; set; }
        /// <summary>It then sorts itself out for so long, with so much of its fire and of its pace. Fire at it cuts that short.</summary>
        public double ReorganiseMinutes { get; set; }
        public double ReorganiseFireShare { get; set; } = 1;
        public double ReorganisePace { get; set; } = 1;
        /// <summary>
        /// On the average speed of <see cref="GroundClashRulesBlueprint.Dash"/>, by shorter or longer pauses: when no contact is to be expected, when the enemy it fires at is suppressed or
        /// runs, and under fire otherwise. Not for those who withdraw or hurry.
        /// </summary>
        public double UnlikelyPace { get; set; } = 1;
        public double SuppressedEnemyPace { get; set; } = 1;
        public double UnderFirePace { get; set; } = 1;
    }

    /// <summary>How a group moves in one kind of situation.</summary>
    public class GroundDashShareBlueprint
    {
        /// <summary>The members whose turn it is to move, on all. One that is alone moves in that share of the steps of a beat instead.</summary>
        public double Share { get; set; } = 1;
        /// <summary>The share of that turn in which they run, soldiers and vehicles; the rest is pauses.</summary>
        public double PersonRuns { get; set; } = 1;
        public double VehicleRuns { get; set; } = 1;
    }

    /// <summary>
    /// What the power of a vehicle for its weight makes of a speed (<see cref="Pulsar4X.GroundCombat.GroundGoing.PowerShare"/>). Power is counted against what full speed in an advance takes,
    /// about 10 kW a tonne: with half of that a vehicle has half the speed, and what it has beyond that counts for less and less.
    /// </summary>
    public class GroundPowerPaceBlueprint
    {
        /// <summary>The power at which the speed is just what the rules say.</summary>
        public double Usual { get; set; } = 1;
        /// <summary>Beyond 1, the speed grows with the power to this power. 0: not at all.</summary>
        public double Returns { get; set; }
        /// <summary>The most that power makes of a speed, against that of a vehicle with a power of 1.</summary>
        public double Most { get; set; } = 1;
    }

    /// <summary>How fast one kind of mobility is over the ground, on 1 for its full speed.</summary>
    public class GroundMobilityBlueprint
    {
        /// <summary>
        /// By kind of ground, more than 0. One that is not here has the value that all share
        /// (<see cref="GroundClashRulesBlueprint.GroundSpeed"/>), and what nobody can cross there cannot be crossed whatever stands here.
        /// </summary>
        public Dictionary<Pulsar4X.Api.Surfaces.SurfaceKind, double> GroundSpeed { get; set; } = new();
        /// <summary>In woods, scrub, rocks or ruins, unless the ground there is slower still.</summary>
        public double WoodsSpeed { get; set; } = 1;
        /// <summary>On a road or a bridge, unless the ground beside it is faster.</summary>
        public double RoadSpeed { get; set; } = 1;
        /// <summary>The ground pressure, under the wheels, that is usual for it (<see cref="GroundClashRulesBlueprint.SoftGround"/>). 0: pressure is nothing to it.</summary>
        public double PressureKPa { get; set; }
        /// <summary>As <see cref="GroundClashRulesBlueprint.ClimbSlowdown"/>, which it has when this is null.</summary>
        public double? ClimbSlowdown { get; set; }
    }

    /// <summary>
    /// What a strike does on a battlefield. Strikes on colonies have their own numbers (<see cref="Pulsar4X.Weapons.GroundStrike"/>).
    /// </summary>
    public class BattleStrikeRulesBlueprint
    {
        /// <summary>Of the energy a slug brings down, the share that acts as blast. The rest digs the crater.</summary>
        public double SlugBlastShare { get; set; }
        /// <summary>Times the cube root of the blast in kilograms of TNT.</summary>
        public double LethalMPerCubeRootKg { get; set; }
        /// <summary>
        /// For a shell fired straight: the share of the people within that radius who are hit. A third is a blast that falls off evenly from the
        /// burst to the edge.
        /// </summary>
        public double DirectBlastShare { get; set; } = 0.33;
        public double SuppressionMPerCubeRootKg { get; set; }
        /// <summary>Suppression added to a group that lies wholly inside the suppression radius; one partly in it, part of this.</summary>
        public double Suppression { get; set; }
        /// <summary>By dug-in level, 0 to 3: the share of the people inside the lethal radius who are hit.</summary>
        public List<double> DugInExposure { get; set; } = new();
        /// <summary>The same for a pinned group in the open.</summary>
        public double PinnedExposure { get; set; }
        /// <summary>The lethal radius against vehicles, on that against people. It stops them; only a direct hit destroys one.</summary>
        public double VehicleRadiusShare { get; set; }
        /// <summary>The circle a group is spread over.</summary>
        public double FootprintM { get; set; }
        /// <summary>And once strikes have begun to land on its side, in the open.</summary>
        public double SpreadFootprintM { get; set; }
        /// <summary>Spotters do not call for a strike this near their own groups.</summary>
        public double DangerCloseM { get; set; }

        // ----- missiles from orbit, by their aim point -----
        /// <summary>The ground round that stands for the warhead of a missile that a seeker brings down on a vehicle's roof. Empty: they have no seeker.</summary>
        public string TopAttackRound { get; set; } = "";
        /// <summary>How far from where the missile comes down its seeker finds a vehicle, and the chance that it then hits one that nothing covers.</summary>
        public double SeekerRadiusM { get; set; }
        public double SeekerHitChance { get; set; }
        /// <summary>Share of the missile's blast that still acts on the ground round it, for a top attack and for a bunker buster, which goes off deep down.</summary>
        public double TopAttackBlastShare { get; set; }
        public double BunkerBusterBlastShare { get; set; }
        /// <summary>A bunker buster treats a group as dug in by so many levels less than it is. A guided missile of a group on the ground does too.</summary>
        public int BunkerBusterLevels { get; set; }
        /// <summary>And one from orbit brings down so many levels of what a group within its lethal radius has dug.</summary>
        public double BunkerBusterCollapses { get; set; }
    }

    /// <summary>
    /// Smoke over a battlefield, 0 to 100 in each cell of the ground. Bursts, burning vehicles and smoke shells make it, and it drifts away from
    /// beat to beat. It weakens lasers, and hides who is in it or behind it: thin smoke shortens the range of sight and spoils the aim, thick smoke
    /// cuts the line of sight. Smoke that hides heat as well (<see cref="GroundRoundBlueprint.BlocksThermal"/>) is counted apart in each cell.
    /// </summary>
    public class GroundSmokeRulesBlueprint
    {
        /// <summary>A point of the curve: how much of a laser's energy gets through so much smoke.</summary>
        public class PointBlueprint
        {
            public double Smoke { get; set; }
            public double Share { get; set; }
        }

        /// <summary>In order of smoke, with straight lines between the points. Empty: smoke does nothing to a laser.</summary>
        public List<PointBlueprint> BeamShare { get; set; } = new();
        /// <summary>So many metres through smoke of 100 count as smoke of 100 on the curve; half as many, as smoke of 50.</summary>
        public double DepthM { get; set; } = 1;

        // ----- sight; without these numbers smoke hides nobody -----
        /// <summary>As <see cref="DepthM"/>, for eyes: smoke hides sooner than it stops a laser.</summary>
        public double SightDepthM { get; set; } = 1;
        /// <summary>By the smoke on the way, what is left of the range from which a group is spotted. In order of smoke, with straight lines between the points.</summary>
        public List<PointBlueprint> SightShare { get; set; } = new();
        /// <summary>With so much smoke or more on the way nobody sees through: the target is no longer spotted, and no gun is aimed straight at it. 0: smoke never does that.</summary>
        public double BlocksSightAt { get; set; }
        /// <summary>What smoke of 100 on the way would leave of the chance to hit with a gun aimed straight, as <see cref="GroundInteriorRulesBlueprint.SmokeHitShare"/> does in a room; less smoke leaves more.</summary>
        public double HitShare { get; set; } = 1;

        // ----- where it comes from, and how long it stays -----
        /// <summary>What is left of it after a beat.</summary>
        public double KeptPerBeat { get; set; }
        /// <summary>No smoke hangs in air thinner than this.</summary>
        public double LeastAirKgM3 { get; set; }
        /// <summary>The smoke and dust of a burst, and how far they reach, times the cube root of its blast in kilograms of TNT.</summary>
        public double PerCubeRootKg { get; set; }
        public double RadiusMPerCubeRootKg { get; set; }
        /// <summary>How far the smoke of one smoke shell, or of what a unit hides itself with, reaches.</summary>
        public double ShellRadiusM { get; set; }
        /// <summary>Artillery fires no more smoke at a group with more than this over it, and no group hides itself in more.</summary>
        public double EnoughSmoke { get; set; }
        /// <summary>
        /// Ground with less cover than this is open. A group that is spotted and under fire uses its own smoke
        /// (<see cref="GroundComponentBlueprint.SelfSmokeRound"/>) when it pulls back, when it is pinned or shaken in the open with nothing dug, and,
        /// as a transport, when soldiers get out of it.
        /// </summary>
        public double OpenCover { get; set; }

        // ----- screens: smoke that artillery lays before an enemy for those of its side who advance on it over open ground -----
        /// <summary>So many smoke shells a battery fires for it in a beat, at most. 0: no screens, and artillery lays smoke on lasers only.</summary>
        public int ScreenShells { get; set; }
        /// <summary>How far before the enemy, on the way to those who advance, it is laid.</summary>
        public double ScreenAheadM { get; set; }
        /// <summary>
        /// No screen before an enemy whom the side hits this many times as hard as that enemy hits those who advance, each by the share of the
        /// group that a beat of direct fire can be expected to take out: such an enemy is better left in sight.
        /// </summary>
        public double OutgunnedAt { get; set; }
        /// <summary>What a burning vehicle adds in a beat, and for how many beats.</summary>
        public double WreckPerBeat { get; set; }
        public int WreckBeats { get; set; }
    }

    /// <summary>
    /// How guns with <see cref="GroundComponentBlueprint.Indirect"/> fight, and what a forward observer is worth to them and to ships in orbit.
    /// An observer is a group with <see cref="GroundComponentBlueprint.Observer"/> gear that sees the target itself, and is neither pinned nor running.
    /// </summary>
    public class GroundIndirectFireRulesBlueprint
    {
        /// <summary>What is left of the scatter of shells, and of rounds from orbit, that an observer directs.</summary>
        public double ObservedScatterShare { get; set; }
        /// <summary>
        /// Seconds from the report of a target until the guns fire. With the flight of the shells it is the time in which a target that moves
        /// gets away from where they are aimed. For a strike from orbit that time is one beat.
        /// </summary>
        public double FireDirectionDelayS { get; set; }
        /// <summary>What is left of that time, for shells and for strikes from orbit, when an observer leads the target. 0: they are aimed at where it is.</summary>
        public double ObservedLeadLagShare { get; set; }
        /// <summary>Share of their rounds that the guns fire at a target that no observer sees: they wait for reports.</summary>
        public double UnobservedFireShare { get; set; }
        /// <summary>An attacker's guns stay at least this far from the objective.</summary>
        public double StandOffM { get; set; }
        /// <summary>How far behind its front line an army puts its guns.</summary>
        public double BehindLineM { get; set; }
        /// <summary>A group of observers goes forward until it sees an enemy this near, and stops there to watch.</summary>
        public double ObserveFromM { get; set; }
    }

    /// <summary>
    /// How soldiers ride into a clash in vehicles with <see cref="GroundComponentBlueprint.Seats"/>. Aboard they neither fire nor are fired at: what
    /// hits the vehicle has to get through its armour first. All 0: nobody rides.
    /// </summary>
    public class GroundTransportRulesBlueprint
    {
        /// <summary>An attacking group gets in at the start of a clash when its transport is this near, and no enemy is within <see cref="DismountFromEnemyM"/>.</summary>
        public double MountWithinM { get; set; }

        // ----- getting out: whatever comes first -----
        /// <summary>An enemy that its side knows of is this near.</summary>
        public double DismountFromEnemyM { get; set; }
        /// <summary>The objective is this near.</summary>
        public double DismountFromObjectiveM { get; set; }
        /// <summary>The transport is in cover of at least this share, with a known enemy within <see cref="CoverFromEnemyM"/>.</summary>
        public double DismountInCover { get; set; }
        public double CoverFromEnemyM { get; set; }
        /// <summary>The transport has this much suppression. A hit that damages one of its vehicles is enough by itself.</summary>
        public double DismountAtSuppression { get; set; }
        /// <summary>How far from the middle of its transport a group gets out.</summary>
        public double DismountGapM { get; set; }

        // ----- a vehicle knocked out with soldiers in it -----
        /// <summary>Chance for each of them to be out as well, and to be wounded.</summary>
        public double LossChance { get; set; }
        public double HurtChance { get; set; }
        /// <summary>Chance to be out when the vehicle blew up.</summary>
        public double BlownUpLossChance { get; set; }
        /// <summary>Morale that it costs those who bail out, on top of that of their losses, and the suppression they start with.</summary>
        public double BailOutMorale { get; set; }
        public double BailOutSuppression { get; set; }

        // ----- once they are out -----
        /// <summary>A transport with a gun stays this far behind those it brought, on the side away from the enemy.</summary>
        public double SupportBehindM { get; set; }
        /// <summary>One without goes back until it is this far from the objective and from every enemy it knows of.</summary>
        public double PullBackM { get; set; }
    }

    /// <summary>
    /// How an army fares that goes ashore from the vessels of a flotilla under fire. The values here are those of the game data, for saves and data from
    /// before there were any.
    /// </summary>
    public class GroundLandingRulesBlueprint
    {
        /// <summary>Beats that landing craft lie at the beach for each group they put ashore, one after the other.</summary>
        public int UnloadBeatsPerGroup { get; set; } = 2;
        /// <summary>What craft with troops aboard show to those who fire at them, against others. 1: no more than any vessel of their size. More for slower and clumsier craft, less for those that come in under smoke or by night.</summary>
        public double CraftExposure { get; set; } = 1;
        /// <summary>The chance for each soldier and vehicle aboard a craft that goes down to be lost with it. 1: all, as when a flotilla loses vessels at sea.</summary>
        public double SunkLossChance { get; set; } = 1;
        /// <summary>The chance for each soldier aboard a craft that is hit and damaged, but stays afloat, to be wounded.</summary>
        public double DamagedHurtChance { get; set; } = 0.1;
    }

    /// <summary>
    /// How groups without guns keep out of the fire, and how those who are short of ammunition come back to them. The values here are those of the game
    /// data, for saves from before there were any.
    /// </summary>
    public class GroundSupplyRulesBlueprint
    {
        /// <summary>How far behind the rearmost group of the fighting line of their formation they stay, for those on the first level (<see cref="Pulsar4X.GroundCombat.SupportTrucks"/>).</summary>
        public double BehindLineM { get; set; } = 600;
        /// <summary>How much further back each level of formations above that is, and how much further beyond the enemy's reach.</summary>
        public double LevelM { get; set; } = 400;
        /// <summary>How far the support vehicles of a fighting group stay behind it.</summary>
        public double BehindGroupM { get; set; } = 300;
        /// <summary>A support vehicle is armoured from this many mm of plate at the front, sides and rear. It keeps only out of contact, and not out of the reach of every gun.</summary>
        public double ArmouredFromMm { get; set; } = 8;
        /// <summary>A vehicle with a gun counts as a support vehicle when what it carries for others is at least this share of its weight.</summary>
        public double ArmedLoadShare { get; set; } = 0.15;
        /// <summary>And how far beyond the reach of every enemy they know of who could see them.</summary>
        public double ReachMarginM { get; set; } = 200;
        /// <summary>Fired on, they go back at least this much further.</summary>
        public double FallBackM { get; set; } = 500;
        /// <summary>They move up behind a line that has gone this much further on, once nobody has shot at them and they have not had to go back for so many beats.</summary>
        public double MoveUpM { get; set; } = 400;
        public int MoveUpQuietBeats { get; set; } = 6;
        /// <summary>The most of a side's fighting groups that are away for ammunition at once, as a share; one always may.</summary>
        public double MostAwayShare { get; set; } = 0.33;
    }

    /// <summary>
    /// What medics (<see cref="GroundComponentBlueprint.MedicalCare"/>) and mechanics (<see cref="GroundComponentBlueprint.RepairSkill"/>) do in a
    /// clash. Whoever they save stays out of it until it is over. All 0: nothing.
    /// </summary>
    public class GroundCareRulesBlueprint
    {
        /// <summary>What those in the other groups of its side count for a group that has none or too few of its own, against 1 for its own.</summary>
        public double SupportShare { get; set; }
        /// <summary>With all the medics they need, the share of those who would die who are kept alive.</summary>
        public double MostPeopleSaved { get; set; }
        /// <summary>With all the mechanics they need, the share of the vehicles knocked out that can be put right later. One that blew up never can.</summary>
        public double MostVehiclesSaved { get; set; }
        /// <summary>With all the medics it needs, how much less morale a group loses for its dead and wounded: a share, 0 to 1.</summary>
        public double MostMoraleSavedByMedics { get; set; }
        /// <summary>And with all the mechanics, for its vehicles that are knocked out or damaged.</summary>
        public double MostMoraleSavedByMechanics { get; set; }
    }

    /// <summary>
    /// The types of battle (<see cref="Pulsar4X.GroundCombat.BattleTypes"/>): what decides which one a meeting becomes, and the rules of those without an objective. Saves and data from before
    /// there were any get these numbers.
    /// </summary>
    public class GroundBattleTypeRulesBlueprint
    {
        // ----- which type -----
        /// <summary>A battle this near to a colony is about the place, and has an objective.</summary>
        public double NearColonyKm { get; set; } = 10;
        /// <summary>So is one against an army that stood on the defence and is dug in to this level.</summary>
        public double DugInLevel { get; set; } = 1;
        /// <summary>Two armies on the march whose ways are no further apart than this: the one ahead was overtaken from behind.</summary>
        public double OvertakenWithinDeg { get; set; } = 45;

        // ----- search and destroy, and what follows a pursuit when nobody has got away -----
        /// <summary>So many clashes in a row without a shot end it when nobody went to look for the enemy. When somebody did it takes <see cref="GroundBattleRulesBlueprint.QuietClashesToEnd"/>.</summary>
        public int QuietClashesWithoutSearch { get; set; } = 1;
        /// <summary>After so many clashes it is over in any case.</summary>
        public int MostClashes { get; set; } = 10;
        /// <summary>Those who wait for the enemy take the best cover within this distance before the first clash.</summary>
        public double AmbushWithinM { get; set; } = 250;

        // ----- pursuit -----
        /// <summary>Length and width of the field, which is larger than others.</summary>
        public double PursuitFieldM { get; set; } = 6000;
        /// <summary>How far from its edge the pursuer starts.</summary>
        public double PursuerFromEdgeM { get; set; } = 200;

        // ----- what the AI does in them -----
        /// <summary>It attacks when it has this much of the enemy's strength, and leaves when it has less than <see cref="HopelessBelowStrength"/>.</summary>
        public double AttacksAtStrength { get; set; } = 1.25;
        public double HopelessBelowStrength { get; set; } = 0.1;
        /// <summary>Its army that was caught turns and fights with this much of the pursuer's strength.</summary>
        public double TurnsAtStrength { get; set; } = 0.7;
        /// <summary>With so much less when the fastest pursuers are <see cref="FasterBy"/> times as fast as it.</summary>
        public double LessWhenSlower { get; set; } = 0.2;
        public double FasterBy { get; set; } = 1.2;
        /// <summary>And with so much more when it is hungry, its morale is lower than <see cref="WornBelowMorale"/> or it has less than <see cref="ShortOfAmmoBelow"/> of its ammunition.</summary>
        public double MoreWhenWorn { get; set; } = 0.3;
        public double WornBelowMorale { get; set; } = 50;
        public double ShortOfAmmoBelow { get; set; } = 0.3;
        /// <summary>With less than this share it always runs.</summary>
        public double LeastAmmoToFight { get; set; } = 0.1;
    }

    /// <summary>What happens between the clashes of a battle (<see cref="Pulsar4X.GroundCombat.GroundBattle"/>), and on the march to it.</summary>
    public class GroundBattleRulesBlueprint
    {
        // ----- time -----
        /// <summary>From the opening of one clash to that of the next.</summary>
        public double HoursBetweenClashes { get; set; }
        /// <summary>So many clashes in a row without a shot end the battle.</summary>
        public int QuietClashesToEnd { get; set; }

        // ----- the commander -----
        /// <summary>How far from the objective an army forms up.</summary>
        public double StartLineM { get; set; }
        /// <summary>How far in front of the objective a defender does.</summary>
        public double PostedM { get; set; }
        /// <summary>
        /// No group is deployed nearer than this to one of the enemy, whichever ways the armies come from (<see cref="Pulsar4X.GroundCombat.GroundBattle.Join"/>).
        /// Data and saves from before there was this get this number.
        /// </summary>
        public double LeastDeploymentGapM { get; set; } = 1000;
        public double GroupSpacingM { get; set; }
        /// <summary>An army with orders to attack does so on days when its strength is at least this share of the enemy's.</summary>
        public double AttackAtStrength { get; set; }
        /// <summary>
        /// An army leaves the battle when, after the night, the average morale of the groups with guns it came with is less than this. Those
        /// still broken count as 0.
        /// </summary>
        public double GivesUpBelowMorale { get; set; }

        /// <summary>Which type a battle is, and what is special about those without an objective.</summary>
        public GroundBattleTypeRulesBlueprint Types { get; set; } = new();

        // ----- a landing from the sea: whoever holds the shore. Data from before there were any landings under fire get these numbers -----
        /// <summary>How far behind the beach the defenders have their positions.</summary>
        public double ShorePostM { get; set; } = 60;
        /// <summary>The level that defenders who were at the shore before the landing are dug in there: at least, and after <see cref="HoursToDigIn"/>.</summary>
        public double[] ShoreDugIn { get; set; } = { 1, 2 };

        // ----- the night -----
        /// <summary>Groups in contact that are not dug in pull back by this much.</summary>
        public double PullBackM { get; set; }
        /// <summary>What is left of a group's suppression in the morning.</summary>
        public double SuppressionKept { get; set; }
        /// <summary>Morale gained in a night by a group that has food and ammunition.</summary>
        public double MoralePerNight { get; set; }
        /// <summary>And by one that has nothing left to eat, or less than <see cref="GroundBattleTypeRulesBlueprint.ShortOfAmmoBelow"/> of its ammunition.</summary>
        public double MoralePerNightShort { get; set; } = 10;
        /// <summary>The most morale a group can get back is 100 less this times the share of its members that are gone.</summary>
        public double MoraleCapPerLoss { get; set; }
        /// <summary>And less this for each clash its army has been in: nobody goes on for ever.</summary>
        public double MoraleCapPerClash { get; set; }
        /// <summary>The level a group that stays in place is dug in by the morning, half that where the soil is thin.</summary>
        public double DugInByMorning { get; set; }
        /// <summary>The chance for each lost gun or track of a vehicle still in the fight to be put right in a night, with supplies.</summary>
        public double RepairChance { get; set; }
        /// <summary>Supplies one such repair takes.</summary>
        public double RepairKg { get; set; }
        /// <summary>Share of the wounded taken from the field who come back when the battle is over.</summary>
        public double WoundedReturnShare { get; set; }

        // ----- medics and mechanics after a clash: an army without any goes by the numbers above -----
        /// <summary>With all the medics they need, the <see cref="WoundedReturnShare"/>.</summary>
        public double MostWoundedReturn { get; set; }
        /// <summary>And the share of the wounded who are back in their group by the next morning, while the battle goes on.</summary>
        public double MostWoundedBackByMorning { get; set; }
        /// <summary>Supplies that medics use for one of the wounded.</summary>
        public double WoundedKg { get; set; }
        /// <summary>What the care of medics who have no supplies is worth, against 1.</summary>
        public double CareWithoutSupplies { get; set; }
        /// <summary>With all the mechanics they need, the <see cref="RepairChance"/>.</summary>
        public double MostRepairChance { get; set; }
        /// <summary>And the share of <see cref="RepairKg"/> that a repair takes less.</summary>
        public double MostRepairKgSaved { get; set; }
        /// <summary>And the share of the vehicles still broken when the battle is over that go home whole.</summary>
        public double MostRepairedAfterBattle { get; set; }

        // ----- supply -----
        /// <summary>Share of its fuel that a vehicle burns in a day at the front, on top of what it drives in a clash.</summary>
        public double FuelShareADay { get; set; }
        /// <summary>
        /// A vehicle whose own tanks take it further than this has the rest for others, like a tanker (<see cref="Pulsar4X.GroundCombat.GroundPropulsion.FuelOf"/>). 0: it keeps all of it.
        /// </summary>
        public double OwnFuelKm { get; set; } = 500;

        // ----- what stays on the map -----
        /// <summary>Cover that a wreck and a crater add to their cell, and the most they can bring it to.</summary>
        public double WreckCover { get; set; }
        public double CraterCover { get; set; }
        public double MostMadeCover { get; set; }

        // ----- the march -----
        /// <summary>The pace of an army on foot.</summary>
        public double MarchKmPerDay { get; set; }
        /// <summary>
        /// That of an army in which everybody rides or drives (<see cref="Pulsar4X.GroundCombat.GroundTransports.AllRide"/>). One group without seats
        /// holds the whole army to the pace on foot. 0: there is no such march.
        /// </summary>
        public double MountedMarchKmPerDay { get; set; }
        /// <summary>What power for its weight makes of that for each vehicle on land; the slowest sets the pace. Null, as in data from before there was this: nothing.</summary>
        public GroundPowerPaceBlueprint? MarchPower { get; set; }
        /// <summary>What a vehicle burns for a km on the map, against a km across country in a fight. 0: marches take no fuel.</summary>
        public double MarchFuelShare { get; set; } = 1;
        /// <summary>An army so near to a colony of its faction eats from its stock, and is filled up with fuel and supplies there.</summary>
        public double ColonyReachKm { get; set; } = 25;
        /// <summary>How long an army without food lives on what everybody carries.</summary>
        public double RationDays { get; set; } = 3;
        /// <summary>
        /// The morale that each day without food takes after that, and the floor that hunger alone brings nobody below. The floor has to stay above
        /// <see cref="GivesUpBelowMorale"/>, <see cref="GroundClashRulesBlueprint.RoutsBelow"/> and <see cref="GroundClashRulesBlueprint.ArmyWithdrawsBelowMorale"/>, or a hungry army runs from every battle.
        /// </summary>
        public double HungerMoralePerDay { get; set; } = 10;
        public double HungerMoraleFloor { get; set; } = 40;
        /// <summary>The share of its people that a homeless army loses in a day once its rations are gone (<see cref="Pulsar4X.GroundCombat.ArmyHomes"/>), and with fewer than how many left it disbands.</summary>
        public double DesertersPerDay { get; set; } = 0.1;
        public int DisbandsBelow { get; set; } = 10;
        /// <summary>The grid on which a way round seas and lava is looked for.</summary>
        public double RouteGridDeg { get; set; }
        /// <summary>Hostile armies this near each other fight.</summary>
        public double ContactKm { get; set; }
        /// <summary>An army with orders to attack that stands at a colony of its own goes out to meet a hostile army that comes this near to the colony.</summary>
        public double SallyKm { get; set; } = 25;
        /// <summary>Who of a garrison with orders to defend is outside its colony. Data and saves from before there was this get the numbers of the class.</summary>
        public GroundOuterDefenceRulesBlueprint OuterDefence { get; set; } = new();
        /// <summary>An army that has stood this long with orders to defend is dug in as after a night.</summary>
        public double HoursToDigIn { get; set; }
        /// <summary>An army that has left a battle meets nobody for this long.</summary>
        public double HoursToBreakAway { get; set; }

        // ----- across the sea: how long an army takes to go aboard a flotilla, and as long again to go ashore -----
        /// <summary>Hours for even the smallest army: to beach the vessels, put down the ramps and sort everybody out.</summary>
        public double BoardingBaseHours { get; set; }
        /// <summary>Soldiers who go up or down the ramps of one vessel in an hour, on top of that. 0: they take no time.</summary>
        public double BoardingSoldiersPerVesselHour { get; set; }
        /// <summary>And tonnes of vehicles and guns, one after the other with the soldiers. 0: they take no time.</summary>
        public double BoardingTonnesPerVesselHour { get; set; }
        /// <summary>It never takes longer than this. 0, as in data from before there was this: no time at all.</summary>
        public double MostBoardingHours { get; set; }
        /// <summary>A battle that is over is kept this long for its log.</summary>
        public double DaysLogIsKept { get; set; }

        /// <summary>What the crew of a vehicle can do at once. A save from before there was this gets the numbers of the class.</summary>
        public GroundCrewRulesBlueprint Crew { get; set; } = new();
    }

    /// <summary>
    /// How a garrison shares itself out between prepared positions outside its colony and the inside (<see cref="Pulsar4X.GroundCombat.Garrisons.Share"/>). Vehicles with guns are always outside; these are
    /// for the soldiers.
    /// </summary>
    public class GroundOuterDefenceRulesBlueprint
    {
        /// <summary>A group whose soldiers with weapons reach this far on average is wanted outside: machine guns, missiles, mortars. Riflemen reach 800 m.</summary>
        public double LongRangeM { get; set; } = 900;
        /// <summary>No more than this share of the garrison's soldiers is outside, whatever their weapons. 0: only vehicles are.</summary>
        public double MostPeopleShare { get; set; } = 0.6;
        /// <summary>With fewer than this share outside, those with the next longest reach go there too.</summary>
        public double LeastPeopleShare { get; set; } = 0.25;
        /// <summary>The level that they are dug in: at least, and once the army has been there for <see cref="GroundBattleRulesBlueprint.HoursToDigIn"/>.</summary>
        public double[] DugIn { get; set; } = { 1, 2 };
    }

    /// <summary>What a vehicle or a gun with too small a crew cannot do, or does worse (<see cref="Pulsar4X.GroundCombat.GroundCrewWork"/>). Soldiers and aircraft do not go by it.</summary>
    public class GroundCrewRulesBlueprint
    {
        /// <summary>While it moves, one person who drives alone spots only in this arc ahead, half of it to each side, in degrees.</summary>
        public double LoneMovingArcDeg { get; set; } = 100;
        /// <summary>The same for a crew without a commander. With one they see all round.</summary>
        public double MovingArcDeg { get; set; } = 200;
        /// <summary>How far a crew with a commander spots, against the same without.</summary>
        public double CommanderSightShare { get; set; } = 1.15;
        /// <summary>What is left without a commander of all that the optics of a vehicle add to plain eyes, since nobody has the time to look through them. 1: all of it, as in data from before.</summary>
        public double OpticsShareWithoutCommander { get; set; } = 1;
        /// <summary>A gun that is loaded by hand fires at its full rate without a loader up to this calibre, in millimetres.</summary>
        public double LightGunMm { get; set; } = 40;
        /// <summary>And at <see cref="BigGunFireShare"/> of it at this one. Between the two, and past them, it falls evenly, but never under <see cref="LeastFireShare"/>.</summary>
        public double BigGunMm { get; set; } = 105;
        public double BigGunFireShare { get; set; } = 0.6;
        public double LeastFireShare { get; set; } = 0.3;
    }

    /// <summary>What it takes to raise an army at a colony, and the size of the groups a player can design.</summary>
    public class GroundRaisingRulesBlueprint
    {
        /// <summary>By the kind of component, the kilograms of each cargo good that one kilogram of it takes. A kind that is not here costs nothing.</summary>
        public Dictionary<GroundComponentKind, Dictionary<string, double>> GoodsPerKg { get; set; } = new();
        /// <summary>
        /// By the particle material (PartMat id) of a hull's plates, the kilograms of each cargo good that one kilogram of plate takes. The rest of the hull, its frame and gun mount, goes by
        /// <see cref="GoodsPerKg"/>, and so do plates of a material that is not here. Empty in saves from before 30 December 2026 (<see cref="Pulsar4X.GroundCombat.ArmyRaising.AfterLoad"/>).
        /// </summary>
        public Dictionary<string, Dictionary<string, double>> PlateGoodsPerKg { get; set; } = new();
        /// <summary>Days until even the lightest army is ready, and how many tonnes of arms and vehicles more can be made ready in a day.</summary>
        public double BaseDays { get; set; }
        public double KitTonnesPerDay { get; set; }
        /// <summary>One army takes no more than this share of a colony's people, and only those without work.</summary>
        public double MostShareOfPeople { get; set; }
        public int MostPeopleInGroup { get; set; }
        public int MostVehiclesInGroup { get; set; }
        /// <summary>How many items of equipment a soldier can carry, and of what weight together; 0 for any. A vehicle takes what it has room for.</summary>
        public int MostItemsOnPerson { get; set; }
        public double MostItemKgOnPerson { get; set; }
    }

    /// <summary>What joins two rooms, or a room and the outside.</summary>
    public enum PassageKind
    {
        /// <summary>Made to go through: a door, a hatch, an airlock when it leads outside.</summary>
        Door,
        /// <summary>A wall; only a breach leads through it. The hull or the outer wall when it leads outside.</summary>
        Bulkhead,
    }

    public enum PassageState
    {
        Open,
        /// <summary>Airtight, and anybody can open it.</summary>
        Closed,
        /// <summary>Airtight, and only the defenders go through; nobody goes through a bulkhead.</summary>
        Locked,
        /// <summary>A hole that cannot be shut.</summary>
        Breached,
    }

    /// <summary>
    /// The inside of a building that is fought for room by room: a dome, a bunker, a block of quarters
    /// (<see cref="Pulsar4X.GroundCombat.InteriorMaps"/>). A ship's rooms come from its components instead.
    /// </summary>
    public class GroundStructureBlueprint : Blueprint
    {
        /// <summary>The outside, in <see cref="PassageBlueprint.From"/> and <see cref="PassageBlueprint.To"/>.</summary>
        public const string Outside = "outside";

        public class RoomBlueprint
        {
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            /// <summary>Of its air.</summary>
            public double VolumeM3 { get; set; }
            /// <summary>Share of a person who holds still that what stands in the room hides, 0 to 1.</summary>
            public double Cover { get; set; }
            public double[] CentreM { get; set; } = { 0, 0, 0 };
            /// <summary>The attackers have won when they hold every such room.</summary>
            public bool Objective { get; set; }
        }

        public class PassageBlueprint
        {
            public string From { get; set; } = "";
            public string To { get; set; } = "";
            public PassageKind Kind { get; set; }
            /// <summary>Of a door. A bulkhead is whole at first.</summary>
            public PassageState State { get; set; }
            /// <summary>Of its opening. For a bulkhead, the most that a breach can open.</summary>
            public double AreaM2 { get; set; }
            /// <summary>What charges have to take off it to breach it (<see cref="GroundInteriorRulesBlueprint.DamagePerTntKg"/>).</summary>
            public double HitPoints { get; set; }
        }

        public string Name { get; set; } = "";
        public List<RoomBlueprint> Rooms { get; set; } = new();
        public List<PassageBlueprint> Passages { get; set; } = new();
    }

    /// <summary>
    /// The numbers of a fight inside a ship or building (<see cref="Pulsar4X.GroundCombat.InteriorClash"/>). Suppression, morale and the
    /// shares of fire that they leave are the clash's.
    /// </summary>
    public class GroundInteriorRulesBlueprint
    {
        // ----- time -----
        public double BeatSeconds { get; set; }
        /// <summary>A fight that is not decided by then is over, and the defenders have held.</summary>
        public int MostBeats { get; set; }

        // ----- shooting -----
        /// <summary>Aimed rounds in a minute, against those of a clash in the open (<see cref="GroundComponentBlueprint.RoundsPerBeat"/>).</summary>
        public double FireRateFactor { get; set; }
        /// <summary>For one aimed round at people without cover, across a room or through a doorway.</summary>
        public double HitChance { get; set; }
        /// <summary>Times that chance, for people who came into the room in this beat.</summary>
        public double EnteringExposure { get; set; }
        /// <summary>How many can shoot through each square metre of an opening.</summary>
        public double ShootersPerM2 { get; set; }
        /// <summary>What is left of the chance to hit in the thickest smoke.</summary>
        public double SmokeHitShare { get; set; }
        /// <summary>People go into a room that enemies hold when these are suppressed, or when they are this many times as many.</summary>
        public double StormAtStrength { get; set; }
        /// <summary>How many rooms longer a way attackers take before they blow in the wall of an objective, which may break what they came for.</summary>
        public int ObjectiveWallCost { get; set; }

        // ----- charges -----
        /// <summary>What a charge takes off the hit points of a door or wall, for each kilogram of TNT and each millimetre that its jet cuts.</summary>
        public double DamagePerTntKg { get; set; }
        public double DamagePerJetMm { get; set; }
        /// <summary>The hole that a charge makes in a bulkhead, and the least one: people can go through it.</summary>
        public double HoleM2PerTntKg { get; set; }
        public double LeastHoleM2 { get; set; }
        /// <summary>Suppression added to those in a room where a charge goes off, or whose wall it is set against from the other side.</summary>
        public double ChargeSuppression { get; set; }
        /// <summary>Share of the people hit by a charge who are out at once; the others are wounded.</summary>
        public double ChargeOutShare { get; set; }
        /// <summary>The chance that a charge starts a fire there, and how strong a one (0 to 100).</summary>
        public double ChargeFireChance { get; set; }
        public double VolatileChargeFireChance { get; set; } = 0.6;
        public double ChargeFire { get; set; }
        /// <summary>How much of a room is wrecked (<see cref="Pulsar4X.GroundCombat.InteriorRoom.Damage"/>) by each kilogram of TNT for each cubic metre of it, and by a minute of the strongest fire.</summary>
        public double WreckedPerTntKgPerM3 { get; set; }
        public double WreckedPerFireMinute { get; set; }
        /// <summary>Height of a room, which with its volume gives the floor that people are spread over.</summary>
        public double RoomHeightM { get; set; }

        // ----- shells that burst (data from before have none of these) -----
        /// <summary>How many times as much the blast of a shell does in a room as in the open, because the walls throw it back. Fragments get nothing from them.</summary>
        public double EnclosedBlast { get; set; } = 3;
        /// <summary>In rooms up to this large. In a larger one what the walls add falls in proportion, so that a hall is nearly the open.</summary>
        public double EnclosedUpToM3 { get; set; } = 300;

        // ----- air -----
        /// <summary>Air inside, before anybody makes a hole.</summary>
        public double OxygenKPa { get; set; }
        public double InertKPa { get; set; }
        /// <summary>Steps in which the air moves in a beat.</summary>
        public int AirSteps { get; set; }
        /// <summary>Cubic metres of the fuller side's air that go through each square metre of an opening in a second, into a vacuum.</summary>
        public double FlowM3PerSM2 { get; set; }
        /// <summary>And that change places when the pressures are equal.</summary>
        public double MixingM3PerSM2 { get; set; }
        /// <summary>An open door shuts itself at this difference of pressure.</summary>
        public double DoorShutsAtKPa { get; set; }
        /// <summary>Suppression from the wind when the pressure changes by 100 kPa in a beat; less, in proportion.</summary>
        public double WindSuppression { get; set; }

        // ----- fire, 0 to 100 -----
        /// <summary>It goes out below this pressure of oxygen.</summary>
        public double FireNeedsOxygenKPa { get; set; }
        /// <summary>The oxygen that a fire of 100 turns into poison in a second (kPa times m3).</summary>
        public double FireOxygenKPaM3PerS { get; set; }
        /// <summary>The smoke that it makes in a second (0 to 100, times m3).</summary>
        public double FireSmokeM3PerS { get; set; }
        /// <summary>It burns down by this much in a minute.</summary>
        public double FireFallPerMinute { get; set; }
        /// <summary>The chance in a beat that a fire of 100 wounds each person in the room.</summary>
        public double FireHurtChance { get; set; }

        // ----- bad air: the chance in a beat that a person without a sealed suit is out -----
        public double VacuumBelowKPa { get; set; }
        public double VacuumOutChance { get; set; }
        /// <summary>Less oxygen or more poison than this is bad air.</summary>
        public double LeastOxygenKPa { get; set; }
        public double MostPoisonKPa { get; set; }
        public double BadAirOutChance { get; set; }
        public double MostPressureKPa { get; set; }
        public double CrushOutChance { get; set; }
        /// <summary>In smoke of 100; less, in proportion.</summary>
        public double SmokeOutChance { get; set; }
        /// <summary>What of those chances is left for the wounded in a sealed suit, which has a hole.</summary>
        public double HoledSuitShare { get; set; }

        // ----- a ship's rooms -----
        /// <summary>Share of a component's volume that is air and room to move, the least that a room has, and its cover.</summary>
        public double ShipOpenShare { get; set; }
        public double ShipLeastRoomM3 { get; set; }
        public double ShipCover { get; set; }
        /// <summary>Doors join all the rooms. Hit points of a whole one, and its opening.</summary>
        public double ShipDoorHitPoints { get; set; }
        public double ShipDoorM2 { get; set; }
        public double ShipBulkheadHitPoints { get; set; }
        public double ShipHullHitPoints { get; set; }
        /// <summary>The most that a breach opens in a bulkhead or the hull.</summary>
        public double ShipBulkheadM2 { get; set; }
        /// <summary>Components this near each other that no door joins share a bulkhead.</summary>
        public double ShipBulkheadGapM { get; set; }
        /// <summary>Components this near the armour have the hull for a wall.</summary>
        public double ShipHullGapM { get; set; }
        /// <summary>The leak where an armour plate has a hole.</summary>
        public double ShipLeakM2 { get; set; }

        // ----- a colony's facilities (data from before they were rooms have none of these) -----
        /// <summary>Above this the smallest facilities that stand side by side are one room.</summary>
        public int ColonyMostRooms { get; set; } = 16;
        /// <summary>Share of a facility's volume that is air and room to move, and the least and the most that is fought in.</summary>
        public double ColonyOpenShare { get; set; } = 0.3;
        public double ColonyLeastRoomM3 { get; set; } = 50;
        public double ColonyMostRoomM3 { get; set; } = 20000;
        /// <summary>Doors join all the facilities, and lead outside. Hit points of a whole one, and its opening.</summary>
        public double ColonyDoorHitPoints { get; set; } = 140;
        public double ColonyDoorM2 { get; set; } = 4;
        /// <summary>The same of the walls that charges can go through, and the most that a breach opens.</summary>
        public double ColonyWallHitPoints { get; set; } = 250;
        public double ColonyWallM2 { get; set; } = 6;
    }

    /// <summary>
    /// Assaults on colonies (<see cref="Pulsar4X.GroundCombat.ColonyAssaults"/>): which building is fought over, who defends it, and how it
    /// is repaired afterwards.
    /// </summary>
    public class GroundAssaultRulesBlueprint
    {
        /// <summary>A building that a colony with one of these installations is fought over in.</summary>
        public class StructureChoiceBlueprint
        {
            /// <summary>A <see cref="GroundStructureBlueprint"/>.</summary>
            public string Structure { get; set; } = "";
            /// <summary>Component templates. The colony has to have one of them; none for any colony.</summary>
            public List<string> Installations { get; set; } = new();
            /// <summary>True for only where people can breathe outside, false for only where they cannot.</summary>
            public bool? Breathable { get; set; }
        }

        /// <summary>The first that fits a colony is taken. The last ones should fit any.</summary>
        public List<StructureChoiceBlueprint> Structures { get; set; } = new();

        /// <summary>The group that a colony's own people make up when it is attacked, one for so many people.</summary>
        public string MilitiaGroup { get; set; } = "";
        public double PeoplePerMilitiaGroup { get; set; }
        public int LeastMilitiaGroups { get; set; }
        public int MostMilitiaGroups { get; set; }

        /// <summary>Where the air outside or in a room is bad, everybody of that side has a sealed suit on, whatever their design.</summary>
        public bool GarrisonHasSuits { get; set; }
        public bool AttackersHaveSuits { get; set; }
        /// <summary>Charges that attackers without a breaching kit make up from what they have, for each group. Null for none.</summary>
        public GroundChargeBlueprint? FieldCharge { get; set; }

        /// <summary>Beats that are fought at a time while the game's clock runs.</summary>
        public int BeatsPerStep { get; set; }

        // ----- repairs, for each day after the fight -----
        /// <summary>Hit points of doors and walls. The outer ones come first.</summary>
        public double RepairHitPointsPerDay { get; set; }
        public double RepairLeakM2PerDay { get; set; }
        /// <summary>Off the damage of every room.</summary>
        public double RepairRoomPerDay { get; set; }
    }

    /// <summary>The time after a colony is taken (<see cref="Pulsar4X.GroundCombat.ColonyOccupations"/>). Control goes from 0 to 100.</summary>
    public class GroundOccupationRulesBlueprint
    {
        /// <summary>Soldiers that a full garrison has for each thousand people of the colony, and the least and the most of them.</summary>
        public double GarrisonPerThousand { get; set; }
        public int LeastGarrison { get; set; }
        public int MostGarrison { get; set; }

        /// <summary>At 100 the colony is settled and the occupation is over; at 0 it goes back to its former owner.</summary>
        public double StartControl { get; set; }
        /// <summary>Control won in a day with a full garrison, and lost in a day without any.</summary>
        public double GainPerDay { get; set; }
        public double LossPerDay { get; set; }

        /// <summary>What is left of industry, mining and research at no control.</summary>
        public double OutputWithoutControl { get; set; }
    }

    /// <summary>Boarding of ships (<see cref="Pulsar4X.GroundCombat.ShipBoarding"/>): how a party gets across, and who meets it.</summary>
    public class GroundBoardingRulesBlueprint
    {
        /// <summary>A target further away than this, or on an orbit that takes more delta-v to reach, is out of range.</summary>
        public double MostRangeKm { get; set; }
        public double MostDeltaVMs { get; set; }
        /// <summary>How long the boarding craft take to cross.</summary>
        public double TransitMinutes { get; set; }

        /// <summary>The group that a ship's crew make up when it is boarded: this share of them, in at most so many groups. The last may be a small one.</summary>
        public string MilitiaGroup { get; set; } = "";
        public double CrewMilitiaShare { get; set; }
        public int MostMilitiaGroups { get; set; }

        /// <summary>Everybody of these has a sealed suit on, whatever their design.</summary>
        public bool BoardersHaveSuits { get; set; }
        public bool TroopsHaveSuits { get; set; }
        public bool CrewHasSuits { get; set; }

        /// <summary>Beats that are fought at a time while the game's clock runs.</summary>
        public int BeatsPerStep { get; set; }
    }

    /// <summary>Armies between the ground and ships in orbit (<see cref="Pulsar4X.GroundCombat.Planetfall"/>): room aboard, and what it takes to get up and down.</summary>
    public class GroundPlanetfallRulesBlueprint
    {
        /// <summary>A ship in a higher orbit than this can neither take troops up nor send them down.</summary>
        public double MostAltitudeKm { get; set; }

        /// <summary>The troops and vehicles that a ship carries: so many kilograms for each tonne of it, empty, and at least so many whatever its size.</summary>
        public double BerthKgPerShipTonne { get; set; }
        public double LeastBerthKg { get; set; }
        /// <summary>What a soldier counts for with kit and berth. A vehicle or gun counts for what it weighs.</summary>
        public double BerthKgPerPerson { get; set; }

        public double EmbarkMinutes { get; set; }
        public double LanderMinutes { get; set; }
        public double PodMinutes { get; set; }
        /// <summary>Landers and boats keep this far from hostile armies and colonies.</summary>
        public double LanderClearKm { get; set; }

        /// <summary>How far from the chosen place they come down, one standard deviation along each axis of the ground.</summary>
        public double LanderScatterKm { get; set; }
        public double PodScatterKm { get; set; }

        /// <summary>Chance that a soldier or vehicle in a pod is lost, and that one is hurt or disabled, on the hard landing alone.</summary>
        public double PodLossChance { get; set; }
        public double PodHurtChance { get; set; }
        /// <summary>Chance of loss on the way through air as dense as Earth's at the ground; in proportion in thinner air, and no more in thicker.</summary>
        public double PodAirLossChance { get; set; }
        /// <summary>Chance of loss for every hostile group within <see cref="AntiAirKm"/> of the place, up to <see cref="MostAntiAirLossChance"/>. A hostile colony there counts as so many groups.</summary>
        public double AntiAirLossPerGroup { get; set; }
        public double AntiAirKm { get; set; }
        public double AntiAirGroupsOfColony { get; set; }
        public double MostAntiAirLossChance { get; set; }
        /// <summary>Morale that the drop costs everybody.</summary>
        public double PodMoraleCost { get; set; }
    }

    /// <summary>
    /// How a battlefield is laid out over the ground at its site. A saved game has its own copy of these numbers; one from before there were
    /// hills, water and roads gets the values that stand here for them.
    /// </summary>
    public class BattleTerrainRulesBlueprint
    {
        public double LengthM { get; set; }
        public double WidthM { get; set; }
        public double CellM { get; set; }
        /// <summary>How high the hill of the objective is: least and most, from the seed of the place.</summary>
        public double[] RidgeHeightM { get; set; } = { 0, 0 };
        /// <summary>From the crest to the steepest part of the slope.</summary>
        public double[] RidgeHalfWidthM { get; set; } = { 0, 0 };
        /// <summary>From the middle of the ridge to where it ends.</summary>
        public double[] RidgeHalfLengthM { get; set; } = { 0, 0 };
        /// <summary>Height of the small folds of the ground.</summary>
        public double FoldM { get; set; }
        public int CoverPatches { get; set; }
        public double[] CoverRadiusM { get; set; } = { 0, 0 };
        /// <summary>Share of a target that rocks, scrub or ruins in a cell hide, at the middle of a patch.</summary>
        public double[] CoverShare { get; set; } = { 0, 0 };
        /// <summary>Cover of at least this share also blocks the view over it, up to this height.</summary>
        public double BlockingCoverShare { get; set; }
        public double CoverHeightM { get; set; }
        /// <summary>Woods and rocks get thinner within this of the objective.</summary>
        public double OpenGroundM { get; set; }
        /// <summary>From the valleys to the hilltops: on an old, large world and on a small or restless one.</summary>
        public double[] HillM { get; set; } = { 35, 95 };
        /// <summary>From the middle of a river to its bank.</summary>
        public double[] RiverHalfWidthM { get; set; } = { 45, 75 };
        /// <summary>How deep the water is in a ford, least and most. Then of a river: by its banks, and the most that the middle of one can have.</summary>
        public double[] FordDepthM { get; set; } = { 0.4, 0.9 };
        public double[] RiverDepthM { get; set; } = { 2, 5 };
        /// <summary>Of a lake or the sea: by the shore and at the most, and how far the bed falls for each metre from the shore.</summary>
        public double[] LakeDepthM { get; set; } = { 3, 18 };
        public double LakeBedSlope { get; set; } = 0.06;
        /// <summary>Where an army lands from the sea: how far the shore is from the objective, and how wide the beach is.</summary>
        public double CoastFromObjectiveM { get; set; } = 700;
        public double BeachWidthM { get; set; } = 200;
        /// <summary>The most cover there is on the beach.</summary>
        public double BeachCover { get; set; }
        /// <summary>The least and the most cover that dunes and scrub give in a strip of this depth behind it, where the defenders are.</summary>
        public double[] ShoreCover { get; set; } = { 0.25, 0.45 };
        public double ShoreCoverDepthM { get; set; } = 250;
        /// <summary>The share of green sites with a river or a lake, on a world nearly without water and on one that is all sea. Dry sites have a third of it.</summary>
        public double[] WaterChance { get; set; } = { 0.4, 0.85 };
        /// <summary>The share of volcanic sites with a stream or a lake of lava.</summary>
        public double LavaChance { get; set; } = 0.75;
        /// <summary>The share of battlefields where a second road meets the first at the objective. On half of these it goes on beyond it.</summary>
        public double CrossroadsChance { get; set; } = 0.7;
    }

    /// <summary>Ground combat's tunable numbers. The game has no built-in values for them.</summary>
    public class GroundCombatRulesBlueprint : Blueprint
    {
        /// <summary>A band of impact speeds, as shares of the round's muzzle speed.</summary>
        public class SpeedBandBlueprint
        {
            /// <summary>The band holds impacts at this share or more (and below the band before it).</summary>
            public double FromShare { get; set; }
            /// <summary>The share its shots are fired at.</summary>
            public double SampledShare { get; set; }
        }

        public int ShotsPerCell { get; set; }
        /// <summary>A cell stops after this many shots when none of them did anything.</summary>
        public int EarlyStopShots { get; set; }
        /// <summary>
        /// A table's shots come from up to this many degrees either side of straight ahead, abeam or behind, evenly spread, so slopes and
        /// slanting hits count. Hits from above come from all round, up to this far from the vertical.
        /// </summary>
        public double ShotBearingSpreadDeg { get; set; }
        /// <summary>And from up to this many degrees above and below level.</summary>
        public double ShotElevationSpreadDeg { get; set; }
        /// <summary>Fastest first; the last starts at 0.</summary>
        public List<SpeedBandBlueprint> SpeedBands { get; set; } = new();

        /// <summary>Share of a part's health lost, 0..1, at which what it does is lost, by role.</summary>
        public Dictionary<GroundPartRole, double> LostAtDamage { get; set; } = new();
        /// <summary>Share of its health lost at which a part of a person, or one of a crew, counts as wounded.</summary>
        public double HurtAtDamage { get; set; }
        /// <summary>A vehicle whose ammunition went off is a catastrophic loss when at least this share of its other parts are destroyed.</summary>
        public double CatastrophicAtShare { get; set; }

        /// <summary>How much of the height still shows from the front behind a crest or berm.</summary>
        public double HullDownShareOfVehicle { get; set; }
        public double HullDownShareOfPerson { get; set; }

        /// <summary>Energy that wrecks a kilogram of part when the Simple engine makes the table, J/kg.</summary>
        public double SimpleWreckEnergyOfPersonJPerKg { get; set; }
        public double SimpleWreckEnergyOfVehicleJPerKg { get; set; }
        /// <summary>What a hit from above counts for against the same hit from the side, for the Simple engine, whose flat cut has no roof.</summary>
        public double SimpleRoofMultiplier { get; set; }

        /// <summary>The clash's numbers. Not part of a duel table's key.</summary>
        public GroundClashRulesBlueprint? Clash { get; set; }

        /// <summary>The numbers of the days between clashes. Not part of a duel table's key.</summary>
        public GroundBattleRulesBlueprint? Battle { get; set; }

        /// <summary>What an army costs; without it armies are free, and ready at once. Not part of a duel table's key.</summary>
        public GroundRaisingRulesBlueprint? Raising { get; set; }

        /// <summary>The numbers of fights inside ships and buildings; without them there are none. Not part of a duel table's key.</summary>
        public GroundInteriorRulesBlueprint? Interior { get; set; }

        /// <summary>Assaults on colonies; without it nobody goes into one. Not part of a duel table's key.</summary>
        public GroundAssaultRulesBlueprint? Assault { get; set; }

        /// <summary>What happens to a colony that was taken; without it, it is its new owner's at once. Not part of a duel table's key.</summary>
        public GroundOccupationRulesBlueprint? Occupation { get; set; }

        /// <summary>Boarding of ships; without it nobody boards one. Not part of a duel table's key.</summary>
        public GroundBoardingRulesBlueprint? Boarding { get; set; }

        /// <summary>Armies aboard ships and down again; without it they stay where they are. Not part of a duel table's key.</summary>
        public GroundPlanetfallRulesBlueprint? Planetfall { get; set; }

        /// <summary>Air groups; without it nothing flies. Not part of a duel table's key.</summary>
        public GroundAirRulesBlueprint? Air { get; set; }

        /// <summary>Custom hulls. A save from before there were any gets these numbers. Not part of a duel table's key: what they do is in the design.</summary>
        public GroundCustomHullRulesBlueprint CustomHull { get; set; } = new();
    }
}

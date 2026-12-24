using System.Collections.Generic;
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
    }

    /// <summary>What a selectable ground component is: which bay takes it and what its loss means.</summary>
    public enum GroundComponentKind
    {
        /// <summary>A vehicle's body: its shape, armour and bays (<see cref="GroundHullBlueprint"/>). One per vehicle.</summary>
        Hull,
        /// <summary>Layers over a person's skin (<see cref="GroundLayerBlueprint"/>).</summary>
        WornArmour,
        Engine,
        /// <summary>Tracks, wheels, axles.</summary>
        RunningGear,
        Gun,
        Ammunition,
        Crew,
        Cargo,
        /// <summary>What a unit sees further with. The name that optics had before <see cref="Equipment"/>; data and saves that use it still work.</summary>
        Sensor,
        /// <summary>
        /// An item that any unit can take along for what it adds: optics (<see cref="GroundComponentBlueprint.SpotsShare"/>), gear to direct
        /// fire (<see cref="GroundComponentBlueprint.Observer"/>), supplies for others (<see cref="GroundComponentBlueprint.SupplyPoints"/>).
        /// </summary>
        Equipment,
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
    /// An area of the body that armour can be worn on alone: the head, the torso, the limbs. Areas should not share any place, and their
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
            /// <summary>Which of its sides: at the height of the chest, the arms are the Broadside and the torso the rest.</summary>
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
        /// <summary>A particle material (PartMat) id.</summary>
        public string Material { get; set; } = "";
        /// <summary>Multiplies the suppression of the gun that fires it (<see cref="GroundComponentBlueprint.SuppressionPerRound"/>).</summary>
        public double SuppressionShare { get; set; } = 1;
        /// <summary>For a shell that bursts where it lands: what it does to those near by. Null: solid shot, which only does what it hits.</summary>
        public GroundBurstBlueprint? Burst { get; set; }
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
        /// When a gun lobs it (<see cref="GroundComponentBlueprint.Indirect"/>): what its burst is worth, in kilograms of TNT, by the same
        /// rules as a strike from orbit (<see cref="BattleStrikeRulesBlueprint"/>). 0: it cannot be fired that way.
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
        /// <summary>Gun only: suppression (0 to 100) that one round adds to the group it is fired at from close by, hit or miss.</summary>
        public double SuppressionPerRound { get; set; }
        /// <summary>
        /// Gun only: the ammunition components that the unit designer puts with it, the first needed most, as many of them as find room. None
        /// named: the lightest one that holds a round of its.
        /// </summary>
        public List<string> StandardLoad { get; set; } = new();
        /// <summary>Ammunition only: how many of its <see cref="Round"/>. One that has none is a crate of supplies, with a supply point for each kilogram of its mass.</summary>
        public int Rounds { get; set; }
        /// <summary>Engine only: the fuel that goes with it, and what it burns across country.</summary>
        public double FuelKg { get; set; }
        public double FuelKgPerKm { get; set; }
        /// <summary>From how far its unit is spotted, on top of its size: less than 1 for a low, quiet chassis. That of every component counts.</summary>
        public double SpottedShare { get; set; } = 1;
        /// <summary>How far its unit spots, against plain eyes. The best component counts, and nothing is worse than eyes.</summary>
        public double SpotsShare { get; set; }
        /// <summary>Its unit is a forward observer: what it sees, guns in the rear and ships in orbit hit far better.</summary>
        public bool Observer { get; set; }
        /// <summary>Equipment only: what it holds for others. A point is a kilogram of ammunition, fuel or spare parts.</summary>
        public double SupplyPoints { get; set; }
    }

    /// <summary>
    /// A soldier, vehicle or emplacement: a list of selected components, one entry each time one is taken. Pulsar places them
    /// (<see cref="Pulsar4X.GroundCombat.GroundPlacer"/>).
    /// </summary>
    public class GroundDesignBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        /// <summary>A soldier's species, whose body plan is used. Empty: a vehicle, whose components include a Hull.</summary>
        public string Species { get; set; } = "";
        /// <summary>Ground component ids. A soldier's worn armour goes on in this order, the first outermost.</summary>
        public List<string> Components { get; set; } = new();
        /// <summary>The faction that designed it in the game (<see cref="Pulsar4X.GroundCombat.GroundDesigner"/>); null for one of the mod data, which all can raise.</summary>
        public int? OwnerFactionId { get; set; }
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
    }

    /// <summary>The numbers of a clash (<see cref="Pulsar4X.GroundCombat.ClashRunner"/>). Changing one does not make new duel tables.</summary>
    public class GroundClashRulesBlueprint
    {
        // ----- time and ending -----
        public int Beats { get; set; }
        public double BeatMinutes { get; set; }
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
        /// <summary>By kind of ground, on 1; 0 cannot be crossed.</summary>
        public Dictionary<Pulsar4X.Api.Surfaces.SurfaceKind, double> GroundSpeed { get; set; } = new();
        /// <summary>A climb of 1 in 1 divides the speed by 1 plus this; less steep, less.</summary>
        public double ClimbSlowdown { get; set; }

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
        /// <summary>How much of a standing person can be hit while they cross open ground, in rushes.</summary>
        public double MovingPersonExposure { get; set; }
        /// <summary>And while they stay in one place, lying or kneeling.</summary>
        public double StillPersonExposure { get; set; }
        /// <summary>Further share when their group is pinned, heads down.</summary>
        public double PinnedPersonExposure { get; set; }
        /// <summary>
        /// How far wrong shooters are (one sigma) about where in the smoke and grass each person of a group is. It adds to the gun's own
        /// spread, so that even the best gun seldom picks off single people.
        /// </summary>
        public double PersonPlaceErrorM { get; set; }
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
        /// <summary>A truck goes to a group with less than this share of its rounds left.</summary>
        public double ResupplyBelow { get; set; }
        public double ResupplyWithinM { get; set; }

        /// <summary>What comes down on the battlefield from orbit.</summary>
        public BattleStrikeRulesBlueprint Strike { get; set; } = new();

        /// <summary>Guns that fire over hills, and those who direct them.</summary>
        public GroundIndirectFireRulesBlueprint IndirectFire { get; set; } = new();

        // ----- the battlefield -----
        public BattleTerrainRulesBlueprint Terrain { get; set; } = new();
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
        public double GroupSpacingM { get; set; }
        /// <summary>An army with orders to attack does so on days when its strength is at least this share of the enemy's.</summary>
        public double AttackAtStrength { get; set; }
        /// <summary>
        /// An army leaves the battle when, after the night, the average morale of the groups with guns it came with is less than this. Those
        /// still broken count as 0.
        /// </summary>
        public double GivesUpBelowMorale { get; set; }

        // ----- the night -----
        /// <summary>Groups in contact that are not dug in pull back by this much.</summary>
        public double PullBackM { get; set; }
        /// <summary>What is left of a group's suppression in the morning.</summary>
        public double SuppressionKept { get; set; }
        /// <summary>Morale gained in a night by a group whose army has its supply route.</summary>
        public double MoralePerNight { get; set; }
        /// <summary>And by one whose army is cut off.</summary>
        public double MoralePerNightCutOff { get; set; }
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

        // ----- supply -----
        /// <summary>
        /// How far a supply truck drives in a day. What an army's trucks bring up in a night is their load times the round trips this makes to
        /// the head of its route, when that is open.
        /// </summary>
        public double TruckKmPerDay { get; set; }
        /// <summary>Share of its fuel that a vehicle burns in a day at the front, on top of what it drives in a clash.</summary>
        public double FuelShareADay { get; set; }

        // ----- what stays on the map -----
        /// <summary>Cover that a wreck and a crater add to their cell, and the most they can bring it to.</summary>
        public double WreckCover { get; set; }
        public double CraterCover { get; set; }
        public double MostMadeCover { get; set; }

        // ----- the march -----
        public double MarchKmPerDay { get; set; }
        /// <summary>The grid on which a way round seas and lava is looked for.</summary>
        public double RouteGridDeg { get; set; }
        /// <summary>Hostile armies this near each other fight.</summary>
        public double ContactKm { get; set; }
        /// <summary>A hostile army this near the road from an army's home to its battle cuts its supplies.</summary>
        public double SupplyCutKm { get; set; }
        /// <summary>An army that has stood this long with orders to defend is dug in as after a night.</summary>
        public double HoursToDigIn { get; set; }
        /// <summary>An army that has left a battle meets nobody for this long.</summary>
        public double HoursToBreakAway { get; set; }
        /// <summary>A battle that is over is kept this long for its log.</summary>
        public double DaysLogIsKept { get; set; }
    }

    /// <summary>What it takes to raise an army at a colony, and the size of the groups a player can design.</summary>
    public class GroundRaisingRulesBlueprint
    {
        /// <summary>By the kind of component, the kilograms of each cargo good that one kilogram of it takes. A kind that is not here costs nothing.</summary>
        public Dictionary<GroundComponentKind, Dictionary<string, double>> GoodsPerKg { get; set; } = new();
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

    /// <summary>How a battlefield is laid out over the ground at its site.</summary>
    public class BattleTerrainRulesBlueprint
    {
        public double LengthM { get; set; }
        public double WidthM { get; set; }
        public double CellM { get; set; }
        /// <summary>Least and most, from the battle's seed.</summary>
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
        /// <summary>No cover on this much ground in front of the ridge and behind it, along the map.</summary>
        public double OpenGroundM { get; set; }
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
        /// slanting hits count.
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
        /// <summary>What a hit from above counts for against the same hit from the side, for the flat Simple engine. Kept for roof hits; nothing fires at roofs yet.</summary>
        public double SimpleRoofMultiplier { get; set; }

        /// <summary>The clash's numbers. Not part of a duel table's key.</summary>
        public GroundClashRulesBlueprint? Clash { get; set; }

        /// <summary>The numbers of the days between clashes. Not part of a duel table's key.</summary>
        public GroundBattleRulesBlueprint? Battle { get; set; }

        /// <summary>What an army costs; without it armies are free, and ready at once. Not part of a duel table's key.</summary>
        public GroundRaisingRulesBlueprint? Raising { get; set; }
    }
}

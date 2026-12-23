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

    /// <summary>What a person of a species is made of, standing 1:1. A species that no body plan names cannot raise infantry.</summary>
    public class BodyPlanBlueprint : Blueprint
    {
        /// <summary>The species ids it is for.</summary>
        public List<string> Species { get; set; } = new();
        public List<GroundStationBlueprint> Stations { get; set; } = new();
        public string SkinMaterial { get; set; } = "";
        public double SkinMm { get; set; }
        public List<BodyPartBlueprint> Parts { get; set; } = new();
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
        public double MuzzleSpeedMs { get; set; }
        public double DragCoefficient { get; set; }
        /// <summary>A particle material (PartMat) id.</summary>
        public string Material { get; set; } = "";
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

    /// <summary>The body of a vehicle or emplacement.</summary>
    public class GroundHullBlueprint
    {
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
        /// <summary>Gun only: the round it fires.</summary>
        public string Round { get; set; } = "";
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
    }
}

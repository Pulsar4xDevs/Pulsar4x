using System;
using System.Collections.Generic;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Parametric shape of a component in the ship's top-down slice, read from the optional "Shape" block of a
    /// component template. X runs fore-aft (0 = aft end of the envelope, 1 = fore end), Y runs port-starboard.
    /// All positions and sizes are fractions of the envelope, so one spec fits any size of design.
    /// A template without a Shape block gets <see cref="ComponentShapes.Default"/>.
    /// </summary>
    public class ComponentShapeSpec
    {
        public ShapeEnvelope Envelope { get; set; } = new();
        public ShapePlacement Placement { get; set; } = new();

        /// <summary>Zones in paint order: where zones overlap, a later zone covers an earlier one.</summary>
        public List<ShapeZone> Zones { get; set; } = new();
        public List<ShapeHardpoint> Hardpoints { get; set; } = new();

        /// <summary>
        /// The 3D form of every zone that does not name its own (<see cref="ShapeZone.Form"/>). Null: Cuboid, except for a
        /// thruster (Cylinder); a Bell zone is always a Bell unless it names another form. See <see cref="ComponentShapes.FormOf"/>.
        /// </summary>
        public ZoneForm? Form { get; set; }

        /// <summary>
        /// Set for a ground installation: the plan is then top-down (X east, Y north) and sized from the ground the facility
        /// covers instead of a cube of its volume. Null for ship parts.
        /// </summary>
        public ShapeSite? Site { get; set; }
    }

    /// <summary>
    /// How a ground installation sits on a colony: what kind of facility it is and how much ground it covers.
    /// Its plan area is the design property <see cref="AreaProperty"/> when it has one, else Volume / <see cref="HeightM"/>;
    /// its length over width is the envelope's Aspect. See <c>FacilityFootprints</c>.
    /// </summary>
    public class ShapeSite
    {
        /// <summary>Kind of facility for the colony view: "mine", "industry", "power", "habitat"... Any word is allowed.</summary>
        public string Kind { get; set; } = "";

        /// <summary>
        /// How well the structure stands up to an impact's air blast, heat, ejecta and shaking: "Light" (prefab, domes, light
        /// frame), "Medium" (wall-bearing, halls), "Heavy" (reinforced concrete, steel frame) or "Hardened" (bunkers). Empty: Medium.
        /// Read by the colony impact (Colonies/Impact/ColonyImpact.cs, DamageSim3D's structure classes).
        /// </summary>
        public string Hardness { get; set; } = "";

        /// <summary>
        /// Share of a fire control torch's light (1064 nm) the structure's roofs and walls send back, 0-1: what its echo is made of
        /// (<see cref="Pulsar4X.Weapons.ColonyEcho"/>). 0: not given (<see cref="Pulsar4X.Sensors.SensorProfileDB.DefaultReflectivity"/>).
        /// </summary>
        public double Albedo { get; set; }

        /// <summary>Height of the structure, metres.</summary>
        public double HeightM { get; set; } = 10;

        /// <summary>Optional design property that is the plan area in m² (a mine's or a solar farm's Area). Null: Volume / HeightM.</summary>
        public string? AreaProperty { get; set; }
    }

    public class ShapeEnvelope
    {
        /// <summary>Length (X, fore-aft) over width (Y, port-starboard) of the bounding rectangle.</summary>
        public double Aspect { get; set; } = 1.0;

        /// <summary>
        /// Height (Z, out of the plan) over width of the part's <see cref="ZoneForm.Cuboid"/> zones: the part's own proportions in 3D,
        /// with <see cref="Aspect"/>. Null: 1 (as tall as wide). Round forms (Cylinder, Sphere, Bell) are always as tall as they are
        /// wide. The part is sized from its design volume with these proportions (<see cref="Pulsar4X.Damage.ZoneSolids.OwnSize"/>),
        /// and the ship's layout fits round it: it is never squashed or stretched to fit the ship.
        /// </summary>
        public double? Height { get; set; }

        /// <summary>
        /// Optional design property that sets <see cref="Aspect"/> (a fuel tank's length over diameter slider, ship designer 1222b),
        /// held to <see cref="AspectMin"/>..<see cref="AspectMax"/>. The part is still sized from its design volume, so a longer tank
        /// is slimmer and a squat one wider, holding the same. Null: <see cref="Aspect"/> as written.
        /// </summary>
        public string? AspectProperty { get; set; }

        /// <summary>The least and most <see cref="AspectProperty"/> may set.</summary>
        public double AspectMin { get; set; } = 0.5;

        public double AspectMax { get; set; } = 6;
    }

    public enum ShapeExposure
    {
        /// <summary>Inside the hull, behind the armour.</summary>
        Internal,
        /// <summary>Through the hull: part of it sits outside the armour line (engines, turrets).</summary>
        External,
        /// <summary>Mounted on the outside of the hull (arrays, antennas).</summary>
        Surface,
    }

    [Flags]
    public enum ShapeFaces
    {
        None = 0,
        Fore = 1 << 0,
        Aft = 1 << 1,
        Port = 1 << 2,
        Starboard = 1 << 3,
        /// <summary>
        /// Item 47 R3: the part may also sit on top of the hull, on its spine, lying as it is (a Command Room), when the player mounts
        /// it there (<see cref="Pulsar4X.Ships.Layout.LayoutSlotInput.DorsalMount"/>). Never under it.
        /// </summary>
        Dorsal = 1 << 4,
    }

    public class ShapePlacement
    {
        public ShapeExposure Exposure { get; set; } = ShapeExposure.Internal;

        /// <summary>Hull faces the component must touch or point out of, e.g. "Aft" for an engine.</summary>
        public ShapeFaces Faces { get; set; } = ShapeFaces.None;

        /// <summary>Arc, degrees, that must be clear of other parts of the ship (weapon and sensor fields of view).</summary>
        public double ClearArcDeg { get; set; } = 0;

        /// <summary>
        /// An internal component laid across the ship: it sits on the centreline as wide as the internal spine, so it reaches the
        /// hull on both sides (a shuttlebay with a door each side). Its length follows from its volume.
        /// </summary>
        public bool SpansBeam { get; set; }

        /// <summary>
        /// Job bay-doors-1218: an internal component that opens a door through the armour on each long side where it meets it (a
        /// cargo hold), its own wall the door: a hatch in the middle of its length (<see cref="Pulsar4X.Ships.Layout.BayDoorSpans.CargoDoors"/>,
        /// shuttlebay rework 1219). A component with door zones of its own (ids starting
        /// "bay-doors", a shuttlebay's) has those instead.
        /// </summary>
        public bool SideDoors { get; set; }
    }

    /// <summary>Envelope side a zone is anchored to. Center zones sit on the centreline.</summary>
    public enum ShapeSide
    {
        Center,
        Fore,
        Aft,
        Port,
        Starboard,
    }

    public enum ZoneOp
    {
        /// <summary>Filled rectangle X..X+W long and H wide.</summary>
        Rect,
        /// <summary>Hollow rectangle: only a rim <see cref="ShapeZone.Thickness"/> thick, e.g. a tank wall around its contents.</summary>
        Shell,
        /// <summary>Filled ellipse inscribed in the X/W/H rectangle.</summary>
        Disc,
        /// <summary>
        /// Rocket nozzle bell in the X/W/H rectangle (see <see cref="BellProfile"/>): exhaust lip at the aft edge, throat near the
        /// fore edge. Drawn as a bell; the damage engine takes it as the same circle as a <see cref="Disc"/>.
        /// </summary>
        Bell,
    }

    /// <summary>
    /// How a ship component's zone stands up in 3D (the damage scene's solids, <c>ZoneSolids</c>): the part's own shape type. A box is
    /// a Cuboid (with the envelope's Aspect and Height), a cylinder a Cylinder, a capsule a Cylinder with Domed ends, a ball a Round
    /// Sphere; a warp drive's torus is its ring. The part is sized from its design volume in these proportions.
    /// </summary>
    public enum ZoneForm
    {
        /// <summary>The zone's plan shape stood straight up (a box for a rect or shell, an elliptic prism for a disc or bell). "Column" before item 47 R2.</summary>
        Cuboid,
        /// <summary>A cylinder along the component's own length (fore-aft for a part laid out unturned): elliptic section, flat ends.</summary>
        Cylinder,
        /// <summary>An ellipsoid in the zone's box (a spherical tank).</summary>
        Sphere,
        /// <summary>A rocket nozzle turned about the component's length (<see cref="BellProfile"/>): exhaust lip aft, throat near the fore end.</summary>
        Bell,
    }

    /// <summary>How the zone joins its neighbours, for the damage engine's breakage rules.</summary>
    public enum ZoneBond
    {
        Welded,
        Bolted,
        Loose,
    }

    /// <summary>Which zone dimensions follow the envelope when a bigger or smaller design is laid out.</summary>
    public enum ZoneStretch
    {
        Both,
        Length,
        Width,
        None,
    }

    public class ShapeZone
    {
        public string Id { get; set; } = "";
        public ShapeSide Side { get; set; } = ShapeSide.Center;
        public ZoneOp Op { get; set; } = ZoneOp.Rect;

        /// <summary>Aft edge of the zone, fraction of envelope length (0 = aft end).</summary>
        public double X { get; set; } = 0;
        /// <summary>Length of the zone along X, fraction of envelope length.</summary>
        public double W { get; set; } = 1;
        /// <summary>Width of the zone along Y, fraction of envelope width. Centred on the centreline unless Side is Port or Starboard.</summary>
        public double H { get; set; } = 1;
        /// <summary>Rim thickness of a Shell, fraction of the smaller envelope dimension.</summary>
        public double Thickness { get; set; } = 0;

        /// <summary>
        /// Resource id to share: the part of the component's ResourceCost amount of that resource that sits in this
        /// zone. Shares of one resource are divided by their sum over all zones, so they need not add up to 1.
        /// A resource no zone names goes to the first zone without Contents (see <see cref="ZoneMassNormalizer"/>).
        /// </summary>
        public Dictionary<string, double> Resources { get; set; } = new();

        public ZoneBond Bond { get; set; } = ZoneBond.Welded;
        public ZoneStretch Stretch { get; set; } = ZoneStretch.Both;

        /// <summary>What the zone holds besides its structure: "fuel", "cargo", "crew"... Null for solid structure.</summary>
        public string? Contents { get; set; }

        /// <summary>The zone's 3D form. Null: the shape's <see cref="ComponentShapeSpec.Form"/> (see <see cref="ComponentShapes.FormOf"/>).</summary>
        public ZoneForm? Form { get; set; }

        /// <summary>
        /// The zone stays round: when the shape is resolved (<see cref="ShapeDrives.Resolve"/>) its box is made square about its
        /// armour line (its centre without one), as long as its shorter side, so a disc is a circle in the plan and a Sphere a true ball in 3D (the EMaser's turret).
        /// </summary>
        public bool Round { get; set; }

        /// <summary>
        /// A <see cref="ZoneForm.Cylinder"/> zone with rounded ends (a tank): the 3D views draw each end as a 2:1 elliptical head.
        /// A view hint only (<see cref="Pulsar4X.Damage.Abstractions.ZoneSolid3D.Domed"/>); its volume and the damage engines'
        /// shape stay the plain cylinder's.
        /// </summary>
        public bool Domed { get; set; }

        /// <summary>
        /// A <see cref="ZoneForm.Cylinder"/> zone that is a dish (a sensor's aperture): the 3D views draw a parabolic bowl open toward
        /// the component's fore end. A view hint only (<see cref="Pulsar4X.Damage.Abstractions.ZoneSolid3D.Dish"/>); its volume and
        /// the damage engines' shape stay the plain cylinder's.
        /// </summary>
        public bool Dish { get; set; }

        /// <summary>For an External component, the X fraction where the hull armour line crosses this zone. Null if it does not.</summary>
        public double? ArmorLineX { get; set; }

        /// <summary>
        /// Optional: the zone's length W follows a design property (a magazine's rounds, a barrel's muzzle velocity). The other zones
        /// give up or take the room, see <see cref="ShapeDrives"/>. Null: W is as written.
        /// </summary>
        public ShapeDrive? DriveW { get; set; }

        /// <summary>Optional: the zone's width H follows a design property (a barrel's calibre, a lens diameter). Null: H is as written.</summary>
        public ShapeDrive? DriveH { get; set; }

        /// <summary>Optional: a Shell's rim Thickness follows a design property. Null: Thickness is as written.</summary>
        public ShapeDrive? DriveThickness { get; set; }

        /// <summary>
        /// Ground installations only: how the zone stands up in the facility's side elevation (see <c>FacilityElevation</c>).
        /// Null: derived from the zone's plan (a rect is a block, a shell a hall, a disc a dome, a whole-site shell a low wall).
        /// </summary>
        public ZoneRise? Rise { get; set; }
    }

    /// <summary>The outline a ground installation's zone has in side elevation, over the zone's plan length (east-west).</summary>
    public enum RiseForm
    {
        /// <summary>A solid block from Base to Top.</summary>
        Block,
        /// <summary>A building: walls and a roof round a hollow.</summary>
        Hall,
        /// <summary>A hall whose roof is a row of sawtooth north lights.</summary>
        Sawtooth,
        /// <summary>A hollow dome, stepped.</summary>
        Dome,
        /// <summary>A hollow cooling tower, narrower at the waist and open at the top, stepped.</summary>
        Tower,
        /// <summary>A lattice frame: two legs, a brace and a head (headframe, derrick, gantry, crane).</summary>
        Mast,
        /// <summary>A stepped solid mound (spoil heap, ore pile).</summary>
        Heap,
        /// <summary>A hole dug Base deep into the ground, benched, with the zone's mass as a layer on its floor.</summary>
        Pit,
        /// <summary>A perimeter wall or fence: a post at each end of the zone.</summary>
        Wall,
        /// <summary>A straight vertical hole dug Base deep, lined with walls, with a sump plug at the bottom (a mine shaft).</summary>
        Shaft,
    }

    /// <summary>
    /// A zone's side elevation. Base and Top are fractions of the Site's HeightM above the ground; below zero is underground
    /// (the ground is dug out under it). A Pit's or a Shaft's depth is -Base.
    /// </summary>
    public class ZoneRise
    {
        public RiseForm Form { get; set; } = RiseForm.Block;
        public double Base { get; set; } = 0;
        public double Top { get; set; } = 1;
        /// <summary>Wall thickness, metres, for the hollow forms. Null: a share of the zone's size (or a Shell zone's rim).</summary>
        public double? WallM { get; set; }
        /// <summary>
        /// East-west width, metres, centred in the zone's plan span (never wider than the span): a shaft or a headframe that
        /// stays its own size whatever the facility's area. Null: the whole span.
        /// </summary>
        public double? WidthM { get; set; }
    }

    /// <summary>
    /// Ties one zone dimension to one numeric property of the component design (a slider or a computed stat), so the sub-block
    /// grows and shrinks with the tweakable that sizes it in the real part. The dimension written in the zone is the size at
    /// <see cref="Ref"/> (the property's usual value); it is multiplied by (value / Ref)^Exponent held between <see cref="Min"/> and
    /// <see cref="Max"/>, then kept between <see cref="Floor"/> and <see cref="Ceiling"/> when those are set, so a barrel never
    /// gets wider than the breech behind it. A property the design does not have leaves the zone as written.
    /// </summary>
    public class ShapeDrive
    {
        /// <summary>Name of the template property, exactly as in the template's Properties list.</summary>
        public string Property { get; set; } = "";
        /// <summary>The property value at which the zone has the size written in the zone.</summary>
        public double Ref { get; set; } = 1;
        /// <summary>Power of value / Ref. Below 1 for a part whose envelope already grows with the property; negative for a trade-off.</summary>
        public double Exponent { get; set; } = 1;
        /// <summary>Smallest multiplier.</summary>
        public double Min { get; set; } = 0.25;
        /// <summary>Largest multiplier.</summary>
        public double Max { get; set; } = 4;
        /// <summary>Smallest resulting dimension (fraction of the envelope), or null.</summary>
        public double? Floor { get; set; }
        /// <summary>Largest resulting dimension (fraction of the envelope), or null.</summary>
        public double? Ceiling { get; set; }
    }

    public class ShapeHardpoint
    {
        public string Id { get; set; } = "";
        /// <summary>"mount", "thrust", "power", "fuel", "beam", "data"...</summary>
        public string Kind { get; set; } = "mount";
        /// <summary>Position, fractions of the envelope (Y 0 = port edge, 1 = starboard edge).</summary>
        public double X { get; set; }
        public double Y { get; set; } = 0.5;
        public ShapeFaces Faces { get; set; } = ShapeFaces.None;
    }
}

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
    }

    public class ShapeEnvelope
    {
        /// <summary>Length (X, fore-aft) over width (Y, port-starboard) of the bounding rectangle.</summary>
        public double Aspect { get; set; } = 1.0;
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
    }

    public class ShapePlacement
    {
        public ShapeExposure Exposure { get; set; } = ShapeExposure.Internal;

        /// <summary>Hull faces the component must touch or point out of, e.g. "Aft" for an engine.</summary>
        public ShapeFaces Faces { get; set; } = ShapeFaces.None;

        /// <summary>Arc, degrees, that must be clear of other parts of the ship (weapon and sensor fields of view).</summary>
        public double ClearArcDeg { get; set; } = 0;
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

        /// <summary>For an External component, the X fraction where the hull armour line crosses this zone. Null if it does not.</summary>
        public double? ArmorLineX { get; set; }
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

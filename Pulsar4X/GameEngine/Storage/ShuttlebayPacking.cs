using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Storage;

/// <summary>
/// The shuttle classes of the cargo-Shuttlebay's Shuttle Class dropdown (0 Drop, 1 Light, 2 Standard, 3 Long-range). Drop shuttles
/// are aerobraking gliders that only carry cargo down onto a world with an atmosphere (<see cref="SurfaceLaunch"/>).
/// </summary>
public enum ShuttleClass
{
    [Description("Drop shuttle (aerobraking, one way down)")]
    Drop = 0,
    Light = 1,
    Standard = 2,
    [Description("Long-range")]
    LongRange = 3,
}

/// <summary>The launch vehicles of the site-built Spaceport's Launch Vehicle dropdown.</summary>
public enum LaunchVehicle
{
    [Description("Super-heavy lifter")]
    SuperHeavy = 1,
    [Description("Heavy lifter")]
    Heavy = 2,
    [Description("High-energy (upper stage)")]
    HighEnergy = 3,
}

/// <summary>
/// Shuttlebay rework 1219: how a shuttlebay's shuttles pack, strictly from its own Shuttle Count and Shuttle Class (never from the hull
/// it is in). Shuttles lie across the ship, nose inboard and tail to their door: rows across the beam (1 under 4 shuttles, else 2 back
/// to back, one to each side's doors), decks (1 under 4, 2 under 24, else 3), and side by side along the ship (the rest). Each shuttle
/// has a cell of its envelope and a gap: <see cref="CellX"/> along the ship (its width), <see cref="CellY"/> across (its length),
/// <see cref="CellZ"/> high. The bay is <see cref="HeightM"/> (decks x cell high) tall. Spaceport rework 1219 (Jon: wider over
/// longer, shuttles and doors to the front, cargo handling to the rear): it is the shuttle columns and a cargo handling strip
/// (<see cref="HandlingM"/>) behind them long, and as wide as holds the rest of its volume, at least the rows across; the spare
/// width is a handling aisle between (or beside) the rows. A bay too small for that is the rows wide and as long as holds its volume.
/// </summary>
public sealed record ShuttlebayPack(int Count, ShuttleClass Class, int Rows, int Decks, int SideBySide, double ShuttleLengthM, double ShuttleWidthM,
    double ShuttleHeightM, double GapM, double VolumeM3)
{
    public double CellX => ShuttleWidthM + GapM;
    public double CellY => ShuttleLengthM + GapM;
    public double CellZ => ShuttleHeightM + GapM;
    /// <summary>The cargo handling strip aft of the shuttle columns, along the ship: four tenths of a cell.</summary>
    public double HandlingM => 0.4 * CellX;
    /// <summary>Across the beam: the volume over the length and height, at least rows x the cell's length.</summary>
    public double WidthM => Math.Max(Rows * CellY, VolumeM3 / ((SideBySide * CellX + HandlingM) * HeightM));
    /// <summary>High: decks x the cell's height.</summary>
    public double HeightM => Decks * CellZ;
    /// <summary>Along the ship: the shuttle columns and the handling strip; a bay too small for that at its rows' width is shorter, at least the cells side by side.</summary>
    public double LengthM => Math.Max(SideBySide * CellX, VolumeM3 / (WidthM * HeightM));
    /// <summary>A door, along the ship: the shuttle's width and its clearance (the cell's).</summary>
    public double DoorWidthM => CellX;
    /// <summary>A door, high: the shuttle's height and its clearance (the cell's).</summary>
    public double DoorHeightM => CellZ;
    /// <summary>Doors on each side: one per shuttle position along the ship, per deck (a column of <see cref="Decks"/> door leaves).</summary>
    public int DoorsPerSide => SideBySide * Decks;
    /// <summary>Doors on both sides (the mass formula's door count).</summary>
    public int DoorCount => 2 * DoorsPerSide;

    /// <summary>Where along the bay (share of its length, aft end 0) shuttle column <paramref name="k"/> (0 aft) starts and ends: the columns at the fore end.</summary>
    public (double From, double To) Column(int k)
    {
        double length = LengthM, start = length - SideBySide * CellX;
        return ((start + k * CellX) / length, (start + (k + 1) * CellX) / length);
    }

    /// <summary>Envelope per class (length, width, height, gap; metres): the template's Shuttle Length, Width, Height and Gap.</summary>
    public static (double L, double W, double H, double Gap) Envelope(ShuttleClass shuttleClass) => shuttleClass switch
    {
        ShuttleClass.Drop => (6.0, 3.0, 2.6, 0.6),
        ShuttleClass.Light => (5.0, 2.4, 2.0, 0.6),
        ShuttleClass.LongRange => (12.0, 4.5, 4.0, 1.0),
        _ => (8.0, 3.6, 3.0, 0.8),
    };

    /// <summary>The template's bay volume for <paramref name="count"/> shuttles of a class: 15 + N x cell / 0.6.</summary>
    public static double VolumeFor(int count, ShuttleClass shuttleClass)
    {
        var (l, w, h, g) = Envelope(shuttleClass);
        return 15 + count * (l + g) * (w + g) * (h + g) / 0.6;
    }

    /// <summary>The pack of <paramref name="count"/> shuttles of <paramref name="shuttleClass"/> in a bay of <paramref name="volumeM3"/> (default: the template's).</summary>
    public static ShuttlebayPack Of(int count, ShuttleClass shuttleClass, double? volumeM3 = null)
    {
        count = Math.Max(1, count);
        int rows = count < 4 ? 1 : 2;
        int decks = count < 4 ? 1 : count < 24 ? 2 : 3;
        int side = (int)Math.Ceiling(count / (double)(rows * decks));
        var (l, w, h, g) = Envelope(shuttleClass);
        return new ShuttlebayPack(count, shuttleClass, rows, decks, side, l, w, h, g, volumeM3 ?? VolumeFor(count, shuttleClass));
    }

    /// <summary>
    /// The pack of a shuttlebay design (a cargo transfer part with a Shuttle Count), or null for anything else (a colony's spaceport
    /// crate, an old design). Read from its saved Shuttle Count and Shuttle Class, its volume its own.
    /// </summary>
    public static ShuttlebayPack? Of(ComponentDesign? design)
    {
        if (design == null || !design.HasAttribute<CargoTransferAtb>())
            return null;
        double? count = null, shuttleClass = null;
        foreach (var (name, _, value) in design.TemplatePropertyValues)
        {
            if (name == "Shuttle Count")
                count = Number(value);
            else if (name == "Shuttle Class")
                shuttleClass = Number(value);
        }
        if (count is not { } n || !(n >= 1))
            return null;
        var cls = (ShuttleClass)Math.Clamp((int)Math.Round(shuttleClass ?? 2), 0, 3);
        return Of((int)Math.Round(n), cls, design.VolumePerUnit > 0 ? design.VolumePerUnit : null);
    }

    static double? Number(object? value)
    {
        try
        {
            return value == null ? null : Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Id of a shuttlebay door zone: column <paramref name="k"/> on a side ("bay-doors-port-0").</summary>
    public static string DoorZoneId(int side, int k) => BayDoorSpans.ZonePrefix + (side > 0 ? "-port-" : "-starboard-") + k.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The bay's shape for this pack (replacing the template's fixed Shape block): its envelope the pack's length over width, its
    /// height the pack's over width; the hangar's shell, the cargo handling at the spare length's aft end, a shuttle per row and column
    /// (seen from above; the decks stack them), and a door zone per column on each side (port and starboard: with one row the shuttles
    /// can leave either way). Every zone is a Column, so all stand the bay's height (<see cref="SolidVolumeM3"/>).
    /// </summary>
    public ComponentShapeSpec Shape(ComponentShapeSpec template)
    {
        double length = LengthM, width = WidthM;
        var zones = new List<ShapeZone>();
        var hangar = template.Zones.FirstOrDefault(z => z.Id == "hangar");
        zones.Add(new ShapeZone
        {
            Id = "hangar", Side = ShapeSide.Center, Op = ZoneOp.Shell, X = 0, W = 1, H = 1, Thickness = 0.04,
            Resources = hangar?.Resources ?? new Dictionary<string, double> { ["stainless-steel"] = 1.0 },
        });
        var (first, _) = Column(0);
        var (_, last) = Column(SideBySide - 1);
        var handling = template.Zones.FirstOrDefault(z => z.Id == "cargo-handling");
        var handlingResources = handling?.Resources ?? new Dictionary<string, double> { ["aluminium"] = 1.0 };
        if (first > 0.06)
            zones.Add(new ShapeZone
            {
                Id = "cargo-handling", Side = ShapeSide.Center, Op = ZoneOp.Rect, X = 0.04, W = first - 0.05, H = 0.85,
                Resources = handlingResources,
            });
        // The spare width: an aisle between the two rows, or beside the one row (its shuttles centred).
        double rowShare = Rows * CellY / width;
        if (Rows == 2 && 1 - rowShare > 0.06)
            zones.Add(new ShapeZone
            {
                Id = "cargo-handling", Side = ShapeSide.Center, Op = ZoneOp.Rect, X = first, W = last - first, H = 1 - rowShare - 0.02,
                Resources = handlingResources,
            });
        var shuttle = template.Zones.FirstOrDefault(z => z.Id == "shuttle");
        for (int k = 0; k < SideBySide; k++)
        {
            var (from, to) = Column(k);
            double x = from + GapM / 2 / length, w = ShuttleWidthM / length;
            foreach (var side in Rows == 1 ? new[] { ShapeSide.Center } : new[] { ShapeSide.Port, ShapeSide.Starboard })
                zones.Add(new ShapeZone
                {
                    Id = "shuttle", Side = side, Op = ZoneOp.Rect, X = x, W = w,
                    H = Rows == 1 ? ShuttleLengthM / width : (ShuttleLengthM + GapM / 2 + DoorDepthShare * width) / width,
                    Resources = shuttle?.Resources ?? new Dictionary<string, double> { ["aluminium"] = 1.0 },
                    Bond = shuttle?.Bond ?? ZoneBond.Loose,
                    Form = ZoneForm.Column,
                });
        }
        var portDoor = template.Zones.FirstOrDefault(z => BayDoorSpans.IsDoorZone(z.Id));
        for (int k = 0; k < SideBySide; k++)
        {
            var (from, to) = Column(k);
            foreach (var (side, sideName) in new[] { (1, ShapeSide.Port), (-1, ShapeSide.Starboard) })
                zones.Add(new ShapeZone
                {
                    Id = DoorZoneId(side, k), Side = sideName, Op = ZoneOp.Rect, X = from, W = to - from, H = DoorDepthShare,
                    Resources = portDoor?.Resources ?? new Dictionary<string, double> { ["titanium"] = 1.0 },
                    Bond = portDoor?.Bond ?? ZoneBond.Bolted,
                });
        }
        var hardpoints = new List<ShapeHardpoint>
        {
            new() { Id = "cargo-port", Kind = "cargo", X = 0.5, Y = 0.0, Faces = ShapeFaces.Port },
            new() { Id = "cargo-starboard", Kind = "cargo", X = 0.5, Y = 1.0, Faces = ShapeFaces.Starboard },
        };
        return new ComponentShapeSpec
        {
            Envelope = new ShapeEnvelope { Aspect = length / width, Height = HeightM / width },
            Placement = new ShapePlacement
            {
                Exposure = template.Placement.Exposure, Faces = template.Placement.Faces, ClearArcDeg = template.Placement.ClearArcDeg,
                SpansBeam = true,
            },
            Zones = zones,
            Hardpoints = hardpoints,
            Form = ZoneForm.Column,
        };
    }

    /// <summary>A door zone's depth, share of the bay's width.</summary>
    public const double DoorDepthShare = 0.03;

    /// <summary>
    /// The volume the bay's solids hold so every zone (all Columns) stands the bay's height: the zones' plan areas (shell rim, handling,
    /// shuttles, doors) times <see cref="HeightM"/>. The design's own volume (<see cref="VolumeM3"/>) is unchanged.
    /// </summary>
    public double SolidVolumeM3(ComponentShapeSpec shape)
        => shape.Zones.Sum(z => Pulsar4X.Damage.ZoneSolids.PlanAreaM2(z, LengthM, WidthM)) * HeightM;

    /// <summary>The doors of the pack: each column on each side, as tall as the bay (its decks' leaves), split horizontally.</summary>
    public List<BayDoorInput> Doors()
    {
        var doors = new List<BayDoorInput>();
        for (int k = 0; k < SideBySide; k++)
        {
            var (from, to) = Column(k);
            foreach (int side in new[] { 1, -1 })
                doors.Add(new BayDoorInput(DoorZoneId(side, k), side, from, to, DoorDepthShare)
                {
                    Kind = BayDoorKind.ShuttleSplit, HeightM = HeightM, Leaves = Decks,
                });
        }
        return doors;
    }
}

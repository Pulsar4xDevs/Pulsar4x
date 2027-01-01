using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// A door zone of a part (a shuttlebay's, a cargo hold's: a zone whose id starts "bay-doors"), in the part's own frame: on its port
/// (<see cref="Side"/> +1) or starboard (-1) long side, from <see cref="From"/> to <see cref="To"/> of its length (aft end 0), and
/// <see cref="Depth"/> of its width deep.
/// </summary>
public sealed record BayDoorInput(string ZoneId, int Side, double From, double To, double Depth)
{
    /// <summary>What kind of door (shuttlebay rework 1219): a shuttlebay's split door or a cargo hold's ramp.</summary>
    public BayDoorKind Kind { get; init; } = BayDoorKind.CargoRamp;
    /// <summary>The door's height, metres (centred on the part's middle); null: the part's height.</summary>
    public double? HeightM { get; init; }
    /// <summary>Door leaves stacked in it, one per deck (each split across its middle for a shuttlebay's); at least 1.</summary>
    public int Leaves { get; init; } = 1;
}

/// <summary>
/// The kinds of bay door (shuttlebay rework 1219, Jon's spec). Both are armour plates, closed and set a little in from the hull's
/// skin, and open only while the ship's shuttles fly.
/// </summary>
public enum BayDoorKind
{
    /// <summary>A shuttlebay's door, one per shuttle position: split across its middle, the upper half swings up, the lower down.</summary>
    ShuttleSplit,
    /// <summary>A cargo hold's hatch: one plate hinged at its foot that swings down and out like a ramp.</summary>
    CargoRamp,
}

/// <summary>
/// A bay door that opens through the armour (<see cref="BayDoorSpans"/>): slot <see cref="SlotId"/>'s door zone <see cref="ZoneId"/>,
/// from <see cref="MinX"/> to <see cref="MaxX"/> along the ship on the port (<see cref="Side"/> +1) or starboard (-1) side. Its outer
/// face is <see cref="DoorY"/> out from the centreline (|Y|), <see cref="DepthM"/> deep; the armour's outer face beside it (where
/// nearest) is <see cref="ArmourY"/> out.
/// </summary>
public sealed record BayDoorSpan(string SlotId, string ZoneId, double MinX, double MaxX, int Side, double DoorY, double DepthM, double ArmourY)
{
    /// <summary>The door's kind (<see cref="BayDoorInput.Kind"/>).</summary>
    public BayDoorKind Kind { get; init; } = BayDoorKind.CargoRamp;
    /// <summary>The door's height, metres, centred on <see cref="CentreZ"/>; null: its part's height.</summary>
    public double? HeightM { get; init; }
    /// <summary>Door leaves stacked in it (<see cref="BayDoorInput.Leaves"/>).</summary>
    public int Leaves { get; init; } = 1;
    /// <summary>The middle of the door's height (its part's deck, <see cref="SlotPlacement.ZM"/>), metres.</summary>
    public double CentreZ { get; init; }
}

/// <summary>
/// Bay doors through the armour (job bay-doors-1218): which parts' doors open onto the hull, where the hull's skin opens for them (in the
/// designer's 2D outline and 3D skin), and where no outer part may stand.
/// <para>A door opens when its part lies on the hull's side there: the armour outline beside the door (where it is nearest, of
/// a few points along it) is no further out from its outer face than the bulkhead gap and <see cref="ReachM"/> (the armour between). A part turned across the ship or set
/// at a free angle has no door that opens. Over a door's span the skin is cut away on its side, whatever the edges there
/// are: straight along the ship, slanted, or the many short edges of a curve. The door itself is an armour plate, closed: in the damage
/// scene it is a plate of its own over that span, of the armour's material and the thickness of the panel it is in (<see cref="Pieces"/>).</para>
/// </summary>
public static class BayDoorSpans
{
    /// <summary>The id prefix of a door zone.</summary>
    public const string ZonePrefix = "bay-doors";

    /// <summary>How deep a door in a part's wall (<see cref="Pulsar4X.Ships.Shapes.ShapePlacement.SideDoors"/>, a cargo hold's) is, share of its width.</summary>
    public const double SideDoorDepth = 0.05;

    /// <summary>
    /// A cargo hold's hatch (shuttlebay rework 1219, Jon: a realistic hatch sized for a shuttle's cargo transfer, matching the
    /// Standard shuttle's hatch): this wide along the ship and this high, metres, in the middle of each long side; a hold shorter or
    /// lower than that takes most of its length (<see cref="CargoDoorMaxShare"/>) or its height.
    /// </summary>
    public const double CargoDoorWidthM = 3.6, CargoDoorHeightM = 3.0;

    /// <summary>The most of a hold's length its hatch takes.</summary>
    public const double CargoDoorMaxShare = 0.8;

    /// <summary>A cargo hold's two hatches, port and starboard, for a hold <paramref name="lengthM"/> long (its own length).</summary>
    public static List<BayDoorInput> CargoDoors(double lengthM)
    {
        double share = lengthM > 0 ? Math.Min(CargoDoorMaxShare, CargoDoorWidthM / lengthM) : CargoDoorMaxShare;
        double from = 0.5 - share / 2, to = 0.5 + share / 2;
        return new List<BayDoorInput>
        {
            new(ZonePrefix + "-port", 1, from, to, SideDoorDepth) { Kind = BayDoorKind.CargoRamp, HeightM = CargoDoorHeightM },
            new(ZonePrefix + "-starboard", -1, from, to, SideDoorDepth) { Kind = BayDoorKind.CargoRamp, HeightM = CargoDoorHeightM },
        };
    }

    /// <summary>How far beyond the bulkhead gap the armour's outer face may be from a door's outer face for the door to open, metres.</summary>
    public const double ReachM = 0.75;

    /// <summary>Where along a door (shares of its span) the armour beside it is looked at.</summary>
    static readonly double[] DoorSamples = { 0.5, 0.1, 0.3, 0.7, 0.9 };

    /// <summary>Whether a zone id is a door's.</summary>
    public static bool IsDoorZone(string? zoneId) => zoneId != null && zoneId.StartsWith(ZonePrefix, StringComparison.Ordinal);

    /// <summary>The doors of <paramref name="layout"/> that open through its armour, in slot then door order.</summary>
    public static List<BayDoorSpan> Of(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, double bulkheadGapM)
    {
        var spans = new List<BayDoorSpan>();
        var byId = new Dictionary<string, LayoutSlotInput>(StringComparer.Ordinal);
        foreach (var input in inputs)
            byId.TryAdd(input.SlotId, input);
        var outline = layout.ArmorOutlineM;
        foreach (var slot in layout.Slots)
        {
            if (!byId.TryGetValue(slot.SlotId, out var input) || input.BayDoors is not { Count: > 0 } doors
                || slot.TiltDeg != 0 || slot.RotationDeg is not (0 or 180))
                continue;
            var r = slot.RectM;
            bool flipped = slot.RotationDeg == 180;
            foreach (var door in doors)
            {
                double from = flipped ? 1 - door.To : door.From, to = flipped ? 1 - door.From : door.To;
                double minX = r.MinX + from * r.Length, maxX = r.MinX + to * r.Length;
                int side = flipped ? -door.Side : door.Side;
                double doorY = side > 0 ? r.MaxY : -r.MinY;
                // A part across the centreline on this side only: its door face must lie out on that side.
                if (!(doorY > 0) || !(maxX > minX))
                    continue;
                // The armour beside it, at points along it: the nearest (a part on the armour there, the hull bulging round it, does
                // not close it).
                double? armourY = null;
                foreach (double f in DoorSamples)
                {
                    double? at = SideY(outline, minX + (maxX - minX) * f, side);
                    if (at is { } a && a >= doorY - 1e-6 && (armourY == null || a < armourY))
                        armourY = a;
                }
                if (armourY is not { } y || y - doorY > Math.Max(0, bulkheadGapM) + ReachM)
                    continue;
                spans.Add(new BayDoorSpan(slot.SlotId, door.ZoneId, minX, maxX, side, doorY, door.Depth * r.Width, y)
                {
                    Kind = door.Kind,
                    HeightM = door.HeightM is { } h ? Math.Min(h, slot.HeightM > 0 ? slot.HeightM : h) : null,
                    Leaves = Math.Max(1, door.Leaves),
                    CentreZ = slot.ZM,
                });
            }
        }
        return spans;
    }

    /// <summary>How far out from the centreline <paramref name="outline"/> lies at <paramref name="x"/> on <paramref name="side"/> (+1 port), or null where it has no edge there.</summary>
    public static double? SideY(Polygon2 outline, double x, int side)
    {
        double? best = null;
        var v = outline.Vertices;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            if (x < Math.Min(p.X, q.X) - 1e-9 || x > Math.Max(p.X, q.X) + 1e-9)
                continue;
            double y = Math.Abs(q.X - p.X) < 1e-12 ? Math.Max(side * p.Y, side * q.Y) : side * (p.Y + (q.Y - p.Y) * (x - p.X) / (q.X - p.X));
            if (y > 0 && (best == null || y > best))
                best = y;
        }
        return best;
    }

    /// <summary>The stretches of the outline edge <paramref name="p"/>→<paramref name="q"/> with no door over them (<see cref="Pieces"/>).</summary>
    public static List<(double From, double To)> Stretches(Vec2 p, Vec2 q, IReadOnlyList<BayDoorSpan> doors)
        => Pieces(p, q, doors).Where(s => !s.Door).Select(s => (s.From, s.To)).ToList();

    /// <summary>
    /// The outline edge <paramref name="p"/>→<paramref name="q"/> in pieces, as shares of it from p (0) to q (1), in order: a door where
    /// it lies over one on the door's side (its X inside the door's span), else hull. Together they are the whole edge. An edge across
    /// the ship (no X extent) or across the centreline is one piece of hull.
    /// </summary>
    public static List<(double From, double To, bool Door)> Pieces(Vec2 p, Vec2 q, IReadOnlyList<BayDoorSpan> doors)
    {
        var whole = new List<(double, double, bool)> { (0, 1, false) };
        double dx = q.X - p.X;
        if (doors.Count == 0 || Math.Abs(dx) < 1e-9)
            return whole;
        var cuts = new List<(double A, double B)>();
        foreach (var d in doors)
        {
            // On the door's side: both ends out that side (an end on the centreline, at the nose, may touch it).
            if (d.Side * p.Y < -1e-9 || d.Side * q.Y < -1e-9 || (Math.Abs(p.Y) < 1e-9 && Math.Abs(q.Y) < 1e-9))
                continue;
            double a = Math.Clamp((d.MinX - p.X) / dx, 0, 1), b = Math.Clamp((d.MaxX - p.X) / dx, 0, 1);
            if (a > b)
                (a, b) = (b, a);
            if (b - a > 1e-9)
                cuts.Add((a, b));
        }
        if (cuts.Count == 0)
            return whole;
        var pieces = new List<(double, double, bool)>();
        double at = 0;
        foreach (var (a, b) in cuts.OrderBy(c => c.A))
        {
            if (a > at + 1e-9)
            {
                pieces.Add((at, a, false));
                at = a;
            }
            if (b > at + 1e-9)
            {
                pieces.Add((at, b, true));
                at = b;
            }
        }
        if (at < 1 - 1e-9)
            pieces.Add((at, 1, false));
        return pieces;
    }

    /// <summary>
    /// The plan region an open door keeps clear of outer parts: its span along the ship, from its outer face outward on its side
    /// (as far as anything could stand).
    /// </summary>
    public static RectM ClearRegion(BayDoorSpan door)
    {
        const double far = 1000;
        double inner = door.DoorY - 1e-3;
        return door.Side > 0
            ? RectM.FromMinMax(door.MinX, inner, door.MaxX, inner + far)
            : RectM.FromMinMax(door.MinX, -inner - far, door.MaxX, -inner);
    }

    /// <summary>The open doors whose clear region <paramref name="rect"/> stands in (overlaps by more than <paramref name="areaTolM2"/>).</summary>
    public static IEnumerable<BayDoorSpan> Blocked(RectM rect, IReadOnlyList<BayDoorSpan> doors, double areaTolM2)
        => doors.Where(d => ClearRegion(d).OverlapArea(rect) > areaTolM2);
}

using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Damage;

/// <summary>
/// The 3D solids of a ship component's zones (<see cref="ModuleVolume3D.Solid"/>), from its <see cref="ComponentShapeSpec"/> and its
/// layout placement.
/// <para>Each zone keeps its top-down footprint as laid out (<see cref="ShipSceneBuilder.ZoneBounds"/>); its form
/// (<see cref="ComponentShapes.FormOf"/>) and height make the solid. The heights follow the fit rule (<see cref="Heights"/>), and
/// no solid stands taller than the cap, the hull's diameter D:</para>
/// <list type="bullet">
/// <item>A part with Cuboid zones: every round form (Cylinder, Sphere, Bell) is as tall as its zone is wide, so it is round; the
/// Cuboid zones share one height and hold the rest of the part's design volume. Cuboids that would stand taller than the cap stop
/// there, and the part's solids hold less than its design volume: its footprint is partly empty space (round a barrel, a dome).</item>
/// <item>A part of round forms only (a tank, a reactor vessel): one scale for all of them, each that many times its width tall, so
/// they hold the design volume (taller than round, or flatter), or all stand at the cap and hold less.</item>
/// </list>
/// <para>A shell's hollow has the shell's form and height; a zone of the same form inside it is no taller, so it fits. The old share rule
/// (<see cref="ShareHeights"/>: every zone its plan-area share of the volume, h0 = the volume over the sum of the plan areas, a
/// Cuboid h0 tall, a Cylinder 4·h0/π, a Sphere 6·h0/π) is kept for a part without a volume and where its round forms alone
/// would hold more than its volume (overlapping zones); it is capped too.</para>
/// </summary>
public static class ZoneSolids
{
    /// <summary>The zone's plan size in metres in a component <paramref name="lengthM"/> × <paramref name="widthM"/>: length, width and (shell) hollow.</summary>
    static (double L, double W, double HollowL, double HollowW) Size(ShapeZone zone, double lengthM, double widthM)
    {
        double l = Math.Max(0, zone.W * lengthM), w = Math.Max(0, zone.H * widthM);
        if (zone.Op != ZoneOp.Shell)
            return (l, w, 0, 0);
        double t = Math.Max(0, zone.Thickness * Math.Min(lengthM, widthM));
        return (l, w, Math.Max(0, l - 2 * t), Math.Max(0, w - 2 * t));
    }

    /// <summary>A zone's plan area, m²: a rect its box, a shell its rim, a disc its inscribed ellipse, a bell its outline.</summary>
    public static double PlanAreaM2(ShapeZone zone, double lengthM, double widthM)
    {
        var (l, w, hl, hw) = Size(zone, lengthM, widthM);
        return zone.Op switch
        {
            ZoneOp.Shell => l * w - hl * hw,
            ZoneOp.Disc => Math.PI / 4 * l * w,
            ZoneOp.Bell => l * w * BellMeanWidth,
            _ => l * w,
        };
    }

    /// <summary>
    /// h0: the component's <paramref name="volumeM3"/> over the sum of its zones' plan areas, metres; <paramref name="fallbackM"/>
    /// when either is not above 0.
    /// </summary>
    public static double CuboidHeightM(ComponentShapeSpec shape, double lengthM, double widthM, double volumeM3, double fallbackM)
    {
        double area = shape.Zones.Sum(z => PlanAreaM2(z, lengthM, widthM));
        return area > 0 && volumeM3 > 0 && double.IsFinite(volumeM3) ? volumeM3 / area : fallbackM;
    }

    /// <summary>
    /// The volume of a zone's solid per metre of its height, m²: its form's share of its box section (1 for a Cuboid, π/4 for an
    /// elliptic Cuboid of a disc or bell, π/4 for a Cylinder, π/6 for a Sphere, π/4 × the bell's mean squared width for a Bell)
    /// times its box's plan area less the hollow.
    /// </summary>
    public static double SectionM2(ShapeZone zone, ZoneForm form, double lengthM, double widthM)
    {
        var (l, w, hl, hw) = Size(zone, lengthM, widthM);
        return Factor(zone, form) * (l * w - hl * hw);
    }

    static double Factor(ShapeZone zone, ZoneForm form) => form switch
    {
        ZoneForm.Cylinder => Math.PI / 4,
        ZoneForm.Sphere => Math.PI / 6,
        ZoneForm.Bell => Math.PI / 4 * BellMeanSquareWidth,
        _ => zone.Op is ZoneOp.Disc or ZoneOp.Bell ? Math.PI / 4 : 1,
    };

    /// <summary>
    /// The old share rule: each zone's height so its solid holds its plan-area share of <paramref name="volumeM3"/>, h0 / its form's
    /// factor (<see cref="CuboidHeightM"/>; h0 is <paramref name="fallbackM"/> when there is no volume or no plan area).
    /// </summary>
    public static double[] ShareHeights(ComponentShapeSpec shape, IReadOnlyList<ZoneForm> forms, double lengthM, double widthM, double volumeM3, double fallbackM)
    {
        double h0 = CuboidHeightM(shape, lengthM, widthM, volumeM3, fallbackM);
        var heights = new double[shape.Zones.Count];
        for (int i = 0; i < heights.Length; i++)
        {
            var zone = shape.Zones[i];
            double section = SectionM2(zone, forms[i], lengthM, widthM);
            heights[i] = section > 0 ? PlanAreaM2(zone, lengthM, widthM) * h0 / section : h0;
        }
        return heights;
    }

    /// <summary>The height over width of the part's Cuboid zones (<see cref="ShapeEnvelope.Height"/>; 1 when not given).</summary>
    public static double CuboidHeightRatio(ComponentShapeSpec shape)
        => shape.Envelope.Height is double h && h > 0 && double.IsFinite(h) ? h : 1.0;

    /// <summary>
    /// The part's own size (job component-shapes): its envelope's length and width (<see cref="ShapeEnvelope.Aspect"/> : 1) and the
    /// height of its tallest solid, all scaled by one factor so its zones' solids hold exactly <paramref name="volumeM3"/>: each
    /// Cuboid zone <see cref="CuboidHeightRatio"/> times the width tall, each round form (Cylinder, Sphere, Bell) as tall as it is
    /// wide. Laid out at this length and width, <see cref="Heights"/> gives the solids back in these proportions, holding the volume.
    /// </summary>
    public static (double LengthM, double WidthM, double HeightM) OwnSize(ComponentShapeSpec shape, IReadOnlyList<ZoneForm> forms, double volumeM3)
    {
        double aspect = shape.Envelope.Aspect > 0 && double.IsFinite(shape.Envelope.Aspect) ? shape.Envelope.Aspect : 1.0;
        double ratio = CuboidHeightRatio(shape);
        double volume = volumeM3 > 0 && double.IsFinite(volumeM3) ? volumeM3 : 0;
        // At width 1: the volume the solids hold and the tallest one.
        double unit = 0, tallest = 0;
        for (int i = 0; i < shape.Zones.Count; i++)
        {
            var zone = shape.Zones[i];
            double height = forms[i] == ZoneForm.Cuboid ? ratio : Size(zone, aspect, 1).W;
            unit += SectionM2(zone, forms[i], aspect, 1) * height;
            tallest = Math.Max(tallest, height);
        }
        if (!(unit > 0))
        {
            unit = aspect * ratio;
            tallest = ratio;
        }
        double k = Math.Cbrt(volume / unit);
        return (aspect * k, k, tallest * k);
    }

    /// <summary>
    /// The share of the part's volume in zone <paramref name="zone"/> at its own size (<see cref="OwnSize"/>): the same at any
    /// volume, since every solid scales by one factor. 0 when the shape holds nothing.
    /// </summary>
    public static double OwnShare(ComponentShapeSpec shape, IReadOnlyList<ZoneForm> forms, int zone)
    {
        double aspect = shape.Envelope.Aspect > 0 && double.IsFinite(shape.Envelope.Aspect) ? shape.Envelope.Aspect : 1.0;
        double ratio = CuboidHeightRatio(shape);
        double unit = 0, own = 0;
        for (int i = 0; i < shape.Zones.Count; i++)
        {
            var z = shape.Zones[i];
            double held = SectionM2(z, forms[i], aspect, 1) * (forms[i] == ZoneForm.Cuboid ? ratio : Size(z, aspect, 1).W);
            unit += held;
            if (i == zone)
                own = held;
        }
        return unit > 0 ? own / unit : 0;
    }

    /// <summary>
    /// The fit rule (see the class summary): the height of each zone's solid, metres, in a component <paramref name="lengthM"/> ×
    /// <paramref name="widthM"/> of <paramref name="volumeM3"/>, its zones in <paramref name="forms"/>, none taller than
    /// <paramref name="capM"/> (the hull's diameter). <paramref name="fallbackM"/> is h0 when the component has no volume.
    /// </summary>
    public static double[] Heights(ComponentShapeSpec shape, IReadOnlyList<ZoneForm> forms, double lengthM, double widthM, double volumeM3,
        double capM, double fallbackM)
    {
        int n = shape.Zones.Count;
        var section = new double[n];
        var width = new double[n];
        var round = new bool[n];
        for (int i = 0; i < n; i++)
        {
            section[i] = SectionM2(shape.Zones[i], forms[i], lengthM, widthM);
            width[i] = Size(shape.Zones[i], lengthM, widthM).W;
            round[i] = forms[i] != ZoneForm.Cuboid;
        }
        double[] Capped(double[] h) => h.Select(x => Math.Min(capM, x)).ToArray();
        if (!(volumeM3 > 0) || !double.IsFinite(volumeM3) || !(capM > 0))
            return Capped(ShareHeights(shape, forms, lengthM, widthM, volumeM3, fallbackM));

        // A round form at scale s is s × its width tall (s = 1: round), never past the cap.
        double columns = Enumerable.Range(0, n).Where(i => !round[i]).Sum(i => section[i]);
        double RoundVolume(double s) => Enumerable.Range(0, n).Where(i => round[i]).Sum(i => section[i] * Math.Min(capM, s * width[i]));
        double column = 0, scale = 1;
        if (columns > 0)
        {
            // The round forms round, the columns holding what is left, up to the cap.
            double rest = volumeM3 - RoundVolume(1);
            if (rest < 0)
                return Capped(ShareHeights(shape, forms, lengthM, widthM, volumeM3, fallbackM));
            column = Math.Min(capM, rest / columns);
        }
        else
        {
            // Round forms only: one scale for all of them, so they hold the volume, or all stand at the cap. With no cap the
            // volume is linear in the scale (1 for a part laid out at its own size: round).
            if (double.IsPositiveInfinity(capM))
            {
                double atOne = RoundVolume(1);
                scale = atOne > 0 ? volumeM3 / atOne : 1;
            }
            else
            {
            double narrowest = Enumerable.Range(0, n).Where(i => width[i] > 0).Select(i => width[i]).DefaultIfEmpty(0).Min();
            double lo = 0, hi = narrowest > 0 ? Math.Max(1, capM / narrowest) : 1;
            if (RoundVolume(hi) <= volumeM3)
                scale = hi;
            else
            {
                for (int k = 0; k < 60; k++)
                {
                    double mid = (lo + hi) / 2;
                    if (RoundVolume(mid) < volumeM3)
                        lo = mid;
                    else
                        hi = mid;
                }
                scale = (lo + hi) / 2;
            }
            }
        }
        var heights = new double[n];
        for (int i = 0; i < n; i++)
            heights[i] = round[i] ? Math.Min(capM, scale * width[i]) : column;
        return heights;
    }

    /// <summary>
    /// The solid of <paramref name="zone"/> in <paramref name="form"/>, ship frame: centred on the zone's plan box at Z 0, its axis
    /// the component's own length turned by the placement, <paramref name="heightM"/> tall (from <see cref="Heights"/>), at the
    /// placement's height <see cref="SlotPlacement.ZM"/> (its deck).
    /// </summary>
    public static ZoneSolid3D Of(SlotPlacement placement, ShapeZone zone, ZoneForm form, double heightM)
    {
        var (lengthM, widthM) = ShipSceneBuilder.Envelope(placement);
        var (l, w, hl, hw) = Size(zone, lengthM, widthM);
        bool elliptic = form == ZoneForm.Cuboid && zone.Op is ZoneOp.Disc or ZoneOp.Bell;
        double volume = Factor(zone, form) * (l * w - hl * hw) * heightM;
        var centre = ShipSceneBuilder.ZoneBounds(placement, zone).Center;
        var (ax, ay) = Turn(placement.RotationDeg, 1, 0);
        if (placement.TiltDeg != 0)
        {
            // A part at a free angle (designer overhaul Q5): its axis turned by the tilt too.
            double rad = placement.TiltDeg * Math.PI / 180;
            (ax, ay) = (ax * Math.Cos(rad) - ay * Math.Sin(rad), ax * Math.Sin(rad) + ay * Math.Cos(rad));
        }
        return new ZoneSolid3D(SolidFormOf(form), new Vec3d(centre.X, centre.Y, placement.ZM), new Vec3d(ax, ay, 0), l, w, heightM, volume)
        {
            Elliptic = elliptic,
            HollowLengthM = hl,
            HollowWidthM = hw,
            Profile = form == ZoneForm.Bell ? BellProfile.Stations.Select(s => new Vec2d(s.Along, s.Width)).ToList() : null,
            Domed = zone.Domed && form == ZoneForm.Cylinder,
            Dish = zone.Dish && form == ZoneForm.Cylinder,
            ZoneId = zone.Id,
        };
    }

    /// <summary>
    /// A block filling <paramref name="solid"/> from <paramref name="from"/> to <paramref name="to"/> along its axis (0 aft end,
    /// 1 fore end): its bounding box (that part's box only), its zone, its solid, its span and its volume.
    /// </summary>
    public static ModuleVolume3D Module(SceneBlock block, string zoneId, ZoneSolid3D solid, double from = 0, double to = 1)
    {
        double along = ((from + to) / 2 - 0.5) * solid.LengthM;
        double halfLength = (to - from) * solid.LengthM / 2, halfWidth = solid.WidthM / 2, halfHeight = solid.HeightM / 2;
        var (axis, across, up) = Frame(solid);
        var centre = solid.CenterM + axis * along;
        var half = new Vec3d(Math.Abs(axis.X) * halfLength + Math.Abs(across.X) * halfWidth + Math.Abs(up.X) * halfHeight,
            Math.Abs(axis.Y) * halfLength + Math.Abs(across.Y) * halfWidth + Math.Abs(up.Y) * halfHeight,
            Math.Abs(axis.Z) * halfLength + Math.Abs(across.Z) * halfWidth + Math.Abs(up.Z) * halfHeight);
        return new ModuleVolume3D(block.SlotId, centre, half, block.MaterialKey, block.MassKg, block.Contents)
        {
            ZoneId = zoneId,
            Solid = solid,
            SpanFrom = from,
            SpanTo = to,
            VolumeM3 = solid.VolumeM3 * (VolumeUpTo(solid, to) - VolumeUpTo(solid, from)),
        };
    }

    /// <summary>
    /// Job mount-roll-thirds-1220: <paramref name="solid"/>'s own frame, unit vectors: its axis (aft to fore of the zone), across
    /// (its width, to port of the axis) and up (its height). A solid lying in the plan (axis Z 0, every part but a dorsal or ventral
    /// sensor) has across the plan's perpendicular to its axis and up +Z, as always. One whose axis rises or falls out of the plan has
    /// across still level (+Y when the axis is straight up or down) and up = axis × across: a part pitched nose up about the ship's Y
    /// axis has its old up turned to aft (and nose down, to fore).
    /// </summary>
    public static (Vec3d Axis, Vec3d Across, Vec3d Up) Frame(ZoneSolid3D solid)
    {
        var a = solid.AxisM;
        double length = Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
        a = length > 1e-12 ? a * (1 / length) : new Vec3d(1, 0, 0);
        double level = Math.Sqrt(a.X * a.X + a.Y * a.Y);
        var across = level > 1e-9 ? new Vec3d(-a.Y / level, a.X / level, 0) : new Vec3d(0, 1, 0);
        var up = new Vec3d(a.Y * across.Z - a.Z * across.Y, a.Z * across.X - a.X * across.Z, a.X * across.Y - a.Y * across.X);
        return (a, across, up);
    }

    /// <summary>
    /// The share, 0..1, of <paramref name="solid"/>'s volume aft of <paramref name="s"/> (0 aft end, 1 fore end): s for a Cuboid or
    /// a Cylinder, 3s² − 2s³ for a Sphere, the bell's squared width summed up to s for a Bell.
    /// </summary>
    public static double VolumeUpTo(ZoneSolid3D solid, double s)
    {
        s = Math.Clamp(s, 0, 1);
        return solid.Form switch
        {
            SolidForm.Sphere => s * s * (3 - 2 * s),
            SolidForm.Bell => BellSquareWidthUpTo(s) / BellMeanSquareWidth,
            _ => s,
        };
    }

    /// <summary>Where along <paramref name="solid"/>'s axis (0..1) the share <paramref name="share"/> of its volume lies aft.</summary>
    public static double CutAt(ZoneSolid3D solid, double share)
    {
        share = Math.Clamp(share, 0, 1);
        double lo = 0, hi = 1;
        for (int i = 0; i < 60; i++)
        {
            double mid = (lo + hi) / 2;
            if (VolumeUpTo(solid, mid) < share)
                lo = mid;
            else
                hi = mid;
        }
        return (lo + hi) / 2;
    }

    static SolidForm SolidFormOf(ZoneForm form) => form switch
    {
        ZoneForm.Cylinder => SolidForm.Cylinder,
        ZoneForm.Sphere => SolidForm.Sphere,
        ZoneForm.Bell => SolidForm.Bell,
        _ => SolidForm.Cuboid,
    };

    /// <summary>The component frame (u aft to fore, v starboard to port) turned counter-clockwise by the placement, as in <see cref="ShipSceneBuilder.ZoneBounds"/>.</summary>
    static (double X, double Y) Turn(int rotationDeg, double u, double v) => rotationDeg switch
    {
        90 => (-v, u),
        180 => (-u, -v),
        270 => (v, -u),
        _ => (u, v),
    };

    /// <summary>The bell's mean width over its length, a share of the zone's width (its plan area over its box's).</summary>
    static readonly double BellMeanWidth = BellIntegral(1, square: false);

    /// <summary>The mean of the bell's squared width over its length (its turned volume over the cylinder's).</summary>
    static readonly double BellMeanSquareWidth = BellIntegral(1, square: true);

    static double BellSquareWidthUpTo(double s) => BellIntegral(s, square: true);

    /// <summary>∫ width (or width²) along the bell from its lip (0) to <paramref name="s"/>, straight between stations.</summary>
    static double BellIntegral(double s, bool square)
    {
        var st = BellProfile.Stations;
        double sum = 0;
        for (int i = 0; i + 1 < st.Count && st[i].Along < s; i++)
        {
            double a0 = st[i].Along, a1 = Math.Min(st[i + 1].Along, s);
            double w0 = st[i].Width;
            double w1 = st[i].Width + (st[i + 1].Width - st[i].Width) * (a1 - a0) / (st[i + 1].Along - a0);
            sum += square ? (a1 - a0) * (w0 * w0 + w0 * w1 + w1 * w1) / 3 : (a1 - a0) * (w0 + w1) / 2;
        }
        return sum;
    }
}

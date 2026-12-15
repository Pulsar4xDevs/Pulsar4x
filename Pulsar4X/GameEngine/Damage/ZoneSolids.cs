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
/// <para>The volume rule: each zone keeps its top-down footprint as laid out (<see cref="ShipSceneBuilder.ZoneBounds"/>) and its
/// share of the component's design volume. That share is the zone's plan area over the sum of all its zones' plan areas (a rect
/// its box, a shell its rim, a disc its ellipse, a bell its outline), as in the plan slice, where every block is a column of one
/// depth. So every zone gets volume = its plan area × h0, with h0 = the component's volume / the sum of the plan areas
/// (<see cref="ColumnHeightM"/>), and its form (<see cref="ComponentShapes.FormOf"/>) sets its height to hold exactly that: a Column
/// is h0 tall, a Cylinder of a rect zone 4·h0/π, a Sphere of a rect zone 6·h0/π. A shell's hollow has the solid's form and
/// height, so the zone inside fits it.</para>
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
    public static double ColumnHeightM(ComponentShapeSpec shape, double lengthM, double widthM, double volumeM3, double fallbackM)
    {
        double area = shape.Zones.Sum(z => PlanAreaM2(z, lengthM, widthM));
        return area > 0 && volumeM3 > 0 && double.IsFinite(volumeM3) ? volumeM3 / area : fallbackM;
    }

    /// <summary>
    /// The solid of <paramref name="zone"/> in <paramref name="form"/>, ship frame: centred on the zone's plan box at Z 0, its axis
    /// the component's own length turned by the placement, its volume the zone's plan area × <paramref name="h0"/>.
    /// </summary>
    public static ZoneSolid3D Of(SlotPlacement placement, ShapeZone zone, ZoneForm form, double h0)
    {
        var (lengthM, widthM) = ShipSceneBuilder.Envelope(placement);
        var (l, w, hl, hw) = Size(zone, lengthM, widthM);
        double volume = PlanAreaM2(zone, lengthM, widthM) * h0;
        bool elliptic = form == ZoneForm.Column && zone.Op is ZoneOp.Disc or ZoneOp.Bell;
        double factor = form switch
        {
            ZoneForm.Cylinder => Math.PI / 4,
            ZoneForm.Sphere => Math.PI / 6,
            ZoneForm.Bell => Math.PI / 4 * BellMeanSquareWidth,
            _ => elliptic ? Math.PI / 4 : 1,
        };
        double section = factor * (l * w - hl * hw);
        double height = section > 0 ? volume / section : h0;
        var centre = ShipSceneBuilder.ZoneBounds(placement, zone).Center;
        var (ax, ay) = Turn(placement.RotationDeg, 1, 0);
        return new ZoneSolid3D(SolidFormOf(form), new Vec3d(centre.X, centre.Y, 0), new Vec3d(ax, ay, 0), l, w, height, volume)
        {
            Elliptic = elliptic,
            HollowLengthM = hl,
            HollowWidthM = hw,
            Profile = form == ZoneForm.Bell ? BellProfile.Stations.Select(s => new Vec2d(s.Along, s.Width)).ToList() : null,
        };
    }

    /// <summary>
    /// A block filling <paramref name="solid"/> from <paramref name="from"/> to <paramref name="to"/> along its axis (0 aft end,
    /// 1 fore end): its bounding box (that part's box only), its zone, its solid, its span and its volume.
    /// </summary>
    public static ModuleVolume3D Module(SceneBlock block, string zoneId, ZoneSolid3D solid, double from = 0, double to = 1)
    {
        double along = ((from + to) / 2 - 0.5) * solid.LengthM;
        double halfLength = (to - from) * solid.LengthM / 2, halfWidth = solid.WidthM / 2;
        var axis = solid.AxisM;
        var across = new Vec3d(-axis.Y, axis.X, 0);
        var centre = solid.CenterM + axis * along;
        var half = new Vec3d(Math.Abs(axis.X) * halfLength + Math.Abs(across.X) * halfWidth,
            Math.Abs(axis.Y) * halfLength + Math.Abs(across.Y) * halfWidth, solid.HeightM / 2);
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
    /// The share, 0..1, of <paramref name="solid"/>'s volume aft of <paramref name="s"/> (0 aft end, 1 fore end): s for a Column or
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
        _ => SolidForm.Column,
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

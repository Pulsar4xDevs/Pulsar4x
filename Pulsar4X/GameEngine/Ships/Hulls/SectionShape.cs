using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// The shape of a hull section (<see cref="HullSectionAtb"/>), a body turned about its own +X axis with its middle at the origin: how wide
/// it is along its length, its ends, the room inside and points on its skin.
/// </summary>
public sealed class SectionShape
{
    /// <summary>Faces of the skin (<see cref="Api.ShipHullNode.ParentPoint"/>); the end faces have the names of the ends.</summary>
    public const string Side = "side", Fore = "fore", Aft = "aft";

    /// <summary>The flat tip of a nose, as a share of its width.</summary>
    public const double NoseTip = 0.12;

    /// <summary>A node's body, as a share of its width: its side collars reach out to the whole of it.</summary>
    public const double NodeBody = 0.86;

    public HullSectionAtb Atb { get; }

    public SectionShape(HullSectionAtb atb) => Atb = atb;

    public static SectionShape? Of(ComponentDesign design) => design.TryGetAttribute<HullSectionAtb>(out var atb) ? new SectionShape(atb) : null;

    public double HalfLengthM => Atb.LengthM / 2;

    /// <summary>Its size across where it is widest.</summary>
    public double WidestM => Math.Max(Atb.DiameterM, Atb.ForeDiameterM);

    public Vec3d SizeM => new(Atb.LengthM, WidestM, WidestM);

    /// <summary>The radius of the skin at <paramref name="x"/> metres fore of its middle.</summary>
    public double RadiusAt(double x)
    {
        double t = Math.Clamp((x + HalfLengthM) / Atb.LengthM, 0, 1), r = Atb.DiameterM / 2;
        return Atb.Shape switch
        {
            HullSectionAtb.Nose => r * (NoseTip + (1 - NoseTip) * Math.Pow(1 - t * t, 0.6)),
            HullSectionAtb.Taper => r + (Atb.ForeDiameterM / 2 - r) * t,
            HullSectionAtb.Node => NodeBody * r,
            _ => r,
        };
    }

    /// <summary>Its wall, metres.</summary>
    public double WallM => Math.Max(0.05, 0.01 * Atb.DiameterM);

    /// <summary>
    /// The straight round space inside that components are stowed in: from <c>AftX</c> to <c>ForeX</c>, <c>DiameterM</c> across. Where the
    /// skin narrows, it is the stretch that holds the most.
    /// </summary>
    public (double AftX, double ForeX, double DiameterM) Hold
    {
        get
        {
            const int steps = 40;
            double wall = WallM, aft = -HalfLengthM + wall, fore = HalfLengthM - wall;
            // The skin only ever narrows one way, so the best stretch starts at the wide end.
            bool narrowsFore = RadiusAt(fore) <= RadiusAt(aft);
            var best = (Aft: aft, Fore: fore, D: 0.0, V: -1.0);
            for (int i = 1; i <= steps; i++)
            {
                double length = (fore - aft) * i / steps;
                double a = narrowsFore ? aft : fore - length, b = narrowsFore ? aft + length : fore;
                double d = 2 * Math.Max(0.05, Math.Min(RadiusAt(a), RadiusAt(b)) - wall);
                if (d * d * length > best.V + 1e-9)
                    best = (a, b, d, d * d * length);
            }
            return (best.Aft, best.Fore, best.D);
        }
    }

    /// <summary>The room for components inside, m³.</summary>
    public double RoomM3 => Hold is var h ? Math.PI / 4 * h.DiameterM * h.DiameterM * (h.ForeX - h.AftX) : 0;

    /// <summary>The ends other sections join, facing out: fore and aft, only aft on a nose, and a node's four sides too.</summary>
    public IReadOnlyList<HullPoint> Ends()
    {
        var ends = new List<HullPoint> { HullPoint.Of(Aft, new Vec3d(-HalfLengthM, 0, 0), -Vec3d.Fore) };
        if (Atb.Shape != HullSectionAtb.Nose)
            ends.Insert(0, HullPoint.Of(Fore, new Vec3d(HalfLengthM, 0, 0), Vec3d.Fore));
        if (Atb.Shape == HullSectionAtb.Node)
            foreach (var (id, deg) in new[] { ("port", 0), ("dorsal", 90), ("starboard", 180), ("ventral", 270) })
                ends.Add(HullPoint.Of(id, Out(deg) * (Atb.DiameterM / 2), Out(deg)));
        return ends;
    }

    /// <summary>Straight out from the axis at <paramref name="angleDeg"/>, from port (0) up over the top (90).</summary>
    public static Vec3d Out(double angleDeg) => HullPose.Rotate(new Vec3d(0, 1, 0), Vec3d.Fore, angleDeg);

    /// <summary>
    /// The point of the skin a part stands on (<see cref="Api.ShipHullNode.Along"/>, <see cref="Api.ShipHullNode.AngleDeg"/>), facing out. On
    /// the side it is levelled by the way fore, on an end face by up.
    /// </summary>
    public HullPoint SkinPoint(string face, double along, double angleDeg)
    {
        if (face is Fore or Aft)
        {
            int end = face == Fore ? 1 : -1;
            var flat = Vec3d.Fore * end;
            return new HullPoint(face, flat * HalfLengthM + Out(angleDeg) * (Math.Clamp(along, 0, 1) * RadiusAt(end * HalfLengthM)), flat, new Vec3d(0, 0, 1));
        }
        double x = Math.Clamp(along, -1, 1) * HalfLengthM, step = 0.01 * Atb.LengthM;
        double a = Math.Max(-HalfLengthM, x - step), b = Math.Min(HalfLengthM, x + step);
        double slope = (RadiusAt(b) - RadiusAt(a)) / (b - a);
        var normal = (Out(angleDeg) - Vec3d.Fore * slope).Normalized();
        return new HullPoint(Side, Vec3d.Fore * x + Out(angleDeg) * RadiusAt(x), normal, (Vec3d.Fore - normal * normal.X).Normalized());
    }

    /// <summary>Where a ray (in the section's own frame, <paramref name="along"/> a unit vector) first meets the skin from outside: how far, and the place as <see cref="SkinPoint"/> takes it. Null when it misses.</summary>
    public (double Distance, string Face, double Along, double AngleDeg)? Hit(Vec3d from, Vec3d along)
    {
        (double, string, double, double)? found = null;
        double nearest = double.MaxValue;
        void Take(double t, string face, double share, Vec3d at)
        {
            if (t <= 1e-6 || t >= nearest)
                return;
            nearest = t;
            found = (t, face, share, (Math.Atan2(at.Z, at.Y) * 180 / Math.PI + 360) % 360);
        }
        foreach (int end in new[] { 1, -1 })
        {
            if (along.X * end >= -1e-9)
                continue;
            double t = (end * HalfLengthM - from.X) / along.X, r = RadiusAt(end * HalfLengthM);
            var at = from + along * t;
            double off = Math.Sqrt(at.Y * at.Y + at.Z * at.Z);
            if (off <= r)
                Take(t, end > 0 ? Fore : Aft, r > 0 ? off / r : 0, at);
        }
        // The side: the stretch of the ray inside the widest tube, walked until it goes under the skin.
        double A = along.Y * along.Y + along.Z * along.Z, B = from.Y * along.Y + from.Z * along.Z, C = from.Y * from.Y + from.Z * from.Z - WidestM * WidestM / 4;
        if (A < 1e-12 || B * B < A * C)
            return found;
        double root = Math.Sqrt(B * B - A * C), t0 = Math.Max(0, (-B - root) / A), t1 = (-B + root) / A;
        double Over(double t)
        {
            var p = from + along * t;
            return Math.Sqrt(p.Y * p.Y + p.Z * p.Z) - RadiusAt(p.X);
        }
        bool Beside(double t) => Math.Abs((from + along * t).X) <= HalfLengthM + 1e-9;
        if (Beside(t0) && Math.Abs(Over(t0)) < 1e-6)
        {
            var p = from + along * t0;
            Take(t0, Side, p.X / HalfLengthM, p);
            return found;
        }
        const int walk = 96;
        double last = t0;
        for (int i = 1; i <= walk; i++)
        {
            double t = t0 + (t1 - t0) * i / walk;
            if (Beside(t) && Beside(last) && Over(last) > 0 && Over(t) <= 0)
            {
                double lo = last, hi = t;
                for (int k = 0; k < 30; k++)
                {
                    double mid = (lo + hi) / 2;
                    if (Over(mid) > 0)
                        lo = mid;
                    else
                        hi = mid;
                }
                var p = from + along * hi;
                Take(hi, Side, p.X / HalfLengthM, p);
                break;
            }
            last = t;
        }
        return found;
    }

    /// <summary>Stations of its outline, aft to fore, each the width there as a share of <see cref="WidestM"/> (<see cref="ZoneSolid3D.Profile"/>).</summary>
    public IReadOnlyList<Vec2d> Outline()
    {
        int steps = Atb.Shape == HullSectionAtb.Nose ? 12 : 1;
        return Enumerable.Range(0, steps + 1).Select(i => (double)i / steps).Select(t => new Vec2d(t, 2 * RadiusAt((t - 0.5) * Atb.LengthM) / WidestM)).ToList();
    }
}

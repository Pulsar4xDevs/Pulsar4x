using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// The shape of a hull section (<see cref="HullSectionAtb"/>): how wide it is along its length, its ends, the room inside and points on its
/// skin. It is a body turned about its own +X axis with its middle at the origin; a bend's axis runs fore and turns up, the middle of the
/// box round it at the origin. Stations along it are metres fore of the middle of its axis (<see cref="Frame"/>).
/// </summary>
public sealed class SectionShape
{
    /// <summary>Faces of the skin (<see cref="Api.ShipHullNode.ParentPoint"/>); the end faces have the names of the ends.</summary>
    public const string Side = "side", Fore = "fore", Aft = "aft";

    /// <summary>The flat tip of a nose, as a share of its width.</summary>
    public const double NoseTip = 0.12;

    /// <summary>A node's body, as a share of its width: its side collars reach out to the whole of it.</summary>
    public const double NodeBody = 0.86;

    /// <summary>The flats at a sphere's two ends, as a share of its width.</summary>
    public const double SphereFlat = 1.0 / 3;

    public HullSectionAtb Atb { get; }

    // A bend: how far it turns, radians (0 for a straight one), the radius of its axis, and the middle of its box from the middle of its aft end.
    readonly double _turn, _circle;
    readonly Vec3d _middle;

    public SectionShape(HullSectionAtb atb)
    {
        Atb = atb;
        SizeM = new Vec3d(atb.LengthM, WidestM, WidestM);
        if (atb.Shape != HullSectionAtb.Bend || atb.AngleDeg < 0.5)
            return;
        double r = atb.DiameterM / 2;
        _turn = atb.AngleDeg * Math.PI / 180;
        _circle = Math.Max(r, atb.LengthM / _turn);
        double reach = (_circle + r) * Math.Sin(_turn), top = _circle - (_circle - r) * Math.Cos(_turn);
        _middle = new Vec3d(reach / 2, 0, (top - r) / 2);
        SizeM = new Vec3d(reach, 2 * r, top + r);
    }

    /// <summary>An end on the rim of a disk, by which it is joined edge on.</summary>
    public bool IsRim(string? id) => Atb.Shape == HullSectionAtb.Disk && id is not (null or Side or Fore or Aft);

    /// <summary>Whether two sections can be joined by these ends: a disk's rim curves away, so it takes a tube but not another disk.</summary>
    public static bool CanJoin(SectionShape a, string? aEnd, SectionShape b, string? bEnd)
        => !(a.IsRim(aEnd) && b.Atb.Shape == HullSectionAtb.Disk || b.IsRim(bEnd) && a.Atb.Shape == HullSectionAtb.Disk);

    /// <summary>It stands on another section's skin by its aft end, for others to join its fore end.</summary>
    public bool IsPort => Atb.Shape == HullSectionAtb.Port;

    /// <summary>Its axis is curved.</summary>
    public bool IsBent => _turn > 0;

    /// <summary>
    /// Its axis at <paramref name="x"/> metres fore of the middle: where it is, the way it runs there and, up, the way it curves.
    /// </summary>
    public HullPose Frame(double x)
    {
        if (!IsBent)
            return HullPose.Identity with { Position = new Vec3d(x, 0, 0) };
        double at = _turn * Math.Clamp(x / Atb.LengthM + 0.5, 0, 1), c = Math.Cos(at), s = Math.Sin(at);
        return new HullPose(new Vec3d(_circle * s, 0, _circle * (1 - c)) - _middle, new Vec3d(c, 0, s), new Vec3d(-s, 0, c));
    }

    /// <summary>From the middle of a bend's axis to the middle of the circle it follows; null for a straight section.</summary>
    public Vec3d? ToCircle => IsBent ? Frame(0).Up * _circle : null;

    public static SectionShape? Of(ComponentDesign design) => design.TryGetAttribute<HullSectionAtb>(out var atb) ? new SectionShape(atb) : null;

    public double HalfLengthM => Atb.LengthM / 2;

    /// <summary>Its size across where it is widest.</summary>
    public double WidestM => Math.Max(Atb.DiameterM, Atb.ForeDiameterM);

    /// <summary>The box round it, in its own frame.</summary>
    public Vec3d SizeM { get; }

    /// <summary>The radius of its end <paramref name="id"/>, metres.</summary>
    public double EndRadius(string? id) => id switch
    {
        Fore => RadiusAt(HalfLengthM),
        Aft => RadiusAt(-HalfLengthM),
        _ => IsRim(id) ? WidestM / 2 : WidestM / 4,
    };

    /// <summary>The radius of the skin at <paramref name="x"/> metres fore of its middle.</summary>
    public double RadiusAt(double x)
    {
        double t = Math.Clamp((x + HalfLengthM) / Atb.LengthM, 0, 1), r = Atb.DiameterM / 2;
        return Atb.Shape switch
        {
            HullSectionAtb.Nose => r * (NoseTip + (1 - NoseTip) * Math.Pow(1 - t * t, 0.6)),
            HullSectionAtb.Taper => r + (Atb.ForeDiameterM / 2 - r) * t,
            HullSectionAtb.Node => NodeBody * r,
            HullSectionAtb.Sphere => Math.Sqrt(r * r - Math.Pow(Math.Min(Math.Abs(x), HalfLengthM), 2)),
            HullSectionAtb.Disk => r - RimM * (1 - Math.Sqrt(Math.Max(0, 1 - Math.Pow(Math.Clamp(x / HalfLengthM, -1, 1), 2)))),
            _ => r,
        };
    }

    /// <summary>How far in from its rim a disk is rounded off, metres.</summary>
    double RimM => Math.Min(0.8 * HalfLengthM, 0.2 * Atb.DiameterM);

    /// <summary>Its wall, metres.</summary>
    public double WallM => Math.Max(0.05, 0.01 * Atb.DiameterM);

    /// <summary>
    /// The straight round space inside that components are stowed in: from <c>AftX</c> to <c>ForeX</c>, <c>DiameterM</c> across, in
    /// <see cref="HoldPose"/>. Where the skin narrows or bends, it is the stretch that holds the most.
    /// </summary>
    public (double AftX, double ForeX, double DiameterM) Hold
    {
        get
        {
            if (IsBent)
                return BentHold is var bent ? (-bent.LengthM / 2, bent.LengthM / 2, bent.DiameterM) : default;
            const int steps = 40;
            double wall = WallM, aft = -HalfLengthM + wall, fore = HalfLengthM - wall;
            // Alike at both ends the best stretch is in the middle; else the skin only narrows one way, and it starts at the wide end.
            double foreR = RadiusAt(fore), aftR = RadiusAt(aft);
            bool even = Math.Abs(foreR - aftR) < 1e-9, narrowsFore = foreR <= aftR;
            var best = (Aft: aft, Fore: fore, D: 0.0, V: -1.0);
            for (int i = 1; i <= steps; i++)
            {
                double length = (fore - aft) * i / steps;
                double a = even ? -length / 2 : narrowsFore ? aft : fore - length, b = a + length;
                double d = 2 * Math.Max(0.05, Math.Min(RadiusAt(a), RadiusAt(b)) - wall);
                if (d * d * length > best.V + 1e-9)
                    best = (a, b, d, d * d * length);
            }
            return (best.Aft, best.Fore, best.D);
        }
    }

    /// <summary>The frame <see cref="Hold"/> is given in: the section's own, but for a bend, whose hold lies across the curve.</summary>
    public HullPose HoldPose => IsBent && Frame(0) is var mid ? mid.Moved(mid.Up * BentHold.UpM) : HullPose.Identity;

    sealed record Tube(double LengthM, double DiameterM, double UpM);

    static readonly ConditionalWeakTable<HullSectionAtb, Tube> BentHolds = new();

    Tube BentHold => BentHolds.GetValue(Atb, _ => WidestInBend());

    /// <summary>The roomiest straight tube that lies in a bend, square to the way it curves: tried by length and by how far up it lies.</summary>
    Tube WidestInBend()
    {
        const int steps = 24, round = 12;
        double r = Math.Max(0.05, Atb.DiameterM / 2 - WallM), tan = Math.Tan(_turn / 2);
        bool Holds(double half, double up, double a)
        {
            for (int k = 0; k <= round; k++)
            {
                // Down one side of its rim: the other is the same.
                double b = Math.PI * k / round, below = _circle - up - a * Math.Cos(b), y = a * Math.Sin(b);
                if (below <= 0 || half + WallM > below * tan)
                    return false;
                foreach (double x in new[] { 0, half })
                {
                    double off = Math.Sqrt(x * x + below * below) - _circle;
                    if (off * off + y * y > r * r)
                        return false;
                }
            }
            return true;
        }
        var best = new Tube(0.05, 0.05, 0);
        for (int i = 1; i <= steps; i++)
        {
            double half = (_circle + r) * Math.Sin(_turn / 2) * i / steps;
            for (int j = -steps; j <= steps; j++)
            {
                double up = r * j / steps, lo = 0, hi = r;
                if (!Holds(half, up, 0))
                    continue;
                for (int k = 0; k < 14; k++)
                {
                    double mid = (lo + hi) / 2;
                    if (Holds(half, up, mid))
                        lo = mid;
                    else
                        hi = mid;
                }
                if (lo * lo * half * 8 > best.DiameterM * best.DiameterM * best.LengthM)
                    best = new Tube(2 * half, 2 * lo, up);
            }
        }
        return best;
    }

    /// <summary>The room for components inside, m³.</summary>
    public double RoomM3 => Hold is var h ? Math.PI / 4 * h.DiameterM * h.DiameterM * (h.ForeX - h.AftX) : 0;

    /// <summary>The ends other sections join, facing out: fore and aft, only aft on a nose, only fore on a port, and four round a node's sides or a disk's rim too.</summary>
    public IReadOnlyList<HullPoint> Ends()
    {
        HullPose fore = Frame(HalfLengthM), aft = Frame(-HalfLengthM);
        var ends = new List<HullPoint>();
        if (Atb.Shape != HullSectionAtb.Nose)
            ends.Add(new HullPoint(Fore, fore.Position, fore.Fore, fore.Up));
        if (!IsPort)
            ends.Add(Foot);
        if (Atb.Shape is HullSectionAtb.Node or HullSectionAtb.Disk)
            foreach (var (id, deg) in new[] { ("port", 0), ("dorsal", 90), ("starboard", 180), ("ventral", 270) })
                // Levelled by the disk's axis, so one held by its rim lies level.
                ends.Add(Atb.Shape == HullSectionAtb.Disk ? new HullPoint(id, Out(deg) * (Atb.DiameterM / 2), Out(deg), Vec3d.Fore)
                    : HullPoint.Of(id, Out(deg) * (Atb.DiameterM / 2), Out(deg)));
        return ends;
    }

    /// <summary>The middle of its aft end, facing out: what a port stands on another section's skin by.</summary>
    public HullPoint Foot => Frame(-HalfLengthM) is var aft ? new HullPoint(Aft, aft.Position, -aft.Fore, aft.Up) : null!;

    /// <summary>
    /// How far a tube of radius <paramref name="tube"/> stood straight on <paramref name="face"/> has to reach in under the skin at its middle for
    /// its rim to meet it all round, metres.
    /// </summary>
    public double SagUnder(string face, double along, double tube)
    {
        if (face != Side)
            return 0;
        double x = Math.Clamp(along, -1, 1) * HalfLengthM, r = RadiusAt(x);
        // A disk's rim falls away to its faces too.
        double fall = Atb.Shape == HullSectionAtb.Disk ? r - Math.Min(RadiusAt(x - tube), RadiusAt(x + tube)) : 0;
        return fall + r - Math.Sqrt(Math.Max(0, r * r - tube * tube));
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
            var tip = Frame(end * HalfLengthM);
            return new HullPoint(face, tip.Place(Out(angleDeg) * (Math.Clamp(along, 0, 1) * RadiusAt(end * HalfLengthM))), tip.Fore * end, tip.Up);
        }
        double x = Math.Clamp(along, -1, 1) * HalfLengthM, step = 0.01 * Atb.LengthM;
        double a = Math.Max(-HalfLengthM, x - step), b = Math.Min(HalfLengthM, x + step);
        double slope = (RadiusAt(b) - RadiusAt(a)) / (b - a);
        var normal = (Out(angleDeg) - Vec3d.Fore * slope).Normalized();
        var at = Frame(x);
        return new HullPoint(Side, at.Place(Out(angleDeg) * RadiusAt(x)), at.Turn(normal), at.Turn((Vec3d.Fore - normal * normal.X).Normalized()));
    }

    /// <summary>Where a ray (in the section's own frame, <paramref name="along"/> a unit vector) first meets the skin from outside: how far, and the place as <see cref="SkinPoint"/> takes it. Null when it misses.</summary>
    public (double Distance, string Face, double Along, double AngleDeg)? Hit(Vec3d from, Vec3d along)
    {
        if (IsBent)
            return HitBend(from, along);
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
        // Of that, the stretch beside the section.
        if (Math.Abs(along.X) > 1e-9)
        {
            double a = (-HalfLengthM - from.X) / along.X, b = (HalfLengthM - from.X) / along.X;
            (t0, t1) = (Math.Max(t0, Math.Min(a, b)), Math.Min(t1, Math.Max(a, b)));
            if (t1 <= t0)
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

    /// <summary>As <see cref="Hit"/>, for a bend: the ray walked through the ball round it until it is inside.</summary>
    (double Distance, string Face, double Along, double AngleDeg)? HitBend(Vec3d from, Vec3d along)
    {
        double ball = SizeM.Length / 2, near = -from.Dot(along), miss = (from + along * near).Length;
        if (miss >= ball)
            return null;
        double reach = Math.Sqrt(ball * ball - miss * miss), t0 = Math.Max(0, near - reach), t1 = near + reach;
        // How far round the curve a point is, and across the tube: to port, and up, the way it curves.
        (double Turn, double Y, double Z) At(double t)
        {
            var p = from + along * t + _middle;
            double below = _circle - p.Z;
            return (Math.Atan2(p.X, below), p.Y, _circle - Math.Sqrt(p.X * p.X + below * below));
        }
        bool In(double t) => At(t) is var p && p.Turn >= 0 && p.Turn <= _turn && p.Y * p.Y + p.Z * p.Z <= Atb.DiameterM * Atb.DiameterM / 4;
        const int walk = 240;
        double last = t0;
        for (int i = 1; i <= walk; i++)
        {
            double t = t0 + (t1 - t0) * i / walk;
            if (In(t) && !In(last))
            {
                double lo = last, hi = t;
                for (int k = 0; k < 30; k++)
                {
                    double mid = (lo + hi) / 2;
                    if (In(mid))
                        hi = mid;
                    else
                        lo = mid;
                }
                // Through an end when it came in past the end's turn, not from outside the tube.
                var (turn, y, z) = At(hi);
                double before = At(lo).Turn, angle = (Math.Atan2(z, y) * 180 / Math.PI + 360) % 360;
                string face = before < 0 ? Aft : before > _turn ? Fore : Side;
                return (hi, face, face == Side ? 2 * turn / _turn - 1 : Math.Sqrt(y * y + z * z) / (Atb.DiameterM / 2), angle);
            }
            last = t;
        }
        return null;
    }

    /// <summary>Stations of its outline, aft to fore, each the width there as a share of <see cref="WidestM"/> (<see cref="ZoneSolid3D.Profile"/>).</summary>
    public IReadOnlyList<Vec2d> Outline()
    {
        int steps = Atb.Shape is HullSectionAtb.Nose or HullSectionAtb.Sphere or HullSectionAtb.Disk ? 12 : 1;
        // Closest together where a rounded end turns the most.
        double At(int i) => Atb.Shape is HullSectionAtb.Sphere or HullSectionAtb.Disk ? (1 - Math.Cos(Math.PI * i / steps)) / 2 : (double)i / steps;
        return Enumerable.Range(0, steps + 1).Select(At).Select(t => new Vec2d(t, 2 * RadiusAt((t - 0.5) * Atb.LengthM) / WidestM)).ToList();
    }
}

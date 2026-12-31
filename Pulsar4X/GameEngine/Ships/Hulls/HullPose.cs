using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Hulls;

/// <summary>Where a part stands and which way it faces: its middle, and the unit vectors its own fore (+X) and up (+Z) become.</summary>
public readonly record struct HullPose(Vec3d Position, Vec3d Fore, Vec3d Up)
{
    public static readonly HullPose Identity = new(Vec3d.Zero, Vec3d.Fore, new Vec3d(0, 0, 1));

    /// <summary>What the part's own port (+Y) becomes.</summary>
    public Vec3d Port => Cross(Up, Fore);

    public static HullPose Of(ShipHullPose? pose)
    {
        if (pose is not { } p)
            return Identity;
        var fore = new Vec3d(p.ForeX, p.ForeY, p.ForeZ).Normalized();
        var up = new Vec3d(p.UpX, p.UpY, p.UpZ);
        up = (up - fore * up.Dot(fore)).Normalized();
        return fore.Length < 0.5 || up.Length < 0.5 ? Identity with { Position = new Vec3d(p.X, p.Y, p.Z) } : new HullPose(new Vec3d(p.X, p.Y, p.Z), fore, up);
    }

    public ShipHullPose ToSpec() => new(Position.X, Position.Y, Position.Z, Fore.X, Fore.Y, Fore.Z, Up.X, Up.Y, Up.Z);

    /// <summary>A direction of the part's own frame, in the ship's.</summary>
    public Vec3d Turn(Vec3d v) => Fore * v.X + Port * v.Y + Up * v.Z;

    /// <summary>A direction of the ship's frame, in the part's own.</summary>
    public Vec3d Unturn(Vec3d v) => new(v.Dot(Fore), v.Dot(Port), v.Dot(Up));

    /// <summary>A point of the part's own frame, in the ship's.</summary>
    public Vec3d Place(Vec3d p) => Position + Turn(p);

    /// <summary>A pose given in this one's frame, in the ship's.</summary>
    public HullPose Then(HullPose own) => new(Place(own.Position), Clean(Turn(own.Fore)), Clean(Turn(own.Up)));

    /// <summary>Turned where it stands: about its own length, then its fore over the way its up points.</summary>
    public HullPose Turned(double tiltDeg, double rollDeg)
    {
        var up = Rotate(Up, Fore, rollDeg);
        var port = Cross(up, Fore);
        return new HullPose(Position, Clean(Rotate(Fore, port, -tiltDeg)), Clean(Rotate(up, port, -tiltDeg)));
    }

    public HullPose Moved(Vec3d by) => this with { Position = Position + by };

    public static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary><paramref name="v"/> turned <paramref name="deg"/> degrees counter-clockwise about the unit vector <paramref name="axis"/>.</summary>
    public static Vec3d Rotate(Vec3d v, Vec3d axis, double deg)
    {
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        return v * c + Cross(axis, v) * s + axis * (axis.Dot(v) * (1 - c));
    }

    /// <summary>
    /// The pose of a part held by its own point <paramref name="own"/> on point <paramref name="holder"/> of a part standing at
    /// <paramref name="parent"/>: the two points meet and face each other, and the part is turned <paramref name="rollDeg"/> about the joint.
    /// </summary>
    public static HullPose Joined(HullPose parent, HullPoint holder, HullPoint own, double rollDeg)
    {
        var at = parent.Place(holder.Position);
        var facing = parent.Turn(holder.Normal);
        var up = Rotate(parent.Turn(holder.Up), facing, rollDeg);
        // The part's own frame at its point (its normal, its up and the third) lands on the holder's, its normal turned to meet it.
        var back = -facing;
        Vec3d third = Cross(own.Normal, own.Up), thirdTo = Cross(back, up);
        Vec3d To(Vec3d v) => back * v.Dot(own.Normal) + up * v.Dot(own.Up) + thirdTo * v.Dot(third);
        var pose = new HullPose(Vec3d.Zero, Clean(To(Vec3d.Fore)), Clean(To(new Vec3d(0, 0, 1))));
        return pose with { Position = at - pose.Turn(own.Position) };
    }

    // Quarter turns stay exact however long the chain of joints is.
    static Vec3d Clean(Vec3d v)
    {
        static double Snap(double d) => Math.Abs(d) < 1e-12 ? 0 : Math.Abs(Math.Abs(d) - 1) < 1e-12 ? Math.Sign(d) : d;
        return new Vec3d(Snap(v.X), Snap(v.Y), Snap(v.Z)).Normalized();
    }

    /// <summary>
    /// A solid of a part standing in its own frame (middle at the origin, unturned), moved to this pose. A solid's width is always
    /// level (<see cref="ZoneSolids.Frame"/>), so one turned about its axis has its width and height swapped, or its section drawn as a polygon.
    /// </summary>
    public ZoneSolid3D Apply(ZoneSolid3D solid)
    {
        var (axis, across, up) = ZoneSolids.Frame(solid);
        var moved = solid with { CenterM = Place(solid.CenterM), AxisM = Turn(axis), BendM = solid.BendM is { } bend ? Turn(bend) : null };
        Vec3d wantAcross = Turn(across), wantUp = Turn(up);
        var (_, newAcross, newUp) = ZoneSolids.Frame(moved);
        double c = wantAcross.Dot(newAcross), s = wantAcross.Dot(newUp);
        double c2 = wantUp.Dot(newAcross), s2 = wantUp.Dot(newUp);
        List<Vec2d>? Turned(IEnumerable<Vec2d>? section) => section?.Select(p => new Vec2d(p.X * c + p.Y * c2, p.X * s + p.Y * s2)).ToList();
        bool round = Math.Abs(solid.WidthM - solid.HeightM) < 1e-9 && (solid.Form is SolidForm.Sphere or SolidForm.Bell or SolidForm.Torus
                                                                         || solid.Section == null && (solid.Form == SolidForm.Cylinder || solid.Elliptic));
        if (round)
            return moved;
        if (Math.Abs(s) < 1e-6)
            return solid.Section == null ? moved : moved with { Section = Turned(solid.Section) };
        if (Math.Abs(c) < 1e-6)
            return moved with
            {
                WidthM = solid.HeightM, HeightM = solid.WidthM,
                HollowWidthM = solid.WidthM > 0 ? solid.HollowWidthM * solid.HeightM / solid.WidthM : 0,
                Section = Turned(solid.Section),
            };
        if (solid.Form is not (SolidForm.Cuboid or SolidForm.Cylinder))
            return moved;
        double hw = solid.WidthM / 2, hh = solid.HeightM / 2;
        var outline = Turned(solid.Section ?? (solid.Form == SolidForm.Cylinder || solid.Elliptic
            ? Enumerable.Range(0, SolidMeshes.RingSegments).Select(k => 2 * Math.PI * k / SolidMeshes.RingSegments).Select(a => new Vec2d(hw * Math.Cos(a), hh * Math.Sin(a))).ToList()
            : new List<Vec2d> { new(hw, -hh), new(hw, hh), new(-hw, hh), new(-hw, -hh) }))!;
        return moved with
        {
            WidthM = outline.Max(p => p.X) - outline.Min(p => p.X), HeightM = outline.Max(p => p.Y) - outline.Min(p => p.Y), Section = outline,
        };
    }
}

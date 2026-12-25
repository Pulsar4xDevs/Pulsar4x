using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// One mount point as a component template gives it. <see cref="At"/> is a share of the part's half size from its middle (fore, port,
/// up; 1 its face there), so one list fits every size of design.
/// </summary>
public class MountPointBlueprint
{
    public string Id { get; set; } = "";

    /// <summary>Fore, port and up from the middle, each -1..1 of the part's half size.</summary>
    public double[] At { get; set; } = new double[3];

    /// <summary>The way it points out of the part: fore, port, up.</summary>
    public double[] Facing { get; set; } = { 1, 0, 0 };

    /// <summary>Points with the same word are filled together by the designer's "Fill matching points". Empty: the point is one of a kind.</summary>
    public string Group { get; set; } = "";
}

/// <summary>A mount point of a part, metres in the part's own frame. <see cref="Up"/> is what a part joined there is levelled by.</summary>
public sealed record MountPoint(string Id, Vec3d Position, Vec3d Normal, Vec3d Up, string Group)
{
    public static MountPoint Of(string id, Vec3d position, Vec3d normal, string group = "")
    {
        normal = normal.Normalized();
        if (normal.Length < 0.5)
            normal = Vec3d.Fore;
        // Level, or for one that points straight up or down, across: a solar wing's chord then lies along the ship on every side of it.
        var up = Math.Abs(normal.Z) < 0.9 ? new Vec3d(0, 0, 1) : new Vec3d(0, -Math.Sign(normal.Z), 0);
        return new MountPoint(id, position, normal, (up - normal * up.Dot(normal)).Normalized(), group);
    }
}

/// <summary>The mount points of component designs: a hull mount's from its template, a component's own ends.</summary>
public static class MountPoints
{
    public const string Fore = "fore", Aft = "aft", Root = "root";

    /// <summary>A hull mount, not a component it holds.</summary>
    public static bool IsMount(ComponentDesign design) => design.HasAttribute<HullMountAtb>();

    /// <summary>Two parts join only where at least one is a hull mount: components never hold each other.</summary>
    public static bool CanJoin(ComponentDesign a, ComponentDesign b) => IsMount(a) || IsMount(b);

    /// <summary>The part's own length, width and height, metres.</summary>
    public static Vec3d SizeOf(ComponentDesign design, ModDataStore? data)
    {
        if (SolarArrayModel.Of(design) is { } array)
            return array.SizeM;
        var (length, width, height) = ShipDesignLayout.OwnSizeOf(design, data);
        return new Vec3d(length, width, height);
    }

    /// <summary>
    /// The part's mount points: its template's when it lists them. Without: a thruster is held by its fore end only, as its exhaust
    /// needs the other; a solar array by its hub's ends, and one of a single panel by its root too; every other component by its aft or its fore end.
    /// </summary>
    public static IReadOnlyList<MountPoint> Of(ComponentDesign design, ModDataStore? data)
    {
        var half = SizeOf(design, data) * 0.5;
        if (data != null && design.TemplateID != null && data.ComponentTemplates.TryGetValue(design.TemplateID, out var template) && template.MountPoints is { Count: > 0 } points)
            return points.Select(p => MountPoint.Of(p.Id, new Vec3d(p.At[0] * half.X, p.At[1] * half.Y, p.At[2] * half.Z), new Vec3d(p.Facing[0], p.Facing[1], p.Facing[2]), p.Group)).ToList();
        var fore = MountPoint.Of(Fore, new Vec3d(half.X, 0, 0), new Vec3d(1, 0, 0));
        var aft = MountPoint.Of(Aft, new Vec3d(-half.X, 0, 0), new Vec3d(-1, 0, 0));
        if (IsThruster(design))
            return new[] { fore };
        if (SolarArrayModel.Of(design) is { } array)
            return array.Points();
        if (ShipDesignLayout.CategoryOf(design) == CoreCategory.Solar)
            return new[] { MountPoint.Of(Root, new Vec3d(0, -half.Y, 0), new Vec3d(0, -1, 0)), aft, fore };
        return new[] { aft, fore };
    }

    public static bool IsThruster(ComponentDesign design) => design.HasAttribute<NewtonionThrustAtb>();
}

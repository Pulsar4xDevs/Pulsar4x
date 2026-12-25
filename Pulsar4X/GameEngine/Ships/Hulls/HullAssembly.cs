using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Hulls;

/// <summary>A part of a <see cref="HullAssembly"/> where it stands on the ship.</summary>
public sealed record HullPart3D(ShipHullNode Node, string SlotId, ComponentDesign Design, HullPose Pose, Vec3d SizeM, IReadOnlyList<MountPoint> Points)
{
    public int Id => Node.Id;

    public MountPoint? Point(string? id) => Points.FirstOrDefault(p => p.Id == id);

    /// <summary>Half the size of the box round it, along the ship's axes.</summary>
    public Vec3d HalfBox
    {
        get
        {
            Vec3d f = Pose.Fore * (SizeM.X / 2), p = Pose.Port * (SizeM.Y / 2), u = Pose.Up * (SizeM.Z / 2);
            return new Vec3d(Math.Abs(f.X) + Math.Abs(p.X) + Math.Abs(u.X), Math.Abs(f.Y) + Math.Abs(p.Y) + Math.Abs(u.Y), Math.Abs(f.Z) + Math.Abs(p.Z) + Math.Abs(u.Z));
        }
    }
}

/// <summary>
/// A ship put together on hull mounts (<see cref="ShipHullSpec"/>), worked out: where each part stands, which mount points are free,
/// and what is wrong with it. The spec is the source of truth and is never changed here; the edits (<see cref="HullEdits"/>) give a new one.
/// See docs/plans/hull-mounts.md.
/// </summary>
public sealed class HullAssembly
{
    /// <summary>The <see cref="ShipLayout.StyleId"/> of a layout read off an assembly instead of solved.</summary>
    public const string LayoutStyleId = "hull-mounts";

    /// <summary>Parts whose boxes run into each other by less than this share of the smaller one are taken as touching.</summary>
    const double TouchShare = 0.08;

    public ShipHullSpec Spec { get; }

    /// <summary>The parts, in the spec's order.</summary>
    public IReadOnlyList<HullPart3D> Parts { get; }

    readonly Dictionary<int, HullPart3D> _byId;
    readonly HashSet<(int, string)> _used = new();

    HullAssembly(ShipHullSpec spec, List<HullPart3D> parts)
    {
        Spec = spec;
        Parts = parts;
        _byId = parts.ToDictionary(p => p.Id);
        foreach (var n in spec.Nodes)
            if (n.ParentId is int parent)
            {
                _used.Add((parent, n.ParentPoint!));
                _used.Add((n.Id, n.Point!));
            }
    }

    public HullPart3D? Find(int id) => _byId.GetValueOrDefault(id);

    public HullPart3D? Find(string slotId) => Parts.FirstOrDefault(p => p.SlotId == slotId);

    public bool IsFree(int id, string point) => !_used.Contains((id, point));

    /// <summary>Every mount point nothing is joined to.</summary>
    public IEnumerable<(HullPart3D Part, MountPoint Point)> FreePoints()
        => Parts.SelectMany(p => p.Points.Where(m => IsFree(p.Id, m.Id)).Select(m => (p, m)));

    /// <summary>The parts nothing holds. A finished ship has one: the part the rest hang from.</summary>
    public IEnumerable<HullPart3D> Roots => Parts.Where(p => p.Node.ParentId == null);

    /// <summary>
    /// The assembly of <paramref name="spec"/>, or null with <paramref name="error"/> when the spec makes no sense: an unknown part
    /// or point, a point used twice, two components joined with no mount between, or parts that hold each other in a circle.
    /// </summary>
    public static HullAssembly? Build(ShipHullSpec spec, Func<string, ComponentDesign?> designOf, ModDataStore? data, out string? error)
    {
        error = null;
        var designs = new Dictionary<string, (ComponentDesign Design, Vec3d Size, IReadOnlyList<MountPoint> Points)>(StringComparer.Ordinal);
        var nodes = new Dictionary<int, ShipHullNode>();
        foreach (var n in spec.Nodes ?? Array.Empty<ShipHullNode>())
        {
            if (n?.ComponentDesignId == null)
                error = "A part of the hull has no component design.";
            else if (!nodes.TryAdd(n.Id, n))
                error = $"Two parts of the hull have the number {n.Id}.";
            else if (!double.IsFinite(n.RollDeg) || n.Loose is { } l && !new[] { l.X, l.Y, l.Z, l.ForeX, l.ForeY, l.ForeZ, l.UpX, l.UpY, l.UpZ }.All(double.IsFinite))
                error = $"Part {n.Id} of the hull is not at a finite place.";
            else if (!designs.ContainsKey(n.ComponentDesignId))
            {
                if (designOf(n.ComponentDesignId) is { } design)
                    designs[n.ComponentDesignId] = (design, MountPoints.SizeOf(design, data), MountPoints.Of(design, data));
                else
                    error = $"The hull has a part of design {n.ComponentDesignId}, which is not in the design.";
            }
            if (error != null)
                return null;
        }

        var used = new HashSet<(int, string)>();
        foreach (var n in nodes.Values)
        {
            if (n.ParentId is not int parentId)
                continue;
            if (!nodes.TryGetValue(parentId, out var parent))
                error = $"Part {n.Id} of the hull is held by part {parentId}, which is not there.";
            else
            {
                var (own, _, ownPoints) = designs[n.ComponentDesignId];
                var (holder, _, holderPoints) = designs[parent.ComponentDesignId];
                if (holderPoints.All(p => p.Id != n.ParentPoint))
                    error = $"{holder.Name} has no mount point \"{n.ParentPoint}\".";
                else if (ownPoints.All(p => p.Id != n.Point))
                    error = $"{own.Name} has no mount point \"{n.Point}\".";
                else if (!MountPoints.CanJoin(own, holder))
                    error = $"{own.Name} cannot be joined to {holder.Name} without a hull mount between them.";
                else if (!used.Add((parentId, n.ParentPoint!)))
                    error = $"Mount point \"{n.ParentPoint}\" of {holder.Name} is used twice.";
                else if (!used.Add((n.Id, n.Point!)))
                    error = $"Mount point \"{n.Point}\" of {own.Name} is used twice.";
            }
            if (error != null)
                return null;
        }

        var poses = new Dictionary<int, HullPose>();
        var children = nodes.Values.Where(n => n.ParentId != null).ToLookup(n => n.ParentId!.Value);
        var open = new Stack<ShipHullNode>(nodes.Values.Where(n => n.ParentId == null));
        foreach (var n in open)
            poses[n.Id] = HullPose.Of(n.Loose);
        while (open.Count > 0)
        {
            var parent = open.Pop();
            foreach (var n in children[parent.Id])
            {
                poses[n.Id] = HullPose.Joined(poses[parent.Id], designs[parent.ComponentDesignId].Points.First(p => p.Id == n.ParentPoint),
                    designs[n.ComponentDesignId].Points.First(p => p.Id == n.Point), n.RollDeg);
                open.Push(n);
            }
        }
        if (poses.Count < nodes.Count)
        {
            error = "Parts of the hull hold each other in a circle.";
            return null;
        }

        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        var parts = new List<HullPart3D>();
        foreach (var n in spec.Nodes!)
        {
            var (design, size, points) = designs[n.ComponentDesignId];
            int k = copies.GetValueOrDefault(n.ComponentDesignId);
            copies[n.ComponentDesignId] = k + 1;
            parts.Add(new HullPart3D(n, ShipFactory.SlotId(k, design), design, poses[n.Id], size, points));
        }
        return new HullAssembly(spec, parts);
    }

    /// <summary>The assembly of <paramref name="spec"/> for a component list. Null, with <paramref name="error"/>, also when the two do not count the same parts.</summary>
    public static HullAssembly? Build(ShipHullSpec spec, IReadOnlyList<(ComponentDesign design, int count)> components, ModDataStore? data, out string? error)
    {
        var assembly = Build(spec, id => components.FirstOrDefault(c => c.design.UniqueID == id).design, data, out error);
        if (assembly == null)
            return null;
        var counts = components.Where(c => c.count > 0).GroupBy(c => c.design.UniqueID).ToDictionary(g => g.Key, g => g.Sum(c => c.count));
        foreach (var (id, count) in counts)
        {
            int here = assembly.Parts.Count(p => p.Design.UniqueID == id);
            if (here == count)
                continue;
            error = $"The hull has {here} of {components.First(c => c.design.UniqueID == id).design.Name} and the parts list {count}.";
            return null;
        }
        if (assembly.Parts.FirstOrDefault(p => !counts.ContainsKey(p.Design.UniqueID)) is not { } extra)
            return assembly;
        error = $"The hull has a part the parts list does not: {extra.Design.Name}.";
        return null;
    }

    /// <summary>The assembly of a design built on hull mounts; null for any other design, and for one whose hull does not fit its parts list.</summary>
    public static HullAssembly? Of(ShipDesign design, ModDataStore? data)
        => design.Hull == null ? null : Build(design.Hull, design.Components, data, out _);

    /// <summary>What keeps it from being built. Empty when it is one ship.</summary>
    public List<string> Problems()
    {
        var problems = new List<string>();
        if (Parts.Count == 0)
            return problems;
        int loose = Parts.Count - Roots.Max(r => HullEdits.Subtree(Spec, r.Id).Count);
        if (loose > 0)
            problems.Add(loose == 1 ? "One part is not attached to the ship." : $"{loose} parts are not attached to the ship.");
        return problems;
    }

    /// <summary>What looks wrong but does not stop it: parts that run into each other, and thrusters that do not point aft.</summary>
    public List<string> Warnings()
    {
        var warnings = new List<string>();
        foreach (var (a, b) in Overlaps().Take(5))
            warnings.Add($"{a.Design.Name} and {b.Design.Name} run into each other.");
        int askew = Parts.Count(p => MountPoints.IsThruster(p.Design) && p.Pose.Fore.X < 0.99);
        if (askew > 0)
            warnings.Add(askew == 1 ? "One thruster does not point aft." : $"{askew} thrusters do not point aft.");
        return warnings;
    }

    /// <summary>Pairs of parts whose boxes run into each other. Two parts joined to each other are left out.</summary>
    public IEnumerable<(HullPart3D A, HullPart3D B)> Overlaps()
    {
        for (int i = 0; i < Parts.Count; i++)
            for (int j = i + 1; j < Parts.Count; j++)
                if (Parts[i].Node.ParentId != Parts[j].Id && Parts[j].Node.ParentId != Parts[i].Id && Overlap(Parts[i], Parts[j]))
                    yield return (Parts[i], Parts[j]);
    }

    /// <summary>Whether two parts run into each other: any box of the one with any of the other, each in its own pose.</summary>
    public static bool Overlap(HullPart3D a, HullPart3D b)
        => (b.Pose.Position - a.Pose.Position).Length < (a.SizeM.Length + b.SizeM.Length) / 2 && BoxesOf(a).Any(x => BoxesOf(b).Any(y => Overlap(x, y)));

    /// <summary>A part's box, or a solar array's several, in the ship's frame.</summary>
    static IReadOnlyList<(HullPose Pose, Vec3d SizeM)> BoxesOf(HullPart3D part)
    {
        if (SolarArrayModel.Of(part.Design) is not { } array)
            return new[] { (part.Pose, part.SizeM) };
        return array.Boxes().Select(b => (new HullPose(part.Pose.Place(b.Pose.Position), part.Pose.Turn(b.Pose.Fore), part.Pose.Turn(b.Pose.Up)), b.SizeM)).ToList();
    }

    /// <summary>Whether two boxes run into each other (separating axes).</summary>
    static bool Overlap((HullPose Pose, Vec3d SizeM) a, (HullPose Pose, Vec3d SizeM) b)
    {
        var between = b.Pose.Position - a.Pose.Position;
        double slack = TouchShare * Math.Min(Math.Min(a.SizeM.X, Math.Min(a.SizeM.Y, a.SizeM.Z)), Math.Min(b.SizeM.X, Math.Min(b.SizeM.Y, b.SizeM.Z)));
        var own = new[] { a.Pose.Fore, a.Pose.Port, a.Pose.Up };
        var other = new[] { b.Pose.Fore, b.Pose.Port, b.Pose.Up };
        double Reach((HullPose Pose, Vec3d SizeM) p, Vec3d axis) => Math.Abs(p.Pose.Fore.Dot(axis)) * p.SizeM.X / 2 + Math.Abs(p.Pose.Port.Dot(axis)) * p.SizeM.Y / 2 + Math.Abs(p.Pose.Up.Dot(axis)) * p.SizeM.Z / 2;
        foreach (var axis in own.Concat(other).Concat(own.SelectMany(u => other.Select(v => HullPose.Cross(u, v)))))
        {
            var n = axis.Normalized();
            if (n.Length > 0.5 && Math.Abs(between.Dot(n)) > Reach(a, n) + Reach(b, n) - slack)
                return false;
        }
        return true;
    }

    /// <summary>The box round the whole ship, along its axes.</summary>
    public (Vec3d Min, Vec3d Max) Bounds()
    {
        if (Parts.Count == 0)
            return (Vec3d.Zero, Vec3d.Zero);
        Vec3d Corner(int sign, Func<double, double, double> pick) => Parts.Select(p => p.Pose.Position + p.HalfBox * sign)
            .Aggregate((a, b) => new Vec3d(pick(a.X, b.X), pick(a.Y, b.Y), pick(a.Z, b.Z)));
        return (Corner(-1, Math.Min), Corner(1, Math.Max));
    }

    /// <summary>
    /// The ship's plan-view layout read off the assembly: each part's box from above and its height, its exact pose
    /// (<see cref="SlotPlacement.Pose"/>), and the armour wrapped round them. The middle of the ship is the layout's origin.
    /// </summary>
    public ShipLayout LayoutOf(ShipDesign design, IReadOnlyList<LayoutSlotInput> inputs, ShipLayout? previous)
    {
        var (min, max) = Bounds();
        var middle = (min + max) * 0.5;
        var slots = Parts.Select(p =>
        {
            var pose = p.Pose.Moved(-middle);
            var half = p.HalfBox;
            double turn = Math.Atan2(pose.Fore.Y, pose.Fore.X) * 180 / Math.PI;
            return new SlotPlacement
            {
                SlotId = p.SlotId,
                ComponentDesignId = p.Design.UniqueID,
                RectM = new RectM(pose.Position.X, pose.Position.Y, 2 * half.X, 2 * half.Y),
                RotationDeg = Math.Abs(pose.Fore.Z) > 0.75 ? 0 : ((int)Math.Round(turn / 90) * 90 + 360) % 360,
                ZM = pose.Position.Z,
                HeightM = 2 * half.Z,
                Pose = pose.ToSpec(),
            };
        }).OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();
        var style = ShipDesignLayout.StyleFor(design);
        var layout = new ShipLayout
        {
            LayoutVersion = (previous?.LayoutVersion ?? 0) + 1,
            StyleId = LayoutStyleId,
            Slots = slots,
            ArmorOutlineM = new Polygon2(new[] { new Vec2(max.X - middle.X, min.Y - middle.Y), new Vec2(max.X - middle.X, max.Y - middle.Y),
                new Vec2(min.X - middle.X, max.Y - middle.Y), new Vec2(min.X - middle.X, min.Y - middle.Y) }),
            SliceDepthM = Math.PI / 4 * Math.Max(1, max.Z - min.Z),
        };
        return ShipDesignLayout.Recontour(layout, inputs, style, ShipDesignLayout.HullFor(design, style));
    }
}

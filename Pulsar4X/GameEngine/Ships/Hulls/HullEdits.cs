using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Hulls;

/// <summary>Changes to a <see cref="ShipHullSpec"/>, each giving a new one. They do not check it: <see cref="HullAssembly.Build(ShipHullSpec, Func{string, ComponentDesign}, ModDataStore, out string)"/> does.</summary>
public static class HullEdits
{
    /// <summary>Clear space left between the ship and a part set down beside it, metres.</summary>
    const double BesideM = 3;

    public static readonly ShipHullSpec Empty = new(Array.Empty<ShipHullNode>());

    public static int NextId(ShipHullSpec spec) => spec.Nodes.Count == 0 ? 0 : spec.Nodes.Max(n => n.Id) + 1;

    /// <summary>The part and everything it holds.</summary>
    public static HashSet<int> Subtree(ShipHullSpec spec, int id)
    {
        var children = spec.Nodes.Where(n => n.ParentId != null).ToLookup(n => n.ParentId!.Value, n => n.Id);
        var found = new HashSet<int>();
        var open = new Stack<int>(new[] { id });
        while (open.Count > 0)
        {
            int next = open.Pop();
            if (found.Add(next))
                foreach (int child in children[next])
                    open.Push(child);
        }
        return found;
    }

    static ShipHullSpec With(ShipHullSpec spec, ShipHullNode node) => new(spec.Nodes.Select(n => n.Id == node.Id ? node : n).ToList());

    public static ShipHullSpec Add(ShipHullSpec spec, ShipHullNode node) => new(spec.Nodes.Append(node).ToList());

    /// <summary>The part let go, with everything it holds, and left standing at <paramref name="pose"/>.</summary>
    public static ShipHullSpec Loosen(ShipHullSpec spec, int id, HullPose pose)
        => With(spec, spec.Nodes.First(n => n.Id == id) with { ParentId = null, ParentPoint = null, Point = null, RollDeg = 0, Loose = pose.ToSpec() });

    /// <summary>The part, with everything it holds, joined by its own point to a point of part <paramref name="parentId"/>.</summary>
    public static ShipHullSpec Join(ShipHullSpec spec, int id, string point, int parentId, string parentPoint, double rollDeg = 0)
        => With(spec, spec.Nodes.First(n => n.Id == id) with { ParentId = parentId, ParentPoint = parentPoint, Point = point, RollDeg = rollDeg, Loose = null });

    public static ShipHullSpec Roll(ShipHullSpec spec, int id, double byDeg)
    {
        var node = spec.Nodes.First(n => n.Id == id);
        if (node.ParentId != null)
            return With(spec, node with { RollDeg = ((node.RollDeg + byDeg) % 360 + 360) % 360 });
        var pose = HullPose.Of(node.Loose);
        return With(spec, node with { Loose = (pose with { Up = HullPose.Rotate(pose.Up, pose.Fore, byDeg) }).ToSpec() });
    }

    /// <summary>Takes a part out. What it held stays where it is, loose.</summary>
    public static ShipHullSpec Remove(HullAssembly assembly, int id)
    {
        var spec = assembly.Spec;
        foreach (var child in spec.Nodes.Where(n => n.ParentId == id).ToList())
            spec = Loosen(spec, child.Id, assembly.Find(child.Id)!.Pose);
        return new ShipHullSpec(spec.Nodes.Where(n => n.Id != id).ToList());
    }

    public static ShipHullSpec RemoveAll(ShipHullSpec spec, IReadOnlySet<int> ids) => new(spec.Nodes.Where(n => !ids.Contains(n.Id)).ToList());

    /// <summary>
    /// The same ship hung from part <paramref name="id"/>: every joint between it and the part its group hung from is turned round.
    /// Nothing moves.
    /// </summary>
    public static ShipHullSpec Reroot(HullAssembly assembly, int id)
    {
        var spec = assembly.Spec;
        var chain = new List<ShipHullNode>();
        for (var n = assembly.Find(id)?.Node; n != null; n = n.ParentId is int up ? assembly.Find(up)!.Node : null)
            chain.Add(n);
        if (chain.Count < 2)
            return spec;
        spec = Loosen(spec, id, assembly.Find(id)!.Pose);
        for (int i = 1; i < chain.Count; i++)
        {
            // chain[i - 1] was held by chain[i]: now it holds it. The roll about the joint, seen from the other side, is found by what it was.
            var held = chain[i - 1];
            ShipHullSpec Turned(double roll) => Join(spec, chain[i].Id, held.ParentPoint!, held.Id, held.Point!, roll);
            var child = assembly.Find(chain[i].Id)!;
            var parent = assembly.Find(held.Id)!;
            HullPose At(double roll) => HullPose.Joined(parent.Pose, parent.Point(held.Point)!, child.Point(held.ParentPoint)!, roll);
            var axis = parent.Pose.Turn(parent.Point(held.Point)!.Normal);
            // The angle from the unrolled pose to the true one, about the joint.
            var probe = Math.Abs(child.Pose.Up.Dot(axis)) < 0.7 ? new Func<HullPose, Vec3d>(p => p.Up) : Math.Abs(child.Pose.Fore.Dot(axis)) < 0.7 ? p => p.Fore : p => p.Port;
            Vec3d Flat(Vec3d v) => (v - axis * v.Dot(axis)).Normalized();
            Vec3d from = Flat(probe(At(0))), to = Flat(probe(child.Pose));
            double turn = Math.Atan2(HullPose.Cross(from, to).Dot(axis), from.Dot(to)) * 180 / Math.PI;
            spec = Turned(Math.Round(((turn % 360) + 360) % 360, 6) % 360);
        }
        return spec;
    }

    /// <summary>
    /// The own point a part is joined by at <paramref name="holder"/>: of <paramref name="free"/>, the one that turns the part least
    /// from <paramref name="pose"/>; the first of equals.
    /// </summary>
    public static MountPoint? PointFor(HullPose pose, IEnumerable<MountPoint> free, HullPart3D onto, MountPoint holder)
    {
        var back = -onto.Pose.Turn(holder.Normal);
        return free.Select((p, i) => (p, i)).OrderByDescending(x => Math.Round(pose.Turn(x.p.Normal).Dot(back), 6)).ThenBy(x => x.i).Select(x => x.p).FirstOrDefault();
    }

    /// <summary>
    /// Puts one more copy of <paramref name="design"/> on the ship at the best free mount point: a thruster at one that faces aft, a
    /// single solar panel at a side, anything else fore, then sides, then aft; the point nearest the ship's middle where it runs into nothing. With no such point it is
    /// set down loose beside the ship, and <paramref name="attached"/> is false. The first part of a ship is its root.
    /// </summary>
    public static ShipHullSpec AutoAdd(HullAssembly assembly, ComponentDesign design, ModDataStore? data, out bool attached)
    {
        attached = true;
        var spec = assembly.Spec;
        int id = NextId(spec);
        var node = new ShipHullNode(id, design.UniqueID);
        if (assembly.Parts.Count == 0)
            return Add(spec, node with { Loose = HullPose.Identity.ToSpec() });
        var points = MountPoints.Of(design, data);
        var size = MountPoints.SizeOf(design, data);
        bool thruster = MountPoints.IsThruster(design), solar = ShipDesignLayout.CategoryOf(design) == CoreCategory.Solar && points.Any(p => p.Id == MountPoints.Root);
        double Liking(Vec3d facing)
        {
            double side = 1 - Math.Abs(facing.X);
            return thruster ? -facing.X : solar ? side : facing.X > 0.5 ? 2 : side > 0.5 ? 1 : 0;
        }
        // Onto the ship itself, not onto parts still lying loose beside it.
        var ship = Subtree(spec, assembly.Roots.OrderByDescending(r => Subtree(spec, r.Id).Count).First().Id);
        foreach (var (part, point) in assembly.FreePoints().Where(f => ship.Contains(f.Part.Id) && MountPoints.CanJoin(design, f.Part.Design))
                     .OrderByDescending(f => Math.Round(Liking(f.Part.Pose.Turn(f.Point.Normal)), 3)).ThenBy(f => Math.Round(f.Part.Pose.Place(f.Point.Position).Length, 3)))
        {
            if (thruster && part.Pose.Turn(point.Normal).X > -0.5)
                break;
            if (PointFor(HullPose.Identity, points, part, point) is not { } own)
                continue;
            var placed = new HullPart3D(node, "", design, HullPose.Joined(part.Pose, point, own, 0), size, points);
            if (assembly.Parts.All(o => o.Id == part.Id || !HullAssembly.Overlap(o, placed)))
                return Add(spec, node with { ParentId = part.Id, ParentPoint = point.Id, Point = own.Id });
        }
        attached = false;
        var (min, max) = assembly.Bounds();
        return Add(spec, node with { Loose = (HullPose.Identity with { Position = new Vec3d((min.X + max.X) / 2, min.Y - BesideM - size.Y / 2, 0) }).ToSpec() });
    }

    /// <summary>
    /// The hull made to hold exactly the parts of a component list: copies too many are taken out, the last added first, and copies it lacks are put
    /// on where they fit (<see cref="AutoAdd"/>). So a parts list changed elsewhere (a count, a station built onto) keeps its hull.
    /// </summary>
    public static ShipHullSpec Fitted(ShipHullSpec spec, IReadOnlyList<(ComponentDesign design, int count)> components, ModDataStore? data)
    {
        var designs = components.GroupBy(c => c.design.UniqueID).ToDictionary(g => g.Key, g => (g.First().design, Count: g.Sum(c => Math.Max(0, c.count))));
        // Parts of a design no longer listed cannot be measured: what they held is let go where the origin is, and told as loose.
        HullAssembly? Built(ShipHullSpec s) => HullAssembly.Build(s, id => designs.TryGetValue(id, out var d) ? d.design : null, data, out _);
        if (spec.Nodes.Any(n => !designs.ContainsKey(n.ComponentDesignId)))
        {
            var gone = spec.Nodes.Where(n => !designs.ContainsKey(n.ComponentDesignId)).Select(n => n.Id).ToHashSet();
            spec = new ShipHullSpec(spec.Nodes.Where(n => !gone.Contains(n.Id))
                .Select(n => n.ParentId is int p && gone.Contains(p) ? n with { ParentId = null, ParentPoint = null, Point = null, RollDeg = 0, Loose = HullPose.Identity.ToSpec() } : n).ToList());
        }
        var assembly = Built(spec) ?? Built(Empty)!;
        foreach (var (id, (_, count)) in designs)
            for (int here = assembly.Parts.Count(p => p.Design.UniqueID == id); here > count; here--)
                assembly = Built(Remove(assembly, assembly.Parts.Last(p => p.Design.UniqueID == id).Id))!;
        // Mounts first, so the components find points to go on.
        foreach (var (id, (design, count)) in designs.OrderBy(d => MountPoints.IsMount(d.Value.design) ? 0 : 1))
            for (int here = assembly.Parts.Count(p => p.Design.UniqueID == id); here < count; here++)
                assembly = Built(AutoAdd(assembly, design, data, out _))!;
        return assembly.Spec;
    }

    /// <summary>
    /// The component list of a hull, in the order of <paramref name="rows"/>: counts follow the hull, a row with none left goes, and a
    /// design with no row gets one at the end. The rows are changed in place.
    /// </summary>
    public static void ListParts(HullAssembly assembly, List<(ComponentDesign design, int count)> rows)
    {
        var left = assembly.Parts.GroupBy(p => p.Design.UniqueID).ToDictionary(g => g.Key, g => (g.First().Design, Count: g.Count()));
        for (int i = 0; i < rows.Count; i++)
        {
            string id = rows[i].design.UniqueID;
            var (design, count) = left.TryGetValue(id, out var l) ? l : (rows[i].design, 0);
            // The last row of a design takes what the earlier ones leave.
            bool last = !rows.Skip(i + 1).Any(r => r.design.UniqueID == id);
            int here = last ? count : Math.Min(count, rows[i].count);
            rows[i] = (rows[i].design, here);
            left[id] = (design, count - here);
        }
        rows.RemoveAll(r => r.count <= 0);
        rows.AddRange(left.Values.Where(l => l.Count > 0).Select(l => (l.Design, l.Count)));
    }

    /// <summary>The free points of the same group (<see cref="MountPoint.Group"/>) as the point part <paramref name="id"/> is joined to; empty when it has none.</summary>
    public static List<MountPoint> FreeMatching(HullAssembly assembly, int id)
    {
        if (assembly.Find(id)?.Node is not { ParentId: int parentId } node)
            return new List<MountPoint>();
        var parent = assembly.Find(parentId)!;
        string group = parent.Point(node.ParentPoint)!.Group;
        return group == "" ? new List<MountPoint>() : parent.Points.Where(p => p.Group == group && assembly.IsFree(parentId, p.Id)).ToList();
    }

    /// <summary>A copy of the part, and of everything it holds, on each free point that matches its own (<see cref="FreeMatching"/>).</summary>
    public static ShipHullSpec FillMatching(HullAssembly assembly, int id)
    {
        var spec = assembly.Spec;
        var held = Subtree(spec, id);
        var originals = spec.Nodes.Where(n => held.Contains(n.Id)).ToList();
        foreach (var point in FreeMatching(assembly, id))
        {
            int first = NextId(spec);
            var ids = originals.Select((n, i) => (n.Id, New: first + i)).ToDictionary(x => x.Id, x => x.New);
            foreach (var n in originals)
                spec = Add(spec, n.Id == id ? n with { Id = ids[id], ParentPoint = point.Id } : n with { Id = ids[n.Id], ParentId = ids[n.ParentId!.Value] });
        }
        return spec;
    }

    /// <summary>The mount of <paramref name="mounts"/> (with a point fore and aft) nearest in width to the narrower of two parts it is to join; null with none.</summary>
    public static ComponentDesign? RingFor(ComponentDesign a, ComponentDesign b, IEnumerable<ComponentDesign> mounts, ModDataStore? data)
    {
        double Width(ComponentDesign d) => MountPoints.SizeOf(d, data) is var s ? Math.Max(s.Y, s.Z) : 0;
        double wanted = Math.Min(Width(a), Width(b));
        return mounts.Where(m => MountPoints.Of(m, data) is var p && p.Any(x => x.Id == MountPoints.Fore) && p.Any(x => x.Id == MountPoints.Aft))
            .OrderBy(m => Math.Abs(Width(m) - wanted)).ThenBy(m => m.MassPerUnit).ThenBy(m => m.UniqueID, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>
    /// The parts stacked in one line, the first at the stern, a <paramref name="mountFor"/> hull mount between each two. A thruster
    /// has nothing aft of it, so the thrusters come first and only one can be in the line; more go side by side on
    /// <paramref name="cluster"/>, a mount with points enough facing aft, and with none they are left for <see cref="Fitted"/>, as is
    /// everything fore of a gap <paramref name="mountFor"/> has nothing for. Hull mounts among <paramref name="aftToFore"/> are ignored.
    /// Solar arrays of a single panel stand to port and to starboard in turn.
    /// </summary>
    public static ShipHullSpec Stack(IEnumerable<ComponentDesign> aftToFore, Func<ComponentDesign, ComponentDesign, ComponentDesign?> mountFor, ModDataStore? data,
        ComponentDesign? cluster = null)
    {
        var line = aftToFore.Where(d => !MountPoints.IsMount(d)).ToList();
        var thrusters = line.Where(MountPoints.IsThruster).ToList();
        var nodes = new List<ShipHullNode>();
        ComponentDesign? last = null;
        int lastId = 0;
        var plate = cluster == null || thrusters.Count < 2 ? new List<MountPoint>() : MountPoints.Of(cluster, data).Where(p => p.Normal.X < -0.9).ToList();
        if (plate.Count >= thrusters.Count && thrusters.Count > 1)
        {
            nodes.Add(new ShipHullNode(0, cluster!.UniqueID) { Loose = HullPose.Identity.ToSpec() });
            // An even count leaves the middle empty.
            var round = thrusters.Count % 2 == 0 && plate.Count > thrusters.Count ? plate.Where(p => p.Group != "").ToList() : plate;
            for (int i = 0; i < thrusters.Count; i++)
                nodes.Add(new ShipHullNode(i + 1, thrusters[i].UniqueID) { ParentId = 0, ParentPoint = (round.Count >= thrusters.Count ? round : plate)[i].Id, Point = MountPoints.Fore });
            last = cluster;
            line = line.Where(d => !MountPoints.IsThruster(d)).ToList();
        }
        else
            line = thrusters.Take(1).Concat(line.Where(d => !MountPoints.IsThruster(d))).ToList();
        // Hung from its first part, at the stern.
        bool turned = false, starboard = false;
        void Next(ComponentDesign design)
        {
            // What is held turns with its holder, so the part after a turned one is turned back.
            bool single = SolarArrayModel.Of(design) is { Array.Panels: 1 }, turn = single && starboard;
            starboard ^= single;
            if (last == null)
                nodes.Add(new ShipHullNode(0, design.UniqueID) { Loose = HullPose.Identity.ToSpec() });
            else
                nodes.Add(new ShipHullNode(nodes.Count, design.UniqueID) { ParentId = lastId, ParentPoint = MountPoints.Fore, Point = MountPoints.Aft, RollDeg = turn != turned ? 180 : 0 });
            turned = turn;
            last = design;
            lastId = nodes.Count - 1;
        }
        foreach (var design in line)
        {
            // A mount already standing last holds the part itself.
            if (last != null && !MountPoints.IsMount(last))
            {
                if (mountFor(last, design) is not { } mount)
                    break;
                Next(mount);
            }
            Next(design);
        }
        return new ShipHullSpec(nodes);
    }
}

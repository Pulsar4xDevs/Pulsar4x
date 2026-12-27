using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Ships.Hulls;

/// <summary>A place on a ship for a part: the section that holds it, and how (the fields of <see cref="ShipHullNode"/>).</summary>
public readonly record struct HullSpot(int ParentId, ShipHullPlace Place, string? ParentPoint = null, string? Point = null, double Along = 0, double AngleDeg = 0, double RollDeg = 0)
{
    public ShipHullNode On(ShipHullNode node) => node with
    {
        ParentId = ParentId, Place = Place, ParentPoint = ParentPoint, Point = Point, Along = Along, AngleDeg = AngleDeg, RollDeg = RollDeg, Loose = null,
    };
}

/// <summary>Parts lifted off a ship together, or new to it: <paramref name="RootId"/> and all it holds.</summary>
/// <param name="Symmetry">How many of it stood round the holder, and as many on each twin of that; <see cref="HullEdits.Single"/> for one by itself.</param>
public sealed record HullPiece(ShipHullSpec Parts, int RootId, int Symmetry = HullEdits.Single);

/// <summary>Changes to a <see cref="ShipHullSpec"/>, each giving a new one. They do not check it: <see cref="HullAssembly.Build(ShipHullSpec, Func{string, ComponentDesign}, ModDataStore, out string)"/> does.</summary>
public static class HullEdits
{
    /// <summary>The symmetry of a part put on by itself, with nothing on the twins of its holder.</summary>
    public const int Single = 0;

    /// <summary>Clear space left between the ship and a part set down beside it, metres.</summary>
    const double BesideM = 3;

    /// <summary>The most sections of one design <see cref="Enclose"/> stacks.</summary>
    const int TallestStack = 6;

    static readonly string[] NodeSides = { "port", "dorsal", "starboard", "ventral" };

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

    /// <summary>The part and its copies put on with it (<see cref="ShipHullNode.Group"/>).</summary>
    public static List<ShipHullNode> Twins(ShipHullSpec spec, int id)
    {
        var node = spec.Nodes.First(n => n.Id == id);
        return node.Group is int group ? spec.Nodes.Where(n => n.Group == group).ToList() : new List<ShipHullNode> { node };
    }

    /// <summary>The part, with all it holds, no longer a copy of its twins, which stay each other's. Copies within what it holds stay so too.</summary>
    public static ShipHullSpec Apart(ShipHullSpec spec, int id)
    {
        var own = Subtree(spec, id);
        int next = spec.Nodes.Max(n => n.Group ?? -1) + 1;
        var groups = new Dictionary<int, int?>();
        foreach (var group in spec.Nodes.Where(n => n.Group != null).GroupBy(n => n.Group!.Value))
        {
            int within = group.Count(n => own.Contains(n.Id));
            if (within > 0 && within < group.Count())
                groups[group.Key] = within > 1 ? next++ : null;
        }
        return groups.Count == 0 ? spec
            : new ShipHullSpec(spec.Nodes.Select(n => n.Group is int g && own.Contains(n.Id) && groups.TryGetValue(g, out int? now) ? n with { Group = now } : n).ToList());
    }

    /// <summary>
    /// The part and those twins that can be moved as one with it: evenly round each holder, and holding the same. One that was changed by
    /// itself is not among them, nor are those round the same holder with it: put down as copies of the part, they would lose what is their own.
    /// </summary>
    static List<ShipHullNode> Alike(ShipHullSpec spec, int id)
    {
        var twins = Twins(spec, id);
        if (twins.Count < 2)
            return twins;
        var children = spec.Nodes.Where(n => n.ParentId != null).ToLookup(n => n.ParentId!.Value);
        string Held(int holder) => "(" + string.Join(",", children[holder].Select(n => n.ComponentDesignId + At(SpotOf(n)) + Held(n.Id)).OrderBy(k => k, StringComparer.Ordinal)) + ")";
        string At(HullSpot s) => FormattableString.Invariant($"@{s.Place}/{s.ParentPoint}/{s.Point}/{s.Along:F4}/{Math.Round(s.AngleDeg, 3) % 360:F3}/{Math.Round(s.RollDeg, 3) % 360:F3}");
        var part = twins.First(n => n.Id == id);
        string held = Held(id);
        var round = Round(SpotOf(part), twins.Count(t => t.ParentId == part.ParentId)).Select(At).ToHashSet();
        var alike = twins.GroupBy(t => t.ParentId)
            .Where(g => g.Count() == round.Count && g.All(t => Held(t.Id) == held) && round.SetEquals(g.Select(t => At(SpotOf(t))))).SelectMany(g => g).ToList();
        return alike.Any(t => t.Id == id) ? alike : new List<ShipHullNode> { part };
    }

    static HullSpot SpotOf(ShipHullNode n) => new(n.ParentId ?? -1, n.Place, n.ParentPoint, n.Point, n.Along, n.AngleDeg, n.RollDeg);

    static ShipHullSpec With(ShipHullSpec spec, ShipHullNode node) => new(spec.Nodes.Select(n => n.Id == node.Id ? node : n).ToList());

    public static ShipHullSpec Add(ShipHullSpec spec, ShipHullNode node) => new(spec.Nodes.Append(node).ToList());

    static ShipHullNode Free(ShipHullNode node, HullPose pose) => new(node.Id, node.ComponentDesignId) { Loose = pose.ToSpec() };

    /// <summary>A new part, not yet on the ship.</summary>
    public static HullPiece NewPiece(ShipHullSpec spec, ComponentDesign design)
        => new(new ShipHullSpec(new[] { new ShipHullNode(NextId(spec), design.UniqueID) { Loose = HullPose.Identity.ToSpec() } }), NextId(spec));

    /// <summary>
    /// Takes the part off the ship with everything it holds. Its twins go with it, and come back when it is put down as many times over;
    /// not when it is taken <paramref name="alone"/>, nor those that are no longer the same as it.
    /// The section the ship hangs from comes off with only its own components: the sections it held stay where they are.
    /// </summary>
    public static (ShipHullSpec Ship, HullPiece Piece) Lift(HullAssembly assembly, int id, bool alone = false)
    {
        var spec = assembly.Spec;
        var twins = alone ? new List<ShipHullNode>() : Alike(spec, id);
        if (twins.Count < 2)
        {
            spec = Apart(spec, id);
            twins = new List<ShipHullNode> { spec.Nodes.First(n => n.Id == id) };
        }
        var node = twins.First(n => n.Id == id);
        var own = Subtree(spec, id);
        if (assembly.Root?.Id == id && own.Any(n => n != id && assembly.Find(n)!.Section != null))
            return (Without(assembly, spec, new HashSet<int> { id }), new HullPiece(new ShipHullSpec(spec.Nodes
                .Where(n => n.Id == id || n.ParentId == id && assembly.Find(n.Id)!.Section == null)
                .Select(n => n.Id == id ? Free(n, assembly.Find(id)!.Pose) : n).ToList()), id));
        var gone = twins.SelectMany(t => Subtree(spec, t.Id)).ToHashSet();
        return (new ShipHullSpec(spec.Nodes.Where(n => !gone.Contains(n.Id)).ToList()),
            new HullPiece(new ShipHullSpec(spec.Nodes.Where(n => own.Contains(n.Id)).Select(n => n.Id == id ? Free(n, assembly.Find(id)!.Pose) : n).ToList()),
                id, twins.Count < 2 ? Single : twins.Count(t => t.ParentId == node.ParentId)));
    }

    /// <summary>Sets a piece down loose at <paramref name="pose"/>.</summary>
    public static ShipHullSpec PutLoose(ShipHullSpec rest, HullPiece piece, HullPose pose)
        => InOrder(rest.Nodes.Concat(piece.Parts.Nodes.Select(n => n.Id == piece.RootId ? Free(n, pose) : n)));

    // The k-th part of a design is copy k of it on the ship, so a part put back keeps its number.
    static ShipHullSpec InOrder(IEnumerable<ShipHullNode> nodes) => new(nodes.OrderBy(n => n.Id).ToList());

    /// <summary>
    /// Puts a piece on the ship at <paramref name="spot"/>, <paramref name="symmetry"/> times evenly round the holder, and as many on
    /// each twin of the holder. All the copies are one group. With <see cref="Single"/> it goes on once, on that holder only.
    /// </summary>
    public static ShipHullSpec Put(ShipHullSpec rest, HullPiece piece, HullSpot spot, int symmetry = 1)
    {
        var spots = new List<HullSpot>();
        foreach (var holder in Twins(rest, spot.ParentId).Where(t => symmetry != Single || t.Id == spot.ParentId).OrderBy(t => t.Id == spot.ParentId ? 0 : 1))
        {
            // A twin whose own end is taken, since it was changed by itself, is passed over.
            bool Taken(string? end) => holder.Id != spot.ParentId && rest.Nodes.Any(n => n.ParentId == holder.Id && n.ParentPoint == end && (n.Place == ShipHullPlace.End || spot.Place == ShipHullPlace.End))
                || holder.Place == ShipHullPlace.End && holder.Id != spot.ParentId && holder.Point == end;
            foreach (var one in Round(spot, symmetry))
                if (one.Place == ShipHullPlace.Inside || !Taken(one.ParentPoint))
                    spots.Add(one with { ParentId = holder.Id });
        }
        var nodes = rest.Nodes.ToList();
        var originals = piece.Parts.Nodes;
        int next = Math.Max(NextId(rest), NextId(piece.Parts));
        int group = nodes.Concat(originals).Max(n => n.Group ?? -1) + 1;
        var groups = spots.Count < 2
            ? new Dictionary<int, int?>()
            : originals.ToDictionary(n => n.Id, n => n.Id != piece.RootId && n.Group != null ? n.Group : group++);
        for (int k = 0; k < spots.Count; k++)
        {
            var ids = originals.ToDictionary(n => n.Id, n => k == 0 ? n.Id : next++);
            foreach (var n in originals)
            {
                var copy = n with { Id = ids[n.Id], Group = groups.Count > 0 ? groups[n.Id] : n.Id == piece.RootId ? null : n.Group };
                nodes.Add(n.Id == piece.RootId ? spots[k].On(copy) : copy with { ParentId = ids[n.ParentId!.Value] });
            }
        }
        return InOrder(nodes);
    }

    /// <summary>The spots evenly round the holder's axis that a spot stands for with <paramref name="symmetry"/>: just itself where there is no round to go.</summary>
    static IEnumerable<HullSpot> Round(HullSpot spot, int symmetry)
    {
        int side = Array.IndexOf(NodeSides, spot.ParentPoint);
        if (spot.Place == ShipHullPlace.End && side >= 0 && symmetry is 2 or 4)
            return Enumerable.Range(0, symmetry).Select(k => spot with { ParentPoint = NodeSides[(side + k * 4 / symmetry) % 4] });
        bool middle = spot.ParentPoint != SectionShape.Side && spot.Along < 1e-6;
        if (spot.Place != ShipHullPlace.Skin || middle || symmetry < 2)
            return new[] { spot };
        return Enumerable.Range(0, symmetry).Select(k => spot with { AngleDeg = (spot.AngleDeg + 360.0 * k / symmetry) % 360 });
    }

    /// <summary>The part and its twins held by another of their own ends or sides.</summary>
    public static ShipHullSpec Hold(ShipHullSpec spec, int id, string point)
    {
        foreach (var node in Twins(spec, id))
            spec = With(spec, node with { Point = point });
        return spec;
    }

    /// <summary>The part, its twins and all they hold made parts of their own, to be moved one by one.</summary>
    public static ShipHullSpec Ungroup(ShipHullSpec spec, int id)
    {
        var apart = Twins(spec, id).SelectMany(t => Subtree(spec, t.Id)).ToHashSet();
        return new ShipHullSpec(spec.Nodes.Select(n => apart.Contains(n.Id) ? n with { Group = null } : n).ToList());
    }

    /// <summary>The part and its twins turned about the joint, or a loose part about its own length.</summary>
    public static ShipHullSpec Roll(ShipHullSpec spec, int id, double byDeg)
    {
        foreach (var node in Twins(spec, id))
        {
            var pose = HullPose.Of(node.Loose);
            spec = With(spec, node.ParentId != null
                ? node with { RollDeg = ((node.RollDeg + byDeg) % 360 + 360) % 360 }
                : node with { Loose = (pose with { Up = HullPose.Rotate(pose.Up, pose.Fore, byDeg) }).ToSpec() });
        }
        return spec;
    }

    /// <summary>A loose part, or the section the ship hangs from with all of the ship, turned over where it stands (<see cref="HullPose.Turned"/>).</summary>
    public static ShipHullSpec Tilt(ShipHullSpec spec, int id, double byDeg)
        => spec.Nodes.First(n => n.Id == id) is { ParentId: null } node ? With(spec, node with { Loose = HullPose.Of(node.Loose).Turned(byDeg, 0).ToSpec() }) : spec;

    /// <summary>Takes a part out, and its twins unless <paramref name="alone"/>; a section with the components in and on it. Sections it held stay where they are, loose.</summary>
    public static ShipHullSpec Remove(HullAssembly assembly, int id, bool alone = false)
        => alone ? Without(assembly, Apart(assembly.Spec, id), new HashSet<int> { id }) : Without(assembly, Twins(assembly.Spec, id).Select(n => n.Id).ToHashSet());

    static ShipHullSpec Without(HullAssembly assembly, IReadOnlySet<int> gone) => Without(assembly, assembly.Spec, gone);

    static ShipHullSpec Without(HullAssembly assembly, ShipHullSpec spec, IReadOnlySet<int> gone)
        => new(spec.Nodes.Where(n => !gone.Contains(n.Id))
            .Where(n => n.ParentId is not int p || !gone.Contains(p) || assembly.Find(n.Id)!.Section != null)
            .Select(n => n.ParentId is int p && gone.Contains(p) ? Free(n, assembly.Find(n.Id)!.Pose) : n).ToList());

    /// <summary>The ids of the parts that make up the ship itself, not what still lies loose beside it.</summary>
    static HashSet<int> ShipOf(HullAssembly assembly) => assembly.Root is { } root ? Subtree(assembly.Spec, root.Id) : new HashSet<int>();

    /// <summary>
    /// Puts one more copy of <paramref name="design"/>, and only one, on the ship where it belongs: a section on a free end, a component that goes inside in
    /// the fullest section with room for it, a thruster on a face that looks aft, anything else on the skin where it runs into nothing.
    /// With no such place it is set down loose beside the ship, and <paramref name="attached"/> is false.
    /// </summary>
    public static ShipHullSpec AutoAdd(HullAssembly assembly, ComponentDesign design, ModDataStore? data, out bool attached)
    {
        var spec = assembly.Spec;
        var piece = NewPiece(spec, design);
        // The first section is what the ship hangs from.
        attached = HullParts.IsSection(design);
        if (assembly.Parts.Count == 0 || attached && !assembly.Sections.Any())
            return PutLoose(spec, piece, HullPose.Identity);
        var ship = ShipOf(assembly);
        var sections = assembly.Sections.Where(s => ship.Contains(s.Id)).ToList();
        attached = true;
        if (SectionShape.Of(design) is { IsPort: false } shape)
        {
            if (EndFor(assembly, sections, shape) is { } end)
                return Put(spec, piece, end, Single);
            if (UnderNose(assembly, sections, shape, piece) is { } raised)
                return raised;
        }
        else if (HullParts.GoesInside(design, data))
        {
            // With no room anywhere it still goes in, and the section is told as overfull.
            var home = sections.Select(s => (s.Id, Used: assembly.UsedOf(s.Id) + HullInterior.ShareOf(s.Section!, design, data)))
                .OrderBy(s => s.Used <= 1 + 1e-9 ? 0 : 1).ThenBy(s => s.Used <= 1 + 1e-9 ? -s.Used : s.Used).ThenBy(s => s.Id).ToList();
            if (home.Count > 0)
                return Put(spec, piece, new HullSpot(home[0].Id, ShipHullPlace.Inside), Single);
        }
        else
            foreach (var spot in SkinSpots(assembly, sections, design, data))
            {
                var placed = HullAssembly.OnSkinOf(assembly.Find(spot.ParentId)!, design, spot.On(piece.Parts.Nodes[0]), data);
                if (assembly.Parts.All(o => o.Inside || o.Id == spot.ParentId || !HullAssembly.Overlap(o, placed)))
                    return Put(spec, piece, spot, Single);
            }
        attached = false;
        var (min, max) = assembly.Bounds();
        return PutLoose(spec, piece, HullPose.Identity with { Position = new Vec3d((min.X + max.X) / 2, min.Y - BesideM - HullParts.SizeOf(design, data).Y / 2, 0) });
    }

    /// <summary>The free end a section goes on by itself: the one furthest fore, or for one that cannot stand there the next.</summary>
    static HullSpot? EndFor(HullAssembly assembly, List<HullPart3D> sections, SectionShape shape)
    {
        foreach (var (part, end) in assembly.FreeEnds().Where(f => sections.Contains(f.Part))
                     .OrderByDescending(f => Math.Round(f.Part.Pose.Turn(f.End.Normal).X, 3)).ThenByDescending(f => f.Part.Pose.Place(f.End.Position).X))
        {
            var facing = part.Pose.Turn(end.Normal);
            // Held so that its own fore looks fore, or out from a node's side. A nose has no way to look but out.
            string own = facing.X < -0.5 ? SectionShape.Fore : SectionShape.Aft;
            if (shape.Ends().All(e => e.Id != own) || !SectionShape.CanJoin(part.Section!, end.Id, shape, own))
                continue;
            return new HullSpot(part.Id, ShipHullPlace.End, end.Id, own);
        }
        return null;
    }

    /// <summary>A section put in between a nose and the section it is on, when both ends of the ship are taken; null when there is no such place.</summary>
    static ShipHullSpec? UnderNose(HullAssembly assembly, List<HullPart3D> sections, SectionShape shape, HullPiece piece)
    {
        if (shape.Ends().All(e => e.Id != SectionShape.Fore)
            || sections.FirstOrDefault(s => s.Section!.Atb.Shape == HullSectionAtb.Nose && s.Node is { ParentId: not null, Place: ShipHullPlace.End, Group: null }) is not { } nose)
            return null;
        var (rest, top) = Lift(assembly, nose.Id);
        rest = Put(rest, piece, new HullSpot(nose.Node.ParentId!.Value, ShipHullPlace.End, nose.Node.ParentPoint, SectionShape.Aft), Single);
        return Put(rest, top, new HullSpot(piece.RootId, ShipHullPlace.End, SectionShape.Fore, SectionShape.Aft), Single);
    }

    /// <summary>The spots on the skin a component could stand on, the best first.</summary>
    static IEnumerable<HullSpot> SkinSpots(HullAssembly assembly, List<HullPart3D> sections, ComponentDesign design, ModDataStore? data)
    {
        double[] alongs = { 0, 0.5, -0.5, 0.25, -0.25, 0.75, -0.75, 0.9, -0.9 };
        // Straight tubes before what narrows, the biggest first.
        var hulls = sections.OrderBy(s => s.Section!.Atb.Shape == HullSectionAtb.Body ? 0 : 1).ThenByDescending(s => s.Section!.WidestM * s.Section.Atb.LengthM).ToList();
        if (HullParts.IsThruster(design))
        {
            double radius = HullParts.SizeOf(design, data) is var size ? Math.Max(size.Y, size.Z) / 2 : 0;
            foreach (var s in sections.OrderBy(s => s.Pose.Position.X))
                foreach (var end in s.Ends.Where(e => e.Id is SectionShape.Fore or SectionShape.Aft && s.Pose.Turn(e.Normal).X < -0.9 && assembly.IsOpen(s.Id, e.Id)))
                {
                    double face = s.Section!.RadiusAt(end.Position.X);
                    yield return new HullSpot(s.Id, ShipHullPlace.Skin, end.Id);
                    foreach (double ring in new[] { 2.1 * radius, face - radius, face })
                        if (ring > 0 && ring <= face)
                            for (int deg = 0; deg < 360; deg += 30)
                                yield return new HullSpot(s.Id, ShipHullPlace.Skin, end.Id, null, ring / face, deg);
                }
            alongs = new[] { -0.9, -0.75, -0.5, 0 };
        }
        bool level = HullParts.IsThruster(design) || SectionShape.Of(design) != null || ShipDesignLayout.CategoryOf(design) == CoreCategory.Solar;
        int[] angles = HullParts.IsCollar(design) ? new[] { 0 }
            : level ? new[] { 0, 180, 90, 270, 45, 135, 225, 315 } : new[] { 90, 270, 45, 135, 225, 315, 0, 180 };
        foreach (var s in hulls)
            foreach (double along in alongs)
                foreach (int deg in angles)
                    yield return new HullSpot(s.Id, ShipHullPlace.Skin, SectionShape.Side, null, along, deg);
    }

    /// <summary>Every loose component put on the ship where it belongs (<see cref="AutoAdd"/>), as when the first section arrives.</summary>
    public static ShipHullSpec Seat(HullAssembly assembly, Func<string, ComponentDesign?> designOf, ModDataStore? data)
    {
        if (!assembly.Sections.Any())
            return assembly.Spec;
        foreach (var part in assembly.Roots.Where(r => r.Section == null).ToList())
        {
            var without = HullAssembly.Build(new ShipHullSpec(assembly.Spec.Nodes.Where(n => n.Id != part.Id).ToList()), designOf, data, out _)!;
            assembly = HullAssembly.Build(AutoAdd(without, part.Design, data, out _), designOf, data, out _) ?? assembly;
        }
        return assembly.Spec;
    }

    /// <summary>
    /// The hull made to hold exactly the parts of a component list: copies too many are taken out, the last added first, and copies it lacks are put
    /// on where they belong (<see cref="AutoAdd"/>), with the components of a section that went. So a parts list changed elsewhere (a count, a station built onto) keeps its hull.
    /// </summary>
    public static ShipHullSpec Fitted(ShipHullSpec spec, IReadOnlyList<(ComponentDesign design, int count)> components, ModDataStore? data)
    {
        var designs = components.GroupBy(c => c.design.UniqueID).ToDictionary(g => g.Key, g => (g.First().design, Count: g.Sum(c => Math.Max(0, c.count))));
        HullAssembly? Built(ShipHullSpec s) => HullAssembly.Build(s, id => designs.TryGetValue(id, out var d) ? d.design : null, data, out _);
        // Parts of a design no longer listed cannot be measured, so where they held a section is not known: it is let go at the origin.
        var unknown = spec.Nodes.Where(n => !designs.ContainsKey(n.ComponentDesignId)).Select(n => n.Id).ToHashSet();
        if (unknown.Count > 0)
            spec = new ShipHullSpec(spec.Nodes.Where(n => !unknown.Contains(n.Id) && (n.ParentId is not int p || !unknown.Contains(p) || HullParts.IsSection(designs[n.ComponentDesignId].design)))
                .Select(n => n.ParentId is int p && unknown.Contains(p) ? Free(n, HullPose.Identity) : n).ToList());
        var assembly = Built(spec) ?? Built(Empty)!;
        bool hadSection = assembly.Sections.Any();
        var inOrder = designs.OrderBy(d => HullParts.IsSection(d.Value.design) ? 0 : 1).ToList();
        foreach (var (id, (_, count)) in inOrder)
        {
            var extra = assembly.Parts.Where(p => p.Design.UniqueID == id).Skip(count).Select(p => p.Id).ToHashSet();
            if (extra.Count > 0)
                assembly = Built(Without(assembly, extra))!;
        }
        // Sections first, so the components find places to go, those already lying loose too when it had none.
        bool seated = hadSection;
        foreach (var (id, (design, count)) in inOrder)
        {
            if (!seated && !HullParts.IsSection(design))
            {
                assembly = Built(Seat(assembly, d => designs.TryGetValue(d, out var known) ? known.design : null, data))!;
                seated = true;
            }
            for (int here = assembly.Parts.Count(p => p.Design.UniqueID == id); here < count; here++)
                assembly = Built(AutoAdd(assembly, design, data, out _))!;
        }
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

    /// <summary>
    /// A first hull round a list of components: the lightest stack of <paramref name="sections"/> (straight ones of one width) that takes all that
    /// goes inside, a nose of its width, the thrusters evenly round the stern and the rest on the skin. Sections among
    /// <paramref name="components"/> are ignored. With no parts, or no section design, it is empty.
    /// </summary>
    public static ShipHullSpec Enclose(IReadOnlyList<(ComponentDesign design, int count)> components, IReadOnlyList<ComponentDesign> sections, ModDataStore? data)
    {
        var parts = components.Where(c => !HullParts.IsSection(c.design)).SelectMany(c => Enumerable.Repeat(c.design, Math.Max(0, c.count))).ToList();
        if (parts.Count == 0)
            return Empty;
        var inside = parts.Where(p => HullParts.GoesInside(p, data)).ToList();
        var thrusters = parts.Where(HullParts.IsThruster).ToList();
        double widest = thrusters.Select(t => HullParts.SizeOf(t, data)).Select(s => Math.Max(s.Y, s.Z)).DefaultIfEmpty(0).Max();

        var tubes = sections.Select(d => (Design: d, Shape: SectionShape.Of(d))).Where(t => t.Shape?.Atb.Shape == HullSectionAtb.Body).Select(t => (t.Design, Shape: t.Shape!)).ToList();
        (List<ComponentDesign> Stack, int[] Homes, double Cost)? best = null;
        foreach (var (design, shape) in tubes)
        {
            var shares = inside.Select(p => HullInterior.ShareOf(shape, p, data)).ToList();
            // Each in the first section with room, the biggest first.
            var used = new List<double>();
            var homes = new int[inside.Count];
            foreach (int i in Enumerable.Range(0, inside.Count).OrderByDescending(i => shares[i]))
            {
                homes[i] = used.FindIndex(u => u + shares[i] <= 1 + 1e-9);
                if (homes[i] < 0)
                {
                    homes[i] = used.Count;
                    used.Add(0);
                }
                used[homes[i]] += shares[i];
            }
            if (used.Count == 0)
                used.Add(0);
            // Then each section no longer than what is in it needs.
            var stack = used.Select((_, home) => tubes.Where(t => Math.Abs(t.Shape.WidestM - shape.WidestM) < 0.01
                    && Enumerable.Range(0, inside.Count).Where(i => homes[i] == home).Sum(i => HullInterior.ShareOf(t.Shape, inside[i], data)) <= 1 + 1e-9)
                .Select(t => t.Design).MinBy(d => d.MassPerUnit) ?? design).ToList();
            // One that is too small, or narrower than an engine, only when there is no better.
            double cost = stack.Sum(d => (double)d.MassPerUnit) * (used.Any(u => u > 1 + 1e-9) || stack.Count > TallestStack ? 1e6 : 1) * (shape.WidestM < widest ? 1e3 : 1);
            if (best == null || cost < best.Value.Cost)
                best = (stack, homes, cost);
        }
        if (best is not { } hull)
            return Empty;

        // The crew's section fore, the tanks' by the engines.
        var order = Enumerable.Range(0, hull.Stack.Count)
            .OrderByDescending(h => Enumerable.Range(0, inside.Count).Where(i => hull.Homes[i] == h).Select(i => HullInterior.RankOf(inside[i])).DefaultIfEmpty(0).Average()).ToList();
        var spec = Empty;
        for (int i = 0; i < hull.Stack.Count; i++)
            spec = Add(spec, new ShipHullNode(i, hull.Stack[order[i]].UniqueID) { Loose = i == 0 ? HullPose.Identity.ToSpec() : null, ParentId = i == 0 ? null : i - 1, ParentPoint = i == 0 ? null : SectionShape.Aft, Point = i == 0 ? null : SectionShape.Fore });
        var tube = SectionShape.Of(hull.Stack[0])!;
        if (sections.Where(s => SectionShape.Of(s) is { Atb.Shape: HullSectionAtb.Nose } n && Math.Abs(n.WidestM - tube.WidestM) < 0.01).MinBy(s => s.MassPerUnit) is { } nose)
            spec = Put(spec, NewPiece(spec, nose), new HullSpot(0, ShipHullPlace.End, SectionShape.Fore, SectionShape.Aft));
        for (int i = 0; i < inside.Count; i++)
            spec = Put(spec, NewPiece(spec, inside[i]), new HullSpot(order.IndexOf(hull.Homes[i]), ShipHullPlace.Inside));
        if (thrusters.Count > 1 && thrusters.All(t => t.UniqueID == thrusters[0].UniqueID))
        {
            double ring = 1.05 * widest / 2 / Math.Sin(Math.PI / thrusters.Count), face = tube.WidestM / 2;
            if (ring + widest / 2 <= face)
                spec = Put(spec, NewPiece(spec, thrusters[0]), new HullSpot(hull.Stack.Count - 1, ShipHullPlace.Skin, SectionShape.Aft, null, ring / face, 90), thrusters.Count);
        }
        var rows = parts.Concat(spec.Nodes.Select(n => sections.FirstOrDefault(s => s.UniqueID == n.ComponentDesignId)).Where(s => s != null).Select(s => s!))
            .GroupBy(p => p.UniqueID).Select(g => (g.First(), g.Count())).ToList();
        return Fitted(spec, rows, data);
    }
}

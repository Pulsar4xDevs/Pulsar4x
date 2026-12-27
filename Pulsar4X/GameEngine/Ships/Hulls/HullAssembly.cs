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
/// <param name="SizeM">Its length, width and height as it stands: its own, or what its place gives it (<paramref name="Fit"/>).</param>
/// <param name="Section">The shape of a hull section; null for a component.</param>
public sealed record HullPart3D(ShipHullNode Node, string SlotId, ComponentDesign Design, HullPose Pose, Vec3d SizeM, HullFit? Fit, SectionShape? Section)
{
    public int Id => Node.Id;

    /// <summary>The ends of a section other sections join.</summary>
    public IReadOnlyList<HullPoint> Ends { get; } = Section?.Ends() ?? Array.Empty<HullPoint>();

    public HullPoint? End(string? id) => Ends.FirstOrDefault(p => p.Id == id);

    /// <summary>Held inside a hull section.</summary>
    public bool Inside => Node.ParentId != null && Node.Place == ShipHullPlace.Inside;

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
/// A ship put together from hull sections (<see cref="ShipHullSpec"/>), worked out: where each part stands, which ends are free, how full
/// each section is, and what is wrong with it. The spec is the source of truth and is never changed here; the edits
/// (<see cref="HullEdits"/>) give a new one. See docs/plans/hull-sections.md.
/// </summary>
public sealed class HullAssembly
{
    /// <summary>The <see cref="ShipLayout.StyleId"/> of a layout read off an assembly instead of solved.</summary>
    public const string LayoutStyleId = "hull-sections";

    /// <summary>Parts that run into each other by less than this share of the smaller one are taken as touching.</summary>
    const double TouchShare = 0.08;

    public ShipHullSpec Spec { get; }

    /// <summary>The parts, in the spec's order.</summary>
    public IReadOnlyList<HullPart3D> Parts { get; }

    readonly Dictionary<int, HullPart3D> _byId;
    readonly Dictionary<int, double> _used;
    // The ends a section is joined to, and the radius of the end that is there.
    readonly Dictionary<(int, string), double> _joined;

    HullAssembly(ShipHullSpec spec, List<HullPart3D> parts, Dictionary<int, double> used, Dictionary<(int, string), double> joined)
    {
        Spec = spec;
        Parts = parts;
        _used = used;
        _joined = joined;
        _byId = parts.ToDictionary(p => p.Id);
    }

    public HullPart3D? Find(int id) => _byId.GetValueOrDefault(id);

    public HullPart3D? Find(string slotId) => Parts.FirstOrDefault(p => p.SlotId == slotId);

    public IEnumerable<HullPart3D> Sections => Parts.Where(p => p.Section != null);

    /// <summary>The share of a section's room its contents take: 0 empty, 1 full, over 1 more than it holds.</summary>
    public double UsedOf(int sectionId) => _used.GetValueOrDefault(sectionId);

    /// <summary>Whether no other section is joined to an end.</summary>
    public bool IsOpen(int id, string end) => !_joined.ContainsKey((id, end));

    /// <summary>Whether a part can stand on an end face <paramref name="along"/> of the way out from its middle: no section is joined there, or it is clear of it.</summary>
    public bool IsClear(int id, string end, double along)
        => !_joined.TryGetValue((id, end), out double radius) || Find(id)?.Section is { } shape && along * shape.EndRadius(end) >= radius - 1e-6;

    /// <summary>
    /// Whether another section can join an end: none is there, and no part stands where it would, the end of it
    /// <paramref name="radiusM"/> in radius. Without one said, nothing may stand there at all.
    /// </summary>
    public bool IsFree(int id, string end, double radiusM = double.PositiveInfinity)
        => IsOpen(id, end) && Find(id)?.Section is { } shape
           && Spec.Nodes.All(n => n.ParentId != id || n.Place != ShipHullPlace.Skin || n.ParentPoint != end || n.Along * shape.EndRadius(end) >= radiusM - 1e-6)
           && (!shape.IsRim(end) || IsRimFree(id, shape, end, double.IsFinite(radiusM) ? radiusM : 0));

    /// <summary>Whether no port or section on a disk's side stands within <paramref name="radiusM"/> of an end on its rim.</summary>
    bool IsRimFree(int id, SectionShape shape, string end, double radiusM)
    {
        var at = shape.Ends().First(e => e.Id == end).Position;
        return Parts.All(p => p.Node.ParentId != id || p.Node.Place != ShipHullPlace.Skin || p.Node.ParentPoint != SectionShape.Side || p.Section == null
                              || (shape.SkinPoint(SectionShape.Side, p.Node.Along, p.Node.AngleDeg).Position - at).Length >= radiusM + p.Section.WidestM / 2 - 1e-6);
    }

    /// <summary>Every end of a section another can join (<see cref="IsFree"/>).</summary>
    public IEnumerable<(HullPart3D Part, HullPoint End)> FreeEnds(double radiusM = double.PositiveInfinity)
        => Parts.SelectMany(p => p.Ends.Where(m => IsFree(p.Id, m.Id, radiusM)).Select(m => (p, m)));

    /// <summary>The parts nothing holds. A finished ship has one: the section the rest hang from.</summary>
    public IEnumerable<HullPart3D> Roots => Parts.Where(p => p.Node.ParentId == null);

    /// <summary>The section the ship hangs from: the loose part that holds the most. Null with no parts.</summary>
    public HullPart3D? Root => Roots.OrderByDescending(r => HullEdits.Subtree(Spec, r.Id).Count).ThenBy(r => r.Section != null ? 0 : 1).ThenBy(r => r.Id).FirstOrDefault();

    /// <summary>
    /// The assembly of <paramref name="spec"/>, or null with <paramref name="error"/> when the spec makes no sense: an unknown part or
    /// end, an end used twice, a component held by another, or parts that hold each other in a circle.
    /// </summary>
    public static HullAssembly? Build(ShipHullSpec spec, Func<string, ComponentDesign?> designOf, ModDataStore? data, out string? error)
    {
        error = null;
        var designs = new Dictionary<string, (ComponentDesign Design, Vec3d Size, SectionShape? Section, bool Inside)>(StringComparer.Ordinal);
        var nodes = new Dictionary<int, ShipHullNode>();
        foreach (var n in spec.Nodes ?? Array.Empty<ShipHullNode>())
        {
            if (n?.ComponentDesignId == null)
                error = "A part of the hull has no component design.";
            else if (!nodes.TryAdd(n.Id, n))
                error = $"Two parts of the hull have the number {n.Id}.";
            else if (!double.IsFinite(n.RollDeg) || !double.IsFinite(n.Along) || !double.IsFinite(n.AngleDeg)
                     || n.Loose is { } l && !new[] { l.X, l.Y, l.Z, l.ForeX, l.ForeY, l.ForeZ, l.UpX, l.UpY, l.UpZ }.All(double.IsFinite))
                error = $"Part {n.Id} of the hull is not at a finite place.";
            else if (!designs.ContainsKey(n.ComponentDesignId))
            {
                if (designOf(n.ComponentDesignId) is { } design)
                    designs[n.ComponentDesignId] = (design, HullParts.SizeOf(design, data), SectionShape.Of(design), HullParts.GoesInside(design, data));
                else
                    error = $"The hull has a part of design {n.ComponentDesignId}, which is not in the design.";
            }
            if (error != null)
                return null;
        }

        var joined = new Dictionary<(int, string), double>();
        foreach (var n in nodes.Values)
        {
            if (n.ParentId is not int parentId)
                continue;
            var own = designs[n.ComponentDesignId];
            if (!nodes.TryGetValue(parentId, out var parent))
                error = $"Part {n.Id} of the hull is held by part {parentId}, which is not there.";
            else if (designs[parent.ComponentDesignId] is var holder && holder.Section is not { } shape)
                error = $"{holder.Design.Name} is not a hull section, so it cannot hold {own.Design.Name}.";
            else
                switch (n.Place)
                {
                    case ShipHullPlace.End:
                        if (own.Section is { IsPort: true })
                            error = $"{own.Design.Name} stands on a hull section's skin, not on its end.";
                        else if (own.Section == null)
                            error = $"{own.Design.Name} goes {(own.Inside ? "inside a hull section" : "on a hull section's skin")}, not on its end as another section does.";
                        else if (shape.Ends().All(p => p.Id != n.ParentPoint))
                            error = $"{holder.Design.Name} has no end \"{n.ParentPoint}\".";
                        else if (own.Section.Ends().All(p => p.Id != n.Point))
                            error = $"{own.Design.Name} has no end \"{n.Point}\".";
                        else if (!SectionShape.CanJoin(shape, n.ParentPoint, own.Section, n.Point))
                            error = $"{own.Design.Name} and {holder.Design.Name} cannot be joined by a rim: put a hull port or section between them.";
                        else if (!joined.TryAdd((parentId, n.ParentPoint!), own.Section.EndRadius(n.Point)))
                            error = $"The {n.ParentPoint} end of {holder.Design.Name} is used twice.";
                        else if (!joined.TryAdd((n.Id, n.Point!), shape.EndRadius(n.ParentPoint)))
                            error = $"The {n.Point} end of {own.Design.Name} is used twice.";
                        break;
                    case ShipHullPlace.Inside:
                        if (!own.Inside)
                            error = $"{own.Design.Name} does not go inside a hull section.";
                        break;
                    case ShipHullPlace.Skin:
                        if (own.Inside)
                            error = $"{own.Design.Name} goes inside a hull section, not on its skin.";
                        else if (n.ParentPoint is not (SectionShape.Side or SectionShape.Fore or SectionShape.Aft)
                                 || own.Section is { IsPort: false } && n.ParentPoint != SectionShape.Side
                                 || n.ParentPoint != SectionShape.Side && shape.Ends().All(e => e.Id != n.ParentPoint) && shape.IsPort)
                            error = $"{own.Design.Name} cannot stand on \"{n.ParentPoint}\" of {holder.Design.Name}.";
                        else if (own.Section == null && n.Point != null && HullParts.Grips(own.Design, n.ParentPoint, data).All(g => g.Id != n.Point))
                            error = $"{own.Design.Name} cannot stand by its \"{n.Point}\".";
                        break;
                    default:
                        error = $"Part {n.Id} of the hull is held in no known way.";
                        break;
                }
            if (error != null)
                return null;
        }
        if (nodes.Values.FirstOrDefault(n => n.ParentId is int p && n.Place == ShipHullPlace.Skin && joined.TryGetValue((p, n.ParentPoint!), out double there)
                && n.Along * designs[nodes[p].ComponentDesignId].Section!.EndRadius(n.ParentPoint) < there - 1e-6) is { } covered)
        {
            error = $"{designs[covered.ComponentDesignId].Design.Name} stands on an end that another section is joined to.";
            return null;
        }

        var poses = new Dictionary<int, HullPose>();
        var fits = new Dictionary<int, HullFit>();
        var used = new Dictionary<int, double>();
        var children = nodes.Values.Where(n => n.ParentId != null).ToLookup(n => n.ParentId!.Value);
        var open = new Stack<ShipHullNode>(nodes.Values.Where(n => n.ParentId == null));
        foreach (var n in open)
            poses[n.Id] = HullPose.Of(n.Loose);
        while (open.Count > 0)
        {
            var parent = open.Pop();
            if (designs[parent.ComponentDesignId].Section is not { } shape)
                continue;
            var at = poses[parent.Id];
            var (berths, share) = HullInterior.Stow(shape, children[parent.Id].Where(n => n.Place == ShipHullPlace.Inside).Select(n => (n.Id, designs[n.ComponentDesignId].Design)), data);
            used[parent.Id] = share;
            foreach (var (id, berth) in berths)
            {
                poses[id] = at.Then(berth.Pose);
                fits[id] = berth.Fit;
            }
            foreach (var n in children[parent.Id].Where(n => n.Place != ShipHullPlace.Inside))
            {
                var own = designs[n.ComponentDesignId];
                if (n.Place == ShipHullPlace.End)
                    poses[n.Id] = HullPose.Joined(at, shape.Ends().First(p => p.Id == n.ParentPoint), own.Section!.Ends().First(p => p.Id == n.Point), n.RollDeg);
                else
                {
                    var (pose, fit) = OnSkin(shape, own.Design, n, data);
                    poses[n.Id] = at.Then(pose);
                    if (fit is { } f)
                        fits[n.Id] = f;
                }
                open.Push(n);
            }
        }
        if (poses.Count < nodes.Count)
        {
            error = "Parts of the hull hold each other in a circle.";
            return null;
        }
        // What is joined to a disk's rim goes on in under it.
        foreach (var n in nodes.Values.Where(n => n is { ParentId: not null, Place: ShipHullPlace.End }))
        {
            void Skirt(SectionShape disk, string? rim, int id, SectionShape tube, string? end)
            {
                if (!disk.IsRim(rim) || end is not (SectionShape.Fore or SectionShape.Aft))
                    return;
                double under = Math.Max(0.01, disk.SagUnder(SectionShape.Side, 0, tube.EndRadius(end)));
                var fit = fits.GetValueOrDefault(id);
                fits[id] = end == SectionShape.Fore ? fit with { ForeSkirtM = under } : fit with { SkirtM = under };
            }
            var (held, holder) = (designs[n.ComponentDesignId].Section!, designs[nodes[n.ParentId!.Value].ComponentDesignId].Section!);
            Skirt(holder, n.ParentPoint, n.Id, held, n.Point);
            Skirt(held, n.Point, n.ParentId.Value, holder, n.ParentPoint);
        }

        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        var parts = new List<HullPart3D>();
        foreach (var n in spec.Nodes!)
        {
            var (design, size, section, _) = designs[n.ComponentDesignId];
            HullFit? fit = fits.TryGetValue(n.Id, out var f) ? f : null;
            int k = copies.GetValueOrDefault(n.ComponentDesignId);
            copies[n.ComponentDesignId] = k + 1;
            parts.Add(new HullPart3D(n, ShipFactory.SlotId(k, design), design, poses[n.Id],
                fit is not { } own || own.Skirted ? size : own.CollarM > 0 ? SolarArrayModel.Of(design, own.CollarM)!.SizeM : new Vec3d(own.LengthM, own.WidthM, own.HeightM), fit, section));
        }
        return new HullAssembly(spec, parts, used, joined);
    }

    /// <summary>A component as it would stand on the skin of <paramref name="holder"/>, placed as <paramref name="node"/> says.</summary>
    internal static HullPart3D OnSkinOf(HullPart3D holder, ComponentDesign design, ShipHullNode node, ModDataStore? data)
    {
        var (pose, fit) = OnSkin(holder.Section!, design, node, data);
        var size = fit is { CollarM: > 0 } f ? SolarArrayModel.Of(design, f.CollarM)!.SizeM : HullParts.SizeOf(design, data);
        return new HullPart3D(node, "", design, holder.Pose.Then(pose), size, fit, SectionShape.Of(design));
    }

    /// <summary>Where a part on a section's skin stands in the section's own frame, and its fit when it is a solar collar or a port.</summary>
    static (HullPose Pose, HullFit? Fit) OnSkin(SectionShape holder, ComponentDesign design, ShipHullNode n, ModDataStore? data)
    {
        string face = n.ParentPoint!;
        var place = holder.SkinPoint(face, n.Along, n.AngleDeg);
        var shape = SectionShape.Of(design);
        double station = Math.Clamp(n.Along, -1, 1) * holder.HalfLengthM;
        if (shape is { IsPort: true })
        {
            double tube = shape.WidestM / 2;
            if (face == SectionShape.Side)
            {
                // The whole of its foot on the section, when it is not wider than the section is long.
                double reach = Math.Max(0, holder.HalfLengthM - tube), along = Math.Clamp(station, -reach, reach) / holder.HalfLengthM;
                var foot = holder.SkinPoint(face, along, n.AngleDeg);
                // Straight out from a disk, wherever on its rounded rim.
                if (holder.Atb.Shape == HullSectionAtb.Disk)
                    foot = foot with { Normal = SectionShape.Out(n.AngleDeg), Up = Vec3d.Fore };
                return (HullPose.Joined(HullPose.Identity, foot, shape.Foot, n.RollDeg), new HullFit(0, 0, 0, SkirtM: Math.Max(0.01, holder.SagUnder(face, along, tube))));
            }
            // Its top turned out from the middle of the face, so a ring of them is the same all round.
            if (n.Along > 0)
                place = place with { Up = holder.Frame(face == SectionShape.Fore ? holder.HalfLengthM : -holder.HalfLengthM).Turn(SectionShape.Out(n.AngleDeg)) };
            return (HullPose.Joined(HullPose.Identity, place, shape.Foot, n.RollDeg), new HullFit(0, 0, 0, SkirtM: 0.01));
        }
        if (shape is { } own)
        {
            // Strapped to the side, alongside: its top turned out, so a ring of them is the same all round.
            var outward = SectionShape.Out(n.AngleDeg);
            double off = holder.WidestM / 2 + own.WidestM / 2;
            return (holder.Frame(station).Then(new HullPose(outward * off, Vec3d.Fore, HullPose.Rotate(outward, Vec3d.Fore, n.RollDeg))), null);
        }
        if (face == SectionShape.Side && HullParts.IsCollar(design))
        {
            // The whole of it on the section, when it is not wider than the section is long.
            double reach = Math.Max(0, holder.HalfLengthM - SolarArrayModel.Of(design)!.HubLengthM / 2), x = Math.Clamp(station, -reach, reach);
            return (holder.Frame(x).Then(new HullPose(Vec3d.Zero, Vec3d.Fore, HullPose.Rotate(new Vec3d(0, 0, 1), Vec3d.Fore, n.AngleDeg + n.RollDeg))),
                new HullFit(0, 0, 0, CollarM: 2 * holder.RadiusAt(x)));
        }
        var grips = HullParts.Grips(design, face, data);
        return (HullPose.Joined(HullPose.Identity, place, grips.FirstOrDefault(g => g.Id == n.Point) ?? grips[0], n.RollDeg), null);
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

    /// <summary>The assembly of a design built from hull sections; null for any other design, and for one whose hull does not fit its parts list.</summary>
    public static HullAssembly? Of(ShipDesign design, ModDataStore? data)
        => design.Hull == null ? null : Build(design.Hull, design.Components, data, out _);

    /// <summary>What keeps it from being built. Empty when it is one ship.</summary>
    public List<string> Problems()
    {
        var problems = new List<string>();
        if (Parts.Count == 0)
            return problems;
        if (!Sections.Any())
        {
            problems.Add("It has no hull section yet.");
            return problems;
        }
        int loose = Parts.Count - HullEdits.Subtree(Spec, Root!.Id).Count;
        if (loose > 0)
            problems.Add(loose == 1 ? "One part is not attached to the ship." : $"{loose} parts are not attached to the ship.");
        foreach (var s in Sections.Where(s => UsedOf(s.Id) > 1 + 1e-9))
            problems.Add($"{s.Design.Name} is overfull: its contents need {UsedOf(s.Id):0%} of its room.");
        return problems;
    }

    /// <summary>What looks wrong but does not stop it: parts that run into each other, and thrusters that do not point aft.</summary>
    public List<string> Warnings()
    {
        var warnings = new List<string>();
        foreach (var (a, b) in Overlaps().Take(5))
            warnings.Add($"{a.Design.Name} and {b.Design.Name} run into each other.");
        int askew = Parts.Count(p => HullParts.IsThruster(p.Design) && p.Pose.Fore.X < 0.99);
        if (askew > 0)
            warnings.Add(askew == 1 ? "One thruster does not point aft." : $"{askew} thrusters do not point aft.");
        return warnings;
    }

    /// <summary>Pairs of parts that run into each other. A part and the one that holds it are left out, and so is what is stowed inside.</summary>
    public IEnumerable<(HullPart3D A, HullPart3D B)> Overlaps()
    {
        var outer = Parts.Where(p => !p.Inside).ToList();
        for (int i = 0; i < outer.Count; i++)
            for (int j = i + 1; j < outer.Count; j++)
                if (outer[i].Node.ParentId != outer[j].Id && outer[j].Node.ParentId != outer[i].Id && Overlap(outer[i], outer[j]))
                    yield return (outer[i], outer[j]);
    }

    /// <summary>Whether two parts run into each other: any body of the one with any of the other, each in its own pose. Two ends that meet do not, as where a ring closes.</summary>
    public static bool Overlap(HullPart3D a, HullPart3D b) => !Meet(a, b)
        && (b.Pose.Position - a.Pose.Position).Length < (a.SizeM.Length + b.SizeM.Length) / 2 && BodiesOf(a).Any(x => BodiesOf(b).Any(y => Overlap(x, y)));

    /// <summary>Whether an end of one section meets an end of the other, face to face, with nothing holding them together.</summary>
    static bool Meet(HullPart3D a, HullPart3D b)
        => a.Ends.Any(e => b.Ends.Any(o => (a.Pose.Place(e.Position) - b.Pose.Place(o.Position)).Length < 0.02 * (a.Section!.WidestM + b.Section!.WidestM)
                                          && a.Pose.Turn(e.Normal).Dot(b.Pose.Turn(o.Normal)) < -0.99));

    /// <summary>A box, a round body lying along its own length, or a ball.</summary>
    readonly record struct Solid(HullPose Pose, Vec3d SizeM, bool Round, bool Ball = false)
    {
        /// <summary>How far it reaches from its middle along a unit vector.</summary>
        public double Reach(Vec3d n)
        {
            if (Ball)
                return SizeM.Y / 2;
            double along = Math.Abs(Pose.Fore.Dot(n));
            return along * SizeM.X / 2 + (Round ? Math.Sqrt(Math.Max(0, 1 - along * along)) * Math.Max(SizeM.Y, SizeM.Z) / 2
                : Math.Abs(Pose.Port.Dot(n)) * SizeM.Y / 2 + Math.Abs(Pose.Up.Dot(n)) * SizeM.Z / 2);
        }
    }

    /// <summary>How many straight lengths a bend is taken as.</summary>
    const int BendBodies = 6;

    /// <summary>A part's body, or a solar array's or a bend's several, in the ship's frame.</summary>
    static IReadOnlyList<Solid> BodiesOf(HullPart3D part)
        => part.Section is { IsBent: true } bend
            ? Enumerable.Range(0, BendBodies).Select(i => new Solid(part.Pose.Then(bend.Frame(((i + 0.5) / BendBodies - 0.5) * bend.Atb.LengthM)),
                new Vec3d(bend.Atb.LengthM / BendBodies, bend.WidestM, bend.WidestM), true)).ToList()
        : SolarArrayModel.Of(part.Design, part.Fit?.CollarM ?? 0) is not { } array
            ? new[] { new Solid(part.Pose, part.SizeM, part.Section != null || HullParts.IsThruster(part.Design), part.Section?.Atb.Shape == HullSectionAtb.Sphere) }
            : array.Boxes().Select(b => new Solid(part.Pose.Then(b.Pose), b.SizeM, false)).ToList();

    /// <summary>Whether two bodies run into each other (separating axes).</summary>
    static bool Overlap(Solid a, Solid b)
    {
        var between = b.Pose.Position - a.Pose.Position;
        double slack = TouchShare * Math.Min(Math.Min(a.SizeM.X, Math.Min(a.SizeM.Y, a.SizeM.Z)), Math.Min(b.SizeM.X, Math.Min(b.SizeM.Y, b.SizeM.Z)));
        static Vec3d[] Axes(Solid s) => s.Ball ? Array.Empty<Vec3d>() : s.Round ? new[] { s.Pose.Fore } : new[] { s.Pose.Fore, s.Pose.Port, s.Pose.Up };
        var own = Axes(a);
        var other = Axes(b);
        // A round body has no sides of its own: the way straight out from it to the other's middle stands for them.
        var outward = new[] { a, b }.Where(s => s.Round).Select(s => s.Ball ? between : between - s.Pose.Fore * between.Dot(s.Pose.Fore));
        foreach (var axis in own.Concat(other).Concat(own.SelectMany(u => other.Select(v => HullPose.Cross(u, v)))).Concat(outward))
        {
            var n = axis.Normalized();
            if (n.Length > 0.5 && Math.Abs(between.Dot(n)) > a.Reach(n) + b.Reach(n) - slack)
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
    /// The ship's plan-view layout read off the assembly: each part's box from above and its height, its exact pose and size
    /// (<see cref="SlotPlacement.Pose"/>, <see cref="SlotPlacement.Fit"/>), and the armour wrapped round the hull sections, with what stands on
    /// their skin outside it. The middle of the ship is the layout's origin.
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
                Fit = p.Fit,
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
        // Seen from above a turret on the ship's back is within the outline, so what stands outside is told by how it is held.
        var outside = Parts.Where(p => p.Section == null && !p.Inside && Sections.Any()).Select(p => p.SlotId).ToHashSet(StringComparer.Ordinal);
        var wrapped = ShipDesignLayout.Recontour(layout, inputs.Select(i => i with { MountKind = outside.Contains(i.SlotId) ? LayoutMountKind.External : LayoutMountKind.Internal }).ToList(),
            style, ShipDesignLayout.HullFor(design, style));
        return wrapped with { Slots = wrapped.Slots.Select(s => s with { Side = outside.Contains(s.SlotId) ? SlotSide.Outside : SlotSide.Inside }).ToList() };
    }
}

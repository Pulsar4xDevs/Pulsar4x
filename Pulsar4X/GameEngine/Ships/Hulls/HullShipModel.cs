using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// A ship or station built from hull sections as the views draw it: every part's own solids where the player put it. The sections are its
/// hull, so the shape the player built is what is seen, in the designer and on the map.
/// </summary>
public static class HullShipModel
{
    // A part's solids at its own size, in its own frame, once per design.
    static readonly ConditionalWeakTable<ComponentDesign, IReadOnlyList<ReplaySolid3D>> Cache = new();

    /// <summary>The part's solids at its own size and in its own frame, its middle at the origin.</summary>
    public static IReadOnlyList<ReplaySolid3D> SolidsOf(ComponentDesign design, ModDataStore data)
        => Cache.GetValue(design, d => ModelledSolids(d)?.Select(s => new ReplaySolid3D(s, 0, 1, null, false)).ToList()
            ?? ShipSceneBuilder.PartVolumes(d, data).Where(v => v.Solid != null)
                .Select(v => new ReplaySolid3D(v.Solid!, v.SpanFrom, v.SpanTo, v.MaterialKey, false)).ToList());

    /// <summary>The same as it is built to its place (<see cref="HullPart3D.Fit"/>).</summary>
    public static IReadOnlyList<ReplaySolid3D> SolidsOf(ComponentDesign design, HullFit? fit, ModDataStore data)
    {
        if (fit is not { } f)
            return SolidsOf(design, data);
        if (f.CollarM > 0)
            return SolarArrayModel.Of(design, f.CollarM)!.ViewSolids().Select(s => new ReplaySolid3D(s, 0, 1, null, false)).ToList();
        if (f.Skirted)
            return HullSectionModels.Of(design, f.SkirtM, f.ForeSkirtM).Select(s => new ReplaySolid3D(s, 0, 1, null, false)).ToList();
        var own = HullParts.SizeOf(design, data);
        return SolidsOf(design, data).Select(s => s with { Solid = f.Apply(s.Solid, own) }).ToList();
    }

    /// <summary>The solids of a part with a model of its own instead of its zones' solids, a hull section or a solar array; null for any other. Made afresh each time.</summary>
    static List<ZoneSolid3D>? ModelledSolids(ComponentDesign design)
        => HullParts.IsSection(design) ? HullSectionModels.Of(design) : SolarArrayModel.Of(design)?.ViewSolids();

    /// <summary>A hull section or solar array alone, for the Component Designer's 3D view, whose design is still changing; null for any other part.</summary>
    public static ReplayModel3D? Alone(ComponentDesign design, string name, ModDataStore data)
    {
        if (ModelledSolids(design) is not { Count: > 0 } solids)
            return null;
        var size = HullParts.SizeOf(design, data);
        var module = Module("preview", design, HullPose.Identity, size, solids.Select(s => new ReplaySolid3D(s, 0, 1, null, false)).ToList(), null);
        return new ReplayModel3D(new List<Vec3d>(), new List<ReplayPlate3D>(), new List<ReplayModule3D> { module with { Name = name } }, size.X, size.Y, size.Z);
    }

    /// <summary>One part as a module of the X-ray renderer's model, standing at <paramref name="pose"/>, in the colour of <paramref name="category"/> (null: its own).</summary>
    public static ReplayModule3D Module(string slotId, ComponentDesign design, HullPose pose, Vec3d sizeM, HullFit? fit, ModDataStore data, string? category = null)
        => Module(slotId, design, pose, sizeM, SolidsOf(design, fit, data), category);

    static ReplayModule3D Module(string slotId, ComponentDesign design, HullPose pose, Vec3d sizeM, IReadOnlyList<ReplaySolid3D> own, string? category)
    {
        var solids = own.Select(s => s with { Solid = pose.Apply(s.Solid) }).ToList();
        var half = new HullPart3D(new ShipHullNode(0, design.UniqueID), slotId, design, pose, sizeM, null, null).HalfBox;
        return new ReplayModule3D(slotId, design.Name, category ?? (HullParts.IsSection(design) ? "HullSection" : DesignModel3D.CategoryOf(DamageRoles.Of(design))), pose.Position - half, pose.Position + half, 1) { Solids = solids };
    }

    /// <summary>The whole assembly as a model with no hull, in the assembly's own frame.</summary>
    public static ReplayModel3D Of(HullAssembly assembly, ModDataStore data)
    {
        var (min, max) = assembly.Bounds();
        return new ReplayModel3D(new List<Vec3d>(), new List<ReplayPlate3D>(),
            assembly.Parts.Select(p => Module(p.SlotId, p.Design, p.Pose, p.SizeM, p.Fit, data)).ToList(), max.X - min.X, max.Y - min.Y, max.Z - min.Z);
    }

    /// <summary>The map's model of a design whose layout was read off its hull; null for any other design.</summary>
    public static ShipMapModel? MapModel(ShipDesign design, ShipLayout layout, ModDataStore data)
    {
        if (layout.Slots.Count == 0 || layout.Slots.Any(s => s.Pose == null))
            return null;
        var solids = new List<(ZoneSolid3D, ExternalPartKind)>();
        var modules = new List<ReplayModule3D>();
        var figures = new List<(List<SolidMeshes.SolidTri>, HashSet<ZoneSolid3D>, ExternalPartKind)>();
        foreach (var slot in layout.Slots)
        {
            if (design.Components.FirstOrDefault(c => c.design.UniqueID == slot.ComponentDesignId).design is not { } part)
                continue;
            var module = Module(slot.SlotId, part, HullPose.Of(slot.Pose), HullParts.SizeOf(part, data), slot.Fit, data);
            modules.Add(module);
            // Stowed inside a section, it is not seen.
            if (slot.Fit is { Stowed: true })
                continue;
            var kind = KindOf(part, design.IsUnarmoured);
            // The map draws the outside: a part's first solids are its walls, and one inside another is dropped by the mesher.
            // A solar array's hub is bare structure: only its panels wear cells.
            bool array = SolarArrayModel.Of(part) != null;
            var figure = new List<SolidMeshes.SolidTri>();
            var rest = ShipMapModels.Figured(module.Solids!, kind, figure);
            if (figure.Count > 0)
                figures.Add((figure, module.Solids!.Except(rest).Select(s => s.Solid).ToHashSet(), kind));
            solids.AddRange(module.Solids!.Select(s => (s.Solid, array && s.Solid.Form == SolidForm.Cylinder ? ExternalPartKind.Truss : kind)));
        }
        if (solids.Count == 0)
            return null;
        // A zone split between materials is the same solid more than once.
        solids = solids.Distinct().ToList();
        var (r, g, b) = ShipMapModels.HullColourOf(design);
        var model = new ReplayModel3D(new List<Vec3d>(), new List<ReplayPlate3D>(), modules, 0, 0, 0);
        return new ShipMapModel(ShipMapModels.MeshOf(solids, true), ShipMapModels.MeshOf(solids, false, figures), r, g, b)
        {
            Nozzles = EngineNozzles.Of(model),
            ShuttleBays = CargoShuttles.BaysOf(design),
            DockingPoints = CargoShuttles.DockingPointsOf(design, ShipSceneBuilder.BuildForDesign(design, data)!, data),
        };
    }

    /// <summary>The sections wear the hull's colour, the ship's livery with it; armoured, so do the parts a hull would hide.</summary>
    static ExternalPartKind KindOf(ComponentDesign part, bool unarmoured)
    {
        if (HullParts.IsSection(part))
            return (ExternalPartKind)ShipMapModel.Hull;
        var category = ShipDesignLayout.CategoryOf(part);
        if (!unarmoured && ShipExternalParts.KindOf(category) == ExternalPartKind.Other)
            return (ExternalPartKind)ShipMapModel.Hull;
        return part.HasAttribute<CargoTransferAtb>() ? ExternalPartKind.Cargo : ShipMapModels.BareKindOf(category);
    }
}

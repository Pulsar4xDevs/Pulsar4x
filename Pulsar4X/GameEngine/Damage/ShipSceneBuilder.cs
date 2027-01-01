using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;
using ShapeMaterial = Pulsar4X.Ships.Shapes.MaterialProfile;

namespace Pulsar4X.Damage;

/// <summary>
/// Builds the <see cref="ShipScene"/> a damage engine works on from a ship's design, its <see cref="ShipLayout"/> and its live
/// components. Ship frame: +X nose, +Y port, -Y starboard, Z out of the plan.
/// <para>One top-down slice, <see cref="ShipLayout.SliceDepthM"/> (PI x D / 4) deep. Each live component sits on its layout
/// placement, cut into the zones of its <see cref="ComponentShapeSpec"/>: each zone with structure is a block of its resources'
/// blended material (<see cref="MaterialTable"/>, <see cref="CompositeMaterialBuilder"/>) carrying its share of the component's
/// mass, and a tank or hold's contents zone is a separate block of what the ship stores there (its share by capacity); a
/// bipropellant's fuel and oxidiser are two blocks there (<see cref="StoredGoods"/>).
/// The armour is a ring of plates lining the inside of the contoured armour outline (<see cref="ShipLayout.ArmorOutlineM"/>,
/// see <see cref="HullContour"/>), as thick as the design's armour: one plate per straight edge, and a 45-degree edge cut into
/// short pieces so their boxes stay close to it. A plate's mass is its own length of armour, so the ring weighs what the outline does.</para>
/// <para>Beside the slice: one <see cref="SceneModule"/> per live slot (<see cref="ShipScene.Modules"/>: name, role, mass, volume,
/// crew, mount) and the hull body (<see cref="ShipScene.Hull"/>); the 3D plates carry their armour id and zone, and each block's
/// 3D volume its zone's solid (<see cref="ZoneSolids"/>: the zone's form, its footprint as laid out, its height by the fit rule).
/// Each part keeps its own shape (job component-shapes): the layout gives it its own length and width
/// (<see cref="ShipDesignLayout.OwnSizeOf"/>) and its deck height (<see cref="SlotPlacement.ZM"/>), so its solids stand in its own
/// proportions, hold its design volume and are never squashed or stretched; the hull's stations rise round the parts.</para>
/// <para>Deterministic: blocks in slot id order (ordinal), zones in shape order, then the plates. The hash covers the
/// structure only: layout, slot ids, structural blocks, armour and the structural and armour materials. Component health and
/// what the tanks and holds hold right now (their contents blocks, mass and blended material) are left out, so burning fuel
/// or moving cargo does not invalidate a saved engine blob; the scene itself still carries the live contents.</para>
/// </summary>
public static class ShipSceneBuilder
{
    public const string PlanSliceId = "plan";

    /// <summary>Slot id prefix of the armour plates: "armor.&lt;edge&gt;" or "armor.&lt;edge&gt;.&lt;piece&gt;". Pulsar does not map them to components.</summary>
    public const string ArmorPrefix = "armor.";

    /// <summary>The design id of the structural supports' modules (<see cref="ShipSupports"/>): they are no component.</summary>
    public const string SupportDesignId = "structural-support";

    /// <summary>A slanted outline edge is cut into pieces no longer than this, metres...</summary>
    public const double SlantPieceM = 0.5;

    /// <summary>...and into no more than this many.</summary>
    public const int MaxSlantPieces = 8;

    /// <summary>Smallest cell hint, metres.</summary>
    const double MinSideM = 0.1;

    public static ShipScene Build(Entity ship)
    {
        // A colony's scene is ColonySceneBuilder's side cut, not this.
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info) || info.Design == null)
            throw new ArgumentException("The entity is not a ship with a design.", nameof(ship));
        var design = info.Design;
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The ship has no components to build a damage scene from.", nameof(ship));
        var data = ship.Manager?.Game?.StartingGameData ?? new ModDataStore();
        ship.TryGetDataBlob<CargoStorageDB>(out var cargo);

        var layout = LayoutFor(design, instances, data);
        return Build(design, layout, slot => instances.BySlot.TryGetValue(slot, out var instance) ? instance.Design : null, data, cargo);
    }

    /// <summary>
    /// The scene of a design as drawn up, before any ship is built: every part the design's layout places, at full health, with
    /// empty stores. For views of a design (the ship designer's 3D view); a ship's own hits use <see cref="Build(Entity)"/>.
    /// Null when the design has no layout.
    /// </summary>
    public static ShipScene? BuildForDesign(ShipDesign design, ModDataStore data)
    {
        var layout = design.GetOrCreateLayout(data);
        if (layout == null)
            return null;
        var parts = new Dictionary<string, ComponentDesign>(StringComparer.Ordinal);
        foreach (var slot in ShipDesignLayout.SlotInputs(design, data))
            parts[slot.SlotId] = design.Components.First(c => c.design.UniqueID == slot.ComponentDesignId).design;
        return Build(design, layout, slot => parts.TryGetValue(slot, out var part) ? part : null, data, null);
    }

    /// <summary>
    /// The 3D solids of one part alone, as a ship's scene builds them, centred on the origin at a <paramref name="lengthM"/> ×
    /// <paramref name="widthM"/> footprint, unturned, with no hull to cap it and nothing stored; its Round spheres true balls
    /// (<see cref="RoundBalls"/>). For the Component Designer's 3D view.
    /// </summary>
    public static List<ModuleVolume3D> BuildForComponent(ComponentDesign component, ComponentShapeSpec shape, double lengthM, double widthM, ModDataStore data)
    {
        var placement = new SlotPlacement { SlotId = "preview", ComponentDesignId = component.UniqueID, RectM = new RectM(0, 0, lengthM, widthM) };
        // A cap well above the part's own size: nothing is cut down (the slice depth is πD/4).
        double cap = 4 * Math.Max(Math.Max(lengthM, widthM), Math.Cbrt(Math.Max(0, component.VolumePerUnit)));
        var volumes = new List<ModuleVolume3D>();
        AddComponent(new List<SceneBlock>(), new HashSet<SceneBlock>(ReferenceEqualityComparer.Instance), volumes,
            new HashSet<ModuleVolume3D>(ReferenceEqualityComparer.Instance), new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal),
            new MaterialTable(data), data, null, placement, component, shape, Math.PI * cap / 4);
        RoundBalls(volumes, new HashSet<ModuleVolume3D>(ReferenceEqualityComparer.Instance),
            new Dictionary<string, ComponentDesign> { [placement.SlotId] = component }, data);
        return volumes;
    }

    /// <summary>
    /// The 3D solids of one part at its own size, centred on the origin and unturned, empty: as a ship's scene builds them, for the views of a
    /// ship built from hull sections (<see cref="Pulsar4X.Ships.Hulls.HullShipModel"/>).
    /// </summary>
    internal static List<ModuleVolume3D> PartVolumes(ComponentDesign component, ModDataStore data)
    {
        var (lengthM, widthM, heightM) = ShipDesignLayout.OwnSizeOf(component, data);
        var placement = new SlotPlacement { SlotId = "part", ComponentDesignId = component.UniqueID, RectM = new RectM(0, 0, lengthM, widthM), HeightM = heightM };
        var volumes = new List<ModuleVolume3D>();
        AddComponent(new List<SceneBlock>(), new HashSet<SceneBlock>(ReferenceEqualityComparer.Instance), volumes,
            new HashSet<ModuleVolume3D>(ReferenceEqualityComparer.Instance), new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal),
            new MaterialTable(data), data, null, placement, component, ShipDesignLayout.ShapeOf(component, data), Math.PI / 4 * heightM, double.PositiveInfinity);
        RoundBalls(volumes, new HashSet<ModuleVolume3D>(ReferenceEqualityComparer.Instance),
            new Dictionary<string, ComponentDesign> { [placement.SlotId] = component }, data);
        return volumes;
    }

    /// <summary>The scene of <paramref name="design"/> laid out as <paramref name="layout"/>, each slot holding the part <paramref name="partOf"/> gives (null: lost).</summary>
    static ShipScene Build(ShipDesign design, ShipLayout layout, Func<string, ComponentDesign?> partOf, ModDataStore data, CargoStorageDB? cargo)
    {
        var table = new MaterialTable(data);
        var materials = new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal);
        var blocks = new List<SceneBlock>();
        // Contents blocks: in the scene, not in the hash.
        var stored = new HashSet<SceneBlock>(ReferenceEqualityComparer.Instance);
        // Each component block in 3D (its zone's solid), in block order; the contents blocks' are left out of the hash too.
        var volumes = new List<ModuleVolume3D>();
        var storedVolumes = new HashSet<ModuleVolume3D>(ReferenceEqualityComparer.Instance);
        var placed = new List<RectM>();
        var live = new List<(string SlotId, ComponentDesign Design)>();
        double depth = layout.SliceDepthM;

        foreach (var placement in layout.Slots)
        {
            var part = partOf(placement.SlotId);
            if (part == null || part.UniqueID != placement.ComponentDesignId)
                continue; // lost or swapped since the layout was made
            placed.Add(placement.RectM);
            live.Add((placement.SlotId, part));
            // Each part at its own shape (job component-shapes): as laid out, its solids in its own proportions, holding its design
            // volume; no hull cap squashes it.
            AddComponent(blocks, stored, volumes, storedVolumes, materials, table, data, cargo, placement, part,
                ShipDesignLayout.ShapeOf(part, data), depth, double.PositiveInfinity);
        }

        var outline = layout.ArmorOutlineM;
        // Between a part and the armour: the bulkhead gap and the armour standoff (armour-standoff-1219).
        double gap = ShipDesignLayout.StyleFor(design).ArmorClearanceM;
        // On a ship built from hull sections every part stands exactly as it was put (SlotPlacement.Pose): nothing below may reshape or move one.
        bool posed = layout.Slots.Any(s => s.Pose != null);
        // Bay doors through the armour (job bay-doors-1218): the doors that lie against it, by the rule the layout and the designer use.
        var doors = posed ? new List<BayDoorSpan>() : BayDoorSpans.Of(layout, live.Select(l => ShipDesignLayout.SlotInput(l.SlotId, l.Design, data)).ToList(), gap);
        var (armorType, thicknessMm) = design.Armor;
        double t = armorType != null ? Math.Max(0, thicknessMm) / 1000.0 : 0;
        MaterialProfile? armor = null;
        if (t > 0)
        {
            armor = DamageMaterials.ForArmor(armorType!, table);
            materials[armor.Key] = armor;
            AddArmor(blocks, outline, t, depth, armor, doors);
        }

        // The structural supports (ShipSupports): in the plan, a strip along each side of the gap a support spans (two of its four
        // struts seen from above; across the ship for a radial one); in 3D, its four struts as cylinders along the ship, or across it
        // (SupportVolumes, once the parts' solids are placed).
        var supports = ShipSupports.Of(design, layout, design.LayoutFaction?.Data, data);
        MaterialProfile? support = null;
        if (supports.Count > 0)
        {
            // The material's resource, as a component of it would be (armour keys are the plates'); the default material without a PartMat.
            var supportMaterial = ShipSupports.MaterialOf(design, design.LayoutFaction?.Data)!;
            support = DamageMaterials.FromShape(MaterialTable.PartMatIdOf(data, supportMaterial.ResourceID) != null
                ? table.ProfileOf(supportMaterial.ResourceID)
                : table.PartMatProfile(MaterialKeys.DefaultMaterialId));
            materials[support.Key] = support;
            foreach (var s in supports)
            {
                var r = s.PlanRect;
                double spread = s.Radial ? r.Length : r.Width;
                double d = Math.Min(s.StrutDiameterM, spread / 2);
                double offset = Math.Max(0, spread / 2 - d / 2);
                foreach (int side in new[] { 1, -1 })
                {
                    var strip = s.Radial
                        ? new Rect2d(r.Centre.X + side * offset - d / 2, r.MinY, d, r.Width)
                        : new Rect2d(r.MinX, r.Centre.Y + side * offset - d / 2, r.Length, d);
                    blocks.Add(new SceneBlock(s.Id, BlockShape.Rectangle, strip, support.Key, BondKind.Welded, BlockContents.Structure, s.MassKg / 2));
                }
            }
        }

        var outlineM = outline.Vertices.Select(v => new Vec2d(v.X, v.Y)).ToList();
        double hx = outlineM.Max(v => Math.Abs(v.X)), hy = outlineM.Max(v => Math.Abs(v.Y));
        // The slice size comes from structure only (a contents block lies inside its component's placement), so the
        // fill of a tank never changes it.
        foreach (var b in blocks.Where(b => !stored.Contains(b)))
        {
            hx = Math.Max(hx, Math.Max(Math.Abs(b.BoundsM.X), Math.Abs(b.BoundsM.MaxX)));
            hy = Math.Max(hy, Math.Max(Math.Abs(b.BoundsM.Y), Math.Abs(b.BoundsM.MaxY)));
        }
        foreach (var r in placed)
        {
            hx = Math.Max(hx, Math.Max(Math.Abs(r.MinX), Math.Abs(r.MaxX)));
            hy = Math.Max(hy, Math.Max(Math.Abs(r.MinY), Math.Abs(r.MaxY)));
        }
        var slice = new SceneSlice(PlanSliceId, 2 * hx, 2 * hy, depth, outlineM, blocks);
        var materialList = materials.Values.ToList();
        var modules = Modules(live, data);
        foreach (var s in supports.OrderBy(s => s.Id, StringComparer.Ordinal))
            modules.Add(new SceneModule(s.Id, SupportDesignId, "Support " + s.Id.Substring(ShipSupports.SlotPrefix.Length), ModuleRole.Structure,
                s.MassKg, s.StrutAreaM2 * s.LengthM * ShipSupports.StrutsPerSupport, 0, ModuleMount.Internal, Array.Empty<ModuleRole>()));
        var liveSlots = live.Select(l => l.SlotId).ToHashSet(StringComparer.Ordinal);
        double margin = t + gap;
        var tops = Tops(layout, liveSlots, margin);
        // A station at each end of each open door, so the views' skin can leave its span out.
        tops.AddRange(doors.Select(d => (d.MinX, d.MaxX, 0.0)));
        // Stations at each hold's ends too, so its box's widening (BoxWidths) runs its whole length.
        foreach (var d in doors.Where(d => d.Kind == BayDoorKind.CargoRamp).Select(d => d.SlotId).Distinct(StringComparer.Ordinal))
            if (layout.Find(d) is { } held)
                tops.Add((held.RectM.MinX, held.RectM.MaxX, 0.0));
        // Hull moulding 1219: the style's section (oval, chamfered or blocky) for the 3D hull and everything fitted inside it.
        var style = ShipDesignLayout.StyleFor(design);
        var lozenges = Lozenges(layout, doors, volumes, outlineM, depth, tops, margin, style.CrossSection, style.CornerRounding);
        var plan = HullOf(outlineM, depth, tops) with { Section = style.CrossSection, SectionCorner = style.CornerRounding };
        var hull = BoxWidths(plan, layout, lozenges, margin);
        var liveParts = live.ToDictionary(l => l.SlotId, l => l.Design, StringComparer.Ordinal);
        if (!posed)
            RoundBalls(volumes, storedVolumes, liveParts, data);
        ShapeBays(volumes, storedVolumes, lozenges, doors);
        var insideSlots = layout.Slots.Where(s => liveSlots.Contains(s.SlotId) && s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
        var doorParts = doors.Select(d => layout.Find(d.SlotId)).Where(slot => slot != null).Select(slot => (slot!.RectM.MinX, slot.RectM.MaxX)).ToList();
        var cache = ShipSceneCache.For(layout);
        hull = cache.ShapedHull(hull, plan, layout, liveSlots, volumes, insideSlots, margin, doorParts);
        hull = hull with { Openings = Openings(doors, lozenges, margin) };
        var sunk = live.Where(l => ShipDesignLayout.SlotInput(l.SlotId, l.Design, data) is { DorsalMount: true, Scanner: false }).Select(l => l.SlotId).ToHashSet(StringComparer.Ordinal);
        HangSpinePanels(volumes, layout, hull, style.ApplyTo(LayoutSettings.Default).ExternalStandoffM, sunk);
        // Item 47 R5: after a dorsal Command Room is lifted onto the hull, wrap its internal block.
        hull = WrapBridgeInternals(hull, layout, volumes, margin);
        if (!posed)
            AddWarpRings(volumes, storedVolumes, hull, liveParts, layout.Slots.Where(s => s.Side == SlotSide.Outside).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal));
        if (support != null)
            volumes.AddRange(SupportVolumes(supports, volumes, depth, support.Key));
        var geometry = Geometry3D(slice, volumes, armor, t, doors);
        string hash = cache.Hash(design.UniqueID, design.DesignVersion, slice, materialList, stored, modules, hull, geometry, storedVolumes,
            () => Hash(design, layout, slice, materialList, stored, modules, hull, geometry, storedVolumes));
        return new ShipScene(design.UniqueID, layout.LayoutVersion, hash, materialList, new[] { slice },
            Math.Max(MinSideM, depth / 8), geometry)
        {
            Modules = modules,
            Hull = hull,
            MaterialLibrary = DamageMaterials.Library(data),
        };
    }

    /// <summary>
    /// One <see cref="SceneModule"/> per live slot, ordinal slot id order: the design's name ("#n" added, in slot order, when the
    /// ship carries the design more than once), its role (<see cref="DamageRoles"/>), mass, volume, crew and mount.
    /// </summary>
    internal static List<SceneModule> Modules(List<(string SlotId, ComponentDesign Design)> live, ModDataStore data)
    {
        var sorted = live.OrderBy(m => m.SlotId, StringComparer.Ordinal).ToList();
        var copies = sorted.GroupBy(m => m.Design.UniqueID).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<string, int>();
        var modules = new List<SceneModule>(sorted.Count);
        foreach (var (slotId, component) in sorted)
        {
            string name = string.IsNullOrEmpty(component.Name) ? component.UniqueID : component.Name;
            if (copies[component.UniqueID] > 1)
            {
                int n = seen.GetValueOrDefault(component.UniqueID) + 1;
                seen[component.UniqueID] = n;
                name += " #" + n.ToString(CultureInfo.InvariantCulture);
            }
            var roles = DamageRoles.All(component);
            modules.Add(new SceneModule(slotId, component.UniqueID, name, roles.Count > 0 ? roles[0] : ModuleRole.Other,
                Math.Max(0, component.MassPerUnit), Math.Max(0, component.VolumePerUnit), Math.Max(0, component.CrewReq),
                DamageRoles.MountOf(component, data), roles.Skip(1).ToList()));
        }
        return modules;
    }

    /// <summary>
    /// How high the parts inside the hull or through its armour reach (job component-shapes): each live slot's fore-aft span and
    /// the top of its own height above or below the plan (|ZM| + HeightM / 2), plus <paramref name="marginM"/> (the armour and the
    /// bulkhead gap), for <see cref="HullOf"/>. Slots outside the hull are left out.
    /// </summary>
    internal static List<(double MinX, double MaxX, double HalfHeightM)> Tops(ShipLayout layout, ISet<string> live, double marginM)
        => layout.Slots.Where(s => live.Contains(s.SlotId) && s.Side != SlotSide.Outside && s.HeightM > 0)
            .Select(s => (s.RectM.MinX, s.RectM.MaxX, Math.Abs(s.ZM) + s.HeightM / 2 + marginM)).ToList();

    /// <summary>
    /// The hull body (<see cref="HullBody3D"/>): length and beam from the outline, the diameter the layout used (the slice is
    /// πD/4 deep), and a station at each distinct outline X (and at the ends of each part in <paramref name="tops"/>), its
    /// half-width the outline's widest |Y| there and its half-height the same, capped at D/2; but never lower than the parts
    /// there reach (<paramref name="tops"/>, <see cref="Tops"/>): the hull fits round each part's own height.
    /// </summary>
    internal static HullBody3D HullOf(List<Vec2d> outline, double depth, IReadOnlyList<(double MinX, double MaxX, double HalfHeightM)>? tops = null)
    {
        double diameter = depth * 4 / Math.PI;
        double minX = outline.Min(v => v.X), maxX = outline.Max(v => v.X);
        double minY = outline.Min(v => v.Y), maxY = outline.Max(v => v.Y);
        var stations = new List<HullStation>();
        var xs = outline.Select(v => v.X).ToList();
        if (tops != null)
            xs.AddRange(tops.SelectMany(t => new[] { t.MinX, t.MaxX }).Where(x => x > minX && x < maxX));
        foreach (double x in xs.Distinct().OrderBy(x => x))
        {
            double half = 0;
            for (int i = 0; i < outline.Count; i++)
            {
                var p = outline[i];
                var q = outline[(i + 1) % outline.Count];
                if (x < Math.Min(p.X, q.X) || x > Math.Max(p.X, q.X))
                    continue;
                double y = p.X == q.X ? Math.Max(Math.Abs(p.Y), Math.Abs(q.Y)) : Math.Abs(p.Y + (q.Y - p.Y) * (x - p.X) / (q.X - p.X));
                half = Math.Max(half, y);
            }
            double high = Math.Min(half, diameter / 2);
            if (tops != null)
                foreach (var top in tops)
                    if (x >= top.MinX - 1e-9 && x <= top.MaxX + 1e-9)
                        high = Math.Max(high, top.HalfHeightM);
            stations.Add(new HullStation(x, half, high));
        }
        return new HullBody3D(maxX - minX, maxY - minY, diameter, stations);
    }

    /// <summary>
    /// The hull wraps the parts inside it (designer overhaul Q7): each test point of <paramref name="solids"/> (a block's corners,
    /// points round a round one: <see cref="HullPokeThrough"/>), <paramref name="marginM"/> further out each way (the armour and
    /// the bulkhead gap), must lie inside the hull's <paramref name="segments"/>-sided section where it is (its
    /// <see cref="HullBody3D.Section"/>: the oval, or the style's blocky or chamfered shape, <see cref="HullSection"/>). The two stations either
    /// side of a point grow until it does (what lies between two stations that both hold a point holds it too); a station is added
    /// at the point first where one of them is a pointed end, so the nose and stern keep their points. A station grows taller to
    /// hold the point, so the hull keeps the plan armour's width; it grows wider only where the point lies more than 80% of the
    /// way out (then just enough that it lies 80% of the way), or where growing taller would take it past the hull's diameter
    /// (no station is taller than that, unless a part's own height has raised it past already, or only a section more than
    /// <see cref="MaxWrapWiden"/> times the station's width or the diameter would pass over the point: then it stands taller).
    /// A point above the section's reach at the diameter is too high to hold, and is left out. Stations only grow.
    /// </summary>
    /// <summary>The most <see cref="Wrap"/> widens a station to pass over a point under the diameter: this times the larger of its
    /// half-width and the diameter's half. Past it the station stands taller instead.</summary>
    public const double MaxWrapWiden = 1.25;

    internal static HullBody3D Wrap(HullBody3D hull, IEnumerable<ZoneSolid3D> solids, double marginM, int segments = DesignModel3D.Segments)
    {
        if (hull.Stations.Count < 2)
            return hull;
        var points = solids.SelectMany(HullPokeThrough.Points)
            .Where(p => p.X > hull.Stations[0].XM && p.X < hull.Stations[^1].XM)
            .Select(p => (p.X, Y: Math.Abs(p.Y) + marginM, Z: Math.Abs(p.Z) + marginM)).ToList();
        var st = hull.Stations.ToList();
        bool Pointed(HullStation s) => s.HalfWidthM < 1e-6 || s.HalfHeightM < 1e-6;
        int Above(double x)
        {
            int i = 1;
            while (i < st.Count - 1 && st[i].XM < x)
                i++;
            return i;
        }
        foreach (var p in points)
        {
            int i = Above(p.X);
            if (st[i].XM != p.X && (Pointed(st[i - 1]) || Pointed(st[i])))
            {
                var (w, h) = HullHalvesAt(new HullBody3D(hull.LengthM, hull.BeamM, hull.DiameterM, st), p.X);
                st.Insert(i, new HullStation(p.X, w, h));
            }
        }
        // Slightly inside the section (the oval's inscribed circle): a point exactly on it would sit on the skin.
        const double fill = 0.999;
        double Across(double u) => HullSection.Across(hull, u, fill, segments);
        double c = Across(0);
        HullStation Grow(HullStation s, double y, double z)
        {
            double hw = s.HalfWidthM, hh = s.HalfHeightM;
            if (hw > 1e-9 && hh > 1e-9 && z / hh <= Across(y / hw))
                return s;
            // Taller first, so the hull stays as wide as the plan's armour: wider only where the point takes more than 80% of it.
            double w = Math.Max(hw, y / (0.8 * c));
            double h = z / Across(y / w);
            if (h < hh)
                return s with { HalfWidthM = Math.Max(hw, y / Across(z / hh)) };
            // Never taller than the hull's diameter (the slice's depth is sized to it): wider instead. A station a part's own height
            // has already raised past it (HullOf's tops) grows on up as it needs. A point above the section's reach at the diameter
            // is too high to hold, and is left out. Hull moulding 1219: where only a section more than MaxWrapWiden times as wide as
            // the station or the diameter would pass over the point (one just under the top, where the width needed runs away to
            // infinity; or a round part in a lozenge section), it stands taller after all rather than balloon.
            double top = hh > hull.DiameterM / 2 + 1e-9 ? double.MaxValue : hull.DiameterM / 2;
            if (h > top)
            {
                if (z >= c * top)
                    return s;
                double wider = Math.Max(hw, y / Across(z / top));
                if (wider <= MaxWrapWiden * Math.Max(hw, top))
                    return s with { HalfWidthM = wider, HalfHeightM = top };
            }
            return s with { HalfWidthM = w, HalfHeightM = h };
        }
        foreach (var p in points)
        {
            int i = Above(p.X);
            if (st[i].XM == p.X)
                st[i] = Grow(st[i], p.Y, p.Z);
            else
            {
                st[i - 1] = Grow(st[i - 1], p.Y, p.Z);
                st[i] = Grow(st[i], p.Y, p.Z);
            }
        }
        return hull with { Stations = st };
    }

    /// <summary>
    /// Hull moulding 1219: where the 3D hull stands wider than the plan's armour (<paramref name="plan"/>: a round tank or a
    /// hold's box that <see cref="Wrap"/> or <see cref="BoxWidths"/> grew it round) or taller than the plan's width or the
    /// diameter (a part's own height, <see cref="Tops"/>), its sides fall back to the plan from there at the side slope
    /// (<paramref name="slope"/>, tan of <see cref="HullEnds.SideSlopeDeg"/>), as the plan's own sides do, instead of stepping
    /// back down by the next station. Without it a station grown at a part's end met the plan-wide station half a metre on in a
    /// sudden ridge round the hull (the early-tech Starship's, between its fuel tank and its cargo hold). A pointed nose or stern
    /// station keeps its point, and a station over a part with bay doors (<paramref name="doorParts"/>, each part's span along
    /// the ship) keeps the width its doors were fitted to, so the doors stay on the plan's armour. Stations only grow, so what
    /// <see cref="Wrap"/> held stays held.
    /// </summary>
    internal static HullBody3D Slopes(HullBody3D hull, HullBody3D plan, double slope, IReadOnlyList<(double MinX, double MaxX)> doorParts)
    {
        var st = hull.Stations;
        var wide = new bool[st.Count];
        var tall = new bool[st.Count];
        for (int j = 0; j < st.Count; j++)
        {
            var (w, _) = HullHalvesAt(plan, st[j].XM);
            wide[j] = st[j].HalfWidthM > w + 1e-6;
            tall[j] = st[j].HalfHeightM > Math.Min(w, hull.DiameterM / 2) + 1e-6;
        }
        var result = new List<HullStation>(st.Count);
        for (int i = 0; i < st.Count; i++)
        {
            double w = st[i].HalfWidthM, h = st[i].HalfHeightM;
            double x = st[i].XM;
            if (w > 1e-6 && h > 1e-6 && !doorParts.Any(p => x >= p.MinX - 1e-6 && x <= p.MaxX + 1e-6))
            {
                for (int j = 0; j < st.Count; j++)
                {
                    double fall = slope * Math.Abs(st[i].XM - st[j].XM);
                    if (wide[j])
                        w = Math.Max(w, st[j].HalfWidthM - fall);
                    if (tall[j])
                        h = Math.Max(h, st[j].HalfHeightM - fall);
                }
            }
            result.Add(st[i] with { HalfWidthM = w, HalfHeightM = h });
        }
        return hull with { Stations = result };
    }

    /// <summary>Sides of a moulded section (<see cref="HullBody3D.Mould"/>): twice the views' own, so its skin can follow a step
    /// across the ship.</summary>
    public const int MouldSides = 2 * DesignModel3D.Segments;

    /// <summary>The least share of the plain section a moulded one keeps at any angle.</summary>
    const double MinMould = 0.05;

    /// <summary>Samples across a moulded station's parts (and their edges too) at which its skin's reach is worked out.</summary>
    const int MouldSamples = 64;

    /// <summary>
    /// One part's section across the ship as <see cref="Mould"/> sees it, (Y, Z) ship frame, with the armour and the gap round it:
    /// a box, or an ellipse for a part round about the ship's axis (a tank, an engine bell).
    /// </summary>
    readonly record struct MouldShape(double CentreY, double CentreZ, double HalfY, double HalfZ, bool Round)
    {
        public double MinY => CentreY - HalfY;
        public double MaxY => CentreY + HalfY;
        public double MinZ => CentreZ - HalfZ;
        public double MaxZ => CentreZ + HalfZ;

        /// <summary>How far the shape reaches up (and down) from its centre at <paramref name="y"/>; minus infinity off its side.</summary>
        public double HalfHeightAt(double y)
        {
            double d = Math.Abs(y - CentreY);
            if (d > HalfY + 1e-12)
                return double.NegativeInfinity;
            return Round ? HalfZ * Math.Sqrt(Math.Max(0, 1 - d * d / (HalfY * HalfY))) : HalfZ;
        }

        /// <summary>How far the shape reaches out to either side from its centre at height <paramref name="z"/>; minus infinity above or below it.</summary>
        public double HalfWidthAt(double z)
        {
            double d = Math.Abs(z - CentreZ);
            if (d > HalfZ + 1e-12)
                return double.NegativeInfinity;
            return Round ? HalfY * Math.Sqrt(Math.Max(0, 1 - d * d / (HalfZ * HalfZ))) : HalfY;
        }
    }

    /// <summary>
    /// One edge of a moulded station's skin sampled across it: at each of <paramref name="At"/> the furthest the parts reach that way
    /// (up for the top, out to port for the port side; the bottom and starboard negated), falling away from each part at the
    /// side slope. Straight between samples.
    /// </summary>
    sealed record MouldEdge(double[] At, double[] Reach)
    {
        /// <summary>The edge sampled at <paramref name="at"/> from how far the parts reach there (<paramref name="reach"/>, taken over), falling
        /// <paramref name="slope"/> per metre from each.</summary>
        public static MouldEdge Of(double[] at, double[] reach, double slope)
        {
            for (int j = 1; j < at.Length; j++)
                reach[j] = Math.Max(reach[j], reach[j - 1] - slope * (at[j] - at[j - 1]));
            for (int j = at.Length - 2; j >= 0; j--)
                reach[j] = Math.Max(reach[j], reach[j + 1] - slope * (at[j + 1] - at[j]));
            return new MouldEdge(at, reach);
        }

        /// <summary>Minus infinity off the edge's ends. The reach at <paramref name="c"/> of the edge <paramref name="reach"/> sampled at <paramref name="at"/>, and where it
        /// was read (<paramref name="lo"/>, <paramref name="t"/>), for <see cref="ReachFrom"/> of another edge on the same samples.</summary>
        public static double ReachAt(double[] at, double[] reach, double c, out int lo, out double t)
        {
            t = 0;
            if (c < at[0] - 1e-9 || c > at[^1] + 1e-9)
            {
                lo = int.MinValue;
                return double.NegativeInfinity;
            }
            int hi;
            if (double.IsNaN(c) || double.IsNaN(at[0]))
                hi = Array.BinarySearch(at, c);
            else
            {
                // The samples are distinct and in order, so this finds what Array.BinarySearch does.
                int from = 0, to = at.Length;
                while (from < to)
                {
                    int mid = (from + to) >> 1;
                    if (at[mid] < c)
                        from = mid + 1;
                    else
                        to = mid;
                }
                hi = from < at.Length && at[from] == c ? from : ~from;
            }
            if (hi >= 0)
            {
                lo = ~hi;
                return reach[hi];
            }
            hi = Math.Clamp(~hi, 1, at.Length - 1);
            lo = hi - 1;
            t = at[hi] > at[lo] ? (c - at[lo]) / (at[hi] - at[lo]) : 0;
            return reach[lo] + (reach[hi] - reach[lo]) * t;
        }

        /// <summary>Another edge's reach where <see cref="ReachAt"/> read the first.</summary>
        public static double ReachFrom(double[] reach, int lo, double t)
            => lo >= 0 ? reach[lo] + (reach[lo + 1] - reach[lo]) * t : lo == int.MinValue ? double.NegativeInfinity : reach[~lo];
    }

    /// <summary>
    /// Lateral moulding (armour-standoff-1219; Jon: "the armor molding and slope look like they only affect the front to back, not
    /// the side direction"). Along the ship the plan's sides hug each part and fall from a wider part to a narrower one at the side
    /// slope (<see cref="HullContour"/>, <see cref="Slopes"/>), but each station's section was the style's plain shape (oval,
    /// chamfered or blocky) over its half-width and half-height, the same port and starboard: across the ship nothing moulded.
    /// <para>Now each station over a part or near one (not the bare tip of a nose or stern cap, nor a part with bay doors, whose doors
    /// are fitted to the plain section) is moulded round the parts there, the same way across the ship as along it. Each part inside or through the
    /// armour is its section across the ship (a box; an ellipse for one round about the axis) with the armour and the bulkhead gap
    /// round it (<paramref name="marginM"/>); a part a little way along the ship counts too, smaller by the side slope times how far
    /// off it is. The skin over them falls from a taller part to a lower one, and from a wider one to a narrower one, at the side
    /// slope (<see cref="HullEnds.SideSlope"/>: a shallow slope bridges a step in a long plane, a steep one hugs it); a gap across
    /// the ship or up and down between two parts no longer than the moulding's bridge (<see cref="HullEnds.BridgeM"/>, of the
    /// parts' width there) is spanned at the lower one's height, as the plan's gaps are. Moulding also sets how far in the skin
    /// comes: 1 (<see cref="HullEnds.Relax"/> 0) all the way to the parts, 0 not at all (the plain section, as before), between
    /// that share of the way. The moulded skin never stands outside the plain section, never falls away along the ship faster than
    /// the side slope, and still holds every part inside the armour (the solids of <paramref name="insideSlots"/>, the margin round them).</para>
    /// <para>The result is <see cref="HullBody3D.Mould"/>: <see cref="MouldSides"/> factors round each station (all 1 where not
    /// moulded); without any moulded station the hull is returned as it was. Port and starboard are moulded each to its own parts,
    /// so a ship with its parts off the centreline is no longer as wide to starboard as to port.</para>
    /// </summary>
    internal static HullBody3D Mould(HullBody3D hull, ShipLayout layout, ISet<string> live, IReadOnlyList<ModuleVolume3D> volumes, ISet<string> insideSlots,
        double marginM, HullEnds ends, IReadOnlyList<(double MinX, double MaxX)> doorParts)
    {
        var st = hull.Stations;
        if (st.Count < 2 || ends.Relax >= 1)
            return hull;
        double slope = ends.SideSlope;
        int n = MouldSides;
        // The plain section's point at each of the mould's angles (the same at every station, scaled by its half-width and half-height).
        var units = Enumerable.Range(0, n).Select(k => HullSection.Unit(hull, 2 * Math.PI * k / n)).ToArray();
        var parts = layout.Slots.Where(s => live.Contains(s.SlotId) && s.Side != SlotSide.Outside && !s.OnSpine && s.HeightM > 0).ToList();
        // Round about the axis: every solid of the part a cylinder or bell along the ship, or a ball.
        var round = parts.ToDictionary(s => s.SlotId, s =>
        {
            var solids = volumes.Where(v => v.SlotId == s.SlotId && v.Solid != null).Select(v => v.Solid!).ToList();
            return solids.Count > 0 && solids.All(z => z.Form == SolidForm.Sphere
                                                      || (z.Form is SolidForm.Cylinder or SolidForm.Bell && Math.Abs(z.AxisM.X) > 0.99));
        }, StringComparer.Ordinal);
        var isRound = parts.Select(s => round[s.SlotId]).ToArray();

        var factors = new List<double[]>(st.Count);
        var moulded = new bool[st.Count];
        var shapes = new List<MouldShape>(parts.Count + 1);
        var bridges = new List<MouldShape>();
        for (int i = 0; i < st.Count; i++)
        {
            var station = st[i];
            double x = station.XM;
            var ones = Enumerable.Repeat(1.0, n).ToArray();
            factors.Add(ones);
            if (station.HalfWidthM < 1e-6 || station.HalfHeightM < 1e-6 || doorParts.Any(p => x >= p.MinX - 1e-6 && x <= p.MaxX + 1e-6))
                continue;
            shapes.Clear();
            for (int p = 0; p < parts.Count; p++)
            {
                var s = parts[p];
                double off = Math.Max(0, Math.Max(s.RectM.MinX - x, x - s.RectM.MaxX));
                double fall = off > 1e-6 ? slope * off : 0;
                double a = s.RectM.Width / 2 + marginM - fall, b = s.HeightM / 2 + marginM - fall;
                if (a > 1e-6 && b > 1e-6)
                    shapes.Add(new MouldShape(s.RectM.Centre.Y, s.ZM, a, b, isRound[p]));
            }
            if (shapes.Count == 0)
                continue;
            // The gaps the moulding bridges, across the ship and up and down, at the lower (narrower) part's extent.
            double bridge = ends.BridgeM(shapes.Max(sh => sh.MaxY) - shapes.Min(sh => sh.MinY));
            bridges.Clear();
            int bridged = bridge > 1e-9 ? shapes.Count : 0;
            for (int ia = 0; ia < bridged; ia++)
                for (int ib = 0; ib < bridged; ib++)
                {
                    var a = shapes[ia];
                    var b = shapes[ib];
                    double across = b.MinY - a.MaxY, overZ = Math.Min(a.MaxZ, b.MaxZ) - Math.Max(a.MinZ, b.MinZ);
                    if (across > 1e-9 && across <= bridge && overZ > 0)
                        bridges.Add(new MouldShape((a.CentreY + b.CentreY) / 2, (Math.Min(a.MaxZ, b.MaxZ) + Math.Max(a.MinZ, b.MinZ)) / 2,
                            (b.CentreY - a.CentreY) / 2, overZ / 2, false));
                    double up = b.MinZ - a.MaxZ, overY = Math.Min(a.MaxY, b.MaxY) - Math.Max(a.MinY, b.MinY);
                    if (up > 1e-9 && up <= bridge && overY > 0)
                        bridges.Add(new MouldShape((Math.Min(a.MaxY, b.MaxY) + Math.Max(a.MinY, b.MinY)) / 2, (a.CentreZ + b.CentreZ) / 2,
                            overY / 2, (b.CentreZ - a.CentreZ) / 2, false));
                }
            if (bridges.Count > 0)
                shapes.AddRange(bridges.Distinct());
            // A keel along the axis, as the plan's, so the skin is one piece round it.
            shapes.Add(new MouldShape(0, 0, Math.Max(HullContour.MinKeelHalfWidthM, marginM), Math.Max(HullContour.MinKeelHalfWidthM, marginM), false));

            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(shapes);
            var ys = MouldSamplesOf(span, true);
            var zs = MouldSamplesOf(span, false);
            // How far the parts reach up and down at each Y sample, and out to port and starboard at each Z sample.
            var upward = new double[ys.Length];
            var downward = new double[ys.Length];
            var toPort = new double[zs.Length];
            var toStarboard = new double[zs.Length];
            Array.Fill(upward, double.NegativeInfinity);
            Array.Fill(downward, double.NegativeInfinity);
            Array.Fill(toPort, double.NegativeInfinity);
            Array.Fill(toStarboard, double.NegativeInfinity);
            foreach (var sh in span)
            {
                // Off a shape's side it reaches minus infinity, which changes nothing while its centre is finite.
                bool finite = double.IsFinite(sh.CentreY) && double.IsFinite(sh.CentreZ) && double.IsFinite(sh.HalfY) && double.IsFinite(sh.HalfZ)
                    && !double.IsNaN(ys[0]) && !double.IsNaN(zs[0]);
                double slack = finite ? 1e-6 * (1 + Math.Abs(sh.CentreY) + Math.Abs(sh.CentreZ) + Math.Abs(sh.HalfY) + Math.Abs(sh.HalfZ)) : 0;
                int j0 = finite ? FirstFrom(ys, sh.MinY - slack) : 0;
                for (int j = j0; j < ys.Length; j++)
                {
                    double y = ys[j];
                    if (finite && y > sh.MaxY + slack)
                        break;
                    double half = sh.HalfHeightAt(y);
                    upward[j] = Math.Max(upward[j], sh.CentreZ + half);
                    downward[j] = Math.Max(downward[j], -sh.CentreZ + half);
                }
                j0 = finite ? FirstFrom(zs, sh.MinZ - slack) : 0;
                for (int j = j0; j < zs.Length; j++)
                {
                    double z = zs[j];
                    if (finite && z > sh.MaxZ + slack)
                        break;
                    double half = sh.HalfWidthAt(z);
                    toPort[j] = Math.Max(toPort[j], sh.CentreY + half);
                    toStarboard[j] = Math.Max(toStarboard[j], -sh.CentreY + half);
                }
            }
            MouldEdge.Of(ys, upward, slope);
            MouldEdge.Of(ys, downward, slope);
            MouldEdge.Of(zs, toPort, slope);
            MouldEdge.Of(zs, toStarboard, slope);
            bool Held(double y, double z)
            {
                if (!(z <= MouldEdge.ReachAt(ys, upward, y, out int lo, out double t) + 1e-9 && -z <= MouldEdge.ReachFrom(downward, lo, t) + 1e-9))
                    return false;
                return y <= MouldEdge.ReachAt(zs, toPort, z, out lo, out t) + 1e-9 && -y <= MouldEdge.ReachFrom(toStarboard, lo, t) + 1e-9;
            }

            const int steps = 64;
            for (int k = 0; k < n; k++)
            {
                var (u, v) = units[k];
                double py = station.HalfWidthM * u, pz = station.HalfHeightM * v;
                // The furthest out along the ray the parts' skin reaches.
                double s = 0;
                for (int j = steps; j > 0; j--)
                {
                    double t = (double)j / steps;
                    if (!Held(t * py, t * pz))
                        continue;
                    s = t;
                    double outside = Math.Min(1, t + 1.0 / steps);
                    for (int b = 0; b < 20 && outside - s > 1e-5; b++)
                    {
                        double mid = (s + outside) / 2;
                        if (Held(mid * py, mid * pz))
                            s = mid;
                        else
                            outside = mid;
                    }
                    break;
                }
                double hug = Math.Clamp(s, MinMould, 1);
                ones[k] = hug + Math.Clamp(ends.Relax, 0, 1) * (1 - hug);
            }
            moulded[i] = true;
        }
        if (!moulded.Any(m => m))
            return hull;

        // Every part inside the armour stays inside the skin as drawn, the margin round it (out from the axis): where a point is not,
        // the two corners of the side it pokes through, at the stations either side, come out just enough.
        var mould = factors.Cast<IReadOnlyList<double>>().ToList();
        var result = hull with { Mould = mould };
        // Each station's ring as drawn (HullSection.Ring), kept as its factors change; a point's ring is met between the two either side.
        (double Y, double Z) StationPoint(int i, int k) => (st[i].HalfWidthM * units[k].U * factors[i][k], st[i].HalfHeightM * units[k].V * factors[i][k]);
        var rings = Enumerable.Range(0, st.Count).Select(i => Enumerable.Range(0, n).Select(k => StationPoint(i, k)).ToArray()).ToArray();
        var ring = new (double Y, double Z)[n];
        var stationX = st.Select(s => s.XM).ToArray();
        bool ordered = true;
        for (int i = 1; i < stationX.Length; i++)
            if (!(stationX[i - 1] <= stationX[i]))
                ordered = false;
        foreach (var p in volumes.Where(v => insideSlots.Contains(v.SlotId) && v.Solid != null && v.ZoneId is not ("warp-ring" or "warp-spoke" or "strut"))
                     .SelectMany(v => HullPokeThrough.Points(v.Solid!)))
        {
            double r = Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
            if (r < 1e-9 || p.X <= st[0].XM || p.X >= st[^1].XM)
                continue;
            double qy = p.Y * (r + marginM) / r, qz = p.Z * (r + marginM) / r;
            int b = 1;
            if (ordered)
            {
                int to = st.Count - 1;
                while (b < to)
                {
                    int mid = (b + to) >> 1;
                    if (stationX[mid] < p.X)
                        b = mid + 1;
                    else
                        to = mid;
                }
            }
            else
                while (b < st.Count - 1 && st[b].XM < p.X)
                    b++;
            double f = st[b].XM > st[b - 1].XM ? (p.X - st[b - 1].XM) / (st[b].XM - st[b - 1].XM) : 1;
            for (int pass = 0; pass < 10; pass++)
            {
                for (int k = 0; k < n; k++)
                    ring[k] = (rings[b - 1][k].Y + (rings[b][k].Y - rings[b - 1][k].Y) * f, rings[b - 1][k].Z + (rings[b][k].Z - rings[b - 1][k].Z) * f);
                if (HullSection.Crossing(ring, qy, qz) is not { } at || r + marginM <= at.Skin)
                    break;
                double grow = (r + marginM) / at.Skin * (1 + 1e-6);
                bool grew = false;
                foreach (int i in new[] { b - 1, b })
                    foreach (int k in new[] { at.K, (at.K + 1) % n })
                        if (moulded[i] && factors[i][k] < 1)
                        {
                            factors[i][k] = Math.Min(1, factors[i][k] * grow);
                            rings[i][k] = StationPoint(i, k);
                            grew = true;
                        }
                if (!grew)
                    break;
            }
        }

        // Item 47 R4: outward-only circumferential fairing so isolated poke-through bumps and sharp part steps
        // blend cleanly around the ring at the style's own side slope (never inward, so held parts stay held).
        double BaseReach(int i, int k)
        {
            var (u, v) = units[k];
            return Math.Sqrt(st[i].HalfWidthM * u * st[i].HalfWidthM * u + st[i].HalfHeightM * v * st[i].HalfHeightM * v);
        }
        void FairCircumferential()
        {
            var plain = new double[n];
            var cur = new double[n];
            var arc = new double[n];
            for (int i = 0; i < st.Count; i++)
            {
                if (!moulded[i])
                    continue;
                var own = factors[i];
                double hw = st[i].HalfWidthM, hh = st[i].HalfHeightM;
                for (int k = 0; k < n; k++)
                {
                    plain[k] = BaseReach(i, k);
                    cur[k] = own[k] * plain[k];
                }
                for (int k = 0; k < n; k++)
                {
                    int k1 = (k + 1) % n;
                    double dy = hw * (units[k1].U - units[k].U);
                    double dz = hh * (units[k1].V - units[k].V);
                    arc[k] = Math.Sqrt(dy * dy + dz * dz);
                }
                // Gentle circumferential slope (at most 0.35) + outward-only concavity fairing:
                // eliminates sharp 1-2 ray spikes/fins while keeping distinct side-pod moulding intact.
                double circSlope = slope;
                for (int step = 0; step < 2 * n; step++)
                {
                    int k = step % n, k1 = (k + 1) % n;
                    double want = cur[k] - circSlope * arc[k];
                    if (want > cur[k1])
                        cur[k1] = Math.Min(plain[k1], want);
                }
                for (int step = 2 * n - 1; step >= 0; step--)
                {
                    int k = step % n, k1 = (k + 1) % n;
                    double want = cur[k1] - circSlope * arc[k];
                    if (want > cur[k])
                        cur[k] = Math.Min(plain[k], want);
                }

                for (int k = 0; k < n; k++)
                    if (plain[k] > 1e-9)
                        own[k] = Math.Min(1, cur[k] / plain[k]);
            }
        }
        FairCircumferential();

        // Along the ship the moulded skin falls away no faster than the side slope, from any station (as Slopes does the plain one's).
        // Last, as it only brings a station out: what is held stays held.
        var reach = Enumerable.Range(0, st.Count).Select(i => Enumerable.Range(0, n).Select(k => factors[i][k] * BaseReach(i, k)).ToArray()).ToArray();
        var xs = st.Select(s => s.XM).ToArray();
        for (int i = 0; i < st.Count; i++)
        {
            if (!moulded[i])
                continue;
            var own = factors[i];
            for (int k = 0; k < n; k++)
            {
                double plain = BaseReach(i, k);
                if (plain < 1e-9)
                    continue;
                double factor = own[k], held = factor * plain;
                for (int j = 0; j < xs.Length; j++)
                {
                    double need = reach[j][k] - slope * Math.Abs(xs[i] - xs[j]);
                    if (need > held)
                    {
                        factor = Math.Min(1, need / plain);
                        held = factor * plain;
                    }
                }
                own[k] = factor;
            }
        }
        FairCircumferential();

        return result;
    }

    /// <summary>
    /// Item 47 R4 (moved from DesignModel3D so the damage hull and drawn hull stay one and the same):
    /// where the fore 30% of the hull pinches inward between a wider part and a nose part (such as a hardened Command Room
    /// and a nose sensor), raise each station and moulded ray to the smaller of the fullest sections before and after it so the
    /// nose runs cleanly without a waist. The pointed tip stays.
    /// </summary>
    /// <summary>
    /// Item 47 R5: wrap an exposed Command Room's internal block in the shared hull, and leave the raised cab proud.
    /// The room is drawn low in its box (58% of the height); the cab stands on that roof, still inside the one solid.
    /// A dorsal room sits on the hull, so the hull is raised over the room's footprint up to that roof, and the belly is
    /// moulded back. A fore room's nose is already tall enough to bury the cab, so the roof over the internal block is
    /// moulded down to the lowered roof, and the station is widened where the block's corners stick out.
    /// </summary>
    internal static HullBody3D WrapBridgeInternals(HullBody3D hull, ShipLayout layout, IReadOnlyList<ModuleVolume3D> volumes, double marginM)
    {
        if (hull.Stations.Count < 2)
            return hull;
        const double roomShare = 0.58;
        var rooms = volumes.Where(v => v.Solid != null && v.ZoneId == "observation-deck").Select(v => v.SlotId).Distinct(StringComparer.Ordinal).ToList();
        if (rooms.Count == 0)
            return hull;
        var st = hull.Stations.ToList();
        int n = hull.Mould is { Count: > 0 } existing && existing[0].Count >= 4 ? existing[0].Count : MouldSides;
        var mould = new List<double[]>();
        for (int i = 0; i < st.Count; i++)
        {
            var row0 = new double[n];
            for (int k = 0; k < n; k++)
                row0[k] = hull.Mould is { Count: > 0 } m && i < m.Count && k < m[i].Count ? m[i][k] : 1.0;
            mould.Add(row0);
        }
        bool changed = false;
        foreach (var slotId in rooms)
        {
            var slot = layout.Find(slotId);
            if (slot == null)
                continue;
            var solids = volumes.Where(v => v.SlotId == slotId && v.Solid != null).Select(v => v.Solid!).ToList();
            if (solids.Count == 0)
                continue;
            double zMin = solids.Min(z => z.CenterM.Z - z.HeightM / 2);
            double zMax = solids.Max(z => z.CenterM.Z + z.HeightM / 2);
            double loweredRoof = zMin + roomShare * (zMax - zMin);
            var inner = solids.Where(z => z.ZoneId != "observation-deck").ToList();
            if (inner.Count == 0)
                inner = solids;
            double innerMinX = inner.Min(z => z.CenterM.X - z.LengthM / 2);
            double innerMaxX = inner.Max(z => z.CenterM.X + z.LengthM / 2);
            double roomMinX = solids.Min(z => z.CenterM.X - z.LengthM / 2);
            double roomMaxX = solids.Max(z => z.CenterM.X + z.LengthM / 2);
            double halfW = solids.Max(z => Math.Abs(z.CenterM.Y) + z.WidthM / 2);
            bool dorsal = slot.Spine == Pulsar4X.Ships.Layout.SpineMount.Dorsal;
            double cy = (slot.RectM.MinY + slot.RectM.MaxY) / 2;
            bool side = !dorsal && Math.Abs(cy) > 0.6 * slot.RectM.Width / 2 + 0.5;
            if (side)
                continue;
            if (dorsal)
            {
                double target = loweredRoof + marginM;
                double x0 = roomMinX, x1 = roomMaxX;
                void Ensure(double x)
                {
                    if (x <= st[0].XM || x >= st[^1].XM)
                        return;
                    int i = 1;
                    while (i < st.Count - 1 && st[i].XM < x - 1e-6)
                        i++;
                    if (Math.Abs(st[i].XM - x) < 1e-4 || Math.Abs(st[i - 1].XM - x) < 1e-4)
                        return;
                    var (w, h) = HullHalvesAt(new HullBody3D(hull.LengthM, hull.BeamM, hull.DiameterM, st), x);
                    st.Insert(i, new HullStation(x, w, h));
                    var row = new double[n];
                    for (int k = 0; k < n; k++)
                        row[k] = mould[i][k];
                    mould.Insert(i, row);
                }
                Ensure(x0);
                Ensure(x1);
                for (int i = 0; i < st.Count; i++)
                {
                    if (st[i].XM < x0 - 1e-4 || st[i].XM > x1 + 1e-4)
                        continue;
                    double oldH = st[i].HalfHeightM, oldW = st[i].HalfWidthM;
                    if (oldH < 1e-6)
                        continue;
                    var top = HullSection.Point(hull with { Stations = st, Mould = mould }, i, Math.PI / 2);
                    if (top.Z >= target - 1e-3 && oldW >= halfW + marginM - 1e-3)
                        continue;
                    // Existing mould may already pull the roof in: raise the station so the moulded roof still reaches the target.
                    double topFactor = oldH > 1e-6 ? Math.Clamp(top.Z / oldH, 0.2, 1) : 1;
                    double newH = Math.Max(oldH, target / topFactor);
                    double newW = Math.Max(oldW, halfW + marginM);
                    st[i] = st[i] with { HalfHeightM = newH, HalfWidthM = newW };
                    for (int k = 0; k < n; k++)
                    {
                        double ang = 2 * Math.PI * k / n;
                        double v = Math.Sin(ang);
                        if (v < 0.15)
                        {
                            double keep = mould[i][k] * (v < -0.2 ? oldH / newH : oldW / newW);
                            mould[i][k] = Math.Clamp(keep, 0.05, 1);
                        }

                    }
                    changed = true;
                }
            }
            else
            {
                double targetTop = loweredRoof + marginM;
                double wantHalfW = halfW + marginM;
                for (int i = 0; i < st.Count; i++)
                {
                    double x = st[i].XM;
                    if (x < innerMinX - 1e-4 || x > innerMaxX + 1e-4)
                        continue;
                    if (st[i].HalfHeightM < 1e-6 || st[i].HalfWidthM < 1e-6)
                        continue;
                    if (st[i].HalfWidthM + 1e-6 < wantHalfW)
                    {
                        st[i] = st[i] with { HalfWidthM = wantHalfW };
                        changed = true;
                    }
                    var top = HullSection.Point(hull with { Stations = st, Mould = mould }, i, Math.PI / 2);
                    if (top.Z <= targetTop + 1e-3)
                        continue;
                    double scale = targetTop / top.Z;
                    for (int k = 0; k < n; k++)
                    {
                        double ang = 2 * Math.PI * k / n;
                        double v = Math.Sin(ang);
                        if (v <= 0.05)
                            continue;
                        double w = Math.Clamp((v - 0.05) / 0.55, 0, 1);
                        double f = 1 - w * (1 - scale);
                        mould[i][k] = Math.Min(mould[i][k], Math.Clamp(f, 0.05, 1));
                    }
                    changed = true;
                }
            }
        }
        if (!changed)
            return hull;
        return hull with { Stations = st, Mould = mould.Select(r => (IReadOnlyList<double>)r).ToList() };
    }

    internal static HullBody3D SmoothNose(HullBody3D hull)
    {
        if (hull.Stations.Count < 3 || hull.Faces != null)
            return hull;
        var stations = hull.Stations.ToArray();
        int n = stations.Length;
        double foreFrom = stations[0].XM + 0.7 * (stations[^1].XM - stations[0].XM);
        bool changed = false;
        // Smooth HalfWidthM and HalfHeightM independently so a tall narrow neck (e.g. hw=0.5m, hh=2.7m)
        // cannot pinch to a vertical fin between wider fore and aft sections.
        for (int i = 1; i < n - 1; i++)
        {
            if (stations[i].XM < foreFrom || (stations[i].HalfWidthM <= 1e-6 && stations[i].HalfHeightM <= 1e-6))
                continue;
            double bw = 0, aw = 0, bh = 0, ah = 0;
            for (int j = 0; j < i; j++)
            {
                bw = Math.Max(bw, stations[j].HalfWidthM);
                bh = Math.Max(bh, stations[j].HalfHeightM);
            }
            for (int j = i + 1; j < n; j++)
            {
                aw = Math.Max(aw, stations[j].HalfWidthM);
                ah = Math.Max(ah, stations[j].HalfHeightM);
            }
            double wantW = Math.Min(bw, aw), wantH = Math.Min(bh, ah);
            double newW = stations[i].HalfWidthM + 1e-6 < wantW ? wantW : stations[i].HalfWidthM;
            double newH = stations[i].HalfHeightM + 1e-6 < wantH ? wantH : stations[i].HalfHeightM;
            if (newW != stations[i].HalfWidthM || newH != stations[i].HalfHeightM)
            {
                stations[i] = stations[i] with { HalfWidthM = newW, HalfHeightM = newH };
                changed = true;
            }
        }
        IReadOnlyList<IReadOnlyList<double>>? mould = hull.Mould;
        if (hull.Mould is { Count: > 0 } m && m.Count == n)
        {
            var copy = m.Select(row => row.ToArray()).ToArray();
            int angles = copy[0].Length;
            double Radius(int i, int k) => Math.Max(stations[i].HalfWidthM, stations[i].HalfHeightM) * (k < copy[i].Length ? copy[i][k] : 1);
            for (int k = 0; k < angles; k++)
            {
                for (int i = 1; i < n - 1; i++)
                {
                    if (stations[i].XM < foreFrom)
                        continue;
                    double before = 0, after = 0;
                    for (int j = 0; j < i; j++) before = Math.Max(before, Radius(j, k));
                    for (int j = i + 1; j < n; j++) after = Math.Max(after, Radius(j, k));
                    double want = Math.Min(before, after);
                    double plain = Math.Max(stations[i].HalfWidthM, stations[i].HalfHeightM);
                    if (plain > 1e-6 && Radius(i, k) + 1e-6 < want)
                    {
                        copy[i][k] = Math.Min(1, want / plain);
                        changed = true;
                    }
                }
            }
            if (changed)
            {
                // Keep fore moulded rings circumferentially smooth after raising individual rays.
                var units = Enumerable.Range(0, angles).Select(k => HullSection.Unit(hull, 2 * Math.PI * k / angles)).ToArray();
                var cur = new double[angles];
                var plainR = new double[angles];
                var arc = new double[angles];
                for (int i = 1; i < n - 1; i++)
                {
                    if (stations[i].XM < foreFrom || copy[i].Length != angles)
                        continue;
                    double hw = stations[i].HalfWidthM, hh = stations[i].HalfHeightM;
                    for (int k = 0; k < angles; k++)
                    {
                        plainR[k] = Math.Sqrt(hw * units[k].U * hw * units[k].U + hh * units[k].V * hh * units[k].V);
                        cur[k] = copy[i][k] * plainR[k];
                    }
                    for (int k = 0; k < angles; k++)
                    {
                        int k1 = (k + 1) % angles;
                        double dy = hw * (units[k1].U - units[k].U), dz = hh * (units[k1].V - units[k].V);
                        arc[k] = Math.Sqrt(dy * dy + dz * dz);
                    }
                    for (int step = 0; step < 2 * angles; step++)
                    {
                        int k = step % angles, k1 = (k + 1) % angles;
                        double want = cur[k] - 0.35 * arc[k];
                        if (want > cur[k1]) cur[k1] = Math.Min(plainR[k1], want);
                    }
                    for (int step = 2 * angles - 1; step >= 0; step--)
                    {
                        int k = step % angles, k1 = (k + 1) % angles;
                        double want = cur[k1] - 0.35 * arc[k];
                        if (want > cur[k]) cur[k] = Math.Min(plainR[k], want);
                    }
                    for (int k = 0; k < angles; k++)
                        if (plainR[k] > 1e-9)
                            copy[i][k] = Math.Min(1, cur[k] / plainR[k]);
                }
                mould = copy.Cast<IReadOnlyList<double>>().ToList();
            }
        }
        return changed ? hull with { Stations = stations, Mould = mould } : hull;
    }

    /// <summary>The places across (or up) a moulded station at which its skin's reach is worked out: evenly spaced and at each shape's
    /// edges, each once and in order.</summary>
    static double[] MouldSamplesOf(ReadOnlySpan<MouldShape> shapes, bool across)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        bool nanLo = false, nanHi = false;
        foreach (var sh in shapes)
        {
            double min = across ? sh.MinY : sh.MinZ, max = across ? sh.MaxY : sh.MaxZ;
            nanLo |= double.IsNaN(min);
            nanHi |= double.IsNaN(max);
            if (min < lo) lo = min;
            if (max > hi) hi = max;
        }
        if (nanLo || nanHi)
        {
            // As LINQ's Min and Max take NaN.
            var list = shapes.ToArray();
            lo = list.Min(sh => across ? sh.MinY : sh.MinZ);
            hi = list.Max(sh => across ? sh.MaxY : sh.MaxZ);
        }
        var all = new double[MouldSamples + 1 + 2 * shapes.Length];
        for (int j = 0; j <= MouldSamples; j++)
            all[j] = lo + (hi - lo) * j / MouldSamples;
        for (int j = 0; j < shapes.Length; j++)
        {
            all[MouldSamples + 1 + 2 * j] = across ? shapes[j].MinY : shapes[j].MinZ;
            all[MouldSamples + 2 + 2 * j] = across ? shapes[j].MaxY : shapes[j].MaxZ;
        }
        bool negativeZero = false;
        foreach (double c in all)
            if (c == 0 && double.IsNegative(c))
                negativeZero = true;
        if (negativeZero)
            return all.Distinct().OrderBy(c => c).ToArray(); // keeps the first of -0 and 0
        Array.Sort(all);
        int count = 1;
        for (int j = 1; j < all.Length; j++)
            if (all[j] != all[count - 1] && !(double.IsNaN(all[j]) && double.IsNaN(all[count - 1])))
                all[count++] = all[j];
        return count == all.Length ? all : all[..count];
    }

    /// <summary>The index of the first of the ordered <paramref name="at"/> at or past <paramref name="c"/>.</summary>
    static int FirstFrom(double[] at, double c)
    {
        int from = 0, to = at.Length;
        while (from < to)
        {
            int mid = (from + to) >> 1;
            if (at[mid] < c)
                from = mid + 1;
            else
                to = mid;
        }
        return from;
    }

    /// <summary>
    /// The facing of an armour plate on the outline edge <paramref name="p"/>→<paramref name="q"/> (counter-clockwise), by the rule
    /// DamageSim3D's hull builder uses: the aft 8% of the length, or an edge facing aft, is the stern; the fore 20% the bow; the
    /// rest broadside. The plan's plates stand upright, so none is dorsal or ventral.
    /// </summary>
    internal static HullZone ZoneOf(Vec2d p, Vec2d q, double minX, double lengthM)
    {
        double ex = q.X - p.X, ey = q.Y - p.Y;
        double length = Math.Sqrt(ex * ex + ey * ey);
        double outwardX = length > 0 ? ey / length : 0;
        double frac = lengthM > 0 ? ((p.X + q.X) / 2 - minX) / lengthM : 0.5;
        if (outwardX < -0.7 || frac < 0.08)
            return HullZone.Stern;
        if (frac > 0.80)
            return HullZone.Bow;
        return HullZone.Broadside;
    }

    /// <summary>
    /// The design's layout while it places every live part. A ship with parts the design does not place (refits, old saves)
    /// gets a layout of its own live parts, the design's as previous.
    /// </summary>
    internal static ShipLayout LayoutFor(ShipDesign design, ComponentInstancesDB instances, ModDataStore data)
    {
        ShipLayout? designLayout = design.GetOrCreateLayout(data);
        if (designLayout != null && instances.BySlot.All(kv => designLayout.Find(kv.Key)?.ComponentDesignId == kv.Value.Design.UniqueID))
            return designLayout;

        var slots = instances.BySlot.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => ShipDesignLayout.SlotInput(kv.Key, kv.Value.Design, data)).ToList();
        return ShipDesignLayout.Solve(design, slots, designLayout);
    }

    /// <summary>
    /// A bay with doors through the armour, seen from the front (job bay-doors-1218): a lozenge about (<see cref="CentreY"/>,
    /// <see cref="CentreZ"/>), its points <see cref="HalfWidth"/> out to port and starboard at mid-height, its top and bottom flat
    /// <see cref="K"/> of that wide either side and <see cref="HalfHeight"/> up and down; its doors slope from the points to the
    /// flats' ends, with the hull.
    /// </summary>
    internal sealed record Lozenge(string SlotId, double CentreY, double CentreZ, double HalfWidth, double HalfHeight, double K)
    {
        /// <summary>
        /// Shuttlebay rework 1219: a cargo hold's section is a box (Jon: straight and boxy, flat vertical side walls), its top and
        /// bottom corners chamfered so it sits in the hull's oval: its sides flat and upright <see cref="SideHalf"/> up and down from its
        /// middle, then sloping in to its flat top and bottom <see cref="K"/> of its half-width wide. 0 for a shuttlebay's lozenge.
        /// </summary>
        public double SideHalf { get; init; }

        /// <summary>The lozenge (or a hold's chamfered box), (Y, Z) ship frame, counter-clockwise from its port side.</summary>
        public List<Vec2d> Outline() => SideHalf > 0 ? new()
        {
            new(CentreY + HalfWidth, CentreZ - SideHalf), new(CentreY + HalfWidth, CentreZ + SideHalf),
            new(CentreY + K * HalfWidth, CentreZ + HalfHeight), new(CentreY - K * HalfWidth, CentreZ + HalfHeight),
            new(CentreY - HalfWidth, CentreZ + SideHalf), new(CentreY - HalfWidth, CentreZ - SideHalf),
            new(CentreY - K * HalfWidth, CentreZ - HalfHeight), new(CentreY + K * HalfWidth, CentreZ - HalfHeight),
        } : new()
        {
            new(CentreY + HalfWidth, CentreZ), new(CentreY + K * HalfWidth, CentreZ + HalfHeight), new(CentreY - K * HalfWidth, CentreZ + HalfHeight),
            new(CentreY - HalfWidth, CentreZ), new(CentreY - K * HalfWidth, CentreZ - HalfHeight), new(CentreY + K * HalfWidth, CentreZ - HalfHeight),
        };

        /// <summary>The band of the lozenge's <paramref name="side"/> (+1 port) a door <paramref name="depthM"/> deep fills (measured across the ship), (Y, Z), counter-clockwise.</summary>
        public List<Vec2d> Door(int side, double depthM)
        {
            double tip = CentreY + side * HalfWidth, flat = CentreY + side * K * HalfWidth, d = side * Math.Min(depthM, HalfWidth / 2);
            var band = new List<Vec2d>
            {
                new(tip, CentreZ), new(flat, CentreZ + HalfHeight), new(flat - d, CentreZ + HalfHeight),
                new(tip - d, CentreZ), new(flat - d, CentreZ - HalfHeight), new(flat, CentreZ - HalfHeight),
            };
            return CounterClockwise(band);
        }
    }

    /// <summary>The least share of a bay's half-width its lozenge's top and bottom keep, and the most (<see cref="Lozenge.K"/>).</summary>
    public const double LozengeMinFlat = 0.25, LozengeMaxFlat = 0.6;

    /// <summary>A cargo hold's box (<see cref="Lozenge.SideHalf"/>): the least and most share of its half-width its flat top keeps.</summary>
    public const double BoxMinFlat = 0.55, BoxMaxFlat = 0.9;

    /// <summary>How far a hold's upright side runs past its hatch, up and down, metres.</summary>
    public const double BoxSideExtraM = 0.3;

    /// <summary>The most a hold's top corners widen the hull past what its upright sides need; past that its flat top narrows.</summary>
    public const double BoxTopWiden = 1.1;

    /// <summary>
    /// The hull widened round each hold's box (<see cref="Lozenge.SideHalf"/>) over the hold's length: just enough that the top and
    /// bottom of its upright sides, with the armour and the bulkhead gap (<paramref name="marginM"/>), lie inside the oval (as
    /// <see cref="Lozenges"/> fits a lozenge). An upright wall at the plan's edge cannot sit inside an oval that is no wider, so the
    /// 3D hull is a little wider than the plan there (shuttlebay rework 1219); a blocky or chamfered section (hull moulding 1219)
    /// holds the box with little or no widening.
    /// </summary>
    internal static HullBody3D BoxWidths(HullBody3D hull, ShipLayout layout, List<Lozenge> boxes, double marginM)
    {
        double Across(double u) => HullSection.Across(hull, u, 0.98);
        var st = hull.Stations.ToList();
        for (int b = 0; b < boxes.Count; b++)
        {
            var box = boxes[b];
            if (box.SideHalf <= 0 || layout.Find(box.SlotId) is not { } slot)
                continue;
            var r = slot.RectM;
            double y = Math.Abs(box.CentreY) + box.HalfWidth + marginM;
            double zSide = Math.Abs(box.CentreZ) + box.SideHalf + marginM;
            double yTop = Math.Abs(box.CentreY) + box.K * box.HalfWidth + marginM, zTop = Math.Abs(box.CentreZ) + box.HalfHeight + marginM;
            double k = box.K, high = box.HalfHeight;
            for (int i = 0; i < st.Count; i++)
            {
                if (st[i].XM < r.MinX - 1e-6 || st[i].XM > r.MaxX + 1e-6)
                    continue;
                double hh = st[i].HalfHeightM, hw = st[i].HalfWidthM;
                double room = Across(zSide / hh);
                if (room > 1e-3)
                    hw = Math.Max(hw, y / room);
                // The top's corners widen it a little more at most (BoxTopWiden); where the hull is as tall as it may be and that
                // is not enough, the flat top narrows to BoxMinFlat and then the roof comes down, rather than the hull ballooning.
                double top = Across(zTop / hh);
                if (top > 1e-3)
                    hw = Math.Max(hw, Math.Min(BoxTopWiden * hw, yTop / top));
                double fits = top > 0 ? (hw * top - Math.Abs(box.CentreY) - marginM) / box.HalfWidth : 0;
                if (fits < BoxMinFlat)
                {
                    double across = Across((Math.Abs(box.CentreY) + Math.Min(k, BoxMinFlat) * box.HalfWidth + marginM) / hw);
                    double roof = across > 0 ? hh * across - Math.Abs(box.CentreZ) - marginM : 0;
                    if (roof > box.SideHalf)
                    {
                        high = Math.Min(high, roof);
                        fits = BoxMinFlat;
                    }
                }
                k = Math.Min(k, Math.Max(0, fits));
                st[i] = st[i] with { HalfWidthM = hw };
            }
            if (k < box.K || high < box.HalfHeight)
                boxes[b] = box with { K = k, HalfHeight = high };
        }
        return hull with { Stations = st };
    }

    /// <summary>
    /// The lozenge of each part with a door that opens through the armour (job bay-doors-1218, Jon: a bay lozenge-shaped looking
    /// front-on, so its doors are angled with the oval hull rather than flat): as wide as the part's plan, as tall as its solids, its
    /// top and bottom as wide (up to <see cref="LozengeMaxFlat"/> of it) as lets its corners, with the armour and the bulkhead gap
    /// (<paramref name="marginM"/>) round them, lie inside the hull <see cref="HullOf"/> makes over its length, so the hull need not
    /// grow round it. Where even <see cref="LozengeMinFlat"/> does not fit, the hull is raised there just enough (an entry added to
    /// <paramref name="tops"/>), as for a tall part. Its points lie in the plan's armour already.
    /// </summary>
    internal static List<Lozenge> Lozenges(ShipLayout layout, List<BayDoorSpan> doors, List<ModuleVolume3D> volumes, List<Vec2d> outline, double depth,
        List<(double MinX, double MaxX, double HalfHeightM)> tops, double marginM, HullSectionShape section, double corner)
    {
        var result = new List<Lozenge>();
        if (doors.Count == 0)
            return result;
        var hull = HullOf(outline, depth, tops) with { Section = section, SectionCorner = corner };
        // As Wrap's test, a little further in, so Wrap and the poke-through check find them inside.
        double Across(double u) => HullSection.Across(hull, u, 0.98);
        double c = Across(0);
        foreach (string slotId in doors.Select(d => d.SlotId).Distinct(StringComparer.Ordinal))
        {
            // Shuttlebay rework 1219: only a shuttlebay is a lozenge; a cargo hold is a box with upright sides as high as its hatch.
            var hatch = doors.FirstOrDefault(d => d.SlotId == slotId && d.Kind == BayDoorKind.CargoRamp);
            var slot = layout.Find(slotId);
            var solids = volumes.Where(v => v.SlotId == slotId && v.Solid != null).Select(v => v.Solid!).ToList();
            if (slot == null || solids.Count == 0)
                continue;
            var r = slot.RectM;
            double cy = r.Centre.Y, cz = slot.ZM, half = r.Width / 2;
            double high = solids.Max(z => Math.Abs(z.CenterM.Z - cz) + z.HeightM / 2);
            if (!(half > 0) || !(high > 0))
                continue;
            double a = double.MaxValue, b = double.MaxValue;
            foreach (double x in hull.Stations.Select(st => st.XM).Where(x => x > r.MinX && x < r.MaxX).Append(r.MinX).Append(r.MaxX))
            {
                var (hw, hh) = HullHalvesAt(hull, x);
                a = Math.Min(a, hw);
                b = Math.Min(b, hh);
            }
            if (!(a > 0) || !(b > 0))
                continue;
            double y0 = Math.Abs(cy) + marginM, z = Math.Abs(cz) + high + marginM;
            double room = Across(z / b);
            double k = room > 0 ? (a * room - y0) / half : double.NegativeInfinity;
            if (hatch != null)
            {
                // A hold: upright sides over its hatch and a little more, chamfered corners; the hull fits round it (BoxWidths).
                double side = Math.Min(high, (hatch.HeightM ?? BayDoorSpans.CargoDoorHeightM) / 2 + BoxSideExtraM);
                k = Math.Clamp(k, BoxMinFlat, BoxMaxFlat);
                if (room <= 0 || (a * room - y0) / half < BoxMinFlat)
                {
                    // Taller there, never past the hull's diameter (depth x 4/π); BoxWidths widens it the rest of the way.
                    double across = Math.Min(0.97 * c, (y0 + k * half) / a);
                    tops.Add((r.MinX, r.MaxX, Math.Min(depth * 2 / Math.PI, z / Across(across))));
                }
                result.Add(new Lozenge(slotId, cy, cz, half, high, k) { SideHalf = side });
                continue;
            }
            k = Math.Min(k, LozengeMaxFlat);
            if (k < LozengeMinFlat)
            {
                // Taller there, as a tall part raises it: as much as the flats at their least need (or a point, where those cannot fit).
                k = LozengeMinFlat;
                double across = (y0 + k * half) / a;
                if (Across(across) <= 0)
                {
                    k = 0;
                    across = y0 / a;
                }
                if (Across(across) > 0)
                    tops.Add((r.MinX, r.MaxX, z / Across(across)));
            }
            result.Add(new Lozenge(slotId, cy, cz, half, high, k));
        }
        return result;
    }

    /// <summary>
    /// Each lozenge bay's solids take its section (<see cref="ZoneSolid3D.Section"/>): a door zone the band of its side (as deep as
    /// in the plan), any other box zone the part of its own section inside the lozenge (the whole lozenge for the bay's hull).
    /// Round solids (a shuttle) keep theirs; the hull wraps them as before.
    /// </summary>
    static void ShapeBays(List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes, List<Lozenge> lozenges, List<BayDoorSpan> doors)
    {
        if (lozenges.Count == 0)
            return;
        var byId = lozenges.ToDictionary(l => l.SlotId, StringComparer.Ordinal);
        var shaped = new Dictionary<ZoneSolid3D, ZoneSolid3D>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < volumes.Count; i++)
        {
            var v = volumes[i];
            if (v.Solid is not { } solid || !byId.TryGetValue(v.SlotId, out var lozenge)
                || solid.Form is not (SolidForm.Cuboid or SolidForm.Cylinder) || Math.Abs(solid.AxisM.X) < 0.999)
                continue;
            if (!shaped.TryGetValue(solid, out var done))
            {
                done = solid;
                bool door = BayDoorSpans.IsDoorZone(v.ZoneId);
                List<Vec2d>? section = null;
                if (door && lozenge.SideHalf <= 0)
                {
                    int side = solid.CenterM.Y >= lozenge.CentreY ? 1 : -1;
                    section = lozenge.Door(side, solid.WidthM);
                }
                else if (solid.Form == SolidForm.Cuboid && !solid.Elliptic)
                {
                    double y = solid.CenterM.Y, z = solid.CenterM.Z, w = solid.WidthM / 2, h = solid.HeightM / 2;
                    var box = new List<Vec2d> { new(y + w, z - h), new(y + w, z + h), new(y - w, z + h), new(y - w, z - h) };
                    var cut = ClipConvex(box, lozenge.Outline());
                    // Wholly inside, the box stays a box.
                    if (cut.Count >= 3 && Math.Abs(PolygonArea(cut) - 4 * w * h) > 1e-9 * Math.Max(1, 4 * w * h))
                        section = cut;
                }
                if (section != null)
                {
                    // To the solid's own frame: across is to port of its axis (its axis aft to fore, -Y across when turned about).
                    double sign = solid.AxisM.X > 0 ? 1 : -1;
                    var own = CounterClockwise(section.Select(p => new Vec2d((p.X - solid.CenterM.Y) * sign, p.Y - solid.CenterM.Z)).ToList());
                    done = solid with { Section = own };
                }
                shaped[solid] = done;
            }
            if (ReferenceEquals(done, solid))
                continue;
            var next = v with { Solid = done };
            volumes[i] = next;
            if (storedVolumes.Remove(v))
                storedVolumes.Add(next);
        }
    }

    /// <summary>
    /// The opening each open door leaves in the hull's skin (<see cref="HullBody3D.Openings"/>): its span along the ship, round the
    /// side from below its lower edge to above its upper one (the lozenge's flats' ends with the armour and the bulkhead gap round
    /// them). A cargo hold's hatch (no lozenge) opens over its own height in the hold's flat wall.
    /// </summary>
    static List<HullOpening>? Openings(List<BayDoorSpan> doors, List<Lozenge> lozenges, double marginM)
    {
        if (doors.Count == 0)
            return null;
        var byId = lozenges.ToDictionary(l => l.SlotId, StringComparer.Ordinal);
        var openings = new List<HullOpening>();
        foreach (var d in doors)
        {
            if (d.Kind == BayDoorKind.ShuttleSplit)
            {
                if (!byId.TryGetValue(d.SlotId, out var l))
                    continue;
                double y = l.CentreY + d.Side * (l.K * l.HalfWidth + marginM);
                openings.Add(new HullOpening(d.SlotId, d.ZoneId, d.MinX, d.MaxX, d.Side,
                    new Vec2d(y, l.CentreZ - l.HalfHeight - marginM), new Vec2d(y, l.CentreZ + l.HalfHeight + marginM))
                {
                    SplitDoor = true,
                    Leaves = Math.Max(1, d.Leaves),
                });
                continue;
            }
            // A cargo hold's hatch (shuttlebay rework 1219): in its flat side wall, its own height about the hold's middle.
            double half = (d.HeightM ?? BayDoorSpans.CargoDoorHeightM) / 2, wall = d.Side * (d.DoorY + marginM);
            openings.Add(new HullOpening(d.SlotId, d.ZoneId, d.MinX, d.MaxX, d.Side,
                new Vec2d(wall, d.CentreZ - half), new Vec2d(wall, d.CentreZ + half)));
        }
        return openings.Count > 0 ? openings : null;
    }

    /// <summary><paramref name="polygon"/> clipped to the convex counter-clockwise <paramref name="clip"/> (Sutherland-Hodgman).</summary>
    internal static List<Vec2d> ClipConvex(List<Vec2d> polygon, List<Vec2d> clip)
    {
        var result = polygon;
        for (int i = 0; i < clip.Count && result.Count > 0; i++)
        {
            var a = clip[i];
            var b = clip[(i + 1) % clip.Count];
            double Side(Vec2d p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            var input = result;
            result = new List<Vec2d>();
            for (int j = 0; j < input.Count; j++)
            {
                var p = input[j];
                var q = input[(j + 1) % input.Count];
                double sp = Side(p), sq = Side(q);
                if (sp >= 0)
                    result.Add(p);
                if ((sp >= 0) != (sq >= 0))
                {
                    double f = sp / (sp - sq);
                    result.Add(new Vec2d(p.X + (q.X - p.X) * f, p.Y + (q.Y - p.Y) * f));
                }
            }
        }
        // A corner of the polygon on a side of the clip comes out twice.
        for (int i = result.Count - 1; i >= 0 && result.Count > 1; i--)
        {
            var next = result[(i + 1) % result.Count];
            if (Math.Abs(result[i].X - next.X) < 1e-9 && Math.Abs(result[i].Y - next.Y) < 1e-9)
                result.RemoveAt(i);
        }
        return result;
    }

    /// <summary>The signed area of a polygon, positive counter-clockwise.</summary>
    internal static double PolygonArea(IReadOnlyList<Vec2d> polygon)
    {
        double sum = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            var p = polygon[i];
            var q = polygon[(i + 1) % polygon.Count];
            sum += p.X * q.Y - q.X * p.Y;
        }
        return sum / 2;
    }

    static List<Vec2d> CounterClockwise(List<Vec2d> polygon)
    {
        if (PolygonArea(polygon) < 0)
            polygon.Reverse();
        return polygon;
    }

    /// <summary>
    /// Whether an outline edge from y0 to y1 runs straight fore-aft: the same |Y| to within <see cref="StraightToleranceM"/> (the
    /// contoured outline's ends can differ by rounding).
    /// </summary>
    internal static bool Straight(double y0, double y1) => Math.Abs(y0 - y1) <= StraightToleranceM;

    /// <summary>See <see cref="Straight"/>, m.</summary>
    internal const double StraightToleranceM = 1e-9;

    /// <summary>
    /// The armour plates: each edge of the (counter-clockwise) outline lined with a plate <paramref name="t"/> thick on its inside.
    /// A slanted edge is cut into pieces; each piece is the box round its stretch of plate. Over an open bay door
    /// (<paramref name="doors"/>, <see cref="BayDoorSpans.Stretches"/>) an edge on the door's side is left out, straight, slanted or
    /// curved alike; the stretches either side stand (a slanted one cut into its pieces).
    /// </summary>
    static void AddArmor(List<SceneBlock> blocks, Polygon2 outline, double t, double depth, MaterialProfile armor, List<BayDoorSpan> doors)
    {
        var v = outline.Vertices;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            var edge = q - p;
            double length = edge.Length;
            if (!(length > 0))
                continue;
            // Inward is to the left of a counter-clockwise edge.
            var inward = new Vec2(-edge.Y / length, edge.X / length);
            bool slanted = edge.X != 0 && !Straight(p.Y, q.Y);
            var pieces = new List<(Vec2 A, Vec2 B)>();
            foreach (var (from, to) in BayDoorSpans.Stretches(p, q, doors))
            {
                var a0 = p + edge * from;
                var b0 = p + edge * to;
                int n = slanted ? Math.Clamp((int)Math.Ceiling((to - from) * length / SlantPieceM), 1, MaxSlantPieces) : 1;
                for (int k = 0; k < n; k++)
                    pieces.Add((a0 + (b0 - a0) * ((double)k / n), a0 + (b0 - a0) * ((double)(k + 1) / n)));
            }
            for (int k = 0; k < pieces.Count; k++)
            {
                var (a, b) = pieces[k];
                var corners = new[] { a, b, a + inward * t, b + inward * t };
                double minX = corners.Min(c => c.X), minY = corners.Min(c => c.Y);
                var bounds = new Rect2d(minX, minY, corners.Max(c => c.X) - minX, corners.Max(c => c.Y) - minY);
                string id = pieces.Count > 1 ? $"{ArmorPrefix}{i}.{k}" : $"{ArmorPrefix}{i}";
                blocks.Add(new SceneBlock(id, BlockShape.Rectangle, bounds, armor.Key, BondKind.Welded, BlockContents.Armor,
                    (b - a).Length * t * depth * armor.DensityKgM3, t));
            }
        }
    }

    /// <summary>
    /// The blocks of one component laid out by <paramref name="shape"/>: a block per zone with structure, and one per contents
    /// zone holding stored goods; and each block's 3D volume in <paramref name="volumes"/>, its zone's solid
    /// (<see cref="ZoneSolids.Heights"/>, capped at the hull's diameter, 4/π × <paramref name="depth"/>; the slice's depth is the column
    /// height when the component has no volume).
    /// </summary>
    internal static void AddComponent(List<SceneBlock> blocks, ISet<SceneBlock> stored, List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes,
        IDictionary<string, MaterialProfile> materials, MaterialTable table, ModDataStore data,
        CargoStorageDB? cargo, SlotPlacement placement, ComponentDesign component, ComponentShapeSpec shape, double depth, double? capM = null)
    {
        if (shape.Zones.Count == 0)
            shape = ComponentShapes.Default(component.ResourceCosts);
        // On hull sections a solar array stands unfolded, a zone for each solid.
        var array = placement.Pose != null ? Pulsar4X.Ships.Hulls.SolarArrayModel.Of(component, placement.Fit?.CollarM ?? 0) : null;
        var unfolded = array?.Solids();
        if (array != null)
            shape = array.Shape(shape);
        // Job solar-mounts-layout-1219: a panel on the hull's spine is built as the wing it is (its span across the plan, its gimbal
        // to starboard of it), then stood upright on its root (Upright); its plan blocks are the thin strip it shows from above.
        // Job mount-roll-thirds-1220: a sensor or scanner on the spine is built lying as it would on the bow (its own length along the
        // ship, its sensing face fore), then pitched (Pitch) so that face points straight up (dorsal) or down (ventral), its aft end,
        // its root, on the hull.
        bool fin = placement.OnSpine && SpineMounts.IsFin(ShipDesignLayout.CategoryOf(component));
        // Item 47 R3: a Command Room mounted dorsal lies on the hull's top as it is (SpineMounts.SizeOf), not pitched.
        bool pitched = placement.OnSpine && !fin && !shape.Placement.Faces.HasFlag(ShapeFaces.Dorsal);
        // Job mount-roll-thirds-1220: a panel of a ring at an angle is built as the same wing, its span its own (Span), then rolled.
        var wing = fin
            ? placement with { RectM = new RectM(placement.RectM.Centre.X, 0, placement.RectM.Length, placement.Span), RotationDeg = 0, TiltDeg = 0, ZM = 0 }
            : pitched
                ? placement with { RectM = new RectM(placement.RectM.Centre.X, 0, placement.HeightM, placement.RectM.Width), RotationDeg = 0, TiltDeg = 0, ZM = 0 }
                : placement;
        // A part of a ship built from hull sections is built at its own size at the origin, made to fit its place (HullFit.Apply), then
        // stood where it was put (HullPose.Apply).
        var section = Pulsar4X.Ships.Hulls.SectionShape.Of(component);
        Pulsar4X.Ships.Hulls.HullPose? pose = placement.Pose is { } stood ? Pulsar4X.Ships.Hulls.HullPose.Of(stood) : null;
        if (pose != null)
        {
            var own = ShipDesignLayout.OwnSizeOf(component, data);
            wing = placement with { RectM = new RectM(0, 0, own.LengthM, own.WidthM), RotationDeg = 0, TiltDeg = 0, ZM = 0, HeightM = own.HeightM };
        }
        var (lengthM, widthM) = Envelope(wing);
        bool thruster = component.HasAttribute<NewtonionThrustAtb>();
        var forms = shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToList();
        // A missile's sections: no solid taller than its body (the slice is πD/4 deep). A ship's parts: no cap (capM infinite), each
        // part at its own shape, holding its design volume (job component-shapes; at least the smallest slot's volume).
        double cap = capM ?? depth * 4 / Math.PI;
        bool capped = !double.IsPositiveInfinity(cap);
        double ownVolume = capped ? component.VolumePerUnit : ShipDesignLayout.OwnVolumeOf(component, shape, forms);
        var heights = ZoneSolids.Heights(shape, forms, lengthM, widthM, ownVolume, cap, depth);
        // Inside out (all-in-3d phase B), for a missile's stores: the contents solid holds the store's volume and the walls stand
        // round it, so the solids are sized from the contents, not the design volume; they hold less only where they meet the cap.
        // A ship's store is its design volume (ShipDesignLayout.OwnVolumeOf); its goods fill part of the contents zone (below).
        int contentsZone = shape.Zones.FindIndex(z => z.Contents != null);
        if (capped && contentsZone >= 0 && component.TryGetAttribute<CargoStorageAtb>(out var store) && store.MaxVolume > 0)
        {
            double volume = component.VolumePerUnit > 0 ? component.VolumePerUnit : store.MaxVolume;
            for (int pass = 0; pass < 6; pass++)
            {
                double held = ZoneSolids.SectionM2(shape.Zones[contentsZone], forms[contentsZone], lengthM, widthM) * heights[contentsZone];
                if (!(held > 0) || Math.Abs(held - store.MaxVolume) <= 1e-6 * store.MaxVolume)
                    break;
                volume *= store.MaxVolume / held;
                var next = ZoneSolids.Heights(shape, forms, lengthM, widthM, volume, cap, depth);
                if (next.SequenceEqual(heights))
                    break; // at the cap
                heights = next;
            }
        }
        var zoneMasses = ZoneMassNormalizer.Normalize(shape, component.ResourceCosts).Zones;
        double structureTotal = zoneMasses.Sum(z => (double)z.Total);
        // With no resource costs at all the whole mass goes where the normaliser puts unclaimed resources.
        int fallbackZone = Math.Max(0, shape.Zones.FindIndex(z => z.Contents == null));
        var goods = StoredGoods(table, cargo, component, 1);

        for (int i = 0; i < shape.Zones.Count; i++)
        {
            var zone = shape.Zones[i];
            var zoneMass = zoneMasses[i];
            var bounds = ZoneBounds(placement, zone);
            // A hull section is a hollow tube to a damage engine, whatever its size over its volume.
            var solid = section != null ? Pulsar4X.Ships.Hulls.HullSectionModels.Envelope(section, i, shape.Zones.Count, component.VolumePerUnit) is var tube
                ? tube with { CenterM = tube.CenterM + new Vec3d(wing.RectM.Centre.X, wing.RectM.Centre.Y, wing.ZM) } : null!
                : unfolded != null ? unfolded[i]
                : ZoneSolids.Of(wing, zone, forms[i], heights[i]);
            if (pose is { } at)
                solid = at.Apply(placement.Fit is { } fit ? fit.Apply(solid, new Vec3d(wing.RectM.Length, wing.RectM.Width, wing.HeightM)) : solid);
            else if (fin)
                solid = Upright(solid, placement);
            else if (pitched)
                solid = Pitch(solid, placement);
            double mass = structureTotal > 0 ? component.MassPerUnit * zoneMass.Total / structureTotal
                : i == fallbackZone ? (double)component.MassPerUnit : 0;
            if (mass > 0 || (structureTotal <= 0 && i == fallbackZone))
            {
                // One block per material, so each burns (or not) as itself: laid one after the other along the zone by volume
                // share, as a bipropellant's contents are, in the plan by length and in 3D cut where the solid's volume matches.
                IReadOnlyList<(MaterialProfile Material, double MassShare, double VolumeShare)> parts = ShipSceneCache.Structure(table, data, zoneMass, component)
                    ?? (IReadOnlyList<(MaterialProfile, double, double)>)StructureParts(table, data, zoneMass, component);
                double from = 0, cut = 0;
                foreach (var (material, massShare, volumeShare) in parts)
                {
                    var piece = new ShapeZone
                    {
                        Id = zone.Id, Side = zone.Side, Op = zone.Op, X = zone.X + zone.W * from, W = zone.W * volumeShare, H = zone.H,
                        Thickness = zone.Thickness, Bond = zone.Bond, Stretch = zone.Stretch, Contents = zone.Contents, Form = zone.Form,
                    };
                    from += volumeShare;
                    materials[material.Key] = material;
                    var block = Block(placement, parts.Count > 1 ? piece : zone, parts.Count > 1 ? ZoneBounds(placement, piece) : bounds,
                        material.Key, ContentsOf(zone), mass * massShare);
                    blocks.Add(block);
                    double next = parts.Count > 1 && from < 1 - 1e-12 ? ZoneSolids.CutAt(solid, from) : 1;
                    volumes.Add(ZoneSolids.Module(block, zone.Id, solid, cut, next));
                    cut = next;
                }
            }
            if (zone.Contents != null && goods != null)
            {
                // The goods fill the zone from its aft end as far as the store is full (a full store fills it; the tank itself
                // never changes size). A bipropellant's fuel and oxidiser lie one after the other, aft to fore, each over its volume
                // share: in the plan by length, in 3D cut where the solid's volume matches.
                double fill = FillOf(goods, component);
                double from = 0, cut = 0;
                foreach (var part in goods)
                {
                    var piece = new ShapeZone { Side = zone.Side, X = zone.X + zone.W * fill * from, W = zone.W * fill * part.VolumeShare, H = zone.H };
                    from += part.VolumeShare;
                    materials[part.Material.Key] = part.Material;
                    var contents = new SceneBlock(placement.SlotId, BlockShape.Rectangle, ZoneBounds(placement, piece),
                        part.Material.Key, BondKind.Loose, part.Kind, part.Mass);
                    blocks.Add(contents);
                    stored.Add(contents);
                    double next = from < 1 - 1e-12 || fill < 1 - 1e-12 ? ZoneSolids.CutAt(solid, fill * Math.Min(1, from)) : 1;
                    var volume = ZoneSolids.Module(contents, zone.Id, solid, cut, next);
                    cut = next;
                    volumes.Add(volume);
                    storedVolumes.Add(volume);
                }
                goods = null; // the goods go in the first contents zone
            }
        }
    }

    /// <summary>
    /// Job solar-mounts-layout-1219: <paramref name="solid"/>, a zone of a spine panel built as a wing lying in the plan along
    /// <paramref name="placement"/>'s centreline (its span to port), turned a quarter turn about the ship's axis so the span
    /// rises (dorsal) or hangs (ventral) from its root, and raised to the placement's height. Its axis stays along the ship.
    /// </summary>
    internal static ZoneSolid3D Upright(ZoneSolid3D solid, SlotPlacement placement)
    {
        if (placement.RadialDeg is double deg)
            return Roll(solid, deg, new Vec3d(0, placement.RectM.Centre.Y, placement.ZM));
        int sign = placement.Spine == SpineMount.Ventral ? -1 : 1;
        var c = solid.CenterM;
        // Dorsal: port (+Y) turns up (+Z) and up turns to starboard; ventral the other way.
        var centre = new Vec3d(c.X, -sign * c.Z, sign * c.Y + placement.ZM);
        return solid with
        {
            CenterM = centre,
            WidthM = solid.HeightM,
            HeightM = solid.WidthM,
            Section = solid.Section?.Select(p => new Vec2d(-sign * p.Y, sign * p.X)).ToList(),
        };
    }

    /// <summary>
    /// Job mount-roll-thirds-1220: <paramref name="solid"/>, a zone of a panel of a ring built as a wing lying in the plan on the
    /// centreline (its span to port), rolled about the ship's X axis by <paramref name="deg"/> so its span points out along that
    /// direction (0 port, 90 up), then moved by <paramref name="offset"/> (its middle's place across and up). Its axis stays along
    /// the ship; its section across the axis turns with it (<see cref="ZoneSolid3D.Section"/>: the zone's box, or ellipse, turned),
    /// and its width and height become that turned section's box.
    /// </summary>
    internal static ZoneSolid3D Roll(ZoneSolid3D solid, double deg, Vec3d offset)
    {
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        var p = solid.CenterM;
        var centre = new Vec3d(p.X, p.Y * c - p.Z * s + offset.Y, p.Y * s + p.Z * c + offset.Z);
        if (solid.Form is not (SolidForm.Cuboid or SolidForm.Cylinder))
            return solid with { CenterM = centre };
        // The section across the axis (across to port, up), turned: across is +Y and up +Z for a wing along +X, -Y and +Z along -X.
        double flip = solid.AxisM.X < 0 ? -1 : 1;
        double hw = solid.WidthM / 2, hh = solid.HeightM / 2;
        bool round = solid.Form == SolidForm.Cylinder || solid.Elliptic;
        var section = solid.Section?.ToList() ?? (round
            ? Enumerable.Range(0, SolidMeshes.RingSegments).Select(k => new Vec2d(hw * Math.Cos(2 * Math.PI * k / SolidMeshes.RingSegments), hh * Math.Sin(2 * Math.PI * k / SolidMeshes.RingSegments))).ToList()
            : new List<Vec2d> { new(hw, -hh), new(hw, hh), new(-hw, hh), new(-hw, -hh) });
        var turned = section.Select(q =>
        {
            double y = flip * q.X, z = q.Y;
            double ty = y * c - z * s, tz = y * s + z * c;
            return new Vec2d(flip * ty, tz);
        }).ToList();
        return solid with
        {
            CenterM = centre,
            WidthM = turned.Max(q => q.X) - turned.Min(q => q.X),
            HeightM = turned.Max(q => q.Y) - turned.Min(q => q.Y),
            Section = turned,
        };
    }

    /// <summary>
    /// Job mount-roll-thirds-1220: <paramref name="solid"/>, a zone of a sensor or scanner on the spine built lying along the ship on
    /// the centre plane (its sensing face fore, centred on <paramref name="placement"/>'s spot along the ship), pitched a quarter turn
    /// about the ship's Y axis through its middle so its fore end points straight up (dorsal, +Z) or down (ventral, -Z), and raised
    /// (or lowered) to the placement's height. Its width stays across the ship; its old up turns to aft (dorsal) or fore (ventral),
    /// as its frame then has it (<see cref="ZoneSolids.Frame"/>), so its section and its size keep.
    /// </summary>
    internal static ZoneSolid3D Pitch(ZoneSolid3D solid, SlotPlacement placement)
    {
        int sign = placement.Spine == SpineMount.Ventral ? -1 : 1;
        var c = solid.CenterM;
        double x0 = placement.RectM.Centre.X, along = c.X - x0;
        var a = solid.AxisM;
        return solid with
        {
            CenterM = new Vec3d(x0 - sign * c.Z, c.Y, sign * along + placement.ZM),
            AxisM = new Vec3d(-sign * a.Z, a.Y, sign * a.X),
        };
    }

    /// <summary>
    /// Job solar-mounts-layout-1219: each spine panel's solids moved up (dorsal) or down (ventral) so its root stands the style's
    /// external standoff plus <see cref="SpineMounts.ClearanceM"/> off the 3D <paramref name="hull"/> as built (its stations' highest
    /// point over the panel's length, bay boxes and wrapped parts included), not the layout's reckoning of it.
    /// </summary>
    internal static void HangSpinePanels(List<ModuleVolume3D> volumes, ShipLayout layout, HullBody3D hull, double standoffM, IReadOnlySet<string>? halfSunk = null)
    {
        foreach (var slot in layout.Slots.Where(s => s.OnSpine))
        {
            Vec3d lift;
            if (slot.RadialDeg is double deg)
            {
                // Job mount-roll-thirds-1220: a panel at an angle moves out (or in) along its direction until its root stands as far
                // off the hull's skin there.
                double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
                double thickness = Math.Abs(s) >= Math.Abs(c) ? (slot.RectM.Width - Math.Abs(c) * slot.SpanM) / Math.Abs(s) : (slot.HeightM - Math.Abs(s) * slot.SpanM) / Math.Abs(c);
                double reach = SkinAlong(hull, slot.RectM.MinX, slot.RectM.MaxX, deg, Math.Max(0, thickness) / 2);
                double move = reach + Math.Max(0, standoffM) + SpineMounts.ClearanceM + slot.SpanM / 2 - (slot.RectM.Centre.Y * c + slot.ZM * s);
                if (Math.Abs(move) < 1e-9)
                    continue;
                lift = new Vec3d(0, c * move, s * move);
            }
            else
            {
                int sign = slot.Spine == SpineMount.Ventral ? -1 : 1;
                double top = HullTopAt(hull, slot.RectM.MinX, slot.RectM.MaxX, sign);
                // Item 47 R3: a dorsal Command Room sits half sunk, its centre on the hull's top.
                bool sunk = halfSunk != null && halfSunk.Contains(slot.SlotId) && slot.Spine == SpineMount.Dorsal;
                double shift = (sunk ? top : sign * (top + Math.Max(0, standoffM) + SpineMounts.ClearanceM + slot.HeightM / 2)) - slot.ZM;
                if (Math.Abs(shift) < 1e-9)
                    continue;
                lift = new Vec3d(0, 0, shift);
            }
            for (int i = 0; i < volumes.Count; i++)
            {
                var v = volumes[i];
                if (v.SlotId != slot.SlotId)
                    continue;
                volumes[i] = v with { CenterM = v.CenterM + lift, Solid = v.Solid is { } solid ? solid with { CenterM = solid.CenterM + lift } : null };
            }
        }
    }

    /// <summary>
    /// Job mount-roll-thirds-1220: how far out from the ship's axis the 3D hull's skin reaches, from <paramref name="minX"/> to
    /// <paramref name="maxX"/> (at both ends and every station between, as drawn, <see cref="HullSection.Ring"/>), under a panel
    /// pointing out along <paramref name="deg"/> (0 port, 90 up) whose root edge lies <paramref name="halfThicknessM"/> either side
    /// of that line: the distance along it at which both corners of the root are on or outside the skin.
    /// </summary>
    public static double SkinAlong(HullBody3D hull, double minX, double maxX, double deg, double halfThicknessM)
    {
        double a = deg * Math.PI / 180;
        double reach = 0;
        foreach (double x in hull.Stations.Select(st => st.XM).Where(x => x > minX && x < maxX).Append(minX).Append(maxX))
        {
            var ring = HullSection.Ring(hull, x);
            double Skin(double angle) => HullSection.Crossing(ring, Math.Cos(angle), Math.Sin(angle))?.Skin ?? 0;
            double rho = Skin(a);
            foreach (double o in new[] { -halfThicknessM, halfThicknessM })
            {
                // The corner rho * d + o * n: the skin along the ray through it, then rho for which the corner is that far out.
                double guess = rho;
                for (int i = 0; i < 3; i++)
                {
                    double r = Skin(a + Math.Atan2(o, Math.Max(1e-9, guess)));
                    guess = Math.Sqrt(Math.Max(0, r * r - o * o));
                }
                rho = Math.Max(rho, guess);
            }
            reach = Math.Max(reach, rho);
        }
        return reach;
    }

    /// <summary>The 3D hull's highest half-height from <paramref name="minX"/> to <paramref name="maxX"/>: at both ends and every station between.
    /// A moulded hull (<see cref="HullBody3D.Mould"/>) is measured on its centreline, above (<paramref name="sign"/> +1) or below (-1).</summary>
    public static double HullTopAt(HullBody3D hull, double minX, double maxX, int sign = 1)
    {
        if (hull.Mould is { Count: > 0 })
        {
            double TopAt(double x)
            {
                var ring = HullSection.Ring(hull, x);
                return sign * ring[sign > 0 ? ring.Length / 4 : 3 * ring.Length / 4].Z;
            }
            double highest = Math.Max(TopAt(minX), TopAt(maxX));
            foreach (var st in hull.Stations.Where(st => st.XM > minX && st.XM < maxX))
                highest = Math.Max(highest, TopAt(st.XM));
            return highest;
        }
        double top = Math.Max(HullHalvesAt(hull, minX).HalfHeight, HullHalvesAt(hull, maxX).HalfHeight);
        foreach (var st in hull.Stations.Where(st => st.XM > minX && st.XM < maxX))
            top = Math.Max(top, st.HalfHeightM);
        return top;
    }

    /// <summary>
    /// How full <paramref name="component"/>'s store is, 0..1: its goods' volume (each at its own density) over the volume it holds.
    /// The share of its contents zone the goods fill.
    /// </summary>
    internal static double FillOf(List<StoredPart> goods, ComponentDesign component)
    {
        if (!component.TryGetAttribute<CargoStorageAtb>(out var atb) || !(atb.MaxVolume > 0))
            return 1;
        double volume = goods.Sum(g => g.Material.DensityKgM3 > 0 ? g.Mass / g.Material.DensityKgM3 : 0);
        return Math.Clamp(volume / atb.MaxVolume, 0, 1);
    }

    /// <summary>
    /// What a storage component holds: its share (by capacity) of the ship's store of its type, as one or two contents blocks,
    /// each with its mass, its goods blended by mass into one profile, and its share of the contents' volume (by the profiles'
    /// densities). Null when it stores nothing.
    /// <para>A bipropellant (a resource with a <see cref="ProcessedMaterialBlueprint.Composition"/>: methalox, hydrolox, rp-1)
    /// is stored as its parts: its fuel (methane, LH2, kerosene) goes with the store's other goods into the first block, its
    /// oxidiser (LOX, a PartMat marked Oxidiser) into a second block of its own. A store without one is one block, as
    /// before. The two blocks hold the store's whole mass; the caller lays them side by side in the contents zone, the first
    /// aft (below, in a colony) and the oxidiser fore (above), each over its volume share.</para>
    /// </summary>
    internal static List<StoredPart>? StoredGoods(MaterialTable table, CargoStorageDB? cargo, ComponentDesign component, int count)
    {
        if (cargo == null || !component.TryGetAttribute<CargoStorageAtb>(out var atb)
            || !cargo.TypeStores.TryGetValue(atb.StoreTypeID, out var store) || !(store.MaxVolume > 0))
            return null;
        double share = Math.Clamp(atb.MaxVolume * count / store.MaxVolume, 0, 1);
        var cargoables = store.GetCargoables();
        var data = table.Data;
        // Goods by cargo id, and the parts of bipropellants by PartMat id: fuel parts with the goods, oxidiser parts apart.
        var goods = new Dictionary<string, double>(StringComparer.Ordinal);
        var oxidiser = new Dictionary<string, double>(StringComparer.Ordinal);
        var parts = new HashSet<string>(StringComparer.Ordinal);
        // The resources (cargo ids) each side holds some of, with the resource's whole mass in this store's share.
        var goodsResources = new Dictionary<string, double>(StringComparer.Ordinal);
        var oxidiserResources = new Dictionary<string, double>(StringComparer.Ordinal);
        var densities = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, units) in store.CurrentStoreInUnits)
        {
            if (units <= 0 || !cargoables.TryGetValue(id, out var good) || good.MassPerUnit <= 0)
                continue;
            double mass = (double)units * good.MassPerUnit * share;
            if (data.ProcessedMaterials.TryGetValue(good.UniqueID, out var blueprint) && blueprint.Composition is { Count: > 0 } composition
                && composition.Values.Sum() > 0 && composition.Keys.All(data.ParticleMaterials.ContainsKey))
            {
                double sum = composition.Values.Sum();
                foreach (var (partId, fraction) in composition)
                {
                    bool isOxidiser = data.ParticleMaterials[partId].Oxidiser;
                    var side = isOxidiser ? oxidiser : goods;
                    side[partId] = side.GetValueOrDefault(partId) + mass * fraction / sum;
                    (isOxidiser ? oxidiserResources : goodsResources)[good.UniqueID] = mass;
                    parts.Add(partId);
                }
                continue;
            }
            goods[good.UniqueID] = goods.GetValueOrDefault(good.UniqueID) + mass;
            goodsResources[good.UniqueID] = goods[good.UniqueID];
            densities[good.UniqueID] = good.VolumePerUnit > 0 ? good.MassPerUnit / good.VolumePerUnit : 0;
        }

        var kind = atb.StoreTypeID == ShipDesignLayout.FuelStoreTypeId ? BlockContents.Fuel : BlockContents.Cargo;
        var blocks = new List<StoredPart>();
        foreach (var (side, resources) in new[] { (goods, goodsResources), (oxidiser, oxidiserResources) })
        {
            double mass = side.Values.Where(m => m > 0).Sum();
            if (!(mass > 0))
                continue;
            // One good is its own profile; several are blended by mass.
            var profile = DamageMaterials.FromShape(CompositeMaterialBuilder.Blend(side,
                id => parts.Contains(id) ? table.PartMatProfile(id) : table.ContentsProfileOf(id, densities[id])));
            blocks.Add(new StoredPart(kind, mass, profile, mass / profile.DensityKgM3, resources));
        }
        double volume = blocks.Sum(b => b.VolumeShare);
        if (blocks.Count == 0 || !(volume > 0))
            return null;
        return blocks.Select(b => b with { VolumeShare = b.VolumeShare / volume }).ToList();
    }

    /// <summary>
    /// The structure of a ship component's zone, one plain material at a time (all-in-3d phase A): each of its resources with a
    /// physics profile (PartMat), in ordinal id order, with its share of the zone's mass and of its volume (mass over density), from
    /// the rounded mass fractions (<see cref="CompositeMaterialBuilder.RoundedFractions"/>, so a trace is folded into the rest).
    /// The generic component material alone when none has a profile. Resources without a profile are left out, as in the blend.
    /// </summary>
    internal static List<(MaterialProfile Material, double MassShare, double VolumeShare)> StructureParts(MaterialTable table, ModDataStore data,
        ZoneMass zoneMass, ComponentDesign component)
    {
        var known = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, mass) in zoneMass.Masses)
            if (mass > 0 && MaterialTable.PartMatIdOf(data, id) != null)
                known[id] = mass;
        if (known.Count == 0)
            return new() { (DamageMaterials.ForComponent(component, table), 1, 1) };
        var parts = CompositeMaterialBuilder.RoundedFractions(known)
            .OrderBy(f => f.Id, StringComparer.Ordinal)
            .Select(f => (Material: DamageMaterials.FromShape(table.ProfileOf(f.Id)), MassShare: f.Fraction))
            .ToList();
        double volume = parts.Sum(p => p.MassShare / p.Material.DensityKgM3);
        return parts.Select(p => (p.Material, p.MassShare, p.MassShare / p.Material.DensityKgM3 / volume)).ToList();
    }

    /// <summary>The structure of a zone: its resources with a physics profile, blended; the generic component blend when none has one.</summary>
    internal static MaterialProfile StructureMaterial(MaterialTable table, ModDataStore data, ZoneMass zoneMass, ComponentDesign component)
    {
        var known = new ZoneMass(zoneMass.Zone);
        foreach (var (id, mass) in zoneMass.Masses)
        {
            if (mass > 0 && MaterialTable.PartMatIdOf(data, id) != null)
                known.Masses[id] = mass;
        }
        return known.Total > 0 ? DamageMaterials.FromShape(table.ForZone(known)) : DamageMaterials.ForComponent(component, table);
    }

    internal static SceneBlock Block(SlotPlacement placement, ShapeZone zone, Rect2d bounds, string materialKey, BlockContents contents, double mass)
    {
        var (lengthM, widthM) = Envelope(placement);
        var bond = zone.Bond switch
        {
            ZoneBond.Loose => BondKind.Loose,
            ZoneBond.Bolted => BondKind.Bolted,
            _ => BondKind.Welded,
        };
        return zone.Op switch
        {
            ZoneOp.Shell => new SceneBlock(placement.SlotId, BlockShape.RectangleShell, bounds, materialKey, bond, contents, mass,
                ThicknessM: zone.Thickness * Math.Min(lengthM, widthM)),
            ZoneOp.Disc or ZoneOp.Bell => new SceneBlock(placement.SlotId, BlockShape.Circle, bounds, materialKey, bond, contents, mass,
                RadiusM: Math.Min(bounds.Width, bounds.Height) / 2),
            _ => new SceneBlock(placement.SlotId, BlockShape.Rectangle, bounds, materialKey, bond, contents, mass),
        };
    }

    /// <summary>What a structural zone holds, from its Contents word; a shell with none is structure, anything else solid.</summary>
    internal static BlockContents ContentsOf(ShapeZone zone) => zone.Contents switch
    {
        null => zone.Op == ZoneOp.Shell ? BlockContents.Structure : BlockContents.Solid,
        "crew" => BlockContents.Crew,
        "fuel" => BlockContents.Fuel,
        "cargo" => BlockContents.Cargo,
        "coolant" => BlockContents.Coolant,
        "explosive" or "ordnance" => BlockContents.Explosive,
        "electronics" => BlockContents.Electronics,
        "machinery" => BlockContents.Machinery,
        _ => BlockContents.Solid,
    };

    /// <summary>The component's own length (along its X) and width before the placement's rotation.</summary>
    internal static (double LengthM, double WidthM) Envelope(SlotPlacement placement)
        => placement.RotationDeg is 90 or 270 ? (placement.RectM.Width, placement.RectM.Length) : (placement.RectM.Length, placement.RectM.Width);

    /// <summary>
    /// A zone's rectangle in the ship frame. In the component's own frame u runs aft to fore (zone X is from the aft end) and v
    /// starboard to port; the frame is turned counter-clockwise by the placement's rotation and centred on its rectangle.
    /// </summary>
    internal static Rect2d ZoneBounds(SlotPlacement placement, ShapeZone zone)
    {
        var (lengthM, widthM) = Envelope(placement);
        double u0 = (zone.X - 0.5) * lengthM, u1 = (zone.X + zone.W - 0.5) * lengthM;
        double h = zone.H * widthM;
        var (v0, v1) = zone.Side switch
        {
            ShapeSide.Port => (widthM / 2 - h, widthM / 2),
            ShapeSide.Starboard => (-widthM / 2, -widthM / 2 + h),
            _ => (-h / 2, h / 2),
        };
        (double X, double Y) turn(double u, double v) => placement.RotationDeg switch
        {
            90 => (-v, u),
            180 => (-u, -v),
            270 => (v, -u),
            _ => (u, v),
        };
        var a = turn(u0, v0);
        var b = turn(u1, v1);
        var c = placement.RectM.Centre;
        double minX = Math.Min(a.X, b.X), minY = Math.Min(a.Y, b.Y);
        if (placement.TiltDeg != 0)
        {
            // A part at a free angle (designer overhaul Q5): the zone's corners turned by the tilt about the part's centre; its box.
            double rad = placement.TiltDeg * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
            double maxX = Math.Max(a.X, b.X), maxY = Math.Max(a.Y, b.Y);
            double lo = double.MaxValue, hi = double.MinValue, loY = double.MaxValue, hiY = double.MinValue;
            foreach (var (x, y) in new[] { (minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY) })
            {
                double tx = x * cos - y * sin, ty = x * sin + y * cos;
                lo = Math.Min(lo, tx);
                hi = Math.Max(hi, tx);
                loY = Math.Min(loY, ty);
                hiY = Math.Max(hiY, ty);
            }
            return new Rect2d(c.X + lo, c.Y + loY, hi - lo, hiY - loY);
        }
        return new Rect2d(c.X + minX, c.Y + minY, Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
    }

    /// <summary>
    /// Each support's four struts in 3D: cylinders along the ship across the gap it spans in the plan, at the corners of the section the
    /// part it holds and the part it stands on share in 3D (their solids' boxes after radial stacking, Y and Z), inset by half a strut,
    /// so the struts join the two parts; where the two share no section, at the corners of a square as wide as the plan width it spans
    /// (no taller than the slice is deep). A radial support's run across the ship (along Y) instead, at the corners of the length and
    /// height the two share (X and Z); with nothing inboard (to the keel), at the corners of the part's own.
    /// </summary>
    static List<ModuleVolume3D> SupportVolumes(List<SupportStrut> supports, List<ModuleVolume3D> volumes, double depth, string materialKey)
    {
        (double MinY, double MaxY, double MinZ, double MaxZ)? Section(string slotId)
        {
            var own = volumes.Where(v => v.SlotId == slotId && v.ZoneId is not ("warp-ring" or "warp-spoke")).ToList();
            if (own.Count == 0)
                return null;
            return (own.Min(v => v.CenterM.Y - v.HalfExtentsM.Y), own.Max(v => v.CenterM.Y + v.HalfExtentsM.Y),
                own.Min(v => v.CenterM.Z - v.HalfExtentsM.Z), own.Max(v => v.CenterM.Z + v.HalfExtentsM.Z));
        }
        var struts = new List<ModuleVolume3D>();
        foreach (var s in supports)
        {
            var r = s.PlanRect;
            double volume = s.StrutAreaM2 * s.LengthM;
            if (s.Spoke is { } spoke)
            {
                // Ship designer 1222b: a ring's spoke, in the ring's section from its hub (or central part) out to its member: two
                // struts along the ship by two side by side across the spoke.
                double len = spoke.LengthM;
                double sy = spoke.ToY - spoke.FromY, sz = spoke.ToZ - spoke.FromZ, sl = Math.Sqrt(sy * sy + sz * sz);
                double uy = sl > 1e-9 ? sy / sl : 0, uz = sl > 1e-9 ? sz / sl : 1;
                double d = Math.Min(s.StrutDiameterM, r.Length / 2);
                double offsetX = Math.Max(0, r.Length / 2 - d / 2);
                double midY = (spoke.FromY + spoke.ToY) / 2, midZ = (spoke.FromZ + spoke.ToZ) / 2;
                foreach (int side in new[] { 1, -1 })
                    foreach (int across in new[] { 1, -1 })
                    {
                        var centre = new Vec3d(r.Centre.X + side * offsetX, midY - uz * across * d, midZ + uy * across * d);
                        struts.Add(new ModuleVolume3D(s.Id, centre, new Vec3d(d / 2, Math.Abs(uy) * len / 2 + d / 2, Math.Abs(uz) * len / 2 + d / 2), materialKey,
                            s.MassKg / ShipSupports.StrutsPerSupport, BlockContents.Structure)
                        {
                            ZoneId = "strut",
                            VolumeM3 = volume,
                            Solid = new ZoneSolid3D(SolidForm.Cylinder, centre, new Vec3d(0, uy, uz), len, d, d, volume),
                        });
                    }
                continue;
            }
            if (s.Radial)
            {
                // Across the ship: spread along X and Z over what the held part and the one it rests on share.
                double d = Math.Min(s.StrutDiameterM, r.Length / 2);
                double minX = r.MinX, maxX = r.MaxX, minZ = -Math.Min(r.Length, depth) / 2, maxZ = Math.Min(r.Length, depth) / 2;
                if (Section(s.ForeSlotId) is { } held)
                {
                    (minZ, maxZ) = (held.MinZ, held.MaxZ);
                    if (s.AftSlotId != null && Section(s.AftSlotId) is { } inboard
                        && Math.Min(held.MaxZ, inboard.MaxZ) - Math.Max(held.MinZ, inboard.MinZ) >= 2 * d)
                        (minZ, maxZ) = (Math.Max(held.MinZ, inboard.MinZ), Math.Min(held.MaxZ, inboard.MaxZ));
                }
                double cx = (minX + maxX) / 2, cz = (minZ + maxZ) / 2;
                double offsetX = Math.Max(0, (maxX - minX) / 2 - d / 2), offsetZ = Math.Max(0, (maxZ - minZ) / 2 - d / 2);
                foreach (int side in new[] { 1, -1 })
                    foreach (int up in new[] { 1, -1 })
                    {
                        var centre = new Vec3d(cx + side * offsetX, r.Centre.Y, cz + up * offsetZ);
                        struts.Add(new ModuleVolume3D(s.Id, centre, new Vec3d(d / 2, r.Width / 2, d / 2), materialKey,
                            s.MassKg / ShipSupports.StrutsPerSupport, BlockContents.Structure)
                        {
                            ZoneId = "strut",
                            VolumeM3 = volume,
                            Solid = new ZoneSolid3D(SolidForm.Cylinder, centre, new Vec3d(0, 1, 0), r.Width, d, d, volume),
                        });
                    }
                continue;
            }
            double dl = Math.Min(s.StrutDiameterM, r.Width / 2);
            double minY = r.MinY, maxY = r.MaxY, minZl = -Math.Min(r.Width, depth) / 2, maxZl = Math.Min(r.Width, depth) / 2;
            if (Section(s.ForeSlotId) is { } fore && s.AftSlotId != null && Section(s.AftSlotId) is { } aft)
            {
                double y0 = Math.Max(fore.MinY, aft.MinY), y1 = Math.Min(fore.MaxY, aft.MaxY);
                double z0 = Math.Max(fore.MinZ, aft.MinZ), z1 = Math.Min(fore.MaxZ, aft.MaxZ);
                if (y1 - y0 >= 2 * dl && z1 - z0 >= 2 * dl)
                    (minY, maxY, minZl, maxZl) = (y0, y1, z0, z1);
            }
            double cy = (minY + maxY) / 2, czl = (minZl + maxZl) / 2;
            double offsetY = Math.Max(0, (maxY - minY) / 2 - dl / 2), offsetZl = Math.Max(0, (maxZl - minZl) / 2 - dl / 2);
            foreach (int side in new[] { 1, -1 })
                foreach (int up in new[] { 1, -1 })
                {
                    var centre = new Vec3d(r.Centre.X, cy + side * offsetY, czl + up * offsetZl);
                    struts.Add(new ModuleVolume3D(s.Id, centre, new Vec3d(r.Length / 2, dl / 2, dl / 2), materialKey,
                        s.MassKg / ShipSupports.StrutsPerSupport, BlockContents.Structure)
                    {
                        ZoneId = "strut",
                        VolumeM3 = volume,
                        Solid = new ZoneSolid3D(SolidForm.Cylinder, centre, new Vec3d(1, 0, 0), r.Length, dl, dl, volume),
                    });
                }
        }
        return struts;
    }

    /// <summary>The share of a warp drive's volume and mass that is its ring (<see cref="AddWarpRings"/>).</summary>
    public const double WarpRingShare = 0.25;

    /// <summary>
    /// Each warp drive's ring, in 3D only: a ring of round beads round the ship's axis at the drive's station, its radius the hull's
    /// widest plus half the cube root of the drive's volume (a bigger drive, a bigger ring), holding <see cref="WarpRingShare"/> of the
    /// drive's solids' volume and mass; the drive's own solids shrink about their centres to hold the rest. A ring that would touch
    /// one already placed moves aft clear of it, so copies at one station stand in a row. A spoke that would run through one of the
    /// <paramref name="outer"/> parts, which stand outside the hull, is left out. The plan and its blocks are unchanged.
    /// </summary>
    static void AddWarpRings(List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes, HullBody3D hull,
        IReadOnlyDictionary<string, ComponentDesign> parts, ISet<string> outer)
    {
        var placed = new List<(double X, double HalfBreadth)>();
        double hullRadius = hull.Stations.Count > 0 ? hull.Stations.Max(st => HullSection.Reach(hull, st)) : hull.DiameterM / 2;
        double shrink = Math.Cbrt(1 - WarpRingShare);
        foreach (var (slotId, component) in parts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!DamageRoles.All(component).Contains(ModuleRole.WarpDrive))
                continue;
            var indices = Enumerable.Range(0, volumes.Count)
                .Where(i => volumes[i].SlotId == slotId && !storedVolumes.Contains(volumes[i]) && volumes[i].Solid != null).ToList();
            if (indices.Count == 0)
                continue;
            var blocks = indices.Select(i => volumes[i]).ToList();
            double held = blocks.Select(b => b.Solid!).Distinct(ReferenceEqualityComparer.Instance).Cast<ZoneSolid3D>().Sum(x => x.VolumeM3);
            double mass = blocks.Sum(b => b.MassKg);
            if (!(held > 0))
                continue;

            var shrunk = new Dictionary<ZoneSolid3D, ZoneSolid3D>(ReferenceEqualityComparer.Instance);
            foreach (int i in indices)
            {
                var old = volumes[i];
                if (!shrunk.TryGetValue(old.Solid!, out var solid))
                {
                    var o = old.Solid!;
                    solid = o with
                    {
                        LengthM = o.LengthM * shrink, WidthM = o.WidthM * shrink, HeightM = o.HeightM * shrink,
                        HollowLengthM = o.HollowLengthM * shrink, HollowWidthM = o.HollowWidthM * shrink,
                        VolumeM3 = o.VolumeM3 * (1 - WarpRingShare),
                    };
                    shrunk[o] = solid;
                }
                // Each block keeps its place in the solid: its centre moves toward the solid's with it.
                var c = old.CenterM;
                var sc = old.Solid!.CenterM;
                volumes[i] = old with
                {
                    CenterM = new Vec3d(sc.X + (c.X - sc.X) * shrink, sc.Y + (c.Y - sc.Y) * shrink, sc.Z + (c.Z - sc.Z) * shrink),
                    HalfExtentsM = new Vec3d(old.HalfExtentsM.X * shrink, old.HalfExtentsM.Y * shrink, old.HalfExtentsM.Z * shrink),
                    Solid = solid,
                    MassKg = old.MassKg * (1 - WarpRingShare),
                    VolumeM3 = old.VolumeM3 * (1 - WarpRingShare),
                };
            }

            double x = (blocks.Min(b => b.CenterM.X - b.HalfExtentsM.X) + blocks.Max(b => b.CenterM.X + b.HalfExtentsM.X)) / 2;
            double radius = hullRadius + 0.5 * Math.Cbrt(Math.Max(0, component.VolumePerUnit));
            double ringVolume = held * WarpRingShare;
            // The tube's radius were the share all ring (a torus 2π²·R·r²); the spokes are that thick round and come out of it,
            // never more than half of it.
            double tube = Math.Sqrt(ringVolume / (2 * Math.PI * Math.PI * radius));
            // Beads 4/3 of a tube radius apart hold a torus's volume between them.
            int beads = Math.Clamp((int)Math.Ceiling(1.5 * Math.PI * radius / tube), 12, 120);
            double r = Math.Cbrt(3 * ringVolume / (4 * Math.PI * beads));
            // A ring moved aft of another sits exactly its spacing away; rounding could make that "touching" again and loop for ever
            // (four drives on the Ob'enn Dropship did), so a ring only moves when it is clearly too close.
            // Clear as drawn (WarpRingModel), so the rings of a ship with several drives do not run into each other.
            double breadth = WarpRingModel.HalfBreadth(radius, r);
            for (int k = 0; k < placed.Count; k++)
                if (Math.Abs(placed[k].X - x) < 1.2 * (placed[k].HalfBreadth + breadth) - 1e-9)
                {
                    x = placed[k].X - 1.2 * (placed[k].HalfBreadth + breadth);
                    k = -1;
                }
            placed.Add((x, breadth));

            var heaviest = blocks.OrderByDescending(b => b.MassKg).First();
            // The spokes: from the ring's tube in to WarpSpokeDepth of the hull's half-width (half-height, up and down) at the ring.
            var (halfWidth, halfHeight) = HullHalvesAt(hull, x);
            var spokes = new List<(Vec3d Centre, bool Across, double Length)>();
            foreach (var (dy, dz) in WarpSpokes)
            {
                double inner = WarpSpokeDepth * (dy != 0 ? halfWidth : halfHeight);
                double length = radius - inner;
                if (length > 0)
                    spokes.Add((new Vec3d(x, dy * (inner + radius) / 2, dz * (inner + radius) / 2), dy != 0, length));
            }
            double spokeDiameter = tube;
            // Ship designer 1224: no spoke through a part standing on the hull (a solar panel, a dorsal scanner), so long as two are left
            // to hold the ring.
            var clear = spokes.Where(sp => !volumes.Any(v => v.SlotId != slotId && outer.Contains(v.SlotId)
                && Math.Abs(v.CenterM.X - sp.Centre.X) < v.HalfExtentsM.X + spokeDiameter / 2
                && Math.Abs(v.CenterM.Y - sp.Centre.Y) < v.HalfExtentsM.Y + (sp.Across ? sp.Length : spokeDiameter) / 2
                && Math.Abs(v.CenterM.Z - sp.Centre.Z) < v.HalfExtentsM.Z + (sp.Across ? spokeDiameter : sp.Length) / 2)).ToList();
            if (clear.Count >= 2)
                spokes = clear;
            double spokesVolume = spokes.Sum(sp => Math.PI / 4 * spokeDiameter * spokeDiameter * sp.Length);
            if (spokesVolume > ringVolume / 2)
            {
                spokeDiameter *= Math.Sqrt(ringVolume / 2 / spokesVolume);
                spokesVolume = ringVolume / 2;
            }
            double spokeShare = ringVolume > 0 ? spokesVolume / ringVolume : 0;
            foreach (var (centre, across, length) in spokes)
            {
                double volume = Math.PI / 4 * spokeDiameter * spokeDiameter * length;
                double spokeMass = mass * WarpRingShare * spokeShare * (spokesVolume > 0 ? volume / spokesVolume : 0);
                // Across the ship a cylinder along Y; up or down a column standing on its round plan section.
                var solid = across
                    ? new ZoneSolid3D(SolidForm.Cylinder, centre, new Vec3d(0, 1, 0), length, spokeDiameter, spokeDiameter, volume)
                    : new ZoneSolid3D(SolidForm.Cuboid, centre, new Vec3d(1, 0, 0), spokeDiameter, spokeDiameter, length, volume) { Elliptic = true };
                var half = across ? new Vec3d(spokeDiameter / 2, length / 2, spokeDiameter / 2) : new Vec3d(spokeDiameter / 2, spokeDiameter / 2, length / 2);
                volumes.Add(new ModuleVolume3D(slotId, centre, half, heaviest.MaterialKey, spokeMass, heaviest.Contents)
                {
                    ZoneId = "warp-spoke",
                    Solid = solid,
                    VolumeM3 = volume,
                });
            }

            // The beads hold the rest of the share.
            double beadsVolume = ringVolume * (1 - spokeShare);
            double beadVolume = beadsVolume / beads;
            double beadRadius = Math.Cbrt(3 * beadVolume / (4 * Math.PI));
            for (int k = 0; k < beads; k++)
            {
                double angle = 2 * Math.PI * k / beads;
                var centre = new Vec3d(x, radius * Math.Cos(angle), radius * Math.Sin(angle));
                volumes.Add(new ModuleVolume3D(slotId, centre, new Vec3d(beadRadius, beadRadius, beadRadius), heaviest.MaterialKey,
                    mass * WarpRingShare * (1 - spokeShare) / beads, heaviest.Contents)
                {
                    ZoneId = "warp-ring",
                    Solid = new ZoneSolid3D(SolidForm.Sphere, centre, new Vec3d(1, 0, 0), 2 * beadRadius, 2 * beadRadius, 2 * beadRadius, beadVolume),
                    VolumeM3 = beadVolume,
                });
            }
        }
    }

    /// <summary>The directions of a warp ring's spokes, (Y, Z): port, top, starboard, bottom.</summary>
    public static readonly (int Y, int Z)[] WarpSpokes = { (1, 0), (0, 1), (-1, 0), (0, -1) };

    /// <summary>How far in a warp ring's spokes reach: this share of the hull's half-width (or half-height) at the ring, through the armour.</summary>
    public const double WarpSpokeDepth = 0.6;

    /// <summary>The hull's half-width and half-height at <paramref name="x"/>, straight between its stations (the nearest end outside them).</summary>
    internal static (double HalfWidth, double HalfHeight) HullHalvesAt(HullBody3D hull, double x)
    {
        var st = hull.Stations;
        if (st.Count == 0)
            return (hull.BeamM / 2, hull.DiameterM / 2);
        if (x <= st[0].XM)
            return (st[0].HalfWidthM, st[0].HalfHeightM);
        for (int i = 1; i < st.Count; i++)
            if (x <= st[i].XM)
            {
                double t = st[i].XM > st[i - 1].XM ? (x - st[i - 1].XM) / (st[i].XM - st[i - 1].XM) : 1;
                return (st[i - 1].HalfWidthM + (st[i].HalfWidthM - st[i - 1].HalfWidthM) * t,
                    st[i - 1].HalfHeightM + (st[i].HalfHeightM - st[i - 1].HalfHeightM) * t);
            }
        return (st[^1].HalfWidthM, st[^1].HalfHeightM);
    }

    /// <summary>
    /// A Round sphere zone (a turret's ball, a sensor's aperture: <see cref="ShapeZone.Round"/>) is a true ball in 3D (designer-fixes
    /// item 8): one diameter, the sphere's volume as it stood, about the same centre. Its zone is square in the component's own
    /// envelope, but a part laid out to another aspect (a sensor's small square slot holding a tall part) stretches it to an
    /// ellipsoid. The zone's blocks scale about the ball's centre with it, so they still tile its box.
    /// </summary>
    static void RoundBalls(List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes, IReadOnlyDictionary<string, ComponentDesign> parts,
        ModDataStore? data)
    {
        var balls = new Dictionary<ZoneSolid3D, ZoneSolid3D>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < volumes.Count; i++)
        {
            var v = volumes[i];
            if (v.Solid is not { Form: SolidForm.Sphere } old || v.ZoneId == null || !parts.TryGetValue(v.SlotId, out var part)
                || !ShipDesignLayout.ShapeOf(part, data).Zones.Any(z => z.Round && z.Id == v.ZoneId))
                continue;
            if (!balls.TryGetValue(old, out var ball))
            {
                double d = Math.Cbrt(old.LengthM * old.WidthM * old.HeightM);
                balls[old] = ball = old with { LengthM = d, WidthM = d, HeightM = d };
            }
            if (ReferenceEquals(ball, old) || old.LengthM <= 0 || old.WidthM <= 0 || old.HeightM <= 0)
                continue;
            // Along the sphere's axis its length; across it, its width and height (job mount-roll-thirds-1220: in its own frame,
            // which may point up, ZoneSolids.Frame).
            var (axis, across, up) = ZoneSolids.Frame(old);
            double SizeAlong(Func<Vec3d, double> world)
            {
                double a = Math.Abs(world(axis)), b = Math.Abs(world(across)), h = Math.Abs(world(up));
                return a >= b && a >= h ? old.LengthM : b >= h ? old.WidthM : old.HeightM;
            }
            double sx = ball.LengthM / SizeAlong(q => q.X), sy = ball.LengthM / SizeAlong(q => q.Y), sz = ball.LengthM / SizeAlong(q => q.Z);
            var c = old.CenterM;
            var placed = v with
            {
                CenterM = new Vec3d(c.X + (v.CenterM.X - c.X) * sx, c.Y + (v.CenterM.Y - c.Y) * sy, c.Z + (v.CenterM.Z - c.Z) * sz),
                HalfExtentsM = new Vec3d(v.HalfExtentsM.X * sx, v.HalfExtentsM.Y * sy, v.HalfExtentsM.Z * sz),
                Solid = ball,
            };
            volumes[i] = placed;
            if (storedVolumes.Remove(v))
                storedVolumes.Add(placed);
        }
    }

    /// <summary>
    /// The ship in 3D: each component block as its zone's solid (<paramref name="modules"/>, from <see cref="AddComponent"/>), and the
    /// armour as one plate per outline edge, DepthM tall about Z = 0, with its edge's armour id ("armor.&lt;edge&gt;"; a slanted edge's
    /// blocks are its pieces "armor.&lt;edge&gt;.&lt;k&gt;"), its zone (<see cref="ZoneOf"/>) and layer 0 (Pulsar has one armour layer).
    /// </summary>
    static Scene3D Geometry3D(SceneSlice slice, List<ModuleVolume3D> modules, MaterialProfile? armor, double thicknessM, List<BayDoorSpan> doors)
    {
        double hz = slice.DepthM / 2;
        var plates = new List<ArmorPlate3D>();
        if (armor != null && thicknessM > 0)
        {
            var o = slice.ArmorOutlineM;
            double minX = o.Min(v => v.X), lengthM = o.Max(v => v.X) - minX;
            for (int i = 0; i < o.Count; i++)
            {
                var p = o[i];
                var q = o[(i + 1) % o.Count];
                // An edge beside an open bay door stands in pieces either side of it, as in the plan.
                var stretches = BayDoorSpans.Stretches(new Vec2(p.X, p.Y), new Vec2(q.X, q.Y), doors);
                Vec2d At(double f) => f <= 0 ? p : f >= 1 ? q : new Vec2d(p.X + (q.X - p.X) * f, p.Y + (q.Y - p.Y) * f);
                for (int k = 0; k < stretches.Count; k++)
                {
                    var a = At(stretches[k].From);
                    var b = At(stretches[k].To);
                    string id = ArmorPrefix + i.ToString(CultureInfo.InvariantCulture) + (stretches.Count > 1 ? "." + k.ToString(CultureInfo.InvariantCulture) : "");
                    plates.Add(new ArmorPlate3D(new[] { new Vec3d(a.X, a.Y, -hz), new Vec3d(b.X, b.Y, -hz), new Vec3d(b.X, b.Y, hz), new Vec3d(a.X, a.Y, hz) },
                        thicknessM, armor.Key)
                    {
                        SlotId = id,
                        Zone = ZoneOf(a, b, minX, lengthM),
                    });
                }
            }
        }
        return new Scene3D(plates, modules);
    }

    /// <summary>
    /// FNV-1a 64 over the ship's structure, as hex: everything an engine sees except health and the <paramref name="stored"/>
    /// contents blocks. A material only contents use is left out too; one that structure also uses stays in.
    /// A material's reflectivity edge is appended only when it has one.
    /// <see cref="ShipSceneCache.Hash"/> compares every value read here: a value added here is added there too.
    /// </summary>
    static string Hash(ShipDesign design, ShipLayout layout, SceneSlice slice, List<MaterialProfile> materials, ISet<SceneBlock> stored,
        List<SceneModule> modules, HullBody3D hull, Scene3D geometry, ISet<ModuleVolume3D> storedVolumes)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(inv, $"{design.UniqueID}|{design.DesignVersion}|{layout.StyleId}|{layout.LayoutVersion}|{slice.WidthM:R},{slice.HeightM:R},{slice.DepthM:R}");
        // The module and 3D layer: derived from what is hashed already, but a change to how it is built must drop stale blobs too.
        foreach (var m in modules)
            text.Append(inv, $"|m:{m.SlotId},{m.DesignId},{m.Name},{m.Role},{m.MassKg:R},{m.VolumeM3:R},{m.Crew},{m.Mount},{string.Join("+", m.AlsoRoles)}");
        text.Append(inv, $"|hull:{hull.LengthM:R},{hull.BeamM:R},{hull.DiameterM:R},{hull.Section},{hull.SectionCorner:R}");
        foreach (var st in hull.Stations)
            text.Append(inv, $";{st.XM:R},{st.HalfWidthM:R},{st.HalfHeightM:R}");
        foreach (var factors in hull.Mould ?? Array.Empty<IReadOnlyList<double>>())
            text.Append(inv, $"|mould:{string.Join(",", factors.Select(f => f.ToString("R", inv)))}");
        foreach (var o in hull.Openings ?? Array.Empty<HullOpening>())
            text.Append(inv, $"|o:{o.SlotId},{o.ZoneId},{o.MinXM:R},{o.MaxXM:R},{o.Side},{o.Lower.X:R},{o.Lower.Y:R},{o.Upper.X:R},{o.Upper.Y:R}");
        foreach (var plate in geometry.Plates)
            text.Append(inv, $"|p:{plate.SlotId},{plate.Zone},{plate.Layer},{plate.StandoffM:R},{plate.ThicknessM:R},{plate.MaterialKey}");
        // The structural blocks' solids (contract 1.6.0); a tank's contents follow its fill and stay out.
        foreach (var v in geometry.Modules.Where(v => !storedVolumes.Contains(v) && v.Solid != null))
        {
            text.Append(inv, $"|v:{v.SlotId},{v.ZoneId},{v.Solid!.Form},{v.Solid.LengthM:R},{v.Solid.WidthM:R},{v.Solid.HeightM:R},{v.Solid.VolumeM3:R},{v.Solid.HollowLengthM:R},{v.Solid.HollowWidthM:R}");
            foreach (var p in v.Solid.Section ?? Array.Empty<Vec2d>())
                text.Append(inv, $";{p.X:R},{p.Y:R}");
        }
        return StructureHash(text, slice, materials, stored);
    }

    /// <summary>
    /// FNV-1a 64, as hex, of <paramref name="text"/> followed by the slice's outline, the materials its structural blocks use
    /// and those blocks (everything but the <paramref name="stored"/> contents blocks).
    /// </summary>
    internal static string StructureHash(StringBuilder text, SceneSlice slice, List<MaterialProfile> materials, ISet<SceneBlock> stored)
    {
        var structural = slice.Blocks.Where(b => !stored.Contains(b)).ToList();
        var structuralKeys = new HashSet<string>(structural.Select(b => b.MaterialKey), StringComparer.Ordinal);
        var inv = CultureInfo.InvariantCulture;
        foreach (var v in slice.ArmorOutlineM)
            text.Append(inv, $"|{v.X:R},{v.Y:R}");
        foreach (var m in materials.Where(m => structuralKeys.Contains(m.Key)))
        {
            text.Append(inv, $"|{m.Key},{m.DensityKgM3:R},{m.HeatCapacityJKgK:R},{m.ThermalConductivityWmK:R},{m.MeltingPointK:R},{m.YieldStrengthPa:R},{m.TensileStrengthPa:R},{m.HardnessBrinell:R},{m.Reflectivity:R},{m.Elasticity:R}");
            // Appended only when set, so a material without a reflectivity edge hashes exactly as before the edge existed.
            if (m.ReflectivityOnsetNm != 0 || m.ReflectivityFullNm != 0)
                text.Append(inv, $",edge:{m.ReflectivityOnsetNm:R},{m.ReflectivityFullNm:R}");
            // The optional physics (contract 1.3.0); a null field is an empty item.
            text.Append(inv, $",x:{m.YoungsModulusPa:R},{m.FractureStrain:R},{m.CompressiveStrengthPa:R},{m.BoilingPointK:R},{m.LatentHeatFusionJKg:R}");
            text.Append(inv, $",{m.LatentHeatVaporisationJKg:R},{m.SoundSpeedMs:R},{m.HugoniotC0Ms:R},{m.HugoniotS:R},{m.Emissivity:R},{m.MolarMassKgMol:R}");
            text.Append(inv, $",{m.LiquidDensityKgM3:R},{m.LiquidHeatCapacityJKgK:R},{m.LiquidConductivityWmK:R},{m.LiquidSoundSpeedMs:R}");
            text.Append(inv, $",{m.VapourHeatCapacityJKgK:R},{m.HeatOfCombustionJKg:R},{m.IgnitionTemperatureK:R},{m.StoichO2PerKg:R},{m.IsOxidiser}");
            // Contract 1.4.0, appended only when set.
            if (m.CombustionProductKey != null || m.SelfOxidisedFraction != null)
                text.Append(inv, $",burn:{m.CombustionProductKey},{m.SelfOxidisedFraction:R}");
            // Contract 1.7.0, appended only when set.
            if (m.OxidiserFraction != null)
                text.Append(inv, $",ox:{m.OxidiserFraction:R}");
        }
        foreach (var b in structural)
            text.Append(inv, $"|{b.SlotId},{b.Shape},{b.BoundsM.X:R},{b.BoundsM.Y:R},{b.BoundsM.Width:R},{b.BoundsM.Height:R},{b.MaterialKey},{b.Bond},{b.Contents},{b.MassKg:R},{b.ThicknessM:R},{b.RadiusM:R}");
        ulong h = 14695981039346656037UL;
        foreach (char ch in text.ToString())
        {
            h ^= ch;
            h = unchecked(h * 1099511628211UL);
        }
        return h.ToString("x16");
    }
}

/// <summary>
/// One contents block of a tank or hold (<see cref="ShipSceneBuilder.StoredGoods"/>): what it holds, its mass, its material and its
/// share, 0..1, of the contents' volume; and <paramref name="Resources"/>, the stored resources (cargo id) it holds some of, each with
/// that resource's whole mass in the component's share (a bipropellant is in both its blocks with its whole mass).
/// </summary>
internal sealed record StoredPart(BlockContents Kind, double Mass, MaterialProfile Material, double VolumeShare, IReadOnlyDictionary<string, double> Resources);

/// <summary>
/// Pulsar's material table for damage engines. Every number comes from the PartMat data (particleMaterials.json): a resource
/// through its PartMat link (<see cref="MaterialTable"/>), the default material <see cref="MaterialKeys.DefaultMaterialId"/>
/// (stainless steel) where nothing else is known. Component zones get their blended resource profiles (<see cref="FromShape"/>).
/// </summary>
public static class DamageMaterials
{
    /// <summary>Armour keys are prefixed so a hull plate of a resource never shares a key with that resource inside a component.</summary>
    public const string ArmorKeyPrefix = "armor:";

    /// <summary>
    /// The armour's profile: its own PartMat (<see cref="ArmorBlueprint.PartMatUniqueID"/>, keyed by the armour's id, as the HDPE
    /// armour made from the plastic resource) or else its resource's PartMat profile, density and all (all-in-3d phase E: one source
    /// of truth), or the default material with the armour's own density when there is no PartMat; and the armour's own reflectivity: <see cref="ArmorBlueprint.PhotonReflectivityPeak"/> with the edge
    /// from the <see cref="ArmorBlueprint.PhotonReflectivity"/> band, nothing reflected at and below WavelengthMin_nm, the full
    /// reflectivity from WavelengthAverage_nm up (<see cref="MaterialProfile.ReflectivityAt"/>; WavelengthMax_nm is not used).
    /// </summary>
    public static MaterialProfile ForArmor(ArmorBlueprint armor, MaterialTable table)
    {
        bool ownPartMat = !string.IsNullOrEmpty(armor.PartMatUniqueID) && table.Data.ParticleMaterials.ContainsKey(armor.PartMatUniqueID);
        bool hasPartMat = ownPartMat || MaterialTable.PartMatIdOf(table.Data, armor.ResourceID) != null;
        var plain = ownPartMat ? table.PartMatProfile(armor.PartMatUniqueID)
            : hasPartMat ? table.ProfileOf(armor.ResourceID) : table.PartMatProfile(MaterialKeys.DefaultMaterialId);
        var profile = FromShape(plain);
        return profile with
        {
            Key = ArmorKeyPrefix + (ownPartMat || string.IsNullOrEmpty(armor.ResourceID) ? armor.UniqueID : armor.ResourceID),
            DensityKgM3 = !hasPartMat && armor.Density > 0 ? armor.Density : profile.DensityKgM3,
            Reflectivity = (double)(decimal)armor.PhotonReflectivityPeak, // through decimal: the data's 0.6, not the float's 0.60000002
            ReflectivityOnsetNm = armor.PhotonReflectivity?.WavelengthMin_nm ?? 0,
            ReflectivityFullNm = armor.PhotonReflectivity?.WavelengthAverage_nm ?? 0,
        };
    }

    /// <summary>A plain or blended resource profile (<see cref="MaterialTable"/>) as the engines' profile. Same key.</summary>
    public static MaterialProfile FromShape(ShapeMaterial m)
        => new(m.Key, m.Density, m.SpecificHeat, m.ThermalConductivity, m.MeltingPoint, m.YieldStrength, m.TensileStrength,
            m.HardnessBrinell ?? m.TensileStrength / ShapeMaterial.PaPerBrinell, m.Reflectivity, m.Elasticity)
        {
            YoungsModulusPa = m.YoungsModulus,
            FractureStrain = m.FractureStrain,
            CompressiveStrengthPa = m.CompressiveStrength,
            BoilingPointK = m.BoilingPoint,
            LatentHeatFusionJKg = m.LatentHeatFusion,
            LatentHeatVaporisationJKg = m.LatentHeatVaporisation,
            SoundSpeedMs = m.SoundSpeed,
            HugoniotC0Ms = m.HugoniotC0,
            HugoniotS = m.HugoniotS,
            Emissivity = m.Emissivity,
            ServiceTemperatureK = m.ServiceTemperature,
            MolarMassKgMol = m.MolarMass,
            LiquidDensityKgM3 = m.LiquidDensity,
            LiquidHeatCapacityJKgK = m.LiquidHeatCapacity,
            LiquidConductivityWmK = m.LiquidConductivity,
            LiquidSoundSpeedMs = m.LiquidSoundSpeed,
            VapourHeatCapacityJKgK = m.VapourHeatCapacity,
            HeatOfCombustionJKg = m.HeatOfCombustion,
            IgnitionTemperatureK = m.IgnitionTemperature,
            StoichO2PerKg = m.StoichO2PerKg,
            IsOxidiser = m.Oxidiser,
            OxidiserFraction = m.OxidiserFraction,
            CombustionProductKey = m.CombustionProduct,
        };

    /// <summary>A component whose resources have no physics profile: the default material (stainless steel) at the design's density.</summary>
    public static MaterialProfile ForComponent(ComponentDesign design, MaterialTable table)
    {
        double density = design.Density > 0 ? design.Density
            : design.VolumePerUnit > 0 ? design.MassPerUnit / design.VolumePerUnit : 2000;
        return FromShape(table.PartMatProfile(MaterialKeys.DefaultMaterialId)) with { Key = "component:" + design.UniqueID, DensityKgM3 = density };
    }

    /// <summary>
    /// <see cref="ShipScene.MaterialLibrary"/>: every PartMat as a plain profile keyed by its PartMat id, in ordinal id order.
    /// </summary>
    public static IReadOnlyList<MaterialProfile> Library(ModDataStore data)
        => data.ParticleMaterials.OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => FromShape(ShapeMaterial.FromBlueprint(m.Key, m.Value))).ToList();
}

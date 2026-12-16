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
/// 3D volume its zone's solid (<see cref="ZoneSolids"/>: the zone's form, its footprint as laid out, its height by the fit rule,
/// none taller than the hull's diameter).</para>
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
            AddComponent(blocks, stored, volumes, storedVolumes, materials, table, data, cargo, placement, part,
                ShipDesignLayout.ShapeOf(part, data), depth);
        }

        var outline = layout.ArmorOutlineM;
        var doors = BayDoors(layout, live, data);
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
        // struts seen from above); in 3D, its four struts as cylinders along the ship (SupportVolumes, once the parts' solids are placed).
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
                double d = Math.Min(s.StrutDiameterM, r.Width / 2);
                double offset = Math.Max(0, r.Width / 2 - d / 2);
                foreach (int side in new[] { 1, -1 })
                {
                    double y = r.Centre.Y + side * offset;
                    blocks.Add(new SceneBlock(s.Id, BlockShape.Rectangle, new Rect2d(r.MinX, y - d / 2, r.Length, d), support.Key,
                        BondKind.Welded, BlockContents.Structure, s.MassKg / 2));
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
                s.MassKg, s.StrutAreaM2 * s.PlanRect.Length * ShipSupports.StrutsPerSupport, 0, ModuleMount.Internal, Array.Empty<ModuleRole>()));
        var hull = HullOf(outlineM, depth);
        var liveParts = live.ToDictionary(l => l.SlotId, l => l.Design, StringComparer.Ordinal);
        var stacked = StackRadially(volumes, storedVolumes, layout, liveParts, hull);
        Proportion(volumes, storedVolumes, layout, hull, stacked, liveParts);
        RoundBalls(volumes, storedVolumes, liveParts, data);
        DoorsToTheHull(volumes, doors);
        AddWarpRings(volumes, storedVolumes, hull, liveParts);
        if (support != null)
            volumes.AddRange(SupportVolumes(supports, volumes, depth, support.Key));
        var geometry = Geometry3D(slice, volumes, armor, t, doors);
        string hash = Hash(design, layout, slice, materialList, stored, modules, hull, geometry, storedVolumes);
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
    /// The hull body (<see cref="HullBody3D"/>): length and beam from the outline, the diameter the layout used (the slice is
    /// πD/4 deep), and a station at each distinct outline X, its half-width the outline's widest |Y| there and its half-height the
    /// same, capped at D/2.
    /// </summary>
    internal static HullBody3D HullOf(List<Vec2d> outline, double depth)
    {
        double diameter = depth * 4 / Math.PI;
        double minX = outline.Min(v => v.X), maxX = outline.Max(v => v.X);
        double minY = outline.Min(v => v.Y), maxY = outline.Max(v => v.Y);
        var stations = new List<HullStation>();
        foreach (double x in outline.Select(v => v.X).Distinct().OrderBy(x => x))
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
            stations.Add(new HullStation(x, half, Math.Min(half, diameter / 2)));
        }
        return new HullBody3D(maxX - minX, maxY - minY, diameter, stations);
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
    /// A shuttlebay's door through the armour: a Port or Starboard zone of a part laid across the ship (<see cref="ShapePlacement.SpansBeam"/>)
    /// where the armour beside it runs straight along the ship. <see cref="Side"/> is +1 port, -1 starboard; <see cref="OuterY"/> the
    /// armour's outer face there (|Y|); the door's zone is <see cref="ZoneId"/> of slot <see cref="SlotId"/>.
    /// </summary>
    sealed record BayDoor(string SlotId, string ZoneId, double MinX, double MaxX, int Side, double OuterY);

    /// <summary>
    /// The bay doors that cut through the armour (designer-fixes, Jon's answer): each side zone of a part laid across the ship, where
    /// one straight fore-aft edge of the armour outline covers the door's whole span on its side. Over that span the armour is left
    /// out (<see cref="ArmorPieces"/>) and in 3D the door reaches out to the armour's outer face (<see cref="DoorsToTheHull"/>). A door
    /// beside a slanted or broken stretch of armour stays inside it.
    /// </summary>
    static List<BayDoor> BayDoors(ShipLayout layout, List<(string SlotId, ComponentDesign Design)> live, ModDataStore data)
    {
        var doors = new List<BayDoor>();
        var v = layout.ArmorOutlineM.Vertices;
        foreach (var (slotId, part) in live)
        {
            var shape = ShipDesignLayout.ShapeOf(part, data);
            var placement = layout.Find(slotId);
            if (placement == null || !shape.Placement.SpansBeam)
                continue;
            foreach (var zone in shape.Zones.Where(z => z.Side is ShapeSide.Port or ShapeSide.Starboard))
            {
                var b = ZoneBounds(placement, zone);
                int side = b.Center.Y > 0 ? 1 : -1;
                for (int i = 0; i < v.Count; i++)
                {
                    var p = v[i];
                    var q = v[(i + 1) % v.Count];
                    if (p.Y != q.Y || p.Y * side <= 0 || Math.Min(p.X, q.X) > b.X || Math.Max(p.X, q.X) < b.MaxX)
                        continue;
                    doors.Add(new BayDoor(slotId, zone.Id, b.X, b.MaxX, side, Math.Abs(p.Y)));
                    break;
                }
            }
        }
        return doors;
    }

    /// <summary>
    /// The stretches of a straight fore-aft armour edge from <paramref name="x0"/> to <paramref name="x1"/> at <paramref name="y"/>
    /// that stand (in the edge's direction): all of it but the spans of <paramref name="doors"/> on its side. A slanted edge (or one
    /// with no door) comes back whole.
    /// </summary>
    static List<(double From, double To)> ArmorPieces(double x0, double y0, double x1, double y1, List<BayDoor> doors)
    {
        var whole = new List<(double, double)> { (x0, x1) };
        if (y0 != y1 || y0 == 0)
            return whole;
        var cuts = doors.Where(d => d.Side * y0 > 0 && Math.Abs(Math.Abs(y0) - d.OuterY) < 1e-9 && d.MaxX > Math.Min(x0, x1) && d.MinX < Math.Max(x0, x1))
            .OrderBy(d => d.MinX).ToList();
        if (cuts.Count == 0)
            return whole;
        var pieces = new List<(double, double)>();
        double at = Math.Min(x0, x1);
        foreach (var d in cuts)
        {
            if (d.MinX > at + 1e-9)
                pieces.Add((at, d.MinX));
            at = Math.Max(at, d.MaxX);
        }
        if (Math.Max(x0, x1) > at + 1e-9)
            pieces.Add((at, Math.Max(x0, x1)));
        if (x1 < x0)
        {
            pieces.Reverse();
            pieces = pieces.Select(r => (r.Item2, r.Item1)).ToList();
        }
        return pieces;
    }

    /// <summary>
    /// In 3D, each door that cuts through the armour reaches from where it stands out to the armour's outer face, so it closes
    /// the hole as the hull there (its mass unchanged).
    /// </summary>
    static void DoorsToTheHull(List<ModuleVolume3D> volumes, List<BayDoor> doors)
    {
        for (int i = 0; i < volumes.Count; i++)
        {
            var v = volumes[i];
            var door = doors.FirstOrDefault(d => d.SlotId == v.SlotId && d.ZoneId == v.ZoneId);
            if (door == null)
                continue;
            double inner = door.Side > 0 ? v.CenterM.Y - v.HalfExtentsM.Y : -(v.CenterM.Y + v.HalfExtentsM.Y);
            double outer = door.Side > 0 ? v.CenterM.Y + v.HalfExtentsM.Y : -(v.CenterM.Y - v.HalfExtentsM.Y);
            if (door.OuterY <= outer)
                continue;
            double grow = (door.OuterY - inner) / (outer - inner);
            double y = door.Side * (inner + door.OuterY) / 2;
            volumes[i] = v with
            {
                CenterM = new Vec3d(v.CenterM.X, y, v.CenterM.Z),
                HalfExtentsM = new Vec3d(v.HalfExtentsM.X, (door.OuterY - inner) / 2, v.HalfExtentsM.Z),
                VolumeM3 = v.VolumeM3 * grow,
                Solid = v.Solid == null ? null : v.Solid with
                {
                    CenterM = new Vec3d(v.Solid.CenterM.X, y, v.Solid.CenterM.Z),
                    WidthM = v.Solid.WidthM * grow,
                    VolumeM3 = v.Solid.VolumeM3 * grow,
                },
            };
        }
    }

    /// <summary>
    /// The armour plates: each edge of the (counter-clockwise) outline lined with a plate <paramref name="t"/> thick on its inside.
    /// A slanted edge is cut into pieces; each piece is the box round its stretch of plate. A straight edge beside a bay door that cuts
    /// through the armour (<paramref name="doors"/>) is left out over the door; the stretches either side are its pieces.
    /// </summary>
    static void AddArmor(List<SceneBlock> blocks, Polygon2 outline, double t, double depth, MaterialProfile armor, List<BayDoor> doors)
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
            bool slanted = edge.X != 0 && edge.Y != 0;
            // A fore-aft edge beside a bay door stands in the stretches either side of it.
            bool alongX = edge.Y == 0;
            var stretches = ArmorPieces(p.X, p.Y, q.X, q.Y, doors);
            int pieces = slanted ? Math.Clamp((int)Math.Ceiling(length / SlantPieceM), 1, MaxSlantPieces) : alongX ? stretches.Count : 1;
            for (int k = 0; k < pieces; k++)
            {
                var a = alongX ? new Vec2(stretches[k].From, p.Y) : p + edge * ((double)k / pieces);
                var b = alongX ? new Vec2(stretches[k].To, p.Y) : p + edge * ((double)(k + 1) / pieces);
                var corners = new[] { a, b, a + inward * t, b + inward * t };
                double minX = corners.Min(c => c.X), minY = corners.Min(c => c.Y);
                var bounds = new Rect2d(minX, minY, corners.Max(c => c.X) - minX, corners.Max(c => c.Y) - minY);
                string id = pieces > 1 ? $"{ArmorPrefix}{i}.{k}" : $"{ArmorPrefix}{i}";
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
        CargoStorageDB? cargo, SlotPlacement placement, ComponentDesign component, ComponentShapeSpec shape, double depth)
    {
        if (shape.Zones.Count == 0)
            shape = ComponentShapes.Default(component.ResourceCosts);
        var (lengthM, widthM) = Envelope(placement);
        bool thruster = component.HasAttribute<NewtonionThrustAtb>();
        var forms = shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToList();
        // No solid taller than the hull's diameter (the slice is πD/4 deep).
        double cap = depth * 4 / Math.PI;
        var heights = ZoneSolids.Heights(shape, forms, lengthM, widthM, component.VolumePerUnit, cap, depth);
        // Inside out (all-in-3d phase B): a store's contents solid holds the store's volume and the walls stand round it, so the
        // solids are sized from the contents, not the design volume; they hold less only where they meet the cap.
        int contentsZone = shape.Zones.FindIndex(z => z.Contents != null);
        if (contentsZone >= 0 && component.TryGetAttribute<CargoStorageAtb>(out var store) && store.MaxVolume > 0)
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
            var solid = ZoneSolids.Of(placement, zone, forms[i], heights[i]);
            double mass = structureTotal > 0 ? component.MassPerUnit * zoneMass.Total / structureTotal
                : i == fallbackZone ? (double)component.MassPerUnit : 0;
            if (mass > 0 || (structureTotal <= 0 && i == fallbackZone))
            {
                // One block per material, so each burns (or not) as itself: laid one after the other along the zone by volume
                // share, as a bipropellant's contents are, in the plan by length and in 3D cut where the solid's volume matches.
                var parts = StructureParts(table, data, zoneMass, component);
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
                // A bipropellant's fuel and oxidiser lie one after the other along the zone, aft to fore, each over its volume share:
                // in the plan by length, in 3D cut where the solid's volume matches.
                double from = 0, cut = 0;
                foreach (var part in goods)
                {
                    var piece = new ShapeZone { Side = zone.Side, X = zone.X + zone.W * from, W = zone.W * part.VolumeShare, H = zone.H };
                    from += part.VolumeShare;
                    materials[part.Material.Key] = part.Material;
                    var contents = new SceneBlock(placement.SlotId, BlockShape.Rectangle, goods.Count > 1 ? ZoneBounds(placement, piece) : bounds,
                        part.Material.Key, BondKind.Loose, part.Kind, part.Mass);
                    blocks.Add(contents);
                    stored.Add(contents);
                    double next = goods.Count > 1 && from < 1 - 1e-12 ? ZoneSolids.CutAt(solid, from) : 1;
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
        return new Rect2d(c.X + minX, c.Y + minY, Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
    }

    /// <summary>
    /// Each support's four struts in 3D: cylinders along the ship across the gap it spans in the plan, at the corners of the section the
    /// part it holds and the part it stands on share in 3D (their solids' boxes after radial stacking, Y and Z), inset by half a strut,
    /// so the struts join the two parts; where the two share no section, at the corners of a square as wide as the plan width it spans
    /// (no taller than the slice is deep).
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
            double d = Math.Min(s.StrutDiameterM, r.Width / 2);
            double minY = r.MinY, maxY = r.MaxY, minZ = -Math.Min(r.Width, depth) / 2, maxZ = Math.Min(r.Width, depth) / 2;
            if (Section(s.ForeSlotId) is { } fore && Section(s.AftSlotId) is { } aft)
            {
                double y0 = Math.Max(fore.MinY, aft.MinY), y1 = Math.Min(fore.MaxY, aft.MaxY);
                double z0 = Math.Max(fore.MinZ, aft.MinZ), z1 = Math.Min(fore.MaxZ, aft.MaxZ);
                if (y1 - y0 >= 2 * d && z1 - z0 >= 2 * d)
                    (minY, maxY, minZ, maxZ) = (y0, y1, z0, z1);
            }
            double cy = (minY + maxY) / 2, cz = (minZ + maxZ) / 2;
            double offsetY = Math.Max(0, (maxY - minY) / 2 - d / 2), offsetZ = Math.Max(0, (maxZ - minZ) / 2 - d / 2);
            double volume = s.StrutAreaM2 * r.Length;
            foreach (int side in new[] { 1, -1 })
                foreach (int up in new[] { 1, -1 })
                {
                    var centre = new Vec3d(r.Centre.X, cy + side * offsetY, cz + up * offsetZ);
                    struts.Add(new ModuleVolume3D(s.Id, centre, new Vec3d(r.Length / 2, d / 2, d / 2), materialKey,
                        s.MassKg / ShipSupports.StrutsPerSupport, BlockContents.Structure)
                    {
                        ZoneId = "strut",
                        VolumeM3 = volume,
                        Solid = new ZoneSolid3D(SolidForm.Cylinder, centre, new Vec3d(1, 0, 0), r.Length, d, d, volume),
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
    /// one already placed moves aft clear of it, so copies at one station stand in a row. The plan and its blocks are unchanged.
    /// </summary>
    static void AddWarpRings(List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes, HullBody3D hull,
        IReadOnlyDictionary<string, ComponentDesign> parts)
    {
        var placed = new List<(double X, double TubeRadius)>();
        double hullRadius = hull.Stations.Count > 0 ? hull.Stations.Max(st => Math.Max(st.HalfWidthM, st.HalfHeightM)) : hull.DiameterM / 2;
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
            for (int k = 0; k < placed.Count; k++)
                if (Math.Abs(placed[k].X - x) < 1.2 * (placed[k].TubeRadius + r) - 1e-9)
                {
                    x = placed[k].X - 1.2 * (placed[k].TubeRadius + r);
                    k = -1;
                }
            placed.Add((x, r));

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
                    : new ZoneSolid3D(SolidForm.Column, centre, new Vec3d(1, 0, 0), spokeDiameter, spokeDiameter, length, volume) { Elliptic = true };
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
    static (double HalfWidth, double HalfHeight) HullHalvesAt(HullBody3D hull, double x)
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
    /// Radial stacking (job designer-3d item 6). The plan lays the copies of a component row side by side across the ship, and in 3D
    /// each stands as tall as the plan slice is deep, so a row of copies is a line of tall slabs. In 3D, the copies of one row that sit
    /// at one station inside the hull (same centre X) go round the ship's axis instead: copy k (port first) at angle 90° + 360°·k/N
    /// from the beam (the first on top), at the least radius that keeps every pair of boxes apart, each made square in section.
    /// Column zones take the change of section; round zones (cylinders, spheres, bells) beside them grow or shrink evenly, so they stay
    /// round, and a part of round zones alone takes the new section too (which makes its stretched ellipses round). A
    /// slab the hull's diameter capped below its design volume gets it back as far as the diameter lets it (a store keeps its own
    /// rule). The plan and its blocks are
    /// unchanged; only the solids and their boxes move.
    /// </summary>
    static HashSet<string> StackRadially(List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes, ShipLayout layout,
        IReadOnlyDictionary<string, ComponentDesign> parts, HullBody3D hull)
    {
        var stacked = new HashSet<string>(StringComparer.Ordinal);
        var bySlot = volumes.GroupBy(v => v.SlotId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        double cap = layout.SliceDepthM * 4 / Math.PI;
        static string RowOf(string slotId)
        {
            int dot = slotId.IndexOf('.');
            return dot > 0 ? slotId[..dot] : slotId;
        }
        var stacks = layout.Slots
            .Where(p => p.Side == SlotSide.Inside && bySlot.ContainsKey(p.SlotId))
            .GroupBy(p => (RowOf(p.SlotId), p.ComponentDesignId, Math.Round(p.RectM.Centre.X, 3)))
            .Where(g => g.Count() >= 2)
            .Select(g => g.ToList())
            .ToList();
        stacks.AddRange(TallNeighbours(layout, bySlot, stacks.SelectMany(g => g).Select(p => p.SlotId).ToHashSet(StringComparer.Ordinal)));
        foreach (var stack in stacks)
        {
            var slots = stack.OrderByDescending(p => p.RectM.Centre.Y).ThenBy(p => p.SlotId, StringComparer.Ordinal).ToList();
            int n = slots.Count;
            // Each copy reshaped about its own centre first (Y and Z relative to it), then all placed on one ring.
            var local = new List<List<(ModuleVolume3D Old, ModuleVolume3D New)>>();
            double side = 0;
            foreach (var slot in slots)
            {
                var blocks = bySlot[slot.SlotId];
                double zMin = blocks.Min(v => v.CenterM.Z - v.HalfExtentsM.Z), zMax = blocks.Max(v => v.CenterM.Z + v.HalfExtentsM.Z);
                double w = slot.RectM.Width, h = zMax - zMin;
                var solids = blocks.Select(x => x.Solid).Where(x => x != null).Distinct(ReferenceEqualityComparer.Instance).Cast<ZoneSolid3D>().ToList();
                // Back toward the design volume when the hull's diameter capped the slab (not a store: its contents rule holds),
                // as far as the hull's diameter lets the round zones grow.
                double held = solids.Sum(x => x.VolumeM3);
                double grow = 1;
                if (parts.TryGetValue(slot.SlotId, out var component) && !component.HasAttribute<CargoStorageAtb>() && held > 0)
                    grow = Math.Max(1, component.VolumePerUnit / held);
                // Round zones stay round only beside Column zones (ZoneSolids' rule); a part of round zones alone is stretched to hold
                // its volume and takes the new section like a Column, which makes it round.
                bool hasColumns = solids.Any(x => x.Form == SolidForm.Column);
                foreach (var round in solids.Where(x => hasColumns && x.Form != SolidForm.Column && x.HeightM > 0))
                    grow = Math.Min(grow, Math.Max(1, Math.Pow(cap / round.HeightM, 2)));
                double square = Math.Sqrt(w * h * grow);
                if (w <= 0 || h <= 0 || square <= 0)
                {
                    local.Add(blocks.Select(x => (x, x)).ToList());
                    continue;
                }
                double fy = square / w, fz = Math.Min(square / h, cap / h);
                var copy = Reshape(blocks, slot.RectM.Centre.Y, (zMin + zMax) / 2, fy, fz, grow, hasColumns);
                foreach (var (_, b) in copy)
                    side = Math.Max(side, 2 * Math.Max(Math.Abs(b.CenterM.Y) + b.HalfExtentsM.Y, Math.Abs(b.CenterM.Z) + b.HalfExtentsM.Z));
                local.Add(copy);
            }

            // The least radius at which every pair of copies (squares of the largest box) is apart along Y or Z.
            double unitRadius = 0;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    double ai = Math.PI / 2 + 2 * Math.PI * i / n, aj = Math.PI / 2 + 2 * Math.PI * j / n;
                    double apart = Math.Max(Math.Abs(Math.Cos(ai) - Math.Cos(aj)), Math.Abs(Math.Sin(ai) - Math.Sin(aj)));
                    unitRadius = Math.Max(unitRadius, 1 / apart);
                }
            double radius = unitRadius * side * 1.02;
            // Inside the hull, the ring must fit in it (copies of one part are laid out to; tall neighbours may not be, and stay
            // as they are, for Proportion).
            if (slots[0].Side == SlotSide.Inside && slots.Any(p => p.ComponentDesignId != slots[0].ComponentDesignId)
                && radius + side / 2 > Math.Min(HullHalvesAt(hull, slots.Min(p => p.RectM.MinX)).HalfWidth, HullHalvesAt(hull, slots.Max(p => p.RectM.MaxX)).HalfWidth))
                continue;
            stacked.UnionWith(slots.Select(p => p.SlotId));
            for (int k = 0; k < n; k++)
            {
                double angle = Math.PI / 2 + 2 * Math.PI * k / n;
                double ringY = radius * Math.Cos(angle), ringZ = radius * Math.Sin(angle);
                Vec3d Place(Vec3d c) => new(c.X, c.Y + ringY, c.Z + ringZ);
                var placedSolids = new Dictionary<ZoneSolid3D, ZoneSolid3D>(ReferenceEqualityComparer.Instance);
                foreach (var (old, shaped) in local[k])
                {
                    if (ReferenceEquals(old, shaped))
                        continue;
                    ZoneSolid3D? solid = null;
                    if (shaped.Solid is { } s0 && !placedSolids.TryGetValue(s0, out solid))
                        placedSolids[s0] = solid = s0 with { CenterM = Place(s0.CenterM) };
                    var placed = shaped with { CenterM = Place(shaped.CenterM), Solid = solid ?? shaped.Solid };
                    int index = volumes.IndexOf(old);
                    volumes[index] = placed;
                    if (storedVolumes.Remove(old))
                        storedVolumes.Add(placed);
                }
            }
        }
        return stacked;
    }

    /// <summary>How far apart across the ship two tall parts may be in the plan and still go round the axis together (<see cref="TallNeighbours"/>), m.</summary>
    const double NeighbourGapM = 0.5;

    /// <summary>
    /// Tall parts side by side (designer-fixes item 3): parts not already in a stack (<paramref name="grouped"/>), not mounted on
    /// another, inside the hull, outside it or through the armour at the bow or the stern, each standing more than <see cref="TallRatio"/> times as tall as its plan width, that
    /// overlap along the ship by at least half the shorter one's length and lie within <see cref="NeighbourGapM"/> of each other
    /// across it, on the same side of the armour: each group (joined through neighbours) of two or more. A tall part alone can widen
    /// into free room (<see cref="Proportion"/>); two side by side leave each other none, so they go round the axis together, as copies do.
    /// </summary>
    static List<List<SlotPlacement>> TallNeighbours(ShipLayout layout, Dictionary<string, List<ModuleVolume3D>> bySlot, ISet<string> grouped)
    {
        bool Tall(SlotPlacement p)
        {
            var b = bySlot[p.SlotId];
            return b.Max(v => v.CenterM.Z + v.HalfExtentsM.Z) - b.Min(v => v.CenterM.Z - v.HalfExtentsM.Z) > TallRatio * p.RectM.Width;
        }
        bool Beside(SlotPlacement a, SlotPlacement b) => a.Side == b.Side
            && Math.Min(a.RectM.MaxX, b.RectM.MaxX) - Math.Max(a.RectM.MinX, b.RectM.MinX) >= 0.5 * Math.Min(a.RectM.Length, b.RectM.Length)
            && Math.Max(a.RectM.MinY, b.RectM.MinY) - Math.Min(a.RectM.MaxY, b.RectM.MaxY) <= NeighbourGapM;
        // A straddler through the side armour stays on it; one through the bow's or the stern's (an engine, a nose sensor) may go round.
        var bounds = layout.ArmorOutlineM.Bounds;
        bool AtAnEnd(SlotPlacement p) => p.RectM.MinX < bounds.MinX + 1e-6 || p.RectM.MaxX > bounds.MaxX - 1e-6;
        var tall = layout.Slots
            .Where(p => (p.Side != SlotSide.Straddle || AtAnEnd(p)) && p.MountedOnSlotId == null && bySlot.ContainsKey(p.SlotId) && !grouped.Contains(p.SlotId) && Tall(p))
            .ToList();
        var groups = new List<List<SlotPlacement>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var first in tall)
        {
            if (!seen.Add(first.SlotId))
                continue;
            var group = new List<SlotPlacement> { first };
            for (int i = 0; i < group.Count; i++)
                foreach (var other in tall.Where(o => !seen.Contains(o.SlotId) && Beside(group[i], o)).ToList())
                {
                    seen.Add(other.SlotId);
                    group.Add(other);
                }
            if (group.Count >= 2)
                groups.Add(group);
        }
        return groups;
    }

    /// <summary>
    /// One part's blocks (<paramref name="blocks"/>) reshaped about its centre (Y <paramref name="slotY"/>, Z <paramref name="slotZ"/>),
    /// the new centres relative to it: Column zones take the section scaled by <paramref name="fy"/> across and <paramref name="fz"/> up;
    /// beside Column zones (<paramref name="hasColumns"/>) a round zone (cylinder, sphere, bell) keeps its shape and grows evenly
    /// across its axis to hold <paramref name="grow"/> times its volume; a part of round zones alone takes the section like a Column.
    /// Used by <see cref="StackRadially"/> and <see cref="Proportion"/>.
    /// </summary>
    static List<(ModuleVolume3D Old, ModuleVolume3D New)> Reshape(List<ModuleVolume3D> blocks, double slotY, double slotZ, double fy, double fz,
        double grow, bool hasColumns)
    {
        double even = Math.Sqrt(grow);
        var moved = new Dictionary<ZoneSolid3D, ZoneSolid3D>(ReferenceEqualityComparer.Instance);
        Vec3d Move(Vec3d c) => new(c.X, (c.Y - slotY) * fy, (c.Z - slotZ) * fz);
        var copy = new List<(ModuleVolume3D, ModuleVolume3D)>();
        foreach (var part in blocks)
        {
            ZoneSolid3D? solid = null;
            // Box scale along X, Y and Z: a Column zone takes the new section; a round one grows evenly across its axis.
            double bx = 1, by = fy, bz = fz;
            if (part.Solid is { } old)
            {
                bool alongX = Math.Abs(old.AxisM.X) >= Math.Abs(old.AxisM.Y);
                bool round = hasColumns && old.Form != SolidForm.Column;
                if (round)
                    (bx, by, bz) = alongX ? (1.0, even, even) : (even, 1.0, even);
                if (!moved.TryGetValue(old, out solid))
                {
                    solid = old with
                    {
                        CenterM = Move(old.CenterM),
                        LengthM = round || alongX ? old.LengthM : old.LengthM * fy,
                        WidthM = round ? old.WidthM * even : alongX ? old.WidthM * fy : old.WidthM,
                        HeightM = old.HeightM * (round ? even : fz),
                        HollowLengthM = round || alongX ? old.HollowLengthM : old.HollowLengthM * fy,
                        HollowWidthM = round ? old.HollowWidthM * even : alongX ? old.HollowWidthM * fy : old.HollowWidthM,
                        VolumeM3 = old.VolumeM3 * (round ? grow : fy * fz),
                    };
                    moved[old] = solid;
                }
            }
            copy.Add((part, part with
            {
                CenterM = Move(part.CenterM),
                HalfExtentsM = new Vec3d(part.HalfExtentsM.X * bx, part.HalfExtentsM.Y * by, part.HalfExtentsM.Z * bz),
                Solid = solid ?? part.Solid,
                VolumeM3 = part.VolumeM3 * (hasColumns && part.Solid != null && part.Solid.Form != SolidForm.Column ? grow : fy * fz),
            }));
        }
        return copy;
    }

    /// <summary>A part (not a radial stack) taller in 3D than this many times its plan width is given a squarer section (<see cref="Proportion"/>).</summary>
    public const double TallRatio = 1.25;

    /// <summary>Passes of <see cref="Proportion"/> over the parts.</summary>
    const int ProportionPasses = 3;

    /// <summary>
    /// Proper proportions (designer-fixes item 3). The plan slice is the hull's diameter deep, so a part's solids stand about as tall as
    /// the hull is round whatever its plan width: a 20 cm sensor was a 11 m slab. In 3D, each part not in a radial stack that stands
    /// more than <see cref="TallRatio"/> times as tall as it is wide is reshaped about its centre (<see cref="Reshape"/>) toward a square
    /// section of the same area, so it holds the same volume: wider across and as much lower, as wide as it can be without meeting
    /// another part's solids (their boxes in 3D, the parts already reshaped as they now stand) or, inside the hull, the hull's side;
    /// a part the hull's diameter capped gets back toward its design volume as radial stacking does. Inside the hull a part is also no
    /// taller than the hull's body is high over its length (as high as it is wide, up to the diameter), so it no longer stands out of
    /// the hull above and below; there it holds less than its volume, as a part at the cap does. The plan, its blocks and the part's
    /// length are unchanged.
    /// </summary>
    static void Proportion(List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes, ShipLayout layout, HullBody3D hull, ISet<string> stacked,
        IReadOnlyDictionary<string, ComponentDesign> parts)
    {
        double cap = layout.SliceDepthM * 4 / Math.PI;
        var bySlot = volumes.GroupBy(v => v.SlotId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        const double Tolerance = 1e-6;
        // Tall neighbours hold each other back; a second and third pass let each widen as far as the others, lowered, now allow.
        for (int pass = 0; pass < ProportionPasses; pass++)
        {
            foreach (var slot in layout.Slots)
            {
                if (stacked.Contains(slot.SlotId) || !bySlot.TryGetValue(slot.SlotId, out var blocks))
                    continue;
                var r = slot.RectM;
                double zMin = blocks.Min(v => v.CenterM.Z - v.HalfExtentsM.Z), zMax = blocks.Max(v => v.CenterM.Z + v.HalfExtentsM.Z);
                // Its width as it stands in 3D (the plan's, until a pass has widened it).
                double w = blocks.Max(v => v.CenterM.Y + v.HalfExtentsM.Y) - blocks.Min(v => v.CenterM.Y - v.HalfExtentsM.Y), h = zMax - zMin;
                // Inside the hull, no taller than the hull is high over its length (its 3D body is as high as it is wide, up to the
                // diameter), when it can widen enough to keep its volume under that roof; otherwise only the diameter caps it.
                var xs = new[] { r.MinX, r.Centre.X, r.MaxX }.Concat(hull.Stations.Where(st => st.XM > r.MinX && st.XM < r.MaxX).Select(st => st.XM)).ToList();
                double hullHalf = xs.Min(x => HullHalvesAt(hull, x).HalfWidth);
                double roof = slot.Side == SlotSide.Inside ? Math.Min(cap, 2 * xs.Min(x => HullHalvesAt(hull, x).HalfHeight)) : cap;
                if (!(w > 0) || (h <= TallRatio * w && h <= roof * (1 + 1e-6)))
                    continue;
                var solids = blocks.Select(x => x.Solid).Where(x => x != null).Distinct(ReferenceEqualityComparer.Instance).Cast<ZoneSolid3D>().ToList();
                bool hasColumns = solids.Any(x => x.Form == SolidForm.Column);
                // Back toward the design volume when the hull's diameter capped it, as radial stacking does (not a store). Beside Column
                // zones the columns take it all, so round zones keep their shape (a turret's ball stays a ball): the section grows by
                // the columns' share.
                double held = solids.Sum(x => x.VolumeM3);
                double grow = 1;
                if (parts.TryGetValue(slot.SlotId, out var component) && !component.HasAttribute<CargoStorageAtb>() && held > 0)
                    grow = Math.Max(1, component.VolumePerUnit / held);
                double columns = solids.Where(x => x.Form == SolidForm.Column).Sum(x => x.VolumeM3);
                if (hasColumns)
                    grow = columns > 0 ? 1 + held * (grow - 1) / columns : 1;

                // The widest section, from the square down, whose box meets no other part's box in 3D (other parts over its length, as
                // they stand now) and, for a part inside the hull, stays within the hull's half-width over its length.
                var others = bySlot.Where(kv => kv.Key != slot.SlotId)
                    .Select(kv => (MinX: kv.Value.Min(v => v.CenterM.X - v.HalfExtentsM.X), MaxX: kv.Value.Max(v => v.CenterM.X + v.HalfExtentsM.X),
                        MinY: kv.Value.Min(v => v.CenterM.Y - v.HalfExtentsM.Y), MaxY: kv.Value.Max(v => v.CenterM.Y + v.HalfExtentsM.Y),
                        MinZ: kv.Value.Min(v => v.CenterM.Z - v.HalfExtentsM.Z), MaxZ: kv.Value.Max(v => v.CenterM.Z + v.HalfExtentsM.Z)))
                    .Where(o => o.MinX < r.MaxX - Tolerance && o.MaxX > r.MinX + Tolerance)
                    .ToList();
                double slotZ = (zMin + zMax) / 2;
                double need = w * h * grow / roof;
                double Top(double width) => width >= need * (1 - 1e-6) ? roof : cap;
                bool Fits(double width)
                {
                    double y0 = r.Centre.Y - width / 2, y1 = r.Centre.Y + width / 2;
                    double half = h * Math.Min(grow / (width / w), Top(width) / h) / 2;
                    if (slot.Side == SlotSide.Inside && width > w && (y0 < Math.Min(-hullHalf, r.MinY) - Tolerance || y1 > Math.Max(hullHalf, r.MaxY) + Tolerance))
                        return false;
                    return others.All(o => o.MaxY <= y0 + Tolerance || o.MinY >= y1 - Tolerance || o.MaxZ <= slotZ - half + Tolerance || o.MinZ >= slotZ + half - Tolerance);
                }
                double target = Math.Max(Math.Sqrt(w * h * grow), need), width = w;
                for (int k = 0; k <= 12; k++)
                {
                    double tryWidth = target * Math.Pow(w / target, k / 12.0);
                    if (tryWidth > w * (1 + 1e-6) && Fits(tryWidth))
                    {
                        width = tryWidth;
                        break;
                    }
                }
                double fy = width / w, fz = Math.Min(grow / fy, Top(width) / h);
                if (fy <= 1 + 1e-6 && fz >= 1 - 1e-6)
                    continue;
                Vec3d Back(Vec3d c) => new(c.X, c.Y + r.Centre.Y, c.Z + slotZ);
                // Blocks that shared a solid (a tank's contents) still share it.
                var placedSolids = new Dictionary<ZoneSolid3D, ZoneSolid3D>(ReferenceEqualityComparer.Instance);
                foreach (var (old, shaped) in Reshape(blocks, r.Centre.Y, slotZ, fy, fz, 1, hasColumns))
                {
                    ZoneSolid3D? solid = null;
                    if (shaped.Solid is { } s0 && !placedSolids.TryGetValue(s0, out solid))
                        placedSolids[s0] = solid = s0 with { CenterM = Back(s0.CenterM) };
                    var placed = shaped with { CenterM = Back(shaped.CenterM), Solid = solid ?? shaped.Solid };
                    volumes[volumes.IndexOf(old)] = placed;
                    blocks[blocks.IndexOf(old)] = placed;
                    if (storedVolumes.Remove(old))
                        storedVolumes.Add(placed);
                }
            }
        }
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
            // Along the sphere's axis its length; across it, its width and height.
            bool alongX = Math.Abs(old.AxisM.X) >= Math.Abs(old.AxisM.Y);
            double sx = ball.LengthM / (alongX ? old.LengthM : old.WidthM), sy = ball.LengthM / (alongX ? old.WidthM : old.LengthM), sz = ball.LengthM / old.HeightM;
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
    static Scene3D Geometry3D(SceneSlice slice, List<ModuleVolume3D> modules, MaterialProfile? armor, double thicknessM, List<BayDoor> doors)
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
                // A straight edge beside a bay door through the armour stands in pieces either side of it, as in the plan.
                var stretches = ArmorPieces(p.X, p.Y, q.X, q.Y, doors);
                for (int k = 0; k < stretches.Count; k++)
                {
                    var a = stretches.Count > 1 || stretches[0].From != p.X ? new Vec2d(stretches[k].From, p.Y) : p;
                    var b = stretches.Count > 1 || stretches[0].To != q.X ? new Vec2d(stretches[k].To, q.Y) : q;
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
        text.Append(inv, $"|hull:{hull.LengthM:R},{hull.BeamM:R},{hull.DiameterM:R}");
        foreach (var st in hull.Stations)
            text.Append(inv, $";{st.XM:R},{st.HalfWidthM:R},{st.HalfHeightM:R}");
        foreach (var plate in geometry.Plates)
            text.Append(inv, $"|p:{plate.SlotId},{plate.Zone},{plate.Layer},{plate.StandoffM:R},{plate.ThicknessM:R},{plate.MaterialKey}");
        // The structural blocks' solids (contract 1.6.0); a tank's contents follow its fill and stay out.
        foreach (var v in geometry.Modules.Where(v => !storedVolumes.Contains(v) && v.Solid != null))
            text.Append(inv, $"|v:{v.SlotId},{v.ZoneId},{v.Solid!.Form},{v.Solid.LengthM:R},{v.Solid.WidthM:R},{v.Solid.HeightM:R},{v.Solid.VolumeM3:R},{v.Solid.HollowLengthM:R},{v.Solid.HollowWidthM:R}");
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

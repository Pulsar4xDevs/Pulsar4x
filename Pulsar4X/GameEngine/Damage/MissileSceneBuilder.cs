using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Weapons;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

namespace Pulsar4X.Damage;

/// <summary>
/// Builds the <see cref="ShipScene"/> a damage engine works on from a missile's design, the way <see cref="ShipSceneBuilder"/> builds a
/// ship's: the same frame (+X nose, +Y port), one top-down slice "plan" πD/4 deep, each part cut into the zones of its
/// <see cref="ComponentShapeSpec"/> (Column, Cylinder, Sphere or Bell solids, their resources' PartMat blends), and the armour as plates.
/// <para>The body is <see cref="MissileBody.Compute"/>'s: the sections nose first along +X, each part row one slot per part
/// (<see cref="SlotIdOf"/>), centred on the axis at its own designed diameter, and the fuel tank as slot <see cref="FuelSlotId"/>: the tank is the
/// design's full one (so the body and the scene hash do not change as the fuel burns), the fuel left filling it from the aft end across the
/// calibre, a bipropellant as its fuel aft and its oxidiser fore (as a ship's tank, <see cref="ShipSceneBuilder.StoredGoods"/>).
/// Nothing is placed that the data does not give: a tank has no wall of its own.</para>
/// <para>The armour (<see cref="OrdnanceDesign.Armor"/>) is <see cref="MissileArmor"/>'s skin: a plate down each side and one over the nose,
/// outside the body; the tail is open.</para>
/// <para>Module roles for a missile: a payload is a <see cref="ModuleRole.Magazine"/> (it holds the explosive), the electronics suite a
/// <see cref="ModuleRole.Sensor"/>, the engine an <see cref="ModuleRole.Engine"/>, the fuel a <see cref="ModuleRole.FuelTank"/>.</para>
/// </summary>
public static class MissileSceneBuilder
{
    /// <summary>The fuel tank's slot id.</summary>
    public const string FuelSlotId = "fuel";

    /// <summary>
    /// Smallest cell hint, metres (a ship's is 0.1 m, too coarse for a body a few centimetres across). The hint is a quarter of the
    /// diameter, no less than this: finer cells make a grid engine (SandSim) take a step per cell crossing, and a hit on a 15 cm missile
    /// then cost it over a second.
    /// </summary>
    public const double MinCellM = 0.02;

    /// <summary>The slot id of part <paramref name="copy"/> (0-based) of part row <paramref name="row"/> (0-based, in the design's component order).</summary>
    public static string SlotIdOf(int row, int copy) => "m" + row.ToString("00", CultureInfo.InvariantCulture) + "." + copy.ToString(CultureInfo.InvariantCulture);

    /// <summary>The scene of a missile of <paramref name="design"/> with <paramref name="fuel_kg"/> of fuel left.</summary>
    public static ShipScene Build(OrdnanceDesign design, ModDataStore data, double fuel_kg)
    {
        var rows = design.Components.Where(c => (c.design.ComponentMountType & ComponentMountType.Missile) == ComponentMountType.Missile && c.count > 0).ToList();
        // The tank is the design's, full or not: the body does not shrink as the fuel burns.
        double tank_kg = Math.Max(0, design.WetMass - design.DryMass);
        var body = MissileBody.Compute(rows, tank_kg, design.FuelDensity_kgm3);
        double diameter = Math.Max(body.Diameter_m, 1e-3);
        double t = design.ArmorThickness_m;
        double depth = Math.PI * diameter / 4;
        var table = new MaterialTable(data);
        var materials = new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal);
        var blocks = new List<SceneBlock>();
        var stored = new HashSet<SceneBlock>(ReferenceEqualityComparer.Instance);
        var volumes = new List<ModuleVolume3D>();
        var storedVolumes = new HashSet<ModuleVolume3D>(ReferenceEqualityComparer.Instance);
        var live = new List<(string SlotId, ComponentDesign Design)>();
        var modules = new List<SceneModule>();

        // Nose at +L/2, sections aft from there.
        double length = body.Length_m;
        double x = length / 2;
        int row = 0;
        foreach (var section in body.Sections)
        {
            if (section.Design == null)
            {
                // The fuel left fills the tank from its aft end.
                double full = tank_kg > 0 ? Math.Clamp(fuel_kg / tank_kg, 0, 1) : 0;
                double aft = x - section.Length_m;
                AddFuel(blocks, stored, volumes, storedVolumes, materials, table, data, design, Math.Min(fuel_kg, tank_kg), aft, aft + section.Length_m * full, diameter, depth, modules);
                x -= section.Length_m;
                continue;
            }
            double each = section.Length_m / Math.Max(1, section.Count);
            for (int k = 0; k < section.Count; k++)
            {
                var placement = new SlotPlacement
                {
                    SlotId = SlotIdOf(row, k),
                    ComponentDesignId = section.Design.UniqueID,
                    RectM = new RectM(x - each / 2, 0, each, section.Diameter_m),
                };
                ShipSceneBuilder.AddComponent(blocks, stored, volumes, storedVolumes, materials, table, data, null, placement, section.Design,
                    Ships.ShipDesignLayout.ShapeOf(section.Design, data), depth);
                live.Add((placement.SlotId, section.Design));
                x -= each;
            }
            row++;
        }

        // The outline is the outer face of the skin (the body's own when unarmoured).
        double hx = length / 2, hy = diameter / 2;
        var outline = new List<Vec2d> { new(-hx, -hy - t), new(hx + t, -hy - t), new(hx + t, hy + t), new(-hx, hy + t) };
        var plates = new List<ArmorPlate3D>();
        if (t > 0)
        {
            var armor = DamageMaterials.ForArmor(design.Armor.type, table);
            materials[armor.Key] = armor;
            AddArmor(blocks, plates, armor, hx, hy, t, depth);
        }

        var slice = new SceneSlice(ShipSceneBuilder.PlanSliceId, 2 * (hx + t), 2 * (hy + t), depth, outline, blocks);
        var materialList = materials.Values.ToList();
        foreach (var m in ShipSceneBuilder.Modules(live, data))
            modules.Add(m with { Role = RoleOf(live.First(l => l.SlotId == m.SlotId).Design, m.Role) });
        modules.Sort((a, b) => string.CompareOrdinal(a.SlotId, b.SlotId));
        var hull = ShipSceneBuilder.HullOf(outline, depth);
        var geometry = new Scene3D(plates, volumes);
        string hash = Hash(design, slice, materialList, stored, modules, hull, geometry, storedVolumes);
        return new ShipScene(design.UniqueID, 1, hash, materialList, new[] { slice }, Math.Max(MinCellM, diameter / 4), geometry)
        {
            Modules = modules,
            Hull = hull,
            MaterialLibrary = DamageMaterials.Library(data),
        };
    }

    /// <summary>A missile part's role: a payload holds the explosive (a magazine), the electronics suite steers (a sensor), else the ship role.</summary>
    static ModuleRole RoleOf(ComponentDesign design, ModuleRole shipRole)
    {
        // The payload attributes are subclasses of OrdnancePayloadAtb, kept under their own types.
        if (design.AttributesByType.Values.Any(a => a is OrdnancePayloadAtb))
            return ModuleRole.Magazine;
        if (design.HasAttribute<ElectronicsSuite>())
            return ModuleRole.Sensor;
        if (design.HasAttribute<NewtonionThrustAtb>())
            return ModuleRole.Engine;
        return shipRole;
    }

    /// <summary>
    /// The fuel tank from <paramref name="aftX"/> to <paramref name="foreX"/>: the fuel left as one block, or a bipropellant (a resource
    /// with a Composition) as its fuel aft and its oxidiser fore, each over its share of the volume.
    /// </summary>
    static void AddFuel(List<SceneBlock> blocks, ISet<SceneBlock> stored, List<ModuleVolume3D> volumes, ISet<ModuleVolume3D> storedVolumes,
        IDictionary<string, MaterialProfile> materials, MaterialTable table, ModDataStore data, OrdnanceDesign design, double fuel_kg,
        double aftX, double foreX, double diameter, double depth, List<SceneModule> modules)
    {
        if (!(fuel_kg > 0) || !(foreX > aftX))
            return;
        string fuelType = design.FuelType ?? "";
        var parts = new List<(MaterialProfile Profile, double Mass)>();
        if (data.ProcessedMaterials.TryGetValue(fuelType, out var blueprint) && blueprint.Composition is { Count: > 0 } composition
            && composition.Values.Sum() > 0 && composition.Keys.All(data.ParticleMaterials.ContainsKey))
        {
            double sum = composition.Values.Sum();
            // Fuel first (aft), oxidiser after (fore).
            foreach (var (partId, fraction) in composition.OrderBy(p => data.ParticleMaterials[p.Key].Oxidiser).ThenBy(p => p.Key, StringComparer.Ordinal))
                parts.Add((DamageMaterials.FromShape(table.PartMatProfile(partId)), fuel_kg * fraction / sum));
        }
        else
        {
            parts.Add((DamageMaterials.FromShape(table.ContentsProfileOf(fuelType, design.FuelDensity_kgm3)), fuel_kg));
        }

        double volume = parts.Sum(p => p.Mass / Math.Max(1e-9, p.Profile.DensityKgM3));
        double from = aftX;
        var solidPlacement = new SlotPlacement { SlotId = FuelSlotId, ComponentDesignId = "fuel:" + fuelType, RectM = new RectM((aftX + foreX) / 2, 0, foreX - aftX, diameter) };
        var zone = new ShapeZone { Side = ShapeSide.Center, X = 0, W = 1, H = 1 };
        var solid = ZoneSolids.Of(solidPlacement, zone, ZoneForm.Cylinder, diameter);
        double cut = 0;
        foreach (var (profile, mass) in parts)
        {
            double share = mass / Math.Max(1e-9, profile.DensityKgM3) / volume;
            double to = from + (foreX - aftX) * share;
            materials[profile.Key] = profile;
            var block = new SceneBlock(FuelSlotId, BlockShape.Rectangle, new Rect2d(from, -diameter / 2, to - from, diameter), profile.Key,
                BondKind.Loose, BlockContents.Fuel, mass);
            blocks.Add(block);
            stored.Add(block);
            double next = Math.Min(1, cut + share);
            var v = ZoneSolids.Module(block, "contents", solid, cut, next);
            volumes.Add(v);
            storedVolumes.Add(v);
            cut = next;
            from = to;
        }
        modules.Add(new SceneModule(FuelSlotId, "fuel:" + fuelType, "Fuel", ModuleRole.FuelTank, fuel_kg, volume, 0, ModuleMount.Internal,
            Array.Empty<ModuleRole>()));
    }

    /// <summary>The skin: a plate down each side (the body's length) and one over the nose (the outer diameter), each its own slot "armor.&lt;n&gt;".</summary>
    static void AddArmor(List<SceneBlock> blocks, List<ArmorPlate3D> plates, MaterialProfile armor, double hx, double hy, double t, double depth)
    {
        double hz = depth / 2;
        var pieces = new (Rect2d Bounds, Vec2d P, Vec2d Q, HullZone Zone, double Length)[]
        {
            (new Rect2d(-hx, -hy - t, 2 * hx, t), new Vec2d(-hx, -hy - t), new Vec2d(hx, -hy - t), HullZone.Broadside, 2 * hx),
            (new Rect2d(hx, -hy - t, t, 2 * (hy + t)), new Vec2d(hx + t, -hy - t), new Vec2d(hx + t, hy + t), HullZone.Bow, 2 * (hy + t)),
            (new Rect2d(-hx, hy, 2 * hx, t), new Vec2d(hx, hy + t), new Vec2d(-hx, hy + t), HullZone.Broadside, 2 * hx),
        };
        for (int i = 0; i < pieces.Length; i++)
        {
            var (bounds, p, q, zone, length) = pieces[i];
            string id = ShipSceneBuilder.ArmorPrefix + i.ToString(CultureInfo.InvariantCulture);
            blocks.Add(new SceneBlock(id, BlockShape.Rectangle, bounds, armor.Key, BondKind.Welded, BlockContents.Armor,
                length * t * depth * armor.DensityKgM3, t));
            plates.Add(new ArmorPlate3D(new[] { new Vec3d(p.X, p.Y, -hz), new Vec3d(q.X, q.Y, -hz), new Vec3d(q.X, q.Y, hz), new Vec3d(p.X, p.Y, hz) },
                t, armor.Key) { SlotId = id, Zone = zone });
        }
    }

    /// <summary>FNV-1a 64 over the missile's structure, as <see cref="ShipSceneBuilder"/> hashes a ship's: the fuel left is not in it.</summary>
    static string Hash(OrdnanceDesign design, SceneSlice slice, List<MaterialProfile> materials, ISet<SceneBlock> stored, List<SceneModule> modules,
        HullBody3D hull, Scene3D geometry, ISet<ModuleVolume3D> storedVolumes)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(inv, $"missile|{design.UniqueID}|{design.DesignVersion}|{slice.WidthM:R},{slice.HeightM:R},{slice.DepthM:R}");
        foreach (var m in modules.Where(m => m.SlotId != FuelSlotId))
            text.Append(inv, $"|m:{m.SlotId},{m.DesignId},{m.Name},{m.Role},{m.MassKg:R},{m.VolumeM3:R}");
        text.Append(inv, $"|hull:{hull.LengthM:R},{hull.BeamM:R},{hull.DiameterM:R}");
        foreach (var plate in geometry.Plates)
            text.Append(inv, $"|p:{plate.SlotId},{plate.Zone},{plate.ThicknessM:R},{plate.MaterialKey}");
        foreach (var v in geometry.Modules.Where(v => !storedVolumes.Contains(v) && v.Solid != null))
            text.Append(inv, $"|v:{v.SlotId},{v.ZoneId},{v.Solid!.Form},{v.Solid.LengthM:R},{v.Solid.WidthM:R},{v.Solid.HeightM:R}");
        return ShipSceneBuilder.StructureHash(text, slice, materials, stored);
    }
}

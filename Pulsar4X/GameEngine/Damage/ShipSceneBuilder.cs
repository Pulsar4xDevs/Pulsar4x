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
using Pulsar4X.Ships;

namespace Pulsar4X.Damage;

/// <summary>
/// Builds the <see cref="ShipScene"/> a damage engine works on from a ship's design and its live components.
/// Interim layout until the ship layout work lands: one top-down slice, the design's rows front to back from the nose,
/// each component a square of side ∛volume, rows centred port-starboard, and four armour plates around the lot.
/// </summary>
public static class ShipSceneBuilder
{
    public const string PlanSliceId = "plan";

    /// <summary>Slot ids of the four armour plates. Pulsar does not map them to components.</summary>
    public const string ArmorFore = "armor.fore", ArmorAft = "armor.aft", ArmorPort = "armor.port", ArmorStarboard = "armor.starboard";

    /// <summary>Smallest component side, metres.</summary>
    const double MinSideM = 0.1;

    public static ShipScene Build(Entity ship)
    {
        // An entity that is not a ship (a colony's installations) has no design: its components are all "extra" rows.
        var design = ship.TryGetDataBlob<ShipInfoDB>(out var info) ? info.Design : null;
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The entity has no components to build a damage scene from.", nameof(ship));
        var rows = Rows(design, instances);

        double side(ComponentInstance c) => Math.Max(MinSideM, Math.Cbrt(Math.Max(c.Design.VolumePerUnit, 0)));
        double length = rows.Sum(r => r.Max(side));
        double width = rows.Count == 0 ? MinSideM : rows.Max(r => r.Sum(side));
        double depth = rows.Count == 0 ? MinSideM : rows.Max(r => r.Max(side));
        length = Math.Max(length, MinSideM);

        var materials = new Dictionary<string, MaterialProfile>();
        var blocks = new List<SceneBlock>();
        double x = length / 2; // the nose
        foreach (var row in rows)
        {
            double rowLength = row.Max(side);
            double y = -row.Sum(side) / 2;
            foreach (var c in row)
            {
                double s = side(c);
                var material = DamageMaterials.ForComponent(c.Design);
                materials[material.Key] = material;
                blocks.Add(new SceneBlock(c.SlotId!, BlockShape.Rectangle, new Rect2d(x - rowLength / 2 - s / 2, y, s, s),
                    material.Key, BondKind.Bolted, BlockContents.Solid, c.Design.MassPerUnit));
                y += s;
            }
            x -= rowLength;
        }

        var (armorType, thicknessMm) = design?.Armor ?? default;
        double t = armorType != null ? Math.Max(0, thicknessMm) / 1000.0 : 0;
        if (t > 0)
        {
            var armor = DamageMaterials.ForArmor(armorType!);
            materials[armor.Key] = armor;
            double hl = length / 2, hw = width / 2;
            void plate(string id, Rect2d r) => blocks.Add(new SceneBlock(id, BlockShape.Rectangle, r, armor.Key, BondKind.Welded,
                BlockContents.Armor, r.Area * depth * armor.DensityKgM3, t));
            plate(ArmorFore, new Rect2d(hl, -hw - t, t, width + 2 * t));
            plate(ArmorAft, new Rect2d(-hl - t, -hw - t, t, width + 2 * t));
            plate(ArmorPort, new Rect2d(-hl, hw, length, t));
            plate(ArmorStarboard, new Rect2d(-hl, -hw - t, length, t));
        }

        double hx = length / 2 + t, hy = width / 2 + t;
        var outline = new[] { new Vec2d(hx, hy), new Vec2d(-hx, hy), new Vec2d(-hx, -hy), new Vec2d(hx, -hy) };
        var slice = new SceneSlice(PlanSliceId, 2 * hx, 2 * hy, depth, outline, blocks);
        var materialList = materials.Values.OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
        string hash = Hash(design, slice, materialList);
        return new ShipScene(design?.UniqueID ?? "entity:" + ship.Id, design?.DesignVersion ?? 0, hash, materialList, new[] { slice }, Math.Max(MinSideM, depth / 8));
    }

    /// <summary>
    /// The live components in rows: the design's rows first (by slot id), then any component whose slot id is not a
    /// design row slot (refits, old saves), one row per design at the back.
    /// </summary>
    static List<List<ComponentInstance>> Rows(ShipDesign? design, ComponentInstancesDB instances)
    {
        var rows = new List<List<ComponentInstance>>();
        var placed = new HashSet<ComponentInstance>();
        for (int r = 0; design != null && r < design.Components.Count; r++)
        {
            var (componentDesign, count) = design.Components[r];
            var row = new List<ComponentInstance>();
            for (int n = 0; n < count; n++)
                if (instances.BySlot.TryGetValue(ShipFactory.SlotIdFor(r, n, componentDesign), out var c))
                    row.Add(c);
            placed.UnionWith(row);
            if (row.Count > 0)
                rows.Add(row);
        }
        foreach (var extra in instances.BySlot.Values.Where(c => !placed.Contains(c))
                     .OrderBy(c => c.SlotId, StringComparer.Ordinal).GroupBy(c => c.Design.UniqueID))
            rows.Add(extra.ToList());
        return rows;
    }

    /// <summary>FNV-1a 64 over everything an engine sees, as hex.</summary>
    static string Hash(ShipDesign? design, SceneSlice slice, List<MaterialProfile> materials)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(inv, $"{design?.UniqueID}|{design?.DesignVersion}|{slice.WidthM:R},{slice.HeightM:R},{slice.DepthM:R}");
        foreach (var m in materials)
            text.Append(inv, $"|{m.Key},{m.DensityKgM3:R},{m.HeatCapacityJKgK:R},{m.ThermalConductivityWmK:R},{m.MeltingPointK:R},{m.YieldStrengthPa:R},{m.TensileStrengthPa:R},{m.HardnessBrinell:R},{m.Reflectivity:R},{m.Elasticity:R}");
        foreach (var b in slice.Blocks)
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
/// Pulsar's material table for damage engines. Armour resources Pulsar knows get handbook values; anything else is
/// read from its blueprint. Components are a blend of structure and machinery at the component's own density.
/// </summary>
public static class DamageMaterials
{
    static readonly Dictionary<string, MaterialProfile> KnownArmor = new()
    {
        // key, density, cp, k, melt K, yield Pa, UTS Pa, HB, reflectivity (near IR)
        ["stainless-steel"] = new("stainless-steel", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6),
        ["aluminium"] = new("aluminium", 2700, 900, 167, 925, 276e6, 310e6, 95, 0.9),
        ["titanium"] = new("titanium", 4430, 526, 6.7, 1878, 880e6, 950e6, 334, 0.55),
        ["plastic"] = new("plastic", 1175, 1500, 0.2, 430, 50e6, 65e6, 20, 0.05),
    };

    public static MaterialProfile ForArmor(ArmorBlueprint armor)
    {
        if (KnownArmor.TryGetValue(armor.ResourceID, out var known))
            return known with { DensityKgM3 = armor.Density > 0 ? armor.Density : known.DensityKgM3 };
        // TensileStrength on the blueprint is MPa.
        double uts = armor.TensileStrength * 1e6;
        return new MaterialProfile(string.IsNullOrEmpty(armor.ResourceID) ? "armor:" + armor.UniqueID : armor.ResourceID,
            armor.Density, armor.ThermalCapacity, armor.ThermalConductivity, armor.MeltingZeroPoint, 0.8 * uts, uts, uts / 3.45e6,
            armor.PhotonReflectivityPeak, armor.Elasticity);
    }

    /// <summary>A blend for a component: light-alloy and steel structure and machinery, at the design's density.</summary>
    public static MaterialProfile ForComponent(ComponentDesign design)
    {
        double density = design.Density > 0 ? design.Density
            : design.VolumePerUnit > 0 ? design.MassPerUnit / design.VolumePerUnit : 2000;
        return new MaterialProfile("component:" + design.UniqueID, density, 700, 50, 1200, 200e6, 300e6, 100, 0.3);
    }
}

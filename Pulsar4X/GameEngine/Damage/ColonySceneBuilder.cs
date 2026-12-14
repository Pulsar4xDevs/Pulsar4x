using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

namespace Pulsar4X.Damage;

/// <summary>
/// Builds the damage scene of a colony from its installed facilities (see <see cref="ColonyLayoutBuilder"/>), in the same
/// <see cref="ShipScene"/> contract the ship scenes use. Colony frame: +X east along the strip, +Y north, +Z up; the strip is
/// centred on the origin and stands on the ground at Z = 0.
/// <para>One top-down plan slice, as deep as the tallest facility. Each cell of each lot is cut into its facility's Shape
/// zones exactly as a ship component is (<see cref="ShipSceneBuilder.AddComponent"/>), its blocks carrying the SlotId of the
/// first installation the cell stands for and the mass of all of them. There is no armour ring: a facility's walls are its
/// shell zones. The outline is the strip's rectangle. <see cref="ShipScene.Geometry3D"/> has one box per block standing on
/// the ground, as tall as its facility, for engines that fire from above.</para>
/// <para>Deterministic. The hash covers the structure (lots, cells, structural blocks, their materials), not health and not
/// what the storage facilities hold.</para>
/// </summary>
public static class ColonySceneBuilder
{
    public const string PlanSliceId = ShipSceneBuilder.PlanSliceId;

    /// <summary>Smallest cell hint, metres.</summary>
    const double MinCellHintM = 0.5;

    /// <summary>The cell hint keeps a grid engine's grid at most this many cells along the strip.</summary>
    const double MaxCellsAlong = 1024;

    /// <summary>The scene of a colony entity's installations.</summary>
    public static ShipScene Build(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The colony has no installations to build a damage scene from.", nameof(colony));
        var data = colony.Manager?.Game?.StartingGameData ?? new ModDataStore();
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        return Build(ColonyLayoutBuilder.Build(instances, data), data, cargo, "colony:" + colony.Id);
    }

    /// <summary>The scene of a layout; <paramref name="cargo"/> fills the storage facilities, <paramref name="sceneId"/> is the scene's DesignId.</summary>
    public static ShipScene Build(ColonyLayout layout, ModDataStore data, CargoStorageDB? cargo, string sceneId)
    {
        var table = new MaterialTable(data);
        var materials = new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal);
        var blocks = new List<SceneBlock>();
        var stored = new HashSet<SceneBlock>(ReferenceEqualityComparer.Instance);
        var heights = new List<double>();
        double depth = 0;

        foreach (var lot in layout.Lots)
        {
            depth = Math.Max(depth, lot.Footprint.HeightM);
            foreach (var cell in lot.Cells)
            {
                var placement = new SlotPlacement { SlotId = cell.SlotIds[0], ComponentDesignId = lot.Design.UniqueID, RectM = cell.RectM };
                ShipSceneBuilder.AddComponent(blocks, stored, materials, table, data, cargo, placement, lot.Design, lot.Shape, cell.SlotIds.Count);
                while (heights.Count < blocks.Count)
                    heights.Add(lot.Footprint.HeightM);
            }
        }
        if (!(depth > 0))
            depth = 1;

        double hx = layout.LengthM / 2, hy = layout.WidthM / 2;
        var outline = new List<Vec2d> { new(-hx, -hy), new(hx, -hy), new(hx, hy), new(-hx, hy) };
        var slice = new SceneSlice(PlanSliceId, layout.LengthM, layout.WidthM, depth, outline, blocks);
        var materialList = materials.Values.ToList();

        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.Append("colony");
        foreach (var lot in layout.Lots)
            text.Append(inv, $"|{lot.Design.UniqueID},{lot.Design.DesignVersion},{lot.Count},{lot.RectM.Centre.X:R},{lot.RectM.Centre.Y:R},{lot.Footprint.HeightM:R}");
        string hash = ShipSceneBuilder.StructureHash(text, slice, materialList, stored);

        var modules = new List<ModuleVolume3D>();
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            double hz = heights[i] / 2;
            modules.Add(new ModuleVolume3D(b.SlotId, new Vec3d(b.BoundsM.Center.X, b.BoundsM.Center.Y, hz),
                new Vec3d(b.BoundsM.Width / 2, b.BoundsM.Height / 2, hz), b.MaterialKey, b.MassKg, b.Contents));
        }
        double cellHint = Math.Max(MinCellHintM, Math.Max(layout.LengthM, layout.WidthM) / MaxCellsAlong);
        return new ShipScene(sceneId, 1, hash, materialList, new[] { slice }, cellHint, new Scene3D(Array.Empty<ArmorPlate3D>(), modules));
    }

    /// <summary>
    /// A zone of a facility cell as a rectangle about the cell's centre, metres (+X east, +Y north): what the colony view
    /// draws for the zone. The same rectangle <see cref="Build(ColonyLayout, ModDataStore, CargoStorageDB?, string)"/> gives its block.
    /// </summary>
    public static Rect2d ZoneRect(FacilityFootprint footprint, ShapeZone zone)
        => ShipSceneBuilder.ZoneBounds(new SlotPlacement { SlotId = "", ComponentDesignId = "", RectM = new RectM(0, 0, footprint.LengthM, footprint.WidthM) }, zone);
}

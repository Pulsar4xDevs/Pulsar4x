using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

namespace Pulsar4X.Colonies.Impact;

/// <summary>The 3D solid a piece of a colony's installation is, inside its box (<see cref="SitePiece.Min"/>..<see cref="SitePiece.Max"/>).</summary>
public enum SiteSolid
{
    /// <summary>A box.</summary>
    Box,
    /// <summary>An upright elliptic cylinder in the box (a vertical tank, a round building).</summary>
    Cylinder,
    /// <summary>Half an ellipsoid standing on the box's floor, as tall as the box (a habitat dome).</summary>
    Dome,
    /// <summary>An ellipsoid filling the box (a spherical tank).</summary>
    Ellipsoid,
    /// <summary>An elliptic cone on the box's floor (a spoil heap).</summary>
    Cone,
    /// <summary>An open-topped, waisted cylinder (a cooling tower).</summary>
    Tower,
    /// <summary>A lattice frame filling the box: legs, braces and a head (a headframe, a gantry).</summary>
    Frame,
    /// <summary>A ring of walls round the box, open at top and bottom (a perimeter wall).</summary>
    Fence,
}

/// <summary>
/// One solid of a colony installation, in the site frame (metres: +X east, +Y north, +Z up, Z = 0 the ground). A <see cref="Hollow"/>
/// piece is walls <see cref="WallM"/> thick round an empty inside (a hall, a tank, a dome); <see cref="VolumeM3"/> is the solid
/// material only. <see cref="MassKg"/> is the zone's share of the installations' mass (times the installations the cell stands for).
/// </summary>
public sealed record SitePiece(string SlotId, int Lot, int Zone, string ZoneId, RiseForm Rise, SiteSolid Solid, Vec3d Min, Vec3d Max,
    bool Hollow, double WallM, string MaterialKey, BlockContents Contents, double MassKg, double VolumeM3)
{
    public Vec3d Centre => new((Min.X + Max.X) / 2, (Min.Y + Max.Y) / 2, (Min.Z + Max.Z) / 2);
    public Vec3d Size => new(Max.X - Min.X, Max.Y - Min.Y, Max.Z - Min.Z);
    /// <summary>Some of the piece is below the ground.</summary>
    public bool Buried => Min.Z < -1e-9;
    /// <summary>Share of the piece's height below the ground.</summary>
    public double BuriedShare => Max.Z > Min.Z ? Math.Clamp(-Min.Z / (Max.Z - Min.Z), 0, 1) : 0;
}

/// <summary>Ground dug out for an installation: a pit (benched, its floor narrower), a shaft, or the room a buried piece stands in.</summary>
public sealed record SiteDig(string SlotId, int Zone, RiseForm Kind, Vec3d Min, Vec3d Max, double FloorShare = 1)
{
    public double VolumeM3
    {
        get
        {
            double l = Max.X - Min.X, w = Max.Y - Min.Y, h = Max.Z - Min.Z;
            // A frustum from the full box at the top to FloorShare of it at the bottom.
            double f = FloorShare;
            return l * w * h * (1 + f + f * f) / 3;
        }
    }
}

/// <summary>A layer of ground under the whole patch, from <see cref="TopM"/> down to <see cref="BottomM"/> (Z, metres, negative below the surface).</summary>
public sealed record SiteGroundLayer(string SlotId, string MaterialKey, double TopM, double BottomM, double DensityKgM3);

/// <summary>One drawn copy of a facility (a layout cell) standing for the installations in <see cref="SlotIds"/>, as its 3D pieces.</summary>
public sealed record SiteCell(int Lot, string DesignId, string Name, string Kind, Vec3d Min, Vec3d Max, IReadOnlyList<string> SlotIds, IReadOnlyList<SitePiece> Pieces)
{
    public Vec3d Centre => new((Min.X + Max.X) / 2, (Min.Y + Max.Y) / 2, 0);
    public double MassKg => Pieces.Sum(p => p.MassKg);
}

/// <summary>
/// A colony's installations as 3D solids on a patch of ground (<see cref="ColonySite3DBuilder"/>): every layout cell at its plan place
/// and footprint, each shape zone stood up by its <see cref="ZoneRise"/> into a box, cylinder, dome, tower, frame, cone or fence,
/// pits and shafts dug into the ground, buried pieces in holes of their own, and the ground's layers (regolith on bedrock) from
/// Pulsar's materials. Frame: +X east, +Y north, +Z up, the ground's surface at Z = 0, the layout's centre at the origin.
/// </summary>
public sealed record ColonySite3D(
    double MinX, double MinY, double MaxX, double MaxY,
    double TopM, double BottomM,
    IReadOnlyList<SiteCell> Cells,
    IReadOnlyList<SiteDig> Digs,
    IReadOnlyList<SiteGroundLayer> Ground,
    IReadOnlyList<MaterialProfile> Materials,
    ColonyLayout Layout)
{
    public double LengthM => MaxX - MinX;
    public double WidthM => MaxY - MinY;
    public IEnumerable<SitePiece> Pieces => Cells.SelectMany(c => c.Pieces);

    /// <summary>The cell that stands for <paramref name="slotId"/>, or null.</summary>
    public SiteCell? CellOf(string slotId) => Cells.FirstOrDefault(c => c.SlotIds.Contains(slotId));
}

/// <summary>
/// Builds a colony's <see cref="ColonySite3D"/> from its installations (the same <see cref="ColonyLayout"/> the Layout tab and the
/// side cut use), their templates' Shape zones with their rises and forms, and the mod data's materials. Pure and deterministic.
/// <para>How a zone stands up (its plan rectangle from <see cref="ColonySceneBuilder.ZoneRect"/>, Base and Top times the Site's height):
/// Block a box (a cylinder when the zone is a disc or names a Cylinder form, an ellipsoid for a Sphere form); Hall and Sawtooth a hollow
/// box (a hollow cylinder when round: a vertical tank); Dome a hollow half ellipsoid; Tower a hollow open-topped waisted cylinder;
/// Mast a lattice frame; Heap a cone; Wall a fence round the zone; Pit a benched hole, the zone's mass a layer on its floor; Shaft a
/// straight hole lined with walls. A Rise's WidthM narrows the piece both ways (a shaft or a headframe keeps its own size).</para>
/// <para>Mass: each zone's share of the design's mass by the zone resources (<see cref="ZoneMassNormalizer"/>), times the
/// installations the cell stands for; its material the zone's blended PartMats (<see cref="ShipSceneBuilder.StructureMaterial"/>).
/// A storage facility's goods fill its first contents zone, as in the side cut.</para>
/// </summary>
public static class ColonySite3DBuilder
{
    /// <summary>Share of a frame's box its members fill.</summary>
    public const double FrameSolidity = 0.12;
    /// <summary>Share of a cooling tower's box inside its shell (it is waisted).</summary>
    public const double TowerSection = 0.8 * Math.PI / 4;
    /// <summary>A pit's floor, as a share of its top, each way.</summary>
    public const double PitFloorShare = 0.4;

    public const string RegolithSlot = ColonySceneBuilder.RegolithSlot, RockSlot = ColonySceneBuilder.RockSlot;

    /// <summary>The site of a colony entity's installations.</summary>
    public static ColonySite3D Build(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The colony has no installations.", nameof(colony));
        var data = colony.Manager?.Game?.StartingGameData ?? new ModDataStore();
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        Dictionary<string, RotatedRect>? built = null;
        if (ColonyLayouts.Ensure(colony) is { } saved)
        {
            built = new Dictionary<string, RotatedRect>(StringComparer.Ordinal);
            foreach (var plot in saved.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null && p.InstallationId != null))
                if (instances.AllComponents.TryGetValue(plot.InstallationId!, out var part))
                    built[part.SlotId ?? part.UniqueID] = plot.Footprint!.Value;
        }
        return Build(ColonyLayoutBuilder.Build(instances, data), data, cargo, ColonySceneBuilder.RegolithAt(colony), built);
    }

    /// <summary>
    /// The site of <paramref name="layout"/> on <paramref name="regolithM"/> of regolith (<see cref="ColonySceneBuilder.RegolithAt"/>). With
    /// <paramref name="built"/>, the built footprints of the colony's saved layout by slot id, each cell stands where its first installation's
    /// footprint was saved, its box round that turned footprint, in the colony frame, and a cell with none is not on the ground.
    /// </summary>
    public static ColonySite3D Build(ColonyLayout layout, ModDataStore data, CargoStorageDB? cargo, double regolithM = ColonySceneBuilder.RegolithM,
        IReadOnlyDictionary<string, RotatedRect>? built = null)
    {
        var table = new MaterialTable(data);
        var regolith = DamageMaterials.FromShape(table.PartMatProfile(ColonySceneBuilder.RegolithMaterial));
        var rock = DamageMaterials.FromShape(table.PartMatProfile(ColonySceneBuilder.RockMaterial));
        var materials = new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal) { [regolith.Key] = regolith, [rock.Key] = rock };
        var cells = new List<SiteCell>();
        var digs = new List<SiteDig>();
        double top = 0, bottom = 0;
        for (int l = 0; l < layout.Lots.Count; l++)
        {
            var lot = layout.Lots[l];
            foreach (var cell in lot.Cells)
            {
                var c = cell.RectM;
                if (built != null)
                {
                    if (cell.SlotIds.FirstOrDefault(built.ContainsKey) is not { } placed)
                        continue;
                    c = built[placed].Bounds();
                }
                var pieces = new List<SitePiece>();
                string slot = cell.SlotIds.Count > 0 ? cell.SlotIds[0] : lot.Design.UniqueID;
                AddFacility(pieces, digs, materials, table, data, cargo, slot, l, lot, c.Centre.X, c.Centre.Y, Math.Max(1, cell.SlotIds.Count));
                double hi = pieces.Count > 0 ? pieces.Max(p => p.Max.Z) : 0, lo = pieces.Count > 0 ? pieces.Min(p => p.Min.Z) : 0;
                top = Math.Max(top, hi);
                bottom = Math.Min(bottom, lo);
                cells.Add(new SiteCell(l, lot.Design.UniqueID, lot.Design.Name, lot.Kind, new Vec3d(c.MinX, c.MinY, Math.Min(0, lo)), new Vec3d(c.MaxX, c.MaxY, hi),
                    cell.SlotIds, pieces));
            }
        }
        foreach (var d in digs)
            bottom = Math.Min(bottom, d.Min.Z);
        double groundDepth = Math.Max(regolithM + ColonySceneBuilder.RockM, -bottom + ColonySceneBuilder.RockUnderDigM);
        var ground = new List<SiteGroundLayer>
        {
            new(RegolithSlot, regolith.Key, 0, -regolithM, regolith.DensityKgM3),
            new(RockSlot, rock.Key, -regolithM, -groundDepth, rock.DensityKgM3),
        };
        double m = ColonySceneBuilder.MarginM;
        double minX = -layout.LengthM / 2, minY = -layout.WidthM / 2, maxX = layout.LengthM / 2, maxY = layout.WidthM / 2;
        if (built != null && cells.Count > 0)
            (minX, minY, maxX, maxY) = (cells.Min(c => c.Min.X), cells.Min(c => c.Min.Y), cells.Max(c => c.Max.X), cells.Max(c => c.Max.Y));
        return new ColonySite3D(minX - m, minY - m, maxX + m, maxY + m, top, -groundDepth,
            cells, digs, ground, materials.Values.ToList(), layout);
    }

    /// <summary>One facility alone, about the origin, its length along X and its front to the south: the model of it that every view shows.</summary>
    public static ColonySite3D Facility(ComponentDesign design, ComponentShapeSpec shape, FacilityFootprint footprint, ModDataStore data)
    {
        var cell = new ColonyLayoutCell(new RectM(0, 0, footprint.LengthM, footprint.WidthM), new[] { design.UniqueID });
        var lot = new ColonyLot(design, FacilityFootprints.KindOf(design, shape), 1, 1, footprint, shape, cell.RectM, 1, 1, new[] { cell });
        return Build(new ColonyLayout(footprint.LengthM, footprint.WidthM, new[] { lot }), data, null);
    }

    /// <summary>Volume of solid material in a piece of <paramref name="solid"/> form, its box <paramref name="l"/> x <paramref name="w"/> x <paramref name="h"/>, walls <paramref name="wall"/> thick when hollow.</summary>
    public static double VolumeOf(SiteSolid solid, double l, double w, double h, bool hollow, double wall)
    {
        double Full(double a, double b, double c) => a <= 0 || b <= 0 || c <= 0 ? 0 : solid switch
        {
            SiteSolid.Box => a * b * c,
            SiteSolid.Cylinder => Math.PI / 4 * a * b * c,
            SiteSolid.Dome => Math.PI / 6 * a * b * c,
            SiteSolid.Ellipsoid => Math.PI / 6 * a * b * c,
            SiteSolid.Cone => Math.PI / 12 * a * b * c,
            SiteSolid.Tower => TowerSection * a * b * c,
            SiteSolid.Frame => FrameSolidity * a * b * c,
            _ => a * b * c,
        };
        if (solid == SiteSolid.Fence)
            return Math.Max(0, 2 * (l + w) * wall - 4 * wall * wall) * h;
        double v = Full(l, w, h);
        if (!hollow || wall <= 0)
            return v;
        // Walls all round; a closed form has a roof too (a tower is open-topped, a dome's inside is its own shape).
        double roof = solid is SiteSolid.Tower ? 0 : wall;
        double inner = solid == SiteSolid.Dome ? Full(l - 2 * wall, w - 2 * wall, h - wall) : Full(l - 2 * wall, w - 2 * wall, h - roof);
        return Math.Max(v - inner, v * 0.02);
    }

    static void AddFacility(List<SitePiece> pieces, List<SiteDig> digs, IDictionary<string, MaterialProfile> materials, MaterialTable table, ModDataStore data,
        CargoStorageDB? cargo, string slot, int lotIndex, ColonyLot lot, double cx, double cy, int units)
    {
        var shape = lot.Shape;
        var design = lot.Design;
        if (shape.Zones.Count == 0)
            return;
        var footprint = lot.Footprint;
        double height = footprint.HeightM > 0 ? footprint.HeightM : 1;
        var zoneMasses = ZoneMassNormalizer.Normalize(shape, design.ResourceCosts).Zones;
        double structureTotal = zoneMasses.Sum(z => (double)z.Total);
        int fallbackZone = Math.Max(0, shape.Zones.FindIndex(z => z.Contents == null));
        var goods = ShipSceneBuilder.StoredGoods(table, cargo, design, units);

        for (int i = 0; i < shape.Zones.Count; i++)
        {
            var zone = shape.Zones[i];
            var rise = FacilityElevations.RiseOf(zone);
            var r = ColonySceneBuilder.ZoneRect(footprint, zone);
            double x0 = cx + r.X, x1 = cx + r.MaxX, y0 = cy + r.Y, y1 = cy + r.MaxY;
            if (!(x1 > x0) || !(y1 > y0))
                continue;
            if (rise.WidthM is double width && width > 0)
            {
                (x0, x1) = Narrow(x0, x1, width);
                (y0, y1) = Narrow(y0, y1, width);
            }
            double b = rise.Base * height, t = rise.Top * height;
            if (rise.Form != RiseForm.Pit && t - b < FacilityElevations.MinPieceM)
                t = b + FacilityElevations.MinPieceM;
            double span = Math.Min(x1 - x0, y1 - y0);
            double wall = WallOf(zone, rise, footprint, span, Math.Abs(t - b));
            bool round = zone.Op is ZoneOp.Disc or ZoneOp.Bell || zone.Form == ZoneForm.Cylinder;
            double zoneMass = (structureTotal > 0 ? design.MassPerUnit * zoneMasses[i].Total / structureTotal
                : i == fallbackZone ? design.MassPerUnit : 0) * units;
            var material = zoneMass > 0 ? ShipSceneBuilder.StructureMaterial(table, data, zoneMasses[i], design) : null;
            if (material != null)
                materials[material.Key] = material;
            var contents = ShipSceneBuilder.ContentsOf(zone);
            string zoneId = string.IsNullOrEmpty(zone.Id) ? $"zone{i}" : zone.Id;

            SitePiece Piece(SiteSolid solid, double a0, double a1, double c0, double c1, double z0, double z1, bool hollow, double mass)
            {
                double vol = VolumeOf(solid, a1 - a0, c1 - c0, z1 - z0, hollow, wall);
                return new SitePiece(slot, lotIndex, i, zoneId, rise.Form, solid, new Vec3d(a0, c0, z0), new Vec3d(a1, c1, z1), hollow, hollow || solid == SiteSolid.Fence ? wall : 0,
                    material?.Key ?? ColonySceneBuilder.RockMaterial, contents, mass, vol);
            }

            switch (rise.Form)
            {
                case RiseForm.Pit:
                {
                    double depth = Math.Max(-b, FacilityElevations.MinPieceM);
                    digs.Add(new SiteDig(slot, i, RiseForm.Pit, new Vec3d(x0, y0, -depth), new Vec3d(x1, y1, 0), PitFloorShare));
                    double fx = (x1 - x0) * PitFloorShare / 2, fy = (y1 - y0) * PitFloorShare / 2, mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
                    double floor = Math.Min(wall, depth / 8);
                    if (zoneMass > 0)
                        pieces.Add(Piece(SiteSolid.Box, mx - fx, mx + fx, my - fy, my + fy, -depth, -depth + floor, false, zoneMass));
                    break;
                }
                case RiseForm.Shaft:
                {
                    double depth = Math.Max(-b, FacilityElevations.MinPieceM);
                    digs.Add(new SiteDig(slot, i, RiseForm.Shaft, new Vec3d(x0, y0, -depth), new Vec3d(x1, y1, 0)));
                    if (zoneMass > 0)
                        pieces.Add(Piece(round ? SiteSolid.Cylinder : SiteSolid.Box, x0, x1, y0, y1, -depth, 0, true, zoneMass));
                    break;
                }
                default:
                {
                    var solid = rise.Form switch
                    {
                        RiseForm.Hall or RiseForm.Sawtooth => round ? SiteSolid.Cylinder : SiteSolid.Box,
                        RiseForm.Dome => SiteSolid.Dome,
                        RiseForm.Tower => SiteSolid.Tower,
                        RiseForm.Mast => SiteSolid.Frame,
                        RiseForm.Heap => SiteSolid.Cone,
                        RiseForm.Wall => SiteSolid.Fence,
                        _ => zone.Form == ZoneForm.Sphere ? SiteSolid.Ellipsoid : round ? SiteSolid.Cylinder : SiteSolid.Box,
                    };
                    bool hollow = rise.Form is RiseForm.Hall or RiseForm.Sawtooth or RiseForm.Dome or RiseForm.Tower;
                    if (zone.Contents != null)
                        hollow = false;
                    if (zoneMass > 0)
                        pieces.Add(Piece(solid, x0, x1, y0, y1, b, t, hollow, zoneMass));
                    if (b < 0)
                        digs.Add(new SiteDig(slot, i, RiseForm.Block, new Vec3d(x0, y0, b), new Vec3d(x1, y1, Math.Min(0, t))));
                    if (zone.Contents != null && goods != null)
                    {
                        // The goods stacked in the zone, fuel below its oxidiser, each over its volume share of the height.
                        double from = b;
                        foreach (var part in goods)
                        {
                            double to = from + (t - b) * part.VolumeShare;
                            materials[part.Material.Key] = part.Material;
                            pieces.Add(new SitePiece(slot, lotIndex, i, zoneId, rise.Form, round ? SiteSolid.Cylinder : SiteSolid.Box, new Vec3d(x0, y0, from), new Vec3d(x1, y1, to),
                                false, 0, part.Material.Key, part.Kind, part.Mass, VolumeOf(round ? SiteSolid.Cylinder : SiteSolid.Box, x1 - x0, y1 - y0, to - from, false, 0)));
                            from = to;
                        }
                        goods = null;
                    }
                    break;
                }
            }
        }
    }

    static (double, double) Narrow(double a, double b, double width)
    {
        if (width >= b - a)
            return (a, b);
        double mid = (a + b) / 2;
        return (mid - width / 2, mid + width / 2);
    }

    /// <summary>As the side elevation's walls: the rise's WallM, else a Shell zone's plan rim, else a share of its size; at most a quarter of the span and a third of the height.</summary>
    static double WallOf(ShapeZone zone, ZoneRise rise, FacilityFootprint footprint, double span, double height)
    {
        double wall = rise.WallM is double w && w > 0 ? w
            : zone.Op == ZoneOp.Shell && zone.Thickness > 0 ? zone.Thickness * Math.Min(footprint.LengthM, footprint.WidthM)
            : Math.Clamp(FacilityElevations.WallShare * Math.Min(span, height), FacilityElevations.MinWallM, FacilityElevations.MaxDefaultWallM);
        return Math.Max(Math.Min(wall, Math.Min(span / 4, height > 0 ? height / 3 : wall)), 1e-3);
    }
}

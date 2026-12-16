using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

namespace Pulsar4X.Damage;

/// <summary>
/// Builds the damage scene of a colony: its <see cref="ColonySideCut"/>, the installations seen side-on standing on the ground,
/// in the same <see cref="ShipScene"/> contract the ship scenes use. Frame: +X east along the street, centred on its middle;
/// +Y up, the ground's surface at Y = 0; the slice is as deep (Z) as the widest facility. A strike from orbit comes down (-Y).
/// <para>Each column of each lot is its facility's <see cref="FacilityElevation"/>: a block per piece, the piece's zone's
/// blended material, the zone's mass shared over its pieces by area and times the installations the column stands for,
/// carrying the SlotId of the column's first installation. Hollow pieces (halls, tanks) are rectangle shells; a storage
/// facility's goods are a contents block in its contents zone, as for a ship. Under it all lies the ground: <see cref="RegolithM"/>
/// of regolith on bedrock, at least <see cref="RockM"/> of it and <see cref="RockUnderDigM"/> below the deepest dig, with every
/// pit and buried piece dug out of it. The ground's blocks are not installations ("ground.regolith", "ground.rock").</para>
/// <para>Big blocks on purpose: a whole colony is a few kilometres long, so a grid engine runs it on coarse cells
/// (<see cref="ShipScene.CellHintM"/>; SandSim also coarsens to its cell budget) and refines only round a hit.</para>
/// <para>The scene stands in its body's gravity and air (<see cref="ShipScene.Environment"/>, see <see cref="Environment"/>);
/// a ship's scene has none.</para>
/// <para>Deterministic. The hash covers the structure (lots, columns, structural blocks, the ground, materials) and the
/// environment, not health and not what the storage facilities hold.</para>
/// </summary>
public static class ColonySceneBuilder
{
    public const string SideSliceId = "colony-side";
    public const string RegolithSlot = "ground.regolith";
    public const string RockSlot = "ground.rock";
    public const int LayoutVersion = 3;

    /// <summary>Regolith over the bedrock where a colony's body gives no surface (and the layout views' ground), metres.</summary>
    public const double RegolithM = 4;
    /// <summary>
    /// The thinnest and thickest regolith a colony's ground takes from its body's surface (<see cref="RegolithAt"/>), metres: a
    /// site on bare rock still has some loose ground, and a deep dust plain is cut off where it stops mattering to a strike (verify).
    /// </summary>
    public const double MinRegolithM = 0.5, MaxRegolithM = 30;
    public const double RockM = 12;
    /// <summary>Bedrock left under the deepest pit or buried piece, metres.</summary>
    public const double RockUnderDigM = 8;
    /// <summary>Open ground beyond each end of the street, metres.</summary>
    public const double MarginM = 20;

    /// <summary>Surface gravity of a colony whose body gives none, m/s².</summary>
    public const double DefaultGravityMs2 = 9.81;
    /// <summary>Air temperature where the body gives none, K.</summary>
    public const double DefaultTemperatureK = 288;
    /// <summary>One atmosphere, Pa (the game's pressures are in atm).</summary>
    public const double PaPerAtm = 101325;
    /// <summary>Longest settling time asked of an engine, s.</summary>
    public const double MaxSettleS = 5;

    /// <summary>Smallest cell hint, metres.</summary>
    const double MinCellHintM = 0.5;
    /// <summary>The cell hint keeps a grid engine's grid at most this many cells along the longer side.</summary>
    const double MaxCellsAlong = 1024;

    /// <summary>The ground materials: PartMat ids, their profiles from the mod data.</summary>
    public const string RegolithMaterial = "regolith", RockMaterial = "rock";

    /// <summary>The scene of a colony entity's installations.</summary>
    public static ShipScene Build(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The colony has no installations to build a damage scene from.", nameof(colony));
        var data = colony.Manager?.Game?.StartingGameData ?? new ModDataStore();
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        var cut = ColonySideCut.Of(ColonyLayoutBuilder.Build(instances, data));
        return Build(cut, data, cargo, "colony:" + colony.Id, null, Environment(colony, cut), RegolithAt(colony));
    }

    /// <summary>
    /// The regolith over bedrock at <paramref name="colony"/>'s place on its body: the depth its body's generated surface
    /// (<see cref="BodySurfaces"/>) gives there, between <see cref="MinRegolithM"/> and <see cref="MaxRegolithM"/>. Water is not
    /// read: a colony stands on land, even where the generated sea lies. <see cref="RegolithM"/> when the colony is on no body
    /// with a size.
    /// </summary>
    public static double RegolithAt(Entity colony)
    {
        var body = colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : null;
        if (body == null || !body.HasDataBlob<SystemBodyInfoDB>() || !body.HasDataBlob<MassVolumeDB>())
            return RegolithM;
        var patch = Pulsar4X.Colonies.Impact.ColonySurfacePatch.Of(colony);
        double depth = BodySurfaces.SurfaceFor(body).Sample(patch.LatitudeDeg, patch.LongitudeDeg).RegolithDepthM;
        return Math.Clamp(depth, MinRegolithM, MaxRegolithM);
    }

    /// <summary>
    /// The gravity and air a colony's scene stands in: its body's surface gravity (<see cref="DefaultGravityMs2"/> when the body
    /// gives none), its atmosphere's pressure, temperature and gases (no atmosphere: no air), and long enough to settle for
    /// something to fall from the cut's top to the ground (at most <see cref="MaxSettleS"/>).
    /// </summary>
    public static SceneEnvironment Environment(Entity colony, ColonySideCut cut)
    {
        var body = colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.PlanetEntity : null;
        SystemBodyInfoDB? bodyInfo = null;
        AtmosphereDB? atmosphere = null;
        body?.TryGetDataBlob(out bodyInfo);
        body?.TryGetDataBlob(out atmosphere);
        double g = bodyInfo != null && bodyInfo.Gravity > 0 && double.IsFinite(bodyInfo.Gravity) ? bodyInfo.Gravity : DefaultGravityMs2;
        double pressure = atmosphere != null && atmosphere.Pressure > 0 ? atmosphere.Pressure * PaPerAtm : 0;
        double temperature = atmosphere != null ? atmosphere.SurfaceTemperature + 273.15
            : bodyInfo != null ? bodyInfo.BaseTemperature + 273.15
            : DefaultTemperatureK;
        if (!(temperature > 0) || !double.IsFinite(temperature))
            temperature = DefaultTemperatureK;
        var gases = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (pressure > 0 && atmosphere!.Composition != null)
        {
            double total = atmosphere.Composition.Values.Where(v => v > 0).Sum(v => (double)v);
            foreach (var (gas, atm) in atmosphere.Composition)
            {
                if (atm > 0 && total > 0)
                    gases[gas] = atm / total;
            }
        }
        double settle = Math.Min(MaxSettleS, Math.Sqrt(2 * Math.Max(cut.TopM, 1) / g));
        return new SceneEnvironment(new Vec2d(0, -g), 0, pressure, temperature, gases, settle);
    }

    /// <summary>
    /// The scene of a side cut; <paramref name="cargo"/> fills the storage facilities, <paramref name="sceneId"/> is the scene's
    /// DesignId. <paramref name="slotOf"/>, when given, names the slot a column's blocks carry, by the column's first slot
    /// (a strike puts the installation it struck there); a column it does not name carries its first slot.
    /// <paramref name="environment"/> is the gravity and air the scene stands in (<see cref="Environment"/>); null: none.
    /// <paramref name="regolithM"/> is the regolith over the bedrock (<see cref="RegolithAt"/>).
    /// </summary>
    public static ShipScene Build(ColonySideCut cut, ModDataStore data, CargoStorageDB? cargo, string sceneId, IReadOnlyDictionary<string, string>? slotOf = null,
        SceneEnvironment? environment = null, double regolithM = RegolithM)
    {
        var table = new MaterialTable(data);
        var regolith = DamageMaterials.FromShape(table.PartMatProfile(RegolithMaterial));
        var rock = DamageMaterials.FromShape(table.PartMatProfile(RockMaterial));
        var materials = new SortedDictionary<string, MaterialProfile>(StringComparer.Ordinal) { [rock.Key] = rock, [regolith.Key] = regolith };
        var blocks = new List<SceneBlock>();
        var depths = new List<double>();
        var stored = new HashSet<SceneBlock>(ReferenceEqualityComparer.Instance);
        var cuts = new List<Rect2d>();
        double depth = 1;

        foreach (var lot in cut.Lots)
        {
            depth = Math.Max(depth, lot.Lot.Footprint.WidthM);
            foreach (var cell in lot.Cells)
            {
                string slot = slotOf != null && slotOf.TryGetValue(cell.SlotIds[0], out var s) ? s : cell.SlotIds[0];
                AddFacility(blocks, stored, materials, table, data, cargo, slot, lot.Lot.Design, lot.Lot.Shape, lot.Elevation, cell.CentreX, cell.SlotIds.Count);
                while (depths.Count < blocks.Count)
                    depths.Add(lot.Lot.Footprint.WidthM);
                foreach (var c in lot.Elevation.Cuts)
                    cuts.Add(new Rect2d(c.X + cell.CentreX, c.Y, c.Width, c.Height));
            }
        }

        double hx = cut.LengthM / 2 + MarginM;
        double groundDepth = GroundDepthM(cut, regolithM);
        int buildings = blocks.Count;
        AddGround(blocks, cuts, -hx, hx, -regolithM, 0, regolith, BondKind.Loose, RegolithSlot, depth);
        AddGround(blocks, cuts, -hx, hx, -groundDepth, -regolithM, rock, BondKind.Welded, RockSlot, depth);
        while (depths.Count < blocks.Count)
            depths.Add(depth);

        double top = Math.Max(cut.TopM, 1);
        var outline = new List<Vec2d> { new(-hx, -groundDepth), new(hx, -groundDepth), new(hx, top), new(-hx, top) };
        var slice = new SceneSlice(SideSliceId, 2 * hx, groundDepth + top, depth, outline, blocks);
        var materialList = materials.Values.ToList();

        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.Append(inv, $"colony-side:v{LayoutVersion}");
        foreach (var lot in cut.Lots)
            text.Append(inv, $"|{lot.Lot.Design.UniqueID},{lot.Lot.Design.DesignVersion},{lot.Lot.Count},{lot.MinX:R}");
        if (environment != null)
        {
            text.Append(inv, $"|env:{environment.GravityMs2.X:R},{environment.GravityMs2.Y:R},{environment.GroundLevelM:R},{environment.AirPressurePa:R},{environment.AirTemperatureK:R},{environment.SettleS:R}");
            foreach (var (gas, share) in environment.AirComposition.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                text.Append(inv, $",{gas}={share:R}");
        }
        string hash = ShipSceneBuilder.StructureHash(text, slice, materialList, stored);

        var modules = new List<ModuleVolume3D>();
        for (int i = 0; i < buildings; i++)
        {
            var b = blocks[i];
            modules.Add(new ModuleVolume3D(b.SlotId, new Vec3d(b.BoundsM.Center.X, b.BoundsM.Center.Y, 0),
                new Vec3d(b.BoundsM.Width / 2, b.BoundsM.Height / 2, depths[i] / 2), b.MaterialKey, b.MassKg, b.Contents));
        }
        double cellHint = Math.Max(MinCellHintM, Math.Max(slice.WidthM, slice.HeightM) / MaxCellsAlong);
        return new ShipScene(sceneId, LayoutVersion, hash, materialList, new[] { slice }, cellHint, new Scene3D(Array.Empty<ArmorPlate3D>(), modules))
        {
            Environment = environment,
            MaterialLibrary = DamageMaterials.Library(data),
        };
    }

    /// <summary>How deep the ground under a side cut goes, metres: <paramref name="regolithM"/> and <see cref="RockM"/>, or <see cref="RockUnderDigM"/> below its deepest dig.</summary>
    public static double GroundDepthM(ColonySideCut cut, double regolithM = RegolithM) => Math.Max(regolithM + RockM, -cut.BottomM + RockUnderDigM);

    /// <summary>
    /// The blocks of one facility column standing at <paramref name="centreX"/>: a block per elevation piece with structure,
    /// and the contents blocks (in the first contents zone's first piece: one, or a bipropellant's fuel and oxidiser) holding
    /// the stored goods of <paramref name="units"/> installations.
    /// </summary>
    static void AddFacility(List<SceneBlock> blocks, ISet<SceneBlock> stored, IDictionary<string, MaterialProfile> materials, MaterialTable table, ModDataStore data,
        CargoStorageDB? cargo, string slot, ComponentDesign design, ComponentShapeSpec shape, FacilityElevation elevation, double centreX, int units)
    {
        if (shape.Zones.Count == 0)
            return;
        var zoneMasses = ZoneMassNormalizer.Normalize(shape, design.ResourceCosts).Zones;
        double structureTotal = zoneMasses.Sum(z => (double)z.Total);
        int fallbackZone = Math.Max(0, shape.Zones.FindIndex(z => z.Contents == null));
        var areas = new double[shape.Zones.Count];
        foreach (var piece in elevation.Pieces)
            areas[piece.Zone] += piece.RectM.Width * piece.RectM.Height;
        var goods = ShipSceneBuilder.StoredGoods(table, cargo, design, units);

        foreach (var piece in elevation.Pieces)
        {
            var zone = shape.Zones[piece.Zone];
            var zoneMass = zoneMasses[piece.Zone];
            var r = piece.RectM;
            var bounds = new Rect2d(r.X + centreX, r.Y, r.Width, r.Height);
            double share = areas[piece.Zone] > 0 ? r.Width * r.Height / areas[piece.Zone] : 0;
            double mass = (structureTotal > 0 ? design.MassPerUnit * zoneMass.Total / structureTotal
                : piece.Zone == fallbackZone ? design.MassPerUnit : 0) * share * units;
            if (mass > 0)
            {
                var material = ShipSceneBuilder.StructureMaterial(table, data, zoneMass, design);
                materials[material.Key] = material;
                var bond = zone.Bond switch { ZoneBond.Loose => BondKind.Loose, ZoneBond.Bolted => BondKind.Bolted, _ => BondKind.Welded };
                blocks.Add(piece.Shell
                    ? new SceneBlock(slot, BlockShape.RectangleShell, bounds, material.Key, bond, BlockContents.Structure, mass, ThicknessM: piece.WallM)
                    : new SceneBlock(slot, BlockShape.Rectangle, bounds, material.Key, bond, ShipSceneBuilder.ContentsOf(zone), mass));
            }
            if (zone.Contents != null && goods != null)
            {
                // A bipropellant's fuel below and its oxidiser above, each over its volume share of the piece's height.
                double from = 0;
                foreach (var part in goods)
                {
                    var rect = new Rect2d(bounds.X, bounds.Y + bounds.Height * from, bounds.Width, bounds.Height * part.VolumeShare);
                    from += part.VolumeShare;
                    materials[part.Material.Key] = part.Material;
                    var contents = new SceneBlock(slot, BlockShape.Rectangle, rect, part.Material.Key, BondKind.Loose, part.Kind, part.Mass);
                    blocks.Add(contents);
                    stored.Add(contents);
                }
                goods = null; // the goods go in the first contents piece of the column
            }
        }
    }

    /// <summary>
    /// A ground layer from <paramref name="y0"/> to <paramref name="y1"/> across <paramref name="x0"/>..<paramref name="x1"/>,
    /// less the <paramref name="cuts"/>: the layer is split into columns at every cut's sides, and each column into the runs
    /// between the cuts that cross it.
    /// </summary>
    static void AddGround(List<SceneBlock> blocks, List<Rect2d> cuts, double x0, double x1, double y0, double y1, MaterialProfile material,
        BondKind bond, string slot, double depthM)
    {
        var edges = new SortedSet<double> { x0, x1 };
        foreach (var c in cuts)
        {
            if (c.MaxY > y0 && c.Y < y1)
            {
                edges.Add(Math.Clamp(c.X, x0, x1));
                edges.Add(Math.Clamp(c.MaxX, x0, x1));
            }
        }
        var xs = edges.ToList();
        for (int i = 0; i + 1 < xs.Count; i++)
        {
            double a = xs[i], b = xs[i + 1];
            if (!(b - a > 1e-9))
                continue;
            double mid = (a + b) / 2;
            var holes = cuts.Where(c => c.X < mid && c.MaxX > mid && c.MaxY > y0 && c.Y < y1)
                .Select(c => (Lo: Math.Max(c.Y, y0), Hi: Math.Min(c.MaxY, y1))).OrderBy(h => h.Lo).ToList();
            double y = y0;
            foreach (var (lo, hi) in holes)
            {
                if (lo > y)
                    Add(a, b, y, lo);
                y = Math.Max(y, hi);
            }
            if (y1 > y)
                Add(a, b, y, y1);
        }

        void Add(double a, double b, double lo, double hi)
        {
            if (hi - lo > 1e-9)
                blocks.Add(new SceneBlock(slot, BlockShape.Rectangle, new Rect2d(a, lo, b - a, hi - lo), material.Key, bond, BlockContents.Solid,
                    (b - a) * (hi - lo) * depthM * material.DensityKgM3));
        }
    }

    /// <summary>
    /// A zone of a facility cell as a rectangle about the cell's centre, metres (+X east, +Y north): what the colony's plan
    /// view draws for the zone.
    /// </summary>
    public static Rect2d ZoneRect(FacilityFootprint footprint, ShapeZone zone)
        => ShipSceneBuilder.ZoneBounds(new SlotPlacement { SlotId = "", ComponentDesignId = "", RectM = new RectM(0, 0, footprint.LengthM, footprint.WidthM) }, zone);
}

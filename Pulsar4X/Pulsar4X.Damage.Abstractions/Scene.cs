using System.Collections.Generic;

namespace Pulsar4X.Damage.Abstractions;

/// <summary>
/// A ship as an engine sees it: materials and slices in the ship frame. Pulsar builds it from the ship's design and
/// its live components.
/// </summary>
/// <param name="DesignId">The ship design's id.</param>
/// <param name="LayoutVersion">Bumped whenever the design's layout changes.</param>
/// <param name="SceneHash">Changes whenever the ship's structure changes (layout, slots, structural blocks, armour, their materials); engines
/// key saved blobs on it. Component health and the current fill of tanks and holds (contents blocks) do not change it.</param>
/// <param name="Materials">Only the materials the scene uses. Each block's <see cref="SceneBlock.MaterialKey"/> is in here.</param>
/// <param name="Slices">At least one. The first is the top-down plan (fore-aft × port-starboard).</param>
/// <param name="CellHintM">Suggested cell size for grid engines.</param>
/// <param name="Geometry3D">Optional 3D description for <see cref="DamageCaps.Spatial3D"/> engines.</param>
public sealed record ShipScene(
    string DesignId,
    int LayoutVersion,
    string SceneHash,
    IReadOnlyList<MaterialProfile> Materials,
    IReadOnlyList<SceneSlice> Slices,
    double CellHintM,
    Scene3D? Geometry3D = null);

/// <summary>
/// Physical properties of one material (or of a blend Pulsar made for a mixed zone). SI units.
/// </summary>
/// <param name="Key">Unique within the scene.</param>
/// <param name="DensityKgM3">kg/m³.</param>
/// <param name="HeatCapacityJKgK">Specific heat, J/(kg·K).</param>
/// <param name="ThermalConductivityWmK">W/(m·K).</param>
/// <param name="MeltingPointK">K.</param>
/// <param name="YieldStrengthPa">Pa.</param>
/// <param name="TensileStrengthPa">Ultimate tensile strength, Pa.</param>
/// <param name="HardnessBrinell">Brinell hardness number.</param>
/// <param name="Reflectivity">Share of beam energy reflected, 0..1.</param>
/// <param name="Elasticity">0 (plastic) to 1 (elastic).</param>
public sealed record MaterialProfile(
    string Key,
    double DensityKgM3,
    double HeatCapacityJKgK,
    double ThermalConductivityWmK,
    double MeltingPointK,
    double YieldStrengthPa,
    double TensileStrengthPa,
    double HardnessBrinell,
    double Reflectivity = 0,
    double Elasticity = 0.5);

/// <summary>
/// One 2D cut through the ship, ship frame. The first slice is the top-down plan view: <see cref="WidthM"/> runs
/// fore-aft along X, <see cref="HeightM"/> port-starboard along Y and <see cref="DepthM"/> is its thickness along Z.
/// The slice is centred on the ship's origin.
/// </summary>
/// <param name="ArmorOutlineM">Closed outline of the outer hull (last point joins the first).</param>
public sealed record SceneSlice(
    string SliceId,
    double WidthM,
    double HeightM,
    double DepthM,
    IReadOnlyList<Vec2d> ArmorOutlineM,
    IReadOnlyList<SceneBlock> Blocks);

/// <summary>
/// A piece of the ship in a slice. Several blocks may share one <see cref="SlotId"/> (a component split across the
/// layout): an engine reports one <see cref="ComponentDamage"/> for the slot, its health the mass-weighted mean of
/// the blocks' health. Armour plates are blocks with <see cref="BlockContents.Armor"/>.
/// </summary>
/// <param name="SlotId">The component slot (see Pulsar's ComponentInstance.SlotId), or an armour/structure id Pulsar does not map.</param>
/// <param name="BoundsM">Bounding rectangle in the slice, metres.</param>
/// <param name="MaterialKey">A <see cref="MaterialProfile.Key"/> of the scene.</param>
/// <param name="MassKg">The block's share of the slot's mass.</param>
/// <param name="ThicknessM">Wall or plate thickness for shells and armour; 0 for solid blocks.</param>
/// <param name="RadiusM">Radius for circular shapes; 0 otherwise.</param>
public sealed record SceneBlock(
    string SlotId,
    BlockShape Shape,
    Rect2d BoundsM,
    string MaterialKey,
    BondKind Bond,
    BlockContents Contents,
    double MassKg,
    double ThicknessM = 0,
    double RadiusM = 0);

public enum BlockShape
{
    /// <summary>Fills <see cref="SceneBlock.BoundsM"/>.</summary>
    Rectangle,
    /// <summary>A disc of <see cref="SceneBlock.RadiusM"/> centred in the bounds.</summary>
    Circle,
    /// <summary>A rectangular wall <see cref="SceneBlock.ThicknessM"/> thick around a hollow.</summary>
    RectangleShell,
    /// <summary>A ring <see cref="SceneBlock.ThicknessM"/> thick (a tank wall).</summary>
    CircleShell,
}

/// <summary>How a block is held to its neighbours.</summary>
public enum BondKind
{
    /// <summary>Not attached; moves freely once free.</summary>
    Loose,
    /// <summary>On mounts or bolts; breaks off under shock.</summary>
    Bolted,
    /// <summary>Part of the structure.</summary>
    Welded,
}

/// <summary>What a block holds, for engines that treat contents differently (fuel burns, crew bleeds).</summary>
public enum BlockContents
{
    Solid,
    Armor,
    Structure,
    Machinery,
    Electronics,
    Fuel,
    Coolant,
    Explosive,
    Cargo,
    Crew,
    Empty,
}

/// <summary>Optional 3D description of the ship, ship frame.</summary>
public sealed record Scene3D(IReadOnlyList<ArmorPlate3D> Plates, IReadOnlyList<ModuleVolume3D> Modules);

/// <summary>A flat armour plate: a closed polygon and its thickness.</summary>
public sealed record ArmorPlate3D(IReadOnlyList<Vec3d> VerticesM, double ThicknessM, string MaterialKey);

/// <summary>A component's volume as a box.</summary>
public sealed record ModuleVolume3D(string SlotId, Vec3d CenterM, Vec3d HalfExtentsM, string MaterialKey, double MassKg, BlockContents Contents);

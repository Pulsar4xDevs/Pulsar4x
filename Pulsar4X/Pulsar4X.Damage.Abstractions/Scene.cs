using System;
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
    Scene3D? Geometry3D = null)
{
    /// <summary>
    /// What the scene stands in. Null (every ship): no gravity and vacuum all round. A colony's scene stands on a body's surface
    /// and gives its gravity and air. Init-only (not a constructor parameter), so an engine built against the seven-argument
    /// constructor keeps working; an engine that does not read it resolves the scene as if in space.
    /// <para>Contract 1.12.0: to an engine with <see cref="DamageCaps.Interiors"/> it is the air outside the hull of a ship or an
    /// interior: a hole lets the air out or in, whichever way the pressure goes. A ground unit's scene leaves it null.</para>
    /// </summary>
    public SceneEnvironment? Environment { get; init; }

    /// <summary>
    /// What each component slot is: one <see cref="SceneModule"/> per live component, in ordinal slot id order. Null when the
    /// builder does not describe modules (a colony's or a body's scene). Init-only, as <see cref="Environment"/>.
    /// </summary>
    public IReadOnlyList<SceneModule>? Modules { get; init; }

    /// <summary>The hull as a body: its size and its section along X. Null when the builder does not describe one. Init-only.</summary>
    public HullBody3D? Hull { get; init; }

    /// <summary>
    /// Pulsar's plain materials: one profile per material in its data (PartMat), keyed by that material's id ("stainless-steel",
    /// "lox", "nitrogen", "water", "carbon-dioxide", "graphite"...). An engine takes from it what the blocks do not name: the
    /// default material (<see cref="MaterialKeys.DefaultMaterialId"/>) for bulkheads, untagged rounds and unknown keys, and the
    /// gases and combustion products it simulates. Not part of <see cref="SceneHash"/>. Null from a builder without Pulsar's data
    /// (and from Pulsar before contract 1.3.0). Init-only.
    /// </summary>
    public IReadOnlyList<MaterialProfile>? MaterialLibrary { get; init; }

    /// <summary>
    /// Contract 1.9.0. What the scene is of. Pulsar sends a <see cref="SceneKind.GroundUnit"/> or <see cref="SceneKind.Interior"/>
    /// as such only to an engine that declares <see cref="DamageCaps.GroundTargets"/> or <see cref="DamageCaps.Interiors"/>. Init-only.
    /// </summary>
    public SceneKind Kind { get; init; }
}

/// <summary>Contract 1.9.0. What a <see cref="ShipScene"/> is of.</summary>
public enum SceneKind
{
    /// <summary>A ship, or any scene from before contract 1.9.0 (a missile, a colony's cut, a body's impact site).</summary>
    Ship,
    /// <summary>
    /// One person or vehicle at its real size. A vehicle's bow is +X and its roof +Z; a person lies along X, feet at 0, head at the
    /// +X end, chest up (+Z), whatever the pose in play. The shell is <see cref="ShipScene.Hull"/>'s stations with each zone's
    /// layers from <see cref="Scene3D.Plates"/> (all five zones; the innermost layer is the body's own skin); the parts are
    /// <see cref="Scene3D.Modules"/>, each with its solids and <see cref="SceneModule.HitPoints"/>. An engine takes it as given: it
    /// does not enlarge it, add plates or bulkheads, or move parts, and declines it when it cannot.
    /// </summary>
    GroundUnit,
    /// <summary>
    /// The inside of a building, described as a ship is (a plan slice first), for fighting in its rooms. A ship boarded is its own
    /// <see cref="Ship"/> scene. Nothing sends it yet.
    /// </summary>
    Interior,
}

/// <summary>
/// One component slot as a module: what it is and how big. Pulsar reads the role from the component's attributes
/// (Pulsar's DamageRoles), so an engine need not guess it from the blocks' contents.
/// </summary>
/// <param name="SlotId">The slot (as <see cref="SceneBlock.SlotId"/>).</param>
/// <param name="DesignId">The component design's id.</param>
/// <param name="Name">The design's name, with " #n" added when the ship carries the design more than once.</param>
/// <param name="Role">The first role that matches the component's attributes.</param>
/// <param name="MassKg">The component's mass, kg.</param>
/// <param name="VolumeM3">The component's volume, m³.</param>
/// <param name="Crew">Crew the component needs.</param>
/// <param name="Mount">Where it sits against the armour.</param>
/// <param name="AlsoRoles">The other roles that match, in table order (a gun with its own magazine). Empty when there are none.</param>
public sealed record SceneModule(
    string SlotId,
    string DesignId,
    string Name,
    ModuleRole Role,
    double MassKg,
    double VolumeM3,
    int Crew,
    ModuleMount Mount,
    IReadOnlyList<ModuleRole> AlsoRoles)
{
    /// <summary>Contract 1.9.0. The part's hit points, in the engine's scale. Null: the engine works them out. Init-only.</summary>
    public double? HitPoints { get; init; }
}

/// <summary>What a module is for. New values are added at the end.</summary>
public enum ModuleRole
{
    Other,
    Bridge,
    Crew,
    Sensor,
    FireControl,
    Weapon,
    Launcher,
    PointDefence,
    Magazine,
    Engine,
    WarpDrive,
    JumpDrive,
    Reactor,
    Battery,
    Solar,
    FuelTank,
    Cargo,
    Structure,
}

/// <summary>Where a module sits against the armour (Pulsar's layout mount kinds).</summary>
public enum ModuleMount
{
    /// <summary>Inside the armour belt.</summary>
    Internal,
    /// <summary>Crosses the armour belt: part inside, part outside (engine nozzles, turrets).</summary>
    Straddle,
    /// <summary>Flush on the outside of the armour (a sensor dish).</summary>
    Surface,
    /// <summary>Outside the hull on booms or arms (solar panels, radiators).</summary>
    External,
}

/// <summary>The facing of a hull plate. Pulsar has no "up": Dorsal and Ventral are +Z and -Z.</summary>
public enum HullZone
{
    Bow,
    Broadside,
    Dorsal,
    Ventral,
    Stern,
}

/// <summary>
/// The hull as a body, ship frame. <see cref="LengthM"/> is the armour outline's X extent, <see cref="BeamM"/> its Y extent and
/// <see cref="DiameterM"/> the design's hull diameter (the one the layout used; the plan slice is πD/4 deep). The section at each
/// station is the outline's half-width across Y, and the same half-height across Z (ships are four-way symmetric), capped at D/2.
/// </summary>
/// <param name="Stations">One per distinct X of the armour outline, aft to fore.</param>
public sealed record HullBody3D(double LengthM, double BeamM, double DiameterM, IReadOnlyList<HullStation> Stations)
{
    /// <summary>
    /// The openings in the hull's skin: a bay door through the armour on a side of the hull (a shuttlebay's, a cargo hold's). The
    /// views leave the skin out there; the plan and 3D armour plates have a plate there, the closed door. Null or empty: none. Init-only, a view
    /// hint: an engine that does not read it sees the plates as they are.
    /// </summary>
    public IReadOnlyList<HullOpening>? Openings { get; init; }

    /// <summary>
    /// Hull moulding 1219: the shape of the section at every station, within its half-width by half-height (default
    /// <see cref="HullSectionShape.Oval"/>, the ellipse). Init-only, a view hint like <see cref="Openings"/>: an engine that does not
    /// read it sees an oval hull.
    /// </summary>
    public HullSectionShape Section { get; init; }

    /// <summary>
    /// How much of each corner of a <see cref="HullSectionShape.Blocky"/> or <see cref="HullSectionShape.Chamfered"/> section is
    /// taken off, 0..1: 0 a crisp box corner; 1 the whole corner (Blocky: rounded off to the oval; Chamfered: cut to a lozenge).
    /// The oval has no corners and ignores it.
    /// </summary>
    public double SectionCorner { get; init; }

    /// <summary>
    /// Lateral moulding (armour-standoff-1219): how far out the section reaches at each station, one list per station (in
    /// <see cref="Stations"/> order) of factors at equal angles round the section from port (angle 2πk / count, counter-clockwise
    /// seen from the bow: port, up, starboard, down). Each factor (0..1] scales the section's point at that angle, so the skin
    /// can come in round the parts it holds across the ship, port and starboard alike or not. The section drawn there is the
    /// polygon through those points. Null or empty: every factor 1 (the plain section). Init-only, a view hint like
    /// <see cref="Section"/>: an engine that does not read it sees the plain section, which holds the moulded one.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<double>>? Mould { get; init; }

    /// <summary>
    /// Contract 1.9.0. Where the hull's transverse bulkheads stand, metres along X. Empty: it has none. Null: not said (a ship gets
    /// the engine's own, a ground unit none). Init-only.
    /// </summary>
    public IReadOnlyList<double>? BulkheadsXM { get; init; }

    /// <summary>
    /// Contract 1.11.0. The hull face by face, for a body that is no tube: a vehicle with sloped plates and a turret. The faces close,
    /// round one body or several, and each says which zone's plates are on it, however it slopes. <see cref="Stations"/> are then
    /// only the outline it lies in. Null: the tube through the stations. Only a ground unit's scene has faces, and only an engine
    /// with <see cref="DamageCaps.HullFaces"/> is sent one. Init-only.
    /// </summary>
    public IReadOnlyList<HullFace>? Faces { get; init; }
}

/// <summary>Contract 1.11.0. One flat face of a hull (<see cref="HullBody3D.Faces"/>).</summary>
/// <param name="Name">The body it is of and its side: "turret front".</param>
/// <param name="CornersM">A flat convex polygon, counter-clockwise seen from outside.</param>
public sealed record HullFace(string Name, HullZone Zone, IReadOnlyList<Vec3d> CornersM);

/// <summary>The shape of a hull's section (<see cref="HullBody3D.Section"/>), seen from the bow.</summary>
public enum HullSectionShape
{
    /// <summary>An ellipse through the half-width and half-height.</summary>
    Oval,
    /// <summary>A box with each corner cut off by a flat bevel (an octagon; a lozenge when the whole corner is cut).</summary>
    Chamfered,
    /// <summary>A box with rounded corners (a superellipse; a crisp box with none, the oval with the whole corner rounded).</summary>
    Blocky,
}

/// <summary>
/// A bay door's opening in the hull's skin (<see cref="HullBody3D.Openings"/>): from <paramref name="MinXM"/> to
/// <paramref name="MaxXM"/> along the ship, on the port (<paramref name="Side"/> +1) or starboard (-1) side, between the
/// section points <paramref name="Lower"/> and <paramref name="Upper"/> (Y, Z in metres, the door's lower and upper edge with the
/// armour round it; ship frame), round the side through the widest point of the section.
/// </summary>
public sealed record HullOpening(string SlotId, string ZoneId, double MinXM, double MaxXM, int Side, Vec2d Lower, Vec2d Upper)
{
    /// <summary>
    /// Shuttlebay rework 1219: the door in the opening. True for a shuttlebay's door (each leaf split across its middle, the upper half
    /// swinging up and the lower down); false for a cargo hold's hatch (one plate hinged at its foot, swinging down like a ramp). The
    /// views draw it as an armour plate set a little in from the skin, closed unless the ship's shuttles fly.
    /// </summary>
    public bool SplitDoor { get; init; }

    /// <summary>Door leaves stacked in the opening, bottom to top (one per deck of a shuttlebay); at least 1.</summary>
    public int Leaves { get; init; } = 1;
}

/// <summary>A cross-section of the hull at <paramref name="XM"/>, metres.</summary>
public sealed record HullStation(double XM, double HalfWidthM, double HalfHeightM);

/// <summary>
/// The surroundings of a scene on a body's surface, in the first slice's frame. An engine that models gravity pulls every loose
/// or broken piece (regolith, rubble, debris, stored goods) along <see cref="GravityMs2"/>; one that models gas fills every open
/// cell of the scene with the air (open ground, the halls' hollows, the pits), and the air and the ground go on past the
/// scene's edges.
/// </summary>
/// <param name="GravityMs2">Uniform gravity, m/s², slice frame. A colony: (0, -g), its body's surface gravity.</param>
/// <param name="GroundLevelM">Y of the ground's surface, metres: <paramref name="AirPressurePa"/> is the pressure there
/// (hydrostatic above and below it).</param>
/// <param name="AirPressurePa">Air pressure at the ground, Pa. 0: no air (an airless body): gravity alone.</param>
/// <param name="AirTemperatureK">Temperature of the air and the ground, K.</param>
/// <param name="AirComposition">The air's gases by Pulsar's gas id ("nitrogen", "oxygen", "carbon-dioxide"...), each its share
/// by mole (the shares add up to 1). Empty: Earth-like air. An engine maps them to the gases it knows.</param>
/// <param name="SettleS">Simulated time, s, the engine should keep stepping after the last hit so that what was knocked loose can
/// fall and come to rest. 0: the engine's own settling. An engine may cap it to its budget.</param>
public sealed record SceneEnvironment(
    Vec2d GravityMs2,
    double GroundLevelM,
    double AirPressurePa,
    double AirTemperatureK,
    IReadOnlyDictionary<string, double> AirComposition,
    double SettleS = 0);

/// <summary>
/// Physical properties of one material (or of a blend Pulsar made for a mixed zone). SI units. Pulsar holds every number that
/// describes a material (its PartMat data); an engine keeps only its own tuning.
/// <para>The init-only properties (contract 1.3.0, 1.4.0 where marked) are null when Pulsar's data does not give them: the engine
/// derives them. Pulsar's blend rule for each is in its CompositeMaterialBuilder.</para>
/// <para>An armour plate's profile (key "armor:...") carries the armour's own <see cref="Reflectivity"/> and edge (its finish:
/// a polished plate reflects more than its bare material), not its PartMat's.</para>
/// </summary>
/// <param name="Key">Unique within the scene.</param>
/// <param name="DensityKgM3">kg/m³.</param>
/// <param name="HeatCapacityJKgK">Specific heat, J/(kg·K).</param>
/// <param name="ThermalConductivityWmK">W/(m·K).</param>
/// <param name="MeltingPointK">K.</param>
/// <param name="YieldStrengthPa">Pa.</param>
/// <param name="TensileStrengthPa">Ultimate tensile strength, Pa.</param>
/// <param name="HardnessBrinell">Brinell hardness number (for a ceramic, the Brinell equivalent of its Vickers number). Pulsar's
/// data value, else UTS / 3.45 MPa.</param>
/// <param name="Reflectivity">Share of beam energy reflected, 0..1: at every wavelength when the material has no
/// reflectivity edge, at and above <paramref name="ReflectivityFullNm"/> when it has one. See <see cref="ReflectivityAt"/>.</param>
/// <param name="Elasticity">0 (plastic) to 1 (elastic).</param>
/// <param name="ReflectivityOnsetNm">Reflectivity edge: at and below this wavelength, nm, nothing is reflected. Used only with
/// <paramref name="ReflectivityFullNm"/>.</param>
/// <param name="ReflectivityFullNm">Reflectivity edge: at and above this wavelength, nm, the full <paramref name="Reflectivity"/>
/// is reflected. 0 (the default) means no edge: <paramref name="Reflectivity"/> at every wavelength.</param>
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
    double Elasticity = 0.5,
    double ReflectivityOnsetNm = 0,
    double ReflectivityFullNm = 0)
{
    /// <summary>Young's modulus, Pa.</summary>
    public double? YoungsModulusPa { get; init; }

    /// <summary>Strain at break (elongation; 0.25 is 25 %).</summary>
    public double? FractureStrain { get; init; }

    /// <summary>Compressive strength, Pa.</summary>
    public double? CompressiveStrengthPa { get; init; }

    /// <summary>Boiling point at 1 bar, K (sublimation, or pyrolysis for a polymer).</summary>
    public double? BoilingPointK { get; init; }

    /// <summary>Latent heat of fusion, J/kg.</summary>
    public double? LatentHeatFusionJKg { get; init; }

    /// <summary>Latent heat of vaporisation (sublimation, gasification), J/kg.</summary>
    public double? LatentHeatVaporisationJKg { get; init; }

    /// <summary>Longitudinal sound speed of the material as <see cref="DensityKgM3"/> describes it, m/s.</summary>
    public double? SoundSpeedMs { get; init; }

    /// <summary>Shock Hugoniot U_s = C0 + s·u_p: C0, m/s.</summary>
    public double? HugoniotC0Ms { get; init; }

    /// <summary>Shock Hugoniot slope s.</summary>
    public double? HugoniotS { get; init; }

    /// <summary>Thermal emissivity, 0..1.</summary>
    public double? Emissivity { get; init; }

    /// <summary>Molar mass of the vapour, kg/mol.</summary>
    public double? MolarMassKgMol { get; init; }

    /// <summary>Density of the melt, kg/m³.</summary>
    public double? LiquidDensityKgM3 { get; init; }

    /// <summary>Specific heat of the melt, J/(kg·K).</summary>
    public double? LiquidHeatCapacityJKgK { get; init; }

    /// <summary>Thermal conductivity of the melt, W/(m·K).</summary>
    public double? LiquidConductivityWmK { get; init; }

    /// <summary>Sound speed in the melt, m/s.</summary>
    public double? LiquidSoundSpeedMs { get; init; }

    /// <summary>Specific heat of the vapour at constant volume, J/(kg·K).</summary>
    public double? VapourHeatCapacityJKgK { get; init; }

    /// <summary>Lower heat of combustion, J per kg of this material. Null: it does not burn.</summary>
    public double? HeatOfCombustionJKg { get; init; }

    /// <summary>Autoignition temperature in air, K.</summary>
    public double? IgnitionTemperatureK { get; init; }

    /// <summary>Oxygen burned per kg of this material, kg/kg (for a blend that carries its own oxidiser, what it still needs).</summary>
    public double? StoichO2PerKg { get; init; }

    /// <summary>The material is an oxidiser (oxygen).</summary>
    public bool IsOxidiser { get; init; }

    /// <summary>
    /// Contract 1.7.0. For an oxidiser: kg of O₂ it gives off per kg leaked (liquid oxygen 1, high-test peroxide about 0.47). Null
    /// when Pulsar's data does not give it: an engine then does not feed this material's leaks into a compartment's air.
    /// </summary>
    public double? OxidiserFraction { get; init; }

    /// <summary>
    /// Added after contract 1.8.0 (init-only, not in the scene hash). The hottest the surface may run for minutes without lasting
    /// harm, K (temper, strength or shape lost). Pulsar uses it for aerobraking; no engine reads it yet.
    /// </summary>
    public double? ServiceTemperatureK { get; init; }

    /// <summary>
    /// Contract 1.4.0. The key of what burning this material makes (a metal's oxide: alumina, titania, ...), a material of the
    /// scene or of <see cref="ShipScene.MaterialLibrary"/>: all 1 + <see cref="StoichO2PerKg"/> kg per kg burned goes to it.
    /// Null: the engine's own rule (a hydrocarbon's water and carbon dioxide).
    /// </summary>
    public string? CombustionProductKey { get; init; }

    /// <summary>
    /// Contract 1.4.0. For a blend that holds both a fuel and an oxidiser (methalox, hydrolox): the share, 0..1, of its fuel's
    /// oxygen demand that its own oxidiser covers. Such a blend is not an oxidiser; <see cref="HeatOfCombustionJKg"/> is its
    /// fuel's heat per kg of blend and <see cref="StoichO2PerKg"/> what it still needs from outside (0 when the share is 1).
    /// The parts are in the key (<see cref="MaterialKeys.Parse"/>). Null: the material carries no oxidiser of its own.
    /// Pulsar no longer sends such blends: a bipropellant tank is a fuel block and an oxidiser block (see <see cref="SceneBlock"/>),
    /// so Pulsar leaves this null. Kept for other hosts and older engines.
    /// </summary>
    public double? SelfOxidisedFraction { get; init; }

    /// <summary>True when the material has a reflectivity edge (<see cref="ReflectivityFullNm"/> above 0).</summary>
    public bool HasReflectivityEdge => ReflectivityFullNm > 0 && double.IsFinite(ReflectivityFullNm);

    /// <summary>
    /// Share of a beam of <paramref name="wavelengthNm"/> the material reflects, 0..1. A metal-like edge: nothing at and
    /// below <see cref="ReflectivityOnsetNm"/> (X-rays and hard UV go in), rising linearly to the full
    /// <see cref="Reflectivity"/> at <see cref="ReflectivityFullNm"/>, and the full value at every longer wavelength (polished
    /// metal stays a mirror through the infrared). With no edge, or with no usable wavelength, it is <see cref="Reflectivity"/>
    /// itself, so a material without edge data reflects as it always did.
    /// </summary>
    public double ReflectivityAt(double wavelengthNm)
    {
        double peak = double.IsNaN(Reflectivity) ? 0 : Math.Clamp(Reflectivity, 0, 1);
        if (!HasReflectivityEdge || !(wavelengthNm > 0) || wavelengthNm >= ReflectivityFullNm)
            return peak;
        double onset = double.IsNaN(ReflectivityOnsetNm) ? 0 : Math.Clamp(ReflectivityOnsetNm, 0, ReflectivityFullNm);
        if (wavelengthNm <= onset)
            return 0;
        return peak * (wavelengthNm - onset) / (ReflectivityFullNm - onset);
    }
}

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
/// A tank of a bipropellant (methalox, hydrolox, RP-1) holds two loose <see cref="BlockContents.Fuel"/> blocks side by side in
/// one slot: the fuel (methane, hydrogen, kerosene) and the oxidiser (LOX, <see cref="MaterialProfile.IsOxidiser"/>), each
/// with its own material and mass.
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
public sealed record ArmorPlate3D(IReadOnlyList<Vec3d> VerticesM, double ThicknessM, string MaterialKey)
{
    /// <summary>The plan's armour block this plate stands on ("armor.&lt;edge&gt;"), or null. Init-only.</summary>
    public string? SlotId { get; init; }

    /// <summary>The plate's facing, from its outward normal and its X position. Init-only.</summary>
    public HullZone Zone { get; init; } = HullZone.Broadside;

    /// <summary>The armour layer: 0 is the outermost. Init-only.</summary>
    public int Layer { get; init; }

    /// <summary>Empty space between the back of the layer outside this one and this plate, metres (0 for the outermost). Init-only.</summary>
    public double StandoffM { get; init; }

    /// <summary>
    /// Contract 1.10.0. The stretch of the hull this plate is on, metres along X: a breastplate, which does not cover the legs. On that
    /// stretch the plates with the same <see cref="FromXM"/> and <see cref="ToXM"/> are all there is, in every zone; stretches do not
    /// overlap. Null: a plate of every part of its zone that is in no stretch. Only a ground unit's scene has stretches, and only an
    /// engine with <see cref="DamageCaps.ArmorStretches"/> is sent one. Init-only.
    /// </summary>
    public double? FromXM { get; init; }

    /// <summary>Contract 1.10.0. Where the stretch that begins at <see cref="FromXM"/> ends. Init-only.</summary>
    public double? ToXM { get; init; }
}

/// <summary>
/// One block of a component (a plan <see cref="SceneBlock"/>) in 3D: its bounding box, and from contract 1.6.0 its zone's solid.
/// </summary>
/// <param name="CenterM">Centre of the bounding box, ship frame.</param>
/// <param name="HalfExtentsM">Half the bounding box's size along the ship's X, Y and Z.</param>
public sealed record ModuleVolume3D(string SlotId, Vec3d CenterM, Vec3d HalfExtentsM, string MaterialKey, double MassKg, BlockContents Contents)
{
    /// <summary>Contract 1.6.0. The id of the component's shape zone this block is (Pulsar's Shape block), or null. Init-only.</summary>
    public string? ZoneId { get; init; }

    /// <summary>
    /// Contract 1.6.0. The whole solid of the zone this block is or lies in, or null (a colony's or a body's scene, an older host).
    /// Several blocks share one solid when a tank's contents are two blocks (fuel and oxidiser): each fills the part of it between
    /// <see cref="SpanFrom"/> and <see cref="SpanTo"/>. Init-only.
    /// </summary>
    public ZoneSolid3D? Solid { get; init; }

    /// <summary>
    /// Contract 1.6.0. Where along <see cref="Solid"/>'s axis this block starts, 0 (its aft end) to 1 (its fore end). A bipropellant
    /// tank's fuel block is 0 to the cut and its oxidiser block the cut to 1; the cut is placed so each block's volume is its share.
    /// The bounding box is the box of this part only. Init-only.
    /// </summary>
    public double SpanFrom { get; init; }

    /// <summary>Contract 1.6.0. Where along <see cref="Solid"/>'s axis this block ends (see <see cref="SpanFrom"/>); 1 unless split. Init-only.</summary>
    public double SpanTo { get; init; } = 1;

    /// <summary>Contract 1.6.0. The block's own volume, m³: its span of <see cref="Solid"/>. Null with no solid. Init-only.</summary>
    public double? VolumeM3 { get; init; }
}

/// <summary>Contract 1.6.0. How a component zone stands up in 3D (Pulsar's ZoneForm).</summary>
public enum SolidForm
{
    /// <summary>The zone's plan section stood straight up <see cref="ZoneSolid3D.HeightM"/> tall, flat top and bottom: a box, or an
    /// elliptic prism when <see cref="ZoneSolid3D.Elliptic"/>. Named Column before item 47 R2; the value (0) is unchanged.</summary>
    Cuboid,
    /// <summary>A cylinder along <see cref="ZoneSolid3D.AxisM"/>, <see cref="ZoneSolid3D.LengthM"/> long, with an elliptic section
    /// <see cref="ZoneSolid3D.WidthM"/> wide and <see cref="ZoneSolid3D.HeightM"/> tall, flat ends.</summary>
    Cylinder,
    /// <summary>An ellipsoid with axes <see cref="ZoneSolid3D.LengthM"/>, <see cref="ZoneSolid3D.WidthM"/> and <see cref="ZoneSolid3D.HeightM"/>.</summary>
    Sphere,
    /// <summary>A nozzle turned about <see cref="ZoneSolid3D.AxisM"/>: at each station of <see cref="ZoneSolid3D.Profile"/> an
    /// elliptic section of width × WidthM by width × HeightM. The exhaust lip is the aft end (along 0).</summary>
    Bell,
    /// <summary>
    /// A ring round <see cref="ZoneSolid3D.AxisM"/> through <see cref="ZoneSolid3D.CenterM"/>: its tube <see cref="ZoneSolid3D.LengthM"/>
    /// across, its outside <see cref="ZoneSolid3D.WidthM"/> across. Drawn by Pulsar's own 3D views only (a warp drive's ring); a scene
    /// gives an engine that ring as a loop of <see cref="Sphere"/>s, so no engine meets this form.
    /// </summary>
    Torus,
}

/// <summary>
/// Contract 1.6.0. The solid of one zone of a component, ship frame. Pulsar keeps the zone's top-down footprint as laid out
/// (<see cref="LengthM"/> × <see cref="WidthM"/>, the zone's box in the plan) and works out <see cref="HeightM"/> so the
/// component's solids hold its design volume, round forms kept round where the part also has Cuboid zones, and none taller than
/// the hull's diameter (a part at that cap holds less). Z is up out of the plan; the solid is centred on <see cref="CenterM"/>.
/// <para>A hollow zone (a tank's wall, <see cref="HollowLengthM"/> above 0) is the solid less a hollow of the same form,
/// <see cref="HollowLengthM"/> × <see cref="HollowWidthM"/> and the same <see cref="HeightM"/>, centred in it: its wall is as
/// thick as in the plan round the sides and open (a Cuboid) or thinning to nothing (a Cylinder, Sphere or Bell) at the top and
/// bottom, so the zone inside it fits it exactly.</para>
/// </summary>
/// <param name="AxisM">The zone's own length direction (aft to fore of the component), a unit vector; in the plan (Z 0) for every part
/// but a sensor mounted dorsal or ventral, whose sensing face points straight up or down (Z ±1). Across (<paramref name="WidthM"/>)
/// is level, to port of the axis (+Y when it is vertical), and up (<paramref name="HeightM"/>) is axis × across: +Z for an axis in
/// the plan.</param>
/// <param name="LengthM">Size along <paramref name="AxisM"/>, metres.</param>
/// <param name="WidthM">Size across, in the plan, metres.</param>
/// <param name="HeightM">Size along Z, metres.</param>
/// <param name="VolumeM3">The solid's volume (less its hollow), m³.</param>
public sealed record ZoneSolid3D(SolidForm Form, Vec3d CenterM, Vec3d AxisM, double LengthM, double WidthM, double HeightM, double VolumeM3)
{
    /// <summary>A <see cref="SolidForm.Cuboid"/> of a round zone: its section is the ellipse inscribed in its box. Init-only.</summary>
    public bool Elliptic { get; init; }

    /// <summary>Length of the hollow along the axis, metres; 0 for a solid zone. Init-only.</summary>
    public double HollowLengthM { get; init; }

    /// <summary>Width of the hollow across, metres; 0 for a solid zone. Init-only.</summary>
    public double HollowWidthM { get; init; }

    /// <summary>
    /// A <see cref="SolidForm.Bell"/>'s outline: stations from the exhaust lip (X 0, aft end) to the inlet (X 1, fore end), each
    /// with the width there as a share of the full size (Y 0..1), straight between stations. Null for the other forms. Init-only.
    /// </summary>
    public IReadOnlyList<Vec2d>? Profile { get; init; }

    /// <summary>
    /// A <see cref="SolidForm.Cylinder"/> with rounded ends (a tank): views draw each end as a 2:1 elliptical head (as deep as a
    /// quarter of the smaller of its width and height, at most a quarter of its length). A view hint: <see cref="VolumeM3"/> is the
    /// plain cylinder's, and an engine that does not read it sees flat ends. Init-only.
    /// </summary>
    public bool Domed { get; init; }

    /// <summary>
    /// A <see cref="SolidForm.Cylinder"/> that is a dish (a sensor's aperture): views draw a parabolic bowl, its rim the cylinder's
    /// width and height at the fore end, its vertex at the aft end, open toward the fore end. A view hint: <see cref="VolumeM3"/> is
    /// the plain cylinder's, and an engine that does not read it sees the cylinder. Init-only.
    /// </summary>
    public bool Dish { get; init; }

    /// <summary>
    /// A <see cref="SolidForm.Cuboid"/> or <see cref="SolidForm.Cylinder"/> whose section across its axis is this polygon instead of
    /// its box or ellipse: points (across, up), metres from <see cref="CenterM"/>, across along the plan perpendicular to
    /// <see cref="AxisM"/> (to port of it) and up (along Z for an axis in the plan), counter-clockwise, star-shaped about the axis. A bay with doors in the
    /// hull (a shuttlebay, a cargo hold) is a lozenge seen from the front so its doors slope with the hull, and each door the
    /// band of that lozenge's side. A view hint: <see cref="VolumeM3"/> and the box are the zone's, and an engine that does not
    /// read it sees the box. Null for the rest. Init-only.
    /// </summary>
    public IReadOnlyList<Vec2d>? Section { get; init; }

    /// <summary>
    /// A <see cref="SolidForm.Cylinder"/> bent along a circle (a curved piece of hull): the way from <see cref="CenterM"/>, the middle of its
    /// bent axis, to the middle of that circle, square to <see cref="AxisM"/>, its length the circle's radius, metres. <see cref="LengthM"/> is
    /// measured along the bend. A view hint, drawn by Pulsar's own 3D views: an engine that does not read it sees the straight cylinder. Null for the rest. Init-only.
    /// </summary>
    public Vec3d? BendM { get; init; }

    /// <summary>
    /// The zone of the component's shape that this solid is ("nozzle", "turbopumps"), so a view can draw it as what it is. A view hint, which
    /// changes no size: an engine need not read it. Null where the solid is not a zone of a component. Init-only.
    /// </summary>
    public string? ZoneId { get; init; }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using GameEngine.Engine.Orders;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;
using DS = DamageSim3D.Core.Planet;
using DSB = DamageSim3D.Core.Bodies;

namespace Pulsar4X.Colonies.Impact;

/// <summary>
/// A rock thrown at a colony: its diameter, speed (at the top of the air, if the body has any), impact angle from the horizontal
/// (90: straight down), density and material (a PartMat id: its strength and ablation heat for the fall through the air), landing
/// <see cref="EastM"/>/<see cref="NorthM"/> from the layout's centre.
/// </summary>
public sealed record ColonyImpactSpec(string Name, double RockDiameterM, double SpeedMs, double EastM, double NorthM, double AngleDeg = 90,
    double DensityKgM3 = ColonyImpactSpec.RockDensityKgM3, string Material = ColonyImpactSpec.RockMaterial)
{
    /// <summary>The PartMat a rock is made of when the caller names none.</summary>
    public const string RockMaterial = "rock";
    /// <summary>Stony asteroid density, kg/m³, when the caller gives none (DamageSim3D's reference asteroid, 2865; verify).</summary>
    public const double RockDensityKgM3 = 2865;
    public double MassKg => Math.PI / 6 * RockDiameterM * RockDiameterM * RockDiameterM * DensityKgM3;
    public double EnergyJ => 0.5 * MassKg * SpeedMs * SpeedMs;
    /// <summary>
    /// Its drag coefficient in air, on the front <see cref="RockDiameterM"/> wide: a weapon's round nose first (from its component data,
    /// <see cref="Pulsar4X.Weapons.KineticWeaponAtb.DragCoefficient"/>). 0: a rock's (<see cref="AtmosphericEntry.DragCoefficient"/>).
    /// </summary>
    public double DragCoefficient { get; init; }
}

/// <summary>
/// What happened to the installations one layout cell stands for. The cell is one DamageSim3D structure (its kind, hardness, burial
/// and occupancy) at its own distance from the impact point.
/// </summary>
/// <param name="DistanceM">Surface distance from the impact point to the cell's middle.</param>
/// <param name="HealthAfter">Mean health of the cell's installations after the impact (destroyed ones count 0).</param>
/// <param name="SlotHealthAfter">Each installation's health after, in <see cref="SlotIds"/> order (the first <see cref="Destroyed"/> are 0).</param>
/// <param name="Cause">What did most of it: "crater", "ejecta", "airblast", "thermal", "seismic", or "" (untouched).</param>
/// <param name="DestroyedShare">DamageSim3D's share of the structure destroyed, 0..1.</param>
/// <param name="DamagedShare">DamageSim3D's share at least damaged (includes the destroyed share).</param>
public sealed record InstallationFate(IReadOnlyList<string> SlotIds, string Name, string Kind, double DistanceM, float HealthBefore, float HealthAfter,
    IReadOnlyList<float> SlotHealthAfter, string Cause, string Hardness, double BurialM, int Destroyed, double DestroyedShare, double DamagedShare,
    double EjectaM, double OverpressurePa, double ThermalJPerM2, double Mercalli, long People, long Killed)
{
    public bool AllDestroyed => Destroyed >= SlotIds.Count && SlotIds.Count > 0;
}

/// <summary>Wall time of <see cref="ColonyImpact.Run"/> by phase, seconds: building the site (layout, 3D site, place on the body), working out the damage (and the replay), and writing it back onto the colony.</summary>
public sealed record ColonyImpactTimings(double SetupS, double DamageS, double WriteBackS)
{
    public double TotalS => SetupS + DamageS + WriteBackS;
}

/// <summary>
/// The crater: everything within <see cref="RadiusM"/> is destroyed (DamageSim3D's crater radius, the larger of the transient and
/// final crater, Collins scaling on rock), and the collapsed rim destroys a share falling to 0 at <see cref="RimZoneRadiusM"/>. The
/// replay draws a bowl <see cref="DepthM"/> deep.
/// </summary>
public sealed record ColonyCrater(double RadiusM, double DepthM, double TransientDiameterM, double FinalDiameterM, double RimZoneRadiusM);

/// <summary>What <see cref="ColonyImpact.Run"/> found and did.</summary>
/// <param name="Reports">DamageSim3D's report for each layout cell, in <see cref="ColonySite3D.Cells"/> order.</param>
public sealed record ColonyImpactOutcome(
    ColonyImpactSpec Spec,
    ColonySite3D Site,
    ColonySurfacePatch Patch,
    ColonyCrater Crater,
    DS.ImpactEffectRadii Radii,
    double[] ColumnM,
    double ColumnBinM,
    IReadOnlyList<InstallationFate> Fates,
    IReadOnlyList<DS.ColonyDamageReport> Reports,
    long Population,
    long Killed,
    int InstallationsDamaged,
    int InstallationsDestroyed,
    long ReplaySequence,
    string SectionEngine,
    DamageStatus SectionStatus,
    double SectionWallS,
    double SectionScale)
{
    /// <summary>Wall time by phase.</summary>
    public ColonyImpactTimings Timings { get; init; } = new(0, 0, 0);
    /// <summary>The rock's fall through the air and what DamageSim3D was given.</summary>
    public ImpactEntryOutcome? Entry { get; init; }

    /// <summary>Missing ground at <paramref name="distanceM"/> from the impact point, metres (positive a hole, negative an ejecta pile).</summary>
    public double ColumnAt(double distanceM)
    {
        if (ColumnM.Length == 0 || !(ColumnBinM > 0))
            return 0;
        int k = (int)(distanceM / ColumnBinM);
        return k >= 0 && k < ColumnM.Length ? ColumnM[k] : 0;
    }
}

/// <summary>
/// What is left of a rock when it has come through the air (<see cref="ColonyImpact.AfterEntry"/>): the fall (null on an airless body,
/// or with the entry off), the rock DamageSim3D is given (<see cref="Effective"/>: slowed and ablated; for an air burst, the rock as it
/// was when it broke up, whose energy the burst releases), and the height of the burst (0: it reaches the ground).
/// </summary>
public sealed record ImpactEntryOutcome(AtmosphericEntry? Entry, ColonyImpactSpec Effective, double BurstAltitudeM)
{
    public bool AirBurst => BurstAltitudeM > 0;
    /// <summary>True when the round never burst and never reached the ground (e.g. a grazing shot that skipped back out of the air).</summary>
    public bool Skipped => !AirBurst && Entry is { EndAltitudeM: > 0 };
}

/// <summary>Settings of <see cref="ColonyImpact.Run"/>.</summary>
public sealed record ColonyImpactOptions
{
    /// <summary>
    /// Also run an engine (DamageSim3D, or <see cref="SectionEngineId"/>) on a vertical section through the impact point, scaled so
    /// the rock is 2 m (<see cref="ColonyImpactSection"/>), for the Hit Replay's Plan tab only: its keyframes show the crater
    /// opening. Its damage is not used. Off by default: it costs seconds, and DamageSim3D's colony model does the damage.
    /// </summary>
    public bool Section { get; init; }
    public string? SectionEngineId { get; init; } = DamageEngineRegistry.DamageSim3DEngineId;
    /// <summary>Write the result onto the colony: installations damaged and destroyed, casualties, the colony's log and strike record.</summary>
    public bool Apply { get; init; } = true;
    /// <summary>Keep a Hit Replay of the impact (the colony's 3D site on the cratered ground, before and after).</summary>
    public bool CaptureReplay { get; init; } = true;
    public ulong Seed { get; init; } = 1;
    /// <summary>Bring the rock through the body's air first (<see cref="ColonyImpact.AfterEntry"/>). On by default.</summary>
    public bool AtmosphericEntry { get; init; } = true;
}

/// <summary>
/// Throws a rock at a colony (docs/plans/colony-impact.md). The damage is DamageSim3D's colony impact model
/// (<see cref="DS.ColonyDamageModel"/> with <see cref="DS.ColonyImpactContext.ClosedForm"/>: Collins et al. 2005 crater, ejecta,
/// air blast, thermal radiation and seismic shaking, each through a fragility curve per structure class), called directly through
/// the vendored DamageSim3D.Core.dll. Every layout cell of the colony is one DamageSim3D colony site at its own place round the impact
/// point, with one structure: the cell's installations (<see cref="StructureOf"/>: kind, hardness from the design's
/// <see cref="ShapeSite.Hardness"/>, burial from its 3D pieces, occupancy from its population support). The colony's people are
/// spread over the cells by occupancy. The result is written back onto the colony (installations destroyed and damaged, casualties,
/// strike record, log line) and kept as a Hit Replay with the colony's 3D site on the cratered ground (<see cref="ReplayModel"/>).
/// </summary>
public static class ColonyImpact
{
    public const double JPerMt = 4.184e15;
    /// <summary>The replay's engine id.</summary>
    public const string EngineId = "damagesim3d-colony";
    /// <summary>Health losses below this are dropped (a window rattled kilometres away).</summary>
    public const double MinLoss = 0.01;
    /// <summary>
    /// Health a "damaged" installation loses (DamageSim3D only says damaged or not): a cell's expected loss is its destroyed share
    /// plus this times its damaged-but-not-destroyed share. DamageSim3D's "damaged" starts at a third of the destroying level, and for
    /// a surface structure's air blast at 6.9 kPa (windows break), so it covers anything from broken glass to near collapse: a
    /// quarter is Pulsar's choice.
    /// </summary>
    public const double DamagedHealthLoss = 0.25;
    /// <summary>Share of people outdoors on a body with air (DamageSim3D's default, 5 %); none on an airless one.</summary>
    public const double OutdoorShareWithAir = 0.05;
    /// <summary>Share of a cell's mass that must be in covered pieces under the ground before the cell counts as buried.</summary>
    public const double BuriedMassShare = 0.5;

    /// <summary>
    /// The side a colony hit's rock comes from, degrees clockwise from north: the spec gives only its angle, and the X-ray draws its
    /// path from the south-west (0.3 west for 0.2 south), so the cinematic matches it.
    /// </summary>
    public const double ReplayFromBearingDeg = 236.3;

    /// <summary>Share of <paramref name="body"/>'s surface under water, 0..1 (its hydrosphere extent); 0 when unknown.</summary>
    /// <summary>The body's generated surface (<see cref="BodySurfaces"/>), or null for no body.</summary>
    public static Pulsar4X.Api.Surfaces.BodySurface? SurfaceOf(Entity? body)
        => body != null && body.HasDataBlob<SystemBodyInfoDB>() ? BodySurfaces.SurfaceFor(body) : null;

    public static double WaterShareOf(Entity? body)
        => body != null && body.TryGetDataBlob<AtmosphereDB>(out var atm) && atm.Hydrosphere ? Math.Clamp((double)atm.HydrosphereExtent / 100, 0, 1) : 0;

    /// <summary>A facility shape's <see cref="ShapeSite.Hardness"/> as DamageSim3D's class; empty or unknown: Medium.</summary>
    public static DS.StructureHardness HardnessOf(string? hardness)
        => !string.IsNullOrWhiteSpace(hardness) && Enum.TryParse<DS.StructureHardness>(hardness, true, out var v) ? v : DS.StructureHardness.Medium;

    /// <summary>The <see cref="ShapeSite.Hardness"/> of the lot a cell belongs to.</summary>
    public static string? HardnessOf(ColonySite3D site, SiteCell cell)
        => cell.Lot >= 0 && cell.Lot < site.Layout.Lots.Count ? site.Layout.Lots[cell.Lot].Shape.Site?.Hardness : null;

    /// <summary>
    /// Cover over a cell, metres: 0 unless at least <see cref="BuriedMassShare"/> of its mass is in pieces wholly under the ground
    /// (a pit is open to the sky and gives no cover; a shaft's cover is the depth of its middle; anything else's the ground over its
    /// top); then the mass-weighted cover of those pieces.
    /// </summary>
    public static double BurialOf(SiteCell cell)
    {
        double total = 0, buried = 0, cover = 0;
        foreach (var p in cell.Pieces)
        {
            total += p.MassKg;
            if (p.Max.Z > 1e-9 && p.Rise != RiseForm.Shaft || p.Rise == RiseForm.Pit)
                continue;
            double c = p.Rise == RiseForm.Shaft ? -p.Centre.Z : -p.Max.Z;
            buried += p.MassKg;
            cover += p.MassKg * Math.Max(0, c);
        }
        return total > 0 && buried >= BuriedMassShare * total ? cover / buried : 0;
    }

    /// <summary>The cell's installations as one DamageSim3D structure.</summary>
    public static DS.ColonyStructure StructureOf(SiteCell cell, string? hardness, double occupancy, bool air) => new()
    {
        Kind = cell.Kind,
        Count = cell.SlotIds.Count,
        Hardness = HardnessOf(hardness),
        BurialDepthM = BurialOf(cell),
        HeightM = Math.Max(cell.Max.Z, 0),
        FootprintM2 = (cell.Max.X - cell.Min.X) * (cell.Max.Y - cell.Min.Y),
        UnitMassKg = cell.SlotIds.Count > 0 ? cell.MassKg / cell.SlotIds.Count : 0,
        Occupancy = occupancy,
        // No air, no blast.
        BlastStrengthPa = air ? null : double.PositiveInfinity,
    };

    /// <summary>Lower-case name of a mechanism, "" for none.</summary>
    public static string CauseName(DS.DamageMechanism m) => m == DS.DamageMechanism.None ? "" : m.ToString().ToLowerInvariant();

    /// <summary>
    /// The installations of a cell after DamageSim3D's shares: round(destroyed share × count) are destroyed (the first ones), and the
    /// rest share what is left of the expected loss (destroyed share + <see cref="DamagedHealthLoss"/> × damaged-only share), each
    /// keeping <c>SurvivorKeep</c> of its health. Losses under <see cref="MinLoss"/> are dropped.
    /// </summary>
    public static (int Destroyed, double SurvivorKeep) Split(int count, double destroyedShare, double damagedShare)
    {
        if (count <= 0)
            return (0, 1);
        double pd = Math.Clamp(destroyedShare, 0, 1), pg = Math.Clamp(Math.Max(damagedShare, pd), 0, 1);
        double loss = pd + DamagedHealthLoss * (pg - pd);
        int k = Math.Clamp((int)Math.Floor(pd * count + 0.5), 0, count);
        if (k == count)
            return (k, 0);
        double keep = Math.Clamp(1 - (loss * count - k) / (count - k), 0, 1);
        if (1 - keep < MinLoss)
            keep = 1;
        if (keep < MinLoss)
            return (count, 0);
        return (k, keep);
    }

    /// <summary>The closed-form impact context for <paramref name="spec"/> on a body of <paramref name="radiusM"/> and <paramref name="gravityMs2"/>, impact point at latitude and longitude 0.</summary>
    public static DS.ColonyImpactContext ContextOf(ColonyImpactSpec spec, double radiusM, double gravityMs2)
        => DS.ColonyImpactContext.ClosedForm(new DS.ImpactorSpec(spec.MassKg, spec.RockDiameterM / 2, spec.SpeedMs, spec.AngleDeg), 0, 0, radiusM, gravityMs2);

    /// <summary>
    /// Slowest impact DamageSim3D's crater scaling holds for, m/s: its own floor (<c>ImpactEffectOptions.MinCraterScalingSpeedMs</c>,
    /// 1 km/s, verify), which flags a result below it as not valid (<c>ImpactEffects.Validity</c>). Below it Pulsar uses its simple model:
    /// <see cref="SimpleCrater"/>, read from <c>Validity.CraterScalingValid</c> of the impact's context (<see cref="CraterOf"/>).
    /// </summary>
    public static readonly double CraterScalingMinSpeedMs = DS.ImpactEffectOptions.Default.MinCraterScalingSpeedMs;
    /// <summary>
    /// Slowest impact that makes a fireball in DamageSim3D's model, m/s (<c>ImpactEffectOptions.MinFireballSpeedMs</c>, 5 km/s, verify).
    /// The cinematic draws no fireball below it. It is compared with the speed of what reaches the ground, which for a missile's
    /// cinematic is not the speed of the context its fronts are drawn from, so the cinematic keeps this comparison.
    /// </summary>
    public static readonly double FireballMinSpeedMs = DS.ImpactEffectOptions.Default.MinFireballSpeedMs;
    /// <summary>
    /// Smallest energy DamageSim3D's blast scaling holds for, J (<c>ImpactEffectOptions.MinValidEnergyJ</c>, 1 t TNT, verify). Below it the
    /// cinematic draws a blast's reach from <c>GroundStrike.LethalAreaM2</c>.
    /// </summary>
    public static readonly double BlastMinEnergyJ = DS.ImpactEffectOptions.Default.MinValidEnergyJ;

    /// <summary>
    /// The crater of a body that reaches the ground as <paramref name="landed"/> (<paramref name="ctx"/> is DamageSim3D's context for it).
    /// Inside DamageSim3D's crater-scaling floor (<c>ctx.Validity.CraterScalingValid</c>, <see cref="CraterScalingMinSpeedMs"/>):
    /// DamageSim3D's crater, the destroying radius, a bowl as deep as the transient crater (D_tc / 2√2, Collins; verify) and the
    /// diameters. Slower: <see cref="SimpleCrater"/>.
    /// </summary>
    public static ColonyCrater CraterOf(DS.ColonyImpactContext ctx, ColonyImpactSpec landed)
    {
        if (!ctx.Validity.CraterScalingValid)
            return SimpleCrater(landed.RockDiameterM);
        double dtc = ctx.Effects.TransientCraterDiameterM;
        return new ColonyCrater(ctx.CraterRadiusM, dtc / (2 * Math.Sqrt(2)), dtc, DS.ImpactEffects.CollinsFinalCraterDiameterM(dtc),
            DS.ImpactEffectConstants.RimZoneFactor * ctx.CraterRadiusM);
    }

    /// <summary>
    /// The cut through the crater of <paramref name="ctx"/> (the context of what reaches the ground) for the Hit Replay: DamageSim3D's
    /// ground impact of the colony model's own effects (<see cref="DSB.GroundImpact.FromEffects"/>, so the same crater) on rock of
    /// <see cref="CraterSection.RockDensityKgM3"/> under the patch's gravity and radius, with <paramref name="regolithM"/> of regolith,
    /// drawn downrange of <paramref name="fromBearingDeg"/>. Null below DamageSim3D's crater-scaling floor (Pulsar's
    /// <see cref="SimpleCrater"/> is the crater there).
    /// </summary>
    public static CraterSection? SectionOf(DS.ColonyImpactContext ctx, ColonySurfacePatch patch, double regolithM, double fromBearingDeg)
    {
        if (!ctx.Validity.CraterScalingValid)
            return null;
        var target = DSB.GroundTargetSpec.EarthLike(CraterSection.RockDensityKgM3) with { GravityMs2 = patch.SurfaceGravityMs2, PlanetRadiusM = patch.BodyRadiusM };
        return CraterSection.Of(DSB.GroundImpact.FromEffects(ctx.Effects, target), regolithM, fromBearingDeg + 180);
    }

    /// <summary>
    /// Pulsar's simple crater for a body below DamageSim3D's crater floor: the simple engine's punched-out disc,
    /// <see cref="Pulsar4X.Damage.SimpleDamageEngine.KineticCraterRadii"/> body radii across, as deep as the body is wide (Pulsar's
    /// choice; verify). One crater: transient and final the same.
    /// </summary>
    public static ColonyCrater SimpleCrater(double bodyDiameterM)
    {
        double r = Pulsar4X.Damage.SimpleDamageEngine.KineticCraterRadii * bodyDiameterM / 2;
        return new ColonyCrater(r, bodyDiameterM, 2 * r, 2 * r, DS.ImpactEffectConstants.RimZoneFactor * r);
    }

    /// <summary>
    /// <paramref name="spec"/>'s rock brought through <paramref name="body"/>'s air (<see cref="AtmosphericEntry"/>, its strength and
    /// ablation heat from the PartMat of <see cref="ColonyImpactSpec.Material"/>). What DamageSim3D's colony model is then given
    /// (it has no air-burst input; Pulsar's choices, docs/plans/colony-impact.md §4.2):
    /// <list type="bullet">
    /// <item>It reaches the ground: the rock as it lands, slowed, with the mass it has left (the same density, so a smaller diameter),
    /// at the angle its curved path comes down at.</item>
    /// <item>It bursts in the air: the rock as it broke up (all the energy the burst releases), and every site is placed at its slant
    /// distance from the burst point, √(d² + h²), so the air blast, heat and shaking are a surface burst's at that range; no crater is
    /// drawn. A burst lower than the crater's rim zone that rock would dig counts as reaching the ground (with that energy).</item>
    /// </list>
    /// </summary>
    public static ImpactEntryOutcome AfterEntry(ColonyImpactSpec spec, Entity? body, ModDataStore? data, double radiusM, double gravityMs2)
    {
        var air = EntryAir.Of(body);
        if (air == null)
            return new ImpactEntryOutcome(null, spec, 0);
        var rock = EntryRock.Of(data, spec.Material, spec.RockDiameterM, spec.DensityKgM3);
        if (spec.DragCoefficient > 0)
            rock = rock with { DragCoefficient = spec.DragCoefficient };
        var entry = AtmosphericEntry.Run(air, rock, spec.SpeedMs, spec.AngleDeg);
        double m0 = spec.MassKg;
        if (!entry.AirBurst)
            return new ImpactEntryOutcome(entry, spec with { RockDiameterM = spec.RockDiameterM * Math.Cbrt(entry.EndMassKg / m0), SpeedMs = entry.EndSpeedMs, AngleDeg = entry.EndAngleDeg }, 0);
        var burst = spec with { RockDiameterM = spec.RockDiameterM * Math.Cbrt(entry.BreakupMassKg / m0), SpeedMs = entry.BreakupSpeedMs };
        var ctx = ContextOf(burst, radiusM, gravityMs2);
        double rimZone = DS.ImpactEffectConstants.RimZoneFactor * ctx.CraterRadiusM;
        return new ImpactEntryOutcome(entry, burst, entry.EndAltitudeM > rimZone ? entry.EndAltitudeM : 0);
    }

    public static ColonyImpactOutcome Run(Entity colony, ColonyImpactSpec spec, ColonyImpactOptions? options = null)
    {
        options ??= new ColonyImpactOptions();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            throw new ArgumentException("The colony has no installations.", nameof(colony));
        var game = colony.Manager.Game;
        var data = game.StartingGameData;
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        // The cells stand on their saved footprints, the layout made now if founding left it pending; the side cut stays the schematic line of the facilities.
        Pulsar4X.Colonies.Layout.ColonyLayouts.Saved(colony);
        var site = ColonySite3DBuilder.Build(colony);
        var layout = site.Layout;
        var patch = ColonySurfacePatch.Of(colony);
        var impact = new Vec3d(spec.EastM, spec.NorthM, 0);
        bool air = ColonySceneBuilder.Environment(colony, ColonySideCut.Of(layout)).AirPressurePa > 0;
        long population = colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? info.Population.Values.Sum() : 0;
        // ---- 0. Through the air: what DamageSim3D gets is what reaches the ground, or the burst above it.
        var entry = options.AtmosphericEntry ? AfterEntry(spec, info?.PlanetEntity, data, patch.BodyRadiusM, patch.SurfaceGravityMs2) : new ImpactEntryOutcome(null, spec, 0);
        var landed = entry.Effective;
        double burstM = entry.BurstAltitudeM;
        double energy = landed.EnergyJ;
        double setupS = clock.Elapsed.TotalSeconds;

        // ---- 1. DamageSim3D's colony model, one site per layout cell.
        var ctx = ContextOf(landed, patch.BodyRadiusM, patch.SurfaceGravityMs2);
        // An air burst digs no crater.
        var crater = burstM > 0 ? new ColonyCrater(0, 0, 0, 0, 0) : CraterOf(ctx, landed);
        ComponentDesign? DesignOf(SiteCell c) => c.SlotIds.Select(s => instances.BySlot.TryGetValue(s, out var ci) ? ci.Design : null).FirstOrDefault(d => d != null);
        var capacity = site.Cells.Select(c => (double)c.SlotIds.Count * (DesignOf(c)?.TryGetAttribute<PopulationSupportAtbDB>(out var ps) == true ? ps.PopulationCapacity : 0)).ToArray();
        double capacitySum = capacity.Sum(), slotSum = site.Cells.Sum(c => c.SlotIds.Count);
        var sites = new List<DS.ColonySite>(site.Cells.Count);
        var people = new long[site.Cells.Count];
        var bearings = new double[site.Cells.Count];
        var ground = new double[site.Cells.Count];
        long placed = 0;
        for (int i = 0; i < site.Cells.Count; i++)
        {
            var cell = site.Cells[i];
            // People live where the homes are (population support); with none, by installation count.
            double share = capacitySum > 0 ? capacity[i] / capacitySum : slotSum > 0 ? cell.SlotIds.Count / slotSum : 0;
            people[i] = i == site.Cells.Count - 1 ? Math.Max(0, population - placed) : Math.Min(population - placed, (long)Math.Round(share * population));
            placed += people[i];
            double d = patch.SurfaceDistanceM(cell.Centre, impact);
            double bearing = Math.Atan2(cell.Centre.X - impact.X, cell.Centre.Y - impact.Y) * 180 / Math.PI;
            bearings[i] = bearing;
            ground[i] = d;
            // Under an air burst, DamageSim3D sees the cell at its slant distance from the burst point.
            var (lat, lon) = DS.ColonyGeometry.Destination(0, 0, burstM > 0 ? Math.Sqrt(d * d + burstM * burstM) : d, bearing, patch.BodyRadiusM);
            sites.Add(new DS.ColonySite
            {
                Name = cell.Name,
                LatitudeDeg = lat,
                LongitudeDeg = lon,
                FootprintRadiusM = Math.Sqrt((cell.Max.X - cell.Min.X) * (cell.Max.Y - cell.Min.Y) / Math.PI),
                Population = people[i],
                OutdoorFraction = air ? OutdoorShareWithAir : 0,
                Structures = { StructureOf(cell, HardnessOf(site, cell), capacity[i], air) },
            });
        }
        var reports = DS.ColonyDamageModel.Evaluate(ctx, sites);

        var fates = new List<InstallationFate>(site.Cells.Count);
        double killedSum = 0;
        for (int i = 0; i < site.Cells.Count; i++)
        {
            var cell = site.Cells[i];
            var r = reports[i];
            var st = r.Structures.Count > 0 ? r.Structures[0] : null;
            double pd = st?.DestroyedFraction ?? 0, pg = st?.DamagedFraction ?? 0;
            var (k, keep) = Split(cell.SlotIds.Count, pd, pg);
            var before = cell.SlotIds.Select(s => instances.BySlot.TryGetValue(s, out var c) ? c.HealthPercent : 1f).ToList();
            var after = before.Select((h, j) => j < k ? 0f : (float)(h * keep)).ToList();
            string cause = "";
            if (st != null && (k > 0 || keep < 1))
            {
                var alone = st.DestroyedAloneByMechanism;
                int best = 0;
                for (int m = 1; m < alone.Count; m++)
                    if (alone[m] > alone[best])
                        best = m;
                cause = alone[best] > 0 ? CauseName((DS.DamageMechanism)best) : CauseName(r.MainCause);
            }
            killedSum += r.CasualtyFraction * people[i];
            var e = r.Exposure;
            fates.Add(new InstallationFate(cell.SlotIds, cell.Name, cell.Kind, burstM > 0 ? ground[i] : e.DistanceM, before.DefaultIfEmpty(1f).Min(), after.DefaultIfEmpty(1f).Average(),
                after, cause, (st?.Hardness ?? DS.StructureHardness.Medium).ToString(), st?.BurialDepthM ?? 0, k, pd, pg,
                e.EjectaThicknessM, e.OverpressurePa, e.ThermalJPerM2, e.Mercalli, people[i], r.Casualties));
        }
        long killed = Math.Min(population, (long)Math.Round(killedSum));
        // The ground for the replay: the crater bowl, the ejecta pile outside it.
        double farthest = site.Cells.Count == 0 ? 0 : site.Cells.Max(c => patch.SurfaceDistanceM(c.Centre, impact) + c.Max.X - c.Min.X);
        double bin = Math.Max(1, crater.RadiusM / 20);
        int bins = (int)Math.Ceiling(Math.Max(farthest, 4 * crater.RadiusM) / bin) + 1;
        var column = new double[bins];
        for (int b = 0; b < bins; b++)
        {
            double r = (b + 0.5) * bin;
            column[b] = burstM > 0 ? 0 : r < crater.RadiusM ? crater.DepthM * (1 - r * r / (crater.RadiusM * crater.RadiusM)) : -ctx.Effects.EjectaThicknessM(r);
        }

        // ---- 2. The Hit Replay (optionally with a grid engine's section for the Plan tab).
        string sectionEngine = "";
        var sectionStatus = DamageStatus.Completed;
        double sectionWall = 0, scale = 1;
        long sequence = -1;
        string summary = FormattableString.Invariant($"Colony impact: {spec.Name}, {spec.RockDiameterM:0} m rock at {spec.SpeedMs / 1000:0.#} km/s on {colony.GetOwnersName()} ({patch.BodyName})");
        var names = site.Cells.SelectMany(c => c.SlotIds.Select(s => (s, c.Name))).GroupBy(x => x.s).ToDictionary(g => g.Key, g => g.First().Name);
        // The cinematic only shows the fates above; it changes none of them.
        ImpactCinematic? cinematic = null;
        if (options.CaptureReplay)
        {
            string colonyName = colony.GetOwnersName();
            var cells = site.Cells.Select((c, i) => new CinematicCell(colonyName, fates[i], bearings[i], (c.Max.X - c.Min.X) / 2, (c.Max.Y - c.Min.Y) / 2,
                Math.Max(c.Max.Z, 2))).ToList();
            cinematic = ImpactCinematic.Build(summary, CinematicScale.Regional, ctx, crater, patch.BodyName, patch.BodyRadiusM, patch.SurfaceGravityMs2, air,
                WaterShareOf(info?.PlanetEntity), spec.RockDiameterM, spec.SpeedMs, spec.AngleDeg, ReplayFromBearingDeg, cells, entry: entry.Entry, burstAltitudeM: burstM,
                groundSpeedMs: landed.SpeedMs, surface: SurfaceOf(info?.PlanetEntity), patch: patch,
                section: burstM > 0 ? null : SectionOf(ctx, patch, ColonySceneBuilder.RegolithAt(colony), ReplayFromBearingDeg));
        }
        if (options.Section)
        {
            var env = ColonySceneBuilder.Environment(colony, ColonySideCut.Of(layout));
            var section = ColonyImpactSection.Build(layout, data, cargo, spec.EastM, spec.NorthM, spec.RockDiameterM,
                ColonyImpactSection.SceneIdPrefix + colony.Id, env, ColonySceneBuilder.RegolithAt(colony));
            scale = section.Scale;
            double rr = spec.RockDiameterM / 2 * scale;
            var hit = new KineticHit(new ImpactGeometry(ColonySceneBuilder.SideSliceId, section.ToModel(0, section.Cut.TopM + 20), new Vec3d(0, -1, 0)),
                spec.MassKg * scale * scale * scale, new Vec3d(0, -spec.SpeedMs, 0), ColonySceneBuilder.RockMaterial, rr, "rock:" + spec.Name);
            var health = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var b in section.Scene.Slices[0].Blocks)
                if (instances.BySlot.TryGetValue(b.SlotId, out var c))
                    health[b.SlotId] = c.HealthPercent;
            var request = new BodyDamageRequest(section.Scene, health, null, new DamageEvent[] { hit }, options.Seed, colony.StarSysDateTime, colony.Id,
                colony.GetOwnersName(), colony.FactionOwnerID, options.CaptureReplay, summary,
                slot => slot == ColonySceneBuilder.RegolithSlot ? "Regolith" : slot == ColonySceneBuilder.RockSlot ? "Bedrock" : names.TryGetValue(slot, out var n) ? n : slot,
                options.SectionEngineId)
            {
                // The record shows DamageSim3D's result; the section only adds its keyframes.
                DecorateReplay = record =>
                {
                    var slots = SlotsOf(fates, names);
                    return record with
                    {
                        Replay = ReplayModel(record.Replay, site, patch, impact, crater, column, bin, fates, spec, burstM),
                        Slots = slots,
                        ComponentsDamaged = slots.Count(s => s.HealthAfter < s.HealthBefore && !s.Destroyed),
                        ComponentsDestroyed = slots.Count(s => s.Destroyed),
                        Summary = summary,
                        Cinematic = cinematic,
                    };
                },
            };
            var outcome = game.Damage.ResolveBody(request);
            sectionEngine = outcome.Result.EngineId;
            sectionStatus = outcome.Result.Status;
            sectionWall = outcome.WallTime.TotalSeconds;
            sequence = outcome.ReplaySequence;
        }
        else if (options.CaptureReplay)
        {
            var slots = SlotsOf(fates, names);
            var record = new DamageReplayRecord(0, colony.StarSysDateTime, colony.Id, colony.GetOwnersName(), colony.FactionOwnerID, EngineId,
                DamageStatus.Completed, ctx.Source, DamageReplayRecord.SnapshotOf(ColonySceneBuilder.Build(colony)),
                new[] { new DamageReplayImpact("Kinetic", impact, new Vec3d(0, 0, -1), energy, "rock:" + spec.Name) },
                ReplayModel(null, site, patch, impact, crater, column, bin, fates, spec, burstM), slots,
                slots.Count(s => s.HealthAfter < s.HealthBefore && !s.Destroyed), slots.Count(s => s.Destroyed), false, summary)
            {
                Cinematic = cinematic,
            };
            sequence = game.Damage.Replays.Add(record).Sequence;
        }
        double damageS = clock.Elapsed.TotalSeconds - setupS;

        // ---- 3. Back onto the colony.
        int damaged = 0, destroyed = 0;
        if (options.Apply)
        {
            var changes = new List<ComponentDamage>();
            foreach (var f in fates)
                for (int j = 0; j < f.SlotIds.Count; j++)
                    if (instances.BySlot.TryGetValue(f.SlotIds[j], out var c) && f.SlotHealthAfter[j] < c.HealthPercent)
                        changes.Add(new ComponentDamage(f.SlotIds[j], c.HealthPercent, f.SlotHealthAfter[j], f.SlotHealthAfter[j] <= 0));
            var result = new DamageResult(DamageStatus.Completed, EngineId, changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>());
            var applied = DamageResultApplier.Apply(colony, result);
            damaged = applied.ComponentsDamaged;
            destroyed = applied.ComponentsDestroyed;
            if (killed > 0 && info != null)
                ColonyNeeds.Remove(info, killed);
            if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var strike))
            {
                strike = new ColonyStrikeDB();
                colony.SetDataBlob(strike);
            }
            strike.LastStrikeAt = colony.StarSysDateTime;
            strike.Impacts += 1;
            strike.Casualties += killed;
            strike.InstallationsDestroyed += destroyed;
            ShipLogBook.Add(colony, ShipLogBook.BookOf(colony), new ShipLogEntry
            {
                At = colony.StarSysDateTime,
                Kind = Pulsar4X.Api.ShipLogKind.Own,
                OtherEntityId = -1,
                Text = FormattableString.Invariant(
                    $"Struck by a {spec.RockDiameterM:0} m rock at {spec.SpeedMs / 1000:0.#} km/s: {EntryText(entry, crater)}; {damaged} installations damaged, {destroyed} destroyed, {killed} killed."),
                ReplaySequence = sequence,
                Category = Pulsar4X.Api.LogCategory.Incoming,
            });
        }
        double writeS = clock.Elapsed.TotalSeconds - setupS - damageS;
        return new ColonyImpactOutcome(spec, site, patch, crater, ctx.Effects.Radii(), column, bin, fates, reports, population, killed, damaged, destroyed, sequence,
            sectionEngine, sectionStatus, sectionWall, scale)
        {
            Timings = new ColonyImpactTimings(setupS, damageS, writeS),
            Entry = entry,
        };
    }

    /// <summary>"it burst in the air 12.5 km up (6.4 Mt)", "slowed to 15.8 km/s by the air (…): crater 1709 m across", for the colony's log.</summary>
    static string EntryText(ImpactEntryOutcome entry, ColonyCrater crater)
    {
        double mt = entry.Effective.EnergyJ / JPerMt;
        if (entry.AirBurst)
            return FormattableString.Invariant($"it broke up and burst in the air {entry.BurstAltitudeM / 1000:0.#} km up ({mt:0.###} Mt)");
        string slowed = entry.Entry != null ? FormattableString.Invariant($"slowed to {entry.Effective.SpeedMs / 1000:0.#} km/s by the air ") : "";
        return FormattableString.Invariant($"{slowed}({mt:0.###} Mt): crater {2 * crater.RadiusM:0} m across");
    }

    /// <summary>
    /// A weapon's kinetic round as a <see cref="ColonyImpactSpec"/>: its speed, its angle from its velocity in the strike-site frame
    /// (down is -Y), its size and density (a steel sphere of its mass when it gives no radius), and its material (a PartMat id or a
    /// resource that links to one; "steel" when it names none), and its drag coefficient (nose first; its radius is its calibre's, so
    /// the front the air sees is the round's own).
    /// </summary>
    public static ColonyImpactSpec RoundSpec(KineticHit hit, string name, double eastM = 0, double northM = 0)
    {
        double speed = hit.RelativeVelocityMs.Length;
        double angle = speed > 0 ? Math.Asin(Math.Clamp(Math.Abs(hit.RelativeVelocityMs.Y) / speed, 0, 1)) * 180 / Math.PI : 90;
        const double steel = 7850;
        double radius = hit.ProjectileRadiusM > 0 ? hit.ProjectileRadiusM : Math.Cbrt(3 * hit.MassKg / (4 * Math.PI * steel));
        double density = hit.MassKg / (4.0 / 3.0 * Math.PI * radius * radius * radius);
        string material = string.IsNullOrEmpty(hit.ProjectileMaterialKey) ? "steel" : hit.ProjectileMaterialKey;
        return new ColonyImpactSpec(name, 2 * radius, speed, eastM, northM, angle, density, material) { DragCoefficient = hit.DragCoefficient };
    }

    /// <summary>The speed of light, m/s: a beam's "fall" in a cinematic.</summary>
    public const double LightMs = 299_792_458;

    /// <summary>
    /// The impact cinematic of a weapon's strike on <paramref name="colony"/> (a bombardment from orbit, <c>GroundStrike</c>),
    /// <see cref="CinematicScale.Local"/>, for <paramref name="main"/>, the strike's heaviest hit on an installation
    /// (docs/plans/colony-impact.md §4.3 to §4.5). It comes in at its real angle and from its real side
    /// (<see cref="GroundImpact.Approach"/>, from the firing ship's arc, the missile's path or the beam's line; §4.4).
    /// <list type="bullet">
    /// <item>A kinetic round: drawn falling through the air as the strike's damage had it (<see cref="GroundImpact.Entry"/>);
    /// a burst in the air is drawn as one.</item>
    /// <item>A missile: its own fall (<see cref="GroundApproach.MissileFall"/>). Where its casing failed in the air, its warhead goes
    /// off there (a burst); else it lands and goes off on the ground.</item>
    /// <item>A beam: a column of light down its line, and the energy it put into the ground.</item>
    /// </list>
    /// Then the hit on the installation in <see cref="GroundImpact.SlotId"/>, and the strike's damage (<paramref name="slots"/>,
    /// the damage engine's result, unchanged) reaching each layout cell: the struck cell when the crater opens, any other cell it
    /// hurt when the air blast gets there. The fronts are timed from DamageSim3D's closed form for what reached the ground or went
    /// off. A missile or a beam stands in as a body of the hit's energy (for the timing only). Null when the colony has no
    /// installations. Call it before the result is applied, since the layout must still hold the struck installations.
    /// </summary>
    public static ImpactCinematic? StrikeCinematic(Entity colony, GroundImpact main, IReadOnlyList<DamageReplaySlot> slots, string title)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) || instances.BySlot.Count == 0)
            return null;
        var approach = main.Approach;
        var data = colony.Manager.Game.StartingGameData;
        colony.TryGetDataBlob<CargoStorageDB>(out var cargo);
        colony.TryGetDataBlob<ColonyInfoDB>(out var info);
        var site = ColonySite3DBuilder.Build(colony);
        var layout = site.Layout;
        var patch = ColonySurfacePatch.Of(colony);
        var struck = main.SlotId == null ? null : site.Cells.FirstOrDefault(c => c.SlotIds.Contains(main.SlotId));
        var impact = struck == null ? new Vec3d(0, 0, 0) : new Vec3d(struck.Centre.X + main.LateralM, struck.Centre.Y, 0);
        double from = approach?.FromBearingDeg ?? ReplayFromBearingDeg;
        double energy = (main.Fired ?? main.Hit).IncomingEnergyJ;
        ColonyImpactSpec spec;
        ImpactEntryOutcome entry;
        // What reaches the ground and digs the crater (a missile: its body as the air left it, not its warhead's energy).
        ColonyImpactSpec? landed = null;
        string noun, what;
        bool beam = false;
        if (approach?.MissileFall is { } missile)
        {
            var fall = missile.Fall;
            spec = new ColonyImpactSpec(title, fall.Rock.DiameterM, approach.MissileSpeedMs, impact.X, impact.Y, approach.AngleDeg, fall.Rock.DensityKgM3, fall.Rock.Material);
            // For the fronts: a body of the missile's size carrying the hit's energy.
            var effective = spec with { SpeedMs = Math.Sqrt(2 * main.Hit.IncomingEnergyJ / Math.Max(spec.MassKg, 1e-9)) };
            entry = new ImpactEntryOutcome(fall, effective, missile.Survives ? 0 : Math.Max(missile.FailAltitudeM, 1));
            landed = spec with
            {
                RockDiameterM = fall.Rock.DiameterM * Math.Cbrt(Math.Max(fall.EndMassKg, 0) / Math.Max(fall.EntryMassKg, 1e-9)),
                SpeedMs = fall.EndSpeedMs,
                AngleDeg = fall.EndAngleDeg,
            };
            noun = "missile";
            string fate = missile.Survives
                ? FormattableString.Invariant($"; it came through the air at {fall.EndSpeedMs / 1000:0.##} km/s")
                : FormattableString.Invariant($"; its casing failed {missile.FailAltitudeM / 1000:0.#} km up, where the warhead went off");
            what = FormattableString.Invariant($"{title}: {fall.EntryMassKg:N0} kg missile at {spec.SpeedMs / 1000:0.#} km/s, {spec.AngleDeg:0}° from {DoomAsteroid.DoomAsteroidStrike.Compass(from)}{fate}");
        }
        else if (approach?.Beam == true)
        {
            // A beam: drawn as light down its line; for the fronts, a metre-wide body carrying its energy.
            spec = new ColonyImpactSpec(title, 1, LightMs, impact.X, impact.Y, approach.AngleDeg, 1, "air");
            entry = new ImpactEntryOutcome(null, spec with { SpeedMs = Math.Sqrt(2 * energy / spec.MassKg) }, 0);
            noun = "beam";
            beam = true;
            what = FormattableString.Invariant($"{title}: beam pulse of {energy / 1e6:0.##} MJ at the ground, {spec.AngleDeg:0}° from {DoomAsteroid.DoomAsteroidStrike.Compass(from)}, from {approach.BeamRangeM / 1000:0} km");
        }
        else if ((main.Fired ?? main.Hit) is KineticHit hit)
        {
            spec = RoundSpec(hit, title, impact.X, impact.Y);
            entry = main.Entry ?? new ImpactEntryOutcome(null, spec, 0);
            noun = "round";
            string fall = entry.Entry == null ? ""
                : entry.AirBurst ? FormattableString.Invariant($"; the air broke it up {entry.BurstAltitudeM / 1000:0.#} km up")
                : FormattableString.Invariant($"; the air slowed it to {entry.Effective.SpeedMs / 1000:0.##} km/s");
            what = FormattableString.Invariant($"{title}: {hit.MassKg:N0} kg {spec.Material} round at {spec.SpeedMs / 1000:0.#} km/s, {spec.AngleDeg:0}° from {DoomAsteroid.DoomAsteroidStrike.Compass(from)}{fall}");
        }
        else
            return null;
        bool air = ColonySceneBuilder.Environment(colony, ColonySideCut.Of(layout)).AirPressurePa > 0;
        var ctx = ContextOf(entry.Effective, patch.BodyRadiusM, patch.SurfaceGravityMs2);
        landed ??= entry.Effective;
        var landedCtx = landed == entry.Effective ? ctx : ContextOf(landed, patch.BodyRadiusM, patch.SurfaceGravityMs2);
        bool dug = !(entry.AirBurst || beam);
        var crater = dug ? CraterOf(landedCtx, landed) : new ColonyCrater(0, 0, 0, 0, 0);
        var bySlot = slots.GroupBy(x => x.SlotId).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string colonyName = colony.GetOwnersName();
        var cells = new List<CinematicCell>(site.Cells.Count);
        foreach (var cell in site.Cells)
        {
            var before = cell.SlotIds.Select(x => bySlot.TryGetValue(x, out var r) ? r.HealthBefore : instances.BySlot.TryGetValue(x, out var ci) ? ci.HealthPercent : 1f).ToList();
            var after = cell.SlotIds.Select((x, j) => bySlot.TryGetValue(x, out var r) ? (r.Destroyed ? 0f : r.HealthAfter) : before[j]).ToList();
            int destroyed = cell.SlotIds.Count(x => bySlot.TryGetValue(x, out var r) && r.Destroyed);
            bool hurt = after.Zip(before).Any(x => x.First < x.Second);
            string cause = cell == struck && crater.RadiusM > 0 ? "crater" : cell == struck && beam ? "thermal" : hurt ? "airblast" : "";
            double d = patch.SurfaceDistanceM(cell.Centre, impact);
            double bearing = Math.Atan2(cell.Centre.X - impact.X, cell.Centre.Y - impact.Y) * 180 / Math.PI;
            double share = cell.SlotIds.Count > 0 ? (double)destroyed / cell.SlotIds.Count : 0;
            var fate = new InstallationFate(cell.SlotIds, cell.Name, cell.Kind, d, before.DefaultIfEmpty(1f).Min(), after.DefaultIfEmpty(1f).Average(), after, cause,
                HardnessOf(site, cell) ?? "", BurialOf(cell), destroyed, share, hurt ? Math.Max(share, 1e-3) : 0, 0, 0, 0, 0, 0, 0);
            cells.Add(new CinematicCell(colonyName, fate, bearing, (cell.Max.X - cell.Min.X) / 2, (cell.Max.Y - cell.Min.Y) / 2, Math.Max(cell.Max.Z, 2)));
        }
        return ImpactCinematic.Build(what, CinematicScale.Local, ctx, crater, patch.BodyName, patch.BodyRadiusM, patch.SurfaceGravityMs2, air,
            WaterShareOf(info?.PlanetEntity), spec.RockDiameterM, spec.SpeedMs, spec.AngleDeg, from, cells, entry: entry.Entry, burstAltitudeM: entry.BurstAltitudeM,
            noun: noun, beam: beam, groundSpeedMs: beam ? double.NaN : landed.SpeedMs, surface: SurfaceOf(info?.PlanetEntity), patch: patch,
            section: dug ? SectionOf(landedCtx, patch, ColonySceneBuilder.RegolithAt(colony), from) : null);
    }

    /// <summary>Every installation's health before and after, for the replay record.</summary>
    static List<DamageReplaySlot> SlotsOf(IReadOnlyList<InstallationFate> fates, IReadOnlyDictionary<string, string> names)
    {
        var slots = new List<DamageReplaySlot>();
        foreach (var f in fates)
            for (int j = 0; j < f.SlotIds.Count; j++)
                slots.Add(new DamageReplaySlot(f.SlotIds[j], names.TryGetValue(f.SlotIds[j], out var n) ? n : f.Name, f.HealthBefore, f.SlotHealthAfter[j], f.SlotHealthAfter[j] <= 0));
        return slots.OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();
    }

    /// <summary>Ground tiles across, for the X-ray's crater surface.</summary>
    public const int GroundTiles = 40;

    /// <summary>
    /// A replay of the impact (<paramref name="engine"/>'s, when a section was run, else a new one) with Pulsar's own 3D picture of
    /// the colony: <see cref="DamageReplay.Model"/> the site's pieces as boxes (one module per piece, its installation's slot) on the
    /// ground after the impact (a grid of plates over the crater, each lowered by the missing column under it; plates in the hole
    /// marked hit); the rock's path as a ray; an impact event with the crater; every installation's before and after
    /// (<see cref="DamageReplay.Modules"/>) and a last frame with them. Metres, real size, +X east, +Y north, +Z up.
    /// </summary>
    public static DamageReplay ReplayModel(DamageReplay? engine, ColonySite3D site, ColonySurfacePatch patch, Vec3d impact, ColonyCrater crater, double[] column, double binM,
        IReadOnlyList<InstallationFate> fates, ColonyImpactSpec spec, double burstAltitudeM = 0)
    {
        double half = Math.Max(Math.Max(site.LengthM, site.WidthM) / 2, 1.3 * crater.RadiusM + Math.Max(Math.Abs(impact.X), Math.Abs(impact.Y)));
        var verts = new List<Vec3d>();
        int n = GroundTiles;
        double Z(double x, double y)
        {
            double d = Math.Sqrt((x - impact.X) * (x - impact.X) + (y - impact.Y) * (y - impact.Y));
            int k = (int)(d / binM);
            double z = k < column.Length ? -column[k] : 0;
            return z - patch.CurvatureDropM(Math.Sqrt(x * x + y * y));
        }
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                double x = -half + 2 * half * i / n, y = -half + 2 * half * j / n;
                verts.Add(new Vec3d(x, y, Z(x, y)));
            }
        var plates = new List<ReplayPlate3D>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                var mid = (verts[a] + verts[d]) * 0.5;
                double dist = Math.Sqrt((mid.X - impact.X) * (mid.X - impact.X) + (mid.Y - impact.Y) * (mid.Y - impact.Y));
                bool hole = crater.RadiusM > 0 && dist < crater.RadiusM;
                foreach (var (p, q, r) in new[] { (a, b, d), (a, d, c) })
                {
                    var u = verts[q] - verts[p];
                    var v = verts[r] - verts[p];
                    var nrm = new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X).Normalized();
                    plates.Add(new ReplayPlate3D(p, q, r, nrm, hole ? "Crater" : "Ground", hole ? "Crater" : "Ground", false, 0,
                        ColonySceneBuilder.RegolithMaterial, 0, hole ? 80 : 20, null, hole ? 1 : 0));
                }
            }
        var modules = new List<ReplayModule3D>();
        foreach (var cell in site.Cells)
            foreach (var p in cell.Pieces)
            {
                double drop = patch.CurvatureDropM(Math.Sqrt(p.Centre.X * p.Centre.X + p.Centre.Y * p.Centre.Y));
                string units = cell.SlotIds.Count > 1 ? $" x{cell.SlotIds.Count}" : "";
                modules.Add(new ReplayModule3D(p.SlotId, $"{cell.Name}{units} ({p.ZoneId}, {p.Rise})", cell.Kind,
                    new Vec3d(p.Min.X, p.Min.Y, p.Min.Z - drop), new Vec3d(p.Max.X, p.Max.Y, p.Max.Z - drop), 100));
            }
        var model = new ReplayModel3D(verts, plates, modules, 2 * half, 2 * half, Math.Max(site.TopM, 1));

        var frames = new List<ReplayFrame>(engine?.Frames ?? Array.Empty<ReplayFrame>());
        double end = frames.Count > 0 ? frames[^1].TimeS : 1;
        double t0 = 0, tHit = Math.Max(end, 1e-3) * 0.2;
        var top = new Vec3d(impact.X - 0.3 * half, impact.Y - 0.2 * half, 0.8 * half);
        var ray = new ReplayRay(top, impact, spec.EnergyJ) { Kind = "shell", StartS = t0, EndS = tHit };
        var before = new Dictionary<string, float>(StringComparer.Ordinal);
        var after = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var f in fates)
            for (int j = 0; j < f.SlotIds.Count; j++)
            {
                before[f.SlotIds[j]] = f.HealthBefore;
                // The cell's 3D pieces carry its first slot: they show the cell's mean.
                after[f.SlotIds[j]] = j == 0 ? f.HealthAfter : f.SlotHealthAfter[j];
            }
        frames.Insert(0, new ReplayFrame(0, before, new[] { ray }));
        frames.Add(new ReplayFrame(Math.Max(end, tHit) + 1e-3, after));
        string note = burstAltitudeM > 0 ? FormattableString.Invariant($"AIR BURST {burstAltitudeM / 1000:0.#} km up")
            : FormattableString.Invariant($"CRATER {2 * crater.RadiusM:0} m x {crater.DepthM:0} m");
        var ev = new ReplayShotEvent(tHit, "Impact", impact, null, 90, 0, 0, 0, true, spec.SpeedMs, 0, note, null);
        var shot = new ReplayShot(0, 0, Math.Max(end, tHit), FormattableString.Invariant($"{spec.RockDiameterM:0} m rock"), "kinetic", "Impact",
            null, 0, 0, 0, false, new[] { ev }, 0);
        // One row per cell, under the slot its 3D pieces carry (the cell's first installation), with the cell's mean health.
        var status = fates.Where(f => f.SlotIds.Count > 0)
            .Select(f => new ReplayModuleStatus(f.SlotIds[0], 100 * f.HealthBefore, 100 * f.HealthAfter, 100, false, false, false)).ToList();
        var replay = engine ?? new DamageReplay(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>());
        return replay with { Frames = frames, Model = model, Shots = new[] { shot }, Modules = status };
    }
}

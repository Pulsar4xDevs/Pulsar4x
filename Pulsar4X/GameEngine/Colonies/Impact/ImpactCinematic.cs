using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using DS = DamageSim3D.Core.Planet;

namespace Pulsar4X.Colonies.Impact;

/// <summary>
/// Where the cinematic starts and ends: a colony hit's region, the whole planet (the doom asteroid), or a weapon's hit on a colony
/// (<see cref="Local"/>: a bombardment round; a shorter timeline, the camera close on the struck buildings).
/// </summary>
public enum CinematicScale { Regional, Planet, Local }

public enum CinematicSiteState { Intact, Damaged, Destroyed }

/// <summary>
/// How the follow camera looks at the impact: <see cref="Isometric"/> (the default) keeps a tilt of
/// <see cref="ImpactCinematic.IsometricPitchDeg"/> from the horizontal once the rock has landed, so the crater rim, the ejecta curtain,
/// the plume and the colonies' buildings stand up; <see cref="TopDown"/> is the first version's camera, swinging up to look straight
/// down as it pulls back.
/// </summary>
public enum CinematicCameraStyle { Isometric, TopDown }

/// <summary>A layout cell going into <see cref="ImpactCinematic.Build"/>: its fate, which colony it belongs to, and where it stands from the impact point.</summary>
/// <param name="BearingDeg">From the impact point to the cell, degrees clockwise from north.</param>
public sealed record CinematicCell(string Colony, InstallationFate Fate, double BearingDeg, double HalfEastM, double HalfNorthM, double HeightM);

/// <summary>The global dust and soot of a planet-scale impact, from <c>ImpactAftermath</c> and <c>GlobalImpactOutputs</c>.</summary>
public sealed record CinematicVeil(double OpticalDepth, double DustKg, double SootKg);

/// <summary>
/// One layout cell's installations as the cinematic draws them: where (surface distance and bearing from the impact point, footprint,
/// height), what happened to them (DamageSim3D's fate, unchanged) and when, in real seconds after the impact: the first damaging front
/// arrives at <see cref="DamagedAtS"/> (at the cell's nearest edge), the front of the cause that destroyed them at <see cref="DestroyedAtS"/> (infinite: never).
/// </summary>
public sealed record CinematicSite(string Colony, string Name, string Kind, double DistanceM, double BearingDeg, double HalfEastM, double HalfNorthM,
    double HeightM, int Count, int Destroyed, bool Damaged, string Cause, double DamagedAtS, double DestroyedAtS)
{
    public CinematicSiteState StateAt(double realS) =>
        Destroyed > 0 && realS >= DestroyedAtS ? CinematicSiteState.Destroyed
        : Damaged && realS >= DamagedAtS ? CinematicSiteState.Damaged
        : CinematicSiteState.Intact;

    /// <summary>Installations of this cell destroyed by <paramref name="realS"/>.</summary>
    public int DestroyedBy(double realS) => realS >= DestroyedAtS ? Destroyed : 0;
}

/// <summary>A stretch of the cinematic: real seconds from the impact (negative before it) and the playback seconds it is shown in.</summary>
public sealed record CinematicPhase(string Name, double RealStartS, double RealEndS, double PlayStartS, double PlayEndS);

/// <summary>
/// The follow camera, in the impact frame (origin the impact point on the ground, +X east, +Y north, +Z up; the body's centre at
/// (0, 0, -R)): it looks at <see cref="Target"/> from <see cref="DistanceM"/> away, the eye at <see cref="YawDeg"/> (clockwise from
/// north, the side the eye is on) and <see cref="PitchDeg"/> above the horizontal.
/// </summary>
public readonly record struct CinematicCamera(Vec3d Target, double DistanceM, double YawDeg, double PitchDeg);

/// <summary>
/// A cinematic of a planetary impact for the Hit Replay viewer (docs/plans/colony-impact.md §4.1): the rock coming in, the flash, the
/// crater opening, the ejecta curtain, the air blast and heat spreading out and reaching the colonies, and, for a planet-scale impact,
/// the dust and soot veil. It only shows DamageSim3D's closed-form results: the radii, the exposures and each cell's fate come from
/// the damage run and are not changed. What the closed-form model does not give is the timing; it is worked out here:
/// <list type="bullet">
/// <item>Air blast: the shock speed from DamageSim3D's overpressure at each distance (Rankine-Hugoniot for air, γ 1.4: verify),
/// integrated outwards from the fireball.</item>
/// <item>Ejecta: ballistic flight launched at 45° from the impact point on the sphere, no air drag (Collins et al. 2005's ejecta
/// launch speed; the flight time from the Kepler orbit: verify).</item>
/// <item>Seismic: DamageSim3D's own arrival time.</item>
/// <item>Thermal: the fireball grows to its radius by DamageSim3D's time of greatest radiation, and lights the ground out to its horizon
/// (verify).</item>
/// <item>Crater: the transient crater opens in about √(D/g) (verify), growing as t^0.4 (verify), then collapses to the final crater in
/// about as long again for a complex crater and half that for a simple one (verify).</item>
/// </list>
/// Real time is shown through a warp: within each phase the playback moves evenly in the logarithm of the time from the impact, so
/// fronts spreading at a falling speed and a camera zooming out on a log scale move steadily. The whole runs at most
/// <see cref="MaxTotalS"/> seconds; a regional hit about 15 s. Deterministic: closed form only, no random numbers.
/// </summary>
public sealed class ImpactCinematic
{
    /// <summary>The longest a cinematic plays, seconds.</summary>
    public const double MaxTotalS = 60;
    /// <summary>The follow camera's vertical field of view, degrees.</summary>
    public const double FovDeg = 45;
    /// <summary>Ratio of specific heats of air, for the shock speed (verify).</summary>
    public const double AirGamma = 1.4;
    /// <summary>Height the rock is first shown at in a regional cinematic, metres: above the air (verify; cosmetic).</summary>
    public const double RegionalStartHeightM = 120_000;
    /// <summary>The ejecta curtain's launch angle above the horizontal (Collins et al. 2005 use 45°; verify).</summary>
    public const double EjectaLaunchDeg = 45;
    /// <summary>The isometric follow camera's tilt above the horizontal from the flash on, degrees (Pulsar's choice).</summary>
    public const double IsometricPitchDeg = 40;
    /// <summary>
    /// How far round from the side the rock comes from the follow camera stands, degrees (Pulsar's choice, since 2026-12-16). Before,
    /// it stood on that side, behind the rock, so the rock flew along the line of sight and every path looked straight down. From
    /// 60° off it, the path crosses the view at its slant, and the camera still looks along it somewhat.
    /// </summary>
    public const double SideOnDeg = 60;
    /// <summary>
    /// The isometric camera's tilt once it is fully pulled back to the whole planet (Pulsar's choice): from there, 40° would put the
    /// impact site and the spreading veil on the planet's upper limb, so it eases this far towards top-down past 1.2 radii out.
    /// </summary>
    public const double IsometricPlanetPitchDeg = 65;
    /// <summary>
    /// The isometric camera's tilt at its closest (<see cref="CloseM"/>), degrees (Pulsar's choice): an oblique, Google Earth style
    /// view. It flattens from <see cref="IsometricPitchDeg"/> over the last <see cref="FlattenSpan"/> times of distance.
    /// </summary>
    public const double IsometricLowPitchDeg = 22;
    public const double FlattenSpan = 10;
    /// <summary>A cell takes damage from a mechanism whose exposure is at least these (Pulsar's choice, for the timing only).</summary>
    public const double DamagingEjectaM = 0.01, DamagingMercalli = 6;

    /// <summary>Playback seconds per phase: approach, flash, crater, fronts, veil, the held end.</summary>
    static readonly double[] PlanetBudget = { 12, 2, 7, 17, 12, 3 };
    static readonly double[] RegionalBudget = { 4.5, 1.5, 2.5, 6, 0, 2 };
    static readonly double[] LocalBudget = { 3.5, 1, 1.5, 3, 0, 1.5 };
    static readonly string[] PhaseNames = { "Approach", "Impact flash", "Crater opening", "Blast, heat and ejecta spreading", "Dust and soot veil", "Aftermath" };
    /// <summary>The third and fourth phases' names for an air burst.</summary>
    const string BurstPhase = "Air burst", BurstFronts = "Blast and heat spreading";

    public string Title { get; }
    public CinematicScale Scale { get; }
    public string BodyName { get; }
    public double BodyRadiusM { get; }
    public double GravityMs2 { get; }
    public bool HasAir { get; }
    /// <summary>Share of the body's surface under water, 0..1 (only colours the globe when there is no <see cref="Surface"/>).</summary>
    public double WaterShare { get; }
    /// <summary>The body's generated surface (the one the map draws), for the globe's colours; null draws the old plain globe.</summary>
    public Pulsar4X.Api.Surfaces.BodySurface? Surface { get; init; }
    /// <summary>The impact point's place on the body (its east, north and up in the body's frame), so the globe can read
    /// <see cref="Surface"/> there. The cinematic's own frame is east, north, up at the impact point.</summary>
    public ColonySurfacePatch? Patch { get; init; }
    /// <summary>
    /// The vertical cut through the crater (DamageSim3D's cross-section, <see cref="CraterSection"/>) for the viewer's cross-section tab;
    /// null when no crater is dug (an air burst, a beam, or below DamageSim3D's crater-scaling floor).
    /// </summary>
    public CraterSection? Section { get; init; }
    public double RockDiameterM { get; }
    public double SpeedMs { get; }
    /// <summary>Impact angle above the horizontal, degrees (90: straight down).</summary>
    public double AngleDeg { get; }
    /// <summary>The side the rock comes from, degrees clockwise from north at the impact point.</summary>
    public double FromBearingDeg { get; }
    /// <summary>What comes in, for the labels: "rock", "round", "missile", "beam".</summary>
    public string Noun { get; init; } = "rock";
    /// <summary>A beam: drawn as a column of light down its path instead of a falling body.</summary>
    public bool IsBeam { get; init; }
    public double EnergyMt { get; }

    public double TransientRadiusM { get; }
    public double FinalRadiusM { get; }
    /// <summary>DamageSim3D's destroying crater radius and the edge of its collapsed-rim zone.</summary>
    public double CraterRadiusM { get; }
    public double RimZoneRadiusM { get; }
    public double CraterFormS { get; }
    /// <summary>
    /// The crater's shape for drawing: the transient bowl's depth (Collins et al. 2005: D_tc / 2√2) and rim height (D_tc / 14.1, verify);
    /// the final crater's depth (simple: 0.2 D_fr; complex: 0.4 D_fr^0.3 km, verify) and rim height (0.07 D_tc⁴ / D_fr³, verify).
    /// </summary>
    public double TransientDepthM { get; }
    public double TransientRimM { get; }
    public double FinalDepthM { get; }
    public double FinalRimM { get; }
    public double CraterCollapseS { get; }
    public double FireballRadiusM { get; }
    /// <summary>DamageSim3D's time of greatest thermal radiation (Collins: the fireball radius over the impact speed).</summary>
    public double ThermalPulseS { get; }
    /// <summary>Second-degree burns out to here (DamageSim3D's radius), and wood catches fire out to <see cref="FireRadiusM"/>.</summary>
    public double BurnRadiusM { get; }
    public double FireRadiusM { get; }
    /// <summary>The blast ring is drawn until windows no longer break; the ejecta until it lies under 10 cm; the shaking until Mercalli VII.</summary>
    public double BlastFadeRadiusM { get; }
    public double EjectaFadeRadiusM { get; }
    public double SeismicFadeRadiusM { get; }
    /// <summary>The veil of a planet-scale impact (null for a regional one) and when it has covered the planet.</summary>
    public CinematicVeil? Veil { get; }
    public double VeilCoverS { get; }

    /// <summary>The rock's fall through the air (null on an airless body): it drives the drawn heating, slowing and breakup.</summary>
    public AtmosphericEntry? Entry { get; }
    /// <summary>
    /// Height of an air burst (0: the rock reaches the ground). Then the time 0 is the burst, the fireball and the blast start there,
    /// no crater opens and no ejecta flies; every distance given and returned is along the ground from the point under the burst.
    /// </summary>
    public double BurstAltitudeM { get; }
    public bool AirBurst => BurstAltitudeM > 0;

    public IReadOnlyList<CinematicSite> Sites { get; }
    public IReadOnlyList<CinematicPhase> Phases { get; }
    /// <summary>Playback seconds, the held end included.</summary>
    public double TotalS { get; }
    public double StartRealS { get; }
    public double EndRealS { get; }
    /// <summary>The follow camera's distance at the impact, at the start, and at the end.</summary>
    public double CloseM { get; }
    public double StartM { get; }
    public double FarM { get; }
    /// <summary>The follow camera's pitch at the impact (close in), fully pulled back after it, and at the start (from the rock's side).</summary>
    public double PitchCloseDeg { get; }
    public double PitchFarDeg { get; }
    public double PitchStartDeg { get; }

    readonly double[] _blastR, _blastT, _blastP;
    readonly double _eps, _epsBefore;

    ImpactCinematic(string title, CinematicScale scale, DS.ColonyImpactContext ctx, ColonyCrater crater, string bodyName, double radiusM, double gravity,
        bool air, double waterShare, double rockDiameterM, double speedMs, double angleDeg, double fromBearingDeg, IReadOnlyList<CinematicCell> cells,
        CinematicVeil? veil, AtmosphericEntry? entry, double burstAltitudeM, double groundSpeedMs)
    {
        var fx = ctx.Effects;
        Entry = entry;
        BurstAltitudeM = Math.Max(0, burstAltitudeM);
        bool burst = BurstAltitudeM > 0;
        var radii = fx.Radii();
        Title = title;
        Scale = scale;
        BodyName = bodyName;
        BodyRadiusM = radiusM;
        GravityMs2 = gravity > 0 ? gravity : ColonySurfacePatch.DefaultGravityMs2;
        HasAir = air;
        WaterShare = Math.Clamp(waterShare, 0, 1);
        RockDiameterM = rockDiameterM;
        SpeedMs = speedMs;
        AngleDeg = Math.Clamp(angleDeg, 5, 90);
        FromBearingDeg = ((fromBearingDeg % 360) + 360) % 360;
        EnergyMt = fx.EnergyMt;

        // An air burst opens no crater: a millimetre stands in, so the timing below stays finite.
        TransientRadiusM = burst ? 1e-3 : Math.Max(crater.TransientDiameterM / 2, rockDiameterM / 2);
        FinalRadiusM = Math.Max(crater.FinalDiameterM / 2, TransientRadiusM);
        CraterRadiusM = crater.RadiusM;
        RimZoneRadiusM = crater.RimZoneRadiusM;
        CraterFormS = Math.Sqrt(2 * TransientRadiusM / GravityMs2);
        CraterCollapseS = (2 * FinalRadiusM >= DS.ImpactEffectConstants.ComplexCraterDiameterM ? 1.0 : 0.5) * CraterFormS;
        double dtc = 2 * TransientRadiusM, dfr = 2 * FinalRadiusM;
        TransientDepthM = dtc / (2 * Math.Sqrt(2));
        TransientRimM = dtc / 14.1;
        FinalDepthM = Math.Min(TransientDepthM, dfr >= DS.ImpactEffectConstants.ComplexCraterDiameterM ? 400 * Math.Pow(dfr / 1000, 0.3) : 0.2 * dfr);
        FinalRimM = Math.Min(TransientRimM, 0.07 * Math.Pow(dtc, 4) / Math.Pow(dfr, 3));
        // Below DamageSim3D's floors (ColonyImpact.CraterScalingMinSpeedMs): slower than its fireball floor, no fireball and no heat;
        // less than its blast floor, the blast reaches as far as Pulsar's simple blast kills (GroundStrike.LethalAreaM2).
        bool fireball = !(groundSpeedMs < ColonyImpact.FireballMinSpeedMs);
        double energyJ = fx.EnergyMt * ColonyImpact.JPerMt;
        FireballRadiusM = fireball ? Math.Max(fx.FireballRadiusM, rockDiameterM / 2) : rockDiameterM / 2;
        ThermalPulseS = fx.MaxRadiationTimeS > 0 && double.IsFinite(fx.MaxRadiationTimeS) ? fx.MaxRadiationTimeS : FireballRadiusM / Math.Max(speedMs, 1);
        BurnRadiusM = fireball ? Math.Max(Finite(radii.SecondDegreeBurnsM), FireballRadiusM) : 0;
        FireRadiusM = fireball ? Math.Min(Finite(radii.PlywoodIgnitesM), BurnRadiusM) : 0;
        double half = Math.PI * radiusM;
        double blastReach = energyJ < ColonyImpact.BlastMinEnergyJ ? Math.Sqrt(Pulsar4X.Weapons.GroundStrike.LethalAreaM2(energyJ) / Math.PI) : Finite(radii.WindowsShatterM);
        BlastFadeRadiusM = air ? Math.Min(Math.Max(blastReach, FinalRadiusM), half) : 0;
        EjectaFadeRadiusM = burst ? 0 : Math.Min(Math.Max(Finite(radii.EjectaTenCentimetresM), 1.5 * FinalRadiusM), 0.9 * half);
        SeismicFadeRadiusM = Math.Min(Finite(radii.Mercalli7M), half);
        Veil = scale == CinematicScale.Planet ? veil : null;

        // ---- the blast front: shock speed from the overpressure, integrated outwards on a log grid.
        if (air)
        {
            const int n = 600;
            double r0 = Math.Max(1e-3, 0.01 * FireballRadiusM);
            _blastR = new double[n];
            _blastT = new double[n];
            _blastP = new double[n];
            for (int k = 0; k < n; k++)
            {
                // Slant distances from the burst point (from the impact point on the ground: the same).
                _blastR[k] = r0 * Math.Pow(half / r0, (double)k / (n - 1));
                _blastP[k] = Finite(fx.OverpressurePa(_blastR[k]));
                if (k > 0)
                {
                    double mid = Math.Sqrt(_blastR[k - 1] * _blastR[k]);
                    _blastT[k] = _blastT[k - 1] + (_blastR[k] - _blastR[k - 1]) / ShockSpeedMs(Finite(fx.OverpressurePa(mid)));
                }
            }
        }
        else
            _blastR = _blastT = _blastP = Array.Empty<double>();

        // ---- the sites and when the fronts reach them.
        double firstBurn = fx.ScaledThermalThreshold(DS.ImpactEffectConstants.FirstDegreeBurn1Mt);
        var sites = new List<CinematicSite>(cells.Count);
        foreach (var c in cells)
        {
            var f = c.Fate;
            double d = f.DistanceM;
            // A front reaches the cell at its nearest edge, not its middle: a rod that lands on a big hall cuts into it at once.
            double b = c.BearingDeg * Math.PI / 180;
            double outEast = Math.Max(0, Math.Abs(d * Math.Sin(b)) - c.HalfEastM), outNorth = Math.Max(0, Math.Abs(d * Math.Cos(b)) - c.HalfNorthM);
            double near = Math.Sqrt(outEast * outEast + outNorth * outNorth);
            double first = double.PositiveInfinity;
            if (near <= RimZoneRadiusM)
                first = Math.Min(first, CraterArrivalS(near));
            if (f.EjectaM >= DamagingEjectaM)
                first = Math.Min(first, EjectaArrivalS(near));
            if (air && f.OverpressurePa >= DS.ImpactEffectConstants.WindowsShatterPa)
                first = Math.Min(first, BlastArrivalS(near));
            if (f.ThermalJPerM2 >= firstBurn)
                first = Math.Min(first, ThermalArrivalS(near));
            if (f.Mercalli >= DamagingMercalli)
                first = Math.Min(first, SeismicArrivalS(near));
            double cause = string.IsNullOrEmpty(f.Cause) ? first : ArrivalS(f.Cause, d);
            if (!double.IsFinite(cause))
                cause = first;
            double causeReaches = string.IsNullOrEmpty(f.Cause) ? first : ArrivalS(f.Cause, near);
            if (!double.IsFinite(causeReaches))
                causeReaches = cause;
            bool damaged = f.Destroyed > 0 || f.HealthAfter < f.HealthBefore;
            double destroyedAt = f.Destroyed > 0 && double.IsFinite(cause) ? cause : double.PositiveInfinity;
            double damagedAt = damaged ? Math.Min(first, causeReaches) : double.PositiveInfinity;
            if (damaged && !double.IsFinite(damagedAt))
                damagedAt = 0;
            if (f.Destroyed > 0 && !double.IsFinite(destroyedAt))
                destroyedAt = damagedAt;
            sites.Add(new CinematicSite(c.Colony, f.Name, f.Kind, d, c.BearingDeg, c.HalfEastM, c.HalfNorthM, c.HeightM, f.SlotIds.Count, f.Destroyed,
                damaged, f.Cause, damagedAt, destroyedAt));
        }
        Sites = sites;

        // ---- the phases in real time.
        // A planet-scale rock starts 1.5 radii out, so the opening view (the whole planet from the rock's side) has it in front of the planet.
        // A regional cinematic starts above the air, so the rock is seen to enter it.
        double startHeight = Math.Max(RegionalStartHeightM, 1.15 * (entry?.Air.TopM ?? 0));
        double startS = scale == CinematicScale.Planet ? 1.5 * radiusM : Math.Max(startHeight - BurstAltitudeM, 0) / Math.Sin(AngleDeg * Math.PI / 180);
        StartRealS = RealAtPath(startS);
        double flashEnd = Math.Max(4 * ThermalPulseS, 1e-3);
        double craterEnd = Math.Max(CraterFormS + CraterCollapseS, 2 * flashEnd);
        double latestSite = sites.SelectMany(s => new[] { s.DamagedAtS, s.DestroyedAtS }).Where(double.IsFinite).DefaultIfEmpty(0).Max();
        double cap = scale == CinematicScale.Planet ? 0.5 * half : half;
        double frontsEnd = Math.Max(1.5 * craterEnd, 1.15 * latestSite);
        if (air)
            frontsEnd = Math.Max(frontsEnd, BlastArrivalS(Math.Min(BlastFadeRadiusM, cap)));
        if (!burst)
            frontsEnd = Math.Max(frontsEnd, EjectaArrivalS(Math.Min(EjectaFadeRadiusM, cap)));
        double veilEnd = frontsEnd;
        if (Veil != null)
        {
            double cover = EjectaFlightS(0.9 * half, radiusM, GravityMs2);
            VeilCoverS = Math.Max(double.IsFinite(cover) ? cover : 6 * 3600, 1.5 * frontsEnd);
            veilEnd = VeilCoverS;
        }
        EndRealS = veilEnd;

        _epsBefore = Math.Max(1e-3, flashEnd / 4);
        _eps = Math.Max(1e-4, ThermalPulseS);
        var budget = scale == CinematicScale.Planet ? PlanetBudget : scale == CinematicScale.Local ? LocalBudget : RegionalBudget;
        var bounds = new[] { StartRealS, 0, flashEnd, craterEnd, frontsEnd, veilEnd };
        var phases = new List<CinematicPhase>();
        double play = 0;
        for (int i = 0; i < 5; i++)
        {
            if (i == 4 && Veil == null)
                continue;
            string name = burst && i == 2 ? BurstPhase : burst && i == 3 ? BurstFronts : PhaseNames[i];
            phases.Add(new CinematicPhase(name, bounds[i], bounds[i + 1], play, play + budget[i]));
            play += budget[i];
        }
        phases.Add(new CinematicPhase(PhaseNames[5], EndRealS, EndRealS, play, play + budget[5]));
        play += budget[5];
        // Never over the limit (the budgets keep under it; this only guards a future change of them).
        if (play > MaxTotalS)
        {
            double k = MaxTotalS / play;
            phases = phases.Select(p => p with { PlayStartS = p.PlayStartS * k, PlayEndS = p.PlayEndS * k }).ToList();
            play = MaxTotalS;
        }
        Phases = phases;
        TotalS = play;

        // ---- the follow camera's scale.
        double farthestSite = sites.Where(s => s.Damaged).Select(s => s.DistanceM + Math.Max(s.HalfEastM, s.HalfNorthM)).DefaultIfEmpty(0).Max();
        double siteSpan = sites.Select(s => s.DistanceM + Math.Max(s.HalfEastM, s.HalfNorthM)).DefaultIfEmpty(0).Max();
        if (scale == CinematicScale.Planet)
        {
            CloseM = Math.Max(4 * FinalRadiusM, 20_000);
            FarM = StartM = 3.5 * radiusM;
            PitchCloseDeg = Math.Clamp(AngleDeg + 10, 30, 60);
            PitchFarDeg = 89.5;
            PitchStartDeg = 65;
        }
        else
        {
            CloseM = scale == CinematicScale.Local ? Math.Max(8 * FinalRadiusM, 150)
                : Math.Max(Math.Max(4 * FinalRadiusM, 1.3 * Math.Min(siteSpan, 20 * FinalRadiusM)), 1500);
            // Over an air burst the camera stands back far enough to see the burst over the ground.
            if (burst)
                CloseM = Math.Max(CloseM, 2.5 * BurstAltitudeM);
            FarM = Math.Max(Math.Max(3 * CameraFrontM(frontsEnd), 3 * farthestSite), 4 * CloseM);
            StartM = Math.Max(1.6 * startS, 3 * CloseM);
            PitchCloseDeg = Math.Clamp(AngleDeg + 10, 30, 55);
            PitchFarDeg = 65;
            PitchStartDeg = 60;
        }
    }

    static double Finite(double v) => double.IsFinite(v) && v > 0 ? v : 0;

    /// <summary>
    /// The cinematic of an impact whose damage DamageSim3D's colony model has worked out (<paramref name="ctx"/>, <paramref name="crater"/>,
    /// each cell's <see cref="InstallationFate"/>). Nothing here changes those results.
    /// </summary>
    /// <remarks>
    /// <paramref name="speedMs"/> and <paramref name="rockDiameterM"/> are the rock's as it comes in (at the top of the air);
    /// <paramref name="entry"/> its fall through the air, <paramref name="burstAltitudeM"/> the height it burst at (0: it reached the
    /// ground). <paramref name="ctx"/> is what DamageSim3D was given (the rock after the air). <paramref name="groundSpeedMs"/> is the speed
    /// of what reaches the ground, for DamageSim3D's fireball floor (<see cref="ColonyImpact.FireballMinSpeedMs"/>); NaN: no floor.
    /// </remarks>
    public static ImpactCinematic Build(string title, CinematicScale scale, DS.ColonyImpactContext ctx, ColonyCrater crater, string bodyName, double bodyRadiusM,
        double gravityMs2, bool air, double waterShare, double rockDiameterM, double speedMs, double angleDeg, double fromBearingDeg,
        IReadOnlyList<CinematicCell> cells, CinematicVeil? veil = null, AtmosphericEntry? entry = null, double burstAltitudeM = 0, string noun = "rock",
        bool beam = false, double groundSpeedMs = double.NaN, Pulsar4X.Api.Surfaces.BodySurface? surface = null, ColonySurfacePatch? patch = null,
        CraterSection? section = null)
        => new(title, scale, ctx, crater, bodyName, bodyRadiusM, gravityMs2, air, waterShare, rockDiameterM, speedMs, angleDeg, fromBearingDeg, cells, veil,
            entry, burstAltitudeM, groundSpeedMs) { Noun = noun, IsBeam = beam, Surface = surface, Patch = patch, Section = section };

    // ================================================================ physics timing

    /// <summary>Speed of a shock of <paramref name="overpressurePa"/> into still air (Rankine-Hugoniot, γ <see cref="AirGamma"/>; verify).</summary>
    public static double ShockSpeedMs(double overpressurePa)
        => DS.ImpactEffectConstants.SoundSpeedAir
           * Math.Sqrt(1 + (AirGamma + 1) / (2 * AirGamma) * Math.Max(0, overpressurePa) / DS.ImpactEffectConstants.AmbientPressurePa);

    /// <summary>
    /// Flight time of ejecta launched at 45° from the impact point that land <paramref name="distanceM"/> away along the surface of a body
    /// of <paramref name="radiusM"/> and surface gravity <paramref name="gravityMs2"/>: an arc of a Kepler ellipse, no air (verify). Its
    /// launch speed is Collins et al. 2005's, v² = 2gR tan(Δ/2) / (1 + tan(Δ/2)), Δ the range angle. Short hops: √(2d/g). Infinite at
    /// the antipode (it takes escape speed).
    /// </summary>
    public static double EjectaFlightS(double distanceM, double radiusM, double gravityMs2)
    {
        if (!(distanceM > 0))
            return 0;
        double h = distanceM / radiusM / 2;
        if (h >= Math.PI / 2 - 1e-9)
            return double.PositiveInfinity;
        double c = Math.Cos(h), s = Math.Sin(h);
        double e = 1 / (c + s);
        double oneMinusE = (s - 2 * Math.Sin(h / 2) * Math.Sin(h / 2)) / (c + s);
        double a = radiusM * (s / (c + s)) / (oneMinusE * (1 + e));
        double n = Math.Sqrt(gravityMs2 * radiusM * radiusM / (a * a * a));
        // Launch and landing lie either side of the apoapsis; δ is the eccentric anomaly from launch to it.
        double delta = 2 * Math.Atan(Math.Tan(h / 2) / Math.Sqrt(oneMinusE / (1 + e)));
        return 2 * (delta + e * Math.Sin(delta)) / n;
    }

    /// <summary>From the point under an air burst along the ground to the burst point (the same distance for a ground impact).</summary>
    double Slant(double distanceM) => BurstAltitudeM > 0 ? Math.Sqrt(distanceM * distanceM + BurstAltitudeM * BurstAltitudeM) : distanceM;

    /// <summary>The air blast reaches <paramref name="distanceM"/> along the ground (infinite with no air).</summary>
    public double BlastArrivalS(double distanceM) => SlantBlastArrivalS(Slant(distanceM));

    double SlantBlastArrivalS(double distanceM)
    {
        if (_blastR.Length == 0)
            return double.PositiveInfinity;
        if (distanceM <= _blastR[0])
            return distanceM / ShockSpeedMs(_blastP[0]);
        int k = Array.BinarySearch(_blastR, distanceM);
        if (k >= 0)
            return _blastT[k];
        k = ~k;
        if (k >= _blastR.Length)
            return _blastT[^1] + (distanceM - _blastR[^1]) / DS.ImpactEffectConstants.SoundSpeedAir;
        double u = (distanceM - _blastR[k - 1]) / (_blastR[k] - _blastR[k - 1]);
        return _blastT[k - 1] + u * (_blastT[k] - _blastT[k - 1]);
    }

    /// <summary>How far along the ground the air blast has gone at <paramref name="realS"/> after the impact (0 with no air, or before it reaches the ground under a burst).</summary>
    public double BlastFrontAt(double realS)
    {
        double r = SlantBlastFrontAt(realS);
        return BurstAltitudeM > 0 ? Math.Sqrt(Math.Max(0, r * r - BurstAltitudeM * BurstAltitudeM)) : r;
    }

    /// <summary>The air blast's radius from the burst point (or the impact point) at <paramref name="realS"/>.</summary>
    public double SlantBlastFrontAt(double realS)
    {
        if (_blastR.Length == 0 || realS <= 0)
            return 0;
        if (realS >= _blastT[^1])
            return _blastR[^1];
        int k = Array.BinarySearch(_blastT, realS);
        if (k >= 0)
            return _blastR[k];
        k = ~k;
        if (k == 0)
            return realS * ShockSpeedMs(_blastP[0]);
        double u = (realS - _blastT[k - 1]) / (_blastT[k] - _blastT[k - 1]);
        return _blastR[k - 1] + u * (_blastR[k] - _blastR[k - 1]);
    }

    /// <summary>DamageSim3D's overpressure at <paramref name="distanceM"/> along the ground, from the table (0 with no air).</summary>
    public double OverpressureAt(double distanceM)
    {
        distanceM = Slant(distanceM);
        if (_blastR.Length == 0)
            return 0;
        if (distanceM <= _blastR[0])
            return _blastP[0];
        int k = Array.BinarySearch(_blastR, distanceM);
        if (k >= 0)
            return _blastP[k];
        k = ~k;
        return k >= _blastR.Length ? _blastP[^1] : _blastP[k - 1] + (distanceM - _blastR[k - 1]) / (_blastR[k] - _blastR[k - 1]) * (_blastP[k] - _blastP[k - 1]);
    }

    /// <summary>Ejecta land at <paramref name="distanceM"/>: inside the transient crater, when the crater opens there; outside, its flight time.</summary>
    public double EjectaArrivalS(double distanceM)
        => AirBurst ? double.PositiveInfinity : distanceM <= TransientRadiusM ? CraterArrivalS(distanceM) : EjectaFlightS(distanceM, BodyRadiusM, GravityMs2);

    /// <summary>The outermost ejecta landing at <paramref name="realS"/> after the impact.</summary>
    public double EjectaFrontAt(double realS)
    {
        if (realS <= 0 || AirBurst)
            return 0;
        double lo = TransientRadiusM, hi = 0.999 * Math.PI * BodyRadiusM;
        if (EjectaArrivalS(lo) >= realS)
            return Math.Min(CraterRadiusAt(realS), lo);
        if (EjectaArrivalS(hi) <= realS)
            return hi;
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (EjectaArrivalS(mid) <= realS)
                lo = mid;
            else
                hi = mid;
        }
        return lo;
    }

    /// <summary>DamageSim3D's seismic arrival time.</summary>
    public double SeismicArrivalS(double distanceM) => DS.ImpactEffects.SeismicArrivalS(distanceM);

    public double SeismicFrontAt(double realS) => realS <= 0 ? 0 : realS * DS.ImpactEffectConstants.SeismicSpeed;

    /// <summary>The fireball's radius at <paramref name="realS"/>: grows evenly to its full radius by the time of greatest radiation (verify).</summary>
    public double FireballRadiusAt(double realS) => realS <= 0 ? 0 : FireballRadiusM * Math.Min(1, realS / ThermalPulseS);

    /// <summary>
    /// The ground the fireball lights at <paramref name="realS"/>: out to its horizon (√(2 R r_f), Collins), at most the burn radius.
    /// An air burst's fireball is up in the air and sees the ground round it at once; its heat ring grows as √t to the burn radius by
    /// the time of greatest radiation (cosmetic; verify).
    /// </summary>
    public double ThermalFrontAt(double realS)
    {
        if (AirBurst)
            return realS <= 0 ? 0 : BurnRadiusM * Math.Sqrt(Math.Min(1, realS / ThermalPulseS));
        double rf = FireballRadiusAt(realS);
        return Math.Min(BurnRadiusM, Math.Max(rf, Math.Sqrt(2 * BodyRadiusM * rf)));
    }

    /// <summary>The fireball first lights <paramref name="distanceM"/> (the inverse of <see cref="ThermalFrontAt"/>).</summary>
    public double ThermalArrivalS(double distanceM) => AirBurst
        ? ThermalPulseS * Math.Min(1, distanceM * distanceM / (BurnRadiusM * BurnRadiusM))
        : ThermalPulseS * Math.Min(1, distanceM * distanceM / (2 * BodyRadiusM * FireballRadiusM));

    /// <summary>How strongly the heat pulse shines at <paramref name="realS"/>, 0..1: full until the time of greatest radiation, then fading (cosmetic).</summary>
    public double ThermalGlowAt(double realS) => realS <= 0 ? 0 : realS <= ThermalPulseS ? 1 : Math.Exp(-(realS - ThermalPulseS) / (2 * ThermalPulseS));

    /// <summary>
    /// How bright the fireball itself is drawn at <paramref name="realS"/>, 0..1: full while it grows to the time of greatest radiation,
    /// then fading over half that time again (cosmetic; the heat on the ground fades more slowly, <see cref="ThermalGlowAt"/>).
    /// </summary>
    public double FireballGlowAt(double realS) => realS <= 0 ? 0 : realS <= ThermalPulseS ? 1 : Math.Exp(-(realS - ThermalPulseS) / (0.5 * ThermalPulseS));

    /// <summary>The crater's depth below the ground at <paramref name="realS"/>: the transient bowl's shape while it opens, then easing to the final depth as it collapses.</summary>
    public double CraterDepthAt(double realS)
    {
        if (realS <= 0)
            return 0;
        if (realS < CraterFormS)
            return TransientDepthM * Math.Pow(realS / CraterFormS, 0.4);
        double u = CraterCollapseS > 0 ? Math.Clamp((realS - CraterFormS) / CraterCollapseS, 0, 1) : 1;
        return TransientDepthM + (FinalDepthM - TransientDepthM) * Smooth(u);
    }

    /// <summary>The rim's height above the ground at <paramref name="realS"/>, like <see cref="CraterDepthAt"/>.</summary>
    public double RimHeightAt(double realS)
    {
        if (realS <= 0)
            return 0;
        if (realS < CraterFormS)
            return TransientRimM * Math.Pow(realS / CraterFormS, 0.4);
        double u = CraterCollapseS > 0 ? Math.Clamp((realS - CraterFormS) / CraterCollapseS, 0, 1) : 1;
        return TransientRimM + (FinalRimM - TransientRimM) * Smooth(u);
    }

    /// <summary>
    /// The ground's height at <paramref name="distanceM"/> from the impact point at <paramref name="realS"/> (for drawing): a parabolic bowl
    /// inside the crater rising to the rim, and the rim falling off outside it as (r / d)³, like the ejecta blanket (verify).
    /// </summary>
    public double GroundHeightAt(double realS, double distanceM)
    {
        double r = CraterRadiusAt(realS);
        if (!(r > 0))
            return 0;
        double depth = CraterDepthAt(realS), rim = RimHeightAt(realS);
        if (distanceM <= r)
            return -depth + (depth + rim) * (distanceM / r) * (distanceM / r);
        double q = r / distanceM;
        return rim * q * q * q;
    }

    /// <summary>The slope d(height)/d(distance) of <see cref="GroundHeightAt"/>, for shading.</summary>
    public double GroundSlopeAt(double realS, double distanceM)
    {
        double r = CraterRadiusAt(realS);
        if (!(r > 0))
            return 0;
        double depth = CraterDepthAt(realS), rim = RimHeightAt(realS);
        if (distanceM <= r)
            return 2 * (depth + rim) * distanceM / (r * r);
        double q = r / distanceM;
        return -3 * rim * q * q * q / distanceM;
    }

    /// <summary>The top of the rising plume of vapour and dust over the crater at <paramref name="realS"/> (cosmetic: it climbs to one and a half fireball radii, slowing, over the crater's forming time).</summary>
    public double PlumeHeightAt(double realS)
    {
        if (realS <= 0)
            return 0;
        double top = Math.Max(1.5 * FireballRadiusM, 3 * TransientRadiusM);
        double tau = Math.Max(2 * ThermalPulseS, 0.3 * CraterFormS);
        return top * (1 - Math.Exp(-realS / tau));
    }

    /// <summary>The crater's radius at <paramref name="realS"/>: opening as t^0.4 to the transient crater, then widening to the final one.</summary>
    public double CraterRadiusAt(double realS)
    {
        if (realS <= 0)
            return 0;
        if (realS < CraterFormS)
            return TransientRadiusM * Math.Pow(realS / CraterFormS, 0.4);
        double u = CraterCollapseS > 0 ? Math.Clamp((realS - CraterFormS) / CraterCollapseS, 0, 1) : 1;
        return TransientRadiusM + (FinalRadiusM - TransientRadiusM) * Smooth(u);
    }

    /// <summary>The crater reaches <paramref name="distanceM"/>; beyond the final crater (the collapsed rim), when the collapse ends.</summary>
    public double CraterArrivalS(double distanceM)
    {
        if (distanceM <= TransientRadiusM)
            return CraterFormS * Math.Pow(Math.Max(distanceM, 0) / TransientRadiusM, 2.5);
        if (distanceM >= FinalRadiusM || FinalRadiusM <= TransientRadiusM)
            return CraterFormS + CraterCollapseS;
        double want = (distanceM - TransientRadiusM) / (FinalRadiusM - TransientRadiusM), lo = 0, hi = 1;
        for (int i = 0; i < 50; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (Smooth(mid) < want)
                lo = mid;
            else
                hi = mid;
        }
        return CraterFormS + CraterCollapseS * 0.5 * (lo + hi);
    }

    /// <summary>When the front of <paramref name="cause"/> (a <see cref="InstallationFate.Cause"/>) reaches <paramref name="distanceM"/>.</summary>
    public double ArrivalS(string cause, double distanceM) => cause switch
    {
        "crater" => CraterArrivalS(distanceM),
        "ejecta" => EjectaArrivalS(distanceM),
        "airblast" => BlastArrivalS(distanceM),
        "thermal" => ThermalArrivalS(distanceM),
        "seismic" => SeismicArrivalS(distanceM),
        _ => double.PositiveInfinity,
    };

    /// <summary>The veil's edge at <paramref name="realS"/>: it rides the ejecta front, scaled to reach the antipode by <see cref="VeilCoverS"/> (verify).</summary>
    public double VeilFrontAt(double realS)
        => Veil == null || realS <= 0 ? 0 : Math.Min(Math.PI * BodyRadiusM, EjectaFrontAt(realS) / 0.9);

    /// <summary>How dark the veil is once it has spread: 1 - e^-τ of the aftermath's optical depth, drawn at most 0.85 so the ground still shows.</summary>
    public double VeilOpacity => Veil == null ? 0 : Math.Min(0.85, 1 - Math.Exp(-Math.Max(0, Veil.OpticalDepth)));

    // ================================================================ playback

    static double Smooth(double u) => u * u * (3 - 2 * u);

    /// <summary>Warped time: playback moves evenly in this within a phase.</summary>
    double Warp(double realS) => realS >= 0 ? Math.Log(1 + realS / _eps) : -Math.Log(1 - realS / _epsBefore);

    double Unwarp(double g) => g >= 0 ? _eps * (Math.Exp(g) - 1) : -_epsBefore * (Math.Exp(-g) - 1);

    /// <summary>Real seconds from the impact shown at <paramref name="playS"/> into the playback.</summary>
    public double RealAt(double playS)
    {
        if (playS <= 0)
            return StartRealS;
        foreach (var p in Phases)
        {
            if (playS > p.PlayEndS || p.PlayEndS <= p.PlayStartS)
                continue;
            double u = (playS - p.PlayStartS) / (p.PlayEndS - p.PlayStartS);
            double ga = Warp(p.RealStartS), gb = Warp(p.RealEndS);
            return Math.Clamp(Unwarp(ga + u * (gb - ga)), p.RealStartS, p.RealEndS);
        }
        return EndRealS;
    }

    /// <summary>Playback seconds at which real time <paramref name="realS"/> is shown.</summary>
    public double PlayAt(double realS)
    {
        if (realS <= StartRealS)
            return 0;
        foreach (var p in Phases)
        {
            if (realS > p.RealEndS || p.RealEndS <= p.RealStartS)
                continue;
            double ga = Warp(p.RealStartS), gb = Warp(p.RealEndS);
            return p.PlayStartS + (Warp(realS) - ga) / (gb - ga) * (p.PlayEndS - p.PlayStartS);
        }
        return Phases.Count > 0 ? Phases[^1].PlayStartS : TotalS;
    }

    /// <summary>Real seconds per playback second at <paramref name="playS"/> (0 while the end is held).</summary>
    public double RealRateAt(double playS)
    {
        var p = PhaseAt(playS);
        if (p.RealEndS <= p.RealStartS || p.PlayEndS <= p.PlayStartS)
            return 0;
        double t = RealAt(playS);
        double dtdg = t >= 0 ? t + _eps : -t + _epsBefore;
        return dtdg * (Warp(p.RealEndS) - Warp(p.RealStartS)) / (p.PlayEndS - p.PlayStartS);
    }

    public CinematicPhase PhaseAt(double playS)
    {
        foreach (var p in Phases)
            if (playS < p.PlayEndS)
                return p;
        return Phases[^1];
    }

    /// <summary>
    /// How far along its path the rock still has to go at <paramref name="realS"/> (before the impact or burst): at its own speed above
    /// the air, then as <see cref="Entry"/> slows it.
    /// </summary>
    public double PathAt(double realS)
    {
        if (realS >= 0)
            return 0;
        if (Entry == null)
            return -realS * SpeedMs;
        double top = Entry.Samples[0].TimeS;
        return realS <= top ? Entry.PathM + (top - realS) * SpeedMs : Entry.At(realS).PathM;
    }

    /// <summary>The time (≤ 0) at which the rock has <paramref name="pathM"/> of its path left (the inverse of <see cref="PathAt"/>).</summary>
    public double RealAtPath(double pathM)
    {
        if (Entry == null)
            return -pathM / Math.Max(SpeedMs, 1);
        if (pathM >= Entry.PathM)
            return Entry.Samples[0].TimeS - (pathM - Entry.PathM) / Math.Max(SpeedMs, 1);
        var samples = Entry.Samples;
        for (int i = 1; i < samples.Count; i++)
            if (samples[i].PathM <= pathM)
            {
                var a = samples[i - 1];
                var b = samples[i];
                double u = (a.PathM - pathM) / Math.Max(a.PathM - b.PathM, 1e-9);
                return a.TimeS + u * (b.TimeS - a.TimeS);
            }
        return 0;
    }

    /// <summary>The rock in the air at <paramref name="realS"/>: its speed, size, ram pressure, heating and whether it has broken up; null above the air or after the impact.</summary>
    public EntrySample? EntryAt(double realS)
        => Entry == null || realS < Entry.Samples[0].TimeS || realS > 0 ? null : Entry.At(realS);

    /// <summary>The direction the rock comes from, a unit vector up along its path, impact frame.</summary>
    public Vec3d PathDirection
    {
        get
        {
            double a = AngleDeg * Math.PI / 180, b = FromBearingDeg * Math.PI / 180;
            return new Vec3d(Math.Cos(a) * Math.Sin(b), Math.Cos(a) * Math.Cos(b), Math.Sin(a));
        }
    }

    /// <summary>Where the fall ends: the impact point, or the burst point above it.</summary>
    public Vec3d EndPoint => new(0, 0, BurstAltitudeM);

    /// <summary>
    /// The rock's centre at <paramref name="realS"/> (before the impact), impact frame: in the air on its curved path (<see cref="Entry"/>'s
    /// height and distance over the ground still to go), above it on a straight line at the entry angle; with no air, a straight line.
    /// </summary>
    public Vec3d RockAt(double realS)
    {
        var lift = PathDirection * (AirBurst ? 0 : RockDiameterM / 2);
        if (Entry == null || realS >= 0)
            return EndPoint + PathDirection * PathAt(realS) + lift;
        var flat = new Vec3d(PathDirection.X, PathDirection.Y, 0);
        flat = flat.Length > 1e-9 ? flat.Normalized() : Vec3d.Zero;
        Vec3d InAir(EntrySample x) => new Vec3d(0, 0, x.AltitudeM) + flat * x.DownrangeM;
        double top = Entry.Samples[0].TimeS;
        if (realS <= top)
            return InAir(Entry.Samples[0]) + PathDirection * (PathAt(realS) - Entry.PathM) + lift;
        return InAir(Entry.At(realS)) + lift;
    }

    /// <summary>The front the follow camera keeps in view at <paramref name="realS"/>: the fireball, the crater, the air blast and the ejecta landing, each while it is drawn.</summary>
    public double CameraFrontM(double realS)
    {
        if (realS <= 0)
            return 0;
        // The fireball counts half again its radius while it shines, so it never fills the view; once it fades the camera comes back in.
        double r = Math.Max(CraterRadiusAt(realS), 1.5 * FireballRadiusAt(realS) * FireballGlowAt(realS));
        if (HasAir)
            r = Math.Max(r, Math.Min(BlastFrontAt(realS), 1.1 * BlastFadeRadiusM));
        return Math.Max(r, Math.Min(EjectaFrontAt(realS), EjectaFadeRadiusM));
    }

    static double SoftMax(double a, double b) => Math.Pow(Math.Pow(a, 4) + Math.Pow(b, 4), 0.25);

    static double SoftMin(double a, double b) => 1 / SoftMax(1 / a, 1 / b);

    /// <summary>
    /// The follow camera at <paramref name="playS"/>: before the impact it rides above the rock and <see cref="SideOnDeg"/> round from
    /// behind it, so a slanting path reads as a slant on the screen and not as a streak straight down; its distance shrinking with
    /// the rock's, Google Earth style on a log scale, from the planet (or the region) to <see cref="CloseM"/>; after it, it pulls back to keep
    /// three times the spreading front's radius in view; a planet-scale cinematic ends looking at the whole planet while the veil spreads.
    /// <see cref="CinematicCameraStyle.Isometric"/> (the default) eases from the approach's tilt to <see cref="IsometricPitchDeg"/> as it
    /// comes in and keeps that tilt from the impact to the end, the planet included (from 3.5 radii it frames the whole planet at any
    /// tilt, but the impact site would sit on the upper limb, so past 1.2 radii out it eases to <see cref="IsometricPlanetPitchDeg"/>);
    /// <see cref="CinematicCameraStyle.TopDown"/> swings up to look straight down as it pulls
    /// back, as the first version did.
    /// </summary>
    public CinematicCamera CameraAt(double playS, CinematicCameraStyle style = CinematicCameraStyle.Isometric)
    {
        double t = RealAt(playS);
        var veil = Phases.FirstOrDefault(p => p.Name == PhaseNames[4]);
        double d;
        if (t < 0)
            // Riding in with the rock, far enough back to keep it in the middle of the view even while the air slows it.
            d = SoftMax(CloseM, Math.Max(StartM * t / StartRealS, 3 * (RockAt(t) * 0.5).Length));
        else if (veil != null && playS > veil.PlayStartS)
        {
            double d0 = SoftMin(SoftMax(CloseM, 3 * CameraFrontM(veil.RealStartS)), FarM);
            double u = Smooth(Math.Clamp((playS - veil.PlayStartS) / (veil.PlayEndS - veil.PlayStartS), 0, 1));
            d = Math.Exp(Math.Log(d0) + u * (Math.Log(FarM) - Math.Log(d0)));
        }
        else
            d = SoftMin(SoftMax(CloseM, 3 * CameraFrontM(t)), FarM);

        double top = Math.Max(FarM, StartM);
        double s = Smooth(Math.Clamp((Math.Log(d) - Math.Log(CloseM)) / (Math.Log(top) - Math.Log(CloseM)), 0, 1));
        double pitch = style == CinematicCameraStyle.TopDown
            ? PitchCloseDeg + s * ((t < 0 ? PitchStartDeg : PitchFarDeg) - PitchCloseDeg)
            : t < 0 ? IsometricPitchDeg + s * (PitchStartDeg - IsometricPitchDeg) : IsometricPitchDeg;
        // Close in, the isometric camera flattens towards the horizon: from its usual tilt FlattenSpan times out, to the low tilt at CloseM.
        if (style == CinematicCameraStyle.Isometric)
            pitch -= FlattenAt(d) * (IsometricPitchDeg - IsometricLowPitchDeg);
        double after = Math.Clamp((playS - PlayAt(0)) / Math.Max(TotalS - PlayAt(0), 1e-9), 0, 1);
        double yaw = FromBearingDeg + SideOnDeg + 20 * after;
        // Close in, the camera looks between the rock and the impact point; pulled back past 1.2 radii (so the eye stays well above the
        // ground), at the planet's centre (planet scale).
        // Over an air burst it looks halfway up to the burst (where it looked as the rock got there).
        var focus = t < 0 ? RockAt(t) * 0.5 : new Vec3d(0, 0, 0.5 * BurstAltitudeM);
        double w = Scale == CinematicScale.Planet && top > 1.2 * BodyRadiusM
            ? Smooth(Math.Clamp((Math.Log(d) - Math.Log(1.2 * BodyRadiusM)) / (Math.Log(top) - Math.Log(1.2 * BodyRadiusM)), 0, 1)) : 0;
        var target = focus * (1 - w) + new Vec3d(0, 0, -BodyRadiusM) * w;
        if (style == CinematicCameraStyle.Isometric && t >= 0)
            pitch += w * (IsometricPlanetPitchDeg - IsometricPitchDeg);
        // Never into the ground: the eye stays above the crater's rim (drawn at up to 2.5 times its height) and the buildings.
        if (style == CinematicCameraStyle.Isometric)
            pitch = ClearPitch(target, d, yaw, pitch, t);
        return new CinematicCamera(target, d, yaw, pitch);
    }

    /// <summary>How much of the isometric camera's flattening applies at <paramref name="distanceM"/>, 0..1: all at <see cref="CloseM"/>, none <see cref="FlattenSpan"/> times out.</summary>
    public double FlattenAt(double distanceM)
        => 1 - Smooth(Math.Clamp(Math.Log(Math.Max(distanceM, CloseM) / CloseM) / Math.Log(FlattenSpan), 0, 1));

    /// <summary>The eye's height above the drawn ground (the crater lifted 2.5 times, buildings up to 60 m) for a camera at <paramref name="pitchDeg"/>.</summary>
    public double EyeClearanceM(Vec3d target, double distanceM, double yawDeg, double pitchDeg, double realS)
    {
        double p = pitchDeg * Math.PI / 180, y = yawDeg * Math.PI / 180;
        var eye = target + new Vec3d(Math.Cos(p) * Math.Sin(y), Math.Cos(p) * Math.Cos(y), Math.Sin(p)) * distanceM;
        var up = eye - new Vec3d(0, 0, -BodyRadiusM);
        double ground = Math.Acos(Math.Clamp(up.Z / up.Length, -1, 1)) * BodyRadiusM;
        return up.Length - BodyRadiusM - Math.Max(2.5 * GroundHeightAt(realS, ground), 0) - 60;
    }

    /// <summary><paramref name="pitchDeg"/>, raised a degree at a time (up to <see cref="IsometricPitchDeg"/>) until the eye is clear of the ground by 5 % of the distance.</summary>
    double ClearPitch(Vec3d target, double distanceM, double yawDeg, double pitchDeg, double realS)
    {
        while (pitchDeg < IsometricPitchDeg && EyeClearanceM(target, distanceM, yawDeg, pitchDeg, realS) < 0.05 * distanceM)
            pitchDeg = Math.Min(pitchDeg + 1, IsometricPitchDeg);
        return pitchDeg;
    }

    /// <summary>A surface point <paramref name="distanceM"/> along the surface from the impact point towards <paramref name="bearingDeg"/>, raised <paramref name="heightM"/>, impact frame.</summary>
    public Vec3d SurfacePoint(double distanceM, double bearingDeg, double heightM = 0)
    {
        double phi = distanceM / BodyRadiusM, b = bearingDeg * Math.PI / 180;
        double r = BodyRadiusM + heightM, sp = Math.Sin(phi);
        // R cos φ - R without the cancellation: -2R sin²(φ/2).
        double drop = 2 * Math.Sin(phi / 2) * Math.Sin(phi / 2);
        return new Vec3d(r * sp * Math.Sin(b), r * sp * Math.Cos(b), heightM - r * drop);
    }

    /// <summary>"T-12 min 30 s", "T+0.035 s", "T+2 h 13 min": real time from the impact for the on-screen clock.</summary>
    public static string ClockText(double realS)
    {
        string sign = realS < 0 ? "T-" : "T+";
        double a = Math.Abs(realS);
        if (a < 1)
            return sign + a.ToString(a < 0.1 ? "0.000" : "0.00", System.Globalization.CultureInfo.InvariantCulture) + " s";
        if (a < 60)
            return sign + a.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
        if (a < 3600)
            return FormattableString.Invariant($"{sign}{(int)(a / 60)} min {(int)(a % 60):00} s");
        return FormattableString.Invariant($"{sign}{(int)(a / 3600)} h {(int)(a % 3600 / 60):00} min");
    }
}

using System;
using System.Collections.Generic;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using DS = DamageSim3D.Core.Planet;
using DSB = DamageSim3D.Core.Bodies;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// The doom asteroid hitting the ground, as a vertical cut through the impact point: DamageSim3D's body scene 2, the ground impact
/// (<see cref="DSB.GroundImpact"/>: Collins et al. 2005 transient and final crater, rim, breccia or fallback, melt and ejecta, closed
/// form, microseconds), drawn by its scene 3 (<see cref="DSB.ImpactCrossSection"/>) as a <see cref="CraterSection"/> for the Hit Replay's
/// Section tab. The rock is what the strike says reaches the ground (<see cref="DoomAsteroidStrike"/>: after the air), at its angle
/// and from its side, on rock of <see cref="CraterSection.RockDensityKgM3"/> under the target's gravity and radius.
/// <para>The sea over the impact point is the target's generated surface's (<see cref="OceanAt"/>; none on land): the rock is slowed
/// through it, and the crater drawn refilled. The bedrock's top is the regolith of the same point.</para>
/// <para>It replaced a damage engine run on a 1:500 scaled slice of ocean, sediment and crust (about 3 s in SandSim), whose
/// strength-regime crater times 500 stood in for the real one.</para>
/// </summary>
public static class EarthImpactSlice
{
    /// <summary>The replay's engine id.</summary>
    public const string EngineId = "damagesim3d-ground";

    /// <summary>The layers of the old slice, still the whole-planet model's (<c>PlanetModel</c>): ocean, sediment and crust, real metres.</summary>
    public const double OceanRealM = 4000;
    public const double SedimentRealM = 1000;
    public const double CrustRealM = 25000;

    /// <summary>
    /// Real metres of sea over the impact point <paramref name="up"/> (a unit direction from the target's centre on its turned
    /// surface, <see cref="Pulsar4X.Galaxy.BodyOrientation.SurfaceUp"/>) on the target's generated surface; 0 on land; <see cref="OceanRealM"/> when the target has no surface.
    /// </summary>
    public static double OceanAt(Pulsar4X.Api.Surfaces.BodySurface? surface, Vec3d up)
        => surface == null ? OceanRealM : surface.SampleAt(up.X, up.Y, up.Z).WaterDepthM;

    /// <summary>
    /// The cut through the crater of <paramref name="landed"/> (what reaches the ground) coming in from <paramref name="fromBearingDeg"/>
    /// (+x downrange), on a body of <paramref name="radiusM"/> and <paramref name="gravityMs2"/>, under <paramref name="oceanM"/> of sea
    /// and over <paramref name="regolithM"/> of regolith.
    /// </summary>
    public static CraterSection Section(ColonyImpactSpec landed, double fromBearingDeg, double radiusM, double gravityMs2, double oceanM, double regolithM)
    {
        var rock = new DS.ImpactorSpec(landed.MassKg, landed.RockDiameterM / 2, landed.SpeedMs, landed.AngleDeg) { ComesFromDeg = fromBearingDeg };
        var target = DSB.GroundTargetSpec.EarthLike(CraterSection.RockDensityKgM3) with
        {
            GravityMs2 = gravityMs2 > 0 ? gravityMs2 : ColonySurfacePatch.DefaultGravityMs2,
            PlanetRadiusM = radiusM > 0 ? radiusM : 6.371e6,
            WaterDepthM = Math.Max(0, oceanM),
        };
        return CraterSection.Of(DSB.GroundImpact.Resolve(rock, target), regolithM, fromBearingDeg + 180);
    }

    /// <summary>
    /// Puts the impact's Hit Replay in <paramref name="damage"/>'s store: <paramref name="cinematic"/> (the strike's, carrying its
    /// <see cref="ImpactCinematic.Section"/>) and the section's extent as the record's scene. Returns its sequence number.
    /// </summary>
    public static long Record(DamageService damage, DoomsdayAsteroidDB doom, int targetId, string targetName, DateTime at, ImpactCinematic? cinematic)
    {
        var section = cinematic?.Section;
        double width = section == null ? 0 : section.XMaxM - section.XMinM, height = section == null ? 0 : section.ZMaxM - section.ZMinM;
        var scene = new DamageReplayScene($"{EngineId}:{targetName}", width, height, Array.Empty<Vec2d>(), Array.Empty<DamageReplayZone>());
        double energy = 0.5 * doom.MassKg * doom.ImpactSpeedMs * doom.ImpactSpeedMs;
        var impact = new DamageReplayImpact("Kinetic", new Vec3d(0, 0, 0), new Vec3d(0, 0, -1), energy, "doom-asteroid");
        string summary = section == null
            ? $"Impact of the doom asteroid on {targetName}"
            : FormattableString.Invariant($"Impact of the doom asteroid on {targetName}: crater {section.FinalDiameterM / 1000:0.#} km across, {section.FinalDepthM:N0} m deep")
              + (section.WaterDepthM > 0 ? FormattableString.Invariant($", under {section.WaterDepthM:N0} m of sea, floor speed {section.RockImpactSpeedMs:N0} m/s") : ", on land")
              + (section.WaterTransientDiameterM > 0 ? FormattableString.Invariant($"; water cavity {section.WaterTransientDiameterM / 1000:0.#} km across, rim wave {section.RimWaveAmplitudeM:N0} m") : "");
        var record = new DamageReplayRecord(0, at, targetId, targetName, -1, EngineId, DamageStatus.Completed, null, scene, new[] { impact }, null,
            Array.Empty<DamageReplaySlot>(), 0, 0, false, summary)
        {
            Cinematic = cinematic,
        };
        return damage.Replays.Add(record).Sequence;
    }
}

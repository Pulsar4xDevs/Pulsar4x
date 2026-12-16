using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbits;
using Pulsar4X.Weapons;
using GameEngine.Engine.Orders;

namespace Pulsar4X.DoomAsteroid;

/// <summary>What the doom asteroid did to one colony on its target.</summary>
/// <param name="DistanceM">Along the surface from the impact point to the colony's centre.</param>
/// <param name="KilledDirect">By the crater, ejecta, blast, heat and shaking (<see cref="ColonyImpact"/>).</param>
/// <param name="KilledFamine">By the global effects, of the people the direct effects left.</param>
public sealed record DoomColonyResult(int ColonyId, string Name, int FactionId, double DistanceM, long PeopleBefore, long KilledDirect, long KilledFamine,
    int Installations, int InstallationsDestroyed, int InstallationsDamaged)
{
    public long PeopleAfter => PeopleBefore - KilledDirect - KilledFamine;
}

/// <summary>What the doom asteroid did on its target: every colony there, and the global effects.</summary>
/// <param name="ImpactUp">The impact point on the target, a unit vector from its centre (star system frame).</param>
public sealed record DoomStrikeOutcome(Vec3d ImpactUp, IReadOnlyList<DoomColonyResult> Colonies, GlobalImpactOutputs Global, ImpactAftermath Aftermath)
{
    /// <summary>The planet-scale cinematic of the strike for the Hit Replay viewer: it only shows the results above.</summary>
    public ImpactCinematic? Cinematic { get; init; }

    public long PeopleBefore => Colonies.Sum(c => c.PeopleBefore);
    public long KilledDirect => Colonies.Sum(c => c.KilledDirect);
    public long KilledFamine => Colonies.Sum(c => c.KilledFamine);
    public long PeopleAfter => Colonies.Sum(c => c.PeopleAfter);
    /// <summary>Share of the target's people alive after both; 1 with nobody there.</summary>
    public double SurvivorShare => PeopleBefore > 0 ? (double)PeopleAfter / PeopleBefore : 1;
}

/// <summary>
/// The doom asteroid on its target body (docs/plans/colony-impact.md §7). The impact point is where the rock comes from: the
/// target's surface against the rock's approach (its velocity relative to the target at the predicted impact). Then:
/// <list type="number">
/// <item>Direct effects: <see cref="ColonyImpact.Run"/> on every colony on the target, each at its own distance and bearing from
/// the impact point, written back as a single colony impact is (installations, casualties, strike record, log line). No Hit
/// Replay: the colonies may be thousands of kilometres away (the impact's own replay is <see cref="EarthImpactSlice"/>'s).</item>
/// <item>Global effects: the physical outputs from <see cref="IGlobalImpactEffects"/> (Pulsar's estimate unless another is given),
/// turned into the famine toll by <see cref="ImpactAftermath"/>, applied to the people each colony has left after the direct effects,
/// so nobody dies twice.</item>
/// </list>
/// Colonies on other bodies are not touched.
/// </summary>
public static class DoomAsteroidStrike
{
    /// <summary>The strike, or null when the target is gone or has no size.</summary>
    public static DoomStrikeOutcome? Run(Entity asteroid, IGlobalImpactEffects? globalEffects = null)
    {
        var doom = asteroid.GetDataBlob<DoomsdayAsteroidDB>();
        if (!asteroid.Manager.TryGetEntityById(doom.TargetBodyId, out var target) || !target.TryGetDataBlob<MassVolumeDB>(out var mv) || !(mv.RadiusInM > 0))
            return null;
        double radius = mv.RadiusInM;
        double gravity = target.TryGetDataBlob<SystemBodyInfoDB>(out var bodyInfo) && bodyInfo.Gravity > 0 && double.IsFinite(bodyInfo.Gravity)
            ? bodyInfo.Gravity : ColonySurfacePatch.DefaultGravityMs2;
        // A scenario may set where it lands; else where its approach meets the surface.
        var up = ImpactPoint(asteroid, target, doom.PredictedImpactDate);
        if (doom.ImpactLatitudeDeg is { } lat && doom.ImpactLongitudeDeg is { } lon)
        {
            var site = ColonySites.Up(lat, lon);
            up = new Vec3d(site.X, site.Y, site.Z);
        }
        double density = doom.MassKg / (4.0 / 3.0 * Math.PI * doom.RadiusM * doom.RadiusM * doom.RadiusM);
        string name = asteroid.GetDefaultName();
        // Through the air first (each colony's ColonyImpact.Run does the same): the global effects and the cinematic take what lands.
        var rock = new ColonyImpactSpec(name, 2 * doom.RadiusM, doom.ImpactSpeedMs, 0, 0, doom.ImpactAngleDeg, density);
        var entry = ColonyImpact.AfterEntry(rock, target, asteroid.Manager.Game.StartingGameData, radius, gravity);
        var landed = entry.Effective;

        var global = (globalEffects ?? new PulsarGlobalImpactEstimate()).Estimate(
            new GlobalImpactInputs(landed.MassKg, landed.RockDiameterM / 2, landed.SpeedMs, doom.ImpactAngleDeg, radius, gravity));
        var aftermath = ImpactAftermath.From(global, radius);

        var colonies = asteroid.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.GetDataBlob<ColonyInfoDB>().PlanetEntity?.Id == target.Id)
            .OrderBy(c => c.Id)
            .ToList();
        var results = new List<DoomColonyResult>(colonies.Count);
        // For the cinematic: the impact point's own east-north frame, and every colony's cells at the colony's bearing from it.
        var impactPatch = ColonySurfacePatch.At(target.Id, doom.TargetName, radius, gravity, up);
        var cells = new List<CinematicCell>();
        foreach (var colony in colonies)
        {
            var info = colony.GetDataBlob<ColonyInfoDB>();
            long before = info.Population.Values.Sum();
            var patch = ColonySurfacePatch.Of(colony);
            double cos = Math.Clamp(patch.Up.Dot(up), -1, 1);
            double distance = Math.Acos(cos) * patch.BodyRadiusM;
            // The impact point in the colony's east-north frame: along the great circle towards it.
            var towards = up - patch.Up * cos;
            double east = 0, north = 0;
            if (towards.Length > 1e-12)
            {
                towards = towards.Normalized();
                east = distance * towards.Dot(patch.East);
                north = distance * towards.Dot(patch.North);
            }
            else if (cos < 0)
                east = distance;

            long direct = 0;
            int installations = 0, destroyed = 0, damaged = 0;
            if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.BySlot.Count > 0)
            {
                installations = instances.BySlot.Count;
                var spec = rock with { EastM = east, NorthM = north };
                var hit = ColonyImpact.Run(colony, spec, new ColonyImpactOptions { CaptureReplay = false });
                direct = hit.Killed;
                for (int i = 0; i < hit.Fates.Count; i++)
                {
                    // Each cell at its own bearing from the impact point (a cell's few hundred metres matter when the camera is close).
                    var c = hit.Site.Cells[i];
                    var at = patch.ToBody(c.Centre with { Z = 0 }).Normalized();
                    var toCell = at - up * at.Dot(up);
                    double bearing = toCell.Length > 1e-12 ? Math.Atan2(toCell.Dot(impactPatch.East), toCell.Dot(impactPatch.North)) * 180 / Math.PI : 0;
                    cells.Add(new CinematicCell(colony.GetOwnersName(), hit.Fates[i], bearing, (c.Max.X - c.Min.X) / 2, (c.Max.Y - c.Min.Y) / 2, Math.Max(c.Max.Z, 2)));
                }
                destroyed = hit.InstallationsDestroyed;
                damaged = hit.InstallationsDamaged;
            }

            long left = info.Population.Values.Sum();
            long famine = Math.Min(left, (long)Math.Round(left * aftermath.FamineDeathShare));
            if (famine > 0)
            {
                ColonyNeeds.Remove(info, famine);
                ShipLogBook.Add(colony, ShipLogBook.BookOf(colony), new ShipLogEntry
                {
                    At = colony.StarSysDateTime,
                    Kind = Pulsar4X.Api.ShipLogKind.Own,
                    OtherEntityId = -1,
                    Text = FormattableString.Invariant(
                        $"Impact winter after {name}: the sky darkened by {aftermath.CropYieldLoss:P0} and the harvest failed; {famine} died of famine and cold."),
                    Category = Pulsar4X.Api.LogCategory.Incoming,
                });
            }
            results.Add(new DoomColonyResult(colony.Id, colony.GetOwnersName(), colony.FactionOwnerID, distance, before, direct, famine,
                installations, destroyed, damaged));
        }
        // The rock comes from against its approach velocity, seen along the ground at the impact point; north when it falls straight in.
        double fromBearing = 0;
        if (ApproachVelocity(asteroid, target, doom.PredictedImpactDate) is { } v)
        {
            var from = v * -1;
            var flat = from - up * from.Dot(up);
            if (flat.Length > 1e-9 * from.Length)
                fromBearing = Math.Atan2(flat.Dot(impactPatch.East), flat.Dot(impactPatch.North)) * 180 / Math.PI;
        }
        var ctx = ColonyImpact.ContextOf(landed, radius, gravity);
        bool air = target.TryGetDataBlob<AtmosphereDB>(out var atm) && atm.Pressure > 0;
        var cinematic = ImpactCinematic.Build(
            FormattableString.Invariant($"{name} hits {doom.TargetName}: {2 * doom.RadiusM / 1000:0.#} km of rock at {doom.ImpactSpeedMs / 1000:0.#} km/s, {doom.ImpactAngleDeg:0} degrees"),
            CinematicScale.Planet, ctx, entry.AirBurst ? new ColonyCrater(0, 0, 0, 0, 0) : ColonyImpact.CraterOf(ctx), doom.TargetName, radius, gravity, air,
            ColonyImpact.WaterShareOf(target), 2 * doom.RadiusM, doom.ImpactSpeedMs, doom.ImpactAngleDeg, fromBearing, cells,
            new CinematicVeil(aftermath.OpticalDepth, global.DustMassKg, global.SootMassKg), entry.Entry, entry.BurstAltitudeM);
        return new DoomStrikeOutcome(up, results, global, aftermath) { Cinematic = cinematic };
    }

    /// <summary>
    /// Where the rock meets the target: the target's surface point facing the way the rock comes from (against its velocity relative
    /// to the target at <paramref name="at"/>), as a unit vector from the target's centre. Without orbits: towards the rock now.
    /// </summary>
    public static Vec3d ImpactPoint(Entity asteroid, Entity target, DateTime at)
    {
        if (ApproachVelocity(asteroid, target, at) is { } rel)
            return (rel * -1).Normalized();
        var d = asteroid.GetDataBlob<PositionDB>().AbsolutePosition - target.GetDataBlob<PositionDB>().AbsolutePosition;
        var toward = new Vec3d(d.X, d.Y, d.Z);
        return toward.Length > 1e-9 ? toward.Normalized() : new Vec3d(0, 0, 1);
    }

    /// <summary>The rock's velocity relative to the target at <paramref name="at"/>, from the two orbits; null without an orbit.</summary>
    public static Vec3d? ApproachVelocity(Entity asteroid, Entity target, DateTime at)
    {
        if (!asteroid.TryGetDataBlob<OrbitDB>(out var rockOrbit) || rockOrbit.Parent == null)
            return null;
        var v = OrbitMath.InstantaneousOrbitalVelocityVector_m(rockOrbit, at);
        var rel = new Vec3d(v.X, v.Y, v.Z);
        if (rockOrbit.Parent.Id != target.Id && target.TryGetDataBlob<OrbitDB>(out var targetOrbit) && targetOrbit.Parent?.Id == rockOrbit.Parent.Id)
        {
            var t = OrbitMath.InstantaneousOrbitalVelocityVector_m(targetOrbit, at);
            rel = rel - new Vec3d(t.X, t.Y, t.Z);
        }
        return rel.Length > 1e-9 ? rel : null;
    }
}

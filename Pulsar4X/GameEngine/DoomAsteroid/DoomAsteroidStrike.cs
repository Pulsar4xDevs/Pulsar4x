using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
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

/// <summary>How the doom asteroid comes in at its impact point (<see cref="DoomAsteroidStrike.Approach"/>).</summary>
/// <param name="Up">The impact point, a unit vector from the target's centre.</param>
/// <param name="AngleDeg">Above the horizontal, relative to the turning ground.</param>
/// <param name="FromBearingDeg">The side it comes from, degrees clockwise from north at the impact point.</param>
/// <param name="FromOrbit">True when the angle is the orbit's; false when it is the stored <see cref="DoomsdayAsteroidDB.ImpactAngleDeg"/>.</param>
public readonly record struct DoomApproach(Vec3d Up, double AngleDeg, double FromBearingDeg, bool FromOrbit);

/// <summary>What the doom asteroid did on its target: every colony there, and the global effects.</summary>
/// <param name="ImpactUp">The impact point on the target, a unit vector from its centre (star system frame).</param>
public sealed record DoomStrikeOutcome(Vec3d ImpactUp, IReadOnlyList<DoomColonyResult> Colonies, GlobalImpactOutputs Global, ImpactAftermath Aftermath)
{
    /// <summary>The planet-scale cinematic of the strike for the Hit Replay viewer: it only shows the results above.</summary>
    public ImpactCinematic? Cinematic { get; init; }
    /// <summary>How the rock came in (<see cref="DoomAsteroidStrike.Approach"/>).</summary>
    public DoomApproach Approach { get; init; }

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
/// Replay: the colonies may be thousands of kilometres away (the impact's own replay is <see cref="EarthImpactSlice"/>'s: the strike's
/// cinematic, with the cut through the crater it builds here).</item>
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
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        if (!asteroid.Manager.TryGetEntityById(doom.TargetBodyId, out var target) || !target.TryGetDataBlob<MassVolumeDB>(out var mv) || !(mv.RadiusInM > 0))
            return null;
        double radius = mv.RadiusInM;
        double gravity = target.TryGetDataBlob<SystemBodyInfoDB>(out var bodyInfo) && bodyInfo.Gravity > 0 && double.IsFinite(bodyInfo.Gravity)
            ? bodyInfo.Gravity : ColonySurfacePatch.DefaultGravityMs2;
        // Where it lands and how it comes in: from its orbit (docs/plans/colony-impact.md §4.4).
        var approach = Approach(asteroid, target, doom);
        var up = approach.Up;
        double density = doom.MassKg / (4.0 / 3.0 * Math.PI * doom.RadiusM * doom.RadiusM * doom.RadiusM);
        string name = asteroid.GetDefaultName();
        // Through the air first (each colony's ColonyImpact.Run does the same): the global effects and the cinematic take what lands.
        var rock = new ColonyImpactSpec(name, 2 * doom.RadiusM, doom.ImpactSpeedMs, 0, 0, approach.AngleDeg, density, MaterialOf(asteroid));
        var entry = ColonyImpact.AfterEntry(rock, target, asteroid.Manager.Game.StartingGameData, radius, gravity);
        var landed = entry.Effective;

        var global = (globalEffects ?? new PulsarGlobalImpactEstimate()).Estimate(
            new GlobalImpactInputs(landed.MassKg, landed.RockDiameterM / 2, landed.SpeedMs, approach.AngleDeg, radius, gravity));
        var aftermath = ImpactAftermath.From(global, radius);

        var colonies = asteroid.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity?.Id == target.Id)
            .OrderBy(c => c.Id)
            .ToList();
        var results = new List<DoomColonyResult>(colonies.Count);
        // For the cinematic: the impact point's own east-north frame, and every colony's cells at the colony's bearing from it.
        var pole = Pulsar4X.Galaxy.BodyOrientation.Pole(target);
        var impactPatch = ColonySurfacePatch.At(target.Id, doom.TargetName, radius, gravity, up, new Vec3d(pole.X, pole.Y, pole.Z));
        var cells = new List<CinematicCell>();
        foreach (var colony in colonies)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            long before = info.Population.Values.Sum();
            // The colony's site as the body has turned at the impact, as the impact point is (map-zoom item 9).
            var patch = ColonySurfacePatch.Of(colony, doom.PredictedImpactDate);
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
        var ctx = ColonyImpact.ContextOf(landed, radius, gravity);
        bool air = target.TryGetDataBlob<AtmosphereDB>(out var atm) && atm.Pressure > 0;
        // The cut through the crater (EarthImpactSlice): the sea and the regolith of the impact point on the target's generated surface.
        // The surface turns with the body, so the impact point is turned into its frame before the ground there is read.
        var surface = ColonyImpact.SurfaceOf(target);
        var ground = Pulsar4X.Galaxy.BodyOrientation.SurfaceUp(target, new Pulsar4X.Orbital.Vector3(up.X, up.Y, up.Z), doom.PredictedImpactDate);
        double regolith = surface == null ? ColonySceneBuilder.RegolithM
            : Math.Clamp(surface.SampleAt(ground.X, ground.Y, ground.Z).RegolithDepthM, ColonySceneBuilder.MinRegolithM, ColonySceneBuilder.MaxRegolithM);
        var section = entry.AirBurst ? null
            : EarthImpactSlice.Section(landed, approach.FromBearingDeg, radius, gravity, EarthImpactSlice.OceanAt(surface, new Vec3d(ground.X, ground.Y, ground.Z)), regolith);
        var cinematic = ImpactCinematic.Build(
            FormattableString.Invariant($"{name} hits {doom.TargetName}: {2 * doom.RadiusM / 1000:0.#} km of rock at {doom.ImpactSpeedMs / 1000:0.#} km/s, {approach.AngleDeg:0} degrees from {Compass(approach.FromBearingDeg)}"),
            CinematicScale.Planet, ctx, entry.AirBurst ? new ColonyCrater(0, 0, 0, 0, 0) : ColonyImpact.CraterOf(ctx, landed), doom.TargetName, radius, gravity, air,
            ColonyImpact.WaterShareOf(target), 2 * doom.RadiusM, doom.ImpactSpeedMs, approach.AngleDeg, approach.FromBearingDeg, cells,
            new CinematicVeil(aftermath.OpticalDepth, global.DustMassKg, global.SootMassKg), entry.Entry, entry.BurstAltitudeM, groundSpeedMs: landed.SpeedMs,
            surface: surface, patch: ColonySurfacePatch.At(target.Id, doom.TargetName, radius, gravity, up), section: section);
        return new DoomStrikeOutcome(up, results, global, aftermath) { Cinematic = cinematic, Approach = approach };
    }

    /// <summary>
    /// The PartMat the rock comes through the air as: a piece of a split rock (<see cref="DoomFragmentDB"/>) as its material's
    /// (<see cref="Blueprints.AsteroidInteriorBlueprint.Materials"/>: iron, water ice, rock), so an iron piece reaches the ground at a
    /// smaller size; the original rock as rock.
    /// </summary>
    public static string MaterialOf(Entity asteroid)
    {
        if (!asteroid.TryGetDataBlob<DoomFragmentDB>(out var piece))
            return ColonyImpactSpec.RockMaterial;
        var s = AsteroidInteriorGenerator.Settings(asteroid.Manager?.Game);
        var m = s.Materials.FirstOrDefault(x => AsteroidInteriorGenerator.ParseMaterial(x.Material) == piece.Material);
        return m != null && !string.IsNullOrEmpty(m.PartMatId) ? m.PartMatId : ColonyImpactSpec.RockMaterial;
    }

    /// <summary>"north-east" for 45: the side a rock comes from, to the nearest of eight.</summary>
    public static string Compass(double bearingDeg)
    {
        string[] names = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
        return names[(int)Math.Round(((bearingDeg % 360) + 360) % 360 / 45) % 8];
    }

    /// <summary>
    /// How the rock comes in: the impact point, its angle above the horizontal and the side it comes from. They come from its velocity
    /// relative to the target's turning ground at the impact point (<see cref="ColonySurfacePatch.GroundVelocity"/>, at the predicted
    /// impact). The impact point is the scenario's (<see cref="DoomsdayAsteroidDB.ImpactLatitudeDeg"/>) when it sets one, else where
    /// the rock's path meets the surface (<see cref="ImpactPoint"/>). When the path does not come down at that point (a save from
    /// before the orbit was aimed at it, with the point on the far side), the stored <see cref="DoomsdayAsteroidDB.ImpactAngleDeg"/>
    /// is used, with the side from the path.
    /// </summary>
    public static DoomApproach Approach(Entity asteroid, Entity target, DoomsdayAsteroidDB doom)
    {
        var at = doom.PredictedImpactDate;
        var up = ImpactPoint(asteroid, target, at);
        if (doom.ImpactLatitudeDeg is { } lat && doom.ImpactLongitudeDeg is { } lon)
        {
            var site = ColonySites.UpAt(target, lat, lon, at);
            up = new Vec3d(site.X, site.Y, site.Z);
        }
        double radius = target.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
        if (ApproachVelocity(asteroid, target, at) is not { } v)
            return new DoomApproach(up, doom.ImpactAngleDeg, 0, false);
        var patch = ColonySurfacePatch.At(target.Id, doom.TargetName, radius, ColonySurfacePatch.DefaultGravityMs2, up);
        var (angle, from) = patch.Incoming(v - ColonySurfacePatch.GroundVelocity(target, up, radius));
        return angle >= MinPathAngleDeg ? new DoomApproach(up, angle, from, true) : new DoomApproach(up, doom.ImpactAngleDeg, from, false);
    }

    /// <summary>A path shallower than this at the impact point does not come down there (Pulsar's choice).</summary>
    public const double MinPathAngleDeg = 5;

    /// <summary>
    /// Where the rock meets the target: where its path, at <paramref name="at"/>, first meets the target's surface, as a unit vector
    /// from the target's centre. Its path is a straight line through where its orbit has it at that date, along its velocity relative
    /// to the target. An orbit aimed at the target's centre (saves from before 2026-12-16) gives the point straight under the approach.
    /// A path that misses the target also gives that point. Without orbits: towards the rock now.
    /// </summary>
    public static Vec3d ImpactPoint(Entity asteroid, Entity target, DateTime at)
    {
        if (ApproachVelocity(asteroid, target, at) is { } rel)
        {
            var d = rel.Normalized();
            double radius = target.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
            if (RelativePosition(asteroid, target, at) is { } p && radius > 0)
            {
                // p + d s on the sphere, the first crossing.
                double b = p.Dot(d), c = p.Dot(p) - radius * radius, disc = b * b - c;
                if (disc >= 0)
                    return (p + d * (-b - Math.Sqrt(disc))).Normalized();
            }
            return (rel * -1).Normalized();
        }
        if (!asteroid.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var dd = positionDB.AbsolutePosition - targetPositionDB.AbsolutePosition;
        var toward = new Vec3d(dd.X, dd.Y, dd.Z);
        return toward.Length > 1e-9 ? toward.Normalized() : new Vec3d(0, 0, 1);
    }

    /// <summary>The rock's position relative to the target at <paramref name="at"/>, from the two orbits; null without them.</summary>
    static Vec3d? RelativePosition(Entity asteroid, Entity target, DateTime at)
    {
        if (!asteroid.TryGetDataBlob<OrbitDB>(out var rockOrbit) || rockOrbit.Parent == null)
            return null;
        var p = OrbitMath.GetPosition(rockOrbit, at);
        var rel = new Vec3d(p.X, p.Y, p.Z);
        if (rockOrbit.Parent.Id == target.Id)
            return rel;
        if (target.TryGetDataBlob<OrbitDB>(out var targetOrbit) && targetOrbit.Parent?.Id == rockOrbit.Parent.Id)
        {
            var t = OrbitMath.GetPosition(targetOrbit, at);
            return rel - new Vec3d(t.X, t.Y, t.Z);
        }
        return null;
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

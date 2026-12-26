using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;

namespace Pulsar4X.Galaxy
{
    /// <summary>
    /// Asteroid factory. Creates rocks that collide with planets.
    /// </summary>
    public static class AsteroidFactory
    {
        /// <summary>How long before impact a single-player Sol start's doom asteroid is placed, years.</summary>
        public const double DefaultDoomYears = 50;

        /// <summary>About 1.5 billion tonnes: a 1 km rock, the size that ends civilisations.</summary>
        public const double DefaultDoomMassKg = 1.5e12;

        public const double DefaultDoomRadiusM = 500;

        /// <summary>
        /// The doom asteroid's albedo: an ordinary rock, between dark carbonaceous (about 0.05) and bright stony (up to 0.25).
        /// With <see cref="DefaultDoomRadiusM"/> the Earth colony's starting Passive Scanner sees it at about half an AU when
        /// fully lit (docs/plans/sensor-rework.md).
        /// </summary>
        public const double DoomAlbedo = 0.1;

        /// <summary>
        /// The rock's velocity relative to the target at impact before the target's own pull, m/s: 12 km/s outward from the
        /// star plus 5 km/s ahead of the target. With Earth that is a bound Apollo-type orbit (a ≈ 2.1 AU, e ≈ 0.53) and,
        /// with Earth's escape speed added, about 17 km/s at impact: a typical near-Earth asteroid.
        /// </summary>
        public const double DoomRadialSpeedMs = 12000;
        public const double DoomProgradeSpeedMs = 5000;
        /// <summary>Impact angle from the horizontal when the scenario gives none: 45 degrees, the most likely (verify).</summary>
        public const double DefaultDoomAngleDeg = 45;

        /// <summary>
        /// The doom asteroid's mass and radius from a scenario's diameter (metres) and bulk material (a PartMat id, whose density sets
        /// the mass). Either missing: the built-in <see cref="DefaultDoomMassKg"/> and <see cref="DefaultDoomRadiusM"/> (a missing
        /// material keeps the built-in density, 2865 kg/m³).
        /// </summary>
        public static (double MassKg, double RadiusM) DoomMassAndRadius(ModDataStore? data, double? diameterM, string? material)
        {
            if (!(diameterM > 0) && string.IsNullOrEmpty(material))
                return (DefaultDoomMassKg, DefaultDoomRadiusM);
            double radius = diameterM is { } d && d > 0 ? d / 2 : DefaultDoomRadiusM;
            double density = DefaultDoomMassKg / (4.0 / 3.0 * Math.PI * Math.Pow(DefaultDoomRadiusM, 3));
            if (!string.IsNullOrEmpty(material) && data != null)
            {
                if (!data.ParticleMaterials.TryGetValue(material, out var mat))
                    throw new KeyNotFoundException($"the doom asteroid's material '{material}' is not a PartMat of the mod data");
                density = mat.Density;
            }
            return (4.0 / 3.0 * Math.PI * radius * radius * radius * density, radius);
        }

        /// <summary>The single-player start's doom asteroid: <see cref="DefaultDoomYears"/> after the game starts.</summary>
        public static Entity CreateDoomAsteroid(StarSystem starSys, Entity target, double yearsToImpact = DefaultDoomYears)
            => CreateDoomAsteroid(starSys, target, starSys.Game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(365.25 * yearsToImpact));

        /// <summary>
        /// The rock's approach and where it meets the surface, for an impact at <paramref name="angleDeg"/> above the horizontal
        /// (docs/plans/colony-impact.md §4.4). <paramref name="relative"/> is its velocity relative to the target.
        /// <list type="bullet">
        /// <item>No site given: the site is the point that gives that angle. It lies <c>90° − angle</c> from the point straight under
        /// the approach, towards the system's north (+Z), or +X when the approach runs along Z.</item>
        /// <item>A site given (<paramref name="impactUp"/>, a unit vector from the target's centre): the approach is tilted as little
        /// as needed for that site to be hit at that angle. It stays in the plane of the old approach and the site, and keeps its
        /// speed.</item>
        /// </list>
        /// Returns the velocity and the site.
        /// </summary>
        public static (Vector3 Relative, Vector3 Up) AimAtSurface(Vector3 relative, double angleDeg, Vector3? impactUp)
        {
            double speed = relative.Length();
            var from = Vector3.Normalise(relative * -1);
            double a = Math.Clamp(angleDeg, 1, 90) * Math.PI / 180;
            Vector3 Across(Vector3 axis, Vector3 towards)
            {
                var side = towards - axis * Vector3.Dot(towards, axis);
                if (side.Length() < 1e-9)
                {
                    var x = new Vector3(1, 0, 0);
                    side = x - axis * Vector3.Dot(x, axis);
                }
                return Vector3.Normalise(side);
            }
            if (impactUp is not { } given)
            {
                // From the point straight under the approach, 90° − angle towards the north.
                var north = Across(from, new Vector3(0, 0, 1));
                return (relative, from * Math.Sin(a) + north * Math.Cos(a));
            }
            var up = Vector3.Normalise(given);
            // The approach in the plane of the old approach and the site, at the angle from the site's horizontal.
            var level = Across(up, from);
            var newFrom = up * Math.Sin(a) + level * Math.Cos(a);
            return (newFrom * -speed, up);
        }

        /// <summary>
        /// Creates an asteroid that hits <paramref name="target"/> on <paramref name="impactDate"/>. Its orbit round the
        /// target's parent is built backward from the impact. At that date it is at a point on the target's surface (see
        /// <see cref="AimAtSurface"/>; <paramref name="impactUp"/> is the scenario's impact point, if it sets one). It moves at the
        /// target's velocity plus <see cref="DoomRadialSpeedMs"/> outward and <see cref="DoomProgradeSpeedMs"/> ahead, tilted so
        /// its path meets the surface there at <paramref name="angleDeg"/>. Before 2026-12-16 the orbit was aimed at the target's
        /// centre, so its own path came straight down. The target's own gravity is ignored on the way in (it only bends the last
        /// hours). Sensors see it by the sunlight it reflects (a <see cref="SensorProfileDB"/> with <see cref="DoomAlbedo"/>). It
        /// carries a <see cref="DoomsdayAsteroidDB"/>, a geo survey record (surveying it finds the alien device,
        /// <see cref="DoomAsteroidScan"/>) and the old <see cref="AsteroidDamageDB"/>.
        /// </summary>
        public static Entity CreateDoomAsteroid(StarSystem starSys, Entity target, DateTime impactDate, double massKg = DefaultDoomMassKg,
            double radiusM = DefaultDoomRadiusM, string name = "Ellie", double? impactSpeedMs = null, double angleDeg = DefaultDoomAngleDeg,
            Vector3? impactUp = null)
        {
            if (!target.TryGetDataBlob<OrbitDB>(out var targetOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            var parent = targetOrbit.Parent ?? throw new ArgumentException("The target has no parent to orbit", nameof(target));
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double parentMass = massVolumeDB.MassDry;

            Vector3 targetPos = OrbitMath.GetPosition(targetOrbit, impactDate);
            Vector3 targetVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(targetOrbit, impactDate);
            Vector3 outward = Vector3.Normalise(targetPos);
            Vector3 ahead = Vector3.Normalise(targetVel);
            Vector3 relative = outward * DoomRadialSpeedMs + ahead * DoomProgradeSpeedMs;
            double escape = target.TryGetDataBlob<MassVolumeDB>(out var targetMass) && targetMass.RadiusInM > 0
                ? Math.Sqrt(2 * GeneralMath.StandardGravitationalParameter(targetMass.MassDry) / targetMass.RadiusInM)
                : 0;
            // A chosen impact speed keeps the approach direction and sets the speed before the target's pull: v∞ = √(v² − v_esc²).
            if (impactSpeedMs is { } v && v > 0)
                relative = relative * (Math.Sqrt(Math.Max(v * v - escape * escape, 1)) / relative.Length());
            double targetRadius = target.TryGetDataBlob<MassVolumeDB>(out var targetSize) ? targetSize.RadiusInM : 0;
            var (aimed, up) = AimAtSurface(relative, angleDeg, impactUp);
            relative = aimed;
            Vector3 velocity = targetVel + relative;

            var massVolume = MassVolumeDB.NewFromMassAndRadius_m(massKg, radiusM);
            OrbitDB orbit = OrbitDB.FromVector(parent, massKg, parentMass, targetPos + up * targetRadius, velocity, impactDate);
            var now = starSys.Game.TimePulse.GameGlobalDateTime;
            var position = new PositionDB(OrbitMath.GetPosition(orbit, now), parent);

            var bodyInfo = new SystemBodyInfoDB { SupportsPopulations = false, BodyType = BodyType.Asteroid };
            double targetEscape = target.TryGetDataBlob<MassVolumeDB>(out var targetMv) && targetMv.RadiusInM > 0
                ? Math.Sqrt(2 * GeneralMath.StandardGravitationalParameter(targetMv.MassDry) / targetMv.RadiusInM)
                : 0;
            var doom = new DoomsdayAsteroidDB
            {
                TargetBodyId = target.Id,
                TargetName = target.GetDefaultName(),
                PredictedImpactDate = impactDate,
                InitialMassKg = massKg,
                MassKg = massKg,
                RadiusM = radiusM,
                ImpactSpeedMs = Math.Sqrt(relative.Length() * relative.Length() + targetEscape * targetEscape),
                ImpactAngleDeg = Math.Clamp(angleDeg, 1, 90),
            };

            var blobs = new List<BaseDataBlob>
            {
                new NameDB(name),
                position,
                massVolume,
                bodyInfo,
                orbit,
                new AsteroidDamageDB { FractureChance = new PercentValue(0.75f) },
                new SensorProfileDB { Reflectivity = DoomAlbedo },
                new GeoSurveyableDB { PointsRequired = 500 },
                doom,
            };

            Entity entity = Entity.Create();
            starSys.AddEntity(entity, blobs);
            AddInterior(entity, doom);
            return entity;
        }

        /// <summary>
        /// Rolls the doom asteroid's interior (<see cref="AsteroidInteriorGenerator"/>, seeded from the game seed and its id), gives it
        /// the minerals a survey reads from that interior, and sets its Q*D from it.
        /// </summary>
        static void AddInterior(Entity entity, DoomsdayAsteroidDB doom)
        {
            var game = entity.Manager.Game;
            var settings = AsteroidInteriorGenerator.Settings(game);
            var interior = AsteroidInteriorGenerator.Generate(settings, AsteroidInteriorGenerator.SeedFor(game, entity.Id), doom.RadiusM);
            entity.SetDataBlob(interior);
            entity.SetDataBlob(AsteroidInteriorGenerator.MineralsOf(interior, doom.MassKg, settings, game.StartingGameData));
            doom.DisruptionEnergyJPerKg = AsteroidInteriorGenerator.EffectiveQStarD(AsteroidInteriorGenerator.Options(settings), interior.ToSplitInterior());
        }
    }
}

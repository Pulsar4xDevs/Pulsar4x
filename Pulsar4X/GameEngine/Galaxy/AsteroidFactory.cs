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
        /// Creates an asteroid that hits <paramref name="target"/> on <paramref name="impactDate"/>. Its orbit round the
        /// target's parent is built backward from the impact: at that date it is at the target's centre, moving at the target's
        /// velocity plus <see cref="DoomRadialSpeedMs"/> outward and <see cref="DoomProgradeSpeedMs"/> ahead. The target's own
        /// gravity is ignored on the way in (it only bends the last hours). Sensors see it by the sunlight it reflects
        /// (a <see cref="SensorProfileDB"/> with <see cref="DoomAlbedo"/>). It carries a <see cref="DoomsdayAsteroidDB"/>, a
        /// geo survey record (surveying it finds the alien device, <see cref="DoomAsteroidScan"/>) and the old <see cref="AsteroidDamageDB"/>.
        /// </summary>
        public static Entity CreateDoomAsteroid(StarSystem starSys, Entity target, DateTime impactDate, double massKg = DefaultDoomMassKg,
            double radiusM = DefaultDoomRadiusM, string name = "Ellie", double? impactSpeedMs = null, double angleDeg = DefaultDoomAngleDeg)
        {
            var targetOrbit = target.GetDataBlob<OrbitDB>();
            var parent = targetOrbit.Parent ?? throw new ArgumentException("The target has no parent to orbit", nameof(target));
            double parentMass = parent.GetDataBlob<MassVolumeDB>().MassDry;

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
            Vector3 velocity = targetVel + relative;

            var massVolume = MassVolumeDB.NewFromMassAndRadius_m(massKg, radiusM);
            OrbitDB orbit = OrbitDB.FromVector(parent, massKg, parentMass, targetPos, velocity, impactDate);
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
            return entity;
        }
    }
}

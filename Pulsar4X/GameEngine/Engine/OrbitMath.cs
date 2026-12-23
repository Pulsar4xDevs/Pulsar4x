using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Engine
{
    /// <summary>
    /// This class extends Orbital.OrbitalMath to use Entites and DataBlobs as parameters, and has other useful functions which are more pulsar specific.
    /// if you're using raw numbers, use Orbital.OrbitalMath over this one (it'll likely be more efficent due to not having to look up data)
    ///
    /// note multiple simular functions for doing the same thing, some of these are untested.
    /// Take care when using unless the function has a decent test in the tests project.
    /// Some simular functions with simular inputs left in for future performance testing (ie one of the two might be slightly more performant).
    /// </summary>
    ///

    public class OrbitMath : OrbitalMath
    {

        #region Fuel and DeltaV

        /// <summary>
        /// Currently this only calculates the change in velocity from 0 to planet radius * 1.1
        /// TODO: add gravity drag and atmosphere drag, and tech improvements for such.
        /// </summary>
        /// <param name="planetEntity"></param>
        /// <param name="payload"></param>
        /// <returns></returns>
        public static double FuelCostToLowOrbit(Entity planetEntity, double payload)
        {
            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var planetEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            return FuelCostToLowOrbit(
                massVolumeDB.RadiusInM,
                planetEntityMassVolumeDB.MassDry, payload
            );
        }

        /// <summary>
        /// Fuel cost to reach a given orbit radius from the surface.
        /// If targetOrbitRadius is &lt;= 0 or below low orbit, defaults to low orbit.
        /// </summary>
        /// <param name="planetEntity"></param>
        /// <param name="payload">mass of the payload in kg</param>
        /// <param name="targetOrbitRadius">orbit radius in meters from planet center</param>
        /// <returns>mass of fuel required in kg</returns>
        public static double FuelCostToOrbit(Entity planetEntity, double payload, double targetOrbitRadius)
        {
            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var planetRadius = massVolumeDB.RadiusInM;
            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var planetMass = massVolumeDB2.MassDry;
            var lowOrbit = LowOrbitRadius(planetRadius);

            if (targetOrbitRadius <= 0 || targetOrbitRadius < lowOrbit)
                targetOrbitRadius = lowOrbit;

            var exhaustVelocity = 3000;
            var sgp = GeneralMath.StandardGravitationalParameter(payload + planetMass);
            Vector3 pos = targetOrbitRadius * Vector3.UnitX;

            var vel = OrbitalMath.ObjectLocalVelocityPolar(sgp, pos, targetOrbitRadius, 0, 0, 0);
            var fuelCost = OrbitalMath.TsiolkovskyFuelCost(payload, exhaustVelocity, vel.speed);
            return fuelCost;
        }

        /// <summary>
        /// Mass of fuel burned for a given DV change.
        /// </summary>
        /// <param name="ship"></param>
        /// <param name="dv"></param>
        /// <param name="mass"></param>
        /// <returns></returns>
        public static double FuelBurned(Entity ship, double dv, double mass)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var ve = newtonThrustAbilityDB.ExhaustVelocity;
            double fuelBurned = TsiolkovskyFuelUse(mass, ve, dv);
            return fuelBurned;
        }

               /// <summary>
        /// the maximum deltaV availible (emtpy of cargo full of fuel).
        /// </summary>
        /// <param name="entity"></param>
        /// <returns></returns>
        public static double GetEmptyWetDV(Entity entity, CargoDefinitionsLibrary cargoLibrary)
        {
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var entityNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var fuelTypeID = entityNewtonThrustAbilityDB.FuelType;
            var fuelType = cargoLibrary.GetAny(fuelTypeID);

            if(fuelType == null) throw new NullReferenceException("fuelType cannot be null");

            //var burnRate = entity.GetDataBlob<NewtonThrustAbilityDB>().FuelBurnRate;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var exhaustVelocity = newtonThrustAbilityDB.ExhaustVelocity;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var entityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var massDry = entityMassVolumeDB.MassDry;
            //var totalMass = entity.GetDataBlob<MassVolumeDB>().MassTotal;
            if (!entity.GetSOIParentEntity().TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB.MassTotal;

            //var cargoMass = entity.GetDataBlob<CargoStorageDB>().TotalStoredMass;
            //var fuelMass = entity.GetDataBlob<CargoStorageDB>().GetMassStored(fuelType);
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var fuelMassMax = cargoStorageDB.GetMassMax(fuelType);
            var massTotal = massDry + fuelMassMax;
            //var sgp = OrbitMath.CalculateStandardGravityParameterInM3S2(massTotal, parentMass);

            return TsiolkovskyRocketEquation(massTotal, massDry, exhaustVelocity);

        }

        /// <summary>
        /// Max deltaV given a specific amount of (non fuel) cargoMass
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="cargoMass">non volitile cargo</param>
        /// <returns></returns>
        public static double GetWetDV(Entity entity, double cargoMass, CargoDefinitionsLibrary cargoLibrary)
        {
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var fuelTypeID = newtonThrustAbilityDB.FuelType;
            var fuelType = cargoLibrary.GetAny(fuelTypeID);

            if(fuelType == null) throw new NullReferenceException("fuelType cannot be null");

            //var burnRate = entity.GetDataBlob<NewtonThrustAbilityDB>().FuelBurnRate;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var exhaustVelocity = newtonThrustAbilityDB2.ExhaustVelocity;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var massDry = massVolumeDB.MassDry;
            //var totalMass = entity.GetDataBlob<MassVolumeDB>().MassTotal;
            if (!entity.GetSOIParentEntity().TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB2.MassTotal;

            if (!entity.TryGetDataBlob<CargoStorageDB>(out var entityCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var fuelMassMax = entityCargoStorageDB.GetMassMax(fuelType);
            var massCargoDry = massDry + cargoMass;
            var massTotal = massCargoDry + fuelMassMax;

            //var sgp = OrbitMath.CalculateStandardGravityParameterInM3S2(massTotal, parentMass);

            return TsiolkovskyRocketEquation(massTotal, massCargoDry, exhaustVelocity);

        }

        /// <summary>
        /// Max deltaV given a specific amount of (non fuel) cargoMass, and an ammount of fuel
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="cargoMass">non volitile cargo</param>
        /// <returns></returns>
        public static double GetWetDV(Entity entity, double cargoMass, double fuelMass)
        {
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var exhaustVelocity = newtonThrustAbilityDB.ExhaustVelocity;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var massDry = massVolumeDB.MassDry;
            if (!entity.GetSOIParentEntity().TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB2.MassTotal;

            var massCargoDry = massDry + cargoMass;
            var massTotal = massCargoDry + fuelMass;

            return TsiolkovskyRocketEquation(massTotal, massCargoDry, exhaustVelocity);

        }

        /// <summary>
        /// deltaV given a specific amount of (non fuel) cargoMass,and the current amount of carried fuel
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="cargoMass">non volitile cargo</param>
        /// <returns></returns>
        public static double GetDV(Entity entity, double cargoMass, CargoDefinitionsLibrary cargoLibrary)
        {
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var exhaustVelocity = newtonThrustAbilityDB.ExhaustVelocity;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var massDry = massVolumeDB.MassDry;
            if (!entity.GetSOIParentEntity().TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB2.MassTotal;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var fuelTypeID = newtonThrustAbilityDB2.FuelType;
            var fuelType = cargoLibrary.GetAny(fuelTypeID);

            if(fuelType == null) throw new NullReferenceException("fuelType cannot be null");

            if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var fuelMass = cargoStorageDB.GetMassStored(fuelType, false);

            var massCargoDry = massDry + cargoMass;
            var massTotal = massCargoDry + fuelMass;

            return TsiolkovskyRocketEquation(massTotal, massCargoDry, exhaustVelocity);

        }

        /// <summary>
        /// deltaV this ship has right now.
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="cargoMass">non volitile cargo</param>
        /// <returns></returns>
        public static double GetDV(Entity entity)
        {
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var exhaustVelocity = newtonThrustAbilityDB.ExhaustVelocity;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var massDry = massVolumeDB.MassDry;
            if (!entity.GetSOIParentEntity().TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var parentMass = massVolumeDB2.MassTotal;

            if (!entity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var cargoLib = factionInfoDB.Data.CargoGoods;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var fuelTypeID = newtonThrustAbilityDB2.FuelType;
            var fuelType = cargoLib.GetAny(fuelTypeID);

            if(fuelType == null) throw new NullReferenceException("fuelType cannot be null");
            if (!entity.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            var totalCargo = storage.TotalStoredMass;
            var fuelMass = storage.GetMassStored(fuelType, false);
            var dryCargo = totalCargo - fuelMass;
            var massCargoDry = massDry + dryCargo;
            var massTotal = massCargoDry + fuelMass;

            return TsiolkovskyRocketEquation(massTotal, massCargoDry, exhaustVelocity);

        }

        /// <summary>
        /// Currently this only calculates the change in velocity from 0 to planet radius +* 0.33333.
        /// TODO: add gravity drag and atmosphere drag, and tech improvements for such.
        /// </summary>
        /// <param name="planetRadiusInM"></param>
        /// <param name="planetMassDryInKG"></param>
        /// <param name="payload"></param>
        /// <returns></returns>
        public static double FuelCostToLowOrbit(double planetRadiusInM, double planetMassDryInKG, double payload)
        {
            var lowOrbit = LowOrbitRadius(planetRadiusInM);

            var exaustVelocity = 3000;
            var sgp = GeneralMath.StandardGravitationalParameter(payload + planetMassDryInKG);
            Vector3 pos = lowOrbit * Vector3.UnitX;

            var vel = OrbitalMath.ObjectLocalVelocityPolar(sgp, pos, lowOrbit, 0, 0, 0);
            var fuelCost = OrbitalMath.TsiolkovskyFuelCost(payload, exaustVelocity, vel.speed);
            return fuelCost;
        }



        #endregion


        #region RelativePosition And Velocity


        public static Vector3 GetPosition(OrbitDB orbit, DateTime atDateTime)
        {
            return GetPosition(orbit, GetTrueAnomaly(orbit, atDateTime));
        }

        public static Vector3 GetPosition(OrbitDB orbit, double trueAnomaly)
        {
            if (orbit.IsStationary)
            {
                return Vector3.Zero;
            }
            // Use cached trigonometric values for performance
            var (cosLoAN, sinLoAN, cosIncl, sinIncl) = orbit.GetCachedTrigValues();
            return OrbitalMath.GetPosition(orbit.SemiMajorAxis, orbit.Eccentricity, orbit.ArgumentOfPeriapsis, trueAnomaly,
                cosLoAN, sinLoAN, cosIncl, sinIncl);
        }

        public static Vector3 GetAbsolutePosition(OrbitDB orbit, DateTime atDateTime)
        {
            var ta = GetTrueAnomaly(orbit, atDateTime);
            if (orbit.Parent == null)//if we're the parent sun
                return OrbitMath.GetPosition(orbit, ta);
            //else if we're a child
            Vector3 rootPos = GetAbsolutePosition((OrbitDB)orbit.ParentDB!, atDateTime);

            if (orbit.IsStationary)
            {
                return rootPos;
            }

            return rootPos + GetPosition(orbit, ta);

        }


        public static (Vector3 pos, Vector3 Velocity) GetStateVectors(OrbitDB orbitDB, DateTime atTime)
        {
            Vector3 pos = GetPosition(orbitDB, atTime);
            var vel = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbitDB, atTime);
            return (pos, vel);
        }

        /// <summary>
        /// Parent relative velocity vector.
        /// </summary>
        /// <returns>The orbital vector relative to the parent</returns>
        /// <param name="orbit">Orbit.</param>
        /// <param name="atDateTime">At date time.</param>
        public static Vector3 InstantaneousOrbitalVelocityVector_m(OrbitDB orbit, DateTime atDateTime)
        {
            if (orbit.GravitationalParameter_m3S2 == 0 || orbit.SemiMajorAxis == 0)
                return new Vector3(); //so we're not returning NaN;
            // One Kepler solve: the position and the velocity share the true anomaly.
            return InstantaneousOrbitalVelocityVector_m(orbit, atDateTime, orbit.GetTrueAnomaly(atDateTime));
        }

        /// <summary>
        /// Parent relative velocity vector.
        /// </summary>
        /// <returns>The orbital vector relative to the parent</returns>
        /// <param name="orbit">Orbit.</param>
        /// <param name="atDateTime">At date time.</param>
        /// <param name="preCalculatedTrueAnomaly">Pre-calculated true anomaly to avoid redundant calculation.</param>
        public static Vector3 InstantaneousOrbitalVelocityVector_m(OrbitDB orbit, DateTime atDateTime, double preCalculatedTrueAnomaly)
        {
            var sma = orbit.SemiMajorAxis;
            if (orbit.GravitationalParameter_m3S2 == 0 || sma == 0)
                return new Vector3(); //so we're not returning NaN;
            var position = GetPosition(orbit, preCalculatedTrueAnomaly);
            // Cached cos/sin of LoAN and inclination: no per-call rotation matrices (perf 2026-11-28).
            var (cosLoAN, sinLoAN, cosIncl, sinIncl) = orbit.GetCachedTrigValues();
            return ParentLocalVeclocityVector(orbit.GravitationalParameter_m3S2, position, sma, orbit.Eccentricity,
                preCalculatedTrueAnomaly, orbit.ArgumentOfPeriapsis, cosLoAN, sinLoAN, cosIncl, sinIncl);
        }

        /// <summary>
        /// basicaly the radius of the planet * 1.1
        /// in future we may have this dependant on atmosphere (thickness and or gravity?)
        /// maybe we should return a lower and an upper bound? ie 1.05 to 1.333 which would allow some flexability with eccentricity,
        /// and as this is used by ships to get a good logistics transfer orbit, add some flavor with ship skill and risk aversion etc?
        /// </summary>
        /// <param name="planetEntity"></param>
        /// <returns></returns>
        public static double LowOrbitRadius(Entity planetEntity)
        {
            if (!planetEntity.TryGetDataBlob<MassVolumeDB>(out var massVolume)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            return LowOrbitRadius(massVolume.RadiusInM, massVolume.MassDry);
        }

        /// <summary>
        /// As <see cref="LowOrbitRadius(double)"/>, but no lower than where an orbit goes at 1% of the speed of light
        /// (r = GM/v²): next to a neutron star or black hole, 1.1 radii would be a turn every millisecond. It only raises the
        /// low orbit of a white dwarf or smaller. SnapshotMoves.LowOrbitRadiusM in the client is the same sum.
        /// </summary>
        public static double LowOrbitRadius(double radiusInM, double mass_kg)
        {
            double fastest = 0.01 * UniversalConstants.Units.SpeedOfLightInMetresPerSecond;
            return Math.Max(LowOrbitRadius(radiusInM), GeneralMath.StandardGravitationalParameter(mass_kg) / (fastest * fastest));
        }
        public static double LowOrbitRadius(double planetRadiusInM)
        {
            return planetRadiusInM * 1.1;
        }

        #endregion

        #region TrueAnomaly


        public static double GetTrueAnomaly(OrbitDB orbit, DateTime time)
        {
            TimeSpan timeSinceEpoch = time - orbit.Epoch;
            var secondsFromEpoch = timeSinceEpoch.TotalSeconds;

            if (orbit.Eccentricity < 1) //elliptical orbit
            {
                // For elliptical orbits, normalize time using modulo to avoid large numbers
                // GetMeanAnomalyFromTime already normalizes the angle, so we just need to handle the time
                if (orbit.OrbitalPeriod.Ticks != 0 && Math.Abs(secondsFromEpoch) > orbit.OrbitalPeriod.TotalSeconds)
                {
                    secondsFromEpoch = secondsFromEpoch % orbit.OrbitalPeriod.TotalSeconds;
                }

                double o_M0 = orbit.MeanAnomalyAtEpoch;
                double o_M1 = GetMeanAnomalyFromTime(o_M0, orbit.MeanMotion, secondsFromEpoch);
                double o_E = GetEccentricAnomaly(orbit, o_M1);
                return TrueAnomalyFromEccentricAnomaly(orbit.Eccentricity, o_E);
            }
            else //hyperbolic orbit
            {
                if (Math.Abs(secondsFromEpoch) < 1e-6 && double.IsFinite(orbit.TrueAnomalyAtEpoch))
                    return orbit.TrueAnomalyAtEpoch;
                var ta = TrueAnomalyFromTime(orbit.GravitationalParameter_m3S2, orbit.SemiMajorAxis, orbit.Eccentricity, orbit.MeanAnomalyAtEpoch, secondsFromEpoch);
                if (double.IsFinite(orbit.TrueAnomalyAtEpoch)
                    && (!double.IsFinite(ta) || !HyperbolicPositionUsable(orbit, ta)))
                    return orbit.TrueAnomalyAtEpoch;
                if (!double.IsFinite(ta) && secondsFromEpoch != 0)
                    return TrueAnomalyFromTime(orbit.GravitationalParameter_m3S2, orbit.SemiMajorAxis, orbit.Eccentricity, orbit.MeanAnomalyAtEpoch, 0);
                return ta;
            }
        }

        static bool HyperbolicPositionUsable(OrbitDB orbit, double trueAnomaly)
        {
            var pos = OrbitalMath.GetPosition(
                orbit.SemiMajorAxis, orbit.Eccentricity,
                orbit.LongitudeOfAscendingNode, orbit.ArgumentOfPeriapsis,
                orbit.Inclination, trueAnomaly);
            if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y) || !double.IsFinite(pos.Z))
                return false;
            double len = pos.Length();
            return len >= 1 && len <= 1e14;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="orbit"></param>
        /// <param name="currentMeanAnomaly"></param>
        /// <returns>E</returns>
        public static double GetEccentricAnomaly(OrbitDB orbit, double currentMeanAnomaly)
        {
            if(!TryGetEccentricAnomaly(orbit.Eccentricity, currentMeanAnomaly, out double E))
            {
                var datetime = orbit.Parent.StarSysDateTime;
                var e = Event.Create(EventType.EngineError, datetime, "Non-convergence of Newton's method while calculating Eccentric Anomaly.");
                orbit.Parent.Manager?.Game.Events.Publish(e);
            }
            return E;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="orbit"></param>
        /// <param name="currentHyperbolicAnomaly"></param>
        /// <returns>F</returns>
        public static double GetHyperbolicAnomaly(OrbitDB orbit, double hyperbolicMeanAnomaly)
        {
            if(!TryGetHyperbolicAnomaly(orbit.Eccentricity, hyperbolicMeanAnomaly, out double F))
            {
                var datetime = orbit.Parent.StarSysDateTime;
                var e = Event.Create(EventType.EngineError, datetime, "Non-convergence of Newton's method while calculating Hyperbolic Anomaly.");
                orbit.Parent.Manager?.Game.Events.Publish(e);
            }
            return F;
        }


        #endregion


        #region Time

        public static DateTime TimeToRadius(OrbitDB orbitDB, double r)
        {
            double a = orbitDB.SemiMajorAxis;
            double e = orbitDB.Eccentricity;
            double p = EllipseMath.SemiLatusRectum(a, e);
            double ta = EllipseMath.TrueAnomalyAtRadus(r, p, e);
            double t_s = 0;
            if (e < 1)
            {
                t_s = TimeFromTrueAnomalyElliptic(e, orbitDB.MeanAnomalyAtEpoch, orbitDB.MeanMotion, ta);
            }
            else
            {
                // Seconds from periapsis to the outbound crossing, less the epoch's own seconds
                // from periapsis (Mh0 / n: negative while inbound). An orbit built on entering a
                // sphere has its epoch at the entry, and the crossing used to come half a pass
                // early, so ChangeSOIProcessor dropped it as stale and a flyby never left.
                t_s = TimeFromTrueAnomalyHyperbolic(orbitDB.GravitationalParameter_m3S2, a, e, ta);
                if (orbitDB.MeanMotion > 0 && double.IsFinite(orbitDB.MeanAnomalyAtEpoch))
                    t_s -= orbitDB.MeanAnomalyAtEpoch / orbitDB.MeanMotion;
            }
            return orbitDB.Epoch + TimeSpan.FromSeconds(t_s);
        }

        /// <summary>
        /// Time for a burn manuver in seconds
        /// </summary>
        /// <param name="ship"></param>
        /// <param name="dv"></param>
        /// <param name="mass"></param>
        /// <returns>time in seconds</returns>
        public static double BurnTime(Entity ship, double dv, double mass)
        {
            //var mass = ship.GetDataBlob<MassVolumeDB>().MassTotal;
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var ve = shipNewtonThrustAbilityDB.ExhaustVelocity;
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var burnRate = newtonThrustAbilityDB.FuelBurnRate;
            double fuelBurned = TsiolkovskyFuelUse(mass, ve, dv);
            double tburn = fuelBurned / burnRate;
            return tburn;
        }

        #endregion


        /// <summary>
        /// Standard Gravitational Parameter.
        /// </summary>
        /// <param name="parent">Parent Entity</param>
        /// <param name="child">Child Entity</param>
        /// <returns></returns>
        public static double SGP(Entity parent, Entity child) =>
            GeneralMath.StandardGravitationalParameter(
                    (parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB) ? parentMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassTotal,
                    (child.TryGetDataBlob<MassVolumeDB>(out var childMassVolumeDB) ? childMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).MassTotal);

        /// <summary>
        /// Capture and brake planning stop this far inside the sphere.
        /// Exit detection uses the sphere itself, not this margin.
        /// </summary>
        public const double SoiCaptureFraction = 0.9;

        /// <summary>
        /// A scheduled exit is stale when the ship is still this far inside the sphere.
        /// </summary>
        public const double SoiExitEpsilon = 1e-6;

        /// <summary>
        /// A body's sphere is a patched-conic frame only when it is at least this many low-orbit
        /// radii (<see cref="LowOrbitRadius(double)"/>, 1.1 body radii). Below that no parking or
        /// capture orbit fits inside it with margin: a one-level capture needs its aim inside 0.8
        /// of the sphere, and the bound orbit inside <see cref="SoiCaptureFraction"/>. Sol Deimos
        /// (sphere ~8.3 km, low orbit ~6.8 km) and Phobos (sphere inside the body) are both below
        /// it, so ships rendezvous with them around Mars instead of entering their spheres.
        /// </summary>
        public const double MinSoiLowOrbits = 1.5;

        /// <summary>
        /// Sphere of this body, in metres. Same number as <c>Entity.GetSOI_m</c>.
        /// The star, and an orbit that is not on an entity yet, are infinite.
        /// </summary>
        public static double GetSOIRadius(OrbitDB orbit)
        {
            if (orbit?.OwningEntity == null)
                return double.PositiveInfinity;
            return orbit.OwningEntity.GetSOI_m();
        }

        public static OrbitDB? FindSOIForOrbit(OrbitDB orbit, Vector3 AbsolutePosition)
        {
            var soi = orbit.SOI_m;
            if (!orbit.OwningEntity.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            if (AbsolutePosition.GetDistanceTo_m(pos) < soi)
            {
                foreach (OrbitDB? subOrbit in orbit.ChildrenDBs)
                {
                    if(subOrbit == null) continue;
                    var suborbitb = FindSOIForOrbit(subOrbit, AbsolutePosition);
                    if (suborbitb != null)
                        return suborbitb;
                }
            }

            return null;
        }

        public static KeplerElements KeplerFromOrbitDB(OrbitDB orbitDB)
        {
            var entity = orbitDB.OwningEntity;

            if(entity == null) throw new NullReferenceException("orbitDB.OwningEntity cannot be null");

            var sgp = orbitDB.GravitationalParameter_m3S2;
            var state = MoveMath.GetRelativeState(entity);
            var epoch = entity.StarSysDateTime;
            return KeplerFromPositionAndVelocity(sgp, state.pos, state.Velocity, epoch);

        }
    }
}

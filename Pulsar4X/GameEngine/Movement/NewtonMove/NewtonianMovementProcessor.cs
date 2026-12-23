using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Interfaces;
using Pulsar4X.Datablobs;
using Pulsar4X.Extensions;
using Pulsar4X.Industry;
using Pulsar4X.Factions;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{

    public class NewtonionMovementProcessor : IFullRateHotloopProcessor
    {
        public NewtonionMovementProcessor()
        {
        }

        public TimeSpan RunFrequency => TimeSpan.FromSeconds(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromSeconds(0);

        public Type GetParameterType => typeof(NewtonMoveDB);

        public void Init(Game game)
        {

        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (!entity.TryGetDataBlob<NewtonMoveDB>(out var nmdb)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
            DateTime toDateTime = entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            NewtonMove(nmdb, toDateTime);
            MoveStateProcessor.ProcessForType(nmdb, toDateTime);
        }

        public static void ProcessEntity(Entity entity, DateTime toDateTime)
        {
            if (!entity.TryGetDataBlob<NewtonMoveDB>(out var nmdb)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
            NewtonMove(nmdb, toDateTime);
            MoveStateProcessor.ProcessForType(nmdb, toDateTime);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            //List<Entity> entites = manager.GetAllEntitiesWithDataBlob<NewtonMoveDB>(_nmDBIdx);
            var nmdb = manager.GetAllDataBlobsOfType<NewtonMoveDB>();

            DateTime toDateTime = manager.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            foreach (var db in nmdb)
            {
                NewtonMove(db, toDateTime);
            }

            MoveStateProcessor.ProcessForType(nmdb, toDateTime);

            return nmdb.Count;
        }

        /// <summary>
        /// This was designed so that fast moving objects will get interpolated a lot more than slow moving objects
        /// so fast moving objects shouldn't loose positional acuracy when close to a planet,
        /// and slow moving objects won't have processor time wasted on them by calulcating too often.
        /// However this seems to be unstable and looses energy, unsure why. currently set it to just itterate/interpolate every second.
        /// so currently will be using more time to get through this than neccisary.
        /// </summary>
        /// <param name="entity">Entity.</param>
        /// <param name="deltaSeconds">Delta seconds.</param>
        public static void NewtonMove(NewtonMoveDB newtonMoveDB, DateTime toDateTime)
        {
            var entity = newtonMoveDB.OwningEntity;
            //NewtonMoveDB newtonMoveDB = entity.GetDataBlob<NewtonMoveDB>();
            if (!entity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var factionDataStore = factionInfoDB.Data;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double massTotal_Kg = massVolumeDB.MassTotal;
            double parentMass_kg = newtonMoveDB.ParentMass;

            var manager = entity.Manager;
            DateTime dateTimeFrom = newtonMoveDB.LastProcessDateTime;
            DateTime dateTimeNow = manager.ManagerSubpulses.StarSysDateTime;
            //DateTime toDateTime = dateTimeNow + TimeSpan.FromSeconds(deltaSeconds);
            double deltaT = (toDateTime - dateTimeFrom).TotalSeconds;

            double sgp = GeneralMath.StandardGravitationalParameter(massTotal_Kg + parentMass_kg);


            double dryMass_Kg = massTotal_Kg - newtonThrust.TotalFuel_kg;

            double secondsToItterate = deltaT;
            while (secondsToItterate > 0)
            {
                double timeStepInSeconds = 1;

                // A solid booster cannot be shut off or throttled: once a burn lights it, it burns at full thrust along
                // the last direction it was given until the propellant is gone.
                if (!newtonThrust.CanThrottle && newtonMoveDB.ManuverDeltaV.Length() > 0)
                {
                    newtonThrust.Ignited = true;
                    newtonThrust.BurnDirection = Vector3.Normalise(newtonMoveDB.ManuverDeltaV);
                }
                newtonMoveDB.ManuverDeltaV = newtonThrust.HeldBurn(newtonMoveDB.ManuverDeltaV);

                var result = OrbitalMath.IntegrateOneStep(
                    positionDB.RelativePosition, newtonMoveDB.CurrentVector_ms, newtonMoveDB.ManuverDeltaV,
                    massTotal_Kg, parentMass_kg,
                    newtonThrust.ExhaustVelocity, newtonThrust.FuelBurnRate, dryMass_Kg,
                    timeStepInSeconds);

                positionDB.RelativePosition = result.Position;
                newtonMoveDB.CurrentVector_ms = result.Velocity;
                newtonMoveDB.ManuverDeltaV = result.ManuverDeltaV;

                if (result.FuelBurned > 0 && !entity.HasDataBlob<CargoStorageDB>())
                {
                    // A launched missile has no cargo store: its propellant is held on the thrust ability. Its mass drops
                    // with the propellant, so the thrust gets it further and the Δv left is what it can still do.
                    double fuelLeft = Math.Max(0, newtonThrust.TotalFuel_kg - result.FuelBurned);
                    massTotal_Kg = dryMass_Kg + fuelLeft;
                    if (!entity.TryGetDataBlob<MassVolumeDB>(out var entityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    entityMassVolumeDB.SetMassTotal(massTotal_Kg);
                    newtonThrust.SetFuel(fuelLeft, massTotal_Kg);
                }
                else if (result.FuelBurned > 0)
                {
                    var fuelTypeID = newtonThrust.FuelType;
                    var fuelType = entity.GetFactionCargoDefinitions().GetAny(fuelTypeID);
                    CargoTransferProcessor.AddRemoveCargoMass(entity, fuelType!, -result.FuelBurned);
                    if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    massTotal_Kg = massVolumeDB2.MassTotal;
                }

                // The position and velocity are now at the end of this one-second step, so that is the time of the
                // elements (not the manager's clock, which still reads the start of the whole pulse).
                DateTime stepEnd = dateTimeFrom + TimeSpan.FromSeconds(deltaT - secondsToItterate + timeStepInSeconds);
                if (stepEnd > toDateTime) stepEnd = toDateTime;
                //update kepler elements from current state after velocity and position are updated
                newtonMoveDB.UpdateKeplerElements(stepEnd);

                double sOIRadius = newtonMoveDB.SOIParent.GetSOI_m();
                var kE = newtonMoveDB.GetElements();

                if (positionDB.RelativePosition.Length() >= sOIRadius)
                {
                    Entity? newParent;
                    Vector3 parentrelativeVector;
                    //if our parent is a regular kepler object (normaly this is the case)
                    if (newtonMoveDB.SOIParent.TryGetDataBlob<OrbitDB>(out var orbitDB))
                    {
                        newParent = orbitDB.Parent;
                        if(newParent == null) throw new NullReferenceException("newParent cannot be null");
                        var parentVelocity = orbitDB.InstantaneousOrbitalVelocityVector_m(entity.StarSysDateTime);
                        parentrelativeVector = newtonMoveDB.CurrentVector_ms + parentVelocity;

                    }
                    else //if (newtonMoveDB.Parent.HasDataBlob<NewtonMoveDB>())
                    {   //this will pretty much never happen.
                        if (!newtonMoveDB.SOIParent.TryGetDataBlob<NewtonMoveDB>(out var sOIParentNewtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                        newParent = sOIParentNewtonMoveDB.SOIParent;
                        if (!newtonMoveDB.SOIParent.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB2)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                        var parentVelocity = newtonMoveDB2.CurrentVector_ms;
                        parentrelativeVector = newtonMoveDB.CurrentVector_ms + parentVelocity;
                    }
                    if (!newParent.TryGetDataBlob<MassVolumeDB>(out var newParentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                    parentMass_kg = newParentMassVolumeDB.MassDry;

                    if (!newParent.TryGetDataBlob<PositionDB>(out var newParentPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                    Vector3 posrelativeToNewParent = positionDB.AbsolutePosition - newParentPositionDB.AbsolutePosition;


                    var dateTime = stepEnd;
                    //double sgp = GMath.StandardGravitationalParameter(parentMass_kg + mass_Kg);


                    sgp = GeneralMath.StandardGravitationalParameter(massTotal_Kg + parentMass_kg);
                    kE = OrbitMath.KeplerFromPositionAndVelocity(sgp, posrelativeToNewParent, parentrelativeVector, dateTime);
                    positionDB.SetParent(newParent);
                    newtonMoveDB.ParentMass = parentMass_kg;
                    newtonMoveDB.SOIParent = newParent;
                    newtonMoveDB.CurrentVector_ms = parentrelativeVector;
                    newtonMoveDB.UpdateKeplerElements(kE);

                }
                // Check child bodies for SOI entry
                else if (newtonMoveDB.SOIParent.HasDataBlob<OrbitDB>())
                {
                    var currentTime = stepEnd;
                    if (!newtonMoveDB.SOIParent.TryGetDataBlob<OrbitDB>(out var parentOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
                    foreach (var child in parentOrbit.Children)
                    {
                        if (child == entity) continue;
                        if (!child.HasDataBlob<OrbitDB>() || !child.HasDataBlob<MassVolumeDB>()) continue;

                        // A sphere at or inside the body (Phobos) is not a frame change.
                        if (!child.HasExteriorSoi()) continue;

                        var childSOI = child.GetSOI_m();
                        if (childSOI <= 0 || double.IsInfinity(childSOI)) continue;

                        if (!child.TryGetDataBlob<OrbitDB>(out var childOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
                        var childPos = childOrbit.GetPosition(currentTime);
                        var dist = (positionDB.RelativePosition - childPos).Length();

                        if (dist < childSOI)
                        {
                            // SOI Entry transition
                            if (!child.TryGetDataBlob<MassVolumeDB>(out var childMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                            var childMass = childMassVolumeDB.MassDry;
                            var childVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(childOrbit, currentTime);
                            var relPos = positionDB.RelativePosition - childPos;
                            var relVel = newtonMoveDB.CurrentVector_ms - childVel;

                            sgp = GeneralMath.StandardGravitationalParameter(massTotal_Kg + childMass);
                            kE = OrbitMath.KeplerFromPositionAndVelocity(sgp, relPos, relVel, currentTime);

                            positionDB.SetParent(child);
                            newtonMoveDB.SOIParent = child;
                            newtonMoveDB.ParentMass = childMass;
                            newtonMoveDB.CurrentVector_ms = relVel;
                            positionDB.RelativePosition = relPos;
                            newtonMoveDB.UpdateKeplerElements(kE);
                            parentMass_kg = childMass;
                            break;
                        }
                    }
                }

                // A guided missile keeps coasting on its Newtonian state after the boost: its guidance reads positions and
                // the terminal ThrustToTarget burn needs the NewtonMoveDB. (Handing it to an OrbitUpdateOftenDB faulted:
                // that datablob looks for the same datablob on its parent body, which a planet does not have.)
                if (newtonMoveDB.ManuverDeltaV.Length() <= 0 && !entity.HasDataBlob<MissileGuidanceDB>()) //if we've completed the manuver.
                {
                    var dateTime = stepEnd;

                    var parentEntity = positionDB.Parent;
                    if(parentEntity == null) throw new NullReferenceException("parentEntity cannot be null");

                    if (entity.HasDataBlob<ProjectileInfoDB>()) //this feels a bit hacky.
                    {
                        var newOrbit = OrbitDB.FromKeplerElements(parentEntity, massTotal_Kg, kE, dateTime);
                        var fastOrbit = new OrbitUpdateOftenDB(newOrbit);
                        positionDB.SetParent(parentEntity);
                        entity.SetDataBlob(fastOrbit);
                        var newPos = fastOrbit.GetPosition(dateTime);
                        positionDB.RelativePosition = newPos;
                    }
                    else
                    {
                        var newOrbit = OrbitDB.FromKeplerElements(parentEntity, massTotal_Kg, kE, dateTime);
                        positionDB.SetParent(parentEntity);
                        entity.SetDataBlob(newOrbit);
                        var newPos = newOrbit.GetPosition(dateTime);
                        positionDB.RelativePosition = newPos;
                    }
                    // OrbitDB now handles the trajectory.
                    // For hyperbolic orbits (e >= 1), OrbitDB.OnSetToEntity schedules
                    // a ChangeSOIProcessor interrupt at the exact SOI exit time.
                    break;
                }

                secondsToItterate -= timeStepInSeconds;
            }
            newtonMoveDB.LastProcessDateTime = toDateTime;
        }

        /// <summary>
        /// Gets the relative(To SOI parent) position and velocity for a given datetime.
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="newtonMoveDB"></param>
        /// <param name="atDateTime"></param>
        /// <returns>Positional and Velocity states</returns>
        public static (Vector3 pos, Vector3 vel)GetRelativeState(Entity entity, NewtonMoveDB newtonMoveDB, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double massTotal_Kg = massVolumeDB.MassTotal;
            double dryMass_Kg = massTotal_Kg - newtonThrust.TotalFuel_kg;
            double parentMass_kg = newtonMoveDB.ParentMass;

            Vector3 position = positionDB.RelativePosition;
            Vector3 velocity = newtonMoveDB.CurrentVector_ms;
            // A lit solid booster keeps burning to empty, as NewtonMove will fly it.
            Vector3 manuverDeltaV = newtonThrust.HeldBurn(newtonMoveDB.ManuverDeltaV);
            double mass = massTotal_Kg;

            double secondsToItterate = (atDateTime - entity.StarSysDateTime).TotalSeconds;
            while (secondsToItterate > 0)
            {
                // A part second is a part step: a whole one moved a 33 µs light-time prediction a full second on.
                double timeStep = Math.Min(1, secondsToItterate);

                var result = OrbitalMath.IntegrateOneStep(
                    position, velocity, manuverDeltaV,
                    mass, parentMass_kg,
                    newtonThrust.ExhaustVelocity, newtonThrust.FuelBurnRate, dryMass_Kg,
                    timeStep);

                position = result.Position;
                velocity = result.Velocity;
                manuverDeltaV = result.ManuverDeltaV;
                mass = result.Mass;

                secondsToItterate -= timeStep;
            }

            return (position, velocity);
        }

        /// <summary>
        /// Gets the absolute(global) position and velocity for a given datetime
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="newtonMoveDB"></param>
        /// <param name="atDateTime"></param>
        /// <returns>Positional and Velocity states</returns>
        public static (Vector3 pos, Vector3 vel) GetAbsoluteState(Entity entity, NewtonMoveDB newtonMoveDB, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double massTotal_Kg = massVolumeDB.MassTotal;
            double dryMass_Kg = massTotal_Kg - newtonThrust.TotalFuel_kg;
            double parentMass_kg = newtonMoveDB.ParentMass;

            Vector3 newAbsolute = positionDB.AbsolutePosition;
            Vector3 position = positionDB.RelativePosition;
            Vector3 velocity = newtonMoveDB.CurrentVector_ms;
            // A lit solid booster keeps burning to empty, as NewtonMove will fly it.
            Vector3 manuverDeltaV = newtonThrust.HeldBurn(newtonMoveDB.ManuverDeltaV);
            double mass = massTotal_Kg;

            double secondsToItterate = (atDateTime - entity.StarSysDateTime).TotalSeconds;
            while (secondsToItterate > 0)
            {
                // A part second is a part step: a whole one moved a 33 µs light-time prediction a full second on.
                double timeStep = Math.Min(1, secondsToItterate);

                Vector3 oldPosition = position;

                var result = OrbitalMath.IntegrateOneStep(
                    position, velocity, manuverDeltaV,
                    mass, parentMass_kg,
                    newtonThrust.ExhaustVelocity, newtonThrust.FuelBurnRate, dryMass_Kg,
                    timeStep);

                Vector3 deltaPos = result.Position - oldPosition;
                newAbsolute += deltaPos;

                position = result.Position;
                velocity = result.Velocity;
                manuverDeltaV = result.ManuverDeltaV;
                mass = result.Mass;

                secondsToItterate -= timeStep;
            }

            return (newAbsolute, velocity);
        }

        /// <summary>
        /// calculates, sets and returns DV.
        /// </summary>
        /// <param name="parentEntity"></param>
        /// <returns></returns>
        public static void UpdateNewtonThrustAbilityDB(Entity parentEntity)
        {
            if (!parentEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var getFactionOwnerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var factionDataStore = getFactionOwnerFactionInfoDB.Data;
            if (!parentEntity.TryGetDataBlob<NewtonThrustAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var ft = db.FuelType;
            var ev = db.ExhaustVelocity;
            if (!parentEntity.TryGetDataBlob<MassVolumeDB>(out var parentEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var totalMass = parentEntityMassVolumeDB.MassTotal;
            ProcessedMaterial fuel = factionDataStore.CargoGoods.GetMaterial(ft);

            double fuelMass = 0;
            if (parentEntity.TryGetDataBlob<CargoStorageDB>(out var cargo))
            {
                fuelMass = cargo.GetMassStored(fuel, false);
            }
            db.SetFuel(fuelMass, totalMass);
        }
    }
}

using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.Extensions;
using Pulsar4X.Events;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using GameEngine.Engine.Orders;

namespace Pulsar4X.Orbits
{
    /// <summary>
    /// Orbit processor.
    /// How Orbits are calculated:
    /// First we get the time since epoch. (time from when the planet is at its closest to it's parent)
    /// Then we get the Mean Anomaly. (stored)
    /// Eccentric Anomaly is calculated from the Mean Anomaly, and takes the most work.
    /// True Anomaly, is calculated using the Eccentric Anomaly this is the angle from the parent (or focal point of the ellipse) to the body.
    /// With the true anomaly, we can then use trig to calculate the position.
    /// </summary>
    public class OrbitProcessor : IHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromMinutes(5);

        public TimeSpan FirstRunOffset => TimeSpan.FromTicks(0);

        public Type GetParameterType => typeof(OrbitDB);

        private static GameSettings _gameSettings;

        public void Init(Game game)
        {
            _gameSettings = game.Settings;
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            DateTime toDate = entity.Manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            ProcessEntity(entity, toDate);
        }

        public static void ProcessEntity(Entity entity, DateTime toDateTime)
        {
            if (!entity.TryGetDataBlob<OrbitDB>(out var db)) throw new KeyNotFoundException(nameof(OrbitDB));
            if (!db.Parent.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            UpdateOrbit(entity, positionDB, toDateTime);
            MoveStateProcessor.ProcessForType(db, toDateTime);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            DateTime toDate = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            return UpdateSystemOrbits(manager, toDate);
        }

        internal static int UpdateSystemOrbits(EntityManager manager, DateTime toDate)
        {
            var orbits = manager.GetAllDataBlobsOfType<OrbitDB>();

            // Pre-calculate true anomalies once to avoid triple calculation
            var trueAnomalies = new double[orbits.Count];
            // Bodies on the slow cadence are refreshed by OrbitUpdateSlowProcessor. One that moves to
            // it in this pass still gets this pass's update, so its cache starts fresh. One whose
            // marker came from the save does not, so a reloaded game matches a continuous one.
            var skip = new bool[orbits.Count];
            for (int i = 0; i < orbits.Count; i++)
            {
                var orbit = orbits[i];
                bool justMarked = !orbit.SlowChecked && SlowOrbits.Classify(orbit);
                if (orbit.UpdateSlow && !justMarked)
                {
                    skip[i] = true;
                    continue;
                }
                if (TryRelativePosition(orbit, toDate, out var newPosition, out trueAnomalies[i]))
                    orbit._position = (Vector2)newPosition;
            }

            for (int i = 0; i < orbits.Count; i++)
            {
                if (!skip[i] && orbits[i].OwningEntity is not null)
                    MoveStateProcessor.ProcessForType(orbits[i], toDate, trueAnomalies[i]);
            }
            // Colonies turn with their bodies (map-zoom item 9).
            Pulsar4X.Colonies.ColonySites.RefreshAll(manager, toDate);
            return orbits.Count;
        }

        /// <summary>
        /// Parent-relative position at <paramref name="at"/>, falling back to the epoch position when
        /// that one is not finite or out of range. False when neither is usable (keep the old position).
        /// Shared by both orbit cadences and the exact position getter of a slow body.
        /// </summary>
        internal static bool TryRelativePosition(OrbitDB orbit, DateTime at, out Vector3 position, out double trueAnomaly)
        {
            trueAnomaly = OrbitMath.GetTrueAnomaly(orbit, at);
            position = OrbitMath.GetPosition(orbit, trueAnomaly);
            if (!IsUsableRelative(position) && orbit.Epoch != at)
            {
                trueAnomaly = OrbitMath.GetTrueAnomaly(orbit, orbit.Epoch);
                position = OrbitMath.GetPosition(orbit, trueAnomaly);
            }
            return IsUsableRelative(position);
        }

        /// <summary>
        /// this will also update any child positions.
        /// will be slightly slower than UpdateSystemOrbits as it walks the heirarchy
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="parentPositionDB"></param>
        /// <param name="toDate"></param>
        /// <returns></returns>
        public static int UpdateOrbit(Entity entity, PositionDB parentPositionDB, DateTime toDate)
        {
            if (!entity.TryGetDataBlob<OrbitDB>(out var entityOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            if (!entity.TryGetDataBlob<PositionDB>(out var entityPosition)) throw new KeyNotFoundException(nameof(PositionDB));
            int counter = 1;

            // Get our Parent-Relative coordinates.
            Vector3 newPosition = entityOrbitDB.GetPosition(toDate);
            if (!IsUsableRelative(newPosition) && entityOrbitDB.Epoch != toDate)
                newPosition = entityOrbitDB.GetPosition(entityOrbitDB.Epoch);
            if (!IsUsableRelative(newPosition))
                return counter;
            // Get our Absolute coordinates.
            entityOrbitDB._position = (Vector2)newPosition;
            entityPosition.AbsolutePosition = parentPositionDB.AbsolutePosition + newPosition;

            // Update our children.
            foreach (Entity child in entityOrbitDB.Children)
            {
                // RECURSION!
                counter += UpdateOrbit(child, entityPosition, toDate);
            }
            return counter;
        }

        const double MaxParentRelative_m = 1e14;

        static bool IsFiniteVec(Vector3 v)
            => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

        static bool IsUsableRelative(Vector3 r)
        {
            if (!IsFiniteVec(r))
                return false;
            double len = r.Length();
            return len >= 1 && len <= MaxParentRelative_m;
        }


        #region Orbit RelativePosition Calculations

        /// <summary>
        /// Gets the orbital vector, will be either Absolute or relative depending on static bool UserelativeVelocity
        /// </summary>
        /// <returns>The orbital vector.</returns>
        /// <param name="orbit">Orbit.</param>
        /// <param name="atDateTime">At date time.</param>
        public static Vector3 GetOrbitalVector(OrbitDB orbit, DateTime atDateTime)
        {
            if (_gameSettings.UseRelativeVelocity)
            {
                return orbit.InstantaneousOrbitalVelocityVector_m(atDateTime);
            }
            else
            {
                return orbit.AbsoluteOrbitalVector_m(atDateTime);
            }
        }

        public static Vector3 GetOrbitalInsertionVector(Vector3 departureVelocity, OrbitDB targetOrbit, DateTime arrivalDateTime)
        {
            if (_gameSettings.UseRelativeVelocity)
                return departureVelocity;
            else
            {
                var targetVelocity = targetOrbit.AbsoluteOrbitalVector_m(arrivalDateTime);
                return departureVelocity - targetVelocity;
            }
        }

        public static Entity FindSOIForPosition(StarSystem starSys, Vector3 AbsolutePosition)
        {
            var orbits = starSys.GetAllDataBlobsOfType<OrbitDB>();
            var withinSOIOf = new List<Entity>();
            foreach (var orbit in orbits)
            {
                var subOrbit = OrbitMath.FindSOIForOrbit(orbit, AbsolutePosition);
                if(subOrbit != null && subOrbit.OwningEntity != null)
                    withinSOIOf.Add(subOrbit.OwningEntity);
            }

            var closestDist = double.PositiveInfinity;
            Entity closestEntity = orbits[0].Root;
            foreach (var entity in withinSOIOf)
            {
                if (!entity.TryGetDataBlob<PositionDB>(out var entityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var pos = entityPositionDB.AbsolutePosition;
                var distance = (AbsolutePosition - pos).Length();
                if (distance < closestDist)
                {
                    closestDist = distance;
                    closestEntity = entity;
                }

            }
            return closestEntity;
        }


        #endregion
    }

    public class ChangeSOIProcessor : IInstanceProcessor
    {
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            //Early returns are guards to verify the InstanceProcessor is not stale.
            //Stale InstanceProcessor is normal, eg we might be adjusting the orbit, or already have adjusted the orbit.
            if(!entity.TryGetDataBlob<PositionDB>(out var posDB))
                return;

            // Guard: verify entity is actually near the SOI boundary.
            // If an EnterSOIProcessor fired first and changed the orbit, this interrupt is stale.
            // So is one for a ship that has left its orbit since (a warp has no orbit and no parent).
            if (!entity.TryGetDataBlob<OrbitDB>(out OrbitDB? oldOrbit))
                return;
            var parent = posDB.Parent;
            if(parent == null) throw new NullReferenceException("parent cannot be null");

            var shipRelPos = oldOrbit.GetPosition(atDateTime);
            var soiRadius = parent.GetSOI_m();
            // Still clearly inside: an earlier orbit left this interrupt behind.
            // The capture margin is not a detection radius.
            if (!double.IsFinite(soiRadius)
                || shipRelPos.Length() < soiRadius * (1.0 - OrbitMath.SoiExitEpsilon))
                return;

            var grandparent = parent.GetSOIParentEntity();
            var newParent = grandparent == null ? parent : grandparent;

            if (!parent.TryGetDataBlob<OrbitDB>(out var parentOrbit))
                return; // parent is the root star, can't exit further

            // Compute position and velocity relative to newParent from orbit equations
            // at atDateTime. GetRelativeFuturePosition/GetAbsoluteFutureVelocity return
            // values in the orbit parent's frame (not the position parent's), so we must
            // do the frame conversion manually.

            var parentRelPos = parentOrbit.GetPosition(atDateTime);
            var parentRelVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(parentOrbit, atDateTime);

            // Ship position/velocity relative to orbit parent (e.g., Moon)
            var shipRelVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(oldOrbit, atDateTime);

            // Convert to newParent frame (e.g., Earth): add parent's state relative to newParent
            var relPos = parentRelPos + shipRelPos;
            var relVel = parentRelVel + shipRelVel;

            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var myMass = massVolumeDB.MassTotal;
            if (!newParent.TryGetDataBlob<MassVolumeDB>(out var newParentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var gpMass = newParentMassVolumeDB.MassTotal;

            posDB.SetParent(newParent);

            var neworbit = OrbitDB.FromVector(newParent, myMass, gpMass, relPos, relVel, atDateTime);
            entity.SetDataBlob(neworbit);

            // SetDataBlob silently overwrites the old orbit without cleanup.
            // Null OwningEntity so MoveStateProcessor won't re-process the stale orbit.
            oldOrbit.OwningEntity = null;

            // Override stale RelativePosition from SetParent with orbit-equation-derived value
            posDB.RelativePosition = relPos;

            var soievent = Event.Create(EventType.SOIChanged, atDateTime,
                "Exited SOI of " + parent.GetDefaultName(),
                entity.FactionOwnerID, entity.Manager.ManagerID, entity.Id);
            entity.Manager?.Game.Events.Publish(soievent);
            EnterSOIProcessor.WakeTransfer(entity, atDateTime);
        }
    }

    /// <summary>
    /// An entry scan that found nothing left this interrupt at its horizon.
    /// A replaced orbit does not match <see cref="OrbitDB.RescanIsDue"/> and is ignored.
    /// </summary>
    public class SoiEntryRescanProcessor : IInstanceProcessor
    {
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<OrbitDB>(out var orbit))
                return;
            if (!orbit.RescanIsDue(atDateTime))
                return;
            orbit.ScheduleSOIEntryFrom(atDateTime);
        }
    }

    public class EnterSOIProcessor : IInstanceProcessor
    {
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if (!entity.HasDataBlob<OrbitDB>()) return;

            if (!entity.TryGetDataBlob<PositionDB>(out var posDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var parent = posDB.Parent;
            if (parent == null || !parent.HasDataBlob<OrbitDB>()) return;

            if (!entity.TryGetDataBlob<OrbitDB>(out var shipOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            // A new orbit schedules its own entry. This interrupt belonged to the previous one.
            if (!shipOrbit.EntryIsDue(atDateTime))
                return;
            if (!parent.TryGetDataBlob<OrbitDB>(out var parentOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));

            // Compute ship position at atDateTime from orbit equations (not stale PositionDB)
            // Both ship and children orbit the same parent, so positions are in the same frame
            var shipRelPos = shipOrbit.GetPosition(atDateTime);

            Entity? targetChild = null;
            double closestDist = double.MaxValue;
            Vector3 targetChildRelPos = Vector3.Zero;

            foreach (var child in parentOrbit.Children)
            {
                if (child == entity) continue;
                if (!child.HasDataBlob<OrbitDB>() || !child.HasDataBlob<MassVolumeDB>()) continue;

                // A sphere at or inside the body (Phobos) is not a frame change.
                if (!child.HasExteriorSoi()) continue;

                var childSOI = child.GetSOI_m();
                if (childSOI <= 0 || double.IsInfinity(childSOI)) continue;

                if (!child.TryGetDataBlob<OrbitDB>(out var childOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
                var childRelPos = childOrbit.GetPosition(atDateTime);
                var dist = (shipRelPos - childRelPos).Length();

                if (dist < childSOI && dist < closestDist)
                {
                    closestDist = dist;
                    targetChild = child;
                    targetChildRelPos = childRelPos;
                }
            }

            if (targetChild == null) return;  // Stale interrupt or edge case

            // Compute relative position and velocity from orbit equations at atDateTime
            var relPos = shipRelPos - targetChildRelPos;

            var shipVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(shipOrbit, atDateTime);
            if (!targetChild.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var childVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbitDB, atDateTime);
            var relVel = shipVel - childVel;

            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var myMass = massVolumeDB.MassTotal;
            if (!targetChild.TryGetDataBlob<MassVolumeDB>(out var targetChildMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var childMass = targetChildMassVolumeDB.MassTotal;

            // Hold a reference to the old orbit before it gets overwritten
            var oldOrbit = shipOrbit;

            posDB.SetParent(targetChild);

            var newOrbit = OrbitDB.FromVector(targetChild, myMass, childMass, relPos, relVel, atDateTime);
            entity.SetDataBlob(newOrbit);  // Triggers OnSetToEntity → may schedule SOI exit or further entry

            // EntityManager.SetDataBlob silently overwrites the old orbit in the store
            // without calling OnRemovedFromEntity or nulling OwningEntity. The old orbit
            // still points at our entity, so MoveStateProcessor would re-process it,
            // see a parent mismatch (old orbit parent=Earth vs posDB parent=Moon), call
            // SetParent(Earth), and overwrite RelativePosition with the old Earth-relative
            // value — producing the "snap to old position" bug. Null OwningEntity so
            // MoveStateProcessor skips the stale orbit.
            oldOrbit.OwningEntity = null;

            // Override stale RelativePosition (computed from stale AbsolutePosition in
            // SetParent) with the correct orbit-equation-derived value
            posDB.RelativePosition = relPos;

            var soievent = Event.Create(EventType.SOIChanged, atDateTime,
                "Entered SOI of " + targetChild.GetDefaultName(),
                entity.FactionOwnerID, entity.Manager.ManagerID, entity.Id);
            entity.Manager?.Game.Events.Publish(soievent);
            WakeTransfer(entity, atDateTime);
        }

        /// <summary>
        /// The transfer action waits on the frame change. The interrupt queue drops a
        /// same-instant add while processors are running, so wake the queue directly.
        /// </summary>
        internal static void WakeTransfer(Entity entity, DateTime atDateTime)
        {
            if (!entity.HasDataBlob<ActionQueueDB>() || entity.Manager?.Game == null)
                return;
            entity.Manager.Game.ProcessorManager
                .GetInstanceProcessor(nameof(ActionQueueProcessor))
                .ProcessEntity(entity, atDateTime);
        }
    }



    /// <summary>
    /// designed to be used for ships in combat etc where we need a more frequent position update.
    /// </summary>
    public class OrbitUpdateOftenProcessor : IHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromSeconds(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromTicks(0);

        public Type GetParameterType => typeof(OrbitUpdateOftenDB);


        public void Init(Game game)
        {
            //nothing needed to do in this one. still need this function since it's required in the interface.
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (!entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitUpdateOftenDB));
            DateTime toDate = entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            UpdateOrbit(orbit, toDate);
            MoveStateProcessor.ProcessForType(orbit, toDate);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var orbits = manager.GetAllDataBlobsOfType<OrbitUpdateOftenDB>();
            DateTime toDate = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            foreach (var orbit in orbits)
            {
                UpdateOrbit(orbit, toDate);
            }
            MoveStateProcessor.ProcessForType(orbits, toDate);
            return orbits.Count;
        }

        public static void UpdateOrbit(OrbitUpdateOftenDB entityOrbitDB, DateTime toDate)
        {
            Vector3 newPosition = entityOrbitDB.GetPosition(toDate);
            if (!IsUsableRelativeOften(newPosition))
            {
                if (entityOrbitDB.Epoch != toDate)
                    newPosition = entityOrbitDB.GetPosition(entityOrbitDB.Epoch);
                if (!IsUsableRelativeOften(newPosition))
                    return;
            }
            entityOrbitDB._position = (Vector2)newPosition;
        }

        static bool IsUsableRelativeOften(Vector3 r)
        {
            if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Z))
                return false;
            double len = r.Length();
            return len >= 1 && len <= 1e14;
        }
    }
}
using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Names;
using Pulsar4X.Storage;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Weapons
{
    public class MissileProcessor
    {
        /// <summary>
        /// Launches a salvo of <paramref name="count"/> missiles as one entity. The launcher kicks it toward the lead
        /// intercept point, the boost burn spends <see cref="MissileGuidanceDB.DefaultBoostFraction"/> of its Δv the same
        /// way, and <see cref="MissileGuidanceProcessor"/> takes it from there (Coast, then Terminal with ThrustToTarget).
        /// </summary>
        public static void LaunchMissile(Entity launchingEntity, Entity targetEntity, double launchForce, OrdnanceDesign missileDesign, int count)
        {
            var atDatetime = launchingEntity.Manager.StarSysDateTime;
            var parentPositionDB = launchingEntity.GetDataBlob<PositionDB>();

            CargoStorageDB cargo = launchingEntity.GetDataBlob<CargoStorageDB>();
            long numMis = cargo.TypeStores[missileDesign.CargoTypeID].CurrentStoreInUnits[missileDesign.ID];
            if (numMis < 1 || count < 1)
                return;
            if (count > numMis)
                count = (int)numMis;

            double wetMass = missileDesign.WetMass;
            double volume = MissileBody.ComputeVolume_m3(missileDesign);
            double launchSpeed = launchForce / wetMass;

            var missilePositionDB = (PositionDB)parentPositionDB.Clone();
            if(missilePositionDB.Parent == null) throw new NullReferenceException("missilePositionDB.Parent cannot be null");
            Vector3 parentVelocity = MoveMath.GetRelativeFutureVelocity(launchingEntity, atDatetime);

            string defaultName = "Missile";
            string factionsName = missileDesign.Name;
            if (count > 1)
            {
                defaultName += " x" + count;
                factionsName += " x" + count;
            }

            var newtmovedb = new NewtonMoveDB(missilePositionDB.Parent, parentVelocity);
            var guidance = new MissileGuidanceDB
            {
                TargetId = targetEntity.Id,
                LaunchedById = launchingEntity.Id,
                LaunchTime = atDatetime,
                Phase = MissileGuidancePhase.Boost,
                BodyRadius_m = MissileBody.BodyRadius_m(volume),
                BodyLength_m = MissileBody.BodyLength_m(volume),
            };

            foreach (var (design, _) in missileDesign.Components)
            {
                foreach (var atb in design.AttributesByType.Values)
                {
                    if (atb is OrdnancePayloadAtb payload)
                        guidance.Warheads.Add(MissileWarheadSpec.FromPayload(payload));
                }
            }

            List<BaseDataBlob> dataBlobs = new List<BaseDataBlob>();
            dataBlobs.Add(new ProjectileInfoDB(launchingEntity.Id, count));
            dataBlobs.Add(new ComponentInstancesDB());
            dataBlobs.Add(missilePositionDB);
            dataBlobs.Add(MassVolumeDB.NewFromMassAndVolume(wetMass, volume));
            dataBlobs.Add(new NameDB(defaultName, launchingEntity.FactionOwnerID,  factionsName));
            dataBlobs.Add(newtmovedb);
            dataBlobs.Add(new ActionQueueDB());
            dataBlobs.Add(guidance);
            var newMissile = Entity.Create();
            newMissile.FactionOwnerID = launchingEntity.FactionOwnerID;
            launchingEntity.Manager.AddEntity(newMissile, dataBlobs);

            foreach (var tuple in missileDesign.Components)
            {
                newMissile.AddComponent(tuple.design, tuple.count);
            }

            double boostDv = 0;
            if (newMissile.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtdb))
            {
                newtdb.SetFuel(missileDesign.WetMass - missileDesign.DryMass, missileDesign.WetMass);
                guidance.StartDeltaV_ms = newtdb.DeltaV;
                boostDv = newtdb.DeltaV * MissileGuidanceDB.DefaultBoostFraction;
            }
            guidance.BoostDeltaV_ms = boostDv;

            // Aim: straight-line lead on the target from the launcher, at the speed the kick and the boost add.
            Vector3 targetRelPos = targetEntity.GetDataBlob<PositionDB>().AbsolutePosition - parentPositionDB.AbsolutePosition;
            Vector3 targetRelVel = RelativeVelocity(targetEntity, launchingEntity, atDatetime);
            var (aim, interceptTime) = MissileGuidance.InterceptDirection(targetRelPos, targetRelVel, launchSpeed + boostDv);

            newtmovedb.CurrentVector_ms = parentVelocity + aim * launchSpeed;
            newtmovedb.ActionOnDateTime = atDatetime;
            newtmovedb.ManuverDeltaV = aim * boostDv;
            guidance.Facing = aim;

            foreach (var spec in guidance.Warheads)
            {
                if (spec.Trigger == TriggerTypes.Prox)
                    guidance.ProximityRadius_m = MissileGuidanceDB.DefaultProximityRadius_m;
                else if (spec.Trigger == TriggerTypes.Timer && !double.IsInfinity(interceptTime))
                    guidance.FuzeTimer_s = interceptTime;
            }

            CargoTransferProcessor.RemoveCargoItems(launchingEntity, missileDesign, count);
        }

        /// <summary>Velocity of a relative to b. Same SOI parent: parent-relative velocities, else absolute.</summary>
        static Vector3 RelativeVelocity(Entity a, Entity b, DateTime at)
        {
            if (a.GetDataBlob<PositionDB>().Parent == b.GetDataBlob<PositionDB>().Parent)
                return MoveMath.GetRelativeFutureVelocity(a, at) - MoveMath.GetRelativeFutureVelocity(b, at);
            return MoveMath.GetAbsoluteFutureVelocity(a, at) - MoveMath.GetAbsoluteFutureVelocity(b, at);
        }
    }
}

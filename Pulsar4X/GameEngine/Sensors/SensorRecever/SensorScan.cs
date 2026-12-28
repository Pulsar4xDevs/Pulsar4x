using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Pulsar4X.Datablobs;
using Pulsar4X.Ships;
using Pulsar4X.Interfaces;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Weapons;
using Pulsar4X.Orbital;

namespace Pulsar4X.Sensors
{
    public class SensorScan : IInstanceProcessor
    {

        public void TriggerProcess(Entity entity, DateTime atDateTime)
        {
            ProcessEntity(entity, atDateTime);
        }

        /// <summary>
        /// Queues the entity's next scan now unless one is queued: a ship built or refitted, a colony that installs a
        /// sensor, or a ship that moved to another system (whose old queue dropped it). Each scan queues the next.
        /// Missiles do not scan yet: a seeker's scan is the missile guidance plan (docs/plans/sensor-rework.md).
        /// </summary>
        internal static void QueueScan(Entity entity)
        {
            if (entity.Manager == null || entity.HasDataBlob<MissileGuidanceDB>())
                return;
            entity.Manager.ManagerSubpulses.AddEntityInteruptOnce(nameof(SensorScan), entity);
        }
        /// <summary>Where <paramref name="entity"/> scans from: its own position, or a colony's planet's. Null when it has neither.</summary>
        internal static Vector3? ScannerPosition(Entity entity)
        {
            if (entity.TryGetDataBlob<PositionDB>(out var position))
                return position.AbsolutePosition;
            if (entity.TryGetDataBlob<ColonyInfoDB>(out var colony) && colony.PlanetEntity != null && colony.PlanetEntity.TryGetDataBlob<PositionDB>(out var planet))
                return planet.AbsolutePosition;
            return null;
        }

        /// <summary>
        /// How long a contact is kept after the last detection before a missed scan drops it: one and a half scan times, so
        /// a single missed scan does not drop it (no flicker back to unknown). At least a minute.
        /// </summary>
        public static TimeSpan ContactHold(int scanTime_s) => TimeSpan.FromSeconds(Math.Max(60, scanTime_s * 1.5));

        //TODO: ReWrite this, instead of each component trying to do a scan,
        //multiple components should mix together to form a single suite and the ship itself should scan.
        //maybe the scan freqency /attribute.scanTime should just effect the chance of a detection.
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if(entity.Manager == null) throw new NullReferenceException("entity.Manager cannot be null");

            EntityManager manager = entity.Manager;
            Entity faction = entity.Manager.Game.Factions[entity.FactionOwnerID];

            if (!entity.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));//recever is a componentDB. not a shipDB
            if (position == null) //then it's probilby a colony
            {
                if (!entity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                if (!colonyInfoDB.PlanetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                position = positionDB;
            }
            
            if( entity.TryGetDataBlob<SensorAbilityDB>(out var sensorAbility))
            {
                // Missiles are left to MissileContacts, which looks for them every second: a scan minutes apart would
                // add and drop them out of step with it.
                var detectableEntitys = manager.GetAllEntitiesWithDataBlob<SensorProfileDB>();
                detectableEntitys.RemoveAll(e => e.HasDataBlob<ProjectileInfoDB>());
                sensorAbility.CurrentContacts = new List<(Entity, SensorReturnValues)>();
                double nextScanS = double.MaxValue;
                var here = position.AbsolutePosition;
                bool torchesAllowed = Emcon.AllowsSensorTorch(entity);
                var looks = new List<SensorLook>();
                for(int i = 0; i < sensorAbility.InstanceStates.Count; i++)
                {
                    var sensorAbl = sensorAbility.InstanceStates[i];
                    var sensorAtb = sensorAbility.InstanceAtributes[i];
                    var sensorMgr = manager.GetSensorContacts(entity.FactionOwnerID);
                    var heldUntil = atDateTime + ContactHold(sensorAtb.ScanTime);
                    // An active sensor's torch is on while its component is enabled and working and EMCON allows it
                    // (turning the component off, or EMCON passive or silent, is emission control): it lights targets for
                    // this scan and is heard by everyone else, at main-beam strength in its beam and the sidelobe share outside.
                    bool torchOn = false;
                    Func<Entity, Vector3, bool>? echoFilter = null;
                    double echoGain = 1;
                    if (sensorAtb.IsActive)
                    {
                        var instance = sensorAbl.ComponentInstance;
                        torchOn = torchesAllowed && instance.IsEnabled && instance.IsWorking;
                        if (torchOn)
                        {
                            var (axis, halfAngle, gain) = Aim(manager, sensorAbl, sensorAtb, here);
                            echoGain = gain;
                            if (axis is { } beamAxis)
                                echoFilter = (target, there) => InCone(there - here, beamAxis, halfAngle);
                            SensorTools.SetTorch(entity, instance.UniqueID, sensorAtb.RecevingWaveformCapabilty, sensorAtb.TorchPower_W, sensorAtb.BeamSolidAngle_sr, axis, halfAngle);
                        }
                        else
                            SensorTools.ClearTorch(entity, instance.UniqueID);
                    }
                    var detections = SensorTools.GetDetectedEntites(sensorAtb, here, detectableEntitys, atDateTime, faction.Id, true, torchOn, entity, echoFilter, echoGain);
                    
                    SensorInfoDB sensorInfo;
                    for (int j = 0; j < detections.Length; j++)
                    {
                        var detectionValues = detections[j];
                        var detectableEntity = detectableEntitys[j];
                        sensorAbility.CurrentContacts.Add((detectableEntity, detectionValues));
                        if (detectionValues.SignalStrength_W > 0.0)
                        {
                            
                            if (sensorAtb.IsEnergyGen)//if solar array not sensor
                            {
                                // A solar array is not a sensor and makes no contacts. Its output is
                                // set by EnergyGenHotloopProcessor; it has no fuel.
                            }
                            else if (sensorMgr.SensorContactExists(detectableEntity.Id))
                            {
                                //sensorInfo = knownContacts[detectableEntity.ID].GetDataBlob<SensorInfoDB>();
                                sensorInfo = sensorMgr.GetSensorContact(detectableEntity.Id).SensorInfo;
                                // DetectedEntity is not saved. The next scan still has the body.
                                if (sensorInfo.DetectedEntity == null)
                                    sensorInfo.DetectedEntity = detectableEntity;
                                sensorInfo.LatestDetectionQuality = detectionValues;
                                sensorInfo.LastDetection = atDateTime;
                                if (sensorInfo.HighestDetectionQuality.SignalQuality < detectionValues.SignalQuality)
                                    sensorInfo.HighestDetectionQuality.SignalQuality = detectionValues.SignalQuality;

                                if (sensorInfo.HighestDetectionQuality.SignalStrength_W < detectionValues.SignalStrength_W)
                                    sensorInfo.HighestDetectionQuality.SignalStrength_W = detectionValues.SignalStrength_W;
                                sensorInfo.Observe(detectionValues, entity.Id, atDateTime);
                                if (sensorInfo.HeldUntil != default && sensorInfo.HeldUntil < heldUntil)
                                    sensorInfo.HeldUntil = heldUntil;
                                if (sensorInfo.Track(detectableEntity, atDateTime))
                                    ContactTracking.OnDetected(manager, sensorMgr.GetSensorContact(detectableEntity.Id), faction.Id, atDateTime);
                                SensorEntityFactory.UpdateSensorContact(faction, sensorInfo);
                            }
                            else
                            {
                                var contact = new SensorContact(faction, detectableEntity, atDateTime);
                                contact.SensorInfo.LatestDetectionQuality = detectionValues;
                                contact.SensorInfo.HighestDetectionQuality = detectionValues;
                                contact.SensorInfo.Observe(detectionValues, entity.Id, atDateTime);
                                contact.SensorInfo.HeldUntil = heldUntil;
                                // The faction's clients add a newly seen entity to the map now, as for a missile
                                // contact (MissileContacts). A body seen by default is there already.
                                bool wasVisible = manager.IsEntityVisibleToFaction(detectableEntity, faction.Id);
                                sensorMgr.AddContact(contact);
                                OfficerSeatsDB.GrantWorkXp(entity, OfficerSeatRole.Sensors, atDateTime);
                                sensorAbl.CurrentContacts[detectableEntity.Id] = detectionValues;
                                if (!wasVisible || detectableEntity.HasDataBlob<ShipInfoDB>())
                                    manager.PublishContactChange(faction.Id, detectableEntity.Id, true);
                            }

                            // Being painted: a torch of theirs reaches this scanner at main-beam strength.
                            if (!sensorAtb.IsEnergyGen && Emcon.IsPaintedBy(sensorAtb, here, detectableEntity, (detectableEntity.TryGetDataBlob<PositionDB>(out var detectableEntityPositionDB) ? detectableEntityPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition))
                            {
                                if (sensorMgr.TryGetSensorContact(detectableEntity.Id, out var painter) && painter?.SensorInfo != null)
                                    painter.SensorInfo.PaintingUsAt = atDateTime;
                                Emcon.NotePainted(entity, detectableEntity, atDateTime);
                            }
                        }
                    }

                    looks.Add(new SensorLook(sensorAtb, torchOn, echoFilter, echoGain));
                    nextScanS = Math.Min(nextScanS, sensorAtb.ScanTime);
                }

                // Held through a missed scan, whichever scanner missed it; lost once nothing has seen it for its hold.
                var contacts = manager.GetSensorContacts(entity.FactionOwnerID);
                contacts.LoseUnrefreshed(manager, atDateTime);
                GhostDisproof.Check(entity, contacts, looks, here, atDateTime);
                foreach (var sensorAbl in sensorAbility.InstanceStates)
                    foreach (var id in sensorAbl.CurrentContacts.Keys.Where(id => !contacts.SensorContactExists(id)).ToList())
                    {
                        sensorAbl.CurrentContacts.Remove(id, out var last);
                        sensorAbl.OldContacts[id] = last;
                    }

                // The first planet scan (docs/plans/sensor-rework.md): bodies resolved to the gate open for colonies.
                PlanetScan.ScanBodies(entity, sensorAbility, here, atDateTime);

                // One rescan for the whole entity: this pass already scanned every sensor. Queuing one per sensor
                // made each rescan queue as many again, so a ship with two sensors doubled its scans every scan time.
                // A scan run from outside the queue (the new game's first pass, a test) leaves a queued one in place.
                if (sensorAbility.InstanceStates.Count > 0 && !manager.ManagerSubpulses.HasEntityInterupt(this.TypeName, entity))
                    manager.ManagerSubpulses.AddEntityInterupt(atDateTime + TimeSpan.FromSeconds(nextScanS), this.TypeName, entity);
            }
        }

        /// <summary>
        /// Where an active sensor's torch points this scan (<see cref="SensorReceiverAbility.Pointing"/>): the axis (null for
        /// a full-sky sweep), the half-angle heard at main-beam strength, and the echo gain its dwell earns
        /// (<see cref="ActiveSensorMath.PointedGain"/>). A lock on a target that is gone, or in another system, falls back to a sweep.
        /// </summary>
        internal static (Vector3? axis, double halfAngle_rad, double gain) Aim(EntityManager manager, SensorReceiverAbility state, SensorReceiverAtb receiver, Vector3 here)
        {
            switch (state.Pointing)
            {
                case SensorPointing.Sector when state.SectorAxis.Length() > 0 && state.SectorHalfAngle_rad > 0 && state.SectorHalfAngle_rad < Math.PI:
                {
                    double half = Math.Max(state.SectorHalfAngle_rad, ActiveSensorMath.BeamHalfAngle_rad(receiver.BeamSolidAngle_sr));
                    return (state.SectorAxis, half, ActiveSensorMath.PointedGain(ActiveSensorMath.ConeSolidAngle_sr(half)));
                }
                case SensorPointing.Lock when state.LockTargetId >= 0
                                              && manager.TryGetEntityById(state.LockTargetId, out var target) && target.IsValid
                                              && target.TryGetDataBlob<PositionDB>(out var targetPosition):
                {
                    var axis = targetPosition.AbsolutePosition - here;
                    if (axis.Length() <= 0)
                        break;
                    double half = ActiveSensorMath.BeamHalfAngle_rad(receiver.BeamSolidAngle_sr);
                    return (axis, half, ActiveSensorMath.PointedGain(receiver.BeamSolidAngle_sr));
                }
            }
            return (null, 0, 1);
        }

        /// <summary>True when <paramref name="direction"/> is within <paramref name="halfAngle_rad"/> of <paramref name="axis"/>.</summary>
        internal static bool InCone(Vector3 direction, Vector3 axis, double halfAngle_rad)
        {
            double lengths = direction.Length() * axis.Length();
            if (lengths <= 0)
                return true;
            return Math.Acos(Math.Clamp(Vector3.Dot(direction, axis) / lengths, -1, 1)) <= halfAngle_rad;
        }
    }
}

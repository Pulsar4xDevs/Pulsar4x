using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Weapons;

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
        //TODO: ReWrite this, instead of each component trying to do a scan,
        //multiple components should mix together to form a single suite and the ship itself should scan.
        //maybe the scan freqency /attribute.scanTime should just effect the chance of a detection.
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if(entity.Manager == null) throw new NullReferenceException("entity.Manager cannot be null");

            EntityManager manager = entity.Manager;
            Entity faction = entity.Manager.Game.Factions[entity.FactionOwnerID];

            var position = entity.GetDataBlob<PositionDB>();//recever is a componentDB. not a shipDB
            if (position == null) //then it's probilby a colony
                position = entity.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<PositionDB>();
            
            if( entity.TryGetDataBlob<SensorAbilityDB>(out var sensorAbility))
            {
                // Missiles are left to MissileContacts, which looks for them every second: a scan minutes apart would
                // add and drop them out of step with it.
                var detectableEntitys = manager.GetAllEntitiesWithDataBlob<SensorProfileDB>();
                detectableEntitys.RemoveAll(e => e.HasDataBlob<ProjectileInfoDB>());
                sensorAbility.CurrentContacts = new List<(Entity, SensorReturnValues)>();
                double nextScanS = double.MaxValue;
                for(int i = 0; i < sensorAbility.InstanceStates.Count; i++)
                {
                    var sensorAbl = sensorAbility.InstanceStates[i];
                    var sensorAtb = sensorAbility.InstanceAtributes[i];
                    var sensorMgr = manager.GetSensorContacts(entity.FactionOwnerID);
                    // An active sensor's torch is on while its component is enabled and working (turning the component
                    // off is emission control): it lights targets for this scan and is heard by everyone else.
                    bool torchOn = false;
                    if (sensorAtb.IsActive)
                    {
                        var instance = sensorAbl.ComponentInstance;
                        torchOn = instance.IsEnabled && instance.IsWorking;
                        if (torchOn)
                            SensorTools.SetTorch(entity, instance.UniqueID, sensorAtb.RecevingWaveformCapabilty, sensorAtb.TorchPower_W, sensorAtb.BeamSolidAngle_sr);
                        else
                            SensorTools.ClearTorch(entity, instance.UniqueID);
                    }
                    var detections = SensorTools.GetDetectedEntites(sensorAtb, position.AbsolutePosition, detectableEntitys, atDateTime, faction.Id, true, torchOn, entity);
                    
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
                                SensorEntityFactory.UpdateSensorContact(faction, sensorInfo);
                            }
                            else
                            {
                                var contact = new SensorContact(faction, detectableEntity, atDateTime);
                                sensorMgr.AddContact(contact);
                                sensorAbl.CurrentContacts[detectableEntity.Id] = detectionValues;
                            }

                        }
                        else if (sensorMgr.SensorContactExists(detectableEntity.Id) && sensorAbl.CurrentContacts.ContainsKey(detectableEntity.Id))
                        {
                            sensorAbl.CurrentContacts.Remove(detectableEntity.Id);
                            sensorAbl.OldContacts[detectableEntity.Id] = detectionValues;
                            sensorMgr.RemoveContact(detectableEntity.Id);
                        }
                    }

                    nextScanS = Math.Min(nextScanS, sensorAtb.ScanTime);
                }

                // One rescan for the whole entity: this pass already scanned every sensor. Queuing one per sensor
                // made each rescan queue as many again, so a ship with two sensors doubled its scans every scan time.
                // A scan run from outside the queue (the new game's first pass, a test) leaves a queued one in place.
                if (sensorAbility.InstanceStates.Count > 0 && !manager.ManagerSubpulses.HasEntityInterupt(this.TypeName, entity))
                    manager.ManagerSubpulses.AddEntityInterupt(atDateTime + TimeSpan.FromSeconds(nextScanS), this.TypeName, entity);
            }
        }
    }
}

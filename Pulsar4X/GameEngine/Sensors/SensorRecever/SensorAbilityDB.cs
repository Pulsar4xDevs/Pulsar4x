using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Sensors;

namespace Pulsar4X.Sensors
{
    public class SensorAbilityDB : BaseDataBlob
    {
        public new static List<Type> GetDependencies() => new List<Type>() { typeof(ComponentInstancesDB) };

 
        public List<(Entity entity, SensorReturnValues returnValues)> CurrentContacts = new();
        /// <summary>
        /// NOTE: the below InstanceAtributes list assumes parity with the InstanceStates list,
        /// Do not manupulate either list other than with SensorTools.SetInstances
        /// </summary>
        public List<SensorReceiverAtb> InstanceAtributes = new List<SensorReceiverAtb>();
        /// <summary>
        /// NOTE: the below InstanceStates list assumes parity with the above InstanceAtributes list,
        /// Do not manupulate either list other than with SensorTools.SetInstances
        /// </summary>
        public List<SensorReceiverAbility> InstanceStates = new List<SensorReceiverAbility>();
        public SensorAbilityDB()
        {
        }

        public SensorAbilityDB(SensorAbilityDB db)
        {

        }

        /// <summary>
        /// A ship moving to another system is added there blob by blob; its queued scan stayed behind in the old
        /// system's queue, so queue one here. A new blob has no instances yet: <see cref="SensorTools.SetInstances"/>
        /// queues its first scan once it has.
        /// </summary>
        internal override void OnSetToEntity()
        {
            if (InstanceStates.Count > 0)
                SensorScan.QueueScan(OwningEntity!);
        }

        public override object Clone()
        {
            return new SensorAbilityDB(this);
        }
    }
}
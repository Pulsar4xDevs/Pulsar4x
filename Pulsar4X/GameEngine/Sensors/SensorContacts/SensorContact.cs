using System;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Messaging;
using Pulsar4X.Movement;
using Pulsar4X.Names;

namespace Pulsar4X.Sensors
{
    public enum DataFrom
    {
        Parent,
        Sensors,
        Memory
    }

    public class SensorContact
    {
        public int ActualEntityId;
        public Entity ActualEntity;

        public SensorInfoDB SensorInfo;
        public SensorPositionDB Position;
        //public SensorOrbitDB Orbit;

        public string Name = "UnNamed";

        [JsonConstructor]
        public SensorContact() { }

        public SensorContact(Entity factionEntity, Entity actualEntity, DateTime atDateTime)
        {
            ActualEntity = actualEntity;
            ActualEntityId = actualEntity.Id;
            SensorInfo = new SensorInfoDB(factionEntity, actualEntity, atDateTime);
            Position = new SensorPositionDB(actualEntity.GetDataBlob<PositionDB>());
            var factionInfoDB = factionEntity.GetDataBlob<FactionInfoDB>();
            SensorContactRetention.ForgetDestroyed(factionInfoDB, atDateTime, factionEntity.Manager?.Game?.Settings?.Retention);
            // A re-acquired entity: this contact replaces the faction's old one, and the old one stops listening,
            // so each entity has one contact and one EntityRemoved subscription per faction.
            if (factionInfoDB.SensorContacts.TryGetValue(actualEntity.Id, out var old) && old != null && old != this)
                old.Unsubscribe();
            factionInfoDB.SensorContacts[actualEntity.Id] = this;
            Name = actualEntity.GetDataBlob<NameDB>().GetName(factionEntity);

            MessagePublisher.Instance.Subscribe(MessageTypes.EntityRemoved, EntityRemoved, msg => msg.EntityId != null && msg.EntityId.Value == actualEntity.Id);
        }

        async Task EntityRemoved(Message message)
        {
            await Task.Run(() => Position.GetDataFrom = DataFrom.Memory);
        }

        /// <summary>Stops listening for the entity's removal (the contact was replaced or forgotten).</summary>
        internal void Unsubscribe()
        {
            MessagePublisher.Instance.Unsubscribe(MessageTypes.EntityRemoved, EntityRemoved);
        }

    }
}
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Messaging;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Engine.Sensors
{
    /// <summary>
    /// System sensor contacts.
    /// one per faction per system
    /// </summary>
    public class SystemSensorContacts
    {
        [JsonProperty]
        public int FactionId;

        [JsonProperty]
        Dictionary<int, SensorContact> _sensorContactsByEntityId = new ();

        [JsonProperty]
        public XThreadData<Message> Changes = new XThreadData<Message>();

        /// <summary>
        /// A contact regained within this long of its last detection is flicker: it is not logged again
        /// (<see cref="EventType.ContactGained"/>).
        /// </summary>
        public static readonly TimeSpan ReacquireLogGap = TimeSpan.FromMinutes(5);

        /// <summary>Lost contacts by entity id, with when each was last detected, for <see cref="ReacquireLogGap"/>.</summary>
        [JsonProperty]
        Dictionary<int, DateTime> _lostLastSeen = new ();

        [JsonConstructor]
        public SystemSensorContacts() { }

        public SystemSensorContacts(Entity faction)
        {
            FactionId = faction.Id;
        }

        public bool SensorContactExists(int actualEntityGuid)
        {
            return _sensorContactsByEntityId.ContainsKey(actualEntityGuid);
        }

        public SensorContact GetSensorContact(int actualEntityId)
        {
            return _sensorContactsByEntityId[actualEntityId];
        }

        public bool TryGetSensorContact(int entityId, out SensorContact? sensorContact)
        {
            if(_sensorContactsByEntityId.ContainsKey(entityId))
            {
                sensorContact = _sensorContactsByEntityId[entityId];
                return true;
            }

            sensorContact = null;
            return false;
        }

        internal void AddContact(SensorContact sensorContact)
        {
            _sensorContactsByEntityId.Add(sensorContact.ActualEntityId, sensorContact);
            Changes.Write(Message.Create(MessageTypes.EntityAdded, sensorContact.ActualEntity.Id));
            LogGained(sensorContact);
        }
        internal void RemoveContact(int ActualEntityId)
        {
            if (_sensorContactsByEntityId.ContainsKey(ActualEntityId))
            {
                var contact = _sensorContactsByEntityId[ActualEntityId];
                _sensorContactsByEntityId.Remove(ActualEntityId);
                Changes.Write(Message.Create(MessageTypes.EntityRemoved, ActualEntityId));
                if (contact.SensorInfo != null)
                    RememberLost(ActualEntityId, contact.SensorInfo.LastDetection);
            }
        }

        /// <summary>
        /// Logs a new contact to the faction (<see cref="EventType.ContactGained"/>): one entry when the contact is
        /// made, and again when it is regained after <see cref="ReacquireLogGap"/> or more without a detection. Its own
        /// entities and the bodies every faction sees by default (<see cref="VisibleByDefaultDB"/>) are not logged. The entry
        /// says whether the contact was known already or is a friend's, which decides if it pauses the clock
        /// (<see cref="FactionEventLog.ContactPauses"/>).
        /// </summary>
        void LogGained(SensorContact contact)
        {
            var entity = contact.ActualEntity;
            var manager = entity?.Manager;
            if (entity == null || manager?.Game == null || entity.FactionOwnerID == FactionId || entity.HasDataBlob<VisibleByDefaultDB>())
                return;
            DateTime at = contact.SensorInfo?.LastDetection ?? manager.StarSysDateTime;
            bool lostHere = _lostLastSeen.Remove(entity.Id, out var lastSeen);
            if (lostHere && at - lastSeen < ReacquireLogGap)
                return;
            var traits = ContactTraits.None;
            // The faction's own memory forgets a lost missile (MissileContacts), so the contacts lost here count too.
            if (contact.SeenBefore || lostHere)
                traits |= ContactTraits.Known;
            if (manager.Game.Factions.TryGetValue(FactionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info)
                && info.Stances.TryGetValue(entity.FactionOwnerID, out var stance)
                && stance is FactionStance.Friendly or FactionStance.Allied)
                traits |= ContactTraits.Friendly;
            string text = $"New contact: {KindOf(entity)} {contact.Name}.";
            manager.Game.Events.Publish(Event.Create(EventType.ContactGained, at, text, FactionId, manager.ManagerID, entity.Id,
                contactTraits: traits));
            if (MissileTargeting.IsHostileShip(manager.Game, FactionId, entity) && entity.FactionOwnerID != Game.NeutralFactionId
                && faction != null)
            {
                GameEngine.Engine.Orders.CombatIntel.NoteSighting(faction, entity, at);
                Pulsar4X.GeoSurveys.FleetSurveySystemPlan.WakeFleets(manager, FactionId);
            }
        }

        /// <summary>Keeps when a lost contact was last seen; entries older than <see cref="ReacquireLogGap"/> are dropped once there are many.</summary>
        void RememberLost(int entityId, DateTime lastSeen)
        {
            _lostLastSeen[entityId] = lastSeen;
            if (_lostLastSeen.Count <= 256)
                return;
            foreach (var old in _lostLastSeen.Where(kv => lastSeen - kv.Value >= ReacquireLogGap).Select(kv => kv.Key).ToList())
                _lostLastSeen.Remove(old);
        }

        static string KindOf(Entity entity)
        {
            if (entity.HasDataBlob<ProjectileInfoDB>())
                return "missile";
            if (entity.HasDataBlob<ShipInfoDB>())
                return "ship";
            if (entity.HasDataBlob<ColonyInfoDB>())
                return "colony";
            if (entity.HasDataBlob<SystemBodyInfoDB>())
                return "body";
            return "object";
        }
        public List<SensorContact> GetAllContacts()
        {
            return _sensorContactsByEntityId.Values.ToList();
        }
        public List<int> GetAllContactIds()
        {
            return _sensorContactsByEntityId.Keys.ToList();
        }
    }
}
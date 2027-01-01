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
        /// How long a contact must have been lost before seeing it again notes a hostile sighting for the faction's officers
        /// and wakes its survey fleets. Every re-sighting is logged whatever this is (<see cref="LogGained"/>).
        /// This may be retuned later.
        /// </summary>
        public static readonly TimeSpan ReacquireLogGap = TimeSpan.FromHours(6);

        /// <summary>Lost contacts by entity id, with when each was last detected.</summary>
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

        /// <summary>
        /// Adds a contact. A ship found where its ghost said it would be takes the ghost's place and keeps what was known of it.
        /// Every sighting is logged (<see cref="LogGained"/>).
        /// </summary>
        internal void AddContact(SensorContact sensorContact)
        {
            _sensorContactsByEntityId.Add(sensorContact.ActualEntityId, sensorContact);
            Changes.Write(Message.Create(MessageTypes.EntityAdded, sensorContact.ActualEntity.Id));

            var manager = sensorContact.ActualEntity.Manager;
            if (sensorContact.SensorInfo?.Motion == null || manager?.Game == null || !manager.Game.Factions.TryGetValue(FactionId, out var faction))
            {
                LogGained(sensorContact);
                return;
            }

            DateTime at = sensorContact.SensorInfo.LastDetection;
            var watch = manager.Game.SensorWatch;
            var ghost = TakeGhost(sensorContact.ActualEntityId);
            // Aged out, but the watch has not come round to it yet.
            if (ghost != null && at - ghost.LastDetection >= watch.GhostLifetime(faction))
                ghost = null;
            bool onTrack = ghost != null && ghost.Matches(sensorContact.SensorInfo.Motion, manager, at, watch.GhostToleranceFactor(faction));
            if (onTrack)
            {
                sensorContact.SensorInfo.CarryFrom(ghost!.SensorInfo);
                LogGained(sensorContact, ghost, onTrack: true);
                if (at - ghost.LastDetection >= ReacquireLogGap)
                    NoteHostile(sensorContact.ActualEntity, faction, at);
            }
            else
                LogGained(sensorContact, ghost);
            foreach (var system in manager.Game.Systems)
                if (system != manager)
                    system.FindSensorContacts(FactionId)?.DropGhost(system, sensorContact.ActualEntityId, GhostEnd.FoundElsewhere, at);
            ContactTracking.OnDetected(manager, sensorContact, FactionId, at, ghost, onTrack);
        }

        /// <summary>
        /// Nothing has detected the contact for its hold: a ship becomes a ghost, moving on as it was last seen to
        /// (<see cref="GhostContact"/>), and anything else is dropped. A ship whose owner shares its position stays on the map
        /// anyway and leaves none.
        /// </summary>
        internal void LoseContact(EntityManager manager, int entityId)
        {
            if (!TryGetSensorContact(entityId, out var contact))
                return;
            var ghost = GhostContact.Of(contact!);
            if (ghost != null && !FactionStanceRules.Granted(manager.Game, ghost.OwnerFactionId, FactionId, FactionGrants.Positions))
            {
                _sensorContactsByEntityId.Remove(entityId);
                Changes.Write(Message.Create(MessageTypes.EntityRemoved, entityId));
                lock (_ghostsByEntityId)
                    _ghostsByEntityId[entityId] = ghost;
            }
            else
                RemoveContact(entityId);
            manager.PublishContactChange(FactionId, entityId, manager.IsShownTo(FactionId, entityId));
        }

        /// <summary>
        /// Loses every contact made by a scan that nothing has detected in its hold (<see cref="SensorInfoDB.HeldUntil"/>),
        /// whichever scanner made it.
        /// </summary>
        internal void LoseUnrefreshed(EntityManager manager, DateTime now)
        {
            foreach (var contact in GetAllContacts())
                if (contact.SensorInfo != null && contact.SensorInfo.HeldUntil != default && now >= contact.SensorInfo.HeldUntil)
                    LoseContact(manager, contact.ActualEntityId);
        }

        /// <summary>The faction's ghosts in this system: ships its sensors have lost, by entity id. Locked: a ship found in one system drops its ghost in another.</summary>
        [JsonProperty]
        Dictionary<int, GhostContact> _ghostsByEntityId = new ();

        public List<GhostContact> GetGhosts()
        {
            lock (_ghostsByEntityId)
                return _ghostsByEntityId.Values.ToList();
        }

        public GhostContact? GetGhost(int entityId)
        {
            lock (_ghostsByEntityId)
                return _ghostsByEntityId.GetValueOrDefault(entityId);
        }

        GhostContact? TakeGhost(int entityId)
        {
            lock (_ghostsByEntityId)
            {
                _ghostsByEntityId.Remove(entityId, out var ghost);
                return ghost;
            }
        }

        /// <summary>
        /// Drops a ghost and tells the faction's clients. A tracked one is always reported; a hostile one only when it was
        /// disproved, not when it grew old.
        /// </summary>
        internal void DropGhost(EntityManager manager, int entityId, GhostEnd end, DateTime at)
        {
            var ghost = TakeGhost(entityId);
            if (ghost == null)
                return;
            manager.PublishContactChange(FactionId, entityId, manager.IsShownTo(FactionId, entityId));
            // The detection that found it reports it.
            if (end == GhostEnd.FoundElsewhere)
                return;
            string text = end == GhostEnd.Disproved
                ? $"Track lost: {ghost.Name} is not where it was predicted to be."
                : $"Track lost: {ghost.Name} has not been seen for {(at - ghost.LastDetection).TotalDays:0} days.";
            if (ContactTracking.OnTrackLost(manager, FactionId, entityId, at, text) || end != GhostEnd.Disproved)
                return;
            if (manager.Game.Factions.TryGetValue(FactionId, out var faction) && faction.TryGetDataBlob<FactionInfoDB>(out var info) && ghost.IsHostileTo(info))
                manager.Game.Events.Publish(Event.Create(EventType.ContactTrackLost, at, text, FactionId, manager.ManagerID, entityId));
        }

        /// <summary>Drops the ghosts older than the watch keeps them (<see cref="ISensorWatchProvider.GhostLifetime"/>).</summary>
        internal void ExpireGhosts(EntityManager manager, DateTime now)
        {
            if (!manager.Game.Factions.TryGetValue(FactionId, out var faction))
                return;
            var lifetime = manager.Game.SensorWatch.GhostLifetime(faction);
            foreach (var ghost in GetGhosts())
                if (now - ghost.LastDetection >= lifetime)
                    DropGhost(manager, ghost.EntityId, GhostEnd.Expired, now);
        }

        /// <summary>
        /// The entity has left the system or is no more. A contact that was watching it goes with it, and says so when it is
        /// tracked; a ghost stays, as nothing of ours saw it go.
        /// </summary>
        internal void EntityGone(EntityManager manager, Entity entity, bool jumped)
        {
            if (!TryGetSensorContact(entity.Id, out var contact))
                return;
            RemoveContact(entity.Id);
            ContactTracking.OnTrackLost(manager, FactionId, entity.Id, manager.StarSysDateTime,
                jumped ? $"{contact!.Name} left the system." : $"{contact!.Name} is gone.");
        }

        /// <summary>Drops a contact with no ghost (<see cref="LoseContact"/> leaves one).</summary>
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
        /// Logs a contact to the faction (<see cref="EventType.ContactGained"/>), the same in single player and multiplayer and
        /// for NPCs as for the player: one when the contact is first made, and one each time it is regained after being lost.
        /// The faction's log folds them into one entry with a count (<see cref="FactionEventLog"/>). Its own
        /// entities and the bodies every faction sees by default (<see cref="VisibleByDefaultDB"/>) are not logged. The entry
        /// says whether the contact was known already or is a friend's, which decides if it pauses the clock
        /// (<see cref="FactionEventLog.ContactPauses"/>). A faction that shares its ship positions with us
        /// (<see cref="FactionGrants.Positions"/>) has nothing to surprise us with: its contacts are not logged.
        /// </summary>
        /// <param name="ghost">The ghost the ship was found away from, if it had one.</param>
        void LogGained(SensorContact contact, GhostContact? ghost = null, bool onTrack = false)
        {
            var entity = contact.ActualEntity;
            var manager = entity?.Manager;
            if (entity == null || manager?.Game == null || entity.FactionOwnerID == FactionId || entity.HasDataBlob<VisibleByDefaultDB>())
                return;
            DateTime at = contact.SensorInfo?.LastDetection ?? manager.StarSysDateTime;
            bool lostHere = _lostLastSeen.Remove(entity.Id, out var lastSeen);
            if (ghost != null)
            {
                lostHere = true;
                lastSeen = ghost.LastDetection;
            }
            var traits = ContactTraits.None;
            int previous = 0;
            if (manager.Game.Factions.TryGetValue(FactionId, out var observer)
                && observer.TryGetDataBlob<FactionInfoDB>(out var observerInfo) && observerInfo.EventLog != null)
                previous = ContactLog.Count(observerInfo.EventLog.GetEvents(), FactionId, entity.Id);
            // The faction's own memory forgets a lost missile (MissileContacts), so the contacts lost here and its log count too.
            if (contact.SeenBefore || lostHere || previous > 0)
                traits |= ContactTraits.Known;
            if (manager.Game.Factions.TryGetValue(FactionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info)
                && info.Stances.TryGetValue(entity.FactionOwnerID, out var stance)
                && stance is FactionStance.Friendly or FactionStance.Allied)
                traits |= ContactTraits.Friendly;
            string text = traits.HasFlag(ContactTraits.Known)
                ? $"Contact seen again: {KindOf(entity)} {contact.Name}."
                : $"New contact: {KindOf(entity)} {contact.Name}.";
            if (ghost != null && !onTrack)
                text = text.Substring(0, text.Length - 1) + ", off its predicted track.";
            if (!FactionStanceRules.Granted(manager.Game, entity.FactionOwnerID, FactionId, FactionGrants.Positions))
                manager.Game.Events.Publish(Event.Create(EventType.ContactGained, at, text, FactionId, manager.ManagerID, entity.Id,
                    contactTraits: traits, sightingCount: previous + 1));
            // A ship found on its predicted track notes hostile sightings in AddContact, as before.
            bool longGap = !lostHere || at - lastSeen >= ReacquireLogGap;
            if (faction != null && !onTrack && longGap)
                NoteHostile(entity, faction, at);
        }

        /// <summary>The faction's officers note a hostile ship seen again after a gap, and its survey fleets think again.</summary>
        void NoteHostile(Entity entity, Entity faction, DateTime at)
        {
            var manager = entity.Manager!;
            if (!MissileTargeting.IsHostileShip(manager.Game, FactionId, entity) || entity.FactionOwnerID == Game.NeutralFactionId)
                return;
            GameEngine.Engine.Orders.CombatIntel.NoteSighting(faction, entity, at);
            Pulsar4X.GeoSurveys.FleetSurveySystemPlan.WakeFleets(manager, FactionId);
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
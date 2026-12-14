using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// Missiles as faction sensor contacts. A missile lives seconds to minutes, and sensor scans run a minute or more
    /// apart, so <see cref="SensorScan"/> leaves missiles out and this pass looks for them once per guidance tick (one
    /// second) in each system that has missiles in flight. For every missile and every other faction with sensors in the
    /// system, the faction's working receivers (ships and colonies; not missile seekers) look at the missile with
    /// <see cref="MissileTargeting.Detects"/>: sunlight off its body, its plume while it burns, and the echo of an active
    /// sensor whose torch is on. The first receiver that sees it is enough. A detection makes or refreshes the faction's
    /// contact; a contact not refreshed for <see cref="LoseAfter_s"/> is dropped. The map draws a hostile missile only
    /// while the faction holds this contact.
    ///
    /// Cost: missiles x factions x receivers detections per second at most. The receiver that saw a missile last is
    /// tried first, so a missile in steady view costs one detection a faction.
    /// </summary>
    public static class MissileContacts
    {
        /// <summary>A missile contact not detected for this long is dropped, s. Shorter gaps do not make the map flicker.</summary>
        public const double LoseAfter_s = 5;

        sealed class Receiver
        {
            public SensorReceiverAtb Atb = null!;
            public Vector3 Position;
            public bool Torch;
        }

        sealed class State
        {
            public DateTime LastRun = DateTime.MinValue;
            /// <summary>(faction, missile) to the index in that faction's receiver list that saw the missile last.</summary>
            public readonly Dictionary<(int, int), int> LastSeenBy = new();
            /// <summary>Contacts this pass made, so the faction's memory of a missile is dropped with it.</summary>
            public readonly Dictionary<(int, int), SensorContact> Made = new();
        }

        static readonly ConditionalWeakTable<EntityManager, State> States = new();

        /// <summary>
        /// Runs the pass for <paramref name="manager"/> at <paramref name="now"/>, once per time. Returns the number of
        /// contacts made.
        /// </summary>
        public static int Update(EntityManager manager, DateTime now)
        {
            var state = States.GetOrCreateValue(manager);
            lock (state)
            {
                if (state.LastRun == now)
                    return 0;
                state.LastRun = now;
                return Run(manager, now, state);
            }
        }

        static int Run(EntityManager manager, DateTime now, State state)
        {
            var game = manager.Game;
            var receivers = Receivers(manager);
            int made = 0;
            var seenKeys = new HashSet<(int, int)>();

            foreach (var missile in manager.GetAllEntitiesWithDataBlob<ProjectileInfoDB>())
            {
                if (!missile.IsValid || !missile.TryGetDataBlob<PositionDB>(out _))
                    continue;
                foreach (var (factionId, list) in receivers)
                {
                    if (factionId == missile.FactionOwnerID)
                        continue;
                    var key = (factionId, missile.Id);
                    seenKeys.Add(key);
                    var contacts = manager.GetSensorContacts(factionId);
                    if (TrySee(list, missile, state, key, out var quality))
                    {
                        if (contacts.TryGetSensorContact(missile.Id, out var contact) && contact!.SensorInfo != null)
                        {
                            contact.SensorInfo.LastDetection = now;
                            contact.SensorInfo.LatestDetectionQuality = quality;
                            if (contact.SensorInfo.HighestDetectionQuality.SignalStrength_W < quality.SignalStrength_W)
                                contact.SensorInfo.HighestDetectionQuality = quality;
                        }
                        else if (game.Factions.TryGetValue(factionId, out var faction))
                        {
                            contact = new SensorContact(faction, missile, now);
                            contact.SensorInfo.LatestDetectionQuality = quality;
                            contact.SensorInfo.HighestDetectionQuality = quality;
                            contacts.AddContact(contact);
                            state.Made[key] = contact;
                            manager.PublishContactChange(factionId, missile.Id, true);
                            made++;
                        }
                    }
                    else
                        DropIfStale(manager, factionId, missile.Id, now, state);
                }
            }

            // A faction that no longer has a working receiver here keeps no fresh sight of any missile.
            foreach (var key in new List<(int, int)>(state.Made.Keys))
            {
                if (seenKeys.Contains(key))
                    continue;
                if (manager.TryGetEntityById(key.Item2, out var missile) && missile.IsValid)
                    DropIfStale(manager, key.Item1, key.Item2, now, state);
                else
                    Forget(game, key, state); // the missile is gone; EntityManager already dropped the contact
            }
            return made;
        }

        /// <summary>Drops the faction's contact on the missile when it was last detected <see cref="LoseAfter_s"/> or more ago.</summary>
        static void DropIfStale(EntityManager manager, int factionId, int missileId, DateTime now, State state)
        {
            if (!manager.HasSensorContact(factionId, missileId))
                return;
            var contacts = manager.GetSensorContacts(factionId);
            contacts.TryGetSensorContact(missileId, out var contact);
            DateTime last = contact?.SensorInfo?.LastDetection ?? DateTime.MinValue;
            if ((now - last).TotalSeconds < LoseAfter_s)
                return;
            contacts.RemoveContact(missileId);
            manager.PublishContactChange(factionId, missileId, false);
            Forget(manager.Game, (factionId, missileId), state);
        }

        /// <summary>The faction forgets a missile contact this pass made: it stops listening for the missile's removal and leaves the faction's memory.</summary>
        static void Forget(Game game, (int factionId, int missileId) key, State state)
        {
            state.LastSeenBy.Remove(key);
            if (!state.Made.Remove(key, out var contact))
                return;
            contact.Unsubscribe();
            if (game.Factions.TryGetValue(key.factionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info)
                && info.SensorContacts.TryGetValue(key.missileId, out var held) && held == contact)
                info.SensorContacts.Remove(key.missileId);
        }

        /// <summary>Whether any receiver in <paramref name="list"/> detects the missile now, the one that saw it last first.</summary>
        static bool TrySee(List<Receiver> list, Entity missile, State state, (int, int) key, out SensorReturnValues quality)
        {
            quality = default;
            int first = state.LastSeenBy.TryGetValue(key, out var i) && i < list.Count ? i : 0;
            for (int n = 0; n < list.Count; n++)
            {
                int k = (first + n) % list.Count;
                var r = list[k];
                if (!MissileTargeting.Detects(r.Atb, r.Position, missile, r.Torch, out double snr))
                    continue;
                state.LastSeenBy[key] = k;
                quality = new SensorReturnValues { SignalStrength_W = snr * Math.Max(r.Atb.BestSensitivity_W, 1e-300) };
                return true;
            }
            return false;
        }

        /// <summary>The working receivers in the system by faction, in entity order: ships and colonies, not missiles.</summary>
        static Dictionary<int, List<Receiver>> Receivers(EntityManager manager)
        {
            var byFaction = new Dictionary<int, List<Receiver>>();
            var abilities = manager.GetAllDataBlobsOfType<SensorAbilityDB>();
            abilities.Sort((a, b) => (a.OwningEntity?.Id ?? 0).CompareTo(b.OwningEntity?.Id ?? 0));
            foreach (var sensors in abilities)
            {
                var owner = sensors.OwningEntity;
                if (owner == null || !owner.IsValid || owner.HasDataBlob<ProjectileInfoDB>())
                    continue;
                Vector3 here = FireControlTracking.PositionOf(owner);
                for (int i = 0; i < sensors.InstanceAtributes.Count && i < sensors.InstanceStates.Count; i++)
                {
                    var atb = sensors.InstanceAtributes[i];
                    var instance = sensors.InstanceStates[i].ComponentInstance;
                    if (atb.IsEnergyGen || !instance.IsEnabled || !instance.IsWorking)
                        continue;
                    if (!byFaction.TryGetValue(owner.FactionOwnerID, out var list))
                        byFaction[owner.FactionOwnerID] = list = new List<Receiver>();
                    list.Add(new Receiver
                    {
                        Atb = atb,
                        Position = here,
                        Torch = atb.IsActive && SensorTools.TorchIsOn(owner, instance.UniqueID),
                    });
                }
            }
            return byFaction;
        }
    }
}

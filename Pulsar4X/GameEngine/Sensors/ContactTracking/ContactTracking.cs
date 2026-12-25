using System;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// Contacts the player asked to be told about (docs/plans/sensor-rework.md, "Tracked contacts"): an alert
    /// (<see cref="EventType.TrackedContactAlert"/>) when a detection finds one off its course, in or out of warp, or away from
    /// its ghost, when its track is lost, and when it comes near a chosen place. Everything here is judged from what the
    /// faction's sensors saw, never from where the ship really is.
    /// </summary>
    public static class ContactTracking
    {
        /// <summary>A change of velocity under this is not reported, m/s: a station-keeping puff, or a rounding of the orbit.</summary>
        public const double MinDeltaV_ms = 10;

        /// <summary>In warp, a change of course under this share of the speed is not reported.</summary>
        public const double MinWarpChange = 0.01;

        /// <summary>A contact inside its range trigger must go out to this many times the range before it can alert again.</summary>
        public const double RangeRearm = 1.1;

        /// <summary>The faction's track on <paramref name="entityId"/>, or null when it is not tracked.</summary>
        public static ContactTrack? TrackOf(Game game, int factionId, int entityId)
            => game.Factions.TryGetValue(factionId, out var faction) && faction.TryGetDataBlob<FactionInfoDB>(out var info)
               && info.TrackedContacts.TryGetValue(entityId, out var track) ? track : null;

        /// <summary>The motion the faction last saw <paramref name="entityId"/> on, live contact or ghost, and the system. Null without either.</summary>
        static (EntityManager system, ContactMotion motion)? Seen(Game game, int factionId, int entityId)
        {
            foreach (var system in game.Systems)
                if (MotionIn(system, factionId, entityId) is { } motion)
                    return (system, motion);
            return null;
        }

        static ContactMotion? MotionIn(EntityManager system, int factionId, int entityId)
        {
            var contacts = system.FindSensorContacts(factionId);
            if (contacts == null)
                return null;
            if (contacts.TryGetSensorContact(entityId, out var contact))
                return contact!.SensorInfo?.Motion;
            return contacts.GetGhost(entityId)?.Motion;
        }

        /// <summary>Starts or stops tracking a ship the faction has a contact or a ghost on. Returns why not, or null when done.</summary>
        internal static string? SetTracked(Entity faction, int entityId, bool tracked)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return "Faction has no info.";
            if (!tracked)
            {
                info.TrackedContacts.Remove(entityId);
                return null;
            }
            if (info.TrackedContacts.ContainsKey(entityId))
                return null;
            var game = faction.Manager!.Game;
            if (Seen(game, faction.Id, entityId) is not { } seen)
                return "Our sensors have no ship contact there to track.";
            int limit = game.SensorWatch.TrackLimit(faction);
            if (info.TrackedContacts.Count >= limit)
                return $"The sensor watch can track {limit} contacts at once.";
            info.TrackedContacts[entityId] = new ContactTrack
            {
                EntityId = entityId,
                SystemId = seen.system.ManagerID,
                Baseline = seen.motion,
                Last = seen.motion,
            };
            return null;
        }

        /// <summary>
        /// Sets (<paramref name="range_m"/> over 0) or clears (0) the range trigger of a tracked contact. A contact already inside
        /// does not alert until it has left and come back. Returns why not, or null when done.
        /// </summary>
        internal static string? SetRange(Entity faction, int entityId, int targetId, double range_m)
        {
            var game = faction.Manager!.Game;
            var track = TrackOf(game, faction.Id, entityId);
            if (track == null)
                return "Track the contact first.";
            if (range_m == 0)
            {
                track.Range = null;
                return null;
            }
            if (!(range_m > 0) || !double.IsFinite(range_m))
                return "The range must be more than zero.";
            if (targetId == entityId)
                return "A contact cannot be measured from itself.";
            if (Seen(game, faction.Id, entityId) is not { } seen)
                return "The contact's track is lost.";
            var at = seen.system.StarSysDateTime;
            if (PlaceOf(seen.system, faction.Id, targetId, at) is not { } place)
                return "The range target must be a colony, body or ship we can see in the contact's system.";
            track.Range = new ContactRangeTrigger
            {
                TargetId = targetId,
                Range_m = range_m,
                Inside = (seen.motion.PositionAt(seen.system, at) - place).Length() <= range_m,
            };
            return null;
        }

        /// <summary>
        /// Compares a new detection of a tracked contact with the course it was on. <paramref name="ghost"/> is the ghost this
        /// detection replaced, if any, and <paramref name="onTrack"/> whether the ship was where the ghost said.
        /// </summary>
        internal static void OnDetected(EntityManager manager, SensorContact contact, int factionId, DateTime at, GhostContact? ghost = null, bool onTrack = true)
        {
            var track = TrackOf(manager.Game, factionId, contact.ActualEntityId);
            if (track == null || contact.SensorInfo.Motion is not { } now)
                return;
            var last = track.Last;
            bool burning = false;
            if (track.SystemId != manager.ManagerID)
                Alert(manager, factionId, track, TrackAlert.OffTrack, at, $"{contact.Name} was found again in {(manager is StarSystem system ? system.NameDB.GetName(factionId) : "another system")}.");
            else if (ghost != null && !onTrack)
            {
                double off = (now.PositionAt(manager, at) - ghost.PositionAt(manager, at)).Length();
                Alert(manager, factionId, track, TrackAlert.OffTrack, at, $"{contact.Name} was found again {Stringify.Distance(off)} from its predicted track.");
            }
            else if (last != null && now.Kind == ContactMotionKind.Static && last.Kind is ContactMotionKind.Orbit or ContactMotionKind.Coast)
                return; // its bubble is forming: the next detection sees the warp, or the orbit again
            else if (now.Kind == ContactMotionKind.Warp && last?.Kind != ContactMotionKind.Warp)
                Alert(manager, factionId, track, TrackAlert.EnteredWarp, at, $"{contact.Name} went into warp.");
            else if (last?.Kind == ContactMotionKind.Warp && now.Kind != ContactMotionKind.Warp)
                Alert(manager, factionId, track, TrackAlert.ExitedWarp, at, $"{contact.Name} dropped out of warp.");
            else if (track.Baseline is { } baseline && baseline.Kind != ContactMotionKind.Static && baseline.ParentId == now.ParentId)
            {
                var (position, velocity) = baseline.RelativeStateAt(at, ballistic: true);
                double deltaV = (now.Velocity - velocity).Length();
                double least = now.Kind == ContactMotionKind.Warp ? Math.Max(MinDeltaV_ms, MinWarpChange * velocity.Length()) : MinDeltaV_ms;
                if (deltaV <= least && (now.Position - position).Length() <= baseline.Tolerance_m(at))
                {
                    track.Last = now;
                    track.Burning = false;
                    return;
                }
                burning = true;
                if (!track.Burning)
                    Alert(manager, factionId, track, TrackAlert.CourseChanged, at, now.Kind == ContactMotionKind.Warp
                        ? $"{contact.Name} changed its warp course."
                        : $"{contact.Name} changed course: it is {Stringify.Velocity(deltaV)} off its old orbit.");
            }
            // Anything left (a new sphere of influence, a ship that was holding still) is the same flight seen from a new place.
            track.SystemId = manager.ManagerID;
            track.Baseline = now;
            track.Last = now;
            track.Burning = burning;
        }

        /// <summary>A tracked contact's track ended. False when it is not tracked, so the caller may log it another way.</summary>
        internal static bool OnTrackLost(EntityManager manager, int factionId, int entityId, DateTime at, string text)
        {
            var track = TrackOf(manager.Game, factionId, entityId);
            if (track == null)
                return false;
            Alert(manager, factionId, track, TrackAlert.TrackLost, at, text);
            return true;
        }

        /// <summary>Checks the range triggers of the faction's tracked contacts in this system, from where they were last seen to be going.</summary>
        internal static void CheckRanges(EntityManager manager, int factionId, DateTime at)
        {
            if (!manager.Game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return;
            foreach (var track in info.TrackedContacts.Values.ToList())
            {
                if (track.Range is not { } range || MotionIn(manager, factionId, track.EntityId) is not { } motion
                    || PlaceOf(manager, factionId, range.TargetId, at) is not { } place)
                    continue;
                double distance = (motion.PositionAt(manager, at) - place).Length();
                if (distance > range.Range_m * RangeRearm)
                    range.Inside = false;
                if (range.Inside || distance > range.Range_m)
                    continue;
                range.Inside = true;
                Alert(manager, factionId, track, TrackAlert.InRange, at,
                    $"{NameOf(manager, factionId, track.EntityId)} is within {Stringify.Distance(range.Range_m)} of {NameOf(manager, factionId, range.TargetId)}.");
            }
        }

        /// <summary>Where the faction sees <paramref name="entityId"/> at <paramref name="at"/>: a visible entity, or its ghost. Null when it sees neither.</summary>
        static Vector3? PlaceOf(EntityManager manager, int factionId, int entityId, DateTime at)
        {
            if (manager.TryGetEntityById(entityId, out var entity) && entity.IsValid && manager.IsEntityVisibleToFaction(entity, factionId)
                && SensorScan.ScannerPosition(entity) is { } here)
                return entity.HasDataBlob<ShipInfoDB>() ? ContactMotion.Capture(entity, at).PositionAt(manager, at) : here;
            return manager.FindGhost(factionId, entityId)?.PositionAt(manager, at);
        }

        /// <summary>The faction's own name for it: the contact's, the ghost's, or the entity's.</summary>
        internal static string NameOf(EntityManager manager, int factionId, int entityId)
        {
            var contacts = manager.FindSensorContacts(factionId);
            if (contacts != null && contacts.TryGetSensorContact(entityId, out var contact))
                return contact!.Name;
            if (manager.FindGhost(factionId, entityId) is { } ghost)
                return ghost.Name;
            return manager.TryGetEntityById(entityId, out var entity) ? entity.GetName(factionId) : "The contact";
        }

        static void Alert(EntityManager manager, int factionId, ContactTrack track, TrackAlert alert, DateTime at, string text)
        {
            if (manager.Game.SensorWatch.Raises(manager.Game.Factions[factionId], alert, track.EntityId))
                manager.Game.Events.Publish(Event.Create(EventType.TrackedContactAlert, at, text, factionId, manager.ManagerID, track.EntityId));
        }
    }
}

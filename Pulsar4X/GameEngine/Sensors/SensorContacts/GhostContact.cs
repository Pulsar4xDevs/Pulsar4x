using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Sensors;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Sensors
{
    /// <summary>Why a ghost was dropped.</summary>
    public enum GhostEnd
    {
        /// <summary>A sensor that would have seen the ship at the ghost's place did not.</summary>
        Disproved,
        /// <summary>Nothing has seen the ship for the ghost's lifetime.</summary>
        Expired,
        /// <summary>The ship was found in another system.</summary>
        FoundElsewhere,
    }

    /// <summary>
    /// A ship contact the faction's sensors have lost: what was known of it, moving on as it was last seen to
    /// (docs/plans/sensor-rework.md, "Ghost contacts"). It holds no reference to the ship, which may have burned, jumped or
    /// been destroyed since. A ghost is not a contact: nothing can lock or shoot it.
    /// </summary>
    public class GhostContact
    {
        /// <summary>How long after its last detection a ghost is kept.</summary>
        public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

        /// <summary>
        /// A sensor disproves a ghost only where it would have the ship at this signal to noise or better: at the edge of
        /// detection a miss proves nothing.
        /// </summary>
        public const double DisproofSignalToNoise = 2;

        [JsonProperty] public int EntityId { get; private set; }
        [JsonProperty] public int OwnerFactionId { get; private set; }
        [JsonProperty] public string Name { get; private set; } = "";
        [JsonProperty] public string ClassName { get; private set; } = "";
        [JsonProperty] public double Size_m { get; private set; }
        [JsonProperty] public double Mass_kg { get; private set; }
        /// <summary>The identification and range the contact had reached.</summary>
        [JsonProperty] public SensorInfoDB SensorInfo { get; private set; } = null!;
        [JsonProperty] public ContactMotion Motion { get; private set; } = null!;
        [JsonProperty] public ContactSignature? Signature { get; private set; }

        [JsonIgnore] public DateTime LastDetection => SensorInfo.LastDetection;

        [JsonConstructor]
        private GhostContact() { }

        /// <summary>The ghost of <paramref name="contact"/>, or null when it leaves none (anything but a ship).</summary>
        internal static GhostContact? Of(SensorContact contact)
        {
            var ship = contact.ActualEntity;
            if (contact.SensorInfo?.Motion == null || ship == null || !ship.TryGetDataBlob<ShipInfoDB>(out var info))
                return null;
            return new GhostContact
            {
                EntityId = contact.ActualEntityId,
                OwnerFactionId = ship.FactionOwnerID,
                Name = contact.Name,
                ClassName = info.Design?.Name ?? "",
                Size_m = SensorTools.TargetSize_m(ship),
                Mass_kg = ship.TryGetDataBlob<MassVolumeDB>(out var mass) ? mass.MassTotal : 0,
                SensorInfo = contact.SensorInfo,
                Motion = contact.SensorInfo.Motion,
                Signature = contact.SensorInfo.Signature,
            };
        }

        /// <summary>Where the ship should be at <paramref name="at"/>.</summary>
        public Vector3 PositionAt(EntityManager manager, DateTime at) => Motion.PositionAt(manager, at);

        /// <summary>True when <paramref name="found"/>, the motion a new detection saw, is on this ghost's course.</summary>
        internal bool Matches(ContactMotion found, EntityManager manager, DateTime at, double toleranceFactor)
            => (found.PositionAt(manager, at) - PositionAt(manager, at)).Length() <= Motion.Tolerance_m(at) * toleranceFactor;

        /// <summary>The faction treats the ghost's owner as an enemy (a missing stance is Hostile; an unowned ship is not one).</summary>
        internal bool IsHostileTo(FactionInfoDB viewer)
            => OwnerFactionId != Game.NeutralFactionId
               && (!viewer.Stances.TryGetValue(OwnerFactionId, out var stance) || stance == FactionStance.Hostile);
    }

    /// <summary>One receiver's look in a scan, for <see cref="GhostDisproof"/>.</summary>
    internal readonly record struct SensorLook(SensorReceiverAtb Receiver, bool TorchOn, Func<Entity, Vector3, bool>? EchoFilter, double EchoGain);

    /// <summary>
    /// A scan that would have seen the ship where its ghost is, and did not, drops the ghost at once
    /// (<see cref="SystemSensorContacts.DropGhost"/>).
    /// </summary>
    internal static class GhostDisproof
    {
        /// <summary>Checks every ghost of the scanner's faction against this scan. Run after the scan has promoted the ghosts it did find.</summary>
        internal static void Check(Entity scanner, SystemSensorContacts contacts, List<SensorLook> looks, Vector3 here, DateTime at)
        {
            var manager = scanner.Manager!;
            foreach (var ghost in contacts.GetGhosts())
            {
                if (ghost.Signature == null)
                    continue;
                var there = ghost.PositionAt(manager, at);
                if (BodyBlocks(scanner, ghost, there) || NotYetRisen(scanner, ghost, here, at))
                    continue;
                foreach (var look in looks)
                {
                    bool lit = look.TorchOn && (look.EchoFilter == null || look.EchoFilter(scanner, there));
                    if (ghost.Signature.SignalToNoise(look.Receiver, here, there, lit, look.EchoGain) < GhostContact.DisproofSignalToNoise)
                        continue;
                    contacts.DropGhost(manager, ghost.EntityId, GhostEnd.Disproved, at);
                    break;
                }
            }
        }

        /// <summary>The scanning colony's own body hides the ghost, by the rule the scan uses (<see cref="FireControlTracking.InSight"/>).</summary>
        static bool BodyBlocks(Entity scanner, GhostContact ghost, Vector3 there)
            => GroundStrike.IsGroundTarget(scanner)
               && GroundStrike.BodyOf(scanner)?.Id == ghost.Motion.ParentId
               && !GroundStrike.InSightOf(there, scanner);

        /// <summary>The ship is where its ghost says, and only the horizon kept this scan from seeing it: the ghost has risen just ahead of it.</summary>
        static bool NotYetRisen(Entity scanner, GhostContact ghost, Vector3 here, DateTime at)
        {
            var manager = scanner.Manager!;
            return manager.TryGetEntityById(ghost.EntityId, out var ship) && ship.IsValid && ship.TryGetDataBlob<PositionDB>(out var position)
                && !FireControlTracking.InSight(scanner, here, ship, position.AbsolutePosition)
                && ghost.Matches(ContactMotion.Capture(ship, at), manager, at, 1);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    /// <summary>Which ships a submunition bus or a bomb-pumped laser may turn on besides its own target.</summary>
    public static class MissileTargeting
    {
        /// <summary>
        /// True when faction <paramref name="factionId"/> treats <paramref name="other"/> as an enemy ship: it is a ship
        /// of another faction, and the stance toward that faction is Hostile (a missing stance is Hostile).
        /// </summary>
        public static bool IsHostileShip(Game game, int factionId, Entity other)
        {
            if (!other.IsValid || other.FactionOwnerID == factionId || !other.HasDataBlob<ShipInfoDB>())
                return false;
            if (game.Factions.TryGetValue(factionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info)
                && info.Stances.TryGetValue(other.FactionOwnerID, out var stance))
                return stance == FactionStance.Hostile;
            return true;
        }

        /// <summary>
        /// True when <paramref name="receiver"/> at <paramref name="here"/> detects <paramref name="target"/> now: the
        /// in-band triangle detection of everything the target emits and reflects
        /// (<see cref="SensorTools.AttenuatedForDistance"/>, <see cref="SensorTools.DetectonQuality"/>), plus, with
        /// <paramref name="torchOn"/>, the receiver's own torch echo. <paramref name="signalToNoise"/> is the detected
        /// signal over the receiver's best threshold, at least 1 when detected. A target with no profile is not seen.
        /// </summary>
        public static bool Detects(SensorReceiverAtb receiver, Vector3 here, Entity target, bool torchOn, out double signalToNoise)
        {
            signalToNoise = 0;
            if (receiver.IsEnergyGen || !target.TryGetDataBlob<SensorProfileDB>(out var profile) || !target.TryGetDataBlob<PositionDB>(out var position))
                return false;
            Vector3 there = position.AbsolutePosition;
            var signal = SensorTools.AttenuatedForDistance(profile, there, here);
            if (torchOn && receiver.IsActive)
                SensorTools.AddEcho(signal, receiver, FireControlTracking.EchoSigmaRho(target), (there - here).Length());
            var seen = SensorTools.DetectonQuality(receiver, signal);
            if (seen.SignalStrength_W <= 0)
                return false;
            double threshold = Math.Max(receiver.BestSensitivity_W, 1e-300);
            signalToNoise = Math.Max(1, (seen.SignalStrength_W + threshold) / threshold);
            return true;
        }

        /// <summary>
        /// True when <paramref name="observer"/>'s side knows where <paramref name="target"/> is: its faction holds a
        /// sensor contact on it, it is ordnance the side sees by the map's rule (aimed at the side, or fired by a ship it
        /// sees: <see cref="EntityManager.OrdnanceVisible"/>; missiles have no sensor profile), or one of the observer's own receivers detects it now (a ship's or colony's sensors,
        /// active ones with their torch if it is on; a missile's seeker). This is the "from contacts" check that point
        /// defence, interceptor retargeting, submunitions and bomb-pumped lasers use instead of looking at every entity.
        /// </summary>
        public static bool Sees(Entity observer, Entity target)
        {
            var manager = observer.Manager;
            if (manager == null || !target.IsValid)
                return false;
            if (manager.HasSensorContact(observer.FactionOwnerID, target.Id))
                return true;
            // Ordnance has no sensor profile yet: a side sees it when it is aimed at the side or fired by a ship it sees.
            if (manager.OrdnanceVisible(target, observer.FactionOwnerID))
                return true;
            Vector3 here = FireControlTracking.PositionOf(observer);
            if (observer.TryGetDataBlob<SensorAbilityDB>(out var sensors))
            {
                for (int i = 0; i < sensors.InstanceAtributes.Count && i < sensors.InstanceStates.Count; i++)
                {
                    var atb = sensors.InstanceAtributes[i];
                    var instance = sensors.InstanceStates[i].ComponentInstance;
                    if (atb.IsEnergyGen || !instance.IsEnabled || !instance.IsWorking)
                        continue;
                    bool torch = atb.IsActive && SensorTools.TorchIsOn(observer, instance.UniqueID);
                    if (Detects(atb, here, target, torch, out _))
                        return true;
                }
            }
            if (observer.TryGetDataBlob<MissileGuidanceDB>(out var guidance) && guidance.Seeker != null)
            {
                bool torch = guidance.ActiveSeeker && SensorTools.TorchIsOn(observer, MissileGuidanceSources.SeekerTorchKey);
                if (Detects(guidance.Seeker, here, target, torch, out _))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Hostile ships near <paramref name="centre_m"/> (see <see cref="HostileShipsNear"/>) that <paramref name="observer"/>
        /// sees (<see cref="Sees"/>): what a submunition bus or a bomb-pumped laser may turn on.
        /// </summary>
        public static List<Entity> HostileShipsSeen(Entity observer, Vector3 centre_m, double radius_m, int excludeId)
        {
            var near = HostileShipsNear(observer.Manager!, observer.FactionOwnerID, centre_m, radius_m, excludeId);
            near.RemoveAll(ship => !Sees(observer, ship));
            return near;
        }

        /// <summary>
        /// Hostile ships (see <see cref="IsHostileShip"/>) in <paramref name="manager"/> whose centre is within
        /// <paramref name="radius_m"/> of <paramref name="centre_m"/>, nearest first (ties by entity id), leaving out
        /// <paramref name="excludeId"/>.
        /// </summary>
        public static List<Entity> HostileShipsNear(EntityManager manager, int factionId, Vector3 centre_m, double radius_m, int excludeId)
        {
            var found = new List<(Entity ship, double distance)>();
            foreach (var ship in manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.Id == excludeId || !IsHostileShip(manager.Game, factionId, ship)
                    || !ship.TryGetDataBlob<PositionDB>(out var pos))
                    continue;
                double d = (pos.AbsolutePosition - centre_m).Length();
                if (d <= radius_m)
                    found.Add((ship, d));
            }
            return found.OrderBy(f => f.distance).ThenBy(f => f.ship.Id).Select(f => f.ship).ToList();
        }
    }
}

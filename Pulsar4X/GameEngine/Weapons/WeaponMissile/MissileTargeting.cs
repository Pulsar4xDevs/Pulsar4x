using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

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

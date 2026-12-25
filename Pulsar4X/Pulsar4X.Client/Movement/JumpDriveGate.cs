using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Why the fleet window greys out Jump, and the note it shows while a drive charges. A refusal (null when Jump may
    /// be offered) greys the row; a note leaves it enabled. The snapshot's <c>CanJump</c> only says a drive is fitted,
    /// so the ship's <see cref="ShipSnapshot.JumpRefusal"/> and the fleet's <see cref="FleetSnapshot.AnyShipCanJump"/>
    /// decide. StillCharging is not a refusal: a jump order waits until the store is full enough.
    /// </summary>
    public static class JumpDriveGate
    {
        /// <summary>Null when Jump may be offered, else the tooltip. Only knows whether a drive is fitted.</summary>
        public static string? Refusal(bool canJump, bool fleet)
        {
            if (canJump)
                return null;
            return fleet
                ? "No ship in this fleet has a jump drive, so it cannot jump."
                : "This ship has no jump drive, so it cannot jump.";
        }

        /// <summary>Null when the ship may be ordered to jump (None or StillCharging), else why a jump would fail.</summary>
        public static string? Refusal(ShipSnapshot ship)
        {
            if (!ship.CanJump || ship.JumpRefusal == JumpRefusalReason.NoDrive)
                return Refusal(false, fleet: false);
            if (ship.JumpRefusal is JumpRefusalReason.None or JumpRefusalReason.StillCharging)
                return null;
            return "This ship cannot jump: " + Reason(ship) + ".";
        }

        /// <summary>The charging note while the ship's store is short of one jump, else null. Jump stays enabled.</summary>
        public static string? Note(ShipSnapshot ship)
        {
            if (!ship.CanJump || ship.JumpRefusal != JumpRefusalReason.StillCharging)
                return null;
            return "Still " + Reason(ship) + ". A jump order waits until the store holds enough.";
        }

        /// <summary>
        /// Null when some ship in the fleet can jump (<see cref="FleetSnapshot.AnyShipCanJump"/>), else the tooltip.
        /// With drives aboard that cannot take their ships, it gives the first such ship's reason.
        /// </summary>
        public static string? Refusal(FleetSnapshot fleet)
        {
            if (fleet.AnyShipCanJump)
                return null;
            if (!fleet.CanJump)
                return Refusal(false, fleet: true);
            var first = AllShips(fleet).FirstOrDefault(s => s.CanJump && Refusal(s) != null);
            return first == null
                ? "No ship in this fleet can jump now."
                : "No ship in this fleet can jump now. " + first.Name + ": " + Reason(first) + ".";
        }

        /// <summary>
        /// A note when the fleet can jump but no ship's store holds a jump yet, else null. Jump stays enabled.
        /// </summary>
        public static string? Note(FleetSnapshot fleet)
        {
            if (!fleet.AnyShipCanJump)
                return null;
            var ships = AllShips(fleet).ToList();
            if (ships.Any(s => s.CanJump && s.JumpRefusal == JumpRefusalReason.None)
                || !ships.Any(s => s.CanJump && s.JumpRefusal == JumpRefusalReason.StillCharging))
                return null;
            return "Still charging the jump drives. A jump order waits until the stores hold enough.";
        }

        /// <summary>The server's one line, or a stand-in when it sent none (an older server).</summary>
        static string Reason(ShipSnapshot ship)
        {
            if (!string.IsNullOrEmpty(ship.JumpRefusalText))
                return ship.JumpRefusalText;
            return ship.JumpRefusal switch
            {
                JumpRefusalReason.NoDrive => "no jump drive",
                JumpRefusalReason.HullTooHeavy => "the hull is too heavy for its jump drive",
                JumpRefusalReason.BatteriesTooSmall => "the ship cannot store the energy a jump takes",
                JumpRefusalReason.StillCharging => "charging the jump drive",
                JumpRefusalReason.Towing => "it has a hull in tow",
                _ => "",
            };
        }

        static IEnumerable<ShipSnapshot> AllShips(FleetSnapshot fleet)
            => fleet.Ships.Concat(fleet.SubFleets.SelectMany(AllShips));
    }
}

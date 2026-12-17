using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Ships;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// A creature's body (docs/plans/thrumbrood-combat-plan.md, slices A and B): when it is dead (the kill rule), and its death.
/// </summary>
public static class ThrumbroodBody
{
    /// <summary>
    /// The kill rule (Jon's Q4). A creature is dead when:
    /// 1. no organ is left alive; or
    /// 2. the lost organs weigh at least <see cref="ThrumbroodSettings.KillLostOrganShare"/> of all the organ mass it has grown; or
    /// 3. with <paramref name="checkStarving"/>: it has no living solar organ (solar-skin, solar-fins) and no living energy store.
    ///    A store that never grew counts as lost, so a young creature that loses its skin starves.
    /// </summary>
    public static bool IsDead(Entity creature, ThrumbroodDB db, bool checkStarving)
    {
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        if (db.Organs.All(o => o.Lost))
            return true;
        double recorded = db.RecordedOrganMass_kg;
        if (recorded > 0 && db.LostOrganMass_kg >= settings.KillLostOrganShare * recorded)
            return true;
        if (checkStarving)
        {
            bool solar = db.Organs.Any(o => !o.Lost && (o.Id == "solar-skin" || o.Id == "solar-fins"));
            bool store = db.Organs.Any(o => !o.Lost && o.Id == "energy-store");
            if (!solar && !store)
                return true;
        }
        return false;
    }

    /// <summary>An organ was newly marked lost (by a hit, or found gone in the daily pass): the mass follows the living organs.</summary>
    public static void OrganLost(Entity creature, ThrumbroodDB db)
    {
        ThrumbroodGrowth.UpdateMass(creature, db, ThrumbroodFactory.FactionDBOf(creature).Settings);
    }

    /// <summary>A dead creature goes, as a ship whose last part went (<see cref="ShipFactory.DestroyShip"/>).</summary>
    public static void Kill(Entity creature)
    {
        ShipFactory.DestroyShip(creature);
    }
}

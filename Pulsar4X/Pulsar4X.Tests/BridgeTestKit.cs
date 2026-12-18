using GameEngine.People;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Test ships with no parts get their command hardware as datablobs (docs/plans/bridge-levels-review.md): a Flag Bridge / CIC is a
/// <see cref="FlagBridgeDB"/> with its rating, a Flag Officer is a navy officer in its flag seat.
/// </summary>
static class BridgeTestKit
{
    /// <summary>Fits a Flag Bridge rated <paramref name="reach"/> and, when <paramref name="officerRank"/> is above 0, seats a Flag Officer of that rank.</summary>
    public static FlagBridgeDB AttachFlagBridge(Entity holder, FlagReach reach, int officerRank = 10)
    {
        var db = new FlagBridgeDB { Rated = reach };
        holder.SetDataBlob(db);
        if (officerRank > 0)
            SeatFlagOfficer(holder, officerRank);
        return db;
    }

    /// <summary>Seats a new navy officer of <paramref name="rank"/> in the holder's flag seat. Returns the officer.</summary>
    public static Entity SeatFlagOfficer(Entity holder, int rank)
    {
        var officer = CommanderFactory.Create(holder.Manager!, holder.FactionOwnerID, new CommanderDB("Flag " + rank, rank, CommanderTypes.Navy));
        var db = holder.GetDataBlob<FlagBridgeDB>();
        db.FlagOfficerID = officer.Id;
        officer.GetDataBlob<CommanderDB>().AssignedTo = holder.Id;
        return officer;
    }

    /// <summary>Seats a new navy officer of <paramref name="rank"/> as the ship's captain. Returns the officer.</summary>
    public static Entity SeatCaptain(Entity ship, int rank = 6)
    {
        var officer = CommanderFactory.Create(ship.Manager!, ship.FactionOwnerID, new CommanderDB("Captain " + rank, rank, CommanderTypes.Navy));
        ship.GetDataBlob<ShipInfoDB>().CommanderID = officer.Id;
        officer.GetDataBlob<CommanderDB>().AssignedTo = ship.Id;
        return officer;
    }

    /// <summary>Gives <paramref name="fleet"/> a working Well Flag Bridge on <paramref name="holder"/>, named as the fleet's HQ, so it takes fleet goals with or without a flagship.</summary>
    public static void FlagHeadquarters(Entity fleet, Entity holder, FlagReach reach = FlagReach.Well)
    {
        AttachFlagBridge(holder, reach);
        fleet.GetDataBlob<Pulsar4X.Fleets.FleetDB>().HeadquartersID = holder.Id;
    }

    /// <summary>The old tests' bridge levels: Ship seats give no flag, Planet seats a Well flag, System seats a System flag.</summary>
    public static void FlagForAdminLevel(Entity holder, AdminLevel level, int officerRank = 10)
    {
        if (level >= AdminLevel.System)
            AttachFlagBridge(holder, FlagReach.System, officerRank);
        else if (level >= AdminLevel.Colony)
            AttachFlagBridge(holder, FlagReach.Well, officerRank);
        else if (holder.HasDataBlob<FlagBridgeDB>())
            holder.RemoveDataBlob<FlagBridgeDB>(); // a plain Ship Bridge again
    }
}

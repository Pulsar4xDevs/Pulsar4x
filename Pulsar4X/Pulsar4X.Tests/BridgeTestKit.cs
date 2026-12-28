using System.Linq;
using System.Collections.Generic;
using GameEngine.People;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Fleets;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Tests.Salvage;

namespace Pulsar4X.Tests;

/// <summary>
/// Test ships with no parts get their command hardware as datablobs (docs/plans/bridge-levels-review.md): a Flag Bridge is a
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
        if (!holder.TryGetDataBlob<FlagBridgeDB>(out var db)) throw new KeyNotFoundException(nameof(FlagBridgeDB));
        db.FlagOfficerID = officer.Id;
        if (!officer.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        commanderDB.AssignedTo = holder.Id;
        return officer;
    }

    /// <summary>Seats a new navy officer of <paramref name="rank"/> as the ship's captain. Returns the officer.</summary>
    public static Entity SeatCaptain(Entity ship, int rank = 6)
    {
        var officer = CommanderFactory.Create(ship.Manager!, ship.FactionOwnerID, new CommanderDB("Captain " + rank, rank, CommanderTypes.Navy));
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        shipInfoDB.CommanderID = officer.Id;
        if (!officer.TryGetDataBlob<CommanderDB>(out var officerCommanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        officerCommanderDB.AssignedTo = ship.Id;
        return officer;
    }

    /// <summary>Gives <paramref name="fleet"/> a working Well Flag Bridge on <paramref name="holder"/>, named as the fleet's HQ, so it takes fleet goals with or without a flagship.</summary>
    public static void FlagHeadquarters(Entity fleet, Entity holder, FlagReach reach = FlagReach.Well)
    {
        AttachFlagBridge(holder, reach);
        if (!fleet.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Fleets.FleetDB));
        fleetDB.HeadquartersID = holder.Id;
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

/// <summary>
/// Real Early Tech ships for the bridge-level tests: the Starship (one Ship Bridge), the Starship with a second Command Room that is
/// only a Flag Bridge, the automated drone, and a hull with only that Flag Bridge (a station HQ stand-in).
/// </summary>
public abstract class BridgeShipsBase : SalvageTestBase
{
    int _designs;

    /// <summary>A Command Room with a Flag Deck rated <paramref name="reach"/> (1 Well, 2 System, 3 Sector) and no officer seats, as the stock CICs.</summary>
    protected ComponentDesign FlagPart(FlagReach reach)
    {
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "test-flag-bridge-" + (++_designs),
            Name = "Test CIC " + reach,
            TemplateId = "ship-command",
            Properties = new()
            {
                new ComponentDesignBlueprint.Property { Key = "Flag Deck", Value = new JValue((int)reach) },
                new ComponentDesignBlueprint.Property { Key = "Seat 1", Value = new JValue(0) },
            },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, _info.Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    /// <summary>The Starship with a <see cref="FlagPart"/> added: a flagship with a Ship Bridge and a Flag Bridge.</summary>
    protected Entity Flagship(string name, FlagReach reach = FlagReach.System)
    {
        var parts = _design.Components.ToList();
        parts.Add((FlagPart(reach), 1));
        return NewShip(_faction, name, design: new ShipDesign(_info, name + " design", parts, _design.Armor));
    }

    /// <summary>A hull with no Captain seat and a Flag Bridge: a station that can be a fleet's HQ.</summary>
    protected Entity Station(string name, FlagReach reach = FlagReach.System)
    {
        var parts = DroneDesign().Components.ToList();
        parts.Add((FlagPart(reach), 1));
        return NewShip(_faction, name, 300, new ShipDesign(_info, name + " design", parts, _design.Armor));
    }

    protected static ComponentInstance[] FlagBridges(Entity ship) => Parts(ship, GameEngine.Engine.Orders.CommandGate.IsFlagBridge).ToArray();

    /// <summary>A fleet of <paramref name="ships"/>, the first as flagship.</summary>
    protected Entity FleetOf(params Entity[] ships)
    {
        var fleet = FleetFactory.Create(_sol, _faction.Id, "Fleet");
        if (!fleet.TryGetDataBlob<FleetDB>(out var db)) throw new KeyNotFoundException(nameof(FleetDB));
        foreach (var ship in ships)
            db.AddChild(ship);
        if (ships.Length > 0)
            db.FlagShipID = ships[0].Id;
        return fleet;
    }

    protected static void EmptyChair(Entity ship) => (ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).CommanderID = -1;
}

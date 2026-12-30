using System;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Messaging;
using Pulsar4X.Names;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Towing;
using Pulsar4X.Weapons;

namespace Pulsar4X.GroundCombat;

/// <summary>A ship that is taken by boarders changes hands as it is, with its damage and its holds. Its old owner's orders, fleet and crew do not.</summary>
public static class ShipCapture
{
    /// <summary>Gives a ship to another faction, in a fleet of its own. Its crew is off it already in the books of whoever calls this.</summary>
    /// <param name="crewFrom">The ship that a prize crew comes from: as many as are needed to claim a wreck, but at most half of what it has. Null for none.</param>
    internal static void Take(Entity ship, int toId, Entity? crewFrom, DateTime at)
    {
        var game = ship.Manager.Game;
        int fromId = ship.FactionOwnerID;
        Entity from = game.Factions[fromId], to = game.Factions[toId];
        var toInfo = to.Need<FactionInfoDB>();
        var info = ship.Need<ShipInfoDB>();

        LeaveFleet(ship, from);
        ClearOrders(ship, at);

        // A tow is between hulls of one owner, so it parts, whichever end the ship is.
        Tow.Release(ship, at, "it was taken by boarders.");

        // The captain and the officers in the ship's other seats are among the prisoners.
        foreach (int officerId in OfficerSeatsDB.OfficersOn(ship))
            if (ship.Manager.TryGetGlobalEntityById(officerId, out var officer) && officer.IsValid)
            {
                from.Need<FactionInfoDB>().Commanders.Remove(officer);
                officer.Destroy();
            }
        info.CommanderID = -1;
        if (ship.TryGetDataBlob<OfficerSeatsDB>(out var seats))
            foreach (var seat in seats.Seats)
                seat.OfficerID = -1;
        if (ship.TryGetDataBlob<ShipCrewDB>(out var crew))
        {
            crew.CaptainAboard = false;
            int prize = 0;
            if (crewFrom != null && !ShipCrew.Automated(ship) && crewFrom.TryGetDataBlob<ShipCrewDB>(out var givers))
            {
                prize = Math.Min(WreckRules.PrizeCrew(info.Design.CrewReq), ShipCrew.CrewAboard(crewFrom) / 2);
                givers.Aboard -= prize;
            }
            crew.Aboard = prize;
        }

        if (!toInfo.KnownSystems.Contains(ship.Manager.ManagerID))
            toInfo.KnownSystems.Add(ship.Manager.ManagerID);
        ColonyCapture.HandOverGoods(ship, from, to);
        FactionSpawner.Rehome(ship, from, to);
        var names = ship.Need<NameDB>();
        string name = names.GetName(toId);
        if (!name.StartsWith("Prize ", StringComparison.Ordinal))
            names.SetName(toId, name = "Prize " + name);

        // It is no contact of the new owner's any more, and the old one has to find it like any other ship.
        ship.Manager.GetSensorContacts(toId).RemoveContact(ship.Id);
        toInfo.TrackedContacts.Remove(ship.Id);
        ship.Manager.PublishContactChange(toId, ship.Id, true);
        if (!ship.Manager.IsEntityVisibleToFaction(ship, fromId))
            ship.Manager.PublishContactChange(fromId, ship.Id, false);

        var fleet = FleetFactory.Create(ship.Manager, toId, name);
        var fleetDB = fleet.Need<FleetDB>();
        fleetDB.SetParent(to);
        fleetDB.AddChild(ship);
        fleetDB.FlagShipID = ship.Id;
        _ = game.Messages.Publish(Message.Create(MessageTypes.FleetReorganized, factionId: toId));
    }

    /// <summary>The ship leaves its fleet. When it was the flagship, another ship there is that now.</summary>
    static void LeaveFleet(Entity ship, Entity owner)
    {
        if (!owner.TryGetDataBlob<FleetDB>(out var fleets) || fleets.TryGetChild<FleetDB>(ship) is not FleetDB its || its.OwningEntity is not { } fleet)
            return;
        if (fleet == owner)
        {
            its.RemoveChild(ship);
            return;
        }
        var orders = owner.Manager.Game.OrderHandler;
        if (its.FlagShipID == ship.Id && its.Children.Where(c => c != ship && c.IsValid && c.HasDataBlob<ShipInfoDB>()).OrderBy(c => c.Id).FirstOrDefault() is { } next)
            orders.HandleOrder(FleetOrder.SetFlagShip(owner.Id, fleet, next));
        orders.HandleOrder(FleetOrder.UnassignShip(owner.Id, fleet, ship));
    }

    /// <summary>What the ship was told to do, was doing and was shooting at. Nobody aims at it any more either.</summary>
    static void ClearOrders(Entity ship, DateTime at)
    {
        if (ship.TryGetDataBlob<ActionQueueDB>(out var queue))
        {
            foreach (var action in queue.ActionList.ToList())
                CargoTransferOrphans.ReleaseOnDrop(action, at);
            queue.ActionList.Clear();
        }
        if (ship.HasDataBlob<GoalsDB>())
            ship.SetDataBlob(new GoalsDB());
        SalvageOps.StopSalvage(ship);
        BattleStrikes.Support(ship, null);
        if (ship.Need<ComponentInstancesDB>().TryGetStates<FireControlAbilityState>(out FireControlAbilityState[] controls))
            foreach (var control in controls)
            {
                if (control.IsEngaging)
                    SetOpenFireControlOrder.CeaseFire(ship, control);
                control.SetTarget(null!);
            }
        Wrecks.DropTargetsOn(ship);
    }
}

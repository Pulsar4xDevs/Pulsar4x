using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Names;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;
using Stringify = Pulsar4X.Api.Stringify;


namespace Pulsar4X.Storage;

public class CargoTransferOrder : EntityAction
{
    public enum Conditionals
    {
        TakeAvailibleAtOrder,
        WaitTillFull,
        WailTillEmpty,
        TakeAvailible

    }
    [JsonProperty]
    public Conditionals Condition {get; private set;} = Conditionals.TakeAvailibleAtOrder;
    [JsonProperty]
    public bool IsPrimaryEntity { get; private set; }

    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement | ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    /// <summary>
    /// Concurrent transfers 1222: another transfer may run beside this one unless both are between the same two ends and move a
    /// good in common (fuel beside cargo at one colony runs; two orders for the same ore at one colony wait their turn). Moves and
    /// other orders still wait for every transfer ahead of them.
    /// </summary>
    internal override bool RunsAlongside(EntityAction later)
    {
        if (later is not CargoTransferOrder other || TransferData == null || other.TransferData == null)
            return false;
        bool samePair = (TransferData.PrimaryEntity == other.TransferData.PrimaryEntity && TransferData.SecondaryEntity == other.TransferData.SecondaryEntity)
            || (TransferData.PrimaryEntity == other.TransferData.SecondaryEntity && TransferData.SecondaryEntity == other.TransferData.PrimaryEntity);
        if (!samePair)
            return true;
        foreach (var (mine, _) in TransferData.OrderedToTransfer)
            foreach (var (theirs, _) in other.TransferData.OrderedToTransfer)
                if (mine != null && theirs != null && mine.ID == theirs.ID)
                    return false;
        return true;
    }

    public override string Name => "Cargo Transfer";

    public override string Details
    {
        get
        {
            string otherEntity;
            if(_entityCommanding == TransferData.PrimaryEntity)
                otherEntity = TransferData.SecondaryEntity.GetName(RequestingFactionGuid);
            else
                otherEntity = TransferData.PrimaryEntity.GetName(RequestingFactionGuid);
            string detailStr = "With " + otherEntity + ".";
            if (Status == ActionStatus.Queued)
                detailStr += " Waiting to start";
            else
            {
                detailStr += " Transfering, " + Stringify.Quantity(AmountLeftToXfer(), "#.#") + " remaining." ;
            }
            return detailStr;
        }
    }


    internal override Entity EntityCommanding { get { return _entityCommanding; } }

    [JsonProperty]
    private CargoTransferDataDB TransferData { get; set; }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed || Status != ActionStatus.Running)
            return;
        if (_entityCommanding == null || !_entityCommanding.TryGetDataBlob<CargoTransferDB>(out var running) || running.LineOf(TransferData) == null)
            Fail("The cargo transfer is missing.");
    }




    private CargoTransferOrder(CargoTransferDataDB transferData)
    {
        TransferData = transferData;
    }

    public static bool CreateCommands(int faction, Entity primaryEntity, Entity secondaryEntity, List<(ICargoable item, long amount)> itemsToMove )
    {
        CargoTransferDataDB cargoData = new(primaryEntity, secondaryEntity, itemsToMove);
        var cmd1 = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = primaryEntity.Id,
            CreatedDate = primaryEntity.Manager.ManagerSubpulses.StarSysDateTime,
            IsPrimaryEntity = true,
        };
        bool primaryAccepted = primaryEntity.Manager.Game.OrderHandler.HandleOrder(cmd1);

        var cmd2 = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = secondaryEntity.Id,
            CreatedDate = primaryEntity.Manager.ManagerSubpulses.StarSysDateTime,
            IsPrimaryEntity = false
        };
        return secondaryEntity.Manager.Game.OrderHandler.HandleOrder(cmd2) && primaryAccepted;
    }

    /// <summary>
    /// Orders <paramref name="collector"/> (a ship with a shuttlebay) to take everything out of a salvage crate, or the cargo and
    /// fuel out of a wreck. Both are neutral, so any faction may do this; a crate removes itself once emptied, a wreck once nothing
    /// else is left in it either.
    /// </summary>
    /// <returns>False when <paramref name="crate"/> is not a crate or a wreck, is empty, or an order was refused.</returns>
    public static bool CreateCollectCommands(int faction, Entity collector, Entity crate)
    {
        if (!(CargoCrates.IsCrate(crate) || Pulsar4X.Salvage.Wrecks.IsWreck(crate)) || !collector.HasDataBlob<CargoStorageDB>())
            return false;
        var items = CargoCrates.Contents(crate);
        if (items.Count == 0)
            return false;
        return CreateCommands(faction, collector, crate, items);
    }

    /// <summary>
    /// Build a bilateral refuel transfer without enqueueing. Receiver is primary (WaitTillFull).
    /// Planner returns <paramref name="primary"/> in its action list and submits secondary separately
    /// so the supplier participates while move actions stay ordered ahead of the receiver's transfer.
    /// </summary>
    public static (CargoTransferOrder primary, CargoTransferOrder secondary) CreateRefuelPair(
        int faction,
        Entity receiver,
        Entity supplier,
        ICargoable fuel,
        Conditionals condition)
    {
        long amount = 0;
        if (condition == Conditionals.WaitTillFull)
        {
            if (!receiver.TryGetDataBlob<CargoStorageDB>(out var receiverCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            amount = CargoMath.GetFreeUnitSpace(receiverCargoStorageDB, fuel);
        }

        var itemList = new List<(ICargoable item, long amount)> { (fuel, amount) };
        var cargoData = new CargoTransferDataDB(receiver, supplier, itemList);
        var now = receiver.Manager.ManagerSubpulses.StarSysDateTime;

        var primary = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = receiver.Id,
            CreatedDate = now,
            IsPrimaryEntity = true,
            Condition = condition,
        };
        var secondary = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = supplier.Id,
            CreatedDate = now,
            IsPrimaryEntity = false,
            Condition = condition,
        };
        return (primary, secondary);
    }

    /// <summary>
    /// Build an unload without enqueueing. Ship is primary. Each amount is negative so ore
    /// leaves the ship. Caller submits secondary on the colony and returns primary in the plan.
    /// Create this only once the ship is already at the colony. The constructor escrows immediately.
    /// </summary>
    public static (CargoTransferOrder primary, CargoTransferOrder secondary) CreateUnloadPair(
        int faction,
        Entity ship,
        Entity colony,
        List<(ICargoable item, long amount)> items)
    {
        var cargoData = new CargoTransferDataDB(ship, colony, items);
        var now = ship.Manager.ManagerSubpulses.StarSysDateTime;

        var primary = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = ship.Id,
            CreatedDate = now,
            IsPrimaryEntity = true,
            Condition = Conditionals.TakeAvailibleAtOrder,
        };
        var secondary = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = colony.Id,
            CreatedDate = now,
            IsPrimaryEntity = false,
            Condition = Conditionals.TakeAvailibleAtOrder,
        };
        return (primary, secondary);
    }

    /// <summary>
    /// Build a load without enqueueing. Ship is primary. Each amount stays positive so goods
    /// leave the colony. Caller submits secondary on the colony. The constructor escrows immediately.
    /// </summary>
    public static (CargoTransferOrder primary, CargoTransferOrder secondary) CreateLoadPair(
        int faction,
        Entity ship,
        Entity colony,
        List<(ICargoable item, long amount)> items)
    {
        var cargoData = new CargoTransferDataDB(ship, colony, items);
        var now = ship.Manager.ManagerSubpulses.StarSysDateTime;

        var primary = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = ship.Id,
            CreatedDate = now,
            IsPrimaryEntity = true,
            Condition = Conditionals.TakeAvailibleAtOrder,
        };
        var secondary = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = colony.Id,
            CreatedDate = now,
            IsPrimaryEntity = false,
            Condition = Conditionals.TakeAvailibleAtOrder,
        };
        return (primary, secondary);
    }

    /// <summary>Units this transfer actually escrowed for one item. Zero when the line did not fit.</summary>
    internal long Taken(int itemId)
    {
        if (TransferData == null)
            return 0;
        long count = 0;
        foreach (var tup in TransferData.EscroHeldInPrimary)
        {
            if (tup.item != null && tup.item.ID == itemId)
                count += tup.count;
        }
        foreach (var tup in TransferData.EscroHeldInSecondary)
        {
            if (tup.item != null && tup.item.ID == itemId)
                count += tup.count;
        }
        return count;
    }

    /// <summary>
    /// Cargo drop pods 1219: units of the goods <paramref name="itemId"/> this transfer escrowed, open or packed in drop pods (each pack
    /// counted as the goods it holds). <paramref name="packed"/> is true when any went as packs.
    /// </summary>
    internal long TakenGoods(int itemId, out bool packed)
    {
        packed = false;
        if (TransferData == null)
            return 0;
        long count = 0;
        foreach (var held in new[] { TransferData.EscroHeldInPrimary, TransferData.EscroHeldInSecondary })
        {
            foreach (var tup in held)
            {
                if (tup.item == null)
                    continue;
                if (tup.item.ID == itemId)
                    count += tup.count;
                else if (tup.item is PackedCargo pack && pack.Contents.ID == itemId && tup.count > 0)
                {
                    count += tup.count * pack.UnitsPerPack;
                    packed = true;
                }
            }
        }
        return count;
    }

    internal bool HasData(CargoTransferDataDB data) => ReferenceEquals(TransferData, data);

    /// <summary>
    /// Cancel returns escrow, then drops the partner order. The caller removes this line.
    /// </summary>
    public override void Stop(DateTime at)
    {
        var data = TransferData;
        if (data == null)
            return;
        data.ReturnEscrow();
        RemovePartner(data.PrimaryEntity, data);
        RemovePartner(data.SecondaryEntity, data);
    }

    void RemovePartner(Entity entity, CargoTransferDataDB data)
    {
        if (entity == null || !entity.TryGetDataBlob<ActionQueueDB>(out var queue))
            return;
        queue.ActionList.RemoveAll(action =>
            !ReferenceEquals(action, this)
            && action is CargoTransferOrder other
            && other.HasData(data));
    }

    /// <summary>
    /// Single item conditional order.
    /// Assumes transfer from secondary to primary
    /// </summary>
    /// <param name="faction"></param>
    /// <param name="primaryEntity"></param>
    /// <param name="secondaryEntity"></param>
    /// <param name="item"></param>
    /// <param name="condition"></param>
    public static void CreateCommands(int faction, Entity primaryEntity, Entity secondaryEntity, ICargoable item,  Conditionals condition )
    {
        long amount = 0;
        if (condition == Conditionals.WaitTillFull)
        {
            if (!primaryEntity.TryGetDataBlob<CargoStorageDB>(out var primaryEntityCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            amount = CargoMath.GetFreeUnitSpace(primaryEntityCargoStorageDB, item);
        }

        List<(ICargoable item, long amount)> itemList = new List<(ICargoable item, long amount)>();
        itemList.Add((item, amount));
        CargoTransferDataDB cargoData = new(primaryEntity, secondaryEntity, itemList);

        var cmd1 = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = primaryEntity.Id,
            CreatedDate = primaryEntity.Manager.ManagerSubpulses.StarSysDateTime,
            IsPrimaryEntity = true,
            Condition = condition
        };
        primaryEntity.Manager.Game.OrderHandler.HandleOrder(cmd1);

        var cmd2 = new CargoTransferOrder(cargoData)
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = secondaryEntity.Id,
            CreatedDate = primaryEntity.Manager.ManagerSubpulses.StarSysDateTime,
            IsPrimaryEntity = false,
            Condition = condition
        };
        secondaryEntity.Manager.Game.OrderHandler.HandleOrder(cmd2);
    }

    /// <returns>True if at least one of the fleet's ships was issued a refuel transfer.</returns>
    public static bool CreateRefuelFleetCommand(Entity cargoFromEntity, Entity fleet)
    {
        var fleetOwner = fleet.GetFactionOwner;
        if (!fleetOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var cargoLibrary = factionInfoDB.Data.CargoGoods;
        bool anyIssued = false;
        if(fleet.TryGetDataBlob<FleetDB>(out var fleetDB))
        {
            var ships = fleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>());

            foreach (var ship in ships)
            {
                if(ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB))
                {
                    var fuelInfo = ship.GetFuelInfo(cargoLibrary);
                    ICargoable fuel = fuelInfo.Item1!;

                    CreateCommands(fleet.FactionOwnerID, ship, cargoFromEntity, fuel, Conditionals.WaitTillFull);
                    anyIssued = true;
                }
            }
        }
        return anyIssued;
    }


    /// <summary>
    /// Validates and actions the command.
    /// may eventualy need to return a responce instead of void.
    /// This creates a CargoTranferDB from the command, which does all the work.
    /// the command is to create and enqueue a CargoTransferDB.
    /// </summary>
    internal override void Execute(DateTime atDateTime)
    {
        if (!IsRunning)
        {
            // Concurrent transfers 1222: a line beside any transfer this end already runs.
            CargoTransferDB.Start(EntityCommanding, TransferData, atDateTime);
            MarkRunning();
        }
    }

    internal override bool IsValidCommand(Game game)
    {
        if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out var factionEntity, out _entityCommanding))
        {
            return true;
        }
        // A salvage crate or a wreck belongs to no one: any faction may use it as the other half of a transfer.
        if (!IsPrimaryEntity
            && game.Factions.ContainsKey(RequestingFactionGuid)
            && game.GlobalManager.TryGetGlobalEntityById(EntityCommandingGuid, out var crate)
            && (CargoCrates.IsCrate(crate) || Pulsar4X.Salvage.Wrecks.IsWreck(crate)))
        {
            _entityCommanding = crate;
            return true;
        }
        return false;
    }

    protected override void CheckProgress()
    {
        if(!IsRunning)
            return;

        switch (Condition)
        {
            case Conditionals.TakeAvailibleAtOrder:
            {
                if (AmountLeftToXfer() > 0)
                    return;
                break;
            }
            case Conditionals.WaitTillFull:
            {
                if (AmountLeftToXfer() > 0)
                    return;
                else //if we've transfered everything from the inital order, check if we can fit more
                {
                    for (int index = 0; index < TransferData.OrderedToTransfer.Count; index++)
                    {
                        (ICargoable item, long amount) tup = TransferData.OrderedToTransfer[index];
                        var amount = CargoMath.GetFreeUnitSpace(TransferData.PrimaryStorageDB, tup.item);
                        TransferData.UpdateEscro(tup.item, amount);
                    }
                    if (AmountLeftToXfer() > 0)
                        return;
                }
                break;
            }
            case Conditionals.WailTillEmpty:
                throw new NotImplementedException();
            case Conditionals.TakeAvailible:
                throw new NotImplementedException();
            default:
                throw new ArgumentOutOfRangeException();
        }
        // Finishing detaches the transfer, once: a finished order is not checked again.
        // Prefab drop pods 1219: only this order's own transfer. A finished order asked again after the next transfer on the same
        // entity started took that one's blob away, and the next transfer sat in escrow for ever.
        Succeed();
        if(CargoTransferDB.End(_entityCommanding, TransferData))
        {
            if (!_entityCommanding.TryGetDataBlob<CargoStorageDB>(out var entityCommandingCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            entityCommandingCargoStorageDB.EscroItems.Remove(TransferData);
            // A salvage crate with nothing left in it goes away, and so does a wreck with nothing left to salvage.
            CargoCrates.DestroyIfEmpty(_entityCommanding);
            Pulsar4X.Salvage.Wrecks.RemoveIfSpent(_entityCommanding);
        }
    }

    long AmountLeftToXfer()
    {
        long amount = 0;
        foreach (var tup in TransferData.EscroHeldInPrimary)
        {
            amount += tup.count;
        }
        foreach (var tup in TransferData.EscroHeldInSecondary)
        {
            amount += tup.count;
        }
        return amount;
    }

    /// <summary>
    /// Units already moved versus the original order. Null when there is no
    /// measurable total (including a WaitTillFull top-up that exceeds it).
    /// </summary>
    public double? TryGetProgress()
    {
        if (TransferData == null)
            return null;
        long total = 0;
        foreach (var tup in TransferData.OrderedToTransfer)
            total += tup.amount >= 0 ? tup.amount : -tup.amount;
        long left = AmountLeftToXfer();
        if (left < 0)
            left = 0;
        if (total <= 0)
            return left == 0 && Status is ActionStatus.Running or ActionStatus.Succeeded ? 1.0 : null;
        if (left > total)
            return null;
        return Pulsar4X.Api.OrderProgress.Fraction(total - left, total);
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

}
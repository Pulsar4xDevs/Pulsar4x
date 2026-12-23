using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// Empty chair. Escrow waits until this action starts, so a queue out of range holds nothing.
/// When <see cref="_plotDestination"/> is set, a finished load inserts the destination flight
/// and an unload immediately after itself.
/// </summary>
public class LoadGoodsAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement | ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    public override string Name => "Load goods";

    public override string Details => TransferSentence(loaded: false);

    [JsonProperty]
    int _colonyId;

    [JsonProperty]
    int _destId;

    [JsonProperty]
    bool _plotDestination;

    /// <summary>Cargo drop pods 1219: the goods go aboard packed in drop pods (<see cref="PackedCargo"/>).</summary>
    [JsonProperty]
    bool _packInDropPods;

    [JsonProperty]
    List<MoveGoodsLine> _lines = new();

    /// <summary>The ship's half. It is not queued beside this action. Both use the same lanes.</summary>
    [JsonProperty]
    CargoTransferOrder _shipOrder;

    /// <summary>Concurrent transfers 1222: the ship's half of a fuel top-off run beside the load (<see cref="FuelTopOff"/>).</summary>
    [JsonProperty]
    CargoTransferOrder _fuelOrder;

    /// <summary>The second IsFinished in one processor pass must not insert the flight twice.</summary>
    [JsonProperty]
    bool _followOn;

    /// <summary>Holding for stock that is in the source colony's industry queue.</summary>
    [JsonProperty]
    bool _waiting;

    [JsonProperty]
    bool _waitLogged;

    [JsonProperty]
    string _waitStatus = "";

    public override bool IsWaiting => _waiting;

    public override string StatusText => _waiting ? _waitStatus : "";

    [JsonConstructor]
    LoadGoodsAction() { }

    public static LoadGoodsAction Create(
        Entity ship, int colonyId, int destId, IReadOnlyList<MoveGoodsLine> lines, bool plotDestination, bool packInDropPods = false)
    {
        var now = ship.StarSysDateTime;
        // Cargo drop pods 1222: with a destination named, goods it cannot otherwise land on go packed, asked or not.
        if (destId != 0 && ship.Manager?.Game.GlobalManager.TryGetGlobalEntityById(destId, out var dest) == true)
            packInDropPods |= DropPods.PacksFor(ship, dest);
        return new LoadGoodsAction
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
            _colonyId = colonyId,
            _destId = destId,
            _plotDestination = plotDestination,
            _packInDropPods = packInDropPods,
            _lines = MoveGoodsPlan.CopyLines(lines),
        };
    }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        _shipOrder?.Rehydrate(game);
        _fuelOrder?.Rehydrate(game);
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out var entity))
            return false;
        _entityCommanding = entity;
        return true;
    }

    /// <summary>
    /// Concurrent transfers 1222: starts a fuel top-off at <paramref name="colony"/> beside the cargo, once per stop. The ship's half runs
    /// here, as <paramref name="ship"/>'s cargo half does; the colony's half is queued on the colony.
    /// </summary>
    internal static CargoTransferOrder StartTopOff(Entity ship, Entity colony, List<(ICargoable item, long amount)> items, DateTime atDateTime, Game game)
    {
        var fuel = FuelTopOff.Start(ship, colony, FuelTopOff.ItemsOf(items));
        if (fuel == null)
            return null;
        if (!fuel.IsValidCommand(game))
        {
            fuel.Stop(atDateTime);
            return null;
        }
        fuel.Execute(atDateTime);
        fuel.Status = ActionStatus.Running;
        return fuel;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (Status == ActionStatus.Failed)
            return;
        // A live transfer is already moving; the 10-minute action-queue hotloop
        // re-enters here only to start the next batch or to re-check production.
        if (_shipOrder != null)
            return;
        if (_entityCommanding == null)
        {
            FailHard("The colony is gone.");
            return;
        }

        var game = _entityCommanding.Manager.Game;
        if (!game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony))
        {
            FailHard("The colony is gone.");
            return;
        }
        if (!MarketExchangeAction.InRange(_entityCommanding, colony) || SurfaceLaunch.Rate(colony, _entityCommanding) <= 0)
        {
            FailHard(SurfaceLaunch.BlockedReason(colony, _entityCommanding, _entityCommanding.FactionOwnerID) ?? "out of range");
            return;
        }

        var remaining = RemainingLines();
        if (remaining.Count == 0)
        {
            ClearWait();
            return;
        }

        var clamped = MoveGoodsPlan.ClampLines(colony, _entityCommanding, remaining, useLoaded: false, pack: _packInDropPods, ShellShare());
        long partsShort = _packInDropPods ? MoveGoodsPlan.FeedParts(colony, _entityCommanding, remaining, ShellShare()) : 0;
        var shortIds = ShortItemIds(colony, remaining, clamped, partsShort);

        if (clamped.Count > 0)
        {
            if (!TryStartTransfer(atDateTime, game, colony, clamped))
                return;
            return;
        }

        // Nothing can move now: either the hold is full, or the source is short.
        if (shortIds.Count == 0)
        {
            ClearWait(); // no room (or nothing resolvable as a shortfall)
            return;
        }

        var inProduction = new List<int>();
        foreach (var id in shortIds)
        {
            if (LoadStock.IsInProduction(colony, id))
                inProduction.Add(id);
        }
        if (inProduction.Count > 0)
        {
            BeginWait(atDateTime, colony, inProduction);
            return;
        }

        // Short, and not in the industry queue.
        if (HasLoaded())
        {
            ClearWait(); // keep what already loaded; the rest is not coming
            return;
        }
        FailHard(partsShort > 0 ? DropPods.PartsShortReason(colony, partsShort) : NotInStockReason(colony, shortIds));
    }

    internal override bool IsFinished()
    {
        if (_isFinished)
            return true;
        if (Status == ActionStatus.Failed)
            return _isFinished = true;

        if (_shipOrder != null)
        {
            if (_shipOrder.Status == ActionStatus.Failed)
            {
                FailHard(string.IsNullOrEmpty(_shipOrder.FailureMessage) ? "nothing to load" : _shipOrder.FailureMessage);
                return true;
            }
            if (!_shipOrder.IsFinished())
                return false;
            _shipOrder = null;
            // Fall through: complete, wait for production, or leave the next
            // batch for Execute in this same processor pass.
        }

        if (_waiting)
            return false;
        if (!IsRunning)
            return false;

        // Concurrent transfers 1222: the ship leaves once the top-off beside the load is done too.
        if (_fuelOrder != null)
        {
            if (!_fuelOrder.IsFinished())
                return false;
            _fuelOrder = null;
        }

        return DecideAfterBatch();
    }

    /// <summary>
    /// After a transfer finishes, or after Execute found nothing to start:
    /// complete if the request is done / the hold is full / the remainder is
    /// not in production; wait if it is; otherwise return false so Execute
    /// can start the next batch.
    /// </summary>
    bool DecideAfterBatch()
    {
        var remaining = RemainingLines();
        Entity colony = null;
        bool haveColony = _entityCommanding?.Manager != null
            && _entityCommanding.Manager.Game.GlobalManager.TryGetGlobalEntityById(_colonyId, out colony);

        if (remaining.Count == 0)
            return CompleteLoad();

        if (!haveColony)
        {
            if (HasLoaded())
                return CompleteLoad();
            FailHard("The colony is gone.");
            return true;
        }

        var clamped = MoveGoodsPlan.ClampLines(colony, _entityCommanding, remaining, useLoaded: false, pack: _packInDropPods, ShellShare());
        long partsShort = _packInDropPods ? MoveGoodsPlan.FeedParts(colony, _entityCommanding, remaining, ShellShare()) : 0;
        if (clamped.Count > 0)
            return false; // Execute will start the next batch

        var shortIds = ShortItemIds(colony, remaining, clamped, partsShort);
        if (shortIds.Count == 0)
            return CompleteLoad(); // no room for the rest

        var inProduction = new List<int>();
        foreach (var id in shortIds)
        {
            if (LoadStock.IsInProduction(colony, id))
                inProduction.Add(id);
        }
        if (inProduction.Count > 0)
        {
            var at = _entityCommanding.Manager != null ? _entityCommanding.StarSysDateTime : CreatedDate;
            BeginWait(at, colony, inProduction);
            return false;
        }

        if (HasLoaded())
            return CompleteLoad();
        FailHard(partsShort > 0 ? DropPods.PartsShortReason(colony, partsShort) : NotInStockReason(colony, shortIds));
        return true;
    }

    bool CompleteLoad()
    {
        if (_followOn || !_plotDestination)
            return NoteLoaded();

        _followOn = true;
        if (HasLoaded() && !InsertDestination())
            return _isFinished = true;
        return NoteLoaded();
    }

    /// <summary>What the player asked for, or what the escrow actually took.</summary>
    string TransferSentence(bool loaded)
    {
        string goods = Goods(loaded ? line => line.Loaded : line => line.Requested);
        string colony = PlaceName();
        if (goods.Length == 0)
            return colony.Length == 0 ? "Load from the colony." : "Load from " + colony + ".";
        if (colony.Length == 0)
            return (loaded ? "Loaded " : "Load ") + goods + ".";
        return (loaded ? "Loaded " : "Load ") + goods + " from " + colony + ".";
    }

    bool NoteLoaded()
    {
        _isFinished = true;
        var ship = _entityCommanding;
        if (ship == null || !_lines.Exists(line => line.Loaded > 0))
            return true;
        DateTime at = ship.Manager != null ? ship.StarSysDateTime : CreatedDate;
        ShipLogBook.Append(ship, at, ShipLogKind.Action, TransferSentence(loaded: true));
        return true;
    }

    string Goods(Func<MoveGoodsLine, long> countOf)
    {
        var parts = new List<string>();
        foreach (var line in _lines)
        {
            long count = countOf(line);
            if (count <= 0)
                continue;
            parts.Add(Stringify.Quantity(count) + " " + ItemLabel(line.ItemId));
        }
        return string.Join(", ", parts);
    }

    string ItemLabel(int itemId)
    {
        if (TryItem(_entityCommanding, itemId, out var aboard))
            return aboard;
        if (_entityCommanding?.Manager != null
            && _entityCommanding.Manager.Game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony)
            && TryItem(colony, itemId, out var there))
            return there;
        return "goods";
    }

    static bool TryItem(Entity entity, int itemId, out string name)
    {
        name = "";
        if (entity != null
            && MoveGoodsPlan.TryCargo(entity, itemId, out var cargo)
            && !string.IsNullOrWhiteSpace(cargo.Name))
        {
            name = cargo.Name;
            return true;
        }
        return false;
    }

    string PlaceName()
    {
        var ship = _entityCommanding;
        if (ship?.Manager == null || _colonyId < 0)
            return "";
        if (!ship.Manager.Game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony))
            return "";
        string name = colony.GetName(ship.FactionOwnerID);
        return name == "Unknown" ? "" : name;
    }

    bool InsertDestination()
    {
        var ship = _entityCommanding;
        var game = ship.Manager.Game;
        if (!game.GlobalManager.TryGetGlobalEntityById(_destId, out var dest))
        {
            Fail("The colony is gone.");
            return false;
        }

        var moves = new List<EntityAction>();
        if (!MarketExchangeAction.InRange(ship, dest))
        {
            if (!MoveGoodsPlan.TryMoveIntoRange(ship, dest, out moves, out var reason))
            {
                Fail(string.IsNullOrEmpty(reason) ? "out of range" : reason);
                return false;
            }
        }

        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
        {
            Fail("The entity has no order queue.");
            return false;
        }

        var prepared = new List<EntityAction>();
        foreach (var move in moves)
        {
            if (!move.IsValidCommand(game))
            {
                Fail("out of range");
                return false;
            }
            move.ParentGoalId = ParentGoalId;
            prepared.Add(move);
        }

        var unloadLines = new List<MoveGoodsLine>();
        foreach (var line in _lines)
        {
            if (line.Loaded > 0)
                unloadLines.Add(new MoveGoodsLine { ItemId = line.ItemId, Requested = line.Loaded, Packed = line.Packed });
        }
        var unload = UnloadGoodsAction.Create(ship, _destId, unloadLines);
        unload.ParentGoalId = ParentGoalId;
        if (!unload.IsValidCommand(game))
        {
            Fail("The colony is gone.");
            return false;
        }
        prepared.Add(unload);

        int index = IndexOf(queue);
        if (index < 0)
        {
            Fail("The entity has no order queue.");
            return false;
        }
        int at = index + 1;
        foreach (var action in prepared)
            queue.ActionList.Insert(at++, action);
        return true;
    }

    int IndexOf(ActionQueueDB queue)
    {
        for (int i = 0; i < queue.ActionList.Count; i++)
        {
            if (ReferenceEquals(queue.ActionList[i], this))
                return i;
        }
        return -1;
    }

    public override void Stop(DateTime at)
    {
        _shipOrder?.Stop(at);
        _fuelOrder?.Stop(at);
    }

    public override EntityAction Clone()
    {
        return new LoadGoodsAction
        {
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            ParentGoalId = ParentGoalId,
            _colonyId = _colonyId,
            _destId = _destId,
            _plotDestination = _plotDestination,
            _packInDropPods = _packInDropPods,
            _lines = MoveGoodsPlan.CopyLines(_lines ?? new List<MoveGoodsLine>()),
        };
    }

    /// <summary>
    /// Delegates to the ship's cargo transfer once it has started; 0 if a request
    /// is known but nothing has started. Null while waiting for production so
    /// Uxie's bar stays hidden.
    /// </summary>
    public double? TryGetProgress()
    {
        if (_waiting)
            return null;
        if (_shipOrder != null)
            return _shipOrder.TryGetProgress();
        long requested = 0;
        if (_lines != null)
        {
            foreach (var line in _lines)
            {
                if (line.Requested > 0)
                    requested += line.Requested;
            }
        }
        return requested > 0 ? 0.0 : null;
    }

    List<MoveGoodsLine> RemainingLines()
    {
        var remaining = new List<MoveGoodsLine>();
        if (_lines == null)
            return remaining;
        foreach (var line in _lines)
        {
            long left = line.Requested - line.Loaded;
            if (left > 0)
                remaining.Add(new MoveGoodsLine { ItemId = line.ItemId, Requested = left });
        }
        return remaining;
    }

    /// <summary>Drop pod parts 1224: the shell the goods are packed in, for the destination when the load has one.</summary>
    double ShellShare()
        => DropPods.ShellShare(_entityCommanding, _entityCommanding.Manager.Game.GlobalManager.TryGetGlobalEntityById(_destId, out var dest) ? dest : null);

    bool HasLoaded() => _lines != null && _lines.Exists(line => line.Loaded > 0);

    /// <summary>
    /// Item ids that still have a requested amount, room on the ship, and were
    /// not fully covered by this clamp (source is short). Drop pod parts 1224: with <paramref name="partsShort"/>, the drop pod parts
    /// themselves too, so the load waits for the ones being made.
    /// </summary>
    List<int> ShortItemIds(Entity colony, List<MoveGoodsLine> remaining, List<(ICargoable item, long amount)> clamped, long partsShort)
    {
        var taken = new Dictionary<int, long>();
        foreach (var (item, amount) in clamped)
        {
            if (item == null)
                continue;
            // Cargo drop pods 1219: packs count as the goods they hold.
            int id = item is PackedCargo packed ? packed.Contents.ID : item.ID;
            long units = item is PackedCargo pack ? amount * pack.UnitsPerPack : amount;
            taken.TryGetValue(id, out var have);
            taken[id] = have + units;
        }

        var shortIds = new List<int>();
        var ship = _entityCommanding;
        foreach (var line in remaining)
        {
            taken.TryGetValue(line.ItemId, out var got);
            if (got >= line.Requested)
                continue;
            ICargoable cargo = null;
            if (!LoadStock.TryResolveCargo(colony, line.ItemId, out cargo)
                && (ship == null || !LoadStock.TryResolveCargo(ship, line.ItemId, out cargo)))
            {
                shortIds.Add(line.ItemId);
                continue;
            }
            // No room left for this type is not a stock shortfall.
            if (ship != null
                && ship.TryGetDataBlob<CargoStorageDB>(out var store)
                && cargo != null
                && store.GetFreeUnitSpace(cargo) <= 0)
                continue;
            shortIds.Add(line.ItemId);
        }
        if (partsShort > 0 && DropPods.PartsGood(colony) is { } parts)
            shortIds.Add(parts.ID);
        return shortIds;
    }

    bool TryStartTransfer(DateTime atDateTime, Game game, Entity colony, List<(ICargoable item, long amount)> clamped)
    {
        var (shipOrder, colonyOrder) = CargoTransferOrder.CreateLoadPair(
            _entityCommanding.FactionOwnerID, _entityCommanding, colony, clamped);
        if (!shipOrder.IsValidCommand(game))
        {
            shipOrder.Stop(atDateTime);
            FailHard("nothing to load");
            return false;
        }

        shipOrder.Execute(atDateTime);
        shipOrder.Status = ActionStatus.Running;
        if (!game.OrderHandler.HandleOrder(colonyOrder))
        {
            shipOrder.Stop(atDateTime);
            FailHard("nothing to load");
            return false;
        }

        foreach (var line in _lines)
        {
            line.Loaded += shipOrder.TakenGoods(line.ItemId, out bool packed);
            line.Packed |= packed;
        }

        if (shipOrder.Taken(clamped[0].item.ID) <= 0 && !HasAnyTaken(shipOrder, clamped))
        {
            // Escrow took nothing. Stop and treat as a shortfall on the next check.
            shipOrder.Stop(atDateTime);
            // Taken was already added; roll it back (all zeros).
            return false;
        }

        _shipOrder = shipOrder;
        _fuelOrder ??= StartTopOff(_entityCommanding, colony, clamped, atDateTime, game);
        IsRunning = true;
        Status = ActionStatus.Running;
        ClearWait();
        return true;
    }

    static bool HasAnyTaken(CargoTransferOrder order, List<(ICargoable item, long amount)> clamped)
    {
        foreach (var (item, _) in clamped)
        {
            if (item != null && order.Taken(item.ID) > 0)
                return true;
        }
        return false;
    }

    void BeginWait(DateTime atDateTime, Entity colony, List<int> itemIds)
    {
        var names = LoadStock.Names(colony, itemIds);
        if (names.Count == 0)
            names.Add("goods");
        string items = string.Join(", ", names);
        _waitStatus = "Waiting for stock: " + items + " in production";
        _waiting = true;
        IsRunning = true;
        Status = ActionStatus.Running;
        if (_waitLogged || _entityCommanding == null)
            return;
        _waitLogged = true;
        string text = _waitStatus;
        string place = PlaceName();
        if (place.Length > 0)
            text += " at " + place;
        ShipLogBook.Append(_entityCommanding, atDateTime, ShipLogKind.Action, text + ".");
    }

    void ClearWait()
    {
        _waiting = false;
        _waitStatus = "";
        _waitLogged = false;
    }

    void FailHard(string message)
    {
        var at = _entityCommanding?.Manager != null ? _entityCommanding.StarSysDateTime : CreatedDate;
        _shipOrder?.Stop(at);
        _shipOrder = null;
        _fuelOrder?.Stop(at);
        _fuelOrder = null;
        ClearWait();
        Fail(message);
        _isFinished = true;
    }

    string NotInStockReason(Entity colony, List<int> itemIds)
    {
        var names = LoadStock.Names(colony ?? _entityCommanding, itemIds);
        string items = names.Count == 0 ? "goods" : string.Join(", ", names);
        string place = PlaceName();
        if (place.Length == 0)
            place = "the colony";
        return items + " not in stock at " + place + " and not in production";
    }
}

/// <summary>
/// Empty chair, in cargo range. Escrow waits until this action starts.
/// </summary>
public class UnloadGoodsAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement | ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    public override string Name => "Unload goods";

    public override string Details => TransferSentence(delivered: false);

    [JsonProperty]
    int _colonyId;

    [JsonProperty]
    List<MoveGoodsLine> _lines = new();

    [JsonProperty]
    CargoTransferOrder _shipOrder;

    /// <summary>Concurrent transfers 1222: the ship's half of a fuel top-off run beside the unload (<see cref="FuelTopOff"/>).</summary>
    [JsonProperty]
    CargoTransferOrder _fuelOrder;

    [JsonConstructor]
    UnloadGoodsAction() { }

    public static UnloadGoodsAction Create(Entity ship, int colonyId, IReadOnlyList<MoveGoodsLine> lines)
    {
        var now = ship.StarSysDateTime;
        return new UnloadGoodsAction
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            CreatedDate = now,
            ActionOnDate = now,
            _colonyId = colonyId,
            _lines = MoveGoodsPlan.CopyLines(lines),
        };
    }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        _shipOrder?.Rehydrate(game);
        _fuelOrder?.Rehydrate(game);
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _, out var entity))
            return false;
        _entityCommanding = entity;
        return true;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (IsRunning || Status == ActionStatus.Failed)
            return;
        if (_entityCommanding == null)
        {
            Fail("The colony is gone.");
            _isFinished = true;
            return;
        }

        var game = _entityCommanding.Manager.Game;
        if (!game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony))
        {
            Fail("The colony is gone.");
            _isFinished = true;
            return;
        }
        // Cargo drop pods 1219: drop pods alone (packed goods, prefab facilities) can be dropped onto a colony with no Spaceport.
        bool drop = MoveGoodsPlan.AboardAreDropPods(_entityCommanding, _lines, useLoaded: false) && DropPods.CanDrop(_entityCommanding, colony);
        if (!drop && (!MarketExchangeAction.InRange(_entityCommanding, colony) || SurfaceLaunch.Rate(_entityCommanding, colony) <= 0))
        {
            Fail(SurfaceLaunch.BlockedReason(_entityCommanding, colony, _entityCommanding.FactionOwnerID) ?? "out of range");
            _isFinished = true;
            return;
        }

        var clamped = MoveGoodsPlan.ClampLines(_entityCommanding, colony, _lines, useLoaded: false);
        if (clamped.Count == 0)
        {
            Fail("no place to unload");
            _isFinished = true;
            return;
        }

        var signed = new List<(ICargoable item, long amount)>(clamped.Count);
        foreach (var (item, amount) in clamped)
            signed.Add((item, -amount));

        var (shipOrder, colonyOrder) = CargoTransferOrder.CreateUnloadPair(
            _entityCommanding.FactionOwnerID, _entityCommanding, colony, signed);
        if (!shipOrder.IsValidCommand(game))
        {
            shipOrder.Stop(atDateTime);
            Fail("no place to unload");
            _isFinished = true;
            return;
        }

        shipOrder.Execute(atDateTime);
        shipOrder.Status = ActionStatus.Running;
        if (!game.OrderHandler.HandleOrder(colonyOrder))
        {
            shipOrder.Stop(atDateTime);
            Fail("no place to unload");
            _isFinished = true;
            return;
        }

        MoveGoodsPlan.NoteMoved(shipOrder, _lines, loading: false);
        if (!_lines.Exists(line => line.Delivered > 0))
        {
            shipOrder.Stop(atDateTime);
            Fail("no place to unload");
            _isFinished = true;
            return;
        }

        _shipOrder = shipOrder;
        _fuelOrder = LoadGoodsAction.StartTopOff(_entityCommanding, colony, signed, atDateTime, game);
        IsRunning = true;
        Status = ActionStatus.Running;
    }

    internal override bool IsFinished()
    {
        if (_isFinished)
            return true;
        if (Status == ActionStatus.Failed)
            return _isFinished = true;
        if (!IsRunning || _shipOrder == null)
            return false;
        if (_shipOrder.Status == ActionStatus.Failed)
        {
            _fuelOrder?.Stop(_entityCommanding?.Manager != null ? _entityCommanding.StarSysDateTime : CreatedDate);
            Fail(string.IsNullOrEmpty(_shipOrder.FailureMessage) ? "no place to unload" : _shipOrder.FailureMessage);
            return _isFinished = true;
        }
        if (!_shipOrder.IsFinished())
            return false;
        // Concurrent transfers 1222: the ship leaves once the top-off beside the unload is done too.
        if (_fuelOrder != null && !_fuelOrder.IsFinished())
            return false;

        _isFinished = true;
        var ship = _entityCommanding;
        if (ship != null && _lines.Exists(line => line.Delivered > 0))
        {
            DateTime at = ship.Manager != null ? ship.StarSysDateTime : CreatedDate;
            ShipLogBook.Append(ship, at, ShipLogKind.Action, TransferSentence(delivered: true));
        }
        return true;
    }

    string TransferSentence(bool delivered)
    {
        string goods = Goods(delivered ? line => line.Delivered : line => line.Requested);
        string colony = PlaceName();
        if (goods.Length == 0)
            return colony.Length == 0 ? "Unload onto the colony." : "Unload at " + colony + ".";
        if (colony.Length == 0)
            return (delivered ? "Unloaded " : "Unload ") + goods + ".";
        return (delivered ? "Unloaded " : "Unload ") + goods + " at " + colony + ".";
    }

    string Goods(Func<MoveGoodsLine, long> countOf)
    {
        var parts = new List<string>();
        foreach (var line in _lines)
        {
            long count = countOf(line);
            if (count <= 0)
                continue;
            parts.Add(Stringify.Quantity(count) + " " + ItemLabel(line.ItemId));
        }
        return string.Join(", ", parts);
    }

    string ItemLabel(int itemId)
    {
        if (TryItem(_entityCommanding, itemId, out var aboard))
            return aboard;
        if (_entityCommanding?.Manager != null
            && _entityCommanding.Manager.Game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony)
            && TryItem(colony, itemId, out var there))
            return there;
        return "goods";
    }

    static bool TryItem(Entity entity, int itemId, out string name)
    {
        name = "";
        if (entity != null
            && MoveGoodsPlan.TryCargo(entity, itemId, out var cargo)
            && !string.IsNullOrWhiteSpace(cargo.Name))
        {
            name = cargo.Name;
            return true;
        }
        return false;
    }

    string PlaceName()
    {
        var ship = _entityCommanding;
        if (ship?.Manager == null || _colonyId < 0)
            return "";
        if (!ship.Manager.Game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony))
            return "";
        string name = colony.GetName(ship.FactionOwnerID);
        return name == "Unknown" ? "" : name;
    }

    public override void Stop(DateTime at)
    {
        _shipOrder?.Stop(at);
        _fuelOrder?.Stop(at);
    }

    public override EntityAction Clone()
    {
        return new UnloadGoodsAction
        {
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            ParentGoalId = ParentGoalId,
            _colonyId = _colonyId,
            _lines = MoveGoodsPlan.CopyLines(_lines ?? new List<MoveGoodsLine>()),
        };
    }

    /// <summary>Delegates to the ship's cargo transfer once it has started; otherwise 0 if a request is known.</summary>
    public double? TryGetProgress()
    {
        if (_shipOrder != null)
            return _shipOrder.TryGetProgress();
        long requested = 0;
        if (_lines != null)
        {
            foreach (var line in _lines)
            {
                if (line.Requested > 0)
                    requested += line.Requested;
            }
        }
        return requested > 0 ? 0.0 : null;
    }
}

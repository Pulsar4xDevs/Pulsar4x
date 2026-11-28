using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;

namespace GameEngine.Engine.Orders;

/// <summary>
/// A queued hold: until a date, for a duration (clock starts when the line
/// becomes current), or until a colony has at least a given amount of an item.
/// Date and duration use ActionOnDate plus the existing action-queue interrupt.
/// Until-stock reuses <see cref="LoadStock"/> and rechecks on the 10-minute
/// action-queue hotloop. Blocks the movement lane only.
/// </summary>
public class WaitOrder : EntityAction
{
    public enum Kind
    {
        UntilDate,
        ForDuration,
        UntilStock,
    }

    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;

    public override bool IsBlocking => true;

    public override string Name => "Wait";

    public override string Details => Detail();

    public override bool IsWaiting => _kind == Kind.UntilStock && _waitingStock;

    public override string StatusText => IsWaiting ? _waitStatus : "";

    [JsonProperty]
    Kind _kind;

    [JsonProperty]
    DateTime _until;

    [JsonProperty]
    TimeSpan _duration;

    [JsonProperty]
    int _colonyId;

    [JsonProperty]
    int _itemId;

    [JsonProperty]
    long _amount;

    [JsonProperty]
    bool _begun;

    [JsonProperty]
    DateTime _startedAt;

    [JsonProperty]
    bool _waitingStock;

    [JsonProperty]
    string _waitStatus = "";

    [JsonProperty]
    bool _startLogged;

    [JsonProperty]
    bool _endLogged;

    [JsonConstructor]
    WaitOrder() { }

    /// <summary>Hold until this instant. If the previous line overruns it, the wait succeeds at once.</summary>
    public static WaitOrder UntilDate(Entity entity, DateTime until)
    {
        var now = entity.StarSysDateTime;
        return Base(entity, now, Kind.UntilDate, until: until);
    }

    /// <summary>
    /// Hold for this long once the line becomes current (not when it is queued).
    /// A captain or a hand-queued empty-chair ship can enqueue this the same way.
    /// </summary>
    public static WaitOrder ForDuration(Entity entity, TimeSpan duration)
    {
        var now = entity.StarSysDateTime;
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        return Base(entity, now, Kind.ForDuration, duration: duration);
    }

    /// <summary>
    /// Hold until <paramref name="colony"/> has at least <paramref name="units"/> of
    /// <paramref name="itemId"/>. Uses <see cref="LoadStock.IsInProduction"/>: waits
    /// only while the shortfall is in the colony's industry queue, otherwise fails.
    /// </summary>
    public static WaitOrder UntilColonyHas(Entity entity, int colonyId, int itemId, long units)
    {
        var now = entity.StarSysDateTime;
        return Base(entity, now, Kind.UntilStock, colonyId: colonyId, itemId: itemId, amount: units);
    }

    static WaitOrder Base(
        Entity entity, DateTime now, Kind kind,
        DateTime until = default, TimeSpan duration = default,
        int colonyId = 0, int itemId = 0, long amount = 0)
    {
        return new WaitOrder
        {
            RequestingFactionGuid = entity.FactionOwnerID,
            EntityCommandingGuid = entity.Id,
            CreatedDate = now,
            ActionOnDate = kind == Kind.UntilDate ? until : now,
            _kind = kind,
            _until = until,
            _duration = duration,
            _colonyId = colonyId,
            _itemId = itemId,
            _amount = amount,
        };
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
        if (Status == ActionStatus.Failed || _isFinished)
            return;

        if (_kind == Kind.UntilDate)
        {
            Begin(atDateTime);
            if (atDateTime >= _until)
                Finish(atDateTime);
            return;
        }

        if (_kind == Kind.ForDuration)
        {
            if (!_begun)
            {
                _until = atDateTime + _duration;
                ActionOnDate = _until;
                Begin(atDateTime);
                var pulses = _entityCommanding?.Manager?.ManagerSubpulses;
                if (pulses != null && _until > pulses.NextSafeInterruptTime)
                    pulses.AddEntityInterupt(_until, nameof(ActionQueueProcessor), _entityCommanding);
                if (atDateTime >= _until)
                    Finish(atDateTime);
                return;
            }
            if (atDateTime >= _until)
                Finish(atDateTime);
            return;
        }

        // UntilStock
        if (_entityCommanding == null)
        {
            Fail("The colony is gone.");
            _isFinished = true;
            return;
        }
        var game = _entityCommanding.Manager?.Game;
        if (game == null || !game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony))
        {
            Fail("The colony is gone.");
            _isFinished = true;
            return;
        }

        long have = UnitsAt(colony);
        if (have >= _amount)
        {
            _waitingStock = false;
            _waitStatus = "";
            Begin(atDateTime);
            Finish(atDateTime);
            return;
        }

        if (LoadStock.IsInProduction(colony, _itemId))
        {
            Begin(atDateTime);
            _waitingStock = true;
            IsRunning = true;
            Status = ActionStatus.Running;
            string item = LoadStock.ItemName(colony, _itemId);
            _waitStatus = "Waiting for stock: " + item + " in production";
            if (have > 0)
                _waitStatus += " (" + have + "/" + _amount + ")";
            return;
        }

        string reason = LoadStock.ItemName(colony, _itemId)
            + " not in stock at "
            + (PlaceName(colony) is { Length: > 0 } place ? place : "the colony")
            + " and not in production";
        if (_begun && have < _amount)
        {
            // Job left the queue mid-wait, or it was never queued.
        }
        Fail(reason);
        _isFinished = true;
        _waitingStock = false;
    }

    internal override bool IsFinished()
    {
        if (_isFinished || Status == ActionStatus.Failed)
            return _isFinished = Status == ActionStatus.Failed || _isFinished;
        if (_kind == Kind.UntilStock)
            return false; // Execute decides on each 10-minute pass
        if (!_begun)
            return false;
        var now = _entityCommanding?.Manager != null ? _entityCommanding.StarSysDateTime : ActionOnDate;
        if (now >= _until)
        {
            Finish(now);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Linear elapsed/total for a date or duration wait. Null for until-stock
    /// (Uxie should show StatusText / IsWaiting, not a bar).
    /// </summary>
    public double? TryGetProgress(DateTime now)
    {
        if (_kind == Kind.UntilStock)
            return null;
        if (_kind == Kind.UntilDate)
            return OrderProgress.Elapsed(CreatedDate == default ? now : CreatedDate, now, _until);
        if (!_begun)
            return _duration > TimeSpan.Zero ? 0.0 : null;
        return OrderProgress.Elapsed(_startedAt, now, _until);
    }

    void Begin(DateTime at)
    {
        if (_begun)
            return;
        _begun = true;
        _startedAt = at;
        IsRunning = true;
        Status = ActionStatus.Running;
        if (_startLogged || _entityCommanding == null)
            return;
        _startLogged = true;
        ShipLogBook.Append(_entityCommanding, at, ShipLogKind.Action, StartSentence());
    }

    void Finish(DateTime at)
    {
        if (_isFinished)
            return;
        _isFinished = true;
        _waitingStock = false;
        Status = ActionStatus.Succeeded;
        if (_endLogged || !_begun || _entityCommanding == null)
            return;
        _endLogged = true;
        ShipLogBook.Append(_entityCommanding, at, ShipLogKind.Action, "Wait ended.");
    }

    string Detail()
    {
        if (_kind == Kind.UntilDate)
            return "Waiting until " + FormatDate(_until) + ".";
        if (_kind == Kind.ForDuration)
        {
            string span = FormatSpan(_begun ? Remaining() : _duration);
            return _begun ? "Waiting for " + span + "." : "Wait for " + span + ".";
        }
        string item = LoadStock.ItemName(_entityCommanding, _itemId);
        string place = "";
        if (_entityCommanding?.Manager != null
            && _entityCommanding.Manager.Game.GlobalManager.TryGetGlobalEntityById(_colonyId, out var colony))
        {
            item = LoadStock.ItemName(colony, _itemId);
            place = PlaceName(colony);
        }
        string goods = Stringify.Quantity(_amount) + " " + item;
        return place.Length == 0
            ? "Waiting for " + goods + "."
            : "Waiting for " + goods + " at " + place + ".";
    }

    TimeSpan Remaining()
    {
        var now = _entityCommanding?.Manager != null ? _entityCommanding.StarSysDateTime : _startedAt;
        var left = _until - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    long UnitsAt(Entity colony)
    {
        if (!LoadStock.TryResolveCargo(colony, _itemId, out var cargo))
            return 0;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var store))
            return 0;
        return Math.Max(0, store.GetUnitsStored(cargo, false));
    }

    string PlaceName(Entity colony)
    {
        if (_entityCommanding == null || colony == null)
            return "";
        string name = colony.GetName(_entityCommanding.FactionOwnerID);
        return name == "Unknown" ? "" : name;
    }

    string StartSentence()
    {
        if (_kind == Kind.UntilDate)
            return "Waiting until " + FormatDate(_until) + ".";
        if (_kind == Kind.ForDuration)
            return "Waiting for " + FormatSpan(_duration) + ".";
        return Detail();
    }

    static string FormatDate(DateTime at)
    {
        if (at == default)
            return "the date";
        return at.TimeOfDay == TimeSpan.Zero
            ? at.ToString("d MMM yyyy")
            : at.ToString("d MMM yyyy HH:mm");
    }

    static string FormatSpan(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;
        int days = (int)span.TotalDays;
        int hours = span.Hours;
        int minutes = span.Minutes;
        var parts = new List<string>();
        if (days > 0)
            parts.Add(days == 1 ? "1 day" : days + " days");
        if (hours > 0)
            parts.Add(hours == 1 ? "1 hour" : hours + " hours");
        if (minutes > 0 && days == 0)
            parts.Add(minutes == 1 ? "1 minute" : minutes + " minutes");
        if (parts.Count == 0)
            return span.TotalSeconds <= 0 ? "0 minutes" : Math.Max(1, (int)Math.Round(span.TotalSeconds)) + " seconds";
        return string.Join(" ", parts);
    }

    public override EntityAction Clone()
    {
        return new WaitOrder
        {
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            ParentGoalId = ParentGoalId,
            _kind = _kind,
            _until = _until,
            _duration = _duration,
            _colonyId = _colonyId,
            _itemId = _itemId,
            _amount = _amount,
        };
    }
}

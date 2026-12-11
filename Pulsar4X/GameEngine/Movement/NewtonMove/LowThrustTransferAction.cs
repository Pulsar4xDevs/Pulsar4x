using System;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Movement;

/// <summary>
/// A whole low-thrust transfer as one order (low-thrust phase 2): asks
/// <see cref="LowThrustPlanner.Next"/> for a leg, flies it as a <see cref="LowThrustSpiralDB"/>,
/// does the hand-over between spheres, and repeats until the planner says done.
///
/// Shortfalls: power short → the drive throttles to the share it gets (longer burn; zero power
/// stalls the burn until power returns). Propellant short → the leg stops where the tank ran dry,
/// the ship is left on a circular orbit there and the order fails. A missed arrival (the sim ran
/// slower than planned, usually power) replans from where the ship is, at most
/// <see cref="MaxMisses"/> times.
/// </summary>
public class LowThrustTransferAction : EntityAction
{
    public const int MaxMisses = 3;
    const int MaxLegs = 32;

    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name => _name;
    public override string Details => _details;

    [JsonProperty] string _name = "Low-thrust transfer";
    [JsonProperty] string _details = "Low-thrust transfer";
    [JsonProperty] public int TargetEntityGuid { get; private set; }
    [JsonProperty] LowThrustPlanner.LegKind _legKind;
    [JsonProperty] int _legChildId = -1;
    [JsonProperty] int _misses;
    [JsonProperty] int _legs;
    [JsonProperty] public double DeltaVSpent { get; private set; }
    [JsonProperty] public double BurnSeconds { get; private set; }
    [JsonProperty] public double PropellantBurned_kg { get; private set; }
    [JsonProperty] public double EnergyWanted_kJ { get; private set; }
    [JsonProperty] public double EnergyDrawn_kJ { get; private set; }
    /// <summary>When the planner said done (the last leg's arrival is at most one order pass earlier).</summary>
    [JsonProperty] public DateTime ArrivedAt { get; private set; }
    /// <summary>When the first leg starts thrusting (after its phase wait).</summary>
    [JsonProperty] public DateTime DepartsAt { get; private set; }
    /// <summary>When the order first planned (the queue's first pass after it was given).</summary>
    [JsonProperty] public DateTime PlannedAt { get; private set; }
    /// <summary>When the last finished leg reached its radius.</summary>
    [JsonProperty] public DateTime LastLegArrivedAt { get; private set; }

    Entity _factionEntity;
    Entity _targetEntity;
    LowThrustSpiralDB? _db;
    internal override Entity EntityCommanding => _entityCommanding;

    public static LowThrustTransferAction CreateCommand(Entity ship, Entity target, DateTime? actionOnDate = null)
    {
        var cmd = new LowThrustTransferAction
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            TargetEntityGuid = target.Id,
            _entityCommanding = ship,
            _targetEntity = target,
            CreatedDate = ship.StarSysDateTime,
            ActionOnDate = actionOnDate ?? ship.StarSysDateTime,
            _name = "Low-thrust spiral to " + LowThrustPlanner.Name(target, ship),
        };
        cmd._details = cmd._name;
        return cmd;
    }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed || Status == ActionStatus.Succeeded)
            return;
        if (_targetEntity == null)
            game.GlobalManager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity);
        if (_targetEntity == null)
        {
            Fail("The transfer target is missing.");
            return;
        }
        if (_entityCommanding != null && _entityCommanding.TryGetDataBlob<LowThrustSpiralDB>(out var db))
            _db = db;
    }

    /// <summary>The leg in flight, if any.</summary>
    [JsonIgnore] public LowThrustSpiralDB? CurrentLeg => _db;

    internal override void Execute(DateTime atDateTime)
    {
        if (atDateTime < ActionOnDate || _isFinished)
            return;
        IsRunning = true;
        var ship = _entityCommanding;

        for (int guard = 0; guard < 8; guard++)
        {
            if (_db != null)
            {
                if (!_db.IsDone)
                {
                    UpdateDetailString();
                    return;
                }
                if (!FinishLeg(ship, atDateTime))
                    return;
                continue;
            }

            if (_legs >= MaxLegs)
            {
                Stop("too many legs");
                return;
            }
            if (!LowThrustPlanner.TryShipState(ship, atDateTime, out var state, out string why))
            {
                Stop(why);
                return;
            }
            var (thrust, flow) = LowThrustPlanner.PlanThrust(ship);
            var leg = LowThrustPlanner.Next(ship, _targetEntity, state, thrust, flow);
            switch (leg.Kind)
            {
                case LowThrustPlanner.LegKind.Done:
                    _details = leg.Reason;
                    ArrivedAt = atDateTime;
                    _isFinished = true;
                    return;
                case LowThrustPlanner.LegKind.Fail:
                    Stop(leg.Reason);
                    return;
                case LowThrustPlanner.LegKind.HandoverUp:
                    var up = LowThrustPlanner.HandoverUp(ship, _targetEntity, state);
                    LowThrustSpiralProcessor.SetCircularOrbit(ship, up.Parent, up.Radius, up.Angle, up.Sense, atDateTime);
                    continue;
            }

            if (_legs == 0)
            {
                PlannedAt = atDateTime;
                DepartsAt = leg.Start;
            }
            _legs++;
            _legKind = leg.Kind;
            _legChildId = leg.Child?.Id ?? -1;
            _db = new LowThrustSpiralDB(leg.Parent!, leg.StartRadius, leg.StartAngle, leg.Sense, leg.TargetRadius,
                leg.Start, LowThrustPlanner.After(leg.Start, leg.Seconds));
            ship.SetDataBlob(_db);
            // A leg that starts later is phasing onto its target: one line per leg.
            ShipLogBook.NoteWaitingForWindow(ship, atDateTime, leg.Start);
            LowThrustSpiralProcessor.ScheduleStart(ship, _db);
            if (leg.Start <= atDateTime)
                LowThrustSpiralProcessor.Advance(_db, atDateTime);
            _details = leg.Reason;
            UpdateDetailString();
            return;
        }
    }

    /// <summary>Book a finished leg and do its hand-over. False when the order is over.</summary>
    bool FinishLeg(Entity ship, DateTime at)
    {
        var db = _db!;
        _db = null;
        DeltaVSpent += db.DeltaVSpent;
        BurnSeconds += db.BurnSeconds;
        PropellantBurned_kg += db.PropellantBurned_kg;
        EnergyWanted_kJ += db.EnergyWanted_kJ;
        EnergyDrawn_kJ += db.EnergyDrawn_kJ;
        if (db.Status == LowThrustSpiralStatus.Arrived)
            LastLegArrivedAt = db.ArrivedAt;
        var status = db.Status;
        if (ship.HasDataBlob<LowThrustSpiralDB>())
            ship.RemoveDataBlob<LowThrustSpiralDB>();

        if (status == LowThrustSpiralStatus.OutOfPropellant)
        {
            Stop($"out of propellant at {db.Radius_m / 1000:N0} km from {LowThrustPlanner.Name(db.SOIParent, ship)}");
            return false;
        }
        if (status == LowThrustSpiralStatus.Aborted)
            return Miss("the spiral was interrupted");

        if (_legKind == LowThrustPlanner.LegKind.Approach && _legChildId >= 0
            && ship.Manager.TryGetGlobalEntityById(_legChildId, out var child)
            && LowThrustPlanner.TryShipState(ship, at, out var state, out _))
        {
            if (!LowThrustPlanner.TryHandoverDown(ship, state, child, out var inside))
                return Miss($"arrived too far from {LowThrustPlanner.Name(child, ship)}");
            LowThrustSpiralProcessor.SetCircularOrbit(ship, inside.Parent, inside.Radius, inside.Angle, inside.Sense, at);
        }
        return true;
    }

    bool Miss(string why)
    {
        _misses++;
        if (_misses > MaxMisses)
        {
            Stop(why);
            return false;
        }
        _details = why + "; replanning";
        return true;
    }

    void Stop(string why)
    {
        Fail(why);
        _details = why;
        _isFinished = true;
    }

    public override void Stop(DateTime at)
    {
        if (_entityCommanding == null)
            return;
        if (_entityCommanding.TryGetDataBlob<LowThrustSpiralDB>(out var db))
        {
            LowThrustSpiralProcessor.Advance(db, at);
            _entityCommanding.RemoveDataBlob<LowThrustSpiralDB>();
        }
        _db = null;
    }

    public override void UpdateDetailString()
    {
        if (_db == null)
            return;
        string where = _db.Status == LowThrustSpiralStatus.Waiting
            ? $"waiting for the window, departs {_db.StartDateTime:yyyy-MM-dd HH:mm}"
            : _db.LastThrottle < 0.001 ? "waiting for power"
            : _db.LastThrottle < 0.999 ? $"thrust {_db.LastThrottle:P0} (power short)"
            : $"arrives about {_db.PlannedArrival:yyyy-MM-dd}";
        _details = $"{_name}: {where}";
    }

    internal override bool IsFinished() => _isFinished;

    internal override bool IsValidCommand(Game game)
    {
        if (!CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid,
                out _factionEntity, out _entityCommanding))
            return false;
        return _targetEntity != null || game.GlobalManager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity);
    }

    public override EntityAction Clone()
    {
        return new LowThrustTransferAction
        {
            UseActionLanes = UseActionLanes,
            ParentGoalId = ParentGoalId,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            TargetEntityGuid = TargetEntityGuid,
            _entityCommanding = _entityCommanding,
            _targetEntity = _targetEntity,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            _name = _name,
            _details = _name,
        };
    }

    /// <summary>Current leg elapsed versus its planned arrival. 0 while waiting for the departure window.</summary>
    public double? TryGetProgress(DateTime now)
    {
        if (_isFinished)
            return 1.0;
        if (_db == null)
            return null;
        if (_db.Status == LowThrustSpiralStatus.Waiting)
            return 0.0;
        return Pulsar4X.Api.OrderProgress.Elapsed(_db.StartDateTime, now, _db.PlannedArrival);
    }
}

using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Movement;

/// <summary>
/// Leave a parking orbit, coast until the sphere of influence changes, then capture.
/// Parent to child, child to parent, one planet to another, or through two spheres on a
/// side (a moon to another planet, a planet to another planet's moon; see
/// <see cref="PatchedConicPlanner"/>).
/// The arrival burn is not queued up front. A tank that cannot pay the whole trip
/// is refused before the first burn.
/// <see cref="ArrivalPeriapsis"/> and <see cref="ArrivalApoapsis"/> are the arrival
/// orbit. Zero means a low circular orbit.
/// </summary>
public class SoiTransferAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name => "Transfer";
    public override string Details => _details;

    /// <summary>
    /// Above this the arrival hyperbola turns the pass by under a tenth of a degree: a straight line
    /// (an asteroid; Ellie gives e ≈ 2e9), crossed too fast for a finite capture burn. The capture
    /// is then impulsive at the closest point. See <see cref="TryCapture"/>.
    /// </summary>
    const double StraightPassEccentricity = 1000;

    /// <summary>A correction under 1 m/s still burns when it moves the arrival by more than this share of the target's sphere.</summary>
    const double MissFraction = 0.1;

    [JsonProperty]
    string _details = "Transfer";

    [JsonProperty]
    public int TargetId { get; private set; }

    /// <summary>Arrival periapsis in metres. Zero selects <see cref="OrbitMath.LowOrbitRadius"/>.</summary>
    [JsonProperty]
    public double ArrivalPeriapsis { get; private set; }

    /// <summary>Arrival apoapsis in metres. Zero selects a circular orbit at the periapsis.</summary>
    [JsonProperty]
    public double ArrivalApoapsis { get; private set; }

    // Append only. Newtonsoft stores the integer, and an old save is Depart, Coast, or Capture.
    internal enum Phase { Depart, Coast, Capture, Escape, Cruise, Correct, Approach }

    [JsonProperty]
    Phase _phase = Phase.Depart;

    /// <summary>Phase name for tests. Save/load keeps the same word.</summary>
    internal string PhaseText => _phase.ToString();

    /// <summary>Short step name for the orders list, under the order name. Empty before the plan.</summary>
    public string SubstepText => SubstepLabel(_phase, _planned, IsFinished, Status == ActionStatus.Failed, IsBurning);

    /// <summary>
    /// Time from the start of the wait for the window to the end of the capture burn.
    /// Null before the plan and after a failure. 1 when arrived.
    /// </summary>
    public double? TryGetProgress(DateTime now)
    {
        DateTime arrive = _arriveAt != default ? _arriveAt : _deadline;
        return ProgressFor(
            _planned, IsFinished, Status == ActionStatus.Failed,
            _plannedAt, now, PlannedEnd(_departAt, arrive),
            _phase == Phase.Capture && IsBurning ? _burnEndAt : default);
    }

    // A burn that completed is still counted until the next wake moves the phase on.
    bool IsBurning => _db != null && !_db.IsFailed;

    /// <summary>
    /// Progress of the current step alone, for the slim bar under the step label.
    /// A running burn uses fuel burned over fuel needed. Other steps use elapsed time
    /// over the step's window (see <see cref="SubstepWindow"/>). Null before the plan,
    /// after a failure, or when the step has no known end. 1 when arrived.
    /// </summary>
    public double? TryGetSubstepProgress(DateTime now)
    {
        double? burn = IsBurning ? OrderProgress.Fraction(_db!.FuelBurned, _db.FuelTotal) : null;
        var (start, end) = SubstepWindow(
            _phase, IsBurning, _stepStartAt, _plannedAt, _departAt, _exitAt, _escapeDeadline,
            _correctAt, _arriveAt, _deadline, _burnEndAt, _wakeAt);
        return SubstepProgressFor(_planned, IsFinished, Status == ActionStatus.Failed, start, now, end, burn);
    }

    /// <summary>
    /// Start and end of the current step's bar. The start is when the step began
    /// (<paramref name="stepStart"/>), else the planned time the step should begin.
    /// Ends: the window opening, the expected burn end, the planned SOI exit, the
    /// mid-course time, the planned SOI entry, and for "Nearing capture" the next
    /// wake (the periapsis or parking-altitude crossing where the capture burn starts).
    /// </summary>
    internal static (DateTime start, DateTime end) SubstepWindow(
        Phase phase, bool burning, DateTime stepStart,
        DateTime plannedAt, DateTime departAt, DateTime exitAt, DateTime escapeDeadline,
        DateTime correctAt, DateTime arriveAt, DateTime deadline, DateTime burnEndAt, DateTime wakeAt)
    {
        DateTime Start(DateTime planned) => stepStart != default ? stepStart : planned;
        return phase switch
        {
            Phase.Depart when !burning => (plannedAt, departAt),
            Phase.Depart => (Start(departAt), burnEndAt),
            Phase.Escape => (Start(departAt), exitAt != default ? exitAt : escapeDeadline),
            Phase.Coast => (Start(departAt), arriveAt != default ? arriveAt : deadline),
            Phase.Cruise => (Start(exitAt), correctAt),
            Phase.Correct => (Start(correctAt), burning ? burnEndAt : correctAt),
            Phase.Approach => (Start(correctAt), arriveAt),
            Phase.Capture when !burning => (Start(arriveAt), wakeAt),
            Phase.Capture => (Start(arriveAt), burnEndAt),
            _ => (default, default),
        };
    }

    /// <summary>
    /// 0..1 for one step. <paramref name="burnFraction"/>, when known, wins over time.
    /// A step past its end shows full. A zero-length or inverted window is 0 before
    /// its end and 1 after. An unknown start or end gives null.
    /// </summary>
    internal static double? SubstepProgressFor(
        bool planned, bool finished, bool failed,
        DateTime start, DateTime now, DateTime end, double? burnFraction)
    {
        if (failed)
            return null;
        if (finished)
            return 1.0;
        if (!planned)
            return null;
        if (burnFraction is double burned)
            return OrderProgress.Clamp01(burned);
        if (start == default || end == default)
            return null;
        if (end <= start)
            return now >= end ? 1.0 : 0.0;
        return OrderProgress.Elapsed(start, now, end);
    }

    internal static string SubstepLabel(Phase phase, bool planned, bool finished, bool failed, bool burning)
    {
        if (failed)
            return "Failed";
        if (finished)
            return "Arrived";
        if (!planned)
            return "";
        return phase switch
        {
            Phase.Depart => burning ? "Injection burn" : "Awaiting window",
            Phase.Escape => "Leaving SOI",
            Phase.Coast => "Coasting",
            Phase.Cruise => "Cruise",
            Phase.Correct => "Midcourse burn",
            Phase.Approach => "Approach",
            Phase.Capture => burning ? "Capture burn" : "Nearing capture",
            _ => "",
        };
    }

    /// <summary>
    /// Planned end of the capture burn: the arrival plus an allowance for reaching
    /// periapsis and burning there, 2% of the trip, from 10 minutes to 2 days.
    /// </summary>
    internal static DateTime PlannedEnd(DateTime departAt, DateTime arriveAt)
    {
        if (arriveAt == default)
            return default;
        double trip = (arriveAt - departAt).TotalSeconds;
        double allowance = double.IsFinite(trip) && trip > 0 ? trip * 0.02 : 0;
        return After(arriveAt, Math.Clamp(allowance, 600, 86400 * 2));
    }

    /// <summary>
    /// Elapsed share of <paramref name="start"/>..end. The end is the running capture
    /// burn's end when there is one, else <paramref name="plannedEnd"/>. An unfinished
    /// transfer always has a minute left, so a late one creeps toward 1 and never reaches it.
    /// </summary>
    internal static double? ProgressFor(
        bool planned, bool finished, bool failed,
        DateTime start, DateTime now, DateTime plannedEnd, DateTime captureBurnEnd)
    {
        if (failed)
            return null;
        if (finished)
            return 1.0;
        if (!planned || start == default || plannedEnd <= start)
            return null;
        if (now < start)
            return 0.0;
        DateTime end = captureBurnEnd > start ? captureBurnEnd : plannedEnd;
        DateTime floor = After(now, 60);
        if (end < floor)
            end = floor;
        return OrderProgress.Elapsed(start, now, end);
    }

    /// <summary>
    /// The plan as the map's predicted path reads it. False before the plan, once it has
    /// failed or arrived, and once the capture burn has lit. While the ship nears capture
    /// (in the target's sphere, burn not lit) it is true, so the path names the target and
    /// shows the capture burn ahead.
    /// <paramref name="beforeDeparture"/> is true while the ship still waits for its window:
    /// <paramref name="departure"/> from <paramref name="departAt"/> is then the conic it will fly.
    /// <paramref name="arriveAt"/> is the planned arrival, or the deadline when there is none.
    /// </summary>
    internal bool TryGetPredictionPlan(
        out bool beforeDeparture, out KeplerElements departure, out DateTime departAt, out DateTime arriveAt)
    {
        beforeDeparture = _phase == Phase.Depart && _db == null;
        departure = _departEnd;
        departAt = _departAt;
        arriveAt = _arriveAt != default ? _arriveAt : _deadline;
        return _planned && !IsFinished && Status != ActionStatus.Failed && (_phase != Phase.Capture || _db == null);
    }

    /// <summary>The planned departure burn for the map's predicted path: its Δv (3D) and when it lights. False once it has lit.</summary>
    internal bool TryGetPlannedDeparture(out Vector3 deltaV, out DateTime at)
    {
        deltaV = Vector3.Zero;
        at = _departAt;
        if (!_planned || IsFinished || _phase != Phase.Depart || _db != null || _departEnd.Epoch == default)
            return false;
        deltaV = OrbitalMath.GetStateVectors3D(_departEnd, _departAt).velocity
            - OrbitalMath.GetStateVectors3D(_departStart, _departAt).velocity;
        return double.IsFinite(deltaV.X) && double.IsFinite(deltaV.Y) && double.IsFinite(deltaV.Z);
    }

    /// <summary>When the interplanetary mid-course correction is due, for the map's predicted path; default when there is none ahead.</summary>
    internal DateTime PlannedCorrectionAt
        => _interplanetary && !IsFinished && _phase is Phase.Depart or Phase.Escape or Phase.Cruise ? _correctAt : default;

    /// <summary>Mid-course Δv actually burned, in m/s. Zero when it was skipped.</summary>
    internal double CorrectionDeltaV => _correctionDv;

    [JsonProperty]
    KeplerElements _departStart;

    [JsonProperty]
    KeplerElements _departEnd;

    [JsonProperty]
    DateTime _departAt;

    [JsonProperty]
    DateTime _deadline;

    [JsonProperty]
    DateTime _wakeAt;

    [JsonProperty]
    bool _planned;

    [JsonProperty]
    bool _interplanetary;

    [JsonProperty]
    int _ancestorId;

    [JsonProperty]
    DateTime _exitAt;

    [JsonProperty]
    DateTime _arriveAt;

    [JsonProperty]
    DateTime _correctAt;

    [JsonProperty]
    DateTime _escapeDeadline;

    /// <summary>When the plan was made and the wait for the window began. Start of the progress bar.</summary>
    [JsonProperty]
    DateTime _plannedAt;

    /// <summary>Expected end of the burn now running, from the fuel it needs.</summary>
    [JsonProperty]
    DateTime _burnEndAt;

    /// <summary>When the step named by <see cref="SubstepText"/> began. Start of the step bar.</summary>
    [JsonProperty]
    DateTime _stepStartAt;

    [JsonProperty]
    DateTime _approachDeadline;

    /// <summary>In the target's sphere, and aerobraking has been weighed against the capture burn.</summary>
    [JsonProperty]
    bool _arrivalWeighed;

    [JsonProperty]
    double _captureDv;

    [JsonProperty]
    double _correctionDv;

    [JsonProperty]
    string _departParentName = "";

    /// <summary>
    /// Two levels down: the planet whose sphere the ship enters before the target moon's, when,
    /// and where relative to it. The cruise correction aims there; inside, a second correction
    /// aims at the moon. Zero for one level down.
    /// </summary>
    [JsonProperty]
    int _entryBodyId;

    [JsonProperty]
    DateTime _entryAt;

    [JsonProperty]
    double _entryX;

    [JsonProperty]
    double _entryY;

    [JsonProperty]
    double _entryZ;

    /// <summary>The sphere the last correction burn was planned in (the ancestor's or the entry planet's).</summary>
    [JsonProperty]
    int _correctedInId;

    /// <summary>
    /// A porkchop cell chosen in the nav window. Absent on a goal, which scans for the cheapest window.
    /// A standing-order clone drops the hint and scans again.
    /// </summary>
    [JsonProperty]
    bool _hinted;

    [JsonProperty]
    DateTime _hintDepart;

    [JsonProperty]
    DateTime _hintArrive;

    [JsonProperty]
    double _hintDx;

    [JsonProperty]
    double _hintDy;

    [JsonProperty]
    double _hintDz;

    [JsonProperty]
    double _hintAx;

    [JsonProperty]
    double _hintAy;

    [JsonProperty]
    double _hintAz;

    NewtonSimpleMoveDB? _db;
    Entity _factionEntity;

    internal override Entity EntityCommanding => _entityCommanding;

    public static SoiTransferAction CreateCommand(
        Entity ship, Entity target, DateTime now,
        double arrivalPeriapsis = 0, double arrivalApoapsis = 0,
        TransferWindow? window = null)
    {
        var cmd = new SoiTransferAction
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            _entityCommanding = ship,
            TargetId = target.Id,
            ArrivalPeriapsis = arrivalPeriapsis,
            ArrivalApoapsis = arrivalApoapsis,
            CreatedDate = ship.StarSysDateTime,
            ActionOnDate = now,
        };
        if (window is TransferWindow hinted
            && hinted.Arrive > hinted.Depart
            && hinted.DepartDeltaV.Length() > 1)
        {
            cmd._hinted = true;
            cmd._hintDepart = hinted.Depart;
            cmd._hintArrive = hinted.Arrive;
            cmd._hintDx = hinted.DepartDeltaV.X;
            cmd._hintDy = hinted.DepartDeltaV.Y;
            cmd._hintDz = hinted.DepartDeltaV.Z;
            cmd._hintAx = hinted.ArriveDeltaV.X;
            cmd._hintAy = hinted.ArriveDeltaV.Y;
            cmd._hintAz = hinted.ArriveDeltaV.Z;
        }
        cmd.UpdateDetailString();
        return cmd;
    }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status != ActionStatus.Running || _entityCommanding == null)
            return;
        if (_entityCommanding.TryGetDataBlob<NewtonSimpleMoveDB>(out var burn))
            _db = burn;
        Wake(_wakeAt);
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (atDateTime < ActionOnDate || _entityCommanding == null)
            return;

        string step = SubstepText;
        if (!_planned)
        {
            if (!TryPlan(atDateTime))
                return;
        }

        if (_phase == Phase.Depart)
            TryDepart(atDateTime);
        if (_phase == Phase.Escape && !IsFinished)
            TryEscape(atDateTime);
        if (_phase == Phase.Cruise && !IsFinished)
            TryCruise(atDateTime);
        if (_phase == Phase.Correct && !IsFinished)
            TryCorrect(atDateTime);
        if (_phase == Phase.Approach && !IsFinished)
            TryApproach(atDateTime);
        if (_phase == Phase.Coast && !IsFinished)
            TryCoast(atDateTime);
        if (_phase == Phase.Capture && !IsFinished)
            TryCapture(atDateTime);
        UpdateDetailString();
        if (SubstepText != step)
            _stepStartAt = atDateTime;
    }

    bool TryPlan(DateTime now)
    {
        if (!ResolveTarget(out var target))
        {
            Fail("target is gone");
            return false;
        }
        if (!_entityCommanding.TryGetDataBlob<OrbitDB>(out var shipOrbit) || shipOrbit.Parent == null)
        {
            Fail("ship is not in a stable orbit");
            return false;
        }
        if (!target.TryGetDataBlob<OrbitDB>(out var targetOrbit))
        {
            Fail("target is not in a stable orbit");
            return false;
        }

        double budget = _entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)
            ? thrust.DeltaV
            : 0;
        if (PatchedConic.IsOneLevelTransfer(_entityCommanding, target)
            || PatchedConic.IsMultiLevelTransfer(_entityCommanding, target))
            return PlanPatched(target, now, budget);

        var plan = SoiTransferMath.Evaluate(
            _entityCommanding, target, shipOrbit.Parent, shipOrbit, targetOrbit, now, budget,
            ArrivalPeriapsis, ArrivalApoapsis);
        if (plan.Kind != SoiTransferMath.Kind.Ready)
        {
            Fail(string.IsNullOrEmpty(plan.Reason) ? "transfer solution did not converge" : plan.Reason);
            return false;
        }

        _departStart = plan.Start;
        _departEnd = plan.End;
        _departAt = plan.DepartAt;
        _deadline = plan.Deadline;
        _arriveAt = After(now, plan.EtaSeconds);
        _plannedAt = now;
        _phase = Phase.Depart;
        _planned = true;
        MarkRunning();
        _details = "Transfer to " + target.GetName(_entityCommanding.FactionOwnerID);
        ShipLogBook.NoteWaitingForWindow(_entityCommanding, now, _departAt);
        Wake(_departAt);
        return true;
    }

    void TryDepart(DateTime at)
    {
        if (_db != null && !_db.IsComplete && !_db.IsFailed)
            return;
        if (_db != null && _db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        if (_db != null && _db.IsComplete)
        {
            _db = null;
            if (_interplanetary)
            {
                _phase = Phase.Escape;
                _details = "Leaving " + DepartParentName() + "'s sphere";
                Wake(_escapeDeadline);
            }
            else
            {
                _phase = Phase.Coast;
                Wake(_deadline);
            }
            return;
        }
        if (at + TimeSpan.FromSeconds(1) < _departAt)
        {
            Wake(_departAt);
            return;
        }

        var parent = _entityCommanding.GetSOIParentEntity();
        if (parent == null)
        {
            Fail("no SOI parent");
            return;
        }

        try
        {
            _db = new NewtonSimpleMoveDB(parent, _departStart, _departEnd, _departAt);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail("transfer solution did not converge");
            return;
        }

        _entityCommanding.SetDataBlob(_db);
        NewtonSimpleProcessor.ProcessEntity(_entityCommanding, at);
        if (_db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        double dv = DvBetween(_departStart, _departEnd, _departAt);
        NoteBurn(at, "Departure burn", dv);
        if (_db.IsComplete)
        {
            _db = null;
            if (_interplanetary)
            {
                _phase = Phase.Escape;
                _details = "Leaving " + DepartParentName() + "'s sphere";
                Wake(_escapeDeadline);
            }
            else
            {
                _phase = Phase.Coast;
                Wake(_deadline);
            }
            return;
        }

        // The burn keeps running on the one-second hotloop. Wake when it should be done.
        double seconds = 30;
        if (_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)
            && thrust.FuelBurnRate > 0
            && _entityCommanding.TryGetDataBlob<MassVolumeDB>(out var mass))
        {
            double fuel = OrbitMath.TsiolkovskyFuelUse(mass.MassTotal, thrust.ExhaustVelocity, dv);
            seconds = fuel / thrust.FuelBurnRate + 5;
        }
        _burnEndAt = at.AddSeconds(Math.Clamp(seconds, 5, 86400));
        Wake(_burnEndAt);
    }

    bool PlanPatched(Entity target, DateTime now, double budget)
    {
        var plan = _hinted
            ? PatchedConicPlanner.TryPlanFromWindow(
                _entityCommanding, target, now, budget, HintedWindow(), ArrivalPeriapsis, ArrivalApoapsis)
            : PatchedConicPlanner.TryPlan(
                _entityCommanding, target, now, budget, ArrivalPeriapsis, ArrivalApoapsis);
        if (!plan.Feasible)
        {
            Fail(string.IsNullOrEmpty(plan.Reason) ? "transfer did not converge" : plan.Reason);
            return false;
        }

        var ancestor = PatchedConic.FindCommonAncestor(_entityCommanding, target);
        if (ancestor == null)
        {
            Fail("transfer did not converge");
            return false;
        }

        _departStart = plan.EscapeStart;
        _departEnd = plan.EscapeEnd;
        _departAt = plan.DepartAt;
        _exitAt = plan.ExitAt;
        _arriveAt = plan.ArriveAt;
        _captureDv = plan.CaptureDeltaV;
        _ancestorId = ancestor.Id;
        _interplanetary = true;
        _departParentName = _entityCommanding.GetSOIParentEntity()?.GetName(_entityCommanding.FactionOwnerID) ?? "the parent";
        _entryBodyId = plan.EntryBodyId;
        _entryAt = plan.EntryAt;
        _entryX = plan.EntryOffset.X;
        _entryY = plan.EntryOffset.Y;
        _entryZ = plan.EntryOffset.Z;

        double escape = (_exitAt - _departAt).TotalSeconds;
        if (!(escape > 60) || !double.IsFinite(escape))
            escape = 86400 * 4;
        _escapeDeadline = After(_departAt, escape * 1.5);

        double coast = (_arriveAt - _exitAt).TotalSeconds;
        if (!(coast > 3600) || !double.IsFinite(coast))
            coast = (_arriveAt - _departAt).TotalSeconds;
        if (!(coast > 3600) || !double.IsFinite(coast))
            coast = 86400 * 200;
        _correctAt = After(_exitAt == default ? _departAt : _exitAt, coast * 0.5);

        double trip = (_arriveAt - _departAt).TotalSeconds;
        if (!(trip > 86400) || !double.IsFinite(trip))
            trip = 86400 * 260;
        _approachDeadline = After(_departAt, trip * 1.5);
        _deadline = _approachDeadline;
        _plannedAt = now;

        _phase = Phase.Depart;
        _planned = true;
        MarkRunning();
        _details = "Transfer to " + target.GetName(_entityCommanding.FactionOwnerID)
            + ", depart " + _departAt.ToString("yyyy-MM-dd HH:mm:ss")
            + ", arrive " + _arriveAt.ToString("yyyy-MM-dd HH:mm:ss");
        ShipLogBook.NoteWaitingForWindow(_entityCommanding, now, _departAt);
        Wake(_departAt);
        return true;
    }

    TransferWindow HintedWindow()
        => new TransferWindow(
            _hintDepart, _hintArrive,
            new Vector3(_hintDx, _hintDy, _hintDz),
            new Vector3(_hintAx, _hintAy, _hintAz),
            0, 0, 0);

    void TryEscape(DateTime at)
    {
        var parent = _entityCommanding.GetSOIParentEntity();
        if (parent != null && parent.Id == _ancestorId)
        {
            EnterCruise(at);
            return;
        }
        if (at > _escapeDeadline)
        {
            Fail("Did not leave " + DepartParentName() + "'s sphere");
            return;
        }
        Wake(_escapeDeadline);
    }

    void EnterCruise(DateTime at)
    {
        _details = "Cruise to " + TargetName()
            + ", correct " + _correctAt.ToString("yyyy-MM-dd")
            + ", arrive " + _arriveAt.ToString("yyyy-MM-dd");
        if (_correctAt <= at.AddSeconds(1))
        {
            _phase = Phase.Correct;
            TryCorrect(at);
            return;
        }

        _phase = Phase.Cruise;
        Interrupt(_arriveAt);
        Wake(_correctAt);
    }

    void TryCruise(DateTime at)
    {
        var parent = _entityCommanding.GetSOIParentEntity();
        if (parent != null && parent.Id == TargetId)
        {
            BeginCapture(parent, at);
            return;
        }
        if (at.AddSeconds(1) >= _correctAt)
        {
            _phase = Phase.Correct;
            TryCorrect(at);
            return;
        }
        if (at > _approachDeadline)
        {
            Fail("Missed the encounter with " + TargetName());
            return;
        }
        Wake(_correctAt);
    }

    void TryCorrect(DateTime at)
    {
        if (_db != null && !_db.IsComplete && !_db.IsFailed)
            return;
        if (_db != null && _db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        if (_db != null && _db.IsComplete)
        {
            _db = null;
            BeginApproach(at);
            return;
        }
        if (at.AddSeconds(1) < _correctAt)
        {
            Wake(_correctAt);
            return;
        }

        if (!ResolveTarget(out var target) || !ResolveAncestor(out var ancestor))
        {
            BeginApproach(at);
            return;
        }

        // In the ancestor's sphere, the cruise correction; in the entry planet's (two levels
        // down), the one that aims at the target moon.
        var parent = _entityCommanding.GetSOIParentEntity();
        bool inEntry = _entryBodyId != 0 && parent != null && parent.Id == _entryBodyId;
        if (parent == null || (parent.Id != _ancestorId && !inEntry))
        {
            BeginApproach(at);
            return;
        }
        _correctedInId = parent.Id;

        double rp = ArrivalPeriapsis > 0 ? ArrivalPeriapsis : OrbitMath.LowOrbitRadius(target);
        double dv = 0;
        KeplerElements start = default;
        KeplerElements end = default;
        bool planned;
        if (_entryBodyId != 0 && !inEntry)
        {
            planned = ResolveEntity(_entryBodyId, out var entryBody)
                && PatchedConicPlanner.TryCorrectionToPoint(
                    _entityCommanding, entryBody, ancestor, at, _entryAt, new Vector3(_entryX, _entryY, _entryZ),
                    out dv, out start, out end);
        }
        else
        {
            planned = PatchedConicPlanner.TryCorrection(
                _entityCommanding, target, inEntry ? parent : ancestor, at, _arriveAt, rp,
                out dv, out start, out end);
        }
        if (!planned)
        {
            BeginApproach(at);
            return;
        }

        // Under 1 m/s is skipped unless it still misses by a good part of the target's sphere
        // over the time left: 0.5 m/s for 233 days is 10,000 km, and Ellie's sphere is 128 km.
        double aimAt = (_entryBodyId != 0 && !inEntry ? _entryAt : _arriveAt).Subtract(at).TotalSeconds;
        if (dv < 1 && !(dv * aimAt > MissFraction * target.GetSOI_m()))
        {
            BeginApproach(at);
            return;
        }

        double budget = _entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)
            ? thrust.DeltaV
            : 0;
        if (dv > budget - _captureDv)
        {
            ShipLogBook.Append(
                _entityCommanding, at, ShipLogKind.Action,
                "Midcourse correction skipped, short of Δv");
            BeginApproach(at);
            return;
        }

        try
        {
            _db = new NewtonSimpleMoveDB(parent, start, end, at);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            BeginApproach(at);
            return;
        }

        _entityCommanding.SetDataBlob(_db);
        NewtonSimpleProcessor.ProcessEntity(_entityCommanding, at);
        _correctionDv = dv;
        NoteBurn(at, "Midcourse correction", dv);
        if (_db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        if (_db.IsComplete)
        {
            _db = null;
            BeginApproach(at);
            return;
        }

        double seconds = 30;
        if (thrust != null && thrust.FuelBurnRate > 0
            && _entityCommanding.TryGetDataBlob<MassVolumeDB>(out var mass))
        {
            double fuel = OrbitMath.TsiolkovskyFuelUse(mass.MassTotal, thrust.ExhaustVelocity, dv);
            seconds = fuel / thrust.FuelBurnRate + 5;
        }
        _burnEndAt = at.AddSeconds(Math.Clamp(seconds, 5, 86400));
        Wake(_burnEndAt);
    }

    void BeginApproach(DateTime at)
    {
        _phase = Phase.Approach;
        _details = "Approach " + TargetName();
        TryApproach(at);
    }

    void TryApproach(DateTime at)
    {
        var parent = _entityCommanding.GetSOIParentEntity();
        if (parent != null && parent.Id == TargetId)
        {
            BeginCapture(parent, at);
            return;
        }
        if (at > _approachDeadline)
        {
            Fail("Missed the encounter with " + TargetName());
            return;
        }
        if (_entryBodyId != 0 && _correctedInId != _entryBodyId && at < _arriveAt)
        {
            // Two levels down: once in the entry planet's sphere, correct toward the moon.
            if (parent != null && parent.Id == _entryBodyId)
            {
                _phase = Phase.Correct;
                _correctAt = at;
                TryCorrect(at);
                return;
            }
            DateTime look = at < _entryAt ? After(_entryAt, 1800) : After(at, 6 * 3600);
            Wake(look < _arriveAt ? look : _arriveAt);
            return;
        }
        Wake(at >= _arriveAt ? _approachDeadline : _arriveAt);
    }

    void BeginCapture(Entity parent, DateTime at)
    {
        _phase = Phase.Capture;
        _details = "Capture at " + parent.GetName(_entityCommanding.FactionOwnerID);
        TryCapture(at);
    }

    void TryCoast(DateTime at)
    {
        var parent = _entityCommanding.GetSOIParentEntity();
        if (parent != null && parent.Id == TargetId)
        {
            _phase = Phase.Capture;
            _details = "Capture at " + parent.GetName(_entityCommanding.FactionOwnerID);
            TryCapture(at);
            return;
        }
        if (at > _deadline)
        {
            Fail("Missed the encounter with " + TargetName());
            return;
        }
        Wake(_deadline);
    }

    void TryCapture(DateTime at)
    {
        if (_db != null && !_db.IsComplete && !_db.IsFailed)
            return;
        if (_db != null && _db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        if (_db != null && _db.IsComplete)
        {
            Succeed();
            if (!_details.StartsWith("Elliptical orbit"))
                _details = "Arrived at " + TargetName() + ".";
            return;
        }

        if (!_entityCommanding.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent == null)
            return;

        var parent = orbit.Parent;
        double parking = ArrivalPeriapsis > 0 ? ArrivalPeriapsis : OrbitMath.LowOrbitRadius(parent);
        if (parent.TryGetDataBlob<MassVolumeDB>(out var body) && parking <= body.RadiusInM)
            parking = OrbitMath.LowOrbitRadius(parent);

        var state = StateAt(orbit, at);
        Vector3 pos = state.pos;
        Vector3 vel = state.vel;
        double rHere = pos.Length();

        // Just in the sphere, where aiming into the air is cheap. A goal plans this again by itself; an order given by hand has the
        // braking queued behind this one.
        if (!_arrivalWeighed)
        {
            _arrivalWeighed = true;
            if (MovePlanner.TryAerobrakeHere(_entityCommanding, parent,
                    new MoveOrderOptions(Periapsis: ArrivalPeriapsis, Apoapsis: ArrivalApoapsis), at, out var aerobrake))
            {
                aerobrake.ParentGoalId = ParentGoalId;
                if (!_entityCommanding.TryGetDataBlob<ActionQueueDB>(out var queue)) throw new KeyNotFoundException(nameof(ActionQueueDB));
                queue.ActionList.Insert(Array.IndexOf(queue.ActionList.ToArray(), this) + 1, aerobrake);
                Succeed();
                _details = "Arrived at " + TargetName() + ", aerobraking.";
                Interrupt(at.AddSeconds(1));
                return;
            }
        }

        bool periapsisUndershoots = orbit.Periapsis > 1 && orbit.Periapsis < parking;
        bool straightPass = orbit.Eccentricity > StraightPassEccentricity;

        if (straightPass)
        {
            // Round a small rock the hyperbola is all but a line, crossed in about a minute
            // (Ellie: 256 km at 3.3 km/s). A finite capture burn would still be running out the
            // far side, so wait for the closest point and capture there at once into the
            // parking orbit (below), paid from the tank.
            if (!TryPeriapsis(orbit, at, out DateTime closest))
            {
                Fail("Missed the encounter with " + TargetName());
                return;
            }
            if (closest > at.AddSeconds(2))
            {
                Wake(closest);
                return;
            }
            state = StateAt(orbit, at);
            pos = state.pos;
            vel = state.vel;
            rHere = pos.Length();
        }
        // Don't follow a lithobrake periapsis. Burn at the parking altitude on the
        // way in, or now if a time step already carried us to or below it.
        else if (periapsisUndershoots && rHere <= parking + 1)
        {
            // Capture at the current radius (clamped to parking below).
        }
        else if (periapsisUndershoots
                 && TryAltitudeCrossing(orbit, at, parking, out DateTime cross)
                 && cross > at.AddSeconds(2))
        {
            Wake(cross);
            return;
        }
        else
        {
            if (!TryPeriapsis(orbit, at, out DateTime peri))
            {
                Fail("Missed the encounter with " + TargetName());
                return;
            }
            if (peri > at.AddSeconds(2))
            {
                Wake(peri);
                return;
            }
            state = StateAt(orbit, at);
            pos = state.pos;
            vel = state.vel;
            rHere = pos.Length();
        }

        double budget = _entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)
            ? thrust.DeltaV
            : 0;

        if ((rHere < parking || straightPass) && parking > 1 && rHere > 1)
        {
            // A time step landed us below parking (a lithobrake periapsis), or a
            // straight pass reached its closest point. Snap to a circular parking
            // orbit rather than burning between two radii, and pay the capture
            // from the tank: the change from the arrival velocity to circular at
            // parking.
            pos = Vector3.Normalise(pos) * parking;
            double sgpLift = OrbitMath.SGP(parent, _entityCommanding);
            Vector3 circ = ProgradeCircular(pos, vel, sgpLift);
            double captureDv = (vel - circ).Length();
            if (captureDv > budget)
            {
                Fail($"needs {captureDv:N0} m/s Δv, have {budget:N0} m/s");
                return;
            }
            if (!_entityCommanding.TryGetDataBlob<MassVolumeDB>(out var massDb)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (thrust != null && thrust.ExhaustVelocity > 0)
            {
                if (!_entityCommanding.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var fuelType = factionInfoDB.Data.CargoGoods.GetAny(thrust.FuelType);
                double fuel = OrbitMath.TsiolkovskyFuelUse(massDb.MassTotal, thrust.ExhaustVelocity, captureDv);
                CargoTransferProcessor.AddRemoveCargoMass(_entityCommanding, fuelType!, -fuel);
            }
            NoteBurn(at, "Capture burn", captureDv);
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double parentMass = massVolumeDB.MassDry;
            var parked = OrbitDB.FromVector(parent, massDb.MassDry, parentMass, pos, circ, at);
            _entityCommanding.SetDataBlob(parked);
            // The position only follows the orbit every few minutes; a range check before then
            // would still see the old, deeper point.
            MoveStateProcessor.ProcessForType(parked, at);
            if (!_entityCommanding.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.RelativePosition = pos;
            Succeed();
            _details = "Arrived at " + parent.GetName(_entityCommanding.FactionOwnerID) + ".";
            return;
        }

        if (!MovePlanner.TryArrivalBurn(
                _entityCommanding, parent, pos, vel, budget, at,
                out bool circular, out bool hold, out Vector3 slowed, out double shortfall))
        {
            double mu = OrbitMath.SGP(parent, _entityCommanding);
            double need = (vel - ProgradeCircular(pos, vel, mu)).Length();
            Fail($"needs {need:N0} m/s Δv, have {budget:N0} m/s");
            return;
        }

        if (hold || (circular && (vel - slowed).Length() < 0.01 && orbit.Eccentricity < 0.05))
        {
            Succeed();
            _details = hold
                ? MovePlanner.EllipticalOrbitDetails(parent, _entityCommanding, shortfall)
                : "Arrived at " + parent.GetName(_entityCommanding.FactionOwnerID) + ".";
            return;
        }

        double sgp = OrbitMath.SGP(parent, _entityCommanding);
        var startKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, vel, at);
        KeplerElements targetKE;
        if (!circular && ArrivalApoapsis > ArrivalPeriapsis && ArrivalPeriapsis > 0)
        {
            double r = pos.Length();
            double a = (r + ArrivalApoapsis) / 2.0;
            double vEll = Math.Sqrt(sgp * (2.0 / r - 1.0 / a));
            Vector3 dir = Vector3.Normalise(vel);
            if (dir.Length() < 0.5)
                dir = Vector3.Normalise(Vector3.Cross(new Vector3(0, 0, 1), pos));
            targetKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, dir * vEll, at);
        }
        else if (circular)
        {
            // Same plane as the arrival. KeplerCircularFromPosition tilts a new
            // orbit from the position alone, and the burn then costs the
            // plane change as well as the capture.
            targetKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, ProgradeCircular(pos, vel, sgp), at);
        }
        else
        {
            targetKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, slowed, at);
            _details = MovePlanner.EllipticalOrbitDetails(parent, _entityCommanding, shortfall);
        }

        if (!double.IsFinite(targetKE.SemiMajorAxis))
        {
            Fail("transfer solution did not converge");
            return;
        }

        try
        {
            _db = new NewtonSimpleMoveDB(parent, startKE, targetKE, at);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail("not enough ΔV");
            return;
        }

        _entityCommanding.SetDataBlob(_db);
        NewtonSimpleProcessor.ProcessEntity(_entityCommanding, at);
        // The same flat difference the burn charges. The arrival velocity against the
        // flat target velocity read a retrograde capture as several km/s.
        double dv = DvBetween(startKE, targetKE, at);
        if (_db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        NoteBurn(at, "Capture burn", dv);
        if (_db.IsComplete)
        {
            Succeed();
            if (!_details.StartsWith("Elliptical orbit"))
                _details = "Arrived at " + parent.GetName(_entityCommanding.FactionOwnerID) + ".";
            return;
        }
        double seconds = 30;
        if (thrust != null && thrust.FuelBurnRate > 0
            && _entityCommanding.TryGetDataBlob<MassVolumeDB>(out var mass))
        {
            double fuel = OrbitMath.TsiolkovskyFuelUse(mass.MassTotal, thrust.ExhaustVelocity, dv);
            seconds = fuel / thrust.FuelBurnRate + 5;
        }
        _burnEndAt = at.AddSeconds(Math.Clamp(seconds, 5, 86400));
        Wake(_burnEndAt);
    }

    /// <summary>
    /// Next time the orbit's radius falls to <paramref name="radius"/> while inbound.
    /// Used so a capture burns at parking altitude instead of a subsurface periapsis.
    /// </summary>
    static bool TryAltitudeCrossing(OrbitDB orbit, DateTime at, double radius, out DateTime when)
    {
        when = at;
        var state = StateAt(orbit, at);
        double r = state.pos.Length();
        if (!(r > 1) || !double.IsFinite(r) || !double.IsFinite(radius) || radius < 1)
            return false;
        if (r <= radius)
            return true;

        double lo = 0;
        double hi = 60;
        while (hi < 86400.0 * 40)
        {
            var ahead = StateAt(orbit, at.AddSeconds(hi));
            double rr = ahead.pos.Length();
            if (!(rr > 1) || !double.IsFinite(ahead.vel.X))
                return false;
            if (rr <= radius)
                break;
            if (hi > 60 && Vector3.Dot(ahead.pos, ahead.vel) / Math.Max(rr, 1) > 0 && rr > r)
                return false;
            hi *= 2;
        }
        if (hi >= 86400.0 * 40)
            return false;

        for (int i = 0; i < 40; i++)
        {
            double mid = (lo + hi) / 2.0;
            var ahead = StateAt(orbit, at.AddSeconds(mid));
            if (ahead.pos.Length() > radius)
                lo = mid;
            else
                hi = mid;
        }
        when = at.AddSeconds(hi);
        return true;
    }

    static bool TryPeriapsis(OrbitDB orbit, DateTime at, out DateTime peri)
    {
        peri = at;
        var state = StateAt(orbit, at);
        double r = state.pos.Length();
        if (!(r > 1) || !double.IsFinite(r) || !double.IsFinite(state.vel.X))
            return false;
        double radial = Vector3.Dot(state.pos, state.vel) / r;
        if (radial >= -1)
            return true;

        double lo = 0;
        double hi = 60;
        while (hi < 86400.0 * 40)
        {
            var ahead = StateAt(orbit, at.AddSeconds(hi));
            double rr = ahead.pos.Length();
            if (!(rr > 1) || !double.IsFinite(ahead.vel.X))
                return false;
            if (Vector3.Dot(ahead.pos, ahead.vel) / rr >= 0)
                break;
            hi *= 2;
        }
        if (hi >= 86400.0 * 40)
            return true;

        for (int i = 0; i < 40; i++)
        {
            double mid = (lo + hi) / 2.0;
            var ahead = StateAt(orbit, at.AddSeconds(mid));
            double rr = Math.Max(ahead.pos.Length(), 1);
            if (Vector3.Dot(ahead.pos, ahead.vel) / rr < 0)
                lo = mid;
            else
                hi = mid;
        }
        peri = at.AddSeconds(hi);
        return true;
    }

    /// <summary>
    /// Parent-relative state. <see cref="OrbitalMath.GetStateVectors(KeplerElements, DateTime)"/>
    /// returns a 2D velocity and drops the out-of-plane part, which puts the capture
    /// burn on the wrong side of a sphere that is not in the ecliptic.
    /// </summary>
    static (Vector3 pos, Vector3 vel) StateAt(OrbitDB orbit, DateTime at)
    {
        var state = OrbitMath.GetStateVectors(orbit, at);
        return (state.pos, state.Velocity);
    }

    /// <summary>Circular velocity in the plane of <paramref name="vel"/>, prograde.</summary>
    static Vector3 ProgradeCircular(Vector3 pos, Vector3 vel, double mu)
    {
        double r = pos.Length();
        Vector3 h = Vector3.Cross(pos, vel);
        Vector3 dir = h.Length() > 1 ? Vector3.Normalise(Vector3.Cross(h, pos)) : Vector3.Normalise(vel);
        if (dir.Length() < 0.5)
            dir = new Vector3(0, 1, 0);
        double speed = r > 1 && mu > 0 ? Math.Sqrt(mu / r) : 0;
        return dir * speed;
    }

    static double DvBetween(KeplerElements start, KeplerElements end, DateTime at)
    {
        var v0 = OrbitalMath.GetStateVectors3D(start, at).velocity;
        var v1 = OrbitalMath.GetStateVectors3D(end, at).velocity;
        return (v1 - v0).Length();
    }

    void NoteBurn(DateTime at, string label, double dv)
    {
        if (_entityCommanding == null || !(dv >= 0.01) || !double.IsFinite(dv))
            return;
        ShipLogBook.Append(
            _entityCommanding, at, ShipLogKind.Action,
            label + ", " + Stringify.Velocity(dv) + ".");
    }

    void Wake(DateTime when)
    {
        if (!Interrupt(when))
            return;
        _wakeAt = when;
    }

    /// <summary>Queue a later wake without forgetting the sooner one saved in <see cref="_wakeAt"/>.</summary>
    bool Interrupt(DateTime when)
    {
        if (_entityCommanding?.Manager == null)
            return false;
        var pulses = _entityCommanding.Manager.ManagerSubpulses;
        if (when <= pulses.StarSysDateTime)
            return false;
        pulses.AddEntityInterupt(when, nameof(ActionQueueProcessor), _entityCommanding);
        return true;
    }

    static DateTime After(DateTime from, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        double cap = 86400.0 * 365.25 * 30;
        if (seconds > cap)
            seconds = cap;
        try
        {
            return from.AddSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.MaxValue;
        }
    }

    bool ResolveAncestor(out Entity ancestor)
    {
        ancestor = null!;
        var game = _entityCommanding?.Manager?.Game;
        return game != null && game.GlobalManager.TryGetGlobalEntityById(_ancestorId, out ancestor);
    }

    string DepartParentName()
    {
        if (!string.IsNullOrEmpty(_departParentName))
            return _departParentName;
        return _entityCommanding?.GetSOIParentEntity()?.GetName(_entityCommanding.FactionOwnerID) ?? "the parent";
    }

    bool ResolveEntity(int id, out Entity entity)
    {
        entity = null!;
        var game = _entityCommanding?.Manager?.Game;
        return game != null && game.GlobalManager.TryGetGlobalEntityById(id, out entity);
    }

    bool ResolveTarget(out Entity target)
    {
        target = null!;
        var game = _entityCommanding?.Manager?.Game;
        return game != null && game.GlobalManager.TryGetGlobalEntityById(TargetId, out target);
    }

    string TargetName()
    {
        if (ResolveTarget(out var target))
            return target.GetName(_entityCommanding.FactionOwnerID);
        return "the target";
    }

    public override void Stop(DateTime at)
    {
        if (_entityCommanding == null || _db == null)
            return;
        NewtonSimpleProcessor.Abort(_entityCommanding, at);
    }

    public override void UpdateDetailString()
    {
        if (string.IsNullOrEmpty(_details))
            _details = Name;
    }

    protected override void CheckProgress()
    {
        if (_db != null && _db.IsFailed)
            Fail("not enough ΔV");
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!CommandHelpers.IsCommandValid(
                game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid,
                out _factionEntity, out _entityCommanding))
            return false;
        return game.GlobalManager.TryGetGlobalEntityById(TargetId, out _);
    }

    public override EntityAction Clone()
    {
        var copy = new SoiTransferAction
        {
            UseActionLanes = UseActionLanes,
            ParentGoalId = ParentGoalId,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            _entityCommanding = _entityCommanding,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            TargetId = TargetId,
            ArrivalPeriapsis = ArrivalPeriapsis,
            ArrivalApoapsis = ArrivalApoapsis,
        };
        copy.UpdateDetailString();
        return copy;
    }
}

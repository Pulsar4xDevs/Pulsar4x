using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement;

/// <summary>
/// Rendezvous onto another object's orbit around the shared SOI parent (Phobos, a ship,
/// a station). Circularise leftover first; this action then Hohmanns or phases from the
/// current circular orbit. Burns are sequenced internally so the queue shows one order.
/// </summary>
public class MatchOrbitAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name => _name;
    string _name = "Match Orbit";
    string _details = "Match orbit";
    public override string Details => _details;

    Entity _factionEntity;
    Entity _targetEntity;
    public int TargetEntityGuid { get; private set; }
    internal override Entity EntityCommanding => _entityCommanding;

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed || Status == ActionStatus.Succeeded)
            return;
        if (_targetEntity == null && _entityCommanding != null)
            _entityCommanding.Manager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity);
        if (_targetEntity == null)
        {
            Fail("The orbit target is missing.");
            return;
        }
        if (Status != ActionStatus.Running)
            return;
        if (_entityCommanding.TryGetDataBlob<NewtonSimpleMoveDB>(out var burn))
            _db = burn;
    }

    const double MaxEccentricityForTransfer = 0.01;
    const double CoOrbitalRadiusTolerance = 0.001;
    const double ArrivedAlongOrbitFraction = 0.01;
    const double ArrivedWithinLowOrbits = 3.0;
    const double ArrivedWithin_m = 10_000;

    [JsonProperty]
    List<(KeplerElements start, KeplerElements end, DateTime at)> _burns = new();
    [JsonProperty]
    int _next;
    NewtonSimpleMoveDB? _db;

    public static MatchOrbitAction CreateCommand(Entity ship, Entity target, DateTime? actionOnDate = null)
    {
        var cmd = new MatchOrbitAction
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            TargetEntityGuid = target.Id,
            _entityCommanding = ship,
            _targetEntity = target,
            CreatedDate = ship.StarSysDateTime,
            ActionOnDate = actionOnDate ?? ship.StarSysDateTime,
            _name = "Match orbit of " + target.GetName(ship.FactionOwnerID),
        };
        cmd.UpdateDetailString();
        return cmd;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (atDateTime < ActionOnDate)
            return;

        if (!IsRunning)
        {
            if (_targetEntity == null
                && !_entityCommanding.Manager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity))
            {
                Fail("target gone");
                _isFinished = true;
                _details = "target gone";
                return;
            }

            if (!TryPlanBurns(_entityCommanding, _targetEntity, atDateTime, out var burns, out var reason))
            {
                Fail(reason);
                _isFinished = true;
                _details = reason;
                return;
            }

            _burns.Clear();
            _burns.AddRange(burns);
            _next = 0;
            IsRunning = true;
            if (_burns.Count == 0)
            {
                _isFinished = true;
                _details = "Already matching";
                return;
            }

            // The departure is the first burn after now (a plane flip burns now). Planned once.
            foreach (var b in _burns)
            {
                if (b.at <= atDateTime)
                    continue;
                ShipLogBook.NoteWaitingForWindow(_entityCommanding, atDateTime, b.at);
                break;
            }
        }

        TryAdvanceBurn(atDateTime);
        UpdateDetailString();
    }

    void TryAdvanceBurn(DateTime atDateTime)
    {
        if (_db != null && !_db.IsComplete)
            return;
        if (_next >= _burns.Count)
        {
            _isFinished = true;
            return;
        }

        var burn = _burns[_next];
        if (atDateTime < burn.at)
            return;

        var parent = _entityCommanding.GetSOIParentEntity();
        if (parent == null)
        {
            Status = ActionStatus.Failed;
            _isFinished = true;
            return;
        }

        _db = new NewtonSimpleMoveDB(parent, burn.start, burn.end, burn.at);
        _entityCommanding.SetDataBlob(_db);
        NewtonSimpleProcessor.ProcessEntity(_entityCommanding, atDateTime);
        _next++;
        if (_db.IsComplete && _next >= _burns.Count)
            _isFinished = true;
    }

    internal static bool TryPlanBurns(
        Entity ship, Entity target, DateTime now,
        out List<(KeplerElements start, KeplerElements end, DateTime at)> burns,
        out string reason)
    {
        burns = new List<(KeplerElements, KeplerElements, DateTime)>();
        reason = string.Empty;

        if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbit) || shipOrbit.Parent == null)
        {
            reason = "ship is not in a stable orbit";
            return false;
        }
        if (!target.TryGetDataBlob<OrbitDB>(out var targetOrbit) || targetOrbit.Parent == null)
        {
            reason = "target is not in a stable orbit";
            return false;
        }
        if (shipOrbit.Parent != targetOrbit.Parent)
        {
            reason = "target is under a different SOI parent";
            return false;
        }
        if (shipOrbit.Eccentricity > MaxEccentricityForTransfer)
        {
            reason = "circularise first";
            return false;
        }

        var parent = shipOrbit.Parent;
        double sgp = OrbitMath.SGP(parent, ship);
        double shipRadius = shipOrbit.SemiMajorAxis;
        double targetRadius = targetOrbit.SemiMajorAxis;
        double shipAngle = AngleOf(ship, now);
        double targetAngle = AngleOf(target, now);
        double phaseAngle = NormaliseAngle(targetAngle - shipAngle);
        double along = AlongTrack(target, targetRadius);
        double phaseTol = targetRadius > 0 ? along / targetRadius : 0;
        double separation = ((Vector3)MoveMath.GetAbsoluteFuturePosition(ship, now)
                             - (Vector3)MoveMath.GetAbsoluteFuturePosition(target, now)).Length();

        // Warp drop-in leaves us dest+offset; that is arrived when the leftover is the same
        // sense and roughly the same altitude. Retrograde leftovers flip first, then match.
        double incl = RelativeInclination(shipOrbit, targetOrbit);
        const double maxIncl = 2.0 * Math.PI / 180.0;
        if (separation <= along && incl <= maxIncl && IsCoOrbital(shipRadius, targetRadius, target))
            return true;

        if (IsCoOrbital(shipRadius, targetRadius, target) && incl <= maxIncl
            && Math.Abs(phaseAngle) <= phaseTol)
            return true;

        var startKE = shipOrbit.GetElements();
        if (incl > maxIncl)
        {
            if (!TryPlaneChangeBurn(ship, targetOrbit, sgp, now, startKE, out var flipEnd, out reason))
                return false;
            burns.Add((startKE, flipEnd, now));
            startKE = flipEnd;
            shipRadius = flipEnd.SemiMajorAxis;
            // Recompute angles from the post-flip orbit.
            shipAngle = AngleOfKepler(startKE, now);
            phaseAngle = NormaliseAngle(targetAngle - shipAngle);
        }

        if (IsCoOrbital(shipRadius, targetRadius, target) && Math.Abs(phaseAngle) <= phaseTol)
            return true; // plane-change alone may already be enough

        (Vector3 deltaV, double timeInSeconds)[] manuvers;
        if (IsCoOrbital(shipRadius, targetRadius, target))
            manuvers = OrbitalMath.OrbitPhasingManuvers(startKE, sgp, now, phaseAngle);
        else
        {
            manuvers = OrbitalMath.HohmannOE(sgp, shipRadius, shipAngle, targetRadius, targetAngle);
            if (manuvers.Length > 1)
                manuvers[1].timeInSeconds += manuvers[0].timeInSeconds;
        }

        foreach (var manuver in manuvers)
        {
            DateTime nodeTime = now + TimeSpan.FromSeconds(manuver.timeInSeconds);
            var state = OrbitalMath.GetStateVectors(startKE, nodeTime);
            var position = state.position;
            var velocity = (Vector3)state.velocity;
            var deltaV = OrbitalMath.ProgradeToStateVector(sgp, manuver.deltaV, position, velocity);
            var endKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, position, velocity + deltaV, nodeTime);
            if (!double.IsFinite(endKE.SemiMajorAxis) || !double.IsFinite(endKE.Eccentricity))
            {
                reason = "transfer solution did not converge";
                return false;
            }
            burns.Add((startKE, endKE, nodeTime));
            startKE = endKE;
        }

        return burns.Count > 0;
    }

    static bool TryPlaneChangeBurn(
        Entity ship, OrbitDB targetOrbit, double sgp, DateTime now, KeplerElements startKE,
        out KeplerElements endKE, out string reason)
    {
        endKE = default;
        reason = string.Empty;
        var state = OrbitalMath.GetStateVectors(startKE, now);
        var pos = state.position;
        var vel = (Vector3)state.velocity;
        double r = pos.Length();
        if (!(r > 1))
        {
            reason = "no usable radius for plane change";
            return false;
        }
        var tgtState = OrbitMath.GetStateVectors(targetOrbit, now);
        var planeN = Vector3.Cross(tgtState.pos, tgtState.Velocity);
        if (planeN.Length() < 1e-12)
        {
            reason = "target orbit plane is degenerate";
            return false;
        }
        planeN = Vector3.Normalise(planeN);
        var radial = Vector3.Normalise(pos);
        var desiredDir = Vector3.Cross(planeN, radial);
        if (desiredDir.Length() < 1e-12)
        {
            reason = "plane-change direction is degenerate";
            return false;
        }
        desiredDir = Vector3.Normalise(desiredDir);
        double vCirc = Math.Sqrt(sgp / r);
        if (!double.IsFinite(vCirc) || vCirc <= 0)
        {
            reason = "circular speed for plane change is not finite";
            return false;
        }
        var desiredVel = desiredDir * vCirc;
        endKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, desiredVel, now);
        if (!double.IsFinite(endKE.SemiMajorAxis) || !double.IsFinite(endKE.Eccentricity)
            || endKE.Eccentricity > MaxEccentricityForTransfer)
        {
            reason = "plane-change solution did not converge";
            return false;
        }
        return true;
    }

    static double AngleOfKepler(KeplerElements ke, DateTime at)
    {
        var state = OrbitalMath.GetStateVectors(ke, at);
        var pos = state.position;
        var vel = (Vector3)state.velocity;
        double longitude = Math.Atan2(pos.Y, pos.X);
        double hz = pos.X * vel.Y - pos.Y * vel.X;
        return hz < 0 ? -longitude : longitude;
    }


    static double RelativeInclination(OrbitDB a, OrbitDB b)
    {
        double cos = Math.Cos(a.Inclination) * Math.Cos(b.Inclination)
            + Math.Sin(a.Inclination) * Math.Sin(b.Inclination)
              * Math.Cos(a.LongitudeOfAscendingNode - b.LongitudeOfAscendingNode);
        if (cos > 1) cos = 1;
        if (cos < -1) cos = -1;
        return Math.Acos(cos);
    }

    static bool IsCoOrbital(double shipRadius, double targetRadius, Entity target)
    {
        if (!double.IsFinite(shipRadius) || !double.IsFinite(targetRadius) || targetRadius <= 0)
            return false;
        double close = target.HasDataBlob<MassVolumeDB>()
            ? OrbitMath.LowOrbitRadius(target) * 2
            : ArrivedWithin_m;
        double tol = Math.Max(targetRadius * CoOrbitalRadiusTolerance, close);
        return Math.Abs(shipRadius - targetRadius) <= tol;
    }

    static double AlongTrack(Entity target, double targetRadius)
    {
        double close = target.HasDataBlob<MassVolumeDB>()
            ? OrbitMath.LowOrbitRadius(target) * ArrivedWithinLowOrbits
            : ArrivedWithin_m;
        if (!double.IsFinite(targetRadius) || targetRadius <= 0)
            return close;
        return Math.Max(close, targetRadius * ArrivedAlongOrbitFraction);
    }

    static double AngleOf(Entity entity, DateTime at)
    {
        // Longitude increases against a retrograde orbit, so phase would point the
        // wrong way. Measure the angle along the motion instead.
        Vector3 pos;
        Vector3 vel;
        if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
        {
            var state = OrbitMath.GetStateVectors(orbit, at);
            pos = state.pos;
            vel = state.Velocity;
        }
        else
        {
            var raw = MoveMath.GetRelativeFutureState(entity, at);
            pos = raw.pos;
            vel = raw.Velocity;
        }
        double longitude = Math.Atan2(pos.Y, pos.X);
        double hz = pos.X * vel.Y - pos.Y * vel.X;
        return hz < 0 ? -longitude : longitude;
    }

    static double NormaliseAngle(double radians)
    {
        while (radians > Math.PI) radians -= 2 * Math.PI;
        while (radians <= -Math.PI) radians += 2 * Math.PI;
        return radians;
    }

    public override void Stop(DateTime at)
    {
        if (_entityCommanding == null || _db == null)
            return;
        NewtonSimpleProcessor.Abort(_entityCommanding, at);
    }

    public override void UpdateDetailString()
    {
        if (_burns.Count == 0)
            _details = _name;
        else if (_next >= _burns.Count)
            _details = "Matched orbit";
        else
            _details = $"{_name} (burn {_next + 1}/{_burns.Count})";
    }

    internal override bool IsFinished()
    {
        if (_isFinished)
            return true;
        if (IsRunning && _db != null && _db.IsFailed)
        {
            Fail("not enough ΔV");
            return _isFinished = true;
        }
        if (IsRunning && _next >= _burns.Count && (_db == null || _db.IsComplete))
            return _isFinished = true;
        return false;
    }

    internal override bool IsValidCommand(Game game)
    {
        if (!CommandHelpers.IsCommandValid(
                game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid,
                out _factionEntity, out _entityCommanding))
            return false;
        return game.GlobalManager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity);
    }

    public override EntityAction Clone()
    {
        var copy = new MatchOrbitAction
        {
            UseActionLanes = UseActionLanes,
            ParentGoalId = ParentGoalId,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            _entityCommanding = _entityCommanding,
            _targetEntity = _targetEntity,
            TargetEntityGuid = TargetEntityGuid,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            _name = _name,
        };
        copy.UpdateDetailString();
        return copy;
    }

    /// <summary>Fuel already burned versus the burn's planned fuel, once the simple-move blob has a total.</summary>
    public double? TryGetProgress()
    {
        if (_db == null)
            return null;
        if (_db.IsComplete)
            return 1.0;
        return Pulsar4X.Api.OrderProgress.Fraction(_db.FuelBurned, _db.FuelTotal);
    }
}

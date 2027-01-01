using System;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement;

/// <summary>
/// Stops at a body with the help of its air, by the <see cref="ArrivalStrategy"/> the <see cref="ArrivalPlanner"/> chose: aim the
/// periapsis into the corridor, one or more passes (<see cref="AerobrakeProcessor"/>), with a burn at the lowest point or on the way
/// out when the plan has one, then up to the parking orbit on the engines. Each corridor is worked out afresh from where the ship is,
/// under the hull's heat limit and the load limit. It wakes only when there is something to do, and it can be cancelled at any time:
/// a pass the ship is in is flown out (<see cref="Stop"/>), and it is left on the orbit it has.
/// </summary>
public class AerobrakeCampaignAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name => "Aerobraking";
    public override string Details => _details;

    // Append only: saved by number.
    internal enum Phase { Aim, Inbound, Pass, Coast, Raise, Round }

    [JsonProperty] string _details = "Aerobraking";
    [JsonProperty] Phase _phase = Phase.Aim;
    [JsonProperty] public int BodyId { get; private set; }
    [JsonProperty] public ArrivalStrategy Strategy { get; private set; }
    [JsonProperty] public int PlannedPasses { get; private set; }
    [JsonProperty] public int PassesFlown { get; private set; }
    /// <summary>Share of the hull's heat limit its passes keep under.</summary>
    [JsonProperty] public double ShareLimit { get; private set; }
    /// <summary>The burn at the first pass's lowest point, m/s.</summary>
    [JsonProperty] public double BurnMs { get; private set; }
    /// <summary>The apoapsis the burn on the way out of an early exit leaves, m.</summary>
    [JsonProperty] public double ExitApoM { get; private set; }
    /// <summary>The parking orbit's radius, m; 0 for the usual low orbit.</summary>
    [JsonProperty] public double ParkM { get; private set; }
    [JsonProperty] DateTime _wakeAt;

    NewtonSimpleMoveDB? _burn;
    Entity _factionEntity;
    internal override Entity EntityCommanding => _entityCommanding;
    internal string PhaseText => _phase.ToString();

    public static AerobrakeCampaignAction CreateCommand(Entity ship, Entity body, ArrivalOption plan, double parkM = 0) => new()
    {
        RequestingFactionGuid = ship.FactionOwnerID,
        EntityCommandingGuid = ship.Id,
        _entityCommanding = ship,
        CreatedDate = ship.StarSysDateTime,
        ActionOnDate = ship.StarSysDateTime,
        BodyId = body.Id,
        Strategy = plan.Strategy,
        PlannedPasses = plan.Passes,
        ShareLimit = plan.ShareLimit,
        BurnMs = plan.BurnMs,
        ExitApoM = plan.ExitApoM,
        ParkM = parkM,
        _details = "Aerobraking at " + body.GetName(ship.FactionOwnerID) + ", " + Describe(plan.Strategy, plan.Passes),
    };

    static string Describe(ArrivalStrategy strategy, int passes) => strategy switch
    {
        ArrivalStrategy.SinglePass => "one pass",
        ArrivalStrategy.EarlyExit => "one shallow pass, engines finish",
        ArrivalStrategy.OberthPass when passes == 1 => "one pass with a burn",
        ArrivalStrategy.OberthPass => passes + " passes, a burn in the first",
        _ => passes + " passes",
    };

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status != ActionStatus.Running || _entityCommanding == null)
            return;
        if (_entityCommanding.TryGetDataBlob<NewtonSimpleMoveDB>(out var burn))
            _burn = burn;
        Wake(_wakeAt);
    }

    internal override void Execute(DateTime at)
    {
        if (at < ActionOnDate || _entityCommanding == null || IsFinished)
            return;
        // Handing an order over runs the queue at the game's clock, which is behind a drop-in in the middle of a step.
        if (_entityCommanding.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Epoch > at)
            return;
        MarkRunning();
        // In the air. The pass wakes the queue when it is over.
        if (_entityCommanding.HasDataBlob<AerobrakeDB>())
            return;
        if (_burn != null)
        {
            if (_burn.IsFailed)
            {
                Fail("not enough ΔV");
                return;
            }
            if (!_burn.IsComplete)
                return;
            _burn = null;
        }
        // The hotloop looks in on a coast; there is nothing to do before the wake that is booked.
        if (at < _wakeAt)
            return;

        // A step that needs no time leads straight to the next.
        while (!IsFinished && _burn == null && !_entityCommanding.HasDataBlob<AerobrakeDB>() && Step(at)) { }
    }

    /// <summary>The next thing to do at <paramref name="at"/>. True when the one after it can be looked at in the same instant.</summary>
    bool Step(DateTime at)
    {
        if (!_entityCommanding.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent is not { } body || body.Id != BodyId)
        {
            Fail("left the body it was braking at");
            return false;
        }
        var state = OrbitMath.GetStateVectors(orbit, at);
        if (ArrivalCase.Of(_entityCommanding, body, state.pos, state.Velocity, ParkM) is not { } c)
        {
            Fail("no safe way through the air");
            return false;
        }
        double mu = c.Air.Mu, r = c.RadiusM, energy = c.EnergyJkg;
        var (peri, apo) = DragArc.Apsides(mu, r, c.UpMs, c.AlongMs);
        // Seconds to the next periapsis; on the way in it is ahead by the time from it, on the way out a round less.
        double fromPeri = DragArc.TimeFromPeriapsis(mu, energy, peri, r);
        double period = energy < 0 ? DragArc.Period(mu, peri, apo) : double.PositiveInfinity;
        double toPeri = c.UpMs < 0 ? fromPeri : period - fromPeri;
        bool parked = apo <= c.ParkM * (1 + ArrivalPlanner.ParkTolerance);

        switch (_phase)
        {
            case Phase.Aim:
            {
                var craft = c.Craft with { HeatFluxCapWm2 = c.Craft.HeatFluxCapWm2 * ShareLimit };
                double burn = PassesFlown == 0 ? BurnMs : 0;
                if (!double.IsFinite(toPeri) || !DragArc.TryCorridor(c.Air, craft, energy, c.ParkM, burn, out double aim, out _))
                {
                    // Too near the parking orbit for another pass: the engines finish it from here, as the planner prices it.
                    if (PassesFlown > 0 && double.IsFinite(toPeri))
                    {
                        _phase = Phase.Raise;
                        return true;
                    }
                    Fail("no safe way through the air");
                    return false;
                }
                _phase = Phase.Inbound;
                return Burn(state.pos, c, c.UpMs, DragArc.AlongForPeriapsis(mu, r, c.UpMs, aim), at, "Aerobraking trim burn");
            }
            case Phase.Inbound:
            {
                double toAir = toPeri - DragArc.TimeFromPeriapsis(mu, energy, peri, c.Air.TopRadiusM);
                if (toAir > 1 && r > c.Air.TopRadiusM)
                {
                    Wake(at.AddSeconds(toAir));
                    return false;
                }
                if (!AerobrakeProcessor.Begin(_entityCommanding, body, PassesFlown == 0 ? BurnMs : 0, at))
                {
                    Fail("no safe way through the air");
                    return false;
                }
                PassesFlown++;
                _phase = Phase.Pass;
                return false;
            }
            case Phase.Pass:
            {
                _phase = Phase.Coast;
                double exit = Strategy == ArrivalStrategy.EarlyExit ? ArrivalPlanner.ExitBurnMs(mu, r, c.UpMs, c.AlongMs, ExitApoM) : 0;
                double keep = 1 - exit / Math.Sqrt(c.UpMs * c.UpMs + c.AlongMs * c.AlongMs);
                return Burn(state.pos, c, c.UpMs * keep, c.AlongMs * keep, at, "Capture burn");
            }
            case Phase.Coast:
            {
                if (apo > c.FarthestM)
                {
                    Fail("the pass did not capture the ship");
                    return false;
                }
                // Climbing to the apoapsis: what comes next is done there.
                double toApo = toPeri - period / 2;
                if (c.UpMs > 0 && toApo > 1)
                {
                    Wake(at.AddSeconds(toApo));
                    return false;
                }
                _phase = parked || PassesFlown >= PlannedPasses ? Phase.Raise : Phase.Aim;
                return true;
            }
            case Phase.Raise:
                _phase = Phase.Round;
                return Burn(state.pos, c, 0, DragArc.SpeedAtApsis(mu, r, c.ParkM), at, "Aerobraking raise burn");
            default:
            {
                // The far side of the orbit is the parking orbit; round it off there.
                bool here = Math.Abs(r - c.ParkM) <= c.ParkM * ArrivalPlanner.ParkTolerance;
                if (!here)
                {
                    double wait = Math.Abs(peri - c.ParkM) < Math.Abs(apo - c.ParkM) ? toPeri : (toPeri + period / 2) % period;
                    if (wait > 1)
                    {
                        Wake(at.AddSeconds(wait));
                        return false;
                    }
                }
                double round = Math.Sqrt(mu / r);
                if (Math.Abs(c.UpMs) > 1 || Math.Abs(c.AlongMs - round) > 1)
                    return Burn(state.pos, c, 0, round, at, "Aerobraking raise burn");
                Succeed();
                _details = "Aerobraked into orbit at " + body.GetName(_entityCommanding.FactionOwnerID);
                return false;
            }
        }
    }

    /// <summary>Burns to climb at <paramref name="up"/> and go along at <paramref name="along"/>, in the plane of the path. True when it is already over.</summary>
    bool Burn(Vector3 pos, ArrivalCase c, double up, double along, DateTime at, string label)
    {
        double dv = Math.Sqrt(Math.Pow(up - c.UpMs, 2) + Math.Pow(along - c.AlongMs, 2));
        if (dv < 0.01)
            return true;
        if (!_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || dv > thrust.DeltaV
            || !_entityCommanding.TryGetDataBlob<OrbitDB>(out var orbit) || !_entityCommanding.TryGetDataBlob<MassVolumeDB>(out var mass))
        {
            Fail("not enough ΔV");
            return false;
        }
        var outward = Vector3.Normalise(pos);
        var velocity = OrbitMath.GetStateVectors(orbit, at).Velocity;
        var ahead = Vector3.Normalise(velocity - outward * Vector3.Dot(outward, velocity));
        var start = OrbitMath.KeplerFromPositionAndVelocity(c.Air.Mu, pos, velocity, at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(c.Air.Mu, pos, outward * up + ahead * along, at);
        _burn = new NewtonSimpleMoveDB(orbit.Parent!, start, target, at);
        double seconds = OrbitMath.TsiolkovskyFuelUse(mass.MassTotal, thrust.ExhaustVelocity, dv) / thrust.FuelBurnRate;
        _entityCommanding.SetDataBlob(_burn);
        NewtonSimpleProcessor.ProcessEntity(_entityCommanding, at);
        ShipLogBook.Append(_entityCommanding, at, ShipLogKind.Action, label + ", " + Stringify.Velocity(dv) + ".");
        Wake(at.AddSeconds(Math.Clamp(seconds + 2, 2, 86400)));
        return false;
    }

    public override void Stop(DateTime at)
    {
        if (_entityCommanding == null)
            return;
        // A pass is flown out, without the burn that was to come.
        if (_entityCommanding.TryGetDataBlob<AerobrakeDB>(out var pass))
            pass.BurnMs = 0;
        if (_burn != null)
            NewtonSimpleProcessor.Abort(_entityCommanding, at);
    }

    void Wake(DateTime when)
    {
        _wakeAt = when;
        var pulses = _entityCommanding.Manager.ManagerSubpulses;
        if (when > pulses.StarSysDateTime)
            pulses.AddEntityInterupt(when, nameof(ActionQueueProcessor), _entityCommanding);
    }

    /// <summary>Passes flown over passes planned.</summary>
    public double? TryGetProgress() => IsFinished ? 1.0 : PlannedPasses > 0 ? Math.Min(1.0, (double)PassesFlown / (PlannedPasses + 1)) : null;

    internal override bool IsValidCommand(Game game)
        => CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding);

    public override EntityAction Clone() => new AerobrakeCampaignAction
    {
        UseActionLanes = UseActionLanes,
        ParentGoalId = ParentGoalId,
        RequestingFactionGuid = RequestingFactionGuid,
        EntityCommandingGuid = EntityCommandingGuid,
        _entityCommanding = _entityCommanding,
        CreatedDate = CreatedDate,
        ActionOnDate = ActionOnDate,
        BodyId = BodyId,
        Strategy = Strategy,
        PlannedPasses = PlannedPasses,
        ShareLimit = ShareLimit,
        BurnMs = BurnMs,
        ExitApoM = ExitApoM,
        ParkM = ParkM,
        _details = _details,
    };
}

using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Engine;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Movement
{
    public class WarpMoveAction : EntityAction
    {

        public override string Name
        {
            get
            {
                if(_targetEntity == null || _entityCommanding == null)
                    return "Warp Move";

                return "Warp Move to " + _targetEntity.GetName(_entityCommanding.FactionOwnerID);
            }
        }

        private string _details = "Warp Move";

        public override string Details
        {
            get
            {
                return _details;
            }
        }

        public override void UpdateDetailString()
        {
            if (_entityCommanding == null)
            {
                _details = "";
                return;
            }

            // Not started yet — charge wait lives here (Execute keeps retrying)
            if (Status == ActionStatus.Queued)
            {
                if (_entityCommanding.TryGetDataBlob<WarpAbilityDB>(out var warp) && _entityCommanding.TryGetDataBlob<EnergyGenAbilityDB>(out var power))
                {
                    double need = warp.BubbleCreationCost;
                    double have = power.EnergyStored[warp.EnergyType];
                    if (have < need)
                        _details = $"Charging batteries ({Stringify.Power(have)} / {Stringify.Power(need)})";
                }
                else 
                    _details =  "Waiting to start warp";
            }
            // In transit — processor owns motion; action only reports
            else if (_warpingDB != null && !_warpingDB.IsAtTarget)
            {
                _details = string.IsNullOrEmpty(_warpingDB.LimitLine) ? "Warping" : _warpingDB.LimitLine;
            }
            else
                _details =  "Arriving";
        }

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;

        [JsonProperty]
        public int TargetEntityGuid { get; set; }

        private Entity _targetEntity;


        [JsonIgnore]
        Entity _factionEntity;
        WarpMovingDB _warpingDB;


        internal override Entity EntityCommanding { get { return _entityCommanding; } }

        public override void Rehydrate(Game game)
        {
            base.Rehydrate(game);
            if (Status == ActionStatus.Failed)
                return;
            if (!game.GlobalManager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity))
            {
                Fail("The warp target is missing.");
                return;
            }
            if (Status != ActionStatus.Running)
                return;
            if (_entityCommanding != null && _entityCommanding.TryGetDataBlob<WarpMovingDB>(out var bubble))
                _warpingDB = bubble;
            else
                Fail("The warp bubble is missing.");
        }

        public DateTime TransitStartDateTime;
        public Vector3 EndpointRelitivePosition { get; set; }

        /// <summary>
        /// the orbit we want to be in at the target.
        /// </summary>
        public KeplerElements EndpointTargetOrbit;

        public static bool CreateCommand(
            Entity orderEntity,
            Entity targetEntity,
            DateTime transitStartDatetime,
            Vector3 endpointRelativePos = new Vector3())
        {
            var datetimeArrive = WarpMath.GetInterceptPosition(orderEntity, targetEntity, transitStartDatetime, endpointRelativePos);

            var cmd = new WarpMoveAction()
            {
                RequestingFactionGuid = orderEntity.FactionOwnerID,
                EntityCommandingGuid = orderEntity.Id,
                CreatedDate = orderEntity.Manager.ManagerSubpulses.StarSysDateTime,
                TargetEntityGuid = targetEntity.Id,
                EndpointRelitivePosition = endpointRelativePos,
                TransitStartDateTime = transitStartDatetime,
            };
            if (!targetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (positionDB.MoveType != PositionDB.MoveTypes.None)
            {
                if (!targetEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                if (!orderEntity.TryGetDataBlob<MassVolumeDB>(out var orderEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var sgp = GeneralMath.StandardGravitationalParameter(massVolumeDB.MassTotal + orderEntityMassVolumeDB.MassTotal);
                cmd.EndpointTargetOrbit = OrbitMath.KeplerCircularFromPosition(sgp, endpointRelativePos, datetimeArrive.Item2);;
            }
            return orderEntity.Manager.Game.OrderHandler.HandleOrder(cmd);
        }

        /// <summary>
        /// Warp transit only. No circularisation / insertion planning.
        /// Caller (MovePlanner) is responsible for any follow-on Newton action.
        /// </summary>
        public static WarpMoveAction CreateWarpOnly(
            Entity orderEntity,
            Entity targetEntity,
            DateTime transitStartDatetime,
            Vector3 endpointRelativePos = default)
        {
            if (!MoveTargeting.TryResolve(targetEntity, out targetEntity, out var resolveFailure))
                throw new InvalidOperationException($"Cannot plot a warp to {targetEntity.Id}: {resolveFailure}");

            var action = new WarpMoveAction
            {
                _entityCommanding = orderEntity,
                _targetEntity = targetEntity,
                RequestingFactionGuid = orderEntity.FactionOwnerID,
                EntityCommandingGuid = orderEntity.Id,
                CreatedDate = orderEntity.Manager.ManagerSubpulses.StarSysDateTime,
                TargetEntityGuid = targetEntity.Id,
                TransitStartDateTime = transitStartDatetime,
                ActionOnDate = transitStartDatetime,
                EndpointRelitivePosition = endpointRelativePos,
                // EndpointTargetOrbit left default — no circularisation planned by this action
            };
            action.UpdateDetailString();
            return action;
        }
        
        /// <summary>
        /// Creates a warp order with an attempted simplenewt circular orbit post warp.
        /// DOES NOT QUEUE THE COMMAND. Game.OrderHandler.HandleOrder(cmd) should be called
        ///
        /// This assumes the caller has already decided that warp is the right way to get there.
        /// MovePlanner is where that decision belongs — it resolves the target, checks the ship
        /// actually has a drive, and rejects targets we can't plot an intercept against.
        /// </summary>
        /// <param name="orderEntity"></param>
        /// <param name="targetEntity"></param>
        /// <param name="transitStartDatetime"></param>
        /// <returns></returns>
        [Obsolete("this still uses the circularise, we want to enqueue that seperately")]
        public static WarpMoveAction CreateCommandEZ(
            Entity orderEntity,
            Entity targetEntity,
            DateTime transitStartDatetime)
        {
            // Resolve colonies to their body and warping ships to their destination.
            // Idempotent, so it's harmless for callers that came via MovePlanner.
            if (!MoveTargeting.TryResolve(targetEntity, out targetEntity, out string resolveFailure))
                throw new InvalidOperationException($"Cannot plot a warp to {targetEntity.Id}: {resolveFailure}");

            (Vector3 pos, Vector3 vel) departureState;
            if(orderEntity.Manager.Game.Settings.UseRelativeVelocity)
            {
                departureState = MoveMath.GetRelativeFutureState(orderEntity, transitStartDatetime);
            }
            else
                departureState = MoveMath.GetAbsoluteState(orderEntity, transitStartDatetime);

            var cmd = new WarpMoveAction()
            {
                _entityCommanding = orderEntity,
                _targetEntity = targetEntity,
                RequestingFactionGuid = orderEntity.FactionOwnerID,
                EntityCommandingGuid = orderEntity.Id,
                CreatedDate = orderEntity.Manager.ManagerSubpulses.StarSysDateTime,
                TargetEntityGuid = targetEntity.Id,
                TransitStartDateTime = transitStartDatetime,

            };

            if (!targetEntity.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            switch (targetPositionDB.MoveType) //if the targetEntity's movetype is this:
            {
                case PositionDB.MoveTypes.None: //this means it's a grav anomaly, jump point
                {
                    break;
                }
                case PositionDB.MoveTypes.Orbit:
                {
                    var sgp = OrbitMath.SGP(targetEntity, orderEntity);
                    var lowOrbitPos = MovePlanner.PlannedWarpExitOffset(
                        orderEntity, targetEntity, departureState.vel);
                    (Vector3 pos, DateTime eti) targetIntercept  = WarpMath.GetInterceptPosition(orderEntity, targetEntity, transitStartDatetime, lowOrbitPos);
                    var lowOrbit = OrbitMath.KeplerCircularFromPosition(sgp, lowOrbitPos, targetIntercept.eti);
                    var lowOrbitState = OrbitMath.GetStateVectors3D(lowOrbit, targetIntercept.eti);
                    if (!targetEntity.TryGetDataBlob<OrbitDB>(out var targetEntityOrbitDb)) throw new KeyNotFoundException(nameof(OrbitDB));
                    Vector3 insertionVector = OrbitProcessor.GetOrbitalInsertionVector(departureState.vel, targetEntityOrbitDb, targetIntercept.eti);
                    var deltaV = insertionVector - lowOrbitState.velocity;

                    cmd.EndpointRelitivePosition = lowOrbitPos;
                    cmd.EndpointTargetOrbit = lowOrbit;
                    cmd.UpdateDetailString();
                    break;
                }
                case PositionDB.MoveTypes.NewtonSimple:
                case PositionDB.MoveTypes.NewtonComplex:
                    // A target under thrust has no closed-form future position, so WarpMath can't
                    // solve the intercept. MovePlanner rejects these before we get here; if we're
                    // reached anyway it's a bug in the caller, not a case to guess at.
                    throw new NotImplementedException(
                        $"No warp intercept solution against a {targetPositionDB.MoveType} target.");

                case PositionDB.MoveTypes.Warp:
                    // MoveTargeting.TryResolve chases warping targets to their destination, so a
                    // warping target should be impossible by this point.
                    throw new InvalidOperationException("Warp target was not resolved to its destination.");

                default:
                    throw new NotImplementedException();
            }

            //orderEntity.Manager.Game.OrderHandler.HandleOrder(cmd);


            return cmd;
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            {
                if (game.GlobalManager.TryGetGlobalEntityById(TargetEntityGuid, out _targetEntity))
                {
                    return true;
                }
            }
            return false;
        }

        internal override void Execute(DateTime atDateTime)
        {
            UpdateDetailString();
            if (Status != ActionStatus.Running)
            {
                // Should have been caught at plan time by MovePlanner, but an action can outlive
                // the components that made it possible (battle damage, refit).
                if (!_entityCommanding.TryGetDataBlob<WarpAbilityDB>(out var warpDB)
                    || warpDB.MaxSpeed <= 0
                    || !_entityCommanding.TryGetDataBlob<EnergyGenAbilityDB>(out var powerDB))
                {
                    Fail("No working warp drive");
                    return;
                }

                string eType = warpDB.EnergyType;
                if (string.IsNullOrEmpty(eType)
                    || !powerDB.EnergyStored.TryGetValue(eType, out double estored))
                {
                    Fail("not enough power to open a warp");
                    return;
                }

                double creationCost = warpDB.BubbleCreationCost;

                if (creationCost > estored)
                {
                    // A ship that is only short keeps waiting. One that can never
                    // store the cost, or has nothing generating that type, fails.
                    bool storeCanHold = powerDB.EnergyStoreMax.TryGetValue(eType, out double storeMax)
                        && storeMax + 1e-6 >= creationCost;
                    if (!storeCanHold || powerDB.TotalOutputMax <= 0)
                    {
                        Fail("not enough power to open a warp");
                        return;
                    }
                    Status = ActionStatus.Queued;
                    return;
                }
                
                ReaimExit(atDateTime);

                // Same gate TryStartWarp applies: the plant must hold a speed of at least
                // WarpMath.MinWarpSpeed_ms on this heading, or the order fails and says why.
                var cruise = WarpMath.PriceCruise(_entityCommanding, _targetEntity, atDateTime, EndpointRelitivePosition);
                if (!string.IsNullOrEmpty(cruise.refusal))
                {
                    Fail(cruise.refusal);
                    return;
                }

                _warpingDB = new WarpMovingDB(_entityCommanding, _targetEntity, EndpointRelitivePosition, EndpointTargetOrbit);

                // The blob reads the system clock, which lags the sub-step an agent wakes in. The exit was planned from the
                // heading at this instant, and in low orbit an older one drops the ship in on a path through the body.
                if (_entityCommanding.TryGetDataBlob<OrbitDB>(out var leaving))
                    _warpingDB.SavedNewtonionVector = leaving.InstantaneousOrbitalVelocityVector_m(atDateTime);

                //if we're already in a warp moving state,
                //then we should carry over the SavedNewtonionVector.
                //this will happen in the case of serveying grav anomalies.
                if (_entityCommanding.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB))
                {
                    _warpingDB.SavedNewtonionVector = warpMovingDB.SavedNewtonionVector;
                }

                EntityCommanding.SetDataBlob(_warpingDB);

                WarpMoveProcessor.TryStartWarp(EntityCommanding, _warpingDB, atDateTime);
                MarkRunning();
                UpdateDetailString();

                // CreateCommand / CreateCommandEZ used to circularise inside drop-in.
                // Queue a CirculariseAction so leftover r,v is read at exit, not predicted here.
                // CreateWarpOnly leaves SGP=0; MoveTo queues CirculariseAction itself.
                if (EndpointTargetOrbit.StandardGravParameter != 0)
                {
                    var circ = CirculariseAction.CreateCommand(_entityCommanding);
                    circ.ParentGoalId = ParentGoalId;
                    _entityCommanding.Manager.Game.OrderHandler.HandleOrder(circ);
                }
            }
        }

        

        /// <summary>
        /// A warp-only exit is planned against the ship's heading at <see cref="TransitStartDateTime"/>. When the bubble opens later
        /// (charging batteries), the ship has moved on round its orbit and the bubble keeps its new heading: turn the exit with it,
        /// so the ship drops in at the angle that was planned instead of on a path through the body.
        /// </summary>
        void ReaimExit(DateTime atDateTime)
        {
            if (EndpointTargetOrbit.StandardGravParameter != 0
                || TransitStartDateTime == default || atDateTime <= TransitStartDateTime
                || !(EndpointRelitivePosition.Length() > 0)
                || _entityCommanding.Manager?.Game.Settings.UseRelativeVelocity != true
                || !_entityCommanding.TryGetDataBlob<OrbitDB>(out var orbit)
                || orbit.Epoch > TransitStartDateTime)
                return;
            Vector3 then = orbit.InstantaneousOrbitalVelocityVector_m(TransitStartDateTime);
            Vector3 now = orbit.InstantaneousOrbitalVelocityVector_m(atDateTime);
            if (!(new Vector3(then.X, then.Y, 0).Length() >= 1) || !(new Vector3(now.X, now.Y, 0).Length() >= 1))
                return;
            double turn = Math.Atan2(now.Y, now.X) - Math.Atan2(then.Y, then.X);
            double c = Math.Cos(turn), s = Math.Sin(turn);
            var exit = EndpointRelitivePosition;
            EndpointRelitivePosition = new Vector3(exit.X * c - exit.Y * s, exit.X * s + exit.Y * c, exit.Z);
            TransitStartDateTime = atDateTime;
        }

        public override void Stop(DateTime at)
        {
            if (_entityCommanding == null)
                return;
            WarpMoveProcessor.Abort(_entityCommanding, at);
        }

        protected override void CheckProgress()
        {
            if (_warpingDB != null && _warpingDB.IsAtTarget)
                Succeed();
            // EndWarpMove removes the blob; a running warp with no blob has arrived.
            else if (IsRunning && _entityCommanding != null && !_entityCommanding.HasDataBlob<WarpMovingDB>())
                Succeed();
        }

        public override EntityAction Clone()
        {
            // A standing order copies the plot, not a live bubble.
            var copy = new WarpMoveAction
            {
                UseActionLanes = UseActionLanes,
                ParentGoalId = ParentGoalId,
                RequestingFactionGuid = RequestingFactionGuid,
                EntityCommandingGuid = EntityCommandingGuid,
                _entityCommanding = _entityCommanding,
                _targetEntity = _targetEntity,
                CreatedDate = CreatedDate,
                ActionOnDate = ActionOnDate,
                TargetEntityGuid = TargetEntityGuid,
                TransitStartDateTime = TransitStartDateTime,
                EndpointRelitivePosition = EndpointRelitivePosition,
                EndpointTargetOrbit = EndpointTargetOrbit,
            };
            if (_entityCommanding != null)
                copy.UpdateDetailString();
            return copy;
        }

        /// <summary>
        /// Battery charge before the bubble opens, then elapsed transit versus
        /// predicted exit (or distance covered if no exit time is stored).
        /// </summary>
        public double? TryGetProgress(DateTime now)
        {
            if (_warpingDB != null && _warpingDB.IsAtTarget)
                return 1.0;
            if (_warpingDB != null && _warpingDB.HasStarted)
            {
                if (_warpingDB.PredictedExitTime > _warpingDB.EntryDateTime)
                    return Pulsar4X.Api.OrderProgress.Elapsed(_warpingDB.EntryDateTime, now, _warpingDB.PredictedExitTime);
                var span = _warpingDB.ExitPointAbsolute - _warpingDB.EntryPointAbsolute;
                double total = span.Length();
                if (total > 0 && _entityCommanding != null
                    && _entityCommanding.TryGetDataBlob<PositionDB>(out var pos))
                {
                    double done = (pos.AbsolutePosition - _warpingDB.EntryPointAbsolute).Length();
                    return Pulsar4X.Api.OrderProgress.Fraction(done, total);
                }
                return null;
            }

            if (_entityCommanding != null
                && _entityCommanding.TryGetDataBlob<WarpAbilityDB>(out var warp)
                && _entityCommanding.TryGetDataBlob<EnergyGenAbilityDB>(out var power)
                && power.EnergyStored.TryGetValue(warp.EnergyType, out double have))
            {
                return Pulsar4X.Api.OrderProgress.Fraction(have, warp.BubbleCreationCost);
            }

            return null;
        }
    }
}

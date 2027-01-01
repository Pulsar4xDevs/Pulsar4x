using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.Extensions;
using Pulsar4X.Energy;
using Pulsar4X.Orbits;
using Pulsar4X.Galaxy;
using Pulsar4X.Events;
using Pulsar4X.Names;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{
    /// <summary>
    /// Translate move processor.
    ///
    ///
    /// Non Newtonion Movement/Translation
    /// Rules:
    /// (Eventualy)
    /// An entry point and an exit point for translation is defined.
    /// Ships newtonion velocity is stored at the translation entry point.
    /// Ship enters a non newtonion translation state
    /// in this state, the ship is unaffected by it's previous newtonion vector & gravity
    /// Acceleration is instant.
    /// Speed is shown relative to the parent star.
    /// Cannot change its direction or speed untill exit.**
    /// An exit should be able to be forced prematurly, but this should come at a cost.
    /// An exit should be able to be forced by outside (enemy) forces. *
    /// Possibly the cost should be handeled by having entering the translation state
    ///     be expensive, while the travel distance/speed is ralitivly cheap.
    ///
    /// On Exit, the saved newtonion vector is given back to the ship
    ///   if the exit point and velocity does not give the required orbit
    ///   then DeltaV (normal newtonion movement) will be expended to get to that orbit.
    ///
    /// Cost of translation TBD, either special fuel and/or energy requiring reactor fuel + capacitors/batteries
    /// Exit position accuracy should be a factor of tech and skill.
    /// Max Speed should be a factor of engine power and mass of the ship. (as it is currently)
    ///   Engine Power should be a factor of engine size/design etc and tech.
    /// Cost should be a factor of tech. (& maybe skill to a small degree?)
    ///
    /// *(todo think of gameplay mechanic, anti ftl missiles?
    ///   I feel that normal combat shouldn't take place within translation state,
    ///   but this could make combat difficult to code).
    ///
    ///
    /// I considered tying the non-newtonion speed vector to actual still space,
    /// but finding how fast the sun is actualy moving proved difficult,
    /// many websites just added speeds of galaxy + solarsystem together and ignored the relative vectors.
    /// one site I found sugested 368 ± 2 km/s
    /// this might not be terrible, however if we gave max speeds of that number,
    /// we'd be able to travel 368 km/s in one direction, and none in the oposite direction.
    /// so we'd need to give max speeds of more than that, and/or force homman transfers in one direction.
    /// could provide an interesting gameplay mechanic...
    ///
    /// **
    ///NB I've alowed ships to come to zero speed warp when serveying a jump point grav anomaly, since these are still in space.
    /// this may cause some problems we will have to see how it plays out.
    ///
    /// In-transit interpolation is a hotloop (regular position updates while warping).
    /// Arrival is an instance interrupt at <see cref="WarpMovingDB.PredictedExitTime"/> —
    /// same pattern as SOI enter/exit — so drop-in is not quantized to <see cref="RunFrequency"/>.
    /// </summary>
    public class WarpMoveProcessor : IInstanceProcessor, IHotloopProcessor
    {
        private static GameSettings _gameSettings;

        /// <summary>
        /// Test observation point for drop-in. Production does not subscribe.
        /// Fired once per <see cref="SetOrbitHereSimpleNewt"/> / NoNewt call.
        /// </summary>
        internal static Action<Entity, DateTime>? TestDropIn;

        public TimeSpan RunFrequency => TimeSpan.FromMinutes(5);

        public TimeSpan FirstRunOffset => TimeSpan.FromMinutes(0);

        public Type GetParameterType => typeof(WarpMovingDB);

        public void Init(Game game)
        {
            _gameSettings = game.Settings;
        }

        /// <summary>
        /// Arrival interrupt at <see cref="WarpMovingDB.PredictedExitTime"/>.
        /// Interpolate this tick first (covers the fractional second the hotloop
        /// truncated), then drop in even if overshoot missed by a FP residual.
        /// No-ops if the hotloop overshoot-fallback already ended the bubble.
        /// </summary>
        internal override void ProcessEntity(Entity entity, DateTime atDateTime)
        {
            if (!entity.TryGetDataBlob<WarpMovingDB>(out var db) || db.IsAtTarget)
                return;

            WarpMove(entity, db, atDateTime);

            if (!entity.TryGetDataBlob(out db) || db.IsAtTarget)
                return;

            if (db.HasStarted
                && db.PredictedExitTime != DateTime.MinValue
                && atDateTime >= db.PredictedExitTime)
            {
                FinishArrival(entity, db, atDateTime);
                return;
            }

            if (db.OwningEntity != null)
                MoveStateProcessor.ProcessForType(db, atDateTime);
        }

        /// <summary>
        /// Pin arrival to <paramref name="moveDB"/>.PredictedExitTime so ManagerSubPulse
        /// subdivides the pulse to that instant instead of the next 5-minute hotloop.
        /// </summary>
        internal static void ScheduleArrival(Entity entity, WarpMovingDB moveDB)
        {
            if (!moveDB.HasStarted)
                return;
            DateTime when = moveDB.PredictedExitTime;
            if (when > entity.Manager.ManagerSubpulses.NextSafeInterruptTime)
                entity.Manager.ManagerSubpulses.AddEntityInterupt(when, nameof(WarpMoveProcessor), entity);
        }

        /// <summary>
        /// Run the action queue at this exact instant. AddEntityInterupt(now) is not safe
        /// here: ProcessToNextInterupt has already Split() the instance queue, and it
        /// breaks when StarSysDateTime == _processToDateTime, so a same-time interrupt
        /// would wait until the next master pulse. Same "run now" pattern as HandleOrder.
        /// </summary>
        static void WakeActionQueue(Entity entity, DateTime atDateTime)
        {
            if (entity.Manager?.Game == null)
                return;
            entity.Manager.Game.ProcessorManager
                .GetInstanceProcessor(nameof(ActionQueueProcessor))
                .ProcessEntity(entity, atDateTime);
        }


        /// <summary>
        /// Efficent processes all entities in the system for the hotloop process. 
        /// </summary>
        /// <param name="manager"></param>
        /// <param name="deltaSeconds"></param>
        /// <returns></returns>
        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var datablobs = manager.GetAllDataBlobsOfType<WarpMovingDB>();
            DateTime todateTime = manager.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            foreach (var db in datablobs)
            {
                if (db.OwningEntity is null || db.IsAtTarget)
                    continue;
                WarpMove(db.OwningEntity, db, todateTime);
            }
            MoveStateProcessor.ProcessForType(datablobs, todateTime);
            return datablobs.Count;
        }



        /// <summary>
        /// Moves an entity while it's in a non newtonion translation state.
        /// </summary>
        /// <param name="entity">Entity.</param>
        /// <param name="deltaSeconds">Unused</param>
        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (!entity.TryGetDataBlob<WarpMovingDB>(out var db)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            DateTime toDateTime = entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            WarpMove(entity, db, toDateTime);
            MoveStateProcessor.ProcessForType(db, toDateTime);
        }

        /// <summary>
        /// Hotloop-style advance to an explicit datetime. Named apart from the instance
        /// <see cref="ProcessEntity(Entity, DateTime)"/> override (arrival interrupt).
        /// </summary>
        public static void ProcessToDate(Entity entity, DateTime toDateTime)
        {
            if (!entity.TryGetDataBlob<WarpMovingDB>(out var db) || db.IsAtTarget)
                return;
            WarpMove(entity, db, toDateTime);
            if (db.OwningEntity != null)
                MoveStateProcessor.ProcessForType(db, toDateTime);
        }

        public static void WarpMove(Entity entity, WarpMovingDB moveDB,  DateTime toDateTime)
        {
            if (moveDB.IsAtTarget)
                return;

            if (moveDB.HasStarted || TryStartWarp(entity, moveDB, toDateTime))
            {
                var currentVelocityMS = moveDB.CurrentNonNewtonionVectorMS;
                DateTime dateTimeFrom = moveDB.LastProcessDateTime;

                double deltaT = (toDateTime - dateTimeFrom).TotalSeconds;

                Vector3 targetPosMt = moveDB.ExitPointAbsolute;

                var newPositionMt = moveDB._position + (Vector2)currentVelocityMS * deltaT;

                double distanceToMove = ( moveDB._position - newPositionMt).Length();
                double distanceToTargetMt = (moveDB._position - (Vector2)targetPosMt).Length();

                if (distanceToTargetMt <= distanceToMove) // moving would overtake target, just go directly to target
                {
                    SnapBubbleToExit(moveDB);
                    // Hotloop ticks can overshoot PredictedExitTime; snap the bubble here but
                    // only drop in once the arrival interrupt is due. Otherwise the 5-minute
                    // hotloop and the instance interrupt both call EndWarpMove.
                    // The instance processor still FinishArrival if this tick undershoots
                    // by a FP residual.
                    if (ArrivalDue(moveDB, toDateTime))
                        FinishArrival(entity, moveDB, toDateTime);
                }
                else
                {
                    moveDB._position = newPositionMt;
                }


                moveDB.LastProcessDateTime = toDateTime;
            }
        }

        public static bool TryStartWarp(Entity entity, WarpMovingDB moveDB, DateTime toDateTime)
        {
            if (!entity.TryGetDataBlob<EnergyGenAbilityDB>(out var powerDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
            if (!entity.TryGetDataBlob<WarpAbilityDB>(out var warpDB)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            
            double estored = powerDB.EnergyStored[warpDB.EnergyType];
            bool canStart = false;
            var creationCost = warpDB.BubbleCreationCost;
            if (creationCost <= estored)
            {
                if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));

                // Intercept from the same inertial start the bubble will fly from.
                // GetInterceptPosition(entity, ...) uses GetAbsoluteFuturePosition, which
                // is the origin once OnSetToEntity has stripped OrbitDB.
                // Priced before anything changes: a refused bubble leaves the ship as it was.
                var cruise = WarpMath.PriceCruise(entity, moveDB.TargetEntity!, toDateTime, moveDB.ExitPointrelative);
                if (!string.IsNullOrEmpty(cruise.refusal))
                    return false;

                EnergyGenProcessor.EnergyGen(entity, toDateTime);

                // Check to make sure we don't set the position parent to itself
                if(positionDB.Parent != positionDB.Root)
                    positionDB.SetParent(positionDB.Root);

                Vector3 currentPositionMt = positionDB.AbsolutePosition;
                moveDB.ExitPointAbsolute = cruise.exit;
                moveDB.PredictedExitTime = cruise.exitTime;
                moveDB.EntryPointAbsolute = currentPositionMt;
                moveDB.EntryDateTime = toDateTime;
                moveDB.SustainDemandKW = cruise.demandKW;
                moveDB.ChargedSustain = true;
                moveDB.LimitLine = cruise.limitLine;

                moveDB._position = (Vector2)currentPositionMt;
                Vector3 targetPosMt = moveDB.ExitPointAbsolute;

                var warpDelta = targetPosMt - currentPositionMt;
                var currentVelocityMS = Vector3.Normalise(warpDelta) * cruise.speed;
                if (warpDelta.X * warpDelta.X + warpDelta.Y * warpDelta.Y > 0)
                {
                    moveDB.Heading_Radians = (float)Math.Atan2(warpDelta.Y, warpDelta.X);
                    Pulsar4X.Damage.ShipFacing.SetHeading(entity, warpDelta);
                }

                moveDB.CurrentNonNewtonionVectorMS = currentVelocityMS;
                moveDB.LastProcessDateTime = toDateTime;
                
                EnergyGenProcessor.EnergyGen(entity, toDateTime - TimeSpan.FromSeconds(1));
                powerDB.AddDemand(creationCost, toDateTime - TimeSpan.FromSeconds(1));
                EnergyGenProcessor.EnergyGenPulse(entity, toDateTime);
                powerDB.AddDemand(-creationCost, toDateTime);
                powerDB.AddDemand(cruise.demandKW, toDateTime);

                moveDB.HasStarted = true;
                canStart = true;
                ScheduleArrival(entity, moveDB);
            }

            return canStart;
        }


        static bool ArrivalDue(WarpMovingDB moveDB, DateTime atDateTime)
        {
            return moveDB.PredictedExitTime == DateTime.MinValue
                   || atDateTime >= moveDB.PredictedExitTime;
        }

        static void SnapBubbleToExit(WarpMovingDB moveDB)
        {
            moveDB._parentEnitity = moveDB.TargetEntity;
            moveDB._position = (Vector2)moveDB.ExitPointrelative;
        }

        /// <summary>
        /// Snap to the planned exit and drop in. Instance interrupt calls this when
        /// interpolation left a residual; hotloop calls it only after an overshoot
        /// that is already due.
        /// </summary>
        static void FinishArrival(Entity entity, WarpMovingDB moveDB, DateTime toDateTime)
        {
            if (moveDB.IsAtTarget)
                return;
            if (moveDB.TargetEntity == null)
                return;

            if (!entity.TryGetDataBlob<WarpAbilityDB>(out var warpDB)) throw new KeyNotFoundException(nameof(WarpAbilityDB));
            SnapBubbleToExit(moveDB);
            if (!moveDB.TargetEntity.TryGetDataBlob<PositionDB>(out var targetEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var destinationMoveType = targetEntityPositionDB.MoveType;
            moveDB.IsAtTarget = true;
            if (!entity.HasDataBlob<WarpMovingDB>())
                return;

            if (entity.TryGetDataBlob<EnergyGenAbilityDB>(out var powerDB)
                && !string.IsNullOrEmpty(warpDB.EnergyType)
                && powerDB.EnergyStored.ContainsKey(warpDB.EnergyType))
            {
                EnergyGenProcessor.EnergyGen(entity, toDateTime - TimeSpan.FromSeconds(1));
                powerDB.AddDemand(warpDB.BubbleCollapseCost, toDateTime - TimeSpan.FromSeconds(1));
                EnergyGenProcessor.EnergyGenPulse(entity, toDateTime);
                powerDB.AddDemand(-SustainToRemove(moveDB, warpDB), toDateTime);
                powerDB.AddDemand(-warpDB.BubbleCollapseCost, toDateTime);
            }

            bool wakeQueue = false;
            switch (destinationMoveType)
            {
                case PositionDB.MoveTypes.Orbit:
                {
                    entity.RemoveDataBlob<WarpMovingDB>();
                    if (_gameSettings.StrictNewtonion)
                        SetOrbitHereSimpleNewt(entity, moveDB, toDateTime);
                    else
                        SetOrbitHereNoNewt(entity, moveDB, toDateTime);
                    wakeQueue = true;
                    break;
                }
                case PositionDB.MoveTypes.Warp:
                {
                    if (!moveDB.TargetEntity.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                    var targetSpeed = warpMovingDB.CurrentNonNewtonionVectorMS;
                    var newspeed = Math.Min(targetSpeed.Length(), warpDB.MaxSpeed);
                    moveDB.CurrentNonNewtonionVectorMS = Vector3.Normalise(targetSpeed) * newspeed;
                    break;
                }
                // A jump point, grav anomaly, or a target that started thrusting has no orbit to
                // capture into. Park on it and let the next plan decide. Arrival must not throw.
                case PositionDB.MoveTypes.None:
                case PositionDB.MoveTypes.NewtonSimple:
                case PositionDB.MoveTypes.NewtonComplex:
                default:
                {
                    ParkOnTarget(entity, moveDB);
                    wakeQueue = true;
                    break;
                }
            }

            // Drop-in is already applied. Publish at this exact instant so a standing
            // WarpExited halt (or a one-shot on this warp) can PauseTime before the
            // queue is woken — the queue then yields and does not start a follower here.
            PublishWarpExited(entity, moveDB.TargetEntity, toDateTime);
            if (wakeQueue)
                WakeActionQueue(entity, toDateTime);
        }

        static void PublishWarpExited(Entity entity, Entity? target, DateTime atDateTime)
        {
            string name = entity.TryGetDataBlob<NameDB>(out var names)
                ? names.GetName(entity.FactionOwnerID)
                : "Ship";
            string message = target != null && target.TryGetDataBlob<NameDB>(out var targetNames)
                ? $"{name} arrived at {targetNames.GetName(entity.FactionOwnerID)}"
                : $"{name} exited warp";
            var ev = Event.Create(
                EventType.WarpExited,
                atDateTime,
                message,
                entity.FactionOwnerID,
                entity.Manager?.ManagerID,
                entity.Id);
            entity.Manager?.Game.Events.Publish(ev);
        }

        /// <summary>
        /// Leave warp sitting on the target at the planned exit offset.
        /// </summary>
        static void ParkOnTarget(Entity entity, WarpMovingDB moveDB)
        {
            if (!entity.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
            pos.SetParent(moveDB.TargetEntity);
            pos.RelativePosition = moveDB.ExitPointrelative;
            pos.MoveType = PositionDB.MoveTypes.None;
            pos.Velocity = Vector2.Zero;
            moveDB.CurrentNonNewtonionVectorMS = Vector3.Zero;
            moveDB.IsAtTarget = true;
            entity.RemoveDataBlob<WarpMovingDB>();
        }
    


        /// <summary>
        /// Sets a circular orbit without newtonion movement or fuel use.
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="positionDB"></param>
        /// <param name="moveDB"></param>
        /// <param name="atDateTime"></param>
        /// <exception cref="NullReferenceException"></exception>
        static void SetOrbitHereNoNewt(Entity entity, WarpMovingDB moveDB, DateTime atDateTime)
        {
            if(moveDB.TargetEntity == null) throw new NullReferenceException("moveDB.TargetEntity cannot be null");

            if (!entity.TryGetDataBlob<PositionDB>(out var moveStatedb)) throw new KeyNotFoundException(nameof(PositionDB));

            double targetSOI = moveDB.TargetEntity.GetSOI_m();

            Entity? targetEntity;

            // A sphere too small to hold an orbit (Phobos, Deimos) is never the drop-in parent.
            if (!moveDB.TargetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (positionDB.GetDistanceTo_m(moveStatedb) > targetSOI
                || !moveDB.TargetEntity.HasExteriorSoi())
            {
                if (!moveDB.TargetEntity.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                targetEntity = orbitDB.Parent; //TODO: it's concevable we could be in another SOI not the parent (ie we could be in a target's moon's SOI)
            }
            else
            {
                targetEntity = moveDB.TargetEntity;
            }

            if(targetEntity == null) throw new NullReferenceException("targetEntity cannot be null");

            TestDropIn?.Invoke(entity, atDateTime);

            //just chuck it in a circular orbit.
            OrbitDB newOrbit = OrbitDB.FromPosition(targetEntity, entity, atDateTime);
            entity.SetDataBlob(newOrbit);
            moveStatedb.SetParent(targetEntity);
            moveDB.IsAtTarget = true;

        }

        static void SetOrbitHereSimpleNewt(Entity entity, WarpMovingDB moveDB, DateTime atDateTime)
        {
            TestDropIn?.Invoke(entity, atDateTime);

            var (orbitalParent, leftover) = LeftoverKeplerAtExit(entity, moveDB, atDateTime);
            // FromKeplerElements takes the ship's mass, not the combined parent+ship
            // mass. Passing combined doubled SGP and made circular leftover look
            // like escape velocity to CirculariseAction.TryCompute.
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double myMass = massVolumeDB.MassTotal;
            entity.SetDataBlob(OrbitDB.FromKeplerElements(orbitalParent, myMass, leftover, atDateTime));
            OrbitProcessor.ProcessEntity(entity, atDateTime);
        }

        /// <summary>
        /// Leftover r,v around the SOI the exit is actually in. Used by drop-in and by
        /// WarpMoveAction when older orders enqueue a follow-on circularise.
        /// </summary>
        internal static (Entity parent, KeplerElements leftover) LeftoverKeplerAtExit(
            Entity entity, WarpMovingDB moveDB, DateTime atDateTime)
        {
            if (moveDB.TargetEntity == null)
                throw new NullReferenceException("moveDB.TargetEntity cannot be null");

            Vector3 exitAbs = moveDB.ExitPointAbsolute;
            Entity orbitalParent = moveDB.TargetEntity;
            while (true)
            {
                var candidateAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(orbitalParent, atDateTime);
                double candidateSoi = orbitalParent.GetSOI_m();
                // The star's sphere is infinite. A finite one counts only when it is a usable
                // frame; Deimos's 8 km sphere hands the drop-in to Mars, as Phobos's does.
                if ((exitAbs - candidateAbs).Length() < candidateSoi
                    && (!double.IsFinite(candidateSoi) || orbitalParent.HasExteriorSoi()))
                    break;
                var next = orbitalParent.GetSOIParentEntity();
                if (next == null || next == orbitalParent)
                    break;
                orbitalParent = next;
            }

            var parentAbs = (Vector3)MoveMath.GetAbsoluteFuturePosition(orbitalParent, atDateTime);
            var rParent = exitAbs - parentAbs;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var entityMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!orbitalParent.TryGetDataBlob<MassVolumeDB>(out var orbitalParentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double combinedMass = entityMassVolumeDB.MassTotal
                                  + orbitalParentMassVolumeDB.MassTotal;
            var leftover = OrbitMath.KeplerFromPositionAndVelocity(
                GeneralMath.StandardGravitationalParameter(combinedMass),
                rParent,
                moveDB.SavedNewtonionVector,
                atDateTime);
            return (orbitalParent, leftover);
        }

        /// <summary>
        /// Sets an orbit using full newtonion movement and fuel use.
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="positionDB"></param>
        /// <param name="moveDB"></param>
        /// <param name="atDateTime"></param>
        /// <exception cref="NullReferenceException"></exception>
        static void SetOrbitHereFullNewt(Entity entity, WarpMovingDB moveDB, DateTime atDateTime)
        {
            if(moveDB.TargetEntity == null) throw new NullReferenceException("moveDB.TargetEntity cannot be null");
            //propulsionDB.CurrentVectorMS = new Vector3(0, 0, 0);
            if (!entity.TryGetDataBlob<PositionDB>(out var moveStatedb)) throw new KeyNotFoundException(nameof(PositionDB));
            double targetSOI = moveDB.TargetEntity.GetSOI_m();

            Entity? targetEntity;

            // A sphere too small to hold an orbit (Phobos, Deimos) is never the drop-in parent.
            if (!moveDB.TargetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (positionDB.GetDistanceTo_m(moveStatedb) > targetSOI
                || !moveDB.TargetEntity.HasExteriorSoi())
            {
                if (!moveDB.TargetEntity.TryGetDataBlob<OrbitDB>(out var targetEntityOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                targetEntity = targetEntityOrbitDB.Parent; //TODO: it's concevable we could be in another SOI not the parent (ie we could be in a target's moon's SOI)
            }
            else
            {
                targetEntity = moveDB.TargetEntity;
            }

            if(targetEntity == null) throw new NullReferenceException("targetEntity cannot be null");
            if (!targetEntity.TryGetDataBlob<OrbitDB>(out var targetPlanetsOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            Vector3 insertionVector_m = OrbitProcessor.GetOrbitalInsertionVector(moveDB.SavedNewtonionVector, targetPlanetsOrbit, atDateTime);
            moveStatedb.SetParent(targetEntity);
            moveDB.IsAtTarget = true;

            OrbitDB newOrbit = OrbitDB.FromVelocity(targetEntity, entity, insertionVector_m, atDateTime);
            entity.SetDataBlob(newOrbit);

            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var burnRate = newtonThrustAbilityDB.FuelBurnRate;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var entityNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            var exhaustVelocity = entityNewtonThrustAbilityDB.ExhaustVelocity;
            if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var mass = massVolumeDB.MassTotal;

            /*
            if (moveDB.EndpointTargetExpendDeltaV.Length() != 0)
            {
                double fuelBurned = OrbitMath.TsiolkovskyFuelUse(mass, exhaustVelocity, moveDB.EndpointTargetExpendDeltaV.Length());
                double secondsBurn = fuelBurned / burnRate;
                var manuverNodeTime = entity.StarSysDateTime + TimeSpan.FromSeconds(secondsBurn * 0.5);

                NewtonThrustAction.CreateCommand(entity.FactionOwnerID, entity, manuverNodeTime, moveDB.EndpointTargetExpendDeltaV, secondsBurn);
            }
            else if (moveDB.AutoCirculariseAfterWarp)
            {
                var sgp = GeneralMath.StandardGravitationalParameter(mass + targetEntity.GetDataBlob<MassVolumeDB>().MassTotal);
                var pos = positionDB.RelativePosition;
                double curSpeed = insertionVector_m.Length();
                double circSpeed = OrbitalMath.InstantaneousOrbitalSpeed(sgp, pos.Length(), pos.Length());
                double speediff = circSpeed - curSpeed;
                Vector3 circularizationBurn = speediff * Vector3.Normalise(insertionVector_m);

                double fuelBurned = OrbitMath.TsiolkovskyFuelUse(mass, exhaustVelocity, circularizationBurn.Length());
                double secondsBurn = fuelBurned / burnRate;
                var manuverNodeTime = entity.StarSysDateTime + TimeSpan.FromSeconds(secondsBurn * 0.5);

                NewtonThrustAction.CreateCommand(entity.FactionOwnerID, entity, manuverNodeTime, circularizationBurn, secondsBurn);
            }
*/
        }

        /// <summary>
        /// Drop out of a bubble that is already up. The ship orbits whichever body
        /// currently contains it, at the saved newtonian. A true failure to build
        /// that orbit parks on the current parent.
        /// </summary>
        internal static void Abort(Entity entity, DateTime at)
        {
            if (!entity.TryGetDataBlob<WarpMovingDB>(out var moveDB))
                return;
            if (!moveDB.HasStarted || moveDB.IsAtTarget)
                return;

            // Read the bubble before an orbit blob removes WarpMovingDB.
            var here = new Vector3(moveDB._position.X, moveDB._position.Y, 0);
            var saved = moveDB.SavedNewtonionVector;
            PayCollapse(entity, at);
            moveDB.IsAtTarget = true;
            DropFromBubble(entity, here, saved, at);
        }

        /// <summary>
        /// Leaves <paramref name="entity"/> at <paramref name="here"/> with the velocity it took into the bubble, round whichever
        /// body holds that point: the ship whose bubble drops (<see cref="Abort"/>), or a hull its tug lost in warp.
        /// </summary>
        internal static void DropFromBubble(Entity entity, Vector3 here, Vector3 saved, DateTime at)
        {
            if (entity.Manager is not StarSystem)
            {
                ParkHere(entity);
                return;
            }

            var soi = CurrentSoi(entity, here);
            if (soi == null
                || !soi.TryGetDataBlob<PositionDB>(out var parentPos)
                || !soi.TryGetDataBlob<MassVolumeDB>(out var parentMass)
                || !entity.TryGetDataBlob<MassVolumeDB>(out var shipMass))
            {
                ParkHere(entity);
                return;
            }

            double myMass = shipMass.MassTotal;
            double sgp = GeneralMath.StandardGravitationalParameter(myMass + parentMass.MassTotal);
            var ke = OrbitMath.KeplerFromPositionAndVelocity(
                sgp, here - parentPos.AbsolutePosition, saved, at);
            if (!double.IsFinite(ke.SemiMajorAxis) || !double.IsFinite(ke.Eccentricity))
            {
                ParkHere(entity);
                return;
            }

            try
            {
                entity.SetDataBlob(OrbitDB.FromKeplerElements(soi, myMass, ke, at));
            }
            catch
            {
                ParkHere(entity);
                return;
            }

            OrbitProcessor.ProcessEntity(entity, at);
        }

        static void PayCollapse(Entity entity, DateTime at)
        {
            if (!entity.TryGetDataBlob<WarpAbilityDB>(out var warpDB)
                || !entity.TryGetDataBlob<EnergyGenAbilityDB>(out var powerDB)
                || string.IsNullOrEmpty(warpDB.EnergyType)
                || !powerDB.EnergyStored.ContainsKey(warpDB.EnergyType))
                return;

            EnergyGenProcessor.EnergyGen(entity, at - TimeSpan.FromSeconds(1));
            powerDB.AddDemand(warpDB.BubbleCollapseCost, at - TimeSpan.FromSeconds(1));
            EnergyGenProcessor.EnergyGenPulse(entity, at);
            if (!entity.TryGetDataBlob<WarpMovingDB>(out var bubble)) throw new KeyNotFoundException(nameof(WarpMovingDB));
            powerDB.AddDemand(-SustainToRemove(bubble, warpDB), at);
            powerDB.AddDemand(-warpDB.BubbleCollapseCost, at);
        }

        static double SustainToRemove(WarpMovingDB moveDB, WarpAbilityDB warpDB)
        {
            return moveDB != null && moveDB.ChargedSustain ? moveDB.SustainDemandKW : warpDB.BubbleSustainCost;
        }

        /// <summary>
        /// Smallest finite sphere of influence that contains <paramref name="here"/>.
        /// The star (infinite sphere) is only the fallback.
        /// </summary>
        static Entity? CurrentSoi(Entity ship, Vector3 here)
        {
            var orbits = ship.Manager.GetAllDataBlobsOfType<OrbitDB>();
            Entity? best = null;
            double bestRadius = double.PositiveInfinity;
            foreach (var orbit in orbits)
            {
                var body = orbit.OwningEntity;
                if (body == null || body == ship || !body.TryGetDataBlob<PositionDB>(out var pos))
                    continue;
                double soi = body.GetSOI_m();
                if (!double.IsFinite(soi) || soi <= 0 || soi >= bestRadius)
                    continue;
                if (!body.HasExteriorSoi())
                    continue;
                if ((here - pos.AbsolutePosition).Length() < soi)
                {
                    best = body;
                    bestRadius = soi;
                }
            }
            if (best != null)
                return best;

            if (ship.TryGetDataBlob<PositionDB>(out var shipPos))
            {
                var root = shipPos.Root;
                if (root != null && root != ship && root.IsValid)
                    return root;
            }

            foreach (var orbit in orbits)
            {
                var body = orbit.OwningEntity;
                if (body == null || body == ship)
                    continue;
                if (!double.IsFinite(body.GetSOI_m()))
                    return body;
            }
            return null;
        }

        static void ParkHere(Entity entity)
        {
            if (entity.HasDataBlob<OrbitDB>())
                entity.RemoveDataBlob<OrbitDB>();
            if (entity.TryGetDataBlob<PositionDB>(out var pos))
            {
                pos.MoveType = PositionDB.MoveTypes.None;
                pos.Velocity = Vector2.Zero;
            }
            if (entity.TryGetDataBlob<WarpMovingDB>(out var moveDB))
            {
                moveDB.IsAtTarget = true;
                moveDB.CurrentNonNewtonionVectorMS = Vector3.Zero;
                entity.RemoveDataBlob<WarpMovingDB>();
            }
        }


    }


}

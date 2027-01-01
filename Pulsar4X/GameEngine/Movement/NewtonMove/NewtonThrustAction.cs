using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Engine;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Movement
{

    public class NewtonThrustAction : EntityAction
    {
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;
        public override string Name { get {return _name;}}

        string _name = "Burn";

        public override string Details
        {
            get
            {
                return _details;
            }
        }
        string _details = "";

        Entity _factionEntity;
        internal override Entity EntityCommanding { get { return _entityCommanding; } }

        public override void Rehydrate(Game game)
        {
            base.Rehydrate(game);
            if (Status != ActionStatus.Running)
                return;
            if (_entityCommanding != null && _entityCommanding.TryGetDataBlob<NewtonMoveDB>(out var burn))
                _db = burn;
            else
                Fail("The burn is missing.");
        }

        public Vector3 OrbitrelativeDeltaV;
        //private Vector3 _parentRalitiveDeltaV;
        NewtonMoveDB _db;

        /// <summary>
        /// The center time of the maneuver burn. Publicly readable for editing support.
        /// </summary>
        public DateTime NodeDateTime => _vectorDateTime;
        DateTime _vectorDateTime;

        public List<(string item, double value)> DebugDetails = new List<(string, double)>();

        public static NewtonThrustAction CreateCommand(int faction, Entity orderEntity, DateTime manuverNodeTime, Vector3 expendDeltaV_m, double burnTime, string? name = null)
        {
            var cmd = new NewtonThrustAction()
            {
                RequestingFactionGuid = faction,
                EntityCommandingGuid = orderEntity.Id,
                CreatedDate = orderEntity.Manager.ManagerSubpulses.StarSysDateTime,
                OrbitrelativeDeltaV = expendDeltaV_m,
                _vectorDateTime = manuverNodeTime,
                ActionOnDate = manuverNodeTime - TimeSpan.FromSeconds(burnTime * 0.5),
                _name = name ?? GenerateName(expendDeltaV_m),
            };

            cmd.UpdateDetailString();
            return cmd;
        }

        /// <summary>
        /// Generates a descriptive name from the delta-v vector components.
        /// OrbitrelativeDeltaV: X = radial, Y = prograde, Z = normal.
        /// </summary>
        private static string GenerateName(Vector3 dv)
        {
            double dvMag = dv.Length();
            string dvStr = Stringify.Velocity(dvMag);

            // Build component breakdown
            var parts = new System.Collections.Generic.List<string>();
            if (Math.Abs(dv.Y) > 0.1)
                parts.Add((dv.Y > 0 ? "+" : "") + Stringify.Velocity(dv.Y) + " pro");
            if (Math.Abs(dv.X) > 0.1)
                parts.Add((dv.X > 0 ? "+" : "") + Stringify.Velocity(dv.X) + " rad");
            if (Math.Abs(dv.Z) > 0.1)
                parts.Add((dv.Z > 0 ? "+" : "") + Stringify.Velocity(dv.Z) + " nrm");

            if (parts.Count > 0)
                return "Burn " + dvStr + " Δv (" + string.Join(", ", parts) + ")";
            return "Burn " + dvStr + " Δv";
        }

        public static List<NewtonThrustAction> CreateCommands(CargoDefinitionsLibrary cargoLibrary, Entity ship, (Vector3 dv, double t)[] manuvers)
        {
            var commands = new List<NewtonThrustAction>();

            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDB))
                return commands;

            if (!ship.TryGetDataBlob<MassVolumeDB>(out var massDB))
                return commands;

            var burnRate = thrustDB.FuelBurnRate;
            var exhaustVelocity = thrustDB.ExhaustVelocity;
            if (thrustDB.ThrustInNewtons <= 0 || burnRate <= 0 || exhaustVelocity <= 0)
                return commands;
            var mass = massDB.MassTotal;
            var tnow = ship.StarSysDateTime;

            foreach (var manuver in manuvers)
            {
                var tmanuver = tnow + TimeSpan.FromSeconds(manuver.t);
                double fuelBurned = OrbitMath.TsiolkovskyFuelUse(mass, exhaustVelocity, manuver.dv.Length());
                double tburn = fuelBurned / burnRate;
                mass -= fuelBurned;

                var cmd = new NewtonThrustAction()
                {
                    RequestingFactionGuid = ship.FactionOwnerID,
                    EntityCommandingGuid = ship.Id,
                    CreatedDate = ship.Manager.ManagerSubpulses.StarSysDateTime,
                    OrbitrelativeDeltaV = manuver.dv,
                    _vectorDateTime = tmanuver,
                    ActionOnDate = tmanuver - TimeSpan.FromSeconds(tburn * 0.5),
                };

                cmd.UpdateDetailString();
                commands.Add(cmd);
            }

            return commands;
        }

        public static NewtonThrustAction? CreateCommand(CargoDefinitionsLibrary cargoLibrary, Entity ship, (Vector3 dv, double t) manuver)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDB))
                return null;

            if (!ship.TryGetDataBlob<MassVolumeDB>(out var massDB))
                return null;

            var burnRate = thrustDB.FuelBurnRate;
            var exhaustVelocity = thrustDB.ExhaustVelocity;
            if (thrustDB.ThrustInNewtons <= 0 || burnRate <= 0 || exhaustVelocity <= 0)
                return null;
            var mass = massDB.MassTotal;
            var tnow = ship.StarSysDateTime;

            var tmanuver = tnow + TimeSpan.FromSeconds(manuver.t);
            double fuelBurned = OrbitMath.TsiolkovskyFuelUse(mass, exhaustVelocity, manuver.dv.Length());
            double tburn = fuelBurned / burnRate;

            var cmd = new NewtonThrustAction()
            {
                RequestingFactionGuid = ship.FactionOwnerID,
                EntityCommandingGuid = ship.Id,
                CreatedDate = ship.Manager.ManagerSubpulses.StarSysDateTime,
                OrbitrelativeDeltaV = manuver.dv,
                _vectorDateTime = tmanuver,
                ActionOnDate = tmanuver - TimeSpan.FromSeconds(tburn * 0.5),
            };

            cmd.UpdateDetailString();
            return cmd;
        }

        public static NewtonThrustAction? CreateCommand(CargoDefinitionsLibrary cargoLibrary, Entity ship, Vector3 dv, DateTime tmanuver)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDB))
                return null;

            if (!ship.TryGetDataBlob<MassVolumeDB>(out var massDB))
                return null;

            var burnRate = thrustDB.FuelBurnRate;
            var exhaustVelocity = thrustDB.ExhaustVelocity;
            if (thrustDB.ThrustInNewtons <= 0 || burnRate <= 0 || exhaustVelocity <= 0)
                return null;
            var mass = massDB.MassTotal;

            double fuelBurned = OrbitMath.TsiolkovskyFuelUse(mass, exhaustVelocity, dv.Length());
            double tburn = fuelBurned / burnRate;

            var cmd = new NewtonThrustAction()
            {
                RequestingFactionGuid = ship.FactionOwnerID,
                EntityCommandingGuid = ship.Id,
                CreatedDate = ship.Manager.ManagerSubpulses.StarSysDateTime,
                OrbitrelativeDeltaV = dv,
                _entityCommanding = ship,
                _vectorDateTime = tmanuver,
                ActionOnDate = tmanuver - TimeSpan.FromSeconds(tburn * 0.5),
            };

            cmd.UpdateDetailString();
            return cmd;
        }

        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning && atDateTime >= ActionOnDate)
            {
                 if (!_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDB)
                     || thrustDB.ThrustInNewtons <= 0
                     || thrustDB.FuelBurnRate <= 0)
                 {
                     Fail("No working reaction drive.");
                     return;
                 }
                 var parent = _entityCommanding.GetSOIParentEntity();
                 if(parent == null) throw new NullReferenceException("parent cannot be null");
                 var currentVel = MoveMath.GetRelativeFutureVelocity(_entityCommanding, atDateTime);

                if (!_entityCommanding.GetSOIParentEntity().TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var parentMass = massVolumeDB.MassTotal;
                if (!_entityCommanding.TryGetDataBlob<MassVolumeDB>(out var entityCommandingMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var myMass = entityCommandingMassVolumeDB.MassTotal;
                var sgp = GeneralMath.StandardGravitationalParameter(myMass + parentMass);

                var futurePosition = (Vector3)MoveMath.GetRelativeFuturePosition(_entityCommanding, _vectorDateTime);
                var futureVector = MoveMath.GetRelativeFutureVelocity(_entityCommanding, _vectorDateTime);
                var pralitiveDV = OrbitalMath.ProgradeToStateVector(sgp, OrbitrelativeDeltaV, futurePosition, futureVector);




                _db = new NewtonMoveDB(parent, currentVel);
                _db.ActionOnDateTime = ActionOnDate;
                _db.ManuverDeltaV = pralitiveDV;
                _entityCommanding.SetDataBlob(_db);
                if (ActionOnDate <= atDateTime)
                    Pulsar4X.Damage.ShipFacing.SetHeading(_entityCommanding, pralitiveDV);

                UpdateDetailString();
                MarkRunning();
            }
        }

        public override void Stop(DateTime at)
        {
            if (_entityCommanding == null || _db == null || _db.SOIParent == null)
                return;
            var parent = _db.SOIParent;
            if (!_entityCommanding.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var pos = positionDB.RelativePosition;
            if (!_entityCommanding.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double myMass = massVolumeDB.MassTotal;
            if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double parentMass = parentMassVolumeDB.MassTotal;
            double sgp = GeneralMath.StandardGravitationalParameter(myMass + parentMass);
            var ke = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, _db.CurrentVector_ms, at);
            _entityCommanding.SetDataBlob(OrbitDB.FromKeplerElements(parent, myMass, ke, at));
        }

        public override void UpdateDetailString()
        {
            if(_entityCommanding != null && ActionOnDate > _entityCommanding.StarSysDateTime)
                _details = "Waiting " + (ActionOnDate - _entityCommanding.StarSysDateTime).ToString("d'd 'h'h 'm'm 's's'") + "\n"
                + "   to expend  " + Stringify.Velocity(OrbitrelativeDeltaV.Length()) + " Δv";
            else if(Status is ActionStatus.Running or ActionStatus.Succeeded)
                _details = "Expending " + Stringify.Velocity(_db.ManuverDeltaVLen) + " Δv";
        }

        protected override void CheckProgress()
        {
            if (IsRunning && _db.ManuverDeltaV.Length() == 0)
                Succeed();
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
                return true;
            else
                return false;
        }

        public override EntityAction Clone()
        {
            var copy = new NewtonThrustAction
            {
                UseActionLanes = UseActionLanes,
                ParentGoalId = ParentGoalId,
                RequestingFactionGuid = RequestingFactionGuid,
                EntityCommandingGuid = EntityCommandingGuid,
                _entityCommanding = _entityCommanding,
                CreatedDate = CreatedDate,
                ActionOnDate = ActionOnDate,
                OrbitrelativeDeltaV = OrbitrelativeDeltaV,
                _vectorDateTime = _vectorDateTime,
                _name = _name,
            };
            if (_entityCommanding != null)
                copy.UpdateDetailString();
            return copy;
        }
    }




    /// <summary>
    /// Terminal intercept: flies the entity into its target with all the propellant it has left. Every update it asks
    /// <see cref="InterceptRendezvousMath.TerminalBurn"/> for a burn that cancels the target's velocity across the line
    /// of sight (so the line of sight stops turning and the entity flies straight at the target) and keeps the range
    /// closing, using positions and velocities relative to the entity's SOI parent (the target's velocity from how its
    /// PositionDB moved between updates). The updates come faster as the time to intercept shrinks, and the last second
    /// coasts. The order ends when the target is gone, the propellant is spent, or the range opens again after closing
    /// (it went past); until then it counts as an order left, so a missile still steering is not cleaned up as past its
    /// target. The boost before it keeps its own budget (<c>MissileGuidanceDB.BoostDeltaV_ms</c>); this order may spend
    /// everything that is left. A solid booster (<see cref="NewtonThrustAbilityDB.CanThrottle"/> false) cannot coast or
    /// throttle once lit: the order only points its thrust, the steering it asks for plus the rest along the line of sight,
    /// and NewtonMove keeps it burning at full thrust until empty (along its last direction when the order asks for none).
    /// </summary>
    public class ThrustToTargetCmd : EntityAction
    {

        public override string Name => "Nav: Intercept/Collide with target";

        public override string Details
        {
            get
            {
                // _factionEntity is not saved, so a loaded order has none until it is checked again: name the target for the requesting faction.
                string targetName = _targetEntity != null && _targetEntity.IsValid && _targetEntity.TryGetDataBlob<NameDB>(out var targetNameDB)
                    ? targetNameDB.GetName(RequestingFactionGuid)
                    : "no target";
                double dvLeft = _newtonAbilityDB?.DeltaV ?? 0;
                return "Attempting intercept on + " + targetName + ", with " + Stringify.Velocity(dvLeft) + "Δv remaining.";
            }
        }

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;

        /// <summary>Below this much Δv left the entity is out of propellant and the order ends, m/s.</summary>
        public const double MinDeltaV_ms = 0.1;
        /// <summary>
        /// The closing speed the burn holds at least, as a fraction of the Δv the entity had when the order started. A
        /// missile that goes Terminal straight off the launcher still closes about as fast as its boost would have made it.
        /// </summary>
        public const double MinClosingFraction = 0.5;
        /// <summary>Longest and shortest time between steering updates, s. Between them: a quarter of the time to intercept.</summary>
        public const double MaxUpdateInterval_s = 5;
        public const double MinUpdateInterval_s = 1;

        Entity _factionEntity;
        internal override Entity EntityCommanding { get { return _entityCommanding; } }

        [JsonProperty]
        private Entity _targetEntity;
        NewtonMoveDB _newtonMovedb;
        NewtonThrustAbilityDB _newtonAbilityDB;
        [JsonProperty]
        private double _startDV;
        [JsonProperty]
        private DateTime _nextUpdate;
        /// <summary>The range has been closing at some update.</summary>
        [JsonProperty]
        private bool _hasClosed;
        /// <summary>The range opened again after closing: the entity went past its target.</summary>
        [JsonProperty]
        private bool _passedTarget;
        [JsonProperty]
        private bool _hasTargetSample;
        [JsonProperty]
        private int _targetSampleFrameId;
        [JsonProperty]
        private DateTime _targetSampleTime;
        /// <summary>The target's position relative to our SOI parent at <see cref="_targetSampleTime"/>.</summary>
        [JsonProperty]
        private Vector3 _targetSamplePosition;

        /// <summary>The time to intercept at the last steering update, s. Infinity when the range was not closing.</summary>
        public double TimeToIntercept_s { get; private set; } = double.PositiveInfinity;

        public override void Rehydrate(Game game)
        {
            base.Rehydrate(game);
            AttachThrustBurn();
        }

        void AttachThrustBurn()
        {
            if (Status == ActionStatus.Failed)
                return;
            if (Status != ActionStatus.Running)
                return;
            if (_entityCommanding == null
                || !_entityCommanding.TryGetDataBlob<NewtonMoveDB>(out _newtonMovedb)
                || !_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out _newtonAbilityDB))
                Fail("The burn is missing.");
        }

        public static ThrustToTargetCmd CreateCommand(int factionId, Entity orderEntity, DateTime actionDateTime, Entity targetEntity)
        {
            var cmd = new ThrustToTargetCmd()
            {
                RequestingFactionGuid = factionId,
                EntityCommandingGuid = orderEntity.Id,
                CreatedDate = orderEntity.StarSysDateTime,
                _targetEntity = targetEntity,
                ActionOnDate = actionDateTime,
            };

            return cmd;
        }

        internal override void Execute(DateTime atDateTime)
        {
            if(atDateTime < ActionOnDate)
                return;

            if (!IsRunning)
            {
                MarkRunning();
                if (!_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                _newtonAbilityDB = newtonThrustAbilityDB;
                _startDV = _newtonAbilityDB.DeltaV;
                var soiParentEntity = _entityCommanding.GetSOIParentEntity();
                var currentVel = MoveMath.GetRelativeFutureVelocity(_entityCommanding, atDateTime);
                if (_entityCommanding.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB))
                {
                    _newtonMovedb = newtonMoveDB;
                }
                else
                {
                    _newtonMovedb = new NewtonMoveDB(soiParentEntity!, currentVel);
                }

                _entityCommanding.SetDataBlob(_newtonMovedb);
                _nextUpdate = atDateTime;
            }

            if (_newtonAbilityDB.ThrustInNewtons <= 0 || _newtonAbilityDB.FuelBurnRate <= 0)
            {
                _newtonMovedb.ManuverDeltaV = Vector3.Zero;
                Fail("No working reaction drive.");
                return;
            }
            if (_passedTarget || _targetEntity == null || !_targetEntity.IsValid || _newtonAbilityDB.DeltaV <= MinDeltaV_ms)
            {
                _newtonMovedb.ManuverDeltaV = Vector3.Zero;
                return;
            }

            // Another pass over the queue between updates keeps the burn it has.
            if (atDateTime < _nextUpdate)
                return;

            // Missile guidance gives this order from inside its hotloop pass, and the 10-minute action queue pass can
            // reach an update too. There the target's PositionDB can still be a second old (the 1 s combat orbit pass
            // has not run yet), which read as a doubled target velocity. Steer from the instance pass of this second.
            var pulses = _entityCommanding.Manager.ManagerSubpulses;
            if (pulses.HotloopsRunning)
            {
                pulses.AddEntityInterupt(atDateTime, nameof(ActionQueueProcessor), _entityCommanding);
                return;
            }

            // Everything relative to our SOI parent: our NewtonMoveDB velocity is already in that frame. Positions are the
            // PositionDBs, which the fuze checks against. The target's velocity is how its PositionDB moved since the last
            // update: a ship on an OrbitDB out of combat has its PositionDB moved only every 5 minutes, so its Kepler
            // velocity is not how it moves on the map, and steering by it threw the missile hundreds of m/s off. A target
            // in combat (OrbitUpdateCombatDB) moves every second, and the samples give its orbital velocity.
            Entity frame = _newtonMovedb.SOIParent;
            if (!frame.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 framePosition = positionDB.AbsolutePosition;
            if (!_entityCommanding.TryGetDataBlob<PositionDB>(out var entityCommandingPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 ourPosition = entityCommandingPositionDB.AbsolutePosition - framePosition;
            // A missile steers on its estimate of the target (MissileGuidanceDB.AimPosition), not on where it really is.
            Vector3 targetAbsolute = _entityCommanding.TryGetDataBlob<Pulsar4X.Weapons.MissileGuidanceDB>(out var guidance)
                ? guidance.AimPosition(_entityCommanding, _targetEntity, atDateTime)
                : (_targetEntity.TryGetDataBlob<PositionDB>(out var targetEntityPositionDB) ? targetEntityPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition;
            Vector3 targetPosition = targetAbsolute - framePosition;

            double sampleAge = (atDateTime - _targetSampleTime).TotalSeconds;
            bool haveSample = _hasTargetSample && _targetSampleFrameId == frame.Id && sampleAge > 0;
            Vector3 targetVelocity = haveSample ? (targetPosition - _targetSamplePosition) / sampleAge : Vector3.Zero;
            _hasTargetSample = true;
            _targetSampleFrameId = frame.Id;
            _targetSampleTime = atDateTime;
            _targetSamplePosition = targetPosition;
            if (!haveSample)
            {
                // No target velocity yet: keep the burn already flown (the launch boost) one more second.
                _nextUpdate = atDateTime + TimeSpan.FromSeconds(MinUpdateInterval_s);
                _entityCommanding.Manager.ManagerSubpulses.AddEntityInterupt(_nextUpdate, nameof(ActionQueueProcessor), _entityCommanding);
                return;
            }

            if (!_entityCommanding.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double mass = massVolumeDB.MassTotal;
            double thrust = _newtonAbilityDB.ThrustInNewtons > 0
                ? _newtonAbilityDB.ThrustInNewtons
                : _newtonAbilityDB.ExhaustVelocity * _newtonAbilityDB.FuelBurnRate;
            if (_newtonAbilityDB.PowerDraw_kW > 0)
                thrust *= NewtonionMovementProcessor.PowerThrottle(_entityCommanding);
            double maxAccel = mass > 0 ? thrust / mass : 0;

            Vector3 relativePosition = targetPosition - ourPosition;
            Vector3 relativeVelocity = targetVelocity - _newtonMovedb.CurrentVector_ms;
            double closing = InterceptRendezvousMath.ClosingSpeed(relativePosition, relativeVelocity);
            if (closing > 0)
            {
                _hasClosed = true;
            }
            else if (_hasClosed)
            {
                // Past the closest approach: a miss. No turning back: a burn now would bend the line the fuze checks
                // between position samples, and the order ends so the missile can be cleaned up.
                _passedTarget = true;
                _newtonMovedb.ManuverDeltaV = Vector3.Zero;
                return;
            }

            double timeToGo = InterceptRendezvousMath.TimeToIntercept(relativePosition.Length(), closing);
            double interval = Math.Clamp(Math.Ceiling(timeToGo / 4), MinUpdateInterval_s, MaxUpdateInterval_s);
            if (timeToGo < MinUpdateInterval_s)
            {
                // The last second coasts: a burn started now mostly lands after the pass and bends the line the fuze checks.
                _newtonMovedb.ManuverDeltaV = Vector3.Zero;
                TimeToIntercept_s = timeToGo;
                _nextUpdate = atDateTime + TimeSpan.FromSeconds(interval);
                _entityCommanding.Manager.ManagerSubpulses.AddEntityInterupt(_nextUpdate, nameof(ActionQueueProcessor), _entityCommanding);
                return;
            }

            var burn = InterceptRendezvousMath.TerminalBurn(ourPosition, _newtonMovedb.CurrentVector_ms, targetPosition, targetVelocity,
                maxAccel, _newtonAbilityDB.DeltaV, _startDV * MinClosingFraction, interval);

            Vector3 steer = burn.DeltaV;
            if (!_newtonAbilityDB.CanThrottle)
            {
                // A solid booster burns at full thrust whatever it is asked for (NewtonMove holds it there). It flies the
                // correction asked for and puts the thrust left over along the line of sight, so it does not overshoot.
                double full = maxAccel * interval;
                double asked = steer.Length();
                if (full > asked && relativePosition.Length() > 0)
                    steer += Vector3.Normalise(relativePosition) * Math.Sqrt(full * full - asked * asked);
            }
            _newtonMovedb.ManuverDeltaV = steer;
            Pulsar4X.Damage.ShipFacing.SetHeading(_entityCommanding, steer);
            TimeToIntercept_s = burn.TimeToIntercept_s;

            _nextUpdate = atDateTime + TimeSpan.FromSeconds(interval);
            _entityCommanding.Manager.ManagerSubpulses.AddEntityInterupt(_nextUpdate, nameof(ActionQueueProcessor), _entityCommanding);
        }

        protected override void CheckProgress()
        {
            if (IsRunning
                && (_passedTarget || _targetEntity == null || !_targetEntity.IsValid || _newtonAbilityDB.DeltaV <= MinDeltaV_ms))
                Succeed();
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
                return true;
            else
                return false;
        }

        public override EntityAction Clone()
        {
            return new ThrustToTargetCmd
            {
                UseActionLanes = UseActionLanes,
                ParentGoalId = ParentGoalId,
                RequestingFactionGuid = RequestingFactionGuid,
                EntityCommandingGuid = EntityCommandingGuid,
                _entityCommanding = _entityCommanding,
                _targetEntity = _targetEntity,
                CreatedDate = CreatedDate,
                ActionOnDate = ActionOnDate,
            };
        }
    }



    /// <summary>
    /// This was an alternate attempt to intecept by aplying thrust 90 degrees to the current direction of travel...
    /// or something. never fully completed. Delete?
    /// </summary>
    public class Thrust90ToTargetCmd : EntityAction
    {
        public override string Name => "Nav: Intercept/Collide with target";

        public override string Details
        {
            get
            {
                // _factionEntity is not saved, so a loaded order has none until it is checked again: name the target for the requesting faction.
                string targetName = _targetEntity != null && _targetEntity.IsValid && _targetEntity.TryGetDataBlob<NameDB>(out var targetNameDB)
                    ? targetNameDB.GetName(RequestingFactionGuid)
                    : "no target";
                double dvLeft = _newtonAbilityDB?.DeltaV ?? 0;
                return "Attempting intercept on + " + targetName + ", with " + Stringify.Velocity(dvLeft) + "Δv remaining.";
            }
        }

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
        public override bool IsBlocking => true;

        Entity _factionEntity;
        // private OrdnanceDesign _missileDesign;
        internal override Entity EntityCommanding { get { return _entityCommanding; } }

        [JsonProperty]
        private Entity _targetEntity;
        NewtonMoveDB _newtonMovedb;
        NewtonThrustAbilityDB _newtonAbilityDB;
        [JsonProperty]
        private double _startDV;
        // private double _startBurnTime;
        [JsonProperty]
        private double _fuelBurnRate;
        [JsonProperty]
        private double _totalFuel;
        [JsonProperty]
        private double _soiParentMass;

        public override void Rehydrate(Game game)
        {
            base.Rehydrate(game);
            if (Status == ActionStatus.Failed || Status != ActionStatus.Running)
                return;
            if (_entityCommanding == null
                || !_entityCommanding.TryGetDataBlob<NewtonMoveDB>(out _newtonMovedb)
                || !_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out _newtonAbilityDB))
                Fail("The burn is missing.");
        }

        public static Thrust90ToTargetCmd CreateCommand(int faction, Entity orderEntity, DateTime actionDateTime, Entity targetEntity)
        {
            var cmd = new Thrust90ToTargetCmd()
            {
                RequestingFactionGuid = faction,
                EntityCommandingGuid = orderEntity.Id,
                CreatedDate = orderEntity.StarSysDateTime,
                _targetEntity = targetEntity,
                ActionOnDate = actionDateTime,
            };

            return cmd;
        }

        internal override void Execute(DateTime atDateTime)
        {
            if(atDateTime < ActionOnDate)
                return;
            if (!IsRunning)
            {
                MarkRunning();
                if (!_entityCommanding.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                _newtonAbilityDB = newtonThrustAbilityDB;
                _startDV = _newtonAbilityDB.DeltaV;
                _fuelBurnRate = _newtonAbilityDB.FuelBurnRate;
                _totalFuel = _newtonAbilityDB.TotalFuel_kg;
                var soiParentEntity = _entityCommanding.GetSOIParentEntity();
                if (!soiParentEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                _soiParentMass = massVolumeDB.MassDry;
                var currentVel = MoveMath.GetRelativeFutureVelocity(_entityCommanding, atDateTime);
                if(_entityCommanding.HasDataBlob<OrbitDB>())
                _entityCommanding.RemoveDataBlob<OrbitDB>();
                if(_entityCommanding.HasDataBlob<OrbitUpdateOftenDB>())
                _entityCommanding.RemoveDataBlob<OrbitUpdateOftenDB>();
                if (_entityCommanding.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB))
                {
                    _newtonMovedb = newtonMoveDB;
                }
                else
                {
                    _newtonMovedb = new NewtonMoveDB(soiParentEntity, currentVel);
                }

                _entityCommanding.SetDataBlob(_newtonMovedb);
            }
            var halfDV = _startDV * 0.5; //lets burn half the dv getting into a good intercept.
            var dvUsed = _startDV - _newtonAbilityDB.DeltaV;
            var dvToUse = halfDV - dvUsed;
            if(dvToUse > 0)
            {
                (Vector3 pos, Vector3 Velocity) curOurRalState = MoveMath.GetRelativeState(_entityCommanding);
                (Vector3 pos, Vector3 Velocity) curTgtRalState = MoveMath.GetRelativeState(_targetEntity);
                var dvRemaining = _newtonAbilityDB.DeltaV;


                if (!_entityCommanding.TryGetDataBlob<MassVolumeDB>(out var entityCommandingMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var myMass = entityCommandingMassVolumeDB.MassTotal;
                var sgp = GeneralMath.StandardGravitationalParameter(myMass + _soiParentMass);

                var vectorToTgtFromPrograde = OrbitMath.StateToProgradeVector(
                    sgp,
                    curTgtRalState.pos,
                    curOurRalState.pos,
                    curOurRalState.Velocity);


                var vttnorm = Vector3.Normalise(vectorToTgtFromPrograde);


            }
            else
            {
                _newtonMovedb.ManuverDeltaV = new Vector3();
            }

        }

        Vector3 ManuverVector(
            double dvToUse,
            double burnTime,
            (Vector3 Position, Vector3 Velocity) ourState,
            (Vector3 Position, Vector3 Velocity) tgtState,
            DateTime atDateTime )
        {
            var distanceToTgt = (ourState.Position - tgtState.Position).Length();
            var tgtBearing = tgtState.Position - ourState.Position;
            var timeToIntecept = TimeToTarget(dvToUse, burnTime, distanceToTgt, ourState.Velocity, tgtState.Velocity);
            double newttt = 0;
            int itterations = 0;
            var oldttt = timeToIntecept;
            while (Math.Abs(newttt - oldttt) > 1) //itterate till we get a solution that's less than a second difference from last.
            {
                oldttt = newttt;

                TimeSpan timespanToIntercept = TimeSpan.MaxValue;
                if (timeToIntecept * 10000000 <= long.MaxValue)
                {
                    timespanToIntercept = TimeSpan.FromSeconds(timeToIntecept);
                }
                DateTime futureDate = atDateTime + timespanToIntercept;
                var futurePosition = (Vector3)MoveMath.GetRelativeFuturePosition(_targetEntity, futureDate);

                tgtBearing = futurePosition - ourState.Position;
                distanceToTgt = (tgtBearing).Length();

                newttt = TimeToTarget(dvToUse, burnTime, distanceToTgt, ourState.Velocity, tgtState.Velocity);
                itterations++;

            }

            var vectorToTgt = Vector3.Normalise(tgtBearing);
            var deltaVVector = vectorToTgt * dvToUse;

            /*

            var myMass = _newtonAbilityDB.DryMass_kg + _newtonAbilityDB.TotalFuel_kg;
            var sgp = OrbitMath.CalculateStandardGravityParameterInM3S2(myMass, _soiParentMass);

            var manuverVector = OrbitMath.StateToProgradeVector(
                sgp,
                deltaVVector,
                ourState.RelativePosition,
                ourState.Velocity);
            */
            //So now I'm thrusting in the direction of the target's future position,
            //not thrusting in a direction that'll get me to that position.
            return vectorToTgt * dvToUse;//manuverVector;
        }


        double TimeToTarget(double dvToUse, double burnTime, double distanceToTgt, Vector3 ourVelocity, Vector3 targetVelocity)
        {

            double acceleration = dvToUse / burnTime;
            //not fully accurate since we're not calculating for jerk.
            var distanceWhileAcclerating = 1.5 * acceleration * burnTime * burnTime;
            double timeToTarget;
            if(distanceWhileAcclerating >  distanceToTgt)
            {
                distanceWhileAcclerating = distanceToTgt;
                timeToTarget = Math.Sqrt(distanceToTgt / (1.5 * acceleration));
            }
            else
            {
                Vector3 leadToTgt = targetVelocity - ourVelocity;
                var closingSpeed = leadToTgt.Length() + dvToUse;
                var timeAtFullVelocity = ((distanceToTgt - distanceWhileAcclerating) / closingSpeed);
                timeToTarget = timeAtFullVelocity + burnTime ;
            }

            return timeToTarget;
        }

        protected override void CheckProgress()
        {
            if (IsRunning && _newtonMovedb.ManuverDeltaV.Length() <= 0)
                Succeed();
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
                return true;
            else
                return false;
        }

        public override EntityAction Clone()
        {
            return new Thrust90ToTargetCmd
            {
                UseActionLanes = UseActionLanes,
                ParentGoalId = ParentGoalId,
                RequestingFactionGuid = RequestingFactionGuid,
                EntityCommandingGuid = EntityCommandingGuid,
                _entityCommanding = _entityCommanding,
                _targetEntity = _targetEntity,
                CreatedDate = CreatedDate,
                ActionOnDate = ActionOnDate,
            };
        }
    }

}
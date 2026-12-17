using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Datablobs;
using Pulsar4X.Components;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
using Pulsar4X.Engine.Orders;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Sets a ship's point defence settings: mount mode, targeting priority, interceptor doctrine and interceptors per
    /// incoming missile. Gives the ship a <see cref="PointDefenceDB"/> when it has none (a ship that only has launchers).
    /// </summary>
    public class SetPointDefenceSettingsOrder : EntityAction
    {
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;
        public override bool IsBlocking => false;
        public override string Name => "Point Defence Settings";
        public override string Details => $"{Mode}, {Priority}, interceptors {Doctrine} x{ShotsPerIncoming}";

        [JsonIgnore]
        Entity _factionEntity;

        internal override Entity EntityCommanding { get { return _entityCommanding; } }

        [JsonProperty] public PointDefenceMode Mode;
        [JsonProperty] public TargetingPriority Priority;
        [JsonProperty] public InterceptorDoctrine Doctrine;
        [JsonProperty] public int ShotsPerIncoming;

        public static bool CreateCommand(Game game, int factionId, int shipEntityId, PointDefenceMode mode, TargetingPriority priority,
            InterceptorDoctrine doctrine, int shotsPerIncoming)
        {
            var cmd = new SetPointDefenceSettingsOrder()
            {
                RequestingFactionGuid = factionId,
                EntityCommandingGuid = shipEntityId,
                CreatedDate = game.TimePulse.GameGlobalDateTime,
                Mode = mode,
                Priority = priority,
                Doctrine = doctrine,
                ShotsPerIncoming = shotsPerIncoming,
                UseActionLanes = false,
            };
            return game.OrderHandler.HandleOrder(cmd);
        }

        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning)
            {
                if (!_entityCommanding.TryGetDataBlob<PointDefenceDB>(out var db))
                {
                    db = new PointDefenceDB();
                    _entityCommanding.SetDataBlob(db);
                }
                db.Mode = Mode;
                db.Priority = Priority;
                db.Doctrine = Doctrine;
                db.ShotsPerIncoming = Math.Clamp(ShotsPerIncoming, 1, PointDefenceDB.MaxShotsPerIncoming);
                IsRunning = true;
            }
        }

        internal override bool IsFinished()
        {
            _isFinished = IsRunning;
            return _isFinished;
        }

        internal override bool IsValidCommand(Game game)
        {
            return Enum.IsDefined(Mode) && Enum.IsDefined(Priority) && Enum.IsDefined(Doctrine)
                && CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding)
                && _entityCommanding.HasDataBlob<ComponentInstancesDB>();
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }
    }

    public class SetWeaponsFireControlOrder : EntityAction
    {
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

        public override bool IsBlocking => false;
        public override string Name => "Fire Control Set Weapons";
        public override string Details => "";

        [JsonIgnore]
        Entity _factionEntity;

        internal override Entity EntityCommanding { get { return _entityCommanding; } }



        [JsonProperty]
        public string FireControlGuid;
        [JsonIgnore]
        private ComponentInstance _fireControlComponent;

        public List<string> WeaponsAssigned = new List<string>();
        private List<WeaponState> _weaponsAssigned = new List<WeaponState>();


        public static bool CreateCommand(Game game, DateTime starSysDate, int factionGuid, int orderEntity, string fireControlGuid, List<string> weaponsAssigned)
        {
            var cmd = new SetWeaponsFireControlOrder()
            {
                RequestingFactionGuid = factionGuid,
                EntityCommandingGuid = orderEntity,
                CreatedDate = starSysDate,
                FireControlGuid = fireControlGuid,
                WeaponsAssigned = weaponsAssigned,
                UseActionLanes = false
            };
            return game.OrderHandler.HandleOrder(cmd);
        }



        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning)
            {
                var fcState = _fireControlComponent.GetAbilityState<FireControlAbilityState>();

                fcState.SetChildren(_weaponsAssigned.ToArray());
                Pulsar4X.Energy.LaserEngagement.EngagementChanged(_entityCommanding);
                IsRunning = true;
            }
        }

        internal override bool IsFinished()
        {
            if (IsRunning)
                _isFinished = true;
            else
                _isFinished = false;
            return _isFinished;
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            {
                var instancesdb = _entityCommanding.GetDataBlob<ComponentInstancesDB>();

                if (instancesdb.AllComponents.TryGetValue(FireControlGuid, out var fc))
                {
                    if (fc.HasAblity<FireControlAbilityState>())
                    {
                        _fireControlComponent = fc;

                        if (instancesdb.TryGetComponentStates<WeaponState>(out var wpns))
                        {

                            foreach (var wpnGuid in WeaponsAssigned)
                            {
                                foreach (var wpnState in wpns)
                                {
                                    if (wpnState.ComponentInstance.UniqueID == wpnGuid)
                                        _weaponsAssigned.Add(wpnState);
                                }
                            }


                        }
                        return true;
                    }
                }
            }
            return false;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }
    }

    public class SetTargetFireControlOrder : EntityAction
    {
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

        public override bool IsBlocking => false;

        public override string Name => "Fire Control Set Target";
        public override string Details => "";


        [JsonIgnore]
        internal override Entity EntityCommanding { get { return _entityCommanding; } }

        [JsonIgnore]
        Entity _factionEntity;

        [JsonProperty]
        public int TargetSensorEntityGuid { get; set; }

        /// <summary>With a colony target: the installation (slot id) to aim at; null for the whole colony.</summary>
        [JsonProperty]
        public string? AimSlotId { get; set; }
        /// <summary>With a colony target: when its ground attack missiles should strike; null: as soon as they can.</summary>
        [JsonProperty]
        public DateTime? GroundStrikeAt { get; set; }
        private Entity _targetSensorEntity;
        private Entity _targetActualEntity;

        [JsonProperty]
        public string FireControlGuid;
        [JsonIgnore]
        private ComponentInstance _fireControlComponent;


        public static bool CreateCommand(Game game, DateTime starSysDate, int factionGuid, int orderEntity, string fireControlGuid, int targetGuid,
            string? aimSlotId = null, DateTime? groundStrikeAt = null)
        {
            var cmd = new SetTargetFireControlOrder()
            {
                RequestingFactionGuid = factionGuid,
                EntityCommandingGuid = orderEntity,
                CreatedDate = starSysDate,
                FireControlGuid = fireControlGuid,
                TargetSensorEntityGuid = targetGuid,
                AimSlotId = aimSlotId,
                GroundStrikeAt = groundStrikeAt,
                UseActionLanes = false,
            };
            return game.OrderHandler.HandleOrder(cmd);
        }



        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning)
            {
                // An aim only means something on a colony (see GroundStrike).
                _fireControlComponent.GetAbilityState<FireControlAbilityState>()
                    .SetTarget(_targetActualEntity, GroundStrike.IsGroundTarget(_targetActualEntity) ? AimSlotId : null,
                        GroundStrike.IsGroundTarget(_targetActualEntity) ? GroundStrikeAt : null);
                Pulsar4X.Energy.LaserEngagement.EngagementChanged(_entityCommanding);
            }

        }

        internal override bool IsFinished()
        {
            if (IsRunning)
                _isFinished = true;
            else
                _isFinished = false;
            return _isFinished;
            //if target is dead? or not seen for x amount of time?
        }

        internal override bool IsValidCommand(Game game)
        {
            //see if we can successfully turn the guids into entites.
            //the reason we use guids is to make it easier to serialise for network play.
            //getting the entites makes it a bit easier to ActionCommand though
            //it may also be a good idea to double check that the entites we're looking for have specific DBs to prevent a crash...
            //IsCommandValid also checks that the entity we're commanding is owned by our faction.
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            {
                if (game.GlobalManager.TryGetGlobalEntityById(TargetSensorEntityGuid, out _targetSensorEntity))
                {
                    if (_targetSensorEntity.HasDataBlob<SensorInfoDB>()) //we want to damage the actual entity, not the sensor clone.
                        _targetActualEntity = _targetSensorEntity.GetDataBlob<SensorInfoDB>().DetectedEntity;
                    else
                        _targetActualEntity = _targetSensorEntity;
                    var instancesdb = _entityCommanding.GetDataBlob<ComponentInstancesDB>();

                    if (instancesdb.AllComponents.TryGetValue(FireControlGuid, out var fc))
                    {
                        if (fc.HasAblity<FireControlAbilityState>())
                        {
                            _fireControlComponent = fc;

                            return true;
                        }
                    }
                }
            }
            return false;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }
    }

    public class SetOpenFireControlOrder : EntityAction
    {
        public enum FireModes:byte //this could be made more complex, rapid/overdrive, staggered, alphastrike,
        {
            OpenFire,
            CeaseFire
        }


        public override string Name => "Fire Control Set Firemode";
        public override string Details {
            get
            {
                return IsFiring.ToString();
            }
        }

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

        public override bool IsBlocking => false;

        [JsonIgnore]
        Entity _factionEntity;

        internal override Entity EntityCommanding { get { return _entityCommanding; } }



        [JsonProperty]
        public string FireControlGuid;
        [JsonIgnore]
        private ComponentInstance _fireControlComponent;

        public FireModes IsFiring;
        private Game _game;

        public static bool CreateCmd(Game game, int factionId, int shipEntityId, string fireControlGuid, FireModes isFiring)
        {
            var cmd = new SetOpenFireControlOrder()
            {
                RequestingFactionGuid = factionId,
                EntityCommandingGuid = shipEntityId,
                CreatedDate = game.TimePulse.GameGlobalDateTime,
                FireControlGuid = fireControlGuid,
                IsFiring = isFiring,
                _game = game
            };
            return game.OrderHandler.HandleOrder(cmd);
        }

        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning)
            {
                var fcState = _fireControlComponent.GetAbilityState<FireControlAbilityState>();
                if (IsFiring == FireModes.OpenFire)
                {
                    fcState.IsEngaging = true;
                    Pulsar4X.Energy.LaserEngagement.EngagementChanged(_entityCommanding);
                    DateTime dateTimeNow = _entityCommanding.Manager.ManagerSubpulses.StarSysDateTime;
                    if(!_entityCommanding.TryGetDataBlob<GenericFiringWeaponsDB>(out var blob))
                    {
                        blob = new GenericFiringWeaponsDB(fcState.GetChildrenInstances());
                        _entityCommanding.SetDataBlob(blob);
                    }
                    else
                    {
                        blob.AddWeapons(fcState.GetChildrenInstances());
                    }

                    //_game.ProcessorManager.RunInstanceProcessOnEntity(nameof(WeaponProcessor),_entityCommanding,  dateTimeNow);
                }
                else if (IsFiring == FireModes.CeaseFire)
                {
                    fcState.IsEngaging = false;
                    // Another fire control's cease fire may already have removed it.
                    if (_entityCommanding.HasDataBlob<GenericFiringWeaponsDB>())
                        _entityCommanding.RemoveDataBlob<GenericFiringWeaponsDB>();
                    Pulsar4X.Energy.LaserEngagement.EngagementChanged(_entityCommanding);
                    // Weapons tight: the torch goes dark (a missile's data link may light it again while it asks for the track).
                    SensorTools.ClearTorch(_entityCommanding, FireControlTracking.TorchKey(fcState));
                }
                IsRunning = true;
            }
        }

        internal override bool IsFinished()
        {
            if (IsRunning)
                _isFinished = true;
            else
                _isFinished = false;
            return _isFinished;
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            {
                var instancesdb = _entityCommanding.GetDataBlob<ComponentInstancesDB>();
                if (instancesdb.AllComponents.TryGetValue(FireControlGuid, out var fc))
                {
                    if (fc.HasAblity<FireControlAbilityState>())
                    {
                        _fireControlComponent = fc;

                        return true;
                    }
                }
            }
            return false;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }
    }

    public class SetOrdinanceToWpnOrder : EntityAction
    {

        public override string Name => "Fire Control Set Ordnance";
        public override string Details => "";

        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

        public override bool IsBlocking => false;

        [JsonIgnore]
        Entity _factionEntity;

        internal override Entity EntityCommanding { get { return _entityCommanding; } }



        [JsonProperty]
        public string WeaponGuid;
        [JsonIgnore]
        private ComponentInstance _weaponInstance;

        public string OrdnanceAssigned;
        private OrdnanceDesign _ordnanceAssigned;


        public static bool CreateCommand(Game game, DateTime starSysDate, int factionId, int orderEntityId, string weaponId, string ordnanceAssigned)
        {
            var cmd = new SetOrdinanceToWpnOrder()
            {
                RequestingFactionGuid = factionId,
                EntityCommandingGuid = orderEntityId,
                CreatedDate = starSysDate,
                WeaponGuid = weaponId,
                OrdnanceAssigned = ordnanceAssigned
            };
            return game.OrderHandler.HandleOrder(cmd);
        }



        internal override void Execute(DateTime atDateTime)
        {
            if (!IsRunning)
            {
                var wpnState = _weaponInstance.GetAbilityState<WeaponState>();
                wpnState.AssignOrdnance(_ordnanceAssigned);
                // Interceptors fire from the point defence pass, which runs for ships with point defence state.
                if (_ordnanceAssigned.TargetClass == MissileTargetClass.Missile && !_entityCommanding.HasDataBlob<PointDefenceDB>())
                    _entityCommanding.SetDataBlob(new PointDefenceDB());
                IsRunning = true;
            }
        }

        internal override bool IsFinished()
        {
            if (IsRunning)
                _isFinished = true;
            else
                _isFinished = false;
            return _isFinished;
        }

        internal override bool IsValidCommand(Game game)
        {
            if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            {
                var instancesdb = _entityCommanding.GetDataBlob<ComponentInstancesDB>();

                if (instancesdb.AllComponents.TryGetValue(WeaponGuid, out ComponentInstance? wpn))
                {
                    if (!_factionEntity.GetDataBlob<FactionInfoDB>().MissileDesigns.TryGetValue(OrdnanceAssigned, out _ordnanceAssigned))
                        return false;
                    if(wpn.TryGetAbilityState(out WeaponState? wpnState))
                    {
                        _weaponInstance = wpn;
                        return wpnState.FireWeaponInstructions.CanLoadOrdnance(_ordnanceAssigned);
                    }
                }
            }
            return false;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }
    }
}

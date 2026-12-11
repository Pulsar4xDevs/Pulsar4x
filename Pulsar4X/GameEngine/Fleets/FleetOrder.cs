using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Messaging;

namespace Pulsar4X.Fleets
{
    public enum FleetOrderType
    {
        Create,
        Disband,
        ChangeParent,
        AssignShip,
        UnassignShip,
        SetFlagShip,
        ToggleInheritOrders,
    }
    public class FleetOrder : EntityAction
    {
        public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

        public override bool IsBlocking => false;

        public override string Name => "Fleet Order (" + OrderType.ToString() + ")";

        public FleetOrderType OrderType { get; private set; }

        public override string Details => Name;

        private Entity _factionEntity;
        private Entity _targetEntity;
        private string _requestedName;
        private EntityManager _manager;
        internal override Entity EntityCommanding
        {
            get { return _entityCommanding; }
        }


        internal override bool IsFinished()
        {
            return _isFinished;
        }

        private FleetOrder(int factionGuid, Entity entity)
        {
            RequestingFactionGuid = factionGuid;
            _entityCommanding = entity;
            EntityCommandingGuid = entity.Id;
            CreatedDate = entity.StarSysDateTime;
            UseActionLanes = true;
        }

        public static FleetOrder CreateFleetOrder(string name, Entity faction, StarSystem starSystem)
        {
            var order = new FleetOrder(faction.Id, faction)
            {
                OrderType = FleetOrderType.Create,
                _manager = starSystem,
                _requestedName = name,
            };

            return order;
        }

        public static FleetOrder DisbandFleet(int requestingFaction, Entity fleet)
        {
            var order = new FleetOrder(requestingFaction, fleet)
            {
                OrderType = FleetOrderType.Disband
            };

            return order;
        }

        public static FleetOrder ChangeParent(int requestingFaction, Entity sourceFleet, Entity target)
        {
            var order = new FleetOrder(requestingFaction, sourceFleet)
            {
                OrderType = FleetOrderType.ChangeParent,
                _targetEntity = target
            };

            return order;
        }

        public static FleetOrder AssignShip(int requestinFaction, Entity fleet, Entity ship)
        {
            var order = new FleetOrder(requestinFaction, fleet)
            {
                OrderType = FleetOrderType.AssignShip,
                _targetEntity = ship
            };

            return order;
        }

        public static FleetOrder UnassignShip(int requestinFaction, Entity fleet, Entity ship)
        {
            var order = new FleetOrder(requestinFaction, fleet)
            {
                OrderType = FleetOrderType.UnassignShip,
                _targetEntity = ship
            };

            return order;
        }

        public static FleetOrder SetFlagShip(int requestingFaction, Entity fleet, Entity ship)
        {
            var order = new FleetOrder(requestingFaction, fleet)
            {
                OrderType = FleetOrderType.SetFlagShip,
                _targetEntity = ship
            };

            return order;
        }

        public static FleetOrder ToggleInheritOrders(int requestingFaction, Entity fleet)
        {
            var order = new FleetOrder(requestingFaction, fleet)
            {
                OrderType = FleetOrderType.ToggleInheritOrders
            };

            return order;
        }

        /// <summary>
        /// True when nesting <paramref name="fleet"/> under <paramref name="newParent"/> would make a cycle:
        /// the new parent is the fleet itself or one of its descendants.
        /// </summary>
        internal static bool WouldCycle(Entity fleet, Entity newParent)
        {
            var seen = new HashSet<int>();
            Entity? node = newParent;
            while (node != null && node != Entity.InvalidEntity && seen.Add(node.Id))
            {
                if (node.Id == fleet.Id)
                    return true;
                node = node.TryGetDataBlob<FleetDB>(out var db) ? db.Parent : null;
            }
            return false;
        }

        internal override void Execute(DateTime atDateTime)
        {
            var factionRoot = _factionEntity.GetDataBlob<FleetDB>();
            switch(OrderType)
            {
                case FleetOrderType.Create:
                    var fleet = FleetFactory.Create(_manager, RequestingFactionGuid, _requestedName);
                    fleet.GetDataBlob<FleetDB>().SetParent(_factionEntity);
                    break;
                case FleetOrderType.Disband:
                    var navyDB = _entityCommanding.GetDataBlob<FleetDB>();

                    // Handle the children of the disbanding fleet
                    // Sub-fleets:
                    //  - Should assign to the parent of the disbanding fleet
                    // Ships:
                    //  - Should assign un-attached to the root
                    if(navyDB.Children.Count > 0)
                    {
                        foreach(var child in navyDB.GetChildren())
                        {
                            // Fleet
                            if(child.HasDataBlob<FleetDB>())
                            {
                                var childDB = child.GetDataBlob<FleetDB>();
                                childDB.SetParent(navyDB.Parent);
                            }
                            // Ship
                            else
                            {
                                factionRoot.AddChild(child);
                            }
                        }
                    }

                    if(factionRoot.Children.Contains(_entityCommanding))
                    {
                        factionRoot.RemoveChild(_entityCommanding);
                    }
                    else
                    {
                        navyDB.Children.Clear();
                        navyDB.ParentDB.RemoveChild(_entityCommanding);
                    }

                    _entityCommanding.Manager.TagEntityForRemoval(_entityCommanding);
                    break;
                case FleetOrderType.ChangeParent:
                    // Remove the entity from the parent tree
                    var sourceFleetInfo = _entityCommanding.GetDataBlob<FleetDB>();

                    // Check if nested
                    if(sourceFleetInfo.Root != _entityCommanding)
                    {
                        sourceFleetInfo.ParentDB.RemoveChild(_entityCommanding);
                        sourceFleetInfo.ClearParent();
                    }

                    if(factionRoot.Children.Contains(_entityCommanding))
                    {
                        factionRoot.RemoveChild(_entityCommanding);
                    }

                    // Drop the dragEntity
                    sourceFleetInfo.SetParent(_targetEntity);
                    break;
                case FleetOrderType.AssignShip:
                    navyDB = _entityCommanding.GetDataBlob<FleetDB>();

                    // If no children or no flagship set the ship as the flagship
                    if(navyDB.Children.Count == 0 || navyDB.FlagShipID == -1)
                    {
                        navyDB.FlagShipID = _targetEntity.Id;
                        // update to the ships manager
                        _targetEntity.Manager.Game.Transfers.Transfer(_entityCommanding, _targetEntity.Manager);
                    }

                    navyDB.AddChild(_targetEntity);
                    break;
                case FleetOrderType.UnassignShip:
                    navyDB = _entityCommanding.GetDataBlob<FleetDB>();
                    navyDB.RemoveChild(_targetEntity);

                    if(_targetEntity.Id == navyDB.FlagShipID)
                    {
                        navyDB.FlagShipID = -1;
                        // if we have no flagship, move to the global entity manager
                        _manager.Game.Transfers.Transfer(_entityCommanding, _manager);
                    }
                    break;
                case FleetOrderType.SetFlagShip:
                    if(_entityCommanding.Manager != _targetEntity.Manager)
                    {
                        _targetEntity.Manager.Game.Transfers.Transfer(_entityCommanding, _targetEntity.Manager);
                    }
                    _entityCommanding.GetDataBlob<FleetDB>().FlagShipID = _targetEntity.Id;
                    break;
                case FleetOrderType.ToggleInheritOrders:
                    navyDB = _entityCommanding.GetDataBlob<FleetDB>();
                    navyDB.InheritOrders = !navyDB.InheritOrders;
                    break;
            }

            // Fleet operations reshape the faction's fleet tree via TreeHierarchyDB (no entity add/
            // remove), so signal the change explicitly for any observers (e.g. the API layer).
            _factionEntity.Manager.Game.Messages.Publish(Message.Create(MessageTypes.FleetReorganized, factionId: RequestingFactionGuid));

            _isFinished = true;
        }

        internal override bool IsValidCommand(Game game)
        {
            if(_manager == null) _manager = game.GlobalManager;

            switch(OrderType)
            {
                case FleetOrderType.Create:
                    if(_manager.TryGetGlobalEntityById(RequestingFactionGuid, out _factionEntity)
                        && _manager.TryGetGlobalEntityById(EntityCommandingGuid, out _entityCommanding))
                    {
                        return true;
                    }
                    break;
                default:
                    if(game.Factions.ContainsKey(RequestingFactionGuid))
                    {
                        _factionEntity = game.Factions[RequestingFactionGuid];
                    }
                    else
                    {
                        return false;
                    }
                    if (OrderType == FleetOrderType.ChangeParent && WouldCycle(_entityCommanding, _targetEntity))
                        return false;
                    return RequestingFactionGuid == _entityCommanding.FactionOwnerID;
            }
            return false;
        }

        public override EntityAction Clone()
        {
            throw new NotImplementedException();
        }
    }
}
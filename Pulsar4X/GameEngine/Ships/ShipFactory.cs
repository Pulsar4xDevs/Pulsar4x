using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Orbital;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Fleets;
using Pulsar4X.Damage;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;

namespace Pulsar4X.Ships
{
    public static class ShipFactory
    {
        /// <summary>
        /// new ship in a circular orbit at a distance of twice the parent bodies radius (size)
        /// </summary>
        /// <param name="shipDesign"></param>
        /// <param name="ownerFaction"></param>
        /// <param name="parent"></param>
        /// <param name="shipName"></param>
        /// <returns></returns>
        public static Entity CreateShip(ShipDesign shipDesign, Entity ownerFaction, Entity parent, string? shipName = null)
        {

            if (!parent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double distanceFromParent = massVolumeDB.RadiusInM * 2;
            var pos = new Vector3(distanceFromParent, 0, 0);
            var orbit = OrbitDB.FromPosition(parent, pos, shipDesign.MassPerUnit, parent.StarSysDateTime);
            return CreateShip(shipDesign, ownerFaction, orbit, parent, shipName);
        }

        /// <summary>
        /// new ship in a circular orbit at twice the parent bodies radius (size), and a given true anomaly
        /// </summary>
        /// <param name="shipDesign"></param>
        /// <param name="ownerFaction"></param>
        /// <param name="parent"></param>
        /// <param name="angleRad">true anomaly</param>
        /// <param name="shipName"></param>
        /// <returns></returns>
        public static Entity CreateShip(ShipDesign shipDesign, Entity ownerFaction, Entity parent, double angleRad, string? shipName = null)
        {


            if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var distanceFromParent = parentMassVolumeDB.RadiusInM * 2;

            var x = distanceFromParent * Math.Cos(angleRad);
            var y = distanceFromParent * Math.Sin(angleRad);

            var pos = new Vector3( x,  y, 0);
            var orbit = OrbitDB.FromPosition(parent, pos, shipDesign.MassPerUnit, parent.StarSysDateTime);
            return CreateShip(shipDesign, ownerFaction, orbit, parent, shipName);
        }

        /// <summary>
        /// new ship in a circular orbit at a given position from the parent.
        /// </summary>
        /// <param name="shipDesign"></param>
        /// <param name="ownerFaction"></param>
        /// <param name="position"></param>
        /// <param name="parent"></param>
        /// <param name="shipName"></param>
        /// <returns></returns>
        public static Entity CreateShip(ShipDesign shipDesign, Entity ownerFaction, Vector3 position, Entity parent, string? shipName = null)
        {
            var orbit = OrbitDB.FromPosition(parent, position, shipDesign.MassPerUnit, parent.StarSysDateTime);
            return CreateShip(shipDesign, ownerFaction, orbit, parent, shipName);
        }

        /// <summary>
        /// new ship with an orbit and position defined by kepler elements.
        /// </summary>
        /// <param name="shipDesign"></param>
        /// <param name="ownerFaction"></param>
        /// <param name="ke"></param>
        /// <param name="parent"></param>
        /// <param name="shipName"></param>
        /// <returns></returns>
        public static Entity CreateShip(ShipDesign shipDesign, Entity ownerFaction,  KeplerElements ke, Entity parent, string? shipName = null)
        {
            OrbitDB orbit = OrbitDB.FromKeplerElements(parent,shipDesign.MassPerUnit, ke, parent.StarSysDateTime);
            var position =  OrbitMath.GetPosition(ke, parent.StarSysDateTime);
            return CreateShip(shipDesign, ownerFaction, orbit, parent, shipName);
        }

        public static Entity CreateShip(ShipDesign shipDesign, Entity ownerFaction, OrbitDB orbit,  Entity parent, string? shipName = null)
        {
            if (shipDesign.DesignVersion == 0) //we're using version 0 to indicate the design hasn't been built yet.
                shipDesign.DesignVersion = 1;

            var starsys = parent.Manager;
            var position = OrbitMath.GetPosition(orbit, parent.StarSysDateTime);
            List<BaseDataBlob> dataBlobs = new List<BaseDataBlob>();

            var shipinfo = new ShipInfoDB(shipDesign);
            dataBlobs.Add(shipinfo);
            var mvdb = MassVolumeDB.NewFromMassAndVolume(shipDesign.MassPerUnit, shipDesign.VolumePerUnit);
            dataBlobs.Add(mvdb);
            PositionDB posdb = new PositionDB(position, parent);
            dataBlobs.Add(posdb);
            EntityDamageProfileDB damagedb = (EntityDamageProfileDB)shipDesign.DamageProfileDB.Clone();
            dataBlobs.Add(damagedb);
            ComponentInstancesDB compInstances = new ComponentInstancesDB();
            dataBlobs.Add(compInstances);
            ActionQueueDB ordable = new ActionQueueDB();
            dataBlobs.Add(ordable);
            dataBlobs.Add(new SensorProfileDB { Reflectivity = SensorProfileTools.ShipAlbedo(shipDesign), AlbedoCurve = SensorProfileTools.ShipAlbedoCurve(shipDesign) });
            var ship = Entity.Create();
            ship.FactionOwnerID = ownerFaction.Id;
            starsys.AddEntity(ship, dataBlobs);


            // some DBs need to be created after the entity. The default name is the ship's name, not its id, so two
            // same-seed games in one process do not differ only because ids are process-wide.
            if (string.IsNullOrEmpty(shipName))
                shipName = NameFactory.GetShipName(ownerFaction.Manager.Game, starsys.RNG); // the system's stream: this can run on a system thread
            var namedb = new NameDB(shipName);
            namedb.SetName(ownerFaction.Id, shipName);

            ship.SetDataBlob(namedb);
            ship.SetDataBlob(orbit);

            // Slot ids name each copy of a component design: "s<k>:<design id>" (SlotIdFor). Damage engines report against them.
            for (int row = 0; row < shipDesign.Components.Count; row++)
            {
                var item = shipDesign.Components[row];
                for (int n = 0; n < item.count; n++)
                    ship.AddComponent(new ComponentInstance(item.design) { SlotId = SlotIdFor(shipDesign.Components, row, n) });
            }

            // A station's lines are its work, not spare power: they run on the batteries before the batteries charge.
            if (shipDesign.Station && ship.TryGetDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(out var stationPower))
                stationPower.PriorityOrder = new List<Pulsar4X.Energy.ShipPowerPriority>
                {
                    Pulsar4X.Energy.ShipPowerPriority.MustRun, Pulsar4X.Energy.ShipPowerPriority.BatteryDischarge,
                    Pulsar4X.Energy.ShipPowerPriority.Loads, Pulsar4X.Energy.ShipPowerPriority.BatteryCharge,
                };

            if (ship.HasDataBlob<NewtonThrustAbilityDB>())
            {
                NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(ship);
            }

            // Crew plan phase 3: a new ship starts fully crewed (scenario and test ships). A launch
            // then sets its crew from the colony (ShipCrew.BoardAtLaunch).
            ShipCrew.CrewFully(ship);

            return ship;
        }

        /// <summary>
        /// The slot id of the <paramref name="n"/>th component in row <paramref name="row"/> of a ship design's
        /// <paramref name="components"/>: "s&lt;k&gt;:&lt;design id&gt;", the k-th copy of that component design counting down the list.
        /// It does not depend on the order of the rows of other designs, so reordering the list does not move a pin or a held
        /// part to another part (designer overhaul phase 4: stable slot ids).
        /// </summary>
        public static string SlotIdFor(IReadOnlyList<(ComponentDesign design, int count)> components, int row, int n)
        {
            var design = components[row].design;
            int k = n;
            for (int r = 0; r < row; r++)
            {
                if (components[r].design.UniqueID == design.UniqueID)
                    k += components[r].count;
            }
            return $"s{k}:{design.UniqueID}";
        }

        public static void DestroyShip(Entity shipToDestroy)
        {
            // Steps:
            // - Remove the ship from fleet (if any)
            // - Remove the ship as the fleet flagship (if set)
            // - Kill any officers on board
            // - Create wreckage
            // - Remove the ship entity from the game

            var game = shipToDestroy.Manager.Game;
            var faction = game.Factions[shipToDestroy.FactionOwnerID];

            // Remove the ship from its fleet
            if(faction.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                // Recursively try to get the fleet the ship belongs to
                var belongsToFleet = fleetDB.TryGetChild<FleetDB>(shipToDestroy);

                // If we found it send out the order to unassign the ship
                if(belongsToFleet != null && belongsToFleet.OwningEntity != null)
                {
                    // The unassign ship command removes the ship from the fleet
                    // and checks if it is the flagship and removes that also
                    var command = FleetOrder.UnassignShip(
                        shipToDestroy.FactionOwnerID,
                        belongsToFleet.OwningEntity,
                        shipToDestroy);

                    game.OrderHandler.HandleOrder(command);
                }
            }

            // Kill any officers on board
            // (currently just the commander)
            // TODO: check for additional people on board (passengers, officers, scientists etc)
            if(shipToDestroy.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)
                && shipToDestroy.Manager.TryGetEntityById(shipInfoDB.CommanderID, out var commanderEntity))
            {
                CommanderFactory.DestroyCommander(commanderEntity);
            }


            // Cargo still aboard (holds destroyed earlier have already dumped theirs) scatters as salvage crates
            Pulsar4X.Storage.CargoCrates.DropAllCargo(shipToDestroy);

            // Remove the ship entity from the game
            shipToDestroy.Destroy();
        }
    }
}
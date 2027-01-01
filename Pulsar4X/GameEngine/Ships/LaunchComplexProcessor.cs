using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Ships
{
    public class LaunchComplexProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);
        public TimeSpan FirstRunOffset => TimeSpan.FromHours(4);
        public Type GetParameterType => typeof(LaunchComplexDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (!entity.TryGetDataBlob<LaunchComplexDB>(out var launchDB))
                return;

            AssignQueueToPads(launchDB, entity);
            // Crew plan phase 5: launches are held while the player's balance is negative.
            if (Pulsar4X.Factions.FactionSpending.IsBlocked(entity))
                return;
            if (!ReachesOrbit(entity))
                return;
            ProcessPadLaunches(launchDB, entity);
            LaunchYardHulls(launchDB, entity);
        }

        public const string NoFreePad = "No free pad";
        /// <summary>The hold reason's prefix when the pad's launch fuel is short.</summary>
        public const string NotEnoughFuel = "Not enough";

        /// <summary>"Not enough RP-1": the hold reason naming the pad's launch fuel.</summary>
        public static string NotEnoughOf(string fuelName) => $"{NotEnoughFuel} {fuelName}";
        public const string OverTonnage = "Tonnage over the pad";
        public const string OutOfReach = "Low orbit is out of the Spaceport's reach";

        /// <summary>
        /// False when the colony's Spaceports are all rated too low for the climb to low orbit: no pad reaches it
        /// (<see cref="SurfaceLimits.Reaches"/>), or no working transfer bay does. A colony with no working transfer bay is judged by its pads alone.
        /// </summary>
        internal static bool ReachesOrbit(Entity colony)
        {
            if (colony.TryGetDataBlob<LaunchComplexDB>(out var launch) && launch.Pads.Count > 0
                && !launch.Pads.Values.Any(pad => SurfaceLimits.Reaches(colony, pad.RatedDv_mps)))
                return false;
            return !colony.TryGetDataBlob<CargoStorageDB>(out var store) || store.TransferBays == null
                   || !colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null
                   || store.RateAt(SpaceportFuel.LowOrbitDv_mps(info.PlanetEntity).Up_mps) > 0;
        }

        /// <summary>
        /// Why a hull is still on the yard. Empty when a free pad can lift it and the colony has the fuel. A hull in an
        /// <paramref name="orbital"/> yard needs no free pad and no tonnage, only the fuel that carries its parts up.
        /// </summary>
        public static string HoldReason(Entity colony, long mass, bool orbital = false)
        {
            if (Pulsar4X.Factions.FactionSpending.IsBlocked(colony))
                return Pulsar4X.Api.FundsText.PausedFundsNegative;
            if (Stations.IsStation(colony))
                return ""; // released into its orbit (Stations.ReleaseHulls)
            if (!colony.TryGetDataBlob<LaunchComplexDB>(out var launch) || launch.Pads.Count == 0)
                return NoFreePad;
            if (!ReachesOrbit(colony))
                return OutOfReach;
            if (orbital)
                return PadToOrbit(colony, launch, mass) != null ? "" : NotEnoughOf(FuelName(colony, launch.Pads.Values.First().LaunchFuel));

            bool anyFits = false;
            LaunchPad? firstFree = null;
            foreach (var pad in launch.Pads.Values)
            {
                if (mass > SurfaceLimits.Pad_kg(colony, pad))
                    continue;
                anyFits = true;
                if (pad.ShipDesignId != null)
                    continue;
                if (HasFuel(colony, mass, pad))
                    return "";
                firstFree ??= pad;
            }

            if (!anyFits)
                return OverTonnage;
            if (firstFree == null)
                return NoFreePad;
            return NotEnoughOf(FuelName(colony, firstFree.LaunchFuel));
        }

        /// <summary>
        /// Why a pad holding a ship has not launched it: empty when it can go, else the pad's
        /// launch fuel is short.
        /// </summary>
        public static string PadHoldReason(Entity colony, LaunchPad pad)
        {
            if (pad.ShipDesignId == null)
                return "";
            if (Pulsar4X.Factions.FactionSpending.IsBlocked(colony))
                return Pulsar4X.Api.FundsText.PausedFundsNegative;
            if (!ReachesOrbit(colony))
                return OutOfReach;
            return HasFuel(colony, pad.ShipMass, pad, pad.TargetOrbitRadius) ? "" : NotEnoughOf(FuelName(colony, pad.LaunchFuel));
        }

        /// <summary>The cargo's display name, or its id when the faction does not know it.</summary>
        public static string FuelName(Entity colony, string fuelId)
        {
            if (!colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info))
                return fuelId;
            return (info.Data.CargoGoods.GetAny(fuelId) ?? info.Data.LockedCargoGoods.GetAny(fuelId))?.Name ?? fuelId;
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var entities = manager.GetAllEntitiesWithDataBlob<LaunchComplexDB>();
            foreach (var entity in entities)
            {
                ProcessEntity(entity, deltaSeconds);
            }
            return entities.Count;
        }

        private static void AssignQueueToPads(LaunchComplexDB launchDB, Entity colonyEntity)
        {
            foreach (var kvp in launchDB.Pads)
            {
                var pad = kvp.Value;
                if (pad.ShipDesignId != null)
                    continue;

                for (int i = 0; i < launchDB.LaunchQueue.Count; i++)
                {
                    var entry = launchDB.LaunchQueue[i];

                    if (!colonyEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    if (!factionInfo.IndustryDesigns.TryGetValue(entry.DesignId, out var designInfo))
                        continue;

                    var shipDesign = (ShipDesign)designInfo;
                    if (shipDesign.MassPerUnit > SurfaceLimits.Pad_kg(colonyEntity, pad))
                        continue;

                    pad.ShipDesignId = entry.DesignId;
                    pad.ShipName = entry.ShipName;
                    pad.ShipMass = shipDesign.MassPerUnit;
                    pad.TargetOrbitRadius = 0;
                    pad.ReadyToLaunch = true;
                    launchDB.LaunchQueue.RemoveAt(i);
                    break;
                }
            }
        }

        private static void ProcessPadLaunches(LaunchComplexDB launchDB, Entity colonyEntity)
        {
            foreach (var kvp in launchDB.Pads.ToArray())
            {
                var pad = kvp.Value;
                if (pad.ShipDesignId == null || !pad.ReadyToLaunch)
                    continue;

                TryLaunchShip(colonyEntity, kvp.Key);
            }
        }

        public static bool TryLaunchShip(Entity colonyEntity, string padId)
        {
            if (!colonyEntity.TryGetDataBlob<LaunchComplexDB>(out var launchDB))
                return false;

            if (!launchDB.Pads.TryGetValue(padId, out var pad))
                return false;

            if (pad.ShipDesignId == null)
                return false;

            if (!colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo))
                return false;

            if (!ReachesOrbit(colonyEntity))
                return false;

            var planet = colonyInfo.PlanetEntity;
            var faction = colonyEntity.GetFactionOwner;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));

            if (!factionInfo.IndustryDesigns.TryGetValue(pad.ShipDesignId, out var designInfo))
                return false;

            var shipDesign = (ShipDesign)designInfo;

            var targetRadius = pad.TargetOrbitRadius > 0
                ? pad.TargetOrbitRadius
                : OrbitMath.LowOrbitRadius(planet);

            // ADA-352: the climb and the Hohmann up, at the pad's launch fuel's exhaust velocity (SpaceportFuel).
            double fuelCost = SpaceportFuel.ShipLaunchFuel_kg(colonyEntity, planet, shipDesign.MassPerUnit, targetRadius, pad.LaunchFuel);

            if (!TryDeductFuel(colonyEntity, pad.LaunchFuel, fuelCost))
                return false;

            var position = new Vector3(targetRadius, 0, 0);
            var ship = ShipFactory.CreateShip(shipDesign, faction, position, planet, pad.ShipName);
            // Crew plan phase 3: crew come from the colony's pool (an NPC's population); short launches under-crewed.
            ShipCrew.BoardAtLaunch(ship, colonyEntity, colonyEntity.StarSysDateTime);
            // Ships that exist at the new game are started by PostNewGameInitialization.
            // A later launch is not, so the battery update never gets its first appointment.
            if (ship.HasDataBlob<EnergyGenAbilityDB>())
                EnergyGenProcessor.EnergyGen(ship, ship.Manager.ManagerSubpulses.NextSafeInterruptTime);

            if (faction.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                fleetDB.AddChild(ship);
            }

            pad.ShipDesignId = null;
            pad.ShipName = null;
            pad.ShipMass = 0;
            pad.TargetOrbitRadius = 0;
            pad.ReadyToLaunch = false;
            launchDB.RecordLaunch(padId);

            return true;
        }

        /// <summary>
        /// Takes the pad's launch fuel (picked in its Spaceport design) and no other. Nothing is
        /// taken unless the whole amount is there. If a design picks a power plant fuel, a launch
        /// only gets what sits above the plants' runway reserve
        /// (<see cref="ColonyPowerProcessor.FuelReserveUnits"/>, the hold the market and the
        /// refinery planner also keep).
        /// </summary>
        private static bool TryDeductFuel(Entity colonyEntity, string fuelId, double fuelMassNeeded)
        {
            if (!colonyEntity.TryGetDataBlob<CargoStorageDB>(out var storage))
                return false;
            var (fuel, available) = LaunchFuelAvailable(colonyEntity, storage, fuelId);
            if (fuel == null || available + 1e-9 < fuelMassNeeded)
                return false;
            if (fuelMassNeeded > 0)
                CargoTransferProcessor.AddRemoveCargoMass(colonyEntity, fuel, -fuelMassNeeded);
            return true;
        }

        /// <summary>
        /// The launch fuel in the colony's fuel store and the mass a launch may burn: all of it for a
        /// plain propellant, only what is above the runway reserve for a power plant fuel.
        /// </summary>
        internal static (ICargoable? Fuel, double Mass) LaunchFuelAvailable(Entity colony, CargoStorageDB storage, string fuelId)
        {
            if (!storage.TypeStores.TryGetValue(CoreIds.FuelStorage, out var fuelStore))
                return (null, 0);
            var fuel = fuelStore.Cargoables.Values.FirstOrDefault(c => c.UniqueID == fuelId);
            if (fuel == null)
                return (null, 0);
            double stored = storage.GetMassStored(fuel, false);
            long reserveUnits = ColonyPowerProcessor.FuelReserveUnits(colony, fuelId);
            return (fuel, Math.Max(0, stored - reserveUnits * fuel.MassPerUnit));
        }

        /// <summary>
        /// Each free pad launches at most one yard hull this tick. A hull that fits but cannot launch
        /// stays on the yard and blocks that pad. A hull over the pad's tonnage is skipped.
        /// </summary>
        static void LaunchYardHulls(LaunchComplexDB launchDB, Entity colony)
        {
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return;

            var waiting = new List<(IndustryAbilityDB.ProductionLine Line, IndustryAbilityDB.YardHull Hull)>();
            foreach (var line in industry.ProductionLines.Values)
            {
                if (!line.IndustryTypeRates.ContainsKey(CoreIds.ShipAssembly))
                    continue;
                if (line.Orbital)
                {
                    ReleaseOrbitalHulls(launchDB, colony, line);
                    continue;
                }
                foreach (var hull in line.Hulls)
                    waiting.Add((line, hull));
            }

            var launched = new HashSet<IndustryAbilityDB.YardHull>();
            foreach (var pad in launchDB.Pads.Values)
            {
                if (pad.ShipDesignId != null)
                    continue;

                foreach (var (line, hull) in waiting)
                {
                    if (launched.Contains(hull))
                        continue;
                    if (hull.Mass > SurfaceLimits.Pad_kg(colony, pad))
                        continue;

                    if (TryLaunchHull(colony, hull, pad))
                    {
                        line.Hulls.Remove(hull);
                        launched.Add(hull);
                        launchDB.RecordLaunch(launchDB.Pads.First(kvp => kvp.Value == pad).Key);
                    }
                    break;
                }
            }
        }

        /// <summary>
        /// A hull finished in an orbital yard is already up: it leaves with no free pad and no tonnage limit. Its parts were
        /// shuttled up in small loads, so it still burns the launch fuel of its mass, at the first pad whose fuel covers it.
        /// </summary>
        static void ReleaseOrbitalHulls(LaunchComplexDB launchDB, Entity colony, IndustryAbilityDB.ProductionLine line)
        {
            foreach (var hull in line.Hulls.ToArray())
            {
                if (PadToOrbit(colony, launchDB, hull.Mass) is { } pad && TryLaunchHull(colony, hull, pad))
                    line.Hulls.Remove(hull);
            }
        }

        /// <summary>The first pad whose launch fuel in stock lifts <paramref name="mass"/> to low orbit, or null.</summary>
        static LaunchPad? PadToOrbit(Entity colony, LaunchComplexDB launchDB, long mass)
            => launchDB.Pads.Values.FirstOrDefault(pad => HasFuel(colony, mass, pad));

        static bool TryLaunchHull(Entity colony, IndustryAbilityDB.YardHull hull, LaunchPad pad)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) || colonyInfo.PlanetEntity == null)
                return false;
            var planet = colonyInfo.PlanetEntity;
            if (!planet.HasDataBlob<MassVolumeDB>() || !planet.HasDataBlob<PositionDB>())
                return false;

            var faction = colony.GetFactionOwner;
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return false;
            if (!factionInfo.IndustryDesigns.TryGetValue(hull.DesignId, out var designInfo) || designInfo is not ShipDesign shipDesign)
                return false;
            if (!TryFuelCost(colony, hull.Mass, 0, pad.LaunchFuel, out double fuelCost))
                return false;
            if (!TryDeductFuel(colony, pad.LaunchFuel, fuelCost))
                return false;

            var position = new Vector3(OrbitMath.LowOrbitRadius(planet), 0, 0);
            var ship = ShipFactory.CreateShip(shipDesign, faction, position, planet, hull.Name);
            ShipCrew.BoardAtLaunch(ship, colony, colony.StarSysDateTime);
            if (ship.HasDataBlob<EnergyGenAbilityDB>())
                EnergyGenProcessor.EnergyGen(ship, ship.Manager.ManagerSubpulses.NextSafeInterruptTime);
            if (faction.TryGetDataBlob<FleetDB>(out var fleetDB))
                fleetDB.AddChild(ship);
            return true;
        }

        /// <summary>
        /// The ship each pad sends up on the next daily run, and when, by pad key: the run's own order (ships on pads, the queue,
        /// then the yards' hulls) and its fuel. A pad that sends two up names both. A pad that launches nothing then, empty or held, is left out.
        /// </summary>
        public static Dictionary<string, (string Ship, DateTime At)> NextLaunches(Entity colony)
        {
            var next = new Dictionary<string, (string Ship, DateTime At)>();
            if (!colony.TryGetDataBlob<LaunchComplexDB>(out var launchDB) || launchDB.Pads.Count == 0
                || colony.Manager?.ManagerSubpulses.HotLoopProcessorsNextRun.TryGetValue(typeof(LaunchComplexDB), out var run) != true || run is not { } at
                || !colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
                || !colony.TryGetDataBlob<CargoStorageDB>(out var storage)
                || Pulsar4X.Factions.FactionSpending.IsBlocked(colony) || !ReachesOrbit(colony))
                return next;

            var fuelLeft = new Dictionary<string, double>();
            bool Burn(LaunchPad pad, long mass, double targetRadius)
            {
                if (!TryFuelCost(colony, mass, targetRadius, pad.LaunchFuel, out double cost))
                    return false;
                if (!fuelLeft.TryGetValue(pad.LaunchFuel, out double left))
                    left = LaunchFuelAvailable(colony, storage, pad.LaunchFuel).Mass;
                bool enough = left + 1e-9 >= cost;
                fuelLeft[pad.LaunchFuel] = enough ? left - cost : left;
                return enough;
            }

            var held = new HashSet<string>();
            var queue = launchDB.LaunchQueue.ToList();
            foreach (var (key, pad) in launchDB.Pads)
            {
                string? ship = pad.ShipName;
                long mass = pad.ShipMass;
                if (pad.ShipDesignId == null)
                {
                    int i = queue.FindIndex(e => factionInfo.IndustryDesigns.TryGetValue(e.DesignId, out var design)
                        && design is ShipDesign queued && queued.MassPerUnit <= SurfaceLimits.Pad_kg(colony, pad));
                    if (i < 0)
                        continue;
                    ship = queue[i].ShipName;
                    mass = ((ShipDesign)factionInfo.IndustryDesigns[queue[i].DesignId]).MassPerUnit;
                    queue.RemoveAt(i);
                }
                else if (!pad.ReadyToLaunch)
                {
                    held.Add(key);
                    continue;
                }
                if (Burn(pad, mass, pad.TargetOrbitRadius))
                    next[key] = (ship ?? "", at);
                else
                    held.Add(key);
            }

            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                return next;
            var waiting = new List<IndustryAbilityDB.YardHull>();
            foreach (var line in industry.ProductionLines.Values)
            {
                if (!line.IndustryTypeRates.ContainsKey(CoreIds.ShipAssembly))
                    continue;
                if (!line.Orbital)
                {
                    waiting.AddRange(line.Hulls);
                    continue;
                }
                // A hull in an orbital yard takes no pad, but its fuel is gone before the pads get theirs.
                foreach (var hull in line.Hulls)
                    _ = launchDB.Pads.Values.Any(pad => Burn(pad, hull.Mass, 0));
            }
            foreach (var (key, pad) in launchDB.Pads)
            {
                if (held.Contains(key))
                    continue;
                var hull = waiting.FirstOrDefault(h => h.Mass <= SurfaceLimits.Pad_kg(colony, pad));
                if (hull == null || !factionInfo.IndustryDesigns.TryGetValue(hull.DesignId, out var design) || design is not ShipDesign
                    || !Burn(pad, hull.Mass, 0))
                    continue;
                waiting.Remove(hull);
                // A pad that sent its own ship up takes a hull on the same run.
                next[key] = (next.TryGetValue(key, out var first) ? $"{first.Ship}, {hull.Name}" : hull.Name, at);
            }
            return next;
        }

        static bool HasFuel(Entity colony, long mass, LaunchPad pad, double targetRadius = 0)
        {
            if (!TryFuelCost(colony, mass, targetRadius, pad.LaunchFuel, out double cost))
                return false;
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return false;
            var (fuel, available) = LaunchFuelAvailable(colony, storage, pad.LaunchFuel);
            return fuel != null && available + 1e-9 >= cost;
        }

        /// <summary>Fuel (<paramref name="fuelId"/>) to lift this mass to the target radius, low orbit when 0 (<see cref="SpaceportFuel.ShipLaunchFuel_kg"/>).</summary>
        static bool TryFuelCost(Entity colony, long mass, double targetRadius, string fuelId, out double cost)
        {
            cost = 0;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null)
                return false;
            if (!info.PlanetEntity.TryGetDataBlob<MassVolumeDB>(out _))
                return false;
            cost = SpaceportFuel.ShipLaunchFuel_kg(colony, info.PlanetEntity, mass, targetRadius, fuelId);
            return true;
        }
    }
}

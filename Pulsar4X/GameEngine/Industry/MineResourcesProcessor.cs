using System;
using Pulsar4X.Api;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.Interfaces;
using Pulsar4X.Extensions;
using Pulsar4X.Engine;
using Pulsar4X.Colonies;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry
{
    internal class MineResourcesProcessor : IHotloopProcessor, IRecalcProcessor
    {
        private Dictionary<int, Mineral> _minerals;
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromHours(1);

        public Type GetParameterType => typeof(MiningDB);


        public void Init(Game game)
        {
            _minerals = new ();

            game.Events.Subscribe(EventType.ColonyAdministratorAssigned, OnAdminAssigned);

            foreach(var (uniqueID, mineral) in game.StartingGameData.Minerals)
            {
                _minerals.Add(mineral.ID, mineral);
            }
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if(entity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)
                && colonyInfoDB.PlanetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB)
                && entity.TryGetDataBlob<MiningDB>(out var miningDB)
                && entity.TryGetDataBlob<CargoStorageDB>(out var stockpile))
                MineResources(entity, colonyInfoDB, mineralsDB, miningDB, stockpile);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            // Shared deposits (multi-faction phase 0/1): every colony on a body mines the same MineralsDB.
            // Process in entity-id order so the lower id takes its rate first and the next is capped by
            // what is left.
            var entities = manager.GetAllEntitiesWithDataBlob<MiningDB>();
            entities.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach(var entity in entities)
            {
                ProcessEntity(entity, deltaSeconds);
            }
            return entities.Count;
        }

        private void MineResources(Entity colonyEntity, ColonyInfoDB colonyInfoDB, MineralsDB mineralsDB, MiningDB miningDB, CargoStorageDB stockpile)
        {
            // Mines are buildings too: scale their output by the colony's infrastructure capacity.
            double infraEfficiency = InfrastructureProcessor.GetEfficiency(colonyEntity);
            // Power: mines run at the mining tier's share of demand (1 with no grid or no shortage).
            double powerEfficiency = Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colonyEntity, Pulsar4X.Energy.PowerTier.Mining)
                // Multi-faction phase 5: and at the Mining staffing tier's share (1 when fully staffed).
                * Pulsar4X.Colonies.Workforce.Share(colonyEntity, Pulsar4X.Colonies.StaffTier.Mining)
                * Pulsar4X.Colonies.ColonyNeeds.OutputFactor(colonyEntity);

            var mainProducts = MainProducts(colonyEntity);
            bool capped = Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colonyEntity)
                && colonyEntity.HasDataBlob<Pulsar4X.Logistics.ColonyStockRulesDB>();
            foreach (var layer in MiningHelper.Layers)
            {
                var actualMiningRates = miningDB.ActualRate(layer);
                var planetMinerals = mineralsDB.For(layer);
                if (actualMiningRates == null || actualMiningRates.Count == 0)
                    continue;

                // By-products only come up while a mine that digs them still has a main product below its Make.
                var stopped = capped ? StoppedByProducts(colonyEntity, layer, stockpile) : null;

                // Main products go into the store first, so a by-product never takes the room a main product would have had.
                bool IsByProduct(int mineralId)
                    => _minerals.TryGetValue(mineralId, out var m) && !mainProducts.Contains((layer, m.UniqueID));
                foreach (var kvp in actualMiningRates.OrderBy(r => IsByProduct(r.Key) ? 1 : 0))
                {
                    // By-products stay in this layer: a crust copper deposit is not touched by a mantle nickel mine.
                    if (!planetMinerals.TryGetValue(kvp.Key, out var mineralDeposit))
                        continue;
                    if (!_minerals.TryGetValue(kvp.Key, out var mineral))
                        continue;
                    string cargoTypeID = mineral.CargoTypeID;

                    // Worms on Arrakis now and then cost a day's spice harvest (planet hazard, seeded by body and day).
                    double hazard = mineral.UniqueID == Spice.MineralId
                        ? Spice.WormFactor(colonyInfoDB.PlanetEntity, colonyEntity.StarSysDateTime)
                        : 1;
                    var unitsMinableThisTick = (long)Math.Min(kvp.Value * infraEfficiency * powerEfficiency * hazard, mineralDeposit.Amount.Actual);

                    if(!stockpile.TypeStores.ContainsKey(cargoTypeID))
                    {
                        continue; //can't store this mineral
                    }

                    long toStore = unitsMinableThisTick;
                    if (capped)
                    {
                        if (stopped!.Contains(mineral.UniqueID))
                            continue;
                        // Mines pause at the Make and resume below it. A by-product over its Make is thrown away, as at a full store.
                        if (Pulsar4X.Logistics.StockRules.PassiveCap(colonyEntity, mineral.UniqueID) is long make)
                            toStore = Math.Clamp(make - stockpile.GetUnitsStored(mineral, false), 0, Math.Max(0, unitsMinableThisTick));
                    }

                    var unitsMinedThisTick = stockpile.AddCargoByUnit(mineral, toStore);
                    // Regolith answer 9 (C2, Jon 9 Dec 2026): a full store never stops a mine because of its by-product.
                    // The by-product is dug all the same and what the store cannot take is thrown away (no error, no log).
                    // A main product stores and depletes what fits, as before.
                    MiningHelper.Deplete(mineralDeposit, IsByProduct(kvp.Key) ? unitsMinableThisTick : unitsMinedThisTick);
                }
            }

            // The stores filled up or a deposit ran out (or the reverse): refresh the mines' draw,
            // but only when their idle/working state flipped.
            Pulsar4X.Energy.ColonyPowerProcessor.RefreshIfIdleStateChanged(colonyEntity);
        }

        /// <summary>
        /// The (layer, mineral id) pairs some mine on the colony digs as a main product: in each mine design, the minerals
        /// at its top rate. Any other mineral a mine lists (a dedicated mine's by-products, at a fraction of the main rate)
        /// is a by-product, unless another mine digs it as its main product. A Robo-Miner lists every mineral at one rate,
        /// so all of them are main products.
        /// </summary>
        internal static HashSet<(DepositLayer Layer, string MineralId)> MainProducts(Entity colonyEntity)
        {
            var main = new HashSet<(DepositLayer, string)>();
            if (!colonyEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)
                || !instancesDB.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var instances))
                return main;
            foreach (var instance in instances)
            {
                var atb = instance.Design.GetAttribute<MineResourcesAtbDB>();
                if (atb.ResourcesPerEconTick == null || atb.ResourcesPerEconTick.Count == 0)
                    continue;
                var layer = GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) ? parsed : DepositLayer.Crust;
                double top = atb.ResourcesPerEconTick.Values.Max();
                foreach (var (mineralId, rate) in atb.ResourcesPerEconTick)
                {
                    if (rate >= top)
                        main.Add((layer, mineralId));
                }
            }
            return main;
        }

        /// <summary>
        /// By-products of this layer that no mine brings up today: every mine listing one has all its main products at their Make.
        /// </summary>
        static HashSet<string> StoppedByProducts(Entity colonyEntity, DepositLayer layer, CargoStorageDB stockpile)
        {
            var stopped = new HashSet<string>(StringComparer.Ordinal);
            var running = new HashSet<string>(StringComparer.Ordinal);
            if (!colonyEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)
                || !instancesDB.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var instances))
                return stopped;
            foreach (var instance in instances)
            {
                var atb = instance.Design.GetAttribute<MineResourcesAtbDB>();
                if (atb.ResourcesPerEconTick == null || atb.ResourcesPerEconTick.Count == 0)
                    continue;
                var own = GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) ? parsed : DepositLayer.Crust;
                if (own != layer)
                    continue;
                long top = atb.ResourcesPerEconTick.Values.Max();
                bool paused = atb.ResourcesPerEconTick.Where(r => r.Value >= top).All(r => AtMake(colonyEntity, stockpile, r.Key));
                foreach (var (mineralId, rate) in atb.ResourcesPerEconTick)
                    if (rate < top)
                        (paused ? stopped : running).Add(mineralId);
            }
            stopped.ExceptWith(running);
            foreach (var (l, id) in MainProducts(colonyEntity))
                if (l == layer)
                    stopped.Remove(id);
            return stopped;
        }

        /// <summary>True when the colony holds at least the item's passive Make.</summary>
        internal static bool AtMake(Entity colonyEntity, CargoStorageDB stockpile, string cargoId)
            => Pulsar4X.Logistics.StockRules.PassiveCap(colonyEntity, cargoId) is long make
               && Pulsar4X.Logistics.StockRules.Item(colonyEntity, cargoId) is { } item
               && stockpile.GetUnitsStored(item, false) >= make;

        /// <summary>
        /// Called by the ReCalcProcessor.
        /// </summary>
        /// <param name="colonyEntity"></param>
        internal static void CalcMaxRate(Entity colonyEntity)
        {
            if (!colonyEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB) ||
                !colonyEntity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ||
                !colonyEntity.TryGetDataBlob<MiningDB>(out var miningDB))
                return;

            var ratesByLayer = new Dictionary<DepositLayer, Dictionary<int, long>>();
            foreach (var layer in MiningHelper.Layers)
                ratesByLayer[layer] = new Dictionary<int, long>();
            var cargoLibrary = factionInfoDB.Data.CargoGoods;

            if (instancesDB.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var instances))
            {
                foreach (var instance in instances)
                {
                    float healthPercent = instance.HealthPercent;
                    var designInfo = instance.Design.GetAttribute<MineResourcesAtbDB>();
                    var layer = GeoSurveyLevels.TryParseLayer(designInfo.Layer, out var parsed)
                        ? parsed
                        : DepositLayer.Crust;

                    foreach (var item in designInfo.ResourcesPerEconTick)
                    {
                        // Need to convert the uniqueID (item.Key) to an int ID
                        var cargoable = cargoLibrary[item.Key];
                        ratesByLayer[layer].SafeValueAdd(cargoable.ID, Convert.ToInt64(item.Value * healthPercent));
                    }
                }
            }

            foreach (var layer in MiningHelper.Layers)
                miningDB.SetBaseRate(layer, ratesByLayer[layer]);

            // Calculate the actual mining rates if the planet entity has minerals
            if (colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) && colonyInfoDB.PlanetEntity.HasDataBlob<MineralsDB>())
            {
                foreach (var layer in MiningHelper.Layers)
                    miningDB.SetActualRate(layer, MiningHelper.CalculateActualMiningRates(colonyEntity, layer));
            }
        }

        public byte ProcessPriority { get; set; } = 100;


        public void RecalcEntity(Entity entity)
        {
            CalcMaxRate(entity);
        }

        private void OnAdminAssigned(Event e)
        {


        }


    }
}
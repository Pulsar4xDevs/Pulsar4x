using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;
using Pulsar4X.People;


namespace Pulsar4X.Colonies
{
    public class PopulationProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency { get; } = TimeSpan.FromDays(TickDays);
        public TimeSpan FirstRunOffset { get; } = TimeSpan.FromDays(30);
        public Type GetParameterType { get; } = typeof(ColonyInfoDB);

        internal void GrowPopulation(Entity colony)
        {
            // Get current population
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var currentPopulation = colonyInfoDB.Population;
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            long popSupportValue = instancesDB.GetPopulationSupportValue(colonyInfoDB.PlanetEntity);

            long needsSupport = 0;
            foreach (var (id, value) in currentPopulation)
            {

                if (!colony.Manager.GetGlobalEntityById(id).TryGetDataBlob<SpeciesDB>(out var species)) throw new KeyNotFoundException(nameof(SpeciesDB));
                // count the number of different population groups that need infrastructure support
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                if (species.ColonyCost(colonyColonyInfoDB.PlanetEntity) > 0.0)
                    needsSupport++;
            }

            // find colony cost, divide the population support value by it
            foreach (var (id, value) in currentPopulation.ToArray())
            {
                if (!colony.Manager.GetGlobalEntityById(id).TryGetDataBlob<SpeciesDB>(out var species)) throw new KeyNotFoundException(nameof(SpeciesDB));
                if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB2)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                double colonyCost = species.ColonyCost(colonyInfoDB2.PlanetEntity);
                long maxPopulation;
                double growthRate;
                long newPop;

                if (colonyCost > 0.0)
                {
                    maxPopulation = (long)((double)(popSupportValue / needsSupport) / colonyCost) ;
                    if (currentPopulation[id] > maxPopulation)
                    {
                        // Multi-faction phase 7a: overcrowding no longer kills. The old rule (growth −50, i.e.
                        // −5000 %) emptied the colony on the first tick, and Luna (temperature colony cost ~36) and
                        // Ceres start over their rated support. Overcrowded people stop growing, lose 15 satisfaction
                        // and are offered relocation (MigrationPlanner.Crowded); only shortages kill.
                        continue;
                    }
                    else
                    {
                        growthRate = Adjusted(colony, GrowthPerTick(value));
                        // @todo: get external factors in population growth (or death)
                        newPop = (long)(value * (1.0 + growthRate));
                        if (newPop > maxPopulation)
                            newPop = maxPopulation;
                        if (newPop < 0)
                            newPop = 0;
                        UpdatePopulation(colonyInfoDB, currentPopulation, id, newPop);
                    }
                }
                else
                {
                    growthRate = Adjusted(colony, GrowthPerTick(value));
                    // @todo: get external factors in population growth (or death)
                    newPop = (long)(value * (1.0 + growthRate));
                    if (newPop < 0)
                        newPop = 0;
                    UpdatePopulation(colonyInfoDB, currentPopulation, id, newPop);
                }
            }
        }

        /// <summary>
        /// Multi-faction phase 7a: growth × (0.5 + satisfaction/100), and none while the colony is short of food or water.
        /// </summary>
        internal static double Adjusted(Entity colony, double growth)
        {
            if (growth <= 0)
                return growth;
            if (ColonyNeeds.GrowthStopped(colony))
                return 0;
            return growth * ColonyNeeds.GrowthFactor(colony);
        }

        /// <summary>Days between population passes (<see cref="RunFrequency"/>).</summary>
        internal const double TickDays = 30;

        /// <summary>
        /// Growth for one 30-day tick, as a fraction. The Aurora rule is an annual percentage:
        /// 20 / (population in millions)^(1/3), capped at 10 % a year. It used to be applied to
        /// the raw head count as a fraction per tick, which grew a 500,000-person colony 25 %
        /// a month.
        /// </summary>
        internal static double GrowthPerTick(long population)
        {
            if (population <= 0)
                return 0;
            double annualPercent = 20.0 / Math.Pow(population / 1_000_000.0, 1.0 / 3.0);
            if (annualPercent > 10.0)
                annualPercent = 10.0;
            // Compounded: 365.25/30 ticks multiply to exactly (1 + annual rate) a year.
            return Math.Pow(1.0 + annualPercent / 100.0, TickDays / 365.25) - 1.0;
        }

        internal void ReCalcMaxPopulation(Entity colonyEntity)
        {
            if (!colonyEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB))
                return;
            if (!colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null)
                return;
            if (!colonyEntity.TryGetDataBlob<ColonyLifeSupportDB>(out var life))
                return;

            life.MaxPopulation = instancesDB.GetPopulationSupportValue(info.PlanetEntity);
        }

        private void UpdatePopulation(ColonyInfoDB colony ,Dictionary<int, long> population, int id, long newPopulation)
        {
            population[id] = newPopulation;
            
            colony.OwningEntity.Manager.Game.Events.Publish(
                Event.Create(
                    EventType.PopulationChanged,
                    colony.OwningEntity.StarSysDateTime,
                    $"{colony.OwningEntity.GetName(colony.OwningEntity.FactionOwnerID)} population is now {newPopulation}",
                    colony.OwningEntity.FactionOwnerID,
                    colony.OwningEntity.Manager.ManagerID,
                    colony.OwningEntity.Id
                    ));
        }

        public void Init(Game game)
        {
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            GrowPopulation(entity);
            Pulsar4X.Energy.ColonyPowerProcessor.Recalc(entity);
            Recruitment.Refresh(entity, entity.StarSysDateTime);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var colonies = manager.GetAllDataBlobsOfType<ColonyInfoDB>();

            foreach (var colony in colonies)
            {
                if(colony.OwningEntity != null)
                {
                    GrowPopulation(colony.OwningEntity);
                    // Life support follows the head count without waiting for the daily grid pass.
                    Pulsar4X.Energy.ColonyPowerProcessor.Recalc(colony.OwningEntity);
                    Recruitment.Refresh(colony.OwningEntity, colony.OwningEntity.StarSysDateTime);
                }
            }

            // Multi-faction phase 9: monthly unmet-demand check and fold-back, once per system.
            if (manager is StarSystem system && manager.Game != null)
                Pulsar4X.Factions.FactionSpawner.TickSystem(manager.Game, system, manager.StarSysDateTime);

            return colonies.Count;
        }

    }
}

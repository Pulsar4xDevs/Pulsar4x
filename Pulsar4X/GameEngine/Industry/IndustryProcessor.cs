using System;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Industry
{
    public class IndustryProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency
        {
            get { return TimeSpan.FromDays(1); }
        }

        public TimeSpan FirstRunOffset => TimeSpan.FromHours(3);

        public Type GetParameterType => typeof(IndustryAbilityDB);

        public void Init(Game game)
        {
            //unneeded.
        }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            // A station whose hold was shot away has nothing to work from.
            if (!entity.HasDataBlob<Pulsar4X.Storage.CargoStorageDB>())
                return;
            // The industry head first queues production toward the colony's warehouse minimums.
            Pulsar4X.Logistics.StockRules.QueueTowardMin(entity);
            // And recycles components above the warehouse IndustryMax.
            Pulsar4X.Logistics.StockRules.RecycleAboveIndustryMax(entity);
            // And sifts regolith above its warehouse IndustryMax (regolith answer 10).
            Sifting.QueueAboveIndustryMax(entity);
            IndustryTools.ConstructStuff(entity);
            Pulsar4X.Ships.Stations.ReleaseHulls(entity);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var entities = manager.GetAllEntitiesWithDataBlob<IndustryAbilityDB>();
            foreach (var entity in entities)
            {
                ProcessEntity(entity, deltaSeconds);
            }

            if (manager is StarSystem system && manager.Game != null)
                NpcGeoPlan.TickHolds(manager.Game, system);

            return entities.Count;

        }
    }
}
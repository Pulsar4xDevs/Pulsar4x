using System;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;

namespace Pulsar4X.Sensors;

public class SensorReflectionProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency => TimeSpan.FromHours(1);

    public TimeSpan FirstRunOffset => TimeSpan.FromMinutes(30);

    public Type GetParameterType => typeof(SensorProfileDB);

    public void Init(Game game)
    {
    }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.HasDataBlob<ColonyInfoDB>())
            SensorProfileTools.SetColonyEmissions(entity);
        if (!entity.HasDataBlob<PositionDB>())
            return;
        SensorProfileTools.UpdateReflectionProfile(entity.GetDataBlob<SensorProfileDB>(), SensorProfileTools.Illuminators(entity.Manager), entity.StarSysDateTime);
    }

    /// <summary>
    /// Every entity with a profile reflects the system's stars; the star list is found once per run. A colony's emissions
    /// follow its population and power (<see cref="SensorProfileTools.SetColonyEmissions"/>).
    /// </summary>
    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var illuminators = SensorProfileTools.Illuminators(manager);
        var entities = manager.GetAllEntitiesWithDataBlob<SensorProfileDB>();
        foreach(var entity in entities)
        {
            if (entity.HasDataBlob<ColonyInfoDB>())
                SensorProfileTools.SetColonyEmissions(entity);
            // Phase 6: an entity that has not moved meaningfully keeps its reflections (UpdateReflectionProfile, force false).
            if (entity.HasDataBlob<PositionDB>())
                SensorProfileTools.UpdateReflectionProfile(entity.GetDataBlob<SensorProfileDB>(), illuminators, entity.StarSysDateTime, force: false);
        }

        return entities.Count;
    }
}

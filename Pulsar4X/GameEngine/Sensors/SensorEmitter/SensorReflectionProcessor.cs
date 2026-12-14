using System;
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
        if (!entity.HasDataBlob<PositionDB>())
            return;
        SensorProfileTools.UpdateReflectionProfile(entity.GetDataBlob<SensorProfileDB>(), SensorProfileTools.Illuminators(entity.Manager), entity.StarSysDateTime);
    }

    /// <summary>Every entity with a profile reflects the system's stars; the star list is found once per run.</summary>
    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var illuminators = SensorProfileTools.Illuminators(manager);
        var entities = manager.GetAllEntitiesWithDataBlob<SensorProfileDB>();
        foreach(var entity in entities)
        {
            if (entity.HasDataBlob<PositionDB>())
                SensorProfileTools.UpdateReflectionProfile(entity.GetDataBlob<SensorProfileDB>(), illuminators, entity.StarSysDateTime);
        }

        return entities.Count;
    }
}

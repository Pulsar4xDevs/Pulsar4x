using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Sensors;

public static class SensorProfileTools
{

    public static void SetProfileDB(Entity parentEntity)
    {
        
        if (!parentEntity.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB))
        {
            sensorProfileDB = new SensorProfileDB();
            parentEntity.SetDataBlob<SensorProfileDB>(sensorProfileDB);
        }
        ComponentInstancesDB components = parentEntity.GetDataBlob<ComponentInstancesDB>();
        sensorProfileDB.EmittedEMSpectra.Clear();
        
        if (components.TryGetComponentsByAttribute<SensorSignatureAtb>(out var componentInstances))
        {
            foreach (var instance in componentInstances)
            {
                var atts = instance.GetAttributes();
                var sensorAtb = (SensorSignatureAtb)atts[typeof(SensorSignatureAtb)];
                var partWaveForm = sensorAtb.PartWaveForm;
                var partWaveFormMag = sensorAtb.PartWaveFormMag;
                
                var emdata = new EMData()
                {
                    SourceEntity = parentEntity,
                    Instance = instance, 
                    WaveForm = partWaveForm,
                    Magnitude = partWaveFormMag,
                };

                sensorProfileDB.EmittedEMSpectra.Add(emdata);
            }
        }
    }

    /// <summary>Reflections weaker than this, watts, are dropped.</summary>
    public const double MinReflected_W = 1;

    /// <summary>
    /// The entities whose light others reflect: the stars. A planet's own glow is tiny beside its star's, and looping over
    /// stars only keeps the reflection pass linear in the number of reflectors.
    /// </summary>
    public static List<Entity> Illuminators(EntityManager manager)
    {
        var stars = new List<Entity>();
        foreach (var star in manager.GetAllEntitiesWithDataBlob<StarInfoDB>())
        {
            if (star.HasDataBlob<SensorProfileDB>() && star.HasDataBlob<PositionDB>())
                stars.Add(star);
        }
        return stars;
    }

    /// <summary>
    /// Sets the starlight <paramref name="sensorProfileDB"/>'s entity reflects, from each of <paramref name="illuminators"/>:
    /// the star's flux at the entity, L / (4π d²) W/m², times the entity's albedo × cross section
    /// (<see cref="SensorProfileDB.ReflectionCoefficent"/>). That is the full-phase power, watts; the sensor applies the
    /// phase angle and its own distance (<see cref="SensorTools.AttenuatedForDistance"/>). Only this entity's list is changed.
    /// </summary>
    public static void UpdateReflectionProfile(SensorProfileDB sensorProfileDB, List<Entity> illuminators, DateTime atDateTime)
    {
        var entity = sensorProfileDB.OwningEntity;
        var position = entity.GetDataBlob<PositionDB>();

        sensorProfileDB.LastPositionOfReflectionSet = position.AbsolutePosition;
        sensorProfileDB.LastDatetimeOfReflectionSet = atDateTime;
        sensorProfileDB.ReflectedEMSpectra.Clear();

        double reflectionCoefficient = sensorProfileDB.ReflectionCoefficent;
        if (reflectionCoefficient <= 0)
            return;

        foreach (var star in illuminators)
        {
            if (star == entity)
                continue;
            double distance = position.GetDistanceTo_m(star.GetDataBlob<PositionDB>());
            foreach (var emitted in star.GetDataBlob<SensorProfileDB>().EmittedEMSpectra)
            {
                double reflected = SensorTools.AttenuationCalc(emitted.Magnitude, distance) * reflectionCoefficient;
                // Only when the entity is about as close as it is wide: it cannot send back more than the star puts out.
                reflected = Math.Min(reflected, emitted.Magnitude * sensorProfileDB.Reflectivity);
                if (reflected < MinReflected_W)
                    continue;
                sensorProfileDB.ReflectedEMSpectra.Add(new EMData()
                {
                    SourceEntity = star,
                    Instance = emitted.Instance,
                    WaveForm = emitted.WaveForm,
                    Magnitude = reflected,
                });
            }
        }
    }
}

using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;

namespace Pulsar4X.Energy;
using System;
using Pulsar4X.Orbital;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;


public class EnergyGenHotloopProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency => TimeSpan.FromHours(1);

    public TimeSpan FirstRunOffset => TimeSpan.FromSeconds(1);

    public Type GetParameterType => typeof(EnergyGenAbilityDB);
    public void Init(Game game)
    {
    }
    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var entities = manager.GetAllEntitiesWithDataBlob<EnergyGenAbilityDB>();
        foreach (var entity in entities)
        {
            // A ship destroyed earlier in this step keeps its datablobs until the next pulse;
            // running it here would book an energy interrupt that fires after they are gone.
            if (!entity.IsValid)
                continue;
            ProcessEntity(entity, deltaSeconds);
        }
        return entities.Count;
    }
    
    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (!entity.TryGetDataBlob<EnergyGenAbilityDB>(out var _energyGenDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        _energyGenDB.MaxOutputFromSolar = ComputeSolarMax(entity);

        // Launch leaves Output at 0 and never books an energy interrupt. One call starts that chain.
        // A ship that is already charging has a non-zero Output, so this does not book a second chain.
        if (_energyGenDB.Output == 0
            && _energyGenDB.TotalOutputMax > _energyGenDB.Demand
            && _energyGenDB.EnergyType != null
            && _energyGenDB.EnergyStored.TryGetValue(_energyGenDB.EnergyType.UniqueID, out double stored)
            && _energyGenDB.EnergyStoreMax.TryGetValue(_energyGenDB.EnergyType.UniqueID, out double storeMax)
            && stored < storeMax)
        {
            EnergyGenProcessor.EnergyGen(entity, entity.Manager.ManagerSubpulses.NextSafeInterruptTime);
        }
    }
    
    private static double ComputeSolarMax(Entity entity)
    {
        if (!entity.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        if (!entity.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        return SolarAt(entity.Manager!, position.AbsolutePosition, genDB.SolarPanels);
    }

    /// <summary>
    /// Sets MaxOutputFromSolar from the panels installed now, when the entity has a position.
    /// Used after a panel is installed or removed, so output does not wait for the hourly pass.
    /// </summary>
    internal static void RefreshSolar(Entity entity, EnergyGenAbilityDB genDB)
    {
        if (genDB.SolarPanels.Count == 0)
        {
            genDB.MaxOutputFromSolar = 0;
            return;
        }
        if (entity.Manager != null && entity.TryGetDataBlob<PositionDB>(out var position))
            genDB.MaxOutputFromSolar = SolarAt(entity.Manager, position.AbsolutePosition, genDB.SolarPanels);
    }

    /// <summary>
    /// Total kW the panels absorb at this position from every emitter in the manager.
    /// </summary>
    internal static double SolarAt(EntityManager manager, Vector3 absolutePosition, IEnumerable<EnergySolarGenerationAtb> panels)
    {
        double totalSolar = 0;
        List<EMData>? light = null;
        // The panels of a ship or colony are often several of one design, which make the same.
        EnergySolarGenerationAtb? last = null;
        double lastOutput = 0;

        foreach (var panelAtb in panels)
        {
            light ??= LightAt(manager, absolutePosition);
            if (!ReferenceEquals(panelAtb, last))
            {
                last = panelAtb;
                lastOutput = AbsorbedPower(panelAtb, light) * 0.001; // W to kW
            }
            totalSolar += lastOutput;
        }
        return totalSolar;
    }

    /// <summary>The light of every emitter that reaches this position at 100 W/m² or more.</summary>
    private static List<EMData> LightAt(EntityManager manager, Vector3 absolutePosition)
    {
        var light = new List<EMData>();
        foreach (var star in manager.GetAllEntitiesWithDataBlob<SensorProfileDB>())
        {
            if (!star.TryGetDataBlob<SensorProfileDB>(out var starProfile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            if (!star.TryGetDataBlob<PositionDB>(out var starPos)) throw new KeyNotFoundException(nameof(PositionDB));
            double distance = Vector3.Distance(absolutePosition, starPos.AbsolutePosition);
            if (distance <= 0) continue;

            // Emissions are watts, so the flux is W/m² (ignore under 100 W/m²).
            double factor = SensorTools.AttenuationFactor(distance);
            bool reaches = false;
            foreach (var emdat in starProfile.EmittedEMSpectra)
                if (emdat.Magnitude * factor >= 100) { reaches = true; break; }
            if (!reaches)
                foreach (var emdat in starProfile.TorchEmissions.Values)
                    if (emdat.Magnitude * factor >= 100) { reaches = true; break; }
            if (!reaches)
                foreach (var emdat in starProfile.ReflectedEMSpectra)
                    if (emdat.Magnitude * factor >= 100) { reaches = true; break; }
            if (reaches)
                light.AddRange(SensorTools.AttenuatedForDistanceList(starProfile, distance, 100));
        }
        return light;
    }
    
    /// <summary>What a panel makes of the light that reaches it.</summary>
    /// <param name="panelAtb">The solar panel.</param>
    /// <param name="light">
    /// All the light at the panel, W/m² for each waveform. It has to come in one call: layers in series share one current, so two
    /// lights together can make more than the sum of what each makes alone.
    /// </param>
    /// <returns>Total absorbed power in the flux's unit times m²: watts for W/m².</returns>
    public static double AbsorbedPower(EnergySolarGenerationAtb panelAtb, List<EMData> light)
        => panelAtb.Cells.Power(light) * panelAtb.Area_m2;
}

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
        List<List<EMData>>? light = null;

        foreach (var panelAtb in panels)
        {
            light ??= LightAt(manager, absolutePosition);
            double panelAbsorbed = 0;
            // The panels' output is W: kW is / 1000.
            foreach (var attenuated in light)
                panelAbsorbed += AbsorbedPower(panelAtb, attenuated) * 0.001;
            totalSolar += panelAbsorbed;
        }
        return totalSolar;
    }

    /// <summary>The light of each emitter that reaches this position at 100 W/m² or more, in the emitters' order.</summary>
    private static List<List<EMData>> LightAt(EntityManager manager, Vector3 absolutePosition)
    {
        var light = new List<List<EMData>>();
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
                light.Add(SensorTools.AttenuatedForDistanceList(starProfile, distance, 100));
        }
        return light;
    }
    
    /// <summary>
    /// What a panel makes of the light that reaches it: its area × the sum over the emissions of ∫ light(λ) × efficiency(λ) dλ.
    /// The light is a triangle whose area is the emission's magnitude (<see cref="SensorTools.SpectrumAt"/>), the efficiency a
    /// trapezium over the absorption band (<see cref="EnergySolarGenerationAtb.EfficiencyAt"/>). So it is all the light in the
    /// band, the most the panel could make, times an efficiency that is below 1 everywhere.
    /// </summary>
    /// <param name="panelAtb">The solar panel.</param>
    /// <param name="attenuatedEmissions">The light at the panel, W/m² for each waveform.</param>
    /// <returns>Total absorbed power in the flux's unit times m²: watts for W/m².</returns>
    public static double AbsorbedPower(EnergySolarGenerationAtb panelAtb, List<EMData> attenuatedEmissions)
    {
        double totalAbsorbed = 0.0;
        foreach (var emData in attenuatedEmissions)
            totalAbsorbed += emData.Magnitude * AbsorbedShare(panelAtb, emData.WaveForm);
        return totalAbsorbed * panelAtb.Area_m2;
    }

    /// <summary>
    /// The share, 0-1, of <paramref name="light"/>'s power that the panel turns into electricity. Exact: both curves are
    /// straight between their corners, so their product is a quadratic there, which two Gauss-Legendre points integrate
    /// without error. They lie inside each piece, so the steps in efficiency at the band's edges do no harm.
    /// </summary>
    static double AbsorbedShare(EnergySolarGenerationAtb panel, EMWaveForm light)
    {
        // All the light at one wavelength.
        if (light.WavelengthMax_nm <= light.WavelengthMin_nm)
            return panel.EfficiencyAt(light.WavelengthMin_nm);

        const double gaussPoint = 0.57735026918962576; // 1 / √3
        var band = panel.AbsorptionWaveformCapability;
        double from = Math.Max(light.WavelengthMin_nm, band.WavelengthMin_nm);
        double end = Math.Min(light.WavelengthMax_nm, band.WavelengthMax_nm);
        double share = 0;
        while (from < end)
        {
            // The next corner of either curve.
            double to = end;
            if (light.WavelengthAverage_nm > from) to = Math.Min(to, light.WavelengthAverage_nm);
            if (panel.FlatMin_nm > from) to = Math.Min(to, panel.FlatMin_nm);
            if (panel.FlatMax_nm > from) to = Math.Min(to, panel.FlatMax_nm);

            double middle = (from + to) / 2;
            double half = (to - from) / 2;
            double a = middle - half * gaussPoint;
            double b = middle + half * gaussPoint;
            share += half * (SensorTools.SpectrumAt(light, a) * panel.EfficiencyAt(a) + SensorTools.SpectrumAt(light, b) * panel.EfficiencyAt(b));
            from = to;
        }
        return share;
    }
}

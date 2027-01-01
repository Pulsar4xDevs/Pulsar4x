using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Sensors;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Energy;

public class EnergySolarGenerationAtb : IComponentDesignAttribute
{
    [JsonProperty]
    public string EnergyTypeID;

    [JsonProperty]
    public EMWaveForm AbsorptionWaveformCapability { get; internal set; }

    /// <summary>
    /// Efficiency over the flat top of the absorption band, percent. Nothing here caps it: the templates work it out from the
    /// efficiency tech's data, which nears its ceiling without reaching it, divided by more than 1 for the band's width.
    /// </summary>
    [JsonProperty]
    public double BestEfficiency { get; internal set; }

    /// <summary>Efficiency at the edges of the absorption band, percent. Outside the band it is 0.</summary>
    [JsonProperty]
    public double WorstEfficiency { get; internal set; }

    /// <summary>
    /// The share, 0-1, of the absorption band that works at <see cref="BestEfficiency"/>: the flat top of the trapezium. It
    /// reaches this share of the way from the ideal wavelength to each edge. 0 is a triangle.
    /// </summary>
    [JsonProperty]
    public double FlatTop { get; internal set; }

    public double Area_m2 { get; set; } // Panel surface area

    /// <summary>Where the flat top starts, nm.</summary>
    public double FlatMin_nm => AbsorptionWaveformCapability.WavelengthAverage_nm
        - FlatTop * (AbsorptionWaveformCapability.WavelengthAverage_nm - AbsorptionWaveformCapability.WavelengthMin_nm);

    /// <summary>Where the flat top ends, nm.</summary>
    public double FlatMax_nm => AbsorptionWaveformCapability.WavelengthAverage_nm
        + FlatTop * (AbsorptionWaveformCapability.WavelengthMax_nm - AbsorptionWaveformCapability.WavelengthAverage_nm);

    /// <param name="flatTop"><see cref="FlatTop"/>; a panel of the starting tech has 0.5.</param>
    public EnergySolarGenerationAtb(double peakWaveLength, double bandwidth, double bestEfficiency, double worstEfficiency, double area, double flatTop = 0.5)
    {
        EnergyTypeID = CoreIds.Electricity;
        Area_m2 = area;
        AbsorptionWaveformCapability = new EMWaveForm(peakWaveLength - bandwidth * 0.5,peakWaveLength, peakWaveLength + bandwidth * 0.5);
        BestEfficiency = bestEfficiency;
        WorstEfficiency = worstEfficiency;
        FlatTop = Math.Clamp(flatTop, 0, 1);
    }

    /// <summary>
    /// The panel's efficiency at a wavelength, as a fraction: <see cref="BestEfficiency"/> over the flat top, falling in a
    /// straight line to <see cref="WorstEfficiency"/> at the band's edges, and 0 outside the band or without one.
    /// </summary>
    public double EfficiencyAt(double wavelength_nm)
    {
        var band = AbsorptionWaveformCapability;
        if (band.WavelengthMax_nm <= band.WavelengthMin_nm || wavelength_nm < band.WavelengthMin_nm || wavelength_nm > band.WavelengthMax_nm)
            return 0;
        double slope = 0; // 0 on the flat top, 1 at an edge
        if (wavelength_nm < FlatMin_nm)
            slope = (FlatMin_nm - wavelength_nm) / (FlatMin_nm - band.WavelengthMin_nm);
        else if (wavelength_nm > FlatMax_nm)
            slope = (wavelength_nm - FlatMax_nm) / (band.WavelengthMax_nm - FlatMax_nm);
        return (BestEfficiency + (WorstEfficiency - BestEfficiency) * slope) * 0.01;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        // A colony's panels feed its grid; ColonyPowerProcessor reads the installed designs.
        if (parentEntity.HasDataBlob<ColonyInfoDB>())
            return;

        string resourceID = EnergyTypeID;
        ICargoable? energyCargoable = EnergyGenAbilityDB.FindEnergyType(parentEntity, resourceID);
        EnergyGenAbilityDB genDB;
        if (!parentEntity.HasDataBlob<EnergyGenAbilityDB>())
        {
            genDB = new EnergyGenAbilityDB(parentEntity.StarSysDateTime);
            genDB.EnergyType = energyCargoable;
            parentEntity.SetDataBlob(genDB);
        }
        else
        {
            if (!parentEntity.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
            genDB = energyGenAbilityDB;
            EnergyGenProcessor.CatchUp(parentEntity, genDB);

            if (genDB.EnergyType == null)
                genDB.EnergyType = energyCargoable;
            else if(genDB.EnergyType != energyCargoable)//this is just to reduce complexity. we can add this ability later.
                throw new Exception("PrimeEntity cannot use two different energy types");

        }
        
        genDB.SolarPanels.Add(this); 
        EnergyGenHotloopProcessor.RefreshSolar(parentEntity, genDB);
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (parentEntity.HasDataBlob<ColonyInfoDB>())
            return;
        if (!parentEntity.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB))
            return;
        EnergyGenProcessor.CatchUp(parentEntity, genDB);
        genDB.SolarPanels.Remove(this);
        // Recompute from the panels left now rather than at the next hourly pass.
        EnergyGenHotloopProcessor.RefreshSolar(parentEntity, genDB);
    }

    public string AtbName()
    {
        return "Energy Generation";
    }

    public string AtbDescription()
    {
        //string fuelName = StaticRefLib.StaticData.CargoGoods.GetAny(FuelType).Name;
        //return "Generates " + PowerOutputMax + " Mw, using: " + FuelUsedAtMax + "kg/s of ";// + fuelName;
        return "Generates energy from the sun";
    }
}
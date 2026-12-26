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
    /// Sensitivity at the ideal wavelength, lower is better, 0 is (imposible) best. should not be negitive.
    /// </summary>
    [JsonProperty]
    public double BestEfficiency { get; internal set; }//sensitivity at ideal wavelength

    /// <summary>
    /// The sensitivity at worst detectable wavelengths, lower is better, should be higher than BestSensitivity_W
    /// </summary>
    [JsonProperty]
    public double WorstEfficiency { get; internal set; } // sensitivity at worst detectable wavelengths
        

    public double Area_m2 { get; set; } // Panel surface area

    public EnergySolarGenerationAtb(double peakWaveLength, double bandwidth, double bestEfficiency, double worstEfficiency, double area)
    {
        EnergyTypeID = CoreIds.Electricity;
        Area_m2 = area;
        AbsorptionWaveformCapability = new EMWaveForm(peakWaveLength - bandwidth * 0.5,peakWaveLength, peakWaveLength + bandwidth * 0.5);
        BestEfficiency = bestEfficiency;
        WorstEfficiency = worstEfficiency;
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
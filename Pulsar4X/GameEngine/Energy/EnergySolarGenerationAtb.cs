using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Energy;

public class EnergySolarGenerationAtb : IComponentDesignAttribute
{
    [JsonProperty]
    public string EnergyTypeID;

    /// <summary>The cell layers and their coating: everything about the panel but its size.</summary>
    [JsonProperty]
    public SolarCellStack Cells { get; internal set; }

    public double Area_m2 { get; set; } // Panel surface area

    public EnergySolarGenerationAtb(SolarCellStack cells, double area)
    {
        EnergyTypeID = CoreIds.Electricity;
        Cells = cells;
        Area_m2 = area;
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
using System;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Slice 2 (docs/plans/thrumbrood.md, section 2): each organ is a real component on the creature. Every organ of every
/// creature has its own component design, made when the organ grows in and installed with
/// <see cref="Entity.AddComponent(ComponentInstance)"/>, so each attribute's install hook runs (solar panels join the
/// plant, the battery adds to the store, the thruster sets the thrust ability, the sensor joins the sensor ability).
/// Enlarging resizes that design's attribute in place, so the output follows the organ's mass. The creature keeps
/// the larva ship design; its mass stays hull + organs (<see cref="ThrumbroodGrowth.UpdateMass"/>).
/// </summary>
public static class ThrumbroodOrgans
{
    /// <summary>
    /// Installs the component of every organ that has none (a new organ, or a slice-1 save), then sizes every
    /// organ's component to its mass.
    /// </summary>
    public static void Sync(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances))
        {
            instances = new ComponentInstancesDB();
            creature.SetDataBlob(instances);
        }
        foreach (var organ in db.Organs)
        {
            if (!string.IsNullOrEmpty(organ.ComponentId) && instances.AllComponents.TryGetValue(organ.ComponentId, out var instance))
            {
                Resize(creature, instance.Design, organ.Mass_kg, settings);
                continue;
            }
            var design = NewDesign(creature, organ, settings);
            instance = new ComponentInstance(design);
            creature.AddComponent(instance);
            organ.ComponentId = instance.UniqueID;
        }
    }

    /// <summary>The installed component of an organ, or null.</summary>
    public static ComponentInstance? ComponentOf(Entity creature, ThrumbroodOrgan organ)
    {
        if (string.IsNullOrEmpty(organ.ComponentId) || !creature.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return null;
        return instances.AllComponents.TryGetValue(organ.ComponentId, out var instance) ? instance : null;
    }

    /// <summary>A new design for one organ, sized to its mass. The organ's template picks the attribute.</summary>
    static ComponentDesign NewDesign(Entity creature, ThrumbroodOrgan organ, ThrumbroodSettings settings)
    {
        settings.OrganTemplates.TryGetValue(organ.Id, out var templateId);
        var design = new ComponentDesign
        {
            UniqueID = "thrumbrood-" + creature.Id + "-" + organ.Id, // an organ grows in once per creature
            Name = "Thrumbrood " + organ.Id,
            TemplateID = templateId ?? "",
            TemplateName = organ.Id,
            ComponentType = "Thrumbrood Organ",
            CargoTypeID = "general-storage",
            ComponentMountType = ComponentMountType.ShipComponent,
            IndustryTypeID = "",
            Description = "A Thrumbrood organ, grown, not built",
            DesignVersion = 1, // grown, never researched: not a prototype
        };
        double mass = organ.Mass_kg;
        IComponentDesignAttribute attribute = templateId switch
        {
            "solarArray" => new EnergySolarGenerationAtb(settings.SolarPeakWavelength_nm, settings.SolarBandwidth_nm,
                settings.SolarBestEfficiency_pct, settings.SolarWorstEfficiency_pct, mass * settings.SolarArea_m2PerKg),
            "battery-bank" => new EnergyStoreAtb("electricity", StoreKJ(mass, settings), StoreKW(mass, settings), StoreKW(mass, settings),
                settings.StoreEfficiency),
            "ion-engine" => IonDrive(mass, settings),
            "passive-sensor" => new SensorReceiverAtb(settings.SensorPeakWavelength_nm, settings.SensorBandwidth_nm,
                SensorBest_W(mass, settings), 10 * SensorBest_W(mass, settings), 1, 3600),
            ThrumbroodSettings.MandiblesTemplate => new ThrumbroodMandiblesAtb(Bite(mass, settings)),
            _ => new ThrumbroodOrganAtb(organ.Id),
        };
        design.AttributesByType[attribute.GetType()] = attribute;
        SetMass(design, mass, settings);
        return design;
    }

    /// <summary>
    /// Sizes an installed organ's design to <paramref name="mass"/>: solar area, battery capacity and rates, sensor
    /// sensitivity and bite rate follow the mass. The ion drive keeps the thrust it grew in with (its thrust ability
    /// sums thrust at install and has no uninstall, which is Movement code).
    /// </summary>
    static void Resize(Entity creature, ComponentDesign design, double mass, ThrumbroodSettings settings)
    {
        // The install made the plant (EnergyGenAbilityDB); the energy so far is banked before the size changes.
        creature.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB);
        if (design.TryGetAttribute<EnergySolarGenerationAtb>(out var solar) && solar.Area_m2 != mass * settings.SolarArea_m2PerKg)
        {
            if (genDB != null)
                EnergyGenProcessor.CatchUp(creature, genDB);
            solar.Area_m2 = mass * settings.SolarArea_m2PerKg;
            if (genDB != null)
                EnergyGenHotloopProcessor.RefreshSolar(creature, genDB);
        }
        if (design.TryGetAttribute<EnergyStoreAtb>(out var store) && store.MaxStore != StoreKJ(mass, settings))
        {
            double capacity = StoreKJ(mass, settings);
            if (genDB != null)
            {
                EnergyGenProcessor.CatchUp(creature, genDB);
                genDB.AddStoreRates(store, -1);
                genDB.EnergyStoreMax.TryGetValue(store.EnergyTypeID, out double max);
                genDB.EnergyStoreMax[store.EnergyTypeID] = max + capacity - store.MaxStore;
            }
            store.MaxStore = capacity;
            store.MaxCharge_kW = StoreKW(mass, settings);
            store.MaxDischarge_kW = StoreKW(mass, settings);
            genDB?.AddStoreRates(store, +1);
        }
        if (design.TryGetAttribute<SensorReceiverAtb>(out var sensor))
        {
            sensor.BestSensitivity_kW = SensorBest_W(mass, settings) * 0.001;
            sensor.WorstSensitivity_kW = 10 * sensor.BestSensitivity_kW;
        }
        if (design.TryGetAttribute<ThrumbroodMandiblesAtb>(out var mandibles))
            mandibles.Bite_kgPerDay = Bite(mass, settings);
        SetMass(design, mass, settings);
    }

    static void SetMass(ComponentDesign design, double mass, ThrumbroodSettings settings)
    {
        design.MassPerUnit = (long)Math.Round(mass);
        design.VolumePerUnit = mass / settings.Density_kgm3;
        design.Density = settings.Density_kgm3;
    }

    static double StoreKJ(double mass, ThrumbroodSettings settings) => mass * settings.StoreKJPerKg;

    static double StoreKW(double mass, ThrumbroodSettings settings) => StoreKJ(mass, settings) * settings.StoreCRate / 3600;

    static double SensorBest_W(double mass, ThrumbroodSettings settings)
    {
        double area = mass * settings.SensorArea_m2PerKg;
        return settings.SensorSensitivity_Wm4 / (area * area);
    }

    static double Bite(double mass, ThrumbroodSettings settings)
        => settings.NewOrganMass_kg > 0 ? settings.AsteroidBite_kgPerDay * mass / settings.NewOrganMass_kg : 0;

    /// <summary>As the ion-engine template: burn = mass × rate, thrust = ve × burn, power = thrust × ve / (2 × efficiency).</summary>
    static NewtonionThrustAtb IonDrive(double mass, ThrumbroodSettings settings)
    {
        double burn = mass * settings.IonFuelBurn_kgPerSPerKg;
        double thrust = settings.IonExhaustVelocity_ms * burn;
        double power_kW = settings.IonEfficiency > 0 ? thrust * settings.IonExhaustVelocity_ms / (2 * settings.IonEfficiency) / 1000 : 0;
        return new NewtonionThrustAtb(settings.IonExhaustVelocity_ms, settings.IonFuelType, burn, power_kW);
    }

    /// <summary>Total bite of the creature's installed mandibles, kg a day.</summary>
    public static double BitePerDay(Entity creature)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            || !instances.TryGetComponentsByAttribute<ThrumbroodMandiblesAtb>(out var parts))
            return 0;
        return parts.Sum(p => p.Design.GetAttribute<ThrumbroodMandiblesAtb>().Bite_kgPerDay);
    }

    /// <summary>The creature's installed solar organs.</summary>
    public static EnergySolarGenerationAtb[] SolarPanels(Entity creature)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            || !instances.TryGetComponentsByAttribute<EnergySolarGenerationAtb>(out var parts))
            return Array.Empty<EnergySolarGenerationAtb>();
        return parts.Select(p => p.Design.GetAttribute<EnergySolarGenerationAtb>()).ToArray();
    }
}

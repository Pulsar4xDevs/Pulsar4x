using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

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
    /// Marks lost every organ whose component is gone (<see cref="MarkLost"/>) and installs the component of every organ that has
    /// none (a new organ, or a slice-1 save), at the organ's mass. A lost organ is skipped, and so is the carapace, which is the
    /// body's armour (slice B). Living organs are not resized here: that waits for the next growth step
    /// (<see cref="ThrumbroodBody.Step"/>). Returns true when an organ was newly marked lost.
    /// </summary>
    public static bool Sync(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances))
        {
            instances = new ComponentInstancesDB();
            creature.SetDataBlob(instances);
        }
        bool newlyLost = MarkLost(creature, db);
        // Item 72: if an ion-drive metamorphosed into plasma-drive, uninstall its old component before syncing the new one.
        string oldIonDesignId = "thrumbrood-" + creature.Id + "-" + ThrumbroodGrowth.IonDrive;
        if (db.Organs.All(o => o.Id != ThrumbroodGrowth.IonDrive))
        {
            var staleIon = instances.AllComponents.Values.FirstOrDefault(c => c.Design.UniqueID == oldIonDesignId);
            if (staleIon != null)
            {
                creature.RemoveComponent(staleIon);
                RefreshThrust(creature);
            }
        }
        foreach (var organ in db.Organs)
        {
            if (organ.Lost || organ.Id == ThrumbroodBody.Carapace)
                continue;
            if (!string.IsNullOrEmpty(organ.ComponentId) && instances.AllComponents.ContainsKey(organ.ComponentId))
                continue;
            var design = NewDesign(creature, organ, settings);
            var instance = new ComponentInstance(design);
            creature.AddComponent(instance);
            organ.ComponentId = instance.UniqueID;
        }
        return newlyLost;
    }

    /// <summary>Sizes every living organ's installed component to the organ's mass (a growth step).</summary>
    internal static void ResizeAll(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)
    {
        foreach (var organ in db.Organs)
        {
            if (!organ.Lost && ComponentOf(creature, organ) is { } instance)
                Resize(creature, instance, organ.Id, organ.Mass_kg, settings);
        }
        RefreshThrust(creature);
    }

    /// <summary>
    /// Sets the creature's thrust ability to the sum of its installed drive organs. The engine's thrust attribute adds its
    /// thrust at install and takes nothing off at uninstall (Movement code, left as it is for every other ship), so a resized,
    /// lost or regrown drive organ would otherwise keep, or double, the thrust it grew in with. Worked out from the parts, so
    /// nothing is counted twice however often it runs. Fuel and Δv are left to the engine.
    /// </summary>
    internal static void RefreshThrust(Entity creature)
    {
        if (!creature.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || !creature.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return;
        double burn = 0, newtons = 0, power = 0;
        if (instances.TryGetComponentsByAttribute<NewtonionThrustAtb>(out var drives))
            foreach (var drive in drives)
            {
                var atb = drive.Design.GetAttribute<NewtonionThrustAtb>();
                burn += atb.FuelBurnRate;
                newtons += atb.ExhaustVelocity * atb.FuelBurnRate;
                power += atb.PowerDraw_kW;
            }
        thrust.FuelBurnRate = burn;
        thrust.ThrustInNewtons = newtons;
        thrust.PowerDraw_kW = power;
    }

    /// <summary>
    /// Marks <see cref="ThrumbroodOrgan.Lost"/> every organ that had a component which is no longer on the creature (shot off).
    /// An organ with no component id yet is not lost: it is still to be installed. Returns true when one was newly marked.
    /// </summary>
    public static bool MarkLost(Entity creature, ThrumbroodDB db)
    {
        creature.TryGetDataBlob<ComponentInstancesDB>(out var instances);
        bool any = false;
        foreach (var organ in db.Organs)
        {
            if (organ.Lost || string.IsNullOrEmpty(organ.ComponentId) || organ.Id == ThrumbroodBody.Carapace)
                continue;
            if (instances != null && instances.AllComponents.ContainsKey(organ.ComponentId))
                continue;
            organ.Lost = true;
            any = true;
        }
        return any;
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
        foreach (var attribute in Attributes(organ, mass, settings))
            design.AttributesByType[attribute.GetType()] = attribute;
        SetMass(design, organ.Id, mass, settings);
        return design;
    }

    /// <summary>The attributes an organ of this kind and mass carries. The organ's template picks them.</summary>
    static List<IComponentDesignAttribute> Attributes(ThrumbroodOrgan organ, double mass, ThrumbroodSettings settings)
    {
        settings.OrganTemplates.TryGetValue(organ.Id, out var templateId);
        switch (templateId)
        {
            case "solarArray":
                var solar = new List<IComponentDesignAttribute>
                {
                    new EnergySolarGenerationAtb(settings.SolarPeakWavelength_nm, settings.SolarBandwidth_nm,
                        settings.SolarBestEfficiency_pct, settings.SolarWorstEfficiency_pct, mass * settings.SolarArea_m2PerKg),
                };
                if (organ.Id == "solar-skin") // Q3: the larva's small biomass store
                    solar.Add(new CargoStorageAtb(BiomassStore, mass * settings.SkinStore_m3PerKg));
                return solar;
            case "general-cargo-hold": // the gut, the main store
                return new List<IComponentDesignAttribute> { new CargoStorageAtb(BiomassStore, mass * settings.GutStore_m3PerKg) };
            case "railgun": // the spine launcher: a kinetic gun throwing chitin spines, reloaded from the chitin in the stores
                return new List<IComponentDesignAttribute>
                {
                    new GenericWeaponAtb(1, 1, 1, 1),
                    new KineticWeaponAtb("Spine", settings.ChitinId, settings.SpineSlugMass_kg, settings.SpineMuzzle_ms, settings.SpineCaliber_mm,
                        1, settings.SpineCycle_s, SpineMagazine(mass, settings), settings.SpineReload_s, settings.SpineDispersion_mrad, settings.SpineChargeEfficiency,
                        settings.SpineRange_m),
                };
            case "point-defence-mount": // the heat vents: they fire at incoming missiles on their own
                return new List<IComponentDesignAttribute> { HeatVents(mass, settings) };
            case "laser-weapon": // the resonance crown
                return new List<IComponentDesignAttribute>
                {
                    new GenericWeaponAtb(5, 1, 5, 1),
                    new GenericBeamWeaponAtb(settings.CrownRange_m, settings.CrownWavelength_nm, mass * settings.CrownJoules_perKg,
                        settings.CrownAperture_m, 1),
                    new PowerConsumerAtb(mass * settings.CrownDraw_kWPerKg, 2),
                };
            case "battery-bank":
                return new List<IComponentDesignAttribute>
                {
                    new EnergyStoreAtb("electricity", StoreKJ(mass, settings), StoreKW(mass, settings), StoreKW(mass, settings), settings.StoreEfficiency),
                };
            case "ion-engine":
                return new List<IComponentDesignAttribute> { IonDrive(mass, settings) };
            case "plasma-engine":
                return new List<IComponentDesignAttribute> { PlasmaDrive(mass, settings) };
            case "passive-sensor": // the sensor pits: a passive sensor and the creature's fire control
                return new List<IComponentDesignAttribute>
                {
                    new SensorReceiverAtb(settings.SensorPeakWavelength_nm, settings.SensorBandwidth_nm,
                        SensorBest_W(mass, settings), 10 * SensorBest_W(mass, settings), 1, 3600),
                    new BeamFireControlAtbDB(FireControlRange(mass, settings), (int)settings.FireControlTracking_ms),
                };
            case ThrumbroodSettings.MandiblesTemplate:
                return new List<IComponentDesignAttribute> { new ThrumbroodMandiblesAtb(Bite(mass, settings)) };
            case "jump-drive": // slice D: the jump organ, grown once the faction ate a jump drive
                return new List<IComponentDesignAttribute> { JumpOrgan(mass, settings) };
            case "reactor": // slice D: the reactor organ, a cell burning biomass from the stores
                return new List<IComponentDesignAttribute> { ReactorOrgan(mass, settings) };
            default:
                return new List<IComponentDesignAttribute> { new ThrumbroodOrganAtb(organ.Id) };
        }
    }

    /// <summary>
    /// Sizes an installed organ's design to <paramref name="mass"/>: solar area, battery capacity and rates, sensor
    /// sensitivity, bite rate and the ion drive's burn, thrust and power follow the mass. The drive's change reaches the
    /// thrust ability through <see cref="RefreshThrust"/>, at the end of <see cref="ResizeAll"/>.
    /// </summary>
    static void Resize(Entity creature, ComponentInstance instance, string organId, double mass, ThrumbroodSettings settings)
    {
        var design = instance.Design;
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
            sensor.BestSensitivity_W = SensorBest_W(mass, settings);
            sensor.WorstSensitivity_W = 10 * sensor.BestSensitivity_W;
        }
        if (design.TryGetAttribute<ThrumbroodMandiblesAtb>(out var mandibles))
            mandibles.Bite_kgPerDay = Bite(mass, settings);
        if (design.TryGetAttribute<CargoStorageAtb>(out var hold))
        {
            hold.MaxVolume = mass * (organId == "solar-skin" ? settings.SkinStore_m3PerKg : settings.GutStore_m3PerKg);
            if (creature.HasDataBlob<CargoStorageDB>())
                StorageSpaceProcessor.RecalcVolumeCapacityAndRates(creature); // as a refit does
        }
        if (design.TryGetAttribute<BeamFireControlAtbDB>(out var fireControl))
            fireControl.Range = FireControlRange(mass, settings);
        if (design.TryGetAttribute<KineticWeaponAtb>(out var spine))
            spine.MagazineRounds = SpineMagazine(mass, settings);
        if (design.HasAttribute<PointDefenceAtb>())
            design.AttributesByType[typeof(PointDefenceAtb)] = HeatVents(mass, settings);
        if (design.TryGetAttribute<NewtonionThrustAtb>(out var drive))
        {
            var sized = organId == ThrumbroodGrowth.PlasmaDrive ? PlasmaDrive(mass, settings) : IonDrive(mass, settings);
            drive.ExhaustVelocity = sized.ExhaustVelocity;
            drive.FuelBurnRate = sized.FuelBurnRate;
            drive.PowerDraw_kW = sized.PowerDraw_kW;
        }
        if (design.TryGetAttribute<GenericBeamWeaponAtb>(out var crown))
            crown.Energy = (int)(mass * settings.CrownJoules_perKg);
        // The jump organ's and the reactor organ's installs are symmetric: out at the old size, in at the new.
        if (design.TryGetAttribute<JumpDriveAtb>(out var jump) && jump.MaxJumpMass_kg != JumpOrgan(mass, settings).MaxJumpMass_kg)
        {
            jump.OnComponentUninstallation(creature, instance);
            design.AttributesByType[typeof(JumpDriveAtb)] = JumpOrgan(mass, settings);
            design.GetAttribute<JumpDriveAtb>().OnComponentInstallation(creature, instance);
        }
        if (design.TryGetAttribute<EnergyGenerationAtb>(out var reactor) && reactor.PowerOutputMax != ReactorOrgan(mass, settings).PowerOutputMax)
        {
            reactor.OnComponentUninstallation(creature, instance);
            design.AttributesByType[typeof(EnergyGenerationAtb)] = ReactorOrgan(mass, settings);
            design.GetAttribute<EnergyGenerationAtb>().OnComponentInstallation(creature, instance);
        }
        SetMass(design, organId, mass, settings);
    }

    static void SetMass(ComponentDesign design, string organId, double mass, ThrumbroodSettings settings)
    {
        design.MassPerUnit = (long)Math.Round(mass);
        design.VolumePerUnit = mass / settings.Density_kgm3;
        design.Density = settings.Density_kgm3;
        SetResources(design, organId, mass, settings);
    }

    /// <summary>
    /// The organ's materials: its chitin share (<see cref="ThrumbroodSettings.OrganChitinShare"/>) of chitin, the rest tissue.
    /// The damage engine builds the organ's structure from these resources' PartMats.
    /// </summary>
    static void SetResources(ComponentDesign design, string organId, double mass, ThrumbroodSettings settings)
    {
        double share = settings.OrganChitinShare.TryGetValue(organId, out var s) ? s : settings.DefaultChitinShare;
        long total = (long)Math.Round(mass);
        long chitin = Math.Clamp((long)Math.Round(mass * share), 0, total);
        design.ResourceCosts = new Dictionary<string, long>();
        if (chitin > 0)
            design.ResourceCosts[settings.ChitinId] = chitin;
        if (total - chitin > 0)
            design.ResourceCosts[settings.TissueId] = total - chitin;
    }

    /// <summary>The cargo type of the biomass stores (the skin's and the gut's holds).</summary>
    const string BiomassStore = "general-storage";

    /// <summary>The fire control's lock range in whole thousands of km (its unit), at least 1.</summary>
    static int FireControlRange(double mass, ThrumbroodSettings settings)
        => Math.Max(1, (int)Math.Round(mass * settings.FireControlRange_mPerKg / 1e6));

    static int SpineMagazine(double mass, ThrumbroodSettings settings) => Math.Max(1, (int)(mass * settings.SpineMagazine_perKg));

    static PointDefenceAtb HeatVents(double mass, ThrumbroodSettings settings)
        => new(settings.VentRange_m, settings.VentTracking_ms, mass * settings.VentShots_perSPerKg, settings.VentEffectiveness, false);

    static double StoreKJ(double mass, ThrumbroodSettings settings) => mass * settings.StoreKJPerKg;

    static double StoreKW(double mass, ThrumbroodSettings settings) => StoreKJ(mass, settings) * settings.StoreCRate / 3600;

    static double SensorBest_W(double mass, ThrumbroodSettings settings)
    {
        double area = mass * settings.SensorArea_m2PerKg;
        return settings.SensorSensitivity_W / area;
    }

    static double Bite(double mass, ThrumbroodSettings settings)
        => settings.NewOrganMass_kg > 0 ? settings.AsteroidBite_kgPerDay * mass / settings.NewOrganMass_kg : 0;

    static JumpDriveAtb JumpOrgan(double mass, ThrumbroodSettings settings)
        => new(mass * settings.JumpOrgan_MaxMassPerKg, "electricity", settings.JumpOrgan_EnergyPerTonne_kJ);

    /// <summary>A cell (tank-fed) burning biomass from the stores: kW = mass × rate, biomass kg/s = kW × kg/kWh / 3600.</summary>
    static EnergyGenerationAtb ReactorOrgan(double mass, ThrumbroodSettings settings)
    {
        double kW = mass * settings.ReactorOrgan_kWPerKg;
        return new EnergyGenerationAtb(settings.BiomassId, kW * settings.ReactorOrgan_BiomassKgPerKWh / 3600, "electricity", kW, 0, 0, 1);
    }

    /// <summary>As the ion-engine template: burn = mass × rate, thrust = ve × burn, power = thrust × ve / (2 × efficiency).</summary>
    static NewtonionThrustAtb IonDrive(double mass, ThrumbroodSettings settings)
    {
        double burn = mass * settings.IonFuelBurn_kgPerSPerKg;
        double thrust = settings.IonExhaustVelocity_ms * burn;
        double power_kW = settings.IonEfficiency > 0 ? thrust * settings.IonExhaustVelocity_ms / (2 * settings.IonEfficiency) / 1000 : 0;
        return new NewtonionThrustAtb(settings.IonExhaustVelocity_ms, settings.IonFuelType, burn, power_kW);
    }

    /// <summary>Item 72: grown-stage plasma drive organ: lower exhaust velocity, higher thrust per kW, higher biomass burn.</summary>
    static NewtonionThrustAtb PlasmaDrive(double mass, ThrumbroodSettings settings)
    {
        double burn = mass * settings.PlasmaFuelBurn_kgPerSPerKg;
        double thrust = settings.PlasmaExhaustVelocity_ms * burn;
        double power_kW = settings.PlasmaEfficiency > 0 ? thrust * settings.PlasmaExhaustVelocity_ms / (2 * settings.PlasmaEfficiency) / 1000 : 0;
        return new NewtonionThrustAtb(settings.PlasmaExhaustVelocity_ms, settings.PlasmaFuelType, burn, power_kW);
    }

    /// <summary>Electrical power drawn per kg of a drive organ, kW/kg.</summary>
    public static double DrivePowerKWPerKg(string organId, ThrumbroodSettings settings)
    {
        if (organId == ThrumbroodGrowth.IonDrive)
            return IonDrive(1, settings).PowerDraw_kW;
        if (organId == ThrumbroodGrowth.PlasmaDrive)
            return PlasmaDrive(1, settings).PowerDraw_kW;
        return 0;
    }

    /// <summary>Total electrical power drawn by the creature's living drive organs, kW.</summary>
    public static double DrivePowerKW(ThrumbroodDB db, ThrumbroodSettings settings)
        => db.Organs.Where(o => !o.Lost).Sum(o => o.Mass_kg * DrivePowerKWPerKg(o.Id, settings));

    /// <summary>Design power capacity at 1 AU solar + full reactor organ, kW, used to size wings and reactor during growth.</summary>
    public static double DesignPowerCapKW(ThrumbroodDB db, ThrumbroodSettings settings)
    {
        double solar = db.Organs.Where(o => !o.Lost && (o.Id == ThrumbroodGrowth.SolarSkin || o.Id == ThrumbroodGrowth.SolarWings)).Sum(o => o.Mass_kg);
        double reactor = db.Organs.Where(o => !o.Lost && o.Id == ThrumbroodGrowth.ReactorOrgan).Sum(o => o.Mass_kg);
        return solar * settings.SolarTargetOutput_kWPerKg + reactor * settings.ReactorOrgan_kWPerKg;
    }

    /// <summary>
    /// Item 72: share of nameplate thrust (0..1) the creature's live power plant can supply right now (solar at current distance
    /// plus reactor organ while biomass is in the hold, minus other must-run loads). Matches <see cref="LowThrustSpiralProcessor"/>.
    /// </summary>
    public static double PowerThrottle(Entity creature)
    {
        if (!creature.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || !(thrust.PowerDraw_kW > 0))
            return 1;
        if (!creature.TryGetDataBlob<EnergyGenAbilityDB>(out var energy) || energy.EnergyType == null)
            return 0;
        double spiralDemand = creature.TryGetDataBlob<LowThrustSpiralDB>(out var spiral) ? spiral.DriveDemand_kW : 0;
        double others = Math.Max(0, energy.Demand - spiralDemand);
        double available = Math.Max(0, energy.TotalOutputMax - others);
        return Math.Clamp(available / thrust.PowerDraw_kW, 0, 1);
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

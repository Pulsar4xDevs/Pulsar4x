using System;
using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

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
        // A colony's emissions come from its population and power, not from its installations' own signatures.
        if (parentEntity.HasDataBlob<ColonyInfoDB>())
        {
            SetColonyEmissions(parentEntity);
            return;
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

    /// <summary>
    /// A ship's albedo: its armour's <see cref="ArmorBlueprint.Albedo"/>, or <see cref="SensorProfileDB.DefaultReflectivity"/>
    /// for a design with no armour. A design has one armour today; per-zone armour would be area-weighted here.
    /// This is the stealth hook: a low-albedo coating tech or a faction multiplier would scale the result here, the one
    /// place a ship's reflectivity is set (at build and at refit). See docs/plans/sensor-rework.md, phase 2.
    /// </summary>
    public static double ShipAlbedo(ShipDesign design)
    {
        var armor = design.Armor.type;
        if (armor == null)
            return SensorProfileDB.DefaultReflectivity;
        return armor.Albedo;
    }

    /// <summary>Total energy use per colonist, watts (homes, transport, industry): turned into waste heat.</summary>
    public const double ColonyPowerPerPerson_W = 10_000;

    /// <summary>Share of a colony's waste heat that leaves as visible light (lamps, lit windows, flares).</summary>
    public const double ColonyVisibleShare = 0.01;

    /// <summary>Share of a colony's waste heat that leaves as radio (communications, radar, leakage).</summary>
    public const double ColonyRadioShare = 0.0001;

    /// <summary>
    /// Fuel a production line burns (furnaces, kilns, smelters, reactions) per unit of the electricity it draws, as heat.
    /// A stand-in: recipes give only their electrical job energy (EnergyCost, kWh, spent inside the line's draw) and do
    /// not say which inputs are burnt rather than built in, nor their heating value. Real heavy industry takes most of its
    /// energy from fuel, about three times its electricity, so a line's heat is its draw plus three times its draw.
    /// Replace with the recipes' own fuel energy if they ever carry it.
    /// </summary>
    public const double ProcessFuelFactor = 3;

    /// <summary>Temperature of a colony's waste heat, kelvin. Its IR peaks near 10 µm.</summary>
    public const double ColonyWasteHeat_K = 300;

    /// <summary>
    /// Sets a colony's emissions from its population and its installations (<see cref="ColonyHeat_W"/>). Nearly all of it
    /// is IR waste heat at <see cref="ColonyWasteHeat_K"/>, plus <see cref="ColonyVisibleShare"/> as visible light (city
    /// lights) and <see cref="ColonyRadioShare"/> as radio. Replaces the whole emitted list; run on each installation and
    /// hourly by <see cref="SensorReflectionProcessor"/>, as population and power change. Quieter military facilities
    /// come later.
    /// </summary>
    public static void SetColonyEmissions(Entity colony)
    {
        if (!colony.TryGetDataBlob<SensorProfileDB>(out var profile))
        {
            profile = new SensorProfileDB();
            colony.SetDataBlob(profile);
        }
        profile.EmittedEMSpectra.Clear();

        double power_W = ColonyHeat_W(colony);
        if (power_W <= 0)
            return;

        double peak = SensorTools.StarPeakWavelengthNm(ColonyWasteHeat_K - 273.15);
        // A blackbody's spectrum is wide: from about half its peak wavelength to several times it.
        Add(new EMWaveForm(peak * 0.5, peak, peak * 3), power_W);
        Add(new EMWaveForm(400, 555, 700), power_W * ColonyVisibleShare);
        Add(new EMWaveForm(1e7, 1e8, 1e10), power_W * ColonyRadioShare); // 1 cm to 10 m

        void Add(EMWaveForm waveForm, double magnitude_W)
        {
            profile.EmittedEMSpectra.Add(new EMData()
            {
                SourceEntity = colony,
                WaveForm = waveForm,
                Magnitude = magnitude_W,
            });
        }
    }

    /// <summary>
    /// A colony's waste heat, watts. Every watt of energy the colony uses ends as heat once:
    /// <list type="bullet">
    /// <item>people × <see cref="ColonyPowerPerPerson_W"/> (homes, transport). This includes household power, so the
    /// grid's life-support line (the survival share of it) is not added again;</item>
    /// <item>each other grid line's current draw (<see cref="ColonyPowerConsumer.Draw_kW"/>: a busy facility its
    /// nameplate, an idle one a fifth of it), scaled by how much of its tier's demand the grid meets. A production line's
    /// draw is counted here once, with the rest of its design's installations;</item>
    /// <item>production lines (factories, refineries, shipyards) also burn fuel: <see cref="ProcessFuelFactor"/> × their
    /// draw, so it follows the line's work;</item>
    /// <item>the grid's transmission loss on what it serves, served × (1/grid efficiency - 1);</item>
    /// <item>each fuel plant's own loss, output × (1/η - 1), with the plants run at the share of their output the demand
    /// takes.</item>
    /// </list>
    /// The plants' electric output is not counted on its own: it is the consumers' draw plus the grid loss.
    /// </summary>
    public static double ColonyHeat_W(Entity colony)
    {
        double people = 0;
        foreach (var count in colony.GetDataBlob<ColonyInfoDB>().Population.Values)
            people += count;
        double heat_W = people * ColonyPowerPerPerson_W;
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var grid))
            return heat_W;

        colony.TryGetDataBlob<ComponentInstancesDB>(out var instances);
        var productionDesigns = new HashSet<string>();
        if (instances != null && colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
        {
            foreach (var lineId in industry.ProductionLines.Keys)
            {
                if (instances.AllComponents.TryGetValue(lineId, out var facility))
                    productionDesigns.Add(facility.Design.UniqueID);
            }
        }
        double served_W = 0;
        foreach (var consumer in grid.Consumers)
        {
            double share = grid.TierSatisfaction.TryGetValue(consumer.Tier, out var met) ? Math.Clamp(met, 0, 1) : 1;
            double draw_W = consumer.Draw_kW * share * 1000;
            served_W += draw_W;
            if (consumer.DesignId == ColonyPowerProcessor.LifeSupportLineId)
                continue; // inside the people's figure
            heat_W += draw_W;
            if (productionDesigns.Contains(consumer.DesignId))
                heat_W += draw_W * ProcessFuelFactor;
        }
        if (grid.GridEfficiency > 0 && grid.GridEfficiency < 1)
            heat_W += served_W * (1 / grid.GridEfficiency - 1);

        double plantLoad = grid.Delivered_kW > 0 ? Math.Clamp(grid.Demand_kW / grid.Delivered_kW, 0, 1) : 0;
        if (plantLoad > 0 && instances != null)
        {
            foreach (var plant in grid.Plants)
            {
                if (plant.Kind != ColonyPowerPlantKind.Fuel || plant.Output_kW <= 0)
                    continue;
                foreach (var (design, _) in instances.DesignsAndComponentCount)
                {
                    if (design.UniqueID == plant.DesignId && design.TryGetAttribute<PowerPlantAtb>(out var atb) && atb.Efficiency > 0)
                        heat_W += plant.Output_kW * plantLoad * (1 / atb.Efficiency - 1) * 1000;
                }
            }
        }
        return heat_W;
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

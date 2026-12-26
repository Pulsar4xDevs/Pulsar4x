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
        if (!parentEntity.TryGetDataBlob<ComponentInstancesDB>(out var components)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        sensorProfileDB.EmittedEMSpectra.Clear();
        
        if (components.TryGetComponentsByAttribute<SensorSignatureAtb>(out var componentInstances))
        {
            foreach (var instance in componentInstances)
            {
                var atts = instance.GetAttributes();
                var sensorAtb = (SensorSignatureAtb)atts[typeof(SensorSignatureAtb)];
                var partWaveForm = sensorAtb.PartWaveForm;
                var partWaveFormMag = sensorAtb.PartWaveFormMag;

                // Phase 2b: a drive plume follows the throttle, a reactor its output, both when received
                // (SensorTools.AttenuatedForDistance). A reactor glows as a blackbody: wide, half to three times its peak.
                var kind = EmissionKind.Fixed;
                if (atts.ContainsKey(typeof(Pulsar4X.Movement.NewtonionThrustAtb)))
                    kind = EmissionKind.Drive;
                else if (IsReactor(atts))
                {
                    kind = EmissionKind.Reactor;
                    if (partWaveForm.WavelengthAverage_nm > 0)
                        partWaveForm = SensorTools.BlackbodyWaveform(2898000.0 / partWaveForm.WavelengthAverage_nm);
                }

                var emdata = new EMData()
                {
                    SourceEntity = parentEntity,
                    Instance = instance, 
                    WaveForm = partWaveForm,
                    Magnitude = partWaveFormMag,
                    Kind = kind,
                };

                sensorProfileDB.EmittedEMSpectra.Add(emdata);
            }
        }
        AddHullHeat(parentEntity, sensorProfileDB);
    }

    static bool IsReactor(IDictionary<Type, Pulsar4X.Interfaces.IComponentDesignAttribute> atts)
    {
        foreach (var type in atts.Keys)
            if (type.Name == "EnergyGenerationAtb" || type.Name == "PowerPlantAtb")
                return true;
        return false;
    }

    /// <summary>Hull skin temperature, K: a ship in sunlight near 1 AU, radiators idle.</summary>
    public const double HullTemperature_K = 300;

    /// <summary>Thermal emissivity of a painted hull.</summary>
    public const double HullEmissivity = 0.9;

    /// <summary>
    /// A ship's skin glows at <see cref="HullTemperature_K"/>: ε σ T⁴ × 4π r² (r from its <see cref="MassVolumeDB"/>), a
    /// blackbody-wide IR waveform peaking near 10 µm (phase 2b). Coasting, this is all an IR sensor sees of it.
    /// </summary>
    public static void AddHullHeat(Entity ship, SensorProfileDB profile)
    {
        if (!ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<MassVolumeDB>(out var mv) || !(mv.RadiusInM > 0))
            return;
        double heat_W = HullHeat_W(mv.RadiusInM);
        profile.EmittedEMSpectra.Add(new EMData
        {
            SourceEntity = ship,
            WaveForm = SensorTools.BlackbodyWaveform(HullTemperature_K),
            Magnitude = heat_W,
            Kind = EmissionKind.Hull,
        });
    }

    /// <summary>Heat a hull of radius <paramref name="radius_m"/> radiates, W: ε σ T⁴ 4π r².</summary>
    public static double HullHeat_W(double radius_m)
        => HullEmissivity * 5.670373e-8 * Math.Pow(HullTemperature_K, 4) * 4 * Math.PI * radius_m * radius_m;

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

    /// <summary>Wavelength, nm, the visible albedo is pinned at in <see cref="AlbedoCurveFor"/>.</summary>
    public const double VisibleAlbedo_nm = 550;
    /// <summary>Thermal-infrared point of the curve, nm (10 µm).</summary>
    public const double InfraredAlbedo_nm = 10_000;
    /// <summary>Radio and radar point of the curve, nm (1 mm and longer).</summary>
    public const double RadarAlbedo_nm = 1_000_000;

    /// <summary>
    /// A ship's albedo by wavelength (docs/plans/sensor-rework.md, "Wavelength-dependent albedo"), from its armour
    /// (<see cref="AlbedoCurveFor"/>). Null for a design without armour: <see cref="SensorProfileDB.Reflectivity"/> at
    /// every wavelength. The stealth hook: a radar-absorbent or optical coating would reshape this curve here.
    /// </summary>
    public static List<AlbedoPoint>? ShipAlbedoCurve(ShipDesign design)
    {
        var armor = design.Armor.type;
        return armor == null ? null : AlbedoCurveFor(armor);
    }

    /// <summary>
    /// The armour's albedo curve: its visible <see cref="ArmorBlueprint.Albedo"/> at 550 nm, its
    /// <see cref="ArmorBlueprint.InfraredAlbedo"/> at 10 µm and <see cref="ArmorBlueprint.RadarAlbedo"/> from 1 mm on.
    /// Where the data gives none, a metal (a laser reflectivity, <see cref="ArmorBlueprint.PhotonReflectivityPeak"/>, of
    /// 0.5 or more) reflects IR as well as its laser face and radar at 0.95; a plastic or composite is dark in the IR
    /// (0.1) and lets half the radar through to the frame (0.3).
    /// </summary>
    public static List<AlbedoPoint> AlbedoCurveFor(ArmorBlueprint armor)
    {
        bool metal = armor.PhotonReflectivityPeak >= 0.5f;
        double ir = armor.InfraredAlbedo >= 0 ? armor.InfraredAlbedo : (metal ? Math.Max(armor.Albedo, armor.PhotonReflectivityPeak) : 0.1);
        double radar = armor.RadarAlbedo >= 0 ? armor.RadarAlbedo : (metal ? 0.95 : 0.3);
        return new List<AlbedoPoint>
        {
            new(VisibleAlbedo_nm, armor.Albedo),
            new(InfraredAlbedo_nm, ir),
            new(RadarAlbedo_nm, radar),
        };
    }

    /// <summary>Total energy use per colonist, watts (homes, transport, industry): turned into waste heat.</summary>
    public const double ColonyPowerPerPerson_W = 10_000;

    /// <summary>Share of a colony's waste heat that leaves as visible light (lamps, lit windows, flares).</summary>
    public const double ColonyVisibleShare = 0.01;

    /// <summary>Share of a colony's waste heat that leaves as radio (communications, radar, leakage).</summary>
    public const double ColonyRadioShare = 0.0001;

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
    /// <item>people × <see cref="ColonyPowerPerPerson_W"/> (homes, transport);</item>
    /// <item>each grid line's current draw, life support included (<see cref="ColonyPowerConsumer.Draw_kW"/>: a busy facility its
    /// nameplate, an idle one a fifth of it), scaled by how much of its tier's demand the grid meets. A production line's
    /// draw is counted here once, with the rest of its design's installations;</item>
    /// <item>the fuel production lines burnt in their last daily pass (their recipes' FuelEnergyCost,
    /// <see cref="IndustryAbilityDB.ProductionLine.FuelUsedLastDay"/>) spread over the day, so it follows the work;</item>
    /// <item>the grid's transmission loss on what it serves, served × (1/grid efficiency - 1);</item>
    /// <item>each fuel plant's own loss, output × (1/η - 1), with the plants run at the share of their output the demand
    /// takes.</item>
    /// </list>
    /// The plants' electric output is not counted on its own: it is the consumers' draw plus the grid loss.
    /// </summary>
    public static double ColonyHeat_W(Entity colony)
    {
        double people = 0;
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        foreach (var count in colonyInfoDB.Population.Values)
            people += count;
        double heat_W = people * ColonyPowerPerPerson_W;
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var grid))
            return heat_W;

        colony.TryGetDataBlob<ComponentInstancesDB>(out var instances);
        if (colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
        {
            foreach (var line in industry.ProductionLines.Values)
                heat_W += line.FuelUsedLastDay * 1000 / 24; // kWh a day to W
        }
        double served_W = 0;
        foreach (var consumer in grid.Consumers)
        {
            double share = grid.TierSatisfaction.TryGetValue(consumer.Tier, out var met) ? Math.Clamp(met, 0, 1) : 1;
            double draw_W = consumer.Draw_kW * share * 1000;
            served_W += draw_W;
            heat_W += draw_W;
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
    /// <param name="force">False for the hourly pass: skip the work when nothing that sets the result has changed
    /// (<see cref="NeedsReflectionUpdate"/>). True (callers outside the pass): always recompute.</param>
    public static void UpdateReflectionProfile(SensorProfileDB sensorProfileDB, List<Entity> illuminators, DateTime atDateTime, bool force = true)
    {
        var entity = sensorProfileDB.OwningEntity;
        if (!entity.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));

        if (!force && !NeedsReflectionUpdate(sensorProfileDB, position, illuminators))
            return;

        sensorProfileDB.LastPositionOfReflectionSet = position.AbsolutePosition;
        sensorProfileDB.LastDatetimeOfReflectionSet = atDateTime;
        sensorProfileDB.ReflectedEMSpectra.Clear();
        sensorProfileDB.PeakReflected_W = 0;
        RememberReflectionInputs(sensorProfileDB, position, illuminators);

        double crossSection = sensorProfileDB.TargetCrossSection_msq;
        if (crossSection <= 0)
            return;

        foreach (var star in illuminators)
        {
            if (star == entity)
                continue;
            if (!star.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double distance = position.GetDistanceTo_m(positionDB);
            if (!star.TryGetDataBlob<SensorProfileDB>(out var starSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            foreach (var emitted in starSensorProfileDB.EmittedEMSpectra)
            {
                // The albedo at the star light's peak: a curve (ships) or the one number (bodies).
                double albedo = sensorProfileDB.GetAlbedoAt(emitted.WaveForm.WavelengthAverage_nm);
                if (albedo <= 0)
                    continue;
                double reflected = SensorTools.AttenuationCalc(emitted.Magnitude, distance) * albedo * crossSection;
                // Only when the entity is about as close as it is wide: it cannot send back more than the star puts out.
                reflected = Math.Min(reflected, emitted.Magnitude * albedo);
                if (reflected < MinReflected_W)
                    continue;
                sensorProfileDB.ReflectedEMSpectra.Add(new EMData()
                {
                    SourceEntity = star,
                    Instance = emitted.Instance,
                    WaveForm = emitted.WaveForm,
                    Magnitude = reflected,
                });
                sensorProfileDB.PeakReflected_W += reflected;
            }
        }
    }

    /// <summary>
    /// Relative change in a body's distance to each star under which the hourly pass keeps its reflections: reflected
    /// power goes as 1/d², so 0.5 % in d is about 1 % in power. Phase 6.
    /// </summary>
    public const double ReflectionRefreshFraction = 0.005;

    /// <summary>
    /// True when the reflections must be worked out again: the first pass (or the first after a load), a different set of
    /// stars, a star's output, the entity's size or albedo changed, or the entity moved more than
    /// <see cref="ReflectionRefreshFraction"/> of its distance to any star. A planet on a near-circular orbit, a parked
    /// ship or a station is skipped (phase 6).
    /// </summary>
    public static bool NeedsReflectionUpdate(SensorProfileDB profile, PositionDB position, List<Entity> illuminators)
    {
        var ids = profile.LastStarIds;
        var distances = profile.LastStarDistances;
        if (ids == null || distances == null || ids.Length != illuminators.Count)
            return true;
        if (Math.Abs(ReflectionInputs(profile, illuminators) - profile.LastReflectionInputs) > 1e-9 * Math.Max(1, Math.Abs(profile.LastReflectionInputs)))
            return true;
        for (int i = 0; i < illuminators.Count; i++)
        {
            var star = illuminators[i];
            if (star.Id != ids[i])
                return true;
            if (!star.TryGetDataBlob<PositionDB>(out var starPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double d = position.GetDistanceTo_m(starPositionDB);
            double was = distances[i];
            if (was <= 0 || Math.Abs(d - was) > ReflectionRefreshFraction * was)
                return true;
        }
        return false;
    }

    static void RememberReflectionInputs(SensorProfileDB profile, PositionDB position, List<Entity> illuminators)
    {
        var ids = new int[illuminators.Count];
        var distances = new double[illuminators.Count];
        for (int i = 0; i < illuminators.Count; i++)
        {
            ids[i] = illuminators[i].Id;
            if (!illuminators[i].TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            distances[i] = position.GetDistanceTo_m(positionDB);
        }
        profile.LastStarIds = ids;
        profile.LastStarDistances = distances;
        profile.LastReflectionInputs = ReflectionInputs(profile, illuminators);
    }

    /// <summary>A fingerprint of what sets the reflection besides distance: cross section, albedo curve, star outputs.</summary>
    static double ReflectionInputs(SensorProfileDB profile, List<Entity> illuminators)
    {
        double sum = profile.TargetCrossSection_msq * 1.000001 + profile.Reflectivity * 7.3;
        if (profile.AlbedoCurve != null)
            foreach (var point in profile.AlbedoCurve)
                sum += point.Albedo * 3.1 + Math.Log10(point.Wavelength_nm + 1);
        foreach (var star in illuminators)
        {
            if (!star.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            foreach (var emitted in sensorProfileDB.EmittedEMSpectra)
                sum += emitted.Magnitude * 1e-20 + emitted.WaveForm.WavelengthAverage_nm * 1e-3;
        }
        return sum;
    }
}

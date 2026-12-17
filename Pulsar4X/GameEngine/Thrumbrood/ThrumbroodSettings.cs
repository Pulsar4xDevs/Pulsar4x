using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Every Thrumbrood number (backlog item 18, docs/plans/thrumbrood.md). All are placeholders for Tweaker. The faction
/// keeps its own copy (<see cref="ThrumbroodFactionDB.Settings"/>), so a test or a scenario can replace any of them.
/// </summary>
public class ThrumbroodSettings
{
    /// <summary>
    /// How often the processor runs. Static because the processor is made before any faction exists. A daily run at
    /// 12 h shares its instant with the obsolete-design sweep, so it adds no step boundary.
    /// </summary>
    public static TimeSpan ProcessorRunFrequency = TimeSpan.FromDays(1);
    public static TimeSpan ProcessorFirstRunOffset = TimeSpan.FromHours(12);

    public string FactionName = "The Thrumbrood";
    public string Abbreviation = "THB";
    public string LarvaDesignName = "Thrumbrood Larva";

    /// <summary>
    /// Armour of the larva design (thickness <see cref="ArmorThickness"/>) and of every creature's body design, whose thickness
    /// follows its carapace (slice B). Chitin since slice B; slice 2 used plastic.
    /// </summary>
    public string ArmorId = "thrumbrood-chitin-armor";
    public float ArmorThickness = 0f;

    /// <summary>
    /// Cumulative growth mass (kg) at which each stage starts, stage 1 first. Its length is the number of stages (12).
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)] // a load replaces the defaults, not appends to them
    public List<double> StageThresholds_kg = new() { 0, 500, 1_500, 3_500, 7_000, 12_000, 20_000, 32_000, 50_000, 75_000, 110_000, 160_000 };

    /// <summary>The organ each stage's evolution trigger adds, stage 1 first (stage 1 fires at birth). Same length as the thresholds.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> EvolutionOrgans = new()
    {
        "solar-skin", "ion-drive", "energy-store", "mandibles", "carapace", "sensor-pits",
        "gut", "spine-launcher", "solar-fins", "heat-vents", "brood-sac", "resonance-crown",
    };

    /// <summary>Mass (kg) of an organ when its trigger adds it.</summary>
    public double NewOrganMass_kg = 100;

    /// <summary>A meal is split into chunks of this many kg; each chunk enlarges one existing organ chosen at random.</summary>
    public double EnlargeChunk_kg = 100;

    /// <summary>Days between a queen's spawns.</summary>
    public double SpawnInterval_days = 30;

    /// <summary>Reserve (kg) a queen spends on one larva.</summary>
    public double SpawnMassCost_kg = 400;

    /// <summary>
    /// Reserve (kg) a queen gains per kWh her solar organs take in (slice 2; it replaced the slice-1 flat
    /// QueenReservePerDay_kg, which an old save still names and the load ignores). Reserve per day = solar kW × 24 × this.
    /// A new queen's 100 kg solar skin takes in about 16 kW at 1 AU (388 kWh a day), so 0.05 gives about 19 kg a day,
    /// near slice 1's flat 20, and about a ninth of that at 3 AU.
    /// </summary>
    public double ReserveKgPerKWh = 0.05;

    /// <summary>Most Thrumbrood of one faction in one system, the queen included.</summary>
    public int MaxPerSystem = 30;

    /// <summary>Days a candidate takes to grow into a queen in a system that has none.</summary>
    public double NewQueenGrowth_days = 365;

    /// <summary>Body density (kg/m³), for the creature's volume from its mass.</summary>
    public double Density_kgm3 = 1_000;

    // ----- slice 2: organs as components -----

    /// <summary>Template id that stands for the mandibles' eating ability (<see cref="ThrumbroodMandiblesAtb"/>); no basemod template has it.</summary>
    public const string MandiblesTemplate = "thrumbrood-mandibles";

    /// <summary>
    /// The basemod component template each organ is built from. The template picks the attribute the organ's component
    /// carries: solarArray → solar generation, battery-bank → energy store, ion-engine → newtonian thrust,
    /// passive-sensor → sensor receiver, <see cref="MandiblesTemplate"/> → eating. An organ not listed here gets only
    /// the marker <see cref="ThrumbroodOrganAtb"/> (no effect yet).
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, string> OrganTemplates = new()
    {
        { "solar-skin", "solarArray" },
        { "solar-fins", "solarArray" },
        { "ion-drive", "ion-engine" },
        { "energy-store", "battery-bank" },
        { "mandibles", MandiblesTemplate },
        { "sensor-pits", "passive-sensor" },
    };

    /// <summary>Solar organ: panel area per kg of organ (m²/kg). Output scales with it.</summary>
    public double SolarArea_m2PerKg = 1;
    public double SolarPeakWavelength_nm = 550;
    public double SolarBandwidth_nm = 300;
    /// <summary>Absorption efficiency at the peak and at the band edges, percent (the solarArray template at tech level 0: 12 and 6).</summary>
    public double SolarBestEfficiency_pct = 12;
    public double SolarWorstEfficiency_pct = 6;

    /// <summary>Energy store organ: capacity per kg (kJ/kg; the battery-bank template is 500), C-rate (per hour) and round-trip efficiency.</summary>
    public double StoreKJPerKg = 500;
    public double StoreCRate = 1;
    public double StoreEfficiency = 0.9;

    /// <summary>
    /// Ion-drive organ, as the ion-engine template: exhaust velocity, propellant burn per kg of drive, the propellant and
    /// the thruster efficiency for its power draw. Sized when the organ grows in; enlarging does not change its thrust
    /// yet (see the plan's Kepler-area notes).
    /// </summary>
    public double IonExhaustVelocity_ms = 40_000;
    public double IonFuelBurn_kgPerSPerKg = 0.000004;
    public string IonFuelType = "xenon-propellant";
    public double IonEfficiency = 0.7;

    /// <summary>
    /// Sensor organ: antenna area per kg (m²/kg) and the sensitivity constant (W; best = this / area W/m², worst = 10 × best).
    /// Level 0 of tech-antenna-sensitivity, the same constant as the Passive Sensor (docs/plans/sensor-rework.md).
    /// </summary>
    public double SensorArea_m2PerKg = 0.05;
    public double SensorSensitivity_W = 0.01 * 0.0000000008;
    public double SensorPeakWavelength_nm = 600;
    public double SensorBandwidth_nm = 250;

    // ----- slice 2: eating asteroids -----

    /// <summary>Rock (kg) a day that <see cref="NewOrganMass_kg"/> of mandibles bites off an asteroid; scales with mandible mass.</summary>
    public double AsteroidBite_kgPerDay = 50;

    /// <summary>Growth (kg) from each kg of rock eaten. Below 1: most of the rock is waste.</summary>
    public double AsteroidGrowthYield = 0.2;

    /// <summary>A creature eats the body it orbits, or failing that the nearest edible body within this range (km).</summary>
    public double EatRange_km = 100;

    /// <summary>Body types a creature can eat.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<BodyType> EdibleBodyTypes = new() { BodyType.Asteroid, BodyType.Comet };

    // ----- slice A: a body that can die (docs/plans/thrumbrood-combat-plan.md) -----

    /// <summary>A creature dies when the organs it has lost weigh at least this share of all the organ mass it has grown (kill rule 2).</summary>
    public double KillLostOrganShare = 0.5;

    /// <summary>The material an organ's chitin is (a ProcessedMaterial and PartMat in basemod).</summary>
    public string ChitinId = "thrumbrood-chitin";

    /// <summary>The material an organ's soft tissue is.</summary>
    public string TissueId = "thrumbrood-tissue";

    /// <summary>Share of each organ's mass that is chitin; the rest is tissue. An organ not listed uses <see cref="DefaultChitinShare"/>.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public Dictionary<string, double> OrganChitinShare = new()
    {
        { "carapace", 1.0 },
        { "mandibles", 0.9 },
        { "spine-launcher", 0.7 },
        { "sensor-pits", 0.3 },
    };

    public double DefaultChitinShare = 0.2;

    // ----- slice B: one hidden body design per creature -----

    /// <summary>A meal lays the body out again (a growth step) once the living organ mass has grown this much since the last step, percent (Q2).</summary>
    public double RelayoutGrowth_pct = 25;

    /// <summary>The carapace's armour thickness (mm) is its mass over the armour's area and density, kept within these.</summary>
    public double CarapaceThicknessFloor_mm = 2;
    public double CarapaceThicknessCap_mm = 60;

    /// <summary>
    /// The body's layout rules (a design-scope style on every body design). Here, not in the presets, so the player's style picker
    /// never lists it.
    /// </summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public LayoutStyle BodyStyle = new()
    {
        Id = "thrumbrood-body",
        Name = "Thrumbrood body",
        Scope = LayoutStyleScope.Design,
        NoseShape = HullEndShape.Rounded,
        SternShape = HullEndShape.Rounded,
        Symmetric = true,
        SideSlopeDeg = 20,
        TargetAspect = 5,
        SensorFace = LayoutFace.Fore,
        SolarFace = LayoutFace.Both,
        SpacedArmor = false,
    };

    [JsonIgnore]
    public int StageCount => StageThresholds_kg.Count;
}

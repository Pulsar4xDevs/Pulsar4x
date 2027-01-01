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
        "gut", "spine-launcher", "plasma-drive", "heat-vents", "brood-sac", "resonance-crown",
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

    /// <summary>
    /// The brood sac holds the queen's spawn reserve: at most this many kg of reserve per kg of living brood sac (item 18 stretch,
    /// 1 Jan 2027). Food and solar intake beyond it are lost, and a queen whose brood sac is shot off cannot spawn until it grows back.
    /// </summary>
    public double BroodSacReserve_kgPerKg = 1;

    /// <summary>Most Thrumbrood of one faction in one system, the queen included.</summary>
    public int MaxPerSystem = 30;

    /// <summary>
    /// Q20 fallback: a candidate not yet at the last stage this many days after she was picked is grown to it at once and crowned, so a
    /// system short of food is not left without a queen for ever. Before slice G this crowned her at whatever stage she had.
    /// </summary>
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
        { "plasma-drive", "plasma-engine" },
        { "energy-store", "battery-bank" },
        { "mandibles", MandiblesTemplate },
        { "sensor-pits", "passive-sensor" },
        // slice C: the real templates' Shape blocks lay these out; the template id picks the organ's weapon or store
        { "gut", "general-cargo-hold" },
        { "spine-launcher", "railgun" },
        { "heat-vents", "point-defence-mount" },
        { "resonance-crown", "laser-weapon" },
        // slice D: organs grown from what the creatures ate
        { "jump-organ", "jump-drive" },
        { "reactor-organ", "reactor" },
    };

    /// <summary>Solar organ: panel area per kg of organ (m²/kg). Output scales with it.</summary>
    public double SolarArea_m2PerKg = 1;
    /// <summary>
    /// The skin works as one layer of solar cells (<see cref="Pulsar4X.Energy.SolarCellStack"/>): a pigment that takes light bluer than
    /// this, and the share, 0-1, of an ideal layer's current it gives. They make power of 12 % of the Sun's light: between
    /// a Solar Array of tech level 0 and one of level 1. Grown, so no tech changes it.
    /// </summary>
    public double SolarCutoff_nm = 700;
    public double SolarQuality = 0.332;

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
    public string IonFuelType = "thrumbrood-biomass"; // slice C: the drive burns biomass from the stores (was xenon)
    public double IonEfficiency = 0.7;

    /// <summary>
    /// Item 72: initial mass (kg) of a freshly sprouted drive organ (ion-drive at stage 2, or a fresh plasma-drive if the ion
    /// drive was lost). Small enough that a stage-2 larva's solar skin and wings power it near 1 AU (~91 kW vs ~114 kW).
    /// </summary>
    public double DriveInitialMass_kg = 20;

    /// <summary>
    /// Item 72: 1 AU reference solar output per kg of solar organ (kW/kg), used during growth to proportion solar wings to the
    /// drive (about 28.6 kg of solar per kg of ion drive, 15.2 kg per kg of plasma drive).
    /// </summary>
    public double SolarTargetOutput_kWPerKg = 0.16;

    /// <summary>
    /// Item 72: plasma-drive organ (grown stages, replaces ion-drive at stage 9). Lower exhaust velocity (~18 km/s) gives roughly
    /// twice the thrust per kW of the ion drive (cutting wing mass nearly in half) at 2.25× the biomass burn per kg.
    /// </summary>
    public double PlasmaExhaustVelocity_ms = 18_000;
    public double PlasmaFuelBurn_kgPerSPerKg = 0.000009;
    public string PlasmaFuelType = "thrumbrood-biomass";
    public double PlasmaEfficiency = 0.6;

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

    /// <summary>
    /// Rock (kg) a day a creature with no living mandibles grazes off the rock it is at (item 18, 1 Jan 2027). Mandibles come at
    /// stage 4, and without this a larva of stage 1 to 3 could never eat or grow. A flat rate, slower than one new pair of mandibles.
    /// </summary>
    public double LarvaGraze_kgPerDay = 20;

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

    // ----- slice C: weapons (docs/plans/thrumbrood-combat-plan.md) -----

    /// <summary>What the stores hold and the ion drive burns: grown food, a ProcessedMaterial in basemod (tissue PartMat).</summary>
    public string BiomassId = "thrumbrood-biomass";

    /// <summary>Q3: the larva's small biomass store in its solar skin, m³ of hold per kg of skin.</summary>
    public double SkinStore_m3PerKg = 0.0005;

    /// <summary>The gut, the main store from stage 7, m³ of hold per kg of gut.</summary>
    public double GutStore_m3PerKg = 0.005;

    /// <summary>Each day a spine organ turns up to this many kg of stored biomass per kg of spine into chitin, its ammunition.</summary>
    public double SpineChitin_kgPerDay = 0.5;

    /// <summary>Q6, the bite: a contact hit within this range (m), outside the fire-control chain.</summary>
    public double BiteRange_m = 2_000;

    /// <summary>Seconds between bites.</summary>
    public double BiteCycle_s = 10;

    /// <summary>Mass of the bite's slug per kg of mandibles.</summary>
    public double BiteSlugShare = 0.05;

    /// <summary>The jaws' own speed (m/s), added to the closing speed along the line to the target.</summary>
    public double BiteJawSpeed_ms = 50;

    /// <summary>
    /// Sensor pits' fire control: lock range per kg of organ (m/kg; the fire control's range is in whole thousands of km, at least 1),
    /// and tracking speed (m/s). The torch is the template's for that range (1064 nm, the start techs); RequireActiveLock is global,
    /// so the creature lights its target to lock it.
    /// </summary>
    public double FireControlRange_mPerKg = 10_000;
    public double FireControlTracking_ms = 5_000;

    /// <summary>Spine launcher (a kinetic gun): chitin slug, muzzle speed, calibre, magazine rounds per kg of organ, cycle and reload.</summary>
    public double SpineSlugMass_kg = 2;
    public double SpineMuzzle_ms = 4_000;
    public double SpineCaliber_mm = 30;
    public double SpineMagazine_perKg = 0.1;
    public double SpineCycle_s = 5;
    public double SpineReload_s = 60;

    /// <summary>One-sigma spread of a spine, milliradians (5 m at 50 km).</summary>
    public double SpineDispersion_mrad = 0.1;

    /// <summary>Muzzle energy over the power drawn; 0 (the default) throws on muscle: no power is drawn.</summary>
    public double SpineChargeEfficiency = 0;
    public double SpineRange_m = 100_000;

    /// <summary>Heat vents (point defence): range, tracking, shots a second per kg of organ, and the chance a shot kills a missile.</summary>
    public double VentRange_m = 5_000;
    public double VentTracking_ms = 10_000;
    public double VentShots_perSPerKg = 0.01;
    public double VentEffectiveness = 0.3;

    /// <summary>Resonance crown (a beam): range, wavelength, energy a shot per kg of organ, aperture, and power drawn per kg while engaged.</summary>
    public double CrownRange_m = 200_000;
    public double CrownWavelength_nm = 700;
    public double CrownJoules_perKg = 1_000;
    public double CrownAperture_m = 0.5;
    public double CrownDraw_kWPerKg = 1;

    // ----- slice F: healing (Jon's rule) -----

    /// <summary>A damaged organ heals by at most this share of full health a day: a 50 % wound takes about 25 days.</summary>
    public double HealFraction_perDay = 0.02;

    /// <summary>A lost organ grows back by at most this share of its recorded mass a day: a whole organ takes about 200 days.</summary>
    public double RegrowFraction_perDay = 0.005;

    /// <summary>Food (kg) a lost organ costs per kg grown back: more than its mass.</summary>
    public double RegrowCostFactor = 1.5;

    /// <summary>Food (kg) per kg of organ (or carapace plate) healed.</summary>
    public double HealCost_kgPerKg = 1;

    /// <summary>Q15: nothing heals while a hostile armed ship is within this range (km). Shared with eating wrecks (slice D).</summary>
    public double WreckSafeRange_km = 1_000;

    // ----- slice D: wrecks, eating and harvesting -----

    /// <summary>Hours <see cref="NewOrganMass_kg"/> of mandibles take to eat a tonne of wreck; more mandibles eat faster.</summary>
    public double WreckEatTime_hours = 24;

    /// <summary>Growth (kg) from each kg of a wreck eaten (more than rock).</summary>
    public double WreckGrowthYield = 0.6;

    /// <summary>Growth (kg) from each kg of a dead sibling's wreck (one of its own faction).</summary>
    public double SiblingGrowthYield = 0.8;

    /// <summary>Chance that eating a whole jump drive (a reactor) teaches the faction to grow a jump organ (a reactor organ).</summary>
    public double HarvestChance_Jump = 0.25;
    public double HarvestChance_Reactor = 0.25;

    /// <summary>The first stage whose trigger adds a jump organ (a reactor organ) once the faction can grow one.</summary>
    public int JumpOrganMinStage = 6;
    public int ReactorOrganMinStage = 5;

    /// <summary>
    /// Jump organ: hull mass (kg) it can jump per kg of organ (the jump-drive template has 100), and kJ a jump takes per tonne (the
    /// template's 15 000 would need a store a creature never grows; a living drive is cheaper).
    /// </summary>
    public double JumpOrgan_MaxMassPerKg = 200;
    public double JumpOrgan_EnergyPerTonne_kJ = 1_000;

    /// <summary>Reactor organ (item 72): a harvested fission-style organ fed from stored biomass, kW per kg and biomass (kg) per kWh.</summary>
    public double ReactorOrgan_kWPerKg = 10;
    public double ReactorOrgan_BiomassKgPerKWh = 0.005;

    // ----- slice E: combat AI (proposal section 5) -----

    /// <summary>How often the combat pass runs while a creature is in a fight (static: the processor exists before any faction).</summary>
    public static TimeSpan CombatPassFrequency = TimeSpan.FromSeconds(5);
    public static TimeSpan CombatPassFirstRunOffset = TimeSpan.FromSeconds(2);

    /// <summary>Hunt: prey whose mass (an armed ship's counted <see cref="ArmedPreyWeight"/> times) is at most this share of the pack's mass.</summary>
    public double HuntMassRatio = 1.0;

    /// <summary>An armed ship counts this many times its mass when a pack weighs it as prey.</summary>
    public double ArmedPreyWeight = 2;

    /// <summary>Hunt: how far (km) a creature looks for prey among its faction's sensor contacts.</summary>
    public double HuntRange_km = 1_000_000;

    /// <summary>A ship this close (km) is noticed without sensors (a larva has no sensor pits), and a hostile armed one starts a fight.</summary>
    public double NoticeRange_km = 1_000;

    /// <summary>Creatures within this distance (km) of each other are one pack: they weigh prey together and share a target (Q11).</summary>
    public double PackRadius_km = 10_000;

    /// <summary>Flee when this share of the organ mass is lost, or when armed enemies near outmass the pack by <see cref="FleeRatio"/>.</summary>
    public double FleeAt = 0.4;
    public double FleeRatio = 2;

    /// <summary>Guard: a hostile ship this close (km) to the queen calls her guard; every creature within <see cref="GuardRadius_km"/> of her answers.</summary>
    public double GuardRange_km = 10_000;
    public double GuardRadius_km = 1_000_000;

    /// <summary>Eat: a creature goes to a wreck within this distance (km) when it is safe to eat there (slice D eats it once within the bite range).</summary>
    public double WreckReach_km = 1_000_000;

    /// <summary>Migrate: a creature with a jump organ at or above this stage leaves when the system is full or its food is below <see cref="MigrateFoodFloor_kg"/>.</summary>
    public int MigrateMinStage = 6;
    public double MigrateFoodFloor_kg = 100_000;

    /// <summary>A creature this close (km) to a jump point jumps through it.</summary>
    public double JumpGateRange_km = 1_000;

    /// <summary>
    /// Days before a move that could not be ordered (<see cref="ThrumbroodDB.MoveNote"/>) is tried again for the same target
    /// (item 18, 1 Jan 2027). Before this it waited for a new target, so a grazer with no biomass to burn never set off.
    /// </summary>
    public double MoveRetry_days = 5;

    // ----- slice G: queen rivalry, migration and the start setting (thrumbrood.md section 3, Q15-Q21) -----

    /// <summary>Q19/Q21: the share of each meal a creature feeding the candidate sets aside for her; it grows from the rest.</summary>
    public double CandidateShare = 0.5;

    /// <summary>A creature feeding the candidate takes its load to her once it carries this much (kg).</summary>
    public double CarryLoad_kg = 500;

    /// <summary>It hands its load over within this distance (km) of her.</summary>
    public double FeedRange_km = 100;

    /// <summary>
    /// The start setting (Q6, section 8): the scenario's nest is at least this many jumps from the starting system (a scenario's
    /// <c>ThrumbroodJumps</c> sets it; 0 there means no Thrumbrood). The nearest distance with a procedural star is used, up to
    /// <see cref="StartJumpsSearch"/> more.
    /// </summary>
    public int MinStartJumps = 3;
    public int StartJumpsSearch = 5;

    [JsonIgnore]
    public int StageCount => StageThresholds_kg.Count;
}

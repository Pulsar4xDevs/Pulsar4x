using System.Collections.Generic;

namespace Pulsar4X.Api;

/// <summary>What kind of mod object a <see cref="CoreIds"/> entry names, so a load check knows where to look for it.</summary>
public enum CoreIdKind
{
    /// <summary>A mineral or a processed material.</summary>
    CargoGood,
    CargoType,
    IndustryType,
    Tech,
    TechCategory,
    ComponentTemplate,
    AtmosphericGas,
    Armor,
    SystemGenSettings,
}

/// <summary>
/// Every mod data id the engine, host and client name in code, in one place (docs/plans/mod-data-coupling.md, step 3).
/// The feature constants classes (<c>ColonyNeeds</c>, <c>EnergyTech</c>, <c>GeoSurveyLevels</c> …) keep their names
/// and take their values from here. <see cref="Required"/> lists the ids a new game checks are loaded, so a mod
/// that renames or drops one fails at load and names it, instead of the rule going quiet.
/// The cargo good, cargo type and industry type values are also role names (step 5): an entry tagged
/// <c>"Roles": ["food"]</c> plays food whatever its id (<c>Pulsar4X.Modding.CoreRoles</c>), and the engine code that
/// has a game at hand looks them up that way.
/// Not here, on purpose: save-migration tables (they name old ids), the Thrumbrood organ map (plan step 10), NPC
/// kit categories (constants on <c>NpcCompanyKitBlueprint</c>, step 4), the mineral groups in
/// <c>MiningHelper</c>, and the tank mixtures in <c>ContentsMaterials</c>.
/// </summary>
public static class CoreIds
{
    // Cargo goods (minerals and processed materials)
    public const string Food = "food";
    public const string Water = "water";
    public const string ConsumerGoods = "consumer-goods";
    public const string MedicalSupplies = "medical-supplies";
    public const string LuxuryGoods = "luxury-goods";
    /// <summary>The energy cargo. One unit is one kJ.</summary>
    public const string Electricity = "electricity";
    public const string Rp1 = "rp-1";
    public const string Methalox = "methalox";
    public const string Hydrolox = "hydrolox";
    public const string Iron = "iron";
    /// <summary>Concrete (the id is the old Space-Crete's).</summary>
    public const string Concrete = "space-crete";
    /// <summary>The bulk metal of site-built facilities and station frames.</summary>
    public const string StructuralSteel = "structural-steel";
    public const string Spice = "spice";

    // Cargo types
    public const string FuelStorage = "fuel-storage";
    public const string GeneralStorage = "general-storage";
    public const string OrdnanceStorage = "ordnance-storage";
    public const string PassengerStorage = "passenger-storage";

    // Industry types
    public const string ShipAssembly = "ship-assembly";
    public const string Refining = "refining";
    public const string Agriculture = "agriculture";
    public const string Manufacturing = "manufacturing";
    public const string OrdnanceConstruction = "ordnance-construction";

    // Tech categories
    public const string DesignsTechCategory = "tech-category-designs";
    public const string PowerPropulsionTechCategory = "tech-category-power-propulsion";

    // Techs: energy
    public const string ThermalEfficiencyTech = "tech-thermal-efficiency";
    public const string CombinedCycleTech = "tech-combined-cycle";
    public const string FissionPowerPlantTech = "tech-fission-power-plant";
    public const string ReactorPowerDensityTech = "tech-reactor-power-density";
    public const string PowerConversionTech = "tech-power-conversion";
    public const string GridDistributionTech = "tech-grid-distribution";
    public const string IndustrialEnergyEfficiencyTech = "tech-industrial-energy-efficiency";
    public const string FuelCellsTech = "tech-fuel-cells";

    // Techs: crew
    public const string ConstructionAutomationTech = "tech-construction-automation";
    public const string LifeSupportEfficiencyTech = "tech-life-support-efficiency";

    // Techs: mining and survey
    public const string CrustMiningTech = "tech-crust-mining";
    public const string MantleMiningTech = "tech-mantle-mining";
    public const string SeabedMiningTech = "tech-seabed-mining";
    public const string BulkOreTech = "tech-bulk-ore";
    public const string BaseMetalsTech = "tech-base-metals";
    public const string StrategicMineralsTech = "tech-strategic-minerals";
    public const string CrustSurveyTech = "tech-crust-survey";
    public const string MantleSurveyTech = "tech-mantle-survey";
    public const string SeabedSurveyTech = "tech-seabed-survey";
    public const string SpiceHarvestingTech = "tech-spice-harvesting";

    // Techs: naval academy
    public const string AcademyLargerClassesTech = "tech-academy-larger-classes";
    public const string AcademyInstructionTech = "tech-academy-better-instruction";
    public const string AcademyCandidateSearchTech = "tech-academy-candidate-search";

    // Component and installation templates
    public const string SpiceHarvester = "spice-harvester";
    public const string JumpDrive = "jump-drive";
    public const string CrustSurveyor = "crust-surveyor";
    public const string GeoSurveyor = "geo-surveyor";
    public const string CrustSurveyStation = "crust-survey-station";
    public const string MantleSurveyStation = "mantle-survey-station";
    public const string SeabedSurveyStation = "seabed-survey-station";
    public const string MantleMine = "mantle-mine";
    public const string SeabedMine = "seabed-mine";

    // Atmospheric gases
    public const string Oxygen = "oxygen";
    public const string Nitrogen = "nitrogen";
    public const string WaterVapour = "water-vapour";

    // Preferred defaults. Not required: when one is missing the code takes another entry of the same kind.
    /// <summary>The armour the ship designer starts on; else the first armour by id.</summary>
    public const string DefaultArmor = "plastic-armor";
    /// <summary>The system generation settings a new game uses; else the only (or first by id) entry.</summary>
    public const string DefaultSystemGenSettings = "default-system-gen-settings";

    // Scenario and system data the engine names (not in basemod, so not required)
    /// <summary>Earth's body id: its crust is known at start when its blueprint does not set <c>KnownCrust</c>.</summary>
    public const string EarthBody = "planet-earth";
    public const string NpcCompanySettings = "npc-company-settings";
    /// <summary>The doom asteroid's interior and fracture data; else the only entry, else built-in defaults.</summary>
    public const string AsteroidInterior = "asteroid-interior";
    /// <summary>Ground combat's tunable numbers. No fallback: ground combat stops with an error without it.</summary>
    public const string GroundCombatRules = "ground-combat-rules";
    public const string CeresDepotColony = "colony-ceres-depot";

    /// <summary>
    /// The ids a full mod load must define. Anything the engine looks up with a silent fallback belongs here.
    /// Checked by <c>ModDataReferences.FindMissingCoreIds</c> when a new game is set up.
    /// </summary>
    public static IReadOnlyList<(CoreIdKind Kind, string Name, string Id)> Required { get; } = new (CoreIdKind, string, string)[]
    {
        (CoreIdKind.CargoGood, nameof(Food), Food),
        (CoreIdKind.CargoGood, nameof(Water), Water),
        (CoreIdKind.CargoGood, nameof(ConsumerGoods), ConsumerGoods),
        (CoreIdKind.CargoGood, nameof(MedicalSupplies), MedicalSupplies),
        (CoreIdKind.CargoGood, nameof(LuxuryGoods), LuxuryGoods),
        (CoreIdKind.CargoGood, nameof(Electricity), Electricity),
        (CoreIdKind.CargoGood, nameof(Rp1), Rp1),
        (CoreIdKind.CargoGood, nameof(Methalox), Methalox),
        (CoreIdKind.CargoGood, nameof(Hydrolox), Hydrolox),
        (CoreIdKind.CargoGood, nameof(StructuralSteel), StructuralSteel),
        (CoreIdKind.CargoGood, nameof(Spice), Spice),

        (CoreIdKind.CargoType, nameof(FuelStorage), FuelStorage),
        (CoreIdKind.CargoType, nameof(GeneralStorage), GeneralStorage),
        (CoreIdKind.CargoType, nameof(OrdnanceStorage), OrdnanceStorage),
        (CoreIdKind.CargoType, nameof(PassengerStorage), PassengerStorage),

        (CoreIdKind.IndustryType, nameof(ShipAssembly), ShipAssembly),
        (CoreIdKind.IndustryType, nameof(Refining), Refining),
        (CoreIdKind.IndustryType, nameof(Agriculture), Agriculture),
        (CoreIdKind.IndustryType, nameof(Manufacturing), Manufacturing),
        (CoreIdKind.IndustryType, nameof(OrdnanceConstruction), OrdnanceConstruction),

        (CoreIdKind.TechCategory, nameof(DesignsTechCategory), DesignsTechCategory),
        (CoreIdKind.TechCategory, nameof(PowerPropulsionTechCategory), PowerPropulsionTechCategory),

        (CoreIdKind.Tech, nameof(ThermalEfficiencyTech), ThermalEfficiencyTech),
        (CoreIdKind.Tech, nameof(CombinedCycleTech), CombinedCycleTech),
        (CoreIdKind.Tech, nameof(FissionPowerPlantTech), FissionPowerPlantTech),
        (CoreIdKind.Tech, nameof(ReactorPowerDensityTech), ReactorPowerDensityTech),
        (CoreIdKind.Tech, nameof(PowerConversionTech), PowerConversionTech),
        (CoreIdKind.Tech, nameof(GridDistributionTech), GridDistributionTech),
        (CoreIdKind.Tech, nameof(IndustrialEnergyEfficiencyTech), IndustrialEnergyEfficiencyTech),
        (CoreIdKind.Tech, nameof(FuelCellsTech), FuelCellsTech),
        (CoreIdKind.Tech, nameof(ConstructionAutomationTech), ConstructionAutomationTech),
        (CoreIdKind.Tech, nameof(LifeSupportEfficiencyTech), LifeSupportEfficiencyTech),
        (CoreIdKind.Tech, nameof(CrustMiningTech), CrustMiningTech),
        (CoreIdKind.Tech, nameof(MantleMiningTech), MantleMiningTech),
        (CoreIdKind.Tech, nameof(SeabedMiningTech), SeabedMiningTech),
        (CoreIdKind.Tech, nameof(BulkOreTech), BulkOreTech),
        (CoreIdKind.Tech, nameof(BaseMetalsTech), BaseMetalsTech),
        (CoreIdKind.Tech, nameof(StrategicMineralsTech), StrategicMineralsTech),
        (CoreIdKind.Tech, nameof(CrustSurveyTech), CrustSurveyTech),
        (CoreIdKind.Tech, nameof(MantleSurveyTech), MantleSurveyTech),
        (CoreIdKind.Tech, nameof(SeabedSurveyTech), SeabedSurveyTech),
        (CoreIdKind.Tech, nameof(SpiceHarvestingTech), SpiceHarvestingTech),
        (CoreIdKind.Tech, nameof(AcademyLargerClassesTech), AcademyLargerClassesTech),
        (CoreIdKind.Tech, nameof(AcademyInstructionTech), AcademyInstructionTech),
        (CoreIdKind.Tech, nameof(AcademyCandidateSearchTech), AcademyCandidateSearchTech),

        (CoreIdKind.ComponentTemplate, nameof(SpiceHarvester), SpiceHarvester),
        (CoreIdKind.ComponentTemplate, nameof(JumpDrive), JumpDrive),
        (CoreIdKind.ComponentTemplate, nameof(CrustSurveyor), CrustSurveyor),
        (CoreIdKind.ComponentTemplate, nameof(CrustSurveyStation), CrustSurveyStation),
        (CoreIdKind.ComponentTemplate, nameof(MantleSurveyStation), MantleSurveyStation),
        (CoreIdKind.ComponentTemplate, nameof(SeabedSurveyStation), SeabedSurveyStation),
        (CoreIdKind.ComponentTemplate, nameof(MantleMine), MantleMine),
        (CoreIdKind.ComponentTemplate, nameof(SeabedMine), SeabedMine),

        (CoreIdKind.AtmosphericGas, nameof(Oxygen), Oxygen),
    };
}

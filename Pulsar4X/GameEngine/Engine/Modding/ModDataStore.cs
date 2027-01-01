using System.Collections.Generic;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Industry;

namespace Pulsar4X.Modding
{
    public class ModDataStore
    {
        /// <summary>
        /// The cargoable ids this store's minerals and materials took while <see cref="ModLoader"/> read them. Not a
        /// game's: a game made from this store starts its own cargoable count after them. Not saved.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        internal Pulsar4X.Engine.IdCounters Ids { get; } = new();

        public List<ModManifest> ModManifests { get; set; } = new ();
        public Dictionary<string, ArmorBlueprint> Armor { get; set; } = new ();
        public Dictionary<string, GasBlueprint> AtmosphericGas { get; set; } = new ();
        public Dictionary<string, CargoTypeBlueprint> CargoTypes { get; set; } = new ();
        public Dictionary<string, ComponentTemplateBlueprint> ComponentTemplates { get; set; } = new ();
        public Dictionary<string, IndustryTypeBlueprint> IndustryTypes { get; set; } = new();
        public Dictionary<string, Mineral> Minerals { get; set; } = new ();
        public Dictionary<string, ProcessedMaterial> ProcessedMaterials { get; set; } = new ();
        /// <summary>The materials solar panels can be made of (basemod solarCells.json).</summary>
        public Dictionary<string, SolarCellBlueprint> SolarCells { get; set; } = new ();
        public Dictionary<string, SystemGenSettingsBlueprint> SystemGenSettings { get; set; } = new ();
        public Dictionary<string, TechBlueprint> Techs { get; set; } = new ();
        public Dictionary<string, TechCategoryBlueprint> TechCategories { get; set; } = new ();
        public Dictionary<string, ThemeBlueprint> Themes { get; set; } = new ();
        
        //TODO remove this for new ParticleMaterial

        public Dictionary<string, ParticleMaterialBlueprint> ParticleMaterials { get; set; } = new ();
        
        public Dictionary<string, SpeciesBlueprint> Species { get; set; } = new ();
        public Dictionary<string, SystemBlueprint> Systems { get; set; } = new ();
        public Dictionary<string, SystemBodyBlueprint> SystemBodies { get; set; } = new ();
        public Dictionary<string, StarBlueprint> Stars { get; set; } = new ();
        public Dictionary<string, ColonyBlueprint> Colonies { get; set; } = new ();
        public Dictionary<string, FactionBlueprint> Factions { get; set; } = new ();
        public Dictionary<string, ComponentDesignBlueprint> ComponentDesigns { get; set; } = new ();
        public Dictionary<string, ShipDesignBlueprint> ShipDesigns { get; set; } = new ();
        public Dictionary<string, BootstrapDefaultsBlueprint> BootstrapDefaults { get; set; } = new ();
        public Dictionary<string, NpcCompanyKitBlueprint> NpcCompanyKits { get; set; } = new ();
        public Dictionary<string, NpcCompanySettingsBlueprint> NpcCompanySettings { get; set; } = new ();
        /// <summary>The splitting doom asteroid's interior, fracture and tracking data (basemod asteroidInterior.json).</summary>
        public Dictionary<string, AsteroidInteriorBlueprint> AsteroidInteriors { get; set; } = new ();
        /// <summary>Facility complexes such as the spaceport complex (basemod facilityComplexes.json).</summary>
        public Dictionary<string, FacilityComplexBlueprint> FacilityComplexes { get; set; } = new ();
        // Ground combat (basemod groundCombat.json).
        public Dictionary<string, BodyPlanBlueprint> BodyPlans { get; set; } = new ();
        public Dictionary<string, GroundRoundBlueprint> GroundRounds { get; set; } = new ();
        public Dictionary<string, GroundComponentBlueprint> GroundComponents { get; set; } = new ();
        public Dictionary<string, GroundKitTemplateBlueprint> GroundKitTemplates { get; set; } = new ();
        public Dictionary<string, GroundDesignBlueprint> GroundDesigns { get; set; } = new ();
        public Dictionary<string, GroundGroupBlueprint> GroundGroups { get; set; } = new ();
        public Dictionary<string, GroundFormationBlueprint> GroundFormations { get; set; } = new ();
        public Dictionary<string, GroundStructureBlueprint> GroundStructures { get; set; } = new ();
        public Dictionary<string, GroundCombatRulesBlueprint>GroundCombatRules { get; set; } = new ();

        /// <summary>Namespace of the scenario applied on top of the mods, if any. Null on
        /// stores that loaded no scenario and on saves from before this field existed.</summary>
        public string? ScenarioNamespace { get; set; }

        /// <summary>Effective DefaultStart of the applied scenario chain, base first.
        /// A later scenario overwrites only the fields it sets. Null when none set one.</summary>
        public ScenarioManifest.ScenarioStart? ScenarioDefaultStart { get; set; }

        /// <summary>Namespaces of the system packs applied, in order. Old saves that omit
        /// this field still load.</summary>
        public List<string> LoadedSystems { get; set; } = new ();
    }
}
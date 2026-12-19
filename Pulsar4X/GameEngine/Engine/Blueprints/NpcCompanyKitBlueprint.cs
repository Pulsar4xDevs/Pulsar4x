using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    /// <summary>Multi-faction phase 9: a starting kit for a runtime NPC company, by industry category.</summary>
    public class NpcCompanyKitBlueprint : Blueprint
    {
        // The kit roles the engine knows (docs/plans/mod-data-coupling.md, step 4). A kit's Category must be one of
        // these; the load check (ModDataReferences.FindMissing) names a kit that uses any other word.
        /// <summary>Digs a mineral: placed on a deposit, its mine swapped for a mantle or seabed design when needed.</summary>
        public const string Mining = "mining";
        public const string Refining = "refining";
        /// <summary>Grows food. Its output is estimated from its farms.</summary>
        public const string Farm = "farm";
        /// <summary>The kit for a good no other kit lists and that is not a mineral.</summary>
        public const string Manufacturing = "manufacturing";
        public static readonly IReadOnlyList<string> Categories = new[] { Mining, Refining, Farm, Manufacturing };

        /// <summary>One of <see cref="Categories"/>: mining, refining, farm, or manufacturing.</summary>
        public string Category { get; set; } = "";
        /// <summary>Goods this kit supplies. A mineral not listed still uses the mining kit.</summary>
        public List<string> Goods { get; set; } = new();
        public List<ColonyBlueprint.StartingItemBlueprint> Installations { get; set; } = new();
        public List<ColonyBlueprint.StartingItemBlueprint> Cargo { get; set; } = new();
    }

    /// <summary>Multi-faction phase 9: name template and region prefixes for chartered companies.</summary>
    public class NpcCompanySettingsBlueprint : Blueprint
    {
        /// <summary>Tokens: {Region}, {Good}. Default is "{Region} {Good} Co."</summary>
        public string NameTemplate { get; set; } = "{Region} {Good} Co.";
        /// <summary>Sponsor faction name to the short region used in the company name.</summary>
        public Dictionary<string, string> Regions { get; set; } = new();
    }
}

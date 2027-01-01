using System.Collections.Generic;
using Newtonsoft.Json;

namespace Pulsar4X.Modding
{
    public class ScenarioManifest
    {
        /// <summary>Settings used to load and to serialize a scenario manifest so a round-trip
        /// keeps the same fields. Null values are left out, so a field omitted from the file
        /// stays null.</summary>
        public static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore
        };

        /// <summary>Filled by the loader from the manifest path.</summary>
        [JsonIgnore]
        public string ScenarioDirectory { get; set; }
        public string Author { get; set; }
        public string ScenarioName { get; set; }
        public string Version { get; set; }
        public string Namespace { get; set; }
        public string Description { get; set; }
        public bool DefaultEnabled { get; set; } = false;

        /// <summary>Namespaces of the mods this scenario needs. They must already be loaded.</summary>
        public List<string> RequiredMods { get; set; }

        /// <summary>Namespaces of scenarios applied first, in order.</summary>
        public List<string> RequiredScenarios { get; set; }

        /// <summary>Namespaces of the system packs this scenario includes, in order.
        /// Applied before this scenario's own data files.</summary>
        public List<string> IncludedSystems { get; set; }

        /// <summary>Data files relative to the scenario folder.</summary>
        public List<string> DataFiles { get; set; }

        /// <summary>Values this scenario contributes to a new game. A later scenario in the
        /// RequiredScenarios chain overwrites only the fields it sets.</summary>
        public ScenarioStart DefaultStart { get; set; }

        public class ScenarioStart
        {
            public string Species { get; set; }
            public string? Colony { get; set; }
            public string? System { get; set; }
            public string? Body { get; set; }
            public string? Theme { get; set; }
            public int? StartingFunds { get; set; }
            public int? MaxSystems { get; set; }
            public bool? EleStart { get; set; }
            public string? FactionName { get; set; }
            public string? FactionAbbreviation { get; set; }

            /// <summary>Human factions founded beside the first player (a multiplayer start). Each gets the first
            /// player's start: the same species, start colony on the same body, funds and starting people, and is a
            /// joinable player slot when the game is hosted. Null or empty: a one-player start.</summary>
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public List<ScenarioPlayer>? AdditionalPlayers { get; set; }
            /// <summary>
            /// Test starts: with end-of-life on, the doom asteroid hits the starting body this many days after the start
            /// (instead of the usual 50 years) and the player has already seen it. Null keeps the normal start.
            /// </summary>
            public double? DoomAsteroidDays { get; set; }

            /// <summary>With end-of-life on: the doom asteroid's diameter, metres (the Warp Tech Start sets Ellie's 5.5 km). Null: the built-in 1 km (AsteroidFactory.DefaultDoomRadiusM).</summary>
            public double? DoomAsteroidDiameterM { get; set; }

            /// <summary>The doom asteroid's bulk material, a PartMat id (its density sets the mass). Empty: the built-in mass.</summary>
            public string DoomAsteroidMaterial { get; set; }

            /// <summary>The doom asteroid's speed relative to its target at impact (with the target's pull), m/s. Null: about 17 km/s.</summary>
            public double? DoomAsteroidSpeedMs { get; set; }

            /// <summary>The doom asteroid's impact angle from the horizontal, degrees (90: straight down). Null: 45, the most likely angle.</summary>
            public double? DoomAsteroidAngleDeg { get; set; }

            /// <summary>Where on the target the doom asteroid lands, degrees (a colony site's frame, see ColonySites). Both must be set.
            /// Null: where its approach meets the surface.</summary>
            public double? DoomAsteroidImpactLatitudeDeg { get; set; }

            /// <inheritdoc cref="DoomAsteroidImpactLatitudeDeg"/>
            public double? DoomAsteroidImpactLongitudeDeg { get; set; }

            /// <summary>
            /// Thrumbrood, the start setting: their nest (a full-size queen and <see cref="ThrumbroodLarvae"/> larvae) is a procedural
            /// system at least this many jumps from the starting system (the nearest such distance that has one; ThrumbroodSettings
            /// MinStartJumps), seeded when that system is first built (ThrumbroodStart). Null or 0: no Thrumbrood.
            /// </summary>
            public int? ThrumbroodJumps { get; set; }

            /// <summary>Stage-1 larvae seeded beside the nest's queen. Null: none.</summary>
            public int? ThrumbroodLarvae { get; set; }

            /// <summary>
            /// An optional pinned master seed. When set, a new game of this scenario starts with this game seed
            /// (New game shows it and keeps it), so the scenario always makes the same galaxy. Null: the seed
            /// chosen on New game is used.
            /// </summary>
            public int? MasterSeed { get; set; }

            /// <summary>Merges starts in order, base first. A later start overwrites a field
            /// only when it sets one: non-null, and for strings non-empty. Null when every
            /// start is null.</summary>
            public static ScenarioStart? Merge(IEnumerable<ScenarioStart?> starts)
            {
                ScenarioStart? merged = null;
                if (starts == null)
                    return null;

                foreach (var start in starts)
                {
                    if (start == null)
                        continue;
                    if (merged == null)
                        merged = new ScenarioStart();

                    if (!string.IsNullOrEmpty(start.Species))
                        merged.Species = start.Species;
                    if (!string.IsNullOrEmpty(start.Colony))
                        merged.Colony = start.Colony;
                    if (!string.IsNullOrEmpty(start.System))
                        merged.System = start.System;
                    if (!string.IsNullOrEmpty(start.Body))
                        merged.Body = start.Body;
                    if (!string.IsNullOrEmpty(start.Theme))
                        merged.Theme = start.Theme;
                    if (start.StartingFunds != null)
                        merged.StartingFunds = start.StartingFunds;
                    if (start.MaxSystems != null)
                        merged.MaxSystems = start.MaxSystems;
                    if (start.EleStart != null)
                        merged.EleStart = start.EleStart;
                    if (!string.IsNullOrEmpty(start.FactionName))
                        merged.FactionName = start.FactionName;
                    if (!string.IsNullOrEmpty(start.FactionAbbreviation))
                        merged.FactionAbbreviation = start.FactionAbbreviation;
                    if (start.AdditionalPlayers != null)
                        merged.AdditionalPlayers = start.AdditionalPlayers;
                    if (start.DoomAsteroidDays != null)
                        merged.DoomAsteroidDays = start.DoomAsteroidDays;
                    if (start.DoomAsteroidDiameterM != null)
                        merged.DoomAsteroidDiameterM = start.DoomAsteroidDiameterM;
                    if (!string.IsNullOrEmpty(start.DoomAsteroidMaterial))
                        merged.DoomAsteroidMaterial = start.DoomAsteroidMaterial;
                    if (start.DoomAsteroidSpeedMs != null)
                        merged.DoomAsteroidSpeedMs = start.DoomAsteroidSpeedMs;
                    if (start.DoomAsteroidAngleDeg != null)
                        merged.DoomAsteroidAngleDeg = start.DoomAsteroidAngleDeg;
                    if (start.DoomAsteroidImpactLatitudeDeg != null)
                        merged.DoomAsteroidImpactLatitudeDeg = start.DoomAsteroidImpactLatitudeDeg;
                    if (start.DoomAsteroidImpactLongitudeDeg != null)
                        merged.DoomAsteroidImpactLongitudeDeg = start.DoomAsteroidImpactLongitudeDeg;
                    if (start.ThrumbroodJumps != null)
                        merged.ThrumbroodJumps = start.ThrumbroodJumps;
                    if (start.ThrumbroodLarvae != null)
                        merged.ThrumbroodLarvae = start.ThrumbroodLarvae;
                    if (start.MasterSeed != null)
                        merged.MasterSeed = start.MasterSeed;
                }

                return merged;
            }
        }

        /// <summary>One of <see cref="ScenarioStart.AdditionalPlayers"/>: its faction name and abbreviation.</summary>
        public class ScenarioPlayer
        {
            public string FactionName { get; set; }
            public string FactionAbbreviation { get; set; }
        }
    }
}

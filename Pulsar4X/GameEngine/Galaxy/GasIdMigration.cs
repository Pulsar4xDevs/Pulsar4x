using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;

namespace Pulsar4X.Galaxy
{
    /// <summary>
    /// Atmospheric gas ids that were renamed (docs/plans/mod-data-coupling.md, step 8). A save stores gas ids in its copy
    /// of the mod data, in <see cref="Game.AtmosphericGases"/> and in every <see cref="AtmosphereDB.Composition"/>;
    /// <see cref="AfterLoad"/> rewrites the old ids. A mod that still names an old id is read as the new one
    /// (<see cref="Current"/>, applied by the mod loader). Systems name their gases by chemical symbol, so no system file
    /// needs this.
    /// </summary>
    public static class GasIdMigration
    {
        /// <summary>Old id → new id. Add a row here whenever a gas id is renamed.</summary>
        public static readonly IReadOnlyDictionary<string, string> Renamed = new Dictionary<string, string>
        {
            ["hyrdogen-chloride"] = "hydrogen-chloride",
            ["hyrdogen-fluoride"] = "hydrogen-fluoride",
            ["hyrdogen-deuteride"] = "hydrogen-deuteride",
            ["kyrpton"] = "krypton",
        };

        /// <summary>The current id for a gas id from any version of the data.</summary>
        public static string Current(string id) => Renamed.TryGetValue(id, out var renamed) ? renamed : id;

        internal static void AfterLoad(Game game)
        {
            if (game.StartingGameData?.AtmosphericGas is { } stored && stored.Keys.Any(Renamed.ContainsKey))
                game.StartingGameData.AtmosphericGas = Rekeyed(stored);
            if (game.AtmosphericGases != null && game.AtmosphericGases.Keys.Any(Renamed.ContainsKey))
                game.AtmosphericGases = new SafeDictionary<string, GasBlueprint>(Rekeyed(game.AtmosphericGases.ToDictionary(g => g.Key, g => g.Value)));
            foreach (var system in game.Systems)
            {
                foreach (var atmosphere in system.GetAllDataBlobsOfType<AtmosphereDB>())
                    Migrate(atmosphere);
            }
            if (game.StartingGameData?.AtmosphericGas is { } startingGases && startingGases.TryGetValue("hydrogen-sulphide", out var storedGas))
                RepairHydrogenSulphide(storedGas);
            if (game.AtmosphericGases != null && game.AtmosphericGases.TryGetValue("hydrogen-sulphide", out var gameGas))
                RepairHydrogenSulphide(gameGas);
        }

        /// <summary>
        /// Basemod once listed iodine under the id "hydrogen-sulphide" too, and it loaded over the real hydrogen sulphide.
        /// A save from then stores iodine's name, symbol and temperatures under "hydrogen-sulphide"; they become hydrogen
        /// sulphide's again. Iodine now has its own id, which such a save has none of, so its atmospheres stay as they are.
        /// </summary>
        static void RepairHydrogenSulphide(GasBlueprint gas)
        {
            if (gas.ChemicalSymbol != "I2")
                return;
            gas.Name = "Hydrogen sulphide";
            gas.ChemicalSymbol = "H2S";
            gas.IsToxicAtPercentage = 0.002f;
            gas.BoilingPoint = -61.0;
            gas.MeltingPoint = -82.0;
        }

        /// <summary>
        /// The gases under their current ids, in the same order: new system generation walks them in order, so an old
        /// save keeps generating what it would have.
        /// </summary>
        static Dictionary<string, GasBlueprint> Rekeyed(IEnumerable<KeyValuePair<string, GasBlueprint>> gases)
        {
            var result = new Dictionary<string, GasBlueprint>();
            foreach (var (id, gas) in gases)
            {
                string current = Current(id);
                gas.UniqueID = current;
                result.TryAdd(current, gas);
            }
            return result;
        }

        /// <summary>An atmosphere's old gas ids become the new ones; an amount under both is added together.</summary>
        internal static void Migrate(AtmosphereDB atmosphere)
        {
            if (atmosphere.Composition == null || !atmosphere.Composition.Keys.Any(Renamed.ContainsKey))
                return;
            var composition = new Dictionary<string, float>();
            foreach (var (id, amount) in atmosphere.Composition)
            {
                string current = Current(id);
                composition[current] = composition.TryGetValue(current, out var already) ? already + amount : amount;
            }
            atmosphere.Composition = composition;
        }
    }
}

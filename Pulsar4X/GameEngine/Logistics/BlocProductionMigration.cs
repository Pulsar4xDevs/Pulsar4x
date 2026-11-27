using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Names;

namespace Pulsar4X.Logistics;

/// <summary>
/// NPC trade fixes (27 Nov 2026): the bloc blueprints now give Americas Compact a food output and Sino-Pacific a
/// stainless steel output (GameData scenarios colonies.json, <c>OutputPerDayPerMillion</c> on their Sell rows), so the
/// blocs that buy those goods are not left short once the starting piles are gone. A save from before that seeded its
/// rows without output: <see cref="AfterLoad"/> gives an NPC colony's matching Sell row the same output, once (a row
/// that already has output, including one a later data change set, is left alone).
/// </summary>
public static class BlocProductionMigration
{
    /// <summary>Colony name, cargo id, units a day per million people. Mirrors the scenario data.</summary>
    public static readonly IReadOnlyList<(string Colony, string CargoId, double PerMillion)> Outputs = new[]
    {
        ("Americas Compact", "food", 6000.0),
        ("Sino-Pacific Coalition", "stainless-steel", 2500.0),
    };

    internal static void AfterLoad(Game game)
    {
        foreach (var manager in game.GlobalManagerDictionary.Values)
            foreach (var colony in manager.GetAllEntitiesWithDataBlob<ColonyMarketPolicyDB>())
                Apply(colony);
    }

    /// <summary>Gives the colony's matching Sell rows their output. Returns the number of rows changed.</summary>
    public static int Apply(Entity colony)
    {
        if (StockRules.IsPlayerColony(colony) || !colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy)
            || !colony.TryGetDataBlob<NameDB>(out var name) || !colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            return 0;
        int changed = 0;
        foreach (var (colonyName, cargoId, perMillion) in Outputs)
        {
            if (!string.Equals(name.DefaultName, colonyName, StringComparison.Ordinal)
                || !policy.Rows.TryGetValue(cargoId, out var row) || row.IsDemand()
                || row.OutputPerDay > 0 || row.OutputPerDayPerMillion > 0)
                continue;
            long pop = info.Population.Values.Sum();
            row.OutputPerDayPerMillion = perMillion;
            row.OutputPerDay = perMillion * pop / 1_000_000.0;
            changed++;
        }
        return changed;
    }
}

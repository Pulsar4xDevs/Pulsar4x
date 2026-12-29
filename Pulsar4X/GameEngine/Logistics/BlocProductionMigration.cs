using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;

namespace Pulsar4X.Logistics;

/// <summary>
/// NPC trade fixes (27 Nov 2026): the bloc blueprints now give Americas Compact a food output and Sino-Pacific a
/// stainless steel output (GameData scenarios colonies.json, <c>OutputPerDayPerMillion</c> on their Sell rows), so the
/// blocs that buy those goods are not left short once the starting piles are gone. A save from before that seeded its
/// rows without output: <see cref="AfterLoad"/> gives an NPC colony's matching Sell row the same output, once (a row
/// that already has output, including one a later data change set, is left alone).
/// Since 30 December 2026 armour needs armour steel: Sino-Pacific makes it and the Euro Consortium, which has none of its
/// ores, buys it. A save from before that gets these two rows.
/// </summary>
public static class BlocProductionMigration
{
    /// <summary>Colony name, cargo id, units a day per million people. Mirrors the scenario data.</summary>
    public static readonly IReadOnlyList<(string Colony, string CargoId, double PerMillion)> Outputs = new[]
    {
        ("Americas Compact", "food", 6000.0),
        ("Sino-Pacific Coalition", "stainless-steel", 2500.0),
    };

    const string ArmourSteel = "armour-steel";
    /// <summary>What Sino-Pacific makes and the Euro Consortium uses, in units a day per million people, and the days of use that the latter keeps. Mirrors the scenario data.</summary>
    const double ArmourSteelMade = 1500, ArmourSteelUsed = 100, ArmourSteelHoldDays = 400;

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
        int changed = ArmourSteelRow(colony, policy, name.DefaultName, info.Population.Values.Sum() / 1_000_000.0) ? 1 : 0;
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

    static bool ArmourSteelRow(Entity colony, ColonyMarketPolicyDB policy, string colonyName, double millions)
    {
        bool makes = colonyName == "Sino-Pacific Coalition";
        if (!makes && colonyName != "Euro Consortium"
            || policy.Rows.TryGetValue(ArmourSteel, out var had) && (had.IsDemand() || had.OutputPerDay > 0 || had.OutputPerDayPerMillion > 0)
            || !colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var faction) || !faction.Data.CargoGoods.Contains(ArmourSteel))
            return false;
        decimal ask = EnergyPricing.SeedAsk(colony.Manager?.Game, faction, ArmourSteel);
        policy.Rows[ArmourSteel] = makes
            ? new MarketPolicyRow { CargoId = ArmourSteel, Ask = ask, OutputPerDay = ArmourSteelMade * millions, OutputPerDayPerMillion = ArmourSteelMade }
            : new MarketPolicyRow { CargoId = ArmourSteel, Ask = ask, Bid = ask * 0.75m, BidFactor = 0.75, UsePerDay = ArmourSteelUsed * millions, Min = (long)(ArmourSteelHoldDays * ArmourSteelUsed * millions) };
        return true;
    }
}

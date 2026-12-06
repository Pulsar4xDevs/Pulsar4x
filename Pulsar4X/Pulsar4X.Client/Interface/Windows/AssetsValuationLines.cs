using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>One line of the assets valuation: a label and its amount in credits.</summary>
public sealed record AssetsValuationRow(string Label, string Amount);

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md): the "Assets valuation" lines the ledger window and the
/// scenario creator show, without ImGui. The rows are the five categories and Total; population is a
/// separate line with its head count, never in the rows and never in the total.
/// </summary>
public static class AssetsValuationLines
{
    public const string Heading = "Assets valuation";
    public const string Unavailable = "Assets valuation is not available.";

    /// <summary>Bank, Ships, Installations/components, Stockpiles, Tech, then Total (the view's total), at build cost.
    /// TODO (valuation v2 run 2): show market price in brackets, the In production line and the liabilities.</summary>
    public static IReadOnlyList<AssetsValuationRow> Rows(AssetsValuationView valuation) => new[]
    {
        new AssetsValuationRow("Bank", LedgerTree.Money(valuation.Bank.Build)),
        new AssetsValuationRow("Ships", LedgerTree.Money(valuation.Ships.Build)),
        new AssetsValuationRow("Installations/components", LedgerTree.Money(valuation.InstallationsAndComponents.Build)),
        new AssetsValuationRow("Stockpiles", LedgerTree.Money(valuation.Stockpiles.Build)),
        new AssetsValuationRow("Tech", LedgerTree.Money(valuation.Tech.Build)),
        new AssetsValuationRow("Total", LedgerTree.Money(valuation.Total.Build)),
    };

    /// <summary>"Population: 9,000 (not valued yet)".</summary>
    public static string PopulationLine(long headCount)
        => "Population: " + headCount.ToString("N0", CultureInfo.CurrentCulture) + " (not valued yet)";
}

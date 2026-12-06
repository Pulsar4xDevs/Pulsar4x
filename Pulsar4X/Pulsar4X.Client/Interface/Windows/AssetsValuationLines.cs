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

    /// <summary>Bank, Ships, Installations/components, Stockpiles, Tech, then Total (the view's total).</summary>
    public static IReadOnlyList<AssetsValuationRow> Rows(AssetsValuationView valuation) => new[]
    {
        new AssetsValuationRow("Bank", LedgerTree.Money(valuation.Bank)),
        new AssetsValuationRow("Ships", LedgerTree.Money(valuation.Ships)),
        new AssetsValuationRow("Installations/components", LedgerTree.Money(valuation.InstallationsAndComponents)),
        new AssetsValuationRow("Stockpiles", LedgerTree.Money(valuation.Stockpiles)),
        new AssetsValuationRow("Tech", LedgerTree.Money(valuation.Tech)),
        new AssetsValuationRow("Total", LedgerTree.Money(valuation.Total)),
    };

    /// <summary>"Population: 9,000 (not valued yet)".</summary>
    public static string PopulationLine(long headCount)
        => "Population: " + headCount.ToString("N0", CultureInfo.CurrentCulture) + " (not valued yet)";
}

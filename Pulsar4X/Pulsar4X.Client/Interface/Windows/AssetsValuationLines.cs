using System.Collections.Generic;
using System.Globalization;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>One line of the assets valuation: a label and its amount in credits. A <see cref="Detail"/> line
/// explains the line above it (the bank's ledger balance and liabilities) and is not added into Total.</summary>
public sealed record AssetsValuationRow(string Label, string Amount, bool Detail = false);

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md): the "Assets valuation" lines the ledger window and the
/// scenario creator show, without ImGui. Each category shows its build cost, then its market price in
/// brackets: "$530.00 ($673.00)". Under Bank: the ledger balance and the two accrued liabilities it is
/// net of. Population is a separate line with its head count, never in the rows and never in the total.
/// </summary>
public static class AssetsValuationLines
{
    public const string Heading = "Assets valuation";
    public const string Unavailable = "Assets valuation is not available.";
    public const string ValueNote = "Build cost, then market price in brackets.";

    /// <summary>Bank (with its ledger balance and liabilities under it), Ships, Installations/components,
    /// Stockpiles, In production, Tech, then Total (the view's total).</summary>
    public static IReadOnlyList<AssetsValuationRow> Rows(AssetsValuationView valuation) => new[]
    {
        new AssetsValuationRow("Bank", Both(valuation.Bank)),
        new AssetsValuationRow("Ledger balance", LedgerTree.Money(valuation.LedgerBalance), Detail: true),
        new AssetsValuationRow("Accrued wages", LedgerTree.Money(-valuation.AccruedWages), Detail: true),
        new AssetsValuationRow("Accrued lab costs", LedgerTree.Money(-valuation.AccruedLabCosts), Detail: true),
        new AssetsValuationRow("Ships", Both(valuation.Ships)),
        new AssetsValuationRow("Installations/components", Both(valuation.InstallationsAndComponents)),
        new AssetsValuationRow("Stockpiles", Both(valuation.Stockpiles)),
        new AssetsValuationRow("In production", Both(valuation.InProduction)),
        new AssetsValuationRow("Tech", Both(valuation.Tech)),
        new AssetsValuationRow("Total", Both(valuation.Total)),
    };

    /// <summary>"$530.00 ($673.00)": build cost, then market price in brackets.</summary>
    public static string Both(AssetsValue value)
        => LedgerTree.Money(value.Build) + " (" + LedgerTree.Money(value.Market) + ")";

    /// <summary>"Population: 9,000 (not valued yet)".</summary>
    public static string PopulationLine(long headCount)
        => "Population: " + headCount.ToString("N0", CultureInfo.CurrentCulture) + " (not valued yet)";
}

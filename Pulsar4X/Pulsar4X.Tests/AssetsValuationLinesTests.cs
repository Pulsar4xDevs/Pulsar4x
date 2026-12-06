using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md), run 2: the ledger window's "Assets valuation" lines. The
/// labels are exact, Total is the view's total, and population is a separate unscored line that is never
/// added to the total.
/// </summary>
[TestFixture]
[SetCulture("en-US")]
public class AssetsValuationLinesTests
{
    static readonly AssetsValuationView View = new(
        Bank: new(25_000_000m, 25_000_000m),
        Ships: new(15_636_853.64m, 78_184_268.20m),
        InstallationsAndComponents: new(26_966_043.50m, 134_830_217.50m),
        Stockpiles: new(81_951_103.92m, 409_755_519.60m),
        InProduction: AssetsValue.Zero,
        Tech: new(1_000m, 1_000m),
        Total: new(25_000_000m + 15_636_853.64m + 26_966_043.50m + 81_951_103.92m + 1_000m,
            25_000_000m + 78_184_268.20m + 134_830_217.50m + 409_755_519.60m + 1_000m),
        PopulationHeadCount: 9_000);

    [Test]
    public void Rows_AreTheFiveCategoriesThenTotal_WithExactLabels()
    {
        var rows = AssetsValuationLines.Rows(View);

        Assert.That(AssetsValuationLines.Heading, Is.EqualTo("Assets valuation"));
        Assert.That(rows.Select(r => r.Label), Is.EqualTo(new[]
        {
            "Bank", "Ships", "Installations/components", "Stockpiles", "Tech", "Total",
        }));
        Assert.That(rows.Select(r => r.Amount), Is.EqualTo(new[]
        {
            "$25,000,000.00", "$15,636,853.64", "$26,966,043.50", "$81,951,103.92", "$1,000.00", "$149,555,001.06",
        }));
    }

    [Test]
    public void Population_IsItsOwnLine_AndNeverInTheRowsOrTheTotal()
    {
        var crowded = View with { PopulationHeadCount = 8_000_000_000 };

        Assert.That(AssetsValuationLines.PopulationLine(crowded.PopulationHeadCount),
            Is.EqualTo("Population: 8,000,000,000 (not valued yet)"));
        var rows = AssetsValuationLines.Rows(crowded);
        Assert.That(rows.Any(r => r.Label.Contains("Population")), Is.False);
        Assert.That(rows.Single(r => r.Label == "Total").Amount, Is.EqualTo(AssetsValuationLines.Rows(View).Single(r => r.Label == "Total").Amount));
        Assert.That(rows.Single(r => r.Label == "Total").Amount, Is.EqualTo(LedgerTree.Money((View.Bank + View.Ships + View.InstallationsAndComponents + View.Stockpiles + View.InProduction + View.Tech).Build)));
    }
}

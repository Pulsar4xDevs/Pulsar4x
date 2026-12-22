using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Tests;

/// <summary>Pure state, ordering and formatting for the Market tab Profit hints panel, and its read-once cache.</summary>
[TestFixture]
public class ProfitHintsUiTests
{
    static ProfitHint Hint(string id, decimal margin, long? demand, decimal cost = 10m, string name = "")
        => new(id, name.Length > 0 ? name : id, cost + margin, cost, margin, cost > 0 ? margin / cost * 100m : null,
            demand, demand is long d ? (cost + margin) * d : null, demand is long q ? margin * q : null, "Their Office");

    static ProfitHintsView Ready(params ProfitHint[] hints) => new(7, true, hints, Array.Empty<string>(), null);

    [Test]
    public void State_AndMessage()
    {
        Assert.That(ProfitHintsUi.StateOf(null), Is.EqualTo(PriceIntelState.None));
        Assert.That(ProfitHintsUi.Message(null), Is.EqualTo(ProfitHintsUi.NoneMessage));

        var locked = ProfitHintsView.Locked(7, "no head");
        Assert.That(ProfitHintsUi.StateOf(locked), Is.EqualTo(PriceIntelState.Locked));
        Assert.That(ProfitHintsUi.Message(locked), Is.EqualTo("no head"));
        Assert.That(ProfitHintsUi.Message(ProfitHintsView.Locked(7, "")), Is.EqualTo(ProfitHintsUi.LockedFallback));

        Assert.That(ProfitHintsUi.StateOf(ProfitHintsView.Empty(7)), Is.EqualTo(PriceIntelState.Empty));
        Assert.That(ProfitHintsUi.Message(ProfitHintsView.Empty(7)), Is.EqualTo(ProfitHintsUi.EmptyMessage));

        Assert.That(ProfitHintsUi.StateOf(Ready(Hint("a", 1m, 1))), Is.EqualTo(PriceIntelState.Ready));
    }

    [Test]
    public void Sort_ExpectedProfitThenMarginThenName()
    {
        var sorted = ProfitHintsUi.Sort(new[]
        {
            Hint("low", 10m, 1),          // 10
            Hint("high", 2m, 100),        // 200
            Hint("unknown", 50m, null),   // 50
            Hint("zeta", 5m, 2, name: "Zeta"),   // 10, smaller margin than "low"
        });
        Assert.That(sorted.Select(h => h.CargoId), Is.EqualTo(new[] { "high", "unknown", "low", "zeta" }));
        Assert.That(ProfitHintsUi.Sort(null), Is.Empty);
    }

    [Test]
    public void Row_FormatsEveryColumn()
    {
        var row = ProfitHintsUi.Row(Hint("plastic", 2.5m, 1200, name: "Plastic"));
        Assert.That(row.Name, Is.EqualTo("Plastic"));
        Assert.That(row.SellPrice, Is.EqualTo("12.5 cr"));
        Assert.That(row.UnitCost, Is.EqualTo("10 cr"));
        Assert.That(row.Margin, Is.EqualTo("+2.5 cr"));
        Assert.That(row.MarginPercent, Is.EqualTo("25%"));
        Assert.That(row.Demand, Is.EqualTo("1,200"));
        Assert.That(row.Profit, Is.EqualTo("+3000 cr"));
        Assert.That(row.Buyer, Is.EqualTo("Their Office"));

        var unknown = ProfitHintsUi.Row(Hint("x", 1m, null, cost: 0m));
        Assert.That(unknown.Demand, Is.EqualTo("?"));
        Assert.That(unknown.Profit, Is.EqualTo("—"));
        Assert.That(unknown.MarginPercent, Is.EqualTo("—"));
    }

    [Test]
    public void SkippedLine_AndHeadLine()
    {
        Assert.That(ProfitHintsUi.SkippedLine(Ready()), Is.EqualTo(""));
        var view = new ProfitHintsView(7, true, new[] { Hint("p", 2m, 5, name: "Plastic") }, new[] { "Gear (recipe cycle)" }, null);
        Assert.That(ProfitHintsUi.SkippedLine(view), Is.EqualTo("Not costed: Gear (recipe cycle)"));
        Assert.That(ProfitHintsUi.HeadLine(view),
            Is.EqualTo("Profit hints: make Plastic, sells at 12 cr (Their Office), +2 cr a unit over cost."));
        Assert.That(ProfitHintsUi.HeadLine(null), Is.EqualTo(""));
        Assert.That(ProfitHintsUi.HeadLine(ProfitHintsView.Locked(7, "no head")), Is.EqualTo("Profit hints: no head"));
    }

    [Test]
    public void Cache_ReadsOnce_UntilRefresh_AndStoresAThrowAsLocked()
    {
        var cache = new ProfitHintsCache();
        var owner = new object();
        ProfitHintsView Fetch(int id) => ProfitHintsView.Empty(id);
        cache.Get(owner, 7, Fetch);
        cache.Get(owner, 7, Fetch);
        Assert.That(cache.Fetches, Is.EqualTo(1));
        cache.Refresh(owner, 7, Fetch);
        Assert.That(cache.Fetches, Is.EqualTo(2));

        var thrown = cache.Refresh(owner, 8, _ => throw new InvalidOperationException("boom"));
        Assert.That(thrown.Unlocked, Is.False);
        Assert.That(thrown.Reason, Does.Contain("boom"));
    }
}

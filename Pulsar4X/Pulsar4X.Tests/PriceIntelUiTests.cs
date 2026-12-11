using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;

namespace Pulsar4X.Tests;

/// <summary>Pure price-intel panel logic: state, sorting, spread and money text, and the on-demand cache.</summary>
[TestFixture]
public class PriceIntelUiTests
{
    static PriceIntelQuote Quote(int colony, string name, decimal price, decimal spread, long qty = 5, string faction = "UEC")
        => new(colony, name, 1, faction, price, qty, spread);

    static PriceIntelGood Good(string id, string name, params PriceIntelQuote[] bids)
        => new(id, name, 10m, 8m, bids, Array.Empty<PriceIntelQuote>());

    [Test]
    public void StateOf_SeparatesNoneLockedEmptyAndReady()
    {
        Assert.That(PriceIntelUi.StateOf(null), Is.EqualTo(PriceIntelState.None));
        Assert.That(PriceIntelUi.StateOf(PriceIntelView.Locked(1, "x")), Is.EqualTo(PriceIntelState.Locked));
        Assert.That(PriceIntelUi.StateOf(PriceIntelView.Empty(1)), Is.EqualTo(PriceIntelState.Empty));
        var ready = new PriceIntelView(1, true, new[] { Good("fe", "Iron", Quote(2, "B", 12, 2)) }, null);
        Assert.That(PriceIntelUi.StateOf(ready), Is.EqualTo(PriceIntelState.Ready));
    }

    [Test]
    public void Message_ShowsTheReason_AndFallsBackWhenThereIsNone()
    {
        const string locked = "Price intel is locked: no market head is seated.";
        Assert.That(PriceIntelUi.Message(PriceIntelView.Locked(1, locked)), Is.EqualTo(locked));
        Assert.That(PriceIntelUi.Message(PriceIntelView.Locked(1, "")), Is.EqualTo(PriceIntelUi.LockedFallback));
        Assert.That(PriceIntelUi.Message(PriceIntelView.Locked(1, null!)), Is.EqualTo(PriceIntelUi.LockedFallback));
        Assert.That(PriceIntelUi.Message(PriceIntelView.Empty(1)), Is.EqualTo(PriceIntelUi.EmptyMessage));
        Assert.That(PriceIntelUi.Message(null), Is.EqualTo(PriceIntelUi.NoneMessage));
        var ready = new PriceIntelView(1, true, new[] { Good("fe", "Iron", Quote(2, "B", 12, 2)) }, null);
        Assert.That(PriceIntelUi.Message(ready), Is.EqualTo(""));
    }

    [Test]
    public void SortBids_HighestPriceFirst_ThenSpread_ThenName()
    {
        var sorted = PriceIntelUi.SortBids(new[]
        {
            Quote(3, "Zed", 12, 2),
            Quote(2, "Alpha", 14, 4),
            Quote(5, "Mid", 12, 3),
            Quote(4, "Beta", 12, 3),
        });
        Assert.That(sorted.Select(q => q.ColonyName), Is.EqualTo(new[] { "Alpha", "Beta", "Mid", "Zed" }));
    }

    [Test]
    public void SortAsks_LowestPriceFirst()
    {
        var sorted = PriceIntelUi.SortAsks(new[]
        {
            Quote(3, "Zed", 6, 2),
            Quote(2, "Alpha", 5, 3),
            Quote(4, "Beta", 6, 2),
        });
        Assert.That(sorted.Select(q => q.ColonyName), Is.EqualTo(new[] { "Alpha", "Beta", "Zed" }));
    }

    [Test]
    public void Sorts_AreNullSafe()
    {
        Assert.That(PriceIntelUi.SortBids(null), Is.Empty);
        Assert.That(PriceIntelUi.SortAsks(null), Is.Empty);
        Assert.That(PriceIntelUi.SortGoods(null), Is.Empty);
        var goods = PriceIntelUi.SortGoods(new[]
        {
            Good("b", "beta", Quote(2, "x", 12, 2)),
            Good("a", null!, Quote(2, "x", 12, 2)),
            Good("c", "Alpha", Quote(2, "x", 12, 2)),
        });
        Assert.That(goods.Select(g => g.CargoId), Is.EqualTo(new[] { "a", "c", "b" }));
    }

    [Test]
    public void SpreadText_CarriesASign_AndMoneyIsInvariant()
    {
        Assert.That(PriceIntelUi.SpreadText(1.5m), Is.EqualTo("+1.5 cr"));
        Assert.That(PriceIntelUi.SpreadText(-2m), Is.EqualTo("-2 cr"));
        Assert.That(PriceIntelUi.SpreadText(0m), Is.EqualTo("0 cr"));
        Assert.That(PriceIntelUi.Money(null), Is.EqualTo("—"));
        Assert.That(PriceIntelUi.Money(12.25m), Is.EqualTo("12.25 cr"));
        Assert.That(PriceIntelUi.Quantity(1234567), Is.EqualTo("1,234,567"));
    }

    [Test]
    public void Row_NeverReturnsNull_ForNullOrPercentText()
    {
        var row = PriceIntelUi.Row(new PriceIntelQuote(2, null!, 1, "100% Co %s", 3m, 7, 1m));
        Assert.That(row.Colony, Is.EqualTo(""));
        Assert.That(row.Faction, Is.EqualTo("100% Co %s"), "kept as-is; the panel draws it with TextUnformatted");
        Assert.That(row.Price, Is.EqualTo("3 cr"));
        Assert.That(row.Quantity, Is.EqualTo("7"));
        Assert.That(row.Spread, Is.EqualTo("+1 cr"));
    }

    [Test]
    public void GoodHeading_ShowsOurPrices_AndTheBestSpread()
    {
        var good = new PriceIntelGood("fe", "Iron", 10m, null,
            new[] { Quote(2, "B", 12, 2), Quote(3, "C", 15, 5) },
            new[] { Quote(4, "D", 6, 3) });
        Assert.That(PriceIntelUi.BestSpread(good), Is.EqualTo(5m));
        Assert.That(PriceIntelUi.GoodHeading(good), Is.EqualTo("Iron  (our ask 10 cr, our bid —)  best +5 cr"));

        var bare = new PriceIntelGood("fe", null!, null, null, Array.Empty<PriceIntelQuote>(), Array.Empty<PriceIntelQuote>());
        Assert.That(PriceIntelUi.BestSpread(bare), Is.Null);
        Assert.That(PriceIntelUi.GoodHeading(bare), Is.EqualTo("fe  (our ask —, our bid —)"));
        Assert.That(PriceIntelUi.IdOf(bare), Is.EqualTo("fe"));
    }

    [Test]
    public void Cache_ReadsOnce_UntilRefresh()
    {
        var cache = new PriceIntelCache();
        var owner = new object();
        int calls = 0;
        PriceIntelView? Fetch(int id) { calls++; return PriceIntelView.Empty(id); }

        Assert.That(cache.Peek(owner, 7), Is.Null);
        cache.Get(owner, 7, Fetch);
        cache.Get(owner, 7, Fetch);
        cache.Get(owner, 7, Fetch);
        Assert.That(calls, Is.EqualTo(1), "later frames use the cache");
        Assert.That(cache.Peek(owner, 7), Is.Not.Null);

        cache.Refresh(owner, 7, Fetch);
        Assert.That(calls, Is.EqualTo(2), "Refresh reads again");

        cache.Get(owner, 8, Fetch);
        Assert.That(calls, Is.EqualTo(3), "another colony is its own entry");
        cache.Get(owner, 7, Fetch);
        Assert.That(calls, Is.EqualTo(3));
    }

    [Test]
    public void Cache_DropsEntries_WhenTheClientChanges()
    {
        var cache = new PriceIntelCache();
        var first = new object();
        var second = new object();
        int calls = 0;
        PriceIntelView? Fetch(int id) { calls++; return PriceIntelView.Empty(id); }

        cache.Get(first, 7, Fetch);
        Assert.That(cache.Peek(second, 7), Is.Null, "a new game's client must not see the old game's result");
        cache.Get(second, 7, Fetch);
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void Cache_StoresAThrowOrNull_AsALockedResult_WithoutThrowing()
    {
        var cache = new PriceIntelCache();
        var owner = new object();
        var thrown = cache.Refresh(owner, 7, _ => throw new InvalidOperationException("boom"));
        Assert.That(PriceIntelUi.StateOf(thrown), Is.EqualTo(PriceIntelState.Locked));
        Assert.That(thrown.Reason, Does.Contain("boom"));

        var none = cache.Refresh(owner, 7, _ => null);
        Assert.That(PriceIntelUi.StateOf(none), Is.EqualTo(PriceIntelState.Locked));
        Assert.That(none.Reason, Is.EqualTo("not connected"));
    }
}

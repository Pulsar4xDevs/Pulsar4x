using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Market/industry tag bands keep the correct handle, caption, value, and colour key.</summary>
[TestFixture]
public class WarehouseTagLayoutTests
{
    static PeakedLabelBoxSize Measure(string text)
        => PeakedLabelUi.Measure(text.Length * 7f, 10f);

    static WarehouseRangeState Lay(
        long? industryMin = null,
        long? marketMax = null,
        long stock = 25,
        long? marketMin = null,
        long? industryMax = null)
        => WarehouseRangeUi.Layout(marketMin, industryMin, industryMax, marketMax, stock, 0, true, true);

    [Test]
    public void PlaceBands_CarriesTheCorrectHandleTextValueAndColourKey()
    {
        // Matches the 9058a7f8 playtest: Sell 100 and Recycle 50 must not show as "Make 0".
        var state = Lay(stock: 25, marketMax: 100, industryMax: 50);
        Assert.That(state.MarketMax, Is.EqualTo(100));
        Assert.That(state.IndustryMax, Is.EqualTo(50));

        const float clipLeft = 0f, clipRight = 400f;
        var (trackLeft, trackRight) = PeakedLabelUi.InsetTrack(
            clipLeft, clipRight, 40f, 40f, minTrack: 40f, pad: 2f);
        var (market, industry) = WarehouseTagLayout.PlaceBands(
            state, Measure, trackLeft, trackRight - trackLeft, clipLeft, clipRight);

        Assert.That(market.Select(t => t.Handle), Is.EquivalentTo(new[]
        {
            WarehouseHandle.MarketMin, WarehouseHandle.MarketMax,
        }));
        Assert.That(industry.Select(t => t.Handle), Is.EquivalentTo(new[]
        {
            WarehouseHandle.IndustryMin, WarehouseHandle.IndustryMax,
        }));

        var buy = market.Single(t => t.Handle == WarehouseHandle.MarketMin);
        var sell = market.Single(t => t.Handle == WarehouseHandle.MarketMax);
        var make = industry.Single(t => t.Handle == WarehouseHandle.IndustryMin);
        var recycle = industry.Single(t => t.Handle == WarehouseHandle.IndustryMax);

        Assert.That(buy.Text, Is.EqualTo("Buy 0"));
        Assert.That(buy.Value, Is.EqualTo(0));
        Assert.That(buy.IsMarket, Is.True);
        Assert.That(buy.Enabled, Is.True);

        Assert.That(sell.Text, Is.EqualTo("Sell 100"));
        Assert.That(sell.Value, Is.EqualTo(100));
        Assert.That(sell.IsMarket, Is.True, "Sell is amber, not industry blue");
        Assert.That(sell.Enabled, Is.True);

        Assert.That(make.Text, Is.EqualTo("Make 0"));
        Assert.That(make.Value, Is.EqualTo(0));
        Assert.That(make.IsMarket, Is.False);

        Assert.That(recycle.Text, Is.EqualTo("Recycle 50"));
        Assert.That(recycle.Value, Is.EqualTo(50));
        Assert.That(recycle.IsMarket, Is.False, "Recycle is industry blue, not market amber");
        Assert.That(recycle.Enabled, Is.True);

        Assert.That(market.Select(t => t.Text), Is.EquivalentTo(new[] { "Buy 0", "Sell 100" }));
        Assert.That(industry.Select(t => t.Text), Is.EquivalentTo(new[] { "Make 0", "Recycle 50" }));
        Assert.That(sell.Placement.PeakX, Is.GreaterThan(buy.Placement.PeakX));
        Assert.That(recycle.Placement.PeakX, Is.GreaterThan(make.Placement.PeakX));
    }

    [Test]
    public void HitTag_PrefersTheTagUnderThePointer_AndIgnoresDisabledTags()
    {
        var state = Lay(stock: 25, marketMax: 100, industryMax: 50);
        const float left = 0f, width = 400f, clipLeft = 0f, clipRight = 400f;
        const float marketEdgeY = 80f, industryEdgeY = 120f;
        var (market, industry) = WarehouseTagLayout.PlaceBands(
            state, Measure, left, width, clipLeft, clipRight);
        var sell = market.Single(t => t.Handle == WarehouseHandle.MarketMax);
        var recycle = industry.Single(t => t.Handle == WarehouseHandle.IndustryMax);
        float tagH = Measure("Sell 100").Height;

        var sellRect = WarehouseTagLayout.TagRect(sell, marketEdgeY, tagH, PeakedLabelPointing.Down);
        float sellX = (sellRect.left + sellRect.right) * 0.5f;
        float sellY = (sellRect.top + sellRect.bottom) * 0.5f;
        var hitSell = WarehouseTagLayout.HitTag(
            market, industry, sellX, sellY, marketEdgeY, industryEdgeY, tagH);
        Assert.That(hitSell, Is.Not.Null);
        Assert.That(hitSell!.Value.Handle, Is.EqualTo(WarehouseHandle.MarketMax));
        Assert.That(hitSell.Value.Value, Is.EqualTo(100));

        var recRect = WarehouseTagLayout.TagRect(recycle, industryEdgeY, tagH, PeakedLabelPointing.Up);
        var hitRecycle = WarehouseTagLayout.HitTag(
            market, industry, (recRect.left + recRect.right) * 0.5f,
            (recRect.top + recRect.bottom) * 0.5f, marketEdgeY, industryEdgeY, tagH);
        Assert.That(hitRecycle, Is.Not.Null);
        Assert.That(hitRecycle!.Value.Handle, Is.EqualTo(WarehouseHandle.IndustryMax));

        Assert.That(
            WarehouseTagLayout.HitTag(market, industry, 10f, 10f, marketEdgeY, industryEdgeY, tagH),
            Is.Null);

        // A non-recyclable row omits Recycle entirely: no handle and no tag.
        var raw = WarehouseRangeUi.Layout(null, null, null, 100, 25, 0, true, true, canRecycle: false);
        var placed = WarehouseTagLayout.PlaceBands(raw, Measure, left, width, clipLeft, clipRight);
        Assert.That(placed.industry.Select(t => t.Handle), Is.EqualTo(new[] { WarehouseHandle.IndustryMin }));
        Assert.That(placed.industry.Any(t => t.Handle == WarehouseHandle.IndustryMax), Is.False);
        Assert.That(placed.market.Select(t => t.Handle), Is.EqualTo(new[] { WarehouseHandle.MarketMin, WarehouseHandle.MarketMax }));
        Assert.That(WarehouseTagLayout.HandlesFor(false), Is.EqualTo(new[]
        {
            WarehouseHandle.MarketMin, WarehouseHandle.IndustryMin, WarehouseHandle.MarketMax
        }));
        Assert.That(WarehouseTagLayout.HandlesFor(true), Is.EqualTo(WarehouseTagLayout.Handles));
    }

    [Test]
    public void PlaceBands_OmitsRecycle_WhenTheRowCannotBeRecycled()
    {
        const float left = 100f, width = 400f, clipLeft = 80f, clipRight = 540f;
        var recyclable = WarehouseRangeUi.Layout(10, 20, 50, 80, 40, 0, true, true, canRecycle: true);
        var (market, industry) = WarehouseTagLayout.PlaceBands(recyclable, Measure, left, width, clipLeft, clipRight);
        Assert.That(industry.Select(t => t.Handle).ToArray(),
            Is.EqualTo(new[] { WarehouseHandle.IndustryMin, WarehouseHandle.IndustryMax }));
        Assert.That(industry.Single(t => t.Handle == WarehouseHandle.IndustryMax).Text, Does.StartWith("Recycle"));

        var raw = WarehouseRangeUi.Layout(10, 20, 50, 80, 40, 0, true, true, canRecycle: false);
        var placed = WarehouseTagLayout.PlaceBands(raw, Measure, left, width, clipLeft, clipRight);
        Assert.That(placed.industry.Select(t => t.Handle).ToArray(),
            Is.EqualTo(new[] { WarehouseHandle.IndustryMin }));
        Assert.That(placed.industry.Single().Text, Does.StartWith("Make"));
        Assert.That(placed.market.Count, Is.EqualTo(2));
    }
}

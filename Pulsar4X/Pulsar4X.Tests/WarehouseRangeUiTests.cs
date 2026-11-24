using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Handle maths for the warehouse four-handle slider. No ImGui and no game.</summary>
[TestFixture]
public class WarehouseRangeUiTests
{
    [Test]
    public void Layout_MapsStockRuleMinToIndustryMin_AndMaxToMarketMax()
    {
        var state = WarehouseRangeUi.Layout(10, 80, stock: 40, queued: 0, industrySeatFilled: true, marketSeatFilled: true);
        Assert.That(state.AxisMin, Is.EqualTo(0));
        Assert.That(state.AxisMax, Is.EqualTo(200));
        Assert.That(state.IndustryMin, Is.EqualTo(10));
        Assert.That(state.MarketMax, Is.EqualTo(80));
        Assert.That(state.IndustryMinSet, Is.True);
        Assert.That(state.MarketMaxSet, Is.True);
        Assert.That(state.IndustryMinEnabled, Is.True);
        Assert.That(state.MarketMaxEnabled, Is.True);
        Assert.That(state.MarketMin, Is.EqualTo(0));
        Assert.That(state.IndustryMax, Is.EqualTo(10 + (80 - 10) / 2));
        Assert.That(state.Stock, Is.EqualTo(40));
        Assert.That(state.MarketMin <= state.IndustryMin && state.IndustryMin <= state.IndustryMax && state.IndustryMax <= state.MarketMax, Is.True);
        Assert.That(WarehouseRangeUi.BoundValues(state), Is.EqualTo(((long?)10, (long?)80)));
    }

    [Test]
    public void Layout_ParksPlaceholders_WhenBoundsAreUnset()
    {
        var state = WarehouseRangeUi.Layout(null, null, stock: 20, queued: 0, industrySeatFilled: true, marketSeatFilled: true);
        Assert.That(state.AxisMax, Is.EqualTo(100));
        Assert.That(state.IndustryMin, Is.EqualTo(0));
        Assert.That(state.MarketMax, Is.EqualTo(100));
        Assert.That(state.IndustryMinSet, Is.False);
        Assert.That(state.MarketMaxSet, Is.False);
        Assert.That(state.MarketMin, Is.EqualTo(0));
        Assert.That(state.IndustryMax, Is.EqualTo(50));
        Assert.That(state.Stock, Is.EqualTo(20));
        Assert.That(WarehouseRangeUi.BoundValues(state), Is.EqualTo(((long?)null, (long?)null)));
    }

    [Test]
    public void SeatsGateTheBoundHandles_UnboundHandlesStayDisabled()
    {
        var none = WarehouseRangeUi.Layout(10, 80, 40, 0, industrySeatFilled: false, marketSeatFilled: false);
        Assert.That(none.IndustryMinEnabled, Is.False);
        Assert.That(none.MarketMaxEnabled, Is.False);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.IndustryMin, true, false), Is.True);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.MarketMax, true, false), Is.False);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.MarketMin, true, true), Is.False);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.IndustryMax, true, true), Is.False);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.IndustryMin), Is.True);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.MarketMax), Is.True);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.MarketMin), Is.False);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.IndustryMax), Is.False);
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMin, true, true), Is.EqualTo(WarehouseRangeUi.MarketMinNeedsEngine));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMax, true, true), Is.EqualTo(WarehouseRangeUi.IndustryMaxNeedsEngine));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMin, false, true), Is.EqualTo(WarehouseStockUi.MinHiddenHint));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMax, true, false), Is.EqualTo(WarehouseStockUi.MaxHiddenHint));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMin, true, true), Is.EqualTo(WarehouseRangeUi.IndustryMinTooltip));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMax, true, true), Is.EqualTo(WarehouseRangeUi.MarketMaxTooltip));
    }

    [Test]
    public void Drag_KeepsMarketMin_IndustryMin_IndustryMax_MarketMax_AndPushesTheOtherBound()
    {
        var state = WarehouseRangeUi.Layout(10, 80, 40, 0, true, true);
        var up = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMin, 90);
        Assert.That(up.IndustryMin, Is.EqualTo(90));
        Assert.That(up.MarketMax, Is.EqualTo(90), "industry min may raise market max so the order holds");
        Assert.That(up.IndustryMax, Is.EqualTo(90));
        Assert.That(up.MarketMin, Is.EqualTo(0));
        Assert.That(up.IndustryMinSet && up.MarketMaxSet, Is.True);

        var down = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 5);
        Assert.That(down.MarketMax, Is.EqualTo(5));
        Assert.That(down.IndustryMin, Is.EqualTo(5), "market max may lower industry min so the order holds");
        Assert.That(down.IndustryMax, Is.EqualTo(5));
        Assert.That(down.MarketMin, Is.EqualTo(0));

        var ignored = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMin, 40);
        Assert.That(ignored, Is.EqualTo(state), "unbound handles are not interactive");
        var noSeat = WarehouseRangeUi.Layout(10, 80, 40, 0, industrySeatFilled: false, marketSeatFilled: true);
        Assert.That(WarehouseRangeUi.Drag(noSeat, WarehouseHandle.IndustryMin, 50), Is.EqualTo(noSeat));
    }

    [Test]
    public void Drag_DoesNotSetTheOtherBound_WhenItWasUnsetAndUnpushed()
    {
        var state = WarehouseRangeUi.Layout(null, null, 20, 0, true, true);
        var onlyMin = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMin, 30);
        Assert.That(onlyMin.IndustryMin, Is.EqualTo(30));
        Assert.That(onlyMin.IndustryMinSet, Is.True);
        Assert.That(onlyMin.MarketMaxSet, Is.False);
        Assert.That(onlyMin.MarketMax, Is.EqualTo(100));
        Assert.That(WarehouseRangeUi.BoundValues(onlyMin), Is.EqualTo(((long?)30, (long?)null)));

        var onlyMax = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 40);
        Assert.That(onlyMax.MarketMax, Is.EqualTo(40));
        Assert.That(onlyMax.MarketMaxSet, Is.True);
        Assert.That(onlyMax.IndustryMinSet, Is.False);
        Assert.That(WarehouseRangeUi.BoundValues(onlyMax), Is.EqualTo(((long?)null, (long?)40)));
    }

    [Test]
    public void ValuePixelMapping_IsReversibleOnTheTrack_AndHitsPreferEnabledHandles()
    {
        const double left = 100;
        const double width = 200;
        Assert.That(WarehouseRangeUi.ValueToPx(0, 0, 100, left, width), Is.EqualTo(100));
        Assert.That(WarehouseRangeUi.ValueToPx(100, 0, 100, left, width), Is.EqualTo(300));
        Assert.That(WarehouseRangeUi.ValueToPx(50, 0, 100, left, width), Is.EqualTo(200));
        Assert.That(WarehouseRangeUi.PxToValue(200, 0, 100, left, width), Is.EqualTo(50));
        Assert.That(WarehouseRangeUi.PxToValue(90, 0, 100, left, width), Is.EqualTo(0), "clamped to the track");
        Assert.That(WarehouseRangeUi.PxToValue(400, 0, 100, left, width), Is.EqualTo(100));

        var stacked = WarehouseRangeUi.Layout(0, 0, 0, 0, true, true) with
        {
            AxisMax = 100,
            IndustryMin = 0,
            MarketMax = 0,
            MarketMin = 0,
            IndustryMax = 0,
            IndustryMinSet = true,
            MarketMaxSet = true,
        };
        // Industry min and market max sit on the same pixel; a click should pick a bound/enabled handle.
        var hit = WarehouseRangeUi.HitHandle(stacked, left, left, width, 8);
        Assert.That(hit, Is.EqualTo(WarehouseHandle.IndustryMin).Or.EqualTo(WarehouseHandle.MarketMax));
        Assert.That(WarehouseRangeUi.IsBound(hit!.Value), Is.True);
        Assert.That(WarehouseRangeUi.HitHandle(stacked, left + width / 2, left, width, 8), Is.Null);
    }

    [Test]
    public void Clear_DropsOnlyTheNamedBound()
    {
        var state = WarehouseRangeUi.Layout(10, 80, 40, 0, true, true);
        Assert.That(WarehouseRangeUi.ClearIndustryMin(state), Is.EqualTo(((long?)null, (long?)80)));
        Assert.That(WarehouseRangeUi.ClearMarketMax(state), Is.EqualTo(((long?)10, (long?)null)));
    }
}

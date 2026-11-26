using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Client logic for the four-handle warehouse slider. No ImGui and no game.</summary>
[TestFixture]
public class WarehouseRangeUiTests
{
    static WarehouseRangeState Lay(
        long? industryMin = null,
        long? marketMax = null,
        long stock = 40,
        long queued = 0,
        bool industry = true,
        bool market = true,
        long? marketMin = null,
        long? industryMax = null,
        bool canRecycle = true,
        long? maxAllowedMin = null)
        => WarehouseRangeUi.Layout(marketMin, industryMin, industryMax, marketMax, stock, queued, industry, market, canRecycle, maxAllowedMin);

    [Test]
    public void Layout_MapsAllFourStockRuleBounds()
    {
        var state = Lay(industryMin: 20, marketMax: 80, stock: 40, marketMin: 10, industryMax: 50);
        Assert.That(state.MarketMin, Is.EqualTo(10));
        Assert.That(state.IndustryMin, Is.EqualTo(20));
        Assert.That(state.IndustryMax, Is.EqualTo(50));
        Assert.That(state.MarketMax, Is.EqualTo(80));
        Assert.That(state.Stock, Is.EqualTo(40));
        Assert.That(state.MarketMinSet, Is.True);
        Assert.That(state.IndustryMinSet, Is.True);
        Assert.That(state.IndustryMaxSet, Is.True);
        Assert.That(state.MarketMaxSet, Is.True);
        Assert.That(state.MarketMinEnabled, Is.True);
        Assert.That(state.IndustryMinEnabled, Is.True);
        Assert.That(state.IndustryMaxEnabled, Is.True);
        Assert.That(state.MarketMaxEnabled, Is.True);
        Assert.That(WarehouseRangeUi.BoundValues(state),
            Is.EqualTo(new WarehouseBounds(10, 20, 50, 80)));
    }

    [Test]
    public void Layout_ParksUnsetHandles_AndLeavesThemUnset()
    {
        var state = Lay(stock: 20);
        Assert.That(state.AxisMin, Is.EqualTo(0));
        Assert.That(state.AxisMax, Is.EqualTo(100));
        Assert.That(state.MarketMin, Is.EqualTo(0));
        Assert.That(state.IndustryMin, Is.EqualTo(0));
        Assert.That(state.IndustryMax, Is.EqualTo(50), "midpoint of the industry-min / default-axis span");
        Assert.That(state.MarketMax, Is.EqualTo(100));
        Assert.That(state.MarketMinSet, Is.False);
        Assert.That(state.IndustryMinSet, Is.False);
        Assert.That(state.IndustryMaxSet, Is.False);
        Assert.That(state.MarketMaxSet, Is.False);
        Assert.That(WarehouseRangeUi.BoundValues(state), Is.EqualTo(new WarehouseBounds(null, null, null, null)));
    }

    [Test]
    public void SeatsAndRecycleEligibility_GateTheHandles()
    {
        var none = Lay(industryMin: 10, marketMax: 80, industry: false, market: false);
        Assert.That((none.IndustryMinEnabled, none.MarketMaxEnabled, none.MarketMinEnabled, none.IndustryMaxEnabled),
            Is.EqualTo((false, false, false, false)));

        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.IndustryMin, true, false), Is.True);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.MarketMax, true, false), Is.False);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.MarketMin, true, true), Is.True);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.MarketMin, true, false), Is.False);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.IndustryMax, true, true, canRecycle: true), Is.True);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.IndustryMax, true, true, canRecycle: false), Is.False);
        Assert.That(WarehouseRangeUi.IsEnabled(WarehouseHandle.IndustryMax, false, true, canRecycle: true), Is.False);

        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.IndustryMin), Is.True);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.MarketMax), Is.True);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.MarketMin), Is.True);
        Assert.That(WarehouseRangeUi.IsBound(WarehouseHandle.IndustryMax), Is.True);

        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMin, true, true), Is.EqualTo(WarehouseRangeUi.MarketMinTooltip));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMin, true, false), Is.EqualTo(WarehouseRangeUi.MarketMinHiddenHint));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMax, true, true, canRecycle: true), Is.EqualTo(WarehouseRangeUi.IndustryMaxTooltip));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMax, false, true, canRecycle: true), Is.EqualTo(WarehouseRangeUi.IndustryMaxHiddenHint));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMax, true, true, canRecycle: false), Is.EqualTo(WarehouseRangeUi.IndustryMaxNotRecyclable));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMin, false, true), Is.EqualTo(WarehouseStockUi.MinHiddenHint));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMax, true, false), Is.EqualTo(WarehouseStockUi.MaxHiddenHint));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.IndustryMin, true, true), Is.EqualTo(WarehouseRangeUi.IndustryMinTooltip));
        Assert.That(WarehouseRangeUi.HandleTooltip(WarehouseHandle.MarketMax, true, true), Is.EqualTo(WarehouseRangeUi.MarketMaxTooltip));
    }

    [Test]
    public void CanRecycle_IsFalseOnlyForRawAndRefinedGoods()
    {
        Assert.That(WarehouseRangeUi.IsRawOrRefined("Mineral"), Is.True);
        Assert.That(WarehouseRangeUi.IsRawOrRefined("Processed Material"), Is.True);
        Assert.That(WarehouseRangeUi.IsRawOrRefined("processed material"), Is.True);
        Assert.That(WarehouseRangeUi.CanRecycle("Mineral"), Is.False);
        Assert.That(WarehouseRangeUi.CanRecycle("Processed Material"), Is.False);
        Assert.That(WarehouseRangeUi.CanRecycle("Factory"), Is.True);
        Assert.That(WarehouseRangeUi.CanRecycle("Cargo Hold"), Is.True);
        Assert.That(WarehouseRangeUi.CanRecycle(""), Is.True, "unknown kinds stay eligible");
        Assert.That(WarehouseRangeUi.CanRecycle(null), Is.True);
        Assert.That(WarehouseRangeUi.CanRecycle(false, "Factory"), Is.False, "view flag wins over a recyclable kind");
        Assert.That(WarehouseRangeUi.CanRecycle(true, "Mineral"), Is.True, "view flag wins over a raw kind");
        Assert.That(WarehouseRangeUi.CanRecycle((bool?)null, "Mineral"), Is.False, "ItemKind is used when there is no view flag");
        Assert.That(WarehouseRangeUi.CanRecycle((bool?)null, "Factory"), Is.True);

        var raw = Lay(industryMin: 10, marketMax: 80, industry: true, market: true, canRecycle: false);
        Assert.That(raw.IndustryMaxEnabled, Is.False);
        Assert.That(raw.IndustryMaxSet, Is.False);
        Assert.That(raw.IndustryMax, Is.EqualTo(0), "unset Recycle is not parked on Make");
        Assert.That(WarehouseRangeUi.ShowHandle(raw, WarehouseHandle.IndustryMax), Is.False);
        Assert.That(WarehouseRangeUi.ShowHandle(raw, WarehouseHandle.IndustryMin), Is.True);
        Assert.That(WarehouseRangeUi.HandleTooltip(raw, WarehouseHandle.IndustryMax),
            Is.EqualTo(WarehouseRangeUi.IndustryMaxNotRecyclable));
        var leftover = Lay(industryMin: 10, marketMax: 80, industryMax: 40, canRecycle: false);
        Assert.That(leftover.IndustryMax, Is.EqualTo(40), "a stored leftover value is kept, but still not shown");
        Assert.That(leftover.IndustryMaxSet, Is.True);
        Assert.That(WarehouseRangeUi.ShowHandle(leftover, WarehouseHandle.IndustryMax), Is.False);
    }

    [Test]
    public void Drag_KeepsEachRowsOwnMinAndMax_AndDoesNotPushTheOtherRow()
    {
        var state = Lay(industryMin: 20, marketMax: 80, marketMin: 10, industryMax: 50);

        var up = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMin, 90);
        Assert.That(up.IndustryMin, Is.EqualTo(90));
        Assert.That(up.IndustryMax, Is.EqualTo(90), "industry max is pushed to keep make <= recycle");
        Assert.That(up.MarketMax, Is.EqualTo(80), "market row is not pushed");
        Assert.That(up.MarketMin, Is.EqualTo(10));
        Assert.That(up.IndustryMaxSet, Is.True);
        Assert.That(up.MarketMaxSet, Is.True);

        var down = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 5);
        Assert.That(down.MarketMax, Is.EqualTo(5));
        Assert.That(down.MarketMin, Is.EqualTo(5), "market min is pushed to keep buy <= sell");
        Assert.That(down.IndustryMin, Is.EqualTo(20), "industry row is not pushed");
        Assert.That(down.IndustryMax, Is.EqualTo(50));

        var buy = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMin, 60);
        Assert.That(buy.MarketMin, Is.EqualTo(60));
        Assert.That(buy.MarketMax, Is.EqualTo(80), "sell is already above the new buy, so it stays");
        Assert.That(buy.IndustryMin, Is.EqualTo(20), "industry row is not pushed");
        Assert.That(buy.IndustryMax, Is.EqualTo(50));

        var rec = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMax, 15);
        Assert.That(rec.IndustryMax, Is.EqualTo(15));
        Assert.That(rec.IndustryMin, Is.EqualTo(15), "industry min is pushed to keep make <= recycle");
        Assert.That(rec.MarketMin, Is.EqualTo(10), "market row is not pushed");
        Assert.That(rec.MarketMax, Is.EqualTo(80));

        var noSeat = Lay(industryMin: 10, marketMax: 80, industry: false, market: true);
        Assert.That(WarehouseRangeUi.Drag(noSeat, WarehouseHandle.IndustryMin, 50), Is.EqualTo(noSeat));
        Assert.That(WarehouseRangeUi.Drag(noSeat, WarehouseHandle.IndustryMax, 50), Is.EqualTo(noSeat));
    }

    [Test]
    public void LayoutAndDrag_AllowIndustryToSitRightLeftInsideOrOutsideMarket()
    {
        var right = Lay(marketMin: 10, marketMax: 20, industryMin: 50, industryMax: 80);
        Assert.That((right.MarketMin, right.MarketMax, right.IndustryMin, right.IndustryMax),
            Is.EqualTo((10, 20, 50, 80)), "industry entirely right of market");

        var left = Lay(marketMin: 50, marketMax: 80, industryMin: 10, industryMax: 20);
        Assert.That((left.MarketMin, left.MarketMax, left.IndustryMin, left.IndustryMax),
            Is.EqualTo((50, 80, 10, 20)), "industry entirely left of market");

        var inside = Lay(marketMin: 10, marketMax: 80, industryMin: 20, industryMax: 50);
        Assert.That((inside.MarketMin, inside.MarketMax, inside.IndustryMin, inside.IndustryMax),
            Is.EqualTo((10, 80, 20, 50)), "industry inside market");

        var outside = Lay(marketMin: 20, marketMax: 50, industryMin: 10, industryMax: 80);
        Assert.That((outside.MarketMin, outside.MarketMax, outside.IndustryMin, outside.IndustryMax),
            Is.EqualTo((20, 50, 10, 80)), "industry outside market");

        var fromInside = Lay(marketMin: 10, marketMax: 80, industryMin: 20, industryMax: 50);
        var draggedRight = WarehouseRangeUi.Drag(
            WarehouseRangeUi.Drag(fromInside, WarehouseHandle.IndustryMin, 90),
            WarehouseHandle.IndustryMax, 120);
        Assert.That((draggedRight.MarketMin, draggedRight.MarketMax, draggedRight.IndustryMin, draggedRight.IndustryMax),
            Is.EqualTo((10, 80, 90, 120)));

        var draggedLeft = WarehouseRangeUi.Drag(
            WarehouseRangeUi.Drag(fromInside, WarehouseHandle.IndustryMax, 15),
            WarehouseHandle.IndustryMin, 5);
        Assert.That((draggedLeft.MarketMin, draggedLeft.MarketMax, draggedLeft.IndustryMin, draggedLeft.IndustryMax),
            Is.EqualTo((10, 80, 5, 15)));
    }

    [Test]
    public void Drag_DoesNotSetANeighbour_WhenItWasUnsetAndOnlyPushedVisually()
    {
        var state = Lay(stock: 20);
        var onlyMin = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMin, 30);
        Assert.That(onlyMin.IndustryMin, Is.EqualTo(30));
        Assert.That(onlyMin.IndustryMinSet, Is.True);
        Assert.That(onlyMin.MarketMaxSet, Is.False);
        Assert.That(onlyMin.MarketMinSet, Is.False);
        Assert.That(onlyMin.IndustryMaxSet, Is.False);
        Assert.That(WarehouseRangeUi.BoundValues(onlyMin), Is.EqualTo(new WarehouseBounds(null, 30, null, null)));

        var onlyMax = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 40);
        Assert.That(onlyMax.MarketMax, Is.EqualTo(40));
        Assert.That(onlyMax.MarketMaxSet, Is.True);
        Assert.That(onlyMax.IndustryMinSet, Is.False);
        Assert.That(WarehouseRangeUi.BoundValues(onlyMax), Is.EqualTo(new WarehouseBounds(null, null, null, 40)));

        var onlyBuy = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMin, 15);
        Assert.That(WarehouseRangeUi.BoundValues(onlyBuy), Is.EqualTo(new WarehouseBounds(15, null, null, null)));

        var onlyRecycle = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMax, 70);
        Assert.That(WarehouseRangeUi.BoundValues(onlyRecycle), Is.EqualTo(new WarehouseBounds(null, null, 70, null)));
    }

    [Test]
    public void Drag_MakeMovesFreely_WhenTheRowCannotBeRecycled()
    {
        var raw = Lay(industryMin: 10, marketMax: 80, industryMax: 40, canRecycle: false);
        Assert.That(raw.IndustryMaxEnabled, Is.False);
        Assert.That(raw.IndustryMaxSet, Is.True);

        var free = WarehouseRangeUi.Drag(raw, WarehouseHandle.IndustryMin, 70);
        Assert.That(free.IndustryMin, Is.EqualTo(70), "Make is not constrained by a hidden Recycle handle");
        Assert.That(free.IndustryMax, Is.EqualTo(40), "a leftover IndustryMax is not pushed or cleared");
        Assert.That(WarehouseRangeUi.BoundValues(free), Is.EqualTo(new WarehouseBounds(null, 70, 40, 80)));
        Assert.That(WarehouseRangeUi.Drag(raw, WarehouseHandle.IndustryMax, 20), Is.EqualTo(raw), "the recycle handle itself does not drag");

        var sell = WarehouseRangeUi.Drag(raw, WarehouseHandle.MarketMax, 20);
        Assert.That(sell.MarketMax, Is.EqualTo(20), "a hidden industry max is not a wall for the market row");
        Assert.That(sell.IndustryMax, Is.EqualTo(40));
        Assert.That(sell.IndustryMin, Is.EqualTo(10));

        var unset = Lay(industryMin: 10, marketMax: 80, canRecycle: false);
        var raised = WarehouseRangeUi.Drag(unset, WarehouseHandle.IndustryMin, 70);
        Assert.That(raised.IndustryMin, Is.EqualTo(70));
        Assert.That(raised.IndustryMaxSet, Is.False);
        Assert.That(WarehouseRangeUi.BoundValues(raised), Is.EqualTo(new WarehouseBounds(null, 70, null, 80)));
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

        var stacked = Lay(industryMin: 0, marketMax: 0, stock: 0, marketMin: 0, industryMax: 0) with
        {
            AxisMax = 100,
            IndustryMin = 0,
            MarketMax = 0,
            MarketMin = 0,
            IndustryMax = 0,
            IndustryMinSet = true,
            MarketMaxSet = true,
            MarketMinSet = true,
            IndustryMaxSet = true,
        };
        var hit = WarehouseRangeUi.HitHandle(stacked, left, left, width, 8);
        Assert.That(hit, Is.Not.Null);
        Assert.That(WarehouseRangeUi.IsBound(hit!.Value), Is.True);
        Assert.That(WarehouseRangeUi.HandleEnabled(stacked, hit.Value), Is.True);
        Assert.That(WarehouseRangeUi.HitHandle(stacked, left + width / 2, left, width, 8), Is.Null);
    }

    [Test]
    public void HitHandle_WhenStacked_PrefersTheHandleThatOpensInTheDragDirection()
    {
        const double left = 100;
        const double width = 200;
        // Market buy and sell stacked at 50; industry is out of the way.
        var state = Lay(industryMin: 0, marketMax: 50, stock: 40, marketMin: 50, industryMax: 0);
        double x = WarehouseRangeUi.ValueToPx(50, state.AxisMin, state.AxisMax, left, width);

        Assert.That(WarehouseRangeUi.OutwardSign(WarehouseHandle.MarketMin), Is.EqualTo(-1));
        Assert.That(WarehouseRangeUi.OutwardSign(WarehouseHandle.IndustryMin), Is.EqualTo(-1));
        Assert.That(WarehouseRangeUi.OutwardSign(WarehouseHandle.IndustryMax), Is.EqualTo(1));
        Assert.That(WarehouseRangeUi.OutwardSign(WarehouseHandle.MarketMax), Is.EqualTo(1));

        Assert.That(WarehouseRangeUi.HitHandle(state, x, left, width, 8, dragDirection: 1),
            Is.EqualTo(WarehouseHandle.MarketMax), "drag right pulls sell off buy");
        Assert.That(WarehouseRangeUi.HitHandle(state, x, left, width, 8, dragDirection: -1),
            Is.EqualTo(WarehouseHandle.MarketMin), "drag left pulls buy off sell");
    }

    [Test]
    public void HitHandle_NearestWinsWhenHandlesAreNotStacked()
    {
        const double left = 100;
        const double width = 200;
        var state = Lay(industryMin: 20, marketMax: 80, stock: 40, marketMin: 10, industryMax: 50);
        double buyX = WarehouseRangeUi.ValueToPx(10, state.AxisMin, state.AxisMax, left, width);
        // Click is clearly on buy, even if the user is starting a rightward drag.
        Assert.That(WarehouseRangeUi.HitHandle(state, buyX, left, width, 8, dragDirection: 1),
            Is.EqualTo(WarehouseHandle.MarketMin));
    }

    [Test]
    public void HitHandle_PrefersAnEnabledHandleOverADisabledNeighbour()
    {
        const double left = 100;
        const double width = 200;
        var raw = Lay(industryMin: 40, marketMax: 40, industryMax: 40, canRecycle: false, marketMin: 10);
        Assert.That(raw.IndustryMaxEnabled, Is.False);
        double x = WarehouseRangeUi.ValueToPx(40, raw.AxisMin, raw.AxisMax, left, width);
        var hit = WarehouseRangeUi.HitHandle(raw, x, left, width, 8, dragDirection: 1);
        Assert.That(hit, Is.EqualTo(WarehouseHandle.MarketMax));
        Assert.That(WarehouseRangeUi.HandleEnabled(raw, hit!.Value), Is.True);
    }

    [Test]
    public void ClampLabelX_KeepsTheWholeLabelInsideTheClip()
    {
        Assert.That(WarehouseRangeUi.ClampLabelX(80, 40, 0, 200), Is.EqualTo(80));
        Assert.That(WarehouseRangeUi.ClampLabelX(-10, 40, 0, 200), Is.EqualTo(0), "left clip");
        Assert.That(WarehouseRangeUi.ClampLabelX(180, 40, 0, 200), Is.EqualTo(160), "right clip");
        Assert.That(WarehouseRangeUi.ClampLabelX(0, 40, 0, 200), Is.EqualTo(0));
    }

    [Test]
    public void Clear_DropsOnlyTheNamedBound()
    {
        var state = Lay(industryMin: 20, marketMax: 80, marketMin: 10, industryMax: 50);
        Assert.That(WarehouseRangeUi.ClearMarketMin(state), Is.EqualTo(new WarehouseBounds(null, 20, 50, 80)));
        Assert.That(WarehouseRangeUi.ClearIndustryMin(state), Is.EqualTo(new WarehouseBounds(10, null, 50, 80)));
        Assert.That(WarehouseRangeUi.ClearIndustryMax(state), Is.EqualTo(new WarehouseBounds(10, 20, null, 80)));
        Assert.That(WarehouseRangeUi.ClearMarketMax(state), Is.EqualTo(new WarehouseBounds(10, 20, 50, null)));
    }

    [Test]
    public void Command_SendsSetStockRange_OrClearWhenAllBoundsAreUnset()
    {
        var set = WarehouseRangeUi.Command(9, "iron", new WarehouseBounds(5, 10, 30, 40));
        Assert.That(set, Is.TypeOf<SetStockRangeCommand>());
        var typed = (SetStockRangeCommand)set;
        Assert.That((typed.TargetEntityId, typed.CargoId, typed.MarketMin, typed.IndustryMin, typed.IndustryMax, typed.MarketMax),
            Is.EqualTo((9, "iron", (long?)5, (long?)10, (long?)30, (long?)40)));

        var partial = WarehouseRangeUi.Command(9, "water", new WarehouseBounds(null, null, 7, null));
        Assert.That(partial, Is.TypeOf<SetStockRangeCommand>());
        Assert.That(((SetStockRangeCommand)partial).IndustryMax, Is.EqualTo(7));

        var clear = WarehouseRangeUi.Command(9, "iron", new WarehouseBounds(null, null, null, null));
        Assert.That(clear, Is.TypeOf<ClearStockRuleCommand>());
        Assert.That(((ClearStockRuleCommand)clear).TargetEntityId, Is.EqualTo(9));
        Assert.That(((ClearStockRuleCommand)clear).CargoId, Is.EqualTo("iron"));

        var fromState = WarehouseRangeUi.Command(3, "sensor", Lay(industryMin: 2, marketMax: 8, marketMin: 1, industryMax: 4));
        Assert.That(fromState, Is.TypeOf<SetStockRangeCommand>());
        var fromTyped = (SetStockRangeCommand)fromState;
        Assert.That((fromTyped.MarketMin, fromTyped.IndustryMin, fromTyped.IndustryMax, fromTyped.MarketMax),
            Is.EqualTo(((long?)1, (long?)2, (long?)4, (long?)8)));
    }

    [Test]
    public void Drag_GrowsTheAxis_OnlyInTheLastTenth()
    {
        var state = Lay(stock: 20);
        Assert.That(state.AxisMax, Is.EqualTo(100));

        var mid = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 80);
        Assert.That(mid.AxisMax, Is.EqualTo(100), "dragging around the middle must not extend the slider");
        Assert.That(mid.MarketMax, Is.EqualTo(80));

        var edge = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 91);
        Assert.That(edge.AxisMax, Is.EqualTo(200));
        Assert.That(edge.MarketMax, Is.EqualTo(91));
    }

    [Test]
    public void Drag_GrowsTheAxis_AtMostOncePerGesture_AndShrinksWhenPulledBack()
    {
        var start = Lay(stock: 20);
        Assert.That(start.AxisMax, Is.EqualTo(100));
        int gesture = start.AxisMax;

        var grown = WarehouseRangeUi.Drag(start, WarehouseHandle.MarketMax, 91, gesture);
        Assert.That(grown.AxisMax, Is.EqualTo(200));
        Assert.That(grown.MarketMax, Is.EqualTo(91));

        var held = grown;
        for (int i = 0; i < 30; i++)
            held = WarehouseRangeUi.Drag(held, WarehouseHandle.MarketMax, held.AxisMax, gesture);
        Assert.That(held.AxisMax, Is.EqualTo(200), "holding the handle at the right end must not compound");
        Assert.That(held.MarketMax, Is.EqualTo(200));

        var huge = WarehouseRangeUi.Drag(start, WarehouseHandle.MarketMax, 99_887_133, gesture);
        Assert.That(huge.AxisMax, Is.EqualTo(200), "a request far past the end is capped to one step");
        Assert.That(huge.MarketMax, Is.EqualTo(200));

        var back = WarehouseRangeUi.Drag(held, WarehouseHandle.MarketMax, 50, gesture);
        Assert.That(back.AxisMax, Is.EqualTo(100), "pulling the handle back shrinks toward the default ceiling");
        Assert.That(back.MarketMax, Is.EqualTo(50));

        // A gesture that starts on a 200 axis may grow once to 500 (the next 1-2-5 step, ~2x),
        // never to 1000 (two steps) while the handle is held at the right end.
        var from200 = Lay(stock: 20, marketMax: 180);
        Assert.That(from200.AxisMax, Is.EqualTo(200), "180 already fits on a 200 axis");
        var held200 = from200;
        for (int i = 0; i < 30; i++)
            held200 = WarehouseRangeUi.Drag(held200, WarehouseHandle.MarketMax, held200.AxisMax, from200.AxisMax);
        Assert.That(held200.AxisMax, Is.EqualTo(500), "one gesture from 200 is one nice step (~2x), not 1000");
        Assert.That(held200.MarketMax, Is.LessThanOrEqualTo(500));
    }

    [Test]
    public void LayoutAndDrag_MovingSellDoesNotMoveRecycle()
    {
        // Battery-style: stock 25, Recycle starts parked at 50 and is not set.
        var start = Lay(stock: 25);
        Assert.That(start.AxisMax, Is.EqualTo(100));
        Assert.That(start.IndustryMax, Is.EqualTo(50));
        Assert.That(start.IndustryMaxSet, Is.False);

        var grown = WarehouseRangeUi.Drag(start, WarehouseHandle.MarketMax, 1000, start.AxisMax);
        Assert.That(grown.AxisMax, Is.EqualTo(200), "one step from 100");
        Assert.That(grown.IndustryMax, Is.EqualTo(50), "Sell must not push or re-park Recycle during the drag");
        Assert.That(grown.IndustryMaxSet, Is.False);

        // After a committed high Sell, Layout must still park unset Recycle on the default axis.
        var laid = Lay(stock: 25, marketMax: 1000);
        Assert.That(laid.AxisMax, Is.EqualTo(1000), "Layout uses the tight ceiling, not 10% headroom (that would jump to 2000)");
        Assert.That(laid.IndustryMax, Is.EqualTo(50), "unset Recycle stays at the default midpoint, not halfway up the grown axis");
        Assert.That(laid.IndustryMaxSet, Is.False);
        Assert.That(laid.MarketMax, Is.EqualTo(1000));

        // A set Recycle is also left alone while Sell grows the axis over several gestures
        // and is then pulled back to the middle (Sell 1,000 on a ~2,000 axis).
        var set = Lay(stock: 25, industryMax: 50, marketMax: 80);
        Assert.That(set.IndustryMax, Is.EqualTo(50));
        var after = set;
        foreach (int request in new[] { 200, 500, 1000, 2000 })
            after = WarehouseRangeUi.Drag(after, WarehouseHandle.MarketMax, request, after.AxisMax);
        Assert.That(after.AxisMax, Is.EqualTo(2000));
        Assert.That(after.IndustryMax, Is.EqualTo(50));
        Assert.That(after.IndustryMaxSet, Is.True);
        after = WarehouseRangeUi.Drag(after, WarehouseHandle.MarketMax, 1000, after.AxisMax);
        Assert.That(after.AxisMax, Is.EqualTo(2000), "axis shrinks only to the fitted ceiling of current values");
        Assert.That(after.IndustryMax, Is.EqualTo(50), "shrinking the axis to fit Sell must not clamp Recycle");
        Assert.That(after.MarketMax, Is.EqualTo(1000));
    }

    [Test]
    public void Drag_CanSeparateStackedMaxHandles()
    {
        var state = Lay(industryMin: 20, marketMax: 50, marketMin: 10, industryMax: 50);
        Assert.That(state.IndustryMax, Is.EqualTo(state.MarketMax));

        var sellRight = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 70);
        Assert.That(sellRight.MarketMax, Is.EqualTo(70));
        Assert.That(sellRight.IndustryMax, Is.EqualTo(50), "sell can be pulled off recycle");

        var recycleLeft = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMax, 30);
        Assert.That(recycleLeft.IndustryMax, Is.EqualTo(30));
        Assert.That(recycleLeft.MarketMax, Is.EqualTo(50), "recycle can be pulled off sell");
    }


    [Test]
    public void DragAt_ThenLayout_MapsEveryHandleThroughTheSameAxis_AndKeepsTheValueUnderTheCursor()
    {
        // Playtest of bda635ed: drag Sell from the right end of a grown 200-axis to the middle
        // and release. Recycle 50 sat at 25% (axis 200) while Sell 195 sat at ~53% (as if the
        // axis were ~370). All four handles and tags must share one AxisMax, and the value
        // written at release must be the one under the cursor on that axis — not a pre-shrink
        // or pre-remap leftover.
        const double left = 253, width = 519;
        var start = Lay(stock: 0, queued: 0);
        Assert.That(start.AxisMax, Is.EqualTo(100));
        Assert.That(start.IndustryMax, Is.EqualTo(50));
        Assert.That(start.IndustryMaxSet, Is.False);

        int gesture = start.AxisMax;
        double rightX = WarehouseRangeUi.ValueToPx(start.AxisMax, start.AxisMin, start.AxisMax, left, width);
        var atEnd = WarehouseRangeUi.DragAt(start, WarehouseHandle.MarketMax, rightX, left, width, gesture);
        Assert.That(atEnd.AxisMax, Is.EqualTo(200), "dragging to the right end grows one step");
        Assert.That(atEnd.MarketMax, Is.EqualTo(200), "value under the right end is the new axis max");
        Assert.That(atEnd.IndustryMax, Is.EqualTo(50));
        AssertMappedOnOneAxis(atEnd, left, width);

        // Mid-track on the same pixels. GrowAxis may shrink; DragAt must re-read the pointer
        // on the fitted axis so the handle stays under the cursor.
        double midX = left + 0.53 * width;
        var atMid = WarehouseRangeUi.DragAt(atEnd, WarehouseHandle.MarketMax, midX, left, width, gesture);
        int expected = WarehouseRangeUi.PxToValueUnclamped(midX, atMid.AxisMin, atMid.AxisMax, left, width);
        Assert.That(atMid.MarketMax, Is.EqualTo(expected), "stored Sell is the value under the cursor at release");
        Assert.That(atMid.MarketMax, Is.Not.EqualTo(195).And.Not.EqualTo(200), "must not keep the right-end value after a drag to the middle");
        Assert.That(atMid.IndustryMax, Is.EqualTo(50));
        AssertMappedOnOneAxis(atMid, left, width);

        double sellFrac = (WarehouseRangeUi.ValueToPx(atMid.MarketMax, atMid.AxisMin, atMid.AxisMax, left, width) - left) / width;
        double recycleFrac = (WarehouseRangeUi.ValueToPx(atMid.IndustryMax, atMid.AxisMin, atMid.AxisMax, left, width) - left) / width;
        Assert.That(sellFrac, Is.EqualTo(0.53).Within(0.01));
        Assert.That(recycleFrac, Is.EqualTo(atMid.IndustryMax / (double)atMid.AxisMax).Within(0.001));
        Assert.That(atMid.MarketMax / (double)atMid.AxisMax, Is.EqualTo(sellFrac).Within(0.001));

        // After the tab commits, Layout must keep that same mapping: no jump to a 500 axis
        // that would leave Recycle at 25% of 200 and Sell at ~53% of a different scale.
        var bounds = WarehouseRangeUi.BoundValues(atMid);
        var laid = Lay(stock: 0, queued: 0, marketMax: bounds.MarketMax, industryMax: bounds.IndustryMax);
        Assert.That(laid.AxisMax, Is.EqualTo(atMid.AxisMax), "Layout must not jump the axis after release");
        Assert.That(laid.MarketMax, Is.EqualTo(atMid.MarketMax));
        Assert.That(laid.IndustryMax, Is.EqualTo(50));
        AssertMappedOnOneAxis(laid, left, width);

        var (market, industry) = WarehouseTagLayout.PlaceBands(
            laid, text => PeakedLabelUi.Measure(text.Length * 7f, 10f),
            (float)left, (float)width, (float)(left - 20), (float)(left + width + 20));
        var sellTag = market.Single(t => t.Handle == WarehouseHandle.MarketMax);
        var recycleTag = industry.Single(t => t.Handle == WarehouseHandle.IndustryMax);
        Assert.That(sellTag.Value, Is.EqualTo(laid.MarketMax));
        Assert.That(recycleTag.Value, Is.EqualTo(50));
        Assert.That(sellTag.Placement.PeakX, Is.EqualTo(left + sellFrac * width).Within(0.6));
        Assert.That(recycleTag.Placement.PeakX, Is.EqualTo(left + recycleFrac * width).Within(0.6));
    }

    [Test]
    public void Layout_Sell195_StaysOnA200Axis_WithRecycleAt25Percent()
    {
        // The 9058/bda635ed playtest value: Sell 195 must not be laid out on a 500 axis
        // (SliderCeiling headroom) while Recycle 50 is still read as 25% of 200.
        var state = Lay(stock: 0, marketMax: 195);
        Assert.That(state.AxisMax, Is.EqualTo(200));
        Assert.That(state.MarketMax, Is.EqualTo(195));
        Assert.That(state.IndustryMax, Is.EqualTo(50));
        const double left = 253, width = 519;
        AssertMappedOnOneAxis(state, left, width);
        double sellX = WarehouseRangeUi.ValueToPx(195, 0, state.AxisMax, left, width);
        double recycleX = WarehouseRangeUi.ValueToPx(50, 0, state.AxisMax, left, width);
        Assert.That((sellX - left) / width, Is.EqualTo(195 / 200.0).Within(0.001));
        Assert.That((recycleX - left) / width, Is.EqualTo(0.25).Within(0.001));
        Assert.That((sellX - left) / width, Is.Not.EqualTo(0.53).Within(0.05), "Sell 195 is near the right end of a 200 axis, not the middle");
    }

    static void AssertMappedOnOneAxis(WarehouseRangeState state, double left, double width)
    {
        foreach (var handle in WarehouseTagLayout.Handles)
        {
            int value = WarehouseRangeUi.ValueOf(state, handle);
            double px = WarehouseRangeUi.ValueToPx(value, state.AxisMin, state.AxisMax, left, width);
            double back = WarehouseRangeUi.PxToValue(px, state.AxisMin, state.AxisMax, left, width);
            Assert.That(back, Is.EqualTo(value).Within(1), handle + " must invert through AxisMax " + state.AxisMax);
        }
    }


    [Test]
    public void Layout_Stock50000_WithSell100000_LeavesSell100000()
    {
        var set = Lay(stock: 50_000, marketMax: 100_000, canRecycle: false);
        Assert.That(set.MarketMax, Is.EqualTo(100_000));
        Assert.That(set.MarketMaxSet, Is.True);
        Assert.That(set.AxisMax, Is.EqualTo(100_000));
        Assert.That(WarehouseRangeUi.BoundValues(set).MarketMax, Is.EqualTo(100_000));

        // Quickstart Chromium/Aluminium: unset Sell must only park at the 100,000 display
        // ceiling; Layout must not invent a stored bound or shrink the park to TightCeiling(50,000).
        var unset = Lay(stock: 50_000, canRecycle: false);
        Assert.That(unset.MarketMaxSet, Is.False);
        Assert.That(unset.MarketMax, Is.EqualTo(100_000));
        Assert.That(unset.AxisMax, Is.EqualTo(100_000));
        Assert.That(WarehouseRangeUi.BoundValues(unset).MarketMax, Is.Null, "Layout must not write a stored Sell");
    }

    [Test]
    public void DragAndRelease_OnOneRow_DoesNotChangeAnotherRowOrItsCommand()
    {
        // Playtest of 4646563d: only Battery 25kg was dragged, but Aluminium received Sell 1,090
        // because every row called Draw("range") and shared static drag/release fields.
        const double left = 253, width = 519;
        const string aluminium = "aluminium-refined";
        const string battery = "battery-25kg";
        const int colonyId = 1;

        var alumEngine = Lay(stock: 50_000, canRecycle: false);
        var alum = alumEngine;
        var battEngine = Lay(stock: 0, queued: 0);
        var batt = battEngine;
        Assert.That(alum.MarketMax, Is.EqualTo(100_000));
        Assert.That(alum.MarketMaxSet, Is.False);

        var drag = new WarehouseRangeDrag();
        float rightX = (float)WarehouseRangeUi.ValueToPx(batt.AxisMax, batt.AxisMin, batt.AxisMax, left, width);
        drag.Begin(battery, rightX, batt.AxisMax, WarehouseHandle.MarketMax);
        batt = drag.Move(battery, batt, rightX, (float)left, (float)width, 8f);
        float midX = (float)(left + 0.54 * width);
        batt = drag.Move(battery, batt, midX, (float)left, (float)width, 8f);

        // A second row must not apply the pointer or finish, even if it sees a mouse-up.
        var alumBefore = alum;
        alum = drag.Move(aluminium, alum, midX, (float)left, (float)width, 8f);
        Assert.That(alum, Is.EqualTo(alumBefore), "Move on another CargoId must be a no-op");
        Assert.That(drag.TryRelease(aluminium, ref alum, (float)left, (float)width), Is.False);
        Assert.That(drag.FinishedId, Is.Null);
        Assert.That(alum, Is.EqualTo(alumBefore));
        Assert.That(alum.MarketMax, Is.EqualTo(100_000));
        Assert.That(alum.MarketMaxSet, Is.False);

        Assert.That(drag.TryRelease(battery, ref batt, (float)left, (float)width), Is.True);
        Assert.That(drag.FinishedId, Is.EqualTo(battery));
        Assert.That(batt.MarketMaxSet, Is.True);
        Assert.That(batt.MarketMax, Is.Not.EqualTo(100_000));

        var alumEngineBounds = WarehouseRangeUi.BoundValues(alumEngine);
        var battEngineBounds = WarehouseRangeUi.BoundValues(battEngine);
        var alumCmd = WarehouseRangeUi.ReleaseCommand(drag.FinishedId, colonyId, aluminium, alumEngineBounds, alum);
        var battCmd = WarehouseRangeUi.ReleaseCommand(drag.FinishedId, colonyId, battery, battEngineBounds, batt);

        Assert.That(alumCmd, Is.Null, "Aluminium must not receive a command from Battery's release");
        Assert.That(battCmd, Is.TypeOf<SetStockRangeCommand>());
        var typed = (SetStockRangeCommand)battCmd!;
        Assert.That(typed.CargoId, Is.EqualTo(battery));
        Assert.That(typed.TargetEntityId, Is.EqualTo(colonyId));
        Assert.That(typed.MarketMax, Is.EqualTo(batt.MarketMax));
        Assert.That(typed.MarketMax, Is.Not.EqualTo(alum.MarketMax));

        // A leftover FinishedId must never commit a different row, even if that row has an edit.
        var leaked = WarehouseRangeUi.ReleaseCommand(battery, colonyId, aluminium, alumEngineBounds, batt);
        Assert.That(leaked, Is.Null, "Battery's finished id must not commit Aluminium, even with Battery's edit");
    }

    [Test]
    public void TagGrab_LocksTheHandle_AndDoesNotJumpToThePointer()
    {
        const double left = 0, width = 400;
        var state = Lay(stock: 40, marketMax: 50);
        Assert.That(state.AxisMax, Is.EqualTo(100));
        Assert.That(state.MarketMax, Is.EqualTo(50));
        float handlePx = (float)WarehouseRangeUi.ValueToPx(
            state.MarketMax, state.AxisMin, state.AxisMax, left, width);
        // Sell hangs right of its handle, so a tag click is to the right of the peak.
        float clickX = handlePx + 30f;
        float grabOffset = handlePx - clickX;
        var drag = new WarehouseRangeDrag();
        drag.Begin("battery", clickX, state.AxisMax, WarehouseHandle.MarketMax,
            grabOffset, WarehouseDragKind.Tag);
        Assert.That(drag.DirectionLocked, Is.True);
        Assert.That(drag.Kind, Is.EqualTo(WarehouseDragKind.Tag));

        // A move that would re-pick Buy if DirectionLocked were false keeps Sell.
        var moved = drag.Move("battery", state, clickX - 80f, (float)left, (float)width, 8f);
        Assert.That(drag.Handle, Is.EqualTo(WarehouseHandle.MarketMax));
        Assert.That(moved.MarketMaxSet, Is.True);

        // The value under the tag click (without offset) would snap; with offset it stays on Sell's peak.
        var snapped = WarehouseRangeUi.DragAt(state, WarehouseHandle.MarketMax, clickX, left, width, state.AxisMax);
        var held = WarehouseRangeUi.DragAt(state, WarehouseHandle.MarketMax, clickX + grabOffset, left, width, state.AxisMax);
        Assert.That(held.MarketMax, Is.EqualTo(state.MarketMax), "pressing the tag must not jump the handle");
        Assert.That(snapped.MarketMax, Is.Not.EqualTo(state.MarketMax));

        // After dragging the pointer, the stored value follows the handle (click + offset), not the raw X.
        var midTag = drag.Move("battery", state, (float)(left + 0.5 * width + 30f), (float)left, (float)width, 8f);
        int expected = WarehouseRangeUi.PxToValueUnclamped(left + 0.5 * width, midTag.AxisMin, midTag.AxisMax, left, width);
        Assert.That(midTag.MarketMax, Is.EqualTo(expected).Within(1));
    }

    [Test]
    public void ShiftPair_MovesBothHandles_AndStaysOnTheAxis()
    {
        var state = Lay(marketMin: 20, marketMax: 80, stock: 40);
        var shifted = WarehouseRangeUi.ShiftPair(state, market: true, delta: 10);
        Assert.That(shifted.MarketMin, Is.EqualTo(30));
        Assert.That(shifted.MarketMax, Is.EqualTo(90));
        Assert.That(shifted.IndustryMin, Is.EqualTo(state.IndustryMin), "industry is untouched");

        var againstEnd = WarehouseRangeUi.ShiftPair(state, market: true, delta: 1000);
        Assert.That(againstEnd.MarketMax, Is.EqualTo(state.AxisMax));
        Assert.That(againstEnd.MarketMax - againstEnd.MarketMin, Is.EqualTo(60));

        const double left = 0, width = 200;
        // 60 sits on the market band and not on the parked Recycle handle at 50.
        double midX = WarehouseRangeUi.ValueToPx(60, state.AxisMin, state.AxisMax, left, width);
        var mid = WarehouseRangeUi.HitBand(state, midX, y: 10, trackLeft: left, trackWidth: width, trackY: 10, trackHalfHeight: 8, handleRadius: 8);
        Assert.That(mid, Is.EqualTo(WarehouseDragKind.MarketBand));

        double buyX = WarehouseRangeUi.ValueToPx(20, state.AxisMin, state.AxisMax, left, width);
        var onHandle = WarehouseRangeUi.HitBand(state, buyX, y: 10, trackLeft: left, trackWidth: width, trackY: 10, trackHalfHeight: 8, handleRadius: 8);
        Assert.That(onHandle, Is.Null, "a handle is not a band hit");

        var unset = Lay(stock: 0);
        var full = WarehouseRangeUi.HitBand(unset, left + width * 0.5, y: 10, trackLeft: left, trackWidth: width, trackY: 10, trackHalfHeight: 8, handleRadius: 8);
        Assert.That(full, Is.Null, "an unset full-width pair is not a band grab");

        var drag = new WarehouseRangeDrag();
        int clickVal = WarehouseRangeUi.PxToValueUnclamped(100, state.AxisMin, state.AxisMax, left, width);
        drag.Begin("battery", 100f, state.AxisMax, null, 0f, WarehouseDragKind.MarketBand,
            state.MarketMin, state.MarketMax, clickVal);
        var moved = drag.Move("battery", state, 120f, (float)left, (float)width, 8f);
        Assert.That(moved.MarketMax - moved.MarketMin, Is.EqualTo(60));
        Assert.That(moved.MarketMin, Is.GreaterThan(state.MarketMin));
    }

    [Test]
    public void HitHandle_IgnoresRecycle_WhenTheRowCannotBeRecycled()
    {
        const double left = 100;
        const double width = 200;
        var raw = Lay(industryMin: 10, marketMax: 80, industryMax: 40, canRecycle: false);
        double recX = WarehouseRangeUi.ValueToPx(40, raw.AxisMin, raw.AxisMax, left, width);
        Assert.That(WarehouseRangeUi.HitHandle(raw, recX, left, width, 8), Is.Null,
            "a hidden Recycle handle is not hit even when a leftover value sits there");

        var parked = Lay(industryMin: 10, marketMax: 80, canRecycle: false);
        double makeX = WarehouseRangeUi.ValueToPx(10, parked.AxisMin, parked.AxisMax, left, width);
        Assert.That(WarehouseRangeUi.HitHandle(parked, makeX, left, width, 8),
            Is.EqualTo(WarehouseHandle.IndustryMin));

        // Only industry bounds are set, so a mid-track click would have been an industry band
        // on a recyclable row. Without Recycle, there is no pair to drag.
        var industryOnly = Lay(industryMin: 10, industryMax: 80, canRecycle: false);
        double midX = WarehouseRangeUi.ValueToPx(40, industryOnly.AxisMin, industryOnly.AxisMax, left, width);
        Assert.That(
            WarehouseRangeUi.HitBand(industryOnly, midX, y: 10, trackLeft: left, trackWidth: width, trackY: 10, trackHalfHeight: 8, handleRadius: 8),
            Is.Null,
            "there is no industry band without a Recycle handle");
        var recyclable = Lay(industryMin: 10, industryMax: 80, canRecycle: true);
        Assert.That(
            WarehouseRangeUi.HitBand(recyclable, midX, y: 10, trackLeft: left, trackWidth: width, trackY: 10, trackHalfHeight: 8, handleRadius: 8),
            Is.EqualTo(WarehouseDragKind.IndustryBand));
        Assert.That(WarehouseRangeUi.ShiftPair(raw, market: false, delta: 10), Is.EqualTo(raw));
    }

    [Test]
    public void CapMinHandle_AllowsLowering_AndNeverForcesUp()
    {
        Assert.That(WarehouseRangeUi.CapMinHandle(80, 40, null), Is.EqualTo(80), "null cap is unlimited");
        Assert.That(WarehouseRangeUi.CapMinHandle(80, 40, 50), Is.EqualTo(50), "a raise is capped");
        Assert.That(WarehouseRangeUi.CapMinHandle(45, 40, 50), Is.EqualTo(45), "a raise under the cap is kept");
        Assert.That(WarehouseRangeUi.CapMinHandle(30, 80, 50), Is.EqualTo(30), "lowering is always allowed");
        Assert.That(WarehouseRangeUi.CapMinHandle(70, 80, 50), Is.EqualTo(70), "lowering toward the cap, still above it, is allowed");
        Assert.That(WarehouseRangeUi.CapMinHandle(90, 80, 50), Is.EqualTo(80), "already above the cap: cannot raise, and is not forced down");
        Assert.That(WarehouseRangeUi.CapMinHandle(80, 80, 50), Is.EqualTo(80), "holding an over-cap value is allowed");
    }

    [Test]
    public void Drag_CapsBuyAndMakeAtMaxAllowedMin_ButAlwaysAllowsLowering()
    {
        var state = Lay(marketMin: 10, industryMin: 20, industryMax: 80, marketMax: 90, stock: 40, maxAllowedMin: 50);
        Assert.That(state.MaxAllowedMin, Is.EqualTo(50));

        var buyUp = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMin, 80);
        Assert.That(buyUp.MarketMin, Is.EqualTo(50), "Buy cannot rise past the cap");
        Assert.That(buyUp.IndustryMin, Is.EqualTo(20), "Make is not moved by a Buy cap");

        var makeUp = WarehouseRangeUi.Drag(state, WarehouseHandle.IndustryMin, 80);
        Assert.That(makeUp.IndustryMin, Is.EqualTo(50), "Make cannot rise past the cap");
        Assert.That(makeUp.IndustryMax, Is.EqualTo(80), "Recycle is not pulled in by the cap");

        var buyDown = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMin, 0);
        Assert.That(buyDown.MarketMin, Is.EqualTo(0));

        var alreadyOver = Lay(marketMin: 80, industryMin: 80, marketMax: 100, stock: 40, maxAllowedMin: 50);
        var hold = WarehouseRangeUi.Drag(alreadyOver, WarehouseHandle.MarketMin, 90);
        Assert.That(hold.MarketMin, Is.EqualTo(80), "an over-cap Buy cannot be raised");
        var lower = WarehouseRangeUi.Drag(alreadyOver, WarehouseHandle.MarketMin, 60);
        Assert.That(lower.MarketMin, Is.EqualTo(60), "an over-cap Buy can be lowered, including still above the cap");
        var makeHold = WarehouseRangeUi.Drag(alreadyOver, WarehouseHandle.IndustryMin, 90);
        Assert.That(makeHold.IndustryMin, Is.EqualTo(80));
        var makeLower = WarehouseRangeUi.Drag(alreadyOver, WarehouseHandle.IndustryMin, 40);
        Assert.That(makeLower.IndustryMin, Is.EqualTo(40));

        var sell = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMax, 100);
        Assert.That(sell.MarketMax, Is.GreaterThanOrEqualTo(90), "Sell is not capped by MaxAllowedMin");

        var unlimited = Lay(marketMin: 10, industryMin: 20, marketMax: 90, maxAllowedMin: null);
        Assert.That(WarehouseRangeUi.Drag(unlimited, WarehouseHandle.MarketMin, 80).MarketMin, Is.EqualTo(80));
    }

    [Test]
    public void ShiftPair_CapsTheBuyHandle_WhenRaisingPastMaxAllowedMin()
    {
        var state = Lay(marketMin: 20, marketMax: 80, stock: 200, maxAllowedMin: 50);
        Assert.That(state.AxisMax, Is.GreaterThanOrEqualTo(110));
        var shifted = WarehouseRangeUi.ShiftPair(state, market: true, delta: 40);
        Assert.That(shifted.MarketMin, Is.EqualTo(50), "Buy stops at the cap");
        Assert.That(shifted.MarketMax, Is.EqualTo(110));
        Assert.That(shifted.MarketMax - shifted.MarketMin, Is.EqualTo(60), "the pair keeps its gap");

        var alreadyOver = Lay(marketMin: 80, marketMax: 100, stock: 40, maxAllowedMin: 50);
        var held = WarehouseRangeUi.ShiftPair(alreadyOver, market: true, delta: 10);
        Assert.That(held.MarketMin, Is.EqualTo(80), "an over-cap Buy cannot be shifted up");
        Assert.That(held.MarketMax, Is.EqualTo(100));
        var down = WarehouseRangeUi.ShiftPair(alreadyOver, market: true, delta: -20);
        Assert.That(down.MarketMin, Is.EqualTo(60));
        Assert.That(down.MarketMax, Is.EqualTo(80));
    }
}

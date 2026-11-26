using System;
using System.Collections.Generic;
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
        bool canRecycle = true)
        => WarehouseRangeUi.Layout(marketMin, industryMin, industryMax, marketMax, stock, queued, industry, market, canRecycle);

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
        Assert.That(state.IndustryMax, Is.EqualTo(50), "midpoint of the industry-min / axis-max span");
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
        Assert.That(raw.IndustryMax, Is.EqualTo(10), "parks on industry min so the unused recycle handle is collapsed");
        Assert.That(raw.IndustryMaxSet, Is.False);
        Assert.That(WarehouseRangeUi.HandleTooltip(raw, WarehouseHandle.IndustryMax),
            Is.EqualTo(WarehouseRangeUi.IndustryMaxNotRecyclable));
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
    public void Drag_StopsAtADisabledSetHandle_OnTheSameRowOnly()
    {
        var raw = Lay(industryMin: 10, marketMax: 80, industryMax: 40, canRecycle: false);
        Assert.That(raw.IndustryMaxEnabled, Is.False);
        Assert.That(raw.IndustryMaxSet, Is.True);

        var blocked = WarehouseRangeUi.Drag(raw, WarehouseHandle.IndustryMin, 70);
        Assert.That(blocked.IndustryMin, Is.EqualTo(40), "cannot cross a set recycle bound on the same industry row");
        Assert.That(blocked.IndustryMax, Is.EqualTo(40));
        Assert.That(WarehouseRangeUi.Drag(raw, WarehouseHandle.IndustryMax, 20), Is.EqualTo(raw), "the recycle handle itself does not drag");

        var sell = WarehouseRangeUi.Drag(raw, WarehouseHandle.MarketMax, 20);
        Assert.That(sell.MarketMax, Is.EqualTo(20), "a disabled industry max is not a wall for the market row");
        Assert.That(sell.IndustryMax, Is.EqualTo(40));
        Assert.That(sell.IndustryMin, Is.EqualTo(10));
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

    static double MeasureLen(string text) => text.Length;

    static void AssertNoOverlap(IReadOnlyList<WarehouseLabelPlacement> placed, double gap = 2)
    {
        for (int i = 0; i < placed.Count; i++)
        {
            for (int j = i + 1; j < placed.Count; j++)
            {
                if (placed[i].Line != placed[j].Line)
                    continue;
                double a0 = placed[i].X, a1 = placed[i].X + placed[i].Width;
                double b0 = placed[j].X, b1 = placed[j].X + placed[j].Width;
                Assert.That(a1 <= b0 + 0.01 || b1 <= a0 + 0.01, Is.True,
                    $"'{placed[i].Text}' overlaps '{placed[j].Text}' on line {placed[i].Line}");
                Assert.That(Math.Abs(a1 - b0) >= gap - 0.01 || Math.Abs(b1 - a0) >= gap - 0.01 || a1 <= b0 || b1 <= a0, Is.True);
            }
        }
    }

    [Test]
    public void LayoutLabels_MergesEqualValuesThatWouldOverlap()
    {
        var specs = new[]
        {
            new WarehouseLabelSpec(WarehouseHandle.MarketMin, "Buy", 0, 10, 6),   // "Buy 0"
            new WarehouseLabelSpec(WarehouseHandle.IndustryMin, "Make", 0, 10, 7), // "Make 0"
            new WarehouseLabelSpec(WarehouseHandle.IndustryMax, "Recycle", 0, 10, 10),
        };
        // widths above are solo widths; merged text is measured by length
        var placed = WarehouseRangeUi.LayoutLabels(specs, 0, 200, MeasureLen);
        Assert.That(placed, Has.Count.EqualTo(1));
        Assert.That(placed[0].Text, Is.EqualTo("Buy/Make/Recycle 0"));
        Assert.That(placed[0].Line, Is.EqualTo(0));
        Assert.That(placed[0].X, Is.GreaterThanOrEqualTo(0));
        Assert.That(placed[0].X + placed[0].Width, Is.LessThanOrEqualTo(200));
        Assert.That(placed[0].Handles, Is.EqualTo(new[]
        {
            WarehouseHandle.MarketMin, WarehouseHandle.IndustryMin, WarehouseHandle.IndustryMax,
        }));
    }

    [Test]
    public void LayoutLabels_PlacesDifferentValuesSideBySideOrOnASecondLine()
    {
        // Close handles, different values, labels 6 and 7 wide around x=10 — they overlap if centered.
        var close = new[]
        {
            new WarehouseLabelSpec(WarehouseHandle.MarketMin, "Buy", 0, 10, 6),
            new WarehouseLabelSpec(WarehouseHandle.IndustryMin, "Make", 5, 12, 7),
        };
        var placed = WarehouseRangeUi.LayoutLabels(close, 0, 200, MeasureLen, gap: 2);
        Assert.That(placed, Has.Count.EqualTo(2));
        Assert.That(placed[0].Text, Is.EqualTo("Buy 0"));
        Assert.That(placed[1].Text, Is.EqualTo("Make 5"));
        AssertNoOverlap(placed);
        foreach (var p in placed)
        {
            Assert.That(p.X, Is.GreaterThanOrEqualTo(0));
            Assert.That(p.X + p.Width, Is.LessThanOrEqualTo(200));
        }

        // Too narrow to sit side by side: 20+20+2 > 30, so the second label drops to line 1.
        var tight = new[]
        {
            new WarehouseLabelSpec(WarehouseHandle.MarketMin, "Buy", 0, 5, 20),
            new WarehouseLabelSpec(WarehouseHandle.IndustryMin, "Make", 2, 8, 20),
        };
        var stacked = WarehouseRangeUi.LayoutLabels(tight, 0, 30, MeasureLen, gap: 2);
        Assert.That(stacked, Has.Count.EqualTo(2));
        Assert.That(stacked.Select(p => p.Text), Is.EquivalentTo(new[] { "Buy 0", "Make 2" }));
        Assert.That(stacked.Select(p => p.Line).Distinct().Count(), Is.EqualTo(2), "overflow uses a second line");
        AssertNoOverlap(stacked);
        foreach (var p in stacked)
        {
            Assert.That(p.X, Is.GreaterThanOrEqualTo(0));
            Assert.That(p.X + p.Width, Is.LessThanOrEqualTo(30));
        }
    }

    [Test]
    public void LayoutLabels_LeavesFarApartCaptionsOnTheirHandles()
    {
        var specs = new[]
        {
            new WarehouseLabelSpec(WarehouseHandle.MarketMin, "Buy", 0, 10, 6),
            new WarehouseLabelSpec(WarehouseHandle.MarketMax, "Sell", 80, 160, 7),
        };
        var placed = WarehouseRangeUi.LayoutLabels(specs, 0, 200, MeasureLen);
        Assert.That(placed, Has.Count.EqualTo(2));
        Assert.That(placed[0].Text, Is.EqualTo("Buy 0"));
        Assert.That(placed[1].Text, Is.EqualTo("Sell 80"));
        Assert.That(placed[0].Line, Is.EqualTo(0));
        Assert.That(placed[1].Line, Is.EqualTo(0));
        AssertNoOverlap(placed);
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

}

using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Client logic for warehouse Min/Max sliders and the auto-pricing banner. No ImGui and no game.</summary>
[TestFixture]
public class WarehouseStockUiTests
{
    static CargoItemView Item(int id, string name, string cargoId, long units)
        => new(id, name, "material", "", units, 0, 0, 0, 0, 0, 0, false) { CargoId = cargoId };

    static CargoStorageView Storage(
        bool industry = false,
        bool market = false,
        StockRuleView[]? rules = null,
        CargoItemView[]? items = null)
        => new(0, 0, 0)
        {
            IndustrySeatFilled = industry,
            MarketSeatFilled = market,
            StockRules = rules ?? Array.Empty<StockRuleView>(),
            Stores = items == null || items.Length == 0
                ? Array.Empty<CargoTypeStoreView>()
                : new[] { new CargoTypeStoreView("general", "General", 0, 0) { Items = items } },
        };

    [Test]
    public void MinAndMax_AreShownOnlyWhenTheMatchingSeatIsFilled()
    {
        Assert.That(WarehouseStockUi.ShowMin(false), Is.False);
        Assert.That(WarehouseStockUi.ShowMin(true), Is.True);
        Assert.That(WarehouseStockUi.ShowMax(false), Is.False);
        Assert.That(WarehouseStockUi.ShowMax(true), Is.True);
        Assert.That(WarehouseStockUi.MinHint(true), Is.Null);
        Assert.That(WarehouseStockUi.MaxHint(true), Is.Null);
        Assert.That(WarehouseStockUi.MinHint(false), Is.EqualTo(WarehouseStockUi.MinHiddenHint));
        Assert.That(WarehouseStockUi.MaxHint(false), Is.EqualTo(WarehouseStockUi.MaxHiddenHint));
    }

    [Test]
    public void AutoPricing_IsOffWithoutAMarketHead()
    {
        Assert.That(WarehouseStockUi.AutoPricingOn(false), Is.False);
        Assert.That(WarehouseStockUi.AutoPricingOn(true), Is.True);
        Assert.That(WarehouseStockUi.AutoPricingHint(true), Is.Null);
        Assert.That(WarehouseStockUi.AutoPricingHint(false), Is.EqualTo(WarehouseStockUi.AutoPricingOffHint));
    }

    [Test]
    public void Rows_UnionRulesAndCargo_AndExtras_OrderedByName()
    {
        var ironRule = new StockRuleView("iron", "Iron", 10, 20) { Stock = 5, Queued = 3, MarketMin = 4, IndustryMax = 15, IsRecyclable = false };
        var storage = Storage(
            rules: new[] { ironRule },
            items: new[]
            {
                Item(1, "Iron", "iron", 99),
                Item(2, "Water", "water", 7),
                Item(3, "Nameless", "", 1),
            });

        var rows = WarehouseStockUi.Rows(
            storage,
            new[] { new MarketGoodChoice("copper", "Copper") { IsRecyclable = false }, new MarketGoodChoice("iron", "Iron listed") { IsRecyclable = true } });

        Assert.That(rows.Select(r => r.CargoId), Is.EqualTo(new[] { "copper", "iron", "water" }));
        var iron = rows.Single(r => r.CargoId == "iron");
        Assert.That((iron.Min, iron.Max, iron.MarketMin, iron.IndustryMax, iron.Stock, iron.Queued, iron.HasRule, iron.ItemKind, iron.IsRecyclable),
            Is.EqualTo(((long?)10, (long?)20, (long?)4, (long?)15, 5L, 3L, true, "material", false)), "rule IsRecyclable wins over ItemKind");
        var water = rows.Single(r => r.CargoId == "water");
        Assert.That((water.Min, water.Max, water.Stock, water.Queued, water.HasRule, water.IsRecyclable), Is.EqualTo(((long?)null, (long?)null, 7L, 0L, false, true)), "warehouse row with no rule uses ItemKind");
        var copper = rows.Single(r => r.CargoId == "copper");
        Assert.That((copper.Stock, copper.HasRule, copper.IsRecyclable), Is.EqualTo((0L, false, false)), "market choice IsRecyclable; empty ItemKind would have been eligible");
        Assert.That(iron.ListingState, Is.EqualTo(StockListingState.Idle), "ListingState is copied from the rule (default Idle)");
        Assert.That(water.ListingState, Is.EqualTo(StockListingState.Idle));
        Assert.That(iron.AdminSet, Is.False);
        Assert.That(iron.MaxAllowedMin, Is.Null);
        Assert.That(WarehouseStockUi.Rows(null), Is.Empty);
    }

    [Test]
    public void Rows_CarryListingStateFromTheRule()
    {
        var listed = new StockRuleView("iron", "Iron", 10, 20) { ListingState = StockListingState.Listed };
        var noSlot = new StockRuleView("copper", "Copper", null, 5) { ListingState = StockListingState.NoSlot };
        var noHead = new StockRuleView("water", "Water", null, 5) { ListingState = StockListingState.NoHead };
        var rows = WarehouseStockUi.Rows(Storage(rules: new[] { listed, noSlot, noHead }));
        Assert.That(rows.Single(r => r.CargoId == "iron").ListingState, Is.EqualTo(StockListingState.Listed));
        Assert.That(rows.Single(r => r.CargoId == "copper").ListingState, Is.EqualTo(StockListingState.NoSlot));
        Assert.That(rows.Single(r => r.CargoId == "water").ListingState, Is.EqualTo(StockListingState.NoHead));
    }

    [Test]
    public void HasRule_IsTrueWhenAnyOfTheFourBoundsIsSet()
    {
        Assert.That(WarehouseStockUi.HasRule(null, null, 7, null), Is.True);
        Assert.That(WarehouseStockUi.HasRule(1, null, null, null), Is.True);
        Assert.That(WarehouseStockUi.HasRule(null, null, null, null), Is.False);
    }

    [Test]
    public void SliderCeiling_HasHeadroom_AndGrowsToANiceStep()
    {
        Assert.That(WarehouseStockUi.SliderCeiling(0, 0, null, null), Is.EqualTo(100));
        Assert.That(WarehouseStockUi.SliderCeiling(40, 0, null, null), Is.EqualTo(100));
        Assert.That(WarehouseStockUi.SliderCeiling(80, 0, null, null), Is.EqualTo(100), "80 sits left of the last 10% on a 100 axis");
        Assert.That(WarehouseStockUi.SliderCeiling(90, 0, null, null), Is.EqualTo(100), "exactly 90% does not grow");
        Assert.That(WarehouseStockUi.SliderCeiling(91, 0, null, null), Is.EqualTo(200), "past the last 10% grows to the next nice step");
        Assert.That(WarehouseStockUi.SliderCeiling(0, 0, 300, null), Is.EqualTo(500));
        Assert.That(WarehouseStockUi.SliderCeiling(0, 0, null, 600), Is.EqualTo(1000));
        Assert.That(WarehouseStockUi.SliderCeiling(0, 0, null, 195), Is.EqualTo(500), "headroom from 195 still asks for 500 during a drag into the last 10%");
        Assert.That(WarehouseStockUi.TightCeiling(0, 0, null, 195), Is.EqualTo(200), "195 already fits on 200; display must not jump to 500 after release");
        Assert.That(WarehouseStockUi.TightCeiling(0, 0, null, 91), Is.EqualTo(100), "91 fits on the default 100 axis");
        Assert.That(WarehouseStockUi.TightCeiling(0, 0, null, 1000), Is.EqualTo(1000));
        Assert.That(WarehouseStockUi.TightCeiling(0, 0, null, null), Is.EqualTo(100));
        Assert.That(WarehouseStockUi.LayoutCeiling(0, 0, null, 195), Is.EqualTo(200), "committed 195 stays on 200");
        Assert.That(WarehouseStockUi.LayoutCeiling(50_000, 0, null, null), Is.EqualTo(100_000), "untouched 50k stock keeps 100k headroom");
        Assert.That(WarehouseStockUi.LayoutCeiling(50_000, 0, null, 100_000), Is.EqualTo(100_000));
        Assert.That(WarehouseStockUi.StockQueuedText(1200, 400), Is.EqualTo("Stock 1,200   Queued 400"));
    }

    [Test]
    public void GrowOneStep_DoublesToANiceStep()
    {
        Assert.That(WarehouseStockUi.GrowOneStep(100), Is.EqualTo(200));
        Assert.That(WarehouseStockUi.GrowOneStep(200), Is.EqualTo(500));
        Assert.That(WarehouseStockUi.GrowOneStep(500), Is.EqualTo(1000));
        Assert.That(WarehouseStockUi.GrowOneStep(0), Is.EqualTo(100));
    }

    [Test]
    public void WithMinOrMax_DoNotClampAcrossTheIndustryAndMarketRanges()
    {
        // Previously these raised Sell to 30 / lowered Make to 5 so Max was never below Min.
        // Make (IndustryMin) and Sell (MarketMax) are independent, so a cross-range pair is kept.
        Assert.That(WarehouseStockUi.WithMin(10, 20, 30), Is.EqualTo(((long?)30, (long?)20)), "Make may sit above Sell");
        Assert.That(WarehouseStockUi.WithMax(10, 20, 5), Is.EqualTo(((long?)10, (long?)5)), "Sell may sit below Make");
        Assert.That(WarehouseStockUi.WithMin(10, 20, null), Is.EqualTo(((long?)null, (long?)20)));
        Assert.That(WarehouseStockUi.WithMax(10, 20, null), Is.EqualTo(((long?)10, (long?)null)));
        Assert.That(WarehouseStockUi.WithMin(null, 20, 30), Is.EqualTo(((long?)30, (long?)20)));
        Assert.That(WarehouseStockUi.WithMax(10, null, 5), Is.EqualTo(((long?)10, (long?)5)));
    }

    [Test]
    public void Command_ClearsWhenBothBoundsAreUnset_OtherwiseSets()
    {
        var clear = WarehouseStockUi.Command(9, "iron", null, null);
        Assert.That(clear, Is.TypeOf<ClearStockRuleCommand>());
        Assert.That(((ClearStockRuleCommand)clear).TargetEntityId, Is.EqualTo(9));
        Assert.That(((ClearStockRuleCommand)clear).CargoId, Is.EqualTo("iron"));

        var set = WarehouseStockUi.Command(9, "water", null, 50);
        Assert.That(set, Is.TypeOf<SetStockRuleCommand>());
        var typed = (SetStockRuleCommand)set;
        Assert.That((typed.TargetEntityId, typed.CargoId, typed.Min, typed.Max), Is.EqualTo((9, "water", (long?)null, (long?)50)));

        var crossed = (SetStockRuleCommand)WarehouseStockUi.Command(9, "iron", 30, 10);
        Assert.That((crossed.Min, crossed.Max), Is.EqualTo(((long?)30, (long?)10)),
            "the legacy two-field command does not clamp Make above Sell");
    }

    [Test]
    public void RefusalMessage_ShowsTheEngineReason_WhenTheCommandIsRejected()
    {
        Assert.That(WarehouseStockUi.RefusalMessage(null), Is.Null);
        Assert.That(WarehouseStockUi.RefusalMessage(CommandResult.Ok("ok")), Is.Null);
        Assert.That(WarehouseStockUi.RefusalMessage(CommandResult.Reject("Max cannot be below min.")), Is.EqualTo("Max cannot be below min."));
        Assert.That(WarehouseStockUi.RefusalMessage(new CommandResult(false)), Is.EqualTo("The command was refused."));
        Assert.That(WarehouseStockUi.RefusalMessage(CommandResult.Reject("Buy would overfill the warehouse.")),
            Is.EqualTo("Buy would overfill the warehouse."),
            "a SetStockRange refusal reason is already shown via this hook");
    }

    [Test]
    public void MarketSlotsAndListingMarker_DescribeEachState()
    {
        Assert.That(WarehouseStockUi.MarketSlotsText(2, 8), Is.EqualTo("Market slots 2/8"));
        Assert.That(WarehouseStockUi.MarketSlotsText(0, 0), Is.EqualTo("Market slots 0/0"));
        Assert.That(WarehouseStockUi.ListingMarker(StockListingState.Listed), Is.EqualTo("Listed"));
        Assert.That(WarehouseStockUi.ListingMarker(StockListingState.NoSlot), Is.EqualTo("No slot"));
        Assert.That(WarehouseStockUi.ListingMarker(StockListingState.NoHead), Is.EqualTo("No market head"));
        Assert.That(WarehouseStockUi.ListingMarker(StockListingState.Idle), Is.EqualTo("Idle"));
        Assert.That(WarehouseStockUi.ListingTooltip(StockListingState.Listed), Does.Contain("listing"));
        Assert.That(WarehouseStockUi.ListingTooltip(StockListingState.NoSlot), Does.Contain("slot"));
        Assert.That(WarehouseStockUi.ListingTooltip(StockListingState.NoHead), Does.Contain("market head"));
        Assert.That(WarehouseStockUi.ListingTooltip(StockListingState.Idle), Does.Contain("no slot used").IgnoreCase);
        Assert.That(WarehouseStockUi.ShowAdminBadge(true, playerEdited: false), Is.True);
        Assert.That(WarehouseStockUi.ShowAdminBadge(true, playerEdited: true), Is.False, "a player edit hides the badge immediately");
        Assert.That(WarehouseStockUi.ShowAdminBadge(false, playerEdited: false), Is.False);
        Assert.That(WarehouseStockUi.ShowAdminBadge(false, playerEdited: true), Is.False);
    }

    [Test]
    public void Rows_CarryAdminSetAndMaxAllowedMin_AndTheyDriveTheBadgeAndCap()
    {
        var rule = new StockRuleView("iron", "Iron", 10, 80)
        {
            MarketMin = 10,
            AdminSet = true,
            MaxAllowedMin = 50,
        };
        var row = WarehouseStockUi.Rows(Storage(rules: new[] { rule })).Single();
        Assert.That(row.AdminSet, Is.True);
        Assert.That(row.MaxAllowedMin, Is.EqualTo(50));
        Assert.That(WarehouseStockUi.ShowAdminBadge(row.AdminSet, playerEdited: false), Is.True);
        Assert.That(WarehouseStockUi.ShowAdminBadge(row.AdminSet, playerEdited: true), Is.False);

        var state = WarehouseRangeUi.Layout(
            row.MarketMin, row.Min, row.IndustryMax, row.Max, row.Stock, row.Queued,
            industrySeatFilled: true, marketSeatFilled: true, canRecycle: row.IsRecyclable,
            maxAllowedMin: row.MaxAllowedMin);
        Assert.That(WarehouseRangeUi.CapMinHandle(80, 10, row.MaxAllowedMin), Is.EqualTo(50));
        var raised = WarehouseRangeUi.Drag(state, WarehouseHandle.MarketMin, 80);
        Assert.That(raised.MarketMin, Is.EqualTo(50), "a raise is capped by the rule's MaxAllowedMin");
    }

    [Test]
    public void AdminManagesWarehouse_AndSetAdminManagesWarehouse_UseTheRealFields()
    {
        Assert.That(Storage().AdminManagesWarehouse, Is.False);
        var managed = new CargoStorageView(0, 0, 0) { AdminManagesWarehouse = true };
        Assert.That(managed.AdminManagesWarehouse, Is.True);

        var on = new SetAdminManagesWarehouse(9, true);
        Assert.That((on.ColonyEntityId, on.Enabled, on.TargetEntityId), Is.EqualTo((9, true, 9)));
        var off = new SetAdminManagesWarehouse(9, false);
        Assert.That(off.Enabled, Is.False);
    }
}

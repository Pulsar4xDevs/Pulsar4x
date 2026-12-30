using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>Stock rule improvements (docs/plans/stock-rules-qol.md): the immediate administrator, recommendations and passive producers at Make.</summary>
[TestFixture]
[NonParallelizable]
public class StockRulesQolTests : WarehouseRangeFixture
{
    CargoStorageDB Store => _earth.TryGetDataBlob<CargoStorageDB>(out var s) ? s : throw new KeyNotFoundException(nameof(CargoStorageDB));
    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var i) ? i : throw new KeyNotFoundException(nameof(FactionInfoDB));
    ColonyStockRulesDB Rules => _earth.TryGetDataBlob<ColonyStockRulesDB>(out var r) ? r : throw new KeyNotFoundException(nameof(ColonyStockRulesDB));
    CargoStorageView View() => new GameProjector(_game).ProjectEntity(_earth, _player.Id).GetView<CargoStorageView>()!;
    long Stock(string id) => Store.GetUnitsStored(Info.Data.CargoGoods.GetAny(id)!, false);
    Entity Npc => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID != _player.Id);

    void SetStock(string id, long units)
    {
        var good = Info.Data.CargoGoods.GetAny(id)!;
        long have = Store.GetUnitsStored(good, false);
        if (have > units) Store.RemoveCargoByUnit(good, have - units);
        else if (have < units) Store.AddCargoByUnit(good, units - have);
        Assert.That(Stock(id), Is.EqualTo(units));
    }

    void Mine()
    {
        var processor = new MineResourcesProcessor();
        processor.Init(_game);
        processor.ProcessEntity(_earth, 86400);
    }

    [Test]
    public void TurningTheAdministratorOn_SetsTargetsAtOnce_ForMinedFarmedAndMadeGoods()
    {
        Assert.That(Send(new SetAdminManagesWarehouse(_earth.Id, true)).Accepted, Is.True);
        var view = View();
        Assert.That(view.StockRules, Is.Not.Empty, "visible without a tick");
        foreach (var id in new[] { "iron", "copper", "food", "water", "stainless-steel" })
        {
            var rule = StockRules.Get(_earth, id);
            Assert.That(rule, Is.Not.Null, id);
            Assert.That(rule!.AdminSet, Is.True, id);
            Assert.That(rule.Min, Is.GreaterThan(0), id);
        }
        Assert.That(Rules.Rules.Values.Where(r => r.Max != null), Is.Empty, "no new selling");
        var needs = ColonyNeeds.NeedGoods(_earth);
        foreach (var rule in Rules.Rules.Values.Where(r => r.MarketMin != null))
            Assert.That(needs.Contains(rule.CargoId) || ColonyPowerProcessor.FuelReserveUnits(_earth, rule.CargoId) > 0
                || RunMarketPlan.Needed(_earth, rule.CargoId) > 0, Is.True, $"{rule.CargoId}: Buy only for a real need");
        Assert.That(ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime, force: true), Is.Zero, "a second pass changes nothing");
    }

    [Test]
    public void FoodAndWaterMake_IncludeThePopulationReserve()
    {
        var recs = WarehouseAdmin.Recommend(_earth);
        Assert.That(recs["food"].IndustryMin, Is.GreaterThanOrEqualTo((recs["food"].MarketMin ?? 0) + (long)(ColonyNeeds.FoodPerDay(_earth) * ColonyNeeds.WarnDays)));
        Assert.That(recs["water"].IndustryMin, Is.GreaterThanOrEqualTo((recs["water"].MarketMin ?? 0) + (long)(ColonyNeeds.WaterPerDay(_earth) * ColonyNeeds.WarnDays)));
    }

    [Test]
    public void TheTargets_ShareATightStore_AndDoNotOverfillIt()
    {
        var store = Store.TypeStores["general-storage"];
        double shrink = store.FreeVolume - 20;
        store.MaxVolume -= shrink;
        store.FreeVolume -= shrink;
        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, true), Is.Null);
        double asked = 0;
        int sharing = 0;
        foreach (var rule in Rules.Rules.Values)
        {
            var item = StockRules.Item(_earth, rule.CargoId)!;
            if (item.CargoTypeID != "general-storage")
                continue;
            long gap = Math.Max(rule.Min ?? 0, rule.MarketMin ?? 0) - Store.GetUnitsStoredByDesign(item, false);
            if (gap > 0)
            {
                asked += gap * item.VolumePerUnit;
                sharing++;
            }
        }
        Assert.That(asked, Is.LessThanOrEqualTo(store.FreeVolume + 1e-6));
        Assert.That(sharing, Is.GreaterThan(1), "more than one good gets a share");
    }

    [Test]
    public void FairShare_GivesEqualShares_AndPassesOnWhatIsLeft()
    {
        var given = WarehouseAdmin.FairShare(new[] { 10.0, 100, 100, 0 }, 90);
        Assert.That(given, Is.EqualTo(new[] { 10.0, 40, 40, 0 }));
    }

    [Test]
    public void Recommending_ChangesNothing_AndResetAppliesItAtOnce()
    {
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", null, 1000, null, null)).Accepted, Is.True);
        string before = Game.Save(_game);
        var rec = WarehouseAdmin.Recommend(_earth)["iron"];
        Assert.That(Game.Save(_game), Is.EqualTo(before), "no state changed");

        var shown = View().StockRules.Single(r => r.CargoId == "iron");
        Assert.That(shown.CanResetToAdmin, Is.True);
        Assert.That(shown.Recommended?.IndustryMin, Is.EqualTo(rec.IndustryMin));

        Assert.That(Send(new ResetStockRuleToAdminCommand(_earth.Id, "iron")).Accepted, Is.True);
        var rule = StockRules.Get(_earth, "iron")!;
        Assert.That((rule.AdminSet, rule.Min, rule.MarketMin), Is.EqualTo((true, rec.IndustryMin, rec.MarketMin)));
        Assert.That(View().StockRules.Single(r => r.CargoId == "iron").CanResetToAdmin, Is.False);
    }

    [Test]
    public void Reset_WithNoRecommendation_RemovesTheRule()
    {
        var recs = WarehouseAdmin.Recommend(_earth);
        string id = Info.Data.CargoGoods.GetMineralsList().Select(m => m.UniqueID).OrderBy(i => i, StringComparer.Ordinal)
            .First(i => !recs.ContainsKey(i) && Stock(i) > 0);
        Assert.That(StockRules.SetRange(_earth, id, null, 10, null, null), Is.Null);
        Assert.That(Send(new ResetStockRuleToAdminCommand(_earth.Id, id)).Accepted, Is.True);
        Assert.That(StockRules.Get(_earth, id), Is.Null);
    }

    [Test]
    public void Mines_PauseAtMake_AndResumeBelowIt()
    {
        long start = Stock("iron");
        Assert.That(StockRules.SetRange(_earth, "iron", null, start + 100, null, null), Is.Null);
        Mine();
        Assert.That(Stock("iron"), Is.EqualTo(start + 100), "stops exactly at Make");
        Mine();
        Assert.That(Stock("iron"), Is.EqualTo(start + 100), "stays paused");
        var view = View().StockRules.Single(r => r.CargoId == "iron");
        Assert.That((view.PassiveProducer, view.PassivePaused), Is.EqualTo(("Mines", true)));
        SetStock("iron", start);
        Mine();
        Assert.That(Stock("iron"), Is.EqualTo(start + 100), "resumes below it");
    }

    [Test]
    public void AByProductAtItsMake_DoesNotStopTheMainOutput()
    {
        Assert.That(StockRules.SetRange(_earth, "regolith", null, 0, null, null), Is.Null);
        long iron = Stock("iron");
        Mine();
        Assert.That(Stock("iron"), Is.GreaterThan(iron));
        Assert.That(Stock("regolith"), Is.Zero);
    }

    [Test]
    public void APausedMine_DrawsItsIdleShare()
    {
        ColonyPowerProcessor.Recalc(_earth);
        if (!_earth.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        double before = power.Demand_kW;
        Assert.That(Send(new SetStockRangeCommand(_earth.Id, "iron", null, 0, null, null)).Accepted, Is.True);
        Assert.That(power.Demand_kW, Is.LessThan(before), "the iron mine idles at once");
        Assert.That(Send(new ClearStockRuleCommand(_earth.Id, "iron")).Accepted, Is.True);
        Assert.That(power.Demand_kW, Is.EqualTo(before).Within(1e-6));
    }

    [Test]
    public void Farms_Water_Air_Fertiliser_AndDumps_StopAtMake()
    {
        long oldWater = WaterSector.Ceiling(_earth);
        Assert.That(StockRules.SetRange(_earth, "water", null, null, 50_000, null), Is.Null);
        Assert.That(WaterSector.Ceiling(_earth), Is.EqualTo(oldWater), "an old IndustryMax is ignored on a player colony");
        Assert.That(StockRules.SetRange(_earth, "water", null, 40_000, 50_000, null), Is.Null);
        Assert.That(WaterSector.Ceiling(_earth), Is.EqualTo(40_000));
        StockRules.Clear(_earth, "water");
        Assert.That(WaterSector.Ceiling(_earth), Is.EqualTo(oldWater));

        Assert.That(StockRules.SetRange(_earth, "food", null, 123_456, null, null), Is.Null);
        Assert.That(ColonyNeeds.FoodCap(_earth), Is.EqualTo(123_456), "farms stop exactly at Make");

        Assert.That(StockRules.SetRange(_earth, "scrap", null, 777, null, null), Is.Null);
        Assert.That(Dumps.Cap(_earth, "scrap"), Is.EqualTo(777));

        Assert.That(StockRules.SetRange(_earth, WaterSector.WasteWaterId, null, 500, null, null), Is.Null);
        Assert.That(WaterSector.WasteCap(_earth), Is.EqualTo(500));

        Assert.That(StockRules.SetRange(_earth, AirSeparation.OxygenId, null, 300, null, null), Is.Null);
        SetStock(AirSeparation.OxygenId, 0);
        AirSeparation.RunDays(_earth, 1);
        Assert.That(Stock(AirSeparation.OxygenId), Is.EqualTo(300));

        StockRules.WriteAdminRule(_earth, Fertiliser.Id, null, 222, null, null);
        Assert.That(Fertiliser.Cap(_earth), Is.EqualTo(222));
    }

    static readonly string[] LeftoverGoods =
        { "water", WaterSector.WasteWaterId, AirSeparation.OxygenId, Fertiliser.Id, ScrapRecycling.ScrapId, BlendMath.ResidueId };

    [Test]
    public void TheRecycleSlider_IsHiddenWhereMakeSetsTheCap_AndKeptWhereItRecyclesOrSifts()
    {
        foreach (var id in LeftoverGoods)
        {
            StockRules.WriteAdminRule(_earth, id, null, null, 500, null);
            Assert.That(StockRules.ShowsIndustryMax(_earth, id), Is.False, id);
            var row = View().StockRules.Single(r => r.CargoId == id);
            Assert.That((row.IsRecyclable, row.IndustryMax), Is.EqualTo((false, (long?)null)), $"{id}: no Recycle slider, no leftover value");
        }

        string part = Info.ComponentDesigns.Keys.OrderBy(k => k, StringComparer.Ordinal).First(id => StockRules.Item(_earth, id) != null);
        Assume.That(Sifting.Sifts(_earth, "regolith"), Is.True);
        foreach (var id in new[] { part, "regolith" })
        {
            Assert.That(StockRules.SetRange(_earth, id, null, null, 500, null), Is.Null, id);
            var row = View().StockRules.Single(r => r.CargoId == id);
            Assert.That((row.IsRecyclable, row.IndustryMax), Is.EqualTo((true, (long?)500)), $"{id}: really recycled or sifted");
        }

        var npc = Npc;
        foreach (var id in LeftoverGoods)
        {
            Assert.That(StockRules.LeftoverIndustryMax(npc, id), Is.False, id);
            Assert.That(StockRules.ShowsIndustryMax(npc, id), Is.EqualTo(StockRules.HasIndustryMax(npc, id)), $"{id}: an NPC colony is unchanged");
        }
        StockRules.WriteAdminRule(npc, WaterSector.WasteWaterId, null, null, 123, null);
        Assert.That(StockRules.IndustryMax(npc, WaterSector.WasteWaterId), Is.EqualTo(123));
        Assert.That(WaterSector.WasteCap(npc), Is.LessThanOrEqualTo(123), "an NPC's waste water IndustryMax still caps it");
    }

    [Test]
    public void AnOldIndustryMax_IsIgnoredForAHiddenGood_OnThePlayersColony()
    {
        long water = WaterSector.Ceiling(_earth), waste = WaterSector.WasteCap(_earth), fertiliser = Fertiliser.Cap(_earth);
        long scrap = Dumps.Cap(_earth, ScrapRecycling.ScrapId), residue = Dumps.Cap(_earth, BlendMath.ResidueId);
        foreach (var id in LeftoverGoods)
            StockRules.WriteAdminRule(_earth, id, null, null, 7, null);
        foreach (var id in LeftoverGoods)
            Assert.That(StockRules.IndustryMax(_earth, id), Is.Null, id);
        Assert.That(WaterSector.Ceiling(_earth), Is.EqualTo(water));
        Assert.That(WaterSector.WasteCap(_earth), Is.EqualTo(waste));
        Assert.That(Fertiliser.Cap(_earth), Is.EqualTo(fertiliser));
        Assert.That(Dumps.Cap(_earth, ScrapRecycling.ScrapId), Is.EqualTo(scrap));
        Assert.That(Dumps.Cap(_earth, BlendMath.ResidueId), Is.EqualTo(residue));

        SetStock(AirSeparation.OxygenId, 0);
        AirSeparation.RunDays(_earth, 1);
        Assume.That(AirSeparation.Capacity(_earth), Is.GreaterThan(0));
        Assert.That(Stock(AirSeparation.OxygenId), Is.GreaterThan(7), "the gases are not held at the old IndustryMax");

        var recs = WarehouseAdmin.Recommend(_earth);
        foreach (var id in LeftoverGoods)
            Assert.That(recs.TryGetValue(id, out var rec) ? rec.IndustryMax : null, Is.Null, $"{id}: the administrator does not keep it");
        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, true), Is.Null);
        foreach (var id in LeftoverGoods)
            Assert.That(StockRules.Get(_earth, id)?.IndustryMax, Is.Null, $"{id}: the administrator's own rule drops it");
    }

    [Test]
    public void TheAdministrator_KeepsWasteWaterUnderTheStorageWarning_ButAboveTwoDaysOfIt()
    {
        Assert.That(WarehouseAdmin.WasteFillShare, Is.LessThan(ColonyStorageWarning.RearmFill), "under the re-arm level, so far under the warnings");
        var waste = Info.Data.CargoGoods.GetAny(WaterSector.WasteWaterId)!;
        SetStock(WaterSector.WasteWaterId, 0);
        long room = Math.Max(0, Store.GetFreeUnitSpace(waste, false));
        double perDay = PassiveStock.Producers(_earth)[WaterSector.WasteWaterId].PerDay;
        Assume.That(room * WarehouseAdmin.WasteFillShare, Is.GreaterThan(perDay * WarehouseAdmin.WasteMinDays), "the tanks hold more than two days");

        Assert.That(StockRules.SetAdminManagesWarehouse(_earth, true), Is.Null);
        long make = StockRules.Get(_earth, WaterSector.WasteWaterId)!.Min!.Value;
        Assert.That(make, Is.LessThanOrEqualTo((long)(room * WarehouseAdmin.WasteFillShare)));
        Assert.That(make, Is.GreaterThanOrEqualTo((long)(perDay * WarehouseAdmin.WasteMinDays)));

        WaterSector.AddWaste(_earth, room);
        long held = Stock(WaterSector.WasteWaterId);
        Assert.That(held, Is.EqualTo(make), "waste water stops at the Make");
        Assert.That(held / (double)(held + Store.GetFreeUnitSpace(waste, false)), Is.LessThan(ColonyStorageWarning.EarlyFill));

        for (int day = 0; day < 3; day++)
        {
            Assert.That(ManageWarehousePlan.Run(_earth, _earth.StarSysDateTime.AddDays(day * ManageWarehousePlan.IntervalDays), force: true), Is.Zero,
                "the next passes keep the same rules, full tanks or not");
            SetStock(WaterSector.WasteWaterId, day % 2 == 0 ? 0 : make);
        }
        Assert.That(StockRules.Get(_earth, WaterSector.WasteWaterId)!.Min, Is.EqualTo(make));
    }

    [Test]
    public void NpcColonies_KeepTheOldBehaviour()
    {
        var npc = Npc;
        Assert.That(StockRules.UsesPlayerStockRules(npc), Is.False);
        StockRules.WriteAdminRule(npc, "food", null, 1000, null, null);
        Assert.That(StockRules.PassiveCap(npc, "food"), Is.Null);
        Assert.That(ColonyNeeds.FoodCap(npc), Is.EqualTo(1000 + (long)Math.Ceiling(ColonyNeeds.FoodPerDay(npc) * ColonyNeeds.WarnDays)));
        Assert.That(WarehouseAdmin.Recommend(npc), Is.Empty);
        Assert.That(WarehouseAdmin.Reset(npc, "food"), Is.Not.Null);
    }

    [Test]
    public void AnAdministratorBuy_WithNoSell_SellsNothing()
    {
        var row = new MarketPolicyRow { CargoId = "iron", AutoPriced = true, Ask = 1 };
        StockRules.WriteAdminRule(_earth, "iron", 10, null, null, null);
        Assert.That(StockRules.AdminSellsNothing(_earth, row, "iron"), Is.True);
        StockRules.WriteAdminRule(_earth, "iron", 10, null, null, 20);
        Assert.That(StockRules.AdminSellsNothing(_earth, row, "iron"), Is.False);
    }

    [Test]
    public void Ui_TagsOwners_DrawsGhosts_AndKeepsPassiveMakeLive()
    {
        Assert.That(StockRuleOwnerUi.Tag(true, true), Is.EqualTo("Admin"));
        Assert.That(StockRuleOwnerUi.Tag(true, false), Is.EqualTo("You"));
        Assert.That(StockRuleOwnerUi.Tag(false, true), Is.Empty);

        var rec = new StockRecommendationView(50, 5000, null, null);
        Assert.That(StockRuleOwnerUi.Ghosts(rec), Is.EqualTo(new[] { (WarehouseHandle.MarketMin, 50L), (WarehouseHandle.IndustryMin, 5000L) }));
        Assert.That(StockRuleOwnerUi.GhostAxis(rec), Is.GreaterThanOrEqualTo(5000));

        var passive = new StockRuleView("iron", "Iron", 100, null) { PassiveProducer = "Mines", PassivePaused = true, Stock = 100 };
        var made = new StockRuleView("stainless-steel", "Steel", 100, null);
        Assert.That(StockRuleOwnerUi.NeedsIndustryHead(passive), Is.False);
        Assert.That(StockRuleOwnerUi.NeedsIndustryHead(made), Is.True);

        var cargo = new CargoStorageView(0, 0, 0)
        {
            StockRules = new[] { passive, made },
            PassiveProducers = new Dictionary<string, string> { ["iron"] = "Mines", ["copper"] = "Mines" },
        };
        var rows = WarehouseStockUi.Rows(cargo, new[] { new MarketGoodChoice("copper", "Copper") });
        var iron = rows.Single(r => r.CargoId == "iron");
        Assert.That(StockRuleOwnerUi.PassiveState(iron, 100)?.Word, Is.EqualTo("Paused"));
        Assert.That(StockRuleOwnerUi.PassiveState(iron with { PassivePaused = false }, 40)?.Word, Is.EqualTo("Producing"));
        Assert.That(rows.Single(r => r.CargoId == "copper").IsPassive, Is.True, "known before a rule is set");
        Assert.That(StockRuleOwnerUi.PassiveState(rows.Single(r => r.CargoId == "stainless-steel"), 0), Is.Null);
    }
}

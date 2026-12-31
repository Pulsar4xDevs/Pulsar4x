using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Storage;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 17 slice 3 (docs/plans/canopus-spice.md): spice in the deposit, mining, warehouse and consumption
/// views, the worm hazard row and the harvester in the component designer. The game setup is CanopusSpiceTests'.
/// </summary>
[TestFixture]
public class CanopusSpiceUiTests
{
    static GameProjector Projector(NewGameResult created) => new(created.Game);

    [Test]
    public void SpiceDeposit_IsListed_OnlyAfterTheFactionsOwnCrustSurvey_EvenBeforeTheResearch()
    {
        var created = CanopusSpiceTests.NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var arrakis = CanopusSpiceTests.Arrakis(game);
        if (!arrakis.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));

        string[] Names() => Projector(created).ProjectEntity(arrakis, created.Faction.Id)
            .GetView<MineralDepositsView>()!.Deposits.Select(d => d.Name).ToArray();

        Assert.That(Names(), Does.Not.Contain("Spice"), "at start");
        GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.SurfaceLevel);
        Assert.That(Names(), Does.Not.Contain("Spice"), "a surface survey does not find it");

        GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.CrustLevel);
        Assert.That(info.Data.CargoGoods.Contains(Spice.MineralId), Is.False, "not researched yet");
        var spice = Projector(created).ProjectEntity(arrakis, created.Faction.Id)
            .GetView<MineralDepositsView>()!.Deposits.Single(d => d.Name == "Spice");
        Assert.That(spice.Access, Is.EqualTo(DepositAccess.Full));
        Assert.That(spice.Accessibility, Is.EqualTo(0.3).Within(1e-9));
    }

    [Test]
    public void SpiceMiningRow_NeedsTheDepositKnown_AndShowsBeforeTheResearch()
    {
        // Test-only setup: an unsurveyed spice deposit on Earth, where the faction has a colony.
        var created = CanopusSpiceTests.NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = CanopusSpiceTests.EarthColony(created);
        if (!created.Body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposit = new MineralDeposit { Accessibility = 0.3, Amount = new Masked<long>(1_000_000, AccessLevel.None), HalfOriginalAmount = 500_000 };
        minerals.Minerals[CanopusSpiceTests.SpiceId(game)] = deposit;

        string[] Names() => Projector(created).ProjectEntity(earth, created.Faction.Id)
            .GetView<ColonyMiningView>()!.Minerals.Select(m => m.Name).ToArray();

        Assert.That(Names(), Does.Contain("Iron"));
        Assert.That(Names(), Does.Not.Contain("Spice"), "unsurveyed spice is not leaked");

        var amount = deposit.Amount;
        amount.GrantFull(info.FactionMask);
        deposit.Amount = amount;
        Assert.That(Names(), Does.Contain("Spice"), "known, though spice is still locked cargo");

        info.Data.Unlock(Spice.TechId);
        info.Data.IncrementTechLevel(Spice.TechId);
        Assert.That(Names().Count(n => n == "Spice"), Is.EqualTo(1), "one row after the research too");
    }

    [Test]
    public void SpiceInTheWarehouse_IsAMineral_FromMining()
    {
        var created = CanopusSpiceTests.NewGame(12345678);
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock(Spice.TechId);
        info.Data.IncrementTechLevel(Spice.TechId);
        var earth = CanopusSpiceTests.EarthColony(created);
        var spice = info.Data.CargoGoods.GetAny(Spice.MineralId);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spice!, 50), Is.EqualTo(50));

        var storage = Projector(created).ProjectEntity(earth, created.Faction.Id).GetView<CargoStorageView>();
        var row = WarehouseStockUi.Rows(storage).Single(r => r.CargoId == Spice.MineralId);
        Assert.That(row.Name, Is.EqualTo("Spice"));
        Assert.That(row.Stock, Is.EqualTo(50));
        Assert.That(row.ItemKind, Is.EqualTo("Mineral"));
        Assert.That(WarehouseStockFilter.CategoryMatches(row, "Mineral"), Is.True);
        Assert.That(WarehouseSectors.SectorOf(row, null), Is.EqualTo(WarehouseSectors.Mining));
    }

    [Test]
    public void SpiceHarvester_IsInTheDesigner_OnlyAfterTheResearch_AsAColonyFacility()
    {
        var created = CanopusSpiceTests.NewGame(12345678);
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        bool Listed() => Projector(created).ProjectComponentDesigns(created.Faction.Id)!.Templates.Any(t => t.Id == Spice.HarvesterTemplateId);
        Assert.That(Listed(), Is.False, "locked until Spice Harvesting");

        info.Data.Unlock(Spice.TechId);
        info.Data.IncrementTechLevel(Spice.TechId);
        var template = Projector(created).ProjectComponentDesigns(created.Faction.Id)!.Templates.Single(t => t.Id == Spice.HarvesterTemplateId);
        Assert.That(template.Name, Is.EqualTo("Spice Harvester"));
        Assert.That(template.Description, Does.Contain("spice"));

        var entry = DesignFilterWidget.DescribeTemplate(template);
        Assert.That(entry.Categories, Is.EqualTo(new[] { "Colony" }));
        Assert.That(entry.Type, Is.EqualTo("Facility"));
        var filter = new DesignFilterWidget { SearchText = "spice" };
        Assert.That(filter.Filter(new[] { template }, DesignFilterWidget.DescribeTemplate), Has.Count.EqualTo(1));
    }

    [Test]
    public void ColonyView_ShowsSpiceGood_Bonus_AndTheWormHazard()
    {
        var created = CanopusSpiceTests.NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = CanopusSpiceTests.EarthColony(created);
        ColonyNeeds.Ensure(earth);
        var now = game.TimePulse.GameGlobalDateTime;

        ColonyNeedsView Needs() => Projector(created).ProjectEntity(earth, created.Faction.Id).GetView<ColonyNeedsView>()!;

        var before = Needs();
        Assert.That(before.SpiceKnown, Is.False);
        Assert.That(before.WormsHere, Is.False, "no spice on Earth");
        Assert.That(ColonyWorkforceDisplay.Goods(before).Select(g => g.Name), Does.Not.Contain("Spice"));

        info.Data.Unlock(Spice.TechId);
        info.Data.IncrementTechLevel(Spice.TechId);
        game.Settings.SpicePer1000PerMonth = 0.001;
        var spice = info.Data.CargoGoods.GetAny(Spice.MineralId);
        double need = ColonyNeeds.People(earth) / 1000.0 * 0.001;
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var earthCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        earthCargoStorageDB.AddCargoByUnit(spice!, 2 * (long)Math.Ceiling(need) + 10);
        ColonyNeeds.RunDay(earth, now);
        ColonyNeeds.RunDay(earth, now.AddDays(30));

        var met = Needs();
        Assert.That(met.SpiceKnown, Is.True);
        Assert.That(met.SpiceMet, Is.True);
        Assert.That(met.SpicePerDay, Is.EqualTo(need / 30).Within(1e-9));
        var row = ColonyWorkforceDisplay.Goods(met).Last();
        Assert.That(row.Name, Is.EqualTo("Spice"));
        Assert.That(ColonyWorkforceDisplay.StatusText(row), Is.EqualTo("Supplied"));
        Assert.That(ColonyWorkforceDisplay.SpiceBonusText(met), Is.EqualTo("+3 satisfaction"));
        Assert.That(met.SatisfactionParts.Select(ColonyWorkforceDisplay.SatisfactionPartLine), Does.Contain("Spice  +3"));

        // Test-only: a known spice deposit on Earth makes it a worm world.
        var deposit = new MineralDeposit { Accessibility = 1, Amount = new Masked<long>(1_000_000, AccessLevel.None), HalfOriginalAmount = 500_000 };
        var amount = deposit.Amount;
        amount.GrantFull(info.FactionMask);
        deposit.Amount = amount;
        if (!created.Body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.Minerals[CanopusSpiceTests.SpiceId(game)] = deposit;
        game.Settings.SpiceWormOutputLoss = 0.5;
        game.Settings.SpiceWormChancePerDay = 1;
        var struck = Needs();
        Assert.That(struck.WormsHere, Is.True);
        Assert.That(struck.WormHarvestFactorToday, Is.EqualTo(0.5));
        Assert.That(ColonyWorkforceDisplay.WormText(struck), Is.EqualTo("Struck today: -50% spice harvest"));
        game.Settings.SpiceWormChancePerDay = 0.05;
        var calm = Needs() with { WormHarvestFactorToday = 1 };
        Assert.That(ColonyWorkforceDisplay.WormText(calm), Is.EqualTo("Calm today (5% a day, -50% harvest on a strike)"));
    }

    [Test]
    public void SpiceShort_IsNotAWarning_AndGivesNoBonus()
    {
        var needs = new ColonyNeedsView { SpiceKnown = true, SpicePerDay = 0.1, SpiceMet = false, SpiceBonus = 3 };
        var row = ColonyWorkforceDisplay.Goods(needs).Single(g => g.Name == "Spice");
        Assert.That(ColonyWorkforceDisplay.StatusText(row), Is.EqualTo("Short (no penalty)"));
        Assert.That(ColonyWorkforceDisplay.StatusIsShort(row), Is.False);
        Assert.That(ColonyWorkforceDisplay.SpiceBonusText(needs), Is.EqualTo("None (no penalty)"));
        Assert.That(ColonyWorkforceDisplay.StatusText(row with { Stock = 5 }), Is.EqualTo("Supplied"));
    }
}

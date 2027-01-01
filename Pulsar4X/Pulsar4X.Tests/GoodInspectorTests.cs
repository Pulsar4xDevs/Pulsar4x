using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The good inspector: the sources and uses <see cref="GoodSources"/> finds in the real data, on a fresh Early Tech quickstart at
/// Earth, and the window's history and filter.
/// </summary>
[TestFixture]
[NonParallelizable]
public class GoodInspectorTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _earth = null!;
    EngineGameServer _server = null!;
    PlayerSession _session;

    [SetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.faction;
        _earth = Info.Colonies.First(c => c.IsValid);
        _server = new EngineGameServer(_game);
        _session = new PlayerSession(Guid.NewGuid(), _player.Id);
    }

    [TearDown]
    public void Dispose() => _server.Dispose();

    FactionInfoDB Info => _player.Blob<FactionInfoDB>();

    IndustryAbilityDB Industry => _earth.Blob<IndustryAbilityDB>();

    GoodInfoView Page(string goodId, bool atEarth = true)
        => _server.GetGoodInfo(_session, goodId, atEarth ? _earth.Id : null)!;

    [Test]
    public void Methalox_HasItsRecipe_WithInputsStockAndTheLineThatRunsIt()
    {
        var recipe = Info.Data.CargoGoods.GetMaterial("methalox");
        var page = Page("methalox");
        Assert.That(page.Name, Is.EqualTo(recipe.Name));
        Assert.That(page.PlaceId, Is.EqualTo(_earth.Id));
        Assert.That(page.Stock, Is.EqualTo(_earth.Blob<CargoStorageDB>().GetUnitsStored(recipe, false)));

        var source = page.Sources.Single(s => s.Kind == GoodSourceKind.Recipe);
        Assert.That(source.PerBatch, Is.EqualTo(recipe.OutputAmount));
        Assert.That(source.Points, Is.EqualTo(recipe.IndustryPointCosts));
        Assert.That(source.Inputs.ToDictionary(i => i.GoodId, i => i.Amount), Is.EqualTo(recipe.ResourceCosts));
        Assert.That(source.Facilities, Does.Contain("Refinery"));
        Assert.That(source.RunsHere, Is.True);
        Assert.That(source.LineId, Is.EqualTo(ColonyAutomation.LineFor(Industry, new IndustryJob(recipe))));
        Assert.That(source.Where, Is.EqualTo(Industry.ProductionLines[source.LineId].Name));
        Assert.That(source.PerDay, Is.GreaterThan(0));
        Assert.That(page.Sources.Count(s => s.Best), Is.EqualTo(1));
        Assert.That(page.Sources[0].Best, Is.True, "the best source leads the list");
        Assert.That(page.UsedIn, Has.Some.Matches<GoodUseView>(u => u.Kind == "Fuel"), "engines burn it");
    }

    [Test]
    public void TheQueueButtonsCommand_IsAcceptedOnTheLineThePageNames()
    {
        var source = Page("methalox").Sources.Single(s => s.Kind == GoodSourceKind.Recipe);
        var result = _server.SubmitCommand(_session, new QueueIndustryJobCommand(_earth.Id, source.LineId, source.DesignId, 2, false, source.SiteOnly));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Industry.ProductionLines[source.LineId].Jobs, Has.Some.Matches<IndustryJob>(j => j.ItemGuid == "methalox" && j.NumberOrdered == 2));
    }

    [Test]
    public void WithNoColony_ThePageIsReferenceOnly()
    {
        var page = Page("methalox", atEarth: false);
        Assert.That(page.PlaceId, Is.Null);
        Assert.That(page.Stock, Is.Zero);
        Assert.That(page.Sources, Is.Not.Empty);
        Assert.That(page.Sources, Has.None.Matches<GoodSourceView>(s => s.RunsHere || s.Best || s.LineId.Length > 0));
        Assert.That(page.Sources.Single(s => s.Kind == GoodSourceKind.Recipe).Inputs, Is.Not.Empty);
    }

    [Test]
    public void SomebodyElsesColony_GivesNothingAwayAboutIt()
    {
        var other = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID != _player.Id);
        Assert.That(_server.GetGoodInfo(_session, "methalox", other.Id)!.PlaceId, Is.Null);
    }

    [Test]
    public void AnUnknownGood_HasNoPage() => Assert.That(_server.GetGoodInfo(_session, "no-such-good", _earth.Id), Is.Null);

    [Test]
    public void EveryInputAndUse_LinksToAPageThatLinksBack()
    {
        foreach (var recipe in Info.Data.CargoGoods.GetMaterialsList().Where(m => m.IndustryTypeID != null))
        {
            var page = Page(recipe.UniqueID, atEarth: false);
            var own = page.Sources.Single(s => s.Kind == GoodSourceKind.Recipe);
            foreach (var input in own.Inputs)
                Assert.That(Page(input.GoodId, atEarth: false).UsedIn.Select(u => u.GoodId), Does.Contain(recipe.UniqueID), $"{input.GoodId} in {recipe.UniqueID}");
            foreach (var use in page.UsedIn.Where(u => u.GoodId.Length > 0))
                Assert.That(_server.GetGoodInfo(_session, use.GoodId, null), Is.Not.Null, use.GoodId);
        }
    }

    [Test]
    public void Iron_IsMined_AndAMineHereGivesItsRate()
    {
        var iron = Info.Data.CargoGoods.GetMineral("iron");
        var page = Page("iron");
        var crust = page.Sources.Single(s => s.Name == "Crust mining");
        Assert.That(crust.Kind, Is.EqualTo(GoodSourceKind.Mining));
        long rate = _earth.TryGetDataBlob<MiningDB>(out var mining) ? mining.ActualRate(Pulsar4X.Api.DepositLayer.Crust).GetValueOrDefault(iron.ID) : 0;
        Assert.That(crust.PerDay, Is.EqualTo(rate));
        Assert.That(crust.RunsHere, Is.EqualTo(rate > 0));
        Assert.That(page.Sources.Select(s => s.Name), Does.Contain("Mantle mining").And.Contain("Seabed mining").And.Contain("Asteroid mining"));
    }

    [Test]
    public void OnlyItsOwnRigs_HarvestSpice()
    {
        var mines = Page("spice", atEarth: false).Sources.Where(s => s.Kind == GoodSourceKind.Mining).ToList();
        Assert.That(mines.Select(s => s.Facilities), Is.EqualTo(new[] { _game.StartingGameData.GroundComponents["spice-harvester-rig"].Name }));
    }

    [Test]
    public void Water_ListsPumpIceMoistureAndTreatment()
    {
        var water = Page("water").Sources.Where(s => s.Kind == GoodSourceKind.Water).ToList();
        Assert.That(water.Select(s => s.Name), Is.EquivalentTo(new[] { "Pumped water", "Melted ice", "Water from the air", "Treated waste water" }));
        Assert.That(water.Single(s => s.Name == "Treated waste water").Inputs.Single().GoodId, Is.EqualTo(WaterSector.WasteWaterId));
        var moisture = water.Single(s => s.Name == "Water from the air");
        Assert.That(moisture.Locked, Is.True);
        Assert.That(moisture.UnlockedBy, Is.EqualTo("Closed-Loop Life Support 2"));
    }

    [Test]
    public void Oxygen_ComesFromTheAirAndAsAByProduct()
    {
        var sources = Page("oxygen").Sources;
        Assert.That(sources, Has.Some.Matches<GoodSourceView>(s => s.Kind == GoodSourceKind.Air));
        Assert.That(sources, Has.None.Matches<GoodSourceView>(s => s.Kind == GoodSourceKind.Recipe), "it has no recipe of its own");
        var smelting = sources.Single(s => s.Name == "Regolith Smelting");
        Assert.That(smelting.Kind, Is.EqualTo(GoodSourceKind.ByProduct));
        Assert.That(smelting.PerBatch, Is.EqualTo(400));
        Assert.That(smelting.AlsoGives.Select(g => g.GoodId), Is.EquivalentTo(new[] { "iron", "silicon", "aluminium" }));
    }

    [Test]
    public void ALockedRecipe_NamesItsTech_AndAnInputThatIsLockedDoesToo()
    {
        Assert.That(Info.Data.LockedCargoGoods.Contains("carbon-fibre"), Is.True, "locked in this start");
        var page = Page("carbon-fibre");
        Assert.That(page.Locked, Is.True);
        Assert.That(page.UnlockedBy, Does.StartWith("Composite Materials"));
        var recipe = page.Sources.Single(s => s.Kind == GoodSourceKind.Recipe);
        Assert.That(recipe.Locked, Is.True);
        Assert.That(recipe.RunsHere, Is.False);
        Assert.That(recipe.LineId, Is.Empty);

        // Something we can already make that needs it shows it as the locked step.
        var plastic = Info.Data.CargoGoods.GetMaterial("plastic");
        plastic.ResourceCosts["carbon-fibre"] = 1;
        var input = Page("plastic").Sources.Single(s => s.Kind == GoodSourceKind.Recipe).Inputs.Single(i => i.GoodId == "carbon-fibre");
        Assert.That(input.Locked, Is.True);
        Assert.That(input.UnlockedBy, Is.EqualTo(page.UnlockedBy));

        // As a lab does when the tech is done.
        Info.Data.Unlock("carbon-fibre");
        Pulsar4X.Technology.ResearchProcessor.RegisterConstructableDesign(Info, Info.Data.CargoGoods.GetMaterial("carbon-fibre"));
        var open = Page("carbon-fibre");
        Assert.That(open.Locked, Is.False);
        Assert.That(open.Sources.Single(s => s.Kind == GoodSourceKind.Recipe).RunsHere, Is.True);
    }

    [Test]
    public void AnOfferOnTheMarket_IsASource_AndTheBestWhenNothingHereMakesIt()
    {
        // Lithium: no mine of it at Earth, and none of the recipes that give it running.
        Industry.ProductionLines.Clear();
        _earth.RemoveDataBlob<MiningDB>();
        var seller = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<CargoStorageDB>());
        var lithium = Info.Data.CargoGoods.GetMineral("lithium");
        FactionStanceRules.SetGrant(Info, seller.FactionOwnerID, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(_game.Factions[seller.FactionOwnerID].Blob<FactionInfoDB>(), _player.Id, FactionGrants.Trade, true);
        seller.Blob<CargoStorageDB>().AddCargoByUnit(lithium, 5_000);
        MarketBook.SetListing(seller, new MarketListing { CargoId = "lithium", SellQuantity = 1_000, Ask = 0.01m });

        var best = Page("lithium").Sources.Single(s => s.Best);
        Assert.That(best.Kind, Is.EqualTo(GoodSourceKind.Market).Or.EqualTo(GoodSourceKind.Colony));
        var market = Page("lithium").Sources.Single(s => s.Kind == GoodSourceKind.Market);
        Assert.That(market.Where, Does.Contain("sells").And.Contain("cr"));
    }

    [Test]
    public void History_GoesBackAndForward_AndANewPageDropsWhatWasForward()
    {
        var history = new GoodHistory();
        Assert.That(history.Current, Is.Null);
        history.Back();
        history.Forward();
        Assert.That(history.Current, Is.Null);

        history.Go("methalox");
        history.Go("hydrocarbons");
        history.Go("hydrocarbons");
        history.Go("water");
        history.Back();
        Assert.That(history.Current, Is.EqualTo("hydrocarbons"));
        history.Back();
        Assert.That(history.Current, Is.EqualTo("methalox"), "the same page twice is one step");
        Assert.That(history.CanBack, Is.False);
        history.Forward();
        Assert.That(history.Current, Is.EqualTo("hydrocarbons"));

        history.Go("plastic");
        Assert.That(history.CanForward, Is.False, "water is gone");
        history.Back();
        Assert.That(history.Current, Is.EqualTo("hydrocarbons"));
    }

    [Test]
    public void LockedSourcesAndUses_AreHiddenUntilAskedFor_ExceptOnALockedGoodsOwnPage()
    {
        var open = new GoodSourceView(GoodSourceKind.Recipe, "Open");
        var closed = new GoodSourceView(GoodSourceKind.ByProduct, "Closed") { Locked = true, UnlockedBy = "Tech" };
        var page = new GoodInfoView("a", "A", "")
        {
            Sources = new[] { open, closed },
            UsedIn = new[] { new GoodUseView("b", "B", "Recipe", 1) { Locked = true }, new GoodUseView("c", "C", "Recipe", 1) },
        };
        Assert.That(GoodInspectorUi.Sources(page, false), Is.EqualTo(new[] { open }));
        Assert.That(GoodInspectorUi.Uses(page, false).Select(u => u.GoodId), Is.EqualTo(new[] { "c" }));
        Assert.That(GoodInspectorUi.Hidden(page, false), Is.EqualTo(2));
        Assert.That(GoodInspectorUi.Sources(page, true), Has.Count.EqualTo(2));
        Assert.That(GoodInspectorUi.Hidden(page, true), Is.Zero);
        Assert.That(GoodInspectorUi.Sources(page with { Locked = true }, false), Has.Count.EqualTo(2));
        Assert.That(GoodInspectorUi.Summary(closed), Is.EqualTo("needs Tech"));
        Assert.That(GoodInspectorUi.Summary(open with { RunsHere = true, PerDay = 8500, LineId = "l", Where = "Refinery" }), Is.EqualTo("8,500 a day on Refinery"));
        Assert.That(GoodInspectorUi.Summary(open with { RunsHere = true, PerDay = 2.5 }), Is.EqualTo("2.5 a day here"));
    }

    [Test]
    public void AFluidGood_IsStoredInFluidTanks_AndLinksToTheFluidTank()
    {
        var page = Page("waste-water", atEarth: false);
        Assert.That(page.StoredIn, Is.Not.Null);
        Assert.That(page.StoredIn!.CargoTypeId, Is.EqualTo("fluid-storage"));
        Assert.That(page.StoredIn.Name, Is.EqualTo("Fluid Tanks"));
        Assert.That(page.StoredIn.Containers.Select(c => c.GoodId), Does.Contain("fluid-tank"));
        Assert.That(page.StoredIn.Containers.Select(c => c.GoodId), Does.Not.Contain("warehouse-site"));
        Assert.That(page.Container, Is.Null, "waste water is not a container");

        var iron = Page("iron", atEarth: false);
        Assert.That(iron.StoredIn!.CargoTypeId, Is.EqualTo("general-storage"));
        Assert.That(iron.StoredIn.Containers.Select(c => c.GoodId), Does.Contain("warehouse-site").And.Contain("general-cargo-hold"));
        Assert.That(iron.StoredIn.Containers.Select(c => c.GoodId), Does.Not.Contain("fluid-tank"));
    }

    [Test]
    public void AFluidTankTemplate_ListsWhatItHolds_AndEachLinksBack()
    {
        var page = Page("fluid-tank", atEarth: false);
        Assert.That(page.Name, Is.EqualTo("Fluid Tank"));
        Assert.That(page.Container, Is.Not.Null);
        Assert.That(page.Container!.CargoTypeId, Is.EqualTo("fluid-storage"));
        Assert.That(page.Container.Name, Is.EqualTo("Fluid Tanks"));
        var held = page.Container.Holds.Select(h => h.GoodId).ToList();
        Assert.That(held, Does.Contain("waste-water").And.Contain("oxygen"));
        Assert.That(held, Does.Not.Contain("iron"));
        foreach (var item in page.Container.Holds)
        {
            var itemPage = _server.GetGoodInfo(_session, item.GoodId, null);
            Assert.That(itemPage, Is.Not.Null, item.GoodId);
            Assert.That(itemPage!.StoredIn!.CargoTypeId, Is.EqualTo("fluid-storage"), item.GoodId);
        }
        foreach (var container in Page("waste-water", atEarth: false).StoredIn!.Containers)
            Assert.That(_server.GetGoodInfo(_session, container.GoodId, null), Is.Not.Null, container.GoodId);
    }

    [Test]
    public void AStorageDesign_ListsWhatItHolds()
    {
        var designer = new Pulsar4X.Components.ComponentDesigner(Info.Data.ComponentTemplates["warehouse-site"], Info.Data, _player.Blob<Pulsar4X.Factions.FactionTechDB>());
        var design = designer.CreateDesign(_player);
        var page = Page(design.UniqueID, atEarth: false);
        Assert.That(page.Container, Is.Not.Null);
        Assert.That(page.Container!.CargoTypeId, Is.EqualTo("general-storage"));
        Assert.That(page.Container.Holds.Select(h => h.GoodId), Does.Contain("iron").And.Not.Contain("waste-water"));
        Assert.That(page.Container.Holds.Count, Is.GreaterThan(12), "general storage holds many goods");
        Assert.That(Page("iron", atEarth: false).StoredIn!.Containers.Select(c => c.GoodId), Does.Contain(design.UniqueID),
            "the faction's own warehouse design is linked from the goods it holds");
        Assert.That(Page("methalox", atEarth: false).Container, Is.Null);
    }
}

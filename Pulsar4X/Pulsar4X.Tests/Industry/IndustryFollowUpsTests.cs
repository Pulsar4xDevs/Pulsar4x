using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry progression follow-ups (plan §7 "Follow-ups"): repeat-job efficiency, bottleneck text, NPC pricing of oxygen,
/// residue, parts and assayed scrap, the facility parts split with Bootstrap local bulk, and tiered water use.
/// </summary>
[TestFixture]
public class IndustryFollowUpsTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;

    /// <summary>Set by a test that changes the game: the next test then gets a new one. The others share it.</summary>
    bool _changed = true;

    [SetUp]
    public void SetUp()
    {
        if (!_changed)
            return;
        _changed = false;
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity PlayerOn(string body) => Colonies().First(c => c.FactionOwnerID == _player.Id
        && c.Blob<ColonyInfoDB>().PlanetEntity.Blob<Pulsar4X.Names.NameDB>().DefaultName == body);

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].Blob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;

    // ---- repeat-job efficiency (plan v2 item 7) ----

    [Test]
    public void RepeatEfficiency_GrowsPerBatchToItsCap_RetoolsOnAnotherRecipe_AndFadesWhenIdle()
    {
        var line = new IndustryAbilityDB.ProductionLine();
        Assert.That(RepeatEfficiency.Bonus(line), Is.EqualTo(0));
        for (int i = 0; i < 4; i++)
            RepeatEfficiency.BatchDone(line, "stainless-steel");
        Assert.That(RepeatEfficiency.Bonus(line), Is.EqualTo(0.10).Within(1e-9));
        for (int i = 0; i < 20; i++)
            RepeatEfficiency.BatchDone(line, "stainless-steel");
        Assert.That(RepeatEfficiency.Bonus(line), Is.EqualTo(RepeatEfficiency.Cap), "capped at +25 %");

        RepeatEfficiency.Idle(line);
        Assert.That(RepeatEfficiency.Bonus(line), Is.EqualTo(RepeatEfficiency.Cap - RepeatEfficiency.StepPerBatch).Within(1e-9), "an idle day loses a batch");

        RepeatEfficiency.BatchDone(line, "plastic");
        Assert.That(line.RepeatItemId, Is.EqualTo("plastic"));
        Assert.That(RepeatEfficiency.Bonus(line), Is.EqualTo(RepeatEfficiency.StepPerBatch).Within(1e-9), "another recipe retools the line");

        RepeatEfficiency.Idle(line);
        Assert.That(line.RepeatItemId, Is.Null, "with no practice left the line forgets the recipe");
    }

    [Test]
    public void APractisedLine_MakesMoreOfItsRecipeInADay_AndNotOfAnother()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var industry = earth.Blob<IndustryAbilityDB>();
        var refining = CoreRoles.Id(earth, CoreIdKind.IndustryType, CoreIds.Refining);
        var (lineId, line) = industry.ProductionLines.First(kv => kv.Value.IndustryTypeRates.ContainsKey(refining) && string.IsNullOrEmpty(kv.Value.Sector));
        foreach (var other in industry.ProductionLines.Values)
            other.Jobs.Clear();

        long PointsInADay(int practised)
        {
            line.Jobs.Clear();
            line.RepeatItemId = practised > 0 ? "stainless-steel" : null;
            line.RepeatBatches = practised;
            var job = new IndustryJob(info, "stainless-steel");
            job.InitialiseJob(1000, false);
            IndustryTools.AddJob(earth, lineId, job);
            IndustryTools.ConstructStuff(earth);
            return job.NumberCompleted * job.ProductionPointsCost + (job.ProductionPointsCost - job.ProductionPointsLeft);
        }

        long fresh = PointsInADay(0);
        long practised = PointsInADay(RepeatEfficiency.MaxBatches);
        Assert.That(fresh, Is.GreaterThan(0));
        Assert.That(practised / (double)fresh, Is.EqualTo(1 + RepeatEfficiency.Cap).Within(0.05), "+25 % job points on the practised recipe");
        Assert.That(line.RepeatItemId, Is.EqualTo("stainless-steel"), "a day's work keeps the practice");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TheEfficiencyShown_IsWhatTheLineDoesInADay(bool shortOfHands)
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var industry = earth.Blob<IndustryAbilityDB>();
        var refining = CoreRoles.Id(earth, CoreIdKind.IndustryType, CoreIds.Refining);
        var (lineId, line) = industry.ProductionLines.First(kv => kv.Value.IndustryTypeRates.ContainsKey(refining) && string.IsNullOrEmpty(kv.Value.Sector));
        foreach (var other in industry.ProductionLines.Values)
            other.Jobs.Clear();
        if (shortOfHands)
        {
            Workforce.Recalc(earth);
            earth.Blob<ColonyWorkforceDB>().TierStaffing[StaffTier.Industry] = 0.6;
        }

        int tried = 0;
        foreach (var (sector, practised) in new[] { ("", 0), ("", RepeatEfficiency.MaxBatches), (Sectors.Smelting, 0) })
        {
            line.Sector = sector;
            line.RepeatItemId = practised > 0 ? "stainless-steel" : null;
            line.RepeatBatches = practised;
            var items = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(earth, _player.Id).GetView<IndustryView>()!
                .ProductionLines.First(l => l.Id == lineId).Constructibles;
            foreach (var item in items.Where(i => i.IsMaterial && i.IndustryPointsPerUnit > 0))
            {
                double shown = item.LinePointsPerDay * item.Efficiency;
                Assert.That(item.EfficiencyParts.Aggregate(1.0, (t, p) => t * p.Factor), Is.EqualTo(item.Efficiency).Within(1e-9));
                // Only what has its inputs here for a whole day: a wait is not the line's rate.
                double units = shown / item.IndustryPointsPerUnit + 2;
                if (item.Costs.Count == 0 || item.Costs.Any(c => c.Available < c.PerUnit * units))
                    continue;
                line.Jobs.Clear();
                (line.RepeatItemId, line.RepeatBatches, line.PointCredit) = (practised > 0 ? "stainless-steel" : null, practised, 0);
                var job = new IndustryJob(info, item.DesignId);
                job.InitialiseJob(30_000, false);
                line.Jobs.Add(job);
                IndustryTools.ConstructStuff(earth);
                if (job.WaitReason is { Length: > 0 })
                    continue;
                double done = job.NumberCompleted * (double)job.ProductionPointsCost + (job.ProductionPointsCost - job.ProductionPointsLeft);
                TestContext.Out.WriteLine($"{item.Name}: {item.Efficiency:P1} ({string.Join(", ", item.EfficiencyParts.Select(p => $"{p.Name} {p.Factor:0.###}"))}), shown {shown:0.#}, done {done}");
                Assert.That(done, Is.EqualTo(shown).Within(Math.Max(3, shown * 0.02)), item.Name);
                tried++;
            }
        }
        Assert.That(tried, Is.GreaterThan(3));
    }

    // ---- bottleneck text (plan v1 item 6) ----

    /// <summary>Takes a good out of every colony's stock and every market book, so only what a test adds is a source.</summary>
    void NoSourceAnywhere(string cargoId)
    {
        foreach (var colony in Colonies())
        {
            if (colony.TryGetDataBlob<CargoStorageDB>(out var storage) && Info(colony).Data.CargoGoods.GetAny(cargoId) is { } good)
                storage.RemoveCargoByUnit(good, storage.GetUnitsStored(good, false));
            Pulsar4X.Logistics.MarketBook.RemoveListing(colony, cargoId);
        }
    }

    [Test]
    public void Bottleneck_SaysNoSourceAnywhere_WhenNothingHoldsListsOrMakesIt()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        NoSourceAnywhere("nickel");
        var text = Bottlenecks.Text(earth, Good(earth, "nickel"), "Nickel", 500, 0, "");
        Assert.That(text, Is.EqualTo("Short 500 Nickel (have 0). No source anywhere."));
    }

    [Test]
    public void Bottleneck_NamesTheMakingLine_TheNearestSurplus_AndTheCheapestOffer_SideBySide()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var mars = PlayerOn("Mars");
        NoSourceAnywhere("tungsten");
        var tungsten = Good(earth, "tungsten");
        mars.Blob<CargoStorageDB>().AddCargoByUnit(tungsten, 1_200);

        var game = earth.Manager!.Game;
        var markets = Colonies().Where(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<Pulsar4X.Logistics.LogiBaseDB>()
            && FactionStanceRules.CanTrade(game, _player.Id, c.FactionOwnerID)).Take(2).ToList();
        Assert.That(markets, Has.Count.EqualTo(2), "two markets the player may trade with");
        foreach (var (market, ask) in new[] { (markets[0], 4.00m), (markets[1], 2.50m) })
        {
            market.Blob<CargoStorageDB>().AddCargoByUnit(Good(market, "tungsten"), 4_000);
            Assert.That(Pulsar4X.Logistics.MarketBook.SetListing(market, new Pulsar4X.Logistics.MarketListing
                { CargoId = "tungsten", SellQuantity = 4_000, Ask = ask }), Is.True);
        }

        var text = Bottlenecks.Text(earth, tungsten, "Tungsten", 300, 50, "Factory");
        Assert.That(text, Does.StartWith("Short 300 Tungsten (have 50). Make: Factory."));
        Assert.That(text, Does.Contain($"Nearest surplus: {mars.GetName(_player.Id)} has 1,200 spare."));
        Assert.That(text, Does.Contain($"Buy: {markets[1].GetName(_player.Id)} sells 4,000 at 2.50 cr."), "the cheaper of the two asks");
        Assert.That(text, Does.Not.Contain("No source anywhere"));
    }

    [Test]
    public void AStalledJob_CarriesItsBottleneckText_InTheIndustryView()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        NoSourceAnywhere("titanium");
        var industry = earth.Blob<IndustryAbilityDB>();
        var refining = CoreRoles.Id(earth, CoreIdKind.IndustryType, CoreIds.Refining);
        var lineId = industry.ProductionLines.First(kv => kv.Value.IndustryTypeRates.ContainsKey(refining) && string.IsNullOrEmpty(kv.Value.Sector)).Key;
        var job = new IndustryJob(info, "light-structure");
        job.InitialiseJob(1, false);
        IndustryTools.AddJob(earth, lineId, job);
        IndustryTools.ConstructStuff(earth);

        var view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(earth, _player.Id).GetView<Pulsar4X.Api.IndustryView>()!;
        var missing = view.ProductionLines.Single(l => l.Id == lineId).Jobs.Single(j => j.JobId == job.JobID).MissingInputs
            .Single(m => m.ItemId == "titanium");
        Assert.That(missing.Bottleneck, Does.StartWith("Short 20 Titanium (have 0)."));
        Assert.That(missing.Bottleneck, Does.EndWith("No source anywhere."));
    }

    // ---- NPC pricing of oxygen, residue, parts and assayed scrap (plan §6 question 5) ----

    [Test]
    public void OxygenResidueAndTheParts_HaveSensibleSeedPrices()
    {
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        decimal Ask(string id) => Pulsar4X.Energy.EnergyPricing.SeedAsk(_game, info, id);

        Assert.That(Ask("oxygen"), Is.GreaterThan(0));
        Assert.That(Ask("oxygen"), Is.GreaterThan(Ask("water")), "oxygen costs more than the water it can be split from");
        // Each part asks more than the inputs it is made from (its own energy on top), so making parts is never a loss.
        foreach (var part in new[] { "structural-steel", "light-structure", "fluid-system", "power-harness", "electric-motor", "control-unit" })
        {
            var recipe = new ProcessedMaterial(_game.StartingGameData.ProcessedMaterials[part]);
            decimal inputs = recipe.ResourceCosts.Sum(kv => kv.Value * Ask(kv.Key)) / recipe.OutputAmount;
            Assert.That(Ask(part), Is.GreaterThan(inputs * 0.99m), part);
        }
        // Residue is worth its default mix at half the Advanced Recycler's yield, the same as its assayed lot price.
        Assert.That(ScrapRecycling.MarketYieldOf(ScrapRecycling.ResidueId), Is.EqualTo(0.35));
        var residue = Good(earth, ScrapRecycling.ResidueId);
        Assert.That((double)Ask(ScrapRecycling.ResidueId), Is.EqualTo((double)ScrapRecycling.LotPrice(_game, info, residue, null)).Within(0.05));
    }

    /// <summary>An NPC colony on Earth with a logistics office the player may trade with on the same body.</summary>
    Entity EarthBloc()
        => Colonies().First(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<Pulsar4X.Logistics.LogiBaseDB>()
            && Pulsar4X.Logistics.SameBody.Is(c, PlayerOn("Earth")) && FactionStanceRules.CanTrade(_game, _player.Id, c.FactionOwnerID));

    [Test]
    public void BuyingARichScrapLot_FromAnNpc_CostsAtLeastItsMeltValue_SoItCannotBeArbitraged()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var bloc = EarthBloc();
        var scrap = Good(bloc, ScrapRecycling.ScrapId);
        var rich = new Dictionary<string, double> { ["titanium"] = 0.7, ["copper"] = 0.3 };
        var blocStore = bloc.Blob<CargoStorageDB>();
        blocStore.RemoveCargoByUnit(scrap, blocStore.GetUnitsStored(scrap, false));
        Blends.Add(blocStore, scrap, 1_000, rich);
        Assert.That(Pulsar4X.Logistics.MarketBook.SetListing(bloc, new Pulsar4X.Logistics.MarketListing
            { CargoId = ScrapRecycling.ScrapId, SellQuantity = 1_000, Ask = 1.00m }), Is.True, "listed at the default mix's kind of price");

        var money = Info(earth).Money;
        decimal before = money.GetCurrentFunds();
        Assert.That(Pulsar4X.Logistics.ShipmentBook.TrySealMarket(earth, bloc, false, new[] { (scrap, 100L) }, 0m, out _, out var reason), Is.True, reason);
        decimal paidPerUnit = (before - money.GetCurrentFunds()) / 100m;

        // What the player gets back melting it at a Recycler, priced the same way.
        decimal melt = ScrapRecycling.MeltPrice(_game, Info(earth), rich, ScrapRecycling.MarketYield) * scrap.MassPerUnit;
        Assert.That(paidPerUnit, Is.GreaterThanOrEqualTo(Math.Round(melt, 2) - 0.01m), "a rich lot sells at its assay, not its listing");
        Assert.That(paidPerUnit, Is.GreaterThan(1.00m));
    }

    [Test]
    public void SellingPoorScrap_ToAnNpcBid_PaysOnlyTheBidShareOfItsOwnMeltValue()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var bloc = EarthBloc();
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        var poor = new Dictionary<string, double> { ["iron"] = 1.0 };
        var store = earth.Blob<CargoStorageDB>();
        store.RemoveCargoByUnit(scrap, store.GetUnitsStored(scrap, false));
        Blends.Add(store, scrap, 1_000, poor);
        Assert.That(Pulsar4X.Logistics.MarketBook.SetListing(bloc, new Pulsar4X.Logistics.MarketListing
            { CargoId = ScrapRecycling.ScrapId, BuyQuantity = 1_000, Bid = 50m }), Is.True);

        var money = Info(earth).Money;
        decimal before = money.GetCurrentFunds();
        Assert.That(Pulsar4X.Logistics.ShipmentBook.TrySealMarket(bloc, earth, true, new[] { (scrap, 100L) }, 0m, out _, out var reason), Is.True, reason);
        decimal paidPerUnit = (money.GetCurrentFunds() - before) / 100m;

        decimal melt = ScrapRecycling.MeltPrice(_game, Info(bloc), poor, ScrapRecycling.MarketYield) * scrap.MassPerUnit;
        decimal cap = Math.Round(melt * (decimal)Pulsar4X.Energy.EnergyPricing.BidShare(_game), 2);
        Assert.That(paidPerUnit, Is.GreaterThan(0));
        Assert.That(paidPerUnit, Is.LessThanOrEqualTo(cap + 0.01m), "an iron-only lot is not paid the rich bid");
    }

    [Test]
    public void AColonySeedAsk_ForScrap_IsItsOwnPilesMeltValue()
    {
        _changed = true;
        var earth = PlayerOn("Earth");
        var info = Info(earth);
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        var store = earth.Blob<CargoStorageDB>();
        store.RemoveCargoByUnit(scrap, store.GetUnitsStored(scrap, false));
        Blends.Add(store, scrap, 1_000, new Dictionary<string, double> { ["copper"] = 1.0 });
        decimal copperPile = ScrapRecycling.SeedAsk(earth, info, ScrapRecycling.ScrapId);
        Assert.That(copperPile, Is.GreaterThan(Pulsar4X.Energy.EnergyPricing.SeedAsk(_game, info, ScrapRecycling.ScrapId)),
            "a copper pile asks more than the default iron-heavy mix");
        Assert.That(ScrapRecycling.SeedAsk(earth, info, "iron"), Is.EqualTo(Pulsar4X.Energy.EnergyPricing.SeedAsk(_game, info, "iron")));
    }

    // ---- facility parts split and Bootstrap local bulk (plan §4.5) ----

    static readonly string[] Parts = { "structural-steel", "light-structure", "fluid-system", "electric-motor", "power-harness", "control-unit" };
    static readonly string[] SiteBuilt =
    {
        "dedicated-mine", "research-lab", "refinery-site", "factory-site", "shipyard", "local-construction-site",
        "farm-site", "water-works-site", "infrastructure-site", "warehouse-site", "spaceport", "admin-complex", "naval-academy",
        "crust-survey-station", "smelter-foundry", "chemical-plant", "electronics-fab",
    };
    static readonly string[] Prefabs =
    {
        "automine", "refinery", "factory", "admin-complex-prefab", "planetary-spaceport-crate", "local-construction", "farm", "water-works",
        "ice-harvester", "waste-water-treatment", "recycler", "atmosphere-processor", "warehouse-facility",
    };

    [Test]
    public void SiteBuiltFacilities_AreMostlyLocalBulk_AndTheRestParts()
    {
        var info = Info(PlayerOn("Earth"));
        var found = new HashSet<string>();
        foreach (var design in info.ComponentDesigns.Values.Where(d => SiteBuilt.Contains(d.TemplateID)))
        {
            found.Add(design.TemplateID);
            var costs = design.ResourceCosts;
            double total = costs.Values.Sum();
            double bulk = costs.GetValueOrDefault("structural-steel") + costs.GetValueOrDefault("space-crete");
            Assert.That(bulk / total, Is.InRange(0.58, 0.92), design.UniqueID);
            Assert.That(costs.Keys.Except(new[] { "space-crete" }), Is.SubsetOf(Parts), design.UniqueID);
        }
        Assert.That(found, Has.Count.GreaterThanOrEqualTo(12), "the start holds most of the site-built designs");
        Assert.That(info.ComponentDesigns["default-design-farm-site"].ResourceCosts.ContainsKey("fluid-system"), "a farm has pumps");
        Assert.That(info.ComponentDesigns["default-design-water-works-site"].ResourceCosts.ContainsKey("fluid-system"));
        Assert.That(info.ComponentDesigns["default-design-refinery-site"].ResourceCosts.ContainsKey("fluid-system"));
    }

    [Test]
    public void PrefabFacilities_AreBuiltFromPartsOnly()
    {
        var info = Info(PlayerOn("Earth"));
        var found = new HashSet<string>();
        foreach (var design in info.ComponentDesigns.Values.Where(d => Prefabs.Contains(d.TemplateID)))
        {
            found.Add(design.TemplateID);
            // The Prefab Construction Office keeps the silicon of its optional solar panels.
            var keys = design.ResourceCosts.Keys.Where(k => k != "silicon");
            Assert.That(keys, Is.SubsetOf(Parts), design.UniqueID);
            Assert.That(design.ResourceCosts.ContainsKey("light-structure"), design.UniqueID);
        }
        Assert.That(found, Has.Count.GreaterThanOrEqualTo(8));
        foreach (var id in new[] { "default-design-refinery", "default-design-farm-small", "default-design-water-works" })
            Assert.That(info.ComponentDesigns[id].ResourceCosts.ContainsKey("fluid-system"), id);
    }

    [Test]
    public void Bootstrap_HaulsTheParts_AndLeavesSteelAndConcreteToTheDestination()
    {
        var info = Info(PlayerOn("Earth"));
        var lines = new[]
        {
            new GameEngine.Engine.Orders.BootstrapCrateLine { DesignId = "default-design-farm-site", Count = 2 },
            new GameEngine.Engine.Orders.BootstrapCrateLine { DesignId = "default-design-refinery-site", Count = 1 },
        };
        var haul = Pulsar4X.Logistics.BootstrapResources.Derive(info, lines);
        Assert.That(haul.Keys, Does.Not.Contain("structural-steel").And.Not.Contain("space-crete"));
        Assert.That(haul.Keys, Is.SubsetOf(Parts));
        long farmPumps = info.ComponentDesigns["default-design-farm-site"].ResourceCosts["fluid-system"];
        long refineryPumps = info.ComponentDesigns["default-design-refinery-site"].ResourceCosts["fluid-system"];
        Assert.That(haul["fluid-system"], Is.EqualTo(2 * farmPumps + refineryPumps));
        Assert.That(Pulsar4X.Api.BootstrapSiteBuildList.IsLocalBulk("structural-steel") && Pulsar4X.Api.BootstrapSiteBuildList.IsLocalBulk("space-crete"));
    }

    [Test]
    public void TheStartingColonies_HoldPartsToBuildWith_AndEarthCanMakeEveryPart()
    {
        var earth = PlayerOn("Earth");
        var storage = earth.Blob<CargoStorageDB>();
        foreach (var part in Parts)
            Assert.That(storage.GetUnitsStored(Good(earth, part), false), Is.GreaterThan(0), part);

        // Earth has a refinery and a factory line for every part, and every raw input in stock.
        var info = Info(earth);
        var industry = earth.Blob<IndustryAbilityDB>();
        foreach (var part in Parts)
        {
            var design = info.IndustryDesigns[part];
            Assert.That(IndustryTools.FastestLineId(industry, design.IndustryTypeID), Is.Not.Null, part);
            foreach (var input in design.ResourceCosts.Keys.Where(k => !Parts.Contains(k)))
                Assert.That(storage.GetUnitsStored(Good(earth, input), false) > 0 || info.IndustryDesigns.ContainsKey(input),
                    $"{part} needs {input}: in stock or made here");
        }

        // Every NPC colony with a construction site starts with parts too.
        foreach (var colony in Colonies().Where(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<LocalConstructionDB>()))
        {
            var store = colony.Blob<CargoStorageDB>();
            Assert.That(store.GetUnitsStored(Good(colony, "structural-steel"), false) + store.GetUnitsStored(Good(colony, "light-structure"), false),
                Is.GreaterThan(0), colony.GetName(colony.FactionOwnerID));
        }
    }

    [Test]
    public void RepeatPractice_IsSaved_WithTheLine()
    {
        var line = new IndustryAbilityDB.ProductionLine { RepeatItemId = "plastic", RepeatBatches = 7 };
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(line);
        var back = Newtonsoft.Json.JsonConvert.DeserializeObject<IndustryAbilityDB.ProductionLine>(json)!;
        Assert.That(back.RepeatItemId, Is.EqualTo("plastic"));
        Assert.That(back.RepeatBatches, Is.EqualTo(7));
    }
}

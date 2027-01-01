using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry progression polish (plan §7): true specialist speed, launch fuel for orbital facilities, the one-click input line,
/// power plants and tanks on parts, NPC specialists and orbital facilities, and assayed scrap for an NPC buyer.
/// </summary>
[TestFixture]
[NonParallelizable]
public class IndustryPolishTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    static readonly string[] Parts =
    {
        "structural-steel", "light-structure", "fluid-system", "electric-motor", "power-harness", "control-unit",
        "pressure-vessel", "precision-assembly",
    };

    Game _game = null!;
    Entity _player = null!;

    [SetUp]
    public void SetUp()
    {
        (_game, _player) = Quickstart(WarpTechStart);
    }

    static (Game Game, Entity Player) Quickstart(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var system = catalog.Systems.First(s => s.Id == "system-sol");
        var result = GameLifecycle.CreateGameCore(store, scenario == WarpTechStart ? GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678)
            : new NewGameRequest(paths, "United Earth Corp", "UEC", catalog.Species.First().Id, "colony-earth", system.Id, "planet-earth",
                new List<string> { system.Id }, 1, 12345678, 100_000_000, false, "", ""));
        Assert.That(result, Is.Not.Null);
        result!.Value.game.Settings.EnforceSingleThread = true;
        return (result.Value.game, result.Value.faction);
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity Earth() => Colonies().First(c => c.FactionOwnerID == _player.Id
        && c.Blob<ColonyInfoDB>().PlanetEntity.Blob<NameDB>().DefaultName == "Earth");
    Entity FactionNamed(string name) => _game.Factions.Values.Single(f => f.Blob<NameDB>().DefaultName == name);
    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].Blob<FactionInfoDB>();
    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;

    static ComponentDesign Design(Entity faction, string designId)
    {
        var info = faction.Blob<FactionInfoDB>();
        if (info.ComponentDesigns.TryGetValue(designId, out var have))
            return have;
        var blueprint = faction.Manager!.Game.StartingGameData.ComponentDesigns[designId];
        info.Data.Unlock(blueprint.TemplateId);
        return ComponentDesignFromJson.Create(faction, info.Data, blueprint);
    }

    static void Set(Entity colony, string id, long units)
    {
        var storage = colony.Blob<CargoStorageDB>();
        var good = Good(colony, id);
        storage.RemoveCargoByUnit(good, storage.GetUnitsStored(good, false));
        if (units > 0)
            Assert.That(storage.AddCargoByUnit(good, units), Is.EqualTo(units), $"room for {id}");
    }

    static long Stock(Entity colony, string id) => colony.Blob<CargoStorageDB>().GetUnitsStored(Good(colony, id), false);

    void SetAutomation(int tier)
    {
        var data = _player.Blob<FactionInfoDB>().Data;
        data.Unlock(ColonyAutomation.TechId);
        while (data.Techs[ColonyAutomation.TechId].Level < tier)
            data.IncrementTechLevel(ColonyAutomation.TechId);
    }

    /// <summary>A precision works and one plain factory at the same nominal rate, and nothing else that manufactures.</summary>
    (string WorksId, string PlainId) WorksBesideAFactory(Entity earth, int rate)
    {
        earth.AddComponent(Design(_player, "default-design-precision-works"));
        var industry = earth.Blob<IndustryAbilityDB>();
        foreach (var l in industry.ProductionLines.Values)
            l.Jobs.Clear();
        var worksId = industry.ProductionLines.Single(kv => kv.Value.Sector == Sectors.Precision).Key;
        foreach (var other in industry.ProductionLines.Where(kv => kv.Key != worksId && kv.Value.IndustryTypeRates.ContainsKey("manufacturing")).Skip(1).ToList())
            industry.ProductionLines.Remove(other.Key);
        var plainId = industry.ProductionLines.Single(kv => kv.Key != worksId && kv.Value.IndustryTypeRates.ContainsKey("manufacturing")).Key;
        industry.ProductionLines[worksId].IndustryTypeRates["manufacturing"] = rate;
        industry.ProductionLines[plainId].IndustryTypeRates["manufacturing"] = rate;
        return (worksId, plainId);
    }

    [Test]
    public void ASpecialist_IsOnePointFiveTimesAsFast_HoweverSmallTheBatch()
    {
        var earth = Earth();
        var info = Info(earth);
        var (worksId, plainId) = WorksBesideAFactory(earth, 101);
        var industry = earth.Blob<IndustryAbilityDB>();
        Set(earth, "stainless-steel", 1_000_000);
        Set(earth, "titanium", 1_000_000);

        // 20 points a batch, a batch size 1.5 does not divide: rounding each batch up used to cost the works a twentieth.
        long PointsInTenDays(string lineId)
        {
            var line = industry.ProductionLines[lineId];
            var job = new IndustryJob(info, "pressure-vessel");
            job.InitialiseJob(2000, false);
            IndustryTools.AddJob(earth, lineId, job);
            for (int day = 0; day < 10; day++)
            {
                line.RepeatItemId = null; // no practice, only the sector's rate
                line.RepeatBatches = 0;
                foreach (var l in industry.ProductionLines.Values)
                    if (l != line)
                        l.Jobs.Clear();
                IndustryTools.ConstructStuff(earth);
            }
            line.Jobs.Clear();
            return job.NumberCompleted * job.ProductionPointsCost + (job.ProductionPointsCost - job.ProductionPointsLeft);
        }

        double plain = PointsInTenDays(plainId), works = PointsInTenDays(worksId);
        TestContext.Out.WriteLine($"plain {plain}, works {works}, ratio {works / plain}");
        Assert.That(plain, Is.GreaterThan(500));
        Assert.That(works / plain, Is.EqualTo(1.5).Within(0.01));
    }

    [Test]
    public void TheOneClickInputButton_PicksTheLineTheAutomationTierWould()
    {
        var earth = Earth();
        var info = Info(earth);
        var (worksId, plainId) = WorksBesideAFactory(earth, 100);
        var industry = earth.Blob<IndustryAbilityDB>();
        industry.ProductionLines[plainId].IndustryTypeRates["manufacturing"] = 120; // nominally the fastest
        Set(earth, "pressure-vessel", 0);
        var needsVessels = info.ComponentDesigns.Values.First(d => d.ResourceCosts.ContainsKey("pressure-vessel")
            && industry.ProductionLines.Values.Any(l => l.IndustryTypeRates.ContainsKey(d.IndustryTypeID)));
        var job = new IndustryJob(info, needsVessels.UniqueID);
        job.InitialiseJob(1, false);
        var host = industry.ProductionLines.First(kv => kv.Value.IndustryTypeRates.ContainsKey(needsVessels.IndustryTypeID)).Key;
        IndustryTools.AddJob(earth, host, job);

        string ButtonLine()
        {
            var view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(earth, _player.Id).GetView<IndustryView>()!;
            return view.ProductionLines.SelectMany(l => l.Jobs).SelectMany(j => j.MissingInputs)
                .First(m => m.ItemId == "pressure-vessel").LineId;
        }

        SetAutomation(3);
        IndustrySeat.Unseat(earth, earth.StarSysDateTime);
        foreach (var seat in earth.Blob<AdminSpaceDB>().CommanderSeats)
            seat.CommanderID = -1;
        Assert.That(ColonyAutomation.RunsIndustry(earth), Is.False);
        Assert.That(ButtonLine(), Is.EqualTo(plainId), "with nobody running the industry it is the plain fastest line");

        var chair = earth.Blob<AdminSpaceDB>().CommanderSeats.First(s => s.SeatType >= AdminLevel.Colony);
        chair.CommanderID = CommanderFactory.Create(earth.Manager!, _player.Id,
            new CommanderDB { Name = "Test Administrator", Type = CommanderTypes.Civilian }).Id;
        Assert.That(ButtonLine(), Is.EqualTo(worksId), "the administrator's tier sends it to the works");
    }

    [Test]
    public void AnOrbitalFacility_BurnsLaunchFuelForItsMass_AndWaitsWithoutIt()
    {
        var earth = Earth();
        var design = Design(_player, "default-design-zero-g-module");
        var (fuelId, kg) = OrbitalAtb.LiftFuel(design, earth);
        Assert.That(kg / design.MassPerUnit, Is.InRange(5, 30), "kg of launch fuel a kg to orbit from Earth");
        Assert.That(OrbitalAtb.LiftFuel(Design(_player, "default-design-warehouse"), earth).Kg, Is.EqualTo(0), "nothing for a ground facility");

        _player.Blob<FactionInfoDB>().Data.Unlock("carbon-fibre");
        foreach (var (id, units) in design.ResourceCosts)
            Set(earth, id, units * 2);
        var site = earth.Blob<LocalConstructionDB>();
        site.BuildQueue.Clear();
        var job = new LocalConstructionJob(design);
        site.BuildQueue.Enqueue(job);
        int Modules() => earth.Blob<IndustryAbilityDB>().ProductionLines.Values.Count(l => l.Orbital);

        Set(earth, fuelId, 0);
        new LocalConstructionProcessor().ProcessEntity(earth, 86400);
        Assert.That(job.PointsAccumulated, Is.EqualTo(0));
        Assert.That(OrbitalAtb.LiftWait(job, earth), Does.StartWith("Not enough"));

        long start = (long)Math.Ceiling(kg) * 2;
        Set(earth, fuelId, start);
        for (int day = 0; day < 400 && Modules() == 0; day++)
            new LocalConstructionProcessor().ProcessEntity(earth, 86400);
        Assert.That(Modules(), Is.EqualTo(1));
        Assert.That(start - Stock(earth, fuelId), Is.EqualTo(kg).Within(kg * 0.02 + 1), "the lift burned the fuel for the module's mass");
    }

    [Test]
    public void PowerPlantsTanksAndPrefabInfrastructure_AreMadeFromParts()
    {
        var core = new[] { "silicon", "lithium", "graphite" }; // cells and their electrodes stay raw
        foreach (var id in new[] { "default-design-fission-plant-75", "default-design-thermal-plant-75", "default-design-grid-battery-50t",
                     "default-design-solar-farm", "default-design-fuel-farm-5000k", "default-design-fluid-tank", "default-design-fuel-tank-1000",
                     "default-design-infrastructure", "default-design-infrastructure-luna" })
        {
            if (!_game.StartingGameData.ComponentDesigns.ContainsKey(id))
                continue;
            var design = Design(_player, id);
            TestContext.Out.WriteLine($"{id} {design.MassPerUnit:N0} kg: {string.Join(", ", design.ResourceCosts.Select(kv => $"{kv.Key} {kv.Value:N0}"))}");
            Assert.That(design.ResourceCosts.Keys, Is.SubsetOf(Parts.Concat(core).Concat(new[] { "iron", "space-crete" })), id);
            Assert.That(design.ResourceCosts.Keys.Intersect(Parts), Is.Not.Empty, id);
            Assert.That(design.ResourceCosts.Sum(kv => kv.Value), Is.LessThanOrEqualTo(design.MassPerUnit * 1.02 + 5), $"{id} never takes more than its mass");
        }
    }

    // ---- NPCs ----

    FactionAiContext Context(Entity faction)
    {
        FactionAi.Tick(_game, _game.TimePulse.GameGlobalDateTime); // gives the faction its brain
        return FactionAi.RunPass(_game, faction, _game.TimePulse.GameGlobalDateTime)!;
    }

    [Test]
    public void AnNpc_PlansTheSpecialistOfTheSectorItsLinesAreBusyWith()
    {
        var faction = FactionNamed("Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var colony = info.Colonies.Single(c => c.IsValid);
        var smelter = Design(faction, "default-design-smelter-foundry");
        var industry = colony.Blob<IndustryAbilityDB>();
        foreach (var line in industry.ProductionLines.Values)
            line.Jobs.Clear();
        industry.OutputThisMonth.Clear();
        industry.OutputLastMonth.Clear();
        Assert.That(SpecialistPlan.Specialised(info, colony), Is.Empty, "no work, no specialist");

        var refining = industry.ProductionLines.First(kv => kv.Value.IndustryTypeRates.ContainsKey("refining") && kv.Value.Sector == null);
        while (SpecialistPlan.SectorDays(info, industry, colony.StarSysDateTime).GetValueOrDefault(Sectors.Smelting) < SpecialistPlan.WorkDays)
        {
            var job = new IndustryJob(info, "stainless-steel");
            job.InitialiseJob(ushort.MaxValue, false);
            refining.Value.Jobs.Add(job);
        }
        Assert.That(SpecialistPlan.Specialised(info, colony).Select(p => p.Design), Is.EqualTo(new[] { smelter }));

        colony.AddComponent(smelter);
        Assert.That(SpecialistPlan.Specialised(info, colony), Is.Empty, "one a sector");
        var steel = new IndustryJob(info, "stainless-steel");
        steel.InitialiseJob(10, false);
        Assert.That(industry.ProductionLines[ColonyAutomation.LineFor(industry, steel)!].Sector, Is.EqualTo(Sectors.Smelting), "and its jobs go there");
    }

    [Test]
    public void AnNpc_CountsAndWorksTheZeroGLinesOfItsStations()
    {
        var faction = FactionNamed("Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var colony = info.Colonies.Single(c => c.IsValid);
        var module = Design(faction, "default-design-zero-g-module");
        if (!colony.HasDataBlob<LaunchComplexDB>())
            colony.AddComponent(Design(faction, "default-design-spaceport"));
        void Know(string id)
        {
            info.Data.Unlock(id);
            Pulsar4X.Technology.ResearchProcessor.RegisterConstructableDesign(info, info.Data.CargoGoods.GetMaterial(id));
        }
        Know("zero-g-crystal");

        var fab = Design(faction, "default-design-electronics-fab");
        ComponentDesign Part(string templateId, params (string Key, double Value)[] properties)
        {
            info.Data.Unlock(templateId);
            return ComponentDesignFromJson.Create(faction, info.Data, new Pulsar4X.Blueprints.ComponentDesignBlueprint
            {
                UniqueID = "npc-station-" + templateId, Name = templateId, TemplateId = templateId,
                Properties = properties.Select(p => new Pulsar4X.Blueprints.ComponentDesignBlueprint.Property
                    { Key = p.Key, Value = new Newtonsoft.Json.Linq.JValue(p.Value) }).ToList(),
            });
        }
        var parts = new[] { (fab, 1), (Part("ship-command", ("Flag Deck", 0)), 1), (Part("crew-quarters", ("Berths", 100)), 2),
            (Part("steam-turbine-reactor", ("Mass", 72_000)), 1), (Part("battery-bank", ("Mass", 2000)), 1), (Part("general-cargo-hold", ("Storage Volume", 5000)), 1) };
        info.Data.Unlock("stainless-steel-armor");
        var saved = new Pulsar4X.Engine.Api.CommandTranslator(_game).Translate(faction, faction, new SaveShipDesignCommand(faction.Id, null, "Fab Station",
            parts.Select(p => new ShipComponentCount(p.Item1.UniqueID, p.Item2)).ToList(), "stainless-steel-armor", 1, false) { Station = true });
        Assert.That(saved.Accepted, saved.RejectionReason);

        var ctx = Context(faction);
        Assert.That(SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design), Does.Contain(module), "nothing of ours makes the crystal");

        var planet = colony.Blob<ColonyInfoDB>().PlanetEntity;
        var station = ShipFactory.CreateShip(info.ShipDesigns.Values.Single(d => d.Name == "Fab Station"), faction,
            new Pulsar4X.Orbital.Vector3(OrbitMath.LowOrbitRadius(planet), 0, 0), planet, "Fab Station");
        ctx = Context(faction);
        Assert.That(SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design), Does.Not.Contain(module), "the station's fab makes it");
        Know("zero-g-alloy");
        Assert.That(SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design), Does.Contain(module), "but a fab does not smelt");

        Assert.That(SpecialistPlan.StationWork(ctx), Is.Empty, "an empty hold gives it nothing to do");
        Set(station, "silicon", 500);
        Set(station, "rare-earth-elements", 15);
        Set(station, "copper", 500);
        Set(station, "aluminium", 500);
        Set(station, "power-harness", 500);
        Set(station, "electronics", 500);
        var (at, lineId, recipe, batches) = SpecialistPlan.StationWork(ctx).Single();
        Assert.That((at, recipe.UniqueID, batches), Is.EqualTo((station, "zero-g-crystal", 3)), "what only it can make first, as far as the rare earths go");

        ctx.SurviveActive = false;
        ctx.CommandsLeft = 50;
        ctx.Situation.RunwayWithoutLabs = FactionSituation.NoRunwayLimit;
        new EconomyPlanner().Plan(ctx);
        var line = station.Blob<IndustryAbilityDB>().ProductionLines[lineId];
        Assert.That(line.Jobs.Single().ItemGuid, Is.EqualTo("zero-g-crystal"));
        Assert.That(SpecialistPlan.StationWork(ctx), Is.Empty, "a line with a job is left to it");
        line.Jobs.Clear();
        Set(station, "rare-earth-elements", 0);
        Assert.That(SpecialistPlan.StationWork(ctx).Single().Recipe.UniqueID, Is.EqualTo("control-unit"), "then what gains from orbit");

        // Stations, slice 3: what its surface link can bring up counts too, half of the colony's stock.
        Set(station, "silicon", 0);
        Set(station, "power-harness", 0);
        Set(station, "electronics", 0);
        Set(station, "copper", 0);
        Set(station, "aluminium", 0);
        Set(colony, "silicon", 5000);
        Set(colony, "rare-earth-elements", 30);
        Set(colony, SpaceportFuel.FuelIdOf(colony), 0);
        Assert.That(SpecialistPlan.StationWork(ctx), Is.Empty, "nothing goes up without launch fuel");
        Set(colony, SpaceportFuel.FuelIdOf(colony), 5_000_000);
        Assert.That(SpecialistPlan.StationWork(ctx).Single().Recipe.UniqueID, Is.EqualTo("zero-g-crystal"));
        station.Blob<SurfaceLinkDB>().Enabled = false;
        Assert.That(SpecialistPlan.StationWork(ctx), Is.Empty);
    }

    [Test]
    public void AnNpcWithASpaceport_PlansItsOrbitalFacilities_AndCountsTheirLaunchFuel()
    {
        var faction = FactionNamed("Americas Compact");
        var info = faction.Blob<FactionInfoDB>();
        var colony = info.Colonies.Single(c => c.IsValid);
        var module = Design(faction, "default-design-zero-g-module");
        var dock = Design(faction, "default-design-orbital-drydock");
        if (!colony.HasDataBlob<LaunchComplexDB>())
            colony.AddComponent(Design(faction, "default-design-spaceport"));
        var ctx = Context(faction);
        Assert.That(ctx.Situation.Labs, Is.Not.Empty);

        var planned = SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design).ToList();
        Assert.That(planned, Does.Contain(module));
        Assert.That(planned, Does.Not.Contain(dock), "it holds no hull");

        var (fuelId, kg) = OrbitalAtb.LiftFuel(module, colony);
        Assert.That(FactionAiTools.BuildNeeds(info, colony, module).Single(kv => kv.Key == fuelId).Value, Is.GreaterThanOrEqualTo((long)kg));

        var hull = _player.Blob<FactionInfoDB>().ShipDesigns.Values.OrderBy(s => s.MassPerUnit).First();
        info.ShipDesigns[hull.UniqueID] = hull;
        Assert.That(SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design), Does.Not.Contain(dock), "with no ground yard it builds no hulls at all");
        Design(faction, "default-design-shipyard");
        Assert.That(SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design), Does.Not.Contain(dock), $"a {hull.MassPerUnit:N0} kg hull fits a ground slip");
        typeof(ShipDesign).GetProperty(nameof(ShipDesign.MassPerUnit))!.SetValue(hull, 300_000L);
        Assert.That(SpecialistPlan.Orbital(ctx, colony).Select(p => p.Design), Does.Contain(dock), "a 300 t hull needs the drydock");

        colony.AddComponent(module);
        colony.AddComponent(dock);
        Assert.That(SpecialistPlan.Orbital(ctx, colony), Is.Empty, "one of each");
    }

    [Test]
    public void AnNpc_LeavesADearScrapLotAlone_AndBuysAFairOne()
    {
        var earth = Earth();
        var bloc = Colonies().First(c => c.FactionOwnerID != _player.Id && c.HasDataBlob<LogiBaseDB>()
            && SameBody.Is(c, earth) && FactionStanceRules.CanTrade(_game, _player.Id, c.FactionOwnerID));
        MarketSeat.Unseat(earth, earth.StarSysDateTime);
        Assert.That(MarketSeat.ManagesMarket(earth), Is.False, "nobody at our market assays the lot for the buyer");
        var scrap = Good(earth, ScrapRecycling.ScrapId);
        var store = earth.Blob<CargoStorageDB>();
        store.RemoveCargoByUnit(scrap, store.GetUnitsStored(scrap, false));
        var iron = new Dictionary<string, double> { ["iron"] = 1.0 };
        Blends.Add(store, scrap, 1_000, iron);
        decimal worth = Math.Round(ScrapRecycling.LotPrice(_game, Info(bloc), scrap, iron), 2, MidpointRounding.AwayFromZero);

        bool Buy(decimal ask)
        {
            Assert.That(MarketBook.SetListing(earth, new MarketListing { CargoId = ScrapRecycling.ScrapId, SellQuantity = 1_000, Ask = ask }), Is.True);
            return ShipmentBook.TrySealMarket(bloc, earth, false, new[] { (scrap, 100L) }, 0m, out _, out _);
        }
        Assert.That(Buy(worth + 1m), Is.False, "asks more than it melts for");
        Assert.That(Buy(worth), Is.True, "a fair ask is met");
    }

    // ---- starting stock ----

    [TestCase(WarpTechStart)]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void EveryCompanyKit_HoldsEveryPart_AndCanFeedAndWaterItsPeople(string scenario)
    {
        var data = GameSetup.NewFromScenario("Data", scenario, 12345).Game.StartingGameData;
        Assert.That(data.NpcCompanyKits, Is.Not.Empty);
        foreach (var kit in data.NpcCompanyKits.Values)
        {
            long Of(string id) => kit.Cargo.Where(c => c.Id == id).Sum(c => c.Amount);
            foreach (var part in Parts)
                Assert.That(Of(part), Is.GreaterThan(0), $"{kit.UniqueID} {part}");
            Assert.That(Of("food") / (FactionSpawner.SeedPeople * ColonyNeeds.FoodPerPersonPerDay), Is.GreaterThanOrEqualTo(90), kit.UniqueID);
            Assert.That(Of("water") / (FactionSpawner.SeedPeople * ColonyNeeds.WaterPerPersonPerDay), Is.GreaterThanOrEqualTo(40), kit.UniqueID);
            foreach (var installation in kit.Installations)
                Assert.That(data.ComponentDesigns, Does.ContainKey(installation.Id), kit.UniqueID);
        }
    }

    [TestCase(WarpTechStart)]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    public void LunaConcord_OffersItsMethaloxAtTheStart_AheadOfItsParts(string scenario)
    {
        var game = GameSetup.NewFromScenario("Data", scenario, 12345).Game;
        var luna = game.Factions.Values.Single(f => f.Blob<NameDB>().DefaultName == "Luna Concord")
            .Blob<FactionInfoDB>().Colonies.Single(c => c.IsValid);
        Assert.That(luna.Blob<LogiBaseDB>().Listings.Keys, Does.Contain("methalox"));
    }

    [Test]
    public void ACharteredCompany_KeepsItsPeopleFedAndWatered()
    {
        var sponsor = FactionNamed("Americas Compact").Blob<FactionInfoDB>().Colonies.Single(c => c.IsValid);
        var company = FactionSpawner.TrySpawn(_game, (StarSystem)sponsor.Manager!, "iron", sponsor, _game.TimePulse.GameGlobalDateTime);
        Assert.That(company, Is.Not.Null);
        Supplied(company!, 0);
        // Founding posts the first market listings before the kit's reserve rules exist; they must not offer the starter stores.
        foreach (var id in new[] { ColonyNeeds.FoodId, ColonyNeeds.WaterId })
            if (Pulsar4X.Logistics.MarketBook.TryGet(company!, id, out var listing))
                Assert.That(listing.SellQuantity, Is.EqualTo(0), $"{id} offered for sale at founding");
        Step(_game, 30, company!);
    }

    [TestCase("Pulsar4x.Scenario.ExpanseFlashpoint", 15)]
    [TestCase("Pulsar4x.Scenario.OrbitalStrikeQA", 15)]
    [TestCase("Pulsar4x.Scenario.Testing", 15)]
    public void ATestScenario_StartsWithNoColonyRunningShort(string scenario, int days)
    {
        // The Testing scenario has no start of its own: it adds to the Warp Tech one.
        var game = scenario.EndsWith("Testing") ? Quickstart(scenario).Game : GameSetup.NewFromScenario("Data", scenario, 12345).Game;
        game.Settings.EnforceSingleThread = true;
        // The flashpoint battle steps second by second; it is not what is tested here, so its ships leave the game first.
        foreach (var ship in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).ToList())
            ship.Destroy();
        var colonies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).Where(c => ColonyNeeds.People(c) > 0).ToList();
        foreach (var colony in colonies)
            Supplied(colony, 0);
        Step(game, days, colonies.ToArray());
    }

    static void Step(Game game, int days, params Entity[] colonies)
    {
        var start = game.TimePulse.GameGlobalDateTime;
        for (int day = 15; day <= days; day += 15)
        {
            var target = start.AddDays(day);
            for (int step = 0; step < 200 && game.TimePulse.GameGlobalDateTime < target; step++)
            {
                game.TimePulse.TimeStep(target);
                Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
            }
            Assert.That(game.TimePulse.GameGlobalDateTime, Is.GreaterThanOrEqualTo(target));
            foreach (var colony in colonies.Where(c => c.IsValid))
                Supplied(colony, day);
        }
    }

    /// <summary>No shortage now, and at least a month of food and water in hand.</summary>
    static void Supplied(Entity colony, int day)
    {
        string name = $"{colony.Blob<NameDB>().DefaultName} day {day}";
        double food = ColonyNeeds.DaysOfStock(colony, ColonyNeeds.FoodId) ?? double.PositiveInfinity;
        double water = ColonyNeeds.DaysOfStock(colony, ColonyNeeds.WaterId) ?? double.PositiveInfinity;
        TestContext.Out.WriteLine($"{name}: {ColonyNeeds.People(colony):N0} people, food {food:0} d, water {water:0} d, power {Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.LifeSupport):0.00}, infrastructure {InfrastructureProcessor.GetEfficiency(colony):0.00}, essential staff {Workforce.Share(colony, StaffTier.Essential):0.00}, staff {colony.Blob<ColonyWorkforceDB>().Employed:N0}, water plants {WaterSector.Capacity(colony, WaterPlantKind.Pump):N0} kg/d");
        Assert.That(ColonyNeeds.ShortageDay(colony, colony.StarSysDateTime), Is.Null, name);
        Assert.That(Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.LifeSupport), Is.EqualTo(1).Within(1e-6), $"{name}: power");
        if (ColonyNeeds.People(colony) > 100_000)
            return; // an Earth bloc's city works pump its water day by day, so it holds little
        Assert.That(food, Is.GreaterThan(25), name);
        Assert.That(water, Is.GreaterThan(25), name);
    }
}

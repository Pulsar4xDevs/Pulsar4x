using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Playthrough;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry-water slice 1: the Water &amp; Waste Water sector. Water buildings in place of the free Earth water, waste water
/// from people and farms, the capped waste-water buffer in fluid tanks, and the Waste Water Treatment Plant; Earth, Luna and Ceres water loops.
/// </summary>
[TestFixture]
public class WaterSectorTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    Game _game = null!;
    Entity _player = null!;

    void Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var request = GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity Named(string name) => Colonies().Single(c => c.Blob<NameDB>().DefaultName == name);

    static FactionInfoDB Info(Entity colony) => colony.Manager!.Game.Factions[colony.FactionOwnerID].Blob<FactionInfoDB>();

    static ICargoable Good(Entity colony, string id) => Info(colony).Data.CargoGoods.GetAny(id)!;

    static long Stock(Entity colony, string id) => colony.Blob<CargoStorageDB>().GetUnitsStored(Good(colony, id), false);

    static void SetStock(Entity colony, string id, long units)
    {
        var storage = colony.Blob<CargoStorageDB>();
        var good = Good(colony, id);
        long have = storage.GetUnitsStored(good, false);
        if (have > units) storage.RemoveCargoByUnit(good, have - units);
        else if (units > have) storage.AddCargoByUnit(good, units - have);
    }

    static void NoFarms(Entity c)
    {
        foreach (var line in c.Blob<IndustryAbilityDB>().ProductionLines.Values)
            line.IndustryTypeRates.Remove(ColonyNeeds.AgricultureId);
    }

    static void EnableWater(Entity colony, WaterPlantKind kind, bool on)
    {
        var instances = colony.Blob<ComponentInstancesDB>();
        foreach (var design in instances.GetDesignsByType(typeof(WaterPlantAtb)))
            if (design.GetAttribute<WaterPlantAtb>().Kind == kind)
                foreach (var unit in instances.GetComponentsBySpecificDesign(design.UniqueID))
                    unit.IsEnabled = on;
    }

    static Entity EarthOf(IEnumerable<Entity> colonies, Entity faction) => colonies.Single(c => c.FactionOwnerID == faction.Id
        && c.Blob<ColonyInfoDB>().PlanetEntity.Blob<NameDB>().DefaultName == "Earth");

    // ---- Earth ----

    [TestCase(WarpTechStart)]
    [TestCase(EarlyTech)]
    public void EveryEarthColony_StartsWithAWaterWorks_AndATreatmentPlantForItsWaste(string scenario)
    {
        Start(scenario);
        var earth = Colonies().Where(ColonyNeeds.HasLocalWater).ToList();
        Assert.That(earth.Count, Is.EqualTo(4), "the player and the three blocs");
        foreach (var colony in earth)
        {
            string name = colony.Blob<NameDB>().DefaultName;
            Assert.That(WaterSector.Capacity(colony, WaterPlantKind.Pump), Is.GreaterThanOrEqualTo(10_000), name + ": at least the old 10 t a day");
            Assert.That(WaterSector.Capacity(colony, WaterPlantKind.Treatment), Is.GreaterThanOrEqualTo(WaterSector.PeopleWastePerDay(colony)),
                name + ": treatment covers the municipal waste");
            Assert.That(Stock(colony, ColonyNeeds.WaterId), Is.GreaterThanOrEqualTo(WaterSector.CeilingFloor), name + ": at least the old 30 t");
        }
    }

    [Test]
    public void EarthWaste_IsNinetyPercentOfWhatPeopleUse_AndTreatmentCapacityLimitsIt()
    {
        Start(EarlyTech);
        var earth = EarthOf(Colonies(), _player);
        long people = ColonyNeeds.People(earth);
        Assert.That(WaterSector.PeopleWastePerDay(earth), Is.EqualTo(people * 9.0).Within(1e-6));

        // Cut treatment to a tenth (health 0.1): the rest of the day's sewage stays stored.
        var instances = earth.Blob<ComponentInstancesDB>();
        var plant = instances.GetDesignsByType(typeof(WaterPlantAtb)).Single(d => d.GetAttribute<WaterPlantAtb>().Kind == WaterPlantKind.Treatment);
        foreach (var unit in instances.GetComponentsBySpecificDesign(plant.UniqueID))
            unit.HealthPercent = 0.1f;
        double capacity = WaterSector.Capacity(earth, WaterPlantKind.Treatment);
        SetStock(earth, WaterSector.WasteWaterId, 0);
        ColonyNeeds.RunDay(earth, earth.StarSysDateTime);
        double sewage = earth.Blob<ColonyNeedsDB>().WaterPerPerson * people * WaterSector.DrinkingWasteShare;
        Assert.That(capacity, Is.LessThan(sewage));
        long waste = Stock(earth, WaterSector.WasteWaterId);
        Assert.That(waste, Is.InRange((long)(sewage - capacity) - 1, (long)sewage), "untreated sewage is stored");
    }

    [Test]
    public void EarlyTechStart_LoadsAndRuns_WithTheWaterBuildings()
    {
        var created = GameSetup.NewFromScenario("Data", EarlyTech, 12345678);
        var earth = ScriptRunner.Colonies(created.Game, created.Faction).Single();
        var report = new PlaythroughReport();
        new ScriptRunner(created.Game, created.Faction, PlaythroughScript.Parse("{ \"steps\": [ { \"days\": 5 } ] }"), report, Path.GetTempPath()).Run();
        Assert.That(ColonyNeeds.Stock(earth, ColonyNeeds.WaterId), Is.GreaterThanOrEqualTo(2_400_000), "the Water Works and treatment keep Earth's 30 days of water");
        Assert.That(ColonyNeeds.Stock(earth, WaterSector.WasteWaterId), Is.LessThan(1000), "the town plant keeps up with the sewage");
    }

    // ---- off-world waste water ----

    [Test]
    public void Drinking_OffWorld_Gives90PercentWasteWater()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        NoFarms(luna);
        EnableWater(luna, WaterPlantKind.Treatment, false);
        SetStock(luna, WaterSector.WasteWaterId, 0);
        long water = Stock(luna, ColonyNeeds.WaterId);
        ColonyNeeds.RunDay(luna, luna.StarSysDateTime);
        long drunk = water - Stock(luna, ColonyNeeds.WaterId);
        Assert.That(drunk, Is.EqualTo(120_000), "12,000 people at 10 kg a day");
        Assert.That(Stock(luna, WaterSector.WasteWaterId), Is.EqualTo(108_000));
    }

    [Test]
    public void Farms_Give60PercentOfTheirWaterAsWasteWater()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        SetStock(luna, WaterSector.WasteWaterId, 0);
        SetStock(luna, ColonyNeeds.FoodId, 0);
        long water = Stock(luna, ColonyNeeds.WaterId);
        long grown = ColonyNeeds.FarmDays(luna, 1);
        Assert.That(grown, Is.GreaterThan(0));
        Assert.That(water - Stock(luna, ColonyNeeds.WaterId), Is.EqualTo(grown));
        Assert.That(Stock(luna, WaterSector.WasteWaterId), Is.EqualTo((long)Math.Floor(grown * 0.6)));
    }

    [Test]
    public void Concrete_GivesNoWasteWater_SoTheRecipeConservesMass()
    {
        Start(EarlyTech);
        var earth = EarthOf(Colonies(), _player);
        var info = Info(earth);
        var concrete = (ProcessedMaterial)info.IndustryDesigns["space-crete"];
        long inputs = concrete.ResourceCosts.Values.Sum();
        Assert.That(inputs, Is.GreaterThanOrEqualTo((long)concrete.OutputAmount), "input mass covers the product");

        var industry = earth.Blob<IndustryAbilityDB>();
        var (lineId, line) = industry.ProductionLines.First(l => l.Value.IndustryTypeRates.ContainsKey(concrete.IndustryTypeID));
        var job = new IndustryJob(info, "space-crete");
        job.InitialiseJob(1, false);
        line.Jobs.Add(job);
        SetStock(earth, WaterSector.WasteWaterId, 0);
        long crete = Stock(earth, "space-crete");
        concrete.OnConstructionComplete(earth, earth.Blob<CargoStorageDB>(), lineId, job, concrete);
        Assert.That(Stock(earth, "space-crete"), Is.EqualTo(crete + 100));
        Assert.That(Stock(earth, WaterSector.WasteWaterId), Is.EqualTo(0), "the process water is in the Concrete");
    }

    // ---- waste-water buffer and fluid tanks ----

    [Test]
    public void WasteWater_IsKeptInFluidTanks_NeverInGeneralStorage()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        var waste = Good(luna, WaterSector.WasteWaterId);
        Assert.That(waste.CargoTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        var storage = luna.Blob<CargoStorageDB>();
        double general = storage.TypeStores["general-storage"].FreeVolume;
        SetStock(luna, WaterSector.WasteWaterId, 0);
        WaterSector.AddWaste(luna, 5_000);
        Assert.That(Stock(luna, WaterSector.WasteWaterId), Is.EqualTo(5_000));
        Assert.That(storage.TypeStores["general-storage"].FreeVolume, Is.EqualTo(general), "general storage is untouched");
        Assert.That(storage.TypeStores[FluidTanks.StoreTypeId].TankSizes, Is.Not.Empty, "the treatment plant's holding basin");
    }

    [Test]
    public void TheWasteWaterBuffer_Is30DaysOfTreatment_AndTheRestIsLost()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        SetStock(luna, WaterSector.WasteWaterId, 0);
        long cap = WaterSector.WasteCap(luna);
        double days = WaterSector.Capacity(luna, WaterPlantKind.Treatment) * WaterSector.WasteBufferDays;
        Assert.That(cap, Is.EqualTo((long)days).Within(1), "Luna's plant basin: 14 t a day x 30 days");
        long stored = WaterSector.AddWaste(luna, cap + 50_000);
        Assert.That(stored, Is.EqualTo(cap));
        Assert.That(Stock(luna, WaterSector.WasteWaterId), Is.EqualTo(cap), "above the cap it is lost");
        Assert.That(WaterSector.AddWaste(luna, 1_000), Is.EqualTo(0));
    }

    [Test]
    public void AWasteWaterIndustryMax_CapsTheBuffer()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        SetStock(luna, WaterSector.WasteWaterId, 0);
        Assert.That(Pulsar4X.Logistics.StockRules.SetRange(luna, WaterSector.WasteWaterId, null, null, 2_000, null), Is.Null);
        Assert.That(WaterSector.AddWaste(luna, 5_000), Is.EqualTo(2_000));
    }

    [Test]
    public void AFluidTank_HoldsOneFluidAtATime()
    {
        Start(WarpTechStart); // a material takes its cargoable id from the game on this thread
        var store = new TypeStore(200) { TankSizes = new() { 100, 100 } };
        var waste = new ProcessedMaterial { UniqueID = "test-waste", CargoTypeID = FluidTanks.StoreTypeId, MassPerUnit = 1, VolumePerUnit = 0.001 };
        var oil = new ProcessedMaterial { UniqueID = "test-oil", CargoTypeID = FluidTanks.StoreTypeId, MassPerUnit = 1, VolumePerUnit = 0.001 };
        var db = new CargoStorageDB(FluidTanks.StoreTypeId, 0);
        db.TypeStores[FluidTanks.StoreTypeId] = store;

        Assert.That(db.AddCargoByUnit(waste, 10_000), Is.EqualTo(10_000), "10 m3 of waste water: one tank");
        Assert.That(FluidTanks.Room(store, oil), Is.EqualTo(100).Within(1e-9), "the other fluid only gets the empty tank");
        Assert.That(FluidTanks.Room(store, waste), Is.EqualTo(190).Within(1e-9), "waste water tops up its own tank and the empty one");
        Assert.That(db.AddCargoByUnit(oil, 150_000), Is.EqualTo(100_000), "one tank of 100 m3");
        Assert.That(db.AddCargoByUnit(waste, 100_000), Is.EqualTo(90_000), "only its own tank's room is left");

        db.RemoveCargoByUnit(oil, 100_000);
        Assert.That(FluidTanks.Room(store, waste), Is.EqualTo(100).Within(1e-9), "an emptied tank takes any fluid again");
    }

    [Test]
    public void FluidTanksOfDifferentSizes_EachHoldOneFluid()
    {
        Start(WarpTechStart); // a material takes its cargoable id from the game on this thread
        var store = new TypeStore(700) { TankSizes = new() { 600, 100 } };
        var waste = new ProcessedMaterial { UniqueID = "test-waste", CargoTypeID = FluidTanks.StoreTypeId, MassPerUnit = 1, VolumePerUnit = 0.001 };
        var oxygen = new ProcessedMaterial { UniqueID = "test-oxygen", CargoTypeID = FluidTanks.StoreTypeId, MassPerUnit = 1, VolumePerUnit = 0.001 };
        var db = new CargoStorageDB(FluidTanks.StoreTypeId, 0);
        db.TypeStores[FluidTanks.StoreTypeId] = store;

        Assert.That(db.AddCargoByUnit(oxygen, 50_000), Is.EqualTo(50_000), "50 m3 sits in the small tank");
        Assert.That(FluidTanks.Room(store, waste), Is.EqualTo(600).Within(1e-9), "the big basin is left whole for waste water");
        Assert.That(db.AddCargoByUnit(waste, 650_000), Is.EqualTo(600_000));
    }

    [Test]
    public void TheFluidTank_MountsOnShips_AndTheFluidTankFarmOnColonies_SoWasteWaterCanBeHauled()
    {
        Start(WarpTechStart);
        var designs = _player.Blob<FactionInfoDB>().ComponentDesigns;
        var design = designs["default-design-fluid-tank"];
        Assert.That(design.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.ShipCargo), Is.True);
        Assert.That(design.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.ShipComponent), Is.True);
        Assert.That(design.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.PlanetInstallation), Is.False, "colonies use the Fluid Tank Farm");
        var farm = designs["default-design-fluid-tank-farm"];
        Assert.That(farm.ComponentMountType, Is.EqualTo(Pulsar4X.DataStructures.ComponentMountType.PlanetInstallation));
        var farmAtb = farm.GetAttribute<CargoStorageAtb>();
        Assert.That(farmAtb.StoreTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(farmAtb.MaxVolume, Is.EqualTo(100));
        var atb = design.GetAttribute<CargoStorageAtb>();
        Assert.That(atb.StoreTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(atb.MaxVolume, Is.EqualTo(100));
    }

    [Test]
    public void FoodRecipes_GiveNoIndustryWaste_TheFarmsCountTheirOwn()
    {
        Start(EarlyTech);
        var earth = EarthOf(Colonies(), _player);
        var food = (ProcessedMaterial)Info(earth).IndustryDesigns["food"];
        // food is never a job (the farms grow it in the needs pass), so its recipe water is counted once, by the farms.
        Assert.That(food.ResourceCosts.ContainsKey(ColonyNeeds.WaterId), Is.True);
        Assert.That(ColonyNeeds.FarmPoints(earth), Is.EqualTo(7_500), "the player's Earth starts with three farms, 2 t a day each, 1.25x on a habitable world");
    }

    // ---- treatment ----

    [Test]
    public void Treatment_Recovers80Percent_AndStopsAtItsCapacity()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        double capacity = WaterSector.Capacity(luna, WaterPlantKind.Treatment);
        Assert.That(capacity, Is.EqualTo(120_000), "Luna's plant is size 60,000, 2 kg a day per size");
        SetStock(luna, WaterSector.WasteWaterId, 500_000);
        SetStock(luna, ColonyNeeds.WaterId, 0);
        long treated = WaterSector.TreatDays(luna, 1);
        Assert.That(treated, Is.LessThanOrEqualTo(120_000).And.GreaterThan(0));
        Assert.That(Stock(luna, WaterSector.WasteWaterId), Is.EqualTo(500_000 - treated), "the rest stays stored");
        double recovery = WaterSector.Recovery(luna);
        Assert.That(recovery, Is.InRange(0.80, 0.95), "80 % plus Luna's Closed-Loop Life Support level");
        Assert.That(Stock(luna, ColonyNeeds.WaterId), Is.EqualTo((long)Math.Floor(treated * recovery)));
    }

    [Test]
    public void Recovery_RisesTo95Percent_WithClosedLoopLifeSupport()
    {
        Start(WarpTechStart);
        var data = _player.Blob<FactionInfoDB>().Data;
        string id = WaterSector.LifeSupportTech;
        var tech = data.Techs.TryGetValue(id, out var open) && open != null ? open : data.LockedTechs[id];
        data.Techs[id] = tech;
        tech.Level = 0;
        Assert.That(WaterSector.Recovery(data), Is.EqualTo(0.80).Within(1e-9));
        tech.Level = tech.MaxLevel / 2;
        Assert.That(WaterSector.Recovery(data), Is.EqualTo(0.80 + 0.15 * (tech.MaxLevel / 2) / (double)tech.MaxLevel).Within(1e-9));
        tech.Level = tech.MaxLevel;
        Assert.That(WaterSector.Recovery(data), Is.EqualTo(0.95).Within(1e-9));
    }

    [Test]
    public void Treatment_KeepsTheWaterCeiling_AndDischargesTheRest()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        // A small colony, so its ceiling fits in the warehouse.
        NoFarms(luna);
        var info = luna.Blob<ColonyInfoDB>();
        ColonyNeeds.Remove(info, ColonyNeeds.People(luna) - 100);
        long ceiling = WaterSector.Ceiling(luna);
        SetStock(luna, ColonyNeeds.WaterId, ceiling - 100);
        SetStock(luna, WaterSector.WasteWaterId, 10_000);
        long treated = WaterSector.TreatDays(luna, 1);
        Assert.That(treated, Is.GreaterThan(1000));
        Assert.That(Stock(luna, ColonyNeeds.WaterId), Is.EqualTo(ceiling), "only up to the ceiling");
    }

    // ---- Luna and Ceres ----

    [Test]
    public void Luna_HasAPolarIceDeposit()
    {
        Start(WarpTechStart);
        var luna = Named("Luna Concord");
        var deposit = WaterSector.IceDeposit(luna);
        Assert.That(deposit, Is.Not.Null);
        Assert.That(deposit!.Accessibility, Is.EqualTo(0.3).Within(1e-9));
        Assert.That(deposit.Amount.Actual, Is.GreaterThan(0));
        Assert.That(WaterSector.Works(luna, WaterPlantKind.Ice), Is.True);
    }

    [Test]
    public void Ceres_HasAPinnedDeposit_AnIceHarvester_AndStillSellsWater()
    {
        Start(WarpTechStart);
        var ceres = Named("Ceres Depot");
        var deposit = WaterSector.IceDeposit(ceres);
        Assert.That(deposit, Is.Not.Null, "pinned in dwarfPlanets.json");
        Assert.That(WaterSector.Capacity(ceres, WaterPlantKind.Ice), Is.EqualTo(10_000), "a size-20 Prefab Ice Harvester");
        var row = ceres.Blob<Pulsar4X.Logistics.ColonyMarketPolicyDB>().Rows["water"];
        Assert.That(row.Ask, Is.GreaterThan(0), "the depot still sells water to miners at its energy-priced ask");
        Assert.That(row.Bid, Is.EqualTo(0));

        long amount = deposit!.Amount.Actual;
        SetStock(ceres, ColonyNeeds.WaterId, 0);
        long made = WaterSector.SourceDays(ceres, 1, out _);
        Assert.That(made, Is.GreaterThan(0).And.LessThanOrEqualTo(10_000));
        Assert.That(Stock(ceres, ColonyNeeds.WaterId), Is.EqualTo(made));
        Assert.That(deposit.Amount.Actual, Is.EqualTo(amount - made), "the harvester draws the deposit down");
    }

    [Test]
    public void ThePrefabIceHarvester_IsFreightable_CrewFree_AndNeedsNoConcrete()
    {
        Start(WarpTechStart);
        var design = _player.Blob<FactionInfoDB>().ComponentDesigns["default-design-ice-harvester"];
        Assert.That(design.ResourceCosts.ContainsKey("space-crete"), Is.False);
        Assert.That(design.CrewReq, Is.EqualTo(0));
        Assert.That(design.ComponentMountType.HasFlag(Pulsar4X.DataStructures.ComponentMountType.ShipCargo), Is.True);
        Assert.That(design.GetAttribute<WaterPlantAtb>().KgPerDay, Is.EqualTo(20 * 500));
    }

    [Test]
    public void AMoistureHarvester_WorksOnlyUnderAnAirWithWaterVapour()
    {
        Start(WarpTechStart);
        Assert.That(WaterSector.HasWaterVapour(Named("Americas Compact")), Is.True, "Earth's air");
        Assert.That(WaterSector.HasWaterVapour(Named("Luna Concord")), Is.False);
    }
}

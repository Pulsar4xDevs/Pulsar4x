using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Clean Water is kept in fluid storage (fluid tanks), and each built fluid tank has a fluid selector: Any (any fluid,
/// the default) or one fluid. Starting colonies and NPC company kits have Fluid Tank Farm room for their starting water.
/// </summary>
[TestFixture]
public class WaterFluidStorageTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string Farm = "fluid-tank-farm";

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
    static FactionInfoDB Info(Entity e) => e.Manager!.Game.Factions[e.FactionOwnerID].Blob<FactionInfoDB>();
    static ICargoable Good(Entity e, string id) => Info(e).Data.CargoGoods.GetAny(id)!;
    static long Stock(Entity e, string id) => e.Blob<CargoStorageDB>().GetUnitsStored(Good(e, id), false);

    static ComponentDesign FarmDesign(Entity faction, FactionDataStore data, double volume)
    {
        string id = "test-fluid-tank-farm-" + volume;
        if (faction.Blob<FactionInfoDB>().ComponentDesigns.TryGetValue(id, out var existing))
            return existing;
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = id,
            TemplateId = Farm,
            Properties = new() { new ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new JValue(volume) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    static List<ComponentInstance> Tanks(Entity e)
    {
        var list = new List<ComponentInstance>();
        if (e.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.TryGetComponentsByAttribute<CargoStorageAtb>(out var holds))
            list.AddRange(holds.Where(FluidTanks.IsTank));
        return list;
    }

    [Test]
    public void CleanWater_IsStoredInFluidStorage()
    {
        Start(WarpTechStart);
        var data = _player.Blob<FactionInfoDB>().Data;
        Assert.That(data.CargoGoods.GetAny("water")!.CargoTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(data.CargoGoods.GetAny("waste-water")!.CargoTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(data.CargoGoods.GetAny("oxygen")!.CargoTypeID, Is.EqualTo(FluidTanks.StoreTypeId));
        Assert.That(FluidTanks.Fluids(data).Select(f => f.UniqueID), Is.SupersetOf(new[] { "water", "waste-water", "oxygen" }));
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    [TestCase("Pulsar4x.Scenario.ExpanseFlashpoint")]
    [TestCase("Pulsar4x.Scenario.GroundCombatTest")]
    [TestCase("Pulsar4x.Scenario.OrbitalStrikeQA")]
    public void StartingColonies_KeepTheirStartingWaterInFluidTanks_WithWasteWaterHeadroom(string scenario)
    {
        Start(scenario);
        int checkedColonies = 0;
        foreach (var colony in Colonies())
        {
            var storage = colony.Blob<CargoStorageDB>();
            string name = colony.Blob<NameDB>().DefaultName;
            if (storage.TypeStores.TryGetValue("general-storage", out var general))
                Assert.That(general.Cargoables.Values.Any(c => c.UniqueID == "water"), Is.False, name + ": water is not in general storage");

            long water = Stock(colony, "water");
            if (water <= 0)
                continue;
            checkedColonies++;
            Assert.That(storage.TypeStores.ContainsKey(FluidTanks.StoreTypeId), Is.True, name + " has fluid storage");
            var fluid = storage.TypeStores[FluidTanks.StoreTypeId];
            Assert.That(fluid.CurrentStoreInUnits.ContainsKey(Good(colony, "water").ID), Is.True, name + ": water is in the fluid tanks");

            // Starting water is all there: compare with the scenario's cargo below through the farm room.
            double farmRoom = Tanks(colony).Where(t => t.Design.TemplateID == Farm).Sum(t => t.Design.GetAttribute<CargoStorageAtb>().MaxVolume);
            Assert.That(farmRoom, Is.GreaterThanOrEqualTo(water * Good(colony, "water").VolumePerUnit), name + ": Fluid Tank Farms hold the starting water");

            // Waste-water headroom: the treatment basins stay free for waste water.
            var waste = Good(colony, "waste-water");
            long wasteRoom = storage.GetFreeUnitSpace(waste, false);
            bool hasBasin = Tanks(colony).Any(t => t.Design.TemplateID == "waste-water-treatment");
            if (hasBasin)
                Assert.That(wasteRoom, Is.GreaterThan(0), name + ": waste water still has room");
            TestContext.Out.WriteLine($"{scenario} {name}: water {water:N0} kg, farm room {farmRoom:N0} m3, waste room {wasteRoom:N0} kg");
        }
        Assert.That(checkedColonies, Is.GreaterThan(0));
    }

    [TestCase("Pulsar4x.Scenario.WarpTechStart", "warp-tech-start")]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "early-tech")]
    public void StartingColonies_KeepEveryKgOfTheirScenarioWater(string scenario, string folder)
    {
        Start(scenario);
        // Scenario colony names are renamed at start (Earth HQ, Mars HQ), so compare the starting water amounts.
        var expected = ScenarioWater(folder).OrderBy(x => x).ToList();
        var stored = Colonies().Select(c => Stock(c, "water")).Where(w => w > 0).OrderBy(x => x).ToList();
        Assert.That(stored, Is.EqualTo(expected), "every starting colony holds all of its scenario water, in its fluid tanks");
    }

    /// <summary>Starting water kg of each scenario colony that starts with water, from the scenario's colonies.json.</summary>
    static List<long> ScenarioWater(string folder)
    {
        var result = new List<long>();
        string path = System.IO.Path.Combine("Data", "scenarios", folder, "colonies.json");
        foreach (var entry in JArray.Parse(System.IO.File.ReadAllText(path)))
        {
            if ((string?)entry["Type"] != "Colony" || entry["Operation"] != null)
                continue;
            if (entry["Payload"]!["Cargo"] is not JArray cargo)
                continue;
            long kg = cargo.Where(c => (string?)c["Id"] == "water").Sum(c => (long)c["Amount"]!);
            if (kg > 0)
                result.Add(kg);
        }
        return result;
    }

    [Test]
    public void NpcCompanyColonies_KeepTheirKitWater()
    {
        Start(WarpTechStart);
        // Company colonies founded from kits carry the kit's water; any colony holding water must hold it in fluid tanks.
        foreach (var colony in Colonies())
        {
            var storage = colony.Blob<CargoStorageDB>();
            if (!storage.TypeStores.TryGetValue(FluidTanks.StoreTypeId, out var fluid))
                continue;
            var water = Good(colony, "water");
            if (fluid.CurrentStoreInUnits.TryGetValue(water.ID, out var units) && units > 0)
                Assert.That(fluid.FreeVolume, Is.GreaterThanOrEqualTo(-1e-6), colony.Blob<NameDB>().DefaultName + " fluid tanks not overfull");
        }
    }

    // ---- per-tank fluid selector ----

    (Entity colony, CargoStorageDB storage, ICargoable water, ICargoable waste, ICargoable oxygen) Setup()
    {
        Start(WarpTechStart);
        var colony = Colonies().First(c => c.FactionOwnerID == _player.Id);
        var faction = _game.Factions[colony.FactionOwnerID];
        var data = faction.Blob<FactionInfoDB>().Data;
        data.Unlock(Farm);
        // Empty the fluid tanks and remove the starting tanks' contents so the test controls what is stored.
        var storage = colony.Blob<CargoStorageDB>();
        foreach (var id in new[] { "water", "waste-water", "oxygen" })
        {
            var g = Good(colony, id);
            long have = storage.GetUnitsStored(g, false);
            if (have > 0) storage.RemoveCargoByUnit(g, have);
        }
        return (colony, storage, Good(colony, "water"), Good(colony, "waste-water"), Good(colony, "oxygen"));
    }

    ComponentInstance AddFarm(Entity colony, double volume)
    {
        var faction = _game.Factions[colony.FactionOwnerID];
        var design = FarmDesign(faction, faction.Blob<FactionInfoDB>().Data, volume);
        var before = Tanks(colony).Select(t => t.ID).ToHashSet();
        colony.AddComponent(design, 1);
        FluidTanks.Refresh(colony);
        return Tanks(colony).Single(t => !before.Contains(t.ID));
    }

    [Test]
    public void ANewFluidTank_IsSetToAny_AndAHoldingBasinToWasteWater()
    {
        var (colony, _, _, _, _) = Setup();
        var farm = AddFarm(colony, 1000);
        Assert.That(FluidTanks.ReservationOf(farm), Is.Null, "Any by default");
        var basin = Tanks(colony).First(t => t.Design.TemplateID == "waste-water-treatment");
        Assert.That(FluidTanks.ReservationOf(basin), Is.EqualTo("waste-water"), "a treatment plant's basin keeps waste water by default");
    }

    [Test]
    public void ATankSetToWater_DoesNotTakeWasteWater_AndTheOtherWayRound()
    {
        var (colony, storage, water, waste, oxygen) = Setup();
        // Every starting tank is set to Waste Water, so only the two new farms can take anything else.
        foreach (var t in Tanks(colony))
            Assert.That(FluidTanks.SetReservation(colony, t.ID, "waste-water"), Is.Null);
        var waterTank = AddFarm(colony, 100);
        var wasteTank = AddFarm(colony, 100);
        Assert.That(FluidTanks.SetReservation(colony, waterTank.ID, "water"), Is.Null);
        Assert.That(FluidTanks.SetReservation(colony, wasteTank.ID, "waste-water"), Is.Null);

        Assert.That(storage.AddCargoByUnit(waste, 10_000_000), Is.GreaterThan(0), "waste water fills the waste-water tanks");
        Assert.That(storage.GetFreeUnitSpace(waste, false), Is.EqualTo(0), "waste water is full");
        Assert.That(storage.GetFreeUnitSpace(oxygen, false), Is.EqualTo(0), "oxygen has no Any tank and no tank of its own");
        Assert.That(storage.GetFreeUnitSpace(water, false), Is.EqualTo(100_000), "the Water tank (100 m3) is still free for water");
        Assert.That(storage.AddCargoByUnit(water, 100_000), Is.EqualTo(100_000), "water fills its own tank");
        Assert.That(storage.AddCargoByUnit(oxygen, 1_000), Is.EqualTo(0), "oxygen cannot spill into the Water or Waste Water tanks");

        // The other way round: an empty tank set to Waste Water takes no water.
        storage.RemoveCargoByUnit(water, 100_000);
        Assert.That(FluidTanks.SetReservation(colony, waterTank.ID, "waste-water"), Is.Null);
        Assert.That(storage.AddCargoByUnit(water, 1_000), Is.EqualTo(0), "water cannot go into Waste Water tanks");
    }

    [Test]
    public void SwitchingTheSelector_ChangesWhatTheTankTakes_AndCapacityFollows()
    {
        var (colony, storage, water, waste, _) = Setup();
        // Every starting tank is set to Water.
        foreach (var t in Tanks(colony))
            Assert.That(FluidTanks.SetReservation(colony, t.ID, "water"), Is.Null);
        var tank = AddFarm(colony, 100);
        Assert.That(FluidTanks.ReservationOf(tank), Is.Null, "Any");
        long wasteAny = storage.GetFreeUnitSpace(waste, false);
        Assert.That(wasteAny, Is.EqualTo(100_000), "Any: waste water can use the new tank");

        Assert.That(FluidTanks.SetReservation(colony, tank.ID, "water"), Is.Null);
        Assert.That(storage.GetFreeUnitSpace(waste, false), Is.EqualTo(0), "set to Water: waste water cannot use it");
        long waterRoom = storage.GetFreeUnitSpace(water, false);
        Assert.That(storage.AddCargoByUnit(water, waterRoom), Is.EqualTo(waterRoom), "fill every Water tank");

        Assert.That(FluidTanks.SetReservation(colony, tank.ID, "waste-water"), Is.Not.Null, "refused: the stored water would not fit in the Water tanks");
        Assert.That(FluidTanks.ReservationOf(tank), Is.EqualTo("water"));

        Assert.That(FluidTanks.SetReservation(colony, tank.ID, null), Is.Null, "back to Any");
        Assert.That(FluidTanks.ReservationOf(tank), Is.Null);
        Assert.That(storage.GetFreeUnitSpace(waste, false), Is.EqualTo(0), "the tank is part-filled with water, so waste water still cannot use it");

        storage.RemoveCargoByUnit(water, storage.GetUnitsStored(water, false));
        Assert.That(storage.GetFreeUnitSpace(waste, false), Is.EqualTo(100_000), "emptied, the Any tank takes waste water again");

        Assert.That(FluidTanks.SetReservation(colony, tank.ID, "not-a-fluid"), Is.Not.Null, "only fluid-storage goods");
        Assert.That(FluidTanks.SetReservation(colony, -1, "water"), Is.Not.Null, "unknown tank");
    }

    [Test]
    public void TheSelectorSetting_IsSavedWithTheTank()
    {
        var (colony, _, _, _, _) = Setup();
        var tank = AddFarm(colony, 100);
        Assert.That(FluidTanks.SetReservation(colony, tank.ID, "oxygen"), Is.Null);
        var property = typeof(ComponentInstance).GetProperty(nameof(ComponentInstance.FluidTankGood))!;
        Assert.That(property.GetCustomAttributes(typeof(Newtonsoft.Json.JsonPropertyAttribute), true), Is.Not.Empty, "saved");
        Assert.That(FluidTanks.SetReservation(colony, tank.ID, null), Is.Null);
        Assert.That(tank.FluidTankGood, Is.EqualTo(""), "Any is saved as an explicit setting");
        Assert.That(FluidTanks.ReservationOf(tank), Is.Null);
    }
}

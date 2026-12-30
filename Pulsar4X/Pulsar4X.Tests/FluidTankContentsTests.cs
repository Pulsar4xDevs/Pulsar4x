using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// What each fluid tank holds (<see cref="FluidTanks.Allocate"/>): one allocation of the stored fluids over the tanks, by the
/// rules of <see cref="FluidTanks.Room"/>, projected on <see cref="FluidTankView"/> and as each fluid's held / usable line
/// (<see cref="FluidRoomView"/>). One Warp Tech quickstart; each test gives the home colony a fresh fluid store.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FluidTankContentsTests
{
    Game _game = null!;
    Entity _player = null!;
    Entity _colony = null!;
    ICargoable _water = null!, _waste = null!, _oxygen = null!;
    TypeStore? _original;

    [OneTimeSetUp]
    public void CreateGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _game = created.game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.faction;
        var info = _player.Blob<FactionInfoDB>();
        _colony = info.Colonies.First(c => c.IsValid);
        _water = info.Data.CargoGoods.GetAny("water")!;
        _waste = info.Data.CargoGoods.GetAny(FluidTanks.WasteWaterId)!;
        _oxygen = info.Data.CargoGoods.GetAny(AirSeparation.OxygenId)!;
        _colony.Blob<CargoStorageDB>().TypeStores.TryGetValue(FluidTanks.StoreTypeId, out _original);
    }

    [OneTimeTearDown]
    public void Restore()
    {
        if (_original != null)
            _colony.Blob<CargoStorageDB>().TypeStores[FluidTanks.StoreTypeId] = _original;
    }

    static FluidTankSlot Any(int id, double volume) => new() { InstanceId = id, Volume = volume };
    static FluidTankSlot For(int id, double volume, string good) => new() { InstanceId = id, Volume = volume, ReservedGoodId = good };

    TypeStore Store(params FluidTankSlot[] tanks)
    {
        var store = new TypeStore(tanks.Sum(t => t.Volume)) { Tanks = tanks.ToList() };
        _colony.Blob<CargoStorageDB>().TypeStores[FluidTanks.StoreTypeId] = store;
        return store;
    }

    void Put(ICargoable good, double m3)
        => Assert.That(_colony.Blob<CargoStorageDB>().AddRemoveCargoByVolume(good, m3), Is.EqualTo(m3).Within(0.01), good.Name + " fits");

    static FluidTankContents Tank(FluidTankAllocation a, int id) => a.Tanks.Single(t => t.Slot.InstanceId == id);
    static FluidShare Share(FluidTankAllocation a, ICargoable good) => a.Fluids.Single(f => f.Good == good);

    /// <summary>Each stored fluid can use, by the allocation, what it holds plus <see cref="FluidTanks.Room"/>.</summary>
    static void AssertAgreesWithRoom(TypeStore store, FluidTankAllocation allocation)
    {
        foreach (var share in allocation.Fluids)
            Assert.That(share.Usable, Is.EqualTo(share.Held + FluidTanks.Room(store, share.Good)).Within(0.01), share.Good.Name);
    }

    TypeStore RedCoastBase()
    {
        var store = Store(Any(1, 100), Any(2, 100), Any(3, 100), For(4, 2400, FluidTanks.WasteWaterId), Any(5, 5000));
        Put(_waste, 1110.9);
        Put(_oxygen, 312.5);
        Put(_water, 258.3);
        return store;
    }

    [Test]
    public void RedCoastBase_OxygenTakesTheBigTank_WaterTheSmallOnes_WasteWaterItsOwn()
    {
        var store = RedCoastBase();
        var a = FluidTanks.Allocate(store);
        Assert.That(Tank(a, 4).Good, Is.SameAs(_waste));
        Assert.That(Tank(a, 4).Held, Is.EqualTo(1110.9).Within(0.01));
        Assert.That(Tank(a, 5).Good, Is.SameAs(_oxygen));
        Assert.That(Tank(a, 5).Held, Is.EqualTo(312.5).Within(0.01));
        Assert.That(new[] { 1, 2, 3 }.Select(id => Tank(a, id).Good), Is.All.SameAs(_water));
        Assert.That(new[] { 1, 2, 3 }.Select(id => Tank(a, id).Held), Is.EqualTo(new[] { 100, 100, 58.3 }).Within(0.01), "smallest id filled first");

        Assert.That(Share(a, _water).Held, Is.EqualTo(258.3).Within(0.01));
        Assert.That(Share(a, _water).Usable, Is.EqualTo(300).Within(0.01), "water 258 / 300");
        Assert.That(Share(a, _oxygen).Usable, Is.EqualTo(5000).Within(0.01));
        Assert.That(Share(a, _waste).Usable, Is.EqualTo(2400).Within(0.01));
        AssertAgreesWithRoom(store, a);
        Assert.That(ColonyStorageWarning.Fill(FluidTanks.StoreTypeId, store), Is.EqualTo(Share(a, _water).Held / Share(a, _water).Usable).Within(1e-9),
            "the store's warning fill is water's held / usable");
        Assert.That(FluidTanks.OthersText(a, _water, id => id == FluidTanks.WasteWaterId ? _waste.Name : id),
            Is.EqualTo("Oxygen (312 m³) is taking the 5,000 m³ tank. The 2,400 m³ tank is set to Waste Water."));
    }

    [Test]
    public void AFluid_FillsTheTanksSetToIt_First_ThenAnyTanks()
    {
        var store = Store(Any(1, 500), For(2, 200, _water.UniqueID));
        Put(_water, 300);
        var a = FluidTanks.Allocate(store);
        Assert.That(Tank(a, 2).Held, Is.EqualTo(200).Within(0.01), "its own tank full");
        Assert.That(Tank(a, 1).Held, Is.EqualTo(100).Within(0.01), "the rest in the Any tank");
        Assert.That(Share(a, _water).Usable, Is.EqualTo(700).Within(0.01));
        AssertAgreesWithRoom(store, a);
    }

    [Test]
    public void AFluid_TakesTheSmallestTanksInOrder_OrTheSmallestSingleTankWhenThatIsLessRoom()
    {
        var store = Store(Any(1, 100), Any(2, 100), Any(3, 2400));
        Put(_oxygen, 150);
        var a = FluidTanks.Allocate(store);
        Assert.That(new[] { 1, 2 }.Select(id => Tank(a, id).Held), Is.EqualTo(new[] { 100, 50 }).Within(0.01), "two 100s, not the 2,400");
        Assert.That(Tank(a, 3).Good, Is.Null);
        AssertAgreesWithRoom(store, a);

        store = Store(Any(1, 100), Any(2, 100), Any(3, 250));
        Put(_oxygen, 220);
        a = FluidTanks.Allocate(store);
        Assert.That(Tank(a, 3).Held, Is.EqualTo(220).Within(0.01), "the 250 tank is less room than 100 + 100 + 250");
        Assert.That(Tank(a, 1).Good, Is.Null);
        Assert.That(Tank(a, 2).Good, Is.Null);
        AssertAgreesWithRoom(store, a);
    }

    [Test]
    public void EmptyTanks_AndATankSetToAFluidItDoesNotHold_HoldNothing()
    {
        var store = Store(Any(1, 100), For(2, 200, _water.UniqueID));
        var a = FluidTanks.Allocate(store);
        Assert.That(a.Tanks.Select(t => t.Good), Is.All.Null);
        Assert.That(a.Fluids, Is.Empty);

        Put(_oxygen, 40);
        a = FluidTanks.Allocate(store);
        Assert.That(Tank(a, 2).Good, Is.Null, "set to Water, and oxygen does not go in it");
        Assert.That(Share(a, _oxygen).Usable, Is.EqualTo(100).Within(0.01));
        AssertAgreesWithRoom(store, a);
    }

    [Test]
    public void AFluidOverWhatItsTanksHold_OverfillsItsLastTank_AndHasNoRoom()
    {
        var store = Store(Any(1, 200));
        Put(_water, 150);
        // The tank is set to oxygen and a 100 m³ Any tank added, as after SetReservation without its check.
        store.Tanks = new List<FluidTankSlot> { For(1, 200, _oxygen.UniqueID), Any(2, 100) };
        var a = FluidTanks.Allocate(store);
        Assert.That(Tank(a, 2).Good, Is.SameAs(_water));
        Assert.That(Tank(a, 2).Held, Is.EqualTo(150).Within(0.01), "all of it in its one tank, over full");
        Assert.That(Share(a, _water).Usable, Is.EqualTo(150).Within(0.01), "no room left");
        Assert.That(FluidTanks.Room(store, _water), Is.EqualTo(0));

        // With no tank it may use at all, it is unplaced.
        store.Tanks = new List<FluidTankSlot> { For(1, 200, _oxygen.UniqueID) };
        a = FluidTanks.Allocate(store);
        Assert.That(Tank(a, 1).Good, Is.Null);
        Assert.That(Share(a, _water).Unplaced, Is.EqualTo(150).Within(0.01));
        Assert.That(Share(a, _water).Usable, Is.EqualTo(150).Within(0.01));
    }

    [Test]
    public void TheAllocation_IsTheSame_WhateverTheOrderOfTheTankList()
    {
        var store = Store(Any(3, 100), Any(1, 100), Any(2, 100));
        Put(_water, 150);
        Put(_oxygen, 60);
        var a = FluidTanks.Allocate(store);
        var first = a.Tanks.OrderBy(t => t.Slot.InstanceId).Select(t => (t.Good?.UniqueID, t.Held)).ToList();
        store.Tanks!.Reverse();
        var b = FluidTanks.Allocate(store);
        Assert.That(b.Tanks.OrderBy(t => t.Slot.InstanceId).Select(t => (t.Good?.UniqueID, t.Held)).ToList(), Is.EqualTo(first));
        Assert.That(a.Fluids.Select(f => f.Good.ID), Is.Ordered, "fluids in id order");
        // Equal tanks go by instance id: the first fluid by id takes the lowest ids.
        var firstFluid = a.Fluids[0].Good;
        Assert.That(Tank(a, 1).Good, Is.SameAs(firstFluid));
        AssertAgreesWithRoom(store, a);
    }

    [Test]
    public void Room_CanDisagree_WhenAnEarlierFluidsTankChangesWhatALaterOneTakes()
    {
        // The fluid of lower id holds 150 m³, the other 50 m³. Placed in id order the first takes both 100s and the second
        // the 5,000. Room places each fluid after the other, so for the first it has the 50 m³ fluid in a 100 tank and
        // counts the 5,000 as free. The fluid of higher id always agrees.
        var store = Store(Any(1, 100), Any(2, 100), Any(3, 5000));
        var (low, high) = _water.ID < _oxygen.ID ? (_water, _oxygen) : (_oxygen, _water);
        Put(low, 150);
        Put(high, 50);
        var a = FluidTanks.Allocate(store);
        Assert.That(Share(a, low).Usable, Is.EqualTo(200).Within(0.01));
        Assert.That(150 + FluidTanks.Room(store, low), Is.EqualTo(5100).Within(0.01));
        Assert.That(Share(a, high).Usable, Is.EqualTo(50 + FluidTanks.Room(store, high)).Within(0.01));
    }

    // ---- the projection ----

    static ComponentDesign FarmDesign(Entity faction, FactionDataStore data, double volume)
    {
        string id = "test-contents-fluid-tank-farm-" + volume;
        if (faction.Blob<FactionInfoDB>().ComponentDesigns.TryGetValue(id, out var existing))
            return existing;
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = "Farm " + volume,
            TemplateId = "fluid-tank-farm",
            Properties = new() { new ComponentDesignBlueprint.Property { Key = "Tank Volume", Value = new JValue(volume) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    List<ComponentInstance> Tanks()
    {
        var list = new List<ComponentInstance>();
        if (_colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.TryGetComponentsByAttribute<CargoStorageAtb>(out var holds))
            list.AddRange(holds.Where(FluidTanks.IsTank));
        return list;
    }

    [Test]
    public void TheWarehouse_ShowsWhatEachTankHolds_AndEachFluidsHeldOverUsable()
    {
        var info = _player.Blob<FactionInfoDB>();
        info.Data.Unlock("fluid-tank-farm");
        var cargo = _colony.Blob<CargoStorageDB>();
        var savedStore = cargo.TypeStores[FluidTanks.StoreTypeId].Clone();
        var removed = Tanks();
        foreach (var tank in removed)
            _colony.RemoveComponent(tank);
        var added = new List<ComponentInstance>();
        try
        {
            foreach (var volume in new double[] { 100, 100, 100, 2400, 5000 })
            {
                var before = Tanks().Select(t => t.ID).ToHashSet();
                _colony.AddComponent(FarmDesign(_player, info.Data, volume), 1);
                added.Add(Tanks().Single(t => !before.Contains(t.ID)));
            }
            var store = new TypeStore(7700);
            cargo.TypeStores[FluidTanks.StoreTypeId] = store;
            FluidTanks.Refresh(_colony);
            Assert.That(FluidTanks.SetReservation(_colony, added[3].ID, FluidTanks.WasteWaterId), Is.Null);
            Put(_waste, 1110.9);
            Put(_oxygen, 312.5);
            Put(_water, 258.3);

            var view = new GameProjector(_game).ProjectEntity(_colony, _player.Id).GetView<CargoStorageView>()!;
            var fluids = view.Stores.Single(s => s.TypeId == FluidTanks.StoreTypeId);
            var tanks = added.Select(t => fluids.FluidTanks.Single(v => v.InstanceId == t.ID)).ToList();
            Assert.That(tanks.Select(t => t.HeldGoodName), Is.EqualTo(new[] { "Water", "Water", "Water", "Waste Water", "Oxygen" }));
            Assert.That(tanks.Select(t => t.HeldM3), Is.EqualTo(new[] { 100, 100, 58.3, 1110.9, 312.5 }).Within(0.01));
            Assert.That(tanks.Select(t => t.FillFraction), Is.EqualTo(new[] { 1, 1, 0.583, 1110.9 / 2400, 312.5 / 5000 }).Within(0.001));
            Assert.That(tanks[4].HeldGoodId, Is.EqualTo(AirSeparation.OxygenId));
            Assert.That(tanks[3].GoodName, Is.EqualTo("Waste Water"), "the setting is still shown");

            var water = fluids.FluidRooms.Single(f => f.GoodId == "water");
            Assert.That((Math.Round(water.HeldM3), Math.Round(water.UsableM3)), Is.EqualTo((258.0, 300.0)), "Water 258 / 300 m³");
            Assert.That(water.NearLimit, Is.True, "86 % is at the early warning's level");
            Assert.That(water.OthersText, Does.Contain("Oxygen (312 m³) is taking the 5,000 m³ tank."));
            var oxygen = fluids.FluidRooms.Single(f => f.GoodId == AirSeparation.OxygenId);
            Assert.That(oxygen.UsableM3, Is.EqualTo(5000).Within(0.01));
            Assert.That(oxygen.NearLimit, Is.False);
            Assert.That(fluids.FluidRooms.Single(f => f.GoodId == FluidTanks.WasteWaterId).UsableM3, Is.EqualTo(2400).Within(0.01));
            Assert.That(fluids.FreeVolume, Is.EqualTo(7700 - 1681.7).Within(0.1), "the overall figure is unchanged");

            // An empty store: every tank is empty and no fluid has a line.
            cargo.TypeStores[FluidTanks.StoreTypeId] = new TypeStore(7700);
            FluidTanks.Refresh(_colony);
            fluids = new GameProjector(_game).ProjectEntity(_colony, _player.Id).GetView<CargoStorageView>()!.Stores.Single(s => s.TypeId == FluidTanks.StoreTypeId);
            Assert.That(fluids.FluidTanks.Select(t => t.HeldGoodId), Is.All.Null);
            Assert.That(fluids.FluidTanks.Select(t => t.FillFraction), Is.All.EqualTo(0));
            Assert.That(fluids.FluidRooms, Is.Empty);
        }
        finally
        {
            foreach (var tank in added)
                _colony.RemoveComponent(tank);
            foreach (var tank in removed)
                _colony.AddComponent(tank);
            cargo.TypeStores[FluidTanks.StoreTypeId] = savedStore;
            FluidTanks.Refresh(_colony);
        }
    }
}

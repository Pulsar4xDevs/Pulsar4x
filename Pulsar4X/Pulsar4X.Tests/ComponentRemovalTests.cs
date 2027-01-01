using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>What an entity's parts add up to is right as soon as <see cref="Entity.RemoveComponent"/> returns, without another recalculation.</summary>
[TestFixture]
public class ComponentRemovalTests
{
    const string General = "general-storage";

    Game _game = null!;
    Entity _player = null!;
    StarSystem _sol = null!;
    Entity _planet = null!;
    Entity _earth = null!;
    FactionInfoDB _info = null!;
    int _designs;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        var modLoader = new ModLoader();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(_game, store.Systems["system-sol"]);
        _player = FactionFactory.CreateBasicFaction(_game, "United Earth Corp", "UEC", 0);
        _player.FactionOwnerID = _player.Id;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(_sol, store.Species["species-human"]);
        species.FactionOwnerID = _player.Id;
        _info = _player.Blob<FactionInfoDB>();
        _info.Species.Add(species);
        _planet = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        _earth = ColonyFactory.CreateFromBlueprint(_game, _player, species, _sol, _planet, store.Colonies["colony-earth"]);
    }

    ComponentDesign Design(string templateId)
    {
        _info.Data.Unlock(templateId);
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(_player, _info.Data, new ComponentDesignBlueprint
            {
                UniqueID = "removal-test-" + ++_designs, Name = templateId, TemplateId = templateId, Properties = new(),
            });
        }
        finally { ComponentDesigner.StartResearched = false; }
    }

    /// <summary>A ship with two holds and two shuttlebays.</summary>
    Entity NewShip()
    {
        var parts = new List<(ComponentDesign, int)> { (Design("ship-command"), 1), (Design("steam-turbine-reactor"), 1), (Design("general-cargo-hold"), 2), (Design("cargo-Shuttlebay"), 2) };
        var design = new ShipDesign(_info, "Hauler", parts, _info.ShipDesigns.Values.First().Armor);
        return ShipFactory.CreateShip(design, _player, new Vector3(_planet.Blob<MassVolumeDB>().RadiusInM * 6, 0, 0), _planet, "Hauler");
    }

    static List<ComponentInstance> Parts<T>(Entity entity) where T : Pulsar4X.Interfaces.IComponentDesignAttribute
        => entity.Blob<ComponentInstancesDB>().AllComponents.Values.Where(c => c.Design.HasAttribute<T>()).ToList();

    static List<ComponentInstance> Holds(Entity entity)
        => Parts<CargoStorageAtb>(entity).Where(c => c.Design.GetAttribute<CargoStorageAtb>().StoreTypeID == General).ToList();

    static void Destroy(Entity ship, ComponentInstance part)
        => DamageResultApplier.Apply(ship, new DamageResult(DamageStatus.Completed, "test", new[] { new ComponentDamage(part.SlotId!, 1f, 0f, true) }, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));

    [TestCase(false)]
    [TestCase(true)]
    public void AShipThatLosesACargoHold_LosesItsCapacity_Once(bool destroyed)
    {
        var ship = NewShip();
        var store = ship.Blob<CargoStorageDB>().TypeStores[General];
        double each = Holds(ship)[0].Design.GetAttribute<CargoStorageAtb>().MaxVolume;
        Assert.That(store.MaxVolume, Is.EqualTo(2 * each).Within(1e-6));
        // More than one hold carries, so losing one throws some of it clear.
        var steel = _info.Data.CargoGoods.GetAll().Values.First(g => g.CargoTypeID == General && g.VolumePerUnit > 0 && g.MassPerUnit > 0);
        ship.Blob<CargoStorageDB>().AddCargoByUnit(steel, (long)(1.5 * each / steel.VolumePerUnit));

        for (int left = 1; left >= 0; left--)
        {
            var hold = Holds(ship)[0];
            if (destroyed)
                Destroy(ship, hold);
            else
                ship.RemoveComponent(hold);

            Assert.That(store.MaxVolume, Is.EqualTo(left * each).Within(1e-6));
            Assert.That(store.FreeVolume, Is.InRange(-1e-6, store.MaxVolume + 1e-6));
            Assert.That(ship.Blob<CargoStorageDB>().GetUnitsStored(steel, false) * steel.VolumePerUnit, Is.EqualTo(store.MaxVolume - store.FreeVolume).Within(1e-3));
        }
        Assert.That(_sol.GetAllEntitiesWithDataBlob<CargoCrateDB>(), Is.Not.Empty);
    }

    [Test]
    public void AShipThatLosesAShuttlebay_LosesItsRate_AndKeepsTheCargoOfADamagedHold()
    {
        var ship = NewShip();
        var cargo = ship.Blob<CargoStorageDB>();
        var bays = Parts<CargoTransferAtb>(ship);
        double each = bays[0].Design.GetAttribute<CargoTransferAtb>().TransferRate_kgs;
        Assert.That(cargo.TransferRate, Is.EqualTo(2 * each).Within(1e-9));
        double capacity = cargo.TypeStores[General].MaxVolume;
        Holds(ship)[0].HealthPercent = 0.01f;

        ship.RemoveComponent(bays[0]);

        Assert.That(cargo.TransferRate, Is.EqualTo(each).Within(1e-9));
        Assert.That(cargo.TypeStores[General].MaxVolume, Is.EqualTo(capacity));
    }

    [Test]
    public void AColonyThatLosesItsSpaceport_LosesItsTransferRateAndRange()
    {
        var cargo = _earth.Blob<CargoStorageDB>();
        var ports = Parts<CargoTransferAtb>(_earth);
        Assert.That(ports, Is.Not.Empty);
        Assert.That(cargo.TransferRate, Is.GreaterThan(CargoStorageDB.DefaultTransferRate));
        string storeType = ports[0].Design.GetAttribute<CargoStorageAtb>().StoreTypeID;
        double before = cargo.TypeStores[storeType].MaxVolume;
        Assert.That(before, Is.EqualTo(StorageSpaceProcessor.CalculatedMaxStorage(_earth.Blob<ComponentInstancesDB>())[storeType]).Within(1e-3), "its storage was counted once");

        foreach (var port in ports)
            _earth.RemoveComponent(port);

        Assert.That(cargo.TransferRate, Is.EqualTo(CargoStorageDB.DefaultTransferRate));
        Assert.That(cargo.TransferRangeDv_mps, Is.EqualTo(CargoStorageDB.DefaultTransferRangeDv_mps));
        Assert.That(cargo.TransferBays, Is.Null);
        Assert.That(cargo.TypeStores[storeType].MaxVolume, Is.EqualTo(before - ports.Sum(p => p.Design.GetAttribute<CargoStorageAtb>().MaxVolume)).Within(1e-3), "its own storage goes with it");
    }

    [Test]
    public void AColonyThatLosesAFluidTank_LosesItFromTheTankList()
    {
        var tank = Design("fluid-tank-farm");
        _earth.AddComponent(tank, 1);
        var store = _earth.Blob<CargoStorageDB>().TypeStores[FluidTanks.StoreTypeId];
        var part = Parts<CargoStorageAtb>(_earth).Single(c => c.Design == tank);
        Assert.That(store.Tanks!.Any(t => t.InstanceId == part.ID));

        _earth.RemoveComponent(part);

        Assert.That(store.Tanks!.Any(t => t.InstanceId == part.ID), Is.False);
        Assert.That(store.TankSizes, Has.Count.EqualTo(store.Tanks!.Count));
    }

    [Test]
    public void AColonyThatLosesAMine_MinesLess()
    {
        foreach (var mine in Parts<MineResourcesAtbDB>(_earth))
            _earth.RemoveComponent(mine);
        Assert.That(_earth.HasDataBlob<MiningDB>(), Is.False);

        var design = _info.ComponentDesigns["default-design-iron-mine"];
        _earth.AddComponent(design, 1);
        var one = Rates();
        _earth.AddComponent(design, 1);
        Assert.That(Rates().Values.Sum(), Is.GreaterThan(one.Values.Sum()));

        _earth.RemoveComponent(Parts<MineResourcesAtbDB>(_earth)[0]);
        Assert.That(Rates(), Is.EqualTo(one));

        Dictionary<int, long> Rates() => MiningHelper.Layers.SelectMany(l => _earth.Blob<MiningDB>().BaseRate(l)).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Sum(r => r.Value));
    }

    [Test]
    public void AColonyThatLosesItsOnlyAirfield_HasNoneLeft()
    {
        _earth.AddComponent(Design("airfield"), 1);
        Assert.That(_earth.HasDataBlob<AirfieldDB>());
        _earth.RemoveComponent(Parts<AirfieldAtb>(_earth).Single());
        Assert.That(_earth.HasDataBlob<AirfieldDB>(), Is.False);
    }

    /// <summary>The design used to drop out of the list with its first part, and with it the capacity of all the others.</summary>
    [Test]
    public void AColonyThatLosesOneOfSeveralAlike_KeepsTheOthersInfrastructure()
    {
        var instances = _earth.Blob<ComponentInstancesDB>();
        var design = instances.GetDesignsByType(typeof(InfrastructureCapacityAtb)).First(d => instances.GetNumberOfComponentsOfDesign(d.UniqueID) > 1);
        int count = instances.GetNumberOfComponentsOfDesign(design.UniqueID);

        _earth.RemoveComponent(instances.GetComponentsBySpecificDesign(design.UniqueID)[0]);

        Assert.That(instances.GetDesignsByType(typeof(InfrastructureCapacityAtb)), Does.Contain(design));
        foreach (var part in instances.GetComponentsBySpecificDesign(design.UniqueID).ToList())
            _earth.RemoveComponent(part);
        Assert.That(count, Is.GreaterThan(1));
        Assert.That(instances.GetDesignsByType(typeof(InfrastructureCapacityAtb)), Does.Not.Contain(design));
    }
}

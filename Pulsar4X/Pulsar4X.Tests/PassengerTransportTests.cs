using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// People as passenger cargo: boarding and landing keep the colony's books and the ship's hold
/// in step, and automatic migration picks who leaves and where they go.
/// </summary>
[TestFixture]
public class PassengerTransportTests
{
    [Test]
    public void Boarding_TakesPeopleOffTheColony_AndPutsThemInTheHold()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);

        long boarded = PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 400);

        Assert.That(boarded, Is.EqualTo(100));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(400));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(100));
    }

    [Test]
    public void Landing_AddsPeopleToTheColony()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 100);

        long landed = PassengerAdapter.Land(scene.Home, scene.Ship, scene.People, 100);

        Assert.That(landed, Is.EqualTo(100));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(500));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
    }

    [Test]
    public void Landing_ClampsAtCapacity_AndKeepsTheRestAboard()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100, destPopulation: 980, destCapacity: 1000);
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 100);

        long landed = PassengerAdapter.Land(scene.Dest, scene.Ship, scene.People, 100);

        Assert.That(landed, Is.EqualTo(20));
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(1000));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(80));
        Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest) + scene.Aboard(scene.Ship),
            Is.EqualTo(500 + 980), "people are conserved");
    }

    [Test]
    public void ShipWithoutPassengerCapacity_GetsNothing_AndTheColonyKeepsItsPeople()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 0);

        long boarded = PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 100);

        Assert.That(boarded, Is.EqualTo(0));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(500));
    }

    [Test]
    public void OtherFactionsColony_RefusesPeopleBothWays()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 1000);
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 10);
        scene.Ship.FactionOwnerID = scene.Other.Id;

        Assert.That(PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 10), Is.EqualTo(0));
        Assert.That(PassengerAdapter.Land(scene.Dest, scene.Ship, scene.People, 10), Is.EqualTo(0));
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(0));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(10));
    }

    [Test]
    public void LoadThroughEscrow_TakesPeopleOffTheColony_AndLandingPutsThemOnTheNewOne()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100, destPopulation: 10, destCapacity: 1000);
        scene.AtHome();

        var (primary, _) = CargoTransferOrder.CreateLoadPair(
            scene.Faction.Id, scene.Ship, scene.Home,
            new List<(ICargoable item, long amount)> { (scene.People, 60) });

        Assert.That(scene.Population(scene.Home), Is.EqualTo(440), "escrow takes them off the colony");
        Assert.That(primary.Taken(scene.People.ID), Is.EqualTo(60));

        Scene.Drain(scene.Home);
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(60));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(440), "landing, not boarding, changes the books");

        scene.AtDest();
        CargoTransferOrder.CreateUnloadPair(
            scene.Faction.Id, scene.Ship, scene.Dest,
            new List<(ICargoable item, long amount)> { (scene.People, -60) });
        Scene.Drain(scene.Dest);

        Assert.That(scene.Population(scene.Dest), Is.EqualTo(70));
        Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest) + scene.Aboard(scene.Ship),
            Is.EqualTo(510), "people are conserved");
        Assert.That(scene.SpeciesAt(scene.Dest), Is.EqualTo(scene.Species.Id));
    }

    [Test]
    public void PartialTransfer_KeepsBothSpeciesExact()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 40, destPopulation: 0, destCapacity: 1000);
        var second = scene.SecondSpecies(300);
        scene.AtHome();

        var items = new List<(ICargoable, long)>
        {
            (scene.People, 100),
            (second, 100),
        };
        var (primary, _) = CargoTransferOrder.CreateLoadPair(scene.Faction.Id, scene.Ship, scene.Home, items);

        Assert.That(primary.Taken(scene.People.ID), Is.EqualTo(40), "the berths went to the first species");
        Assert.That(primary.Taken(second.ID), Is.EqualTo(0), "the hold is full");

        Scene.Drain(scene.Home);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(40));
        Assert.That(hold.GetUnitsStored(second, false), Is.EqualTo(0));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(460));
        Assert.That(scene.Population(scene.Home, scene.SecondSpeciesEntity), Is.EqualTo(300),
            "the second species did not move");
    }

    [Test]
    public void BoardingOneSpecies_LeavesTheOtherOnTheColony()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        var second = scene.SecondSpecies(300);

        Assert.That(PassengerAdapter.Board(scene.Home, scene.Ship, second, 50), Is.EqualTo(50));
        Assert.That(PassengerAdapter.Board(scene.Home, scene.Ship, second, 500), Is.EqualTo(50),
            "the other fifty berths are all that is left");
        Assert.That(scene.Population(scene.Home), Is.EqualTo(500));
        Assert.That(scene.Population(scene.Home, scene.SecondSpeciesEntity), Is.EqualTo(200));
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(second, false), Is.EqualTo(100));
    }

    [Test]
    public void Cancel_PutsThePeopleBackOnTheColony()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        scene.AtHome();

        var (primary, _) = CargoTransferOrder.CreateLoadPair(
            scene.Faction.Id, scene.Ship, scene.Home,
            new List<(ICargoable item, long amount)> { (scene.People, 60) });
        Assert.That(scene.Population(scene.Home), Is.EqualTo(440));

        primary.Stop(scene.Ship.StarSysDateTime);

        Assert.That(scene.Population(scene.Home), Is.EqualTo(500));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
        if (!scene.Home.TryGetDataBlob<CargoStorageDB>(out var homeCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(homeCargoStorageDB.EscroItems, Is.Empty);
    }

    [Test]
    public void CrossFactionTransfer_EscrowsNothing()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        scene.Ship.FactionOwnerID = scene.Other.Id;
        scene.AtHome();

        var (primary, _) = CargoTransferOrder.CreateLoadPair(
            scene.Other.Id, scene.Ship, scene.Home,
            new List<(ICargoable item, long amount)> { (scene.People, 60) });

        Assert.That(primary.Taken(scene.People.ID), Is.EqualTo(0), "nobody was escrowed");
        Assert.That(scene.Population(scene.Home), Is.EqualTo(500));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
    }

    [Test]
    public void MotionlessShip_DoesNotStrandEscrowedPeople()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        scene.AtHome();
        if (!scene.Home.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRate = 1000;

        var (primary, _) = CargoTransferOrder.CreateLoadPair(
            scene.Faction.Id, scene.Ship, scene.Home,
            new List<(ICargoable item, long amount)> { (scene.People, 60) });
        Scene.Drain(scene.Home);

        Assert.That(scene.Population(scene.Home) + scene.Aboard(scene.Ship), Is.EqualTo(500));
    }

    [Test]
    public void MarketBuy_BoardsPeopleFromTheColonysListing()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        if (!scene.Home.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRate = 1000;
        MarketBook.SetListing(scene.Home, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            SellQuantity = 200,
            Ask = 0,
        });

        scene.AtHome();
        var action = MarketExchangeAction.Create(
            scene.Ship, scene.Home.Id, scene.People.UniqueID, MarketSide.BuyFromMarket, 40);
        Run(scene, action);

        Assert.That(action.PollFinished(), Is.True);
        Assert.That(scene.Population(scene.Home), Is.EqualTo(460));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(40));
        MarketBook.TryGet(scene.Home, scene.People.UniqueID, out var listing);
        Assert.That(listing.SellQuantity, Is.EqualTo(160));
    }

    [Test]
    public void MarketSell_LandsPeople_ClampedAtCapacity()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100, destPopulation: 990, destCapacity: 1000);
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 50);
        scene.AtDest();
        MarketBook.SetListing(scene.Dest, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            BuyQuantity = 100,
            Bid = 0,
        });
        if (!scene.Dest.TryGetDataBlob<CargoStorageDB>(out var destCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        destCargoStorageDB.TransferRate = 1000;

        var action = MarketExchangeAction.Create(
            scene.Ship, scene.Dest.Id, scene.People.UniqueID, MarketSide.SellToMarket, 50);
        Run(scene, action);

        Assert.That(scene.Population(scene.Dest), Is.EqualTo(1000));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(40));
    }

    [Test]
    public void MarketCrossFaction_WithoutTrade_RefusesColonists()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        scene.AtHome();
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 10);
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rivalInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        // Rival knows the species but trade is not granted.
        SpeciesCargo.Register(rivalInfo.Data, info.Species);
        var other = scene.Colony(scene.Other, new Vector3(1.4e11, 0, 0), 100, 1000);
        MarketBook.SetListing(other, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            BuyQuantity = 100,
            Bid = SpeciesCargo.FareCreditsPerPerson,
        });

        var action = MarketExchangeAction.Create(
            scene.Ship, other.Id, scene.People.UniqueID, MarketSide.SellToMarket, 10);
        Run(scene, action);

        Assert.That(action.PollFinished(), Is.True);
        Assert.That(action.Status, Is.EqualTo(ActionStatus.Failed));
        Assert.That(action.Details, Is.EqualTo("Trade is not mutual."));
        Assert.That(scene.Population(other), Is.EqualTo(100));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(10), "the passengers stay aboard");
    }

    [Test]
    public void MarketCrossFaction_WithTrade_LandsPeople_AndPaysTheCarrier()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100);
        scene.AtHome();
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 10);
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rivalInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Stances[scene.Other.Id] = FactionStance.Friendly;
        rivalInfo.Stances[scene.Faction.Id] = FactionStance.Friendly;
        FactionStanceRules.SetGrant(info, scene.Other.Id, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(rivalInfo, scene.Faction.Id, FactionGrants.Trade, true);
        SpeciesCargo.Register(rivalInfo.Data, info.Species);
        var other = scene.Colony(scene.Other, new Vector3(1.4e11, 0, 0), 100, 1000);
        MarketBook.SetListing(other, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            BuyQuantity = 100,
            Bid = SpeciesCargo.FareCreditsPerPerson,
            Relocation = true,
        });
        // Put the ship on the destination colony the same way MarketSell does.
        if (!scene.Ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!other.TryGetDataBlob<PositionDB>(out var otherPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        positionDB.RelativePosition = otherPositionDB.AbsolutePosition;
        if (!other.TryGetDataBlob<CargoStorageDB>(out var otherCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        otherCargoStorageDB.TransferRate = 1_000_000;
        if (!other.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRangeDv_mps = 1e12;
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.TransferRate = 1_000_000;
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB2.TransferRangeDv_mps = 1e12;
        decimal before = info.Money.GetCurrentFunds();

        var action = MarketExchangeAction.Create(
            scene.Ship, other.Id, scene.People.UniqueID, MarketSide.SellToMarket, 10);
        Run(scene, action);

        Assert.That(action.PollFinished(), Is.True);
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.Details);
        Assert.That(scene.Population(other), Is.EqualTo(110));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
        Assert.That(scene.SpeciesAt(other), Is.EqualTo(scene.Species.Id), "species preserved at the other faction");
        Assert.That(info.Money.GetCurrentFunds(), Is.EqualTo(before + SpeciesCargo.FareCreditsPerPerson * 10));
        Assert.That(rivalInfo.Money.GetCurrentFunds(), Is.EqualTo(0), "destination is not charged");
    }

    [Test]
    public void NoPassengerCapacity_ReportsTheReason_AndMovesNobody()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 0);
        scene.AtHome();
        MarketBook.SetListing(scene.Home, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            SellQuantity = 100,
            Ask = 0,
        });

        var action = MarketExchangeAction.Create(
            scene.Ship, scene.Home.Id, scene.People.UniqueID, MarketSide.BuyFromMarket, 10);
        Run(scene, action);

        Assert.That(action.PollFinished(), Is.True);
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed));
        Assert.That(action.Details, Is.EqualTo("The ship has no passenger capacity."));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(500));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
    }

    [Test]
    public void MarketLanding_ClampsAtCapacity_AndLeavesTheRestAboard()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 100, destPopulation: 990, destCapacity: 1000);
        PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 50);
        scene.AtDest();
        MarketBook.SetListing(scene.Dest, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            BuyQuantity = 50,
            Bid = 0,
        });

        var action = MarketExchangeAction.Create(
            scene.Ship, scene.Dest.Id, scene.People.UniqueID, MarketSide.SellToMarket, 50);
        Run(scene, action);

        Assert.That(action.PollFinished(), Is.True);
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(1000));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(40));
        Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest) + scene.Aboard(scene.Ship),
            Is.EqualTo(500 + 990), "people are conserved");
    }

    [Test]
    public void PassengerHoldDesign_IsBuildable_AndGivesBerths()
    {
        var scene = Scene.Build(population: 0, capacity: 1000, berths: 0);
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var mod = scene.Game.StartingGameData;
        bool buildable = info.IndustryDesigns.ContainsKey("default-design-passenger-hold");
        if (!buildable)
        {
            // A start that has not unlocked it yet still must be able to build it from the template.
            Assert.That(
                info.Data.ComponentTemplates.ContainsKey("passenger-hold")
                || info.Data.LockedComponentTemplates.ContainsKey("passenger-hold"),
                Is.True,
                "the passenger-hold template must ship with the mod");
            Assert.That(mod.ComponentDesigns.ContainsKey("default-design-passenger-hold"), Is.True,
                "the passenger-hold design must ship with the mod");
            foreach (var id in new[] { "passenger-hold", "stainless-steel", "aluminium", "plastic" })
                info.Data.Unlock(id);
            ComponentDesigner.StartResearched = true;
            try
            {
                ComponentDesignFromJson.Create(
                    scene.Faction, info.Data, mod.ComponentDesigns["default-design-passenger-hold"]);
            }
            finally
            {
                ComponentDesigner.StartResearched = false;
            }
            buildable = info.IndustryDesigns.ContainsKey("default-design-passenger-hold");
        }

        Assert.That(buildable, Is.True, "the passenger hold must reach the buildable design list");
        Assert.That(info.IndustryDesigns["default-design-passenger-hold"], Is.InstanceOf<ComponentDesign>());
        var component = (ComponentDesign)info.IndustryDesigns["default-design-passenger-hold"];
        Assert.That(component.HasAttribute<CargoStorageAtb>(), Is.True, "a hold stores something");
        var storage = component.GetAttribute<CargoStorageAtb>();
        Assert.That(storage.StoreTypeID, Is.EqualTo(SpeciesCargo.CargoType), "it stores people");
        Assert.That(storage.MaxVolume, Is.GreaterThan(0));
        Assert.That(component.ComponentMountType.HasFlag(ComponentMountType.ShipComponent), Is.True,
            "it mounts on a ship");

        // Put it on the hull. The ship is built with a hold already, so the berths add up.
        var ship = scene.Ship;
        if (!ship.HasDataBlob<ComponentInstancesDB>())
            ship.SetDataBlob(new ComponentInstancesDB());
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hull)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long were = hull.GetFreeUnitSpace(scene.People, false);
        ship.AddComponent(component, 1);
        long now = hull.GetFreeUnitSpace(scene.People, false);
        long berths = (long)(storage.MaxVolume / SpeciesCargo.VolumePerPerson);
        Assert.That(now - were, Is.EqualTo(berths), "the hold gives the berths it advertises");
        Assert.That(PassengerAdapter.Room(scene.Home, ship, scene.Species.Id), Is.GreaterThanOrEqualTo(berths));
    }

    [Test]
    public void RepeatedBoardAndLand_KeepsPeopleAndBerthsExact()
    {
        var scene = Scene.Build(population: 5000, capacity: 10000, berths: 100);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var shipStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!scene.Home.TryGetDataBlob<CargoStorageDB>(out var homeStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double shipMassEmpty = shipStore.TotalStoredMass;
        double berthVolume = shipStore.GetFreeVolume(scene.People);
        double homeMass = homeStore.TotalStoredMass;
        double homeVolume = homeStore.GetFreeVolume("general-storage");
        double perTrip = 25 * SpeciesCargo.MassPerPerson;
        Assert.That(berthVolume, Is.GreaterThan(0));

        for (int trip = 0; trip < 3; trip++)
        {
            long boarded = PassengerAdapter.Board(scene.Home, scene.Ship, scene.People, 25);
            Assert.That(boarded, Is.EqualTo(25));
            Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(25));
            // Boarding is a cargo add on the hold, so the hold's mass and volume move with it.
            Assert.That(shipStore.TotalStoredMass, Is.EqualTo(shipMassEmpty + perTrip).Within(1e-6),
                "the hold carries the mass of the people aboard");
            Assert.That(berthVolume - shipStore.GetFreeVolume(scene.People),
                Is.EqualTo(25 * SpeciesCargo.VolumePerPerson).Within(1e-6),
                "the berths taken match the people aboard");

            scene.AtDest();
            long landed = PassengerAdapter.Land(scene.Dest, scene.Ship, scene.People, 25);
            Assert.That(landed, Is.EqualTo(25));
            Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0), "landing takes them out of the hold");
            Assert.That(shipStore.TotalStoredMass, Is.EqualTo(shipMassEmpty).Within(1e-6),
                "the hold is back to its empty mass");
            Assert.That(berthVolume - shipStore.GetFreeVolume(scene.People), Is.EqualTo(0).Within(1e-6),
                "every berth is free again");

            Assert.That(homeStore.TotalStoredMass, Is.EqualTo(homeMass).Within(1e-6),
                "people are not warehouse stock, so the colony's stored mass never moves");
            Assert.That(homeStore.GetFreeVolume("general-storage"), Is.EqualTo(homeVolume).Within(1e-6),
                "the colony hold is untouched: boarding takes people off the books, not off a shelf");
            Assert.That(homeStore.GetUnitsStored(scene.People, false), Is.EqualTo(0),
                "a colony never warehouses its own people");
            Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest) + scene.Aboard(scene.Ship),
                Is.EqualTo(5000), "people are conserved over repeated trips");

            scene.AtHome();
        }

        Assert.That(scene.Population(scene.Dest), Is.EqualTo(75));
        Assert.That(scene.Population(scene.Home), Is.EqualTo(4925));
    }

    [Test]
    public void EscrowTransfer_RepeatedTrips_ConserveMassAndVolume()
    {
        var scene = Scene.Build(population: 5000, capacity: 10000, berths: 100, destPopulation: 0, destCapacity: 10000);
        if (!scene.Ship.TryGetDataBlob<CargoStorageDB>(out var shipStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!scene.Home.TryGetDataBlob<CargoStorageDB>(out var homeStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double shipMass = shipStore.TotalStoredMass;
        double berthVolume = shipStore.GetFreeVolume(scene.People);
        double homeMass = homeStore.TotalStoredMass;
        double homeVolume = homeStore.GetFreeVolume("general-storage");
        Assert.That(berthVolume, Is.GreaterThan(0));
        for (int trip = 0; trip < 3; trip++)
        {
            scene.AtHome();
            var (primary, _) = CargoTransferOrder.CreateLoadPair(
                scene.Faction.Id, scene.Ship, scene.Home,
                new List<(ICargoable item, long amount)> { (scene.People, 25) });
            Assert.That(primary.Taken(scene.People.ID), Is.EqualTo(25), "escrow took the people off the colony");
            Assert.That(scene.Population(scene.Home), Is.EqualTo(5000 - 25 * (trip + 1)));

            Scene.Drain(scene.Home);
            Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(25), "the hold took the people");
            Assert.That(scene.Population(scene.Home), Is.EqualTo(5000 - 25 * (trip + 1)));

            scene.AtDest();
            CargoTransferOrder.CreateUnloadPair(
                scene.Faction.Id, scene.Ship, scene.Dest,
                new List<(ICargoable item, long amount)> { (scene.People, -25) });
            Scene.Drain(scene.Dest);

            Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0), "the hold is empty again");
            Assert.That(shipStore.TotalStoredMass, Is.EqualTo(shipMass).Within(1e-6),
                "the ship's mass is back where it started after an escrow load and unload");
            Assert.That(berthVolume - shipStore.GetFreeVolume(scene.People), Is.EqualTo(0).Within(1e-6),
                "the ship's passenger volume is back where it started");
            Assert.That(homeStore.TotalStoredMass, Is.EqualTo(homeMass).Within(1e-6),
                "people are not warehouse stock, so the colony's stored mass never moves");
            Assert.That(homeStore.GetFreeVolume("general-storage"), Is.EqualTo(homeVolume).Within(1e-6),
                "the colony hold is untouched across escrow trips");
            Assert.That(homeStore.GetUnitsStored(scene.People, false), Is.EqualTo(0),
                "a colony never warehouses its own people");
            Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest), Is.EqualTo(5000),
                "escrow conserves people over repeated trips");
        }

        Assert.That(scene.Population(scene.Dest), Is.EqualTo(75));
        Assert.That(scene.SpeciesAt(scene.Dest), Is.EqualTo(scene.Species.Id));
    }

    [Test]
    public void Overcrowding_RefreshQueuesPassengers_AndThePassengersGoalMovesThem()
    {
        // Home is over its support, Dest (a moon of Home's world, in a ship's well reach) has room. One faction, one system.
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000, moon: true);
        Assert.That(MigrationPlanner.Crowded(scene.Home, scene.Species.Id), Is.EqualTo(200),
            "the scene really is overcrowded");

        // The daily refresh writes the passenger ledger. No market listing anywhere.
        MigrationBook.Refresh(scene.Home.Manager!);
        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        var row = colonyMigrationDB.Waiting.Single();
        Assert.That(row.DestinationId, Is.EqualTo(scene.Dest.Id), "the crowded colony's people wait for the roomy one");
        Assert.That(row.Pushed, Is.EqualTo(200));
        Assert.That(row.Voluntary, Is.EqualTo(0));
        if (!scene.Dest.TryGetDataBlob<ColonyMigrationDB>(out var destColonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(destColonyMigrationDB.Accepting, Is.EqualTo(200), "the roomy colony takes them");

        // A second pass is idempotent and does not duplicate the queue, and the market book is not touched.
        MigrationBook.Refresh(scene.Home.Manager!);
        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var homeColonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(homeColonyMigrationDB.Waiting.Single().Pushed, Is.EqualTo(200));
        if (!scene.Home.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        Assert.That(logiBaseDB.Listings, Is.Empty, "migration is not a market");
        if (!scene.Dest.TryGetDataBlob<LogiBaseDB>(out var destLogiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        Assert.That(destLogiBaseDB.Listings, Is.Empty);

        // --- The Passengers goal boards and lands them. ---
        var goal = new Goal(GoalType.Passengers);
        scene.AtHome();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Board))
            Run(scene, action);
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(100), "capped by the berths, not the queue");
        Assert.That(scene.Population(scene.Home), Is.EqualTo(1100));
        Assert.That(MigrationBook.Waiting(scene.Home, scene.Dest.Id, scene.Species.Id), Is.EqualTo(100), "boarded people leave the queue");

        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal fundsBeforeDelivery = factionInfoDB.Money.GetCurrentFunds();
        scene.AtDest();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Land))
            Run(scene, action);

        Assert.That(scene.Population(scene.Dest), Is.EqualTo(100));
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
        Assert.That(scene.SpeciesAt(scene.Dest), Is.EqualTo(scene.Species.Id), "the species is kept");
        Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest), Is.EqualTo(1200),
            "nobody is created or lost");
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionFactionInfoDB.Money.GetCurrentFunds(),
            Is.EqualTo(fundsBeforeDelivery + SpeciesCargo.FareCreditsPerPerson * 100),
            "carrier is paid the migrant fare on delivery only");

        // The next refresh counts the real excess, 100.
        MigrationBook.Refresh(scene.Home.Manager!);
        Assert.That(MigrationBook.Waiting(scene.Home, scene.Dest.Id, scene.Species.Id), Is.EqualTo(100));
    }

    [Test]
    public void PassengersAboard_StillLandAndPay_WhenTheQueueEmptiesMidTrip()
    {
        // People are aboard, then the origin is no longer crowded and the refresh empties its queue
        // while the ship is still on its way.
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000, moon: true);
        MigrationBook.Refresh(scene.Home.Manager!);
        var goal = new Goal(GoalType.Passengers);
        scene.AtHome();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Board))
            Run(scene, action);
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(100));

        scene.Population(scene.Home, null, 1000);
        MigrationBook.Refresh(scene.Home.Manager!);
        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Waiting, Is.Empty, "the queue is gone mid-trip");

        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal fundsBeforeDelivery = factionInfoDB.Money.GetCurrentFunds();
        scene.AtDest();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Land))
            Run(scene, action);
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0), "the hold is emptied at dest");
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(100));
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Money.GetCurrentFunds(),
            Is.EqualTo(fundsBeforeDelivery + SpeciesCargo.FareCreditsPerPerson * 100),
            "fare is paid on actual delivery");
    }

    [Test]
    public void Overcrowding_QueuesNobody_WhenNoColonyCanTakeThem()
    {
        // Dest is full, so there is nowhere to send anyone.
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 1000, destCapacity: 1000);

        MigrationBook.Refresh(scene.Home.Manager!);

        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Waiting, Is.Empty, "a crowded colony with no destination queues nobody");
        if (!scene.Dest.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB2)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB2.Accepting, Is.EqualTo(0));
    }

    [Test]
    public void Overcrowding_NeverQueuesPeople_ForAnotherFactionsColony_WithoutTrade()
    {
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000);
        // Make the roomy colony somebody else's, with no trade grants.
        scene.Dest.FactionOwnerID = scene.Other.Id;

        MigrationBook.Refresh(scene.Home.Manager!);

        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Waiting, Is.Empty);
        if (!scene.Dest.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB2)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB2.Accepting, Is.EqualTo(0));
    }

    [Test]
    public void Overcrowding_QueuesPeople_ForAnotherFactionsColony_WhenTradeIsMutual()
    {
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000);
        scene.Dest.FactionOwnerID = scene.Other.Id;
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rival)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        FactionStanceRules.SetGrant(info, scene.Other.Id, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(rival, scene.Faction.Id, FactionGrants.Trade, true);

        MigrationBook.Refresh(scene.Home.Manager!);

        Assert.That(MigrationBook.Waiting(scene.Home, scene.Dest.Id, scene.Species.Id), Is.EqualTo(200));
        if (!scene.Dest.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Accepting, Is.EqualTo(200));
        Assert.That(rival.Data.CargoGoods.Contains(scene.People.UniqueID), Is.True, "the destination faction resolves the species");
    }

    [Test]
    public void Overcrowding_RefreshEmptiesTheQueue_OnceTheColonyNoLongerOverflows()
    {
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000);
        MigrationBook.Refresh(scene.Home.Manager!);
        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB.Waiting, Has.Count.EqualTo(1));

        // The excess is gone (for instance they boarded and left), so nobody waits any more.
        scene.Population(scene.Home, null, 1000);
        MigrationBook.Refresh(scene.Home.Manager!);

        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB2)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB2.Waiting, Is.Empty, "the stale queue is gone");
        if (!scene.Dest.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB3)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        Assert.That(colonyMigrationDB3.Accepting, Is.EqualTo(0));
    }

    [Test]
    public void Refresh_LeavesAnOrdinaryListingForTheSameSpeciesAlone()
    {
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000);
        // A player already lists people at the origin, at a price.
        MarketBook.SetListing(scene.Home, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            SellQuantity = 7,
            Ask = 5,
        });

        MigrationBook.Refresh(scene.Home.Manager!);

        Assert.That(MarketBook.TryGet(scene.Home, scene.People.UniqueID, out var kept), Is.True);
        Assert.That(kept.Relocation, Is.False, "the refresh does not touch the book");
        Assert.That(kept.SellQuantity, Is.EqualTo(7));
        Assert.That(kept.Ask, Is.EqualTo(5));
        Assert.That(MigrationBook.Waiting(scene.Home, scene.Dest.Id, scene.Species.Id), Is.EqualTo(200),
            "the migration queue is separate from the market");
    }

    [Test]
    public void Migration_LeavesACrowdedColony_ForTheRoomiestInTheSameSystem()
    {
        var scene = Scene.Build(population: 1500, capacity: 500, berths: 100, destPopulation: 0, destCapacity: 1000);
        var fleet = scene.Fleet();
        scene.AtHome();

        var moves = MigrationPlanner.Plan(scene.Home.Manager!);

        Assert.That(moves, Has.Count.EqualTo(1));
        Assert.That(moves[0].Origin, Is.EqualTo(scene.Home));
        Assert.That(moves[0].Destination, Is.EqualTo(scene.Dest));
        Assert.That(moves[0].Fleet, Is.EqualTo(fleet));
        Assert.That(moves[0].SpeciesId, Is.EqualTo(scene.Species.Id));
        Assert.That(moves[0].Travelling, Is.EqualTo(100), "one colony's worth of room, one hold of berths");
    }

    [Test]
    public void Migration_MovesNobodyFromAColonyThatFits()
    {
        var scene = Scene.Build(population: 400, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 1000);
        scene.Fleet();
        scene.AtHome();

        Assert.That(MigrationPlanner.Plan(scene.Home.Manager!), Is.Empty);
    }

    [Test]
    public void Migration_WithoutPassengerBerths_MovesNobody()
    {
        var scene = Scene.Build(population: 1500, capacity: 500, berths: 0, destPopulation: 0, destCapacity: 1000);
        scene.Fleet(berths: 0);
        scene.AtHome();

        Assert.That(MigrationPlanner.Plan(scene.Home.Manager!), Is.Empty);
    }

    [Test]
    public void Migration_NeverCrossesFactions_WithoutTrade()
    {
        var scene = Scene.Build(population: 1500, capacity: 500, berths: 100, destPopulation: 0, destCapacity: 1000);
        scene.Dest.FactionOwnerID = scene.Other.Id;
        scene.Fleet();
        scene.AtHome();

        Assert.That(MigrationPlanner.Plan(scene.Home.Manager!), Is.Empty);
    }

    [Test]
    public void Migration_PlansAcrossFactions_WhenTradeIsMutual()
    {
        var scene = Scene.Build(population: 1500, capacity: 500, berths: 100, destPopulation: 0, destCapacity: 1000);
        scene.Dest.FactionOwnerID = scene.Other.Id;
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rival)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        FactionStanceRules.SetGrant(info, scene.Other.Id, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(rival, scene.Faction.Id, FactionGrants.Trade, true);
        scene.Fleet();
        scene.AtHome();

        var moves = MigrationPlanner.Plan(scene.Home.Manager!);
        Assert.That(moves, Is.Not.Empty);
        Assert.That(moves[0].Destination.Id, Is.EqualTo(scene.Dest.Id));
    }

    [Test]
    public void MigrationSignal_UsesTheSameSupportNumberPopulationDeathUses()
    {
        var scene = Scene.Build(population: 600, capacity: 1500, berths: 10);
        if (!scene.Home.TryGetDataBlob<ColonyLifeSupportDB>(out var colonyLifeSupportDB)) throw new KeyNotFoundException(nameof(ColonyLifeSupportDB));
        colonyLifeSupportDB.MaxPopulation = 1500;

        Assert.That(MigrationPlanner.Support(scene.Home, scene.Species), Is.EqualTo(1500));
        Assert.That(MigrationPlanner.Capacity(scene.Home, scene.Species), Is.EqualTo(1500));
        Assert.That(MigrationPlanner.Crowded(scene.Home, scene.Species.Id), Is.EqualTo(0));
        Assert.That(PassengerAdapter.Room(scene.Home, scene.Ship, scene.Species.Id), Is.EqualTo(900));

        scene.Population(scene.Home, null, 1600);
        Assert.That(MigrationPlanner.Crowded(scene.Home, scene.Species.Id), Is.EqualTo(100));

        if (!scene.Home.TryGetDataBlob<ColonyLifeSupportDB>(out var homeColonyLifeSupportDB)) throw new KeyNotFoundException(nameof(ColonyLifeSupportDB));
        homeColonyLifeSupportDB.MaxPopulation = 1300;
        Assert.That(MigrationPlanner.Room(scene.Home, scene.Species.Id), Is.EqualTo(0), "the ceiling is what makes it full");
    }

    [Test]
    public void Relocation_DoesNotUseAnOfficeSlot_AndSellableIsThePopulation()
    {
        var scene = Scene.Build(population: 500, capacity: 1000, berths: 10);
        if (!scene.Home.TryGetDataBlob<LogiBaseDB>(out var book)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        book.Capacity = 1;

        Assert.That(MarketBook.SetListing(scene.Home, new MarketListing
        {
            CargoId = "iron",
            SellQuantity = 10,
            Ask = 1,
        }), Is.True);
        Assert.That(MarketBook.SetListing(scene.Home, new MarketListing
        {
            CargoId = "copper",
            SellQuantity = 10,
            Ask = 1,
        }), Is.False, "a trade good still needs a free slot");
        Assert.That(MarketBook.SetListing(scene.Home, new MarketListing
        {
            CargoId = scene.People.UniqueID,
            SellQuantity = 40,
            Relocation = true,
        }), Is.True, "a relocation does not take an office slot");

        Assert.That(MarketBook.Sellable(scene.Home, book.Listings[scene.People.UniqueID], scene.People),
            Is.EqualTo(500));
    }

    /// <summary>
    /// Third-party carrier: Settlers (Home) send people to Rivals (Dest), and a ship of a third faction that
    /// never owned the species carries them. Both colonies are the other factions'. Trade is mutual all round.
    /// </summary>
    static (Entity Carrier, FactionInfoDB CarrierInfo) ThirdPartyCarrier(Scene scene, bool grantCarrier = true)
    {
        scene.Dest.FactionOwnerID = scene.Other.Id;
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rival)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        FactionStanceRules.SetGrant(info, scene.Other.Id, FactionGrants.Trade, true);
        FactionStanceRules.SetGrant(rival, scene.Faction.Id, FactionGrants.Trade, true);

        var carrier = FactionFactory.CreateFaction(scene.Game, "Carriers");
        if (!carrier.TryGetDataBlob<FactionInfoDB>(out var carrierInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (grantCarrier)
            GrantCarrier(scene, carrier);
        scene.Ship.FactionOwnerID = carrier.Id;
        return (carrier, carrierInfo);
    }

    static void GrantCarrier(Scene scene, Entity carrier)
    {
        if (!carrier.TryGetDataBlob<FactionInfoDB>(out var carrierInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        foreach (var party in new[] { scene.Faction, scene.Other })
        {
            if (!party.TryGetDataBlob<FactionInfoDB>(out var partyInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            FactionStanceRules.SetGrant(carrierInfo, party.Id, FactionGrants.Trade, true);
            FactionStanceRules.SetGrant(partyInfo, carrier.Id, FactionGrants.Trade, true);
        }
    }

    /// <summary>
    /// Plan a Passengers goal where the ship is, the way the agent does (the route it commits is copied onto the goal), and
    /// return the one board or land it asks for.
    /// </summary>
    static List<EntityAction> PlanPassengers(Scene scene, Goal goal, PassengerSide side)
    {
        var plan = new PassengerPlan().Plan(scene.Ship, goal, scene.Ship.StarSysDateTime);
        Assert.That(plan.Status, Is.EqualTo(GoalStatus.Active), plan.Message);
        if (!string.IsNullOrEmpty(plan.Message))
            goal.Message = plan.Message;
        if (plan.Route != null)
        {
            goal.CargoId = plan.Route.CargoId;
            goal.SourceEntityId = plan.Route.SourceEntityId;
            goal.DestEntityId = plan.Route.DestEntityId;
        }
        var exchanges = plan.Actions.OfType<PassengerExchangeAction>().ToList();
        Assert.That(exchanges, Has.Count.EqualTo(1), "one board or land in range");
        Assert.That(exchanges[0].Side, Is.EqualTo(side));
        return plan.Actions.ToList();
    }

    /// <summary>
    /// Fly a fixed-route Passengers goal from Home to Dest with the scene ship, running every exchange it asks for.
    /// Returns the funds the carrier earned.
    /// </summary>
    static decimal RunThirdPartyPassengers(Scene scene, FactionInfoDB carrierInfo)
    {
        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = scene.Home.Id, DestEntityId = scene.Dest.Id };

        scene.AtHome();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Board))
        {
            Run(scene, action);
            Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.Details);
        }

        decimal before = carrierInfo.Money.GetCurrentFunds();
        scene.AtDest();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Land))
        {
            Run(scene, action);
            Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.Details);
        }
        return carrierInfo.Money.GetCurrentFunds() - before;
    }

    [Test]
    public void ThirdPartyCarrier_CarriesAMigrationBetweenTwoOtherFactions()
    {
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000, moon: true);
        var (carrier, carrierInfo) = ThirdPartyCarrier(scene);
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rival)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        string peopleId = scene.People.UniqueID;
        Assert.That(carrierInfo.Data.CargoGoods.Contains(peopleId), Is.False, "the carrier starts not knowing the species");

        MigrationBook.Refresh(scene.Home.Manager!);

        Assert.That(MigrationBook.Waiting(scene.Home, scene.Dest.Id, scene.Species.Id), Is.EqualTo(200));
        // Origin and destination species tracking still happens, and the carrier now resolves the id too.
        if (!scene.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Data.CargoGoods.Contains(peopleId), Is.True);
        Assert.That(rival.Data.CargoGoods.Contains(peopleId), Is.True);
        Assert.That(carrierInfo.Data.CargoGoods.Contains(peopleId), Is.True,
            "the refresh registers the species with a carrier that trades with both ends");
        Assert.That(carrierInfo.Species, Does.Not.Contain(scene.Species), "a cargo definition is not species ownership");
        Assert.That(rival.Species, Does.Not.Contain(scene.Species));

        decimal earned = RunThirdPartyPassengers(scene, carrierInfo);

        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0), "everyone aboard landed");
        Assert.That(scene.Population(scene.Home), Is.EqualTo(1100));
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(100));
        Assert.That(scene.SpeciesAt(scene.Dest), Is.EqualTo(scene.Species.Id), "the species is kept at the destination");
        Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest), Is.EqualTo(1200), "nobody is created or lost");
        Assert.That(earned, Is.EqualTo(SpeciesCargo.FareCreditsPerPerson * 100), "the carrier is paid the fare on delivery");
        Assert.That(rival.Money.GetCurrentFunds(), Is.EqualTo(0), "the destination is not charged");
        Assert.That(carrierInfo.Species, Does.Not.Contain(scene.Species));
        Assert.That(scene.Ship.FactionOwnerID, Is.EqualTo(carrier.Id));
    }

    [Test]
    public void ThirdPartyCarrier_ResolvesTheSpecies_WhenTradeIsGrantedAfterTheRefresh()
    {
        // The carrier only gains trade after the ledger was written, so the refresh never registered it.
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000, moon: true);
        var (carrier, carrierInfo) = ThirdPartyCarrier(scene, grantCarrier: false);
        string peopleId = scene.People.UniqueID;

        MigrationBook.Refresh(scene.Home.Manager!);
        Assert.That(MigrationBook.Waiting(scene.Home, scene.Dest.Id, scene.Species.Id), Is.EqualTo(200));
        Assert.That(carrierInfo.Data.CargoGoods.Contains(peopleId), Is.False,
            "no trade with the ends yet, so the refresh did not register the carrier");

        GrantCarrier(scene, carrier);
        decimal earned = RunThirdPartyPassengers(scene, carrierInfo);

        Assert.That(scene.Population(scene.Home), Is.EqualTo(1100));
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(100));
        Assert.That(scene.SpeciesAt(scene.Dest), Is.EqualTo(scene.Species.Id));
        Assert.That(earned, Is.EqualTo(SpeciesCargo.FareCreditsPerPerson * 100));
        Assert.That(carrierInfo.Species, Does.Not.Contain(scene.Species));
    }

    [Test]
    public void ThirdPartyCarrier_LandsPeopleAlreadyAboard_AfterTheQueueEmpties()
    {
        var scene = Scene.Build(population: 1200, capacity: 1000, berths: 100, destPopulation: 0, destCapacity: 3000, moon: true);
        var (_, carrierInfo) = ThirdPartyCarrier(scene);
        string peopleId = scene.People.UniqueID;
        MigrationBook.Refresh(scene.Home.Manager!);

        var goal = new Goal(GoalType.Passengers) { FixedPassengerRoute = true, SourceEntityId = scene.Home.Id, DestEntityId = scene.Dest.Id };
        scene.AtHome();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Board))
            Run(scene, action);
        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(100));

        // The queue empties mid-trip, and the carrier's library is as a fresh load would leave it.
        if (!scene.Home.TryGetDataBlob<ColonyMigrationDB>(out var colonyMigrationDB)) throw new KeyNotFoundException(nameof(ColonyMigrationDB));
        colonyMigrationDB.Waiting.Clear();
        carrierInfo.Data.CargoGoods.Remove(carrierInfo.Data.CargoGoods.GetAny(peopleId)!);
        Assert.That(carrierInfo.Data.CargoGoods.Contains(peopleId), Is.False);

        decimal before = carrierInfo.Money.GetCurrentFunds();
        scene.AtDest();
        foreach (var action in PlanPassengers(scene, goal, PassengerSide.Land))
            Run(scene, action);

        Assert.That(scene.Aboard(scene.Ship), Is.EqualTo(0));
        Assert.That(scene.Population(scene.Dest), Is.EqualTo(100));
        Assert.That(scene.Population(scene.Home) + scene.Population(scene.Dest), Is.EqualTo(1200));
        Assert.That(carrierInfo.Money.GetCurrentFunds() - before, Is.EqualTo(SpeciesCargo.FareCreditsPerPerson * 100));
    }

    [Test]
    public void SpeciesEnsureKnown_IgnoresIdsThatAreNotASpecies()
    {
        var scene = Scene.Build(population: 100, capacity: 1000, berths: 100);
        if (!scene.Other.TryGetDataBlob<FactionInfoDB>(out var rival)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        int before = rival.Data.CargoGoods.GetAll().Count;

        Assert.That(SpeciesCargo.EnsureKnown(scene.Game, scene.Other.Id, scene.Home.Id.ToString()), Is.False, "a colony is not a species");
        Assert.That(SpeciesCargo.EnsureKnown(scene.Game, scene.Other.Id, "not-a-number"), Is.False);
        Assert.That(SpeciesCargo.EnsureKnown(scene.Game, scene.Other.Id, "-5"), Is.False);
        Assert.That(rival.Data.CargoGoods.GetAll().Count, Is.EqualTo(before));

        Assert.That(SpeciesCargo.EnsureKnown(scene.Game, scene.Other.Id, scene.People.UniqueID), Is.True);
        Assert.That(rival.Data.CargoGoods.GetAny(scene.People.UniqueID), Is.InstanceOf<SpeciesCargo>());
        Assert.That(rival.Species, Does.Not.Contain(scene.Species));
    }

    /// <summary>
    /// The queue binds the ship in <see cref="EntityAction.IsValidCommand"/> before
    /// <see cref="EntityAction.Execute"/>. These tests call Execute directly, so bind first.
    /// </summary>
    static void Run(Scene scene, EntityAction action)
    {
        Assert.That(action.IsValidCommand(scene.Game), Is.True, action.Name);
        action.Execute(scene.Ship.StarSysDateTime);
    }

    sealed class Scene
    {
        public Game Game = null!;
        public StarSystem System = null!;
        public Entity Faction = null!;
        public Entity Other = null!;
        public Entity Species = null!;
        public Entity Home = null!;
        public Entity Dest = null!;
        public Entity Ship = null!;
        public Entity Star = null!;
        public SpeciesCargo People = null!;

        /// <summary>Read the registered passenger definition, not a fresh object, so ids match production.</summary>
        public SpeciesCargo ResolveCargo(Entity species)
        {
            if (!Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var data = factionInfoDB.Data;
            var found = data.CargoGoods.GetAny(species.Id.ToString());
            Assert.That(found, Is.Not.Null, "the species must be registered as passenger cargo");
            return (SpeciesCargo)found!;
        }

        public long Population(Entity colony, Entity? species = null)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            int id = (species ?? Species).Id;
            return info.Population.TryGetValue(id, out var count) ? count : 0;
        }

        public void Population(Entity colony, Entity? species, long count)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            info.Population[(species ?? Species).Id] = count;
        }

        public int SpeciesAt(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            return colonyInfoDB.Population
                .Where(pair => pair.Value > 0)
                .Select(pair => pair.Key)
                .First();
        }

        public long Aboard(Entity ship)
        {
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            return cargoStorageDB.GetUnitsStored(People, false);
        }

        public Entity? SecondSpeciesEntity;

        /// <summary>The same id as <see cref="SpeciesCargo.UniqueID"/> keys the cargo definitions, so keep the one instance.</summary>
        public SpeciesCargo? SecondCargo;

        public SpeciesCargo SecondSpecies(long population)
        {
            var species = Entity.Create(Faction.Id);
            System.AddEntity(species, new List<BaseDataBlob> { new NameDB("Martians"), Habitable() });
            SecondSpeciesEntity = species;
            Population(Home, species, population);
            if (!Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.Species.Add(species);
            SpeciesCargo.Register(info.Data, info.Species);
            var cargo = (SpeciesCargo)info.Data.CargoGoods.GetAny(species.Id.ToString())!;
            SecondCargo = cargo;
            return cargo;
        }

        public void AtHome()
        {
            Place(Ship, Home);
        }

        public void AtDest()
        {
            Place(Ship, Dest);
        }

        void Place(Entity ship, Entity colony)
        {
            if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!colony.TryGetDataBlob<PositionDB>(out var colonyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            shipPositionDB.RelativePosition = colonyPositionDB.AbsolutePosition;
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            store.TransferRate = 1_000_000;
            store.TransferRangeDv_mps = 1e12;
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB.TransferRate = 1_000_000;
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            cargoStorageDB2.TransferRangeDv_mps = 1e12;
        }

        public Entity Fleet(int berths = 100)
        {
            var fleet = Entity.Create(Faction.Id);
            System.AddEntity(fleet, new List<BaseDataBlob> { new NameDB("Fleet"), new FleetDB() });
            var ship = Entity.Create(Faction.Id);
            var hold = berths > 0
                ? new CargoStorageDB(SpeciesCargo.CargoType, berths * SpeciesCargo.VolumePerPerson)
                : new CargoStorageDB("general-storage", 1000);
            System.AddEntity(ship, new List<BaseDataBlob>
            {
                new NameDB("Liner"),
                new ShipInfoDB(),
                hold,
                new PositionDB(new Vector3(1.5e11, 0, 0), Star),
                new ActionQueueDB(),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            fleetDB.AddChild(ship);
            return fleet;
        }

        /// <param name="moon">Dest is on a moon of Home's world, so the two share a well and sit inside any ship's passenger reach.</param>
        public static Scene Build(
            long population, long capacity, int berths,
            long destPopulation = 0, long destCapacity = 1000, bool moon = false)
        {
            var modLoader = new ModLoader();
            var store = new ModDataStore();
            modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
            modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
            var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
            game.Settings.EnforceSingleThread = true;

            var faction = FactionFactory.CreateFaction(game, "Settlers");
            var other = FactionFactory.CreateFaction(game, "Rivals");

            var system = new StarSystem();
            system.Initialize(game, "Migration", -1);
            system.SetActivityStateInternal(SystemActivityState.Stasis);
            // A body needs StarInfoDB to be a star; the tests below read it back by that blob.
            var star = Entity.Create();
            system.AddEntity(star, new List<BaseDataBlob>
            {
                new NameDB("Star"),
                new StarInfoDB(),
                new PositionDB(Vector3.Zero),
                MassVolumeDB.NewFromMassAndRadius_m(1.989e30, 6.96342e8),
            });

            var species = Entity.Create(faction.Id);
            system.AddEntity(species, new List<BaseDataBlob> { new NameDB("Humans"), Habitable() });

            var scene = new Scene
            {
                Game = game,
                System = system,
                Faction = faction,
                Other = other,
                Species = species,
                Star = star,
            };
            // Registration is production behaviour: a faction registers its own species.
            // The people are looked up from that registry, the same way a market or an order does.
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            info.Species.Add(species);
            SpeciesCargo.Register(info.Data, info.Species);
            scene.People = scene.ResolveCargo(species);

            scene.Home = scene.Colony(faction, new Vector3(1.496e11, 0, 0), population, capacity);
            scene.Dest = moon
                ? scene.Colony(faction, new Vector3(1.496e11 + 3.844e8, 0, 0), destPopulation, destCapacity,
                    (scene.Home.TryGetDataBlob<ColonyInfoDB>(out var homeColonyInfoDB) ? homeColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity)
                : scene.Colony(faction, new Vector3(2.28e11, 0, 0), destPopulation, destCapacity);

            var ship = Entity.Create(faction.Id);
            var hold = berths > 0
                ? new CargoStorageDB(SpeciesCargo.CargoType, berths * SpeciesCargo.VolumePerPerson)
                : new CargoStorageDB("general-storage", 1000);
            system.AddEntity(ship, new List<BaseDataBlob>
            {
                new NameDB("Ferry"),
                new ShipInfoDB(),
                hold,
                new PositionDB(new Vector3(5e11, 0, 0), star),
                new ActionQueueDB(),
                MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            });
            scene.Ship = ship;
            return scene;
        }

        public Entity Colony(Entity owner, Vector3 at, long population, long capacity, Entity? moonOf = null)
        {
            var star = Star;
            var planet = Entity.Create();
            var planetPosition = moonOf == null
                ? new PositionDB(at, star)
                : new PositionDB(at - (moonOf.TryGetDataBlob<PositionDB>(out var moonOfPositionDB) ? moonOfPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition, moonOf);
            System.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB("Body"),
                Habitable(),
                // Cargo transfer reads the day length for a colony's orbital speed. No orbit blob:
                // a missing orbit stays a comfortable world, so support is still the infrastructure.
                new SystemBodyInfoDB
                {
                    Gravity = 9.8,
                    BaseTemperature = 15,
                    LengthOfDay = TimeSpan.FromDays(1),
                },
                planetPosition,
                MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
            });

            var colony = Entity.Create(owner.Id);
            var info = new ColonyInfoDB { PlanetEntity = planet };
            if (population > 0)
                info.Population[Species.Id] = population;
            System.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB("Colony"),
                info,
                new ColonyLifeSupportDB { MaxPopulation = capacity },
                new CargoStorageDB("general-storage", 1000),
                new ComponentInstancesDB(),
                new PositionDB(at, star),
                MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
                new ActionQueueDB(),
                // A market book for the market tests. Migration itself needs none.
                new LogiBaseDB { Capacity = 8 },
                new GoalsDB(),
            });
            colony.AddComponent(Support(capacity));
            return colony;
        }

        /// <summary>A species adapted to the test body: 9.8 m/s^2, 1 atm, 15 C, no toxic gases.</summary>
        static SpeciesDB Habitable()
        {
            return new SpeciesDB(9.8, 1.0, 15.0, 1.0, 0.1, 10.0, 15.0, -100.0, 100.0);
        }

        static ComponentDesign Support(long capacity)
        {
            var design = new ComponentDesign
            {
                UniqueID = "test-infrastructure-" + capacity,
                Name = "Infrastructure",
                CargoTypeID = "general-storage",
                VolumePerUnit = 1,
                MassPerUnit = 1,
                Density = 1,
            };
            design.AttributesByType[typeof(PopulationSupportAtbDB)] = new PopulationSupportAtbDB(capacity);
            return design;
        }

        public static void Drain(Entity holder)
        {
            if (!holder.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            store.TransferRate = 1_000_000;
            // CreateLoadPair escrows without running the order, so nothing replaces the blob.
            // A finished trip leaves the old CargoTransferDB in place. Bind the open escrow,
            // the way CargoTransferOrder.Execute does when the next order starts.
            CargoTransferDataDB? data = null;
            foreach (var item in store.EscroItems)
            {
                if (!Cleared(item))
                    data = item;
            }
            Assert.That(data, Is.Not.Null, "escrow was not opened");
            var blob = new CargoTransferDB(data!);
            blob.ParentStorageDB = store;
            holder.SetDataBlob(blob);
            var processor = new CargoTransferProcessor();
            for (int i = 0; i < 8; i++)
            {
                processor.ProcessEntity(blob, 10);
                if (Empty(blob))
                {
                    holder.RemoveDataBlob<CargoTransferDB>();
                    return;
                }
            }
            Assert.That(Empty(blob), Is.True, "transfer escrow did not clear");
        }

        static bool Cleared(CargoTransferDataDB data)
        {
            foreach (var tup in data.EscroHeldInPrimary)
            {
                if (tup.count > 0)
                    return false;
            }
            foreach (var tup in data.EscroHeldInSecondary)
            {
                if (tup.count > 0)
                    return false;
            }
            return true;
        }

        static bool Empty(CargoTransferDB blob)
        {
            foreach (var tup in blob.TransferData!.EscroHeldInPrimary)
            {
                if (tup.count > 0)
                    return false;
            }
            foreach (var tup in blob.TransferData.EscroHeldInSecondary)
            {
                if (tup.count > 0)
                    return false;
            }
            return true;
        }
    }
}

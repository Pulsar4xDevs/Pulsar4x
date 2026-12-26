using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-293: Passenger Quarters (passenger-hold) and the passenger cargo type (passenger-storage) start unlocked in the
/// Early Tech Start, as they do in the Warp Tech Start, so colonists can be carried to Luna and dropped there.
/// </summary>
[TestFixture]
public class PassengerQuartersStartTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    StarSystem _sol = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        (_game, _faction) = (created.Value.game, created.Value.faction);
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_sol, name);

    [Test]
    public void EarlyTechStart_UnlocksPassengerQuarters_AndItsDesign()
    {
        Assert.That(_game.StartingGameData.ScenarioNamespace, Is.EqualTo("Pulsar4x.Scenario.EarlyTech"));
        Assert.That(_info.Data.ComponentTemplates.ContainsKey("passenger-hold"), Is.True, "Passenger Quarters is designable from the start");
        Assert.That(_info.Data.LockedComponentTemplates.ContainsKey("passenger-hold"), Is.False);
        Assert.That(_info.Data.CargoTypes.ContainsKey("passenger-storage"), Is.True, "the passenger cargo type is unlocked");
        Assert.That(_info.Data.LockedCargoTypes.ContainsKey("passenger-storage"), Is.False);
        Assert.That(_info.ComponentDesigns.ContainsKey("default-design-passenger-hold"), Is.True, "Passenger Quarters 100 is a starting design");
        Assert.That(_info.IndustryDesigns.ContainsKey("default-design-passenger-hold"), Is.True, "and it can be built");
    }

    [Test]
    public void PassengerQuarters_LoadColonistsAtEarth_AndDropThemOnLuna()
    {
        var hold = _info.ComponentDesigns["default-design-passenger-hold"];
        var starshipDesign = _info.ShipDesigns["early-ship-design-starship"];
        starshipDesign.GetOrCreateLayout(_game.StartingGameData);
        var earth = Body("Earth");
        var luna = Body("Luna");
        var earthColony = _info.Colonies.First(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == earth);

        if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var ship = ShipFactory.CreateShip(starshipDesign, _faction,
            new Vector3(massVolumeDB.RadiusInM + 300_000, 0, 0), earth, "Pax Starship");
        var people = (SpeciesCargo)_info.Data.CargoGoods.GetAny(_info.Species[0].Id.ToString())!;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double before = store.GetFreeVolume(people);
        ship.AddComponent(hold, 1);
        Assert.That(store.GetFreeVolume(people) - before, Is.GreaterThanOrEqualTo(100 * SpeciesCargo.VolumePerPerson - 1e-6),
            "the Passenger Quarters give 100 berths");

        long population = Workforce.PopulationOf(earthColony);
        long boarded = PassengerAdapter.Board(earthColony, ship, people, 20);
        Assert.That(boarded, Is.EqualTo(20), "colonists board at Earth");
        Assert.That(Workforce.PopulationOf(earthColony), Is.EqualTo(population - 20));
        Assert.That(store.GetUnitsStored(people, false), Is.EqualTo(20));

        // Over Luna: a bare colony with habitat room and no Spaceport.
        var colony = ColonyFactory.CreateColony(_faction, _info.Species[0], luna, 0);
        const string lunaInfra = "default-design-infrastructure-luna";
        if (!_info.ComponentDesigns.TryGetValue(lunaInfra, out var infra))
        {
            _info.Data.Unlock("tech-infra-gravity-min-extension");
            _info.Data.IncrementTechLevel("tech-infra-gravity-min-extension");
            infra = ComponentDesignFromJson.Create(_faction, _info.Data, _game.StartingGameData.ComponentDesigns[lunaInfra]);
        }
        colony.AddComponent(infra, 10);
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        positionDB.SetParent(luna);
        if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!luna.TryGetDataBlob<MassVolumeDB>(out var lunaMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        shipPositionDB.RelativePosition = new Vector3(lunaMassVolumeDB.RadiusInM + 100_000, 0, 0);
        // On a Luna orbit too: SurfaceLaunch.LegOf reads an orbiting ship's height from its OrbitDB, which still circled Earth.
        ship.SetDataBlob(OrbitDB.FromPosition(luna, ship, ship.StarSysDateTime));
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(0), "no shuttle way down without a Spaceport");
        string blocked = SurfaceLaunch.BlockedReason(ship, colony, _faction.Id)!;
        Assert.That(DropPods.TransferRejection(ship, colony, new ICargoable[] { people }, blocked, _faction.Id), Is.Null, "drop pods take the colonists");
        long room = PassengerAdapter.Room(colony, ship, _info.Species[0].Id);
        Assert.That(room, Is.GreaterThanOrEqualTo(20), "Luna has habitat room");

        var data = new CargoTransferDataDB(ship, colony, new List<(ICargoable, long)> { (people, -20) });
        foreach (var end in new[] { ship, colony })
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = cargoStorageDB });
        }
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < 3600; t += 60)
        {
            if (!ship.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(cargoTransferDB, 60);
            if (!colony.TryGetDataBlob<CargoTransferDB>(out var colonyCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(colonyCargoTransferDB, 60);
        }
        Assert.That(Workforce.PopulationOf(colony), Is.EqualTo(20), "the colonists land on Luna");
        Assert.That(store.GetUnitsStored(people, false), Is.EqualTo(0));
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        Assert.That(dropPodLandingsDB.Landings.Single().People, Is.True);
    }
}

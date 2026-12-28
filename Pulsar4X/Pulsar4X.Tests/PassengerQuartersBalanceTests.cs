using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Passenger Quarters (passenger-hold) next to Crew Quarters: a passenger berth is four fifths of a crew berth in mass
/// and volume (about 100 kg and 10 m^3 at 100 berths), and each passenger aboard draws life support like a crew member.
/// </summary>
[TestFixture]
public class PassengerQuartersBalanceTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    StarSystem _sol = null!;
    int _designs;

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

    ComponentDesign Design(string templateId, double berths)
    {
        _info.Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-balance-" + (++_designs),
            Name = templateId,
            TemplateId = templateId,
            Properties = new List<ComponentDesignBlueprint.Property> { new() { Key = "Berths", Value = new JValue(berths) } },
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, _info.Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    [TestCase(10)]
    [TestCase(100)]
    [TestCase(1000)]
    public void PassengerBerths_AreFourFifthsOfACrewBerth(int berths)
    {
        var passengers = Design("passenger-hold", berths);
        var crew = Design("crew-quarters", berths);
        double massPer = passengers.MassPerUnit / (double)berths;
        double volumePer = passengers.VolumePerUnit / berths;
        TestContext.Out.WriteLine($"{berths} berths: passengers {massPer:0.#} kg {volumePer:0.##} m3 a berth; crew {crew.MassPerUnit / (double)berths:0.#} kg {crew.VolumePerUnit / berths:0.##} m3 a berth");

        Assert.That(passengers.MassPerUnit / (double)crew.MassPerUnit, Is.EqualTo(0.8).Within(0.01), "mass: four fifths of crew quarters");
        Assert.That(passengers.VolumePerUnit / crew.VolumePerUnit, Is.EqualTo(0.8).Within(0.01), "volume: four fifths of crew quarters");
        Assert.That(passengers.VolumePerUnit, Is.EqualTo(passengers.MassPerUnit * 0.1).Within(1), "volume is mass x 0.1, like crew quarters");
        Assert.That(massPer, Is.InRange(50, 150), "about 100 kg a berth");
        Assert.That(volumePer, Is.InRange(5, 15), "about 10 m^3 a berth");
        Assert.That(passengers.CreditCost / (double)crew.CreditCost, Is.EqualTo(0.8).Within(0.02), "credits follow mass like crew quarters");

        double factor = CrewTech.LifeSupportFactor(_info.Data);
        Assert.That(passengers.DisplayProperties["Life Support at Full Berths"], Is.EqualTo(berths * factor).Within(1e-6),
            "1 kW a passenger x the life-support factor, as crew quarters show");
        Assert.That(passengers.DisplayProperties["Life Support at Full Berths"],
            Is.EqualTo(crew.DisplayProperties["Life Support at Full Berths"]).Within(1e-6));
    }

    [Test]
    public void StockPassengerQuarters100_IsAboutTenTonnesAndAThousandCubicMetres()
    {
        var hold = _info.ComponentDesigns["default-design-passenger-hold"];
        Assert.That(hold.MassPerUnit, Is.InRange(9900, 10100));
        Assert.That(hold.VolumePerUnit, Is.InRange(990, 1010));
    }

    [Test]
    public void PassengersInTheHold_DrawLifeSupport()
    {
        var hold = _info.ComponentDesigns["default-design-passenger-hold"];
        var starshipDesign = _info.ShipDesigns["early-ship-design-starship"];
        starshipDesign.GetOrCreateLayout(_game.StartingGameData);
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        var earthColony = _info.Colonies.First(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == earth);
        if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var ship = ShipFactory.CreateShip(starshipDesign, _faction,
            new Vector3(massVolumeDB.RadiusInM + 300_000, 0, 0), earth, "Pax Starship");
        ship.AddComponent(hold, 1);
        Assert.That(ship.HasDataBlob<EnergyGenAbilityDB>(), Is.True, "the starship has a plant to book life support on");
        var people = (SpeciesCargo)_info.Data.CargoGoods.GetAny(_info.Species[0].Id.ToString())!;

        double crewOnly = ShipCrew.LifeSupport(ship);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double demandBefore = energyGenAbilityDB.Demand;
        double perPerson = ShipCrew.KWPerCrew(ship);

        Assert.That(PassengerAdapter.Board(earthColony, ship, people, 20), Is.EqualTo(20));
        Assert.That(ShipCrew.PassengersAboard(ship), Is.EqualTo(20));
        Assert.That(ShipCrew.LifeSupport(ship), Is.EqualTo(crewOnly + 20 * perPerson).Within(1e-9), "20 passengers draw life support");
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var shipEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(shipEnergyGenAbilityDB.Demand, Is.EqualTo(demandBefore + 20 * perPerson).Within(1e-9),
            "booked into the plant's must-run demand");

        // Back down to Earth by the shuttles: escrow takes them off the ship, landing puts them on the colony.
        var data = new CargoTransferDataDB(ship, earthColony, new List<(ICargoable, long)> { (people, -20) });
        Assert.That(ShipCrew.LifeSupport(ship), Is.EqualTo(crewOnly).Within(1e-9), "people in the shuttles left the ship's life support");
        data.ReturnEscrow();
        Assert.That(ShipCrew.LifeSupport(ship), Is.EqualTo(crewOnly + 20 * perPerson).Within(1e-9), "a cancelled landing puts them back on it");

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.RemoveCargoByUnit(people, 20), Is.EqualTo(20));
        Assert.That(ShipCrew.LifeSupport(ship), Is.EqualTo(crewOnly).Within(1e-9), "no passengers, crew only");
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB2)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB2.Demand, Is.EqualTo(demandBefore).Within(1e-9));
    }
}

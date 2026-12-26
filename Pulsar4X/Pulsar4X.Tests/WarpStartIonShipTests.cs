using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Testing-scenario low-thrust test ships: the Ion Test Ship and Plasma Test Ship begin in a running game
/// with enough delta-v for an Earth-Mars round trip.
/// </summary>
[TestFixture]
public class WarpStartIonShipTests
{
    private const string BaseMod = "Pulsar4x";
    private const string TestingScenario = "Pulsar4x.Scenario.Testing";
    private const double MinDeltaV = 20000;
    private const double MaxDeltaV = 30000;

    private static ModsState.ModMetaData Mod(string name)
        => ModsState.AvailableMods.Single(m => m.Mod.ModName == name);

    private static List<string> TickedPaths(params string[] names) => names.Select(n => Mod(n).Path).ToList();

    private static (Game game, Entity faction) StartTesting()
    {
        ModsState.RefreshModsList("Data");
        var paths = TickedPaths(BaseMod);
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), TestingScenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: paths,
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.Species.First().Id,
            ColonyId: catalog.Colonies.First().Id,
            SystemId: systems.First().Id,
            BodyId: systems.First().StartingBodies.First().Id,
            EnabledSystems: systems.Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return (result!.Value.game, result.Value.faction);
    }

    private static Entity ShipNamed(Game game, Entity faction, string name)
        => game.Systems
            .SelectMany(system => system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(ship => ship.FactionOwnerID == faction.Id && (ship.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(faction.Id) == name);

    private static void AssertLowThrustStats(Entity ship, string label, string designId, string engineTemplate, int engineCount, double minKw, double ve, double thrust)
    {
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var design = shipInfoDB.Design;
        Assert.That(design.UniqueID, Is.EqualTo(designId));
        Assert.That(design.Components.Where(c => c.design.TemplateID == engineTemplate).Sum(c => c.count), Is.EqualTo(engineCount), engineTemplate);

        if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDb)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double accel = thrustDb.ThrustInNewtons / mass.MassTotal;
        double handDv = thrustDb.ExhaustVelocity * Math.Log(mass.MassTotal / mass.MassDry);

        var line = $"{label}: dry={mass.MassDry:F1} kg wet={mass.MassTotal:F1} kg fuelType={thrustDb.FuelType} totalFuel={thrustDb.TotalFuel_kg:F1} kg engineDv={thrustDb.DeltaV:F1} m/s handDv={handDv:F1} m/s thrust={thrustDb.ThrustInNewtons:F2} N ve={thrustDb.ExhaustVelocity:F0} accel={accel:E3} m/s^2 reactor={power.TotalOutputMax:F1} kW";
        TestContext.Out.WriteLine(line);
        Console.WriteLine(line);

        Assert.That(power.TotalOutputMax, Is.GreaterThanOrEqualTo(minKw), $"reactor {power.TotalOutputMax} kW");
        Assert.That(thrustDb.ExhaustVelocity, Is.EqualTo(ve).Within(1));
        Assert.That(thrustDb.ThrustInNewtons, Is.EqualTo(thrust).Within(1));
        Assert.That(thrustDb.TotalFuel_kg, Is.GreaterThan(0), "starting propellant should be counted as fuel");
        Assert.That(mass.MassTotal, Is.EqualTo(mass.MassDry + thrustDb.TotalFuel_kg).Within(1), "wet mass should be dry plus usable fuel");
        Assert.That(thrustDb.DeltaV, Is.EqualTo(handDv).Within(1), "engine DeltaV should match ve*ln(wet/dry)");
        Assert.That(thrustDb.DeltaV, Is.InRange(MinDeltaV, MaxDeltaV), $"engine DeltaV {thrustDb.DeltaV} m/s");
    }

    [Test]
    public void NewGameWithTestingScenario_HasAnIonTestShipWithA46MWReactor()
    {
        var (game, faction) = StartTesting();
        var ship = ShipNamed(game, faction, "Ion Test Ship");
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipShipInfoDB.Design.Components.Any(c => c.design.UniqueID == "default-design-reactor-280t"), Is.True);
        AssertLowThrustStats(ship, "ION", "default-ship-design-ion-test", "ion-engine", 2, 9142, 40000, 320);
    }

    [Test]
    public void NewGameWithTestingScenario_IonTestShip_SurvivesSaveAndLoad()
    {
        var (game, faction) = StartTesting();
        var before = ShipNamed(game, faction, "Ion Test Ship");
        if (!before.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        var beforeKw = energyGenAbilityDB.TotalOutputMax;
        if (!before.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        var beforeThrust = newtonThrustAbilityDB.ThrustInNewtons;
        if (!before.TryGetDataBlob<NewtonThrustAbilityDB>(out var beforeNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        var beforeVe = beforeNewtonThrustAbilityDB.ExhaustVelocity;
        if (!before.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        var beforeDv = newtonThrustAbilityDB2.DeltaV;
        if (!before.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var beforeDry = massVolumeDB.MassDry;
        if (!before.TryGetDataBlob<MassVolumeDB>(out var beforeMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var beforeWet = beforeMassVolumeDB.MassTotal;

        var json = Game.Save(game);
        var loaded = Game.Load(json);
        var loadedFaction = loaded.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == (faction.TryGetDataBlob<NameDB>(out var factionNameDB) ? factionNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName);
        var after = ShipNamed(loaded, loadedFaction, "Ion Test Ship");

        if (!after.TryGetDataBlob<ShipInfoDB>(out var afterShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(afterShipInfoDB.Design.UniqueID, Is.EqualTo("default-ship-design-ion-test"));
        if (!after.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design.Components.Where(c => c.design.TemplateID == "ion-engine").Sum(c => c.count), Is.EqualTo(2));
        if (!after.TryGetDataBlob<EnergyGenAbilityDB>(out var afterEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(afterEnergyGenAbilityDB.TotalOutputMax, Is.EqualTo(beforeKw));
        if (!after.TryGetDataBlob<NewtonThrustAbilityDB>(out var afterNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(afterNewtonThrustAbilityDB.ThrustInNewtons, Is.EqualTo(beforeThrust));
        if (!after.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB3)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB3.ExhaustVelocity, Is.EqualTo(beforeVe));
        if (!after.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB4)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB4.DeltaV, Is.EqualTo(beforeDv).Within(1));
        if (!after.TryGetDataBlob<MassVolumeDB>(out var afterMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(afterMassVolumeDB.MassDry, Is.EqualTo(beforeDry));
        if (!after.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(massVolumeDB2.MassTotal, Is.EqualTo(beforeWet));
        if (!after.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB5)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB5.DeltaV, Is.InRange(MinDeltaV, MaxDeltaV));
    }

    [Test]
    public void NewGameWithTestingScenario_HasAPlasmaTestShip()
    {
        var (game, faction) = StartTesting();
        var ship = ShipNamed(game, faction, "Plasma Test Ship");
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design.Components.Where(c => c.design.UniqueID == "default-design-reactor-445t").Sum(c => c.count), Is.EqualTo(2));
        AssertLowThrustStats(ship, "PLASMA", "default-ship-design-plasma-test", "plasma-engine", 2, 33334, 50000, 800);
    }
}

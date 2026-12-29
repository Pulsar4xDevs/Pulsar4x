using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-352: a colony's Spaceport burns its launch fuel for the cargo it moves between the ground and orbit, by the rocket equation at
/// the fuel's exhaust velocity: the climb and the Hohmann up; down, only the deorbit burn where the air brakes (Earth), a powered
/// landing where there is none (Luna). The fuel is picked for the colony (the Production tab's command) and its pads follow.
/// </summary>
[TestFixture]
public class SpaceportFuelTests
{
    Game _game = null!;
    ModDataStore _store = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;

    static readonly TestCargoItem Iron = new() { ID = 9301, UniqueID = "port-iron", Name = "Iron", CargoTypeID = "general-storage", MassPerUnit = 1, VolumePerUnit = 0.001 };

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    ICargoable Fuel(string id) => (Data.CargoGoods.GetAny(id) ?? Data.LockedCargoGoods.GetAny(id))!;

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _game.Settings.EnforceSingleThread = true;
        _faction = FactionFactory.CreateBasicFaction(_game, "Port", "PRT", 0);
        _faction.FactionOwnerID = _faction.Id;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    /// <summary>A colony on <paramref name="bodyName"/> with a Spaceport (55 kg/s to 14 km/s) and <paramref name="fuelKg"/> of each launch fuel, and a ship 300 km up.</summary>
    (Entity colony, Entity ship) ColonyAndShip(string bodyName, double fuelKg)
    {
        var body = NameLookup.GetFirstEntityWithName(_sol, bodyName);
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;

        var ground = new CargoStorageDB("general-storage", 1e6);
        ground.TypeStores.Add("fuel-storage", new TypeStore(1e7));
        ground.SetTransferBays(new List<TransferBay> { new(55.0, 14000.0) });
        var colony = Entity.Create();
        _sol.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), body), ground, new PositionDB(new Vector3(radius, 0, 0), body),
            new NameDB(bodyName + " Port"), new ComponentInstancesDB(), new MassVolumeDB(), new ActionQueueDB(),
        });
        colony.FactionOwnerID = _faction.Id;
        foreach (var id in LaunchComplexAtb.AllowedLaunchFuels)
            if (fuelKg > 0)
                CargoTransferProcessor.AddRemoveCargoMass(colony, Fuel(id), fuelKg);

        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(new List<TransferBay> { new(0.001, 1.0) });
        var ship = Entity.Create();
        _sol.AddEntity(ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(radius + 300_000, 0, 0), body), new MassVolumeDB { MassDry = 10000 }, new NameDB("Freighter"),
            new ActionQueueDB(),
        });
        ship.FactionOwnerID = _faction.Id;
        return (colony, ship);
    }

    double FuelKg(Entity colony, string id) => (colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetMassStored(Fuel(id), false);

    /// <summary>Moves <paramref name="units"/> of iron from <paramref name="from"/> to <paramref name="to"/> through the processor on both ends.</summary>
    static void Transfer(Entity from, Entity to, long units, int seconds)
    {
        var data = new CargoTransferDataDB(from, to, new List<(ICargoable, long)> { (Iron, -units) });
        var ends = new[] { from, to };
        foreach (var end in ends)
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var endCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = endCargoStorageDB });
        }
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < seconds; t += 60)
            foreach (var end in ends)
            {
                if (!end.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
                processor.ProcessEntity(cargoTransferDB, 60);
            }
    }

    [Test]
    public void FuelPerKg_IsTheRocketEquation()
    {
        Assert.That(SpaceportFuel.FuelPerKg(0, 3510), Is.EqualTo(0));
        Assert.That(SpaceportFuel.FuelPerKg(3510 * Math.Log(2), 3510), Is.EqualTo(1).Within(1e-9), "a mass ratio of 2: a kg of fuel a kg");
        Assert.That(SpaceportFuel.FuelPerKg(9400, 3510), Is.EqualTo(Math.Exp(9400 / 3510.0) - 1).Within(1e-9));
        Assert.That(SpaceportFuel.FuelPerKg(9400, 4462), Is.LessThan(SpaceportFuel.FuelPerKg(9400, 3510)), "hydrolox burns less than RP-1");
    }

    [Test]
    public void ExhaustVelocity_ComesFromTheFuelsMaterial()
    {
        var (colony, _) = ColonyAndShip("Earth", 0);
        Assert.That(SpaceportFuel.ExhaustVelocity_mps(colony, "rp-1"), Is.EqualTo(3510));
        Assert.That(SpaceportFuel.ExhaustVelocity_mps(colony, "methalox"), Is.EqualTo(3615));
        Assert.That(SpaceportFuel.ExhaustVelocity_mps(colony, "hydrolox"), Is.EqualTo(4462));
    }

    [Test]
    public void LowOrbitLegs_EarthAerobrakesDown_LunaLandsPowered()
    {
        var earth = NameLookup.GetFirstEntityWithName(_sol, "Earth");
        var luna = NameLookup.GetFirstEntityWithName(_sol, "Luna");
        var (earthUp, earthDown) = SpaceportFuel.LowOrbitDv_mps(earth);
        var (lunaUp, lunaDown) = SpaceportFuel.LowOrbitDv_mps(luna);
        Assert.That(earthUp, Is.InRange(9000, 11000), "the climb through the air and the Hohmann to low orbit");
        Assert.That(earthDown, Is.LessThan(500), "only the deorbit burn: the air brakes the rest");
        Assert.That(SpaceportFuel.LandingDv_mps(earth), Is.EqualTo(0));
        Assert.That(lunaUp, Is.InRange(1500, 2500));
        Assert.That(lunaDown, Is.EqualTo(lunaUp).Within(1e-6), "no air: a powered landing, the climb backwards");
    }

    [Test]
    public void LiftingCargoOffEarth_BurnsLaunchFuel_ByTheRocketEquation()
    {
        var (earth, ship) = ColonyAndShip("Earth", 1e6);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var earthCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        earthCargoStorageDB.AddCargoByUnit(Iron, 1000);
        double rp1 = FuelKg(earth, "rp-1"), methalox = FuelKg(earth, "methalox");

        Transfer(earth, ship, 1000, 3600);

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.GetUnitsStored(Iron, false), Is.EqualTo(1000), "the iron went up");
        var leg = SurfaceLaunch.LegOf(earth, ship);
        double expected = 1000 * SpaceportFuel.FuelPerKg(SpaceportFuel.UpDv_mps(leg), 3510);
        Assert.That(expected, Is.GreaterThan(10_000), "over ten kg of RP-1 a kg off Earth");
        Assert.That(rp1 - FuelKg(earth, "rp-1"), Is.EqualTo(expected).Within(1), "RP-1, the colony's default launch fuel, paid for the climb");
        Assert.That(FuelKg(earth, "methalox"), Is.EqualTo(methalox), "no other fuel");
    }

    [Test]
    public void WithoutLaunchFuel_CargoWaitsOnTheGround_AndGoesWhenFuelComes()
    {
        var (earth, ship) = ColonyAndShip("Earth", 0);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(Iron, 100);
        Transfer(earth, ship, 100, 3600);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(Iron, false), Is.EqualTo(0), "nothing to burn: nothing goes up");

        CargoTransferProcessor.AddRemoveCargoMass(earth, Fuel("rp-1"), 1e5);
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < 600; t += 60)
            foreach (var end in new[] { earth, ship })
            {
                if (!end.TryGetDataBlob<CargoTransferDB>(out var endCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
                processor.ProcessEntity(endCargoTransferDB, 60);
            }
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB3)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB3.GetUnitsStored(Iron, false), Is.EqualTo(100));
    }

    [Test]
    public void LandingOnEarth_IsCheap_LandingOnLuna_PaysAPoweredLanding()
    {
        var (earth, earthShip) = ColonyAndShip("Earth", 1e6);
        if (!earthShip.TryGetDataBlob<CargoStorageDB>(out var earthShipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        earthShipCargoStorageDB.AddCargoByUnit(Iron, 1000);
        double before = FuelKg(earth, "rp-1");
        Transfer(earthShip, earth, 1000, 3600);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(Iron, false), Is.EqualTo(1000));
        var earthLeg = SurfaceLaunch.LegOf(earthShip, earth);
        double earthBurn = before - FuelKg(earth, "rp-1");
        Assert.That(earthBurn, Is.EqualTo(1000 * SpaceportFuel.FuelPerKg(earthLeg.DeorbitDv_mps, 3510)).Within(1), "the deorbit burn only");
        Assert.That(earthBurn, Is.LessThan(100), "aerobraking: under a tenth of a kg a kg");

        var (luna, lunaShip) = ColonyAndShip("Luna", 1e6);
        if (!lunaShip.TryGetDataBlob<CargoStorageDB>(out var lunaShipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        lunaShipCargoStorageDB.AddCargoByUnit(Iron, 1000);
        before = FuelKg(luna, "rp-1");
        Transfer(lunaShip, luna, 1000, 3600);
        var lunaLeg = SurfaceLaunch.LegOf(lunaShip, luna);
        double lunaBurn = before - FuelKg(luna, "rp-1");
        Assert.That(lunaBurn, Is.EqualTo(1000 * SpaceportFuel.FuelPerKg(lunaLeg.Dv_mps, 3510)).Within(1), "a powered landing");
        Assert.That(lunaBurn, Is.GreaterThan(10 * earthBurn));
    }

    // The Spaceport's look: a runway unless picked (what a save from before loads with), kept by a copy, only its owner's to pick, and
    // nothing to the cargo it moves or the fuel that takes.
    [Test]
    public void TheSpaceportsStyle_IsPickedByItsOwner_AndIsOnlyLooks()
    {
        var (earth, ship) = ColonyAndShip("Earth", 1e6);
        Assert.That(earth.TryGetDataBlob<ColonyInfoDB>(out var info), Is.True);
        Assert.That(earth.TryGetDataBlob<CargoStorageDB>(out var store), Is.True);
        Assert.That(info!.SpaceportStyle, Is.EqualTo(SpaceportStyle.Runway));
        double FuelFor()
        {
            store!.AddCargoByUnit(Iron, 1000);
            double before = FuelKg(earth, SpaceportFuel.FuelIdOf(earth)!);
            Transfer(earth, ship, 1000, 600);
            return before - FuelKg(earth, SpaceportFuel.FuelIdOf(earth)!);
        }
        double runway = FuelFor();
        var leg = SurfaceLaunch.LegOf(earth, ship);

        var translator = new CommandTranslator(_game);
        var other = FactionFactory.CreateBasicFaction(_game, "Other", "OTH", 0);
        Assert.That(translator.Translate(other, earth, new SetSpaceportStyleCommand(earth.Id, SpaceportStyle.CatchTower)).Accepted, Is.False, "not theirs");
        Assert.That(translator.Translate(_faction, earth, new SetSpaceportStyleCommand(earth.Id, (SpaceportStyle)9)).Accepted, Is.False);
        Assert.That(info!.SpaceportStyle, Is.EqualTo(SpaceportStyle.Runway));
        Assert.That(translator.Translate(_faction, earth, new SetSpaceportStyleCommand(earth.Id, SpaceportStyle.CatchTower)).Accepted, Is.True);
        Assert.That(info.SpaceportStyle, Is.EqualTo(SpaceportStyle.CatchTower));
        Assert.That(((ColonyInfoDB)info.Clone()).SpaceportStyle, Is.EqualTo(SpaceportStyle.CatchTower));

        Assert.That(runway, Is.GreaterThan(0));
        Assert.That(FuelFor(), Is.EqualTo(runway).Within(1e-6 * runway), "the same fuel");
        Assert.That(SurfaceLaunch.LegOf(earth, ship), Is.EqualTo(leg), "the same leg");
    }

    // A save from before there were styles has no word of one; one from after keeps it.
    [Test]
    public void TheSpaceportsStyle_IsSaved_AndMissingFromAnOldSaveIsARunway()
    {
        var (earth, _) = ColonyAndShip("Earth", 0);
        Assert.That(new CommandTranslator(_game).Translate(_faction, earth, new SetSpaceportStyleCommand(earth.Id, SpaceportStyle.CatchTower)).Accepted, Is.True);
        string json = Game.Save(_game);
        Assert.That(StyleIn(json), Is.EqualTo(SpaceportStyle.CatchTower));
        string old = System.Text.RegularExpressions.Regex.Replace(json, "\"SpaceportStyle\":\\s*[^,}]+,?", "");
        Assert.That(old, Does.Not.Contain("\"SpaceportStyle\""));
        Assert.That(StyleIn(old), Is.EqualTo(SpaceportStyle.Runway));

        SpaceportStyle StyleIn(string save)
        {
            var system = Game.Load(save).Systems.Single(s => s.ID == "system-sol");
            return system.GetAllDataBlobsOfType<ColonyInfoDB>().Single().SpaceportStyle;
        }
    }

    [Test]
    public void OnePadsCommand_LeavesCargoAndTheOtherPadsAlone_UntilTheSpaceportsIsPicked()
    {
        var (earth, _) = ColonyAndShip("Earth", 1e6);
        var launch = new LaunchComplexDB("first", new LaunchPad { MaxTonnage = 100_000, LaunchFuelId = "rp-1" });
        launch.Pads["second"] = new LaunchPad { MaxTonnage = 100_000, LaunchFuelId = "rp-1" };
        earth.SetDataBlob(launch);
        earth.SetDataBlob(new IndustryAbilityDB(new Dictionary<string, IndustryAbilityDB.ProductionLine>()));
        var translator = new CommandTranslator(_game);
        bool Set(string pad, string fuel) => translator.Translate(_faction, earth, new SetLaunchPadFuelCommand(earth.Id, pad, fuel)).Accepted;

        Assert.That(Set("first", "ntp"), Is.False, "not a launch fuel");
        Assert.That(Set("third", "hydrolox"), Is.False, "no such pad");
        Assert.That(Set("first", "hydrolox"), Is.True);
        Assert.That(launch.Pads.Values.Select(p => p.LaunchFuel), Is.EqualTo(new[] { "hydrolox", "rp-1" }));
        Assert.That(SpaceportFuel.FuelIdOf(earth), Is.EqualTo("rp-1"), "cargo keeps its fuel, though it follows the first pad's design");
        var pads = new GameProjector(_game).ProjectEntity(earth, _faction.Id).GetView<IndustryView>()!.Pads;
        Assert.That(pads.Select(p => (p.Id, p.LaunchFuelId)), Is.EqualTo(new[] { ("first", "hydrolox"), ("second", "rp-1") }));

        Assert.That(translator.Translate(_faction, earth, new SetSpaceportFuelCommand(earth.Id, "methalox")).Accepted, Is.True);
        Assert.That(launch.Pads.Values.Select(p => p.LaunchFuel), Is.All.EqualTo("methalox"));
    }

    [Test]
    public void TheProductionTabsCommand_PicksTheFuel_ForCargoAndPads()
    {
        var (earth, ship) = ColonyAndShip("Earth", 1e6);
        var pad = new LaunchPad { MaxTonnage = 100_000, LaunchFuelId = "rp-1" };
        earth.SetDataBlob(new LaunchComplexDB("pad", pad));
        Assert.That(SpaceportFuel.FuelIdOf(earth), Is.EqualTo("rp-1"), "the pad's design fuel until one is picked");

        var translator = new CommandTranslator(_game);
        Assert.That(translator.Translate(_faction, earth, new SetSpaceportFuelCommand(earth.Id, "ntp")).Accepted, Is.False, "not a launch fuel");
        Assert.That(translator.Translate(_faction, earth, new SetSpaceportFuelCommand(earth.Id, "hydrolox")).Accepted, Is.True);
        Assert.That(SpaceportFuel.FuelIdOf(earth), Is.EqualTo("hydrolox"));
        Assert.That(pad.LaunchFuel, Is.EqualTo("hydrolox"), "the pads follow");

        if (!earth.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(Iron, 1000);
        double rp1 = FuelKg(earth, "rp-1"), hydrolox = FuelKg(earth, "hydrolox");
        Transfer(earth, ship, 1000, 3600);
        var leg = SurfaceLaunch.LegOf(earth, ship);
        Assert.That(FuelKg(earth, "rp-1"), Is.EqualTo(rp1));
        Assert.That(hydrolox - FuelKg(earth, "hydrolox"), Is.EqualTo(1000 * SpaceportFuel.FuelPerKg(leg.Dv_mps, 4462)).Within(1));

        earth.SetDataBlob(new IndustryAbilityDB(new Dictionary<string, IndustryAbilityDB.ProductionLine>()));
        var view = new GameProjector(_game).ProjectEntity(earth, _faction.Id).GetView<IndustryView>();
        Assert.That(view?.SpaceportFuel, Is.Not.Null);
        Assert.That(view!.SpaceportFuel!.FuelId, Is.EqualTo("hydrolox"));
        Assert.That(view.SpaceportFuel.Aerobraking, Is.True);
        Assert.That(view.SpaceportFuel.Options.Select(o => o.FuelId), Is.EquivalentTo(LaunchComplexAtb.AllowedLaunchFuels));
    }
}

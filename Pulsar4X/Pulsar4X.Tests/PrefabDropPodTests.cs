using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Prefab drop pods 1219: every prefab facility is packed as drop pods (<see cref="DropPodAtb"/>), which a ship in low orbit drops one
/// way down onto a colony with no Spaceport and no special shuttles: aerobraking onto Mars, retro-landing onto Luna and Ceres. Other cargo
/// keeps the ordinary rules, and nothing is lifted off Mars without a Spaceport. Heavier prefabs come down as more pods.
/// </summary>
[TestFixture]
public class PrefabDropPodTests
{
    Game _game = null!;
    ModDataStore _store = null!;
    Entity _faction = null!;
    int _designs;
    StarSystem? _sol;

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    static readonly string[] PrefabTemplates =
    {
        "automine", "refinery", "factory", "admin-complex-prefab", "planetary-spaceport-crate", "infrastructure", "local-construction", "warehouse-facility",
    };

    static readonly string[] NotPrefabs = { "asteroid-miner", "fuel-tank", "ship-construction", "refinery-site", "factory-site", "farm-site", "cargo-Shuttlebay" };

    static readonly TestCargoItem Goods = new() { ID = 9101, UniqueID = "pod-goods", Name = "Goods", CargoTypeID = "general-storage", MassPerUnit = 1, VolumePerUnit = 0.001 };

    [SetUp]
    public void SetUp()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        _game.Settings.EnforceSingleThread = true;
        _faction = FactionFactory.CreateBasicFaction(_game, "Pods", "POD", 0);
        _faction.FactionOwnerID = _faction.Id;
        _sol = null;
    }

    ComponentDesign Design(string templateId, params (string Key, double Value)[] properties)
    {
        Data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "pod-test-" + (++_designs),
            Name = templateId == "planetary-spaceport-crate" ? "Prefab Spaceport" : "Test " + templateId,
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.Key, Value = new JValue(p.Value) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    ComponentDesign PrefabSpaceport() => Design("planetary-spaceport-crate", ("Cargo Transfer Rate", 10), ("Transfer Range", 7000));

    StarSystem Sol()
    {
        if (_sol != null)
            return _sol;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);
        return _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    static Entity Body(StarSystem sol, string name) => NameLookup.GetFirstEntityWithName(sol, name);

    /// <summary>The stock freighter's shuttlebay: the Cargo Shuttlebay at its defaults (one Standard shuttle, 1,500 m/s).</summary>
    (double Rate, double Range) StandardBay()
    {
        var bay = Design("cargo-Shuttlebay").GetAttribute<CargoTransferAtb>();
        return (bay.TransferRate_kgs, bay.TransferRange_ms);
    }

    /// <summary>
    /// A bare colony (no installations, a warehouse with no stores: nowhere to put cargo) on <paramref name="bodyName"/> and a freighter
    /// in a circular orbit <paramref name="altitude_m"/> up with the stock Standard shuttlebay and a hold.
    /// </summary>
    (Entity colony, Entity ship) BareColonyAndFreighter(string bodyName, double altitude_m, bool colonyWarehouse = false)
    {
        var sol = Sol();
        var body = Body(sol, bodyName);
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;

        var colony = Entity.Create();
        var ground = colonyWarehouse ? new CargoStorageDB("general-storage", 1e6) : new CargoStorageDB();
        sol.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), body), ground, new PositionDB(new Vector3(radius, 0, 0), body),
            new NameDB(bodyName + " Outpost"), new ComponentInstancesDB(), new MassVolumeDB(),
        });
        colony.FactionOwnerID = _faction.Id;

        var ship = Entity.Create();
        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(new List<TransferBay> { new(StandardBay().Rate, StandardBay().Range) });
        sol.AddEntity(ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(radius + altitude_m, 0, 0), body), new MassVolumeDB { MassDry = 10000 }, new NameDB("Freighter"),
        });
        ship.FactionOwnerID = _faction.Id;
        hold.AddCargoByUnit(Goods, 1000);
        return (colony, ship);
    }

    static ComponentInstance Load(Entity entity, ComponentDesign design)
    {
        var crate = new ComponentInstance(design);
        if (!entity.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(crate, 1), Is.EqualTo(1), "the crate fits in the hold");
        return crate;
    }

    static void RunTransfer(Entity primary, Entity secondary, List<(ICargoable, long)> items, int seconds, int step = 60)
    {
        var data = new CargoTransferDataDB(primary, secondary, items);
        foreach (var end in new[] { primary, secondary })
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var endCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = endCargoStorageDB });
        }
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < seconds; t += step)
        {
            if (!primary.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(cargoTransferDB, step);
            if (!secondary.TryGetDataBlob<CargoTransferDB>(out var secondaryCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(secondaryCargoTransferDB, step);
        }
    }

    static bool Installed(Entity colony, ComponentDesign design)
        => (colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).ComponentsByDesign.TryGetValue(design.UniqueID, out var list) && list.Count > 0;

    // ---- task 1: the flag ----

    [Test]
    public void EveryPrefabFacility_IsADropPod_AndNothingElse()
    {
        foreach (var id in PrefabTemplates)
        {
            var design = Design(id);
            Assert.That(design.HasAttribute<DropPodAtb>(), id);
            Assert.That(DropPods.IsDropPod(design), id);
            Assert.That(DropPods.IsDropPod(new ComponentInstance(design)), id + " as cargo");
            Assert.That(design.Description, Does.Contain("Drop pods"), id + " says so");
            Assert.That(DropPods.PodsPerUnit(design), Is.GreaterThanOrEqualTo(1), id);
        }
        foreach (var id in NotPrefabs)
        {
            if (!Data.LockedComponentTemplates.ContainsKey(id) && !Data.ComponentTemplates.ContainsKey(id))
                continue;
            Assert.That(Design(id).HasAttribute<DropPodAtb>(), Is.False, id);
        }
        Assert.That(DropPods.IsDropPod(Goods), Is.False);
        Assert.That(DropPods.PodsPerUnit(Goods), Is.EqualTo(0));
    }

    // ---- task 4: pods by mass ----

    [Test]
    public void PodCount_ScalesWithMass()
    {
        var infrastructure = Design("infrastructure");
        var port = PrefabSpaceport();
        var office = Design("local-construction", ("Level", 3));
        var bigMine = Design("automine", ("Size", 50));
        Assert.That(infrastructure.MassPerUnit, Is.EqualTo(600), "400 kg and 200 kg of fold-out panels");
        Assert.That(DropPods.PodsPerUnit(infrastructure), Is.EqualTo(1), "a 600 kg crate: one pod");
        Assert.That(DropPods.PodsPerUnit(port), Is.InRange(1, 2), $"the stock Prefab Spaceport, {port.MassPerUnit} kg");
        Assert.That(DropPods.PodsPerUnit(office), Is.EqualTo(Math.Min(DropPods.DefaultMaxPods, (int)Math.Ceiling(office.MassPerUnit / DropPods.DefaultKgPerPod))), $"{office.MassPerUnit} kg");
        Assert.That(DropPods.PodsPerUnit(office), Is.GreaterThan(DropPods.PodsPerUnit(port)));
        Assert.That(DropPods.PodsPerUnit(bigMine), Is.EqualTo(DropPods.DefaultMaxPods), $"a {bigMine.MassPerUnit} kg mine: capped");

        var atb = new DropPodAtb(750, 12);
        Assert.That(atb.PodsFor(750), Is.EqualTo(1));
        Assert.That(atb.PodsFor(751), Is.EqualTo(2));
        Assert.That(atb.PodsFor(1_000_000), Is.EqualTo(12));
    }

    // ---- task 2: down onto a bare colony ----

    [Test]
    public void PrefabSpaceport_DropsFromAStockFreighter_InLowMarsOrbit_OntoABareMarsColony()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000);
        var leg = SurfaceLaunch.LegOf(ship, colony);
        Assert.That(leg.Atmosphere, Is.True);
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(0), "Standard shuttles do not reach the ground of Mars");
        Assert.That(SurfaceLaunch.BlockedReason(ship, colony, _faction.Id), Is.Not.Null, "ordinary cargo is blocked");
        Assert.That(DropPods.CanDrop(ship, colony), "drop pods aerobrake");
        Assert.That(DropPods.Rate(ship, colony), Is.EqualTo(StandardBay().Rate).Within(1e-9), "pushed out at the ship's own rate");

        var port = PrefabSpaceport();
        var crate = Load(ship, port);
        string blocked = SurfaceLaunch.BlockedReason(ship, colony, _faction.Id)!;
        Assert.That(DropPods.TransferRejection(ship, colony, new ICargoable[] { crate }, blocked, _faction.Id), Is.Null, "the command takes it");

        RunTransfer(ship, colony, new List<(ICargoable, long)> { (crate, -1) }, seconds: 3600);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.GetUnitsStored(crate, false), Is.EqualTo(0), "out of the hold");
        // Construction bay seeding 1219: it lands packed on the ground (no warehouse), a crate to assemble.
        Assert.That(Installed(colony, port), Is.False, "a Spaceport does not set itself up");
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(colonyCargoStorageDB.GetUnitsStored(crate, false), Is.EqualTo(1), "packed on the ground");
        Assert.That(colony.TryGetDataBlob<DropPodLandingsDB>(out var landings));
        var landing = landings!.Landings.Single();
        Assert.That(landing.Atmosphere, Is.True);
        Assert.That(landing.Deployed, Is.False);
        Assert.That(landing.Pods, Is.EqualTo(DropPods.PodsPerUnit(port)));
        Assert.That(landing.Name, Is.EqualTo("Prefab Spaceport"));
        Assert.That(SurfaceLaunch.Rate(colony, ship), Is.EqualTo(0), "nothing lifts off until it is assembled");
    }

    [Test]
    public void DropPods_LandInTheColonysWarehouse_WhenThereIsRoom()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000, colonyWarehouse: true);
        var warehouse = Design("warehouse-facility");
        var crates = Enumerable.Range(0, 3).Select(_ => Load(ship, warehouse)).ToList();
        RunTransfer(ship, colony, crates.Select(c => ((ICargoable)c, -1L)).ToList(), seconds: 3600);
        Assert.That(crates.Sum(c => (colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(c, false)), Is.EqualTo(3));
        Assert.That(Installed(colony, warehouse), Is.False);
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        Assert.That(dropPodLandingsDB.Landings.Sum(l => l.Units), Is.EqualTo(3));
    }

    [TestCase("Luna", 100_000)]
    [TestCase("Ceres", 100_000)]
    public void PrefabSpaceport_RetroLandsOnABareAirlessColony_FromLowOrbit(string body, double altitude)
    {
        var (colony, ship) = BareColonyAndFreighter(body, altitude);
        var leg = SurfaceLaunch.LegOf(ship, colony);
        Assert.That(leg.Atmosphere, Is.False);
        Assert.That(leg.Dv_mps, Is.LessThanOrEqualTo(DropPods.MaxRetroLandingDv_mps), $"{leg.Dv_mps:0} m/s from low orbit");
        Assert.That(DropPods.CanDrop(ship, colony));

        var port = PrefabSpaceport();
        var crate = Load(ship, port);
        bool shuttlesReach = SurfaceLaunch.Rate(ship, colony) > 0;
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (crate, -1) }, seconds: 3600);
        Assert.That(Installed(colony, port), Is.False, "lands packed");
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(crate, false), Is.EqualTo(1), "on the ground, to assemble");
        if (shuttlesReach)
            Assert.That(colony.HasDataBlob<DropPodLandingsDB>(), Is.False, "Ceres: the ship's own shuttles land it, the better way; no drop");
        else
        {
            if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var colonyDropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
            Assert.That(colonyDropPodLandingsDB.Landings.Single().Atmosphere, Is.False, "retro-rockets");
        }
    }

    [Test]
    public void Luna_StandardShuttles_AlreadyFallShort_SoTheDropIsTheWayDown()
    {
        var (colony, ship) = BareColonyAndFreighter("Luna", 100_000);
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(0));
        Assert.That(SurfaceLaunch.BlockedReason(ship, colony, _faction.Id), Does.Contain("Out of shuttle range"));
        Assert.That(DropPods.Rate(ship, colony), Is.GreaterThan(0));
    }

    [Test]
    public void OrdinaryCargo_IsStillBlocked_DownOntoBareMars_AndMixedCargoIsRefused()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000, colonyWarehouse: true);
        string blocked = SurfaceLaunch.BlockedReason(ship, colony, _faction.Id)!;
        Assert.That(blocked, Does.Contain("load cargo packed in drop pods"));
        Assert.That(DropPods.TransferRejection(ship, colony, new ICargoable[] { Goods }, blocked, _faction.Id), Is.EqualTo(blocked));

        var crate = Load(ship, PrefabSpaceport());
        var mixed = DropPods.TransferRejection(ship, colony, new ICargoable[] { crate, Goods }, blocked, _faction.Id);
        Assert.That(mixed, Does.StartWith("Only drop pods"));
        Assert.That(mixed, Does.Contain("Goods"));

        // Through the processor too: goods never land, the pod does.
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (Goods, -100), (crate, -1) }, seconds: 3600);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(Goods, false), Is.EqualTo(0), "goods stay up");
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(crate, false), Is.EqualTo(1), "the pod is down");
    }

    [Test]
    public void DropPods_CannotBeLiftedOffMars_WithoutASpaceport()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000, colonyWarehouse: true);
        var crate = Load(colony, PrefabSpaceport());
        string blocked = SurfaceLaunch.BlockedReason(colony, ship, _faction.Id)!;
        Assert.That(blocked, Does.StartWith("Build a Spaceport"));
        Assert.That(DropPods.TransferRejection(colony, ship, new ICargoable[] { crate }, blocked, _faction.Id), Is.EqualTo(blocked));
        Assert.That(DropPods.Rate(colony, ship), Is.EqualTo(0));

        RunTransfer(colony, ship, new List<(ICargoable, long)> { (crate, -1) }, seconds: 3600);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(crate, true), Is.EqualTo(1), "still on the ground (held for the transfer)");
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(crate, false), Is.EqualTo(0));
    }

    [Test]
    public void ABodyTooBigToRetroLandOn_AndWithNoAir_SaysBuildASpaceport()
    {
        var sol = Sol();
        var mercury = Body(sol, "Mercury");
        Assume.That(SurfaceLaunch.HasAtmosphere(mercury), Is.False);
        var (colony, ship) = BareColonyAndFreighter("Mercury", 200_000);
        Assert.That(DropPods.CanDrop(ship, colony), Is.False);
        Assert.That(DropPods.WhyNot(ship, colony, _faction.Id), Does.Contain("Build a Spaceport"));
        var crate = Load(ship, PrefabSpaceport());
        string blocked = SurfaceLaunch.BlockedReason(ship, colony, _faction.Id)!;
        Assert.That(DropPods.TransferRejection(ship, colony, new ICargoable[] { crate }, blocked, _faction.Id), Does.StartWith("Drop pods cannot land"));
    }

    [Test]
    public void ShipToShip_DropPodsChangeNothing()
    {
        var (_, ship) = BareColonyAndFreighter("Mars", 300_000);
        var (_, other) = BareColonyAndFreighter("Mars", 300_000);
        Assert.That(DropPods.CanDrop(ship, other), Is.False);
        Assert.That(DropPods.Rate(ship, other), Is.EqualTo(SurfaceLaunch.Rate(ship, other)));
    }

    [Test]
    public void AHeavyPrefab_MovesWholeAtTheEjectionRate_OverSeveralPasses()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000);
        var office = Design("local-construction", ("Level", 3));
        var crate = Load(ship, office);
        double rate = DropPods.Rate(ship, colony);
        int needed = (int)Math.Ceiling(office.MassPerUnit / rate / 60.0) * 60;
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (crate, -1) }, seconds: needed - 120);
        Assert.That(Installed(colony, office), Is.False, "not before its time");
        if (!ship.TryGetDataBlob<CargoTransferDB>(out _)) throw new KeyNotFoundException(nameof(CargoTransferDB));
        var processor = new CargoTransferProcessor();
        for (int i = 0; i < 4; i++)
        {
            if (!ship.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(cargoTransferDB, 60);
            if (!colony.TryGetDataBlob<CargoTransferDB>(out var colonyCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(colonyCargoTransferDB, 60);
        }
        Assert.That(Installed(colony, office), $"{office.MassPerUnit} kg at {rate:0.##} kg/s");
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        Assert.That(dropPodLandingsDB.Landings.Single().Pods, Is.EqualTo(DropPods.PodsPerUnit(office)));
    }

    // ---- prefab drop pods exit 1219: the map's drop pods leaving the ship ----

    [Test]
    public void ADrop_IsNotedOnTheShip_WithItsPods_AndShownOnTheMap()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000);
        var office = Design("local-construction", ("Level", 3));
        var crate = Load(ship, office);
        RunTransfer(ship, colony, new List<(ICargoable, long)> { (crate, -1) }, seconds: 7200);
        Assert.That(Installed(colony, office));
        if (!ship.TryGetDataBlob<DropPodDropsDB>(out var dropPodDropsDB)) throw new KeyNotFoundException(nameof(DropPodDropsDB));
        var drop = dropPodDropsDB.Drops.Single();
        Assert.That(drop.Pods, Is.EqualTo(DropPods.PodsPerUnit(office)), "the 750 kg rule");
        Assert.That(drop.Pods, Is.GreaterThan(1));
        Assert.That((drop.ColonyId, drop.Done, drop.Atmosphere), Is.EqualTo((colony.Id, true, true)));
        Assert.That(colony.HasDataBlob<DropPodDropsDB>(), Is.False, "noted on the end that drops");

        var view = DropPodExits.ViewOf(ship);
        Assert.That(view, Is.Not.Null, "just landed: its pods are still falling");
        var stream = view!.Streams.Single();
        Assert.That((stream.Pods, stream.Drawn, stream.Running), Is.EqualTo((drop.Pods, drop.Pods, false)));
        Assert.That(stream.PlanetId, Is.EqualTo(Body(Sol(), "Mars").Id));
        if (!Body(Sol(), "Mars").TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(stream.PlanetRadiusM, Is.EqualTo(massVolumeDB.RadiusInM));
    }

    [Test]
    public void ManyPods_AreDrawnUpToTheCap()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000, colonyWarehouse: true);
        var bigMine = Design("automine", ("Size", 50));
        var crates = Enumerable.Range(0, 3).Select(_ => Load(ship, bigMine)).ToList();
        RunTransfer(ship, colony, crates.Select(c => ((ICargoable)c, -1L)).ToList(), seconds: 3 * 86400, step: 600);
        if (!ship.TryGetDataBlob<DropPodDropsDB>(out var shipDropPodDropsDB)) throw new KeyNotFoundException(nameof(DropPodDropsDB));
        var drop = shipDropPodDropsDB.Drops.Single();
        Assert.That(drop.Pods, Is.EqualTo(3 * DropPods.DefaultMaxPods));
        Assert.That(DropPodExits.ViewOf(ship)!.Streams.Single().Drawn, Is.EqualTo(DropPodExits.MaxDrawn));
    }

    [Test]
    public void OrdinaryCargo_AndTheShuttlesWay_MakeNoDropPods()
    {
        // Ship to ship: shuttles, no drop.
        var (_, ship) = BareColonyAndFreighter("Mars", 300_000);
        var (_, other) = BareColonyAndFreighter("Mars", 300_000);
        var crate = Load(ship, Design("infrastructure"));
        RunTransfer(ship, other, new List<(ICargoable, long)> { (crate, -1), (Goods, -10) }, seconds: 3600);
        Assert.That(ship.HasDataBlob<DropPodDropsDB>(), Is.False);
        Assert.That(DropPodExits.ViewOf(ship), Is.Null);

        // Ceres: the ship's own shuttles land a drop pod, the better way; the map keeps its shuttles.
        var (ceres, freighter) = BareColonyAndFreighter("Ceres", 100_000);
        Assert.That(SurfaceLaunch.Rate(freighter, ceres), Is.GreaterThan(0));
        var port = Load(freighter, PrefabSpaceport());
        var data = new CargoTransferDataDB(freighter, ceres, new List<(ICargoable, long)> { (port, -1) });
        Assert.That(DropPodExits.DropsPodsOnly(freighter, data, SurfaceLaunch.LegOf(freighter, ceres)), Is.False);
        foreach (var end in new[] { freighter, ceres })
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = cargoStorageDB });
        }
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < 3600; t += 60)
        {
            if (!freighter.TryGetDataBlob<CargoTransferDB>(out var freighterCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(freighterCargoTransferDB, 60);
            if (!ceres.TryGetDataBlob<CargoTransferDB>(out var ceresCargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
            processor.ProcessEntity(ceresCargoTransferDB, 60);
        }
        Assert.That(freighter.HasDataBlob<DropPodDropsDB>(), Is.False);
    }

    [Test]
    public void APodDropFromMarsOrbit_IsThePodsOnlyWay()
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000);
        var crate = Load(ship, PrefabSpaceport());
        var data = new CargoTransferDataDB(ship, colony, new List<(ICargoable, long)> { (crate, -1) });
        Assert.That(DropPodExits.DropsPodsOnly(ship, data, SurfaceLaunch.LegOf(ship, colony)));
    }

    // Drop pods only fall: the same crate going up to the ship is flown by the shuttles, whichever end is the transfer's primary.
    [Test]
    public void DropPodCargo_IsThePodsOnlyWay_OnlyGoingDown([Values] bool shipIsPrimary)
    {
        var (colony, ship) = BareColonyAndFreighter("Mars", 300_000);
        var crate = Load(ship, PrefabSpaceport());
        var (primary, secondary) = shipIsPrimary ? (ship, colony) : (colony, ship);
        long down = shipIsPrimary ? -1 : 1;
        var leg = SurfaceLaunch.LegOf(ship, colony);
        var dropping = new CargoTransferDataDB(primary, secondary, new List<(ICargoable, long)> { (crate, down) });
        Assert.That(DropPodExits.DropsPodsOnly(ship, dropping, leg), Is.True, "down to the colony");
        var loading = new CargoTransferDataDB(primary, secondary, new List<(ICargoable, long)> { (crate, -down) });
        Assert.That(DropPodExits.DropsPodsOnly(ship, loading, leg), Is.False, "up to the ship");
    }

    [Test]
    public void TheStream_LeavesOverTheDrop_AndEachPodFallsLonger()
    {
        var (gap, flight) = DropPodExits.Timing(6, 6 * 900);
        Assert.That((gap, flight), Is.EqualTo((900.0, 1800.0)));
        Assert.That(DropPodExits.Timing(6, 0), Is.EqualTo((DropPodExits.MinGapS, DropPodExits.MinFlightS)), "a drop in one pass still streams out");
        Assert.That(DropPodExits.Timing(1, 1e9), Is.EqualTo((DropPodExits.MaxGapS, DropPodExits.MaxFlightS)));
        var start = new DateTime(2100, 1, 1);
        Assert.That(DropPodExits.EndOf(start, 6, gap, flight), Is.EqualTo(start + TimeSpan.FromSeconds(5 * 900 + 1800)));
    }

    [Test]
    public void APod_LeavesTheShip_AndFallsOneWay_ToThePlanet()
    {
        const double gap = 100, flight = 300;
        Assert.That(Pulsar4X.Client.Rendering.DropPodCapsule.Fall(2, 199, gap, flight), Is.Null, "not out yet");
        Assert.That(Pulsar4X.Client.Rendering.DropPodCapsule.Fall(2, 200, gap, flight), Is.EqualTo(0));
        Assert.That(Pulsar4X.Client.Rendering.DropPodCapsule.Fall(2, 500, gap, flight), Is.Null, "down: never back up");

        var hatch = (0.0, 10.0, 0.0);
        var outward = (0.0, 1.0, 0.0);
        var planet = (0.0, 3_640_000.0, 0.0);
        const double radius = 3_390_000, length = 2.6;
        foreach (int pod in new[] { 0, 1, 2 })
        {
            double spread = Pulsar4X.Client.Rendering.DropPodCapsule.Spread(pod);
            Assert.That(spread, Is.InRange(-1.0, 1.0));
            double last = double.MaxValue;
            for (double f = 0; f < 1; f += 0.01)
            {
                var (at, heading, size, _) = Pulsar4X.Client.Rendering.DropPodCapsule.Pose(f, hatch, outward, planet, radius, length, spread);
                double toPlanet = Math.Sqrt(at.X * at.X + (planet.Item2 - at.Y) * (planet.Item2 - at.Y) + at.Z * at.Z);
                Assert.That(toPlanet, Is.LessThanOrEqualTo(last + 1e-6), $"at {f:0.00} it only ever gets nearer the planet");
                Assert.That(toPlanet, Is.GreaterThanOrEqualTo(radius - 1e-3), "never inside the planet");
                Assert.That(heading.Y, Is.GreaterThan(0), "heading away from the ship, toward the planet");
                last = toPlanet;
                Assert.That(size, Is.InRange(0.0, 1.0));
            }
        }
        var end = Pulsar4X.Client.Rendering.DropPodCapsule.Pose(0.999, hatch, outward, planet, radius, length);
        Assert.That(end.Size, Is.LessThan(0.05), "gone into the air at the end");
        Assert.That(end.Glow, Is.GreaterThan(0.9), "glowing hot");
    }

    // ---- the whole game: a stock Freighter, the cargo command, two drops in a row ----

    /// <summary>
    /// The Warp Tech quickstart: a bare new colony on Mars and a stock Freighter (Shuttlebay 6 Standard) in low orbit carrying a stock
    /// Prefab Auto Mine and Prefab Spaceport. The cargo command takes each drop; the mine (six pods) comes down, then the Spaceport
    /// straight after, which then lifts cargo off Mars. The second transfer used to stall: the first order, finished, took the
    /// second transfer's blob away when it was asked again.
    /// </summary>
    [Test]
    public void WholeGame_AStockFreighter_DropsAMineThenASpaceport_OntoBareMars()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        var game = result!.Value.game;
        var faction = result.Value.faction;
        game.Settings.EnforceSingleThread = true;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var mars = Body(sol, "Mars");
        var colony = ColonyFactory.CreateColony(faction, info.Species[0], mars, 1000);
        var freighter = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        freighter.GetOrCreateLayout(game.StartingGameData);
        if (!mars.TryGetDataBlob<MassVolumeDB>(out var marsMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var ship = ShipFactory.CreateShip(freighter, faction, new Vector3(marsMassVolumeDB.RadiusInM + 250_000, 0, 0), mars, "Ares");
        // A ship made here has no crew aboard yet; a full crew works its shuttlebays at full rate.
        if (ship.TryGetDataBlob<ShipCrewDB>(out var crew))
        {
            var split = ShipCrew.SplitOf(ship);
            crew.Aboard = split.Engine + split.Bridge + split.Work;
        }
        Assert.That(ShipCrew.WorkRate(ship), Is.EqualTo(1));
        ComponentInstance Crate(string name)
        {
            var design = info.ComponentDesigns.Values.Single(d => d.Name == name);
            CargoTransferProcessor.AddStartingCount(ship, design, 1);
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            return cargoStorageDB.TypeStores.Values.SelectMany(t => t.GetCargoables().Values).OfType<ComponentInstance>().Last(c => c.Design == design);
        }
        var mine = Crate("Prefab Auto Mine");
        var port = Crate("Prefab Spaceport");
        Assert.That(SurfaceLaunch.Rate(ship, colony), Is.EqualTo(0), "the stock Freighter's shuttles cannot land on Mars");
        Assert.That(DropPods.CanDrop(ship, colony));
        Assert.That(DropPods.Rate(ship, colony), Is.GreaterThan(10), "six Standard shuttles push the pods out at about 16.7 kg/s");

        DateTime Now() => game.TimePulse.GameGlobalDateTime;
        // Construction bay seeding 1219: neither sets itself up; both land packed, on the ground of the bare colony.
        bool Has(ComponentInstance crate) => (colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2) ? cargoStorageDB2 : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(crate, false) > 0;
        void RunUntil(Func<bool> done, TimeSpan limit)
        {
            var end = Now() + limit;
            while (!done() && Now() < end)
            {
                game.TimePulse.TimeStep(Now() + TimeSpan.FromMinutes(1));
                game.TimePulse.WaitUntilStopped();
                Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
            }
        }

        Assert.That(CargoTransferOrder.CreateCommands(faction.Id, ship, colony, new List<(ICargoable, long)> { (mine, -1) }));
        // Prefab drop pods exit 1219: while the mine drops, the map shows its six pods leaving the ship, and no cargo shuttles.
        var started = Now();
        RunUntil(() => ship.TryGetDataBlob<DropPodDropsDB>(out var d) && d.Drops.Count > 0, TimeSpan.FromMinutes(30));
        var running = DropPodExits.ViewOf(ship);
        Assert.That(running, Is.Not.Null, "the drop is on the map while it runs");
        var stream = running!.Streams.Single();
        Assert.That((stream.ColonyId, stream.PlanetId, stream.Pods, stream.Drawn, stream.Atmosphere, stream.Running),
            Is.EqualTo((colony.Id, mars.Id, 6, 6, true, true)));
        Assert.That(stream.StartedAt, Is.GreaterThanOrEqualTo(started));
        Assert.That(CargoShuttles.ViewOf(ship), Is.Null, "the pods fly themselves: no shuttles");
        // Cargo transfer rate 1219: at the stated drop rate, give or take a pass (ten minutes with no one watching Sol). The
        // hotloop was paid for one minute's step a pass, so this took ten times as long and the test allowed four hours.
        double dropS = mine.MassPerUnit / DropPods.Rate(ship, colony);
        RunUntil(() => Has(mine), TimeSpan.FromSeconds(dropS) + TimeSpan.FromMinutes(30));
        Assert.That(Has(mine), "the mine came down, packed");
        TestContext.Progress.WriteLine($"mine {mine.MassPerUnit:0} kg at {DropPods.Rate(ship, colony):0.##} kg/s: {dropS / 60:0.#} min stated, landed after {(Now() - started).TotalMinutes:0.#} min");
        Assert.That((Now() - started).TotalSeconds, Is.LessThanOrEqualTo(dropS + 20 * 60), "the mine came down at the stated drop rate");
        var after = DropPodExits.ViewOf(ship);
        Assert.That(after, Is.Not.Null, "the last pods are still falling just after the landing");
        Assert.That(after!.Streams.Single().Running, Is.False);
        Assert.That(DropPodExits.EndOf(after.Streams[0].StartedAt, 6, after.Streams[0].GapS, after.Streams[0].FlightS), Is.GreaterThan(Now()));
        Assert.That(CargoTransferOrder.CreateCommands(faction.Id, ship, colony, new List<(ICargoable, long)> { (port, -1) }));
        RunUntil(() => Has(port), TimeSpan.FromSeconds(port.MassPerUnit / DropPods.Rate(ship, colony)) + TimeSpan.FromMinutes(30));
        Assert.That(Has(port), "the Spaceport came down straight after");
        if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        var landings = dropPodLandingsDB.Landings;
        Assert.That(landings.Select(l => (l.Name, l.Pods)), Is.EqualTo(new[] { ("Prefab Auto Mine", 6), ("Prefab Spaceport", 2) }));
        Assert.That(landings.Any(l => l.Deployed), Is.False);
        Assert.That(SurfaceLaunch.Rate(colony, ship), Is.EqualTo(0), "the Spaceport is still packed");
    }
}

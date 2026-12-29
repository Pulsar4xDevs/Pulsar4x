using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Cargo drop pods 1219: the Drop shuttle class is gone; ordinary cargo is packed in expendable drop pods as it is loaded (the
/// "Pack in drop pods" box of Create Transfer, <see cref="TransferCargoCommand.PackInDropPods"/>), rides in the hold with a 10% shell,
/// drops one way down by the drop-pod rules onto a colony with no Spaceport (aerobraking on Mars, retro-rockets on Luna) and unpacks
/// into the colony's stores; unpacked cargo is refused there with a hint to pack it.
/// </summary>
[TestFixture]
public class CargoInDropPodsTests
{
    Game _game = null!;
    ModDataStore _store = null!;
    Entity _faction = null!;
    int _designs;
    StarSystem? _sol;

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    ICargoable Parts => Data.CargoGoods.GetAny(DropPodPacking.PartsId)!;

    /// <summary>A 1 kg-a-unit good, like a mineral: fifty to a pack, 5 kg of shell a pack.</summary>
    static readonly TestCargoItem Iron = new() { ID = 9201, UniqueID = "pod-iron", Name = "Iron", CargoTypeID = "general-storage", MassPerUnit = 1, VolumePerUnit = 0.001 };

    /// <summary>A liquid in fuel storage: packed, it rides in the general hold.</summary>
    static readonly TestCargoItem Fuel = new() { ID = 9202, UniqueID = "pod-fuel", Name = "Fuel", CargoTypeID = "fuel-storage", MassPerUnit = 1, VolumePerUnit = 0.0012 };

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
            UniqueID = "cargo-pod-test-" + (++_designs),
            Name = "Test " + templateId,
            TemplateId = templateId,
            Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.Key, Value = new JValue(p.Value) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    StarSystem Sol()
    {
        if (_sol != null)
            return _sol;
        StarSystemFactory.LoadFromBlueprint(_game, _store.Systems["system-sol"]);
        return _sol = _game.Systems.Single(s => s.ID == "system-sol");
    }

    /// <summary>
    /// A colony on <paramref name="bodyName"/> (a general warehouse of <paramref name="warehouse"/> m³, none when 0; a Spaceport when
    /// <paramref name="spaceport"/>) and a freighter <paramref name="altitude_m"/> up with the stock Standard shuttlebay and a large hold.
    /// </summary>
    (Entity colony, Entity ship) ColonyAndFreighter(string bodyName, double altitude_m, double warehouse = 0, bool spaceport = false)
    {
        var sol = Sol();
        var body = NameLookup.GetFirstEntityWithName(sol, bodyName);
        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double radius = massVolumeDB.RadiusInM;

        var colony = Entity.Create();
        var ground = warehouse > 0 ? new CargoStorageDB("general-storage", warehouse) : new CargoStorageDB();
        if (spaceport)
            ground.SetTransferBays(new List<TransferBay> { new(55.0, 14000.0) });
        sol.AddEntity(colony, new BaseDataBlob[]
        {
            new ColonyInfoDB(new Dictionary<int, long>(), body), ground, new PositionDB(new Vector3(radius, 0, 0), body),
            new NameDB(bodyName + " Outpost"), new ComponentInstancesDB(), new MassVolumeDB(), new ActionQueueDB(),
        });
        colony.FactionOwnerID = _faction.Id;
        if (warehouse > 0)
        {
            Data.Unlock(DropPodPacking.PartsId);
            ground.AddCargoByUnit(Parts, 10_000);
        }

        var bay = Design("cargo-Shuttlebay").GetAttribute<CargoTransferAtb>();
        var ship = Entity.Create();
        var hold = new CargoStorageDB("general-storage", 1e6);
        hold.SetTransferBays(new List<TransferBay> { new(bay.TransferRate_kgs, bay.TransferRange_ms) });
        sol.AddEntity(ship, new BaseDataBlob[]
        {
            hold, new PositionDB(new Vector3(radius + altitude_m, 0, 0), body), new MassVolumeDB { MassDry = 10000 }, new NameDB("Freighter"),
            new ActionQueueDB(),
        });
        ship.FactionOwnerID = _faction.Id;
        return (colony, ship);
    }

    /// <summary>Runs <paramref name="data"/> (already escrowed) through the transfer processor on both ends.</summary>
    static void Run(CargoTransferDataDB data, int seconds, int step = 60)
    {
        var ends = new[] { data.PrimaryEntity, data.SecondaryEntity };
        foreach (var end in ends)
        {
            if (!end.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            end.SetDataBlob(new CargoTransferDB(data) { ParentStorageDB = cargoStorageDB });
        }
        var processor = new CargoTransferProcessor();
        for (int t = 0; t < seconds; t += step)
            foreach (var end in ends)
            {
                if (!end.TryGetDataBlob<CargoTransferDB>(out var cargoTransferDB)) throw new KeyNotFoundException(nameof(CargoTransferDB));
                processor.ProcessEntity(cargoTransferDB, step);
            }
    }

    static void RunTransfer(Entity primary, Entity secondary, List<(ICargoable, long)> items, int seconds)
        => Run(new CargoTransferDataDB(primary, secondary, items), seconds);

    /// <summary><paramref name="units"/> of <paramref name="goods"/> already packed in <paramref name="ship"/>'s hold.</summary>
    static PackedCargo PackedAboard(Entity ship, ICargoable goods, long units)
    {
        var packed = new PackedCargo(goods);
        long packs = units / packed.UnitsPerPack;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(shipCargoStorageDB.AddCargoByUnit(packed, packs), Is.EqualTo(packs), "fits in the hold");
        return packed;
    }

    CommandResult Transfer(Entity from, Entity to, ICargoable item, long units, bool pack)
        => new CommandTranslator(_game).Translate(_faction, from, new TransferCargoCommand(from.Id, to.Id, new[] { new CargoTransferItem(item.ID, units) })
        {
            PackInDropPods = pack,
        });

    // ---- task 1: no Drop shuttle class ----

    [Test]
    public void ShuttleClass_HasNoDropShuttle_AndStockDesignsKeepLightAndStandard()
    {
        Assert.That(Enum.GetNames<ShuttleClass>(), Is.EqualTo(new[] { "Light", "Standard", "LongRange" }));
        Assert.That(((int)ShuttleClass.Light, (int)ShuttleClass.Standard, (int)ShuttleClass.LongRange), Is.EqualTo((1, 2, 3)), "the numbers stock designs store");

        Data.Unlock("cargo-Shuttlebay");
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(Data.ComponentTemplates["cargo-Shuttlebay"], Data, factionTechDB);
        Assert.That(designer.TryGetProperty("Shuttle Class", out var cls));
        Assert.That(cls!.MinValue, Is.EqualTo(1), "the dropdown starts at Light");
        Assert.That(cls.MaxValue, Is.EqualTo(2), "Long-range still needs Composite Materials");

        var classes = new Dictionary<string, ShuttleClass>();
        foreach (var (id, blueprint) in _store.ComponentDesigns.Where(d => d.Value.TemplateId == "cargo-Shuttlebay"))
        {
            var value = blueprint.Properties!.Single(p => p.Key == "Shuttle Class").Value!.Value<double>();
            var design = Design("cargo-Shuttlebay", ("Shuttle Count", blueprint.Properties!.Single(p => p.Key == "Shuttle Count").Value!.Value<double>()),
                ("Shuttle Class", value));
            classes[id] = ShuttlebayPack.Of(design)!.Class;
        }
        Assert.That(classes["default-design-shuttlebay"], Is.EqualTo(ShuttleClass.Standard));
        Assert.That(classes["default-design-shuttlebay-light-1"], Is.EqualTo(ShuttleClass.Light));

        var light = Design("cargo-Shuttlebay", ("Shuttle Count", 1), ("Shuttle Class", 1)).GetAttribute<CargoTransferAtb>();
        Assert.That(light.TransferRange_ms, Is.EqualTo(500).Within(1e-6), "Light: 500 m/s, as before");
        Assert.That(light.AtbDescription(), Does.Not.Contain("drop shuttle"));
    }

    // ---- task 2: packing ----

    [Test]
    public void PackMath_TenPercentShell_AndPodsOf750KgOfGoods()
    {
        var iron = new PackedCargo(Iron);
        Assert.That(iron.UnitsPerPack, Is.EqualTo(50));
        Assert.That(iron.MassPerUnit, Is.EqualTo(55), "50 kg of iron and 5 kg of shell");
        Assert.That(iron.VolumePerUnit, Is.EqualTo(50 * 0.001 * 1.25 + 5 / 1500.0).Within(1e-12), "the goods, a quarter for padding, the shell's own");
        Assert.That(iron.CargoTypeID, Is.EqualTo(CoreIds.GeneralStorage));
        Assert.That(DropPods.IsDropPod(iron));
        Assert.That(DropPods.PodsFor(iron, 20), Is.EqualTo(2), "1000 kg of goods: two 750 kg pods");
        Assert.That(DropPods.PodsFor(iron, 15), Is.EqualTo(1));

        var heavy = new TestCargoItem { ID = 9203, UniqueID = "pod-part", Name = "Part", CargoTypeID = "general-storage", MassPerUnit = 2000, VolumePerUnit = 1 };
        var part = new PackedCargo(heavy);
        Assert.That((part.UnitsPerPack, part.MassPerUnit), Is.EqualTo((1L, 2200L)), "one to a pack, 200 kg of shell");
        Assert.That(DropPods.PodsFor(part, 1), Is.EqualTo(3));

        Assert.That(DropPodPacking.Packed(1005, 1005, 1), Is.EqualTo((20L, 1000L)), "whole packs within what is there");
        Assert.That(DropPodPacking.Packed(995, 1005, 1), Is.EqualTo((20L, 1000L)), "rounded up");
        Assert.That(DropPodPacking.ShellKg(1000, 1), Is.EqualTo(100));

        Assert.That(PackedCargo.CanPack(Iron));
        Assert.That(PackedCargo.CanPack(iron), Is.False, "already packed");
        Assert.That(PackedCargo.CanPack(new ComponentInstance(Design("infrastructure"))), Is.False, "a prefab is a drop pod already");
    }

    [Test]
    public void PackVolume_IsTheGoodsWithPaddingAndTheShell_AndNeverNone()
    {
        // A heavy part, one to a pack: 1 m³ of goods, a quarter more for padding, 200 kg of shell at 1500 kg/m³.
        var heavy = new TestCargoItem { ID = 9204, UniqueID = "pod-heavy", Name = "Heavy", CargoTypeID = "general-storage", MassPerUnit = 2000, VolumePerUnit = 1 };
        var part = new PackedCargo(heavy);
        Assert.That(part.MassPerUnit, Is.EqualTo(2000 + 200), "the goods and the shell, no free mass");
        Assert.That(part.VolumePerUnit, Is.EqualTo(1.25 + 200 / 1500.0).Within(1e-12));

        // Goods listed with no volume still fill a pack: their mass at 20 t/m³.
        var weightless = new TestCargoItem { ID = 9205, UniqueID = "pod-dense", Name = "Dense", CargoTypeID = "general-storage", MassPerUnit = 1, VolumePerUnit = 0 };
        var dense = new PackedCargo(weightless);
        Assert.That(dense.VolumePerUnit, Is.EqualTo(50 / 20000.0 * 1.25 + 5 / 1500.0).Within(1e-12));
        Assert.That(dense.VolumePerUnit, Is.GreaterThan(0));
        Assert.That(DropPodPacking.PackVolumeM3(1, 0), Is.EqualTo(dense.VolumePerUnit), "the client's preview counts the same");

        // Packing never takes less room than the goods.
        foreach (var goods in new ICargoable[] { Iron, Fuel, heavy })
        {
            var packed = new PackedCargo(goods);
            Assert.That(packed.VolumePerUnit, Is.GreaterThan(packed.UnitsPerPack * goods.VolumePerUnit), goods.Name);
            Assert.That(packed.MassPerUnit, Is.GreaterThan(packed.ContentKgPerPack), goods.Name);
        }
    }

    [Test]
    public void PackInDropPods_OnLoad_PacksTheGoodsIntoTheHold_WithTheShellOverhead()
    {
        var (earth, ship) = ColonyAndFreighter("Earth", 400_000, warehouse: 1e6, spaceport: true);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var ground)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        ground.AddCargoByUnit(Iron, 1005);
        ground.TypeStores.Add("fuel-storage", new TypeStore(1e6));
        ground.AddCargoByUnit(Fuel, 300);
        // ADA-352: the Spaceport burns RP-1 to lift the packs.
        var rp1 = (Data.CargoGoods.GetAny("rp-1") ?? Data.LockedCargoGoods.GetAny("rp-1"))!;
        CargoTransferProcessor.AddRemoveCargoMass(earth, rp1, 100_000);

        var result = Transfer(earth, ship, Iron, 1005, pack: true);
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Transfer(earth, ship, Fuel, 300, pack: true).Accepted, Is.True);
        Assert.That(ground.GetUnitsStored(Iron, false), Is.EqualTo(5), "1000 escrowed as 20 packs, 5 left over");

        if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var data in ground.EscroItems.ToList())
            Run(data, 3600);
        Assert.That(ground.GetUnitsStored(Iron, false), Is.EqualTo(5));
        Assert.That(ground.GetUnitsStored(Fuel, false), Is.EqualTo(0));
        Assert.That(hold.GetUnitsStored(Iron, false), Is.EqualTo(0), "nothing aboard unpacked");

        var iron = PackedCargo.In(hold, Iron)!;
        var fuel = PackedCargo.In(hold, Fuel)!;
        Assert.That(hold.GetUnitsStored(iron, false), Is.EqualTo(20), "20 packs");
        Assert.That(hold.GetUnitsStored(fuel, false), Is.EqualTo(6));
        Assert.That(hold.TotalStoredMass, Is.EqualTo(1100 + 330).Within(1e-6), "the goods and a tenth more for the shells");
        Assert.That(hold.TypeStores.ContainsKey("fuel-storage"), Is.False, "packed fuel rides in the general hold");
        Assert.That(hold.TypeStores[CoreIds.GeneralStorage].FreeVolume, Is.EqualTo(1e6 - 20 * iron.VolumePerUnit - 6 * fuel.VolumePerUnit).Within(1e-6));
        Assert.That(20 * iron.VolumePerUnit + 6 * fuel.VolumePerUnit, Is.GreaterThan(1.25 * (1000 * 0.001 + 300 * 0.0012)), "more room than the goods alone");
        Assert.That(ground.TotalStoredMass - ground.GetMassStored(rp1, false) - ground.GetMassStored(Parts, false), Is.EqualTo(5).Within(1e-6), "the warehouse lost the goods' own mass");
        Assert.That(ground.GetUnitsStored(Parts, false), Is.EqualTo(10_000 - 100 - 30), "and the parts for the shells");

        // Packing again adds to the same packs.
        ground.AddCargoByUnit(Iron, 95);
        Assert.That(Transfer(earth, ship, Iron, 100, pack: true).Accepted, Is.True);
        foreach (var data in ground.EscroItems.ToList())
            Run(data, 3600);
        Assert.That(hold.GetUnitsStored(iron, false), Is.EqualTo(22));
        Assert.That(hold.TypeStores[CoreIds.GeneralStorage].CurrentStoreInUnits.Keys.Count(k => hold.TypeStores[CoreIds.GeneralStorage].Cargoables[k] is PackedCargo { Contents.ID: 9201 }),
            Is.EqualTo(1), "one packed row for iron");
    }

    [Test]
    public void PackInDropPods_ThatIsCancelled_PutsTheGoodsBackUnpacked()
    {
        var (earth, ship) = ColonyAndFreighter("Earth", 400_000, warehouse: 1e6, spaceport: true);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var ground)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        ground.AddCargoByUnit(Iron, 500);
        var data = new CargoTransferDataDB(earth, ship, new List<(ICargoable, long)> { (new PackedCargo(Iron), -10) });
        Assert.That(ground.GetUnitsStored(Parts, false), Is.EqualTo(9950), "the parts are held with the goods");
        Assert.That(ground.GetUnitsStored(Iron, false), Is.EqualTo(0));
        data.ReturnEscrow();
        Assert.That(ground.GetUnitsStored(Iron, false), Is.EqualTo(500));
        Assert.That(ground.GetUnitsStored(Parts, false), Is.EqualTo(10_000), "every part back");
        Assert.That(ground.TotalStoredMass, Is.EqualTo(10_500).Within(1e-6));
    }

    // ---- task 2: dropping and unpacking ----

    [Test]
    public void PackedCargo_DropsOntoBareMars_AndUnpacksIntoItsStores()
    {
        var (mars, ship) = ColonyAndFreighter("Mars", 300_000, warehouse: 100);
        var packed = PackedAboard(ship, Iron, 1000);
        Assert.That(SurfaceLaunch.Rate(ship, mars), Is.EqualTo(0), "Standard shuttles cannot land on Mars");
        string blocked = SurfaceLaunch.BlockedReason(ship, mars, _faction.Id)!;
        Assert.That(DropPods.TransferRejection(ship, mars, new ICargoable[] { packed }, blocked, _faction.Id), Is.Null, "the command takes it");

        RunTransfer(ship, mars, new List<(ICargoable, long)> { (packed, -20) }, 3 * 3600);
        var hold = ship.Blob<CargoStorageDB>();
        var ground = mars.Blob<CargoStorageDB>();
        Assert.That(hold.GetUnitsStored(packed, false), Is.EqualTo(0));
        Assert.That(hold.TotalStoredMass, Is.EqualTo(0).Within(1e-6), "the pods and their shells left the ship");
        Assert.That(ground.GetUnitsStored(Iron, false), Is.EqualTo(1000), "unpacked into iron, over the warehouse's room if need be");
        Assert.That(ground.GetUnitsStored(packed, false), Is.EqualTo(0), "no packed cargo on a colony");
        Assert.That(ground.TotalStoredMass - ground.GetMassStored(Parts, false), Is.EqualTo(1000).Within(1e-6), "the shells are expended (this bare faction does not know scrap: DropPodScrapTests)");

        if (!mars.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
        var landing = dropPodLandingsDB.Landings.Single();
        Assert.That((landing.Name, landing.Units, landing.Pods, landing.Atmosphere, landing.Cargo, landing.Deployed), Is.EqualTo(("Iron", 1000L, 2, true, true, false)));
        if (!ship.TryGetDataBlob<DropPodDropsDB>(out var dropPodDropsDB)) throw new KeyNotFoundException(nameof(DropPodDropsDB));
        Assert.That(dropPodDropsDB.Drops, Is.Not.Empty, "the system map's pods leaving the ship");
    }

    [Test]
    public void PackedFuel_DropsOntoBareLuna_OnRetroRockets_IntoAFuelStoreItDidNotHave()
    {
        var (luna, ship) = ColonyAndFreighter("Luna", 100_000);
        var packed = PackedAboard(ship, Fuel, 500);
        var leg = SurfaceLaunch.LegOf(ship, luna);
        Assert.That(leg.Atmosphere, Is.False);
        Assert.That(DropPods.CanDrop(ship, luna), "within the retro-rockets' reach from low orbit");
        Assert.That(SurfaceLaunch.Rate(ship, luna), Is.EqualTo(0), "Standard shuttles do not reach Luna's ground");

        RunTransfer(ship, luna, new List<(ICargoable, long)> { (packed, -10) }, 3 * 3600);
        Assert.That(luna.Blob<CargoStorageDB>().GetUnitsStored(Fuel, false), Is.EqualTo(500));
        var landing = luna.Blob<DropPodLandingsDB>().Landings.Single();
        Assert.That((landing.Atmosphere, landing.Cargo, landing.Pods), Is.EqualTo((false, true, 1)), "retro-rockets, one pod");
    }

    [Test]
    public void PackedCargo_OntoMercury_IsRefused_ByTheDropPodRule_AndNoHintPointsAtPods()
    {
        var (mercury, ship) = ColonyAndFreighter("Mercury", 200_000);
        var packed = PackedAboard(ship, Iron, 100);
        Assert.That(DropPods.CanDrop(ship, mercury), Is.False, "airless and too heavy for the retro-rockets");
        string blocked = SurfaceLaunch.BlockedReason(ship, mercury, _faction.Id)!;
        Assert.That(blocked, Does.Not.Contain("drop pods"), "packing would not help here");
        Assert.That(DropPods.TransferRejection(ship, mercury, new ICargoable[] { packed }, blocked, _faction.Id), Does.StartWith("Drop pods cannot land"));
    }

    [Test]
    public void PackedCargo_UnloadedAtASpaceport_UnpacksThere_AndBetweenShipsStaysPacked()
    {
        var (earth, ship) = ColonyAndFreighter("Earth", 400_000, warehouse: 1e6, spaceport: true);
        var packed = PackedAboard(ship, Iron, 200);
        RunTransfer(ship, earth, new List<(ICargoable, long)> { (packed, -4) }, 3600);
        Assert.That(earth.Blob<CargoStorageDB>().GetUnitsStored(Iron, false), Is.EqualTo(200));
        Assert.That(earth.Blob<CargoStorageDB>().TotalStoredMass - 10_000, Is.EqualTo(200).Within(1e-6), "shells expended (no scrap known here)");

        var (_, a) = ColonyAndFreighter("Mars", 300_000);
        var (_, b) = ColonyAndFreighter("Mars", 300_000);
        var onA = PackedAboard(a, Iron, 100);
        RunTransfer(a, b, new List<(ICargoable, long)> { (onA, -2) }, 3600);
        var bHold = b.Blob<CargoStorageDB>();
        Assert.That(bHold.GetUnitsStored(Iron, false), Is.EqualTo(0));
        Assert.That(bHold.GetUnitsStored(PackedCargo.In(bHold, Iron)!, false), Is.EqualTo(2), "still packed aboard the other ship");
    }

    // ---- task 3: the refusal and its hint ----

    [Test]
    public void UnpackedCargo_OntoBareMars_IsRefused_WithTheDropPodHint()
    {
        var (mars, ship) = ColonyAndFreighter("Mars", 300_000);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(Iron, 100);
        var result = Transfer(ship, mars, Iron, 100, pack: false);
        Assert.That(result.Accepted, Is.False);
        Assert.That(result.RejectionReason, Does.Contain("Drop a Prefab Spaceport first, or load cargo packed in drop pods"));
        Assert.That(SurfaceLaunch.NoSpaceportReason(ship, mars, _faction.Id), Does.Contain("load cargo packed in drop pods"));

        var packed = PackedAboard(ship, Iron, 100);
        var mixed = DropPods.TransferRejection(ship, mars, new ICargoable[] { packed, Iron }, SurfaceLaunch.BlockedReason(ship, mars, _faction.Id)!, _faction.Id);
        Assert.That(mixed, Does.Contain("cargo packed in drop pods").And.Contain("Iron cannot"));

        var accepted = Transfer(ship, mars, packed, 100, pack: false);
        Assert.That(accepted.Accepted, Is.True, accepted.RejectionReason);
    }

    // ---- task 4: the tutorial ----

    [Test]
    public void Tutorial_HasACargoDropPodsStep_AfterTheRefuel_SaidByTheCaptain()
    {
        var ids = TutorialDirector.Steps.Select(s => s.Id).ToList();
        int step = ids.IndexOf("cargo-drop-pods");
        Assert.That(ids.IndexOf("prefabs"), Is.LessThan(step), "the note follows the prefabs");
        Assert.That(step, Is.EqualTo(ids.IndexOf("refuel") + 1), "the refuel is the last action step");
        Assert.That(ids.IndexOf("migration"), Is.EqualTo(step + 1), "the migration note follows it");
        var pods = TutorialDirector.Steps[step];
        Assert.That(pods.Speaker, Is.EqualTo(CommsSpeakerRole.Captain));
        Assert.That(pods.Body, Does.Contain("Pack in drop pods").And.Contain("Prefab Spaceport").And.Contain("Cargo Shuttlebay is optional"));
        Assert.That(pods.Trigger, Is.EqualTo(TutorialTrigger.Acknowledge), "the shuttlebay is only a tip");
        Assert.That(pods.Targets, Is.EqualTo("transfer-pack"));
    }
}

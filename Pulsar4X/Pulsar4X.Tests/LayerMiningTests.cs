using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Phase 4: mines are tagged with a layer, rates and depletion are per layer, an unknown
/// layer yields nothing, by-products stay in their layer, and each mining tech only
/// bonuses its own layer. Test designs are built in the test. A Tweaker-template run
/// is included but ignored when mantle-mine / seabed-mine are not in the tree.
/// </summary>
[TestFixture]
public class LayerMiningTests
{
    [Test]
    public void AtbConstrArgs_DictAndLayer_BindViaActivator_AndSerialiseTheLayer()
    {
        var rates = new Dictionary<string, double> { ["iron"] = 13500 };
        var fromCtor = new MineResourcesAtbDB(rates, "Mantle");
        Assert.That(fromCtor.Layer, Is.EqualTo("mantle"));
        Assert.That(fromCtor.ResourcesPerEconTick["iron"], Is.EqualTo(13500));

        var crustDefault = new MineResourcesAtbDB(rates);
        Assert.That(crustDefault.Layer, Is.EqualTo("crust"));

        var viaActivator = (MineResourcesAtbDB)Activator.CreateInstance(
            typeof(MineResourcesAtbDB),
            new object[] { rates, "seabed" })!;
        Assert.That(viaActivator.Layer, Is.EqualTo("seabed"));

        var unknown = new MineResourcesAtbDB(rates, "deep");
        Assert.That(unknown.Layer, Is.EqualTo("crust"), "unrecognised layer loads as crust");

        string json = JsonConvert.SerializeObject(fromCtor);
        Assert.That(Newtonsoft.Json.Linq.JObject.Parse(json)["Layer"]?.ToString(), Is.EqualTo("mantle"),
            "Layer is written into the save JSON");
        var loaded = JsonConvert.DeserializeObject<MineResourcesAtbDB>(json);
        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.Layer, Is.EqualTo("mantle"));
    }

    [Test]
    public void OldCrustOnlyMine_StaysOnTheCrustView()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int ironId = Id(info, "iron");
        colony.AddComponent(Mine("crust", new Dictionary<string, long> { ["iron"] = 22500 }, "test-crust-iron"));
        if (!colony.TryGetDataBlob<MiningDB>(out var mining)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(mining.BaseMiningRate.Keys, Is.EquivalentTo(new[] { ironId }));
        Assert.That(mining.MantleBaseMiningRate, Is.Empty);
        Assert.That(mining.SeabedBaseMiningRate, Is.Empty);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB
            .TryGetComponentsByAttribute<MineResourcesAtbDB>(out var crustMines), Is.True);
        Assert.That(crustMines.Single().Design.GetAttribute<MineResourcesAtbDB>().Layer, Is.EqualTo("crust"));

        if (!body.TryGetDataBlob<MineralsDB>(out var deposits)) throw new KeyNotFoundException(nameof(MineralsDB));
        long before = deposits.Minerals[ironId].Amount.Actual;
        Assert.That(before, Is.GreaterThan(0));
        long? mantleBefore = deposits.MantleMinerals.TryGetValue(ironId, out var mantle)
            ? mantle.Amount.Actual
            : null;
        Tick(game, colony);
        Assert.That(deposits.Minerals[ironId].Amount.Actual, Is.LessThan(before));
        if (mantleBefore != null)
            Assert.That(deposits.MantleMinerals[ironId].Amount.Actual, Is.EqualTo(mantleBefore.Value),
                "a crust mine does not deplete the mantle");
    }

    [Test]
    public void DedicatedMine_ForEachLayer_MinesAndDepletesOnlyThatLayer()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int ironId = Id(info, "iron");
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        PutDeposit(minerals.Minerals, ironId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.MantleMinerals, ironId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.SeabedMinerals, ironId, 10_000_000, 0.5, info.FactionMask);
        long crustBefore = minerals.Minerals[ironId].Amount.Actual;
        long mantleBefore = minerals.MantleMinerals[ironId].Amount.Actual;
        long seabedBefore = minerals.SeabedMinerals[ironId].Amount.Actual;

        colony.AddComponent(Mine("mantle", new Dictionary<string, long> { ["iron"] = 10_000 }, "test-mantle-iron"));
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.BaseMiningRate, Is.Empty, "crust view");
        if (!colony.TryGetDataBlob<MiningDB>(out var colonyMiningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(colonyMiningDB.MantleBaseMiningRate[ironId], Is.EqualTo(10_000));
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB2)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB2.MantleActualMiningRate[ironId], Is.EqualTo(5_000), "10,000 at access 0.5");

        Tick(game, colony);
        Assert.That(minerals.MantleMinerals[ironId].Amount.Actual, Is.LessThan(mantleBefore));
        Assert.That(minerals.Minerals[ironId].Amount.Actual, Is.EqualTo(crustBefore), "crust iron is left alone");
        Assert.That(minerals.SeabedMinerals[ironId].Amount.Actual, Is.EqualTo(seabedBefore), "seabed iron is left alone");

        // A second mine on the seabed, after clearing the mantle one, depletes only the seabed.
        RemoveMines(colony);
        colony.AddComponent(Mine("seabed", new Dictionary<string, long> { ["iron"] = 10_000 }, "test-seabed-iron"));
        long mantleAfter = minerals.MantleMinerals[ironId].Amount.Actual;
        Tick(game, colony);
        Assert.That(minerals.SeabedMinerals[ironId].Amount.Actual, Is.LessThan(seabedBefore));
        Assert.That(minerals.MantleMinerals[ironId].Amount.Actual, Is.EqualTo(mantleAfter));
        Assert.That(minerals.Minerals[ironId].Amount.Actual, Is.EqualTo(crustBefore));
        Assert.That(MiningHelper.HasOcean(body), Is.True, "Earth is a valid seabed body");
    }

    [Test]
    public void UnknownLayer_MinesNothing_UntilGrantLayerAccess_RecalcsRates()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int ironId = Id(info, "iron");
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        PutDeposit(minerals.MantleMinerals, ironId, 10_000_000, 0.5, AccessLevel.None);
        long before = minerals.MantleMinerals[ironId].Amount.Actual;

        colony.AddComponent(Mine("mantle", new Dictionary<string, long> { ["iron"] = 10_000 }, "test-unknown-mantle"));
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.MantleActualMiningRate.ContainsKey(ironId)
                    && (colony.TryGetDataBlob<MiningDB>(out var miningDB2) ? miningDB2 : throw new KeyNotFoundException(nameof(MiningDB))).MantleActualMiningRate[ironId] != 0,
            Is.False, "unknown layer yields 0");

        Tick(game, colony);
        Assert.That(minerals.MantleMinerals[ironId].Amount.Actual, Is.EqualTo(before));

        minerals.GrantLayerAccess(DepositLayer.Mantle, info.FactionMask);
        MiningHelper.RefreshBodyMiningRates(body);
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB3)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB3.MantleActualMiningRate[ironId], Is.EqualTo(5_000));
        Tick(game, colony);
        Assert.That(minerals.MantleMinerals[ironId].Amount.Actual, Is.LessThan(before));
    }

    [Test]
    public void ByProducts_StayWithinTheirLayer()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int nickelId = Id(info, "nickel");
        int copperId = Id(info, "copper");
        int cobaltId = Id(info, "cobalt");
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        PutDeposit(minerals.Minerals, copperId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.MantleMinerals, nickelId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.MantleMinerals, copperId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.MantleMinerals, cobaltId, 10_000_000, 0.5, info.FactionMask);
        long crustCopper = minerals.Minerals[copperId].Amount.Actual;
        long mantleNickel = minerals.MantleMinerals[nickelId].Amount.Actual;
        long mantleCopper = minerals.MantleMinerals[copperId].Amount.Actual;
        long mantleCobalt = minerals.MantleMinerals[cobaltId].Amount.Actual;

        colony.AddComponent(Mine("mantle", new Dictionary<string, long>
        {
            ["nickel"] = 10_000,
            ["copper"] = 2_500,
            ["cobalt"] = 2_500,
        }, "test-mantle-nickel"));

        Tick(game, colony);
        Assert.That(minerals.MantleMinerals[nickelId].Amount.Actual, Is.LessThan(mantleNickel));
        Assert.That(minerals.MantleMinerals[copperId].Amount.Actual, Is.LessThan(mantleCopper));
        Assert.That(minerals.MantleMinerals[cobaltId].Amount.Actual, Is.LessThan(mantleCobalt));
        Assert.That(minerals.Minerals[copperId].Amount.Actual, Is.EqualTo(crustCopper),
            "crust copper is not a by-product of a mantle nickel mine");
    }

    /// <summary>
    /// Regolith by-product (Jon's M1, 9 Dec 2026): an ore's regolith comes from the regolith deposit of the same layer.
    /// Regolith is crust only, so a mantle mine gives none, and a crust mine on a body with no regolith gives none.
    /// </summary>
    [Test]
    public void RegolithByProduct_ComesOnlyFromARegolithDepositInTheSameLayer()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int ironId = Id(info, "iron");
        int regolithId = Id(info, "regolith");
        var regolith = info.Data.CargoGoods.GetAny("regolith")!;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        var rates = MineRates.Dict(info.Data, "iron", 10_000).ToDictionary(kv => kv.Key, kv => (long)kv.Value);
        Assert.That(rates["regolith"], Is.EqualTo(2_500), "iron brings up regolith at 25%");

        Assert.That(!minerals.MantleMinerals.TryGetValue(regolithId, out var mantleRegolith) || mantleRegolith.Amount.Actual == 0,
            Is.True, "regolith is crust only");
        PutDeposit(minerals.MantleMinerals, ironId, 10_000_000, 0.5, info.FactionMask);
        colony.AddComponent(Mine("mantle", rates, "test-mantle-iron-regolith"));
        long stock = storage.GetUnitsStored(regolith, false);
        Tick(game, colony);
        Assert.That(storage.GetUnitsStored(regolith, false), Is.EqualTo(stock), "a mantle mine gives no regolith");

        RemoveMines(colony);
        var crustRegolith = minerals.Minerals[regolithId];
        minerals.Minerals.Remove(regolithId);
        colony.AddComponent(Mine("crust", rates, "test-crust-iron-regolith"));
        Tick(game, colony);
        Assert.That(storage.GetUnitsStored(regolith, false), Is.EqualTo(stock), "no crust regolith deposit, no regolith");

        minerals.Minerals[regolithId] = crustRegolith;
        MineResourcesProcessor.CalcMaxRate(colony);
        Tick(game, colony);
        Assert.That(storage.GetUnitsStored(regolith, false), Is.GreaterThan(stock), "with the crust deposit it comes up");
    }

    /// <summary>
    /// Regolith answer 9 (C2): a by-product never stops a mine. The main ore takes the room first; the by-product is dug
    /// all the same, and what does not fit is thrown away. The main ore still stops, as before, when it has no room.
    /// </summary>
    [Test]
    public void AFullStore_DiscardsTheByProduct_AndLeavesTheMainOreAsBefore()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int ironId = Id(info, "iron");
        int regolithId = Id(info, "regolith");
        var iron = info.Data.CargoGoods.GetAny("iron")!;
        var regolith = info.Data.CargoGoods.GetAny("regolith")!;
        var filler = info.Data.CargoGoods.GetAny("tungsten")!;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var store = storage.TypeStores[iron.CargoTypeID];
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        PutDeposit(minerals.Minerals, ironId, 1_000_000_000, 1, info.FactionMask);
        PutDeposit(minerals.Minerals, regolithId, 1_000_000_000, 1, info.FactionMask);
        colony.AddComponent(Mine("crust", new Dictionary<string, long> { ["iron"] = 10_000, ["regolith"] = 2_500 }, "test-iron-with-regolith"));
        Assert.That(MineResourcesProcessor.MainProducts(colony), Is.EquivalentTo(new[] { (DepositLayer.Crust, "iron") }),
            "regolith, below the mine's top rate, is its by-product");

        // A day with room to spare: what one day digs.
        long ironStock = storage.GetUnitsStored(iron, false), regolithStock = storage.GetUnitsStored(regolith, false);
        Tick(game, colony);
        long ironPerDay = storage.GetUnitsStored(iron, false) - ironStock;
        long regolithPerDay = storage.GetUnitsStored(regolith, false) - regolithStock;
        Assert.That(ironPerDay, Is.GreaterThan(0));
        Assert.That(regolithPerDay, Is.GreaterThan(0));

        // Room for the day's iron and half a unit of regolith: the iron goes in whole, the regolith is dug and thrown away.
        double room = ironPerDay * iron.VolumePerUnit + 0.5 * regolith.VolumePerUnit;
        storage.AddCargoByUnit(filler, (long)Math.Floor((store.FreeVolume - room) / filler.VolumePerUnit));
        Assert.That(store.FreeVolume, Is.LessThan(ironPerDay * iron.VolumePerUnit + regolith.VolumePerUnit));
        ironStock = storage.GetUnitsStored(iron, false);
        regolithStock = storage.GetUnitsStored(regolith, false);
        long ironDeposit = minerals.Minerals[ironId].Amount.Actual, regolithDeposit = minerals.Minerals[regolithId].Amount.Actual;
        Tick(game, colony);
        Assert.That(storage.GetUnitsStored(iron, false) - ironStock, Is.EqualTo(ironPerDay), "the main ore is stored whole");
        Assert.That(storage.GetUnitsStored(regolith, false), Is.EqualTo(regolithStock), "no room for the by-product");
        Assert.That(minerals.Minerals[ironId].Amount.Actual, Is.EqualTo(ironDeposit - ironPerDay));
        Assert.That(minerals.Minerals[regolithId].Amount.Actual, Is.EqualTo(regolithDeposit - regolithPerDay), "it was dug and discarded");

        // Quite full: the iron stops as it always has (nothing stored, its deposit untouched); the regolith is still dug and lost.
        storage.AddCargoByUnit(filler, (long)Math.Floor(store.FreeVolume / filler.VolumePerUnit));
        ironStock = storage.GetUnitsStored(iron, false);
        ironDeposit = minerals.Minerals[ironId].Amount.Actual;
        regolithDeposit = minerals.Minerals[regolithId].Amount.Actual;
        Assert.DoesNotThrow(() => Tick(game, colony));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(ironStock));
        Assert.That(minerals.Minerals[ironId].Amount.Actual, Is.EqualTo(ironDeposit), "a main ore with no room is not dug");
        Assert.That(storage.GetUnitsStored(regolith, false), Is.EqualTo(regolithStock));
        Assert.That(minerals.Minerals[regolithId].Amount.Actual, Is.EqualTo(regolithDeposit - regolithPerDay));
    }

    [Test]
    public void EachLayerTech_HelpsOnlyItsOwnLayer()
    {
        var (game, colony, info, body) = EarthClearedOfMines();
        int ironId = Id(info, "iron");
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        PutDeposit(minerals.Minerals, ironId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.MantleMinerals, ironId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.SeabedMinerals, ironId, 10_000_000, 0.5, info.FactionMask);

        colony.AddComponent(Mine("crust", new Dictionary<string, long> { ["iron"] = 10_000 }, "test-tech-crust"));
        colony.AddComponent(Mine("mantle", new Dictionary<string, long> { ["iron"] = 10_000 }, "test-tech-mantle"));
        colony.AddComponent(Mine("seabed", new Dictionary<string, long> { ["iron"] = 10_000 }, "test-tech-seabed"));

        if (!colony.TryGetDataBlob<MiningDB>(out var mining)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(mining.ActualMiningRate[ironId], Is.EqualTo(5_000));
        Assert.That(mining.MantleActualMiningRate[ironId], Is.EqualTo(5_000));
        Assert.That(mining.SeabedActualMiningRate[ironId], Is.EqualTo(5_000));

        SetMiningTech(info.Data, MiningHelper.MantleMiningTechId, 4); // +0.20 → 0.70, 7000
        MiningHelper.RefreshFactionMiningRates(game, colony.FactionOwnerID);
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        mining = miningDB;
        Assert.That(mining.ActualMiningRate[ironId], Is.EqualTo(5_000), "crust tech was not raised");
        Assert.That(mining.MantleActualMiningRate[ironId], Is.EqualTo(7_000));
        Assert.That(mining.SeabedActualMiningRate[ironId], Is.EqualTo(5_000), "seabed tech was not raised");

        SetMiningTech(info.Data, MiningHelper.SeabedMiningTechId, 2); // +0.10 → 0.60, 6000
        MiningHelper.RefreshFactionMiningRates(game, colony.FactionOwnerID);
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB2)) throw new KeyNotFoundException(nameof(MiningDB));
        mining = miningDB2;
        Assert.That(mining.ActualMiningRate[ironId], Is.EqualTo(5_000));
        Assert.That(mining.MantleActualMiningRate[ironId], Is.EqualTo(7_000));
        Assert.That(mining.SeabedActualMiningRate[ironId], Is.EqualTo(6_000));

        SetMiningTech(info.Data, MiningHelper.CrustMiningTechId, 4);
        MiningHelper.RefreshFactionMiningRates(game, colony.FactionOwnerID);
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB3)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB3.ActualMiningRate[ironId], Is.EqualTo(7_000));
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB4)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB4.MantleActualMiningRate[ironId], Is.EqualTo(7_000));
        if (!colony.TryGetDataBlob<MiningDB>(out var miningDB5)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB5.SeabedActualMiningRate[ironId], Is.EqualTo(6_000));
    }

    [Test]
    public void TweakerTemplates_WhenPresent_DesignAMantleAndSeabedMineAndRunThem()
    {
        var store = LoadWarp();
        if (store.ComponentTemplates == null
            || !store.ComponentTemplates.ContainsKey("mantle-mine")
            || !store.ComponentTemplates.ContainsKey("seabed-mine"))
        {
            Assert.Ignore("Tweaker's mantle-mine / seabed-mine templates are not in this tree");
        }

        var (game, colony, info, body) = EarthClearedOfMines();
        Assert.That(MiningHelper.HasOcean(body), Is.True);
        Assert.That(MiningHelper.HasMantle(body), Is.True);
        int ironId = Id(info, "iron");
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        // Known layers, predictable accessibility so the tick is visible.
        PutDeposit(minerals.MantleMinerals, ironId, 10_000_000, 0.5, info.FactionMask);
        PutDeposit(minerals.SeabedMinerals, ironId, 10_000_000, 0.5, info.FactionMask);
        long mantleBefore = minerals.MantleMinerals[ironId].Amount.Actual;
        long seabedBefore = minerals.SeabedMinerals[ironId].Amount.Actual;
        long crustIron = minerals.Minerals.TryGetValue(ironId, out var crustDep) ? crustDep.Amount.Actual : 0;

        EnsureUnlocked(info.Data, "tech-mantle-survey");
        EnsureUnlocked(info.Data, "tech-seabed-survey");
        EnsureUnlocked(info.Data, "mantle-mine");
        EnsureUnlocked(info.Data, "seabed-mine");

        if (!colony.GetFactionOwner.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        ComponentDesigner.StartResearched = true;
        ComponentDesign mantleDesign, seabedDesign;
        try
        {
            var mantleDesigner = DesignerInputs.Build(
                info.Data, techs, store.ComponentTemplates["mantle-mine"],
                new[] { new DesignerInput("Mineral Type", StringValue: "Iron") });
            mantleDesign = mantleDesigner.CreateDesign(colony.GetFactionOwner);
            var seabedDesigner = DesignerInputs.Build(
                info.Data, techs, store.ComponentTemplates["seabed-mine"],
                new[] { new DesignerInput("Mineral Type", StringValue: "Iron") });
            seabedDesign = seabedDesigner.CreateDesign(colony.GetFactionOwner);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }

        var mantleAtb = mantleDesign.GetAttribute<MineResourcesAtbDB>();
        Assert.That(mantleAtb.Layer, Is.EqualTo("mantle"));
        Assert.That(mantleAtb.ResourcesPerEconTick["iron"], Is.EqualTo(13500), "0.6x of 22,500 at area 1 km2, tech 0");
        var seabedAtb = seabedDesign.GetAttribute<MineResourcesAtbDB>();
        Assert.That(seabedAtb.Layer, Is.EqualTo("seabed"));
        Assert.That(seabedAtb.ResourcesPerEconTick["iron"], Is.EqualTo(22500));

        colony.AddComponent(mantleDesign);
        colony.AddComponent(seabedDesign);
        StaffAndPower(colony);

        Tick(game, colony);
        Assert.That(minerals.MantleMinerals[ironId].Amount.Actual, Is.LessThan(mantleBefore), "mantle iron was mined");
        Assert.That(minerals.SeabedMinerals[ironId].Amount.Actual, Is.LessThan(seabedBefore), "seabed iron was mined");
        if (crustDep != null)
            Assert.That(minerals.Minerals[ironId].Amount.Actual, Is.EqualTo(crustIron), "crust iron is left alone");
    }

    // ---- helpers ----

    static ComponentDesign Mine(string layer, Dictionary<string, long> rates, string id)
    {
        var design = new ComponentDesign
        {
            UniqueID = id,
            Name = layer + " mine",
            ComponentType = "Facility",
            ComponentMountType = ComponentMountType.PlanetInstallation,
            CrewReq = 0,
            MassPerUnit = 1,
        };
        var dict = rates.ToDictionary(kv => kv.Key, kv => (double)kv.Value);
        design.AttributesByType[typeof(MineResourcesAtbDB)] = new MineResourcesAtbDB(dict, layer);
        return design;
    }

    static (Game game, Entity colony, FactionInfoDB info, Entity body) EarthClearedOfMines()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(species);
        var earthBody = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol, earthBody, store.Colonies["colony-earth"]);
        RemoveMines(earth);
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        return (game, earth, playerFactionInfoDB, colonyInfoDB.PlanetEntity);
    }

    static void RemoveMines(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        if (instances.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var mines))
        {
            foreach (var mine in mines.ToList())
                colony.RemoveComponent(mine);
        }
    }

    static void Tick(Game game, Entity colony)
    {
        var pass = new MineResourcesProcessor();
        pass.Init(game);
        pass.ProcessEntity(colony, 0);
    }

    static void PutDeposit(Dictionary<int, MineralDeposit> layer, int id, long amount, double accessibility, int factionMask)
    {
        layer[id] = new MineralDeposit
        {
            Accessibility = accessibility,
            HalfOriginalAmount = Math.Max(1, amount / 2),
            Amount = new Masked<long>(amount, factionMask),
        };
    }

    static void PutDeposit(Dictionary<int, MineralDeposit> layer, int id, long amount, double accessibility, AccessLevel access)
    {
        layer[id] = new MineralDeposit
        {
            Accessibility = accessibility,
            HalfOriginalAmount = Math.Max(1, amount / 2),
            Amount = new Masked<long>(amount, access),
        };
    }

    static int Id(FactionInfoDB info, string cargoId) => info.Data.CargoGoods[cargoId].ID;

    static void SetMiningTech(FactionDataStore data, string techId, int level)
    {
        if (data.LockedTechs != null && data.LockedTechs.ContainsKey(techId))
            data.Unlock(techId);
        if (!data.Techs.ContainsKey(techId))
        {
            data.Techs[techId] = new Tech(new TechBlueprint
            {
                UniqueID = techId,
                Name = techId,
                MaxLevel = 5,
                CostFormula = "(1 + [Level]) * 1000",
                DataFormula = "[Level] * 0.05",
            });
        }
        data.Techs[techId].Level = level;
        Assert.That(data.Techs[techId].TechDataFormula(), Is.EqualTo(level * 0.05).Within(1e-9));
    }

    static void EnsureUnlocked(FactionDataStore data, string id)
    {
        if (data.LockedTechs != null && data.LockedTechs.ContainsKey(id))
            data.Unlock(id);
    }

    static void StaffAndPower(Entity colony)
    {
        // Tweaker mines have CrewReq and a Mining-tier draw. Founding already attached a
        // workforce record; AddComponent recalcs it, so staff the colony and mark the grid
        // satisfied so the tick can run.
        if (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) && colonyInfo.Population.Count > 0)
        {
            Workforce.Recalc(colony);
            long need = 1000;
            if (colony.TryGetDataBlob<ColonyWorkforceDB>(out var workforce))
                need = Math.Max(need, workforce.Required + 100);
            int speciesId = colonyInfo.Population.Keys.First();
            colonyInfo.Population[speciesId] = Math.Max(colonyInfo.Population[speciesId], need);
            Workforce.Recalc(colony, initial: true);
        }

        ColonyPowerProcessor.Recalc(colony);
        if (colony.TryGetDataBlob<ColonyPowerDB>(out var power))
        {
            foreach (var tier in power.DemandByTier.Keys.ToList())
                power.TierSatisfaction[tier] = 1;
            power.TierSatisfaction[PowerTier.Mining] = 1;
        }
    }

    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }
}

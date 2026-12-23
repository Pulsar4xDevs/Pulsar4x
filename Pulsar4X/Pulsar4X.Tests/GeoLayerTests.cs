using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

[TestFixture]
public class GeoLayerTests
{
    [Test]
    public void GenerateRandom_CrustIsUnchanged_WhenLayersAreGenerated()
    {
        var (game, sys) = TinyGame();
        var minerals = game.StartingGameData.Minerals.Values.ToList();
        var info = new SystemBodyInfoDB { BodyType = BodyType.Terrestrial };
        var mass = MassVolumeDB.NewFromMassAndRadius_m(6e24, 6_371_000);

        sys.RNG = new Random(42);
        var first = MineralDepositFactory.GenerateRandom(game.GalaxyGen.Settings, minerals, sys, info, mass);
        Assert.That(first, Is.Not.Null);
        double afterFirst = sys.RNGNextDouble();

        sys.RNG = new Random(42);
        var second = MineralDepositFactory.GenerateRandom(game.GalaxyGen.Settings, minerals, sys, info, mass);
        Assert.That(second, Is.Not.Null);

        var body = AddBody(sys, BodyType.Terrestrial, second!);
        MineralDepositFactory.EnsureLayers(body);
        double afterSecond = sys.RNGNextDouble();

        Assert.That(afterSecond, Is.EqualTo(afterFirst), "layer generation must not advance system.RNG");
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        AssertSameCrust(first!, mineralsDB);
    }

    [Test]
    public void HasOcean_EarthYes_LunaNo_OceanFlagYes()
    {
        var (game, store) = LoadSol();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        Assert.That(MiningHelper.HasOcean(earth), Is.True, "Earth's hydrosphere extent is 71");
        Assert.That(MiningHelper.HasOcean(luna), Is.False, "Luna has no ocean");

        var sys = sol;
        var flagged = AddBody(sys, BodyType.Moon, new MineralsDB(), ocean: true);
        Assert.That(MiningHelper.HasOcean(flagged), Is.True, "the blueprint Ocean flag is enough");
        if (!flagged.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        Assert.That(systemBodyInfoDB.Ocean, Is.True);
    }

    [Test]
    public void Mantle_IsOnlyOnTerrestrialMoonAndDwarfPlanet()
    {
        var (game, sys) = TinyGame();
        BoostLayerAbundance(game, DepositLayer.Mantle, 10);

        foreach (var type in new[] { BodyType.Terrestrial, BodyType.Moon, BodyType.DwarfPlanet })
        {
            var body = AddBody(sys, type, new MineralsDB());
            Assert.That(MiningHelper.HasMantle(body), Is.True, type.ToString());
            MineralDepositFactory.EnsureLayers(body);
            if (!body.TryGetDataBlob<MineralsDB>(out var bodyMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
            Assert.That(bodyMineralsDB.LayersGenerated, Is.True);
        }

        foreach (var type in new[] { BodyType.Asteroid, BodyType.Comet, BodyType.GasGiant, BodyType.IceGiant, BodyType.GasDwarf })
        {
            var body = AddBody(sys, type, new MineralsDB());
            Assert.That(MiningHelper.HasMantle(body), Is.False, type.ToString());
            MineralDepositFactory.EnsureLayers(body);
            if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
            Assert.That(minerals.LayersGenerated, Is.True);
            Assert.That(minerals.For(DepositLayer.Mantle), Is.Empty, type + " must not get a mantle layer");
        }
    }

    [Test]
    public void EnsureLayers_GeneratesMissingLayersOnce_ForAnOldSave()
    {
        var (game, sys) = TinyGame();
        BoostLayerAbundance(game, DepositLayer.Mantle, 10);
        BoostLayerAbundance(game, DepositLayer.Seabed, 10);

        var minerals = new MineralsDB();
        var crustId = game.StartingGameData.Minerals.Values.First().ID;
        minerals.Minerals[crustId] = new MineralDeposit
        {
            Accessibility = 0.5,
            Amount = new Masked<long>(1000, AccessLevel.None),
            HalfOriginalAmount = 500,
        };
        Assert.That(minerals.LayersGenerated, Is.False);

        var body = AddBody(sys, BodyType.Terrestrial, minerals, hydro: true, hydroExtent: 71);
        MineralDepositFactory.EnsureLayers(body);

        if (!body.TryGetDataBlob<MineralsDB>(out var db)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(db.LayersGenerated, Is.True);
        Assert.That(db.Minerals[crustId].Amount.Actual, Is.EqualTo(1000), "crust on an old save is left alone");
        Assert.That(db.For(DepositLayer.Mantle), Is.Not.Empty);
        Assert.That(db.For(DepositLayer.Seabed), Is.Not.Empty);
        foreach (var deposit in db.For(DepositLayer.Mantle).Values)
        {
            Assert.That(deposit.Accessibility, Is.InRange(
                MineralDepositFactory.MantleMinAccessibility, MineralDepositFactory.MantleMaxAccessibility));
        }
        foreach (var deposit in db.For(DepositLayer.Seabed).Values)
        {
            Assert.That(deposit.Accessibility, Is.InRange(
                MineralDepositFactory.SeabedMinAccessibility, MineralDepositFactory.SeabedMaxAccessibility));
        }

        int mantleCount = db.For(DepositLayer.Mantle).Count;
        int seabedCount = db.For(DepositLayer.Seabed).Count;
        MineralDepositFactory.EnsureLayers(body);
        Assert.That(db.For(DepositLayer.Mantle).Count, Is.EqualTo(mantleCount));
        Assert.That(db.For(DepositLayer.Seabed).Count, Is.EqualTo(seabedCount));
    }

    [Test]
    public void Projector_HidesMantleAndSeabedUntilGranted()
    {
        var (game, sys) = TinyGame();
        var faction = FactionFactory.CreateBasicFaction(game, "Viewer", "VW", 0);
        faction.FactionOwnerID = faction.Id;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        game.Factions[faction.Id] = faction;
        foreach (var good in info.Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            info.Data.Unlock(good);

        var mineral = info.Data.CargoGoods.GetMineralsList().First();
        var minerals = new MineralsDB();
        minerals.Minerals[mineral.ID] = new MineralDeposit
        {
            Accessibility = 0.8,
            Amount = new Masked<long>(2000, AccessLevel.None),
            HalfOriginalAmount = 1000,
        };
        minerals.MantleMinerals[mineral.ID] = new MineralDeposit
        {
            Accessibility = 0.2,
            Amount = new Masked<long>(6000, AccessLevel.None),
            HalfOriginalAmount = 3000,
        };
        minerals.SeabedMinerals[mineral.ID] = new MineralDeposit
        {
            Accessibility = 0.15,
            Amount = new Masked<long>(4000, AccessLevel.None),
            HalfOriginalAmount = 2000,
        };
        minerals.LayersGenerated = true;

        var body = AddBody(sys, BodyType.Terrestrial, minerals, hydro: true, hydroExtent: 71);
        minerals.GrantFactionPartialAccess(info.FactionMask);

        var projector = new Pulsar4X.Engine.Api.GameProjector(game);
        var view = projector.ProjectEntity(body, faction.Id).GetView<MineralDepositsView>();
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Deposits, Is.Not.Empty);
        Assert.That(view.Deposits.All(r => r.Layer == DepositLayer.Crust), Is.True);
        Assert.That(view.Deposits.Any(r => r.MineralId == mineral.ID && r.Layer == DepositLayer.Crust), Is.True);

        minerals.GrantLayerAccess(DepositLayer.Mantle, info.FactionMask);
        view = projector.ProjectEntity(body, faction.Id).GetView<MineralDepositsView>();
        Assert.That(view!.Deposits.Any(r => r.Layer == DepositLayer.Mantle && r.MineralId == mineral.ID), Is.True);
        Assert.That(view.Deposits.Any(r => r.Layer == DepositLayer.Seabed), Is.False);

        minerals.GrantLayerAccess(DepositLayer.Seabed, info.FactionMask);
        view = projector.ProjectEntity(body, faction.Id).GetView<MineralDepositsView>();
        Assert.That(view!.Deposits.Any(r => r.Layer == DepositLayer.Seabed && r.MineralId == mineral.ID), Is.True);
    }

    [Test]
    public void FoundingGrant_StaysCrustOnly()
    {
        var (game, sys) = TinyGame();
        var faction = FactionFactory.CreateBasicFaction(game, "Founder", "FD", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var mineral = game.StartingGameData.Minerals.Values.First();
        var minerals = new MineralsDB();
        minerals.Minerals[mineral.ID] = new MineralDeposit
        {
            Accessibility = 0.5,
            Amount = new Masked<long>(1000, AccessLevel.None),
            HalfOriginalAmount = 500,
        };
        minerals.MantleMinerals[mineral.ID] = new MineralDeposit
        {
            Accessibility = 0.2,
            Amount = new Masked<long>(3000, AccessLevel.None),
            HalfOriginalAmount = 1500,
        };
        minerals.LayersGenerated = true;

        minerals.GrantFactionPartialAccess(info.FactionMask);
        minerals.GrantFactionAccess(info.FactionMask);
        Assert.That(minerals.Minerals[mineral.ID].Amount.GetAccess(info.FactionMask), Is.EqualTo(AccessLevel.Full));
        Assert.That(minerals.For(DepositLayer.Mantle)[mineral.ID].Amount.GetAccess(info.FactionMask), Is.EqualTo(AccessLevel.None));
    }

    [Test]
    public void BlueprintOverride_AndLayerAbundanceLoading()
    {
        var missing = new MineralBlueprint { Name = "Unset" };
        Assert.That(MineralDepositFactory.LayerAbundanceFor(missing, DepositLayer.Mantle), Is.EqualTo(1.0));
        Assert.That(MineralDepositFactory.LayerAbundanceFor(missing, DepositLayer.Seabed), Is.EqualTo(0.0));
        Assert.That(MineralDepositFactory.LayerAbundanceFor(missing, DepositLayer.Crust), Is.EqualTo(1.0));

        var loaded = JsonConvert.DeserializeObject<MineralBlueprint>(
            """{"Name":"Testium","LayerAbundance":{"Mantle":2.5,"Seabed":0.4},"Abundance":{"Terrestrial":0.8}}""");
        Assert.That(loaded, Is.Not.Null);
        Assert.That(MineralDepositFactory.LayerAbundanceFor(loaded!, DepositLayer.Mantle), Is.EqualTo(2.5));
        Assert.That(MineralDepositFactory.LayerAbundanceFor(loaded!, DepositLayer.Seabed), Is.EqualTo(0.4));

        var (game, store) = LoadSol();
        var fromData = game.StartingGameData.Minerals.Values.First();
        if (fromData.LayerAbundance == null)
        {
            // Tweaker has not shipped per-layer weights yet; the engine default still applies.
            Assert.That(MineralDepositFactory.LayerAbundanceFor(fromData, DepositLayer.Mantle), Is.EqualTo(1.0));
            Assert.That(MineralDepositFactory.LayerAbundanceFor(fromData, DepositLayer.Seabed), Is.EqualTo(0.0));
        }

        var sys = game.Systems.Single(s => s.ID == "system-sol");
        var mineral = game.StartingGameData.Minerals.Values.First();
        var body = AddBody(sys, BodyType.Terrestrial, new MineralsDB(), hydro: true, hydroExtent: 71);
        var mantleList = new List<SystemBodyBlueprint.StartingMineralBlueprint>
        {
            new() { Id = mineral.UniqueID, Abundance = 0.2, Accessibility = 0.25 },
        };
        var seabedList = new List<SystemBodyBlueprint.StartingMineralBlueprint>
        {
            new() { Id = mineral.UniqueID, Abundance = 0.1, Accessibility = 0.12 },
        };
        MineralDepositFactory.EnsureLayers(body, mantleList, seabedList);

        if (!body.TryGetDataBlob<MineralsDB>(out var db)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(db.For(DepositLayer.Mantle).ContainsKey(mineral.ID), Is.True);
        Assert.That(db.For(DepositLayer.Mantle)[mineral.ID].Accessibility, Is.EqualTo(0.25).Within(1e-9));
        long expectedMantle = (long)Math.Round(game.GalaxyGen.Settings.MaxMineralAmmountByBodyType[BodyType.Terrestrial] * 0.2);
        Assert.That(db.For(DepositLayer.Mantle)[mineral.ID].Amount.Actual, Is.EqualTo(expectedMantle));
        Assert.That(db.For(DepositLayer.Seabed)[mineral.ID].Accessibility, Is.EqualTo(0.12).Within(1e-9));
    }

    static void AssertSameCrust(MineralsDB expected, MineralsDB actual)
    {
        Assert.That(actual.Minerals.Count, Is.EqualTo(expected.Minerals.Count));
        foreach (var (id, deposit) in expected.Minerals)
        {
            Assert.That(actual.Minerals.ContainsKey(id), Is.True);
            Assert.That(actual.Minerals[id].Amount.Actual, Is.EqualTo(deposit.Amount.Actual));
            Assert.That(actual.Minerals[id].Accessibility, Is.EqualTo(deposit.Accessibility));
        }
    }

    static void BoostLayerAbundance(Game game, DepositLayer layer, double multiplier)
    {
        foreach (var mineral in game.StartingGameData.Minerals.Values)
        {
            mineral.LayerAbundance ??= new Dictionary<string, double>();
            mineral.LayerAbundance[layer.ToString()] = multiplier;
        }
    }

    static Entity AddBody(
        StarSystem sys,
        BodyType type,
        MineralsDB minerals,
        bool ocean = false,
        bool hydro = false,
        decimal hydroExtent = 0)
    {
        var blobs = new List<BaseDataBlob>
        {
            new NameDB("LayerBody"),
            new SystemBodyInfoDB { BodyType = type, Ocean = ocean },
            MassVolumeDB.NewFromMassAndRadius_m(6e24, 6_371_000),
            minerals,
            new PositionDB(),
        };
        if (hydro || hydroExtent > 0)
            blobs.Add(new AtmosphereDB(1f, hydro, hydroExtent, 1f, 0f, 15f, new Dictionary<string, float>()));

        var body = Entity.Create();
        sys.AddEntity(body, blobs);
        return body;
    }

    static (Game game, StarSystem sys) TinyGame()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false, MasterSeed = 12345678 }, store);
        game.Settings.EnforceSingleThread = true;
        var sys = new StarSystem();
        sys.Initialize(game, "LayerTest", -1);
        return (game, sys);
    }

    static (Game game, ModDataStore store) LoadSol()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false, MasterSeed = 12345678 }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        return (game, store);
    }
}

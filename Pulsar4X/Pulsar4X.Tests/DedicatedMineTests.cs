using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Dedicated mines list their main mineral at five times a general mine's per-mineral rate
/// (same as the ice mine), plus any geologic by-product at a quarter of that rate.
/// They deplete only the deposits in that dictionary.
/// </summary>
[TestFixture]
public class DedicatedMineTests
{
    static readonly string[] Minerals =
    {
        "hydrocarbons", "iron", "aluminium", "copper", "titanium", "lithium", "chromium",
        "fissionables", "silicon", "graphite", "tungsten", "nickel", "water", "rare-earth-elements", "regolith"
    };

    // Main mineral id -> by-product ids at 25 % of the dedicated main rate.
    static readonly Dictionary<string, string[]> ByProducts = new()
    {
        ["nickel"] = new[] { "copper" },
        ["titanium"] = new[] { "iron" },
        ["rare-earth-elements"] = new[] { "fissionables" },
    };

    [Test]
    public void DedicatedMine_ListsItsMineralAndByProducts_AtTheExpectedRates()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);
        var generic = Design(faction, data, store, "default-design-mine");
        var genericRates = generic.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
        Assert.That(genericRates["iron"], Is.EqualTo(4500));

        foreach (var id in Minerals)
        {
            string designId = DesignId(id);
            var rates = Design(faction, data, store, designId).GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            var by = ByProducts.GetValueOrDefault(id, System.Array.Empty<string>());
            var expected = new[] { id }.Concat(by).ToArray();
            Assert.That(rates.Keys, Is.EquivalentTo(expected), designId);
            Assert.That(rates[id], Is.EqualTo(genericRates[id] * 5), designId);
            foreach (var bid in by)
                Assert.That(rates[bid], Is.EqualTo(genericRates[id] * 5 / 4), designId + " by-product " + bid);
        }
    }

    [Test]
    public void DedicatedIronMine_DepletesOnlyIron()
    {
        var (game, earth, info) = EarthWithMine("default-design-iron-mine");
        int ironId = info.Data.CargoGoods["iron"].ID;
        int copperId = info.Data.CargoGoods["copper"].ID;
        Assert.That(earth.GetDataBlob<MiningDB>().BaseMiningRate.Keys, Is.EquivalentTo(new[] { ironId }));

        var deposits = earth.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<MineralsDB>().Minerals;
        long ironBefore = deposits[ironId].Amount.Actual;
        long copperBefore = deposits[copperId].Amount.Actual;
        Assert.That(ironBefore, Is.GreaterThan(0));
        Assert.That(copperBefore, Is.GreaterThan(0));

        TickMine(game, earth);

        Assert.That(deposits[ironId].Amount.Actual, Is.LessThan(ironBefore), "the iron deposit is depleted");
        Assert.That(deposits[copperId].Amount.Actual, Is.EqualTo(copperBefore), "copper is left alone");
    }

    [Test]
    public void NickelMine_DepletesNickelAndCopper_ButNotIron()
    {
        var (game, earth, info) = EarthWithMine("default-design-nickel-mine");
        int nickelId = info.Data.CargoGoods["nickel"].ID;
        int copperId = info.Data.CargoGoods["copper"].ID;
        int ironId = info.Data.CargoGoods["iron"].ID;
        Assert.That(earth.GetDataBlob<MiningDB>().BaseMiningRate.Keys, Is.EquivalentTo(new[] { nickelId, copperId }));

        var deposits = earth.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<MineralsDB>().Minerals;
        long nickelBefore = deposits[nickelId].Amount.Actual;
        long copperBefore = deposits[copperId].Amount.Actual;
        long ironBefore = deposits[ironId].Amount.Actual;
        Assert.That(nickelBefore, Is.GreaterThan(0));
        Assert.That(copperBefore, Is.GreaterThan(0));
        Assert.That(ironBefore, Is.GreaterThan(0));

        TickMine(game, earth);

        Assert.That(deposits[nickelId].Amount.Actual, Is.LessThan(nickelBefore), "nickel is depleted");
        Assert.That(deposits[copperId].Amount.Actual, Is.LessThan(copperBefore), "copper by-product is depleted");
        Assert.That(deposits[ironId].Amount.Actual, Is.EqualTo(ironBefore), "iron is left alone");
    }

    [Test]
    public void MiningKits_GiveTheDedicatedMineForTheFoundingMineral_InBothScenarios()
    {
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            var generic = store.NpcCompanyKits["npc-kit-mining"];
            Assert.That(generic.Category, Is.EqualTo("mining"));
            Assert.That(generic.Goods, Is.Empty, "listed minerals use a per-mineral kit; this one is the fallback");
            Assert.That(generic.Installations.Any(i => i.Id == "default-design-mine" && i.Amount == 1), Is.True);

            foreach (var id in Minerals)
            {
                var kit = store.NpcCompanyKits["npc-kit-mining-" + id];
                Assert.That(kit.Category, Is.EqualTo("mining"), id);
                Assert.That(kit.Goods, Is.EquivalentTo(new[] { id }), id);
                string mine = DesignId(id);
                Assert.That(kit.Installations.Any(i => i.Id == mine && i.Amount == 1), Is.True, id);
                Assert.That(kit.Installations.Any(i => i.Id == "default-design-mine"), Is.False, id);
            }
        }
    }

    static string DesignId(string mineralId)
        => mineralId == "water" ? "default-design-ice-mine" : "default-design-" + mineralId + "-mine";

    static (Game Game, Entity Earth, FactionInfoDB Info) EarthWithMine(string designId)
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
        player.GetDataBlob<FactionInfoDB>().Species.Add(species);
        var earthBody = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol, earthBody, store.Colonies["colony-earth"]);

        var instances = earth.GetDataBlob<ComponentInstancesDB>();
        Assert.That(instances.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var mines), Is.True);
        foreach (var mine in mines.ToList())
            earth.RemoveComponent(mine);

        var info = player.GetDataBlob<FactionInfoDB>();
        Assert.That(info.ComponentDesigns.ContainsKey(designId), Is.True);
        earth.AddComponent(info.ComponentDesigns[designId]);
        return (game, earth, info);
    }

    static void TickMine(Game game, Entity earth)
    {
        var pass = new MineResourcesProcessor();
        pass.Init(game);
        pass.ProcessEntity(earth, 0);
    }

    static ModDataStore LoadWarp() => Load("Data/scenarios/warp-tech-start/scenarioInfo.json");
    static ModDataStore LoadEarly() => Load("Data/scenarios/early-tech/scenarioInfo.json");

    static ModDataStore Load(string scenario)
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario(scenario, store);
        return store;
    }

    static (Entity Faction, FactionDataStore Data) Faction(ModDataStore store)
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "DedicatedMines", "DM", 0);
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            data.Unlock(good);
        return (faction, data);
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, ModDataStore store, string designId)
    {
        var blueprint = store.ComponentDesigns[designId];
        data.Unlock(blueprint.TemplateId);
        ComponentDesigner.StartResearched = true;
        try
        {
            return ComponentDesignFromJson.Create(faction, data, blueprint);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }
}

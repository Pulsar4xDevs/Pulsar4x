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
/// Dedicated mines list only their own mineral on MineResourcesAtbDB, so they extract and
/// deplete that deposit alone, at five times a general mine's per-mineral rate (same as the ice mine).
/// </summary>
[TestFixture]
public class DedicatedMineTests
{
    static readonly string[] Minerals =
    {
        "hydrocarbons", "iron", "aluminium", "copper", "titanium", "lithium", "chromium",
        "fissionables", "silicon", "graphite", "tungsten", "nickel", "water", "rare-earth-elements", "regolith"
    };

    [Test]
    public void DedicatedMine_ListsOnlyItsMineral_AtFiveTimesTheGenericRate()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);
        var generic = Design(faction, data, store, "default-design-mine");
        var genericRates = generic.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
        Assert.That(genericRates["iron"], Is.EqualTo(4500));

        foreach (var id in Minerals)
        {
            string designId = id == "water" ? "default-design-ice-mine" : "default-design-" + id + "-mine";
            var design = Design(faction, data, store, designId);
            var rates = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            Assert.That(rates.Keys, Is.EquivalentTo(new[] { id }), designId);
            Assert.That(rates[id], Is.EqualTo(genericRates[id] * 5), designId);
        }
    }

    [Test]
    public void DedicatedIronMine_DepletesOnlyIron()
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
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-iron-mine"), Is.True);
        earth.AddComponent(info.ComponentDesigns["default-design-iron-mine"]);

        var mining = earth.GetDataBlob<MiningDB>();
        int ironId = info.Data.CargoGoods["iron"].ID;
        int copperId = info.Data.CargoGoods["copper"].ID;
        Assert.That(mining.BaseMiningRate.Keys, Is.EquivalentTo(new[] { ironId }));

        var deposits = earth.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<MineralsDB>().Minerals;
        Assert.That(deposits.ContainsKey(ironId) && deposits.ContainsKey(copperId), Is.True);
        long ironBefore = deposits[ironId].Amount.Actual;
        long copperBefore = deposits[copperId].Amount.Actual;
        Assert.That(ironBefore, Is.GreaterThan(0));
        Assert.That(copperBefore, Is.GreaterThan(0));

        var pass = new MineResourcesProcessor();
        pass.Init(game);
        pass.ProcessEntity(earth, 0);

        Assert.That(deposits[ironId].Amount.Actual, Is.LessThan(ironBefore), "the iron deposit is depleted");
        Assert.That(deposits[copperId].Amount.Actual, Is.EqualTo(copperBefore), "copper is left alone");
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
                string mine = id == "water" ? "default-design-ice-mine" : "default-design-" + id + "-mine";
                Assert.That(kit.Installations.Any(i => i.Id == mine && i.Amount == 1), Is.True, id);
                Assert.That(kit.Installations.Any(i => i.Id == "default-design-mine"), Is.False, id);
            }
        }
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

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// One <c>dedicated-mine</c> template with a Mineral Type dropdown. Each baked <c>default-design-*-mine</c> picks a mineral:
/// the main mineral at five times the old general-mine per-mineral rate (22,500 kg/day at tech 0), plus a by-product
/// at a quarter of that where the ore geology gives one (set in minerals.json, expanded by MineRateDict).
/// The mine depletes only the deposits in its rate dictionary.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class DedicatedMineTests
{
    static readonly string[] Minerals =
    {
        "hydrocarbons", "iron", "aluminium", "copper", "titanium", "lithium", "chromium",
        "fissionables", "silicon", "graphite", "tungsten", "nickel", "water", "rare-earth-elements"
    };

    // Main mineral id -> by-product ids at 25 % of the dedicated main rate. Every ore but hydrocarbons and water ice
    // brings up regolith too (regolith by-product, Jon 9 Dec 2026).
    static readonly Dictionary<string, string[]> ByProducts = new()
    {
        ["iron"] = new[] { "regolith" },
        ["aluminium"] = new[] { "regolith" },
        ["copper"] = new[] { "regolith" },
        ["titanium"] = new[] { "iron", "regolith" },
        ["lithium"] = new[] { "regolith" },
        ["chromium"] = new[] { "regolith" },
        ["fissionables"] = new[] { "regolith" },
        ["silicon"] = new[] { "regolith" },
        ["graphite"] = new[] { "regolith" },
        ["tungsten"] = new[] { "regolith" },
        ["nickel"] = new[] { "copper", "cobalt", "regolith" },
        ["rare-earth-elements"] = new[] { "fissionables", "regolith" },
    };

    static readonly string[] RemovedTemplates =
    {
        "mine", "ice-mine", "hydrocarbons-mine", "iron-mine", "aluminium-mine", "copper-mine", "titanium-mine", "lithium-mine",
        "chromium-mine", "fissionables-mine", "silicon-mine", "graphite-mine", "tungsten-mine", "nickel-mine",
        "rare-earth-elements-mine", "regolith-mine",
    };

    [Test]
    public void OneDedicatedMineTemplate_ReplacesTheGenericAndPerMineralOnes_InBothScenarios()
    {
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            Assert.That(store.ComponentTemplates.ContainsKey("dedicated-mine"), Is.True);
            foreach (var id in RemovedTemplates)
                Assert.That(store.ComponentTemplates.ContainsKey(id), Is.False, id);
            Assert.That(store.ComponentTemplates.ContainsKey("automine"), Is.True, "the robo-miner stays");

            var type = store.ComponentTemplates["dedicated-mine"].Properties.Single(p => p.Name == "Mineral Type");
            Assert.That(type.GuiHint, Is.EqualTo(GuiHint.GuiTextSelectionFormula));
            Assert.That(type.DataDict.Values, Is.EquivalentTo(Minerals.Append("cobalt").Select(m => $"'{m}'")),
                "every mineral a mine can dig; cobalt too, as the mantle and seabed mines (no baked cobalt mine)");
            Assert.That(type.DataDict.Keys, Does.Contain("Titanium (iron by-product)"));
            Assert.That(type.DataDict.Keys, Does.Contain("Nickel (copper, cobalt by-products)"));
            Assert.That(type.DataDict.Keys, Does.Contain("Rare Earth Elements (fissionables by-product)"));
            Assert.That(type.DataDict.Keys, Does.Contain("Iron"));

            foreach (var design in store.ComponentDesigns.Values)
                Assert.That(RemovedTemplates, Does.Not.Contain(design.TemplateId), design.UniqueID + " -> " + design.TemplateId);
            foreach (var colony in store.Colonies.Values)
            {
                foreach (var item in colony.StartingItems ?? new List<string>())
                    Assert.That(RemovedTemplates, Does.Not.Contain(item), colony.UniqueID + " unlocks " + item);
                foreach (var design in colony.ComponentDesigns ?? new List<string>())
                    Assert.That(design, Is.Not.EqualTo("default-design-mine"), colony.UniqueID);
                foreach (var inst in colony.Installations ?? new List<ColonyBlueprint.StartingItemBlueprint>())
                    Assert.That(inst.Id, Is.Not.EqualTo("default-design-mine"), colony.UniqueID);
            }
        }
    }

    [Test]
    public void BakedMineDesigns_PickTheirMineral_FromTheOneTemplate()
    {
        var store = LoadWarp();
        Assert.That(store.ComponentDesigns.ContainsKey("default-design-mine"), Is.False);
        foreach (var id in Minerals)
        {
            var blueprint = store.ComponentDesigns[DesignId(id)];
            Assert.That(blueprint.TemplateId, Is.EqualTo("dedicated-mine"), id);
            Assert.That(blueprint.Properties!.Single(p => p.Key == "Mineral Type").Value.ToString(), Is.EqualTo(id), id);
        }
    }

    [Test]
    public void CobaltExists_AsATraceMetalBesideNickel()
    {
        var store = LoadWarp();
        Assert.That(store.Minerals.ContainsKey("cobalt"), Is.True);
        Assert.That(store.Minerals.Count, Is.EqualTo(17), "the 15 original minerals plus cobalt and spice (Arrakis only)");
        var cobalt = store.Minerals["cobalt"];
        var nickel = store.Minerals["nickel"];
        foreach (var body in nickel.Abundance.Keys)
            Assert.That(cobalt.Abundance[body], Is.LessThanOrEqualTo(nickel.Abundance[body]), "cobalt is rarer than nickel on " + body);
    }

    [Test]
    public void DedicatedMine_ListsItsMineralAndByProducts_AtTheExpectedRates()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);

        foreach (var id in Minerals)
        {
            string designId = DesignId(id);
            var rates = Design(faction, data, store, designId).GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            var by = ByProducts.GetValueOrDefault(id, System.Array.Empty<string>());
            Assert.That(rates.Keys, Is.EquivalentTo(new[] { id }.Concat(by)), designId);
            Assert.That(rates[id], Is.EqualTo(22500), designId);
            foreach (var bid in by)
                Assert.That(rates[bid], Is.EqualTo(5625), designId + " by-product " + bid);
        }
    }

    [Test]
    public void DedicatedMine_PowerDraw_IsOneKwhPerKgOnTheSummedRate()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);
        foreach (var id in Minerals)
        {
            var design = Design(faction, data, store, DesignId(id));
            double total = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick.Values.Sum();
            double draw = design.GetAttribute<PowerConsumerAtb>().Draw_kW;
            Assert.That(draw, Is.EqualTo(total * 1.0 / 24).Within(1e-6), DesignId(id));
        }
    }

    [Test]
    public void Designer_DropdownLabel_PicksTheMineralAndItsByProducts()
    {
        var store = LoadWarp();
        var (faction, data) = Faction(store);
        data.Unlock("dedicated-mine");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = DesignerInputs.Build(data, techs, store.ComponentTemplates["dedicated-mine"],
            new[] { new DesignerInput("Mineral Type", StringValue: "Nickel (copper, cobalt by-products)") });

        ComponentDesigner.StartResearched = true;
        try
        {
            var design = designer.CreateDesign(faction);
            var rates = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
            Assert.That(rates.Keys, Is.EquivalentTo(new[] { "nickel", "copper", "cobalt", "regolith" }));
            Assert.That(rates["nickel"], Is.EqualTo(22500));
            Assert.That(rates["copper"], Is.EqualTo(5625));
            Assert.That(rates["cobalt"], Is.EqualTo(5625));
            Assert.That(rates["regolith"], Is.EqualTo(5625));
            Assert.That(design.GetAttribute<PowerConsumerAtb>().Draw_kW, Is.EqualTo(22500 * 1.75 * 1.0 / 24).Within(1e-6),
                "regolith counts in the draw (Jon's answer 6)");
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    [Test]
    public void DedicatedIronMine_DepletesOnlyIronAndItsRegolith()
    {
        var (game, earth, info) = EarthWithMine("default-design-iron-mine");
        int ironId = info.Data.CargoGoods["iron"].ID;
        int copperId = info.Data.CargoGoods["copper"].ID;
        int regolithId = info.Data.CargoGoods["regolith"].ID;
        if (!earth.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.BaseMiningRate.Keys, Is.EquivalentTo(new[] { ironId, regolithId }));

        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (!colonyInfoDB.PlanetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposits = mineralsDB.Minerals;
        long ironBefore = deposits[ironId].Amount.Actual;
        long copperBefore = deposits[copperId].Amount.Actual;
        long regolithBefore = deposits[regolithId].Amount.Actual;
        Assert.That(ironBefore, Is.GreaterThan(0));
        Assert.That(copperBefore, Is.GreaterThan(0));
        Assert.That(regolithBefore, Is.GreaterThan(0));

        TickMine(game, earth);

        Assert.That(deposits[ironId].Amount.Actual, Is.LessThan(ironBefore), "the iron deposit is depleted");
        Assert.That(deposits[regolithId].Amount.Actual, Is.LessThan(regolithBefore), "regolith is the by-product, from the same crust");
        Assert.That(deposits[copperId].Amount.Actual, Is.EqualTo(copperBefore), "copper is left alone");
    }

    [Test]
    public void NickelMine_DepletesNickelCopperAndCobalt_ButNotIron()
    {
        var (game, earth, info) = EarthWithMine("default-design-nickel-mine");
        int nickelId = info.Data.CargoGoods["nickel"].ID;
        int copperId = info.Data.CargoGoods["copper"].ID;
        int cobaltId = info.Data.CargoGoods["cobalt"].ID;
        int ironId = info.Data.CargoGoods["iron"].ID;
        int regolithId = info.Data.CargoGoods["regolith"].ID;
        if (!earth.TryGetDataBlob<MiningDB>(out var earthMiningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(earthMiningDB.BaseMiningRate.Keys, Is.EquivalentTo(new[] { nickelId, copperId, cobaltId, regolithId }));

        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var earthColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (!earthColonyInfoDB.PlanetEntity.TryGetDataBlob<MineralsDB>(out var planetEntityMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposits = planetEntityMineralsDB.Minerals;
        long nickelBefore = deposits[nickelId].Amount.Actual;
        long copperBefore = deposits[copperId].Amount.Actual;
        long cobaltBefore = deposits[cobaltId].Amount.Actual;
        long ironBefore = deposits[ironId].Amount.Actual;
        Assert.That(nickelBefore, Is.GreaterThan(0));
        Assert.That(copperBefore, Is.GreaterThan(0));
        Assert.That(cobaltBefore, Is.GreaterThan(0), "a homeworld has every mineral, cobalt included");
        Assert.That(ironBefore, Is.GreaterThan(0));

        TickMine(game, earth);

        Assert.That(deposits[nickelId].Amount.Actual, Is.LessThan(nickelBefore), "nickel is depleted");
        Assert.That(deposits[copperId].Amount.Actual, Is.LessThan(copperBefore), "copper by-product is depleted");
        Assert.That(deposits[cobaltId].Amount.Actual, Is.LessThan(cobaltBefore), "cobalt by-product is depleted");
        Assert.That(deposits[ironId].Amount.Actual, Is.EqualTo(ironBefore), "iron is left alone");
    }

    [Test]
    public void MiningKits_GiveTheDedicatedMineForTheFoundingMineral_InBothScenarios()
    {
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            var fallback = store.NpcCompanyKits["npc-kit-mining"];
            Assert.That(fallback.Category, Is.EqualTo("mining"));
            Assert.That(fallback.Goods, Is.Empty, "listed minerals use a per-mineral kit; this one is the fallback");
            Assert.That(fallback.Installations.Any(i => i.Id == "default-design-iron-mine" && i.Amount == 1), Is.True, "fallback: one iron mine");
            Assert.That(fallback.Installations.Any(i => i.Id == "default-design-mine"), Is.False);

            foreach (var id in Minerals)
            {
                var kit = store.NpcCompanyKits["npc-kit-mining-" + id];
                Assert.That(kit.Category, Is.EqualTo("mining"), id);
                Assert.That(kit.Goods, Is.EquivalentTo(new[] { id }), id);
                string mine = DesignId(id);
                Assert.That(kit.Installations.Any(i => i.Id == mine && i.Amount == 1), Is.True, id);
                Assert.That(kit.Installations.Any(i => i.Id == "default-design-mine"), Is.False, id);
            }

            var cobalt = store.NpcCompanyKits["npc-kit-mining-cobalt"];
            Assert.That(cobalt.Goods, Is.EquivalentTo(new[] { "cobalt" }));
            Assert.That(cobalt.Installations.Any(i => i.Id == "default-design-nickel-mine" && i.Amount == 1), Is.True, "cobalt comes from the nickel mine");
        }
    }

    /// <summary>Regolith S1 (Jon, 9 Dec 2026): regolith is a by-product of the other mines, so its own mine, kit and dropdown entry are gone.</summary>
    [Test]
    public void TheRegolithMine_ItsKitAndItsDropdownEntry_AreGone_InBothScenarios()
    {
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            Assert.That(store.ComponentDesigns.ContainsKey("default-design-regolith-mine"), Is.False);
            Assert.That(store.NpcCompanyKits.ContainsKey("npc-kit-mining-regolith"), Is.False);
            foreach (var kit in store.NpcCompanyKits.Values)
            {
                Assert.That(kit.Installations.Any(i => i.Id == "default-design-regolith-mine"), Is.False, kit.UniqueID);
                Assert.That(kit.Goods ?? new List<string>(), Does.Not.Contain("regolith"), kit.UniqueID);
            }
            foreach (var colony in store.Colonies.Values)
                Assert.That(colony.ComponentDesigns ?? new List<string>(), Does.Not.Contain("default-design-regolith-mine"), colony.UniqueID);
            var type = store.ComponentTemplates["dedicated-mine"].Properties.Single(p => p.Name == "Mineral Type");
            Assert.That(type.DataDict.Values, Does.Not.Contain("'regolith'"));
        }
    }

    [Test]
    public void StartMines_AreOneFifthArea_AndStartingColoniesUseThem_WhileKitsStayFullSize()
    {
        foreach (var store in new[] { LoadWarp(), LoadEarly() })
        {
            var (faction, data) = Faction(store);
            foreach (var id in new[] { "iron", "aluminium", "copper" })
            {
                var design = Design(faction, data, store, "default-design-start-" + id + "-mine");
                Assert.That(design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick[id], Is.EqualTo(4500), id + " at level 0");
            }

            string[] colonyIds = store.Colonies.ContainsKey("colony-early-earth")
                ? new[] { "colony-early-earth", "colony-early-earth-amc" }
                : new[] { "colony-earth", "colony-earth-amc" };
            foreach (var colonyId in colonyIds)
            {
                var inst = store.Colonies[colonyId].Installations!.Select(i => i.Id).ToList();
                Assert.That(inst, Does.Contain("default-design-start-iron-mine"), colonyId);
                Assert.That(inst, Does.Contain("default-design-start-aluminium-mine"), colonyId);
                Assert.That(inst, Does.Contain("default-design-start-copper-mine"), colonyId);
                Assert.That(inst, Does.Not.Contain("default-design-iron-mine"), colonyId);
            }

            foreach (var id in new[] { "iron", "aluminium", "copper" })
            {
                var kit = store.NpcCompanyKits["npc-kit-mining-" + id];
                Assert.That(kit.Installations.Any(i => i.Id == DesignId(id) && i.Amount == 1), Is.True, id + " kit stays full size");
                Assert.That(kit.Installations.Any(i => i.Id != null && i.Id.Contains("start-")), Is.False, id + " kit is not a starter mine");
            }
        }

        var warp = LoadWarp();
        var (f1, d1) = Faction(warp);
        Assert.That(d1.Unlock("tech-mining-production"), Is.True);
        d1.IncrementTechLevel("tech-mining-production");
        foreach (var id in new[] { "iron", "aluminium", "copper" })
        {
            var design = Design(f1, d1, warp, "default-design-start-" + id + "-mine");
            Assert.That(design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick[id], Is.EqualTo(5625), id + " at AMC's start level 1 (1.25x)");
            Assert.That(Design(f1, d1, warp, DesignId(id)).GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick[id], Is.EqualTo(28125), "full-size " + id + " is unchanged");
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
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(species);
        var earthBody = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol, earthBody, store.Colonies["colony-earth"]);

        if (!earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(instances.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var mines), Is.True);
        foreach (var mine in mines.ToList())
            earth.RemoveComponent(mine);

        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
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
    static ModDataStore LoadEarly()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/early-tech/scenarioInfo.json", store);
        return store;
    }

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
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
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

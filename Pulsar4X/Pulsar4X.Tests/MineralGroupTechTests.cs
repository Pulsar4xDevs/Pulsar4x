using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// The mineral group techs (mining rework 3.3D, research categories plan): Bulk Ore, Base Metals and Strategic
/// Minerals multiply their minerals' colony mine rates by 1 + 0.1 a level at run time, so researching a level
/// changes existing mines. They are in Mining and opened by Mining Production Efficiency level 1.
/// </summary>
[TestFixture]
public class MineralGroupTechTests
{
    [Test]
    public void GroupTechs_AreMiningTechs_OpenedByMiningProductionLevel1_WithTheApprovedFormulas()
    {
        var store = LoadWarp();
        Assert.That(store.Techs["tech-mining-production"].Unlocks[1],
            Is.SupersetOf(new[] { MiningHelper.BulkOreTechId, MiningHelper.BaseMetalsTechId, MiningHelper.StrategicMineralsTechId }));
        foreach (var id in MiningHelper.MineralGroups.Keys)
        {
            var tech = new Tech(store.Techs[id]);
            Assert.That(tech.Category, Is.EqualTo("tech-category-mining"), id);
            Assert.That(tech.MaxLevel, Is.EqualTo(4), id);
            Assert.That(tech.CostFormula, Is.EqualTo("(1 + [Level]) * 600"), id);
            Assert.That(tech.TechDataFormula(), Is.EqualTo(1.0).Within(1e-9), id + " level 0");
            tech.Level = 4;
            Assert.That(tech.TechDataFormula(), Is.EqualTo(1.4).Within(1e-9), id + " level 4");
        }
    }

    [Test]
    public void EveryGroupMineral_IsABasemodMineral_AndInOneGroupOnly()
    {
        var store = LoadWarp();
        var all = MiningHelper.MineralGroups.Values.SelectMany(m => m).ToList();
        Assert.That(all, Is.Unique);
        foreach (var id in all)
            Assert.That(store.Minerals.ContainsKey(id), Is.True, id);
    }

    [Test]
    public void ResearchingBulkOre_RaisesAnExistingIronMine_AndBaseMetalsDoesNot()
    {
        var (game, earth, info) = EarthWithIronMine();
        int ironId = info.Data.CargoGoods.GetMineral("iron").ID;
        MineResourcesProcessor.CalcMaxRate(earth);
        if (!earth.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        long before = miningDB.ActualMiningRate[ironId];
        Assert.That(before, Is.GreaterThan(0));

        Research(earth, info, MiningHelper.BaseMetalsTechId);
        if (!earth.TryGetDataBlob<MiningDB>(out var earthMiningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(earthMiningDB.ActualMiningRate[ironId], Is.EqualTo(before), "iron is not a base metal");

        Research(earth, info, MiningHelper.BulkOreTechId);
        Assert.That(info.Data.Techs[MiningHelper.BulkOreTechId].Level, Is.EqualTo(1));
        if (!earth.TryGetDataBlob<MiningDB>(out var miningDB2)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB2.ActualMiningRate[ironId], Is.EqualTo(System.Convert.ToInt64(before * 1.1)).Within(1),
            "the existing mine gets +10% on the level-up, with no redesign");
    }

    /// <summary>Researches one level of <paramref name="techId"/> through a lab, the way play does.</summary>
    static void Research(Entity colony, FactionInfoDB info, string techId)
    {
        info.Data.Unlock(techId);
        var tech = info.Data.Techs[techId];
        tech.ResearchCost = tech.TechCostFormula();
        var researcher = new ResearcherDB(null!)
        {
            PointsPerDay = new ModifiableValue<int>(1_000_000),
            CostPerDay = new ModifiableValue<decimal>(0),
        };
        researcher.TechQueue.Enqueue(techId);
        var lab = Entity.Create(colony.FactionOwnerID);
        colony.Manager!.AddEntity(lab, new List<BaseDataBlob> { researcher });
        new ResearchProcessor().DoResearch(lab);
    }

    static (Game Game, Entity Earth, FactionInfoDB Info) EarthWithIronMine()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var player = FactionFactory.CreateBasicFaction(game, "Group Tech Corp", "GTC", 0);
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
        earth.AddComponent(info.ComponentDesigns["default-design-iron-mine"]);

        // A known iron deposit at full access, so the rate is the design's.
        int ironId = info.Data.CargoGoods.GetMineral("iron").ID;
        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (!colonyInfoDB.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        if (!minerals.Minerals.TryGetValue(ironId, out var deposit))
        {
            deposit = new MineralDeposit();
            minerals.Minerals[ironId] = deposit;
        }
        deposit.Accessibility = 1;
        deposit.HalfOriginalAmount = 5_000_000;
        deposit.Amount = new Masked<long>(10_000_000, info.FactionMask);
        return (game, earth, info);
    }

    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }
}

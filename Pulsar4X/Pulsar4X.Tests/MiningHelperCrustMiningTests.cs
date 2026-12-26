using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Blueprints;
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

namespace Pulsar4X.Tests;

/// <summary>
/// Crust Mining is a runtime accessibility bonus (0.05 per level, cap 1.0, a raw 0 stays 0).
/// It is not baked into a mine design. HasDeposit also ignores mined-out deposits (amount 0,
/// even when Deplete has left accessibility at the 0.1 floor).
/// </summary>
[TestFixture]
public class MiningHelperCrustMiningTests
{
    const string CrustMining = MiningHelper.CrustMiningTechId;

    [Test]
    public void AccessibilityBonus_IsZero_WithoutTheTechOrAtLevelZero()
    {
        var (_, info) = NewFaction();
        Assert.That(info.Data.Techs.ContainsKey(CrustMining), Is.False, "CreateBasicFaction leaves Crust Mining locked");
        Assert.That(MiningHelper.AccessibilityBonus(info), Is.EqualTo(0));
        Assert.That(MiningHelper.AccessibilityBonus(null), Is.EqualTo(0));

        Assert.That(info.Data.Unlock(CrustMining), Is.True);
        Assert.That(info.Data.Techs[CrustMining].Level, Is.EqualTo(0));
        Assert.That(MiningHelper.AccessibilityBonus(info), Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void AccessibilityBonus_IsFiveHundredthsPerLevel()
    {
        var (_, info) = NewFaction();
        SetCrustMining(info.Data, 1);
        Assert.That(MiningHelper.AccessibilityBonus(info), Is.EqualTo(0.05).Within(1e-9));
        SetCrustMining(info.Data, 5);
        Assert.That(MiningHelper.AccessibilityBonus(info), Is.EqualTo(0.25).Within(1e-9));
    }

    [Test]
    public void EffectiveAccessibility_AddsTheBonus_CapsAtOne_AndLeavesZeroClosed()
    {
        var half = new MineralDeposit { Accessibility = 0.5 };
        var rich = new MineralDeposit { Accessibility = 0.9 };
        var closed = new MineralDeposit { Accessibility = 0 };
        Assert.That(MiningHelper.EffectiveAccessibility(half, 0.10), Is.EqualTo(0.6).Within(1e-9), "0.5 at level 2");
        Assert.That(MiningHelper.EffectiveAccessibility(rich, 0.25), Is.EqualTo(1.0).Within(1e-9), "0.9 at level 5 caps at 1");
        Assert.That(MiningHelper.EffectiveAccessibility(closed, 0.25), Is.EqualTo(0), "a deposit with no access is never opened");
    }

    [Test]
    public void CalculateActualMiningRates_UsesEffectiveAccessibility()
    {
        var (game, earth, info, body) = EarthWithIronMine();
        int ironId = IronId(info);
        SetIron(body, info, amount: 10_000_000, accessibility: 0.5);

        MineResourcesProcessor.CalcMaxRate(earth);
        if (!earth.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.ActualMiningRate[ironId], Is.EqualTo(11250),
            "22,500 at access 0.5 with no Crust Mining");

        SetCrustMining(info.Data, 4);
        var rates = MiningHelper.CalculateActualMiningRates(earth);
        // Level 4 bonus is 0.20, so 0.5 becomes 0.7; 22,500 * 0.7 = 15,750
        // (the engine spec's "13,500 at level 4 (0.7)" figure is 22,500 * 0.6, a typo).
        Assert.That(rates[ironId], Is.EqualTo(15750));
    }

    [Test]
    public void CrustMiningLevelUp_RefreshesActualMiningRate_WithoutReinstallingTheMine()
    {
        var (game, earth, info, body) = EarthWithIronMine();
        int ironId = IronId(info);
        SetIron(body, info, amount: 10_000_000, accessibility: 0.5);
        MineResourcesProcessor.CalcMaxRate(earth);
        if (!earth.TryGetDataBlob<MiningDB>(out var earthMiningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(earthMiningDB.ActualMiningRate[ironId], Is.EqualTo(11250));

        if (!earth.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB
            .TryGetComponentsByAttribute<MineResourcesAtbDB>(out var before), Is.True);
        int mines = before.Count;

        SetCrustMining(info.Data, 4);
        MiningHelper.RefreshFactionMiningRates(game, earth.FactionOwnerID);

        if (!earth.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.ActualMiningRate[ironId], Is.EqualTo(15750),
            "existing mines pick up the bonus on level-up");
        if (!earth.TryGetDataBlob<ComponentInstancesDB>(out var earthComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(earthComponentInstancesDB
            .TryGetComponentsByAttribute<MineResourcesAtbDB>(out var after), Is.True);
        Assert.That(after.Count, Is.EqualTo(mines), "no mine was reinstalled");
    }

    [Test]
    public void HasDeposit_UsesEffectiveAccessibility_AndIgnoresMinedOutDeposits()
    {
        var (_, earth, info, body) = EarthWithIronMine();
        SetIron(body, info, amount: 10_000_000, accessibility: 0.5);

        Assert.That(FactionSpawner.HasDeposit(info, body, "iron", out long amount, out double access), Is.True);
        Assert.That(amount, Is.EqualTo(10_000_000));
        Assert.That(access, Is.EqualTo(0.5).Within(1e-9), "no bonus while the tech is locked");

        SetCrustMining(info.Data, 2);
        Assert.That(FactionSpawner.HasDeposit(info, body, "iron", out _, out access), Is.True);
        Assert.That(access, Is.EqualTo(0.6).Within(1e-9), "0.5 + 0.10 at level 2");

        SetIron(body, info, amount: 0, accessibility: 0.1);
        SetCrustMining(info.Data, 5);
        Assert.That(FactionSpawner.HasDeposit(info, body, "iron", out amount, out access), Is.False,
            "mined-out (amount 0) is not a deposit even at the 0.1 Deplete floor or with a Crust Mining bonus");
        Assert.That(amount, Is.EqualTo(0));
    }

    [Test]
    public void EstimateKitOutputPerDay_UsesTheSponsorsCrustMiningBonus()
    {
        var (game, _, info, body) = EarthWithIronMine();
        SetIron(body, info, amount: 10_000_000, accessibility: 0.5);
        var kit = game.StartingGameData.NpcCompanyKits["npc-kit-mining-iron"];

        double without = FactionSpawner.EstimateKitOutputPerDay(game, info, body, "iron", kit);
        Assert.That(without, Is.EqualTo(11250).Within(1e-9), "22,500 * 0.5 with no Crust Mining");

        SetCrustMining(info.Data, 3);
        double withBonus = FactionSpawner.EstimateKitOutputPerDay(game, info, body, "iron", kit);
        Assert.That(withBonus, Is.EqualTo(14625).Within(1e-9), "22,500 * 0.65 at level 3");

        var otherFaction = FactionFactory.CreateBasicFaction(game, "NoCrustMining", "NDM", 0);
        if (!otherFaction.TryGetDataBlob<FactionInfoDB>(out var other)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        // Same deposit, now also visible to the other faction; their tech list is still locked.
        // CreateBasicFaction does not bake starting designs; copy the iron mine so the kit rate is 22,500.
        other.InternalComponentDesigns["default-design-iron-mine"] = info.InternalComponentDesigns["default-design-iron-mine"];
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposit = minerals.Minerals[IronId(info)];
        var amount = deposit.Amount;
        amount.GrantFull(other.FactionMask);
        deposit.Amount = amount;
        Assert.That(other.Data.Techs.ContainsKey(CrustMining), Is.False);
        Assert.That(FactionSpawner.EstimateKitOutputPerDay(game, other, body, "iron", kit),
            Is.EqualTo(11250).Within(1e-9), "a faction without the tech is unchanged");
    }

    static void SetCrustMining(FactionDataStore data, int level)
    {
        if (!data.Techs.ContainsKey(CrustMining))
            Assert.That(data.Unlock(CrustMining), Is.True);
        var tech = data.Techs[CrustMining];
        while (tech.Level < level)
            data.IncrementTechLevel(tech);
        Assert.That(tech.Level, Is.EqualTo(level));
    }

    static void SetIron(Entity body, FactionInfoDB info, long amount, double accessibility)
    {
        int id = IronId(info);
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        if (!minerals.Minerals.TryGetValue(id, out var deposit))
        {
            deposit = new MineralDeposit();
            minerals.Minerals[id] = deposit;
        }
        deposit.Accessibility = accessibility;
        deposit.HalfOriginalAmount = amount > 0 ? amount / 2 : 1;
        deposit.Amount = new Masked<long>(amount, info.FactionMask);
    }

    static int IronId(FactionInfoDB info) => info.Data.CargoGoods.GetMineral("iron").ID;

    static (Entity Faction, FactionInfoDB Info) NewFaction(string name = "CrustMining")
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, name, "DM", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return (faction, factionInfoDB);
    }

    static (Game Game, Entity Earth, FactionInfoDB Info, Entity Body) EarthWithIronMine()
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
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        playerFactionInfoDB.Species.Add(species);
        var earthBody = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol, earthBody, store.Colonies["colony-earth"]);

        if (!earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(instances.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var mines), Is.True);
        foreach (var mine in mines.ToList())
            earth.RemoveComponent(mine);

        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-iron-mine"), Is.True);
        earth.AddComponent(info.ComponentDesigns["default-design-iron-mine"]);
        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        return (game, earth, info, colonyInfoDB.PlanetEntity);
    }

    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }
}

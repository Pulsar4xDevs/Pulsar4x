using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Power rebalance: on quickstart day 1, in the warp-tech and early-tech starts, every player
/// colony's facilities make up 10-60 % of its demand on a sealed world (life support the rest; 95-99 % on a garden
/// world, where life support is 0.01 kW a head and the company is 8,000 people), its plants cover the
/// whole demand at satisfaction 1 in every tier, and it starts with the 730-day fuel runway.
/// </summary>
[TestFixture]
public class FacilityShareOfDemandTests
{
    [TestCase("Pulsar4x.Scenario.WarpTechStart", 2)]
    [TestCase("Pulsar4x.Scenario.EarlyTech", 1)]
    public void Day1_FacilitiesAreATenthToAThirdOfDemand_AndFullyPowered(string scenario, int playerColonies)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, player) = (created!.Value.game, created.Value.faction);

        Entity[] Colonies() => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>())
            .Where(c => c.FactionOwnerID == player.Id).ToArray();
        Assert.That(Colonies(), Has.Length.EqualTo(playerColonies));

        // The fuel runway at the start: 730 days at full nameplate load, for every colony on the grid.
        foreach (var colony in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyPowerDB>()))
        {
            if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
            foreach (var fuel in power.Plants.Where(p => p.FuelId != null).Select(p => p.FuelId!).Distinct())
            {
                double kgPerDay = power.Plants.Where(p => p.FuelId == fuel).Sum(p => p.Nameplate_kW * p.FuelKgPerKJ * 86400);
                Assert.That(ColonyPowerProcessor.FuelAvailable_kg(colony, power, fuel), Is.GreaterThanOrEqualTo(kgPerDay * 730 * (1 - 1e-9)),
                    $"{Name(colony)} {fuel}: 730 days at full load");
            }
        }

        // The player now starts with 10 trained crew (7024f39a2), which the first day can draw down to none, so the pool is
        // checked at the start: it is there, and it counts as residents.
        var earthAtStart = Colonies().Single(c => Name(c) == "Earth HQ");
        long pooledAtStart = earthAtStart.TryGetDataBlob<ColonyCrewPoolDB>(out var startPool) ? startPool.Trained.Values.Sum() : 0;
        Assert.That(pooledAtStart, Is.GreaterThan(0), "Earth starts with trained crew in its pool");
        ColonyPowerProcessor.Recalc(earthAtStart);
        Assert.That(earthAtStart.Blob<ColonyPowerDB>().LifeSupportColonists,
            Is.EqualTo(earthAtStart.Blob<ColonyInfoDB>().Population.Values.Sum() + pooledAtStart), "the trained crew in the pool count as residents");

        foreach (var sys in game.Systems)
            sys.ManagerSubpulses.ProcessSystem(sys.StarSysDateTime + TimeSpan.FromDays(1));

        foreach (var colony in Colonies())
        {
            if (!colony.TryGetDataBlob<ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
            double facilities = power.Consumers.Where(c => c.DesignId != ColonyPowerProcessor.LifeSupportLineId).Sum(c => c.Draw_kW);
            double share = facilities / power.Demand_kW;
            TestContext.Out.WriteLine($"{scenario} {Name(colony)}: demand {power.Demand_kW:N1} kW, life support {power.LifeSupport_kW:N1}, facilities {facilities:N1} ({share:P1}), delivered {power.Delivered_kW:N1}");
            Assert.That(power.Demand_kW, Is.EqualTo(power.LifeSupport_kW + facilities).Within(1e-6));
            // Crew plan phase 4: garden-world life support fell 0.05 -> 0.01 kW a head. Multi-faction phase 0
            // then shrank the company to 8,000 people (~81 kW of life support), so Earth HQ's demand is
            // almost all facilities (~98 %). Sealed outposts can run higher than the old 10-30 % band now
            // the starter mines and construction offices are on the industry draw scale, with water and treatment (Mars ~61 %).
            bool garden = power.LifeSupportColonists > 0
                && power.LifeSupport_kW / power.LifeSupportColonists <= ColonyPowerProcessor.LifeSupportBase_kWPerColonist + 1e-9;
            if (garden)
                Assert.That(share, Is.InRange(0.95, 0.99), $"{Name(colony)} facility share");
            else
                Assert.That(share, Is.InRange(0.10, 0.65), $"{Name(colony)} facility share");
            Assert.That(power.Delivered_kW, Is.GreaterThanOrEqualTo(power.Demand_kW), $"{Name(colony)}: the plants cover day 1");
            Assert.That(power.TierSatisfaction.Values, Is.All.EqualTo(1), $"{Name(colony)}: every tier served");
        }

        // Life support oracles: 0.01 kW a head on Earth (crew plan phase 4; the trained pool counts);
        // on Mars (colony cost 2) the sealed 0.05 + 0.6 x 2.
        var earth = Colonies().Single(c => Name(c) == "Earth HQ").TryGetDataBlob<ColonyPowerDB>(out var colonyPowerDB) ? colonyPowerDB : throw new KeyNotFoundException(nameof(ColonyPowerDB));
        Assert.That(earth.LifeSupport_kW, Is.EqualTo(earth.LifeSupportColonists * 0.01).Within(1e-6));
        var earthEntity = Colonies().Single(c => Name(c) == "Earth HQ");
        long pooled = earthEntity.TryGetDataBlob<ColonyCrewPoolDB>(out var pool) ? pool.Trained.Values.Sum() : 0;
        // The pool moves during the day (graduations, launches), so check it is counted, not its exact size.
        if (!earthEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (pooled > 0)
            Assert.That(earth.LifeSupportColonists, Is.GreaterThan(colonyInfoDB.Population.Values.Sum()),
                "the trained crew in the pool count as residents");
        var marsColony = Colonies().SingleOrDefault(c => Name(c) == "Mars HQ");
        if (marsColony != null && marsColony.TryGetDataBlob<ColonyPowerDB>(out var mars))
            Assert.That(mars.LifeSupport_kW, Is.EqualTo(mars.LifeSupportColonists * (0.05 + 0.6 * 2)).Within(1e-6));
    }

    static string Name(Entity colony) => (colony.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName;
}

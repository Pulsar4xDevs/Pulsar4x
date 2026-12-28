using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class BalanceBaselineTests
{
    [Test]
    public void ChemicalFuel_IsOneRefineryDay_AndSteelStaysASmallBatch()
    {
        var store = Load();

        // Industry progression v2: the fuels carry their oxidiser. RP-1 and methalox take oxygen with their hydrocarbons,
        // hydrolox splits water (its spare oxygen is a by-product).
        var inputs = new Dictionary<string, Dictionary<string, long>>
        {
            ["rp-1"] = new() { ["hydrocarbons"] = 2500, ["oxygen"] = 6110 },
            ["methalox"] = new() { ["hydrocarbons"] = 1950, ["oxygen"] = 6650 },
            ["hydrolox"] = new() { ["water"] = 10926 },
        };
        foreach (var (id, costs) in inputs)
        {
            var fuel = store.ProcessedMaterials[id];
            Assert.That(fuel.IndustryPointCosts, Is.EqualTo(500), id);
            Assert.That(fuel.OutputAmount, Is.EqualTo(8500), id);
            Assert.That(fuel.ResourceCosts, Is.EquivalentTo(costs), id);
        }

        var steel = store.ProcessedMaterials["stainless-steel"];
        Assert.That(steel.IndustryPointCosts, Is.EqualTo(20));
        Assert.That(steel.OutputAmount, Is.EqualTo(100));
        Assert.That(store.ProcessedMaterials["rp-1"].Formulas["ExhaustVelocity"], Is.EqualTo("3510"));
    }

    [Test]
    public void Installations_MatchTheClockLadder()
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, Load());
        var faction = FactionFactory.CreateBasicFaction(game, "Balance", "BAL", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        data.Unlock("tech-factory-max-size");
        data.Unlock("tech-shipyard-slip-max-size");

        ComponentDesigner.StartResearched = true;
        try
        {
            var mine = Design(faction, data, "dedicated-mine");
            Assert.That(mine.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo(22500), "five times the old general mine's 4,500");

            var miner = Design(faction, data, "automine");
            Assert.That(miner.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick["iron"], Is.EqualTo(500));

            var factory = Design(faction, data, "factory");
            Assert.That(factory.MassPerUnit, Is.EqualTo(380), "300 kg of frame and 0.4 kg per Size (80 kg before 2026-12-20)");
            Assert.That(factory.IndustryPointCosts, Is.EqualTo(1800));
            Assert.That(factory.CrewReq, Is.EqualTo(1));
            Assert.That(factory.ResourceCosts["light-structure"], Is.EqualTo(190), "a prefab is built from parts: half its mass is light structure");

            var yard = Design(faction, data, "shipyard");
            // 8 x the 85 t default slip (the starting yard's slip, 2026-11-15; 38 t before).
            Assert.That(yard.MassPerUnit, Is.EqualTo(680000));
            Assert.That(yard.IndustryPointCosts, Is.EqualTo(20000));
            Assert.That(yard.GetAttribute<ConstructionAtb>().ConstructionPoints["ship-refit"], Is.EqualTo(10));

            var academy = Design(faction, data, "naval-academy");
            Assert.That(academy.MassPerUnit, Is.EqualTo(90000));
            Assert.That(academy.IndustryPointCosts, Is.EqualTo(45000));
            Assert.That(LocalConstructionJob.MountCost(academy.MassPerUnit), Is.EqualTo(1));

            var reactor = Design(faction, data, "reactor");
            Assert.That(reactor.ResourceCosts.ContainsKey("fissile-fuels"), Is.False);
            Assert.That(reactor.ResourceCosts["pressure-vessel"], Is.EqualTo(825));
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    [Test]
    public void WarpPower_IsADayOnTheFreighterBatteries()
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, Load());
        var faction = FactionFactory.CreateBasicFaction(game, "Balance", "BAL", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        foreach (var tech in new[]
        {
            "tech-alcubierre-miniaturization",
            "tech-alcubierre-bubble-creation-cost",
            "tech-alcubierre-sustain-cost",
            "tech-alcubierre-gravitational-coupling",
            "tech-alcubierre-bleed",
            "tech-alcubierre-collapse-efficiency",
            "tech-conventional-engine-max-power",
            "tech-conventional-engine-min-power",
            "tech-battery-capacity",
            "tech-ftl-field-efficiency",
            "tech-ftl-exotic-wall-density",
            "tech-reactor-power-density",
            "tech-power-conversion",
        })
            data.Unlock(tech);

        ComponentDesigner.StartResearched = true;
        try
        {
            // Two-tier warp (24 Dec 2026): Tier 1 makes 25 times the power per kg, and at level 0 a 2 t drive's
            // bubble is 2 GJ, the two stock 2 t batteries. Sustain 6e-7 kW per EP, coupling 0.0001, bleed 0.7.
            var drive = Design(faction, data, "alcubierre-warp-drive", ("Mass", 2000));
            var warp = drive.GetAttribute<WarpDriveAtb>();
            Assert.That(warp.WarpPower, Is.EqualTo(50_000_000));
            Assert.That(warp.BubbleCreationCost, Is.EqualTo(2_000_000).Within(0.01));
            Assert.That(warp.BubbleSustainCost, Is.EqualTo(30).Within(0.001));
            Assert.That(warp.BubbleCollapseCost, Is.EqualTo(0).Within(0.001));
            Assert.That(warp.Coupling, Is.EqualTo(0.0001).Within(1e-12));
            Assert.That(warp.BleedFraction, Is.EqualTo(0.7).Within(1e-9));

            // Tier 2 at level 0: the default 50 t drive is 8.75e9 EP, past int.MaxValue, at a fiftieth of Tier 1's
            // creation and an eighth of its sustain per EP, with no coupling.
            var ftl = Design(faction, data, "ftl-warp-drive", ("Mass", 50000)).GetAttribute<WarpDriveAtb>();
            Assert.That(ftl.WarpPower, Is.EqualTo(8_750_000_000d));
            Assert.That(ftl.WarpPower, Is.GreaterThan(int.MaxValue));
            Assert.That(ftl.BubbleCreationCost, Is.EqualTo(7_000_000).Within(0.01));
            Assert.That(ftl.BubbleSustainCost, Is.EqualTo(700).Within(0.001));
            Assert.That(ftl.Coupling, Is.EqualTo(0));
            Assert.That(ftl.BleedFraction, Is.EqualTo(0.7).Within(1e-9));
            Assert.That(ftl.EnergyType, Is.EqualTo("electricity"));

            // Fusion Reactor: 0.15 kW/kg for the 10 t plant at level 0, its fuel built in.
            var fusion = Design(faction, data, "fusion-reactor");
            Assert.That(fusion.MassPerUnit, Is.EqualTo(10000));
            Assert.That(fusion.GetAttribute<EnergyGenerationAtb>().PowerOutputMax, Is.EqualTo(1500).Within(0.001));
            Assert.That(fusion.ResourceCosts["fusion-fuel"], Is.EqualTo(100));

            var battery = Design(faction, data, "battery-bank", ("Mass", 2000));
            Assert.That(battery.GetAttribute<EnergyStoreAtb>().MaxStore, Is.EqualTo(1_000_000).Within(0.01));

            var reactor = Design(faction, data, "steam-turbine-reactor");
            Assert.That(reactor.MassPerUnit, Is.EqualTo(2000));
            Assert.That(reactor.GetAttribute<EnergyGenerationAtb>().PowerOutputMax, Is.EqualTo(15).Within(0.001));
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    [Test]
    public void EnergyGen_IntegratesKilowattsAndPaysCreationOnce()
    {
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, Load());
        var sys = new StarSystem();
        sys.Initialize(game, "Power");
        var start = sys.StarSysDateTime;

        var charging = ShipWithPower(sys, start, stored: 0, storeMax: 2_000_000, reactorKw: 15);
        EnergyGenProcessor.EnergyGen(charging, start.AddSeconds(10));
        if (!charging.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.EnergyStored["electricity"], Is.EqualTo(150).Within(0.001));

        var ship = ShipWithPower(sys, start, stored: 2_000_000, storeMax: 2_000_000, reactorKw: 15);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double creation = 4_000_000d / 3d;
        EnergyGenProcessor.EnergyGen(ship, start);
        EnergyGenProcessor.EnergyGen(ship, start.AddSeconds(-1));
        power.AddDemand(creation, start.AddSeconds(-1));
        EnergyGenProcessor.EnergyGen(ship, start);
        power.AddDemand(-creation, start);
        power.AddDemand(15, start);

        Assert.That(power.Demand, Is.EqualTo(15).Within(0.001));
        Assert.That(power.EnergyStored["electricity"], Is.EqualTo(2_000_000d - creation + 15).Within(0.01));

        EnergyGenProcessor.EnergyGen(ship, start.AddDays(30));
        Assert.That(power.EnergyStored["electricity"], Is.EqualTo(2_000_000d - creation + 15).Within(0.01));
    }

    static Entity ShipWithPower(StarSystem sys, DateTime at, double stored, double storeMax, double reactorKw)
    {
        var energy = new EnergyGenAbilityDB(at)
        {
            EnergyType = new TestElectricity(),
            MaxOutputFromReactor = reactorKw,
        };
        energy.EnergyStored["electricity"] = stored;
        energy.EnergyStoreMax["electricity"] = storeMax;
        var ship = Entity.Create();
        sys.AddEntity(ship, new BaseDataBlob[] { energy });
        return ship;
    }

    sealed class TestElectricity : ICargoable
    {
        public int ID => 0;
        public string UniqueID => "electricity";
        public string CargoTypeID => "energy";
        public string Name => "electricity";
        public long MassPerUnit => 0;
        public double VolumePerUnit => 0;
    }

    static ModDataStore Load()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    static ComponentDesign Design(Entity faction, FactionDataStore data, string templateId, params (string Key, double Value)[] props)
    {
        data.Unlock(templateId);
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "balance-" + templateId,
            Name = templateId,
            TemplateId = templateId,
        };
        if (props.Length > 0)
        {
            blueprint.Properties = props.Select(prop => new ComponentDesignBlueprint.Property
            {
                Key = prop.Key,
                Value = new JValue(prop.Value),
            }).ToList();
        }
        return ComponentDesignFromJson.Create(faction, data, blueprint);
    }
}

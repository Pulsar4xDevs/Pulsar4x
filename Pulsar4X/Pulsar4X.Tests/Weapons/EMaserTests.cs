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
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>
/// The EMaser on four sliders (Wavelength, Aperture, Pulse Energy, Recharge; the emaser-simplify plan): the fire rate
/// follows Recharge, the mirror weighs with its area, the laser draws ship power (and a ship short of it recharges slower),
/// its efficiency stays under 1 at every wavelength, and the stock laser designs build.
/// </summary>
[TestFixture]
public class EMaserTests
{
    Game _game = null!;
    StarSystem _sys = null!;
    Entity _faction = null!;
    int _designs;

    FactionDataStore Data => (_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data;

    [SetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        _game.Settings.EnforceSingleThread = true;
        _faction = FactionFactory.CreateBasicFaction(_game, "EMaser", "EMS", 0);
        _faction.FactionOwnerID = _faction.Id;
        foreach (var good in Data.LockedCargoGoods.GetAll().Values.Select(c => c.UniqueID).ToList())
            Data.Unlock(good);
        _sys = new StarSystem();
        _sys.Initialize(_game, "EMaser");
    }

    ComponentDesign Laser(params (string key, double value)[] properties)
    {
        Data.Unlock("laser-weapon");
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "laser-weapon-test-" + (++_designs),
            Name = "laser-weapon",
            TemplateId = "laser-weapon",
        };
        if (properties.Length > 0)
            blueprint.Properties = properties.Select(p => new ComponentDesignBlueprint.Property { Key = p.key, Value = new JValue(p.value) }).ToList();
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    /// <summary>A bare ship with a power plant of <paramref name="plantKw"/> (none at 0), its store full.</summary>
    Entity Ship(double plantKw)
    {
        var ship = Entity.Create(_faction.Id);
        _sys.AddEntity(ship, new BaseDataBlob[] { new ComponentInstancesDB() });
        if (plantKw > 0)
        {
            new EnergyGenerationAtb("fissile-fuels", 0.001, "electricity", plantKw, 1e9).OnComponentInstallation(ship, null!);
            if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
            power.EnergyStored["electricity"] = power.EnergyStoreMax["electricity"];
        }
        return ship;
    }

    /// <summary>
    /// Mounts <paramref name="laser"/> on <paramref name="ship"/> with an empty magazine and counts the seconds of the firing
    /// pass until it holds a pulse (it would fire on the next pass); <paramref name="limit"/> when it never does.
    /// </summary>
    static int SecondsToCharge(Entity ship, ComponentDesign laser, int limit = 200)
    {
        var instance = new ComponentInstance(laser);
        ship.AddComponent(instance);
        var state = instance.GetAbilityState<WeaponState>();
        state.InternalMagCurAmount = 0;
        var firing = new GenericFiringWeaponsDB(new[] { instance });
        ship.SetDataBlob(firing);
        var pass = new GenericFiringWeaponsProcessor();
        for (int s = 1; s <= limit; s++)
        {
            pass.ProcessEntity(ship, 1);
            if (firing.InternalMagQty[0] >= firing.AmountPerShot[0])
                return s;
        }
        return limit;
    }

    [Test]
    public void FireRate_FollowsRecharge()
    {
        var fast = Laser(("Recharge", 5));
        var slow = Laser(("Recharge", 20));
        var atb = fast.GetAttribute<GenericWeaponAtb>();
        Assert.That((atb.InternalMagSize, atb.ReloadAmountPerSec, atb.AmountPerShot, atb.MinShotsPerfire), Is.EqualTo((5, 1, 5, 1)),
            "one pulse held, one point a second, Recharge points a pulse");
        Assert.That(SecondsToCharge(Ship(10_000), fast), Is.EqualTo(5));
        Assert.That(SecondsToCharge(Ship(10_000), slow), Is.EqualTo(20));
    }

    [Test]
    public void Aperture_AddsMass_InProportionToItsArea()
    {
        var small = Laser(("Aperture", 0.5));
        var big = Laser(("Aperture", 2));
        Assert.That(big.MassPerUnit, Is.GreaterThan(small.MassPerUnit));
        // The mirror is pi D^2 / 4 x 100 kg/m², x 1.2 for the mount: 2 m adds (3.14 - 0.196) x 100 x 1.2 = 353 kg.
        Assert.That(big.MassPerUnit - small.MassPerUnit, Is.EqualTo(Math.PI * (4 - 0.25) / 4 * 100 * 1.2).Within(2));
        Assert.That(big.GetAttribute<GenericBeamWeaponAtb>().ApertureM, Is.EqualTo(2));
    }

    [Test]
    public void StockLaser_IsAPowerConsumer_DrawingPulseOverEfficiencyAndRecharge()
    {
        var laser = Laser();
        var draw = laser.GetAttribute<PowerConsumerAtb>();
        // 1 MJ / (0.3 x 5 s) = 667 kW.
        Assert.That(draw.Draw_kW, Is.EqualTo(1000 / (0.3 * 5)).Within(1e-6));
        Assert.That(laser.GetAttribute<GenericBeamWeaponAtb>().Energy, Is.EqualTo(1_000_000), "1 MJ a pulse");

        var ship = Ship(10_000);
        ship.AddComponent(new ComponentInstance(laser));
        // Lasers draw only while engaged (Jon, 17 Dec 2026): newly installed, it is idle.
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.AuxDemand, Is.EqualTo(0).Within(1e-6), "installing it idle adds nothing to the ship's loads");
    }

    [Test]
    public void IdleLasers_DrawNothing_EngagedLasers_DrawTheirRechargePower()
    {
        var laser = Laser();
        double draw = laser.GetAttribute<PowerConsumerAtb>().Draw_kW;
        var ship = Ship(10_000);
        Data.Unlock("beam-fire-control");
        ComponentDesigner.StartResearched = true;
        ComponentDesign fcDesign;
        try
        {
            fcDesign = ComponentDesignFromJson.Create(_faction, Data, new ComponentDesignBlueprint
            {
                UniqueID = "beam-fire-control-test", Name = "beam-fire-control", TemplateId = "beam-fire-control",
            });
        }
        finally { ComponentDesigner.StartResearched = false; }
        var fcInstance = new ComponentInstance(fcDesign);
        ship.AddComponent(fcInstance);
        var lasers = new[] { new ComponentInstance(laser), new ComponentInstance(laser) };
        foreach (var l in lasers)
            ship.AddComponent(l);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        double sensors = power.AuxDemand;
        double fcDraw = fcDesign.GetAttribute<PowerConsumerAtb>().Draw_kW;
        Assert.That(sensors, Is.EqualTo(fcDraw).Within(1e-6), "idle lasers add nothing: only the fire control draws");

        // Assigned to a fire control with no target: still idle.
        var fc = fcInstance.GetAbilityState<FireControlAbilityState>();
        fc.SetChildren(lasers.Select(l => (ComponentTreeHeirarchyAbilityState)l.GetAbilityState<WeaponState>()).ToArray());
        LaserEngagement.RefreshAuxDemand(ship);
        Assert.That(power.AuxDemand, Is.EqualTo(sensors).Within(1e-6), "assigned, no target: idle");

        // The fire control has a target: both lasers draw their recharge power.
        var target = Entity.Create(_faction.Id);
        _sys.AddEntity(target, new BaseDataBlob[] { new Pulsar4X.Names.NameDB("Target") });
        fc.SetTarget(target);
        LaserEngagement.EngagementChanged(ship);
        Assert.That(power.AuxDemand, Is.EqualTo(sensors + 2 * draw).Within(1e-6), "target set: both lasers draw");

        // Target lost: idle again.
        fc.SetTarget(null!);
        LaserEngagement.EngagementChanged(ship);
        Assert.That(power.AuxDemand, Is.EqualTo(sensors).Within(1e-6), "target lost: idle");

        // Open fire with no target: engaged while firing.
        fc.IsEngaging = true;
        LaserEngagement.EngagementChanged(ship);
        Assert.That(power.AuxDemand, Is.EqualTo(sensors + 2 * draw).Within(1e-6), "open fire: both lasers draw");
        fc.IsEngaging = false;
        LaserEngagement.EngagementChanged(ship);
        Assert.That(power.AuxDemand, Is.EqualTo(sensors).Within(1e-6), "cease fire: idle");

        // An engaged laser taken off the ship stops drawing.
        fc.SetTarget(target);
        LaserEngagement.EngagementChanged(ship);
        ship.RemoveComponent(lasers[0]);
        Assert.That(power.AuxDemand, Is.EqualTo(sensors + draw).Within(1e-6), "one engaged laser left");
    }

    [Test]
    public void ShipShortOfPower_RechargesSlower_AndOneWithNoPowerNotAtAll()
    {
        var laser = Laser(("Recharge", 5));
        double draw = laser.GetAttribute<PowerConsumerAtb>().Draw_kW;
        Assert.That(SecondsToCharge(Ship(10 * draw), laser), Is.EqualTo(5), "plenty of power: the design's Recharge");
        Assert.That(SecondsToCharge(Ship(draw / 2), laser), Is.InRange(10, 11), "half the draw: twice as long");
        Assert.That(SecondsToCharge(Ship(draw / 4), laser), Is.InRange(20, 21), "a quarter: four times as long");
        Assert.That(SecondsToCharge(Ship(0), laser, 100), Is.EqualTo(100), "no plant: it never recharges");
    }

    [TestCase(10000)]
    [TestCase(1064)]
    [TestCase(1000)]
    [TestCase(100)]
    [TestCase(10)]
    [TestCase(1)]
    public void Efficiency_IsAlwaysBelowOne(double wavelengthNm)
    {
        var laser = Laser(("Wavelength", wavelengthNm));
        double draw = laser.GetAttribute<PowerConsumerAtb>().Draw_kW;
        double efficiency = 1000 / (draw * 5); // 1 MJ every 5 s
        double expected = 0.3 * Math.Min(1, Math.Sqrt(wavelengthNm / 1000));
        Assert.That(efficiency, Is.EqualTo(expected).Within(1e-9));
        Assert.That(efficiency, Is.GreaterThan(0).And.LessThan(1));
    }

    [Test]
    public void Efficiency_At100nm_IsAThirdOfThePeak_AndShorterDrawsMore()
    {
        double at1um = Laser(("Wavelength", 1000)).GetAttribute<PowerConsumerAtb>().Draw_kW;
        double at100nm = Laser(("Wavelength", 100)).GetAttribute<PowerConsumerAtb>().Draw_kW;
        Assert.That(at1um / at100nm, Is.EqualTo(Math.Sqrt(0.1)).Within(1e-9));
        Assert.That(Laser(("Wavelength", 100)).MassPerUnit, Is.GreaterThan(Laser(("Wavelength", 1000)).MassPerUnit), "more waste heat, more radiator");
    }

    [Test]
    public void Range_IsBurnThroughOn1cmSteel_AndGrowsWithPulseAndAperture()
    {
        // 1 MJ at 1064 nm, 0.5 m: the armour reflects 60 %, 0.4 MJ melts 1 cm of steel (5.49e7 J/m²) over a 4.8 cm spot, reached at 12.4 km.
        double stock = Laser().GetAttribute<GenericBeamWeaponAtb>().MaxRange;
        Assert.That(stock, Is.EqualTo(12_364).Within(10));
        Assert.That(Laser(("Pulse Energy", 10)).GetAttribute<GenericBeamWeaponAtb>().MaxRange, Is.GreaterThan(stock));
        Assert.That(Laser(("Aperture", 2)).GetAttribute<GenericBeamWeaponAtb>().MaxRange, Is.EqualTo(4 * stock).Within(50));
        Assert.That(Laser(("Pulse Energy", 0.01)).GetAttribute<GenericBeamWeaponAtb>().MaxRange, Is.EqualTo(1000), "too weak to burn through: the 1 km floor");
    }

    [Test]
    public void StockLaserDesigns_BuildInTheirScenarios()
    {
        var warp = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        if (!warp.Faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var stock = factionFactionInfoDB.InternalComponentDesigns["default-design-laser-weapon"];
        Assert.That(stock.GetAttribute<GenericBeamWeaponAtb>().Energy, Is.EqualTo(1_000_000));
        Assert.That(stock.GetAttribute<GenericWeaponAtb>().AmountPerShot, Is.EqualTo(5));
        Assert.That(stock.MassPerUnit, Is.InRange(1300, 1325));
        PrintLaserShips(warp.Game);

        var expanse = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        var designs = expanse.Game.Factions.Values.Where(f => f.HasDataBlob<FactionInfoDB>())
            .SelectMany(f => (f.TryGetDataBlob<FactionInfoDB>(out var fFactionInfoDB) ? fFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).InternalComponentDesigns.Values).ToList();
        var ir = designs.First(d => d.UniqueID == "flashpoint-design-laser-ir");
        var precision = designs.First(d => d.UniqueID == "flashpoint-design-laser-precision");
        Assert.That(ir.GetAttribute<GenericBeamWeaponAtb>().WaveLength, Is.EqualTo(10000));
        Assert.That(ir.GetAttribute<GenericBeamWeaponAtb>().ApertureM, Is.EqualTo(1));
        Assert.That(ir.GetAttribute<GenericBeamWeaponAtb>().Energy, Is.EqualTo(500_000));
        Assert.That(precision.GetAttribute<GenericBeamWeaponAtb>().WaveLength, Is.EqualTo(1000));
        Assert.That(precision.GetAttribute<GenericBeamWeaponAtb>().ApertureM, Is.EqualTo(2));
        Assert.That(precision.GetAttribute<GenericBeamWeaponAtb>().Energy, Is.EqualTo(60_000));
        foreach (var laser in new[] { ir, precision })
        {
            Assert.That(laser.GetAttribute<GenericWeaponAtb>().AmountPerShot, Is.EqualTo(3), laser.Name + ": one pulse every 3 s, as before");
            TestContext.Out.WriteLine($"{laser.Name}: {laser.MassPerUnit} kg, {laser.VolumePerUnit:0.##} m³, crew {laser.CrewReq}, draw {laser.GetAttribute<PowerConsumerAtb>().Draw_kW:0} kW");
        }
        PrintLaserShips(expanse.Game);
    }

    /// <summary>Each ship design that carries a laser, its lasers' draw and its plant's output (for the report).</summary>
    static void PrintLaserShips(Game game)
    {
        foreach (var faction in game.Factions.Values.Where(f => f.HasDataBlob<FactionInfoDB>()))
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            foreach (var ship in factionInfoDB.ShipDesigns.Values)
            {
                double lasers = 0, other = 0, plant = 0;
                foreach (var (design, count) in ship.Components)
                {
                    if (design.TryGetAttribute<EnergyGenerationAtb>(out var gen))
                        plant += gen.PowerOutputMax * count;
                    if (design.TryGetAttribute<PowerConsumerAtb>(out var use))
                    {
                        if (design.HasAttribute<GenericBeamWeaponAtb>())
                            lasers += use.Draw_kW * count;
                        else
                            other += use.Draw_kW * count;
                    }
                }
                if (lasers > 0)
                {
                    if (!faction.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
                    TestContext.Out.WriteLine($"{nameDB.DefaultName}: {ship.Name}: lasers {lasers:0} kW, other loads {other:0.#} kW, plant {plant:0.#} kW: {(plant >= lasers + other ? "covers it" : "SHORT")}");
                }
            }
        }
    }
}

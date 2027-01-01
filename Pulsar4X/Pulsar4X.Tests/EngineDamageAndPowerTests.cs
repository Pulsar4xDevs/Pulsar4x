using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
[NonParallelizable]
public class EngineDamageAndPowerTests
{
    static readonly Game _game = InitGame();
    Entity _faction = null!;
    Entity _star = null!;
    Entity _planet = null!;
    StarSystem _sys = null!;
    ICargoable _fuel = null!;
    ICargoable _electricity = null!;

    static Game InitGame()
    {
        var modLoader = new ModLoader();
        var data = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", data);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", data);
        return new Game(new NewGameSettings(), data);
    }

    [SetUp]
    public void SetUp()
    {
        foreach (var sys in _game.Systems)
            sys.SetActivityStateInternal(SystemActivityState.Stasis);
        _sys = new StarSystem();
        _sys.Initialize(_game, "EngineDamageSys", -1);
        _sys.IncrementExternalObserver(priority: true);
        _faction = _game.Factions.Values.First(f => f.HasDataBlob<FactionInfoDB>());
        var factionData = _faction.GetDataBlob<FactionInfoDB>().Data;
        factionData.Unlock("methalox");
        factionData.Unlock(CoreIds.Electricity);
        _fuel = factionData.CargoGoods.GetAny("methalox")
            ?? factionData.CargoGoods.GetMaterialsList().First();
        _electricity = factionData.CargoGoods.GetAny(CoreIds.Electricity)
            ?? factionData.CargoGoods.GetAll().Values.First();

        _star = Entity.Create();
        _sys.AddEntity(_star, new List<BaseDataBlob>
        {
            new PositionDB(Vector3.Zero),
            MassVolumeDB.NewFromMassAndRadius_m(1.9885e30, 6.96e8),
            new StarInfoDB { Luminosity = 1f },
            new OrbitDB(),
            new NameDB("Sol")
        });

        _planet = Entity.Create();
        var planetOrbit = OrbitDB.FromMajorPlanetFormat(_star, 1.9885e30, 5.972e24, 1.5e11, 0, 0, 0, 0, 0, _sys.StarSysDateTime);
        _sys.AddEntity(_planet, new List<BaseDataBlob>
        {
            new PositionDB(OrbitMath.GetPosition(planetOrbit, _sys.StarSysDateTime), _star),
            MassVolumeDB.NewFromMassAndRadius_m(5.972e24, 6.371e6),
            planetOrbit,
            new NameDB("Earth")
        });
    }

    Entity MakeShip(string name, double dryMassKg = 100_000, double fuelMassKg = 20_000)
    {
        var orbit = OrbitDB.FromMajorPlanetFormat(_planet, 5.972e24, dryMassKg + fuelMassKg, 7.0e6, 0, 0, 0, 0, 0, _sys.StarSysDateTime);
        var pos = new PositionDB(OrbitMath.GetPosition(orbit, _sys.StarSysDateTime), _planet);
        var cargo = new CargoStorageDB(_fuel.CargoTypeID, 1e9);
        var ship = Entity.Create(_faction.Id);
        _sys.AddEntity(ship, new List<BaseDataBlob>
        {
            pos,
            orbit,
            MassVolumeDB.NewFromMassAndRadius_m(dryMassKg, 10),
            new ComponentInstancesDB(),
            cargo,
            new ShipInfoDB(),
            new ActionQueueDB(),
            new NameDB(name, _faction.Id, name)
        });
        if (fuelMassKg > 0)
            CargoTransferProcessor.AddRemoveCargoMass(ship, _fuel, fuelMassKg);
        return ship;
    }

    static ComponentDesign MakeEngineDesign(string id, double ve, string fuelId, double burnRate, double powerKW = 0, float destructionPct = 0.25f)
    {
        var d = new ComponentDesign
        {
            UniqueID = id,
            Name = id,
            MassPerUnit = 1000,
            VolumePerUnit = 1,
            DestructionPercent = destructionPct
        };
        d.AttributesByType[typeof(NewtonionThrustAtb)] = new NewtonionThrustAtb(ve, fuelId, burnRate, powerKW);
        return d;
    }

    static ComponentDesign MakeWarpDesign(string id, double warpPower, double creationCost, double sustainCost, float destructionPct = 0.25f)
    {
        var d = new ComponentDesign
        {
            UniqueID = id,
            Name = id,
            MassPerUnit = 2000,
            VolumePerUnit = 2,
            DestructionPercent = destructionPct
        };
        d.AttributesByType[typeof(WarpDriveAtb)] = new WarpDriveAtb(warpPower, CoreIds.Electricity, creationCost, sustainCost, creationCost * 0.5);
        return d;
    }

    static ComponentDesign MakeJumpDesign(string id, double maxMassKg, double energyPerTonneKJ, float destructionPct = 0.25f)
    {
        var d = new ComponentDesign
        {
            UniqueID = id,
            Name = id,
            MassPerUnit = 1500,
            VolumePerUnit = 2,
            DestructionPercent = destructionPct
        };
        d.AttributesByType[typeof(JumpDriveAtb)] = new JumpDriveAtb(maxMassKg, CoreIds.Electricity, energyPerTonneKJ);
        return d;
    }

    static ComponentDesign MakeFillerDesign(string id)
    {
        var d = new ComponentDesign
        {
            UniqueID = id,
            Name = id,
            MassPerUnit = 500,
            VolumePerUnit = 1
        };
        d.AttributesByType[typeof(GameEngine.People.AdminSpaceAtb)] = new GameEngine.People.AdminSpaceAtb(0, 1);
        return d;
    }

    void AddPlant(Entity ship, double outputKW, double demandKW = 0, double storedKJ = 1_000_000)
    {
        var reactor = new ComponentDesign
        {
            UniqueID = "test-reactor-" + Guid.NewGuid().ToString("N"),
            Name = "Test Reactor",
            MassPerUnit = 500,
            VolumePerUnit = 1
        };
        reactor.AttributesByType[typeof(EnergyGenerationAtb)] = new EnergyGenerationAtb("", 0, _electricity.UniqueID, outputKW, 1e9);
        ship.AddComponent(new ComponentInstance(reactor) { SlotId = "reactor-" + Guid.NewGuid().ToString("N") });

        var gen = ship.GetDataBlob<EnergyGenAbilityDB>();
        gen.EnergyStoreMax[_electricity.UniqueID] = storedKJ;
        gen.EnergyStored[_electricity.UniqueID] = storedKJ;
        if (demandKW > 0)
            gen.AddDemand(demandKW, ship.StarSysDateTime);
    }

    static DamageResult Hit(params ComponentDamage[] parts)
        => new DamageResult(DamageStatus.Completed, "test", parts, Array.Empty<Breach>(), Array.Empty<DebrisBody>());

    [Test]
    public void EngineDestroyed_LowersThrustAccelerationAndDeltaV_AndZeroDrivesRefusesBurn()
    {
        var ship = MakeShip("TwoEngineShip");
        ship.AddComponent(new ComponentInstance(MakeFillerDesign("hull-filler")) { SlotId = "hull-0" });
        AddPlant(ship, 100);

        var engDesign = MakeEngineDesign("chem-eng", ve: 4000, fuelId: _fuel.UniqueID, burnRate: 10);
        var e1 = new ComponentInstance(engDesign) { SlotId = "eng-1" };
        var e2 = new ComponentInstance(engDesign) { SlotId = "eng-2" };
        ship.AddComponent(e1);
        ship.AddComponent(e2);

        var thrust = ship.GetDataBlob<NewtonThrustAbilityDB>();
        double massTotal = ship.GetDataBlob<MassVolumeDB>().MassTotal;
        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(80_000).Within(1e-6));
        Assert.That(thrust.FuelBurnRate, Is.EqualTo(20).Within(1e-6));
        Assert.That(thrust.ExhaustVelocity, Is.EqualTo(4000).Within(1e-6));
        Assert.That(thrust.DeltaV, Is.GreaterThan(0));
        double initialAccel = thrust.ThrustInNewtons / massTotal;

        // Destroy engine 1 through DamageResultApplier
        var app1 = DamageResultApplier.Apply(ship, Hit(new ComponentDamage("eng-1", 1f, 0f, Destroyed: true)));
        Assert.That(app1.ShipDestroyed, Is.False);
        Assert.That(app1.ComponentsDestroyed, Is.EqualTo(1));

        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(40_000).Within(1e-6), "losing 1 of 2 engines halves thrust");
        Assert.That(thrust.FuelBurnRate, Is.EqualTo(10).Within(1e-6), "losing 1 of 2 engines halves burn rate");
        double after1Accel = thrust.ThrustInNewtons / ship.GetDataBlob<MassVolumeDB>().MassTotal;
        Assert.That(after1Accel, Is.LessThan(initialAccel * 0.6), "max acceleration drops with the lost engine");

        var spec1 = MoveCostShip.FromEntity(ship);
        Assert.That(spec1.ThrustInNewtons, Is.EqualTo(40_000).Within(1e-6));

        // Destroy engine 2 -> zero working drives
        var app2 = DamageResultApplier.Apply(ship, Hit(new ComponentDamage("eng-2", 1f, 0f, Destroyed: true)));
        Assert.That(app2.ShipDestroyed, Is.False);

        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(0).Within(1e-9));
        Assert.That(thrust.FuelBurnRate, Is.EqualTo(0).Within(1e-9));
        Assert.That(thrust.ExhaustVelocity, Is.EqualTo(0).Within(1e-9));
        Assert.That(thrust.DeltaV, Is.EqualTo(0).Within(1e-9));

        // Planner and command creation refuse with clear reason
        Assert.That(MovePlanner.TryBuildMoveActions(ship, _planet, out _, out string planReason), Is.False);
        Assert.That(planReason, Does.Contain("no").IgnoreCase);

        var cargoLib = _faction.GetDataBlob<FactionInfoDB>().Data.CargoGoods;
        Assert.That(NewtonThrustAction.CreateCommand(cargoLib, ship, new Vector3(0, 100, 0), _sys.StarSysDateTime), Is.Null);

        var translator = new Pulsar4X.Engine.Api.CommandTranslator(_game);
        var cmdRes = translator.Translate(_faction, ship, new NewtonThrustCommand(ship.Id, _sys.StarSysDateTime, new Vec3(0, 100, 0)));
        Assert.That(cmdRes.Accepted, Is.False);
        Assert.That(cmdRes.RejectionReason, Does.Contain("no working reaction drives").IgnoreCase);
    }

    [Test]
    public void EngineDisabledAndRepaired_RemovesAndRestoresThrust()
    {
        var ship = MakeShip("RepairShip");
        ship.AddComponent(new ComponentInstance(MakeFillerDesign("hull-filler")) { SlotId = "hull-0" });
        AddPlant(ship, 100);

        var engDesign = MakeEngineDesign("chem-eng", ve: 5000, fuelId: _fuel.UniqueID, burnRate: 8, destructionPct: 0.25f);
        var eng = new ComponentInstance(engDesign) { SlotId = "eng-1" };
        ship.AddComponent(eng);

        var thrust = ship.GetDataBlob<NewtonThrustAbilityDB>();
        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(40_000).Within(1e-6));
        double fullDv = thrust.DeltaV;
        Assert.That(fullDv, Is.GreaterThan(0));

        // Damage to 20% health (below 25% StopWorkingAtPercent -> disabled, not destroyed)
        var app = DamageResultApplier.Apply(ship, Hit(new ComponentDamage("eng-1", 1f, 0.20f, Destroyed: false)));
        Assert.That(app.ComponentsDisabled, Is.EqualTo(1));
        Assert.That(app.ComponentsDestroyed, Is.EqualTo(0));
        Assert.That(eng.IsWorking, Is.False);
        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(0).Within(1e-9), "disabled engine gives 0 thrust");
        Assert.That(thrust.DeltaV, Is.EqualTo(0).Within(1e-9));

        // Repair back to 100% and recalc (as SalvageOps / ThrumbroodHealing / SpaceMaster do)
        eng.HealthPercent = 1.0f;
        ReCalcProcessor.ReCalcAbilities(ship);
        Assert.That(eng.IsWorking, Is.True);
        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(40_000).Within(1e-6), "repaired engine restores full thrust");
        Assert.That(thrust.FuelBurnRate, Is.EqualTo(8).Within(1e-6));
        Assert.That(thrust.DeltaV, Is.EqualTo(fullDv).Within(1e-6));
    }

    [Test]
    public void ResizingDrive_DoesNotDoubleThrust()
    {
        var ship = MakeShip("ResizeShip");
        var engDesign = MakeEngineDesign("resize-eng", ve: 10_000, fuelId: _fuel.UniqueID, burnRate: 2, powerKW: 50);
        ship.AddComponent(new ComponentInstance(engDesign) { SlotId = "eng-1" });

        var thrust = ship.GetDataBlob<NewtonThrustAbilityDB>();
        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(20_000).Within(1e-6));

        // Resize the installed design in place and recount repeatedly
        var atb = engDesign.GetAttribute<NewtonionThrustAtb>();
        atb.FuelBurnRate = 5;
        atb.PowerDraw_kW = 125;
        NewtonionThrustAtb.Recalc(ship);
        NewtonionThrustAtb.Recalc(ship);

        Assert.That(thrust.ThrustInNewtons, Is.EqualTo(50_000).Within(1e-6));
        Assert.That(thrust.FuelBurnRate, Is.EqualTo(5).Within(1e-6));
        Assert.That(thrust.PowerDraw_kW, Is.EqualTo(125).Within(1e-6));
    }

    [Test]
    public void ElectricDriveShortOnPower_ThrottlesInNewtonianAndSimpleBurns_KeepingExhaustVelocity()
    {
        var fullShip = MakeShip("IonFull", dryMassKg: 50_000, fuelMassKg: 10_000);
        var lowShip = MakeShip("IonLow", dryMassKg: 50_000, fuelMassKg: 10_000);

        var ionDesign = MakeEngineDesign("ion-eng", ve: 40_000, fuelId: _fuel.UniqueID, burnRate: 4.0, powerKW: 1000);
        fullShip.AddComponent(new ComponentInstance(ionDesign) { SlotId = "eng-1" });
        lowShip.AddComponent(new ComponentInstance(ionDesign) { SlotId = "eng-1" });

        AddPlant(fullShip, outputKW: 1000, demandKW: 0);
        AddPlant(lowShip, outputKW: 300, demandKW: 50); // 250 kW available -> 0.25 throttle

        Assert.That(NewtonionMovementProcessor.PowerThrottle(fullShip), Is.EqualTo(1.0).Within(1e-9));
        Assert.That(NewtonionMovementProcessor.PowerThrottle(lowShip), Is.EqualTo(0.25).Within(1e-9));

        // Newtonian combat burn (NewtonMoveDB)
        var t0 = _sys.StarSysDateTime;
        var t1 = t0.AddSeconds(10);
        var vel0 = MoveMath.GetRelativeFutureVelocity(fullShip, t0);
        var moveFull = new NewtonMoveDB(_planet, vel0) { ActionOnDateTime = t0, LastProcessDateTime = t0, ManuverDeltaV = new Vector3(0, 500, 0) };
        var moveLow = new NewtonMoveDB(_planet, vel0) { ActionOnDateTime = t0, LastProcessDateTime = t0, ManuverDeltaV = new Vector3(0, 500, 0) };
        fullShip.SetDataBlob(moveFull);
        lowShip.SetDataBlob(moveLow);

        Assert.That(EngineThrottle.Of(fullShip), Is.EqualTo(1.0).Within(1e-9));
        Assert.That(EngineThrottle.Of(lowShip), Is.EqualTo(0.25).Within(1e-9));

        double fullFuelBefore = fullShip.GetDataBlob<NewtonThrustAbilityDB>().TotalFuel_kg;
        double lowFuelBefore = lowShip.GetDataBlob<NewtonThrustAbilityDB>().TotalFuel_kg;
        double m0Low = lowShip.GetDataBlob<MassVolumeDB>().MassTotal;

        NewtonionMovementProcessor.ProcessEntity(fullShip, t1);
        NewtonionMovementProcessor.ProcessEntity(lowShip, t1);

        double fullBurned = fullFuelBefore - fullShip.GetDataBlob<NewtonThrustAbilityDB>().TotalFuel_kg;
        double lowBurned = lowFuelBefore - lowShip.GetDataBlob<NewtonThrustAbilityDB>().TotalFuel_kg;
        double fullDvSpent = 500 - moveFull.ManuverDeltaV.Length();
        double lowDvSpent = 500 - moveLow.ManuverDeltaV.Length();

        Assert.That(fullBurned, Is.EqualTo(40.0).Within(1e-6));
        Assert.That(lowBurned, Is.EqualTo(10.0).Within(1e-6), "25% power burns 25% propellant");
        Assert.That(lowDvSpent / fullDvSpent, Is.EqualTo(0.25).Within(0.01), "25% power gives ~25% Δv in the same time");

        // Exhaust velocity stays unchanged: ve = dv / ln(m0 / m1)
        double effVe = lowDvSpent / Math.Log(m0Low / (m0Low - lowBurned));
        Assert.That(effVe, Is.EqualTo(40_000).Within(50), "exhaust velocity is preserved when throttled");

        // NewtonSimpleProcessor burn also throttles to 25%
        var simpleShip = MakeShip("IonSimple", dryMassKg: 50_000, fuelMassKg: 10_000);
        simpleShip.AddComponent(new ComponentInstance(ionDesign) { SlotId = "eng-1" });
        AddPlant(simpleShip, outputKW: 250, demandKW: 0);
        double mu = GeneralMath.StandardGravitationalParameter(5.972e24 + simpleShip.GetDataBlob<MassVolumeDB>().MassTotal);
        double r0 = 7.0e6;
        double vCirc = Math.Sqrt(mu / r0);
        var startKe = OrbitMath.KeplerFromPositionAndVelocity(mu, new Vector3(r0, 0, 0), new Vector3(0, vCirc, 0), t0);
        var targetKe = OrbitMath.KeplerFromPositionAndVelocity(mu, new Vector3(r0, 0, 0), new Vector3(0, vCirc * 1.15, 0), t0);
        var simpleDb = new NewtonSimpleMoveDB(_planet, startKe, targetKe, t0) { LastProcessDateTime = t0 };
        simpleShip.SetDataBlob(simpleDb);

        double simpleThrottle = NewtonionMovementProcessor.PowerThrottle(simpleShip);
        double simpleDv = simpleShip.GetDataBlob<NewtonThrustAbilityDB>().DeltaV;
        NewtonSimpleProcessor.ProcessEntity(simpleShip, t1);
        Assert.That(simpleDb.IsFailed, Is.False, $"simpleDb failed: throttle={simpleThrottle}, dv={simpleDv}, fuelTotal={simpleDb.FuelTotal}");
        Assert.That(simpleDb.IsComplete, Is.False, $"simpleDb completed early: fuelTotal={simpleDb.FuelTotal}, fuelBurned={simpleDb.FuelBurned}");
        Assert.That(simpleDb.FuelBurned, Is.EqualTo(10.0).Within(1e-6), $"NewtonSimpleProcessor throttles electric drive to 25% (throttle={simpleThrottle}, fuelTotal={simpleDb.FuelTotal})");
    }

    [Test]
    public void ChemicalDrive_UnaffectedByZeroPowerPlant()
    {
        var ship = MakeShip("ChemNoPower", dryMassKg: 50_000, fuelMassKg: 10_000);
        var chemDesign = MakeEngineDesign("chem-eng", ve: 4000, fuelId: _fuel.UniqueID, burnRate: 5.0, powerKW: 0);
        ship.AddComponent(new ComponentInstance(chemDesign) { SlotId = "eng-1" });
        // No EnergyGenAbilityDB at all!

        Assert.That(NewtonionMovementProcessor.PowerThrottle(ship), Is.EqualTo(1.0).Within(1e-9));

        var t0 = _sys.StarSysDateTime;
        var t1 = t0.AddSeconds(10);
        var vel0 = MoveMath.GetRelativeFutureVelocity(ship, t0);
        var move = new NewtonMoveDB(_planet, vel0) { ActionOnDateTime = t0, LastProcessDateTime = t0, ManuverDeltaV = new Vector3(0, 500, 0) };
        ship.SetDataBlob(move);

        Assert.That(EngineThrottle.Of(ship), Is.EqualTo(1.0).Within(1e-9));
        double fuelBefore = ship.GetDataBlob<NewtonThrustAbilityDB>().TotalFuel_kg;
        NewtonionMovementProcessor.ProcessEntity(ship, t1);
        double burned = fuelBefore - ship.GetDataBlob<NewtonThrustAbilityDB>().TotalFuel_kg;
        Assert.That(burned, Is.EqualTo(50.0).Within(1e-6), "chemical drive burns at 100% with no power plant");
    }

    [Test]
    public void WarpDrive_DestroyedDisabledAndRepaired_UpdatesWarpAbility()
    {
        var ship = MakeShip("WarpShip");
        ship.AddComponent(new ComponentInstance(MakeFillerDesign("hull-filler")) { SlotId = "hull-0" });
        AddPlant(ship, 10_000);

        var warpDesign = MakeWarpDesign("warp-1", warpPower: 500, creationCost: 1000, sustainCost: 200, destructionPct: 0.25f);
        var w1 = new ComponentInstance(warpDesign) { SlotId = "warp-1" };
        var w2 = new ComponentInstance(warpDesign) { SlotId = "warp-2" };
        ship.AddComponent(w1);
        ship.AddComponent(w2);

        var warp = ship.GetDataBlob<WarpAbilityDB>();
        Assert.That(warp.TotalWarpPower, Is.EqualTo(1000).Within(1e-6));
        Assert.That(warp.BubbleCreationCost, Is.EqualTo(2000).Within(1e-6));
        double fullSpeed = warp.MaxSpeed;
        Assert.That(fullSpeed, Is.GreaterThan(0));

        // Destroy warp-1 -> halves power, bubble costs, and speed
        DamageResultApplier.Apply(ship, Hit(new ComponentDamage("warp-1", 1f, 0f, Destroyed: true)));
        Assert.That(warp.TotalWarpPower, Is.EqualTo(500).Within(1e-6));
        Assert.That(warp.BubbleCreationCost, Is.EqualTo(1000).Within(1e-6));
        Assert.That(warp.BubbleSustainCost, Is.EqualTo(200).Within(1e-6));
        Assert.That(warp.MaxSpeed, Is.EqualTo(fullSpeed * 0.5).Within(1e-3));

        // Disable warp-2 (below 25% working threshold) -> 0 power and 0 speed
        DamageResultApplier.Apply(ship, Hit(new ComponentDamage("warp-2", 1f, 0.20f, Destroyed: false)));
        Assert.That(warp.TotalWarpPower, Is.EqualTo(0).Within(1e-9));
        Assert.That(warp.MaxSpeed, Is.EqualTo(0).Within(1e-9));

        // Repair warp-2 -> restores half speed
        w2.HealthPercent = 1.0f;
        ReCalcProcessor.ReCalcAbilities(ship);
        Assert.That(warp.TotalWarpPower, Is.EqualTo(500).Within(1e-6));
        Assert.That(warp.MaxSpeed, Is.EqualTo(fullSpeed * 0.5).Within(1e-3));
    }

    [Test]
    public void JumpDrive_DisabledRepairedAndDestroyed_UpdatesJumpAbility()
    {
        var ship = MakeShip("JumpShip", dryMassKg: 100_000, fuelMassKg: 0);
        ship.AddComponent(new ComponentInstance(MakeFillerDesign("hull-filler")) { SlotId = "hull-0" });
        AddPlant(ship, 10_000, storedKJ: 10_000_000);

        var smallJump = MakeJumpDesign("jump-small", maxMassKg: 120_000, energyPerTonneKJ: 500, destructionPct: 0.25f);
        var bigJump = MakeJumpDesign("jump-big", maxMassKg: 200_000, energyPerTonneKJ: 1500, destructionPct: 0.25f);
        var j1 = new ComponentInstance(smallJump) { SlotId = "jump-1" };
        var j2 = new ComponentInstance(bigJump) { SlotId = "jump-2" };
        ship.AddComponent(j1);
        ship.AddComponent(j2);

        var jumpDb = ship.GetDataBlob<JumpDriveAbilityDB>();
        Assert.That(jumpDb.MaxJumpMass_kg, Is.EqualTo(320_000).Within(1e-6));
        Assert.That(jumpDb.EnergyPerTonne_kJ, Is.EqualTo(1500).Within(1e-6));
        Assert.That(JumpDrive.CanJump(ship, out _), Is.True);

        // Disable the hungrier jump drive -> max mass and energy/tonne both recount!
        DamageResultApplier.Apply(ship, Hit(new ComponentDamage("jump-2", 1f, 0.20f, Destroyed: false)));
        Assert.That(jumpDb.MaxJumpMass_kg, Is.EqualTo(120_000).Within(1e-6));
        Assert.That(jumpDb.EnergyPerTonne_kJ, Is.EqualTo(500).Within(1e-6));
        Assert.That(JumpDrive.CanJump(ship, out _), Is.True);

        // Disable the remaining jump drive -> CanJump is false (NoDrive)
        DamageResultApplier.Apply(ship, Hit(new ComponentDamage("jump-1", 1f, 0.10f, Destroyed: false)));
        Assert.That(jumpDb.MaxJumpMass_kg, Is.EqualTo(0).Within(1e-9));
        Assert.That(JumpDrive.Refusal(ship, out _), Is.EqualTo(JumpRefusalReason.NoDrive));

        // Repair jump-1 -> CanJump returns true
        j1.HealthPercent = 1.0f;
        ReCalcProcessor.ReCalcAbilities(ship);
        Assert.That(jumpDb.MaxJumpMass_kg, Is.EqualTo(120_000).Within(1e-6));
        Assert.That(JumpDrive.CanJump(ship, out _), Is.True);

        // Destroy both -> JumpDriveAbilityDB removed
        DamageResultApplier.Apply(ship, Hit(
            new ComponentDamage("jump-1", 1f, 0f, Destroyed: true),
            new ComponentDamage("jump-2", 1f, 0f, Destroyed: true)));
        Assert.That(ship.HasDataBlob<JumpDriveAbilityDB>(), Is.False);
        Assert.That(JumpDrive.Refusal(ship, out _), Is.EqualTo(JumpRefusalReason.NoDrive));
    }
}

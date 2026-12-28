using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Low-thrust phase 2: continuous-thrust spirals in the sim (LowThrustSpiral math,
/// LowThrustSpiralProcessor, LowThrustTransferAction, LowThrustPlanner).
/// Tolerances: a spiral inside one sphere matches Edelbaum to 0.5% (the only differences are the
/// hourly tick and propellant bookkeeping); a transfer with sphere hand-overs to 5% (the sim
/// spirals to 0.98 of a sphere and hands over at 1.05, where Edelbaum uses the sphere itself).
/// </summary>
[TestFixture]
public class LowThrustSpiralTests
{
    const double EarthMu = 3.986004418e14;
    const double Ve = 40_000;
    const double InSphereTolerance = 0.005;
    const double HandoverTolerance = 0.05;

    // ---------------- pure math ----------------

    // ---------------- sim ----------------

    [Test, Timeout(600_000)]
    public void Sim_SpiralToLowOrbit_MatchesEdelbaum()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var ship = scene.Ship(earthR * 6, 0, "spiral-down");
        scene.SetDrive(ship, 0.002);
        double mu = LowThrustSpiralProcessor.Mu(scene.Earth, ship);
        double r1 = earthR * 6;
        double rLow = OrbitMath.LowOrbitRadius(scene.Earth);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double m0 = massVolumeDB.MassTotal;
        double fuel0 = scene.Fuel(ship);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double dv = Edelbaum.DeltaV(mu, r1, rLow);
        double t = Edelbaum.TransferSeconds(dv, m0, thrust.ThrustInNewtons, thrust.ExhaustVelocity, thrust.FuelBurnRate);

        var preview = MovePlanner.Preview(ship, scene.Earth, scene.Now);
        Assert.That(preview.Feasible, Is.True, preview.Reason);
        Assert.That(preview.Reason, Does.Contain("Low-thrust spiral"));
        Assert.That(preview.Reason, Does.Not.Contain("impulsive"));
        Assert.That(preview.DeltaV, Is.EqualTo(dv).Within(dv * 1e-6));
        Assert.That(preview.EtaSeconds, Is.EqualTo(t).Within(1));

        var action = scene.Order(ship, scene.Earth);
        scene.RunUntil(() => action.IsFinished, scene.Now + TimeSpan.FromSeconds(t * 1.2));

        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        Assert.That(action.DeltaVSpent, Is.EqualTo(dv).Within(dv * InSphereTolerance));
        Assert.That(action.BurnSeconds, Is.EqualTo(t).Within(t * InSphereTolerance));
        Assert.That(fuel0 - scene.Fuel(ship), Is.EqualTo(m0 * (1 - Math.Exp(-dv / Ve))).Within(m0 * (1 - Math.Exp(-dv / Ve)) * InSphereTolerance),
            "propellant follows the rocket equation");
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Parent, Is.EqualTo(scene.Earth));
        Assert.That(orbit.SemiMajorAxis, Is.EqualTo(rLow).Within(rLow * 0.001));
        Assert.That(orbit.Eccentricity, Is.LessThan(1e-3));
        Assert.That(ship.HasDataBlob<LowThrustSpiralDB>(), Is.False, "the leg is cleaned up");
    }

    [Test, Timeout(600_000)]
    public void Sim_EarthToLuna_ArrivesInLowLunarOrbit_WithinEdelbaumEstimate()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var luna = scene.Body("Luna");
        // Start from the window table's parking orbit so the table, the dry run and the sim compare.
        double park = OrbitMath.LowOrbitRadius(scene.Earth);
        var ship = scene.Ship(park, 0, "to-luna");
        scene.SetDrive(ship, 0.005);
        double muE = LowThrustSpiralProcessor.Mu(scene.Earth, ship);
        double muL = LowThrustSpiralProcessor.Mu(luna, ship);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double m0 = shipMassVolumeDB.MassTotal;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!luna.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        double dv = Edelbaum.DeltaV(muE, park, orbitDB.SemiMajorAxis, 0, 0, muL, OrbitMath.LowOrbitRadius(luna));
        double t = Edelbaum.TransferSeconds(dv, m0, thrust.ThrustInNewtons, thrust.ExhaustVelocity, thrust.FuelBurnRate);

        var plan = LowThrustPlanner.Quote(ship, luna, scene.Now);
        Assert.That(plan.Ok, Is.True, plan.Reason);
        Assert.That(plan.DeltaV, Is.EqualTo(dv).Within(dv * HandoverTolerance), "dry run vs Edelbaum");
        Assert.That(plan.BurnSeconds, Is.EqualTo(t).Within(t * HandoverTolerance));

        var row = TransferWindowQuery.Get(scene.Earth, luna, ship);
        Assert.That(row?.DeltaV, Is.Not.Null);
        Assert.That(plan.DeltaV, Is.EqualTo(row!.DeltaV!.Value).Within(row.DeltaV.Value * HandoverTolerance), "dry run vs window table");

        var action = scene.Order(ship, luna);
        DateTime start = scene.Now;
        scene.RunUntil(() => action.IsFinished, start + TimeSpan.FromSeconds(plan.TotalSeconds * 1.3 + 86400));

        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Parent, Is.EqualTo(luna), "captured by Luna");
        Assert.That(orbit.SemiMajorAxis, Is.EqualTo(OrbitMath.LowOrbitRadius(luna)).Within(OrbitMath.LowOrbitRadius(luna) * 0.001));
        Assert.That(action.DeltaVSpent, Is.EqualTo(dv).Within(dv * HandoverTolerance), "sim Δv vs Edelbaum");
        Assert.That(action.BurnSeconds, Is.EqualTo(t).Within(t * HandoverTolerance), "sim burn time vs Edelbaum");
        Assert.That(action.DeltaVSpent, Is.EqualTo(plan.DeltaV).Within(plan.DeltaV * 0.002), "sim vs the quote it was given");
        double took = (action.LastLegArrivedAt - start).TotalSeconds;
        Assert.That(took, Is.EqualTo(plan.TotalSeconds).Within(3600),
            $"arrives when the quote said: plan burn {plan.BurnSeconds:F0} wait {plan.WaitSeconds:F0} first {plan.FirstWaitSeconds:F0} legs {plan.Legs}; sim burn {action.BurnSeconds:F0} planned +{(action.PlannedAt - start).TotalSeconds:F0} departs +{(action.DepartsAt - start).TotalSeconds:F0}");
        Assert.That((action.ArrivedAt - action.LastLegArrivedAt).TotalMinutes, Is.LessThanOrEqualTo(10), "the order sees the arrival");
    }

    [Test, Timeout(600_000)]
    public void Sim_Rendezvous_EndsAlongsideTheBuddy_AndThePlannerSaysArrived()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var ship = scene.Ship(earthR * 2, 0, "rv-ship");
        var buddy = scene.Ship(earthR * 6, 0.7, "rv-buddy");
        scene.SetDrive(ship, 0.005);
        var plan = LowThrustPlanner.Quote(ship, buddy, scene.Now);
        Assert.That(plan.Ok, Is.True, plan.Reason);
        var action = scene.Order(ship, buddy);
        DateTime start = scene.Now;
        scene.RunUntil(() => action.IsFinished, start + TimeSpan.FromSeconds(plan.TotalSeconds) + TimeSpan.FromDays(2));
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        Assert.That((action.LastLegArrivedAt - start).TotalSeconds, Is.EqualTo(plan.TotalSeconds).Within(3600));
        if (!buddy.TryGetDataBlob<OrbitDB>(out var buddyOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        double r = buddyOrbitDB.SemiMajorAxis;
        double sep = ((Vector3)MoveMath.GetAbsoluteFuturePosition(ship, scene.Now) - (Vector3)MoveMath.GetAbsoluteFuturePosition(buddy, scene.Now)).Length();
        Assert.That(sep, Is.LessThanOrEqualTo(MovePlanner.AlongTrackArrivedSeparation(buddy, r)), $"{sep / 1000:N0} km apart");
        var there = MovePlanner.Evaluate(ship, buddy, scene.Now).Single(o => o.Mode == MoveMode.AlreadyThere);
        Assert.That(there.Feasible, Is.True, there.Reason);
    }

    [Test, Timeout(600_000)]
    public void Sim_LunaToEarth_ClimbsOutAndHandsOver()
    {
        using var scene = new Scene();
        var luna = scene.Body("Luna");
        double lunaLow = OrbitMath.LowOrbitRadius(luna);
        var ship = scene.ShipAround(luna, lunaLow * 1.5, 0, "from-luna");
        scene.SetDrive(ship, 0.005);
        var plan = LowThrustPlanner.Quote(ship, scene.Earth, scene.Now);
        Assert.That(plan.Ok, Is.True, plan.Reason);

        var action = scene.Order(ship, scene.Earth);
        scene.RunUntil(() => action.IsFinished, scene.Now + TimeSpan.FromSeconds(plan.TotalSeconds * 1.3 + 86400));
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Parent, Is.EqualTo(scene.Earth));
        Assert.That(orbit.SemiMajorAxis, Is.EqualTo(OrbitMath.LowOrbitRadius(scene.Earth)).Within(OrbitMath.LowOrbitRadius(scene.Earth) * 0.001));
        Assert.That(action.DeltaVSpent, Is.EqualTo(plan.DeltaV).Within(plan.DeltaV * 0.002));
    }

    [Test, Timeout(600_000)]
    public void Sim_PowerShort_ThrottlesAndChargesThePlant()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var ship = scene.Ship(earthR * 2, 0, "half-power");
        scene.SetDrive(ship, 0.002);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        // Draw sized so the reactor covers about half of it.
        double reactorKw = 5_000;
        new EnergyGenerationAtb("fissile-fuels", 0.001, "electricity", reactorKw, 1e9).OnComponentInstallation(ship, null!);
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        // The drive is a must-run load: it gets the plant's output beyond life support (and warp).
        double spare = power.TotalOutputMax - Math.Max(0, power.Demand);
        thrust.PowerDraw_kW = 2 * reactorKw;
        double expected = Math.Min(1, spare / thrust.PowerDraw_kW);
        Assert.That(expected, Is.InRange(0.3, 0.7), $"spare {spare:N0} kW");

        var action = LowThrustTransferAction.CreateCommand(ship, scene.Body("Luna"), scene.Now);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        actionQueueDB.Enqueue(action);
        scene.Step(TimeSpan.FromDays(3));
        Assert.That(ship.HasDataBlob<LowThrustSpiralDB>(), Is.True, action.DetailText);
        if (!ship.TryGetDataBlob<LowThrustSpiralDB>(out var leg)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        Assert.That(leg.Status, Is.EqualTo(LowThrustSpiralStatus.Burning), action.DetailText);
        Assert.That(leg.LastThrottle, Is.EqualTo(expected).Within(0.05), "throttle is the share of power delivered");
        Assert.That(leg.EnergyDrawn_kJ, Is.GreaterThan(0));
        Assert.That(leg.EnergyDrawn_kJ / leg.EnergyWanted_kJ, Is.InRange(expected - 0.05, 1.0));
        // Δv is the full-thrust rate scaled by the throttle actually received.
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double fullRateDv = thrust.ThrustInNewtons / massVolumeDB.MassTotal * leg.BurnSeconds;
        Assert.That(leg.DeltaVSpent, Is.EqualTo(fullRateDv * leg.EnergyDrawn_kJ / leg.EnergyWanted_kJ).Within(fullRateDv * 0.02));
        Assert.That(action.DetailText, Does.Contain("power short"));

        // The plant drops out mid-burn (here: the draw dwarfs it, so the throttle is effectively
        // zero): the burn stalls instead of thrusting for free, and resumes when power returns.
        // (Zeroing the plant outright also starves life support, and that event pause holds the queue.)
        double dvBefore = leg.DeltaVSpent;
        double fuelBefore = scene.Fuel(ship);
        double draw = thrust.PowerDraw_kW;
        thrust.PowerDraw_kW = 1e12;
        scene.Step(TimeSpan.FromDays(1));
        Assert.That(leg.Status, Is.EqualTo(LowThrustSpiralStatus.Burning));
        Assert.That(leg.LastThrottle, Is.LessThan(1e-6));
        Assert.That(leg.DeltaVSpent - dvBefore, Is.LessThan(1e-2));
        Assert.That(fuelBefore - scene.Fuel(ship), Is.LessThan(1e-3), "no propellant without power");
        Assert.That(action.DetailText, Does.Contain("waiting for power"));
        thrust.PowerDraw_kW = draw;
        scene.Step(TimeSpan.FromDays(1));
        Assert.That(leg.LastThrottle, Is.EqualTo(expected).Within(0.05), "resumes");
        Assert.That(leg.DeltaVSpent - dvBefore, Is.GreaterThan(1));
    }

    [Test, Timeout(600_000)]
    public void Sim_OutOfPropellant_StopsOnACircularOrbit_AndFails()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var ship = scene.Ship(earthR * 2, 0, "dry-tank");
        // Enough for about a third of the climb to 12 Earth radii.
        double mu = LowThrustSpiralProcessor.Mu(scene.Earth, ship);
        double dv = Edelbaum.DeltaV(mu, earthR * 2, earthR * 12);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double dry = massVolumeDB.MassTotal - scene.Fuel(ship);
        scene.SetFuel(ship, dry * (Math.Exp(dv / 3 / Ve) - 1));
        scene.SetDrive(ship, 0.002);
        var target = scene.Ship(earthR * 12, 2, "far-buddy");

        var action = LowThrustTransferAction.CreateCommand(ship, target, scene.Now);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        shipActionQueueDB.Enqueue(action);
        scene.RunUntil(() => action.IsFinished, scene.Now + TimeSpan.FromDays(60));

        Assert.That(action.Status, Is.EqualTo(ActionStatus.Failed));
        Assert.That(action.DetailText, Does.Contain("out of propellant"));
        Assert.That(scene.Fuel(ship), Is.LessThan(1));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Eccentricity, Is.LessThan(1e-3), "left on a circular orbit");
        Assert.That(orbit.SemiMajorAxis, Is.InRange(earthR * 2.05, earthR * 11));
        Assert.That(ship.HasDataBlob<LowThrustSpiralDB>(), Is.False);
    }

    [Test, Timeout(600_000)]
    public void SaveRoundTrip_MidSpiral_ResumesWhereItLeftOff()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var ship = scene.Ship(earthR * 6, 0, "saved-mid-spiral");
        scene.SetDrive(ship, 0.002);
        var action = scene.Order(ship, scene.Earth);
        scene.Step(TimeSpan.FromDays(5));
        if (!ship.TryGetDataBlob<LowThrustSpiralDB>(out var leg)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        Assert.That(leg.Status, Is.EqualTo(LowThrustSpiralStatus.Burning));

        int shipId = ship.Id;
        var nextId = scene.Game.NextEntityID;
        var counter = scene.Game.EntityIDCounter;
        Game loaded;
        try
        {
            string json = Game.Save(scene.Game);
            scene.Game.NextEntityID = 0;
            scene.Game.EntityIDCounter = 0;
            loaded = Game.Load(json);
            loaded.Settings.EnforceSingleThread = true;
        }
        finally
        {
            if (scene.Game.EntityIDCounter < counter) scene.Game.EntityIDCounter = counter;
            if (scene.Game.NextEntityID < nextId) scene.Game.NextEntityID = nextId;
        }

        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(shipId, out var copy), Is.True);
        if (!copy.TryGetDataBlob<LowThrustSpiralDB>(out var copyLeg)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        Assert.That(copyLeg.Status, Is.EqualTo(leg.Status));
        Assert.That(copyLeg.Radius_m, Is.EqualTo(leg.Radius_m));
        Assert.That(copyLeg.Angle_rad, Is.EqualTo(leg.Angle_rad));
        Assert.That(copyLeg.DeltaVSpent, Is.EqualTo(leg.DeltaVSpent));
        Assert.That(copyLeg.LastProcessDateTime, Is.EqualTo(leg.LastProcessDateTime));
        Assert.That(copyLeg.SOIParent.Id, Is.EqualTo(scene.Earth.Id));
        if (!copy.TryGetDataBlob<ActionQueueDB>(out var copyActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var copyAction = copyActionQueueDB.ActionList.OfType<LowThrustTransferAction>().Single();
        Assert.That(copyAction.TargetEntityGuid, Is.EqualTo(scene.Earth.Id));
        Assert.That(copyAction.CurrentLeg, Is.SameAs(copyLeg), "the order rebinds to the saved leg");

        // Both copies fly on and arrive the same way.
        scene.RunUntil(() => action.IsFinished, scene.Now + TimeSpan.FromDays(60));
        var copyScene = Scene.Wrap(loaded, scene.Earth.Id);
        copyScene.RunUntil(() => copyAction.IsFinished, copyScene.Now + TimeSpan.FromDays(60));
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        Assert.That(copyAction.Status, Is.Not.EqualTo(ActionStatus.Failed), copyAction.DetailText);
        Assert.That(copyAction.DeltaVSpent, Is.EqualTo(action.DeltaVSpent).Within(action.DeltaVSpent * 1e-4));
        Assert.That(copyAction.BurnSeconds, Is.EqualTo(action.BurnSeconds).Within(action.BurnSeconds * 1e-4));
        if (!copy.TryGetDataBlob<OrbitDB>(out var copyOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(copyOrbitDB.SemiMajorAxis, Is.EqualTo(shipOrbitDB.SemiMajorAxis).Within(1));
    }

    [Test]
    public void Planner_LowThrustShip_EmitsTheSpiralOrder_ChemicalShipDoesNot()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var ship = scene.Ship(earthR * 2, 0, "planner-low");
        var buddy = scene.Ship(earthR * 6, 0.7, "planner-buddy");
        Assert.That(MovePlanner.TryBuildMoveActions(ship, buddy, out var chemical, out string why, scene.Now), Is.True, why);
        Assert.That(chemical.OfType<LowThrustTransferAction>(), Is.Empty);

        scene.SetDrive(ship, 0.002);
        Assert.That(MovePlanner.TryBuildMoveActions(ship, buddy, out var low, out why, scene.Now), Is.True, why);
        Assert.That(low.Single(), Is.TypeOf<LowThrustTransferAction>());
    }

    [Test]
    public void Quote_EarthToMars_IsWithinEdelbaumOfTheWindowTable()
    {
        using var scene = new Scene();
        double earthR = scene.EarthRadius;
        var mars = scene.Body("Mars");
        var ship = scene.Ship(earthR * 2, 0, "to-mars");
        scene.SetDrive(ship, 0.005);
        var plan = LowThrustPlanner.Quote(ship, mars, scene.Now);
        Assert.That(plan.Ok, Is.True, plan.Reason);
        var row = TransferWindowQuery.Get(scene.Earth, mars, ship);
        Assert.That(row?.DeltaV, Is.Not.Null);
        // The table parks at a low Earth orbit, this ship at 2 Earth radii: compare the Edelbaum
        // compose from the ship's own radius.
        if (!scene.Earth.TryGetDataBlob<OrbitDB>(out var earthOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var sun = earthOrbitDB.Parent!;
        double muS = LowThrustSpiralProcessor.Mu(sun, ship);
        if (!scene.Earth.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!mars.TryGetDataBlob<OrbitDB>(out var marsOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        double dv = Edelbaum.DeltaV(muS, orbitDB.SemiMajorAxis, marsOrbitDB.SemiMajorAxis,
            LowThrustSpiralProcessor.Mu(scene.Earth, ship), earthR * 2,
            LowThrustSpiralProcessor.Mu(mars, ship), OrbitMath.LowOrbitRadius(mars));
        // Mars is eccentric (e ≈ 0.093): the sim spirals to where Mars will be, Edelbaum to its SMA,
        // and circular speed differs by up to ~5% across that range.
        Assert.That(plan.DeltaV, Is.EqualTo(dv).Within(dv * 0.10), "Mars is eccentric; Edelbaum uses its SMA");
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double t = Edelbaum.TransferSeconds(dv, massVolumeDB.MassTotal,
            newtonThrustAbilityDB.ThrustInNewtons, Ve, shipNewtonThrustAbilityDB.FuelBurnRate);
        Assert.That(plan.BurnSeconds, Is.EqualTo(t).Within(t * 0.10));
        Assert.That(plan.WaitSeconds, Is.LessThan(1.5 * 780 * 86400.0), "phase wait inside a synodic period and a half");
    }

    // ---------------- scene ----------------

    sealed class Scene : IDisposable
    {
        public Game Game = null!;
        public Entity Faction = null!;
        public Entity Earth = null!;
        ShipDesign _design = null!;
        ICargoable _methalox = null!;
        double _fuelKg;

        public Scene() => Start();

        Scene(Game game, Entity earth)
        {
            Game = game;
            Earth = earth;
        }

        public static Scene Wrap(Game game, int earthId)
        {
            Assert.That(game.GlobalManager.TryGetGlobalEntityById(earthId, out var earth), Is.True);
            return new Scene(game, earth);
        }

        void Start()
        {
            const string BaseMod = "Pulsar4x";
            const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
            ModsState.RefreshModsList("Data");
            var mods = ModsState.AvailableMods;
            var paths = new[] { mods.Single(m => m.Mod.ModName == BaseMod).Path }.ToList();
            var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), EarlyTech);
            var catalog = GameLifecycle.BuildCatalog(store);
            var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
            var request = new NewGameRequest(
                ModManifestPaths: paths, FactionName: "Low Thrust Corp", FactionAbbreviation: "LTC",
                SpeciesId: catalog.Species.First().Id, ColonyId: catalog.Colonies.First().Id,
                SystemId: systems.First().Id, BodyId: systems.First().StartingBodies.First().Id,
                EnabledSystems: systems.Select(s => s.Id).ToList(), MaxSystems: 10, MasterSeed: 12345678,
                StartingFunds: 100_000_000, EleStart: true, SMPassword: "", PlayerPassword: "");
            var result = GameLifecycle.CreateGameCore(store, request);
            Assert.That(result, Is.Not.Null);
            Game = result!.Value.game;
            Game.Settings.EnforceSingleThread = true;
            Faction = result.Value.faction;
            var starship = Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == Faction.Id);
            Earth = starship.GetSOIParentEntity()!;
            if (!Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            _design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
            if (!Faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            _methalox = factionFactionInfoDB.Data.CargoGoods.GetAny("methalox")!;
            if (!starship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            _fuelKg = cargoStorageDB.GetMassStored(_methalox!, false);
        }

        public DateTime Now => Earth.StarSysDateTime;
        public double EarthRadius => (Earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB) ? earthMassVolumeDB : throw new KeyNotFoundException(nameof(MassVolumeDB))).RadiusInM;

        public Entity Body(string name)
            => Earth.Manager!.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .Single(e => (e.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName == name);

        public Entity Ship(double radius, double angle, string name) => ShipAround(Earth, radius, angle, name);

        public Entity ShipAround(Entity parent, double radius, double angle, string name)
        {
            var ship = ShipFactory.CreateShip(_design, Faction, new Vector3(radius * Math.Cos(angle), radius * Math.Sin(angle), 0), parent, name);
            CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, _fuelKg);
            return ship;
        }

        public double Fuel(Entity ship) => (ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetMassStored(_methalox, false);

        public void SetFuel(Entity ship, double kg)
            => CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, kg - Fuel(ship));

        /// <summary>Low-TWR drive at <paramref name="acceleration"/> with an ion-class exhaust velocity and no power draw.</summary>
        public void SetDrive(Entity ship, double acceleration)
        {
            if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double mass = massVolumeDB.MassTotal;
            thrust.ExhaustVelocity = Ve;
            thrust.ThrustInNewtons = acceleration * mass;
            thrust.FuelBurnRate = thrust.ThrustInNewtons / Ve;
            thrust.PowerDraw_kW = 0;
            NewtonionMovementProcessor.UpdateNewtonThrustAbilityDB(ship);
            Assert.That(Edelbaum.IsLowThrust(thrust.ThrustInNewtons, mass), Is.True);
        }

        public LowThrustTransferAction Order(Entity ship, Entity target)
        {
            Assert.That(MovePlanner.TryBuildMoveActions(ship, target, out var actions, out string why, Now), Is.True, why);
            var action = actions.OfType<LowThrustTransferAction>().Single();
            if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            actionQueueDB.Enqueue(action);
            return action;
        }

        public void Step(TimeSpan span) => RunUntil(() => false, Now + span);

        public void RunUntil(Func<bool> done, DateTime limit)
        {
            for (int i = 0; i < 100_000 && !done() && Now < limit; i++)
            {
                DateTime to = Now + TimeSpan.FromDays(1) < limit ? Now + TimeSpan.FromDays(1) : limit;
                Game.TimePulse.TimeStep(to);
                Assert.That(Game.TimePulse.LastFault, Is.Null, Game.TimePulse.LastFault?.Report);
            }
        }

        public void Dispose() { }
    }
}

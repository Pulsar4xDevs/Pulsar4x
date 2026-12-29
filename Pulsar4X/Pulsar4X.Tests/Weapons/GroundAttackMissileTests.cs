using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Storage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons;

/// <summary>Strike follow-ups items 3 and 4: a missile with ground attack guidance, launched in play, brakes and strikes a colony.</summary>
[TestFixture]
[NonParallelizable]
public class GroundAttackMissileTests
{
    [Test]
    public void AGroundAttackMissile_FiredByTheFireControl_BrakesOnItsOwnFuel_AndStrikesTheColony()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        game.Settings.EnforceSingleThread = true;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        if (!game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var designs = factionInfoDB.MissileDesigns;
        var solid = designs[OrbitalStrikeQaStart.MissileId];
        var ga = designs[OrbitalStrikeQaStart.GroundAttackMissileId];
        Assert.That(GroundAttackGuidance.CanAttackGround(solid), Is.False, "no ground attack suite and a solid booster");
        Assert.That(GroundAttackGuidance.CanAttackGround(ga), Is.True);

        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var fc = componentInstancesDB.AllComponents.Values.Where(c => c.HasAblity<FireControlAbilityState>())
            .Select(c => c.GetAbilityState<FireControlAbilityState>())
            .First(f => f.GetChildrenInstances().Length == 1 && f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>());
        var tube = fc.GetChildrenInstances()[0];
        var launcher = tube.Design.GetAttribute<MissileLauncherAtb>();
        Assert.That(GroundAttackGuidance.PlanFor(ship, colony, solid, launcher.LaunchSpeedFor(solid.WetMass)), Is.Null, "the old missile is not launched at the ground");
        Assert.That(tube.GetAbilityState<WeaponState>().AssignOrdnance(ga), Is.True);

        var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse");
        SetTargetFireControlOrder.CreateCommand(game, game.TimePulse.GameGlobalDateTime, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id, warehouse.SlotId);
        SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);

        // The frigate starts too close for a burn now: its fire control launches at once on a coast plan (strike follow-ups 2, item 2),
        // and the missiles come round, burn and fly down. Each is followed; the one that strikes first is checked.
        var flights = new Dictionary<int, (double Top, double Last, double Miss, double Accuracy, string? Aim)>();
        double launchedAt = 0;
        var start = game.TimePulse.GameGlobalDateTime;
        for (int i = 0; i < 8000 && !colony.HasDataBlob<ColonyStrikeDB>(); i++)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(1));
            game.TimePulse.WaitUntilStopped();
            foreach (var guidance in ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().Where(g => g.LaunchedById == ship.Id && g.OwningEntity!.IsValid))
            {
                if (launchedAt == 0)
                    launchedAt = (game.TimePulse.GameGlobalDateTime - start).TotalSeconds;
                if (!guidance.OwningEntity!.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                double speed = newtonMoveDB.CurrentVector_ms.Length();
                flights.TryGetValue(guidance.OwningEntity.Id, out var f);
                flights[guidance.OwningEntity.Id] = (Math.Max(f.Top, speed), speed, guidance.GroundMissM, guidance.GroundAccuracyM, guidance.AimSlotId);
            }
        }
        var struck = flights.FirstOrDefault(kv => !(game.GlobalManager.TryGetGlobalEntityById(kv.Key, out var e) && e.IsValid));
        var (top, last, miss, accuracy, aim) = struck.Value;
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        var log = shipLogDB.Entries.Select(e => e.Text).ToList();
        foreach (var line in log.Where(l => l.Contains("Ground Attack")).Take(14))
            TestContext.Out.WriteLine(line);
        if (!colony.TryGetDataBlob<ShipLogDB>(out var colonyShipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        foreach (var line in colonyShipLogDB.Entries.TakeLast(2))
            TestContext.Out.WriteLine(line.Text);
        TestContext.Out.WriteLine($"launched {launchedAt:0} s in; fastest {top:0} m/s, {last:0} m/s at the top of the air; last predicted miss {miss:0} m; aimed at {aim}");

        Assert.That(flights, Is.Not.Empty, "the fire control launched it");
        Assert.That(launchedAt, Is.LessThan(5), "at once");
        // With its 80 kg of fuel (strike follow-ups 3, item 1) it can burn onto the colony at once from the frigate's place; with less it
        // coasts round to a later burn (AStrikeTime_LaunchesNow_AndTheMissileComesRoundToStrikeThen covers that).
        Assert.That(aim, Is.EqualTo(warehouse.SlotId), "the fire control's aim slot is carried");
        Assert.That(log.Any(l => l.Contains("braking for")), Is.True, "it braked");
        // Casing-safe (the default): it would brake to 90 % of the fastest its casing survives at; this missile's fuel runs out first.
        double safe = GroundAttackGuidance.SafeEntrySpeedMs(ga, GroundStrike.BodyOf(colony)!, game.StartingGameData);
        TestContext.Out.WriteLine($"casing survives {safe:0} m/s, brakes to {safe * GroundAttackGuidance.CasingSafeMargin:0} m/s");
        Assert.That(top - last, Is.GreaterThan(2000), "the brake took more than 2 km/s off");
        Assert.That(last, Is.LessThan(safe * 1.1), "about the speed its casing survives at (the limit is the worst of three angles)");
        Assert.That(log.Any(l => l.Contains("nothing reached the ground")), Is.False, "its casing held");
        Assert.That(colony.HasDataBlob<ColonyStrikeDB>(), Is.True, "the colony was struck");
        Assert.That(log.Any(l => l.Contains("struck")), Is.True);
        // Strike follow-ups 3, item 1: its fuel covers the whole casing-safe brake and keeps the terminal reserve.
        double brakeTo = GroundAttackGuidance.BrakeToMsFor(ga, GroundStrike.BodyOf(colony)!, game.StartingGameData);
        Assert.That(last, Is.LessThanOrEqualTo(brakeTo + 50), "it braked all the way to its brake-to speed (fuel enough)");
        // Item 2: it braked for its push through the air, and with the fuel left held its speed down to the ground, not its terminal speed (about 180 m/s).
        Assert.That(log.Any(l => l.Contains("to come into the air at")), Is.True);
        var landed = log.Where(l => l.Contains("struck") && l.Contains(" m/s:")).Select(l => double.Parse(System.Text.RegularExpressions.Regex.Match(l, @" at (\d+) m/s:").Groups[1].Value)).ToList();
        TestContext.Out.WriteLine($"brakes to {brakeTo:0} m/s; came down at {string.Join(", ", landed)} m/s");
        Assert.That(landed, Is.Not.Empty);
        Assert.That(landed.Min(), Is.GreaterThan(400), "pushed through the air");
        Assert.That(miss, Is.LessThan(GroundAttackGuidance.TerminalAimM * 2), "the terminal reserve brought it down on the aim");
        Assert.That(accuracy, Is.EqualTo(GroundAttackGuidance.AccuracyM(ga, ship)).And.GreaterThan(0), "its suite's accuracy rides with it into the landing spread");
        // Where on the colony each hit lands is rolled with its landing spread (Accuracy_ComesFromTheSuite_AndJoinsTheLandingSpread).
    }

    /// <summary>
    /// Strike follow-ups 2, item 1: the design's brake. Casing-safe brakes to <see cref="GroundAttackGuidance.CasingSafeMargin"/> of the
    /// fastest its casing survives the air at (the casing does survive there); None does not brake, so the same missile comes into the
    /// air at its full speed.
    /// </summary>
    [Test]
    public void TheBrake_IsTheDesignsChoice_CasingSafeOrNone()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        game.Settings.EnforceSingleThread = true;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var body = GroundStrike.BodyOf(colony)!;
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        var faction = game.Factions[ship.FactionOwnerID];
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var ga = info.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
        var data = game.StartingGameData;

        double safe = GroundAttackGuidance.SafeEntrySpeedMs(ga, body, data);
        double brakeTo = GroundAttackGuidance.BrakeToMsFor(ga, body, data);
        var air = Pulsar4X.Colonies.Impact.EntryAir.Of(body)!;
        TestContext.Out.WriteLine($"casing survives up to {safe:0} m/s; casing-safe brakes to {brakeTo:0} m/s");
        Assert.That(ElectronicsSuite.Of(ga.Components)!.Brake, Is.EqualTo(GroundAttackBrake.CasingSafe), "the default");
        Assert.That(safe, Is.InRange(1000, 20_000));
        Assert.That(brakeTo, Is.EqualTo(safe * GroundAttackGuidance.CasingSafeMargin).Within(1));
        Assert.That(MissileEntry.Run(air, ga, data, ga.WetMass - ga.DryMass, brakeTo, GroundAttackGuidance.MinEntryAngleDeg).Survives, Is.True);
        Assert.That(MissileEntry.Run(air, ga, data, ga.WetMass - ga.DryMass, safe * 1.1, GroundAttackGuidance.MinEntryAngleDeg).Survives
                    && MissileEntry.Run(air, ga, data, ga.WetMass - ga.DryMass, safe * 1.1, 45).Survives, Is.False, "a little faster and it fails at some angle");

        // The same missile with the brake set to None.
        info.Data.Unlock("missile-electronics-suite");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(info.Data.ComponentTemplates["missile-electronics-suite"], info.Data, factionTechDB, "test-ga-suite-no-brake")
            { Name = "No Brake Suite" };
        designer.ComponentDesignProperties["Ground Attack"].SetValueFromInput(1);
        designer.ComponentDesignProperties["Ground Attack Brake"].SetValueFromInput((int)GroundAttackBrake.None);
        var suite = designer.CreateDesign(faction);
        Assert.That(suite.GetAttribute<ElectronicsSuite>().Brake, Is.EqualTo(GroundAttackBrake.None));
        var parts = ga.Components.Select(c => c.design.HasAttribute<ElectronicsSuite>() ? (suite, c.count) : c).ToList();
        // The QA missile's earlier 40 kg of fuel: with its 80 kg it could burn onto the colony at once from here, coming in slow anyway;
        // with 40 it coasts round to a later, smaller burn and keeps its speed.
        var kinetic = new OrdnanceDesign(info, "No Brake Missile", 40, parts, "test-ga-no-brake", true);
        Assert.That(GroundAttackGuidance.BrakeToMsFor(kinetic, body, data), Is.EqualTo(double.PositiveInfinity));
        CargoTransferProcessor.AddStartingCount(ship, kinetic, 1);

        var (log, top, last) = Fly(game, ship, colony, kinetic);
        TestContext.Out.WriteLine($"no brake: fastest {top:0} m/s, {last:0} m/s at the top of the air");
        Assert.That(log.Any(l => l.Contains("braking for")), Is.False, "it does not brake");
        Assert.That(log.Any(l => l.Contains("not braking")), Is.True, "it flies its terminal run unbraked");
        Assert.That(last, Is.GreaterThan(brakeTo + 1000), "it keeps its speed");
        Assert.That(log.Any(l => l.Contains("nothing reached the ground")), Is.True, "and this frag missile's casing does not survive it");

        // Where the fuel suffices the brake stops at the speed it brakes to: a fall from 637 km after a 1.3 km/s retro burn.
        const double mu = 3.986e14, radius = 6_371_000;
        var ground = new GroundAttackGuidance.Ground(mu, radius, air.TopM, new Pulsar4X.Orbital.Vector3(radius, 0, 0));
        var p = new Pulsar4X.Orbital.Vector3(radius + 637_000, 0, 0);
        var v = new Pulsar4X.Orbital.Vector3(0, Math.Sqrt(mu / p.Length()) - 1300, 0);
        var motor = new GroundAttackGuidance.Motor(ga.ExaustVelocity * ga.BurnRate, ga.ExaustVelocity);
        double mass = ga.WetMass * Math.Exp(-1300 / ga.ExaustVelocity);
        double available = GroundAttackGuidance.BrakeDv(ga.DeltaV_ms - 1300);
        double coast = GroundAttackGuidance.Predict(p, v, ground with { BrakeToMs = double.PositiveInfinity }, motor, mass, available).TopVelocity.Length();
        double full = GroundAttackGuidance.Predict(p, v, ground, motor, mass, available).TopVelocity.Length();
        double partial = GroundAttackGuidance.Predict(p, v, ground with { BrakeToMs = coast - 1000 }, motor, mass, available).TopVelocity.Length();
        TestContext.Out.WriteLine($"into the air: no brake {coast:0} m/s, brake to {coast - 1000:0}: {partial:0} m/s, full brake ({available:0} m/s) {full:0} m/s");
        Assert.That(partial, Is.EqualTo(coast - 1000).Within(100), "it brakes to the speed asked");
        Assert.That(full, Is.LessThan(partial - 500), "a full brake takes more");
    }

    /// <summary>
    /// Strike follow-ups 3, item 2: a guided ground attack missile does not fall through the thick air at its terminal speed. With the
    /// fuel it has left it holds a speed (pushing only while the air has it slower), the hold that lands it fastest with its casing
    /// whole, and it brakes harder before the air when that saves casing for the push. With no fuel left it coasts, as before.
    /// </summary>
    [Test]
    public void InTheAir_ItHoldsItsSpeedToTheGround_AsFastAsItsCasingAllows()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var body = GroundStrike.BodyOf(colony)!;
        var faction = game.Factions.Values.First(f => (f.TryGetDataBlob<FactionInfoDB>(out var fFactionInfoDB) ? fFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).MissileDesigns.ContainsKey(OrbitalStrikeQaStart.GroundAttackMissileId));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var ga = factionFactionInfoDB.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
        var data = game.StartingGameData;
        var air = Pulsar4X.Colonies.Impact.EntryAir.Of(body)!;
        var casing = MissileEntry.CasingOf(ga, data);
        double thrust = ga.ExaustVelocity * ga.BurnRate, brakeTo = GroundAttackGuidance.BrakeToMsFor(ga, body, data);

        // The hold: thrust only makes up what the drag takes below it.
        var held = MissileEntry.Run(air, ga.Components, data, ga.BodyDiameter_m, ga.DryMass + 8, 8, thrust, ga.ExaustVelocity, 3000, 30, casing, holdMs: 600);
        var coast = MissileEntry.Run(air, ga.Components, data, ga.BodyDiameter_m, ga.DryMass + 8, 8, 0, ga.ExaustVelocity, 3000, 30, casing);
        TestContext.Out.WriteLine($"hold 600 m/s: ground {held.Fall.EndSpeedMs:0} m/s, {held.Fall.FuelLeftKg:0.0} kg left; coasting {coast.Fall.EndSpeedMs:0} m/s");
        Assert.That(held.Fall.Samples.Where(x => x.AltitudeM > 60_000).All(x => Math.Abs(x.MassKg + x.AblatedKg - (ga.DryMass + 8)) < 1e-6), Is.True, "no fuel burned while faster than the hold");
        Assert.That(held.Fall.EndSpeedMs, Is.GreaterThan(coast.Fall.EndSpeedMs + 200));

        // AirFall: the best hold, never one that burns through.
        var fall = GroundAttackGuidance.AirFall(air, ga.Components, data, ga.BodyDiameter_m, ga.DryMass + 8, 8, thrust, ga.ExaustVelocity, 3000, 30, casing);
        TestContext.Out.WriteLine($"air fall from 3000 m/s with 8 kg: {fall.Fall.EndSpeedMs:0} m/s, casing {fall.Fall.AblatedMassKg:0.00} of {casing.CasingKg:0.00} kg ablated");
        Assert.That(fall.Survives, Is.True);
        Assert.That(fall.Fall.EndSpeedMs, Is.GreaterThan(coast.Fall.EndSpeedMs + 200));
        // No fuel left: it coasts.
        var dry = GroundAttackGuidance.AirFall(air, ga.Components, data, ga.BodyDiameter_m, ga.DryMass, 0, thrust, ga.ExaustVelocity, 3000, 30, casing);
        Assert.That(dry.Fall.EndSpeedMs, Is.EqualTo(MissileEntry.Run(air, ga.Components, data, ga.BodyDiameter_m, ga.DryMass, 0, 0, 0, 3000, 30, casing).Fall.EndSpeedMs));

        // The brake-to: with fuel to spare it brakes below the casing-safe speed to keep casing for the push; with only the brake and the
        // reserve, the casing-safe speed.
        double mass = ga.WetMass * Math.Exp(-1500 / ga.ExaustVelocity);
        double plenty = GroundAttackGuidance.AirBrakeToMs(ga, body, data, 6900, 30, mass, ga.ExaustVelocity * Math.Log(mass / ga.DryMass));
        double tight = GroundAttackGuidance.AirBrakeToMs(ga, body, data, 6900, 30, ga.DryMass * Math.Exp((6900 - brakeTo + 160) / ga.ExaustVelocity), 6900 - brakeTo + 160);
        TestContext.Out.WriteLine($"brake to: {plenty:0} m/s with fuel to spare, {tight:0} m/s with just the brake (casing-safe {brakeTo:0})");
        Assert.That(plenty, Is.LessThan(brakeTo).And.GreaterThanOrEqualTo(GroundAttackGuidance.AirBrakeLowMs));
        Assert.That(tight, Is.EqualTo(brakeTo));
    }

    /// <summary>Loads <paramref name="design"/> in the QA frigate's tube, fires it at <paramref name="colony"/> and flies until it is down; the log, its fastest and last speed.</summary>
    static (List<string> Log, double Top, double Last) Fly(Game game, Entity ship, Entity colony, OrdnanceDesign design)
    {
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var fc = shipComponentInstancesDB.AllComponents.Values.Where(c => c.HasAblity<FireControlAbilityState>())
            .Select(c => c.GetAbilityState<FireControlAbilityState>())
            .First(f => f.GetChildrenInstances().Length == 1 && f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>());
        Assert.That(fc.GetChildrenInstances()[0].GetAbilityState<WeaponState>().AssignOrdnance(design), Is.True);
        SetTargetFireControlOrder.CreateCommand(game, game.TimePulse.GameGlobalDateTime, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id);
        SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);
        Entity? first = null;
        double top = 0, last = 0;
        for (int i = 0; i < 8000; i++)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(1));
            game.TimePulse.WaitUntilStopped();
            first ??= ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().FirstOrDefault(g => g.LaunchedById == ship.Id)?.OwningEntity;
            if (first == null)
                continue;
            if (!first.IsValid)
                break;
            if (!first.TryGetDataBlob<NewtonMoveDB>(out var firstNewtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
            double speed = firstNewtonMoveDB.CurrentVector_ms.Length();
            top = Math.Max(top, speed);
            last = speed;
        }
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipShipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        var log = shipShipLogDB.Entries.Select(e => e.Text).ToList();
        foreach (var line in log.Where(l => l.Contains(design.Name)).Take(8))
            TestContext.Out.WriteLine(line);
        Assert.That(first, Is.Not.Null, "launched");
        return (log, top, last);
    }

    /// <summary>
    /// Strike follow-ups 2, item 4: a ground attack missile is not perfectly guided. Its suite says how far it lands from its aim (the
    /// data: inertial drift by the guidance tech, better with a seeker), a hook multiplies it for the crew (1 for now), and that joins
    /// the guidance's own miss in the landing spread.
    /// </summary>
    [Test]
    public void Accuracy_ComesFromTheSuite_AndJoinsTheLandingSpread()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        var faction = game.Factions[ship.FactionOwnerID];
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var ga = info.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
        int level = info.Data.Techs.TryGetValue("tech-guidance", out var tech) ? tech.Level : 0;

        double inertial = GroundAttackGuidance.AccuracyM(ga, ship);
        TestContext.Out.WriteLine($"guidance tech level {level}: inertial and altimeter {inertial:0.#} m");
        Assert.That(inertial, Is.EqualTo(30 * Math.Pow(0.7, level)).Within(0.01), "from the data");
        Assert.That(GroundAttackGuidance.CrewAccuracyFactor(ship), Is.EqualTo(1), "no crew skill yet");

        ComponentDesign Suite(string id, string seeker)
        {
            info.Data.Unlock("missile-electronics-suite");
            if (!faction.TryGetDataBlob<FactionTechDB>(out var factionFactionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            var designer = new ComponentDesigner(info.Data.ComponentTemplates["missile-electronics-suite"], info.Data, factionFactionTechDB, id) { Name = id };
            designer.ComponentDesignProperties["Ground Attack"].SetValueFromInput(1);
            designer.ComponentDesignProperties[seeker].SetValueFromInput(1);
            return designer.CreateDesign(faction);
        }
        foreach (var (seeker, share) in new[] { ("Passive Seeker", 0.3), ("Active Seeker", 0.15) })
        {
            var suite = Suite("test-ga-" + seeker, seeker);
            var parts = ga.Components.Select(c => c.design.HasAttribute<ElectronicsSuite>() ? (suite, c.count) : c).ToList();
            var withSeeker = new OrdnanceDesign(info, "Seeker " + seeker, ga.WetMass - ga.DryMass, parts, "test-ga-design-" + seeker, true);
            TestContext.Out.WriteLine($"{seeker}: {GroundAttackGuidance.AccuracyM(withSeeker, ship):0.#} m");
            Assert.That(GroundAttackGuidance.AccuracyM(withSeeker, ship), Is.EqualTo(inertial * share).Within(0.01));
        }

        Assert.That(GroundAttackGuidance.SpreadM(3, 30), Is.EqualTo(Math.Sqrt(9 + 900)).Within(1e-9));
        Assert.That(GroundAttackGuidance.SpreadM(0, 0), Is.EqualTo(1), "never a point");
        // The tighter the spread, the more often it lands on the aimed building.
        var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse");
        int Hits(double sigma)
        {
            var rng = new Random(7);
            return Enumerable.Range(0, 400).Count(_ => GroundStrike.PickTarget(colony, warehouse.SlotId, sigma, rng).Installation == warehouse);
        }
        int perfect = Hits(GroundAttackGuidance.SpreadM(3, 0)), homing = Hits(GroundAttackGuidance.SpreadM(3, inertial * 0.15)), plain = Hits(GroundAttackGuidance.SpreadM(3, inertial));
        TestContext.Out.WriteLine($"on the warehouse of 400: {perfect} at 3 m (the old perfect guidance), {homing} with an active seeker, {plain} inertial only");
        Assert.That(perfect, Is.GreaterThan(homing));
        Assert.That(homing, Is.GreaterThan(plain));
    }

    /// <summary>
    /// Strike follow-ups 2, item 2b: launch now, strike later. With a strike time on the fire control (185 min on, later than its earliest
    /// strike at about 100 min), the frigate still launches at once; the missile coasts round, burns, and comes into the air at that time
    /// or at its first chance after (the colony comes into reach once an orbit, about every 93 min: here at about 192 min).
    /// </summary>
    [Test]
    public void AStrikeTime_LaunchesNow_AndTheMissileComesRoundToStrikeThen()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        game.Settings.EnforceSingleThread = true;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
        if (!game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var ga = factionInfoDB.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var fc = componentInstancesDB.AllComponents.Values.Where(c => c.HasAblity<FireControlAbilityState>())
            .Select(c => c.GetAbilityState<FireControlAbilityState>())
            .First(f => f.GetChildrenInstances().Length == 1 && f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>());
        var tube = fc.GetChildrenInstances()[0];
        Assert.That(tube.GetAbilityState<WeaponState>().AssignOrdnance(ga), Is.True);

        var start = game.TimePulse.GameGlobalDateTime;
        var earliest = GroundAttackGuidance.PlanFor(ship, colony, ga, tube.Design.GetAttribute<MissileLauncherAtb>().LaunchSpeedFor(ga.WetMass));
        Assert.That(earliest, Is.Not.Null);
        var strikeAt = start + TimeSpan.FromMinutes(100);
        TestContext.Out.WriteLine($"earliest strike in {earliest!.Value.StrikeInS / 60:0} min (coast {earliest.Value.CoastS / 60:0} min); asked for in 100 min");
        Assert.That(earliest.Value.StrikeInS, Is.LessThan(100 * 60), "the asked time is later than the earliest");

        SetTargetFireControlOrder.CreateCommand(game, start, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id, null, strikeAt);
        SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);
        double launchedAt = -1;
        // A second at a time up to the launch, then half a minute at a time round to the strike.
        while (game.TimePulse.GameGlobalDateTime < start.AddHours(3) && !colony.HasDataBlob<ColonyStrikeDB>())
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(launchedAt < 0 ? 1 : 30));
            game.TimePulse.WaitUntilStopped();
            if (launchedAt < 0 && ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().Any(g => g.LaunchedById == ship.Id))
                launchedAt = (game.TimePulse.GameGlobalDateTime - start).TotalSeconds;
        }
        double struckAt = (game.TimePulse.GameGlobalDateTime - start).TotalSeconds;
        if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
        var log = shipLogDB.Entries.Select(e => e.Text).ToList();
        foreach (var line in log.Where(l => l.Contains("Ground Attack")).Take(8))
            TestContext.Out.WriteLine(line);
        TestContext.Out.WriteLine($"launched {launchedAt:0} s in, struck {struckAt / 60:0.0} min in");
        Assert.That(fc.GroundStrikeAt, Is.EqualTo(strikeAt), "the fire control keeps the strike time");
        Assert.That(launchedAt, Is.InRange(0, 5), "launched at once");
        Assert.That(colony.HasDataBlob<ColonyStrikeDB>(), Is.True, "the colony was struck");
        Assert.That(struckAt, Is.GreaterThanOrEqualTo(100 * 60 - 60), "not before the strike time");
        Assert.That(struckAt, Is.LessThan(100 * 60 + 20 * 60), "and at the first chance after it");
    }

    /// <summary>
    /// The ground attack missile comes down on the colony wherever on Earth the colony stands. Its guidance leads the site with the
    /// body's true (sidereal) turn, aims finely on late course checks, and stops a brake still running in the last seconds so the terminal reserve aims, so it does not depend on the brake
    /// finishing before the air. Sites from docs/agent-notes ("The ground-attack missile misses from many colony sites"), including the
    /// shore the coastal placement picks (16.50 S 39.86 E), the 215 km outlier (18.39 N 53.45 E), and the first site rounded to four
    /// decimals.
    /// </summary>
    static readonly (double Lat, double Lon)[] Sites =
    {
        (-11.404576686097364, -54.693446726881604),
        (-11.4046, -54.6934),
        (-2.96, -79.79),
        (8.35, 50.26),
        (-13.49, 24.89),
        (-16.50, 39.86),
        (18.39, 53.45),
        (18.39, 105.86),
        (19.67, 73.62),
    };

    [Test]
    [NonParallelizable]
    public void AGroundAttackMissile_ComesDownOnTheColony_AtEachSite()
    {
        var misses = new List<string>();
        foreach (var (lat, lon) in Sites)
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
            game.Settings.EnforceSingleThread = true;
            var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
            ColonySites.Place(colony, lat, lon);
            var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == OrbitalStrikeQaStart.ShipDesignId);
            // The frigate goes where the start puts it: LeadDeg of longitude west of the colony, heading east.
            var body = GroundStrike.BodyOf(colony)!;
            if (!body.TryGetDataBlob<MassVolumeDB>(out var bodyMv)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            if (!colony.TryGetDataBlob<PositionDB>(out var colonyPos)) throw new KeyNotFoundException(nameof(PositionDB));
            var west = OrbitalStrikeQaStart.WestOf(Vector3.Normalise(colonyPos.RelativePosition), OrbitalStrikeQaStart.LeadDeg);
            var shipPos = west * (bodyMv.RadiusInM + OrbitalStrikeQaStart.AltitudeM);
            var east = Vector3.Normalise(Vector3.Cross(new Vector3(0, 0, 1), west));
            if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMv)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            var shipVel = east * Math.Sqrt(Pulsar4X.Orbital.GeneralMath.StandardGravitationalParameter(bodyMv.MassDry + shipMv.MassTotal) / shipPos.Length());
            ship.SetDataBlob<OrbitDB>(OrbitDB.FromVector(body, shipMv.MassTotal, bodyMv.MassDry, shipPos, shipVel, body.StarSysDateTime));
            if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            shipPositionDB.RelativePosition = shipPos;
            if (!game.Factions[ship.FactionOwnerID].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var ga = factionInfoDB.MissileDesigns[OrbitalStrikeQaStart.GroundAttackMissileId];
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var fc = componentInstancesDB.AllComponents.Values.Where(c => c.HasAblity<FireControlAbilityState>())
                .Select(c => c.GetAbilityState<FireControlAbilityState>())
                .First(f => f.GetChildrenInstances().Length == 1 && f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>());
            Assert.That(fc.GetChildrenInstances()[0].GetAbilityState<WeaponState>().AssignOrdnance(ga), Is.True);
            SetTargetFireControlOrder.CreateCommand(game, game.TimePulse.GameGlobalDateTime, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id);
            SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);

            var flights = new Dictionary<int, (double Miss, bool Done)>();
            for (int i = 0; i < 12000 && !colony.HasDataBlob<ColonyStrikeDB>(); i++)
            {
                game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddSeconds(1));
                game.TimePulse.WaitUntilStopped();
                foreach (var guidance in ship.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().Where(g => g.LaunchedById == ship.Id && g.OwningEntity!.IsValid))
                    flights[guidance.OwningEntity!.Id] = (guidance.GroundMissM, guidance.BrakeDone);
            }
            bool struck = colony.HasDataBlob<ColonyStrikeDB>();
            // The missile that struck is the one no longer there, as in the fire-control test; later missiles still flying are not the strike.
            var gone = flights.Where(kv => !(game.GlobalManager.TryGetGlobalEntityById(kv.Key, out var e) && e.IsValid)).Select(kv => kv.Value).ToList();
            double miss = gone.Count == 0 ? double.PositiveInfinity : gone.Max(f => f.Miss);
            if (!ship.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
            var log = shipLogDB.Entries.Select(e => e.Text).Where(l => l.Contains("Ground Attack") || l.Contains("de-orbit") || l.Contains("open ground") || l.Contains("braking")).ToList();
            string line = FormattableString.Invariant($"{lat:0.####}, {lon:0.####}: struck {struck}, striking missile predicted miss {miss:0.0} m, all last predicted misses {string.Join("/", flights.Values.Select(f => f.Miss.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}, brake done {string.Join("/", flights.Values.Select(f => f.Done))}");
            TestContext.Out.WriteLine(line);
            foreach (var l in log.Take(6))
                TestContext.Out.WriteLine("   " + l);
            if (!struck || !(miss < GroundAttackGuidance.TerminalAimM * 2))
                misses.Add(line);
        }
        Assert.That(misses, Is.Empty, "every site is struck within 6 m");
    }

    /// <summary>The site led ahead by <see cref="GroundAttackGuidance.Ground.After"/> is where the body's turn really carries it.</summary>
    [Test]
    public void TheSiteLedAhead_IsWhereTheBodysTurnCarriesIt()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.OrbitalStrikeQA", 12345).Game;
        var colony = OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
        var body = GroundStrike.BodyOf(colony)!;
        var now = body.StarSysDateTime;
        var site = ColonySites.RelativePositionAt(colony, now)!.Value;
        if (!body.TryGetDataBlob<MassVolumeDB>(out var mv)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var ground = new GroundAttackGuidance.Ground(3.986e14, mv.RadiusInM, 0, site)
        {
            Spin = Pulsar4X.Galaxy.BodyOrientation.InertialSpin(body, now),
        };
        var solar = ground with { Spin = Pulsar4X.Galaxy.BodyOrientation.Pole(body) * Pulsar4X.Galaxy.BodyOrientation.SpinRate(body) };
        foreach (double t in new[] { 600.0, 1800.0, 3600.0 })
        {
            var truth = ColonySites.RelativePositionAt(colony, now.AddSeconds(t))!.Value;
            double err = (ground.After(t).Site - truth).Length();
            double solarErr = (solar.After(t).Site - truth).Length();
            TestContext.Out.WriteLine(FormattableString.Invariant($"{t:0} s: inertial lead off by {err:0.00} m, solar-rate lead off by {solarErr:0} m"));
            Assert.That(err, Is.LessThan(5), $"led site at {t:0} s");
            Assert.That(solarErr, Is.GreaterThan(100), "the solar-day rate is the wrong one");
        }
    }
}

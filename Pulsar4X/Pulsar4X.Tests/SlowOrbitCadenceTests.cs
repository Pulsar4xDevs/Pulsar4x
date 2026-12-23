using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Orbit perf pass (2026-11-28): the hourly cadence for slow bodies (<see cref="OrbitUpdateSlowDB"/>)
/// with exact positions between refreshes, the rule, and save compatibility.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SlowOrbitCadenceTests
{
    static Game BuildEarth()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        game.LocalHumanFactionId = player.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, store.Colonies["colony-earth"]);
        sol.UpdateActivityState();
        return game;
    }

    static Game SaveAndLoad(Game game)
    {
        string json = Game.Save(game);
        var loaded = Game.Load(json);
        loaded.Settings.EnforceSingleThread = true;
        return loaded;
    }

    static StarSystem Sol(Game game) => game.Systems.Single(s => s.ID == "system-sol");

    static void StepTo(Game game, DateTime when) => game.TimePulse.TimeStep(when);

    static Entity Body(StarSystem sol, string name) => NameLookup.GetFirstEntityWithName(sol, name);

    static void AssertExactPosition(StarSystem sol, Entity body, string label)
    {
        var now = sol.StarSysDateTime;
        if (!body.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!body.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
        var analyticRel = (Vector2)OrbitMath.GetPosition(orbit, OrbitMath.GetTrueAnomaly(orbit, now));
        Assert.That(pos.RelativePosition.X, Is.EqualTo(analyticRel.X), $"{label}: relative X");
        Assert.That(pos.RelativePosition.Y, Is.EqualTo(analyticRel.Y), $"{label}: relative Y");

        var analyticAbs = (Vector2)OrbitMath.GetAbsolutePosition(orbit, now);
        var abs = pos.AbsolutePosition;
        double tol = 1e-12 * Math.Max(1, analyticAbs.Length());
        Assert.That(Math.Abs(abs.X - analyticAbs.X) + Math.Abs(abs.Y - analyticAbs.Y), Is.LessThanOrEqualTo(tol), $"{label}: absolute");
        var future = MoveMath.GetAbsoluteFuturePosition(body, now);
        Assert.That(Math.Abs(future.X - analyticAbs.X) + Math.Abs(future.Y - analyticAbs.Y), Is.LessThanOrEqualTo(tol), $"{label}: MoveMath");
    }

    [Test]
    public void Rule_PutsLongPeriodBodiesOnTheSlowCadence_AndLeavesShipsAndFastMoonsOnFiveMinutes()
    {
        var game = BuildEarth();
        var sol = Sol(game);
        StepTo(game, sol.StarSysDateTime + TimeSpan.FromHours(1));

        Assert.That(SlowOrbits.MinPeriod.TotalDays, Is.EqualTo(300).Within(1e-9));
        var orbits = sol.GetAllDataBlobsOfType<OrbitDB>().Where(o => o.OwningEntity != null).ToList();
        foreach (var orbit in orbits)
        {
            var e = orbit.OwningEntity!;
            bool expected = e.HasDataBlob<SystemBodyInfoDB>() && orbit.Parent != null && orbit.Eccentricity < 1
                            && !orbit.IsStationary && orbit.OrbitalPeriod >= SlowOrbits.MinPeriod;
            Assert.That(e.HasDataBlob<OrbitUpdateSlowDB>(), Is.EqualTo(expected), e.DebuggerDisplay);
            Assert.That(orbit.UpdateSlow, Is.EqualTo(expected), e.DebuggerDisplay);
            if (e.HasDataBlob<ShipInfoDB>())
                Assert.That(e.HasDataBlob<OrbitUpdateSlowDB>(), Is.False, "ships stay on the 5-minute pass");
        }
        Assert.That(Body(sol, "Earth").HasDataBlob<OrbitUpdateSlowDB>(), Is.True, "Earth, 365 d");
        Assert.That(Body(sol, "Ceres").HasDataBlob<OrbitUpdateSlowDB>(), Is.True, "Ceres, 4.6 y");
        Assert.That(Body(sol, "Venus").HasDataBlob<OrbitUpdateSlowDB>(), Is.False, "Venus, 225 d");
        Assert.That(Body(sol, "Luna").HasDataBlob<OrbitUpdateSlowDB>(), Is.False, "Luna, 27 d");
        int slow = sol.GetAllDataBlobsOfType<OrbitUpdateSlowDB>().Count;
        TestContext.Progress.WriteLine($"slow bodies {slow} of {orbits.Count} orbits");
        Assert.That(slow, Is.GreaterThan(orbits.Count * 9 / 10));
    }

    [Test]
    public void SlowBody_PositionBetweenRefreshes_IsTheAnalyticOrbitPosition()
    {
        var game = BuildEarth();
        var sol = Sol(game);
        var start = sol.StarSysDateTime;
        StepTo(game, start + TimeSpan.FromHours(12));
        var earth = Body(sol, "Earth");
        var ceres = Body(sol, "Ceres");
        var luna = Body(sol, "Luna");
        // The slow pass last ran one interval before its next slot.
        // Interval scaled like the engine does for a background system (x10).
        var interval = TimeSpan.FromTicks((long)(SlowOrbits.Interval.Ticks * sol.ManagerSubpulses.FrequencyMultiplier));
        DateTime LastSlowRun() => sol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitUpdateSlowDB)]!.Value - interval;
        var hourMark = LastSlowRun();
        Assert.That(hourMark, Is.LessThanOrEqualTo(sol.StarSysDateTime));

        // Part way to the next slow slot: the 5-minute pass has run since, the slow one has not.
        var probe = sol.StarSysDateTime + TimeSpan.FromMinutes(35);
        StepTo(game, probe);
        Assert.That(sol.StarSysDateTime, Is.EqualTo(probe));
        Assert.That(LastSlowRun(), Is.EqualTo(hourMark));
        AssertExactPosition(sol, earth, "Earth");
        AssertExactPosition(sol, ceres, "Ceres");
        // A fast moon of a slow planet keeps its own 5-minute cache, but its parent's share of
        // the absolute position is exact.
        if (!luna.TryGetDataBlob<PositionDB>(out var lunaPos)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!earth.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var earthAbs = (Vector2)OrbitMath.GetAbsolutePosition(orbitDB, sol.StarSysDateTime);
        var lunaAbs = lunaPos.AbsolutePosition;
        Assert.That(Math.Abs(lunaAbs.X - (earthAbs.X + lunaPos.RelativePosition.X)), Is.LessThanOrEqualTo(1e-12 * earthAbs.Length()));
        Assert.That(Math.Abs(lunaAbs.Y - (earthAbs.Y + lunaPos.RelativePosition.Y)), Is.LessThanOrEqualTo(1e-12 * earthAbs.Length()));

        // The cached velocity is the hourly one (the cadence really is slower) ...
        if (!earth.TryGetDataBlob<OrbitDB>(out var earthOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!earth.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.Velocity, Is.EqualTo((Vector2)earthOrbit.InstantaneousOrbitalVelocityVector_m(hourMark)));
        if (!earth.TryGetDataBlob<PositionDB>(out var earthPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(earthPositionDB.Velocity, Is.Not.EqualTo((Vector2)earthOrbit.InstantaneousOrbitalVelocityVector_m(sol.StarSysDateTime)));
        // ... while velocity queries by time still solve the orbit.
        var v = MoveMath.GetRelativeFutureVelocity(earth, sol.StarSysDateTime);
        Assert.That((v - earthOrbit.InstantaneousOrbitalVelocityVector_m(sol.StarSysDateTime)).Length(), Is.EqualTo(0));

        // An arbitrary future time through the planners' getter.
        var later = sol.StarSysDateTime + TimeSpan.FromMinutes(17.5);
        var f = MoveMath.GetAbsoluteFuturePosition(ceres, later);
        if (!ceres.TryGetDataBlob<OrbitDB>(out var ceresOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var a = (Vector2)OrbitMath.GetAbsolutePosition(ceresOrbitDB, later);
        Assert.That((f - a).Length(), Is.LessThanOrEqualTo(1e-12 * a.Length()));
    }

    [Test]
    public void SaveWithSlowMarkers_RoundTrips_AndMatchesAContinuousRun()
    {
        var game = BuildEarth();
        var sol = Sol(game);
        var start = sol.StarSysDateTime;
        StepTo(game, start + TimeSpan.FromHours(3) + TimeSpan.FromMinutes(20));
        int marks = sol.GetAllDataBlobsOfType<OrbitUpdateSlowDB>().Count;
        Assert.That(marks, Is.GreaterThan(0));
        var nextSlow = sol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitUpdateSlowDB)];
        Assert.That(nextSlow, Is.Not.Null);

        var loaded = SaveAndLoad(game);
        var lsol = Sol(loaded);
        Assert.That(lsol.GetAllDataBlobsOfType<OrbitUpdateSlowDB>().Count, Is.EqualTo(marks));
        Assert.That(lsol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitUpdateSlowDB)], Is.EqualTo(nextSlow));

        var target = start + TimeSpan.FromHours(25) + TimeSpan.FromMinutes(45); // past two background slow passes
        StepTo(game, target);
        StepTo(loaded, target);
        Assert.That(lsol.StarSysDateTime, Is.EqualTo(sol.StarSysDateTime));
        foreach (var name in new[] { "Earth", "Ceres", "Jupiter" })
        {
            if (!Body(sol, name).TryGetDataBlob<PositionDB>(out var a)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!Body(lsol, name).TryGetDataBlob<PositionDB>(out var b)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.That(b.RelativePosition, Is.EqualTo(a.RelativePosition), name + " position");
            if (b.Velocity != a.Velocity)
            {
                if (!Body(sol, name).TryGetDataBlob<OrbitDB>(out var o)) throw new KeyNotFoundException(nameof(OrbitDB));
                for (int m = -600; m <= 0; m += 5)
                {
                    var t = target + TimeSpan.FromMinutes(m);
                    var vv = (Vector2)o.InstantaneousOrbitalVelocityVector_m(t);
                    if (vv == a.Velocity) TestContext.Progress.WriteLine($"{name} continuous velocity is at {t:u}");
                    if (vv == b.Velocity) TestContext.Progress.WriteLine($"{name} loaded velocity is at {t:u}");
                }
                TestContext.Progress.WriteLine($"start {start:u} target {target:u} slow next c={sol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitUpdateSlowDB)]:u} l={lsol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitUpdateSlowDB)]:u}");
            }
            Assert.That(b.Velocity, Is.EqualTo(a.Velocity), name + " cached velocity");
            if (!Body(lsol, name).TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            if (!Body(sol, name).TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
            Assert.That(orbitDB.UpdateSlow, Is.EqualTo(orbitDB2.UpdateSlow), name);
            AssertExactPosition(lsol, Body(lsol, name), name + " after load");
        }
    }

    [Test]
    public void SaveFromBeforeTheSlowCadence_Loads_AndClassifiesOnTheFirstPass()
    {
        var game = BuildEarth();
        var sol = Sol(game);
        StepTo(game, sol.StarSysDateTime + TimeSpan.FromHours(1));
        // Make it look like an old save: no markers, no schedule slot for the slow processor.
        foreach (var mark in sol.GetAllDataBlobsOfType<OrbitUpdateSlowDB>())
            mark.OwningEntity!.RemoveDataBlob<OrbitUpdateSlowDB>();
        foreach (var manager in game.GlobalManagerDictionary.Values)
            manager.ManagerSubpulses.HotLoopProcessorsNextRun.Remove(typeof(OrbitUpdateSlowDB));
        string json = Game.Save(game);
        // No marker objects (the manager keeps an empty store for the type, which loads as nothing).
        Assert.That(json, Does.Not.Contain("\"$type\": \"Pulsar4X.Orbits.OrbitUpdateSlowDB, GameEngine\""));

        var loaded = Game.Load(json);
        loaded.Settings.EnforceSingleThread = true;
        var lsol = Sol(loaded);
        Assert.That(lsol.GetAllDataBlobsOfType<OrbitUpdateSlowDB>(), Is.Empty);

        StepTo(loaded, lsol.StarSysDateTime + TimeSpan.FromHours(2) + TimeSpan.FromMinutes(10));
        Assert.That(lsol.GetAllDataBlobsOfType<OrbitUpdateSlowDB>().Count, Is.GreaterThan(400));
        Assert.That(lsol.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitUpdateSlowDB)], Is.Not.Null);
        if (!Body(lsol, "Earth").TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.UpdateSlow, Is.True);
        AssertExactPosition(lsol, Body(lsol, "Earth"), "Earth");
        AssertExactPosition(lsol, Body(lsol, "Ceres"), "Ceres");
    }

    [Test]
    public void ReplacedOrbit_IsReclassified_AndTheExactGetterFollowsTheNewOrbit()
    {
        var game = BuildEarth();
        var sol = Sol(game);
        StepTo(game, sol.StarSysDateTime + TimeSpan.FromHours(1));
        var ceres = Body(sol, "Ceres");
        if (!ceres.TryGetDataBlob<OrbitDB>(out var old)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(old.UpdateSlow, Is.True);

        // Same elements, new instance (as an orbit change would make).
        var replacement = new OrbitDB(old.Parent, old._parentMass, old._myMass, old.SemiMajorAxis, old.Eccentricity,
            old.Inclination, old.LongitudeOfAscendingNode, old.ArgumentOfPeriapsis, old.MeanAnomalyAtEpoch, old.Epoch);
        ceres.SetDataBlob(replacement);
        if (!ceres.TryGetDataBlob<PositionDB>(out var ceresPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(ceresPositionDB.ExactOrbit, Is.Null, "the getter stops solving the old orbit");

        StepTo(game, sol.StarSysDateTime + TimeSpan.FromHours(1)); // a background system's orbit pass is every 50 min
        Assert.That(replacement.SlowChecked && replacement.UpdateSlow, Is.True);
        if (!ceres.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.ExactOrbit, Is.SameAs(replacement));
        AssertExactPosition(sol, ceres, "Ceres");
    }
}

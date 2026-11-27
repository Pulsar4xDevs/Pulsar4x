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
/// Orbit perf pass (2026-11-28): orbit velocity from the cached trig values instead of per-call
/// rotation matrices. Compared against the old Matrix3d path.
/// </summary>
[TestFixture]
[NonParallelizable]
public class OrbitVelocityClosedFormTests
{
    static IEnumerable<(string name, double a, double e, double i, double loAN, double aoP)> Orbits()
    {
        const double au = 149597870700;
        yield return ("circular equatorial", au, 0, 0, 0, 0);
        yield return ("eccentric", 2.7 * au, 0.6, 0.1, 1.2, 4.0);
        yield return ("near-parabolic ellipse", 30 * au, 0.97, 0.3, 5.9, 2.2);
        yield return ("inclined", 1.5 * au, 0.1, 1.1, 2.5, 0.7);
        yield return ("polar", 7e6, 0.01, Math.PI / 2, 3.3, 1.9);
        yield return ("retrograde", 4.2e8, 0.2, 2.9, 0.4, 5.1);
        yield return ("retrograde inclined negative loAN", 9e9, 0.4, Math.PI - 0.2, -1.3, -2.0);
        yield return ("hyperbolic", -5e8, 1.8, 0.5, 1.0, 0.3);
        yield return ("hyperbolic retrograde", -2e9, 3.5, 2.6, 4.4, 6.0);
    }

    [Test]
    public void ClosedFormVelocity_MatchesTheMatrixPath_AcrossVariedOrbits()
    {
        const double sgp = 1.32712440018e20;
        int compared = 0;
        foreach (var o in Orbits())
        {
            // Stay inside a hyperbola's asymptotes.
            double taMax = o.e < 1 ? Math.PI : Math.Acos(-1 / o.e) - 0.05;
            for (int k = 0; k <= 24; k++)
            {
                double ta = -taMax + 2 * taMax * k / 24.0;
                if (o.e < 1)
                    ta = 2 * Math.PI * k / 24.0;
                var pos = OrbitalMath.GetPosition(o.a, o.e, o.loAN, o.aoP, o.i, ta);
                var reference = OrbitalMath.ParentLocalVeclocityVectorMatrix(sgp, pos, o.a, o.e, ta, o.aoP, o.i, o.loAN);
                var viaAngles = OrbitalMath.ParentLocalVeclocityVector(sgp, pos, o.a, o.e, ta, o.aoP, o.i, o.loAN);
                var viaTrig = OrbitalMath.ParentLocalVeclocityVector(sgp, pos, o.a, o.e, ta, o.aoP,
                    Math.Cos(o.loAN), Math.Sin(o.loAN), Math.Cos(o.i), Math.Sin(o.i));

                Assert.That(double.IsFinite(reference.Length()), $"{o.name} ta={ta}: reference not finite");
                double tol = 1e-12 * reference.Length();
                Assert.That((viaAngles - reference).Length(), Is.LessThanOrEqualTo(tol), $"{o.name} ta={ta}");
                Assert.That((viaTrig - reference).Length(), Is.LessThanOrEqualTo(tol), $"{o.name} ta={ta}");
                compared++;
            }
        }
        Assert.That(compared, Is.EqualTo(9 * 25));
    }

    [Test]
    public void OrbitVelocity_EverySolOrbit_MatchesTheMatrixPath_AndDoesNotAllocate()
    {
        var game = BuildEarth();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var orbits = sol.GetAllDataBlobsOfType<OrbitDB>();
        var now = sol.StarSysDateTime + TimeSpan.FromDays(17.3);
        Assert.That(orbits.Count, Is.GreaterThan(500));

        foreach (var orbit in orbits)
        {
            if (orbit.GravitationalParameter_m3S2 == 0 || orbit.SemiMajorAxis == 0)
                continue;
            double ta = OrbitMath.GetTrueAnomaly(orbit, now);
            var pos = OrbitMath.GetPosition(orbit, ta);
            var reference = OrbitalMath.ParentLocalVeclocityVectorMatrix(orbit.GravitationalParameter_m3S2, pos, orbit.SemiMajorAxis,
                orbit.Eccentricity, ta, orbit.ArgumentOfPeriapsis, orbit.Inclination, orbit.LongitudeOfAscendingNode);
            var v1 = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, now);
            var v2 = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, now, ta);
            double tol = 1e-12 * reference.Length();
            Assert.That((v1 - reference).Length(), Is.LessThanOrEqualTo(tol), orbit.OwningEntity?.DebuggerDisplay);
            Assert.That((v2 - reference).Length(), Is.LessThanOrEqualTo(tol), orbit.OwningEntity?.DebuggerDisplay);
        }

        var tas = orbits.Select(o => OrbitMath.GetTrueAnomaly(o, now)).ToArray();
        double sink = 0;
        for (int k = 0; k < orbits.Count; k++)
            sink += OrbitMath.InstantaneousOrbitalVelocityVector_m(orbits[k], now, tas[k]).X; // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < orbits.Count; k++)
            sink += OrbitMath.InstantaneousOrbitalVelocityVector_m(orbits[k], now, tas[k]).X;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.EqualTo(0), $"velocity pass allocated {allocated} bytes ({sink:E1})");
    }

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

}

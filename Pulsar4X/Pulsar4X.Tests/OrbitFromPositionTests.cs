using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// <see cref="OrbitDB.FromPosition(Entity, Vector3, double, DateTime)"/> gives a circular orbit that passes through the
/// position it was given, off the XY plane too (it used to keep the radius and longitude but drop the latitude).
/// </summary>
[TestFixture]
public class OrbitFromPositionTests
{
    [TestCase(7e6, 0, 0)]              // on the plane: equatorial, as before
    [TestCase(-3e6, 5e6, 0)]
    [TestCase(5e6, 2e6, 4e6)]          // north of the plane
    [TestCase(-4e6, -1e6, -5e6)]       // south of the plane
    [TestCase(0, 0, 8e6)]              // over the pole
    public void TheOrbit_PassesThroughThePosition(double x, double y, double z)
    {
        var (earth, at) = Earth();
        var position = new Vector3(x, y, z);

        var orbit = OrbitDB.FromPosition(earth, position, 1000, at);

        var r = position.Length();
        Assert.That((orbit.GetPosition(at) - position).Length(), Is.LessThan(1e-6 * r));
        Assert.That(orbit.Eccentricity, Is.EqualTo(0));
        Assert.That(orbit.SemiMajorAxis, Is.EqualTo(r).Within(1e-6));
        // The least inclined orbit through the point, prograde.
        Assert.That(orbit.Inclination, Is.EqualTo(Math.Abs(Math.Asin(z / r))).Within(1e-9));

        // Still circular a quarter of an orbit later: the radius holds.
        var later = at + TimeSpan.FromSeconds(orbit.OrbitalPeriod.TotalSeconds / 4);
        Assert.That(orbit.GetPosition(later).Length(), Is.EqualTo(r).Within(1e-6 * r));
    }

    [Test]
    public void APositionOnThePlane_KeepsTheEquatorialOrbit()
    {
        var (earth, at) = Earth();
        var orbit = OrbitDB.FromPosition(earth, new Vector3(-3e6, 5e6, 0), 1000, at);

        Assert.That(orbit.Inclination, Is.EqualTo(0));
        Assert.That(orbit.LongitudeOfAscendingNode, Is.EqualTo(0));
        Assert.That(orbit.TrueAnomalyAtEpoch, Is.EqualTo(Math.Atan2(5e6, -3e6)));
    }

    static (Entity earth, DateTime at) Earth()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        return (NameLookup.GetFirstEntityWithName(sol, "Earth"), sol.StarSysDateTime);
    }
}

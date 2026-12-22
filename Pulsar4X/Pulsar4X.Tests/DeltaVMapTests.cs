using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-284: the procedural delta-v map of Sol from Earth. Patched conics on circular orbits give the textbook figures within a few
/// percent, and the launch and landing legs are the ones the Spaceport pays launch fuel for (ADA-352): aerobraking on a world with air,
/// a powered landing on an airless one, none on a gas giant.
/// </summary>
[TestFixture]
public class DeltaVMapTests
{
    StarSystem _sol = null!;
    Entity _faction = null!;

    [OneTimeSetUp]
    public void SetUp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        _sol = game.Systems.Single(s => s.ID == "system-sol");
        _faction = FactionFactory.CreateBasicFaction(game, "Map", "MAP", 0);
    }

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_sol, name);

    DeltaVMapView Map(string from = "Earth") => DeltaVMap.Build(Body(from), _faction.Id);

    DeltaVBodyLeg Row(DeltaVMapView map, string name) => map.Bodies.Single(b => b.BodyId == Body(name).Id);

    [Test]
    public void OberthBurn_FromRest_IsTheEscapeBurn()
    {
        double mu = 3.986e14, r = 6.771e6;
        double circular = Math.Sqrt(mu / r);
        Assert.That(DeltaVMap.OberthBurn(0, mu, r), Is.EqualTo((Math.Sqrt(2) - 1) * circular).Within(1e-6));
        Assert.That(DeltaVMap.OberthBurn(3000, mu, r), Is.LessThan(3000 + DeltaVMap.OberthBurn(0, mu, r)),
            "the Oberth effect: less than escaping, then adding the excess speed");
    }

    [Test]
    public void FromEarth_TheHubComesFirst_ThenThePlanetsOutward_EachWithItsMoons()
    {
        var map = Map();
        Assert.That(map.Reason, Is.Empty);
        Assert.That(map.HubId, Is.EqualTo(Body("Earth").Id));
        Assert.That(map.Bodies[0].BodyId, Is.EqualTo(Body("Earth").Id));
        Assert.That(map.Bodies[0].Depth, Is.EqualTo(0));
        Assert.That(map.Bodies[0].FromHubDv_mps, Is.EqualTo(0));

        var luna = Row(map, "Luna");
        Assert.That(luna.IsMoon, Is.True);
        Assert.That(luna.FromBodyId, Is.EqualTo(Body("Earth").Id));
        Assert.That(luna.Depth, Is.EqualTo(1), "a moon of the hub hangs off the hub's low orbit");

        var mars = Row(map, "Mars");
        Assert.That(mars.Depth, Is.EqualTo(1));
        int marsAt = map.Bodies.ToList().IndexOf(mars), jupiterAt = map.Bodies.ToList().IndexOf(Row(map, "Jupiter"));
        Assert.That(marsAt, Is.LessThan(jupiterAt), "outward from the star");
    }

    [Test]
    public void TheLegs_AreTheTextbookFigures()
    {
        var map = Map();
        var mars = Row(map, "Mars");
        Assert.That(mars.TransferDv_mps, Is.InRange(3400, 3900), "trans-Mars injection from low Earth orbit");
        Assert.That(mars.CaptureDv_mps, Is.InRange(1800, 2400), "Mars capture into low orbit");
        Assert.That(mars.FromHubDv_mps, Is.EqualTo(mars.TransferDv_mps + mars.CaptureDv_mps).Within(1e-6));

        var luna = Row(map, "Luna");
        Assert.That(luna.TransferDv_mps, Is.InRange(2900, 3300), "trans-lunar injection");
        Assert.That(luna.CaptureDv_mps, Is.InRange(600, 1000), "lunar orbit insertion");

        // A moon of another planet leaves the planet's intercept: the planet's transfer, then its own legs.
        var phobos = Row(map, "Phobos");
        Assert.That(phobos.Depth, Is.EqualTo(2));
        Assert.That(phobos.FromIntercept, Is.True);
        Assert.That(phobos.FromBodyId, Is.EqualTo(Body("Mars").Id));
        Assert.That(phobos.FromHubDv_mps, Is.EqualTo(mars.TransferDv_mps + phobos.TransferDv_mps + phobos.CaptureDv_mps).Within(1e-6));
        Assert.That(luna.FromIntercept, Is.False, "a moon of the hub leaves its low orbit");

        // Not through low Jupiter orbit: braking the arrival at Callisto's orbit is far cheaper than capturing low and climbing back.
        var jupiter = Row(map, "Jupiter");
        var callisto = Row(map, "Callisto");
        Assert.That(callisto.FromHubDv_mps, Is.LessThan(jupiter.FromHubDv_mps), "cheaper than low Jupiter orbit itself");
        Assert.That(callisto.TransferDv_mps + callisto.CaptureDv_mps, Is.InRange(3000, 9000));
    }

    [Test]
    public void LaunchAndLanding_MatchTheSpaceportsFigures_AerobrakingWhereThereIsAir()
    {
        var map = Map();
        foreach (var name in new[] { "Earth", "Mars", "Luna" })
        {
            var row = Row(map, name);
            var (up, down) = SpaceportFuel.LowOrbitDv_mps(Body(name));
            Assert.That(row.LaunchDv_mps, Is.EqualTo(up), name);
            Assert.That(row.LandingDv_mps, Is.EqualTo(down), name);
            Assert.That(row.Atmosphere, Is.EqualTo(SurfaceLaunch.HasAtmosphere(Body(name))), name);
        }
        Assert.That(Row(map, "Earth").Atmosphere, Is.True);
        Assert.That(Row(map, "Earth").LandingDv_mps, Is.LessThan(500), "aerobraking: the deorbit burn only");
        Assert.That(Row(map, "Luna").Atmosphere, Is.False);
        Assert.That(Row(map, "Luna").LandingDv_mps, Is.EqualTo(Row(map, "Luna").LaunchDv_mps).Within(1e-6), "a powered landing");

        var jupiter = Row(map, "Jupiter");
        Assert.That(jupiter.Landable, Is.False);
        Assert.That(jupiter.LandingDv_mps, Is.EqualTo(0));
    }

    [Test]
    public void FromAMoon_TheHubIsItsPlanet()
    {
        var map = Map("Luna");
        Assert.That(map.HubId, Is.EqualTo(Body("Earth").Id));
        Assert.That(map.OriginId, Is.EqualTo(Body("Luna").Id));
        Assert.That(map.Bodies.Select(b => b.BodyId), Is.EqualTo(Map().Bodies.Select(b => b.BodyId)));
    }

    [Test]
    public void TheServer_MapsFromTheHomeColony_TheBodiesTheFactionKnows()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        var game = result!.Value.game;
        game.Settings.EnforceSingleThread = true;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var server = new EngineGameServer(game);
        try
        {
            var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = result.Value.faction.Id }).Session;
            var map = server.PreviewDeltaVMap(session, sol.ID);
            Assert.That(map.Reason, Is.Empty);
            Assert.That(map.HubId, Is.EqualTo(NameLookup.GetFirstEntityWithName(sol, "Earth").Id), "the start colony is on Earth");
            Assert.That(map.Bodies.Select(b => b.Name), Does.Contain("Mars").And.Contain("Luna"));
            Assert.That(server.PreviewDeltaVMap(session, "no-such-system").Reason, Is.EqualTo("system not known"));
        }
        finally
        {
            server.Dispose();
        }
    }
}

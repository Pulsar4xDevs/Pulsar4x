using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>Where a newcomer to a running game starts: further off the more advanced the others are, in a system nobody holds.</summary>
[TestFixture]
[NonParallelizable]
public class NewcomerSpawnerTests
{
    Game _game = null!;
    int _host;

    [SetUp]
    public void NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
        (_game, _host) = (created.Game, created.Faction.Id);
        _game.Settings.EnforceSingleThread = true;
    }

    FactionInfoDB Info(int faction) => _game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException();

    ColonyInfoDB Colony(int faction) => Info(faction).Colonies[0].TryGetDataBlob<ColonyInfoDB>(out var colony) ? colony : throw new KeyNotFoundException();

    int Home(int faction) => _game.Galaxy!.GraphIdOf((StarSystem)Info(faction).Colonies[0].Manager!)!.Value;

    int Jumps(int a, int b) => _game.Galaxy!.Graph.JumpsBetween(Home(a), Home(b), 100)!.Value;

    void Research(int faction, int levels)
    {
        var data = Info(faction).Data;
        while (levels > 0)
            foreach (var tech in data.Techs.Values.Where(t => t.Category != "tech-category-designs" && t.Level < t.MaxLevel).Take(levels).ToList())
            {
                data.IncrementTechLevel(tech);
                levels--;
            }
    }

    [TestCase(0, 3)]
    [TestCase(24, 3)]
    [TestCase(25, 4)]
    [TestCase(100, 7)]
    [TestCase(175, 10)]
    [TestCase(100_000, 10)]
    public void The_distance_grows_with_the_score_up_to_a_limit(int score, int jumps)
        => Assert.That(NewcomerSpawner.JumpsFor(score, new NewcomerSettings()), Is.EqualTo(jumps));

    [Test]
    public void Research_people_and_ships_all_count_as_advancement()
    {
        int score = NewcomerSpawner.AdvancementScore(_game, _host);
        Assert.That(score, Is.InRange(1, new NewcomerSettings().PointsPerJump - 1), "a fresh start adds no jumps yet");

        Research(_host, 7);
        Assert.That(NewcomerSpawner.AdvancementScore(_game, _host), Is.EqualTo(score += 7));

        var people = Colony(_host).Population;
        people[people.Keys.First()] = 50_000_000;
        Assert.That(NewcomerSpawner.AdvancementScore(_game, _host), Is.EqualTo(score += 4));

        ShipFactory.CreateShip(Info(_host).ShipDesigns.Values.First(), _game.Factions[_host], Colony(_host).PlanetEntity, 0.5, "One more");
        Assert.That(NewcomerSpawner.AdvancementScore(_game, _host), Is.EqualTo(score + 1));
    }

    [Test]
    public void A_newcomer_starts_further_from_an_advanced_player()
    {
        var settings = new NewcomerSettings { MinJumps = 2 };
        var (early, first) = NewcomerSpawner.Spawn(_game, "Early Bird", settings);
        Assert.That(first.Jumps, Is.EqualTo(2));
        Assert.That(Jumps(_host, early.Id), Is.EqualTo(2));

        Research(_host, 2 * settings.PointsPerJump);
        var (late, second) = NewcomerSpawner.Spawn(_game, "Late Comer", settings);
        Assert.That(NewcomerSpawner.JumpsFor(NewcomerSpawner.AdvancementScore(_game, _host), settings), Is.EqualTo(4));
        Assert.That(Jumps(_host, late.Id), Is.GreaterThanOrEqualTo(4));
        Assert.That(Jumps(early.Id, late.Id), Is.GreaterThanOrEqualTo(2), "it keeps the distance to every player, each by their own score");
        Assert.That(second.Jumps, Is.EqualTo(Math.Min(Jumps(_host, late.Id), Jumps(early.Id, late.Id))));
    }

    [Test]
    public void The_best_star_is_at_the_distance_and_no_further()
    {
        var settings = new NewcomerSettings();
        Assert.That(_game.Galaxy!.Graph.JumpsBetween(Home(_host), NewcomerSpawner.RankStars(_game, settings)[0], 100), Is.EqualTo(3));
        Research(_host, 2 * settings.PointsPerJump);
        Assert.That(_game.Galaxy!.Graph.JumpsBetween(Home(_host), NewcomerSpawner.RankStars(_game, settings)[0], 100), Is.EqualTo(5));
    }

    [Test]
    public void A_galaxy_too_small_for_the_distance_gives_its_far_end()
    {
        var settings = new NewcomerSettings { MinJumps = 90, MaxJumps = 90 };
        var graph = _game.Galaxy!.Graph;
        int furthest = Enumerable.Range(0, graph.StarCount).Max(s => graph.JumpsBetween(Home(_host), s, 100)!.Value);
        Assert.That(graph.JumpsBetween(Home(_host), NewcomerSpawner.RankStars(_game, settings)[0], 100), Is.EqualTo(furthest));
    }

    [Test]
    public void The_same_game_gives_the_same_start()
    {
        string Start()
        {
            NewGame();
            var site = NewcomerSpawner.FindSite(_game, new NewcomerSettings());
            return site.System.NameDB.DefaultName + " " + site.Body.GetDefaultName();
        }
        Assert.That(Start(), Is.EqualTo(Start()));
    }

    [Test]
    public void A_newcomer_gets_a_system_to_itself()
    {
        var before = _game.Factions.Keys.ToHashSet();
        var (faction, site) = NewcomerSpawner.Spawn(_game, "Late Comer", new NewcomerSettings());
        Assert.That(_game.IsHumanFaction(faction.Id), Is.True);
        Assert.That(Info(faction.Id).KnownSystems, Is.EqualTo(new[] { site.System.ID }), "it knows its own system and no other");
        Assert.That(site.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Select(c => c.FactionOwnerID), Is.EqualTo(new[] { faction.Id }));
        foreach (int other in before.Where(id => id != _game.GameMasterFaction.Id))
            Assert.That(Info(other).KnownSystems, Does.Not.Contain(site.System.ID), "nobody else knows it");

        var loaded = Game.Load(Game.Save(_game));
        Assert.That(loaded.IsHumanFaction(faction.Id), Is.True);
        Assert.That(loaded.Galaxy!.SystemFor(Home(faction.Id))!.ID, Is.EqualTo(site.System.ID));
    }

    [Test]
    public void The_start_is_a_homeworld_on_which_the_people_live_and_grow()
    {
        var species = SpeciesFactory.CreateDB(_game.StartingGameData.Species["species-human"]);
        var (faction, site) = NewcomerSpawner.Spawn(_game, "Late Comer", new NewcomerSettings());
        Assert.That(site.Body.TryGetDataBlob<SystemBodyInfoDB>(out var body) ? body.BodyType : default, Is.EqualTo(BodyType.Terrestrial));
        Assert.That(species.ColonyCost(site.Body), Is.Zero, "it needs no life support, as on Earth");
        Assert.That(site.Body.TryGetDataBlob<MassVolumeDB>(out var size) ? size.SurfaceGravity : 0, Is.EqualTo(9.8).Within(0.01));
        Assert.That(InfrastructureProcessor.GetEfficiency(Info(faction.Id).Colonies[0]), Is.EqualTo(1), "its infrastructure works there");
        Assert.That(ColonyNeeds.HasLocalWater(Info(faction.Id).Colonies[0]), Is.True);
        Assert.That(site.Body.TryGetDataBlob<MineralsDB>(out var ores) ? ores.Minerals.Keys : null, Does.Contain(_game.StartingGameData.Minerals["iron"].ID));

        // On an ordinary planet the stores ran out after 29 days, and by day 70 people were starving.
        long people = Colony(faction.Id).Population.Values.Sum();
        for (int day = 0; day < 70; day++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime.AddDays(1));
            Assert.That(_game.TimePulse.LastFault, Is.Null, () => _game.TimePulse.LastFault!.Report);
        }
        Assert.That(Colony(faction.Id).Population.Values.Sum(), Is.GreaterThanOrEqualTo(people));
    }

    [Test]
    public void A_system_another_player_has_found_is_left_alone()
    {
        var settings = new NewcomerSettings();
        var first = NewcomerSpawner.FindSite(_game, settings).System;
        Info(_host).KnownSystems.Add(first.ID);
        Assert.That(NewcomerSpawner.FindSite(_game, settings).System.ID, Is.Not.EqualTo(first.ID));
    }

    // ---- Through the server ----

    [Test]
    public void The_server_takes_one_in_while_the_clock_runs_and_tells_nobody()
    {
        using var server = new EngineGameServer(_game);
        var seen = new List<GameEventEnvelope>();
        using var sub = server.Subscribe(server.Connect(new ConnectRequest { PlayerName = "t", FactionId = _host }).Session, e => { lock (seen) seen.Add(e); });
        server.AdminSetTimePolicy(_game.TimePolicy with { RealtimeRate = 3600 });

        var (id, refusal) = server.AddNewcomer("  Quiet\nArrivals ");
        Assert.That(id, Is.Not.Null, refusal);
        Assert.That(_game.TimePulse.IsRunning, Is.True);
        var at = _game.TimePulse.GameGlobalDateTime;
        Assert.That(() => _game.TimePulse.GameGlobalDateTime, Is.GreaterThan(at).After(10_000, 20));
        Assert.That(_game.TimePulse.LastFault, Is.Null);
        _game.TimePulse.PauseTime();
        _game.TimePulse.WaitUntilStopped();

        var mine = new List<GameEventEnvelope>();
        using (server.Subscribe(server.Connect(new ConnectRequest { PlayerName = "n", FactionId = id }).Session, mine.Add)) { }
        string home = Info(id!.Value).KnownSystems.Single();
        Assert.That(string.Concat(mine.Select(WireJson.Serialize)), Does.Contain("Quiet Arrivals").And.Contain(home));
        string host;
        lock (seen) host = string.Concat(seen.Select(WireJson.Serialize));
        Assert.That(host, Does.Not.Contain("Quiet Arrivals").And.Not.Contain(home));
    }

    [Test]
    public void The_server_refuses_a_bad_name_a_taken_one_and_one_too_many()
    {
        using var server = new EngineGameServer(_game) { Newcomers = new NewcomerSettings { MaxPlayers = 2 } };
        int factions = _game.Factions.Count;
        foreach (var name in new[] { null, "", " \u200b\n", _game.Factions[_host].GetDefaultName().ToUpperInvariant() })
            Assert.That(server.AddNewcomer(name).FactionId, Is.Null, name);
        Assert.That(_game.Factions, Has.Count.EqualTo(factions));
        Assert.That(server.AddNewcomer("Second").FactionId, Is.Not.Null);
        Assert.That(server.AddNewcomer("Third").Refusal, Does.Contain("full"));
    }
}

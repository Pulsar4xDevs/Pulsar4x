using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>Host-only games and the empires players found when they join (docs/design/host-only-new-empires.md).</summary>
[TestFixture]
[NonParallelizable]
public class NewEmpireTests
{
    Game _game = null!;
    EngineGameServer _server = null!;
    int _first;

    [SetUp]
    public void NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTechMultiplayer3", 12345);
        (_game, _first) = (created.Game, created.Faction.Id);
        _game.Settings.EnforceSingleThread = true;
        _server = new EngineGameServer(_game) { HostFactionId = _first };
    }

    [TearDown]
    public void Done() => _server.Dispose();

    FactionInfoDB Info(int faction) => _game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException();

    void Open(NewEmpirePolicy? policy = null)
        => Assert.That(_server.SetNewEmpirePolicy(policy ?? new NewEmpirePolicy { Enabled = true }), Is.Null);

    int Found(string name, string? premade = null)
    {
        var (id, refusal, _) = _server.StartNewEmpireAsync(new NewEmpireRequest(name, PremadeSystemId: premade)).GetAwaiter().GetResult();
        Assert.That(id, Is.Not.Null, refusal);
        return id!.Value;
    }

    string Home(int faction) => Info(faction).KnownSystems.Single();

    [Test]
    public void A_host_only_game_has_no_host_faction_and_keeps_that_through_a_save()
    {
        Open(new NewEmpirePolicy { HostOnly = true });
        Assert.That(_game.EffectiveHostFactionId, Is.EqualTo(-1));
        Assert.That(_server.GetAdminStatus(null).Slots.Any(s => s.IsHostFaction), Is.False);

        // The first scenario faction is now an ordinary seat: its player may not start the clock.
        var session = _server.Connect(new ConnectRequest { PlayerName = "p", FactionId = _first }).Session;
        _server.SetTimeControl(session, new TimeControlRequest(TimeControlAction.Start));
        Assert.That(_game.TimePulse.IsRunning, Is.False);

        var loaded = Game.Load(Game.Save(_game));
        Assert.That(loaded.NewEmpires.HostOnly, Is.True);
        Assert.That(loaded.EffectiveHostFactionId, Is.EqualTo(-1));
    }

    [Test]
    public void The_host_of_a_host_only_game_may_watch_without_a_vote()
    {
        _game.SmConsentPolicy = SmConsentPolicy.Everyone();
        Open(new NewEmpirePolicy { HostOnly = true });
        _server.Connect(new ConnectRequest { PlayerName = "p", FactionId = _first });
        Assert.That(_server.AdminRequestSm(SmActionKind.Observe).Outcome, Is.EqualTo(SmAccessOutcome.Approved));
    }

    [Test]
    public void A_new_empire_gets_the_same_start_as_the_scenarios_own_players()
    {
        Open();
        int other = _game.AdditionalHumanFactionIds.Min();
        int mine = Found("Late Starters");
        Assert.That(_game.IsHumanFaction(mine), Is.True);

        int Ships(int f) => _game.Systems.Sum(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count(e => e.FactionOwnerID == f));
        int People(int f) => _game.Systems.Sum(s => s.GetAllEntitiesWithDataBlob<CommanderDB>().Count(e => e.FactionOwnerID == f));
        bool Bonus(int f) => _game.Systems.Any(s => s.GetAllEntitiesWithDataBlob<BonusesDB>()
            .Any(e => e.FactionOwnerID == f && e.TryGetDataBlob<BonusesDB>(out var b) && b.Bonuses.Any(x => x.Category == BonusCategory.ResearchPoints)));
        long Population(int f) => Info(f).Colonies[0].TryGetDataBlob<ColonyInfoDB>(out var c) ? c.Population.Values.Sum() : -1;
        int Installations(int f) => Info(f).Colonies[0].TryGetDataBlob<ComponentInstancesDB>(out var c) ? c.DesignsAndComponentCount.Values.Sum() : -1;
        int Tech(int f) => Info(f).Data.Techs.Values.Sum(t => t.Level);

        Assert.That(Info(mine).Money.GetCurrentFunds(), Is.EqualTo(Info(other).Money.GetCurrentFunds()));
        Assert.That(Ships(mine), Is.EqualTo(Ships(other)));
        Assert.That(People(mine), Is.EqualTo(People(other)));
        Assert.That(Bonus(mine), Is.EqualTo(Bonus(other)), "the starting scientist's research bonus too");
        Assert.That(Population(mine), Is.EqualTo(Population(other)));
        Assert.That(Installations(mine), Is.EqualTo(Installations(other)));
        Assert.That(Tech(mine), Is.EqualTo(Tech(other)));
    }

    [Test]
    public void Fresh_starts_in_a_system_nobody_holds()
    {
        Open();
        var before = _game.Factions.Keys.ToList();
        int mine = Found("Far Away");
        var system = _game.Systems.Single(s => s.ID == Home(mine));
        Assert.That(system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Select(c => c.FactionOwnerID), Is.EqualTo(new[] { mine }));
        foreach (int f in before.Where(f => f != _game.GameMasterFaction.Id))
            Assert.That(Info(f).KnownSystems, Does.Not.Contain(system.ID));
    }

    [Test]
    public void Premades_are_set_aside_at_the_start_and_then_fresh_when_they_run_out()
    {
        Open(new NewEmpirePolicy { Enabled = true, Spawn = NewEmpireSpawn.Premades, Premades = 2 });
        Assert.That(NewcomerSpawner.ReservePremades(_game, _server.Newcomers, 2), Is.EqualTo(2));
        var premades = _game.PremadeStarts.Select(p => p.SystemId).ToList();
        Assert.That(_server.GetNewEmpireOffer().Premades.Select(p => p.SystemId), Is.EqualTo(premades));
        Assert.That(NewcomerSpawner.FindSite(_game, _server.Newcomers).System.ID, Is.Not.AnyOf(premades.ToArray()), "a fresh search leaves them alone");

        Assert.That(Home(Found("Picks Second", premade: premades[1])), Is.EqualTo(premades[1]), "the player may pick one");
        Assert.That(Home(Found("Takes First")), Is.EqualTo(premades[0]));
        Assert.That(_game.PremadeStarts, Is.Empty);
        Assert.That(Home(Found("Comes Late")), Is.Not.AnyOf(premades.ToArray()), "none left: a fresh start");

        var loaded = Game.Load(Game.Save(_game));
        Assert.That(loaded.NewEmpires.Spawn, Is.EqualTo(NewEmpireSpawn.Premades));
    }

    [Test]
    public void Premades_are_saved_with_the_game()
    {
        NewcomerSpawner.ReservePremades(_game, _server.Newcomers, 1);
        var loaded = Game.Load(Game.Save(_game));
        Assert.That(loaded.PremadeStarts, Is.EqualTo(_game.PremadeStarts));
        Assert.That(loaded.PremadesSetAside, Is.True);
    }

    [Test]
    public void The_host_places_a_request_in_a_system_it_was_offered()
    {
        Open(new NewEmpirePolicy { Enabled = true, Spawn = NewEmpireSpawn.Host });
        _server.HostConsoleOnline = () => true;
        var waiting = Task.Run(() => _server.StartNewEmpireAsync(new NewEmpireRequest("Placed By Hand", PlayerName: "Ana")));
        Assert.That(() => _server.PendingNewEmpires, Has.Count.EqualTo(1).After(30_000, 20));
        var pending = _server.PendingNewEmpires[0];
        Assert.That(pending.Name, Is.EqualTo("Placed By Hand"));
        Assert.That(pending.Choices, Has.Count.GreaterThan(1));
        Assert.That(_server.AdminPlaceNewEmpire(pending.Id, "no-such-system"), Is.Not.Null);
        string chosen = pending.Choices[^1].SystemId;
        Assert.That(_server.AdminPlaceNewEmpire(pending.Id, chosen), Is.Null);
        var (id, refusal, _) = waiting.GetAwaiter().GetResult();
        Assert.That(id, Is.Not.Null, refusal);
        Assert.That(Home(id!.Value), Is.EqualTo(chosen));
        Assert.That(_server.PendingNewEmpires, Is.Empty);
    }

    [Test]
    public async Task The_host_console_sees_the_request_and_places_it_over_the_admin_channel()
    {
        Open(new NewEmpirePolicy { Enabled = true, Spawn = NewEmpireSpawn.Host });
        using var admin = new AdminControlHost(_server);
        admin.Start();
        _server.HostConsoleOnline = () => admin.ConsoleConnected;
        using var console = await AdminChannelClient.ConnectAsync(admin.Port, admin.Token);
        Assert.That(() => admin.ConsoleConnected, Is.True.After(5_000, 20));

        var waiting = Task.Run(() => _server.StartNewEmpireAsync(new NewEmpireRequest("Over The Wire")));
        AdminStatus? status = null;
        for (int i = 0; i < 600 && status?.PendingEmpires is not { Count: > 0 }; i++)
        {
            status = await console.GetStatusAsync();
            if (status?.PendingEmpires is not { Count: > 0 }) await Task.Delay(50);
        }
        Assert.That(status!.NewEmpires!.Spawn, Is.EqualTo(NewEmpireSpawn.Host));
        var pending = status.PendingEmpires!.Single();
        Assert.That((await console.PlaceNewEmpireAsync(pending.Id, pending.Choices[1].SystemId))!.Success, Is.True);
        var (id, refusal, _) = await waiting;
        Assert.That(id, Is.Not.Null, refusal);
        Assert.That(Home(id!.Value), Is.EqualTo(pending.Choices[1].SystemId));
    }

    [Test]
    public void With_no_host_console_or_no_answer_in_time_the_game_chooses()
    {
        Open(new NewEmpirePolicy { Enabled = true, Spawn = NewEmpireSpawn.Host, HostTimeoutSeconds = 10 });
        Assert.That(Found("Nobody Home"), Is.GreaterThan(0), "no console: fresh at once");

        var time = new ManualTime();
        _server.Clock = time;
        _server.HostConsoleOnline = () => true;
        var waiting = Task.Run(() => _server.StartNewEmpireAsync(new NewEmpireRequest("Asked Too Late")));
        Assert.That(() => _server.PendingNewEmpires, Has.Count.EqualTo(1).After(30_000, 20));
        var offered = _server.PendingNewEmpires[0].Choices.Select(c => c.SystemId).ToList();
        time.Advance(TimeSpan.FromSeconds(11));
        var (id, refusal, _) = waiting.GetAwaiter().GetResult();
        Assert.That(id, Is.Not.Null, refusal);
        Assert.That(Home(id!.Value), Is.EqualTo(offered[0]), "the game's own first choice");
        Assert.That(_server.PendingNewEmpires, Is.Empty);
    }

    [Test]
    public void Without_mid_game_starts_a_new_empire_is_refused_once_the_clock_has_run()
    {
        Open();
        Assert.That(_server.GetNewEmpireOffer().Allowed, Is.True);
        Found("Early Enough");
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime.AddHours(1));
        Assert.That(_server.GetNewEmpireOffer().Allowed, Is.False);
        var (id, refusal, _) = _server.StartNewEmpireAsync(new NewEmpireRequest("Too Late")).GetAwaiter().GetResult();
        Assert.That(id, Is.Null);
        Assert.That(refusal, Does.Contain("before the game's clock"));

        Open(new NewEmpirePolicy { Enabled = true, AllowMidGame = true });
        Found("Mid Game Is Fine");
    }

    [Test]
    public void A_bad_request_is_refused_and_founds_nothing()
    {
        var (closed, why, _) = _server.StartNewEmpireAsync(new NewEmpireRequest("Not Open")).GetAwaiter().GetResult();
        Assert.That(closed, Is.Null);
        Assert.That(why, Does.Contain("does not take"));

        Open();
        int factions = _game.Factions.Count;
        foreach (var request in new[]
        {
            new NewEmpireRequest(""), new NewEmpireRequest(" ​ "), new NewEmpireRequest(new string('x', 40)),
            new NewEmpireRequest(_game.Factions[_first].GetDefaultName()!.ToUpperInvariant()),
            new NewEmpireRequest("Odd Species", SpeciesId: "species-nobody"), new NewEmpireRequest("Not Playable", SpeciesId: "species-xenos"),
            new NewEmpireRequest("Bad Tag", Abbreviation: "TOO-LONG-TAG"),
        })
            Assert.That(_server.StartNewEmpireAsync(request).GetAwaiter().GetResult().FactionId, Is.Null, request.ToString());
        Assert.That(_game.Factions, Has.Count.EqualTo(factions));
        Assert.That(_server.GetNewEmpireOffer().Species.Select(s => s.Id), Is.EqualTo(new[] { "species-human" }));
    }
}

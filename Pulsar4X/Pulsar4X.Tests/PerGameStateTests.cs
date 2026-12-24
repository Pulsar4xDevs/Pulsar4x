using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog 36, per-game engine state (docs/plans/per-game-state.md): the event bus, the message bus and both id
/// counters belong to each <see cref="Game"/>. Two games built and run in one process, interleaved, and a third loaded
/// from a save, never hear each other's events, never clear each other's subscribers and never take each other's ids.
/// </summary>
[TestFixture]
public class PerGameStateTests
{
    [Test]
    public void TwoGames_Interleaved_HearOnlyTheirOwnEvents_AndALoadDoesNotClearEither()
    {
        var a = BuildEarth();
        RunDays(a, 1);
        var b = BuildEarth();
        RunDays(b, 1);
        RunDays(a, 1);
        Assert.That(a.LocalHumanFactionId, Is.EqualTo(b.LocalHumanFactionId),
            "with a counter each, both games hand out the same ids, so an event for 'the player' fits either game");

        Publish(a, "to A");
        Publish(b, "to B");
        Assert.That(Messages(PlayerLog(a)), Does.Contain("to A").And.Not.Contain("to B"));
        Assert.That(Messages(PlayerLog(b)), Does.Contain("to B").And.Not.Contain("to A"));
        Assert.That(Messages(MasterLog(a)), Does.Contain("to A").And.Not.Contain("to B"), "the SM log too");
        Assert.That(Messages(MasterLog(b)), Does.Contain("to B").And.Not.Contain("to A"));

        Assert.That(ResearchListeners(a), Is.EqualTo(new[] { a }), "A's research processor listens on A's bus only");
        Assert.That(ResearchListeners(b), Is.EqualTo(new[] { b }));

        // A third game loaded from B's save rebuilds its own subscriptions and leaves A's and B's alone.
        var c = Game.Load(Game.Save(b));
        RunDays(c, 1);
        RunDays(a, 1);
        Publish(a, "to A after C");
        Publish(b, "to B after C");
        Publish(c, "to C");
        Assert.That(Messages(PlayerLog(a)), Does.Contain("to A after C").And.Not.Contain("to C").And.Not.Contain("to B after C"));
        Assert.That(Messages(MasterLog(a)), Does.Contain("to A after C"));
        Assert.That(Messages(PlayerLog(b)), Does.Contain("to B after C").And.Not.Contain("to C"));
        Assert.That(Messages(PlayerLog(c)), Does.Contain("to C").And.Not.Contain("to A after C").And.Not.Contain("to B after C"));
        Assert.That(ResearchListeners(a), Is.EqualTo(new[] { a }), "loading C cleared none of A's subscribers");
        Assert.That(ResearchListeners(c), Is.EqualTo(new[] { c }));
    }

    [Test]
    public void TwoServedGames_EachServerStreamsOnlyItsOwnGamesLog()
    {
        var a = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
        var b = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
        using var serverA = new EngineGameServer(a);
        using var serverB = new EngineGameServer(b);
        var sessionA = serverA.Connect(new ConnectRequest { PlayerName = "A" }).Session;
        var sessionB = serverB.Connect(new ConnectRequest { PlayerName = "B" }).Session;
        Assert.That(sessionA.FactionId, Is.EqualTo(sessionB.FactionId), "the same faction id in both games");

        var receivedA = new List<GameEventEnvelope>();
        var receivedB = new List<GameEventEnvelope>();
        using var subA = serverA.Subscribe(sessionA, receivedA.Add);
        using var subB = serverB.Subscribe(sessionB, receivedB.Add);
        receivedA.Clear();
        receivedB.Clear();

        a.Events.Publish(Event.Create(EventType.ResearchCompleted, a.TimePulse.GameGlobalDateTime, "A's news", sessionA.FactionId));
        Assert.That(LogMessages(receivedA), Is.EqualTo(new[] { "A's news" }));
        Assert.That(LogMessages(receivedB), Is.Empty, "B's server does not hear A's game");

        // A game built while both are served (the start score) touches neither.
        BuildEarth();
        b.Events.Publish(Event.Create(EventType.ResearchCompleted, b.TimePulse.GameGlobalDateTime, "B's news", sessionB.FactionId));
        Assert.That(LogMessages(receivedB), Is.EqualTo(new[] { "B's news" }));
        Assert.That(LogMessages(receivedA), Is.EqualTo(new[] { "A's news" }));
    }

    [Test]
    public void EntityAndCargoIds_ComeFromEachGamesOwnCounters()
    {
        var a = BuildEarth();
        int aEntities = a.NextEntityID;
        int aCargo = a.EntityIDCounter;

        var b = BuildEarth();
        Assert.That(a.NextEntityID, Is.EqualTo(aEntities), "building B took none of A's entity ids");
        Assert.That(a.EntityIDCounter, Is.EqualTo(aCargo), "nor A's cargo ids");
        Assert.That(b.NextEntityID, Is.EqualTo(aEntities), "the same build takes the same ids from its own counter");
        Assert.That(b.EntityIDCounter, Is.EqualTo(aCargo));

        // Interleaved: each game's scope draws from that game only.
        int bEntities = b.NextEntityID;
        int bCargo = b.EntityIDCounter;
        int fromA, fromB, cargoA, cargoB;
        using (a.EnterScope())
        {
            fromA = Entity.Create().Id;
            cargoA = Game.GetEntityID();
        }
        using (b.EnterScope())
        {
            fromB = Entity.Create().Id;
            cargoB = Game.GetEntityID();
        }
        Assert.That(fromA, Is.EqualTo(aEntities));
        Assert.That(fromB, Is.EqualTo(bEntities));
        Assert.That(cargoA, Is.EqualTo(aCargo));
        Assert.That(cargoB, Is.EqualTo(bCargo));
        Assert.That(a.NextEntityID, Is.EqualTo(aEntities + 1));
        Assert.That(b.NextEntityID, Is.EqualTo(bEntities + 1));
        Assert.That(a.EntityIDCounter, Is.EqualTo(aCargo + 1));
        Assert.That(b.EntityIDCounter, Is.EqualTo(bCargo + 1));

        // An entity made outside any scope takes its id from the game it is added to.
        var loose = Entity.Create();
        a.GlobalManager.AddEntity(loose);
        Assert.That(loose.Id, Is.EqualTo(aEntities + 1));
        Assert.That(b.NextEntityID, Is.EqualTo(bEntities + 1), "B was the last game made here, and still gave nothing");

        // Running both on threads takes ids from each game's own per-system blocks.
        RunDays(a, 2, threaded: true);
        RunDays(b, 2, threaded: true);
        var aIds = AllIds(a);
        var bIds = AllIds(b);
        Assert.That(aIds.Intersect(bIds), Is.Not.Empty, "the games share id values, so they do not share a counter");
    }

    [Test]
    public void SaveAndLoad_RestoresAGamesOwnCounters_AndTouchesNoOther()
    {
        var a = BuildEarth();
        RunDays(a, 1);
        string json = Game.Save(a);
        int aEntities = a.NextEntityID;
        int aCargo = a.EntityIDCounter;

        var b = BuildEarth();
        using (b.EnterScope())
        {
            for (int i = 0; i < 5; i++)
            {
                _ = Entity.Create().Id;
                Game.GetEntityID();
            }
        }
        int bEntities = b.NextEntityID;
        int bCargo = b.EntityIDCounter;

        var c = Game.Load(json);
        Assert.That(c.NextEntityID, Is.EqualTo(aEntities), "the load restores A's saved entity counter");
        Assert.That(c.EntityIDCounter, Is.EqualTo(aCargo), "and A's saved cargo counter");
        Assert.That(a.NextEntityID, Is.EqualTo(aEntities), "A keeps its own");
        Assert.That(a.EntityIDCounter, Is.EqualTo(aCargo));
        Assert.That(b.NextEntityID, Is.EqualTo(bEntities), "B keeps its own");
        Assert.That(b.EntityIDCounter, Is.EqualTo(bCargo));

        using (a.EnterScope())
            Assert.That(Entity.Create().Id, Is.EqualTo(aEntities));
        using (c.EnterScope())
            Assert.That(Entity.Create().Id, Is.EqualTo(aEntities), "C goes on from the saved value, A's draw did not move it");
    }

    [Test]
    public void TheStartScore_OnAnotherThread_LeavesTheLiveGameAlone()
    {
        // The client's "start score while a game is loaded": a whole new game built and run on a worker thread.
        var live = BuildEarth();
        RunDays(live, 1);
        int entities = live.NextEntityID;
        int cargo = live.EntityIDCounter;
        int playerEvents = PlayerLog(live).GetEvents().Count;

        var mods = GameSetup.FindModsIn("Data");
        var all = mods.Select(m => m.Path).ToList();
        var scored = Task.Run(() =>
        {
            var store = GameSetup.LoadModStore(mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path), all, "Pulsar4x.Scenario.WarpTechStart");
            var created = GameSetup.Create(store, GameSetup.OptionsFromDefaultStart(store, 12345))!;
            RunDays(created.Game, 2);
            return created.Game;
        }).GetAwaiter().GetResult();

        Assert.That(scored.NextEntityID, Is.GreaterThan(0));
        Assert.That(live.NextEntityID, Is.EqualTo(entities), "no entity ids taken from the live game");
        Assert.That(live.EntityIDCounter, Is.EqualTo(cargo), "no cargo ids taken from the live game");
        Assert.That(PlayerLog(live).GetEvents().Count, Is.EqualTo(playerEvents), "none of the scored game's events reached the live log");
        Assert.That(ResearchListeners(live), Is.EqualTo(new[] { live }), "the live game's subscribers are still there");

        Publish(live, "still live");
        Assert.That(Messages(PlayerLog(live)), Does.Contain("still live"));
        RunDays(live, 1);
    }

    // ---- helpers ----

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
        return game;
    }

    static void RunDays(Game game, int days, bool threaded = false)
    {
        game.Settings.EnforceSingleThread = true;
        game.Settings.EnableMultiThreading = threaded;
        var target = game.TimePulse.GameGlobalDateTime.AddDays(days);
        for (int step = 0; step < 50 * days && game.TimePulse.GameGlobalDateTime < target; step++)
        {
            game.TimePulse.TimeStep(target);
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }
    }

    static void Publish(Game game, string message) =>
        game.Events.Publish(Event.Create(EventType.ResearchCompleted, game.TimePulse.GameGlobalDateTime, message, game.LocalHumanFactionId));

    static IEventLog PlayerLog(Game game) => (game.Factions[game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).EventLog;

    static IEventLog MasterLog(Game game) => (game.GameMasterFaction.TryGetDataBlob<FactionInfoDB>(out var gameMasterFactionFactionInfoDB) ? gameMasterFactionFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).EventLog;

    static List<string> Messages(IEventLog log) => log.GetEvents().Select(e => e.Message).ToList();

    static List<string> LogMessages(IEnumerable<GameEventEnvelope> received) =>
        received.Where(e => e.Type == GameEventType.LogEvent).SelectMany(e => e.Log ?? Array.Empty<LogEvent>()).Select(l => l.Message).ToList();

    /// <summary>The games whose research processors listen for a queue change on <paramref name="game"/>'s bus.</summary>
    static List<Game> ResearchListeners(Game game)
    {
        var map = (Dictionary<EventType, Action<Event>>)typeof(EventManager)
            .GetField("_subscribers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(game.Events)!;
        var gameField = typeof(ResearchProcessor).GetField("_game", BindingFlags.NonPublic | BindingFlags.Instance)!;
        if (!map.TryGetValue(EventType.TechnologyQueued, out var listeners) || listeners == null)
            return new List<Game>();
        return listeners.GetInvocationList()
            .Where(d => d.Target is ResearchProcessor)
            .Select(d => (Game)gameField.GetValue(d.Target)!)
            .ToList();
    }

    static HashSet<int> AllIds(Game game)
    {
        var ids = new HashSet<int>();
        foreach (var manager in game.GlobalManagerDictionary.Values)
            foreach (var entity in manager.GetFilteredEntities(EntityFilter.Friendly, game.GameMasterFaction.Id))
                ids.Add(entity.Id);
        return ids;
    }
}

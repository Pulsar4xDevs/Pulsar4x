using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Comms;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.GroundCombat;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The engine's "is this a human player or an NPC" checks go through <see cref="Game.IsHumanFaction"/>, so a second human
/// faction in a multiplayer game gets the player's rules and is not run as an NPC, while a real NPC still is.
/// </summary>
[TestFixture]
[NonParallelizable]
public class HumanFactionChecksTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;
    Entity _second = null!;
    Entity _npc = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;

        // The second human takes over the Americas Compact; the Sino-Pacific Coalition stays an NPC.
        _second = _game.Factions[Colonies().Single(c => Name(c) == "Americas Compact").FactionOwnerID];
        _npc = _game.Factions[Colonies().Single(c => Name(c) == "Sino-Pacific Coalition").FactionOwnerID];
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    List<Entity> ColoniesOf(Entity faction) => Colonies().Where(c => c.FactionOwnerID == faction.Id).ToList();
    Entity Colony(Entity faction) => ColoniesOf(faction).First();

    /// <summary><see cref="MarketSeat.ManagesMarket"/> on the faction's first colony with its market head unseated for the check.</summary>
    bool ManagesMarketWithoutAHead(Entity faction)
    {
        var colony = Colony(faction);
        colony.TryGetDataBlob<MarketSeatDB>(out var seat);
        int head = seat?.HeadId ?? MarketSeatDB.Empty;
        if (seat != null)
            seat.HeadId = MarketSeatDB.Empty;
        try
        {
            Assert.That(MarketSeat.HasHead(colony), Is.False);
            return MarketSeat.ManagesMarket(colony);
        }
        finally
        {
            if (seat != null)
                seat.HeadId = head;
        }
    }
    static string Name(Entity e) => e.TryGetDataBlob<NameDB>(out var name) ? name.DefaultName : "";
    static FactionInfoDB Info(Entity faction) => faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    /// <summary>Runs <paramref name="body"/> with a second human playing the Americas Compact.</summary>
    void WithSecondHuman(Action body)
    {
        _game.AdditionalHumanFactionIds.Add(_second.Id);
        try
        {
            body();
        }
        finally
        {
            _game.AdditionalHumanFactionIds.Remove(_second.Id);
        }
    }

    /// <summary>Runs <paramref name="body"/> as a game with no local human faction recorded (headless, a server).</summary>
    void WithoutLocalHuman(Action body)
    {
        int local = _game.LocalHumanFactionId;
        _game.LocalHumanFactionId = -1;
        try
        {
            body();
        }
        finally
        {
            _game.LocalHumanFactionId = local;
        }
    }

    /// <summary>Whether each of the switched checks sees <paramref name="faction"/> as a human player's (true) or an NPC's (false).</summary>
    Dictionary<string, bool> HumanBy(Entity faction)
    {
        var colony = Colony(faction);
        var info = Info(faction);
        var scrap = info.Data.CargoGoods.GetAny(ScrapRecycling.ScrapId) ?? info.Data.LockedCargoGoods.GetAny(ScrapRecycling.ScrapId);
        Assert.That(ScrapRecycling.IsAssayed(scrap), "scrap is an assayed blend");
        int stranger = faction == _player ? _npc.Id : _player.Id;
        var checks = new Dictionary<string, bool>
        {
            ["IsHumanFaction"] = _game.IsHumanFaction(faction.Id),
            ["NpcGeoPlan.IsNpc"] = !NpcGeoPlan.IsNpc(_game, faction.Id, out _),
            ["NpcGroundCombatAi.IsNpcGroundFaction"] = !NpcGroundCombatAi.IsNpcGroundFaction(_game, faction),
            ["FactionAi.DefaultProfile"] = FactionAi.DefaultProfile(_game, faction) == null,
            ["FactionElimination.IsExempt"] = FactionElimination.IsExempt(_game, faction, info),
            ["ShipCrew.CrewsFromPopulation"] = !ShipCrew.CrewsFromPopulation(colony),
            ["ScrapRecycling.OverAssay"] = !ScrapRecycling.OverAssay(_game, info, faction.Id, scrap!, null, 1_000_000_000m),
            ["StanceReaction.OnStanceChanged"] = !QueuesHostileReaction(faction),
        };
        // Anyone may hire from a friend's dismissals, so the pool tells a human from an NPC only toward a stranger.
        if (!Workforce.FriendlyBothWays(_game, faction.Id, stranger))
            checks["FreeAgentPool.CanHire"] = FreeAgentPool.CanHire(_game, faction.Id, stranger);
        // A seated market head runs any market, so the seat tells a human from an NPC only on a colony without one.
        checks["MarketSeat.ManagesMarket"] = !ManagesMarketWithoutAHead(faction);
        return checks;
    }

    /// <summary>True when the faction queues a reaction to the player turning Hostile toward it (only an NPC does). Leaves it as it was.</summary>
    bool QueuesHostileReaction(Entity faction)
    {
        var info = Info(faction);
        int caller = faction == _player ? _npc.Id : _player.Id;
        bool before = info.PendingHostileReactions?.ContainsKey(caller) == true;
        Assume.That(before, Is.False);
        StanceReaction.OnStanceChanged(_game, caller, faction.Id, FactionStance.Hostile);
        bool queued = info.PendingHostileReactions?.ContainsKey(caller) == true;
        info.PendingHostileReactions?.Remove(caller);
        return queued;
    }

    static void AllSay(Dictionary<string, bool> checks, bool human, string who)
    {
        Assert.Multiple(() =>
        {
            foreach (var (check, value) in checks)
                Assert.That(value, Is.EqualTo(human), $"{check} on {who}");
        });
    }

    [Test]
    public void SinglePlayer_ThePlayerIsHuman_AndTheBlocsAreNpcs()
    {
        Assert.That(_game.HasHumanFaction, Is.True);
        AllSay(HumanBy(_player), true, "the player");
        AllSay(HumanBy(_second), false, "the Americas Compact");
        AllSay(HumanBy(_npc), false, "the other bloc");
        Assert.That(FactionSpending.PaysWages(_game, _player.Id), Is.True);
        Assert.That(FactionSpending.PaysWages(_game, _npc.Id), Is.True, "a self-run NPC economy pays wages while there is a human");
    }

    [Test]
    public void Multiplayer_BothHumansGetThePlayersRules_AndTheNpcIsStillAnNpc()
    {
        WithSecondHuman(() =>
        {
            AllSay(HumanBy(_player), true, "the local player");
            AllSay(HumanBy(_second), true, "the second human");
            AllSay(HumanBy(_npc), false, "the NPC bloc");
            Assert.That(FactionSpending.PaysWages(_game, _second.Id), Is.True);
        });
    }

    [Test]
    public void AnNpcThatAHumanTakesOver_HasItsBrainStopped_UntilTheHumanIsGone()
    {
        var now = _game.TimePulse.GameGlobalDateTime;
        var brain = FactionAi.Attach(_game, _second, FactionAiProfileKind.BureaucraticBloc);
        brain.NextPass = now;
        bool enabled = _game.Settings.FactionAiEnabled;
        _game.Settings.FactionAiEnabled = true;
        try
        {
            WithSecondHuman(() =>
            {
                Assert.That(FactionAi.HasBrain(_game, _second.Id), Is.False);
                FactionAi.Tick(_game, now);
                Assert.That(brain.Passes, Is.Zero, "a human's faction gets no orders from the computer");
            });
            Assert.That(FactionAi.HasBrain(_game, _second.Id), Is.True);
            FactionAi.Tick(_game, now);
            Assert.That(brain.Passes, Is.EqualTo(1));
        }
        finally
        {
            _game.Settings.FactionAiEnabled = enabled;
            _second.RemoveDataBlob<FactionAiDB>();
        }
    }

    [Test]
    public void Multiplayer_CaptainsOfEveryHumanReport_NpcCaptainsDoNot()
    {
        var ships = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).ToList();
        var playerShip = ships.First(s => s.FactionOwnerID == _player.Id);
        var secondShip = ships.FirstOrDefault(s => s.FactionOwnerID == _second.Id);
        var npcShip = ships.First(s => !_game.IsHumanFaction(s.FactionOwnerID) && s.FactionOwnerID != _second.Id
                                       && s.FactionOwnerID != _game.GameMasterFaction.Id);
        Assert.That(CaptainReports.Reports(playerShip), Is.True);
        Assert.That(CaptainReports.Reports(npcShip), Is.False);
        if (secondShip != null)
            Assert.That(CaptainReports.Reports(secondShip), Is.False, "before it has a human");
        WithSecondHuman(() =>
        {
            Assert.That(CaptainReports.Reports(playerShip), Is.True);
            Assert.That(CaptainReports.Reports(npcShip), Is.False);
            if (secondShip != null)
                Assert.That(CaptainReports.Reports(secondShip), Is.True);
        });
    }

    [Test]
    public void NoHumanFaction_KeepsThePlayerOnlyRulesOff_AndAHumanPlayerWithoutTheLocalIdTurnsThemOn()
    {
        WithoutLocalHuman(() =>
        {
            Assert.That(_game.HasHumanFaction, Is.False);
            Assert.That(_game.IsHumanFaction(_player.Id), Is.False);
            Assert.That(FactionSpending.PaysWages(_game, _npc.Id), Is.False, "no NPC wages without a human");
            Assert.That(ShipCrew.CrewsFromPopulation(Colony(_npc)), Is.False, "everyone crews from the trained pool without a human");
            Assert.That(ManagesMarketWithoutAHead(_player), Is.True, "every market runs itself without a human");

            WithSecondHuman(() =>
            {
                Assert.That(_game.HasHumanFaction, Is.True);
                Assert.That(FactionSpending.PaysWages(_game, _second.Id), Is.True);
                Assert.That(FactionSpending.PaysWages(_game, _npc.Id), Is.True);
                Assert.That(ShipCrew.CrewsFromPopulation(Colony(_npc)), Is.True);
                Assert.That(ShipCrew.CrewsFromPopulation(Colony(_second)), Is.False);
                Assert.That(ManagesMarketWithoutAHead(_second), Is.False);
                Assert.That(ManagesMarketWithoutAHead(_player), Is.True, "with no local id and no player of its own, the old player faction is an NPC");
            });
        });
    }

    [Test]
    public void TheSpaceMasterIsNeverAHumanFaction_EvenWhenListed()
    {
        WithSecondHuman(() =>
        {
            Assert.That(_game.IsHumanFaction(_game.GameMasterFaction.Id), Is.False);
            Assert.That(FactionAi.DefaultProfile(_game, _game.GameMasterFaction), Is.Null);
        });
        _game.AdditionalHumanFactionIds.Add(_game.GameMasterFaction.Id);
        try
        {
            WithoutLocalHuman(() => Assert.That(_game.HasHumanFaction, Is.False, "the game master faction is not a human faction"));
        }
        finally
        {
            _game.AdditionalHumanFactionIds.Remove(_game.GameMasterFaction.Id);
        }
    }
}

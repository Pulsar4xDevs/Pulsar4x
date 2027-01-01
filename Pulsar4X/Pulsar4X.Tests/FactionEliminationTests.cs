using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.GroundCombat;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

[TestFixture]
[NonParallelizable]
public class FactionEliminationTests
{
    static (Game Game, Entity Player, Entity Npc, Entity Colony) StartHostileNeighbour()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.HostileNeighbour", NewGameRequests.DefaultMasterSeed);
        created.Game.Settings.EnforceSingleThread = true;
        var rival = created.Game.Factions.Values.Single(f => f.GetDefaultName() == "Red Coast Combine");
        var camp = created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Single(c => c.FactionOwnerID == rival.Id);
        return (created.Game, created.Faction, rival, camp);
    }

    [Test]
    public void CapturingLastColony_MakesNpcDormant_UprisingRevives_SettlingRemoves()
    {
        var (game, player, npc, colony) = StartHostileNeighbour();
        using var scope = game.EnterScope();
        var now = game.TimePulse.GameGlobalDateTime;
        var npcInfo = npc.Need<FactionInfoDB>();
        var playerInfo = player.Need<FactionInfoDB>();

        // Share a species between NPC and player to verify shared species survives elimination.
        var sharedSpecies = npcInfo.Species.First();
        if (!playerInfo.Species.Contains(sharedSpecies))
            playerInfo.Species.Add(sharedSpecies);

        FactionAi.Attach(game, npc, FactionAiProfileKind.ColonyEconomy);

        // 1. Capture last colony -> NPC becomes dormant while occupation is active.
        ColonyCapture.Take(colony, player.Id, now);
        Assert.That(game.Factions.ContainsKey(npc.Id), Is.True, "kept while colony is under occupation");
        Assert.That(npcInfo.IsDormant, Is.True, "marked dormant");
        Assert.That(colony.HasDataBlob<ColonyOccupationDB>(), Is.True);

        // Dormant faction is hidden from player's active stance list, and AI does not run passes.
        var projector = new GameProjector(game);
        Assert.That(projector.ProjectStances(player.Id).Any(r => r.FactionId == npc.Id), Is.False, "hidden from active stance list");
        var aiDb = npc.Need<FactionAiDB>();
        int passesBefore = aiDb.Passes;
        aiDb.NextPass = now;
        FactionAi.Tick(game, now.AddDays(1));
        Assert.That(aiDb.Passes, Is.EqualTo(passesBefore), "AI does not tick while dormant");

        // 2. Uprising while dormant brings the faction back!
        var occ = colony.Need<ColonyOccupationDB>();
        occ.Control = 0;
        ColonyOccupations.Goes(colony, occ.NextEvent);
        Assert.That(colony.FactionOwnerID, Is.EqualTo(npc.Id), "uprising returned colony");
        Assert.That(npcInfo.IsDormant, Is.False, "revived from dormancy");
        Assert.That(projector.ProjectStances(player.Id).Any(r => r.FactionId == npc.Id), Is.True, "back in active stance list");

        // 3. Re-capture and settle -> NPC is removed, stances/grants cleaned, shared species kept, log event emitted.
        var fallenEvents = new List<Event>();
        game.Events.Subscribe(EventType.FactionFallen, e => fallenEvents.Add(e));

        ColonyCapture.Take(colony, player.Id, now.AddDays(2));
        Assert.That(npcInfo.IsDormant, Is.True);
        var occ2 = colony.Need<ColonyOccupationDB>();
        occ2.Control = 200; // stays at 100 after clamping even without a garrison
        ColonyOccupations.Goes(colony, occ2.NextEvent);

        Assert.That(game.Factions.ContainsKey(npc.Id), Is.False, "removed once occupation settled");
        Assert.That(playerInfo.Stances.ContainsKey(npc.Id), Is.False, "stance cleaned up");
        Assert.That(playerInfo.Species.Contains(sharedSpecies), Is.True, "shared species preserved");
        Assert.That(fallenEvents, Has.Count.EqualTo(1));
        Assert.That(fallenEvents[0].Message, Does.Contain("Red Coast Combine"));

        // Game runs on and saves/loads cleanly after elimination.
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(1));
        Assert.That(game.TimePulse.LastFault, Is.Null);
        var loaded = Game.Load(Game.Save(game));
        Assert.That(loaded.Factions.ContainsKey(npc.Id), Is.False);
    }

    [Test]
    public void LosingLastColonyWithoutOccupation_RemovesNpcImmediately_AndExemptFactionsSurvive()
    {
        var (game, player, npc, colony) = StartHostileNeighbour();
        using var scope = game.EnterScope();
        var now = game.TimePulse.GameGlobalDateTime;

        // Add a pirate faction that never held a colony -> must survive.
        var pirate = FactionFactory.CreateBasicFaction(game, "Black Flag", "BF", 2);
        pirate.FactionOwnerID = pirate.Id;
        pirate.Need<FactionInfoDB>().AutoHires = true;
        FactionAi.Attach(game, pirate, FactionAiProfileKind.Pirate);

        // The NPC's labs are entities of their own beside the colony.
        var labs = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>())
            .Where(l => l.FactionOwnerID == npc.Id).ToList();
        Assert.That(labs, Is.Not.Empty, "the rival starts with a lab");

        // Destroy NPC's last colony directly (no occupation) -> Sweep removes NPC immediately.
        colony.Destroy();
        FactionElimination.Sweep(game, now);

        Assert.That(game.Factions.ContainsKey(npc.Id), Is.False, "NPC with no colonies and no occupation removed");
        Assert.That(labs.All(l => !l.IsValid), Is.True, "its labs go with it");
        // A lab left behind made the research processor look up the fallen faction.
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(2));
        Assert.That(game.TimePulse.LastFault, Is.Null, game.TimePulse.LastFault?.Report);
        Assert.That(game.Factions.ContainsKey(player.Id), Is.True, "player faction is exempt");
        Assert.That(game.Factions.ContainsKey(pirate.Id), Is.True, "pirate faction is exempt");
        Assert.That(game.Factions.ContainsKey(game.GameMasterFaction.Id), Is.True, "GM faction is exempt");
    }
}

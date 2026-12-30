using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Jon (30 Dec 2026): "Finding a jump shouldn't reveal the other system until the player sends a ship through." A grav
/// survey finds the point and the lazy galaxy may build the far system in the background, but the faction learns that
/// system (and its name) only when its first ship comes out there.
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpRevealOnTransitTests
{
    internal sealed record Scene(Game Game, StarSystem Sol, int Faction, Entity Ship, JumpPointDB Gate);

    internal static Scene Build()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        var game = created.Game;
        var sol = game.Systems.Single(s => s.ManagerID == "system-sol");
        int faction = created.Faction.Id;
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
        ship.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));
        var gate = sol.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.IsStub);
        return new Scene(game, sol, faction, ship, gate);
    }

    internal static FactionInfoDB Info(Scene s) =>
        s.Game.Factions[s.Faction].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException(nameof(FactionInfoDB));

    static string GateName(Scene s, Entity gate) =>
        gate.TryGetDataBlob<NameDB>(out var name) ? name.GetName(s.Faction) : throw new KeyNotFoundException(nameof(NameDB));

    /// <summary>Survey the anomaly that owns the gate through the survey processor, then the step boundary's builds.</summary>
    internal static void SurveyAndBuild(Scene s)
    {
        var anomaly = s.Sol.GetAllEntitiesWithDataBlob<JPSurveyableDB>().Single(a => a.Id == s.Gate.SurveyAnomalyId);
        var probe = Entity.Create();
        probe.FactionOwnerID = s.Faction;
        var position = new PositionDB();
        s.Sol.AddEntity(probe, new BaseDataBlob[] { position, new NameDB("survey probe"), MassVolumeDB.NewFromMassAndRadius_m(1, 1) });
        position.SetParent(anomaly);
        position.RelativePosition = Pulsar4X.Orbital.Vector3.Zero;
        if (!anomaly.TryGetDataBlob<JPSurveyableDB>(out var survey)) throw new KeyNotFoundException(nameof(JPSurveyableDB));
        survey.SurveyPointsRemaining[s.Faction] = 1;
        probe.SetDataBlob(new JPSurveyAbilityDB { Speed = 1000 });
        probe.SetDataBlob(new JPSurveyDB { TargetId = anomaly.Id });
        new JPSurveyProcessor().ProcessEntity(probe, 3600);
        Assert.That(survey.IsSurveyComplete(s.Faction), Is.True);
        s.Game.Galaxy!.RunPendingBuilds();
    }

    /// <summary>Put the ship on the gate and run its jump, then the end-of-step transfers (as JumpArrivalTests does).</summary>
    internal static void JumpThrough(Scene s, Entity ship, JumpPointDB gate)
    {
        if (!ship.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        position.SetParent(gate.OwningEntity);
        position.RelativePosition = Pulsar4X.Orbital.Vector3.Zero;
        var due = s.Game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1);
        var jump = ShipJumpAction.Create(ship, gate);
        jump.ActionOnDate = due;
        Assert.That(s.Game.OrderHandler.HandleOrder(jump), Is.True);
        var system = (StarSystem)ship.Manager!;
        using (system.EnterProcessing())
            s.Game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor)).ProcessEntity(ship, due);
        s.Game.Transfers.ApplyPending();
        Assert.That(ship.Manager, Is.Not.SameAs(system), "the ship went through");
    }

    static List<Event> Events(Scene s, EventType type) =>
        ((FactionEventLog)Info(s).EventLog).GetEvents().Where(e => e.EventType == type).ToList();

    [Test]
    public void ASurvey_FindsThePoint_AndBuildsTheFarSystem_ButDoesNotRevealOrNameIt()
    {
        var s = Build();
        SurveyAndBuild(s);

        Assert.That(s.Gate.IsDiscovered, Does.Contain(s.Faction), "the point is found");
        Assert.That(s.Gate.IsStub, Is.False, "the galaxy built the far system in the background");
        Assert.That(s.Game.GlobalManager.TryGetGlobalEntityById(s.Gate.DestinationId, out var far), Is.True);
        var farSystem = (StarSystem)far.Manager!;
        Assert.That(Info(s).KnownSystems, Does.Not.Contain(farSystem.ManagerID));
        Assert.That(far.TryGetDataBlob<JumpPointDB>(out var farJump) && farJump.IsDiscovered.Contains(s.Faction), Is.False);
        Assert.That(GateName(s, s.Gate.OwningEntity!), Is.EqualTo("Jump Point"));
        Assert.That(Events(s, EventType.NewSystemDiscovered), Is.Empty);
        Assert.That(Events(s, EventType.JumpPointFound).Where(e => e.SystemId == farSystem.ManagerID), Is.Empty, "only near points");
        Assert.That(Events(s, EventType.JumpPointFound).Select(e => e.EntityId), Does.Contain(s.Gate.OwningEntity!.Id));
        var view = new GameProjector(s.Game).ProjectEntity(s.Gate.OwningEntity!, s.Faction).GetView<JumpPointView>()!;
        Assert.That(view.DestinationSystemId, Is.Null);
        Assert.That(view.DestinationJumpPointId, Is.Null);
    }

    [Test]
    public async Task ASurveyedPoint_LeaksTheFarSystemsName_NowhereAConnectedClientCanSee()
    {
        var s = Build();
        using var server = new EngineGameServer(s.Game);
        var client = ClientFactory.CreateLocalClient(server);
        await client.ConnectAsync(new ConnectRequest { PlayerName = "Test", FactionId = s.Faction });
        client.Update();

        SurveyAndBuild(s);
        client.Update();

        Assert.That(s.Game.GlobalManager.TryGetGlobalEntityById(s.Gate.DestinationId, out var far), Is.True);
        var farSystem = (StarSystem)far.Manager!;
        string farName = farSystem.NameDB.DefaultName;
        Assert.That(client.Galaxy.KnownSystems.Select(k => k.SystemId), Does.Not.Contain(farSystem.ManagerID));
        Assert.That(client.Galaxy.GetSystem(farSystem.ManagerID), Is.Null);
        // Everything the client holds about Sol (entities, names, jump views), its log and comms, as text.
        var settings = new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Ignore };
        string sol = JsonConvert.SerializeObject(client.Galaxy.GetSystem("system-sol")!.Entities, settings);
        Assert.That(sol, Does.Not.Contain(farName));
        Assert.That(sol, Does.Not.Contain(farSystem.ManagerID));
        Assert.That(JsonConvert.SerializeObject(client.Galaxy.EventLog, settings), Does.Not.Contain(farName));
        Assert.That(JsonConvert.SerializeObject(client.Galaxy.Comms, settings), Does.Not.Contain(farName));
        var log = Info(s).EventLog.GetEvents().Select(e => new GameProjector(s.Game).ProjectLogEvent(e, s.Faction));
        Assert.That(JsonConvert.SerializeObject(log, settings), Does.Not.Contain(farName));
        Assert.That(client.Galaxy.KnownSystems.Select(k => k.Name), Does.Not.Contain(farName));
    }

    [Test]
    public void TheFirstShipThrough_RevealsAndNamesTheFarSystem_AndALaterTransitTellsNothingNew()
    {
        var s = Build();
        SurveyAndBuild(s);
        Assert.That(s.Game.GlobalManager.TryGetGlobalEntityById(s.Gate.DestinationId, out var far), Is.True);
        var farSystem = (StarSystem)far.Manager!;

        JumpThrough(s, s.Ship, s.Gate);

        Assert.That(Info(s).KnownSystems, Does.Contain(farSystem.ManagerID));
        Assert.That(far.TryGetDataBlob<JumpPointDB>(out var farJump) && farJump.IsDiscovered.Contains(s.Faction), Is.True);
        Assert.That(GateName(s, s.Gate.OwningEntity!), Is.EqualTo(farSystem.NameDB.GetName(s.Faction) + " Jump Point"));
        Assert.That(GateName(s, far), Is.EqualTo("Sol Jump Point"));
        var discovered = Events(s, EventType.NewSystemDiscovered);
        Assert.That(discovered, Has.Count.EqualTo(1));
        Assert.That(discovered[0].SystemId, Is.EqualTo(farSystem.ManagerID));
        var view = new GameProjector(s.Game).ProjectEntity(s.Gate.OwningEntity!, s.Faction).GetView<JumpPointView>()!;
        Assert.That(view.DestinationSystemId, Is.EqualTo(farSystem.ManagerID));

        int found = Events(s, EventType.JumpPointFound).Count;
        JumpPointReveal.Transited(s.Game, s.Faction, s.Gate.OwningEntity!, s.Game.TimePulse.GameGlobalDateTime);
        JumpPointReveal.Transited(s.Game, s.Faction, far, s.Game.TimePulse.GameGlobalDateTime);
        Assert.That(Events(s, EventType.NewSystemDiscovered), Has.Count.EqualTo(1), "through again, either way: nothing new");
        Assert.That(Events(s, EventType.JumpPointFound), Has.Count.EqualTo(found));
    }

    [Test]
    public async Task TheClientSays_LeadsToAnUnexploredStar_UntilAShipGoesThrough()
    {
        var s = Build();
        using var server = new EngineGameServer(s.Game);
        var client = ClientFactory.CreateLocalClient(server);
        await client.ConnectAsync(new ConnectRequest { PlayerName = "Test", FactionId = s.Faction });
        client.Update();
        SurveyAndBuild(s);
        client.Update();
        JumpPointView Seen() => client.Galaxy.GetSystem("system-sol")!.GetEntity(s.Gate.OwningEntity!.Id)!.GetView<JumpPointView>()!;

        Assert.That(Pulsar4X.Client.JumpPointUi.LeadsTo(Seen(), client.Galaxy), Is.EqualTo("Leads to an unexplored star"));

        JumpThrough(s, s.Ship, s.Gate);
        client.Update();

        var farSystem = (StarSystem)s.Ship.Manager!;
        Assert.That(Pulsar4X.Client.JumpPointUi.LeadsTo(Seen(), client.Galaxy), Is.EqualTo("Leads to " + farSystem.NameDB.GetName(s.Faction)));
    }

    [Test]
    public void AnotherFactionsTransit_RevealsNothingToUs()
    {
        var s = Build();
        SurveyAndBuild(s);
        Assert.That(s.Game.GlobalManager.TryGetGlobalEntityById(s.Gate.DestinationId, out var far), Is.True);
        int other = s.Game.Factions.Keys.First(id => id != s.Faction && id != Game.NeutralFactionId
            && s.Game.Factions[id].HasDataBlob<FactionInfoDB>() && s.Game.Factions[id] != s.Game.GameMasterFaction);

        JumpPointReveal.Transited(s.Game, other, s.Gate.OwningEntity!, s.Game.TimePulse.GameGlobalDateTime);

        Assert.That(Info(s).KnownSystems, Does.Not.Contain(far.Manager!.ManagerID));
        Assert.That(GateName(s, s.Gate.OwningEntity!), Is.EqualTo("Jump Point"));
    }
}

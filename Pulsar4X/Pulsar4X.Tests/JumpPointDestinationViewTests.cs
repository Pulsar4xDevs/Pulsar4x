using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;

namespace Pulsar4X.Tests;

/// <summary>The jump point card's "View (system)" button: <see cref="JumpPointView"/> says where a point leads only to a
/// faction that knows the system there.</summary>
[TestFixture]
[NonParallelizable]
public class JumpPointDestinationViewTests
{
    const string Sol = "system-sol", Alpha = "system-alpha-centauri";

    static (Game Game, int Faction) NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        return (created.Game, created.Faction.Id);
    }

    static JumpPointDB Jump(Entity gate) =>
        gate.TryGetDataBlob<JumpPointDB>(out var jump) ? jump : throw new KeyNotFoundException(nameof(JumpPointDB));

    static IEnumerable<Entity> SolGates(Game game) =>
        game.Systems.Single(s => s.ManagerID == Sol).GetAllEntitiesWithDataBlob<JumpPointDB>();

    /// <summary>Sol's gate to Alpha Centauri: linked at the start, but not found.</summary>
    static Entity LinkedGate(Game game) => SolGates(game).Single(g => !Jump(g).IsStub);

    static JumpPointView? View(Game game, int faction, Entity gate) =>
        new GameProjector(game).ProjectEntity(gate, faction).GetView<JumpPointView>();

    [Test]
    public void AFoundJumpPoint_LeadsToAnUnexploredStar_UntilAShipGoesThrough_ThenSaysWhereItLeads_ToTheFinderOnly()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        int other = game.Factions.Keys.First(id => id != faction);
        Assert.That(View(game, faction, gate), Is.Null, "not found yet");

        JumpPointReveal.Grant(game, faction, gate, game.TimePulse.GameGlobalDateTime);

        var found = View(game, faction, gate)!;
        Assert.That(found.DestinationSystemId, Is.Null, "found, not travelled: an unexplored star");
        Assert.That(found.DestinationJumpPointId, Is.Null);
        if (!game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.KnownSystems, Does.Not.Contain(Alpha));

        JumpPointReveal.Transited(game, faction, gate, game.TimePulse.GameGlobalDateTime);

        Assert.That(info.KnownSystems, Does.Contain(Alpha));
        var view = View(game, faction, gate)!;
        Assert.That(view.DestinationSystemId, Is.EqualTo(Alpha));
        Assert.That(view.DestinationJumpPointId, Is.EqualTo(Jump(gate).DestinationId));
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(Jump(gate).DestinationId, out var far), Is.True);
        var back = View(game, faction, far)!;
        Assert.That(back.DestinationSystemId, Is.EqualTo(Sol));
        Assert.That(back.DestinationJumpPointId, Is.EqualTo(gate.Id));
        Assert.That(View(game, other, gate), Is.Null);
    }

    [Test]
    public void TheDestinationIsLeftOut_UntilTheSystemIsKnown_AndThePairedPointUntilItIsFound()
    {
        var (game, faction) = NewGame();
        var gate = LinkedGate(game);
        Jump(gate).IsDiscovered.Add(faction);

        var unknown = View(game, faction, gate)!;
        Assert.That(unknown.DestinationSystemId, Is.Null);
        Assert.That(unknown.DestinationJumpPointId, Is.Null);

        if (!game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.KnownSystems.Add(Alpha);
        var known = View(game, faction, gate)!;
        Assert.That(known.DestinationSystemId, Is.EqualTo(Alpha));
        Assert.That(known.DestinationJumpPointId, Is.Null, "the far end is not found");
    }

    [Test]
    public void AStub_HasNoDestination()
    {
        var (game, faction) = NewGame();
        var gate = SolGates(game).First(g => Jump(g).IsStub);
        JumpPointReveal.Grant(game, faction, gate, game.TimePulse.GameGlobalDateTime);

        var view = View(game, faction, gate)!;
        Assert.That(view.DestinationSystemId, Is.Null);
        Assert.That(view.DestinationJumpPointId, Is.Null);
    }

    /// <summary>The near gate is sent before its destination is known, so the client needs it again afterwards.</summary>
    [Test]
    public async Task AConnectedClient_LearnsTheDestination_WhenAShipGoesThrough_NotWhenTheJumpPointIsFound()
    {
        var (game, faction) = NewGame();
        using var server = new EngineGameServer(game);
        var client = ClientFactory.CreateLocalClient(server);
        await client.ConnectAsync(new ConnectRequest { PlayerName = "Test", FactionId = faction });
        client.Update();
        var gate = LinkedGate(game);

        JumpPointReveal.Grant(game, faction, gate, game.TimePulse.GameGlobalDateTime);
        client.Update();

        var foundSnapshot = client.Galaxy.GetSystem(Sol)!.GetEntity(gate.Id)!;
        Assert.That(foundSnapshot.GetView<JumpPointView>()!.DestinationSystemId, Is.Null);
        Assert.That(foundSnapshot.GetView<NameView>()!.Name, Is.EqualTo("Jump Point"));
        Assert.That(client.Galaxy.KnownSystems.Select(s => s.SystemId), Does.Not.Contain(Alpha));
        Assert.That(client.Galaxy.KnownSystems.Select(s => s.Name), Does.Not.Contain("Alpha Centauri"));

        JumpPointReveal.Transited(game, faction, gate, game.TimePulse.GameGlobalDateTime);
        client.Update();

        var snapshot = client.Galaxy.GetSystem(Sol)!.GetEntity(gate.Id)!;
        var view = snapshot.GetView<JumpPointView>()!;
        Assert.That(view.DestinationSystemId, Is.EqualTo(Alpha));
        Assert.That(snapshot.GetView<NameView>()!.Name, Is.EqualTo("Alpha Centauri Jump Point"));
        var destination = client.Galaxy.GetSystem(view.DestinationSystemId!)!;
        Assert.That(destination.Name, Is.EqualTo("Alpha Centauri"));
        Assert.That(destination.GetEntity(view.DestinationJumpPointId!.Value)?.HasView<JumpPointView>(), Is.True);
    }
}

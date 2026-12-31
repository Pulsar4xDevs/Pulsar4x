using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests;

/// <summary>
/// A connected client's known systems carry their galaxy-map positions, and the map built from what the client holds
/// shows a found-but-untravelled jump point as a stub without the far system.
/// </summary>
[TestFixture]
[NonParallelizable]
public class GalaxyMapPositionTests
{
    [Test]
    public async Task KnownSystems_CarryTheirCosmeticPosition_AndTheFarSideStaysAStubUntilWeGoThrough()
    {
        var s = JumpRevealOnTransitTests.Build();
        using var server = new EngineGameServer(s.Game);
        var client = ClientFactory.CreateLocalClient(server);
        await client.ConnectAsync(new ConnectRequest { PlayerName = "Test", FactionId = s.Faction });
        client.Update();

        var graph = s.Game.Galaxy!.Graph;
        int solId = s.Game.Galaxy.GraphIdOf(s.Sol)!.Value;
        Assert.That(solId, Is.LessThan(0), "Sol is anchored, with no position of its own");
        var neighbours = graph.LinksOf(solId).Where(l => l >= 0).Select(graph.CosmeticPosition).ToList();
        var sol = client.Galaxy.KnownSystems.Single(k => k.SystemId == s.Sol.ID);
        Assert.That(sol.GalaxyX, Is.EqualTo(neighbours.Average(p => p.X)).Within(1e-12));
        Assert.That(sol.GalaxyY, Is.EqualTo(neighbours.Average(p => p.Y)).Within(1e-12));

        JumpRevealOnTransitTests.SurveyAndBuild(s);
        client.Update();
        Assert.That(s.Game.GlobalManager.TryGetGlobalEntityById(s.Gate.DestinationId, out var far), Is.True);
        var farSystem = (StarSystem)far.Manager!;
        var before = GalaxyMapModel.Build(client.Galaxy.KnownSystems, id => client.Galaxy.GetSystem(id)?.Entities);
        Assert.That(before.Nodes.Select(n => n.SystemId), Does.Not.Contain(farSystem.ID));
        Assert.That(before.Nodes.Single(n => n.SystemId == s.Sol.ID).UnexploredJumpPoints, Is.GreaterThanOrEqualTo(1));

        JumpRevealOnTransitTests.JumpThrough(s, s.Ship, s.Gate);
        client.Update();
        var farPosition = graph.CosmeticPosition(s.Game.Galaxy.GraphIdOf(farSystem)!.Value);
        var farSummary = client.Galaxy.KnownSystems.Single(k => k.SystemId == farSystem.ID);
        Assert.That(farSummary.GalaxyX, Is.EqualTo(farPosition.X));
        Assert.That(farSummary.GalaxyY, Is.EqualTo(farPosition.Y));
        var after = GalaxyMapModel.Build(client.Galaxy.KnownSystems, id => client.Galaxy.GetSystem(id)?.Entities);
        Assert.That(after.Links, Does.Contain(string.CompareOrdinal(s.Sol.ID, farSystem.ID) < 0
            ? new GalaxyMapLink(s.Sol.ID, farSystem.ID) : new GalaxyMapLink(farSystem.ID, s.Sol.ID)));
    }
}

using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests;

/// <summary>Lazy-galaxy stubs never appear as nodes in either pathfinding graph (option (a) of docs/plans/lazy-galaxy-pathfinding.md).</summary>
[TestFixture]
public class PathfindingStubTests
{
    [Test]
    public void BothGraphs_SkipStubs_AndTheWholeUniverseOneNoLongerThrows()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        var game = created.Game;
        var stubs = game.Systems.SelectMany(sys => sys.GetAllDataBlobsOfType<JumpPointDB>()).Where(j => j.IsStub).ToList();
        Assert.That(stubs, Is.Not.Empty, "EarlyTech seed 503 has stubs");

        // The faction knows a stub (as after a survey) as well as everything else.
        var faction = game.Factions[created.Faction.Id];
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        foreach (var stub in stubs)
        {
            factionDB.RememberJumpPoint(stub.OwningEntity!);
            if (!factionDB.KnownSystems.Contains(stub.OwningEntity!.Manager!.ManagerID))
                factionDB.KnownSystems.Add(stub.OwningEntity.Manager.ManagerID);
        }

        var pathfinding = new PathfindingManager(game);
        Graph whole = null!, ofFaction = null!;
        Assert.That(() => whole = pathfinding.GetPathfindingGraph(), Throws.Nothing);
        Assert.That(() => ofFaction = pathfinding.GetPathfindingGraph(faction), Throws.Nothing);

        foreach (var graph in new[] { whole, ofFaction })
        {
            var points = graph.Nodes.Cast<Node>().OfType<JPNode>()
                .SelectMany(n => new[] { n.Data.Item1, n.Data.Item2 }).ToList();
            Assert.That(points.Where(e => e.TryGetDataBlob<JumpPointDB>(out var jp) && jp.IsStub), Is.Empty, "no stub node");
            Assert.That(points.All(e => e.IsValid), Is.True, "no node pairs a point with nothing");
        }
        Assert.That(whole.Nodes.Cast<Node>().Count(), Is.GreaterThan(0), "the built, linked points are still there");
    }
}

using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests;

/// <summary>The SM galaxy browser's pure logic: distances, link states, dead ends, filtering. No ImGui and no game.</summary>
[TestFixture]
public class SmGalaxyBrowserModelTests
{
    // -1 (Sol, anchored, built) - 0 (built) - 1 - 2 (dead end), and 0 - 3 - 4 - 1 (a loop), 5 isolated.
    static SmGalaxySnapshot Sample()
    {
        SmGalaxyStar Star(int id, bool built, params int[] links)
            => new(id, "S" + id, built, false, id < 0, id == -1, links, built ? "sys" + id : null, links.Length);
        return new SmGalaxySnapshot(new[]
        {
            Star(-1, true, 0),
            Star(0, true, -1, 1, 3),
            Star(1, false, 0, 2, 4),
            Star(2, false, 1),
            Star(3, false, 0, 4),
            Star(4, false, 1, 3),
            Star(5, false),
        }, HomeId: -1);
    }

    [Test]
    public void DistancesAreBreadthFirst_AndUnreachableStarsAreAbsent()
    {
        var d = SmGalaxyBrowserModel.JumpDistances(Sample(), -1);
        Assert.That(d[-1], Is.EqualTo(0));
        Assert.That(d[0], Is.EqualTo(1));
        Assert.That(d[1], Is.EqualTo(2));
        Assert.That(d[3], Is.EqualTo(2));
        Assert.That(d[2], Is.EqualTo(3));
        Assert.That(d[4], Is.EqualTo(3));
        Assert.That(d.ContainsKey(5), Is.False);
    }

    [Test]
    public void DistancesFromAnotherStar()
    {
        var d = SmGalaxyBrowserModel.JumpDistances(Sample(), 2);
        Assert.That(d[-1], Is.EqualTo(3));
        Assert.That(d[4], Is.EqualTo(2));
    }

    [Test]
    public void DistancesFromAnUnknownStarAreEmpty()
        => Assert.That(SmGalaxyBrowserModel.JumpDistances(Sample(), 99), Is.Empty);

    [Test]
    public void LinkStatesFollowWhichEndsAreBuilt()
    {
        var s = Sample();
        var links0 = SmGalaxyBrowserModel.LinkRows(s, 0);
        Assert.That(links0.Select(l => (l.OtherId, l.State)), Is.EqualTo(new[]
        {
            (-1, SmLinkState.Linked), (1, SmLinkState.Stub), (3, SmLinkState.Stub),
        }));
        var links1 = SmGalaxyBrowserModel.LinkRows(s, 1);
        Assert.That(links1.Single(l => l.OtherId == 0).State, Is.EqualTo(SmLinkState.IncomingStub));
        Assert.That(links1.Single(l => l.OtherId == 4).State, Is.EqualTo(SmLinkState.GraphOnly));
        Assert.That(links1.Single(l => l.OtherId == 2).OtherIsDeadEnd, Is.True);
    }

    [Test]
    public void DeadEndsHaveExactlyOneLink()
    {
        var byId = SmGalaxyBrowserModel.ById(Sample());
        Assert.That(SmGalaxyBrowserModel.IsDeadEnd(byId[2]), Is.True);
        Assert.That(SmGalaxyBrowserModel.IsDeadEnd(byId[-1]), Is.True, "Sol here has one link");
        Assert.That(SmGalaxyBrowserModel.IsDeadEnd(byId[1]), Is.False);
        Assert.That(SmGalaxyBrowserModel.IsDeadEnd(byId[5]), Is.False, "an isolated star is not a dead end, it has no way in");
    }

    [Test]
    public void RowsAreNearestFirst_ThenById_UnreachableLast()
    {
        var rows = SmGalaxyBrowserModel.Rows(Sample(), -1);
        Assert.That(rows.Select(r => r.Star.Id), Is.EqualTo(new[] { -1, 0, 1, 3, 2, 4, 5 }));
        Assert.That(rows.Last().Distance, Is.Null);
    }

    [Test]
    public void RowsFilterAndSearch()
    {
        var s = Sample();
        Assert.That(SmGalaxyBrowserModel.Rows(s, -1, SmStarFilter.Built).Select(r => r.Star.Id), Is.EqualTo(new[] { -1, 0 }));
        Assert.That(SmGalaxyBrowserModel.Rows(s, -1, SmStarFilter.Unbuilt).Select(r => r.Star.Id), Is.EqualTo(new[] { 1, 3, 2, 4, 5 }));
        Assert.That(SmGalaxyBrowserModel.Rows(s, -1, search: "s4").Single().Star.Id, Is.EqualTo(4));
        Assert.That(SmGalaxyBrowserModel.Rows(s, -1, search: "3").Single().Star.Id, Is.EqualTo(3), "an id matches exactly");
    }

    [Test]
    public void LinksTextCountsStubs()
    {
        var s = Sample();
        var byId = SmGalaxyBrowserModel.ById(s);
        Assert.That(SmGalaxyBrowserModel.LinksText(s, byId[0]), Is.EqualTo("3 (2 stubs)"));
        Assert.That(SmGalaxyBrowserModel.LinksText(s, byId[-1]), Is.EqualTo("1"));
        Assert.That(SmGalaxyBrowserModel.LinksText(s, byId[1]), Is.EqualTo("3"));
    }

    [Test]
    public void SummaryCountsBuiltUnbuiltAndDeadEnds()
        => Assert.That(SmGalaxyBrowserModel.Summary(Sample()), Is.EqualTo("2 built · 5 unbuilt · 0 queued · 2 dead ends"));

    [Test]
    public void OnlyUnbuiltProceduralStarsCanBePreviewed()
    {
        var byId = SmGalaxyBrowserModel.ById(Sample());
        Assert.That(SmGalaxyBrowserModel.PreviewState(byId[1]).CanPreview, Is.True);
        Assert.That(SmGalaxyBrowserModel.PreviewState(byId[0]).CanPreview, Is.False);
        Assert.That(SmGalaxyBrowserModel.PreviewState(byId[-1]).CanPreview, Is.False);
    }

    [Test]
    public void DefaultReferenceIsHome_ThenFirstBuilt()
    {
        var s = Sample();
        Assert.That(SmGalaxyBrowserModel.DefaultReference(s), Is.EqualTo(-1));
        Assert.That(SmGalaxyBrowserModel.DefaultReference(s with { HomeId = null }), Is.EqualTo(-1));
        Assert.That(SmGalaxyBrowserModel.DefaultReference(s with { HomeId = 42 }), Is.EqualTo(-1));
    }

    [TestCase(7)]
    [TestCase(1234)]
    public void DistancesMatchGalaxyGraphOnARealGraph(int seed)
    {
        var graph = new GalaxyGraph(seed, new GalaxyGraphSettings { StarCount = 200 });
        var stars = Enumerable.Range(0, graph.StarCount)
            .Select(i => new SmGalaxyStar(i, "S" + i, false, false, false, false, graph.LinksOf(i)))
            .ToList();
        var snapshot = new SmGalaxySnapshot(stars, null);
        var d = SmGalaxyBrowserModel.JumpDistances(snapshot, 0);
        for (int i = 0; i < graph.StarCount; i++)
            Assert.That(d.TryGetValue(i, out int x) ? x : (int?)null, Is.EqualTo(graph.JumpsBetween(0, i, graph.StarCount)), "star " + i);
        Assert.That(stars.Count(SmGalaxyBrowserModel.IsDeadEnd), Is.EqualTo(stars.Count(s => s.Links.Count == 1)));
    }
}

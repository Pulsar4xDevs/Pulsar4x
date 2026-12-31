using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>The player's galaxy map: what it shows from the client's known systems, and its view maths. No ImGui and no game.</summary>
[TestFixture]
[Category("FastCheck")]
public class GalaxyMapModelTests
{
    static EntitySnapshot Jump(int id, string? to) => new()
    {
        Id = id,
        Kind = BodyKind.Unknown,
        Relation = OwnerRelation.Neutral,
        Views = new IComponentView[] { new JumpPointView { DestinationSystemId = to } },
    };

    static EntitySnapshot Colony(int id, OwnerRelation relation) => new() { Id = id, Kind = BodyKind.Colony, Relation = relation };

    static SystemSummary Sys(string id, double? x, double? y) => new(id, "Name " + id) { GalaxyX = x, GalaxyY = y };

    // sol (two colonies of ours, one foreign) - alpha are both known; sol has an unexplored jump point, alpha a jump
    // point into "far", a system the faction does not know (it must not leak).
    static GalaxyMapLayout Sample()
    {
        var entities = new Dictionary<string, EntitySnapshot[]>
        {
            ["sol"] = new[] { Jump(1, "alpha"), Jump(2, null), Colony(3, OwnerRelation.Owned), Colony(4, OwnerRelation.Owned), Colony(5, OwnerRelation.Hostile) },
            ["alpha"] = new[] { Jump(10, "sol"), Jump(11, "far") },
        };
        return GalaxyMapModel.Build(new[] { Sys("sol", 0, 0), Sys("alpha", 1, 0.5) },
            id => entities.TryGetValue(id, out var e) ? e : null);
    }

    [Test]
    public void OnlyKnownSystemsAndLinksAreDrawn()
    {
        var layout = Sample();
        Assert.That(layout.Nodes.Select(n => n.SystemId), Is.EquivalentTo(new[] { "sol", "alpha" }));
        Assert.That(layout.Links, Is.EqualTo(new[] { new GalaxyMapLink("alpha", "sol") }), "both ends' jump points give one link");
        Assert.That(layout.Nodes.SelectMany(n => n.KnownLinks), Does.Not.Contain("far"));
    }

    [Test]
    public void JumpPointsWithAnUnknownFarSide_AreStubs()
    {
        var layout = Sample();
        Assert.That(layout.Stubs.Select(s => s.SystemId), Is.EquivalentTo(new[] { "sol", "alpha" }));
        var sol = layout.Nodes.Single(n => n.SystemId == "sol");
        Assert.That(sol.UnexploredJumpPoints, Is.EqualTo(1));
        Assert.That(sol.OwnColonies, Is.EqualTo(2), "a foreign colony is not ours");
        Assert.That(GalaxyMapModel.Describe(sol, layout.Nodes.ToDictionary(n => n.SystemId, n => n.Name)),
            Is.EqualTo("Name sol\n2 colonies of ours\nLinks to Name alpha\n1 unexplored jump point"));
    }

    [Test]
    public void SystemsWithoutAPosition_GoOnARingOutsideTheRest()
    {
        var layout = GalaxyMapModel.Build(new[] { Sys("a", 1, 0), Sys("b", null, null) }, _ => null);
        var b = layout.Nodes.Single(n => n.SystemId == "b");
        Assert.That(b.HasPosition, Is.False);
        Assert.That(System.Math.Sqrt(b.X * b.X + b.Y * b.Y), Is.EqualTo(1.2).Within(1e-9));
    }

    [Test]
    public void Fit_PutsEveryNodeInsideTheMargin()
    {
        var layout = Sample();
        var view = GalaxyMapModel.Fit(layout.Nodes, 400, 300, 40);
        foreach (var n in layout.Nodes)
        {
            var (x, y) = GalaxyMapModel.ToScreen(view, 400, 300, n.X, n.Y);
            Assert.That(x, Is.InRange(40 - 1e-6, 360 + 1e-6));
            Assert.That(y, Is.InRange(40 - 1e-6, 260 + 1e-6));
        }
        Assert.That(GalaxyMapModel.Fit(new List<GalaxyMapNode>(), 400, 300).Scale, Is.EqualTo(200), "an empty map still has a view");
    }

    [Test]
    public void ZoomKeepsThePointUnderTheMouse_AndPanFollowsTheDrag()
    {
        var view = new GalaxyMapView(0.3, -0.2, 100);
        var before = GalaxyMapModel.ToWorld(view, 400, 300, 50, 70);
        var zoomed = GalaxyMapModel.ZoomAt(view, 400, 300, 1.5, 50, 70);
        var after = GalaxyMapModel.ToWorld(zoomed, 400, 300, 50, 70);
        Assert.That(zoomed.Scale, Is.EqualTo(150));
        Assert.That(after.X, Is.EqualTo(before.X).Within(1e-9));
        Assert.That(after.Y, Is.EqualTo(before.Y).Within(1e-9));

        var (sx, sy) = GalaxyMapModel.ToScreen(view, 400, 300, 1, 1);
        var (px, py) = GalaxyMapModel.ToScreen(GalaxyMapModel.Pan(view, 10, -5), 400, 300, 1, 1);
        Assert.That(px - sx, Is.EqualTo(10).Within(1e-9));
        Assert.That(py - sy, Is.EqualTo(-5).Within(1e-9));
    }

    [Test]
    public void HitTest_FindsTheNearestSystemInRange()
    {
        var layout = Sample();
        var view = new GalaxyMapView(0, 0, 100);
        var (x, y) = GalaxyMapModel.ToScreen(view, 400, 300, 1, 0.5);
        Assert.That(GalaxyMapModel.HitTest(layout.Nodes, view, 400, 300, x + 3, y - 3, 10), Is.EqualTo("alpha"));
        Assert.That(GalaxyMapModel.HitTest(layout.Nodes, view, 400, 300, x + 30, y, 10), Is.Null);
    }
}

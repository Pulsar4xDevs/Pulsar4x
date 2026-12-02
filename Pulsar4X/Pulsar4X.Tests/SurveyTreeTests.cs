using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>Node-to-stage mapping and layout for the entity-tab survey tree. No ImGui and no game.</summary>
[TestFixture]
public class SurveyTreeTests
{
    static GeoSurveyView Geo(int level, int cap = 2, bool started = false, double percent = 0,
        bool complete = false, long required = 0, long completed = 0, params GeoSurveyLayerView[] layers)
        => new(complete, started, percent, required, completed, level, cap,
            layers.Length == 0 ? null : layers);

    static GeoSurveyLayerView Layer(DepositLayer layer, bool done = false, bool started = false,
        double percent = 0, long required = 0, long completed = 0)
        => new(layer, done, started, done ? 100 : percent, required, done ? required : completed);

    static SurveyTreeColony Site(bool infra = false, bool colony = false, bool colonizable = true)
        => new(colonizable, colony || infra, infra);

    static SurveyTreeColony NoSite() => new(false, false, false);

    static SurveyTreeNode Node(SurveyTreeModel tree, string id)
    {
        var node = tree.Node(id);
        Assert.That(node, Is.Not.Null, id);
        return node!;
    }

    static SurveyTreeEdgeKind Kind(SurveyTreeModel tree, string from, string to)
    {
        var edge = tree.Edges.SingleOrDefault(e => e.FromId == from && e.ToId == to);
        Assert.That(edge, Is.Not.Null, from + " → " + to);
        return edge!.Kind;
    }

    [Test]
    public void UnsurveyedColonizableBodyLocksLaterStages()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(0), Site());
        Assert.That(Node(tree, SurveyTreeIds.Unsurveyed).State, Is.EqualTo(SurveyTreeNodeState.Done));
        Assert.That(Node(tree, SurveyTreeIds.Surface).State, Is.EqualTo(SurveyTreeNodeState.Available));
        Assert.That(Node(tree, SurveyTreeIds.Crust).State, Is.EqualTo(SurveyTreeNodeState.Locked));
        Assert.That(Node(tree, SurveyTreeIds.Infra).State, Is.EqualTo(SurveyTreeNodeState.Locked));
        Assert.That(tree.Node(SurveyTreeIds.Seabed), Is.Null, "no ocean: Seabed is omitted");
        Assert.That(tree.Node(SurveyTreeIds.Mantle), Is.Null, "no mantle: Mantle is omitted");
        Assert.That(Kind(tree, SurveyTreeIds.Unsurveyed, SurveyTreeIds.Surface), Is.EqualTo(SurveyTreeEdgeKind.Open));
        Assert.That(Kind(tree, SurveyTreeIds.Surface, SurveyTreeIds.Crust), Is.EqualTo(SurveyTreeEdgeKind.Closed));
        Assert.That(Kind(tree, SurveyTreeIds.Surface, SurveyTreeIds.Infra), Is.EqualTo(SurveyTreeEdgeKind.Closed));
    }

    [Test]
    public void SurfaceInProgressShowsPercentAndPoints()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(0, started: true, percent: 40, required: 300, completed: 120), Site());
        var surface = Node(tree, SurveyTreeIds.Surface);
        Assert.That(surface.State, Is.EqualTo(SurveyTreeNodeState.InProgress));
        Assert.That(surface.Fill, Is.EqualTo(0.4f).Within(0.001f));
        Assert.That(surface.Status, Is.EqualTo("In progress 40%"));
        Assert.That(surface.Tooltip, Does.Contain("In progress 40%"));
        Assert.That(surface.Tooltip, Does.Contain("120 / 300 points"));
        Assert.That(Kind(tree, SurveyTreeIds.Unsurveyed, SurveyTreeIds.Surface), Is.EqualTo(SurveyTreeEdgeKind.Travelled));
    }

    [Test]
    public void SurfaceDoneWithShipCapLocksCrustAndOpensInfra()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(1, cap: 1), Site());
        Assert.That(Node(tree, SurveyTreeIds.Surface).State, Is.EqualTo(SurveyTreeNodeState.Done));
        var crust = Node(tree, SurveyTreeIds.Crust);
        Assert.That(crust.State, Is.EqualTo(SurveyTreeNodeState.Locked));
        Assert.That(crust.Tooltip, Does.Contain("Crust Survey"));
        Assert.That(Node(tree, SurveyTreeIds.Infra).State, Is.EqualTo(SurveyTreeNodeState.Available));
        Assert.That(Kind(tree, SurveyTreeIds.Surface, SurveyTreeIds.Crust), Is.EqualTo(SurveyTreeEdgeKind.Closed));
        Assert.That(Kind(tree, SurveyTreeIds.Surface, SurveyTreeIds.Infra), Is.EqualTo(SurveyTreeEdgeKind.Open));
    }

    [Test]
    public void SurfaceDoneWithCrustTechMakesCrustAvailable()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(1, cap: 2), Site());
        Assert.That(Node(tree, SurveyTreeIds.Crust).State, Is.EqualTo(SurveyTreeNodeState.Available));
        Assert.That(Kind(tree, SurveyTreeIds.Surface, SurveyTreeIds.Crust), Is.EqualTo(SurveyTreeEdgeKind.Open));
    }

    [Test]
    public void CrustInProgressShowsPercent()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(1, cap: 2, started: true, percent: 55, required: 200, completed: 110), Site());
        var crust = Node(tree, SurveyTreeIds.Crust);
        Assert.That(crust.State, Is.EqualTo(SurveyTreeNodeState.InProgress));
        Assert.That(crust.Fill, Is.EqualTo(0.55f).Within(0.001f));
        Assert.That(crust.Tooltip, Does.Contain("110 / 200 points"));
        Assert.That(Kind(tree, SurveyTreeIds.Surface, SurveyTreeIds.Crust), Is.EqualTo(SurveyTreeEdgeKind.Travelled));
    }

    [Test]
    public void CrustDoneAndInfrastructureInstalledOpensFacilityLayers()
    {
        var tree = GeoSurveyUi.BuildTree(
            Geo(2, layers: new[] { Layer(DepositLayer.Mantle), Layer(DepositLayer.Seabed) }),
            Site(infra: true));
        Assert.That(Node(tree, SurveyTreeIds.Crust).State, Is.EqualTo(SurveyTreeNodeState.Done));
        Assert.That(Node(tree, SurveyTreeIds.Infra).State, Is.EqualTo(SurveyTreeNodeState.Done));
        Assert.That(Node(tree, SurveyTreeIds.Mantle).State, Is.EqualTo(SurveyTreeNodeState.Available));
        Assert.That(Node(tree, SurveyTreeIds.Seabed).State, Is.EqualTo(SurveyTreeNodeState.Available));
        Assert.That(Kind(tree, SurveyTreeIds.Infra, SurveyTreeIds.Mantle), Is.EqualTo(SurveyTreeEdgeKind.Open));
        Assert.That(Kind(tree, SurveyTreeIds.Infra, SurveyTreeIds.Seabed), Is.EqualTo(SurveyTreeEdgeKind.Open));
    }

    [Test]
    public void FacilityLayersStayLockedUntilInfrastructureIsInstalled()
    {
        var tree = GeoSurveyUi.BuildTree(
            Geo(2, layers: new[] { Layer(DepositLayer.Mantle), Layer(DepositLayer.Seabed) }),
            Site());
        Assert.That(Node(tree, SurveyTreeIds.Infra).State, Is.EqualTo(SurveyTreeNodeState.Available));
        Assert.That(Node(tree, SurveyTreeIds.Mantle).State, Is.EqualTo(SurveyTreeNodeState.Locked));
        Assert.That(Node(tree, SurveyTreeIds.Seabed).State, Is.EqualTo(SurveyTreeNodeState.Locked));
        Assert.That(Node(tree, SurveyTreeIds.Mantle).Tooltip, Does.Contain("Install colony infrastructure"));
        Assert.That(Kind(tree, SurveyTreeIds.Infra, SurveyTreeIds.Mantle), Is.EqualTo(SurveyTreeEdgeKind.Closed));
    }

    [Test]
    public void MantleInProgressAndSeabedNotApplicable()
    {
        var tree = GeoSurveyUi.BuildTree(
            Geo(2, layers: new[] { Layer(DepositLayer.Mantle, started: true, percent: 25, required: 400, completed: 100) }),
            Site(infra: true));
        var mantle = Node(tree, SurveyTreeIds.Mantle);
        Assert.That(mantle.State, Is.EqualTo(SurveyTreeNodeState.InProgress));
        Assert.That(mantle.Fill, Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(mantle.Tooltip, Does.Contain("100 / 400 points"));
        Assert.That(mantle.Tooltip, Does.Contain("In progress 25%"));
        Assert.That(tree.Node(SurveyTreeIds.Seabed), Is.Null, "no ocean: Seabed node is omitted");
        Assert.That(tree.Edges, Has.None.Matches<SurveyTreeEdge>(e => e.ToId == SurveyTreeIds.Seabed));
        Assert.That(Kind(tree, SurveyTreeIds.Infra, SurveyTreeIds.Mantle), Is.EqualTo(SurveyTreeEdgeKind.Travelled));
    }

    [Test]
    public void AsteroidOrGasGiantOmitsInfraAndFacilityLayers()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(0), NoSite());
        Assert.That(tree.Node(SurveyTreeIds.Infra), Is.Null);
        Assert.That(tree.Node(SurveyTreeIds.Seabed), Is.Null);
        Assert.That(tree.Node(SurveyTreeIds.Mantle), Is.Null);
        Assert.That(tree.Edges, Has.None.Matches<SurveyTreeEdge>(e =>
            e.FromId == SurveyTreeIds.Infra || e.ToId == SurveyTreeIds.Infra
            || e.ToId == SurveyTreeIds.Seabed || e.ToId == SurveyTreeIds.Mantle));
        Assert.That(tree.Nodes.Select(n => n.Id).ToArray(),
            Is.EqualTo(new[] { SurveyTreeIds.Unsurveyed, SurveyTreeIds.Surface, SurveyTreeIds.Crust }));
    }

    [Test]
    public void FullySurveyedEarthLikeBodyHasEveryNodeDone()
    {
        var tree = GeoSurveyUi.BuildTree(
            Geo(2, layers: new[]
            {
                Layer(DepositLayer.Mantle, done: true, required: 400),
                Layer(DepositLayer.Seabed, done: true, required: 400),
            }),
            Site(infra: true));
        foreach (var id in new[]
                 {
                     SurveyTreeIds.Unsurveyed, SurveyTreeIds.Surface, SurveyTreeIds.Crust,
                     SurveyTreeIds.Infra, SurveyTreeIds.Seabed, SurveyTreeIds.Mantle,
                 })
            Assert.That(Node(tree, id).State, Is.EqualTo(SurveyTreeNodeState.Done), id);
        Assert.That(Kind(tree, SurveyTreeIds.Infra, SurveyTreeIds.Seabed), Is.EqualTo(SurveyTreeEdgeKind.Travelled));
        Assert.That(Kind(tree, SurveyTreeIds.Infra, SurveyTreeIds.Mantle), Is.EqualTo(SurveyTreeEdgeKind.Travelled));
    }

    [Test]
    public void LayoutFitsWidthAndKeepsLabelsOffNodesAndEachOther()
    {
        var tree = GeoSurveyUi.BuildTree(
            Geo(2, started: true, percent: 40, layers: new[]
            {
                Layer(DepositLayer.Mantle, started: true, percent: 25),
                Layer(DepositLayer.Seabed),
            }),
            Site(infra: true));

        Vector2 Measure(string s) => new(s.Length * 7f, 13f);
        const float width = 280f;
        var layout = SurveyProgressTree.Arrange(tree, Measure, width, 13f);

        Assert.That(layout.Width, Is.LessThanOrEqualTo(width + 0.01f));
        Assert.That(layout.Nodes, Has.Count.EqualTo(6));
        Assert.That(layout.Radius, Is.GreaterThan(0f));

        var unsurveyed = layout.Node(SurveyTreeIds.Unsurveyed)!.Value;
        var surface = layout.Node(SurveyTreeIds.Surface)!.Value;
        var crust = layout.Node(SurveyTreeIds.Crust)!.Value;
        var infra = layout.Node(SurveyTreeIds.Infra)!.Value;
        var seabed = layout.Node(SurveyTreeIds.Seabed)!.Value;
        var mantle = layout.Node(SurveyTreeIds.Mantle)!.Value;

        Assert.That(surface.Center.X, Is.GreaterThan(unsurveyed.Center.X));
        Assert.That(crust.Center.X, Is.GreaterThan(surface.Center.X));
        Assert.That(crust.Center.Y, Is.LessThan(surface.Center.Y), "Crust forks up");
        Assert.That(infra.Center.Y, Is.GreaterThan(surface.Center.Y), "Infra forks down");
        Assert.That(infra.Center.X, Is.EqualTo(crust.Center.X).Within(0.01f));
        Assert.That(seabed.Center.X, Is.GreaterThan(infra.Center.X), "Seabed is up-right of Infra");
        Assert.That(seabed.Center.Y, Is.EqualTo(crust.Center.Y).Within(0.01f));
        Assert.That(mantle.Center.X, Is.GreaterThan(seabed.Center.X), "Mantle sits further right than Seabed");
        Assert.That(mantle.Center.Y, Is.EqualTo(infra.Center.Y).Within(0.01f));

        // Top-row labels sit above their circles; mid and bottom labels sit below.
        Assert.That(crust.LabelPos.Y + crust.LabelSize.Y, Is.LessThanOrEqualTo(crust.Center.Y - crust.Radius + 0.01f));
        Assert.That(seabed.LabelPos.Y + seabed.LabelSize.Y, Is.LessThanOrEqualTo(seabed.Center.Y - seabed.Radius + 0.01f));
        Assert.That(surface.LabelPos.Y, Is.GreaterThanOrEqualTo(surface.Center.Y + surface.Radius - 0.01f));
        Assert.That(infra.LabelPos.Y, Is.GreaterThanOrEqualTo(infra.Center.Y + infra.Radius - 0.01f));

        var boxes = layout.Nodes.Select(LabelBox).ToList();
        for (int i = 0; i < boxes.Count; i++)
        {
            Assert.That(IntersectsCircle(boxes[i], layout.Nodes[i].Center, layout.Nodes[i].Radius - 0.5f), Is.False,
                layout.Nodes[i].Id + " label overlaps its own node");
            for (int j = i + 1; j < boxes.Count; j++)
            {
                Assert.That(Intersects(boxes[i], boxes[j]), Is.False,
                    layout.Nodes[i].Id + " label overlaps " + layout.Nodes[j].Id);
            }
        }
    }

    [Test]
    public void LayoutScalesRadiusWithFontSize()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(0), Site());
        Vector2 Measure13(string s) => new(s.Length * 7f, 13f);
        Vector2 Measure26(string s) => new(s.Length * 14f, 26f);
        var at100 = SurveyProgressTree.Arrange(tree, Measure13, 400f, 13f);
        var at200 = SurveyProgressTree.Arrange(tree, Measure26, 800f, 26f);
        Assert.That(at200.Radius, Is.EqualTo(at100.Radius * 2f).Within(0.01f));
        Assert.That(at200.Height, Is.GreaterThan(at100.Height));
    }

    [Test]
    public void LayoutOmitsMissingSeabedAndKeepsMantleToTheRight()
    {
        var tree = GeoSurveyUi.BuildTree(
            Geo(2, layers: new[] { Layer(DepositLayer.Mantle) }),
            Site(infra: true));
        Assert.That(tree.Node(SurveyTreeIds.Seabed), Is.Null);

        Vector2 Measure(string s) => new(s.Length * 7f, 13f);
        var layout = SurveyProgressTree.Arrange(tree, Measure, 400f, 13f);
        Assert.That(layout.Node(SurveyTreeIds.Seabed), Is.Null);
        Assert.That(layout.Nodes, Has.Count.EqualTo(5));
        var infra = layout.Node(SurveyTreeIds.Infra)!.Value;
        var mantle = layout.Node(SurveyTreeIds.Mantle)!.Value;
        var crust = layout.Node(SurveyTreeIds.Crust)!.Value;
        Assert.That(mantle.Center.X, Is.GreaterThan(infra.Center.X), "Mantle stays to the right of Infra");
        Assert.That(mantle.Center.Y, Is.EqualTo(infra.Center.Y).Within(0.01f));
        // With Seabed gone, Mantle packs into the next column rather than leaving a hole.
        Assert.That(mantle.Center.X, Is.GreaterThan(crust.Center.X));

        var boxes = layout.Nodes.Select(LabelBox).ToList();
        for (int i = 0; i < boxes.Count; i++)
        {
            for (int j = i + 1; j < boxes.Count; j++)
            {
                Assert.That(Intersects(boxes[i], boxes[j]), Is.False,
                    layout.Nodes[i].Id + " label overlaps " + layout.Nodes[j].Id);
            }
        }
    }

    [Test]
    public void StatusLineShowsPercent()
    {
        var tree = GeoSurveyUi.BuildTree(Geo(0, started: true, percent: 40), Site());
        Assert.That(SurveyProgressTree.StatusLine(Node(tree, SurveyTreeIds.Surface)), Is.EqualTo("40%"));
        Assert.That(SurveyProgressTree.StatusLine(Node(tree, SurveyTreeIds.Unsurveyed)), Is.Empty);
    }

    static (Vector2 Min, Vector2 Max) LabelBox(SurveyProgressTree.PlacedNode n)
    {
        var min = n.LabelPos;
        var max = n.LabelPos + n.LabelSize;
        if (n.StatusSize.X > 0 || n.StatusSize.Y > 0)
        {
            min = new Vector2(MathF.Min(min.X, n.StatusPos.X), MathF.Min(min.Y, n.StatusPos.Y));
            max = new Vector2(MathF.Max(max.X, n.StatusPos.X + n.StatusSize.X),
                MathF.Max(max.Y, n.StatusPos.Y + n.StatusSize.Y));
        }
        return (min, max);
    }

    static bool Intersects((Vector2 Min, Vector2 Max) a, (Vector2 Min, Vector2 Max) b)
        => a.Min.X < b.Max.X - 0.5f && a.Max.X > b.Min.X + 0.5f
           && a.Min.Y < b.Max.Y - 0.5f && a.Max.Y > b.Min.Y + 0.5f;

    static bool IntersectsCircle((Vector2 Min, Vector2 Max) box, Vector2 center, float radius)
    {
        float x = Math.Clamp(center.X, box.Min.X, box.Max.X);
        float y = Math.Clamp(center.Y, box.Min.Y, box.Max.Y);
        float dx = center.X - x;
        float dy = center.Y - y;
        return dx * dx + dy * dy < radius * radius;
    }
}

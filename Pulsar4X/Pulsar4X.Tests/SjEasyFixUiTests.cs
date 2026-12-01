using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

[TestFixture]
public class SjEasyFixUiTests
{
    [Test]
    public void CommanderNameTooltip_ShowsRankAndAssignment()
    {
        var assigned = new CommanderSnapshot(1, "Jane Doe", CommanderKind.Navy, true, 0, 0, DateTime.UnixEpoch)
        {
            Rank = 4,
            RankName = "Captain",
            AssignmentName = "Earth Colony",
        };
        Assert.That(CommanderWindow.NameTooltipText(assigned), Is.EqualTo("Captain\nEarth Colony"));

        var unassigned = assigned with { AssignmentName = null, RankName = null, Rank = 2 };
        Assert.That(CommanderWindow.NameTooltipText(unassigned), Is.EqualTo("Rank 2\nUnassigned"));
    }

    [Test]
    public void EntityCard_PrefersAnAlreadyOpenCardForTheSameBody()
    {
        var same = new EntityCard("a", 10, "sol");
        same.SetActive(true);
        var other = new EntityCard("b", 11, "sol");
        other.SetActive(true);
        var idle = new EntityCard("c", 12, "sol");

        Assert.That(EntityCardExtensions.PreferExistingCard(new[] { idle, other, same }, 10, "sol"), Is.SameAs(same));
        Assert.That(EntityCardExtensions.PreferExistingCard(new[] { idle, other }, 99, "sol"), Is.SameAs(other),
            "an already-open card is reused for a different body");
        Assert.That(EntityCardExtensions.PreferExistingCard(new[] { idle }, 99, "sol"), Is.SameAs(idle));
        Assert.That(EntityCardExtensions.PreferExistingCard(Array.Empty<EntityCard>(), 1, "sol"), Is.Null);
    }

    [Test]
    public void MapIcons_StayClickableWhenTheLabelIsHidden()
    {
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: false, isLabel: false, labelShown: false), Is.False);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: false, isLabel: true, labelShown: true), Is.False);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: true, labelShown: false), Is.False);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: true, labelShown: true), Is.True);
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: false, labelShown: false), Is.True,
            "body icons stay enabled when the name is hidden");
        Assert.That(SystemMapIcons.InteractableEnabled(viewPrefAllows: true, isLabel: false, labelShown: true), Is.True);
    }

    [Test]
    public void AsteroidOutline_ClosesAndScanlineFillsASquare()
    {
        var open = new[]
        {
            new Vector2 { X = 0, Y = 0 },
            new Vector2 { X = 10, Y = 0 },
            new Vector2 { X = 10, Y = 10 },
            new Vector2 { X = 0, Y = 10 },
            new Vector2 { X = 1, Y = 1 }, // not yet closed
        };
        AsteroidShape.ClosePath(open);
        Assert.That(open[^1].X, Is.EqualTo(open[0].X));
        Assert.That(open[^1].Y, Is.EqualTo(open[0].Y));
        Assert.That(AsteroidShape.VertexCount(open), Is.EqualTo(4));

        var square = new[]
        {
            new Vector2 { X = 0, Y = 0 },
            new Vector2 { X = 10, Y = 0 },
            new Vector2 { X = 10, Y = 10 },
            new Vector2 { X = 0, Y = 10 },
            new Vector2 { X = 0, Y = 0 },
        };
        var xs = new List<double>();
        AsteroidShape.ScanlineCrossings(square, AsteroidShape.VertexCount(square), 5, xs);
        Assert.That(xs, Is.EqualTo(new[] { 0.0, 10.0 }));
    }

    [Test]
    public void AsteroidJag_PullsTowardCenterAndCloses()
    {
        var points = new[]
        {
            new Vector2 { X = 0, Y = 100 },
            new Vector2 { X = 100, Y = 0 },
            new Vector2 { X = 0, Y = -100 },
            new Vector2 { X = -100, Y = 0 },
            new Vector2 { X = 0, Y = 100 },
        };
        AsteroidShape.JagTowardCenterAndClose(points, segmentCount: 4, pullAmount: () => 20);
        Assert.That(points[0].Y, Is.EqualTo(80).Within(0.001), "even vertices move toward the origin");
        Assert.That(points[1].X, Is.EqualTo(100).Within(0.001), "odd vertices stay put");
        Assert.That(points[^1].X, Is.EqualTo(points[0].X));
        Assert.That(points[^1].Y, Is.EqualTo(points[0].Y));
    }

    [Test]
    public void MeasureClick_IgnoresAPanSizedDrag()
    {
        Assert.That(DistanceRuler.IsClickNotDrag(0, 0), Is.True);
        Assert.That(DistanceRuler.IsClickNotDrag(3, 3), Is.True);
        Assert.That(DistanceRuler.IsClickNotDrag(5, 0), Is.True, "on the threshold still counts as a click");
        Assert.That(DistanceRuler.IsClickNotDrag(6, 0), Is.False);
        Assert.That(DistanceRuler.IsClickNotDrag(4, 4), Is.False, "4-4 is past a 5 px radius");
    }

    [Test]
    public void ShipDesignActionsColumn_FitsThreeButtons()
    {
        Assert.That(ShipDesignUi.ActionsColumnWidth(20, 4, 2), Is.EqualTo(20 * 3 + 4 * 2 + 2 * 2));
    }
}

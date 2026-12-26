using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Fleet window Orders tab: the queue and the work pane (<see cref="OrdersLayoutUi"/>). The queue used to fold to a strip while an
/// order was edited; now nothing the work pane shows changes its size.
/// </summary>
[TestFixture]
public class OrdersLayoutUiTests
{
    const float Spacing = 8f;

    [TestCase(416f, 230f)]
    [TestCase(859f, 700f)]
    [TestCase(860f, 700f)]
    [TestCase(1700f, 1080f)]
    public void OpeningAnOrderNeverChangesTheQueue(float width, float height)
    {
        var layout = new OrdersLayoutUi();
        var atTheList = layout.Panes(width, height, Spacing);

        layout.BeginEditing();
        Assert.That(layout.Editing, Is.True);
        Assert.That(layout.Panes(width, height, Spacing), Is.EqualTo(atTheList));

        layout.OnOrderExecuted();
        Assert.That(layout.Panes(width, height, Spacing), Is.EqualTo(atTheList));
    }

    [Test]
    public void ANarrowTabStacksThePanesAtFullWidth()
    {
        var panes = new OrdersLayoutUi().Panes(500f, 600f, Spacing);

        Assert.That(panes.SideBySide, Is.False);
        Assert.That(panes.QueueWidth, Is.EqualTo(500f));
        Assert.That(panes.WorkWidth, Is.EqualTo(500f));
        Assert.That(panes.QueueMaxHeight, Is.EqualTo(600f * OrdersLayoutUi.QueueHeightShare).Within(0.01f));
    }

    [Test]
    public void AShortTabStillGivesTheQueueItsHeadingAndARow()
        => Assert.That(new OrdersLayoutUi().Panes(416f, 120f, Spacing).QueueMaxHeight, Is.EqualTo(OrdersLayoutUi.QueueMinHeight));

    [TestCase(860f)]
    [TestCase(1200f)]
    [TestCase(3000f)]
    public void AWideTabPutsTheQueueBesideTheWork(float width)
    {
        var panes = new OrdersLayoutUi().Panes(width, 600f, Spacing);

        Assert.That(panes.SideBySide, Is.True);
        Assert.That(panes.QueueWidth, Is.InRange(OrdersLayoutUi.QueueMinWidth, OrdersLayoutUi.QueueLimitWidth));
        Assert.That(panes.WorkWidth, Is.GreaterThan(panes.QueueWidth));
        Assert.That(panes.QueueWidth + panes.WorkWidth + Spacing, Is.EqualTo(width).Within(0.01f));
    }

    [Test]
    public void BackAndSendReturnToTheList()
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();
        layout.Reset();
        Assert.That(layout.Editing, Is.False);

        layout.BeginEditing();
        layout.OnOrderExecuted();
        Assert.That(layout.Editing, Is.False);
    }

    [Test]
    public void TheSameUnitKeepsItsOrderOpenAndAnotherStartsAtTheList()
    {
        var layout = new OrdersLayoutUi();
        layout.Follow(10);
        layout.BeginEditing();
        layout.Follow(10);
        Assert.That(layout.Editing, Is.True);

        layout.Follow(11);
        Assert.That(layout.Editing, Is.False);

        layout.BeginEditing();
        layout.Follow(null);
        Assert.That(layout.Editing, Is.False);
    }

    [Test]
    public void ATabWithNoRoomNeverGivesANegativePane()
    {
        var panes = new OrdersLayoutUi().Panes(-5f, -5f, Spacing);

        Assert.That(panes.QueueWidth, Is.GreaterThanOrEqualTo(0f));
        Assert.That(panes.WorkWidth, Is.GreaterThanOrEqualTo(0f));
    }
}

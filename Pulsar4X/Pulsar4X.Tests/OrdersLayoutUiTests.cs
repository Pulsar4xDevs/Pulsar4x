using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Fleet window Orders tab: the order queue folds into a left drawer while an order is edited (<see cref="OrdersLayoutUi"/>).
/// </summary>
[TestFixture]
public class OrdersLayoutUiTests
{
    const float Width = 1000f;
    const float Strip = 30f;
    const float Spacing = 8f;

    [Test]
    public void NormalLayoutIsThreeThirds()
    {
        var layout = new OrdersLayoutUi();

        var c = layout.Columns(Width, Strip, Spacing);

        Assert.That(c.Mode, Is.EqualTo(OrdersDrawerMode.Open));
        Assert.That(c.Queue, Is.EqualTo(330f).Within(0.01f));
        Assert.That(c.Choices, Is.EqualTo(330f).Within(0.01f));
        Assert.That(c.Editor, Is.EqualTo(320f).Within(0.01f));
    }

    [Test]
    public void EditingCollapsesQueueToStripAndWidensEditor()
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();

        var c = layout.Columns(Width, Strip, Spacing);

        Assert.That(c.Mode, Is.EqualTo(OrdersDrawerMode.Collapsed));
        Assert.That(c.Queue, Is.EqualTo(Strip));
        Assert.That(c.Choices, Is.EqualTo(250f).Within(0.01f));
        Assert.That(c.Editor, Is.EqualTo(Width - Strip - 250f - 2 * Spacing).Within(0.01f));
        Assert.That(c.Editor, Is.GreaterThan(new OrdersLayoutUi().Columns(Width, Strip, Spacing).Editor * 2));
    }

    [Test]
    public void ToggleOpensDrawerToPeekAndClosesAgain()
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();

        layout.ToggleDrawer();
        var peek = layout.Columns(Width, Strip, Spacing);
        Assert.That(peek.Mode, Is.EqualTo(OrdersDrawerMode.Peek));
        Assert.That(layout.Editing, Is.True);
        Assert.That(peek.Queue, Is.EqualTo(300f).Within(0.01f));
        Assert.That(peek.Queue + peek.Choices + peek.Editor + 2 * Spacing, Is.EqualTo(Width).Within(0.01f));
        Assert.That(peek.Editor, Is.GreaterThan(Width * OrdersLayoutUi.ThirdShare));

        layout.ToggleDrawer();
        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Collapsed));
    }

    [Test]
    public void ToggleDoesNothingWhenNotEditing()
    {
        var layout = new OrdersLayoutUi();

        layout.ToggleDrawer();

        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Open));
        Assert.That(layout.DrawerOpen, Is.False);
    }

    [Test]
    public void PickingAnotherOrderWhilePeekingClosesTheDrawer()
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();
        layout.ToggleDrawer();

        layout.BeginEditing();

        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Collapsed));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BackRestoresNormalLayout(bool peeking)
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();
        if (peeking)
            layout.ToggleDrawer();

        layout.Reset();

        Assert.That(layout.Editing, Is.False);
        Assert.That(layout.DrawerOpen, Is.False);
        Assert.That(layout.Columns(Width, Strip, Spacing), Is.EqualTo(new OrdersLayoutUi().Columns(Width, Strip, Spacing)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExecuteRestoresNormalLayout(bool peeking)
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();
        if (peeking)
            layout.ToggleDrawer();
        Assert.That(layout.Mode, Is.Not.EqualTo(OrdersDrawerMode.Open));

        layout.OnOrderExecuted();

        Assert.That(layout.Editing, Is.False);
        Assert.That(layout.DrawerOpen, Is.False);
        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Open));
        Assert.That(layout.Columns(Width, Strip, Spacing), Is.EqualTo(new OrdersLayoutUi().Columns(Width, Strip, Spacing)));

        // Picking the next order type collapses the queue again as usual.
        layout.BeginEditing();
        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Collapsed));
    }

    [Test]
    public void SameSubjectKeepsEditingAnotherResets()
    {
        var layout = new OrdersLayoutUi();
        layout.Follow(10);
        layout.BeginEditing();
        layout.ToggleDrawer();

        layout.Follow(10);
        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Peek));

        layout.Follow(11);
        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Open));

        layout.BeginEditing();
        layout.Follow(null);
        Assert.That(layout.Mode, Is.EqualTo(OrdersDrawerMode.Open));
    }

    [Test]
    public void NarrowTabNeverGivesNegativeEditor()
    {
        var layout = new OrdersLayoutUi();
        layout.BeginEditing();

        var c = layout.Columns(20f, Strip, Spacing);

        Assert.That(c.Editor, Is.GreaterThanOrEqualTo(0f));
    }
}

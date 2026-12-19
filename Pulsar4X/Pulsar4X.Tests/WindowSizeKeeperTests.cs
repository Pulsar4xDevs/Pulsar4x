using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// The Ship Design window's size over an app minimise and restore, an ImGui collapse, and a smaller app window
/// (<see cref="WindowSizeKeeper"/>). Frames are simulated the way Dear ImGui applies SetNextWindowSize and the size constraints
/// in Begin: ImClamp (min first, then max, so a 0x0 max wins) and then the style's 32x32 minimum.
/// </summary>
[TestFixture]
public class WindowSizeKeeperTests
{
    static readonly Vector2 WorkPos = new(0, 20);
    static readonly Vector2 Big = new(1920, 1060);
    static readonly Vector2 Minimised = Vector2.Zero;

    /// <summary>A window as ImGui keeps it: SizeFull, its position and whether it is collapsed.</summary>
    sealed class SimWindow
    {
        public Vector2 Size;
        public Vector2 Pos;
        public bool Collapsed;
    }

    static float ImClamp(float v, float min, float max) => v < min ? min : v > max ? max : v;

    static Vector2 ApplyConstraints(Vector2 size, Vector2 min, Vector2 max)
        => Vector2.Max(new Vector2(ImClamp(size.X, min.X, max.X), ImClamp(size.Y, min.Y, max.Y)), new Vector2(32, 32));

    /// <summary>One frame of the designer's DisplayWindow, with the keeper.</summary>
    static void Frame(SimWindow w, WindowSizeKeeper keeper, Vector2 work, Vector2? userResize = null)
    {
        var fit = WindowSizeKeeper.IsDegenerate(work) ? ShipDesignWindow.PreferredDesignerSize : ShipDesignWindow.FitDesignerSize(work, ShipDesignWindow.SelectorWidth);
        var plan = keeper.Before(WorkPos, work, ShipDesignWindow.MinDesignerSize(fit));
        if (plan.Size is { } s)
            w.Size = s;
        if (plan.Pos is { } p)
            w.Pos = p;
        if (userResize is { } r)
            w.Size = r;
        if (plan.Constrain)
            w.Size = ApplyConstraints(w.Size, plan.Min, plan.Max);
        if (!w.Collapsed)
            keeper.After(w.Pos, w.Size);
    }

    /// <summary>One frame as the designer did it before: constraints from the viewport every frame, even at 0x0.</summary>
    static void OldFrame(SimWindow w, Vector2 work)
    {
        var fit = ShipDesignWindow.FitDesignerSize(work, ShipDesignWindow.SelectorWidth);
        w.Size = ApplyConstraints(w.Size, ShipDesignWindow.MinDesignerSize(fit), work);
    }

    static SimWindow Opened(WindowSizeKeeper keeper, Vector2 work)
    {
        var w = new SimWindow { Size = ShipDesignWindow.FitDesignerSize(work, ShipDesignWindow.SelectorWidth), Pos = WorkPos + new Vector2(8, 48) };
        Frame(w, keeper, work);
        return w;
    }

    [Test]
    public void TheOldWay_Minimising_ShrankTheDesigner()
    {
        var w = new SimWindow { Size = new Vector2(1350, 825) };
        OldFrame(w, Big);
        OldFrame(w, Minimised);
        OldFrame(w, Big);
        Assert.That(w.Size, Is.EqualTo(new Vector2(640, 400)), "the bug: a 0x0 maximum clamps the window, and restore leaves it small");
    }

    [Test]
    public void ANormalViewport_KeepsTheConstraints()
    {
        var keeper = new WindowSizeKeeper();
        var plan = keeper.Before(WorkPos, Big, new Vector2(640, 400));
        Assert.That(plan.Constrain, Is.True);
        Assert.That(plan.Min, Is.EqualTo(new Vector2(640, 400)));
        Assert.That(plan.Max, Is.EqualTo(Big));
        Assert.That(plan.Size, Is.Null, "nothing is set before the window has been seen");
    }

    [TestCase(0f, 0f)]
    [TestCase(1f, 1f)]
    [TestCase(1920f, 0f)]
    public void ADegenerateViewport_SetsNoConstraintsAndNoSize(float x, float y)
    {
        var keeper = new WindowSizeKeeper();
        Opened(keeper, Big);
        var plan = keeper.Before(WorkPos, new Vector2(x, y), new Vector2(320, 240));
        Assert.That(plan.Constrain, Is.False);
        Assert.That(plan.Size, Is.Null);
        Assert.That(plan.Pos, Is.Null);
    }

    [Test]
    public void MinimiseAndRestore_KeepsTheSize()
    {
        var keeper = new WindowSizeKeeper();
        var w = Opened(keeper, Big);
        var before = w.Size;
        var pos = w.Pos;
        Assert.That(before, Is.EqualTo(new Vector2(1350, 825)));
        for (int i = 0; i < 30; i++)
            Frame(w, keeper, Minimised);
        Assert.That(w.Size, Is.EqualTo(before), "while minimised");
        Assert.That(keeper.Wanted, Is.EqualTo(before), "nothing seen while minimised is remembered");
        Frame(w, keeper, Big);
        Frame(w, keeper, Big);
        Assert.That(w.Size, Is.EqualTo(before), "after restore");
        Assert.That(w.Pos, Is.EqualTo(pos), "restore to the same size does not move it");
    }

    [Test]
    public void APlayerChosenSize_SurvivesMinimiseAndRestore()
    {
        var keeper = new WindowSizeKeeper();
        var w = Opened(keeper, Big);
        Frame(w, keeper, Big, userResize: new Vector2(1100, 700));
        Frame(w, keeper, Big);
        Assert.That(keeper.Wanted, Is.EqualTo(new Vector2(1100, 700)));
        Frame(w, keeper, Minimised);
        Frame(w, keeper, Big);
        Assert.That(w.Size, Is.EqualTo(new Vector2(1100, 700)));
    }

    [Test]
    public void EvenIfImGuiShrankItWhileMinimised_RestoreBringsBackTheSize()
    {
        var keeper = new WindowSizeKeeper();
        var w = Opened(keeper, Big);
        Frame(w, keeper, Minimised);
        w.Size = new Vector2(32, 32); // as if something else clamped it while the viewport was 0x0
        Frame(w, keeper, Minimised);
        Frame(w, keeper, Big);
        Assert.That(w.Size, Is.EqualTo(new Vector2(1350, 825)));
    }

    [Test]
    public void CollapseAndExpand_KeepsTheSize()
    {
        var keeper = new WindowSizeKeeper();
        var w = Opened(keeper, Big);
        w.Collapsed = true;
        for (int i = 0; i < 5; i++)
            Frame(w, keeper, Big);
        Frame(w, keeper, Minimised);
        Frame(w, keeper, Big);
        w.Collapsed = false;
        Frame(w, keeper, Big);
        Assert.That(w.Size, Is.EqualTo(new Vector2(1350, 825)));
    }

    [Test]
    public void ASmallerRealViewport_StillClamps_KeepsTheWindowOnScreen_AndGrowsBackAfter()
    {
        var keeper = new WindowSizeKeeper();
        var w = Opened(keeper, Big);
        var small = new Vector2(1024, 620);
        Frame(w, keeper, small);
        Frame(w, keeper, small);
        Assert.That(w.Size.X, Is.LessThanOrEqualTo(small.X));
        Assert.That(w.Size.Y, Is.LessThanOrEqualTo(small.Y));
        Assert.That(w.Size.X, Is.GreaterThanOrEqualTo(640f));
        Assert.That(w.Size.Y, Is.GreaterThanOrEqualTo(400f));
        Assert.That(w.Pos.X + w.Size.X, Is.LessThanOrEqualTo(WorkPos.X + small.X + 0.5f), "right edge on screen");
        Assert.That(w.Pos.Y + w.Size.Y, Is.LessThanOrEqualTo(WorkPos.Y + small.Y + 0.5f), "bottom edge on screen");
        Assert.That(w.Pos.X, Is.GreaterThanOrEqualTo(WorkPos.X));
        Assert.That(w.Pos.Y, Is.GreaterThanOrEqualTo(WorkPos.Y));
        Assert.That(keeper.Wanted, Is.EqualTo(new Vector2(1350, 825)), "the clamp is not taken for the player's choice");

        Frame(w, keeper, Big);
        Frame(w, keeper, Big);
        Assert.That(w.Size, Is.EqualTo(new Vector2(1350, 825)), "grows back when the app window is big again");
    }

    [Test]
    public void ResizingInTheSmallerViewport_IsThePlayersNewChoice()
    {
        var keeper = new WindowSizeKeeper();
        var w = Opened(keeper, Big);
        var small = new Vector2(1024, 620);
        Frame(w, keeper, small);
        Frame(w, keeper, small, userResize: new Vector2(800, 500));
        Frame(w, keeper, Big);
        Assert.That(w.Size, Is.EqualTo(new Vector2(800, 500)));
    }

    [Test]
    public void AViewportSmallerThanTheMinimum_GivesTheViewportSize()
    {
        var keeper = new WindowSizeKeeper();
        Opened(keeper, Big);
        var plan = keeper.Before(WorkPos, new Vector2(500, 300), new Vector2(640, 400));
        Assert.That(plan.Min, Is.EqualTo(new Vector2(500, 300)));
        Assert.That(plan.Size, Is.EqualTo(new Vector2(500, 300)));
    }
}

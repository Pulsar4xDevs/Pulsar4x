using System;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// The smooth zoom of the Component Designer's detail preview and the Missile Designer's stack canvas: the log-space easing
/// (<see cref="PreviewZoomAnimator"/>), the grid crossfade, and centring the missile stack at an eased scale.
/// </summary>
[TestFixture]
public class ComponentDetailPreviewZoomTests
{
    const double Dt = 1.0 / 60;

    [Test]
    public void FirstFrameSnapsToTheTarget()
    {
        var zoom = new PreviewZoomAnimator();
        Assert.That(zoom.Update(new object(), 5, Dt, 10), Is.EqualTo(5));
    }

    [Test]
    public void AnotherKeySnapsInsteadOfSweeping()
    {
        var zoom = new PreviewZoomAnimator();
        var a = new object();
        var b = new object();
        zoom.Update(a, 2, Dt, 1);
        Assert.That(zoom.Update(b, 50, Dt, 2), Is.EqualTo(50), "a new component opens at its own scale");
        Assert.That(zoom.Update(a, 2, Dt, 3), Is.EqualTo(2), "and switching back snaps too");
    }

    [Test]
    public void AMissedFrameSnaps()
    {
        var zoom = new PreviewZoomAnimator();
        var key = new object();
        zoom.Update(key, 2, Dt, 1);
        Assert.That(zoom.Update(key, 5, Dt, 9), Is.EqualTo(5), "window closed and reopened: no sweep from the old scale");
    }

    [Test]
    public void SameKeyEasesMonotonicallyInLogSpaceAndSettlesExactly()
    {
        var zoom = new PreviewZoomAnimator();
        var key = new object();
        zoom.Update(key, 2, Dt, 0);
        double previous = 2;
        double firstStep = zoom.Update(key, 5, Dt, 1);
        Assert.That(firstStep, Is.GreaterThan(2).And.LessThan(5), "the first frame moves part way");
        double expected = Math.Exp(Math.Log(2) + (Math.Log(5) - Math.Log(2)) * (1 - Math.Exp(-Dt / PreviewZoomAnimator.TauS)));
        Assert.That(firstStep, Is.EqualTo(expected).Within(1e-12), "eased in log space");
        previous = firstStep;
        int frame = 2;
        for (; frame < 200; frame++)
        {
            double next = zoom.Update(key, 5, Dt, frame);
            Assert.That(next, Is.GreaterThanOrEqualTo(previous));
            Assert.That(next, Is.LessThanOrEqualTo(5));
            previous = next;
            if (next == 5)
                break;
        }
        Assert.That(previous, Is.EqualTo(5), "snaps exactly onto the target");
        Assert.That(frame * Dt, Is.LessThan(1.0), "settles in well under a second");
    }

    [Test]
    public void ZoomingInAndOutTakeTheSameTime()
    {
        double up = PreviewZoomAnimator.Ease(2, 4, Dt);
        double down = PreviewZoomAnimator.Ease(4, 2, Dt);
        Assert.That(up / 2, Is.EqualTo(4 / down).Within(1e-12));
    }

    [Test]
    public void ALongFrameIsClamped()
    {
        double stalled = PreviewZoomAnimator.Ease(1, 10, 5.0);
        double clamped = PreviewZoomAnimator.Ease(1, 10, PreviewZoomAnimator.MaxStepS);
        Assert.That(stalled, Is.EqualTo(clamped), "an alt-tab stall moves no further than the clamp");
        Assert.That(stalled, Is.LessThan(10));
        Assert.That(PreviewZoomAnimator.Ease(1, 10, double.NaN), Is.EqualTo(1), "a bad frame time does not move");
        Assert.That(PreviewZoomAnimator.Ease(1, 10, -1), Is.EqualTo(1));
    }

    [Test]
    public void SameFrameDoesNotStepTwice()
    {
        var zoom = new PreviewZoomAnimator();
        var key = new object();
        zoom.Update(key, 2, Dt, 0);
        double once = zoom.Update(key, 5, Dt, 1);
        Assert.That(zoom.Update(key, 5, Dt, 1), Is.EqualTo(once));
    }

    [Test]
    public void BadTargetIsPassedThroughAndLeavesTheState()
    {
        var zoom = new PreviewZoomAnimator();
        var key = new object();
        zoom.Update(key, 3, Dt, 0);
        Assert.That(zoom.Update(key, double.NaN, Dt, 1), Is.NaN);
        Assert.That(zoom.Displayed, Is.EqualTo(3));
    }

    [Test]
    public void GridAtAReferenceSpanIsThePlainGrid()
    {
        foreach (double span in new[] { 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100 })
        {
            var fade = ComponentDetailPreviewMath.GridFadeFor(span);
            Assert.That(fade.CoarseAlpha, Is.EqualTo(0), $"span {span}");
            Assert.That(fade.FineStepM, Is.EqualTo(ComponentDetailPreviewMath.GridStepM(span)).Within(1e-9 * span), $"span {span}");
            Assert.That(fade.LabelStepM, Is.EqualTo(fade.FineStepM));
        }
    }

    [Test]
    public void GridCrossfadesSmoothlyBetweenSteps()
    {
        // Zooming from a 2 m span out to 5 m: a 0.2 m grid fades into a 0.5 m one, monotonically, with no jump.
        double previousAlpha = -1;
        for (int i = 0; i < 100; i++)
        {
            double span = Math.Exp(Math.Log(2) + (Math.Log(5) - Math.Log(2)) * i / 100.0);
            var fade = ComponentDetailPreviewMath.GridFadeFor(span);
            Assert.That(fade.FineStepM, Is.EqualTo(0.2).Within(1e-12));
            Assert.That(fade.CoarseStepM, Is.EqualTo(0.5).Within(1e-12));
            Assert.That(fade.CoarseAlpha, Is.GreaterThanOrEqualTo(previousAlpha));
            Assert.That(fade.CoarseAlpha + fade.FineAlpha, Is.EqualTo(1).Within(1e-12));
            if (previousAlpha >= 0)
                Assert.That(fade.CoarseAlpha - previousAlpha, Is.LessThan(0.02), "no jump");
            previousAlpha = fade.CoarseAlpha;
        }
        Assert.That(previousAlpha, Is.GreaterThan(0.98), "nearly all coarse just before the next step");
        var halfway = ComponentDetailPreviewMath.GridFadeFor(Math.Sqrt(2 * 5));
        Assert.That(halfway.CoarseAlpha, Is.EqualTo(0.5).Within(1e-9), "halfway in log space is half faded");
    }

    [Test]
    public void GridStepsUpAcrossEveryDecade()
    {
        var small = ComponentDetailPreviewMath.GridFadeFor(1.5);
        Assert.That(small.FineStepM, Is.EqualTo(0.1).Within(1e-12));
        Assert.That(small.CoarseStepM, Is.EqualTo(0.2).Within(1e-12));
        var decade = ComponentDetailPreviewMath.GridFadeFor(7);
        Assert.That(decade.FineStepM, Is.EqualTo(0.5).Within(1e-12));
        Assert.That(decade.CoarseStepM, Is.EqualTo(1).Within(1e-12));
        var bad = ComponentDetailPreviewMath.GridFadeFor(0);
        Assert.That(bad.CoarseAlpha, Is.EqualTo(0));
        Assert.That(bad.FineStepM, Is.GreaterThan(0));
    }

    [Test]
    public void MissileStackCentresAtAnEasedScale()
    {
        var bounds = RectM.FromMinMax(0, -0.25, 4, 0.25);
        var origin = new Vector2(10, 20);
        var size = new Vector2(400, 200);
        var fit = ShipLayoutView.Fit(bounds, origin, size, 30f);
        Assert.That(ShipLayoutView.Centre(bounds, origin, size, fit.Scale), Is.EqualTo(fit), "at the fitted scale it is the fit");

        var eased = ShipLayoutView.Centre(bounds, origin, size, fit.Scale * 0.5f);
        var nose = eased.ToScreen(bounds.MaxX, 0);
        var tail = eased.ToScreen(bounds.MinX, 0);
        Assert.That((nose.X + tail.X) / 2, Is.EqualTo(origin.X + size.X / 2).Within(1e-3), "stays centred while it zooms");
        Assert.That(tail.X - nose.X, Is.EqualTo(4 * fit.Scale * 0.5f).Within(1e-3));
    }
}

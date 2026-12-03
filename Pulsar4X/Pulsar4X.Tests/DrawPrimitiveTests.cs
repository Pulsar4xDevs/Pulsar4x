using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Viewport clipping for map line drawing. SDL.RenderLine locks the window when an
/// endpoint is far outside it; <see cref="DrawPrimitive.TryClipLine"/> is what keeps
/// the system-map orbit drawer safe at deep zoom (including a manual scroll-in).
/// </summary>
[TestFixture]
public class DrawPrimitiveTests
{
    const double ViewW = 1280;
    const double ViewH = 720;

    [Test]
    public void TryClipLine_KeepsAWindowCrossingSegment()
    {
        double x1 = -10, y1 = 100, x2 = 200, y2 = 100;
        Assert.That(DrawPrimitive.TryClipLine(ref x1, ref y1, ref x2, ref y2, ViewW, ViewH), Is.True);
        Assert.That(x1, Is.EqualTo(0).Within(1e-6));
        Assert.That(x2, Is.EqualTo(200).Within(1e-6));
        Assert.That(y1, Is.EqualTo(100).Within(1e-6));
        Assert.That(y2, Is.EqualTo(100).Within(1e-6));
    }

    [Test]
    public void TryClipLine_RejectsASegmentWhollyOffScreen()
    {
        double x1 = -100, y1 = -100, x2 = -50, y2 = -50;
        Assert.That(DrawPrimitive.TryClipLine(ref x1, ref y1, ref x2, ref y2, ViewW, ViewH), Is.False);
    }

    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    public void TryClipLine_RejectsNonFiniteEndpoints(double bad)
    {
        double x1 = bad, y1 = 0, x2 = 10, y2 = 10;
        Assert.That(DrawPrimitive.TryClipLine(ref x1, ref y1, ref x2, ref y2, ViewW, ViewH), Is.False);
    }

    [Test]
    public void TryClipLine_ClipsATenMillionPixelPerAuOrbitChord()
    {
        // The old 8×-asteroid-radius zoom is about 10 million px/AU. A main-belt orbit
        // then has endpoints tens of millions of pixels from the window; clipping must
        // still return a finite piece on the viewport, which is what SDL can draw.
        double x1 = -25_000_000, y1 = 360, x2 = 25_000_000, y2 = 360;
        Assert.That(DrawPrimitive.TryClipLine(ref x1, ref y1, ref x2, ref y2, ViewW, ViewH), Is.True);
        Assert.That(x1, Is.EqualTo(0).Within(1e-3));
        Assert.That(x2, Is.EqualTo(ViewW).Within(1e-3));
        Assert.That(y1, Is.EqualTo(360).Within(1e-3));
        Assert.That(y2, Is.EqualTo(360).Within(1e-3));
        Assert.That(double.IsFinite(x1) && double.IsFinite(x2) && double.IsFinite(y1) && double.IsFinite(y2));
    }

    [Test]
    public void TryClipLine_ClipsACameraMaxZoomTwoAuChord()
    {
        // Camera.MaxZoomLevel is ~1 px/metre. A gravitational anomaly sits on a 2 AU ring,
        // so a sun-centred orbit chord is about 3e11 px off the window.
        double auPx = Camera.MaxZoomLevel * 2;
        double x1 = -auPx, y1 = 360, x2 = auPx, y2 = 360;
        Assert.That(DrawPrimitive.TryClipLine(ref x1, ref y1, ref x2, ref y2, ViewW, ViewH), Is.True);
        Assert.That(x1, Is.EqualTo(0).Within(1e-3));
        Assert.That(x2, Is.EqualTo(ViewW).Within(1e-3));
        Assert.That(y1, Is.EqualTo(360).Within(1e-3));
        Assert.That(y2, Is.EqualTo(360).Within(1e-3));
    }
}

public class CameraSaturateTests
{
    [Test]
    public void SaturateToInt_DoesNotWrapPastTheIntRange()
    {
        // Unchecked (int) of these values is implementation-defined; saturation keeps
        // off-screen bodies off-screen at Camera.MaxZoomLevel instead of wrapping in.
        Assert.That(Camera.SaturateToInt(2.99e11), Is.EqualTo(int.MaxValue));
        Assert.That(Camera.SaturateToInt(-2.99e11), Is.EqualTo(int.MinValue));
        Assert.That(Camera.SaturateToInt(double.PositiveInfinity), Is.EqualTo(0));
        Assert.That(Camera.SaturateToInt(double.NaN), Is.EqualTo(0));
        Assert.That(Camera.SaturateToInt(640.9), Is.EqualTo(640));
        Assert.That(Camera.SaturateToInt(-2.2), Is.EqualTo(-2));
    }
}

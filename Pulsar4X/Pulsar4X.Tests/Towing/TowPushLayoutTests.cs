using System;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests.Towing;

[TestFixture]
public class TowPushLayoutTests
{
    [Test]
    [Category("FastCheck")]
    public void DockedPosition_PlacesTowedHullAheadOfTugNoseAlongHeading()
    {
        // Tug outline: nose at +12 m, stern at -10 m. Towed hull: nose at +25 m, stern at -20 m.
        double[] tugOutline = { 12, 0, -10, 4, -10, -4 };
        double[] towedOutline = { 25, 0, -20, 8, -20, -8 };
        var tugPos = new Vector3(1000, 2000, 0);

        // Expected separation: 12 (tug nose) + 20 (towed stern) + 1.5 (gap) = 33.5 m.
        Assert.That(TowPushLayout.SeparationM(tugOutline, 5, towedOutline, 10), Is.EqualTo(33.5).Within(1e-9));

        var atZero = TowPushLayout.DockedPositionM(tugPos, 0, tugOutline, 5, towedOutline, 10);
        Assert.That(atZero.X, Is.EqualTo(1033.5).Within(1e-6));
        Assert.That(atZero.Y, Is.EqualTo(2000.0).Within(1e-6));

        var atNorth = TowPushLayout.DockedPositionM(tugPos, Math.PI / 2, tugOutline, 5, towedOutline, 10);
        Assert.That(atNorth.X, Is.EqualTo(1000.0).Within(1e-6));
        Assert.That(atNorth.Y, Is.EqualTo(2033.5).Within(1e-6));
    }

    [Test]
    [Category("FastCheck")]
    public void DockedPosition_FallsBackToRadiiWhenOutlinesAreMissing()
    {
        var pos = TowPushLayout.DockedPositionM(new Vector3(0, 0, 0), Math.PI, null, 8, null, 15, gapM: 2.0);
        Assert.That(pos.X, Is.EqualTo(-25.0).Within(1e-6));
        Assert.That(pos.Y, Is.EqualTo(0.0).Within(1e-6));
    }
}

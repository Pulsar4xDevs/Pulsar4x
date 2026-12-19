using System;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Comets job: a comet's coma and tails on the map. Full near perihelion, fading out to nothing between 1.5 and 5 AU from the star;
/// the ion tail points straight away from the star, and the dust tail bends back against the comet's motion. Visual only.
/// </summary>
[TestFixture]
public class CometTailTests
{
    [Test]
    public void Activity_IsFullNearTheStar_AndGoneBeyondFiveAu()
    {
        Assert.That(CometTail.Activity(0.586), Is.EqualTo(1), "Halley at perihelion");
        Assert.That(CometTail.Activity(CometTail.FullActivityAu), Is.EqualTo(1));
        Assert.That(CometTail.Activity(CometTail.NoActivityAu), Is.EqualTo(0));
        Assert.That(CometTail.Activity(5.5), Is.EqualTo(0));
        Assert.That(CometTail.Activity(2.5), Is.GreaterThan(0.6), "2.5 AU: still most of it");
        Assert.That(CometTail.Activity(4.5), Is.LessThan(0.1), "4.5 AU: nearly gone");
        Assert.That(CometTail.Activity(35), Is.EqualTo(0), "Halley at aphelion");
        Assert.That(CometTail.Activity(double.PositiveInfinity), Is.EqualTo(0));
        double mid = CometTail.Activity(3.25);
        Assert.That(mid, Is.GreaterThan(0.2).And.LessThan(0.8), "halfway out, about half");
        double last = 1;
        for (double au = 0.5; au <= 5; au += 0.1)
        {
            double a = CometTail.Activity(au);
            Assert.That(a, Is.LessThanOrEqualTo(last), $"never grows going out ({au:0.0} AU)");
            last = a;
        }
    }

    [Test]
    public void TailsAndComa_AreLongestNearTheStar_AndNoneFarOut()
    {
        Assert.That(CometTail.IonTailLengthM(0.6), Is.EqualTo(Distance.AuToMt(CometTail.IonTailMaxAu)).Within(1));
        Assert.That(CometTail.DustTailLengthM(0.6), Is.EqualTo(Distance.AuToMt(CometTail.DustTailMaxAu)).Within(1));
        Assert.That(CometTail.ComaRadiusM(0.6), Is.EqualTo(CometTail.ComaMaxM).Within(1));
        Assert.That(CometTail.IonTailLengthM(2.5), Is.LessThan(CometTail.IonTailLengthM(1.5)));
        Assert.That(CometTail.DustTailLengthM(2.5), Is.LessThan(CometTail.IonTailLengthM(2.5)), "the dust tail is the shorter");
        Assert.That(CometTail.IonTailLengthM(5.5), Is.EqualTo(0));
        Assert.That(CometTail.DustTailLengthM(5.5), Is.EqualTo(0));
        Assert.That(CometTail.ComaRadiusM(5.5), Is.EqualTo(0));
    }

    [Test]
    public void IonTail_PointsStraightAwayFromTheStar()
    {
        var (x, y) = CometTail.IonDirection(3, 4, 0, 0);
        Assert.That(x, Is.EqualTo(0.6).Within(1e-12));
        Assert.That(y, Is.EqualTo(0.8).Within(1e-12));
        // A star off the origin, comet to its lower left: the tail runs further lower left.
        (x, y) = CometTail.IonDirection(-1e11, -1e11, 2e11, 2e11);
        Assert.That(x, Is.EqualTo(-Math.Sqrt(0.5)).Within(1e-12));
        Assert.That(y, Is.EqualTo(-Math.Sqrt(0.5)).Within(1e-12));
        Assert.That(CometTail.IonDirection(5, 5, 5, 5), Is.EqualTo((0.0, 0.0)), "on the star: no direction");
    }

    [Test]
    public void DustTail_BendsBackAgainstTheMotion()
    {
        // Comet on +X from the star: a prograde (anticlockwise) orbit moves it toward +Y, so the dust lags toward -Y.
        var away = (1.0, 0.0);
        Assert.That(CometTail.DustTrail(away, retrograde: false), Is.EqualTo((0.0, -1.0)));
        Assert.That(CometTail.DustTrail(away, retrograde: true), Is.EqualTo((0.0, 1.0)), "retrograde (Halley): the other way");
        var trail = CometTail.DustTrail((0.6, 0.8), false);
        Assert.That(trail.x * 0.6 + trail.y * 0.8, Is.EqualTo(0).Within(1e-12), "at right angles to the ion tail");
    }
}

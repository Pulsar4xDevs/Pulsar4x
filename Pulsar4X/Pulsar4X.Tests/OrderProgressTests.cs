using System;
using NUnit.Framework;
using Pulsar4X.Api;

namespace Pulsar4X.Tests;

/// <summary>Pure order-progress math. No ImGui and no game.</summary>
[TestFixture]
public class OrderProgressTests
{
    [Test]
    public void Fraction_ClampsToUnitInterval()
    {
        Assert.That(OrderProgress.Fraction(0, 10), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Fraction(5, 10), Is.EqualTo(0.5).Within(1e-12));
        Assert.That(OrderProgress.Fraction(10, 10), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(OrderProgress.Fraction(15, 10), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(OrderProgress.Fraction(-3, 10), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Fraction(0L, 4L), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Fraction(3L, 4L), Is.EqualTo(0.75).Within(1e-12));
    }

    [Test]
    public void Fraction_ZeroOrInvalidTotal_IsUnknown()
    {
        Assert.That(OrderProgress.Fraction(0, 0), Is.Null);
        Assert.That(OrderProgress.Fraction(5, 0), Is.Null);
        Assert.That(OrderProgress.Fraction(5, -2), Is.Null);
        Assert.That(OrderProgress.Fraction(1, double.NaN), Is.Null);
        Assert.That(OrderProgress.Fraction(1, double.PositiveInfinity), Is.Null);
        Assert.That(OrderProgress.Fraction(double.NaN, 10), Is.Null);
        Assert.That(OrderProgress.Fraction(double.PositiveInfinity, 10), Is.Null);
        Assert.That(OrderProgress.Fraction(1L, 0L), Is.Null);
    }

    [Test]
    public void Elapsed_UsesTheTimeWindow_OrUnknown()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddHours(10);
        Assert.That(OrderProgress.Elapsed(start, start, end), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Elapsed(start, start.AddHours(5), end), Is.EqualTo(0.5).Within(1e-12));
        Assert.That(OrderProgress.Elapsed(start, end, end), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(OrderProgress.Elapsed(start, end.AddHours(2), end), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(OrderProgress.Elapsed(start, start.AddHours(-1), end), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Elapsed(start, start, start), Is.Null);
        Assert.That(OrderProgress.Elapsed(end, start.AddHours(1), start), Is.Null);
    }

    [Test]
    public void Clamp01_PinsAndTreatsNonFiniteAsZero()
    {
        Assert.That(OrderProgress.Clamp01(0.25), Is.EqualTo(0.25).Within(1e-12));
        Assert.That(OrderProgress.Clamp01(-2), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Clamp01(2), Is.EqualTo(1.0).Within(1e-12));
        Assert.That(OrderProgress.Clamp01(double.NaN), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Clamp01(double.NegativeInfinity), Is.EqualTo(0.0).Within(1e-12));
        Assert.That(OrderProgress.Clamp01(double.PositiveInfinity), Is.EqualTo(0.0).Within(1e-12));
    }
}

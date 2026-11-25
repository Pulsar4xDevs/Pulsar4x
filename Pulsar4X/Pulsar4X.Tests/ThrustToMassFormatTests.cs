using System;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Client formatting for the ship-design thrust-to-mass (acceleration) figure. No ImGui and no game.</summary>
[TestFixture]
public class ThrustToMassFormatTests
{
    [Test]
    public void SmallValues_UseThreeSignificantFiguresInScientificNotation()
    {
        Assert.That(ThrustToMassFormat.Format(2.50e-4), Is.EqualTo("2.50e-4"));
        Assert.That(ThrustToMassFormat.Format(1.6e-4), Is.EqualTo("1.60e-4"));
        Assert.That(ThrustToMassFormat.Format(0.001), Is.EqualTo("1.00e-3"));
        Assert.That(ThrustToMassFormat.Format(0.0016), Is.EqualTo("1.60e-3"));
        Assert.That(ThrustToMassFormat.Format(0.009), Is.EqualTo("9.00e-3"));
        Assert.That(2.50e-4.ToString(Styles.DecimalFormat), Is.EqualTo("0"), "the old format hid these");
    }

    [Test]
    public void NormalShips_KeepTheExistingDecimalFormat()
    {
        Assert.That(ThrustToMassFormat.Format(0.01), Is.EqualTo(0.01.ToString(Styles.DecimalFormat)));
        Assert.That(ThrustToMassFormat.Format(0.15), Is.EqualTo(0.15.ToString(Styles.DecimalFormat)));
        Assert.That(ThrustToMassFormat.Format(1.23), Is.EqualTo(1.23.ToString(Styles.DecimalFormat)));
        Assert.That(ThrustToMassFormat.Format(12.5), Is.EqualTo(12.5.ToString(Styles.DecimalFormat)));
        Assert.That(ThrustToMassFormat.Format(0), Is.EqualTo(0d.ToString(Styles.DecimalFormat)));
    }

    [Test]
    public void NonFiniteValues_DoNotPretendToBeZero()
    {
        Assert.That(ThrustToMassFormat.Format(double.NaN), Is.EqualTo(double.NaN.ToString(Styles.DecimalFormat)));
        Assert.That(ThrustToMassFormat.Format(double.PositiveInfinity), Is.EqualTo(double.PositiveInfinity.ToString(Styles.DecimalFormat)));
    }
}

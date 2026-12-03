using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// Log-scale mapping for the inner cyan power ring: 1× empty, 10× full, empty during a shortage.
/// </summary>
[TestFixture]
public class PowerHeadroomTests
{
    const double OuterFull = 1;
    const double OuterShort = 0.6;

    [Test]
    public void Fill_MatchesTheLogScalePoints()
    {
        Assert.That(PowerHeadroom.Fill(100, 100, OuterFull), Is.EqualTo(0).Within(1e-9), "1× is empty");
        Assert.That(PowerHeadroom.Fill(125, 100, OuterFull), Is.EqualTo(Math.Log10(1.25)).Within(1e-9), "1.25× is about 10%");
        Assert.That(PowerHeadroom.Fill(200, 100, OuterFull), Is.EqualTo(Math.Log10(2)).Within(1e-9), "2× is about 30%");
        Assert.That(PowerHeadroom.Fill(500, 100, OuterFull), Is.EqualTo(Math.Log10(5)).Within(1e-9), "5× is about 70%");
        Assert.That(PowerHeadroom.Fill(1000, 100, OuterFull), Is.EqualTo(1).Within(1e-9), "10× is full");
        Assert.That(PowerHeadroom.Fill(125, 100, OuterFull), Is.EqualTo(0.096910013).Within(1e-6));
        Assert.That(PowerHeadroom.Fill(200, 100, OuterFull), Is.EqualTo(0.301029996).Within(1e-6));
        Assert.That(PowerHeadroom.Fill(500, 100, OuterFull), Is.EqualTo(0.698970004).Within(1e-6));
    }

    [Test]
    public void Fill_ClampsAtTenTimesAndStaysEmptyBelowOneTimes()
    {
        Assert.That(PowerHeadroom.Fill(10_000, 100, OuterFull), Is.EqualTo(1), "100× still reads full");
        Assert.That(PowerHeadroom.Fill(50, 100, OuterFull), Is.EqualTo(0), "generation under demand is empty once the outer ring is already full");
        Assert.That(PowerHeadroom.Fill(0, 100, OuterFull), Is.EqualTo(0));
    }

    [Test]
    public void Fill_IsEmptyDuringAShortage_EvenWhenGenerationDwarfsDemand()
    {
        // Delivered can lag generation because of grid loss, so the outer ring is the gate.
        Assert.That(PowerHeadroom.Fill(1000, 100, OuterShort), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Fill(1000, 100, 0), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Fill(1000, 100, 0.999), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Words(1000, 100, OuterShort), Is.Null);
    }

    [Test]
    public void Fill_ZeroDemand_IsAFullRing()
    {
        Assert.That(PowerHeadroom.Fill(100, 0, OuterFull), Is.EqualTo(1));
        Assert.That(PowerHeadroom.Fill(0, 0, OuterFull), Is.EqualTo(1), "nothing draws and nothing generates is still no demand");
        Assert.That(PowerHeadroom.Fill(100, -1, OuterFull), Is.EqualTo(1));
        Assert.That(PowerHeadroom.Words(100, 0, OuterFull), Is.EqualTo("No demand"));
        Assert.That(PowerHeadroom.Words(0, 0, OuterFull), Is.EqualTo("No demand"));
    }

    [Test]
    public void Fill_ZeroDemandDuringAShortage_StaysEmpty()
    {
        // The outer ring treats no demand as full, but a non-finite or broken share must not show a margin.
        Assert.That(PowerHeadroom.Fill(100, 0, 0.5), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Words(100, 0, 0.5), Is.Null);
    }

    [Test]
    public void Fill_NonFiniteValues_AreEmpty()
    {
        Assert.That(PowerHeadroom.Fill(double.NaN, 100, OuterFull), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Fill(100, double.NaN, OuterFull), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Fill(100, 50, double.NaN), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Fill(double.PositiveInfinity, 100, OuterFull), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Fill(100, double.PositiveInfinity, OuterFull), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Words(double.NaN, 100, OuterFull), Is.Null);
        Assert.That(PowerHeadroom.Words(100, double.NaN, OuterFull), Is.Null);
    }

    [Test]
    public void Words_UsesTheRealPercentage_AndCapsHugeMargins()
    {
        Assert.That(PowerHeadroom.Words(240, 100, OuterFull), Is.EqualTo("+140% headroom"));
        Assert.That(PowerHeadroom.Words(200, 100, OuterFull), Is.EqualTo("+100% headroom"));
        Assert.That(PowerHeadroom.Words(125, 100, OuterFull), Is.EqualTo("+25% headroom"));
        Assert.That(PowerHeadroom.Words(1000, 100, OuterFull), Is.EqualTo("+900% headroom"));
        Assert.That(PowerHeadroom.Words(1099, 100, OuterFull), Is.EqualTo("999+% headroom"));
        Assert.That(PowerHeadroom.Words(50_000, 100, OuterFull), Is.EqualTo("999+% headroom"));
        Assert.That(PowerHeadroom.Words(100, 100, OuterFull), Is.Null);
        Assert.That(PowerHeadroom.Words(100.2, 100, OuterFull), Is.Null, "a fraction of a percent does not get a +0% line");
    }

    [Test]
    public void Words_KeepsThePercentSignAsPlainText()
    {
        // ImGui SetTooltip / Text treat '%' as printf, which garbled the 200% scale tooltip.
        // PowerRing appends this line and RadialIndicator draws it with TextUnformatted.
        string words = PowerHeadroom.Words(240, 100, OuterFull)!;
        Assert.That(words, Is.EqualTo("+140% headroom"));
        Assert.That(words, Does.Contain("%"));
    }

    [Test]
    public void ColonyView_UsesGenerationCapacityAgainstDemand_GatedByDeliveredShare()
    {
        // 200 kW plant capacity, 100 kW demand, 100 kW delivered: +100% headroom, 2× fill.
        var surplus = Colony(demand: 100, generation: 200, delivered: 100);
        Assert.That(PowerRing.Share(surplus), Is.EqualTo(1));
        Assert.That(PowerHeadroom.Fill(surplus), Is.EqualTo(Math.Log10(2)).Within(1e-9));
        Assert.That(PowerHeadroom.Words(surplus), Is.EqualTo("+100% headroom"));

        // Same capacity, but grid loss leaves the outer ring short: no cyan fill.
        var shortGrid = Colony(demand: 100, generation: 200, delivered: 80);
        Assert.That(PowerRing.Share(shortGrid), Is.EqualTo(0.8).Within(1e-9));
        Assert.That(PowerHeadroom.Fill(shortGrid), Is.EqualTo(0));
        Assert.That(PowerHeadroom.Words(shortGrid), Is.Null);

        var idle = Colony(demand: 0, generation: 75, delivered: 0);
        Assert.That(PowerRing.Share(idle), Is.EqualTo(1));
        Assert.That(PowerHeadroom.Fill(idle), Is.EqualTo(1));
        Assert.That(PowerHeadroom.Words(idle), Is.EqualTo("No demand"));
    }

    [Test]
    public void ShipView_UsesGenerationAgainstAllDemand()
    {
        var ship = new ShipPowerView(200, 80, 0, 0, true) { AuxDemand_kW = 20, AuxServed_kW = 20 };
        Assert.That(ShipPowerTotals.Demand_kW(ship), Is.EqualTo(100));
        Assert.That(ShipPowerTotals.Share(ship), Is.EqualTo(1));
        Assert.That(PowerHeadroom.Fill(ship, 1), Is.EqualTo(Math.Log10(2)).Within(1e-9));
        Assert.That(PowerHeadroom.Words(ship, 1), Is.EqualTo("+100% headroom"));

        // Aux waiting: the summary's outer ring is short, so the cyan ring stays empty.
        var charging = ship with { AuxServed_kW = 0, Charging_kW = 20 };
        double outer = ShipPowerTotals.Share(charging);
        Assert.That(outer, Is.LessThan(1));
        Assert.That(PowerHeadroom.Fill(charging, outer), Is.EqualTo(0));
    }

    [Test]
    public void Ticks_SitAtTwoAndFiveTimes()
    {
        Assert.That(PowerHeadroom.TickAt2x, Is.EqualTo(Math.Log10(2)).Within(1e-12));
        Assert.That(PowerHeadroom.TickAt5x, Is.EqualTo(Math.Log10(5)).Within(1e-12));
        Assert.That(PowerHeadroom.TickAt2x, Is.EqualTo(PowerHeadroom.Fill(2, 1, OuterFull)));
        Assert.That(PowerHeadroom.TickAt5x, Is.EqualTo(PowerHeadroom.Fill(5, 1, OuterFull)));
    }

    [Test]
    public void LayoutRings_PutsTheCyanRingInsideTheOuterRing()
    {
        PowerRing.LayoutRings(22f, 4f, out float outerThickness, out float innerRadius, out float innerThickness);
        Assert.That(outerThickness, Is.LessThan(4f), "the outer stroke is thinned a little so both rings fit");
        Assert.That(innerRadius + innerThickness / 2f, Is.LessThan(22f - outerThickness / 2f), "the inner stroke stays inside the outer stroke");
        Assert.That(innerThickness, Is.GreaterThan(1.5f));
    }

    static ColonyPowerView Colony(double demand, double generation, double delivered)
        => new ColonyPowerView("electricity", demand, generation, delivered, 0.92, 0, 0, 0,
            Array.Empty<ColonyPowerConsumerRow>(), Array.Empty<ColonyPowerPlantRow>(),
            Array.Empty<ColonyPowerTierRow>(), Array.Empty<ColonyPowerFuelRow>());
}

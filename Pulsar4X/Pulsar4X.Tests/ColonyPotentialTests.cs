using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// Colony potential load: the sum of consumer nameplates, never below current demand.
/// Also covers the shared <see cref="PowerTotals"/> helper both tabs use.
/// </summary>
public class ColonyPotentialTests
{
    [Test]
    public void PotentialLoad_SumsNameplates_IncludingIdleProduction()
    {
        // Industry idle at a tenth of nameplate; life support and mining already at theirs.
        var colony = Colony(
            demand: 10 + 50 + 20,
            Consumer("factory", "Factory", "Industry", 3, 2, draw: 10, nameplate: 100),
            Consumer("life-support", "Life support", "Life support", 1, 1, draw: 50, nameplate: 50),
            Consumer("mine", "Mine", "Mining", 2, 4, draw: 20, nameplate: 20));
        Assert.That(colony.Demand_kW, Is.EqualTo(80));
        Assert.That(ColonyPowerTotals.PotentialLoad_kW(colony), Is.EqualTo(170));
    }

    [Test]
    public void PotentialLoad_EqualsDemand_WhenEveryLoadIsAtNameplate()
    {
        var colony = Colony(
            demand: 170,
            Consumer("factory", "Factory", "Industry", 3, 2, draw: 100, nameplate: 100),
            Consumer("life-support", "Life support", "Life support", 1, 1, draw: 50, nameplate: 50),
            Consumer("mine", "Mine", "Mining", 2, 4, draw: 20, nameplate: 20));
        Assert.That(ColonyPowerTotals.PotentialLoad_kW(colony), Is.EqualTo(170));
    }

    [Test]
    public void PotentialLoad_FallsBackToDraw_WhenNameplateIsMissing()
    {
        // The projector fills nameplate with draw when there is no separate figure; a view
        // that still has Nameplate_kW = 0 should use Draw, not invent a larger one.
        var colony = Colony(
            demand: 30,
            Consumer("life-support", "Life support", "Life support", 1, 1, draw: 30, nameplate: 0));
        Assert.That(ColonyPowerTotals.Nameplate_kW(colony.Consumers[0]), Is.EqualTo(30));
        Assert.That(ColonyPowerTotals.PotentialLoad_kW(colony), Is.EqualTo(30));
    }

    [Test]
    public void PotentialLoad_FallsBackToCurrentDemand_WithNoConsumerRows()
    {
        var colony = Colony(demand: 40);
        Assert.That(ColonyPowerTotals.PotentialLoad_kW(colony), Is.EqualTo(40));
    }

    [Test]
    public void PotentialLoad_SkipsZeroAndNonFiniteNameplates()
    {
        var colony = Colony(
            demand: 5,
            Consumer("idle", "Idle", "Industry", 3, 1, draw: 5, nameplate: 25),
            Consumer("zero", "Zero", "Other", 4, 1, draw: 0, nameplate: 0),
            Consumer("nan", "NaN", "Other", 4, 1, draw: 0, nameplate: double.NaN),
            Consumer("inf", "Inf", "Other", 4, 1, draw: 0, nameplate: double.PositiveInfinity));
        Assert.That(ColonyPowerTotals.PotentialLoad_kW(colony), Is.EqualTo(25));
    }

    [Test]
    public void PotentialLoad_IsNeverBelowCurrentDemand()
    {
        // Demand can exceed the listed nameplates if a row is missing; do not invent one, just floor at demand.
        var colony = Colony(
            demand: 90,
            Consumer("factory", "Factory", "Industry", 3, 1, draw: 8, nameplate: 80));
        Assert.That(ColonyPowerTotals.PotentialLoad_kW(colony), Is.EqualTo(90));
    }

    [Test]
    public void PowerTotals_SumsFinitePositiveNameplates()
    {
        Assert.That(PowerTotals.PotentialLoad_kW(10, new[] { 50.0, 20.0 }), Is.EqualTo(70));
        Assert.That(PowerTotals.PotentialLoad_kW(80, new[] { 50.0, 20.0 }), Is.EqualTo(80));
        Assert.That(PowerTotals.PotentialLoad_kW(20, Array.Empty<double>()), Is.EqualTo(20));
        Assert.That(PowerTotals.PotentialLoad_kW(0, new[] { 0.0, double.NaN, double.NegativeInfinity }), Is.EqualTo(0));
        Assert.That(PowerTotals.PotentialLoad_kW(double.NaN, new[] { 5.0 }), Is.EqualTo(5));
    }

    static ColonyPowerConsumerRow Consumer(string id, string name, string tier, int rank, int count, double draw, double nameplate)
        => new(id, name, tier, rank, count, draw, nameplate);

    static ColonyPowerView Colony(double demand, params ColonyPowerConsumerRow[] consumers)
        => new ColonyPowerView("electricity", demand, demand, demand, 0.92, 0, 0, 0,
            consumers, Array.Empty<ColonyPowerPlantRow>(),
            Array.Empty<ColonyPowerTierRow>(), Array.Empty<ColonyPowerFuelRow>());
}

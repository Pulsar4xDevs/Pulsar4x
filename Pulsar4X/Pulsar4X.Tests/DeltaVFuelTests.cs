using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>Fuel-fraction mapping for the inner ring of the Δv gauge, and potential ship load.</summary>
[TestFixture]
public class DeltaVFuelTests
{
    [Test]
    public void Share_IsRemainingOverFullTanks()
    {
        Assert.That(DeltaVRing.Share(Thrust(dv: 6300, max: 10000, fuel: 12_400, cap: 20_000)), Is.EqualTo(0.63).Within(1e-12));
        Assert.That(DeltaVRing.Share(Thrust(dv: 0, max: 10000, fuel: 0, cap: 20_000)), Is.EqualTo(0));
        Assert.That(DeltaVRing.Share(Thrust(dv: 5000, max: 0, fuel: 1000, cap: 2000)), Is.EqualTo(0), "no full-tank Δv means the outer ring stays empty");
        Assert.That(DeltaVRing.Share(null), Is.EqualTo(0));
        Assert.That(DeltaVRing.Share(Thrust(dv: 100, max: 100, fuel: 1, cap: 1, exhaust: 0)), Is.EqualTo(0), "no engine");
    }

    [Test]
    public void FuelFill_IsAboardOverCapacity_AndEmptyWithoutATank()
    {
        Assert.That(DeltaVRing.FuelFill(Thrust(dv: 6300, max: 10000, fuel: 12_400, cap: 20_000)), Is.EqualTo(0.62).Within(1e-12));
        Assert.That(DeltaVRing.FuelFill(Thrust(dv: 0, max: 10000, fuel: 0, cap: 20_000)), Is.EqualTo(0));
        Assert.That(DeltaVRing.FuelFill(Thrust(dv: 0, max: 0, fuel: 500, cap: 0)), Is.EqualTo(0));
        Assert.That(DeltaVRing.FuelFill(null), Is.EqualTo(0));
        Assert.That(DeltaVRing.FuelFill(Thrust(dv: 0, max: 0, fuel: 500, cap: double.NaN)), Is.EqualTo(0));
        Assert.That(DeltaVRing.HasFuelTank(Thrust(dv: 0, max: 0, fuel: 0, cap: 20_000)), Is.True);
        Assert.That(DeltaVRing.HasFuelTank(Thrust(dv: 0, max: 0, fuel: 0, cap: 0)), Is.False);
        Assert.That(DeltaVRing.HasEngine(Thrust(dv: 0, max: 0, fuel: 0, cap: 0, exhaust: 0)), Is.False);
    }

    [Test]
    public void FuelWords_ReportsPercentAndMass_AndHandlesNoTankOrEngine()
    {
        Assert.That(DeltaVRing.FuelWords(Thrust(dv: 6300, max: 10000, fuel: 12_400, cap: 20_000)),
            Is.EqualTo("Fuel 62% (12.4 T)"));
        Assert.That(DeltaVRing.FuelWords(Thrust(dv: 0, max: 0, fuel: 0, cap: 0)), Is.EqualTo("No fuel tank"));
        Assert.That(DeltaVRing.FuelWords(Thrust(dv: 0, max: 0, fuel: 0, cap: 0, exhaust: 0)), Is.Null);
        Assert.That(DeltaVRing.FuelWords(null), Is.Null);
        Assert.That(DeltaVRing.TooltipFor(null), Is.EqualTo("No engine"));
        Assert.That(DeltaVRing.TooltipFor(Thrust(dv: 6300, max: 10000, fuel: 12_400, cap: 20_000)),
            Does.Contain("Fuel 62% (12.4 T)"));
        Assert.That(DeltaVRing.TooltipFor(Thrust(dv: 0, max: 0, fuel: 0, cap: 0)), Does.Contain("No fuel tank"));
        string words = DeltaVRing.FuelWords(Thrust(dv: 1, max: 1, fuel: 12_400, cap: 20_000))!;
        Assert.That(words, Does.Contain("%"));
        Assert.That(words, Does.Not.Contain("{"));
    }

    [Test]
    public void CenterText_CompactsTheDeltaV()
    {
        Assert.That(DeltaVRing.CenterText(null), Is.EqualTo("N/A"));
        Assert.That(DeltaVRing.CenterText(Thrust(dv: 80, max: 100, fuel: 1, cap: 1)), Is.EqualTo("80"));
        Assert.That(DeltaVRing.CenterText(Thrust(dv: 12_000, max: 20_000, fuel: 1, cap: 1)), Is.EqualTo("12k"));
        Assert.That(DeltaVRing.CenterText(Thrust(dv: 1_200_000, max: 2_000_000, fuel: 1, cap: 1)), Is.EqualTo("1.2M"));
    }

    [Test]
    public void PotentialLoad_SumsNameplateRows_AndIsNeverBelowCurrentDemand()
    {
        // Idle warp (current warp demand 0) but nameplate 50 kW; sensors 20; life support 10.
        var idle = Ship(warpDemand: 0, aux: 20, life: 10,
            new ShipPowerLoadGroup("Engines and warp", 0, 0, 1, "Idle",
                new[] { new ShipPowerLoadRow("w", "Warp", 1, 50) }),
            new ShipPowerLoadGroup("Sensors", 20, 20, 1, "Powered",
                new[] { new ShipPowerLoadRow("s", "Sensor", 2, 20) }),
            new ShipPowerLoadGroup("Life support", 10, 10, 1, "Powered",
                new[] { new ShipPowerLoadRow("l", "Crew life support", 10, 10) }));
        Assert.That(ShipPowerTotals.Demand_kW(idle), Is.EqualTo(30));
        Assert.That(ShipPowerTotals.PotentialLoad_kW(idle), Is.EqualTo(80));

        // Already running at the nameplate: potential equals current demand.
        var full = Ship(warpDemand: 50, aux: 20, life: 10,
            new ShipPowerLoadGroup("Engines and warp", 50, 50, 1, "Powered",
                new[] { new ShipPowerLoadRow("w", "Warp", 1, 50) }),
            new ShipPowerLoadGroup("Sensors", 20, 20, 1, "Powered",
                new[] { new ShipPowerLoadRow("s", "Sensor", 2, 20) }),
            new ShipPowerLoadGroup("Life support", 10, 10, 1, "Powered",
                new[] { new ShipPowerLoadRow("l", "Crew life support", 10, 10) }));
        Assert.That(ShipPowerTotals.Demand_kW(full), Is.EqualTo(80));
        Assert.That(ShipPowerTotals.PotentialLoad_kW(full), Is.EqualTo(80));

        // No load rows: fall back to current demand rather than inventing a nameplate.
        var bare = Ship(warpDemand: 15, aux: 5, life: 0);
        Assert.That(ShipPowerTotals.PotentialLoad_kW(bare), Is.EqualTo(20));
    }

    static ThrustView Thrust(double dv, double max, double fuel, double cap, double exhaust = 8000)
        => new ThrustView(1000, 1, exhaust, dv, max) { TotalFuelKg = fuel, FuelCapacityKg = cap };

    static ShipPowerView Ship(double warpDemand, double aux, double life, params ShipPowerLoadGroup[] groups)
        => new ShipPowerView(200, warpDemand, 0, 0, true)
        {
            AuxDemand_kW = aux,
            AuxServed_kW = aux,
            LifeSupport_kW = life,
            LoadGroups = groups,
        };
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests.Aerobraking;

/// <summary>The maths of a pass through the air and the choice between the ways to arrive, on an Earth of bare numbers.</summary>
[TestFixture]
public class DragArcTests
{
    const double Mu = 3.986e14, Radius = 6.371e6;
    static readonly EntryAir Air = EntryAir.Of(101325, 288.15, 9.81)!;
    static readonly DragAir Earth = new(Mu, Radius, Air.SurfaceDensityKgM3, Air.ScaleHeightM);
    const double Park = Radius * 1.1;
    const double Farthest = 0.9 * 9.25e8;

    // 500 kg/m² with the drag coefficient in it: a ship of 1,000 t and 1,000 m² belly on.
    static DragCraft Craft(double capKw) => new(500, capKw * 1000, 3);

    /// <summary>Coming in from the edge of the sphere at <paramref name="excess"/> m/s, aimed at the low orbit.</summary>
    static ArrivalCase Inbound(double capKw, double excess = 3000, double budget = 20_000, double acceleration = 20)
    {
        double r = 9e8, energy = excess * excess / 2, v2 = 2 * (energy + Mu / r);
        double along = Park * Math.Sqrt(2 * (energy + Mu / Park)) / r;
        return new ArrivalCase(Earth, Craft(capKw), r, -Math.Sqrt(v2 - along * along), along, Park, Farthest, budget, acceleration);
    }

    static ArrivalOption Of(ArrivalCase c, ArrivalStrategy s, ArrivalWeights? w = null)
        => ArrivalPlanner.Evaluate(c, w ?? ArrivalWeights.Neutral).Single(o => o.Strategy == s);

    [Test]
    public void TheTopOfTheAir_IsUnderTheLowOrbit_AndOverAnyBareHullsPass()
    {
        double topKm = (Earth.TopRadiusM - Radius) / 1000;
        Assert.That(topKm, Is.InRange(160, 190));
        Assert.That(Earth.TopRadiusM, Is.LessThan(Park));
        double thickest = 2 * 4100 / (AtmosphericEntry.HeatTransferCoefficient * Math.Pow(11_000, 3));
        Assert.That(DragAir.TopDensityKgM3, Is.LessThan(thickest / 50));
    }

    [Test]
    public void WithNextToNoAir_ThePassIsTheOrbit()
    {
        var thin = Earth with { SurfaceDensityKgM3 = 1e-8 };
        double energy = 4.5e6, peri = Radius + 5000;
        var pass = DragArc.Fly(thin, 500, DragArc.Entry(thin, energy, peri));
        Assert.That(pass.Exits, Is.True);
        Assert.That(DragArc.Energy(Mu, pass.End.RadiusM, pass.End.UpMs, pass.End.AlongMs), Is.EqualTo(energy).Within(1000), "less than a tenth of a m/s off");
        Assert.That(DragArc.Apsides(Mu, pass.End.RadiusM, pass.End.UpMs, pass.End.AlongMs).Peri, Is.EqualTo(peri).Within(50));
        double top = thin.TopRadiusM;
        Assert.That(pass.End.TimeS, Is.EqualTo(2 * DragArc.TimeFromPeriapsis(Mu, energy, peri, top)).Within(4), "the clock agrees with Kepler's");
    }

    [Test]
    public void DeeperIsHotterAndShedsMore()
    {
        double energy = 4.5e6, lastFlux = 0, lastEnergy = double.MaxValue;
        for (double km = 130; km >= 90; km -= 5)
        {
            var pass = DragArc.Fly(Earth, 500, DragArc.Entry(Earth, energy, Radius + km * 1000));
            double left = DragArc.Energy(Mu, pass.End.RadiusM, pass.End.UpMs, pass.End.AlongMs);
            Assert.That(pass.PeakFluxWm2, Is.GreaterThan(lastFlux));
            Assert.That(left, Is.LessThan(lastEnergy));
            (lastFlux, lastEnergy) = (pass.PeakFluxWm2, left);
        }
    }

    [Test]
    public void TheCorridor_KeepsUnderTheHeatCap_AndUsesIt()
    {
        foreach (double cap in new[] { 4.1, 30, 200, 600 })
        {
            Assert.That(DragArc.TryCorridor(Earth, Craft(cap), 4.5e6, Park, 0, out _, out var pass), Is.True);
            Assert.That(pass.PeakFluxWm2, Is.LessThanOrEqualTo(cap * 1000));
            Assert.That(pass.PeakFluxWm2, Is.GreaterThan(cap * 990), "no deeper pass would do");
            Assert.That(pass.PeakG, Is.LessThan(3));
        }
    }

    [Test]
    public void TheCorridor_KeepsUnderTheLoadLimit()
    {
        var craft = Craft(1e6) with { GLimit = 0.5 };
        Assert.That(DragArc.TryCorridor(Earth, craft, 4.5e6, Radius * 1.05, 0, out _, out var pass), Is.True);
        Assert.That(pass.PeakG, Is.LessThanOrEqualTo(0.5).And.GreaterThan(0.45));
    }

    [Test]
    public void AHullThatStandsIt_StopsAtTheOrbitItWants()
    {
        // Stopping from 11.5 km/s at once takes some 7 g: more than a ship's 3.
        Assert.That(DragArc.TryCorridor(Earth, Craft(1e5), 4.5e6, Park, 0, out _, out var held), Is.True);
        Assert.That(held.PeakG, Is.EqualTo(3).Within(0.05));
        Assert.That(DragArc.ApoapsisOf(Earth, held), Is.GreaterThan(Park * 1.1));

        Assert.That(DragArc.TryCorridor(Earth, Craft(1e5) with { GLimit = 20 }, 4.5e6, Park, 0, out _, out var pass), Is.True);
        Assert.That(DragArc.ApoapsisOf(Earth, pass), Is.EqualTo(Park).Within(Park * 0.02).And.GreaterThanOrEqualTo(Park), "no deeper than it needs");
    }

    [Test]
    public void ALongPulse_HasALowerPeak()
    {
        var pass = new DragPass(true, default, 1000, 0, 1000 * 600 * 2 / Math.PI);
        Assert.That(DragArc.Within(pass, new DragCraft(500, 1990, 3)), Is.False, "600 s at 1 kW/m² counts as 2 kW/m² over 300 s");
        Assert.That(DragArc.Within(pass, new DragCraft(500, 2010, 3)), Is.True);
    }

    [Test]
    public void EveryStrategy_IsOffered_ForAHullThatStandsIt()
    {
        var strong = Inbound(1e5);
        var single = Of(strong with { Craft = strong.Craft with { GLimit = 20 } }, ArrivalStrategy.SinglePass);
        Assert.That(single.Feasible, Is.True, single.Reason);
        Assert.That(single.Passes, Is.EqualTo(1));

        var c = Inbound(1200, excess: 800);
        foreach (var o in ArrivalPlanner.Evaluate(c, ArrivalWeights.Neutral))
            TestContext.Out.WriteLine($"{o.Strategy}: {o.Feasible} {o.Reason} Δv {o.DeltaVMs:0} m/s, {o.TimeS / 86400:0.0} d, {o.Passes} passes, burn {o.BurnMs:0}, heat {o.HeatShare:P0}, score {o.Score:0}");
        var engines = Of(c, ArrivalStrategy.EnginesOnly);
        var multi = Of(c, ArrivalStrategy.MultiPass);
        var oberth = Of(c, ArrivalStrategy.OberthPass);
        var early = Of(c, ArrivalStrategy.EarlyExit);
        Assert.That(new[] { engines, multi, oberth, early }.All(o => o.Feasible), Is.True);
        Assert.That(multi.Passes, Is.GreaterThan(1));
        Assert.That(oberth.BurnMs, Is.GreaterThan(0));
        Assert.That(early.HeatShare, Is.LessThan(multi.HeatShare));
        Assert.That(multi.DeltaVMs, Is.LessThan(oberth.DeltaVMs));
        Assert.That(oberth.DeltaVMs, Is.LessThan(early.DeltaVMs));
        Assert.That(early.DeltaVMs, Is.LessThan(engines.DeltaVMs));
    }

    [Test]
    public void NoOption_GoesOverTheCaptainsShareOfTheCap()
    {
        foreach (double cap in new[] { 4.1, 40, 200, 600, 5000 })
            foreach (var w in new[] { ArrivalWeights.Neutral, ArrivalWeights.Of(1, 0.25, 4), ArrivalWeights.Of(1, 4, 0.25) })
                foreach (var o in ArrivalPlanner.Evaluate(Inbound(cap), w).Where(o => o.Passes > 0))
                    Assert.That(o.HeatShare, Is.LessThanOrEqualTo(w.HeatShare).And.LessThan(1), $"{o.Strategy} at {cap} kW/m²");
    }

    [Test]
    public void AWeakHull_CannotBeCapturedByTheAirAlone_AndKeepsToItsEngines()
    {
        var c = Inbound(4.1);
        Assert.That(Of(c, ArrivalStrategy.SinglePass).Feasible, Is.False);
        Assert.That(Of(c, ArrivalStrategy.MultiPass).Feasible, Is.False);
        Assert.That(ArrivalPlanner.Choose(c, ArrivalWeights.Neutral).Strategy, Is.EqualTo(ArrivalStrategy.EnginesOnly));
    }

    [Test]
    public void AWeakEngine_CannotBurnInsideThePass()
        => Assert.That(Of(Inbound(600, acceleration: 0.05), ArrivalStrategy.OberthPass).Feasible, Is.False);

    [Test]
    public void AShortTank_LeavesOnlyTheAir()
    {
        var c = Inbound(1200, budget: 700);
        Assert.That(Of(c, ArrivalStrategy.EnginesOnly).Feasible, Is.False);
        var chosen = ArrivalPlanner.Choose(c, ArrivalWeights.Neutral);
        Assert.That(chosen.Feasible, Is.True);
        Assert.That(chosen.Passes, Is.GreaterThan(0));
        Assert.That(chosen.DeltaVMs, Is.LessThanOrEqualTo(700));
    }

    [Test]
    public void TheCaptain_ShiftsTheChoice()
    {
        var c = Inbound(600);
        var neutral = ArrivalPlanner.Choose(c, ArrivalWeights.Neutral);
        var greedy = ArrivalPlanner.Choose(c, ArrivalWeights.Of(4, 1, 1));
        var cautious = ArrivalPlanner.Choose(c, ArrivalWeights.Of(1, 4, 1));
        var hasty = ArrivalPlanner.Choose(c, ArrivalWeights.Of(0.25, 0.25, 1));
        TestContext.Out.WriteLine($"neutral {neutral.Strategy}, greedy {greedy.Strategy}, cautious {cautious.Strategy}, hasty {hasty.Strategy}");
        Assert.That(greedy.DeltaVMs, Is.LessThanOrEqualTo(neutral.DeltaVMs));
        Assert.That(greedy.Passes, Is.GreaterThan(0));
        Assert.That(cautious.Strategy, Is.EqualTo(ArrivalStrategy.EnginesOnly));
        Assert.That(hasty.TimeS, Is.LessThan(greedy.TimeS));
        Assert.That(ArrivalWeights.Of(1, 1, 4).HeatShare, Is.GreaterThan(ArrivalWeights.Neutral.HeatShare), "the bold go closer to the cap");
        Assert.That(ArrivalWeights.Of(1, 4, 1).HeatShare, Is.LessThan(ArrivalWeights.Neutral.HeatShare), "the careful stay further off");
    }
}

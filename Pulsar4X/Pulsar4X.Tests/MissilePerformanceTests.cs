using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>Missile designer readouts, warhead summary and the editable draft. No ImGui.</summary>
[TestFixture]
public class MissilePerformanceTests
{
    Pulsar4X.Engine.Game.Scope _scope;

    [SetUp]
    public void EnterGame() => _scope = MissileDesignerTestGame.Enter();

    [TearDown]
    public void LeaveGame() => _scope.Dispose();

    [Test]
    public void Performance_FollowsTheRocketEquation_AndCountsEveryEngine()
    {
        var rows = new List<(ComponentDesign, int)> { (MissileStackViewTests.Warhead(mass: 10), 1), (MissileStackViewTests.Engine(mass: 5), 2) };

        var p = MissilePerformance.From(rows, 20);

        Assert.That(p.DryMass_kg, Is.EqualTo(20));
        Assert.That(p.WetMass_kg, Is.EqualTo(40));
        Assert.That(p.BurnRate_kgs, Is.EqualTo(3.0));
        Assert.That(p.Thrust_N, Is.EqualTo(12000));
        Assert.That(p.DeltaV_ms, Is.EqualTo(4000 * Math.Log(2)).Within(1e-9));
        Assert.That(p.BurnTime_s, Is.EqualTo(20 / 3.0).Within(1e-12));
        Assert.That(p.AccelerationWet_ms2, Is.EqualTo(300));
        Assert.That(p.AccelerationDry_ms2, Is.EqualTo(600));
        Assert.That(p.EngineCount, Is.EqualTo(2));
    }

    [Test]
    public void Performance_WithNoEngineOrNoFuel_HasNoDeltaVAndNoNaN()
    {
        var noEngine = MissilePerformance.From(new List<(ComponentDesign, int)> { (MissileStackViewTests.Warhead(), 1) }, 20);
        Assert.That(noEngine.DeltaV_ms, Is.EqualTo(0));
        Assert.That(double.IsPositiveInfinity(noEngine.BurnTime_s));

        var empty = MissilePerformance.From(new List<(ComponentDesign, int)>(), 0);
        Assert.That(empty.DeltaV_ms, Is.EqualTo(0));
        Assert.That(empty.AccelerationWet_ms2, Is.EqualTo(0));
        Assert.That(empty.BurnTime_s, Is.EqualTo(0));
    }

    [Test]
    public void Stack_MatchesTheEngineBody()
    {
        var rows = new List<(ComponentDesign, int)> { (MissileStackViewTests.Warhead(mass: 10), 1) };
        var body = MissileBody.Compute(rows, 10, 1000);
        var stack = MissileStackView.Build("m", rows, 10, null, 0, 1000);
        Assert.That(stack.Diameter_m, Is.EqualTo(body.Diameter_m));
        Assert.That(stack.Length_m, Is.EqualTo(body.Length_m).Within(1e-12));
        Assert.That(stack.Sections.Single(s => s.Kind == MissileSectionKind.Fuel).Length_m,
            Is.EqualTo(10 / 1000.0 / (Math.PI * body.Diameter_m * body.Diameter_m / 4)).Within(1e-12));
    }

    [Test]
    public void WarheadSummary_ExplosiveAndShaped_UseTheImpactFormulas()
    {
        var he = new OrdnanceExplosivePayload((int)TriggerTypes.Prox, 11, 10, 0.1, 10, 180);
        var heLines = MissileWarheadSummary.Lines(he).ToDictionary(l => l.Label, l => l.Value);
        Assert.That(heLines["Type"], Is.EqualTo("High explosive / fragmentation"));
        Assert.That(heLines["Trigger"], Does.StartWith("Prox"));
        Assert.That(heLines["Blast"], Does.Contain($"{10 * MissileImpactBuilder.TntJoulesPerKg / 1e6:0.#} MJ"));
        Assert.That(heLines["Fragments"], Does.Contain("round steel balls"));
        Assert.That(heLines["Fragments"], Does.Contain($"{2000 * MissileImpactBuilder.FragmentRadius_m(0.1):0.#} mm"));

        var shaped = new OrdnanceShapedPayload(0, 12, 10, 50, 100, 3);
        var shapedLines = MissileWarheadSummary.Lines(shaped).ToDictionary(l => l.Label, l => l.Value);
        Assert.That(shapedLines, Does.ContainKey("Penetration (est.)"));
        Assert.That(MissileWarheadSummary.JetPenetration_m(1), Is.EqualTo(Math.Sqrt(MissileImpactBuilder.LinerDensity_kgm3 / 7850)).Within(1e-12));
    }

    [Test]
    public void WarheadSummary_ShowsTheElectronicsSuiteFuze()
    {
        var he = new OrdnanceExplosivePayload((int)TriggerTypes.Contact, 11, 10, 0.1, 10, 180);
        var own = MissileWarheadSummary.Lines(he).ToDictionary(l => l.Label, l => l.Value);
        Assert.That(own["Trigger"], Is.EqualTo("Contact (warhead's own)"));
        Assert.That(own, Does.Not.ContainKey("Proximity standoff"));

        var suite = new ElectronicsSuite((int)GuidanceTypes.Dumbfire, (int)MissileTargetClass.Ship, (int)TriggerTypes.Prox, 20);
        var fuzed = MissileWarheadSummary.Lines(he, null, suite).ToDictionary(l => l.Label, l => l.Value);
        Assert.That(fuzed["Trigger"], Is.EqualTo("Prox (electronics suite)"));
        Assert.That(fuzed["Proximity standoff"], Is.EqualTo("20 m"));
    }

    [Test]
    public void WarheadSummary_Submunitions_NamesTheChildDesign()
    {
        var child = new OrdnanceDesign { Name = "Bomblet" };
        var sub = new OrdnanceSubmunitionsPayload(0, 40, child.UniqueID, 4);
        var lines = MissileWarheadSummary.Lines(sub, id => id == child.UniqueID ? child : null).ToDictionary(l => l.Label, l => l.Value);
        Assert.That(lines["Carries"], Does.StartWith("4 x Bomblet"));
    }

    [Test]
    public void Draft_FromDesign_FillsTheSlots_KeepsTheRest_AndTakesTheFuzeFromThePayload()
    {
        var warhead = MissileStackViewTests.Warhead(trigger: TriggerTypes.Timer);
        var engine = MissileStackViewTests.Engine();
        var seeker = MissileStackViewTests.Seeker();
        var extra = MissileStackViewTests.Part("ballast", 3);
        var design = new OrdnanceDesign { Name = "Hornet", Components = new() { (engine, 2), (seeker, 1), (warhead, 1), (extra, 4) } };

        var draft = MissileDraft.FromDesign(design);

        Assert.That(draft.Name, Is.EqualTo("Hornet"));
        Assert.That(draft.Payload, Is.SameAs(warhead));
        Assert.That(draft.Guidance, Is.SameAs(seeker));
        Assert.That(draft.Engine, Is.SameAs(engine));
        Assert.That(draft.EngineCount, Is.EqualTo(2));
        Assert.That(draft.Others.Single().design, Is.SameAs(extra));
        Assert.That(draft.Fuze.Mode, Is.EqualTo(MissileFuzeMode.Timer));
        Assert.That(draft.Components().Select(c => c.design), Is.EqualTo(new[] { warhead, seeker, extra, engine }));
    }

    [Test]
    public void Draft_Clamp_KeepsCountsAndFuelSane()
    {
        var draft = new MissileDraft { PayloadCount = 0, EngineCount = 5000, Fuel_kg = double.NaN };
        draft.Clamp();
        Assert.That(draft.PayloadCount, Is.EqualTo(1));
        Assert.That(draft.EngineCount, Is.EqualTo(MissileDraft.MaxCount));
        Assert.That(draft.Fuel_kg, Is.EqualTo(0));
        draft.Fuel_kg = -5;
        draft.Clamp();
        Assert.That(draft.Fuel_kg, Is.EqualTo(0));
    }
}

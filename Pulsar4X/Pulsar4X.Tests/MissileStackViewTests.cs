using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>Missile designer stack view: classifying parts, nose-to-tail order, nested payloads, and the axial geometry. No ImGui.</summary>
[TestFixture]
public class MissileStackViewTests
{
    Pulsar4X.Engine.Game.Scope _scope;

    [SetUp]
    public void EnterGame() => _scope = MissileDesignerTestGame.Enter();

    [TearDown]
    public void LeaveGame() => _scope.Dispose();

    internal static ComponentDesign Part(string name, long mass, params IComponentDesignAttribute[] atbs)
    {
        var design = new ComponentDesign
        {
            Name = name,
            UniqueID = "id-" + name,
            MassPerUnit = mass,
            VolumePerUnit = mass,
            ComponentMountType = ComponentMountType.Missile,
        };
        foreach (var atb in atbs)
            design.AttributesByType[atb.GetType()] = atb;
        return design;
    }

    internal static ComponentDesign Warhead(string name = "HE", long mass = 10, TriggerTypes trigger = TriggerTypes.Contact)
        => Part(name, mass, new OrdnanceExplosivePayload((int)trigger, mass, 10, 0.1, 10, 180));

    internal static ComponentDesign Engine(string name = "SRB", long mass = 5)
        => Part(name, mass, new NewtonionThrustAtb(4000, "rp-1", 1.5));

    internal static ComponentDesign Seeker(string name = "Seeker", long mass = 10)
        => Part(name, mass, new ElectronicsSuite((int)GuidanceTypes.Active));

    [Test]
    public void KindOf_ReadsTheAttributes()
    {
        Assert.That(MissileStackView.KindOf(Warhead()), Is.EqualTo(MissileSectionKind.Warhead));
        Assert.That(MissileStackView.KindOf(Part("bay", 5, new OrdnanceSubmunitionsPayload(0, 5, "x", 2))), Is.EqualTo(MissileSectionKind.PayloadBay));
        Assert.That(MissileStackView.KindOf(Engine()), Is.EqualTo(MissileSectionKind.Engine));
        Assert.That(MissileStackView.KindOf(Seeker()), Is.EqualTo(MissileSectionKind.Guidance));
        Assert.That(MissileStackView.KindOf(Part("box", 1)), Is.EqualTo(MissileSectionKind.Other));
    }

    [Test]
    public void Build_OrdersNoseToTail_AddsFuel_AndLeavesOutShipOnlyParts()
    {
        var shipOnly = Part("hull bit", 50);
        shipOnly.ComponentMountType = ComponentMountType.ShipComponent;
        var rows = new List<(ComponentDesign, int)> { (Engine(), 2), (shipOnly, 1), (Seeker(), 1), (Warhead(), 1) };

        var stack = MissileStackView.Build("m", rows, 20);

        Assert.That(stack.Sections.Select(s => s.Kind), Is.EqualTo(new[]
        {
            MissileSectionKind.Guidance, MissileSectionKind.Warhead, MissileSectionKind.Fuel, MissileSectionKind.Engine,
        }));
        var nose = MissileStackView.Layout(stack).Sections[0];
        Assert.That(nose.Section.Kind, Is.EqualTo(MissileSectionKind.Guidance), "the electronics sit at the nose, ahead of the warhead");
        Assert.That(nose.NoseX_m, Is.EqualTo(stack.Length_m).Within(1e-12));
        Assert.That(stack.Sections.Last().Mass_kg, Is.EqualTo(10), "two 5 kg engines");
        Assert.That(stack.Mass_kg, Is.EqualTo(10 + 10 + 20 + 10));
    }

    [Test]
    public void Build_PayloadBay_HoldsTheChildMissile_AndStopsAtTheNestingCap()
    {
        var child = new OrdnanceDesign { Name = "Bomblet", Components = new() { (Warhead("small", 2), 1) } };
        var bay = Part("bay", 20, new OrdnanceSubmunitionsPayload(0, 20, child.UniqueID, 8));
        var self = new OrdnanceDesign { Name = "Loop", Components = new() };
        var loopBay = Part("loop bay", 20, new OrdnanceSubmunitionsPayload(0, 20, self.UniqueID, 1));
        self.Components.Add((loopBay, 1));
        var known = new Dictionary<string, OrdnanceDesign> { [child.UniqueID] = child, [self.UniqueID] = self };
        OrdnanceDesign? Find(string id) => known.TryGetValue(id, out var d) ? d : null;

        var stack = MissileStackView.Build("bus", new List<(ComponentDesign, int)> { (bay, 1) }, 0, Find);
        var section = stack.Sections.Single();
        Assert.That(section.Kind, Is.EqualTo(MissileSectionKind.PayloadBay));
        Assert.That(section.ChildCount, Is.EqualTo(8));
        Assert.That(section.Children.Single().Name, Is.EqualTo("Bomblet"));
        Assert.That(section.Children.Single().Sections.Single().Kind, Is.EqualTo(MissileSectionKind.Warhead));

        // A design that carries itself expands only to MaxNestingDepth levels.
        var loop = MissileStackView.Build("Loop", self.Components, 0, Find);
        int depth = 0;
        for (var s = loop; s.Sections.Count > 0 && s.Sections[0].Children.Count > 0; s = s.Sections[0].Children[0])
            depth++;
        Assert.That(depth, Is.EqualTo(MissileStackView.MaxNestingDepth - 1));
    }

    static MissileStackSection Section(MissileSectionKind kind, double length_m)
        => new(kind, kind.ToString(), 1, 1, null, Array.Empty<MissileStack>(), Length_m: length_m);

    [Test]
    public void Layout_GivesEachSectionItsOwnLength_NoseFirst()
    {
        var stack = new MissileStack("m", new[]
        {
            Section(MissileSectionKind.Warhead, 0.5),
            Section(MissileSectionKind.Guidance, 0.01),
            Section(MissileSectionKind.Engine, 1.0),
        }, 0.2);

        var g = MissileStackView.Layout(stack);

        Assert.That(g.Length_m, Is.EqualTo(1.51).Within(1e-12));
        Assert.That(g.Diameter_m, Is.EqualTo(0.2));
        Assert.That(g.Sections[0].NoseX_m, Is.EqualTo(1.51).Within(1e-12));
        Assert.That(g.Sections[^1].TailX_m, Is.EqualTo(0));
        for (int i = 1; i < g.Sections.Count; i++)
            Assert.That(g.Sections[i].NoseX_m, Is.EqualTo(g.Sections[i - 1].TailX_m).Within(1e-12), "sections touch");
        Assert.That(g.Sections.Select(s => s.Length_m), Is.EqualTo(new[] { 0.5, 0.01, 1.0 }).Within(1e-12));

        var half = MissileStackView.Layout(stack, 0.5);
        Assert.That(half.Length_m, Is.EqualTo(0.755).Within(1e-12));
        Assert.That(half.Diameter_m, Is.EqualTo(0.1).Within(1e-12));
    }

    [Test]
    public void Layout_IsFinless_WithARoundedNoseSizedFromTheBody()
    {
        var stack = new MissileStack("m", new[] { Section(MissileSectionKind.Warhead, 4) }, 1);

        var g = MissileStackView.Layout(stack);

        Assert.That(g.NoseLength_m, Is.EqualTo(Math.Min(MissileStackView.NoseLengthToDiameter * 1, MissileStackView.MaxNoseFraction * 4)));
        Assert.That(g.RadiusAt(0.5), Is.EqualTo(0.5));
        Assert.That(g.RadiusAt(4 - g.NoseLength_m / 2), Is.EqualTo(0.5 * Pulsar4X.Api.MissileNoseProfile.HalfWidthFraction(0.5)).Within(1e-12), "halfway up the nose");
        Assert.That(g.RadiusAt(4 - g.NoseLength_m / 2), Is.GreaterThan(0.25 + 0.1), "an ogive is fuller than a cone");
        Assert.That(g.RadiusAt(4 - g.NoseLength_m * 0.02), Is.GreaterThan(0.5 * 0.02 * 5), "a rounded tip, not a point");
        Assert.That(g.RadiusAt(4), Is.EqualTo(0));
        Assert.That(typeof(MissileStackGeometry).GetMethod("Fins"), Is.Null, "no aero fins");
        Assert.That(g.Bounds.MaxY, Is.EqualTo(0.5).Within(1e-12), "nothing sticks out of the body");
        Assert.That(g.Bounds.MinY, Is.EqualTo(-0.5).Within(1e-12));
        Assert.That(g.Bounds.MinX, Is.EqualTo(0));
        Assert.That(g.Bounds.MaxX, Is.EqualTo(4));
    }

    [Test]
    public void ClipToCasing_KeepsAZoneInTheCylinder_AndTapersItInTheNose()
    {
        var g = MissileStackView.Layout(new MissileStack("m", new[] { Section(MissileSectionKind.Warhead, 4) }, 1));

        var body = g.ClipToCasing(RectM.FromMinMax(0.5, -0.4, 1.5, 0.4));
        Assert.That(body, Has.Count.EqualTo(4));
        Assert.That(body.Max(p => p.Y), Is.EqualTo(0.4).Within(1e-12));

        // The nose runs from x = 2.8 (radius 0.5) to the tip at 4: a zone up to the tip is cut down to its curve.
        var nose = g.ClipToCasing(RectM.FromMinMax(3.0, -0.4, 4.0, 0.4));
        Assert.That(nose.All(p => Math.Abs(p.Y) <= g.RadiusAt(p.X) + 1e-9));
        Assert.That(nose.Max(p => p.X), Is.EqualTo(4).Within(1e-12));
        Assert.That(g.ClipToCasing(RectM.FromMinMax(5, -0.1, 6, 0.1)), Is.Empty);
    }

    [Test]
    public void SliceOutline_IsARectangleInTheBody_AndCurvesIntoTheNose()
    {
        var stack = new MissileStack("m", new[] { Section(MissileSectionKind.Warhead, 4) }, 1);
        var g = MissileStackView.Layout(stack);

        var body = g.SliceOutline(0, 1);
        Assert.That(body, Has.Count.EqualTo(4));
        Assert.That(body.All(p => Math.Abs(p.Y) == 0.5));

        var nose = g.SliceOutline(2, 4);
        Assert.That(nose, Has.Count.EqualTo(2 + 2 * (Pulsar4X.Api.MissileNoseProfile.Stations - 1) + 1), "tail corners, the nose stations top and bottom, one tip");
        Assert.That(nose.Count(p => p.X == 4), Is.EqualTo(1));
        Assert.That(nose.Max(p => p.Y), Is.EqualTo(0.5));
        Assert.That(nose.All(p => Math.Abs(Math.Abs(p.Y) - g.RadiusAt(p.X)) < 1e-12), "every point on the casing");
        Assert.That(IsConvex(nose), "the casing slice stays convex for clipping and ImGui's convex fill");
    }

    [Test]
    public void SectionAt_HitsInsideTheCasingOnly()
    {
        var stack = new MissileStack("m", new[] { Section(MissileSectionKind.Warhead, 2), Section(MissileSectionKind.Engine, 2) }, 1);
        var g = MissileStackView.Layout(stack);

        Assert.That(MissileStackView.SectionAt(g, new Vec2(0.2, 0))!.Section.Kind, Is.EqualTo(MissileSectionKind.Engine));
        Assert.That(MissileStackView.SectionAt(g, new Vec2(3.0, 0.1))!.Section.Kind, Is.EqualTo(MissileSectionKind.Warhead));
        Assert.That(MissileStackView.SectionAt(g, new Vec2(1, 0.6)), Is.Null, "outside the radius");
        Assert.That(MissileStackView.SectionAt(g, new Vec2(3.95, 0.4)), Is.Null, "outside the nose");
    }

    [Test]
    public void Layout_OfAnEmptyOrZeroSizedStack_PlacesNothing()
    {
        var empty = new MissileStack("m", Array.Empty<MissileStackSection>(), 1);
        Assert.That(MissileStackView.Layout(empty).Sections, Is.Empty);
        var one = new MissileStack("m", new[] { Section(MissileSectionKind.Fuel, 1) }, 1);
        Assert.That(MissileStackView.Layout(one, double.NaN).Sections, Is.Empty);
        var flat = new MissileStack("m", new[] { Section(MissileSectionKind.Fuel, 0) }, 1);
        Assert.That(MissileStackView.Layout(flat).Sections, Is.Empty);
    }

    /// <summary>Whether a polygon turns the same way at every vertex (collinear points allowed).</summary>
    static bool IsConvex(IReadOnlyList<Vec2> poly)
    {
        int sign = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            var c = poly[(i + 2) % poly.Count];
            double cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            if (Math.Abs(cross) < 1e-12)
                continue;
            int s = Math.Sign(cross);
            if (sign != 0 && s != sign)
                return false;
            sign = s;
        }
        return true;
    }
}

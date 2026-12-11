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
            MissileSectionKind.Warhead, MissileSectionKind.Guidance, MissileSectionKind.Fuel, MissileSectionKind.Engine,
        }));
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

    [Test]
    public void Layout_FillsTheBodyNoseFirst_InMassShare_WithAMinimumShare()
    {
        var stack = new MissileStack("m", new[]
        {
            new MissileStackSection(MissileSectionKind.Warhead, "w", 50, 1, null, Array.Empty<MissileStack>()),
            new MissileStackSection(MissileSectionKind.Guidance, "g", 0.001, 1, null, Array.Empty<MissileStack>()),
            new MissileStackSection(MissileSectionKind.Engine, "e", 50, 1, null, Array.Empty<MissileStack>()),
        });

        var g = MissileStackView.Layout(stack, 4, 1);

        Assert.That(g.Sections[0].NoseX_m, Is.EqualTo(4));
        Assert.That(g.Sections[^1].TailX_m, Is.EqualTo(0));
        for (int i = 1; i < g.Sections.Count; i++)
            Assert.That(g.Sections[i].NoseX_m, Is.EqualTo(g.Sections[i - 1].TailX_m).Within(1e-12), "sections touch");
        Assert.That(g.Sections[1].Length_m / 4, Is.GreaterThanOrEqualTo(MissileStackView.MinSectionShare / 1.1 - 1e-12), "tiny part still visible");
        Assert.That(g.Sections[0].Length_m, Is.EqualTo(g.Sections[2].Length_m).Within(1e-12), "equal masses, equal lengths");
    }

    [Test]
    public void Layout_NoseConeAndFins_AreSizedFromTheBody()
    {
        var stack = new MissileStack("m", new[] { new MissileStackSection(MissileSectionKind.Warhead, "w", 1, 1, null, Array.Empty<MissileStack>()) });

        var g = MissileStackView.Layout(stack, 4, 1);

        Assert.That(g.NoseLength_m, Is.EqualTo(Math.Min(MissileStackView.NoseLengthToDiameter * 1, MissileStackView.MaxNoseFraction * 4)));
        Assert.That(g.RadiusAt(0.5), Is.EqualTo(0.5));
        Assert.That(g.RadiusAt(4 - g.NoseLength_m / 2), Is.EqualTo(0.25).Within(1e-12), "halfway up the cone");
        Assert.That(g.RadiusAt(4), Is.EqualTo(0));
        Assert.That(g.Fins(), Has.Length.EqualTo(2));
        Assert.That(g.Bounds.MaxY, Is.EqualTo(0.5 + MissileStackView.FinSpanToDiameter).Within(1e-12));
    }

    [Test]
    public void SliceOutline_IsARectangleInTheBody_AndTapersIntoTheNose()
    {
        var stack = new MissileStack("m", new[] { new MissileStackSection(MissileSectionKind.Warhead, "w", 1, 1, null, Array.Empty<MissileStack>()) });
        var g = MissileStackView.Layout(stack, 4, 1);

        var body = g.SliceOutline(0, 1);
        Assert.That(body, Has.Count.EqualTo(4));
        Assert.That(body.All(p => Math.Abs(p.Y) == 0.5));

        var nose = g.SliceOutline(2, 4);
        Assert.That(nose, Has.Count.EqualTo(5), "tail corners, cone start top/bottom, one tip");
        Assert.That(nose.Count(p => p.X == 4), Is.EqualTo(1));
        Assert.That(nose.Max(p => p.Y), Is.EqualTo(0.5));
    }

    [Test]
    public void SectionAt_HitsInsideTheCasingOnly()
    {
        var stack = MissileStackView.Build("m", new List<(ComponentDesign, int)> { (Warhead(), 1), (Engine(), 1) }, 0);
        var g = MissileStackView.Layout(stack, 4, 1);

        Assert.That(MissileStackView.SectionAt(g, new Vec2(0.2, 0))!.Section.Kind, Is.EqualTo(MissileSectionKind.Engine));
        Assert.That(MissileStackView.SectionAt(g, new Vec2(3.0, 0.1))!.Section.Kind, Is.EqualTo(MissileSectionKind.Warhead));
        Assert.That(MissileStackView.SectionAt(g, new Vec2(1, 0.6)), Is.Null, "outside the radius");
        Assert.That(MissileStackView.SectionAt(g, new Vec2(3.95, 0.4)), Is.Null, "outside the nose cone");
    }

    [Test]
    public void Layout_OfAnEmptyOrZeroSizedStack_PlacesNothing()
    {
        var empty = new MissileStack("m", Array.Empty<MissileStackSection>());
        Assert.That(MissileStackView.Layout(empty, 4, 1).Sections, Is.Empty);
        var one = new MissileStack("m", new[] { new MissileStackSection(MissileSectionKind.Fuel, "f", 1, 1, null, Array.Empty<MissileStack>()) });
        Assert.That(MissileStackView.Layout(one, double.NaN, 1).Sections, Is.Empty);
    }
}

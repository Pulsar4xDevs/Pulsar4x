using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Ship designer 1222b: a radial ring of parts (three engines round the stern, a ring of radial tanks) is held as one: with nothing
/// in its middle, a hub on its axis joined along the spine to the part fore of it, and a spoke from the hub out to every member;
/// with a part tucked in its middle, a spoke from that part out to every member and no hub. Never one strut to one member.
/// </summary>
[TestFixture]
public class RadialRingStructureTests
{
    const double Radius = 3;

    static SlotPlacement Part(string id, string design, double x, double y, double z, double length, double width, double height)
        => new() { SlotId = id, ComponentDesignId = design, RectM = new RectM(x, y, length, width), ZM = z, HeightM = height };

    /// <summary>A ring of <paramref name="count"/> engines at X -20, one at the top and the rest evenly round, and a tank fore of it.</summary>
    static List<SlotPlacement> RingAndTank(int count)
    {
        var slots = Enumerable.Range(0, count).Select(k =>
        {
            double a = Math.PI / 2 + 2 * Math.PI * k / count;
            return Part("engine-" + k, "raptor", -20, Radius * Math.Cos(a), Radius * Math.Sin(a), 4, 2, 2);
        }).ToList();
        slots.Add(Part("tank", "tank", -10, 0, 0, 6, 4, 4));
        return slots;
    }

    static ShipLayout Layout(IEnumerable<SlotPlacement> slots) => new()
    {
        StyleId = "test", SliceDepthM = 8, ArmorOutlineM = Polygon2.FromRect(new RectM(-10, 0, 30, 10)), Slots = slots.ToList(),
    };

    static List<SupportStrut> Supports(ShipLayout layout) => ShipSupports.For(layout, _ => 1000, 2700, 2e8, 7e10);

    [TestCase(3)]
    [TestCase(4)]
    [TestCase(6)]
    public void AnEmptyCentredRing_GetsAHubOnItsAxis_AndASpokeToEveryMember(int count)
    {
        var layout = Layout(RingAndTank(count));
        var supports = Supports(layout);
        var hub = supports.Single(s => s.Hub);
        Assert.That(hub.ForeSlotId, Is.EqualTo("tank"), "the hub joins the ring along the spine to the part fore of it");
        Assert.That(hub.AftSlotId, Is.Null);
        Assert.That(hub.Radial, Is.False);
        Assert.That(hub.PlanRect.Centre.Y, Is.EqualTo(0).Within(1e-9), "on the ring's axis");
        Assert.That(hub.PlanRect.MinX, Is.EqualTo(-20).Within(1e-9), "from the ring's station");
        Assert.That(hub.PlanRect.MaxX, Is.EqualTo(-13).Within(1e-9), "to the tank's aft edge");

        var spokes = supports.Where(s => s.Spoke != null).ToList();
        Assert.That(spokes.Select(s => s.ForeSlotId).OrderBy(id => id), Is.EqualTo(Enumerable.Range(0, count).Select(k => "engine-" + k)),
            "one spoke out to every member");
        Assert.That(spokes.All(s => s.AftSlotId == hub.Id && s.Radial), Is.True, "every spoke branches off the hub");
        Assert.That(supports.Where(s => s.Spoke == null && s != hub).Select(s => s.AftSlotId), Has.None.StartsWith("engine-"),
            "nothing rests on a single member");
        foreach (var spoke in spokes)
        {
            var member = layout.Find(spoke.ForeSlotId)!;
            var line = spoke.Spoke!.Value;
            // Out from the axis toward the member, stopping at its inner edge.
            double dy = member.RectM.Centre.Y, dz = member.ZM;
            double toR = Math.Sqrt(line.ToY * line.ToY + line.ToZ * line.ToZ), fromR = Math.Sqrt(line.FromY * line.FromY + line.FromZ * line.FromZ);
            Assert.That(line.ToY * dz - line.ToZ * dy, Is.EqualTo(0).Within(1e-9), "along the member's direction");
            Assert.That(line.ToY * dy + line.ToZ * dz, Is.GreaterThan(0));
            Assert.That(toR, Is.LessThan(Radius).And.GreaterThan(fromR), "from the hub to the member's inner edge");
            Assert.That(spoke.PlanRect.Centre.X, Is.EqualTo(-20).Within(1e-9), "at the ring's station");
        }
    }

    [Test]
    public void ARingAlone_StillGetsItsOwnHub()
    {
        var supports = Supports(Layout(RingAndTank(3).Where(s => s.SlotId != "tank")));
        var hub = supports.Single(s => s.Hub);
        Assert.That(hub.PlanRect.MinX, Is.EqualTo(-22).Within(1e-9), "as long as the ring");
        Assert.That(hub.PlanRect.MaxX, Is.EqualTo(-18).Within(1e-9));
        Assert.That(supports.Count(s => s.Spoke != null && s.AftSlotId == hub.Id), Is.EqualTo(3));
    }

    [Test]
    public void ACentralPartTuckedInTheRing_AnchorsTheSpokes_AndNoHubIsMade()
    {
        var slots = RingAndTank(3);
        slots.Add(Part("core", "reactor", -20, 0, 0, 4, 1.5, 1.5));
        var layout = Layout(slots);
        var ring = ShipSupports.RingsOf(layout.Slots).Single();
        Assert.That(ring.Central?.SlotId, Is.EqualTo("core"));

        var supports = Supports(layout);
        Assert.That(supports.Any(s => s.Hub), Is.False, "no empty hub in the core's place");
        var spokes = supports.Where(s => s.Spoke != null).ToList();
        Assert.That(spokes, Has.Count.EqualTo(3));
        Assert.That(spokes.All(s => s.AftSlotId == "core"), Is.True, "every spoke branches off the central part");
        foreach (var spoke in spokes)
        {
            var line = spoke.Spoke!.Value;
            double fromR = Math.Sqrt(line.FromY * line.FromY + line.FromZ * line.FromZ);
            Assert.That(fromR, Is.GreaterThanOrEqualTo(0.75 - 1e-9), "from the core's surface, not its middle");
            Assert.That(spoke.LengthM, Is.LessThan(Radius));
        }
        Assert.That(supports.Single(s => s.ForeSlotId == "tank").AftSlotId, Is.EqualTo("core"), "the tank rests on the core, not on one engine");
    }

    [Test]
    public void StackedDecksAndPairs_AreNoRing()
    {
        // Three copies stacked in decks at one spot of the plan, and a pair either side: neither spreads both across and up.
        var decks = Enumerable.Range(0, 3).Select(k => Part("deck-" + k, "bunk", 0, 0, -2 + 2 * k, 3, 3, 1.8)).ToList();
        var pair = new[] { Part("p", "tank", 10, 2, 0, 3, 3, 3), Part("s", "tank", 10, -2, 0, 3, 3, 3) };
        Assert.That(ShipSupports.RingsOf(decks.Concat(pair).ToList()), Is.Empty);
        Assert.That(ShipSupports.RingsOf(RingAndTank(3)), Has.Count.EqualTo(1));
    }
}

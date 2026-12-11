using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>The designer's layout canvas: plan-to-screen mapping, hit tests and colour groups.</summary>
[TestFixture]
public class ShipLayoutViewTests
{
    static SlotPlacement Slot(string id, RectM rect) => new() { SlotId = id, ComponentDesignId = "c", RectM = rect };

    static ShipLayout Layout(params SlotPlacement[] slots) => new()
    {
        StyleId = "default",
        Slots = slots,
        ArmorOutlineM = Polygon2.FromRect(new RectM(0, 0, 20, 4)),
        SliceDepthM = 1,
    };

    [Test]
    public void Fit_PutsTheNoseLeftAndPortDown_AndRoundTrips()
    {
        var t = ShipLayoutView.Fit(new RectM(0, 0, 20, 4), new Vector2(100, 50), new Vector2(240, 140), 20);

        var nose = t.ToScreen(10, 0);
        var tail = t.ToScreen(-10, 0);
        var port = t.ToScreen(0, 2);
        var starboard = t.ToScreen(0, -2);
        Assert.That(nose.X, Is.LessThan(tail.X), "the nose (+X) points left");
        Assert.That(port.Y, Is.GreaterThan(starboard.Y), "half a turn, not a mirror: port (+Y) is down the screen");
        Assert.That(tail.X - nose.X, Is.EqualTo(200f).Within(1e-3), "20 m fills the 200 px between the margins");
        Assert.That((nose + tail) / 2, Is.EqualTo(new Vector2(220, 120)), "centred in the canvas");

        var back = t.ToPlan(t.ToScreen(3.5, -1.25));
        Assert.That(back.X, Is.EqualTo(3.5).Within(1e-4));
        Assert.That(back.Y, Is.EqualTo(-1.25).Within(1e-4));

        // A drag to the left on screen moves a slot fore.
        var grabbed = t.ToPlan(new Vector2(200, 100));
        var dropped = t.ToPlan(new Vector2(180, 100));
        Assert.That(dropped.X - grabbed.X, Is.EqualTo(20 / t.Scale).Within(1e-4));
        Assert.That(dropped.Y, Is.EqualTo(grabbed.Y).Within(1e-6));
    }

    [Test]
    public void ScreenBox_OfARect_IsTopLeftToBottomRight()
    {
        var t = ShipLayoutView.Fit(new RectM(0, 0, 20, 4), new Vector2(100, 50), new Vector2(240, 140), 20);
        var rect = new RectM(5, 1, 2, 1); // fore and to port
        var (min, max) = t.ToScreen(rect);
        Assert.That(min.X, Is.LessThan(max.X));
        Assert.That(min.Y, Is.LessThan(max.Y));
        Assert.That(min, Is.EqualTo(t.ToScreen(rect.MaxX, rect.MinY)), "top left is the fore, starboard corner");
        Assert.That(max, Is.EqualTo(t.ToScreen(rect.MinX, rect.MaxY)), "bottom right is the aft, port corner");
        Assert.That(ShipLayoutView.SlotAt(new ShipLayout
        {
            StyleId = "default",
            Slots = new[] { new SlotPlacement { SlotId = "a", ComponentDesignId = "c", RectM = rect } },
            ArmorOutlineM = Polygon2.FromRect(new RectM(0, 0, 20, 4)),
            SliceDepthM = 1,
        }, t.ToPlan((min + max) / 2))?.SlotId, Is.EqualTo("a"), "the middle of the drawn box hits the slot");
    }

    [Test]
    public void PlanBounds_TakeInSlotsOutsideTheArmour()
    {
        var layout = Layout(Slot("far", new RectM(30, 0, 2, 2)));
        var bounds = ShipLayoutView.PlanBounds(layout);
        Assert.That(bounds.MinX, Is.EqualTo(-10));
        Assert.That(bounds.MaxX, Is.EqualTo(31));
    }

    [Test]
    public void SlotAt_PicksTheSmallestSlotUnderThePoint()
    {
        var hull = Slot("hull", new RectM(0, 0, 10, 2));
        var dish = Slot("dish", new RectM(1, 0, 1, 1));
        var layout = Layout(hull, dish);

        Assert.That(ShipLayoutView.SlotAt(layout, new Vec2(1.2, 0.1))!.SlotId, Is.EqualTo("dish"));
        Assert.That(ShipLayoutView.SlotAt(layout, new Vec2(-3, 0))!.SlotId, Is.EqualTo("hull"));
        Assert.That(ShipLayoutView.SlotAt(layout, new Vec2(0, 3)), Is.Null);
    }

    [Test]
    public void GroupOf_ColoursEveryCategory_AndSnapUsesATenthOfAMetre()
    {
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Engines), Is.EqualTo(LayoutColourGroup.Engine));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Weapons), Is.EqualTo(LayoutColourGroup.Weapon));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Fuel), Is.EqualTo(LayoutColourGroup.FuelTank));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Sensors), Is.EqualTo(LayoutColourGroup.Sensor));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Bridge), Is.EqualTo(LayoutColourGroup.Crew));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Solar), Is.EqualTo(LayoutColourGroup.Power));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Cargo), Is.EqualTo(LayoutColourGroup.Cargo));
        Assert.That(ShipLayoutView.GroupOf(CoreCategory.Radiator), Is.EqualTo(LayoutColourGroup.Other));

        var colours = System.Enum.GetValues<LayoutColourGroup>().Select(ShipLayoutView.ColourOf).ToList();
        Assert.That(colours.Distinct().Count(), Is.EqualTo(colours.Count), "every group has its own colour");
        Assert.That(ShipLayoutView.Snap(1.234), Is.EqualTo(1.2).Within(1e-9));
    }
}

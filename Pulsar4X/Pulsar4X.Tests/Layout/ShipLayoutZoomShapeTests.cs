using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Layout;

/// <summary>The layout view's zoom and pan, and how a component's multi-zone shape lies on the ship.</summary>
[TestFixture]
public class ShipLayoutZoomShapeTests
{
    static readonly Vector2 Origin = new(100, 50);
    static readonly Vector2 Size = new(400, 200);

    static PlanTransform Fit() => ShipLayoutView.Fit(new RectM(0, 0, 20, 4), Origin, Size, 20);

    static SlotPlacement Slot(RectM rect, int rotation = 0) => new() { SlotId = "s", ComponentDesignId = "c", RectM = rect, RotationDeg = rotation };

    [Test]
    public void Fit_ViewportAppliesAsTheIdentity()
    {
        var fit = Fit();
        var t = PlanViewport.Fit.Apply(fit, Origin, Size);
        Assert.That(t.Origin, Is.EqualTo(fit.Origin));
        Assert.That(t.Scale, Is.EqualTo(fit.Scale));
        Assert.That(PlanViewport.Fit.IsFit);
        Assert.That(PlanViewport.Fit.Percent, Is.EqualTo(100));
    }

    [Test]
    public void ZoomAt_KeepsThePlanPointUnderTheCursor()
    {
        var fit = Fit();
        var view = PlanViewport.Fit;
        var cursor = new Vector2(180, 90);
        var before = view.Apply(fit, Origin, Size).ToPlan(cursor);
        foreach (float factor in new[] { 1.15f, 1.15f, 2f, 0.7f, 3f })
        {
            view = view.ZoomAt(cursor, Origin, Size, factor);
            var after = view.Apply(fit, Origin, Size).ToPlan(cursor);
            Assert.That(after.X, Is.EqualTo(before.X).Within(1e-3));
            Assert.That(after.Y, Is.EqualTo(before.Y).Within(1e-3));
        }
        Assert.That(view.Zoom, Is.GreaterThan(1f));
    }

    [Test]
    public void ZoomAt_ScalesThePlanByTheFactor_AndClamps()
    {
        var fit = Fit();
        var view = PlanViewport.Fit.ZoomAt(new Vector2(300, 150), Origin, Size, 2f);
        Assert.That(view.Apply(fit, Origin, Size).Scale, Is.EqualTo(fit.Scale * 2f).Within(1e-4));
        Assert.That(view.Percent, Is.EqualTo(200));

        var big = PlanViewport.Fit;
        for (int i = 0; i < 40; i++) big = big.ZoomAt(Origin, Origin, Size, 2f);
        Assert.That(big.Zoom, Is.EqualTo(PlanViewport.MaxZoom));
        var small = PlanViewport.Fit;
        for (int i = 0; i < 40; i++) small = small.ZoomAt(Origin, Origin, Size, 0.5f);
        Assert.That(small.Zoom, Is.EqualTo(PlanViewport.MinZoom));
    }

    [Test]
    public void ZoomedAboutTheCentre_KeepsTheCanvasCentrePlanPoint()
    {
        var fit = Fit();
        var centre = Origin + Size / 2;
        var view = PlanViewport.Fit.Panned(new Vector2(30, -12));
        var before = view.Apply(fit, Origin, Size).ToPlan(centre);
        var zoomed = view.Zoomed(2.5f);
        var after = zoomed.Apply(fit, Origin, Size).ToPlan(centre);
        Assert.That(after.X, Is.EqualTo(before.X).Within(1e-3));
        Assert.That(after.Y, Is.EqualTo(before.Y).Within(1e-3));
        // Zooming in about the centre of a plan centred in the canvas leaves it centred.
        var plain = PlanViewport.Fit.Zoomed(4f).Apply(fit, Origin, Size);
        Assert.That(plain.ToScreen(0, 0).X, Is.EqualTo(centre.X).Within(1e-2));
    }

    [Test]
    public void Pan_MovesTheViewByThePixelDelta_AndKeepsTheNoseLeft()
    {
        var fit = Fit();
        var plain = PlanViewport.Fit.ZoomAt(new Vector2(250, 100), Origin, Size, 3f);
        var panned = plain.Panned(new Vector2(-25, 14));
        var a = plain.Apply(fit, Origin, Size).ToScreen(3, 0.5);
        var b = panned.Apply(fit, Origin, Size).ToScreen(3, 0.5);
        Assert.That(b.X - a.X, Is.EqualTo(-25f).Within(1e-3));
        Assert.That(b.Y - a.Y, Is.EqualTo(14f).Within(1e-3));

        var t = panned.Apply(fit, Origin, Size);
        Assert.That(t.ToScreen(5, 0).X, Is.LessThan(t.ToScreen(-5, 0).X), "nose (+X) still points left");
        Assert.That(t.ToScreen(0, 1).Y, Is.GreaterThan(t.ToScreen(0, -1).Y), "port (+Y) still down");
        var back = t.ToPlan(t.ToScreen(7.5, -1.25));
        Assert.That(back.X, Is.EqualTo(7.5).Within(1e-3));
        Assert.That(back.Y, Is.EqualTo(-1.25).Within(1e-3));
    }

    [Test]
    public void WheelFactor_IsReciprocalForOppositeNotches()
    {
        Assert.That(PlanViewport.WheelFactor(1) * PlanViewport.WheelFactor(-1), Is.EqualTo(1f).Within(1e-5));
        Assert.That(PlanViewport.WheelFactor(1), Is.GreaterThan(1f));
        Assert.That(PlanViewport.WheelFactor(0), Is.EqualTo(1f));
    }

    [Test]
    public void ZoneBounds_UnrotatedSlot_FollowsTheEnvelopeFractions()
    {
        var slot = Slot(new RectM(5, 1, 10, 4)); // x 0..10, y -1..3
        var fore = new ShapeZone { Id = "fore", X = 0.5, W = 0.5, H = 0.5 };
        var r = ShipLayoutShapes.ZoneBounds(slot, fore);
        Assert.That((r.MinX, r.MaxX), Is.EqualTo((5.0, 10.0)));
        Assert.That(r.MinY, Is.EqualTo(0.0).Within(1e-9));
        Assert.That(r.MaxY, Is.EqualTo(2.0).Within(1e-9));

        var port = new ShapeZone { Id = "p", Side = ShapeSide.Port, X = 0, W = 1, H = 0.25 };
        var pr = ShipLayoutShapes.ZoneBounds(slot, port);
        Assert.That(pr.MaxY, Is.EqualTo(3.0).Within(1e-9), "a port zone sits on the +Y edge");
        Assert.That(pr.MinY, Is.EqualTo(2.0).Within(1e-9));
        var star = ShipLayoutShapes.ZoneBounds(slot, new ShapeZone { Side = ShapeSide.Starboard, W = 1, H = 0.25 });
        Assert.That(star.MinY, Is.EqualTo(-1.0).Within(1e-9));
        Assert.That(star.MaxY, Is.EqualTo(0.0).Within(1e-9));
    }

    [Test]
    public void ZoneBounds_RotatedSlot_TurnsTheForeEndToPortAt90()
    {
        // Turned 90: its fore end points to port (+Y). The slot rect is 4 long (X) by 10 wide (Y); the component is 10 by 4.
        var slot = Slot(new RectM(0, 0, 4, 10), 90);
        var fore = new ShapeZone { Id = "fore", X = 0.75, W = 0.25, H = 1 };
        var r = ShipLayoutShapes.ZoneBounds(slot, fore);
        Assert.That(r.MinY, Is.EqualTo(2.5).Within(1e-9));
        Assert.That(r.MaxY, Is.EqualTo(5.0).Within(1e-9));
        Assert.That(r.MinX, Is.EqualTo(-2.0).Within(1e-9));
        Assert.That(r.MaxX, Is.EqualTo(2.0).Within(1e-9));

        var half = Slot(new RectM(0, 0, 10, 4), 180);
        var turned = ShipLayoutShapes.ZoneBounds(half, new ShapeZone { X = 0.75, W = 0.25, H = 1 });
        Assert.That(turned.MaxX, Is.EqualTo(-2.5).Within(1e-9), "turned half a turn, the fore end is aft");
        Assert.That(turned.MinX, Is.EqualTo(-5.0).Within(1e-9));
    }

    [Test]
    public void Project_ATankFallback_IsAWallAndAHollow_WithTheRimInMetres()
    {
        var cost = new System.Collections.Generic.Dictionary<string, long> { ["steel"] = 10 };
        var spec = ComponentShapes.Tank(cost, "fuel");
        var slot = Slot(new RectM(0, 0, 10, 4));
        var pieces = ShipLayoutShapes.Project(slot, spec);
        Assert.That(pieces.Count, Is.EqualTo(2));
        Assert.That(pieces[0].Zone.Op, Is.EqualTo(ZoneOp.Shell));
        Assert.That(pieces[0].RimM, Is.EqualTo(0.05 * 4).Within(1e-9), "thickness is a fraction of the smaller side");
        Assert.That(pieces[1].Zone.Contents, Is.EqualTo("fuel"));
        Assert.That(pieces[1].Bounds.Length, Is.EqualTo(9.0).Within(1e-9));
        Assert.That(pieces[1].Bounds.Width, Is.EqualTo(3.6).Within(1e-9));
    }

    [Test]
    public void ZoneAt_ShellRimThenContentsBehindIt_AndDiscCorners()
    {
        var cost = new System.Collections.Generic.Dictionary<string, long> { ["steel"] = 10 };
        var pieces = ShipLayoutShapes.Project(Slot(new RectM(0, 0, 10, 4)), ComponentShapes.Tank(cost, "fuel"));
        Assert.That(ShipLayoutShapes.ZoneAt(pieces, new Vec2(0, 0))!.Zone.Id, Is.EqualTo("contents"), "the hollow is found inside the shell");
        Assert.That(ShipLayoutShapes.ZoneAt(pieces, new Vec2(4.95, 0))!.Zone.Id, Is.EqualTo("wall"), "the rim at the fore end");
        Assert.That(ShipLayoutShapes.ZoneAt(pieces, new Vec2(6, 0)), Is.Null, "outside the envelope");

        var disc = new ComponentShapeSpec { Zones = { new ShapeZone { Id = "d", Op = ZoneOp.Disc, X = 0, W = 1, H = 1 } } };
        var dp = ShipLayoutShapes.Project(Slot(new RectM(0, 0, 4, 4)), disc);
        Assert.That(ShipLayoutShapes.ZoneAt(dp, new Vec2(0, 0)), Is.Not.Null);
        Assert.That(ShipLayoutShapes.ZoneAt(dp, new Vec2(1.9, 1.9)), Is.Null, "the corner of a disc's box is empty");
    }

    [Test]
    public void ZoneAt_LaterZoneCoversEarlier()
    {
        var spec = new ComponentShapeSpec
        {
            Zones = { new ShapeZone { Id = "body", X = 0, W = 1, H = 1 }, new ShapeZone { Id = "core", X = 0.25, W = 0.5, H = 0.5 } },
        };
        var pieces = ShipLayoutShapes.Project(Slot(new RectM(0, 0, 8, 4)), spec);
        Assert.That(ShipLayoutShapes.ZoneAt(pieces, new Vec2(0, 0))!.Zone.Id, Is.EqualTo("core"));
        Assert.That(ShipLayoutShapes.ZoneAt(pieces, new Vec2(3.5, 1.5))!.Zone.Id, Is.EqualTo("body"));
    }

    [Test]
    public void Hardpoint_YZeroIsThePortEdge_AndFollowsTheRotation()
    {
        var spec = new ComponentShapeSpec { Hardpoints = { new ShapeHardpoint { Id = "h", X = 1, Y = 0 } } };
        var p = ShipLayoutShapes.Hardpoints(Slot(new RectM(2, 0, 10, 4)), spec)[0].Point;
        Assert.That(p.X, Is.EqualTo(7.0).Within(1e-9), "X = 1 is the fore end");
        Assert.That(p.Y, Is.EqualTo(2.0).Within(1e-9), "Y = 0 is the port edge, +Y");
        var turned = ShipLayoutShapes.Hardpoints(Slot(new RectM(0, 0, 4, 10), 90), spec)[0].Point;
        Assert.That(turned.Y, Is.EqualTo(5.0).Within(1e-9), "turned 90 the fore end points to port");
        Assert.That(turned.X, Is.EqualTo(-2.0).Within(1e-9), "and the port edge points aft");
    }

    [Test]
    public void ZoneColour_ContentsAreFixed_StructureFollowsTheCategoryAndIsStable()
    {
        var category = ShipLayoutView.ColourOf(LayoutColourGroup.Engine);
        var fuel = new ShapeZone { Id = "f", Contents = "fuel" };
        Assert.That(ShipLayoutShapes.ZoneColour(fuel, category), Is.EqualTo(ShipLayoutShapes.ContentsColour("fuel")!.Value));
        Assert.That(ShipLayoutShapes.ZoneColour(fuel, ShipLayoutView.ColourOf(LayoutColourGroup.Crew)),
            Is.EqualTo(ShipLayoutShapes.ZoneColour(fuel, category)), "contents do not follow the category");

        var steel = new ShapeZone { Id = "a", Resources = { ["steel"] = 1 } };
        var steelAgain = new ShapeZone { Id = "b", Resources = { ["steel"] = 3, ["copper"] = 1 } };
        Assert.That(ShipLayoutShapes.ZoneColour(steel, category), Is.EqualTo(ShipLayoutShapes.ZoneColour(steelAgain, category)), "same main resource, same shade");
        var c = ShipLayoutShapes.ZoneColour(steel, category);
        Assert.That(c.X, Is.LessThanOrEqualTo(category.X + 1e-6f));
        Assert.That(c.X / Math.Max(c.Y, 1e-6f), Is.EqualTo(category.X / category.Y).Within(1e-3), "keeps the category's hue");
        var wall = new ShapeZone { Id = "w", Op = ZoneOp.Shell, Resources = { ["steel"] = 1 } };
        Assert.That(ShipLayoutShapes.ZoneColour(wall, category).X, Is.LessThan(c.X), "a wall is darker than a block of the same material");
        Assert.That(ShipLayoutShapes.ContentsColour(null), Is.Null);
    }

    [Test]
    public void LayoutBandHeight_ExpandedTakesMostOfTheWindow()
    {
        float normal = ShipLayoutView.BandHeight(800f, false);
        float expanded = ShipLayoutView.BandHeight(800f, true);
        Assert.That(expanded, Is.GreaterThan(normal));
        Assert.That(expanded, Is.LessThanOrEqualTo(800f * 0.88f + 1e-3f));
        Assert.That(800f - expanded, Is.GreaterThanOrEqualTo(90f), "the top panels keep a strip");
        Assert.That(ShipLayoutView.BandHeight(300f, true), Is.GreaterThanOrEqualTo(ShipLayoutView.BandHeight(300f, false)));
    }
}

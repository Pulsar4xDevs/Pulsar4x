using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.Colonies;

/// <summary>The colony window's Layout tab without ImGui: fitting, zooming about the mouse, hit tests and tooltips.</summary>
[TestFixture]
public class ColonyLayoutMathTests
{
    static ColonyLotView Lot(string name, double minX, double minY, params ColonyZoneView[] zones)
        => new("d-" + name, name, "T " + name, "mine", 2, 1, 10, 4, 8, 5000, minX, minY, 22, 4,
            new List<ColonyCellView> { new(minX + 5, minY + 2, 1), new(minX + 17, minY + 2, 1) }, zones);

    static ColonyZoneView Zone(string id, string op, double minX, double minY, double maxX, double maxY, double rim = 0)
        => new(id, op, minX, minY, maxX, maxY, rim, null, "iron", 0.5);

    [Test]
    public void Fit_ShowsTheWholeStrip_Centred()
    {
        var view = new ColonyLayoutView(200, 50, new List<ColonyLotView>());
        var camera = ColonyLayoutMath.Fit(view, 1000, 500);
        Assert.That(camera.PxPerM, Is.EqualTo(0.92 * 5).Within(1e-9), "width-limited: 1000 px over 200 m");
        var corner = camera.ToScreen(100, 25, 500, 250);
        Assert.That(corner.X, Is.LessThanOrEqualTo(1000));
        Assert.That(corner.Y, Is.GreaterThanOrEqualTo(0), "north is up");
    }

    [Test]
    public void Side_FitsTheWholeCut_AndHitsTheColumnAndThePieceUnderTheMouse()
    {
        var lot = Lot("Mine", 0, 0, Zone("hall", "shell", -5, -2, 0, 2), Zone("tower", "rect", 0, -2, 5, 2));
        var pieces = new List<ColonyPieceView> { new(0, -5, 0, 0, 6, true, 0.5), new(1, 1, 0, 3, 8) };
        var cuts = new List<ColonyPieceView> { new(-1, -4, -3, -1, 0) };
        var side = new ColonySideView(40, 8, -3, 4, 16, new List<ColonySideLotView>
        {
            new(0, -20, 2, 8, new List<ColonyCellView> { new(-15, 0, 3), new(-3, 0, 1) }, pieces, cuts),
        });
        var view = new ColonyLayoutView(30, 10, new List<ColonyLotView> { lot }, side);

        var camera = ColonyLayoutMath.FitSide(side, 1000, 500);
        Assert.That(camera.PxPerM, Is.EqualTo(0.92 * 500 / 24).Within(1e-9), "height-limited: 500 px over 8 m of roofs and 16 m of ground");
        Assert.That(camera.ToScreen(0, 8, 500, 250).Y, Is.GreaterThanOrEqualTo(0), "the roof is on the canvas");
        Assert.That(camera.ToScreen(0, -16, 500, 250).Y, Is.LessThanOrEqualTo(500), "so is the bottom of the ground");

        var tower = ColonyLayoutMath.HitTestSide(view, -15 + 2, 7);
        Assert.That(tower, Is.Not.Null);
        Assert.That((tower!.Value.Cell, tower.Value.Zone, tower.Value.Units), Is.EqualTo((0, 1, 3)));
        Assert.That(ColonyLayoutMath.Tooltip(tower.Value), Does.Contain("stands for 3 installations"));
        Assert.That(ColonyLayoutMath.HitTestSide(view, -3 - 4.8, 3)!.Value.Zone, Is.EqualTo(0), "on the hall's wall");
        Assert.That(ColonyLayoutMath.HitTestSide(view, -3 - 2.5, 3)!.Value.Zone, Is.EqualTo(-1), "inside the hall: the column, no zone");
        Assert.That(ColonyLayoutMath.HitTestSide(view, -3, 20), Is.Null, "the sky above the column");
        Assert.That(ColonyLayoutMath.HitTestSide(view, 10, 3), Is.Null, "past the lot");
        Assert.That(ColonyLayoutMath.HitTestSide(view with { Side = null }, -13, 7), Is.Null);
    }

    [Test]
    public void ZoomAbout_KeepsThePointUnderTheMouse()
    {
        var camera = new ColonyLayoutCamera(10, -5, 2);
        var before = camera.ToScreen(40, 30, 300, 200);
        var zoomed = ColonyLayoutMath.ZoomAbout(camera, 3, 40, 30);
        var after = zoomed.ToScreen(40, 30, 300, 200);
        Assert.That(zoomed.PxPerM, Is.EqualTo(6).Within(1e-12));
        Assert.That(after.X, Is.EqualTo(before.X).Within(1e-3));
        Assert.That(after.Y, Is.EqualTo(before.Y).Within(1e-3));
        var (x, y) = zoomed.ToWorld(after.X, after.Y, 300, 200);
        Assert.That(x, Is.EqualTo(40).Within(1e-3));
        Assert.That(y, Is.EqualTo(30).Within(1e-3));
    }

    [Test]
    public void HitTest_FindsTheCellAndTheTopmostZone_ShellsOnlyOnTheirWall()
    {
        var zones = new[]
        {
            Zone("wall", "shell", -5, -2, 5, 2, 0.5),
            Zone("dome", "disc", -4, -1.5, 0, 1.5),
            Zone("tower", "rect", 2, -1, 3, 1),
        };
        var view = new ColonyLayoutView(100, 20, new List<ColonyLotView> { Lot("Mine", 0, 0, zones) });
        var lot = view.Lots[0];

        Assert.That(ColonyLayoutMath.HitTest(view, 50, 50), Is.Null);
        var inTower = ColonyLayoutMath.HitTest(view, 5 + 2.5, 2)!.Value;
        Assert.That(inTower.Cell, Is.EqualTo(0));
        Assert.That(lot.Zones[inTower.Zone].Id, Is.EqualTo("tower"));
        Assert.That(lot.Zones[ColonyLayoutMath.HitTest(view, 17 - 2, 2)!.Value.Zone].Id, Is.EqualTo("dome"), "second cell, centre of the dome");
        Assert.That(ColonyLayoutMath.HitTest(view, 5 + 1, 2)!.Value.Zone, Is.EqualTo(-1), "inside the wall, on no building");
        Assert.That(lot.Zones[ColonyLayoutMath.HitTest(view, 5 + 4.8, 2)!.Value.Zone].Id, Is.EqualTo("wall"));
        Assert.That(ColonyLayoutMath.HitTest(view, 5 - 3.9, 2 + 1.45)!.Value.Zone, Is.EqualTo(-1), "in the dome's box but outside its ellipse");
        Assert.That(ColonyLayoutMath.HitTest(view, 11, 2)!.Value.Cell, Is.EqualTo(-1), "the gap between cells is the lot");

        string tip = ColonyLayoutMath.Tooltip(inTower);
        Assert.That(tip, Does.Contain("Mine (T Mine)").And.Contain("2 installed, 1 operational").And.Contain("tower (rect)").And.Contain("Material: iron"));
    }

    [Test]
    public void GridStep_IsOneTwoFive_AtLeastTheMinimumApart()
    {
        Assert.That(ColonyLayoutMath.GridStepM(1), Is.EqualTo(50));
        Assert.That(ColonyLayoutMath.GridStepM(10), Is.EqualTo(5));
        Assert.That(ColonyLayoutMath.GridStepM(0.01), Is.EqualTo(5000));
        Assert.That(ColonyLayoutMath.KindColour("no-such-kind"), Is.EqualTo(ColonyLayoutMath.KindColour("other")));
        Assert.That(ColonyLayoutMath.KindColour("mine"), Is.Not.EqualTo(ColonyLayoutMath.KindColour("power")));
    }

    static ColonyPlotView Plot(string id, string role, string status, double x, double y, double heading)
        => new(id, status, role, role == "lot" ? null : "c", status == "Built" ? "i-" + id : null, status == "Built" ? "d-" + id : null,
            new ColonyPointView(x, y), 40, 20, heading, status == "Built" ? new ColonyPointView(x, y) : null, 30, 10);

    static ColonySavedLayoutView Saved(params ColonyPlotView[] plots)
        => new(1, plots, new List<ColonyWayView>(), new List<ColonyWaterLineView>(), new List<ColonyOutlineView>());

    [Test]
    public void SavedPlots_AreDrawnTurnedAtTheirSavedAngles_AndTheSharedRunwayOnceASpaceportOrAirfieldIsBuilt()
    {
        var turned = Plot("p", "lot", "Built", 100, 50, System.Math.PI / 2);
        var corners = ColonyLayoutMath.Corners(turned);
        Assert.That(corners[0].X, Is.EqualTo(110).Within(1e-9), "turned 90°: the 40 m side runs north-south");
        Assert.That(corners[0].Y, Is.EqualTo(30).Within(1e-9));
        Assert.That(corners[2].X, Is.EqualTo(90).Within(1e-9));
        Assert.That(corners[2].Y, Is.EqualTo(70).Within(1e-9));
        var footprint = ColonyLayoutMath.FootprintCorners(turned);
        Assert.That(footprint[2].Y - footprint[0].Y, Is.EqualTo(30).Within(1e-9), "what stands there, at the same angle");

        Assert.That(ColonyLayoutMath.SavedPlotAt(Saved(turned), 100, 68)?.Id, Is.EqualTo("p"), "inside the turned plot");
        Assert.That(ColonyLayoutMath.SavedPlotAt(Saved(turned), 118, 50), Is.Null, "outside it, though inside the unturned rectangle");

        var runway = Plot("r", "runway", "Reserved", 0, 0, 0.4);
        Assert.That(ColonyLayoutMath.RunwayDrawn(Saved(runway, Plot("y", "shipyard", "Built", 0, 100, 0)), runway), Is.False, "only reserved ground");
        Assert.That(ColonyLayoutMath.RunwayDrawn(Saved(runway, Plot("s", "spaceport", "Built", 0, 100, 0)), runway), Is.True);
        Assert.That(ColonyLayoutMath.RunwayDrawn(Saved(runway, Plot("a", "airfield", "Built", 0, 100, 0)), runway), Is.True);
    }
}

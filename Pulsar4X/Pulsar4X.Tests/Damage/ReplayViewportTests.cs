using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>The Hit Replay viewer's zoom, pan, impact framing and follow camera: pure viewport maths (no ImGui or SDL).</summary>
[TestFixture]
public class ReplayViewportTests
{
    // A 1000 x 500 pixel canvas and a 40 m x 10 m ship: the width decides the fit (700 / 40 = 17.5 px/m).
    static readonly ReplayCanvas Canvas = new(1000, 500, 40, 10);
    const double Tol = 1e-9;

    static ReplayKeyframe Grid(double t, int cols, int rows, Rect2d bounds, Func<int, int, (byte Material, float Integrity)> cell)
    {
        var mats = new byte[cols * rows];
        var integ = new float[cols * rows];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                (mats[r * cols + c], integ[r * cols + c]) = cell(c, r);
        return new ReplayKeyframe(t, "plan", bounds, cols, rows, mats, integ);
    }

    /// <summary>A 40 x 20 grid over x -20..20, y -10..10 (1 m cells), whole until a patch of cells is damaged.</summary>
    static ReplayKeyframe Damaged(double t, int c0, int c1, int r0, int r1, float integrity = 0.2f)
        => Grid(t, 40, 20, new Rect2d(-20, -10, 40, 20), (c, r) => (1, c >= c0 && c <= c1 && r >= r0 && r <= r1 ? integrity : 1f));

    // ---- mapping ----

    [Test]
    public void Whole_FitsTheShipIn70PercentOfTheCanvas_NoseLeft_PortDown()
    {
        var v = ReplayView.Whole;
        Assert.That(Canvas.FitScale, Is.EqualTo(17.5).Within(Tol));
        Assert.That(v.ToScreen(Canvas, 0, 0), Is.EqualTo((500.0, 250.0)));
        var nose = v.ToScreen(Canvas, 20, 0);
        var tail = v.ToScreen(Canvas, -20, 0);
        Assert.That(nose.X, Is.EqualTo(150).Within(Tol), "the nose is on the left");
        Assert.That(tail.X, Is.EqualTo(850).Within(Tol));
        Assert.That(v.ToScreen(Canvas, 0, 5).Y, Is.GreaterThan(250), "port (+Y) is down the screen");
        Assert.That(v.Scale(Canvas), Is.EqualTo(17.5).Within(Tol));
    }

    /// <summary>A colony's side cut (+X east, +Y up) stands upright: east right, up up, and zoom and drag keep what is under the cursor.</summary>
    [Test]
    public void Upright_PutsEastRightAndUpUp_AndZoomAndDragStillFollowTheCursor()
    {
        var c = Canvas with { Upright = true };
        var v = new ReplayView(2.5, 3, -1);
        Assert.That(ReplayView.Whole.ToScreen(c, 20, 0).X, Is.EqualTo(850).Within(Tol), "east (+X) is on the right");
        Assert.That(ReplayView.Whole.ToScreen(c, 0, 5).Y, Is.LessThan(250), "up (+Y) is up the screen");
        var s = v.ToScreen(c, 7, 2);
        var w = v.ToWorld(c, s.X, s.Y);
        Assert.That(w.X, Is.EqualTo(7).Within(1e-9));
        Assert.That(w.Y, Is.EqualTo(2).Within(1e-9));
        var zoomed = v.ZoomKeepingPoint(c, 6, 300, 120);
        var under = v.ToWorld(c, 300, 120);
        var still = zoomed.ToScreen(c, under.X, under.Y);
        Assert.That(still.X, Is.EqualTo(300).Within(1e-7));
        Assert.That(still.Y, Is.EqualTo(120).Within(1e-7));
        var before = v.ToScreen(c, 7, 2);
        var dragged = v.PanBy(c, 15, -10).ToScreen(c, 7, 2);
        Assert.That(dragged.X - before.X, Is.EqualTo(15).Within(1e-7));
        Assert.That(dragged.Y - before.Y, Is.EqualTo(-10).Within(1e-7));
    }

    [Test]
    public void ScreenAndWorld_RoundTrip()
    {
        foreach (var v in new[] { ReplayView.Whole, new ReplayView(3.7, -4, 2.5), new ReplayView(0.25, 30, -8), new ReplayView(120, 1.2, 0.3) })
            foreach (var (x, y) in new[] { (0.0, 0.0), (12.5, -3.25), (-20.0, 5.0) })
            {
                var s = v.ToScreen(Canvas, x, y);
                var w = v.ToWorld(Canvas, s.X, s.Y);
                Assert.That(w.X, Is.EqualTo(x).Within(1e-7), v.ToString());
                Assert.That(w.Y, Is.EqualTo(y).Within(1e-7), v.ToString());
            }
    }

    [Test]
    public void TinyOrDegenerateCanvasAndShip_NeverGiveNaNOrZeroScale()
    {
        foreach (var c in new[] { new ReplayCanvas(0, 0, 0, 0), new ReplayCanvas(-5, 10, 1, 1), new ReplayCanvas(100, 100, double.NaN, 5) })
        {
            Assert.That(c.FitScale, Is.GreaterThan(0).And.Not.NaN, c.ToString());
            Assert.That(double.IsFinite(ReplayView.Whole.ToScreen(c, 1, 1).X), c.ToString());
        }
        var bad = new ReplayView(double.NaN, double.PositiveInfinity, double.NaN).Sanitized();
        Assert.That(bad, Is.EqualTo(ReplayView.Whole));
    }

    [Test]
    public void Visible_IsTheWorldRectangleOnTheCanvas()
    {
        var vis = ReplayView.Whole.Visible(Canvas);
        Assert.That(vis.Width, Is.EqualTo(1000 / 17.5).Within(Tol));
        Assert.That(vis.Height, Is.EqualTo(500 / 17.5).Within(Tol));
        Assert.That(vis.Center.X, Is.EqualTo(0).Within(Tol));
        Assert.That(vis.Center.Y, Is.EqualTo(0).Within(Tol));
    }

    // ---- wheel zoom ----

    [Test]
    public void WheelZoom_KeepsThePointUnderTheCursorFixed()
    {
        var v = new ReplayView(2, 3, -1);
        var (wx, wy) = v.ToWorld(Canvas, 812, 91);
        foreach (double notches in new[] { 1.0, 3.0, -2.0, 0.5 })
        {
            var z = v.ZoomAt(Canvas, 812, 91, notches);
            var back = z.ToScreen(Canvas, wx, wy);
            Assert.That(back.X, Is.EqualTo(812).Within(1e-7), $"{notches}");
            Assert.That(back.Y, Is.EqualTo(91).Within(1e-7), $"{notches}");
        }
        Assert.That(v.ZoomAt(Canvas, 812, 91, 1).Zoom, Is.EqualTo(2 * ReplayView.WheelStep).Within(Tol), "a notch is x1.15");
        Assert.That(v.ZoomAt(Canvas, 812, 91, -1).Zoom, Is.LessThan(2));
    }

    [Test]
    public void WheelZoom_AtTheCentre_DoesNotMoveTheFocus_AndIgnoresNothingOrNaN()
    {
        var v = new ReplayView(1.5, 4, 2);
        var z = v.ZoomAt(Canvas, 500, 250, 4);
        Assert.That(z.FocusX, Is.EqualTo(4).Within(1e-9));
        Assert.That(z.FocusY, Is.EqualTo(2).Within(1e-9));
        Assert.That(v.ZoomAt(Canvas, 10, 10, 0), Is.EqualTo(v));
        Assert.That(v.ZoomAt(Canvas, 10, 10, double.NaN), Is.EqualTo(v));
    }

    [Test]
    public void Zoom_IsLimited_InAndOut()
    {
        var v = ReplayView.Whole;
        for (int i = 0; i < 200; i++)
            v = v.ZoomAt(Canvas, 300, 100, 1);
        Assert.That(v.Zoom, Is.EqualTo(ReplayView.MaxZoom));
        for (int i = 0; i < 400; i++)
            v = v.ZoomAt(Canvas, 300, 100, -1);
        Assert.That(v.Zoom, Is.EqualTo(ReplayView.MinZoom));
        Assert.That(v.ZoomAt(Canvas, 0, 0, 1000).Zoom, Is.LessThanOrEqualTo(ReplayView.MaxZoom), "a huge notch count is capped");
        Assert.That(ReplayView.Whole.ZoomCentred(1e9).Zoom, Is.EqualTo(ReplayView.MaxZoom));
        Assert.That(ReplayView.Whole.ZoomCentred(0).Zoom, Is.EqualTo(1), "a bad zoom falls back to whole ship");
    }

    [Test]
    public void SnapPixelsPerCell_LandsOnWholePixels_AndAlwaysMoves()
    {
        const double cell = 0.5; // m
        // 20 px/m = 10 px per cell.
        Assert.That(ReplayView.SnapPixelsPerCell(20 * 1.15, 20, 0.4) * 0.4, Is.EqualTo(9).Within(Tol));
        Assert.That(ReplayView.SnapPixelsPerCell(20 / 1.15, 20, 0.4) * 0.4, Is.EqualTo(7).Within(Tol));
        // Small steps still move a whole pixel per cell: 3 -> 4 and 3 -> 2.
        Assert.That(ReplayView.SnapPixelsPerCell(6 * 1.15, 6, cell) * cell, Is.EqualTo(4).Within(Tol));
        Assert.That(ReplayView.SnapPixelsPerCell(6 / 1.15, 6, cell) * cell, Is.EqualTo(2).Within(Tol));
        // Under a pixel per cell, or going below one, the scale is left alone.
        Assert.That(ReplayView.SnapPixelsPerCell(1.1, 1.0, cell), Is.EqualTo(1.1));
        Assert.That(ReplayView.SnapPixelsPerCell(1.8, 2.0, cell), Is.EqualTo(1.8), "1 px per cell going out stays 1.8 px/m = 0.9 px per cell");
        Assert.That(ReplayView.SnapPixelsPerCell(double.NaN, 2, cell), Is.NaN);
    }

    [Test]
    public void CrispWheelZoom_GivesWholePixelsPerCell_EachNotchAtLeastOneStep()
    {
        const double cell = 1.0;
        var v = new ReplayView(1, 0, 0).ZoomAt(Canvas, 500, 250, 2, cell);
        double last = v.Scale(Canvas) * cell;
        Assert.That(last, Is.EqualTo(Math.Round(last)).Within(1e-9));
        for (int i = 0; i < 12; i++)
        {
            v = v.ZoomAt(Canvas, 400, 120, 1, cell);
            double ppc = v.Scale(Canvas) * cell;
            Assert.That(ppc, Is.EqualTo(Math.Round(ppc)).Within(1e-9), $"notch {i}");
            Assert.That(ppc, Is.GreaterThan(last), "zooming in always grows");
            last = ppc;
        }
        for (int i = 0; i < 6; i++)
        {
            v = v.ZoomAt(Canvas, 400, 120, -1, cell);
            double ppc = v.Scale(Canvas) * cell;
            Assert.That(ppc, Is.LessThan(last));
            last = ppc;
        }
    }

    // ---- pan ----

    [Test]
    public void Pan_MovesThePictureWithTheMouse()
    {
        var v = new ReplayView(4, 2, 1);
        var (wx, wy) = v.ToWorld(Canvas, 400, 200);
        var p = v.PanBy(Canvas, 37, -22);
        var s = p.ToScreen(Canvas, wx, wy);
        Assert.That(s.X, Is.EqualTo(437).Within(1e-7));
        Assert.That(s.Y, Is.EqualTo(178).Within(1e-7));
        Assert.That(p.Zoom, Is.EqualTo(4), "panning never zooms");
        Assert.That(v.PanBy(Canvas, double.NaN, 3), Is.EqualTo(v));
    }

    [Test]
    public void Pan_IsClampedToTheShipAndItsArrowMargin()
    {
        var content = ReplayView.ContentBounds(Canvas);
        // Ship -20..20 by -5..5, plus 35% of 40 m = 14 m each side.
        Assert.That(content.X, Is.EqualTo(-34).Within(Tol));
        Assert.That(content.MaxX, Is.EqualTo(34).Within(Tol));
        Assert.That(content.Y, Is.EqualTo(-19).Within(Tol));
        Assert.That(content.MaxY, Is.EqualTo(19).Within(Tol));

        var far = ReplayView.Whole.PanBy(Canvas, 1e6, -1e6).Clamp(content);
        Assert.That(far.FocusX, Is.EqualTo(34).Within(1e-9));
        Assert.That(far.FocusY, Is.EqualTo(19).Within(1e-9), "dragging up moves the view's centre down the ship");
        var inside = new ReplayView(2, 3, 1).Clamp(content);
        Assert.That(inside, Is.EqualTo(new ReplayView(2, 3, 1)));
    }

    [Test]
    public void ContentBounds_GrowsToTheKeyframeGridAndSkipsBadAreas()
    {
        var grid = new Rect2d(-60, -2, 30, 4);
        var content = ReplayView.ContentBounds(Canvas, grid, null, new Rect2d(double.NaN, 0, 1, 1));
        Assert.That(content.X, Is.EqualTo(-60).Within(Tol));
        Assert.That(content.MaxX, Is.EqualTo(34).Within(Tol));
    }

    // ---- framing ----

    [Test]
    public void Frame_FillsTheCanvasWithTheMarginFree_AndCentresOnTheArea()
    {
        var area = new Rect2d(10, -2, 4, 2); // centre (12, -1)
        var v = ReplayView.Frame(Canvas, area, 0.25);
        Assert.That(v.FocusX, Is.EqualTo(12).Within(Tol));
        Assert.That(v.FocusY, Is.EqualTo(-1).Within(Tol));
        // Width decides: 4 m * 1.5 = 6 m across 1000 px, height 3 m across 500 px: both 166.67 px/m.
        Assert.That(v.Scale(Canvas), Is.EqualTo(1000 / 6.0).Within(1e-9));
        var vis = v.Visible(Canvas);
        Assert.That(vis.X, Is.LessThan(area.X));
        Assert.That(vis.MaxX, Is.GreaterThan(area.MaxX));
        Assert.That(vis.Y, Is.LessThan(area.Y));
        Assert.That(vis.MaxY, Is.GreaterThan(area.MaxY));
    }

    [Test]
    public void Frame_IsLimitedByTheZoomRange_AndRejectsBadAreas()
    {
        Assert.That(ReplayView.Frame(Canvas, new Rect2d(0, 0, 1e-9, 1e-9)).Zoom, Is.EqualTo(ReplayView.MaxZoom));
        Assert.That(ReplayView.Frame(Canvas, new Rect2d(0, 0, 1e6, 1e6)).Zoom, Is.EqualTo(ReplayView.MinZoom));
        Assert.That(ReplayView.Frame(Canvas, new Rect2d(double.NaN, 0, 1, 1)), Is.EqualTo(ReplayView.Whole));
    }

    [Test]
    public void Frame_WithCells_RoundsDownToWholePixelsPerCell_SoTheAreaIsNeverCut()
    {
        var area = new Rect2d(0, 0, 7.3, 3.1);
        var plain = ReplayView.Frame(Canvas, area, 0.2);
        var crisp = ReplayView.Frame(Canvas, area, 0.2, 0.25);
        double ppc = crisp.Scale(Canvas) * 0.25;
        Assert.That(ppc, Is.EqualTo(Math.Round(ppc)).Within(1e-9));
        Assert.That(crisp.Scale(Canvas), Is.LessThanOrEqualTo(plain.Scale(Canvas) + 1e-9));
        var vis = crisp.Visible(Canvas);
        Assert.That(vis.X, Is.LessThanOrEqualTo(area.X));
        Assert.That(vis.MaxX, Is.GreaterThanOrEqualTo(area.MaxX));
    }

    [Test]
    public void FocusArea_IsTheBoxAroundTheHitPointsAndDamagedCells_WithAMinimumSize()
    {
        Assert.That(ReplayView.FocusArea(Canvas, Array.Empty<Vec2d>(), null), Is.Null);

        // A single hull point still frames at least 8% of the longest side (3.2 m).
        var one = ReplayView.FocusArea(Canvas, new[] { new Vec2d(20, 1) }, null)!.Value;
        Assert.That(one.Width, Is.EqualTo(3.2).Within(Tol));
        Assert.That(one.Height, Is.EqualTo(3.2).Within(Tol));
        Assert.That(one.Center.X, Is.EqualTo(20).Within(Tol));

        // Two hits of a mixed salvo (a slug at the nose, a beam amidships) plus damaged cells.
        var salvo = ReplayView.FocusArea(Canvas, new[] { new Vec2d(20, 0), new Vec2d(-3, 4), new Vec2d(double.NaN, 1) }, new Rect2d(14, -2, 6, 5))!.Value;
        Assert.That(salvo.X, Is.EqualTo(-3).Within(Tol));
        Assert.That(salvo.MaxX, Is.EqualTo(20).Within(Tol));
        Assert.That(salvo.Y, Is.EqualTo(-2).Within(Tol));
        Assert.That(salvo.MaxY, Is.EqualTo(4).Within(Tol));
        var cells = ReplayView.FocusArea(Canvas, Array.Empty<Vec2d>(), new Rect2d(1, 1, 2, 2))!.Value;
        Assert.That(cells.Width, Is.EqualTo(3.2).Within(Tol), "small damaged areas get the minimum size too");
        Assert.That(cells.Center.X, Is.EqualTo(2).Within(Tol));
    }

    // ---- damaged cells ----

    [Test]
    public void DamagedCells_AreTheOnesThatChangedBetweenTheFirstAndLastKeyframe()
    {
        var first = Damaged(0, 0, -1, 0, -1);
        var mid = Damaged(0.1, 30, 33, 8, 11);
        var last = Damaged(0.2, 30, 35, 8, 11, 0.1f);
        var box = ReplayView.DamagedCells(new[] { first, mid, last })!.Value;
        // Columns 30..35 are x 10..16, rows 8..11 are y -2..2.
        Assert.That(box, Is.EqualTo(new Rect2d(10, -2, 6, 4)));
    }

    [Test]
    public void DamagedCells_FallBackToAnyKeyframe_AndAreNullWithoutChange()
    {
        var first = Damaged(0, 0, -1, 0, -1);
        var hit = Damaged(0.1, 30, 31, 9, 10);
        var healed = Damaged(0.2, 0, -1, 0, -1);
        Assert.That(ReplayView.DamagedCells(new[] { first, hit, healed })!.Value, Is.EqualTo(new Rect2d(10, -1, 2, 2)));
        Assert.That(ReplayView.DamagedCells(new[] { first, healed }), Is.Null);
        Assert.That(ReplayView.DamagedCells(new[] { first }), Is.Null, "one keyframe has nothing to compare");
        var other = Grid(0.3, 4, 4, new Rect2d(0, 0, 4, 4), (c, r) => (0, 0f));
        Assert.That(ReplayView.DamagedCells(new[] { first, other }), Is.Null, "a grid of another size is skipped");
    }

    [Test]
    public void DamagedCells_CountAMaterialChange_AndEmptyingACell()
    {
        var first = Grid(0, 4, 2, new Rect2d(0, 0, 4, 2), (c, r) => (1, 1f));
        var last = Grid(1, 4, 2, new Rect2d(0, 0, 4, 2), (c, r) => c == 2 && r == 1 ? (DamageReplayGridRaster.EmptyCell, 1f) : ((byte)1, 1f));
        Assert.That(ReplayView.DamagedCells(new[] { first, last })!.Value, Is.EqualTo(new Rect2d(2, 1, 1, 1)));
    }

    [Test]
    public void CellSize_AndCellRect_FollowTheKeyframeBounds()
    {
        var k = Grid(0, 8, 4, new Rect2d(-4, -1, 16, 4), (c, r) => (1, 1f));
        Assert.That(ReplayView.CellSize(k), Is.EqualTo(2).Within(Tol));
        Assert.That(ReplayView.CellRect(k, 1, 2), Is.EqualTo(new Rect2d(-2, 1, 2, 1)));
        Assert.That(ReplayView.CellSize(null), Is.EqualTo(0));
        Assert.That(ReplayView.CellSize(new ReplayKeyframe(0, "p", new Rect2d(0, 0, 1, 1), 0, 0, Array.Empty<byte>(), Array.Empty<float>())), Is.EqualTo(0));
    }

    // ---- follow camera ----

    [Test]
    public void ActionCentres_AreWhereTheGridChangesBetweenKeyframes()
    {
        var k0 = Damaged(0, 0, -1, 0, -1);
        var k1 = Damaged(0.1, 30, 31, 9, 10);          // x 10..12, y -1..1  -> centre (11, 0)
        var k2 = Damaged(0.2, 30, 31, 9, 10);          // quiet
        var k3 = Damaged(0.3, 30, 31, 9, 10, 0.2f);    // the same patch, no change
        var centres = ReplayView.ActionCentres(new[] { k0, k1, k2, k3 });
        Assert.That(centres[0], Is.Null);
        Assert.That(centres[1]!.Value.X, Is.EqualTo(11).Within(1e-9));
        Assert.That(centres[1]!.Value.Y, Is.EqualTo(0).Within(1e-9));
        Assert.That(centres[2], Is.Null);
        Assert.That(centres[3], Is.Null);
    }

    [Test]
    public void FollowTrack_CarriesQuietKeyframes_UsesTheAnchorWhenNothingChanged_AndStaysInRange()
    {
        var quiet = Enumerable.Range(0, 5).Select(i => Damaged(i * 0.1, 0, -1, 0, -1)).ToArray();
        var anchor = new Vec2d(7, 3);
        Assert.That(ReplayView.FollowTrack(quiet, anchor).All(p => Math.Abs(p.X - 7) < 1e-9 && Math.Abs(p.Y - 3) < 1e-9));
        Assert.That(ReplayView.FollowTrack(Array.Empty<ReplayKeyframe>(), anchor), Is.Empty);

        // Damage appears at x ~11 in keyframe 2 and moves to x ~ -9 by keyframe 4.
        var kfs = new[]
        {
            Damaged(0, 0, -1, 0, -1), Damaged(0.1, 0, -1, 0, -1),
            Damaged(0.2, 30, 31, 9, 10), Damaged(0.3, 30, 31, 9, 10), Damaged(0.4, 30, 31, 9, 10),
        };
        var track = ReplayView.FollowTrack(kfs, anchor);
        Assert.That(track, Has.Length.EqualTo(5));
        Assert.That(track.All(p => p.X >= 7 - 1e-9 && p.X <= 11 + 1e-9), "smoothing never leaves the range of its inputs");
        Assert.That(track[4].X, Is.EqualTo(11).Within(0.5), "later keyframes follow the last action");
    }

    [Test]
    public void AReplay_OpensInFollow_WhenItHasAGridToFollow()
    {
        Assert.That(ReplayView.DefaultMode(2), Is.EqualTo(ReplayViewMode.Follow));
        Assert.That(ReplayView.DefaultMode(40), Is.EqualTo(ReplayViewMode.Follow));
        Assert.That(ReplayView.DefaultMode(1), Is.EqualTo(ReplayViewMode.Whole), "one keyframe: nothing to follow");
        Assert.That(ReplayView.DefaultMode(0), Is.EqualTo(ReplayViewMode.Whole), "no grid (frames only): the whole ship");
    }

    [Test]
    public void FollowFraction_StartsAndEndsOnTheWholeShip_AndHoldsTheCloseUpBetween()
    {
        Assert.That(ReplayView.FollowFraction(0), Is.EqualTo(0));
        Assert.That(ReplayView.FollowFraction(1), Is.EqualTo(0));
        Assert.That(ReplayView.FollowFraction(0.5), Is.EqualTo(1));
        Assert.That(ReplayView.FollowFraction(0.2), Is.EqualTo(1).Within(1e-9));
        Assert.That(ReplayView.FollowFraction(0.8), Is.EqualTo(1).Within(1e-9));
        Assert.That(ReplayView.FollowFraction(double.NaN), Is.EqualTo(0));
        double prev = 0;
        for (double u = 0; u <= 0.2; u += 0.01)
        {
            double f = ReplayView.FollowFraction(u);
            Assert.That(f, Is.GreaterThanOrEqualTo(prev - 1e-12), "zooming in is monotonic");
            prev = f;
        }
        prev = 1;
        for (double u = 0.8; u <= 1.0; u += 0.01)
        {
            double f = ReplayView.FollowFraction(u);
            Assert.That(f, Is.LessThanOrEqualTo(prev + 1e-12), "zooming out is monotonic");
            prev = f;
        }
    }

    [Test]
    public void Follow_StartsOnTheWholeShip_HoldsOnTheTarget_AndNeverLosesIt()
    {
        var track = Enumerable.Range(0, 21).Select(i => new Vec2d(15 - i * 0.5, 2 + i * 0.1)).ToArray();
        Assert.That(ReplayView.Follow(track, 0, 0, 6), Is.EqualTo(ReplayView.Whole));
        Assert.That(ReplayView.Follow(track, 20, 1, 6), Is.EqualTo(ReplayView.Whole));

        var mid = ReplayView.Follow(track, 10, 0.5, 6);
        Assert.That(mid.Zoom, Is.EqualTo(6).Within(1e-9));
        Assert.That(mid.FocusX, Is.EqualTo(track[10].X).Within(1e-9), "centred on the target during the hold");
        Assert.That(mid.FocusY, Is.EqualTo(track[10].Y).Within(1e-9));

        double lastZoom = 1;
        for (double s = 0; s <= 20; s += 0.25)
        {
            var v = ReplayView.Follow(track, s, s / 20, 6);
            var p = v.ToScreen(Canvas, Interp(track, s).X, Interp(track, s).Y);
            Assert.That(p.X, Is.InRange(0, 1000), $"step {s}");
            Assert.That(p.Y, Is.InRange(0, 500), $"step {s}");
            if (s <= 4)
                Assert.That(v.Zoom, Is.GreaterThanOrEqualTo(lastZoom - 1e-12));
            lastZoom = v.Zoom;
        }
    }

    static Vec2d Interp(Vec2d[] t, double s)
    {
        int i = Math.Min((int)s, t.Length - 2);
        double f = s - i;
        return new Vec2d(t[i].X + (t[i + 1].X - t[i].X) * f, t[i].Y + (t[i + 1].Y - t[i].Y) * f);
    }

    [Test]
    public void Follow_IsTheWholeShipForTooShortATrack_AndClampsBadClosenessAndSteps()
    {
        Assert.That(ReplayView.Follow(Array.Empty<Vec2d>(), 0, 0.5, 6), Is.EqualTo(ReplayView.Whole));
        Assert.That(ReplayView.Follow(new[] { new Vec2d(1, 1) }, 0, 0.5, 6), Is.EqualTo(ReplayView.Whole));
        var track = Enumerable.Range(0, 11).Select(i => new Vec2d(i, 0)).ToArray();
        Assert.That(ReplayView.Follow(track, 5, 0.5, double.NaN).Zoom, Is.EqualTo(ReplayView.DefaultCloseness).Within(1e-9));
        Assert.That(ReplayView.Follow(track, 5, 0.5, 1000).Zoom, Is.EqualTo(ReplayView.MaxCloseness).Within(1e-9));
        Assert.That(ReplayView.Follow(track, 5, 0.5, 0.1).Zoom, Is.EqualTo(ReplayView.MinCloseness).Within(1e-9));
        Assert.That(ReplayView.Follow(track, double.NaN, double.NaN, 6), Is.EqualTo(ReplayView.Whole));
        Assert.That(ReplayView.Follow(track, 999, 1, 6), Is.EqualTo(ReplayView.Whole), "past the end is the last step");
    }

    // ---- impact view of the replay kinds ----

    [Test]
    public void ImpactView_FramesSimpleRayReplays_AndSandsimGridReplays_AndMixedSalvos()
    {
        // 'simple': only rays, no grid. Their ends at the hit, framed with the hull entry point.
        var rays = new[] { new Vec2d(20, 0), new Vec2d(14, 0.5), new Vec2d(9, 1) };
        var rayArea = ReplayView.FocusArea(Canvas, rays, ReplayView.DamagedCells(Array.Empty<ReplayKeyframe>()))!.Value;
        var rayView = ReplayView.Frame(Canvas, rayArea);
        Assert.That(rayView.Zoom, Is.GreaterThan(1.5), "a hit at one end is much closer than the whole ship");
        foreach (var p in rays)
        {
            var s = rayView.ToScreen(Canvas, p.X, p.Y);
            Assert.That(s.X, Is.InRange(0, 1000));
            Assert.That(s.Y, Is.InRange(0, 500));
        }

        // 'sandsim': a grid whose damaged cells set the area.
        var grid = ReplayView.DamagedCells(new[] { Damaged(0, 0, -1, 0, -1), Damaged(1, 30, 33, 8, 11) });
        var gridView = ReplayView.Frame(Canvas, ReplayView.FocusArea(Canvas, new[] { new Vec2d(20, 0) }, grid)!.Value, ReplayView.FrameMargin, 1.0);
        Assert.That(gridView.Scale(Canvas), Is.EqualTo(Math.Round(gridView.Scale(Canvas))).Within(1e-9), "whole pixels per 1 m cell");
        var vis = gridView.Visible(Canvas);
        Assert.That(vis.Contains(new Vec2d(20, 0)));
        Assert.That(vis.Contains(new Vec2d(10, -2)));

        // A mixed salvo: one hit at each end of the ship frames the whole of it, at most the whole-ship zoom.
        var mixed = ReplayView.FocusArea(Canvas, new[] { new Vec2d(20, 0), new Vec2d(-20, 1) }, null)!.Value;
        var mixedView = ReplayView.Frame(Canvas, mixed);
        Assert.That(mixedView.Zoom, Is.InRange(0.9, 1.3));
        Assert.That(mixedView.Visible(Canvas).Contains(new Vec2d(-20, 1)));
        Assert.That(mixedView.Visible(Canvas).Contains(new Vec2d(20, 0)));
    }

    // ---- scale bar ----

    [Test]
    public void ScaleBar_PicksTheLongest125Length_ThatFits()
    {
        Assert.That(ReplayView.ScaleBarMetres(17.5, 140), Is.EqualTo(5), "8 m fits: the 5 m bar");
        Assert.That(ReplayView.ScaleBarMetres(100, 140), Is.EqualTo(1));
        Assert.That(ReplayView.ScaleBarMetres(100, 250), Is.EqualTo(2));
        Assert.That(ReplayView.ScaleBarMetres(1, 140), Is.EqualTo(100));
        Assert.That(ReplayView.ScaleBarMetres(10000, 140), Is.EqualTo(0.01).Within(1e-12));
        Assert.That(ReplayView.ScaleBarMetres(0, 140), Is.EqualTo(0));
        Assert.That(ReplayView.ScaleBarMetres(double.NaN, 140), Is.EqualTo(0));
    }
}

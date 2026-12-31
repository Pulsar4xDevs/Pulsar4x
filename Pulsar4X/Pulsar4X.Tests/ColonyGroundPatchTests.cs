using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Colony ground patch 1223: a colony's patch of ground and its facilities in 3D on the map (<see cref="ColonyGroundPatchBuilder"/>),
/// built once per layout (<see cref="ColonyGroundPatchCache"/>); the Spaceport pad anchor Phase 2's shuttles fly to
/// (<see cref="ColonyPadAnchor"/>, <see cref="ColonySurfaceFrame"/>); the patch's fade against the flat marker
/// (<see cref="ColonyGroundPatchFade"/>); its drawing (<see cref="ColonyPatchRenderer"/>); and the camera pinned to a colony on a
/// turning body (<see cref="ColonyPin"/>).
/// </summary>
[TestFixture]
public class ColonyGroundPatchTests
{
    const double Apron = ColonyGroundPatchBuilder.ApronHeightM;

    // A Spaceport (a disc landing pad, 0.5 m high, and a 12 m crane) and two fuel tanks (round, 9 m), as the projector sends them.
    internal static ColonyLayoutView TwoLots(bool padZone = true, int tanks = 2)
    {
        var portZones = new List<ColonyZoneView>
        {
            new(padZone ? "landing-pad" : "apron", "disc", -14, -10, 6, 10, 0, null, "", 0.6),
            new("cargo-crane", "rect", 8, -4, 12, 4, 0, null, "", 0.4),
        };
        var port = new ColonyLotView("spaceport", "Spaceport", "spaceport", "spaceport", 1, 1, 30, 22, 10, 1e6,
            -40, -11, 30, 22, new List<ColonyCellView> { new(-25, 0, 1) }, portZones);
        var tankZones = new List<ColonyZoneView> { new("tank", "disc", -3, -3, 3, 3, 0, "fuel", "", 1) };
        var tankCells = Enumerable.Range(0, tanks).Select(i => new ColonyCellView(10 + 8 * i, 0, 1)).ToList();
        var tank = new ColonyLotView("fuel-tank", "Fuel Tank", "fuel-tank", "fuel", tanks, tanks, 6, 6, 9, 1e5,
            7, -3, 8 * tanks - 2, 6, tankCells, tankZones);
        var side = new ColonySideView(80, 12, 0, 2, 20, new List<ColonySideLotView>
        {
            new(0, -40, -10, 12, new List<ColonyCellView> { new(-25, 0, 1) },
                new List<ColonyPieceView> { new(0, -14, 0, 6, 0.5), new(1, 8, 0, 12, 12) }, new List<ColonyPieceView>()),
            new(1, 7, 7 + 8 * tanks - 2, 9, tankCells, new List<ColonyPieceView> { new(0, -3, 0, 3, 9, true, 0.2) }, new List<ColonyPieceView>()),
        });
        // Wider than 80 m when the tanks run past 40 m east.
        return new ColonyLayoutView(2 * Math.Max(40, 5 + 8 * tanks), 22, new List<ColonyLotView> { port, tank }, side);
    }

    internal static IEnumerable<(double X, double Y, double Z)> Points(Mesh3D mesh)
    {
        for (int i = 0; i + 2 < mesh.Points.Length; i += 3)
            yield return (mesh.Points[i], mesh.Points[i + 1], mesh.Points[i + 2]);
    }

    static bool Has(Mesh3D mesh, double x, double y, double z, double tol = 1e-3)
        => Points(mesh).Any(p => Math.Abs(p.X - x) < tol && Math.Abs(p.Y - y) < tol && Math.Abs(p.Z - z) < tol);

    [Test]
    public void ThePatch_IsGroundAFrameAndEveryFacility_InsideItsEdges_RoofsUp()
    {
        var view = TwoLots();
        var patch = ColonyGroundPatchBuilder.Build(view);
        var mesh = patch.Mesh;

        Assert.That(patch.Simplified, Is.False);
        Assert.That(patch.HalfLengthM, Is.GreaterThan(40));
        Assert.That(patch.HalfWidthM, Is.GreaterThan(11));
        Assert.That(mesh.Parts, Does.Contain(ColonyGroundPatch.GroundPart));
        Assert.That(mesh.Parts, Does.Contain(ColonyGroundPatch.BorderPart));
        Assert.That(mesh.Parts.Count(p => p == ColonyGroundPatch.ApronPart), Is.EqualTo(4), "a levelled apron (two triangles) under each lot");
        Assert.That(mesh.Parts, Does.Contain(ColonyGroundPatch.PadPart));
        Assert.That(mesh.Parts.Max(), Is.LessThan(patch.Palette.Length));
        foreach (var p in Points(mesh))
        {
            Assert.That(Math.Abs(p.X), Is.LessThanOrEqualTo(patch.HalfLengthM + 1e-6));
            Assert.That(Math.Abs(p.Y), Is.LessThanOrEqualTo(patch.HalfWidthM + 1e-6));
            Assert.That(p.Z, Is.InRange(0, patch.TopM + 1e-6));
        }
        // Every flat face (ground, aprons, roofs) faces up; none faces down (nothing has a floor).
        for (int k = 0; k < mesh.TriangleCount; k++)
            Assert.That(mesh.Normals[3 * k + 2], Is.GreaterThan(-1e-6), $"triangle {k} faces down");
        Assert.That(patch.TopM, Is.EqualTo(Apron + 12).Within(1e-6), "the crane is the tallest");
    }

    [Test]
    public void EachFacility_StandsOnItsCell_AtItsZonesPlanAndTheSideCutsHeights()
    {
        var view = TwoLots();
        var mesh = ColonyGroundPatchBuilder.Build(view).Mesh;

        // The crane (a rect zone, a box): its corners about the Spaceport cell's middle (-25, 0), from the apron to 12 m up.
        foreach (var (x, y) in new[] { (8.0, -4.0), (12.0, -4.0), (12.0, 4.0), (8.0, 4.0) })
        {
            Assert.That(Has(mesh, -25 + x, y, Apron), $"crane foot at {x}, {y}");
            Assert.That(Has(mesh, -25 + x, y, Apron + 12), $"crane top at {x}, {y}");
        }
        // The landing pad (a disc zone): its east point at the zone's middle plus its half length, 0.5 m thick.
        Assert.That(Has(mesh, -25 + -4 + 10, 0, Apron + 0.5), "pad rim");
        // Each tank (round, 9 m): its east point on its own cell.
        foreach (var cx in new[] { 10.0, 18.0 })
        {
            Assert.That(Has(mesh, cx + 3, 0, Apron), $"tank foot at {cx}");
            Assert.That(Has(mesh, cx + 3, 0, Apron + 9), $"tank top at {cx}");
        }
        // Nothing of a facility stands outside its lot.
        var lots = view.Lots.Select(l => (l.MinX, l.MinY, l.MinX + l.LengthM, l.MinY + l.WidthM)).ToList();
        foreach (var p in Points(mesh).Where(p => p.Z > Apron + 1e-6 && p.Z > ColonyGroundPatchBuilder.BorderHeightM + 1e-6))
            Assert.That(lots.Any(r => p.X >= r.Item1 - 1e-6 && p.X <= r.Item3 + 1e-6 && p.Y >= r.Item2 - 1e-6 && p.Y <= r.Item4 + 1e-6),
                $"{p} is outside every lot");
    }

    [Test]
    public void APatchTooBigForDetail_IsOneBoxACell()
    {
        var zones = Enumerable.Range(0, 12).Select(i => new ColonyZoneView($"z{i}", "disc", -1, -1, 1, 1, 0, null, "", 1.0 / 12)).ToList();
        var lots = Enumerable.Range(0, 4).Select(l => new ColonyLotView($"d{l}", "Hab", "hab", "habitat", 36, 36, 4, 4, 6, 1,
            -100 + 50 * l, -20, 40, 40, Enumerable.Range(0, 36).Select(i => new ColonyCellView(-98 + 50 * l + 5 * (i % 6), -18 + 5 * (i / 6), 1)).ToList(),
            zones)).ToList();
        var view = new ColonyLayoutView(200, 40, lots);
        Assert.That(ColonyGroundPatchBuilder.EstimateTriangles(view), Is.GreaterThan(ColonyGroundPatchBuilder.MaxDetailedTriangles));

        var patch = ColonyGroundPatchBuilder.Build(view);
        Assert.That(patch.Simplified, Is.True);
        // Ground 2, frame 4 boxes of 10, aprons 2 a lot, and one box (4 walls, a roof) of 10 a cell.
        Assert.That(patch.Mesh.TriangleCount, Is.EqualTo(2 + 40 + 4 * 2 + 4 * 36 * 10));
    }

    [Test]
    public void TheSpaceportsLook_AddsARunwayOrATower_AndMovesNothingElse()
    {
        var view = TwoLots();
        var plain = ColonyGroundPatchBuilder.Build(view);
        var runway = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway);
        var tower = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.CatchTower);
        foreach (var p in new[] { runway, tower })
        {
            Assert.That(p.Pad, Is.EqualTo(plain.Pad), "launched from the same pad");
            Assert.That((p.HalfLengthM, p.HalfWidthM), Is.EqualTo((plain.HalfLengthM, plain.HalfWidthM)));
            Assert.That(p.Mesh.TriangleCount, Is.GreaterThan(plain.Mesh.TriangleCount));
        }

        Assert.That(runway.Strip!.Value.NorthM, Is.EqualTo(plain.HalfWidthM + ColonyGroundPatchBuilder.StripOffM).Within(1e-9), "north of the colony");
        Assert.That(runway.TopM, Is.EqualTo(plain.TopM), "flat on the ground");
        Assert.That(runway.ReachM, Is.GreaterThan(ColonyGroundPatchBuilder.StripLengthM / 2));
        Assert.That(Has(runway.Mesh, ColonyGroundPatchBuilder.StripLengthM / 2, runway.Strip.Value.NorthM + ColonyGroundPatchBuilder.StripWidthM / 2, 0), Is.True);

        Assert.That(tower.Strip, Is.Null);
        Assert.That(tower.TopM, Is.EqualTo(plain.Pad.UpM + ColonyGroundPatchBuilder.TowerHeightM).Within(1e-6));
        // The arms: past the pad's middle on both sides of it, clear of a ferry between them, their tops at the catching height.
        var arms = Points(tower.Mesh).Where(p => Math.Abs(p.Z - plain.Pad.UpM - ColonyGroundPatchBuilder.ArmsHeightM) < 1e-3
            && Math.Abs(p.X - plain.Pad.EastM) < 3).ToList();
        Assert.That(arms.Any(p => p.Y > plain.Pad.NorthM) && arms.Any(p => p.Y < plain.Pad.NorthM), Is.True);
        Assert.That(arms.Min(p => Math.Abs(p.Y - plain.Pad.NorthM)), Is.GreaterThan(0.09 * SpaceportShuttle.LengthM));

        var noPort = view with { Lots = view.Lots.Skip(1).ToList() };
        Assert.That(ColonyGroundPatchBuilder.Build(noPort, SpaceportStyle.Runway).Strip, Is.Null, "no Spaceport, no runway");

        var cache = new ColonyGroundPatchCache();
        Assert.That(cache.Get(1, view, SpaceportStyle.Runway).Strip, Is.Not.Null);
        Assert.That(cache.Get(1, view, SpaceportStyle.CatchTower).Strip, Is.Null, "built again when the look is changed");
    }

    [Test]
    public void ThePatch_IsTextured_ByWhatEachFacilityIs()
    {
        foreach (var style in new SpaceportStyle?[] { null, SpaceportStyle.Runway, SpaceportStyle.CatchTower })
        {
            var patch = ColonyGroundPatchBuilder.Build(TwoLots(), style);
            var tiles = new HashSet<ColonyTile>();
            for (int k = 0; k < patch.Mesh.TriangleCount; k++)
            {
                Assert.That(patch.Skin.On(k).Length, Is.GreaterThan(0), $"triangle {k} has its pieces");
                foreach (var piece in patch.Skin.On(k))
                {
                    tiles.Add(piece.Tile);
                    foreach (var uv in new[] { piece.A.Uv, piece.B.Uv, piece.C.Uv })
                    {
                        Assert.That(uv.X, Is.InRange(0f, 1f));
                        Assert.That(uv.Y, Is.InRange(0f, 1f));
                    }
                }
            }
            Assert.That(tiles, Does.Contain(ColonyTile.PadTop), "the pad's blast marks");
            Assert.That(tiles, Does.Contain(ColonyTile.TankWall).And.Contain(ColonyTile.TankTop), "the tanks' plates");
            Assert.That(tiles, Does.Contain(ColonyTile.Truss), "the crane's lattice");
            Assert.That(tiles, Does.Contain(ColonyTile.Concrete), "the aprons");
        }
    }

    [Test]
    public void ThePad_IsTheSpaceportsPadZone_ElseItsCell_ElseTheSite()
    {
        var pad = ColonyGroundPatchBuilder.PadOf(TwoLots());
        Assert.That(pad.Source, Is.EqualTo(ColonyPadSource.SpaceportPad));
        Assert.That(pad.EastM, Is.EqualTo(-25 - 4).Within(1e-9), "the cell's middle plus the pad zone's");
        Assert.That(pad.NorthM, Is.EqualTo(0).Within(1e-9));
        Assert.That(pad.UpM, Is.EqualTo(Apron + 0.5).Within(1e-9), "on the pad's top");
        Assert.That(ColonyGroundPatchBuilder.Build(TwoLots()).Pad, Is.EqualTo(pad));

        var noPad = ColonyGroundPatchBuilder.PadOf(TwoLots(padZone: false));
        Assert.That(noPad.Source, Is.EqualTo(ColonyPadSource.SpaceportCell));
        Assert.That((noPad.EastM, noPad.NorthM, noPad.UpM), Is.EqualTo((-25.0, 0.0, Apron + 12)));

        var noPort = TwoLots() with { Lots = TwoLots().Lots.Skip(1).ToList() };
        Assert.That(ColonyGroundPatchBuilder.PadOf(noPort), Is.EqualTo(ColonyPadAnchor.SiteCentre));
        Assert.That(ColonyGroundPatchBuilder.PadOf(null), Is.EqualTo(ColonyPadAnchor.SiteCentre));
        Assert.That(new ColonyGroundPatchCache().PadOf(7, null), Is.EqualTo(ColonyPadAnchor.SiteCentre), "a foreign colony (no layout)");
    }

    [Test]
    public void ThePadInTheWorld_IsOnTheTurningSite_ItsNormalTheSitesUp()
    {
        double r = 6.371e6, tilt = 23.4 * Math.PI / 180, poleAz = 1.1, lat = 28.5, lon = -80.6;
        var pad = ColonyGroundPatchBuilder.PadOf(TwoLots());
        var centre = new Vector3(1.4e11, -3.0e10, 0);
        foreach (var spin in new[] { 0.0, 1.3, -2.9 })
        {
            var frame = ColonySurfaceFrame.InWorld(lat, lon, spin, tilt, poleAz, r);
            var (sx, sy, sz) = BodySpin.SiteDirection(lat, lon, spin, tilt, poleAz);
            Assert.That((frame.Up - new Vector3(sx, sy, sz)).Length(), Is.LessThan(1e-12), "up is the site's direction");
            Assert.That(Vector3.Dot(frame.Up, frame.East), Is.EqualTo(0).Within(1e-12));
            Assert.That(Vector3.Dot(frame.Up, frame.North), Is.EqualTo(0).Within(1e-12));
            Assert.That(Vector3.Dot(frame.East, frame.North), Is.EqualTo(0).Within(1e-12));
            Assert.That((Vector3.Cross(frame.East, frame.North) - frame.Up).Length(), Is.LessThan(1e-12), "east, north, up are right-handed");
            // North leans toward the pole.
            var (px, py, pz) = BodySpin.Pole(tilt, poleAz);
            Assert.That(Vector3.Dot(frame.North, new Vector3(px, py, pz)), Is.GreaterThan(0));

            var (at, normal) = frame.PadInWorld(centre, pad);
            Assert.That(normal, Is.EqualTo(frame.Up));
            var d = at - centre;
            Assert.That(Vector3.Dot(d, frame.Up), Is.EqualTo(r + pad.UpM).Within(1e-3));
            Assert.That(Vector3.Dot(d, frame.East), Is.EqualTo(pad.EastM).Within(1e-3));
            Assert.That(Vector3.Dot(d, frame.North), Is.EqualTo(pad.NorthM).Within(1e-3));

            // Seen straight down and unturned, the view frame is the world frame; the planet view frame point is in radii.
            var axes = MapFrames.BodyAxesInView(spin, tilt, 0, 0, poleAz);
            var view = ColonySurfaceFrame.InView(axes, lat, lon, r);
            Assert.That((view.Up - frame.Up).Length() + (view.East - frame.East).Length() + (view.North - frame.North).Length(), Is.LessThan(1e-12));
            Assert.That((view.InRadii(pad.EastM, pad.NorthM, pad.UpM) * r - d).Length(), Is.LessThan(1e-3));
        }
    }

    [Test]
    public void TheCache_BuildsOncePerLayoutRevision()
    {
        var cache = new ColonyGroundPatchCache();
        var view = TwoLots();
        var first = cache.Get(1, view);
        for (int frame = 0; frame < 100; frame++)
            Assert.That(cache.Get(1, view), Is.SameAs(first));
        Assert.That(cache.Builds, Is.EqualTo(1));

        // The same layout pushed again as a new view object: no rebuild.
        Assert.That(cache.Get(1, TwoLots()), Is.SameAs(first));
        Assert.That(cache.Builds, Is.EqualTo(1));

        // Another tank installed: a new revision, one rebuild.
        var grown = cache.Get(1, TwoLots(tanks: 3));
        Assert.That(grown, Is.Not.SameAs(first));
        Assert.That(grown.Revision, Is.Not.EqualTo(first.Revision));
        Assert.That(cache.Get(1, TwoLots(tanks: 3)), Is.SameAs(grown));
        Assert.That(cache.Builds, Is.EqualTo(2));

        // Another colony has its own patch.
        cache.Get(2, view);
        Assert.That(cache.Builds, Is.EqualTo(3));
    }

    [Test]
    public void APatchBuiltAheadOfTime_IsTheOneAskedFor_UnlessTheLayoutChangedMeanwhile()
    {
        var cache = new ColonyGroundPatchCache();
        var view = TwoLots();
        cache.Prewarm(1, view, SpaceportStyle.Runway, Slope());
        Assert.That(cache.Builds, Is.EqualTo(0), "not asked for yet");
        var ground = Slope();
        cache.Prewarm(2, view, SpaceportStyle.Runway, ground);
        var ahead = cache.Get(2, view, SpaceportStyle.Runway, ground);
        var now = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ground);
        Assert.That(ahead.Mesh.Points, Is.EqualTo(now.Mesh.Points));
        Assert.That(ahead.Mesh.Parts, Is.EqualTo(now.Mesh.Parts));
        Assert.That(ahead.Palette, Is.EqualTo(now.Palette));
        Assert.That(cache.Get(2, view, SpaceportStyle.Runway, ground), Is.SameAs(ahead));

        var grown = TwoLots(tanks: 3);
        Assert.That(cache.Get(1, grown, SpaceportStyle.Runway, ground).Revision, Is.EqualTo(ColonyGroundPatchBuilder.Revision(grown)), "not the one built for the layout before");
    }

    [Test]
    public void TheDrawnPatch_IsKeptWhileNothingChanges_AndLeavesOutOnlyWhatIsOffTheWindow()
    {
        var patch = ColonyGroundPatchBuilder.Build(TwoLots());
        double s = Math.Sin(38 * Math.PI / 180), c = Math.Cos(38 * Math.PI / 180), r = 6.4e6;
        var frame = new ColonySurfaceFrame(new Vector3(0, c, s), new Vector3(1, 0, 0), new Vector3(0, s, -c), r);
        const int w = 400, h = 300;
        const double ppm = 12;
        var eye = new SurfaceEye(frame.Up * r, 150);
        var all = new ColonyPatchRenderer();
        var windowed = new ColonyPatchRenderer();
        // The site in the middle of the window, near enough that much of the patch is outside it.
        void Build(ColonyPatchRenderer to, double cx, int viewW, int viewH)
            => to.Build(patch, frame, cx, h / 2 + c * r * ppm, ppm, (0, 0, 1), (180, 120, 90), 1f, true, eye, viewW, viewH);
        Build(all, w / 2, 0, 0);
        Build(windowed, w / 2, w, h);

        static bool Touches(ReadOnlySpan<SDL3.SDL.Vertex> t)
            => Math.Min(t[0].Position.X, Math.Min(t[1].Position.X, t[2].Position.X)) <= w && Math.Max(t[0].Position.X, Math.Max(t[1].Position.X, t[2].Position.X)) >= 0
                && Math.Min(t[0].Position.Y, Math.Min(t[1].Position.Y, t[2].Position.Y)) <= h && Math.Max(t[0].Position.Y, Math.Max(t[1].Position.Y, t[2].Position.Y)) >= 0;
        static List<string> Seen(ColonyPatchRenderer from)
        {
            var seen = new List<string>();
            for (int t = 0; t < from.Vertices.Length; t += 3)
                if (Touches(from.Vertices.Slice(t, 3)))
                    seen.Add(string.Join(' ', from.Vertices.Slice(t, 3).ToArray().Select(v => $"{v.Position.X},{v.Position.Y},{v.TexCoord.X},{v.TexCoord.Y},{v.Color.R}")));
            seen.Sort(StringComparer.Ordinal);
            return seen;
        }
        Assert.That(Seen(windowed), Is.EqualTo(Seen(all)).And.Not.Empty);
        Assert.That(windowed.Vertices.Length, Is.LessThan(all.Vertices.Length));

        var before = windowed.Vertices.ToArray();
        Build(windowed, w / 2, w, h);
        Assert.That(windowed.LastReused, Is.True);
        Assert.That(windowed.Vertices.ToArray(), Is.EqualTo(before));
        Build(windowed, w / 2 + 1, w, h);
        Assert.That(windowed.LastReused, Is.False, "moved a pixel");
    }

    [Test]
    public void ThePatch_FadesInWithItsSizeOnScreen_AndTheMarkerOut()
    {
        Assert.That(ColonyGroundPatchFade.Alpha(double.NaN), Is.EqualTo(0));
        Assert.That(ColonyGroundPatchFade.Alpha(1), Is.EqualTo(0));
        Assert.That(ColonyGroundPatchFade.Alpha(ColonyGroundPatchFade.MinSpanPx), Is.EqualTo(0));
        Assert.That(ColonyGroundPatchFade.Alpha(ColonyGroundPatchFade.FullSpanPx), Is.EqualTo(1));
        Assert.That(ColonyGroundPatchFade.Alpha(1e7), Is.EqualTo(1), "right in at building scale");
        double last = 0;
        for (double px = ColonyGroundPatchFade.MinSpanPx; px <= ColonyGroundPatchFade.FullSpanPx; px *= 1.05)
        {
            double a = ColonyGroundPatchFade.Alpha(px);
            Assert.That(a, Is.GreaterThanOrEqualTo(last));
            Assert.That(a + ColonyGroundPatchFade.MarkerAlpha(a), Is.EqualTo(1).Within(1e-12), "the marker takes what the patch leaves");
            last = a;
        }
        Assert.That(ColonyGroundPatchFade.MarkerAlpha(0), Is.EqualTo(1));
        // At the planet's edge the patch fades out instead of popping.
        Assert.That(ColonyGroundPatchFade.Alpha(100, 0), Is.EqualTo(0));
        Assert.That(ColonyGroundPatchFade.Alpha(100, ColonyGroundPatchFade.LimbFade / 2), Is.InRange(0.01, 0.99));
        Assert.That(ColonyGroundPatchFade.Alpha(100, 1), Is.EqualTo(1));
    }

    [Test]
    public void TheDrawnPatch_SitsOnTheSite_FacingTheViewer_AndHasThePlanetsNight()
    {
        var patch = ColonyGroundPatchBuilder.Build(TwoLots());
        double r = 3.4e6, ppm = 4;
        // A site straight toward the viewer: up is view +Z, east is right, north is up the screen.
        var frame = new ColonySurfaceFrame(new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(0, 1, 0), r);
        double cx = 640, cy = 360 + 0; // the site is at the planet's centre on screen when it faces the viewer
        var renderer = new ColonyPatchRenderer();
        renderer.Build(patch, frame, cx, cy, ppm, (0, 0, 1), (180, 120, 90), 1f);
        Assert.That(renderer.TriangleCount, Is.GreaterThan(20));
        foreach (var v in renderer.Vertices.ToArray())
        {
            Assert.That(Math.Abs(v.Position.X - cx), Is.LessThanOrEqualTo(patch.HalfLengthM * ppm + 1e-3));
            Assert.That(Math.Abs(v.Position.Y - cy), Is.LessThanOrEqualTo(patch.HalfWidthM * ppm + 1e-3));
        }
        // The pad's east rim, as drawn: east is right on screen.
        var day = renderer.Vertices.ToArray();
        float dayGround = day[0].Color.R;

        // Noon on the far side: the ground is in the planet's night.
        renderer.Build(patch, frame, cx, cy, ppm, (0, 0, -1), (180, 120, 90), 1f);
        float nightGround = renderer.Vertices[0].Color.R;
        Assert.That(nightGround, Is.LessThan(dayGround * 0.5f), "the patch's ground has the planet's night");
        Assert.That(nightGround, Is.EqualTo(180 / 255f * SphereDrawer.Ambient).Within(1e-4));

        // Turned away from the viewer, only what faces the viewer is kept: none of the ground.
        var away = new ColonySurfaceFrame(new Vector3(0, 0, -1), new Vector3(1, 0, 0), new Vector3(0, -1, 0), r);
        renderer.Build(patch, away, cx, cy, ppm, (0, 0, 1), (180, 120, 90), 1f);
        Assert.That(renderer.TriangleCount, Is.LessThan(patch.Mesh.TriangleCount / 2));
    }

    [Test]
    public void SeenWithItsUpUpTheScreen_AFacilitysRoofIsOverItsNearWall_AndBothAreLit()
    {
        // The crane alone (a box 4 by 8 m, 12 high): seen from the south, 38° over the horizon (Camera.FacingOrbit).
        var view = TwoLots();
        var port = view.Lots[0];
        var crane = new ColonyLayoutView(80, 22, new List<ColonyLotView> { port with { Zones = port.Zones.Skip(1).ToList() } });
        var patch = ColonyGroundPatchBuilder.Build(crane);
        double s = Math.Sin(38 * Math.PI / 180), c = Math.Cos(38 * Math.PI / 180);
        var frame = new ColonySurfaceFrame(new Vector3(0, c, s), new Vector3(1, 0, 0), new Vector3(0, s, -c), 6.4e6);
        var renderer = new ColonyPatchRenderer();
        // Small enough to be drawn untextured; the site in the middle; the star behind the viewer.
        const double Ppm = 0.4;
        renderer.Build(patch, frame, 0, c * 6.4e6 * Ppm, Ppm, (0, 0, 1), (180, 120, 90), 1f);
        var drawn = renderer.Vertices.ToArray();

        double Screen(double north, double up) => -(north * s + up * c) * Ppm;
        double top = patch.TopM, foot = ColonyGroundPatchBuilder.ApronHeightM;
        double roofFar = Screen(4, top), roofNear = Screen(-4, top), wallFoot = Screen(-4, foot);
        Assert.That(roofFar, Is.LessThan(roofNear), "up the screen: the roof's far edge, its near edge, the near wall's foot");
        Assert.That(roofNear, Is.LessThan(wallFoot));

        // What is drawn last over a point of the crane's (its middle is 15 m west of the site).
        (double Lo, double Hi, float Light) LastAt(double y)
        {
            for (int t = drawn.Length - 3; t >= 0; t -= 3)
            {
                var (p, q, r) = (drawn[t].Position, drawn[t + 1].Position, drawn[t + 2].Position);
                double Side(SDL3.SDL.FPoint a, SDL3.SDL.FPoint b) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (-15.1 * Ppm - a.X);
                double d1 = Side(p, q), d2 = Side(q, r), d3 = Side(r, p);
                if (d1 >= 0 && d2 >= 0 && d3 >= 0 || d1 <= 0 && d2 <= 0 && d3 <= 0)
                    return (Math.Min(p.Y, Math.Min(q.Y, r.Y)), Math.Max(p.Y, Math.Max(q.Y, r.Y)), drawn[t].Color.R);
            }
            return default;
        }
        var roof = LastAt((roofFar + roofNear) / 2);
        Assert.That(roof.Lo, Is.EqualTo(roofFar).Within(0.02));
        Assert.That(roof.Hi, Is.EqualTo(roofNear).Within(0.02), "the roof is over what stands behind it");
        var wall = LastAt((roofNear + wallFoot) / 2);
        Assert.That(wall.Lo, Is.EqualTo(roofNear).Within(0.02));
        Assert.That(wall.Hi, Is.EqualTo(wallFoot).Within(0.02), "the wall toward the viewer is the one that shows");
        Assert.That(roof.Light, Is.GreaterThan(0.2f));
        Assert.That(wall.Light, Is.GreaterThan(0.2f));
    }

    [Test]
    public void OnASmallMoon_TheDrawnPatch_BendsDownWithTheGround()
    {
        var frame = new ColonySurfaceFrame(new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(0, 1, 0), 10_000);
        var corner = ColonyPatchRenderer.OnSphere(frame, 500, 0, 0);
        // 500 m off the site on a 10 km moon the ground is 12.5 m below the tangent plane, nearly on the sphere.
        Assert.That(corner.Z, Is.EqualTo(10_000 - 12.5).Within(1e-9));
        Assert.That(corner.Length(), Is.EqualTo(10_000).Within(0.05));
    }

    [Test]
    public void APinnedColony_StaysInTheMiddleOfTheScreen_AsItsBodyTurns_AndMovesOnSmoothly()
    {
        var camera = new Camera(() => new Vector2(1280, 720));
        var centre = new Vector3(1.49e11, 2.1e9, 0);
        camera.PinToPositionForTest(5, new StaticPosition(centre));
        camera.PinnedOnSurface = true;
        camera.RenderZoom = 1;
        camera.SetZoomLevel((float)Camera.MaxZoomLevel);
        camera.SnapView();
        Assert.That(camera.TiltRad, Is.GreaterThan(0.5), "zoomed in on the colony the view is tilted");
        Assert.That(camera.MapPerspectiveBlend, Is.EqualTo(0), "and the map plane and the planet orthographic");
        Assert.That(camera.IsBehindCamera(centre, 6.371e6), Is.False, "the planet is never behind the eye");
        camera.Orbit(150, 40);

        double r = 6.371e6, day = 86_164, tilt = 23.4 * Math.PI / 180, poleAz = 0.4, lat = 45.0, lon = 10.0;
        double ppm = camera.ZoomLevel / 1.495978707e11;
        var t0 = new DateTime(2060, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        Vector3? last = null;
        int seen = 0;
        for (int s = 0; s < 86_400; s += 7)
        {
            double spin = BodySpin.SpinAt(t0.AddSeconds(s), day, tilt, poleAz, 1, 0);
            var axes = MapFrames.BodyAxesInView(spin, tilt, camera.TiltRad, camera.Azimuth, poleAz);
            var frame = ColonySurfaceFrame.InView(axes, lat, lon, r);
            camera.PlaceAt(ColonyPin.CameraPoint(camera, centre, frame));

            // Where the planet and its patch draw the site: the body's centre on screen plus the site's view offset.
            var c = camera.ViewCoordinateV2_m(centre);
            double sx = c.X + frame.Up.X * r * ppm, sy = c.Y - frame.Up.Y * r * ppm;
            Assert.That(sx, Is.EqualTo(640).Within(0.01), $"{s} s");
            Assert.That(sy, Is.EqualTo(360).Within(0.01), $"{s} s");
            if (frame.Up.Z > 0)
                seen++;

            // 7 s of spin moves the site about 7 · 465 · cos 45° m; the camera's point moves with it, no jumps.
            var at = camera.CameraWorldPosition;
            if (last is { } before)
                Assert.That((at - before).Length(), Is.LessThan(7 * 470 / Math.Max(0.05, camera.TiltScaleY)), $"{s} s");
            last = at;
        }
        Assert.That(seen, Is.GreaterThan(0), "the site faces the viewer part of the day");
    }

    // ----- On the ground of its site -----

    internal static readonly Lazy<GroundClashRulesBlueprint> ClashRules = new(() =>
    {
        var data = new Pulsar4X.Modding.ModDataStore();
        new Pulsar4X.Modding.ModLoader().LoadModManifest("Data/basemod/modInfo.json", data);
        return data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
    });

    // Seed, style, radius, albedo, temperature, pressure, hydrosphere, tectonics, dust, iron: as BattleTerrainTests' Earth.
    internal static readonly BodySurface Earth = BodySurfaces.SurfaceFor(new BodySurfaceParams(42, SurfaceStyle.Rocky, 6.371e6, 0.306, 15, 1, 71, 0.66, 0, 0.05));

    /// <summary>The first green site on Earth (in a fixed order) with water and a road within <paramref name="reachM"/> of its middle, at least
    /// <paramref name="water"/> cells of water (for the preview sheets).</summary>
    internal static ColonyGroundView WetSite(double reachM, int water)
    {
        foreach (int i in Enumerable.Range(0, 4000))
        {
            var p = BodySurface.FibonacciPoint(i * 1597 % 4000, 4000);
            double lat = Math.Round(Math.Asin(p.z) * 180 / Math.PI, 2), lon = Math.Round(Math.Atan2(p.y, p.x) * 180 / Math.PI, 2);
            if (Earth.Sample(lat, lon).Kind != SurfaceKind.Lowland)
                continue;
            var t = BattleTerrain.Generate(Earth, lat, lon, ClashRules.Value);
            bool Near(int cell) => Math.Max(Math.Abs(t.MiddleOf(cell).X - t.CrestM.X), Math.Abs(t.MiddleOf(cell).Y - t.CrestM.Y)) < reachM;
            var cells = Enumerable.Range(0, t.Ground.Length).Where(Near).ToList();
            if (cells.Count(c => t.WaterDepthM[c] > 0) >= water && cells.Any(c => t.Ways[c] == GroundWay.Road))
                return ViewOf(t, $"earth {lat} {lon}");
        }
        throw new InvalidOperationException("no such site on Earth");
    }

    // The ground as the projector sends it (GameProjector.ToColonyGroundView).
    internal static ColonyGroundView ViewOf(BattleTerrain t, string key) => new(new GroundMapView(t.Columns, t.Rows, t.CellM, t.HeightM, t.Cover, t.Ground, t.Trench, t.Wrecks, t.Craters)
        { Ways = t.Ways, WaterDepthM = t.WaterDepthM }, t.CrestM.X, t.CrestM.Y, key);

    // A green site on Earth with a road and water near enough to the colony to be on its patch.
    static readonly Lazy<(BattleTerrain Terrain, ColonyGroundView View)> GreenSite = new(() =>
    {
        foreach (int i in Enumerable.Range(0, 4000))
        {
            var p = BodySurface.FibonacciPoint(i * 1597 % 4000, 4000);
            double lat = Math.Round(Math.Asin(p.z) * 180 / Math.PI, 2), lon = Math.Round(Math.Atan2(p.y, p.x) * 180 / Math.PI, 2);
            if (Earth.Sample(lat, lon).Kind != SurfaceKind.Lowland)
                continue;
            var t = BattleTerrain.Generate(Earth, lat, lon, ClashRules.Value);
            bool Near(int cell) => Math.Max(Math.Abs(t.MiddleOf(cell).X - t.CrestM.X), Math.Abs(t.MiddleOf(cell).Y - t.CrestM.Y)) < 1200;
            var cells = Enumerable.Range(0, t.Ground.Length).Where(Near).ToList();
            if (cells.Count(c => t.WaterDepthM[c] > 0) > 20 && cells.Any(c => t.Ways[c] == GroundWay.Road))
                return (t, ViewOf(t, $"earth {lat} {lon}"));
        }
        throw new InvalidOperationException("no green site with water and a road on Earth");
    });

    // A plain slope up to the east, 1 m in 10, of grass: the site in its middle.
    internal static ColonyGroundView Slope(string key = "slope")
    {
        const int columns = 120, rows = 80;
        const double cell = 50;
        var heights = Enumerable.Range(0, columns * rows).Select(c => (float)(0.1 * (c % columns + 0.5) * cell)).ToArray();
        var map = new GroundMapView(columns, rows, cell, heights, new float[columns * rows], Enumerable.Repeat(SurfaceKind.Lowland, columns * rows).ToArray(),
            new float[columns * rows], new int[columns * rows], new int[columns * rows]);
        return new ColonyGroundView(map, 60.5 * cell, 40.5 * cell, key);
    }

    // The height of the patch's ground (its first GroundTriangles) under a place, from the triangle it is over.
    internal static double GroundAt(ColonyGroundPatch patch, double x, double y)
    {
        var m = patch.Mesh;
        for (int k = 0; k < patch.GroundTriangles; k++)
        {
            int a = 3 * m.Triangles[3 * k], b = 3 * m.Triangles[3 * k + 1], c = 3 * m.Triangles[3 * k + 2];
            double ax = m.Points[a], ay = m.Points[a + 1], bx = m.Points[b], by = m.Points[b + 1], cx = m.Points[c], cy = m.Points[c + 1];
            double d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
            double u = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / d, v = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / d;
            if (u >= -1e-9 && v >= -1e-9 && u + v <= 1 + 1e-9)
                return u * m.Points[a + 2] + v * m.Points[b + 2] + (1 - u - v) * m.Points[c + 2];
        }
        throw new InvalidOperationException($"({x}, {y}) is off the ground");
    }

    /// <summary>
    /// On the ground of its site the patch has the battle map's ground (a battle at the colony is fought on <see cref="BattleTerrain.Generate"/>
    /// at its site, the colony on the objective): its heights over the site's, its water darker where deeper, its roads; and its rise and fall
    /// and its colour fade smoothly into the planet's at its edge, which lies on the sphere.
    /// </summary>
    [Test]
    public void OnTheGroundOfItsSite_ThePatchHasTheBattleMapsGround_FadingIntoThePlanetAtItsEdge()
    {
        var (terrain, ground) = GreenSite.Value;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var patch = ColonyGroundPatchBuilder.Build(TwoLots(), SpaceportStyle.Runway, ground);
        double buildMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        ColonyGroundPatchBuilder.Build(TwoLots(), SpaceportStyle.Runway, ground);
        double againMs = watch.Elapsed.TotalMilliseconds;
        var flat = ColonyGroundPatchBuilder.Build(TwoLots(), SpaceportStyle.Runway);
        watch.Restart();
        ColonyGroundPatchBuilder.Build(TwoLots(), SpaceportStyle.Runway);
        double flatMs = watch.Elapsed.TotalMilliseconds;
        var renderer = new ColonyPatchRenderer();
        var frame = new ColonySurfaceFrame(new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(0, 1, 0), 6.371e6);
        renderer.Build(patch, frame, 400, 300, 0.2, (0.3, 0.3, 0.9), (120, 110, 100), 1f);
        watch.Restart();
        for (int i = 0; i < 10; i++)
            renderer.Build(patch, frame, 400, 300, 0.2, (0.3, 0.3, 0.9), (120, 110, 100), 1f);
        double frameMs = watch.Elapsed.TotalMilliseconds / 10;
        var flatRenderer = new ColonyPatchRenderer();
        flatRenderer.Build(flat, frame, 400, 300, 0.2, (0.3, 0.3, 0.9), (120, 110, 100), 1f);
        watch.Restart();
        for (int i = 0; i < 10; i++)
            flatRenderer.Build(flat, frame, 400, 300, 0.2, (0.3, 0.3, 0.9), (120, 110, 100), 1f);
        TestContext.Out.WriteLine($"patch built in {buildMs:0} ms the first time, {againMs:0.0} ms after (the flat one {flatMs:0.00} ms): {patch.Mesh.TriangleCount} triangles "
            + $"({patch.GroundTriangles} of ground, {patch.WayTriangles} of roads), {flat.Mesh.TriangleCount} on the flat patch; its frame worked out in {frameMs:0.0} ms (the flat one's {watch.Elapsed.TotalMilliseconds / 10:0.00} ms)");

        Assert.That(patch.GroundKey, Is.EqualTo(ground.Key));
        Assert.That(patch.GroundHalfM, Is.EqualTo(ColonyGroundPatchBuilder.MinGroundHalfM).Within(terrain.CellM));
        int steps = (int)Math.Round(patch.GroundHalfM / terrain.CellM);
        Assert.That(patch.GroundTriangles, Is.EqualTo(2 * 4 * steps * steps), "two triangles to a cell's square");
        Assert.That(patch.WayTriangles, Is.GreaterThan(0), "its roads");
        Assert.That(patch.Mesh.TriangleCount, Is.LessThan(20000), "light enough to draw each frame");
        Assert.That((patch.HalfLengthM, patch.HalfWidthM), Is.EqualTo((flat.HalfLengthM, flat.HalfWidthM)), "the colony's own patch, as the map zooms to it");
        Assert.That(patch.ReachM, Is.GreaterThanOrEqualTo(Math.Sqrt(2) * patch.GroundHalfM));

        // The battle map's heights, over the site's, out where nothing is levelled and nothing faded.
        double site = terrain.HeightM[terrain.CellAt(terrain.CrestM)];
        var m = patch.Mesh;
        int compared = 0;
        for (int k = 0; k < patch.GroundTriangles; k++)
            for (int v = 0; v < 3; v++)
            {
                int i = 3 * m.Triangles[3 * k + v];
                double x = m.Points[i], y = m.Points[i + 1], z = m.Points[i + 2];
                double reach = Math.Max(Math.Abs(x), Math.Abs(y));
                // Clear of the colony's and its runway's pads.
                if (reach < 450 || Math.Sqrt(Math.Sqrt(Math.Pow(x, 4) + Math.Pow(y, 4))) > ColonyGroundPatchBuilder.FadeFromShare * patch.GroundHalfM - 1)
                    continue;
                var at = new Vec2d(terrain.CrestM.X + x, terrain.CrestM.Y + y);
                Assert.That(z, Is.EqualTo(terrain.HeightM[terrain.CellAt(at)] - site).Within(0.01), $"at ({x}, {y})");
                compared++;
            }
        Assert.That(compared, Is.GreaterThan(1000));

        // Its edge on the sphere, and no step on the way out to it.
        var ground3 = Enumerable.Range(0, patch.GroundTriangles * 3).Select(n => 3 * m.Triangles[n]).Distinct()
            .Select(i => (X: (double)m.Points[i], Y: (double)m.Points[i + 1], Z: (double)m.Points[i + 2])).ToList();
        var edge = ground3.Where(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) > patch.GroundHalfM - 1).ToList();
        Assert.That(edge.Count, Is.EqualTo(8 * steps));
        Assert.That(edge.Max(p => Math.Abs(p.Z)), Is.LessThan(1e-6), "the edge at 0 m");
        double relief = ground3.Max(p => p.Z) - ground3.Min(p => p.Z), steepest = 0, outer = 0;
        var byPlace = ground3.ToDictionary(p => ((int)Math.Round(p.X / terrain.CellM), (int)Math.Round(p.Y / terrain.CellM)));
        foreach (var p in ground3)
            foreach (var (di, dj) in new[] { (1, 0), (0, 1) })
            {
                if (!byPlace.TryGetValue(((int)Math.Round(p.X / terrain.CellM) + di, (int)Math.Round(p.Y / terrain.CellM) + dj), out var q))
                    continue;
                double step = Math.Abs(q.Z - p.Z);
                if (Math.Max(Math.Max(Math.Abs(p.X), Math.Abs(p.Y)), Math.Max(Math.Abs(q.X), Math.Abs(q.Y))) > 0.9 * patch.GroundHalfM)
                    outer = Math.Max(outer, step);
                else
                    steepest = Math.Max(steepest, step);
            }
        Assert.That(relief, Is.GreaterThan(10), "hills");
        Assert.That(outer, Is.LessThanOrEqualTo(steepest), "it fades down to the edge no more steeply than its own slopes");
        Assert.That(m.Parts.Contains(ColonyGroundPatch.BorderPart), Is.False, "no frame round it");

        // Its colour fades into the planet's: none of it by the colony, all of it at the edge.
        var middles = Enumerable.Range(0, patch.GroundTriangles).Select(k => (k, Reach: Enumerable.Range(0, 3).Max(v => Math.Max(Math.Abs(m.Points[3 * m.Triangles[3 * k + v]]), Math.Abs(m.Points[3 * m.Triangles[3 * k + v] + 1]))))).ToList();
        Assert.That(middles.Where(t => t.Reach < 500).Max(t => patch.PlanetShare[t.k]), Is.EqualTo(0));
        Assert.That(middles.Where(t => t.Reach > patch.GroundHalfM - 1).Min(t => patch.PlanetShare[t.k]), Is.GreaterThan(240));

        // Water: blue, and darker where deeper.
        double Bright(int k) => patch.Palette[m.Parts[k]].r + patch.Palette[m.Parts[k]].g + patch.Palette[m.Parts[k]].b;
        var water = Enumerable.Range(0, patch.GroundTriangles).Select(k =>
        {
            double x = Enumerable.Range(0, 3).Average(v => m.Points[3 * m.Triangles[3 * k + v]]), y = Enumerable.Range(0, 3).Average(v => m.Points[3 * m.Triangles[3 * k + v] + 1]);
            double Depth(double dx, double dy) => terrain.DepthAt(terrain.CellAt(new Vec2d(terrain.CrestM.X + x + dx, terrain.CrestM.Y + y + dy)));
            // Open water, away from its banks and from fords.
            bool open = new[] { (0.0, 0.0), (50.0, 0.0), (-50.0, 0.0), (0.0, 50.0), (0.0, -50.0) }.All(d => Depth(d.Item1, d.Item2) > 1);
            return (k, Depth: open ? Depth(0, 0) : 0, Reach: Math.Max(Math.Abs(x), Math.Abs(y)));
        }).Where(t => t.Depth > 0 && t.Reach < ColonyGroundPatchBuilder.FadeFromShare * patch.GroundHalfM).ToList();
        Assert.That(water, Is.Not.Empty);
        Assert.That(water.All(t => patch.Palette[m.Parts[t.k]].b > patch.Palette[m.Parts[t.k]].r), Is.True, "blue");
        var shallow = water.Where(t => t.Depth < 3).Select(t => Bright(t.k)).DefaultIfEmpty(double.NaN).Average();
        var deep = water.Where(t => t.Depth > 6).Select(t => Bright(t.k)).DefaultIfEmpty(double.NaN).Average();
        if (!double.IsNaN(shallow) && !double.IsNaN(deep))
            Assert.That(deep, Is.LessThan(shallow), "darker where deeper");

        // The same ground every time.
        var again = ColonyGroundPatchBuilder.Build(TwoLots(), SpaceportStyle.Runway, GreenSite.Value.View);
        Assert.That(again.Mesh.Points, Is.EqualTo(patch.Mesh.Points));
        Assert.That(again.Mesh.Parts, Is.EqualTo(patch.Mesh.Parts));
        Assert.That(renderer.TriangleCount, Is.GreaterThan(patch.GroundTriangles / 2), "drawn");
    }

    /// <summary>On a slope each facility stands on its own pad levelled into the ground: no ground above it, walls down to the ground
    /// where it falls away, the facility's foot on the pad; the Spaceport's pad and the runway at the heights they are drawn at.</summary>
    [Test]
    public void OnASlope_EachFacilityStandsOnALevelPad_NeitherFloatingNorSunk()
    {
        var view = TwoLots();
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, Slope());
        var points = Points(patch.Mesh).ToList();
        double margin = ColonyGroundPatchBuilder.PadMarginM;
        foreach (var lot in view.Lots)
            for (int c = 0; c < lot.Cells.Count; c++)
            {
                var cell = lot.Cells[c];
                double rx = lot.CellLengthM / 2 + margin, ry = lot.CellWidthM / 2 + margin, up = 0.1 * cell.CentreX;
                string what = $"{lot.Name} at ({cell.CentreX}, {cell.CentreY})";
                // The pad's top, flat, at the ground's height at the facility's middle.
                Assert.That(Has(patch.Mesh, cell.CentreX - rx, cell.CentreY - ry, up + Apron) && Has(patch.Mesh, cell.CentreX + rx, cell.CentreY + ry, up + Apron), Is.True, what + ": its pad");
                double lowest = double.PositiveInfinity;
                for (int i = 0; i <= 6; i++)
                    for (int j = 0; j <= 6; j++)
                    {
                        double g = GroundAt(patch, cell.CentreX - rx + i * rx / 3, cell.CentreY - ry + j * ry / 3);
                        Assert.That(g, Is.LessThanOrEqualTo(up + 1e-4), what + ": no ground over its pad");
                        lowest = Math.Min(lowest, g);
                    }
                // Where the ground is lower, walls down into it.
                if (lowest < up - 0.02)
                    Assert.That(points.Any(p => Math.Abs(Math.Abs(p.X - cell.CentreX) - rx) < 1e-3 && Math.Abs(Math.Abs(p.Y - cell.CentreY) - ry) < 1e-3 && p.Z < lowest), Is.True, what + ": its walls reach the ground");
                // What stands on it stands on its top: the foot of its first zone (a disc, from the ground) there.
                var zone = lot.Zones[0];
                Assert.That(Has(patch.Mesh, cell.CentreX + zone.MaxX, cell.CentreY + (zone.MinY + zone.MaxY) / 2, up + Apron), Is.True, what + ": standing on its pad");
            }
        // The ground round the colony is levelled to its pads, and is the slope again further out.
        Assert.That(GroundAt(patch, 0, -400), Is.EqualTo(0).Within(1e-3));
        Assert.That(GroundAt(patch, 400, -400), Is.EqualTo(40).Within(1e-3));

        var port = view.Lots[0].Cells[0];
        var flat = ColonyGroundPatchBuilder.PadOf(view);
        Assert.That(patch.Pad.UpM, Is.EqualTo(flat.UpM + 0.1 * port.CentreX).Within(1e-6), "the Spaceport's pad on its pad");
        Assert.That(patch.Strip, Is.Not.Null);
        Assert.That(patch.Strip!.Value.UpM, Is.EqualTo(0).Within(0.5), "the runway at the ground's height on the whole, 0 m along its middle");
        Assert.That(Has(patch.Mesh, -ColonyGroundPatchBuilder.StripLengthM / 2, patch.Strip.Value.NorthM - ColonyGroundPatchBuilder.StripWidthM / 2, patch.Strip.Value.UpM), Is.True, "its runway there");
        Assert.That(patch.TopM, Is.GreaterThanOrEqualTo(points.Max(p => p.Z) - 1e-4), "its top, in the mesh's single precision");
    }

    // Flat grass, the site in its middle: a lake from the south edge up to 125 m north of the site, 50 m wide either side of it (its column of
    // cells from 25 m west to 25 m east); a road west to east through the site, on a bridge over the lake; east of 75 m, south of 75 m north
    // of the site, a hill rising 1 in 2.
    static ColonyGroundView LakeAndHill(string key = "lake")
    {
        const int columns = 120, rows = 80;
        const double cell = 50;
        int n = columns * rows;
        var ground = Enumerable.Repeat(SurfaceKind.Lowland, n).ToArray();
        var depth = new float[n];
        var ways = new GroundWay[n];
        var heights = new float[n];
        for (int c = 0; c < n; c++)
        {
            int column = c % columns, row = c / columns;
            double x = (column + 0.5) * cell - 60.5 * cell, y = (row + 0.5) * cell - 40.5 * cell;
            if (column == 60 && row <= 42)
                (ground[c], depth[c]) = (SurfaceKind.Ocean, 4);
            if (row == 40)
                ways[c] = column == 60 ? GroundWay.Bridge : GroundWay.Road;
            if (x > 75 && y < 75)
                heights[c] = (float)(0.5 * (x - 75));
        }
        var map = new GroundMapView(columns, rows, cell, heights, new float[n], ground, new float[n], new int[n], new int[n]) { Ways = ways, WaterDepthM = depth };
        return new ColonyGroundView(map, 60.5 * cell, 40.5 * cell, key);
    }

    static IEnumerable<(double X, double Y)> Over(double x0, double y0, double x1, double y1, double spacing)
    {
        int nx = Math.Max(1, (int)Math.Ceiling((x1 - x0) / spacing)), ny = Math.Max(1, (int)Math.Ceiling((y1 - y0) / spacing));
        for (int j = 0; j <= ny; j++)
            for (int i = 0; i <= nx; i++)
                yield return (x0 + (x1 - x0) * i / nx, y0 + (y1 - y0) * j / ny);
    }

    /// <summary>
    /// By a lake and a hill each facility is fitted to the ground on its own: those whose pads would be in the water, on its bank or on the
    /// hill are moved, each by its own way, to dry flat ground near where the layout had it, clear of the others and of the road; the rest
    /// stay where they were. The runway is moved off the lake too. The same ground gives the same places.
    /// </summary>
    [Test]
    public void ByALakeAndAHill_EachFacilityIsMovedOnItsOwn_ToDryFlatGround()
    {
        var view = TwoLots(tanks: 8);
        var site = LakeAndHill();
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, site);
        var paint = new GroundMapPaint(site.Map);
        double Wet(double x, double y) => paint.Wetness((float)(x + site.SiteXM), (float)(y + site.SiteYM));
        // The ground's own height (between the middles of its cells), over the site's.
        double Height(double x, double y) => paint.Between(site.Map.HeightM, (float)(x + site.SiteXM), (float)(y + site.SiteYM));
        var laid = patch.Layout!;
        double margin = ColonyGroundPatchBuilder.PadMarginM;
        var pads = new List<(double X0, double Y0, double X1, double Y1, string What)>();
        var moves = new List<(double Dx, double Dy)>();
        int stayed = 0;
        for (int l = 0; l < view.Lots.Count; l++)
            for (int c = 0; c < view.Lots[l].Cells.Count; c++)
            {
                var lot = laid.Lots[l];
                var cell = lot.Cells[c];
                var was = view.Lots[l].Cells[c];
                double rx = lot.CellLengthM / 2 + margin, ry = lot.CellWidthM / 2 + margin;
                string what = $"{lot.Name} {c} at ({cell.CentreX:0.0}, {cell.CentreY:0.0})";
                pads.Add((cell.CentreX - rx, cell.CentreY - ry, cell.CentreX + rx, cell.CentreY + ry, what));
                Assert.That(Over(cell.CentreX - rx, cell.CentreY - ry, cell.CentreX + rx, cell.CentreY + ry, 2).Max(p => Wet(p.X, p.Y)),
                    Is.LessThan(GroundMapPaint.WaterFrom), what + ": dry");
                var heights = Over(cell.CentreX - rx, cell.CentreY - ry, cell.CentreX + rx, cell.CentreY + ry, 2).Select(p => Height(p.X, p.Y)).ToList();
                Assert.That((heights.Max() - heights.Min()) / (2 * Math.Max(rx, ry)), Is.LessThanOrEqualTo(ColonyGroundPatchBuilder.MaxPadSlope + 0.02), what + ": not on the hill");
                if (cell.CentreX == was.CentreX && cell.CentreY == was.CentreY)
                    stayed++;
                else
                {
                    moves.Add((cell.CentreX - was.CentreX, cell.CentreY - was.CentreY));
                    Assert.That(Math.Sqrt(Math.Pow(cell.CentreX - was.CentreX, 2) + Math.Pow(cell.CentreY - was.CentreY, 2)), Is.LessThan(200), what + ": near where it was");
                }
            }
        Assert.That(stayed, Is.GreaterThanOrEqualTo(2), "those on dry flat ground stay");
        Assert.That(moves.Count, Is.GreaterThanOrEqualTo(3), "those in the lake and on the hill are moved");
        Assert.That(moves.Distinct().Count(), Is.GreaterThan(1), "each by its own way, not the colony as one block");
        for (int i = 0; i < pads.Count; i++)
            for (int j = i + 1; j < pads.Count; j++)
                Assert.That(pads[i].X0 < pads[j].X1 && pads[j].X0 < pads[i].X1 && pads[i].Y0 < pads[j].Y1 && pads[j].Y0 < pads[i].Y1, Is.False,
                    $"{pads[i].What} and {pads[j].What} overlap");
        // The ferries' pad is where its Spaceport was put.
        var port = laid.Lots[0].Cells[0];
        Assert.That(Math.Abs(patch.Pad.EastM - port.CentreX), Is.LessThan(laid.Lots[0].CellLengthM / 2));
        Assert.That(Math.Abs(patch.Pad.NorthM - port.CentreY), Is.LessThan(laid.Lots[0].CellWidthM / 2));

        // The runway off the lake, on flat ground.
        var strip = patch.Strip!.Value;
        double half = ColonyGroundPatchBuilder.StripLengthM / 2, side = ColonyGroundPatchBuilder.StripWidthM / 2;
        Assert.That(Over(strip.EastM - half, strip.NorthM - side, strip.EastM + half, strip.NorthM + side, 5).Max(p => Wet(p.X, p.Y)), Is.LessThan(GroundMapPaint.WaterFrom), "the runway dry");
        Assert.That(strip.NorthM, Is.GreaterThan(view.WidthM / 2 + ColonyGroundPatchBuilder.StripOffM), "moved north, past the lake's end");
        Assert.That(Has(patch.Mesh, strip.EastM - half, strip.NorthM - side, strip.UpM), Is.True, "laid there");
        Assert.That(pads.Any(p => p.X0 < strip.EastM + half && strip.EastM - half < p.X1 && p.Y0 < strip.NorthM + side && strip.NorthM - side < p.Y1), Is.False, "on no pad");

        var again = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, LakeAndHill());
        Assert.That(again.Mesh.Points, Is.EqualTo(patch.Mesh.Points), "the same places every time");
        Assert.That(again.Ways, Is.EqualTo(patch.Ways));
        Assert.That(ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, Slope()).Layout!.Lots.SelectMany(l => l.Cells), Is.EqualTo(view.Lots.SelectMany(l => l.Cells)),
            "on a gentle slope nothing is moved");
    }

    /// <summary>
    /// The ground's road through the colony is cut off where it would cross a facility's pad or the runway, and each cut end is linked to one of
    /// the colony's streets; the streets keep off the water and the pads, and only the ground's bridge crosses the lake.
    /// </summary>
    [Test]
    public void TheGroundsRoads_StopAtThePads_AndAreLinkedIntoTheColonysStreets()
    {
        var view = TwoLots(tanks: 8);
        var site = LakeAndHill();
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, site);
        var paint = new GroundMapPaint(site.Map);
        bool Wet(System.Numerics.Vector2 p) => paint.Wetness((float)(p.X + site.SiteXM), (float)(p.Y + site.SiteYM)) > GroundMapPaint.WaterFrom;
        var laid = patch.Layout!;
        var boxes = laid.Lots.SelectMany(l => l.Cells.Select(c => (X0: c.CentreX - l.CellLengthM / 2 - 1, Y0: c.CentreY - l.CellWidthM / 2 - 1,
            X1: c.CentreX + l.CellLengthM / 2 + 1, Y1: c.CentreY + l.CellWidthM / 2 + 1))).ToList();
        var strip = patch.Strip!.Value;
        boxes.Add((strip.EastM - 300, strip.NorthM - 15, strip.EastM + 300, strip.NorthM + 15));
        static IEnumerable<System.Numerics.Vector2> Along(ColonyWay w) => Enumerable.Range(1, 19).Select(i => System.Numerics.Vector2.Lerp(w.A, w.B, i / 20f));

        var ways = patch.Ways;
        var streets = ways.Where(w => w.Kind == ColonyWayKind.Street).ToList();
        var links = ways.Where(w => w.Kind == ColonyWayKind.Link).ToList();
        Assert.That(streets, Is.Not.Empty, "the colony's streets");
        Assert.That(ways.Any(w => w.Kind == ColonyWayKind.Bridge), Is.True, "the bridge kept");
        foreach (var w in ways.Where(w => w.Kind != ColonyWayKind.Street))
            foreach (var p in Along(w))
                Assert.That(boxes.Any(b => p.X > b.X0 && p.X < b.X1 && p.Y > b.Y0 && p.Y < b.Y1), Is.False, $"{w.Kind} from {w.A} to {w.B} over a pad or the runway");
        foreach (var w in ways.Where(w => w.Kind is ColonyWayKind.Street or ColonyWayKind.Link or ColonyWayKind.Road))
            Assert.That(Along(w).Count(Wet), Is.LessThanOrEqualTo(w.Kind == ColonyWayKind.Road ? 19 : 0), $"{w.Kind} from {w.A} to {w.B} over the water");

        // Every end of the road cut off near the colony is linked to a street.
        static float Off(System.Numerics.Vector2 p, ColonyWay w)
        {
            var ab = w.B - w.A;
            float t = Math.Clamp(System.Numerics.Vector2.Dot(p - w.A, ab) / Math.Max(1e-6f, ab.LengthSquared()), 0, 1);
            return System.Numerics.Vector2.Distance(p, w.A + ab * t);
        }
        var roads = ways.Where(w => w.Kind is ColonyWayKind.Road or ColonyWayKind.Bridge).ToList();
        var ends = roads.SelectMany(w => new[] { w.A, w.B }).Where(p => p.Length() < 400)
            .Where(p => roads.Count(w => System.Numerics.Vector2.Distance(w.A, p) < 0.01f || System.Numerics.Vector2.Distance(w.B, p) < 0.01f) == 1).ToList();
        Assert.That(ends, Is.Not.Empty, "the road is cut where it ran through the colony");
        foreach (var end in ends)
            Assert.That(links.Any(l => System.Numerics.Vector2.Distance(l.A, end) < 0.01f) || streets.Any(s => Off(end, s) < 0.5f), Is.True, $"the road's end at {end} leads into a street");
        foreach (var link in links)
            Assert.That(streets.Min(s => Off(link.B, s)), Is.LessThan(0.01f), $"the link from {link.A} ends on a street");
        Assert.That(patch.WayTriangles, Is.GreaterThan(0));
    }

    /// <summary>
    /// The ground of a site is baked into one picture as the battle map paints it (<see cref="ColonyGroundBake"/>): the same every time, a place
    /// of the site frame where <see cref="ColonyGroundBake.Uv"/> says (the lake blue, the grass green, as the map's own paint), and the planet's
    /// colour at its edge, none of it by the colony.
    /// </summary>
    [Test]
    public void TheBakedGround_IsTheBattleMapsGround_WhereItsUvSays_FadingIntoThePlanet()
    {
        var site = LakeAndHill();
        var patch = ColonyGroundPatchBuilder.Build(TwoLots(tanks: 8), SpaceportStyle.Runway, site);
        double half = patch.GroundHalfM;
        Assert.That(ColonyGroundBake.SizeFor(half), Is.EqualTo(1024), "3 km of ground at under 3 m a texel");
        Assert.That(ColonyGroundBake.SizeFor(4000), Is.EqualTo(ColonyGroundBake.MaxSize));
        Assert.That(ColonyGroundBake.SizeFor(100), Is.EqualTo(ColonyGroundBake.MinSize));
        Assert.That(ColonyGroundBake.Uv(-half, half, half), Is.EqualTo(new System.Numerics.Vector2(0, 0)), "north west at the top left");
        Assert.That(ColonyGroundBake.Uv(half, -half, half), Is.EqualTo(new System.Numerics.Vector2(1, 1)));
        Assert.That(ColonyGroundBake.Uv(0, 0, half), Is.EqualTo(new System.Numerics.Vector2(0.5f, 0.5f)));

        const int size = 256;
        (byte, byte, byte) planet = (120, 110, 90);
        var pixels = ColonyGroundBake.Pixels(site, half, size, planet);
        Assert.That(ColonyGroundBake.Pixels(site, half, size, planet), Is.EqualTo(pixels), "the same every time");
        Assert.That(pixels.Where((_, i) => i % 4 == 3).All(a => a == 255), Is.True, "opaque");
        (int R, int G, int B) At(double east, double north)
        {
            var uv = ColonyGroundBake.Uv(east, north, half);
            int i = 4 * (Math.Min(size - 1, (int)(uv.Y * size)) * size + Math.Min(size - 1, (int)(uv.X * size)));
            return (pixels[i], pixels[i + 1], pixels[i + 2]);
        }
        var lake = At(0, -600);
        Assert.That(lake.B, Is.GreaterThan(lake.R + 40), "the lake blue");
        var grass = At(-400, 300);
        Assert.That(grass.G, Is.GreaterThan(grass.B + 30), "the grass green");
        var paint = new GroundMapPaint(site.Map);
        var painted = paint.Ground((float)(-400 + site.SiteXM), (float)(300 + site.SiteYM)) * 255;
        Assert.That(Math.Abs(grass.G - painted.Y), Is.LessThan(25), "as the battle map paints it");
        foreach (var (east, north) in new[] { (-half, -half), (half, half), (0.0, half), (-half, 0.0) })
            Assert.That(At(Math.Clamp(east, -half + 1, half - 1), Math.Clamp(north, -half + 1, half - 1)), Is.EqualTo(((int)planet.Item1, (int)planet.Item2, (int)planet.Item3)), "the planet's colour at the edge");
        Assert.That(At(-400, 300), Is.Not.EqualTo(((int)planet.Item1, (int)planet.Item2, (int)planet.Item3)));
    }

    /// <summary>
    /// Once the ground of a site is baked, the patch's ground is drawn in a call of its own with that texture, each corner at its place on it and
    /// lit by its own normal, so one triangle's light runs smoothly into the next; the roads, the pads and their walls and the facilities stay
    /// on the atlas. Until then the ground is drawn plain on the atlas.
    /// </summary>
    [Test]
    public void TheGroundOfASite_IsDrawnWithItsBakedTexture_UvMappedAndSmoothlyLit()
    {
        var made = new List<IntPtr>();
        var textures = new ColonyGroundTextures((r, pixels, width) => { made.Add((IntPtr)(100 + made.Count)); return made[^1]; }, _ => { }, inline: true);
        var view = TwoLots(tanks: 8);
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, LakeAndHill());
        double half = patch.GroundHalfM, ppm = 0.2;
        var frame = new ColonySurfaceFrame(new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(0, 1, 0), 6.371e9);
        (byte, byte, byte) planet = (120, 110, 90);

        var plain = new ColonyPatchRenderer { GroundTextures = new ColonyGroundTextures(inline: false) };
        plain.Build(patch, frame, 400, 300, ppm, (0.3, 0.3, 0.9), planet, 1f);
        Assert.That(plain.GroundVertices.Length, Is.EqualTo(0), "while it bakes, the ground plain");
        Assert.That(plain.Vertices.Length / 3, Is.GreaterThanOrEqualTo(patch.GroundTriangles));

        var renderer = new ColonyPatchRenderer { GroundTextures = textures };
        renderer.Build(patch, frame, 400, 300, ppm, (0.3, 0.3, 0.9), planet, 1f);
        var ground = renderer.GroundVertices.ToArray();
        Assert.That(ground.Length, Is.EqualTo(3 * patch.GroundTriangles), "all the ground, in its own call");
        Assert.That(textures.Bakes, Is.EqualTo(1));
        var light = new Dictionary<(int, int), float>();
        foreach (var v in ground)
        {
            double east = (v.Position.X - 400) / ppm, north = (300 - v.Position.Y) / ppm;
            var uv = ColonyGroundBake.Uv(east, north, half);
            Assert.That(v.TexCoord.X, Is.EqualTo(uv.X).Within(1e-3), $"its place on the baked ground at ({east:0}, {north:0})");
            Assert.That(v.TexCoord.Y, Is.EqualTo(uv.Y).Within(1e-3));
            Assert.That(v.Color.R == v.Color.G && v.Color.G == v.Color.B && v.Color.A == 1f, Is.True, "white light on the texture's colour");
            var key = ((int)Math.Round(east), (int)Math.Round(north));
            if (light.TryGetValue(key, out var had))
                Assert.That(v.Color.R, Is.EqualTo(had).Within(1e-6), $"one light at the corner ({east:0}, {north:0}) of every triangle round it");
            else
                light[key] = v.Color.R;
        }
        Assert.That(light.Values.Max() - light.Values.Min(), Is.GreaterThan(0.02), "the hill lit unlike the flat");

        // The roads, the pads (with their walls down the hill) and the facilities on the atlas.
        Assert.That(renderer.Vertices.Length / 3, Is.GreaterThan(patch.WayTriangles), "the ways and all on them");
        int pads = patch.Mesh.Parts.Count(p => p == ColonyGroundPatch.ApronPart);
        Assert.That(pads, Is.GreaterThanOrEqualTo(2 * view.Lots.Sum(l => l.Cells.Count)), "a pad under each facility (their walls: OnASlope_…)");

        // Its texture made once for the renderer and kept.
        var texture = textures.Texture((IntPtr)7, patch, planet);
        Assert.That(texture, Is.Not.EqualTo(IntPtr.Zero));
        Assert.That(textures.Texture((IntPtr)7, patch, planet), Is.EqualTo(texture));
        Assert.That(made.Count, Is.EqualTo(1));
        Assert.That(new ColonyGroundTextures(inline: true).Ready(ColonyGroundPatchBuilder.Build(view), planet), Is.False, "the flat patch has none");
    }

    /// <summary>
    /// The baked grounds are kept and reused, their textures made once per renderer; past <see cref="ColonyGroundTextures.MaxKept"/> the least
    /// recently drawn is let go, as is one not drawn for <see cref="ColonyGroundTextures.IdleMs"/>, its texture destroyed; a new renderer bakes
    /// again (the old one's textures went with it), and <see cref="ColonyGroundTextures.Clear"/> lets all go.
    /// </summary>
    [Test]
    public void TheBakedGrounds_AreKeptAndReused_AndLetGoCleanly()
    {
        long now = 0;
        var live = new HashSet<IntPtr>();
        int next = 1;
        var textures = new ColonyGroundTextures((r, pixels, width) => { var t = (IntPtr)next++; live.Add(t); return t; }, t => Assert.That(live.Remove(t), Is.True, "destroyed once"),
            () => now, inline: true);
        (byte, byte, byte) planet = (120, 110, 90);
        var patches = Enumerable.Range(0, ColonyGroundTextures.MaxKept + 1).Select(i => ColonyGroundPatchBuilder.Build(TwoLots(), null, Slope($"slope {i}"))).ToList();
        var renderer = (IntPtr)1000;

        var first = textures.Texture(renderer, patches[0], planet);
        Assert.That(textures.Texture(renderer, patches[0], planet), Is.EqualTo(first), "reused");
        Assert.That(textures.Ready(ColonyGroundPatchBuilder.Build(TwoLots(tanks: 1), null, Slope("slope 0")), planet), Is.True, "the same ground under another layout: the same bake");
        Assert.That((textures.Bakes, live.Count), Is.EqualTo((1, 1)));
        Assert.That(textures.Texture(renderer, patches[0], (10, 10, 10)), Is.Not.EqualTo(first), "on another planet's colour, another");
        Assert.That(textures.Count, Is.EqualTo(2));

        for (int i = 1; i < patches.Count; i++)
        {
            now += 10;
            textures.Texture(renderer, patches[i], planet);
        }
        Assert.That(textures.Count, Is.EqualTo(ColonyGroundTextures.MaxKept), "no more kept");
        Assert.That(live.Count, Is.EqualTo(ColonyGroundTextures.MaxKept), "the least recently drawn's texture destroyed");
        Assert.That(live.Contains(first), Is.False);

        now += ColonyGroundTextures.IdleMs + 1;
        textures.Texture(renderer, patches[^1], planet);
        Assert.That((textures.Count, live.Count), Is.EqualTo((1, 1)), "those not drawn for a while let go");

        int bakes = textures.Bakes;
        var other = textures.Texture((IntPtr)2000, patches[^1], planet);
        Assert.That(textures.Bakes, Is.EqualTo(bakes + 1), "baked again for a new renderer");
        Assert.That(other, Is.Not.EqualTo(IntPtr.Zero));

        textures.Clear();
        Assert.That(textures.Count, Is.EqualTo(0));
        Assert.That(live.Count, Is.EqualTo(1),"the old renderer's texture went with it, not destroyed again");
        Assert.That(live.Contains(other), Is.False, "the new one's destroyed");
    }

    /// <summary>The patch on the ground of its site is built once, and again only when that ground is another (by its key), as for its layout.</summary>
    [Test]
    public void TheCache_BuildsThePatchOnItsGroundOnce_AndAgainOnlyForOtherGround()
    {
        var cache = new ColonyGroundPatchCache();
        var view = TwoLots();
        var slope = Slope();
        var first = cache.Get(1, view, null, slope);
        Assert.That(cache.Get(1, view, null, slope), Is.SameAs(first));
        Assert.That(cache.Get(1, view, null, Slope()), Is.SameAs(first), "the same ground sent again");
        Assert.That(cache.PadOf(1, view, null, slope), Is.EqualTo(first.Pad));
        Assert.That(cache.Builds, Is.EqualTo(1));
        Assert.That(cache.Get(1, view, null, Slope("another")).GroundKey, Is.EqualTo("another"));
        Assert.That(cache.Get(1, view).GroundHalfM, Is.EqualTo(0), "no ground: the flat patch");
        Assert.That(cache.Builds, Is.EqualTo(3));
    }
}

/// <summary>Colony ground patch 1223, on a real colony: the patch matches the quickstart colony's layout cell for cell.</summary>
[TestFixture]
[NonParallelizable]
public class ColonyGroundPatchLayoutTests
{
    [Test]
    public void TheQuickstartColonysPatch_HasEveryCellOfItsLayout_AndAPadOnItsSpaceport()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == faction.Id)
            .OrderByDescending(c => (c.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Count).First();
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var view = ColonyLayoutViews.Of(ColonyLayoutBuilder.Build(colonyComponentInstancesDB, game.StartingGameData));

        var patch = ColonyGroundPatchBuilder.Build(view);
        var points = new List<(double X, double Y, double Z)>();
        for (int i = 0; i + 2 < patch.Mesh.Points.Length; i += 3)
            points.Add((patch.Mesh.Points[i], patch.Mesh.Points[i + 1], patch.Mesh.Points[i + 2]));
        Assert.That(patch.HalfLengthM, Is.GreaterThan(view.LengthM / 2));
        Assert.That(patch.HalfWidthM, Is.GreaterThan(view.WidthM / 2));

        double above = ColonyGroundPatchBuilder.ApronHeightM + 0.03;
        foreach (var lot in view.Lots)
            foreach (var cell in lot.Cells)
            {
                double hx = lot.CellLengthM / 2 + 1e-3, hy = lot.CellWidthM / 2 + 1e-3;
                Assert.That(points.Any(p => p.Z > above && Math.Abs(p.X - cell.CentreX) <= hx && Math.Abs(p.Y - cell.CentreY) <= hy),
                    $"{lot.Name}: a cell at ({cell.CentreX:0.0}, {cell.CentreY:0.0}) has nothing standing on it");
            }

        var port = view.Lots.FirstOrDefault(l => l.Kind == "spaceport");
        Assert.That(port, Is.Not.Null, "the quickstart colony has a Spaceport");
        var pad = patch.Pad;
        Assert.That(pad.Source, Is.EqualTo(ColonyPadSource.SpaceportPad));
        var first = port!.Cells[0];
        Assert.That(Math.Abs(pad.EastM - first.CentreX), Is.LessThanOrEqualTo(port.CellLengthM / 2));
        Assert.That(Math.Abs(pad.NorthM - first.CentreY), Is.LessThanOrEqualTo(port.CellWidthM / 2));
        Assert.That(pad.UpM, Is.GreaterThan(ColonyGroundPatchBuilder.ApronHeightM));
    }

    /// <summary>
    /// Item 64 R3 follow-up B (Overlaps 1, 3 and 4 retired): on the ground of its site, a colony with a saved layout is drawn from it. Each
    /// built plot stands turned at its saved centre and heading (no SiteFit move), the ways are the saved road's segments and its bridge (no
    /// streets or links of the patch's own), and the complex's one runway is drawn turned where it was saved, not a separate airfield strip.
    /// </summary>
    [Test]
    public void WithASavedLayout_ThePatchDrawsItsTurnedPlots_ItsRoadsAndBridges_AndOneRunway()
    {
        static ColonyPointView P(double x, double y) => new(x, y);
        var plots = new List<ColonyPlotView>
        {
            new("c1-plot-0", "Built", "spaceport", "c1", "i1", "spaceport", P(300, 200), 40, 30, 0.5, P(300, 200), 30, 22),
            new("c1-plot-1", "Built", "airfield", "c1", "i2", "airfield", P(360, 260), 30, 20, 0.5, P(360, 260), 20, 14),
            new("c1-runway", "Reserved", "runway", "c1", null, null, P(420, 120), 600, 45, 0.5, null, 0, 0),
            new("lot-1", "Built", "fuel", null, "i3", "fuel-tank", P(-200, -150), 20, 12, 1.0, P(-200, -150), 18, 10),
            new("lot-2", "Reserved", "fuel", null, null, null, P(-100, 300), 20, 12, 0.2, null, 0, 0),
        };
        var road = new ColonyWayView("road-1", "Local", 8, new List<ColonyPointView> { P(-200, -120), P(0, -40), P(250, 160) },
            new List<ColonyBridgeView> { new(P(0, -40), P(60, 0)) }, null, null);
        var saved = new ColonySavedLayoutView(7, plots, new List<ColonyWayView> { road }, new List<ColonyWaterLineView>(), new List<ColonyOutlineView>());
        var view = ColonyGroundPatchTests.TwoLots() with { Saved = saved };

        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ColonyGroundPatchTests.Slope());
        var points = ColonyGroundPatchTests.Points(patch.Mesh).ToList();
        bool HasXY(double x, double y) => points.Any(p => Math.Abs(p.X - x) < 1e-2 && Math.Abs(p.Y - y) < 1e-2);
        (double X, double Y) Corner(ColonyPlotView p, double u, double v)
            => (p.Centre.X + u * Math.Cos(p.HeadingRad) - v * Math.Sin(p.HeadingRad), p.Centre.Y + u * Math.Sin(p.HeadingRad) + v * Math.Cos(p.HeadingRad));

        // The tank's facility, turned at its saved heading, at its saved place.
        var tank = plots[3];
        foreach (var (u, v) in new[] { (9.0, 5.0), (-9.0, 5.0), (9.0, -5.0), (-9.0, -5.0) })
        {
            var (x, y) = Corner(tank, u, v);
            Assert.That(HasXY(x, y), $"the tank's corner ({x:0.0}, {y:0.0}) is where the saved plot has it, turned");
        }
        // The reserved lot has nothing on it.
        Assert.That(points.Any(p => Math.Abs(p.X + 100) < 5 && Math.Abs(p.Y - 300) < 5 && p.Z > ColonyGroundPatchTests.GroundAt(patch, -100, 300) + 1), Is.False);

        // The saved road's two segments and its bridge, and nothing else.
        Assert.That(patch.Ways, Has.Count.EqualTo(3));
        Assert.That(patch.Ways.Count(w => w.Kind == ColonyWayKind.Bridge), Is.EqualTo(1));
        Assert.That(patch.Ways.Any(w => w.Kind is ColonyWayKind.Link), Is.False, "no links of the patch's own");
        Assert.That(patch.Ways[0].A, Is.EqualTo(new System.Numerics.Vector2(-200, -120)));

        // One runway: the complex's saved one, turned, its middle the strip.
        var runway = plots[2];
        var (rx, ry) = Corner(runway, 300, 22.5);
        Assert.That(HasXY(rx, ry), "the runway's corner is where the saved plot has it, turned");
        Assert.That(patch.Strip, Is.Not.Null);
        Assert.That(patch.Strip!.Value.EastM, Is.EqualTo(420).Within(1e-9));
        Assert.That(patch.Strip!.Value.NorthM, Is.EqualTo(120).Within(1e-9));
        Assert.That(patch.Revision, Does.Contain("saved:7"));
    }

    [Test]
    public void TurnedSavedBuildings_KeepFullRoofAndWallArea_AndRegionalRoadsDoNotBlowUpGroundOrBuildTime()
    {
        static ColonyPointView P(double x, double y) => new(x, y);
        var plots = new List<ColonyPlotView>
        {
            new("b1", "Built", "factory", null, "i1", "d1", P(120, 80), 80, 40, 0.72, P(120, 80), 70, 34),
            new("b2", "Built", "industry", null, "i2", "d2", P(-150, -90), 60, 30, 1.31, P(-150, -90), 54, 26),
            new("rw", "Reserved", "runway", "sp1", null, null, P(300, 0), 600, 45, 0.55, null, 0, 0),
            new("sp", "Built", "spaceport", "sp1", "i3", "d3", P(220, -100), 90, 50, 0.55, P(220, -100), 80, 44),
        };
        var roads = new List<ColonyWayView>
        {
            new("regional-0", "Regional", 10, new List<ColonyPointView> { P(-5800, 0), P(0, 0), P(5800, 0) }, new List<ColonyBridgeView>(), null, null),
            new("local-1", "Local", 8, new List<ColonyPointView> { P(0, 0), P(120, 80) }, new List<ColonyBridgeView>(), null, null),
        };
        var saved = new ColonySavedLayoutView(9, plots, roads, new List<ColonyWaterLineView>(), new List<ColonyOutlineView>());
        var view = ColonyGroundPatchTests.TwoLots() with { Saved = saved };
        var ground = ColonyGroundPatchTests.Slope();

        // Warm once, then time: must be well under 1 s and must not blow up GroundHalfM to 11 km from regional roads.
        var warm = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ground);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ground);
        sw.Stop();
        Assert.That(sw.ElapsedMilliseconds, Is.LessThan(500), $"saved patch took {sw.ElapsedMilliseconds} ms");
        Assert.That(patch.GroundHalfM, Is.LessThan(5000), "regional roads must not blow up GroundHalfM");
        Assert.That(patch.GroundHalfM, Is.GreaterThanOrEqualTo(patch.HalfLengthM), "ground covers all standing plots");

        // Every non-ground, non-way triangle (pads, runways, rotated buildings) must keep 100% of its mesh area in its skin pieces.
        int start = patch.GroundTriangles + patch.WayTriangles;
        double meshArea = 0, skinArea = 0;
        for (int t = start; t < patch.Mesh.TriangleCount; t++)
        {
            System.Numerics.Vector3 V(int k)
            {
                int i = 3 * patch.Mesh.Triangles[3 * t + k];
                return new(patch.Mesh.Points[i], patch.Mesh.Points[i + 1], patch.Mesh.Points[i + 2]);
            }
            var a = V(0); var b = V(1); var c = V(2);
            double triArea = 0.5 * System.Numerics.Vector3.Cross(b - a, c - a).Length();
            meshArea += triArea;
            double pieceArea = 0;
            foreach (var p in patch.Skin!.On(t))
                if (p.FeatureM == 0)
                    pieceArea += 0.5 * System.Numerics.Vector3.Cross(p.B.At - p.A.At, p.C.At - p.A.At).Length();
            skinArea += pieceArea;
            Assert.That(pieceArea, Is.EqualTo(triArea).Within(Math.Max(0.05, triArea * 0.02)),
                $"triangle {t} lost area to unrotated clipping (mesh {triArea:0.0}, skin {pieceArea:0.0})");
        }
        Assert.That(skinArea, Is.EqualTo(meshArea).Within(meshArea * 0.01));
    }
}

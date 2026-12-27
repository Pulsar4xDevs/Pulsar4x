using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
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
    static ColonyLayoutView TwoLots(bool padZone = true, int tanks = 2)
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
        return new ColonyLayoutView(80, 22, new List<ColonyLotView> { port, tank }, side);
    }

    static IEnumerable<(double X, double Y, double Z)> Points(Mesh3D mesh)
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
}

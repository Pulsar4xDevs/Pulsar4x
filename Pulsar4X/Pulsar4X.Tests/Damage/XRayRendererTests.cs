using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The Hit Replay viewer's 3D X-ray (a port of DamageSim3D's renderer to contract 1.5.0's replay records): the camera, the
/// painter's sort, which faces are drawn, module health at the playhead and the rays' growth. No ImGui and no GPU: the
/// renderer's <see cref="XRayRenderer.Build"/> is checked, not its draw list.
/// </summary>
[TestFixture]
public class XRayRendererTests
{
    /// <summary>
    /// A 10 × 4 × 4 m box hull (12 triangles, outward normals), one bulkhead triangle across the middle, one module box, and a
    /// shot: a shell ray from 0 to 1 ms, then the module down to 40% at 0.5 ms.
    /// </summary>
    static DamageReplay Replay()
    {
        var v = new List<Vec3d>();
        for (int k = 0; k < 8; k++)
            v.Add(new Vec3d((k & 1) == 0 ? -5 : 5, (k & 2) == 0 ? -2 : 2, (k & 4) == 0 ? -2 : 2));
        v.Add(new Vec3d(0, -2, -2));
        v.Add(new Vec3d(0, 2, -2));
        v.Add(new Vec3d(0, 0, 2));
        var plates = new List<ReplayPlate3D>();
        void quad(int a, int b, int c, int d, Vec3d n, string zone)
        {
            plates.Add(new ReplayPlate3D(a, b, c, n, zone, zone, false, 0, "steel", 10, 10, null, 0));
            plates.Add(new ReplayPlate3D(a, c, d, n, zone, zone, false, 0, "steel", 10, 10, null, zone == "Broadside" ? 1 : 0));
        }
        quad(0, 2, 6, 4, new Vec3d(-1, 0, 0), "Stern");
        quad(1, 5, 7, 3, new Vec3d(1, 0, 0), "Bow");
        quad(0, 4, 5, 1, new Vec3d(0, -1, 0), "Broadside");
        quad(2, 3, 7, 6, new Vec3d(0, 1, 0), "Broadside");
        quad(0, 1, 3, 2, new Vec3d(0, 0, -1), "Ventral");
        quad(4, 6, 7, 5, new Vec3d(0, 0, 1), "Dorsal");
        plates.Add(new ReplayPlate3D(8, 9, 10, new Vec3d(1, 0, 0), "bulkhead", "Broadside", true, 0, "steel", 5, 5, null, 0));
        var model = new ReplayModel3D(v, plates, new[] { new ReplayModule3D("s1", "Reactor", "Reactor", new Vec3d(-1, -1, -1), new Vec3d(1, 1, 1), 100) }, 10, 4, 4);
        var frames = new[]
        {
            new ReplayFrame(0, new Dictionary<string, float>(), new[] { new ReplayRay(new Vec3d(0, 10, 0), new Vec3d(0, -10, 0), 0) { Kind = "shell", StartS = 0, EndS = 0.001 } }),
            new ReplayFrame(0.0005, new Dictionary<string, float> { ["s1"] = 0.4f }),
        };
        var shot = new ReplayShot(0, 0, 0.001, "slug", "AP", "Penetration", null, 0, 0, 9, false,
            new[] { new ReplayShotEvent(0.0002, "Perforation", new Vec3d(0, 2, 0), "Broadside 1", 10, 10, 10, 50, true, 6000, 5900, null, null) }, 1);
        return new DamageReplay(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), frames, Array.Empty<ReplayTrack>())
        {
            Model = model,
            Shots = new[] { shot },
            Modules = new[] { new ReplayModuleStatus("s1", 100, 40, 100, false, false, false) },
        };
    }

    static XRayCamera Camera(DamageReplay replay, float yawDeg = 135, float pitchDeg = 25)
    {
        var cam = new XRayCamera();
        cam.Frame(replay.Model!);
        cam.SetView(yawDeg, pitchDeg);
        cam.Update(new Vector2(100, 50), new Vector2(800, 600));
        return cam;
    }

    [Test]
    public void AnOldEnginesReplay_HasNoneOfTheNewRecords()
    {
        var replay = new DamageReplay(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>());
        Assert.That(replay.Model, Is.Null);
        Assert.That(replay.Shots, Is.Null);
        Assert.That(replay.Modules, Is.Null);
        var ray = new ReplayRay(Vec3d.Zero, Vec3d.Fore, 1);
        Assert.That((ray.Kind, ray.StartS, ray.EndS), Is.EqualTo(((string?)null, (double?)null, (double?)null)));
        Assert.That(Replay() with { }, Is.Not.Null.And.Property(nameof(DamageReplay.Model)).Not.Null, "with keeps the init-only records");
    }

    [Test]
    public void TheCamera_PutsItsTargetMidScreen_AndRefusesPointsBehindIt()
    {
        var cam = Camera(Replay());
        Assert.That(cam.Project(cam.Target, out var mid, out float depth), Is.True);
        Assert.That(mid.X, Is.EqualTo(500).Within(1e-3));
        Assert.That(mid.Y, Is.EqualTo(350).Within(1e-3));
        Assert.That(depth, Is.EqualTo(cam.Distance).Within(1e-3));
        Assert.That(cam.Project(cam.Eye + (cam.Eye - cam.Target), out _, out _), Is.False);

        // Up on the screen is +Z (screen Y falls), and nearer points are less deep.
        cam.Project(cam.Target + Vector3.UnitZ, out var above, out _);
        Assert.That(above.Y, Is.LessThan(mid.Y));
        cam.Project(cam.Target + Vector3.Normalize(cam.Eye - cam.Target), out _, out float nearer);
        Assert.That(nearer, Is.LessThan(depth));
    }

    [Test]
    public void Triangles_AreSortedFarToNear_AndOnlyAModulesFrontFacesAreDrawn()
    {
        var replay = Replay();
        var renderer = new XRayRenderer();
        var options = new XRayOptions();
        renderer.Build(Camera(replay), replay, 1, options);

        var depths = renderer.Triangles.Select(t => t.Depth).ToList();
        Assert.That(depths, Is.Ordered.Descending);
        // Every hull plate and the bulkhead, plus three faces (two triangles each) of the module: seen from a corner, at most
        // three faces of a box face the camera.
        Assert.That(renderer.Triangles.Count, Is.EqualTo(13 + 6));

        options.ShowBulkheads = false;
        renderer.Build(Camera(replay), replay, 1, options);
        Assert.That(renderer.Triangles.Count, Is.EqualTo(12 + 6));

        // Straight down the X axis only one face of the module is turned to the camera.
        renderer.Build(Camera(replay, 0, 0), replay, 1, options);
        Assert.That(renderer.Triangles.Count, Is.EqualTo(12 + 2));
    }

    [Test]
    public void APlacedModule_IsDrawnAsItsSolids_WithOutwardNormals()
    {
        // Sides of 2 triangles each and two end fans round a hub: a box column has 4 sides, a cylinder 16.
        foreach (var (form, count) in new[] { (SolidForm.Column, 16), (SolidForm.Cylinder, 4 * SolidMeshes.RingSegments) })
        {
            var solid = new ReplaySolid3D(new ZoneSolid3D(form, new Vec3d(1, 0, 0), new Vec3d(1, 0, 0), 2, 1, 1, 1), 0, 1, "steel", false);
            var tris = new List<SolidMeshes.SolidTri>();
            SolidMeshes.Tessellate(solid, 0, tris, new List<(Vector3, Vector3)>());
            Assert.That(tris.Count, Is.EqualTo(count), form.ToString());
            Assert.That(tris.All(t => Vector3.Dot(t.Normal, (t.A + t.B + t.C) / 3 - new Vector3(1, 0, 0)) > 0), form.ToString());
        }

        // The module's box is not drawn once it has solids: a thin cylinder seen down X shows its one end fan.
        var replay = Replay();
        var cylinder = new ReplaySolid3D(new ZoneSolid3D(SolidForm.Cylinder, Vec3d.Zero, new Vec3d(1, 0, 0), 2, 1, 1, 1), 0, 1, "steel", false);
        var model = replay.Model! with { Modules = new[] { replay.Model!.Modules[0] with { Solids = new[] { cylinder } } } };
        replay = replay with { Model = model };
        var renderer = new XRayRenderer();
        renderer.Build(Camera(replay, 0, 0), replay, 1, new XRayOptions { ShowBulkheads = false });
        Assert.That(renderer.Triangles.Count, Is.EqualTo(12 + SolidMeshes.RingSegments));
    }

    [Test]
    public void TheHullsFeatureEdges_AreTheBoxEdges_NotTheFaceDiagonals()
    {
        var replay = Replay();
        Assert.That(new XRayRenderer().FeatureEdges(replay.Model!).Count, Is.EqualTo(12));
    }

    [Test]
    public void ModuleHealth_FollowsTheFrames_FromItsHpBeforeTheBatch()
    {
        var replay = Replay() with { Modules = new[] { new ReplayModuleStatus("s1", 80, 40, 100, false, false, false) } };
        Assert.That(XRayRenderer.ModuleStateAt(replay, -1, 0.001)["s1"], Is.EqualTo((0.8f, 0f)));
        Assert.That(XRayRenderer.ModuleStateAt(replay, 0.0004, 0.001)["s1"].Health, Is.EqualTo(0.8f));
        var hit = XRayRenderer.ModuleStateAt(replay, 0.0005, 0.001)["s1"];
        Assert.That(hit.Health, Is.EqualTo(0.4f));
        Assert.That(hit.Flash, Is.EqualTo(1f), "just hit: full flash");
        Assert.That(XRayRenderer.ModuleStateAt(replay, 0.002, 0.001)["s1"], Is.EqualTo((0.4f, 0f)), "the flash fades");
        Assert.That(XRayRenderer.EndTime(replay), Is.EqualTo(0.001).Within(1e-12));
    }

    [Test]
    public void ModuleHealth_FromTheLastFrameOn_IsWhereTheBatchLeftIt()
    {
        // The engine reports the module destroyed (HpAfter 0), but its last frame still has it at 0.4.
        var replay = Replay() with { Modules = new[] { new ReplayModuleStatus("s1", 100, 0, 100, true, false, false) } };
        Assert.That(XRayRenderer.ModuleStateAt(replay, 0.0004, 0)["s1"].Health, Is.EqualTo(1f), "before the last frame: the frames");
        Assert.That(XRayRenderer.ModuleStateAt(replay, 0.0005, 0)["s1"].Health, Is.EqualTo(0f), "at the last frame: the batch's end");
        Assert.That(XRayRenderer.ModuleStateAt(replay, 0.002, 0)["s1"].Health, Is.EqualTo(0f));
    }

    [Test]
    public void ARay_GrowsFromItsStart_ToItsEnd_AndEventsShowOnceTheyHappen()
    {
        var replay = Replay();
        var renderer = new XRayRenderer();
        var options = new XRayOptions { ShowHullWire = false };
        var cam = Camera(replay);
        var (shell, _) = XRayRenderer.RayStyle("shell");
        List<XRayRenderer.DrawPrim> shells() => renderer.Prims.Where(p => p.Kind == XRayRenderer.PrimKind.Line && p.Col == shell).ToList();

        renderer.Build(cam, replay, -1, options);
        Assert.That(shells(), Is.Empty, "before the shot");
        Assert.That(renderer.Prims.Any(p => p.Kind == XRayRenderer.PrimKind.Text), Is.False);

        renderer.Build(cam, replay, 0.0005, options);
        cam.Project(new Vector3(0, 10, 0), out var from, out _);
        cam.Project(Vector3.Zero, out var half, out _);
        var line = shells().Single();
        Assert.That(Vector2.Distance(line.A, from), Is.LessThan(1e-3));
        Assert.That(Vector2.Distance(line.B, half), Is.LessThan(1e-2), "halfway at half its time");
        Assert.That(renderer.Prims.Where(p => p.Kind == XRayRenderer.PrimKind.Text).Select(p => p.Text), Does.Contain("PEN 10mm @10°"));

        renderer.Build(cam, replay, 1, options);
        cam.Project(new Vector3(0, -10, 0), out var to, out _);
        Assert.That(Vector2.Distance(shells().Single().B, to), Is.LessThan(1e-3));

        // Seen from inside its path: the part that is ahead of the camera is still drawn.
        cam.Distance = 4;
        cam.SetView(90, 0);
        cam.Update(new Vector2(100, 50), new Vector2(800, 600));
        Assert.That(cam.Project(new Vector3(0, 10, 0), out _, out _), Is.False);
        renderer.Build(cam, replay, 1, options);
        Assert.That(shells(), Has.Count.EqualTo(1));
    }

    [Test]
    public void AStandingCamera_HasXUp_AndZAhead_AndKeepsLeftLeft()
    {
        var cam = new XRayCamera { Standing = true, Distance = 10 };
        cam.SetView(0, 0);
        cam.Update(Vector2.Zero, new Vector2(800, 600));
        Assert.That(Vector3.Distance(cam.Eye, new Vector3(0, 0, 10)), Is.LessThan(1e-4), "it looks him in the face");
        cam.Project(Vector3.Zero, out var middle, out _);
        cam.Project(Vector3.UnitX, out var head, out _);
        cam.Project(Vector3.UnitY, out var left, out _);
        Assert.That(head.Y, Is.LessThan(middle.Y - 10));
        Assert.That(left.X, Is.GreaterThan(middle.X + 10), "his left is on the right of the picture");
        // The same as a vehicle seen from ahead.
        var vehicle = new XRayCamera { Distance = 10 };
        vehicle.SetView(0, 0);
        vehicle.Update(Vector2.Zero, new Vector2(800, 600));
        vehicle.Project(Vector3.UnitY, out var side, out _);
        Assert.That(Vector2.Distance(side, left), Is.LessThan(1e-3));
        // Dragging the picture up moves the point it looks at down him.
        cam.Pan(0, -50);
        Assert.That((cam.Target.X < -0.1f, cam.Target.Y, cam.Target.Z), Is.EqualTo((true, 0f, 0f)));
    }

    [Test]
    public void ACutaway_DrawsOnlyTheHullBehindThePlane_AndTheCutPlatesAsThickAsTheyAre()
    {
        var replay = Replay();
        var red = new Vector3(1, 0, 0);
        var options = new XRayOptions { ShowBulkheads = false, ShowHullWire = false, Cut = new Plane(Vector3.UnitY, 0), PlateColour = _ => Vector3.UnitZ, SectionColour = _ => red };
        var cam = Camera(replay, 90, 0);
        var renderer = new XRayRenderer();
        renderer.Build(cam, replay, -1, options);
        uint strip = XRayRenderer.Rgba(1, 0, 0, 1);
        var sections = renderer.Triangles.Where(t => t.Col == strip).ToList();
        Assert.That(sections, Has.Count.EqualTo(4 * 2 * 2), "four sides cut, each of two plates, each strip of two triangles");
        // Nothing of the hull is nearer than the plane, so the side at +Y is gone.
        var hull = renderer.Triangles.Where(t => t.Col >> 24 == 255).ToList();
        cam.Project(Vector3.Zero, out _, out float plane);
        Assert.That(hull.Min(t => MathF.Min(t.DA, MathF.Min(t.DB, t.DC))), Is.GreaterThan(plane - 1e-3f));
        // The plates are 10 mm thick, but in a hull 10 m long no strip is under a six-hundredth of that, 17 mm.
        float Width(XRayRenderer.DrawTri t) => new[] { t.A.X, t.B.X, t.C.X }.Max() - new[] { t.A.X, t.B.X, t.C.X }.Min();
        cam.Project(new Vector3(0, 0, 0), out var from, out _);
        cam.Project(new Vector3(10f / 600, 0, 0), out var to, out _);
        Assert.That(sections.Min(Width), Is.EqualTo(MathF.Abs(to.X - from.X)).Within(0.02f));
    }
}

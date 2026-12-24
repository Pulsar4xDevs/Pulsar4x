using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Zoom-to-this against every entity in the default Sol blueprint, plus a
/// viewport-clipped "draw pass" of every orbit and body disc at that zoom.
/// This is the path that froze the client on Sinope (list click, then the
/// entity-card Zoom-to-this icon, which calls the same <see cref="MapZoomTo.ZoomAndPin"/>
/// as the context menu).
/// </summary>
[TestFixture]
public class MapZoomToSolSweepTests
{
    const float ViewportShortSide = 720f;
    const double ViewW = 1280;
    const double ViewH = 720;
    const int OrbitSegments = 180;
    /// <summary>Whole-system sweep should be cheap CPU; a hang would blow this.</summary>
    static readonly TimeSpan SweepBudget = TimeSpan.FromSeconds(10);
    static readonly TimeSpan PerEntityBudget = TimeSpan.FromSeconds(1);

    [Test]
    public void EverySolEntity_ZoomToThisFitAndDrawPass_StaysWithinBudget()
    {
        var store = new ModDataStore();
        var loader = new ModLoader();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false, MasterSeed = 12345678 }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var snapshot = new GameProjector(game).ProjectSystem(sol, Game.NeutralFactionId);
        Assert.That(snapshot.Entities, Is.Not.Empty);

        float neighbourhoodZoom = MapZoomTo.ZoomLevelForWorldRadiusM(MapZoomTo.LocalNeighborhoodRadiusM, ViewportShortSide)!.Value;
        var entities = snapshot.Entities;
        // Warm the zoom/clip path so JIT is not charged to the first body (the star).
        var first = entities[0];
        SimulateDrawPass(first, entities, MapZoomTo.ZoomLevelForWorldRadiusM(MapZoomTo.FitRadiusMetres(first, entities), ViewportShortSide)!.Value);

        int sinopeSeen = 0;
        var total = Stopwatch.StartNew();

        foreach (var target in entities)
        {
            var one = Stopwatch.StartNew();
            double fit = MapZoomTo.FitRadiusMetres(target, entities);
            Assert.That(MapZoomTo.IsFinitePositive(fit), Is.True, Name(target));
            float? zoom = MapZoomTo.ZoomLevelForWorldRadiusM(fit, ViewportShortSide);
            Assert.That(zoom, Is.Not.Null, Name(target));
            Assert.That(zoom!.Value, Is.GreaterThan((float)Camera.MinZoomLevel).Or.EqualTo((float)Camera.MinZoomLevel));
            Assert.That(zoom.Value, Is.LessThanOrEqualTo((float)Camera.MaxZoomLevel), Name(target));
            // Stars (and a body whose child system is wider than 1.5M km) zoom out
            // further; nothing Zoom-to-this's tighter than the local neighbourhood.
            Assert.That(zoom.Value, Is.LessThanOrEqualTo(neighbourhoodZoom + 1f), Name(target) + " zoom " + zoom);

            SimulateDrawPass(target, entities, zoom.Value);
            Assert.That(one.Elapsed, Is.LessThan(PerEntityBudget), Name(target) + " " + one.Elapsed);

            if (Name(target) == "Sinope")
            {
                sinopeSeen++;
                Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
            }
        }

        total.Stop();
        Assert.That(sinopeSeen, Is.EqualTo(1), "default Sol should contain Sinope");
        Assert.That(total.Elapsed, Is.LessThan(SweepBudget), "Sol zoom+draw sweep " + total.Elapsed);
        TestContext.WriteLine("Swept {0} Sol entities in {1} ms", entities.Count, total.ElapsedMilliseconds);
    }

    static void SimulateDrawPass(EntitySnapshot cameraTarget, IReadOnlyCollection<EntitySnapshot> system, float zoom)
    {
        var cam = cameraTarget.GetView<PositionView>()?.AbsolutePosition ?? default;
        var byId = system.ToDictionary(e => e.Id);

        foreach (var entity in system)
        {
            var pos = entity.GetView<PositionView>();
            if (pos != null && entity.GetView<MassVolumeView>() is { } mass && MapZoomTo.IsFinitePositive(mass.RadiusMetres))
            {
                var (cx, cy) = WorldToScreen(pos.AbsolutePosition, cam, zoom);
                double radiusPx = Distance.MToAU(mass.RadiusMetres) * zoom;
                Assert.That(double.IsFinite(cx) && double.IsFinite(cy) && double.IsFinite(radiusPx), Is.True, Name(entity));
                if (DiscTouchesViewport(cx, cy, radiusPx, ViewW, ViewH))
                {
                    int y0 = (int)Math.Max(0, Math.Ceiling(cy - radiusPx));
                    int y1 = (int)Math.Min(ViewH, Math.Floor(cy + radiusPx));
                    int rows = y1 >= y0 ? y1 - y0 + 1 : 0;
                    // SysBodyIcon walks only on-screen rows; a hang would be walking millions.
                    Assert.That(rows, Is.LessThanOrEqualTo((int)ViewH + 2), Name(entity));
                }
            }

            var orbit = entity.GetView<OrbitView>();
            if (orbit == null)
                continue;
            double apo = MapZoomTo.ApoapsisM(orbit);
            if (!MapZoomTo.IsFinitePositive(apo))
                continue;

            double peri = orbit.SemiMajorAxisM > 0 && orbit.Eccentricity < 1
                ? orbit.SemiMajorAxisM * Math.Max(0, 1.0 - orbit.Eccentricity)
                : 0;
            Vector3 focusWorld = default;
            if (orbit.ParentId is int pid && byId.TryGetValue(pid, out var parent)
                && parent.GetView<PositionView>() is { } parentPos)
                focusWorld = new Vector3(parentPos.AbsolutePosition.X, parentPos.AbsolutePosition.Y, parentPos.AbsolutePosition.Z);

            var (fx, fy) = WorldToScreen(new Vec3(focusWorld.X, focusWorld.Y, focusWorld.Z), cam, zoom);
            double pxPerM = zoom / Distance.AuToMt(1);
            double outer = apo * pxPerM;
            double inner = peri * pxPerM;
            if (!RingTouchesRect(fx, fy, inner, outer, ViewW, ViewH))
                continue;

            // Same segment count as a default elliptical orbit icon. Clip each chord
            // the way PolylineBatch does, and refuse any "visible" leftover that still
            // has an endpoint far outside the window (the SDL freeze).
            var prev = OrbitPoint(fx, fy, outer, 0);
            for (int i = 1; i <= OrbitSegments; i++)
            {
                var next = OrbitPoint(fx, fy, outer, 2 * Math.PI * i / OrbitSegments);
                double x1 = prev.x, y1 = prev.y, x2 = next.x, y2 = next.y;
                if (DrawPrimitive.TryClipLine(ref x1, ref y1, ref x2, ref y2, ViewW, ViewH))
                {
                    const double margin = 1.5;
                    Assert.That(x1, Is.InRange(-margin, ViewW + margin), Name(entity));
                    Assert.That(x2, Is.InRange(-margin, ViewW + margin), Name(entity));
                    Assert.That(y1, Is.InRange(-margin, ViewH + margin), Name(entity));
                    Assert.That(y2, Is.InRange(-margin, ViewH + margin), Name(entity));
                }
                prev = next;
            }
        }
    }

    static (double x, double y) WorldToScreen(Vec3 world, Vec3 cam, float zoom)
    {
        double x = Distance.MToAU(world.X - cam.X) * zoom + ViewW * 0.5;
        double y = -(Distance.MToAU(world.Y - cam.Y) * zoom - ViewH * 0.5);
        return (x, y);
    }

    static (double x, double y) OrbitPoint(double fx, double fy, double radius, double angle)
        => (fx + radius * Math.Cos(angle), fy + radius * Math.Sin(angle));

    static bool DiscTouchesViewport(double cx, double cy, double radius, double w, double h)
    {
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius < 0)
            return false;
        return cx + radius >= 0 && cy + radius >= 0 && cx - radius <= w && cy - radius <= h;
    }

    // Mirrors OrbitEllipseIcon.RingTouchesRect (annulus vs viewport).
    static bool RingTouchesRect(double cx, double cy, double inner, double outer, double w, double h)
    {
        const double margin = 2;
        double left = -margin, top = -margin, right = w + margin, bottom = h + margin;
        double nx = Math.Clamp(cx, left, right) - cx;
        double ny = Math.Clamp(cy, top, bottom) - cy;
        double nearest = Math.Sqrt(nx * nx + ny * ny);
        if (nearest > outer)
            return false;
        double fx = Math.Max(Math.Abs(left - cx), Math.Abs(right - cx));
        double fy = Math.Max(Math.Abs(top - cy), Math.Abs(bottom - cy));
        double farthest = Math.Sqrt(fx * fx + fy * fy);
        return farthest >= inner;
    }

    static string Name(EntitySnapshot entity)
        => entity.GetView<NameView>()?.Name ?? ("#" + entity.Id + " " + entity.Kind);
}

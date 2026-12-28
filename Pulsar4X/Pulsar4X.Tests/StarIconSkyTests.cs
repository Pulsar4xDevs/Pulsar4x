using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-414: a star past the distance at which the map leaves planets and ships out is still drawn, in the sky behind them
/// (<see cref="StarIcon.InSky"/>, <see cref="Camera.InSky"/>), from a ship, a colony's pad or a followed ferry.
/// </summary>
[TestFixture]
public class StarIconSkyTests
{
    const double Au = UniversalConstants.Units.MetersPerAu, SunR = 6.957e8, EarthR = 6.371e6;
    const int W = 1280, H = 720;

    // A planet 1 AU from the star at the origin, and what the camera is on beside it.
    static readonly Vector3 PlanetAt = new(0, -Au, 0);

    static StarIcon Sun() => new(new StarView("G", 2, "G2", "V", 5500, 1, 4.6e9, 0.9, 1.4) { SpectralTypeIndex = 4 },
        new MassVolumeView(1.99e30, SunR, 1.4), new StaticPosition(Vector3.Zero));

    static Camera Close(Vector3 at)
    {
        var camera = new Camera(() => new Vector2(W, H));
        camera.PinToPositionForTest(1, new StaticPosition(at));
        camera.RenderZoom = 1;
        camera.SetZoomLevel((float)(4 * Au));
        camera.SnapView();
        return camera;
    }

    static Camera From(string what)
    {
        var camera = Close(PlanetAt + new Vector3(EarthR + 4e5, 0, 0));
        if (what == "colony")
            camera.PinnedOnSurface = true;
        if (what == "ferry")
        {
            camera.LookAt(PlanetAt + new Vector3(EarthR, 0, 0), PlanetAt, EarthR);
            for (int i = 0; i < 240; i++)
                camera.SteerOverGround(1.0 / 60);
        }
        return camera;
    }

    static bool InWindow(Vector2 p) => p.X >= 0 && p.Y >= 0 && p.X <= W && p.Y <= H;

    [Test]
    public void PastTheRenderDistance_TheStarIsInTheWindowOnlyWhenItIsInTheView([Values("ship", "colony", "ferry")] string what,
        [Values(0.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0)] double turn)
    {
        var camera = From(what);
        camera.Ease(camera.UserOrbit.Azimuth + turn, camera.UserOrbit.Tilt, 1e3);
        double keep = MapDistanceCull.KeepRadius_m(camera.ZoomLevel, H, 0);
        Assert.That(MapDistanceCull.IsCulled((camera.CameraWorldPosition - Vector3.Zero).Length(), camera.DepthTiltRad, keep), Is.True,
            "a planet that far is left out");
        var sun = Sun();
        sun.InSky = true;
        sun.OnFrameUpdate(camera.GetZoomMatrix(), camera);
        var at = sun.Place(camera).Centre;
        if (camera.InSkyInFront(Vector3.Zero) && InView(at, sun.ShownRadiusPx * (1 + StarIcon.GlowRadii)))
        {
            Assert.That(InWindow(at), Is.True, "in the view, the star is in the window");
            // Its true angular size: a radius of 4.65 thousandths of a radian, 2.9 px at this view.
            Assert.That(sun.TrueRadiusPx, Is.EqualTo(2.9).Within(0.1));
        }
        else
        {
            // Outside the view or behind the viewer it is not held at the window's edge: it is off the window, glow and all.
            double reach = sun.ShownRadiusPx * (1 + StarIcon.GlowRadii);
            Assert.That(at.X + reach < 0 || at.Y + reach < 0 || at.X - reach > W || at.Y - reach > H || !camera.InSkyInFront(Vector3.Zero), Is.True,
                "outside the view, the star is not in the window");
        }
    }

    static bool InView(Vector2 p, double reach) => p.X + reach >= 0 && p.Y + reach >= 0 && p.X - reach <= W && p.Y - reach <= H;

    // In front of the viewer and inside the view, it stands in its true direction, where the ordinary perspective puts it.
    [Test]
    public void InTheView_TheStarStandsInItsTrueDirection()
    {
        // The view tipped nearly level, looking along +Y: from the planet toward the star.
        var camera = Close(PlanetAt);
        camera.Ease(0.1, 80 * Math.PI / 180 - Camera.MaxTiltDegrees * Math.PI / 180, 1e3);
        var (sky, scale) = camera.InSky(Vector3.Zero);
        var (plain, plainScale) = camera.SphereOnScreen(Vector3.Zero);
        Assert.That((sky - plain).Length(), Is.LessThan(0.01));
        // By its distance, where the perspective goes by its depth: a little less off the middle.
        Assert.That(scale, Is.EqualTo(plainScale).Within(0.05 * plainScale));
        // Turned away until it leaves the window it keeps going out of the window on its side: it is not held at the edge.
        bool left = false, behind = false;
        for (int i = 0; i < 400; i++)
        {
            camera.Ease(0.1 + i * 0.005, camera.UserOrbit.Tilt, 1e3);
            var (at, _) = camera.InSky(Vector3.Zero);
            if (!camera.InSkyInFront(Vector3.Zero))
            {
                behind = true;
                Assert.That(InWindow(at), Is.False, $"behind the viewer at {i}, it is off the window");
                continue;
            }
            var (truth, _) = camera.SphereOnScreen(Vector3.Zero);
            Assert.That((at - truth).Length(), Is.LessThan(0.05 * Math.Max(1, (truth - new Vector2(W / 2.0, H / 2.0)).Length()) + 0.01),
                $"in front, its true perspective place at {i}");
            if (!InWindow(at))
                left = true;
        }
        Assert.That(left, Is.True, "turned away, it left the window");
        Assert.That(behind, Is.True, "turned far enough, it went behind the viewer");
    }

    // Behind the viewer, a star in the sky is not drawn at all, wherever the old edge clamp would have put it.
    [Test]
    public void BehindTheViewer_TheStarInTheSkyIsNotDrawn([Values("ship", "colony", "ferry")] string what)
    {
        var surface = SDL.CreateSurface(W, H, SDL.PixelFormat.ARGB8888);
        var renderer = SDL.CreateSoftwareRenderer(surface);
        Assume.That(renderer, Is.Not.EqualTo(IntPtr.Zero), "no software renderer: " + SDL.GetError());
        try
        {
            int drawnBehind = 0, checkedBehind = 0, drawnInFront = 0;
            for (int t = 0; t < 7; t++)
            for (int i = 0; i < 24; i++)
            {
                var camera = From(what);
                camera.Ease(camera.UserOrbit.Azimuth + i * Math.PI / 12, camera.UserOrbit.Tilt + (t - 3) * 0.25, 1e3);
                SDL.SetRenderDrawColor(renderer, 0, 0, 0, 255);
                SDL.RenderClear(renderer);
                var sun = Sun();
                sun.InSky = true;
                sun.OnFrameUpdate(camera.GetZoomMatrix(), camera);
                sun.Draw(renderer, camera);
                SDL.RenderPresent(renderer);
                int lit = 0;
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                        if (SDL.ReadSurfacePixel(surface, x, y, out byte r, out byte g, out byte b, out _) && r + g + b > 60)
                            lit++;
                if (!camera.InSkyInFront(Vector3.Zero))
                {
                    checkedBehind++;
                    if (lit > 0) drawnBehind++;
                }
                else if (lit > 0)
                    drawnInFront++;
            }
            Assert.That(checkedBehind, Is.GreaterThan(0), "some turns put the star behind the viewer");
            Assert.That(drawnBehind, Is.EqualTo(0), "behind the viewer it is never drawn");
            Assert.That(drawnInFront, Is.GreaterThan(0), "in front and in the view it is still drawn");
        }
        finally
        {
            SDL.DestroyRenderer(renderer);
            SDL.DestroySurface(surface);
        }
    }

    // Zoomed out it is the star itself, a round body in its glow, not a sign with spikes.
    [Test]
    public void ZoomedOut_TheStarIsARoundBody()
    {
        var surface = SDL.CreateSurface(W, H, SDL.PixelFormat.ARGB8888);
        var renderer = SDL.CreateSoftwareRenderer(surface);
        Assume.That(renderer, Is.Not.EqualTo(IntPtr.Zero), "no software renderer: " + SDL.GetError());
        try
        {
            var camera = new Camera(() => new Vector2(W, H));
            camera.SetZoomLevel(200);
            var sun = Sun();
            sun.OnFrameUpdate(camera.GetZoomMatrix(), camera);
            Assert.That(sun.TrueRadiusPx, Is.LessThan(1), "its true size would not show");
            Assert.That(sun.Shapes, Is.Empty);
            SDL.SetRenderDrawColor(renderer, 0, 0, 0, 255);
            SDL.RenderClear(renderer);
            sun.Draw(renderer, camera);
            SDL.RenderPresent(renderer);
            double r = sun.ShownRadiusPx;
            Assert.That(r, Is.GreaterThan(2));
            for (int i = 0; i < 16; i++)
            {
                double a = 2 * Math.PI * i / 16;
                Assert.That(Light(0.7 * r, a), Is.GreaterThan(300), $"filled at {i}");
                Assert.That(Light(3 * r, a), Is.LessThan(30), $"nothing beyond the glow at {i}");
            }

            int Light(double off, double a)
            {
                SDL.ReadSurfacePixel(surface, (int)(W / 2 + off * Math.Cos(a)), (int)(H / 2 + off * Math.Sin(a)), out byte red, out byte g, out byte b, out _);
                return red + g + b;
            }
        }
        finally
        {
            SDL.DestroyRenderer(renderer);
            SDL.DestroySurface(surface);
        }
    }

    // Drawn for real, off screen: light where the star stands, close up on a colony, where the plain place is billions of pixels off,
    // while the star is in the view (outside it, it is not drawn: it is no longer held at the window's edge).
    [Test]
    public void OnAColony_TheStarIsDrawn_WhereBeforeNothingWas()
    {
        var surface = SDL.CreateSurface(W, H, SDL.PixelFormat.ARGB8888);
        var renderer = SDL.CreateSoftwareRenderer(surface);
        Assume.That(renderer, Is.Not.EqualTo(IntPtr.Zero), "no software renderer: " + SDL.GetError());
        try
        {
            var camera = From("colony");
            // Turned toward the star until it is in the view (the colony's default view looks past it, above the window).
            for (int i = 0; i < 200; i++)
            {
                var probe = Sun();
                probe.InSky = true;
                probe.OnFrameUpdate(camera.GetZoomMatrix(), camera);
                if (camera.InSkyInFront(Vector3.Zero) && InWindow(probe.Place(camera).Centre))
                    break;
                camera.Ease(camera.UserOrbit.Azimuth, camera.UserOrbit.Tilt + 0.02, 1e3);
            }
            int Lit(bool inSky)
            {
                SDL.SetRenderDrawColor(renderer, 0, 0, 0, 255);
                SDL.RenderClear(renderer);
                var sun = Sun();
                sun.InSky = inSky;
                sun.OnFrameUpdate(camera.GetZoomMatrix(), camera);
                sun.Draw(renderer, camera);
                SDL.RenderPresent(renderer);
                int lit = 0;
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                        if (SDL.ReadSurfacePixel(surface, x, y, out byte r, out byte g, out byte b, out _) && r + g + b > 60)
                            lit++;
                return lit;
            }
            Assert.That(Lit(false), Is.EqualTo(0), "its plain place is far off the window");
            Assert.That(Lit(true), Is.GreaterThan(30), "in the sky it shows");
        }
        finally
        {
            SDL.DestroyRenderer(renderer);
            SDL.DestroySurface(surface);
        }
    }
}

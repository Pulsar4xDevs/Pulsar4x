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
    public void PastTheRenderDistance_TheStarIsStillInTheWindow([Values("ship", "colony", "ferry")] string what,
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
        Assert.That(InWindow(sun.Place(camera).Centre), Is.True, "the star is in the window");
        // Its true angular size: a radius of 4.65 thousandths of a radian, 2.9 px at this view.
        Assert.That(sun.TrueRadiusPx, Is.EqualTo(2.9).Within(0.1));
    }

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
        // Turned away until it leaves the window it is held at the edge, on its side, with no jump.
        var last = sky;
        for (int i = 0; i < 400; i++)
        {
            camera.Ease(0.1 + i * 0.005, camera.UserOrbit.Tilt, 1e3);
            var (at, _) = camera.InSky(Vector3.Zero);
            Assert.That((at - last).Length(), Is.LessThan(12), $"no jump at {i}");
            Assert.That(InWindow(at), Is.True);
            last = at;
        }
        Assert.That(last.X, Is.EqualTo(Camera.SkyMarginPx).Within(1e-6).Or.EqualTo(W - Camera.SkyMarginPx).Within(1e-6));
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

    // Drawn for real, off screen: light where the star stands, close up on a colony, where the plain place is billions of pixels off.
    [Test]
    public void OnAColony_TheStarIsDrawn_WhereBeforeNothingWas()
    {
        var surface = SDL.CreateSurface(W, H, SDL.PixelFormat.ARGB8888);
        var renderer = SDL.CreateSoftwareRenderer(surface);
        Assume.That(renderer, Is.Not.EqualTo(IntPtr.Zero), "no software renderer: " + SDL.GetError());
        try
        {
            var camera = From("colony");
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

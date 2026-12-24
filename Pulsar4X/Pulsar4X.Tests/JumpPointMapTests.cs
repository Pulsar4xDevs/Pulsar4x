using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>Jump points on the system map: which look, when it turns 3D, its label, its clock and where it can be clicked.</summary>
[TestFixture]
public class JumpPointMapTests
{
    const int Width = 900, Height = 700;

    static EntitySnapshot JumpPoint(bool stabilized) => new()
    {
        Id = 7, Kind = BodyKind.Unknown,
        Views = new IComponentView[]
        {
            new NameView("Jump Point"), new JumpPointView { IsStabilized = stabilized },
            new PositionView(new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1),
        },
    };

    static Camera CameraAt(double riftPx, double x = 0)
    {
        var camera = new Camera(() => new Vector2(Width, Height));
        camera.CenterOnPosition(x, 0, 0);
        camera.SetZoomLevel((float)(riftPx * Distance.AuToMt(1) / MapLod.JumpPointRadiusM));
        return camera;
    }

    static JumpPointIcon Icon(bool stabilized, Camera camera, double seconds = 0)
    {
        var icon = new JumpPointIcon(JumpPoint(stabilized), "sys", new SmPreviewPosition(new Vector3(), new Vector3()), () => seconds);
        icon.OnFrameUpdate(camera.GetZoomMatrix(), camera);
        return icon;
    }

    [Test]
    public void OnlyAStabilizedOneHasAGate()
    {
        Assert.That(new JumpPointView().IsStabilized, Is.False);
        Assert.That(JumpPointLook.For(false).Gate, Is.False);
        Assert.That(JumpPointLook.For(true).Gate, Is.True);
        Assert.That(JumpPointLook.For(true).Outer, Is.Not.EqualTo(JumpPointLook.For(false).Outer));
        Assert.That(JumpPointLook.Reach(true), Is.GreaterThan(JumpPointLook.Reach(false)));
        Assert.That(Icon(true, CameraAt(1)).IsStabilized, Is.True);
        Assert.That(Icon(false, CameraAt(1)).IsStabilized, Is.False);
    }

    [Test]
    public void AJumpPointWithAPlaceIsOnTheMap_AnAnomalyIsNotOne()
    {
        Assert.That(SystemMapIcons.IsJumpPoint(JumpPoint(false)), Is.True);
        var anomaly = new EntitySnapshot { Views = new IComponentView[] { new GravSurveyView(false), new PositionView(default, default, 1) } };
        Assert.That(SystemMapIcons.IsJumpPoint(anomaly), Is.False);
        Assert.That(SystemMapIcons.IsJumpPoint(new EntitySnapshot { Views = new IComponentView[] { new JumpPointView() } }), Is.False);
    }

    [Test]
    public void ItsLabelShowsAtEveryZoom()
    {
        var type = UserOrbitSettings.FromBodyKind(JumpPoint(false).Kind);
        Assert.That(SystemMapRendering._minZoomForLabel[type], Is.EqualTo(0));
    }

    [Test]
    public void TheRiftFadesInOverTheIcon()
    {
        Assert.That(MapLod.JumpPointBlend(MapLod.JumpPointModelMinPx), Is.EqualTo(0));
        Assert.That(MapLod.JumpPointBlend(1.125 * MapLod.JumpPointModelMinPx), Is.EqualTo(0.5).Within(1e-9));
        Assert.That(MapLod.JumpPointBlend(1.25 * MapLod.JumpPointModelMinPx), Is.EqualTo(1));
        // The icon has grown to the rift's size before the fade starts, so nothing jumps.
        Assert.That(JumpPointLook.IconRadius(0.01), Is.EqualTo(JumpPointLook.IconMinPx));
        Assert.That(JumpPointLook.IconRadius(MapLod.JumpPointModelMinPx), Is.EqualTo(MapLod.JumpPointModelMinPx));
        Assert.That(Icon(false, CameraAt(5)).Blend3D, Is.EqualTo(0));
        Assert.That(Icon(false, CameraAt(100)).Blend3D, Is.EqualTo(1));
    }

    [Test]
    public void ItsRenderZoomIsWhereTheFadeStarts()
    {
        double zoom = MapLod.RenderZoom(JumpPoint(true));
        Assert.That(Distance.MToAU(MapLod.JumpPointRadiusM) * zoom, Is.EqualTo(MapLod.JumpPointModelMinPx).Within(1e-3));
        Assert.That(zoom, Is.InRange(Camera.MinZoomLevel, Camera.MaxZoomLevel));
    }

    [Test]
    public void LightIsBentOnlyBehindTheThroat()
    {
        Assert.That(JumpPointLook.Lensed(0.4, -0.5), Is.EqualTo(0.4).Within(1e-9));
        Assert.That(JumpPointLook.Lensed(0.4, 0), Is.EqualTo(0.4).Within(1e-9));
        Assert.That(JumpPointLook.Lensed(0.1, 0.5), Is.GreaterThan(0.2));
        Assert.That(JumpPointLook.Lensed(2, 0.5) - 2, Is.LessThan(JumpPointLook.Lensed(0.4, 0.5) - 0.4));
    }

    [Test]
    public void TheClockRunsWithTheGameAndNeverFasterThanRealTime()
    {
        var clock = new JumpPointClock();
        var t = new DateTime(2100, 1, 1);
        double start = clock.Seconds(t, 0);
        // An hour of game time in 20 ms.
        Assert.That(clock.Seconds(t.AddHours(1), 0.02) - start, Is.EqualTo(0.02).Within(1e-9));
        // Asked again in the same frame, and paused for a minute.
        Assert.That(clock.Seconds(t.AddHours(1), 60) - start, Is.EqualTo(0.02).Within(1e-9));
        Assert.That(clock.Seconds(t.AddHours(2), 60) - start, Is.EqualTo(0.02 + JumpPointClock.MaxStepS).Within(1e-9));
        // Back to an earlier save: it stays where it is and then goes on.
        double held = clock.Seconds(t, 60.02);
        Assert.That(held - start, Is.EqualTo(0.02 + JumpPointClock.MaxStepS).Within(1e-9));
        Assert.That(clock.Seconds(t.AddSeconds(0.01), 60.04) - held, Is.EqualTo(0.01).Within(1e-9));
    }

    [Test]
    public void AClickCountsOnTheIconOrTheRift()
    {
        var small = Icon(false, CameraAt(0.01));
        Assert.That(small.Contains(new(Width / 2f + 10, Height / 2f)), Is.True);
        Assert.That(small.Contains(new(Width / 2f + 20, Height / 2f)), Is.False);
        Assert.That(Icon(false, CameraAt(200)).Contains(new(Width / 2f + 190, Height / 2f)), Is.True);
    }

    [Test]
    public void TheGateHasAPartInFrontAndAPartBehind()
    {
        var gate = new JumpGateModel();
        gate.Place(0, 0, 200, 55 * Math.PI / 180, 0.4, (1, 0), 1, 3);
        Assert.That(gate.Counts.Behind, Is.InRange(gate.Counts.Shown / 4, 3 * gate.Counts.Shown / 4));
        for (int i = 0; i < JumpGateModel.Pylons; i++)
            Assert.That(JumpGateModel.LampGlow(i, 12.3), Is.InRange(0.25, 1));
    }

    /// <summary>At the zoom cap and with the point far off (the case that overflowed an int for warp lines), drawing is safe and leaves
    /// the window empty when the point is not in it.</summary>
    [Test]
    public void DrawsAtAnyZoomAndDistance()
    {
        var surface = SDL.CreateSurface(Width, Height, SDL.PixelFormat.ARGB8888);
        var renderer = SDL.CreateSoftwareRenderer(surface);
        try
        {
            foreach (bool stabilized in new[] { false, true })
                foreach (double riftPx in new[] { 1e-6, 1, 36, 300, 20.0 * MapLod.JumpPointRadiusM })
                    foreach (double away in new[] { 0, Distance.AuToMt(40) })
                    {
                        SDL.SetRenderDrawColor(renderer, 0, 0, 0, 255);
                        SDL.RenderClear(renderer);
                        var camera = CameraAt(riftPx, away);
                        Assert.DoesNotThrow(() => Icon(stabilized, camera).Draw(renderer, camera));
                        SDL.FlushRenderer(renderer);
                        bool drawn = Enumerable.Range(0, Width / 2 * (Height / 2)).Any(i =>
                            SDL.ReadSurfacePixel(surface, 2 * (i % (Width / 2)), 2 * (i / (Width / 2)), out byte r, out byte g, out byte b, out _) && r + g + b > 60);
                        // On it at the zoom cap the window is inside the dark throat, with little to see.
                        if (away == 0 && riftPx > 1000)
                            continue;
                        // Forty AU is within the window only while zoomed far out.
                        bool inWindow = away * riftPx / MapLod.JumpPointRadiusM < Width / 2;
                        Assert.That(drawn, Is.EqualTo(inWindow), $"{riftPx} px, {away} m off");
                    }
        }
        finally
        {
            SDL.DestroyRenderer(renderer);
            SDL.DestroySurface(surface);
        }
    }

    /// <summary>Pictures of the icon and the rift for looking at, to JP_PREVIEW_OUT (default: a folder under the temp path).</summary>
    [Test, Explicit, NonParallelizable]
    public void WritePreviews()
    {
        string folder = Environment.GetEnvironmentVariable("JP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "jump-points");
        Directory.CreateDirectory(folder);
        foreach (bool stabilized in new[] { false, true })
        {
            string name = stabilized ? "stabilized" : "unstabilized";
            // As it is on the map, then the same drawn six times as large.
            ShipTexturePreviews.Sheet(folder, $"icon-{name}.png", 480, 240, r =>
            {
                One(r, stabilized, 0.01, 90, 120, 2, false);
                ShipTexturePreviews.Label(r, 120, 116, "Jump Point", 1);
                SDL.SetRenderScale(r, 6, 6);
                One(r, stabilized, 0.01, 56, 20, 2, false);
                SDL.SetRenderScale(r, 1, 1);
            });
            foreach (double seconds in new[] { 0.0, 4 })
                ShipTexturePreviews.Sheet(folder, $"rift-{name}-t{seconds}.png", Width, Height, r => One(r, stabilized, 270, Width / 2, Height / 2, seconds, true));
            ShipTexturePreviews.Sheet(folder, $"rift-{name}-topdown.png", Width, Height, r => One(r, stabilized, 220, Width / 2, Height / 2, 2, false));
            // From the icon into the rift, the view tilting as it turns 3D.
            ShipTexturePreviews.Sheet(folder, $"lod-{name}.png", 1000, 220, r =>
            {
                double x = 60;
                foreach (double px in new[] { 1.0, 20, 32, 36, 40, 60, 90 })
                {
                    One(r, stabilized, px, x + 1.4 * Math.Max(10, px), 110, 2, px > 32);
                    x += 2.8 * Math.Max(10, px) + 20;
                }
            });
        }

        static void One(IntPtr renderer, bool stabilized, double riftPx, double x, double y, double seconds, bool tilted)
        {
            var camera = new Camera(() => new Vector2(2 * x, 2 * y));
            camera.PinToPositionForTest(7, new SmPreviewPosition(new Vector3(), new Vector3()));
            camera.SetZoomLevel((float)(riftPx * Distance.AuToMt(1) / MapLod.JumpPointRadiusM));
            camera.RenderZoom = tilted ? 1 : 0;
            camera.SnapView();
            var light = new MapLight();
            light.AddStar(1, new SmPreviewPosition(new Vector3(-3e11, 2e11, 0), new Vector3()));
            var icon = new JumpPointIcon(JumpPoint(stabilized), "sys", new SmPreviewPosition(new Vector3(), new Vector3()), () => seconds, light);
            icon.OnFrameUpdate(camera.GetZoomMatrix(), camera);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            icon.Draw(renderer, camera);
            TestContext.Out.WriteLine($"{riftPx} px: {watch.Elapsed.TotalMilliseconds:0.00} ms");
        }
    }
}

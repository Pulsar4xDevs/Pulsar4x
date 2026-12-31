using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Item 62 picture sheets: a stock design built in its cradle (<see cref="ShipAssembly"/>) and a hull launched on strap-on boosters
/// (<see cref="HullLaunchFlight"/>), drawn with no window on screen as <see cref="ShipTexturePreviews"/> does. Explicit: it checks
/// nothing, it is for looking at. <c>SHIP_PREVIEW_OUT</c> is the folder the PNGs go to.
/// </summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class ShipBuildPreviews
{
    const double Tilt = 40 * Math.PI / 180, Heading = 0.32;

    [Test, Explicit]
    public void WriteSheets()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-build");
        Directory.CreateDirectory(folder);
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var design = created.Faction.Blob<FactionInfoDB>().ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal)
            .First(d => d.Name == "Freighter");
        design.GetOrCreateLayout(data);
        var model = ShipMapModels.Of(design, data)!;

        ShipTexturePreviews.Sheet(folder, "item62-build-mid.png", 1500, 500, r =>
        {
            foreach (var (p, i) in new[] { 0.3, 0.68, 0.88 }.Select((p, i) => (p, i)))
                Build(r, model, p, 500 * i, 0, 500, 500);
        });
        ShipTexturePreviews.Sheet(folder, "item62-build-done.png", 1000, 500, r =>
        {
            Build(r, model, 0.975, 0, 0, 500, 500);
            Build(r, model, 1, 500, 0, 500, 500);
        });
        ShipTexturePreviews.Sheet(folder, "item62-launch.png", 1600, 700, r =>
        {
            foreach (var (p, i) in new[] { 0.05, 0.3, 0.41, 0.8 }.Select((p, i) => (p, i)))
                Launch(r, p, 400 * i, 0, 400, 700);
        });
        TestContext.Out.WriteLine(folder);
    }

    static void Build(IntPtr r, ShipMapModel model, double progress, int x, int y, int w, int h)
    {
        var pts = model.Fine.Points;
        var xs = pts.Where((_, i) => i % 3 == 0).ToList();
        var ys = pts.Where((_, i) => i % 3 == 1).ToList();
        double minX = xs.Min(), maxX = xs.Max(), half = (ys.Max() - ys.Min()) / 2;
        double ppm = 0.55 * w / (maxX - minX);
        double cx = x + w / 2.0, cy = y + h / 2.0;
        var state = ShipAssembly.At(progress);

        // The cradle's floor and gantry posts under the hull.
        SDL.SetRenderDrawColor(r, 40, 46, 56, 255);
        var floor = new SDL.FRect { X = (float)(cx - 0.4 * w), Y = (float)(cy - 0.05 * h), W = (float)(0.8 * w), H = (float)(0.25 * h) };
        SDL.RenderFillRect(r, floor);

        var renderer = new ShipModelRenderer();
        var mesh = ShipAssembly.Pose(model.Fine, progress);
        if (mesh.TriangleCount > 0)
        {
            renderer.Build(mesh, Heading, ppm, cx, cy, Tilt, 0.36, -0.93, (model.HullR, model.HullG, model.HullB), (90, 175, 255), 1);
            renderer.Draw(r, new ShipTextureAtlas((_, _, _) => IntPtr.Zero));
        }
        (float X, float Y) Screen((double X, double Y, double Z) p)
            => ((float)(cx + (p.X * Math.Cos(Heading) - p.Y * Math.Sin(Heading)) * ppm),
                (float)(cy - (p.X * Math.Sin(Heading) + p.Y * Math.Cos(Heading)) * ppm * Math.Cos(Tilt) - p.Z * ppm * Math.Sin(Tilt)));
        SDL.SetRenderDrawColor(r, 230, 180, 40, 255);
        foreach (var (post, tip) in ShipAssembly.Clamps(minX, maxX, half, state))
        {
            var a = Screen(post);
            var b = Screen(tip);
            for (int k = -1; k <= 1; k++)
                SDL.RenderLine(r, a.X, a.Y + k, b.X, b.Y + k);
            SDL.RenderFillRect(r, new SDL.FRect { X = a.X - 4, Y = a.Y - 4, W = 8, H = 8 });
        }
        if (state.Lights > 0)
            foreach (var p in new[] { (maxX, 0.0, half), (minX, half, 0.0), (minX, -half, 0.0), ((minX + maxX) / 2, half, half * 0.5) })
            {
                var s = Screen(p);
                SDL.SetRenderDrawColor(r, 255, 240, 200, (byte)(255 * state.Lights));
                SDL.RenderFillRect(r, new SDL.FRect { X = s.X - 3, Y = s.Y - 3, W = 6, H = 6 });
            }
        ShipTexturePreviews.Label(r, x + 14, y + 10, $"{progress:P0} {state.Stage}", 1.5f);
    }

    static void Launch(IntPtr r, double phase, int x, int y, int w, int h)
    {
        const double length = 120, radius = 8;
        var pose = HullLaunchFlight.Pose(phase, length, radius);
        // Side view, framed on the hull: metres to pixels, +Z up the screen.
        double ppm = 0.35 * h / length;
        double cx = x + w / 2.0, cy = y + 0.55 * h;
        (float, float) Screen((double X, double Y, double Z) p)
            => ((float)(cx + (p.X - pose.At.X + 0.3 * p.Y) * ppm), (float)(cy - (p.Z - pose.At.Z + 0.15 * p.Y) * ppm));
        void Body((double X, double Y, double Z) mid, (double X, double Y, double Z) nose, double len, double rad, byte shade, float alpha)
        {
            var side = (nose.Item3, 0.0, -nose.Item1);
            (double, double, double) At(double along, double across) =>
                (mid.X + nose.X * along + side.Item1 * across, mid.Y, mid.Z + nose.Z * along + side.Item3 * across);
            var corners = new[] { At(-len / 2, -rad), At(-len / 2, rad), At(len / 2 - rad, rad), At(len / 2, 0), At(len / 2 - rad, -rad) }.Select(Screen).ToArray();
            var colour = new SDL.FColor { R = shade / 255f, G = shade / 255f, B = (shade + 10) / 255f, A = alpha };
            var verts = corners.Select(c => new SDL.Vertex { Position = new SDL.FPoint { X = c.Item1, Y = c.Item2 }, Color = colour }).ToArray();
            SDL.RenderGeometry(r, IntPtr.Zero, verts, verts.Length, new[] { 0, 1, 2, 0, 2, 4, 2, 3, 4 }, 9);
        }
        void Plume((double X, double Y, double Z) mid, (double X, double Y, double Z) nose, double len, double rad, double plume, double thrust)
        {
            if (plume <= 0)
                return;
            var tail = (mid.X - nose.X * len / 2, mid.Y, mid.Z - nose.Z * len / 2);
            var side = (nose.Z, 0.0, -nose.X);
            var a = Screen((tail.Item1 + side.Item1 * rad, tail.Item2, tail.Item3 + side.Item3 * rad));
            var b = Screen((tail.Item1 - side.Item1 * rad, tail.Item2, tail.Item3 - side.Item3 * rad));
            var c = Screen((tail.Item1 - nose.X * plume, tail.Item2, tail.Item3 - nose.Z * plume));
            var hot = new SDL.FColor { R = 1, G = 0.9f, B = 0.6f, A = (float)thrust };
            var cool = new SDL.FColor { R = 1, G = 0.45f, B = 0.1f, A = 0 };
            var verts = new[]
            {
                new SDL.Vertex { Position = new SDL.FPoint { X = a.Item1, Y = a.Item2 }, Color = hot },
                new SDL.Vertex { Position = new SDL.FPoint { X = b.Item1, Y = b.Item2 }, Color = hot },
                new SDL.Vertex { Position = new SDL.FPoint { X = c.Item1, Y = c.Item2 }, Color = cool },
            };
            SDL.RenderGeometry(r, IntPtr.Zero, verts, 3, new[] { 0, 1, 2 }, 3);
        }

        // The ground and the pad, when in view.
        var ground = Screen((-2000, 0, 0));
        if (ground.Item2 < y + h)
        {
            SDL.SetRenderDrawColor(r, 52, 44, 36, 255);
            SDL.RenderFillRect(r, new SDL.FRect { X = x, Y = ground.Item2, W = w, H = y + h - ground.Item2 });
        }
        foreach (var b in pose.Boosters.Where(b => b.At.Y < 0))
        {
            Plume(b.At, b.Heading, HullLaunchFlight.BoosterLengths * length, HullLaunchFlight.BoosterRadiusLengths * length, b.PlumeM, b.Thrust);
            Body(b.At, b.Heading, HullLaunchFlight.BoosterLengths * length, HullLaunchFlight.BoosterRadiusLengths * length, 150, (float)b.Alpha);
        }
        Plume(pose.At, pose.Heading, length, radius, pose.Stage == HullLaunchStage.Separated ? 0.8 * length : 0, pose.Thrust);
        Body(pose.At, pose.Heading, length, radius, 190, 1);
        foreach (var b in pose.Boosters.Where(b => b.At.Y >= 0))
        {
            Plume(b.At, b.Heading, HullLaunchFlight.BoosterLengths * length, HullLaunchFlight.BoosterRadiusLengths * length, b.PlumeM, b.Thrust);
            Body(b.At, b.Heading, HullLaunchFlight.BoosterLengths * length, HullLaunchFlight.BoosterRadiusLengths * length, 170, (float)b.Alpha);
        }
        ShipTexturePreviews.Label(r, x + 14, y + 10, $"{phase:P0} {pose.Stage}, {pose.Boosters.Count} boosters", 1.5f);
    }
}

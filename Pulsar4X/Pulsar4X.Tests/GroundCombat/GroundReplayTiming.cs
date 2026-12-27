using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// How long the 3D playback of a ground battle in a save takes. PULSAR_REPLAY_SAVE names the save, which is only read; without it nothing is run.
/// With PULSAR_REPLAY_OUT, a folder, it also writes frames there that are always the same, as raw red, green, blue and alpha, to compare those of two builds.
/// </summary>
[TestFixture]
[NonParallelizable]
public class GroundReplayTiming
{
    /// <summary>Pictures before and in a measurement, which ends sooner when it has taken long enough.</summary>
    const int Warm = 20, Most = 180;
    const double LongestMs = 1800;

    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, HeadlessClient.Any)!.GetValue(of)!;

    static void Time(string what, Action<int> frame)
    {
        for (int i = 0; i < Warm; i++)
            frame(i);
        GC.Collect();
        var took = new List<double>(Most);
        int collections = GC.CollectionCount(0);
        long all = GC.GetTotalAllocatedBytes(true), own = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < Most && watch.Elapsed.TotalMilliseconds < LongestMs; i++)
        {
            long from = Stopwatch.GetTimestamp();
            frame(Warm + i);
            took.Add(Stopwatch.GetElapsedTime(from).TotalMilliseconds);
        }
        own = GC.GetAllocatedBytesForCurrentThread() - own;
        all = GC.GetTotalAllocatedBytes(true) - all;
        took.Sort();
        double mean = took.Average();
        TestContext.Out.WriteLine($"{what,-46} {mean,7:0.00} ms  median {took[took.Count / 2],7:0.00}  p95 {took[took.Count * 95 / 100],7:0.00}  {1000 / mean,6:0} FPS  {all / 1024.0 / took.Count,8:0.0} KB a frame ({own / 1024.0 / took.Count:0.0} on its own thread)  gen0 {GC.CollectionCount(0) - collections}");
    }

    [Test, Explicit, Category("Slow")]
    public void TheClashOfASave()
    {
        string? path = Environment.GetEnvironmentVariable("PULSAR_REPLAY_SAVE"), folder = Environment.GetEnvironmentVariable("PULSAR_REPLAY_OUT");
        if (path == null)
            Assert.Ignore("PULSAR_REPLAY_SAVE names no save.");
        var (game, faction) = GameSetup.LoadSave(path);
        foreach (var (screenWide, screenHigh) in new[] { (1360, 860), (1920, 1080) })
        {
            using var screen = new HeadlessClient(game, faction.Id, screenWide, screenHigh);
            var battle = screen.Client.GetGroundForces().Battles.Last(b => b.Clashes.Count > 0);
            var window = GroundBattleWindow.GetInstance();
            window.Open(battle.Id, 0);
            screen.Frame(2);
            window.GetType().GetField("_view", HeadlessClient.Any)!.SetValue(window, 1);
            screen.Frame(3);
            var player = Field<GroundClashPlayer>(window, "_player");
            var scene = Field<GroundField3D>(window, "_field").Scene;
            var clash = player.Clash;
            // The window as it opens, and one that fills a larger screen.
            var (wide, high) = screenWide < 1900 ? (scene.Picture.Width, scene.Picture.Height) : (1484, 880);
            int busy = Enumerable.Range(0, clash.Beats).MaxBy(b => clash.Fire.Count(f => f.Beat == b) + 3 * clash.Shelling.Count(f => f.Beat == b));
            TestContext.Out.WriteLine($"{battle.Name}: {clash.Groups.Count} groups, {clash.Beats} beats, {clash.Fire.Count} fire, {clash.Shelling.Count} shelling, {clash.Smoke.Count} smoke, {clash.Log.Count} lines, busiest beat {busy}. Picture {wide} x {high}.");
            var hot = clash.Fire.Where(f => f.Beat == busy).MaxBy(f => f.Hits)!;
            var at = new Vector2((float)clash.Frames[busy][hot.To].XM, (float)clash.Frames[busy][hot.To].YM);
            string size = $"{wide}x{high} ";

            player.SeenBy = null;
            void Paint(int i, int picked = -1) => scene.Paint(wide, high, player.Playing ? (float)(player.At % 1) : (float)(i / 60.0 * 0.4 % 1), i / 60.0, battle.YourSide, picked);
            void Plays(int i, int picked = -1)
            {
                player.Advance(1 / 60.0);
                if (!player.Playing)
                    player.Play();
                Paint(i, picked);
            }
            void From(double beat, bool plays)
            {
                player.Seek(beat);
                if (plays)
                    player.Play();
            }

            var watch = Stopwatch.StartNew();
            var fresh = new GroundScene3D(player);
            TestContext.Out.WriteLine($"{size}scene made in {watch.Elapsed.TotalMilliseconds:0} ms");

            // Until the compiler has done its best.
            for (int i = 0; i < 60; i++)
            {
                scene.Camera.Orbit(new Vector2(3, 0));
                Paint(i);
            }
            scene.Camera.Reset();
            From(busy, false);
            Time(size + "paused, camera at rest", i => Paint(i));
            Time(size + "paused, a group picked", i => Paint(i, hot.To));
            From(busy, true);
            Time(size + "playing, camera at rest", i => Plays(i));
            From(busy, true);
            Time(size + "playing, camera turning", i => { scene.Camera.Orbit(new Vector2(3, 0)); Plays(i); });
            From(busy, true);
            scene.Camera.Reset();
            Time(size + "playing, camera comes nearer", i => { scene.Camera.Zoom(i % 60 < 30 ? 0.2f : -0.2f); Plays(i); });
            scene.Camera.Reset();
            scene.Camera.LowAngle(at);
            From(busy, true);
            Time(size + "low angle, playing, camera at rest", i => Plays(i));
            From(busy, true);
            Time(size + "low angle, playing, camera turning", i => { scene.Camera.Orbit(new Vector2(3, 0)); Plays(i); });
            From(busy, true);
            Time(size + "low angle, playing, follows a group", i =>
            {
                if (scene.Groups.TryGetValue(hot.To, out var followed))
                    scene.Camera.Look(new Vector2(followed.Foot.X, followed.Foot.Y), scene.Camera.Yaw * 180 / MathF.PI, scene.Camera.Pitch * 180 / MathF.PI, scene.Camera.Distance);
                Plays(i, hot.To);
            });
            using (var texture = new GroundRasterTexture("timing"))
                Time(size + "upload to SDL's software renderer", _ => texture.Upload(scene.Picture));
            Time(size + "marks of hits", _ => GroundField3D.HitsNow(player));

            scene.Camera.Reset();
            From(busy, true);
            // All of the window, with its log and what the software renderer takes to show it.
            Time($"{screenWide}x{screenHigh} whole screen, playing", _ => screen.Frame());

            if (folder != null)
                Save(fresh, player, Path.Combine(folder, size.Trim()), wide, high, battle.YourSide, busy, hot.To, at);
            window.SetActive(false);
        }
    }

    static void Save(GroundScene3D scene, GroundClashPlayer player, string name, int wide, int high, int? yourSide, int busy, int group, Vector2 at)
    {
        var camera = scene.Camera;
        void Shot(string what, double beat, Action look, int? seenBy = null, int picked = -1)
        {
            player.SeenBy = seenBy;
            player.Seek(beat);
            camera.Resize(new Vector2(wide, high));
            look();
            // Twice: the second time what stands there for good is kept.
            foreach (string pass in new[] { "moved", "kept" })
            {
                scene.Paint(wide, high, (float)(beat % 1), pass == "moved" ? 3 : 12.3, yourSide, picked);
                File.WriteAllBytes($"{name}-{what}-{pass}.rgba", MemoryMarshal.AsBytes(scene.Picture.Pixels.AsSpan(0, wide * high)).ToArray());
            }
        }
        Shot("whole-start", 0, camera.Reset);
        Shot("whole-busy", busy + 0.42, camera.Reset);
        Shot("whole-seen", busy + 0.42, camera.Reset, yourSide ?? 0, group);
        Shot("top", busy + 0.7, camera.Overview);
        Shot("action", busy + 0.3, () => camera.Look(at, -120, 26, 2100));
        Shot("low", busy + 0.55, () => { camera.Reset(); camera.LowAngle(at); }, null, group);
        Shot("near", busy + 0.2, () => camera.Look(at, 40, 14, 260), null, group);
        Shot("flat", busy + 0.9, () => camera.Look(at, 100, 4, 700));
        Shot("late", player.Clash.Beats - 0.5, () => camera.Look(at, 200, 40, 3500));
        Shot("end", player.Clash.Beats, camera.Reset);
    }
}

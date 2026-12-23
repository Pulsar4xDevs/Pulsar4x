using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Collections.Generic;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using SDL3;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace Pulsar4X.Tests.Damage;

/// <summary>The Hit Replay video export's sums and ffmpeg command line, and the playback clock it shares with the viewer.</summary>
[TestFixture]
public class ReplayVideoExportTests
{
    [Test]
    public void FrameCount_HasAFrameAtTheStart_AndOneEveryFrameTime_UpToTheEnd()
    {
        Assert.That(ReplayVideoEncoder.FrameCount(0, 30), Is.EqualTo(1), "an empty replay is one still frame");
        Assert.That(ReplayVideoEncoder.FrameCount(-1, 30), Is.EqualTo(1));
        Assert.That(ReplayVideoEncoder.FrameCount(double.NaN, 30), Is.EqualTo(1));
        Assert.That(ReplayVideoEncoder.FrameCount(1, 30), Is.EqualTo(31), "0, 1/30 ... 30/30");
        Assert.That(ReplayVideoEncoder.FrameCount(6, 30), Is.EqualTo(181));
        Assert.That(ReplayVideoEncoder.FrameCount(0.6 * 4, 30), Is.EqualTo(73), "2.4 s lands on a frame despite rounding");
        Assert.That(ReplayVideoEncoder.FrameCount(1.01, 30), Is.EqualTo(31), "a partial frame time is not rounded up");
        Assert.That(ReplayVideoEncoder.FrameCount(2, 24), Is.EqualTo(49));
        Assert.That(ReplayVideoEncoder.FrameTime(30, 30), Is.EqualTo(1));
        Assert.That(ReplayVideoEncoder.FrameTime(0, 30), Is.EqualTo(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReplayVideoEncoder.FrameCount(1, 0));
    }

    [Test]
    public void TheSize_IsRoundedDownToEvenNumbers_ForYuv420p()
    {
        Assert.That(ReplayVideoEncoder.EvenSize(1280, 720), Is.EqualTo((1280, 720)));
        Assert.That(ReplayVideoEncoder.EvenSize(801.7, 455.2), Is.EqualTo((800, 454)));
        Assert.That(ReplayVideoEncoder.EvenSize(1, 0), Is.EqualTo((2, 2)));
        Assert.That(ReplayVideoEncoder.EvenSize(double.NaN, 3), Is.EqualTo((2, 2)));
    }

    [Test]
    public void TheFfmpegCommandLine_ReadsRawRgbaFromStdin_AndWritesH264Yuv420pWithFaststart()
    {
        var args = ReplayVideoEncoder.Arguments(1280, 720, 30, "/videos/out file.mp4").ToList();
        string line = string.Join(" ", args);
        Assert.That(line, Does.Contain("-f rawvideo -pix_fmt rgba -s 1280x720 -r 30 -i -"), "the input: raw RGBA frames on stdin");
        Assert.That(line, Does.Contain("-c:v libx264"));
        Assert.That(line, Does.Contain("-pix_fmt yuv420p"));
        Assert.That(line, Does.Contain("-movflags +faststart"));
        Assert.That(args.IndexOf("-i"), Is.LessThan(args.IndexOf("-c:v")), "input options before the input, output options after");
        Assert.That(args[^1], Is.EqualTo("/videos/out file.mp4"), "the path is one argument, spaces and all");
        Assert.That(args, Does.Contain("-y"), "an existing file is replaced (the name is made unique first)");
    }

    [Test]
    public void TheFileName_HasTheShipTheGameTimeAndTheEngine_AndNoCharacterAFileSystemRefuses()
    {
        var name = ReplayVideoEncoder.FileName("[DEV TEST] MCRN Donnager: 2/3", new DateTime(2050, 3, 4, 5, 6, 7), "sandsim + simple", "mp4");
        Assert.That(name, Is.EqualTo("Replay _DEV TEST_ MCRN Donnager_ 2_3 2050-03-04 05-06-07 sandsim+simple.mp4"));
        Assert.That(name.IndexOfAny(Path.GetInvalidFileNameChars()), Is.EqualTo(-1));
        Assert.That(ReplayVideoEncoder.FileName("Ship", new DateTime(2050, 1, 1), "damagesim3d", ""), Is.EqualTo("Replay Ship 2050-01-01 00-00-00 damagesim3d"));
        Assert.That(ReplayVideoEncoder.FileName(new string('x', 300), new DateTime(2050, 1, 1), "simple", "mp4").Length, Is.LessThanOrEqualTo(124));
    }

    [Test]
    public void Ffmpeg_IsLookedForOnThePath_AndAMissingOneIsNull()
    {
        var empty = Directory.CreateTempSubdirectory("pulsar-noffmpeg");
        var with = Directory.CreateTempSubdirectory("pulsar-ffmpeg");
        try
        {
            string exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
            File.WriteAllText(Path.Combine(with.FullName, exe), "");
            Assert.That(ReplayVideoEncoder.FindFfmpeg(empty.FullName), Is.Null);
            Assert.That(ReplayVideoEncoder.FindFfmpeg(""), Is.Null);
            Assert.That(ReplayVideoEncoder.FindFfmpeg(empty.FullName + Path.PathSeparator + with.FullName), Is.EqualTo(Path.Combine(with.FullName, exe)));
        }
        finally
        {
            empty.Delete(true);
            with.Delete(true);
        }
    }

    [Test]
    public void AFrameReplay_ShowsBeforeThenEachFrame_StepSecondsEach_AndHoldsTheLast()
    {
        Assert.That(ReplayPlayback.FramesDuration(3), Is.EqualTo(2.4).Within(1e-12), "before, three frames, all 0.6 s");
        Assert.That(ReplayPlayback.FramesAt(3, 0), Is.EqualTo((0, 0.0)));
        Assert.That(ReplayPlayback.FramesAt(3, 0.59).Step, Is.EqualTo(0));
        Assert.That(ReplayPlayback.FramesAt(3, 0.6).Step, Is.EqualTo(1));
        Assert.That(ReplayPlayback.FramesAt(3, 1.5).Step, Is.EqualTo(2));
        Assert.That(ReplayPlayback.FramesAt(3, 1.5).Clock, Is.EqualTo(0.3).Within(1e-9));
        Assert.That(ReplayPlayback.FramesAt(3, 99).Step, Is.EqualTo(3), "held at the last step");

        var replay = new DamageReplay(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), new[]
        {
            new ReplayFrame(0.001, new System.Collections.Generic.Dictionary<string, float>()),
            new ReplayFrame(0.003, new System.Collections.Generic.Dictionary<string, float>()),
        }, Array.Empty<ReplayTrack>());
        Assert.That(ReplayPlayback.FrameTimeS(replay, 2, 0, true, 0), Is.EqualTo(-1), "before");
        Assert.That(ReplayPlayback.FrameTimeS(replay, 2, 1, false, 0.3), Is.EqualTo(0.001), "paused: the frame's own time");
        Assert.That(ReplayPlayback.FrameTimeS(replay, 2, 1, true, 0.3), Is.EqualTo(0.002).Within(1e-12), "playing: half way to the next");
        Assert.That(ReplayPlayback.FrameTimeS(replay, 2, 2, true, 0.3), Is.EqualTo(0.003), "the end");
    }

    [Test]
    public void AKeyframeReplay_PlaysItsSimTimeEvenly_OverThePlaySeconds()
    {
        static ReplayKeyframe k(double t) => new(t, "s", new Rect2d(0, 0, 1, 1), 1, 1, new byte[1], new float[1]);
        var kfs = new[] { k(0), k(0.001), k(0.004) };
        Assert.That(ReplayPlayback.KeyframesAt(kfs, 6, 0), Is.EqualTo(0));
        Assert.That(ReplayPlayback.KeyframesAt(kfs, 6, 1.5), Is.EqualTo(1).Within(1e-9), "a quarter of 4 ms is the second keyframe");
        Assert.That(ReplayPlayback.KeyframesAt(kfs, 6, 3.75), Is.EqualTo(1.5).Within(1e-9));
        Assert.That(ReplayPlayback.KeyframesAt(kfs, 6, 60), Is.EqualTo(2), "clamped to the last");
        Assert.That(ReplayPlayback.KeyframeSeconds(kfs, 6, 1.5), Is.EqualTo(3.75).Within(1e-9), "the inverse");
        var same = new[] { k(0), k(0), k(0) };
        Assert.That(ReplayPlayback.KeyframesAt(same, 4, 2), Is.EqualTo(1).Within(1e-9), "all at one time: even in keyframes");
        Assert.That(ReplayPlayback.KeyframeSeconds(same, 4, 1), Is.EqualTo(2).Within(1e-9));
    }
}

/// <summary>
/// The export end to end without a GPU: the DamageSim3D dev test hit's X-ray, drawn by the viewer's renderer into the offscreen
/// frame renderer (SDL's software renderer on the dummy video driver, a headless ImGui context), piped to ffmpeg and checked with
/// ffprobe. Skipped when ffmpeg or ffprobe is not on the PATH.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ReplayVideoExportHeadlessTests
{
    [Test]
    public void TheDevTestHitsXRay_ExportsToAnMp4_ThatFfprobeReads()
    {
        string? ffmpeg = ReplayVideoEncoder.FindFfmpeg();
        Assume.That(ffmpeg, Is.Not.Null, "no ffmpeg on the PATH");
        string ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        Assume.That(File.Exists(ffprobe), Is.True, "no ffprobe beside ffmpeg");

        var (game, ship) = QuickstartShip();
        var record = DamageSim3DTestHit.Run(game, ship, -3, out string? problem);
        Assert.That(problem, Is.Null);
        var replay = record!.Replay!;
        Assert.That(replay.Model, Is.Not.Null);

        const int width = 640, height = 360, fps = 30;
        int steps = replay.Frames.Count > 0 ? replay.Frames.Count : 1;
        int count = ReplayVideoEncoder.FrameCount(ReplayPlayback.FramesDuration(steps), fps);
        string output = Path.Combine(TestContext.CurrentContext.WorkDirectory, "replay-export-test.mp4");

        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        int distinctColours = 0;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("export", 64, 64, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(width, height);
            io.DeltaTime = 1f / fps;
            var imgui = new ImGuiSDL3Renderer(renderer);
            imgui.NewFrame();
            ImGui.NewFrame();

            var camera = new XRayCamera();
            camera.Frame(replay.Model!);
            var xray = new XRayRenderer();
            var options = new XRayOptions();
            using (var frames = new ReplayFrameRenderer(renderer, imgui, width, height))
            using (var encoder = ReplayVideoEncoder.Start(ffmpeg!, output, width, height, fps))
            {
                Assert.That(frames.Error, Is.Null);
                for (int i = 0; i < count; i++)
                {
                    var (step, clock) = ReplayPlayback.FramesAt(steps, ReplayVideoEncoder.FrameTime(i, fps));
                    double timeS = ReplayPlayback.FrameTimeS(replay, steps, step, true, clock);
                    var rgba = frames.Render((list, size) =>
                    {
                        camera.Update(Vector2.Zero, size);
                        xray.Build(camera, replay, timeS, options);
                        xray.Draw(list);
                        list.AddText(new Vector2(6, 4), 0xFFFFFFFF, $"frame {i + 1} / {count}");
                    }, new Vector4(0.04f, 0.05f, 0.07f, 1));
                    Assert.That(rgba, Is.Not.Null, frames.Error);
                    if (i == count - 1)
                        distinctColours = Enumerable.Range(0, width * height).Select(p => BitConverter.ToUInt32(rgba!, p * 4)).Distinct().Count();
                    while (!encoder.TryAdd(rgba!))
                    {
                        Assert.That(encoder.Error, Is.Null);
                        Thread.Sleep(2);
                    }
                }
                Assert.That(encoder.FinishAsync().Result, Is.True, encoder.Error);
                Assert.That(encoder.Written, Is.EqualTo(count));
            }
            ImGui.EndFrame();
        }
        finally
        {
            if (context != IntPtr.Zero)
                ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
        }
        Assert.That(distinctColours, Is.GreaterThan(50), "the last frame shows the ship, not a blank background");

        var probe = Process.Start(new ProcessStartInfo(ffprobe, new[]
        {
            "-v", "error", "-select_streams", "v:0", "-count_frames",
            "-show_entries", "stream=codec_name,width,height,pix_fmt,nb_read_frames", "-of", "default=noprint_wrappers=1", output,
        }) { RedirectStandardOutput = true, UseShellExecute = false })!;
        string report = probe.StandardOutput.ReadToEnd();
        probe.WaitForExit();
        TestContext.Progress.WriteLine($"Exported {count} frames to {output}:\n{report}");
        Assert.That(report, Does.Contain("codec_name=h264"));
        Assert.That(report, Does.Contain($"width={width}"));
        Assert.That(report, Does.Contain($"height={height}"));
        Assert.That(report, Does.Contain("pix_fmt=yuv420p"));
        Assert.That(report, Does.Contain($"nb_read_frames={count}"));
    }

    static (Game Game, Entity Ship) QuickstartShip()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);
        game.Settings.EnforceSingleThread = true;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        var planet = (game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        return (game, ShipFactory.CreateShip(design, faction, planet, "Replay Export Test"));
    }
}

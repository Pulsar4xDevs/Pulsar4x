using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using ImGuiNET;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>
/// How long the unit designer takes, and whether it still shows and says the same. Both are run by name, in Release:
/// <c>--filter "Name~TheUnitDesigner_Timing"</c> and <c>--filter "Name~TheUnitDesigner_Pictures"</c>.
/// </summary>
public partial class ArmyTests
{
    static readonly string[] _timed = { "fighter-jet", "attack-rotorcraft", "tank", "walker" };

    static GroundUnitDesigner OpenTimed(HeadlessClient screen, string design) => design == "walker" ? OpenWalker(screen, 2, 1.5) : OpenUnitDesigner(screen, design);

    /// <summary>The unit as large as the picture: the designer itself starts too far from an aircraft in its paint (docs/agent-notes.md), where there is hardly anything to paint.</summary>
    static void ComeNear(GroundDesignViewer viewer)
    {
        var (yaw, pitch) = (viewer.Camera.Yaw, viewer.Camera.Pitch);
        viewer.Camera.Frame(Field<DamageReplay>(viewer, "_drawn").Model!);
        (viewer.Camera.Yaw, viewer.Camera.Pitch) = (yaw, pitch);
    }

    /// <summary>The picture of the designer, with how long it takes and what it allocates by itself, without the panels round it.</summary>
    sealed class TimedPicture(GroundUnitDesigner.IPicture picture) : GroundUnitDesigner.IPicture
    {
        public double Ms;
        public long Bytes;

        public void Draw(GroundDesignSpec spec, string against, GroundHullEditor hull, GroundForcesView forces)
        {
            long from = Stopwatch.GetTimestamp(), before = GC.GetTotalAllocatedBytes();
            picture.Draw(spec, against, hull, forces);
            Ms += Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            Bytes += GC.GetTotalAllocatedBytes() - before;
        }

        public void Fire() => picture.Fire();
        public void DrawShot() => picture.DrawShot();
    }

    static void TimeOf(string? design, string what, Action<int> run, TimedPicture? picture = null)
    {
        const int warm = 10, most = 60;
        // What is slow is measured fewer times, so that all of it takes about a minute.
        var warming = Stopwatch.StartNew();
        for (int i = 0; i < (design == null ? 40 : warm) && (i < 3 || warming.Elapsed.TotalMilliseconds < 120); i++)
            run(i);
        if (design == null)
            return;
        GC.Collect();
        var took = new List<double>(most);
        if (picture != null)
            (picture.Ms, picture.Bytes) = (0, 0);
        long bytes = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < most && (i < 5 || watch.Elapsed.TotalMilliseconds < 300); i++)
        {
            long from = Stopwatch.GetTimestamp();
            run(warm + i);
            took.Add(Stopwatch.GetElapsedTime(from).TotalMilliseconds);
        }
        bytes = GC.GetTotalAllocatedBytes(true) - bytes;
        took.Sort();
        int n = took.Count;
        TestContext.Out.WriteLine($"| {design,-17} | {what,-42} | {took.Average(),9:0.000} | {took[n / 2],9:0.000} | {took[Math.Min(n - 1, n * 95 / 100)],9:0.000} | {bytes / 1024.0 / n,10:0.0} |"
            + (picture == null ? "" : $" {picture.Ms / n,9:0.000} | {picture.Bytes / 1024.0 / n,10:0.0} |"));
    }

    [Test, Explicit("Takes a minute or two."), Category("Slow"), NonParallelizable]
    public void TheUnitDesigner_Timing()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        var picture = new TimedPicture(viewer);
        GroundUnitDesigner.Picture = picture;
        TestContext.Out.WriteLine($"| {"design",-17} | {"what",-42} | {"mean ms",9} | {"median ms",9} | {"p95 ms",9} | {"KB a call",10} | picture ms | picture KB |");
        try
        {
            // One round first that is not told of, for the compiler to do its best.
            foreach (string? design in _timed.Prepend(null))
            {
                var units = OpenTimed(screen, design ?? "tank");
                screen.Click("tab-Design");
                var hull = Field<GroundHullEditor>(units, "_hull");
                var spec = Field<GroundDesignSpec>(units, "_shown");
                Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Is.Empty);
                var part = hull.Made!.Parts[0];
                var whole = hull.Spec;
                // Never the same place twice: nothing is to be had from the time before.
                int moves = 0;
                GroundCustomHullSpec Moved()
                {
                    int n = moves++;
                    var place = part.Place with { XM = part.Place.XM + 0.001 * (n % 200), ZM = part.Place.ZM + 0.001 * (n / 200) };
                    return whole with { Places = whole.Places.Where(p => (p.Component, p.Number) != (place.Component, place.Number)).Append(place).ToList() };
                }
                GroundDesignSpec Dragged() => spec with { CustomHull = Moved() };
                void Set(GroundCustomHullSpec to) => typeof(GroundHullEditor).GetProperty(nameof(GroundHullEditor.Spec))!.SetValue(hull, to);
                var service = world.Game.GroundCombat;

                TimeOf(design, "1 Draft, part moved", _ => service.Draft(Dragged()));
                TimeOf(design, "1 Stats (PreviewGroundDesign), part moved", _ => screen.Client.PreviewGroundDesign(Dragged()));
                TimeOf(design, "1 Draft and Preview, part moved", _ => service.Preview(service.Draft(Dragged()), out string _));

                // The model that is drawn, of designs that differ.
                var previews = Enumerable.Range(0, 24).Select(_ => service.Preview(service.Draft(Dragged()), out string _)!).ToList();
                var drawn = typeof(GroundDesignViewer).GetMethod("Drawn", HeadlessClient.Any)!;
                var kept = typeof(GroundDesignViewer).GetField("_drawn", HeadlessClient.Any)!;
                var (xray, raster, options) = (Field<XRayRenderer>(viewer, "_xray"), Field<XRayRaster>(viewer, "_raster"), Field<XRayOptions>(viewer, "_options"));
                foreach (var look in new[] { GroundDesignViewer.Look.Outside, GroundDesignViewer.Look.Cutaway })
                {
                    viewer.Looks = look;
                    screen.Frame(3);
                    ComeNear(viewer);
                    screen.Frame(1);
                    var camera = viewer.Camera;
                    var (origin, size) = (Field<Vector2>(camera, "_vpMin"), Field<Vector2>(camera, "_vpSize"));
                    TimeOf(design, $"2 {look}: figures and skin made", i =>
                    {
                        kept.SetValue(viewer, null);
                        drawn.Invoke(viewer, new object[] { previews[i % previews.Count] });
                    });
                    kept.SetValue(viewer, null);
                    var replay = (DamageReplay)drawn.Invoke(viewer, new object[] { viewer.Shown! })!;
                    TimeOf(design, $"2 {look}: faces of a new model indexed", _ => xray.Build(camera, replay with { Model = replay.Model! with { } }, 0, options));
                    TimeOf(design, $"3 {look}: projected, culled and sorted", _ =>
                    {
                        camera.Orbit(3, 0);
                        camera.Update(origin, size);
                        xray.Build(camera, replay, 0, options);
                    });
                    TimeOf(design, $"3 {look}: painted", _ => raster.Paint(xray, origin, size, 0xFF120D0A));
                    TestContext.Out.WriteLine($"  {design ?? "(warming up)"}, {look}: {viewer.FiguresForTest.Values.Sum(f => f.Count)} triangles in figures, {replay.Model!.Plates.Count} plates; painted {xray.Triangles.Count} triangles and {xray.Edges.Count} lines on {size.X:0} x {size.Y:0}");
                    TimeOf(design, $"3 {look}: what is under the pointer", _ => viewer.PlateAt(replay.Model!, hull, origin + size / 2, look == GroundDesignViewer.Look.Cutaway ? viewer.CutPlane(viewer.Shown!) : null));

                    // All of the designer, as the player has it.
                    var io = ImGui.GetIO();
                    io.AddMousePosEvent(5, 5);
                    screen.Frame(2);
                    TimeOf(design, $"4 {look}: frame, nothing changes", _ => screen.FrameUnseen(), picture);
                    TimeOf(design, $"4 {look}: frame, camera turns", _ => { camera.Orbit(3, 0); screen.FrameUnseen(); }, picture);
                    TimeOf(design, $"4 {look}: frame, camera zooms", i => { camera.Zoom(i % 40 < 20 ? 0.2f : -0.2f); screen.FrameUnseen(); }, picture);
                    camera.Frame(replay.Model!);
                    screen.Frame(2);
                    io.AddMousePosEvent(origin.X + size.X / 2, origin.Y + size.Y / 2);
                    TimeOf(design, $"4 {look}: frame, pointer on the unit", _ => screen.FrameUnseen(), picture);
                    io.AddMousePosEvent(5, 5);
                    TimeOf(design, $"4 {look}: frame, a part is dragged", _ => { Set(Moved()); screen.FrameUnseen(); }, picture);
                    TimeOf(design, $"4 {look}: frame, armour slider moves", i => { Set(whole with { FrontMm = whole.FrontMm + 0.1 * ++moves }); screen.FrameUnseen(); }, picture);
                    Set(whole);
                    screen.Frame(3);
                }
                TimeOf(design, "4 frame, view changes each time", i => { viewer.Looks = (GroundDesignViewer.Look)(i % 3); screen.FrameUnseen(); }, picture);
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>
    /// The same pictures, to the pixel, and the same figures of a unit as another build has, from several sides in every view. With GROUND_DESIGNER_PICTURES, a folder,
    /// it saves digests of them all there, and some pictures to look at; with GROUND_DESIGNER_COMPARE, the folder of the other build, it compares the digests.
    /// </summary>
    [Explicit("Writes digests to compare."), Category("Slow"), NonParallelizable]
    [TestCase("fighter-jet"), TestCase("attack-rotorcraft"), TestCase("tank"), TestCase("walker"), TestCase("attack-jet"), TestCase("troop-carrier"), TestCase("supply-truck"), TestCase("rifle-soldier")]
    public void TheUnitDesigner_Pictures(string design)
    {
        string? folder = Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES");
        if (folder != null)
            Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        static string Digest(ReadOnlySpan<byte> of) => Convert.ToHexString(SHA256.HashData(of))[..16];
        var digests = new List<string>();
        try
        {
            var units = OpenTimed(screen, design);
            screen.Click("tab-Design");
            var hull = Field<GroundHullEditor>(units, "_hull");
            var gear = typeof(GroundDesignViewer).GetField("_gear", HeadlessClient.Any)!;
            var raster = Field<XRayRaster>(viewer, "_raster");
            void Set(GroundCustomHullSpec to) => typeof(GroundHullEditor).GetProperty(nameof(GroundHullEditor.Spec))!.SetValue(hull, to);
            void Engine(string when)
            {
                var shown = viewer.Shown!;
                string text = JsonConvert.SerializeObject(new { Stats = Field<GroundDesignStats>(units, "_stats"), shown.Plates, shown.Gear, shown.Model, shown.Target, shown.Parts, shown.Blocks });
                digests.Add($"{design} {when}: figures, plates and scene {Digest(Encoding.UTF8.GetBytes(text))}");
            }
            void Picture(string when)
            {
                screen.FrameUnseen();
                ComeNear(viewer);
                screen.FrameUnseen();
                var size = Field<Vector2>(viewer.Camera, "_vpSize");
                int w = (int)MathF.Ceiling(size.X), h = (int)MathF.Ceiling(size.Y);
                var pixels = new uint[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        pixels[y * w + x] = raster.PixelAt(x, y);
                // What the pointer meets, too.
                var model = Field<DamageReplay>(viewer, "_drawn").Model!;
                var origin = Field<Vector2>(viewer.Camera, "_vpMin");
                var cut = viewer.Looks == GroundDesignViewer.Look.Cutaway ? viewer.CutPlane(viewer.Shown!) : (Plane?)null;
                var met = new List<int>();
                for (float y = 0.05f; y < 1; y += 0.1f)
                    for (float x = 0.05f; x < 1; x += 0.05f)
                        met.Add(viewer.PlateAt(model, hull, origin + size * new Vector2(x, y), cut) ?? -1);
                digests.Add($"{design} {when}: {w} x {h} {Digest(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()))} pointer {Digest(Encoding.UTF8.GetBytes(string.Join(',', met)))}");
            }
            Engine("as it comes");
            foreach (bool parts in new[] { true, false })
                foreach (var look in Enum.GetValues<GroundDesignViewer.Look>())
                    foreach (var (yaw, pitch) in new[] { (35f, 15f), (145f, 22f), (90f, 3f), (-50f, -18f), (90f, 84f) })
                    {
                        gear.SetValue(viewer, parts);
                        viewer.Looks = look;
                        viewer.Painted = true;
                        viewer.Camera.SetView(yaw, pitch);
                        Picture($"{look} {(parts ? "with parts" : "bare")} {yaw} {pitch}");
                        if (folder != null && parts && (yaw, pitch) is (35, 15) or (145, 22))
                        {
                            screen.Frame();
                            screen.Save(Path.Combine(folder!, $"{design}-{look}-{yaw}.png".ToLowerInvariant()));
                        }
                    }
            gear.SetValue(viewer, true);
            foreach (var paint in Enum.GetValues<GroundDesignViewer.Paint>())
                foreach (var look in Enum.GetValues<GroundDesignViewer.Look>())
                {
                    (viewer.Painted, viewer.Paints, viewer.Looks) = (false, paint, look);
                    viewer.Camera.SetView(35, 15);
                    Picture($"{look} in {paint}");
                }
            (viewer.Painted, viewer.Paints) = (true, GroundDesignViewer.Paint.Thickness);
            // One picked, one moved, one in the way of another, and other armour. A soldier has no hull.
            foreach (var look in hull.Made == null ? Array.Empty<GroundDesignViewer.Look>() : Enum.GetValues<GroundDesignViewer.Look>())
            {
                var made = hull.Made!;
                viewer.Looks = look;
                hull.Pick(made.Parts[1].SlotId);
                Picture($"{look} one picked");
                var whole = hull.Spec;
                hull.Put(made.Parts[0].Place with { XM = made.Parts[0].Place.XM + 0.25 });
                Picture($"{look} one moved");
                Engine($"{look} one moved");
                hull.Put(made.Parts[0].Place with { XM = made.Parts[1].Place.XM, YM = made.Parts[1].Place.YM, ZM = made.Parts[1].Place.ZM });
                Picture($"{look} one in the way");
                Engine($"{look} one in the way");
                Set(whole with { FrontMm = whole.FrontMm + 7, SidesMm = whole.SidesMm + 3 });
                Picture($"{look} other armour");
                Engine($"{look} other armour");
                Set(whole);
                hull.Pick("");
                Picture($"{look} as before");
                Engine($"{look} as before");
            }
            if (folder != null)
                File.WriteAllLines(Path.Combine(folder, design + ".digests"), digests);
            if (Environment.GetEnvironmentVariable("GROUND_DESIGNER_COMPARE") is { } other)
                Assert.That(digests, Is.EqualTo(File.ReadAllLines(Path.Combine(other, design + ".digests"))));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}

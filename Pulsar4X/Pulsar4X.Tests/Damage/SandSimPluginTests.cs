using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using SDL3;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The SandSim damage engine as it ships: Pulsar4X/lib/SandSim copied to damage-engines/sandsim/ beside the tests (build/SandSim.props),
/// found by the real plugin search, loaded in its own context with its native C core, and resolving a real hit on a real ship.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SandSimPluginTests
{
    static readonly string PluginDir = Path.Combine(AppContext.BaseDirectory, "damage-engines", "sandsim");

    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    ShipDesign _design = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        var info = _faction.GetDataBlob<FactionInfoDB>();
        _design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).GetDataBlob<ColonyInfoDB>().PlanetEntity;
    }

    [TearDown]
    public void BackToSimple()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();
    }

    [Test]
    public void ThePackage_IsInDamageEngines_WithBothNativeCores()
    {
        Assert.That(Directory.Exists(PluginDir), Is.True, PluginDir);
        Assert.That(new FileInfo(PluginDir).LinkTarget, Is.Null, "a real folder, not a symlink to a dev build");
        foreach (string file in new[]
                 {
                     "Pulsar4X.Damage.SandSim.dll", "SandSim.Core.dll", "SandSim.Harness.dll", "PLUGIN_COMMIT",
                     "Data/pulsar-sandsim.json", "Data/sim.json", "Data/health.json",
                     "runtimes/linux-x64/native/libsandsim_c.so", "runtimes/linux-x64/native/libgomp.so.1", "runtimes/win-x64/native/sandsim_c.dll",
                 })
            Assert.That(File.Exists(Path.Combine(PluginDir, file)), Is.True, file);
        Assert.That(File.Exists(Path.Combine(PluginDir, "Pulsar4X.Damage.Abstractions.dll")), Is.False, "the host's contract is the only one");
        Assert.That(File.Exists(Path.Combine(PluginDir, "Data/materials.json")), Is.False, "SandSim's materials come from Pulsar's");
    }

    [Test]
    public void TheSearch_FindsSandSim_InItsOwnLoadContext()
    {
        var report = DamageEnginePluginLoader.LoadAll(new[] { DamageEnginePluginLoader.DefaultPluginsPath });
        Assert.That(report.Messages, Is.Empty);
        var plugin = report.Plugins.Single(p => p.EngineId == "sandsim");
        Assert.That(plugin.AssemblyPath, Is.EqualTo(Path.Combine(PluginDir, "Pulsar4X.Damage.SandSim.dll")));

        var shared = DamageEnginePluginLoader.Shared;
        Assert.That(shared.Plugins.Select(p => p.EngineId), Does.Contain("sandsim"), string.Join("; ", shared.Messages));
        Assert.That(_game.Damage.Registry.Engines.Select(e => e.Id), Does.Contain("sandsim"));

        var engine = _game.Damage.Registry.Create("sandsim", new DamageEngineContext(new System.Collections.Generic.Dictionary<string, string>(), 1, null));
        try
        {
            Assert.That(engine.Info.Id, Is.EqualTo("sandsim"));
            Assert.That(engine.Info.Has(DamageCaps.Kinetic | DamageCaps.Beam | DamageCaps.Replay), Is.True, engine.Info.Caps.ToString());
            Assert.That(System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(engine.GetType().Assembly), Is.InstanceOf<DamagePluginLoadContext>());
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
        }
    }

    [Test]
    public void ARealHit_IsResolvedBySandSim_WithAReplay_AndTheHostGoesBackToSimple()
    {
        Assume.That(RuntimeInformation.ProcessArchitecture, Is.EqualTo(Architecture.X64), "the package carries x64 native cores");
        _game.Settings.DamageEngineId = "sandsim";
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();

        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "SandSim Test");
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var hit = new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0), SourceId: "test-gun");
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { hit });

        Assert.That(applied.Result.EngineId, Is.EqualTo("sandsim"), applied.Result.Message + " | " + string.Join("; ", _game.Damage.PluginMessages));
        Assert.That(applied.Result.Status, Is.EqualTo(DamageStatus.Completed), applied.Result.Message);
        Assert.That(applied.ComponentsDamaged, Is.GreaterThan(0));
        Assert.That(applied.Result.Components, Is.Not.Empty);
        Assert.That(applied.Result.Components.All(c => c.NewHealth is >= 0f and <= 1f), Is.True);
        Assert.That(ship.GetDataBlob<ComponentInstancesDB>().AllComponents.Values.All(c => c.HealthPercent is >= 0f and <= 1f), Is.True);

        // A player's ship: the hit is in the Hit Replay viewer's store with SandSim's replay.
        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.EngineId, Is.EqualTo("sandsim"));
        Assert.That(record.Replay, Is.Not.Null);
        Assert.That(record.Replay!.Frames, Is.Not.Empty);
        Assert.That(record.Replay.Frames.All(f => f.HealthBySlot.Values.All(h => h is >= 0f and <= 1f)), Is.True);
        Assert.That(record.Replay.Frames.Select(f => f.TimeS), Is.Ordered);
        Assert.That(record.Replay.Moments.Count + record.Replay.Keyframes.Count + record.Replay.Tracks.Count, Is.GreaterThan(0));

        // What the Hit Replay viewer draws from: keyframe cell grids it can rasterize, and a path of the projectile.
        var keyframes = DamageReplayGridRaster.Ordered(record.Replay.Keyframes);
        Assert.That(keyframes, Is.Not.Empty, "SandSim records cell grids at Full detail");
        foreach (var keyframe in keyframes)
        {
            var pixels = DamageReplayGridRaster.Rasterize(keyframe, record.Scene.Materials);
            Assert.That(pixels.Length, Is.EqualTo(keyframe.Columns * keyframe.Rows).And.GreaterThan(0));
            Assert.That(pixels.Any(p => p != 0u), Is.True, "some cell is drawn");
        }

        // Switching back drops the SandSim engine instance; the next hit is the simple engine's.
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
        var next = _game.Damage.ResolveAndApply(ShipFactory.CreateShip(_design, _faction, _planet, "SandSim Test 2"), new DamageEvent[] { hit });
        Assert.That(next.Result.EngineId, Is.EqualTo(SimpleDamageEngine.EngineId));
    }

    void UseSandSim()
    {
        Assume.That(RuntimeInformation.ProcessArchitecture, Is.EqualTo(Architecture.X64), "the package carries x64 native cores");
        _game.Settings.DamageEngineId = "sandsim";
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();
    }

    [Test]
    public void SandSim_DeclaresBeam_AndResolvesABeamHitItself_NotSimple()
    {
        UseSandSim();
        Assert.That(File.ReadAllText(Path.Combine(PluginDir, "PLUGIN_COMMIT")), Does.Contain("version: 0.6.0"));

        var engine = _game.Damage.Registry.Create("sandsim", new DamageEngineContext(new System.Collections.Generic.Dictionary<string, string>(), 1, null));
        try
        {
            Assert.That(engine.Info.Has(DamageCaps.Beam), Is.True, "sandsim 0.3.0 declares DamageCaps.Beam: " + engine.Info.Caps);
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
        }

        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "SandSim Beam Test");
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var beam = new BeamHit(impact, 5e8, 1.0, 700, 0.05, SourceId: "test-laser");
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { beam });

        Assert.That(applied.Result.EngineId, Is.EqualTo("sandsim"), applied.Result.Message + " | " + string.Join("; ", _game.Damage.PluginMessages));
        Assert.That(applied.Result.Status, Is.EqualTo(DamageStatus.Completed), applied.Result.Message);
        Assert.That(applied.Result.Components.All(c => c.NewHealth is >= 0f and <= 1f), Is.True);

        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.EngineId, Is.EqualTo("sandsim"));
        Assert.That(record.Replay, Is.Not.Null, "the beam hit was captured with SandSim's replay");
    }

    /// <summary>
    /// SandSim 0.4.0 declares <see cref="DamageCaps.Blast"/> and resolves APHE <see cref="KineticHit.InternalBurst"/>
    /// and HESH contact <see cref="BlastHit"/> directly in SandSim rather than falling back to simple.
    /// </summary>
    [Test]
    public void SandSim040_DeclaresBlast_AndResolvesApheAndHeshItself_NotSimple()
    {
        UseSandSim();
        var engine = _game.Damage.Registry.Create("sandsim", new DamageEngineContext(new System.Collections.Generic.Dictionary<string, string>(), 1, null));
        try
        {
            Assert.That(engine.Info.Has(DamageCaps.Blast), Is.True, "SandSim 0.4.0 should declare DamageCaps.Blast");
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
        }

        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "SandSim APHE+HESH Test");
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var aphe = new KineticHit(impact, 20, new Vec3d(-3000, 0, 0), SourceId: "test-aphe") { InternalBurst = new InternalBurstSpec(2e7, 0.001, 100, 0.05, 1200) };
        var hesh = new BlastHit(impact, 3e7, 0, "test-hesh") { IsContact = true, PadRadiusM = 0.15 };
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { aphe, hesh });

        Assert.That(applied.Result.EngineId, Is.EqualTo("sandsim"), applied.Result.Message + " | " + string.Join("; ", _game.Damage.PluginMessages));
        Assert.That(applied.Result.Status, Is.EqualTo(DamageStatus.Completed), applied.Result.Message);
        Assert.That(applied.Result.Components.All(c => c.NewHealth is >= 0f and <= 1f), Is.True);

        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.EngineId, Is.EqualTo("sandsim"));
        Assert.That(record.Replay, Is.Not.Null, "the APHE+HESH batch was captured with SandSim's replay");
    }

    [Test]
    public void SandSim_FullReplay_HasKeyframesWithPhaseGasAndColourLayers()
    {
        UseSandSim();
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "SandSim Layers Test");
        Assert.That(_game.Damage.ShouldCaptureReplay(ship), Is.True, "a player's ship asks for ReplayDetail.Full");
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var hit = new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0), SourceId: "test-gun");
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { hit });
        Assert.That(applied.Result.EngineId, Is.EqualTo("sandsim"), applied.Result.Message);

        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.EngineId, Is.EqualTo("sandsim"));
        var keyframes = record.Replay!.Keyframes;
        Assert.That(keyframes, Is.Not.Empty);
        foreach (var k in keyframes)
        {
            int cells = k.Columns * k.Rows;
            Assert.That(k.CellPhase, Is.Not.Null.And.Length.EqualTo(cells), "CellPhase layer");
            Assert.That(k.CellGas, Is.Not.Null.And.Length.EqualTo(cells), "CellGas layer");
            Assert.That(k.CellColour, Is.Not.Null.And.Length.EqualTo(cells), "CellColour layer");
            Assert.That(k.CellGas!.All(g => g is >= 0f and <= 1f), Is.True, "gas is normalised");
            Assert.That(k.CellColour!.All(c => c <= 0xFFFFFFu), Is.True, "0xRRGGBB");
        }
        Assert.That(keyframes.Any(k => k.CellPhase!.Any(p => p == (byte)ReplayCellPhase.Solid)), Is.True, "solids are marked");
        Assert.That(keyframes.Any(k => k.CellColour!.Any(c => c != 0u)), Is.True, "the engine sends its own colours");
        Assert.That(DamageReplayGridRaster.HasGasData(keyframes), Is.True);
    }

    /// <summary>
    /// The Hit Replay viewer on a real SandSim hit. Its canvas was once blank: the grid texture was made on
    /// <c>GlobalUIState.SDLRendererPtr</c>, a second renderer SDL refuses for a window that already has one (so always zero),
    /// and no texture was ever made. Here every keyframe rasterizes to drawn cells that land on the canvas in the Whole, Impact
    /// and Follow views all through playback, and the texture made the viewer's way, on a window's own renderer, reads back
    /// the rasterized colours.
    /// </summary>
    [Test]
    public void ARealSandSimReplay_DrawsItsGridOnTheCanvas_InEveryView_WithATextureThatReadsBack()
    {
        UseSandSim();
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "SandSim Replay Canvas Test");
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0), SourceId: "test-gun") });
        Assert.That(applied.Result.EngineId, Is.EqualTo("sandsim"), applied.Result.Message);
        var record = _game.Damage.Replays.Snapshot().Single();
        var keyframes = DamageReplayGridRaster.Ordered(record.Replay!.Keyframes);
        Assert.That(keyframes.Count, Is.GreaterThan(1), "a grid to play and follow");
        Assert.That(record.Replay.Tracks.Any(t => t.TimesS.Count > 1), Is.True, "the projectile's track, drawn as a trail");

        // The grid is on the canvas: in every view, all through playback, some drawn cell's centre is inside it.
        var canvas = new ReplayCanvas(800, 400, Math.Max(record.Scene.WidthM, 1e-3), Math.Max(record.Scene.HeightM, 1e-3));
        var followTrack = ReplayView.FollowTrack(keyframes, Vec2d.Zero);
        var damaged = ReplayView.DamagedCells(keyframes);
        Assert.That(damaged, Is.Not.Null, "the hit changed some cells");
        var impactView = ReplayView.Frame(canvas, damaged!.Value, ReplayView.FrameMargin, ReplayView.CellSize(keyframes[0]));
        double t0 = keyframes[0].TimeS, spanS = keyframes[^1].TimeS - t0;
        Assert.That(spanS, Is.GreaterThan(0));
        for (double step = 0; step <= keyframes.Count - 1; step += 0.25)
        {
            var k = keyframes[(int)step];
            var pixels = DamageReplayGridRaster.Rasterize(k, record.Scene.Materials);
            double progress = (DamageReplayGridRaster.TimeAt(keyframes, step) - t0) / spanS;
            var follow = ReplayView.Follow(followTrack, step, progress, ReplayView.DefaultCloseness);
            foreach (var (name, view) in new[] { ("whole", ReplayView.Whole), ("impact", impactView), ("follow", follow) })
            {
                var g = view.GridScreenRect(canvas, k.BoundsM);
                Assert.That(g.X1 > 0 && g.X0 < canvas.Width && g.Y1 > 0 && g.Y0 < canvas.Height, Is.True, $"{name} at step {step}: grid {g} is off the canvas");
                Assert.That(DrawnCellsOnCanvas(view, canvas, k, pixels), Is.GreaterThan(0), $"{name} at step {step} ({view}) shows no drawn cell");
            }
        }

        // The texture, on a headless window's own renderer the way the viewer makes it. The dummy video driver with the
        // software renderer: the offscreen driver crashes the test host when it exits.
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, texture = IntPtr.Zero;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("replay", 64, 64, 0, out window, out renderer), Is.True, SDL.GetError());
            Assert.That(SDL.CreateRenderer(window, null), Is.EqualTo(IntPtr.Zero), "a window takes one renderer: a second is refused");

            var last = keyframes[^1];
            var pixels = DamageReplayGridRaster.Rasterize(last, record.Scene.Materials);
            Assert.That(DamageReplayWindow.CreateGridTexture(IntPtr.Zero, pixels, last.Columns, last.Rows), Is.EqualTo(IntPtr.Zero));
            texture = DamageReplayWindow.CreateGridTexture(renderer, pixels, last.Columns, last.Rows);
            Assert.That(texture, Is.Not.EqualTo(IntPtr.Zero), SDL.GetError());

            // One opaque cell drawn 8x8 on black reads back as its rasterized colour, channels in order.
            int cell = Array.FindIndex(pixels, p => (p & 0xFF) == 0xFF && (p >> 24) != ((p >> 8) & 0xFF));
            Assert.That(cell, Is.GreaterThanOrEqualTo(0), "an opaque cell whose red and blue differ");
            SDL.SetRenderDrawColor(renderer, 0, 0, 0, 255);
            SDL.RenderClear(renderer);
            var src = new SDL.FRect { X = cell % last.Columns, Y = cell / last.Columns, W = 1, H = 1 };
            var dst = new SDL.FRect { X = 0, Y = 0, W = 8, H = 8 };
            Assert.That(SDL.RenderTexture(renderer, texture, src, dst), Is.True, SDL.GetError());
            var surface = SDL.RenderReadPixels(renderer, null);
            Assert.That(surface, Is.Not.EqualTo(IntPtr.Zero), SDL.GetError());
            try
            {
                Assert.That(SDL.ReadSurfacePixel(surface, 4, 4, out byte red, out byte green, out byte blue, out _), Is.True, SDL.GetError());
                uint p = pixels[cell];
                Assert.That((red, green, blue), Is.EqualTo(((byte)(p >> 24), (byte)(p >> 16), (byte)(p >> 8))), $"cell {cell} pixel {p:X8}");
            }
            finally
            {
                SDL.DestroySurface(surface);
            }
        }
        finally
        {
            if (texture != IntPtr.Zero)
                SDL.DestroyTexture(texture);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
        }
    }

    /// <summary>How many of <paramref name="k"/>'s drawn (not transparent) cells have their centre on the canvas in <paramref name="view"/>.</summary>
    static int DrawnCellsOnCanvas(ReplayView view, ReplayCanvas canvas, ReplayKeyframe k, uint[] pixels)
    {
        int count = 0;
        for (int row = 0; row < k.Rows; row++)
            for (int col = 0; col < k.Columns; col++)
            {
                if ((pixels[row * k.Columns + col] & 0xFF) == 0)
                    continue;
                var c = ReplayView.CellRect(k, col, row).Center;
                var (x, y) = view.ToScreen(canvas, c.X, c.Y);
                if (x >= 0 && x <= canvas.Width && y >= 0 && y <= canvas.Height)
                    count++;
            }
        return count;
    }
}

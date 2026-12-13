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
                     "Data/materials.json", "Data/reactions.json", "Data/sim.json", "Data/health.json",
                     "runtimes/linux-x64/native/libsandsim_c.so", "runtimes/linux-x64/native/libgomp.so.1", "runtimes/win-x64/native/sandsim_c.dll",
                 })
            Assert.That(File.Exists(Path.Combine(PluginDir, file)), Is.True, file);
        Assert.That(File.Exists(Path.Combine(PluginDir, "Pulsar4X.Damage.Abstractions.dll")), Is.False, "the host's contract is the only one");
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
        Assert.That(File.ReadAllText(Path.Combine(PluginDir, "PLUGIN_COMMIT")), Does.Contain("version: 0.3.0"));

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
    /// The 0.3.0 package was built before <see cref="KineticHit.InternalBurst"/> and the contact members of
    /// <see cref="BlastHit"/>; it still loads and resolves against these abstractions. Without <see cref="DamageCaps.Blast"/>
    /// it is never handed an APHE penetrator (which would lose its burst) or a HESH blast: the simple engine takes those,
    /// and a plain hit in the same batch stays with SandSim.
    /// </summary>
    [Test]
    public void SandSim030_WithoutBlast_LeavesApheBurstsAndContactBlastsToSimple()
    {
        UseSandSim();
        var engine = _game.Damage.Registry.Create("sandsim", new DamageEngineContext(new System.Collections.Generic.Dictionary<string, string>(), 1, null));
        bool hasBlast;
        try
        {
            hasBlast = engine.Info.Has(DamageCaps.Blast);
        }
        finally
        {
            (engine as IDisposable)?.Dispose();
        }
        Assume.That(hasBlast, Is.False, "a sandsim that declares Blast resolves bursts itself");

        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "SandSim APHE Test");
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
        var aphe = new KineticHit(impact, 20, new Vec3d(-3000, 0, 0), SourceId: "test-aphe") { InternalBurst = new InternalBurstSpec(2e7, 0.001, 100, 0.05, 1200) };
        var hesh = new BlastHit(impact, 3e7, 0, "test-hesh") { IsContact = true, PadRadiusM = 0.15 };
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { aphe, hesh });
        Assert.That(applied.Result.EngineId, Is.EqualTo(SimpleDamageEngine.EngineId), applied.Result.Message);
        Assert.That(applied.ComponentsDamaged, Is.GreaterThan(0));

        var plain = new KineticHit(impact, 0.5, new Vec3d(-15000, 0, 0), SourceId: "test-gun");
        var mixed = _game.Damage.ResolveAndApply(ShipFactory.CreateShip(_design, _faction, _planet, "SandSim Mixed Test"), new DamageEvent[] { plain, aphe });
        Assert.That(mixed.Result.EngineId, Is.EqualTo("sandsim+simple"), mixed.Result.Message + " | " + string.Join("; ", _game.Damage.PluginMessages));
        Assert.That(mixed.Result.Status, Is.EqualTo(DamageStatus.Completed), mixed.Result.Message);
        Assert.That(mixed.ComponentsDamaged, Is.GreaterThan(0));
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
}

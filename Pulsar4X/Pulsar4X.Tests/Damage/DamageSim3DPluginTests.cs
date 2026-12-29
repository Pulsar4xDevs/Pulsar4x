using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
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
/// The DamageSim3D damage engine as it ships: Pulsar4X/lib/DamageSim3D copied to damage-engines/damagesim3d/ beside the tests
/// (build/DamageSim3D.props), found by the real plugin search, loaded in its own context, and resolving real hits on a real ship,
/// its state kept on the ship between hits.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DamageSim3DPluginTests
{
    const string EngineId = "damagesim3d";
    static readonly string PluginDir = Path.Combine(AppContext.BaseDirectory, "damage-engines", "damagesim3d");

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
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
    }

    [TearDown]
    public void BackToSimple()
    {
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Settings.DetailedDamageHitsPerStep = Pulsar4X.Engine.GameSettings.DefaultDetailedDamageHitsPerStep;
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();
    }

    /// <summary>DamageSim3D is the only damage engine: a saved "sandsim" (SandSim is removed) reads as the default for ships and
    /// bodies alike, the player picks neither it nor simple, and the colony impact section asks for DamageSim3D; gas and fire are on
    /// in every fight by default.</summary>
    [Test]
    public void DamageSim3D_IsTheOnlyEngine_ASavedSandSimReadsAsIt_AndGasIsOn()
    {
        Assert.That(DamageEngineRegistry.DefaultEngineId, Is.EqualTo(EngineId));
        Assert.That(DamageEngineRegistry.ShipEngineId(DamageEngineRegistry.RetiredEngineId), Is.EqualTo(EngineId));
        Assert.That(DamageEngineRegistry.ShipEngineId(""), Is.EqualTo(EngineId));
        Assert.That(DamageEngineRegistry.ShipEngineId(SimpleDamageEngine.EngineId), Is.EqualTo(SimpleDamageEngine.EngineId));
        Assert.That(DamageEngineRegistry.IsPlayerChoice(EngineId), Is.True);
        Assert.That(DamageEngineRegistry.IsPlayerChoice(DamageEngineRegistry.RetiredEngineId), Is.False);
        Assert.That(DamageEngineRegistry.IsPlayerChoice(SimpleDamageEngine.EngineId), Is.False);
        Assert.That(new Pulsar4X.Engine.GameSettings().GasAndFireInNpcOnlyCombat, Is.True);
        Assert.That(new Pulsar4X.Colonies.Impact.ColonyImpactOptions().SectionEngineId, Is.EqualTo(EngineId));
        Assert.That(_game.Damage.Registry.Engines.Select(e => e.Id), Has.None.EqualTo(DamageEngineRegistry.RetiredEngineId), "no SandSim plugin is shipped");

        _game.Settings.DamageEngineId = DamageEngineRegistry.RetiredEngineId;
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "DamageSim3D Chain");
        Assert.That(_game.Damage.EngineIdFor(ship, null), Is.EqualTo(EngineId));
        Assert.That(_game.Damage.GasOffFor(ship, null), Is.False);
    }

    /// <summary>All-in-3d phase A: past the step's detailed budget, the rest of the queued hits use the simple fast path, in queue order.</summary>
    [Test]
    public void HitsPastTheStepsBudget_UseSimple()
    {
        _game.Settings.DamageEngineId = EngineId;
        _game.Settings.DamageEngineOptions["ds3d.gas"] = "false";
        _game.Settings.DetailedDamageHitsPerStep = 1;
        _game.Damage.ResetEngines();
        var ships = Enumerable.Range(0, 3).Select(i => ShipFactory.CreateShip(_design, _faction, _planet, $"Budget {i}")).ToList();
        var engines = new string[3];
        var queue = _game.Damage.BeginQueue();
        for (int i = 0; i < ships.Count; i++)
        {
            int n = i;
            var facing = ShipFacing.GetFacing(ships[i], ships[i].StarSysDateTime);
            queue.Add(ships[i], new DamageEvent[] { new KineticHit(facing.ImpactFrom(new Vector3(0, 1, 0)), 0.05, new Vec3d(0, -3000, 0)) },
                null, "budget", a => engines[n] = a.Result.EngineId);
        }
        queue.ResolveAll();
        Assert.That(engines, Is.EqualTo(new[] { EngineId, SimpleDamageEngine.EngineId, SimpleDamageEngine.EngineId }));
    }

    [Test]
    public void ThePackage_IsFound_AndLoadedInItsOwnContext()
    {
        Assert.That(File.Exists(Path.Combine(PluginDir, "Pulsar4X.Damage.DamageSim3D.dll")), Is.True, PluginDir);
        Assert.That(File.Exists(Path.Combine(PluginDir, "DamageSim3D.Core.dll")), Is.True);
        Assert.That(File.Exists(Path.Combine(PluginDir, "Pulsar4X.Damage.Abstractions.dll")), Is.False, "the host's contract is the only one");

        var report = DamageEnginePluginLoader.LoadAll(new[] { DamageEnginePluginLoader.DefaultPluginsPath });
        Assert.That(report.Messages, Is.Empty);
        var plugin = report.Plugins.Single(p => p.EngineId == EngineId);
        Assert.That(plugin.AssemblyPath, Is.EqualTo(Path.Combine(PluginDir, "Pulsar4X.Damage.DamageSim3D.dll")));
        Assert.That(_game.Damage.Registry.Engines.Select(e => e.Id), Does.Contain(EngineId), "listed in the Settings window's Damage Engine picker");

        var engine = _game.Damage.Registry.Create(EngineId, new DamageEngineContext(new System.Collections.Generic.Dictionary<string, string>(), 1, null));
        Assert.That(engine.Info.Has(DamageCaps.Kinetic | DamageCaps.Beam | DamageCaps.Blast | DamageCaps.StateBlob | DamageCaps.Replay), Is.True,
            engine.Info.Caps.ToString());
        Assert.That(System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(engine.GetType().Assembly), Is.InstanceOf<DamagePluginLoadContext>());
    }

    /// <summary>A ship that a hit does not wreck: a spare bridge and power supply off the design's layout stand in for any the hit
    /// takes (a ship loses its last bridge or all its power and is wrecked, docs/plans/wrecks-salvage-spec.md).</summary>
    Entity ShipThatOutlivesAHit(string name)
    {
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, name);
        foreach (var spare in _design.Components.Select(c => c.design).Where(d => ShipCrew.IsBridge(d) || Pulsar4X.Salvage.Wrecks.IsPowerSupply(d)))
            ship.AddComponent(new ComponentInstance(spare));
        return ship;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RealHits_AreResolvedByDamageSim3D_AndItsStateIsKeptOnTheShip(bool gas)
    {
        _game.Settings.DamageEngineId = EngineId;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        if (!gas)
            _game.Settings.DamageEngineOptions["ds3d.gas"] = "false";
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();

        var ship = ShipThatOutlivesAHit("DamageSim3D Test");
        var facing = ShipFacing.GetFacing(ship, ship.StarSysDateTime);
        var fromPort = facing.ImpactFrom(new Vector3(0, 1, 0));
        var fromFore = facing.ImpactFrom(new Vector3(1, 0, 0));
        var batches = new[]
        {
            ("kinetic", new DamageEvent[] { new KineticHit(fromPort, 0.5, new Vec3d(0, -15000, 0), SourceId: "test-gun") }),
            ("beam", new DamageEvent[] { new BeamHit(fromFore, 5e8, 1.0, 700, 0.05, SourceId: "test-laser") }),
            ("blast", new DamageEvent[] { new BlastHit(fromPort, 3e8, 1, "test-missile") }),
        };
        var timings = new System.Collections.Generic.List<string>();
        int hurt = 0;
        foreach (var (name, events) in batches)
        {
            var watch = Stopwatch.StartNew();
            var applied = _game.Damage.ResolveAndApply(ship, events);
            timings.Add($"{name} {watch.Elapsed.TotalMilliseconds:F1} ms");
            hurt += applied.ComponentsDamaged + applied.ComponentsDestroyed;
            Assert.That(applied.Result.EngineId, Is.EqualTo(EngineId), applied.Result.Message + " | " + string.Join("; ", _game.Damage.PluginMessages));
            Assert.That(applied.Result.Status, Is.EqualTo(DamageStatus.Completed), applied.Result.Message);
            Assert.That(applied.Result.Components.All(c => c.NewHealth is >= 0f and <= 1f && c.NewHealth <= c.PriorHealth), Is.True);
            if (!ship.TryGetDataBlob<ShipDamageStateDB>(out var shipDamageStateDB)) throw new KeyNotFoundException(nameof(ShipDamageStateDB));
            Assert.That(shipDamageStateDB.EngineId, Is.EqualTo(EngineId), $"{name}: the engine's blob is kept on the ship");
            if (!ship.TryGetDataBlob<ShipDamageStateDB>(out var shipShipDamageStateDB)) throw new KeyNotFoundException(nameof(ShipDamageStateDB));
            Assert.That(shipShipDamageStateDB.EngineBlob, Is.Not.Null.And.Not.Empty);
        }
        TestContext.Progress.WriteLine($"DamageSim3D gas={gas} on '{_design.Name}': " + string.Join(", ", timings));
        // Counted from the applications: a destroyed component leaves the ship, so the survivors alone may show nothing.
        Assert.That(hurt, Is.GreaterThan(0), "the hits did damage");

        var record = _game.Damage.Replays.Snapshot().Last();
        Assert.That(record.EngineId, Is.EqualTo(EngineId));
        Assert.That(record.Replay, Is.Not.Null);
        Assert.That(record.Replay!.Moments, Is.Not.Empty);
        Assert.That(record.Replay.Model!.Modules.Any(m => m.Solids?.Any(s => s.Solid.ZoneId != null) == true), Is.True, "the replay draws the parts as their figures (ShipPartFigures)");
    }

    [Test]
    public void TheDevTestHit_GivesTheXRayItsModelShotsAndModules_AndLeavesTheShipAlone()
    {
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "DamageSim3D X-ray");
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var before = componentInstancesDB.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent);

        var record = DamageSim3DTestHit.Run(_game, ship, -3, out string? problem);
        Assert.That(problem, Is.Null);
        var replay = record!.Replay!;
        Assert.That(record.EngineId, Is.EqualTo(EngineId));
        Assert.That(replay.Model, Is.Not.Null, "contract 1.5.0 records cross the plugin boundary");
        // Its modules are the ship's parts and its structural supports.
        Assert.That(replay.Model!.Modules.Select(m => m.SlotId).Where(id => !ShipSupports.IsSupportSlot(id)), Is.SubsetOf((ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB) ? shipComponentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Keys));
        Assert.That(replay.Shots!.Count, Is.EqualTo(3));
        Assert.That(replay.Shots.Count(s => s.FirstImpact != null), Is.GreaterThan(0), string.Join(", ", replay.Shots.Select(s => s.Verdict)));
        Assert.That(replay.Modules!.Count, Is.EqualTo(replay.Model.Modules.Count));
        Assert.That(replay.Modules.Any(m => m.HpAfter < m.HpBefore), Is.True, "the hits did damage");
        Assert.That(replay.Frames.SelectMany(f => f.Rays ?? Array.Empty<ReplayRay>()).All(r => r.Kind != null), Is.True);
        Assert.That(record.Slots.Any(s => s.HealthAfter < 1f), Is.True);

        TestContext.Progress.WriteLine($"X-ray test hit on '{_design.Name}': {replay.Model.Plates.Count} plates, {replay.Model.Modules.Count} modules, "
                                       + $"{replay.Frames.Count} frames, verdicts {string.Join(", ", replay.Shots.Select(s => s.Verdict))}, "
                                       + $"events {string.Join(", ", replay.Shots.SelectMany(s => s.Events).GroupBy(e => e.Kind).Select(g => $"{g.Key} {g.Count()}"))}");

        // The renderer draws it.
        var camera = new XRayCamera();
        camera.Frame(replay.Model);
        camera.Update(System.Numerics.Vector2.Zero, new System.Numerics.Vector2(800, 600));
        var renderer = new XRayRenderer();
        renderer.Build(camera, replay, XRayRenderer.EndTime(replay), new XRayOptions());
        Assert.That(renderer.Triangles.Count, Is.GreaterThan(replay.Model.Plates.Count / 2));

        // Nothing was applied.
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB2)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB2.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent), Is.EqualTo(before));
        Assert.That(ship.TryGetDataBlob<ShipDamageStateDB>(out var state) && state.EngineBlob != null, Is.False);
        Assert.That(_game.Damage.Replays.Count, Is.Zero);
    }

    [Test]
    public void AHoledShip_IsBroughtUpToDate_ByAnEmptyBatch_UntilItSettles()
    {
        _game.Settings.DamageEngineId = EngineId;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();

        var ship = ShipThatOutlivesAHit("DamageSim3D Elapsed");
        Assert.That(_game.Damage.BringUpToDate(ship), Is.Null, "nothing saved yet: nothing to bring up to date");
        var facing = ShipFacing.GetFacing(ship, ship.StarSysDateTime);
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { new KineticHit(facing.ImpactFrom(new Vector3(0, 1, 0)), 0.5, new Vec3d(0, -15000, 0)) });
        Assert.That(applied.Result.EngineId, Is.EqualTo(EngineId), applied.Result.Message);
        Assert.That(File.Exists(Path.Combine(PluginDir, "Data", "pulsar-materials.json")), Is.False, "Pulsar's materials come from the scene, not a file");

        if (!ship.TryGetDataBlob<ShipDamageStateDB>(out var saved)) throw new KeyNotFoundException(nameof(ShipDamageStateDB));
        if (!saved.ChangesOverTime)
            Assert.Ignore("the hit left nothing venting or burning");
        var again = _game.Damage.BringUpToDate(ship);
        Assert.That(again, Is.Not.Null, "an empty batch at the ship's time");
        Assert.That(again!.Result.EngineId, Is.EqualTo(EngineId));
        Assert.That(again.Result.Status, Is.EqualTo(DamageStatus.Completed), again.Result.Message);
        if (!ship.TryGetDataBlob<ShipDamageStateDB>(out var shipDamageStateDB)) throw new KeyNotFoundException(nameof(ShipDamageStateDB));
        Assert.That(shipDamageStateDB.EngineId, Is.EqualTo(EngineId), "the state is saved again");
        Assert.That(_game.Damage.BringUpToDate(_faction.Id), Is.LessThanOrEqualTo(1));
    }

    /// <summary>
    /// Contract 1.8.0 with DamageSim3D 6e75361: a hit only lights a metal fire, and the structure burns over game time (with the gas
    /// simulation off, at the normal-air rate). The empty batch Pulsar sends later reports what burned; Pulsar counts it and
    /// leaves the ship's mass alone (all-in-3d phase A: fire does not remove mass).
    /// </summary>
    [Test]
    public void AMetalFire_BurnsOverGameTime_AndTheShipKeepsItsDryMass()
    {
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "DamageSim3D Metal Fire");
        var scene = ShipSceneBuilder.Build(ship);
        var engine = _game.Damage.Registry.Create(EngineId, new DamageEngineContext(
            new System.Collections.Generic.Dictionary<string, string> { ["ds3d.gas"] = "false" }, 1, null));
        var facing = ShipFacing.GetFacing(ship, ship.StarSysDateTime);
        double length = DamageReplayRecord.SnapshotOf(scene).WidthM;
        // Heavy slugs from port along the hull, enough to light whatever metal structure the design has.
        var hits = Enumerable.Range(0, 12).Select(i => (DamageEvent)new KineticHit(
            new ImpactGeometry(null, new Vec3d(-length / 2 + length * (i + 0.5) / 12, 1000, 0), new Vec3d(0, -1, 0)), 2, new Vec3d(0, -8000, 0))).ToArray();
        var t0 = ship.StarSysDateTime;
        DamageResult hit;
        Pulsar4X.Damage.Abstractions.ShipDamageState state;
        using (var prepared = engine.PrepareScene(scene, null))
        {
            hit = engine.Resolve(prepared, new DamageBatch("metal", 1, hits, t0), new DamageBudget(Replay: new ReplayBudget(ReplayDetail.Full)));
            state = engine.CaptureState(prepared)!;
        }
        var lit = hit.Replay!.Shots!.SelectMany(s => s.Events).Where(e => e.Kind == "MetalFire").ToList();
        TestContext.Progress.WriteLine($"'{_design.Name}': {lit.Count} metal fires lit ({string.Join(", ", lit.Select(e => e.SlotId))}); "
                                       + $"structure lost at the hit {hit.StructureLost?.Sum(l => l.LostKg) ?? 0:0} kg");
        if (lit.Count == 0)
            Assert.Ignore("the design has no burnable metal structure where the hits landed");
        Assert.That(hit.StructureLost, Is.Null, "nothing burns at the hit");
        Assert.That(state.ChangesOverTime, Is.True, "with the gas sim off, only the metal fire changes the ship over time");
        var health = new System.Collections.Generic.Dictionary<string, float>(state.HealthBySlot);
        foreach (var c in hit.Components)
            health[c.SlotId] = c.NewHealth;
        state = state with { HealthBySlot = health };

        if (!ship.TryGetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.MassVolumeDB));
        double dry = mass.MassDry, total = mass.MassTotal;
        DamageResult later;
        using (var prepared = engine.PrepareScene(scene, state))
            later = engine.Resolve(prepared, new DamageBatch("metal", 2, Array.Empty<DamageEvent>(), t0.AddHours(1)), DamageBudget.Unlimited);
        double burned = later.StructureLost?.Sum(l => l.LostKg) ?? 0;
        TestContext.Progress.WriteLine($"an hour later: {burned:0.0} kg burned ({string.Join(", ", later.StructureLost?.Select(l => $"{l.SlotId} {l.MaterialKey} {l.LostKg:0.0}") ?? Array.Empty<string>())})");
        Assert.That(burned, Is.GreaterThan(0));

        var applied = DamageResultApplier.Apply(ship, later);
        Assert.That(applied.StructureLostKg, Is.EqualTo(burned).Within(1e-6));
        Assert.That(mass.MassDry, Is.EqualTo(dry), "fire does not take mass off the ship");
        Assert.That(mass.MassTotal, Is.EqualTo(total).Within(1e-3));
    }
}

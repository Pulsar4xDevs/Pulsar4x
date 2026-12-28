using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Hits queued in a <see cref="DamageQueue"/> resolve different ships at once (MaxConcurrentShipResolves) with the same
/// outcome as one at a time; and the damage auto-tuner measures this machine and saves its profile.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DamageParallelResolveTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    ShipDesign _design = null!;
    DamageTuningProfile? _savedProfile;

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
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
    }

    [SetUp]
    public void NoProfile()
    {
        _savedProfile = DamageService.MachineProfile;
        DamageService.MachineProfile = null;
        _game.Settings.EnforceSingleThread = false;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Settings.DamageEngineThreads = 1;
    }

    [TearDown]
    public void Restore()
    {
        DamageService.MachineProfile = _savedProfile;
        _game.Settings.EnforceSingleThread = true;
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Settings.DamageEngineThreads = 0;
        _game.Settings.MaxConcurrentShipResolves = 0;
        _game.Damage.ResetEngines();
        _game.Damage.Replays.Clear();
    }

    /// <summary>A hard kinetic hit from <paramref name="direction"/> (game frame), as SandSimPluginTests uses.</summary>
    static KineticHit Hit(Entity ship, Vector3 direction, double massKg = 0.5)
    {
        var impact = ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(direction);
        return new KineticHit(impact, massKg, new Vec3d(-15000, 0, 0), SourceId: "test-gun");
    }

    /// <summary>
    /// New ships of one design, each hit twice (bow, then side) through one queue at <paramref name="concurrency"/>, from the
    /// same system RNG state. Returns every ship's health by slot, armour plates and whether it survived, and the
    /// applications in the order the queue reported them.
    /// </summary>
    List<string> Run(string engineId, int ships, int concurrency)
    {
        _game.Settings.DamageEngineId = engineId;
        _game.Settings.MaxConcurrentShipResolves = concurrency;
        _game.Damage.ResetEngines();

        var targets = Enumerable.Range(0, ships).Select(i => ShipFactory.CreateShip(_design, _faction, _planet, $"Parallel {i}")).ToList();
        targets[0].Manager!.RNG = new Random(4242);
        var queue = _game.Damage.BeginQueue();
        var reported = new List<string>();
        foreach (var direction in new[] { new Vector3(1, 0, 0), new Vector3(0, 1, 0) })
            for (int i = 0; i < targets.Count; i++)
            {
                int index = i;
                queue.Add(targets[i], new DamageEvent[] { Hit(targets[i], direction) }, null, "test-gun", a =>
                    reported.Add($"ship {index}: {a.Result.EngineId} {a.Result.Status} damaged {a.ComponentsDamaged} disabled {a.ComponentsDisabled} destroyed {a.ComponentsDestroyed} gone {a.ShipDestroyed}"));
            }
        queue.ResolveAll();

        var outcome = new List<string>(reported);
        for (int i = 0; i < targets.Count; i++)
        {
            var ship = targets[i];
            if (!ship.IsValid || !ship.TryGetDataBlob<ComponentInstancesDB>(out var parts))
            {
                outcome.Add($"ship {i}: destroyed");
                continue;
            }
            outcome.AddRange(parts.BySlot.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"ship {i} {kv.Key}: {kv.Value.HealthPercent:R}"));
            if (ship.TryGetDataBlob<ShipArmorDamageDB>(out var armor))
                outcome.AddRange(armor.PlateHealth.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"ship {i} {kv.Key}: {kv.Value:R}"));
        }
        foreach (var ship in targets.Where(s => s.IsValid))
            ShipFactory.DestroyShip(ship);
        return outcome;
    }

    /// <summary>SandSim left the ship chain (all-in-3d phase A); DamageSim3D, the ship engine, gives the same damage at any concurrency.</summary>
    [Test]
    public void DamageSim3D_ResolvingShipsAtOnce_GivesTheSameDamageAsOneAtATime()
    {
        Assume.That(RuntimeInformation.ProcessArchitecture, Is.EqualTo(Architecture.X64), "the package carries x64 native cores");
        Assume.That(_game.Damage.Registry.Engines.Any(e => e.Id == DamageEngineRegistry.DamageSim3DEngineId), "the DamageSim3D plugin is present");

        var one = Run(DamageEngineRegistry.DamageSim3DEngineId, ships: 3, concurrency: 1);
        var several = Run(DamageEngineRegistry.DamageSim3DEngineId, ships: 3, concurrency: 3);
        TestContext.Out.WriteLine(string.Join("\n", one.Take(6)));
        Assert.That(one.Count(l => l.Contains(": damagesim3d Completed")), Is.EqualTo(6), "every hit resolved by DamageSim3D:\n" + string.Join("\n", one.Take(6)));
        Assert.That(one.Any(l => l.Contains("damaged ") && !l.Contains("damaged 0")), Is.True, "the hits did damage");
        Assert.That(several, Is.EqualTo(one));
    }

    [Test]
    public void Simple_ResolvingShipsAtOnce_GivesTheSameDamageAsOneAtATime()
    {
        var one = Run(SimpleDamageEngine.EngineId, ships: 4, concurrency: 1);
        var several = Run(SimpleDamageEngine.EngineId, ships: 4, concurrency: 4);
        Assert.That(one.Any(l => l.Contains("damaged ") && !l.Contains("damaged 0")), Is.True, "the hits did damage");
        Assert.That(several, Is.EqualTo(one));
    }

    /// <summary>An engine that destroys every slot of the ship it hits.</summary>
    sealed class WreckerFactory : IDamageEngineFactory
    {
        public const string Id = "wrecker-test";
        public DamageEngineInfo Info { get; } = new(Id, "1", "Wrecker (test)", DamageCaps.Kinetic | DamageCaps.Deterministic, DamageCost.Instant);
        public IDamageEngine Create(DamageEngineContext context) => new Wrecker(Info);
    }

    sealed class Wrecker : IDamageEngine
    {
        sealed record Scene(ShipScene Ship) : IDamageScene
        {
            public string SceneHash => Ship.SceneHash;
            public void Dispose() { }
        }

        public Wrecker(DamageEngineInfo info) => Info = info;
        public DamageEngineInfo Info { get; }
        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => new Scene(scene);
        public ShipDamageState? CaptureState(IDamageScene scene) => null;
        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget)
            => DamageResult.Empty(Info.Id) with
            {
                Components = ((Scene)scene).Ship.Slices.SelectMany(s => s.Blocks).Select(b => b.SlotId).Distinct()
                    .Select(slot => new ComponentDamage(slot, 1f, 0f, true)).ToList(),
            };
    }

    [Test]
    public void AHitOnAShipAnEarlierHitDestroyed_IsDropped_AndItsCallerIsNotTold()
    {
        if (!_game.Damage.Registry.TryGet(WreckerFactory.Id, out _))
            _game.Damage.Registry.Register(new WreckerFactory());
        _game.Settings.DamageEngineId = WreckerFactory.Id;
        _game.Settings.MaxConcurrentShipResolves = 4;
        _game.Damage.ResetEngines();
        var ship = ShipFactory.CreateShip(_design, _faction, _planet, "Doomed");
        var other = ShipFactory.CreateShip(_design, _faction, _planet, "Bystander");

        var told = new List<string>();
        var queue = _game.Damage.BeginQueue();
        queue.Add(ship, new DamageEvent[] { Hit(ship, new Vector3(1, 0, 0)) }, null, "test", a => told.Add($"first gone {a.ShipDestroyed}"));
        queue.Add(ship, new DamageEvent[] { Hit(ship, new Vector3(1, 0, 0)) }, null, "test", _ => told.Add("second"));
        queue.Add(other, new DamageEvent[] { Hit(other, new Vector3(1, 0, 0)) }, null, "test", _ => told.Add("bystander"));
        queue.ResolveAll();

        Assert.That(ship.IsValid, Is.False, "the first hit destroyed the ship");
        Assert.That(told, Is.EqualTo(new[] { "first gone True", "bystander" }), "the bystander is wrecked too, but it was a ship when its hit came");
        Assert.That(other.IsValid, Is.False);
    }

    [Test]
    public void AutoTuner_MeasuresThisMachineQuickly_AndItsProfileRoundTrips()
    {
        var registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(registry);
        string engineId = DamageEngineRegistry.DefaultEngineId;

        var watch = Stopwatch.StartNew();
        var profile = DamageEngineAutoTuner.Run(registry, engineId, DamageMaterials.Library(_game.StartingGameData));
        watch.Stop();
        TestContext.Out.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(profile, Newtonsoft.Json.Formatting.Indented));
        TestContext.Out.WriteLine(profile.Summary);

        int cores = Math.Max(1, Environment.ProcessorCount);
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)));
        Assert.That(profile.EngineId, Is.EqualTo(engineId));
        Assert.That(profile.MatchesThisMachine(), Is.True);
        Assert.That(profile.ThreadsPerHit, Is.InRange(1, cores));
        Assert.That(profile.MaxConcurrentShips, Is.InRange(1, cores));
        Assert.That(profile.MsPerHit, Is.GreaterThan(0));
        Assert.That(profile.Threads.Select(t => t.Threads), Does.Contain(1).And.Contain(Math.Min(2, cores)));
        Assert.That(profile.Ships.Select(s => s.Ships), Does.Contain(1));
        Assert.That(profile.Threads.All(t => t.MsPerHit > 0) && profile.Ships.All(s => s.HitsPerSecond > 0), Is.True);

        string folder = Path.Combine(Path.GetTempPath(), "pulsar4x-autotune-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(folder, DamageTuningProfile.FileName);
            profile.Save(path);
            var loaded = DamageTuningProfile.Load(path);
            Assert.That(loaded, Is.Not.Null);
            Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(loaded), Is.EqualTo(Newtonsoft.Json.JsonConvert.SerializeObject(profile)));
            Assert.That(loaded!.MatchesThisMachine(), Is.True);
            Assert.That(DamageService.ResolveEffectiveThreads(0, false, loaded), Is.EqualTo(profile.ThreadsPerHit));
            Assert.That(DamageService.ResolveConcurrentShips(0, false, loaded), Is.EqualTo(profile.MaxConcurrentShips));
            Assert.That(DamageTuningProfile.Load(Path.Combine(folder, "missing.json")), Is.Null);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}

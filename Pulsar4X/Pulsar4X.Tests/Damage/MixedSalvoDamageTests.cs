using System;
using System.Collections.Generic;
using System.Linq;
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

/// <summary>Mixed salvos on an engine that only handles some hit types: supported runs go to it, the rest to simple.</summary>
[TestFixture]
[NonParallelizable]
public class MixedSalvoDamageTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    ShipDesign _design = null!;
    KineticOnlyFactory _factory = null!;
    readonly List<string> _log = new();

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
        _factory = new KineticOnlyFactory();
        _game.Damage.Registry.Register(_factory);
        _game.Damage.Log += m => _log.Add(m);
    }

    [SetUp]
    public void UseKineticOnly()
    {
        _game.Settings.DamageEngineId = KineticOnlyFactory.Id;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();
        _factory.Engine = null;
        _log.Clear();
        _game.Damage.Replays.Clear();
        _game.Damage.Replays.CaptureAll = true;
    }

    [TearDown]
    public void Reset()
    {
        _game.Damage.Replays.CaptureAll = false;
        _game.Damage.Replays.Clear();
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
    }

    Entity NewShip() => ShipFactory.CreateShip(_design, _faction, _planet, "Mixed Salvo Test");

    static Dictionary<string, float> Health(Entity ship)
        => ship.IsValid && ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
            ? parts.BySlot.ToDictionary(kv => kv.Key, kv => kv.Value.HealthPercent)
            : new Dictionary<string, float>();

    static ImpactGeometry Impact(Entity ship) => ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Vector3(1, 0, 0));
    static KineticHit Kinetic(Entity ship) => new(Impact(ship), 0.5, new Vec3d(-15000, 0, 0), SourceId: "test-gun");
    static BeamHit Beam(Entity ship) => new(OnAComponent(ship), 5e7, 1.0, 500, 0.2, SourceId: "test-laser");

    /// <summary>
    /// <see cref="Impact"/> moved across to pass through the first component's centre. A line between components makes simple
    /// pick one by mass with the call's seed, and a split run's seed is not a lone call's, so the tests would compare two rolls.
    /// </summary>
    static ImpactGeometry OnAComponent(Entity ship)
    {
        var impact = Impact(ship);
        var block = ShipSceneBuilder.Build(ship).Slices[0].Blocks
            .Where(b => !b.SlotId.StartsWith(ShipSceneBuilder.ArmorPrefix, StringComparison.Ordinal))
            .OrderBy(b => b.SlotId, StringComparer.Ordinal).First();
        var c = block.BoundsM.Center;
        return impact with { EntryM = new Vec3d(c.X, c.Y, 0) - impact.Direction * 100 };
    }
    static BlastHit Blast(Entity ship) => new(Impact(ship), 5e9, 0, SourceId: "test-warhead");

    /// <summary>The health a single call of <paramref name="engineId"/> on a fresh ship leaves, slot by slot.</summary>
    Dictionary<string, float> Reference(string engineId, Func<Entity, DamageEvent[]> salvo)
    {
        _game.Settings.DamageEngineId = engineId;
        _game.Damage.ResetEngines();
        var ship = NewShip();
        _game.Damage.ResolveAndApply(ship, salvo(ship));
        var health = Health(ship);
        _game.Settings.DamageEngineId = KineticOnlyFactory.Id;
        _game.Damage.ResetEngines();
        _factory.Engine = null;
        return health;
    }

    static void AssertSameHealth(Dictionary<string, float> actual, Dictionary<string, float> expected, string why)
    {
        Assert.That(actual.Keys, Is.EquivalentTo(expected.Keys), why + " (slots)");
        foreach (var (slot, h) in expected)
            Assert.That(actual[slot], Is.EqualTo(h).Within(1e-5f), $"{why} ({slot})");
    }

    [Test]
    public void MixedKineticAndBeam_SendsKineticToTheKineticEngine_AndBeamToSimple()
    {
        var ship = NewShip();
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship), Beam(ship) });

        var fake = _factory.Engine!;
        Assert.That(fake.Calls, Has.Count.EqualTo(1));
        Assert.That(fake.Calls[0].Events.Select(e => e.GetType()), Is.All.EqualTo(typeof(KineticHit)));
        Assert.That(applied.Result.EngineId, Is.EqualTo(KineticOnlyFactory.Id + "+simple"));
        Assert.That(applied.Result.Status, Is.EqualTo(DamageStatus.Completed));
        Assert.That(_log, Has.Some.Contains("lacks Beam").And.Some.Contains("use simple"));

        // Same as the kinetic engine's hit, then simple's beam on what it left.
        var afterKinetic = Reference(KineticOnlyFactory.Id, s => new DamageEvent[] { Kinetic(s) });
        var beamOnlyShip = NewShip();
        // Replay the beam on a ship already hurt by the kinetic engine, through simple.
        foreach (var (slot, h) in afterKinetic)
            (beamOnlyShip.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot[slot].HealthPercent = h;
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
        _game.Damage.ResetEngines();
        _game.Damage.ResolveAndApply(beamOnlyShip, new DamageEvent[] { Beam(beamOnlyShip) });
        AssertSameHealth(Health(ship), Health(beamOnlyShip), "kinetic then beam");
    }

    [Test]
    public void MixedKineticBlastKinetic_KeepsPriorHealthAcrossRuns_InOrder()
    {
        var ship = NewShip();
        var start = Health(ship);
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship), Blast(ship), Kinetic(ship) });

        var fake = _factory.Engine!;
        Assert.That(fake.Calls, Has.Count.EqualTo(2), "two kinetic runs split by the blast");
        Assert.That(fake.Calls.SelectMany(c => c.Events).Select(e => e.GetType()), Is.All.EqualTo(typeof(KineticHit)));

        // Run 1 saw the fresh ship; run 3 saw what run 1 and the simple blast left.
        foreach (var (slot, h) in start)
            Assert.That(fake.Calls[0].Prior[slot], Is.EqualTo(h).Within(1e-6f), slot);
        foreach (var (slot, h) in fake.Calls[0].After)
        {
            if (fake.Calls[1].Prior.TryGetValue(slot, out var seen))
                Assert.That(seen, Is.LessThanOrEqualTo(h + 1e-6f), slot + " never heals between runs");
        }
        Assert.That(fake.Calls[1].Prior.Any(kv => fake.Calls[0].After.TryGetValue(kv.Key, out var h) && kv.Value < h - 1e-6f), Is.True,
            "the blast between the kinetic runs changed the health the second kinetic run started from");

        Assert.That(applied.Result.EngineId, Is.EqualTo(KineticOnlyFactory.Id + "+simple"));
        var end = Health(ship);
        foreach (var change in applied.Result.Components)
        {
            // A structural support's health is kept with the armour plates', not on a component.
            if (ShipSupports.IsSupportSlot(change.SlotId))
            {
                Assert.That(change.NewHealth, Is.EqualTo(ShipArmor.GetArmorPlateHealth(ship, change.SlotId)).Within(1e-5f), change.SlotId + " new is after the batch");
                continue;
            }
            Assert.That(change.PriorHealth, Is.EqualTo(start.GetValueOrDefault(change.SlotId, 1f)).Within(1e-5f), change.SlotId + " prior is from before the batch");
            Assert.That(change.NewHealth, Is.EqualTo(end.GetValueOrDefault(change.SlotId, 0f)).Within(1e-5f), change.SlotId + " new is after the batch");
        }
        int lost = start.Keys.Count(s => !end.ContainsKey(s));
        int hurt = start.Keys.Count(s => !end.ContainsKey(s) || end[s] < start[s]);
        Assert.That(applied.ComponentsDestroyed, Is.EqualTo(lost));
        Assert.That(applied.ComponentsDamaged, Is.EqualTo(hurt).And.GreaterThan(0));
    }

    [Test]
    public void PureKinetic_GoesToTheKineticEngine_InOneCall()
    {
        var ship = NewShip();
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship), Kinetic(ship) });
        var fake = _factory.Engine!;
        Assert.That(fake.Calls, Has.Count.EqualTo(1));
        Assert.That(fake.Calls[0].Events, Has.Count.EqualTo(2));
        Assert.That(applied.Result.EngineId, Is.EqualTo(KineticOnlyFactory.Id));
        Assert.That(_log, Has.None.Contains("using simple").And.None.Contains("use simple"));
    }

    [Test]
    public void PureBeamOrBlast_FallsBackToSimple_InOneCall()
    {
        foreach (var salvo in new Func<Entity, DamageEvent[]>[] { s => new DamageEvent[] { Beam(s), Beam(s) }, s => new DamageEvent[] { Blast(s) } })
        {
            _factory.Engine = null;
            _log.Clear();
            var ship = NewShip();
            var applied = _game.Damage.ResolveAndApply(ship, salvo(ship));
            Assert.That(_factory.Engine?.Calls ?? new List<KineticOnlyEngine.Call>(), Is.Empty);
            Assert.That(applied.Result.EngineId, Is.EqualTo(SimpleDamageEngine.EngineId));
            Assert.That(_log, Has.Some.Contains("using simple"));
        }
    }

    [Test]
    public void MixedSalvo_KeepsBothEnginesReplays_AndRecordsOneReplay()
    {
        var ship = NewShip();
        var applied = _game.Damage.ResolveAndApply(ship, new DamageEvent[] { Kinetic(ship), Beam(ship), Kinetic(ship) });
        Assert.That(applied.ShipDestroyed, Is.False);

        var replay = applied.Result.Replay;
        Assert.That(replay, Is.Not.Null);
        Assert.That(replay!.Moments.Count(m => m.Label == KineticOnlyEngine.MomentLabel), Is.EqualTo(2), "one moment per kinetic run");
        Assert.That(replay.Frames.Any(f => f.Rays is { Count: > 0 }), Is.True, "simple's beam frame is kept");
        var times = replay.Frames.Select(f => f.TimeS).ToList();
        Assert.That(times, Is.Ordered, "later runs' frames follow earlier ones in time");

        var record = _game.Damage.Replays.Snapshot().Single();
        Assert.That(record.EngineId, Is.EqualTo(KineticOnlyFactory.Id + "+simple"));
        Assert.That(record.Impacts, Has.Count.EqualTo(3));
        Assert.That(record.Replay, Is.SameAs(replay));
    }

    sealed class KineticOnlyFactory : IDamageEngineFactory
    {
        public const string Id = "kinetic-only-test";
        public KineticOnlyEngine? Engine;
        public DamageEngineInfo Info { get; } = new(Id, "1", "Kinetic only (test)",
            DamageCaps.Kinetic | DamageCaps.PriorHealth | DamageCaps.Deterministic | DamageCaps.Replay, DamageCost.Instant);

        public IDamageEngine Create(DamageEngineContext context) => Engine = new KineticOnlyEngine(Info);
    }

    /// <summary>Handles kinetic hits only: each hit takes <see cref="PerHit"/> off every live slot. Records what each call saw.</summary>
    sealed class KineticOnlyEngine : IDamageEngine
    {
        public const float PerHit = 0.1f;
        public const string MomentLabel = "kinetic-only-test hit";

        public record Call(List<DamageEvent> Events, Dictionary<string, float> Prior, Dictionary<string, float> After);

        public List<Call> Calls { get; } = new();
        public DamageEngineInfo Info { get; }

        public KineticOnlyEngine(DamageEngineInfo info) => Info = info;

        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => new Scene(scene, prior);
        public ShipDamageState? CaptureState(IDamageScene scene) => null;

        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget)
        {
            var s = (Scene)scene;
            if (batch.Events.Any(e => e.RequiredCap != DamageCaps.Kinetic))
                return DamageResult.Empty(Info.Id, DamageStatus.Failed, "kinetic only");
            var prior = new Dictionary<string, float>(s.Health);
            var changes = new List<ComponentDamage>();
            var moments = new List<ReplayMoment>();
            var frames = new List<ReplayFrame>();
            for (int i = 0; i < batch.Events.Count; i++)
            {
                var changed = new Dictionary<string, float>();
                foreach (var slot in s.Health.Keys.ToList())
                {
                    float was = s.Health[slot];
                    s.Health[slot] = Math.Max(0f, was - PerHit);
                    changed[slot] = s.Health[slot];
                }
                moments.Add(new ReplayMoment(i * 0.001, MomentLabel));
                if (budget.Replay != null)
                    frames.Add(new ReplayFrame(i * 0.001, changed));
            }
            foreach (var (slot, was) in prior)
                changes.Add(new ComponentDamage(slot, was, s.Health[slot], s.Health[slot] <= 0f));
            Calls.Add(new Call(batch.Events.ToList(), prior, new Dictionary<string, float>(s.Health)));
            var replay = budget.Replay == null ? null
                : new DamageReplay(moments, Array.Empty<ReplayKeyframe>(), frames, Array.Empty<ReplayTrack>());
            return new DamageResult(DamageStatus.Completed, Info.Id, changes, Array.Empty<Breach>(), Array.Empty<DebrisBody>(), Replay: replay);
        }

        sealed class Scene : IDamageScene
        {
            public Dictionary<string, float> Health { get; } = new();
            public string SceneHash { get; }

            public Scene(ShipScene scene, ShipDamageState? prior)
            {
                SceneHash = scene.SceneHash;
                foreach (var block in scene.Slices.SelectMany(sl => sl.Blocks))
                {
                    if (block.Contents == BlockContents.Armor || Health.ContainsKey(block.SlotId))
                        continue;
                    float h = 1f;
                    if (prior != null && prior.HealthBySlot.TryGetValue(block.SlotId, out var p) && float.IsFinite(p))
                        h = Math.Clamp(p, 0f, 1f);
                    Health[block.SlotId] = h;
                }
            }

            public void Dispose() { }
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Tables made at the same time, in part, or from kept targets are the ones that a single thread makes from scratch.</summary>
[TestFixture]
public class DuelTableParallelTests
{
    static readonly string[] Rounds = { "round-rifle", "shell-fragment" };
    static readonly string[] Targets = { "rifle-soldier-armoured", "tank" };

    ModDataStore _data = null!;
    DamageEngineRegistry _registry = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
        _registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.Shared.RegisterInto(_registry);
    }

    DuelTableSampler Sampler(string engineId, int threads) => new(_data, _registry, engineId, DamageEngineContext.Default with { ThreadCount = threads });

    void Needs(string engineId)
    {
        if (!_registry.TryGet(engineId, out var factory) || (engineId != SimpleDamageEngine.EngineId && !factory.Info.Has(DamageCaps.GroundTargets)))
            Assert.Ignore($"There is no {engineId} with ground targets here.");
    }

    /// <summary>Every round at every target. The gun's round is one that a tank feels.</summary>
    List<(GroundRoundBlueprint Round, GroundDesignBlueprint Target)> Jobs()
        => (from round in Rounds.Select(r => _data.GroundRounds[r]).Append(GroundSceneBuilder.RoundOf(_data.GroundDesigns["anti-tank-gun"], _data)!)
            from target in Targets
            select (round, _data.GroundDesigns[target])).ToList();

    /// <summary>One thread, and nothing kept from one table to the next.</summary>
    DuelTable Alone(string engineId, GroundRoundBlueprint round, GroundDesignBlueprint target) => new DuelTables().Get(round, target, Sampler(engineId, 1));

    static void Same(DuelTable table, DuelTable expected)
    {
        Assert.That(table.Rows, Has.Count.EqualTo(15));
        Assert.That(table.ToBytes(), Is.EqualTo(expected.ToBytes()));
    }

    static void SameRow(DuelRow row, DuelRow expected)
    {
        Assert.That((row.Aspect, row.Exposure, row.SpeedBand, row.ImpactSpeedMs, row.Shots, row.Results),
            Is.EqualTo((expected.Aspect, expected.Exposure, expected.SpeedBand, expected.ImpactSpeedMs, expected.Shots, expected.Results)));
        Assert.That(row.Counts, Is.EqualTo(expected.Counts));
    }

    [Test]
    public void TablesMadeAtOnce_InAnyOrder_AreThoseOfOneThread([Values(DamageEngineRegistry.DamageSim3DEngineId, SimpleDamageEngine.EngineId)] string engineId)
    {
        Needs(engineId);
        var jobs = Jobs();
        var expected = jobs.Select(j => Alone(engineId, j.Round, j.Target)).ToList();
        foreach (int threads in new[] { 2, DuelTableSampler.MostThreads })
            foreach (bool backwards in new[] { false, true })
            {
                var tables = new DuelTables();
                var sampler = Sampler(engineId, threads);
                var made = new DuelTable[jobs.Count];
                Parallel.For(0, jobs.Count, n =>
                {
                    int i = backwards ? jobs.Count - 1 - n : n;
                    // Some begin as a part of a table, so that whole tables are made of those too.
                    if (i % 2 == 0)
                        tables.GetFront(jobs[i].Round, jobs[i].Target, sampler);
                    made[i] = tables.Get(jobs[i].Round, jobs[i].Target, sampler);
                });
                for (int i = 0; i < jobs.Count; i++)
                    Same(made[i], expected[i]);
            }
    }

    [Test]
    public void AFront_HasTheCellsOfTheWholeTable_AndIsNeverGivenForIt([Values(DamageEngineRegistry.DamageSim3DEngineId, SimpleDamageEngine.EngineId)] string engineId)
    {
        Needs(engineId);
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules];
        foreach (var (round, target) in Jobs())
        {
            var expected = Alone(engineId, round, target);
            var tables = new DuelTables();
            var sampler = Sampler(engineId, 4);
            var front = tables.GetFront(round, target, sampler);
            Assert.That(tables.Count, Is.Zero, "no whole table yet");
            Assert.That(tables.GetFront(round, target, sampler), Is.SameAs(front), "made once");
            Assert.That(front.Coarse, Is.EqualTo(expected.Coarse));
            Assert.That(front.Rows, Has.Count.EqualTo(3));
            for (int band = 0; band < 3; band++)
                SameRow(front.Rows[band], expected.Row(GroundAspect.Front, GroundExposure.Open, rules.SpeedBands[band].FromShare, rules));

            var whole = tables.Get(round, target, sampler);
            Same(whole, expected);
            Assert.That(tables.Get(round, target, sampler), Is.SameAs(whole));
            Assert.That(tables.GetFront(round, target, sampler).Rows[0], Is.SameAs(whole.Rows[0]), "now from the whole one");
        }
    }

    [Test]
    public void AFrontSamplesThreeCells_AndTheWholeTableOnlyTheOtherTwelve()
    {
        var engine = new CountingEngine();
        _registry.Register(engine);
        var (round, target) = Jobs()[0];
        var tables = new DuelTables();
        var sampler = Sampler("counting", 4);
        tables.GetFront(round, target, sampler);
        Assert.That(engine.Samples, Has.Count.EqualTo(3));
        Assert.That(tables.Get(round, target, sampler).Rows, Has.Count.EqualTo(15));
        // None of its shots does anything, so each cell is one sample.
        Assert.That(engine.Samples, Has.Count.EqualTo(15));
        Assert.That(engine.Samples.Distinct().Count(), Is.EqualTo(15), "no cell twice");
    }

    [Test]
    public void ATableThatManyAskForAtOnce_IsMadeOnce_AndNoMoreCellsRunThanWorkers()
    {
        var engine = new CountingEngine { WorkMs = 5 };
        _registry.Register(engine);
        var tables = new DuelTables();
        var sampler = Sampler("counting", DuelTableSampler.MostThreads);
        var jobs = Jobs();
        var made = new ConcurrentBag<DuelTable>();
        Parallel.For(0, jobs.Count * 4, i => made.Add(tables.Get(jobs[i % jobs.Count].Round, jobs[i % jobs.Count].Target, sampler)));
        Assert.That(made.Distinct(ReferenceEqualityComparer.Instance).Count(), Is.EqualTo(jobs.Count));
        Assert.That(engine.Samples, Has.Count.EqualTo(jobs.Count * 15));
        Assert.That(engine.MostAtOnce, Is.LessThanOrEqualTo(DuelTableSampler.MostThreads));
    }

    [Test]
    public void WhenTheMakerIsCancelled_WhoWaitsForTheTableMakesIt()
    {
        var engine = new CountingEngine { WorkMs = 50 };
        _registry.Register(engine);
        var tables = new DuelTables();
        var sampler = Sampler("counting", 2);
        var (round, target) = Jobs()[0];
        using var cancel = new CancellationTokenSource();
        var maker = Task.Run(() => tables.Get(round, target, sampler, cancel.Token));
        Assert.That(SpinWait.SpinUntil(() => !engine.Samples.IsEmpty, 10000), Is.True, "it began");
        var waits = Task.Run(() => tables.Get(round, target, sampler));
        cancel.Cancel();
        Assert.That(waits.Wait(20000), Is.True, "it does not wait for ever");
        Assert.That(waits.Result.Rows, Has.Count.EqualTo(15));
        Assert.That(() => maker.GetAwaiter().GetResult(), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void ATargetIsBuiltOnce_ForAllRounds_AndAgainWhenAPartIsReplaced()
    {
        var sampler = Sampler(SimpleDamageEngine.EngineId, 1);
        var design = _data.GroundDesigns["tank"];
        var target = sampler.TargetOf(design);
        Assert.That(sampler.TargetOf(design), Is.SameAs(target));
        foreach (var (round, _) in Jobs())
            Assert.That(sampler.KeyOf(round, target), Is.EqualTo(Sampler(SimpleDamageEngine.EngineId, 1).KeyOf(round, GroundSceneBuilder.Build(design, _data))));

        // The same names with another part behind one of them.
        const string engine = "tank-engine";
        Assert.That(design.Components, Does.Contain(engine));
        var other = Newtonsoft.Json.Linq.JObject.FromObject(_data.GroundComponents[engine]).ToObject<GroundComponentBlueprint>()!;
        other.HitPoints *= 2;
        _data.GroundComponents[engine] = other;
        var changed = sampler.TargetOf(design);
        Assert.That(changed, Is.Not.SameAs(target));
        Assert.That(changed.Target.Scene.SceneHash, Is.EqualTo(GroundSceneBuilder.Build(design, _data).Scene.SceneHash));
        Assert.That(sampler.KeyOf(Jobs()[0].Item1, changed), Is.Not.EqualTo(sampler.KeyOf(Jobs()[0].Item1, target)));
    }

    /// <summary>Takes every shot and does nothing; it notes the seed of each sample and how many ran at once.</summary>
    sealed class CountingEngine : IDamageEngine, IDamageEngineFactory, IDamageSampler
    {
        int _now, _most;
        public int WorkMs { get; init; }
        public int MostAtOnce => _most;
        public ConcurrentQueue<ulong> Samples { get; } = new();
        public DamageEngineInfo Info { get; } = new("counting", "1", "Counting", DamageCaps.Kinetic | DamageCaps.Beam | DamageCaps.ThreadSafe | DamageCaps.GroundTargets
            | DamageCaps.ArmorStretches | DamageCaps.HullFaces, DamageCost.Instant);
        public IDamageEngine Create(DamageEngineContext context) => this;

        public SampleResult Sample(ShipScene scene, IReadOnlyList<DamageEvent> shots, ulong seed, CancellationToken cancel)
        {
            int now = Interlocked.Increment(ref _now);
            for (int most = _most; now > most; most = _most)
                Interlocked.CompareExchange(ref _most, now, most);
            Samples.Enqueue(seed);
            Thread.Sleep(WorkMs);
            Interlocked.Decrement(ref _now);
            return new SampleResult(DamageStatus.Completed, shots.Select(_ => new SampleShot(Array.Empty<ComponentDamage>(), Array.Empty<Breach>())).ToList());
        }

        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => throw new NotSupportedException();
        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget) => throw new NotSupportedException();
        public ShipDamageState? CaptureState(IDamageScene scene) => null;
    }
}

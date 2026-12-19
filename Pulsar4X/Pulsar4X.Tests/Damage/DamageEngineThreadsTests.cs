using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client; using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests.Damage;

/// <summary>The "Damage Engine Threads" setting: Auto / 1..N, forced to 1 by EnforceSingleThread, handed to engines.</summary>
[TestFixture]
[NonParallelizable]
public class DamageEngineThreadsTests
{
    Game _game = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        _game = created!.Value.game;
    }

    DamageTuningProfile? _savedProfile;

    [SetUp]
    public void Defaults()
    {
        _savedProfile = DamageService.MachineProfile;
        DamageService.MachineProfile = null;
        _game.Settings.DamageEngineThreads = 0;
        _game.Settings.MaxConcurrentShipResolves = 0;
        _game.Settings.EnforceSingleThread = false;
        _game.Settings.DamageEngineOptions.Clear();
        _game.Damage.ResetEngines();
    }

    [TearDown]
    public void Restore()
    {
        Defaults();
        DamageService.MachineProfile = _savedProfile;
    }

    /// <summary>A profile measured on this machine (or, with <paramref name="fingerprint"/>, on another).</summary>
    static DamageTuningProfile Profile(int threadsPerHit, int ships, string? fingerprint = null) => new()
    {
        MachineFingerprint = fingerprint ?? DamageEngineAutoTuner.MachineFingerprint,
        ThreadsPerHit = threadsPerHit,
        MaxConcurrentShips = ships,
    };

    static int Cores => Math.Max(1, Environment.ProcessorCount);

    [Test]
    public void Default_IsAuto()
    {
        Assert.That(new Pulsar4X.Engine.GameSettings().DamageEngineThreads, Is.EqualTo(0));
        Assert.That(new Pulsar4X.Engine.GameSettings().MaxConcurrentShipResolves, Is.EqualTo(0));
    }

    [TestCase(0)]
    [TestCase(8)]
    [TestCase(1)]
    public void EnforceSingleThread_ForcesOneThreadAndOneShip(int configured)
    {
        Assert.That(DamageService.ResolveEffectiveThreads(configured, enforceSingleThread: true, Profile(4, 4)), Is.EqualTo(1));
        Assert.That(DamageService.ResolveConcurrentShips(configured, enforceSingleThread: true, Profile(4, 4)), Is.EqualTo(1));
        _game.Settings.DamageEngineThreads = configured;
        _game.Settings.EnforceSingleThread = true;
        var context = _game.Damage.BuildContext();
        Assert.That(context.ThreadCount, Is.EqualTo(1));
        Assert.That(context.Options[DamageService.ThreadsOptionKey], Is.EqualTo("1"));
    }

    [Test]
    public void Auto_WithoutAProfile_IsOneThreadPerHit_NeverZeroOrEveryCore()
    {
        Assert.That(DamageService.ResolveEffectiveThreads(0, enforceSingleThread: false, null), Is.EqualTo(1));
        var context = _game.Damage.BuildContext();
        Assert.That(context.ThreadCount, Is.EqualTo(1), "Auto never hands 0 (the engine's every-core default) to an engine");
        Assert.That(context.Options[DamageService.ThreadsOptionKey], Is.EqualTo("1"));
        Assert.That(DamageService.ResolveConcurrentShips(0, false, null), Is.EqualTo(Math.Clamp(Cores / 2, 1, 6)));
    }

    [Test]
    public void Auto_UsesThisMachinesProfile()
    {
        var profile = Profile(2, 3);
        Assert.That(DamageService.ResolveEffectiveThreads(0, false, profile), Is.EqualTo(Math.Min(2, Cores)));
        Assert.That(DamageService.ResolveConcurrentShips(0, false, profile), Is.EqualTo(Math.Min(3, Cores)));

        DamageService.MachineProfile = profile;
        Assert.That(_game.Damage.BuildContext().ThreadCount, Is.EqualTo(Math.Min(2, Cores)));
        // An explicit setting still wins over the profile.
        _game.Settings.DamageEngineThreads = 1;
        Assert.That(_game.Damage.BuildContext().ThreadCount, Is.EqualTo(1));
        Assert.That(DamageService.ResolveConcurrentShips(1, false, profile), Is.EqualTo(1));
    }

    [Test]
    public void Auto_IgnoresAProfileFromAnotherMachine()
    {
        var other = Profile(8, 6, fingerprint: "Linux | X64 | 64 | Some Other CPU");
        Assert.That(other.MatchesThisMachine(), Is.False);
        Assert.That(DamageService.ResolveEffectiveThreads(0, false, other), Is.EqualTo(1));
        Assert.That(DamageService.ResolveConcurrentShips(0, false, other), Is.EqualTo(Math.Clamp(Cores / 2, 1, 6)));
    }

    [Test]
    public void ExplicitCount_IsPassedAsThreadCountAndThreadsOption()
    {
        _game.Settings.DamageEngineThreads = 4;
        Assert.That(DamageService.ResolveEffectiveThreads(4, enforceSingleThread: false, null), Is.EqualTo(Math.Min(4, Cores)));
        var context = _game.Damage.BuildContext();
        Assert.That(context.ThreadCount, Is.EqualTo(Math.Min(4, Cores)));
        Assert.That(context.Options[DamageService.ThreadsOptionKey], Is.EqualTo(Math.Min(4, Cores).ToString()));
    }

    [Test]
    public void ExplicitCounts_AreClampedToTheProcessorCount()
    {
        Assert.That(DamageService.ResolveEffectiveThreads(100000, false, null), Is.EqualTo(Cores));
        Assert.That(DamageService.ResolveConcurrentShips(100000, false, null), Is.EqualTo(Cores));
        Assert.That(DamageService.ResolveEffectiveThreads(0, false, Profile(100000, 100000)), Is.EqualTo(Cores));
    }

    /// <summary>The context an engine was created with, captured by a factory registered on the game's registry.</summary>
    sealed class CapturingFactory : IDamageEngineFactory
    {
        public const string Id = "threads-capture";
        public DamageEngineContext? LastContext;
        public DamageEngineInfo Info { get; } = new(Id, "1", "Threads capture", DamageCaps.None, DamageCost.Instant);
        public IDamageEngine Create(DamageEngineContext context)
        {
            LastContext = context;
            return new SimpleDamageEngine(context);
        }
    }

    [Test]
    public void CreatedEngine_ReceivesTheExplicitCount()
    {
        var factory = new CapturingFactory();
        _game.Damage.Registry.Register(factory);
        _game.Settings.DamageEngineId = CapturingFactory.Id;
        _game.Settings.DamageEngineThreads = 4;
        _game.Damage.ResetEngines();

        // Creating the engine happens on the first hit; here the service is asked for the context the same way.
        var created = _game.Damage.Registry.Create(CapturingFactory.Id, _game.Damage.BuildContext());
        Assert.That(created, Is.Not.Null);
        Assert.That(factory.LastContext, Is.Not.Null);
        Assert.That(factory.LastContext!.ThreadCount, Is.EqualTo(4));
        Assert.That(factory.LastContext.Options["threads"], Is.EqualTo("4"));
        _game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
    }

    [Test]
    public void SaveAndLoad_KeepTheThreadSetting()
    {
        _game.Settings.DamageEngineThreads = 3;
        _game.Settings.MaxConcurrentShipResolves = 5;
        var loaded = Game.Load(Game.Save(_game));
        Assert.That(loaded.Settings.DamageEngineThreads, Is.EqualTo(3));
        Assert.That(loaded.Settings.MaxConcurrentShipResolves, Is.EqualTo(5));
    }
}

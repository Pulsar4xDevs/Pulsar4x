using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Tests.DamagePluginDependency;

namespace Pulsar4X.Tests.DamagePlugin;

/// <summary>An engine the loader finds by its parameterless constructor; it receives its context through <see cref="IDamageEngineConfigurable"/>.</summary>
public sealed class FixtureEngine : IDamageEngine, IDamageEngineConfigurable
{
    public const string EngineId = "fixture-engine";

    public static readonly DamageEngineInfo EngineInfo = new(EngineId, "1.2.3", "Fixture Engine",
        DamageCaps.Kinetic | DamageCaps.Deferred, DamageCost.Slow);

    public DamageEngineInfo Info => EngineInfo;

    /// <summary>The context the loader handed over; null until configured.</summary>
    public DamageEngineContext? Context { get; private set; }

    public void Configure(DamageEngineContext context) => Context = context;

    /// <summary>Said by the plugin's own dependency, loaded through the plugin's load context.</summary>
    public string DependencyGreeting => FixtureDependency.Greeting();
    public string DependencyLoadContext => FixtureDependency.LoadContextName();

    public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => new FixtureScene(scene.SceneHash);
    public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget) => throw new NotSupportedException("fixture");
    public ShipDamageState? CaptureState(IDamageScene scene) => null;

    sealed class FixtureScene : IDamageScene
    {
        public FixtureScene(string hash) => SceneHash = hash;
        public string SceneHash { get; }
        public void Dispose() { }
    }
}

/// <summary>An engine made through its own factory, which gets the context directly.</summary>
public sealed class FixtureFactory : IDamageEngineFactory
{
    public DamageEngineInfo Info { get; } = new("fixture-factory", "0.1", "Fixture Factory Engine", DamageCaps.Kinetic, DamageCost.Fast);

    public IDamageEngine Create(DamageEngineContext context)
    {
        var engine = new FixtureEngine();
        engine.Configure(context);
        return engine;
    }
}

/// <summary>Same id as the built-in engine: the loader must skip it.</summary>
public sealed class FixtureSimpleImpostor : FixtureEngineBase
{
    public override DamageEngineInfo Info => new("simple", "9", "Impostor", DamageCaps.None, DamageCost.Instant);
}

/// <summary>Throws when constructed: the loader must skip it and keep the rest.</summary>
public sealed class FixtureBrokenEngine : FixtureEngineBase
{
    public FixtureBrokenEngine() => throw new InvalidOperationException("fixture engine refuses to start");
    public override DamageEngineInfo Info => new("fixture-broken", "1", "Broken", DamageCaps.None, DamageCost.Instant);
}

/// <summary>No public parameterless constructor: not an engine for the loader.</summary>
public sealed class FixtureNeedsArguments : FixtureEngineBase
{
    public FixtureNeedsArguments(int unused) { }
    public override DamageEngineInfo Info => new("fixture-needs-args", "1", "Needs args", DamageCaps.None, DamageCost.Instant);
}

/// <summary>Abstract: not an engine for the loader.</summary>
public abstract class FixtureEngineBase : IDamageEngine
{
    public abstract DamageEngineInfo Info { get; }
    public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => throw new NotSupportedException();
    public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget) => throw new NotSupportedException();
    public ShipDamageState? CaptureState(IDamageScene scene) => null;
}

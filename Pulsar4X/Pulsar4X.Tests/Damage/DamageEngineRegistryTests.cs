using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

[TestFixture]
public class DamageEngineRegistryTests
{
    static DamageEngineContext Logging(List<string> log) => new(new Dictionary<string, string>(), 1, log.Add);

    [Test]
    public void Simple_IsAlwaysRegistered()
    {
        var registry = new DamageEngineRegistry();
        Assert.That(registry.TryGet("simple", out var factory), Is.True);
        Assert.That(factory.Info.Id, Is.EqualTo("simple"));
        Assert.That(registry.Create("simple", DamageEngineContext.Default), Is.InstanceOf<SimpleDamageEngine>());
    }

    [Test]
    public void UnknownId_FallsBackToSimple_AndSaysSo()
    {
        var log = new List<string>();
        var engine = new DamageEngineRegistry().Create("sand-sim", Logging(log));
        Assert.That(engine.Info.Id, Is.EqualTo("simple"));
        Assert.That(log, Has.Some.Contains("sand-sim"));
    }

    [Test]
    public void NullId_GivesSimple()
    {
        Assert.That(new DamageEngineRegistry().Create(null, DamageEngineContext.Default).Info.Id, Is.EqualTo("simple"));
    }

    [Test]
    public void AFactoryThatThrows_FallsBackToSimple()
    {
        var registry = new DamageEngineRegistry();
        registry.Register(new FakeFactory("broken", throws: true));
        var log = new List<string>();
        Assert.That(registry.Create("broken", Logging(log)).Info.Id, Is.EqualTo("simple"));
        Assert.That(log, Has.Some.Contains("broken"));
    }

    [Test]
    public void ARegisteredEngine_IsCreatedByItsId_AndGetsTheContext()
    {
        var registry = new DamageEngineRegistry();
        var factory = new FakeFactory("fake", throws: false);
        registry.Register(factory);
        var context = new DamageEngineContext(new Dictionary<string, string> { ["k"] = "v" }, 3);
        Assert.That(registry.Create("fake", context).Info.Id, Is.EqualTo("fake"));
        Assert.That(factory.LastContext, Is.SameAs(context));
        Assert.That(registry.Engines, Has.Count.EqualTo(2));
    }

    [Test]
    public void RegisteringTheSameIdAgain_ReplacesIt()
    {
        var registry = new DamageEngineRegistry();
        registry.Register(new FakeFactory("fake", throws: true));
        registry.Register(new FakeFactory("fake", throws: false));
        Assert.That(registry.Create("fake", DamageEngineContext.Default).Info.Id, Is.EqualTo("fake"));
    }

    sealed class FakeFactory : IDamageEngineFactory
    {
        readonly bool _throws;
        public DamageEngineContext? LastContext;

        public FakeFactory(string id, bool throws)
        {
            _throws = throws;
            Info = new DamageEngineInfo(id, "0", id, DamageCaps.Kinetic, DamageCost.Slow);
        }

        public DamageEngineInfo Info { get; }

        public IDamageEngine Create(DamageEngineContext context)
        {
            LastContext = context;
            if (_throws)
                throw new InvalidOperationException("no");
            return new FakeEngine(Info);
        }
    }

    sealed class FakeEngine : IDamageEngine
    {
        public FakeEngine(DamageEngineInfo info) => Info = info;
        public DamageEngineInfo Info { get; }
        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => throw new NotSupportedException();
        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget) => throw new NotSupportedException();
        public ShipDamageState? CaptureState(IDamageScene scene) => null;
    }
}

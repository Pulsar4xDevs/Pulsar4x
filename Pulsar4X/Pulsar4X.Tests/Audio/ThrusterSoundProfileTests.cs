using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Movement;

namespace Pulsar4X.Tests.Audio;

/// <summary>The engine templates' optional <c>ThrusterSound</c> block in the mod data: read from basemod, defaults for what
/// is left out, and which engine of a ship design sets its sound (<see cref="ThrusterSound.Of"/>).</summary>
[TestFixture]
public class ThrusterSoundProfileTests
{
    static ModDataStore _store = null!;
    static Game _game = null!; // a component design takes its id from the current game

    [OneTimeSetUp]
    public void LoadBasemod()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        _game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
    }

    [Test]
    public void Basemod_EngineTemplates_HaveDistinctProfiles()
    {
        var chemical = _store.ComponentTemplates["conventional-engine"].ThrusterSound;
        var nuclear = _store.ComponentTemplates["scntr-engine"].ThrusterSound;
        var ion = _store.ComponentTemplates["ion-engine"].ThrusterSound;
        var plasma = _store.ComponentTemplates["plasma-engine"].ThrusterSound;
        Assert.That(chemical, Is.Not.Null);
        Assert.That(nuclear, Is.Not.Null);
        Assert.That(ion, Is.Not.Null);
        Assert.That(plasma, Is.Not.Null);

        Assert.That(chemical!.RumbleHz, Is.EqualTo(38));
        Assert.That(nuclear!.RumbleHz, Is.LessThan(chemical.RumbleHz), "the nuclear thermal engine is deeper");
        Assert.That(ion!.ToneHz, Is.EqualTo(180), "the ion drive hums");
        Assert.That(ion.RumbleLevel, Is.LessThan(chemical.RumbleLevel), "and barely rumbles");
        Assert.That(plasma!.ToneHz, Is.GreaterThan(0));
        Assert.That(new[] { chemical, nuclear, ion, plasma }, Is.Unique);
    }

    [Test]
    public void FieldsLeftOut_KeepTheirDefaults()
    {
        var d = ThrusterSoundProfile.Default;
        var chemical = _store.ComponentTemplates["conventional-engine"].ThrusterSound!;
        Assert.That(chemical.ToneHz, Is.EqualTo(d.ToneHz));
        Assert.That(chemical.Crackle, Is.EqualTo(d.Crackle));
        Assert.That(chemical.PitchByThrottle, Is.EqualTo(d.PitchByThrottle));
        Assert.That(chemical.Gain, Is.EqualTo(d.Gain));

        var partial = JObject.Parse("""{ "UniqueID": "x", "Name": "X", "ThrusterSound": { "RumbleHz": 50 } }""")
            .ToObject<ComponentTemplateBlueprint>()!;
        Assert.That(partial.ThrusterSound, Is.EqualTo(d with { RumbleHz = 50 }));
    }

    [Test]
    public void TemplateWithoutABlock_HasNone()
    {
        Assert.That(_store.ComponentTemplates["jump-drive"].ThrusterSound, Is.Null);
        var plain = JObject.Parse("""{ "UniqueID": "x", "Name": "X" }""").ToObject<ComponentTemplateBlueprint>()!;
        Assert.That(plain.ThrusterSound, Is.Null);
    }

    static ComponentDesign Engine(string templateId, double exhaustVelocity, double fuelRate)
    {
        using var scope = _game.EnterScope();
        var design = new ComponentDesign { TemplateID = templateId };
        design.AttributesByType[typeof(NewtonionThrustAtb)] = new NewtonionThrustAtb(exhaustVelocity, "rp-1", fuelRate);
        return design;
    }

    [Test]
    public void ShipSound_IsTheStrongestEngines()
    {
        var chemical = Engine("conventional-engine", 3000, 10);   // 30 kN each
        var ion = Engine("ion-engine", 30000, 0.001);             // 30 N each
        var parts = new List<(ComponentDesign, int)> { (ion, 4), (chemical, 1) };
        Assert.That(ThrusterSound.Of(parts, _store), Is.SameAs(_store.ComponentTemplates["conventional-engine"].ThrusterSound));

        var ionOnly = new List<(ComponentDesign, int)> { (ion, 2) };
        Assert.That(ThrusterSound.Of(ionOnly, _store), Is.SameAs(_store.ComponentTemplates["ion-engine"].ThrusterSound));
    }

    [Test]
    public void ShipSound_FallsBackToDefault()
    {
        var unknown = new List<(ComponentDesign, int)> { (Engine("no-such-template", 3000, 1), 1) };
        Assert.That(ThrusterSound.Of(unknown, _store), Is.SameAs(ThrusterSoundProfile.Default), "template not loaded");
        Assert.That(ThrusterSound.Of(unknown, null), Is.SameAs(ThrusterSoundProfile.Default), "no mod data");
        using var scope = _game.EnterScope();
        var noEngine = new List<(ComponentDesign, int)> { (new ComponentDesign { TemplateID = "conventional-engine" }, 1) };
        Assert.That(ThrusterSound.Of(noEngine, _store), Is.SameAs(ThrusterSoundProfile.Default), "no newtonian engine");
    }
}

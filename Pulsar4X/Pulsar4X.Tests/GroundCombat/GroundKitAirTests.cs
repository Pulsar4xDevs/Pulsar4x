using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Weapons and engines for aircraft and against them that players make from the templates of groundKitTemplates.json, on the units they are for.</summary>
[TestFixture]
public class GroundKitAirTests
{
    readonly ModDataStore _data = new();

    [OneTimeSetUp]
    public void TheGameData() => new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);

    GroundKitDesigner.Kit Make(string template, string id, params (string Id, double Value)[] values)
    {
        var kit = GroundKitDesigner.Make(_data.GroundKitTemplates[template], new GroundKitSpec(id, template, values.ToDictionary(v => v.Id, v => v.Value)), id, null);
        TestContext.Out.WriteLine($"{id}: {kit.Part.MassKg} kg; {string.Join("; ", kit.Stats.Select(s => $"{s.Name}: {s.Value}"))} {kit.Problem}");
        return kit;
    }

    /// <summary>The game data with what was made in them.</summary>
    ModDataStore With(params GroundKitDesigner.Kit[] kits) => new()
    {
        GroundComponents = new(_data.GroundComponents.Concat(kits.SelectMany(k => k.Ammunition.Append(k.Part)).Select(p => KeyValuePair.Create(p.UniqueID, p)))),
        GroundRounds = new(_data.GroundRounds.Concat(kits.SelectMany(k => k.Rounds).Select(r => KeyValuePair.Create(r.UniqueID, r)))),
        GroundCombatRules = _data.GroundCombatRules, GroundDesigns = _data.GroundDesigns, GroundKitTemplates = _data.GroundKitTemplates, ParticleMaterials = _data.ParticleMaterials,
    };

    /// <summary>A stock design without its guns, ammunition and engine, and with these in their place.</summary>
    static GroundDesignBlueprint Unit(ModDataStore data, string design, params string[] with)
    {
        bool engine = with.Any(w => data.GroundComponents[w].Kind == GroundComponentKind.Engine), gun = with.Any(w => data.GroundComponents[w].Kind == GroundComponentKind.Gun);
        var rest = data.GroundDesigns[design].Components.Where(c => data.GroundComponents[c].Kind switch
        {
            GroundComponentKind.Gun or GroundComponentKind.Ammunition => !gun,
            GroundComponentKind.Engine => !engine,
            _ => true,
        });
        return GroundDesigner.Draft(new GroundDesignSpec("Test", "", rest.Concat(with).ToList(), 1) { CustomHull = data.GroundDesigns[design].CustomHull!.Asked }, data, "test", 1);
    }

    static FlightRating OnEarth(GroundDesignBlueprint design, ModDataStore data) => GroundFlight.Rate(design, data, FlightWorld.Earth);

    [TestCase("rapid-cannon", "Mount", 0, "attack-jet")]
    [TestCase("rapid-cannon", "Mount", 1, "fighter-jet")]
    [TestCase("rapid-cannon", "Mount", 2, "anti-air-vehicle")]
    [TestCase("air-to-ground-missile", "PerAttack", 4, "attack-jet")]
    [TestCase("bomb-rack", "PerAttack", 4, "attack-jet")]
    [TestCase("rocket-pod", "PerAttack", 38, "attack-jet")]
    [TestCase("anti-air-missile", "Mount", 0, "anti-air-vehicle")]
    [TestCase("anti-air-missile", "Mount", 1, "fighter-jet")]
    [TestCase("guided-missile", "OnVehicle", 1, "troop-carrier")]
    public void AWeapon_GoesOnTheUnitItIsFor_WithItsOwnAmmunition(string template, string property, double value, string design)
    {
        var data = With(Make(template, "made", (property, value)));
        var unit = Unit(data, design, "made");
        Assert.That(GroundDesigner.Problem(unit, 1, data), Is.Null);
        Assert.That(unit.Components.Where(c => data.GroundComponents[c].Kind == GroundComponentKind.Ammunition), Is.Not.Empty.And.All.StartsWith("made"));
        // Beside the stock unit, it is worth as much in the same fight: its parts are in the scene, and there is a gun to fire.
        var scene = GroundSceneBuilder.Build(unit, data);
        Assert.That(scene.Roles.Keys, Has.Some.StartsWith("made."));
        bool flies = GroundFlight.IsAircraft(unit, data);
        if (flies)
            Assert.That(OnEarth(unit, data), Has.Property("Problem").Empty.And.Property("Load").GreaterThanOrEqualTo(1));
        var wanted = design == "fighter-jet" ? GroundAirRole.Fighter : GroundAirRole.Strike;
        if (flies)
            Assert.That(GroundFlight.RoleOf(unit.PartsIn(data).ToList()), Is.EqualTo(wanted));
    }

    [Test]
    public void WhatIsForAnAircraft_IsNotForAVehicle()
    {
        var data = With(Make("bomb-rack", "bombs"), Make("anti-air-missile", "rack", ("Mount", 1)));
        foreach (string rack in new[] { "bombs", "rack" })
            Assert.That(GroundDesigner.Problem(Unit(data, "troop-carrier", rack), 1, data), Does.Contain("is for an aircraft"), rack);
    }

    [Test]
    public void WhatIsSet_ChangesTheWeapon()
    {
        // Several barrels, a larger calibre: heavier, and more or further.
        var (one, six, large) = (Make("rapid-cannon", "one", ("Mount", 2)).Part, Make("rapid-cannon", "six", ("Mount", 2), ("Barrels", 6)).Part, Make("rapid-cannon", "large", ("Mount", 2), ("CalibreMm", 57), ("Burst", 40)).Part);
        Assert.That((six.AirRounds, six.MassKg), Is.GreaterThan((one.AirRounds, one.MassKg)));
        Assert.That((large.AirRangeM, large.MassKg), Is.GreaterThan((one.AirRangeM, one.MassKg)));
        Assert.That(Make("rapid-cannon", "much", ("CalibreMm", 57), ("Barrels", 6)).Problem, Does.Contain("Take fewer barrels"));

        var (carried, heavy) = (Make("guided-missile", "carried"), Make("guided-missile", "heavy", ("DiameterMm", 180), ("InPack", 1)));
        Assert.That((GroundDesigner.ForSoldiers(carried.Part), GroundDesigner.ForSoldiers(heavy.Part)), Is.EqualTo((true, false)), "by its weight");
        Assert.That(heavy.Rounds[0].MassKg, Is.GreaterThan(5 * carried.Rounds[0].MassKg));
        Assert.That(carried.Part.Profiles, Has.Count.EqualTo(3));
        Assert.That(Make("guided-missile", "fast", ("PerMinute", 1.5)).Problem, Does.Contain("at most"));

        var (dumb, guided) = (Make("bomb-rack", "dumb"), Make("bomb-rack", "guided", ("Guidance", 1)));
        Assert.That(guided.Part.ScatterM, Is.LessThan(dumb.Part.ScatterM / 4));
        Assert.That((dumb.Part.ExtraGoods.Values.Sum(), guided.Part.ExtraGoods.Values.Sum()), Is.EqualTo((0.0, 15.0)));
        var (far, sure) = (Make("anti-air-missile", "far", ("WarheadPercent", 10)).Part, Make("anti-air-missile", "sure", ("WarheadPercent", 45), ("Seeker", 1)).Part);
        Assert.That(far.AirRangeM, Is.GreaterThan(1.5 * sure.AirRangeM));
        Assert.That(sure.AirHitChance, Is.GreaterThan(1.5 * far.AirHitChance));
    }

    [Test]
    public void AnAircraftEngine_CarriesWhatItsThrustDoes_AndTheStockOneAnyWeight()
    {
        var data = With(Make("jet-engine-kit", "same"), Make("jet-engine-kit", "weak", ("ThrustKn", 15)), Make("jet-engine-kit", "feeble", ("ThrustKn", 5), ("FuelKg", 1000)), Make("jet-engine-kit", "wide", ("BypassPercent", 100)));
        FlightRating stock = OnEarth(Unit(data, "attack-jet", "jet-engine"), data), same = OnEarth(Unit(data, "attack-jet", "same"), data);
        Assert.That((same.Problem, same.SpeedMs, same.Load), Is.EqualTo(("", stock.SpeedMs, stock.Load)));
        Assert.That(same.RadiusKm, Is.EqualTo(stock.RadiusKm).Within(5).Percent);
        var weak = OnEarth(Unit(data, "attack-jet", "weak"), data);
        Assert.That(weak.Problem, Is.Empty);
        Assert.That(weak.SpeedMs, Is.LessThan(0.95 * stock.SpeedMs));
        Assert.That(OnEarth(Unit(data, "attack-jet", "feeble"), data).Problem, Does.Contain("too weak"));
        Assert.That(GroundDesigner.Problem(Unit(data, "attack-jet", "feeble"), 1, data), Does.Contain("too weak"));
        Assert.That(OnEarth(Unit(data, "attack-jet", "wide"), data).RadiusKm, Is.GreaterThan(1.3 * same.RadiusKm));
    }

    /// <summary>Every preset flies in an aircraft of the kind that it is meant for.</summary>
    [TestCase("jet-engine-kit", "swept-wing", 21)]
    [TestCase("turboshaft-kit", "main-rotor", 21)]
    [TestCase("rocket-engine", "lift-thruster", 0)]
    public void EveryEnginePreset_IsSound(string template, string lift, double oxygen)
    {
        foreach (var preset in _data.GroundKitTemplates[template].Presets)
        {
            var kit = Make(template, "made", preset.Values.Select(v => (v.Key, v.Value)).ToArray());
            Assert.That((kit.Problem, kit.Part.Kind, kit.Rounds.Count), Is.EqualTo(("", GroundComponentKind.Engine, 0)));
            Assert.That(kit.Stats.Select(s => s.Value + s.Name), Has.None.Contains("{").And.None.Contains("NaN"));
            Assert.That(new[] { kit.Part.MassKg, kit.Part.FuelKg, kit.Part.FuelKgPerKm, kit.Part.HaulsKg, kit.Part.HitPoints }, Has.All.GreaterThan(0));
            Assert.That(kit.Part.NeedsOxygenKPa, Is.LessThanOrEqualTo(oxygen));
            Assert.That(kit.Part.SizeM, Has.All.InRange(0.3, 4.5));
            // It holds up at the least itself, its fuel, what lifts it and a crew.
            Assert.That(kit.Part.HaulsKg, Is.GreaterThan(kit.Part.MassKg + kit.Part.FuelKg), preset.Name);
            Assert.That(_data.GroundComponents[lift].Lift, Is.Not.EqualTo(GroundLiftKind.None));
        }
    }
}

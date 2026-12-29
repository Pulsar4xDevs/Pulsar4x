using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Engines that are set up on the unit, and the propellers, exhausts and rotors that they push it with.</summary>
[TestFixture]
public class GroundPropulsionTests
{
    static readonly string[] _engines = { "truck-engine", "carrier-engine", "tank-engine", "jet-engine", "turboshaft-engine", "rocket-turbopump", "combustion-engine", "gas-turbine", "electric-drive" };

    readonly ModDataStore _data = new();

    [OneTimeSetUp]
    public void TheGameData()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
    }

    /// <summary>A stock design with other parts, and what is set on them.</summary>
    GroundDesignBlueprint Unit(string design, string[] without, string[] with, params (string Part, string Property, double Value)[] values)
        => GroundDesigner.Draft(new GroundDesignSpec("Test", "", _data.GroundDesigns[design].Components.Where(c => !without.Contains(c)).Concat(with).ToList(), 1)
        {
            CustomHull = _data.GroundDesigns[design].CustomHull!.Asked,
            Fittings = values.GroupBy(v => v.Part).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, double>)g.ToDictionary(v => v.Property, v => v.Value)),
        }, _data, "test", 1);

    static readonly string[] _jet = { "jet-engine", "jet-exhaust" };

    GroundDesignBlueprint PropPlane(params (string Part, string Property, double Value)[] values)
        => Unit("attack-jet", _jet, new[] { "combustion-engine", "fuel-tank", "propeller" }, values.Prepend(("fuel-tank", "LengthM", 1.64)).Prepend(("combustion-engine", "PowerKw", 1200)).ToArray());

    FlightRating OnEarth(GroundDesignBlueprint design)
    {
        Assert.That(GroundDesigner.Problem(design, 1, _data), Is.Null);
        var rating = GroundFlight.Rate(design, _data, FlightWorld.Earth);
        TestContext.Out.WriteLine($"{string.Join(", ", design.Components.Distinct().Where(c => _data.GroundComponents[c].Kind is GroundComponentKind.Engine or GroundComponentKind.Propulsion))}: {rating}, {design.PartsIn(_data).Sum(p => p.MassKg):0} kg");
        Assert.That(rating.Problem, Is.Empty);
        return rating;
    }

    [TestCaseSource(nameof(_engines))]
    public void AnEngine_IsSetUpOnTheUnit_AndIsTheVeryStockOneUntilThen(string id)
    {
        var stock = _data.GroundComponents[id];
        GroundComponentBlueprint With(Dictionary<string, double>? values) => new GroundDesignBlueprint { Components = { id }, Fittings = values == null ? new() : new() { [id] = values } }.GearIn(_data).Single();
        Assert.That(With(null), Is.SameAs(stock));
        // Set to what it is anyway.
        var same = With(new(stock.TemplateValues));
        Assert.That((same.MassKg, same.FuelKg, same.FuelKgPerKm, same.HaulsKg, same.HitPoints), Is.EqualTo((stock.MassKg, stock.FuelKg, stock.FuelKgPerKm, stock.HaulsKg, stock.HitPoints)));

        string power = new[] { "PowerKw", "ShaftKw", "ThrustKn" }.Single(stock.TemplateValues.ContainsKey);
        var strong = With(new() { [power] = 2 * stock.TemplateValues[power] });
        Assert.That(strong.MassKg, Is.GreaterThan(stock.MassKg));
        Assert.That((strong.FuelKgPerKm, strong.NeedsKw), id == "electric-drive" ? Is.EqualTo((0.0, 2 * stock.NeedsKw)) : Is.GreaterThan((1.5 * stock.FuelKgPerKm, 0.0)));
        Assert.That(strong.SizeM.Aggregate((a, b) => a * b), Is.GreaterThan(stock.SizeM.Aggregate((a, b) => a * b)));
        Assert.That(strong.TemplateValues[power], Is.EqualTo(2 * stock.TemplateValues[power]));
        // That of an aircraft has its fuel in it.
        if (stock.FuelKg > 0)
            Assert.That(With(new() { ["FuelKg"] = 2 * stock.TemplateValues["FuelKg"] }).FuelKg, Is.EqualTo(2 * stock.FuelKg).Within(1).Percent);
    }

    [TestCase("fighter-jet"), TestCase("attack-jet")]
    public void AJetOfTheGameData_FliesAsItDid_WithItsExhaust(string id)
    {
        var design = _data.GroundDesigns[id];
        Assert.That(design.Components.Count(c => c == "jet-exhaust"), Is.EqualTo(1));
        var before = design.PartsIn(_data).Where(p => p.UniqueID != "jet-exhaust").ToList();
        Assert.That(OnEarth(design), Is.EqualTo(GroundFlight.Rate(before, _data.GroundCombatRules[CoreIds.GroundCombatRules].Air, FlightWorld.Earth)));
        Assert.That(design.PartsIn(_data).Sum(p => p.MassKg), Is.EqualTo(before.Sum(p => p.MassKg)));
        // As fast as its wings are made for: the engine that it has holds nothing back.
        Assert.That(OnEarth(design).SpeedMs, Is.EqualTo(before.Where(p => p.Lift != GroundLiftKind.None).Min(p => p.AirSpeedMs)));
    }

    [TestCase("fighter-jet"), TestCase("attack-jet")]
    public void AnAfterburner_IsFaster_AndBurnsMore(string id)
    {
        var (dry, burning) = (OnEarth(Unit(id, Array.Empty<string>(), Array.Empty<string>())), OnEarth(Unit(id, Array.Empty<string>(), Array.Empty<string>(), ("jet-exhaust", "Afterburner", 1))));
        Assert.That(burning.SpeedMs, Is.EqualTo(1.15 * dry.SpeedMs).Within(0.1));
        Assert.That(burning.FuelKgPerKm, Is.EqualTo(1.8 * dry.FuelKgPerKm).Within(0.01));
        Assert.That(burning.RadiusKm, Is.LessThan(0.6 * dry.RadiusKm));
        double Thrust(int on) => GroundPropulsion.Of(Unit(id, Array.Empty<string>(), Array.Empty<string>(), ("jet-exhaust", "Afterburner", on)).PartsIn(_data).ToList()).HaulsKg;
        Assert.That(Thrust(1), Is.EqualTo(1.4 * Thrust(0)).Within(1));
    }

    [Test]
    public void PropellerAircraft_Fly_SlowerAndFurtherThanAJet()
    {
        var (jet, piston) = (OnEarth(_data.GroundDesigns["attack-jet"]), OnEarth(PropPlane()));
        Assert.That(piston.SpeedMs, Is.LessThan(jet.SpeedMs));
        Assert.That(piston.FuelKgPerKm, Is.LessThan(jet.FuelKgPerKm));
        // A turboprop: the very same jet engine that turns a propeller.
        var turboprop = OnEarth(Unit("attack-jet", new[] { "jet-exhaust" }, new[] { "propeller" }, ("propeller", "DiameterM", 4), ("propeller", "Blades", 5)));
        Assert.That(turboprop.SpeedMs, Is.LessThan(jet.SpeedMs));
        Assert.That(turboprop.RadiusKm, Is.GreaterThan(1.3 * jet.RadiusKm));
        OnEarth(Unit("attack-jet", _jet, new[] { "gas-turbine", "fuel-tank", "propeller", "propeller" }, ("gas-turbine", "PowerKw", 2000), ("fuel-tank", "LengthM", 2.19)));
        OnEarth(Unit("attack-jet", _jet, new[] { "turboshaft-engine", "propeller" }, ("turboshaft-engine", "ShaftKw", 2500)));
    }

    [Test]
    public void ALargerPropeller_WithMoreBlades_PullsMore_IsHeavier_AndHasALowerTopSpeed()
    {
        (double Pull, double Kg, double Most) With(double diameter, int blades)
        {
            var parts = PropPlane(("propeller", "DiameterM", diameter), ("propeller", "Blades", blades)).PartsIn(_data).ToList();
            var push = GroundPropulsion.Of(parts);
            return (push.HaulsKg, parts.Single(p => p.UniqueID == "propeller").MassKg, push.MostSpeedMs);
        }
        var (small, usual, large, many) = (With(2, 3), With(3, 3), With(3.6, 3), With(3, 6));
        TestContext.Out.WriteLine($"{small} {usual} {large} {many}");
        Assert.That(new[] { small.Pull, usual.Pull, large.Pull }, Is.Ordered.Ascending.And.Unique);
        Assert.That(new[] { small.Kg, usual.Kg, large.Kg }, Is.Ordered.Ascending.And.Unique);
        Assert.That(new[] { small.Most, usual.Most, large.Most }, Is.Ordered.Descending.And.Unique);
        Assert.That((many.Pull > usual.Pull, many.Kg > usual.Kg, many.Most < usual.Most), Is.EqualTo((true, true, true)));
    }

    /// <summary>Whatever an aircraft lacks to push it along, it is told in words what to add.</summary>
    [TestCase("attack-jet", "jet-exhaust", "", "The Jet engine has nowhere to blow. Add a Jet exhaust, or a Propeller for it to turn.")]
    [TestCase("attack-jet", "jet-engine,jet-exhaust", "combustion-engine", "The Combustion engine has nothing to turn. Add a Propeller.")]
    [TestCase("attack-jet", "jet-engine,jet-exhaust", "electric-drive", "The Electric drive has nothing to turn. Add a Propeller.")]
    [TestCase("attack-jet", "jet-engine,jet-exhaust", "gas-turbine", "The Gas turbine has nothing to turn. Add a Propeller, or a Jet exhaust for it to blow out of.")]
    [TestCase("attack-jet", "jet-engine,jet-exhaust", "turboshaft-engine", "The Turboshaft engine has nothing to turn. Add a Propeller, or a Main rotor.")]
    [TestCase("attack-jet", "jet-engine,jet-exhaust", "", "It has no engine. Add a Jet engine with a Jet exhaust, or a Combustion engine with a Propeller.")]
    [TestCase("attack-jet", "jet-engine", "", "It has no engine, and nothing blows out of its Jet exhaust. Add a Jet engine.")]
    [TestCase("attack-jet", "jet-engine", "combustion-engine", "A Jet exhaust needs a Jet engine or a Gas turbine to blow out of it: the Combustion engine turns a Propeller. Put one on in place of the exhaust.")]
    [TestCase("attack-jet", "", "propeller", "Its engines turn a Propeller or blow out of a Jet exhaust, and not both. Take one of the two off.")]
    [TestCase("attack-rotorcraft", "turboshaft-engine", "", "It has no engine. Add a Turboshaft engine to turn its rotor.")]
    [TestCase("attack-rotorcraft", "turboshaft-engine", "jet-engine", "The Jet engine does not turn a rotor. Put a Turboshaft engine in its place.")]
    [TestCase("tank", "", "propeller", "The Propeller is for an aircraft with wings: tracks, wheels and legs move a vehicle.")]
    public void WhatIsMissing_IsSaidInPlainWords(string design, string without, string with, string problem)
        => Assert.That(GroundDesigner.Problem(Unit(design, without.Split(','), with.Split(',', StringSplitOptions.RemoveEmptyEntries)), 1, _data), Is.EqualTo(problem));

    [Test]
    public void PropellersOnTheWings_AreNoLargerThanThereIsWingForThem()
    {
        Assert.That(GroundDesigner.Problem(Unit("attack-jet", _jet, new[] { "gas-turbine", "propeller", "propeller", "propeller", "propeller" }, ("gas-turbine", "PowerKw", 2000), ("propeller", "DiameterM", 5)), 1, _data), Does.StartWith("4 propellers 5.0 m across do not fit on wings"));
        Assert.That(GroundDesigner.Problem(Unit("attack-jet", _jet, Enumerable.Repeat("propeller", 5).Append("gas-turbine").ToArray()), 1, _data), Does.Contain("at most 4"));
    }

    /// <summary>A game saved when engines were parts of the kit designer and jets had no exhausts: its stock designs and one with an engine of the player's own load, fly as they did, and can be adjusted.</summary>
    [Test]
    public void ASaveFromBefore_KeepsItsEngines_AndItsJetsGetAnExhaust()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var modStore = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(modStore, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(modStore), 12345))!.Value;
        var (game, faction) = (created.game, created.faction);
        string own = GroundKitDesigner.Save(game, faction.Id, new GroundKitSpec("Old faithful", "jet-engine-kit", new Dictionary<string, double> { ["ThrustKn"] = 38, ["FuelKg"] = 1000 }), out string problem)!;
        Assert.That(problem, Is.Empty);

        var json = JObject.Parse(Game.Save(game));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        foreach (string later in new[] { "fitting-propeller", "fitting-jet-exhaust" })
            Assert.That(((JObject)store["GroundKitTemplates"]!).Remove(later), Is.True);
        var components = (JObject)store["GroundComponents"]!;
        foreach (string later in new[] { "propeller", "jet-exhaust", "combustion-engine", "gas-turbine", "electric-drive" })
            Assert.That(components.Remove(later), Is.True);
        foreach (string engine in new[] { "jet-engine", "turboshaft-engine", "rocket-turbopump" })
            ((JObject)components[engine]!).Remove("HaulsKg");
        var designs = (JObject)store["GroundDesigns"]!;
        foreach (var design in designs.Properties().Select(p => p.Value).OfType<JObject>())
            foreach (var exhaust in design["Components"]!.Where(c => (string?)c == "jet-exhaust").ToList())
                exhaust.Remove();
        var mine = (JObject)designs["fighter-jet"]!.DeepClone();
        // A copy of the numbers that the save has for its objects would be there twice.
        foreach (var one in mine.DescendantsAndSelf().OfType<JObject>())
            one.Remove("$id");
        (mine["UniqueID"], mine["Name"], mine["OwnerFactionId"]) = ("mine", "Mine", faction.Id);
        var engineOfMine = mine["Components"]!.Single(c => (string?)c == "jet-engine");
        engineOfMine.Replace(own);
        foreach (var place in mine.Descendants().OfType<JObject>().Where(o => (string?)o["Component"] == "jet-engine").ToList())
            place["Component"] = own;
        designs["mine"] = mine;

        var data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
        foreach (string id in new[] { "fighter-jet", "attack-jet", "mine" })
        {
            var design = data.GroundDesigns[id];
            Assert.That(design.Components.Count(c => c == "jet-exhaust"), Is.EqualTo(1), id);
            Assert.That(GroundDesigner.Problem(design, 1, data), Is.Null, id);
            var now = GroundFlight.Rate(design, data, FlightWorld.Earth);
            Assert.That(now.Problem, Is.Empty, id);
            Assert.That(now, Is.EqualTo(GroundFlight.Rate(design.PartsIn(data).Where(p => p.UniqueID != "jet-exhaust").ToList(), data.GroundCombatRules[CoreIds.GroundCombatRules].Air, FlightWorld.Earth)), id);
            if (id != "mine")
                Assert.That(now, Is.EqualTo(GroundFlight.Rate(_data.GroundDesigns[id], _data, FlightWorld.Earth)), id);
        }
        foreach (string id in new[] { "tank", "troop-carrier", "supply-truck", "self-propelled-howitzer", "anti-air-vehicle" })
            Assert.That(data.GroundDesigns[id].PartsIn(data).Sum(p => p.MassKg), Is.EqualTo(_data.GroundDesigns[id].PartsIn(_data).Sum(p => p.MassKg)), id);
        Assert.That(data.GroundComponents.Keys, Is.SupersetOf(new[] { "combustion-engine", "gas-turbine", "electric-drive", "propeller", own }));
        Assert.That((data.GroundComponents["tank-engine"].Superseded, data.GroundComponents[own].Superseded), Is.EqualTo((true, false)));

        // The player's own engine has the sliders of its template, from its own values.
        var strong = new GroundDesignBlueprint { Components = { own }, Fittings = new() { [own] = new() { ["ThrustKn"] = 80 } } }.GearIn(data).Single();
        Assert.That(strong.HaulsKg, Is.EqualTo(408 * 80).Within(1));
        Assert.That(strong.FuelKg, Is.EqualTo(1000));

        // Once more, and nothing is added again.
        var again = GameSetup.LoadSaveJson(Game.Save(GameSetup.LoadSaveJson(json.ToString()).Item1)).Item1.StartingGameData;
        Assert.That(again.GroundDesigns["mine"].Components, Is.EqualTo(data.GroundDesigns["mine"].Components));
    }
}

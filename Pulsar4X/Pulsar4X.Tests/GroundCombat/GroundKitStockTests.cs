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
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The stock guns and engines of groundCombat.json, each with the template and values that come nearest to it.</summary>
[TestFixture]
public class GroundKitStockTests
{
    static readonly string[] _guns = { "rifle", "light-machine-gun", "coaxial-machine-gun", "autocannon-30mm", "gun-75mm", "tank-gun-75mm", "tank-gun-105mm", "howitzer-105mm", "laser-rifle",
        "guided-missile-launcher", "aircraft-cannon-30mm", "bomb-rack", "rocket-pod", "air-to-ground-missile-rack", "fighter-cannon-30mm", "air-to-air-missile-rack", "anti-air-gun-30mm", "surface-to-air-launcher" };
    static readonly string[] _engines = { "truck-engine", "carrier-engine", "tank-engine", "jet-engine", "turboshaft-engine", "rocket-turbopump", "combustion-engine", "gas-turbine", "electric-drive" };
    static IEnumerable<string> Stock => _guns.Concat(_engines);

    readonly ModDataStore _data = new();
    byte[] _start = Array.Empty<byte>();
    int _red;

    [OneTimeSetUp]
    public void AGame()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        RetiredRoster.AddTo(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _red = created.faction.Id;
        RetiredRoster.TeachAll(created.game);
        _start = Save(created.game);
    }

    static byte[] Save(Game game)
    {
        using var bytes = new MemoryStream();
        Game.Save(game, bytes);
        return bytes.ToArray();
    }

    static Game Load(byte[] save) => Game.Load(new MemoryStream(save));

    GroundKitDesigner.Kit Rebuilt(GroundComponentBlueprint stock) => GroundKitDesigner.Make(_data.GroundKitTemplates[stock.Template], new GroundKitSpec("", stock.Template, stock.TemplateValues), "test", null);

    [Test]
    [Category("FastCheck")]
    public void EveryGunAndEngine_HasATemplate_AndNothingElseHas()
        => Assert.That(_data.GroundComponents.Values.Where(c => c.Template != "").Select(c => c.UniqueID), Is.EquivalentTo(Stock).And.EquivalentTo(
            _data.GroundComponents.Values.Where(c => c.Kind is GroundComponentKind.Gun or GroundComponentKind.Engine && c.UniqueID is not ("sandworm-maws" or "sandworm-furnace")).Select(c => c.UniqueID)));

    [TestCaseSource(nameof(Stock))]
    [Category("FastCheck")]
    public void ItsValues_AreInRange_CanBeBuilt_AndComeNearToIt(string id)
    {
        var stock = _data.GroundComponents[id];
        var template = _data.GroundKitTemplates[stock.Template];
        // A ground engine still says what was set on it when its fuel and its power supply were in it, for old designs to come.
        var values = stock.TemplateValues.Where(v => stock.FuelKg > 0 || v.Key is not ("Fuel" or "FuelKg" or "OwnOxygen" or "Source")).ToDictionary(v => v.Key, v => v.Value);
        Assert.That(values.Keys, Is.SubsetOf(template.Properties.Select(p => p.Id)));
        var kit = Rebuilt(stock);
        var made = kit.Part;
        Assert.That(kit.Problem, Is.Empty);
        foreach (var (property, value) in values)
            Assert.That(made.TemplateValues[property], Is.EqualTo(value), property + " is brought in from out of range");

        void Near(string what, double was, double now, double percent)
        {
            TestContext.Out.WriteLine($"{what}: {was:0.####} -> {now:0.####} ({(was == 0 ? 0 : 100 * (now / was - 1)):+0;-0;0} %)");
            Assert.That(now, Is.EqualTo(was).Within(percent).Percent, what);
        }
        // Without the mounting that the stock one's weight has.
        Near("mass", stock.MassKg, made.MassKg, id == "coaxial-machine-gun" ? 45 : 25);
        Assert.That(made.Kind, Is.EqualTo(stock.Kind));
        if (stock.Kind == GroundComponentKind.Engine)
        {
            Near("fuel", stock.FuelKg, made.FuelKg, 0.1);
            Near("burns", stock.FuelKgPerKm, made.FuelKgPerKm, 10);
            Near("hit points", stock.HitPoints, made.HitPoints, 10);
            return;
        }
        Near("rate", stock.RoundsPerBeat, made.RoundsPerBeat, 0.1);
        Near("range", stock.RangeM, made.RangeM, 20);
        Near("range at aircraft", stock.AirRangeM, made.AirRangeM, 10);
        Near("range from an aircraft", stock.AirToAirRangeM, made.AirToAirRangeM, 10);
        Near("rounds at aircraft", stock.AirRounds, made.AirRounds, 0.1);
        Near("hits aircraft", stock.AirHitChance, made.AirHitChance, 1);
        Near("deterrence", stock.AirDeterrence, made.AirDeterrence, 5);
        Assert.That(made.Profiles, Is.EqualTo(stock.Profiles));
        Near("spread", stock.SpreadMrad, made.SpreadMrad, 25);
        Near("suppression", stock.SuppressionPerRound, made.SuppressionPerRound, 45);
        Assert.That(made.Indirect, Is.EqualTo(stock.Indirect));
        // The template's machine guns are all for soldiers.
        Assert.That(GroundDesigner.ForSoldiers(made), Is.EqualTo(GroundDesigner.ForSoldiers(stock) || id == "coaxial-machine-gun"));
        Assert.That(kit.Rounds.Count, Is.EqualTo(1 + stock.AlsoFires.Count), "as many kinds of round");
        var was = _data.GroundRounds[stock.Round];
        var now = kit.Rounds.First(r => r.Material == was.Material && (r.Burst == null) == (was.Burst == null));
        if (was.Beam != null)
        {
            Near("pulse", was.Beam.EnergyJ, now.Beam!.EnergyJ, 0.1);
            Near("spot", was.Beam.SpotRadiusM, now.Beam.SpotRadiusM, 65);
            return;
        }
        Near("main round", was.MassKg, now.MassKg, 30);
        Near("muzzle speed", was.MuzzleSpeedMs, now.MuzzleSpeedMs, 7);
    }

    /// <summary>All that the stock kit names is there, and what the template cannot say is as it was.</summary>
    static void Whole(ModDataStore data)
    {
        foreach (string id in _guns)
        {
            var gun = data.GroundComponents[id];
            Assert.That(gun.AlsoFires.Prepend(gun.Round), Is.SubsetOf(data.GroundRounds.Keys), id);
            Assert.That(gun.StandardLoad.Distinct(), Is.Not.Empty.And.SubsetOf(data.GroundComponents.Keys), id);
        }
        foreach (var design in data.GroundDesigns.Values)
        {
            Assert.That(design.Components.Distinct(), Is.SubsetOf(data.GroundComponents.Keys), design.UniqueID);
            // A sandworm is an animal, and nobody can design one.
            if (design.UniqueID != SpiceHarvesting.WormDesignId)
                Assert.That(GroundDesigner.Problem(design, 1, data), Is.Null, design.UniqueID);
        }
        Assert.That(data.GroundComponents["coaxial-machine-gun"].Secondary, Is.True);
        Assert.That(data.GroundComponents["guided-missile-launcher"].Profiles.Count, Is.EqualTo(3));
        Assert.That(data.GroundComponents["howitzer-105mm"], Has.Property("ScatterM").EqualTo(100).And.Property("FlightSpeedMs").EqualTo(250).And.Property("StandardLoad").Count.EqualTo(6));
        Assert.That(data.GroundComponents["rifle"], Has.Property("Round").EqualTo("round-rifle").And.Property("StandardLoad").EqualTo(new[] { "rifle-magazines" }));
    }

    [Test]
    public void AllThatTheStockKitNames_IsThere_AndStaysThroughASave()
    {
        Whole(_data);
        var data = Load(Save(Load(_start))).StartingGameData;
        Whole(data);
        foreach (string id in Stock)
            Assert.That(JToken.DeepEquals(JObject.FromObject(data.GroundComponents[id]), JObject.FromObject(_data.GroundComponents[id])), Is.True, id);
    }

    [Test]
    public void ACopyOfAStockDesign_IsTheFactionsOwn_AndTheStockOneIsAsItWas()
    {
        var game = Load(_start);
        using var server = new EngineGameServer(game);
        var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = _red }).Session!;
        foreach (string id in Stock)
        {
            var view = server.GetGroundForces(red).Components.Single(c => c.Id == id);
            Assert.That((view.Stock, view.Yours), Is.EqualTo((true, false)));
            var spec = new GroundKitSpec(view.Name, view.Template, view.TemplateValues);
            Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, spec)).RejectionReason, Does.Contain("already"), "not under the stock name");
            var saved = server.SubmitCommand(red, new SaveGroundKitCommand(_red, spec with { Name = "My " + view.Name }));
            Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
            var own = server.GetGroundForces(red).Components.Single(c => c.Id == saved.CommandId);
            Assert.That((own.Yours, own.Stock, own.Id != id), Is.EqualTo((true, false, true)));
            // Both sides of the comparison speak of the same things, but for the size of a gun that a soldier carries.
            Assert.That(own.Facts.Select(f => f.Name), Is.EqualTo(server.PreviewGroundKit(red, spec).Facts.Select(f => f.Name)));
            if (id != "coaxial-machine-gun")
                Assert.That(own.Facts.Select(f => f.Name), Is.EqualTo(view.Facts.Select(f => f.Name)));
            Assert.That(JToken.DeepEquals(JObject.FromObject(game.StartingGameData.GroundComponents[id]), JObject.FromObject(_data.GroundComponents[id])), Is.True, id);
        }
        string Fact(string id, string name) => server.GetGroundForces(red).Components.Single(c => c.Id == id).Facts.Single(f => f.Name == name).Value;
        Assert.That((Fact("rifle", "Weight"), Fact("rifle", "Aimed rate of fire"), Fact("rifle", "Range")), Is.EqualTo(("3.6 kg", "3 a minute", "800 m")), "its own figures, not those of the sliders");
        Assert.That(Fact("rifle", "Rounds"), Is.EqualTo("5.56 mm rifle round: 4 g at 940 m/s"));
        Assert.That((Fact("tank-engine", "Full speed up to"), Fact("tank-engine", "Air")), Is.EqualTo(("any weight", "needs none")));
    }

    /// <summary>A copy of a stock engine drives the vehicles of the stock one at full speed.</summary>
    [TestCase("truck-engine", "supply-truck", "anti-air-vehicle")]
    [TestCase("carrier-engine", "troop-carrier")]
    [TestCase("tank-engine", "tank", "self-propelled-howitzer")]
    [Category("FastCheck")]
    public void ACopyOfAStockEngine_FitsWhereTheStockOneDoes(string engine, params string[] designs)
    {
        var made = Rebuilt(_data.GroundComponents[engine]).Part;
        var data = new ModDataStore { GroundComponents = new(_data.GroundComponents) { ["test"] = made }, GroundKitTemplates = _data.GroundKitTemplates, GroundCombatRules = _data.GroundCombatRules, GroundRounds = _data.GroundRounds, ParticleMaterials = _data.ParticleMaterials };
        foreach (string design in designs)
        {
            var stock = _data.GroundDesigns[design];
            var with = GroundDesigner.Draft(new GroundDesignSpec("With", "", stock.Components.Select(c => c == engine ? "test" : c).ToList(), 1) { CustomHull = stock.CustomHull!.Asked }, data, "with", 1);
            Assert.That(with.Components, Does.Contain("test"), design);
            Assert.That(GroundDesigner.Problem(with, 1, data), Is.Null, design);
            var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
            Assert.That(ClashRunner.SpeedOf(with.PartsIn(data).ToList(), false, rules), Is.EqualTo(rules.VehicleSpeedMs), design);
        }
    }

    [Test]
    public void ASaveFromBefore_GetsTheTemplatesOfItsStockKit_AndKeepsItsFigures()
    {
        var game = Load(_start);
        Assert.That(GroundKitDesigner.Save(game, _red, new GroundKitSpec("Mine", "chemical-slugthrower", new Dictionary<string, double> { ["CalibreMm"] = 6 }), out string problem), Is.Not.Null, problem);
        var json = JObject.Parse(Game.Save(game));
        var components = (JObject)json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null)["GroundComponents"]!;
        foreach (string id in Stock)
            foreach (string later in new[] { "Template", "TemplateValues" })
                Assert.That(((JObject)components[id]!).Remove(later), Is.True);
        components["rifle"]!["MassKg"] = 4.4;
        components.Remove("tank-engine");
        var data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
        foreach (string id in Stock.Where(s => s != "tank-engine"))
        {
            Assert.That(data.GroundComponents[id].Template, Is.EqualTo(_data.GroundComponents[id].Template));
            Assert.That(data.GroundComponents[id].TemplateValues, Is.EquivalentTo(_data.GroundComponents[id].TemplateValues));
            Assert.That(data.GroundComponents[id].OwnerFactionId, Is.Null);
        }
        Assert.That(data.GroundComponents["rifle"].MassKg, Is.EqualTo(4.4), "as it was saved");
        Assert.That(data.GroundComponents.Keys, Does.Not.Contain("tank-engine"), "nothing is added");
        Assert.That(data.GroundComponents[$"kit-{_red}-1"].TemplateValues["CalibreMm"], Is.EqualTo(6));
    }
}

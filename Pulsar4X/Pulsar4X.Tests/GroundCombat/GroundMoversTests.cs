using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Walker legs, two rotors and more, fans in tilting pods, and wings that beat: what they do for a unit, where they are on it, and who can build them.</summary>
[TestFixture]
public class GroundMoversTests
{
    readonly ModDataStore _data = new();
    byte[] _start = Array.Empty<byte>();
    int _red;

    [OneTimeSetUp]
    public void AGame()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
        using var bytes = new MemoryStream();
        var (game, red) = NewGame(false);
        Game.Save(game, bytes);
        (_start, _red) = (bytes.ToArray(), red);
    }

    static (Game Game, int Red) NewGame(bool sandbox)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        if (sandbox)
            foreach (var colony in store.Colonies.Values)
                colony.UnlockAllTech = true;
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        return (created.game, created.faction.Id);
    }

    Game Load() => Game.Load(new MemoryStream(_start));

    static readonly string[] _gunship = { "lift-thruster", "rocket-turbopump" }, _rotorcraft = { "main-rotor" }, _none = Array.Empty<string>();

    static IEnumerable<string> Times(int count, string part) => Enumerable.Repeat(part, count);

    GroundDesignSpec Spec(string design, string[] without, IEnumerable<string> with, params (string Part, string Property, double Value)[] values)
        => new("Test", "", _data.GroundDesigns[design].Components.Where(c => !without.Contains(c)).Concat(with).ToList(), 1)
        {
            CustomHull = _data.GroundDesigns[design].CustomHull!.Asked,
            Fittings = values.GroupBy(v => v.Part).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, double>)g.ToDictionary(v => v.Property, v => v.Value)),
        };

    GroundDesignBlueprint Unit(string design, string[] without, IEnumerable<string> with, params (string Part, string Property, double Value)[] values) => GroundDesigner.Draft(Spec(design, without, with, values), _data, "test", 1);

    GroundDesignBlueprint Walker(params (string Property, double Value)[] values)
        => Unit("troop-carrier", new[] { "tank-track" }, new[] { "walker-legs" }, values.Select(v => ("walker-legs", v.Property, v.Value)).Append(("carrier-engine", "PowerKw", 600)).ToArray());

    GroundDesignBlueprint Rotorcraft(int rotors, double blade = 100) => Unit("attack-rotorcraft", _rotorcraft, Times(rotors, "main-rotor"), ("turboshaft-engine", "ShaftKw", 3000), ("main-rotor", "BladePercent", blade));

    GroundDesignBlueprint FanGunship(int pairs, params (string Part, string Property, double Value)[] values)
        => Unit("lift-gunship", _gunship, Times(pairs, "fan-pods").Append("turboshaft-engine"), values.Prepend(("turboshaft-engine", "ShaftKw", 5000)).ToArray());

    GroundDesignBlueprint Ornithopter(int pairs, string engine = "turboshaft-engine", params (string Part, string Property, double Value)[] values)
        => Unit("attack-rotorcraft", new[] { "main-rotor", "turboshaft-engine" }, Times(pairs, "ornithopter-wings").Append(engine), values);

    string? Problem(GroundDesignBlueprint design) => GroundDesigner.Problem(design, 1, _data);

    GroundDesignPreview Seen(GroundDesignBlueprint design)
    {
        Assert.That(Problem(design), Is.Null);
        var game = Load();
        var shown = game.GroundCombat.Preview(design, out string problem);
        Assert.That(problem, Is.Empty);
        return shown!;
    }

    double Kg(GroundDesignBlueprint design) => design.PartsIn(_data).Sum(p => p.MassKg);

    // ----- legs -----

    /// <summary>As many on both sides, from the hull down to the ground, which is as far under the belly as they are high.</summary>
    [Test]
    public void Legs_CarryTheHull_AsHighAsTheyAre()
    {
        double weight = 0, onGround = 0;
        for (int pairs = 1; pairs <= 4; pairs++)
            foreach (double high in new[] { 0.6, 1.5, 3.5 })
            {
                var design = Walker(("LegPairs", pairs), ("LegM", high), ("StrengthPercent", 250));
                var parts = design.PartsIn(_data).ToList();
                var legs = parts.Where(p => p.Legs > 0).ToList();
                Assert.That(legs.Select(p => p.Legs), Is.EqualTo(new[] { pairs, pairs }));
                TestContext.Out.WriteLine($"{2 * pairs} legs of {high} m: {Kg(design) / 1000:0.0} t of {legs[0].CarriesKg / 1000:0.0} t, legs {2 * legs[0].MassKg} kg, {3.6 * ClashRunner.SpeedOf(parts, false, _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!):0.0} km/h, {GroundGoing.PressureKPa(parts):0} kPa, problem: {Problem(design)}");
                if (Problem(design) != null)
                    continue;
                var shown = Seen(design);
                var gear = shown.Gear.Where(g => g.SlotId.StartsWith("gear.walker-legs.")).ToList();
                Assert.That(gear, Has.Count.EqualTo(2));
                Assert.That(gear[0].Min.Y, Is.EqualTo(-gear[1].Max.Y).Within(0.005).Or.EqualTo(gear[1].Max.Y).Within(0.005));
                Assert.That(gear[0].Min.Y + gear[0].Max.Y, Is.EqualTo(-(gear[1].Min.Y + gear[1].Max.Y)).Within(0.01));
                double belly = shown.Model.Vertices.Min(c => c.Z);
                Assert.That(belly - gear[0].Min.Z, Is.EqualTo(high).Within(0.03), "off the ground");
                Assert.That(gear[0].Max.Z, Is.GreaterThan(belly + 0.2), "the hips are on the side of the hull");
                if (high == 1.5)
                {
                    Assert.That(Kg(design), Is.GreaterThan(weight));
                    Assert.That(legs.Sum(GroundGoing.ContactM2), Is.GreaterThan(onGround), "more feet on the ground");
                    (weight, onGround) = (Kg(design), legs.Sum(GroundGoing.ContactM2));
                }
            }
        Assert.That(weight, Is.Positive);
    }

    /// <summary>The hips sit right beside the hull, and the room round the legs reaches no further out than the legs do, on a narrow hull as on a wide one.</summary>
    [Test]
    public void Legs_TuckInBesideTheHull()
    {
        foreach (int pairs in new[] { 1, 2, 3, 4 })
            foreach (double high in new[] { 0.6, 1.5, 3.5 })
            {
                var design = Walker(("LegPairs", pairs), ("LegM", high), ("StrengthPercent", 250));
                if (Problem(design) != null)
                    continue;
                var shown = Seen(design);
                var corners = shown.Target.Scene.Hull!.Faces!.SelectMany(f => f.CornersM).ToList();
                double side = corners.Max(c => Math.Abs(c.Y));
                var gear = shown.Gear.Where(g => g.SlotId.StartsWith("gear.walker-legs.")).OrderBy(g => g.Min.Y).ToList();
                Assert.That(gear, Has.Count.EqualTo(2));
                double inner = Math.Min(Math.Abs(gear[0].Max.Y), Math.Abs(gear[1].Min.Y));
                double outer = Math.Max(gear[0].Max.Y, -gear[0].Min.Y);
                outer = Math.Max(outer, Math.Max(gear[1].Max.Y, -gear[1].Min.Y));
                TestContext.Out.WriteLine($"{pairs} pairs, {high} m: hull side {side:0.###}, legs from {inner:0.###} to {outer:0.###}");
                Assert.That(inner - side, Is.InRange(0.0, 0.08), "the legs start at the side of the hull");
                // Before, the room was 0.3 + 0.24 of the hip height wide, and the hips stood 0.42 of that out.
                double was = 0.3 + 0.24 * (high + 0.6);
                Assert.That(outer - side, Is.LessThan(was + 0.1), "no further out than before");
                Assert.That(outer - inner, Is.LessThan(high > 2 ? 1.0 : 0.6), "the legs stay close beside the hull");
            }
    }

    [Test]
    public void Legs_AreForRoughGround_AndTheUnitStandsHigher()
    {
        var rules = _data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        double On(GroundMobility mobility, SurfaceKind ground, double slope) => GroundGoing.Share(mobility, ground, 0, slope, rules);
        foreach (var other in new[] { GroundMobility.Tracks, GroundMobility.Wheels })
        {
            Assert.That(On(GroundMobility.Legs, SurfaceKind.Rock, 0), Is.GreaterThan(On(other, SurfaceKind.Rock, 0)));
            Assert.That(On(GroundMobility.Legs, SurfaceKind.Lowland, 0.4), Is.GreaterThan(On(other, SurfaceKind.Lowland, 0.4)), "uphill");
        }
        var tracked = Unit("troop-carrier", _none, _none, _data.GroundDesigns["troop-carrier"].Fittings!["tank-track"].Select(s => ("tank-track", s.Key, s.Value)).Append(("carrier-engine", "PowerKw", 600)).ToArray());
        var walker = Walker();
        Assert.That(Problem(walker), Is.Null);
        Assert.That(Kg(walker), Is.GreaterThan(Kg(tracked)));
        double Speed(GroundDesignBlueprint d) => ClashRunner.SpeedOf(d.PartsIn(_data).ToList(), false, rules);
        Assert.That(Speed(walker), Is.LessThan(Speed(tracked)));
        double Seen(GroundDesignBlueprint d) => d.PartsIn(_data).Aggregate(1.0, (s, p) => s * p.SpottedShare);
        Assert.That(new[] { Seen(tracked), Seen(walker), Seen(Walker(("LegM", 2.5))) }, Is.Ordered.Ascending.And.Unique);

        var game = Load();
        string Saved(GroundDesignBlueprint d, string name)
        {
            var one = game.StartingGameData;
            d.UniqueID = name;
            one.GroundDesigns = new Dictionary<string, GroundDesignBlueprint>(one.GroundDesigns) { [name] = d };
            return name;
        }
        double low = game.GroundCombat.Runner.PieceOf(Saved(Walker(("LegM", 1)), "low")).TallM, up = game.GroundCombat.Runner.PieceOf(Saved(Walker(("LegM", 2)), "up")).TallM;
        Assert.That(up, Is.EqualTo(low + 1).Within(0.1), "it looks and fires over more");
    }

    [Test]
    public void WhatLegsNeed_IsSaidInPlainWords()
    {
        string? With(string design, string[] without, IEnumerable<string> with, params (string, string, double)[] values) => Problem(Unit(design, without, with, values));
        Assert.That(With("troop-carrier", new[] { "tank-track" }, _none), Is.EqualTo("It has an engine and no tracks, wheels or legs."));
        Assert.That(With("troop-carrier", _none, new[] { "walker-legs" }), Does.Contain("not both"));
        Assert.That(With("attack-rotorcraft", _none, new[] { "walker-legs" }), Does.Contain("an aircraft has no use for them"));
        Assert.That(With("troop-carrier", new[] { "tank-track", "carrier-engine" }, new[] { "walker-legs" }), Does.StartWith("Nothing moves its legs. Add"));
        Assert.That(With("troop-carrier", new[] { "tank-track", "carrier-engine" }, new[] { "walker-legs", "jet-engine" }), Does.Contain("is for an aircraft"));
        Assert.That(With("troop-carrier", new[] { "tank-track" }, new[] { "walker-legs" }, ("carrier-engine", "PowerKw", 60)), Does.StartWith("Its engine is too weak for its legs").And.Contain("and it has 60 kW"));
        Assert.That(With("tank", new[] { "tank-track" }, new[] { "walker-legs" }, ("walker-legs", "LegPairs", 1)), Does.StartWith("Its legs carry"));
        foreach (string engine in new[] { "combustion-engine", "electric-drive", "gas-turbine" })
            Assert.That(With("troop-carrier", new[] { "tank-track", "carrier-engine" }, engine == "electric-drive" ? new[] { "walker-legs", engine, "power-supply" } : new[] { "walker-legs", engine }, (engine, "PowerKw", 600)), Is.Null, engine);
        // The power that it asks for is enough.
        string said = With("troop-carrier", new[] { "tank-track" }, new[] { "walker-legs" }, ("carrier-engine", "PowerKw", 60))!;
        double asked = double.Parse(said.Split("they need ")[1].Split(' ')[0]);
        TestContext.Out.WriteLine(said);
        Assert.That(With("troop-carrier", new[] { "tank-track" }, new[] { "walker-legs" }, ("carrier-engine", "PowerKw", 1.1 * asked)), Is.Null);
    }

    // ----- rotors -----

    /// <summary>One has a boom with a small rotor at its end. Two are in front of one another, more are round the body; none meets another, and nothing is at the tail.</summary>
    [Test]
    public void Rotors_StandClearOfOneAnother_AndOnlyOneAloneHasATailRotor()
    {
        double lift = 0;
        for (int count = 1; count <= 6; count++)
            foreach (double blade in new[] { 60, 100, 150 })
            {
                var design = Rotorcraft(count, blade);
                var parts = design.PartsIn(_data).ToList();
                TestContext.Out.WriteLine($"{count} rotors, {blade} %: {Kg(design) / 1000:0.0} t, lift {parts.Sum(p => p.LiftKg) / 1000:0.0} t, {GroundFlight.Rate(design, _data, FlightWorld.Earth)}, problem: {Problem(design)}");
                if (Problem(design) != null)
                    continue;
                var shown = Seen(design);
                var discs = shown.Gear.Where(g => g.SlotId.StartsWith("gear.main-rotor.")).Select(g => (X: (g.Min.X + g.Max.X) / 2, Y: (g.Min.Y + g.Max.Y) / 2, Round: (g.Max.X - g.Min.X) / 2, Low: g.Min.Z)).ToList();
                Assert.That(discs, Has.Count.EqualTo(count));
                for (int a = 0; a < count; a++)
                    for (int b = a + 1; b < count; b++)
                        Assert.That(Math.Sqrt(Math.Pow(discs[a].X - discs[b].X, 2) + Math.Pow(discs[a].Y - discs[b].Y, 2)), Is.GreaterThan(discs[a].Round + discs[b].Round), $"{count} rotors, {a} and {b}");
                var blocks = design.CustomHull!.Hull.Hull!.Blocks;
                Assert.That(discs.Min(d => d.Low), Is.GreaterThan(shown.Model.Plates.Where(p => !p.Name.Contains("rotor blade")).SelectMany(p => new[] { p.A, p.B, p.C }).Max(c => shown.Model.Vertices[c].Z) - 0.05), "over all of the hull");
                Assert.That((shown.Gear.Any(g => g.SlotId == "gear.tail-rotor"), blocks.Any(b => b.Name == "tail boom")), Is.EqualTo((count == 1, count == 1)));
                Assert.That(discs.Sum(d => d.Y), Is.EqualTo(0).Within(0.01), "alike on both sides");
                if (count == 2)
                    Assert.That((discs.All(d => Math.Abs(d.Y) < 0.01), Math.Abs(discs[0].X - discs[1].X) > 2 * discs[0].Round), Is.EqualTo((true, true)), "one in front of the other");
                if (count == 4)
                    Assert.That(discs.Select(d => (d.X > discs.Average(e => e.X), d.Y > 0)).Distinct().Count(), Is.EqualTo(4), "at the four corners");
                Assert.That(blocks.Count(b => b.Name.StartsWith("rotor boom")), Is.EqualTo(count <= 2 ? 0 : count % 2 == 1 ? count - 1 : count), $"{count} rotors, {blade} %");
                if (blade == 100)
                {
                    Assert.That(parts.Sum(p => p.LiftKg), Is.GreaterThan(lift));
                    lift = parts.Sum(p => p.LiftKg);
                }
            }
        Assert.That(Problem(Rotorcraft(7)), Does.Contain("at most 6"));
    }

    // ----- fan pods -----

    [Test]
    public void FanPods_AreBesideTheBody_FasterThanARotor_AndHungrier()
    {
        for (int pairs = 1; pairs <= 2; pairs++)
            foreach (double fan in new[] { 1.8, 2.4, 3 })
            {
                var design = FanGunship(pairs, ("fan-pods", "FanM", fan));
                TestContext.Out.WriteLine($"{pairs} pairs of {fan} m: {Kg(design) / 1000:0.0} t, lift {design.PartsIn(_data).Sum(p => p.LiftKg) / 1000:0.0} t, {GroundFlight.Rate(design, _data, FlightWorld.Earth)}, problem: {Problem(design)}");
                if (Problem(design) != null)
                    continue;
                var shown = Seen(design);
                var pods = shown.Gear.Where(g => g.SlotId.StartsWith("gear.fan-pods.")).ToList();
                Assert.That(pods, Has.Count.EqualTo(2 * pairs));
                Assert.That(pods.Count(p => p.Min.Y > 0), Is.EqualTo(pairs));
                Assert.That(pods.Sum(p => p.Min.Y + p.Max.Y), Is.EqualTo(0).Within(0.02));
                for (int a = 0; a < pods.Count; a++)
                    foreach (var other in pods.Skip(a + 1))
                        Assert.That(pods[a].Min.X >= other.Max.X || other.Min.X >= pods[a].Max.X || pods[a].Min.Y >= other.Max.Y || other.Min.Y >= pods[a].Max.Y, Is.True, "clear of each other");
                Assert.That(design.CustomHull!.Hull.Hull!.Blocks.Count(b => b.Name.StartsWith("stub wing")), Is.EqualTo(2 * pairs));
            }
        var quad = FanGunship(2, ("fan-pods", "FanM", 2.4));
        var (fans, rotor) = (GroundFlight.Rate(quad, _data, FlightWorld.Earth), GroundFlight.Rate(Rotorcraft(1), _data, FlightWorld.Earth));
        Assert.That(Problem(quad), Is.Null);
        Assert.That(fans.SpeedMs, Is.GreaterThan(rotor.SpeedMs));
        Assert.That(fans.FuelKgPerKm, Is.GreaterThan(rotor.FuelKgPerKm));
        string? Turned(string engine) => Problem(Unit("lift-gunship", _gunship, Times(2, "fan-pods").Append(engine)));
        Assert.That(Turned("combustion-engine"), Does.StartWith("The Combustion engine does not turn the fast fans of its pods."));
        Assert.That(Problem(Unit("lift-gunship", _gunship, Times(2, "fan-pods"))), Does.StartWith("It has no engine. Add a Gas turbine, a Jet engine"));
        Assert.That(Problem(FanGunship(3)), Does.Contain("at most 2"));
        foreach (var (engine, property, power) in new[] { ("gas-turbine", "PowerKw", 5000.0), ("jet-engine", "ThrustKn", 120), ("electric-drive", "PowerKw", 5000) })
            TestContext.Out.WriteLine($"{engine}: {Problem(Unit("lift-gunship", _gunship, Times(2, "fan-pods").Append(engine), (engine, property, power), ("fan-pods", "FanM", 2.4)))}");
    }

    // ----- beating wings -----

    [Test]
    public void BeatingWings_AreOnTheBack_AndUseLittleFuel()
    {
        for (int pairs = 1; pairs <= 3; pairs++)
            foreach (double span in new[] { 3.0, 5, 9 })
            {
                var design = Ornithopter(pairs, values: ("ornithopter-wings", "SpanM", span));
                TestContext.Out.WriteLine($"{pairs} pairs of {span} m: {Kg(design) / 1000:0.0} t, lift {design.PartsIn(_data).Sum(p => p.LiftKg) / 1000:0.0} t, {GroundFlight.Rate(design, _data, FlightWorld.Earth)}, problem: {Problem(design)}");
                if (Problem(design) != null)
                    continue;
                var shown = Seen(design);
                var wings = shown.Gear.Where(g => g.SlotId.StartsWith("gear.ornithopter-wings.")).ToList();
                Assert.That(wings, Has.Count.EqualTo(2 * pairs));
                Assert.That(wings.Select(w => w.Max.Y - w.Min.Y), Is.All.EqualTo(span).Within(0.02));
                Assert.That(wings.Sum(w => w.Min.Y + w.Max.Y), Is.EqualTo(0).Within(0.02));
                double body = design.CustomHull!.Hull.Hull!.Blocks[0].Levels.Max(l => l.ZM);
                Assert.That(design.CustomHull.Spec.Places.Where(p => p.Component == "ornithopter-wings").Select(p => p.ZM), Is.All.GreaterThan(body), "on the back");
                Assert.That(shown.Gear.Any(g => g.SlotId == "gear.tail-rotor"), Is.False);
            }
        var (wing, rotor) = (GroundFlight.Rate(Ornithopter(2), _data, FlightWorld.Earth), GroundFlight.Rate(_data.GroundDesigns["attack-rotorcraft"], _data, FlightWorld.Earth));
        Assert.That(wing.Problem, Is.Empty);
        Assert.That(wing.SpeedMs, Is.GreaterThan(rotor.SpeedMs));
        Assert.That(wing.FuelKgPerKm, Is.LessThan(rotor.FuelKgPerKm));
        Assert.That(Problem(Ornithopter(2, "jet-engine")), Does.Contain("no shaft to beat its wings with"));
        Assert.That(Problem(Ornithopter(4)), Does.Contain("at most 3"));
    }

    /// <summary>Not before its tech is known, though it can be designed once that is in sight; then, and in a sandbox where everything is, it can be built.</summary>
    [Test]
    public void OrnithopterWings_AreBuiltOnlyWithTheirTech_AndInASandbox()
    {
        var spec = Spec("attack-rotorcraft", new[] { "main-rotor" }, Times(2, "ornithopter-wings"));
        GroundComponentView Wings(EngineGameServer server, PlayerSession session) => server.GetGroundForces(session).Components.Single(c => c.Id == "ornithopter-wings");

        var game = Load();
        using (var server = new EngineGameServer(game))
        {
            var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = _red }).Session!;
            Assert.That(Wings(server, red).Locked, Is.EqualTo("Requires Flapping-wing Flight"));
            const string Waits = "Ornithopter wings cannot be built yet. Requires Flapping-wing Flight.";
            var preview = server.PreviewGroundDesign(red, spec);
            Assert.That((preview.Problem, preview.NeedsResearch), Is.EqualTo(("", Waits)));
            var early = server.SubmitCommand(red, new SaveGroundDesignCommand(_red, spec));
            Assert.That(early.Accepted, Is.True, early.RejectionReason);
            Assert.That(server.GetGroundForces(red).Designs.Single(d => d.Id == early.CommandId).Locked, Is.EqualTo(Waits));

            var known = game.Factions[_red].Need<FactionInfoDB>().Data;
            known.Unlock("tech-flapping-flight");
            Assert.That(Wings(server, red).Locked, Is.Not.Empty, "it can be researched, and is not yet");
            known.IncrementTechLevel("tech-flapping-flight");
            Assert.That(Wings(server, red).Locked, Is.Empty);
            var saved = server.SubmitCommand(red, new SaveGroundDesignCommand(_red, spec));
            Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        }

        var (sandbox, player) = NewGame(true);
        using (var server = new EngineGameServer(sandbox))
        {
            var session = server.Connect(new ConnectRequest { PlayerName = "Player", FactionId = player }).Session!;
            Assert.That(Wings(server, session).Locked, Is.Empty);
            Assert.That(server.PreviewGroundDesign(session, spec).Problem, Is.Empty);
        }
        Assert.That(_data.Techs["tech-atmospheric-flight"].Unlocks[1], Does.Contain("tech-flapping-flight"), "the way to it");
    }

    /// <summary>A save from before there was any of this gets the new parts and can put on more rotors; its designs are what they were.</summary>
    [Test]
    public void ASaveFromBefore_GetsThem_AndKeepsItsDesigns()
    {
        var game = Load();
        RetiredRoster.AddTo(game.StartingGameData);
        var before = game.StartingGameData.GroundDesigns.Keys.ToDictionary(id => id, id => GroundSceneOf(id, game.StartingGameData));
        var json = JObject.Parse(Game.Save(game));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        string[] parts = { "walker-legs", "fan-pods", "ornithopter-wings" };
        foreach (string part in parts)
        {
            Assert.That(((JObject)store["GroundComponents"]!).Remove(part), Is.True);
            Assert.That(((JObject)store["GroundKitTemplates"]!).Remove("fitting-" + (part == "walker-legs" ? "legs" : part)), Is.True);
        }
        foreach (string later in new[] { "Most", "CountName", "CountText" })
            Assert.That(((JObject)store["GroundKitTemplates"]!["fitting-rotor"]!).Remove(later), Is.True);
        foreach (var one in ((JObject)store["GroundComponents"]!).Properties().Select(p => p.Value).OfType<JObject>())
            foreach (string later in new[] { "Legs", "LegM", "CarriesKg", "PullShare", "PaceShare", "NeedsTech" })
                one.Remove(later);
        var data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
        Assert.That(data.GroundComponents.Keys, Is.SupersetOf(parts));
        Assert.That((data.GroundKitTemplates["fitting-rotor"].CountName, data.GroundKitTemplates["fitting-rotor"].Most), Is.EqualTo(("Number of rotors", 6)));
        Assert.That(before.Keys.ToDictionary(id => id, id => GroundSceneOf(id, data)), Is.EqualTo(before));
    }

    static (string, double) GroundSceneOf(string id, ModDataStore data) => (GroundSceneBuilder.Build(data.GroundDesigns[id], data).Scene.SceneHash.ToString()!, data.GroundDesigns[id].PartsIn(data).Sum(p => p.MassKg));
}

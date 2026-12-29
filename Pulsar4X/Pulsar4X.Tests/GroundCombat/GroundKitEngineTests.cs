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
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Vehicle engines that players make from the templates of groundKitTemplates.json, from the sliders to a battle.</summary>
[TestFixture]
public class GroundKitEngineTests
{
    const string Combustion = "combustion-engine", Turbine = "gas-turbine", Electric = "electric-drive";
    const double EarthOxygenKPa = 21;

    readonly ModDataStore _data = new();
    byte[] _start = Array.Empty<byte>();
    int _red, _blue;

    [OneTimeSetUp]
    public void TwoFactions()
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
        _blue = FactionFactory.CreateBasicFaction(created.game, "Blue", "BLU", 0).Id;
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

    static PlayerSession Connect(EngineGameServer server, int faction) => server.Connect(new ConnectRequest { PlayerName = "Player " + faction, FactionId = faction }).Session!;

    GroundKitSpec Preset(string template, string preset, string name = "", params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double>(_data.GroundKitTemplates[template].Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return new GroundKitSpec(name, template, values);
    }

    GroundComponentBlueprint Make(string template, string preset, params (string Id, double Value)[] changes)
    {
        var kit = GroundKitDesigner.Make(_data.GroundKitTemplates[template], Preset(template, preset, preset, changes), "test", null);
        TestContext.Out.WriteLine($"{template}, {preset} {string.Join(", ", changes)}: {string.Join("; ", kit.Stats.Select(s => $"{s.Name}: {s.Value}"))}");
        Assert.That(kit.Problem, Is.Empty);
        Assert.That((kit.Rounds.Count, kit.Ammunition.Count, kit.Part.Round), Is.EqualTo((0, 0, "")));
        Assert.That(kit.Stats.Select(s => s.Value + s.Name), Has.None.Contains("{").And.None.Contains("NaN"));
        return kit.Part;
    }

    /// <summary>A stock design with another engine, and with a power supply as strong when that is electric motors.</summary>
    /// <param name="reactor">The power supply is a micro-reactor, and there is no fuel tank.</param>
    /// <param name="tank">What is set on its fuel tank.</param>
    static GroundDesignSpec With(ModDataStore data, string design, string engine, string name = "Test", int members = 3, bool reactor = false, params (string Id, double Value)[] tank)
    {
        var parts = data.GroundDesigns[design].Components.Select(c => data.GroundComponents[c].Kind == GroundComponentKind.Engine ? engine : c).ToList();
        var fittings = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        if (tank.Length > 0)
            fittings[parts.Single(c => data.GroundComponents[c].Kind == GroundComponentKind.FuelTank)] = tank.ToDictionary(v => v.Id, v => v.Value);
        if (reactor)
            parts.RemoveAll(c => data.GroundComponents[c].Kind == GroundComponentKind.FuelTank);
        if (data.GroundComponents[engine].NeedsKw is > 0 and var kw)
        {
            parts.Add("power-supply");
            fittings["power-supply"] = new Dictionary<string, double> { ["Source"] = reactor ? 1 : 0, ["PowerKw"] = kw };
        }
        return new(name, "", parts, members) { CustomHull = data.GroundDesigns[design].CustomHull!.Asked, Fittings = fittings };
    }

    /// <summary>An engine with 500 kg of fuel or so many, and what feeds it, by the settings of each. The engine is the first.</summary>
    List<GroundComponentBlueprint> Machinery(string engine, double kw, double fuelKg = 500, (string Id, double Value)? set = null, bool oxygen = false)
    {
        var fittings = new Dictionary<string, Dictionary<string, double>> { [engine] = new() { ["PowerKw"] = kw }, ["fuel-tank"] = GroundTankShape.Holding(fuelKg, oxygen) };
        if (set is { } s)
            fittings[engine][s.Id] = s.Value;
        fittings["fuel-tank"]["OwnOxygen"] = oxygen ? 1 : 0;
        if (engine == Electric)
            fittings["power-supply"] = new() { ["PowerKw"] = kw };
        return new GroundDesignBlueprint { Components = fittings.Keys.ToList(), Fittings = fittings }.GearIn(_data).ToList();
    }

    static (string, double)[] Holding(double kg) => GroundTankShape.Holding(kg, false).Select(s => (s.Key, s.Value)).ToArray();

    static IEnumerable<TestCaseData> Presets()
    {
        var data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", data);
        RetiredRoster.AddTo(data);
        return data.GroundKitTemplates.Values.Where(t => t.UniqueID is Combustion or Turbine or Electric).SelectMany(t => t.Presets.Select(p => new TestCaseData(t.UniqueID, p.Name)));
    }

    /// <summary>Each beside the stock engine and in the stock vehicle that it is meant for.</summary>
    [TestCaseSource(nameof(Presets))]
    public void EveryPreset_IsASoundEngine_FitsItsVehicle_AndDrivesItAtFullSpeed(string template, string preset)
    {
        var engine = Make(template, preset);
        var (design, stock) = preset.StartsWith("Light truck") ? ("supply-truck", "truck-engine") : preset.StartsWith("Troop carrier") ? ("troop-carrier", "carrier-engine")
            : (preset.StartsWith("Heavy") ? "heavy-tank" : "tank", "tank-engine");
        Assert.That((engine.Kind, engine.Material, GroundDesigner.ForSoldiers(engine)), Is.EqualTo((GroundComponentKind.Engine, "steel", false)));
        Assert.That(_data.ParticleMaterials.Keys, Does.Contain(engine.Material));
        double stockKg = _data.GroundComponents[stock].MassKg;
        Assert.That(engine.MassKg, Is.InRange((template == Electric ? 0.25 : 0.5) * stockKg, 2 * stockKg));
        Assert.That(engine.HitPoints, Is.InRange(15, 110));
        Assert.That(engine.SizeM, Has.All.InRange(0.3, 1.7));
        Assert.That(engine.FuelKg, Is.Zero, "that is in a tank");

        var data = new ModDataStore { GroundComponents = new(_data.GroundComponents) { ["test"] = engine }, GroundKitTemplates = _data.GroundKitTemplates, GroundCombatRules = _data.GroundCombatRules, GroundDesigns = _data.GroundDesigns, GroundRounds = _data.GroundRounds, ParticleMaterials = _data.ParticleMaterials };
        var made = GroundDesigner.Draft(With(data, design, "test", tank: preset.StartsWith("Heavy") ? Holding(1000) : Array.Empty<(string, double)>()), data, "made", 1);
        Assert.That(GroundDesigner.Problem(made, 3, data), Is.Null);
        var parts = made.PartsIn(data).ToList();
        Assert.That(parts.Sum(p => p.FuelKg) / GroundPropulsion.BurnOf(parts), Is.InRange(100, 500), "km on full tanks; the stock vehicles do 167 to 300");
        Assert.That(GroundPropulsion.NeedsOxygenOf(parts), Is.InRange(1, 12), "it runs on high ground on Earth");
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        Assert.That(ClashRunner.SpeedOf(made.PartsIn(data).ToList(), false, rules), Is.EqualTo(rules.VehicleSpeedMs));
    }

    [Test]
    public void TheKindsOfEngine_EachHaveTheirPlace()
    {
        static double Range(List<GroundComponentBlueprint> e) => e.Sum(p => p.FuelKg) / GroundPropulsion.BurnOf(e);
        static double Volume(List<GroundComponentBlueprint> e) => e.Sum(p => p.SizeM[0] * p.SizeM[1] * p.SizeM[2]);
        static double Kg(List<GroundComponentBlueprint> e) => e.Sum(p => p.MassKg);
        foreach (var (power, fuel) in new[] { (100.0, 150.0), (170, 220), (600, 600) })
        {
            var diesel = Machinery(Combustion, power, fuel);
            var turbine = Machinery(Turbine, power, fuel);
            var exchanger = Machinery(Turbine, power, fuel, ("ExchangerPercent", 100));
            var cell = Machinery(Electric, power, fuel);
            Assert.That(new[] { diesel, turbine, exchanger, cell }.Select(e => e[0].HaulsKg), Has.All.EqualTo(100 * power));
            Assert.That(new[] { Kg(turbine), Kg(diesel), Kg(cell) }, Is.Ordered);
            Assert.That(new[] { Range(turbine), Range(exchanger), Range(diesel), Range(cell) }, Is.Ordered);
            Assert.That((Kg(exchanger), Volume(exchanger)), Is.GreaterThan((Kg(turbine), Volume(turbine))));
            Assert.That(Volume(turbine), Is.LessThan(Volume(diesel)));
            Assert.That(cell.Single(p => p.Kind == GroundComponentKind.PowerSupply).HitPoints, Is.LessThan(diesel[0].HitPoints));
            Assert.That(GroundPropulsion.NeedsOxygenOf(cell), Is.LessThan(GroundPropulsion.NeedsOxygenOf(diesel)));
        }

        // Oxygen of its own frees it of the air, and takes the range.
        foreach (string template in new[] { Combustion, Turbine, Electric })
        {
            var (breathes, own) = (Machinery(template, 400), Machinery(template, 400, oxygen: true));
            Assert.That((GroundPropulsion.NeedsOxygenOf(breathes) > 0, GroundPropulsion.NeedsOxygenOf(own)), Is.EqualTo((true, 0.0)));
            Assert.That(Range(own), Is.EqualTo(Range(breathes) / 4.4).Within(1).Percent);
        }
        // A thicker casing takes more hits, and weighs more.
        var (thin, thick) = (Make(Combustion, "Tank"), Make(Combustion, "Tank", ("Casing", 2)));
        Assert.That(thick.HitPoints, Is.GreaterThan(1.9 * thin.HitPoints));
        Assert.That(thick.MassKg, Is.GreaterThan(1.2 * thin.MassKg));
        // More fuel goes further, and weighs more.
        var (near, far) = (Machinery(Combustion, 400), Machinery(Combustion, 400, 1000));
        Assert.That(Range(far), Is.EqualTo(2 * Range(near)).Within(1).Percent);
        Assert.That(Kg(far), Is.EqualTo(Kg(near) + 525).Within(1));
    }

    [Test]
    public void AnEngineOfAnySize_FitsAnyVehicle_WhoseHullGrowsRoundIt()
    {
        var game = Load(_start);
        using var server = new EngineGameServer(game);
        var red = Connect(server, _red);
        string big = server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Combustion, "Heavy tank", "Big diesel"))).CommandId!;
        var (before, after) = (server.PreviewGroundDesign(red, With(game.StartingGameData, "supply-truck", "truck-engine")), server.PreviewGroundDesign(red, With(game.StartingGameData, "supply-truck", big)));
        Assert.That((before.Problem, after.Problem), Is.EqualTo(("", "")));
        Assert.That(after.Hull!.Parts.Any(p => p.Overlaps), Is.False);
        Assert.That(after.Hull.MassKg, Is.GreaterThan(before.Hull!.MassKg));
        Assert.That(server.SubmitCommand(red, new SaveGroundDesignCommand(_red, With(game.StartingGameData, "supply-truck", big))).Accepted, Is.True);
    }

    [Test]
    public void ASavedEngine_IsItsFactionsOwn_GoesInAVehicle_IsBuilt_AndIsThereAfterALoad()
    {
        var game = Load(_start);
        using var server = new EngineGameServer(game);
        var (red, blue) = (Connect(server, _red), Connect(server, _blue));
        string Saved(GameCommand command)
        {
            var result = server.SubmitCommand(red, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }

        var look = server.PreviewGroundKit(red, Preset(Turbine, "Heavy tank"));
        Assert.That((look.Problem, look.ForSoldiers), Is.EqualTo(("", false)));
        Assert.That(look.Goods.Keys, Is.EquivalentTo(_data.GroundCombatRules[CoreIds.GroundCombatRules].Raising!.GoodsPerKg[GroundComponentKind.Engine].Keys));
        Assert.That(look.Goods.Values.Sum(), Is.EqualTo(look.MassKg).Within(0.01));

        var engines = new Dictionary<string, string>
        {
            ["supply-truck"] = Saved(new SaveGroundKitCommand(_red, Preset(Combustion, "Light truck", "Workhorse"))),
            ["troop-carrier"] = Saved(new SaveGroundKitCommand(_red, Preset(Electric, "Troop carrier", "Whisper"))),
            ["heavy-tank"] = Saved(new SaveGroundKitCommand(_red, Preset(Turbine, "Heavy tank", "Howler"))),
            ["tank"] = Saved(new SaveGroundKitCommand(_red, Preset(Electric, "Heavy tank", "Ember"))),
        };
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Turbine, "Heavy tank", "howler"))).CommandId, Is.EqualTo(engines["heavy-tank"]), "overwritten");
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Turbine, "Heavy tank", " "))).RejectionReason, Does.Contain("name"));

        // In the list that the unit designer picks an engine from, and in nobody else's.
        var listed = server.GetGroundForces(red).Components.Where(c => c.Kind == GroundPartKind.Engine && !c.ForSoldiers).ToDictionary(c => c.Id);
        Assert.That(listed.Keys, Is.SupersetOf(engines.Values.Concat(new[] { "tank-engine", "carrier-engine", "truck-engine" })));
        Assert.That((listed[engines["heavy-tank"]].Yours, listed[engines["heavy-tank"]].Template, listed[engines["heavy-tank"]].TemplateValues["PowerKw"]), Is.EqualTo((true, Turbine, 700.0)));
        Assert.That(listed[engines["tank"]].Text, Does.Contain("needs a power supply of 600 kW"));
        Assert.That(listed["tank-engine"].Text, Is.EqualTo("burns 3 kg a km"));
        Assert.That(server.GetGroundForces(blue).Components, Has.None.Matches<GroundComponentView>(c => c.Yours));

        var ids = new Dictionary<string, string>();
        foreach (var (design, engine) in engines)
        {
            var spec = With(game.StartingGameData, design, engine, "New " + design, reactor: design == "tank");
            var preview = server.PreviewGroundDesign(red, spec);
            Assert.That(preview.Problem, Is.Empty, design);
            var unit = preview.Stats.Where(s => s.Section == "Unit").ToDictionary(s => s.Name, s => s.Value);
            TestContext.Out.WriteLine($"{design}: {string.Join("; ", unit.Select(u => $"{u.Key}: {u.Value}"))}");
            Assert.That(double.Parse(unit["Speed in a fight"].Split(' ')[0]), Is.InRange(5.5, 7), "by its power");
            Assert.That(unit["Fuel"], design == "tank" ? Is.EqualTo("it needs none") : Does.EndWith(" km"));
            Assert.That(unit.ContainsKey("Air"), Is.EqualTo(design != "tank"));
            Assert.That(server.PreviewGroundDesign(blue, spec).Problem, Does.Contain("another faction"));
            ids[design] = Saved(new SaveGroundDesignCommand(_red, spec));
            Assert.That(game.GroundCombat.Preview(game.GroundCombat.Draft(spec), out string wrong), Is.Not.Null, wrong);
        }

        foreach (var played in new[] { game, Load(Save(game)) })
        {
            var data = played.StartingGameData;
            foreach (var (design, engine) in engines)
            {
                GroundComponentBlueprint part = data.GroundComponents[engine], before = game.StartingGameData.GroundComponents[engine];
                Assert.That(part.OwnerFactionId, Is.EqualTo(_red));
                Assert.That(JToken.DeepEquals(JObject.FromObject(part), JObject.FromObject(before)), Is.True, "all of it");
                var scene = GroundSceneBuilder.Build(data.GroundDesigns[ids[design]], data);
                Assert.That(scene.Roles.Keys, Does.Contain(engine + ".1"));
                Assert.That(scene.Scene.SceneHash, Is.EqualTo(GroundSceneBuilder.Build(game.StartingGameData.GroundDesigns[ids[design]], game.StartingGameData).Scene.SceneHash));
                var piece = played.GroundCombat.Runner.PieceOf(ids[design]);
                Assert.That((piece.Driven, piece.FuelKg, piece.FuelKgPerKm), Is.EqualTo((true, design switch { "tank" => 0.0, "heavy-tank" => 500, "troop-carrier" => 300, _ => 150 }, GroundPropulsion.BurnOf(data.GroundDesigns[ids[design]].PartsIn(data).ToList()))));
            }
        }
    }

    // ----- driving -----

    /// <summary>The test field with tanks of this engine, "test", in place of the stock ones.</summary>
    static ClashTestField Field(GroundComponentBlueprint engine, bool reactor = false, params (string Id, double Value)[] tank)
    {
        var field = new ClashTestField(coarse: true);
        field.Data.GroundComponents["test"] = engine;
        field.Data.GroundDesigns["test"] = GroundDesigner.Draft(With(field.Data, "tank", "test", reactor: reactor, tank: tank), field.Data, "test", 1);
        Assert.That(GroundDesigner.Problem(field.Data.GroundDesigns["test"], 3, field.Data), Is.Null);
        field.Data.GroundGroups["test"] = new GroundGroupBlueprint { UniqueID = "test", Name = "Test", Members = { ["test"] = 3 } };
        field.Renew();
        return field;
    }

    /// <summary>One group of the new vehicles drives at an objective that nobody holds. How far it gets from beat to beat, on level ground.</summary>
    static List<double> Drives(ClashTestField field, double? oxygenKPa, double fuel = 1)
    {
        var terrain = field.Terrain(1);
        Array.Clear(terrain.HeightM);
        Array.Clear(terrain.ObstacleM);
        var group = GroupState.Fresh(1, field.Data.GroundGroups["test"], 1, new Vec2d(500, 2000), 0, 0, field.Runner);
        group = group with { Ammo = group.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Fuel ? (int)(a.Value * fuel) : a.Value) };
        var enemy = GroupState.Fresh(101, field.Data.GroundGroups["rifle-section"], 1, new Vec2d(terrain.LengthM - 100, 3900), 0, 0, field.Runner);
        return field.Runner.Run(new ClashSetup(1, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Frontal, new Vec2d(0, 2000), new[] { group }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 2000), new[] { enemy }),
        }) { OxygenKPa = oxygenKPa }).Events.OfType<GroupMoved>().Where(m => m.GroupId == 1).Select(m => (m.ToM - m.FromM).Length).Where(m => m > 0).ToList();
    }

    [Test]
    public void AnEngineThatIsTooWeak_IsSlower_AndNoneIsFasterThanTheStockEngine()
    {
        // Without dashes, which a strong engine does make faster (ClashDashTests).
        static ClashTestField AtOnePace(ClashTestField field)
        {
            field.Rules.Dash = null;
            field.Renew();
            return field;
        }
        var stock = Drives(AtOnePace(Field(new ClashTestField(coarse: true).Data.GroundComponents["tank-engine"])), EarthOxygenKPa);
        var strong = Drives(AtOnePace(Field(Make(Combustion, "Tank"))), EarthOxygenKPa);
        var strongest = Drives(AtOnePace(Field(Make(Turbine, "Heavy tank", ("PowerKw", 1000), ("ExchangerPercent", 0)))), EarthOxygenKPa);
        var weakField = AtOnePace(Field(Make(Combustion, "Tank", ("PowerKw", 150))));
        var weak = Drives(weakField, EarthOxygenKPa);
        TestContext.Out.WriteLine($"metres in the best beat: stock {stock.Max():0}, strong {strong.Max():0}, strongest {strongest.Max():0}, weak {weak.Max():0}");
        // But for what a lighter or heavier engine does to the pressure under the tracks.
        Assert.That(strong, Is.EqualTo(stock).Within(1).Percent);
        Assert.That(strongest, Is.EqualTo(stock).Within(1).Percent);
        double kg = weakField.Data.GroundDesigns["test"].PartsIn(weakField.Data).Sum(c => c.MassKg);
        Assert.That(weak.Max() / stock.Max(), Is.EqualTo(15_000 / kg).Within(0.02));

        // It is still a vehicle with an engine, and never slower than one that is pushed.
        var piece = weakField.Runner.PieceOf("test");
        Assert.That((piece.Driven, piece.SpeedMs < weakField.Rules.VehicleSpeedMs), Is.EqualTo((true, true)));
        Assert.That(Field(Make(Combustion, "Tank", ("PowerKw", 30))).Runner.PieceOf("test").SpeedMs, Is.EqualTo(weakField.Rules.PushedSpeedMs));
        var engine = weakField.Data.GroundComponents["test"];
        Assert.That(ClashRunner.SpeedOf(weakField.Data.GroundDesigns["test"].PartsIn(weakField.Data).Append(engine).ToList(), false, weakField.Rules),
            Is.EqualTo(weakField.Rules.VehicleSpeedMs * Math.Min(1, 30_000 / (kg + engine.MassKg))).Within(1e-9), "two pull together");
    }

    [Test]
    public void WithoutOxygen_OnlyThoseThatNeedNoneDrive()
    {
        var diesel = Field(Make(Combustion, "Tank"));
        Assert.That(Drives(diesel, EarthOxygenKPa), Is.Not.Empty);
        Assert.That(Drives(diesel, null), Is.Not.Empty, "a battle from before the oxygen was kept");
        Assert.That(Drives(diesel, 0), Is.Empty);
        Assert.That(Drives(diesel, 5), Is.Empty);
        var cell = Field(Make(Electric, "Heavy tank", ("PowerKw", 400)));
        Assert.That((Drives(cell, 5).Count > 0, Drives(cell, 0).Count), Is.EqualTo((true, 0)), "thin air is enough for it");
        foreach (var engine in new[] { Make(Combustion, "Tank"), Make(Turbine, "Heavy tank") })
            Assert.That(Drives(Field(engine, false, ("OwnOxygen", 1)), 0), Is.Not.Empty);
        Assert.That(Drives(Field(Make(Electric, "Heavy tank"), reactor: true), 0), Is.Not.Empty);
        Assert.That(Drives(Field(diesel.Data.GroundComponents["tank-engine"]), 0), Is.Not.Empty, "the stock engines run anywhere, as they did");
    }

    [Test]
    public void EmptyTanksStopIt_AndAReactorHasNone()
    {
        var diesel = Field(Make(Combustion, "Tank"));
        Assert.That(Drives(diesel, EarthOxygenKPa, fuel: 0), Is.Empty);
        var reactor = Field(Make(Electric, "Heavy tank"), reactor: true);
        Assert.That(reactor.Runner.FullAmmo(new Dictionary<string, int> { ["test"] = 3 }).Keys, Does.Not.Contain(ClashRunner.Fuel));
        Assert.That(diesel.Runner.FullAmmo(new Dictionary<string, int> { ["test"] = 3 })[ClashRunner.Fuel], Is.EqualTo(1500));
        Assert.That(Drives(reactor, EarthOxygenKPa, fuel: 0), Is.Not.Empty);
    }

    /// <summary>A day of a battle: what is gone from the tanks is what the engine burns on the way, and the day's share.</summary>
    [Test]
    public void ABattle_BurnsWhatTheEngineSays()
    {
        var burnt = new Dictionary<string, double>();
        foreach (var (name, engine) in new[] { ("diesel", Make(Combustion, "Tank")), ("turbine", Make(Turbine, "Heavy tank", ("PowerKw", 400), ("ExchangerPercent", 0))),
            ("fuel cell", Make(Electric, "Heavy tank", ("PowerKw", 400))), ("reactor", Make(Electric, "Heavy tank")) })
        {
            var field = name == "reactor" ? Field(engine, true) : Field(engine, false, Holding(600));
            var piece = field.Runner.PieceOf("test");
            var terrain = field.Terrain(1);
            var battle = new GroundBattle
            {
                Seed = 1, AirDensityKgM3 = 1.2, OxygenKPa = EarthOxygenKPa, Terrain = terrain, ObjectiveM = terrain.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact,
            };
            GroupState Group(string of, int count) => GroupState.Fresh(1, field.Data.GroundGroups[of], count, default, 0, 0, field.Runner);
            // No trucks, so nothing comes up in the night. Those who defend only have to be there.
            battle.Join(field.Runner, 0, "Red army", new[] { Group("test", 1) }, ArmyPosture.Attack, 180, ClashTestField.Contact, 250);
            battle.Join(field.Runner, 1, "Blue army", new[] { Group("rifle-section", 1) }, ArmyPosture.Defend, 0, ClashTestField.Contact, 250);
            battle.OpenWindow(field.Runner);
            Assert.That(battle.Armies[0].Plan, Is.EqualTo(ClashPlan.Frontal));
            var report = battle.CloseWindow(field.Runner);
            double km = report.Events.OfType<GroupMoved>().Where(m => m.GroupId == 1001).Sum(m => (m.ToM - m.FromM).Length) / 1000;
            battle = GroundBattleJson.Copy(battle);
            Assert.That(battle.OxygenKPa, Is.EqualTo(EarthOxygenKPa), "saved with the battle");
            var evening = battle.Armies[0].Groups[0];
            battle.OpenWindow(field.Runner);
            var morning = battle.Armies[0].Groups[0];
            int left = morning.Members.Where(m => (m.Condition & GroundCondition.Out) == 0).Sum(m => m.Count);
            burnt[name] = evening.Ammo.GetValueOrDefault(ClashRunner.Fuel) - morning.Ammo.GetValueOrDefault(ClashRunner.Fuel);
            TestContext.Out.WriteLine($"{name}: {km:0.00} km, {left} of 3 left, {burnt[name]} kg burnt");
            Assert.That((km > 1, left), Is.EqualTo((true, 3)));
            double share = field.Runner.Rules.Battle!.FuelShareADay;
            Assert.That(burnt[name], Is.EqualTo(3 * (piece.FuelKg * share + piece.FuelKgPerKm * km)).Within(1));
        }
        Assert.That(burnt["turbine"], Is.GreaterThan(burnt["diesel"]));
        Assert.That(burnt["diesel"], Is.GreaterThan(burnt["fuel cell"]));
        Assert.That(burnt["reactor"], Is.Zero);
    }

    [Test]
    public void ASaveWithTheWeaponTemplatesOnly_GetsThoseOfEngines_AndKeepsTheRest()
    {
        var json = JObject.Parse(Game.Save(Load(_start)));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        var templates = (JObject)store["GroundKitTemplates"]!;
        foreach (string id in new[] { Combustion, Turbine, Electric })
            Assert.That(templates.Remove(id), Is.True);
        templates["energy-weapon"]!["Name"] = "As it was saved";
        foreach (var item in store["GroundComponents"]!.Children<JProperty>().Select(p => p.Value).OfType<JObject>())
            foreach (string later in new[] { "HaulsKg", "NeedsOxygenKPa" })
                item.Remove(later);
        var (game, _) = GameSetup.LoadSaveJson(json.ToString());
        var data = game.StartingGameData;
        Assert.That(data.GroundKitTemplates.Keys, Is.EquivalentTo(_data.GroundKitTemplates.Keys));
        Assert.That(data.GroundKitTemplates["energy-weapon"].Name, Is.EqualTo("As it was saved"));
        Assert.That(data.GroundComponents["tank-engine"], Has.Property("HaulsKg").Zero.And.Property("NeedsOxygenKPa").Zero.And.Property("FuelKgPerKm").EqualTo(3));
        Assert.That(GroundKitDesigner.Save(game, _red, Preset(Combustion, "Tank", "New engine"), out string problem), Is.Not.Null, problem);
    }
}

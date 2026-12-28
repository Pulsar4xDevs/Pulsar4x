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
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        _red = created.faction.Id;
        _blue = FactionFactory.CreateBasicFaction(created.game, "Blue", "BLU", 0).Id;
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

    /// <summary>A stock design with another engine.</summary>
    static GroundDesignSpec With(ModDataStore data, string design, string engine, string name = "Test", int members = 3)
        => new(name, "", data.GroundDesigns[design].Components.Select(c => data.GroundComponents[c].Kind == GroundComponentKind.Engine ? engine : c).ToList(), members);

    static IEnumerable<TestCaseData> Presets()
    {
        var data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", data);
        return data.GroundKitTemplates.Values.Where(t => t.Kind == "Engine").SelectMany(t => t.Presets.Select(p => new TestCaseData(t.UniqueID, p.Name)));
    }

    /// <summary>Each beside the stock engine and in the stock vehicle that it is meant for.</summary>
    [TestCaseSource(nameof(Presets))]
    public void EveryPreset_IsASoundEngine_FitsItsVehicle_AndDrivesItAtFullSpeed(string template, string preset)
    {
        var engine = Make(template, preset);
        bool reactor = preset.Contains("reactor");
        var (design, stock) = preset.StartsWith("Light truck") ? ("supply-truck", "truck-engine") : preset.StartsWith("Troop carrier") ? ("troop-carrier", "carrier-engine")
            : (preset.StartsWith("Heavy") ? "heavy-tank" : "tank", "tank-engine");
        Assert.That((engine.Kind, engine.Material, GroundDesigner.ForSoldiers(engine)), Is.EqualTo((GroundComponentKind.Engine, "steel", false)));
        Assert.That(_data.ParticleMaterials.Keys, Does.Contain(engine.Material));
        double stockKg = _data.GroundComponents[stock].MassKg;
        Assert.That(engine.MassKg, reactor ? Is.InRange(4 * stockKg, 7 * stockKg) : Is.InRange(0.5 * stockKg, 2 * stockKg));
        Assert.That(engine.HitPoints, Is.InRange(15, 110));
        Assert.That(engine.SizeM, Has.All.InRange(0.5, 1.7));
        if (reactor)
            Assert.That((engine.FuelKg, engine.FuelKgPerKm, engine.NeedsOxygenKPa), Is.EqualTo((0.0, 0.0, 0.0)));
        else
        {
            Assert.That(engine.MassKg, Is.GreaterThan(1.3 * engine.FuelKg));
            Assert.That(engine.FuelKg / engine.FuelKgPerKm, Is.InRange(100, 500), "km on full tanks; the stock engines do 167 to 300");
            Assert.That(engine.NeedsOxygenKPa, Is.InRange(1, 12), "it runs on high ground on Earth");
        }

        var data = new ModDataStore { GroundComponents = new(_data.GroundComponents) { ["test"] = engine }, GroundCombatRules = _data.GroundCombatRules, GroundDesigns = _data.GroundDesigns, GroundRounds = _data.GroundRounds, ParticleMaterials = _data.ParticleMaterials };
        var made = GroundDesigner.Draft(With(data, design, "test"), data, "made", 1);
        Assert.That(GroundDesigner.Problem(made, 3, data), Is.Null);
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        Assert.That(ClashRunner.SpeedOf(made.Components.Select(c => data.GroundComponents[c]).ToList(), false, rules), Is.EqualTo(rules.VehicleSpeedMs));
    }

    [Test]
    public void TheKindsOfEngine_EachHaveTheirPlace()
    {
        static double Range(GroundComponentBlueprint e) => e.FuelKg / e.FuelKgPerKm;
        static double Volume(GroundComponentBlueprint e) => e.SizeM[0] * e.SizeM[1] * e.SizeM[2];
        foreach (var (power, fuel) in new[] { (100.0, 150.0), (170, 220), (600, 600) })
        {
            var same = new[] { ("PowerKw", power), ("FuelKg", fuel) };
            var diesel = Make(Combustion, "Light truck", same);
            var petrol = Make(Combustion, "Light truck", same.Append(("Fuel", 1)).ToArray());
            var turbine = Make(Turbine, "Light truck", same);
            var exchanger = Make(Turbine, "Light truck", same.Append(("ExchangerPercent", 100)).ToArray());
            var cell = Make(Electric, "Light truck, fuel cell", same);
            Assert.That(new[] { diesel, petrol, turbine, exchanger, cell }.Select(e => e.HaulsKg), Has.All.EqualTo(100 * power));
            Assert.That(new[] { turbine.MassKg, petrol.MassKg, diesel.MassKg, cell.MassKg }, Is.Ordered);
            Assert.That(new[] { Range(turbine), Range(exchanger), Range(diesel), Range(cell) }, Is.Ordered);
            Assert.That(Range(petrol), Is.LessThan(Range(diesel)));
            Assert.That((exchanger.MassKg, Volume(exchanger)), Is.GreaterThan((turbine.MassKg, Volume(turbine))));
            Assert.That(Volume(turbine), Is.LessThan(Volume(diesel)));
            Assert.That(cell.HitPoints, Is.LessThan(diesel.HitPoints));
            Assert.That(cell.NeedsOxygenKPa, Is.LessThan(diesel.NeedsOxygenKPa));
        }

        // Oxygen of its own frees it of the air, and takes the range.
        foreach (var (template, preset) in new[] { (Combustion, "Tank"), (Turbine, "Heavy tank"), (Electric, "Heavy tank, fuel cell") })
        {
            var (breathes, own) = (Make(template, preset), Make(template, preset, ("OwnOxygen", 1)));
            Assert.That((breathes.NeedsOxygenKPa > 0, own.NeedsOxygenKPa), Is.EqualTo((true, 0.0)));
            Assert.That(Range(own), Is.EqualTo(Range(breathes) / 4.4).Within(1).Percent);
        }
        // A thicker casing takes more hits, and weighs more.
        var (thin, thick) = (Make(Combustion, "Tank"), Make(Combustion, "Tank", ("Casing", 2)));
        Assert.That(thick.HitPoints, Is.GreaterThan(1.9 * thin.HitPoints));
        Assert.That(thick.MassKg, Is.GreaterThan(1.2 * thin.MassKg));
        // More fuel goes further, and weighs more.
        var far = Make(Combustion, "Tank", ("FuelKg", 1000));
        Assert.That(Range(far), Is.EqualTo(2 * Range(thin)).Within(1).Percent);
        Assert.That(far.MassKg, Is.EqualTo(thin.MassKg + 525).Within(1));
    }

    [Test]
    public void AnEngineThatIsTooBig_IsRefusedLikeAnyPart_AndTheDesignerSaysWhereItFits()
    {
        var game = Load(_start);
        using var server = new EngineGameServer(game);
        var red = Connect(server, _red);
        Dictionary<string, string> Chassis(GroundKitSpec spec) => server.PreviewGroundKit(red, spec).Stats.Where(s => s.Section == "Chassis").ToDictionary(s => s.Name, s => s.Value);
        string Named(string hull) => _data.GroundComponents[hull].Name;

        var truck = Chassis(Preset(Combustion, "Light truck"));
        // The air groups (1f5782185) brought airframes and an anti-aircraft truck body, which take an engine too.
        Assert.That(truck.Keys, Is.EquivalentTo(new[] { "tank-hull", "light-tank-hull", "heavy-tank-hull", "truck-body", "troop-carrier-hull",
            "attack-jet-airframe", "attack-rotorcraft-airframe", "lift-gunship-airframe", "fighter-airframe", "anti-air-truck-body" }.Select(Named)), "gun carriages take none");
        Assert.That(truck.Values, Has.All.StartsWith("fits in the "));
        Assert.That(truck[Named("truck-body")], Is.EqualTo("fits in the bonnet"));
        var tank = Chassis(Preset(Combustion, "Heavy tank"));
        Assert.That(tank[Named("truck-body")], Is.EqualTo("too big for the bonnet of 1.1 x 1 x 0.8 m"));
        Assert.That(tank[Named("troop-carrier-hull")], Does.StartWith("too big"));
        Assert.That(tank[Named("heavy-tank-hull")], Is.EqualTo("fits in the engine room"));
        Assert.That(Chassis(Preset(Electric, "Heavy tank, micro-reactor", "", ("PowerKw", 30))).Where(c => c.Value.StartsWith("fits")).Select(c => c.Key),
            Is.EquivalentTo(new[] { "tank-hull", "light-tank-hull", "heavy-tank-hull", "lift-gunship-airframe" }.Select(Named)), "no reactor is small enough for a truck");
        Assert.That(server.PreviewGroundKit(red, new GroundKitSpec("", "chemical-slugthrower", new Dictionary<string, double>())).Stats, Has.None.Matches<GroundStatView>(s => s.Section == "Chassis"));

        // It can be saved, for a chassis to come; a truck with it cannot.
        string big = server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Combustion, "Heavy tank", "Big diesel"))).CommandId!;
        var preview = server.PreviewGroundDesign(red, With(game.StartingGameData, "supply-truck", big));
        Assert.That(preview.Problem, Does.Contain("Big diesel").And.Contain("does not fit"));
        Assert.That(server.SubmitCommand(red, new SaveGroundDesignCommand(_red, With(game.StartingGameData, "supply-truck", big))).Accepted, Is.False);
        Assert.That(server.PreviewGroundDesign(red, With(game.StartingGameData, "heavy-tank", big)).Problem, Is.Empty);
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
            ["troop-carrier"] = Saved(new SaveGroundKitCommand(_red, Preset(Electric, "Troop carrier, fuel cell", "Whisper"))),
            ["heavy-tank"] = Saved(new SaveGroundKitCommand(_red, Preset(Turbine, "Heavy tank", "Howler"))),
            ["tank"] = Saved(new SaveGroundKitCommand(_red, Preset(Electric, "Heavy tank, micro-reactor", "Ember"))),
        };
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Turbine, "Heavy tank", "howler"))).RejectionReason, Does.Contain("already"));
        Assert.That(server.SubmitCommand(red, new SaveGroundKitCommand(_red, Preset(Turbine, "Heavy tank", " "))).RejectionReason, Does.Contain("name"));

        // In the list that the unit designer picks an engine from, and in nobody else's.
        var listed = server.GetGroundForces(red).Components.Where(c => c.Kind == GroundPartKind.Engine && !c.ForSoldiers).ToDictionary(c => c.Id);
        Assert.That(listed.Keys, Is.SupersetOf(engines.Values.Concat(new[] { "tank-engine", "carrier-engine", "truck-engine" })));
        Assert.That((listed[engines["heavy-tank"]].Yours, listed[engines["heavy-tank"]].Template, listed[engines["heavy-tank"]].TemplateValues["PowerKw"]), Is.EqualTo((true, Turbine, 700.0)));
        Assert.That(listed[engines["tank"]].Text, Does.Contain("no fuel"));
        Assert.That(listed["tank-engine"].Text, Is.EqualTo("500 kg of fuel, 3 kg a km"), "as it was");
        Assert.That(server.GetGroundForces(blue).Components, Has.None.Matches<GroundComponentView>(c => c.Yours));

        var ids = new Dictionary<string, string>();
        foreach (var (design, engine) in engines)
        {
            var spec = With(game.StartingGameData, design, engine, "New " + design);
            var preview = server.PreviewGroundDesign(red, spec);
            Assert.That(preview.Problem, Is.Empty, design);
            var unit = preview.Stats.Where(s => s.Section == "Unit").ToDictionary(s => s.Name, s => s.Value);
            TestContext.Out.WriteLine($"{design}: {string.Join("; ", unit.Select(u => $"{u.Key}: {u.Value}"))}");
            Assert.That(unit["Speed in a fight"], Is.EqualTo("5.8 km/h"));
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
                Assert.That((piece.Driven, piece.FuelKg, piece.FuelKgPerKm), Is.EqualTo((true, part.FuelKg, part.FuelKgPerKm)));
            }
        }
    }

    // ----- driving -----

    /// <summary>The test field with tanks of this engine, "test", in place of the stock ones.</summary>
    static ClashTestField Field(GroundComponentBlueprint engine, string design = "tank")
    {
        var field = new ClashTestField(coarse: true);
        field.Data.GroundComponents["test"] = engine;
        field.Data.GroundDesigns["test"] = GroundDesigner.Draft(With(field.Data, design, "test"), field.Data, "test", 1);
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
        var stock = Drives(Field(new ClashTestField(coarse: true).Data.GroundComponents["tank-engine"]), EarthOxygenKPa);
        var strong = Drives(Field(Make(Combustion, "Tank")), EarthOxygenKPa);
        var strongest = Drives(Field(Make(Turbine, "Heavy tank", ("PowerKw", 1000), ("ExchangerPercent", 0))), EarthOxygenKPa);
        var weakField = Field(Make(Combustion, "Tank", ("PowerKw", 150)));
        var weak = Drives(weakField, EarthOxygenKPa);
        TestContext.Out.WriteLine($"metres in the best beat: stock {stock.Max():0}, strong {strong.Max():0}, strongest {strongest.Max():0}, weak {weak.Max():0}");
        Assert.That(strong, Is.EqualTo(stock));
        Assert.That(strongest, Is.EqualTo(stock));
        double kg = weakField.Data.GroundDesigns["test"].Components.Sum(c => weakField.Data.GroundComponents[c].MassKg);
        Assert.That(weak.Max() / stock.Max(), Is.EqualTo(15_000 / kg).Within(0.02));

        // It is still a vehicle with an engine, and never slower than one that is pushed.
        var piece = weakField.Runner.PieceOf("test");
        Assert.That((piece.Driven, piece.SpeedMs < weakField.Rules.VehicleSpeedMs), Is.EqualTo((true, true)));
        Assert.That(Field(Make(Combustion, "Tank", ("PowerKw", 30))).Runner.PieceOf("test").SpeedMs, Is.EqualTo(weakField.Rules.PushedSpeedMs));
        var tank = weakField.Data.GroundDesigns["tank"].Components.Select(c => weakField.Data.GroundComponents[c]).ToList();
        var engine = weakField.Data.GroundComponents["test"];
        double hull = tank.Where(c => c.Kind != GroundComponentKind.Engine).Sum(c => c.MassKg);
        Assert.That(ClashRunner.SpeedOf(tank.Where(c => c.Kind != GroundComponentKind.Engine).Append(engine).Append(engine).ToList(), false, weakField.Rules),
            Is.EqualTo(weakField.Rules.VehicleSpeedMs * 30_000 / (hull + 2 * engine.MassKg)).Within(1e-9), "two pull together");
    }

    [Test]
    public void WithoutOxygen_OnlyThoseThatNeedNoneDrive()
    {
        var diesel = Field(Make(Combustion, "Tank"));
        Assert.That(Drives(diesel, EarthOxygenKPa), Is.Not.Empty);
        Assert.That(Drives(diesel, null), Is.Not.Empty, "a battle from before the oxygen was kept");
        Assert.That(Drives(diesel, 0), Is.Empty);
        Assert.That(Drives(diesel, 5), Is.Empty);
        var cell = Field(Make(Electric, "Heavy tank, fuel cell", ("PowerKw", 400)));
        Assert.That((Drives(cell, 5).Count > 0, Drives(cell, 0).Count), Is.EqualTo((true, 0)), "thin air is enough for it");
        foreach (var engine in new[] { Make(Combustion, "Tank", ("OwnOxygen", 1)), Make(Turbine, "Heavy tank", ("OwnOxygen", 1), ("FuelKg", 600), ("ExchangerPercent", 0)), Make(Electric, "Heavy tank, micro-reactor") })
            Assert.That(Drives(Field(engine), 0), Is.Not.Empty);
        Assert.That(Drives(Field(diesel.Data.GroundComponents["tank-engine"]), 0), Is.Not.Empty, "the stock engines run anywhere, as they did");
    }

    [Test]
    public void EmptyTanksStopIt_AndAReactorHasNone()
    {
        var diesel = Field(Make(Combustion, "Tank"));
        Assert.That(Drives(diesel, EarthOxygenKPa, fuel: 0), Is.Empty);
        var reactor = Field(Make(Electric, "Heavy tank, micro-reactor"));
        Assert.That(reactor.Runner.FullAmmo(new Dictionary<string, int> { ["test"] = 3 }).Keys, Does.Not.Contain(ClashRunner.Fuel));
        Assert.That(diesel.Runner.FullAmmo(new Dictionary<string, int> { ["test"] = 3 })[ClashRunner.Fuel], Is.EqualTo(1500));
        Assert.That(Drives(reactor, EarthOxygenKPa, fuel: 0), Is.Not.Empty);
    }

    /// <summary>A day of a battle: what is gone from the tanks is what the engine burns on the way, and the day's share.</summary>
    [Test]
    public void ABattle_BurnsWhatTheEngineSays()
    {
        var burnt = new Dictionary<string, double>();
        foreach (var (name, engine) in new[] { ("diesel", Make(Combustion, "Tank", ("FuelKg", 600))), ("turbine", Make(Turbine, "Heavy tank", ("PowerKw", 400), ("ExchangerPercent", 0), ("FuelKg", 600))),
            ("fuel cell", Make(Electric, "Heavy tank, fuel cell", ("PowerKw", 400))), ("reactor", Make(Electric, "Heavy tank, micro-reactor")) })
        {
            var field = Field(engine);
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
            Assert.That(burnt[name], Is.EqualTo(3 * (engine.FuelKg * share + engine.FuelKgPerKm * km)).Within(1));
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

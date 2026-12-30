using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Fuel tanks and power supplies as parts, tankers, and what armies burn and eat on the map.</summary>
[TestFixture]
[NonParallelizable]
public class GroundFuelTests
{
    readonly ModDataStore _data = new();
    /// <summary>The world of <see cref="ArmyTests"/> with the paces, fuel and food of the game data.</summary>
    byte[] _start = Array.Empty<byte>();

    [OneTimeSetUp]
    public void TheWorld()
    {
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        _start = ArmyTests.NewWorld(marchKmPerDay: null);
    }

    // ----- parts -----

    static readonly string[] _bare = { "crewman", "crewman", "tank-track", "tank-track", "tank-gun-75mm" };

    GroundDesignBlueprint Tank(params (string Part, string Property, double Value)[] parts) => GroundDesigner.Draft(Spec("Test", parts), _data, "test", 1);

    /// <summary>A plain tank with these parts, each with a setting, or "" for as it comes.</summary>
    static GroundDesignSpec Spec(string name, params (string Part, string Property, double Value)[] parts) => new(name, "", _bare.Concat(parts.Select(p => p.Part).Distinct()).ToList(), 1)
    {
        CustomHull = new(), Fittings = parts.Where(p => p.Property != "").GroupBy(p => p.Part).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, double>)g.ToDictionary(p => p.Property, p => p.Value)),
    };

    string? Problem(params string[] parts) => GroundDesigner.Problem(Tank(parts.Select(p => (p, "", 0.0)).ToArray()), 1, _data);

    [Test]
    public void AnEngineNeedsAFuelTank_AndAMotorAPowerSupply()
    {
        Assert.That(Problem("combustion-engine"), Is.EqualTo("The Combustion engine has no fuel. Add a Fuel tank."));
        Assert.That(Problem("gas-turbine"), Does.Contain("Add a Fuel tank"));
        Assert.That(Problem("combustion-engine", "fuel-tank"), Is.Null);
        Assert.That(Problem("combustion-engine", "tanker-tank"), Does.Contain("is for others"));
        Assert.That(Problem("electric-drive"), Is.EqualTo("The Electric drive has no power. Add a Power supply."));
        Assert.That(Problem("electric-drive", "power-supply"), Is.EqualTo("The Power supply has no fuel. Add a Fuel tank."));
        Assert.That(Problem("electric-drive", "power-supply", "fuel-tank"), Is.Null);
        Assert.That(GroundDesigner.Problem(Tank(("electric-drive", "", 0), ("power-supply", "Source", 1)), 1, _data), Is.Null, "a reactor needs no tank");
    }

    [Test]
    public void APowerSupplyThatIsTooSmall_WeakensTheMotor_AndTheDesignerSaysSo()
    {
        var weak = Tank(("electric-drive", "PowerKw", 400), ("power-supply", "PowerKw", 200), ("fuel-tank", "", 0)).PartsIn(_data).ToList();
        Assert.That(GroundPropulsion.PoweredShare(weak), Is.EqualTo(0.5));
        var world = new ArmyTests.World(_start);
        using var server = new EngineGameServer(world.Game);
        var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = world.Colony("Red home").FactionOwnerID }).Session!;
        string? Said(double kw) => server.PreviewGroundDesign(red, Spec("Weak", ("electric-drive", "PowerKw", 400), ("power-supply", "PowerKw", kw), ("fuel-tank", "", 0))).Stats.SingleOrDefault(s => s.Name == "Power supply")?.Value;
        Assert.That(Said(200), Does.StartWith("TOO SMALL: it gives 200 kW, and the motors need 400 kW"));
        Assert.That(Said(400), Is.Null);
    }

    /// <summary>Each tank is hit by itself: the first takes its share of the fuel, the last stops the vehicle.</summary>
    [Test]
    public void FuelTanks_AreRoomsOfTheirOwn_InTheDamageEngine()
    {
        var two = GroundDesigner.Draft(Spec("Two", ("combustion-engine", "", 0), ("fuel-tank", "", 0)) with { Components = _bare.Concat(new[] { "combustion-engine", "fuel-tank", "fuel-tank" }).ToList() }, _data, "two", 1);
        var scene = GroundSceneBuilder.Build(two, _data);
        Assert.That(scene.Roles.Where(r => r.Value == GroundPartRole.Fuel).Select(r => r.Key), Is.EquivalentTo(new[] { "fuel-tank.1", "fuel-tank.2" }));
    }

    /// <summary>What a tank holds goes by its size alone, and it takes that room in the hull.</summary>
    [Test]
    public void AFuelTank_IsSetByItsSize_AndHoldsWhatFitsInIt()
    {
        GroundComponentBlueprint Of(double length, double width, double height, double oxygen = 0) => new GroundDesignBlueprint
        {
            Components = { "fuel-tank" }, Fittings = new() { ["fuel-tank"] = new() { ["LengthM"] = length, ["WidthM"] = width, ["HeightM"] = height, ["OwnOxygen"] = oxygen } },
        }.GearIn(_data).Single();
        foreach (var (length, width, height) in new[] { (0.33, 0.31, 0.26), (0.5, 0.5, 0.5), (1.2, 0.4, 0.3), (1.79, 1.54, 0.95), (2.4, 1.8, 1.2) })
        {
            var (plain, oxygen) = (Of(length, width, height), Of(length, width, height, 1));
            double m3 = length * width * height;
            TestContext.Out.WriteLine($"{length} x {width} x {height} m: {plain.FuelKg} kg, with oxygen {oxygen.FuelKg} kg");
            Assert.That((plain.FuelKg, oxygen.FuelKg), Is.EqualTo((Math.Round(m3 * 840 / 1.1), Math.Round(m3 * 1000 / 1.1))));
            Assert.That((plain.MassKg, oxygen.MassKg), Is.EqualTo((1.05 * plain.FuelKg, 1.15 * oxygen.FuelKg)).Within(0.051));
            Assert.That((plain.FuelBurnShare, oxygen.FuelBurnShare), Is.EqualTo((1.0, 4.4)));
            Assert.That(plain.SizeM, Is.EqualTo(new[] { length, width, height }));
        }
        Assert.That((Of(0.33, 0.31, 0.26).FuelKg, Of(2.4, 1.8, 1.2).FuelKg), Is.EqualTo((20.0, 3959.0)), "from a small one to more than a tanker");
        foreach (var stock in _data.GroundComponents.Values.Where(c => c.Kind == GroundComponentKind.FuelTank))
        {
            var made = GroundKitDesigner.Make(_data.GroundKitTemplates["fuel-tank"], new GroundKitSpec("", "fuel-tank", stock.TemplateValues), "test", null).Part;
            Assert.That((made.FuelKg, made.MassKg, made.HitPoints, made.FuelForOthers), Is.EqualTo((stock.FuelKg, stock.MassKg, stock.HitPoints, stock.FuelForOthers)), stock.UniqueID);
            Assert.That(made.SizeM, Is.EqualTo(stock.SizeM), stock.UniqueID);
        }
        // A wide one makes the hull wider, and a long one longer.
        (double Long, double Wide) Hull(string side, double metres)
        {
            var levels = Tank(("combustion-engine", "", 0), ("fuel-tank", side, metres)).CustomHull!.Hull.Hull!.Blocks[0].Levels;
            return (levels.Max(l => l.FrontM) - levels.Min(l => l.RearM), 2 * levels.Max(l => l.HalfWidthM));
        }
        Assert.That(Hull("WidthM", 1.8).Wide, Is.GreaterThan(Hull("WidthM", 0.76).Wide + 0.1));
        Assert.That(Hull("LengthM", 2.4).Long, Is.GreaterThan(Hull("LengthM", 0.82).Long + 0.5));
    }

    static readonly double[][] _unequal = { new[] { 0.82, 0.76, 0.63 }, new[] { 1.6, 0.76, 0.63 }, new[] { 0.4, 0.76, 0.3 } };

    /// <summary>A plain tank with three fuel tanks: the first as it comes, the second long and the third small.</summary>
    static GroundDesignSpec Unequal(string name) => Spec(name, ("combustion-engine", "", 0), ("fuel-tank", "LengthM.2", 1.6), ("fuel-tank", "LengthM.3", 0.4), ("fuel-tank", "HeightM.3", 0.3)) with
        { Components = _bare.Concat(new[] { "combustion-engine", "fuel-tank", "fuel-tank", "fuel-tank" }).ToList() };

    static double[][] TankSizes(GroundDesignBlueprint design, ModDataStore data) => design.PartsIn(data).Where(p => p.Kind == GroundComponentKind.FuelTank).Select(p => p.SizeM).ToArray();

    [Test]
    public void EachFuelTank_HasASizeOfItsOwn_AndTheTotalsAddUp()
    {
        var design = GroundDesigner.Draft(Unequal("Unequal"), _data, "unequal", 1);
        var parts = design.PartsIn(_data).ToList();
        var tanks = parts.Where(p => p.Kind == GroundComponentKind.FuelTank).ToList();
        Assert.That(TankSizes(design, _data), Is.EqualTo(_unequal));
        var kg = _unequal.Select(m => Math.Round(m[0] * m[1] * m[2] * 840 / 1.1)).ToArray();
        Assert.That(tanks.Select(t => t.FuelKg), Is.EqualTo(kg));
        // The room of each in the hull and in the damage engine.
        var modules = GroundSceneBuilder.Build(design, _data).Scene.Modules!;
        for (int i = 0; i < 3; i++)
        {
            Assert.That(tanks[i].MassKg, Is.EqualTo(1.05 * kg[i]).Within(0.051));
            var room = modules.Single(m => m.SlotId == "fuel-tank." + (i + 1));
            Assert.That((room.MassKg, room.VolumeM3), Is.EqualTo((tanks[i].MassKg, _unequal[i][0] * _unequal[i][1] * _unequal[i][2])).Within(0.001));
        }

        // What is to be made, against the same with all as they come: besides the hull only the tanks differ.
        var alike = GroundDesigner.Draft(Unequal("Alike") with { Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>>() }, _data, "alike", 1);
        double Kit(GroundDesignBlueprint of) => ArmyRaising.CostOf(of, _data).KitKg - of.CustomHull!.Hull.MassKg;
        Assert.That(Kit(design) - Kit(alike), Is.EqualTo(tanks.Sum(t => t.MassKg) - 3 * _data.GroundComponents["fuel-tank"].MassKg).Within(0.01));

        // Raised, on the march and filled up. What is more than it needs for itself is for others.
        static double All(IEnumerable<GroupState> groups) => groups.Sum(g => g.Ammo[ClashRunner.Fuel] + g.Ammo[ClashRunner.CargoFuel]);
        var world = new ArmyTests.World(_start);
        var home = world.Colony("Red home");
        string saved = GroundDesigner.Save(world.Game, home.FactionOwnerID, Unequal("Unequal"), out string problem) ?? throw new AssertionException(problem);
        string group = GroundFormations.Save(world.Game, home.FactionOwnerID, new GroundGroupSpec("", "Two", new Dictionary<string, int> { [saved] = 2 }), out _)!;
        var army = Out(world, (group, 1));
        var runner = world.Game.GroundCombat.Runner;
        double full = 2 * kg.Sum(), burns = 2 * GroundPropulsion.BurnOf(parts);
        Assert.That(All(Army(army).Groups), Is.EqualTo(full).Within(1));
        Assert.That(GroundFuel.KmLeft(Army(army).Groups, runner), Is.EqualTo(full / burns).Within(0.5));
        Assert.That(All(GroundFuel.Burn(Army(army).Groups, runner, 50)), Is.EqualTo(full - 50 * burns).Within(3));
        Fill(army, ClashRunner.Fuel, 10);
        Fill(army, ClashRunner.CargoFuel, 0);
        var fuel = world.Game.Factions[home.FactionOwnerID].Need<FactionInfoDB>().Data.CargoGoods.GetAny(GroundArmyUpkeep.CampaignFuelId)!;
        CargoTransferProcessor.AddRemoveCargoMass(home, fuel, 10_000);
        GroundFuel.Restock(Army(army), home);
        Assert.That(All(Army(army).Groups), Is.EqualTo(full).Within(1));
    }

    [Test]
    public void TheSizeOfEachTank_IsSaved_AndASaveFromBeforeKeepsTheOneOfAll()
    {
        var world = new ArmyTests.World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        string Own(GroundDesignSpec spec) => GroundDesigner.Save(world.Game, red, spec, out string problem) ?? throw new AssertionException(problem);
        string unequal = Own(Unequal("Unequal"));
        string shared = Own(Unequal("Shared") with { Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["fuel-tank"] = new Dictionary<string, double> { ["LengthM"] = 1.2 } } });
        var data = Game.Load(new System.IO.MemoryStream(ArmyTests.Save(world.Game))).StartingGameData;
        Assert.That(TankSizes(data.GroundDesigns[unequal], data), Is.EqualTo(_unequal));

        // The template of a save from before says nothing of each.
        var json = JObject.Parse(Game.Save(world.Game));
        var template = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null)["GroundKitTemplates"]!["fuel-tank"]!;
        foreach (var property in template["Properties"]!.Take(3))
            Assert.That(((JObject)property).Remove("Each"), Is.True);
        data = GameSetup.LoadSaveJson(json.ToString()).Item1.StartingGameData;
        Assert.That(TankSizes(data.GroundDesigns[shared], data), Is.EqualTo(Enumerable.Repeat(new[] { 1.2, 0.76, 0.63 }, 3)));
        Assert.That(data.GroundKitTemplates["fuel-tank"].Properties.Where(p => p.Each).Select(p => p.Id), Is.EqualTo(new[] { "LengthM", "WidthM", "HeightM" }), "and each can have its own now");
    }

    // ----- old saves -----

    /// <summary>What the engines were in the game data when the fuel was in them.</summary>
    static readonly Dictionary<string, (double Kg, double FuelKg, double[] SizeM)> _whole = new()
    {
        ["tank-engine"] = (1300, 500, new[] { 1.5, 1.1, 0.9 }), ["carrier-engine"] = (800, 300, new[] { 1.0, 0.95, 0.8 }), ["truck-engine"] = (600, 150, new[] { 1.0, 0.8, 0.8 }),
        ["combustion-engine"] = (835, 300, new[] { 1.07, 0.97, 0.81 }), ["gas-turbine"] = (1035, 500, new[] { 1.2, 1.09, 0.91 }), ["electric-drive"] = (870, 200, new[] { 1.05, 0.96, 0.8 }),
    };

    [Test]
    public void AnOldSave_GetsTanksAndPowerSupplies_AndItsVehiclesWeighAndReachAsBefore()
    {
        var world = new ArmyTests.World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        string Own(string name, params (string, string, double)[] parts) => GroundDesigner.Save(world.Game, red, Spec(name, parts), out string problem) ?? throw new AssertionException(problem);
        string diesel = Own("Diesel", ("combustion-engine", "PowerKw", 400), ("fuel-tank", "LengthM", 1.64));
        string cell = Own("Cell", ("electric-drive", "PowerKw", 400), ("power-supply", "PowerKw", 400), ("fuel-tank", "LengthM", 1.09));
        string reactor = Own("Reactor", ("electric-drive", "PowerKw", 600), ("power-supply", "Source", 1), ("power-supply", "PowerKw", 600));
        var ids = new[] { diesel, cell, reactor, "tank", "troop-carrier", "supply-truck", "landing-ship" };
        static (double Kg, double Km, double FuelKg) Of(ModDataStore data, string id)
        {
            var parts = data.GroundDesigns[id].PartsIn(data).ToList();
            return (parts.Sum(p => p.MassKg), parts.Sum(p => p.FuelKg) / GroundPropulsion.BurnOf(parts), parts.Sum(p => p.FuelKg));
        }
        var before = ids.ToDictionary(i => i, i => Of(world.Game.StartingGameData, i));

        // As it was saved then: the tanks and the power supplies in the engines, and set there.
        var json = JObject.Parse(Game.Save(world.Game));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        var parts = (JObject)store["GroundComponents"]!;
        var split = parts.Properties().Where(p => p.Value is JObject).Where(p => p.Value["Kind"]?.ToString() is var kind && (kind == ((int)GroundComponentKind.FuelTank).ToString() || kind == ((int)GroundComponentKind.PowerSupply).ToString() || kind is "FuelTank" or "PowerSupply")).Select(p => p.Name).ToHashSet();
        Assert.That(split.Count, Is.EqualTo(5));
        foreach (string id in split)
            parts.Remove(id);
        foreach (var (id, was) in _whole)
            (parts[id]!["MassKg"], parts[id]!["FuelKg"], parts[id]!["SizeM"]) = (was.Kg, was.FuelKg, new JArray(was.SizeM));
        (parts["electric-drive"]!["NeedsKw"], parts["electric-drive"]!["FuelKgPerKm"], parts["electric-drive"]!["NeedsOxygenKPa"]) = (0, 0.743, 4);
        var templates = (JObject)store["GroundKitTemplates"]!;
        templates.Remove("fuel-tank");
        templates.Remove("power-supply");
        foreach (string id in new[] { "combustion-engine", "gas-turbine", "electric-drive" })
            ((JArray)templates[id]!["Properties"]!).Add(new JObject { ["Id"] = "FuelKg", ["Name"] = "Fuel tanks", ["Min"] = 20, ["Max"] = 2000, ["Default"] = 300 });
        foreach (var rules in ((JObject)store["GroundCombatRules"]!).PropertyValues().OfType<JObject>())
            ((JObject)rules["LostAtDamage"]!).Remove("Fuel");
        ((JObject)store["GroundDesigns"]!).Remove("fuel-truck");
        ((JObject)store["GroundGroups"]!).Remove("fuel-column");
        foreach (var formation in ((JObject)store["GroundFormations"]!).PropertyValues().OfType<JObject>())
            (formation["Groups"] as JObject)?.Remove("fuel-column");
        foreach (var design in ((JObject)store["GroundDesigns"]!).PropertyValues().OfType<JObject>())
        {
            foreach (var part in ((JArray)design["Components"]!).Where(c => split.Contains(c.ToString())).ToList())
                part.Remove();
            foreach (var place in design.SelectTokens("..Places").OfType<JArray>().SelectMany(p => p).Where(p => split.Contains(p["Component"]!.ToString())).ToList())
                place.Remove();
            if (design["Fittings"] is JObject fittings)
                foreach (string id in split)
                    fittings.Remove(id);
        }
        // What was set on the engine then.
        void Set(string design, string engine, params (string, double)[] values)
        {
            var fittings = (JObject)store["GroundDesigns"]![design]!["Fittings"]!;
            foreach (var (property, value) in values)
                fittings[engine]![property] = value;
        }
        // Petrol, of which there is as much now, of the one fuel.
        Set(diesel, "combustion-engine", ("FuelKg", 600), ("Fuel", 1));
        parts["tank-engine"]!["TemplateValues"]!["Fuel"] = 1;
        parts["tank-engine"]!["FuelKgPerKm"] = 3 * 0.3 / 0.23;
        // One from before parts were adjusted keeps its engine whole.
        const string howitzer = "self-propelled-howitzer";
        ((JObject)store["GroundDesigns"]![howitzer]!).Remove("Fittings");
        // Then there was one track on each side.
        foreach (var further in store["GroundDesigns"]![howitzer]!["Components"]!.Where(c => (string?)c == "tank-track").Skip(2).ToList())
            further.Remove();
        Set(cell, "electric-drive", ("FuelKg", 400));
        Set(reactor, "electric-drive", ("Source", 1));

        var (game, _) = GameSetup.LoadSaveJson(json.ToString());
        var data = game.StartingGameData;
        foreach (string id in ids)
        {
            var now = Of(data, id);
            TestContext.Out.WriteLine($"{data.GroundDesigns[id].Name}: {before[id]} -> {now}; {string.Join(", ", data.GroundDesigns[id].Components)}");
            Assert.That(now.Kg, Is.EqualTo(before[id].Kg).Within(5).Percent, id);
            Assert.That(now.FuelKg, Is.EqualTo(before[id].FuelKg).Within(1).Percent, id);
            if (id != reactor)
                Assert.That(now.Km, Is.EqualTo(before[id].Km).Within(3).Percent, id);
            Assert.That(GroundDesigner.Problem(data.GroundDesigns[id], 1, data), Is.Null, id);
        }
        Assert.That(data.GroundDesigns[diesel].Components, Does.Contain("fuel-tank").And.None.EqualTo("power-supply"));
        Assert.That(data.GroundDesigns[cell].Components, Is.SupersetOf(new[] { "fuel-tank", "power-supply" }));
        Assert.That(data.GroundDesigns[reactor].Components, Does.Contain("power-supply").And.None.EqualTo("fuel-tank"));
        Assert.That(data.GroundCombatRules[CoreIds.GroundCombatRules].LostAtDamage.Keys, Does.Contain(GroundPartRole.Fuel));
        Assert.That(data.GroundDesigns[diesel].Fittings!.Values.SelectMany(f => f.Keys), Does.Not.Contain("FuelKg").And.Not.Contain("Fuel"));
        Assert.That(data.GroundDesigns[howitzer].Components, Does.Contain("with-tank-tank-engine").And.None.EqualTo("large-fuel-tank"));
        Assert.That((data.GroundComponents["with-tank-tank-engine"].FuelKg, data.GroundComponents["with-tank-tank-engine"].FuelKgPerKm), Is.EqualTo((500.0, 3.0)));
        // And once more, which changes nothing.
        var again = Game.Load(new System.IO.MemoryStream(ArmyTests.Save(game))).StartingGameData;
        foreach (string id in ids)
            Assert.That(Of(again, id), Is.EqualTo(Of(data, id)), id);
        Assert.That(again.GroundDesigns[howitzer].Components, Is.EqualTo(data.GroundDesigns[howitzer].Components));
        Assert.That(again.GroundComponents.Keys, Is.EquivalentTo(data.GroundComponents.Keys));
    }

    /// <summary>What was set on a tank while it was set by the kilogram, and what it holds after it.</summary>
    static readonly (string Name, string Part, (string Property, double Value)[] Then, double Kg, bool Oxygen, bool ForOthers)[] _byTheKilogram =
    {
        ("Diesel", "fuel-tank", new[] { ("FuelKg", 600.0) }, 600, false, false), ("Petrol", "fuel-tank", new[] { ("FuelKg", 600.0), ("Fuel", 1) }, 600, false, false),
        ("Only petrol", "fuel-tank", new[] { ("Fuel", 1.0) }, 300, false, false), ("Only oxygen", "fuel-tank", new[] { ("OwnOxygen", 1.0) }, 300, true, false),
        ("Oxygen", "large-fuel-tank", new[] { ("FuelKg", 900.0), ("Fuel", 1), ("OwnOxygen", 1) }, 900, true, false), ("Smallest", "small-fuel-tank", new[] { ("FuelKg", 20.0) }, 20, false, false),
        ("Largest", "fuel-tank", new[] { ("FuelKg", 2000.0) }, 2000, false, false), ("For others", "fuel-tank", new[] { ("ForOthers", 1.0) }, 300, false, true), ("As it comes", "fuel-tank", Array.Empty<(string, double)>(), 300, false, false),
    };

    /// <summary>The nine as they are designed now. One for others has another tank for its own engine.</summary>
    static IEnumerable<GroundDesignSpec> Tanked() => _byTheKilogram.Select(t =>
    {
        var parts = GroundTankShape.Holding(t.Kg, t.Oxygen).Select(s => (t.Part, s.Key, s.Value)).Append((t.Part, "OwnOxygen", t.Oxygen ? 1 : 0)).Append((t.Part, "ForOthers", t.ForOthers ? 1 : 0)).Append(("combustion-engine", "", 0));
        return Spec(t.Name, (t.ForOthers ? parts.Append(("small-fuel-tank", "", 0)) : parts).ToArray());
    });

    static void AreAsTheyWere(ModDataStore data)
    {
        foreach (var (name, part, _, kg, oxygen, others) in _byTheKilogram)
        {
            var design = data.GroundDesigns.Values.Single(d => d.Name == name);
            var tank = design.PartsIn(data).Single(p => p.UniqueID == part);
            TestContext.Out.WriteLine($"{name}: {tank.FuelKg} kg, {string.Join(" x ", tank.SizeM)} m");
            Assert.That((tank.FuelKg, tank.OwnOxygen, tank.FuelForOthers, tank.FuelBurnShare), Is.EqualTo((kg, oxygen, others, oxygen ? 4.4 : 1)), name);
            double m3 = 1.1 * kg / (oxygen ? 1000 : 840), high = Math.Min(0.95, 0.8 * Math.Pow(m3 / 0.8, 0.3333)), wide = Math.Sqrt(m3 / high / 1.1);
            Assert.That(tank.SizeM, Is.EqualTo(new[] { 1.1 * wide, wide, high }).Within(0.0101), name);
            Assert.That(GroundDesigner.Problem(design, 1, data), Is.Null, name);
            Assert.That(design.Fittings!.GetValueOrDefault(part)?.Keys.ToList() ?? new(), Does.Not.Contain("FuelKg").And.Not.Contain("Fuel"), name);
        }
    }

    [Test]
    public void ASaveWithTanksByTheKilogram_GetsThemByTheirSize_Once()
    {
        var world = new ArmyTests.World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        foreach (var spec in Tanked())
            Assert.That(GroundDesigner.Save(world.Game, red, spec, out string problem), Is.Not.Null, problem);
        var json = JObject.Parse(Game.Save(world.Game));
        var store = json.Descendants().OfType<JObject>().Single(o => o["GroundKitTemplates"] != null);
        var properties = (JArray)store["GroundKitTemplates"]!["fuel-tank"]!["Properties"]!;
        foreach (var side in properties.Take(3).ToList())
            side.Remove();
        properties.AddFirst(new JObject { ["Id"] = "Fuel", ["Name"] = "Fuel", ["Options"] = new JArray("Diesel", "Petrol") });
        properties.AddFirst(new JObject { ["Id"] = "FuelKg", ["Name"] = "Holds", ["Min"] = 20, ["Max"] = 2000, ["Default"] = 300 });
        foreach (var (id, kg, others, size) in new[] { ("fuel-tank", 300, 0, new[] { 0.83, 0.75, 0.63 }), ("small-fuel-tank", 150, 0, new[] { 0.66, 0.6, 0.5 }), ("large-fuel-tank", 500, 0, new[] { 0.98, 0.89, 0.75 }), ("tanker-tank", 2000, 1, new[] { 1.74, 1.58, 0.95 }) })
            (store["GroundComponents"]![id]!["TemplateValues"], store["GroundComponents"]![id]!["SizeM"]) = (new JObject { ["FuelKg"] = kg, ["Fuel"] = 0, ["OwnOxygen"] = 0, ["ForOthers"] = others }, new JArray(size));
        foreach (var t in _byTheKilogram)
        {
            var fittings = (JObject)((JObject)store["GroundDesigns"]!).PropertyValues().OfType<JObject>().Single(d => d["Name"]!.ToString() == t.Name)["Fittings"]!;
            fittings.Remove(t.Part);
            if (t.Then.Length > 0)
                fittings[t.Part] = JObject.FromObject(t.Then.ToDictionary(v => v.Property, v => v.Value));
        }

        var (game, _) = GameSetup.LoadSaveJson(json.ToString());
        var data = game.StartingGameData;
        Assert.That(data.GroundKitTemplates["fuel-tank"].Properties.Select(p => p.Id), Is.EqualTo(new[] { "LengthM", "WidthM", "HeightM", "OwnOxygen", "ForOthers" }));
        AreAsTheyWere(data);
        Assert.That(data.GroundDesigns["fuel-truck"].PartsIn(data).Single(p => p.UniqueID == "tanker-tank").FuelKg, Is.EqualTo(2000));

        var again = Game.Load(new System.IO.MemoryStream(ArmyTests.Save(game))).StartingGameData;
        AreAsTheyWere(again);
        foreach (var t in _byTheKilogram)
        {
            var (one, two) = (data.GroundDesigns.Values.Single(d => d.Name == t.Name), again.GroundDesigns.Values.Single(d => d.Name == t.Name));
            Assert.That(JToken.DeepEquals(JToken.FromObject(two.Fittings!), JToken.FromObject(one.Fittings!)), Is.True, t.Name);
            Assert.That(two.CustomHull!.Hull.MassKg, Is.EqualTo(one.CustomHull!.Hull.MassKg), t.Name);
        }
        foreach (string id in new[] { "fuel-tank", "small-fuel-tank", "large-fuel-tank", "tanker-tank" })
            Assert.That(again.GroundComponents[id].TemplateValues, Is.EquivalentTo(data.GroundComponents[id].TemplateValues), id);
    }

    [Test]
    public void AProfileWithTanksByTheKilogram_OrInTheEngine_GetsThemByTheirSize_AndANewOneKeepsIts()
    {
        string folder = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "tank-profiles-" + Guid.NewGuid());
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            var world = new ArmyTests.World(_start);
            var faction = world.Game.Factions[world.Colony("Red home").FactionOwnerID];
            string profile = FactionProfileStore.CreateNew(folder, new FactionProfileData { Name = "Tankers", LibraryEnabled = true });
            FactionProfileLibrary.AttachAndApply(world.Game, faction, folder, profile);
            using (var server = new EngineGameServer(world.Game))
            {
                var red = server.Connect(new ConnectRequest { PlayerName = "Red", FactionId = faction.Id }).Session!;
                foreach (var spec in Tanked().Append(Spec("In the engine", ("combustion-engine", "", 0), ("fuel-tank", "", 0))).Append(Spec("New", ("combustion-engine", "", 0), ("fuel-tank", "OwnOxygen", 1))))
                {
                    var saved = server.SubmitCommand(red, new SaveGroundDesignCommand(faction.Id, spec));
                    Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
                }
            }
            // As they were written then.
            var disk = FactionProfileStore.Load(folder, profile)!;
            Assert.That(disk.GroundDesigns.All(d => d.TanksBySize), Is.True);
            foreach (var saved in disk.GroundDesigns.Where(d => d.Name != "New"))
            {
                saved.TanksBySize = false;
                if (saved.Name == "In the engine")
                {
                    saved.Components.Remove("fuel-tank");
                    saved.Fittings!["combustion-engine"] = new() { ["FuelKg"] = 600, ["Fuel"] = 1 };
                    continue;
                }
                var then = _byTheKilogram.Single(t => t.Name == saved.Name);
                saved.Fittings![then.Part] = then.Then.ToDictionary(v => v.Property, v => v.Value);
            }
            FactionProfileStore.Save(folder, disk, profile);

            var next = new ArmyTests.World(_start);
            FactionProfileLibrary.AttachAndApply(next.Game, next.Game.Factions[next.Colony("Red home").FactionOwnerID], folder, profile);
            var data = next.Game.StartingGameData;
            AreAsTheyWere(data);
            GroundComponentBlueprint Of(string name) => data.GroundDesigns.Values.Single(d => d.Name == name).PartsIn(data).Single(p => p.UniqueID == "fuel-tank");
            Assert.That((Of("In the engine").FuelKg, Of("In the engine").FuelBurnShare), Is.EqualTo((600.0, 1.0)));
            Assert.That((Of("New").FuelKg, Of("New").OwnOxygen), Is.EqualTo((357.0, true)), "as large as it was made");
            Assert.That(Of("New").SizeM, Is.EqualTo(_data.GroundComponents["fuel-tank"].SizeM));
        }
        finally { System.IO.Directory.Delete(folder, true); }
    }

    // ----- battles -----

    static GroupState Drained(GroupState g, int fuel) => g with { Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Fuel ? fuel : a.Value) };

    /// <summary>The supply points of trucks are no fuel, and a tanker has some for others.</summary>
    [Test]
    public void InABattle_SupplyTrucksBringNoFuel_AndATankerDoes()
    {
        var field = new ClashTestField(coarse: true);
        (int Fuel, int Cargo) Morning(params string[] trucks)
        {
            var terrain = field.Terrain(1);
            var battle = new GroundBattle { Seed = 1, AirDensityKgM3 = 1.2, OxygenKPa = 21, Terrain = terrain, ObjectiveM = terrain.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact };
            GroupState Group(string of) => GroupState.Fresh(1, field.Data.GroundGroups[of], 1, default, 0, 0, field.Runner);
            var tanks = Drained(Group("tank-squad"), 600);
            battle.Join(field.Runner, 0, "Red army", new[] { tanks }.Concat(trucks.Select(Group)).ToList(), ArmyPosture.Defend, 180, ClashTestField.Contact, 250);
            battle.Join(field.Runner, 1, "Blue army", new[] { Group("rifle-section") }, ArmyPosture.Defend, 0, ClashTestField.Contact, 250);
            battle.OpenWindow(field.Runner);
            battle.CloseWindow(field.Runner);
            battle.OpenWindow(field.Runner);
            var groups = battle.Armies[0].Groups;
            return (groups.Single(g => g.GroupDesignId == "tank-squad").Ammo[ClashRunner.Fuel], groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel)));
        }
        var (alone, supplied, fuelled) = (Morning(), Morning("supply-column"), Morning("fuel-column"));
        TestContext.Out.WriteLine($"alone {alone}, with supplies {supplied}, with a tanker {fuelled}");
        Assert.That(supplied.Fuel, Is.LessThanOrEqualTo(600), "supply points are ammunition, spares, food and water");
        Assert.That(alone.Fuel, Is.LessThanOrEqualTo(600));
        Assert.That(fuelled.Fuel, Is.GreaterThan(1000));
    }

    /// <summary>Tankers stay well behind the line, so in a clash they fill those who are there too: here empty supply trucks.</summary>
    [Test]
    public void InAClash_ATankerFillsTheTanksOfThoseBesideIt()
    {
        var field = new ClashTestField(coarse: true);
        var terrain = field.Terrain(1);
        GroupState Group(int id, string of, double x) => GroupState.Fresh(id, field.Data.GroundGroups[of], 1, new Vec2d(x, 2000), 0, 0, field.Runner);
        var report = field.Runner.Run(new ClashSetup(1, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { Drained(Group(1, "supply-column", 400), 100), Group(2, "fuel-column", 400), Group(3, "tank-squad", 1000) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 2000), new[] { Group(101, "rifle-section", 5500) }),
        }));
        var filled = report.Events.OfType<GroupRefuelled>().Single(e => e.GroupId == 1);
        Assert.That((filled.FromGroupId, filled.FuelKg), Is.EqualTo((2, 500)));
        var end = report.Sides[0].End.ToDictionary(g => g.Id);
        Assert.That((end[1].Ammo[ClashRunner.Fuel], end[2].Ammo[ClashRunner.CargoFuel]), Is.EqualTo((600, 4000 - 500)));
        Assert.That(ClashLog.Write(report, field.Data), Does.Contain("500 kg of fuel"));
    }

    // ----- marches -----

    static ArmyDB Army(Entity army) => army.Need<ArmyDB>();
    static int Has(Entity army, string what) => Army(army).Groups.Sum(g => g.Ammo.GetValueOrDefault(what));
    static void Fill(Entity army, string what, int each) => Army(army).Groups = Army(army).Groups.Select(g => g.Ammo.ContainsKey(what)
        ? g with { Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Key == what ? each : a.Value) } : g).ToList();

    /// <summary>An army far from any colony, that has eaten and burnt nothing yet.</summary>
    static Entity Out(ArmyTests.World world, params (string Group, int Count)[] groups)
    {
        world.Game.Settings.FreeArmies = true;
        var army = GroundArmies.Raise(world.Colony("Red home"), "Red army", groups.ToDictionary(g => g.Group, g => g.Count), ArmyPosture.Defend);
        Army(army).StandAt(new RoutePoint(-3, 22), world.Now);
        GroundArmies.Plan(army, world.Now);
        return army;
    }

    [Test]
    public void AMarch_BurnsTheFuelOfTheEngines_AndFootSoldiersBurnNone()
    {
        var world = new ArmyTests.World(_start);
        var army = Out(world, ("tank-squad", 1));
        double perKm = 3 * world.Game.GroundCombat.Runner.PieceOf("tank").FuelKgPerKm;
        Assert.That((Has(army, ClashRunner.Fuel), perKm), Is.EqualTo((1500, 9.0)));
        Assert.That(GroundArmies.March(army, new RoutePoint(-3, 22.6)), Is.True);
        double km = LandRoutes.LengthKm(Army(army).Route, GroundArmies.RadiusM(GroundArmies.BodyOf(army)));
        world.Run(TimeSpan.FromHours(12));
        Assert.That(Army(army).Marching, Is.False);
        Assert.That(Has(army, ClashRunner.Fuel), Is.EqualTo(1500 - km * perKm).Within(2));
    }

    [Test]
    public void WhenAGroupHasRunDry_TheArmyWalks_UntilItGetsFuel()
    {
        var world = new ArmyTests.World(_start);
        var rules = GroundArmies.RulesOf(world.Game);
        var army = Out(world, ("tank-squad", 1));
        Fill(army, ClashRunner.Fuel, 900);
        Assert.That(GroundArmies.March(army, new RoutePoint(-3, 25)), Is.True);
        Assert.That(Army(army).KmPerDay, Is.EqualTo(GroundHasteTests.KmPerDay(world.Game.StartingGameData, "tank")));
        world.Run(TimeSpan.FromHours(20));
        Assert.That((Army(army).Marching, Has(army, ClashRunner.Fuel), Army(army).KmPerDay), Is.EqualTo((true, 0, rules.MarchKmPerDay)), "after 100 km");
        Assert.That(Army(army).Fastest(rules), Is.LessThanOrEqualTo(rules.MarchKmPerDay + 1e-9));
        var body = GroundArmies.BodyOf(army);
        double radius = GroundArmies.RadiusM(body);
        Assert.That(LandRoutes.DistanceKm(new RoutePoint(-3, 22), Army(army).PlaceAt(world.Now, rules, radius), radius), Is.InRange(85, 135));

        // A tanker comes to it.
        Army(army).Groups.Add(GroupState.Fresh(2, world.Game.StartingGameData.GroundGroups["fuel-column"], 1, default, 0, 0, world.Game.GroundCombat.Runner));
        world.Run(TimeSpan.FromDays(1.1));
        Assert.That(Has(army, ClashRunner.Fuel), Is.GreaterThan(1000));
        Assert.That(Has(army, ClashRunner.CargoFuel), Is.LessThan(4000));
        Assert.That(!Army(army).Marching || Army(army).KmPerDay > rules.MarchKmPerDay, Is.True, "and it drives again");
    }

    [Test]
    public void ATankerOfTheArmy_KeepsItGoing()
    {
        var world = new ArmyTests.World(_start);
        var army = Out(world, ("tank-squad", 1), ("fuel-column", 1));
        Fill(army, ClashRunner.Fuel, 300);
        var runner = world.Game.GroundCombat.Runner;
        double burns = 3 * runner.PieceOf("tank").FuelKgPerKm + 2 * runner.PieceOf("fuel-truck").FuelKgPerKm;
        Assert.That(GroundFuel.KmLeft(Army(army).Groups, runner), Is.EqualTo((600 + 4000) / burns).Within(0.1));
        var after = GroundFuel.Burn(Army(army).Groups, runner, 60);
        Assert.That(after.All(g => g.Ammo[ClashRunner.Fuel] > 0), Is.True);
        Assert.That(after.Sum(g => g.Ammo[ClashRunner.Fuel] + g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel)), Is.EqualTo(4600 - 60 * burns).Within(3), "none is lost");
    }

    [Test]
    public void AtAColonyOfItsOwn_AnArmyIsFilledUp_FromTheHydrocarbonsThere()
    {
        var world = new ArmyTests.World(_start);
        world.Game.Settings.FreeArmies = true;
        var home = world.Colony("Red home");
        var army = GroundArmies.Raise(home, "Red army", new Dictionary<string, int> { ["tank-squad"] = 1, ["fuel-column"] = 1 }, ArmyPosture.Defend);
        world.Game.Settings.FreeArmies = false;
        Fill(army, ClashRunner.Fuel, 100);
        Assert.That(GroundFuel.ColonyAt(army, world.Now), Is.EqualTo(home));
        GroundArmyUpkeep.DrawByGoodId(home, GroundArmyUpkeep.CampaignFuelId, ArmyRaising.StockKg(home, GroundArmyUpkeep.CampaignFuelId));
        GroundFuel.Restock(Army(army), home);
        Assert.That(Has(army, ClashRunner.Fuel), Is.EqualTo(200), "there is none to be had");
        var fuel = world.Game.Factions[home.FactionOwnerID].Need<FactionInfoDB>().Data.CargoGoods.GetAny(GroundArmyUpkeep.CampaignFuelId)!;
        CargoTransferProcessor.AddRemoveCargoMass(home, fuel, 10_000);
        double had = ArmyRaising.StockKg(home, GroundArmyUpkeep.CampaignFuelId);
        Assume.That(had, Is.GreaterThan(2000));
        GroundFuel.Restock(Army(army), home);
        Assert.That(Has(army, ClashRunner.Fuel), Is.EqualTo(1800));
        Assert.That(had - ArmyRaising.StockKg(home, GroundArmyUpkeep.CampaignFuelId), Is.EqualTo(1600).Within(5));
        Assert.That(GroundFuel.ColonyAt(Out(world, ("tank-squad", 1)), world.Now), Is.Null);
    }

    // ----- food and water -----

    [Test]
    public void AwayFromHome_AnArmyEatsItsSupplies_AndTwiceAsMuchOnFoot()
    {
        var world = new ArmyTests.World(_start);
        var data = world.Game.StartingGameData;
        var walkers = Out(world, ("rifle-section", 4), ("supply-column", 1));
        Assert.That(GroundRations.KgPerPersonPerDay, Is.EqualTo(2), "1.5 kg of water and half a kilo of food");
        // 40 riflemen and 8 in the trucks.
        double standing = GroundRations.KgPerDay(Army(walkers), data);
        Assert.That(standing, Is.EqualTo(48 * GroundRations.KgPerPersonPerDay).Within(1e-6));
        int had = Has(walkers, ClashRunner.Supplies);
        world.Run(TimeSpan.FromDays(3));
        Assert.That(had - Has(walkers, ClashRunner.Supplies), Is.EqualTo(3 * standing).Within(standing + 5));
        Assert.That(Army(walkers).Groups.All(g => g.Morale == 100 && g.HungryDays == 0), Is.True);

        Assert.That(GroundArmies.March(walkers, new RoutePoint(-3, 24)), Is.True);
        Assert.That(GroundRations.KgPerDay(Army(walkers), data), Is.EqualTo(88 * GroundRations.KgPerPersonPerDay).Within(1e-6), "twice for the 40 who walk");
        var riders = Out(world, ("rifle-section", 2), ("troop-carrier-squad", 1));
        double sitting = GroundRations.KgPerDay(Army(riders), data);
        Assert.That(GroundArmies.March(riders, new RoutePoint(-3, 24)), Is.True);
        Assert.That(GroundRations.KgPerDay(Army(riders), data), Is.EqualTo(sitting).And.EqualTo(2 * GroundArmyUpkeep.SoldiersIn(Army(riders).Groups, data)).Within(1e-6), "nobody walks, and the crews eat as at rest");
    }

    /// <summary>Nothing was planned for the days of an army in a save from before they counted.</summary>
    [Test]
    public void AnArmyOfAnOldSave_BeginsToEat()
    {
        var world = new ArmyTests.World(_start);
        Out(world, ("rifle-section", 1), ("supply-column", 1));
        var json = JObject.Parse(Game.Save(world.Game));
        foreach (var planned in json.Descendants().OfType<JProperty>().Where(p => p.Name == "HotLoopProcessorsNextRun").SelectMany(p => ((JObject)p.Value).Properties()).Where(p => p.Name.Contains(nameof(ArmyDB))).ToList())
            planned.Remove();
        var old = new ArmyTests.World(System.Text.Encoding.UTF8.GetBytes(json.ToString()));
        var army = old.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Single();
        int had = Has(army, ClashRunner.Supplies);
        old.Run(TimeSpan.FromDays(3));
        Assert.That(Has(army, ClashRunner.Supplies), Is.LessThan(had));
    }

    /// <summary>Hunger alone must not make an army give up a battle, or its groups run from one: it fights worse, but it fights.</summary>
    [Test]
    public void TheFloorOfHunger_IsAboveTheLimitsAtWhichArmiesGiveUpAndRun()
    {
        var world = new ArmyTests.World(_start);
        var rules = world.Game.GroundCombat.Rules;
        double limit = new[] { rules.Battle!.GivesUpBelowMorale, rules.Clash!.RoutsBelow, rules.Clash.ArmyWithdrawsBelowMorale }.Max();
        Assert.That(rules.Battle.HungerMoraleFloor, Is.GreaterThan(limit).And.LessThan(rules.Clash.ShakenBelow));
        Assert.That(new Pulsar4X.Blueprints.GroundBattleRulesBlueprint().HungerMoraleFloor, Is.EqualTo(rules.Battle.HungerMoraleFloor), "data without a floor get the same");
    }

    [Test]
    public void ASaveWithTheOldFloor_GetsTheNewOne_AndItsHungryArmiesTheirMorale_ButNotWhatFightingTook()
    {
        var world = new ArmyTests.World(_start);
        GroundArmies.RulesOf(world.Game).HungerMoraleFloor = 25;
        var army = Out(world, ("rifle-section", 6));
        // Starved; starved and then beaten; hungry for 8 days, and beaten; got its will back in a battle; beaten and not hungry; just hungry.
        var had = new[] { (25.0, 10.5), (12.0, 10.5), (28.0, 8.0), (75.0, 10.5), (20.0, 0.0), (80.0, 5.0) };
        Army(army).Groups = Army(army).Groups.Select((g, i) => g with { Morale = had[i].Item1, HungryDays = had[i].Item2 }).ToList();
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        Assert.That(GroundArmies.RulesOf(loaded.Game).HungerMoraleFloor, Is.EqualTo(40));
        var groups = Army(loaded.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Single()).Groups;
        Assert.That(groups.Select(g => (g.Morale, g.HungryDays)), Is.EqualTo(new[] { (40.0, 9.0), (27.0, 9.0), (28.0, 8.0), (75.0, 9.0), (20.0, 0.0), (80.0, 5.0) }));
        var again = Army(new ArmyTests.World(ArmyTests.Save(loaded.Game)).Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Single()).Groups;
        Assert.That(again.Select(g => (g.Morale, g.HungryDays)), Is.EqualTo(groups.Select(g => (g.Morale, g.HungryDays))), "only once");
    }

    [Test]
    public void WithoutFood_MoraleGoesDownDayByDay_ToAFloor_AndComesBack()
    {
        var world = new ArmyTests.World(_start);
        var rules = GroundArmies.RulesOf(world.Game);
        var army = Out(world, ("rifle-section", 3));
        GroupState First() => Army(army).Groups[0];
        world.Run(TimeSpan.FromDays(rules.RationDays - 1));
        Assert.That(First().Morale, Is.EqualTo(100), "they live on what they carry");
        world.Run(TimeSpan.FromDays(4));
        double hungry = First().Morale;
        Assert.That(hungry, Is.InRange(60, 90));
        world.Run(TimeSpan.FromDays(20), 4);
        Assert.That(First().Morale, Is.EqualTo(rules.HungerMoraleFloor).Within(0.01));
        Assert.That(First().Members.Sum(m => m.Count), Is.EqualTo(10), "nobody starves");
        Assert.That(GroundArmies.March(army, new RoutePoint(-3, 23)), Is.True, "nor does it stop them");
        Army(army).Groups = GroundRations.Feed(Army(army), true, 100, world.Game);
        Assert.That((First().Morale, First().HungryDays, First().Mood), Is.EqualTo((100.0, 0.0, GroupMood.Steady)));
    }

    // ----- ration packs and boxes -----

    static readonly string[] _riflemanWithRations = { "helmet", "uniform", "rifle", "ration-pack" };

    static GroundDesignSpec Soldier(string name, double kg = 8, params string[] also) => new(name, "species-human", _riflemanWithRations.Concat(also).ToList(), 10)
        { Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["ration-pack"] = new Dictionary<string, double> { ["RationsKg"] = kg } } };

    /// <summary>The id of a design of Red's and of the group of so many of it.</summary>
    static string Save(ArmyTests.World world, GroundDesignSpec spec)
    {
        string? id = GroundDesigner.Save(world.Game, world.Colony("Red home").FactionOwnerID, spec, out string problem);
        Assert.That(problem, Is.Empty);
        return id!;
    }

    static double PeopleOf(Entity army, ArmyTests.World world) => GroundArmyUpkeep.SoldiersIn(Army(army).Groups, world.Game.StartingGameData);

    [Test]
    public void Rations_WeighWhatTheyFeed_CountTowardTheLimit_AndCostFoodAndWater()
    {
        GroundDesignBlueprint Of(GroundDesignSpec spec) => GroundDesigner.Draft(spec, _data, "test", 1);
        double RationsIn(GroundDesignBlueprint design) => design.PartsIn(_data).Sum(p => p.RationsKg);
        foreach (double kg in new[] { 2.0, 8, 24 })
        {
            var soldier = Of(Soldier("Test", kg));
            Assert.That((GroundDesigner.Problem(soldier, 10, _data), RationsIn(soldier), soldier.PartsIn(_data).Single(p => p.RationsKg > 0).MassKg), Is.EqualTo(((string?)null, kg, kg)));
        }
        Assert.That(GroundDesigner.Problem(Of(Soldier("Test", 24, "medical-kit")), 10, _data), Is.EqualTo("A soldier carries at most 25 kg of equipment, and this one has 32 kg."));
        Assert.That(GroundDesigner.Problem(Of(Soldier("Test", 8, "ration-pack")), 10, _data), Is.EqualTo("There can be at most 1 of Ration pack."));

        (string, string, double)[] tank = { ("combustion-engine", "", 0), ("fuel-tank", "", 0) };
        foreach (double kg in new[] { 10.0, 60, 600 })
        {
            var (plain, supplied) = (Tank(tank), Tank(tank.Append(("ration-box", "RationsKg", kg)).ToArray()));
            Assert.That((GroundDesigner.Problem(supplied, 1, _data), RationsIn(supplied), supplied.PartsIn(_data).Single(p => p.RationsKg > 0).MassKg), Is.EqualTo(((string?)null, kg, kg)));
            var (before, after) = (ArmyRaising.CostOf(plain, _data).Goods, ArmyRaising.CostOf(supplied, _data).Goods);
            Assert.That((after[ColonyNeeds.FoodId], after[ColonyNeeds.WaterId]), Is.EqualTo((kg / 4, 3 * kg / 4)));
            Assert.That(after.Keys, Is.EquivalentTo(before.Keys.Append(ColonyNeeds.FoodId).Append(ColonyNeeds.WaterId)), "none of the goods of ammunition for it");
        }
    }

    [Test]
    public void AVehicleWithRations_IsNoSupportVehicle_AndASupplyTruckStaysOne()
    {
        var world = new ArmyTests.World(_start);
        var data = world.Game.StartingGameData;
        var set = new Dictionary<string, IReadOnlyDictionary<string, double>> { ["ration-box"] = new Dictionary<string, double> { ["RationsKg"] = 600 } };
        string With(string design) => Save(world, new GroundDesignSpec(design + " with rations", "", data.GroundDesigns[design].Components.Append("ration-box").ToList(), 2) { Fittings = set });
        var runner = world.Game.GroundCombat.Runner;
        foreach (string design in new[] { "tank", "troop-carrier", "supply-truck" })
        {
            var (plain, with) = (runner.PieceOf(design), runner.PieceOf(With(design)));
            Assert.That((with.Supports, with.SuppliesKg, with.RationsKg), Is.EqualTo((plain.Supports, plain.SuppliesKg, 600.0)), design);
        }
        Assert.That(runner.PieceOf("supply-truck").Supports, Is.True);
        Assert.That(ClashRunner.IsStock(ClashRunner.Rations), Is.True, "and no round");
    }

    [Test]
    public void AwayFromHome_RationsAreEatenFirst_ThenSupplies_AndHungerWaits()
    {
        var world = new ArmyTests.World(_start);
        var rules = GroundArmies.RulesOf(world.Game);
        world.Game.Settings.FreeArmies = true;
        string fed = Save(world, Soldier("Fed rifleman"));
        void Eat(Entity army, double days) => Army(army).Groups = GroundRations.Feed(Army(army), false, days, world.Game);

        var supplied = Out(world, (fed, 1), ("supply-column", 1));
        double aDay = PeopleOf(supplied, world) * 2;
        int supplies = Has(supplied, ClashRunner.Supplies);
        Assert.That((Has(supplied, ClashRunner.Rations), aDay), Is.EqualTo((80, 36.0)));
        Eat(supplied, 2);
        Assert.That((Has(supplied, ClashRunner.Rations), Has(supplied, ClashRunner.Supplies)), Is.EqualTo((8, supplies)));
        Eat(supplied, 1);
        Assert.That((Has(supplied, ClashRunner.Rations), Has(supplied, ClashRunner.Supplies)), Is.EqualTo((0, supplies - 28)), "28 of the 36 kg were missing");

        // Ten men with 80 kg: four days, and then the three that everybody has.
        var alone = Out(world, (fed, 1));
        for (int day = 0; day < 4; day++)
            Eat(alone, 1);
        Assert.That((Has(alone, ClashRunner.Rations), Army(alone).Groups[0].HungryDays), Is.EqualTo((0, 0.0)));
        Eat(alone, rules.RationDays);
        Assert.That(Army(alone).Groups[0].Morale, Is.EqualTo(100));
        Assert.That(GroundRations.IsStarving(Army(alone).Groups[0].HungryDays, rules), Is.False);
        Eat(alone, 1);
        Assert.That(Army(alone).Groups[0].Morale, Is.LessThan(100));
        Assert.That(GroundRations.IsStarving(Army(alone).Groups[0].HungryDays, rules), Is.True);

        var walks = Out(world, (fed, 1));
        Assert.That(GroundArmies.March(walks, new RoutePoint(-3, 25)), Is.True);
        Eat(walks, 1);
        Assert.That(Has(walks, ClashRunner.Rations), Is.EqualTo(40), "twice as much on foot");
    }

    [Test]
    public void AtAColony_RationsAreFilledFromItsFoodAndWater_AsFarAsBothGo()
    {
        var world = new ArmyTests.World(_start);
        world.Game.Settings.FreeArmies = true;
        var home = world.Colony("Red home");
        string fed = Save(world, Soldier("Fed rifleman"));
        var army = GroundArmies.Raise(home, "Red army", new Dictionary<string, int> { [fed] = 1 }, ArmyPosture.Defend);
        var goods = world.Game.Factions[home.FactionOwnerID].Need<FactionInfoDB>().Data.CargoGoods;
        double Stock(string good) => ArmyRaising.StockKg(home, good);
        void Leave(string good, double kg)
        {
            GroundArmyUpkeep.DrawByGoodId(home, good, Stock(good));
            CargoTransferProcessor.AddRemoveCargoMass(home, goods.GetAny(good)!, kg);
            Assume.That(Stock(good), Is.EqualTo(kg).Within(1));
        }
        Leave(ColonyNeeds.FoodId, 0);
        Leave(ColonyNeeds.WaterId, 500);
        double iron = Stock("iron");

        world.Game.Settings.FreeArmies = false;
        Fill(army, ClashRunner.Rations, 0);
        GroundFuel.Restock(Army(army), home);
        Assert.That((Has(army, ClashRunner.Rations), Stock(ColonyNeeds.WaterId)), Is.EqualTo((0, 500.0)), "water alone is no ration");
        Leave(ColonyNeeds.FoodId, 10);
        GroundFuel.Restock(Army(army), home);
        Assert.That((Has(army, ClashRunner.Rations), Stock(ColonyNeeds.FoodId), Stock(ColonyNeeds.WaterId)), Is.EqualTo((40, 0.0, 470.0)), "10 kg of food are enough for half");
        Leave(ColonyNeeds.FoodId, 500);
        GroundFuel.Restock(Army(army), home);
        Assert.That((Has(army, ClashRunner.Rations), Stock(ColonyNeeds.FoodId), Stock(ColonyNeeds.WaterId)), Is.EqualTo((80, 490.0, 440.0)));
        Assert.That(Stock("iron"), Is.EqualTo(iron), "no goods of ammunition");

        world.Game.Settings.FreeArmies = true;
        Fill(army, ClashRunner.Rations, 0);
        GroundFuel.Restock(Army(army), home);
        Assert.That((Has(army, ClashRunner.Rations), Stock(ColonyNeeds.FoodId)), Is.EqualTo((80, 490.0)), "free armies pay nothing");
    }

    /// <summary>A night in a battle with the road home cut: rations go to people, and not to magazines, whatever these lack.</summary>
    [Test]
    public void InABattle_RationsFeedThoseCutOff_AndNeverFillAMagazine()
    {
        var world = new ArmyTests.World(_start);
        var runner = world.Game.GroundCombat.Runner;
        string fed = Save(world, Soldier("Fed rifleman"));
        var terrain = new ClashTestField(coarse: true).Terrain(1);
        (List<GroupState> Groups, string Note) Morning(bool open, params string[] of)
        {
            var battle = new GroundBattle { Seed = 1, AirDensityKgM3 = 1.2, OxygenKPa = 21, Terrain = terrain, ObjectiveM = terrain.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact };
            GroupState Group(string id) => GroupState.Fresh(1, world.Game.StartingGameData.GroundGroups[id], 1, default, 0, 0, runner);
            // Nothing but rations: whatever is in a magazine in the morning came out of them.
            GroupState Empty(GroupState g) => g with { Ammo = g.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Rations ? a.Value : 0) };
            battle.Join(runner, 0, "Red army", of.Select(id => Empty(Group(id))).ToList(), ArmyPosture.Defend, 180, ClashTestField.Contact, 250);
            battle.Join(runner, 1, "Blue army", new[] { Empty(Group("rifle-section")) }, ArmyPosture.Defend, 0, ClashTestField.Contact, 250);
            battle.Armies[0].RouteOpen = open;
            battle.OpenWindow(runner);
            battle.CloseWindow(runner);
            battle.Armies[0].RouteOpen = open;
            battle.OpenWindow(runner);
            return (battle.Armies[0].Groups, battle.Notes.First(n => n.Text.StartsWith("Red army") && n.Text.Contains("supply route", StringComparison.OrdinalIgnoreCase)).Text);
        }
        var (cut, note) = Morning(false, fed);
        TestContext.Out.WriteLine(note);
        Assert.That(GroundRations.PeopleIn(cut[0], world.Game.StartingGameData), Is.EqualTo(10), "nobody has anything to fire");
        Assert.That((cut[0].Ammo[ClashRunner.Rations], cut[0].HungryDays, cut[0].Ammo["round-rifle"]), Is.EqualTo((60, 0.0, 0)));
        Assert.That(note, Does.Contain("60 kg of rations left").And.Not.Contain("FOOD IS SHORT"));
        Assert.That(Morning(false, "rifle-section").Groups[0].HungryDays, Is.EqualTo(1));
        Assert.That(Morning(true, fed).Groups[0].Ammo[ClashRunner.Rations], Is.EqualTo(80), "while the road is open food comes up from home");
    }

    /// <summary>Into a building or a ship and out again, with the vehicles left outside: no rations come out of nowhere, and none are lost but what the survivors cannot carry.</summary>
    [Test]
    public void Rations_GoWithTheirPeople_IntoAnAssaultAndOut_AndAreNotFilledUpByTheWay()
    {
        var world = new ArmyTests.World(_start);
        var data = world.Game.StartingGameData;
        var runner = world.Game.GroundCombat.Runner;
        string fed = Save(world, Soldier("Fed rifleman")), carrier = Save(world, new GroundDesignSpec("Carrier with rations", "", data.GroundDesigns["troop-carrier"].Components.Append("ration-box").ToList(), 2));
        var mixed = GroupState.Fresh(1, data.GroundGroups[fed], 1, default, 0, 0, runner) with
        {
            Members = new[] { new GroupMembers(fed, GroundCondition.NoEffect, 10), new GroupMembers(carrier, GroundCondition.NoEffect, 1) },
            Ammo = runner.FullAmmo(new Dictionary<string, int> { [fed] = 10, [carrier] = 1 }),
        };
        Assert.That(GroundRations.In(new[] { mixed }), Is.EqualTo(140));
        mixed = GroundRations.Eaten(new[] { mixed }, 63)[0];
        var inside = ColonyAssaults.Fit(world.Game, new[] { mixed }, world.Now, world.Now).Single();
        var parked = ColonyAssaults.Parked(mixed, runner)!;
        Assert.That(GroundRations.In(new[] { inside, parked }), Is.EqualTo(77));
        Assert.That(GroundRations.In(new[] { inside }), Is.InRange(40, 48), "as much of it as they carry of the whole");
        Assert.That(GroundRations.In(new[] { ColonyAssaults.Rejoined(parked, inside) }), Is.EqualTo(77));
        Assert.That(GroundRations.In(new[] { ColonyAssaults.Rested(mixed, world.Now, world.Now.AddDays(9), runner) }), Is.EqualTo(77), "aboard a ship too");

        var full = GroupState.Fresh(1, data.GroundGroups[fed], 1, default, 0, 0, runner);
        var lost = full with { Members = new[] { new GroupMembers(fed, GroundCondition.NoEffect, 4), new GroupMembers(fed, GroundCondition.Out, 6) } };
        Assert.That(GroundRations.In(GroundBattle.TakeHome(new[] { lost }, new Dictionary<string, int>(), runner)), Is.EqualTo(32), "four men carry no more");
        Assert.That(GroundRations.In(GroundBattle.TakeHome(new[] { full }, new Dictionary<string, int>(), runner)), Is.EqualTo(80));
    }

    [Test]
    public void Rations_StayWithAnArmy_ThatIsJoined_AndThatIsSavedAndLoaded()
    {
        var world = new ArmyTests.World(_start);
        world.Game.Settings.FreeArmies = true;
        string fed = Save(world, Soldier("Fed rifleman"));
        var (one, two) = (Out(world, (fed, 1)), Out(world, (fed, 2)));
        Fill(one, ClashRunner.Rations, 30);
        Fill(two, ClashRunner.Rations, 45);
        Assert.That(Reinforcements.Order(one, two), Is.Null);
        Assert.That((one.IsValid, Has(two, ClashRunner.Rations)), Is.EqualTo((false, 120)));
        // The army that has joined goes with the next step of time, and is in a save until then.
        two.Manager.RemoveTaggedEntitys();
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        var army = loaded.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Single(a => Has(a, ClashRunner.Rations) > 0);
        Assert.That((Has(army, ClashRunner.Rations), loaded.Game.GroundCombat.Runner.PieceOf(fed).RationsKg), Is.EqualTo((120, 8.0)));
    }

    /// <summary>The computer counts them: a trip lacks so much less food.</summary>
    [Test]
    public void ATrip_LacksLessFood_WithRations()
    {
        var world = new ArmyTests.World(_start);
        world.Game.Settings.FreeArmies = true;
        string fed = Save(world, Soldier("Fed rifleman"));
        var body = world.Colony("Red home").Need<ColonyInfoDB>().PlanetEntity;
        var route = new List<RoutePoint> { new(-3, 22), new(-3, 26) };
        double Short(string group) => MarchForecast.Trip(body, world.Colony("Red home").FactionOwnerID, new ArmyDB { Groups = GroundArmies.Fresh(world.Game, new Dictionary<string, int> { [group] = 2 }) }, route, world.Now, 3, true, 0.15).FoodShortKg;
        var (plain, with) = (Short("rifle-section"), Short(fed));
        Assert.That(with, Is.Positive);
        Assert.That(plain - with, Is.EqualTo(160).Within(2));
    }
}

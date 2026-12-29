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
        string diesel = Own("Diesel", ("combustion-engine", "PowerKw", 400), ("fuel-tank", "FuelKg", 600));
        string cell = Own("Cell", ("electric-drive", "PowerKw", 400), ("power-supply", "PowerKw", 400), ("fuel-tank", "FuelKg", 400));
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
        Set(diesel, "combustion-engine", ("FuelKg", 600));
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
        // And once more, which changes nothing.
        var again = Game.Load(new System.IO.MemoryStream(ArmyTests.Save(game))).StartingGameData;
        foreach (string id in ids)
            Assert.That(Of(again, id), Is.EqualTo(Of(data, id)), id);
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
        Assert.That(Army(army).KmPerDay, Is.EqualTo(rules.MountedMarchKmPerDay));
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
        Assert.That(!Army(army).Marching || Army(army).KmPerDay == rules.MountedMarchKmPerDay, Is.True, "and it drives again");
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
        Assert.That(GroundRations.KgPerDay(Army(riders), data), Is.EqualTo(sitting), "nobody walks");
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
}

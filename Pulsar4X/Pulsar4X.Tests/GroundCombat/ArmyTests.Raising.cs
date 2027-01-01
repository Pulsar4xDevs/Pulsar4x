using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What an army costs, and the unit designer.</summary>
public partial class ArmyTests
{
    [Test]
    public void AnArmyCosts_PeopleGoodsAndTime_AndMarchesWhenItIsReady()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Red home");
        using var server = made;
        var home = world.Colony("Red home");
        int blueHome = world.Colony("Blue home").Id;
        // The start has 80 t of armour steel, enough for three tanks, and this army has nine and two carriers.
        var armourSteel = world.Faction("Red home").Blob<FactionInfoDB>().Data.CargoGoods.GetAny("armour-steel")!;
        CargoTransferProcessor.AddRemoveCargoMass(home, armourSteel, 200_000);
        var before = server.GetGroundForces(session);
        var site= before.Sites.Single(s => s.ColonyId == home.Id);
        long people = Workforce.PopulationOf(home);
        Assert.That(before.Raising.Free, Is.False);
        Assert.That(site.PeopleToSpare, Is.InRange(1, people / 10));

        // What the client is shown is what is taken.
        var designs = before.GroupDesigns.ToDictionary(g => g.Id);
        double Of(string good) => TestForce.Sum(g => g.Value * designs[g.Key].GoodsKg.GetValueOrDefault(good));
        int needs = TestForce.Sum(g => g.Value * designs[g.Key].People);
        Assert.That(needs, Is.EqualTo(6 * 10 + 3 * 3 * 4 + 2 * 4 + 4 * 2));
        var raised = server.SubmitCommand(session, new RaiseArmyCommand(home.Id, "First army", TestForce, GroundPosture.Attack));
        Assert.That(raised.Accepted, Is.True, raised.RejectionReason);
        var after = server.GetGroundForces(session);
        Assert.That(GroundTraining.TrainedSoldiers(home), Is.EqualTo(site.TrainedSoldiers - needs));
        foreach (string good in before.GoodNames.Keys)
        {
            double took = site.StockKg[good] - after.Sites.Single(s => s.ColonyId == home.Id).StockKg[good];
            TestContext.Out.WriteLine($"{before.GoodNames[good]}: {took:0} of {site.StockKg[good]:0} kg");
            Assert.That(took, Is.EqualTo(Of(good)).Within(1), good);
        }
        Assert.That(TestForce.Keys.SelectMany(g => designs[g].GoodsKg.Keys).Distinct(), Is.SubsetOf(before.GoodNames.Keys), "nothing is charged that is not shown");
        Assert.That(Of("armour-steel"), Is.GreaterThan(200_000));

        var army = after.Armies.Single();
        double days = before.Raising.Days(TestForce.Sum(g => g.Value * designs[g.Key].KitKg));
        TestContext.Out.WriteLine($"{needs} people, ready after {days:0.0} days: {army.Doing}");
        Assert.That(days, Is.InRange(4, 7));
        Assert.That((army.ReadyAt!.Value - world.Now).TotalDays, Is.EqualTo(days).Within(0.1));
        Assert.That(army.Doing, Does.StartWith("musters at Red home"));
        Assert.That(server.SubmitCommand(session, new MarchArmyCommand(army.Id, blueHome)).Accepted, Is.True);
        Assert.That(server.GetGroundForces(session).Armies.Single().Doing, Does.EndWith("and then marches to Blue home"));

        // It is the same after a save, in the middle of it.
        var saved = SaveAfter(Save(world.Game), w => w.Run(TimeSpan.FromDays(3)));
        foreach (var (w, left) in new[] { (world, days), (new World(saved), days - 3) })
        {
            w.Run(TimeSpan.FromDays(left - 0.2));
            var db = w.Army("First army").Blob<ArmyDB>();
            Assert.That((db.ReadyAt, db.Marching), Is.EqualTo((army.ReadyAt, false)));
            w.Run(TimeSpan.FromDays(0.4));
            Assert.That((db.ReadyAt, db.Marching, db.RouteStarted), Is.EqualTo(((DateTime?)null, true, army.ReadyAt.Value)));
        }
    }

    [Test]
    public void WhatAColonyDoesNotHave_ItCannotRaise_UnlessArmiesAreFree()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Blue home");
        using var server = made;
        var home = world.Colony("Blue home");
        var command = new RaiseArmyCommand(home.Id, "Blue army", TestForce, GroundPosture.Defend);
        var refused = server.SubmitCommand(session, command);
        TestContext.Out.WriteLine(refused.RejectionReason);
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.Contain("112 trained soldiers").And.Contain("Ground Training Base").And.Contain("iron").IgnoreCase);
        Assert.That((Workforce.PopulationOf(home), server.GetGroundForces(session).Armies.Count), Is.EqualTo((1000, 0)), "nothing was taken");

        world.Game.Settings.FreeArmies = true;
        Assert.That(server.SubmitCommand(session, command).Accepted, Is.True);
        var free = server.GetGroundForces(session);
        Assert.That((free.Raising.Free, free.Armies.Single().ReadyAt, Workforce.PopulationOf(home)), Is.EqualTo((true, (DateTime?)null, 1000)));
    }

    /// <summary>A save has a copy of the prices of its time, which were the same for a hull of any material.</summary>
    [Test]
    public void ASaveWithTheOldPrices_GetsThoseOfNow_AndItsArmiesStayAsTheyWere()
    {
        var world = new World(_start);
        string now = JsonConvert.SerializeObject(ArmyRaising.CostOf(TestForce, world.Game.StartingGameData));
        var rules = world.Game.GroundCombat.Rules.Raising!;
        rules.PlateGoodsPerKg = new();
        rules.GoodsPerKg = new() { [GroundComponentKind.Hull] = new() { ["structural-steel"] = 0.15, ["iron"] = 0.85 }, [GroundComponentKind.Ammunition] = new() { ["iron"] = 1 } };
        Assert.That(ArmyRaising.CostOf(TestForce, world.Game.StartingGameData).Goods.Keys, Does.Not.Contain("armour-steel"));
        world.Faction("Red home").Blob<FactionInfoDB>().IndustryDesigns.Remove("armour-steel");
        world.Raise("Red home", "Old army", ArmyPosture.Defend);
        string groups = JsonConvert.SerializeObject(world.Army("Old army").Blob<ArmyDB>().Groups);
        double iron = ArmyRaising.StockKg(world.Colony("Red home"), "iron");

        var loaded = new World(Save(world.Game));
        Assert.That(JsonConvert.SerializeObject(ArmyRaising.CostOf(TestForce, loaded.Game.StartingGameData)), Is.EqualTo(now));
        Assert.That(loaded.Game.GroundCombat.Rules.Raising!.PlateGoodsPerKg, Is.Not.Empty, "the rules that armies are raised by");
        Assert.That(loaded.Faction("Red home").Blob<FactionInfoDB>().IndustryDesigns.Keys, Does.Contain("armour-steel"), "who knows it can make it");
        Assert.That(JsonConvert.SerializeObject(loaded.Army("Old army").Blob<ArmyDB>().Groups), Is.EqualTo(groups));
        Assert.That(ArmyRaising.StockKg(loaded.Colony("Red home"), "iron"), Is.EqualTo(iron));
    }

    static readonly string[] _heavyTank =
    {
        // Picked in no good order: the designer finds room for them all. Six road wheels a side.
        "tank-track", "tank-track", "tank-track", "tank-track",
        "shell-rack-105mm-he", "tank-track", "crewman", "crewman", "tank-engine", "large-fuel-tank", "crewman", "shell-rack-105mm-sabot", "tank-gun-105mm", "tank-track", "crewman",
    };

    [Test]
    public void ADesign_IsSaved_Raised_AndFights_AndIsThereAfterALoad_ForItsFactionOnly()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        var (made, session) = Client(world, "Red home");
        using var server = made;
        var blue = server.Connect(new ConnectRequest { PlayerName = "Other", FactionId = world.Colony("Blue home").FactionOwnerID }).Session!;
        int red = world.Colony("Red home").FactionOwnerID, home = world.Colony("Red home").Id;

        var tank = new GroundDesignSpec("Mammoth", "", _heavyTank, 2) { CustomHull = new() { FrontMm = 180, SidesMm = 80, RearMm = 60, RoofMm = 30, BellyMm = 30 } };
        var stats = server.PreviewGroundDesign(session, tank with { TestAgainst = "tank" });
        foreach (var s in stats.Stats)
            TestContext.Out.WriteLine($"{s.Section}: {s.Name} {s.Value}");
        Assert.That(stats.Problem, Is.Empty);
        Assert.That((stats.People, stats.KitKg), Is.EqualTo((4, stats.Hull!.MassKg + 2400 + 1300 + 2 * 2800 + 200 + 230)));
        Assert.That(stats.Stats.Single(s => s.Section == "Armour" && s.Name == "Front").Value, Is.EqualTo("180 mm armour steel"));
        Assert.That(stats.Stats.Count(s => s.Section == "Its hits on Basic Tank"), Is.EqualTo(2), "each round it carries");
        Assert.That(stats.Stats.Count(s => s.Section == "Hits of Basic Tank on it"), Is.EqualTo(4));

        var saved = server.SubmitCommand(session, new SaveGroundDesignCommand(red, tank));
        Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        string id = saved.CommandId!;
        Assert.That(server.SubmitCommand(session, new SaveGroundDesignCommand(red, tank)).CommandId, Is.EqualTo(id), "it is overwritten while there are none");
        Assert.That(server.SubmitCommand(blue, new SaveGroundDesignCommand(red, tank with { Name = "Theirs" })).Accepted, Is.False);
        var forces = server.GetGroundForces(session);
        Assert.That(forces.GroupDesigns.Single(g => g.Id == id), Has.Property("Name").EqualTo("Mammoth").And.Property("Members").EqualTo(2).And.Property("Yours").True.And.Property("People").EqualTo(8));
        Assert.That(forces.Designs.Single(d => d.Id == id).Components, Is.EquivalentTo(_heavyTank));
        Assert.That(server.GetGroundForces(blue).GroupDesigns.Select(g => g.Id), Does.Not.Contain(id));
        Assert.That(server.SubmitCommand(blue, new RaiseArmyCommand(world.Colony("Blue home").Id, "Copy", new Dictionary<string, int> { [id] = 1 }, GroundPosture.Attack)).Accepted, Is.False);

        var gunner = new GroundDesignSpec("Heavy gunner", "species-human", new[] { "helmet", "heavy-plates", "uniform", "light-machine-gun", "light-machine-gun-belts" }, 4);
        Assert.That(server.PreviewGroundDesign(session, gunner).Problem, Is.Empty);
        string gunners = server.SubmitCommand(session, new SaveGroundDesignCommand(red, gunner)).CommandId!;

        var raised = server.SubmitCommand(session, new RaiseArmyCommand(home, "Mammoths", new Dictionary<string, int> { [id] = 4, [gunners] = 6, ["supply-column"] = 1 }, GroundPosture.Attack));
        Assert.That(raised.Accepted, Is.True, raised.RejectionReason);
        world.Raise("Blue home", "Blue army", ArmyPosture.Attack);
        Assert.That(server.SubmitCommand(session, new MarchArmyCommand(int.Parse(raised.CommandId!), world.Colony("Blue home").Id)).Accepted, Is.True);
        var onTheMarch = Save(world.Game);
        // In about one battle of six no shot strikes a Mammoth, so the first seed with a hit on one is taken, and the game that was not loaded fights with it too.
        int? HitOnOurs(World w, int seed)
        {
            w.Game.Settings.MasterSeed = seed;
            w.Run(TimeSpan.FromHours(72));
            var report = w.Battles.Single().Reports[0];
            Assert.That(report.Sides.SelectMany(s => s.Start).Select(g => g.GroupDesignId), Is.SupersetOf(new[] { id, gunners }));
            var ours = report.Sides.SelectMany(s => s.Start).Where(g => g.GroupDesignId == id).Select(g => g.Id).ToHashSet();
            Assert.That(report.Events.OfType<GroupFired>().Count(f => ours.Contains(f.GroupId) && f.RoundId.StartsWith("round-105mm")), Is.GreaterThan(0));
            int hit = report.Events.ToList().FindIndex(e => e is MemberHit h && ours.Contains(h.GroupId));
            if (hit < 0)
                return null;
            Assert.That(w.Game.GroundCombat.ReplayHit(w.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Blob<GroundBattleDB>(), 0, hit, out string problem), Is.Not.Null, problem);
            return hit;
        }
        var (withHit, loadedHit) = Enumerable.Range(1, 6).Select(seed => (seed, Hit: HitOnOurs(new World(onTheMarch), seed))).FirstOrDefault(f => f.Hit != null);
        Assert.That(loadedHit, Is.Not.Null, "no Mammoth is hit in six battles");
        Assert.That(HitOnOurs(world, withHit), Is.EqualTo(loadedHit), "the same battle without a load");
    }

    [Test]
    public void TheDesigner_TellsHeadChestBellyArmsAndLegsApart()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Red home");
        using var server = made;
        string Armour(params string[] parts) => string.Join("; ", server.PreviewGroundDesign(session, new GroundDesignSpec("Test", "species-human", parts, 5)).Stats
            .Where(s => s.Section == "Armour").Select(s => $"{s.Name}: {s.Value}"));
        Assert.That(Armour("heavy-helmet", "chest-plates", "limb-guards"), Is.EqualTo("Head: 5 mm hard steel + 9 mm aramid; Face: none; Neck and shoulders: none; Chest: 6 mm hard steel; Belly: none; Arms: 8 mm aramid; Hips: 8 mm aramid; Legs: 8 mm aramid"));
        Assert.That(Armour("helmet", "rifle-plates"), Is.EqualTo("Head: 9 mm aramid; Face: none; Neck and shoulders: none; Chest: 6 mm hard steel; Belly: none; Arms: none; Hips: none; Legs: none"));
        var on = server.GetGroundForces(session).Components.Where(c => c.WornOn != "").ToDictionary(c => c.Id, c => c.WornOn);
        Assert.That((on["helmet"], on["chest-vest"], on["limb-plates"], on["rifle-plates"], on["fragment-vest"], on["uniform"]), Is.EqualTo(("Head", "Chest and belly", "Arms and legs", "Chest", "Chest, belly and arms", "Whole body")));
        Assert.That(on.Keys, Does.Not.Contain("rifle"));
    }

    [Test]
    public void TheDesigner_TellsWhatAUnitCarries_AndHowWellItSeesAndIsSeen()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Red home");
        using var server = made;
        Dictionary<string, string> Stats(string section, params string[] parts) => server.PreviewGroundDesign(session, new GroundDesignSpec("Test", "", parts, 1)).Stats
            .Where(s => s.Section == section).ToDictionary(s => s.Name.Trim(), s => s.Value);

        // Guns bring their standard load.
        var tank = _heavyTank.Where(p => !p.StartsWith("shell")).Append("coaxial-machine-gun").ToArray();
        var full = Stats("Weapons", tank);
        Assert.That(new[] { "105 mm sabot shot", "105 mm high-explosive shell", "7.62 mm machine-gun round" }.Select(r => full[r][..full[r].IndexOf(' ')]), Is.EqualTo(new[] { "20", "10", "1200" }));
        Assert.That(Stats("Supplies", tank), Is.Empty);

        var truck = world.Game.StartingGameData.GroundDesigns["supply-truck"].Components;
        Assert.That(Stats("Supplies", truck.ToArray())["Supply points"], Is.EqualTo("2400"));
        Assert.That(Stats("Weapons", truck.ToArray()), Is.Empty);
        Assert.That(server.GetGroundForces(session).Components.Where(c => c.Kind == GroundPartKind.Ammunition && !c.ComesWithGun), Is.Empty, "supplies are equipment");

        var heavy = Stats("Spotting", tank);
        var light = Stats("Spotting", tank.Select(p => p == "tank-gun-105mm" ? "autocannon-30mm" : p).Append("scout-optics").ToArray());
        TestContext.Out.WriteLine(string.Join("; ", heavy) + "\n" + string.Join("; ", light));
        double Percent(string value) => double.Parse(value[..value.IndexOf(' ')]);
        Assert.That(Percent(light["Visibility"]), Is.LessThan(Percent(heavy["Visibility"])));
        Assert.That((heavy["Spotting range"], light["Spotting range"]), Is.EqualTo(("1400 m to a moving soldier, 115 % of plain eyes", "2350 m to a moving soldier, 196 % of plain eyes")));
    }

    [Test]
    public void TheDesigner_SaysWhatIsWrong()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Red home");
        using var server = made;
        string Problem(string species, int members, params string[] parts) => server.PreviewGroundDesign(session, new GroundDesignSpec("Test", species, parts, members)).Problem;
        const string human = "species-human";
        Assert.That(Problem(human, 5), Does.Contain("needs a weapon"));
        Assert.That(Problem(human, 5, "uniform", "rifle"), Is.Empty, "its magazines come with it");
        Assert.That(Problem(human, 5, "rifle", "light-machine-gun", "rifle-magazines"), Does.Contain("one weapon"));
        Assert.That(Problem(human, 13, "rifle", "rifle-magazines"), Does.Contain("1 to 12"));
        Assert.That(Problem(human, 5, "rifle", "rifle-magazines", "tank-engine"), Does.Contain("cannot carry Tank engine"));
        Assert.That(Problem(human, 1, "tank-gun-105mm", "shell-rack-105mm-he"), Does.Contain("cannot carry 105 mm tank gun"));
        Assert.That(Problem("", 1, _heavyTank.Append("rifle").ToArray()), Does.Contain("Rifle is for a soldier"));
        Assert.That(Problem("", 1), Does.Contain("Pick its components"));
        Assert.That(Problem("", 1, _heavyTank.Where(p => p != "crewman").ToArray()), Does.Contain("needs a crew"));
        Assert.That(Problem("", 1, _heavyTank.Where(p => p != "tank-track").ToArray()), Does.Contain("no tracks"));
        Assert.That(Problem("", 1, _heavyTank.Append("shell-rack-75mm").ToArray()), Does.Contain("No gun of it fires what is in the 75 mm shell rack"));
        Assert.That(Problem("", 1, _heavyTank.Append("tank-gun-105mm").ToArray()), Does.Contain("one main gun"));
        Assert.That(Problem("", 1, _heavyTank.Append("death-ray").ToArray()), Does.Contain("death-ray"));
        Assert.That(Problem("", 4, _heavyTank), Is.Empty);
        // Every design of the game data is one a player could make, but for the sandworm, which is an animal.
        foreach (var design in server.GetGroundForces(session).Designs.Where(d => d.Id != SpiceHarvesting.WormDesignId))
            Assert.That(server.PreviewGroundDesign(session, new GroundDesignSpec("Test", design.Species, design.Components, design.Members) { CustomHull = design.CustomHull }).Problem, Is.Empty, design.Name);
    }
}

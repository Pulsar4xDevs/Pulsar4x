using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Assaults on colonies: who goes in and where, the fight on the game's clock, and what becomes of the colony, its building and the armies.</summary>
public partial class ArmyTests
{
    static readonly Dictionary<string, int> Company = new() { ["assault-section"] = 5 };

    /// <summary>Puts an army where it is told, as if it had stood there for a day, and has it look round.</summary>
    static Entity StandAt(Entity army, RoutePoint at, ArmyPosture posture)
    {
        army.Blob<ArmyDB>().StandAt(at, army.Manager.StarSysDateTime.AddDays(-1));
        GroundArmies.SetPosture(army, posture);
        return army;
    }

    static InteriorFightDB Fight(Entity colony) => colony.Blob<InteriorFightDB>();
    static int People(Entity army) => army.Blob<ArmyDB>().Groups.Sum(g => g.Members.Sum(m => m.Count) - g.CountWithAny(GroundCondition.Out));

    /// <summary>A colony of Blue's on the Moon, with a warehouse's worth of the domes that make the Moon a place to live, and Red's company before it.</summary>
    static (Entity Colony, Entity Army) OnTheMoon(World world, Dictionary<string, int> force)
    {
        var blue = world.Faction("Blue home");
        var moon = world.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Single(b => b.Blob<NameDB>().DefaultName == "Luna");
        var colony = ColonyFactory.CreateColony(blue, world.Faction("Red home").Blob<FactionInfoDB>().Species[0], moon, 6000);
        ColonySites.Place(colony, 10, 20);
        colony.Blob<NameDB>().SetName(blue.Id, "Blue dome");
        return (colony, GroundArmies.Place(world.Colony("Red home").FactionOwnerID, moon, new RoutePoint(10, 20), "Moon company", force, ArmyPosture.Attack));
    }

    [Test]
    public void AnArmyThatReachesAHostileColony_FightsForItsBuilding_AndTakesIt()
    {
        var world = new World(_start);
        Entity colony = world.Colony("Blue home"), army = GroundArmies.Raise(world.Colony("Red home"), "Red army", Company, ArmyPosture.Attack);
        var (red, blue) = (army.FactionOwnerID, colony.FactionOwnerID);
        colony.Blob<ColonyInfoDB>().Population[colony.Blob<ColonyInfoDB>().Population.Keys.First()] = 20000;
        Assert.That(GroundArmies.March(army, BlueSite), Is.True);
        for (int i = 0; i < 80 && !colony.HasDataBlob<InteriorFightDB>(); i++)
            world.Run(TimeSpan.FromHours(1));

        var db = Fight(colony);
        Assert.That((db.StructureId, db.Factions[0], db.Factions[1]), Is.EqualTo(("hab-block", red, blue)), "where people can breathe, a block that is not sealed");
        var data = world.Game.StartingGameData;
        var air = InteriorAtmosphere.Of(colony.Blob<ColonyInfoDB>().PlanetEntity, data);
        Assert.That(db.Fight!.Map.OutsideAir, Is.EqualTo(air));
        Assert.That(air.OxygenKPa, Is.InRange(18, 24));
        Assert.That(db.Frames[0].Groups.Count(g => g.Side == 0), Is.EqualTo(5));
        Assert.That(db.Frames[0].Groups.Count(g => g.Side == 1), Is.EqualTo(6), "a militia section for each 2500 people, six at most");
        Assert.That(db.Frames[0].Groups.All(g => !g.Suited), Is.True);
        Assert.That(db.Frames[0].Groups.Where(g => g.Side == 1).Select(g => db.Fight.Map.Rooms[g.Room].Objective).First(), Is.True);

        // It runs by its own clock: beats come only with the minutes that they take.
        world.Run(TimeSpan.FromHours(3));
        Assert.That(db.Over, Is.True);
        TestContext.Out.WriteLine($"{db.Fight.Outcome} after {db.Fight.Beat} beats, {db.Fight.Events.Count} events");
        Assert.That(db.Frames, Has.Count.EqualTo(db.Fight.Beat + 1));
        Assert.That(db.Fight.Beat, Is.GreaterThan(3));
        Assert.That(army.IsValid, Is.True);
        Assert.That(army.Blob<ArmyDB>().AssaultId, Is.EqualTo(-1));
        Assert.That(People(army), Is.InRange(1, 50));
    }

    [Test]
    public void ACapturedColony_ChangesHandsWithAllItHas_AndIsOccupied()
    {
        var world = new World(_start);
        var (colony, army) = OnTheMoon(world, new() { ["assault-section"] = 8 });
        int red = army.FactionOwnerID, blue = colony.FactionOwnerID;
        var (redInfo, blueInfo) = (world.Game.Factions[red].Blob<FactionInfoDB>(), world.Game.Factions[blue].Blob<FactionInfoDB>());
        // A lab and a factory at work for Blue: Red has neither the design nor the question.
        var kit = redInfo.ComponentDesigns.Values.Where(d => d.TemplateID is "research-lab" or "factory" or "admin-complex").GroupBy(d => d.TemplateID).Select(g => g.First()).ToList();
        foreach (var design in kit.Where(d => d.TemplateID != "admin-complex"))
            colony.AddComponent(new ComponentInstance(design));
        world.Run(TimeSpan.FromSeconds(2));
        blueInfo.IndustryDesigns["only-blue-knows-it"] = kit[0];
        foreach (var line in colony.Blob<IndustryAbilityDB>().ProductionLines.Values)
            line.Jobs.Add(new IndustryJob(blueInfo, "only-blue-knows-it"));
        var labs = colony.Manager.GetAllEntitiesWithDataBlob<ResearcherDB>().Where(l => l.Blob<ResearcherDB>().LocationId == colony.Id).ToList();
        Assert.That(labs, Is.Not.Empty);
        labs[0].Blob<ResearcherDB>().TechQueue.Enqueue("only-blue-knows-it");
        long before = Workforce.PopulationOf(colony);

        while (!Fight(colony).Over)
            world.Run(TimeSpan.FromMinutes(10));
        var fight = Fight(colony).Fight!;
        TestContext.Out.WriteLine($"{fight.Outcome} after {fight.Beat} beats");
        Assert.That(fight.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That(colony.FactionOwnerID, Is.EqualTo(red));
        Assert.That(redInfo.Colonies, Does.Contain(colony));
        Assert.That(blueInfo.Colonies, Does.Not.Contain(colony));
        Assert.That(labs.All(l => l.FactionOwnerID == red && l.Blob<ResearcherDB>().TechQueue.Count == 0), Is.True);
        Assert.That(colony.Blob<IndustryAbilityDB>().ProductionLines.Values.All(l => l.Jobs.Count == 0), Is.True);
        int prisoners = fight.Groups.Where(g => g.Side == 1 && g.Surrendered).Sum(g => g.State.Members.Where(m => (m.Condition & GroundCondition.Out) == 0).Sum(m => m.Count));
        // Item 64 R4 fix 3: the siege makes the colony's pending layout first, so it is fought on the saved terrain layout, where the lab
        // (the objective) and the factory are separate buildings. The lab's militia is knocked out and the other group is in the factory
        // when the lab falls, so nobody surrenders (on the old strip the two rooms were joined and the militia gave up). Whoever is left
        // standing in another building is not taken prisoner.
        Assert.That(fight.Groups.Where(g => g.Side == 1).All(g => g.Surrendered || g.State.CountWithAny(GroundCondition.Out) == g.State.Members.Sum(m => m.Count)
            || g.Room < 0 || !fight.Map.Rooms[g.Room].Objective), Is.True, "every defender gave up, is out, or stood in another building");
        Assert.That(before - Workforce.PopulationOf(colony), Is.EqualTo(fight.Groups.Where(g => g.Side == 1).Sum(g => g.State.CountWithAny(GroundCondition.Out)) + prisoners), "the militia's dead and prisoners were its people");
        Assert.That(Pulsar4X.Salvage.SalvageFactionDB.Of(world.Game.Factions[red]).Prisoners.GetValueOrDefault(blue), Is.EqualTo(prisoners), "Red holds them");

        var occupation = colony.Blob<ColonyOccupationDB>();
        var rules = world.Game.GroundCombat.Rules.Occupation!;
        Assert.That((occupation.FormerOwnerId, occupation.Control), Is.EqualTo((blue, rules.StartControl)));
        Assert.That(ColonyNeeds.OutputFactor(colony), Is.LessThan(0.7));
        Assert.That((army.Blob<ArmyDB>().AssaultId, army.Blob<ArmyDB>().Posture), Is.EqualTo((-1, ArmyPosture.Defend)));
        Assert.That(People(army), Is.EqualTo(ColonyOccupations.Garrison(colony, world.Now)).And.GreaterThan(ColonyOccupations.Needed(colony)));

        // A garrison large enough settles it in time, and nothing of Blue's trips the clock.
        world.Run(TimeSpan.FromDays(10), 5);
        Assert.That(occupation.Control, Is.EqualTo(rules.StartControl + 10 * rules.GainPerDay).Within(rules.GainPerDay));
        world.Run(TimeSpan.FromDays(25), 5);
        Assert.That(colony.HasDataBlob<ColonyOccupationDB>(), Is.False, "it is Red's now like any other");
        Assert.That(colony.FactionOwnerID, Is.EqualTo(red));
        using var screen = new HeadlessClient(world.Game, red);
        Assert.That(screen.Client.GetGroundForces().Sites.Single(s => s.ColonyId == colony.Id).Yours, Is.True);
    }

    [Test]
    public void WhereThereIsNoAir_ADomeIsFoughtOverInSuits_AndItsRuinsLast()
    {
        var world = new World(_start);
        // Riflemen, who have neither suits nor a breaching kit of their own.
        var (colony, army) = OnTheMoon(world, new() { ["rifle-section"] = 2, ["assault-section"] = 7, ["tank-squad"] = 1 });
        world.Run(TimeSpan.FromSeconds(2));
        var db = Fight(colony);
        Assert.That((db.StructureId, db.Fight!.Map.OutsideAir.PressureKPa), Is.EqualTo(("habitat-dome", 0)));
        Assert.That(db.Fight.Groups.All(g => g.Suited), Is.True);
        Assert.That(db.Fight.Groups.Where(g => g.Side == 0).All(g => g.Charges > 0), Is.True, "all have something to blow a door in with");
        Assert.That(db.Fight.Groups.Count(g => g.Side == 0), Is.EqualTo(9), "tanks stay outside");
        Assert.That(army.Blob<ArmyDB>().AssaultId, Is.EqualTo(colony.Id));
        Assert.That(GroundArmies.March(army, new RoutePoint(0, 0)), Is.False, "they are busy");

        // Saved in the middle, it comes to the same end.
        world.Run(TimeSpan.FromMinutes(1));
        Assert.That(db.Over, Is.False);
        byte[] middle = Save(world.Game);
        world.Run(TimeSpan.FromHours(2), 4);
        var loaded = new World(middle);
        var again = loaded.Colony("Blue dome");
        loaded.Run(TimeSpan.FromHours(2));
        static string End(Entity of) => JsonConvert.SerializeObject(new { Fight(of).Fight, Fight(of).Parties, Fight(of).Frames.Count, of.FactionOwnerID, of.Blob<ColonyRuinsDB>().Map });
        SameRecord(End(again), End(colony));
        Assert.That(Fight(again).Fight!.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That(army.Blob<ArmyDB>().Groups.Any(g => g.GroupDesignId == "tank-squad"), Is.True);

        var ruins = again.Blob<ColonyRuinsDB>();
        var holes = ruins.Map.Passages.Where(p => p.State == PassageState.Breached).Select(p => p.Id).ToList();
        Assert.That(holes, Is.Not.Empty);
        Assert.That(ruins.Map.Rooms.Any(r => r.Damage > 0), Is.True);
        Assert.That(ruins.Map.Rooms.All(r => r.HeldBy == 0 || !r.Objective), Is.True);
        TestContext.Out.WriteLine($"{holes.Count} holes; {string.Join(", ", ruins.Map.Rooms.Select(r => $"{r.Name} {r.Air.PressureKPa:0} kPa, damage {r.Damage:0}"))}");

        // Blue comes back before all is repaired: the holes are still there, and the air of the dome is gone.
        world = new World(Save(loaded.Game));
        colony = world.Colony("Blue dome");
        ruins = colony.Blob<ColonyRuinsDB>();
        Assert.That(ruins.Map.Passages.Where(p => p.State == PassageState.Breached).Select(p => p.Id), Is.EqualTo(holes), "saved and loaded");
        army = world.Army("Moon company");
        army.Destroy();
        var counter = GroundArmies.Place(world.Colony("Blue home").FactionOwnerID, colony.Blob<ColonyInfoDB>().PlanetEntity, new RoutePoint(10, 20), "Blue counter", Company, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(2));
        var second = Fight(colony);
        var first = second.Frames[0];
        Assert.That(first.Map.Passages.Where(p => p.State == PassageState.Breached).Select(p => p.Id), Is.EqualTo(holes));
        Assert.That(first.Map.Rooms.All(r => r.HeldBy == 1), Is.True);
        Assert.That(first.Map.Rooms.Single(r => r.Name == "dome").Air.PressureKPa, Is.LessThan(5));
        Assert.That(first.Groups.Any(g => g.Side == 1), Is.False, "nobody there takes up arms for the occupier");
        world.Run(TimeSpan.FromHours(2));
        Assert.That((second.Fight!.Outcome, colony.FactionOwnerID), Is.EqualTo((InteriorOutcome.Captured, counter.FactionOwnerID)));
        Assert.That(colony.HasDataBlob<ColonyOccupationDB>(), Is.False, "Blue has only got back what was its own");

        // Day by day it is put right again.
        double Missing() => colony.TryGetDataBlob<ColonyRuinsDB>(out var left) ? left.Map.Passages.Sum(p => p.MostHitPoints - p.HitPoints) : 0;
        double start = Missing();
        world.Run(TimeSpan.FromDays(2));
        Assert.That(Missing(), Is.EqualTo(Math.Max(0, start - 2 * world.Game.GroundCombat.Rules.Assault!.RepairHitPointsPerDay)).Within(1e-6));
        world.Run(TimeSpan.FromDays(40), 4);
        Assert.That(colony.HasDataBlob<ColonyRuinsDB>(), Is.False);
    }

    [Test]
    public void AnArmyBeatenBeforeItsColony_DefendsItFromInside_AndWithoutAGarrisonTheColonyRises()
    {
        var world = new World(_start);
        Entity colony = world.Colony("Blue home"), home = GroundArmies.Raise(colony, "Blue guard", new Dictionary<string, int> { ["rifle-section"] = 2 }, ArmyPosture.Attack);
        var army = StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { ["assault-section"] = 9, ["tank-squad"] = 4 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(3));
        Assert.That(colony.HasDataBlob<InteriorFightDB>(), Is.False, "first the army before it");
        Assert.That(world.Battles, Has.Count.EqualTo(1));
        for (int i = 0; i < 15 && !colony.HasDataBlob<InteriorFightDB>(); i++)
            world.Run(TimeSpan.FromHours(12));
        var db = Fight(colony);
        TestContext.Out.WriteLine($"the battle: {string.Join(" / ", world.Battles[0].Notes.Select(n => n.Text))}; then inside: {string.Join(", ", db.Parties.Select(p => $"{p.Side} {p.Name}"))}");
        Assert.That(world.Battles[0].Winner, Is.EqualTo(world.Battles[0].Armies.Single(a => a.Name == "Red army").Side));
        if (home.IsValid)
            Assert.That(db.Parties.Any(p => p.Side == 1 && p.Name == "Blue guard"), Is.True, "what is left of it is in the building");

        while (!db.Over)
            world.Run(TimeSpan.FromMinutes(10));
        Assert.That(db.Fight!.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        if (home.IsValid)
            Assert.That((home.Blob<ArmyDB>().HomeColonyId, home.Blob<ArmyDB>().Marching), Is.EqualTo((world.Colony("Blue north").Id, true)), "it goes to the next colony of its own");

        // The victor leaves it to itself.
        Assert.That(GroundArmies.March(army, RedSite), Is.True);
        double control = colony.Blob<ColonyOccupationDB>().Control;
        world.Run(TimeSpan.FromDays(3));
        Assert.That(colony.Blob<ColonyOccupationDB>().Control, Is.EqualTo(control - 3 * world.Game.GroundCombat.Rules.Occupation!.LossPerDay).Within(1e-6));
        world.Run(TimeSpan.FromDays(9));
        Assert.That(colony.FactionOwnerID, Is.EqualTo(world.Faction("Blue north").Id), "it has gone back to Blue");
        Assert.That(world.Faction("Blue north").Blob<FactionInfoDB>().Colonies, Does.Contain(colony));
        Assert.That(colony.HasDataBlob<ColonyOccupationDB>(), Is.False);
    }

    /// <summary>Trained soldiers without an army, and an army that still musters, fight inside. Who is left of them is in the pool, and musters, as before.</summary>
    [Test]
    public void TheBarracks_AndWhoStillMusters_DefendTheirBase_AndGoOnWhenItHolds()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        GroundTraining.AddTrained(colony, 85);
        var fresh = GroundArmies.Raise(colony, "Blue recruits", new Dictionary<string, int> { ["rifle-section"] = 2 }, ArmyPosture.Defend, TimeSpan.FromDays(2));
        var ready = fresh.Blob<ArmyDB>().ReadyAt;
        long people = Workforce.PopulationOf(colony);
        StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { ["assault-section"] = 4 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(63));
        var db = Fight(colony);
        Assert.That(db.Over, Is.False);
        var barracks = db.Parties.Single(p => p.ArmyId == AssaultParty.Barracks);
        Assert.That(db.Frames[0].Groups.Where(g => g.State.Id / 1000 == barracks.Number).Select(g => g.State.Members.Sum(m => m.Count)), Is.EqualTo(new[] { 10, 10, 10, 10, 10, 10, 10, 10, 5 }));
        Assert.That(db.Parties.Any(p => p.ArmyId == fresh.Id && p.Side == 1), Is.True);
        Assert.That((GroundTraining.TrainedSoldiers(colony), GroundTraining.ReadySoldiers(colony)), Is.EqualTo((85, 0)), "nobody raises an army from those who fight");

        // Saved in the middle, it comes to the same end.
        var loaded = new World(Save(world.Game));
        foreach (var w in new[] { world, loaded })
        {
            var its = w.Colony("Blue home");
            ToTheEnd(w, its);
            var end = Fight(its).Fight!;
            Assert.That(end.Outcome, Is.EqualTo(InteriorOutcome.Held));
            int Out(int number) => end.Groups.Where(g => g.State.Id / 1000 == number).Sum(g => g.State.Members.Where(m => m.Condition != GroundCondition.NoEffect).Sum(m => m.Count));
            TestContext.Out.WriteLine($"{Out(barracks.Number)} of the barracks were hit; {GroundTraining.TrainedSoldiers(its)} are left");
            Assert.That(GroundTraining.TrainedSoldiers(its), Is.InRange(85 - Out(barracks.Number), 85));
            Assert.That(GroundTraining.ReadySoldiers(its), Is.EqualTo(GroundTraining.TrainedSoldiers(its)));
            Assert.That(people - Workforce.PopulationOf(its), Is.LessThanOrEqualTo(Out(db.Parties.Single(p => p.ArmyId == -1).Number)), "they are not the colony's people any more, so only the militia's dead are missing there");
            var recruits = w.Army("Blue recruits").Blob<ArmyDB>();
            Assert.That((recruits.ReadyAt, recruits.AssaultId), Is.EqualTo((ready, -1)));
        }
        Assert.That(GroundTraining.TrainedSoldiers(loaded.Colony("Blue home")), Is.EqualTo(GroundTraining.TrainedSoldiers(colony)));
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
        world.Run(TimeSpan.FromDays(2.5));
        Assert.That(fresh.Blob<ArmyDB>().ReadyAt, Is.Null, "it is ready when it was to be");
    }

    [Test]
    public void ACapturedBase_LeavesItsNewOwnerNoSoldiersOfTheOld_AndWhoMusteredThereLeaves()
    {
        var world = new World(_start);
        var colony = world.Colony("Blue home");
        GroundTraining.AddTrained(colony, 30);
        var fresh = GroundArmies.Raise(colony, "Blue recruits", new Dictionary<string, int> { ["rifle-section"] = 1, ["supply-column"] = 1 }, ArmyPosture.Defend, TimeSpan.FromDays(2));
        StandAt(GroundArmies.Raise(world.Colony("Red home"), "Red army", new Dictionary<string, int> { ["assault-section"] = 20 }, ArmyPosture.Defend), BlueSite, ArmyPosture.Attack);
        world.Run(TimeSpan.FromSeconds(3));
        ToTheEnd(world, colony);
        Assert.That(Fight(colony).Fight!.Outcome, Is.EqualTo(InteriorOutcome.Captured));
        Assert.That(GroundTraining.TrainedSoldiers(colony), Is.Zero);
        var army = fresh.Blob<ArmyDB>();
        Assert.That((army.ReadyAt, army.Marching, army.HomeColonyId), Is.EqualTo(((DateTime?)null, true, world.Colony("Blue north").Id)));
    }

    /// <summary>The camp of the test enemy knows a handful of goods; a colony with mines and stores of a hundred must not stop its clock.</summary>
    [Test]
    public void AFactionThatKnowsFewGoods_CanTakeAColonyWithMines()
    {
        var world = new World(_start);
        var player = world.Faction("Red home");
        Pulsar4X.Client.Host.TestGroundWar.Start(world.Game, player);
        var (home, camp) = (world.Colony("Red home"), world.Faction("Test enemy camp"));
        var info = camp.Blob<FactionInfoDB>();
        var dug = home.Blob<MiningDB>().ActualMiningRate.Keys.ToList();
        int recipes = info.IndustryDesigns.Count;
        Assert.That(dug.Any(id => !info.Data.CargoGoods.Contains(id)), Is.True, "it does not know them yet");
        ColonyCapture.Take(home, camp.Id, world.Now);
        Assert.That(dug.All(id => info.Data.CargoGoods.Contains(id)), Is.True);
        Assert.That(info.IndustryDesigns, Has.Count.EqualTo(recipes), "how they are made it has not learnt");
        world.Run(TimeSpan.FromDays(10), 5);
    }

    [Test]
    public void TheMapping_PicksTheFirstStructureThatFits()
    {
        var world = new World(_start);
        var (dome, _) = OnTheMoon(world, new() { ["rifle-section"] = 1 });
        var home = world.Colony("Red home");
        Assert.That(ColonyAssaults.StructureOf(dome).UniqueID, Is.EqualTo("habitat-dome"));
        var has = home.Blob<ComponentInstancesDB>().AllComponents.Values.Select(c => c.Design.TemplateID).ToHashSet();
        bool governed = has.Contains("admin-complex") || has.Contains("naval-academy");
        Assert.That(ColonyAssaults.StructureOf(home).UniqueID, Is.EqualTo(governed ? "command-bunker" : "hab-block"));
        var rules = world.Game.GroundCombat.Rules.Assault!;
        var before = rules.Structures;
        try
        {
            rules.Structures = new() { new GroundAssaultRulesBlueprint.StructureChoiceBlueprint { Structure = "not-in-the-data" } };
            Assert.That(ColonyAssaults.StructureOf(dome), Is.Not.Null, "data without a match still give a building");
        }
        finally
        {
            rules.Structures = before;
        }
    }
}

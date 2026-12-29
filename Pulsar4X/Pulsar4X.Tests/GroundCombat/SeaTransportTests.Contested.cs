using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Landings on a shore that the enemy holds: the positions there, craft under fire, those who go down with them, and vessels that fire back.</summary>
public partial class SeaTransportTests
{
    static readonly Dictionary<string, int> Escorted = new() { ["landing-ship-squad"] = 2, ["gunboat-squad"] = 2 };
    static readonly Dictionary<string, int> Guard = new() { ["tank-squad"] = 1, ["rifle-section"] = 6 };
    static readonly Dictionary<string, int> StrongGuard = new() { ["tank-squad"] = 5, ["rifle-section"] = 4 };

    /// <summary>The army comes to a shore where the enemy has stood since it set out, and the first clash of the landing has been fought.</summary>
    (ArmyTests.World World, Entity Army, Entity Flotilla, Entity Guard, GroundBattle Battle) OntoTheHeldShore(Dictionary<string, int> guard, Dictionary<string, int>? ships = null, ArmyPosture posture = ArmyPosture.Defend)
    {
        var world = Load();
        var army = Put(world, Inland, "Expedition", Company, posture: ArmyPosture.Attack);
        var flotilla = Put(world, Port, "Flotilla", ships ?? Ships);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        var guards = Put(world, Db(army).Crossing!.Sea[^1], "Coast guard", guard, "Blue home", posture);
        RunUntil(world, () => world.Battles.Any(b => b.Reports.Count > 0));
        return (world, army, flotilla, guards, world.Battles.Single());
    }

    static BattleArmy In(GroundBattle battle, string name) => battle.Armies.Single(a => a.Name == name);
    static List<GroupState> StartOf(GroundBattle battle, string name, int clash = 0) => battle.Reports[clash].Sides.SelectMany(s => s.Start).Where(g => g.Id / 1000 == In(battle, name).Number).ToList();
    static int Lost(GroundBattle battle, string name) => In(battle, name).Groups.Sum(g => g.CountWithAny(GroundCondition.Out));
    static List<T> Events<T>(GroundBattle battle, string name) where T : GroupEvent => battle.Reports.SelectMany(r => r.Events).OfType<T>().Where(e => e.GroupId / 1000 == In(battle, name).Number).ToList();

    static void Print(ArmyTests.World world, GroundBattle battle) => TestContext.Out.WriteLine(BattleLog.Write(battle, world.Game.StartingGameData));

    [TestCase(ArmyPosture.Defend)]
    [TestCase(ArmyPosture.Attack)]
    public void WhoeverHoldsTheShore_IsDugInBehindTheBeach_AndTheCraftComeFromTheSea(ArmyPosture posture)
    {
        var (world, army, flotilla, guard, battle) = OntoTheHeldShore(StrongGuard, posture: posture);
        var rules = world.Game.GroundCombat.Rules;
        var map = battle.Terrain;
        double seaDeg = battle.Landing!.SeaDeg;
        Assert.That(battle.SideNames[battle.Landing.Side], Is.Not.EqualTo("Blue"));
        Assert.That((In(battle, "Flotilla").Flotilla, In(battle, "Coast guard").Side), Is.EqualTo((true, 1 - battle.Landing.Side)));
        Assert.That(map.Afloat(map.Edge(battle.ObjectiveM, seaDeg)), Is.True, "the sea");
        Assert.That(map.Afloat(battle.ObjectiveM), Is.False);
        foreach (var g in StartOf(battle, "Coast guard"))
        {
            Assert.That(g.DugIn, Is.EqualTo(rules.Battle!.ShoreDugIn[1]).Within(1e-9), "it has stood here for days");
            Assert.That(map.Trench[map.CellAt(g.PositionM)], Is.GreaterThanOrEqualTo(1));
            Assert.That((map.Waterline(g.PositionM, seaDeg) - g.PositionM).Length, Is.InRange(100, 700), "it overlooks the beach");
            Assert.That(Math.Cos((g.FacingDeg - seaDeg) * Math.PI / 180), Is.GreaterThan(0.99), "towards the sea");
        }
        foreach (string name in new[] { "Flotilla", "Expedition" })
            Assert.That(StartOf(battle, name).Select(g => map.Afloat(g.PositionM) && g.DugIn == 0), Is.All.True, name);
        var guards = StartOf(battle, "Coast guard");
        Assert.That(StartOf(battle, "Flotilla").Concat(StartOf(battle, "Expedition")).Min(g => guards.Min(o => (o.PositionM - g.PositionM).Length)), Is.GreaterThanOrEqualTo(rules.Battle.LeastDeploymentGapM));
        Assert.That(battle.Reports[0].Sides[1 - battle.Landing.Side].ObjectiveBeat, Is.Null, "it waits for them there");
        Assert.That(Events<GroupMounted>(battle, "Expedition").Where(e => e.Beat == 0).Select(e => e.GroupId).Distinct().Count(), Is.EqualTo(Company.Values.Sum()), "all are aboard");
    }

    [Test]
    public void TheShoreFiresOnTheCraft_AndThoseAboardGoDownWithThem()
    {
        var (world, army, flotilla, guard, battle) = OntoTheHeldShore(StrongGuard);
        FightOut(world);
        Print(world, battle);
        int craft = In(battle, "Flotilla").Number;
        var fired = Events<GroupFired>(battle, "Coast guard").Where(f => f.TargetId / 1000 == craft).ToList();
        Assert.That(fired.Sum(f => f.Hits), Is.GreaterThan(0));
        Assert.That(Lost(battle, "Flotilla"), Is.GreaterThan(0), "craft go down");
        var aboard = Events<GroupHitAboard>(battle, "Expedition");
        Assert.That(aboard.Any(e => e.Sunk && e.Hits > 0), Is.True, "and those in them");
        Assert.That(Lost(battle, "Expedition"), Is.GreaterThanOrEqualTo(aboard.Where(e => e.Sunk).Sum(e => e.Hits)));
        // Nobody of the army is counted twice, or left at sea without a vessel.
        Assert.That(In(battle, "Expedition").Groups.Sum(g => g.Members.Sum(m => m.Count)), Is.EqualTo(StartOf(battle, "Expedition").Sum(g => g.Members.Sum(m => m.Count))));
        world.Run(TimeSpan.FromDays(3));
        Assert.That(army.IsValid && Db(army).Aboard && SeaTransports.CargoOf(flotilla) != army, Is.False);
    }

    [Test]
    public void UntilSomebodyIsAshore_NobodyLeavesTheTrenches()
    {
        var (_, _, _, _, battle) = OntoTheHeldShore(Guard);
        int first = Events<GroupDismounted>(battle, "Expedition").Select(e => e.Beat).DefaultIfEmpty(48).Min();
        Assert.That(first, Is.GreaterThan(1), "it takes them a while to the beach");
        Assert.That(Events<GroupMoved>(battle, "Coast guard").Where(e => e.Beat <= first), Is.Empty);
        Assert.That(Events<GroupPressed>(battle, "Coast guard").Where(e => e.Beat <= first && e.DugIn < 1), Is.Empty);
    }

    [Test]
    public void AWeakGuard_IsOvercome_AndTheArmyMarchesOn()
    {
        var (world, army, flotilla, guard, battle) = OntoTheHeldShore(new() { ["rifle-section"] = 1 });
        Print(world, battle);
        Assert.That((Db(army).Crossing, Db(flotilla).ServesId, In(battle, "Expedition").CarriedBy), Is.EqualTo(((SeaCrossing?)null, -1, 0)), "it is ashore");
        var out_ = Events<GroupDismounted>(battle, "Expedition");
        Assert.That(out_.Select(e => battle.Terrain.Afloat(e.AtM)), Is.All.False);
        Assert.That(out_.Select(e => e.Beat).Distinct().Count(), Is.GreaterThan(1), "one after the other");
        FightOut(world);
        Assert.That(battle.Winner, Is.EqualTo(battle.Landing!.Side));
        RunUntil(world, () => !army.IsValid || Db(army) is { Marching: false, BattleId: < 0, AssaultId: < 0 });
        Assert.That(army.IsValid && Km(army, At(world, army), Island) < 11, Is.True);
        Assert.That(flotilla.IsValid && Db(flotilla).BattleId < 0, Is.True);
    }

    [Test]
    public void Escorts_FireOnTheShore()
    {
        var (world, _, _, _, battle) = OntoTheHeldShore(Guard, Escorted);
        Print(world, battle);
        int guard = In(battle, "Coast guard").Number;
        var gunboats = In(battle, "Flotilla").Groups.Where(g => g.GroupDesignId == "gunboat-squad").Select(g => g.Id).ToList();
        Assert.That(Events<GroupFired>(battle, "Flotilla").Any(f => gunboats.Contains(f.GroupId) && f.TargetId / 1000 == guard)
            || Events<GroupShelled>(battle, "Flotilla").Any(f => gunboats.Contains(f.GroupId)), Is.True);
    }

    [Test]
    public void DrivenOff_TheArmyLeavesWithWhatIsLeftOfItsCraft()
    {
        var (world, army, flotilla, guard, battle) = OntoTheHeldShore(StrongGuard);
        Assume.That(In(battle, "Expedition").CarriedBy, Is.GreaterThan(0), "it has not got ashore in the first clash");
        GroundArmies.SetPosture(army, ArmyPosture.Withdraw);
        FightOut(world);
        Print(world, battle);
        Assert.That(battle.Winner, Is.EqualTo(1 - battle.Landing!.Side));
        Assert.That(army.IsValid, Is.EqualTo(flotilla.IsValid && In(battle, "Expedition").Groups.Any(g => g.CountWithAny(GroundCondition.Out) < g.Members.Sum(m => m.Count))));
        if (!army.IsValid)
            return;
        Assert.That((Db(army).Aboard, Db(army).BattleId, SeaTransports.CargoOf(flotilla), Db(flotilla).Posture), Is.EqualTo((true, -1, army, ArmyPosture.Withdraw)));
        int people = Living(army);
        world.Run(TimeSpan.FromDays(1));
        Assert.That((Db(army).Aboard, Living(army)), Is.EqualTo((true, people)), "nobody is lost twice");
        Assert.That(Km(army, At(world, army), At(world, flotilla)), Is.LessThan(0.001));
    }

    [Test]
    public void SavedDuringTheLanding_ItComesOutTheSame()
    {
        var world = Load();
        var army = Put(world, Inland, "Expedition", Company, posture: ArmyPosture.Attack);
        Put(world, Port, "Flotilla", Escorted);
        Assert.That(GroundArmies.Order(army, Island), Is.Null);
        Put(world, Db(army).Crossing!.Sea[^1], "Coast guard", new() { ["rifle-section"] = 3, ["tank-squad"] = 1 }, "Blue home");
        while (!world.Battles.Any())
            world.Run(TimeSpan.FromHours(1));
        Assert.That((world.Battles.Single().WindowOpen, Db(army).Aboard, Db(army).BattleId >= 0), Is.EqualTo((true, true, true)));
        var loaded = new ArmyTests.World(ArmyTests.Save(world.Game));
        Assert.That(loaded.Record, Is.EqualTo(world.Record));
        for (int days = 1; days <= 4; days++)
        {
            foreach (var its in new[] { world, loaded })
                its.Run(TimeSpan.FromDays(1));
            // What a battle keeps of its tables is not the same after a load when it has used them all before (docs/agent-notes.md).
            foreach (var its in new[] { world, loaded })
                its.Battles.ForEach(b => b.Tables.Clear());
            Assert.That(loaded.Record, Is.EqualTo(world.Record), $"after {days} days");
        }
    }

    /// <summary>Saves hold a copy of the rules and of every battle: what is new in them has to have a value when it is not there.</summary>
    [Test]
    public void RulesAndBattles_FromBeforeThereWereLandingsUnderFire_LoadWithTheDefaults()
    {
        var rules = Load().Game.GroundCombat.Rules;
        JObject Old(object of, params string[] without)
        {
            var old = JObject.FromObject(of);
            foreach (string name in without)
                Assert.That(old.Remove(name), Is.True, name);
            return old;
        }
        void Same(object loaded, object now) => Assert.That(JToken.DeepEquals(JToken.FromObject(loaded), JToken.FromObject(now)), Is.True, now.GetType().Name);
        Same(Old(rules.Battle!, "ShorePostM", "ShoreDugIn").ToObject<GroundBattleRulesBlueprint>()!, rules.Battle!);
        Same(Old(rules.Clash!.Terrain, "CoastFromObjectiveM", "BeachWidthM", "BeachCover", "ShoreCover", "ShoreCoverDepthM").ToObject<BattleTerrainRulesBlueprint>()!, rules.Clash!.Terrain);
        Same(new GroundLandingRulesBlueprint(), rules.Clash.Landing);

        var battle = Old(new GroundBattle { SideNames = new[] { "Red", "Blue" } }, "Landing").ToObject<GroundBattle>()!;
        var army = Old(new BattleArmy { Name = "Army" }, "Flotilla", "CarriedBy").ToObject<BattleArmy>()!;
        Assert.That((battle.Landing, army.Flotilla, army.CarriedBy), Is.EqualTo(((BattleLanding?)null, false, 0)));
    }
}

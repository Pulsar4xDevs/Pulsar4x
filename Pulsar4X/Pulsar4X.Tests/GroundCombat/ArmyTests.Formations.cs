using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Groups of several designs, and formations of groups and formations.</summary>
public partial class ArmyTests
{
    static readonly Dictionary<string, int> _none = new();

    [Test]
    public void AFormationOfFormations_IsSaved_Loaded_Raised_AndFights()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        var (made, session) = Client(world, "Red home");
        using var server = made;
        int red = world.Colony("Red home").FactionOwnerID, home = world.Colony("Red home").Id;
        string Saved(GameCommand command)
        {
            var result = server.SubmitCommand(session, command);
            Assert.That(result.Accepted, Is.True, result.RejectionReason);
            return result.CommandId!;
        }
        string Refused(GameCommand command) => server.SubmitCommand(session, command).RejectionReason!;
        string Formation(string id, string name, Dictionary<string, int> groups, Dictionary<string, int> formations) => Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec(id, name, groups, formations)));

        string hunters = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Hunters", new Dictionary<string, int> { ["light-scout-tank"] = 1, ["heavy-tank"] = 2 })));
        string mixed = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Foot and gun", new Dictionary<string, int> { ["rifle-soldier"] = 8, ["anti-tank-gun"] = 1, ["supply-truck"] = 1 })));
        string company = Formation("", "A Company", new() { [hunters] = 2, [mixed] = 3 }, new());
        string battalion = Formation("", "First Battalion", new() { ["supply-column"] = 1 }, new() { [company] = 2 });
        string brigade = Formation("", "Brigade", new(), new() { [battalion] = 2, [company] = 1 });

        // None may hold itself, straight or through others.
        Assert.That(Refused(new SaveGroundFormationCommand(red, new GroundFormationSpec(company, "A Company", _none, new Dictionary<string, int> { [company] = 1 }))), Does.Contain("cannot hold itself"));
        Assert.That(Refused(new SaveGroundFormationCommand(red, new GroundFormationSpec(company, "A Company", _none, new Dictionary<string, int> { [battalion] = 1 }))), Does.Contain("First Battalion holds A Company already"));
        Assert.That(Refused(new SaveGroundFormationCommand(red, new GroundFormationSpec(company, "A Company", _none, new Dictionary<string, int> { [brigade] = 1 }))), Does.Contain("Brigade holds A Company already"));

        Assert.That(Refused(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Too many", new Dictionary<string, int> { ["tank"] = 3, ["heavy-tank"] = 2 }))), Does.Contain("at most 4 vehicles"));
        Assert.That(Refused(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "hunters", new Dictionary<string, int> { ["tank"] = 1 }))), Does.Contain("already"));
        Assert.That(Refused(new SaveGroundGroupCommand(red, new GroundGroupSpec("tank-squad", "Mine", new Dictionary<string, int> { ["tank"] = 1 }))), Does.Contain("of your own"));
        Assert.That(Refused(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Empty", _none, _none))), Does.Contain("at least one"));
        Assert.That(Refused(new DeleteGroundFormationCommand(red, company)), Does.Contain("part of"));

        // Two battalions of a column and two companies, and one company more.
        var forces = server.GetGroundForces(session);
        Assert.That(forces.Formations.Single(f => f.Id == brigade).AllGroups, Is.EquivalentTo(new Dictionary<string, long> { [hunters] = 10, [mixed] = 15, ["supply-column"] = 2 }));
        Assert.That(forces.GroupDesigns.Single(g => g.Id == hunters), Has.Property("Members").EqualTo(3).And.Property("People").EqualTo(3 + 2 * 4).And.Property("Yours").True);
        Assert.That(forces.Formations.Select(f => f.Id), Is.SupersetOf(new[] { "rifle-company", "tank-company", "mixed-battalion" }));
        var blue = server.Connect(new ConnectRequest { PlayerName = "Other", FactionId = world.Colony("Blue home").FactionOwnerID }).Session!;
        Assert.That(server.GetGroundForces(blue).Formations.Select(f => f.Id), Does.Not.Contain(brigade));
        Assert.That(server.SubmitCommand(blue, new RaiseArmyCommand(world.Colony("Blue home").Id, "Copy", _none, GroundPosture.Attack) { Formations = new Dictionary<string, int> { [company] = 1 } }).Accepted, Is.False);

        // One of one's own can be changed, and all that hold it change with it.
        Formation(company, "B Company", new() { [hunters] = 1, [mixed] = 2 }, new());
        Assert.That(server.GetGroundForces(session).Formations.Single(f => f.Id == brigade).AllGroups.Values.Sum(), Is.EqualTo(2 + 5 * 3));
        Assert.That(Refused(new RaiseArmyCommand(home, "Horde", _none, GroundPosture.Attack) { Formations = new Dictionary<string, int> { [brigade] = 4 } }), Does.Contain("at most 60 groups, and this one would have 68"));

        // With fewer than the enemy it would dig in out of his sight.
        int id = int.Parse(Saved(new RaiseArmyCommand(home, "Brigade", new Dictionary<string, int> { ["rifle-section"] = 8 }, GroundPosture.Attack) { Formations = new Dictionary<string, int> { [battalion] = 1 } }));
        Assert.That(server.GetGroundForces(session).Armies.Single(a => a.Id == id).Groups.ToDictionary(g => g.Name, g => g.Count),
            Is.EquivalentTo(new Dictionary<string, int> { ["Hunters"] = 2, ["Foot and gun"] = 4, ["supply column"] = 1, ["rifle section"] = 8 }));
        Assert.That(Refused(new DeleteGroundFormationCommand(red, hunters)), Does.Contain("part of B Company"));
        Saved(new DeleteGroundFormationCommand(red, brigade));

        world.Raise("Blue home", "Blue army", ArmyPosture.Attack);
        Saved(new MarchArmyCommand(id, world.Colony("Blue home").Id));
        var onTheMarch = Save(world.Game);
        foreach (var w in new[] { world, new World(onTheMarch) })
        {
            Assert.That(w.Game.StartingGameData.GroundFormations[battalion].Formations, Is.EquivalentTo(new Dictionary<string, int> { [company] = 2 }));
            Assert.That(w.Game.StartingGameData.GroundFormations.ContainsKey(brigade), Is.False);
            // Each group knows its formation: the battalion's own column, a company's groups, and those raised beside it.
            string Names(params string[] groups) => string.Join(" ", groups.Order(StringComparer.Ordinal));
            Assert.That(w.Army("Brigade").Need<ArmyDB>().Groups.GroupBy(g => g.Formation ?? "").ToDictionary(g => g.Key, g => Names(g.Select(x => x.GroupDesignId).ToArray())), Is.EquivalentTo(new Dictionary<string, string>
            {
                [""] = Names(Enumerable.Repeat("rifle-section", 8).ToArray()), ["1"] = "supply-column", ["1.1"] = Names(hunters, mixed, mixed), ["1.2"] = Names(hunters, mixed, mixed),
            }));
            w.Run(TimeSpan.FromHours(72));
            var report = w.Battles.Single().Reports[0];
            var ours = report.Sides.SelectMany(s => s.Start).Where(g => g.TrucksOf == null && (g.GroupDesignId == hunters || g.GroupDesignId == mixed)).Select(g => g.Id).ToHashSet();
            Assert.That(ours, Has.Count.EqualTo(6));
            Assert.That(report.Sides.SelectMany(s => s.Start).Count(g => g.TrucksOf is { } of && ours.Contains(of)), Is.EqualTo(4), "the trucks of the mixed groups, behind them");
            Assert.That(report.Events.OfType<GroupFired>().Any(f => ours.Contains(f.GroupId)), Is.True);
        }
    }

    [Test]
    public void AFormationOfTheGameDataThatHoldsItself_IsRefused_AndCountsStayFinite()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        var data = world.Game.StartingGameData;
        data.GroundFormations["a"] = new GroundFormationBlueprint { UniqueID = "a", Name = "A", Groups = { ["tank-squad"] = 1 }, Formations = { ["b"] = 1 } };
        data.GroundFormations["b"] = new GroundFormationBlueprint { UniqueID = "b", Name = "B", Formations = { ["a"] = 1 } };
        // Each holds a thousand of the one before, twice over: far more than a number has room for, and than there is time to count one by one.
        for (int i = 0; i < 60; i++)
            data.GroundFormations["n" + i] = new GroundFormationBlueprint { UniqueID = "n" + i, Name = "N" + i, Groups = { ["tank-squad"] = 1 }, Formations = i == 0 ? new() : i == 1 ? new() { ["n0"] = 1000 } : new() { ["n" + (i - 1)] = 1000, ["n" + (i - 2)] = 1000 } };
        var (made, session) = Client(world, "Red home");
        using var server = made;
        Assert.That(server.GetGroundForces(session).Formations.Single(f => f.Id == "a").AllGroups, Is.Empty);
        string Raise(string formation) => server.SubmitCommand(session, new RaiseArmyCommand(world.Colony("Red home").Id, "Army", _none, GroundPosture.Attack) { Formations = new Dictionary<string, int> { [formation] = 1 } }).RejectionReason!;
        Assert.That(Raise("a"), Does.Contain("A holds itself: A, in B, in A"));
        Assert.That(Raise("n59"), Does.Contain("at most 60 groups"));
    }

    /// <summary>In a group of men, a gun and a truck, each is a target of its own kind, and the truck keeps its own group in ammunition.</summary>
    [Test]
    public void AMixedGroup_IsHitByWhatSuitsEachOfIt_AndSuppliesItself()
    {
        var field = BattleTests.FullField();
        var mixed = new GroundGroupBlueprint { UniqueID = "mixed", Name = "mixed", Members = { ["rifle-soldier"] = 8, ["anti-tank-gun"] = 1, ["supply-truck"] = 1 } };
        field.Data.GroundGroups["mixed"] = mixed;
        field.Rules.SuppressionScale = 0;
        field.Renew();
        var hits = new Dictionary<(string Design, bool Rifle), int>();
        int refilled = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var terrain = field.Terrain(seed);
            Array.Clear(terrain.HeightM);
            Array.Clear(terrain.Cover);
            Array.Clear(terrain.ObstacleM);
            GroupState Group(int id, string design, double x) => GroupState.Fresh(id, field.Data.GroundGroups[design], 1, new Vec2d(x, 2000), x < 3000 ? 0 : 180, 0, field.Runner);
            var defenders = Group(101, "mixed", 3300);
            defenders = defenders with { Ammo = defenders.Ammo.ToDictionary(a => a.Key, a => a.Key == "round-75mm-ap" ? 2 : a.Value) };
            var report = field.Runner.Run(new ClashSetup((ulong)seed, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
            {
                new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { Group(1, "tank-squad", 2700), Group(2, "rifle-section", 2800) }),
                new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), new[] { defenders }),
            }));
            foreach (var hit in report.Events.OfType<MemberHit>().Where(h => h.GroupId == 101))
                hits[(hit.DesignId, hit.RoundId == "round-rifle")] = hits.GetValueOrDefault((hit.DesignId, hit.RoundId == "round-rifle")) + 1;
            refilled += report.Events.OfType<GroupResupplied>().Count(r => r is { GroupId: 101, FromGroupId: 101, RoundId: "round-75mm-ap" });
        }
        TestContext.Out.WriteLine(string.Join("; ", hits.Select(h => $"{h.Key}: {h.Value}")) + $"; refilled {refilled} times");
        foreach (string design in mixed.Members.Keys)
            Assert.That(hits.GetValueOrDefault((design, false)), Is.GreaterThan(0), $"{design}, by the tanks");
        Assert.That(hits.GetValueOrDefault(("rifle-soldier", true)), Is.GreaterThan(0), "and people by rifles");
        Assert.That(refilled, Is.GreaterThan(0));
    }

    /// <summary>With the mouse: a new formation, another in it, saved, and raised.</summary>
    [Test]
    public void TheBuilder_SavesAGroup_AndOffersItForAnArmy()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        FunctionBar.GetInstance().SetActive();
        var window = GroundForcesWindow.GetInstance();
        window.Open(GroundForcesWindow.View.Formations);
        screen.Frame(3);
        var builder = typeof(GroundForcesWindow).GetField("_builder", HeadlessClient.Any)!.GetValue(window)!;
        object? Get(string name) => typeof(GroundFormationBuilder).GetField(name, HeadlessClient.Any)!.GetValue(builder);
        void Set(string name, object value) => typeof(GroundFormationBuilder).GetField(name, HeadlessClient.Any)!.SetValue(builder, value);
        Assert.That((Get("_formation"), Get("_id")), Is.EqualTo((true, "")), "it begins with a copy of one of the game data");
        Set("_name", "Red company");
        screen.Frame(2);
        screen.Click("group-save");
        string id = (string)Get("_id")!;
        Assert.That(world.Game.StartingGameData.GroundFormations[id].Name, Is.EqualTo("Red company"));
        GroundForcesSource.Refresh();
        screen.Frame(3);
        window.Open(GroundForcesWindow.View.Raise);
        screen.Frame(3);
        Assert.That(((Dictionary<string, int>)typeof(GroundForcesWindow).GetField("_formations", HeadlessClient.Any)!.GetValue(window)!).ContainsKey(id), Is.True, "the raise form has it");
    }
}

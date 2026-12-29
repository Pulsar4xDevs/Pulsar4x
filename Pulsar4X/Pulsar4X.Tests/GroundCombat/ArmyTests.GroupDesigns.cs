using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>How fast a group goes, as the player is told, and groups that were saved and are changed.</summary>
public partial class ArmyTests
{
    [Test]
    public void AGroupGoesAtTheSpeedOfItsSlowest_AndAFormationShowsItsSlowestGroup()
    {
        var world = new World(_start);
        var rules = world.Game.GroundCombat.Rules.Clash!;
        var (made, session) = Client(world, "Red home");
        using var server = made;
        int red = world.Colony("Red home").FactionOwnerID;
        string Group(string name, params string[] units) => server.SubmitCommand(session, new SaveGroundGroupCommand(red, new GroundGroupSpec("", name, units.ToDictionary(u => u, _ => 1)))).CommandId!;
        string tanks = Group("Tanks", "tank"), escorted = Group("Escorted", "tank", "rifle-soldier"), guns = Group("Guns", "tank", "rifle-soldier", "anti-tank-gun");
        string company = server.SubmitCommand(session, new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Company", new Dictionary<string, int> { [tanks] = 3, [escorted] = 1 }, _none))).CommandId!;
        string battalion = server.SubmitCommand(session, new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Battalion", new Dictionary<string, int> { [guns] = 1 }, new Dictionary<string, int> { [company] = 2 }))).CommandId!;

        var forces = server.GetGroundForces(session);
        GroundDesignView Slowest(string group) => forces.Slowest(forces.GroupDesigns.Single(g => g.Id == group).Units.Keys)!;
        Assert.That((Slowest(tanks).Id, Math.Round(Slowest(tanks).SpeedMs, 1)), Is.EqualTo(("tank", rules.VehicleSpeedMs)));
        Assert.That((Slowest(escorted).Id, Math.Round(Slowest(escorted).SpeedMs, 1)), Is.EqualTo(("rifle-soldier", rules.PersonSpeedMs)));
        Assert.That((Slowest(guns).Id, Slowest(guns).SpeedMs), Is.EqualTo(("anti-tank-gun", rules.PushedSpeedMs)));
        Assert.That(forces.Slowest(new string[0]), Is.Null);

        // As the unit designer has it, for every design there is that goes over the ground. One with a chassis from an old game gets another hull there.
        foreach (var design in forces.Designs.Where(d => !d.Flies && (d.Species != "" || d.CustomHull != null)))
            Assert.That(server.PreviewGroundDesign(session, new GroundDesignSpec("", design.Species, design.Components, 0) { CustomHull = design.CustomHull }).Stats
                .Single(s => s.Name == design.Id switch { "patrol-boat" or "gunboat" or "landing-ship" => "Speed on water", "hovercraft" or "amphibious-carrier" => "Speed on land", _ => "Speed in a fight" }).Value,
                Does.StartWith($"{design.SpeedMs * 3.6:0.0} km/h"), design.Id);

        // And how they fare over the ground: by whoever is slowest there.
        var country = GroundFormationBuilder.CrossCountry(forces, new[] { "tank", "supply-truck" })!.Value;
        Assert.That(country.Line, Does.StartWith("Wheels: poor cross-country").And.Contains(forces.Designs.Single(d => d.Id == "supply-truck").Name));
        Assert.That(country.Tip, Does.Contain($"Sand: {rules.VehicleSpeedMs * 0.45 * 3.6:0.0} km/h"));
        Assert.That(GroundFormationBuilder.CrossCountry(forces, new[] { "tank" })!.Value.Line, Does.StartWith("Tracks: good cross-country").And.Contains("in woods"));
        Assert.That(GroundFormationBuilder.CrossCountry(forces, new string[0]), Is.Null);
        var soldier = server.PreviewGroundDesign(session, new GroundDesignSpec("", forces.Designs.Single(d => d.Id == "rifle-soldier").Species, forces.Designs.Single(d => d.Id == "rifle-soldier").Components, 0));
        var stat = soldier.Stats.Single(s => s.Name == "Cross-country");
        Assert.That(stat.Value, Does.StartWith("On foot: good cross-country"));
        Assert.That(stat.Tip, Does.Contain("Ice: 70 %"));

        string Shown(string formation) => GroundFormationBuilder.SpeedOf(forces, forces.Formations.Single(f => f.Id == formation));
        Assert.That((Shown(company), Shown(battalion)), Is.EqualTo(($"{rules.PersonSpeedMs * 3.6:0.0} km/h", $"{rules.PushedSpeedMs * 3.6:0.0} km/h")));
    }

    [Test]
    public void AChangedGroup_KeepsItsId_AndArmiesRaisedBeforeStayAsTheyAre()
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
        string group = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Patrol", new Dictionary<string, int> { ["rifle-soldier"] = 4 })));
        string company = Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Company", new Dictionary<string, int> { [group] = 2 }, _none)));
        Saved(new RaiseArmyCommand(home, "Old", new Dictionary<string, int> { [group] = 1 }, GroundPosture.Defend));

        Assert.That(Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec(group, "Strong patrol", new Dictionary<string, int> { ["rifle-soldier"] = 6, ["tank"] = 1 }))), Is.EqualTo(group));
        Saved(new RaiseArmyCommand(home, "New", _none, GroundPosture.Defend) { Formations = new Dictionary<string, int> { [company] = 1 } });
        foreach (var w in new[] { world, new World(Save(world.Game)) })
        {
            var mine = w.Game.StartingGameData.GroundGroups.Values.Where(g => g.OwnerFactionId == red).ToList();
            Assert.That(mine.Select(g => (g.UniqueID, g.Name)), Is.EqualTo(new[] { (group, "Strong patrol") }));
            Assert.That(mine[0].Members, Is.EquivalentTo(new Dictionary<string, int> { ["rifle-soldier"] = 6, ["tank"] = 1 }));
            int[] Members(string army) => w.Army(army).Blob<ArmyDB>().Groups.Select(g => g.Members.Sum(m => m.Count)).ToArray();
            Assert.That((Members("Old"), Members("New")), Is.EqualTo((new[] { 4 }, new[] { 7, 7 })));
        }
        Assert.That(server.GetGroundForces(session).Armies.Select(a => a.Groups.Single().Name), Is.All.EqualTo("Strong patrol"));
    }

    /// <summary>With the mouse: from the tile of a saved group into the builder, changed and saved.</summary>
    [Test]
    public void TheDesignScreen_ChangesASavedGroup_AndLeavesTheStockOnesAlone()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        var home = world.Colony("Red home");
        int red = home.FactionOwnerID;
        using var screen = new HeadlessClient(world.Game, red);
        FunctionBar.GetInstance().SetActive();
        string Saved(GameCommand command) => screen.Client.SubmitCommandAsync(command).Result.CommandId!;
        string group = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Patrol", new Dictionary<string, int> { ["rifle-soldier"] = 4 })));
        GroundForcesSource.Refresh();
        var groups = () => world.Game.StartingGameData.GroundGroups;

        var panel = DesignPanel.GetInstance();
        panel.SetActive(true);
        panel.SetKindForTest(5);
        screen.Frame(3);
        // Under the switches, the search and the New button.
        for (float y = 320; y < 420 && !panel.DesignerShown; y += 20)
            screen.Click(300, y);
        Assert.That(Field<string>(panel, "_designerKey"), Is.EqualTo(DesignTabs.GroundGroup));
        object Builder() => Field<object>(GroundForcesWindow.GetInstance(), "_builder");
        T Get<T>(string name) => Field<T>(Builder(), name);
        void Set(string name, object value) => typeof(GroundFormationBuilder).GetField(name, HeadlessClient.Any)!.SetValue(Builder(), value);
        Assert.That((Get<string>("_id"), Get<string>("_name")), Is.EqualTo((group, "Patrol")), "one's own is the first tile");
        Assert.That(Get<Dictionary<string, int>>("_parts"), Is.EquivalentTo(new Dictionary<string, int> { ["rifle-soldier"] = 4 }));

        void Change(string name, string part, int count)
        {
            Get<Dictionary<string, int>>("_parts")[part] = count;
            Set("_name", name);
            Set("_changed", true);
        }
        void ClickSave()
        {
            screen.Frame(3);
            screen.Click("group-save");
            Assert.That(Get<bool>("_changed"), Is.False);
        }
        Change("Strong patrol", "tank", 1);
        panel.CloseDesigner();
        panel.OpenDesigner(DesignTabs.GroundGroup, group);
        Assert.That(Get<string>("_name"), Is.EqualTo("Strong patrol"), "opened again, its changes stay");
        ClickSave();
        Assert.That((Get<string>("_id"), groups()[group].Name), Is.EqualTo((group, "Strong patrol")));
        Assert.That(groups()[group].Members, Is.EquivalentTo(new Dictionary<string, int> { ["rifle-soldier"] = 4, ["tank"] = 1 }));

        // One of the game data begins a new one.
        var stock = new Dictionary<string, int>(groups()["tank-squad"].Members);
        panel.OpenDesigner(DesignTabs.GroundGroup, "tank-squad");
        Assert.That((Get<string>("_id"), Get<string>("_name")), Is.EqualTo(("", "")));
        Assert.That(Get<Dictionary<string, int>>("_parts"), Is.EquivalentTo(stock));
        Change("My tanks", "tank", 1);
        ClickSave();
        string mine = Get<string>("_id");
        Assert.That((groups()[mine].Name, groups()[mine].OwnerFactionId), Is.EqualTo(("My tanks", (int?)red)));
        Assert.That((groups()["tank-squad"].OwnerFactionId, groups()["tank-squad"].Members), Is.EqualTo(((int?)null, stock)));

        // One that was deleted while it was on the table is saved as a new one.
        Saved(new DeleteGroundFormationCommand(red, mine));
        GroundForcesSource.Refresh();
        Change("My tanks again", "tank", 2);
        ClickSave();
        Assert.That(groups()[Get<string>("_id")].Name, Is.EqualTo("My tanks again"));

        // The builder in the Ground Forces panel is the same.
        GroundForcesWindow.GetInstance().Open(GroundForcesWindow.View.Formations);
        screen.Frame(3);
        Assert.That((Get<string>("_name"), panel.GetActive()), Is.EqualTo(("My tanks again", false)));

        // The cross on a group that an army has: it leaves the lists, and the army keeps it.
        Saved(new RaiseArmyCommand(home.Id, "Army", new Dictionary<string, int> { [group] = 1 }, GroundPosture.Defend));
        panel.CloseDesigner();
        panel.SetActive(true);
        var panelWidth = typeof(DockLayout).GetField("_panelWidth", BindingFlags.Static | BindingFlags.NonPublic)!;
        object widthBefore = panelWidth.GetValue(null)!;
        try
        {
            typeof(DesignPanel).GetField("_confirmDelete", HeadlessClient.Any)!.SetValue(panel, group);
            panelWidth.SetValue(null, 420f);
            screen.Frame(3);
            string? Refusal() => Field<CommandRefusalNotice>(panel, "_refusal").Current(0);
            // "Yes, delete" is in the lower right corner of the second tile.
            for (float y = 458; y < 486 && !groups()[group].Deleted; y += 6)
                screen.Click(550, y);
            Assert.That((Refusal(), groups()[group].Deleted), Is.EqualTo(((string?)null, true)));
            GroundForcesSource.Refresh();
            Assert.That(GroundForcesSource.Get(screen.Client).Armies.Single().Groups.Single().Name, Is.EqualTo("Strong patrol"));
            GroundForcesWindow.GetInstance().Open(GroundForcesWindow.View.Raise);
            screen.Frame(3);
        }
        finally
        {
            panelWidth.SetValue(null, widthBefore);
        }
    }

    [Test]
    public void GroupsAndFormationsShowTheMapTravelSpeedOfAnArmyRaisedFromThem()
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
        string riders = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Riders", new Dictionary<string, int> { ["rifle-soldier"] = 8, ["troop-truck"] = 1 })));
        string crowded = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Crowded", new Dictionary<string, int> { ["rifle-soldier"] = 12, ["troop-truck"] = 1 })));
        string gunners = Saved(new SaveGroundGroupCommand(red, new GroundGroupSpec("", "Gunners", new Dictionary<string, int> { ["rifle-soldier"] = 2, ["troop-truck"] = 1, ["anti-tank-gun"] = 2 })));
        string shared = Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Shared", new Dictionary<string, int> { [riders] = 1, ["rifle-section"] = 1 }, _none)));
        string carried = Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Carried", new Dictionary<string, int> { ["rifle-section"] = 2, ["troop-carrier-squad"] = 1 }, _none)));
        string tooMany = Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Too many", new Dictionary<string, int> { ["rifle-section"] = 3, ["troop-carrier-squad"] = 1 }, _none)));
        string nested = Saved(new SaveGroundFormationCommand(red, new GroundFormationSpec("", "Nested", new Dictionary<string, int> { ["tank-squad"] = 1 }, new Dictionary<string, int> { [carried] = 1 })));

        var forces = server.GetGroundForces(session);
        var rules = world.Game.GroundCombat.Rules.Battle!;
        Assert.That((forces.MarchKmPerDay, forces.MountedMarchKmPerDay), Is.EqualTo((rules.MarchKmPerDay, rules.MountedMarchKmPerDay)));
        Assert.That(forces.MountedMarchKmPerDay, Is.GreaterThan(forces.MarchKmPerDay));

        // What an army of these groups marches at, once it is raised.
        double Raised(string name, Dictionary<string, int> groups)
        {
            Assert.That(server.SubmitCommand(session, new RaiseArmyCommand(home, name, groups, GroundPosture.Defend)).Accepted, Is.True);
            return server.GetGroundForces(session).Armies.Single(a => a.Name == name).KmPerDay;
        }
        double RaisedFormation(string name, string formation)
            => Raised(name, forces.Formations.Single(f => f.Id == formation).AllGroups.ToDictionary(g => g.Key, g => (int)g.Value));

        double Drives(string design) => GroundHasteTests.KmPerDay(world.Game.StartingGameData, design);
        double tanksGo = Drives("tank"), carriersGo = Drives("troop-carrier"), trucksGo = Drives("troop-truck");
        var expected = new Dictionary<string, double>
        {
            ["rifle-section"] = rules.MarchKmPerDay, ["tank-squad"] = tanksGo, ["troop-carrier-squad"] = carriersGo,
            ["anti-tank-gun-team"] = rules.MarchKmPerDay, ["medical-team"] = rules.MarchKmPerDay, [riders] = trucksGo,
            [crowded] = rules.MarchKmPerDay, [gunners] = rules.MarchKmPerDay,
        };
        foreach (var (group, km) in expected)
        {
            var design = forces.GroupDesigns.Single(g => g.Id == group);
            Assert.That(GroundMarch.KmPerDay(GroundMarch.Of(forces, new Dictionary<string, long> { [group] = 1 }), forces.MarchKmPerDay, forces.MountedMarchKmPerDay), Is.EqualTo(km), group);
            Assert.That(Raised("Army of " + group, new Dictionary<string, int> { [group] = 1 }), Is.EqualTo(km), group);
            Assert.That(GroundFormationBuilder.SpeedsOf(forces, design), Does.EndWith($", {km:0} km a day"), group);
        }

        var formations = new Dictionary<string, double>
        {
            ["mechanised-company"] = carriersGo, ["tank-company"] = tanksGo,
            ["rifle-company"] = rules.MarchKmPerDay, [carried] = carriersGo, [tooMany] = rules.MarchKmPerDay, [nested] = tanksGo,
            [shared] = rules.MarchKmPerDay,
        };
        foreach (var (formation, km) in formations)
        {
            var view = forces.Formations.Single(f => f.Id == formation);
            Assert.That(RaisedFormation("Army of " + formation, formation), Is.EqualTo(km), formation);
            Assert.That(GroundMarch.KmPerDay(GroundMarch.Of(forces, view.AllGroups), forces.MarchKmPerDay, forces.MountedMarchKmPerDay), Is.EqualTo(km), formation);
            Assert.That(GroundFormationBuilder.SpeedsOf(forces, view), Does.EndWith($", {km:0} km a day"), formation);
        }

        // Why it walks, in words, and how far it gets on its fuel.
        string Travel(params (string Id, int Count)[] units) => GroundFormationBuilder.MapTravel(forces, new[] { GroundMarch.Of(forces, units.ToDictionary(u => u.Id, u => u.Count), 1) });
        (IReadOnlyDictionary<string, int>, long) Many(params (string Id, int Count)[] units) => (units.ToDictionary(u => u.Id, u => u.Count), 1);
        string Range(params (string Id, int Count)[] units) => GroundFormationBuilder.Range(forces, new[] { Many(units) }, new[] { GroundMarch.Of(forces, units.ToDictionary(u => u.Id, u => u.Count), 1) });
        double walk = rules.MarchKmPerDay, ride = trucksGo;
        Assert.That(Travel(("rifle-soldier", 8), ("troop-truck", 1)), Is.EqualTo($"Map travel: {ride:0} km a day, as everybody rides or drives."));
        Assert.That(Travel(("rifle-soldier", 12), ("troop-truck", 1)), Is.EqualTo($"Map travel: {walk:0} km a day: its 12 soldiers need 12 seats and its vehicles have 10."));
        Assert.That(Travel(("rifle-soldier", 1), ("tank", 1)), Is.EqualTo($"Map travel: {walk:0} km a day: its 1 soldier needs 1 seat and its vehicles have none."));
        Assert.That(Travel(("rifle-soldier", 2), ("troop-truck", 1), ("anti-tank-gun", 2)), Is.EqualTo($"Map travel: {walk:0} km a day: there are guns with no vehicle with an engine to tow them."));
        Assert.That(Range(("rifle-soldier", 8), ("troop-truck", 1)), Is.EqualTo("Range: 300 km, about 0.4 days of fuel."));
        Assert.That(Range(("rifle-soldier", 12), ("troop-truck", 1)), Is.EqualTo($"Range: 300 km, about {300 / walk:0.#} {(walk == 300 ? "day" : "days")} of fuel."), "the days are those at its own pace");
        Assert.That(Range(("tank", 1), ("troop-truck", 1)), Is.EqualTo("Range: 186 km, about 0.3 days of fuel."), "they share their fuel");
        Assert.That(GroundMarch.RangeKm(forces, new[] { Many(("tank", 1)), Many(("troop-truck", 1)) }), Is.EqualTo(500 / 3.0).Within(1e-9), "in two groups the tank runs out first");
        Assert.That(GroundMarch.RangeKm(forces, new[] { Many(("tank", 1)), Many(("troop-truck", 1)), Many(("fuel-truck", 1)) }), Is.EqualTo((500 + 150 + 150 + 2000) / 4.0).Within(1e-9), "the tanker fills all up");
        Assert.That(Range(("tank", 3), ("fuel-truck", 1)), Is.EqualTo("Range: 384 km, about 0.7 days of fuel, with 2,000 kg that its tankers bring."));
        Assert.That(Range(("rifle-soldier", 8)), Is.Empty, "nobody on foot needs fuel");
        Assert.That(Range(("anti-tank-gun", 1)), Is.Empty);
        // A micro-reactor burns none, and what drives beside it still does.
        var reactor = forces with { Designs = forces.Designs.Select(d => d.Id == "tank" ? d with { FuelKg = 0, FuelKgPerKm = 0 } : d).ToList() };
        Assert.That(GroundFormationBuilder.Range(reactor, new[] { Many(("tank", 1)) }, Array.Empty<GroundMarchGroup>()), Is.EqualTo("Range: unlimited, as its vehicles need no fuel."));
        Assert.That(GroundMarch.RangeKm(reactor, new[] { Many(("tank", 1)), Many(("troop-truck", 1)) }), Is.EqualTo(300).Within(1e-9));

        // Nothing in it: no speed, and no error.
        Assert.That(GroundMarch.Of(forces, new Dictionary<string, long>()), Is.Empty);
        Assert.That(GroundFormationBuilder.SpeedsOf(forces, new GroundFormationView("none", "None", true, _none, _none, new Dictionary<string, long>())), Is.Empty);
    }

}

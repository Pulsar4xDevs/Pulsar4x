using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Vehicles with a custom hull in a game: on the designer's table, saved, loaded, raised and in a fight.</summary>
public partial class ArmyTests
{
    static string[] StockPartsWithoutHull(World world, string design)
        => world.Game.StartingGameData.GroundDesigns[design].Components.Where(c => world.Game.StartingGameData.GroundComponents[c].Kind != GroundComponentKind.Hull).ToArray();

    [Test]
    public void ACustomHull_IsSaved_Raised_AndFights_AndIsTheSameAfterALoad()
    {
        var world = new World(_start);
        world.Game.Settings.FreeArmies = true;
        var (made, session) = Client(world, "Red home");
        using var server = made;
        int red = world.Colony("Red home").FactionOwnerID, home = world.Colony("Red home").Id;
        var spec = new GroundDesignSpec("Own tank", "", StockPartsWithoutHull(world, "tank"), 1) { CustomHull = new() { FrontMm = 90 } };
        var stats = server.PreviewGroundDesign(session, spec with { TestAgainst = "tank" });
        foreach (var s in stats.Stats)
            TestContext.Out.WriteLine($"{s.Section}: {s.Name} {s.Value}");
        Assert.That(stats.Problem, Is.Empty);
        Assert.That(stats.Stats.Select(s => s.Section), Does.Contain("Custom hull").And.Contain("Its hits on Tank").And.Contain("Hits of Tank on it"));
        Assert.That(stats.Stats.Single(s => s.Section == "Armour" && s.Name == "Front").Value, Is.EqualTo("90 mm armour steel"));

        // The engine is moved by hand, and stays there.
        var engine = stats.Hull!.Parts.Single(p => p.Place.Component == "tank-engine").Place;
        var put = engine with { XM = engine.XM - 0.5 };
        spec = spec with { CustomHull = spec.CustomHull with { Places = new[] { put } } };
        var saved = server.SubmitCommand(session, new SaveGroundDesignCommand(red, spec));
        Assert.That(saved.Accepted, Is.True, saved.RejectionReason);
        string id = saved.CommandId!;
        // On top of the driver: refused.
        var driver = stats.Hull.Parts.Single(p => p.SlotId == "crewman.1").Place;
        var crowded = server.SubmitCommand(session, new SaveGroundDesignCommand(red, spec with
        {
            Name = "Crowded", CustomHull = spec.CustomHull with { Places = new[] { driver, driver with { Number = 2 } } },
        }));
        Assert.That((crowded.Accepted, crowded.RejectionReason), Is.EqualTo((false, "Crew member 1 and Crew member 2 are in the same place. Move one of them.")));

        // What the client is shown makes the same design again, part for part.
        var view = server.GetGroundForces(session).Designs.Single(d => d.Id == id);
        Assert.That(view.CustomHull!.Places, Does.Contain(put).And.Count.EqualTo(view.Components.Count - 1), "all but the smoke dischargers, which are outside");
        string Hull(GroundDesignBlueprint design) => JsonConvert.SerializeObject(design.CustomHull);
        var blueprint = world.Game.StartingGameData.GroundDesigns[id];
        Assert.That(Hull(world.Game.GroundCombat.Draft(new GroundDesignSpec("Again", "", view.Components, 1) { CustomHull = view.CustomHull })), Is.EqualTo(Hull(blueprint)));

        var raised = server.SubmitCommand(session, new RaiseArmyCommand(home, "Own tanks", new Dictionary<string, int>(TestForce) { [id] = 6 }, GroundPosture.Attack));
        Assert.That(raised.Accepted, Is.True, raised.RejectionReason);
        world.Raise("Blue home", "Blue army", ArmyPosture.Defend);
        Assert.That(server.SubmitCommand(session, new MarchArmyCommand(int.Parse(raised.CommandId!), world.Colony("Blue home").Id)).Accepted, Is.True);
        var loaded = new World(Save(world.Game));
        Assert.That(Hull(loaded.Game.StartingGameData.GroundDesigns[id]), Is.EqualTo(Hull(blueprint)));
        Assert.That(loaded.Game.StartingGameData.GroundDesigns.Values.Count(d => d.CustomHull != null), Is.EqualTo(1), "no other has one");
        loaded.Run(TimeSpan.FromHours(72));
        var report = loaded.Battles.Single().Reports[0];
        var ours = report.Sides.SelectMany(s => s.Start).Where(g => g.GroupDesignId == id).Select(g => g.Id).ToHashSet();
        Assert.That(report.Events.OfType<GroupFired>().Count(f => ours.Contains(f.GroupId) && f.RoundId.StartsWith("round-75mm")), Is.GreaterThan(0));
        int hit = Enumerable.Range(0, report.Events.Count).First(i => report.Events[i] is MemberHit h && ours.Contains(h.GroupId));
        Assert.That(loaded.Game.GroundCombat.ReplayHit(loaded.Colony("Red home").Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Blob<GroundBattleDB>(), 0, hit, out string problem), Is.Not.Null, problem);
    }

    [Test]
    public void TheWorldsToDesignFor_BeginWithTheHomeworld_AndChangeOnlyTheFigures()
    {
        var world = new World(_start);
        var (made, session) = Client(world, "Red home");
        using var server = made;
        var worlds = server.GetGroundForces(session).Worlds;
        var home = GroundArmies.BodyOf(world.Raise("Red home", "Red army", ArmyPosture.Defend));
        Assert.That(worlds[0].Id, Is.EqualTo(home.Id.ToString()));
        Assert.That(worlds.Select(w => w.Id), Does.Contain("earth-like").And.Contain("airless-moon"));
        Assert.That(worlds.Select(w => w.Id), Is.Unique);

        var jet = new GroundDesignSpec("Jet", "", world.Game.StartingGameData.GroundDesigns["attack-jet"].Components, 1);
        string Flies(string on) => server.PreviewGroundDesign(session, jet with { World = on }).Stats.Single(s => s.Name == "Flies there").Value;
        Assert.That((Flies("earth-like"), Flies("airless-moon")[..3]), Is.EqualTo(("yes", "NO.")));
        Assert.That(server.PreviewGroundDesign(session, jet).Stats.Select(s => s.Section), Does.Contain("On " + worlds[0].Name), "when none was chosen");
        Assert.That(server.PreviewGroundDesign(session, jet with { World = "airless-moon" }).Problem, Is.Empty, "it can still be saved");
    }

    /// <summary>With the mouse: from a stock tank to one with a hull of one's own, a part picked and dragged in the picture, saved, and opened again.</summary>
    [Test]
    public void TheUnitDesigner_WrapsAHullRoundTheParts_AndTheyAreDraggedInThePicture()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            var panel = DesignPanel.GetInstance();
            panel.OpenDesigner(DesignTabs.GroundUnit, "tank");
            screen.Frame(3);
            var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
            var hull = Field<GroundHullEditor>(units, "_hull");
            GroundDesignStats Stats() => Field<GroundDesignStats>(units, "_stats");
            Assert.That((hull.On, Stats().Hull), Is.EqualTo((false, (GroundCustomHullView?)null)));
            // The first of the chassis.
            for (float y = 150; y < 320 && !hull.On; y += 10)
                screen.Click(560, y);
            screen.Frame(3);
            Assert.That((hull.On, Stats().Problem, viewer.Looks), Is.EqualTo((true, "", GroundDesignViewer.Look.Cutaway)));
            Assert.That(Field<List<string>>(units, "_parts"), Does.Not.Contain("tank-hull").And.Contain("tank-engine"));
            Assert.That(hull.Made!.Parts.Any(p => p.Overlaps), Is.False);

            // A click in the picture picks the part in front.
            Vector2 On(string slot)
            {
                var part = viewer.Shown!.Model.Modules.Single(m => m.SlotId == slot);
                var middle = (part.Min + part.Max) * 0.5;
                Assert.That(viewer.Camera.Project(new Vector3((float)middle.X, (float)middle.Y, (float)middle.Z), out var at, out _), Is.True);
                return at;
            }
            viewer.Camera.SetView(90, 60);
            screen.Frame(2);
            screen.Click(On("tank-engine.1").X, On("tank-engine.1").Y);
            screen.Frame(2);
            Assert.That(hull.Picked?.SlotId, Is.EqualTo("tank-engine.1"));

            // By its arrow to the rear, and the figures follow.
            var from = hull.Picked!.Place;
            var middle = On("tank-engine.1");
            float reach = 0.75f + viewer.Camera.Distance * 0.06f;
            var solid = viewer.Shown!.Model.Modules.Single(m => m.SlotId == "tank-engine.1");
            var tip3 = (solid.Min + solid.Max) * 0.5;
            viewer.Camera.Project(new Vector3((float)tip3.X + reach, (float)tip3.Y, (float)tip3.Z), out var tip, out _);
            var io = ImGui.GetIO();
            io.AddMousePosEvent(tip.X, tip.Y);
            screen.Frame();
            io.AddMouseButtonEvent(0, true);
            screen.Frame();
            var to = tip - (tip - middle) / reach;
            io.AddMousePosEvent(to.X, to.Y);
            screen.Frame(2);
            io.AddMouseButtonEvent(0, false);
            screen.Frame(2);
            var moved = hull.Picked!;
            Assert.That((moved.Place.XM, moved.Place.YM, moved.Place.ZM), Is.EqualTo((Math.Round(from.XM - 1, 3), from.YM, from.ZM)), "a metre to the rear");
            Assert.That((moved.Moved, hull.Spec.Places.Count, Stats().Problem), Is.EqualTo((true, 1, "")));

            // Into the gun's crew: red, and there is no saving it.
            hull.Put(moved.Place with { XM = hull.Made!.Parts.Single(p => p.SlotId == "crewman.1").Place.XM, ZM = 0.6 });
            hull.Put(hull.Made.Parts.Single(p => p.SlotId == "crewman.1").Place);
            screen.Frame(3);
            Assert.That(hull.Made!.Parts.Count(p => p.Overlaps), Is.EqualTo(2));
            Assert.That(Stats().Problem, Does.Contain("are in the same place"));
            hull.ArrangeAll();
            hull.Put(moved.Place);
            typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Own tank");
            screen.Frame(3);
            Assert.That(Stats().Problem, Is.Empty);
            for (float y = 800; y < 850 && Field<string>(units, "_saved").Length == 0; y += 10)
                screen.Click(800, y);
            var saved = world.Game.StartingGameData.GroundDesigns.Values.Single(d => d.Name == "Own tank");
            Assert.That(saved.CustomHull!.Spec.Places, Does.Contain(moved.Place));

            // A stock one again, with its chassis, and back to the saved one with every part in its place.
            GroundForcesSource.Refresh();
            panel.OpenDesigner(DesignTabs.GroundUnit, "heavy-tank");
            screen.Frame(3);
            Assert.That((hull.On, Stats().Hull, Stats().Problem), Is.EqualTo((false, (GroundCustomHullView?)null, "")));
            panel.OpenDesigner(DesignTabs.GroundUnit, saved.UniqueID);
            screen.Frame(3);
            Assert.That((hull.On, Stats().Problem), Is.EqualTo((true, "")));
            Assert.That(hull.Made!.Parts.Select(p => p.Place), Is.EqualTo(saved.CustomHull.Spec.Places));
            Assert.That(GroundCustomHullSpec.Same(hull.Spec, saved.CustomHull.Spec), Is.True);

            // A part that is taken out takes its place with it.
            Field<List<string>>(units, "_parts").Remove("crewman");
            screen.Frame(3);
            Assert.That(hull.Spec.Places.Count(p => p.Component == "crewman"), Is.EqualTo(3));
            panel.SetActive(false);
            screen.Frame();
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }

    /// <summary>Begun with nothing: no chassis is picked first.</summary>
    [Test]
    public void AHullOfOnesOwn_IsBegunFromNothing()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        var panel = DesignPanel.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundUnit, "rifle-soldier");
        screen.Frame(3);
        var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        var hull = Field<GroundHullEditor>(units, "_hull");
        // The third of the kinds.
        for (float y = 140; y < 200 && !hull.On; y += 6)
            screen.Click(270, y);
        Assert.That((hull.On, Field<string>(units, "_species"), Field<List<string>>(units, "_parts").Count), Is.EqualTo((true, "", 0)));
        screen.Frame(3);
        Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Does.StartWith("Pick its components"));
        Field<List<string>>(units, "_parts").AddRange(new[] { "crewman", "crewman", "truck-engine", "tank-track", "tank-track", "autocannon-30mm" });
        screen.Frame(3);
        var stats = Field<GroundDesignStats>(units, "_stats");
        Assert.That(stats.Problem, Is.Empty);
        Assert.That(stats.Hull!.Parts.Count, Is.GreaterThan(6), "with the gun's ammunition");
        panel.SetActive(false);
        screen.Frame();
    }
}

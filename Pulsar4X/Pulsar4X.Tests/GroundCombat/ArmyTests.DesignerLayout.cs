using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The panels of the unit designer, with the mouse: the parts on offer, the inspected part, the saved designs and the design's own tabs.</summary>
public partial class ArmyTests
{
    static GroundUnitDesigner OpenUnitDesigner(HeadlessClient screen, string? design)
    {
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
        screen.Frame(3);
        return GroundUnitDesignWindow.GetInstance().DesignerForTest;
    }

    static void CloseUnitDesigner(HeadlessClient screen)
    {
        DesignPanel.GetInstance().SetActive(false);
        screen.Frame();
    }

    static void PickCategory(HeadlessClient screen, string category)
    {
        screen.Click("category");
        screen.Click("category-" + category);
    }

    [Test]
    public void ANewVehicle_IsPutTogetherFromThePartsList_AndSaved()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var units = OpenUnitDesigner(screen, "rifle-soldier");
        List<string> Parts() => Field<List<string>>(units, "_parts");
        GroundDesignStats Stats() => Field<GroundDesignStats>(units, "_stats");
        Assert.That(screen.Items.Keys, Is.SupersetOf(new[] { "tab-Parts", "tab-Inspect", "tab-Design", "tab-Stats", "tab-Test Fire", "tab-Check", "create-new", "copy-design", "save-bar", "part-rifle" }));

        screen.Click("create-new");
        screen.Click("new-Vehicle");
        Assert.That((Field<string>(units, "_species"), Field<bool>(units, "_flies"), string.Join(",", Parts()), Field<GroundHullEditor>(units, "_hull").On), Is.EqualTo(("", false, "crewman", true)), "there is only one kind of crew");
        Assert.That(Stats().Problem, Does.StartWith("It needs a gun"));
        foreach (var (category, parts) in new[]
        {
            ("Crew", new[] { "crewman" }), ("Ground Engines", new[] { "combustion-engine" }), ("Running Gear", new[] { "tank-track", "tank-track" }), ("Guns", new[] { "autocannon-30mm" }), ("Ammunition", new[] { "shell-box-30mm-ap" }),
        })
        {
            PickCategory(screen, category);
            foreach (string part in parts)
                screen.Click("add-" + part);
        }
        Assert.That(Stats().Problem, Is.Empty);
        Assert.That(Parts().Count(p => p == "crewman"), Is.EqualTo(2));
        Assert.That(Parts().Count(p => p == "fuel-tank"), Is.EqualTo(1), "it came with the engine, as there is only one kind");
        var packs = Stats().Ammo.Single().Packs;
        Assert.That(packs.Single(p => p.Id == "shell-box-30mm-ap").Count, Is.EqualTo(packs.Single(p => p.Id == "shell-box-30mm-ap").Standard + 1), "one more than its standard load");
        Assert.That(screen.Items.Keys.Where(k => k.StartsWith("part-") && k != "part-search"), Has.All.StartsWith("part-shell-box-30mm").Or.All.StartsWith("part-shell"), "only what the gun fires");
        PickCategory(screen, "Fuel & Power");
        screen.Click("add-fuel-tank");
        Assert.That(Parts().Count(p => p == "fuel-tank"), Is.EqualTo(2));

        // The design's own list changes the counts.
        screen.Click("more-crewman");
        Assert.That(Parts().Count(p => p == "crewman"), Is.EqualTo(3));
        screen.Click("less-crewman");
        screen.Click("remove-tank-track");
        Assert.That((Parts().Count(p => p == "crewman"), Parts().Contains("tank-track"), Stats().Problem), Is.EqualTo((2, false, "It has an engine and no tracks, wheels or legs.")));
        PickCategory(screen, "Running Gear");
        // A track comes with 6 road wheels, and there is none with fewer than 2.
        screen.Click("add-tank-track");
        Assert.That(Parts().Count(p => p == "tank-track"), Is.EqualTo(6));
        for (int wheels = 5; wheels >= 2; wheels--)
        {
            screen.Click("less-tank-track");
            Assert.That(Parts().Count(p => p == "tank-track"), Is.EqualTo(wheels));
        }
        screen.Click("less-tank-track");
        Assert.That(Parts(), Does.Not.Contain("tank-track"));
        screen.Click("add-tank-track");
        screen.Click("add-tank-track");
        Assert.That(Parts().Count(p => p == "tank-track"), Is.EqualTo(7));

        // It is saved once, and under another name again; the way on to a group is under Check.
        typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Half-track");
        screen.Frame(3);
        screen.Click("tab-Check");
        screen.Click("save-check");
        string saved = Field<string>(units, "_saved");
        Assert.That(world.Game.StartingGameData.GroundDesigns[saved].Name, Is.EqualTo("Half-track"));
        screen.Click("group");
        Assert.That(GroundForcesWindow.GetInstance().DesignerShown, Is.True);
        GroundForcesWindow.GetInstance().SetActive(false);
        screen.Frame();
    }

    [Test]
    public void ANewAircraft_IsOfferedLift_AndHasAThinSkin()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var units = OpenUnitDesigner(screen, "tank");
        PickCategory(screen, "Running Gear");
        screen.Click("create-new");
        screen.Click("new-Aircraft");
        Assert.That((Field<bool>(units, "_flies"), Field<string>(units, "_category")), Is.EqualTo((true, "All")), "there are no wheels to list");
        PickCategory(screen, "Lift");
        Assert.That(screen.Items.Keys, Does.Contain("add-swept-wing").And.Not.Contain("add-tank-track"));
        foreach (string part in new[] { "swept-wing", "swept-wing" })
            screen.Click("add-" + part);
        foreach (var (category, part) in new[] { ("Air Engines", "jet-engine"), ("Propellers & Exhausts", "jet-exhaust"), ("Equipment", "recon-camera-suite") })
        {
            PickCategory(screen, category);
            screen.Click("add-" + part);
        }
        Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Is.Empty);
        Assert.That(Field<GroundHullEditor>(units, "_hull").Spec.FrontMm, Is.EqualTo(1.2));
        CloseUnitDesigner(screen);
    }

    [Test]
    public void APickedPart_IsInTheInspectTab_WhereItIsMovedAndTakenOut()
    {
        var world = new World(_start);
        // High enough for the place of an engine to be in view under its sliders.
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1360, 1400);
        var units = OpenUnitDesigner(screen, "tank");
        var hull = Field<GroundHullEditor>(units, "_hull");
        Assert.That(screen.Items.Keys, Does.Not.Contain("place-X"));
        // From the design's list, and as the picture does it.
        screen.Click("row-tank-engine");
        Assert.That((hull.Picked?.SlotId, Field<string>(units, "_inspect")), Is.EqualTo(("tank-engine.1", "tank-engine")));
        Assert.That(screen.Items.Keys, Does.Contain("place-X").And.Contain("place-Y").And.Contain("place-Z").And.Contain("inspect-remove"));
        hull.Pick("crewman.2");
        screen.Frame(3);
        Assert.That(Field<string>(units, "_inspect"), Is.EqualTo("crewman"));

        // The plus after the number is a step to the front.
        var at = hull.Picked!.Place;
        ClickStep(screen, "place-X");
        Assert.That((hull.Picked.Place.XM, hull.Picked.Moved), Is.EqualTo((System.Math.Round(at.XM + 0.1, 3), true)));
        screen.Click("re-auto-place");
        Assert.That((hull.Picked!.Place, hull.Spec.Places.Count), Is.EqualTo((at, 0)));

        // The second of the crew is taken out, and the fourth, put by hand, is the third and stays.
        var fourth = hull.Made!.Parts.Single(p => p.SlotId == "crewman.4").Place;
        hull.Put(fourth);
        screen.Frame(3);
        screen.Click("inspect-remove");
        Assert.That(hull.Spec.Places, Is.EqualTo(new[] { fourth with { Number = 3 } }));
        Assert.That(hull.Made!.Parts.Count(p => p.Place.Component == "crewman"), Is.EqualTo(3));

        // What is outside has stats and no place.
        screen.Click("row-smoke-dischargers");
        Assert.That(screen.Items.Keys, Does.Contain("inspect-remove").And.Not.Contain("place-X"));
        CloseUnitDesigner(screen);
    }

    /// <summary>With the box ticked nothing moves but what the player moves, a new part finds a free place, and it is saved with the design.</summary>
    [Test]
    public void KeepPartsInPlace_HoldsThemThroughEdits_AndIsSavedWithTheDesign()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1360, 1400);
        var units = OpenUnitDesigner(screen, "fuel-truck");
        var hull = Field<GroundHullEditor>(units, "_hull");
        Dictionary<string, GroundPartPlace> Places() => hull.Made!.Parts.ToDictionary(p => p.SlotId, p => p.Place);
        GroundPlacedPartView Part(string slot) => hull.Made!.Parts.Single(p => p.SlotId == slot);
        void Stay(Dictionary<string, GroundPartPlace> before, string what, params string[] but)
        {
            var now = Places();
            Assert.That(before.Where(p => !but.Contains(p.Key)).Where(p => now[p.Key] != p.Value).Select(p => p.Key), Is.Empty, what);
        }
        Assert.That((hull.Spec.KeepPlaces, hull.Spec.Places.Count), Is.EqualTo((false, 0)), "off at first");
        var start = Places();
        PickCategory(screen, "Fuel & Power");
        screen.Click("add-fuel-tank");
        Assert.That(start.Any(p => Places()[p.Key] != p.Value), Is.True, "without it the others make room");
        screen.Click("less-fuel-tank");
        Assert.That(Places(), Is.EquivalentTo(start));

        screen.Click("keep-places");
        Stay(start, "ticked");
        screen.Click("add-fuel-tank");
        Stay(start, "one more");
        Assert.That(hull.Made!.Parts, Has.Count.EqualTo(start.Count + 1));
        Assert.That(hull.Made.Parts.Any(p => p.Overlaps), Is.False, "in a free place");

        // Moved by hand.
        var before = Places();
        hull.Pick("fuel-tank.1");
        screen.Frame(3);
        ClickStep(screen, "place-X");
        Assert.That(Places()["fuel-tank.1"].XM, Is.EqualTo(System.Math.Round(before["fuel-tank.1"].XM + 0.1, 3)));
        Stay(before, "one was moved", "fuel-tank.1");

        // Higher: it stands where it stood, at once.
        before = Places();
        var forces = GroundForcesSource.Get(screen.Client);
        var height = forces.Fittings.Single(f => f.Id == "fuel-tank").Properties.Single(p => p.Id == "HeightM");
        double Foot() => Part("tanker-tank.1").Place.ZM - Part("tanker-tank.1").SizeM[2] / 2;
        double foot = Foot(), high = Part("tanker-tank.1").SizeM[2];
        units.SetFitting("tanker-tank", height, height.Max);
        screen.Frame();
        Assert.That(Part("tanker-tank.1").SizeM[2], Is.GreaterThan(high));
        Assert.That(Foot(), Is.EqualTo(foot).Within(0.001));
        Stay(before, "another grew", "tanker-tank.1");

        // One in another: both are red and stay, until it is to find a place by itself.
        before = Places();
        var tanker = before["tanker-tank.1"];
        hull.Put(before["fuel-tank.1"] with { XM = tanker.XM, YM = tanker.YM, ZM = tanker.ZM });
        screen.Frame(3);
        Assert.That((Part("fuel-tank.1").Overlaps, Part("tanker-tank.1").Overlaps), Is.EqualTo((true, true)));
        Stay(before, "one is in the way", "fuel-tank.1");
        screen.Click("place-auto");
        Assert.That(Part("fuel-tank.1").Overlaps, Is.False);
        Stay(before, "it found a place", "fuel-tank.1");

        // Taken out, and then saved and opened again.
        screen.Click("inspect-remove");
        Assert.That(Places(), Has.Count.EqualTo(start.Count));
        Stay(before, "taken out", "fuel-tank.1");
        before = Places();
        typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Own fuel truck");
        screen.Frame(3);
        screen.Click("save-bar");
        string saved = Field<string>(units, "_saved");
        Assert.That(saved, Is.Not.Empty, Field<GroundDesignStats>(units, "_stats").Problem);
        GroundForcesSource.Refresh();
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, "tank");
        screen.Frame(3);
        Assert.That(hull.Spec.KeepPlaces, Is.False, "that of the other design");
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, saved);
        screen.Frame(3);
        Assert.That(hull.Spec.KeepPlaces, Is.True);
        Assert.That(Places(), Is.EquivalentTo(before));

        // Unticked nothing jumps, and then they can be arranged anew.
        screen.Click("keep-places");
        Assert.That(Places(), Is.EquivalentTo(before));
        screen.Click("re-auto-place");
        Assert.That((hull.Spec.KeepPlaces, hull.Spec.Places.Count), Is.EqualTo((false, 0)));
        CloseUnitDesigner(screen);
    }

    static void PressDelete(HeadlessClient screen, int frames = 1)
    {
        ImGui.GetIO().AddKeyEvent(ImGuiKey.Delete, true);
        screen.Frame(frames);
        ImGui.GetIO().AddKeyEvent(ImGuiKey.Delete, false);
        screen.Frame(2);
    }

    [Test]
    public void TheDeleteKey_TakesOutThePickedPart_AsTheRemoveButtonDoes()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1360, 1400);
        var units = OpenUnitDesigner(screen, "tank");
        var hull = Field<GroundHullEditor>(units, "_hull");
        List<string> Parts() => Field<List<string>>(units, "_parts");
        int Crew() => Parts().Count(p => p == "crewman");
        int all = Parts().Count;
        // The click gives it the focus.
        screen.Click("tab-Design");
        PressDelete(screen);
        Assert.That(Parts(), Has.Count.EqualTo(all), "nothing is selected");

        // The second of the crew goes, once however long the key is held, and the fourth, put by hand, is the third and stays.
        hull.Pick("crewman.2");
        var fourth = hull.Made!.Parts.Single(p => p.SlotId == "crewman.4").Place;
        hull.Put(fourth);
        screen.Frame(3);
        PressDelete(screen, 60);
        Assert.That((Crew(), hull.Made!.Parts.Count(p => p.Place.Component == "crewman")), Is.EqualTo((3, 3)));
        Assert.That(hull.Spec.Places, Is.EqualTo(new[] { fourth with { Number = 3 } }));

        // Not in a text field, with a list open, or without the focus.
        screen.Click("name-bar");
        Assert.That(ImGui.GetIO().WantTextInput, Is.True);
        PressDelete(screen);
        Assert.That(Crew(), Is.EqualTo(3), "in a text field");
        screen.Click("tab-Parts");
        screen.Click("category");
        PressDelete(screen);
        Assert.That(Crew(), Is.EqualTo(3), "with a list open");
        screen.Click("category-All");
        ImGui.SetWindowFocus(null);
        PressDelete(screen);
        Assert.That(Crew(), Is.EqualTo(3), "without the focus");

        // All of a track, as with the button.
        screen.Click("row-tank-track");
        Assert.That(Parts().Count(p => p == "tank-track"), Is.GreaterThan(1));
        PressDelete(screen);
        Assert.That((Parts().Contains("tank-track"), Crew()), Is.EqualTo((false, 3)));
        CloseUnitDesigner(screen);
    }

    [Test]
    public void TheDeleteKey_TakesOutAPartThatWasClickedInThePicture()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            var units = OpenUnitDesigner(screen, "tank");
            var hull = Field<GroundHullEditor>(units, "_hull");
            viewer.Camera.SetView(90, 60);
            screen.Frame(2);
            var part = viewer.Shown!.Model.Modules.Single(m => m.SlotId == "tank-engine.1");
            var middle = (part.Min + part.Max) * 0.5;
            Assert.That(viewer.Camera.Project(new Vector3((float)middle.X, (float)middle.Y, (float)middle.Z), out var at, out _), Is.True);
            screen.Click(at.X, at.Y);
            screen.Frame(2);
            Assert.That(hull.Picked?.SlotId, Is.EqualTo("tank-engine.1"));

            PressDelete(screen);
            Assert.That(Field<List<string>>(units, "_parts"), Does.Not.Contain("tank-engine"));
            Assert.That(hull.Made!.Parts.Any(p => p.Place.Component == "tank-engine"), Is.False);

            // Not while the mouse holds the picture: it may be dragging the part.
            hull.Pick("crewman.1");
            screen.Frame(2);
            ImGui.GetIO().AddMouseButtonEvent(0, true);
            screen.Frame();
            PressDelete(screen);
            Assert.That(Field<List<string>>(units, "_parts").Count(p => p == "crewman"), Is.EqualTo(4));
            ImGui.GetIO().AddMouseButtonEvent(0, false);
            screen.Frame(2);
            CloseUnitDesigner(screen);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }

    /// <summary>The settings of a part on the unit, with the mouse, and into the design that is saved.</summary>
    [Test]
    public void APart_IsAdjustedInTheInspectTab_AndSavedWithTheDesign()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var units = OpenUnitDesigner(screen, "tank");
        GroundFittedView Engine() => Field<GroundDesignStats>(units, "_stats").Fitted.Single(f => f.Id == "tank-engine");
        screen.Click("row-tank-engine");
        Assert.That(screen.Items.Keys, Does.Not.Contain("fitting-count"), "it is no pair");
        double engine = Engine().MassKg;
        screen.Click("fitting-Casing");
        Assert.That(Engine().MassKg, Is.GreaterThan(engine), "its engine has sliders too");
        screen.Click("row-tank-track");
        GroundFittedView Track() => Field<GroundDesignStats>(units, "_stats").Fitted.Single(f => f.Id == "tank-track");
        Assert.That(Track().Text, Is.EqualTo("6 road wheels a side"));
        double kg = Track().MassKg;

        // On the middle of the sliders.
        screen.Click("fitting-count");
        int count = Field<List<string>>(units, "_parts").Count(p => p == "tank-track");
        Assert.That(count, Is.InRange(7, 8));
        Assert.That(Track().Text, Is.EqualTo($"{count} road wheels a side"));
        Assert.That(Track().MassKg, Is.GreaterThan(kg));
        Assert.That(Field<GroundHullEditor>(units, "_hull").Made!.Parts.Count(p => p.Place.Component == "tank-track"), Is.EqualTo(2), "one on each side");
        screen.Click("fitting-WidthPercent");
        var fittings = Field<Dictionary<string, Dictionary<string, double>>>(units, "_fittings");
        double width = fittings["tank-track"]["WidthPercent"];
        Assert.That((width > 100, width <= 140, width % 5), Is.EqualTo((true, true, 0.0)), $"{width}: a step of the slider, right of the usual");

        screen.Click("copy-design");
        Assert.That(Field<Dictionary<string, Dictionary<string, double>>>(units, "_fittings"), Is.Empty, "afresh");
        units.SetFitting("tank-track", GroundForcesSource.Get(screen.Client).Fittings.Single(f => f.Id == "fitting-track").Properties.Single(p => p.Id == "WidthPercent"), width);
        screen.Frame(3);
        screen.Click("save-bar");
        Assert.That(world.Game.StartingGameData.GroundDesigns[Field<string>(units, "_saved")].Fittings!["tank-track"]["WidthPercent"], Is.EqualTo(width));
        CloseUnitDesigner(screen);
    }

    /// <summary>On the plus at the end of a number: the middle of the whole is in its text.</summary>
    static void ClickStep(HeadlessClient screen, string item)
    {
        var at = screen.ItemEnds[item];
        screen.Click(at.X - 8, at.Y);
        screen.Frame(3);
    }

    [Test]
    public void ASavedDesign_IsCopiedFromTheSidebar_AndStaysAsItIs()
    {
        var world = new World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        using var screen = new HeadlessClient(world.Game, red);
        string own = screen.Client.SubmitCommandAsync(new SaveGroundDesignCommand(red, new GroundDesignSpec("Own heavy tank", "", _heavyTank.ToList(), 0))).Result.CommandId!;
        var saved = world.Game.StartingGameData.GroundDesigns[own].Components.ToList();
        var units = OpenUnitDesigner(screen, "rifle-soldier");
        screen.Click("unit-" + own);
        Assert.That((Field<string>(units, "_from"), Field<string>(units, "_species"), Field<string>(units, "_name")), Is.EqualTo((own, "", "Own heavy tank")));
        Assert.That(Field<List<string>>(units, "_parts"), Is.EquivalentTo(saved));
        screen.Click("less-crewman");
        Assert.That(world.Game.StartingGameData.GroundDesigns[own].Components, Is.EqualTo(saved), "only the copy changes");
        screen.Click("copy-design");
        Assert.That(Field<List<string>>(units, "_parts"), Is.EquivalentTo(saved), "afresh");
        screen.Click("save-bar");
        Assert.That(world.Game.StartingGameData.GroundDesigns[Field<string>(units, "_saved")].Name, Is.EqualTo("Own heavy tank copy"));
        // Nothing was changed since: nothing to save. A change makes it another design.
        screen.Click("less-crewman");
        Assert.That(Field<string>(units, "_saved"), Is.Empty);
        CloseUnitDesigner(screen);
    }

    /// <summary>Opened, changed and saved under its name, again and again; not under the name of a stock one.</summary>
    [Test]
    public void ADesignOfOnesOwn_IsOverwrittenInTheDesigner_AndAStockOneIsNot()
    {
        var world = new World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        using var screen = new HeadlessClient(world.Game, red);
        var data = world.Game.StartingGameData;
        string own = screen.Client.SubmitCommandAsync(new SaveGroundDesignCommand(red, new GroundDesignSpec("Own heavy tank", "", _heavyTank.ToList(), 0))).Result.CommandId!;
        var units = OpenUnitDesigner(screen, "rifle-soldier");
        var name = typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!;
        int Crew(string id) => data.GroundDesigns[id].Components.Count(c => c == "crewman");
        screen.Click("unit-" + own);
        int crew = Crew(own);
        for (int taken = 1; taken <= 2; taken++)
        {
            screen.Click("less-crewman");
            Assert.That(Field<string>(units, "_saved"), Is.Empty);
            screen.Click("save-bar");
            Assert.That((Field<string>(units, "_saved"), Field<string>(units, "_from"), Crew(own)), Is.EqualTo((own, own, crew - taken)));
        }

        // In the field: the new version is on the table, and the old one is off the list.
        GroundArmies.Raise(world.Colony("Red home"), "Tanks", new Dictionary<string, int> { [GroundFormations.Save(world.Game, red, new GroundGroupSpec("", "Tanks", new Dictionary<string, int> { [own] = 1 }), out _)!] = 1 }, ArmyPosture.Defend);
        screen.Click("more-crewman");
        screen.Click("save-bar");
        string next = Field<string>(units, "_saved");
        Assert.That((next.Length > 0, next == own, Field<string>(units, "_from") == next, Crew(own), Crew(next)), Is.EqualTo((true, false, true, crew - 2, crew - 1)));
        GroundForcesSource.Refresh();
        screen.Frame(3);
        Assert.That(screen.Items.Keys, Does.Contain("unit-" + next).And.Not.Contain("unit-" + own));

        int designs = data.GroundDesigns.Count;
        name.SetValue(units, data.GroundDesigns["tank"].Name);
        screen.Click("less-crewman");
        screen.Click("save-bar");
        Assert.That((Field<string>(units, "_saved"), data.GroundDesigns.Count), Is.EqualTo(("", designs)), "the button is off");
        CloseUnitDesigner(screen);
    }

    /// <summary>A design on the table has a weapon that is overwritten meanwhile.</summary>
    [Test]
    public void AWeaponOfOnesOwn_IsOverwrittenInItsDesigner_AndIsAnotherOnTheUnitThatHasIt()
    {
        var world = new World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        using var screen = new HeadlessClient(world.Game, red);
        var data = world.Game.StartingGameData;
        string rifle = screen.Client.SubmitCommandAsync(new SaveGroundKitCommand(red, Longshot(world))).Result.CommandId!;
        string unit = screen.Client.SubmitCommandAsync(new SaveGroundDesignCommand(red, Marksmen(rifle))).Result.CommandId!;
        GroundForcesSource.Refresh();
        var units = OpenUnitDesigner(screen, unit);
        string Carries() => Field<GroundDesignStats>(units, "_stats").Stats.Single(s => s.Name == "Carries").Value;
        string before = Carries();

        var panel = DesignPanel.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, rifle);
        screen.Frame(3);
        var kit = GroundKitDesignWindow.GetInstance();
        Assert.That(kit.SpecForTest.Name, Is.EqualTo("Longshot"));
        kit.Set("CalibreMm", 8);
        screen.Frame(3);
        kit.Save(screen.Client);
        screen.Frame(3);
        Assert.That((Field<string>(kit, "_saveError"), kit.SpecForTest.Template), Is.EqualTo(("", "")), "saved, so the sliders are empty");
        Assert.That(data.GroundComponents[rifle].TemplateValues["CalibreMm"], Is.EqualTo(8));
        // It can be opened again, and is what was saved.
        panel.OpenDesigner(DesignTabs.GroundKit, rifle);
        Assert.That(kit.SpecForTest.Values["CalibreMm"], Is.EqualTo(8));
        panel.OpenDesigner(DesignTabs.GroundUnit, unit);
        screen.Frame(3);
        Assert.That(Carries(), Is.Not.EqualTo(before));
        CloseUnitDesigner(screen);
    }

    /// <summary>In any width everything can be reached, and the save button is always there.</summary>
    [TestCase(700), TestCase(820), TestCase(1000), TestCase(1360)]
    public void InANarrowWindow_ThePanelsBecomeTabs(int width)
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, width);
        OpenUnitDesigner(screen, "tank");
        var tabs = new[] { "tab-Parts", "tab-Inspect", "tab-Design", "tab-Stats", "tab-Test Fire", "tab-Check" };
        TestContext.Out.WriteLine($"{width}: {string.Join(", ", screen.Items.Keys.Where(k => k.StartsWith("tab-")))}");
        Assert.That(screen.Items.Keys, Does.Contain("save-bar").And.Contain("tab-Parts"));
        if (width >= 1000)
            Assert.That(screen.Items.Keys, Is.SupersetOf(tabs));
        CloseUnitDesigner(screen);
    }
}

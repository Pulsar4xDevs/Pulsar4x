using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, HeadlessClient.Any)!.GetValue(of)!;

    /// <summary>A rifle of one's own from its template to a unit with it, through the windows and tiles of the Design screen.</summary>
    [Test]
    public void TheDesignScreen_MakesGroundKit_AndAUnitWithIt()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        FunctionBar.GetInstance().SetActive();
        GroundForcesView Forces()
        {
            GroundForcesSource.Refresh();
            return GroundForcesSource.Get(screen.Client);
        }
        var panel = DesignPanel.GetInstance();
        var kit = GroundKitDesignWindow.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, null);
        screen.Frame(3);
        Assert.That(panel.DesignerShown, Is.True);
        Assert.That(kit.StatsForTest, Is.Null, "nothing on the sliders yet");

        foreach (var template in Forces().KitTemplates)
        {
            kit.SelectTemplate(template.Id);
            screen.Frame(3);
            Assert.That(kit.StatsForTest!.Problem, Is.Empty, template.Id);
            Assert.That(kit.StatsForTest.Stats, Is.Not.Empty, template.Id);
        }

        // Something of the game data, and back to the sliders.
        kit.Open("tank-hull");
        Assert.That(kit.InspectedForTest, Is.EqualTo("tank-hull"));
        screen.Frame(3);
        kit.SelectTemplate("chemical-slugthrower");
        Assert.That(kit.InspectedForTest, Is.Empty);
        kit.Set("CalibreMm", 6.5);
        screen.Frame(3);
        Assert.That(kit.StatsForTest!.ForSoldiers, Is.True);
        kit.Open(null);
        Assert.That(kit.SpecForTest.Values["CalibreMm"], Is.EqualTo(6.5), "its tab leaves it as it was");

        // A name that is taken: refused, and nothing is lost.
        kit.Rename(Forces().Components.First(c => c.Kind == GroundPartKind.Gun).Name);
        kit.Save(screen.Client);
        screen.Frame(3);
        Assert.That(Field<string>(kit, "_saveError"), Does.Contain("already"));
        Assert.That(kit.SpecForTest.Values["CalibreMm"], Is.EqualTo(6.5));
        kit.Rename("Long rifle");
        kit.Save(screen.Client);
        screen.Frame(3);
        Assert.That(kit.SpecForTest.Template, Is.Empty, "saved, so the sliders are empty");
        var rifle = Forces().Components.Single(c => c.Name == "Long rifle");
        Assert.That((rifle.Yours, rifle.ForSoldiers, rifle.TemplateValues["CalibreMm"]), Is.EqualTo((true, true, 6.5)));

        // Open: it is on the sliders, and changes stay when it is opened again.
        panel.OpenDesigner(DesignTabs.GroundKit, rifle.Id);
        screen.Frame(3);
        Assert.That(kit.SpecForTest.Values["CalibreMm"], Is.EqualTo(6.5));
        kit.Set("CalibreMm", 8);
        panel.OpenDesigner(DesignTabs.GroundKit, rifle.Id);
        Assert.That(kit.SpecForTest.Values["CalibreMm"], Is.EqualTo(8));

        // A unit with it, saved by a click on the button.
        panel.OpenDesigner(DesignTabs.GroundUnit, "rifle-soldier");
        var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        var parts = Field<List<string>>(units, "_parts");
        parts.RemoveAll(p => Forces().Components.First(c => c.Id == p).Kind == GroundPartKind.Gun);
        parts.Insert(0, rifle.Id);
        typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Marksman");
        screen.Frame(3);
        Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Is.Empty);
        for (float y = 800; y < 850 && Field<string>(units, "_saved").Length == 0; y += 10)
            screen.Click(800, y);
        var marksman = Forces().Designs.Single(d => d.Yours);
        Assert.That((marksman.Name, marksman.Components.Contains(rifle.Id)), Is.EqualTo(("Marksman", true)));

        // Every kind of tile, in the narrowest panel and the widest.
        panel.CloseDesigner();
        var panelWidth = typeof(DockLayout).GetField("_panelWidth", BindingFlags.Static | BindingFlags.NonPublic)!;
        object widthBefore = panelWidth.GetValue(null)!;
        foreach (float width in new[] { 420f, 1200f })
        {
            panelWidth.SetValue(null, width);
            for (int i = 0; i < 7; i++)
            {
                panel.SetKindForTest(i);
                screen.Frame(3);
            }
        }

        // And from the tile into the designer: its own is the first one there.
        string Clicked(int kindOfDesign)
        {
            panel.CloseDesigner();
            panel.SetKindForTest(kindOfDesign);
            screen.Frame(3);
            for (float y = 180; y < 420 && !panel.DesignerShown; y += 20)
                screen.Click(300, y);
            return Field<string>(panel, "_designerKey");
        }
        Assert.That(Clicked(3), Is.EqualTo(DesignTabs.GroundUnit));
        Assert.That(Field<string>(units, "_from"), Is.EqualTo(marksman.Id));
        Assert.That(Clicked(4), Is.EqualTo(DesignTabs.GroundKit));
        panelWidth.SetValue(null, widthBefore);

        // On into a group, in the Ground Forces panel, whose own button leads back here.
        GroundForcesWindow.GetInstance().OpenGroupOf(marksman.Id);
        screen.Frame(3);
        Assert.That(GroundForcesWindow.GetInstance().DesignerShown, Is.True);
        Assert.That(panel.GetActive(), Is.False, "one panel at a time");
        panel.OpenDesigner(DesignTabs.GroundUnit, null);
        screen.Frame(3);
        Assert.That((panel.DesignerShown, GroundForcesWindow.GetInstance().GetActive()), Is.EqualTo((true, false)));
        panel.SetActive(false);
        screen.Frame();
    }

    /// <summary>An engine of one's own from its template to a tank with it, through the same windows.</summary>
    [Test]
    public void TheDesignScreen_MakesAnEngine_AndAVehicleWithIt()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        FunctionBar.GetInstance().SetActive();
        GroundForcesView Forces()
        {
            GroundForcesSource.Refresh();
            return GroundForcesSource.Get(screen.Client);
        }
        var panel = DesignPanel.GetInstance();
        var kit = GroundKitDesignWindow.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, null);
        kit.SelectTemplate("electric-drive");
        kit.Set("PowerKw", 400);
        screen.Frame(3);
        Assert.That(kit.StatsForTest!.Stats.Count(s => s.Section == "Chassis"), Is.EqualTo(10));
        kit.Rename("Quiet drive");
        kit.Save(screen.Client);
        screen.Frame(3);
        var engine = Forces().Components.Single(c => c.Name == "Quiet drive");
        Assert.That((engine.Yours, engine.Kind, engine.ForSoldiers), Is.EqualTo((true, GroundPartKind.Engine, false)));
        panel.OpenDesigner(DesignTabs.GroundKit, engine.Id);
        screen.Frame(3);
        Assert.That((kit.SpecForTest.Template, kit.SpecForTest.Values["PowerKw"]), Is.EqualTo(("electric-drive", 400.0)));

        panel.OpenDesigner(DesignTabs.GroundUnit, "tank");
        var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        var parts = Field<List<string>>(units, "_parts");
        parts[parts.IndexOf("tank-engine")] = engine.Id;
        typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Quiet tank");
        screen.Frame(3);
        var stats = Field<GroundDesignStats>(units, "_stats");
        Assert.That(stats.Problem, Is.Empty);
        Assert.That(stats.Stats.Single(s => s.Name == "Fuel").Value, Does.StartWith("150 kg, "));

        // Its tile, in the list of ground kit.
        panel.CloseDesigner();
        panel.SetKindForTest(4);
        screen.Frame(3);
        panel.SetActive(false);
        screen.Frame();
    }

    /// <summary>The ammunition sliders of the Ground Unit Designer, from a stock tank to a saved one with another load, and to another gun.</summary>
    [Test]
    public void TheUnitDesigner_ShowsTheAmmunitionOfADesign_AndSavesWhatIsSet()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        FunctionBar.GetInstance().SetActive();
        GroundForcesSource.Refresh();
        var panel = DesignPanel.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundUnit, "tank");
        screen.Frame(3);
        var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        var parts = Field<List<string>>(units, "_parts");
        GroundDesignStats Stats() => Field<GroundDesignStats>(units, "_stats");
        int[] Counts() => new[] { "sabot", "he", "frag" }.Select(k => Stats().Ammo[0].Packs.Single(p => p.Id == "shell-rack-75mm-" + k).Count).ToArray();
        var tank = world.Game.StartingGameData.GroundDesigns["tank"].Components;
        Assert.That(parts, Is.EquivalentTo(tank), "with the ammunition it has, once");
        Assert.That(Counts(), Is.EqualTo(new[] { 2, 1, 1 }));

        // One slider leaves the other kinds and the machine gun as they are.
        units.SetAmmo(Stats().Ammo[0], "shell-rack-75mm-he", 4);
        units.SetAmmo(Stats().Ammo[1], "machine-gun-belts", 2);
        screen.Frame(3);
        Assert.That((Counts(), Stats().Ammo[1].Rounds, Stats().Problem), Is.EqualTo((new[] { 2, 4, 1 }, 2400, "")));
        typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Loaded tank");
        for (float y = 800; y < 850 && Field<string>(units, "_saved").Length == 0; y += 10)
            screen.Click(800, y);
        Assert.That(world.Game.StartingGameData.GroundDesigns.Values.Single(d => d.Name == "Loaded tank").Components,
            Is.EquivalentTo(tank.Concat(Enumerable.Repeat("shell-rack-75mm-he", 3)).Append("machine-gun-belts")));

        // None is none, until another gun takes its place: that comes with its own standard load, and the old one's ammunition goes.
        foreach (string kind in new[] { "sabot", "he", "frag" })
        {
            units.SetAmmo(Stats().Ammo[0], "shell-rack-75mm-" + kind, 0);
            screen.Frame(3);
        }
        Assert.That((Counts(), Stats().Problem), Is.EqualTo((new[] { 0, 0, 0 }, "The 75 mm tank gun has no ammunition. Load some, or take the gun off.")));
        parts[parts.IndexOf("tank-gun-75mm")] = "autocannon-30mm";
        screen.Frame(3);
        Assert.That((Stats().Ammo[0].GunId, Stats().Ammo[0].Rounds, Stats().Ammo[1].Rounds, Stats().Problem), Is.EqualTo(("autocannon-30mm", 300, 2400, "")));
        panel.SetActive(false);
        screen.Frame();
    }

    /// <summary>With the mouse: a saved design in the sidebar puts a copy on the table, and the design stays as it is. A kind above the list puts the first of that kind there.</summary>
    [Test]
    public void TheUnitDesigner_ListsTheSavedDesigns_AndAClickStartsFromACopy()
    {
        var world = new World(_start);
        int red = world.Colony("Red home").FactionOwnerID;
        using var screen = new HeadlessClient(world.Game, red);
        FunctionBar.GetInstance().SetActive();
        string own = screen.Client.SubmitCommandAsync(new SaveGroundDesignCommand(red, new GroundDesignSpec("Own heavy tank", "", _heavyTank.ToList(), 0))).Result.CommandId!;
        GroundForcesSource.Refresh();
        var saved = world.Game.StartingGameData.GroundDesigns[own].Components.ToList();
        var panel = DesignPanel.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundUnit, "rifle-soldier");
        screen.Frame(3);
        var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
        Assert.That(Field<string>(units, "_species"), Is.Not.Empty);

        // One's own come first in the list, under its filter.
        for (float y = 440; y < 480 && Field<string>(units, "_from") != own; y += 8)
            screen.Click(270, y);
        Assert.That((Field<string>(units, "_from"), Field<string>(units, "_species")), Is.EqualTo((own, "")));
        Assert.That(Field<List<string>>(units, "_parts"), Is.EquivalentTo(saved));
        Field<List<string>>(units, "_parts").RemoveAt(0);
        screen.Frame(3);
        Assert.That(world.Game.StartingGameData.GroundDesigns[own].Components, Is.EqualTo(saved), "only the copy changes");

        // "Soldier" is the first of the kinds.
        for (float y = 120; y < 140 && Field<string>(units, "_species").Length == 0; y += 6)
            screen.Click(270, y);
        Assert.That(Field<string>(units, "_species"), Is.Not.Empty);
        Assert.That(Field<string>(units, "_from"), Is.Not.EqualTo(own));
        panel.SetActive(false);
        screen.Frame();
    }

    /// <summary>A stock gun on the sliders beside its own figures, and a gun of one's own made from it.</summary>
    [Test]
    public void AStockDesign_OpensOnTheSliders_AndSavingMakesOnesOwn()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        FunctionBar.GetInstance().SetActive();
        GroundForcesView Forces()
        {
            GroundForcesSource.Refresh();
            return GroundForcesSource.Get(screen.Client);
        }
        var panel = DesignPanel.GetInstance();
        var kit = GroundKitDesignWindow.GetInstance();
        var before = Forces().Components.Where(c => c.Stock).ToList();
        Assert.That(before.Count, Is.EqualTo(12));
        foreach (var stock in before)
        {
            panel.OpenDesigner(DesignTabs.GroundKit, stock.Id);
            screen.Frame(3);
            Assert.That((kit.InspectedForTest, kit.ComparedForTest, kit.SpecForTest.Template), Is.EqualTo(("", stock.Id, stock.Template)));
            Assert.That(kit.SpecForTest.Values, Is.EquivalentTo(stock.TemplateValues));
            Assert.That(kit.StatsForTest!.Problem, Is.Empty, stock.Id);
        }

        panel.OpenDesigner(DesignTabs.GroundKit, "rifle");
        kit.Set("BarrelCalibres", 70);
        kit.Rename("Rifle");
        kit.Save(screen.Client);
        screen.Frame(3);
        Assert.That(Field<string>(kit, "_saveError"), Does.Contain("already"), "a stock design is not overwritten");
        kit.Rename("Short rifle");
        kit.Save(screen.Client);
        screen.Frame(3);
        var own = Forces().Components.Single(c => c.Yours && c.Template.Length > 0);
        Assert.That((own.Name, own.Id != "rifle", own.TemplateValues["BarrelCalibres"]), Is.EqualTo(("Short rifle", true, 70.0)));
        var rifle = Forces().Components.Single(c => c.Id == "rifle");
        Assert.That((rifle.Stock, rifle.MassKg, rifle.TemplateValues["BarrelCalibres"]), Is.EqualTo((true, 3.6, 92.0)));
        Assert.That(Forces().Components.Count(c => c.Stock), Is.EqualTo(12));

        // The tiles, one's own and the stock ones.
        panel.CloseDesigner();
        panel.SetKindForTest(4);
        screen.Frame(3);
        panel.SetActive(false);
        screen.Frame();
    }

    /// <summary>A tab without a designer would show the list of designs.</summary>
    [Test]
    public void EveryTabOfTheDesignScreen_HasItsDesigner()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = (GroundUnitDesigner.Picture, GroundBattleWindow.OpenHit3D, ShipLogDisplay.OpenHitReplay);
        try
        {
            var tools = UpdateWindowState._uiState.DevTools;
            tools.Clear();
            DevToolWindows.Register(UpdateWindowState._uiState);
            foreach (int tab in Enumerable.Range(1, DesignTabs.Labels.Length - 1))
            {
                var tool = tools.Single(t => t.Key == DesignTabs.KeyAt(tab));
                Assert.That((tool.OpenDesign != null, tool.DrawDesigner != null), Is.EqualTo((true, true)), DesignTabs.Labels[tab]);
            }
        }
        finally
        {
            (GroundUnitDesigner.Picture, GroundBattleWindow.OpenHit3D, ShipLogDisplay.OpenHitReplay) = before;
        }
    }
}

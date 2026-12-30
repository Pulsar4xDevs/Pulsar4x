using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Input;
using Pulsar4X.Ships;
using Pulsar4X.Tests.GroundCombat;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>The Launch window (<see cref="LaunchPanel"/>), and the function bar that opens it.</summary>
[TestFixture]
public class LaunchPanelTests
{
    internal static (Game Game, Entity Faction, Entity Colony) Start()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        var (game, faction) = (result!.Value.game, result.Value.faction);
        game.Settings.EnforceSingleThread = true;
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == faction.Id && c.HasDataBlob<LaunchComplexDB>());
        return (game, faction, colony);
    }

    /// <summary>Two hulls in the first yard: one that fits a pad and one no pad lifts.</summary>
    static void FinishHulls(Entity colony)
    {
        Assert.That(colony.TryGetDataBlob<IndustryAbilityDB>(out var industry), Is.True);
        var yard = industry!.ProductionLines.Values.First(l => l.IndustryTypeRates.ContainsKey("ship-assembly"));
        yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = "default-ship-design-freighter", Name = "Light Hull", Mass = 1_000 });
        yard.Hulls.Add(new IndustryAbilityDB.YardHull { DesignId = "none", Name = "Heavy Hull", Mass = 900_000_000 });
    }

    [Test]
    public void TheBar_KeepsEachGroupTogether_AndEveryFunctionHasAKey()
    {
        var functions = FunctionBar.Functions().Select(f => f.Function).ToList();
        Assert.That(functions, Is.EquivalentTo(Enum.GetValues<FunctionBar.Function>()));
        Assert.That(FunctionBar.Keys, Has.Length.EqualTo(functions.Count).And.Unique);

        var groups = FunctionBar.Groups().ToList();
        int runs = 1 + groups.Zip(groups.Skip(1)).Count(pair => pair.First != pair.Second);
        Assert.That(runs, Is.EqualTo(groups.Distinct().Count()), "no group is split in two");
    }

    [Test]
    public void Launches_IsPadsOrAGroundYardOrAWaitingHull()
    {
        var bare = new IndustryView(Array.Empty<ProductionLineView>());
        var hull = new ProductionLineView("yard", "Yard", 0) { Hulls = new[] { new YardHullView("d", "Design", "Hull", 1000, "") } };
        Assert.Multiple(() =>
        {
            Assert.That(LaunchPanel.Launches(null), Is.False);
            Assert.That(LaunchPanel.Launches(bare), Is.False);
            Assert.That(LaunchPanel.Launches(bare with { Pads = new[] { new LaunchPadStateView(1000, true) } }), Is.True);
            Assert.That(LaunchPanel.Launches(bare with { LaunchLimit = new LaunchLimitView(true) { HasGroundYard = true } }), Is.True, "its hulls need a pad");
            Assert.That(LaunchPanel.Launches(bare with { LaunchLimit = new LaunchLimitView(false) { OrbitalSlip_kg = 1000 } }), Is.False, "a yard in orbit needs none");
            Assert.That(LaunchPanel.Launches(new IndustryView(new[] { hull })), Is.True);
        });
    }

    [Test]
    public void APad_ShowsItsDate_OrAvailable_OrWhyItsShipIsHeld()
    {
        var at = new DateTime(2050, 1, 2, 4, 0, 0);
        Assert.Multiple(() =>
        {
            Assert.That(LaunchPanel.NextLaunch(new LaunchPadStateView(1000, true)).Text, Is.EqualTo("Available"));
            Assert.That(LaunchPanel.NextLaunch(new LaunchPadStateView(1000, true) { NextLaunch = at, NextShipName = "Hermes" }).Text, Is.EqualTo(DateDisplay.FormatDate(at)));
            Assert.That(LaunchPanel.NextLaunch(new LaunchPadStateView(1000, false) { ShipName = "Hermes", Reason = "Not enough RP-1" }).Text, Is.EqualTo("Not enough RP-1"));
            Assert.That(LaunchPanel.NextLaunch(new LaunchPadStateView(0, true) { ReachesOrbit = false }).Text, Is.EqualTo("Cannot reach low orbit"));
        });
    }

    [Test]
    public void TheFuelTip_SaysWhatTheStoreLifts_OrWhichFuelIsOut()
    {
        var rp1 = new SpaceportFuelOption("rp-1", "RP-1", 3510, 10) { Available_kg = 50_000 };
        var hydrolox = new SpaceportFuelOption("hydrolox", "Hydrolox", 4462, 5) { Available_kg = 10_000 };
        Assert.Multiple(() =>
        {
            Assert.That(LaunchPanel.FuelAdvice(new[] { rp1, hydrolox }, true), Does.Contain("about 7 t of ships"));
            Assert.That(LaunchPanel.FuelAdvice(new[] { rp1, hydrolox with { Available_kg = 0 } }, true), Does.StartWith("Pads set to Hydrolox cannot launch"));
        });
    }

    [Test]
    public void EachKey_OpensItsFunction_AndLaunchTakesProductionsPlace()
    {
        var (game, faction, colony) = Start();
        FinishHulls(colony);
        using var screen = new HeadlessClient(game, faction.Id);
        FunctionBar.GetInstance().SetActive();
        screen.Frame(2);

        Press(SDL.Keycode.Alpha1);
        screen.Frame(3);
        Assert.That(ProductionPanel.GetInstance().GetActive(), Is.True);
        Press(SDL.Keycode.Alpha8);
        screen.Frame(3);
        Assert.That((LaunchPanel.GetInstance().GetActive(), ProductionPanel.GetInstance().GetActive()), Is.EqualTo((true, false)));
        Press(SDL.Keycode.LeftBracket);
        screen.Frame(3);
        Assert.That((DesignPanel.GetInstance().GetActive(), LaunchPanel.GetInstance().GetActive()), Is.EqualTo((true, false)), "the last key is the last button");
        DesignPanel.GetInstance().SetActive(false);
        screen.Frame(2);
    }

    static void Press(SDL.Keycode key)
    {
        var e = new SDL.Event { Type = (uint)SDL.EventType.KeyUp };
        e.Key.Key = key;
        new SystemMapHotKeys().HandleEvent(e);
    }

    /// <summary>Pictures for looking at, in the folder in PULSAR_SHOTS or the one for temporary files. It checks nothing.</summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? Path.GetTempPath();
        var (game, faction, colony) = Start();
        using var screen = new HeadlessClient(game, faction.Id, height: 1300);
        FunctionBar.GetInstance().SetActive();
        LaunchPanel.GetInstance().Open(colony.Id);
        screen.Frame(20);
        screen.Save(Path.Combine(folder, "launch-1.png"));
        // The pointer on "Largest ship from here", then on the second pad's fuel.
        ImGuiNET.ImGui.GetIO().AddMousePosEvent(300, 280);
        screen.Frame(30);
        screen.Save(Path.Combine(folder, "launch-4-largest.png"));
        screen.Click(610, 506);
        screen.Frame(5);
        screen.Save(Path.Combine(folder, "launch-5-fuel.png"));
        screen.Click(580, 580);
        screen.Client.Update();
        ImGuiNET.ImGui.GetIO().AddMousePosEvent(600, 280);
        screen.Frame(30);
        screen.Save(Path.Combine(folder, "launch-6-picked.png"));
        ImGuiNET.ImGui.GetIO().AddMousePosEvent(1200, 900);
        Assert.That(colony.TryGetDataBlob<LaunchComplexDB>(out var launch), Is.True);
        TestContext.Out.WriteLine("Pads burn " + string.Join(", ", launch!.Pads.Values.Select(p => p.LaunchFuel)));
        FinishHulls(colony);
        game.TimePulse.TimeStep();
        screen.Client.Update();
        screen.Frame(5);
        screen.Save(Path.Combine(folder, "launch-2-hulls.png"));
        DockLayout.Wide = true;
        screen.Frame(5);
        screen.Save(Path.Combine(folder, "launch-3-wide.png"));
        DockLayout.Wide = false;
        ProductionPanel.GetInstance().Open(colony.Id, colony.Manager!.ManagerID);
        screen.Frame(5);
        screen.Save(Path.Combine(folder, "production-1.png"));
        typeof(ProductionPanel).GetField("_page", HeadlessClient.Any)!.SetValue(ProductionPanel.GetInstance(),
            Enum.Parse(typeof(ProductionPanel).GetNestedType("Page", HeadlessClient.Any)!, "Facilities"));
        screen.Frame(5);
        screen.Save(Path.Combine(folder, "production-2-facilities.png"));
        ProductionPanel.GetInstance().SetActive(false);
    }
}

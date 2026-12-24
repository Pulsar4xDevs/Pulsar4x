using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job solar-mounts-layout-1219, auto-layout placement rules: by the style's default the fuel tanks go at the aft end of the
/// internal spine, right in front of the engines; the solar panels go to the middle of the fuel tanks along the ship, on the spine
/// (the default) or on the sides; with no fuel tank, to the middle of the hull. Ship designer 1224: these are only defaults, for a
/// list whose order is not known, a stock design and a part newly added; a list with an order is followed.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FuelAftSolarMidTankTests
{
    static LayoutSlotInput Slot(string id, string design, double volume, CoreCategory category, int row)
        => LayoutTestData.Slot(id, design, volume, category) with { ListOrder = row };

    /// <summary>A freighter with a fuel tank, bridge, crew, cargo, reactor, two engines and a solar pair, its list's order not known: the style orders it.</summary>
    static List<LayoutSlotInput> Freighter() => TankListedFirst().Select(s => s with { ListOrder = 0 }).ToList();

    /// <summary>The same with the fuel tank listed first, before the bridge, crew, cargo and reactor; two engines and a solar pair last.</summary>
    static List<LayoutSlotInput> TankListedFirst() => new()
    {
        Slot("s1", "fuel", 150, CoreCategory.Fuel, 0),
        Slot("s2", "bridge", 40, CoreCategory.Bridge, 1),
        Slot("s3", "crew", 80, CoreCategory.Crew, 2),
        Slot("s4", "cargo", 100, CoreCategory.Cargo, 3),
        Slot("s5", "reactor", 120, CoreCategory.Reactor, 4),
        Slot("s6", "engine", 60, CoreCategory.Engines, 5),
        Slot("s7", "engine", 60, CoreCategory.Engines, 5),
        Slot("s8", "solar", 10, CoreCategory.Solar, 6) with { AspectHint = 0.25 },
        Slot("s9", "solar", 10, CoreCategory.Solar, 6) with { AspectHint = 0.25 },
    };

    static ResolvedLayoutStyle Default => ResolvedLayoutStyle.Defaults;

    /// <summary>The fuel tanks' span along the ship, and its middle.</summary>
    static (double Min, double Max, double Mid) FuelSpan(ShipLayout layout, IEnumerable<LayoutSlotInput> inputs)
    {
        var fuel = inputs.Where(i => i.Category == CoreCategory.Fuel).Select(i => layout.Find(i.SlotId)!).ToList();
        double min = fuel.Min(f => f.RectM.MinX), max = fuel.Max(f => f.RectM.MaxX);
        return (min, max, (min + max) / 2);
    }

    /// <summary>Every fuel tank is aft of every other internal part (engines aside): nothing internal stands between them and the engines.</summary>
    static void AssertFuelAftOfTheRest(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, string label)
    {
        var fuel = inputs.Where(i => i.Category == CoreCategory.Fuel).Select(i => layout.Find(i.SlotId)!).ToList();
        Assert.That(fuel, Is.Not.Empty, label);
        var rest = inputs.Where(i => LayoutRules.ClassifyKind(i) == LayoutMountKind.Internal && i.Category is not (CoreCategory.Fuel or CoreCategory.Engines))
            .Select(i => layout.Find(i.SlotId)!).ToList();
        foreach (var other in rest)
            foreach (var tank in fuel)
                Assert.That(other.RectM.MinX, Is.GreaterThanOrEqualTo(tank.RectM.MaxX - 1e-6), $"{label}: {other.SlotId} is fore of fuel tank {tank.SlotId}");
        var engines = inputs.Where(i => i.Category == CoreCategory.Engines).Select(i => layout.Find(i.SlotId)!).ToList();
        foreach (var engine in engines)
            foreach (var tank in fuel)
                Assert.That(engine.RectM.Centre.X, Is.LessThan(tank.RectM.Centre.X), $"{label}: engine {engine.SlotId} is aft of fuel tank {tank.SlotId}");
    }

    [Test]
    public void FuelTank_GoesAftByDefault_AndToTheBowWhenListedFirst()
    {
        var byStyle = Freighter();
        AssertFuelAftOfTheRest(new AutoLayoutSolver().Solve(byStyle, LayoutTestData.Hull, Default), byStyle, "no list order");
        var inputs = TankListedFirst();
        var layout = new AutoLayoutSolver().Solve(inputs, LayoutTestData.Hull, Default);
        var order = new[] { "s1", "s2", "s3", "s4", "s5", "s6" }.Select(id => layout.Find(id)!.RectM.Centre.X).ToList();
        Assert.That(order, Is.Ordered.Descending, "fuel, bridge, crew, cargo, reactor, engines fore to aft as listed");
        Assert.That(new LayoutValidator().Validate(layout, inputs, Default).Errors, Is.Empty);
    }

    [Test]
    public void SolarPanels_StandOnTheSpine_MidWayAlongTheFuelTanks()
    {
        var inputs = Freighter();
        var layout = new AutoLayoutSolver().Solve(inputs, LayoutTestData.Hull, Default);
        var (_, _, mid) = FuelSpan(layout, inputs);
        var panels = new[] { layout.Find("s8")!, layout.Find("s9")! };
        Assert.That(panels.Select(p => p.Spine), Is.EquivalentTo(new[] { SpineMount.Dorsal, SpineMount.Ventral }));
        foreach (var p in panels)
        {
            Assert.That(p.RectM.Centre.X, Is.EqualTo(mid).Within(1e-6), $"{p.SlotId} mid-way along the fuel tank");
            Assert.That(p.RectM.Centre.Y, Is.EqualTo(0).Within(1e-9));
        }
        Assert.That(new LayoutValidator().Validate(layout, inputs, Default).Errors, Is.Empty);
    }

    [Test]
    public void SideMountedSolarPanels_GoMidWayAlongTheFuelTanks_Too()
    {
        var inputs = Freighter().Select(i => i.Category == CoreCategory.Solar ? i with { SideMount = true } : i).ToList();
        var layout = new AutoLayoutSolver().Solve(inputs, LayoutTestData.Hull, Default);
        var (_, _, mid) = FuelSpan(layout, inputs);
        var port = layout.Find("s8")!;
        var starboard = layout.Find("s9")!;
        Assert.That(port.OnSpine || starboard.OnSpine, Is.False);
        Assert.That(port.RectM.Centre.Y, Is.EqualTo(-starboard.RectM.Centre.Y).Within(1e-6), "a mirrored pair");
        Assert.That(Math.Abs(port.RectM.Centre.Y), Is.GreaterThan(0));
        Assert.That(port.RectM.Centre.X, Is.EqualTo(mid).Within(1e-6), "mid-way along the fuel tank, not at the nose");
        Assert.That(new LayoutValidator().Validate(layout, inputs, Default).Errors, Is.Empty);
    }

    [Test]
    public void WithNoFuelTank_SolarPanelsGoToTheMiddleOfTheHull()
    {
        var inputs = Freighter().Where(i => i.Category != CoreCategory.Fuel).ToList();
        var layout = new AutoLayoutSolver().Solve(inputs, LayoutTestData.Hull, Default);
        double middle = layout.ArmorOutlineM.Bounds.Centre.X;
        foreach (var id in new[] { "s8", "s9" })
        {
            var p = layout.Find(id)!;
            Assert.That(p.OnSpine, Is.True);
            Assert.That(p.RectM.Centre.X, Is.EqualTo(middle).Within(SpineMounts.StepM), $"{id} amidships");
        }

        var side = new AutoLayoutSolver().Solve(inputs.Select(i => i.Category == CoreCategory.Solar ? i with { SideMount = true } : i).ToList(), LayoutTestData.Hull, Default);
        Assert.That(side.Find("s8")!.RectM.Centre.X, Is.EqualTo(side.ArmorOutlineM.Bounds.Centre.X).Within(0.5), "a side pair amidships too");
    }

    [Test]
    public void TwoPairs_StandOneAfterTheOtherAlongTheSpine_CentredOnTheTank()
    {
        // Two pairs of different panels (the Sensor Sat's full and half panels): a row of two along the spine, centred mid-tank.
        var inputs = Freighter().Concat(new[]
        {
            Slot("s10", "solar-big", 20, CoreCategory.Solar, 0) with { AspectHint = 0.25 },
            Slot("s11", "solar-big", 20, CoreCategory.Solar, 0) with { AspectHint = 0.25 },
        }).ToList();
        var layout = new AutoLayoutSolver().Solve(inputs, LayoutTestData.Hull, Default);
        var (_, _, mid) = FuelSpan(layout, inputs);
        var small = layout.Find("s8")!;
        var big = layout.Find("s10")!;
        Assert.That((Math.Min(small.RectM.MinX, big.RectM.MinX) + Math.Max(small.RectM.MaxX, big.RectM.MaxX)) / 2, Is.EqualTo(mid).Within(1e-6), "the row centred mid-tank");
        Assert.That(small.RectM.Expanded(LayoutSettings.Default.MountSpacingM / 2 - 1e-9).OverlapArea(big.RectM), Is.LessThanOrEqualTo(1e-6), "the pairs one after the other along the spine");
        Assert.That(big.RectM.Centre.X, Is.GreaterThan(small.RectM.Centre.X), "in slot order fore to aft");
        Assert.That(new LayoutValidator().Validate(layout, inputs, Default).Errors, Is.Empty);
    }

    // ---- The starter ships, and one laid out again after the player moves the tank to the top of the list ----

    readonly Dictionary<string, Game> _games = new();

    (ShipDesign Design, ModDataStore Data) Starter(string scenario, string name)
    {
        var game = GameOf(scenario);
        if (!game.Factions[game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = info.ShipDesigns.Values.Single(d => d.Name == name).Clone(info);
        design.Recalculate(info);
        design.GetOrCreateLayout(game.StartingGameData);
        return (design, game.StartingGameData);
    }

    Game GameOf(string scenario)
    {
        if (!_games.TryGetValue(scenario, out var game))
        {
            game = GameSetup.NewFromScenario("Data", scenario, 503).Game;
            game.Settings.EnforceSingleThread = true;
            _games[scenario] = game;
        }
        return game;
    }

    [TestCase("Pulsar4x.Scenario.EarlyTech", "Newton Tug")]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Starship")]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship")]
    public void StarterShip_HasItsFuelAft_AndItsPanelsMidTank(string scenario, string name)
    {
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, name);
        var inputs = ShipDesignLayout.SlotInputs(design, data);
        AssertFuelAftOfTheRest(design.Layout!, inputs, name);
        // Ship designer 1224: beside the tanks, no further fore than the aft-most tank's middle where the list has the panels after them.
        var (aft, fore, _) = FuelSpan(design.Layout!, inputs);
        foreach (var p in inputs.Where(i => i.Category == CoreCategory.Solar).Select(i => design.Layout!.Find(i.SlotId)!))
            Assert.That(p.RectM.Centre.X, Is.InRange(aft, fore), $"{name}: {p.SlotId} over the fuel tanks");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));

        // The player moves the tank to the top of the parts list: the list is followed.
        int tank = design.Components.FindIndex(c => ShipDesignLayout.CategoryOf(c.design) == CoreCategory.Fuel);
        var row = design.Components[tank];
        design.Components.RemoveAt(tank);
        design.Components.Insert(0, row);
        design.RelayoutInListOrder(data);
        inputs = ShipDesignLayout.SlotInputs(design, data);
        double foremost = inputs.Where(i => LayoutRules.ClassifyKind(i) == LayoutMountKind.Internal).Max(i => design.Layout!.Find(i.SlotId)!.RectM.Centre.X);
        Assert.That(design.Layout!.Slots.Where(s => s.ComponentDesignId == row.design.UniqueID).Select(s => s.RectM.Centre.X), Has.Some.EqualTo(foremost), $"{name}: the tank listed first stands at the bow");
        // Picking a style again suggests its order: the tank goes back aft.
        design.SetLayoutStyle(design.LayoutStyleId, data);
        AssertFuelAftOfTheRest(design.Layout!, ShipDesignLayout.SlotInputs(design, data), name + " (style picked)");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
    }

    [Test]
    public void SensorSat_WithNoFuelTank_StandsItsTwoPairsAmidships()
    {
        const string scenario = "Pulsar4x.Scenario.WarpTechStart";
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, "Sensor Sat");
        var layout = design.Layout!;
        var panels = ShipDesignLayout.SlotInputs(design, data).Where(i => i.Category == CoreCategory.Solar).Select(i => layout.Find(i.SlotId)!).ToList();
        Assert.That(panels, Has.Count.EqualTo(4));
        Assert.That(panels.All(p => p.OnSpine), Is.True);
        // Two dorsal/ventral pairs, one per design, one after the other along the spine, the row centred on the hull's middle. The
        // hull is shorter than the row: the panels' ends overhang it, but each one's root stands over it.
        var stations = panels.GroupBy(p => p.ComponentDesignId).Select(g => g.Select(p => p.RectM.Centre.X).Distinct().Single()).ToList();
        Assert.That(stations, Has.Count.EqualTo(2));
        double middle = layout.ArmorOutlineM.Bounds.Centre.X;
        Assert.That((panels.Min(p => p.RectM.MinX) + panels.Max(p => p.RectM.MaxX)) / 2, Is.EqualTo(middle).Within(SpineMounts.StepM), "the row amidships");
        Assert.That(panels.All(p => SpineMounts.OverHull(layout.ArmorOutlineM, p.RectM)), Is.True, "each root over the hull");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
    }
}

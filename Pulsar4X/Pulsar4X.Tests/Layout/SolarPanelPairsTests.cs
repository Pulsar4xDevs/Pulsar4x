using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job solar-panels-1219. Item 1: the starter ships carry their solar panels as mirrored port and starboard pairs of one design (the
/// single 100 m² Solar Panel became two 50 m² halves), with the same collector area as before, and lay out with no errors. Item 2:
/// a solar panel may mount ventrally, flat under the hull: it lies under the armour in the plan, hangs below the hull's underside
/// in 3D clear of the guns, validates, and keeps its mount through a re-layout and a game save.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SolarPanelPairsTests
{
    const double Tol = 1e-6;

    readonly Dictionary<string, Game> _games = new();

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

    static FactionInfoDB InfoOf(Game game) => game.Factions[game.LocalHumanFactionId].GetDataBlob<FactionInfoDB>();

    (ShipDesign Design, ModDataStore Data) Starter(string scenario, string name)
    {
        var game = GameOf(scenario);
        var info = InfoOf(game);
        var design = info.ShipDesigns.Values.Single(d => d.Name == name).Clone(info);
        design.Recalculate(info);
        design.GetOrCreateLayout(game.StartingGameData);
        return (design, game.StartingGameData);
    }

    static List<SlotPlacement> Panels(ShipDesign design, ModDataStore data)
    {
        var solar = ShipDesignLayout.SlotInputs(design, data).Where(i => i.Category == CoreCategory.Solar).Select(i => i.SlotId).ToHashSet();
        return design.Layout!.Slots.Where(s => solar.Contains(s.SlotId)).ToList();
    }

    /// <summary>Each panel has a twin of its design at the mirror image across the centreline, turned the mirrored way.</summary>
    static void AssertMirroredPairs(List<SlotPlacement> panels, string label)
    {
        Assert.That(panels.Count % 2, Is.EqualTo(0), $"{label}: an even number of panels");
        foreach (var p in panels)
        {
            Assert.That(Math.Abs(p.RectM.Centre.Y), Is.GreaterThan(Tol), $"{label}: {p.SlotId} is off the centreline");
            var twin = panels.SingleOrDefault(o => o != p && o.ComponentDesignId == p.ComponentDesignId
                                                   && Math.Abs(o.RectM.Centre.X - p.RectM.Centre.X) < 1e-4
                                                   && Math.Abs(o.RectM.Centre.Y + p.RectM.Centre.Y) < 1e-4);
            Assert.That(twin, Is.Not.Null, $"{label}: {p.SlotId} has a mirror twin");
            Assert.That((twin!.RectM.Length, twin.RectM.Width), Is.EqualTo((p.RectM.Length, p.RectM.Width)), $"{label}: twins are the same size");
            Assert.That(twin.ZM, Is.EqualTo(p.ZM).Within(1e-6), $"{label}: twins at one height");
            Assert.That(p.RotationDeg, Is.EqualTo(p.RectM.Centre.Y > 0 ? 0 : 180), $"{label}: {p.SlotId} turned out of its own side");
        }
    }

    [TestCase("Pulsar4x.Scenario.EarlyTech", "Newton Tug", 100)]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Starship", 100)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship", 100)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sensor Sat", 300)]
    public void StarterShip_CarriesMirroredPanelPairs_WithItsOldPower_AndNoLayoutErrors(string scenario, string name, double oldAreaM2)
    {
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, name);
        Assert.That(ShipDesign.GetSolarCollectionArea(design.Components), Is.EqualTo(oldAreaM2).Within(1e-9), "the same collector area as the single panel(s) it had");

        var panels = Panels(design, data);
        Assert.That(panels.Count, Is.GreaterThanOrEqualTo(2));
        AssertMirroredPairs(panels, name);
        Assert.That(panels.All(p => !p.Ventral), Is.True, "starters mount their panels on the sides");

        var result = design.ValidateLayout(data);
        Assert.That(result.Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
        Assert.That(result.Has(LayoutIssueCode.BlocksBayDoor), Is.False);
        Assert.That(result.Has(LayoutIssueCode.SymmetryViolation), Is.False, "no lone panel");

        var inputs = ShipDesignLayout.SlotInputs(design, data).ToDictionary(i => i.SlotId);
        foreach (var weapon in design.Layout!.Slots.Where(s => inputs[s.SlotId].Category == CoreCategory.Weapons))
            foreach (var p in panels)
                Assert.That(p.RectM.OverlapArea(weapon.RectM), Is.LessThanOrEqualTo(Tol), $"{p.SlotId} clear of {weapon.SlotId}");

        // In 3D the pair's solids mirror too.
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        foreach (var p in panels.Where(p => p.RectM.Centre.Y > 0))
        {
            var twin = ShipDesignLayout.MirrorTwinOf(design.Layout, p.SlotId)!;
            double Y(string slot) => scene.Geometry3D!.Modules.Where(v => v.SlotId == slot).Average(v => v.CenterM.Y);
            Assert.That(Y(p.SlotId), Is.EqualTo(-Y(twin)).Within(1e-6), "3D: the twins mirror across the centreline");
        }
    }

    /// <summary>The solids of slot <paramref name="slotId"/> in the design's scene.</summary>
    static List<ModuleVolume3D> Solids(ShipScene scene, string slotId) => scene.Geometry3D!.Modules.Where(v => v.SlotId == slotId).ToList();

    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship")]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Starship")]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Newton Tug")]
    public void VentralPanels_HangUnderTheHull_ClearOfTheGuns_AndValidate(string scenario, string name)
    {
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, name);
        var ids = Panels(design, data).Select(p => p.SlotId).ToList();
        // The designer's Mount switch on one panel: its mirror twin follows.
        Assert.That(ShipDesignLayout.MountVentral(design, ids[0], true, data), Is.True);

        var panels = Panels(design, data);
        Assert.That(panels.All(p => p.Ventral && p.Side == SlotSide.Outside), Is.True, "both panels ventral, outside the armour");
        AssertMirroredPairs(panels, name + " (ventral)");
        var layout = design.Layout!;
        double radius = layout.SliceDepthM * 4 / Math.PI / 2;
        foreach (var p in panels)
        {
            Assert.That(VentralMounts.UnderHull(layout.ArmorOutlineM, p.RectM), Is.True, $"{p.SlotId} lies under the hull in the plan");
            Assert.That(p.ZM + p.HeightM / 2, Is.LessThan(-radius), $"{p.SlotId} hangs below the hull's underside");
        }
        var result = design.ValidateLayout(data);
        Assert.That(result.Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
        Assert.That(ShipSupports.Of(design, layout, design.LayoutFaction?.Data, data).Any(s => ids.Contains(s.ForeSlotId)), Is.False,
            "a ventral panel has no side struts");

        // 3D: below the hull's underside at its station, and below every gun.
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var inputs = ShipDesignLayout.SlotInputs(design, data).ToDictionary(i => i.SlotId);
        var guns = layout.Slots.Where(s => inputs[s.SlotId].Category == CoreCategory.Weapons).SelectMany(s => Solids(scene, s.SlotId)).ToList();
        foreach (var p in panels)
        {
            var solids = Solids(scene, p.SlotId);
            Assert.That(solids, Is.Not.Empty);
            double top = solids.Max(v => v.CenterM.Z + v.HalfExtentsM.Z);
            foreach (var v in solids)
            {
                var (_, belly) = ShipSceneBuilder.HullHalvesAt(scene.Hull!, v.CenterM.X);
                Assert.That(v.CenterM.Z + v.HalfExtentsM.Z, Is.LessThan(-belly), $"3D: {p.SlotId}'s {v.ZoneId} is below the hull's underside");
            }
            if (guns.Count > 0)
                Assert.That(top, Is.LessThan(guns.Min(g => g.CenterM.Z - g.HalfExtentsM.Z)), $"3D: {p.SlotId} is below every gun");
        }

        // Back on the sides (the switch again, on the other panel): mirrored as before, no errors.
        Assert.That(ShipDesignLayout.MountVentral(design, ids[1], false, data), Is.True);
        var back = Panels(design, data);
        Assert.That(back.Any(p => p.Ventral), Is.False);
        AssertMirroredPairs(back, name + " (sides again)");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
    }

    [Test]
    public void VentralPanel_PushedUpIntoTheHull_IsReported_AndOnlySolarMayBeVentral()
    {
        using var scope = GameOf("Pulsar4x.Scenario.EarlyTech").EnterScope();
        var (design, data) = Starter("Pulsar4x.Scenario.EarlyTech", "Starship");
        var ids = Panels(design, data).Select(p => p.SlotId).ToList();
        design.SetVentralSlots(ids, data);
        var layout = design.Layout!;
        var inputs = ShipDesignLayout.SlotInputs(design, data);
        var style = ShipDesignLayout.StyleFor(design);

        var raised = layout with { Slots = layout.Slots.Select(s => s.SlotId == ids[0] ? s with { ZM = 0 } : s).ToList() };
        Assert.That(new LayoutValidator().Validate(raised, inputs, style).Has(LayoutIssueCode.BuriedSolar, ids[0]), Is.True);

        var cargo = inputs.First(i => i.Category == CoreCategory.Cargo).SlotId;
        var wrong = layout with { Slots = layout.Slots.Select(s => s.SlotId == cargo ? s with { Ventral = true } : s).ToList() };
        Assert.That(new LayoutValidator().Validate(wrong, inputs, style).Has(LayoutIssueCode.ForbiddenFace, cargo), Is.True);

        // Asking for a cargo hold to go ventral changes nothing.
        design.SetVentralSlots(new[] { cargo }, data);
        Assert.That(design.Layout!.Slots.Any(s => s.Ventral), Is.False);
    }

    [Test]
    public void VentralMount_SurvivesARelayout_ADrag_AndAGameSave()
    {
        // Its own game: this edits the faction's stored design, which the other tests clone.
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 503).Game;
        game.Settings.EnforceSingleThread = true;
        using var scope = game.EnterScope();
        var info = InfoOf(game);
        var data = game.StartingGameData;
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Sanctum Adroit Gunship");
        design.GetOrCreateLayout(data);
        var ids = Panels(design, data).Select(p => p.SlotId).ToList();
        design.SetVentralSlots(ids, data);

        design.Relayout(data);
        Assert.That(Panels(design, data).All(p => p.Ventral), Is.True, "Auto-Layout keeps the mount");
        design.Recalculate(info);
        Assert.That(Panels(design, data).All(p => p.Ventral), Is.True, "a recalculation keeps it");

        // Dragged aft with its twin, it stays ventral and under the hull, hung below the belly again.
        var port = Panels(design, data).Single(p => p.RectM.Centre.Y > 0);
        ShipDesignLayout.NudgeSlot(design, port.SlotId, -3, 0, data);
        var moved = design.Layout!.Find(port.SlotId)!;
        Assert.That(moved.Ventral, Is.True);
        Assert.That(moved.RectM.Centre.X, Is.EqualTo(port.RectM.Centre.X - 3).Within(1e-6));
        Assert.That(design.Layout.Find(ShipDesignLayout.MirrorTwinOf(design.Layout, port.SlotId)!)!.Ventral, Is.True, "its twin came with it");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));

        var loaded = Game.Load(Game.Save(game));
        var loadedDesign = InfoOf(loaded).ShipDesigns[design.UniqueID];
        var loadedPanels = loadedDesign.Layout!.Slots.Where(s => ids.Contains(s.SlotId)).ToList();
        Assert.That(loadedPanels, Has.Count.EqualTo(2));
        Assert.That(loadedPanels.All(p => p.Ventral), Is.True, "the saved layout keeps the ventral mount");
        Assert.That(loadedPanels.Select(p => (p.RectM, p.ZM)), Is.EqualTo(design.Layout.Slots.Where(s => ids.Contains(s.SlotId)).Select(p => (p.RectM, p.ZM))));
    }
}

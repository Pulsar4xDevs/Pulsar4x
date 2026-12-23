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
/// Job solar-panels-1219, item 1: the starter ships carry their solar panels in pairs of one design (the single 100 m² Solar Panel
/// became two 50 m² halves), with the same collector area as before, and lay out with no errors. Job solar-mounts-layout-1219: the
/// pairs stand upright on the hull's spine by default, one dorsal and one ventral at one spot along the ship, clear of the hull and
/// every other part in 3D; the designer's Mount switch puts them on the sides as mirrored port and starboard pairs and back; the
/// choice validates and keeps through a re-layout, a drag and a game save.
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

    static FactionInfoDB InfoOf(Game game) => game.Factions[game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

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

    /// <summary>
    /// Every panel stands on the spine, on the centreline: each dorsal one has a ventral twin of its design at the same spot along
    /// the ship (<see cref="ShipDesignLayout.MirrorTwinOf"/>), as far below the plan as it is above.
    /// </summary>
    static void AssertSpinePairs(ShipLayout layout, List<SlotPlacement> panels, string label)
    {
        Assert.That(panels.All(p => p.OnSpine && p.Side == SlotSide.Outside), Is.True, $"{label}: every panel on the spine, outside the armour");
        Assert.That(panels.Count(p => p.Spine == SpineMount.Dorsal), Is.EqualTo(panels.Count(p => p.Spine == SpineMount.Ventral)), $"{label}: as many dorsal as ventral");
        foreach (var p in panels)
        {
            Assert.That(p.RectM.Centre.Y, Is.EqualTo(0).Within(Tol), $"{label}: {p.SlotId} on the centreline");
            Assert.That(p.RectM.Width, Is.LessThan(p.HeightM), $"{label}: {p.SlotId} is a thin strip from above, its span upright");
            Assert.That(Math.Sign(p.ZM), Is.EqualTo(p.Spine == SpineMount.Dorsal ? 1 : -1), $"{label}: {p.SlotId} on its side of the plan");
            var twin = layout.Find(ShipDesignLayout.MirrorTwinOf(layout, p.SlotId) ?? "");
            Assert.That(twin, Is.Not.Null, $"{label}: {p.SlotId} has a twin");
            Assert.That(twin!.ComponentDesignId, Is.EqualTo(p.ComponentDesignId));
            Assert.That(twin.Spine, Is.Not.EqualTo(p.Spine), $"{label}: twins on opposite sides of the hull");
            Assert.That(twin.RectM, Is.EqualTo(p.RectM), $"{label}: twins at one spot along the ship");
            Assert.That(twin.ZM, Is.EqualTo(-p.ZM).Within(1e-6), $"{label}: twins mirrored across the plan");
        }
    }

    /// <summary>
    /// In 3D each panel stands clear of the hull (its root off the hull's top or bottom over its whole length, <see cref="ShipSceneBuilder.HullTopAt"/>),
    /// upright (taller than it is thick), and its solids' boxes meet no other part's.
    /// </summary>
    static void AssertClearIn3D(ShipScene scene, List<SlotPlacement> panels, string label)
    {
        var all = scene.Geometry3D!.Modules;
        foreach (var p in panels)
        {
            var solids = Solids(scene, p.SlotId);
            Assert.That(solids, Is.Not.Empty);
            int sign = p.Spine == SpineMount.Dorsal ? 1 : -1;
            foreach (var v in solids)
            {
                double top = ShipSceneBuilder.HullTopAt(scene.Hull!, v.CenterM.X - v.HalfExtentsM.X, v.CenterM.X + v.HalfExtentsM.X);
                Assert.That(sign * v.CenterM.Z - v.HalfExtentsM.Z, Is.GreaterThan(top), $"{label}: 3D {p.SlotId}'s {v.ZoneId} stands clear of the hull");
            }
            double minZ = solids.Min(v => v.CenterM.Z - v.HalfExtentsM.Z), maxZ = solids.Max(v => v.CenterM.Z + v.HalfExtentsM.Z);
            double minY = solids.Min(v => v.CenterM.Y - v.HalfExtentsM.Y), maxY = solids.Max(v => v.CenterM.Y + v.HalfExtentsM.Y);
            Assert.That(maxZ - minZ, Is.EqualTo(p.HeightM).Within(1e-6), $"{label}: 3D {p.SlotId} as tall as its span");
            Assert.That(maxY - minY, Is.LessThan(0.2 * p.HeightM), $"{label}: 3D {p.SlotId} thin across the ship");
            double root = sign > 0 ? minZ : -maxZ;
            double hull = ShipSceneBuilder.HullTopAt(scene.Hull!, p.RectM.MinX, p.RectM.MaxX);
            Assert.That(root - hull, Is.EqualTo(SpineMounts.ClearanceM).Within(1e-6), $"{label}: 3D {p.SlotId}'s root just off the hull");
            foreach (var v in solids)
                foreach (var o in all.Where(o => o.SlotId != p.SlotId))
                {
                    bool meets = Math.Abs(v.CenterM.X - o.CenterM.X) < v.HalfExtentsM.X + o.HalfExtentsM.X - 1e-6
                                 && Math.Abs(v.CenterM.Y - o.CenterM.Y) < v.HalfExtentsM.Y + o.HalfExtentsM.Y - 1e-6
                                 && Math.Abs(v.CenterM.Z - o.CenterM.Z) < v.HalfExtentsM.Z + o.HalfExtentsM.Z - 1e-6;
                    Assert.That(meets, Is.False, $"{label}: 3D {p.SlotId}'s {v.ZoneId} meets {o.SlotId}'s {o.ZoneId}");
                }
        }
    }

    [TestCase("Pulsar4x.Scenario.EarlyTech", "Newton Tug", 100)]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Starship", 100)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship", 100)]
    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sensor Sat", 300)]
    public void StarterShip_CarriesDorsalVentralPanelPairs_WithItsOldPower_AndNoLayoutErrors(string scenario, string name, double oldAreaM2)
    {
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, name);
        Assert.That(ShipDesign.GetSolarCollectionArea(design.Components), Is.EqualTo(oldAreaM2).Within(1e-9), "the same collector area as the single panel(s) it had");

        var panels = Panels(design, data);
        Assert.That(panels.Count, Is.GreaterThanOrEqualTo(2));
        AssertSpinePairs(design.Layout!, panels, name);

        var result = design.ValidateLayout(data);
        Assert.That(result.Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
        Assert.That(result.Has(LayoutIssueCode.BlocksBayDoor), Is.False);
        Assert.That(result.Has(LayoutIssueCode.SymmetryViolation), Is.False, "no lone panel");
        foreach (var p in panels)
            Assert.That(SpineMounts.OverHull(design.Layout!.ArmorOutlineM, p.RectM), Is.True, $"{p.SlotId} stands over the hull");
        Assert.That(ShipSupports.Of(design, design.Layout!, design.LayoutFaction?.Data, data).Any(s => panels.Any(p => p.SlotId == s.ForeSlotId)), Is.False,
            "a spine panel stands on its own gimbal, not on struts");

        AssertClearIn3D(ShipSceneBuilder.BuildForDesign(design, data)!, panels, name);
    }

    /// <summary>The solids of slot <paramref name="slotId"/> in the design's scene.</summary>
    static List<ModuleVolume3D> Solids(ShipScene scene, string slotId) => scene.Geometry3D!.Modules.Where(v => v.SlotId == slotId).ToList();

    [TestCase("Pulsar4x.Scenario.WarpTechStart", "Sanctum Adroit Gunship")]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Starship")]
    [TestCase("Pulsar4x.Scenario.EarlyTech", "Newton Tug")]
    public void MountSwitch_PutsThePairOnTheSides_AndBackOnTheSpine(string scenario, string name)
    {
        using var scope = GameOf(scenario).EnterScope();
        var (design, data) = Starter(scenario, name);
        var ids = Panels(design, data).Select(p => p.SlotId).ToList();
        // The designer's Mount switch on one panel: its twin follows.
        Assert.That(ShipDesignLayout.MountOnSpine(design, ids[0], false, data), Is.True);
        Assert.That(ShipDesignLayout.MountOnSpine(design, ids[0], false, data), Is.False, "already on the side");

        var sides = Panels(design, data);
        Assert.That(sides.Any(p => p.OnSpine), Is.False, "both panels on the sides");
        AssertMirroredPairs(sides, name + " (sides)");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));
        var inputs = ShipDesignLayout.SlotInputs(design, data).ToDictionary(i => i.SlotId);
        foreach (var weapon in design.Layout!.Slots.Where(s => inputs[s.SlotId].Category == CoreCategory.Weapons))
            foreach (var p in sides)
                Assert.That(p.RectM.OverlapArea(weapon.RectM), Is.LessThanOrEqualTo(Tol), $"{p.SlotId} clear of {weapon.SlotId}");

        // Back on the spine (the switch again, on the other panel): a dorsal/ventral pair as before, no errors.
        Assert.That(ShipDesignLayout.MountOnSpine(design, ids[1], true, data), Is.True);
        var back = Panels(design, data);
        AssertSpinePairs(design.Layout!, back, name + " (spine again)");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));

        // Shift: one panel alone goes on the side; its twin stays on the spine.
        Assert.That(ShipDesignLayout.MountOnSpine(design, ids[0], false, data, mirror: false), Is.True);
        Assert.That(design.Layout!.Find(ids[0])!.OnSpine, Is.False);
        Assert.That(design.Layout.Find(ids[1])!.OnSpine, Is.True);
    }

    [Test]
    public void SpinePanel_IntoTheHull_OrOffItsEnd_IsReported_AndOnlySolarMayStandOnTheSpine()
    {
        using var scope = GameOf("Pulsar4x.Scenario.EarlyTech").EnterScope();
        var (design, data) = Starter("Pulsar4x.Scenario.EarlyTech", "Starship");
        var ids = Panels(design, data).Select(p => p.SlotId).ToList();
        var layout = design.Layout!;
        var inputs = ShipDesignLayout.SlotInputs(design, data);
        var style = ShipDesignLayout.StyleFor(design);
        Assert.That(new LayoutValidator().Validate(layout, inputs, style).Errors, Is.Empty);

        var lowered = layout with { Slots = layout.Slots.Select(s => s.SlotId == ids[0] ? s with { ZM = Math.Sign(s.ZM) * s.HeightM / 2 } : s).ToList() };
        Assert.That(new LayoutValidator().Validate(lowered, inputs, style).Has(LayoutIssueCode.BuriedSolar, ids[0]), Is.True, "its root inside the hull");

        var box = layout.ArmorOutlineM.Bounds;
        var off = layout with { Slots = layout.Slots.Select(s => s.SlotId == ids[0] ? s with { RectM = s.RectM with { Centre = new Vec2(box.MaxX + 1, 0) } } : s).ToList() };
        Assert.That(new LayoutValidator().Validate(off, inputs, style).Has(LayoutIssueCode.OffTheHull, ids[0]), Is.True, "past the nose");

        // The fuel tank (the Starship had a cargo hold here until the Early Tech tutorial 1219): any part but a panel is refused the spine.
        var cargo = inputs.First(i => i.Category == CoreCategory.Fuel).SlotId;
        var wrong = layout with { Slots = layout.Slots.Select(s => s.SlotId == cargo ? s with { Spine = SpineMount.Dorsal } : s).ToList() };
        Assert.That(new LayoutValidator().Validate(wrong, inputs, style).Has(LayoutIssueCode.ForbiddenFace, cargo), Is.True);

        // Asking for a cargo hold to go on the side changes nothing: it has no mount to choose, and the panels stay on the spine.
        design.SetSideMountSlots(new[] { cargo }, data);
        Assert.That(design.Layout!.Find(cargo)!.OnSpine, Is.False);
        Assert.That(Panels(design, data).All(p => p.OnSpine), Is.True);
    }

    [Test]
    public void MountChoice_SurvivesARelayout_ADrag_AndAGameSave()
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

        // On the sides: Auto-Layout, Reset Pins and a recalculation keep it there.
        design.SetSideMountSlots(ids, data);
        design.Relayout(data);
        Assert.That(Panels(design, data).Any(p => p.OnSpine), Is.False, "Auto-Layout keeps the side mount");
        design.UnpinAllSlots();
        design.RefreshLayout(data);
        Assert.That(Panels(design, data).Any(p => p.OnSpine), Is.False, "Reset Pins keeps it");
        design.Recalculate(info);
        Assert.That(Panels(design, data).Any(p => p.OnSpine), Is.False, "a recalculation keeps it");

        // Back on the spine: the same.
        design.SetSideMountSlots(Array.Empty<string>(), data);
        design.Relayout(data);
        design.Recalculate(info);
        AssertSpinePairs(design.Layout!, Panels(design, data), "spine after a re-layout");

        // Dragged aft with its twin, it stays on the spine on the centreline, its root just off the hull again.
        var dorsal = Panels(design, data).Single(p => p.Spine == SpineMount.Dorsal);
        ShipDesignLayout.NudgeSlot(design, dorsal.SlotId, -1, 0.5, data);
        var moved = design.Layout!.Find(dorsal.SlotId)!;
        Assert.That(moved.Spine, Is.EqualTo(SpineMount.Dorsal));
        Assert.That(moved.RectM.Centre.X, Is.EqualTo(dorsal.RectM.Centre.X - 1).Within(1e-6));
        Assert.That(moved.RectM.Centre.Y, Is.EqualTo(0).Within(Tol), "a spine panel keeps to the centreline");
        AssertSpinePairs(design.Layout, Panels(design, data), "spine after a drag");
        Assert.That(design.ValidateLayout(data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(data)));

        var loaded = Game.Load(Game.Save(game));
        var loadedDesign = InfoOf(loaded).ShipDesigns[design.UniqueID];
        var loadedPanels = loadedDesign.Layout!.Slots.Where(s => ids.Contains(s.SlotId)).ToList();
        Assert.That(loadedPanels, Has.Count.EqualTo(2));
        Assert.That(loadedPanels.Select(p => p.Spine), Is.EquivalentTo(new[] { SpineMount.Dorsal, SpineMount.Ventral }), "the saved layout keeps the spine mount");
        Assert.That(loadedPanels.Select(p => (p.RectM, p.ZM)), Is.EqualTo(design.Layout.Slots.Where(s => ids.Contains(s.SlotId)).Select(p => (p.RectM, p.ZM))));
    }
}

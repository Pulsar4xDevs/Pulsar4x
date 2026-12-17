using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job component-shapes: each component owns its 3D shape, sized from its design volume, and the ship's layout fits round it. On
/// every stock design of the Warp Tech start and the Expanse Flashpoint: no placed part is squashed or stretched off its own
/// proportions, every part holds its own volume, and the designs still validate; and a part that cannot fit a fixed hull gives a
/// designer warning naming it.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ComponentShapeTests
{
    /// <summary>How far (relative) a placed part may be off its own size.</summary>
    const double Tolerance = 0.01;

    FactionInfoDB _info = null!;
    ModDataStore _store = null!;
    readonly List<(string Scenario, ShipDesign Design, ModDataStore Data)> _designs = new();

    [OneTimeSetUp]
    public void LoadTheStockDesigns()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345))!.Value;
        created.game.Settings.EnforceSingleThread = true;
        _store = created.game.StartingGameData;
        _info = created.faction.GetDataBlob<FactionInfoDB>();
        foreach (var design in _info.ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
            _designs.Add(("warp-tech", design, _store));

        var expanse = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        expanse.Game.Settings.EnforceSingleThread = true;
        foreach (var design in expanse.Game.Factions.Values.SelectMany(f => f.GetDataBlob<FactionInfoDB>().ShipDesigns.Values)
                     .Where(d => d.Name.Contains("-class")).GroupBy(d => d.Name).Select(g => g.First()).OrderBy(d => d.Name, StringComparer.Ordinal))
            _designs.Add(("expanse", design, expanse.Game.StartingGameData));
        Assert.That(_designs.Count(d => d.Scenario == "expanse"), Is.GreaterThan(0));
    }

    static ComponentDesign PartOf(ShipDesign design, SlotPlacement slot)
        => design.Components.First(c => c.design.UniqueID == slot.ComponentDesignId).design;

    /// <summary>
    /// Test 1: no placed part is stretched off its own proportions. The layout gives each part its own length and width (turned
    /// with it) and its own height (<see cref="ShipDesignLayout.OwnSizeOf"/>), and in 3D its solids stand exactly that tall.
    /// </summary>
    [Test]
    public void EveryPlacedPart_KeepsItsOwnProportions()
    {
        var failures = new List<string>();
        int checkedParts = 0;
        foreach (var (scenario, design, data) in _designs)
        {
            var layout = design.GetOrCreateLayout(data)!;
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            foreach (var slot in layout.Slots)
            {
                var part = PartOf(design, slot);
                var (l, w, h) = ShipDesignLayout.OwnSizeOf(part, data);
                bool turned = slot.RotationDeg is 90 or 270;
                double placedL = turned ? slot.RectM.Width : slot.RectM.Length;
                double placedW = turned ? slot.RectM.Length : slot.RectM.Width;
                string name = $"{scenario} {design.Name} {part.Name} ({slot.SlotId})";
                if (!Near(placedL, l) || !Near(placedW, w) || !Near(slot.HeightM, h))
                    failures.Add($"{name}: placed {placedL:0.00} x {placedW:0.00} x {slot.HeightM:0.00}, own {l:0.00} x {w:0.00} x {h:0.00}");
                var solids = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId && m.Solid != null && m.ZoneId is not ("warp-ring" or "warp-spoke"))
                    .GroupBy(m => m.ZoneId).Select(g => g.First().Solid!).ToList();
                // A warp drive's ring zone is drawn as the ring round the hull (its beads), so its own solids may stand lower.
                bool ring = part.HasAttribute<Pulsar4X.Movement.WarpDriveAtb>();
                double tallest = solids.Count > 0 ? solids.Max(s => s.HeightM) : h;
                if (ring ? tallest > h * (1 + Tolerance) : !Near(tallest, h))
                    failures.Add($"{name}: its tallest solid stands {solids.Max(s => s.HeightM):0.00} m, own height {h:0.00} m");
                checkedParts++;
            }
        }
        Assert.That(checkedParts, Is.GreaterThan(100));
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    /// <summary>
    /// Test 2: every placed part's solids hold its design volume (at least the smallest slot's); a store with a contents zone is
    /// built from the inside out: its contents solid holds the store's volume, its walls round it
    /// (<see cref="ShipDesignLayout.OwnVolumeOf"/>; a design's stores are empty, so its walls hold the rest; a full tank's contents
    /// are checked in ShipSceneBuilderLayoutTests.AFullTank_ItsContentsFillItsContentsSolid). Its mass is its design mass.
    /// </summary>
    [Test]
    public void EveryPlacedPart_HoldsItsDesignVolume()
    {
        var failures = new List<string>();
        foreach (var (scenario, design, data) in _designs)
        {
            var layout = design.GetOrCreateLayout(data)!;
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            foreach (var slot in layout.Slots)
            {
                var part = PartOf(design, slot);
                string name = $"{scenario} {design.Name} {part.Name} ({slot.SlotId})";
                var modules = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId).ToList();
                double held = modules.Sum(m => m.VolumeM3 ?? 0);
                var shape = ShipDesignLayout.ShapeOf(part, data);
                bool thruster = part.HasAttribute<Pulsar4X.Movement.NewtonionThrustAtb>();
                var forms = shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToList();
                double own = ShipDesignLayout.OwnVolumeOf(part, shape, forms);
                var contents = shape.Zones.FirstOrDefault(z => z.Contents != null);
                bool store = contents != null && part.TryGetAttribute<CargoStorageAtb>(out var atb) && atb.MaxVolume > 0;
                if (!store && !Near(own, Math.Max(ShipDesignLayout.MinSlotVolumeM3, part.VolumePerUnit)))
                    failures.Add($"{name}: own volume {own:0.###} is not its design volume {part.VolumePerUnit:0.###}");
                // A design's scene has its stores empty (no contents block): the zones drawn hold their share of its own volume.
                double max = store ? part.GetAttribute<CargoStorageAtb>().MaxVolume : 0;
                var drawn = modules.Select(m => m.ZoneId).ToHashSet();
                double expected = own * shape.Zones.Select((z, i) => drawn.Contains(z.Id) ? ZoneSolids.OwnShare(shape, forms, i) : 0).Sum();
                if (store && !drawn.Contains(contents!.Id) && !Near(own - expected, max))
                    failures.Add($"{name}: its contents zone would hold {own - expected:0.###} m3, its store {max:0.###} m3");
                if (!Near(held, expected))
                    failures.Add($"{name}: its solids hold {held:0.###} m3, its own volume is {own:0.###} m3 (store {max:0.###} m3)");
            }
            foreach (var module in scene.Modules!.Where(m => !ShipSupports.IsSupportSlot(m.SlotId)))
            {
                var part = PartOf(design, layout.Find(module.SlotId)!);
                if (Math.Abs(module.MassKg - part.MassPerUnit) > 1e-9 || Math.Abs(module.VolumeM3 - part.VolumePerUnit) > 1e-9)
                    failures.Add($"{scenario} {design.Name} {part.Name}: mass or volume changed");
            }
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    /// <summary>
    /// Test 3: a hull whose diameter the design fixes too small for a part: the layout still places the part at its own size, and the
    /// designer shows a warning (soft, the design stays valid) naming the part.
    /// </summary>
    [Test]
    public void APartThatCannotFit_GivesAWarningNamingIt()
    {
        var design = _info.ShipDesigns.Values.Single(d => d.Name == "Freighter").Clone(_info);
        var layout = design.GetOrCreateLayout(_store)!;
        var tallest = layout.Slots.Where(s => s.Side == SlotSide.Inside).OrderByDescending(s => s.HeightM).First();
        var part = PartOf(design, tallest);
        design.HullDiameterM = tallest.HeightM / 2;
        layout = design.Relayout(_store);

        Assert.That(layout.Unfitted.Select(u => u.SlotId), Does.Contain(tallest.SlotId));
        var placed = layout.Find(tallest.SlotId)!;
        Assert.That(placed.HeightM, Is.EqualTo(tallest.HeightM).Within(1e-9), "placed at its own height anyway, not squashed");

        var result = design.ValidateLayout(_store);
        Assert.That(result.Has(LayoutIssueCode.PartDoesNotFit, tallest.SlotId), Is.True);
        Assert.That(result.Warnings.Select(w => w.Code), Does.Contain(LayoutIssueCode.PartDoesNotFit), "a warning, not an error");
        Assert.That(result.Errors.Select(e => e.Code), Does.Not.Contain(LayoutIssueCode.PartDoesNotFit));
        var lines = design.LayoutProblems(_store);
        Assert.That(lines.Any(line => line.Contains(part.Name) && line.Contains("fit", StringComparison.OrdinalIgnoreCase)), Is.True,
            "the designer's check lines name the part: " + string.Join(" | ", lines));

        design.HullDiameterM = null;
        Assert.That(design.Relayout(_store).Unfitted, Is.Empty, "with the diameter free the hull grows to hold it");
    }

    /// <summary>
    /// Test 4: every stock design still validates once its parts keep their own shapes: no hard layout error, and with the diameter
    /// free to grow no part left unfitted.
    /// </summary>
    [Test]
    public void EveryStockDesign_StillValidates()
    {
        var failures = new List<string>();
        foreach (var (scenario, design, data) in _designs)
        {
            var result = design.ValidateLayout(data);
            foreach (var issue in result.Errors)
                failures.Add($"{scenario} {design.Name}: {issue.Code} {issue.SlotId} {issue.Message}");
            if (design.HullDiameterM is not > 0)
                foreach (var issue in result.Warnings.Where(w => w.Code == LayoutIssueCode.PartDoesNotFit))
                    failures.Add($"{scenario} {design.Name}: {issue.Message}");
        }
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance * Math.Max(Math.Abs(b), 1e-6);
}

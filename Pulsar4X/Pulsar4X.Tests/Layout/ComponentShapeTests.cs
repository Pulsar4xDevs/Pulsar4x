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
        if (!created.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
        foreach (var design in _info.ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
            _designs.Add(("warp-tech", design, _store));

        var expanse = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        expanse.Game.Settings.EnforceSingleThread = true;
        foreach (var design in expanse.Game.Factions.Values.SelectMany(f => (f.TryGetDataBlob<FactionInfoDB>(out var fFactionInfoDB) ? fFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).ShipDesigns.Values)
                     .Where(d => d.Name.Contains("-class")).GroupBy(d => d.Name).Select(g => g.First()).OrderBy(d => d.Name, StringComparer.Ordinal))
            _designs.Add(("expanse", design, expanse.Game.StartingGameData));
        Assert.That(_designs.Count(d => d.Scenario == "expanse"), Is.GreaterThan(0));
    }

    /// <summary>
    /// A zone of a ring panel rolled back by its angle (<see cref="ShipSceneBuilder"/> Roll): its extents along its span and across
    /// its thickness, from its turned section. Null when the zone has no section.
    /// </summary>
    static (double Span, double Thickness)? Unrolled(ZoneSolid3D solid, double deg)
    {
        if (solid.Section is not { Count: > 0 } section)
            return null;
        double c = Math.Cos(deg * Math.PI / 180), sn = Math.Sin(deg * Math.PI / 180);
        double flip = solid.AxisM.X < 0 ? -1 : 1;
        // Roll turns (across to port, up) by deg; turn back by -deg.
        var back = section.Select(q =>
        {
            double y = flip * q.X, z = q.Y;
            return (Y: y * c + z * sn, Z: -y * sn + z * c);
        }).ToList();
        return (back.Max(p => p.Y) - back.Min(p => p.Y), back.Max(p => p.Z) - back.Min(p => p.Z));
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
                // Job solar-mounts-layout-1219: a panel on the spine stands upright, its width (span) up and its height (thickness) across.
                if (slot.OnSpine)
                    (w, h) = (h, w);
                string name = $"{scenario} {design.Name} {part.Name} ({slot.SlotId})";
                // A ring panel at an angle is checked against its turned box below.
                if (slot.RadialDeg == null && (!Near(placedL, l) || !Near(placedW, w) || !Near(slot.HeightM, h)))
                    failures.Add($"{name}: placed {placedL:0.00} x {placedW:0.00} x {slot.HeightM:0.00}, own {l:0.00} x {w:0.00} x {h:0.00}");
                var solids = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId && m.Solid != null && m.ZoneId is not ("warp-ring" or "warp-spoke"))
                    .GroupBy(m => m.ZoneId).Select(g => g.First().Solid!).ToList();
                // A warp drive's ring zone is drawn as the ring round the hull (its beads), so its own solids may stand lower.
                bool ring = part.HasAttribute<Pulsar4X.Movement.WarpDriveAtb>();
                double tallest = solids.Count > 0 ? solids.Max(s => s.HeightM) : h;
                if (slot.OnSpine && slot.RadialDeg is double deg)
                {
                    // Three or more panels of one design stand in a ring (job mount-roll-thirds-1220): a panel at an angle keeps its
                    // own span (SpanM), and its plan box and its height are that span and its thickness seen from above and from the
                    // side, so compare those boxes with the turned panel's own.
                    double span = h, thickness = w;
                    double c = Math.Abs(Math.Cos(deg * Math.PI / 180)), sn = Math.Abs(Math.Sin(deg * Math.PI / 180));
                    double across = c * span + sn * thickness, up = sn * span + c * thickness;
                    if (!Near(placedL, l) || !Near(slot.SpanM, span) || !Near(slot.RectM.Width, across) || !Near(slot.HeightM, up))
                        failures.Add($"{name}: at {deg:0}° in its ring, placed {placedL:0.00} x {slot.RectM.Width:0.00} x {slot.HeightM:0.00}, span {slot.SpanM:0.00}; own {l:0.00} long, span {span:0.00}, thickness {thickness:0.00}, turned box {across:0.00} x {up:0.00}");
                    // Each zone's turned section, rolled back by its angle: along its span and across its thickness, as built upright.
                    var own = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId && m.Solid != null && m.ZoneId is not ("warp-ring" or "warp-spoke"))
                        .GroupBy(m => m.ZoneId).Select(g => Unrolled(g.First().Solid!, deg)).ToList();
                    if (own.Any(o => o == null))
                        failures.Add($"{name}: at {deg:0}° in its ring, a zone has no turned section to measure");
                    else if (!Near(own.Sum(o => o!.Value.Span), span) || !Near(own.Max(o => o!.Value.Thickness), thickness))
                        failures.Add($"{name}: at {deg:0}° in its ring, its solids span {own.Sum(o => o!.Value.Span):0.00} m by {own.Max(o => o!.Value.Thickness):0.00} m, own span {span:0.00} m, thickness {thickness:0.00} m");
                    checkedParts++;
                    continue;
                }
                if (slot.OnSpine)
                {
                    // Its zones one above another along its span: together as tall as it, each as thick as it.
                    if (!Near(solids.Sum(s => s.HeightM), h) || !Near(solids.Max(s => s.WidthM), w))
                        failures.Add($"{name}: upright on the spine, its solids stand {solids.Sum(s => s.HeightM):0.00} m by {solids.Max(s => s.WidthM):0.00} m, own span {h:0.00} m, thickness {w:0.00} m");
                    checkedParts++;
                    continue;
                }
                if (ring ? tallest > h * (1 + Tolerance) : !Near(tallest, h))
                    failures.Add($"{name}: its tallest solid stands {solids.Max(s => s.HeightM):0.00} m, own height {h:0.00} m");
                checkedParts++;
            }
        }
        Assert.That(checkedParts, Is.GreaterThan(100));
        Assert.That(failures, Is.Empty, string.Join("\n", failures));
    }

    /// <summary>
    /// Test 2: every placed part's solids hold its design volume (at least the smallest slot's), a store included, walls and all
    /// (designer-fixes item 5: a store is no longer built round its contents; a design's stores are empty, so the zones drawn hold
    /// their share of it; a full tank's contents are checked in ShipSceneBuilderLayoutTests). Its mass is its design mass.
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
                // A packed shuttlebay's solids stand the bay's height over its zones' plan areas (ShuttlebayPack.SolidVolumeM3,
                // shuttlebay rework 1219), not its design volume, which is unchanged.
                bool packedBay = shape.Placement.SpansBeam && Pulsar4X.Storage.ShuttlebayPack.Of(part) != null;
                if (!packedBay && !Near(own, Math.Max(ShipDesignLayout.MinSlotVolumeM3, part.VolumePerUnit)))
                    failures.Add($"{name}: own volume {own:0.###} is not its design volume {part.VolumePerUnit:0.###}");
                var drawn = modules.Select(m => m.ZoneId).ToHashSet();
                double expected = own * shape.Zones.Select((z, i) => drawn.Contains(z.Id) ? ZoneSolids.OwnShare(shape, forms, i) : 0).Sum();
                if (!Near(held, expected))
                    failures.Add($"{name}: its solids hold {held:0.###} m3, its own volume is {own:0.###} m3");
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
    /// Designer-fixes item 1: a turret or other part through the armour on the hull's side is held by struts running in toward the
    /// centreline, not along the ship: in the plan they reach from its inboard edge in to the part it rests on (or the keel), and in
    /// 3D they lie across the ship. No other part rests on it.
    /// </summary>
    [Test]
    public void TurretSupports_RunInTowardTheCentreline()
    {
        int radial = 0;
        foreach (var (scenario, design, data) in _designs)
        {
            var layout = design.GetOrCreateLayout(data)!;
            var supports = ShipSupports.Of(design, layout, design.LayoutFaction?.Data, data);
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            foreach (var slot in layout.Slots.Where(s => ShipSupports.IsRadial(s, layout.ArmorOutlineM)))
            {
                string name = $"{scenario} {design.Name} {slot.SlotId}";
                Assert.That(supports.Where(s => s.AftSlotId == slot.SlotId), Is.Empty, $"{name}: a part rests on it");
                var own = supports.Where(s => s.ForeSlotId == slot.SlotId).ToList();
                Assert.That(own, Has.Count.EqualTo(1), name);
                var support = own[0];
                Assert.That(support.Radial, name);
                var r = support.PlanRect;
                double inboardEdge = slot.RectM.Centre.Y >= 0 ? slot.RectM.MinY : slot.RectM.MaxY;
                Assert.That(slot.RectM.Centre.Y >= 0 ? r.MaxY : -r.MinY, Is.EqualTo(Math.Abs(inboardEdge)).Within(1e-6), $"{name}: from its inboard edge");
                Assert.That(Math.Abs(r.Centre.Y), Is.LessThan(Math.Abs(inboardEdge)), $"{name}: inward");
                Assert.That(r.MinX, Is.GreaterThanOrEqualTo(slot.RectM.MinX - 1e-6), name);
                Assert.That(r.MaxX, Is.LessThanOrEqualTo(slot.RectM.MaxX + 1e-6), name);
                var struts = scene.Geometry3D!.Modules.Where(v => v.SlotId == support.Id).ToList();
                Assert.That(struts, Has.Count.EqualTo(ShipSupports.StrutsPerSupport), name);
                Assert.That(struts.All(v => v.Solid!.AxisM.Y == 1 && Math.Abs(v.Solid.LengthM - support.LengthM) < 1e-9), $"{name}: struts across the ship");
                radial++;
            }
        }
        Assert.That(radial, Is.GreaterThan(4), "the Expanse warships' side turrets");
    }

    /// <summary>
    /// Designer-fixes item 2: three or more of one engine at the stern stand in a ring round the ship's axis by default (each as far
    /// from the ring's middle, one at the top, mirrored port and starboard, no two overlapping); the design's Side-by-side rule puts
    /// them back in one row across the stern. Either way the layout has no errors.
    /// </summary>
    [Test]
    public void AnEngineCluster_StandsInARing_OrSideBySide()
    {
        int rings = 0;
        foreach (var (scenario, design, data) in _designs)
        {
            var layout = design.GetOrCreateLayout(data)!;
            var engines = layout.Slots.Where(s => ShipDesignLayout.CategoryOf(PartOf(design, s)) == CoreCategory.Engines && s.Side != SlotSide.Inside)
                .GroupBy(s => s.ComponentDesignId).Where(g => g.Count() >= 3).ToList();
            if (engines.Count == 0)
                continue;
            string name = $"{scenario} {design.Name}";
            foreach (var cluster in engines)
            {
                var ring = cluster.ToList();
                double middleY = ring.Average(s => s.RectM.Centre.Y), middleZ = ring.Average(s => s.ZM);
                var radii = ring.Select(s => Math.Sqrt(Math.Pow(s.RectM.Centre.Y - middleY, 2) + Math.Pow(s.ZM - middleZ, 2))).ToList();
                Assert.That(radii.Max() - radii.Min(), Is.LessThan(1e-6), $"{name}: one radius");
                Assert.That(radii[0], Is.GreaterThan(0), name);
                Assert.That(ring.Max(s => s.ZM), Is.EqualTo(radii[0]).Within(1e-6), $"{name}: one at the top");
                Assert.That(ring.Select(s => s.RectM.Centre.X).Distinct().Count(), Is.EqualTo(1), $"{name}: one station");
                rings++;
            }
            Assert.That(design.ValidateLayout(data).Errors, Is.Empty, name);

            var copy = design.Clone(design.LayoutFaction!);
            copy.LayoutStyleOverrides = new LayoutStyle { Id = ShipDesignLayout.StyleFor(design).Id, Scope = LayoutStyleScope.Design, EnginesSideBySide = true };
            var row = copy.Relayout(data);
            foreach (var cluster in engines)
            {
                var placed = cluster.Select(s => row.Find(s.SlotId)!).OrderBy(s => s.RectM.Centre.Y).ToList();
                Assert.That(placed.All(s => s.ZM == 0), $"{name}: side by side, on the axis's level");
                for (int k = 0; k + 1 < placed.Count; k++)
                    Assert.That(placed[k].RectM.MaxY, Is.LessThanOrEqualTo(placed[k + 1].RectM.MinY + 1e-6), $"{name}: in one row");
            }
            Assert.That(copy.ValidateLayout(data).Errors, Is.Empty, $"{name} side by side");
        }
        Assert.That(rings, Is.GreaterThan(0), "the Expanse warships' engine clusters");
    }

    /// <summary>
    /// Designer-fixes item 4: only identical copies of a part stack as decks; two different parts inside the hull never stand one
    /// over the other (they go one after another along the spine). And a stack moves as one: dragging its bottom part (MoveSlot,
    /// as the designer's drag and arrow keys do) takes the copies on its decks with it, even when its mirror twin is left behind.
    /// </summary>
    [Test]
    public void OnlyIdenticalCopiesStack_AndAStackMovesAsOne()
    {
        int stacks = 0;
        foreach (var (scenario, design, data) in _designs)
        {
            var layout = design.GetOrCreateLayout(data)!;
            var inside = layout.Slots.Where(s => s.Side == SlotSide.Inside).ToList();
            foreach (var a in inside)
                foreach (var b in inside.Where(b => string.CompareOrdinal(a.SlotId, b.SlotId) < 0 && a.RectM.OverlapArea(b.RectM) > 1e-6))
                    Assert.That(b.ComponentDesignId, Is.EqualTo(a.ComponentDesignId),
                        $"{scenario} {design.Name}: {a.SlotId} and {b.SlotId} stand one over the other");

            var stack = inside.GroupBy(s => (s.ComponentDesignId, s.RectM.Centre)).FirstOrDefault(g => g.Count() > 1)?.ToList();
            if (stack == null)
                continue;
            var copy = design.Clone(design.LayoutFaction!);
            var bottom = stack[0];
            double x = bottom.RectM.Centre.X - 1.5, y = bottom.RectM.Centre.Y;
            Assert.That(ShipDesignLayout.MoveSlot(copy, bottom.SlotId, null, x, y), Is.True);
            foreach (var deck in stack)
            {
                var moved = copy.Layout!.Find(deck.SlotId)!;
                Assert.That(moved.RectM.Centre.X, Is.EqualTo(x).Within(1e-9), $"{scenario} {design.Name} {deck.SlotId} moves with its stack");
                Assert.That(moved.ZM, Is.EqualTo(deck.ZM).Within(1e-9), "keeps its deck");
            }
            stacks++;
        }
        Assert.That(stacks, Is.GreaterThan(0));
    }

    /// <summary>
    /// Designer-fixes item 6: a passive sensor's aperture is a parabolic dish, not a flat disc. Its solid is a cylinder marked as a
    /// dish, and drawn it is a bowl: on the axis at its aft end (the vertex), as wide as the solid at its fore end (the rim).
    /// </summary>
    [Test]
    public void APassiveSensorsAperture_IsAParabolicDish()
    {
        int dishes = 0;
        foreach (var (scenario, design, data) in _designs)
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            var layout = design.GetOrCreateLayout(data)!;
            foreach (var pieces in scene.Geometry3D!.Modules.Where(m => m.ZoneId == "aperture" && m.Solid != null).GroupBy(m => m.SlotId))
            {
                if (PartOf(design, layout.Find(pieces.Key)!).TemplateID != "passive-sensor")
                    continue;
                // The dish is cut where its materials change; its pieces together make the bowl.
                var solid = pieces.First().Solid!;
                Assert.That(solid.Dish && solid.Form == SolidForm.Cylinder, $"{scenario} {design.Name}: the aperture is not a dish");
                var tris = new List<SolidMeshes.SolidTri>();
                foreach (var piece in pieces)
                    SolidMeshes.Tessellate(new ReplaySolid3D(piece.Solid!, piece.SpanFrom, piece.SpanTo, null, false), 0, tris, new());
                var axis = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3((float)solid.AxisM.X, (float)solid.AxisM.Y, 0));
                var centre = new System.Numerics.Vector3((float)solid.CenterM.X, (float)solid.CenterM.Y, (float)solid.CenterM.Z);
                var points = tris.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                float Along(System.Numerics.Vector3 p) => System.Numerics.Vector3.Dot(p - centre, axis);
                float Off(System.Numerics.Vector3 p) => (p - centre - axis * Along(p)).Length();
                float aftEnd = points.Min(Along), half = (float)solid.LengthM / 2;
                Assert.That(aftEnd, Is.EqualTo(-half).Within(half * 0.01));
                Assert.That(points.Where(p => Along(p) < aftEnd + half * 0.01).Max(Off), Is.LessThan(1e-3), "the vertex is on the axis");
                Assert.That(points.Max(Off), Is.EqualTo(solid.WidthM / 2).Within(0.02 * solid.WidthM), "the rim is the solid's width");
                dishes++;
            }
        }
        Assert.That(dishes, Is.GreaterThan(0));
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

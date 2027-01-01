using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job designer-3d: the designers' view-only 3D views, the placement snap buttons, radial stacking, structural supports, the
/// warp ring, weapon placement and the EMaser sphere, on the Warp Tech start's stock designs.
/// </summary>
[TestFixture]
[NonParallelizable]
public class Designer3DTests
{
    Game _game = null!;
    Entity _faction = null!;
    FactionInfoDB _info = null!;
    ModDataStore _store = null!;

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        _store = _game.StartingGameData;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
    }

    ShipDesign Stock(string name) => _info.ShipDesigns.Values.Single(d => d.Name == name);

    /// <summary>Item 4: a design's scene, before any ship is built, becomes a 3D model: a lofted hull and each part as its solids.</summary>
    [TestCase("Tanker")]
    [TestCase("Sanctum Adroit Gunship")]
    public void ADesign_BecomesA3DModel_HullAndEveryPartsSolids(string name)
    {
        var design = Stock(name);
        var scene = ShipSceneBuilder.BuildForDesign(design, _store);
        Assert.That(scene, Is.Not.Null);
        var model = DesignModel3D.From(scene!);
        var slots = design.GetOrCreateLayout(_store)!.Slots.Select(s => s.SlotId).ToHashSet();
        Assert.That(model.Modules.Select(m => m.SlotId).ToHashSet(), Is.SupersetOf(slots), "every laid-out part is in the model");
        Assert.That(model.Modules.Where(m => slots.Contains(m.SlotId)).All(m => m.Solids is { Count: > 0 }), Is.True, "each part is drawn as its own solids");
        Assert.That(model.Plates, Has.Count.GreaterThan(32), "the hull is lofted");
        Assert.That(model.Plates.All(p => p.A < model.Vertices.Count && p.B < model.Vertices.Count && p.C < model.Vertices.Count), Is.True);
        var (min, max) = XRayRenderer.Bounds(model);
        Assert.That(max.X - min.X, Is.EqualTo(model.LengthM).Within(model.LengthM * 0.25 + 1), "the model is the ship's length");
        // Outward normals: a broadside plate's normal points away from the centreline.
        var plate = model.Plates.First(p => p.Zone == "Broadside");
        var a = model.Vertices[plate.A];
        Assert.That(plate.Normal.Y * a.Y + plate.Normal.Z * a.Z, Is.GreaterThan(0), "the hull's normals point out");
    }

    ShipDesign Copy(string name) => Stock(name).Clone(_info);

    /// <summary>
    /// Item 5: Fore/Aft jump a part to the next obvious spot against another part (just in front, front edges in line, centres in
    /// line, back edges in line, just behind) or the hull's middle; it is pinned there.
    /// </summary>
    [Test]
    public void SnapAlong_StepsThroughTheSpotsAgainstOtherParts_AndPins()
    {
        var design = Copy("Tanker");
        var layout = design.Layout!;
        var part = layout.Slots.Where(s => s.Side == SlotSide.Inside).OrderBy(s => s.RectM.Centre.X).First();
        var stack = ShipDesignLayout.StackOf(layout, part.SlotId);
        var neighbour = layout.Slots.Where(s => !stack.Contains(s.SlotId) && s.Side == SlotSide.Inside).OrderBy(s => s.RectM.Centre.X).First();
        var stops = ShipDesignLayout.AlongStops(design, layout, part.SlotId);
        double half = part.RectM.Length / 2;
        double gap = ShipDesignLayout.StyleFor(design).BulkheadGapM;
        foreach (double expected in new[] { neighbour.RectM.MaxX + gap + half, neighbour.RectM.MaxX - half, neighbour.RectM.Centre.X, neighbour.RectM.MinX + half, neighbour.RectM.MinX - gap - half })
            Assert.That(stops, Has.Some.EqualTo(expected).Within(ShipDesignLayout.SnapStepToleranceM));
        Assert.That(stops, Is.Ordered);

        double x0 = part.RectM.Centre.X;
        double next = stops.First(s => s > x0 + ShipDesignLayout.SnapStepToleranceM);
        Assert.That(ShipDesignLayout.SnapAlong(design, part.SlotId, fore: true, _store), Is.True);
        var moved = design.Layout!.Find(part.SlotId)!;
        Assert.That(moved.RectM.Centre.X, Is.EqualTo(next).Within(1e-9));
        Assert.That(moved.RectM.Centre.Y, Is.EqualTo(part.RectM.Centre.Y).Within(1e-9), "Fore/Aft keep the distance from the centreline");
        Assert.That(moved.Pinned, Is.True);
        Assert.That(ShipDesignLayout.SnapAlong(design, part.SlotId, fore: false, _store), Is.True);
        Assert.That(design.Layout!.Find(part.SlotId)!.RectM.Centre.X, Is.LessThan(next));
    }

    /// <summary>
    /// designer-fixes item 7: a stacked part (copies of one component in one row at one station, which stand round the axis in 3D)
    /// moves fore and aft with the Fore/Aft snap as one unit, each copy keeping its place across the ship; its stack-mates are no
    /// stops for it. With Shift (mirror off) the copies standing on its decks (its spot of the plan) still go with it, always
    /// (designer-fixes item 4); copies beside it stay.
    /// </summary>
    [Test]
    public void SnapAlong_MovesAStackAsOneUnit()
    {
        var design = Copy("Sanctum Adroit Gunship");
        var layout = design.Layout!;
        var part = layout.Slots.First(s => s.ComponentDesignId == "default-design-crew-quarters-1");
        var stack = ShipDesignLayout.StackOf(layout, part.SlotId);
        Assert.That(stack, Has.Count.EqualTo(3), "the Gunship's three one-man bunks at one station");
        var before = stack.ToDictionary(id => id, id => layout.Find(id)!.RectM.Centre);
        var stops = ShipDesignLayout.AlongStops(design, layout, part.SlotId);
        double x0 = part.RectM.Centre.X;
        double next = stops.First(s => s > x0 + ShipDesignLayout.SnapStepToleranceM);

        Assert.That(ShipDesignLayout.SnapAlong(design, part.SlotId, fore: true, _store), Is.True);
        // Ship designer 1222b (beads on a string): it stops at the next stop or against the next part ahead, whichever is nearer.
        next = Math.Min(next, design.Layout!.Find(part.SlotId)!.RectM.Centre.X);
        Assert.That(next, Is.GreaterThan(x0 + ShipDesignLayout.SnapStepToleranceM), "it moved fore");
        foreach (var id in stack)
        {
            var moved = design.Layout!.Find(id)!;
            Assert.That(moved.RectM.Centre.X, Is.EqualTo(next).Within(1e-9), id + " moves with the stack");
            Assert.That(moved.RectM.Centre.Y, Is.EqualTo(before[id].Y).Within(1e-9), id + " keeps its place across the ship");
            Assert.That(moved.Pinned, Is.True);
        }
        Assert.That(ShipDesignLayout.StackOf(design.Layout!, part.SlotId), Is.EquivalentTo(stack), "still one stack");

        var spot = design.Layout!.Find(part.SlotId)!.RectM.Centre;
        var decks = stack.Where(id => id != part.SlotId && (design.Layout!.Find(id)!.RectM.Centre - spot).Length < 1e-6).ToList();
        var beside = stack.Where(id => id != part.SlotId && !decks.Contains(id)).ToList();
        Assert.That(decks, Is.Not.Empty, "the bunks stand on one another's decks");
        Assert.That(ShipDesignLayout.SnapAlong(design, part.SlotId, fore: true, _store, mirror: false), Is.True);
        double x1 = design.Layout!.Find(part.SlotId)!.RectM.Centre.X;
        Assert.That(x1, Is.GreaterThan(spot.X), "Shift: it moves");
        foreach (var id in decks)
            Assert.That(design.Layout!.Find(id)!.RectM.Centre.X, Is.EqualTo(x1).Within(1e-9), id + ": a stack always moves as one");
        foreach (var id in beside)
            Assert.That(design.Layout!.Find(id)!.RectM.Centre.X, Is.EqualTo(spot.X).Within(1e-9), id + ": Shift, a copy beside it stays");
    }

    /// <summary>
    /// Item 5: In/Out jump a part to the next obvious distance from the centreline: on it, touching it, outer edges in line with a
    /// part alongside, against a part alongside, the armour line the rest would give. A mirrored pair moves together.
    /// </summary>
    [Test]
    public void SnapAcross_StepsOutAndBackIn_AndAPairStaysMirrored()
    {
        var design = Copy("Sanctum Adroit Gunship");
        var layout = design.Layout!;
        // The first in list order (slot ids no longer follow the rows, designer overhaul phase 4).
        var lone = ShipDesignLayout.SlotInputs(design, _store).Select(i => layout.Find(i.SlotId)!).First(s => s.Side == SlotSide.Inside && Math.Abs(s.RectM.Centre.Y) < 1e-6 && ShipDesignLayout.MirrorTwinOf(layout, s.SlotId) == null);
        var stops = ShipDesignLayout.AcrossStops(design, layout, lone.SlotId, _store);
        Assert.That(stops[0], Is.EqualTo(0), "on the centreline");
        Assert.That(stops, Has.Some.EqualTo(lone.RectM.Width / 2).Within(1e-9), "inner edge on the centreline");
        Assert.That(stops.Count, Is.GreaterThanOrEqualTo(4));

        Assert.That(ShipDesignLayout.SnapAcross(design, lone.SlotId, outward: true, _store), Is.True);
        double y1 = design.Layout!.Find(lone.SlotId)!.RectM.Centre.Y;
        Assert.That(y1, Is.EqualTo(stops.First(s => s > ShipDesignLayout.SnapStepToleranceM)).Within(1e-9), "on the centreline goes to port");
        // Back in, a stop at a time (the rest laid out again round it can offer stops between), until it is on the centreline.
        Assert.That(ShipDesignLayout.SnapAcross(design, lone.SlotId, outward: false, _store), Is.True);
        Assert.That(Math.Abs(design.Layout!.Find(lone.SlotId)!.RectM.Centre.Y), Is.LessThan(y1 - ShipDesignLayout.SnapStepToleranceM), "it steps in");
        int steps = 0;
        while (ShipDesignLayout.SnapAcross(design, lone.SlotId, outward: false, _store))
            Assert.That(++steps, Is.LessThan(10), "it gets there");
        Assert.That(design.Layout!.Find(lone.SlotId)!.RectM.Centre.Y, Is.EqualTo(0).Within(1e-9), "back in onto the centreline, nothing further in");

        var pairs = design.Layout!.Slots.Where(s => s.RectM.Centre.Y > 1e-3 && ShipDesignLayout.MirrorTwinOf(design.Layout, s.SlotId) != null).ToList();
        if (pairs.Count == 0)
            Assert.Inconclusive("no mirrored pair on this design");
        // The first pair with a stop further out (one already at the armour has none).
        var port = pairs.FirstOrDefault(p => ShipDesignLayout.SnapAcross(design, p.SlotId, outward: true, _store));
        if (port == null)
            Assert.Inconclusive("no mirrored pair with room further out on this design");
        string twin = ShipDesignLayout.MirrorTwinOf(design.Layout!, port!.SlotId)!;
        var a = design.Layout!.Find(port.SlotId)!;
        var b = design.Layout.Find(twin)!;
        Assert.That(b.RectM.Centre.Y, Is.EqualTo(-a.RectM.Centre.Y).Within(1e-9));
        Assert.That(b.RectM.Centre.X, Is.EqualTo(a.RectM.Centre.X).Within(1e-9));
    }

    /// <summary>
    /// Item 6, job component-shapes: the copies of one row (the Gunship's three crew-quarters-1, its four 330 warp drives) stack in
    /// decks: copies at one spot in the plan stand one above another (distinct ZM, their own heights apart), each at its own size,
    /// holding its own volume, and in 3D its solids sit at its deck's height, no part of it outside the hull's diameter.
    /// </summary>
    [TestCase("default-design-crew-quarters-1", 3)]
    [TestCase("default-design-alcubierre-330", 4)]
    public void StackedCopies_StandInDecks_EachAtItsOwnSize(string designId, int count)
    {
        var design = Stock("Sanctum Adroit Gunship");
        var layout = design.GetOrCreateLayout(_store)!;
        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        var slots = layout.Slots.Where(s => s.ComponentDesignId == designId).ToList();
        Assert.That(slots, Has.Count.EqualTo(count));
        var part = design.Components.Single(c => c.design.UniqueID == designId).design;
        var own = ShipDesignLayout.OwnSizeOf(part, _store);
        foreach (var slot in slots)
        {
            Assert.That(Math.Max(slot.RectM.Length, slot.RectM.Width), Is.EqualTo(Math.Max(own.LengthM, own.WidthM)).Within(1e-6), slot.SlotId + " at its own length");
            Assert.That(slot.HeightM, Is.EqualTo(own.HeightM).Within(1e-6), slot.SlotId + " at its own height");
        }
        var decks = slots.GroupBy(s => (Math.Round(s.RectM.Centre.X, 3), Math.Round(s.RectM.Centre.Y, 3))).ToList();
        Assert.That(decks.Any(d => d.Count() > 1), Is.True, "some copies share a spot, one above another");
        foreach (var deck in decks)
        {
            var z = deck.OrderBy(s => s.ZM).ToList();
            for (int k = 1; k < z.Count; k++)
                Assert.That(z[k].ZM - z[k - 1].ZM, Is.GreaterThanOrEqualTo((z[k].HeightM + z[k - 1].HeightM) / 2 - 1e-6), $"{z[k].SlotId} stands above {z[k - 1].SlotId}");
        }
        double radius = scene.Hull!.DiameterM / 2;
        foreach (var slot in slots)
        {
            var solids = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId && m.ZoneId is not ("warp-ring" or "warp-spoke") && m.Solid != null)
                .GroupBy(m => m.ZoneId).Select(g => g.First().Solid!).ToList();
            Assert.That(solids, Is.Not.Empty);
            double z0 = solids.Min(x => x.CenterM.Z - x.HeightM / 2), z1 = solids.Max(x => x.CenterM.Z + x.HeightM / 2);
            Assert.That((z0 + z1) / 2, Is.EqualTo(slot.ZM).Within(1e-6), slot.SlotId + " at its deck");
            Assert.That(Math.Max(Math.Abs(z0), Math.Abs(z1)), Is.LessThanOrEqualTo(radius + 1e-9), slot.SlotId + " inside the hull's diameter");
            // Every block of it, the warp ring's beads and spokes too.
            double held = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId).Sum(m => m.VolumeM3 ?? 0);
            Assert.That(held, Is.EqualTo(Math.Max(ShipDesignLayout.MinSlotVolumeM3, part.VolumePerUnit)).Within(1e-6 * part.VolumePerUnit),
                slot.SlotId + " holds its design volume");
        }
    }

    /// <summary>
    /// Item 7: every part inside the hull rests on a support of four struts across the gap to the part aft of it; the struts are light
    /// (a few per cent of the ship at most), part of the design's mass, and in the damage scene as structure: plan strips, a module
    /// and four cylinders along the ship.
    /// </summary>
    [TestCase("Sanctum Adroit Gunship")]
    [TestCase("Freighter")]
    public void Supports_HoldTheParts_AreLight_AndAreInTheMassAndTheScene(string name)
    {
        var design = Stock(name);
        var layout = design.GetOrCreateLayout(_store)!;
        var supports = ShipSupports.Of(design, layout, _info.Data, _store);
        Assert.That(supports, Is.Not.Empty);
        Assert.That(design.SupportMassKg, Is.EqualTo(supports.Sum(s => s.MassKg)).Within(1e-6));
        Assert.That(design.SupportMassKg / design.MassPerUnit, Is.GreaterThan(0.0005).And.LessThan(0.05), "light but not nothing");
        var slots = layout.Slots.ToDictionary(s => s.SlotId);
        foreach (var s in supports)
        {
            // Designer-fixes-1218 item 4: a part outside the armour is held too, unless mounted on another part; a part inside never
            // stands on one outside.
            Assert.That(slots[s.ForeSlotId].MountedOnSlotId, Is.Null);
            // Ship designer 1222b: a ring's hub stands on its axis (no part aft), and a part may rest on a hub (a support, not a slot).
            bool onPart = s.AftSlotId != null && !ShipSupports.IsSupportSlot(s.AftSlotId);
            if (onPart && slots[s.ForeSlotId].Side != SlotSide.Outside)
                Assert.That(slots[s.AftSlotId!].Side, Is.Not.EqualTo(SlotSide.Outside));
            if (!s.Radial && onPart)
                Assert.That(slots[s.AftSlotId!].RectM.MaxX, Is.LessThanOrEqualTo(slots[s.ForeSlotId].RectM.MinX + 1e-6), "it stands on a part aft of it");
            Assert.That(s.StrutDiameterM, Is.GreaterThanOrEqualTo(ShipSupports.MinStrutDiameterM - 1e-9));
            Assert.That(s.LoadKg, Is.GreaterThanOrEqualTo(design.Components.Min(c => c.design.MassPerUnit)));
        }

        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        foreach (var s in supports)
        {
            Assert.That(scene.Slices[0].Blocks.Where(b => b.SlotId == s.Id).Select(b => b.Contents), Is.EqualTo(new[] { BlockContents.Structure, BlockContents.Structure }));
            Assert.That(scene.Slices[0].Blocks.Where(b => b.SlotId == s.Id).Sum(b => b.MassKg), Is.EqualTo(s.MassKg).Within(1e-6));
            Assert.That(scene.Modules!.Single(m => m.SlotId == s.Id).Role, Is.EqualTo(ModuleRole.Structure));
            var struts = scene.Geometry3D!.Modules.Where(v => v.SlotId == s.Id).ToList();
            Assert.That(struts, Has.Count.EqualTo(ShipSupports.StrutsPerSupport));
            Assert.That(struts.All(v => v.Solid!.Form == SolidForm.Cylinder
                                        && (s.Spoke != null ? v.Solid.AxisM.X == 0 : s.Radial ? v.Solid.AxisM.Y == 1 : v.Solid.AxisM.X == 1)), Is.True,
                "struts run along the ship (across it, a radial support's; in the ring's section, a ring spoke's)");
        }
    }

    /// <summary>Item 7: the support material is chosen like armour: it sets their mass, and its resource is in the design's cost.</summary>
    [Test]
    public void SupportMaterial_SetsTheirMass_AndIsInTheCost()
    {
        var design = Copy("Sanctum Adroit Gunship");
        design.Recalculate(_info);
        double aluminium = design.SupportMassKg;
        long massWithAluminium = design.MassPerUnit;
        Assert.That(design.MaterialCosts.ContainsKey("aluminium"), Is.True);

        design.SupportMaterialId = "stainless-steel-armor";
        design.Recalculate(_info);
        Assert.That(design.SupportMassKg, Is.GreaterThan(aluminium), "steel struts are heavier than aluminium ones");
        Assert.That(design.MassPerUnit - massWithAluminium, Is.EqualTo((long)Math.Round(design.SupportMassKg) - (long)Math.Round(aluminium)).Within(1));
        Assert.That(design.MaterialCosts.ContainsKey("stainless-steel"), Is.True);
        Assert.That(design.Clone(_info).SupportMaterialId, Is.EqualTo("stainless-steel-armor"));
    }

    /// <summary>Item 7: a hit on a support is kept on the ship with the armour plates' damage; no part is lost by it.</summary>
    [Test]
    public void ASupportsDamage_IsKeptWithTheArmourPlates()
    {
        var planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        var ship = ShipFactory.CreateShip(Stock("Sanctum Adroit Gunship"), _faction, planet, "Support Damage Test");
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        int parts = componentInstancesDB.AllComponents.Count;
        var scene = ShipSceneBuilder.Build(ship);
        string support = scene.Modules!.First(m => ShipSupports.IsSupportSlot(m.SlotId)).SlotId;

        DamageResultApplier.Apply(ship, new DamageResult(DamageStatus.Completed, "test",
            new[] { new ComponentDamage(support, 1f, 0.4f, false) }, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));

        Assert.That(ShipArmor.GetArmorPlateHealth(ship, support), Is.EqualTo(0.4f));
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(shipComponentInstancesDB.AllComponents, Has.Count.EqualTo(parts));
        ShipFactory.DestroyShip(ship);
    }

    /// <summary>
    /// Item 8: a warp drive has a big ring round the ship's axis, outside the hull, bigger for a bigger drive; it holds a quarter of
    /// the drive's volume, so the drive's solids still hold its design volume. Copies at one station stand in a row of rings.
    /// </summary>
    [Test]
    public void AWarpDrive_HasARingRoundTheShip_ThatGrowsWithTheDrive()
    {
        var design = Stock("Sanctum Adroit Gunship");
        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        var drives = scene.Modules!.Where(m => m.Role == ModuleRole.WarpDrive).ToList();
        Assert.That(drives, Is.Not.Empty);
        double hullRadius = scene.Hull!.Stations.Max(st => Math.Max(st.HalfWidthM, st.HalfHeightM));
        var ringXs = new System.Collections.Generic.List<double>();
        foreach (var drive in drives)
        {
            var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == drive.SlotId).ToList();
            var ring = solids.Where(v => v.ZoneId == "warp-ring").ToList();
            Assert.That(ring, Has.Count.GreaterThanOrEqualTo(12), drive.Name);
            double radius = Math.Sqrt(ring[0].CenterM.Y * ring[0].CenterM.Y + ring[0].CenterM.Z * ring[0].CenterM.Z);
            Assert.That(ring.All(v => Math.Abs(Math.Sqrt(v.CenterM.Y * v.CenterM.Y + v.CenterM.Z * v.CenterM.Z) - radius) < 1e-6), Is.True, "a ring round the axis");
            Assert.That(radius, Is.GreaterThan(hullRadius), "outside the hull");
            var spokes = solids.Where(v => v.ZoneId == "warp-spoke").ToList();
            Assert.That(ring.Concat(spokes).Sum(v => v.Solid!.VolumeM3), Is.EqualTo(ShipSceneBuilder.WarpRingShare * solids.Select(v => v.Solid!).Distinct().Sum(x => x.VolumeM3)).Within(1e-6 * drive.VolumeM3 + 1e-9),
                "the ring and its spokes hold the share");
            ringXs.Add(ring[0].CenterM.X);
        }
        Assert.That(ringXs, Is.Unique, "copies' rings stand in a row");

        // A bigger drive: a bigger ring.
        var small = _info.ComponentDesigns.Values.Where(c => DamageRoles.All(c).Contains(ModuleRole.WarpDrive)).OrderBy(c => c.VolumePerUnit).First();
        var big = _info.ComponentDesigns.Values.Where(c => DamageRoles.All(c).Contains(ModuleRole.WarpDrive)).OrderBy(c => c.VolumePerUnit).Last();
        Assume.That(big.VolumePerUnit, Is.GreaterThan(small.VolumePerUnit));
        double RingRadius(Pulsar4X.Components.ComponentDesign drive)
        {
            var copy = Copy("Sanctum Adroit Gunship");
            copy.Components = copy.Components.Select(c => DamageRoles.All(c.design).Contains(ModuleRole.WarpDrive) ? (design: drive, count: 1) : c).ToList();
            copy.Recalculate(_info);
            var bead = ShipSceneBuilder.BuildForDesign(copy, _store)!.Geometry3D!.Modules.First(v => v.ZoneId == "warp-ring");
            return Math.Sqrt(bead.CenterM.Y * bead.CenterM.Y + bead.CenterM.Z * bead.CenterM.Z);
        }
        Assert.That(RingRadius(big), Is.GreaterThan(RingRadius(small)));
    }

    /// <summary>
    /// designer-fixes item 4: a support's struts join the two parts in 3D: each lies within the section the part it holds and the
    /// part it stands on share (after radial stacking), across the gap between them; and the struts are drawn in their own colour.
    /// </summary>
    [TestCase("Cargo Courier")]
    [TestCase("Tanker")]
    public void ASupportsStruts_JoinTheTwoParts_In3D(string name)
    {
        var design = Stock(name);
        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        var supports = ShipSupports.Of(design, design.Layout, _info.Data, _store);
        Assert.That(supports, Is.Not.Empty);
        (double MinY, double MaxY, double MinZ, double MaxZ) Section(string slot)
        {
            var own = scene.Geometry3D!.Modules.Where(v => v.SlotId == slot && v.ZoneId is not ("warp-ring" or "warp-spoke")).ToList();
            return (own.Min(v => v.CenterM.Y - v.HalfExtentsM.Y), own.Max(v => v.CenterM.Y + v.HalfExtentsM.Y),
                own.Min(v => v.CenterM.Z - v.HalfExtentsM.Z), own.Max(v => v.CenterM.Z + v.HalfExtentsM.Z));
        }
        int joined = 0;
        // Radial ones: TurretSupports_RunInTowardTheCentreline; a ring's hub and what rests on it: RadialRingStructureTests.
        var along = supports.Where(s => !s.Radial && s.AftSlotId != null && !ShipSupports.IsSupportSlot(s.AftSlotId)).ToList();
        foreach (var support in along)
        {
            var struts = scene.Geometry3D!.Modules.Where(v => v.SlotId == support.Id).ToList();
            Assert.That(struts, Has.Count.EqualTo(ShipSupports.StrutsPerSupport));
            var fore = Section(support.ForeSlotId);
            var aft = Section(support.AftSlotId!);
            double y0 = Math.Max(fore.MinY, aft.MinY), y1 = Math.Min(fore.MaxY, aft.MaxY), z0 = Math.Max(fore.MinZ, aft.MinZ), z1 = Math.Min(fore.MaxZ, aft.MaxZ);
            if (y1 - y0 < 2 * support.StrutDiameterM || z1 - z0 < 2 * support.StrutDiameterM)
                continue; // the two share no section in 3D: the struts stand as in the plan
            joined++;
            foreach (var strut in struts)
            {
                Assert.That(strut.CenterM.Y - strut.HalfExtentsM.Y, Is.GreaterThanOrEqualTo(y0 - 1e-9));
                Assert.That(strut.CenterM.Y + strut.HalfExtentsM.Y, Is.LessThanOrEqualTo(y1 + 1e-9));
                Assert.That(strut.CenterM.Z - strut.HalfExtentsM.Z, Is.GreaterThanOrEqualTo(z0 - 1e-9));
                Assert.That(strut.CenterM.Z + strut.HalfExtentsM.Z, Is.LessThanOrEqualTo(z1 + 1e-9));
                Assert.That(strut.CenterM.X, Is.EqualTo(support.PlanRect.Centre.X).Within(1e-9), "across the gap");
            }
        }
        Assert.That(joined, Is.GreaterThan(along.Count / 2), "most supports join parts that share a section");
        Assert.That(DesignModel3D.CategoryOf(ModuleRole.Structure), Is.EqualTo("Structure"));
        Assert.That(XRayRenderer.CategoryColour("Structure"), Is.Not.EqualTo(XRayRenderer.CategoryColour("Other")), "the struts have a colour of their own");
    }

    /// <summary>
    /// designer-fixes item 3: a part with room round it stands about as wide as it is tall in 3D, not as a full-height column: in the
    /// Cargo Courier the sensor, the battery, the reactor, the engine and the one-man bunk are each no taller than TallRatio times
    /// their width, and still hold their design volume (the scene's volume test checks every part).
    /// </summary>
    [TestCase("default-design-passive-sensor-s50")]
    [TestCase("default-design-battery-2t")]
    [TestCase("default-design-reactor-6t")]
    [TestCase("default-design-rs-25")]
    [TestCase("default-design-crew-quarters-1")]
    public void APartWithRoom_IsNoFullHeightColumn(string designId)
    {
        var scene = ShipSceneBuilder.BuildForDesign(Stock("Cargo Courier"), _store)!;
        var slots = scene.Modules!.Where(m => m.DesignId == designId).Select(m => m.SlotId).ToList();
        Assert.That(slots, Is.Not.Empty);
        foreach (var slot in slots)
        {
            var own = scene.Geometry3D!.Modules.Where(v => v.SlotId == slot && v.ZoneId is not ("warp-ring" or "warp-spoke")).ToList();
            double w = own.Max(v => v.CenterM.Y + v.HalfExtentsM.Y) - own.Min(v => v.CenterM.Y - v.HalfExtentsM.Y);
            double h = own.Max(v => v.CenterM.Z + v.HalfExtentsM.Z) - own.Min(v => v.CenterM.Z - v.HalfExtentsM.Z);
            Assert.That(h, Is.LessThanOrEqualTo(1.25 * w * (1 + 1e-6)), $"{slot}: {w:0.00} m wide, {h:0.00} m tall");
            Assert.That(h, Is.LessThan(0.6 * scene.Hull!.DiameterM), $"{slot}: not the hull's full height");
        }
    }

    /// <summary>
    /// designer-fixes item 5: a warp ring has four spokes (port, top, starboard, bottom) from the ring in through the armour, and the
    /// designers' 3D views draw its loop of beads as one heavy machined band on four pylons (ship visuals 1224).
    /// </summary>
    [Test]
    public void AWarpRing_HasSpokesThroughTheArmour_AndIsDrawnAsAHeavyBandOnPylons()
    {
        var scene = ShipSceneBuilder.BuildForDesign(Stock("Cargo Courier"), _store)!;
        var drive = scene.Modules!.Single(m => m.Role == ModuleRole.WarpDrive);
        var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == drive.SlotId).ToList();
        var bead = solids.First(v => v.ZoneId == "warp-ring");
        double radius = Math.Sqrt(bead.CenterM.Y * bead.CenterM.Y + bead.CenterM.Z * bead.CenterM.Z);
        var spokes = solids.Where(v => v.ZoneId == "warp-spoke").ToList();
        Assert.That(spokes, Has.Count.EqualTo(4));
        var station = scene.Hull!.Stations.OrderBy(st => Math.Abs(st.XM - bead.CenterM.X)).First();
        foreach (var spoke in spokes)
        {
            bool across = Math.Abs(spoke.CenterM.Y) > Math.Abs(spoke.CenterM.Z);
            double centre = across ? Math.Abs(spoke.CenterM.Y) : Math.Abs(spoke.CenterM.Z);
            double half = across ? spoke.HalfExtentsM.Y : spoke.HalfExtentsM.Z;
            Assert.That(centre + half, Is.EqualTo(radius).Within(1e-6), "the spoke reaches the ring");
            Assert.That(centre - half, Is.LessThan(across ? station.HalfWidthM : station.HalfHeightM), "and goes in through the armour");
            Assert.That(spoke.Solid!.Form, Is.EqualTo(across ? SolidForm.Cylinder : SolidForm.Cuboid));
            Assert.That(spoke.MassKg, Is.GreaterThan(0));
        }

        var model = DesignModel3D.From(scene);
        var drawn = model.Modules.Single(m => m.SlotId == drive.SlotId).Solids!;
        var torus = drawn.Single(x => x.Solid.Form == SolidForm.Torus).Solid;
        double thick = torus.Section!.Max(p => p.X), broad = torus.LengthM / 2;
        Assert.That(torus.WidthM / 2 - thick, Is.EqualTo(radius).Within(1e-6), "the band runs through the beads' centres");
        Assert.That(thick / radius, Is.GreaterThanOrEqualTo(0.06), "heavy for its size");
        Assert.That(broad, Is.GreaterThan(thick));
        Assert.That(radius - thick, Is.GreaterThan(Math.Max(station.HalfWidthM, station.HalfHeightM)), "clear of the hull");
        // Each pylon: fins as thick as the band or so, unbroken from inside the hull to over the ring, and braced fore and aft.
        foreach (var (y, z) in ShipSceneBuilder.WarpSpokes)
        {
            var fins = drawn.Where(x => x.Solid.Form == SolidForm.Cuboid && Math.Abs(x.Solid.AxisM.Y - y) < 1e-9 && Math.Abs(x.Solid.AxisM.Z - z) < 1e-9
                                        && Math.Abs(x.Solid.CenterM.X - bead.CenterM.X) < 1e-9).Select(x => x.Solid).ToList();
            double Out(ZoneSolid3D s) => s.CenterM.Y * y + s.CenterM.Z * z;
            Assert.That(fins, Has.Count.EqualTo(3), $"pylon toward {y}, {z}: fin, root and saddle");
            Assert.That(fins.Min(s => Out(s) - s.LengthM / 2), Is.LessThan(y != 0 ? station.HalfWidthM : station.HalfHeightM), "rooted in the hull");
            Assert.That(fins.Max(s => Out(s) + s.LengthM / 2), Is.GreaterThan(radius + thick), "over the ring");
            Assert.That(fins.Min(s => Math.Min(s.WidthM, s.HeightM)), Is.GreaterThan(0.8 * thick));
            Assert.That(drawn.Count(x => x.Solid.Form == SolidForm.Cylinder && Math.Abs(x.Solid.AxisM.X) > 1e-3 && Math.Abs(x.Solid.AxisM.X) < 0.999 && Out(x.Solid) > 1e-6), Is.EqualTo(2), "braces");
        }
        Assert.That(drawn.Count(x => x.Solid.Form == SolidForm.Sphere), Is.EqualTo(solids.Count(v => v.ZoneId != "warp-ring" && v.Solid!.Form == SolidForm.Sphere)),
            "no bead drawn");
        var tris = new System.Collections.Generic.List<SolidMeshes.SolidTri>();
        SolidMeshes.Tessellate(drawn.Single(x => x.Solid.Form == SolidForm.Torus), 0, tris, new());
        Assert.That(tris, Has.Count.EqualTo(2 * SolidMeshes.TorusSegments * torus.Section!.Count));
        // Closed and facing out: its triangles, wound by their normals, hold the volume of the section swept round the ring.
        double held = tris.Sum(t =>
        {
            double six = System.Numerics.Vector3.Dot(t.A, System.Numerics.Vector3.Cross(t.B, t.C));
            return (System.Numerics.Vector3.Dot(System.Numerics.Vector3.Cross(t.B - t.A, t.C - t.A), t.Normal) < 0 ? -six : six) / 6;
        });
        double area = 0, moment = 0;
        for (int k = 0; k < torus.Section!.Count; k++)
        {
            var p = torus.Section[k];
            var q = torus.Section[(k + 1) % torus.Section.Count];
            double cross = p.X * q.Y - q.X * p.Y;
            area += cross / 2;
            moment += cross * (p.X + q.X) / 6;
        }
        Assert.That(area, Is.GreaterThan(0), "counter-clockwise");
        Assert.That(held, Is.EqualTo(2 * Math.PI * (radius * area + moment)).Within(1).Percent);
    }

    /// <summary>
    /// designer-fixes item 2: a click on a part only selects it. The plan editor, headless (ImGui with no renderer), is clicked
    /// (pressed and let go without moving) all over the Cargo Courier's plan, whose crew bunks sit off the 0.1 m grid; nothing
    /// moves. (The press used to snap the part's centre to the grid, and the release laid the ship out again round it.)
    /// </summary>
    [Test]
    public void ClickingParts_InThePlanEditor_MovesNothing()
    {
        var design = Copy("Cargo Courier");
        design.GetOrCreateLayout(_store);
        var before = design.Layout!;
        Assume.That(before.Slots.Any(s => ShipLayoutView.Snap(s.RectM.Centre.X) != s.RectM.Centre.X || ShipLayoutView.Snap(s.RectM.Centre.Y) != s.RectM.Centre.Y),
            Is.True, "some part sits off the grid");
        var editor = new ShipLayoutEditor();
        SDL3.SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL3.SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL3.SDL.Init(SDL3.SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL3.SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL3.SDL.CreateWindowAndRenderer("layout", 1400, 800, 0, out window, out renderer), Is.True, SDL3.SDL.GetError());
            context = ImGuiNET.ImGui.CreateContext();
            ImGuiNET.ImGui.SetCurrentContext(context);
            var io = ImGuiNET.ImGui.GetIO();
            io.DisplaySize = new System.Numerics.Vector2(1400, 800);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            bool edited = false;
            void Frame()
            {
                imgui.NewFrame();
                ImGuiNET.ImGui.NewFrame();
                ImGuiNET.ImGui.SetNextWindowPos(System.Numerics.Vector2.Zero);
                ImGuiNET.ImGui.SetNextWindowSize(io.DisplaySize);
                ImGuiNET.ImGui.Begin("layout", ImGuiNET.ImGuiWindowFlags.NoDecoration);
                edited |= editor.Display(design, _store, new System.Numerics.Vector2(1380, 780));
                ImGuiNET.ImGui.End();
                ImGuiNET.ImGui.Render();
                imgui.RenderDrawData(ImGuiNET.ImGui.GetDrawData());
            }
            Frame();
            // The plan canvas: below the toolbar, left of the layout check (and its snap buttons).
            for (float y = 60; y < 760; y += 60)
                for (float x = 20; x < 900; x += 60)
                {
                    io.AddMousePosEvent(x, y);
                    Frame();
                    io.AddMouseButtonEvent(0, true);
                    Frame();
                    io.AddMouseButtonEvent(0, false);
                    Frame();
                }
            Assert.That(edited, Is.False, "no click edited the layout");
            Assert.That(ShipDesignLayout.SamePlan(before, design.Layout!), Is.True, "every part where it was");
            Assert.That(design.Layout!.Slots.Any(s => s.Pinned), Is.False, "nothing pinned");
        }
        finally
        {
            if (context != IntPtr.Zero)
                ImGuiNET.ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL3.SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL3.SDL.DestroyWindow(window);
            SDL3.SDL.Quit();
        }
    }

    /// <summary>
    /// Ship visuals 1224: the livery editor under the designer's 3D Preview, headless as above: ticking a colour gives the class a
    /// livery of its own (shown in the preview's livery at once); under "Whole faction" the class is left alone and saving sends the command.
    /// </summary>
    [Test, NonParallelizable]
    public void TheLiveryEditor_PaintsTheClass_OrSavesTheFaction()
    {
        var design = Copy("Cargo Courier");
        design.GetOrCreateLayout(_store);
        var panel = new ShipLiveryPanel();
        var preview = new ShipLiveryPreview();
        var mainRenderer = typeof(SDL3Window).GetProperty(nameof(SDL3Window.MainRenderer))!;
        int faction = _faction.Id;
        var before = panel.Shown(design, _info, faction);
        Assert.That(before, Is.EqualTo(Pulsar4X.Client.Rendering.ShipLivery.Of(faction)));
        SDL3.SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL3.SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL3.SDL.Init(SDL3.SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL3.SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL3.SDL.CreateWindowAndRenderer("livery", 800, 600, 0, out window, out renderer), Is.True, SDL3.SDL.GetError());
            context = ImGuiNET.ImGui.CreateContext();
            ImGuiNET.ImGui.SetCurrentContext(context);
            var io = ImGuiNET.ImGui.GetIO();
            io.DisplaySize = new System.Numerics.Vector2(800, 600);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            Pulsar4X.Api.GameCommand? sent = null;
            bool dirty = false;
            const float top = 420;
            void Frame()
            {
                imgui.NewFrame();
                ImGuiNET.ImGui.NewFrame();
                ImGuiNET.ImGui.SetNextWindowPos(System.Numerics.Vector2.Zero);
                ImGuiNET.ImGui.SetNextWindowSize(io.DisplaySize);
                ImGuiNET.ImGui.Begin("livery", ImGuiNET.ImGuiWindowFlags.NoDecoration);
                preview.Display(design, _store, panel.Shown(design, _info, faction), new System.Numerics.Vector2(780, 400));
                ImGuiNET.ImGui.SetCursorPosY(top);
                dirty |= panel.Display(design, _info, faction, (command, onResult) => sent = command);
                ImGuiNET.ImGui.End();
                ImGuiNET.ImGui.Render();
                imgui.RenderDrawData(ImGuiNET.ImGui.GetDrawData());
            }
            void Click(float x, float y)
            {
                io.AddMousePosEvent(x, y);
                Frame();
                io.AddMouseButtonEvent(0, true);
                Frame();
                io.AddMouseButtonEvent(0, false);
                Frame();
            }
            Frame();
            Frame();
            Assert.That((design.Livery, dirty), Is.EqualTo(((Pulsar4X.Api.ShipLiverySpec?)null, false)), "drawing it chooses nothing");

            // Along the first row of parts until its tick box is met.
            float row = top + 1.5f * ImGuiNET.ImGui.GetFrameHeightWithSpacing(), tick = 0;
            for (float x = 60; x < 400 && design.Livery == null; x += 10)
                Click(tick = x, row);
            Assert.That(dirty, Is.True);
            Assert.That(design.Livery?.Primary, Is.Not.Null, "the hull has a colour of its own");
            Assert.That(panel.Shown(design, _info, faction).Primary, Is.EqualTo(ShipMapModels.HullColourOf(design.Armor.type)), "starting from the armour's");
            Click(tick, row);
            Assert.That(design.Livery, Is.Null, "unticked: the faction's again");

            // The other radio button, then the same tick box and Save.
            dirty = false;
            float radio = top + 0.5f * ImGuiNET.ImGui.GetFrameHeight();
            Click(ImGuiNET.ImGui.CalcTextSize("This class").X + 3 * ImGuiNET.ImGui.GetFrameHeight(), radio);
            Click(tick, row);
            Assert.That((design.Livery, dirty), Is.EqualTo(((Pulsar4X.Api.ShipLiverySpec?)null, false)), "the class is left alone");
            Assert.That(panel.Shown(design, _info, faction).Primary, Is.Not.Null, "the preview shows the draft");
            Assert.That(_info.ShipLivery, Is.Null, "which is not saved yet");
            for (float y = row; y < 600 && sent == null; y += 10)
                for (float x = 170; x < 330 && sent == null; x += 40)
                    if (panel.Shown(design, _info, faction).Primary != null)
                        Click(x, y);
            Assert.That(sent, Is.TypeOf<Pulsar4X.Api.SetFactionLiveryCommand>());

            // The picture itself, painted with the main window's renderer: red once the class is red.
            mainRenderer.SetValue(null, renderer);
            Pulsar4X.Client.Rendering.ShipTextureAtlas.Shared.Pixels(0);
            int RedPixels()
            {
                Frame();
                var surface = SDL3.SDL.RenderReadPixels(renderer, new SDL3.SDL.Rect { X = 10, Y = 40, W = 760, H = 360 });
                Assert.That(surface, Is.Not.EqualTo(IntPtr.Zero), SDL3.SDL.GetError());
                int red = 0;
                for (int y = 0; y < 360; y += 2)
                    for (int x = 0; x < 760; x += 2)
                        if (SDL3.SDL.ReadSurfacePixel(surface, x, y, out byte r, out byte g, out byte b, out _) && r > 40 && r > 3 * g && r > 3 * b)
                            red++;
                SDL3.SDL.DestroySurface(surface);
                return red;
            }
            int plain = RedPixels();
            design.Livery = new Pulsar4X.Api.ShipLiverySpec { Primary = "#C01010" };
            Assert.That(RedPixels(), Is.GreaterThan(plain + 500), "the preview is painted again in the class's colour");
        }
        finally
        {
            mainRenderer.SetValue(null, IntPtr.Zero);
            Pulsar4X.Client.Rendering.ShipTextureAtlas.Shared.Release();
            preview.Dispose();
            if (context != IntPtr.Zero)
                ImGuiNET.ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL3.SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL3.SDL.DestroyWindow(window);
            SDL3.SDL.Quit();
        }
    }

    /// <summary>
    /// designer-fixes: the Ob'enn Dropship's four warp drives once hung the scene build (a ring placed aft of another was, by
    /// rounding, still "touching" it, for ever). It builds, each drive's ring in its own place.
    /// </summary>
    [Test]
    public void FourWarpDrives_BuildWithoutHanging_EachRingInItsOwnPlace()
    {
        var design = Stock("Ob'enn Dropship");
        var build = System.Threading.Tasks.Task.Run(() => ShipSceneBuilder.BuildForDesign(design, _store));
        Assert.That(build.Wait(TimeSpan.FromSeconds(60)), Is.True, "the scene build finishes");
        var scene = build.Result!;
        var drives = scene.Modules!.Where(m => m.Role == ModuleRole.WarpDrive).ToList();
        Assert.That(drives, Has.Count.EqualTo(4));
        var ringXs = drives.Select(d => scene.Geometry3D!.Modules.First(v => v.SlotId == d.SlotId && v.ZoneId == "warp-ring").CenterM.X).ToList();
        Assert.That(ringXs, Is.Unique, "the rings stand in a row");
    }

    /// <summary>
    /// Item 9: the Component Designer's 3D view: a part alone, from the designer's live draft, becomes a model of its zones' solids
    /// at its own footprint, holding its volume (nothing caps it), framed by its solids.
    /// </summary>
    [TestCase("alcubierre-warp-drive")]
    [TestCase("conventional-engine")]
    public void AComponentBeingDesigned_BecomesA3DModel_OfItsZonesSolids(string templateId)
    {
        var template = _info.Data.ComponentTemplates[templateId];
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(template, _info.Data, factionTechDB);
        var draft = designer.Draft;
        var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out _);
        var footprint = ComponentDetailPreviewMath.FootprintOf(designer, template);
        var volumes = ShipSceneBuilder.BuildForComponent(draft, spec, footprint.LengthM, footprint.WidthM, _store);
        Assert.That(volumes, Is.Not.Empty);
        Assert.That(volumes.All(v => v.Solid != null), Is.True);
        double held = volumes.Select(v => v.Solid!).Distinct().Sum(x => x.VolumeM3);
        Assert.That(held, Is.EqualTo(draft.VolumePerUnit).Within(0.02 * draft.VolumePerUnit), "alone, nothing caps it");

        var model = DesignModel3D.FromPart(volumes, new SceneModule("preview", draft.UniqueID, template.Name, DamageRoles.Of(draft),
            draft.MassPerUnit, draft.VolumePerUnit, draft.CrewReq, ModuleMount.Internal, Array.Empty<ModuleRole>()));
        Assert.That(model.Modules.Single().Solids, Has.Count.EqualTo(volumes.Count));
        Assert.That(model.LengthM, Is.EqualTo(footprint.LengthM).Within(0.05 * footprint.LengthM));
        var (min, max) = XRayRenderer.Bounds(model);
        Assert.That(max.X - min.X, Is.GreaterThan(0), "framed by its solids though it has no hull");
    }

    /// <summary>
    /// Item 10: the colony window's Layout tab has a 3D view (the host's lifecycle draws it): the colony's site as the damage scene
    /// builds it, every installation piece a box on the ground.
    /// </summary>
    [Test]
    public void AColonysLayout_BecomesA3DModel_EveryPieceOnTheGround()
    {
        Assert.That(typeof(IColonySite3DView).IsAssignableFrom(typeof(GameLifecycle)), Is.True, "the host offers the 3D view");
        var colony = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID == _faction.Id);
        var site = Pulsar4X.Colonies.Impact.ColonySite3DBuilder.Build(colony);
        var model = ColonySite3DView.From(site);
        Assert.That(model.Modules, Has.Count.EqualTo(site.Cells.Sum(c => c.Pieces.Count)).And.Count.GreaterThan(0));
        Assert.That(model.Plates, Has.Count.EqualTo(2), "a square of ground");
        Assert.That(model.Modules.All(m => m.Max.Z > m.Min.Z), Is.True);
        var (min, max) = XRayRenderer.Bounds(model);
        Assert.That(max.X - min.X, Is.GreaterThanOrEqualTo((float)site.LengthM - 1e-3f), "the ground spans the site");
    }

    /// <summary>
    /// Item 12: the EMaser's turret is a true sphere: its zone is Round, so the resolved shape makes its box square (a circle in the
    /// plan) whatever the lens diameter, and in 3D it is a ball, not a stretched ellipsoid.
    /// </summary>
    [Test]
    public void TheEMaserTurret_IsATrueSphere()
    {
        var laser = _info.ComponentDesigns["default-design-laser-weapon"];
        var shape = ShipDesignLayout.ShapeOf(laser, _store);
        var turret = shape.Zones.Single(z => z.Id == "turret");
        Assert.That(turret.Round, Is.True);
        Assert.That(turret.W * shape.Envelope.Aspect, Is.EqualTo(turret.H).Within(1e-9), "square in the plan");

        var design = Stock("Sanctum Adroit Gunship");
        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        var balls = scene.Geometry3D!.Modules.Where(v => v.SlotId.EndsWith(":default-design-laser-weapon", StringComparison.Ordinal) && v.ZoneId == "turret")
            .Select(v => v.Solid!).ToList();
        Assert.That(balls, Is.Not.Empty);
        foreach (var ball in balls)
        {
            Assert.That(ball.Form, Is.EqualTo(SolidForm.Sphere));
            Assert.That(ball.WidthM, Is.EqualTo(ball.LengthM).Within(1e-6 * ball.LengthM));
            Assert.That(ball.HeightM, Is.EqualTo(ball.LengthM).Within(1e-6 * ball.LengthM), "a ball, not an ellipsoid");
        }

        // A bigger lens: a bigger ball, still round.
        var template = _info.Data.ComponentTemplates[laser.TemplateID!];
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionFactionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(template, _info.Data, factionFactionTechDB);
        var preview = ComponentDetailPreviewMath.ShapeFor(template, designer, out _).Zones.Single(z => z.Id == "turret");
        Assert.That(preview.W * template.Shape!.Envelope.Aspect, Is.EqualTo(preview.H).Within(1e-9), "round in the Component Designer too");
    }

    /// <summary>
    /// designer-fixes item 8: the sensors' and the point-defence turrets' balls are true balls, as the EMaser's is: their zones are
    /// Round, so square in the plan, and a stock ship's sensor (the Surveyor's gradiometer) stands in 3D as a ball. (The passive
    /// sensor's aperture is now a dish: ComponentShapeTests.APassiveSensorsAperture_IsAParabolicDish.)
    /// </summary>
    [TestCase("active-sensor", "aperture", null, null)]
    [TestCase("ciws-turret", "turret", null, null)]
    [TestCase("point-defence-mount", "turret", null, null)]
    [TestCase("gravitational-surveyor", "gradiometer", "Surveyor", "default-design-gravitational-surveyor")]
    public void SensorAndTurretBalls_AreRound(string templateId, string zoneId, string? ship, string? designId)
    {
        var template = _store.ComponentTemplates[templateId];
        Assert.That(template.Shape!.Zones.Single(z => z.Id == zoneId).Round, Is.True);
        var zone = ShapeDrives.Resolve(template.Shape, null).Zones.Single(z => z.Id == zoneId);
        Assert.That(zone.W * template.Shape.Envelope.Aspect, Is.EqualTo(zone.H).Within(1e-9), "square in the plan");
        // The Component Designer's 3D view, at a footprint flatter than the envelope (as a small sensor's is laid out).
        if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var draft = new ComponentDesigner(template, _info.Data, factionTechDB).Draft;
        var preview = ShipSceneBuilder.BuildForComponent(draft, ShapeDrives.Resolve(template.Shape, null), 0.2, 1.6, _store)
            .Where(v => v.ZoneId == zoneId).Select(v => v.Solid!).Distinct().ToList();
        Assert.That(preview, Is.Not.Empty);
        Assert.That(preview.All(b => Math.Abs(b.WidthM - b.LengthM) < 1e-6 * b.LengthM && Math.Abs(b.HeightM - b.LengthM) < 1e-6 * b.LengthM), Is.True,
            "a ball in the Component Designer too");
        if (ship == null)
            return;
        var scene = ShipSceneBuilder.BuildForDesign(Stock(ship), _store)!;
        var balls = scene.Geometry3D!.Modules.Where(v => v.SlotId.EndsWith(":" + designId, StringComparison.Ordinal) && v.ZoneId == zoneId)
            .Select(v => v.Solid!).Distinct().ToList();
        Assert.That(balls, Is.Not.Empty);
        foreach (var ball in balls)
        {
            Assert.That(ball.Form, Is.EqualTo(SolidForm.Sphere));
            Assert.That(ball.WidthM, Is.EqualTo(ball.LengthM).Within(1e-6 * ball.LengthM));
            Assert.That(ball.HeightM, Is.EqualTo(ball.LengthM).Within(1e-6 * ball.LengthM), "a ball, not an ellipsoid");
        }
    }

    /// <summary>
    /// designer-fixes item 6: a fuel tank's wall (and its contents) are domed cylinders (the basemod fuel tank's zones are Domed), and the
    /// 3D views draw each end as a rounded head that closes to a point on the axis; a plain cylinder keeps its flat ends.
    /// </summary>
    [Test]
    public void FuelTanks_HaveRoundedEnds()
    {
        var scene = ShipSceneBuilder.BuildForDesign(Stock("Freighter"), _store)!;
        var tank = scene.Geometry3D!.Modules.Where(v => v.SlotId.Contains("fuel-tank", StringComparison.Ordinal) && v.Solid != null).ToList();
        Assert.That(tank.Select(v => v.ZoneId), Has.Member("wall"), "an empty design's tank: its wall (the contents come with fuel)");
        Assert.That(tank.All(v => v.Solid!.Form == SolidForm.Cylinder && v.Solid.Domed), Is.True);

        foreach (bool domed in new[] { true, false })
        {
            var solid = new ZoneSolid3D(SolidForm.Cylinder, new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), 10, 4, 4, 100) { Domed = domed };
            var tris = new System.Collections.Generic.List<SolidMeshes.SolidTri>();
            SolidMeshes.Tessellate(new ReplaySolid3D(solid, 0, 1, null, false), 0, tris, new());
            var ends = tris.SelectMany(t => new[] { t.A, t.B, t.C }).Where(p => Math.Abs(Math.Abs(p.X) - 5) < 1e-4).ToList();
            double widest = ends.Max(p => Math.Sqrt(p.Y * p.Y + p.Z * p.Z));
            if (domed)
            {
                Assert.That(widest, Is.LessThan(1e-3), "a domed end closes to a point");
                // Half a unit (a quarter of the head's 1 m depth) in from the end, the head is already most of the way out.
                var near = tris.SelectMany(t => new[] { t.A, t.B, t.C }).Where(p => Math.Abs(p.X) > 4 && Math.Abs(p.X) < 5).ToList();
                Assert.That(near.Max(p => Math.Sqrt(p.Y * p.Y + p.Z * p.Z)), Is.LessThan(2 - 1e-3).And.GreaterThan(1.5));
            }
            else
                Assert.That(widest, Is.EqualTo(2).Within(1e-4), "a plain cylinder's end is flat");
        }
    }

    /// <summary>
    /// Jon's answer: a shuttlebay's doors cut through the armour. Each door's span on its side is a plate of its own, in the plan and
    /// in 3D (the edge stands in pieces either side; item 75: the closed door is armour); the door, at its own shape, stands there.
    /// </summary>
    [TestCase("Freighter")]
    [TestCase("Tanker")]
    public void ShuttlebayDoors_CutThroughTheArmour(string name)
    {
        var design = Stock(name);
        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        var bay = design.Layout!.Slots.Single(s => s.ComponentDesignId.Contains("Shuttlebay", StringComparison.OrdinalIgnoreCase));
        var doors = scene.Geometry3D!.Modules.Where(v => v.SlotId == bay.SlotId && BayDoorSpans.IsDoorZone(v.ZoneId)).ToList();
        // Shuttlebay rework 1219: a door per shuttle position along the ship on each side (6 Standard: 2 columns).
        Assert.That(doors.Select(v => v.ZoneId).Distinct().Count(), Is.EqualTo(4), "two door columns each side");
        var outline = design.Layout.ArmorOutlineM.Vertices;
        var style = ShipDesignLayout.StyleFor(design);
        double inset = ShipDesignLayout.HullFor(design, style).ArmorThicknessM + Math.Max(0, style.BulkheadGapM);
        foreach (var door in doors)
        {
            int side = door.CenterM.Y > 0 ? 1 : -1;
            double x0 = door.CenterM.X - door.HalfExtentsM.X, x1 = door.CenterM.X + door.HalfExtentsM.X;
            // The armour's outer face beside it: the straight edge on its side over its span.
            double outerY = outline.Select((p, i) => (p, q: outline[(i + 1) % outline.Count]))
                .Where(e => Math.Abs(e.p.Y - e.q.Y) <= 1e-9 && e.p.Y * side > 0 && Math.Min(e.p.X, e.q.X) <= x0 + 1e-9 && Math.Max(e.p.X, e.q.X) >= x1 - 1e-9)
                .Select(e => Math.Abs(e.p.Y)).Single();
            // Job component-shapes: the door keeps its own shape (it is not stretched out to the hull's face); it stands inside the
            // gap the armour leaves, no more than the armour and a bulkhead gap in from the outer face.
            double doorOuter = side * door.CenterM.Y + door.HalfExtentsM.Y;
            Assert.That(doorOuter, Is.LessThanOrEqualTo(outerY + 1e-9), door.ZoneId + " inside the hull's outer face");
            Assert.That(outerY - doorOuter, Is.LessThanOrEqualTo(inset + 1e-6), door.ZoneId + " at the armour's gap");
            // The closed door is armour: a plate starts and ends at each of its ends (item 75), none runs across one.
            foreach (var plate in scene.Geometry3D.Plates)
            {
                bool besideIt = plate.VerticesM.All(v => v.Y * side > 0 && Math.Abs(Math.Abs(v.Y) - outerY) < 1e-9);
                if (besideIt)
                    AssertInOrOutOfDoor(plate.VerticesM.Min(v => v.X), plate.VerticesM.Max(v => v.X), x0, x1, plate.SlotId + " across the door's end");
            }
            foreach (var block in scene.Slices[0].Blocks.Where(b => b.Contents == BlockContents.Armor))
            {
                bool besideIt = side > 0 ? Math.Abs(block.BoundsM.MaxY - outerY) < 1e-9 : Math.Abs(block.BoundsM.Y + outerY) < 1e-9;
                if (besideIt)
                    AssertInOrOutOfDoor(block.BoundsM.X, block.BoundsM.MaxX, x0, x1, block.SlotId + " across the door's end in the plan");
            }
        }
    }

    static void AssertInOrOutOfDoor(double from, double to, double doorFrom, double doorTo, string message)
        => Assert.That(to <= doorFrom + 1e-9 || from >= doorTo - 1e-9 || (from >= doorFrom - 1e-9 && to <= doorTo + 1e-9), Is.True, message);

    /// <summary>
    /// Job bay-doors-1218: a cargo hold against the armour (the Freighter's, the Colony Ship's) opens a door in its wall each side in
    /// the middle of its length: a plate of its own in the armour, the 3D skin open over it. Shuttlebay rework 1219: the door is a
    /// shuttle-sized hatch (3.6 x 3 m) and the hold a straight box.
    /// </summary>
    [TestCase("Freighter")]
    [TestCase("Colony Ship")]
    public void CargoHoldDoors_CutThroughTheArmour(string name)
    {
        var design = Stock(name);
        var scene = ShipSceneBuilder.BuildForDesign(design, _store)!;
        var hold = design.Layout!.Slots.First(s => s.ComponentDesignId.Contains("cargo-hold", StringComparison.OrdinalIgnoreCase));
        var doors = BayDoorSpans.Of(design.Layout, ShipDesignLayout.SlotInputs(design, _store), ShipDesignLayout.StyleFor(design).BulkheadGapM)
            .Where(d => d.SlotId == hold.SlotId).ToList();
        Assert.That(doors.Select(d => d.Side), Is.EquivalentTo(new[] { 1, -1 }), "a door each side");
        foreach (var d in doors)
        {
            // Shuttlebay rework 1219: a hatch 3.6 m wide in the middle of the hold, 3 m high, hinged at its foot.
            Assert.That(d.MaxX - d.MinX, Is.EqualTo(Math.Min(BayDoorSpans.CargoDoorWidthM, BayDoorSpans.CargoDoorMaxShare * hold.RectM.Length)).Within(1e-9));
            Assert.That((d.MinX + d.MaxX) / 2, Is.EqualTo(hold.RectM.Centre.X).Within(1e-9));
            Assert.That(d.Kind, Is.EqualTo(BayDoorKind.CargoRamp));
            Assert.That(d.HeightM, Is.LessThanOrEqualTo(BayDoorSpans.CargoDoorHeightM + 1e-9));
            foreach (var plate in scene.Geometry3D!.Plates.Where(p => p.VerticesM.All(v => d.Side * v.Y > 0)))
                AssertInOrOutOfDoor(plate.VerticesM.Min(v => v.X), plate.VerticesM.Max(v => v.X), d.MinX, d.MaxX, plate.SlotId + " across the door's end");
            Assert.That(scene.Hull!.Openings!.Count(o => o.SlotId == hold.SlotId && o.Side == d.Side), Is.EqualTo(1), "the skin opens over it");
        }
        // Shuttlebay rework 1219 (Jon): a cargo hold is straight and boxy again, flat side walls, its hatch on a flat face.
        // Seen front-on: a box, its sides upright and flat over the hatch (only its top and bottom corners chamfered to sit in the oval).
        var wall = scene.Geometry3D!.Modules.First(m => m.SlotId == hold.SlotId && m.ZoneId == "wall").Solid!;
        Assert.That(wall.Section, Has.Count.EqualTo(8), "a chamfered box, not a six-sided lozenge");
        double side = wall.Section!.Max(p => p.X);
        var upright = wall.Section!.Where(p => Math.Abs(p.X - side) < 1e-9).ToList();
        Assert.That(upright, Has.Count.EqualTo(2), "a flat upright side");
        Assert.That(upright.Max(p => p.Y) - upright.Min(p => p.Y), Is.GreaterThanOrEqualTo(Math.Min(BayDoorSpans.CargoDoorHeightM, 2 * wall.Section!.Max(p => p.Y)) - 1e-6),
            "as high as the hatch");
        foreach (var o in scene.Hull!.Openings!.Where(o => o.SlotId == hold.SlotId))
        {
            Assert.That(o.SplitDoor, Is.False, "a single plate hinged at its foot");
            Assert.That(o.Upper.Y - o.Lower.Y, Is.LessThanOrEqualTo(BayDoorSpans.CargoDoorHeightM + 1e-9), "a hatch, not the whole wall");
        }
    }
}

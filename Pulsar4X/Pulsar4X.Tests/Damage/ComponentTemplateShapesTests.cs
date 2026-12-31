using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The hand-written Shape blocks of the basemod component templates: every part that goes on a ship has one with at
/// least two zones inside its envelope, its zones take the whole ResourceCost, and a ship built of shaped parts gives
/// a scene of one block per zone with structure, each inside its part's placement and together weighing the part.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("FastCheck")]
public class ComponentTemplateShapesTests
{
    /// <summary>Representative parts for the scene check: a reactor, a launcher, the bridge and a cargo hold.</summary>
    static readonly string[] SceneTemplates = { "reactor", "missile-launcher", "ship-command", "general-cargo-hold" };

    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    FactionInfoDB _info = null!;
    ModDataStore _store = null!;
    int _designs;

    FactionDataStore Data => _info.Data;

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
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        foreach (var id in _store.ProcessedMaterials.Keys)
            Data.Unlock(id);
        foreach (var id in _store.ComponentTemplates.Keys)
            Data.Unlock(id);
    }

    IEnumerable<ComponentTemplateBlueprint> ShipTemplates()
        => _store.ComponentTemplates.Values.Where(t => t.MountType.HasFlag(ComponentMountType.ShipComponent)).OrderBy(t => t.UniqueID, StringComparer.Ordinal);

    /// <summary>
    /// The 3D forms written in basemod: every ship part and missile part names its shape's form, rockets, tanks, passenger holds and
    /// reactors are cylinders, crew quarters and command rooms cuboids, nozzles bells (from the Bell op), turrets, radomes and nose domes spheres, guns have round barrels.
    /// At a nominal size every zone's solid gets a height above zero and no taller than the hull, spheres included.
    /// </summary>
    [Test]
    public void BasemodForms_EveryShipAndMissilePartNamesItsForm_AndEveryZoneFitsUnderTheHull()
    {
        var cylinders = new[] { "conventional-engine", "scntr-engine", "ion-engine", "plasma-engine", "missile-srb", "missile-liquid-engine", "fuel-tank",
            "reactor", "steam-turbine-reactor", "passenger-hold", "passive-sensor" };
        // Item 47 R2: the crew quarters and both command rooms are cuboids.
        var cuboids = new[] { "crew-quarters", "ship-command", "ship-command-hardened" };
        var spheres = new[] { ("active-sensor", "aperture"), ("ciws-turret", "turret"), ("point-defence-mount", "turret"), ("laser-weapon", "turret"),
            ("jump-drive", "containment"), ("gravitational-surveyor", "gradiometer"), ("missile-warhead-aphe", "nose"), ("missile-electronics-suite", "seeker-dome") };
        var barrels = new[] { ("railgun", "rails"), ("autocannon", "barrel"), ("ciws-turret", "barrels"), ("point-defence-mount", "barrel") };
        var parts = _store.ComponentTemplates.Values
            .Where(t => t.Shape != null && t.Shape.Site == null
                        && (t.MountType.HasFlag(ComponentMountType.ShipComponent) || t.MountType.HasFlag(ComponentMountType.Missile)))
            .OrderBy(t => t.UniqueID, StringComparer.Ordinal).ToList();
        Assert.That(parts, Has.Count.GreaterThanOrEqualTo(40));
        foreach (var template in parts)
        {
            string id = template.UniqueID;
            var shape = template.Shape!;
            Assert.That(shape.Form, Is.Not.Null, id + " names its form");
            if (cylinders.Contains(id))
                Assert.That(shape.Form, Is.EqualTo(ZoneForm.Cylinder), id);
            if (cuboids.Contains(id))
                Assert.That(shape.Form, Is.EqualTo(ZoneForm.Cuboid), id);
            bool thruster = template.Properties.Any(p => p.AttributeType?.EndsWith(".NewtonionThrustAtb", StringComparison.Ordinal) == true);
            var forms = shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToList();
            foreach (var (zone, form) in shape.Zones.Zip(forms))
            {
                Assert.That(Enum.IsDefined(form), $"{id} {zone.Id}");
                if (zone.Op == ZoneOp.Bell)
                    Assert.That(form, Is.EqualTo(ZoneForm.Bell), $"{id} {zone.Id}: a nozzle");
            }
            foreach (var (templateId, zoneId) in spheres.Where(s => s.Item1 == id))
                Assert.That(forms[shape.Zones.FindIndex(z => z.Id == zoneId)], Is.EqualTo(ZoneForm.Sphere), $"{id} {zoneId}");
            foreach (var (templateId, zoneId) in barrels.Where(s => s.Item1 == id))
                Assert.That(forms[shape.Zones.FindIndex(z => z.Id == zoneId)], Is.EqualTo(ZoneForm.Cylinder), $"{id} {zoneId}");

            // Nominal: a hull of diameter 10 and a part whose footprint holds its volume at the slice's depth, half as wide as the
            // hull is deep and twice as wide.
            foreach (double width in new[] { 5.0, 20.0 })
            {
                double length = width * shape.Envelope.Aspect, cap = 10, volume = length * width * Math.PI * cap / 4;
                var heights = ZoneSolids.Heights(shape, forms, length, width, volume, cap, 1);
                Assert.That(heights, Is.All.GreaterThan(0).And.All.LessThanOrEqualTo(cap + 1e-9), $"{id} at width {width}");
            }
        }
    }

    [Test]
    public void EveryShipPart_HasAShapeOfAtLeastTwoZones_InsideItsEnvelope()
    {
        var templates = ShipTemplates().ToList();
        Assert.That(templates, Has.Count.GreaterThanOrEqualTo(30));
        foreach (var template in templates)
        {
            string id = template.UniqueID;
            var shape = template.Shape;
            Assert.That(shape, Is.Not.Null, $"{id} has no Shape block");
            Assert.That(ComponentShapes.Validate(shape!), Is.Empty, id);
            Assert.That(shape!.Envelope.Aspect, Is.GreaterThan(0), id);
            Assert.That(shape.Zones, Has.Count.GreaterThanOrEqualTo(2), id);
            Assert.That(shape.Zones.Select(z => z.Id), Is.Unique, id);
            foreach (var zone in shape.Zones)
            {
                string at = $"{id}.{zone.Id}";
                Assert.That(zone.Id, Does.Match("^[a-z0-9]+(-[a-z0-9]+)*$"), at + " id is lowercase-hyphen");
                Assert.That(zone.X, Is.GreaterThanOrEqualTo(0), at);
                Assert.That(zone.W, Is.GreaterThan(0), at);
                Assert.That(zone.H, Is.GreaterThan(0).And.LessThanOrEqualTo(1), at);
                Assert.That(zone.X + zone.W, Is.LessThanOrEqualTo(1 + 1e-9), at);
                if (zone.Op == ZoneOp.Shell)
                    Assert.That(zone.Thickness, Is.GreaterThan(0).And.LessThanOrEqualTo(0.5), at + " shell thickness");
                if (zone.ArmorLineX is double line)
                    Assert.That(line, Is.InRange(zone.X, zone.X + zone.W), at);
                foreach (var resource in zone.Resources.Keys)
                    Assert.That(template.ResourceCost.ContainsKey(resource), $"{at} names '{resource}', which the template does not cost");
            }
            foreach (var hardpoint in shape.Hardpoints)
            {
                Assert.That(hardpoint.X, Is.InRange(0, 1), $"{id} hardpoint {hardpoint.Id}");
                Assert.That(hardpoint.Y, Is.InRange(0, 1), $"{id} hardpoint {hardpoint.Id}");
            }
            // A store keeps a zone for what it holds, as the Tank fallback did.
            if (template.Properties.Any(p => p.AttributeType?.EndsWith(".CargoStorageAtb", StringComparison.Ordinal) == true))
                Assert.That(shape.Zones.Any(z => z.Contents != null), $"{id} stores goods but has no contents zone");
        }
    }

    [Test]
    public void ZoneMasses_TakeTheWholeCost_AndSplitThePartsMassCleanly()
    {
        foreach (var template in ShipTemplates())
        {
            string id = template.UniqueID;
            if (!_faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            var designer = DesignerInputs.Build(Data, factionTechDB, Data.ComponentTemplates[id], Array.Empty<DesignerInput>());
            var cost = new Dictionary<string, long>(designer.ResourceCostValues);
            long mass = designer.MassValue;
            Assert.That(mass, Is.GreaterThan(0), id);

            var result = ZoneMassNormalizer.Normalize(template.Shape!, cost);
            Assert.That(result.Unclaimed, Is.Empty, $"{id} leaves resources to the fallback zone");
            Assert.That(result.Zones, Has.Count.EqualTo(template.Shape!.Zones.Count), id);
            foreach (var (resource, amount) in cost.Where(c => c.Value > 0))
                Assert.That(result.Zones.Sum(z => z.Masses.GetValueOrDefault(resource)), Is.EqualTo(amount), $"{id} {resource}");

            double structure = result.Zones.Sum(z => (double)z.Total);
            Assert.That(structure, Is.GreaterThan(0), id);
            // At least two blocks: two of structure, or (a tank or hold) a wall round what it stores.
            Assert.That(result.Zones.Count(z => z.Total > 0 || z.Zone.Contents != null), Is.GreaterThanOrEqualTo(2), $"{id} is one block");
            // What ShipSceneBuilder gives each zone: the part's mass in proportion to the zone's share of the cost.
            var zoneMasses = result.Zones.Select(z => mass * z.Total / structure).ToList();
            Assert.That(zoneMasses.All(m => double.IsFinite(m) && m >= 0), Is.True, id);
            Assert.That(zoneMasses.Sum(), Is.EqualTo(mass).Within(1e-6 * mass), id);
            foreach (var (zone, zoneMass) in template.Shape.Zones.Zip(result.Zones))
            {
                // Zone masses are whole kg, so a part of a few kg (the smallest cargo hold is 5 kg) can round one of its zones to 0.
                if (mass >= 10 && (zone.Contents == null || zone.Resources.Count > 0))
                    Assert.That(zoneMass.Total, Is.GreaterThan(0), $"{id}.{zone.Id} is structure with no mass");
            }
        }
    }

    [Test]
    public void AShipOfShapedParts_GetsABlockPerZone_InsideEachPlacement_WeighingThePart()
    {
        var parts = SceneTemplates.Select(Design).ToList();
        var armour = _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal).First(d => d.Armor.type != null).Armor;
        var design = new ShipDesign(_info, "Shape Test", parts.Select(p => (p, 1)).ToList(), armour, "shape-test-" + Guid.NewGuid().ToString("N"));
        var ship = ShipFactory.CreateShip(design, _faction, _planet, "Shape Test");

        // Something in the hold, so the hold's contents zone gets its goods block.
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var hold = parts.Single(p => p.TemplateID == "general-cargo-hold");
        string storeType = hold.GetAttribute<CargoStorageAtb>().StoreTypeID;
        var good = _store.ProcessedMaterials.Values.OrderBy(m => m.UniqueID, StringComparer.Ordinal).First(m => m.CargoTypeID == storeType && m.MassPerUnit > 0);
        Assert.That(cargo.AddCargoByUnit(good, 10), Is.EqualTo(10));

        var scene = ShipSceneBuilder.Build(ship);
        var layout = design.Layout!;
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var slots = componentInstancesDB.BySlot;
        var blocks = scene.Slices.Single().Blocks;
        Assert.That(blocks.Select(b => b.MaterialKey).Distinct(), Is.SubsetOf(scene.Materials.Select(m => m.Key)));

        foreach (var (slotId, instance) in slots)
        {
            var part = instance.Design;
            var shape = _store.ComponentTemplates[part.TemplateID!].Shape!;
            var mine = blocks.Where(b => b.SlotId == slotId).ToList();
            var structure = mine.Where(b => !(b.Bond == BondKind.Loose && b.Contents is BlockContents.Cargo or BlockContents.Fuel)).ToList();
            var zoneMasses = ZoneMassNormalizer.Normalize(shape, part.ResourceCosts).Zones;
            // All-in-3d phase A: a zone of several materials is a block per material.
            Assert.That(structure, Has.Count.GreaterThanOrEqualTo(zoneMasses.Count(z => z.Total > 0)), part.TemplateID);
            Assert.That(structure, Has.Count.GreaterThanOrEqualTo(2), part.TemplateID + " is one block");
            Assert.That(structure.Sum(b => b.MassKg), Is.EqualTo(part.MassPerUnit).Within(1e-6 * part.MassPerUnit), part.TemplateID);

            var r = layout.Find(slotId)!.RectM;
            foreach (var b in mine)
            {
                Assert.That(double.IsFinite(b.MassKg) && b.MassKg > 0, Is.True, $"{part.TemplateID} block mass {b.MassKg}");
                Assert.That(b.BoundsM.Width, Is.GreaterThan(0), part.TemplateID);
                Assert.That(b.BoundsM.Height, Is.GreaterThan(0), part.TemplateID);
                Assert.That(b.BoundsM.X, Is.GreaterThanOrEqualTo(r.MinX - 1e-9), part.TemplateID);
                Assert.That(b.BoundsM.MaxX, Is.LessThanOrEqualTo(r.MaxX + 1e-9), part.TemplateID);
                Assert.That(b.BoundsM.Y, Is.GreaterThanOrEqualTo(r.MinY - 1e-9), part.TemplateID);
                Assert.That(b.BoundsM.MaxY, Is.LessThanOrEqualTo(r.MaxY + 1e-9), part.TemplateID);
                if (b.Shape == BlockShape.RectangleShell)
                    Assert.That(b.ThicknessM, Is.GreaterThan(0), part.TemplateID);
                if (b.Shape == BlockShape.Circle)
                    Assert.That(b.RadiusM, Is.GreaterThan(0), part.TemplateID);
            }
        }

        var holdSlot = slots.Single(kv => kv.Value.Design == hold).Key;
        var goods = blocks.Where(b => b.SlotId == holdSlot && b.Bond == BondKind.Loose && b.Contents == BlockContents.Cargo).ToList();
        Assert.That(goods, Has.Count.EqualTo(1), "the hold's contents zone holds the cargo");
        Assert.That(goods[0].MassKg, Is.EqualTo(10.0 * good.MassPerUnit).Within(1e-6));
        Assert.That(blocks.Any(b => b.SlotId == holdSlot && b.Shape == BlockShape.RectangleShell), Is.True, "the hold wall is its own block");
    }

    [Test]
    public void StockDesigns_StillLayOutWithoutHardErrors()
    {
        var validator = new LayoutValidator();
        var problems = new List<string>();
        foreach (var design in _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal))
        {
            var layout = design.GetOrCreateLayout(_store);
            var result = validator.Validate(layout, ShipDesignLayout.SlotInputs(design, _store), ShipDesignLayout.StyleFor(design));
            problems.AddRange(result.Errors.Select(i => $"{design.Name}: {i.Code} {i.SlotId}: {i.Message}"));
        }
        Assert.That(problems, Is.Empty);
    }

    /// <summary>
    /// Designer-3d item 3: the Tanker, Freighter and Colony Ship carry one shuttlebay across the ship (SpansBeam): on the centreline,
    /// as wide as the spine, a door each side, so their armour is the same to port and starboard; the Miner's design keeps its
    /// 30-degree side slope (its JSON Layout).
    /// </summary>
    [Test]
    public void TankerFreighterAndColonyShip_HaveOneCentrelineBay_AndAreMirrored_AndTheMinerKeepsItsSideSlope()
    {
        foreach (string name in new[] { "Tanker", "Freighter", "Colony Ship" })
        {
            var design = _info.ShipDesigns.Values.Single(d => d.Name == name);
            var bays = design.Components.Where(c => c.design.UniqueID.StartsWith("default-design-shuttlebay", StringComparison.Ordinal)).ToList();
            Assert.That(bays.Sum(c => c.count), Is.EqualTo(1), name);
            var layout = design.GetOrCreateLayout(_store)!;
            var bay = layout.Slots.Single(s => s.ComponentDesignId == bays[0].design.UniqueID);
            Assert.That(bay.RectM.Centre.Y, Is.EqualTo(0).Within(1e-6), $"{name}: the bay is on the centreline");
            Assert.That(bay.Side, Is.EqualTo(SlotSide.Inside), name);
            double widestOther = layout.Slots.Where(s => s != bay && s.Side == SlotSide.Inside).Max(s => s.RectM.Width);
            Assert.That(bay.RectM.Width, Is.GreaterThanOrEqualTo(widestOther - 1e-6), $"{name}: the bay spans the spine");
            Assert.That(bay.RotationDeg, Is.EqualTo(0), name);
            var outline = layout.ArmorOutlineM;
            foreach (var v in outline.Vertices)
                Assert.That(outline.SignedDistanceInside(new Vec2(v.X, -v.Y)), Is.GreaterThanOrEqualTo(-1e-6), $"{name}: port mirrors starboard");
            TestContext.Out.WriteLine($"{name}: hull {outline.Bounds.Length:0.0} x {outline.Bounds.Width:0.0} m, bay {bay.RectM.Length:0.0} x {bay.RectM.Width:0.0} m");
        }
        var shape = ShipDesignLayout.ShapeOf(_info.ShipDesigns.Values.Single(d => d.Name == "Tanker").Components
            .Single(c => c.design.UniqueID == "default-design-shuttlebay").design, _store);
        // Shuttlebay rework 1219: a door per shuttle column each side (6 Standard: 2 columns).
        Assert.That(shape.Zones.Select(z => z.Id), Does.Contain("bay-doors-port-0").And.Contain("bay-doors-starboard-0")
            .And.Contain("bay-doors-port-1").And.Contain("bay-doors-starboard-1"), "a door per column each side");
        var miner = _info.ShipDesigns.Values.Single(d => d.Name == "Miner");
        Assert.That(miner.LayoutStyleOverrides?.SideSlopeDeg, Is.EqualTo(30));
        Assert.That(miner.GetOrCreateLayout(_store)!.Ends.SideSlopeDeg, Is.EqualTo(30));
    }

    ComponentDesign Design(string templateId)
    {
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = templateId + "-shape-" + (++_designs),
            Name = templateId,
            TemplateId = templateId,
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(_faction, Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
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
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Damage;

/// <summary>The damage scene built from the design's ShipLayout, component shapes and materials.</summary>
[TestFixture]
[NonParallelizable]
public class ShipSceneBuilderLayoutTests
{
    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    FactionInfoDB _info = null!;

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
        _info = Blob<FactionInfoDB>(_faction);
        _planet = Blob<ColonyInfoDB>(_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id)).PlanetEntity;
    }

    // NUnit may run a test on another thread than the setup, where this game is not the current one (new ids then fail with
    // "No game is current on this thread"), depending on which other fixtures share the run.
    Game.Scope _scope;

    [SetUp]
    public void EnterGame() => _scope = _game.EnterScope();

    [TearDown]
    public void LeaveGame() => _scope.Dispose();

    static bool IsFuelTank(ComponentDesign d) => d.TryGetAttribute<CargoStorageAtb>(out var atb) && atb.StoreTypeID == ShipDesignLayout.FuelStoreTypeId;

    ShipDesign BiggestDesign() => _info.ShipDesigns.Values.OrderByDescending(d => d.Components.Sum(c => c.count)).ThenBy(d => d.UniqueID, StringComparer.Ordinal).First();

    ShipDesign DesignWith(Func<ComponentDesign, bool> has)
    {
        var design = _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal).FirstOrDefault(d => d.Components.Any(c => has(c.design)));
        if (design == null)
            Assert.Ignore("the quickstart has no such design");
        return design!;
    }

    static T Blob<T>(Entity entity) where T : BaseDataBlob
    {
        Assert.That(entity.TryGetDataBlob<T>(out var blob), Is.True, typeof(T).Name);
        return blob!;
    }

    Entity NewShip(ShipDesign design) => ShipFactory.CreateShip(design, _faction, _planet, "Scene Test");

    [Test]
    public void SameShip_AndTwoShipsOfOneDesign_GiveTheSameScene()
    {
        var design = BiggestDesign();
        var a = ShipSceneBuilder.Build(NewShip(design));
        var again = ShipSceneBuilder.Build(NewShip(design));
        Assert.That(again.SceneHash, Is.EqualTo(a.SceneHash));
        Assert.That(again.Slices[0].Blocks, Is.EqualTo(a.Slices[0].Blocks));
        Assert.That(again.Materials, Is.EqualTo(a.Materials));
        Assert.That(a.LayoutVersion, Is.EqualTo(design.LayoutVersion).And.GreaterThan(0));
    }

    [Test]
    public void Layout_UsesTheShipFactorySlotIds_AndBlocksSitInTheirPlacement()
    {
        var design = BiggestDesign();
        var ship = NewShip(design);
        var scene = ShipSceneBuilder.Build(ship);
        var layout = design.Layout!;
        var expected = new List<string>();
        for (int row = 0; row < design.Components.Count; row++)
            for (int n = 0; n < design.Components[row].count; n++)
                expected.Add(ShipFactory.SlotIdFor(design.Components, row, n));
        Assert.That(layout.Slots.Select(s => s.SlotId), Is.EquivalentTo(expected));
        Assert.That(layout.Slots.Select(s => s.SlotId), Is.EquivalentTo(Blob<ComponentInstancesDB>(ship).BySlot.Keys));

        // A structural support's struts stand in the gap between two placements, not in one.
        foreach (var block in scene.Slices[0].Blocks.Where(b => b.Contents != BlockContents.Armor && !ShipSupports.IsSupportSlot(b.SlotId)))
        {
            var r = layout.Find(block.SlotId)!.RectM;
            Assert.That(block.BoundsM.X, Is.GreaterThanOrEqualTo(r.MinX - 1e-9), block.SlotId);
            Assert.That(block.BoundsM.MaxX, Is.LessThanOrEqualTo(r.MaxX + 1e-9), block.SlotId);
            Assert.That(block.BoundsM.Y, Is.GreaterThanOrEqualTo(r.MinY - 1e-9), block.SlotId);
            Assert.That(block.BoundsM.MaxY, Is.LessThanOrEqualTo(r.MaxY + 1e-9), block.SlotId);
        }
    }

    [Test]
    public void Scene_IsThePlanSlice_PiDOver4Deep_WithItsGeometryIn3D()
    {
        var design = BiggestDesign();
        var scene = ShipSceneBuilder.Build(NewShip(design));
        var layout = design.GetOrCreateLayout(_game.StartingGameData)!;
        var slice = scene.Slices.Single();
        // Job component-shapes: the layout grows the diameter to hold its tallest part, and the slice is πD/4 of that diameter.
        Assert.That(slice.DepthM, Is.EqualTo(layout.SliceDepthM).Within(1e-12));
        Assert.That(scene.Hull!.DiameterM, Is.EqualTo(slice.DepthM * 4 / Math.PI).Within(1e-9));
        Assert.That(slice.ArmorOutlineM, Has.Count.GreaterThanOrEqualTo(4));
        Assert.That(scene.Geometry3D, Is.Not.Null);
        // A part's blocks are one solid each (and a warp drive has its ring's beads and spokes too); a structural support's two plan strips
        // are its four struts.
        Assert.That(scene.Geometry3D!.Modules.Count(m => !ShipSupports.IsSupportSlot(m.SlotId) && m.ZoneId is not ("warp-ring" or "warp-spoke")),
            Is.EqualTo(slice.Blocks.Count(b => b.Contents != BlockContents.Armor && !ShipSupports.IsSupportSlot(b.SlotId))));
        Assert.That(scene.Geometry3D.Modules.Count(m => ShipSupports.IsSupportSlot(m.SlotId)),
            Is.EqualTo(2 * slice.Blocks.Count(b => ShipSupports.IsSupportSlot(b.SlotId))));
        Assert.That(scene.Geometry3D.Modules.All(m => m.Solid != null && m.VolumeM3 > 0 && m.ZoneId != null), Is.True, "every block is its zone's solid");
    }

    /// <summary>
    /// The fit rule on a real ship: no solid stands taller than the hull's diameter; a part with Column zones has its round forms
    /// round and holds its design volume unless its columns stop at the hull's diameter; a part of round forms only holds it unless
    /// they all stand at the hull's diameter.
    /// </summary>
    [Test]
    public void EachComponentsZoneSolids_FitUnderTheHull_AndHoldItsDesignVolume_UnlessAtTheCap()
    {
        var design = DesignWith(IsFuelTank);
        var ship = NewShip(design);
        var cargo = Blob<CargoStorageDB>(ship);
        cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume);
        Assert.That(cargo.AddCargoByUnit(_game.StartingGameData.ProcessedMaterials["methalox"], 1000), Is.EqualTo(1000));
        var scene = ShipSceneBuilder.Build(ship);
        double cap = scene.Hull!.DiameterM;
        var layout = design.GetOrCreateLayout(_game.StartingGameData)!;
        var bySlot = Blob<ComponentInstancesDB>(ship).BySlot;
        int whole = 0, kept = 0;
        foreach (var slot in scene.Geometry3D!.Modules.Where(m => !ShipSupports.IsSupportSlot(m.SlotId)).GroupBy(m => m.SlotId))
        {
            var component = bySlot[slot.Key].Design;
            var shape = ShipDesignLayout.ShapeOf(component, _game.StartingGameData);
            var solids = slot.GroupBy(m => m.ZoneId).ToDictionary(g => g.Key!, g => g.First().Solid!);
            bool thruster = component.HasAttribute<Pulsar4X.Movement.NewtonionThrustAtb>();
            var forms = shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToList();
            bool hasColumns = forms.Contains(ZoneForm.Column);
            foreach (var (zone, i) in shape.Zones.Select((z, i) => (z, i)).Where(p => solids.ContainsKey(p.z.Id)))
            {
                var solid = solids[zone.Id];
                Assert.That(solid.HeightM, Is.LessThanOrEqualTo(cap + 1e-9), $"{component.Name} {zone.Id}: no taller than the hull's diameter");
                var expected = forms[i] switch
                {
                    ZoneForm.Cylinder => SolidForm.Cylinder,
                    ZoneForm.Sphere => SolidForm.Sphere,
                    ZoneForm.Bell => SolidForm.Bell,
                    _ => SolidForm.Column,
                };
                Assert.That(solid.Form, Is.EqualTo(expected), $"{component.Name} {zone.Id}");
                if (hasColumns && forms[i] != ZoneForm.Column)
                    Assert.That(solid.HeightM, Is.EqualTo(Math.Min(cap, solid.WidthM)).Within(1e-9), $"{component.Name} {zone.Id}: round");
            }
            if (solids.Count == shape.Zones.Count)
            {
                whole++;
                double sum = solids.Values.Sum(v => v.VolumeM3);
                var limited = hasColumns
                    ? shape.Zones.Where((z, i) => forms[i] == ZoneForm.Column).Select(z => solids[z.Id])
                    : solids.Values;
                bool atCap = limited.All(v => v.HeightM >= cap - 1e-9);
                var contentsZone = shape.Zones.FirstOrDefault(z => z.Contents != null);
                bool store = contentsZone != null && component.TryGetAttribute<CargoStorageAtb>(out var storage) && storage.MaxVolume > 0;
                if (atCap)
                    Assert.That(store ? solids[contentsZone!.Id].VolumeM3 : sum, Is.LessThanOrEqualTo((store ? component.GetAttribute<CargoStorageAtb>().MaxVolume : component.VolumePerUnit) * (1 + 1e-6)),
                        $"{component.Name}: at the hull's diameter, at most its volume");
                else if (solids.Values.Any(v => Math.Abs(v.CenterM.Z) > 1e-6))
                {
                    // Designer-3d item 6: a copy stacked round the axis is made square in section, back toward its design volume
                    // as far as the hull's diameter lets it.
                    Assert.That(sum, Is.LessThanOrEqualTo(component.VolumePerUnit * (1 + 1e-6)), $"{component.Name}: stacked, at most its volume");
                }
                else
                {
                    kept++;
                    Assert.That(sum, Is.EqualTo(component.VolumePerUnit).Within(1e-6 * component.VolumePerUnit), $"{component.Name}: its solids are its design volume");
                }
            }
            if (IsFuelTank(component))
                Assert.That(solids.Values.Select(v => v.Form), Is.All.EqualTo(SolidForm.Cylinder), "a fuel tank is a cylinder");
            if (thruster && shape.Zones.Any(z => z.Op == ZoneOp.Bell))
                Assert.That(solids.Values.Select(v => v.Form), Does.Contain(SolidForm.Bell), $"{component.Name}: its nozzle is a bell");
        }
        Assert.That(whole, Is.GreaterThan(0));
        Assert.That(kept, Is.GreaterThan(0), "some part holds its whole design volume");
    }

    /// <summary>
    /// Designer-fixes item 5: a tank is exactly its design volume, full or not; its fuel fills the share of its contents zone that the
    /// store is full, from the aft end (a full tank fills it, a half-full one half of it by volume).
    /// </summary>
    [TestCase("ntp")]
    [TestCase("methalox")]
    [TestCase("hydrolox")]
    public void ATank_IsItsDesignVolume_AndItsFuelFillsAsMuchOfItsInsideAsTheStoreIsFull(string fuelId)
    {
        var design = DesignWith(IsFuelTank);
        foreach (double fullness in new[] { 1.0, 0.5 })
        {
            var ship = NewShip(design);
            var cargo = Blob<CargoStorageDB>(ship);
            double capacity = cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume;
            cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(capacity);
            var fuel = _game.StartingGameData.ProcessedMaterials[fuelId];
            long units = (long)Math.Floor(fullness * capacity / fuel.VolumePerUnit);
            Assert.That(cargo.AddCargoByUnit(fuel, units), Is.EqualTo(units));
            var scene = ShipSceneBuilder.Build(ship);
            var tankSlots = Blob<ComponentInstancesDB>(ship).BySlot.Where(kv => IsFuelTank(kv.Value.Design)).ToList();
            Assert.That(tankSlots, Is.Not.Empty);
            foreach (var (slot, instance) in tankSlots)
            {
                var volumes = scene.Geometry3D!.Modules.Where(v => v.SlotId == slot).ToList();
                double tank = volumes.GroupBy(v => v.ZoneId).Sum(g => g.First().Solid!.VolumeM3);
                Assert.That(tank, Is.EqualTo(instance.Design.VolumePerUnit).Within(1e-6 * tank), $"{slot}: the tank is its design volume");
                var fuelVolumes = volumes.Where(v => v.Contents == BlockContents.Fuel && v.MassKg > 0).ToList();
                double inside = fuelVolumes.First().Solid!.VolumeM3;
                double filled = fuelVolumes.Sum(v => v.VolumeM3!.Value);
                double share = ShipSceneBuilder.FillOf(ShipSceneBuilder.StoredGoods(new MaterialTable(_game.StartingGameData), cargo, instance.Design, 1)!, instance.Design);
                Assert.That(share, Is.EqualTo(fullness).Within(0.15), $"{slot}: the store is {fullness:P0} full");
                Assert.That(filled, Is.EqualTo(share * inside).Within(1e-6 * inside), $"{slot}: the fuel fills that share of the contents zone");
                Assert.That(fuelVolumes.Min(v => v.SpanFrom), Is.EqualTo(0), "from the aft end");
            }
        }
    }

    [Test]
    public void ABipropellantTanksTwoBlocks_SplitItsContentsSolidByVolume()
    {
        var design = DesignWith(IsFuelTank);
        var ship = NewShip(design);
        var cargo = Blob<CargoStorageDB>(ship);
        cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume);
        Assert.That(cargo.AddCargoByUnit(_game.StartingGameData.ProcessedMaterials["methalox"], 1000), Is.EqualTo(1000));
        var scene = ShipSceneBuilder.Build(ship);
        var tankSlots = Blob<ComponentInstancesDB>(ship).BySlot.Where(kv => IsFuelTank(kv.Value.Design)).Select(kv => kv.Key).ToHashSet();
        double fuelShare = 0.2308 / 422.6 / (0.2308 / 422.6 + 0.7692 / 1141);
        foreach (var slot in tankSlots)
        {
            var methane = scene.Geometry3D!.Modules.Single(m => m.SlotId == slot && m.MaterialKey == "methane");
            var lox = scene.Geometry3D.Modules.Single(m => m.SlotId == slot && m.MaterialKey == "lox");
            Assert.That(methane.Solid, Is.SameAs(lox.Solid), "one contents solid, two parts of it");
            Assert.That(methane.SpanFrom, Is.EqualTo(0));
            Assert.That(methane.SpanTo, Is.EqualTo(lox.SpanFrom));
            // 1000 units fill a little of a big tank: the two parts fill that much of the contents zone (designer-fixes item 5).
            Assert.That(lox.SpanTo, Is.LessThan(1));
            Assert.That(methane.VolumeM3! / (methane.VolumeM3! + lox.VolumeM3!), Is.EqualTo(fuelShare).Within(1e-6), "the fuel aft, by its volume share");
        }
    }

    [Test]
    public void ContentsLost_TakesTheWorseHitPartsShareOfABipropellant_AndAPlainGoodsShare_OffTheStore()
    {
        var data = _game.StartingGameData;
        var design = DesignWith(IsFuelTank);
        var ship = NewShip(design);
        var methalox = data.ProcessedMaterials["methalox"];
        var cargo = Blob<CargoStorageDB>(ship);
        cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume);
        Assert.That(cargo.AddCargoByUnit(methalox, 10000), Is.EqualTo(10000));
        var scene = ShipSceneBuilder.Build(ship);
        string slot = Blob<ComponentInstancesDB>(ship).BySlot.Where(kv => IsFuelTank(kv.Value.Design)).Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).First();
        var blocks = scene.Slices[0].Blocks.Where(b => b.SlotId == slot && b.Bond == BondKind.Loose).ToList();
        var methane = blocks.Single(b => b.MaterialKey == "methane");
        var lox = blocks.Single(b => b.MaterialKey == "lox");
        double tankKg = methane.MassKg + lox.MassKg;

        // 10 % of the methane and 30 % of the LOX: 30 % of the methalox in that tank can no longer be burned.
        var result = DamageResult.Empty("test") with
        {
            ContentsLost = new[] { new ContentsLoss(slot, "methane", 0.1 * methane.MassKg), new ContentsLoss(slot, "lox", 0.3 * lox.MassKg) },
        };
        long before = cargo.GetUnitsStored(methalox, false);
        var applied = DamageResultApplier.Apply(ship, result);
        long lostUnits = before - cargo.GetUnitsStored(methalox, false);
        Assert.That(lostUnits, Is.EqualTo((long)Math.Round(0.3 * tankKg / methalox.MassPerUnit)));
        Assert.That(applied.ResourcesLostKg, Is.Not.Null);
        Assert.That(applied.ResourcesLostKg!["methalox"], Is.EqualTo(lostUnits * methalox.MassPerUnit).Within(1e-9));

        // More than the block holds is the whole block; an unknown slot or material is nothing.
        double left = ShipSceneBuilder.Build(ship).Slices[0].Blocks.Where(b => b.SlotId == slot && b.Bond == BondKind.Loose).Sum(b => b.MassKg);
        var again = DamageResultApplier.Apply(ship, DamageResult.Empty("test") with
        {
            ContentsLost = new[] { new ContentsLoss(slot, "lox", 1e12), new ContentsLoss("nowhere", "lox", 5), new ContentsLoss(slot, "unobtainium", 5) },
        });
        Assert.That(again.ResourcesLostKg!["methalox"], Is.EqualTo(left).Within(methalox.MassPerUnit), "the rest of that tank's share");
        Assert.That(DamageResultApplier.Apply(ship, DamageResult.Empty("test")).ResourcesLostKg, Is.Null, "no channel, no loss");
    }

    [Test]
    public void Armour_LinesTheContouredOutline_AndWeighsWhatItsPerimeterDoes()
    {
        var design = _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal)
            .FirstOrDefault(d => d.Armor.type != null && d.Armor.thickness > 0);
        if (design == null)
            Assert.Ignore("the quickstart has no armoured design");
        var scene = ShipSceneBuilder.Build(NewShip(design!));
        var slice = scene.Slices[0];
        var outline = design!.Layout!.ArmorOutlineM;
        double t = design.Armor.thickness / 1000.0;
        var armour = scene.Materials.Single(m => m.Key.StartsWith(DamageMaterials.ArmorKeyPrefix, StringComparison.Ordinal));

        Assert.That(slice.ArmorOutlineM.Select(v => new Vec2(v.X, v.Y)), Is.EqualTo(outline.Vertices), "the scene's outline is the layout's contour");
        var plates = slice.Blocks.Where(b => b.Contents == BlockContents.Armor).ToList();
        Assert.That(plates.Select(p => p.SlotId), Is.Unique);
        Assert.That(plates.All(p => p.SlotId.StartsWith(ShipSceneBuilder.ArmorPrefix, StringComparison.Ordinal)), Is.True);
        Assert.That(plates.All(p => p.ThicknessM == t), Is.True);
        foreach (var plate in plates)
        {
            var c = plate.BoundsM.Center;
            double inside = outline.SignedDistanceInside(new Vec2(c.X, c.Y));
            Assert.That(inside, Is.InRange(-1e-9, t + 1e-9), $"{plate.SlotId} sits in the armour band just inside the outline");
        }

        double perimeter = 0;
        for (int i = 0; i < outline.Vertices.Count; i++)
            perimeter += (outline.Vertices[(i + 1) % outline.Vertices.Count] - outline.Vertices[i]).Length;
        // A shuttlebay's or a cargo hold's doors cut through the armour: no armour over them (job bay-doors-1218: whatever the
        // edges beside them, each cut over the door's span on its side).
        var v = outline.Vertices;
        var data = _game.StartingGameData;
        var doors = BayDoorSpans.Of(design.Layout!, ShipDesignLayout.SlotInputs(design, data), ShipDesignLayout.StyleFor(design).BulkheadGapM);
        double doorsM = 0;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            if (Math.Abs(q.X - p.X) < 1e-12)
                continue;
            foreach (var d in doors.Where(d => d.Side * p.Y >= 0 && d.Side * q.Y >= 0 && (p.Y != 0 || q.Y != 0)))
            {
                double lo = Math.Max(Math.Min(p.X, q.X), d.MinX), hi = Math.Min(Math.Max(p.X, q.X), d.MaxX);
                if (hi > lo)
                    doorsM += (q - p).Length * (hi - lo) / Math.Abs(q.X - p.X);
            }
        }
        Assert.That(plates.Sum(p => p.MassKg), Is.EqualTo((perimeter - doorsM) * t * slice.DepthM * armour.DensityKgM3).Within(1e-6 * perimeter));
        Assert.That(scene.Geometry3D!.Plates, Has.Count.GreaterThanOrEqualTo(outline.Vertices.Count), "a 3D plate per outline edge (an edge beside a door in pieces)");
    }

    [Test]
    public void ARoundedNose_IsLinedByAPlatePerCurveSegment()
    {
        var design = _info.ShipDesigns.Values.OrderBy(d => d.UniqueID, StringComparer.Ordinal)
            .FirstOrDefault(d => d.Armor.type != null && d.Armor.thickness > 0 && d.Layout?.Ends.Nose == HullEndShape.Rounded);
        Assert.That(design, Is.Not.Null, "the default style gives quickstart designs a rounded nose");
        var outline = design!.Layout!.ArmorOutlineM;
        var plates = ShipSceneBuilder.Build(NewShip(design)).Slices[0].Blocks.Where(b => b.Contents == BlockContents.Armor).ToList();

        // The nose curve: edges ahead of where the hull is still full width, none of them square to the axes.
        var v = outline.Vertices;
        double fullX = v.Where(p => Math.Abs(p.Y - outline.Bounds.MaxY) < 1e-9).Max(p => p.X);
        var nose = Enumerable.Range(0, v.Count).Where(i => v[i].X >= fullX - 1e-9 && v[(i + 1) % v.Count].X >= fullX - 1e-9
                                                           && (v[(i + 1) % v.Count] - v[i]).Length > 1e-9).ToList();
        Assert.That(nose, Has.Count.GreaterThanOrEqualTo(8), "the nose is a curve of many short edges");
        foreach (int i in nose)
            Assert.That(plates.Any(p => p.SlotId == $"{ShipSceneBuilder.ArmorPrefix}{i}" || p.SlotId.StartsWith($"{ShipSceneBuilder.ArmorPrefix}{i}.", StringComparison.Ordinal)),
                Is.True, $"edge {i} of the nose has its plate");
    }

    /// <summary>
    /// All-in-3d phase A: a zone's structure is one block per material, each its own plain profile (no "composite:" blend), so
    /// a metal burns as a metal and a plastic as a plastic; the component's mass is kept.
    /// </summary>
    [Test]
    public void Materials_ComeFromTheParticleMaterials_OneBlockPerMaterial()
    {
        var ship = NewShip(BiggestDesign());
        var scene = ShipSceneBuilder.Build(ship);
        var keys = scene.Materials.Select(m => m.Key).ToList();
        Assert.That(keys, Is.Unique);
        Assert.That(scene.Slices[0].Blocks.Select(b => b.MaterialKey).Distinct(), Is.SubsetOf(keys));
        var structure = scene.Slices[0].Blocks.Where(b => b.Contents != BlockContents.Armor && !ShipSupports.IsSupportSlot(b.SlotId)
            && !(b.Bond == BondKind.Loose && b.Contents is BlockContents.Fuel or BlockContents.Cargo)).ToList();
        Assert.That(structure.Select(b => b.MaterialKey).Where(k => k.StartsWith("composite:", StringComparison.Ordinal)), Is.Empty,
            "zones mixing resources are one block per material, not a blend");
        var instances = Blob<ComponentInstancesDB>(ship);
        foreach (var slot in structure.GroupBy(b => b.SlotId))
            Assert.That(slot.Sum(b => b.MassKg), Is.EqualTo(instances.BySlot[slot.Key].Design.MassPerUnit).Within(1e-6 * instances.BySlot[slot.Key].Design.MassPerUnit + 1e-6),
                $"{slot.Key}: the parts weigh what the component does");
        Assert.That(structure.GroupBy(b => (b.SlotId, b.BoundsM.Y, b.BoundsM.Height)).Any(g => g.Select(b => b.MaterialKey).Distinct().Count() > 1), Is.True,
            "some zone mixes materials and is cut into a block per material");
        Assert.That(keys.Any(k => _game.StartingGameData.ParticleMaterials.ContainsKey(
            MaterialTable.PartMatIdOf(_game.StartingGameData, k) ?? "")), Is.True, "plain resources keep their own profile");
        Assert.That(scene.Materials.All(m => m.DensityKgM3 > 0), Is.True);
    }

    [TestCase("methalox", "methane lox")]
    [TestCase("hydrolox", "lh2 lox")]
    [TestCase("rp-1", "kerosene lox")]
    [TestCase("xenon-propellant", "xenon-propellant")]
    [TestCase("argon-propellant", "argon-propellant")]
    public void AFuelTank_SplitsItsShellFromItsContents(string fuelId, string contentsKeys)
    {
        var design = DesignWith(IsFuelTank);
        var ship = NewShip(design);
        var fuel = _game.StartingGameData.ProcessedMaterials[fuelId];
        var cargo = Blob<CargoStorageDB>(ship);
        // An empty fuel store of the same size, then only this fuel in it.
        cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume);
        Assert.That(cargo.AddCargoByUnit(fuel, 1000), Is.EqualTo(1000));

        var scene = ShipSceneBuilder.Build(ship);
        var tankSlots = Blob<ComponentInstancesDB>(ship).BySlot.Where(kv => IsFuelTank(kv.Value.Design)).Select(kv => kv.Key).ToList();
        var fuelBlocks = scene.Slices[0].Blocks.Where(b => tankSlots.Contains(b.SlotId) && b.Contents == BlockContents.Fuel && b.Bond == BondKind.Loose).ToList();
        var keys = contentsKeys.Split(' ');
        Assert.That(fuelBlocks, Is.Not.Empty);
        Assert.That(fuelBlocks.Select(b => b.MaterialKey).Distinct(), Is.EquivalentTo(keys));
        Assert.That(fuelBlocks.Sum(b => b.MassKg), Is.EqualTo(1000.0 * fuel.MassPerUnit).Within(1e-6), "the tanks hold the whole store between them");
        foreach (var slot in tankSlots)
            Assert.That(fuelBlocks.Count(b => b.SlotId == slot), Is.EqualTo(keys.Length), "one contents block per part in each tank");
        var shells = scene.Slices[0].Blocks.Where(b => tankSlots.Contains(b.SlotId) && b.Shape == BlockShape.RectangleShell).ToList();
        Assert.That(shells, Is.Not.Empty, "the tank wall is its own block");
        Assert.That(shells.Select(b => b.MaterialKey), Has.None.AnyOf(keys));
    }

    [Test]
    public void ABipropellantTank_IsAFuelBlockAndAnOxidiserBlock_ByMassShare_AndLiquidVolume()
    {
        var data = _game.StartingGameData;
        var design = DesignWith(IsFuelTank);
        var ship = NewShip(design);
        var methalox = data.ProcessedMaterials["methalox"];
        var cargo = Blob<CargoStorageDB>(ship);
        cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume);
        var tankSlots = Blob<ComponentInstancesDB>(ship).BySlot.Where(kv => IsFuelTank(kv.Value.Design)).Select(kv => kv.Key).ToHashSet();
        var bare = ShipSceneBuilder.Build(ship);
        Assert.That(cargo.AddCargoByUnit(methalox, 1000), Is.EqualTo(1000));
        var scene = ShipSceneBuilder.Build(ship);
        var contents = scene.Slices[0].Blocks.Where(b => tankSlots.Contains(b.SlotId) && b.Bond == BondKind.Loose && b.Contents == BlockContents.Fuel).ToList();

        var methane = contents.Where(b => b.MaterialKey == "methane").ToList();
        var lox = contents.Where(b => b.MaterialKey == "lox").ToList();
        double total = 1000.0 * methalox.MassPerUnit;
        Assert.That(methane.Sum(b => b.MassKg), Is.EqualTo(total * 0.2308).Within(1e-6), "1 : 3.333 by mass");
        Assert.That(lox.Sum(b => b.MassKg), Is.EqualTo(total * 0.7692).Within(1e-6));
        Assert.That(scene.Materials.Single(m => m.Key == "lox").IsOxidiser, Is.True);
        Assert.That(scene.Materials.Single(m => m.Key == "methane").HeatOfCombustionJKg, Is.EqualTo(50e6));
        Assert.That(scene.Materials.Select(m => m.Key), Has.None.StartsWith("composite:lox"), "fuel and oxidiser are not blended");

        // Each tank's two blocks fill its contents zone between them, side by side, each over its volume at liquid density.
        double fuelShare = 0.2308 / 422.6 / (0.2308 / 422.6 + 0.7692 / 1141);
        foreach (var slot in tankSlots)
        {
            var f = methane.Single(b => b.SlotId == slot).BoundsM;
            var o = lox.Single(b => b.SlotId == slot).BoundsM;
            double area = f.Width * f.Height + o.Width * o.Height;
            Assert.That(f.Width * f.Height / area, Is.EqualTo(fuelShare).Within(1e-6), slot);
            bool near(double a, double b) => Math.Abs(a - b) < 1e-9;
            bool alongX = near(f.Height, o.Height);
            Assert.That(alongX ? near(f.MaxX, o.X) || near(o.MaxX, f.X) : near(f.MaxY, o.Y) || near(o.MaxY, f.Y), Is.True, slot + ": the blocks touch, end to end");
        }
        Assert.That(scene.SceneHash, Is.EqualTo(bare.SceneHash), "the split is contents, not structure");
    }

    [Test]
    public void BurningFuel_KeepsTheSceneHash_ButTheSceneCarriesTheLiveFuel()
    {
        var design = DesignWith(IsFuelTank);
        var ship = NewShip(design);
        var methalox = _game.StartingGameData.ProcessedMaterials["methalox"];
        var xenon = _game.StartingGameData.ProcessedMaterials["xenon-propellant"];
        var cargo = Blob<CargoStorageDB>(ship);
        cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId] = new TypeStore(cargo.TypeStores[ShipDesignLayout.FuelStoreTypeId].MaxVolume);
        var tankSlots = Blob<ComponentInstancesDB>(ship).BySlot.Where(kv => IsFuelTank(kv.Value.Design)).Select(kv => kv.Key).ToHashSet();
        double fuelKg(ShipScene scene) => scene.Slices[0].Blocks
            .Where(b => tankSlots.Contains(b.SlotId) && b.Contents == BlockContents.Fuel && b.Bond == BondKind.Loose).Sum(b => b.MassKg);

        var empty = ShipSceneBuilder.Build(ship);
        Assert.That(cargo.AddCargoByUnit(methalox, 1000), Is.EqualTo(1000));
        var full = ShipSceneBuilder.Build(ship);
        Assert.That(cargo.RemoveCargoByUnit(methalox, 600), Is.EqualTo(600));
        var burnt = ShipSceneBuilder.Build(ship);
        Assert.That(cargo.AddCargoByUnit(xenon, 50), Is.EqualTo(50)); // a second fuel changes the blended contents material
        var mixed = ShipSceneBuilder.Build(ship);

        Assert.That(fuelKg(full), Is.EqualTo(1000.0 * methalox.MassPerUnit).Within(1e-6));
        Assert.That(fuelKg(burnt), Is.EqualTo(400.0 * methalox.MassPerUnit).Within(1e-6), "the engine still sees what is left in the tanks");
        Assert.That(fuelKg(empty), Is.EqualTo(0));
        Assert.That(mixed.Materials.Select(m => m.Key), Is.Not.EquivalentTo(burnt.Materials.Select(m => m.Key)));
        Assert.That(new[] { full.SceneHash, burnt.SceneHash, mixed.SceneHash }, Is.All.EqualTo(empty.SceneHash),
            "fuel level and mix are state, not structure");
        Assert.That(burnt.Slices[0].WidthM, Is.EqualTo(empty.Slices[0].WidthM));
        Assert.That(burnt.Slices[0].HeightM, Is.EqualTo(empty.Slices[0].HeightM));

        ship.RemoveComponent(Blob<ComponentInstancesDB>(ship).BySlot[tankSlots.First()]);
        Assert.That(ShipSceneBuilder.Build(ship).SceneHash, Is.Not.EqualTo(empty.SceneHash), "losing a tank is a structural change");
    }

    [Test]
    public void ContentsProfiles_NeverThrow_ForUnknownGoods()
    {
        var table = new MaterialTable(_game.StartingGameData);
        Assert.That(table.ContentsProfileOf("xenon-propellant", 2000).Density, Is.EqualTo(2000));
        var unknown = table.ContentsProfileOf("no-such-good", 0);
        Assert.That(unknown.Key, Is.EqualTo("contents:no-such-good"));
        Assert.That(unknown.Density, Is.GreaterThan(0));
    }

    [Test]
    public void SensorDishes_AreSurfaceMounts_OutsideTheArmor()
    {
        var design = DesignWith(d => d.HasAttribute<SensorReceiverAtb>());
        var data = _game.StartingGameData;
        var sensors = ShipDesignLayout.SlotInputs(design, data).Where(s => s.Category == CoreCategory.Sensors).ToList();
        Assert.That(sensors, Is.Not.Empty);
        Assert.That(sensors.Select(s => s.MountKind), Is.All.EqualTo(LayoutMountKind.Surface));
        var layout = design.GetOrCreateLayout(data);
        foreach (var sensor in sensors)
            Assert.That(layout.Find(sensor.SlotId)!.Side, Is.Not.EqualTo(SlotSide.Inside), sensor.SlotId);
    }

    [Test]
    public void Relayout_KeepsAPinnedSlotWhereItWas_AndBumpsTheVersion()
    {
        var design = BiggestDesign().Clone(_info);
        var data = _game.StartingGameData;
        var first = design.GetOrCreateLayout(data);
        // An internal part, not an engine: since the 22 Dec beads-on-a-string rework a pinned stern engine moved into the
        // spine is pushed aft of it (BeadsOnAStringTests), so it would not stay where it was put.
        var pick = first.Slots.First(s => s.Side == SlotSide.Inside && ShipDesignLayout.CategoryOf(
            design.Components.First(c => c.design.UniqueID == s.ComponentDesignId).design) != CoreCategory.Engines);
        var moved = pick with { Pinned = true, RectM = pick.RectM with { Centre = new Vec2(pick.RectM.Centre.X + 100, 0) } };
        design.Layout = first with { Slots = first.Slots.Select(s => s.SlotId == moved.SlotId ? moved : s).ToList() };

        var second = design.Relayout(data);
        Assert.That(second.LayoutVersion, Is.EqualTo(first.LayoutVersion + 1));
        Assert.That(second.Find(moved.SlotId)!.RectM, Is.EqualTo(moved.RectM));
        Assert.That(second.Find(moved.SlotId)!.Pinned, Is.True);
        Assert.That(design.GetOrCreateLayout(data), Is.SameAs(second), "a layout that still fits the design is kept");
    }

    [Test]
    public void ADesignWithoutALayout_LoadsAndGetsOneWhenHit_AndALayoutSurvivesTheSave()
    {
        var withLayout = BiggestDesign();
        var saved = withLayout.GetOrCreateLayout(_game.StartingGameData);
        var without = _info.ShipDesigns.Values.First(d => d != withLayout);
        without.Layout = null;

        var loaded = Game.Load(Game.Save(_game));
        var loadedInfo = Blob<FactionInfoDB>(loaded.Factions[_faction.Id]);
        var loadedWithout = loadedInfo.ShipDesigns[without.UniqueID];
        Assert.That(loadedWithout.Layout, Is.Null);
        Assert.That(loadedWithout.LayoutVersion, Is.EqualTo(0));

        var back = loadedInfo.ShipDesigns[withLayout.UniqueID].Layout;
        Assert.That(back, Is.Not.Null);
        Assert.That(back!.Slots, Is.EqualTo(saved.Slots));
        Assert.That(back.ArmorOutlineM, Is.EqualTo(saved.ArmorOutlineM));
        Assert.That(back.SliceDepthM, Is.EqualTo(saved.SliceDepthM));
        Assert.That(back.LayoutVersion, Is.EqualTo(saved.LayoutVersion));

        var planet = Blob<ColonyInfoDB>(loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id)).PlanetEntity;
        var ship = ShipFactory.CreateShip(loadedWithout, loaded.Factions[_faction.Id], planet, "Loaded");
        var scene = ShipSceneBuilder.Build(ship);
        Assert.That(scene.Slices[0].Blocks, Is.Not.Empty);
        Assert.That(loadedWithout.Layout, Is.Not.Null);
    }

    [Test]
    public void AShipWithAPartTheDesignDoesNotPlace_GetsItsOwnLayout()
    {
        var design = BiggestDesign();
        var ship = NewShip(design);
        var extra = new ComponentInstance(design.Components[0].design);
        ship.AddComponent(extra);
        var scene = ShipSceneBuilder.Build(ship);
        Assert.That(scene.Slices[0].Blocks.Select(b => b.SlotId), Has.Member(extra.SlotId));
        Assert.That(scene.LayoutVersion, Is.EqualTo(design.LayoutVersion + 1));
        Assert.That(ShipSceneBuilder.Build(ship).SceneHash, Is.EqualTo(scene.SceneHash));
    }

    [Test]
    public void TurnedSolarWingsAndGuns_GiveBlocksInsideTheirPlacement_TurnedWithThem()
    {
        // Side wings: the Sensor Sat's panels go on the spine by default, so mount them on the sides.
        var sat = _info.ShipDesigns.Values.Single(d => d.Name == "Sensor Sat").Clone(_info);
        var names = ShipDesignLayout.SlotNames(sat);
        sat.SetSideMountSlots(names.Keys.Where(id => id.Contains(":default-design_solarpanel", StringComparison.Ordinal)).ToList(), _game.StartingGameData);
        var scene = ShipSceneBuilder.Build(NewShip(sat));
        var solar = sat.Layout!.Slots.Where(s => s.ComponentDesignId.StartsWith("default-design_solarpanel", StringComparison.Ordinal)).ToList();
        Assert.That(solar.Select(s => s.RotationDeg), Has.Member(180), "a starboard wing is turned half way");
        foreach (var slot in solar)
        {
            var blocks = scene.Slices[0].Blocks.Where(b => b.SlotId == slot.SlotId).ToList();
            Assert.That(blocks, Is.Not.Empty, names[slot.SlotId]);
            var r = slot.RectM;
            foreach (var b in blocks)
            {
                Assert.That(b.BoundsM.X, Is.GreaterThanOrEqualTo(r.MinX - 1e-9));
                Assert.That(b.BoundsM.MaxX, Is.LessThanOrEqualTo(r.MaxX + 1e-9));
                Assert.That(b.BoundsM.Y, Is.GreaterThanOrEqualTo(r.MinY - 1e-9));
                Assert.That(b.BoundsM.MaxY, Is.LessThanOrEqualTo(r.MaxY + 1e-9));
            }
            // The panel zone is drawn on the wing's root side, so on either flank it starts at the hull.
            if (r.Centre.Y > 0)
                Assert.That(blocks.Min(b => b.BoundsM.Y), Is.EqualTo(r.MinY).Within(1e-9), names[slot.SlotId]);
            else
                Assert.That(blocks.Max(b => b.BoundsM.MaxY), Is.EqualTo(r.MaxY).Within(1e-9), names[slot.SlotId]);
        }

        var gunship = _info.ShipDesigns.Values.Single(d => d.Name == "Sanctum Adroit Gunship").Clone(_info);
        string laser = ShipFactory.SlotId(0, _info.ComponentDesigns["default-design-laser-weapon"]);
        var box = gunship.Layout!.ArmorOutlineM.Bounds;
        ShipDesignLayout.MoveSlot(gunship, laser, ShipDesignLayout.MirrorTwinOf(gunship.Layout, laser), 5, box.MaxY + 1);
        ShipDesignLayout.DropSlot(gunship, laser, _game.StartingGameData, snap: true, twinId: ShipDesignLayout.MirrorTwinOf(gunship.Layout!, laser));
        var gun = gunship.Layout!.Find(laser)!;
        Assert.That(gun.RotationDeg, Is.EqualTo(90));
        var gunBlocks = ShipSceneBuilder.Build(NewShip(gunship)).Slices[0].Blocks.Where(b => b.SlotId == laser).ToList();
        Assert.That(gunBlocks, Is.Not.Empty);
        foreach (var b in gunBlocks)
        {
            Assert.That(b.BoundsM.X, Is.GreaterThanOrEqualTo(gun.RectM.MinX - 1e-9));
            Assert.That(b.BoundsM.MaxX, Is.LessThanOrEqualTo(gun.RectM.MaxX + 1e-9));
            Assert.That(b.BoundsM.Y, Is.GreaterThanOrEqualTo(gun.RectM.MinY - 1e-9));
            Assert.That(b.BoundsM.MaxY, Is.LessThanOrEqualTo(gun.RectM.MaxY + 1e-9));
        }
        double spanX = gunBlocks.Max(b => b.BoundsM.MaxX) - gunBlocks.Min(b => b.BoundsM.X);
        double spanY = gunBlocks.Max(b => b.BoundsM.MaxY) - gunBlocks.Min(b => b.BoundsM.Y);
        Assert.That(spanY, Is.GreaterThan(spanX), "the turned gun runs out from the flank");
    }

    [Test]
    public void Modules_CarryTheDesignsNamesRolesAndSizes_AndTheHullItsDiameter()
    {
        var design = BiggestDesign();
        var ship = NewShip(design);
        var scene = ShipSceneBuilder.Build(ship);
        var instances = Blob<ComponentInstancesDB>(ship).BySlot;
        var modules = scene.Modules!;

        var slots = scene.Slices[0].Blocks.Where(b => b.Contents != BlockContents.Armor).Select(b => b.SlotId).Distinct().OrderBy(s => s, StringComparer.Ordinal);
        Assert.That(modules.Select(m => m.SlotId), Is.EqualTo(slots), "one module per placed slot and per structural support, slot id order");
        foreach (var m in modules.Where(m => !ShipSupports.IsSupportSlot(m.SlotId)))
        {
            var part = instances[m.SlotId].Design;
            Assert.That(m.DesignId, Is.EqualTo(part.UniqueID));
            Assert.That(m.Role, Is.EqualTo(DamageRoles.Of(part)));
            Assert.That(m.MassKg, Is.EqualTo((double)part.MassPerUnit));
            Assert.That(m.VolumeM3, Is.EqualTo(part.VolumePerUnit));
            Assert.That(m.Crew, Is.EqualTo(part.CrewReq));
            bool repeated = modules.Count(o => o.DesignId == m.DesignId) > 1;
            Assert.That(m.Name, repeated ? Does.StartWith(part.Name + " #") : Is.EqualTo(part.Name));
        }
        Assert.That(modules.Select(m => m.Name), Is.Unique, "a repeated design is numbered");
        Assert.That(modules.Where(m => !ShipSupports.IsSupportSlot(m.SlotId) && IsFuelTank(Blob<ComponentInstancesDB>(ship).BySlot[m.SlotId].Design)).Select(m => m.Role),
            Is.All.EqualTo(ModuleRole.FuelTank));
        Assert.That(modules.Any(m => m.Role is ModuleRole.Weapon or ModuleRole.PointDefence or ModuleRole.Launcher), Is.True,
            $"the biggest quickstart design ({design.Name}) is armed: " + string.Join(", ", modules.Select(m => $"{m.Name}={m.Role}")));
        Assert.That(modules.Where(m => m.Role == ModuleRole.Sensor).Select(m => m.Mount), Is.All.EqualTo(ModuleMount.Surface));

        var hull = scene.Hull!;
        Assert.That(hull.DiameterM, Is.EqualTo(scene.Slices[0].DepthM * 4 / Math.PI).Within(1e-9));
        var outline = scene.Slices[0].ArmorOutlineM;
        Assert.That(hull.LengthM, Is.EqualTo(outline.Max(v => v.X) - outline.Min(v => v.X)).Within(1e-9));
        Assert.That(hull.Stations.Select(st => st.XM), Is.Ordered.And.Unique);
        // Job component-shapes: a station is never taller than the diameter, but may stand taller than it is wide where a part's
        // own height needs it (the hull fits round the part).
        Assert.That(hull.Stations.Select(st => st.HalfHeightM), Is.All.LessThanOrEqualTo(hull.DiameterM / 2 + 1e-9));

        var plates = scene.Geometry3D!.Plates;
        if (plates.Count > 0)
        {
            Assert.That(plates.Select(p => p.SlotId), Is.All.StartWith(ShipSceneBuilder.ArmorPrefix));
            Assert.That(plates.Select(p => p.Zone), Does.Contain(HullZone.Broadside).And.Contain(HullZone.Stern));
            Assert.That(plates.Select(p => p.Layer), Is.All.EqualTo(0));
        }
    }

    [Test]
    public void Roles_ComeFromTheAttributes_FirstMatchFirst()
    {
        foreach (var part in _info.ComponentDesigns.Values)
        {
            var all = DamageRoles.All(part);
            Assert.That(DamageRoles.Of(part), Is.EqualTo(all.Count > 0 ? all[0] : ModuleRole.Other), part.Name);
            Assert.That(all, Is.Unique);
            if (part.HasAttribute<Pulsar4X.Weapons.PointDefenceAtb>())
                Assert.That(all[0], Is.EqualTo(ModuleRole.PointDefence), part.Name);
            if (IsFuelTank(part))
                Assert.That(all, Does.Contain(ModuleRole.FuelTank), part.Name);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Belt armour (item 75): a design has one thickness of armour on its sides and one on its top and bottom. Which panel has which
/// (<see cref="ArmorFaces"/>), what each weighs and costs, and what both damage engines meet there; closed bay doors are side armour.
/// On the Warp Tech start's Freighter, in steel.
/// </summary>
[TestFixture]
[NonParallelizable]
public class BeltArmourTests
{
    Game _game = null!;
    FactionInfoDB _info = null!;
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _info = created.Faction.Blob<FactionInfoDB>();
        _data = _game.StartingGameData;
    }

    /// <summary>The Δv the ship designer shows, m/s: full tanks of the engines' fuel over the design's mass.</summary>
    internal static double DesignerDeltaV(ShipDesign design, FactionInfoDB info)
    {
        var engine = design.Components.Last(c => c.count > 0 && c.design.HasAttribute<NewtonionThrustAtb>()).design.GetAttribute<NewtonionThrustAtb>();
        var fuel = info.Data.CargoGoods.GetAny(engine.FuelType)!;
        double fuelKg = StorageSpaceProcessor.CalculatedMaxStorage(design)[fuel.CargoTypeID] / fuel.VolumePerUnit * fuel.MassPerUnit;
        return engine.ExhaustVelocity * Math.Log((design.MassPerUnit + fuelKg) / design.MassPerUnit);
    }

    ShipDesign Freighter(float sideMm, float? topBottomMm = null, string armour = "stainless-steel-armor")
        => new(_info, "Belt Test", new List<(ComponentDesign design, int count)>(_info.ShipDesigns["default-ship-design-freighter"].Components),
            (_data.Armor[armour], sideMm), armorTopBottom: topBottomMm);

    // ---- the panels ----

    [TestCase(0, 0, 1, true, TestName = "Panel_FlatTop_IsTopOrBottom")]
    [TestCase(0, 0, -3, true, TestName = "Panel_FlatBottom_IsTopOrBottom_AtAnyLength")]
    [TestCase(0, 1, 0, false, TestName = "Panel_Upright_IsSide")]
    [TestCase(1, 0, 0, false, TestName = "Panel_BowCap_IsSide")]
    [TestCase(-1, 0, 0, false, TestName = "Panel_SternCap_IsSide")]
    [TestCase(0, 1, 1, true, TestName = "Panel_At45Degrees_IsTopOrBottom")]
    [TestCase(0, -1, -1, true, TestName = "Panel_At45DegreesBelow_IsTopOrBottom")]
    [TestCase(0, 1, 0.99, false, TestName = "Panel_JustUpright_IsSide")]
    [TestCase(1, 1, 1.4, false, TestName = "Panel_SlopedBow_IsSide")]
    [TestCase(1, 1, 1.5, true, TestName = "Panel_FlatterBow_IsTopOrBottom")]
    [TestCase(0, 0, 0, false, TestName = "Panel_WithNoArea_IsSide")]
    public void Panel(double x, double y, double z, bool topOrBottom)
        => Assert.That(ArmorFaces.IsTopOrBottom(new Vec3d(x, y, z)), Is.EqualTo(topOrBottom));

    // ---- mass and cost ----

    [Test]
    [Category("FastCheck")]
    public void Mass_IsEachPanelsAreaTimesItsOwnThickness_AndTheMaterialFollows()
    {
        // All of the same greatest thickness, so of the same layout and skin.
        ShipDesign both = Freighter(20, 20), sides = Freighter(20, 0), flat = Freighter(0, 20), mixed = Freighter(20, 5);
        var (sideM2, topBottomM2) = ShipDesign.HullSkinAreaM2(ShipSceneBuilder.BuildForDesign(both, _data)!.Hull!);
        double density = ShipDesign.ArmorDensity(both.Armor.type, _info.Data.CargoGoods, _data);
        Assert.That(sideM2, Is.GreaterThan(0));
        Assert.That(topBottomM2, Is.GreaterThan(0));
        Assert.That(sides.ArmorMassKg, Is.EqualTo(sideM2 * 0.020 * density).Within(1e-6).Percent);
        Assert.That(flat.ArmorMassKg, Is.EqualTo(topBottomM2 * 0.020 * density).Within(1e-6).Percent);
        Assert.That(both.ArmorMassKg, Is.EqualTo(sides.ArmorMassKg + flat.ArmorMassKg).Within(1e-6).Percent);
        Assert.That(mixed.ArmorMassKg, Is.EqualTo(sides.ArmorMassKg + flat.ArmorMassKg / 4).Within(1e-6).Percent);
        Assert.That(mixed.MassPerUnit - sides.MassPerUnit, Is.EqualTo(flat.ArmorMassKg / 4).Within(1));

        // The same parts and layout, so the costs differ by the armour's alone.
        string resource = both.Armor.type.ResourceID;
        double unitKg = _info.Data.CargoGoods.GetAny(resource)!.MassPerUnit;
        Assert.That(mixed.ResourceCosts[resource] - sides.ResourceCosts[resource], Is.EqualTo(flat.ArmorMassKg / 4 / unitKg).Within(1));
        Assert.That(both.ResourceCosts[resource] - mixed.ResourceCosts[resource], Is.EqualTo(flat.ArmorMassKg * 3 / 4 / unitKg).Within(1));
    }

    [Test]
    public void OneThickness_IsBoth_AndMatchesTwoEqualOnes()
    {
        ShipDesign one = Freighter(8), two = Freighter(8, 8);
        Assert.That(one.ArmorTopBottomMm, Is.EqualTo(8));
        var (sideM2, topBottomM2) = ShipDesign.HullSkinAreaM2(ShipSceneBuilder.BuildForDesign(one, _data)!.Hull!);
        Assert.That(one.ArmorMassKg, Is.EqualTo((sideM2 + topBottomM2) * 0.008 * ShipDesign.ArmorDensity(one.Armor.type, _info.Data.CargoGoods, _data)).Within(1e-6).Percent,
            "the single thickness over the whole skin");
        Assert.That(two.MassPerUnit, Is.EqualTo(one.MassPerUnit));
        Assert.That(two.ResourceCosts, Is.EqualTo(one.ResourceCosts));
        Assert.That(AerobrakeHeatLimit.Of(two, _data), Is.EqualTo(AerobrakeHeatLimit.Of(one, _data)));
        Assert.That(Plates(two), Is.EqualTo(Plates(one)));
        Assert.That(ShipDesignEdit.IsDesignChange(one, one.Name, one.Components, one.Armor.type, 8, one.Tanker, one.Station, one.Hull, 8), Is.False, "the designer saves both numbers");
        Assert.That(ShipDesignEdit.IsDesignChange(one, one.Name, one.Components, one.Armor.type, 8, one.Tanker, one.Station, one.Hull, 7), Is.True);
    }

    List<(string?, HullZone, double)> Plates(ShipDesign design)
        => ShipSceneBuilder.BuildForDesign(design, _data)!.Geometry3D!.Plates.Select(p => (p.SlotId, p.Zone, p.ThicknessM)).ToList();

    [Test]
    public void AClone_KeepsBoth_AndTheSceneChangesWithEither()
    {
        var design = Freighter(20, 5);
        var clone = design.Clone(_info);
        Assert.That((clone.Armor.thickness, clone.ArmorTopBottom), Is.EqualTo((20f, 5f)));
        Assert.That(clone.MassPerUnit, Is.EqualTo(design.MassPerUnit));
        var plates = Plates(design);
        Assert.That(plates.Where(p => p.Item2 is HullZone.Dorsal or HullZone.Ventral).Select(p => p.Item3), Is.EqualTo(new[] { 0.005, 0.005 }));
        Assert.That(plates.Where(p => p.Item2 is not (HullZone.Dorsal or HullZone.Ventral)).Select(p => p.Item3), Is.All.EqualTo(0.020));

        string before = ShipSceneBuilder.BuildForDesign(design, _data)!.SceneHash;
        design.ArmorTopBottom = 6;
        design.Recalculate(_info);
        Assert.That(ShipSceneBuilder.BuildForDesign(design, _data)!.SceneHash, Is.Not.EqualTo(before), "an engine's saved state of the old armour is not used");
        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, _data)!);
        foreach (var plate in model.Plates)
            Assert.That(plate.ThicknessMm, Is.EqualTo(ArmorFaces.IsTopOrBottom(plate.Normal) ? 6 : 20).Within(1e-9), $"{plate.Zone} {plate.Normal}");
    }

    [Test]
    public void OneFaceBare_IsStillArmoured_AndBrakesAsItsWeakestFace()
    {
        ShipDesign belt = Freighter(10, 0), flat = Freighter(0, 10), bare = Freighter(0, 0);
        Assert.That(belt.IsUnarmoured, Is.False);
        Assert.That(flat.IsUnarmoured, Is.False);
        Assert.That(bare.IsUnarmoured, Is.True);
        Assert.That(Plates(bare), Is.Empty);
        double bareLimit = AerobrakeHeatLimit.Of(bare, _data);
        Assert.That(AerobrakeHeatLimit.Of(belt, _data), Is.EqualTo(bareLimit), "a bare top is as the bare hull");
        Assert.That(AerobrakeHeatLimit.Of(flat, _data), Is.EqualTo(bareLimit));
        Assert.That(AerobrakeHeatLimit.Of(Freighter(10, 3), _data), Is.EqualTo(AerobrakeHeatLimit.Of(_data.Armor["stainless-steel-armor"], 3, _data)));
    }

    /// <summary>The Warp Tech Starship's Δv was 12,382 m/s before its armour's mass came from the layout's skin (overlap audit M3).</summary>
    [Test]
    [Category("FastCheck")]
    public void TheWarpTechStarship_HasArmourAllRound_AndItsDeltaV()
    {
        var starship = _info.ShipDesigns["default-ship-design-starship"];
        double deltaV = DesignerDeltaV(starship, _info);
        TestContext.Out.WriteLine($"{starship.Armor.thickness}/{starship.ArmorTopBottomMm} mm, {starship.MassPerUnit} kg, Δv {deltaV:F0} m/s");
        Assert.That(deltaV, Is.EqualTo(12382).Within(15).Percent);
        Assert.That(starship.ArmorTopBottomMm, Is.GreaterThan(0));
        Assert.That(starship.Armor.thickness, Is.GreaterThan(starship.ArmorTopBottomMm));
    }

    // ---- combat ----

    /// <summary>What one hit does to the whole ship: health lost over the parts, and the health of the armour plates it hurt.</summary>
    (double Parts, Dictionary<string, float> Armour) Fire(string engineId, ShipDesign design, Vec3d at, Vec3d direction)
    {
        var engine = _game.Damage.Registry.Create(engineId, new DamageEngineContext(new Dictionary<string, string> { ["ds3d.gas"] = "false" }, 1, null));
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var health = design.Layout!.Slots.Select(s => s.SlotId)
            .Concat(scene.Slices[0].Blocks.Where(b => b.Contents == BlockContents.Armor).Select(b => b.SlotId)).Distinct().ToDictionary(id => id, _ => 1f);
        var prior = new ShipDamageState(engine.Info.Id, engine.Info.Version, scene.SceneHash, engine.Info.Id, health, null, 0);
        var hit = new KineticHit(new ImpactGeometry(null, at - direction * 100, direction), RoundKg, direction * RoundMs);
        var result = engine.Resolve(engine.PrepareScene(scene, prior), new DamageBatch("ship", 7, new DamageEvent[] { hit }, new DateTime(2050, 1, 1)), DamageBudget.Unlimited);
        Assert.That(result.Status, Is.EqualTo(DamageStatus.Completed), result.Message);
        Assert.That(result.EngineId, Is.EqualTo(engineId));
        return (result.Components.Where(c => !ShipArmor.IsArmorSlot(c.SlotId)).Sum(c => c.PriorHealth - c.NewHealth),
            result.Components.Where(c => ShipArmor.IsArmorSlot(c.SlotId)).ToDictionary(c => c.SlotId, c => c.NewHealth));
    }

    /// <summary>A round that 60 mm of steel stops and 1 mm does not.</summary>
    const double RoundKg = 0.2, RoundMs = 800;

    static readonly Vec3d Down = new(0, 0, -1), Up = new(0, 0, 1), ToStarboard = new(0, -1, 0);

    [TestCase("simple")]
    [TestCase("damagesim3d")]
    public void AHit_MeetsTheThicknessOfTheFaceItStrikes(string engine)
    {
        // The same greatest thickness each, so the same layout: only the plates differ.
        ShipDesign thick = Freighter(60, 60), belt = Freighter(60, 1), flat = Freighter(1, 60), thin = Freighter(1, 1);
        double x = thick.Layout!.Slots.Single(s => s.ComponentDesignId.Contains("cargo-hold")).RectM.MinX + 1;
        double Parts(ShipDesign design, Vec3d direction) => Fire(engine, design, new Vec3d(x, 0, 0), direction).Parts;
        foreach (var direction in new[] { Down, Up })
        {
            double thin60 = Parts(belt, direction), thick60 = Parts(thick, direction);
            TestContext.Out.WriteLine($"{engine} {direction}: 60/60 {thick60:G4}, 60/1 {thin60:G4}, 1/60 {Parts(flat, direction):G4}, 1/1 {Parts(thin, direction):G4}");
            Assert.That(thin60, Is.GreaterThan(thick60), "1 mm on top stops less than 60");
            Assert.That(Parts(flat, direction), Is.EqualTo(thick60).Within(1e-6), "60 mm on top stops the same whatever the sides have");
        }
        {
            double thin60 = Parts(flat, ToStarboard), thick60 = Parts(thick, ToStarboard);
            TestContext.Out.WriteLine($"{engine} side: 60/60 {thick60:G4}, 60/1 {Parts(belt, ToStarboard):G4}, 1/60 {thin60:G4}, 1/1 {Parts(thin, ToStarboard):G4}");
            Assert.That(thin60, Is.GreaterThan(thick60), "1 mm on the sides stops less than 60");
            Assert.That(Parts(belt, ToStarboard), Is.EqualTo(thick60).Within(1e-6), "a 60 mm belt stops the same whatever the top has");
        }
    }

    [TestCase("simple")]
    [TestCase("damagesim3d")]
    public void AHitOnTheBareFace_MeetsNoArmour(string engine)
    {
        ShipDesign belt = Freighter(60, 0), flat = Freighter(0, 60), thick = Freighter(60, 60);
        double x = thick.Layout!.Slots.Single(s => s.ComponentDesignId.Contains("cargo-hold")).RectM.MinX + 1;
        var at = new Vec3d(x, 0, 0);
        Assert.That(Fire(engine, belt, at, Down).Parts, Is.GreaterThan(Fire(engine, thick, at, Down).Parts));
        Assert.That(Fire(engine, flat, at, ToStarboard).Parts, Is.GreaterThan(Fire(engine, thick, at, ToStarboard).Parts));
    }

    [TestCase("simple", "shuttlebay")]
    [TestCase("simple", "cargo-hold")]
    [TestCase("damagesim3d", "shuttlebay")]
    [TestCase("damagesim3d", "cargo-hold")]
    public void AClosedBayDoor_StopsAHitLikeTheArmourRoundIt(string engine, string bay)
    {
        ShipDesign thick = Freighter(60), thin = Freighter(1, 60);
        var slot = thick.Layout!.Slots.First(s => s.ComponentDesignId.Contains(bay));
        var doors = BayDoorSpans.Of(thick.Layout, ShipDesignLayout.SlotInputs(thick, _data), ShipDesignLayout.StyleFor(thick).BulkheadGapM);
        var door = doors.First(d => d.SlotId == slot.SlotId && d.Side > 0);
        string plate = ShipArmorBreaches.Plates(thick.Layout.ArmorOutlineM, doors)
            .Single(p => p.Y0 + p.Y1 > 0 && Math.Min(p.X0, p.X1) >= door.MinX - 1e-6 && Math.Max(p.X0, p.X1) <= door.MaxX + 1e-6).Id;
        var at = new Vec3d((door.MinX + door.MaxX) / 2, 0, 0);

        var closed = Fire(engine, thick, at, ToStarboard);
        var through = Fire(engine, thin, at, ToStarboard);
        TestContext.Out.WriteLine($"{engine} {bay} {plate}: 60 mm {closed.Parts:G4} [{string.Join(", ", closed.Armour)}], 1 mm {through.Parts:G4} [{string.Join(", ", through.Armour)}]");
        Assert.That(through.Parts, Is.GreaterThan(closed.Parts), "the door is as thick as the side it is in");
        Assert.That(through.Armour.Keys, Does.Contain(plate), "the door's own plate takes the wear");

        // Beside the door, on the same flat side, the hull does the same.
        var hull = ShipArmorBreaches.Plates(thick.Layout.ArmorOutlineM, doors)
            .Where(p => p.Y0 == p.Y1 && Math.Abs(p.Y0 - door.ArmourY) < 1e-6 && !doors.Any(d => d.Side > 0 && Math.Min(p.X0, p.X1) < d.MaxX - 1e-6 && Math.Max(p.X0, p.X1) > d.MinX + 1e-6))
            .OrderByDescending(p => Math.Abs(p.X0 - p.X1)).First();
        var beside = Fire(engine, thick, new Vec3d((hull.X0 + hull.X1) / 2, 0, 0), ToStarboard);
        Assert.That(beside.Parts, Is.EqualTo(closed.Parts).Within(0.01));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Names;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The simple engine's kinetic wreck energy, calibrated against sandsim Pass 2: a 2 GJ rod (10 kg at 20 km/s) into the
/// nose or broadside of a fresh Expanse Flashpoint Xerxes or Medina. Checks the ballpark, not exact values: one wreck
/// energy cannot fit all four hits, because simple counts cargo contents in a slot's mass and sandsim does not.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SimpleDamageEngineCalibrationTests
{
    static Game _game = null!;

    [OneTimeSetUp]
    public void LoadFlashpoint()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
    }

    static ShipScene Scene(string name)
    {
        var ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .First(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName.Contains(name, StringComparison.OrdinalIgnoreCase));
        return ShipSceneBuilder.Build(ship);
    }

    /// <summary>
    /// Health left per slot after one 2 GJ rod hit (slots the hit did not touch are absent, i.e. 1); a broadside crosses the ship
    /// at <paramref name="atX"/> (amidships by default).
    /// </summary>
    static Dictionary<string, float> RodHit(ShipScene scene, bool broadside, double atX = 0)
    {
        var slice = scene.Slices[0];
        double halfL = slice.ArmorOutlineM.Count > 0 ? slice.ArmorOutlineM.Max(v => v.X) : slice.WidthM / 2;
        double halfB = slice.ArmorOutlineM.Count > 0 ? slice.ArmorOutlineM.Max(v => v.Y) : slice.HeightM / 2;
        var hit = broadside
            ? new KineticHit(new ImpactGeometry(null, new Vec3d(atX, halfB + 50, 0), new Vec3d(0, -1, 0)), 10, new Vec3d(0, -20000, 0))
            : new KineticHit(new ImpactGeometry(null, new Vec3d(halfL + 50, 0, 0), new Vec3d(-1, 0, 0)), 10, new Vec3d(-20000, 0, 0));
        var engine = new SimpleDamageEngineFactory().Create(new DamageEngineContext(new Dictionary<string, string>(), 1));
        using var prepared = engine.PrepareScene(scene, null);
        var result = engine.Resolve(prepared, new DamageBatch("calibration", 1, new DamageEvent[] { hit }, new DateTime(2050, 1, 1)), DamageBudget.Unlimited);
        return result.Components.ToDictionary(c => c.SlotId, c => c.NewHealth);
    }

    static float H(Dictionary<string, float> health, string slotPart)
        => health.Where(kv => kv.Key.Contains(slotPart)).Select(kv => kv.Value).DefaultIfEmpty(1f).Min();

    static int Hurt(Dictionary<string, float> health) => health.Count(kv => kv.Value < 1f);

    [Test]
    public void XerxesNose_ChipsTheBridge_WithoutWreckingTheShipBehindIt()
    {
        var h = RodHit(Scene("Xerxes"), broadside: false);
        float bridge = H(h, "bridge");
        Assert.That(bridge, Is.InRange(0.75f, 0.98f), "sandsim Pass 2 leaves the bridge at 0.917");
        Assert.That(Hurt(h), Is.LessThanOrEqualTo(2), "only the bridge (and the nose sensor ahead of it) are reached; at 1e5 J/kg six components died");
        Assert.That(h.Values.Count(v => v <= 0f), Is.LessThanOrEqualTo(1), "at most the small nose sensor is destroyed");
    }

    [Test]
    public void MedinaNose_DestroysTheNoseSensor_AndChipsTheFleetBridge()
    {
        var h = RodHit(Scene("Medina"), broadside: false);
        Assert.That(H(h, "sensor"), Is.EqualTo(0f), "sandsim Pass 2 destroys the nose sensor");
        Assert.That(H(h, "bridge"), Is.InRange(0.75f, 0.98f), "sandsim Pass 2 leaves the fleet bridge at 0.891");
        Assert.That(Hurt(h), Is.LessThanOrEqualTo(2), "nothing behind the bridge is reached; at 1e5 J/kg nine components died");
    }

    [TestCase("Xerxes", "cargo-hold", 0.983f)]
    [TestCase("Medina", "cargo-hold", 0.945f)]
    public void Broadside_DoesNotDestroyTheCargoHold(string ship, string hold, float sandsim)
    {
        // Across the hold's middle, wherever the layout puts it (it moves when the parts round it change size). The hold is a thin
        // shell with its cargo in one sheet, so a rod that misses the sheet leaves it whole.
        var scene = Scene(ship);
        var slice = scene.Slices[0];
        var holdBlock = slice.Blocks.Where(b => b.SlotId.Contains(hold)).OrderByDescending(b => b.BoundsM.Width * b.BoundsM.Height).First();
        var h = RodHit(scene, broadside: true, holdBlock.BoundsM.Center.X);
        Assert.That(Hurt(h), Is.GreaterThan(0), "the rod hits something on its way");
        Assert.That(H(h, hold), Is.InRange(0.6f, 1f), $"{ship} cargo hold; sandsim Pass 2 leaves it at {sandsim}, at 1e5 J/kg it was destroyed");
        // A gun or launcher outside the hull, or a frame member (support), in the rod's way, may go; nothing else inside does.
        double halfB = slice.ArmorOutlineM.Max(v => v.Y);
        var lost = h.Where(kv => kv.Value <= 0f && !kv.Key.StartsWith("support") && slice.Blocks.Any(b => b.SlotId == kv.Key && Math.Abs(b.BoundsM.Center.Y) < halfB)).Select(kv => kv.Key);
        Assert.That(lost, Is.Empty, "nothing inside the hull is destroyed");
    }
}


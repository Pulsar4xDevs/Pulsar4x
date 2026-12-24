using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Tests.Colonies;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 7 (docs/plans/map-3d.md §2.4): the strike scenes read the generated surface. A colony's ground is the regolith
/// its body's surface has at the colony's place, in the 2D strike scene and the 3D site alike; the doom asteroid's Earth slice
/// has the sea the surface has at the impact point.
/// </summary>
[TestFixture]
[NonParallelizable]
public class StrikeSurfaceTests
{
    [Test]
    public void ColonyGround_IsTheSurfacesRegolithAtTheColony()
    {
        var (_, colony) = ColonyImpactTests.Quickstart();
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        var patch = ColonySurfacePatch.Of(colony);
        double surface = ColonyImpact.SurfaceOf(body)!.Sample(patch.LatitudeDeg, patch.LongitudeDeg).RegolithDepthM;
        double expected = Math.Clamp(surface, ColonySceneBuilder.MinRegolithM, ColonySceneBuilder.MaxRegolithM);
        Assert.That(ColonySceneBuilder.RegolithAt(colony), Is.EqualTo(expected));
        Assert.That(expected, Is.Not.EqualTo(ColonySceneBuilder.RegolithM), "the quickstart's Earth site is not the old fixed depth, so this test sees the change");

        var site = ColonySite3DBuilder.Build(colony);
        var regolith = site.Ground.Single(g => g.SlotId == ColonySceneBuilder.RegolithSlot);
        Assert.That(regolith.BottomM, Is.EqualTo(-expected));
        Assert.That(site.Ground.Single(g => g.SlotId == ColonySceneBuilder.RockSlot).TopM, Is.EqualTo(-expected));

        var scene = ColonySceneBuilder.Build(colony);
        var regolithBlocks = scene.Slices[0].Blocks.Where(b => b.SlotId == ColonySceneBuilder.RegolithSlot).ToList();
        Assert.That(regolithBlocks, Is.Not.Empty);
        Assert.That(regolithBlocks.Min(b => b.BoundsM.Y), Is.EqualTo(-expected).Within(1e-9));

        var strike = ColonyStrikeSite.Build(colony, new[] { GroundStrike.Installations(colony).First().SlotId! });
        Assert.That(strike.Scene.Slices[0].Blocks.Where(b => b.SlotId == ColonySceneBuilder.RegolithSlot).Min(b => b.BoundsM.Y), Is.EqualTo(-expected).Within(1e-9));
    }

    [Test]
    public void EarthSlice_HasTheSeaOfTheImpactPoint_NoneOnLand()
    {
        var (game, colony) = ColonyImpactTests.Quickstart();
        // The doom rock as it lands: 1 km, 2,865 kg/m3, 17 km/s at 45 degrees from the north.
        var rock = new ColonyImpactSpec("rock", 1000, 17000, 0, 0, 45, 2865);
        CraterSection At(double oceanM) => EarthImpactSlice.Section(rock, 0, 6.371e6, 9.81, oceanM, 2);
        var land = At(0);
        var sea = At(EarthImpactSlice.OceanRealM);
        Assert.That(land.Cells.Contains(CraterSectionCell.Water), Is.False, "no sea on land");
        Assert.That(land.WaterDepthM, Is.EqualTo(0));
        Assert.That(sea.Cells.Contains(CraterSectionCell.Water), Is.True, "the crater is drawn refilled");
        Assert.That(sea.WaterDepthM, Is.EqualTo(EarthImpactSlice.OceanRealM));
        Assert.That(sea.RockImpactSpeedMs, Is.LessThan(land.RockImpactSpeedMs), "the sea slows the rock");
        Assert.That(sea.FinalDiameterM, Is.LessThan(land.FinalDiameterM));
        Assert.That(land.IsComplex, Is.True);
        Assert.That(land.Invalid, Is.Empty);
        Assert.That(land.RegolithM, Is.EqualTo(2));
        // A crater metres across shows the regolith (on a 1 km rock's cut, 2 m is under one cell).
        var round = EarthImpactSlice.Section(new ColonyImpactSpec("round", 0.5, 10000, 0, 0, 45, 7850), 0, 6.371e6, 9.81, 0, 2);
        Assert.That(round.Cells.Contains(CraterSectionCell.Regolith), Is.True, "the ground's regolith is drawn");
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"land: {land.FinalDiameterM / 1000:0.00} km x {land.FinalDepthM:0} m, rim {land.RimHeightM:0} m; 4 km sea: {sea.FinalDiameterM / 1000:0.00} km, rock at {sea.RockImpactSpeedMs / 1000:0.0} km/s"));

        // The sea the surface has: none without a surface means the old default; under Earth HQ it is the generated sea's depth.
        Assert.That(EarthImpactSlice.OceanAt(null, new Vec3d(0, 0, 1)), Is.EqualTo(EarthImpactSlice.OceanRealM));
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyColonyInfoDB.PlanetEntity;
        var patch = ColonySurfacePatch.Of(colony);
        var surface = ColonyImpact.SurfaceOf(body)!;
        // The patch's up is in the system frame; the surface is read in the turning body's own (as DoomAsteroidStrike does).
        var ground = Pulsar4X.Galaxy.BodyOrientation.SurfaceUp(body, new Pulsar4X.Orbital.Vector3(patch.Up.X, patch.Up.Y, patch.Up.Z), colony.StarSysDateTime);
        Assert.That(EarthImpactSlice.OceanAt(surface, new Vec3d(ground.X, ground.Y, ground.Z)), Is.EqualTo(surface.Sample(patch.LatitudeDeg, patch.LongitudeDeg).WaterDepthM).Within(1e-6));
    }
}

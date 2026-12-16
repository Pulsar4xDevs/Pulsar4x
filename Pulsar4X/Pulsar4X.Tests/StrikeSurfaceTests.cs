using System;
using System.Linq;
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
        var body = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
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
        var data = game.StartingGameData;
        Assert.That(EarthImpactSlice.Build(data).SceneHash, Is.EqualTo("earth-impact-slice:v2"), "the default sea keeps its hash");

        var land = EarthImpactSlice.Build(data, 0);
        Assert.That(land.Slices[0].Blocks.Any(b => b.SlotId.StartsWith("ocean")), Is.False);
        Assert.That(land.Slices[0].WidthM, Is.EqualTo(EarthImpactSlice.DepthModelM(0)).Within(1e-9));
        Assert.That(land.SceneHash, Is.Not.EqualTo("earth-impact-slice:v2"));

        var shallow = EarthImpactSlice.Build(data, 1500);
        var ocean = shallow.Slices[0].Blocks.Where(b => b.SlotId.StartsWith("ocean")).ToList();
        Assert.That(ocean, Has.Count.EqualTo(EarthImpactSlice.Strips));
        Assert.That(ocean[0].BoundsM.Width, Is.EqualTo(1500 * EarthImpactSlice.LengthScale).Within(1e-9));
        var rock = new DoomsdayAsteroidDB { RadiusM = 500, MassKg = 1.4e12, ImpactSpeedMs = 17000 };
        Assert.That(EarthImpactSlice.Impactor(rock, 1500).Impact.EntryM.X, Is.EqualTo(EarthImpactSlice.DepthModelM(1500) / 2 + EarthImpactSlice.StandoffM).Within(1e-9),
            "the rock starts just above the slice's surface");

        // The sea the surface has: none without a surface means the old default; under Earth HQ it is the generated sea's depth.
        Assert.That(EarthImpactSlice.OceanAt(null, new Vec3d(0, 0, 1)), Is.EqualTo(EarthImpactSlice.OceanRealM));
        var body = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        var patch = ColonySurfacePatch.Of(colony);
        var surface = ColonyImpact.SurfaceOf(body)!;
        Assert.That(EarthImpactSlice.OceanAt(surface, patch.Up), Is.EqualTo(surface.Sample(patch.LatitudeDeg, patch.LongitudeDeg).WaterDepthM).Within(1e-6));
    }
}

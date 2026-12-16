using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Tests.Colonies;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 7 (docs/plans/map-3d.md §2.4): the strike scenes read the generated surface. A colony's ground is the regolith
/// its body's surface has at the colony's place, in the 2D strike scene and the 3D site alike.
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
}

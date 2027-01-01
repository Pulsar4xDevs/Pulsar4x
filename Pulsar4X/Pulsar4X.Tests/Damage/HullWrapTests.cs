using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Damage;

/// <summary>Designer overhaul phase 5 (trial, Q7): the 3D hull wraps the corners of the parts inside it.</summary>
[TestFixture]
[NonParallelizable]
public class HullWrapTests
{
    Game _game = null!;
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
        _game = created!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    [Test]
    public void NoPartInsideTheArmour_PokesThroughThe3DHull_AndTheEndsStayWhereTheyWere()
    {
        var data = _game.StartingGameData;
        foreach (var design in _info.ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data);
            if (scene?.Hull == null)
                continue;
            var inside = design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
            var pokes = HullPokeThrough.Measure(scene, inside);
            Assert.That(pokes.Select(p => $"{p.SlotId} {p.DepthM:0.00} m"), Is.Empty, design.Name);
            var outline = design.Layout.ArmorOutlineM.Vertices;
            Assert.That(scene.Hull.Stations[0].XM, Is.EqualTo(outline.Min(v => v.X)).Within(1e-9), design.Name + ": the stern stays where it was");
            double nose = outline.Max(v => v.X);
            double actualNose = scene.Hull.Stations[^1].XM;
            if (Math.Abs(actualNose - nose) > 1e-9)
            {
                // Item 47 R5: the hull closes in front of a bridge's lower block, which can reach the old plan's nose.
                var modules = scene.Geometry3D!.Modules;
                var decks = modules.Where(m => m.ZoneId == "observation-deck" && m.Solid != null).Select(m => m.SlotId).Distinct().ToList();
                Assert.That(decks, Is.Not.Empty, design.Name + ": only a bridge may extend the nose");
                Assert.That(actualNose, Is.GreaterThan(nose), design.Name + ": the nose must not move aft");
                double farthest = modules.Where(m => decks.Contains(m.SlotId) && m.Solid != null)
                    .SelectMany(m => HullPokeThrough.Points(m.Solid!)).Max(p => p.X);
                Assert.That(actualNose, Is.GreaterThan(farthest), design.Name + ": the nose closes in front of the bridge");
                Assert.That(actualNose - farthest, Is.LessThanOrEqualTo(3.5), design.Name + ": the nose extends only by the bridge's cover");
            }
        }
    }

    [Test]
    public void APointBesideAPointedNose_GrowsAStationOfItsOwn_AndTheTipStaysAPoint()
    {
        var hull = new HullBody3D(10, 4, 4, new[] { new HullStation(-5, 2, 2), new HullStation(3, 2, 2), new HullStation(5, 0, 0) });
        var block = new ZoneSolid3D(SolidForm.Cuboid, new Vec3d(3.5, 0, 0), new Vec3d(1, 0, 0), 1, 2.4, 2.4, 2.88);
        var wrapped = ShipSceneBuilder.Wrap(hull, new[] { block }, 0.1);

        Assert.That(wrapped.Stations[^1], Is.EqualTo(hull.Stations[^1]), "the tip is still a point");
        foreach (var corner in new[] { new Vec3d(4, 1.2, 1.2), new Vec3d(3, -1.2, -1.2) })
            Assert.That(HullPokeThrough.Outside(wrapped, corner), Is.EqualTo(0), $"{corner} is inside");
        Assert.That(wrapped.Stations.Count, Is.GreaterThan(hull.Stations.Count));
    }

    [Test]
    public void APartTallerThanTheDiameter_IsWrappedToo()
    {
        // The diameter is 4 m, but the part's own height has raised the stations to 2.3 m (ShipSceneBuilder.Tops).
        var hull = new HullBody3D(10, 6, 4, new[] { new HullStation(-5, 3, 2.3), new HullStation(5, 3, 2.3) });
        var block = new ZoneSolid3D(SolidForm.Cuboid, new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), 4, 4, 4.4, 70.4);
        var wrapped = ShipSceneBuilder.Wrap(hull, new[] { block }, 0.1);
        Assert.That(HullPokeThrough.Outside(wrapped, new Vec3d(2, 2, 2.2)), Is.EqualTo(0));
        Assert.That(HullPokeThrough.Outside(wrapped, new Vec3d(-2, -2, -2.2)), Is.EqualTo(0));
    }

    [Test]
    public void APartOnTheSideOfTheHull_StandsOnAPlateReachingInToTheSkin()
    {
        var hull = new HullBody3D(10, 4, 4, new[] { new HullStation(-5, 2, 2), new HullStation(5, 2, 2) });
        var plate = DesignModel3D.MountPlate(hull, new Vec3d(-1, -3, -1), new Vec3d(1, -2, 1), "armour");
        Assert.That(plate, Is.Not.Null);
        var s = plate!.Solid;
        Assert.That(s.CenterM.Y - s.WidthM / 2, Is.EqualTo(-2).Within(1e-9), "its outer face is the part's back (starboard side)");
        double innerY = s.CenterM.Y + s.WidthM / 2;
        foreach (double z in new[] { -1.0, 1.0 })
            Assert.That(HullPokeThrough.Outside(hull, new Vec3d(0, innerY, z)), Is.EqualTo(0), "its inner face lies under the skin at the part's top and bottom");
        Assert.That(s.HeightM, Is.EqualTo(2).Within(1e-9));
        Assert.That(s.LengthM, Is.EqualTo(2).Within(1e-9));

        Assert.That(DesignModel3D.MountPlate(hull, new Vec3d(-1, 1.5, -0.2), new Vec3d(1, 2.5, 0.2), "armour"), Is.Null, "a part sunk in the skin needs none");
        Assert.That(DesignModel3D.MountPlate(hull, new Vec3d(4.5, -0.5, -0.5), new Vec3d(6, 0.5, 0.5), "armour"), Is.Null, "nor one sunk in the nose");
    }

    [Test]
    public void APartOnAPointedNose_StandsOnAPlateReachingBackToWhereTheHullIsBroadEnough()
    {
        var hull = new HullBody3D(10, 4, 4, new[] { new HullStation(-5, 2, 2), new HullStation(3, 2, 2), new HullStation(5, 0, 0) });
        var plate = DesignModel3D.MountPlate(hull, new Vec3d(5, -0.4, -0.4), new Vec3d(6, 0.4, 0.4), "armour");
        Assert.That(plate, Is.Not.Null);
        var s = plate!.Solid;
        Assert.That(s.CenterM.X + s.LengthM / 2, Is.EqualTo(5).Within(1e-9), "it meets the part's aft face");
        double aft = s.CenterM.X - s.LengthM / 2;
        Assert.That(aft, Is.LessThan(5 - 0.3).And.GreaterThan(3), "it reaches back down the nose, not to the hull's middle");
        Assert.That(HullPokeThrough.Outside(hull, new Vec3d(aft, 0.4, 0.4)), Is.EqualTo(0), "its aft face lies inside the hull");
        Assert.That(s.WidthM, Is.EqualTo(0.8).Within(1e-9));
    }

    [Test]
    public void TheDesignersModel_GivesTheSideMountedPartsTheirPlates()
    {
        var data = _game.StartingGameData;
        int plates = 0;
        foreach (var design in _info.ShipDesigns.Values)
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data);
            if (scene?.Hull == null)
                continue;
            var model = DesignModel3D.From(scene);
            var mounts = scene.Modules!.ToDictionary(m => m.SlotId, m => m.Mount);
            foreach (var module in model.Modules)
            {
                // A plate is the one solid the model has beyond the scene's own for that part.
                var volumes = scene.Geometry3D!.Modules.Where(v => v.SlotId == module.SlotId).ToList();
                int own = volumes.Count(v => v.Solid != null);
                int extra = (module.Solids?.Count ?? 0) - own;
                if (ShipSupports.IsSupportSlot(module.SlotId))
                    continue; // a support's truss (phase 6)
                if (volumes.Any(v => v.ZoneId == "warp-ring"))
                    continue; // a warp ring's band, coil housings and pylons (WarpRingModel)
                if (mounts[module.SlotId] is ModuleMount.Surface or ModuleMount.Straddle)
                    plates += extra;
                else
                    Assert.That(extra, Is.LessThanOrEqualTo(0), $"{design.Name} {module.SlotId}: only outer parts get a plate");
            }
        }
        Assert.That(plates, Is.GreaterThan(0), "some stock part stands proud of the hull on a plate");
    }
}

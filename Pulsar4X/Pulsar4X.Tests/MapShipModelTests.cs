using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 6 (docs/plans/map-3d.md §2.3): ships as 3D models on the system map. One model per design layout, a coarse
/// model under the fine one, and a model that lands on screen where the flat hull outline does.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MapShipModelTests
{
    static (Game game, StarSystem system) NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        return (created.Game, created.System);
    }

    [Test]
    public void Model_IsBuiltOncePerDesign_CoarseUnderFine()
    {
        var (game, system) = NewGame();
        var data = game.StartingGameData;
        var ships = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Layout != null).ToList();
        Assert.That(ships, Is.Not.Empty);
        int designs = 0;
        foreach (var group in ships.GroupBy(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design!))
        {
            designs++;
            var design = group.Key;
            var model = ShipMapModels.Of(design, data)!;
            Assert.That(model, Is.Not.Null, design.Name);
            Assert.That(ShipMapModels.Of(design, data), Is.SameAs(model), "built once per layout");
            Assert.That(model.Coarse.TriangleCount, Is.LessThan(model.Fine.TriangleCount), design.Name);
            Assert.That(model.Coarse.Parts, Has.Some.EqualTo(ShipMapModel.Hull), design.Name);
            foreach (var mesh in new[] { model.Coarse, model.Fine })
            {
                Assert.That(mesh.Normals, Has.Length.EqualTo(mesh.Triangles.Length));
                Assert.That(mesh.Parts, Has.Length.EqualTo(mesh.TriangleCount));
                Assert.That(mesh.Triangles.Max(), Is.LessThan(mesh.Points.Length / 3));
            }
            TestContext.Out.WriteLine($"{design.Name}: {model.Coarse.TriangleCount} / {model.Fine.TriangleCount} triangles, "
                + $"{model.Fine.Parts.Count(p => p != ShipMapModel.Hull)} of them parts, hull #{model.HullR:X2}{model.HullG:X2}{model.HullB:X2}");
        }
        Assert.That(designs, Is.GreaterThan(1));
    }

    [Test]
    public void HullColour_ComesFromTheArmoursMapColour()
    {
        var (game, _) = NewGame();
        var steel = game.StartingGameData.Armor["stainless-steel-armor"];
        Assert.That(ShipMapModels.HullColourOf(steel), Is.EqualTo(((byte)0xA4, (byte)0xA8, (byte)0xAE)));
        var plain = new Pulsar4X.Blueprints.ArmorBlueprint { Albedo = 0.5f };
        Assert.That(ShipMapModels.HullColourOf(plain), Is.EqualTo(((byte)145, (byte)145, (byte)145)), "no MapColour: a grey by albedo");
    }

    /// <summary>Seen from straight above, nose along +X, the hull's triangles span its length and width on screen within a pixel.</summary>
    [Test]
    public void Model_ProjectsOntoTheHullOutline()
    {
        var (game, system) = NewGame();
        var projector = new Pulsar4X.Engine.Api.GameProjector(game);
        var ship = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Layout != null);
        var view = projector.ProjectSystem(system, ship.FactionOwnerID).Entities.Single(e => e.Id == ship.Id).GetView<ShipView>()!;
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var model = ShipMapModels.Of(shipShipInfoDB.Design!, game.StartingGameData)!;
        var hullOnly = HullOnly(model.Fine);

        const double ppm = 8, cx = 500, cy = 400;
        var renderer = new ShipModelRenderer();
        renderer.Build(hullOnly, 0, ppm, cx, cy, 0, 1, 0, (128, 128, 128), (255, 255, 255), 1);
        var (minX, maxX, minY, maxY) = Bounds(renderer);
        Assert.That(maxX - minX, Is.EqualTo(view.HullLengthM * ppm).Within(1), "length on screen");
        Assert.That(maxY - minY, Is.EqualTo(view.HullWidthM * ppm).Within(1), "width on screen");

        // The flat outline's box, drawn by the same rule, sits on the model's.
        var outline = view.HullOutlineM!;
        double oMinX = double.MaxValue, oMaxX = double.MinValue, oMinY = double.MaxValue, oMaxY = double.MinValue;
        for (int i = 0; i + 1 < outline.Count; i += 2)
        {
            var p = TrueScaleOutline.ToScreen(new[] { outline[i], outline[i + 1], 0, 0, 0, 0 }, 0, ppm, cx, cy)[0];
            oMinX = Math.Min(oMinX, p.X); oMaxX = Math.Max(oMaxX, p.X);
            oMinY = Math.Min(oMinY, p.Y); oMaxY = Math.Max(oMaxY, p.Y);
        }
        Assert.That(minX, Is.EqualTo(oMinX).Within(1));
        Assert.That(maxX, Is.EqualTo(oMaxX).Within(1));
        Assert.That(minY, Is.EqualTo(oMinY).Within(1));
        Assert.That(maxY, Is.EqualTo(oMaxY).Within(1));

        // Under the full tilt the length across the screen is kept and the model is drawn at all.
        renderer.Build(hullOnly, 0, ppm, cx, cy, Math.PI * 55 / 180, 1, 0, (128, 128, 128), (255, 255, 255), 1);
        var tilted = Bounds(renderer);
        Assert.That(tilted.maxX - tilted.minX, Is.EqualTo(view.HullLengthM * ppm).Within(1));
        Assert.That(renderer.TriangleCount, Is.GreaterThan(0).And.LessThan(hullOnly.TriangleCount), "back faces dropped");
    }

    /// <summary>
    /// A warp drive is an internal part, but its ring stands outside the hull: the map model has it (it was left out with the
    /// other internal parts, so warp ships flew without their rings).
    /// </summary>
    [Test]
    public void WarpRing_IsInTheModel()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        if (!created.Faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        var courier = factionInfoDB.ShipDesigns.Values.First(d => d.Name == "Cargo Courier");
        var bead = ShipSceneBuilder.BuildForDesign(courier, data)!.Geometry3D!.Modules.First(v => v.ZoneId == "warp-ring");
        double ringRadius = Math.Sqrt(bead.CenterM.Y * bead.CenterM.Y + bead.CenterM.Z * bead.CenterM.Z), tube = bead.HalfExtentsM.X;

        var mesh = ShipMapModels.Of(courier, data)!.Fine;
        int onTheRing = 0;
        for (int k = 0; k < mesh.TriangleCount; k++)
        {
            if (mesh.Parts[k] != (byte)ExternalPartKind.Engine)
                continue;
            int v = mesh.Triangles[3 * k];
            double x = mesh.Points[3 * v], y = mesh.Points[3 * v + 1], z = mesh.Points[3 * v + 2];
            if (Math.Abs(x - bead.CenterM.X) <= tube + 0.01 && Math.Sqrt(y * y + z * z) >= ringRadius)
                onTheRing++;
        }
        // Far off the ring was one box round the whole ring: a slab across the ship. It is a ring there too, open between it and the hull.
        var coarse = ShipMapModels.Of(courier, data)!.Coarse;
        double Off(int v) => Math.Sqrt(coarse.Points[3 * v + 1] * coarse.Points[3 * v + 1] + coarse.Points[3 * v + 2] * coarse.Points[3 * v + 2]);
        double furthest = Enumerable.Range(0, coarse.Triangles.Length).Where(k => coarse.Parts[k / 3] == (byte)ExternalPartKind.Engine
            && Math.Abs(coarse.Points[3 * coarse.Triangles[k]] - bead.CenterM.X) < 0.1 * ringRadius).Max(k => Off(coarse.Triangles[k]));
        Assert.That(furthest, Is.LessThan(1.15 * ringRadius), "no box corners outside the ring");
        Assert.That(onTheRing, Is.GreaterThan(50), $"engine triangles on the outer half of the ring (radius {ringRadius:0.00} m at x {bead.CenterM.X:0.00} m)");
    }

    static Mesh3D HullOnly(Mesh3D mesh)
    {
        var keep = Enumerable.Range(0, mesh.TriangleCount).Where(k => mesh.Parts[k] == ShipMapModel.Hull).ToArray();
        return new Mesh3D(mesh.Points,
            keep.SelectMany(k => new[] { mesh.Triangles[3 * k], mesh.Triangles[3 * k + 1], mesh.Triangles[3 * k + 2] }).ToArray(),
            keep.SelectMany(k => new[] { mesh.Normals[3 * k], mesh.Normals[3 * k + 1], mesh.Normals[3 * k + 2] }).ToArray(),
            keep.Select(_ => ShipMapModel.Hull).ToArray());
    }

    static (double minX, double maxX, double minY, double maxY) Bounds(ShipModelRenderer renderer)
    {
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (var v in renderer.Vertices)
        {
            minX = Math.Min(minX, v.Position.X); maxX = Math.Max(maxX, v.Position.X);
            minY = Math.Min(minY, v.Position.Y); maxY = Math.Max(maxY, v.Position.Y);
        }
        return (minX, maxX, minY, maxY);
    }
}

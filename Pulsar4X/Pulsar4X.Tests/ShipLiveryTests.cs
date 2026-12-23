using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>Ship textures 1224: a faction's paint on its ships (<see cref="ShipLivery"/>).</summary>
[TestFixture]
public class ShipLiveryTests
{
    [Test]
    public void AFaction_AlwaysWearsTheSameLivery()
    {
        foreach (int id in new[] { -99, 0, 1, 7, 412, int.MaxValue })
            Assert.That(ShipLivery.Of(id), Is.EqualTo(ShipLivery.Of(id)));
        // Pinned, so a change that repaints everyone's fleet is noticed.
        Assert.That(ShipLivery.Of(3), Is.EqualTo(new ShipLivery(3, 1, LiveryPattern.Nose, 6, "H22")));
    }

    [Test]
    public void Factions_DifferFromEachOther()
    {
        var all = Enumerable.Range(0, 1728).Select(ShipLivery.Of).ToList();
        Assert.That(all.Select(l => (l.Accent, l.Second, l.Pattern, l.Emblem)).Distinct().Count(), Is.EqualTo(all.Count));
        for (int id = 0; id + 1 < 200; id++)
            Assert.That(all[id].Accent, Is.Not.EqualTo(all[id + 1].Accent), $"factions {id} and {id + 1} at a glance");
        Assert.That(all.Select(l => l.Pattern).Distinct().Count(), Is.EqualTo(Enum.GetValues<LiveryPattern>().Length));
    }

    [Test]
    public void Paint_LiesOnTheHull_AndLeavesMostOfItBare()
    {
        var mesh = ShipTextureTests.Ship();
        var skin = ShipSkin.For(mesh);
        static double Area(SkinLayer layer, int t)
        {
            double sum = 0;
            foreach (var p in layer.On(t))
                sum += Vector3.Cross(p.B.At - p.A.At, p.C.At - p.A.At).Length() / 2;
            return sum;
        }
        double hull = Enumerable.Range(0, mesh.TriangleCount).Where(t => mesh.Parts[t] == Api.ShipMapModel.Hull).Sum(t => Area(skin.Bare, t));
        foreach (int id in Enumerable.Range(0, 12))
        {
            var paint = skin.Livery(ShipLivery.Of(id));
            Assert.That(skin.Livery(ShipLivery.Of(id)), Is.SameAs(paint), "cut once");
            double painted = 0;
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                if (mesh.Parts[t] != Api.ShipMapModel.Hull)
                    Assert.That(paint.On(t).Length, Is.EqualTo(0), "hull only");
                painted += Area(paint, t);
                var n = new Vector3(mesh.Normals[3 * t], mesh.Normals[3 * t + 1], mesh.Normals[3 * t + 2]);
                var on = new Vector3(mesh.Points[3 * mesh.Triangles[3 * t]], mesh.Points[3 * mesh.Triangles[3 * t] + 1], mesh.Points[3 * mesh.Triangles[3 * t] + 2]);
                foreach (var p in paint.On(t))
                {
                    Assert.That(Vector3.Dot(p.B.At - on, n), Is.EqualTo(0).Within(1e-3), "in its triangle's plane");
                    Assert.That(p.Tile, Is.EqualTo(ShipTile.Hull), "the plates show through");
                }
            }
            Assert.That(painted / hull, Is.InRange(0.03, 0.6), $"faction {id}: {ShipLivery.Of(id).Pattern}");
        }
    }

    [Test]
    public void Emblem_ScalesWithTheShip()
    {
        var small = ShipLivery.Of(3).Regions(ShipHullFrame.Of(ShipTextureTests.Ship())!);
        var big = ShipLivery.Of(3).Regions(ShipHullFrame.Of(ShipTextureTests.Ship(3))!);
        Assert.That(big, Has.Count.EqualTo(small.Count));
        Assert.That(big[^1].Max.X - big[^1].Min.X, Is.EqualTo(3 * (small[^1].Max.X - small[^1].Min.X)).Within(2).Percent);
    }
}

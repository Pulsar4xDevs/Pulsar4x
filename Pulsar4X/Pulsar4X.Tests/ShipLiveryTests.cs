using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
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
    public void AChosenHullColour_IsDrawnAsChosen_NotLeanedToTheOwnersTint()
    {
        var mesh = ShipTextureTests.Ship();
        float[] Drawn(ShipLivery livery, (byte, byte, byte) tint)
        {
            var renderer = new ShipModelRenderer();
            renderer.Build(mesh, 0.3, 2, 500, 400, 0.6, 0, 0, (160, 160, 160), tint, 1, livery: livery);
            return renderer.Vertices.ToArray().SelectMany(v => new[] { v.Color.R, v.Color.G, v.Color.B }).ToArray();
        }
        var own = ShipLivery.Of(3);
        var chosen = own with { Primary = (120, 20, 20) };
        Assert.That(Drawn(chosen, (90, 175, 255)), Is.EqualTo(Drawn(chosen, (255, 60, 40))));
        Assert.That(Drawn(own, (90, 175, 255)), Is.Not.EqualTo(Drawn(own, (255, 60, 40))), "the armour's colour still leans");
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
    public void ChosenParts_ReplaceTheFactionsOwn_AndTheRestStay()
    {
        var own = ShipLivery.Of(3);
        Assert.That(ShipLivery.Of(3, null), Is.EqualTo(own), "nothing chosen: as before");
        Assert.That(ShipLivery.Of(3, new ShipLiverySpec()), Is.EqualTo(own));

        var part = ShipLivery.Of(3, new ShipLiverySpec(Accent: "#102030", CodePrefix: "TC-"));
        Assert.That(part.AccentColour, Is.EqualTo(((byte)0x10, (byte)0x20, (byte)0x30)));
        Assert.That(part.Code, Is.EqualTo("TC-22"), "the prefix takes the letter's place");
        Assert.That((part.Primary, part.SecondColour, part.Pattern, part.Emblem), Is.EqualTo(((ValueTuple<byte, byte, byte>?)null, own.SecondColour, own.Pattern, own.Emblem)));

        var all = ShipLivery.Of(3, new ShipLiverySpec("#FFFFFF", "#102030", "#405060", LiveryPattern.Flanks, 0, "Z"));
        Assert.That((all.Primary, all.SecondColour, all.Pattern, all.Emblem, all.Code),
            Is.EqualTo((((byte, byte, byte)?)(255, 255, 255), ((byte)0x40, (byte)0x50, (byte)0x60), LiveryPattern.Flanks, 0, "Z22")));

        Assert.That(ShipLivery.Of(3, new ShipLiverySpec("red", "#12", "", (LiveryPattern)99, 8, "too long")), Is.EqualTo(own), "what cannot be painted is left out");
    }

    [Test]
    public void ChosenColoursAndPattern_AreThePaintOnTheHull()
    {
        var hull = ShipHullFrame.Of(ShipTextureTests.Ship())!;
        var regions = ShipLivery.Of(3, new ShipLiverySpec(Accent: "#FF0000", Secondary: "#0000FF", Pattern: LiveryPattern.Spine)).Regions(hull);
        Assert.That(regions[0].Colour, Is.EqualTo(new Vector4(1, 0, 0, 1)));
        Assert.That(regions[1].Colour, Is.EqualTo(new Vector4(0, 0, 1, 1)));
        Assert.That(regions[0].Max.X - regions[0].Min.X, Is.GreaterThan(0.9f * hull.Length), "a stripe down the back");
    }

    [Test]
    public void ALongCode_StaysOffTheEmblem_InTheRoomOfAShortOne()
    {
        var hull = ShipHullFrame.Of(ShipTextureTests.Ship())!;
        // The code's plate: the last region that is not one of its strokes, at the code's aft end.
        float Aft(string? prefix) => ShipLivery.Of(3, new ShipLiverySpec(Pattern: LiveryPattern.Spine, CodePrefix: prefix)).Regions(hull).Skip(4).Min(r => r.Min.X);
        Assert.That(Aft("WXYZ"), Is.EqualTo(Aft(null)).Within(0.05f * hull.Length));
    }

    [Test]
    public void EveryCodeCharacter_HasStrokesOfItsOwn()
    {
        var hull = ShipHullFrame.Of(ShipTextureTests.Ship())!;
        var drawn = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-".Select(c => string.Join(";", ShipLivery.Of(3, new ShipLiverySpec(CodePrefix: c.ToString()))
            .Regions(hull).Select(r => $"{r.Min}{r.Max}"))).ToList();
        Assert.That(drawn, Is.Unique);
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

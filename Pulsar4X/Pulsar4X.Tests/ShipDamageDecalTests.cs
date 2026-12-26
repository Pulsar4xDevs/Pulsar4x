using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>Ship textures 1224: the marks a ship's damage leaves on its 3D hull (<see cref="ShipDamage"/>).</summary>
[TestFixture]
public class ShipDamageDecalTests
{
    static readonly ShipHullFrame Hull = ShipHullFrame.Of(ShipTextureTests.Ship())!;

    // The port side's plate from x 6 to x 2 (counter-clockwise: aft along port), at a health.
    static ArmorBreachSegment Port(float health) => new(6, 4, 2, 4, health);
    static ShipDamage With(double health, params ArmorBreachSegment[] plates) => new(12, plates.Length > 0 ? plates : null, health);

    [Test]
    public void AnUnhurtShip_HasNoMarks()
    {
        Assert.That(With(1).Decals(Hull), Is.Empty);
        Assert.That(ShipSkin.For(ShipTextureTests.Ship()).Damage(With(1)), Is.Null);
        Assert.That(With(double.NaN).Any, Is.False);
    }

    [Test]
    public void ABreach_IsScorched_WhereItIs()
    {
        var marks = With(1, Port(0)).Decals(Hull);
        Assert.That(marks, Is.Not.Empty);
        var scorches = marks.Where(m => m.Tile is ShipTile.ScorchA or ShipTile.ScorchB)
            .Where(m => m.Middle.X is > 1 and < 7 && Math.Abs(m.Middle.Y - Hull.Side(1, 0)) < 2).ToList();
        Assert.That(scorches, Is.Not.Empty, "a scorch on the port side by the plate");
        Assert.That(Hull.Side(1, 0), Is.EqualTo(Hull.Girth / 4).Within(2).Percent);
        Assert.That(Hull.Side(-1, 0), Is.EqualTo(-Hull.Girth / 4).Within(2).Percent);

        var starboard = With(1, new ArmorBreachSegment(2, -4, 6, -4, 0)).Decals(Hull);
        Assert.That(starboard.Any(m => m.Tile is ShipTile.ScorchA or ShipTile.ScorchB && Math.Abs(m.Middle.Y - Hull.Side(-1, 0)) < 2), Is.True);
    }

    [Test]
    public void AHole_IsBurntMoreThanAChip()
    {
        var chip = With(1, Port(0.8f)).Decals(Hull);
        var hole = With(1, Port(0)).Decals(Hull);
        Assert.That(hole.Max(m => m.Strength), Is.GreaterThan(chip.Max(m => m.Strength)));
        Assert.That(hole.Sum(m => m.Strength), Is.GreaterThan(chip.Sum(m => m.Strength)));
    }

    [Test]
    public void WorseDamage_AddsMarks_AndKeepsTheOldOnes()
    {
        var last = With(0.95).Decals(Hull);
        Assert.That(last, Is.Not.Empty);
        foreach (double health in new[] { 0.8, 0.5, 0.1 })
        {
            var now = With(health).Decals(Hull);
            Assert.That(now.Count, Is.GreaterThan(last.Count), $"health {health}");
            Assert.That(now.Take(last.Count).Select(m => (m.Tile, m.Middle)), Is.EqualTo(last.Select(m => (m.Tile, m.Middle))));
            Assert.That(now[0].Strength, Is.GreaterThan(last[0].Strength), "and darker");
            last = now;
        }
        Assert.That(last.Count, Is.LessThanOrEqualTo(ShipDamage.MaxWear));
    }

    [Test]
    public void Marks_AreTheSameEveryFrame_AndDifferBetweenShips()
    {
        var a = With(0.5, Port(0.3f)).Decals(Hull).Select(m => (m.Tile, m.Middle, m.Strength)).ToList();
        Assert.That(With(0.5, Port(0.3f)).Decals(Hull).Select(m => (m.Tile, m.Middle, m.Strength)), Is.EqualTo(a));
        Assert.That((With(0.5, Port(0.3f)) with { Seed = 13 }).Decals(Hull).Select(m => (m.Tile, m.Middle, m.Strength)), Is.Not.EqualTo(a));

        var skin = ShipSkin.For(ShipTextureTests.Ship());
        var layer = skin.Damage(With(0.5, Port(0.3f)))!;
        Assert.That(layer.Pieces, Is.Not.Empty);
        Assert.That(skin.Damage(With(0.5, Port(0.3f))), Is.SameAs(layer), "kept while the damage is the same");
        Assert.That(skin.Damage(With(0.4, Port(0.3f))), Is.Not.SameAs(layer));
    }

    [Test]
    public void AShotToPiecesShip_IsStillMarkedWithinALimit()
    {
        var plates = Enumerable.Range(0, 200).Select(i => new ArmorBreachSegment(20 - 0.2 * i, 4, 19.8 - 0.2 * i, 4, 0)).ToArray();
        var marks = With(0.1, plates).Decals(Hull);
        Assert.That(marks.Count, Is.LessThanOrEqualTo(ShipDamage.MaxWear + 3 * ShipDamage.MaxScorches));
        Assert.That(marks.All(m => m.Strength is > 0 and <= 1), Is.True);
    }
}

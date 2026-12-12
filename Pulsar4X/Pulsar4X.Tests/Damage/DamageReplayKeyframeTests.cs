using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Raster = Pulsar4X.Client.DamageReplayGridRaster;

namespace Pulsar4X.Tests.Damage;

/// <summary>The Hit Replay viewer's keyframe grid: palette, rasterizing, keyframe order and the demo; and the damage engine defaults.</summary>
[TestFixture]
public class DamageReplayKeyframeTests
{
    static readonly IReadOnlyList<DamageReplayMaterial> Materials = new[]
    {
        new DamageReplayMaterial(DamageMaterials.ArmorKeyPrefix + "steel", BlockContents.Armor),
        new DamageReplayMaterial("hull", BlockContents.Structure),
        new DamageReplayMaterial("component:engine", BlockContents.Machinery),
        new DamageReplayMaterial("component:tank", BlockContents.Fuel),
        new DamageReplayMaterial("component:magazine", BlockContents.Explosive),
        new DamageReplayMaterial("component:crew", BlockContents.Crew),
        new DamageReplayMaterial("plasma", null),
        new DamageReplayMaterial("debris", null),
        new DamageReplayMaterial("mystery", null),
    };

    static byte A(uint pixel) => (byte)pixel;
    static int Brightness(uint pixel) => (byte)(pixel >> 24) + (byte)(pixel >> 16) + (byte)(pixel >> 8);

    static ReplayKeyframe Keyframe(double t, int cols = 1, int rows = 1, byte material = 0)
        => new(t, "plan", new Rect2d(0, 0, cols, rows), cols, rows, Enumerable.Repeat(material, cols * rows).ToArray(),
            Enumerable.Repeat(1f, cols * rows).ToArray());

    [Test]
    public void EmptyCells_AreFullyTransparent()
    {
        Assert.That(Raster.Pixel(Raster.EmptyCell, 1f, Materials), Is.EqualTo(0u));
        Assert.That(Raster.KindOf(Raster.EmptyCell, Materials), Is.EqualTo(Raster.CellKind.Empty));
    }

    [Test]
    public void KnownMaterials_GetTheirKind_AndDistinctColours()
    {
        var kinds = Enumerable.Range(0, 8).Select(i => Raster.KindOf((byte)i, Materials)).ToList();
        Assert.That(kinds, Is.EqualTo(new[]
        {
            Raster.CellKind.Armor, Raster.CellKind.Structure, Raster.CellKind.Machinery, Raster.CellKind.Fuel,
            Raster.CellKind.Explosive, Raster.CellKind.CrewCargo, Raster.CellKind.Hot, Raster.CellKind.Debris,
        }));
        var colours = Enumerable.Range(0, 8).Select(i => Raster.Pixel((byte)i, 1f, Materials)).ToList();
        Assert.That(colours.Distinct().Count(), Is.EqualTo(8));
        Assert.That(colours.Select(A), Is.All.EqualTo(255), "whole cells are opaque");
    }

    [Test]
    public void UnknownMaterials_GetAStableOpaqueFallback()
    {
        Assert.That(Raster.KindOf(8, Materials), Is.EqualTo(Raster.CellKind.Unknown), "no contents");
        Assert.That(Raster.KindOf(40, Materials), Is.EqualTo(Raster.CellKind.Unknown), "past the list");
        Assert.That(Raster.KindOf(3, null), Is.EqualTo(Raster.CellKind.Unknown), "no material list");
        Assert.That(Raster.Pixel(40, 1f, Materials), Is.EqualTo(Raster.Pixel(40, 1f, Materials)));
        Assert.That(Raster.Pixel(40, 1f, null), Is.EqualTo(Raster.Pixel(40, 1f, Materials)), "the index decides when there is no key");
        Assert.That(Raster.Pixel(40, 1f, null), Is.Not.EqualTo(Raster.Pixel(41, 1f, null)));
        Assert.That(A(Raster.Pixel(40, 1f, null)), Is.EqualTo(255));
    }

    [Test]
    public void LowerIntegrity_IsDarkerAndFainter()
    {
        uint whole = Raster.Pixel(2, 1f, Materials), half = Raster.Pixel(2, 0.5f, Materials), gone = Raster.Pixel(2, 0f, Materials);
        Assert.That(Brightness(half), Is.LessThan(Brightness(whole)));
        Assert.That(Brightness(gone), Is.LessThan(Brightness(half)));
        Assert.That(A(half), Is.LessThan(A(whole)));
        Assert.That(A(gone), Is.LessThan(A(half)).And.GreaterThan(0), "a destroyed cell is still drawn, dark");
        Assert.That(Raster.Pixel(2, float.NaN, Materials), Is.EqualTo(whole), "NaN counts as whole");
        Assert.That(Raster.Pixel(2, 3f, Materials), Is.EqualTo(whole), "clamped");
    }

    [Test]
    public void Rasterize_KeepsRowMajorOrder_RowZeroFirst_AndPadsShortArrays()
    {
        // 3 columns × 2 rows; row 0 is the BoundsM.Y row. The last cell is missing from both arrays.
        var k = new ReplayKeyframe(0, "plan", new Rect2d(0, 0, 3, 2), 3, 2, new byte[] { 0, 1, 2, Raster.EmptyCell, 3 }, new[] { 1f, 1f, 1f, 1f });
        var pixels = Raster.Rasterize(k, Materials);
        Assert.That(pixels, Has.Length.EqualTo(6));
        Assert.That(pixels[0], Is.EqualTo(Raster.Pixel(0, 1f, Materials)));
        Assert.That(pixels[2], Is.EqualTo(Raster.Pixel(2, 1f, Materials)));
        Assert.That(pixels[3], Is.EqualTo(0u));
        Assert.That(pixels[4], Is.EqualTo(Raster.Pixel(3, 1f, Materials)), "no integrity counts as whole");
        Assert.That(pixels[5], Is.EqualTo(0u), "no material counts as empty");
        Assert.That(Raster.Rasterize(Keyframe(0, 0, 4), Materials), Is.Empty);
    }

    [Test]
    public void Keyframes_AreOrderedByTime_AndPickedByTime()
    {
        var a = Keyframe(0.0);
        var b = Keyframe(0.1);
        var c = Keyframe(0.2);
        var ordered = Raster.Ordered(new[] { c, a, b });
        Assert.That(ordered, Is.EqualTo(new[] { a, b, c }));
        Assert.That(Raster.Ordered(null), Is.Empty);

        Assert.That(Raster.StepAtTime(ordered, -1), Is.EqualTo(0), "before them all: the first");
        Assert.That(Raster.StepAtTime(ordered, 0.1), Is.EqualTo(1), "exact time");
        Assert.That(Raster.StepAtTime(ordered, 0.15), Is.EqualTo(1), "between: the one before");
        Assert.That(Raster.StepAtTime(ordered, 5), Is.EqualTo(2), "after them all: the last");
    }

    [Test]
    public void TheDemo_HasOrderedKeyframesThatFitTheirGrid_AndMaterialsForEveryCell()
    {
        var r = DamageReplayDemo.Build(-2, new DateTime(2050, 1, 1));
        var keyframes = r.Replay!.Keyframes;
        Assert.That(keyframes, Has.Count.EqualTo(DamageReplayDemo.KeyframeCount).And.Count.InRange(60, 120));
        Assert.That(keyframes.Select(k => k.TimeS), Is.Ordered);
        Assert.That(r.Replay.Frames, Is.Empty);
        var materials = r.Scene.Materials!;
        foreach (var k in keyframes)
        {
            Assert.That(k.CellMaterial, Has.Length.EqualTo(k.Columns * k.Rows));
            Assert.That(k.CellIntegrity, Has.Length.EqualTo(k.Columns * k.Rows));
            Assert.That(k.CellMaterial.Where(m => m != Raster.EmptyCell), Is.All.LessThan(materials.Count));
        }
        var first = keyframes[0].CellMaterial;
        var last = keyframes[^1].CellMaterial;
        Assert.That(last.Count(m => m == Raster.EmptyCell), Is.GreaterThan(first.Count(m => m == Raster.EmptyCell)), "the hole grows");
        Assert.That(last.Any(m => Raster.KindOf(m, materials) == Raster.CellKind.Debris), Is.True);

        // Port is +Y, the high rows (the bottom of the viewer's half-turned view): the round enters from port, so the high rows lose cells first.
        int cols = keyframes[0].Columns, rows = keyframes[0].Rows;
        var early = keyframes[10];
        int Lost(int rowFrom, int rowTo) => Enumerable.Range(rowFrom, rowTo - rowFrom).Sum(row =>
            Enumerable.Range(0, cols).Count(c => first[row * cols + c] != Raster.EmptyCell && early.CellMaterial[row * cols + c] == Raster.EmptyCell));
        Assert.That(Lost(rows / 2, rows), Is.GreaterThan(Lost(0, rows / 2)));
    }

    [Test]
    public void SnapshotOf_KeepsTheSceneMaterialsInOrder_WithTheirContents()
    {
        var mats = new[]
        {
            new MaterialProfile("armor:steel", 7900, 500, 16, 1600, 2e8, 5e8, 200),
            new MaterialProfile("component:tank", 1000, 500, 16, 1600, 2e8, 5e8, 200),
            new MaterialProfile("unused", 1000, 500, 16, 1600, 2e8, 5e8, 200),
        };
        var blocks = new[]
        {
            new SceneBlock("tank", BlockShape.Rectangle, new Rect2d(-1, -1, 2, 2), "component:tank", BondKind.Bolted, BlockContents.Fuel, 10),
            new SceneBlock("armor", BlockShape.Rectangle, new Rect2d(-2, -2, 4, 0.2), "armor:steel", BondKind.Welded, BlockContents.Armor, 10),
        };
        var scene = new ShipScene("d", 1, "h", mats, new[] { new SceneSlice("plan", 4, 4, 1, Array.Empty<Vec2d>(), blocks) }, 0.5);
        var snap = DamageReplayRecord.SnapshotOf(scene);
        Assert.That(snap.Materials, Is.EqualTo(new[]
        {
            new DamageReplayMaterial("armor:steel", BlockContents.Armor),
            new DamageReplayMaterial("component:tank", BlockContents.Fuel),
            new DamageReplayMaterial("unused", null),
        }));
    }

    [Test]
    public void DamageEngineSettings_DefaultToSandSimWhenPresent_AndSimpleForUnseenNpcFights()
    {
        var settings = new Pulsar4X.Engine.GameSettings();
        Assert.That(DamageEnginePluginLoader.Shared.Plugins.Select(p => p.EngineId), Does.Contain("sandsim"), "the tests' output carries the SandSim package");
        Assert.That(settings.DamageEngineId, Is.EqualTo("sandsim"));
        Assert.That(new Pulsar4X.Damage.DamageEngineRegistry().Engines.Select(e => e.Id), Is.EqualTo(new[] { "simple" }), "a registry without plugins has only simple");
        Assert.That(DamageEngineRegistry.DefaultEngineId, Is.EqualTo(DamageEngineRegistry.SandSimEngineId));
        Assert.That(settings.UseSimpleForOutOfViewNpcCombat, Is.True);
    }
}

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
        var pixels = Raster.Rasterize(k, Materials, Raster.GridView.Kinds);
        Assert.That(pixels, Has.Length.EqualTo(6));
        Assert.That(pixels[0], Is.EqualTo(Raster.Pixel(0, 1f, Materials)));
        Assert.That(pixels[2], Is.EqualTo(Raster.Pixel(2, 1f, Materials)));
        Assert.That(pixels[3], Is.EqualTo(0u));
        Assert.That(pixels[4], Is.EqualTo(Raster.Pixel(3, 1f, Materials)), "no integrity counts as whole");
        Assert.That(pixels[5], Is.EqualTo(0u), "no material counts as empty");
        Assert.That(Raster.Rasterize(Keyframe(0, 0, 4), Materials), Is.Empty);
    }

    static byte Rc(uint p) => (byte)(p >> 24);
    static byte Gc(uint p) => (byte)(p >> 16);
    static byte Bc(uint p) => (byte)(p >> 8);

    [Test]
    public void Rasterize_DefaultsToTheGameView_WithOpaqueSolidsDarkenedByDamage()
    {
        // No phase layer: a filled cell is a solid in the scene material's colour, darker when damaged but never faded out.
        var k = new ReplayKeyframe(0, "plan", new Rect2d(0, 0, 3, 1), 3, 1, new byte[] { 2, 2, Raster.EmptyCell }, new[] { 1f, 0.2f, 1f });
        var pixels = Raster.Rasterize(k, Materials);
        Assert.That(pixels[0], Is.EqualTo(Raster.GamePixel(2, 1f, Materials, Raster.GasColourMode.MaterialAlpha, null, 0, 0)));
        var (r, g, b) = Raster.BaseColour(2, Materials);
        Assert.That((Rc(pixels[0]), Gc(pixels[0]), Bc(pixels[0])), Is.EqualTo((r, g, b)));
        Assert.That(A(pixels[0]), Is.EqualTo(255));
        Assert.That(A(pixels[1]), Is.EqualTo(255), "the Game view keeps damaged solids opaque");
        Assert.That(Brightness(pixels[1]), Is.LessThan(Brightness(pixels[0])));
        Assert.That(pixels[2], Is.EqualTo(0u), "vacuum is transparent");
        Assert.That(Raster.HasGasData(new[] { k }), Is.False);
    }

    [Test]
    public void GameView_UsesTheEnginesPhaseGasAndColourLayers_MaterialAlphaByDefault()
    {
        uint orange = 0x804000; // the engine's own colour for a gas: full-brightness hue is (255, 128, 0)
        var k = new ReplayKeyframe(0, "plan", new Rect2d(0, 0, 4, 1), 4, 1,
            new byte[] { Raster.EmptyCell, Raster.EmptyCell, 1, Raster.EmptyCell }, new[] { 1f, 1f, 1f, 1f })
        {
            CellPhase = new[] { (byte)ReplayCellPhase.Gas, (byte)ReplayCellPhase.Gas, (byte)ReplayCellPhase.Liquid, (byte)ReplayCellPhase.Vacuum },
            CellGas = new[] { 0f, 1f, 0f, 0f },
            CellColour = new[] { orange, orange, 0u, 0u },
        };
        Assert.That(Raster.HasGasData(new[] { k }), Is.True);
        var px = Raster.Rasterize(k, Materials);
        // Material alpha: the gas's hue at full brightness, opacity from the floor (thin gas) to opaque (dense gas).
        Assert.That((Rc(px[0]), Gc(px[0]), Bc(px[0])), Is.EqualTo(((byte)255, (byte)128, (byte)0)));
        Assert.That(A(px[0]), Is.EqualTo((byte)Math.Round(255 * Raster.GasFloor)), "thin gas stays faintly visible");
        Assert.That(A(px[1]), Is.EqualTo(255));
        Assert.That(px[1] & 0xFFFFFF00, Is.EqualTo(px[0] & 0xFFFFFF00), "amount changes opacity only");
        // A liquid with no engine colour is the scene material's colour lightened, opaque; vacuum is transparent even under a material.
        Assert.That(A(px[2]), Is.EqualTo(255));
        Assert.That(Brightness(px[2]), Is.GreaterThan(Brightness(Raster.GamePixel(1, 1f, Materials, Raster.GasColourMode.MaterialAlpha, ReplayCellPhase.Solid, 0, 0))));
        Assert.That(px[3], Is.EqualTo(0u));

        // Brightness: opaque, brighter with more gas. Heat: the ramp, translucent, ignoring the material.
        var dim = Raster.GamePixel(255, 1, Materials, Raster.GasColourMode.Brightness, ReplayCellPhase.Gas, 0f, orange);
        var bright = Raster.GamePixel(255, 1, Materials, Raster.GasColourMode.Brightness, ReplayCellPhase.Gas, 1f, orange);
        Assert.That(A(dim), Is.EqualTo(255));
        Assert.That(Brightness(dim), Is.LessThan(Brightness(bright)));
        var heat = Raster.GamePixel(255, 1, Materials, Raster.GasColourMode.Heat, ReplayCellPhase.Gas, 1f, orange);
        Assert.That(heat, Is.EqualTo(Raster.GamePixel(255, 1, Materials, Raster.GasColourMode.Heat, ReplayCellPhase.Gas, 1f, 0x0000FF)));
        Assert.That(A(heat), Is.LessThan(255).And.GreaterThan(0));
    }

    [Test]
    public void Keyframes_AreOrderedByTime_AndThePlayheadMovesBetweenThemBySimTime()
    {
        var a = Keyframe(0.0);
        var b = Keyframe(0.1);
        var c = Keyframe(0.3);
        var ordered = Raster.Ordered(new[] { c, a, b });
        Assert.That(ordered, Is.EqualTo(new[] { a, b, c }));
        Assert.That(Raster.Ordered(null), Is.Empty);

        Assert.That(Raster.StepAt(ordered, -1), Is.EqualTo(0), "before them all: the first");
        Assert.That(Raster.StepAt(ordered, 0.1), Is.EqualTo(1), "exact time");
        Assert.That(Raster.StepAt(ordered, 0.05), Is.EqualTo(0.5).Within(1e-12), "half way to the next by time");
        Assert.That(Raster.StepAt(ordered, 0.25), Is.EqualTo(1.75).Within(1e-12), "uneven gaps are by time, not count");
        Assert.That(Raster.StepAt(ordered, 5), Is.EqualTo(2), "after them all: the last, so playback stops there");
        Assert.That(Raster.StepAt(ordered, double.NaN), Is.EqualTo(0));
        Assert.That(Raster.StepAt(Array.Empty<ReplayKeyframe>(), 1), Is.EqualTo(0));

        foreach (double t in new[] { 0.0, 0.05, 0.1, 0.17, 0.3 })
            Assert.That(Raster.TimeAt(ordered, Raster.StepAt(ordered, t)), Is.EqualTo(t).Within(1e-12), "TimeAt undoes StepAt");
        Assert.That(Raster.TimeAt(ordered, 99), Is.EqualTo(0.3), "past the end is the last time");
        Assert.That(Raster.TimeAt(new[] { a }, 0.5), Is.EqualTo(0));

        // Keyframes at one time: the playhead still reaches each by index.
        var same = new[] { Keyframe(1), Keyframe(1), Keyframe(1) };
        Assert.That(Raster.TimeAt(same, 1.5), Is.EqualTo(1));
    }

    [Test]
    public void TrackTrail_IsThePathBetweenTwoTimes_InterpolatedAtBothEnds_AndEmptyOutsideTheTrack()
    {
        var track = new ReplayTrack("hit0", "projectile", new[] { 0.0, 1.0, 2.0 }, new[] { new Vec3d(0, 10, 0), new Vec3d(0, 6, 0), new Vec3d(2, 6, 0) });
        Assert.That(Raster.TrackTrail(track, -2, -1), Is.Empty, "not yet fired");
        Assert.That(Raster.TrackTrail(track, 3, 4), Is.Empty, "the trail has run out after the track ends");

        var trail = Raster.TrackTrail(track, 0.5, 1.5);
        Assert.That(trail, Is.EqualTo(new[] { new Vec2d(0, 8), new Vec2d(0, 6), new Vec2d(1, 6) }), "oldest first, the head last");

        var all = Raster.TrackTrail(track, double.NegativeInfinity, double.PositiveInfinity);
        Assert.That(all, Is.EqualTo(new[] { new Vec2d(0, 10), new Vec2d(0, 6), new Vec2d(2, 6) }), "the whole track for frame replays");
        Assert.That(Raster.TrackTrail(track, 1.9, 5)[^1], Is.EqualTo(new Vec2d(2, 6)), "the head rests at the last point");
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
    public void DamageEngineSettings_DefaultToDamageSim3DWhenPresent_AndNoSimpleForUnseenNpcFights()
    {
        var settings = new Pulsar4X.Engine.GameSettings();
        Assert.That(DamageEnginePluginLoader.Shared.Plugins.Select(p => p.EngineId), Does.Contain("damagesim3d"), "the tests' output carries the DamageSim3D package");
        Assert.That(settings.DamageEngineId, Is.EqualTo("damagesim3d"));
        Assert.That(new Pulsar4X.Damage.DamageEngineRegistry().Engines.Select(e => e.Id), Is.EqualTo(new[] { "simple" }), "a registry without plugins has only simple");
        Assert.That(DamageEngineRegistry.DefaultEngineId, Is.EqualTo(DamageEngineRegistry.DamageSim3DEngineId));
        Assert.That(settings.UseSimpleForOutOfViewNpcCombat, Is.False);
    }
}

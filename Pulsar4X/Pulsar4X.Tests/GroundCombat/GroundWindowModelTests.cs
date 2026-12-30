using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What the playback window shows at each moment, without the window.</summary>
[TestFixture]
public class GroundWindowModelTests
{
    static GroundGroupFrame Group(double x, double facing, bool onMap = true)
        => new(x, 2 * x, facing, onMap, false, false, 5, 0, 100, 0, "steady", "advances", Array.Empty<GroundCountView>(), Array.Empty<GroundCountView>());

    /// <summary>Three beats: the first group moves and turns through north-east, the second comes on in the second beat, the third leaves in it.</summary>
    static GroundClashPlayer Player()
    {
        var frames = new[]
        {
            new[] { Group(0, 350), Group(500, 0, false), Group(900, 0) },
            new[] { Group(100, 10), Group(500, 0, false), Group(900, 0) },
            new[] { Group(200, 10), Group(600, 90), Group(950, 0, false) },
            new[] { Group(200, 10), Group(700, 90), Group(950, 0, false) },
        };
        var hit = new GroundLogHit(7, "Tank: knocked out", true, true);
        var log = new[]
        {
            new GroundLogLine(0, 0, -1, "advances", Array.Empty<GroundLogHit>()),
            new GroundLogLine(2, 0, 1, "fires", new[] { hit }),
            new GroundLogLine(2, 1, -1, "is pinned", Array.Empty<GroundLogHit>()),
        };
        return new GroundClashPlayer(GroundClashView.None(1, 0, "") with { BeatMinutes = 5, Frames = frames, Log = log });
    }

    [Test]
    public void OnAWholeBeat_TheMapIsThatFrame_AndBetweenTwo_GroupsMoveFromTheOneToTheOther()
    {
        var player = Player();
        for (int beat = 0; beat <= 3; beat++)
        {
            player.Seek(beat);
            Assert.That(player.Shown().Select(g => (g.Index, g.XM, g.YM, g.Alpha)),
                Is.EqualTo(player.Clash.Frames[beat].Select((g, i) => (Group: g, i)).Where(g => g.Group.OnMap).Select(g => (g.i, g.Group.XM, g.Group.YM, 1f))), $"beat {beat}");
        }
        player.Seek(0.5);
        var first = player.Shown()[0];
        Assert.That((first.XM, first.YM, ((first.FacingDeg % 360) + 360) % 360), Is.EqualTo((50.0, 100.0, 0.0)), "it turns the short way, through east");

        player.Seek(1.25);
        var shown = player.Shown();
        Assert.That(shown.Select(g => g.Index), Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That((shown[1].XM, shown[1].Alpha), Is.EqualTo((600.0, 0.25f)), "it comes into sight where it enters");
        Assert.That(shown[2].Alpha, Is.EqualTo(0.75f), "and the one that leaves fades");
    }

    [Test]
    public void ThePlayhead_PlaysToTheEnd_Steps_AndStaysInTheClash()
    {
        var player = Player();
        player.BeatsPerSecond = 2;
        player.Advance(1);
        Assert.That(player.At, Is.Zero, "it rests until it is played");
        player.Play();
        player.Advance(0.75);
        Assert.That((player.At, player.Beat, player.Clock, player.Playing), Is.EqualTo((1.5, 1, "0:07", true)));
        player.Step(1);
        Assert.That((player.At, player.Playing), Is.EqualTo((2.0, false)));
        player.Seek(1.5);
        player.Step(-1);
        Assert.That(player.At, Is.EqualTo(1));
        player.Play();
        player.Advance(60);
        Assert.That((player.At, player.AtEnd, player.Playing, player.Beat, player.Clock), Is.EqualTo((3.0, true, false, 2, "0:15")));
        player.Step(1);
        Assert.That(player.At, Is.EqualTo(3));
        player.Play();
        Assert.That((player.At, player.Playing), Is.EqualTo((0.0, true)), "from the start again");
        player.Step(-1);
        Assert.That(player.At, Is.Zero);
    }

    [Test]
    public void TheLogsRows_AreHeadingsLinesAndHits_OfAllOrOfOneGroup()
    {
        var player = Player();
        Assert.That(player.Rows(), Is.EqualTo(new GroundLogRow[] { new(0, -1, -1), new(0, 0, -1), new(2, -1, -1), new(2, 1, -1), new(2, 1, 0), new(2, 2, -1) }));
        Assert.That(player.Rows(group: 1), Is.EqualTo(new GroundLogRow[] { new(2, -1, -1), new(2, 1, -1), new(2, 1, 0), new(2, 2, -1) }), "what it did, and what was done to it");
        Assert.That(player.Rows(onlyHits: true), Is.EqualTo(new GroundLogRow[] { new(2, -1, -1), new(2, 1, -1), new(2, 1, 0) }));
    }

    /// <summary>
    /// Four beats seen by side 0, whose group 0 meets three of side 1: group 1 is seen in the second beat only, group 2 never, and it fires
    /// at group 0 in the third; group 3 stands in sight all the time.
    /// </summary>
    static GroundClashPlayer Foggy()
    {
        var groups = Enumerable.Range(0, 4).Select(i => new GroundGroupView(i, "group " + i, "", i == 0 ? 0 : 1, GroundUnitKind.Infantry, 5)).ToArray();
        var frames = Enumerable.Range(0, 5).Select(frame => new[]
        {
            Group(0, 0), Group(100 + frame, 0) with { Spotted = frame == 2 }, Group(200 + frame, 0), Group(300 + frame, 0) with { Spotted = true },
        }).ToArray();
        GroundLogLine Line(int beat, int group, int target, string text, int hits = 0)
            => new(beat, group, target, text, Enumerable.Range(0, hits).Select(h => new GroundLogHit(h, "hit", true, true)).ToArray());
        var log = new[]
        {
            Line(0, 1, -1, "1 advances"), Line(1, 1, -1, "1 is spotted"), Line(1, 0, 1, "0 fires at 1", 1), Line(2, 2, 0, "2 fires at 0", 2), Line(2, 2, -1, "2 stops"), Line(3, 3, 0, "3 fires at 0"),
            Line(3, -1, -1, "side 1 withdraws"),
        };
        return new GroundClashPlayer(GroundClashView.None(1, 0, "") with { BeatMinutes = 5, Groups = groups, Frames = frames, Log = log }) { SeenBy = 0 };
    }

    [Test]
    public void SpottedOnly_HidesTheEnemyNobodySaw_AndLeavesTheOthersWhereTheyWereLastSeen()
    {
        var player = Foggy();
        int[] Seen(double at)
        {
            player.Seek(at);
            return player.Shown().Select(g => g.Index).ToArray();
        }
        Assert.That(Seen(0), Is.EqualTo(new[] { 0, 3 }), "one's own, and the one in sight");
        Assert.That(player.State(1), Is.Null);
        Assert.That(Seen(1), Is.EqualTo(new[] { 0, 1, 3 }), "from the start of the beat in which it is spotted");
        Assert.That(player.Shown()[1], Has.Property("LastSeen").False.And.Property("XM").EqualTo(101));
        Assert.That(Seen(4), Is.EqualTo(new[] { 0, 1, 3 }));
        var lost = player.Shown()[1];
        Assert.That((lost.LastSeen, lost.XM, player.State(1)!.XM), Is.EqualTo((true, 102.0, 102.0)), "where it was at the end of that beat");
        Assert.That(lost.Alpha, Is.LessThan(1));
        Assert.That(player.Shown()[2].LastSeen, Is.False);

        player.SeenBy = null;
        for (int beat = 0; beat <= 4; beat++)
            Assert.That(Seen(beat), Is.EqualTo(new[] { 0, 1, 2, 3 }), "all units");
    }

    [Test]
    public void SpottedOnly_TheLogTellsWhatOnesOwnSideKnew()
    {
        var player = Foggy();
        string[] Told() => player.Rows().Where(r => r.Line >= 0 && r.Hit < 0).Select(r => player.LineText(player.Clash.Log[r.Line])!).ToArray();
        Assert.That(Told(), Is.EqualTo(new[] { "1 is spotted", "0 fires at 1", "An unseen enemy fires at group 0: 2 hits.", "3 fires at 0", "side 1 withdraws" }));
        Assert.That(player.Rows(group: 0, onlyHits: true).Count(r => r.Hit >= 0), Is.EqualTo(3), "a hit can be looked at, whoever fired it");
        player.SeenBy = null;
        Assert.That(Told(), Is.EqualTo(player.Clash.Log.Select(l => l.Text)));
    }

    [Test]
    public void AGroupsMotion_IsThatOfTheBeatUnderThePlayhead_AndItsTrailTellsForwardsFromBack()
    {
        GroundMotion[] motions = { GroundMotion.None, GroundMotion.Advancing, GroundMotion.Pursuing, GroundMotion.Withdrawing, GroundMotion.Routing };
        var frames = motions.Select((m, i) => new[] { Group(100 * i, 0) with { Motion = m }, Group(100 * i, 0) with { Motion = m, Spotted = i == 2 } }).ToArray();
        var groups = Enumerable.Range(0, 2).Select(i => new GroundGroupView(i, "", "", i, GroundUnitKind.Infantry, 5)).ToArray();
        var player = new GroundClashPlayer(GroundClashView.None(1, 0, "") with { BeatMinutes = 5, Groups = groups, Frames = frames });
        for (int beat = 0; beat < 4; beat++)
        {
            player.Seek(beat + 0.5);
            Assert.That(player.Motion(0), Is.EqualTo(motions[beat + 1]));
        }
        player.Seek(4);
        Assert.That(player.Motion(0), Is.EqualTo(GroundMotion.Routing), "the last beat's, at the end");
        player.Seek(2.5);
        Assert.That(player.Trail(player.Shown()[0]), Is.EqualTo(new[]
        {
            (0.0, 0.0, GroundMotion.None), (100.0, 200.0, GroundMotion.Advancing), (200.0, 400.0, GroundMotion.Pursuing), (250.0, 500.0, GroundMotion.Withdrawing),
        }));

        player.SeenBy = 0;
        Assert.That(player.Trail(player.Shown()[1]).Select(t => t.XM), Is.EqualTo(new[] { 200.0, 250.0 }), "an enemy's from where it came into sight");
        player.Seek(4);
        Assert.That((player.Motion(1), player.Trail(player.Shown()[1]).Count), Is.EqualTo((GroundMotion.Pursuing, 0)), "and what it did when it was last seen");
        player.Seek(0);
        Assert.That(player.Motion(1), Is.EqualTo(GroundMotion.None));
    }

    [Test]
    public void SymbolsOnOneAnother_AreMovedApart_AndTheOthersStay()
    {
        System.Numerics.Vector2 box = new(36, 34), alone = new(400, 400);
        var symbols = Enumerable.Repeat(new System.Numerics.Vector2(100, 100), 9).Append(alone).ToArray();
        GroundClashPlayer.Spread(symbols, box);
        Assert.That(symbols[^1], Is.EqualTo(alone));
        for (int i = 0; i < symbols.Length; i++)
            for (int j = i + 1; j < symbols.Length; j++)
                Assert.That(Math.Abs(symbols[i].X - symbols[j].X) > box.X / 2 || Math.Abs(symbols[i].Y - symbols[j].Y) > box.Y / 2, Is.True, $"{i} {symbols[i]} and {j} {symbols[j]}");
    }

    [Test]
    public void TheGroundsPicture_HasNorthAtTheTop_AndShowsCover()
    {
        const int columns = 4, rows = 3;
        var ground = Enumerable.Repeat(SurfaceKind.Lowland, columns * rows).ToArray();
        for (int i = 0; i < columns; i++)
            ground[i] = SurfaceKind.Ocean;
        var cover = new float[columns * rows];
        cover[^1] = 0.8f;
        var pixels = GroundMapRaster.Pixels(new GroundMapView(columns, rows, 50, new float[columns * rows], cover, ground, new float[columns * rows], new int[columns * rows], new int[columns * rows]));
        int width = columns * GroundMapRaster.Scale;
        Assert.That(pixels, Has.Length.EqualTo(width * rows * GroundMapRaster.Scale));
        (uint R, uint G, uint B) At(int x, int y) => (pixels[y * width + x] >> 24, pixels[y * width + x] >> 16 & 255, pixels[y * width + x] >> 8 & 255);
        var (sea, land, wood) = (At(1, rows * GroundMapRaster.Scale - 1), At(1, 0), At(width - 1, 0));
        Assert.That(sea.B, Is.GreaterThan(sea.R), "the southern row is the sea, at the foot of the picture");
        Assert.That(land.G, Is.GreaterThan(land.B));
        Assert.That(wood.R, Is.LessThan(land.R), "cover is darker");
        Assert.That(pixels.All(p => (p & 255) == 255), Is.True);
    }
}

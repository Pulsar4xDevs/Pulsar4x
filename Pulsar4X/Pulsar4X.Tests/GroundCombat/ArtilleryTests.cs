using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Artillery behind the lines, and forward observers who direct it and the strikes of ships in orbit.</summary>
[TestFixture]
public class ArtilleryTests
{
    const int Battery = 1, Team = 2, Enemy = 101, OtherEnemy = 102;
    static readonly Vec2d BatteryAt = new(700, 2000), TeamAt = new(2500, 2000), EnemyAt = new(3000, 2000);

    /// <summary>Flat ground with a wall of a hill across it, 60 m high, from x = 1500 to 1800.</summary>
    static BattleTerrain Hill(ClashTestField field, int seed)
    {
        var terrain = field.Terrain(seed);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        for (double x = 1525; x < 1800; x += terrain.CellM)
            for (double y = 25; y < terrain.WidthM; y += terrain.CellM)
                terrain.HeightM[terrain.CellAt(new Vec2d(x, y))] = 60;
        return terrain;
    }

    /// <param name="armed">Without, it has nothing to fire.</param>
    static GroupState Group(ClashTestField field, int id, string design, Vec2d at, bool armed = false)
    {
        var group = GroupState.Fresh(id, field.Data.GroundGroups[design], 1, at, id < 100 ? 0 : 180, 0, field.Runner);
        return armed ? group : group with { Ammo = group.Ammo.ToDictionary(a => a.Key, _ => 0) };
    }

    static ClashSetup Setup(ClashTestField field, int seed, BattleTerrain terrain, params GroupState[] groups) => new((ulong)seed, 0, terrain, 1.2, new Vec2d(3000, 2000), new[]
    {
        new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), groups.Where(g => g.Id < 100).ToList()),
        new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), groups.Where(g => g.Id > 100).ToList()),
    });

    /// <summary>A battery behind the hill, observers before it, and an enemy who cannot shoot back: nothing but the artillery does anything.</summary>
    static ClashSetup BehindTheHill(ClashTestField field, int seed) => Setup(field, seed, Hill(field, seed),
        Group(field, Battery, "field-howitzer-battery", BatteryAt, armed: true), Group(field, Team, "forward-observer-team", TeamAt), Group(field, Enemy, "rifle-section", EnemyAt));

    /// <summary>The same people without the gear.</summary>
    static ClashTestField WithoutObservers()
    {
        var field = new ClashTestField(coarse: true).InWholeBeats();
        field.Data.GroundComponents["forward-observer-kit"].Observer = false;
        field.Renew();
        return field;
    }

    static List<GroupShelled> Shelling(ClashReport report) => report.Events.OfType<GroupShelled>().ToList();
    static int Out(ClashReport report, int side) => ClashTestField.Out(report.Sides[side]);

    [Test]
    public void Artillery_ShellsWhatOthersSee_OverAHill_AndStaysWhereItIs()
    {
        var field = new ClashTestField(coarse: true);
        var setup = BehindTheHill(field, 1);
        Assert.That(setup.Terrain.Shown(BatteryAt, 2, EnemyAt, 1.75), Is.EqualTo((0.0, 0.0)), "the guns do not see it");
        var report = field.Runner.Run(setup);
        var shelling = Shelling(report);
        Assert.That(shelling, Is.Not.Empty);
        Assert.That(shelling, Has.All.Matches<GroupShelled>(s => s is { GroupId: Battery, TargetId: Enemy } && s.LandedM.Count == s.Rounds));
        Assert.That(report.Events.OfType<GroupFired>(), Is.Empty);
        Assert.That(report.Events.OfType<GroupMoved>().Where(m => m.GroupId == Battery), Is.Empty);
        Assert.That(Out(report, 1), Is.GreaterThan(0));
        Assert.That(report.Events.OfType<MemberHit>(), Has.All.Matches<MemberHit>(h => h.ByGroupId == Battery && h.Shot == null && h.RoundId == "round-105mm-howitzer"));
        // Its hits are those that follow it.
        for (int i = 0; i < report.Events.Count; i++)
            if (report.Events[i] is GroupShelled s)
                Assert.That(report.Events.Skip(i + 1).TakeWhile(e => e is MemberHit).Count(), Is.EqualTo(s.Hits));

        string log = ClashLog.Write(report, field.Data);
        Assert.That(log, Does.Contain("105 mm howitzer shell from 2300 m, directed by "));
        Assert.That(ClashLog.Lines(report, field.Data).SelectMany(l => l.Hits).Count(), Is.EqualTo(report.Events.OfType<MemberHit>().Count()));
        Assert.That(BattleLog.Summary(report, field.Data), Does.Contain("its artillery lobbed"));

        // With nobody before the hill nothing is spotted, and nothing is shelled.
        var alone = field.Runner.Run(Setup(field, 1, setup.Terrain, setup.Sides[0].Groups[0], setup.Sides[1].Groups[0]));
        Assert.That(Shelling(alone), Is.Empty);
    }

    [Test]
    public void Artillery_KeepsItsShellsAwayFromItsOwnSide_AndFromItself()
    {
        var field = new ClashTestField(coarse: true);
        double close = field.Rules.Strike.DangerCloseM;
        for (int seed = 1; seed <= 10; seed++)
        {
            var setup = BehindTheHill(field, seed);
            var near = setup.Sides[0].Groups[1] with { PositionM = EnemyAt - new Vec2d(close, 0) };
            Assert.That(Shelling(field.Runner.Run(Setup(field, seed, setup.Terrain, setup.Sides[0].Groups[0], near, setup.Sides[1].Groups[0]))), Is.Empty, "with its own observers beside it");
            // Nearer than the least range, behind a wall of its own.
            var least = field.Data.GroundComponents["howitzer-105mm"].MinRangeM;
            var battery = setup.Sides[0].Groups[0] with { PositionM = new Vec2d(1400, 2000) };
            var enemy = setup.Sides[1].Groups[0] with { PositionM = new Vec2d(1400 + least - 50, 2000) };
            var watchers = setup.Sides[0].Groups[1] with { PositionM = enemy.PositionM + new Vec2d(500, 0) };
            Assert.That(Shelling(field.Runner.Run(Setup(field, seed, setup.Terrain, battery, watchers, enemy))), Is.Empty, "too near for a high arc");
        }
    }

    [Test]
    public void Artillery_ThatIsOverrun_FiresStraightAtWhatItSees()
    {
        // They do not shoot back, or it would not last long.
        var field = BattleTests.FullField();
        var terrain = Hill(field, 1);
        Array.Clear(terrain.HeightM);
        foreach (string enemy in new[] { "rifle-section", "anti-tank-gun-team" })
        {
            var report = field.Runner.Run(Setup(field, 1, terrain, Group(field, Battery, "field-howitzer-battery", new Vec2d(2500, 2000), armed: true), Group(field, Enemy, enemy, EnemyAt)));
            var fired = report.Events.OfType<GroupFired>().Where(f => f.GroupId == Battery).ToList();
            TestContext.Out.WriteLine($"{enemy}: {fired.Sum(f => f.Rounds)} rounds, {fired.Sum(f => f.Hits)} hits, {Out(report, 1)} out");
            Assert.That(fired, Is.Not.Empty.And.All.Property("RoundId").EqualTo("round-105mm-howitzer"), enemy);
            Assert.That(Shelling(report), Is.Empty);
            Assert.That(Out(report, 1), Is.GreaterThan(0), enemy);
        }
    }

    /// <summary>The usual attack with a battery behind each side's line, and Red's with observers.</summary>
    static ClashSetup Attack(ClashTestField field, int seed, ClashPlan plan)
    {
        var setup = field.Attack(seed, plan);
        GroupState Behind(int id, string design, Vec2d at) => Group(field, id, design, at, armed: true) with { FacingDeg = id < 100 ? 0 : 180 };
        var red = setup.Sides[0].Groups.Append(Behind(13, "field-howitzer-battery", setup.ObjectiveM + new Vec2d(-2850, 100))).Append(Behind(14, "self-propelled-battery", setup.ObjectiveM + new Vec2d(-2850, -300)))
            .Append(Behind(15, "forward-observer-team", setup.ObjectiveM + new Vec2d(-2300, 30))).ToList();
        return setup with { Sides = new[] { setup.Sides[0] with { Groups = red }, setup.Sides[1] with { Groups = setup.Sides[1].Groups.Append(Behind(113, "field-howitzer-battery", setup.ObjectiveM + new Vec2d(700, 100))).ToList() } } };
    }

    [Test]
    public void InAnAttack_ArtilleryStaysInTheRear_ObserversStopWhenTheySeeTheEnemy_AndNoShellIsAimedNearFriends()
    {
        var field = new ClashTestField(coarse: true).InWholeBeats();
        // Sight by the ground alone, as the test works it out: since the stock infantry carry smoke grenades (b295851f7), sections pinned
        // in the open hide in smoke, and an observer that cannot see through it goes on (SmokeSpottingTests covers smoke and sight).
        field.Rules.Smoke.BlocksSightAt = 0;
        int directed = 0, undirected = 0, watched = 0;
        for (int seed = 1; seed <= 12; seed++)
            foreach (var plan in new[] { ClashPlan.Frontal, ClashPlan.PinAndFlank })
            {
                var setup = Attack(field, seed, plan);
                var report = field.Runner.Run(setup);
                var frames = ClashPlayback.Frames(report, field.Rules.Beats);
                foreach (var frame in frames)
                {
                    foreach (var g in frame.Where(g => g.State.Id is 13 or 14))
                    {
                        Assert.That((g.State.PositionM - setup.ObjectiveM).Length, Is.GreaterThanOrEqualTo(field.Rules.IndirectFire.StandOffM - 1));
                        Assert.That(g.State.Action, Is.Not.EqualTo(GroupAction.Flank));
                    }
                }
                var known = new HashSet<int>();
                for (int beat = 0; beat < field.Rules.Beats; beat++)
                {
                    var (team, next) = (frames[beat].Single(g => g.State.Id == 15), frames[beat + 1].Single(g => g.State.Id == 15));
                    bool sees = frames[beat].Any(e => e.Side == 1 && e.OnMap && !e.State.Withdrawn && known.Contains(e.State.Id) && (e.State.PositionM - team.State.PositionM).Length <= field.Rules.IndirectFire.ObserveFromM
                        && setup.Terrain.Shown(team.State.PositionM, field.Runner.PieceOf("forward-observer").TallM, e.State.PositionM, field.Runner.PieceOf(e.State.Members[0].DesignId).TallM).OfB > 0);
                    if (sees)
                    {
                        watched++;
                        Assert.That(next.State.Action, Is.Not.EqualTo(GroupAction.Advance).And.Not.EqualTo(GroupAction.Flank));
                    }
                    foreach (var s in report.Events.OfType<GroupSpotted>().Where(s => s.Beat == beat))
                        if (s.Seen)
                            known.Add(s.GroupId);
                        else
                            known.Remove(s.GroupId);
                }
                foreach (var s in Shelling(report))
                {
                    var now = frames[s.Beat + 1];
                    var shooter = now.Single(g => g.State.Id == s.GroupId);
                    var target = now.Single(g => g.State.Id == s.TargetId).State.PositionM;
                    Assert.That(s.RangeM, Is.EqualTo((target - shooter.State.PositionM).Length).Within(1e-6));
                    // Those who have surrendered are out of the fight, and shells do nothing to them.
                    foreach (var own in now.Where(g => g.Side == shooter.Side && g.OnMap && !g.State.Surrendered))
                        Assert.That((own.State.PositionM - target).Length, Is.GreaterThanOrEqualTo(field.Rules.Strike.DangerCloseM));
                    if (s.ObserverId != null)
                        directed++;
                    else
                        undirected++;
                }
            }
        TestContext.Out.WriteLine($"{directed} times directed by observers, {undirected} times without");
        Assert.That(directed, Is.GreaterThan(0));
        Assert.That(undirected, Is.GreaterThan(0));
        Assert.That(watched, Is.GreaterThan(100));
    }

    [Test]
    public void WithArtilleryToo_TheOrderOfGroupsDoesNotMatter_AndPlaybackEndsInTheSavedState()
    {
        var field = new ClashTestField(coarse: true);
        var backwards = field.NewRunner(backwards: true);
        for (int seed = 1; seed <= 6; seed++)
        {
            var setup = Attack(field, seed, seed % 2 == 0 ? ClashPlan.Frontal : ClashPlan.PinAndFlank);
            var report = field.Runner.Run(setup);
            Assert.That(Shelling(report), Is.Not.Empty);
            string events = JsonConvert.SerializeObject(report.Events);
            Assert.That(JsonConvert.SerializeObject(backwards.Run(setup).Events), Is.EqualTo(events), "last group first");
            var copy = GroundBattleJson.Copy(report);
            Assert.That(JsonConvert.SerializeObject(copy.Events), Is.EqualTo(events), "saved and loaded");
            var last = ClashPlayback.Frames(copy, field.Rules.Beats)[^1];
            for (int side = 0; side < 2; side++)
                Assert.That(JsonConvert.SerializeObject(last.Where(g => g.Side == side).Select(g => g.State)), Is.EqualTo(JsonConvert.SerializeObject(report.Sides[side].End)));
        }
    }

    [Test]
    public void AnObserver_MakesArtilleryFasterAndSharper()
    {
        (double OffM, double Rounds, double Out) Measure(ClashTestField field, bool directed)
        {
            var reports = Enumerable.Range(1, 40).Select(seed => field.Runner.Run(BehindTheHill(field, seed))).ToList();
            var shelling = reports.SelectMany(Shelling).ToList();
            Assert.That(shelling, Has.All.Matches<GroupShelled>(s => s.ObserverId == (directed ? Team : null)));
            // Whoever is shelled at the start stays there: until it moves, its place is the one it began with.
            var first = reports.SelectMany(r => Shelling(r).Where(s => !r.Events.OfType<GroupMoved>().Any(m => m.GroupId == Enemy && m.Beat <= s.Beat))).ToList();
            return (first.SelectMany(s => s.LandedM).Average(l => (l - EnemyAt).Length), first.Average(s => s.Rounds), reports.Average(r => Out(r, 1)));
        }
        var with = Measure(new ClashTestField(coarse: true).InWholeBeats(), true);
        var without = Measure(WithoutObservers(), false);
        TestContext.Out.WriteLine(FormattableString.Invariant($"with an observer {with.OffM:0} m off, {with.Rounds:0.0} rounds a beat, {with.Out:0.0} of 10 out; without {without.OffM:0} m, {without.Rounds:0.0} rounds, {without.Out:0.0} out"));
        Assert.That(with.OffM, Is.LessThan(0.5 * without.OffM));
        Assert.That(with.Rounds, Is.GreaterThan(1.5 * without.Rounds));
        Assert.That(with.Out, Is.GreaterThan(2 * without.Out));
    }

    /// <summary>
    /// An enemy section that crosses the front of the observers, or stands in the middle of that way. Fire kills but does not suppress, and
    /// nobody digs in, so that only the movement differs.
    /// </summary>
    static ClashReport Crossing(ClashTestField field, int seed, bool moving, StrikeSource? strikes = null)
    {
        (field.Rules.DigBeatsPerLevel, field.Rules.SuppressionScale, field.Rules.ContactM) = (1e9, 0, 0);
        var setup = Setup(field, seed, Hill(field, seed), Group(field, Battery, "field-howitzer-battery", BatteryAt, armed: strikes == null),
            Group(field, Team, "forward-observer-team", TeamAt), Group(field, Enemy, "rifle-section", new Vec2d(3200, moving ? 800 : 2000)));
        return field.Runner.Run(setup with
        {
            ObjectiveM = new Vec2d(3200, 3200), Strikes = strikes, Sides = new[] { setup.Sides[0], setup.Sides[1] with { Plan = moving ? ClashPlan.Frontal : ClashPlan.Hold } },
        });
    }

    static Vec2d PlaceOf(int id, IEnumerable<PlaybackGroup> frame) => frame.Single(g => g.State.Id == id).State.PositionM;

    [TestCase(true)]
    [TestCase(false)]
    public void Shells_FallBehindATargetThatMoves_HalfAsFarWithAnObserver_AndHitItLess(bool directed)
    {
        (double BehindM, double ExpectedM, double HitsPerRound) Measure(bool moving, bool lag)
        {
            var field = directed ? new ClashTestField(coarse: true).InWholeBeats() : WithoutObservers();
            var gun = field.Data.GroundComponents["howitzer-105mm"];
            var rules = field.Rules.IndirectFire;
            if (!lag)
                (rules.FireDirectionDelayS, gun.FlightSpeedMs) = (0, 0);
            double behind = 0, expected = 0;
            int rounds = 0, hits = 0;
            for (int seed = 1; seed <= 400; seed++)
            {
                var report = Crossing(field, seed, moving);
                var frames = ClashPlayback.Frames(report, field.Rules.Beats);
                foreach (var s in Shelling(report))
                {
                    Assert.That(s.ObserverId, Is.EqualTo(directed ? Team : (int?)null));
                    Vec2d from = PlaceOf(Enemy, frames[s.Beat]), to = PlaceOf(Enemy, frames[s.Beat + 1]);
                    double way = (to - from).Length;
                    if (way > 0 == moving)
                    {
                        rounds += s.Rounds;
                        hits += s.Hits;
                        double lagS = lag ? rules.FireDirectionDelayS + s.RangeM / gun.FlightSpeedMs : 0;
                        expected += s.Rounds * way * lagS / (field.Rules.BeatMinutes * 60) * (directed ? 0.5 : 1);
                        behind += s.LandedM.Sum(l => (to.Y - l.Y) * (moving ? Math.Sign(to.Y - from.Y) : 1));
                    }
                    // With losses it is a smaller target, or runs.
                    if (s.Hits > 0)
                        break;
                }
            }
            Assert.That(rounds, Is.GreaterThan(500));
            return (behind / rounds, expected / rounds, (double)hits / rounds);
        }
        var still = Measure(moving: false, lag: true);
        var crossing = Measure(moving: true, lag: true);
        var crossingWithoutLag = Measure(moving: true, lag: false);
        TestContext.Out.WriteLine(FormattableString.Invariant($"m behind, m expected, hits a round: still {still}, moving {crossing}, moving if shells took no time {crossingWithoutLag}"));
        Assert.That(still, Is.EqualTo(Measure(moving: false, lag: false)), "one that stands still is hit as if shells took no time");
        double off = directed ? 4 : 12;
        Assert.That(still.BehindM, Is.EqualTo(0).Within(off));
        Assert.That(crossing.ExpectedM, directed ? Is.InRange(25, 45) : Is.InRange(50, 90));
        Assert.That(crossing.BehindM, Is.EqualTo(crossing.ExpectedM).Within(off));
        Assert.That(crossing.HitsPerRound, Is.LessThan(0.9 * still.HitsPerRound).And.LessThan(0.9 * crossingWithoutLag.HitsPerRound));
    }

    [Test]
    public void StrikesFromOrbit_FallABeatBehindATargetThatMoves_AndHalfABeatWithAnObserver()
    {
        // Without scatter, and large enough to reach some of those who have gone half a beat's way.
        double Hits(bool directed, bool moving)
        {
            var field = directed ? new ClashTestField(coarse: true).InWholeBeats() : WithoutObservers();
            const int at = 8;
            int count = 0, hits = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                var report = Crossing(field, seed, moving, (beat, calledFor) => beat == at && calledFor[0] is { } call
                    ? new[] { new StrikeLanding(0, call.AtM, "slug", 120, 120) { ObserverId = call.ObserverId } } : Array.Empty<StrikeLanding>());
                if (report.Events.OfType<StrikeLanded>().SingleOrDefault() is not { Landing: var landing })
                    continue;
                var frames = ClashPlayback.Frames(report, field.Rules.Beats);
                Vec2d from = PlaceOf(Enemy, frames[at - 1]), to = PlaceOf(Enemy, frames[at]);
                Assert.That(landing.ObserverId, Is.EqualTo(directed ? Team : (int?)null));
                Assert.That((to - from).Length, moving ? Is.GreaterThan(200) : Is.Zero);
                Assert.That((landing.AtM - (directed ? (from + to) * 0.5 : from)).Length, Is.LessThan(1e-6));
                hits += report.Events.OfType<MemberHit>().Count();
                count++;
            }
            Assert.That(count, Is.GreaterThan(15));
            return (double)hits / count;
        }
        double movingDirected = Hits(true, true), moving = Hits(false, true);
        TestContext.Out.WriteLine(FormattableString.Invariant($"of 10 people who move {movingDirected:0.0} hit with an observer, {moving:0.0} without"));
        Assert.That((Hits(true, false), Hits(false, false)), Is.EqualTo((10.0, 10.0)), "those who stand still get all of it");
        Assert.That(movingDirected, Is.InRange(2, 8));
        Assert.That(moving, Is.LessThan(1));
    }

    [Test]
    public void ShellsAreNotAimedNearFriends_WhomTheTargetHasJustLeft()
    {
        var field = new ClashTestField(coarse: true).InWholeBeats();
        // Aimed at where it was at the start of the beat.
        (field.Rules.IndirectFire.FireDirectionDelayS, field.Rules.IndirectFire.ObservedLeadLagShare, field.Rules.ContactM) = (field.Rules.BeatMinutes * 60, 1, 0);
        double keep = field.Rules.Strike.DangerCloseM + field.Data.GroundComponents["howitzer-105mm"].ScatterM * field.Rules.IndirectFire.ObservedScatterShare;
        int shellings = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var setup = Setup(field, seed, Hill(field, seed), Group(field, Battery, "field-howitzer-battery", BatteryAt, armed: true), Group(field, Team, "forward-observer-team", TeamAt),
                Group(field, 3, "rifle-section", new Vec2d(3200, 1300)), Group(field, Enemy, "rifle-section", new Vec2d(3200, 1500)));
            var report = field.Runner.Run(setup with { ObjectiveM = new Vec2d(3200, 3200), Sides = new[] { setup.Sides[0], setup.Sides[1] with { Plan = ClashPlan.Frontal } } });
            var frames = ClashPlayback.Frames(report, field.Rules.Beats);
            foreach (var s in Shelling(report))
            {
                shellings++;
                foreach (int beat in new[] { s.Beat, s.Beat + 1 })
                    foreach (var own in frames[s.Beat + 1].Where(g => g.Side == 0 && g.OnMap))
                        Assert.That((own.State.PositionM - PlaceOf(Enemy, frames[beat])).Length, Is.GreaterThanOrEqualTo(keep));
            }
        }
        Assert.That(shellings, Is.GreaterThan(20));
    }

    [Test]
    public void WhatAnObserverSees_IsShelledAndStruckFirst_AndOnlyWhileTheObserverCanSeeIt()
    {
        var field = new ClashTestField(coarse: true).InWholeBeats();
        // Sight by the ground and the wall alone: smoke the sections throw would hide the enemy from its watchers (see above).
        field.Rules.Smoke.BlocksSightAt = 0;
        // Another enemy, twice as many, watched by a section without the gear.
        field.Data.GroundGroups["crowd"] = new Pulsar4X.Blueprints.GroundGroupBlueprint { UniqueID = "crowd", Name = "crowd", Members = { ["rifle-soldier"] = 12 } };
        field.Data.GroundGroups["few"] = new Pulsar4X.Blueprints.GroundGroupBlueprint { UniqueID = "few", Name = "few", Members = { ["rifle-soldier"] = 6 } };
        List<(FireCall? Call, HashSet<int> Spotted)> Run(int seed, Func<GroupState, GroupState> team, out ClashReport report)
        {
            var calls = new List<FireCall?>();
            // A wall between the two, so that each is seen by its own watchers only.
            var terrain = Hill(field, seed);
            for (double x = 1825; x < terrain.LengthM; x += terrain.CellM)
                terrain.HeightM[terrain.CellAt(new Vec2d(x, 2000))] = 60;
            var setup = Setup(field, seed, terrain, Group(field, Battery, "field-howitzer-battery", BatteryAt, armed: true),
                team(Group(field, Team, "forward-observer-team", TeamAt - new Vec2d(0, 900))), Group(field, 3, "rifle-section", TeamAt + new Vec2d(0, 900)),
                Group(field, Enemy, "few", EnemyAt - new Vec2d(0, 900)), Group(field, OtherEnemy, "crowd", EnemyAt + new Vec2d(0, 900))) with
            { Strikes = (_, calledFor) => { calls.Add(calledFor[0]); return Array.Empty<StrikeLanding>(); } };
            report = field.Runner.Run(setup);
            var spotted = new HashSet<int>();
            var result = new List<(FireCall?, HashSet<int>)>();
            for (int beat = 0; beat < calls.Count; beat++)
            {
                result.Add((calls[beat], spotted.ToHashSet()));
                foreach (var s in report.Events.OfType<GroupSpotted>().Where(s => s.Beat == beat))
                    if (s.Seen)
                        spotted.Add(s.GroupId);
                    else
                        spotted.Remove(s.GroupId);
                // Who has left the fight is no target any more.
                spotted.ExceptWith(report.Events.OfType<GroupWithdrew>().Where(w => w.Beat <= beat).Select(w => w.GroupId));
            }
            return result;
        }

        int both = 0;
        for (int seed = 1; seed <= 10; seed++)
        {
            var calls = Run(seed, g => g, out var report);
            foreach (var s in Shelling(report))
                Assert.That(s.ObserverId, Is.EqualTo(s.TargetId == Enemy ? Team : (int?)null));
            foreach (var beat in Shelling(report).GroupBy(s => s.Beat))
                Assert.That(beat.Select(s => s.TargetId).Distinct().Count(), Is.EqualTo(1));
            foreach (var (call, spotted) in calls.Where(c => c.Spotted.IsSupersetOf(new[] { Enemy, OtherEnemy })))
            {
                Assert.That(call!.Value.ObserverId, Is.EqualTo(Team), "the smaller group, since an observer sees it");
                Assert.That(call.Value.AtM.Y, Is.LessThan(2000));
                both++;
            }

            // Those who are out, and those whom the hill hides it from, direct nothing.
            foreach (var gone in new Func<GroupState, GroupState>[]
            {
                g => g with { Members = g.Members.Select(m => m with { Condition = GroundCondition.Out }).ToList() },
                g => g with { PositionM = new Vec2d(1000, 1100) },
            })
            {
                var without = Run(seed, gone, out var blind);
                Assert.That(Shelling(blind).Select(s => s.ObserverId), Has.All.Null);
                Assert.That(without.Select(c => c.Call?.ObserverId), Has.All.Null);
            }

            // Nor do the pinned, until they look up again.
            var pinned = Run(seed, g => g with { Suppression = 100 }, out var later);
            int free = later.Events.OfType<GroupPressed>().First(p => p.GroupId == Team && p.Suppression < field.Rules.PinnedAt).Beat;
            Assert.That(free, Is.GreaterThan(0));
            Assert.That(pinned.Take(free + 1).Select(c => c.Call?.ObserverId), Has.All.Null);
            Assert.That(Shelling(later).Where(s => s.Beat <= free).Select(s => s.ObserverId), Has.All.Null);
            Assert.That(Shelling(later).Where(s => s.Beat > free).Select(s => s.ObserverId), Has.Some.EqualTo(Team));
        }
        Assert.That(both, Is.GreaterThan(20));
    }

    /// <summary>
    /// Strikes from orbit for an army that attacks one that is dug in, with observer teams and with the same people without the gear. Each has
    /// 120 m of scatter.
    /// </summary>
    [Test]
    public void StrikesFromOrbit_FallCloser_WhenAnObserverDirectsThem()
    {
        (int Directed, int All) Fight(ClashTestField field)
        {
            int directed = 0, all = 0;
            for (int seed = 1; seed <= 20; seed++)
            {
                var terrain = field.Terrain(seed);
                var battle = new GroundBattle
                {
                    Seed = SeedTree.Root(seed), AirDensityKgM3 = 1.2, Terrain = terrain, ObjectiveM = terrain.CrestM, SideNames = new[] { "Red", "Blue" }, WindowOpens = ClashTestField.Contact,
                };
                var red = field.Force(1, terrain.CrestM, true, 0).Concat(field.Force(21, terrain.CrestM, true, 0)).Append(Group(field, 41, "forward-observer-team", terrain.CrestM, armed: true)).Append(Group(field, 42, "forward-observer-team", terrain.CrestM, armed: true));
                battle.Join(field.Runner, 0, "Red army", red.ToList(), ArmyPosture.Attack, 180, ClashTestField.Contact, 250);
                battle.Join(field.Runner, 1, "Blue army", field.Force(1, terrain.CrestM, false, 2), ArmyPosture.Defend, 0, ClashTestField.Contact, 250, dugIn: 2);
                for (int beat = 0; beat < field.Rules.Beats; beat++)
                    battle.StrikeLedger.Add(new StrikeEntry(battle.WindowOpens.AddMinutes(5 * beat + 1), 0, "100 mm railgun", 1e9, 5000, 80, 8, new Vec2d(beat % 2 == 0 ? 120 : -120, 0), 40));
                field.Fight(battle, most: 1);
                var report = battle.Reports.Single();
                var frames = ClashPlayback.Frames(report, field.Rules.Beats);
                var strikes = report.Events.OfType<StrikeLanded>().ToList();
                all += strikes.Count;
                foreach (var strike in strikes.Where(s => s.Landing.ObserverId != null))
                {
                    directed++;
                    // Behind an enemy by half its way in the last beat, and as far from there as the scatter that is left.
                    var before = frames[Math.Max(0, strike.Beat - 1)].ToDictionary(g => g.State.Id, g => g.State.PositionM);
                    Assert.That(frames[strike.Beat].Where(g => g.Side == 1 && g.OnMap && !g.State.Withdrawn).Select(g => ((g.State.PositionM + before[g.State.Id]) * 0.5 - strike.Landing.AtM).Length),
                        Has.Some.EqualTo(120 * field.Rules.IndirectFire.ObservedScatterShare).Within(1e-3));
                    Assert.That(frames[strike.Beat].Single(g => g.State.Id == strike.Landing.ObserverId).State.GroupDesignId, Is.EqualTo("forward-observer-team"));
                }
                string log = ClashLog.Write(report, field.Data);
                Assert.That(log.Contains(", directed by "), Is.EqualTo(strikes.Any(s => s.Landing.ObserverId != null)));
            }
            return (directed, all);
        }
        var with = Fight(new ClashTestField(coarse: true).InWholeBeats());
        var without = Fight(WithoutObservers());
        TestContext.Out.WriteLine($"{with.Directed} of {with.All} strikes directed; without the gear {without.Directed} of {without.All}");
        Assert.That(with.Directed, Is.GreaterThan(50));
        Assert.That(without.Directed, Is.Zero);
    }
}

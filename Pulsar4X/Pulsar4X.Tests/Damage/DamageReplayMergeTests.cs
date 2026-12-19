using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>Recent hits on one ship glued into one combined replay (<see cref="DamageReplayMerge"/>), a view over the stored records.</summary>
[TestFixture]
public class DamageReplayMergeTests
{
    static readonly DateTime T0 = new(2050, 1, 1, 12, 0, 0);

    static DamageReplaySlot Slot(string id, float before, float after) => new(id, "Part " + id, before, after, after <= 0);

    static DamageReplayRecord Record(long seq, int target, double atS, DamageReplay? replay = null, string engine = SimpleDamageEngine.EngineId,
        string hash = "hash", params DamageReplaySlot[] slots) =>
        new(seq, T0.AddSeconds(atS), target, "Ship " + target, 1, engine, DamageStatus.Completed, null,
            new DamageReplayScene(hash, 10, 4, Array.Empty<Vec2d>(), Array.Empty<DamageReplayZone>()),
            new[] { new DamageReplayImpact("Kinetic", new Vec3d(seq, 0, 0), new Vec3d(-1, 0, 0), 1e6, $"gun{seq}") }, replay, slots,
            0, 0, false, $"Hit by gun {seq}");

    static DamageReplay Frames(params (double T, string Slot, float H)[] frames) => new(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(),
        frames.Select(f => new ReplayFrame(f.T, new Dictionary<string, float> { [f.Slot] = f.H },
            new[] { new ReplayRay(new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), 1) { StartS = f.T, EndS = f.T + 0.0005 } })).ToList(),
        new[] { new ReplayTrack("p", "projectile", new[] { 0.0, frames.Max(f => f.T) }, new[] { new Vec3d(5, 0, 0), new Vec3d(0, 0, 0) }) });

    static DamageReplay Grid(params double[] times) => new(new[] { new ReplayMoment(times[^1], "breach", "s1") },
        times.Reverse().Select(t => new ReplayKeyframe(t, "plan", new Rect2d(-5, -2, 10, 4), 2, 1, new byte[2], new float[2])).ToList(),
        Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>());

    static DamageReplay ThreeD(double shotEndS, double hpBefore, double hpAfter, bool fire = false) =>
        new(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(),
            new[] { new ReplayFrame(shotEndS / 2, new Dictionary<string, float> { ["s1"] = (float)(hpAfter / 100) }) }, Array.Empty<ReplayTrack>())
        {
            Model = new ReplayModel3D(new[] { new Vec3d(0, 0, 0) }, Array.Empty<ReplayPlate3D>(),
                new[] { new ReplayModule3D("s1", "Reactor", "Reactor", new Vec3d(-1, -1, -1), new Vec3d(1, 1, 1), 100) }, 10, 4, 4),
            Shots = new[]
            {
                new ReplayShot(0, 0, shotEndS, "slug", "none", "Penetration", null, 0, 0, 0, false,
                    new[] { new ReplayShotEvent(shotEndS / 2, "Perforation", new Vec3d(0, 0, 0), "p", 10, 5, 6, 7, true, 1, 1, null, "s1") }, 1),
            },
            Modules = new[] { new ReplayModuleStatus("s1", hpBefore, hpAfter, 100, fire, false, false) },
        };

    [Test]
    public void HitsOnOneShip_WithinTheWindowOfTheFirst_AreGrouped_BothEndsIncluded()
    {
        var records = new[]
        {
            Record(1, 7, 0), Record(2, 7, 2), Record(3, 7, 5), // 5.0 s after the first: in
            Record(4, 7, 5.001), Record(5, 7, 9),             // a new group from 5.001 s
            Record(6, 8, 1),                                  // another ship, alone
        };
        var groups = DamageReplayMerge.Group(records, 5);
        Assert.That(groups.Select(g => g.Members.Select(m => m.Sequence)), Is.EqualTo(new[] { new long[] { 1, 2, 3 }, new long[] { 4, 5 } }));
        Assert.That(groups.All(g => g.TargetId == 7), Is.True);
        Assert.That(groups[0].SpanS, Is.EqualTo(5));
        Assert.That(groups[0].Key, Is.EqualTo(1));

        Assert.That(DamageReplayMerge.Group(records, 4.999).Select(g => g.Members.Select(m => m.Sequence)),
            Is.EqualTo(new[] { new long[] { 1, 2 }, new long[] { 3, 4, 5 } }), "5 s is just out, so 3 starts a group that 4 and 5 (4 s after it) join");
    }

    [Test]
    public void TheWindowIsAnchoredOnTheGroupsFirstHit_NotChained()
    {
        var records = new[] { Record(1, 7, 0), Record(2, 7, 4), Record(3, 7, 8), Record(4, 7, 12) };
        Assert.That(DamageReplayMerge.Group(records, 5).Select(g => g.Members.Select(m => m.Sequence)),
            Is.EqualTo(new[] { new long[] { 1, 2 }, new long[] { 3, 4 } }), "8 s is 4 s after 4 s, but 8 s after the first");
    }

    [Test]
    public void AWindowOfZero_OrLess_TurnsMergingOff_AndASingleHitIsNeverCombined()
    {
        var records = new[] { Record(1, 7, 0), Record(2, 7, 0) };
        Assert.That(DamageReplayMerge.Group(records, 0), Is.Empty);
        Assert.That(DamageReplayMerge.Group(records, -3), Is.Empty);
        Assert.That(DamageReplayMerge.Group(records, double.NaN), Is.Empty);
        Assert.That(DamageReplayMerge.Group(records, 0.001).Single().Members, Has.Count.EqualTo(2), "two hits at the same instant");
        Assert.That(DamageReplayMerge.Group(new[] { Record(1, 7, 0) }, 5), Is.Empty);
    }

    [Test]
    public void Members_AreInGameTimeOrder_ThenStoreOrder_WhateverOrderTheyComeIn()
    {
        var records = new[] { Record(5, 7, 3), Record(2, 7, 1), Record(4, 7, 1), Record(1, 7, 2) };
        var group = DamageReplayMerge.Group(records, 5).Single();
        Assert.That(group.Members.Select(m => m.Sequence), Is.EqualTo(new long[] { 2, 4, 1, 5 }));
        Assert.That(group.GameTime, Is.EqualTo(T0.AddSeconds(1)));
    }

    [Test]
    public void TheStore_OffersCombinedEntries_AsAViewOverItsRecords_WithTheSetting()
    {
        var store = new DamageReplayStore();
        Assert.That(store.MergeWindowS, Is.EqualTo(DamageReplayStore.DefaultMergeWindowS).And.EqualTo(5));
        store.Add(Record(0, 7, 0));
        store.Add(Record(0, 7, 3));
        store.Add(Record(0, 9, 3));
        var combined = store.Combined().Single();
        Assert.That(combined.Members.Select(m => m.Sequence), Is.EqualTo(new long[] { 1, 2 }));
        Assert.That(store.Snapshot(), Has.Count.EqualTo(3), "the single records stay");
        Assert.That(combined.Members[0], Is.SameAs(store.Snapshot()[0]), "the group holds the stored records themselves");

        long version = store.Version;
        store.MergeWindowS = 0;
        Assert.That(store.Version, Is.GreaterThan(version), "a window opened on the store refreshes");
        Assert.That(store.Combined(), Is.Empty);
        store.MergeWindowS = -1;
        Assert.That(store.MergeWindowS, Is.EqualTo(0));
        store.MergeWindowS = 2;
        Assert.That(store.Combined(), Is.Empty, "3 s apart, window 2 s");
    }

    [Test]
    public void TwoPlanHits_PlayEndToEnd_WithEachHitsFramesRaysTracksAndImpactsShifted()
    {
        var a = Record(1, 7, 0, Frames((0.001, "s1", 0.5f), (0.002, "s2", 0.9f)), slots: new[] { Slot("s1", 1, 0.5f), Slot("s2", 1, 0.9f) });
        var b = Record(2, 7, 1, Frames((0.0005, "s1", 0.2f)), slots: new[] { Slot("s1", 0.5f, 0.2f), Slot("s3", 1, 1) });
        var joined = DamageReplayMerge.Join(new[] { a, b });
        var replay = joined.Replay!;

        double offset = 0.0025 * (1 + DamageReplayMerge.GapShare); // a's end: its last ray ends at 2.5 ms
        Assert.That(joined.Parts!.Select(p => (p.Source.Sequence, p.Hit, p.FrameStart, p.ImpactStart)), Is.EqualTo(new[] { (1L, 1, 0, 0), (2L, 2, 2, 1) }));
        Assert.That(joined.Parts![1].TimeOffsetS, Is.EqualTo(offset).Within(1e-12));
        Assert.That(replay.Frames.Select(f => f.TimeS), Is.EqualTo(new[] { 0.001, 0.002, offset + 0.0005 }).Within(1e-12));
        Assert.That(replay.Frames[2].Rays![0].StartS, Is.EqualTo(offset + 0.0005).Within(1e-12), "a ray's own times move with its hit");
        Assert.That(replay.Frames[2].Rays![0].EndS, Is.EqualTo(offset + 0.001).Within(1e-12));
        Assert.That(replay.Tracks.Select(t => t.TrackId), Is.EqualTo(new[] { "hit1:p", "hit2:p" }));
        Assert.That(replay.Tracks[1].TimesS[0], Is.EqualTo(offset).Within(1e-12));
        Assert.That(joined.Impacts.Select(i => i.SourceId), Is.EqualTo(new[] { "gun1", "gun2" }));
        Assert.That(replay.Moments.Select(m => m.Label), Is.EqualTo(new[] { "Hit 1: Hit by gun 1", "Hit 2: Hit by gun 2" }), "a moment marks each hit's start");

        // Health runs from each slot's first "before" to its last "after".
        Assert.That(joined.Slots.Select(s => (s.SlotId, s.HealthBefore, s.HealthAfter)),
            Is.EqualTo(new[] { ("s1", 1f, 0.2f), ("s2", 1f, 0.9f), ("s3", 1f, 1f) }));
        Assert.That(joined.ComponentsDamaged, Is.EqualTo(2));
        Assert.That(joined.Summary, Is.EqualTo("2 hits over 1 s: Hit by gun 1; Hit by gun 2"));
        Assert.That(joined.GameTime, Is.EqualTo(a.GameTime));

        Assert.That(a.Replay!.Frames[0].TimeS, Is.EqualTo(0.001), "the stored records are not changed");
        Assert.That(a.Parts, Is.Null);
    }

    [Test]
    public void AHitWithNoReplay_GetsOneFrameWithItsAfterHealth_SoStepsShowIt()
    {
        var a = Record(1, 7, 0, null, slots: Slot("s1", 1, 0.6f));
        var b = Record(2, 7, 1, null, slots: Slot("s1", 0.6f, 0f));
        var joined = DamageReplayMerge.Join(new[] { a, b });
        Assert.That(joined.Replay!.Frames.Select(f => f.HealthBySlot["s1"]), Is.EqualTo(new[] { 0.6f, 0f }));
        Assert.That(joined.Replay.Frames[1].TimeS, Is.GreaterThan(joined.Replay.Frames[0].TimeS), "the hits do not share a time");
        Assert.That(joined.Slots.Single().Destroyed, Is.True);
        Assert.That(joined.ComponentsDestroyed, Is.EqualTo(1));
    }

    [Test]
    public void TwoThreeDHits_JoinTheirShotsEventsAndModuleStatus_InOrder()
    {
        var a = Record(1, 7, 0, ThreeD(0.004, 100, 60), DamageSim3DEngineId);
        var b = Record(2, 7, 2, ThreeD(0.002, 60, 10, fire: true), DamageSim3DEngineId);
        var joined = DamageReplayMerge.Join(new[] { a, b });
        var replay = joined.Replay!;
        double offset = 0.004 * (1 + DamageReplayMerge.GapShare);
        Assert.That(replay.Shots!.Select(s => s.Index), Is.EqualTo(new[] { 0, 1 }), "shots renumbered through the hits");
        Assert.That(replay.Shots![1].StartS, Is.EqualTo(offset).Within(1e-12));
        Assert.That(replay.Shots[1].Events.Single().TimeS, Is.EqualTo(offset + 0.001).Within(1e-12));
        Assert.That(joined.Parts!.Select(p => p.ShotStart), Is.EqualTo(new[] { 0, 1 }));
        var status = replay.Modules!.Single();
        Assert.That((status.HpBefore, status.HpAfter, status.OnFire), Is.EqualTo((100.0, 10.0, true)), "before from the first hit, after and flags from the last");
        Assert.That(replay.Model, Is.SameAs(a.Replay!.Model));
        Assert.That(DamageReplayMerge.KindOf(joined), Is.EqualTo(DamageReplayKind.ThreeD));
    }

    [Test]
    public void KeyframeGrids_AreShiftedAndKeptInTimeOrder()
    {
        var a = Record(1, 7, 0, Grid(0, 0.001, 0.003), "sandsim");
        var b = Record(2, 7, 0.5, Grid(0, 0.002), "sandsim");
        var joined = DamageReplayMerge.Join(new[] { a, b });
        double offset = 0.003 * (1 + DamageReplayMerge.GapShare);
        Assert.That(joined.Replay!.Keyframes.Select(k => k.TimeS), Is.EqualTo(new[] { 0, 0.001, 0.003, offset, offset + 0.002 }).Within(1e-12));
        Assert.That(joined.Parts!.Select(p => p.KeyframeStart), Is.EqualTo(new[] { 0, 3 }));
        Assert.That(joined.Replay.Frames, Is.Empty, "a grid hit needs no made-up frame");
        Assert.That(joined.Replay.Moments.Select(m => m.Label), Is.EqualTo(new[] { "Hit 1: Hit by gun 1", "breach", "Hit 2: Hit by gun 2", "breach" }));
        Assert.That(joined.EngineId, Is.EqualTo("sandsim"));
    }

    [Test]
    public void AcrossEngines_EachKindOfPictureIsItsOwnSegment_PlayedBackToBack()
    {
        var members = new[]
        {
            Record(1, 7, 0, Frames((0.001, "s1", 0.9f))),                               // simple: plan
            Record(2, 7, 1, Grid(0, 0.001), "sandsim"),                                  // SandSim grid
            Record(3, 7, 1.5, Grid(0, 0.002), "sandsim"),                                // joins the grid before it
            Record(4, 7, 2, ThreeD(0.001, 100, 90), DamageSim3DEngineId),                // DamageSim3D
            Record(5, 7, 2.5, ThreeD(0.001, 90, 80), DamageSim3DEngineId),
            Record(6, 7, 3, ThreeD(0.001, 80, 70), DamageSim3DEngineId, hash: "lost-a-module"), // a changed scene stays in the segment
            Record(7, 7, 4, Frames((0.001, "s1", 0.5f))),
        };
        var group = DamageReplayMerge.Group(members, 5).Single();
        var segments = group.Segments;
        Assert.That(segments.Select(DamageReplayMerge.KindOf), Is.EqualTo(new[]
        {
            DamageReplayKind.Plan, DamageReplayKind.Grid, DamageReplayKind.ThreeD, DamageReplayKind.Plan,
        }));
        Assert.That(segments[0], Is.SameAs(members[0]), "a segment of one hit is that hit's own record");
        Assert.That(segments[1].Parts!.Select(p => p.Hit), Is.EqualTo(new[] { 2, 3 }), "hits are numbered through the group");
        Assert.That(segments[2].Parts!.Select(p => p.Hit), Is.EqualTo(new[] { 4, 5, 6 }));
        Assert.That(segments[2].Replay!.Moments[0].Label, Does.StartWith("Hit 4:"));
        Assert.That(segments.Select((_, i) => group.FirstHitOf(i)), Is.EqualTo(new[] { 1, 2, 4, 7 }));
        Assert.That(group.Contains(members[3]), Is.True);
        Assert.That(group.Contains(Record(99, 7, 0)), Is.False);
    }

    [Test]
    public void SameEngineHits_WhoseSceneChangesWithEachHit_StayOnePicture_OnTheFirstHitsScene()
    {
        // Each hit destroys a module, so each record has another scene hash (the overnight play test's three-part replay).
        var members = new[]
        {
            Record(1, 7, 0, ThreeD(0.001, 100, 90), DamageSim3DEngineId, hash: "full"),
            Record(2, 7, 1, ThreeD(0.001, 90, 80), DamageSim3DEngineId, hash: "lost-one"),
            Record(3, 7, 2, ThreeD(0.001, 80, 0), DamageSim3DEngineId, hash: "lost-two"),
        };
        var group = DamageReplayMerge.Group(members, 5).Single();
        var joined = group.Segments.Single();
        Assert.That(joined.Parts!.Select(p => p.Hit), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(joined.Scene, Is.SameAs(members[0].Scene), "drawn on the ship before any of the hits");
        Assert.That(joined.Replay!.Model, Is.SameAs(members[0].Replay!.Model));
        Assert.That(joined.Replay.Modules!.Single().HpBefore, Is.EqualTo(100));
        Assert.That(joined.Replay.Modules!.Single().HpAfter, Is.EqualTo(0));
    }

    [Test]
    public void TheKindOfARecord_FollowsWhatItsEngineSent()
    {
        Assert.That(DamageReplayMerge.KindOf(Record(1, 7, 0)), Is.EqualTo(DamageReplayKind.Plan), "no replay at all");
        Assert.That(DamageReplayMerge.KindOf(Record(1, 7, 0, Frames((0.001, "s1", 1f)))), Is.EqualTo(DamageReplayKind.Plan));
        Assert.That(DamageReplayMerge.KindOf(Record(1, 7, 0, Grid(0, 1))), Is.EqualTo(DamageReplayKind.Grid));
        Assert.That(DamageReplayMerge.KindOf(Record(1, 7, 0, ThreeD(0.001, 1, 1))), Is.EqualTo(DamageReplayKind.ThreeD));
    }

    const string DamageSim3DEngineId = "damagesim3d";
}

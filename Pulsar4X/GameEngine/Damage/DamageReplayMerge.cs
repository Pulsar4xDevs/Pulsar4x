using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage;

/// <summary>
/// Glues recent hits on one ship into one combined replay for the Hit Replay viewer, on Pulsar's side only: the engines and the
/// stored records are untouched, and a combined entry is a view over them, worked out again whenever the store changes.
/// <para><b>Grouping.</b> Records on the same target whose game times lie within <c>windowS</c> of the group's first hit (both ends
/// included) form a group; a later hit starts a new group. Only groups of two or more are combined. A window of 0 (or less) turns
/// merging off.</para>
/// <para><b>Segments.</b> A group's hits, in game-time order (then store order), are cut into segments of the same kind
/// (<see cref="DamageReplayKind"/>): a 2D keyframe grid, a 3D engine's records, or a plain plan with frames. A changed scene does
/// not cut a segment: each hit that destroys a module changes the ship's scene hash, and the hits are still on one ship, so they are
/// drawn in one picture, on the first hit's scene and model (the ship before any of them, so nothing destroyed later is missing). Each
/// segment of two or more hits is one record whose frames, keyframes, tracks, moments, shots and events are laid end to end in the
/// replay's own clock (each hit shifted to start after the one before it, with a short gap); a segment of one hit is that hit's own
/// record. Hits whose views cannot share one picture (a SandSim grid beside a DamageSim3D model) land in different segments,
/// which the viewer plays back to back, switching view at the boundary.</para>
/// </summary>
public static class DamageReplayMerge
{
    /// <summary>The gap between two hits laid end to end, as a share of the earlier hit's span.</summary>
    public const double GapShare = 0.1;

    /// <summary>
    /// The groups of <paramref name="records"/> to combine: same target, game times within <paramref name="windowS"/> of the group's
    /// first hit. Each group's members are in game-time order; the groups are ordered by their first hit. Empty when
    /// <paramref name="windowS"/> is 0 or less, or no two hits qualify.
    /// </summary>
    public static IReadOnlyList<DamageReplayGroup> Group(IReadOnlyList<DamageReplayRecord> records, double windowS)
    {
        var groups = new List<DamageReplayGroup>();
        if (!(windowS > 0))
            return groups;
        foreach (var byTarget in records.GroupBy(r => r.TargetId))
        {
            var ordered = byTarget.OrderBy(r => r.GameTime).ThenBy(r => r.Sequence).ToList();
            int start = 0;
            while (start < ordered.Count)
            {
                int end = start + 1;
                while (end < ordered.Count && (ordered[end].GameTime - ordered[start].GameTime).TotalSeconds <= windowS)
                    end++;
                if (end - start >= 2)
                {
                    var members = ordered.GetRange(start, end - start);
                    groups.Add(new DamageReplayGroup(members, Segments(members)));
                }
                start = end;
            }
        }
        return groups.OrderBy(g => g.GameTime).ThenBy(g => g.Key).ToList();
    }

    /// <summary>What kind of picture a record's replay is: the viewer draws each kind its own way.</summary>
    public static DamageReplayKind KindOf(DamageReplayRecord r)
    {
        var replay = r.Replay;
        if (replay == null)
            return DamageReplayKind.Plan;
        if (replay.Keyframes.Count > 0)
            return DamageReplayKind.Grid;
        if (replay.Model != null || replay.Shots != null || replay.Modules != null)
            return DamageReplayKind.ThreeD;
        return DamageReplayKind.Plan;
    }

    /// <summary>
    /// <paramref name="members"/> (in play order) cut into runs of one kind, each run one record: a single hit as it is, two or
    /// more joined by <see cref="Join"/>. The scene hash is not compared (see the class notes).
    /// </summary>
    public static IReadOnlyList<DamageReplayRecord> Segments(IReadOnlyList<DamageReplayRecord> members)
    {
        var segments = new List<DamageReplayRecord>();
        int start = 0, hitIndex = 0;
        while (start < members.Count)
        {
            var kind = KindOf(members[start]);
            int end = start + 1;
            while (end < members.Count && KindOf(members[end]) == kind)
                end++;
            var run = members.Skip(start).Take(end - start).ToList();
            segments.Add(run.Count == 1 ? run[0] : Join(run, hitIndex));
            hitIndex += run.Count;
            start = end;
        }
        return segments;
    }

    /// <summary>
    /// One record playing <paramref name="run"/> (two or more hits of one kind on one ship, in play order) end to end, on the first
    /// hit's scene and model. Its
    /// <see cref="DamageReplayRecord.Parts"/> say where each hit starts. Slot health runs from each slot's first "before" to its
    /// last "after"; module status likewise. A hit without frames gets one frame at its start with its "after" health, so stepping
    /// shows it. A moment "Hit n" marks each hit's start (<paramref name="firstHitIndex"/> + 1 for the first).
    /// </summary>
    public static DamageReplayRecord Join(IReadOnlyList<DamageReplayRecord> run, int firstHitIndex = 0)
    {
        if (run.Count == 0)
            throw new ArgumentException("Nothing to join.", nameof(run));
        var first = run[0];
        var moments = new List<ReplayMoment>();
        var keyframes = new List<ReplayKeyframe>();
        var frames = new List<ReplayFrame>();
        var tracks = new List<ReplayTrack>();
        List<ReplayShot>? shots = null;
        var impacts = new List<DamageReplayImpact>();
        var parts = new List<DamageReplayPart>();
        ReplayModel3D? model = null;
        bool anyModules = false;
        var slots = new Dictionary<string, DamageReplaySlot>(StringComparer.Ordinal);
        var slotOrder = new List<string>();
        var modules = new Dictionary<string, ReplayModuleStatus>(StringComparer.Ordinal);
        var moduleOrder = new List<string>();

        double offset = 0;
        for (int k = 0; k < run.Count; k++)
        {
            var r = run[k];
            var replay = r.Replay;
            parts.Add(new DamageReplayPart(r, firstHitIndex + k + 1, offset, frames.Count, keyframes.Count, shots?.Count ?? 0, impacts.Count));
            moments.Add(new ReplayMoment(offset, $"Hit {firstHitIndex + k + 1}: {r.Summary ?? r.EngineId}"));

            if (replay != null)
            {
                moments.AddRange(replay.Moments.Select(m => m with { TimeS = m.TimeS + offset }));
                keyframes.AddRange(replay.Keyframes.OrderBy(kf => kf.TimeS).Select(kf => kf with { TimeS = kf.TimeS + offset }));
                frames.AddRange(replay.Frames.Select(f => f with
                {
                    TimeS = f.TimeS + offset,
                    Rays = f.Rays?.Select(ray => ray with { StartS = ray.StartS + offset, EndS = ray.EndS + offset }).ToList(),
                }));
                tracks.AddRange(replay.Tracks.Select(t => t with { TrackId = $"hit{firstHitIndex + k + 1}:{t.TrackId}", TimesS = t.TimesS.Select(s => s + offset).ToList() }));
                if (replay.Shots != null)
                {
                    shots ??= new List<ReplayShot>();
                    int shotStart = shots.Count;
                    shots.AddRange(replay.Shots.Select(s => s with
                    {
                        Index = shotStart + s.Index,
                        StartS = s.StartS + offset,
                        Events = s.Events.Select(e => e with { TimeS = e.TimeS + offset }).ToList(),
                    }));
                }
                model ??= replay.Model;
                if (replay.Modules != null)
                {
                    anyModules = true;
                    foreach (var m in replay.Modules)
                    {
                        if (modules.TryGetValue(m.SlotId, out var was))
                            modules[m.SlotId] = m with { HpBefore = was.HpBefore, Detonated = was.Detonated || m.Detonated };
                        else
                        {
                            modules[m.SlotId] = m;
                            moduleOrder.Add(m.SlotId);
                        }
                    }
                }
            }
            if (replay == null || replay.Frames.Count == 0 && replay.Keyframes.Count == 0)
                frames.Add(new ReplayFrame(offset, r.Slots.ToDictionary(s => s.SlotId, s => s.HealthAfter, StringComparer.Ordinal)));

            impacts.AddRange(r.Impacts);
            foreach (var s in r.Slots)
            {
                if (slots.TryGetValue(s.SlotId, out var was))
                    slots[s.SlotId] = s with { HealthBefore = was.HealthBefore };
                else
                {
                    slots[s.SlotId] = s;
                    slotOrder.Add(s.SlotId);
                }
            }

            double span = replay == null ? 0 : EndTime(replay);
            offset += span + Math.Max(span * GapShare, 1e-6);
        }

        var joined = new DamageReplay(moments.OrderBy(m => m.TimeS).ToList(), keyframes, frames, tracks)
        {
            Model = model,
            Shots = shots,
            Modules = anyModules ? moduleOrder.Select(id => modules[id]).ToList() : null,
        };
        var slotList = slotOrder.Select(id => slots[id]).ToList();
        var engines = run.Select(r => r.EngineId).Distinct().ToList();
        var messages = run.Select(r => r.Message).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
        var summaries = run.Select(r => r.Summary).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
        double spanS = (run[^1].GameTime - first.GameTime).TotalSeconds;
        string summary = FormattableString.Invariant($"{run.Count} hits over {spanS:0.#} s")
                         + (summaries.Count > 0 ? ": " + string.Join("; ", summaries) : "");
        return new DamageReplayRecord(first.Sequence, first.GameTime, first.TargetId, first.TargetName, first.TargetFactionId,
            string.Join(" + ", engines), run.Select(r => r.Status).Max(), messages.Count > 0 ? string.Join("; ", messages) : null,
            first.Scene, impacts, joined, slotList,
            slotList.Count(s => !s.Destroyed && s.HealthAfter < s.HealthBefore), slotList.Count(s => s.Destroyed), run.Any(r => r.ShipDestroyed), summary)
        {
            Parts = parts,
            EngineThrottle = first.EngineThrottle,
        };
    }

    /// <summary>
    /// The latest time anything in <paramref name="replay"/> happens: a frame, a ray's end, a keyframe, a moment, a track point or
    /// a shot's end. 0 for an empty replay.
    /// </summary>
    public static double EndTime(DamageReplay replay)
    {
        double end = 0;
        foreach (var f in replay.Frames)
        {
            end = Math.Max(end, f.TimeS);
            foreach (var ray in f.Rays ?? Array.Empty<ReplayRay>())
                end = Math.Max(end, ray.EndS ?? ray.StartS ?? f.TimeS);
        }
        foreach (var k in replay.Keyframes)
            end = Math.Max(end, k.TimeS);
        foreach (var m in replay.Moments)
            end = Math.Max(end, m.TimeS);
        foreach (var t in replay.Tracks)
            foreach (var s in t.TimesS)
                end = Math.Max(end, s);
        foreach (var s in replay.Shots ?? Array.Empty<ReplayShot>())
            end = Math.Max(end, s.StartS + s.DurationS);
        return end;
    }
}

/// <summary>How the viewer draws a record's replay.</summary>
public enum DamageReplayKind
{
    /// <summary>The top-down plan, stepped one engine frame at a time (or before and after).</summary>
    Plan,
    /// <summary>A 2D keyframe cell grid (SandSim).</summary>
    Grid,
    /// <summary>A 3D engine's model, shots and module status (DamageSim3D), with the plan as one tab.</summary>
    ThreeD,
}

/// <summary>
/// Hits on one ship close together in game time, shown as one combined replay.
/// </summary>
/// <param name="Members">The stored records, in game-time order.</param>
/// <param name="Segments">What the viewer plays, in order: each a joined record or a single member (<see cref="DamageReplayMerge.Segments"/>).</param>
public sealed record DamageReplayGroup(IReadOnlyList<DamageReplayRecord> Members, IReadOnlyList<DamageReplayRecord> Segments)
{
    /// <summary>Stays the same while the group's first hit does: the first member's sequence.</summary>
    public long Key => Members[0].Sequence;

    public int TargetId => Members[0].TargetId;
    public string TargetName => Members[0].TargetName;
    public DateTime GameTime => Members[0].GameTime;

    /// <summary>Game seconds from the first hit to the last.</summary>
    public double SpanS => (Members[^1].GameTime - Members[0].GameTime).TotalSeconds;

    public bool Contains(DamageReplayRecord r) => Members.Any(m => m.Sequence == r.Sequence && m.TargetId == r.TargetId);

    /// <summary>The hit number (1 based) of <paramref name="segment"/>'s first hit.</summary>
    public int FirstHitOf(int segment) => Segments.Take(segment).Sum(s => s.Parts?.Count ?? 1) + 1;
}

/// <summary>
/// One hit inside a joined record: its number in its group (1 based), where it starts in the joined replay's clock, and the index of
/// its first frame, keyframe, shot and impact there.
/// </summary>
public sealed record DamageReplayPart(DamageReplayRecord Source, int Hit, double TimeOffsetS, int FrameStart, int KeyframeStart, int ShotStart, int ImpactStart);

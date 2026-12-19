using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Hit Replay viewer's combined replays (<see cref="DamageReplayMerge"/>): recent hits on one ship played as one. Each of its
    /// segments is drawn as any record is, and the segments play back to back: where the kind of picture changes (a SandSim grid,
    /// then a DamageSim3D model), the view switches at the boundary. A timeline above shows every segment, a marker at each hit's
    /// start and the playhead; a click on it jumps there. The maximise button and title-bar double-click live here too.
    /// </summary>
    public partial class DamageReplayWindow
    {
        IReadOnlyList<DamageReplayGroup> _groups = Array.Empty<DamageReplayGroup>();
        long _selectedGroup = -1;
        int _segment;

        /// <summary>Groups worked out again from the records; a group whose hits are unchanged keeps its joined records (and so the view and grid caches).</summary>
        void RefreshGroups(double windowS)
        {
            var old = _groups;
            _groups = DamageReplayMerge.Group(_records, windowS)
                .Select(g => old.FirstOrDefault(o => o.Members.Select(m => m.Sequence).SequenceEqual(g.Members.Select(m => m.Sequence))) ?? g)
                .ToList();
        }

        DamageReplayGroup? GroupOf(DamageReplayRecord r) => r.Sequence < 0 ? null : _groups.FirstOrDefault(g => g.Contains(r));

        /// <summary>
        /// Shows segment <paramref name="segment"/> of <paramref name="g"/>. Opening the combined replay resets the view; moving to
        /// another segment of the one shown keeps the player's camera.
        /// </summary>
        void SelectGroup(DamageReplayGroup g, int segment = 0)
        {
            bool shown = g.Key == _selectedGroup;
            _segment = Math.Clamp(segment, 0, g.Segments.Count - 1);
            if (shown)
                _playing = false;
            else
            {
                Select(g.Segments[_segment]);
                _shownGroup = g;
                _viewSession = g;
            }
            _selectedSequence = -1;
            _selectedGroup = g.Key;
            // Every segment starts at its beginning, keyframe or "before".
            _step = 0;
            _playStep = 0;
        }

        void DisplaySingle(DamageReplayRecord r)
        {
            _shownGroup = null;
            DisplayToolbar(r, null);
            DisplayCameraControls();
            DisplayRecord(r);
        }

        void DisplayGroup(DamageReplayGroup group)
        {
            _segment = Math.Clamp(_segment, 0, group.Segments.Count - 1);
            var segment = group.Segments[_segment];
            _shownGroup = group;
            DisplayToolbar(segment, group);
            DisplayCameraControls();
            DisplayCombinedBar(group);
            bool wasPlaying = _playing;
            DisplayRecord(segment);
            // Played to the end of this segment: go on with the next.
            if (wasPlaying && !_playing && AtEnd(segment) && _segment + 1 < group.Segments.Count)
            {
                SelectGroup(group, _segment + 1);
                _playing = true;
                _playClock = 0;
            }
        }

        /// <summary>Export, and the way between a hit and the combined replay it is part of.</summary>
        void DisplayToolbar(DamageReplayRecord shown, DamageReplayGroup? group)
        {
            if (ImGui.Button("Export MP4..."))
                ImGui.OpenPopup("Export replay##exportPopup");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(group != null
                    ? "Render the whole combined replay, every hit in turn, to a video."
                    : "Render this replay, start to end, to a video: the 3D X-ray when that tab is open, else the plan or grid.");
            DisplayExportPopup(shown, group);

            if (group == null)
            {
                var g = GroupOf(shown);
                if (g == null)
                    return;
                ImGui.SameLine();
                if (ImGui.Button($"Show combined ({g.Members.Count} hits)"))
                    SelectGroup(g, g.Segments.ToList().FindIndex(s => s == shown || s.Parts?.Any(p => p.Source == shown) == true));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(FormattableString.Invariant(
                        $"This hit is one of {g.Members.Count} on {g.TargetName} within {g.SpanS:0.#} s: play them all as one replay."));
                return;
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(260);
            if (ImGui.BeginCombo("##singleHit", "Show one hit alone..."))
            {
                for (int i = 0; i < group.Members.Count; i++)
                {
                    var m = group.Members[i];
                    if (ImGui.Selectable($"Hit {i + 1}: {m.GameTime:HH:mm:ss} {m.EngineId}  {m.Summary}##member{m.Sequence}"))
                        Select(m);
                }
                ImGui.EndCombo();
            }
        }

        /// <summary>
        /// "Combined: n hits", Play all, and the timeline: one band per segment (its width the real seconds it plays), a marker and
        /// number at each hit's start, and the playhead. A click on it moves there.
        /// </summary>
        void DisplayCombinedBar(DamageReplayGroup group)
        {
            ImGui.Text(FormattableString.Invariant($"Combined replay: {group.Members.Count} hits on {group.TargetName} over {group.SpanS:0.#} s of game time"));
            ImGui.SameLine();
            if (ImGui.SmallButton("Play all"))
            {
                SelectGroup(group, 0);
                _playing = true;
                _playClock = 0;
            }
            if (group.Segments.Select(DamageReplayMerge.KindOf).Distinct().Count() > 1)
                ImGui.TextDisabled("The hits come from engines with different pictures: they play back to back, and the view changes at each boundary.");

            var durations = group.Segments.Select(PlaybackDuration).ToList();
            double total = Math.Max(durations.Sum(), 1e-6);
            float width = Math.Max(100, ImGui.GetContentRegionAvail().X);
            const float height = 26;
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##combinedTimeline", new Vector2(width, height));
            bool hovered = ImGui.IsItemHovered();
            var draw = ImGui.GetWindowDrawList();
            float X(double seconds) => origin.X + (float)(seconds / total * width);

            double start = 0;
            string? tip = null;
            var mouse = ImGui.GetIO().MousePos;
            for (int i = 0; i < group.Segments.Count; i++)
            {
                var seg = group.Segments[i];
                var kind = DamageReplayMerge.KindOf(seg);
                var col = kind switch
                {
                    DamageReplayKind.Grid => Colour(0.15f, 0.4f, 0.4f, i == _segment ? 1 : 0.6f),
                    DamageReplayKind.ThreeD => Colour(0.35f, 0.25f, 0.5f, i == _segment ? 1 : 0.6f),
                    _ => Colour(0.3f, 0.3f, 0.33f, i == _segment ? 1 : 0.6f),
                };
                float x0 = X(start), x1 = X(start + durations[i]);
                draw.AddRectFilled(new Vector2(x0, origin.Y + 10), new Vector2(x1, origin.Y + height), col);
                draw.AddRect(new Vector2(x0, origin.Y + 10), new Vector2(x1, origin.Y + height), Colour(0.8f, 0.8f, 0.8f, 0.4f));
                if (hovered && mouse.X >= x0 && mouse.X < x1)
                    tip = $"{kind switch { DamageReplayKind.Grid => "2D grid", DamageReplayKind.ThreeD => "3D", _ => "plan" }}: {seg.EngineId}";
                var parts = seg.Parts ?? new[] { new DamageReplayPart(seg, group.FirstHitOf(i), 0, 0, 0, 0, 0) };
                foreach (var part in parts)
                {
                    float x = X(start + PartSeconds(seg, part));
                    draw.AddLine(new Vector2(x, origin.Y + 8), new Vector2(x, origin.Y + height), Colour(1f, 0.85f, 0.3f, 1), 2);
                    draw.AddText(new Vector2(x + 2, origin.Y - 4), Colour(1f, 0.85f, 0.3f, 1), $"{part.Hit}");
                    if (hovered && Math.Abs(mouse.X - x) < 5)
                        tip = $"Hit {part.Hit}: {part.Source.GameTime:yyyy-MM-dd HH:mm:ss}, {part.Source.EngineId}\n{part.Source.Summary}";
                }
                if (i == _segment)
                {
                    float x = X(start + CurrentSeconds(seg));
                    draw.AddLine(new Vector2(x, origin.Y + 6), new Vector2(x, origin.Y + height + 2), Colour(1, 1, 1, 1), 2);
                }
                start += durations[i];
            }
            if (tip != null)
                ImGui.SetTooltip(tip + "\nClick: move the playhead here.");
            if (ImGui.IsItemClicked())
            {
                double at = Math.Clamp((mouse.X - origin.X) / width, 0, 1) * total;
                double s0 = 0;
                for (int i = 0; i < group.Segments.Count; i++)
                {
                    if (at <= s0 + durations[i] || i == group.Segments.Count - 1)
                    {
                        if (i != _segment)
                            SelectGroup(group, i);
                        SetPlayhead(group.Segments[i], at - s0);
                        _playing = false;
                        break;
                    }
                    s0 += durations[i];
                }
            }
        }

        /// <summary>The ordered keyframes of <paramref name="r"/>: the cached ones when it is the record shown.</summary>
        IReadOnlyList<ReplayKeyframe> KeyframesOf(DamageReplayRecord r) =>
            ReferenceEquals(r, _gridRecord) ? _keyframes : DamageReplayGridRaster.Ordered(r.Replay?.Keyframes);

        /// <summary>
        /// Real seconds <paramref name="r"/> takes to play: the chosen seconds for a grid, a step's time per step for frames. A 3D
        /// record with a SandSim section plays its frames (<see cref="PlaysKeyframes"/>): timing it by its section's one keyframe made
        /// a colony site's video 1 s long.
        /// </summary>
        double PlaybackDuration(DamageReplayRecord r) => PlaysKeyframes(r)
            ? (KeyframesOf(r).Count > 1 ? _playSeconds : 0)
            : ReplayPlayback.FramesDuration(StepCount(r), StepS(r));

        /// <summary>Real seconds into <paramref name="r"/>'s playback at which <paramref name="part"/> starts.</summary>
        double PartSeconds(DamageReplayRecord r, DamageReplayPart part) => PlaysKeyframes(r)
            ? ReplayPlayback.KeyframeSeconds(KeyframesOf(r), _playSeconds, part.KeyframeStart)
            : part.FrameStart * StepS(r);

        /// <summary>Real seconds into the shown record's playback the playhead stands at.</summary>
        double CurrentSeconds(DamageReplayRecord r) => PlaysKeyframes(r) && ReferenceEquals(r, _gridRecord)
            ? ReplayPlayback.KeyframeSeconds(_keyframes, _playSeconds, _playStep)
            : _step * StepS(r) + (_playing ? Math.Min(_playClock, StepS(r)) : 0);

        /// <summary>Moves the playhead of the shown record <paramref name="r"/> to <paramref name="seconds"/> into its playback.</summary>
        void SetPlayhead(DamageReplayRecord r, double seconds)
        {
            UseGridOf(r);
            if (PlaysKeyframes(r))
            {
                _playStep = ReplayPlayback.KeyframesAt(_keyframes, _playSeconds, seconds);
                _step = Math.Clamp((int)Math.Floor(_playStep), 0, _keyframes.Count - 1);
            }
            else
            {
                var (step, clock) = ReplayPlayback.FramesAt(StepCount(r), seconds, StepS(r));
                _step = step;
                _playClock = (float)clock;
            }
        }

        /// <summary>The shown record's playhead is at its end.</summary>
        bool AtEnd(DamageReplayRecord r) => PlaysKeyframes(r) && ReferenceEquals(r, _gridRecord)
            ? _playStep >= _keyframes.Count - 1
            : _step >= StepCount(r);

        /// <summary>A double-click on this window's title bar (not on its close button).</summary>
        bool TitleBarDoubleClicked()
        {
            if (!ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) || !ImGui.IsWindowHovered())
                return false;
            var pos = ImGui.GetWindowPos();
            var size = ImGui.GetWindowSize();
            float bar = ImGui.GetFrameHeight();
            var m = ImGui.GetIO().MousePos;
            return m.Y >= pos.Y && m.Y < pos.Y + bar && m.X >= pos.X && m.X < pos.X + size.X - bar;
        }

        /// <summary>Maximise (remembering where the window was) or restore. Call inside the window.</summary>
        void ToggleMaximised()
        {
            if (_maximised)
            {
                _maximised = false;
                _restoreTo = _normalPlace;
            }
            else
            {
                _normalPlace = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
                _maximised = true;
            }
        }
    }
}

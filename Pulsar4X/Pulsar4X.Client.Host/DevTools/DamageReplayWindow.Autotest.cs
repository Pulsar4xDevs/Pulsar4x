using System.Linq;
using ImGuiNET;

namespace Pulsar4X.Client
{
    /// <summary>
    /// What the dev autotest (<see cref="DevAutotest"/>, <c>--dev-autotest</c>) drives in the Hit Replay viewer, in place of clicks.
    /// Nothing here runs unless the autotest calls it.
    /// </summary>
    public partial class DamageReplayWindow
    {
        /// <summary>The tab to bring to the front on the next draw of a 3D engine's replay.</summary>
        string? _autotestTab;

        ImGuiTabItemFlags TabFlags(string tab) => _autotestTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

        internal void AutotestShowTab(string tab) => _autotestTab = tab;

        /// <summary>Presses "DamageSim3D test hit (dev)"; the reason it gave nothing, or null.</summary>
        internal string? AutotestRunTestHit()
        {
            RunTestHit();
            return _testHit == null ? _testHitProblem ?? "no test hit" : _testHitProblem;
        }

        /// <summary>The DamageSim3D test hit with <paramref name="hits"/> on <paramref name="ship"/>, shown; the reason it gave nothing, or null.</summary>
        internal string? AutotestRunTestHit(Pulsar4X.Engine.Entity ship, System.Collections.Generic.IReadOnlyList<Pulsar4X.Damage.Abstractions.DamageEvent> hits)
        {
            var game = Pulsar4X.Client.Host.GameLifecycle.Instance?.Game;
            if (game == null)
                return "no game";
            _testHit = DamageSim3DTestHit.Run(game, ship, TestHitSequence, out _testHitProblem, hits);
            if (_testHit == null)
                return _testHitProblem ?? "no test hit";
            Select(_testHit);
            _missing = null;
            return _testHitProblem;
        }

        /// <summary>Shows <paramref name="record"/> (a dev record, such as one of <see cref="DamageSim3DTestHit.RunOverTime"/>) as the test hit.</summary>
        internal void AutotestShowRecord(Pulsar4X.Damage.DamageReplayRecord record)
        {
            _testHit = record with { Sequence = TestHitSequence };
            _testHitProblem = null;
            Select(_testHit);
            _missing = null;
        }

        /// <summary>Set to press "Maximise" or "Restore size" on the next draw (it must happen inside the window).</summary>
        bool _autotestToggleMaximised;

        internal void AutotestToggleMaximised() => _autotestToggleMaximised = true;

        internal bool AutotestMaximised => _maximised;

        /// <summary>The combined replays the list shows (as of the last draw).</summary>
        internal int AutotestGroupCount => _groups.Count;

        /// <summary>Selects the newest combined replay (on <paramref name="targetId"/> when given); false when there is none.</summary>
        internal bool AutotestSelectNewestGroup(int? targetId = null)
        {
            var g = _groups.LastOrDefault(x => targetId == null || x.Members[0].TargetId == targetId);
            if (g == null)
                return false;
            SelectGroup(g);
            return true;
        }

        /// <summary>Selects the newest held record with a 3D model in its replay, else the newest; false when none is held.</summary>
        internal bool AutotestSelectNewestRecord()
        {
            var r = _records.LastOrDefault(x => x.Replay?.Model != null) ?? _records.LastOrDefault();
            if (r == null)
                return false;
            Select(r);
            return true;
        }

        /// <summary>
        /// Starts an MP4 export of what is shown, as "Start MP4 export" in the popup does (the X-ray when that tab was shown on the
        /// last draw); the reason it could not start, or null.
        /// </summary>
        internal string? AutotestStartExport()
        {
            var group = _selectedGroup >= 0 ? _groups.FirstOrDefault(g => g.Key == _selectedGroup) : null;
            var shown = group != null ? group.Segments[System.Math.Clamp(_segment, 0, group.Segments.Count - 1)]
                : _selectedSequence == TestHitSequence ? _testHit
                : _records.FirstOrDefault(r => r.Sequence == _selectedSequence);
            if (shown == null)
                return "nothing selected";
            var records = group?.Segments ?? new[] { shown };
            StartExport(shown, group, _xrayTabShown && records.Any(r => r.Replay?.Model != null), png: false);
            return _export == null ? _exportMessage ?? "the export did not start" : null;
        }

        internal bool AutotestExporting => _export != null;

        /// <summary>Moves the step slider: 0 is before the hit, a negative step the last one.</summary>
        internal void AutotestSetStep(int step)
        {
            var r = _selectedSequence == TestHitSequence ? _testHit : _records.FirstOrDefault(x => x.Sequence == _selectedSequence);
            _step = step < 0 && r != null ? StepCount(r) : System.Math.Max(0, step);
            _playing = false;
        }

        /// <summary>Turns the X-ray camera to <paramref name="yawDeg"/>, <paramref name="pitchDeg"/>, its distance times <paramref name="zoom"/>.</summary>
        internal void AutotestXRayView(float yawDeg, float pitchDeg, float zoom = 1f)
        {
            _xrayCamera.SetView(yawDeg, pitchDeg);
            _xrayCamera.Distance *= zoom;
        }

        /// <summary>The X-ray's hull opacity (the "hull" slider).</summary>
        internal float AutotestXRayHullAlpha
        {
            get => _xrayOptions.HullAlpha;
            set => _xrayOptions.HullAlpha = value;
        }

        /// <summary>Orbits the X-ray camera as a mouse drag of (<paramref name="dx"/>, <paramref name="dy"/>) pixels would.</summary>
        internal void AutotestXRayOrbit(float dx, float dy) => _xrayCamera.Orbit(dx, dy);

        /// <summary>Selects the newest held record with an impact cinematic; false when none is held.</summary>
        internal bool AutotestSelectNewestCinematic()
        {
            var r = _records.LastOrDefault(x => x.Cinematic != null);
            if (r == null)
                return false;
            Select(r);
            return true;
        }

        /// <summary>The cinematic of the record shown in the Impact tab on the last draw, or null.</summary>
        internal Pulsar4X.Colonies.Impact.ImpactCinematic? AutotestCinematic => _cinematicTabShown ? _cinematicRecord?.Cinematic : null;

        /// <summary>Puts the Impact tab's playhead at <paramref name="playS"/>, paused, with the follow camera on.</summary>
        internal void AutotestCinematicAt(double playS)
        {
            _cinematicPlayS = playS;
            _cinematicPlaying = false;
            _cinematicView.Follow = true;
        }

        /// <summary>Sets the Impact tab's follow camera style (and the export's, which copies it).</summary>
        internal void AutotestCinematicStyle(Pulsar4X.Colonies.Impact.CinematicCameraStyle style) => _cinematicView.Style = style;

        /// <summary>Turns the follow camera off and moves the free camera from where it is: yaw and pitch by these degrees, distance times <paramref name="zoom"/>.</summary>
        internal void AutotestCinematicOrbit(double yawDeg, double pitchDeg, double zoom)
        {
            _cinematicView.Follow = false;
            _cinematicView.YawDeg += yawDeg;
            _cinematicView.PitchDeg = System.Math.Clamp(_cinematicView.PitchDeg + pitchDeg, 3, 89.95);
            _cinematicView.DistanceM *= zoom;
        }

        /// <summary>Presses "Play all" on the combined replay shown.</summary>
        internal void AutotestPlayAll()
        {
            var g = _groups.FirstOrDefault(x => x.Key == _selectedGroup);
            if (g == null)
                return;
            SelectGroup(g, 0);
            _playing = true;
            _playClock = 0;
        }

        internal bool AutotestPlaying => _playing;

        /// <summary>The segment shown and the hit the playhead is in (as of the last draw).</summary>
        internal (int Segment, int Hit) AutotestShownHit
        {
            get
            {
                var g = _groups.FirstOrDefault(x => x.Key == _selectedGroup);
                if (g == null)
                    return (0, 1);
                var r = g.Segments[System.Math.Clamp(_segment, 0, g.Segments.Count - 1)];
                return (_segment, CurrentPart(r)?.Hit ?? g.FirstHitOf(_segment));
            }
        }

        /// <summary>The X-ray camera now.</summary>
        internal XRayPose AutotestXRayPose => XRayPose.Of(_xrayCamera);

        /// <summary>Sets the camera mode, the move seconds and the seconds per hit for this run only (not saved).</summary>
        internal void AutotestCamera(ReplayCameraMode mode, float transitionS, float hitSeconds)
        {
            _uiState.GameSettings.ReplayCameraMode = mode;
            _uiState.GameSettings.ReplayCameraTransitionS = transitionS;
            _uiState.GameSettings.ReplayHitSeconds = hitSeconds;
        }

        /// <summary>Real seconds into a video of the combined replay shown at which each hit starts, and the kind of picture of its segment.</summary>
        internal System.Collections.Generic.List<(int Hit, double Seconds, string Kind)> AutotestHitStarts()
        {
            var result = new System.Collections.Generic.List<(int, double, string)>();
            var g = _groups.FirstOrDefault(x => x.Key == _selectedGroup);
            if (g == null)
                return result;
            var timeline = ExportTimeline(g.Segments);
            for (int i = 0; i < timeline.Count; i++)
            {
                var (r, start, _) = timeline[i];
                var kind = Pulsar4X.Damage.DamageReplayMerge.KindOf(r).ToString();
                if (r.Parts == null)
                    result.Add((g.FirstHitOf(i), start, kind));
                else
                    foreach (var p in r.Parts)
                        result.Add((p.Hit, start + PartSeconds(r, p), kind));
            }
            return result;
        }

        /// <summary>The last export's file, or why it stopped.</summary>
        internal (string? SavedPath, string? Message) AutotestExportResult => (_exportSavedPath, _exportMessage);
    }
}

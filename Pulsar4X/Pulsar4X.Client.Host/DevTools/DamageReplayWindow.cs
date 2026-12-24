using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Hit Replay viewer: the hits <see cref="DamageService.Replays"/> captured, each drawn top-down (ship frame, nose to the
    /// left, port down: a half turn like the Ship Designer's layout canvas, not a mirror) with its components coloured by health, the incoming hits as arrows and the engine's rays, stepped
    /// one hit frame at a time. When the engine recorded keyframe cell grids (<see cref="DamageReplay.Keyframes"/>) it plays
    /// those instead, drawn as a texture under the component overlay. Reads the live game through the host; it changes nothing
    /// but the store's dev settings.
    /// </summary>
    public partial class DamageReplayWindow : UniquePulsarGuiWindow<DamageReplayWindow>
    {
        IReadOnlyList<DamageReplayRecord> _records = Array.Empty<DamageReplayRecord>();
        long _seenVersion = -1;
        long _selectedSequence = -1;
        int _step;
        bool _playing;
        float _playClock;
        bool _changedOnly = true;

        /// <summary>
        /// Keyframe playback: the playhead as a fractional keyframe index (between two keyframes the grid blends from one to the
        /// next), the real seconds the whole replay takes (slow motion at an even sim-time rate; playback stops at the last
        /// keyframe), and draw the component overlay on the grid (off by default so the engine's own cells show; the overlay's
        /// health tint washes them out).
        /// </summary>
        double _playStep;
        float _playSeconds = (float)DamageReplayGridRaster.DefaultPlaySeconds;
        bool _showComponents = false;

        /// <summary>A projectile's trail is the last this many real seconds of playback.</summary>
        const double TrailRealS = 0.25;

        /// <summary>How the keyframe grid is drawn: the workbench's Game view with Material alpha gas by default.</summary>
        DamageReplayGridRaster.GridView _gridView = DamageReplayGridRaster.GridView.Game;
        DamageReplayGridRaster.GasColourMode _gasMode = DamageReplayGridRaster.GasColourMode.MaterialAlpha;
        static readonly string[] GridViewNames = { "Game", "Material kinds" };
        static readonly string[] GasModeNames = { "Material alpha", "Brightness", "Heat" };

        /// <summary>
        /// The canvas view: how it is picked (<see cref="_viewMode"/>), the manual view the wheel and drag set, the one drawn last
        /// (for the zoom slider), the follow camera's closeness, and whether grid cells stay a whole number of pixels. Reset when
        /// another hit is shown. The hit area and follow track are worked out once per record.
        /// </summary>
        ReplayViewMode _viewMode = ReplayViewMode.Whole;
        ReplayView _view = ReplayView.Whole;
        ReplayView _shownView = ReplayView.Whole;
        float _closeness = (float)ReplayView.DefaultCloseness;
        bool _crisp = true;
        DamageReplayRecord? _viewRecord;
        Rect2d? _focusArea;
        bool _focusAreaKnown;
        Vec2d[]? _followTrack;

        /// <summary>The made-up grid hit from "Load demo grid (dev)"; viewer only, never in the store.</summary>
        DamageReplayRecord? _demo;
        const long DemoSequence = -2;

        /// <summary>The hits from "DamageSim3D test hit (dev)" (<see cref="DamageSim3DTestHit"/>); viewer only, never in the store.</summary>
        DamageReplayRecord? _testHit;
        string? _testHitProblem;
        const long TestHitSequence = -3;

        /// <summary>The 3D X-ray tab: its renderer, camera (framed again for each record), options, and the Events tab's kind filter.</summary>
        readonly XRayRenderer _xray = new();
        readonly XRayCamera _xrayCamera = new();
        readonly XRayOptions _xrayOptions = new();
        // Plumes job: draw the engine plumes of a ship hit while its engines fired (DamageReplayRecord.EngineThrottle).
        bool _xrayPlumes = true;
        DamageReplayRecord? _xrayRecord;
        string? _eventKind;
        static readonly string[] HullColourNames = { "Thickness", "Zone", "Plain" };

        /// <summary>
        /// The record whose keyframes are cached, its keyframes in time order, one texture per keyframe (made the first time it is
        /// shown, never updated in place; zero when SDL could not make it), and SDL's error when it could not.
        /// </summary>
        DamageReplayRecord? _gridRecord;
        IReadOnlyList<ReplayKeyframe> _keyframes = Array.Empty<ReplayKeyframe>();
        readonly Dictionary<int, IntPtr> _gridTextures = new();
        string? _gridError;

        /// <summary>A hit asked for from a ship's log, picked on the next draw once the records are fresh.</summary>
        (long Sequence, int TargetId, DateTime At)? _wanted;

        /// <summary>Shown in place of a hit the log asked for that the store no longer holds.</summary>
        string? _missing;

        /// <summary>
        /// Maximised: the window fills the main viewport's work area (and follows it) until restored to <see cref="_normalPlace"/>,
        /// the place and size it had; <see cref="_restoreTo"/> is applied once on the next draw.
        /// </summary>
        bool _maximised;
        (Vector2 Pos, Vector2 Size) _normalPlace;
        (Vector2 Pos, Vector2 Size)? _restoreTo;

        /// <summary>The 3D X-ray tab was the one shown on the last draw, and the size of the last canvas drawn (for the export).</summary>
        bool _xrayTabShown;

        /// <summary>
        /// The Impact tab (a planetary impact's <see cref="ImpactCinematic"/>): its renderer and camera, the record it was set up for,
        /// its own playhead (playback seconds) and whether it plays, and whether it was the tab shown on the last draw (for the export).
        /// </summary>
        readonly ImpactCinematicRenderer _cinematic = new();
        readonly CinematicView _cinematicView = new();
        DamageReplayRecord? _cinematicRecord;
        double _cinematicPlayS;
        bool _cinematicPlaying;
        bool _cinematicTabShown;
        Vector2 _lastCanvasSize = new(1280, 720);

        private DamageReplayWindow()
        {
        }

        internal static DamageReplayWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<DamageReplayWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new DamageReplayWindow());
        }

        /// <summary>
        /// Opens the viewer on the hit with <paramref name="sequence"/>, from a ship's log line. The record must also be on
        /// <paramref name="targetId"/> at <paramref name="at"/>: sequences start again after a load, and the store is a
        /// ring buffer, so a stale link shows a notice instead of another hit.
        /// </summary>
        internal static void OpenAt(int targetId, DateTime at, long sequence)
        {
            var window = GetInstance();
            window._wanted = (sequence, targetId, at);
            window.SetActive();
        }

        /// <summary><see cref="OpenAt"/>, with the 3D X-ray in front.</summary>
        internal static void OpenIn3D(int targetId, DateTime at, long sequence)
        {
            OpenAt(targetId, at, sequence);
            GetInstance()._autotestTab = "3D X-ray";
        }

        internal override void Display()
        {
            if (!IsActive)
            {
                CancelExport("The window was closed.");
                DropGrid();
                return;
            }

            var viewport = ImGui.GetMainViewport();
            if (_maximised)
            {
                ImGui.SetNextWindowPos(viewport.WorkPos, ImGuiCond.Always);
                ImGui.SetNextWindowSize(viewport.WorkSize, ImGuiCond.Always);
            }
            else if (_restoreTo is { } restore)
            {
                ImGui.SetNextWindowPos(restore.Pos, ImGuiCond.Always);
                ImGui.SetNextWindowSize(restore.Size, ImGuiCond.Always);
                _restoreTo = null;
            }
            else
                // At most the game window less a margin: at the default 1280 x 720 a 700-high window ran off the bottom.
                ImGui.SetNextWindowSize(Vector2.Min(new Vector2(1100, 700), viewport.WorkSize - new Vector2(80, 80)), ImGuiCond.FirstUseEver);
            // No collapse: a double-click on the title bar maximises instead.
            var flags = ImGuiWindowFlags.NoCollapse | (_maximised ? ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize : ImGuiWindowFlags.None);
            using (var w = Window.Scope("Hit Replay Viewer", ref IsActive, flags))
            {
                if (!w.Visible)
                    return;
                if (TitleBarDoubleClicked() || _autotestToggleMaximised)
                    ToggleMaximised();
                _autotestToggleMaximised = false;

                var store = GameLifecycle.Instance?.Game?.Damage.Replays;
                if (store == null)
                {
                    ImGui.Text("No game loaded.");
                    return;
                }
                if (store.Version != _seenVersion)
                {
                    _records = store.Snapshot();
                    _seenVersion = store.Version;
                    RefreshGroups(store.MergeWindowS);
                }
                if (_wanted is { } wanted)
                {
                    _wanted = null;
                    var hit = _records.FirstOrDefault(r => r.Sequence == wanted.Sequence && r.TargetId == wanted.TargetId && r.GameTime == wanted.At);
                    if (hit != null)
                    {
                        Select(hit);
                        _missing = null;
                    }
                    else
                    {
                        _selectedSequence = -1;
                        _missing = "This hit replay is no longer available. Replays are kept in memory only, for the last "
                                   + $"{store.Capacity} hits, and not across a save and load.";
                    }
                }

                var avail = ImGui.GetContentRegionAvail();
                bool exporting = _export != null;
                if (ImGui.BeginChild("ReplayList", new Vector2(340, avail.Y), ImGuiChildFlags.Borders))
                {
                    if (ImGui.SmallButton(_maximised ? "Restore size" : "Maximise"))
                        ToggleMaximised();
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(_maximised ? "Back to the size and place it had. A double-click on the title bar does the same."
                            : "Fill the main window. A double-click on the title bar does the same.");
                    // The list stays readable while an export runs, but picking another hit waits for it.
                    if (exporting)
                        ImGui.BeginDisabled();
                    DisplayList(store);
                    if (exporting)
                        ImGui.EndDisabled();
                }
                ImGui.EndChild();
                ImGui.SameLine();
                if (ImGui.BeginChild("ReplayDetail", new Vector2(0, avail.Y), ImGuiChildFlags.Borders))
                {
                    var group = _selectedGroup >= 0 ? _groups.FirstOrDefault(g => g.Key == _selectedGroup) : null;
                    var record = group != null ? group.Segments[Math.Clamp(_segment, 0, group.Segments.Count - 1)]
                        : _selectedSequence == DemoSequence ? _demo
                        : _selectedSequence == TestHitSequence ? _testHit
                        : _records.FirstOrDefault(r => r.Sequence == _selectedSequence);
                    if (_export != null)
                        DisplayExportProgress();
                    else
                    {
                        DisplayExportResult();
                        if (_selectedGroup >= 0 && group == null)
                            ImGui.TextWrapped("This combined replay is no longer available: its first hit has left the store, or the merge window changed.");
                        else if (record == null && _missing != null)
                            ImGui.TextWrapped(_missing);
                        else if (record == null)
                            ImGui.TextWrapped("Pick a hit on the left. Hits are captured when the target is a player's or a player has a sensor contact on it.");
                        else if (group != null)
                            DisplayGroup(group);
                        else
                            DisplaySingle(record);
                    }
                }
                ImGui.EndChild();
            }
        }

        void DisplayList(DamageReplayStore store)
        {
            bool all = store.CaptureAll;
            if (ImGui.Checkbox("Capture every hit (dev)", ref all))
                store.CaptureAll = all;
            int cap = store.Capacity;
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputInt("Keep last", ref cap))
                store.Capacity = Math.Clamp(cap, 1, 1000);
            ImGui.SameLine();
            if (ImGui.Button("Clear"))
                store.Clear();
            float window = (float)store.MergeWindowS;
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputFloat("Merge hits within (s)", ref window, 1, 5, "%.1f"))
                store.MergeWindowS = Math.Clamp(window, 0, 3600);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Hits on one ship within this many game seconds of the first are also listed as one combined replay, "
                                 + "played end to end. The single hits stay. 0 turns it off.");
            ImGui.Text($"{_records.Count} hit(s) held");
            ImGui.SameLine();
            if (ImGui.SmallButton("Load demo grid (dev)"))
            {
                _demo ??= DamageReplayDemo.Build(DemoSequence, DateTime.Now);
                Select(_demo);
                _missing = null;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Adds a made-up hit with a keyframe cell grid, to see grid playback. Viewer only.");
            if (ImGui.SmallButton("DamageSim3D test hit (dev)"))
                RunTestHit();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Three made-up hits on your biggest ship, resolved by the DamageSim3D engine with a full replay, to see the "
                                 + "3D X-ray, Shots, Events and Modules tabs. Nothing is applied to the ship. Viewer only.");
            if (_testHitProblem != null)
                ImGui.TextWrapped(_testHitProblem);
            ImGui.Separator();

            if (_demo != null && ImGui.Selectable($"[DEMO] {_demo.TargetName}\n  {_demo.Replay?.Keyframes.Count} keyframes, not a real hit##replayDemo",
                    _selectedSequence == DemoSequence))
            {
                Select(_demo);
                _missing = null;
            }

            if (_testHit != null && ImGui.Selectable($"{_testHit.TargetName}\n  {_testHit.EngineId}, {_testHit.Impacts.Count} made-up hit(s), not applied##replayTestHit",
                    _selectedSequence == TestHitSequence))
            {
                Select(_testHit);
                _missing = null;
            }

            // Newest first; a combined replay above the newest of its hits.
            var groupAbove = _groups.ToDictionary(g => g.Members[^1].Sequence);
            for (int i = _records.Count - 1; i >= 0; i--)
            {
                var r = _records[i];
                if (groupAbove.TryGetValue(r.Sequence, out var g))
                {
                    string engines = string.Join(" + ", g.Members.Select(m => m.EngineId).Distinct());
                    string glabel = $"[COMBINED] {g.GameTime:yyyy-MM-dd HH:mm:ss}  {g.TargetName}\n"
                                    + FormattableString.Invariant($"  {g.Members.Count} hits over {g.SpanS:0.#} s, {engines}, {g.Segments.Count} part(s)")
                                    + $"##group{g.Key}";
                    if (ImGui.Selectable(glabel, g.Key == _selectedGroup))
                    {
                        SelectGroup(g);
                        _missing = null;
                    }
                }
                string label = $"{r.GameTime:yyyy-MM-dd HH:mm:ss}  {r.TargetName}\n"
                               + (string.IsNullOrEmpty(r.Summary) ? "" : $"  {r.Summary}\n")
                               + $"  {r.EngineId}, {r.Impacts.Count} hit(s): "
                               + $"{r.ComponentsDamaged} damaged, {r.ComponentsDestroyed} destroyed{(r.ShipDestroyed ? ", SHIP LOST" : "")}"
                               + $"##replay{r.Sequence}";
                if (ImGui.Selectable(label, r.Sequence == _selectedSequence))
                {
                    Select(r);
                    _missing = null;
                }
            }
        }

        /// <summary>"DamageSim3D test hit (dev)": resolves the made-up hits on the biggest ship and shows them.</summary>
        void RunTestHit()
        {
            var game = GameLifecycle.Instance?.Game;
            var ship = game == null ? null : DamageSim3DTestHit.PickShip(game);
            _testHitProblem = ship == null ? "No ship with components in this game." : null;
            if (game != null && ship != null)
                _testHit = DamageSim3DTestHit.Run(game, ship, TestHitSequence, out _testHitProblem);
            if (_testHit != null && _testHitProblem == null)
            {
                Select(_testHit);
                _missing = null;
            }
        }

        /// <summary>Opens <paramref name="r"/> on its own: its view and the X-ray camera start afresh.</summary>
        void Select(DamageReplayRecord r)
        {
            _selectedSequence = r.Sequence;
            _selectedGroup = -1;
            _shownGroup = null;
            _xraySession = null;
            ResetView(r);
            // Keyframes start at the first; frames at "after".
            _step = r.Replay?.Keyframes.Count > 0 ? 0 : StepCount(r);
            _playStep = 0;
            _playing = false;
        }

        /// <summary>
        /// The opening view for <paramref name="r"/> (Follow for keyframe replays, else the whole ship), dropping what was worked
        /// out for the last record, and the camera's memory of the last replay's hits.
        /// </summary>
        void ResetView(DamageReplayRecord? r)
        {
            UseViewOf(r);
            _viewSession = r == null ? null : SessionOf(r);
            _viewMode = ReplayView.DefaultMode(r?.Replay?.Keyframes.Count ?? 0);
            _view = _shownView = ReplayView.Whole;
            _planDirector.Reset();
        }

        /// <summary>
        /// Works out <paramref name="r"/>'s hit area and follow track afresh when they are next asked for, keeping the view: the next
        /// segment of a combined replay keeps the player's camera.
        /// </summary>
        void UseViewOf(DamageReplayRecord? r)
        {
            _viewRecord = r;
            _focusArea = null;
            _focusAreaKnown = false;
            _followTrack = null;
        }

        /// <summary>Steps after "before": one per engine frame, or a single "after" when the engine recorded none.</summary>
        static int StepCount(DamageReplayRecord r) => r.Replay?.Frames.Count is > 0 and var n ? n : 1;

        /// <summary>
        /// Real seconds one step of <paramref name="r"/>'s frames stays on screen while playing, on screen and in a video: each of
        /// its hits plays in the chosen seconds per hit (<see cref="ReplayPlayback.StepSecondsFor"/>).
        /// </summary>
        double StepS(DamageReplayRecord r) => ReplayPlayback.StepSecondsFor(StepCount(r), r.Parts?.Count ?? 1, HitSeconds);

        /// <summary>
        /// <paramref name="r"/> plays its keyframe grid (a SandSim replay): keyframes and no 3D model. A 3D engine's record with a
        /// SandSim section beside it (a colony site) plays its frames; its Plan tab shows the section at its own keyframe.
        /// </summary>
        static bool PlaysKeyframes(DamageReplayRecord r) => r.Replay is { Keyframes.Count: > 0, Model: null };

        void DisplayRecord(DamageReplayRecord r)
        {
            UseGridOf(r);
            if (!ReferenceEquals(r, _viewRecord))
            {
                if (_viewSession != null && ReferenceEquals(_viewSession, SessionOf(r)))
                    UseViewOf(r);
                else
                    ResetView(r);
            }
            ImGui.Text($"{r.TargetName} (entity {r.TargetId}, faction {r.TargetFactionId})  at {r.GameTime:yyyy-MM-dd HH:mm:ss}");
            if (!string.IsNullOrEmpty(r.Summary))
                ImGui.TextWrapped(r.Summary);
            ImGui.Text($"Engine: {r.EngineId}   Status: {r.Status}   Scene: {r.Scene.SceneHash}");
            if (!string.IsNullOrEmpty(r.Message))
                ImGui.TextWrapped(r.Message);
            if (r.Replay == null && r.Cinematic?.Section == null)
                ImGui.TextDisabled("The engine recorded no replay frames: showing before and after only.");

            _cinematicTabShown = false;
            if (r.Cinematic != null && r.Replay?.Model == null)
            {
                // A planetary impact with no 3D site (the doom asteroid): its cinematic, and the cut through its crater (or the engine's own
                // replay) under a tab of its own.
                _xrayTabShown = false;
                if (!ImGui.BeginTabBar("CinematicTabs"))
                    return;
                if (TabItem.Begin("Impact", TabFlags("Impact")))
                {
                    _cinematicTabShown = true;
                    DisplayCinematic(r, r.Cinematic);
                    ImGui.EndTabItem();
                }
                if (TabItem.Begin("Section", TabFlags("Section")))
                {
                    // The cut through the crater (DamageSim3D's cross-section), else the engine's own record.
                    if (r.Cinematic.Section != null)
                        DisplayCraterSection(r.Cinematic.Section);
                    else
                        DisplayRecordBody(r);
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
                _autotestTab = null;
                return;
            }
            DisplayRecordBody(r);
        }

        /// <summary>The record's replay: the keyframe grid, the plan, or a 3D engine's tabs (with the Impact tab first when it has a cinematic).</summary>
        void DisplayRecordBody(DamageReplayRecord r)
        {
            if (_keyframes.Count > 0 && r.Replay?.Model == null)
            {
                DisplayKeyframeControls(r);
                var kfHealth = HealthAtKeyframe(r, _playStep, _keyframes.Count);
                DisplayViewControls(true);
                float kfCanvasHeight = Math.Max(200, ImGui.GetContentRegionAvail().Y * 0.6f);
                DrawCanvas(r, kfHealth, _step, _playStep, DamageReplayGridRaster.TimeAt(_keyframes, _playStep), _keyframes[_step],
                    new Vector2(ImGui.GetContentRegionAvail().X, kfCanvasHeight));
                DisplaySlotTable(r, kfHealth);
                return;
            }

            int steps = StepCount(r);
            _step = Math.Clamp(_step, 0, steps);
            if (ImGui.Button(_playing ? "Pause" : "Play"))
            {
                _playing = !_playing;
                if (_playing && _step >= steps)
                    _step = 0;
                _playClock = 0;
            }
            if (_playing)
            {
                _playClock += ImGui.GetIO().DeltaTime;
                if (_playClock >= StepS(r))
                {
                    _playClock = 0;
                    if (_step < steps)
                        _step++;
                    else
                        _playing = false;
                }
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(100, ImGui.GetContentRegionAvail().X - 160));
            string stepText = _step == 0 ? "before" : steps == 1 && r.Replay?.Frames.Count is not > 0 ? "after" : $"hit {_step} / {steps}";
            if (DotSlider.SliderInt("##replayStep", ref _step, 0, steps, stepText))
                _playing = false;
            ImGui.SameLine();
            ImGui.Checkbox("Changed only", ref _changedOnly);

            var health = HealthAt(r, _step);
            var replay = r.Replay;
            if (replay == null || replay.Model == null && replay.Shots == null && replay.Modules == null)
            {
                DisplayPlan(r, health);
                return;
            }

            // A 3D engine's replay (contract 1.5.0): the plan, its X-ray and its tables, sharing the playhead above.
            double timeS = PlayheadTime(r, steps);
            if (!ImGui.BeginTabBar("ReplayTabs"))
                return;
            _xrayTabShown = false;
            if (r.Cinematic != null && TabItem.Begin("Impact", TabFlags("Impact")))
            {
                _cinematicTabShown = true;
                DisplayCinematic(r, r.Cinematic);
                ImGui.EndTabItem();
            }
            if (r.Cinematic?.Section != null && TabItem.Begin("Cross-section", TabFlags("Cross-section")))
            {
                DisplayCraterSection(r.Cinematic.Section);
                ImGui.EndTabItem();
            }
            if (TabItem.Begin("Plan", TabFlags("Plan")))
            {
                if (_keyframes.Count > 0)
                    DisplayKeyframeTab(r);
                else
                    DisplayPlan(r, health, timeS);
                ImGui.EndTabItem();
            }
            if (replay.Model != null && TabItem.Begin("3D X-ray", TabFlags("3D X-ray")))
            {
                _xrayTabShown = true;
                long stage = System.Diagnostics.Stopwatch.GetTimestamp();
                DisplayXRay(r, replay, timeS);
                FrameStages.Add("replay.xray-view", stage);
                stage = System.Diagnostics.Stopwatch.GetTimestamp();
                DisplayStatusTable(r, replay, timeS);
                FrameStages.Add("replay.status-table", stage);
                ImGui.EndTabItem();
            }
            if (replay.Shots != null && TabItem.Begin("Shots", TabFlags("Shots")))
            {
                DisplayShots(r, replay.Shots);
                ImGui.EndTabItem();
            }
            if (replay.Shots != null && TabItem.Begin("Events", TabFlags("Events")))
            {
                DisplayEvents(r, replay);
                ImGui.EndTabItem();
            }
            if (replay.Modules != null && TabItem.Begin("Modules", TabFlags("Modules")))
            {
                DisplayModules(r, replay, timeS);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
            _autotestTab = null;
        }

        /// <summary>The top-down plan and, under it, the module table when the engine sent module status, else the slot table.</summary>
        void DisplayPlan(DamageReplayRecord r, Dictionary<string, float> health, double timeS = double.NaN)
        {
            DisplayViewControls(false);
            float canvasHeight = Math.Max(200, ImGui.GetContentRegionAvail().Y * 0.6f);
            // Bodies' tracks are drawn up to the shown frame's time: none before, all of them after.
            var shownFrames = r.Replay?.Frames;
            double frameTimeS = _step == 0 ? double.NegativeInfinity
                : shownFrames is { Count: > 0 } ? shownFrames[Math.Min(_step, shownFrames.Count) - 1].TimeS : double.PositiveInfinity;
            DrawCanvas(r, health, _step, _step, frameTimeS, null, new Vector2(ImGui.GetContentRegionAvail().X, canvasHeight));
            if (r.Replay?.Modules != null)
                DisplayStatusTable(r, r.Replay, timeS);
            else
                DisplaySlotTable(r, health);
        }

        /// <summary>
        /// Play/Pause, step buttons, how long the replay plays, the grid view and gas colour, the scrubber, the overlay toggle and
        /// the engine's moments. Playing moves the playhead at an even sim-time rate, so the whole replay takes the chosen real
        /// seconds; the step buttons and moments jump to a keyframe or moment.
        /// </summary>
        void DisplayKeyframeControls(DamageReplayRecord r)
        {
            int last = _keyframes.Count - 1;
            double spanS = _keyframes[last].TimeS - _keyframes[0].TimeS;
            _playStep = Math.Clamp(double.IsFinite(_playStep) ? _playStep : 0, 0, last);
            if (ImGui.ArrowButton("##kfBack", ImGuiDir.Left))
            {
                _playStep = Math.Max(0, Math.Ceiling(_playStep) - 1);
                _playing = false;
            }
            ImGui.SameLine();
            if (ImGui.Button(_playing ? "Pause" : "Play"))
            {
                _playing = !_playing;
                if (_playing && _playStep >= last)
                    _playStep = 0;
            }
            ImGui.SameLine();
            if (ImGui.ArrowButton("##kfForward", ImGuiDir.Right))
            {
                _playStep = Math.Min(last, Math.Floor(_playStep) + 1);
                _playing = false;
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(140);
            double playSeconds = _playSeconds;
            if (DotSlider.SliderDoubleLog("##kfPlaySeconds", ref playSeconds, 1, 60, 0, "plays in %.1f s"))
                _playSeconds = (float)playSeconds;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(spanS > 0
                    ? FormattableString.Invariant($"Real seconds the whole replay takes: {spanS * 1e3:0.###} ms of sim at x{spanS / Math.Max(_playSeconds, 1):0.######} speed.")
                    : "Real seconds the whole replay takes.");
            ImGui.SameLine();
            ImGui.Checkbox("Show components", ref _showComponents);
            DisplayGridStyleControls();

            if (_playing)
            {
                double dt = ImGui.GetIO().DeltaTime;
                double seconds = Math.Max(_playSeconds, 0.1);
                _playStep = spanS > 0
                    ? DamageReplayGridRaster.StepAt(_keyframes, DamageReplayGridRaster.TimeAt(_keyframes, _playStep) + dt * spanS / seconds)
                    : _playStep + dt * last / seconds;
                if (_playStep >= last)
                {
                    _playStep = last;
                    _playing = false;
                }
            }

            _step = Math.Clamp((int)Math.Floor(_playStep), 0, last);
            double timeS = DamageReplayGridRaster.TimeAt(_keyframes, _playStep);
            float scrub = (float)_playStep;
            ImGui.SetNextItemWidth(Math.Max(100, ImGui.GetContentRegionAvail().X - 160));
            if (DotSlider.SliderFloat("##kfStep", ref scrub, 0, last, FormattableString.Invariant($"t = {timeS * 1e3:0.000} ms   keyframe {_step + 1} / {_keyframes.Count}")))
            {
                _playStep = Math.Clamp(scrub, 0, last);
                _step = Math.Clamp((int)Math.Floor(_playStep), 0, last);
                _playing = false;
            }
            ImGui.SameLine();
            ImGui.Checkbox("Changed only", ref _changedOnly);

            var moments = r.Replay?.Moments;
            if (moments is { Count: > 0 })
            {
                ImGui.TextDisabled("Moments:");
                float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                for (int i = 0; i < moments.Count; i++)
                {
                    var m = moments[i];
                    string label = $"{m.TimeS * 1e3:0.###} ms {m.Label}##moment{i}";
                    float width = ImGui.CalcTextSize(label, true).X + ImGui.GetStyle().FramePadding.X * 2;
                    ImGui.SameLine();
                    if (ImGui.GetCursorScreenPos().X + width > right)
                        ImGui.NewLine();
                    bool reached = m.TimeS <= timeS;
                    if (!reached)
                        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);
                    if (ImGui.SmallButton(label))
                    {
                        _playStep = DamageReplayGridRaster.StepAt(_keyframes, m.TimeS);
                        _step = Math.Clamp((int)Math.Floor(_playStep), 0, last);
                        _playing = false;
                    }
                    if (!reached)
                        ImGui.PopStyleVar();
                    if (m.SlotId != null && ImGui.IsItemHovered())
                        ImGui.SetTooltip($"slot {m.SlotId}");
                }
            }
        }

        /// <summary>The grid view (Game or material kinds) and, in the Game view, how gas is coloured. A change redraws the grid.</summary>
        void DisplayGridStyleControls()
        {
            ImGui.SameLine();
            int view = (int)_gridView;
            ImGui.SetNextItemWidth(130);
            if (ImGui.Combo("##gridView", ref view, GridViewNames, GridViewNames.Length))
                SetGridStyle((DamageReplayGridRaster.GridView)view, _gasMode);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Game: the grid workbench's Game view (solids in material colour, liquids lighter, gas shaded).\nMaterial kinds: armour, machinery, fuel and so on, damaged cells fainter.");
            if (_gridView != DamageReplayGridRaster.GridView.Game)
                return;
            ImGui.SameLine();
            bool gasData = DamageReplayGridRaster.HasGasData(_keyframes);
            int gas = (int)_gasMode;
            ImGui.SetNextItemWidth(130);
            if (ImGui.Combo("##gasColour", ref gas, GasModeNames, GasModeNames.Length))
                SetGridStyle(_gridView, (DamageReplayGridRaster.GasColourMode)gas);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(gasData
                    ? "Gas colour. Material alpha: the gas's own hue, more opaque where there is more gas. Brightness: brighter where there is more. Heat: the pressure ramp."
                    : "Gas colour. This engine sent no gas or phase data with its keyframes, so there is no gas to colour yet.");
        }

        void SetGridStyle(DamageReplayGridRaster.GridView view, DamageReplayGridRaster.GasColourMode gas)
        {
            if (view == _gridView && gas == _gasMode)
                return;
            _gridView = view;
            _gasMode = gas;
            DropGridTextures();
        }

        /// <summary>
        /// Health by slot at fractional keyframe <paramref name="step"/> of <paramref name="count"/>: keyframes carry no slot
        /// health, so it runs linearly from "before" at the first keyframe to "after" at the last.
        /// </summary>
        static Dictionary<string, float> HealthAtKeyframe(DamageReplayRecord r, double step, int count)
        {
            float u = count > 1 ? Math.Clamp((float)(step / (count - 1)), 0f, 1f) : 1f;
            return r.Slots.ToDictionary(s => s.SlotId, s => s.HealthBefore + (s.HealthAfter - s.HealthBefore) * u);
        }

        /// <summary>Caches <paramref name="r"/>'s keyframes in time order, dropping the last record's pixels and texture.</summary>
        void UseGridOf(DamageReplayRecord r)
        {
            if (ReferenceEquals(r, _gridRecord))
                return;
            DropGrid();
            _gridRecord = r;
            _keyframes = DamageReplayGridRaster.Ordered(r.Replay?.Keyframes);
        }

        void DropGrid()
        {
            DropGridTextures();
            _gridRecord = null;
            _keyframes = Array.Empty<ReplayKeyframe>();
        }

        void DropGridTextures()
        {
            foreach (var texture in _gridTextures.Values)
                if (texture != IntPtr.Zero)
                    Textures.DeleteTexture(texture);
            _gridTextures.Clear();
            _gridError = null;
        }

        /// <summary>
        /// The texture showing keyframe <paramref name="step"/>, made the first time it is asked for on the window's own renderer
        /// (<c>ViewPort.Renderer</c>, the one ImGui draws with; not <c>SDLRendererPtr</c>, which is always zero). Zero when SDL
        /// could not make it; <see cref="_gridError"/> then says why and the canvas shows it.
        /// </summary>
        IntPtr GridTexture(DamageReplayRecord r, int step)
        {
            if (_gridTextures.TryGetValue(step, out var texture))
                return texture;
            var keyframe = _keyframes[step];
            var pixels = DamageReplayGridRaster.Rasterize(keyframe, r.Scene.Materials, _gridView, _gasMode);
            texture = pixels.Length == 0 ? IntPtr.Zero : CreateGridTexture(_uiState.ViewPort.Renderer, pixels, keyframe.Columns, keyframe.Rows);
            if (texture == IntPtr.Zero && pixels.Length > 0)
                _gridError = $"Could not make the grid texture for keyframe {step + 1}: {SDL.GetError()}";
            _gridTextures[step] = texture;
            return texture;
        }

        /// <summary>
        /// A keyframe grid's texture on <paramref name="renderer"/>: <paramref name="pixels"/> as packed RGBA8888
        /// (<see cref="DamageReplayGridRaster.Pack"/>), alpha blended, sampled nearest so each cell stays a sharp square. Made
        /// once and never updated, so the texture format SDL picks for it cannot disagree with the bytes. Zero on failure.
        /// </summary>
        internal static IntPtr CreateGridTexture(IntPtr renderer, uint[] pixels, int columns, int rows)
        {
            if (renderer == IntPtr.Zero || columns <= 0 || rows <= 0 || pixels.Length < columns * rows)
                return IntPtr.Zero;
            var texture = IntPtr.Zero;
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                Textures.CreateTexture(renderer, ref texture, columns, rows, 32, columns * 4, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
            if (texture != IntPtr.Zero)
            {
                SDL.SetTextureBlendMode(texture, SDL.BlendMode.Blend);
                SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Nearest);
            }
            return texture;
        }

        /// <summary>Health by slot after <paramref name="step"/> steps: the "before" values with the first frames laid over.</summary>
        static Dictionary<string, float> HealthAt(DamageReplayRecord r, int step)
        {
            var health = r.Slots.ToDictionary(s => s.SlotId, s => s.HealthBefore);
            if (step <= 0)
                return health;
            var frames = r.Replay?.Frames;
            if (frames == null || frames.Count == 0)
                return r.Slots.ToDictionary(s => s.SlotId, s => s.HealthAfter);
            foreach (var frame in frames.Take(step))
                foreach (var (slot, h) in frame.HealthBySlot)
                    health[slot] = h;
            return health;
        }

        /// <summary>
        /// The view buttons and sliders: whole ship, impact (the hit area), follow (keyframe replays: dives onto the hit and tracks
        /// where the grid changes), the zoom slider, crisp cells and the follow closeness. Wheel and drag on the canvas set the
        /// view by hand (<see cref="ReplayViewMode.Manual"/>).
        /// </summary>
        void DisplayViewControls(bool grid)
        {
            bool ModeButton(string label, ReplayViewMode mode, string tip, bool enabled = true)
            {
                bool active = _viewMode == mode;
                if (active)
                    ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
                if (!enabled)
                    ImGui.BeginDisabled();
                bool clicked = ImGui.Button(label);
                if (!enabled)
                    ImGui.EndDisabled();
                if (active)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(tip);
                return clicked && enabled;
            }

            ImGui.TextDisabled("View:");
            ImGui.SameLine();
            if (ModeButton("Whole ship", ReplayViewMode.Whole, "The whole ship, centred. Double-click the canvas does the same."))
            {
                _viewMode = ReplayViewMode.Whole;
                _planDirector.Adopt();
            }
            ImGui.SameLine();
            if (ModeButton("Impact", ReplayViewMode.Impact, "Frames the hit area: where the hits enter, the engine's rays and the cells that were damaged."))
            {
                _viewMode = ReplayViewMode.Impact;
                _planDirector.Adopt();
            }
            ImGui.SameLine();
            if (ModeButton("Follow", ReplayViewMode.Follow,
                    "Starts on the whole ship, dives onto the hit, follows where the grid changes while it plays, and eases back out.\nKeyframe (grid) replays only.", grid && _keyframes.Count > 1))
            {
                _viewMode = ReplayViewMode.Follow;
                _planDirector.Adopt();
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            double zoom = _shownView.Zoom;
            if (DotSlider.SliderDoubleLog("##viewZoom", ref zoom, ReplayView.MinZoom, ReplayView.MaxZoom, 0, "zoom %.2fx"))
            {
                _view = _shownView.ZoomCentred(zoom);
                _viewMode = ReplayViewMode.Manual;
                _planDirector.UserMoved();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Mouse wheel zooms towards the cursor; drag (left, middle or right button) pans; double-click shows the whole ship.");
            if (grid)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Crisp cells", ref _crisp);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Zoom lands on a whole number of screen pixels per grid cell, so cells stay evenly sized squares.");
            }
            if (_viewMode == ReplayViewMode.Follow)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(130);
                DotSlider.SliderFloat("##followCloseness", ref _closeness, (float)ReplayView.MinCloseness, (float)ReplayView.MaxCloseness, "closer x%.1f", ImGuiSliderFlags.Logarithmic);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("How many times closer the follow close-up is than the whole ship.");
            }
        }

        /// <summary>
        /// The view for this frame in the current mode (the stored manual view for <see cref="ReplayViewMode.Manual"/>). The follow
        /// camera moves with the fractional <paramref name="playStep"/> and the share of sim time played, so it glides.
        /// </summary>
        ReplayView ViewFor(DamageReplayRecord r, ReplayCanvas canvas, ReplayKeyframe? keyframe, double playStep)
        {
            double cell = keyframe != null && _crisp ? ReplayView.CellSize(keyframe) : 0;
            double? cellM = cell > 0 ? cell : null;
            switch (_viewMode)
            {
                case ReplayViewMode.Impact:
                    return FocusArea(r, canvas) is { } area ? ReplayView.Frame(canvas, area, ReplayView.FrameMargin, cellM) : ReplayView.Whole;
                case ReplayViewMode.Follow when keyframe != null && _keyframes.Count > 1:
                {
                    _followTrack ??= ReplayView.FollowTrack(_keyframes, FocusArea(r, canvas)?.Center ?? Vec2d.Zero);
                    double t0 = _keyframes[0].TimeS, spanS = _keyframes[^1].TimeS - t0;
                    double progress = spanS > 0
                        ? (DamageReplayGridRaster.TimeAt(_keyframes, playStep) - t0) / spanS
                        : playStep / (_keyframes.Count - 1);
                    return ReplayView.Follow(_followTrack, playStep, progress, _closeness);
                }
                case ReplayViewMode.Manual:
                    return _view.Sanitized();
                default:
                    return ReplayView.Whole;
            }
        }

        /// <summary>The hit area, worked out once per record: hull entry points, ray ends and the damaged cells.</summary>
        Rect2d? FocusArea(DamageReplayRecord r, ReplayCanvas canvas)
        {
            if (_focusAreaKnown)
                return _focusArea;
            var points = new List<Vec2d>();
            foreach (var hit in r.Impacts)
                points.Add(HullPoint(hit, canvas.ShipW, canvas.ShipH, r.Scene.ArmorOutlineM).Point);
            var near = Rect2d.FromCenter(Vec2d.Zero, canvas.ShipW * 1.5, canvas.ShipH * 1.5);
            foreach (var ray in (r.Replay?.Frames ?? Array.Empty<ReplayFrame>()).SelectMany(f => f.Rays ?? Array.Empty<ReplayRay>()))
            {
                points.Add(new Vec2d(ray.EndM.X, ray.EndM.Y));
                if (near.Contains(new Vec2d(ray.OriginM.X, ray.OriginM.Y)))
                    points.Add(new Vec2d(ray.OriginM.X, ray.OriginM.Y));
            }
            _focusArea = ReplayView.FocusArea(canvas, points, ReplayView.DamagedCells(_keyframes));
            _focusAreaKnown = true;
            return _focusArea;
        }

        /// <summary>
        /// The top-down view. With a <paramref name="keyframe"/> its cell grid is drawn first, blended towards the next keyframe as
        /// <paramref name="playStep"/> moves between them, and the components, arrows and rays only when "Show components" is on,
        /// their fills faint so the grid shows through. The engine's tracks (the projectile) are drawn up to
        /// <paramref name="timeS"/> with a short fading trail.
        /// </summary>
        void DrawCanvas(DamageReplayRecord r, Dictionary<string, float> health, int step, double playStep, double timeS, ReplayKeyframe? keyframe, Vector2 size)
        {
            var origin = ImGui.GetCursorScreenPos();
            _lastCanvasSize = size;
            var canvas = CanvasOf(r, size);
            ImGui.InvisibleButton("##replayCanvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();

            // View: the camera mode's move between hits, the view mode's view, then the wheel (zoom at the cursor), a drag (pan) and
            // a double-click (whole ship) on it.
            DirectPlan(_planDirector, r, canvas, ImGui.GetIO().DeltaTime, FirstHitShown(), TransitionS);
            var view = ViewFor(r, canvas, keyframe, playStep);
            double cellSize = keyframe != null && _crisp ? ReplayView.CellSize(keyframe) : 0;
            var content = ReplayView.ContentBounds(canvas, keyframe?.BoundsM, FocusArea(r, canvas));
            var io = ImGui.GetIO();
            var rel = io.MousePos - origin;
            if (hovered && io.MouseWheel != 0)
            {
                ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
                view = view.ZoomAt(canvas, rel.X, rel.Y, io.MouseWheel, cellSize > 0 ? cellSize : null).Clamp(content);
                _view = view;
                _viewMode = ReplayViewMode.Manual;
                _planDirector.UserMoved();
            }
            if (ImGui.IsItemActive() && (io.MouseDelta.X != 0 || io.MouseDelta.Y != 0))
            {
                view = view.PanBy(canvas, io.MouseDelta.X, io.MouseDelta.Y).Clamp(content);
                _view = view;
                _viewMode = ReplayViewMode.Manual;
                _planDirector.UserMoved();
            }
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                view = ReplayView.Whole;
                _viewMode = ReplayViewMode.Whole;
                _planDirector.Adopt();
            }
            _shownView = view;
            string? hoverText = PaintCanvas(ImGui.GetWindowDrawList(), origin, size, r, health, step, playStep, timeS, keyframe, view, hovered ? io.MousePos : null);
            if (hoverText != null)
                ImGui.SetTooltip(hoverText);
        }

        /// <summary>The canvas of <paramref name="r"/>: upright for a colony's side cut (it has ground), else the ship plan's half turn.</summary>
        static ReplayCanvas CanvasOf(DamageReplayRecord r, Vector2 size) =>
            new(size.X, size.Y, Math.Max(r.Scene.WidthM, 1e-3), Math.Max(r.Scene.HeightM, 1e-3),
                r.Scene.Zones.Any(z => z.SlotId is ColonySceneBuilder.RegolithSlot or ColonySceneBuilder.RockSlot));

        /// <summary>
        /// Draws the top-down view of <see cref="DrawCanvas"/> into <paramref name="draw"/> at <paramref name="origin"/> in
        /// <paramref name="view"/>, on screen or into a video frame. Returns the tooltip for a component under <paramref name="mouse"/>.
        /// </summary>
        string? PaintCanvas(ImDrawListPtr draw, Vector2 origin, Vector2 size, DamageReplayRecord r, Dictionary<string, float> health, int step,
            double playStep, double timeS, ReplayKeyframe? keyframe, ReplayView view, Vector2? mouse)
        {
            var canvas = CanvasOf(r, size);
            double shipW = canvas.ShipW, shipH = canvas.ShipH;
            float scale = (float)view.Scale(canvas);
            draw.AddRectFilled(origin, origin + size, Colour(0.08f, 0.09f, 0.11f, 1));
            draw.PushClipRect(origin, origin + size, true);

            // At zoom 1 the ship takes the middle 70% of the canvas; the arrows come in from the margin.
            // Half a turn, like the Ship Designer's PlanTransform: +X (the nose) goes left and +Y (port) goes down the screen.
            // A colony's side cut stands upright: +X (east) right, +Y up.
            Vector2 toScreen(double x, double y)
            {
                var (px, py) = view.ToScreen(canvas, x, y);
                return origin + new Vector2((float)px, (float)py);
            }
            static (Vector2 Min, Vector2 Max) box(Vector2 a, Vector2 b) => (Vector2.Min(a, b), Vector2.Max(a, b));

            if (keyframe != null)
            {
                // Keep about 64 MB of grid textures; the keyframes shown this frame are always kept.
                if ((long)_gridTextures.Count * keyframe.Columns * keyframe.Rows > 16_000_000)
                {
                    foreach (int old in _gridTextures.Keys.Where(k => k != step && k != step + 1).ToList())
                    {
                        if (_gridTextures[old] != IntPtr.Zero)
                            Textures.DeleteTexture(_gridTextures[old]);
                        _gridTextures.Remove(old);
                    }
                }
                // Pixel row 0 is the BoundsM.Y (starboard) row and the top of the texture, column 0 the aft (BoundsM.X) column.
                // With the half turn, starboard is up and the nose (MaxX) is on the left, so the screen's top-left corner is
                // (MaxX, Y): texture u = 1, v = 0; the bottom-right is (X, MaxY): u = 0, v = 1. Upright it is the other way round.
                void drawGrid(int at, float alpha)
                {
                    var texture = GridTexture(r, at);
                    if (texture == IntPtr.Zero)
                        return;
                    var g = view.GridScreenRect(canvas, _keyframes[at].BoundsM);
                    draw.AddImage(texture.ToTextureRef(), origin + new Vector2((float)g.X0, (float)g.Y0), origin + new Vector2((float)g.X1, (float)g.Y1),
                        canvas.Upright ? new Vector2(0, 1) : new Vector2(1, 0), canvas.Upright ? new Vector2(1, 0) : new Vector2(0, 1), Colour(1, 1, 1, alpha));
                }
                drawGrid(step, 1);
                float blend = (float)Math.Clamp(playStep - step, 0, 1);
                if (blend > 0.001f && step + 1 < _keyframes.Count)
                    drawGrid(step + 1, blend);
                if (_gridError != null)
                    draw.AddText(origin + new Vector2(6, 40), Colour(1f, 0.4f, 0.4f, 1), _gridError);
            }

            // The engine's tracks: where each body is at this time, with a trail fading behind it.
            double trailS = keyframe == null ? double.PositiveInfinity
                : _keyframes.Count > 1 ? TrailRealS * (_keyframes[^1].TimeS - _keyframes[0].TimeS) / Math.Max(_playSeconds, 0.1) : 0;
            foreach (var track in r.Replay?.Tracks ?? Array.Empty<ReplayTrack>())
            {
                var trail = DamageReplayGridRaster.TrackTrail(track, timeS - trailS, timeS);
                if (trail.Count == 0)
                    continue;
                bool projectile = track.Kind.Contains("projectile", StringComparison.OrdinalIgnoreCase);
                var (cr, cg, cb) = projectile ? (1f, 0.95f, 0.55f) : (1f, 0.6f, 0.3f);
                for (int i = 1; i < trail.Count; i++)
                {
                    float a = 0.15f + 0.85f * i / (trail.Count - 1);
                    draw.AddLine(toScreen(trail[i - 1].X, trail[i - 1].Y), toScreen(trail[i].X, trail[i].Y), Colour(cr, cg, cb, a), 1 + 2.5f * a);
                }
                var head = toScreen(trail[^1].X, trail[^1].Y);
                draw.AddCircleFilled(head, 7, Colour(cr, cg, cb, 0.25f));
                draw.AddCircleFilled(head, 3.5f, Colour(1, 1, 1, 1));
            }

            bool overlay = keyframe == null || _showComponents;
            float fillAlpha = keyframe == null ? 1f : 0.3f;

            // Hull outline.
            var outline = overlay ? r.Scene.ArmorOutlineM : Array.Empty<Vec2d>();
            for (int i = 0; i < outline.Count; i++)
            {
                var a = outline[i];
                var b = outline[(i + 1) % outline.Count];
                draw.AddLine(toScreen(a.X, a.Y), toScreen(b.X, b.Y), Colour(0.6f, 0.7f, 0.85f, 1), 2f);
            }

            string? hoverText = null;
            foreach (var zone in overlay ? r.Scene.Zones : Array.Empty<DamageReplayZone>())
            {
                var b = zone.BoundsM;
                var (p0, p1) = box(toScreen(b.X, b.MaxY), toScreen(b.MaxX, b.Y));
                uint fill, edge;
                if (zone.Contents == BlockContents.Armor)
                {
                    fill = Colour(0.45f, 0.5f, 0.6f, 0.8f * fillAlpha);
                    edge = Colour(0.7f, 0.75f, 0.85f, 1);
                }
                else
                {
                    float h = health.TryGetValue(zone.SlotId, out var v) ? v : 1f;
                    fill = HealthColour(h, (zone.Contents is BlockContents.Fuel or BlockContents.Cargo ? 0.35f : 0.6f) * fillAlpha);
                    edge = h <= 0 ? Colour(1, 0.2f, 0.2f, 1) : Colour(0.9f, 0.9f, 0.9f, 0.5f);
                }
                if (zone.Shape is BlockShape.Circle or BlockShape.CircleShell && zone.RadiusM > 0)
                {
                    var c = toScreen(b.Center.X, b.Center.Y);
                    draw.AddCircleFilled(c, (float)zone.RadiusM * scale, fill);
                    draw.AddCircle(c, (float)zone.RadiusM * scale, edge);
                }
                else
                {
                    draw.AddRectFilled(p0, p1, fill);
                    draw.AddRect(p0, p1, edge);
                }
                if (mouse is { } m && m.X >= p0.X && m.X <= p1.X && m.Y >= p0.Y && m.Y <= p1.Y)
                {
                    var slot = r.Slots.FirstOrDefault(s => s.SlotId == zone.SlotId);
                    hoverText = slot == null ? $"{zone.SlotId} ({zone.Contents})"
                        : $"{slot.Name}\n{zone.SlotId} ({zone.Contents})\nhealth {health.GetValueOrDefault(zone.SlotId, 1f):P0} (was {slot.HealthBefore:P0})";
                }
            }

            // Incoming hits: one arrow per hit up to this step (all of them when there are no frames).
            // Frame replays step through the frames; keyframe replays show every hit, and the rays up to the playhead's time.
            var frames = r.Replay?.Frames;
            bool framed = frames is { Count: > 0 } && keyframe == null;
            float arrowLen = (float)Math.Max(shipW, shipH) * 0.3f;
            for (int i = 0; i < (overlay ? r.Impacts.Count : 0); i++)
            {
                if (framed && i >= step)
                    break;
                var hit = r.Impacts[i];
                var (tip, dir) = HullPoint(hit, shipW, shipH, r.Scene.ArmorOutlineM);
                var tail = new Vec2d(tip.X - dir.X * arrowLen, tip.Y - dir.Y * arrowLen);
                bool current = !framed || i == step - 1;
                uint col = hit.Kind switch
                {
                    "Beam" => Colour(0.3f, 0.8f, 1f, current ? 1 : 0.35f),
                    "Blast" => Colour(1f, 0.5f, 0.1f, current ? 1 : 0.35f),
                    _ => Colour(1f, 1f, 0.3f, current ? 1 : 0.35f),
                };
                Arrow(draw, toScreen(tail.X, tail.Y), toScreen(tip.X, tip.Y), col);
            }

            // Engine rays: this step's bright, earlier ones faint.
            if (frames is { Count: > 0 } && overlay)
            {
                int shown = framed ? Math.Min(step, frames.Count) : frames.Count(f => f.TimeS <= timeS);
                double maxJ = frames.SelectMany(f => f.Rays ?? Array.Empty<ReplayRay>()).Select(x => x.EnergyJ).DefaultIfEmpty(1).Max();
                for (int i = 0; i < shown; i++)
                {
                    bool current = i == shown - 1;
                    foreach (var ray in frames[i].Rays ?? Array.Empty<ReplayRay>())
                    {
                        float weight = 1.5f + 3f * (float)(Math.Log10(1 + ray.EnergyJ) / Math.Log10(1 + Math.Max(maxJ, 1)));
                        draw.AddLine(toScreen(ray.OriginM.X, ray.OriginM.Y), toScreen(ray.EndM.X, ray.EndM.Y),
                            Colour(1f, 0.3f, 0.9f, current ? 0.95f : 0.25f), weight);
                    }
                }
            }

            // Scale bar and zoom, bottom left.
            double barM = ReplayView.ScaleBarMetres(scale, 140);
            if (barM > 0)
            {
                var a = origin + new Vector2(8, size.Y - 26);
                var b = a + new Vector2((float)(barM * scale), 0);
                uint barColour = Colour(0.85f, 0.85f, 0.85f, 1);
                draw.AddLine(a, b, barColour, 2f);
                draw.AddLine(a - new Vector2(0, 4), a + new Vector2(0, 4), barColour, 2f);
                draw.AddLine(b - new Vector2(0, 4), b + new Vector2(0, 4), barColour, 2f);
                draw.AddText(a + new Vector2(0, 5), barColour, FormattableString.Invariant($"{barM:0.###} m   zoom {view.Zoom:0.##}x ({_viewMode})"));
            }

            draw.PopClipRect();
            string axes = canvas.Upright ? "east ->   up ^" : "<- nose   port v";
            string legend = keyframe == null
                ? $"{axes}   (arrows: hits, magenta: engine rays)"
                : $"{axes}   (grid: {keyframe.Columns} x {keyframe.Rows} cells of slice {keyframe.SliceId}; arrows: hits)";
            draw.AddText(origin + new Vector2(6, 4), Colour(0.8f, 0.8f, 0.8f, 1), legend);
            var moment = keyframe == null ? null : r.Replay?.Moments.LastOrDefault(m => m.TimeS <= timeS);
            if (moment != null)
                draw.AddText(origin + new Vector2(6, 22), Colour(1f, 0.85f, 0.4f, 1), moment.Label);
            return hoverText;
        }

        /// <summary>
        /// Where a hit's line meets the drawn hull, and its unit direction. The line is taken through the hit's entry point (a line
        /// that misses the ship's box is aimed at the centre) and its tip is where it first crosses the armour outline, the hull the
        /// plan draws; without an outline, or when the line misses it, where it meets the ship's box (the outline lies inside the
        /// box, so the arrows used to stop short of the hull drawn).
        /// </summary>
        internal static (Vec2d Point, Vec2d Dir) HullPoint(DamageReplayImpact hit, double w, double h, IReadOnlyList<Vec2d> outline)
        {
            var dir = new Vec2d(hit.Direction.X, hit.Direction.Y);
            dir = dir.Length > 0 ? dir * (1 / dir.Length) : new Vec2d(-1, 0);
            var o = new Vec2d(hit.EntryM.X, hit.EntryM.Y);
            if (!Enter(o, dir, w / 2, h / 2, out double t))
            {
                o = dir * -(w + h);
                Enter(o, dir, w / 2, h / 2, out t);
            }
            var box = o + dir * t;
            if (outline.Count < 3)
                return (box, dir);
            // From well outside the ship along the same line, the first crossing of the outline is where the line enters the hull.
            var start = box - dir * (w + h);
            double first = double.PositiveInfinity;
            for (int i = 0; i < outline.Count; i++)
            {
                var a = outline[i];
                var e = outline[(i + 1) % outline.Count] - a;
                double denom = dir.X * e.Y - dir.Y * e.X;
                if (Math.Abs(denom) < 1e-12)
                    continue;
                var ao = a - start;
                double s = (ao.X * e.Y - ao.Y * e.X) / denom;
                double v = (ao.X * dir.Y - ao.Y * dir.X) / denom;
                if (s >= 0 && v >= -1e-9 && v <= 1 + 1e-9)
                    first = Math.Min(first, s);
            }
            return (double.IsFinite(first) ? start + dir * first : box, dir);
        }

        /// <summary>Slab test against the box ±hx, ±hy; <paramref name="t"/> is the entry distance (0 inside).</summary>
        static bool Enter(Vec2d o, Vec2d d, double hx, double hy, out double t)
        {
            double tMin = 0, tMax = double.MaxValue;
            t = 0;
            foreach (var (p, v, half) in new[] { (o.X, d.X, hx), (o.Y, d.Y, hy) })
            {
                if (Math.Abs(v) < 1e-12)
                {
                    if (p < -half || p > half)
                        return false;
                    continue;
                }
                double t1 = (-half - p) / v, t2 = (half - p) / v;
                if (t1 > t2)
                    (t1, t2) = (t2, t1);
                tMin = Math.Max(tMin, t1);
                tMax = Math.Min(tMax, t2);
                if (tMin > tMax)
                    return false;
            }
            t = tMin;
            return true;
        }

        static void Arrow(ImDrawListPtr draw, Vector2 from, Vector2 to, uint colour)
        {
            draw.AddLine(from, to, colour, 2.5f);
            var d = to - from;
            if (d.Length() < 1)
                return;
            d = Vector2.Normalize(d);
            var n = new Vector2(-d.Y, d.X);
            draw.AddTriangleFilled(to, to - d * 12 + n * 6, to - d * 12 - n * 6, colour);
        }

        void DisplaySlotTable(DamageReplayRecord r, Dictionary<string, float> health)
        {
            // Names and slot ids share the spare width; the numbers keep a fixed width, so a long slot id is clipped in its own
            // cell instead of running into the next one.
            var flags = ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
                        | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (_changedOnly && !r.Slots.Any(slot => slot.Destroyed || slot.HealthAfter != slot.HealthBefore))
            {
                ImGui.TextDisabled("No component changed in this hit. Untick \"Changed only\" to list them all.");
                return;
            }
            var size = new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y));
            if (!ImGui.BeginTable("ReplaySlots", 6, flags, size))
                return;
            float number = ImGui.CalcTextSize("At step").X + ImGui.GetStyle().CellPadding.X * 2;
            float result = ImGui.CalcTextSize("destroyed").X + ImGui.GetStyle().CellPadding.X * 2;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Component", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("Before", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("At step", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("After", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("Result", ImGuiTableColumnFlags.WidthFixed, result);
            ImGui.TableHeadersRow();
            foreach (var slot in r.Slots)
            {
                bool changed = slot.Destroyed || slot.HealthAfter != slot.HealthBefore;
                if (_changedOnly && !changed)
                    continue;
                float now = health.GetValueOrDefault(slot.SlotId, slot.HealthBefore);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(slot.Name);
                ImGui.TableNextColumn();
                ImGui.Text(slot.SlotId);
                ImGui.TableNextColumn();
                ImGui.Text($"{slot.HealthBefore:P0}");
                ImGui.TableNextColumn();
                ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(HealthColour(now, 1)), $"{now:P0}");
                ImGui.TableNextColumn();
                ImGui.Text($"{slot.HealthAfter:P0}");
                ImGui.TableNextColumn();
                ImGui.Text(slot.Destroyed ? "destroyed" : changed ? $"-{slot.HealthBefore - slot.HealthAfter:P0}" : "");
            }
            ImGui.EndTable();
        }

        /// <summary>
        /// The replay time the shared playhead stands at: before the first frame at step 0, a frame's time at its step (moving on
        /// smoothly towards the next frame while playing), and the replay's end at the last step.
        /// </summary>
        double PlayheadTime(DamageReplayRecord r, int steps) => ReplayPlayback.FrameTimeS(r.Replay!, steps, _step, _playing, _playClock, StepS(r));

        /// <summary>The step that shows replay time <paramref name="timeS"/>: the last frame at or before it (at least the first).</summary>
        static int StepAt(DamageReplayRecord r, double timeS)
        {
            var frames = r.Replay?.Frames;
            if (frames is not { Count: > 0 })
                return 1;
            return Math.Max(1, frames.Count(f => f.TimeS <= timeS + 1e-12));
        }

        void JumpTo(DamageReplayRecord r, double timeS)
        {
            _step = StepAt(r, timeS);
            _playing = false;
            _playClock = 0;
        }

        /// <summary>
        /// The 3D X-ray of the engine's own model at the playhead: left drag orbits, right or middle drag pans, the wheel zooms,
        /// a double-click frames the ship again.
        /// </summary>
        void DisplayXRay(DamageReplayRecord r, DamageReplay replay, double timeS)
        {
            var model = replay.Model!;
            // A new replay frames the camera afresh; the next segment of a combined replay keeps it (the director rescales it for
            // another model).
            _xrayRecord = r;
            if (!ReferenceEquals(_xraySession, SessionOf(r)))
            {
                _xraySession = SessionOf(r);
                _xrayCamera.Frame(model);
                _xrayDirector.Reset();
                // A colony site's ground is the crater: drawn solid enough to read, from higher up.
                if (IsColonySite(model))
                {
                    _xrayOptions.HullAlpha = Math.Max(_xrayOptions.HullAlpha, 0.45f);
                    _xrayCamera.SetView(135f, 40f);
                }
            }
            int colour = (int)_xrayOptions.HullColour;
            ImGui.SetNextItemWidth(110);
            if (ImGui.Combo("Hull##xrayHull", ref colour, HullColourNames, HullColourNames.Length))
                _xrayOptions.HullColour = (XRayHullColour)colour;
            ImGui.SameLine();
            ImGui.Checkbox("Bulkheads", ref _xrayOptions.ShowBulkheads);
            ImGui.SameLine();
            ImGui.Checkbox("Callouts", ref _xrayOptions.ShowCallouts);
            ImGui.SameLine();
            ImGui.Checkbox("Wire", ref _xrayOptions.ShowHullWire);
            if (r.EngineThrottle > 0 && !IsColonySite(model))
            {
                ImGui.SameLine();
                ImGui.Checkbox("Plume", ref _xrayPlumes);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(FormattableString.Invariant($"The engines were firing at {r.EngineThrottle:P0} of full thrust when the ship was hit."));
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            DotSlider.SliderFloat("##xrayHullAlpha", ref _xrayOptions.HullAlpha, 0, 1, "hull %.2f");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            DotSlider.SliderFloat("##xrayModuleAlpha", ref _xrayOptions.ModuleAlpha, 0, 1, "modules %.2f");
            ImGui.SameLine();
            if (ImGui.SmallButton("Front"))
            {
                _xrayDirector.UserMoved();
                _xrayCamera.SetView(0f, 8f);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Side"))
            {
                _xrayDirector.UserMoved();
                _xrayCamera.SetView(90f, 5f);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Top"))
            {
                _xrayDirector.UserMoved();
                _xrayCamera.SetView(90f, 89.5f);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Reset"))
            {
                _xrayCamera.Frame(model);
                _xrayDirector.Adopt();
            }

            var size = new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(220, ImGui.GetContentRegionAvail().Y * 0.6f));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##xrayCanvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();
            var io = ImGui.GetIO();
            if (ImGui.IsItemActive() && io.MouseDelta != Vector2.Zero)
            {
                _xrayDirector.UserMoved();
                // Map-zoom item 1: right drag orbits, left (and middle) drag pans, as on the system map.
                if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                    _xrayCamera.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                    _xrayCamera.Pan(io.MouseDelta.X, io.MouseDelta.Y);
            }
            if (hovered && io.MouseWheel != 0)
            {
                ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
                _xrayDirector.UserMoved();
                _xrayCamera.Zoom(io.MouseWheel);
            }
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                _xrayCamera.Frame(model);
                _xrayDirector.Adopt();
            }
            DirectXRay(_xrayDirector, _xrayCamera, r, model, io.DeltaTime, FirstHitShown(), TransitionS);

            _lastCanvasSize = size;
            PaintXRay(ImGui.GetWindowDrawList(), origin, size, _xray, _xrayCamera, r, replay, timeS, raster: _xrayRaster);
        }

        /// <summary>
        /// The Impact tab: a planetary impact's cinematic (<see cref="ImpactCinematic"/>, docs/plans/colony-impact.md §4.1) with its own
        /// playhead: play and pause, a scrubber in playback seconds with the real time it shows, and the follow camera (on by default;
        /// a drag or the wheel turns it off, a double-click or the box turns it back on). It plays by itself when first shown.
        /// </summary>
        void DisplayCinematic(DamageReplayRecord r, ImpactCinematic c)
        {
            if (!ReferenceEquals(_cinematicRecord, r))
            {
                _cinematicRecord = r;
                _cinematicPlayS = 0;
                _cinematicPlaying = _export == null;
                _cinematicView.Follow = true;
            }
            if (ImGui.Button(_cinematicPlaying ? "Pause##cine" : "Play##cine"))
            {
                _cinematicPlaying = !_cinematicPlaying;
                if (_cinematicPlaying && _cinematicPlayS >= c.TotalS)
                    _cinematicPlayS = 0;
            }
            ImGui.SameLine();
            if (ImGui.Button("Restart##cine"))
            {
                _cinematicPlayS = 0;
                _cinematicPlaying = true;
            }
            if (_cinematicPlaying)
            {
                _cinematicPlayS += ImGui.GetIO().DeltaTime;
                if (_cinematicPlayS >= c.TotalS)
                {
                    _cinematicPlayS = c.TotalS;
                    _cinematicPlaying = false;
                }
            }
            ImGui.SameLine();
            float play = (float)_cinematicPlayS;
            ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X - 520));
            if (DotSlider.SliderFloat("##cineScrub", ref play, 0, (float)c.TotalS, FormattableString.Invariant($"%.1f s   {ImpactCinematic.ClockText(c.RealAt(play))}")))
            {
                _cinematicPlayS = play;
                _cinematicPlaying = false;
            }
            ImGui.SameLine();
            ImGui.Checkbox("Follow camera", ref _cinematicView.Follow);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The camera follows the rock in and pulls back with the spreading front. Dragging or zooming the view turns this off.");
            ImGui.SameLine();
            CinematicStyleCombo("Camera##cineStyle");
            ImGui.SameLine();
            ImGui.TextDisabled(FormattableString.Invariant($"{c.TotalS:0} s for {ImpactCinematic.ClockText(c.EndRealS - c.StartRealS)[2..]} of real time"));

            var size = new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(240, ImGui.GetContentRegionAvail().Y - 4));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##cineCanvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();
            var io = ImGui.GetIO();
            if (ImGui.IsItemActive() && io.MouseDelta != Vector2.Zero)
            {
                _cinematicView.Follow = false;
                // Map-zoom item 1: right drag orbits, left (and middle) drag pans, as on the system map.
                if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
                    _cinematicView.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                    _cinematicView.Pan(io.MouseDelta.X, io.MouseDelta.Y);
            }
            if (hovered && io.MouseWheel != 0)
            {
                ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
                _cinematicView.Follow = false;
                _cinematicView.Zoom(io.MouseWheel, c.BodyRadiusM);
            }
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                _cinematicView.Follow = true;
            if (_cinematicView.Follow)
                _cinematicView.Set(c.CameraAt(_cinematicPlayS, _cinematicView.Style));
            _lastCanvasSize = size;
            _cinematic.Paint(ImGui.GetWindowDrawList(), origin, size, c, _cinematicView, _cinematicPlayS, help: true);
        }

        /// <summary>
        /// The follow camera's style (isometric, the default, or the first version's top-down), as a combo; choosing one turns the follow
        /// camera back on. Shared by the Impact tab and the export popup, and kept by the export.
        /// </summary>
        void CinematicStyleCombo(string label)
        {
            int style = (int)_cinematicView.Style;
            ImGui.SetNextItemWidth(110);
            if (ImGui.Combo(label, ref style, "Isometric\0Top-down\0"))
            {
                _cinematicView.Style = (CinematicCameraStyle)style;
                _cinematicView.Follow = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Isometric: the follow camera keeps a 40 degree tilt, so the crater rim, ejecta curtain, plume and buildings stand up.\n"
                                 + "Top-down: the first version's camera, swinging up to look straight down as it pulls back.");
        }

        /// <summary>The keyframe step of <see cref="DisplayKeyframeTab"/>, kept apart from the frame step the other tabs share.</summary>
        int _keyframeStep;

        /// <summary>
        /// An engine's keyframes (a grid engine's section) as a tab beside a 3D model (a colony impact: SandSim's section under Pulsar's
        /// colony site). The keyframe controls run their own playhead.
        /// </summary>
        void DisplayKeyframeTab(DamageReplayRecord r)
        {
            int frameStep = _step;
            _step = Math.Clamp(_keyframeStep, 0, _keyframes.Count - 1);
            DisplayKeyframeControls(r);
            var kfHealth = HealthAtKeyframe(r, _playStep, _keyframes.Count);
            DisplayViewControls(true);
            float height = Math.Max(200, ImGui.GetContentRegionAvail().Y * 0.6f);
            DrawCanvas(r, kfHealth, _step, _playStep, DamageReplayGridRaster.TimeAt(_keyframes, _playStep), _keyframes[_step],
                new Vector2(ImGui.GetContentRegionAvail().X, height));
            DisplaySlotTable(r, kfHealth);
            _keyframeStep = _step;
            _step = frameStep;
        }

        /// <summary>A colony impact's model (Pulsar's colony site, <c>ColonyImpact.ReplayModel</c>): its plates are the ground.</summary>
        static bool IsColonySite(ReplayModel3D model) => model.Plates.Count > 0 && model.Plates[0].Zone is "Ground" or "Crater";

        // The on-screen X-ray painted on the CPU (XRayRaster), and what its last picture was built for.
        readonly XRayRaster _xrayRaster = new();
        XRayKey? _xrayBuilt;

        readonly record struct XRayKey(DamageReplay Replay, double TimeS, Vector3 Target, float Yaw, float Pitch, float Distance, float Fov,
            Vector2 Origin, Vector2 Size, XRayHullColour HullColour, bool Bulkheads, bool Callouts, bool Wire, float HullAlpha, float ModuleAlpha,
            float EngineThrottle);

        /// <summary>The X-ray of <see cref="DisplayXRay"/> drawn into <paramref name="draw"/>, on screen or into a video frame.</summary>
        void PaintXRay(ImDrawListPtr draw, Vector2 origin, Vector2 size, XRayRenderer xray, XRayCamera camera, DamageReplayRecord r, DamageReplay replay, double timeS,
            bool help = true, XRayRaster? raster = null)
        {
            var model = replay.Model!;
            uint background = Colour(0.04f, 0.05f, 0.07f, 1);
            draw.PushClipRect(origin, origin + size, true);
            // Plumes job: the engines' plumes as they were firing when the ship was hit (none when idle), unless turned off.
            _xrayOptions.EngineThrottle = _xrayPlumes && !IsColonySite(model) ? (float)Math.Clamp(r.EngineThrottle, 0, 1) : 0f;
            // On screen (a raster given) the frame is built and painted again only when something seen changes; a video frame always is.
            var key = new XRayKey(replay, timeS, camera.Target, camera.Yaw, camera.Pitch, camera.Distance, camera.FovDeg, origin, size,
                _xrayOptions.HullColour, _xrayOptions.ShowBulkheads, _xrayOptions.ShowCallouts, _xrayOptions.ShowHullWire,
                _xrayOptions.HullAlpha, _xrayOptions.ModuleAlpha, _xrayOptions.EngineThrottle);
            if (raster == null || _xrayBuilt != key)
            {
                camera.Update(origin, size);
                xray.Build(camera, replay, timeS, _xrayOptions);
                if (raster != null)
                {
                    raster.Paint(xray, origin, size, background);
                    _xrayBuilt = key;
                }
            }
            // The raster's picture is opaque, background and all.
            if (raster == null || !raster.Draw(draw, origin))
            {
                draw.AddRectFilled(origin, origin + size, background);
                xray.Draw(draw);
            }
            string when = timeS < 0 ? "before" : FormattableString.Invariant($"t = {timeS * 1e3:0.###} ms");
            draw.AddText(origin + new Vector2(6, 4), Colour(0.8f, 0.8f, 0.8f, 1),
                IsColonySite(model)
                    ? FormattableString.Invariant($"Colony site: {model.LengthM:0} x {model.BeamM:0} m of ground, {model.Modules.Count} installation pieces, damage by DamageSim3D's colony model{(r.EngineId == "damagesim3d-colony" ? "" : $", Plan: {r.EngineId} section")}   {when}")
                    : FormattableString.Invariant($"{r.EngineId}'s own model: {model.LengthM:0.#} x {model.BeamM:0.#} x {model.HeightM:0.#} m, {model.Plates.Count} plates, {model.Modules.Count} modules   {when}"));
            if (IsColonySite(model))
                draw.AddText(origin + new Vector2(6, 22), Colour(0.6f, 0.6f, 0.6f, 1), help
                    ? "drag: pan   right drag: orbit   wheel: zoom. Pulsar's 3D colony site; the ground is after the impact (crater and damage from DamageSim3D's colony model)."
                    : "Pulsar's 3D colony site; the ground is after the impact (crater and damage from DamageSim3D's colony model).");
            else
            {
                string layout = model.Modules.Any(m => m.Solids != null)
                    ? "Hull and modules as the designer laid them out."
                    : "The engine places modules itself: not the designer's layout.";
                draw.AddText(origin + new Vector2(6, 22), Colour(0.6f, 0.6f, 0.6f, 1),
                    help ? "drag: pan   right drag: orbit   wheel: zoom   double-click: frame. " + layout : layout);
            }
            draw.PopClipRect();
        }

        /// <summary>The engine's name and category for <paramref name="slot"/>, else the slot's name from the record.</summary>
        static (string Name, string Category) ModuleOf(DamageReplayRecord r, DamageReplay replay, string slot)
        {
            var module = replay.Model?.Modules.FirstOrDefault(m => m.SlotId == slot);
            if (module != null)
                return (module.Name, module.Category);
            return (r.Slots.FirstOrDefault(s => s.SlotId == slot)?.Name ?? slot, "");
        }

        /// <summary>
        /// Every module's hit points before the batch, at the playhead and after it, with its fire, leak and detonation flags
        /// (<see cref="DamageReplay.Modules"/>). "Changed only" hides modules the batch left alone.
        /// </summary>
        void DisplayStatusTable(DamageReplayRecord r, DamageReplay replay, double timeS)
        {
            var status = replay.Modules;
            if (status == null)
            {
                DisplaySlotTable(r, HealthAt(r, _step));
                return;
            }
            var now = XRayRenderer.ModuleStateAt(replay, double.IsNaN(timeS) ? PlayheadTime(r, StepCount(r)) : timeS, 0);
            var flags = ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
                        | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (_changedOnly && !status.Any(m => m.HpAfter != m.HpBefore || m.OnFire || m.Leaking || m.Detonated))
            {
                ImGui.TextDisabled("No module changed in this hit. Untick \"Changed only\" to list them all.");
                return;
            }
            var size = new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y));
            if (!ImGui.BeginTable("ReplayModules", 10, flags, size))
                return;
            float number = ImGui.CalcTextSize("At step 0000").X + ImGui.GetStyle().CellPadding.X * 2;
            float flag = ImGui.CalcTextSize("Fire").X + ImGui.GetStyle().CellPadding.X * 2;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Module", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn("Category", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("Before", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("At step", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("After", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("Max HP", ImGuiTableColumnFlags.WidthFixed, number);
            ImGui.TableSetupColumn("Fire", ImGuiTableColumnFlags.WidthFixed, flag);
            ImGui.TableSetupColumn("Leak", ImGuiTableColumnFlags.WidthFixed, flag);
            ImGui.TableSetupColumn("Det.", ImGuiTableColumnFlags.WidthFixed, flag);
            ImGui.TableHeadersRow();
            foreach (var m in status)
            {
                bool changed = m.HpAfter != m.HpBefore || m.OnFire || m.Leaking || m.Detonated;
                if (_changedOnly && !changed)
                    continue;
                var (name, category) = ModuleOf(r, replay, m.SlotId);
                float health = now.TryGetValue(m.SlotId, out var st) ? st.Health : 1f;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(name);
                ImGui.TableNextColumn();
                ImGui.Text(category);
                ImGui.TableNextColumn();
                ImGui.Text(m.SlotId);
                ImGui.TableNextColumn();
                ImGui.Text($"{m.HpBefore:0.#}");
                ImGui.TableNextColumn();
                ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(HealthColour(health, 1)), $"{health * m.MaxHp:0.#}");
                ImGui.TableNextColumn();
                ImGui.Text(m.HpAfter <= 0 ? "destroyed" : $"{m.HpAfter:0.#}");
                ImGui.TableNextColumn();
                ImGui.Text($"{m.MaxHp:0.#}");
                ImGui.TableNextColumn();
                ImGui.Text(m.OnFire ? "yes" : "");
                ImGui.TableNextColumn();
                ImGui.Text(m.Leaking ? "yes" : "");
                ImGui.TableNextColumn();
                ImGui.Text(m.Detonated ? "yes" : "");
            }
            ImGui.EndTable();
        }

        /// <summary>The Modules tab: the ship's module counts after the batch, then the module table.</summary>
        void DisplayModules(DamageReplayRecord r, DamageReplay replay, double timeS)
        {
            var status = replay.Modules!;
            int destroyed = status.Count(m => m.HpAfter <= 0);
            int damaged = status.Count(m => m.HpAfter > 0 && m.HpAfter < m.MaxHp);
            ImGui.Text($"After the batch: {status.Count - destroyed - damaged} intact, {damaged} damaged, {destroyed} destroyed   "
                       + $"fires {status.Count(m => m.OnFire)}, leaks {status.Count(m => m.Leaking)}, detonations {status.Count(m => m.Detonated)}");
            DisplayStatusTable(r, replay, timeS);
        }

        /// <summary>
        /// One row per shot; picking a row moves the playhead to the shot's start. In a combined replay each hit's shots sit under a
        /// row naming the hit (picking it moves the playhead to the hit's start).
        /// </summary>
        void DisplayShots(DamageReplayRecord r, IReadOnlyList<ReplayShot> shots)
        {
            var flags = ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
                        | ImGuiTableFlags.ScrollX | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit;
            if (!ImGui.BeginTable("ReplayShots", 13, flags, new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y))))
                return;
            ImGui.TableSetupScrollFreeze(1, 1);
            foreach (var name in new[] { "#", "Projectile", "Warhead", "Verdict", "Plate", "Zone", "Angle", "Nominal mm", "Effective mm", "Pen. mm",
                         "km/s in / out", "Spall / burst", "Solve ms" })
                ImGui.TableSetupColumn(name);
            ImGui.TableHeadersRow();
            var parts = r.Parts;
            foreach (var shot in shots)
            {
                var part = parts?.FirstOrDefault(p => p.ShotStart == shot.Index && p.Source.Replay?.Shots is { Count: > 0 });
                if (part != null)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Colour(0.3f, 0.25f, 0.1f, 0.6f));
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"Hit {part.Hit}##hitrow{part.Hit}", false, ImGuiSelectableFlags.SpanAllColumns))
                        JumpTo(r, part.TimeOffsetS);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(new Vector4(1f, 0.85f, 0.4f, 1), $"{part.Source.GameTime:HH:mm:ss}  {part.Source.EngineId}  {part.Source.Summary}");
                }
                var hit = shot.FirstImpact;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{shot.Index + 1}##shot{shot.Index}", false, ImGuiSelectableFlags.SpanAllColumns))
                    JumpTo(r, shot.StartS);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(FormattableString.Invariant($"Starts at {shot.StartS * 1e3:0.###} ms, lasts {shot.DurationS * 1e3:0.###} ms. Volumetric samples {shot.VolumetricSamples}{(shot.Seam ? ", on a seam" : "")}. Click: move the playhead here."));
                ImGui.TableNextColumn();
                ImGui.Text(shot.Projectile);
                ImGui.TableNextColumn();
                ImGui.Text(shot.Warhead);
                ImGui.TableNextColumn();
                ImGui.Text(shot.Verdict);
                ImGui.TableNextColumn();
                ImGui.Text(hit?.Plate ?? "-");
                ImGui.TableNextColumn();
                ImGui.Text(hit?.Zone ?? "");
                ImGui.TableNextColumn();
                ImGui.Text(hit == null ? "" : FormattableString.Invariant($"{hit.AngleDeg:0.#}°"));
                ImGui.TableNextColumn();
                ImGui.Text(hit == null ? "" : FormattableString.Invariant($"{hit.NominalMm:0.#}"));
                ImGui.TableNextColumn();
                ImGui.Text(hit == null ? "" : FormattableString.Invariant($"{hit.EffectiveMm:0.#}"));
                ImGui.TableNextColumn();
                ImGui.Text(hit == null ? "" : FormattableString.Invariant($"{hit.PenetrationMm:0.#}"));
                ImGui.TableNextColumn();
                ImGui.Text(hit == null ? "" : FormattableString.Invariant($"{hit.VelocityBeforeMs / 1000:0.##} / {hit.VelocityAfterMs / 1000:0.##}"));
                ImGui.TableNextColumn();
                ImGui.Text($"{shot.SpallFragments} / {shot.BurstFragments}");
                ImGui.TableNextColumn();
                ImGui.Text(FormattableString.Invariant($"{shot.SolveMicroseconds / 1000:0.##}"));
            }
            ImGui.EndTable();
        }

        /// <summary>Every shot's events in time order, filtered by kind; picking a row moves the playhead to the event.</summary>
        void DisplayEvents(DamageReplayRecord r, DamageReplay replay)
        {
            var events = replay.Shots!.SelectMany(s => s.Events.Select(e => (Shot: s.Index, Event: e))).OrderBy(x => x.Event.TimeS).ToList();
            var kinds = events.Select(x => x.Event.Kind).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("Kind##eventKind", _eventKind ?? "All"))
            {
                if (ImGui.Selectable("All", _eventKind == null))
                    _eventKind = null;
                foreach (var kind in kinds)
                    if (ImGui.Selectable($"{kind} ({events.Count(x => x.Event.Kind == kind)})", _eventKind == kind))
                        _eventKind = kind;
                ImGui.EndCombo();
            }
            var flags = ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY
                        | ImGuiTableFlags.ScrollX | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingFixedFit;
            var parts = r.Parts;
            if (!ImGui.BeginTable("ReplayEvents", parts != null ? 11 : 10, flags, new Vector2(0, Math.Max(120, ImGui.GetContentRegionAvail().Y))))
                return;
            ImGui.TableSetupScrollFreeze(1, 1);
            foreach (var name in new[] { "ms", "Shot", "Kind", "Plate", "Angle", "Nominal mm", "Effective mm", "Pen. mm", "Module", "Note" })
                ImGui.TableSetupColumn(name);
            if (parts != null)
                ImGui.TableSetupColumn("Hit");
            ImGui.TableHeadersRow();
            int row = 0;
            foreach (var (shot, e) in events)
            {
                row++;
                if (_eventKind != null && e.Kind != _eventKind)
                    continue;
                bool plate = e.Plate != null;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(FormattableString.Invariant($"{e.TimeS * 1e3:0.###}##event{row}"), false, ImGuiSelectableFlags.SpanAllColumns))
                    JumpTo(r, e.TimeS);
                ImGui.TableNextColumn();
                ImGui.Text($"{shot + 1}");
                ImGui.TableNextColumn();
                ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(XRayRenderer.EventColour(e.Kind)), e.Kind);
                ImGui.TableNextColumn();
                ImGui.Text(e.Plate ?? "");
                ImGui.TableNextColumn();
                ImGui.Text(plate ? FormattableString.Invariant($"{e.AngleDeg:0.#}°") : "");
                ImGui.TableNextColumn();
                ImGui.Text(plate ? FormattableString.Invariant($"{e.NominalMm:0.#}") : "");
                ImGui.TableNextColumn();
                ImGui.Text(plate ? FormattableString.Invariant($"{e.EffectiveMm:0.#}") : "");
                ImGui.TableNextColumn();
                ImGui.Text(e.PenetrationMm > 0 ? FormattableString.Invariant($"{e.PenetrationMm:0.#}") : "");
                ImGui.TableNextColumn();
                ImGui.Text(e.SlotId == null ? "" : ModuleOf(r, replay, e.SlotId).Name);
                ImGui.TableNextColumn();
                ImGui.Text(e.Note ?? "");
                if (parts != null)
                {
                    ImGui.TableNextColumn();
                    ImGui.Text($"{parts.LastOrDefault(p => p.ShotStart <= shot)?.Hit}");
                }
            }
            ImGui.EndTable();
        }

        /// <summary>Green at full health, through yellow, to red; dark grey when gone.</summary>
        static uint HealthColour(float h, float alpha)
        {
            if (h <= 0)
                return Colour(0.2f, 0.2f, 0.2f, alpha);
            h = Math.Clamp(h, 0f, 1f);
            return h > 0.5f ? Colour((1 - h) * 2, 0.85f, 0.2f, alpha) : Colour(1f, h * 2 * 0.85f, 0.2f, alpha);
        }

        static uint Colour(float r, float g, float b, float a) => ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, a));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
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
    public class DamageReplayWindow : UniquePulsarGuiWindow<DamageReplayWindow>
    {
        /// <summary>Real seconds one replay step stays on screen while playing.</summary>
        const float PlayStepS = 0.6f;

        IReadOnlyList<DamageReplayRecord> _records = Array.Empty<DamageReplayRecord>();
        long _seenVersion = -1;
        long _selectedSequence = -1;
        int _step;
        bool _playing;
        float _playClock;
        bool _changedOnly = true;

        /// <summary>
        /// Keyframe playback: keyframes per real second (playback stops at the last), and draw the component overlay on the grid
        /// (off by default so the engine's own cells show; the overlay's health tint washes them out).
        /// </summary>
        float _gridFps = 20;
        bool _showComponents = false;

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

        /// <summary>The record whose keyframes are cached, its keyframes in time order, their pixels by step, and the one texture
        /// showing the keyframe at <see cref="_gridTextureStep"/>.</summary>
        DamageReplayRecord? _gridRecord;
        IReadOnlyList<ReplayKeyframe> _keyframes = Array.Empty<ReplayKeyframe>();
        readonly Dictionary<int, uint[]> _gridPixels = new();
        IntPtr _gridTexture;
        int _gridTextureStep = -1;
        int _gridW, _gridH;

        /// <summary>A hit asked for from a ship's log, picked on the next draw once the records are fresh.</summary>
        (long Sequence, int TargetId, DateTime At)? _wanted;

        /// <summary>Shown in place of a hit the log asked for that the store no longer holds.</summary>
        string? _missing;

        private DamageReplayWindow()
        {
        }

        internal static DamageReplayWindow GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<DamageReplayWindow>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new DamageReplayWindow());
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

        internal override void Display()
        {
            if (!IsActive)
            {
                DropGrid();
                return;
            }

            ImGui.SetNextWindowSize(new Vector2(1100, 700), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Hit Replay Viewer", ref IsActive))
            {
                if (!w.Visible)
                    return;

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
                if (ImGui.BeginChild("ReplayList", new Vector2(340, avail.Y), ImGuiChildFlags.Borders))
                    DisplayList(store);
                ImGui.EndChild();
                ImGui.SameLine();
                if (ImGui.BeginChild("ReplayDetail", new Vector2(0, avail.Y), ImGuiChildFlags.Borders))
                {
                    var record = _selectedSequence == DemoSequence ? _demo : _records.FirstOrDefault(r => r.Sequence == _selectedSequence);
                    if (record == null && _missing != null)
                        ImGui.TextWrapped(_missing);
                    else if (record == null)
                        ImGui.TextWrapped("Pick a hit on the left. Hits are captured when the target is a player's or a player has a sensor contact on it.");
                    else
                        DisplayRecord(record);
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
            ImGui.Separator();

            if (_demo != null && ImGui.Selectable($"[DEMO] {_demo.TargetName}\n  {_demo.Replay?.Keyframes.Count} keyframes, not a real hit##replayDemo",
                    _selectedSequence == DemoSequence))
            {
                Select(_demo);
                _missing = null;
            }

            // Newest first.
            for (int i = _records.Count - 1; i >= 0; i--)
            {
                var r = _records[i];
                string label = $"{r.GameTime:yyyy-MM-dd HH:mm:ss}  {r.TargetName}\n  {r.EngineId}, {r.Impacts.Count} hit(s): "
                               + $"{r.ComponentsDamaged} damaged, {r.ComponentsDestroyed} destroyed{(r.ShipDestroyed ? ", SHIP LOST" : "")}"
                               + $"##replay{r.Sequence}";
                if (ImGui.Selectable(label, r.Sequence == _selectedSequence))
                {
                    Select(r);
                    _missing = null;
                }
            }
        }

        void Select(DamageReplayRecord r)
        {
            _selectedSequence = r.Sequence;
            ResetView(r);
            // Keyframes start at the first; frames at "after".
            _step = r.Replay?.Keyframes.Count > 0 ? 0 : StepCount(r);
            _playing = false;
        }

        /// <summary>
        /// The opening view for <paramref name="r"/> (Follow for keyframe replays, else the whole ship), dropping what was worked
        /// out for the last record.
        /// </summary>
        void ResetView(DamageReplayRecord? r)
        {
            _viewRecord = r;
            _viewMode = ReplayView.DefaultMode(r?.Replay?.Keyframes.Count ?? 0);
            _view = _shownView = ReplayView.Whole;
            _focusArea = null;
            _focusAreaKnown = false;
            _followTrack = null;
        }

        /// <summary>Steps after "before": one per engine frame, or a single "after" when the engine recorded none.</summary>
        static int StepCount(DamageReplayRecord r) => r.Replay?.Frames.Count is > 0 and var n ? n : 1;

        void DisplayRecord(DamageReplayRecord r)
        {
            UseGridOf(r);
            if (!ReferenceEquals(r, _viewRecord))
                ResetView(r);
            ImGui.Text($"{r.TargetName} (entity {r.TargetId}, faction {r.TargetFactionId})  at {r.GameTime:yyyy-MM-dd HH:mm:ss}");
            ImGui.Text($"Engine: {r.EngineId}   Status: {r.Status}   Scene: {r.Scene.SceneHash}");
            if (!string.IsNullOrEmpty(r.Message))
                ImGui.TextWrapped(r.Message);
            if (r.Replay == null)
                ImGui.TextDisabled("The engine recorded no replay frames: showing before and after only.");

            if (_keyframes.Count > 0)
            {
                DisplayKeyframeControls(r);
                var kfHealth = HealthAtKeyframe(r, _step, _keyframes.Count);
                DisplayViewControls(true);
                float kfCanvasHeight = Math.Max(200, ImGui.GetContentRegionAvail().Y * 0.6f);
                DrawCanvas(r, kfHealth, _step, _keyframes[_step], new Vector2(ImGui.GetContentRegionAvail().X, kfCanvasHeight));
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
                if (_playClock >= PlayStepS)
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
            if (ImGui.SliderInt("##replayStep", ref _step, 0, steps, stepText))
                _playing = false;
            ImGui.SameLine();
            ImGui.Checkbox("Changed only", ref _changedOnly);

            var health = HealthAt(r, _step);
            DisplayViewControls(false);
            float canvasHeight = Math.Max(200, ImGui.GetContentRegionAvail().Y * 0.6f);
            DrawCanvas(r, health, _step, null, new Vector2(ImGui.GetContentRegionAvail().X, canvasHeight));
            DisplaySlotTable(r, health);
        }

        /// <summary>Play/Pause, step buttons, speed, the grid view and gas colour, the keyframe scrubber, the overlay toggle and the engine's moments.</summary>
        void DisplayKeyframeControls(DamageReplayRecord r)
        {
            int last = _keyframes.Count - 1;
            _step = Math.Clamp(_step, 0, last);
            if (ImGui.ArrowButton("##kfBack", ImGuiDir.Left))
            {
                _step = Math.Max(0, _step - 1);
                _playing = false;
            }
            ImGui.SameLine();
            if (ImGui.Button(_playing ? "Pause" : "Play"))
            {
                _playing = !_playing;
                if (_playing && _step >= last)
                    _step = 0;
                _playClock = 0;
            }
            ImGui.SameLine();
            if (ImGui.ArrowButton("##kfForward", ImGuiDir.Right))
            {
                _step = Math.Min(last, _step + 1);
                _playing = false;
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(140);
            ImGui.SliderFloat("##kfFps", ref _gridFps, 5, 60, "%.0f keyframes/s");
            ImGui.SameLine();
            ImGui.Checkbox("Show components", ref _showComponents);
            DisplayGridStyleControls();

            if (_playing)
            {
                _playClock += ImGui.GetIO().DeltaTime;
                float stepS = 1f / Math.Clamp(_gridFps, 5, 60);
                while (_playing && _playClock >= stepS)
                {
                    _playClock -= stepS;
                    (_step, _playing) = DamageReplayGridRaster.AdvancePlayback(_step, last);
                }
            }

            var keyframe = _keyframes[_step];
            ImGui.SetNextItemWidth(Math.Max(100, ImGui.GetContentRegionAvail().X - 160));
            if (ImGui.SliderInt("##kfStep", ref _step, 0, last, $"keyframe {_step + 1} / {_keyframes.Count}   t = {keyframe.TimeS * 1e3:0.###} ms"))
                _playing = false;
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
                    bool reached = m.TimeS <= keyframe.TimeS;
                    if (!reached)
                        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.5f);
                    if (ImGui.SmallButton(label))
                    {
                        _step = DamageReplayGridRaster.StepAtTime(_keyframes, m.TimeS);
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
                ImGui.SetTooltip("Game: the SandSim workbench's Game view (solids in material colour, liquids lighter, gas shaded).\nMaterial kinds: armour, machinery, fuel and so on, damaged cells fainter.");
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
            _gridPixels.Clear();
            _gridTextureStep = -1;
        }

        /// <summary>
        /// Health by slot at keyframe <paramref name="step"/> of <paramref name="count"/>: keyframes carry no slot health, so it
        /// runs linearly from "before" at the first keyframe to "after" at the last.
        /// </summary>
        static Dictionary<string, float> HealthAtKeyframe(DamageReplayRecord r, int step, int count)
        {
            float u = count > 1 ? Math.Clamp(step / (float)(count - 1), 0f, 1f) : 1f;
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
            if (_gridTexture != IntPtr.Zero)
                Textures.DeleteTexture(_gridTexture);
            _gridTexture = IntPtr.Zero;
            _gridTextureStep = -1;
            _gridPixels.Clear();
            _gridRecord = null;
            _keyframes = Array.Empty<ReplayKeyframe>();
        }

        /// <summary>
        /// The texture showing keyframe <paramref name="step"/>: rasterized once per keyframe, uploaded only when the shown keyframe
        /// changes, sampled nearest so each cell stays a sharp square.
        /// </summary>
        IntPtr GridTexture(DamageReplayRecord r, int step, ReplayKeyframe keyframe)
        {
            if (_gridTexture != IntPtr.Zero && _gridTextureStep == step)
                return _gridTexture;
            if (keyframe.Columns <= 0 || keyframe.Rows <= 0)
                return IntPtr.Zero;
            if (!_gridPixels.TryGetValue(step, out var pixels))
            {
                pixels = DamageReplayGridRaster.Rasterize(keyframe, r.Scene.Materials, _gridView, _gasMode);
                // Keep the cache under about 64 MB however large the grids are.
                if ((long)_gridPixels.Count * pixels.Length > 16_000_000)
                    _gridPixels.Clear();
                _gridPixels[step] = pixels;
            }
            if (_gridTexture != IntPtr.Zero && (keyframe.Columns != _gridW || keyframe.Rows != _gridH))
            {
                Textures.DeleteTexture(_gridTexture);
                _gridTexture = IntPtr.Zero;
            }
            bool created = _gridTexture == IntPtr.Zero;
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                Textures.UpdateOrCreate(_uiState.SDLRendererPtr, ref _gridTexture, keyframe.Columns, keyframe.Rows, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
            if (created && _gridTexture != IntPtr.Zero)
            {
                SDL.SetTextureBlendMode(_gridTexture, SDL.BlendMode.Blend);
                SDL.SetTextureScaleMode(_gridTexture, SDL.ScaleMode.Nearest);
            }
            _gridW = keyframe.Columns;
            _gridH = keyframe.Rows;
            _gridTextureStep = step;
            return _gridTexture;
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
                _viewMode = ReplayViewMode.Whole;
            ImGui.SameLine();
            if (ModeButton("Impact", ReplayViewMode.Impact, "Frames the hit area: where the hits enter, the engine's rays and the cells that were damaged."))
                _viewMode = ReplayViewMode.Impact;
            ImGui.SameLine();
            if (ModeButton("Follow", ReplayViewMode.Follow,
                    "Starts on the whole ship, dives onto the hit, follows where the grid changes while it plays, and eases back out.\nKeyframe (grid) replays only.", grid && _keyframes.Count > 1))
                _viewMode = ReplayViewMode.Follow;
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            float zoom = (float)_shownView.Zoom;
            if (ImGui.SliderFloat("##viewZoom", ref zoom, (float)ReplayView.MinZoom, (float)ReplayView.MaxZoom, "zoom %.2fx", ImGuiSliderFlags.Logarithmic))
            {
                _view = _shownView.ZoomCentred(zoom);
                _viewMode = ReplayViewMode.Manual;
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
                ImGui.SliderFloat("##followCloseness", ref _closeness, (float)ReplayView.MinCloseness, (float)ReplayView.MaxCloseness, "closer x%.1f", ImGuiSliderFlags.Logarithmic);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("How many times closer the follow close-up is than the whole ship.");
            }
        }

        /// <summary>The view for this frame in the current mode (the stored manual view for <see cref="ReplayViewMode.Manual"/>).</summary>
        ReplayView ViewFor(DamageReplayRecord r, ReplayCanvas canvas, ReplayKeyframe? keyframe, int step)
        {
            double cell = keyframe != null && _crisp ? ReplayView.CellSize(keyframe) : 0;
            double? cellM = cell > 0 ? cell : null;
            switch (_viewMode)
            {
                case ReplayViewMode.Impact:
                    return FocusArea(r, canvas) is { } area ? ReplayView.Frame(canvas, area, ReplayView.FrameMargin, cellM) : ReplayView.Whole;
                case ReplayViewMode.Follow when keyframe != null && _keyframes.Count > 1:
                    _followTrack ??= ReplayView.FollowTrack(_keyframes, FocusArea(r, canvas)?.Center ?? Vec2d.Zero);
                    return ReplayView.Follow(_followTrack, step, _closeness);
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
                points.Add(HullPoint(hit, canvas.ShipW, canvas.ShipH).Point);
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
        /// The top-down view. With a <paramref name="keyframe"/> its cell grid is drawn first, and the components, arrows and rays
        /// only when "Show components" is on, their fills faint so the grid shows through.
        /// </summary>
        void DrawCanvas(DamageReplayRecord r, Dictionary<string, float> health, int step, ReplayKeyframe? keyframe, Vector2 size)
        {
            var origin = ImGui.GetCursorScreenPos();
            double shipW = Math.Max(r.Scene.WidthM, 1e-3), shipH = Math.Max(r.Scene.HeightM, 1e-3);
            var canvas = new ReplayCanvas(size.X, size.Y, shipW, shipH);
            ImGui.InvisibleButton("##replayCanvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();
            var draw = ImGui.GetWindowDrawList();

            // View: the mode's view, then the wheel (zoom at the cursor), a drag (pan) and a double-click (whole ship) on it.
            var view = ViewFor(r, canvas, keyframe, step);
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
            }
            if (ImGui.IsItemActive() && (io.MouseDelta.X != 0 || io.MouseDelta.Y != 0))
            {
                view = view.PanBy(canvas, io.MouseDelta.X, io.MouseDelta.Y).Clamp(content);
                _view = view;
                _viewMode = ReplayViewMode.Manual;
            }
            if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                view = ReplayView.Whole;
                _viewMode = ReplayViewMode.Whole;
            }
            _shownView = view;
            float scale = (float)view.Scale(canvas);
            draw.AddRectFilled(origin, origin + size, Colour(0.08f, 0.09f, 0.11f, 1));
            draw.PushClipRect(origin, origin + size, true);

            // At zoom 1 the ship takes the middle 70% of the canvas; the arrows come in from the margin.
            // Half a turn, like the Ship Designer's PlanTransform: +X (the nose) goes left and +Y (port) goes down the screen.
            Vector2 toScreen(double x, double y)
            {
                var (px, py) = view.ToScreen(canvas, x, y);
                return origin + new Vector2((float)px, (float)py);
            }
            static (Vector2 Min, Vector2 Max) box(Vector2 a, Vector2 b) => (Vector2.Min(a, b), Vector2.Max(a, b));

            if (keyframe != null)
            {
                var texture = GridTexture(r, step, keyframe);
                if (texture != IntPtr.Zero)
                {
                    // Pixel row 0 is the BoundsM.Y (starboard) row and the top of the texture, column 0 the aft (BoundsM.X) column.
                    // With the half turn, starboard is up and the nose (MaxX) is on the left, so the screen's top-left corner is
                    // (MaxX, Y): texture u = 1, v = 0; the bottom-right is (X, MaxY): u = 0, v = 1.
                    var b = keyframe.BoundsM;
                    var (g0, g1) = box(toScreen(b.MaxX, b.Y), toScreen(b.X, b.MaxY));
                    draw.AddImage(texture.ToTextureRef(), g0, g1, new Vector2(1, 0), new Vector2(0, 1));
                }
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
            var mouse = ImGui.GetIO().MousePos;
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
                if (hovered && mouse.X >= p0.X && mouse.X <= p1.X && mouse.Y >= p0.Y && mouse.Y <= p1.Y)
                {
                    var slot = r.Slots.FirstOrDefault(s => s.SlotId == zone.SlotId);
                    hoverText = slot == null ? $"{zone.SlotId} ({zone.Contents})"
                        : $"{slot.Name}\n{zone.SlotId} ({zone.Contents})\nhealth {health.GetValueOrDefault(zone.SlotId, 1f):P0} (was {slot.HealthBefore:P0})";
                }
            }

            // Incoming hits: one arrow per hit up to this step (all of them when there are no frames).
            var frames = r.Replay?.Frames;
            bool framed = frames is { Count: > 0 };
            float arrowLen = (float)Math.Max(shipW, shipH) * 0.3f;
            for (int i = 0; i < (overlay ? r.Impacts.Count : 0); i++)
            {
                if (framed && i >= step)
                    break;
                var hit = r.Impacts[i];
                var (tip, dir) = HullPoint(hit, shipW, shipH);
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
            if (framed && overlay)
            {
                double maxJ = frames!.SelectMany(f => f.Rays ?? Array.Empty<ReplayRay>()).Select(x => x.EnergyJ).DefaultIfEmpty(1).Max();
                for (int i = 0; i < Math.Min(step, frames!.Count); i++)
                {
                    bool current = i == step - 1;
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
            string legend = keyframe == null
                ? "<- nose   port v   (arrows: hits, magenta: engine rays)"
                : $"<- nose   port v   (grid: {keyframe.Columns} x {keyframe.Rows} cells of slice {keyframe.SliceId}; arrows: hits)";
            draw.AddText(origin + new Vector2(6, 4), Colour(0.8f, 0.8f, 0.8f, 1), legend);
            var moment = keyframe == null ? null : r.Replay?.Moments.LastOrDefault(m => m.TimeS <= keyframe.TimeS);
            if (moment != null)
                draw.AddText(origin + new Vector2(6, 22), Colour(1f, 0.85f, 0.4f, 1), moment.Label);
            if (hoverText != null)
                ImGui.SetTooltip(hoverText);
        }

        /// <summary>Where a hit's line meets the ship's box, and its unit direction; a line that misses is aimed at the centre.</summary>
        static (Vec2d Point, Vec2d Dir) HullPoint(DamageReplayImpact hit, double w, double h)
        {
            var dir = new Vec2d(hit.Direction.X, hit.Direction.Y);
            dir = dir.Length > 0 ? dir * (1 / dir.Length) : new Vec2d(-1, 0);
            var o = new Vec2d(hit.EntryM.X, hit.EntryM.Y);
            if (!Enter(o, dir, w / 2, h / 2, out double t))
            {
                o = dir * -(w + h);
                Enter(o, dir, w / 2, h / 2, out t);
            }
            return (o + dir * t, dir);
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
            if (!ImGui.BeginTable("ReplaySlots", 6, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Component");
            ImGui.TableSetupColumn("Slot");
            ImGui.TableSetupColumn("Before");
            ImGui.TableSetupColumn("At step");
            ImGui.TableSetupColumn("After");
            ImGui.TableSetupColumn("Result");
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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// "Export MP4..." in the Hit Replay viewer: renders the shown replay (or the whole combined replay) offscreen, frame by frame
    /// at a fixed rate, through the same playhead, view and drawing code as the screen, and pipes the frames to ffmpeg
    /// (<see cref="ReplayVideoEncoder"/>), or writes PNG frames when there is no ffmpeg. A few frames per UI frame, so the game keeps
    /// running; it can be cancelled. Saved to "Replays" beside the "Saves" folder.
    /// </summary>
    public partial class DamageReplayWindow
    {
        /// <summary>Real seconds the last picture is held at the end of a video.</summary>
        const double ExportEndHoldS = 1.0;

        /// <summary>How long the frame rendering may take per UI frame.</summary>
        const int ExportBudgetMs = 25;

        sealed class ExportJob
        {
            public required List<(DamageReplayRecord Record, double Start, double Duration)> Timeline;
            public required DamageReplayRecord Shown;
            public required DamageReplayGroup? Group;
            public required int SavedSegment;
            public required ReplayViewMode SavedMode;
            public required ReplayView SavedView;
            public required bool XRay;
            /// <summary>The Impact tab's cinematic, with its camera as the viewer had it (following, or where the player left it).</summary>
            public required bool Cinematic;
            public required CinematicView CinematicView;
            public readonly ImpactCinematicRenderer CinematicRenderer = new();
            public required int Fps;
            public required int Count;
            public required ReplayFrameRenderer Frames;
            public required ReplayFrameWriter Writer;
            public required XRayCamera Camera;
            public required bool CameraFramed;
            public readonly XRayRenderer Renderer = new();
            /// <summary>The camera across hits and segments, as on screen (<see cref="ReplayCameraMode"/>), run over the video's own frames.</summary>
            public readonly XRayCameraDirector XRayDirector = new();
            public readonly PlanCameraDirector PlanDirector = new();
            public readonly Stopwatch Clock = Stopwatch.StartNew();
            public int Next;
            public byte[]? Pending;
            public DamageReplayRecord? Current;
            public Task<bool>? Finishing;
        }

        ExportJob? _export;
        int _exportSizeChoice;
        int _exportFps = ReplayVideoEncoder.DefaultFps;
        string? _ffmpeg;
        string? _exportSavedPath;
        string? _exportMessage;

        /// <summary>Where videos go: "Replays" beside the "Saves" folder in Pulsar4X's app data.</summary>
        static string ExportFolder() => Path.Combine(PulsarMainWindow.GetAppDataPath() ?? AppContext.BaseDirectory, "Replays");

        /// <summary>What an export of <paramref name="records"/> plays: each record's start and length in real seconds, back to back.</summary>
        List<(DamageReplayRecord Record, double Start, double Duration)> ExportTimeline(IReadOnlyList<DamageReplayRecord> records)
        {
            var timeline = new List<(DamageReplayRecord, double, double)>();
            double start = 0;
            foreach (var r in records)
            {
                double d = PlaybackDuration(r);
                timeline.Add((r, start, d));
                start += d;
            }
            return timeline;
        }

        (int Width, int Height) ExportSize() => _exportSizeChoice == 0
            ? (ReplayVideoEncoder.DefaultWidth, ReplayVideoEncoder.DefaultHeight)
            : ReplayVideoEncoder.EvenSize(_lastCanvasSize.X, _lastCanvasSize.Y);

        void DisplayExportPopup(DamageReplayRecord shown, DamageReplayGroup? group)
        {
            if (ImGui.IsPopupOpen("Export replay##exportPopup") && _ffmpeg == null)
                _ffmpeg = ReplayVideoEncoder.FindFfmpeg();
            if (!ImGui.BeginPopup("Export replay##exportPopup"))
                return;
            var records = group?.Segments ?? new[] { shown };
            bool xray = _xrayTabShown && records.Any(r => r.Replay?.Model != null);
            bool cinematic = ExportsCinematic(shown, group);
            ImGui.Text(group != null ? $"Combined replay: {group.Members.Count} hits on {group.TargetName}" : $"{shown.TargetName}, {shown.EngineId}");
            ImGui.Text(cinematic ? "View: the Impact cinematic, start to end" : xray ? "View: 3D X-ray (the plan or grid for a hit without a 3D model)" : "View: plan or grid");
            ImGui.TextDisabled("The Impact tab exports the cinematic (with the follow camera, or the camera where you left it); the 3D X-ray tab "
                               + "the X-ray, with its camera as it is now; any other tab the plan or grid view.");
            if (cinematic)
                CinematicStyleCombo("Cinematic camera##exportStyle");
            ImGui.RadioButton($"{ReplayVideoEncoder.DefaultWidth} x {ReplayVideoEncoder.DefaultHeight}", ref _exportSizeChoice, 0);
            ImGui.SameLine();
            var (vw, vh) = ReplayVideoEncoder.EvenSize(_lastCanvasSize.X, _lastCanvasSize.Y);
            ImGui.RadioButton($"View size ({vw} x {vh})", ref _exportSizeChoice, 1);
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputInt("Frames per second", ref _exportFps))
                _exportFps = Math.Clamp(_exportFps, 1, 120);
            double total = cinematic ? shown.Cinematic!.TotalS : ExportTimeline(records).Sum(t => t.Duration) + ExportEndHoldS;
            ImGui.Text(FormattableString.Invariant($"{total:0.#} s of video, {ReplayVideoEncoder.FrameCount(total, _exportFps)} frames"));
            ImGui.TextDisabled($"Folder: {ExportFolder()}");
            ImGui.Separator();
            if (_ffmpeg != null)
            {
                if (ImGui.Button("Start MP4 export"))
                {
                    StartExport(shown, group, xray, png: false);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
            }
            else
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 460);
                ImGui.TextColored(new Vector4(1f, 0.55f, 0.4f, 1),
                    "ffmpeg was not found on the PATH, so no MP4 can be made. Install ffmpeg (https://ffmpeg.org) so that the ffmpeg command works, "
                    + "then open this again; or save the frames as PNG images.");
                ImGui.PopTextWrapPos();
            }
            if (ImGui.Button("Export PNG frames"))
            {
                StartExport(shown, group, xray, png: true);
                ImGui.CloseCurrentPopup();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"One PNG per frame (frame_00001.png on) in a folder of its own. To make a video of them later:\n"
                                 + $"ffmpeg -framerate {_exportFps} -i frame_%05d.png -c:v libx264 -pix_fmt yuv420p out.mp4");
            ImGui.SameLine();
            if (ImGui.Button("Close"))
            {
                _ffmpeg = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        void StartExport(DamageReplayRecord shown, DamageReplayGroup? group, bool xray, bool png)
        {
            _exportSavedPath = null;
            _exportMessage = null;
            var records = group?.Segments ?? new[] { shown };
            // The cinematic holds its own end, so it gets no extra second and stays within its minute.
            bool cinematic = ExportsCinematic(shown, group);
            var timeline = cinematic ? new List<(DamageReplayRecord Record, double Start, double Duration)> { (shown, 0, shown.Cinematic!.TotalS) } : ExportTimeline(records);
            double total = timeline.Sum(t => t.Duration) + (cinematic ? 0 : ExportEndHoldS);
            var (width, height) = ExportSize();
            int fps = Math.Clamp(_exportFps, 1, 120);
            string engines = string.Join(" + ", (group?.Members ?? new[] { shown }).Select(m => m.EngineId).Distinct());
            string path = ReplayVideoEncoder.Unique(Path.Combine(ExportFolder(),
                ReplayVideoEncoder.FileName(shown.TargetName, group?.GameTime ?? shown.GameTime, engines, png ? "" : "mp4")));

            var viewport = _uiState.ViewPort;
            var frames = new ReplayFrameRenderer(viewport.Renderer, viewport.ImGuiRenderer, width, height);
            if (frames.Error != null)
            {
                _exportMessage = frames.Error;
                frames.Dispose();
                return;
            }
            ReplayFrameWriter writer;
            try
            {
                writer = png ? ReplayPngSequenceWriter.Start(path, width, height)
                    : ReplayVideoEncoder.Start(_ffmpeg ?? ReplayVideoEncoder.FindFfmpeg() ?? "ffmpeg", path, width, height, fps);
            }
            catch (Exception e)
            {
                _exportMessage = $"Could not start the export: {e.Message}";
                frames.Dispose();
                return;
            }
            _export = new ExportJob
            {
                Timeline = timeline,
                Shown = shown,
                Group = group,
                SavedSegment = _segment,
                SavedMode = _viewMode,
                SavedView = _view,
                XRay = xray,
                Cinematic = cinematic,
                CinematicView = _cinematicView.Copy(),
                Fps = fps,
                Count = ReplayVideoEncoder.FrameCount(total, fps),
                Frames = frames,
                Writer = writer,
                Camera = new XRayCamera
                {
                    Target = _xrayCamera.Target, Yaw = _xrayCamera.Yaw, Pitch = _xrayCamera.Pitch, Distance = _xrayCamera.Distance, FovDeg = _xrayCamera.FovDeg,
                },
                // The X-ray camera as the player left it, when it was framed on one of these records; else framed afresh.
                CameraFramed = _xrayRecord != null && records.Contains(_xrayRecord),
            };
            _playing = false;
        }

        /// <summary>An export of what is shown now is of the Impact cinematic: its tab was the one shown, for a single hit that has one.</summary>
        bool ExportsCinematic(DamageReplayRecord shown, DamageReplayGroup? group) => _cinematicTabShown && group == null && shown.Cinematic != null;

        /// <summary>The progress while an export runs, and its work for this UI frame: render frames until the budget or the queue is used up.</summary>
        void DisplayExportProgress()
        {
            var job = _export!;
            string? failure = job.Writer.Error ?? job.Frames.Error;
            if (failure == null && job.Finishing == null)
            {
                var budget = Stopwatch.StartNew();
                while (job.Next < job.Count && budget.ElapsedMilliseconds < ExportBudgetMs)
                {
                    job.Pending ??= RenderExportFrame(job, job.Next);
                    if (job.Pending == null)
                        break;
                    if (!job.Writer.TryAdd(job.Pending))
                        break; // the writer is behind: go on next UI frame
                    job.Pending = null;
                    job.Next++;
                }
                failure = job.Writer.Error ?? job.Frames.Error;
                if (failure == null && job.Next >= job.Count)
                    job.Finishing = job.Writer.FinishAsync();
            }
            if (failure != null)
            {
                CancelExport($"Export failed: {failure}");
                return;
            }
            if (job.Finishing is { IsCompleted: true } finishing)
            {
                bool ok = finishing.Result;
                _export = null;
                if (ok)
                    _exportSavedPath = job.Writer.OutputPath;
                else
                {
                    _exportMessage = $"Export failed: {job.Writer.Error ?? "the output was not written"}";
                    job.Writer.Cancel();
                }
                EndExport(job);
                return;
            }

            ImGui.Text(job.Group != null ? $"Exporting the combined replay of {job.Group.TargetName} ({job.Group.Members.Count} hits)" : $"Exporting {job.Shown.TargetName}");
            ImGui.TextWrapped(job.Writer.OutputPath);
            float done = job.Count > 0 ? (float)job.Writer.Written / job.Count : 1;
            string label = job.Finishing != null ? "Finishing the video..." : $"{job.Next} / {job.Count} frames rendered, {job.Writer.Written} written";
            ImGui.ProgressBar(done, new Vector2(Math.Min(500, ImGui.GetContentRegionAvail().X), 0), label);
            ImGui.Text(FormattableString.Invariant($"{job.Writer.Width} x {job.Writer.Height} at {job.Fps} fps, {(job.Cinematic ? "Impact cinematic" : job.XRay ? "3D X-ray" : "plan or grid")}, {job.Clock.Elapsed.TotalSeconds:0} s so far"));
            if (ImGui.Button("Cancel export"))
                CancelExport("Export cancelled; the partial file was deleted.");
        }

        /// <summary>
        /// Frame <paramref name="index"/>: finds the record playing then, puts the viewer's playhead there the way playing does, and
        /// draws it as the screen would (the X-ray from the export's camera, else the plan or grid in the chosen view).
        /// </summary>
        byte[]? RenderExportFrame(ExportJob job, int index)
        {
            double t = ReplayVideoEncoder.FrameTime(index, job.Fps);
            var entry = job.Timeline.LastOrDefault(e => e.Start <= t);
            if (entry.Record == null)
                entry = job.Timeline[0];
            var r = entry.Record;
            double local = Math.Min(t - entry.Start, entry.Duration);
            // The view goes on from one segment to the next as on screen: the player's view to start with, then the camera mode's
            // moves between hits, the video's frame time apart (the first hit is cut to).
            if (!ReferenceEquals(r, job.Current))
            {
                job.Current = r;
                UseGridOf(r);
                UseViewOf(r);
            }
            if (index == 0)
            {
                _viewMode = job.SavedMode;
                _view = _shownView = job.SavedView;
            }
            double dt = index == 0 ? 0 : 1.0 / job.Fps;
            double transitionS = index == 0 ? 0 : TransitionS;
            int segmentIndex = job.Timeline.FindIndex(e => ReferenceEquals(e.Record, r));
            int firstHit = job.Group?.FirstHitOf(Math.Max(segmentIndex, 0)) ?? 1;
            SetPlayhead(r, local);
            _playing = true;

            string caption = $"{r.TargetName}   {r.GameTime:yyyy-MM-dd HH:mm:ss}   {r.EngineId}";
            if (job.Group != null)
            {
                var parts = r.Parts ?? new[] { new DamageReplayPart(r, firstHit, 0, 0, 0, 0, 0) };
                var part = parts.LastOrDefault(p => PartSeconds(r, p) <= local + 1e-9) ?? parts[0];
                caption = $"{job.Group.TargetName}   {part.Source.GameTime:yyyy-MM-dd HH:mm:ss}   {part.Source.EngineId}   hit {part.Hit} of {job.Group.Members.Count}";
            }
            return job.Frames.Render((list, size) =>
            {
                var replay = r.Replay;
                if (job.Cinematic && r.Cinematic != null)
                {
                    if (job.CinematicView.Follow)
                        job.CinematicView.Set(r.Cinematic.CameraAt(local, job.CinematicView.Style));
                    job.CinematicRenderer.Paint(list, Vector2.Zero, size, r.Cinematic, job.CinematicView, local, help: false);
                }
                else if (job.XRay && replay?.Model != null)
                {
                    if (!job.CameraFramed)
                    {
                        job.Camera.Frame(replay.Model);
                        job.CameraFramed = true;
                    }
                    DirectXRay(job.XRayDirector, job.Camera, r, replay.Model, dt, firstHit, transitionS);
                    PaintXRay(list, Vector2.Zero, size, job.Renderer, job.Camera, r, replay, PlayheadTime(r, StepCount(r)), help: false);
                }
                else if (PlaysKeyframes(r))
                {
                    var keyframe = _keyframes[_step];
                    DirectPlan(job.PlanDirector, r, CanvasOf(r, size), dt, firstHit, transitionS);
                    var view = ViewFor(r, CanvasOf(r, size), keyframe, _playStep);
                    _shownView = view;
                    PaintCanvas(list, Vector2.Zero, size, r, HealthAtKeyframe(r, _playStep, _keyframes.Count), _step, _playStep,
                        DamageReplayGridRaster.TimeAt(_keyframes, _playStep), keyframe, view, null);
                }
                else
                {
                    var frames = replay?.Frames;
                    double frameTimeS = _step == 0 ? double.NegativeInfinity
                        : frames is { Count: > 0 } ? frames[Math.Min(_step, frames.Count) - 1].TimeS : double.PositiveInfinity;
                    DirectPlan(job.PlanDirector, r, CanvasOf(r, size), dt, firstHit, transitionS);
                    var view = ViewFor(r, CanvasOf(r, size), null, _step);
                    _shownView = view;
                    PaintCanvas(list, Vector2.Zero, size, r, HealthAt(r, _step), _step, _step, frameTimeS, null, view, null);
                }
                var textSize = ImGui.CalcTextSize(caption);
                var at = new Vector2(size.X - textSize.X - 8, size.Y - textSize.Y - 6);
                list.AddRectFilled(at - new Vector2(4, 2), at + textSize + new Vector2(4, 2), Colour(0, 0, 0, 0.6f));
                list.AddText(at, Colour(1, 1, 1, 1), caption);
            }, new Vector4(0.04f, 0.05f, 0.07f, 1));
        }

        void CancelExport(string message)
        {
            var job = _export;
            if (job == null)
                return;
            _export = null;
            job.Writer.Cancel();
            _exportMessage = message;
            EndExport(job);
        }

        /// <summary>
        /// Frees the export and puts the viewer back on what it showed, at its start, with the player's view as it was (the export
        /// ran its own camera).
        /// </summary>
        void EndExport(ExportJob job)
        {
            job.Writer.Dispose();
            job.Frames.Dispose();
            _playing = false;
            if (job.Group != null)
                SelectGroup(job.Group, job.SavedSegment);
            else
            {
                _step = PlaysKeyframes(job.Shown) ? 0 : StepCount(job.Shown);
                _playStep = 0;
            }
            _viewMode = job.SavedMode;
            _view = _shownView = job.SavedView;
        }

        /// <summary>The saved file with "Open folder", or why the last export stopped.</summary>
        void DisplayExportResult()
        {
            if (_exportSavedPath != null)
            {
                ImGui.TextColored(new Vector4(0.5f, 1f, 0.5f, 1), "Saved:");
                ImGui.SameLine();
                ImGui.TextWrapped(_exportSavedPath);
                if (ImGui.SmallButton("Open folder"))
                    OpenFolder(File.Exists(_exportSavedPath) ? Path.GetDirectoryName(_exportSavedPath)! : _exportSavedPath);
                ImGui.SameLine();
                if (ImGui.SmallButton("Copy path"))
                    ImGui.SetClipboardText(_exportSavedPath);
                ImGui.SameLine();
                if (ImGui.SmallButton("Dismiss##exportSaved"))
                    _exportSavedPath = null;
                ImGui.Separator();
            }
            if (_exportMessage != null)
            {
                ImGui.PushTextWrapPos();
                ImGui.TextColored(new Vector4(1f, 0.6f, 0.4f, 1), _exportMessage);
                ImGui.PopTextWrapPos();
                if (ImGui.SmallButton("Dismiss##exportMessage"))
                    _exportMessage = null;
                ImGui.Separator();
            }
        }

        void OpenFolder(string folder)
        {
            try
            {
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                _exportMessage = $"Could not open {folder}: {e.Message}";
            }
        }
    }
}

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
    /// The Hit Replay viewer's camera across hits: the player's camera (the X-ray's angles, zoom and pan; the plan's view mode, zoom
    /// and pan) stays from one hit of a combined replay to the next and across its segments, and is reset only by the reset or frame
    /// buttons or by opening another replay. The camera mode (<see cref="ReplayCameraMode"/>: Free, Follow target, Auto-frame each
    /// hit), the seconds a move between hits takes and the seconds a hit plays in are saved in the game settings. The video export
    /// runs the same directors over its own frames.
    /// </summary>
    public partial class DamageReplayWindow
    {
        static readonly string[] CameraModeNames = { "Free", "Follow target", "Auto-frame each hit" };

        readonly XRayCameraDirector _xrayDirector = new();
        readonly PlanCameraDirector _planDirector = new();

        /// <summary>The combined replay shown (null for a single record), set before each draw of a record.</summary>
        DamageReplayGroup? _shownGroup;

        /// <summary>What the plan view and the X-ray camera were set up for: a combined replay, or a single record. Another one resets them.</summary>
        object? _viewSession, _xraySession;

        /// <summary>The player zoomed or panned the plan canvas this frame.</summary>
        bool _planUserMoved;

        ReplayCameraMode CameraMode => _uiState.GameSettings.ReplayCameraMode;

        double TransitionS => Math.Max(0, (double)_uiState.GameSettings.ReplayCameraTransitionS);

        double HitSeconds => Math.Max(0, (double)_uiState.GameSettings.ReplayHitSeconds);

        /// <summary>A combined replay keeps one camera across its segments; a single record has its own.</summary>
        object SessionOf(DamageReplayRecord r) => (object?)_shownGroup ?? r;

        /// <summary>
        /// The camera mode, the seconds a move between hits takes and the seconds one hit plays in, on one line. Each change is saved
        /// with the game settings.
        /// </summary>
        void DisplayCameraControls()
        {
            var settings = _uiState.GameSettings;
            ImGui.TextDisabled("Camera:");
            ImGui.SameLine();
            int mode = (int)settings.ReplayCameraMode;
            ImGui.SetNextItemWidth(170);
            if (ImGui.Combo("##replayCameraMode", ref mode, CameraModeNames, CameraModeNames.Length))
            {
                settings.ReplayCameraMode = (ReplayCameraMode)mode;
                settings.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("What the camera does when the replay moves on to its next hit (the 3D X-ray and the plan alike, and the video):\n"
                                 + "Free: it stays where you left it.\n"
                                 + "Follow target: it moves with the hit, keeping your angles, zoom and offset from it.\n"
                                 + "Auto-frame each hit: it moves to frame each new hit.\n"
                                 + "Reset, a double-click or the view buttons reset it; opening another replay starts afresh.");
            ImGui.SameLine();
            float move = settings.ReplayCameraTransitionS;
            ImGui.SetNextItemWidth(120);
            if (ImGui.SliderFloat("##replayCameraMove", ref move, 0, 3, move <= 0 ? "move: cut" : "move %.2f s"))
                settings.ReplayCameraTransitionS = Math.Clamp(move, 0, 3);
            if (ImGui.IsItemDeactivatedAfterEdit())
                settings.Save();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Real seconds the camera takes to move between hits and segments, eased. 0 cuts.");
            ImGui.SameLine();
            float hit = settings.ReplayHitSeconds;
            ImGui.SetNextItemWidth(130);
            if (ImGui.SliderFloat("##replayHitSeconds", ref hit, 0, 20, hit <= 0 ? "0.6 s a frame" : "a hit plays %.1f s"))
                settings.ReplayHitSeconds = Math.Clamp(hit, 0, 20);
            if (ImGui.IsItemDeactivatedAfterEdit())
                settings.Save();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Real seconds each hit of an engine's frames plays in, on screen and in the video (a combined replay of n hits plays n times this).\n"
                                 + "0: every engine frame stays 0.6 s, however many there are. Grid (SandSim) replays keep their own \"plays in\" seconds.");
        }

        /// <summary>
        /// The hit of <paramref name="r"/> the playhead stands in: its part for a joined record, else null. Its number is
        /// <see cref="DamageReplayPart.Hit"/>; a single record is hit <paramref name="firstHit"/>.
        /// </summary>
        DamageReplayPart? CurrentPart(DamageReplayRecord r)
        {
            var parts = r.Parts;
            if (parts == null || parts.Count == 0)
                return null;
            double now = CurrentSeconds(r);
            return parts.LastOrDefault(p => PartSeconds(r, p) <= now + 1e-9) ?? parts[0];
        }

        /// <summary>The number of the first hit of the shown segment: its place in the combined replay, else 1.</summary>
        int FirstHitShown() => _shownGroup?.FirstHitOf(Math.Clamp(_segment, 0, _shownGroup.Segments.Count - 1)) ?? 1;

        /// <summary>The part after <paramref name="part"/> in <paramref name="r"/>, or null when it is the last (or there are no parts).</summary>
        static DamageReplayPart? NextPart(DamageReplayRecord r, DamageReplayPart? part)
        {
            if (part == null || r.Parts == null)
                return null;
            int i = r.Parts.ToList().IndexOf(part);
            return i >= 0 && i + 1 < r.Parts.Count ? r.Parts[i + 1] : null;
        }

        /// <summary>The model's centre and longest size, for the camera.</summary>
        static XRayModelFrame ModelFrameOf(ReplayModel3D model)
        {
            var (min, max) = XRayRenderer.Bounds(model);
            return new XRayModelFrame((min + max) * 0.5f, MathF.Max(MathF.Max((float)model.LengthM, (max - min).Length()), 1f));
        }

        /// <summary>
        /// The X-ray's view of the hit <paramref name="part"/> of <paramref name="r"/> (all of it when null): the box round its shots'
        /// events, and the way its first round came in (its impact's direction; the engine's events run from the hull to wherever the
        /// last fragment stopped, which is no direction), numbered <paramref name="hit"/>.
        /// </summary>
        static XRayHitFocus XRayFocusOf(DamageReplayRecord r, DamageReplayPart? part, int hit)
        {
            var replay = r.Replay!;
            var shots = replay.Shots ?? Array.Empty<ReplayShot>();
            int from = part?.ShotStart ?? 0;
            int to = NextPart(r, part)?.ShotStart ?? shots.Count;
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            int impact = part?.ImpactStart ?? 0;
            var d = impact < r.Impacts.Count ? r.Impacts[impact].Direction : new Vec3d(0, 0, 0);
            var direction = new Vector3((float)d.X, (float)d.Y, (float)d.Z);
            bool any = false;
            for (int i = Math.Max(0, from); i < Math.Min(to, shots.Count); i++)
            {
                var events = shots[i].Events;
                foreach (var e in events)
                {
                    var p = new Vector3((float)e.PositionM.X, (float)e.PositionM.Y, (float)e.PositionM.Z);
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                    any = true;
                }
            }
            if (!any)
            {
                var centre = replay.Model != null ? ModelFrameOf(replay.Model).Centre : Vector3.Zero;
                return new XRayHitFocus(hit, centre, centre, direction);
            }
            return new XRayHitFocus(hit, min, max, direction);
        }

        /// <summary>
        /// The plan's view of the hit <paramref name="part"/> of <paramref name="r"/> (all of it when null): where its hits meet the
        /// hull and its engine rays (those near the ship), numbered <paramref name="hit"/>.
        /// </summary>
        static PlanHitFocus PlanFocusOf(DamageReplayRecord r, DamageReplayPart? part, int hit, ReplayCanvas canvas)
        {
            var next = NextPart(r, part);
            var points = new List<Vec2d>();
            int impactTo = next?.ImpactStart ?? r.Impacts.Count;
            for (int i = part?.ImpactStart ?? 0; i < Math.Min(impactTo, r.Impacts.Count); i++)
                points.Add(HullPoint(r.Impacts[i], canvas.ShipW, canvas.ShipH, r.Scene.ArmorOutlineM).Point);
            var frames = r.Replay?.Frames ?? Array.Empty<ReplayFrame>();
            int frameTo = next?.FrameStart ?? frames.Count;
            var near = Rect2d.FromCenter(Vec2d.Zero, canvas.ShipW * 1.5, canvas.ShipH * 1.5);
            for (int i = part?.FrameStart ?? 0; i < Math.Min(frameTo, frames.Count); i++)
                foreach (var ray in frames[i].Rays ?? Array.Empty<ReplayRay>())
                {
                    if (near.Contains(new Vec2d(ray.EndM.X, ray.EndM.Y)))
                        points.Add(new Vec2d(ray.EndM.X, ray.EndM.Y));
                    if (near.Contains(new Vec2d(ray.OriginM.X, ray.OriginM.Y)))
                        points.Add(new Vec2d(ray.OriginM.X, ray.OriginM.Y));
                }
            return new PlanHitFocus(hit, ReplayView.FocusArea(canvas, points, null));
        }

        /// <summary>
        /// Runs the plan director for this frame (<paramref name="director"/>: the screen's or the export's): when it takes the view
        /// over, the view becomes the manual view.
        /// </summary>
        void DirectPlan(PlanCameraDirector director, DamageReplayRecord r, ReplayCanvas canvas, double dt, int firstHit, double transitionS)
        {
            var part = CurrentPart(r);
            var focus = PlanFocusOf(r, part, part?.Hit ?? firstHit, canvas);
            if (director.Update(_shownView, canvas, CameraMode, transitionS, dt, focus) is { } view)
            {
                _view = view;
                _viewMode = ReplayViewMode.Manual;
            }
        }

        /// <summary>Runs the X-ray director for this frame on <paramref name="camera"/> (the screen's or the export's).</summary>
        void DirectXRay(XRayCameraDirector director, XRayCamera camera, DamageReplayRecord r, ReplayModel3D model, double dt, int firstHit, double transitionS)
        {
            var part = CurrentPart(r);
            director.Update(camera, CameraMode, transitionS, dt, XRayFocusOf(r, part, part?.Hit ?? firstHit), ModelFrameOf(model));
        }
    }
}

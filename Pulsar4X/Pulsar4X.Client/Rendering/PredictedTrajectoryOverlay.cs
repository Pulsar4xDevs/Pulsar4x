using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The selected ship's predicted trajectory across sphere-of-influence crossings, from its
    /// <see cref="PredictedTrajectoryView"/>: a solid line ahead of the ship along the conic it flies now (and, while it waits
    /// for a transfer's window, on to the departure burn and the conic it will fly once it departs) to the first crossing, a ringed cross at each crossing, a dashed line for each later leg, and each burn
    /// (departure, mid-course correction, capture, or one running now) as a thick red-orange arc with an arrowhead along the
    /// thrust where it lights. Drawn for
    /// the primary (selected) entity only, on top of the ship's own fading orbit trail, which it leaves alone.
    /// Leg points are rebuilt when the view or the clock changes; the anchors' positions are read every frame, and every
    /// segment goes through <see cref="Camera.TryProjectSegment_m"/>, so pan, zoom and the tilted view follow.
    /// </summary>
    internal sealed class PredictedTrajectoryOverlay : IDrawData
    {
        readonly GlobalUIState _state;
        internal string SystemId { get; }

        PredictedTrajectoryView? _view;
        DateTime _builtAt;
        int _shipId = -1;
        // Per leg: points relative to the anchor's position now (offset included), and the anchor id.
        readonly List<(int anchorId, List<Vector3> points)> _legs = new();
        readonly List<(Vector2 a, Vector2 b)> _screen = new();
        // Per burn: its arc and marker point relative to its leg's anchor now, the anchor id, and its thrust direction.
        readonly List<(int anchorId, List<Vector3> arc, Vector3 point, Vector3 direction)> _burns = new();

        // Ahead of the ship: light cyan. Later legs: amber dashes. Crossings: pale yellow.
        static readonly (byte r, byte g, byte b, byte a) AheadColour = (110, 220, 255, 210);
        static readonly (byte r, byte g, byte b, byte a) NextColour = (255, 175, 70, 200);
        static readonly (byte r, byte g, byte b, byte a) MarkerColour = (255, 240, 130, 235);
        // Burns: a thick red-orange stretch of the line where the engines fire, and an arrowhead along the thrust.
        static readonly (byte r, byte g, byte b, byte a) BurnColour = (255, 95, 60, 240);
        const int MarkerRadiusPx = 6;
        const int MarkerArmPx = 4;
        const double BurnArrowPx = 11;
        const double BurnArrowHalfWidthPx = 6;

        internal PredictedTrajectoryOverlay(GlobalUIState state, string systemId)
        {
            _state = state;
            SystemId = systemId;
        }

        public void OnPhysicsUpdate() { }

        public void OnFrameUpdate(Matrix matrix, Camera camera) { }

        /// <summary>The selected ship's view and the clock now; null when the selection is not a ship with a predicted path here.</summary>
        (PredictedTrajectoryView view, IClientSystem system, DateTime now)? Current()
        {
            var primary = _state.PrimaryEntity;
            if (primary == null || primary.StarSystemId != SystemId)
                return null;
            var galaxy = _state.GameClient?.Galaxy;
            var system = galaxy?.GetSystem(SystemId);
            var ship = system?.GetEntity(primary.Id);
            if (galaxy == null || system == null || ship?.GetView<PredictedTrajectoryView>() is not { } view)
                return null;
            return (view, system, MapDisplayClock.Shared.Now(galaxy.Time));
        }

        void Rebuild(PredictedTrajectoryView view, int shipId, DateTime now)
        {
            _view = view;
            _builtAt = now;
            _shipId = shipId;
            _legs.Clear();
            for (int i = 0; i < view.Legs.Count; i++)
            {
                var leg = view.Legs[i];
                // Relative to the anchor's position now: the anchor itself is added each frame.
                _legs.Add((leg.AnchorId, PredictedTrajectoryGeometry.LegWorldPoints(leg, Vector3.Zero, i == 0 ? now : leg.From)));
            }
            _burns.Clear();
            foreach (var burn in view.Burns)
            {
                if (burn.LegIndex < 0 || burn.LegIndex >= view.Legs.Count || burn.Until < now)
                    continue;
                var leg = view.Legs[burn.LegIndex];
                _burns.Add((leg.AnchorId, PredictedTrajectoryGeometry.BurnArcPoints(leg, burn, now),
                    PredictedTrajectoryGeometry.BurnPoint(leg, burn, now), PredictedTrajectoryGeometry.ToVector3(burn.Direction)));
            }
        }

        public void Draw(IntPtr rendererPtr, Camera camera)
        {
            if (Current() is not { } current)
            {
                _view = null;
                return;
            }
            var (view, system, now) = current;
            int shipId = _state.PrimaryEntity!.Id;
            if (!ReferenceEquals(view, _view) || now != _builtAt || shipId != _shipId)
                Rebuild(view, shipId, now);

            SDL.SetRenderDrawBlendMode(rendererPtr, SDL.BlendMode.Blend);
            for (int i = 0; i < _legs.Count; i++)
            {
                var (anchorId, points) = _legs[i];
                if (points.Count < 2 || system.GetEntity(anchorId) is not { } anchor)
                    continue;
                var origin = anchor.AbsolutePositionM(system, now);
                _screen.Clear();
                for (int p = 1; p < points.Count; p++)
                {
                    var a = origin + points[p - 1];
                    var b = origin + points[p];
                    if (camera.TryProjectSegment_m(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), out var sa, out var sb))
                        _screen.Add((sa, sb));
                }

                // Solid up to the first crossing: the coast to a transfer's window and the departure leg after it.
                bool ahead = i == 0 || view.Crossings.Count == 0 || view.Legs[i].From < view.Crossings[0].At;
                if (ahead)
                {
                    SDL.SetRenderDrawColor(rendererPtr, AheadColour.r, AheadColour.g, AheadColour.b, AheadColour.a);
                    foreach (var (a, b) in _screen)
                        DrawPrimitive.RenderLineClipped(rendererPtr, camera, a.X, a.Y, b.X, b.Y);
                }
                else
                {
                    SDL.SetRenderDrawColor(rendererPtr, NextColour.r, NextColour.g, NextColour.b, NextColour.a);
                    foreach (var (a, b) in PredictedTrajectoryGeometry.Dashes(_screen, PredictedTrajectoryGeometry.DashPx, PredictedTrajectoryGeometry.GapPx, camera.ViewPortSize.X, camera.ViewPortSize.Y))
                        DrawPrimitive.RenderLineClipped(rendererPtr, camera, a.X, a.Y, b.X, b.Y);
                }
            }

            DrawBurns(rendererPtr, camera, system, now);

            SDL.SetRenderDrawColor(rendererPtr, MarkerColour.r, MarkerColour.g, MarkerColour.b, MarkerColour.a);
            foreach (var crossing in view.Crossings)
            {
                if (crossing.At < now || system.GetEntity(crossing.AnchorId) is not { } anchor)
                    continue;
                var world = PredictedTrajectoryGeometry.CrossingWorldPoint(crossing, anchor.AbsolutePositionM(system, now));
                if (camera.IsPointBehindCamera(world))
                    continue;
                var c = camera.ViewCoordinate_m(world);
                DrawPrimitive.DrawEllipse(rendererPtr, c.X, c.Y, MarkerRadiusPx, MarkerRadiusPx);
                DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X - MarkerArmPx, c.Y - MarkerArmPx, c.X + MarkerArmPx, c.Y + MarkerArmPx);
                DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X - MarkerArmPx, c.Y + MarkerArmPx, c.X + MarkerArmPx, c.Y - MarkerArmPx);
            }
        }

        /// <summary>Each burn: its arc drawn three pixels wide over the line, and at its start an arrowhead along the thrust
        /// (a diamond when the direction is not known ahead, a mid-course correction).</summary>
        void DrawBurns(IntPtr rendererPtr, Camera camera, IClientSystem system, DateTime now)
        {
            SDL.SetRenderDrawColor(rendererPtr, BurnColour.r, BurnColour.g, BurnColour.b, BurnColour.a);
            foreach (var (anchorId, arc, point, direction) in _burns)
            {
                if (system.GetEntity(anchorId) is not { } anchor)
                    continue;
                var origin = anchor.AbsolutePositionM(system, now);
                for (int p = 1; p < arc.Count; p++)
                {
                    var a = origin + arc[p - 1];
                    var b = origin + arc[p];
                    if (!camera.TryProjectSegment_m(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), out var sa, out var sb))
                        continue;
                    for (int w = -1; w <= 1; w++)
                        DrawPrimitive.RenderLineClipped(rendererPtr, camera, sa.X + w, sa.Y, sb.X + w, sb.Y);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, sa.X, sa.Y - 1, sb.X, sb.Y - 1);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, sa.X, sa.Y + 1, sb.X, sb.Y + 1);
                }

                var world = origin + point;
                if (camera.IsPointBehindCamera(world))
                    continue;
                var c = camera.ViewCoordinate_m(world);
                // The thrust's way on screen: a short step along it, a hundredth of the distance to the parent.
                double step = Math.Max(1, 0.01 * point.Length());
                var ahead = camera.ViewCoordinate_m(world + direction * step);
                var centre = new Vector2(c.X, c.Y);
                if (direction.Length() > 0
                    && PredictedTrajectoryGeometry.Arrowhead(centre, new Vector2(ahead.X - c.X, ahead.Y - c.Y), BurnArrowPx, BurnArrowHalfWidthPx) is { } head)
                {
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, head.tip.X, head.tip.Y, head.left.X, head.left.Y);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, head.left.X, head.left.Y, head.right.X, head.right.Y);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, head.right.X, head.right.Y, head.tip.X, head.tip.Y);
                }
                else
                {
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X, c.Y - MarkerRadiusPx, c.X + MarkerRadiusPx, c.Y);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X + MarkerRadiusPx, c.Y, c.X, c.Y + MarkerRadiusPx);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X, c.Y + MarkerRadiusPx, c.X - MarkerRadiusPx, c.Y);
                    DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X - MarkerRadiusPx, c.Y, c.X, c.Y - MarkerRadiusPx);
                }
            }
        }
    }
}

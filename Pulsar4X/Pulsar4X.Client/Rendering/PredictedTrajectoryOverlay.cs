using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The selected ship's predicted trajectory across sphere-of-influence crossings, from its
    /// <see cref="PredictedTrajectoryView"/>: a solid line ahead of the ship along the conic it flies now (or will fly once
    /// it departs) to the first crossing, a ringed cross at each crossing, and a dashed line for each later leg. Drawn for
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

        // Ahead of the ship: light cyan. Later legs: amber dashes. Crossings: pale yellow.
        static readonly (byte r, byte g, byte b, byte a) AheadColour = (110, 220, 255, 210);
        static readonly (byte r, byte g, byte b, byte a) NextColour = (255, 175, 70, 200);
        static readonly (byte r, byte g, byte b, byte a) MarkerColour = (255, 240, 130, 235);
        const int MarkerRadiusPx = 6;
        const int MarkerArmPx = 4;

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

                if (i == 0)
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
    }
}

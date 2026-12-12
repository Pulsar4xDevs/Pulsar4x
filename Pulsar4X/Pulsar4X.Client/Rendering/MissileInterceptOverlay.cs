using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Faint overlay drawn on the system map while a missile is the selected (primary) entity:
    /// a line from the missile and one from its target to the predicted intercept point, a small diamond
    /// and a ghost of the target there, and the missile's target-relative velocity vector.
    /// Recomputed every frame from the replicated galaxy, so it follows the missile and target.
    /// </summary>
    internal sealed class MissileInterceptOverlay : IDrawData
    {
        readonly GlobalUIState _state;
        internal string SystemId { get; }

        Vector3 _missilePos, _targetPos, _relVelEnd;
        MissileInterceptOverlayResult _result;
        bool _hasTarget;
        Vector3 _targetVel;

        internal MissileInterceptOverlay(GlobalUIState state, string systemId)
        {
            _state = state;
            SystemId = systemId;
        }

        /// <summary>Absolute position and velocity; newtonian movers use their pushed current vector.</summary>
        static (Vector3 pos, Vector3 vel) State(EntitySnapshot e, IClientSystem system, DateTime now)
        {
            var (pos, vel) = e.GetAbsoluteState(system, now);
            if (e.GetView<NewtonMoveView>() is { } newton)
            {
                var (_, relVel) = e.GetRelativeState(now);
                var cur = new Vector3(newton.CurrentVectorMps.X, newton.CurrentVectorMps.Y, newton.CurrentVectorMps.Z);
                vel = vel - relVel + cur;
            }
            return (pos, vel);
        }

        void Recompute()
        {
            _hasTarget = false;
            _result = default;
            var primary = _state.PrimaryEntity;
            if (primary == null || primary.StarSystemId != SystemId)
                return;
            var galaxy = _state.GameClient?.Galaxy;
            var system = galaxy?.GetSystem(SystemId);
            var missile = system?.GetEntity(primary.Id);
            if (galaxy == null || system == null || missile == null)
                return;
            if (missile.GetView<ProjectileView>() is not { TargetId: >= 0 } projectile)
                return;
            var target = system.GetEntity(projectile.TargetId);
            if (target == null || target.Id == missile.Id)
                return;

            var now = galaxy.Time.GameDateTime;
            var (mp, mv) = State(missile, system, now);
            var (tp, tv) = State(target, system, now);
            _result = MissileInterceptOverlayMath.Compute(mp, mv, tp, tv);
            _missilePos = mp;
            _targetPos = tp;
            _targetVel = tv;
            _relVelEnd = mp + _result.TargetRelativeVelocity_mps * MissileInterceptOverlayMath.RelativeVelocitySeconds;
            _hasTarget = true;
        }

        public void OnPhysicsUpdate() { }

        public void OnFrameUpdate(Matrix matrix, Camera camera) => Recompute();

        static void Line(IntPtr r, Camera c, Vector3 a, Vector3 b)
        {
            var p0 = c.ViewCoordinate_m(a);
            var p1 = c.ViewCoordinate_m(b);
            DrawPrimitive.RenderLineClipped(r, c, p0.X, p0.Y, p1.X, p1.Y);
        }

        public void Draw(IntPtr rendererPtr, Camera camera)
        {
            Recompute();
            if (!_hasTarget)
                return;

            SDL.SetRenderDrawBlendMode(rendererPtr, SDL.BlendMode.Blend);

            // Target-relative velocity: soft green-teal, one second of travel. Distinct from the
            // SOI-relative cyan heading line and the purple thrust line.
            if (_result.HasRelativeVelocity)
            {
                SDL.SetRenderDrawColor(rendererPtr, 120, 230, 160, 120);
                Line(rendererPtr, camera, _missilePos, _relVelEnd);
            }

            if (!_result.HasIntercept)
                return;

            var ip = _result.InterceptPosition_m;
            // Lines to the predicted intercept point: faint warm white.
            SDL.SetRenderDrawColor(rendererPtr, 255, 230, 170, 90);
            Line(rendererPtr, camera, _missilePos, ip);
            Line(rendererPtr, camera, _targetPos, ip);

            var c = camera.ViewCoordinate_m(ip);
            const int d = 6;
            // Small diamond marker.
            SDL.SetRenderDrawColor(rendererPtr, 255, 230, 170, 140);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X, c.Y - d, c.X + d, c.Y);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X + d, c.Y, c.X, c.Y + d);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X, c.Y + d, c.X - d, c.Y);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, c.X - d, c.Y, c.X, c.Y - d);

            // Ghost of the target: a faint ship-chevron outline where the target will be, pointing along
            // its velocity (screen space; world y is flipped on screen).
            double sx = _targetVel.X, sy = -_targetVel.Y;
            double len = Math.Sqrt(sx * sx + sy * sy);
            double fx = 0, fy = -1; // default: pointing up
            if (len > 1e-9 && double.IsFinite(len)) { fx = sx / len; fy = sy / len; }
            double px = -fy, py = fx;
            (double x, double y) P(double along, double side) => (c.X + fx * along + px * side, c.Y + fy * along + py * side);
            var nose = P(9, 0);
            var right = P(-7, 7);
            var notch = P(-3, 0);
            var left = P(-7, -7);
            SDL.SetRenderDrawColor(rendererPtr, 200, 210, 255, 110);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, nose.x, nose.y, right.x, right.y);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, right.x, right.y, notch.x, notch.y);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, notch.x, notch.y, left.x, left.y);
            DrawPrimitive.RenderLineClipped(rendererPtr, camera, left.x, left.y, nose.x, nose.y);
        }
    }
}

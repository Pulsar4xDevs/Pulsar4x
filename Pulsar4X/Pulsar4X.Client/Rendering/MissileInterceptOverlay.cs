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
    ///
    /// Everything is worked out in the missile's and target's shared orbit-parent frame (e.g. Ceres), and the
    /// predicted point is anchored at that parent's <em>current</em> absolute position. The map draws each orbit
    /// around where its parent is now, so using absolute (heliocentric) velocities would carry the ghost along the
    /// parent's own orbit (Ceres moves ~18 km/s around Sol) and put it far off the drawn orbit line.
    /// </summary>
    internal sealed class MissileInterceptOverlay : IDrawData
    {
        readonly GlobalUIState _state;
        internal string SystemId { get; }

        Vector3 _missilePos, _targetPos, _relVelEnd, _ghostVel;
        MissileInterceptOverlayResult _result;
        bool _hasTarget;

        internal MissileInterceptOverlay(GlobalUIState state, string systemId)
        {
            _state = state;
            SystemId = systemId;
        }

        static int? ParentId(EntitySnapshot e) => e.GetView<NewtonMoveView>()?.SoiParentId
              ?? e.GetView<NewtonSimpleMoveView>()?.SoiParentId
              ?? e.GetView<OrbitView>()?.ParentId
              ?? e.GetView<PositionView>()?.ParentId;

        /// <summary>The orbit the map draws for this entity: the newtonian trajectory while thrusting, else its orbit.</summary>
        static OrbitView? DrawnOrbit(EntitySnapshot e)
            => e.GetView<NewtonMoveView>()?.Trajectory
               ?? e.GetView<NewtonSimpleMoveView>()?.CurrentTrajectory
               ?? e.GetView<OrbitView>();

        /// <summary>Parent-relative position and velocity now.</summary>
        internal static (Vector3 pos, Vector3 vel) RelativeStateOf(EntitySnapshot e, DateTime now) => RelativeState(e, now);

        static (Vector3 pos, Vector3 vel) RelativeState(EntitySnapshot e, DateTime now)
        {
            Vector3 pos, vel;
            var drawn = DrawnOrbit(e);
            if (drawn != null && drawn.StandardGravParameter > 0)
            {
                var s = OrbitalMath.GetStateVectors(drawn.ToKeplerElements(), now);
                (pos, vel) = (s.position, new Vector3(s.velocity.X, s.velocity.Y, 0));
            }
            else
                (pos, vel) = e.GetRelativeState(now);
            if (e.GetView<NewtonMoveView>() is { } newton)
                vel = new Vector3(newton.CurrentVectorMps.X, newton.CurrentVectorMps.Y, newton.CurrentVectorMps.Z);
            return (pos, vel);
        }

        /// <summary>Where the entity will be relative to its parent at <paramref name="at"/>, and its parent-relative velocity then.</summary>
        internal static (Vector3 pos, Vector3 vel) RelativeStateAt(EntitySnapshot e, DateTime now, DateTime at)
        {
            var orbit = DrawnOrbit(e);
            if (orbit != null && orbit.StandardGravParameter > 0)
            {
                var s = OrbitalMath.GetStateVectors(orbit.ToKeplerElements(), at);
                return (s.position, new Vector3(s.velocity.X, s.velocity.Y, 0));
            }
            var (pos, vel) = RelativeState(e, now);
            return (pos + vel * (at - now).TotalSeconds, vel);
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

            var now = MapDisplayClock.Shared.Now(galaxy.Time);
            _missilePos = missile.AbsolutePositionM(system, now);
            _targetPos = target.AbsolutePositionM(system, now);

            int? mp = ParentId(missile), tp = ParentId(target);
            bool sharedParent = mp != null && mp == tp && system.GetEntity(mp.Value) is not null;

            Vector3 missileP, missileV, targetP, targetV, anchor;
            if (sharedParent)
            {
                // Shared parent frame: positions/velocities relative to the parent, anchored at the parent's current spot.
                (missileP, missileV) = RelativeState(missile, now);
                (targetP, targetV) = RelativeState(target, now);
                anchor = system.GetEntity(mp!.Value)!.AbsolutePositionM(system, now);
            }
            else
            {
                (missileP, missileV) = missile.GetAbsoluteState(system, now);
                if (missile.GetView<NewtonMoveView>() is { } mn)
                {
                    var (_, rel) = missile.GetRelativeState(now);
                    missileV = missileV - rel + new Vector3(mn.CurrentVectorMps.X, mn.CurrentVectorMps.Y, mn.CurrentVectorMps.Z);
                }
                (targetP, targetV) = target.GetAbsoluteState(system, now);
                anchor = Vector3.Zero;
            }

            _result = MissileInterceptOverlayMath.Compute(missileP, missileV, targetP, targetV);
            _relVelEnd = _missilePos + _result.TargetRelativeVelocity_mps * MissileInterceptOverlayMath.RelativeVelocitySeconds;
            _ghostVel = targetV;

            if (_result.HasIntercept)
            {
                Vector3 ghostRel;
                if (sharedParent)
                {
                    // Follow the target's actual orbit, so the ghost sits on the drawn orbit line.
                    var at = now + TimeSpan.FromSeconds(_result.TimeToGo_s);
                    (ghostRel, _ghostVel) = RelativeStateAt(target, now, at);
                }
                else if (tp is int targetParent && system.GetEntity(targetParent) is { } tpar)
                {
                    // Different parents: t_go from absolute states, but the ghost still sits on the target's
                    // own orbit around its parent, anchored at that parent's current position.
                    var at = now + TimeSpan.FromSeconds(_result.TimeToGo_s);
                    (ghostRel, _ghostVel) = RelativeStateAt(target, now, at);
                    anchor = tpar.AbsolutePositionM(system, now);
                }
                else
                {
                    ghostRel = _result.InterceptPosition_m;
                }
                var ghostAbs = anchor + ghostRel;
                _result = new MissileInterceptOverlayResult
                {
                    TargetRelativeVelocity_mps = _result.TargetRelativeVelocity_mps,
                    HasRelativeVelocity = _result.HasRelativeVelocity,
                    HasIntercept = true,
                    TimeToGo_s = _result.TimeToGo_s,
                    InterceptPosition_m = ghostAbs,
                    MissilePositionAtIntercept_m = _result.MissilePositionAtIntercept_m,
                    MissDistance_m = _result.MissDistance_m,
                };
            }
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
            // its parent-relative velocity then (screen space; world y is flipped on screen).
            double sx = _ghostVel.X, sy = -_ghostVel.Y;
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

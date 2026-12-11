using System;
using System.Collections.Generic;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Turns a missile detonation into <see cref="DamageEvent"/>s on the target and resolves them through
    /// <see cref="Game.Damage"/>, as <see cref="BeamWeaponProcessor"/> does for a beam. Then publishes one game event:
    /// destroyed, hit, or missed when nothing reached the ship.
    /// </summary>
    public sealed class DamageMissileImpactSink : IMissileImpactSink
    {
        readonly Game _game;

        public DamageMissileImpactSink(Game game)
        {
            _game = game;
        }

        public void OnMissileDetonation(MissileDetonationResult result)
        {
            if (!_game.GlobalManager.TryGetGlobalEntityById(result.TargetEntityId, out var target) || !target.IsValid)
                return;

            double targetRadius = target.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
            var facing = ShipFacing.GetFacing(target, result.DetonationTime);
            var events = ToDamageEvents(result, facing, targetRadius);

            Entity? attacker = _game.GlobalManager.TryGetGlobalEntityById(result.LaunchedByEntityId, out var launcher) && launcher.IsValid
                ? launcher
                : null;
            var applied = events.Count > 0 ? _game.Damage.ResolveAndApply(target, events, attacker) : null;

            EventType type;
            string message;
            if (applied != null && applied.ShipDestroyed)
            {
                type = EventType.TargetDestroyed;
                message = "Target has been destroyed";
            }
            else if (applied != null && applied.ComponentsDamaged > 0)
            {
                type = EventType.TargetHit;
                message = $"Missile hit ({result.Trigger}): {applied.ComponentsDamaged} components damaged, {applied.ComponentsDestroyed} destroyed";
            }
            else
            {
                type = EventType.TargetMissed;
                message = $"Missile detonated ({result.Trigger}) {result.MissDistance_m:0.#} m from target, no damage";
            }

            _game.Events.Publish(
                Event.Create(
                    type,
                    result.DetonationTime,
                    message,
                    result.FactionId,
                    result.SystemId,
                    result.TargetEntityId,
                    new List<int> { result.FactionId, result.TargetFactionId }));
        }

        /// <summary>
        /// The hits a detonation puts on a target of radius <paramref name="targetRadius_m"/>, in the ship frame of
        /// <paramref name="facing"/>, for every missile in the salvo:
        /// the body on a contact burst; each blast whose reach (<see cref="MissileBlastImpact.Radius_m"/>) gets to the
        /// hull, with the standoff from the burst to the hull; and one <see cref="KineticHit"/> per fragment or jet
        /// whose straight line from the burst passes through the target sphere. Fragments that miss are left out:
        /// an engine re-aims a line that misses the ship, so it must only get the ones that hit.
        /// </summary>
        public static List<DamageEvent> ToDamageEvents(MissileDetonationResult result, ShipFacing facing, double targetRadius_m)
        {
            var one = new List<DamageEvent>();
            string source = result.LaunchedByEntityId.ToString();
            Vector3 offset = result.DetonationOffset_m;

            if (result.Body != null)
                one.Add(Kinetic(result.Body, facing, offset, source));

            double standoff = Math.Max(0, offset.Length() - targetRadius_m);
            foreach (var blast in result.Blasts)
            {
                if (standoff > blast.Radius_m)
                    continue;
                Vector3 toCentre = offset.Length() > 0 ? -offset : result.RelativeVelocity_ms;
                one.Add(new BlastHit(Geometry(facing, offset, toCentre), blast.Energy_J, standoff, source));
            }

            foreach (var projectile in result.Fragments)
                AddIfItHits(one, projectile, facing, offset, targetRadius_m, source);
            foreach (var jet in result.ShapedJets)
                AddIfItHits(one, jet, facing, offset, targetRadius_m, source);

            var all = new List<DamageEvent>(one.Count * Math.Max(1, result.MissileCount));
            for (int i = 0; i < Math.Max(1, result.MissileCount); i++)
                all.AddRange(one);
            return all;
        }

        /// <summary>
        /// True when a straight line from <paramref name="offset"/> (relative to the target centre) along
        /// <paramref name="travel"/> passes within <paramref name="radius"/> of the centre ahead of it, or starts inside.
        /// </summary>
        public static bool LineHitsSphere(Vector3 offset, Vector3 travel, double radius)
        {
            if (radius <= 0)
                return false;
            if (offset.Length() <= radius)
                return true;
            double speed = travel.Length();
            if (speed <= 0)
                return false;
            Vector3 dir = travel / speed;
            double along = -Vector3.Dot(offset, dir);
            return along > 0 && (offset + dir * along).Length() <= radius;
        }

        static void AddIfItHits(List<DamageEvent> events, MissileKineticImpact projectile, ShipFacing facing, Vector3 offset, double targetRadius_m, string source)
        {
            if (!LineHitsSphere(offset, projectile.RelativeVelocity_ms, targetRadius_m))
                return;
            var hit = Kinetic(projectile, facing, offset, source);
            for (int i = 0; i < projectile.Count; i++)
                events.Add(hit);
        }

        static KineticHit Kinetic(MissileKineticImpact projectile, ShipFacing facing, Vector3 offset, string source)
        {
            // The map is 2D, so the line is flattened; the speed keeps its Z so the energy is whole.
            Vector3 v = projectile.RelativeVelocity_ms;
            var velocity = facing.ToShipFrame(v) with { Z = v.Z };
            return new KineticHit(Geometry(facing, offset, v), projectile.Mass_kg, velocity, null, projectile.Radius_m, source);
        }

        /// <summary>A line from the burst along <paramref name="travel"/>, ship frame. With no flat direction, a hit aimed at the centre.</summary>
        static ImpactGeometry Geometry(ShipFacing facing, Vector3 offset, Vector3 travel)
        {
            var dir = facing.ToShipFrame(travel).Normalized();
            if (dir == Vec3d.Zero)
                return facing.ImpactFrom(-offset);
            return new ImpactGeometry(null, facing.ToShipFrame(offset), dir);
        }
    }
}

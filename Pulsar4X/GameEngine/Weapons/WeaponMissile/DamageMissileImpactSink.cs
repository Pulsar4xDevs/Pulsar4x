using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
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
            Entity? attacker = _game.GlobalManager.TryGetGlobalEntityById(result.LaunchedByEntityId, out var launcher) && launcher.IsValid
                ? launcher
                : null;

            if (_game.GlobalManager.TryGetGlobalEntityById(result.TargetEntityId, out var target) && target.IsValid)
            {
                double targetRadius = target.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
                var facing = ShipFacing.GetFacing(target, result.DetonationTime);
                var events = ToDamageEvents(result, facing, targetRadius);
                var applied = events.Count > 0 ? _game.Damage.ResolveAndApply(target, events, attacker, Source(result)) : null;
                Publish(result, target, applied, true);
                Report(result, target, applied, true);
            }

            // Laser rods aimed at other ships near the burst.
            var others = new List<int>();
            foreach (var rod in result.LaserRods)
            {
                if (rod.TargetEntityId != result.TargetEntityId && !others.Contains(rod.TargetEntityId))
                    others.Add(rod.TargetEntityId);
            }
            foreach (int id in others)
            {
                if (!_game.GlobalManager.TryGetGlobalEntityById(id, out var other) || !other.IsValid)
                    continue;
                var facing = ShipFacing.GetFacing(other, result.DetonationTime);
                var events = LaserEvents(result, id, facing);
                var applied = events.Count > 0 ? _game.Damage.ResolveAndApply(other, events, attacker, Source(result)) : null;
                Publish(result, other, applied, false);
                Report(result, other, applied, false);
            }
        }

        /// <summary>What hit the ship, as its own log names it.</summary>
        static string Source(MissileDetonationResult result) => result.MissileCount > 1 ? "missiles" : "a missile";

        /// <summary>The missile tells the ship that launched it what the burst did to <paramref name="target"/>.</summary>
        void Report(MissileDetonationResult result, Entity target, DamageApplication? applied, bool isTheTarget)
        {
            if (!_game.GlobalManager.TryGetGlobalEntityById(result.MissileEntityId, out var missile) || !missile.IsValid)
                return;
            string? outcome = ShipCombatLog.DetonationOutcome(ShipCombatLog.TargetNameForLauncher(missile, target),
                result.Trigger.ToString(), result.MissDistance_m, applied, isTheTarget);
            if (outcome != null)
                ShipCombatLog.NoteMissileReport(missile, outcome, result.DetonationTime);
        }

        void Publish(MissileDetonationResult result, Entity target, DamageApplication? applied, bool isTheTarget)
        {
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
            else if (isTheTarget)
            {
                type = EventType.TargetMissed;
                message = $"Missile detonated ({result.Trigger}) {result.MissDistance_m:0.#} m from target, no damage";
            }
            else
            {
                return; // a bystander that took nothing is not news
            }

            _game.Events.Publish(
                Event.Create(
                    type,
                    result.DetonationTime,
                    message,
                    result.FactionId,
                    result.SystemId,
                    target.Id,
                    new List<int> { result.FactionId, target.FactionOwnerID }));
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
            AddLaserRods(one, result, result.TargetEntityId, facing);

            var all = new List<DamageEvent>(one.Count * Math.Max(1, result.MissileCount));
            for (int i = 0; i < Math.Max(1, result.MissileCount); i++)
                all.AddRange(one);
            return all;
        }

        /// <summary>
        /// The laser rods of a detonation aimed at ship <paramref name="targetEntityId"/>, as one <see cref="BeamHit"/>
        /// each in that ship's frame, for every missile in the salvo. Used for ships other than the target; the
        /// target's rods are part of <see cref="ToDamageEvents"/>.
        /// </summary>
        public static List<DamageEvent> LaserEvents(MissileDetonationResult result, int targetEntityId, ShipFacing facing)
        {
            var one = new List<DamageEvent>();
            AddLaserRods(one, result, targetEntityId, facing);
            var all = new List<DamageEvent>(one.Count * Math.Max(1, result.MissileCount));
            for (int i = 0; i < Math.Max(1, result.MissileCount); i++)
                all.AddRange(one);
            return all;
        }

        /// <summary>
        /// A rod is a beam along the line from the burst to the ship's centre, like a <see cref="BeamWeaponProcessor"/>
        /// hit, with the energy that lands and the spot cut to the ship's size.
        /// </summary>
        static void AddLaserRods(List<DamageEvent> events, MissileDetonationResult result, int targetEntityId, ShipFacing facing)
        {
            string source = result.LaunchedByEntityId.ToString();
            foreach (var rod in result.LaserRods)
            {
                if (rod.TargetEntityId != targetEntityId || rod.Energy_J <= 0)
                    continue;
                double radius = Math.Max(0, rod.Offset_m.Length() - rod.Standoff_m);
                events.Add(new BeamHit(
                    facing.ImpactFrom(rod.Direction),
                    rod.Energy_J,
                    rod.Duration_s,
                    rod.Wavelength_nm,
                    Math.Min(rod.SpotRadius_m, radius > 0 ? radius : rod.SpotRadius_m),
                    source));
            }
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

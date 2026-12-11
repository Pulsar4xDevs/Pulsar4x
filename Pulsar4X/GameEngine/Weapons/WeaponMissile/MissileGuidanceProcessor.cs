using System;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Each run, for every missile: check the straight line between the last position sample and this one for a
    /// detonation (closest approach and fuzes), then step the guidance phase and the facing.
    /// </summary>
    public class MissileGuidanceProcessor : IHotloopProcessor
    {
        public TimeSpan RunFrequency { get; } = TimeSpan.FromSeconds(5);
        public TimeSpan FirstRunOffset { get; } = TimeSpan.FromSeconds(0);
        public Type GetParameterType { get; } = typeof(MissileGuidanceDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            if (entity.IsValid && entity.TryGetDataBlob<MissileGuidanceDB>(out var db))
                Update(entity, db);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var dbs = manager.GetAllDataBlobsOfType<MissileGuidanceDB>().ToList();
            foreach (var db in dbs)
            {
                var entity = db.OwningEntity;
                if (entity != null && entity.IsValid)
                    Update(entity, db);
            }
            return dbs.Count;
        }

        static void Update(Entity missile, MissileGuidanceDB db)
        {
            DateTime now = missile.StarSysDateTime;
            var game = missile.Manager.Game;

            if (!missile.Manager.TryGetGlobalEntityById(db.TargetId, out var target) || !target.IsValid
                || !target.TryGetDataBlob<PositionDB>(out var targetPosDB))
            {
                missile.Destroy(); // nothing left to fly at
                return;
            }

            Vector3 missilePos = missile.GetDataBlob<PositionDB>().AbsolutePosition;
            Vector3 targetPos = targetPosDB.AbsolutePosition;

            if (db.HasSample)
            {
                double dt = (now - db.LastSampleTime).TotalSeconds;
                if (dt > 0 && TryDetonate(missile, target, db, missilePos, targetPos, dt, game))
                    return;
            }

            if ((now - db.LaunchTime).TotalSeconds >= db.MaxFlightTime_s)
            {
                missile.Destroy(); // self-destruct, nothing delivered
                return;
            }

            // Relative velocity from the position samples: the same straight line the fuze check uses, and free of
            // the mixed frames MoveMath returns for orbiting vs thrusting entities.
            Vector3 relPos = missilePos - targetPos;
            Vector3 relVel = Vector3.Zero;
            double sampleDt = (now - db.LastSampleTime).TotalSeconds;
            if (db.HasSample && sampleDt > 0)
                relVel = (relPos - (db.LastMissilePosition_m - db.LastTargetPosition_m)) / sampleDt;

            Vector3 burn = Vector3.Zero;
            if (missile.TryGetDataBlob<NewtonMoveDB>(out var moveDB))
                burn = moveDB.ManuverDeltaV;
            bool burning = burn.Length() > 0;

            double dvUsed = 0;
            if (missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDB))
                dvUsed = db.StartDeltaV_ms - thrustDB.DeltaV;

            var input = new MissileGuidanceInput(db.Phase, dvUsed, db.BoostDeltaV_ms, burning, relPos.Length(),
                MissileGuidance.ClosingSpeed_ms(relPos, relVel), db.TerminalRange_m, db.TerminalTimeToGo_s);
            var next = MissileGuidance.NextPhase(input);

            if (next == MissileGuidancePhase.Terminal && db.Phase != MissileGuidancePhase.Terminal)
            {
                var cmd = ThrustToTargetCmd.CreateCommand(missile.FactionOwnerID, missile, now, target);
                game.OrderHandler.HandleOrder(cmd);
            }

            db.Phase = next;
            db.Facing = MissileGuidance.Facing(burn, relVel, db.Facing);
            db.HasSample = true;
            db.LastSampleTime = now;
            db.LastMissilePosition_m = missilePos;
            db.LastTargetPosition_m = targetPos;
        }

        /// <summary>Runs the closest-approach solver over the last interval; on a detonation hands the result to the sink and removes the missile.</summary>
        static bool TryDetonate(Entity missile, Entity target, MissileGuidanceDB db, Vector3 missilePos, Vector3 targetPos, double dt, Game game)
        {
            Vector3 r0 = db.LastMissilePosition_m - db.LastTargetPosition_m;
            Vector3 r1 = missilePos - targetPos;
            Vector3 v = (r1 - r0) / dt;

            double targetRadius = target.TryGetDataBlob<MassVolumeDB>(out var tmv) ? tmv.RadiusInM : 0;
            double timerRemaining = db.FuzeTimer_s - (db.LastSampleTime - db.LaunchTime).TotalSeconds;
            var fuze = new MissileFuze(targetRadius + db.BodyRadius_m, db.ProximityRadius_m, timerRemaining);

            var ca = MissileClosestApproach.Solve(r0, v, dt, fuze);
            if (!ca.Detonates)
                return false;

            double f = ca.DetonationTime_s / dt;
            Vector3 point = db.LastMissilePosition_m + (missilePos - db.LastMissilePosition_m) * f;
            DateTime when = db.LastSampleTime + TimeSpan.FromSeconds(ca.DetonationTime_s);

            double mass = missile.TryGetDataBlob<MassVolumeDB>(out var mmv) ? mmv.MassTotal : 0;
            int count = missile.TryGetDataBlob<ProjectileInfoDB>(out var info) ? info.Count : 1;

            var result = MissileImpactBuilder.Build(new MissileDetonationContext
            {
                MissileEntityId = missile.Id,
                TargetEntityId = target.Id,
                LaunchedByEntityId = db.LaunchedById,
                FactionId = missile.FactionOwnerID,
                TargetFactionId = target.FactionOwnerID,
                SystemId = missile.Manager.ManagerID,
                MissileCount = count,
                Trigger = ca.Trigger,
                DetonationTime = when,
                MissDistance_m = ca.DetonationDistance_m,
                DetonationPoint_m = point,
                DetonationOffset_m = r0 + v * ca.DetonationTime_s,
                RelativeVelocity_ms = v,
                Facing = db.Facing,
                MissileMass_kg = mass,
                MissileRadius_m = db.BodyRadius_m,
                MissileLength_m = db.BodyLength_m,
                Warheads = db.Warheads,
                Seed = MissileImpactBuilder.MakeSeed(missile.Id, when.Ticks),
            });

            MissileImpactSinks.For(game).OnMissileDetonation(result);
            missile.Destroy();
            return true;
        }
    }
}

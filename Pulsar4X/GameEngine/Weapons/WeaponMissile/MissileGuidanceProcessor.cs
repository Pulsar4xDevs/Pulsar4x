using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Each run, for every missile: check the straight line between the last position sample and this one for a
    /// detonation (closest approach and fuzes, on true positions), update its estimate of the target from its seeker or
    /// data link (<see cref="MissileGuidanceSources"/>), then step the guidance phase and the facing on that estimate.
    /// A guided missile in Terminal with no fix for <see cref="MissileGuidanceSources.ReacquireWindow_s"/> has lost its
    /// target and self-destructs.
    /// </summary>
    public class MissileGuidanceProcessor : IFullRateHotloopProcessor
    {
        /// <summary>
        /// One second, the Newtonian movement step. The fuze checks a straight line between two samples; the terminal
        /// burn steers every one to five seconds, and over a five second sample its corrections bent the path off that
        /// line by more than the 50 m proximity radius, so a missile that passed within metres did not detonate.
        /// </summary>
        public TimeSpan RunFrequency { get; } = TimeSpan.FromSeconds(1);
        public TimeSpan FirstRunOffset { get; } = TimeSpan.FromSeconds(0);
        public Type GetParameterType { get; } = typeof(MissileGuidanceDB);

        public void Init(Game game) { }

        readonly record struct BodyGroundTick(BodyOrientation.Turn Turn, Vector3 InertialSpin);

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            Dictionary<Entity, BodyGroundTick>? groundTicks = null;
            if (entity.IsValid && entity.TryGetDataBlob<MissileGuidanceDB>(out var db))
                Update(entity, db, ref groundTicks);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var dbs = manager.GetAllDataBlobsOfType<MissileGuidanceDB>().ToList();
            Dictionary<Entity, BodyGroundTick>? groundTicks = null;
            foreach (var db in dbs)
            {
                var entity = db.OwningEntity;
                if (entity != null && entity.IsValid)
                    Update(entity, db, ref groundTicks);
            }
            return dbs.Count;
        }

        static void Update(Entity missile, MissileGuidanceDB db, ref Dictionary<Entity, BodyGroundTick>? groundTicks)
        {
            DateTime now = missile.StarSysDateTime;
            var game = missile.Manager.Game;

            // Factions look for the missiles in flight once per tick, then point defence fires once per tick, before
            // any missile of the tick can detonate.
            Pulsar4X.Sensors.MissileContacts.Update(missile.Manager, now);
            PointDefenceProcessor.Engage(missile.Manager, now);
            if (!missile.IsValid)
                return; // shot down

            if (!missile.Manager.TryGetGlobalEntityById(db.TargetId, out var target) || !target.IsValid
                || !target.TryGetDataBlob<PositionDB>(out var targetPosDB))
            {
                if (db.TargetClass == MissileTargetClass.Missile && Retarget(missile, db, now, game))
                    return;
                ShipCombatLog.NoteMissileReport(missile, "lost its target and self-destructed.", now);
                missile.Destroy(); // nothing left to fly at
                return;
            }

            // A ground attack missile at a colony flies by its own guidance (GroundAttackGuidance).
            if (db.GroundAttack && GroundStrike.IsGroundTarget(target))
            {
                FlyGroundAttack(missile, db, target, now, game, ref groundTicks);
                return;
            }

            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 missilePos = positionDB.AbsolutePosition;
            Vector3 targetPos = targetPosDB.AbsolutePosition;

            if (db.HasSample)
            {
                double dt = (now - db.LastSampleTime).TotalSeconds;
                if (dt > 0 && TryDetonate(missile, target, db, missilePos, targetPos, dt, game))
                    return;
            }

            if ((now - db.LaunchTime).TotalSeconds >= db.MaxFlightTime_s)
            {
                ShipCombatLog.NoteMissileReport(missile,
                    $"reached its flight time limit and self-destructed short of {ShipCombatLog.TargetNameForLauncher(missile, target)}.", now);
                missile.Destroy(); // self-destruct, nothing delivered
                return;
            }

            // The estimate: from the seeker, else the data link, else coasting on the last one.
            var source = MissileGuidanceSources.Update(missile, db, target, now);
            if (db.SteersOnEstimate && db.IsGuided && db.Phase == MissileGuidancePhase.Terminal && source == MissileGuidanceSource.None)
            {
                DateTime since = db.HasHadFix && db.LastFixTime > db.TerminalSince ? db.LastFixTime : db.TerminalSince;
                if ((now - since).TotalSeconds > MissileGuidanceSources.ReacquireWindow_s)
                {
                    ShipCombatLog.NoteMissileReport(missile, $"lost track of {ShipCombatLog.TargetNameForLauncher(missile, target)} and self-destructed.", now);
                    missile.Destroy();
                    return;
                }
            }

            // Steering runs on where the missile thinks the target is (its true position for a missile without an
            // estimate). Relative velocity from the position samples: free of the mixed frames MoveMath returns for
            // orbiting vs thrusting entities.
            Vector3 aimPos = db.AimPosition(missile, target, now);
            Vector3 lastAim = db.SteersOnEstimate ? db.LastAimPosition_m : db.LastTargetPosition_m;
            Vector3 relPos = missilePos - aimPos;
            Vector3 relVel = Vector3.Zero;
            double sampleDt = (now - db.LastSampleTime).TotalSeconds;
            if (db.HasSample && sampleDt > 0)
                relVel = (relPos - (db.LastMissilePosition_m - lastAim)) / sampleDt;

            Vector3 burn = Vector3.Zero;
            if (missile.TryGetDataBlob<NewtonMoveDB>(out var moveDB))
                burn = moveDB.ManuverDeltaV;
            bool burning = burn.Length() > 0;

            // The drive plume (the engine's SensorSignatureAtb) is on the profile only while the engine burns; a coasting
            // missile shows only the sunlight off its body (set at launch and hourly).
            if (missile.TryGetDataBlob<Pulsar4X.Sensors.SensorProfileDB>(out var profile))
            {
                if (!burning)
                    profile.EmittedEMSpectra.Clear();
                else if (profile.EmittedEMSpectra.Count == 0)
                    Pulsar4X.Sensors.SensorProfileTools.SetProfileDB(missile);
            }

            // Past the target: in Terminal since the last sample, its ThrustToTarget done (no burn, no order left) and
            // the range opening. Nothing steers it back, so it would coast on until MaxFlightTime_s (12 h), a live
            // entity and a map trajectory the whole time. It self-destructs, as at the flight time limit.
            // Out of propellant it cannot turn back whatever its queue says (ThrustToTargetCmd ends at its next steering
            // update, up to 5 s later), so an empty tank with the range opening is a miss as well.
            bool ordersLeft = missile.TryGetDataBlob<ActionQueueDB>(out var queue) && queue.ActionList.Count > 0;
            bool outOfPropellant = missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var tank) && tank.DeltaV <= ThrustToTargetCmd.MinDeltaV_ms;
            if (db.Phase == MissileGuidancePhase.Terminal && db.HasSample && sampleDt > 0 && !burning && (!ordersLeft || outOfPropellant)
                && MissileGuidance.ClosingSpeed_ms(relPos, relVel) < 0)
            {
                ShipCombatLog.NoteMissileReport(missile, $"missed {ShipCombatLog.TargetNameForLauncher(missile, target)} and self-destructed.", now);
                missile.Destroy();
                return;
            }

            double dvUsed = 0;
            if (missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustDB))
                dvUsed = db.StartDeltaV_ms - thrustDB.DeltaV;

            var input = new MissileGuidanceInput(db.Phase, dvUsed, db.BoostDeltaV_ms, burning, relPos.Length(),
                MissileGuidance.ClosingSpeed_ms(relPos, relVel), db.TerminalRange_m, db.TerminalTimeToGo_s);
            var next = MissileGuidance.NextPhase(input);

            if (next == MissileGuidancePhase.Terminal && db.Phase != MissileGuidancePhase.Terminal)
            {
                db.TerminalSince = now;
                var cmd = ThrustToTargetCmd.CreateCommand(missile.FactionOwnerID, missile, now, target);
                game.OrderHandler.HandleOrder(cmd);
            }

            db.Phase = next;
            db.Facing = MissileGuidance.Facing(burn, relVel, db.Facing);
            db.HasSample = true;
            db.LastSampleTime = now;
            db.LastMissilePosition_m = missilePos;
            db.LastTargetPosition_m = targetPos;
            db.LastAimPosition_m = aimPos;
        }

        /// <summary>
        /// A ground attack missile at <paramref name="colony"/> (<see cref="GroundAttackGuidance"/>), each second:
        /// <list type="bullet">
        /// <item>At the top of the air (the ground on an airless body) its path is carried on down on its curved fall: within
        /// <see cref="GroundAttackGuidance.HitRadiusM"/> of the colony it strikes it on contact (the sink then flies it through the
        /// air, braking with any fuel left), else it comes down on open ground and reports how far off.</item>
        /// <item>Braking: it burns against its path, tilted by the course correction it predicts each second, until it would come into
        /// the air at the speed its design brakes to (<see cref="GroundAttackGuidance.BrakeToMsFor"/>; never the terminal reserve); then
        /// the reserve corrects, each second. A missile that does not brake starts those corrections
        /// <see cref="GroundAttackGuidance.TerminalLeadS"/> before the air.</item>
        /// <item>Else it starts braking when <see cref="GroundAttackGuidance.BrakeNow"/> says so, or, every
        /// <see cref="GroundAttackGuidance.CourseCheckS"/> while not burning, burns the course correction.</item>
        /// </list>
        /// Launched to burn later (<see cref="MissileGuidanceDB.BurnAt"/>), it only coasts until then, and then burns its de-orbit burn.
        /// It self-destructs at its flight time limit, or when it no longer flies about the colony's body.
        /// </summary>
        static void FlyGroundAttack(Entity missile, MissileGuidanceDB db, Entity colony, DateTime now, Game game, ref Dictionary<Entity, BodyGroundTick>? groundTicks)
        {
            var body = GroundStrike.BodyOf(colony);
            string name = ShipCombatLog.TargetNameForLauncher(missile, colony);
            if (body == null || !body.IsValid || !missile.TryGetDataBlob<NewtonMoveDB>(out var move) || move.SOIParent != body
                || !body.TryGetDataBlob<MassVolumeDB>(out var bodyMv) || !colony.TryGetDataBlob<PositionDB>(out var colonyPos))
            {
                ShipCombatLog.NoteMissileReport(missile, $"lost its way to {name} and self-destructed.", now);
                missile.Destroy();
                return;
            }
            if ((now - db.LaunchTime).TotalSeconds >= db.MaxFlightTime_s)
            {
                ShipCombatLog.NoteMissileReport(missile, $"reached its flight time limit and self-destructed short of {name}.", now);
                missile.Destroy();
                return;
            }

            if (!body.TryGetDataBlob<PositionDB>(out var bodyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 bodyPos = bodyPositionDB.AbsolutePosition;
            if (!missile.TryGetDataBlob<PositionDB>(out var missilePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 missilePos = missilePositionDB.AbsolutePosition;
            Vector3 p = missilePos - bodyPos, v = move.CurrentVector_ms;
            // Reuse one body turn and inertial spin per body per tick across all ground-attack missiles aimed at it.
            groundTicks ??= new();
            if (!groundTicks.TryGetValue(body, out var bodyTick))
            {
                var turn = BodyOrientation.TurnAt(body, now);
                bodyTick = new BodyGroundTick(turn, BodyOrientation.InertialSpin(body, now, turn));
                groundTicks[body] = bodyTick;
            }
            // The site at this second: the colony's position is only moved with the orbits, every few minutes.
            Vector3? siteRel = colony.TryGetDataBlob<GroundCombat.GroundBattleDB>(out var battle)
                ? bodyTick.Turn.SiteUp(battle.Site.LatitudeDeg, battle.Site.LongitudeDeg) * bodyMv.RadiusInM
                : colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfo) && colonyInfo.SiteLatitudeDeg is { } lat && colonyInfo.SiteLongitudeDeg is { } lon
                    ? bodyTick.Turn.SiteUp(lat, lon) * bodyMv.RadiusInM
                    : null;
            Vector3 up = Vector3.Normalise(siteRel ?? colonyPos.AbsolutePosition - bodyPos);
            var design = MissileDamage.DesignOf(missile);
            var ground = new GroundAttackGuidance.Ground(GeneralMath.StandardGravitationalParameter(bodyMv.MassDry), bodyMv.RadiusInM,
                Pulsar4X.Colonies.Impact.EntryAir.Of(body)?.TopM ?? 0, up * bodyMv.RadiusInM)
            {
                Air = design != null ? GroundAttackGuidance.AirPath.For(design, body, game.StartingGameData) : null,
                BrakeToMs = !double.IsNaN(db.AirBrakeToMs) ? db.AirBrakeToMs
                    : design != null ? GroundAttackGuidance.BrakeToMsFor(design, body, game.StartingGameData) : 0,
                Spin = bodyTick.InertialSpin,
            };

            // Coasting to its burn above the air: nothing to work out until then.
            if (db.HasSample && db.BurnAt is { } later && now < later && p.Length() > ground.TopR)
            {
                db.LastSampleTime = now;
                db.LastMissilePosition_m = missilePos;
                db.LastTargetPosition_m = colonyPos.AbsolutePosition;
                return;
            }

            bool burningNow = move.ManuverDeltaV.Length() > 0;
            double dvNow = missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var tankNow) ? tankNow.DeltaV : 0;
            double massHere = missile.TryGetDataBlob<MassVolumeDB>(out var mvHere) ? mvHere.MassTotal : 0;
            var motorNow = new GroundAttackGuidance.Motor(tankNow?.ThrustInNewtons ?? 0, tankNow?.ExhaustVelocity ?? 0);
            // It reaches the top of the air within the next second: where and how it gets there from the prediction (with the brake it
            // is burning), not from wherever the tick after it happens to be.
            var next = GroundAttackGuidance.Predict(p, v, ground, motorNow, massHere, db.Braking ? GroundAttackGuidance.BrakeDv(dvNow) : 0, db.Braking);
            // Once it is on its way down (its burn done, its path coming into the air), it picks the speed to brake to for its push
            // through the air, from the fuel it has (strike follow-ups 3, item 2).
            if (double.IsNaN(db.AirBrakeToMs) && design != null && db.BurnAt == null && !db.Braking && !burningNow && next.ComesDown && ground.TopM > 0)
                db.AirBrakeToMs = GroundAttackGuidance.AirBrakeToMs(design, body, game.StartingGameData, next.TopVelocity.Length(), next.EntryAngleDeg, massHere, dvNow);
            if (!double.IsNaN(db.AirBrakeToMs))
                ground = ground with { BrakeToMs = db.AirBrakeToMs };
            // The body turns while it flies: from here on the site is where it will be when the missile comes down.
            var groundNow = ground;
            if (next.ComesDown)
                ground = ground.After(next.TimeS);
            if (p.Length() <= ground.TopR || (next.ComesDown && next.TimeS <= 1))
            {
                Vector3 down = next.ComesDown ? next.GroundPoint : GroundAttackGuidance.StraightDown(p, v, ground.RadiusM);
                if (next.ComesDown)
                {
                    v = next.TopVelocity;
                    now += TimeSpan.FromSeconds(next.TimeS);
                }
                double miss = (down - ground.Site).Length();
                db.GroundMissM = miss;
                if (miss > GroundAttackGuidance.HitRadiusM)
                {
                    ShipCombatLog.NoteMissileReport(missile, $"came down on open ground {miss / 1000:0.#} km from {name}.", now);
                    missile.Destroy();
                    return;
                }
                // Its velocity against the turning ground at the site.
                var gv = Pulsar4X.Colonies.Impact.ColonySurfacePatch.GroundVelocity(body, new Pulsar4X.Damage.Abstractions.Vec3d(up.X, up.Y, up.Z), ground.RadiusM);
                Vector3 relative = v - new Vector3(gv.X, gv.Y, gv.Z);
                double mass = missile.TryGetDataBlob<MassVolumeDB>(out var mmv) ? mmv.MassTotal : 0;
                int count = missile.TryGetDataBlob<ProjectileInfoDB>(out var info) ? info.Count : 1;
                var result = MissileImpactBuilder.Build(new MissileDetonationContext
                {
                    MissileEntityId = missile.Id,
                    TargetEntityId = colony.Id,
                    LaunchedByEntityId = db.LaunchedById,
                    FactionId = missile.FactionOwnerID,
                    TargetFactionId = colony.FactionOwnerID,
                    SystemId = missile.Manager!.ManagerID,
                    MissileCount = count,
                    Trigger = MissileDetonationTrigger.Contact,
                    DetonationTime = now,
                    MissDistance_m = miss,
                    DetonationPoint_m = colonyPos.AbsolutePosition,
                    DetonationOffset_m = Vector3.Zero,
                    RelativeVelocity_ms = relative,
                    Facing = Vector3.Normalise(relative),
                    MissileMass_kg = mass,
                    MissileRadius_m = db.BodyRadius_m,
                    MissileLength_m = db.BodyLength_m,
                    Warheads = db.Warheads,
                    Seed = MissileImpactBuilder.MakeSeed(missile.Id, now.Ticks),
                    TargetRadius_m = GroundStrike.MissileFuzeRadiusM,
                    LaserTargets = new List<MissileLaserTarget>(),
                });
                MissileImpactSinks.For(game).OnMissileDetonation(result);
                missile.Destroy();
                return;
            }

            bool burning = move.ManuverDeltaV.Length() > 0;
            double dvLeft = missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var tank) ? tank.DeltaV : 0;
            double massNow = missile.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.MassTotal : 0;
            var motor = new GroundAttackGuidance.Motor(tank?.ThrustInNewtons ?? 0, tank?.ExhaustVelocity ?? 0);
            bool hasDv = dvLeft > ThrustToTargetCmd.MinDeltaV_ms;

            if (db.BurnAt is { } burnAt)
            {
                // Launched to burn later: it coasts, then burns its de-orbit burn, planned again from where it is.
                if (now >= burnAt)
                {
                    var plan = GroundAttackGuidance.PlanOnto(p, v, groundNow, motor, massNow, dvLeft, 0);
                    if (plan is { } planned)
                    {
                        move.ManuverDeltaV = planned.DeltaV;
                        move.ActionOnDateTime = now;
                        db.BurnAt = null;
                        db.NextCourseCheck = now + TimeSpan.FromSeconds(GroundAttackGuidance.CourseCheckS);
                        db.GroundMissM = planned.Fall.MissM;
                        ShipCombatLog.NoteMissileReport(missile, $"de-orbit burn for {name}: {planned.DeltaV.Length():0} m/s (planned at launch: {db.PlannedBurn.Length():0} m/s).", now);
                    }
                    else
                    {
                        // No plan from where it is now (its coast drifted from the predicted path, or the site moved out of reach).
                        // The burn planned at launch was for the predicted place, so it is not flown. Steer onto the site with a
                        // course correction if one holds; else keep coasting and plan again at the next course check.
                        var fix = GroundAttackGuidance.Correction(p, v, ground, motor, massNow, dvLeft, out var fall);
                        if (fall.ComesDown)
                            db.GroundMissM = fall.MissM;
                        if (fix.Length() > ThrustToTargetCmd.MinDeltaV_ms)
                        {
                            move.ManuverDeltaV = fix;
                            move.ActionOnDateTime = now;
                            db.BurnAt = null;
                            db.NextCourseCheck = now + TimeSpan.FromSeconds(GroundAttackGuidance.CourseCheckS);
                            ShipCombatLog.NoteMissileReport(missile, $"de-orbit burn for {name}: no plan from here, steering onto it with {fix.Length():0} m/s.", now);
                        }
                        else
                        {
                            db.BurnAt = now + TimeSpan.FromSeconds(GroundAttackGuidance.CourseCheckS);
                            db.NextCourseCheck = now + TimeSpan.FromSeconds(GroundAttackGuidance.CourseCheckS);
                        }
                    }
                }
            }
            else
            {
                // Its brake: down to the speed it brakes to (casing-safe or none), of all it has but the terminal reserve. Once done it
                // does not start again when its fall speeds it up a little: a brake on the last tick before the air would undo the
                // terminal reserve's aim.
                double brakeDv = db.BrakeDone ? 0 : GroundAttackGuidance.BrakeAmount(p, v, ground, GroundAttackGuidance.BrakeDv(dvLeft));
                // The last seconds before the air: a brake still running would reach the air unfinished, and its coarse tilt
                // (within CorrectAboveM) would be the last word on the aim. Stop it and let the terminal reserve aim instead.
                if (db.Braking && !db.BrakeDone && brakeDv > ThrustToTargetCmd.MinDeltaV_ms && hasDv && next.ComesDown
                    && next.TimeS <= GroundAttackGuidance.LateBrakeAimS)
                {
                    db.BrakeDone = true;
                    brakeDv = 0;
                }
                bool brakes = brakeDv > ThrustToTargetCmd.MinDeltaV_ms;
                if (!db.Braking && hasDv && GroundAttackGuidance.BrakeNow(p, v, ground, motor, massNow, brakes ? brakeDv : 0))
                {
                    db.Braking = true;
                    ShipCombatLog.NoteMissileReport(missile, brakes
                        ? $"braking for {name}: {brakeDv:0} m/s against {v.Length():0} m/s, to come into the air at {ground.BrakeToMs:0} m/s."
                        : $"on its terminal run at {name} at {v.Length():0} m/s, not braking.", now);
                }
                if (db.Braking)
                {
                    var burn = Vector3.Zero;
                    if (brakes)
                    {
                        // Against its path, tilted by the correction the prediction with the brake asks for.
                        var fix = GroundAttackGuidance.Correction(p, v, ground, motor, massNow, dvLeft, out var fall, braking: true);
                        if (fall.ComesDown)
                            db.GroundMissM = fall.MissM;
                        burn = fix - Vector3.Normalise(v) * Math.Max(0, brakeDv - fix.Length());
                    }
                    else if (hasDv)
                    {
                        // The brake is done: the terminal reserve corrects, every second.
                        db.BrakeDone = true;
                        burn = GroundAttackGuidance.Correction(p, v, ground, motor, massNow, dvLeft, out var fall, terminal: true);
                        if (fall.ComesDown)
                            db.GroundMissM = fall.MissM;
                    }
                    move.ManuverDeltaV = burn;
                    move.ActionOnDateTime = now;
                }
                else if (!burning && hasDv && now >= db.NextCourseCheck)
                {
                    db.NextCourseCheck = now + TimeSpan.FromSeconds(GroundAttackGuidance.CourseCheckS);
                    // Late course checks, once the air is near, aim finely too: the brake may not finish before the air.
                    bool late = next.ComesDown && next.TimeS <= GroundAttackGuidance.LateCourseS;
                    var dv = GroundAttackGuidance.Correction(p, v, ground, motor, massNow, dvLeft, out var fall, fineAim: late);
                    if (fall.ComesDown)
                        db.GroundMissM = fall.MissM;
                    if (dv.Length() > 0)
                    {
                        move.ManuverDeltaV = dv;
                        move.ActionOnDateTime = now;
                    }
                }
            }

            burning = move.ManuverDeltaV.Length() > 0;
            db.Phase = db.Braking ? MissileGuidancePhase.Terminal : burning ? MissileGuidancePhase.Boost : MissileGuidancePhase.Coast;
            if (burning)
                db.Facing = Vector3.Normalise(move.ManuverDeltaV);
            if (missile.TryGetDataBlob<Pulsar4X.Sensors.SensorProfileDB>(out var profile))
            {
                if (!burning)
                    profile.EmittedEMSpectra.Clear();
                else if (profile.EmittedEMSpectra.Count == 0)
                    Pulsar4X.Sensors.SensorProfileTools.SetProfileDB(missile);
            }
            db.HasSample = true;
            db.LastSampleTime = now;
            db.LastMissilePosition_m = missilePos;
            db.LastTargetPosition_m = colonyPos.AbsolutePosition;
        }

        /// <summary>
        /// <paramref name="missile"/> knows where <paramref name="other"/> is: its seeker or its faction's contacts
        /// (<see cref="MissileTargeting.Sees"/>), or over its data link, in range, the launcher sees it.
        /// </summary>
        static bool MissileSees(Entity missile, MissileGuidanceDB db, Entity other)
        {
            if (MissileTargeting.Sees(missile, other))
                return true;
            if (!db.ParentLink || !missile.Manager!.TryGetGlobalEntityById(db.LaunchedById, out var launcher) || !launcher.IsValid
                || launcher.Manager != missile.Manager)
                return false;
            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 here = positionDB.AbsolutePosition;
            return (FireControlTracking.PositionOf(launcher) - here).Length() <= db.LinkRange_m
                && !DataLinkJamming.IsJammed(launcher, missile, missile.StarSysDateTime)
                && MissileTargeting.Sees(launcher, other);
        }

        /// <summary>
        /// An interceptor whose missile is gone turns on another: a hostile missile (see
        /// <see cref="PointDefenceProcessor.IsHostile"/>; not an interceptor itself) within
        /// <see cref="MissileGuidanceDB.InterceptorRetargetRadius_m"/> that the Δv left can reach before the flight time
        /// runs out. Missiles the faction has fewer interceptors in flight at than the salvo has missiles come first, then
        /// the soonest reached, then the lowest id. The launching ship's <see cref="PointDefenceDB.Interceptors"/> entry
        /// follows the interceptor to its new target. The interceptor goes Terminal at it, with a fresh position sample.
        /// False when there is none; the caller then self-destructs it.
        /// </summary>
        static bool Retarget(Entity missile, MissileGuidanceDB db, DateTime now, Game game)
        {
            var manager = missile.Manager!;
            if (!missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var tank) || tank.DeltaV <= ThrustToTargetCmd.MinDeltaV_ms)
                return false;
            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 here = positionDB.AbsolutePosition;
            double sinceSample = (now - db.LastSampleTime).TotalSeconds;
            Vector3 ourVelocity = db.HasSample && sinceSample > 0 ? (here - db.LastMissilePosition_m) / sinceSample : Vector3.Zero;
            double timeLeft = db.MaxFlightTime_s - (now - db.LaunchTime).TotalSeconds;
            var inFlight = PointDefenceProcessor.InterceptorsInFlight(manager, missile.FactionOwnerID);

            Entity? best = null;
            Vector3 bestPosition = Vector3.Zero;
            (bool covered, double reach, int id) bestKey = default;
            foreach (var g in manager.GetAllDataBlobsOfType<MissileGuidanceDB>())
            {
                var other = g.OwningEntity;
                if (other == null || !other.IsValid || other.Id == missile.Id
                    || !PointDefenceProcessor.IsHostile(game, missile.FactionOwnerID, other.FactionOwnerID)
                    || !other.TryGetDataBlob<PositionDB>(out var otherPos))
                    continue;
                // An interceptor threatens no ship: not worth one.
                if (manager.TryGetGlobalEntityById(g.TargetId, out var itsTarget) && itsTarget.IsValid && itsTarget.HasDataBlob<MissileGuidanceDB>())
                    continue;

                Vector3 relPos = otherPos.AbsolutePosition - here;
                if (relPos.Length() > MissileGuidanceDB.InterceptorRetargetRadius_m)
                    continue;
                // Only what it knows of: its seeker, its faction's contacts, or the launcher over the link.
                if (!MissileSees(missile, db, other))
                    continue;
                double otherSince = (now - g.LastSampleTime).TotalSeconds;
                Vector3 otherVelocity = g.HasSample && otherSince > 0 ? (otherPos.AbsolutePosition - g.LastMissilePosition_m) / otherSince : Vector3.Zero;
                var (_, reach) = MissileGuidance.InterceptDirection(relPos, otherVelocity - ourVelocity, tank.DeltaV);
                if (!(reach <= timeLeft))
                    continue;

                int salvo = other.TryGetDataBlob<ProjectileInfoDB>(out var info) ? Math.Max(1, info.Count) : 1;
                var key = (inFlight.GetValueOrDefault(other.Id) >= salvo, reach, other.Id);
                if (best == null || key.CompareTo(bestKey) < 0)
                    (best, bestKey, bestPosition) = (other, key, otherPos.AbsolutePosition);
            }
            if (best == null)
                return false;

            if (manager.TryGetGlobalEntityById(db.LaunchedById, out var launcher) && launcher.IsValid
                && launcher.TryGetDataBlob<PointDefenceDB>(out var pd))
            {
                for (int i = 0; i < pd.Interceptors.Count; i++)
                {
                    if (pd.Interceptors[i].InterceptorId == missile.Id)
                        pd.Interceptors[i] = pd.Interceptors[i] with { TargetId = best.Id };
                }
            }

            db.TargetId = best.Id;
            db.Phase = MissileGuidancePhase.Terminal;
            db.TerminalSince = now;
            db.HasSample = true;
            db.LastSampleTime = now;
            db.LastMissilePosition_m = here;
            db.LastTargetPosition_m = bestPosition;
            db.Estimate = new TargetEstimate();
            db.Estimate.Observe(best, Vector3.Zero, now);
            db.LastAimPosition_m = db.AimPosition(missile, best, now);
            if (missile.TryGetDataBlob<ActionQueueDB>(out var queue))
                queue.ActionList.RemoveAll(a => a is ThrustToTargetCmd);
            game.OrderHandler.HandleOrder(ThrustToTargetCmd.CreateCommand(missile.FactionOwnerID, missile, now, best));
            ShipCombatLog.NoteMissileReport(missile, $"lost its target and turned on {ShipCombatLog.TargetNameForLauncher(missile, best)}.", now);
            return true;
        }

        /// <summary>
        /// Runs the closest-approach solver over the last interval. On a detonation: a submunition bus releases its
        /// missiles (<see cref="MissileProcessor.DeploySubmunitions"/>), anything that does damage (a contact body,
        /// explosive, shaped or bomb-pumped laser warheads) goes to the sink, and the missile is removed.
        /// </summary>
        static bool TryDetonate(Entity missile, Entity target, MissileGuidanceDB db, Vector3 missilePos, Vector3 targetPos, double dt, Game game)
        {
            Vector3 r0 = db.LastMissilePosition_m - db.LastTargetPosition_m;
            Vector3 r1 = missilePos - targetPos;
            Vector3 v = (r1 - r0) / dt;

            // A colony is a point on the ground: the missile has hit when it is within GroundStrike.MissileFuzeRadiusM of it.
            double targetRadius = GroundStrike.IsGroundTarget(target) ? GroundStrike.MissileFuzeRadiusM
                : target.TryGetDataBlob<MassVolumeDB>(out var tmv) ? tmv.RadiusInM : 0;
            double timerRemaining = db.FuzeTimer_s - (db.LastSampleTime - db.LaunchTime).TotalSeconds;
            var fuze = new MissileFuze(targetRadius + db.BodyRadius_m, db.ProximityRadius_m, timerRemaining);

            var ca = MissileClosestApproach.Solve(r0, v, dt, fuze);
            if (!ca.Detonates)
                return false;

            double f = ca.DetonationTime_s / dt;
            Vector3 point = db.LastMissilePosition_m + (missilePos - db.LastMissilePosition_m) * f;
            Vector3 targetThen = db.LastTargetPosition_m + (targetPos - db.LastTargetPosition_m) * f;
            Vector3 offset = r0 + v * ca.DetonationTime_s;
            DateTime when = db.LastSampleTime + TimeSpan.FromSeconds(ca.DetonationTime_s);

            if (db.Warheads.Any(w => w.Kind == MissileWarheadKind.Submunitions))
            {
                var released = MissileProcessor.DeploySubmunitions(missile, db, target, point, targetThen, when, v);
                if (released.Count > 0)
                    ShipCombatLog.NoteMissileReport(missile,
                        $"released {released.Count} submunition group{(released.Count == 1 ? "" : "s")} at {ShipCombatLog.TargetNameForLauncher(missile, target)}.", when);
            }

            bool delivers = ca.Trigger == MissileDetonationTrigger.Contact
                || db.Warheads.Any(w => w.Kind is MissileWarheadKind.Explosive or MissileWarheadKind.Shaped or MissileWarheadKind.BombPumpedLaser);
            if (delivers)
            {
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
                    DetonationOffset_m = offset,
                    RelativeVelocity_ms = v,
                    Facing = db.Facing,
                    MissileMass_kg = mass,
                    MissileRadius_m = db.BodyRadius_m,
                    MissileLength_m = db.BodyLength_m,
                    Warheads = db.Warheads,
                    Seed = MissileImpactBuilder.MakeSeed(missile.Id, when.Ticks),
                    TargetRadius_m = targetRadius,
                    LaserTargets = LaserTargets(missile, db, target, point, offset, targetRadius),
                });

                MissileImpactSinks.For(game).OnMissileDetonation(result);
            }

            missile.Destroy();
            return true;
        }

        /// <summary>
        /// For a bomb-pumped laser: the target, then the hostile ships whose centre is within the laser's reach of the
        /// burst (its widest max standoff plus 10 km for their hulls) that the missile sees (<see cref="MissileTargeting.Sees"/>),
        /// nearest first. Empty with no laser warhead.
        /// Other ships are taken where they are now; the burst was at most one tick ago.
        /// </summary>
        static List<MissileLaserTarget> LaserTargets(Entity missile, MissileGuidanceDB db, Entity target, Vector3 point, Vector3 offset, double targetRadius)
        {
            var list = new List<MissileLaserTarget>();
            double reach = 0;
            foreach (var w in db.Warheads)
            {
                if (w.Kind == MissileWarheadKind.BombPumpedLaser)
                    reach = Math.Max(reach, w.MaxStandoff_m);
            }
            if (reach <= 0)
                return list;

            list.Add(new MissileLaserTarget(target.Id, offset, targetRadius));
            foreach (var ship in MissileTargeting.HostileShipsSeen(missile, point, reach + ShipReach_m, target.Id))
            {
                double radius = ship.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.RadiusInM : 0;
                if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                list.Add(new MissileLaserTarget(ship.Id, point - shipPositionDB.AbsolutePosition, radius));
            }
            return list;
        }

        /// <summary>Margin for hull radii when looking for ships a laser can reach, m.</summary>
        const double ShipReach_m = 10_000;
    }
}

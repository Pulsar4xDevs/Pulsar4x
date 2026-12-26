using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Orbital;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Storage;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    public class MissileProcessor
    {
        /// <summary>
        /// Launches a salvo of <paramref name="count"/> missiles as one entity. The launcher kicks it toward the lead
        /// intercept point, the boost burn spends <see cref="MissileGuidanceDB.DefaultBoostFraction"/> of its Δv the same
        /// way (all of it for a solid booster, which cannot stop once lit), and <see cref="MissileGuidanceProcessor"/> takes it from there (Coast, then Terminal with ThrustToTarget).
        /// An invalid design (see <see cref="OrdnanceDesign.ValidationErrors"/>), or one that does not fit the launcher
        /// (<see cref="MissileLauncherAtb.CanLoadOrdnance"/>), is not launched. The kick is
        /// <see cref="MissileLauncherAtb.LaunchSpeedFor"/> the missile's wet mass. A design that cannot lock onto the target
        /// (<see cref="OrdnanceDesign.CanTarget"/>: an interceptor at a ship, a ship missile at a missile) is not launched.
        /// A colony is attacked only by a missile with ground attack guidance, on its launch plan (<see cref="GroundAttackGuidance"/>):
        /// its kick and engine burn are the plan's, and the guidance then flies it; no plan, no launch.
        /// Returns the salvo entity, or null when nothing was launched.
        /// With a fire control <paramref name="track"/> the aim and the missile's starting estimate are the track's
        /// (<see cref="FireControlTrack.Estimate"/>), not the target's true state; the missile's data link asks
        /// <paramref name="fireControlId"/> for updates. Without one (point defence) the target as seen now.
        /// </summary>
        public static Entity? LaunchMissile(Entity launchingEntity, Entity targetEntity, MissileLauncherAtb launcher, OrdnanceDesign missileDesign, int count,
            FireControlTrack? track = null, string? fireControlId = null, string? aimSlotId = null, DateTime? strikeAt = null)
        {
            if (missileDesign == null || !launcher.CanLoadOrdnance(missileDesign) || !missileDesign.CanTarget(targetEntity))
                return null;
            var atDatetime = launchingEntity.Manager.StarSysDateTime;
            // A ship in tow is on its tug's path, and so is what it launches.
            var carrier = Pulsar4X.Towing.Tow.TugOf(launchingEntity) ?? launchingEntity;
            if (!carrier.TryGetDataBlob<PositionDB>(out var parentPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));

            if (!launchingEntity.TryGetDataBlob<CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            // No ordnance store, or none of this design left (an emptied entry is removed): nothing to launch.
            if (!cargo.TypeStores.TryGetValue(missileDesign.CargoTypeID, out var store)
                || !store.CurrentStoreInUnits.TryGetValue(missileDesign.ID, out long numMis))
                return null;
            if (numMis < 1 || count < 1 || !missileDesign.IsValid)
                return null;
            if (count > numMis)
                count = (int)numMis;

            double launchSpeed = launcher.LaunchSpeedFor(missileDesign.WetMass);
            // A colony: only with ground attack guidance, on its launch plan (GroundAttackGuidance).
            GroundAttackGuidance.LaunchPlan? groundPlan = null;
            if (GroundStrike.IsGroundTarget(targetEntity))
            {
                groundPlan = GroundAttackGuidance.PlanFor(launchingEntity, targetEntity, missileDesign, launchSpeed, strikeAt);
                if (groundPlan == null)
                    return null;
            }

            var missilePositionDB = (PositionDB)parentPositionDB.Clone();
            if(missilePositionDB.Parent == null) throw new NullReferenceException("missilePositionDB.Parent cannot be null");
            Vector3 parentVelocity = MoveMath.GetRelativeFutureVelocity(carrier, atDatetime);

            var (missile, guidance, newtmovedb) = CreateMissile(launchingEntity.Manager, launchingEntity.FactionOwnerID, launchingEntity.Id,
                missileDesign, count, missilePositionDB, parentVelocity, targetEntity.Id, atDatetime, 0);

            if (groundPlan is { } plan)
            {
                if (plan.CoastS > 0)
                {
                    // Launch now, burn later: the kick against its path, then it coasts to its de-orbit burn.
                    var back = -Vector3.Normalise(parentVelocity);
                    newtmovedb.CurrentVector_ms = parentVelocity + back * launchSpeed;
                    newtmovedb.ActionOnDateTime = atDatetime;
                    newtmovedb.ManuverDeltaV = Vector3.Zero;
                    guidance.BurnAt = atDatetime + TimeSpan.FromSeconds(plan.CoastS);
                    guidance.PlannedBurn = plan.DeltaV;
                    guidance.BoostDeltaV_ms = plan.DeltaV.Length();
                    guidance.Facing = back;
                    guidance.Phase = MissileGuidancePhase.Coast;
                    guidance.MaxFlightTime_s = Math.Max(guidance.MaxFlightTime_s, plan.StrikeInS + 3600);
                }
                else
                {
                    // The kick along the planned burn, the engine the rest (or back, when the kick alone is more than the plan).
                    var dir = Vector3.Normalise(plan.DeltaV);
                    newtmovedb.CurrentVector_ms = parentVelocity + dir * launchSpeed;
                    newtmovedb.ActionOnDateTime = atDatetime;
                    newtmovedb.ManuverDeltaV = plan.DeltaV - dir * launchSpeed;
                    guidance.BoostDeltaV_ms = newtmovedb.ManuverDeltaV.Length();
                    guidance.Facing = dir;
                }
                guidance.GroundAttack = true;
                guidance.GroundMissM = plan.Fall.MissM;
                guidance.GroundAccuracyM = GroundAttackGuidance.AccuracyM(missileDesign, launchingEntity);
                guidance.AimSlotId = aimSlotId;
                if (launchingEntity.TryGetDataBlob<GroundCombat.BattleSupportDB>(out var support) && support.BattleId == targetEntity.Id)
                    guidance.BattleProfile = support.Profile;
                guidance.NextCourseCheck = atDatetime + TimeSpan.FromSeconds(GroundAttackGuidance.CourseCheckS);
                guidance.Estimate.Observe(targetEntity, Vector3.Zero, atDatetime);
                guidance.FireControlId = fireControlId;
                CargoTransferProcessor.RemoveCargoItems(launchingEntity, missileDesign, count);
                ShipCombatLog.NoteMissilesFired(launchingEntity, targetEntity, missileDesign.Name, count, atDatetime);
                if (plan.CoastS > 0)
                    ShipCombatLog.NoteMissileReport(missile, FormattableString.Invariant(
                        $"coasting to its burn in {plan.CoastS / 60:0} min; it strikes {ShipCombatLog.TargetNameForLauncher(missile, targetEntity)} in about {plan.StrikeInS / 60:0} min."), atDatetime);
                return missile;
            }

            // A solid booster cannot be shut off once lit, so its boost is everything it has; a liquid engine keeps the
            // rest for the terminal burn.
            bool burnsToEmpty = missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) && !thrust.CanThrottle;
            double boostDv = guidance.StartDeltaV_ms * (burnsToEmpty ? 1 : MissileGuidanceDB.DefaultBoostFraction);
            guidance.BoostDeltaV_ms = boostDv;

            // The starting estimate: the fire control's track, else the target as seen now.
            if (track != null && track.Estimate.IsValid && track.TargetId == targetEntity.Id)
                guidance.Estimate.CopyFrom(track.Estimate);
            else
                guidance.Estimate.Observe(targetEntity, Vector3.Zero, atDatetime);
            guidance.FireControlId = fireControlId;

            // Aim: straight-line lead on the estimate from the launcher, at the speed the kick and the boost add.
            var (targetRelPos, targetRelVel) = EstimateRelativeTo(guidance.Estimate, launchingEntity, targetEntity, atDatetime);
            var (aim, interceptTime) = MissileGuidance.InterceptDirection(targetRelPos, targetRelVel, launchSpeed + boostDv);

            newtmovedb.CurrentVector_ms = parentVelocity + aim * launchSpeed;
            newtmovedb.ActionOnDateTime = atDatetime;
            newtmovedb.ManuverDeltaV = aim * boostDv;
            guidance.Facing = aim;

            ArmFuzes(guidance, interceptTime, launchSpeed + boostDv);

            CargoTransferProcessor.RemoveCargoItems(launchingEntity, missileDesign, count);
            ShipCombatLog.NoteMissilesFired(launchingEntity, targetEntity, missileDesign.Name, count, atDatetime);
            return missile;
        }

        /// <summary>A track older than this does not launch a missile, s.</summary>
        public const double MaxTrackAgeForLaunch_s = 30;

        /// <summary>
        /// The launch range rule: a missile of <paramref name="design"/> from <paramref name="launcher"/> goes only when
        /// the estimate is at most <see cref="MaxTrackAgeForLaunch_s"/> old and the straight-line lead from the launcher,
        /// at the launch kick plus the boost Δv (<see cref="MissileGuidanceDB.DefaultBoostFraction"/>, all of it for a
        /// solid booster), reaches it within the flight time limit less the track's age. So the range grows with the
        /// missile's Δv and shrinks as the track ages. <paramref name="interceptTime_s"/> is the lead time (infinity: none).
        /// A colony on the body the launcher orbits is in range when the missile has ground attack guidance and a launch plan onto it
        /// (<see cref="GroundAttackGuidance.PlanFor"/>).
        /// </summary>
        public static bool InLaunchRange(Entity launchingEntity, MissileLauncherAtb launcher, OrdnanceDesign design, TargetEstimate estimate, Entity target,
            out double interceptTime_s, DateTime? strikeAt = null)
        {
            interceptTime_s = double.PositiveInfinity;
            // A colony from orbit: in range when a ground attack missile has a launch plan onto it, now or by coasting first, at the
            // fire control's strike time when it has one (the track's age does not matter, it does not move).
            if (GroundStrike.IsGroundTarget(target))
            {
                var plan = GroundAttackGuidance.PlanFor(launchingEntity, target, design, launcher.LaunchSpeedFor(design.WetMass), strikeAt);
                interceptTime_s = plan?.StrikeInS ?? double.PositiveInfinity;
                return plan != null;
            }
            DateTime now = launchingEntity.StarSysDateTime;
            double age = estimate.Age_s(now);
            if (!(age <= MaxTrackAgeForLaunch_s))
                return false;
            double speed = LaunchAndBoostSpeed(launcher, design);
            var (relPos, relVel) = EstimateRelativeTo(estimate, launchingEntity, target, now);
            (_, interceptTime_s) = MissileGuidance.InterceptDirection(relPos, relVel, speed);
            return interceptTime_s + age <= MissileGuidanceDB.DefaultMaxFlightTime_s;
        }

        /// <summary>The speed a missile of <paramref name="design"/> adds along the aim: the launch kick plus its boost Δv.</summary>
        public static double LaunchAndBoostSpeed(MissileLauncherAtb launcher, OrdnanceDesign design)
        {
            bool solid = design.Components.Any(c => c.design.TryGetAttribute<NewtonionThrustAtb>(out var engine) && !engine.CanThrottle);
            return launcher.LaunchSpeedFor(design.WetMass) + design.DeltaV_ms * (solid ? 1 : MissileGuidanceDB.DefaultBoostFraction);
        }

        /// <summary>
        /// The estimated target's position and velocity relative to <paramref name="from"/>: positions absolute, the
        /// velocity in the shared SOI parent's frame when the estimate is in it, else from the entities' own velocities.
        /// </summary>
        static (Vector3 position, Vector3 velocity) EstimateRelativeTo(TargetEstimate estimate, Entity from, Entity target, DateTime at)
        {
            if (!from.TryGetDataBlob<PositionDB>(out var fromPosition)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 relPos = estimate.AbsolutePositionAt(from.Manager!, at) - fromPosition.AbsolutePosition;
            Vector3 relVel;
            if (fromPosition.Parent != null && fromPosition.Parent.Id == estimate.FrameId)
                relVel = estimate.RelativeVelocity_ms - MoveMath.GetRelativeFutureVelocity(from, at);
            else
                relVel = RelativeVelocity(target, from, at);
            return (relPos, relVel);
        }

        /// <summary>
        /// A missile entity of <paramref name="design"/> standing for <paramref name="count"/> missiles, at
        /// <paramref name="position"/> moving at <paramref name="velocity"/> (SOI-parent relative), with its warheads
        /// read from the design (fuzed by its electronics suite, see <see cref="MissileWarheadSpec.FromComponents"/>), its
        /// body size, and full tanks. Guidance starts in Boost with no boost Δv and no fuzes
        /// beyond contact; the caller aims it and arms it.
        /// </summary>
        static (Entity missile, MissileGuidanceDB guidance, NewtonMoveDB move) CreateMissile(EntityManager manager, int factionId,
            int launchedById, OrdnanceDesign design, int count, PositionDB position, Vector3 velocity, int targetId, DateTime at,
            int nestingLevel)
        {
            string defaultName = "Missile";
            string factionsName = design.Name;
            if (count > 1)
            {
                defaultName += " x" + count;
                factionsName += " x" + count;
            }

            var newtmovedb = new NewtonMoveDB(position.Parent!, velocity);
            var guidance = new MissileGuidanceDB
            {
                TargetId = targetId,
                LaunchedById = launchedById,
                LaunchTime = at,
                Phase = MissileGuidancePhase.Boost,
                BodyRadius_m = design.BodyDiameter_m / 2,
                BodyLength_m = design.BodyLength_m,
                DesignId = design.UniqueID ?? "",
                NestingLevel = nestingLevel,
                TargetClass = design.TargetClass,
                SteersOnEstimate = true,
            };

            // The guidance suite: none is dumbfire. The seeker is the suite's receiver.
            var suite = ElectronicsSuite.Of(design.Components);
            if (suite != null)
            {
                guidance.ParentLink = suite.ParentLink;
                guidance.LinkRange_m = suite.LinkRange_m;
                guidance.ActiveSeeker = suite.ActiveSeeker;
                if (suite.HasSeeker)
                {
                    foreach (var (part, _) in design.Components)
                    {
                        if (part.TryGetAttribute<ElectronicsSuite>(out _) && part.TryGetAttribute<SensorReceiverAtb>(out var receiver))
                        {
                            guidance.Seeker = receiver;
                            break;
                        }
                    }
                }
            }

            guidance.Warheads.AddRange(MissileWarheadSpec.FromComponents(design.Components));

            List<BaseDataBlob> dataBlobs = new List<BaseDataBlob>();
            dataBlobs.Add(new ProjectileInfoDB(launchedById, count));
            dataBlobs.Add(new ComponentInstancesDB());
            dataBlobs.Add(position);
            dataBlobs.Add(MassVolumeDB.NewFromMassAndVolume(design.WetMass, MissileBody.ComputeVolume_m3(design)));
            dataBlobs.Add(new NameDB(defaultName, factionId, factionsName));
            dataBlobs.Add(newtmovedb);
            dataBlobs.Add(new ActionQueueDB());
            dataBlobs.Add(guidance);
            var missile = Entity.Create();
            missile.FactionOwnerID = factionId;
            manager.AddEntity(missile, dataBlobs);

            foreach (var tuple in design.Components)
            {
                missile.AddComponent(tuple.design, tuple.count);
            }

            if (missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtdb))
            {
                newtdb.SetFuel(design.WetMass - design.DryMass, design.WetMass);
                guidance.StartDeltaV_ms = newtdb.DeltaV;
            }

            // Its sensor profile: the engine's plume (installed with the engine; MissileGuidanceProcessor keeps it only
            // while it burns) and the sunlight its body reflects, albedo × the cross section of its volume, set now
            // rather than at the next hourly pass. Sensors, seekers and fire control torches find it like any target.
            if (!missile.TryGetDataBlob<SensorProfileDB>(out var profile))
            {
                profile = new SensorProfileDB();
                missile.SetDataBlob(profile);
            }
            SensorProfileTools.UpdateReflectionProfile(profile, SensorProfileTools.Illuminators(manager), at);

            return (missile, guidance, newtmovedb);
        }

        /// <summary>
        /// Arms the fuzes each warhead asks for. <paramref name="interceptTime_s"/> is the expected time from launch to
        /// the target (infinity: unknown) and <paramref name="closingSpeed_ms"/> the speed the range closes at.
        /// The triggers are the electronics suite's where it sets one (<see cref="MissileWarheadSpec.FromComponents"/>).
        /// Explosive and shaped warheads: proximity at the suite's Proximity Standoff (<see cref="MissileWarheadSpec.Standoff_m"/>;
        /// with none stored, <see cref="MissileGuidanceDB.DefaultProximityRadius_m"/>), timer at the intercept. APHE and
        /// HESH: contact only (APHE then bursts after its fuze delay). Bomb-pumped laser: proximity or timer at its standoff. Submunition bay: proximity at its
        /// release range whatever its trigger, and with a timer trigger also a timer at the release range.
        /// The widest proximity and the earliest timer win.
        /// </summary>
        public static void ArmFuzes(MissileGuidanceDB guidance, double interceptTime_s, double closingSpeed_ms)
        {
            double Lead(double standoff_m) => closingSpeed_ms > 0 ? standoff_m / closingSpeed_ms : 0;

            foreach (var spec in guidance.Warheads)
            {
                double proximity = 0;
                double timer = double.PositiveInfinity;
                switch (spec.Kind)
                {
                    case MissileWarheadKind.Submunitions:
                        proximity = spec.Standoff_m;
                        if (spec.Trigger == TriggerTypes.Timer)
                            timer = interceptTime_s - Lead(spec.Standoff_m);
                        break;
                    case MissileWarheadKind.BombPumpedLaser:
                        if (spec.Trigger == TriggerTypes.Prox)
                            proximity = spec.Standoff_m;
                        else if (spec.Trigger == TriggerTypes.Timer)
                            timer = interceptTime_s - Lead(spec.Standoff_m);
                        break;
                    default:
                        if (spec.Trigger == TriggerTypes.Prox)
                            proximity = spec.Standoff_m > 0 ? spec.Standoff_m : MissileGuidanceDB.DefaultProximityRadius_m;
                        else if (spec.Trigger == TriggerTypes.Timer)
                            timer = interceptTime_s;
                        break;
                }

                guidance.ProximityRadius_m = Math.Max(guidance.ProximityRadius_m, proximity);
                if (!double.IsInfinity(timer) && !double.IsNaN(timer))
                    guidance.FuzeTimer_s = Math.Min(guidance.FuzeTimer_s, Math.Max(0, timer));
            }
        }

        /// <summary>
        /// A submunition bus releases what its bays carry. Each carried missile becomes a live missile entity (one per
        /// bay slot, standing for as many missiles as the bus salvo has buses) at the bus's position and velocity plus
        /// an ejection push into a cone round the bus's facing; directions are spaced round the cone with a jitter drawn
        /// from a <see cref="Pcg32Random"/> seeded from the bus and the release tick. The bus's target and the hostile
        /// ships within the bay's retarget radius of it share the missiles in turn, the bus's target first.
        /// Released missiles start in Terminal (ThrustToTarget) with their own fuzes armed, a nesting level one deeper,
        /// and a position sample at the release point and time, so the fuze check runs from the release.
        /// Nothing is released by a bus at <see cref="OrdnanceSubmunitionRules.DefaultMaxNestingDepth"/> or deeper,
        /// or when the carried design is gone or invalid. The bus itself is not removed here.
        /// </summary>
        /// <param name="releasePoint_m">Absolute position of the bus at the release.</param>
        /// <param name="targetAtRelease_m">Absolute position of the bus's target at the release.</param>
        /// <param name="relativeVelocity_ms">Bus velocity minus target velocity.</param>
        public static List<Entity> DeploySubmunitions(Entity bus, MissileGuidanceDB db, Entity target, Vector3 releasePoint_m,
            Vector3 targetAtRelease_m, DateTime releaseTime, Vector3 relativeVelocity_ms)
        {
            var released = new List<Entity>();
            if (db.NestingLevel >= OrdnanceSubmunitionRules.DefaultMaxNestingDepth)
                return released;
            var game = bus.Manager.Game;
            if (!game.Factions.TryGetValue(bus.FactionOwnerID, out var factionEntity)
                || !factionEntity.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return released;

            DateTime now = bus.StarSysDateTime;
            double sinceRelease = Math.Max(0, (now - releaseTime).TotalSeconds);
            if (!bus.TryGetDataBlob<PositionDB>(out var busPosition)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 busNow = busPosition.AbsolutePosition;
            Vector3 busVelocity = bus.TryGetDataBlob<NewtonMoveDB>(out var busMove) ? busMove.CurrentVector_ms : Vector3.Zero;
            int salvo = bus.TryGetDataBlob<ProjectileInfoDB>(out var info) ? Math.Max(1, info.Count) : 1;
            double closing = Math.Max(1, relativeVelocity_ms.Length());

            ulong seed = SeedTree.Derive(MissileImpactBuilder.MakeSeed(bus.Id, releaseTime.Ticks), "missile-submunitions", 0);
            var rng = new Pcg32Random(seed);

            foreach (var spec in db.Warheads)
            {
                if (spec.Kind != MissileWarheadKind.Submunitions || spec.SubmunitionCount < 1)
                    continue;
                if (spec.SubmunitionDesignId == null
                    || !factionInfo.MissileDesigns.TryGetValue(spec.SubmunitionDesignId, out var design) || !design.IsValid)
                    continue;

                // The bus's target, then the hostile ships near it that the bus sees (its seeker or the faction's contacts).
                var targets = new List<Entity> { target };
                if (spec.RetargetRadius_m > 0)
                    targets.AddRange(MissileTargeting.HostileShipsSeen(bus, targetAtRelease_m, spec.RetargetRadius_m, target.Id));

                int n = spec.SubmunitionCount;
                for (int i = 0; i < n; i++)
                {
                    Vector3 dir = EjectionDirection(db.Facing, spec.EjectionCone_deg, i, n, rng);
                    Vector3 push = dir * spec.EjectionSpeed_ms;
                    var aimAt = targets[i % targets.Count];
                    Vector3 aimAtPos = aimAt == target ? targetAtRelease_m : (aimAt.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition;

                    var position = (PositionDB)busPosition.Clone();
                    position.AbsolutePosition = busNow + dir * db.BodyLength_m + push * sinceRelease;

                    var (missile, guidance, _) = CreateMissile(bus.Manager, bus.FactionOwnerID, db.LaunchedById, design, salvo,
                        position, busVelocity + push, aimAt.Id, releaseTime, db.NestingLevel + 1);
                    // The bus's estimate of its own target; another target as the bus saw it at the release.
                    if (aimAt == target && db.SteersOnEstimate && db.Estimate.IsValid)
                        guidance.Estimate.CopyFrom(db.Estimate);
                    else
                        guidance.Estimate.Observe(aimAt, Vector3.Zero, now);
                    guidance.FireControlId = db.FireControlId;

                    Vector3 start = releasePoint_m + dir * db.BodyLength_m;
                    guidance.Facing = db.Facing;
                    guidance.Phase = MissileGuidancePhase.Terminal;
                    guidance.HasSample = true;
                    guidance.LastSampleTime = releaseTime;
                    guidance.LastMissilePosition_m = start;
                    guidance.LastTargetPosition_m = aimAtPos;
                    guidance.LastAimPosition_m = guidance.AimPosition(missile, aimAt, releaseTime);
                    double range = (start - aimAtPos).Length();
                    ArmFuzes(guidance, range / closing, closing);

                    game.OrderHandler.HandleOrder(ThrustToTargetCmd.CreateCommand(bus.FactionOwnerID, missile, now, aimAt));
                    released.Add(missile);
                }
            }

            return released;
        }

        /// <summary>
        /// Unit push direction of carried missile <paramref name="i"/> of <paramref name="n"/>: in the cone of half-angle
        /// <paramref name="cone_deg"/> round <paramref name="facing"/>, at an angle off the axis between half and all of
        /// the cone, spaced evenly round the axis with up to half a step of jitter.
        /// </summary>
        public static Vector3 EjectionDirection(Vector3 facing, double cone_deg, int i, int n, Random rng)
        {
            var (axis, u, w) = MissileImpactBuilder.Basis(facing);
            double half = Math.Clamp(cone_deg, 0, 90) * Math.PI / 180;
            double theta = half * (0.5 + 0.5 * rng.NextDouble());
            double phi = 2 * Math.PI * (i + 0.5 * rng.NextDouble()) / Math.Max(1, n);
            return axis * Math.Cos(theta) + u * (Math.Sin(theta) * Math.Cos(phi)) + w * (Math.Sin(theta) * Math.Sin(phi));
        }

        /// <summary>Velocity of a relative to b. Same SOI parent: parent-relative velocities, else absolute.</summary>
        static Vector3 RelativeVelocity(Entity a, Entity b, DateTime at)
        {
            if (!a.TryGetDataBlob<PositionDB>(out var aPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!b.TryGetDataBlob<PositionDB>(out var bPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (aPositionDB.Parent == bPositionDB.Parent)
                return MoveMath.GetRelativeFutureVelocity(a, at) - MoveMath.GetRelativeFutureVelocity(b, at);
            return MoveMath.GetAbsoluteFutureVelocity(a, at) - MoveMath.GetAbsoluteFutureVelocity(b, at);
        }
    }
}

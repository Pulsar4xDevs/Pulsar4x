using System;
using Pulsar4X.Damage.Abstractions;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Point defence: ships with <see cref="PointDefenceAtb"/> mounts and a <see cref="PointDefenceDB"/> mode shoot
    /// down hostile missiles in flight. <see cref="MissileGuidanceProcessor"/> calls <see cref="Engage"/> before it
    /// checks a missile for detonation, so in each guidance tick every defender fires once, before any missile of
    /// that tick can hit or release its submunitions.
    ///
    /// A pass looks at the straight line each missile flew since its last guidance sample, relative to the defender.
    /// A mount can fire at a missile for the part of that line inside its range, up to the moment the missile would
    /// detonate (its own fuze check against its own target). Missiles are taken most urgent first (soonest
    /// detonation or arrival), mounts longest reaching first. A mount fires <c>rate x window</c> shots (stochastic
    /// rounding), never more than <c>rate x tick</c> in a tick; each shot kills one missile of the salvo with
    /// <see cref="HitChance"/>. Shots stop as soon as the salvo is gone. A salvo reduced to nothing is destroyed at
    /// once, so it neither detonates nor releases anything. All draws come from a <see cref="Pcg32Random"/> seeded
    /// from the defender and the time.
    ///
    /// A defender engages only missiles it sees (<see cref="MissileTargeting.Sees"/>: a faction sensor contact, or one of
    /// its own sensors detecting the missile now), not every missile in the system. Each kill is logged to the
    /// defender's faction (<see cref="EventType.MissileShotDown"/>) and in the defender's log.
    ///
    /// Missiles are taken in the order of the ship's <see cref="PointDefenceDB.Priority"/> (default: most urgent first).
    /// After the mounts, launchers loaded with anti-missile interceptors fire at what is left, as the ship's
    /// <see cref="PointDefenceDB.Doctrine"/> allows (see <see cref="LaunchInterceptors"/>). Missiles flying at missiles
    /// (interceptors) are not shot at.
    /// </summary>
    public static class PointDefenceProcessor
    {
        /// <summary>A missile body of this radius or more is full size to a mount; smaller ones are hit less, by area.</summary>
        public const double ReferenceRadius_m = 0.1;
        /// <summary>The smallest size factor: a very small missile is still not untouchable.</summary>
        public const double MinSizeFactor = 0.05;

        /// <summary>Sets the point defence mode of <paramref name="entity"/>. False when it has no point defence.</summary>
        public static bool SetMode(Entity entity, PointDefenceMode mode)
        {
            if (!entity.TryGetDataBlob<PointDefenceDB>(out var db))
                return false;
            db.Mode = mode;
            return true;
        }

        /// <summary>
        /// Chance that one shot of <paramref name="mount"/> kills a missile closing at <paramref name="relativeSpeed_ms"/>
        /// with a body of <paramref name="missileRadius_m"/> (zero: unknown, full size):
        /// <c>effectiveness x min(1, tracking / speed) x min(1, (radius / reference)^2)</c>, the size factor no lower
        /// than <see cref="MinSizeFactor"/>, times <paramref name="bonus"/>, at most 1.
        /// </summary>
        public static double HitChance(PointDefenceAtb mount, double relativeSpeed_ms, double missileRadius_m, double bonus = 1)
        {
            double tracking = relativeSpeed_ms > mount.TrackingSpeed_ms ? mount.TrackingSpeed_ms / relativeSpeed_ms : 1;
            double size = 1;
            if (missileRadius_m > 0)
            {
                double r = missileRadius_m / ReferenceRadius_m;
                size = Math.Clamp(r * r, MinSizeFactor, 1);
            }
            return Math.Clamp(mount.Effectiveness * tracking * size * bonus, 0, 1);
        }

        /// <summary>
        /// The part of [0, <paramref name="dt"/>] in which <c>|p0 + v t| &lt;= range</c>, or null when there is none.
        /// </summary>
        public static (double start, double end)? InRangeWindow(Vector3 p0, Vector3 v, double dt, double range_m)
        {
            double c = Vector3.Dot(p0, p0) - range_m * range_m;
            double a = Vector3.Dot(v, v);
            if (a < 1e-12)
                return c <= 0 ? (0, dt) : null;
            double b = 2 * Vector3.Dot(p0, v);
            double disc = b * b - 4 * a * c;
            if (disc < 0)
                return null;
            double sq = Math.Sqrt(disc);
            double t1 = Math.Max(0, (-b - sq) / (2 * a));
            double t2 = Math.Min(dt, (-b + sq) / (2 * a));
            if (t2 <= t1)
                return null;
            return (t1, t2);
        }

        /// <summary>
        /// Runs a point defence pass at <paramref name="now"/> for every defender in <paramref name="manager"/> that has
        /// not had one at that time. Returns the number of missiles killed.
        /// </summary>
        public static int Engage(EntityManager manager, DateTime now)
        {
            var defenders = new List<(Entity entity, PointDefenceDB db)>();
            foreach (var db in manager.GetAllDataBlobsOfType<PointDefenceDB>())
            {
                var e = db.OwningEntity;
                if (e != null && e.IsValid && db.LastEngagementTime != now)
                    defenders.Add((e, db));
            }
            if (defenders.Count == 0)
                return 0;
            defenders.Sort((x, y) => x.entity.Id.CompareTo(y.entity.Id));

            List<Incoming>? incoming = null;
            int kills = 0;
            // Strikes resolved on the missile by the damage engine this pass (MissileDamage.DetailedHitsPerPass); the rest are kills.
            int detailed = 0;
            foreach (var (defender, db) in defenders)
            {
                db.LastEngagementTime = now;
                if (!defender.TryGetDataBlob<PositionDB>(out var defenderPos))
                    continue;
                Vector3 defenderNow = defenderPos.AbsolutePosition;
                bool hadSample = db.HasSample;
                DateTime sampleTime = db.LastSampleTime;
                Vector3 samplePos = db.LastPosition_m;
                db.HasSample = true;
                db.LastSampleTime = now;
                db.LastPosition_m = defenderNow;

                var mounts = db.Mode == PointDefenceMode.Off ? new List<Mount>() : Mounts(defender);
                var launchers = db.Doctrine == InterceptorDoctrine.Hold ? new List<InterceptorLauncher>() : InterceptorLaunchers(defender);
                if (mounts.Count == 0 && launchers.Count == 0)
                    continue;

                incoming ??= Incoming.All(manager, now);
                var shots = new List<Shot>();
                foreach (var m in incoming)
                {
                    if (!m.Entity.IsValid || !IsHostile(manager.Game, defender.FactionOwnerID, m.Entity.FactionOwnerID))
                        continue;
                    // Only missiles the defender knows of: its faction's contacts or its own sensors now.
                    if (!MissileTargeting.Sees(defender, m.Entity))
                        continue;
                    bool atSelf = m.Guidance.TargetId == defender.Id;
                    bool defended = !atSelf && IsDefended(manager.Game, defender.FactionOwnerID, m.Target);
                    bool guns = atSelf || (db.Mode == PointDefenceMode.AreaDefence && defended);
                    bool intercept = atSelf || (db.Doctrine == InterceptorDoctrine.Free && defended);
                    if (!guns && !intercept)
                        continue;

                    // The defender where it was at the missile's last sample: exact when it is the missile's target,
                    // from its own sample when that was taken then, else taken as still.
                    Vector3 defenderThen = defenderNow;
                    if (atSelf)
                        defenderThen = m.Guidance.LastTargetPosition_m;
                    else if (hadSample && sampleTime == m.Guidance.LastSampleTime)
                        defenderThen = samplePos;

                    Vector3 p0 = m.Guidance.LastMissilePosition_m - defenderThen;
                    Vector3 v = (m.Position - defenderNow - p0) / m.Dt;
                    double mass = m.Entity.TryGetDataBlob<MassVolumeDB>(out var mv) ? mv.MassTotal * m.Count : 0;
                    var key = new TargetPriorityKey(m.Entity.Id, m.Urgency_s, mass, v.Length(), (p0 + v * m.Dt).Length());
                    shots.Add(new Shot(m, p0, v, atSelf, guns, intercept, key));
                }

                // By the ship's targeting priority; the default is most urgent first (soonest detonation, else soonest
                // arrival at its target). Ties by urgency, then id.
                shots.Sort((x, y) => TargetPriorityRules.Compare(db.Priority, x.Key, y.Key));

                // Mounts fire first; interceptors then go only for what they left.
                if (mounts.Count == 0)
                {
                    LaunchInterceptors(manager, defender, db, launchers, shots, now);
                    continue;
                }

                var rng = new Pcg32Random(SeedTree.Derive(MissileImpactBuilder.MakeSeed(defender.Id, now.Ticks), "point-defence", 0));
                double tick = incoming.Count > 0 ? incoming.Max(i => i.Dt) : 0;
                var budget = mounts.Select(mt => mt.Atb.ShotsPerSecond * tick).ToArray();
                bool finalFire = db.Mode == PointDefenceMode.FinalDefensiveFire;
                int defenderKills = 0, defenderShots = 0, missilesEngaged = 0;

                foreach (var s in shots)
                {
                    if (!s.Guns)
                        continue;
                    var m = s.Missile;
                    int shotsAt = 0, killsAt = 0;
                    double chance = 0;
                    for (int i = 0; i < mounts.Count && m.Entity.IsValid; i++)
                    {
                        var mount = mounts[i].Atb;
                        if (mount.FinalFireOnly && !s.AtSelf)
                            continue;
                        double range = finalFire ? mount.Range_m * PointDefenceDB.FinalFireRangeFraction : mount.Range_m;
                        var window = InRangeWindow(s.P0, s.V, m.Dt, range);
                        if (window == null)
                            continue;
                        double end = Math.Min(window.Value.end, m.Detonation_s);
                        double length = end - window.Value.start;
                        if (length <= 0)
                            continue;

                        double wanted = Math.Min(budget[i], mount.ShotsPerSecond * length);
                        int n = (int)Math.Floor(wanted + rng.NextDouble());
                        n = Math.Min(n, (int)Math.Ceiling(budget[i]));
                        if (n <= 0)
                            continue;

                        double p = HitChance(mount, s.V.Length(), m.Guidance.BodyRadius_m, finalFire ? PointDefenceDB.FinalFireAccuracyBonus : 1);
                        chance = Math.Max(chance, p);
                        int fired = 0, mountKills = 0;
                        while (fired < n && m.Count > 0)
                        {
                            fired++;
                            if (rng.NextDouble() < p)
                            {
                                // A strike: resolved on the missile while the pass has budget, else (and through the
                                // simple model) a kill. The seed is not drawn from rng, so the shots fall as before.
                                bool leaves = true;
                                if (mount.HasRound && detailed < MissileDamage.DetailedHitsPerPass)
                                {
                                    var round = MissileDamage.PointDefenceRound(m.Entity, mount, s.P0 + s.V * m.Dt, s.V, mounts[i].Name);
                                    var seed = SeedTree.Derive(MissileImpactBuilder.MakeSeed(defender.Id, now.Ticks), "point-defence-strike", detailed);
                                    var hit = MissileDamage.Resolve(m.Entity, new DamageEvent[] { round }, defender, mounts[i].Name, seed);
                                    if (hit.Detailed)
                                    {
                                        detailed++;
                                        if (hit.Outcome != MissileHitOutcome.Destroyed)
                                            ShipCombatLog.NoteMissileReport(m.Entity, $"struck by the {mounts[i].Name} of {ShipCombatLog.TargetNameForLauncher(m.Entity, defender)}: {hit.Describe()}.", now);
                                    }
                                    leaves = MissileDamage.Apply(m.Entity, hit, m.Count);
                                }
                                if (leaves)
                                {
                                    m.Count--;
                                    killsAt++;
                                    mountKills++;
                                }
                            }
                        }
                        if (mountKills > 0)
                            ShipCombatLog.NoteShotDown(defender, mounts[i].Name, m.Entity, mountKills, m.Count, now);
                        budget[i] = Math.Max(0, budget[i] - fired);
                        shotsAt += fired;
                        if (m.Count <= 0)
                        {
                            ShipCombatLog.NoteMissileReport(m.Entity, ShotDownText(m.Entity, defender, killsAt, 0), now);
                            m.Entity.Destroy();
                        }
                    }

                    if (shotsAt == 0)
                        continue;
                    if (m.Entity.IsValid && m.Entity.TryGetDataBlob<ProjectileInfoDB>(out var info))
                        info.Count = m.Count;
                    if (killsAt > 0 && m.Entity.IsValid)
                        ShipCombatLog.NoteMissileReport(m.Entity, ShotDownText(m.Entity, defender, killsAt, m.Count), now);
                    missilesEngaged++;
                    defenderShots += shotsAt;
                    defenderKills += killsAt;
                    db.Record(new PointDefenceEngagement
                    {
                        Time = now,
                        DefenderId = defender.Id,
                        MissileId = m.Entity.Id,
                        MissileTargetId = m.Guidance.TargetId,
                        MissileFactionId = m.Entity.FactionOwnerID,
                        Shots = shotsAt,
                        Kills = killsAt,
                        Destroyed = !m.Entity.IsValid,
                        HitChance = chance,
                    });
                }

                if (defenderShots > 0)
                    Publish(manager, defender, now, missilesEngaged, defenderShots, defenderKills);
                kills += defenderKills;
                if (launchers.Count > 0)
                    LaunchInterceptors(manager, defender, db, launchers, shots, now);
            }
            return kills;
        }

        /// <summary>An interceptor's reach must beat the incoming missile by this much, s.</summary>
        public const double InterceptMargin_s = 5;

        /// <summary>A working launcher loaded with an anti-missile design (<see cref="MissileTargetClass.Missile"/>).</summary>
        sealed record InterceptorLauncher(string Id, MissileLauncherAtb Atb, OrdnanceDesign Design);

        /// <summary>The working launchers of <paramref name="entity"/> loaded with interceptors, by component id.</summary>
        static List<InterceptorLauncher> InterceptorLaunchers(Entity entity)
        {
            var list = new List<InterceptorLauncher>();
            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                || !instances.TryGetComponentsByAttribute<MissileLauncherAtb>(out var components))
                return list;
            foreach (var instance in components)
            {
                if (!instance.IsEnabled || !instance.IsWorking || !instance.TryGetAbilityState<WeaponState>(out var state))
                    continue;
                if (state!.FireWeaponInstructions is MissileLauncherAtb atb && state.TryGetOrdnance(out var design)
                    && design.TargetClass == MissileTargetClass.Missile)
                    list.Add(new InterceptorLauncher(instance.UniqueID, atb, design));
            }
            return list.OrderBy(l => l.Id, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Interceptors (missile salvoes of the faction) in flight at each missile, counted over every ship's
        /// <see cref="PointDefenceDB.Interceptors"/> of faction <paramref name="factionId"/>, so two ships do not both
        /// cover the same missile. Dead interceptors are dropped from the lists first.
        /// </summary>
        internal static Dictionary<int, int> InterceptorsInFlight(EntityManager manager, int factionId)
        {
            var count = new Dictionary<int, int>();
            foreach (var db in manager.GetAllDataBlobsOfType<PointDefenceDB>())
            {
                if (db.OwningEntity == null || db.OwningEntity.FactionOwnerID != factionId)
                    continue;
                db.Interceptors.RemoveAll(a => !manager.TryGetGlobalEntityById(a.InterceptorId, out var e) || !e.IsValid);
                foreach (var a in db.Interceptors)
                {
                    manager.TryGetGlobalEntityById(a.InterceptorId, out var interceptor);
                    int n = interceptor.TryGetDataBlob<ProjectileInfoDB>(out var info) ? Math.Max(1, info.Count) : 1;
                    count[a.TargetId] = count.GetValueOrDefault(a.TargetId) + n;
                }
            }
            return count;
        }

        /// <summary>
        /// Launches interceptors at the missiles in <paramref name="shots"/> the doctrine covers, in their order: each
        /// missile of a salvo wants <see cref="PointDefenceDB.ShotsPerIncoming"/> interceptors in flight, less those the
        /// faction already has at it. A launcher fires one interceptor and is then not ready for its reload time; it fires
        /// only when its interceptor (launch speed plus the boost Δv) can reach the missile at least
        /// <see cref="InterceptMargin_s"/> before the missile detonates or arrives. Returns the number launched.
        /// </summary>
        static int LaunchInterceptors(EntityManager manager, Entity defender, PointDefenceDB db, List<InterceptorLauncher> launchers,
            List<Shot> shots, DateTime now)
        {
            var inFlight = InterceptorsInFlight(manager, defender.FactionOwnerID);
            int shotsPerIncoming = Math.Clamp(db.ShotsPerIncoming, 1, PointDefenceDB.MaxShotsPerIncoming);
            int launched = 0;
            foreach (var s in shots)
            {
                var m = s.Missile;
                if (!s.Intercept || !m.Entity.IsValid || m.Urgency_s >= double.MaxValue)
                    continue;
                double timeLeft = m.Urgency_s - m.Dt;
                int need = m.Count * shotsPerIncoming - inFlight.GetValueOrDefault(m.Entity.Id);
                Vector3 relPos = s.P0 + s.V * m.Dt;
                foreach (var l in launchers)
                {
                    if (need <= 0)
                        break;
                    if (db.LauncherReadyAt.TryGetValue(l.Id, out var ready) && ready > now)
                        continue;
                    double speed = l.Atb.LaunchSpeedFor(l.Design.WetMass) + l.Design.DeltaV_ms * MissileGuidanceDB.DefaultBoostFraction;
                    var (_, reach_s) = MissileGuidance.InterceptDirection(relPos, s.V, speed);
                    if (!(reach_s <= timeLeft - InterceptMargin_s))
                        continue;
                    var interceptor = MissileProcessor.LaunchMissile(defender, m.Entity, l.Atb, l.Design, 1);
                    if (interceptor == null)
                        continue;
                    db.Interceptors.Add(new InterceptorAssignment(interceptor.Id, m.Entity.Id));
                    db.LauncherReadyAt[l.Id] = now + TimeSpan.FromSeconds(Math.Max(1, l.Atb.ReloadTime));
                    inFlight[m.Entity.Id] = inFlight.GetValueOrDefault(m.Entity.Id) + 1;
                    need--;
                    launched++;
                }
            }
            return launched;
        }

        /// <summary>"shot down by point defence of X." or "2 shot down by point defence of X, 2 still flying."</summary>
        static string ShotDownText(Entity missile, Entity defender, int kills, int left)
        {
            string by = "point defence of " + ShipCombatLog.TargetNameForLauncher(missile, defender);
            return left <= 0 ? $"shot down by {by}." : $"{kills} shot down by {by}, {left} still flying.";
        }

        static void Publish(EntityManager manager, Entity defender, DateTime now, int engaged, int shots, int kills)
        {
            var type = kills > 0 ? EventType.TargetDestroyed : EventType.TargetMissed;
            string message = $"Point defence fired {shots} shots at {engaged} incoming missile group(s), {kills} missile(s) destroyed";
            manager.Game.Events.Publish(Event.Create(type, now, message, defender.FactionOwnerID, manager.ManagerID, defender.Id,
                new List<int> { defender.FactionOwnerID }));
        }

        /// <summary>A working point defence mount and its component's name, for the log.</summary>
        sealed record Mount(PointDefenceAtb Atb, string Name);

        /// <summary>The working point defence mounts of <paramref name="entity"/>, longest reaching first.</summary>
        static List<Mount> Mounts(Entity entity)
        {
            var mounts = new List<Mount>();
            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                || !instances.TryGetComponentsByAttribute<PointDefenceAtb>(out var list))
                return mounts;
            foreach (var instance in list)
            {
                if (instance.IsEnabled && instance.IsWorking
                    && instance.Design.AttributesByType.TryGetValue(typeof(PointDefenceAtb), out var atb))
                    mounts.Add(new Mount((PointDefenceAtb)atb, instance.Design.Name));
            }
            return mounts.OrderByDescending(m => m.Atb.Range_m).ToList();
        }

        /// <summary>
        /// Faction <paramref name="factionId"/> shoots at missiles of <paramref name="otherFactionId"/>: another faction
        /// it is Hostile to, or has no stance toward.
        /// </summary>
        public static bool IsHostile(Game game, int factionId, int otherFactionId)
        {
            if (otherFactionId == factionId)
                return false;
            if (game.Factions.TryGetValue(factionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info)
                && info.Stances.TryGetValue(otherFactionId, out var stance))
                return stance == FactionStance.Hostile;
            return true;
        }

        /// <summary>Area defence covers <paramref name="target"/>: it is of the defender's faction, or one it is Friendly or Allied with.</summary>
        static bool IsDefended(Game game, int factionId, Entity target)
        {
            if (target.FactionOwnerID == factionId)
                return true;
            return game.Factions.TryGetValue(factionId, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var info)
                && info.Stances.TryGetValue(target.FactionOwnerID, out var stance)
                && stance is FactionStance.Friendly or FactionStance.Allied;
        }

        /// <summary>A missile entity a pass may shoot at, with what it does in this tick.</summary>
        sealed class Incoming
        {
            public Entity Entity = null!;
            public MissileGuidanceDB Guidance = null!;
            public Entity Target = null!;
            public Vector3 Position;
            /// <summary>Seconds since its last sample.</summary>
            public double Dt;
            /// <summary>Seconds after its last sample at which it detonates; infinity when it does not this tick.</summary>
            public double Detonation_s;
            /// <summary>Detonation time, else estimated time to reach its target, from its last sample.</summary>
            public double Urgency_s;
            /// <summary>Missiles left in the salvo.</summary>
            public int Count;

            /// <summary>
            /// Every live missile in <paramref name="manager"/> with a sample before <paramref name="now"/> and a live
            /// target, by id. An interceptor (a missile flying at another missile) threatens no ship and is left out.
            /// </summary>
            public static List<Incoming> All(EntityManager manager, DateTime now)
            {
                var list = new List<Incoming>();
                foreach (var g in manager.GetAllDataBlobsOfType<MissileGuidanceDB>())
                {
                    var e = g.OwningEntity;
                    if (e == null || !e.IsValid || !g.HasSample || g.LastSampleTime >= now
                        || !e.TryGetDataBlob<PositionDB>(out var pos)
                        || !manager.TryGetGlobalEntityById(g.TargetId, out var target) || !target.IsValid
                        || !target.TryGetDataBlob<PositionDB>(out var targetPos)
                        || target.HasDataBlob<MissileGuidanceDB>())
                        continue;

                    double dt = (now - g.LastSampleTime).TotalSeconds;
                    Vector3 missileNow = pos.AbsolutePosition;
                    Vector3 targetNow = targetPos.AbsolutePosition;

                    // The same fuze check MissileGuidanceProcessor.TryDetonate runs.
                    Vector3 r0 = g.LastMissilePosition_m - g.LastTargetPosition_m;
                    Vector3 r1 = missileNow - targetNow;
                    Vector3 v = (r1 - r0) / dt;
                    double targetRadius = target.TryGetDataBlob<MassVolumeDB>(out var tmv) ? tmv.RadiusInM : 0;
                    double timerRemaining = g.FuzeTimer_s - (g.LastSampleTime - g.LaunchTime).TotalSeconds;
                    var ca = MissileClosestApproach.Solve(r0, v, dt, new MissileFuze(targetRadius + g.BodyRadius_m, g.ProximityRadius_m, timerRemaining));
                    double detonation = ca.Detonates ? ca.DetonationTime_s : double.PositiveInfinity;

                    double urgency = detonation;
                    if (!ca.Detonates)
                    {
                        double closing = MissileGuidance.ClosingSpeed_ms(r1, v);
                        urgency = closing > 0 ? dt + r1.Length() / closing : double.MaxValue;
                    }

                    list.Add(new Incoming
                    {
                        Entity = e,
                        Guidance = g,
                        Target = target,
                        Position = missileNow,
                        Dt = dt,
                        Detonation_s = detonation,
                        Urgency_s = urgency,
                        Count = e.TryGetDataBlob<ProjectileInfoDB>(out var info) ? Math.Max(1, info.Count) : 1,
                    });
                }
                list.Sort((x, y) => x.Entity.Id.CompareTo(y.Entity.Id));
                return list;
            }
        }

        /// <summary>A missile one defender covers: its line relative to the defender, and whether its mounts (Guns) and its interceptors may take it.</summary>
        sealed record Shot(Incoming Missile, Vector3 P0, Vector3 V, bool AtSelf, bool Guns, bool Intercept, TargetPriorityKey Key);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Anti-missile interceptors: the burst against a missile salvo (<see cref="MissileInterceptResolver"/>), the
    /// targeting priority rules, and point defence launching interceptors (reach, doctrine, shots per incoming, no overkill).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class AntiMissileTests
    {
        static MissileWarheadSpec Frag(int count, double cone_deg) => new()
        {
            Kind = MissileWarheadKind.Explosive,
            Trigger = TriggerTypes.Prox,
            TntEquivalent_kg = 2,
            FragmentMass_kg = 0.01,
            FragmentCount = count,
            FragmentConeAngle_deg = cone_deg,
            Standoff_m = 15,
        };

        /// <summary>An interceptor bursting 10 m behind its target, closing at <paramref name="closing_ms"/>.</summary>
        static MissileDetonationResult Burst(ulong seed, Vector3 facing, double closing_ms = 2000,
            MissileDetonationTrigger trigger = MissileDetonationTrigger.Proximity, params MissileWarheadSpec[] warheads)
            => MissileImpactBuilder.Build(new MissileDetonationContext
            {
                Trigger = trigger,
                DetonationOffset_m = new Vector3(-10, 0, 0),
                RelativeVelocity_ms = new Vector3(closing_ms, 0, 0),
                Facing = facing,
                MissileMass_kg = 20,
                MissileRadius_m = 0.08,
                MissileLength_m = 1,
                Warheads = warheads.Length > 0 ? warheads : new[] { Frag(500, 30) },
                Seed = seed,
            });

        // ---- the resolver ----

        [Test]
        public void Resolver_ADenseBurst_KillsSeveralOfASalvo_TheSameWayEveryTime()
        {
            double toughness = MissileInterceptResolver.Toughness_J(30, 1);
            var first = MissileInterceptResolver.Resolve(Burst(99, Vector3.UnitX), 5, 0.1, 2, toughness);
            var second = MissileInterceptResolver.Resolve(Burst(99, Vector3.UnitX), 5, 0.1, 2, toughness);

            Assert.That(first, Is.EqualTo(second), "seeded from the detonation");
            Assert.That(first.Hits, Is.GreaterThan(0));
            Assert.That(first.Kills, Is.GreaterThanOrEqualTo(2), "the hits splash over the salvo");
            Assert.That(first.Kills + first.Left, Is.EqualTo(5));
        }

        [Test]
        public void Resolver_FragmentsThrownAway_DoNothing_AContactBurst_KillsOne()
        {
            double toughness = MissileInterceptResolver.Toughness_J(30, 1);
            // Matched speed, warhead facing away: every fragment flies off.
            var away = MissileInterceptResolver.Resolve(Burst(3, -Vector3.UnitX, closing_ms: 0), 4, 0.1, 2, toughness);
            Assert.That(away, Is.EqualTo(new MissileInterceptOutcome(0, 0, 4)));

            // No warhead, a contact at 2 km/s: the body alone.
            var contact = Burst(3, Vector3.UnitX, 2000, MissileDetonationTrigger.Contact, new MissileWarheadSpec { Kind = MissileWarheadKind.None });
            var rammed = MissileInterceptResolver.Resolve(contact, 4, 0.1, 2, toughness);
            Assert.That(rammed.Kills, Is.EqualTo(1), "the body hits one missile");
            Assert.That(rammed.Left, Is.EqualTo(3));
        }

        [Test]
        public void Toughness_GrowsWithMassAndHitsToKill_AndClusterWithCount()
        {
            Assert.That(MissileInterceptResolver.Toughness_J(20, 2), Is.EqualTo(2 * MissileInterceptResolver.Toughness_J(20, 1)));
            Assert.That(MissileInterceptResolver.Toughness_J(20, 0), Is.EqualTo(MissileInterceptResolver.Toughness_J(20, MissileInterceptResolver.MinHitsToKill)));
            Assert.That(MissileInterceptResolver.ClusterRadius_m(0.1, 2, 4), Is.EqualTo(2 * MissileInterceptResolver.ClusterRadius_m(0.1, 2, 1)).Within(1e-12));
        }

        // ---- targeting priority ----

        [Test]
        public void TargetingPriority_OrdersByItsRule_ThenUrgency_ThenId()
        {
            var heavyFarSlow = new TargetPriorityKey(1, Urgency_s: 30, Mass_kg: 500, Speed_ms: 1000, Distance_m: 90_000);
            var lightNearFast = new TargetPriorityKey(2, Urgency_s: 20, Mass_kg: 50, Speed_ms: 9000, Distance_m: 10_000);
            var middle = new TargetPriorityKey(3, Urgency_s: 10, Mass_kg: 200, Speed_ms: 4000, Distance_m: 40_000);
            var keys = new[] { heavyFarSlow, lightNearFast, middle };

            int[] Order(TargetingPriority p) => keys.OrderBy(k => k, Comparer<TargetPriorityKey>.Create((a, b) => TargetPriorityRules.Compare(p, a, b))).Select(k => k.EntityId).ToArray();

            Assert.That(Order(TargetingPriority.Threat), Is.EqualTo(new[] { 3, 2, 1 }));
            Assert.That(Order(TargetingPriority.Largest), Is.EqualTo(new[] { 1, 3, 2 }));
            Assert.That(Order(TargetingPriority.Smallest), Is.EqualTo(new[] { 2, 3, 1 }));
            Assert.That(Order(TargetingPriority.Fastest), Is.EqualTo(new[] { 2, 3, 1 }));
            Assert.That(Order(TargetingPriority.Closest), Is.EqualTo(new[] { 2, 3, 1 }));
            Assert.That(Order(TargetingPriority.Furthest), Is.EqualTo(new[] { 1, 3, 2 }));

            var twin = middle with { EntityId = 0, Urgency_s = 10 };
            Assert.That(TargetPriorityRules.Compare(TargetingPriority.Largest, twin, middle), Is.LessThan(0), "a tie goes to the lower id");
            Assert.That(TargetPriorityRules.Compare(TargetingPriority.Largest, middle with { Urgency_s = 5 }, middle), Is.LessThan(0), "then the more urgent");
        }

        // ---- the engagement loop ----

        sealed class Rig
        {
            public OrdnanceTestKit Kit = null!;
            /// <summary>The faction that fires the incoming missiles. The defender is the kit's faction.</summary>
            public Entity Enemy = null!;
            public Entity Defender = null!;
            public PointDefenceDB Pd = null!;
            public OrdnanceDesign Interceptor = null!;
            public OrdnanceDesign Dart = null!;
            public MissileLauncherAtb Launcher = null!;
            public DateTime Now;

            public long Stock => (Defender.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStored(Interceptor, false);

            public List<MissileGuidanceDB> InterceptorsAt(Entity missile)
                => Defender.Manager!.GetAllDataBlobsOfType<MissileGuidanceDB>().Where(g => g.TargetId == missile.Id).ToList();

            /// <summary>
            /// A salvo of the enemy's darts at <paramref name="target"/>: at target + from five seconds ago, at
            /// target + to now, with its parts installed as a launched missile has them.
            /// </summary>
            public Entity Incoming(Entity target, Vector3 from, Vector3 to, int count = 1)
            {
                var missile = Kit.MissileInFlight(Dart, target, from);
                missile.FactionOwnerID = Enemy.Id;
                if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                positionDB.AbsolutePosition = targetPositionDB.AbsolutePosition + to;
                if (!missile.TryGetDataBlob<ProjectileInfoDB>(out var projectileInfoDB)) throw new KeyNotFoundException(nameof(ProjectileInfoDB));
                projectileInfoDB.Count = count;
                missile.SetDataBlob(new ComponentInstancesDB());
                foreach (var (part, n) in Dart.Components)
                    missile.AddComponent(part, n);
                if (!missile.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
                newtonThrustAbilityDB.SetFuel(Dart.WetMass - Dart.DryMass, Dart.WetMass);
                return missile;
            }
        }

        /// <summary>
        /// A ship of the kit's faction with two launchers loaded with a 15 m prox-frag interceptor (target class Missile),
        /// ten in the hold, and point defence state; no PD mounts. The enemy fires the incoming missiles.
        /// </summary>
        static Rig MakeRig()
        {
            var kit = OrdnanceTestKit.Quickstart();
            kit.Info.Data.Unlock("missile-launcher");
            kit.Info.Data.Unlock("ordnance-cargo-hold");
            // The fuze is on the seeker (electronics suite): proximity at 15 m. A data link to the defender (100 km): an
            // interceptor whose missile is gone turns on one its launcher sees (missiles are found by their profile).
            var seeker = kit.Part("missile-electronics-suite", d =>
            {
                d.ComponentDesignProperties["Trigger Type"].SetValueFromInput((int)TriggerTypes.Prox);
                d.ComponentDesignProperties["Proximity Standoff"].SetValueFromInput(15);
                d.ComponentDesignProperties["Target Class"].SetValueFromInput((int)MissileTargetClass.Missile);
                d.ComponentDesignProperties["Parent Data Link"].SetValueFromInput(1);
                d.ComponentDesignProperties["Data Link Range"].SetValueFromInput(100);
            });
            var interceptor = kit.Missile("interceptor", 40, (kit.Srb(), 1), (kit.Explosive(), 1), (seeker, 1));
            Assume.That(interceptor.IsValid, Is.True, string.Join("; ", interceptor.ValidationErrors));
            Assume.That(interceptor.DeltaV_ms, Is.GreaterThan(500));

            var launcherDesign = kit.Part("missile-launcher", d =>
            {
                d.ComponentDesignProperties["Max Calibre"].SetValueFromInput(Math.Ceiling(interceptor.BodyDiameter_m * 1000) + 1);
                d.ComponentDesignProperties["Max Length"].SetValueFromInput(Math.Ceiling(interceptor.BodyLength_m) + 1);
                d.ComponentDesignProperties["Launch Velocity"].SetValueFromInput(20);
            });
            var parts = kit.ShipDesign.Components.ToList();
            parts.Add((launcherDesign, 2));
            parts.Add((kit.Part("ordnance-cargo-hold", _ => { }), 1));
            var design = new ShipDesign(kit.Info, "Interceptor Test", parts, kit.ShipDesign.Armor, "interceptor-test-" + Guid.NewGuid().ToString("N"));
            var defender = ShipFactory.CreateShip(design, kit.Faction, kit.Planet, "Defender");
            CargoTransferProcessor.AddStartingCount(defender, interceptor, 10);

            if (!defender.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            foreach (var tube in componentInstancesDB.AllComponents.Values.Where(c => c.Design == launcherDesign))
                Assert.That(tube.GetAbilityState<WeaponState>().AssignOrdnance(interceptor), Is.True);
            var pd = new PointDefenceDB();
            defender.SetDataBlob(pd);

            return new Rig
            {
                Kit = kit,
                Enemy = kit.Enemy(),
                Defender = defender,
                Pd = pd,
                Interceptor = interceptor,
                Dart = kit.Missile("dart", 20, (kit.Srb(), 1), (kit.Explosive(), 1)),
                Launcher = launcherDesign.GetAttribute<MissileLauncherAtb>(),
                Now = defender.StarSysDateTime,
            };
        }

        [Test]
        public void Interceptors_LaunchShotsPerIncoming_AndDoNotOverkill()
        {
            var rig = MakeRig();
            // 59 km out closing at 200 m/s: five minutes to go.
            var incoming = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));

            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now);

            var sent = rig.InterceptorsAt(incoming);
            Assert.That(sent, Has.Count.EqualTo(PointDefenceDB.DefaultShotsPerIncoming), "one per launcher, two wanted");
            Assert.That(sent.Select(g => g.OwningEntity!.FactionOwnerID), Is.All.EqualTo(rig.Defender.FactionOwnerID));
            Assert.That(sent.Select(g => g.ProximityRadius_m), Is.All.EqualTo(15), "the seeker's fuze standoff");
            Assert.That(rig.Pd.Interceptors.Select(a => a.TargetId), Is.All.EqualTo(incoming.Id));
            Assert.That(rig.Stock, Is.EqualTo(8));

            // Reloaded and still two in flight at the one missile: nothing more goes.
            var later = rig.Now + TimeSpan.FromSeconds(rig.Launcher.ReloadTime + 1);
            PointDefenceProcessor.Engage(rig.Defender.Manager!, later);
            Assert.That(rig.InterceptorsAt(incoming), Has.Count.EqualTo(2));
            Assert.That(rig.Stock, Is.EqualTo(8));

            // A salvo of three wants six: the two ready launchers send one each.
            var salvo = rig.Incoming(rig.Defender, new Vector3(0, 60_000, 0), new Vector3(0, 59_000, 0), count: 3);
            PointDefenceProcessor.Engage(rig.Defender.Manager!, later + TimeSpan.FromSeconds(1));
            Assert.That(rig.InterceptorsAt(salvo), Has.Count.EqualTo(2));
            Assert.That(rig.InterceptorsAt(incoming), Has.Count.EqualTo(2));
            Assert.That(rig.Stock, Is.EqualTo(6));
        }

        [Test]
        public void ShotsPerIncoming_One_SendsOne()
        {
            var rig = MakeRig();
            rig.Pd.ShotsPerIncoming = 1;
            var incoming = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now);
            Assert.That(rig.InterceptorsAt(incoming), Has.Count.EqualTo(1));
            Assert.That(rig.Stock, Is.EqualTo(9));
        }

        [Test]
        public void Interceptors_AreNotLaunchedAtAMissileTheyCannotReachInTime()
        {
            var rig = MakeRig();
            // 2 km out closing at 2 km/s: one second to go.
            var incoming = rig.Incoming(rig.Defender, new Vector3(12_000, 0, 0), new Vector3(2_000, 0, 0));
            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now);
            Assert.That(rig.InterceptorsAt(incoming), Is.Empty);
            Assert.That(rig.Stock, Is.EqualTo(10));
        }

        [Test]
        public void Doctrine_HoldNeverFires_TightOnlyForItsOwnShip_FreeForFriends()
        {
            var rig = MakeRig();
            var friend = rig.Kit.Ship(rig.Kit.Faction, "Friend");
            var atFriend = rig.Incoming(friend, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            var atSelf = rig.Incoming(rig.Defender, new Vector3(0, 60_000, 0), new Vector3(0, 59_000, 0));

            rig.Pd.Doctrine = InterceptorDoctrine.Hold;
            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now);
            Assert.That(rig.Stock, Is.EqualTo(10));

            rig.Pd.Doctrine = InterceptorDoctrine.Tight;
            rig.Pd.ShotsPerIncoming = 1;
            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now + TimeSpan.FromSeconds(1));
            Assert.That(rig.InterceptorsAt(atSelf), Has.Count.EqualTo(1));
            Assert.That(rig.InterceptorsAt(atFriend), Is.Empty);

            rig.Pd.Doctrine = InterceptorDoctrine.Free;
            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now + TimeSpan.FromSeconds(2));
            Assert.That(rig.InterceptorsAt(atFriend), Has.Count.EqualTo(1), "the second launcher covers the friend");
        }

        [Test]
        public void EnemyPointDefence_IgnoresInterceptors()
        {
            var rig = MakeRig();
            var incoming = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now);
            Assume.That(rig.InterceptorsAt(incoming), Is.Not.Empty);

            // The enemy fits a ship with a PD gun in Area Defence; the interceptors fly at its missile.
            rig.Kit.Info.Data.Unlock("point-defence-mount");
            var gunship = rig.Kit.Ship(rig.Enemy, "Gunship");
            gunship.AddComponent(rig.Kit.Part("point-defence-mount", _ => { }));
            PointDefenceProcessor.SetMode(gunship, PointDefenceMode.AreaDefence);
            foreach (var g in rig.InterceptorsAt(incoming))
            {
                g.HasSample = true;
                g.LastSampleTime = rig.Now;
                if (!gunship.TryGetDataBlob<PositionDB>(out var gunshipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                g.LastMissilePosition_m = gunshipPositionDB.AbsolutePosition + new Vector3(1000, 0, 0);
                if (!incoming.TryGetDataBlob<PositionDB>(out var incomingPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                g.LastTargetPosition_m = incomingPositionDB.AbsolutePosition;
            }

            PointDefenceProcessor.Engage(rig.Defender.Manager!, rig.Now + TimeSpan.FromSeconds(5));
            if (!gunship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(pointDefenceDB.Engagements, Is.Empty);
        }

        [Test]
        public void AnInterceptorThatRamsAMissile_DestroysIt_AndReportsIt()
        {
            var rig = MakeRig();
            var incoming = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            rig.Kit.Game.Settings.DamageEngineId = SimpleDamageEngine.EngineId;
            MissileImpactSinks.Register(rig.Kit.Game, new DamageMissileImpactSink(rig.Kit.Game));

            // A contact-fuzed interceptor of the kit's faction flying straight through the missile: the body strikes it.
            var contactSeeker = rig.Kit.Fuze(TriggerTypes.Contact, targetClass: MissileTargetClass.Missile);
            var rammer = rig.Kit.Missile("rammer", 40, (rig.Kit.Srb(), 1), (rig.Kit.Explosive(), 1), (contactSeeker, 1));
            Assume.That(rammer.TargetClass, Is.EqualTo(MissileTargetClass.Missile));
            var interceptor = rig.Kit.MissileInFlight(rammer, incoming, new Vector3(-1_000, 0, 0));
            new MissileGuidanceProcessor().ProcessEntity(interceptor, 5);

            Assert.That(interceptor.IsValid, Is.False, "the interceptor detonated");
            Assert.That(incoming.IsValid, Is.False, "the missile was destroyed");
        }

        // ---- retargeting ----

        /// <summary>
        /// One of the defender's interceptors flying at <paramref name="target"/> (on it now, 1 km short five seconds ago),
        /// fuelled, recorded as the defender's, with point defence holding fire so nothing else launches.
        /// </summary>
        static Entity InterceptorAt(Rig rig, Entity target)
        {
            rig.Pd.Doctrine = InterceptorDoctrine.Hold;
            var interceptor = rig.Kit.MissileInFlight(rig.Interceptor, target, new Vector3(-1_000, 0, 0));
            interceptor.SetDataBlob(new ComponentInstancesDB());
            foreach (var (part, n) in rig.Interceptor.Components)
                interceptor.AddComponent(part, n);
            if (!interceptor.TryGetDataBlob<NewtonThrustAbilityDB>(out var interceptorNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
            interceptorNewtonThrustAbilityDB.SetFuel(rig.Interceptor.WetMass - rig.Interceptor.DryMass, rig.Interceptor.WetMass);
            if (!interceptor.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            missileGuidanceDB.LaunchedById = rig.Defender.Id;
            var suite = ElectronicsSuite.Of(rig.Interceptor.Components)!;
            if (!interceptor.TryGetDataBlob<MissileGuidanceDB>(out var interceptorMissileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            interceptorMissileGuidanceDB.ParentLink = suite.ParentLink;
            if (!interceptor.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB2)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            missileGuidanceDB2.LinkRange_m = suite.LinkRange_m;
            rig.Pd.Interceptors.Add(new InterceptorAssignment(interceptor.Id, target.Id));
            return interceptor;
        }

        static void MoveTo(Entity missile, Vector3 position)
        {
            if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var g)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            if (!missile.TryGetDataBlob<PositionDB>(out var missilePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 shift = position - missilePositionDB.AbsolutePosition;
            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition = position;
            g.LastMissilePosition_m += shift;
        }

        [Test]
        public void AnInterceptorWhoseMissileIsGone_TurnsOnTheNearestHostileMissile_NotAFriendlyOne()
        {
            var rig = MakeRig();
            var first = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            var second = rig.Incoming(rig.Defender, new Vector3(60_000, 12_000, 0), new Vector3(59_000, 12_000, 0));
            var interceptor = InterceptorAt(rig, first);
            if (!interceptor.TryGetDataBlob<PositionDB>(out var interceptorPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 here = interceptorPositionDB.AbsolutePosition;

            // Closer than the hostile missile: one of the kit faction's own missiles, flying at an enemy ship.
            var friendly = rig.Kit.MissileInFlight(rig.Dart, rig.Kit.Ship(rig.Enemy, "Enemy"), new Vector3(1_000, 0, 0));
            MoveTo(friendly, here + new Vector3(0, 2_000, 0));
            // And an enemy interceptor flying at a missile: no threat to a ship.
            var enemyInterceptor = rig.Incoming(rig.Defender, new Vector3(60_000, 3_000, 0), new Vector3(59_000, 3_000, 0));
            if (!enemyInterceptor.TryGetDataBlob<MissileGuidanceDB>(out var enemyInterceptorMissileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            enemyInterceptorMissileGuidanceDB.TargetId = friendly.Id;

            first.Destroy();
            new MissileGuidanceProcessor().ProcessEntity(interceptor, 5);

            if (!interceptor.TryGetDataBlob<MissileGuidanceDB>(out var guidance)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            Assert.That(interceptor.IsValid, Is.True, "it did not self-destruct");
            Assert.That(guidance.TargetId, Is.EqualTo(second.Id));
            Assert.That(guidance.Phase, Is.EqualTo(MissileGuidancePhase.Terminal));
            if (!second.TryGetDataBlob<PositionDB>(out var secondPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.That(guidance.LastTargetPosition_m, Is.EqualTo(secondPositionDB.AbsolutePosition));
            Assert.That(rig.Pd.Interceptors, Is.EqualTo(new[] { new InterceptorAssignment(interceptor.Id, second.Id) }), "the assignment follows it");
        }

        [Test]
        public void AnInterceptorPrefersAMissileNoOtherInterceptorCovers()
        {
            var rig = MakeRig();
            var first = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            var covered = rig.Incoming(rig.Defender, new Vector3(60_000, 5_000, 0), new Vector3(59_000, 5_000, 0));
            var open = rig.Incoming(rig.Defender, new Vector3(60_000, 15_000, 0), new Vector3(59_000, 15_000, 0));
            var interceptor = InterceptorAt(rig, first);
            InterceptorAt(rig, covered);

            first.Destroy();
            new MissileGuidanceProcessor().ProcessEntity(interceptor, 5);

            if (!interceptor.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            Assert.That(missileGuidanceDB.TargetId, Is.EqualTo(open.Id), "the nearer one already has an interceptor");
        }

        [Test]
        public void AnInterceptorWithNothingInReach_StillSelfDestructs_AndAShipMissileNeverRetargets()
        {
            var rig = MakeRig();
            var first = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            rig.Incoming(rig.Defender, new Vector3(60_000, 0, 80_000), new Vector3(59_000, 0, 80_000)); // 80 km off: out of the retarget radius
            var interceptor = InterceptorAt(rig, first);
            first.Destroy();
            new MissileGuidanceProcessor().ProcessEntity(interceptor, 5);
            Assert.That(interceptor.IsValid, Is.False);

            // A ship missile whose target missile is gone does not turn on the hostile missile beside it.
            var second = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0));
            rig.Incoming(rig.Defender, new Vector3(60_000, 2_000, 0), new Vector3(59_000, 2_000, 0));
            var shipMissile = InterceptorAt(rig, second);
            if (!shipMissile.TryGetDataBlob<MissileGuidanceDB>(out var shipMissileMissileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            shipMissileMissileGuidanceDB.TargetClass = MissileTargetClass.Ship;
            second.Destroy();
            new MissileGuidanceProcessor().ProcessEntity(shipMissile, 5);
            Assert.That(shipMissile.IsValid, Is.False);
        }

        [Test]
        public void APartialIntercept_TakesTheKillsOffTheSalvo()
        {
            var rig = MakeRig();
            var incoming = rig.Incoming(rig.Defender, new Vector3(60_000, 0, 0), new Vector3(59_000, 0, 0), count: 4);
            var sink = new DamageMissileImpactSink(rig.Kit.Game);

            // One interceptor body striking a salvo of four kills one of them.
            var result = MissileImpactBuilder.Build(new MissileDetonationContext
            {
                MissileEntityId = -1,
                TargetEntityId = incoming.Id,
                LaunchedByEntityId = rig.Defender.Id,
                Trigger = MissileDetonationTrigger.Contact,
                DetonationTime = rig.Now,
                RelativeVelocity_ms = new Vector3(3000, 0, 0),
                Facing = Vector3.UnitX,
                MissileMass_kg = 40,
                MissileRadius_m = 0.1,
                MissileLength_m = 1,
                Seed = 11,
            });
            sink.OnMissileDetonation(result);

            Assert.That(incoming.IsValid, Is.True);
            if (!incoming.TryGetDataBlob<ProjectileInfoDB>(out var incomingProjectileInfoDB)) throw new KeyNotFoundException(nameof(ProjectileInfoDB));
            Assert.That(incomingProjectileInfoDB.Count, Is.EqualTo(3));
        }
    }
}

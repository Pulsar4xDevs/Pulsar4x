using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// Point defence: the basemod mounts, the hit chance and range window, modes, target choice, and missiles shot
    /// down in the guidance tick before they hit or release submunitions.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class PointDefenceTests
    {
        static OrdnanceDesign Dart(OrdnanceTestKit kit, string name = "dart")
            => kit.Missile(name, 20, (kit.Srb(), 1), (kit.Explosive(), 1));

        static ComponentDesign Mount(OrdnanceTestKit kit, string template = "point-defence-mount", int? rate = null, int? range_km = null)
        {
            kit.Info.Data.Unlock(template);
            return kit.Part(template, d =>
            {
                if (rate != null)
                    d.ComponentDesignProperties["Rate of Fire"].SetValueFromInput(rate.Value);
                if (range_km != null)
                    d.ComponentDesignProperties["Range"].SetValueFromInput(range_km.Value);
            });
        }

        /// <summary>A ship of <paramref name="owner"/> fitted with <paramref name="mount"/>, in <paramref name="mode"/>.</summary>
        static Entity Defender(OrdnanceTestKit kit, Entity owner, string name, ComponentDesign mount, PointDefenceMode mode, int count = 1)
        {
            var ship = kit.Ship(owner, name);
            ship.AddComponent(mount, count);
            Assert.That(PointDefenceProcessor.SetMode(ship, mode), Is.True);
            return ship;
        }

        /// <summary>A missile of the kit's faction at <paramref name="target"/>: at target + from five seconds ago, at target + to now.</summary>
        static Entity Missile(OrdnanceTestKit kit, OrdnanceDesign design, Entity target, Vector3 from, Vector3 to)
        {
            var missile = kit.MissileInFlight(design, target, from);
            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition = targetPositionDB.AbsolutePosition + to;
            return missile;
        }

        static RecordingImpactSink Sink(OrdnanceTestKit kit)
        {
            var sink = new RecordingImpactSink(new DamageMissileImpactSink(kit.Game));
            MissileImpactSinks.Register(kit.Game, sink);
            return sink;
        }

        // ---- template, formula and geometry ----

        [Test]
        public void Templates_LoadAndBuildPointDefenceAttributes()
        {
            var kit = OrdnanceTestKit.Bare();
            var ciws = (PointDefenceAtb)Mount(kit, "ciws-turret").AttributesByType[typeof(PointDefenceAtb)];
            Assert.That(ciws.FinalFireOnly, Is.True);
            Assert.That(ciws.Range_m, Is.EqualTo(5_000).Within(1e-9));
            Assert.That(ciws.TrackingSpeed_ms, Is.EqualTo(15_000).Within(1e-9));
            Assert.That(ciws.ShotsPerSecond, Is.EqualTo(50).Within(1e-9));
            Assert.That(ciws.Effectiveness, Is.EqualTo(0.05).Within(1e-9));

            var pd = (PointDefenceAtb)Mount(kit, rate: 8, range_km: 40).AttributesByType[typeof(PointDefenceAtb)];
            Assert.That(pd.FinalFireOnly, Is.False);
            Assert.That(pd.Range_m, Is.EqualTo(40_000).Within(1e-9));
            Assert.That(pd.TrackingSpeed_ms, Is.EqualTo(10_000).Within(1e-9));
            Assert.That(pd.ShotsPerSecond, Is.EqualTo(8).Within(1e-9));
            Assert.That(pd.Effectiveness, Is.EqualTo(0.25).Within(1e-9));
        }

        [Test]
        public void HitChance_FallsWithSpeedPastTracking_AndWithSmallBodies()
        {
            var mount = new PointDefenceAtb(10_000, 5_000, 10, 0.4, false);
            Assert.That(PointDefenceProcessor.HitChance(mount, 4_000, 0.2), Is.EqualTo(0.4).Within(1e-12));
            Assert.That(PointDefenceProcessor.HitChance(mount, 10_000, 0.2), Is.EqualTo(0.2).Within(1e-12));
            Assert.That(PointDefenceProcessor.HitChance(mount, 4_000, 0.05), Is.EqualTo(0.1).Within(1e-12));
            Assert.That(PointDefenceProcessor.HitChance(mount, 4_000, 0.001), Is.EqualTo(0.4 * PointDefenceProcessor.MinSizeFactor).Within(1e-12));
            Assert.That(PointDefenceProcessor.HitChance(mount, 4_000, 2, 5), Is.EqualTo(1));
        }

        [Test]
        public void InRangeWindow_IsThePartOfTheLineInsideTheRange()
        {
            // From 30 km out straight through at 10 km/s over 5 s, range 10 km: inside from 2 s to 4 s.
            var w = PointDefenceProcessor.InRangeWindow(new Vector3(30_000, 0, 0), new Vector3(-10_000, 0, 0), 5, 10_000);
            Assert.That(w, Is.Not.Null);
            Assert.That(w!.Value.start, Is.EqualTo(2).Within(1e-9));
            Assert.That(w.Value.end, Is.EqualTo(4).Within(1e-9));

            // Already inside and slowing to a stop: inside the whole interval.
            var all = PointDefenceProcessor.InRangeWindow(new Vector3(5_000, 0, 0), Vector3.Zero, 5, 10_000);
            Assert.That(all, Is.EqualTo(((double, double)?)(0, 5)));

            // Passing 20 km abeam never comes within 10 km.
            Assert.That(PointDefenceProcessor.InRangeWindow(new Vector3(30_000, 20_000, 0), new Vector3(-10_000, 0, 0), 5, 10_000), Is.Null);
        }

        [Test]
        public void SetMode_WithoutPointDefence_IsFalse()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = kit.Ship(kit.Enemy(), "Unarmed");
            Assert.That(ship.HasDataBlob<PointDefenceDB>(), Is.False);
            Assert.That(PointDefenceProcessor.SetMode(ship, PointDefenceMode.AreaDefence), Is.False);

            ship.AddComponent(Mount(kit));
            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(pointDefenceDB.Mode, Is.EqualTo(PointDefenceDB.DefaultMode), "fitting a mount gives the ship point defence");
        }

        // ---- the guidance tick ----

        [Test]
        public void ModeOff_HoldsFire_AndTheMissileHits()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 20), PointDefenceMode.Off);
            var sink = Sink(kit);
            var missile = kit.MissileInFlight(Dart(kit), ship, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assert.That(sink.Results, Has.Count.EqualTo(1), "the missile detonated");
            if (!ship.TryGetDataBlob<PointDefenceDB>(out var shipPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(shipPointDefenceDB.Engagements, Is.Empty);
        }

        [Test]
        public void PointDefence_ShootsDownAMissileAtItsShip_BeforeImpact_AndLogsIt()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 20), PointDefenceMode.PointDefence);
            var sink = Sink(kit);
            var events = new List<Event>();
            kit.Game.Events.Subscribe(EventType.TargetDestroyed, events.Add);
            var missile = kit.MissileInFlight(Dart(kit), ship, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assert.That(missile.IsValid, Is.False, "shot down");
            Assert.That(sink.Results, Is.Empty, "no detonation, no damage");
            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            var record = pointDefenceDB.Engagements.Single();
            Assert.That(record.MissileId, Is.EqualTo(missile.Id));
            Assert.That(record.MissileTargetId, Is.EqualTo(ship.Id));
            Assert.That(record.Kills, Is.EqualTo(1));
            Assert.That(record.Destroyed, Is.True);
            Assert.That(record.Shots, Is.GreaterThanOrEqualTo(1));
            if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            double r = missileGuidanceDB.BodyRadius_m;
            Assert.That(r, Is.LessThan(PointDefenceProcessor.ReferenceRadius_m));
            Assert.That(record.HitChance, Is.EqualTo(0.25 * System.Math.Pow(r / PointDefenceProcessor.ReferenceRadius_m, 2)).Within(1e-9), "dart closes at 4 km/s, tracked fully, hit by its area");
            Assert.That(events.Count(e => e.EntityId == ship.Id), Is.EqualTo(1), "one log entry for the pass");
        }

        [Test]
        public void AShootDown_IsLogged_InTheDefendersLog_AndToItsFaction_NamingTheMountAndTheMissile()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 20), PointDefenceMode.PointDefence);
            Sink(kit);
            var events = new List<Event>();
            kit.Game.Events.Subscribe(EventType.MissileShotDown, events.Add);
            var missile = kit.MissileInFlight(Dart(kit), ship, new Vector3(20_000, 0, 0));
            if (!missile.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Names.NameDB));
            string missileName = nameDB.GetName(ship.FactionOwnerID);
            if (!ship.TryGetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Datablobs.ComponentInstancesDB));
            string mountName = componentInstancesDB.AllComponents.Values
                .Single(c => c.Design.AttributesByType.ContainsKey(typeof(PointDefenceAtb))).Design.Name;
            var now = ship.StarSysDateTime;

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assume.That(missile.IsValid, Is.False, "shot down");
            if (!ship.TryGetDataBlob<GameEngine.Engine.Orders.ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(GameEngine.Engine.Orders.ShipLogDB));
            var line = shipLogDB.Entries.Single(e => e.Group == GameEngine.Engine.Orders.ShipCombatLog.ShotDownGroup);
            Assert.That(line.Text, Is.EqualTo($"Shot down {missileName} with {mountName}."));
            Assert.That(line.At, Is.EqualTo(now));
            Assert.That(line.OtherEntityId, Is.EqualTo(missile.Id));
            var e = events.Single();
            Assert.That(e.FactionId, Is.EqualTo(ship.FactionOwnerID));
            Assert.That(e.EntityId, Is.EqualTo(ship.Id));
            Assert.That(e.StarDate, Is.EqualTo(now));
            Assert.That(e.Message, Is.EqualTo($"Defender: Shot down {missileName} with {mountName}."));
        }

        [Test]
        public void Missile_OutsideEngagementRange_IsNotEngaged()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 20, range_km: 10), PointDefenceMode.PointDefence);
            var missile = Missile(kit, Dart(kit), ship, new Vector3(40_000, 0, 0), new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assert.That(missile.IsValid, Is.True);
            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(pointDefenceDB.Engagements, Is.Empty);
        }

        [Test]
        public void SelfDefence_IgnoresMissilesAtOtherShips_AreaDefenceEngagesThem()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var mount = Mount(kit, rate: 20);
            var self = Defender(kit, enemy, "Self", mount, PointDefenceMode.PointDefence);
            var area = Defender(kit, enemy, "Area", mount, PointDefenceMode.AreaDefence);
            var escorted = kit.Ship(enemy, "Escorted");
            var sink = Sink(kit);
            var missile = kit.MissileInFlight(Dart(kit), escorted, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            Assert.That(missile.IsValid, Is.False);
            Assert.That(sink.Results, Is.Empty);
            if (!self.TryGetDataBlob<PointDefenceDB>(out var selfPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(selfPointDefenceDB.Engagements, Is.Empty);
            if (!area.TryGetDataBlob<PointDefenceDB>(out var areaPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(areaPointDefenceDB.Engagements.Single().MissileTargetId, Is.EqualTo(escorted.Id));
        }

        [Test]
        public void Ciws_InAreaDefence_StillFiresOnlyForItsOwnShip()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var ciws = Defender(kit, enemy, "CIWS", Mount(kit, "ciws-turret"), PointDefenceMode.AreaDefence);
            var escorted = kit.Ship(enemy, "Escorted");
            var missile = kit.MissileInFlight(Dart(kit), escorted, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            if (!ciws.TryGetDataBlob<PointDefenceDB>(out var ciwsPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(ciwsPointDefenceDB.Engagements, Is.Empty);
        }

        [Test]
        public void FriendlyMissiles_AreNeverEngaged()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ally = kit.Enemy("Ally");
            kit.Info.Stances.Remove(ally.Id);
            if (!ally.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
            factionInfoDB.Stances[kit.Faction.Id] = Pulsar4X.Api.FactionStance.Allied;
            var mount = Mount(kit, rate: 20);
            var allied = Defender(kit, ally, "Allied", mount, PointDefenceMode.AreaDefence);
            var own = Defender(kit, kit.Faction, "Own", mount, PointDefenceMode.AreaDefence);
            var sink = Sink(kit);
            // Odd, but it shows the rule: missiles of an allied faction or one's own are left alone.
            var m1 = kit.MissileInFlight(Dart(kit), allied, new Vector3(20_000, 0, 0));
            var m2 = kit.MissileInFlight(Dart(kit, "dart2"), own, new Vector3(0, 20_000, 0));

            new MissileGuidanceProcessor().ProcessManager(allied.Manager!, 5);

            if (!allied.TryGetDataBlob<PointDefenceDB>(out var alliedPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(alliedPointDefenceDB.Engagements, Is.Empty);
            if (!own.TryGetDataBlob<PointDefenceDB>(out var ownPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(ownPointDefenceDB.Engagements, Is.Empty);
            Assert.That(sink.Results, Has.Count.EqualTo(2));
        }

        [Test]
        public void MostUrgentMissile_IsEngagedFirst()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 1), PointDefenceMode.PointDefence);
            var dart = Dart(kit);
            // Made first (lower id) but still 15 km out: not urgent.
            var far = Missile(kit, dart, ship, new Vector3(0, 25_000, 0), new Vector3(0, 15_000, 0));
            // Hits this tick.
            var near = kit.MissileInFlight(dart, ship, new Vector3(20_000, 0, 0));
            Assert.That(far.Id, Is.LessThan(near.Id));

            PointDefenceProcessor.Engage(ship.Manager!, ship.StarSysDateTime);

            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            var records = pointDefenceDB.Engagements;
            Assert.That(records, Is.Not.Empty);
            Assert.That(records[0].MissileId, Is.EqualTo(near.Id));
            Assert.That(records.Sum(r => r.Shots), Is.LessThanOrEqualTo(5), "one shot a second for a five second tick");
        }

        [Test]
        public void DestroyedMissile_IsNotShotAgain_ByAnotherDefender()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var mount = Mount(kit, rate: 20);
            var first = Defender(kit, enemy, "First", mount, PointDefenceMode.PointDefence);
            var second = Defender(kit, enemy, "Second", mount, PointDefenceMode.AreaDefence);
            Assert.That(first.Id, Is.LessThan(second.Id));
            var missile = kit.MissileInFlight(Dart(kit), first, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(missile, 5);

            if (!first.TryGetDataBlob<PointDefenceDB>(out var firstPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            var record = firstPointDefenceDB.Engagements.Single();
            Assert.That(record.Destroyed, Is.True);
            Assert.That(record.Kills, Is.EqualTo(1));
            if (!second.TryGetDataBlob<PointDefenceDB>(out var secondPointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(secondPointDefenceDB.Engagements, Is.Empty, "no shots at a missile already gone");
        }

        [Test]
        public void SalvoEntity_LosesMissilesOneByOne_AndShotsStopWhenItIsGone()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 20), PointDefenceMode.PointDefence);
            var missile = kit.MissileInFlight(Dart(kit), ship, new Vector3(20_000, 0, 0));
            if (!missile.TryGetDataBlob<ProjectileInfoDB>(out var projectileInfoDB)) throw new KeyNotFoundException(nameof(ProjectileInfoDB));
            projectileInfoDB.Count = 3;

            PointDefenceProcessor.Engage(ship.Manager!, ship.StarSysDateTime);

            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            var record = pointDefenceDB.Engagements.Single();
            Assert.That(record.Kills, Is.EqualTo(3));
            Assert.That(record.Destroyed, Is.True);
            Assert.That(missile.IsValid, Is.False);
            Assert.That(record.Shots, Is.LessThan(100), "fire stops when the salvo is gone");
        }

        [Test]
        public void MirvBus_ShotDownBeforeRelease_ReleasesNothing()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 20), PointDefenceMode.PointDefence);
            var dart = Dart(kit);
            var bus = kit.Missile("bus", 50, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 4, 1000), 1));
            var carrier = kit.MissileInFlight(bus, ship, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(carrier, 5);

            Assert.That(carrier.IsValid, Is.False);
            if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            Assert.That(pointDefenceDB.Engagements.Single().Destroyed, Is.True);
            Assert.That(ship.Manager!.GetAllEntitiesWithDataBlob<MissileGuidanceDB>().Where(e => e.IsValid), Is.Empty, "nothing released");
        }

        [Test]
        public void ReleasedSubmunitions_AreEngaged_InTheNextPass()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var ship = Defender(kit, enemy, "Defender", Mount(kit, rate: 20), PointDefenceMode.Off, count: 4);
            kit.Ship(enemy, "Second");
            var sink = Sink(kit);
            var dart = Dart(kit);
            var bus = kit.Missile("bus", 50, (kit.Srb(), 1), (kit.Bay(dart.UniqueID, 4, 1000), 1));
            var carrier = kit.MissileInFlight(bus, ship, new Vector3(20_000, 0, 0));

            new MissileGuidanceProcessor().ProcessEntity(carrier, 5);
            var released = ship.Manager!.GetAllEntitiesWithDataBlob<MissileGuidanceDB>().Where(e => e.IsValid).ToList();
            Assert.That(released, Has.Count.EqualTo(4), "point defence off: the bus releases");

            // Point defence comes on; the next pass looks at the darts' flight since the release.
            if (!ship.TryGetDataBlob<PointDefenceDB>(out var db)) throw new KeyNotFoundException(nameof(PointDefenceDB));
            PointDefenceProcessor.SetMode(ship, PointDefenceMode.AreaDefence);
            db.LastEngagementTime = DateTime.MinValue;
            PointDefenceProcessor.Engage(ship.Manager, ship.StarSysDateTime);

            Assert.That(released.All(m => !m.IsValid), Is.True, "every dart shot down");
            Assert.That(db.Engagements.Select(r => r.MissileId), Is.EquivalentTo(released.Select(m => m.Id)));
            foreach (var m in released)
                new MissileGuidanceProcessor().ProcessEntity(m, 5);
            Assert.That(sink.Results, Is.Empty);
        }

        [Test]
        public void SameSetup_GivesTheSameIntercepts()
        {
            List<(int shots, int kills)> Run()
            {
                var kit = OrdnanceTestKit.Quickstart();
                var ship = Defender(kit, kit.Enemy(), "Defender", Mount(kit, rate: 2), PointDefenceMode.PointDefence);
                var dart = Dart(kit);
                for (int i = 0; i < 4; i++)
                {
                    var m = kit.MissileInFlight(dart, ship, new Vector3(20_000, 1_000 * i, 0));
                    if (!m.TryGetDataBlob<ProjectileInfoDB>(out var mProjectileInfoDB)) throw new KeyNotFoundException(nameof(ProjectileInfoDB));
                    mProjectileInfoDB.Count = 3;
                }
                PointDefenceProcessor.Engage(ship.Manager!, ship.StarSysDateTime);
                if (!ship.TryGetDataBlob<PointDefenceDB>(out var pointDefenceDB)) throw new KeyNotFoundException(nameof(PointDefenceDB));
                return pointDefenceDB.Engagements.Select(r => (r.Shots, r.Kills)).ToList();
            }

            var a = Run();
            var b = Run();
            Assert.That(a, Is.Not.Empty);
            Assert.That(b, Is.EqualTo(a));
        }
    }
}

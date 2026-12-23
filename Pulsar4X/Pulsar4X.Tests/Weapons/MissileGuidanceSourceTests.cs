using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The missile electronics suite's checkboxes and masses, and guidance on an estimate: dumbfire coasts, the data
    /// link passes on the fire control's track in range, an active seeker lights its target, and a guided missile that
    /// loses its target for the reacquire window self-destructs (docs/plans/sensor-rework.md).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MissileGuidanceSourceTests
    {
        static ComponentDesign Suite(OrdnanceTestKit kit, int parent = 0, int passive = 0, int active = 0, double linkRange_km = 10_000)
            => kit.Part("missile-electronics-suite", d =>
            {
                d.ComponentDesignProperties["Parent Data Link"].SetValueFromInput(parent);
                d.ComponentDesignProperties["Passive Seeker"].SetValueFromInput(passive);
                d.ComponentDesignProperties["Active Seeker"].SetValueFromInput(active);
                d.ComponentDesignProperties["Data Link Range"].SetValueFromInput(linkRange_km);
            });

        [Test]
        public void Suite_CheckboxesCombine_AndEachAddsItsOwnMass()
        {
            var kit = OrdnanceTestKit.Bare();
            var dumb = Suite(kit);
            var dumbSuite = dumb.GetAttribute<ElectronicsSuite>();
            Assert.That(dumbSuite.IsDumbfire, Is.True);
            Assert.That(dumb.HasAttribute<SensorReceiverAtb>(), Is.False, "no seeker, no receiver");
            Assert.That(dumb.MassPerUnit, Is.EqualTo(10).Within(1));

            var link = Suite(kit, parent: 1, linkRange_km: 10_000);
            Assert.That(link.GetAttribute<ElectronicsSuite>().ParentLink, Is.True);
            Assert.That(link.GetAttribute<ElectronicsSuite>().LinkRange_m, Is.EqualTo(1e7).Within(1));
            Assert.That(link.MassPerUnit, Is.EqualTo(11).Within(1));
            var longLink = Suite(kit, parent: 1, linkRange_km: 100_000);
            Assert.That(longLink.MassPerUnit, Is.EqualTo(60.5).Within(1), "link mass grows with the square of its range");

            var both = Suite(kit, parent: 1, passive: 1).GetAttribute<ElectronicsSuite>();
            Assert.That(both.ParentLink && both.PassiveSeeker && !both.ActiveSeeker, Is.True);
            var seeker = Suite(kit, passive: 1);
            Assert.That(seeker.HasAttribute<SensorReceiverAtb>(), Is.True);
            Assert.That(seeker.GetAttribute<SensorReceiverAtb>().IsActive, Is.False);
            Assert.That(seeker.MassPerUnit, Is.GreaterThan(dumb.MassPerUnit), "a seeker adds its own mass");
            var active = Suite(kit, active: 1);
            Assert.That(active.GetAttribute<SensorReceiverAtb>().IsActive, Is.True);
            Assert.That(active.MassPerUnit, Is.GreaterThan(seeker.MassPerUnit), "the torch adds mass");
        }

        [Test]
        public void LegacyGuidanceType_MapsToTheCheckboxes()
        {
            var parent = new ElectronicsSuite((int)GuidanceTypes.Parent);
            Assert.That(parent.ParentLink && !parent.HasSeeker, Is.True);
            Assert.That(parent.LinkRange_m, Is.EqualTo(ElectronicsSuite.LegacyLinkRange_m));
            Assert.That(new ElectronicsSuite((int)GuidanceTypes.Passive).PassiveSeeker, Is.True);
            Assert.That(new ElectronicsSuite((int)GuidanceTypes.Active).ActiveSeeker, Is.True);
            Assert.That(new ElectronicsSuite((int)GuidanceTypes.Dumbfire).IsDumbfire, Is.True);

            // A design that still sets the old hidden Guidance Type gets the matching box by default.
            var kit = OrdnanceTestKit.Bare();
            var old = kit.Part("missile-electronics-suite", d => d.ComponentDesignProperties["Guidance Type"].SetValueFromInput(2)).GetAttribute<ElectronicsSuite>();
            Assert.That(old.PassiveSeeker && !old.ParentLink && !old.ActiveSeeker, Is.True);
        }

        /// <summary>A missile of the kit's faction at <paramref name="offset_m"/> from <paramref name="target"/>, steering on an estimate made now.</summary>
        static (Entity missile, MissileGuidanceDB db) Missile(OrdnanceTestKit kit, ComponentDesign suite, Entity target, Vector3 offset_m)
        {
            var design = kit.Missile("m" + suite.Name, 5, (kit.Srb(), 1), (kit.Explosive(), 1), (suite, 1));
            var missile = kit.MissileInFlight(design, target, offset_m * 2);
            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition = targetPositionDB.AbsolutePosition + offset_m;
            if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var db)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
            var s = suite.GetAttribute<ElectronicsSuite>();
            db.SteersOnEstimate = true;
            db.ParentLink = s.ParentLink;
            db.LinkRange_m = s.LinkRange_m;
            db.ActiveSeeker = s.ActiveSeeker;
            db.Seeker = suite.HasAttribute<SensorReceiverAtb>() ? suite.GetAttribute<SensorReceiverAtb>() : null;
            db.TerminalSince = target.StarSysDateTime;
            db.Estimate.Observe(target, Vector3.Zero, target.StarSysDateTime);
            return (missile, db);
        }

        [Test]
        public void Dumbfire_CoastsOnItsLaunchEstimate()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var target = kit.Ship(kit.Enemy(), "Target");
            var (missile, db) = Missile(kit, Suite(kit), target, new Vector3(10_000, 0, 0));
            DateTime now = target.StarSysDateTime;
            Vector3 launchEstimate = db.Estimate.AbsolutePositionAt(missile.Manager!, now);

            if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition += new Vector3(0, 50_000, 0);
            Assert.That(MissileGuidanceSources.Update(missile, db, target, now), Is.EqualTo(MissileGuidanceSource.None));
            Assert.That((db.AimPosition(missile, target, now) - launchEstimate).Length(), Is.LessThan(1), "it flies at the launch estimate, not the target");
        }

        [Test]
        public void ActiveSeeker_LightsTheTargetInTerminal_AndFixesOnIt()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var target = kit.Ship(kit.Enemy(), "Target");
            var (missile, db) = Missile(kit, Suite(kit, active: 1), target, new Vector3(10_000, 0, 0));
            DateTime now = target.StarSysDateTime + TimeSpan.FromSeconds(1);

            if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition += new Vector3(0, 2_000, 0);
            Assert.That(MissileGuidanceSources.Update(missile, db, target, now), Is.EqualTo(MissileGuidanceSource.Active));
            Assert.That(SensorTools.TorchIsOn(missile, MissileGuidanceSources.SeekerTorchKey), Is.True, "the target can hear the seeker's torch");
            if (!target.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 truth = positionDB2.AbsolutePosition;
            Assert.That((db.Estimate.AbsolutePositionAt(missile.Manager!, now) - truth).Length(), Is.LessThan(10), "the seeker's fix follows the target");
        }

        [Test]
        public void ParentLink_PassesOnTheFireControlTrack_OnlyInLinkRange()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var target = kit.Ship(kit.Enemy(), "Target");
            var shooter = kit.Ship(kit.Faction, "Shooter");
            kit.Info.Data.Unlock("beam-fire-control");
            var fcDesign = kit.Part("beam-fire-control", _ => { });
            shooter.AddComponent(fcDesign);
            if (!shooter.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var fc = componentInstancesDB.AllComponents.Values.Single(c => c.Design == fcDesign).GetAbilityState<FireControlAbilityState>();
            fc.SetTarget(target);
            if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!shooter.TryGetDataBlob<PositionDB>(out var shooterPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.AbsolutePosition = shooterPositionDB.AbsolutePosition + new Vector3(1e6, 0, 0);

            var (missile, db) = Missile(kit, Suite(kit, parent: 1, linkRange_km: 10_000), target, new Vector3(-100_000, 0, 0));
            db.LaunchedById = shooter.Id;
            db.FireControlId = fc.ComponentInstance.UniqueID;
            DateTime now = target.StarSysDateTime;
            Assert.That(MissileGuidanceSources.Update(missile, db, target, now), Is.EqualTo(MissileGuidanceSource.Parent));
            Assert.That(db.Estimate.Time, Is.EqualTo(fc.Track.Estimate.Time));

            db.LinkRange_m = 1_000;
            Assert.That(MissileGuidanceSources.Update(missile, db, target, now + TimeSpan.FromSeconds(1)), Is.EqualTo(MissileGuidanceSource.None), "out of link range");
        }

        [Test]
        public void LostLock_PastTheReacquireWindow_SelfDestructs()
        {
            var kit = OrdnanceTestKit.Quickstart();
            var target = kit.Ship(kit.Enemy(), "Target");
            DateTime now = target.StarSysDateTime;
            var far = new Vector3(1e12, 0, 0);

            var (fresh, freshDb) = Missile(kit, Suite(kit, passive: 1), target, far);
            freshDb.HasSample = false;
            freshDb.TerminalSince = now - TimeSpan.FromSeconds(MissileGuidanceSources.ReacquireWindow_s / 2);
            var (lost, lostDb) = Missile(kit, Suite(kit, passive: 1), target, far);
            lostDb.HasSample = false;
            lostDb.TerminalSince = now - TimeSpan.FromSeconds(MissileGuidanceSources.ReacquireWindow_s + 1);

            new MissileGuidanceProcessor().ProcessManager(target.Manager!, 1);
            Assert.That(lost.IsValid, Is.False, "no fix for the reacquire window: self-destructed");
            Assert.That(fresh.IsValid, Is.True, "still inside the window: coasting and looking");
            Assert.That(freshDb.Source, Is.EqualTo(MissileGuidanceSource.None));
        }
    }
}

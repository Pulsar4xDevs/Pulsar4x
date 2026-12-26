using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Weapons
{
    /// <summary>
    /// The fire control's track and torch lock (docs/plans/sensor-rework.md, "Missile guidance and fire control"):
    /// locked inside its torch's echo range and not beyond, the estimate is not the truth, the cue window, the torch
    /// heard on the owner's profile and dropped on cease fire, and the launch range rule.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class FireControlTrackingTests
    {
        sealed record Setup(OrdnanceTestKit Kit, Entity Shooter, FireControlAbilityState Fc, Entity Target);

        static Setup Make(int range_kkm = 100)
        {
            var kit = OrdnanceTestKit.Quickstart();
            var enemy = kit.Enemy();
            var shooter = kit.Ship(kit.Faction, "Shooter");
            kit.Info.Data.Unlock("beam-fire-control");
            var design = kit.Part("beam-fire-control", d => d.ComponentDesignProperties["Range"].SetValueFromInput(range_kkm));
            shooter.AddComponent(design);
            if (!shooter.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var fc = componentInstancesDB.AllComponents.Values.Single(c => c.Design == design).GetAbilityState<FireControlAbilityState>();
            var target = kit.Ship(enemy, "Target");
            fc.SetTarget(target);
            return new Setup(kit, shooter, fc, target);
        }

        static FireControlTorch TorchOf(Setup s) => s.Fc.ComponentInstance.Design.GetAttribute<BeamFireControlAtbDB>().Torch;

        /// <summary>The lock range on the target at the torch's own wavelength, as the tracking uses.</summary>
        static double LockRangeOf(Setup s)
            => TorchOf(s).LockRange_m(FireControlTracking.EchoSigmaRho(s.Target, wavelength_nm: TorchOf(s).Band.WavelengthAverage_nm));

        static void PlaceTarget(Setup s, double range_m)
            => (s.Target.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition = (s.Shooter.TryGetDataBlob<PositionDB>(out var shooterPositionDB) ? shooterPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition + new Vector3(range_m, 0, 0);

        [Test]
        public void Template_TorchLocksTheReferenceTargetAtTheRange()
        {
            var s = Make(100);
            var torch = TorchOf(s);
            Assert.That(torch.LockRange_m(ActiveSensorMath.ReferenceTargetSigmaRho_m2), Is.EqualTo(100e6).Within(1e6), "Range is the lock range on the reference target, kkm");
            Assert.That(torch.Power_W, Is.GreaterThan(0));
            Assert.That(torch.HeardRange_m(ActiveSensorMath.ReferenceListenerThreshold_Wm2), Is.GreaterThan(torch.LockRange_m(ActiveSensorMath.ReferenceTargetSigmaRho_m2)),
                "the torch is heard further than it locks");
        }

        [Test]
        public void TheFireControlTab_ShowsLockedTrackingOrNoTrack_TheEchoSnr_AndTheTorch()
        {
            var s = Make();
            DateTime now = s.Shooter.StarSysDateTime;
            var projector = new Pulsar4X.Engine.Api.GameProjector(s.Kit.Game);
            Pulsar4X.Api.FireControlSnapshot Snapshot()
                => projector.ProjectEntity(s.Shooter, s.Kit.Faction.Id).GetView<Pulsar4X.Api.FireControlView>()!.FireControls.Single(f => f.Id == s.Fc.ComponentInstance.UniqueID);

            double lockRange = LockRangeOf(s);
            PlaceTarget(s, lockRange / 2);
            FireControlTracking.Update(s.Shooter, s.Fc, now);
            var fc = Snapshot();
            Assert.That(fc.Locked && fc.ActiveLock && fc.TorchOn, Is.True);
            Assert.That(fc.SignalToNoise, Is.EqualTo(16).Within(0.5));
            Assert.That(fc.TorchPower_W, Is.EqualTo(TorchOf(s).Power_W));
            var (level, text) = Pulsar4X.Client.ShipFireControlDisplay.LockStatus(fc);
            Assert.That(level, Is.EqualTo(Pulsar4X.Client.ShipFireControlDisplay.LockLevel.Locked));
            Assert.That(text, Is.EqualTo("Locked, echo SNR 16"));

            // Out of echo range with the faction's contact: tracking, no lock.
            PlaceTarget(s, lockRange * 2);
            s.Shooter.Manager!.GetSensorContacts(s.Kit.Faction.Id).AddContact(new SensorContact(s.Kit.Faction, s.Target, now));
            FireControlTracking.Update(s.Shooter, s.Fc, now + TimeSpan.FromSeconds(1));
            fc = Snapshot();
            Assert.That(Pulsar4X.Client.ShipFireControlDisplay.LockStatus(fc).level, Is.EqualTo(Pulsar4X.Client.ShipFireControlDisplay.LockLevel.Tracking));
            Assert.That(fc.SignalToNoise, Is.Zero);

            // No contact and no echo: no track. Cease fire puts the torch out.
            s.Shooter.Manager.GetSensorContacts(s.Kit.Faction.Id).RemoveContact(s.Target.Id);
            FireControlTracking.Update(s.Shooter, s.Fc, now + TimeSpan.FromSeconds(2));
            Assert.That(Pulsar4X.Client.ShipFireControlDisplay.LockStatus(Snapshot()).level, Is.EqualTo(Pulsar4X.Client.ShipFireControlDisplay.LockLevel.NoTrack));
            s.Fc.SetTarget(null!);
            FireControlTracking.Update(s.Shooter, s.Fc, now + TimeSpan.FromSeconds(3));
            Assert.That(Snapshot().TorchOn, Is.False);
            Assert.That(Pulsar4X.Client.ShipFireControlDisplay.LockStatus(Snapshot()).level, Is.EqualTo(Pulsar4X.Client.ShipFireControlDisplay.LockLevel.NoTarget));
        }

        [Test]
        public void Lock_InsideTheEchoRange_NotBeyond_AndTheTorchIsOnTheProfile()
        {
            var s = Make();
            DateTime now = s.Shooter.StarSysDateTime;
            double lockRange = LockRangeOf(s);
            Assert.That(lockRange, Is.GreaterThan(0));

            PlaceTarget(s, lockRange / 2);
            var track = FireControlTracking.Update(s.Shooter, s.Fc, now);
            Assert.That(track.ActiveLock, Is.True);
            Assert.That(track.Locked, Is.True);
            Assert.That(track.SignalToNoise, Is.EqualTo(16).Within(0.5), "echo falls as R^4: half the range, 16 times the signal");
            Assert.That(SensorTools.TorchIsOn(s.Shooter, FireControlTracking.TorchKey(s.Fc)), Is.True, "the torch is an emission on the owner's profile");

            PlaceTarget(s, lockRange * 2);
            track = FireControlTracking.Update(s.Shooter, s.Fc, now + TimeSpan.FromSeconds(1));
            Assert.That(track.ActiveLock, Is.False);
            Assert.That(FireControlTracking.RequireActiveLock, Is.True);
            Assert.That(track.Locked, Is.False, "no faction contact and no echo: no lock");
        }

        [Test]
        public void Estimate_IsOffTheTruth_ByRangeTimesTheAngularErrorOverRootSnr()
        {
            var s = Make();
            DateTime now = s.Shooter.StarSysDateTime;
            double lockRange = LockRangeOf(s);
            double range = lockRange / 2;
            PlaceTarget(s, range);
            var track = FireControlTracking.Update(s.Shooter, s.Fc, now);

            if (!s.Target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 truth = targetPositionDB.AbsolutePosition;
            double off = (track.Estimate.AbsolutePositionAt(s.Shooter.Manager!, now) - truth).Length();
            double expected = range * FireControlTracking.ActiveAngularError_rad / Math.Sqrt(track.SignalToNoise);
            Assert.That(off, Is.GreaterThan(0), "the track is an estimate, not the entity");
            Assert.That(off, Is.EqualTo(expected).Within(expected * 0.01 + 1));
        }

        [Test]
        public void NoContact_PastTheCueWindow_DoesNotLock()
        {
            var s = Make();
            DateTime now = s.Shooter.StarSysDateTime;
            PlaceTarget(s, LockRangeOf(s) / 2);
            var late = now + TimeSpan.FromSeconds(FireControlTracking.CueWindow_s + 1);
            Assert.That(FireControlTracking.Update(s.Shooter, s.Fc, late).ActiveLock, Is.False,
                "with no faction contact the fire control does not know where to point");
        }

        [Test]
        public void ClearingTheTarget_DropsTheTorch()
        {
            var s = Make();
            PlaceTarget(s, 1e6);
            FireControlTracking.Update(s.Shooter, s.Fc, s.Shooter.StarSysDateTime);
            Assert.That(SensorTools.TorchIsOn(s.Shooter, FireControlTracking.TorchKey(s.Fc)), Is.True);
            s.Fc.SetTarget(null!);
            Assert.That(SensorTools.TorchIsOn(s.Shooter, FireControlTracking.TorchKey(s.Fc)), Is.False);
        }

        [Test]
        public void LaunchRange_GrowsWithDeltaV_AndAnOldTrackDoesNotLaunch()
        {
            var s = Make();
            var kit = s.Kit;
            DateTime now = s.Shooter.StarSysDateTime;
            var launcher = new MissileLauncherAtb(0, 0, 0, 0, 1000, 10);
            var small = kit.Missile("small", 5, (kit.Srb(), 1), (kit.Explosive(), 1));
            double speed = MissileProcessor.LaunchAndBoostSpeed(launcher, small);
            double reach = speed * MissileGuidanceDB.DefaultMaxFlightTime_s;

            PlaceTarget(s, reach * 0.5);
            var near = new TargetEstimate();
            near.Observe(s.Target, Vector3.Zero, now);
            Assert.That(MissileProcessor.InLaunchRange(s.Shooter, launcher, small, near, s.Target, out _), Is.True);

            PlaceTarget(s, reach * 3);
            var far = new TargetEstimate();
            far.Observe(s.Target, Vector3.Zero, now);
            Assert.That(MissileProcessor.InLaunchRange(s.Shooter, launcher, small, far, s.Target, out _), Is.False, "beyond what its Δv reaches in the flight time");

            PlaceTarget(s, reach * 0.5);
            var old = new TargetEstimate();
            old.Observe(s.Target, Vector3.Zero, now - TimeSpan.FromSeconds(MissileProcessor.MaxTrackAgeForLaunch_s + 1));
            Assert.That(MissileProcessor.InLaunchRange(s.Shooter, launcher, small, old, s.Target, out _), Is.False, "the track is too old");
        }
    }
}

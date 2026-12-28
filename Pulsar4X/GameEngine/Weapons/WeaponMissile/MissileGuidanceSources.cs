using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    /// <summary>Where a missile's estimate of its target came from at a guidance tick.</summary>
    public enum MissileGuidanceSource
    {
        /// <summary>Nothing updated it: the missile coasts on its last estimate (a dumbfire missile always does).</summary>
        None,
        /// <summary>The launching ship's fire control track, over the data link.</summary>
        Parent,
        /// <summary>The missile's own receiver.</summary>
        Passive,
        /// <summary>The missile's own receiver, with its seeker torch on.</summary>
        Active,
    }

    /// <summary>
    /// Updates a missile's estimate of its target (docs/plans/sensor-rework.md, "Missile guidance and fire control").
    /// The best source that works this tick wins:
    /// <list type="number">
    /// <item>A seeker (passive, or active with its torch on) that detects the target from the missile's position: the
    /// in-band triangle detection of what the target emits and reflects, plus the torch's echo × gain for an active
    /// seeker. Only the target is looked at (decoys would be added in <see cref="SeekerCandidates"/>), so it is cheap.</item>
    /// <item>The data link: the launcher is alive, within <see cref="MissileGuidanceDB.LinkRange_m"/>, the link is not
    /// jammed (<see cref="DataLinkJamming"/>), and the launcher's fire control still holds a locked track on this target.
    /// A missile with no fire control (point defence) gets the launcher's own sensors' detection.</item>
    /// <item>Nothing: it coasts on the last estimate, extrapolated in a straight line.</item>
    /// </list>
    /// An active seeker's torch is on (and heard by the target) once the estimated range is within
    /// <see cref="ActiveTorchOnFactor"/> × its acquisition range on the reference target, or in Terminal.
    /// </summary>
    public static class MissileGuidanceSources
    {
        /// <summary>Angular error of a seeker fix at a signal to noise of 1, rad; it shrinks as 1/√SNR and with range.</summary>
        public const double SeekerAngularError_rad = 1e-4;
        /// <summary>A seeker missile with no fix for this long in Terminal has lost its target and self-destructs, s.</summary>
        public const double ReacquireWindow_s = 60;
        /// <summary>The active seeker lights up within this many times its reference acquisition range of the estimate.</summary>
        public const double ActiveTorchOnFactor = 2;
        /// <summary>The key of a missile's seeker torch on its profile.</summary>
        public const string SeekerTorchKey = "seeker";

        public static MissileGuidanceSource Update(Entity missile, MissileGuidanceDB db, Entity target, DateTime now)
        {
            if (!db.SteersOnEstimate)
                return MissileGuidanceSource.None;
            if (!missile.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 here = positionDB.AbsolutePosition;

            if (db.Seeker != null)
            {
                bool torch = db.ActiveSeeker && db.Seeker.IsActive && WantsTorch(missile, db, here, now);
                if (torch)
                    SensorTools.SetTorch(missile, SeekerTorchKey, db.Seeker.RecevingWaveformCapabilty, db.Seeker.TorchPower_W, db.Seeker.BeamSolidAngle_sr);
                else
                    SensorTools.ClearTorch(missile, SeekerTorchKey);

                foreach (var candidate in SeekerCandidates(target))
                {
                    if (!MissileTargeting.Detects(db.Seeker, here, candidate, torch, out double snr))
                        continue;
                    if (!candidate.TryGetDataBlob<PositionDB>(out var candidatePositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                    double range = (candidatePositionDB.AbsolutePosition - here).Length();
                    var error = TargetEstimate.ErrorDirection(missile.Id, candidate.Id) * (range * SeekerAngularError_rad / Math.Sqrt(Math.Max(1, snr)));
                    db.Estimate.Observe(candidate, error, now);
                    return Fix(db, torch ? MissileGuidanceSource.Active : MissileGuidanceSource.Passive, now);
                }
            }

            if (db.ParentLink && TryLink(missile, db, target, here, now))
                return Fix(db, MissileGuidanceSource.Parent, now);

            db.Source = MissileGuidanceSource.None;
            return MissileGuidanceSource.None;
        }

        static MissileGuidanceSource Fix(MissileGuidanceDB db, MissileGuidanceSource source, DateTime now)
        {
            db.Source = source;
            db.LastFixTime = now;
            db.HasHadFix = true;
            return source;
        }

        /// <summary>
        /// What the seeker looks at: its target only. Decoys (not built) would be added here: entities near the target
        /// that a poorly matched seeker cannot tell from it.
        /// </summary>
        static Entity[] SeekerCandidates(Entity target) => new[] { target };

        /// <summary>The active seeker's torch is wanted: in Terminal, or within <see cref="ActiveTorchOnFactor"/> × its reference acquisition range of the estimate.</summary>
        static bool WantsTorch(Entity missile, MissileGuidanceDB db, Vector3 here, DateTime now)
        {
            if (db.Phase == MissileGuidancePhase.Terminal)
                return true;
            if (!db.Estimate.IsValid || missile.Manager == null)
                return false;
            double range = (db.Estimate.AbsolutePositionAt(missile.Manager, now) - here).Length();
            var s = db.Seeker!;
            double acquisition = ActiveSensorMath.EchoRange_m(s.TorchPower_W, s.BeamSolidAngle_sr, ActiveSensorMath.ReferenceTargetSigmaRho_m2,
                s.ProcessingGain, s.BestSensitivity_W);
            return range <= ActiveTorchOnFactor * acquisition;
        }

        /// <summary>
        /// The data link: the launcher's fire control track (locked, this second) on the missile's target, or with no
        /// fire control the launcher's own sensors' detection. False out of range, jammed, or with no track.
        /// </summary>
        static bool TryLink(Entity missile, MissileGuidanceDB db, Entity target, Vector3 here, DateTime now)
        {
            var manager = missile.Manager!;
            if (!manager.TryGetGlobalEntityById(db.LaunchedById, out var launcher) || !launcher.IsValid || launcher.Manager != manager)
                return false;
            Vector3 launcherAt = FireControlTracking.PositionOf(launcher);
            if ((launcherAt - here).Length() > db.LinkRange_m || DataLinkJamming.IsJammed(launcher, missile, now))
                return false;

            if (db.FireControlId != null)
            {
                if (!launcher.TryGetDataBlob<ComponentInstancesDB>(out var instances)
                    || !instances.AllComponents.TryGetValue(db.FireControlId, out var component)
                    || !component.TryGetAbilityState<FireControlAbilityState>(out var fc)
                    || fc!.Target == null || fc.Target.Id != target.Id)
                    return false;
                var track = FireControlTracking.Update(launcher, fc, now);
                if (!track.Locked || track.Age_s(now) > 0)
                    return false;
                db.Estimate.CopyFrom(track.Estimate);
                return true;
            }

            if (!MissileTargeting.Sees(launcher, target))
                return false;
            if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            double range = (targetPositionDB.AbsolutePosition - launcherAt).Length();
            db.Estimate.Observe(target, TargetEstimate.ErrorDirection(launcher.Id, target.Id) * (range * FireControlTracking.PassiveAngularError_rad), now);
            return true;
        }
    }

    /// <summary>
    /// Hook for jamming a missile's data link (not built): electronic warfare would decide here whether the launcher's
    /// updates reach the missile. Today nothing jams.
    /// </summary>
    public static class DataLinkJamming
    {
        public static bool IsJammed(Entity launcher, Entity missile, DateTime now) => false;
    }
}

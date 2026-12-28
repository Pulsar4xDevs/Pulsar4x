using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// What a fire control knows about its target: the estimate it holds (not the entity's true state), whether it is
    /// locked, and how good the lock is. Saved on the <see cref="FireControlAbilityState"/>.
    /// </summary>
    public class FireControlTrack
    {
        [JsonProperty] public int TargetId { get; internal set; } = -1;
        [JsonProperty] public TargetEstimate Estimate { get; private set; } = new();
        /// <summary>Weapons may fire: see <see cref="FireControlTracking.RequireActiveLock"/>.</summary>
        [JsonProperty] public bool Locked { get; internal set; }
        /// <summary>The fire control's own torch has the target's echo.</summary>
        [JsonProperty] public bool ActiveLock { get; internal set; }
        /// <summary>The faction has a sensor contact on the target.</summary>
        [JsonProperty] public bool HasContact { get; internal set; }
        /// <summary>A colony target is below the ship's horizon (or a ship below the colony's): the planet blocks the lock and direct fire.</summary>
        [JsonProperty] public bool BelowHorizon { get; internal set; }
        /// <summary>Echo × gain over the threshold (1 at the lock range); 0 with no echo.</summary>
        [JsonProperty] public double SignalToNoise { get; internal set; }
        /// <summary>A colony target's ground clutter over the receiver's noise (C/N, <see cref="ColonyEcho.SignalToClutterAndNoise"/>): over 1 the lock is clutter-limited; 0 for a ship.</summary>
        [JsonProperty] public double ClutterToNoise { get; internal set; }
        /// <summary>0-1: the better of the lock's strength (from the signal to noise) and the contact's quality.</summary>
        [JsonProperty] public double Quality { get; internal set; }
        /// <summary>Lock range against this target, m (its σρ), for the read-out.</summary>
        [JsonProperty] public double LockRange_m { get; internal set; }
        [JsonProperty] public DateTime UpdatedAt { get; internal set; }
        /// <summary>The last time the fire control knew where to point: the target was set, seen by the faction or locked.</summary>
        [JsonProperty] public DateTime LastCueTime { get; internal set; }

        /// <summary>Seconds since the estimate was last updated; infinity with none.</summary>
        public double Age_s(DateTime now) => Estimate.Age_s(now);

        internal void Reset(Entity? target, DateTime now)
        {
            TargetId = target?.Id ?? -1;
            Estimate = new TargetEstimate();
            Locked = false;
            ActiveLock = false;
            HasContact = false;
            BelowHorizon = false;
            SignalToNoise = 0;
            ClutterToNoise = 0;
            Quality = 0;
            LockRange_m = 0;
            UpdatedAt = default;
            LastCueTime = now;
            if (target != null && target.IsValid && target.HasDataBlob<PositionDB>())
                Estimate.Observe(target, Vector3.Zero, now); // the contact it was given
        }
    }

    /// <summary>
    /// The fire control's track and lock (docs/plans/sensor-rework.md, "Missile guidance and fire control"). Each update:
    /// <list type="number">
    /// <item>The torch is on (an emission on the owner's profile, heard by everyone) while the fire control has a target and works.</item>
    /// <item>It knows where to point while the faction has a sensor contact on the target, or for <see cref="CueWindow_s"/>
    /// after the target was set or last locked.</item>
    /// <item>An active lock: pointed, and the torch's echo × gain is over its threshold (<see cref="FireControlTorch.SignalToNoise"/> ≥ 1).
    /// A colony target's echo is its installations' and its bare ground's (<see cref="ColonyEcho"/>), over the ground clutter in the
    /// torch's spot as well as the noise (<see cref="ColonyEcho.SignalToClutterAndNoise"/>); the planet must not stand between them
    /// (the horizon).</item>
    /// <item><see cref="FireControlTrack.Locked"/> (weapons may fire) is the active lock when <see cref="RequireActiveLock"/>,
    /// else the active lock or the faction's contact.</item>
    /// <item>While locked (or, without an active lock, while the faction has the contact) the estimate is updated from the
    /// target with an error of range × <see cref="ActiveAngularError_rad"/> / √SNR (passive: <see cref="PassiveAngularError_rad"/>),
    /// in a fixed direction per fire control and target.</item>
    /// </list>
    /// Updated at most once per game second; the firing pass and the missiles' data links call it.
    /// </summary>
    public static class FireControlTracking
    {
        /// <summary>
        /// Jon: "maybe fire control should require an active radar lock". True: weapons fire only with the fire control's
        /// own torch lock. False: the faction's sensor contact is enough. Open question in docs/plans/sensor-rework.md.
        /// </summary>
        public static bool RequireActiveLock = true;

        /// <summary>How long a fire control knows where to point with no faction contact, after the target was set or last locked, s.</summary>
        public const double CueWindow_s = 600;
        /// <summary>Angular error of an active lock at a signal to noise of 1, rad.</summary>
        public const double ActiveAngularError_rad = 1e-5;
        /// <summary>Angular error of a passive-only track, rad: no range from a single sensor.</summary>
        public const double PassiveAngularError_rad = 1e-3;

        /// <summary>A ground battle is held as well as an echo this strong would do it, while the owner's side has an army in it.</summary>
        const double MarkedBySpottersSignalToNoise = 100;

        /// <summary>The key of a fire control's torch on its owner's profile.</summary>
        public static string TorchKey(FireControlAbilityState fc) => fc.ComponentInstance.UniqueID;

        public static FireControlTrack Update(Entity owner, FireControlAbilityState fc, DateTime now)
        {
            var track = fc.Track;
            if (track.UpdatedAt == now && track.TargetId == (fc.Target?.Id ?? -1))
                return track;
            track.UpdatedAt = now;

            var target = fc.Target;
            var instance = fc.ComponentInstance;
            if (target == null || !target.IsValid || !target.HasDataBlob<PositionDB>() || !instance.IsEnabled || !instance.IsWorking
                || owner.Manager == null || target.Manager != owner.Manager)
            {
                track.Locked = false;
                track.ActiveLock = false;
                track.HasContact = false;
                track.SignalToNoise = 0;
                SensorTools.ClearTorch(owner, TorchKey(fc));
                return track;
            }
            if (track.TargetId != target.Id)
                track.Reset(target, now);

            var torch = instance.Design.GetAttribute<BeamFireControlAtbDB>().Torch;
            // EMCON Silent keeps the fire control dark too: no echo, so no active lock (Emcon).
            // On a ground battle it is not wanted: the army it fights for marks the place.
            var battle = target.TryGetDataBlob<Pulsar4X.GroundCombat.GroundBattleDB>(out var ground) ? ground : null;
            bool torchAllowed = battle == null && Emcon.AllowsFireControlTorch(owner);
            if (torchAllowed)
                SensorTools.SetTorch(owner, TorchKey(fc), torch.Band, torch.Power_W, torch.Beam_sr);
            else
                SensorTools.ClearTorch(owner, TorchKey(fc));

            var contacts = owner.Manager.GetSensorContacts(owner.FactionOwnerID);
            track.HasContact = contacts.TryGetSensorContact(target.Id, out var contact);
            if (track.HasContact)
                track.LastCueTime = now;
            bool cued = track.HasContact || (now - track.LastCueTime).TotalSeconds <= CueWindow_s;

            Vector3 here = PositionOf(owner);
            if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Vector3 there = positionDB.AbsolutePosition;
            double range = (there - here).Length();
            double snr;
            if (battle != null)
            {
                cued = !battle.Battle.Over && Pulsar4X.GroundCombat.GroundArmies.SideOf(owner.Manager.Game, battle, owner.FactionOwnerID) != null;
                snr = MarkedBySpottersSignalToNoise;
                track.ClutterToNoise = 0;
                track.LockRange_m = 0;
            }
            else if (GroundStrike.IsGroundTarget(target))
            {
                // A colony stands out of its own ground in the torch's spot: signal to clutter and noise (ColonyEcho).
                var site = ColonyEcho.SiteOf(target);
                snr = torchAllowed ? ColonyEcho.SignalToClutterAndNoise(torch, site, range) : 0;
                track.ClutterToNoise = torch.SignalToNoise(site.ClutterIn(torch.Beam_sr * range * range), range);
                track.LockRange_m = ColonyEcho.LockRange_m(torch, site);
            }
            else
            {
                double sigmaRho = EchoSigmaRho(target, range, torch.Beam_sr, torch.Band.WavelengthAverage_nm);
                snr = torchAllowed ? torch.SignalToNoise(sigmaRho, range) : 0;
                track.ClutterToNoise = 0;
                track.LockRange_m = torch.LockRange_m(sigmaRho);
            }
            // The planet blocks the torch: a colony below the ship's horizon, or a ship below a colony's (docs/plans/space-to-ground-combat.md).
            track.BelowHorizon = !InSight(owner, here, target, there);
            track.ActiveLock = cued && snr >= 1 && !track.BelowHorizon;
            track.SignalToNoise = track.ActiveLock ? snr : 0;
            track.Locked = !track.BelowHorizon && (track.ActiveLock || (!RequireActiveLock && track.HasContact));

            double contactQuality = track.HasContact && contact?.SensorInfo != null ? contact.SensorInfo.LatestDetectionQuality.SignalQuality.Percent : 0;
            double lockQuality = track.ActiveLock ? 1 - 1 / Math.Sqrt(snr) : 0;
            track.Quality = Math.Max(contactQuality, lockQuality);

            if (track.ActiveLock || track.HasContact)
            {
                double error = track.ActiveLock
                    ? range * ActiveAngularError_rad / Math.Sqrt(snr)
                    : range * PassiveAngularError_rad;
                track.Estimate.Observe(target, TargetEstimate.ErrorDirection(owner.Id, target.Id) * error, now);
                track.LastCueTime = now;
            }
            return track;
        }

        /// <summary>
        /// Nothing of a body stands between <paramref name="owner"/> at <paramref name="here"/> and <paramref name="target"/> at
        /// <paramref name="there"/>: a colony must be above the horizon of a ship (or anything else) orbiting its body, and that ship
        /// above the colony's (<see cref="GroundStrike.InSightOf(Vector3, Entity)"/>). Anything not orbiting the colony's body is not
        /// checked: Pulsar's colonies do not turn with their body, so a fixed horizon would hide half the sky from them for good.
        /// Two ships, or two colonies, are not checked.
        /// </summary>
        public static bool InSight(Entity owner, Vector3 here, Entity target, Vector3 there)
        {
            bool ownerOnGround = GroundStrike.IsGroundTarget(owner), targetOnGround = GroundStrike.IsGroundTarget(target);
            if (targetOnGround && !ownerOnGround)
                return !GroundStrike.OrbitsBodyOf(owner, target) || GroundStrike.InSightOf(here, target);
            if (ownerOnGround && !targetOnGround)
                return !GroundStrike.OrbitsBodyOf(target, owner) || GroundStrike.InSightOf(there, owner);
            return true;
        }

        /// <summary>
        /// Albedo × cross section, m², the torch sees. A colony's is its own installations and the bare ground between them
        /// (<see cref="ColonyEcho"/>), only the share inside the torch's spot of <paramref name="beam_sr"/> at <paramref name="range_m"/>.
        /// </summary>
        /// <param name="wavelength_nm">The torch's wavelength: a hull's albedo depends on it (<see cref="SensorProfileDB.GetAlbedoAt"/>). 0: the one-number albedo.</param>
        public static double EchoSigmaRho(Entity target, double range_m = 0, double beam_sr = 0, double wavelength_nm = 0)
        {
            if (GroundStrike.IsGroundTarget(target))
                return ColonyEcho.SigmaRho(target, range_m, beam_sr);
            if (!target.TryGetDataBlob<SensorProfileDB>(out var profile))
                return 0;
            return wavelength_nm > 0 ? profile.ReflectionCoefficentAt(wavelength_nm) : profile.ReflectionCoefficent;
        }

        /// <summary>Absolute position of a ship, or of a colony's planet.</summary>
        public static Vector3 PositionOf(Entity entity)
        {
            if (entity.TryGetDataBlob<PositionDB>(out var position))
                return position.AbsolutePosition;
            if (entity.TryGetDataBlob<ColonyInfoDB>(out var colony))
            {
                if (!colony.PlanetEntity.TryGetDataBlob<PositionDB>(out var planetEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                return planetEntityPositionDB.AbsolutePosition;
            }
            return Vector3.Zero;
        }
    }
}

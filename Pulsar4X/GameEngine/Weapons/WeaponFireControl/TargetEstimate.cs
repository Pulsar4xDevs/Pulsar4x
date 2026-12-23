using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Where a fire control or a missile thinks its target is: a position and velocity relative to a frame (the target's
    /// SOI parent when it was seen), at a time. Between observations it is extrapolated in a straight line in that frame,
    /// so a dumbfire missile that never updates it flies to the launch intercept point. Saved with its owner.
    /// </summary>
    public class TargetEstimate
    {
        /// <summary>An observation further apart than this from the last one does not give a velocity, s.</summary>
        public const double MaxVelocitySampleGap_s = 30;

        [JsonProperty] public bool IsValid { get; private set; }
        /// <summary>When it was last set.</summary>
        [JsonProperty] public DateTime Time { get; private set; }
        /// <summary>The frame entity the position and velocity are relative to; -1 for absolute.</summary>
        [JsonProperty] public int FrameId { get; private set; } = -1;
        [JsonProperty] public Vector3 RelativePosition_m { get; private set; }
        [JsonProperty] public Vector3 RelativeVelocity_ms { get; private set; }

        // The last true position seen (frame-relative), for the velocity of the next observation.
        [JsonProperty] bool _hasObservation;
        [JsonProperty] DateTime _observationTime;
        [JsonProperty] int _observationFrameId = -1;
        [JsonProperty] Vector3 _observedPosition_m;

        /// <summary>
        /// A sensor fix on <paramref name="target"/> at <paramref name="now"/>, off by <paramref name="error_m"/>. The
        /// velocity is the change of its true position since the last fix (same frame, at most
        /// <see cref="MaxVelocitySampleGap_s"/> ago), else its parent-relative velocity now.
        /// </summary>
        public void Observe(Entity target, Vector3 error_m, DateTime now)
        {
            if (!target.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
            var frame = position.Parent;
            int frameId = frame != null && frame.IsValid && frame.TryGetDataBlob<PositionDB>(out _) ? frame.Id : -1;
            Vector3 framePosition = frameId >= 0 ? (frame!.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition : Vector3.Zero;
            Vector3 relative = position.AbsolutePosition - framePosition;

            double gap = (now - _observationTime).TotalSeconds;
            Vector3 velocity;
            if (_hasObservation && _observationFrameId == frameId && gap > 0 && gap <= MaxVelocitySampleGap_s)
                velocity = (relative - _observedPosition_m) / gap;
            else if (_hasObservation && _observationFrameId == frameId && gap == 0 && IsValid)
                velocity = RelativeVelocity_ms;
            else
                velocity = FallbackVelocity(target, frameId, now);

            _hasObservation = true;
            _observationTime = now;
            _observationFrameId = frameId;
            _observedPosition_m = relative;
            Set(frameId, relative + error_m, velocity, now);
        }

        /// <summary>The target's velocity relative to its SOI parent, from its movement datablobs; zero when it has none.</summary>
        static Vector3 FallbackVelocity(Entity target, int frameId, DateTime now)
        {
            try
            {
                return frameId >= 0 ? MoveMath.GetRelativeFutureVelocity(target, now) : MoveMath.GetAbsoluteFutureVelocity(target, now);
            }
            catch (Exception)
            {
                return Vector3.Zero; // a colony or a crate: no velocity of its own
            }
        }

        public void Set(int frameId, Vector3 relativePosition_m, Vector3 relativeVelocity_ms, DateTime time)
        {
            IsValid = true;
            FrameId = frameId;
            RelativePosition_m = relativePosition_m;
            RelativeVelocity_ms = relativeVelocity_ms;
            Time = time;
        }

        public void CopyFrom(TargetEstimate other)
        {
            IsValid = other.IsValid;
            Time = other.Time;
            FrameId = other.FrameId;
            RelativePosition_m = other.RelativePosition_m;
            RelativeVelocity_ms = other.RelativeVelocity_ms;
            _hasObservation = other._hasObservation;
            _observationTime = other._observationTime;
            _observationFrameId = other._observationFrameId;
            _observedPosition_m = other._observedPosition_m;
        }

        /// <summary>Seconds since it was last set at <paramref name="now"/>; infinity when it was never set.</summary>
        public double Age_s(DateTime now) => IsValid ? (now - Time).TotalSeconds : double.PositiveInfinity;

        /// <summary>The frame's absolute position now; zero for the absolute frame or a frame that is gone.</summary>
        public Vector3 FramePosition(EntityManager manager)
        {
            if (FrameId >= 0 && manager.TryGetGlobalEntityById(FrameId, out var frame) && frame.IsValid
                && frame.TryGetDataBlob<PositionDB>(out var framePosition))
                return framePosition.AbsolutePosition;
            return Vector3.Zero;
        }

        /// <summary>The estimated absolute position at <paramref name="time"/>: straight on in the frame from the last fix.</summary>
        public Vector3 AbsolutePositionAt(EntityManager manager, DateTime time)
            => FramePosition(manager) + RelativePosition_m + RelativeVelocity_ms * (time - Time).TotalSeconds;

        /// <summary>
        /// A fixed direction for the error of an observer's fix on a target, so the estimate is off the same way from
        /// one fix to the next (a bias that shrinks as the signal grows), not noise that would read as velocity.
        /// </summary>
        public static Vector3 ErrorDirection(int observerId, int targetId)
        {
            var rng = new Pcg32Random(((ulong)(uint)observerId << 32) ^ (uint)targetId ^ 0x9E3779B97F4A7C15UL);
            double z = 2 * rng.NextDouble() - 1;
            double phi = 2 * Math.PI * rng.NextDouble();
            double s = Math.Sqrt(1 - z * z);
            return new Vector3(s * Math.Cos(phi), s * Math.Sin(phi), z);
        }
    }
}

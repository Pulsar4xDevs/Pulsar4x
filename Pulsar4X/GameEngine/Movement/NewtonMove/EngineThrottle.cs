using System;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{
    /// <summary>
    /// How hard an entity's engines are firing now, as a share of its full thrust (0..1), for the views (the map's and the hit
    /// replay's engine plumes) and the sensors' drive load (<see cref="Pulsar4X.Sensors.SensorTools.DriveLoad"/>). A Newtonian
    /// burn fires at full thrust once its time has come (NewtonianMovementProcessor applies the whole thrust); so does a player
    /// manoeuvre's burn (<see cref="NewtonSimpleProcessor"/>) while it runs; a low-thrust spiral leg fires at its last throttle
    /// while it burns. Anything else (coasting, orbiting, warping, no engines) is 0. Read only.
    /// </summary>
    public static class EngineThrottle
    {
        /// <summary>The share of full thrust <paramref name="entity"/>'s engines fire at now, 0..1.</summary>
        public static double Of(Entity entity)
        {
            if (entity == null || !entity.IsValid)
                return 0;
            if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || !(thrust.ThrustInNewtons > 0))
                return 0;
            if (entity.TryGetDataBlob<NewtonMoveDB>(out var move) && Burning(move, entity.StarSysDateTime))
                return NewtonionMovementProcessor.PowerThrottle(entity);
            if (entity.TryGetDataBlob<NewtonSimpleMoveDB>(out var simple) && Burning(simple, entity.StarSysDateTime))
                return NewtonionMovementProcessor.PowerThrottle(entity);
            if (entity.TryGetDataBlob<LowThrustSpiralDB>(out var leg) && leg.Status == LowThrustSpiralStatus.Burning)
                return Math.Clamp(leg.LastThrottle, 0, 1);
            return 0;
        }

        /// <summary>A Newtonian manoeuvre is set and its time has come (the engines fire).</summary>
        public static bool Burning(NewtonMoveDB move, DateTime now)
            => move.ManuverDeltaV.Length() > 0 && move.ActionOnDateTime <= now;

        /// <summary>
        /// A player manoeuvre's burn (transfer, circularise, change of altitude, match orbit; <see cref="NewtonSimpleProcessor"/>) is
        /// running now: its time has come and it has not completed or failed. It burns at the engines' full fuel rate, so at full
        /// thrust. Completing, failing or aborting puts the ship back on an OrbitDB, which takes this datablob off.
        /// </summary>
        public static bool Burning(NewtonSimpleMoveDB move, DateTime now)
            => !move.IsComplete && !move.IsFailed && move.SOIParent != null && move.ActionOnDateTime <= now;
    }
}

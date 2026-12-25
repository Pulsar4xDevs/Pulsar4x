using System;
using Pulsar4X.Engine;

namespace Pulsar4X.Sensors
{
    /// <summary>What a tracked contact did, for <see cref="ISensorWatchProvider.Raises"/>.</summary>
    public enum TrackAlert
    {
        /// <summary>It burned, or its orbit or warp course changed.</summary>
        CourseChanged,
        EnteredWarp,
        ExitedWarp,
        /// <summary>It was found again away from its ghost, or in another system.</summary>
        OffTrack,
        /// <summary>Its ghost was disproved or expired, or it is gone from the system.</summary>
        TrackLost,
        /// <summary>It came inside its range trigger (<see cref="ContactRangeTrigger"/>).</summary>
        InRange,
    }

    /// <summary>
    /// What a faction's sensor watch can do. <see cref="Game.SensorWatch"/> holds one for the whole game; the Sensor Officer's
    /// seat is to replace <see cref="DefaultSensorWatch"/> and answer from the officer's skill.
    /// </summary>
    public interface ISensorWatchProvider
    {
        /// <summary>The most contacts the faction may track at once.</summary>
        int TrackLimit(Entity faction);

        /// <summary>How long after its last detection the faction keeps a ghost.</summary>
        TimeSpan GhostLifetime(Entity faction);

        /// <summary>Multiplies how far off its predicted course a found ship is still taken for the same track (<see cref="ContactMotion.Tolerance_m"/>).</summary>
        double GhostToleranceFactor(Entity faction);

        /// <summary>Whether the watch reports this about the tracked contact <paramref name="contactEntityId"/>.</summary>
        bool Raises(Entity faction, TrackAlert alert, int contactEntityId);
    }

    /// <summary>The watch without an officer: any number of tracks, a week of ghost, every alert.</summary>
    public class DefaultSensorWatch : ISensorWatchProvider
    {
        public virtual int TrackLimit(Entity faction) => int.MaxValue;
        public virtual TimeSpan GhostLifetime(Entity faction) => GhostContact.Lifetime;
        public virtual double GhostToleranceFactor(Entity faction) => 1;
        public virtual bool Raises(Entity faction, TrackAlert alert, int contactEntityId) => true;
    }
}

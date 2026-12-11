using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>What a ship's point defence shoots at.</summary>
    public enum PointDefenceMode
    {
        /// <summary>Holds fire.</summary>
        Off,
        /// <summary>Missiles aimed at this ship, at the full range of each mount.</summary>
        PointDefence,
        /// <summary>Missiles aimed at this ship or at any ship of its own or a friendly or allied faction.</summary>
        AreaDefence,
        /// <summary>
        /// Missiles aimed at this ship, held until they are within <see cref="PointDefenceDB.FinalFireRangeFraction"/>
        /// of each mount's range, then fired on with <see cref="PointDefenceDB.FinalFireAccuracyBonus"/>.
        /// </summary>
        FinalDefensiveFire,
    }

    /// <summary>One mount's fire at one missile entity in one engagement.</summary>
    public readonly struct PointDefenceEngagement
    {
        public DateTime Time { get; init; }
        public int DefenderId { get; init; }
        public int MissileId { get; init; }
        /// <summary>The ship the missile was flying at.</summary>
        public int MissileTargetId { get; init; }
        public int MissileFactionId { get; init; }
        public int Shots { get; init; }
        /// <summary>Missiles of the salvo killed.</summary>
        public int Kills { get; init; }
        /// <summary>The missile entity (its whole salvo) is gone.</summary>
        public bool Destroyed { get; init; }
        public double HitChance { get; init; }
    }

    /// <summary>
    /// Point defence state of a ship (or any entity with <see cref="PointDefenceAtb"/> mounts): the engagement mode,
    /// the position sample the next engagement measures the ship's motion from, and the last engagements.
    /// Set the mode with <see cref="PointDefenceProcessor.SetMode"/>.
    /// </summary>
    public class PointDefenceDB : BaseDataBlob
    {
        /// <summary>Mode a newly fitted ship starts in.</summary>
        public const PointDefenceMode DefaultMode = PointDefenceMode.PointDefence;
        /// <summary>Final defensive fire opens at this fraction of each mount's range.</summary>
        public const double FinalFireRangeFraction = 0.5;
        /// <summary>Hit chance multiplier for final defensive fire (the shot is held until it is easy).</summary>
        public const double FinalFireAccuracyBonus = 1.25;
        /// <summary>Engagement records kept, newest last.</summary>
        public const int MaxRecords = 64;

        [JsonProperty] public PointDefenceMode Mode { get; internal set; } = DefaultMode;

        /// <summary>Time of the last engagement pass; a pass runs once per time.</summary>
        [JsonProperty] public DateTime LastEngagementTime { get; internal set; } = DateTime.MinValue;

        [JsonProperty] public bool HasSample { get; internal set; }
        [JsonProperty] public DateTime LastSampleTime { get; internal set; }
        [JsonProperty] public Vector3 LastPosition_m { get; internal set; }

        /// <summary>The last <see cref="MaxRecords"/> engagements, oldest first.</summary>
        [JsonProperty] public List<PointDefenceEngagement> Engagements { get; internal set; } = new();

        [JsonConstructor]
        public PointDefenceDB()
        {
        }

        public PointDefenceDB(PointDefenceMode mode)
        {
            Mode = mode;
        }

        public PointDefenceDB(PointDefenceDB db)
        {
            Mode = db.Mode;
            LastEngagementTime = db.LastEngagementTime;
            HasSample = db.HasSample;
            LastSampleTime = db.LastSampleTime;
            LastPosition_m = db.LastPosition_m;
            Engagements = new List<PointDefenceEngagement>(db.Engagements);
        }

        public override object Clone()
        {
            return new PointDefenceDB(this);
        }

        internal void Record(PointDefenceEngagement engagement)
        {
            Engagements.Add(engagement);
            if (Engagements.Count > MaxRecords)
                Engagements.RemoveRange(0, Engagements.Count - MaxRecords);
        }
    }
}

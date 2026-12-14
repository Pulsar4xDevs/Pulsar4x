using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Flight state of a missile: its target, guidance phase, fuzes, warheads and the last position sample the
    /// closest-approach check runs from. Run by <see cref="MissileGuidanceProcessor"/>.
    /// </summary>
    public class MissileGuidanceDB : BaseDataBlob
    {
        public const double DefaultBoostFraction = 0.5;
        public const double DefaultTerminalRange_m = 50_000;
        public const double DefaultTerminalTimeToGo_s = 60;
        public const double DefaultProximityRadius_m = 50;
        public const double DefaultMaxFlightTime_s = 12 * 3600;
        /// <summary>An interceptor whose missile is gone looks for another hostile missile this close to it, m.</summary>
        public const double InterceptorRetargetRadius_m = 50_000;

        [JsonProperty] public int TargetId { get; internal set; } = -1;
        [JsonProperty] public int LaunchedById { get; internal set; } = -1;
        [JsonProperty] public DateTime LaunchTime { get; internal set; }
        [JsonProperty] public MissileGuidancePhase Phase { get; internal set; } = MissileGuidancePhase.Boost;

        /// <summary>Δv on board at launch, m/s.</summary>
        [JsonProperty] public double StartDeltaV_ms { get; internal set; }
        /// <summary>Δv the boost burn may spend, m/s; the rest is held for terminal.</summary>
        [JsonProperty] public double BoostDeltaV_ms { get; internal set; }
        [JsonProperty] public double TerminalRange_m { get; internal set; } = DefaultTerminalRange_m;
        [JsonProperty] public double TerminalTimeToGo_s { get; internal set; } = DefaultTerminalTimeToGo_s;

        /// <summary>Proximity fuze radius, m. Zero: no proximity fuze.</summary>
        [JsonProperty] public double ProximityRadius_m { get; internal set; }
        /// <summary>Timer fuze, seconds after launch. Infinity: no timer.</summary>
        [JsonProperty] public double FuzeTimer_s { get; internal set; } = double.PositiveInfinity;
        /// <summary>The missile self-destructs (no detonation) this long after launch.</summary>
        [JsonProperty] public double MaxFlightTime_s { get; internal set; } = DefaultMaxFlightTime_s;

        [JsonProperty] public double BodyRadius_m { get; internal set; }
        [JsonProperty] public double BodyLength_m { get; internal set; }
        [JsonProperty] public List<MissileWarheadSpec> Warheads { get; internal set; } = new();

        /// <summary>The <see cref="OrdnanceDesign"/> the missile was built from (its faction's MissileDesigns key); empty for one saved before it was kept.</summary>
        [JsonProperty] public string DesignId { get; internal set; } = "";

        /// <summary>0 for a missile fired by a launcher, 1 for one released by a bus, and so on.</summary>
        [JsonProperty] public int NestingLevel { get; internal set; }

        /// <summary>What the design locks onto (its electronics suite). Ship for a missile saved before it was stored.</summary>
        [JsonProperty] public MissileTargetClass TargetClass { get; internal set; } = MissileTargetClass.Ship;

        /// <summary>Unit facing: burn vector while thrusting, velocity relative to the target while coasting.</summary>
        [JsonProperty] public Vector3 Facing { get; internal set; } = Vector3.UnitX;

        [JsonProperty] public bool HasSample { get; internal set; }
        [JsonProperty] public DateTime LastSampleTime { get; internal set; }
        [JsonProperty] public Vector3 LastMissilePosition_m { get; internal set; }
        [JsonProperty] public Vector3 LastTargetPosition_m { get; internal set; }

        [JsonConstructor]
        public MissileGuidanceDB()
        {
        }

        public MissileGuidanceDB(MissileGuidanceDB db)
        {
            TargetId = db.TargetId;
            LaunchedById = db.LaunchedById;
            LaunchTime = db.LaunchTime;
            Phase = db.Phase;
            StartDeltaV_ms = db.StartDeltaV_ms;
            BoostDeltaV_ms = db.BoostDeltaV_ms;
            TerminalRange_m = db.TerminalRange_m;
            TerminalTimeToGo_s = db.TerminalTimeToGo_s;
            ProximityRadius_m = db.ProximityRadius_m;
            FuzeTimer_s = db.FuzeTimer_s;
            MaxFlightTime_s = db.MaxFlightTime_s;
            BodyRadius_m = db.BodyRadius_m;
            BodyLength_m = db.BodyLength_m;
            Warheads = new List<MissileWarheadSpec>(db.Warheads);
            DesignId = db.DesignId;
            NestingLevel = db.NestingLevel;
            TargetClass = db.TargetClass;
            Facing = db.Facing;
            HasSample = db.HasSample;
            LastSampleTime = db.LastSampleTime;
            LastMissilePosition_m = db.LastMissilePosition_m;
            LastTargetPosition_m = db.LastTargetPosition_m;
        }

        public override object Clone()
        {
            return new MissileGuidanceDB(this);
        }
    }
}

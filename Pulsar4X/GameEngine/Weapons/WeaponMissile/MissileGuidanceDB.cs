using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Orbital;
using Pulsar4X.Engine;
using Pulsar4X.Sensors;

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

        /// <summary>
        /// The missile steers on <see cref="Estimate"/>, not on the target's true position: every missile launched or
        /// released since the guidance rework. False for a missile built without one (older saves, some tests): it homes
        /// on the target itself, as before.
        /// </summary>
        [JsonProperty] public bool SteersOnEstimate { get; internal set; }
        /// <summary>Where the missile thinks its target is (<see cref="MissileGuidanceSources"/>).</summary>
        [JsonProperty] public TargetEstimate Estimate { get; internal set; } = new();
        /// <summary>The guidance suite: a data link to the launcher.</summary>
        [JsonProperty] public bool ParentLink { get; internal set; }
        /// <summary>Data link range, m.</summary>
        [JsonProperty] public double LinkRange_m { get; internal set; }
        /// <summary>An active seeker (its torch is on <see cref="Seeker"/>).</summary>
        [JsonProperty] public bool ActiveSeeker { get; internal set; }
        /// <summary>The seeker's receiver (passive or active); null without a seeker.</summary>
        [JsonProperty] public SensorReceiverAtb? Seeker { get; internal set; }
        /// <summary>The launching ship's fire control (component id) whose track the data link passes on; null when none (point defence).</summary>
        [JsonProperty] public string? FireControlId { get; internal set; }
        /// <summary>Where the estimate came from at the last guidance tick.</summary>
        [JsonProperty] public MissileGuidanceSource Source { get; internal set; }
        /// <summary>The last time a seeker or the link updated the estimate.</summary>
        [JsonProperty] public DateTime LastFixTime { get; internal set; }
        /// <summary>A seeker or the link has updated the estimate since launch.</summary>
        [JsonProperty] public bool HasHadFix { get; internal set; }
        /// <summary>When it went Terminal.</summary>
        [JsonProperty] public DateTime TerminalSince { get; internal set; }
        /// <summary>The estimated target position at the last sample, absolute (the steering's range rate).</summary>
        [JsonProperty] public Vector3 LastAimPosition_m { get; internal set; }

        /// <summary>True when something can update the estimate after launch: a data link or a seeker.</summary>
        [JsonIgnore] public bool IsGuided => ParentLink || Seeker != null;

        /// <summary>It flies at a colony on <see cref="GroundAttackGuidance"/> (its suite's ground attack option).</summary>
        [JsonProperty] public bool GroundAttack { get; internal set; }
        /// <summary>A ground attack missile's landing spread from its suite and crew, m (<see cref="GroundAttackGuidance.AccuracyM"/>), set at launch.</summary>
        [JsonProperty] public double GroundAccuracyM { get; internal set; }
        /// <summary>
        /// Launched to burn later (<see cref="GroundAttackGuidance.LaunchPlan.CoastS"/>): it coasts until then and burns its de-orbit burn
        /// (planned again from where it is, else <see cref="PlannedBurn"/>). Null once burned, or for a burn at launch.
        /// </summary>
        [JsonProperty] public DateTime? BurnAt { get; internal set; }
        /// <summary>The de-orbit burn planned at launch for <see cref="BurnAt"/>, body frame, m/s.</summary>
        [JsonProperty] public Vector3 PlannedBurn { get; internal set; }
        /// <summary>The installation (slot id) its fire control aimed at on the colony; null for the whole colony.</summary>
        [JsonProperty] public string? AimSlotId { get; internal set; }
        /// <summary>At a ground battle, what it is aimed at: the order that its ship had when it was launched.</summary>
        [JsonProperty] public Pulsar4X.Api.AttackProfile BattleProfile { get; internal set; }
        /// <summary>Its retro burn above the air has started.</summary>
        [JsonProperty] public bool Braking { get; internal set; }
        /// <summary>Its brake is done: from then on only the terminal reserve corrects its aim, and it does not brake again.</summary>
        [JsonProperty] public bool BrakeDone { get; internal set; }
        /// <summary>How far from the colony its path came down at the last check, m (where it strikes: the spread of its hits).</summary>
        [JsonProperty] public double GroundMissM { get; internal set; }
        /// <summary>The next time it checks its path and corrects it.</summary>
        [JsonProperty] public DateTime NextCourseCheck { get; internal set; }
        /// <summary>
        /// The speed a ground attack missile brakes to before the air (<see cref="GroundAttackGuidance.AirBrakeToMs"/>, chosen once it is on
        /// its way down; NaN until then: the design's casing-safe brake, <see cref="GroundAttackGuidance.BrakeToMsFor"/>).
        /// </summary>
        [JsonProperty] public double AirBrakeToMs { get; internal set; } = double.NaN;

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
            SteersOnEstimate = db.SteersOnEstimate;
            Estimate = new TargetEstimate();
            Estimate.CopyFrom(db.Estimate);
            ParentLink = db.ParentLink;
            LinkRange_m = db.LinkRange_m;
            ActiveSeeker = db.ActiveSeeker;
            Seeker = db.Seeker;
            FireControlId = db.FireControlId;
            Source = db.Source;
            LastFixTime = db.LastFixTime;
            HasHadFix = db.HasHadFix;
            TerminalSince = db.TerminalSince;
            LastAimPosition_m = db.LastAimPosition_m;
            GroundAttack = db.GroundAttack;
            GroundAccuracyM = db.GroundAccuracyM;
            BurnAt = db.BurnAt;
            PlannedBurn = db.PlannedBurn;
            AimSlotId = db.AimSlotId;
            BattleProfile = db.BattleProfile;
            Braking = db.Braking;
            BrakeDone = db.BrakeDone;
            GroundMissM = db.GroundMissM;
            NextCourseCheck = db.NextCourseCheck;
            AirBrakeToMs = db.AirBrakeToMs;
        }

        /// <summary>
        /// The estimated position of the target now, absolute; the target's true position for a missile that does not
        /// steer on an estimate.
        /// </summary>
        public Vector3 AimPosition(Entity missile, Entity target, DateTime now)
        {
            if (SteersOnEstimate && Estimate.IsValid && missile.Manager != null)
                return Estimate.AbsolutePositionAt(missile.Manager, now);
            if (!target.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
            return positionDB.AbsolutePosition;
        }

        public override object Clone()
        {
            return new MissileGuidanceDB(this);
        }
    }
}

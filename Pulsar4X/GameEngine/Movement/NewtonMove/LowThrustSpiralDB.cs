using System;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{
    /// <summary>Where a <see cref="LowThrustSpiralDB"/> leg is.</summary>
    public enum LowThrustSpiralStatus
    {
        /// <summary>Coasting on the parking orbit until <see cref="LowThrustSpiralDB.StartDateTime"/>.</summary>
        Waiting,
        Burning,
        /// <summary>Reached <see cref="LowThrustSpiralDB.TargetRadius_m"/>; the ship is on a circular orbit there.</summary>
        Arrived,
        /// <summary>The tank ran dry; the ship is left on a circular orbit at the radius it reached.</summary>
        OutOfPropellant,
        /// <summary>Something else took over the ship's motion (warp, an SOI change, a new burn).</summary>
        Aborted,
    }

    /// <summary>
    /// One continuous-thrust spiral leg around <see cref="SOIParent"/> (low-thrust phase 2).
    /// The ship keeps an <see cref="Orbits.OrbitDB"/> throughout: the processor replaces it with
    /// the osculating circular orbit every tick, so position, the map and the SOI scans all keep
    /// working. Driven by <see cref="LowThrustSpiralProcessor"/>; owned by
    /// <see cref="LowThrustTransferAction"/>, which removes it when the leg ends.
    /// All state is plain fields so a save mid-spiral reloads exactly. See
    /// docs/design/low-thrust-drives.md.
    /// </summary>
    public class LowThrustSpiralDB : BaseDataBlob
    {
        [JsonProperty] public Entity SOIParent { get; internal set; }
        [JsonProperty] public double TargetRadius_m { get; internal set; }
        /// <summary>+1 prograde (counter-clockwise in the parent's X-Y plane), −1 retrograde.</summary>
        [JsonProperty] public int Sense { get; internal set; } = 1;
        [JsonProperty] public DateTime StartDateTime { get; internal set; }
        /// <summary>Planned end at the throttle the planner assumed. The sim may run later if power is short.</summary>
        [JsonProperty] public DateTime PlannedArrival { get; internal set; }
        [JsonProperty] public DateTime ArrivedAt { get; internal set; }
        [JsonProperty] public DateTime LastProcessDateTime { get; internal set; }
        [JsonProperty] public LowThrustSpiralStatus Status { get; internal set; }

        /// <summary>Spiral state at <see cref="LastProcessDateTime"/> (or the planned start while waiting).</summary>
        [JsonProperty] public double Radius_m { get; internal set; }
        [JsonProperty] public double Angle_rad { get; internal set; }

        [JsonProperty] public double DeltaVSpent { get; internal set; }
        [JsonProperty] public double PropellantBurned_kg { get; internal set; }
        [JsonProperty] public double BurnSeconds { get; internal set; }
        [JsonProperty] public double EnergyWanted_kJ { get; internal set; }
        [JsonProperty] public double EnergyDrawn_kJ { get; internal set; }
        /// <summary>Share of nameplate thrust the last tick got from the power supply (1 with no Power Draw).</summary>
        [JsonProperty] public double LastThrottle { get; internal set; } = 1;

        /// <summary>
        /// The drive's load booked into the ship plant's must-run demand
        /// (<see cref="Energy.EnergyGenAbilityDB.Demand"/>, like warp and life support), kW:
        /// PowerDraw_kW × throttle while burning, 0 otherwise. The processor keeps it in step;
        /// removing the blob takes it back off the plant.
        /// </summary>
        [JsonProperty] public double DriveDemand_kW { get; internal set; }

        [JsonConstructor]
        private LowThrustSpiralDB() { }

        public LowThrustSpiralDB(Entity soiParent, double startRadius_m, double startAngle_rad, int sense,
            double targetRadius_m, DateTime start, DateTime plannedArrival)
        {
            SOIParent = soiParent ?? throw new ArgumentNullException(nameof(soiParent));
            Radius_m = startRadius_m;
            Angle_rad = startAngle_rad;
            Sense = sense >= 0 ? 1 : -1;
            TargetRadius_m = targetRadius_m;
            StartDateTime = start;
            LastProcessDateTime = start;
            PlannedArrival = plannedArrival;
            Status = LowThrustSpiralStatus.Waiting;
        }

        LowThrustSpiralDB(LowThrustSpiralDB db)
        {
            SOIParent = db.SOIParent;
            TargetRadius_m = db.TargetRadius_m;
            Sense = db.Sense;
            StartDateTime = db.StartDateTime;
            PlannedArrival = db.PlannedArrival;
            ArrivedAt = db.ArrivedAt;
            LastProcessDateTime = db.LastProcessDateTime;
            Status = db.Status;
            Radius_m = db.Radius_m;
            Angle_rad = db.Angle_rad;
            DeltaVSpent = db.DeltaVSpent;
            PropellantBurned_kg = db.PropellantBurned_kg;
            BurnSeconds = db.BurnSeconds;
            EnergyWanted_kJ = db.EnergyWanted_kJ;
            EnergyDrawn_kJ = db.EnergyDrawn_kJ;
            LastThrottle = db.LastThrottle;
            DriveDemand_kW = db.DriveDemand_kW;
        }

        [JsonIgnore]
        public bool IsDone => Status is LowThrustSpiralStatus.Arrived
            or LowThrustSpiralStatus.OutOfPropellant or LowThrustSpiralStatus.Aborted;

        public override object Clone() => new LowThrustSpiralDB(this);

        /// <summary>A leg removed by any path (the order ending, a cancel) takes its drive load off the plant.</summary>
        internal override void OnRemovedFromEntity()
        {
            if (DriveDemand_kW != 0 && OwningEntity is { IsValid: true, Manager: not null } ship)
                LowThrustSpiralProcessor.SetDriveDemand(ship, this, 0, LastProcessDateTime);
            DriveDemand_kW = 0;
        }
    }
}

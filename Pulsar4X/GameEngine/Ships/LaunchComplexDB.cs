using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Ships
{
    public class LaunchPad
    {
        /// <summary>The pad's rating, kg: what it lifts off Earth. What it lifts off its own body is <see cref="SurfaceLimits.Pad_kg"/>.</summary>
        [JsonProperty]
        public long MaxTonnage { get; set; }

        /// <summary>The delta-v its Spaceport is rated for, m/s (<see cref="SurfaceLimits.Reaches"/>). 0 for no limit.</summary>
        [JsonProperty]
        public double RatedDv_mps { get; set; }

        [JsonProperty]
        public string? ShipDesignId { get; set; }

        [JsonProperty]
        public string? ShipName { get; set; }

        [JsonProperty]
        public long ShipMass { get; set; }

        [JsonProperty]
        public double TargetOrbitRadius { get; set; }

        [JsonProperty]
        public bool ReadyToLaunch { get; set; }

        /// <summary>
        /// Cargo id of the propellant this pad burns, from its Spaceport design. Null in a save
        /// from before the choice: see <see cref="LaunchFuel"/>.
        /// </summary>
        [JsonProperty]
        public string? LaunchFuelId { get; set; }

        /// <summary>Cargo id of the propellant picked for this pad alone, over <see cref="LaunchFuelId"/>. Null until one is (<see cref="Pulsar4X.Storage.SpaceportFuel.SetPadFuel"/>).</summary>
        [JsonProperty]
        public string? PickedFuelId { get; set; }

        /// <summary>The launch fuel, checked by <see cref="LaunchComplexAtb.NormalizeLaunchFuel"/>: rp-1 unless the id is an allowed propellant.</summary>
        [JsonIgnore]
        public string LaunchFuel => LaunchComplexAtb.NormalizeLaunchFuel(PickedFuelId ?? LaunchFuelId);
    }

    public class LaunchQueueEntry
    {
        [JsonProperty]
        public string DesignId { get; set; } = "";

        [JsonProperty]
        public string ShipName { get; set; } = "";
    }

    public class LaunchComplexDB : BaseDataBlob
    {
        public Dictionary<string, LaunchPad> Pads { get; set; } = new();

        public List<LaunchQueueEntry> LaunchQueue { get; set; } = new();

        [JsonConstructor]
        public LaunchComplexDB() { }

        public LaunchComplexDB(string padId, LaunchPad pad)
        {
            Pads.Add(padId, pad);
        }

        public LaunchComplexDB(LaunchComplexDB db)
        {
            Pads = new Dictionary<string, LaunchPad>(db.Pads);
            LaunchQueue = new List<LaunchQueueEntry>(db.LaunchQueue);
        }

        public override object Clone()
        {
            return new LaunchComplexDB(this);
        }
    }
}

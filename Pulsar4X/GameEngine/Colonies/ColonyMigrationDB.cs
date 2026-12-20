using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// People of one species at an origin colony who have signed up to move to one destination colony and are waiting
    /// for a ship with Passenger Quarters. <see cref="Pushed"/> are leaving because the origin does not fit them
    /// (overcrowded, unhappy or starving); <see cref="Voluntary"/> are leaving for better wages and open jobs.
    /// </summary>
    public class PassengerQueue
    {
        [JsonProperty]
        public int DestinationId;
        [JsonProperty]
        public int SpeciesId;
        [JsonProperty]
        public long Pushed;
        [JsonProperty]
        public long Voluntary;

        [JsonIgnore]
        public long Waiting => Pushed + Voluntary;

        public PassengerQueue Copy() => new()
        {
            DestinationId = DestinationId,
            SpeciesId = SpeciesId,
            Pushed = Pushed,
            Voluntary = Voluntary,
        };
    }

    /// <summary>
    /// The passenger demand ledger of one colony (passengers and migration goal, 20 Dec 2026). Kept by
    /// <see cref="Pulsar4X.Logistics.MigrationBook.Refresh"/> once a day, read by the Passengers goal and the colony
    /// screens. A colony needs no Logistics Office for this: migration is not a market.
    /// </summary>
    public class ColonyMigrationDB : BaseDataBlob
    {
        /// <summary>People waiting here to leave, one row per destination and species.</summary>
        [JsonProperty]
        public List<PassengerQueue> Waiting { get; internal set; } = new();

        /// <summary>People this colony agreed to take in on the last refresh, all origins and species.</summary>
        [JsonProperty]
        public long Accepting { get; internal set; }

        /// <summary>Open jobs on the last refresh: wanted staff not yet filled.</summary>
        [JsonProperty]
        public long OpenJobs { get; internal set; }

        /// <summary>Plain words for the last refresh: who is moving, or why nobody wants to.</summary>
        [JsonProperty]
        public string Status { get; internal set; } = "";

        public ColonyMigrationDB() { }

        public ColonyMigrationDB(ColonyMigrationDB db)
        {
            foreach (var row in db.Waiting)
                Waiting.Add(row.Copy());
            Accepting = db.Accepting;
            OpenJobs = db.OpenJobs;
            Status = db.Status;
        }

        public override object Clone() => new ColonyMigrationDB(this);
    }
}

using Newtonsoft.Json;

namespace Pulsar4X.Sensors
{
    /// <summary>One contact a faction tracks (<see cref="Pulsar4X.Factions.FactionInfoDB.TrackedContacts"/>, <see cref="ContactTracking"/>).</summary>
    public class ContactTrack
    {
        [JsonProperty] public int EntityId { get; internal set; }
        /// <summary>The system it was last detected in.</summary>
        [JsonProperty] public string SystemId { get; internal set; } = "";
        /// <summary>The course later detections are compared with. Replaced after each alert.</summary>
        [JsonProperty] internal ContactMotion? Baseline;
        /// <summary>The motion the last detection saw.</summary>
        [JsonProperty] internal ContactMotion? Last;
        /// <summary>The last detection found it off course: a long burn is one alert.</summary>
        [JsonProperty] internal bool Burning;
        /// <summary>Alert when it comes near something; null without one.</summary>
        [JsonProperty] public ContactRangeTrigger? Range { get; internal set; }
    }

    /// <summary>Alert when a tracked contact comes within <see cref="Range_m"/> of <see cref="TargetId"/> (a colony, body or ship).</summary>
    public class ContactRangeTrigger
    {
        [JsonProperty] public int TargetId { get; internal set; }
        [JsonProperty] public double Range_m { get; internal set; }
        /// <summary>It is inside, and has been reported (or was inside when the trigger was set). It must leave before it can alert again.</summary>
        [JsonProperty] public bool Inside { get; internal set; }
    }
}

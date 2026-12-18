using System;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Salvage;

/// <summary>
/// Lifeboats (docs/plans/wrecks-salvage-spec.md): the surviving crew of a ship that wrecked with no life support, in a small neutral
/// body on the dead ship's orbit. A ship with a shuttlebay picks them up: crew of its own faction are rescued, others are taken
/// prisoner (<see cref="SalvageOps.Rescue"/>).
/// </summary>
public class LifeboatDB : BaseDataBlob
{
    [JsonProperty] public int Crew { get; set; }

    /// <summary>The faction the crew belong to.</summary>
    [JsonProperty] public int FactionId { get; set; }

    [JsonProperty] public string ShipName { get; set; } = "";

    [JsonProperty] public DateTime LaunchedAt { get; set; }

    [JsonConstructor]
    public LifeboatDB() { }

    public LifeboatDB(LifeboatDB other)
    {
        Crew = other.Crew;
        FactionId = other.FactionId;
        ShipName = other.ShipName;
        LaunchedAt = other.LaunchedAt;
    }

    public override object Clone() => new LifeboatDB(this);
}

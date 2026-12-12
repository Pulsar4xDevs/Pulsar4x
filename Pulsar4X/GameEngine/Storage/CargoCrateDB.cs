using System;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Storage;

/// <summary>
/// Marks a salvage crate: cargo thrown clear when a hold was destroyed. A crate belongs to no faction
/// (<see cref="Pulsar4X.Engine.Game.NeutralFactionId"/>), so a ship of any faction with a shuttlebay may take part
/// in a cargo transfer with it, and it removes itself once it is emptied (see <see cref="CargoCrates"/>).
/// </summary>
public class CargoCrateDB : BaseDataBlob
{
    /// <summary>Name of the ship or station that lost the cargo, for display.</summary>
    [JsonProperty]
    public string SourceName { get; internal set; } = "";

    /// <summary>The faction that owned the entity that lost the cargo. It is shown the crate when it appears.</summary>
    [JsonProperty]
    public int FormerOwnerId { get; internal set; }

    /// <summary>Star-system time the crate was thrown clear.</summary>
    [JsonProperty]
    public DateTime CreatedAt { get; internal set; }

    [JsonConstructor]
    public CargoCrateDB() { }

    public CargoCrateDB(CargoCrateDB other)
    {
        SourceName = other.SourceName;
        FormerOwnerId = other.FormerOwnerId;
        CreatedAt = other.CreatedAt;
    }

    public override object Clone() => new CargoCrateDB(this);
}

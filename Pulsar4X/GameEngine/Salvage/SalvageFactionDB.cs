using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.Salvage;

/// <summary>
/// A faction's salvage record (docs/plans/wrecks-salvage-spec.md): the foreign designs it has studied (reverse engineering, once
/// each), the prisoners it holds by their faction, and the rescued crew it holds with no berth to put them in.
/// </summary>
public class SalvageFactionDB : BaseDataBlob
{
    [JsonProperty] public HashSet<string> StudiedDesigns { get; set; } = new();

    /// <summary>Prisoners taken from wrecks and lifeboats, by the faction they belong to.</summary>
    [JsonProperty] public Dictionary<int, int> Prisoners { get; set; } = new();

    /// <summary>Own crew rescued with no free berth on the rescuing ship: held aboard as passengers until a home is found.</summary>
    [JsonProperty] public int RescuedCrew { get; set; }

    [JsonConstructor]
    public SalvageFactionDB() { }

    public SalvageFactionDB(SalvageFactionDB other)
    {
        StudiedDesigns = new HashSet<string>(other.StudiedDesigns);
        Prisoners = new Dictionary<int, int>(other.Prisoners);
        RescuedCrew = other.RescuedCrew;
    }

    public override object Clone() => new SalvageFactionDB(this);

    /// <summary>The faction's record, made on first use.</summary>
    public static SalvageFactionDB Of(Entity faction)
    {
        if (!faction.TryGetDataBlob<SalvageFactionDB>(out var db))
        {
            db = new SalvageFactionDB();
            faction.SetDataBlob(db);
        }
        return db;
    }
}

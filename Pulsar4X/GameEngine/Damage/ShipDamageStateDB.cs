using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Damage;

/// <summary>
/// A damage engine's own saved state for a ship (its blob), kept only for an engine with
/// <see cref="Pulsar4X.Damage.Abstractions.DamageCaps.StateBlob"/>. Health is not in here: it lives on the components.
/// Removed when another engine changes the ship, since the blob no longer matches the health.
/// </summary>
public class ShipDamageStateDB : BaseDataBlob
{
    [JsonProperty] public string EngineId { get; internal set; } = "";
    [JsonProperty] public string EngineVersion { get; internal set; } = "";
    [JsonProperty] public string SceneHash { get; internal set; } = "";
    [JsonProperty] public byte[]? EngineBlob { get; internal set; }
    [JsonProperty] public int BlobSchema { get; internal set; }

    /// <summary>
    /// The engine said its state goes on changing with game time (a fire burning, a hull venting): see
    /// <see cref="DamageService.BringUpToDate"/>.
    /// </summary>
    [JsonProperty] public bool ChangesOverTime { get; internal set; }

    public override object Clone() => new ShipDamageStateDB
    {
        EngineId = EngineId,
        EngineVersion = EngineVersion,
        SceneHash = SceneHash,
        EngineBlob = (byte[]?)EngineBlob?.Clone(),
        BlobSchema = BlobSchema,
        ChangesOverTime = ChangesOverTime,
    };
}

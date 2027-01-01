using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Datablobs;
using Pulsar4X.Components;
using Pulsar4X.Factions;

namespace Pulsar4X.Storage;

public class CargoTransferAtb : IComponentDesignAttribute
{
    /// <summary>
    /// Gets or sets the transfer rate.
    /// </summary>
    /// <value>The transfer rate in Kg/s, at the rated delta-v when there is one (<see cref="RatedDv_ms"/>)</value>
    [JsonProperty]
    public double TransferRate_kgs { get; internal set; }
    /// <summary>
    /// Gets or sets the transfer range: the furthest it reaches (with a rated delta-v, where a launch carries only 1 kg).
    /// </summary>
    /// <value>DeltaV in m/s, Low Earth Orbit is about 10000m/s</value>
    [JsonProperty]
    public double TransferRange_ms { get; internal set; }

    /// <summary>The delta-v (m/s) the rate is given at, falling above it and rising below (<see cref="TransferBay"/>); 0, as in older saves, for a flat rate out to the range.</summary>
    [JsonProperty]
    public double RatedDv_ms { get; internal set; }
    [JsonProperty]
    public double ExhaustVelocity_mps { get; internal set; }
    /// <summary>Cargo a launch carries to the rated delta-v, kg.</summary>
    [JsonProperty]
    public double PayloadKg { get; internal set; }
    /// <summary>The most a launch vehicle holds, kg.</summary>
    [JsonProperty]
    public double MaxPayloadKg { get; internal set; }
    [JsonProperty]
    public double DryMassKg { get; internal set; }

    [JsonIgnore]
    public TransferBay Bay => new(TransferRate_kgs, TransferRange_ms, RatedDv_ms, ExhaustVelocity_mps, PayloadKg, MaxPayloadKg, DryMassKg);

    [JsonConstructor]
    CargoTransferAtb() { }

    public CargoTransferAtb(double rate_kgs, double rangeDV_ms)
    {
        TransferRate_kgs = rate_kgs;
        TransferRange_ms = rangeDV_ms;
    }

    /// <summary>A bay whose rate follows the rocket equation about <paramref name="ratedDv_ms"/>; its range is where a launch carries 1 kg.</summary>
    public CargoTransferAtb(double rate_kgs, double ratedDv_ms, double exhaustVelocity_mps, double payloadKg, double maxPayloadKg, double dryMassKg)
        : this(rate_kgs, TransferBay.MaxRangeDv_mps(ratedDv_ms, exhaustVelocity_mps, payloadKg, dryMassKg))
    {
        RatedDv_ms = ratedDv_ms;
        ExhaustVelocity_mps = exhaustVelocity_mps;
        PayloadKg = payloadKg;
        MaxPayloadKg = maxPayloadKg;
        DryMassKg = dryMassKg;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.HasDataBlob<CargoStorageDB>())
        {
            var newdb = new CargoStorageDB();
            parentEntity.SetDataBlob(newdb);
        }

        // The part's own storage, if it has any, is added by its CargoStorageAtb.
        StorageSpaceProcessor.RefreshTransferBays(parentEntity);
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentRemoved(Entity parentEntity, ComponentInstance componentInstance)
    {
        StorageSpaceProcessor.RefreshTransferBays(parentEntity);
    }

    public string AtbName()
    {
        return "Cargo Transfer Rate";
    }

    public string AtbDescription()
    {
        if (RatedDv_ms > 0)
            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"Adds {TransferRate_kgs:0.###} kg/s at {RatedDv_ms:0} m/s Dv, more below it and less above, to {TransferRange_ms:0} m/s");
        return "Adds " + TransferRate_kgs.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " kg/s at up to "
            + TransferRange_ms.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m/s Dv";
    }
}
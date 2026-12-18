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
    /// <value>The transfer rate in Kg/s</value>
    [JsonProperty]
    public double TransferRate_kgs { get; internal set; }
    /// <summary>
    /// Gets or sets the transfer range.
    /// </summary>
    /// <value>DeltaV in m/s, Low Earth Orbit is about 10000m/s</value>
    [JsonProperty]
    public double TransferRange_ms { get; internal set; }

    [JsonConstructor]
    CargoTransferAtb() { }

    public CargoTransferAtb(double rate_kgs, double rangeDV_ms)
    {
        TransferRate_kgs = rate_kgs;
        TransferRange_ms = rangeDV_ms;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.HasDataBlob<CargoStorageDB>())
        {
            var newdb = new CargoStorageDB();
            parentEntity.SetDataBlob(newdb);
        }
        
        StorageSpaceProcessor.RecalcVolumeCapacityAndRates(parentEntity);
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        StorageSpaceProcessor.RecalcVolumeCapacityAndRates(parentEntity);
    }

    public string AtbName()
    {
        return "Cargo Transfer Rate";
    }

    public string AtbDescription()
    {
        return "Adds " + TransferRate_kgs.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " kg/s at up to "
            + TransferRange_ms.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m/s Dv";
    }
}
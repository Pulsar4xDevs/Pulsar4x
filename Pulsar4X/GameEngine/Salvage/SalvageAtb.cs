using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Salvage;

/// <summary>
/// A salvage module (docs/plans/wrecks-salvage-spec.md, spec item 5): cutters, grapples and a small smelter-free scrap line. It strips
/// a wreck at <see cref="Rate_kgPerDay"/> within <see cref="Range_mps"/> (a delta-v difference, as the shuttlebays' transfer range).
/// Installing it adds nothing: the salvage job reads the ship's parts (<see cref="SalvageOps.RateOf"/>).
/// </summary>
public class SalvageAtb : IComponentDesignAttribute
{
    /// <summary>Wreck mass (parts and hull) it cuts free a day, kg.</summary>
    public double Rate_kgPerDay { get; internal set; }

    /// <summary>How far its work pods reach, as a delta-v difference, m/s.</summary>
    public double Range_mps { get; internal set; }

    public SalvageAtb(double rate_kgPerDay, double range_mps)
    {
        Rate_kgPerDay = rate_kgPerDay;
        Range_mps = range_mps;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Salvage";

    public string AtbDescription() => $"Strips {Rate_kgPerDay / 1000:0.#} t of wreck a day at up to {Range_mps:0} m/s Dv";
}

using System;
using System.Globalization;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Storage;

/// <summary>
/// An ordnance rack's hoists. They move only what stows in the rack (<see cref="Moves"/>), between two ends in space within their
/// range, on top of the end's ordinary transfer rate (<see cref="CargoTransferProcessor"/>). They are no shuttlebay: they give a
/// ship no cargo transfer rate, no range and no shuttles. Launchers load straight from the store in their own reload time.
/// </summary>
public class OrdnanceHoistAtb : IComponentDesignAttribute
{
    /// <summary>kg/s of ordnance.</summary>
    [JsonProperty]
    public double Rate_kgs { get; internal set; }
    /// <summary>The furthest the hoists hand ordnance across, m/s of delta-v.</summary>
    [JsonProperty]
    public double Range_ms { get; internal set; }

    [JsonConstructor]
    OrdnanceHoistAtb() { }

    public OrdnanceHoistAtb(double rate_kgs, double range_ms)
    {
        Rate_kgs = rate_kgs;
        Range_ms = range_ms;
    }

    /// <summary>True for what the hoists move: cargo that stows in an ordnance rack.</summary>
    internal static bool Moves(ICargoable item) => item.CargoTypeID == CoreIds.OrdnanceStorage;

    /// <summary>
    /// What the working hoists of <paramref name="end"/> add for ordnance across <paramref name="leg"/>, kg/s before crew. 0 between a
    /// colony on the ground and orbit: only shuttles, a Spaceport or drop pods make that trip.
    /// </summary>
    internal static double RateOf(Entity? end, SurfaceLaunch.Leg leg)
    {
        if (end == null || leg.Surface != null || !end.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            || !instances.TryGetComponentsByAttribute<OrdnanceHoistAtb>(out var racks))
            return 0;
        double rate = 0;
        foreach (var rack in racks)
            if (rack.IsWorking && rack.Design.TryGetAttribute<OrdnanceHoistAtb>(out var hoist) && leg.Dv_mps <= hoist.Range_ms)
                rate += hoist.Rate_kgs;
        return rate;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Ordnance Hoists";

    public string AtbDescription()
        => string.Create(CultureInfo.InvariantCulture,
            $"Moves ordnance {Rate_kgs:0.###} kg/s faster between ships up to {Range_ms:0} m/s Dv apart. Adds nothing for other cargo");
}

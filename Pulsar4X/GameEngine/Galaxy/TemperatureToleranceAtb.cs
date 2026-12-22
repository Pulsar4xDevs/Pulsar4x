using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Galaxy;

/// <summary>
/// Declares the surface temperature range (in degrees C) a piece of infrastructure can
/// operate within. A body whose temperature falls outside [MinTemperature, MaxTemperature]
/// receives no population support from this design. The body's temperature is its
/// atmosphere's surface temperature, or its base temperature when it has no atmosphere
/// (<see cref="BodyTemperature"/>), as the species colony cost reads it.
/// </summary>
public class TemperatureToleranceAtb : IComponentDesignAttribute
{
    public double MinTemperature;
    public double MaxTemperature;

    public TemperatureToleranceAtb() { }

    public TemperatureToleranceAtb(double minTemperature, double maxTemperature)
    {
        MinTemperature = minTemperature;
        MaxTemperature = maxTemperature;
    }

    public bool SupportsBodyTemperature(double bodyTemperatureC)
    {
        return bodyTemperatureC >= MinTemperature && bodyTemperatureC <= MaxTemperature;
    }

    /// <summary>
    /// The body's surface temperature in degrees C: the atmosphere's surface temperature, else the base temperature,
    /// else 0. Same reading as SpeciesDBExtensions.ColonyTemperatureCost.
    /// </summary>
    public static double BodyTemperature(Entity body)
    {
        if (body.TryGetDataBlob<AtmosphereDB>(out var atmosphere))
            return atmosphere.SurfaceTemperature;
        if (body.TryGetDataBlob<SystemBodyInfoDB>(out var info))
            return info.BaseTemperature;
        return 0;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Temperature Tolerance";

    public string AtbDescription()
        => "Operates between " + MinTemperature.ToString("0") + " °C and " + MaxTemperature.ToString("0") + " °C";
}

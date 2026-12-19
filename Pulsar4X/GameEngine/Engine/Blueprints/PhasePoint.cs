namespace Pulsar4X.Blueprints;

/// <summary>A pressure and temperature pair for a material's triple and critical points.</summary>
public struct PhasePoint
{
    public float Bar;
    public float Kelvin;

    public PhasePoint(float bar, float kelvin)
    {
        Bar = bar;
        Kelvin = kelvin;
    }
}

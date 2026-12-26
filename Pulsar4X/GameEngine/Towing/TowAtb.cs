using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Towing;

/// <summary>
/// A towing rig (docs/design/towing.md): grapples and a truss that hold another hull behind the ship. A ship tows one hull at a
/// time, of up to the summed <see cref="MaxMass_kg"/> of its working rigs. Installing it adds nothing: the tow reads the ship's
/// parts (<see cref="Tow.RatingOf"/>).
/// </summary>
public class TowAtb : IComponentDesignAttribute
{
    /// <summary>The heaviest hull it holds under way, cargo and fuel included, kg.</summary>
    public double MaxMass_kg { get; internal set; }

    public TowAtb(double maxMass_kg)
    {
        MaxMass_kg = maxMass_kg;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Towing";

    public string AtbDescription() => $"Tows a hull of up to {MaxMass_kg / 1000:#,0} t";
}

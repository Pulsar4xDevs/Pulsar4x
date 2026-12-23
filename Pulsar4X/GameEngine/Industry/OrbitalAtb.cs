using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;

namespace Pulsar4X.Industry;

/// <summary>
/// A colony facility that hangs in orbit over its colony (industry progression plan v3: the Zero-G Module and the Orbital
/// Drydock). The colony needs a Spaceport to lift it. Its production line is an orbital one
/// (<see cref="IndustryAbilityDB.ProductionLine.Orbital"/>): a hull finished there goes straight to orbit, with no pad and
/// no tonnage limit. It shares the colony's stores, power and crew; a free-standing station is docs/plans/stations.md.
/// </summary>
public class OrbitalAtb : IComponentDesignAttribute
{
    public const string NeedsSpaceport = "An orbital facility needs a Spaceport on the colony to lift it.";

    public OrbitalAtb() { }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    /// <summary>Why this design cannot go up over a colony, or null.</summary>
    public static string? InstallRefusal(ComponentDesign design, Entity colony)
        => design.HasAttribute<OrbitalAtb>() && !(colony.TryGetDataBlob<LaunchComplexDB>(out var launch) && launch.Pads.Count > 0)
            ? NeedsSpaceport : null;

    public string AtbName() => "Orbital";

    public string AtbDescription() => "Hangs in orbit over the colony. Needs a Spaceport to lift it.";
}

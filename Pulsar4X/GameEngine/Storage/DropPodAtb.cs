using System;
using System.Globalization;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Storage;

/// <summary>
/// Prefab drop pods 1219: a prefab facility packed as drop pods. A ship in low orbit can drop it one way down onto a colony with no
/// Spaceport and no special shuttles: aerobraking and parachutes on a world with an atmosphere, retro-rockets on a low-gravity
/// airless one (<see cref="DropPods"/>). It cannot be lifted off again without a Spaceport. One unit packs into
/// <see cref="PodsFor"/> pods of up to <see cref="KgPerPod"/> each. Set from the template JSON (a hidden property with
/// <c>AtbConstrArgs(kgPerPod, maxPods)</c>, or <c>AtbConstrArgs(kgPerPod, maxPods, 1)</c> for one that sets itself up on landing,
/// <see cref="SelfDeploys"/>); it does nothing when the facility is installed.
/// </summary>
public class DropPodAtb : IComponentDesignAttribute
{
    /// <summary>Most a single drop pod carries, kg.</summary>
    [JsonProperty]
    public double KgPerPod { get; internal set; } = DropPods.DefaultKgPerPod;

    /// <summary>Most pods one unit is packed into, however heavy.</summary>
    [JsonProperty]
    public int MaxPods { get; internal set; } = DropPods.DefaultMaxPods;

    /// <summary>
    /// Construction bay seeding 1219: true when the facility unpacks itself where it lands (inflates and folds out, with no construction
    /// office): Prefab Infrastructure and the Prefab Construction Office. Any other drop pod lands packed, a crate for a construction
    /// office on the colony to assemble.
    /// </summary>
    [JsonProperty]
    public bool SelfDeploys { get; internal set; }

    [JsonConstructor]
    DropPodAtb() { }

    public DropPodAtb(double kgPerPod) : this(kgPerPod, DropPods.DefaultMaxPods) { }

    public DropPodAtb(double kgPerPod, double maxPods) : this(kgPerPod, maxPods, 0) { }

    public DropPodAtb(double kgPerPod, double maxPods, double selfDeploys)
    {
        KgPerPod = double.IsFinite(kgPerPod) && kgPerPod > 0 ? kgPerPod : DropPods.DefaultKgPerPod;
        MaxPods = double.IsFinite(maxPods) && maxPods >= 1 ? (int)Math.Round(maxPods) : DropPods.DefaultMaxPods;
        SelfDeploys = selfDeploys > 0;
    }

    /// <summary>Pods one unit of <paramref name="massKg"/> packs into: ceil(mass / <see cref="KgPerPod"/>), 1 to <see cref="MaxPods"/>.</summary>
    public int PodsFor(double massKg)
    {
        if (!(massKg > 0))
            return 1;
        return (int)Math.Clamp(Math.Ceiling(massKg / KgPerPod - 1e-9), 1, MaxPods);
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Drop Pod";

    public string AtbDescription()
        => "Drop pods (up to " + KgPerPod.ToString("0", CultureInfo.InvariantCulture) + " kg each): can be dropped from low orbit one way down "
           + "onto a colony without a Spaceport; cannot be lifted off again without one. "
           + (SelfDeploys ? "Sets itself up where it lands." : "Lands packed, for a construction office to assemble.");
}

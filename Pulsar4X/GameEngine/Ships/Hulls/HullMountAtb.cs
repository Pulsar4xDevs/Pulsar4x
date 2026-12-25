using System;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// A hull mount: a piece of structure (a ring, a truss, a hub) whose mount points hold a ship's parts together
/// (docs/plans/hull-mounts.md). The points are data, in the template's MountPoints; the size is the design's own, from here.
/// </summary>
public class HullMountAtb : IComponentDesignAttribute
{
    /// <summary>What it is drawn as (<see cref="HullMountModels"/>): "ring", "truss", "hub", "cluster" or "wheel". Any other word is drawn from the template's shape.</summary>
    public string Shape { get; set; }

    /// <summary>Its length along its own axis, metres.</summary>
    public double LengthM { get; set; }

    /// <summary>Its size across, metres.</summary>
    public double DiameterM { get; set; }

    public HullMountAtb(string shape, double lengthM, double diameterM)
    {
        Shape = shape;
        LengthM = Math.Max(0.1, lengthM);
        DiameterM = Math.Max(0.1, diameterM);
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Hull Mount";

    public string AtbDescription() => $"Holds a ship's parts together. {LengthM:0.#} m long, {DiameterM:0.#} m across";
}

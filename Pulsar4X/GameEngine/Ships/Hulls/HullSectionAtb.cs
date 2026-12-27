using System;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// A hull section: a hollow piece of a ship's hull. Sections join end to end or side by side; components go inside one, or stand on its
/// skin (docs/plans/hull-sections.md). Its shape is worked out by <see cref="SectionShape"/>.
/// </summary>
public class HullSectionAtb : IComponentDesignAttribute
{
    public const string Body = "body", Nose = "nose", Taper = "taper", Node = "node";

    /// <summary>"body" (a straight tube), "nose" (rounded off at its fore end), "taper" (from one width to another) or "node" (joined on all six sides). Any other word is a body.</summary>
    public string Shape { get; set; }

    /// <summary>Its length along its own axis, metres.</summary>
    public double LengthM { get; set; }

    /// <summary>Its size across at the aft end, metres.</summary>
    public double DiameterM { get; set; }

    /// <summary>Its size across at the fore end, metres: other than <see cref="DiameterM"/> only for a taper.</summary>
    public double ForeDiameterM { get; set; }

    public HullSectionAtb(string shape, double lengthM, double diameterM, double foreDiameterM)
    {
        static double Size(double m) => double.IsFinite(m) ? Math.Max(0.5, m) : 0.5;
        Shape = shape;
        LengthM = Size(lengthM);
        DiameterM = Size(diameterM);
        ForeDiameterM = shape == Taper ? Size(foreDiameterM) : DiameterM;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Hull Section";

    public string AtbDescription() => $"{LengthM:0.#} m long, {DiameterM:0.#} m across{(Shape == Taper ? $" to {ForeDiameterM:0.#} m" : "")}, with {new SectionShape(this).RoomM3:#,0} m³ of room inside";
}

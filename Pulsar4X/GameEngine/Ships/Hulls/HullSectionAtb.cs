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
    public const string Body = "body", Nose = "nose", Taper = "taper", Node = "node", Sphere = "sphere", Disk = "disk", Port = "port", Bend = "bend";

    /// <summary>The sharpest a bend turns, degrees.</summary>
    public const double MaxBendDeg = 90;

    /// <summary>
    /// "body" (a straight tube), "nose" (rounded off at its fore end), "taper" (from one width to another), "node" (joined on all six
    /// sides), "sphere", "disk" (wide and flat, with a rounded rim), "port" (a stub that stands on another section's skin, for others to
    /// join) or "bend" (a curved tube). Any other word is a body.
    /// </summary>
    public string Shape { get; set; }

    /// <summary>Its length along its own axis, metres; a bend's along the curve. A sphere's follows from its width.</summary>
    public double LengthM { get; set; }

    /// <summary>Its size across at the aft end, metres.</summary>
    public double DiameterM { get; set; }

    /// <summary>Its size across at the fore end, metres: other than <see cref="DiameterM"/> only for a taper.</summary>
    public double ForeDiameterM { get; set; }

    /// <summary>How far a bend turns, degrees; 0 for the rest.</summary>
    public double AngleDeg { get; set; }

    public HullSectionAtb(string shape, double lengthM, double diameterM, double foreDiameterM, double angleDeg)
    {
        static double Size(double m) => double.IsFinite(m) ? Math.Max(0.5, m) : 0.5;
        Shape = shape;
        LengthM = Size(lengthM);
        DiameterM = Size(diameterM);
        ForeDiameterM = shape == Taper ? Size(foreDiameterM) : DiameterM;
        AngleDeg = shape == Bend && double.IsFinite(angleDeg) ? Math.Clamp(angleDeg, 0, MaxBendDeg) : 0;
        if (shape == Sphere)
            LengthM = DiameterM * Math.Sqrt(1 - SectionShape.SphereFlat * SectionShape.SphereFlat);
        // Its inner side cannot turn tighter than on the spot.
        if (shape == Bend)
            LengthM = Math.Max(LengthM, AngleDeg * Math.PI / 180 * DiameterM / 2);
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    public string AtbName() => "Hull Section";

    public string AtbDescription() => $"{LengthM:0.#} m long, {DiameterM:0.#} m across{(Shape == Taper ? $" to {ForeDiameterM:0.#} m" : Shape == Bend ? $", turning {AngleDeg:0.#} degrees" : "")}, with {new SectionShape(this).RoomM3:#,0} m³ of room inside";
}

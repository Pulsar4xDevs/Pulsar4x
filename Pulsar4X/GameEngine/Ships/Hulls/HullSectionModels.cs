using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Hulls;

/// <summary>What a hull section looks like (<see cref="SectionShape"/>), in its own frame: its middle at the origin, its length along +X.</summary>
public static class HullSectionModels
{
    /// <summary>
    /// A zone of the section as a damage scene has it, a hollow tube as wide as the section is at its widest: the first its skin, the
    /// second the frames that stiffen it, lining the skin.
    /// </summary>
    public static ZoneSolid3D Envelope(SectionShape section, int zone, double volumeM3)
    {
        // Closed at both ends: DamageSim3D refuses a ship with a hollow as long as its solid.
        const double inside = 0.9;
        bool frames = zone > 0;
        double width = section.Atb.Shape == HullSectionAtb.Node ? SectionShape.NodeBody * section.WidestM : section.WidestM;
        double length = (frames ? inside : 1) * section.Atb.LengthM;
        width -= frames ? section.WallM : 0;
        return new ZoneSolid3D(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, length, width, width, volumeM3 * (frames ? 0.3 : 0.7))
        {
            HollowLengthM = inside * length,
            HollowWidthM = width - section.WallM,
        };
    }

    /// <summary>The section's solids for the views: its skin, and a band round each end another section can join.</summary>
    public static List<ZoneSolid3D> Of(ComponentDesign design)
    {
        var solids = new List<ZoneSolid3D>();
        if (SectionShape.Of(design) is not { } section)
            return solids;
        double length = section.Atb.LengthM, wide = section.WidestM, band = Math.Min(0.06 * wide, 0.05 * length);
        void Add(SolidForm form, Vec3d centre, Vec3d axis, double l, double w, IReadOnlyList<Vec2d>? profile = null)
            => solids.Add(new ZoneSolid3D(form, centre, axis, l, w, w, Math.Max(1e-3, 0.7 * l * w * w)) { Profile = profile });
        if (section.Atb.Shape is HullSectionAtb.Nose or HullSectionAtb.Taper)
            Add(SolidForm.Bell, Vec3d.Zero, Vec3d.Fore, length, wide, section.Outline());
        else
            Add(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, length, 2 * section.RadiusAt(0));
        foreach (var end in section.Ends())
        {
            bool along = Math.Abs(end.Normal.X) > 0.5;
            double width = along ? 2 * section.RadiusAt(end.Position.X) : 0.5 * wide, depth = along ? band : 0.16 * wide;
            Add(SolidForm.Cylinder, end.Position - end.Normal * (depth / 2), end.Normal, depth, along ? 1.015 * width : width);
        }
        return solids;
    }
}

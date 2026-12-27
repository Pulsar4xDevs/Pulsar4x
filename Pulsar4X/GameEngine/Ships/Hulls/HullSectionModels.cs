using System;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Hulls;

/// <summary>What a hull section looks like (<see cref="SectionShape"/>), in its own frame: its middle at the origin, its length along +X.</summary>
public static class HullSectionModels
{
    /// <summary>
    /// Zone <paramref name="zone"/> of the section's <paramref name="zones"/> as a damage scene has it, in the section's own frame: a hollow tube as
    /// wide as the section is at its widest (a ball for a sphere), the first its skin, the second the frames that stiffen it, lining the
    /// skin. A bend's zones are straight lengths of it, one after the other, aft to fore.
    /// </summary>
    public static ZoneSolid3D Envelope(SectionShape section, int zone, int zones, double volumeM3)
    {
        // Closed at both ends: DamageSim3D refuses a ship with a hollow as long as its solid.
        const double inside = 0.9;
        if (section.IsBent)
        {
            double step = section.Atb.LengthM / zones, wide = section.WidestM;
            var at = section.Frame((zone + 0.5) * step - section.HalfLengthM);
            return new ZoneSolid3D(SolidForm.Cylinder, at.Position, at.Fore, step, wide, wide, volumeM3 / zones)
            {
                HollowLengthM = inside * step,
                HollowWidthM = wide - 2 * section.WallM,
            };
        }
        bool frames = zone % 2 > 0;
        double width = section.Atb.Shape == HullSectionAtb.Node ? SectionShape.NodeBody * section.WidestM : section.WidestM;
        double length = (frames ? inside : 1) * section.Atb.LengthM;
        width -= frames ? section.WallM : 0;
        // A bend that does not turn has the zones of one, in pairs.
        double share = (frames ? 0.3 : 0.7) / Math.Max(1, zones / 2);
        return new ZoneSolid3D(section.Atb.Shape == HullSectionAtb.Sphere ? SolidForm.Sphere : SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, length, width, width, volumeM3 * share)
        {
            HollowLengthM = inside * length,
            HollowWidthM = width - section.WallM,
        };
    }

    /// <summary>
    /// The section's solids for the views: its skin, and a band round each end another section can join. Its tube goes on
    /// <paramref name="skirtM"/> metres aft of its aft end and <paramref name="foreSkirtM"/> fore of its fore end, under the skin it is joined to there.
    /// </summary>
    public static List<ZoneSolid3D> Of(ComponentDesign design, double skirtM = 0, double foreSkirtM = 0)
    {
        var solids = new List<ZoneSolid3D>();
        if (SectionShape.Of(design) is not { } section)
            return solids;
        double length = section.Atb.LengthM, wide = section.WidestM, band = Math.Min(0.06 * wide, 0.05 * length);
        void Add(SolidForm form, Vec3d centre, Vec3d axis, double l, double w, IReadOnlyList<Vec2d>? profile = null)
            => solids.Add(new ZoneSolid3D(form, centre, axis, l, w, w, Math.Max(1e-3, 0.7 * l * w * w)) { Profile = profile });
        if (section.Atb.Shape is HullSectionAtb.Nose or HullSectionAtb.Taper or HullSectionAtb.Sphere or HullSectionAtb.Disk)
            Add(SolidForm.Bell, Vec3d.Zero, Vec3d.Fore, length, wide, section.Outline());
        else if (section.IsBent)
        {
            var middle = section.Frame(0);
            Add(SolidForm.Cylinder, middle.Position, middle.Fore, length, wide);
            solids[^1] = solids[^1] with { BendM = section.ToCircle };
        }
        else if (section.IsPort)
            Add(SolidForm.Cylinder, Vec3d.Fore * (-skirtM / 2), Vec3d.Fore, length + skirtM, wide);
        else
            Add(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, length, 2 * section.RadiusAt(0));
        foreach (var end in section.Ends())
        {
            // The flat of a disk is no one section's width.
            if (section.Atb.Shape == HullSectionAtb.Disk)
                continue;
            bool along = end.Id is SectionShape.Fore or SectionShape.Aft;
            double skirt = end.Id == SectionShape.Fore ? foreSkirtM : end.Id == SectionShape.Aft ? skirtM : 0;
            if (skirt > 0)
                Add(SolidForm.Cylinder, end.Position + end.Normal * (skirt / 2), end.Normal, skirt, 2 * section.EndRadius(end.Id));
            double width = 2 * section.EndRadius(end.Id), depth = along ? band : 0.16 * wide;
            Add(SolidForm.Cylinder, end.Position - end.Normal * (depth / 2), end.Normal, depth, along ? 1.015 * width : width);
        }
        return solids;
    }
}

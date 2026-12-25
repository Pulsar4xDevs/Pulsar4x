using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// What a hull mount looks like (<see cref="HullMountAtb.Shape"/>), in its own frame: its middle at the origin, its length along +X.
/// For the views only: a damage scene has the mount as plain cylinders (<see cref="Envelope"/>).
/// </summary>
public static class HullMountModels
{
    static readonly Vec3d Port = new(0, 1, 0), Up = new(0, 0, 1);

    /// <summary>
    /// A zone of the mount's shape as a damage scene has it: a cylinder of the mount's length, the first zone as wide as the mount
    /// and any other its own share of that (the joint down its middle, which carries the load).
    /// </summary>
    public static ZoneSolid3D Envelope(HullMountAtb mount, ComponentShapeSpec shape, int zone, double volumeM3)
    {
        var z = shape.Zones[zone];
        double width = zone == 0 ? 1 : Math.Clamp(z.H, 0.01, 1);
        double core = zone == 0 ? shape.Zones.Skip(1).Select(o => Math.Clamp(o.H, 0.01, 1)).DefaultIfEmpty(0).Max() : 0;
        double share = shape.Zones.Count == 1 ? 1 : zone == 0 ? 0.75 : 0.25 / (shape.Zones.Count - 1);
        // The hollow for the joint is closed at both ends: DamageSim3D refuses a ship with one as long as its solid.
        const double inside = 0.9;
        return new ZoneSolid3D(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, (zone == 0 ? 1 : inside) * mount.LengthM, width * mount.DiameterM, width * mount.DiameterM, volumeM3 * share)
        {
            HollowLengthM = core > 0 ? inside * mount.LengthM : 0,
            HollowWidthM = core * mount.DiameterM,
        };
    }

    /// <summary>The mount's solids, drawn round its points: each point ends on a solid.</summary>
    public static List<ZoneSolid3D> Of(ComponentDesign design, IReadOnlyList<MountPoint> points)
    {
        var solids = new List<ZoneSolid3D>();
        if (!design.TryGetAttribute<HullMountAtb>(out var mount))
            return solids;
        double l = mount.LengthM, d = mount.DiameterM, r = d / 2;
        void Add(SolidForm form, Vec3d centre, Vec3d axis, double length, double width, double height)
            => solids.Add(new ZoneSolid3D(form, centre, axis, length, width, height, Math.Max(1e-3, length * width * height * (form == SolidForm.Column ? 1 : 0.7))));
        void Bar(Vec3d a, Vec3d b, double thick, SolidForm form = SolidForm.Column)
        {
            if ((b - a).Length > 1e-3)
                Add(form, (a + b) * 0.5, (b - a).Normalized(), (b - a).Length, thick, thick);
        }
        switch (mount.Shape)
        {
            case "ring":
            {
                double tube = Math.Min(l, 0.3 * d);
                Add(SolidForm.Torus, Vec3d.Zero, Vec3d.Fore, tube, d, d);
                // A cross and a boss carry the joint where the parts are narrower than the ring.
                foreach (var arm in new[] { Port, Up })
                    Bar(arm * -(r - tube / 2), arm * (r - tube / 2), 0.4 * tube);
                Add(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, l, 0.24 * d, 0.24 * d);
                break;
            }
            case "truss":
            {
                double bar = 0.08 * d, side = r - bar / 2;
                foreach (int y in new[] { 1, -1 })
                    foreach (int z in new[] { 1, -1 })
                        Bar(new Vec3d(-l / 2, y * side, z * side), new Vec3d(l / 2, y * side, z * side), bar);
                int bays = Math.Clamp((int)Math.Round(l / d), 1, 12);
                for (int i = 0; i <= bays; i++)
                {
                    double x = (-0.5 + (double)i / bays) * (l - bar);
                    foreach (int s in new[] { 1, -1 })
                    {
                        Bar(new Vec3d(x, -side, s * side), new Vec3d(x, side, s * side), bar);
                        Bar(new Vec3d(x, s * side, -side), new Vec3d(x, s * side, side), bar);
                        if (i == bays)
                            continue;
                        double next = (-0.5 + (double)(i + 1) / bays) * (l - bar);
                        Bar(new Vec3d(x, s * -side, s * side), new Vec3d(next, s * side, s * side), 0.6 * bar);
                        Bar(new Vec3d(x, s * side, s * -side), new Vec3d(next, s * side, s * side), 0.6 * bar);
                    }
                }
                Collars(0.35 * d, 0.12 * d);
                break;
            }
            case "hub":
                Add(SolidForm.Sphere, Vec3d.Zero, Vec3d.Fore, 0.86 * l, 0.86 * d, 0.86 * d);
                Collars(0.45 * d, 0.3 * d);
                break;
            case "cluster":
                Add(SolidForm.Cylinder, new Vec3d(-0.2 * l, 0, 0), Vec3d.Fore, 0.4 * l, d, d);
                foreach (var arm in new[] { Port, -Port, Up, -Up })
                    Bar(new Vec3d(0, arm.Y * 0.8 * r, arm.Z * 0.8 * r), new Vec3d(0.45 * l, arm.Y * 0.15 * d, arm.Z * 0.15 * d), 0.06 * d);
                Collars(0.22 * d, 0.3 * l);
                break;
            case "wheel":
            {
                double tube = Math.Min(l, 0.2 * d);
                Add(SolidForm.Torus, Vec3d.Zero, Vec3d.Fore, tube, d, d);
                Add(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, l, 0.2 * d, 0.2 * d);
                foreach (var p in points.Where(p => Math.Abs(p.Normal.X) < 0.5))
                    Bar(p.Normal * (0.08 * d), p.Normal * (r - tube / 2), 0.35 * tube, SolidForm.Cylinder);
                Collars(0.6 * tube, 0.1 * tube);
                break;
            }
            default:
                Add(SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, l, d, d);
                break;
        }
        return solids;

        void Collars(double width, double depth)
        {
            foreach (var p in points)
                Add(SolidForm.Cylinder, p.Position - p.Normal * (depth / 2), p.Normal, depth, width, width);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Ships.Hulls;

/// <summary>
/// A solar array unfolded (<see cref="SolarArrayAtb"/>), as it stands on a ship built on hull mounts: a hub lying along the ship, and
/// its panels standing out round it, at their true size. The auto layout has no room for it in its plan and lays the array out as
/// the one wing of its template's shape.
/// <para>Its own frame: the hub's axis is +X. Two panels or more stand about the hub, which is the part's middle; a single one stands
/// to port, and the middle of the part is half-way across the two.</para>
/// </summary>
public sealed class SolarArrayModel
{
    public const string HubZone = "hub", PanelZone = "panel-";

    /// <summary>The panels' share of the array's volume; the hub has the rest.</summary>
    const double PanelShare = 0.9;

    public SolarArrayAtb Array { get; }

    readonly double _volumeM3;

    SolarArrayModel(SolarArrayAtb array, double volumeM3)
    {
        Array = array;
        _volumeM3 = volumeM3 > 0 && double.IsFinite(volumeM3) ? volumeM3 : 1e-3;
    }

    /// <summary>The unfolded array of a design, or null when it is no solar array (or one from before arrays had panels).</summary>
    public static SolarArrayModel? Of(ComponentDesign design)
        => design.TryGetAttribute<SolarArrayAtb>(out var array) ? new SolarArrayModel(array, design.VolumePerUnit) : null;

    public static SolarArrayModel Of(SolarArrayAtb array, double volumeM3) => new(array, volumeM3);

    /// <summary>The hub is a little longer than the panels are wide, so they clear what stands fore and aft of it.</summary>
    public double HubLengthM => 1.1 * Array.PanelWidthM;

    public double HubDiameterM => Math.Max(0.3, 0.35 * Array.PanelWidthM);

    /// <summary>From the hub's axis to a panel's tip.</summary>
    public double ReachM => HubDiameterM / 2 + Array.PanelLengthM;

    double PanelThicknessM => Math.Max(1e-3, PanelShare * _volumeM3 / (Array.Panels * Array.PanelLengthM * Array.PanelWidthM));

    /// <summary>Which way each panel stands out, degrees from port up over the top: one to port, two level, three with one straight up, four in a cross.</summary>
    public IReadOnlyList<double> AnglesDeg
        => Enumerable.Range(0, Array.Panels).Select(i => (Array.Panels == 3 ? 90 : 0) + i * 360.0 / Array.Panels).ToList();

    /// <summary>The hub's middle, in the part's own frame.</summary>
    public Vec3d HubM => Array.Panels == 1 ? new Vec3d(0, -(ReachM - HubDiameterM / 2) / 2, 0) : Vec3d.Zero;

    /// <summary>The box round it, metres.</summary>
    public Vec3d SizeM => Array.Panels switch
    {
        1 => new Vec3d(HubLengthM, ReachM + HubDiameterM / 2, HubDiameterM),
        2 => new Vec3d(HubLengthM, 2 * ReachM, HubDiameterM),
        _ => new Vec3d(HubLengthM, 2 * ReachM, 2 * ReachM),
    };

    /// <summary>The hub's two ends, and with a single panel its back too, to hold the array out from a ship's side.</summary>
    public IReadOnlyList<MountPoint> Points()
    {
        var hub = HubM;
        var ends = new List<MountPoint>
        {
            MountPoint.Of(MountPoints.Aft, hub - Vec3d.Fore * (HubLengthM / 2), -Vec3d.Fore),
            MountPoint.Of(MountPoints.Fore, hub + Vec3d.Fore * (HubLengthM / 2), Vec3d.Fore),
        };
        if (Array.Panels == 1)
            ends.Insert(0, MountPoint.Of(MountPoints.Root, hub - new Vec3d(0, HubDiameterM / 2, 0), new Vec3d(0, -1, 0)));
        return ends;
    }

    HullPose Panel(double deg) => HullPose.Identity with { Position = HubM, Up = HullPose.Rotate(new Vec3d(0, 0, 1), Vec3d.Fore, deg) };

    /// <summary>The boxes that hold it, each in the part's own frame: the hub, then the panels. The space between the panels is free.</summary>
    public List<(HullPose Pose, Vec3d SizeM)> Boxes()
    {
        var boxes = new List<(HullPose, Vec3d)> { (HullPose.Identity with { Position = HubM }, new Vec3d(HubLengthM, HubDiameterM, HubDiameterM)) };
        foreach (double deg in AnglesDeg)
        {
            var pose = Panel(deg);
            boxes.Add((pose with { Position = pose.Place(new Vec3d(0, HubDiameterM / 2 + Array.PanelLengthM / 2, 0)) }, new Vec3d(Array.PanelWidthM, Array.PanelLengthM, PanelThicknessM)));
        }
        return boxes;
    }

    /// <summary>Its solids for a damage scene, one for each zone of <see cref="Shape"/>, holding its design volume.</summary>
    public List<ZoneSolid3D> Solids()
    {
        var solids = new List<ZoneSolid3D>
        {
            new(SolidForm.Cylinder, HubM, Vec3d.Fore, HubLengthM, HubDiameterM, HubDiameterM, (1 - PanelShare) * _volumeM3),
        };
        foreach (double deg in AnglesDeg)
            solids.Add(Panel(deg).Apply(new ZoneSolid3D(SolidForm.Column, new Vec3d(0, HubDiameterM / 2 + Array.PanelLengthM / 2, 0), Vec3d.Fore,
                Array.PanelWidthM, Array.PanelLengthM, PanelThicknessM, PanelShare * _volumeM3 / Array.Panels)));
        return solids;
    }

    /// <summary>Its solids as the views draw them: the hub with a collar at each end, and each panel a boom with a row of cell sheets on both sides.</summary>
    public List<ZoneSolid3D> ViewSolids()
    {
        double length = Array.PanelLengthM, width = Array.PanelWidthM, hub = HubDiameterM;
        double boom = 0.06 * width, gap = 0.03 * width, sheetWidth = (width - boom) / 2 - gap, root = 0.12 * width, thick = Math.Max(PanelThicknessM, 0.012 * width);
        int rows = (int)Math.Clamp(Math.Round((length - root) / width), 1, 8);
        double row = (length - root) / rows;
        var solids = new List<ZoneSolid3D>();
        void Add(HullPose at, SolidForm form, Vec3d centre, Vec3d axis, double l, double w, double h)
            => solids.Add(at.Apply(new ZoneSolid3D(form, centre, axis, l, w, h, Math.Max(1e-6, l * w * h))));
        var middle = HullPose.Identity with { Position = HubM };
        Add(middle, SolidForm.Cylinder, Vec3d.Zero, Vec3d.Fore, HubLengthM, 0.8 * hub, 0.8 * hub);
        foreach (int end in new[] { 1, -1 })
            Add(middle, SolidForm.Cylinder, Vec3d.Fore * (end * 0.46 * HubLengthM), Vec3d.Fore, 0.08 * HubLengthM, hub, hub);
        foreach (double deg in AnglesDeg)
        {
            var pose = Panel(deg);
            Add(pose, SolidForm.Column, new Vec3d(0, hub / 2 + length / 2 - 0.05 * hub, 0), Vec3d.Fore, boom, length + 0.1 * hub, 2 * thick);
            for (int i = 0; i < rows; i++)
                foreach (int side in new[] { 1, -1 })
                    Add(pose, SolidForm.Column, new Vec3d(side * (boom / 2 + gap + sheetWidth / 2), hub / 2 + root + (i + 0.5) * row, 0), Vec3d.Fore, sheetWidth, Math.Max(0.7 * row, row - gap), thick);
        }
        return solids;
    }

    /// <summary>
    /// It as a component shape: the plan of it from above, the hub first and then a zone for each panel. The materials are those of
    /// <paramref name="wing"/>, its template's own shape: the zone "panels" for the panels, any other for the hub.
    /// </summary>
    public ComponentShapeSpec Shape(ComponentShapeSpec? wing)
    {
        var size = SizeM;
        var hub = new Dictionary<string, double>();
        var panel = new Dictionary<string, double>();
        foreach (var zone in wing?.Zones ?? new List<ShapeZone>())
            foreach (var (resource, share) in zone.Resources)
            {
                bool panels = zone.Id == "panels";
                var to = panels ? panel : hub;
                to[resource] = to.GetValueOrDefault(resource) + (panels ? share / Array.Panels : share);
            }
        var spec = new ComponentShapeSpec
        {
            Envelope = new ShapeEnvelope { Aspect = size.X / size.Y, Height = size.Z / size.Y },
            Placement = wing?.Placement ?? new ShapePlacement(),
            Form = ZoneForm.Column,
            Hardpoints = wing?.Hardpoints ?? new List<ShapeHardpoint>(),
        };
        spec.Zones.Add(new ShapeZone { Id = HubZone, Side = Array.Panels == 1 ? ShapeSide.Starboard : ShapeSide.Center, H = HubDiameterM / size.Y, Form = ZoneForm.Cylinder, Resources = hub });
        double x = (1 - Array.PanelWidthM / HubLengthM) / 2;
        for (int i = 0; i < Array.Panels; i++)
        {
            double across = Math.Cos(AnglesDeg[i] * Math.PI / 180);
            bool upright = Math.Abs(across) < 1e-6;
            spec.Zones.Add(new ShapeZone
            {
                Id = PanelZone + (i + 1),
                Side = upright ? ShapeSide.Center : across > 0 ? ShapeSide.Port : ShapeSide.Starboard,
                X = x, W = 1 - 2 * x,
                H = Math.Min(1, (upright ? PanelThicknessM : Array.PanelLengthM * Math.Abs(across)) / size.Y),
                Bond = ZoneBond.Loose, Stretch = ZoneStretch.Width, Resources = new Dictionary<string, double>(panel),
            });
        }
        return spec;
    }
}

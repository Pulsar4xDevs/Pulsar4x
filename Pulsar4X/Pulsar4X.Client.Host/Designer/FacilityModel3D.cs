using System;
using System.Collections.Generic;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A colony facility in 3D for the Component Designer's detail preview, view only: the design as one installation alone on a
    /// colony site (a one-cell <see cref="ColonyLayout"/>), stood up by <see cref="ColonySite3DBuilder"/> exactly as the colony's 3D
    /// layout view builds it (each zone's Rise a box, pits and buried pieces below the ground), on its patch of ground
    /// (<see cref="ColonySite3DView.From"/>). A facility that yields no pieces (no zones, or no mass yet) is one plain box of its
    /// footprint and height.
    /// </summary>
    public static class FacilityModel3D
    {
        public static ReplayModel3D Build(ComponentDesign design, ComponentShapeSpec spec, ComponentFootprint footprint, ModDataStore data)
        {
            var facility = new FacilityFootprint(footprint.LengthM, footprint.WidthM, footprint.DepthM);
            var site = ColonySite3DBuilder.Facility(design, spec, facility, data);
            var model = ColonySite3DView.From(site);
            if (model.Modules.Count > 0)
                return model;

            var box = new ReplayModule3D(design.UniqueID, design.Name, FacilityFootprints.KindOf(design, spec),
                new Vec3d(-facility.LengthM / 2, -facility.WidthM / 2, 0), new Vec3d(facility.LengthM / 2, facility.WidthM / 2, facility.HeightM), 100);
            return model with { Modules = new List<ReplayModule3D> { box }, HeightM = Math.Max(facility.HeightM, 1) };
        }
    }
}

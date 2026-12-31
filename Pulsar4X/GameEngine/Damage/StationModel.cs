using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Energy;
using Pulsar4X.Industry;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// A station design (<see cref="ShipDesign.Station"/>) as the map's and the designer's 3D model, built from its parts and not from
    /// its layout: a hub along the ship's length with its holds clustered round the aft half, the crew quarters as a ring round the
    /// middle, truss arms with the solar arrays (radiators, with none) to port and starboard and the orbital workshops above and below,
    /// an open cradle ahead for each drydock, and the reactor on a boom astern. A part's size follows its volume, a cradle's its slip.
    /// </summary>
    public static class StationModel
    {
        /// <summary>A hull this heavy per m³ of cradle, kg/m³: hulls are mostly tanks and holds, and the cradle stands clear of them.</summary>
        const double CradleDensity = 40;

        public static ShipMapModel Build(ShipDesign design)
        {
            var parts = design.Components.Where(c => c.count > 0).ToList();
            double VolumeOf(Func<Components.ComponentDesign, bool> what) => parts.Where(c => what(c.design)).Sum(c => c.design.VolumePerUnit * c.count);
            static bool IsHold(Components.ComponentDesign d) => d.TryGetAttribute<CargoStorageAtb>(out var store) && store.StoreTypeID != ShipDesignLayout.FuelStoreTypeId;
            static bool IsTank(Components.ComponentDesign d) => d.TryGetAttribute<CargoStorageAtb>(out var store) && store.StoreTypeID == ShipDesignLayout.FuelStoreTypeId;
            static bool IsYard(Components.ComponentDesign d) => Stations.SlipKg(d) > 0;

            var solids = new List<(ZoneSolid3D Solid, ExternalPartKind Kind)>();
            var near = new List<ShipMapModels.Part>();
            void Add(SolidForm form, ExternalPartKind kind, Vec3d centre, Vec3d axis, double length, double width, double height, bool domed = false, string? zone = null)
            {
                var solid = new ZoneSolid3D(form, centre, axis, length, width, height, length * width * height) { Domed = domed };
                solids.Add((solid, kind));
                // Close up each piece is drawn as the ship part it stands for.
                zone ??= kind switch
                {
                    ExternalPartKind.Truss or ExternalPartKind.Weapon => ShipPartFigures.Frame,
                    ExternalPartKind.Solar => ShipPartFigures.SolarCells,
                    _ => ShipPartFigures.Body,
                };
                near.Add(new ShipMapModels.Part(new[] { new ReplaySolid3D(solid with { ZoneId = zone }, 0, 1, null, false) }, CategoryOf(kind), kind));
            }
            void Box(ExternalPartKind kind, double x, double y, double z, double lx, double ly, double lz)
                => Add(SolidForm.Cuboid, kind, new Vec3d(x, y, z), Vec3d.Fore, lx, ly, lz);

            var port = new Vec3d(0, 1, 0);
            var up = new Vec3d(0, 0, 1);

            // The hub: whatever has no place of its own.
            double holds = VolumeOf(IsHold), tanks = VolumeOf(IsTank), quarters = VolumeOf(d => ShipCrew.BerthsPer(d) > 0);
            double reactors = VolumeOf(d => d.HasAttribute<EnergyGenerationAtb>());
            double workshops = VolumeOf(Stations.IsStationFacility);
            double panels = ShipDesign.GetSolarCollectionArea(design.Components);
            double rest = Math.Max(0, parts.Sum(c => c.design.VolumePerUnit * c.count) - holds - tanks - quarters - reactors - workshops);
            double hubR = Math.Max(3, Math.Cbrt(rest / (6 * Math.PI)));
            double drumR = Math.Max(2, Math.Cbrt(holds / (16 * Math.PI)));
            double hubL = Math.Max(8 * hubR, holds > 0 ? 4 * drumR + 6 * hubR : 0);
            Add(SolidForm.Cylinder, ExternalPartKind.Habitat, Vec3d.Zero, Vec3d.Fore, hubL, 2 * hubR, 2 * hubR, zone: "pressure-hull");
            foreach (double x in new[] { -hubL / 2, 0.02 * hubL, hubL / 2 })
                Add(SolidForm.Cylinder, ExternalPartKind.Truss, new Vec3d(x, 0, 0), Vec3d.Fore, 0.5 * hubR, 2.3 * hubR, 2.3 * hubR);

            // Four drums of cargo round the aft half, between the arms.
            if (holds > 0)
                foreach (var (y, z) in new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) })
                {
                    double off = (hubR + drumR) * Math.Sqrt(0.5) + 0.3;
                    Add(SolidForm.Cylinder, ExternalPartKind.Cargo, new Vec3d(-hubL / 2 + 2 * drumR + 0.5 * hubR, y * off, z * off), Vec3d.Fore, 4 * drumR, 2 * drumR, 2 * drumR, domed: true, zone: "bay");
                }

            // The habitation ring: a tube an eighth of its radius, or a bare hoop with no quarters.
            double ringR = Math.Max(3.4 * hubR, Math.Cbrt(3.24 * quarters));
            double tubeR = quarters > 0 ? Math.Max(1.2, Math.Sqrt(quarters / (2 * Math.PI * Math.PI * ringR))) : 0.5;
            double ringX = 0.22 * hubL;
            var ringKind = quarters > 0 ? ExternalPartKind.Habitat : ExternalPartKind.Truss;
            Add(SolidForm.Torus, ringKind, new Vec3d(ringX, 0, 0), Vec3d.Fore, 2 * tubeR, 2 * (ringR + tubeR), 2 * (ringR + tubeR));
            foreach (var axis in new[] { new Vec3d(0, Math.Sqrt(0.5), Math.Sqrt(0.5)), new Vec3d(0, -Math.Sqrt(0.5), Math.Sqrt(0.5)) })
                foreach (int side in new[] { 1, -1 })
                    Add(SolidForm.Cylinder, ringKind, new Vec3d(ringX, axis.Y * side * (hubR + ringR) / 2, axis.Z * side * (hubR + ringR) / 2), axis, ringR - hubR, 0.7 * tubeR, 0.7 * tubeR);

            // The arms leave the hub just aft of the ring, clear of the drums, with a pair of panels on each side out past the ring.
            double armX = ringX - tubeR - 1.5 * hubR, bar = Math.Max(0.15, 0.06 * hubR), armW = 0.8 * hubR;
            double wing = Math.Max(panels, 40 * hubR * hubR) / 4, wingL = Math.Sqrt(2.5 * wing), wingW = wing / wingL;
            double root = ringR + 2 * tubeR, reach = root + wingL;
            var wingKind = panels > 0 ? ExternalPartKind.Solar : ExternalPartKind.Radiator;
            foreach (int side in new[] { 1, -1 })
            {
                Arm(port, side, reach);
                const int leaves = 6;
                foreach (int along in new[] { 1, -1 })
                    for (int i = 0; i < leaves; i++)
                        Box(wingKind, armX + along * (armW / 2 + 0.3 + wingW / 2), side * (root + (i + 0.5) * wingL / leaves), 0, wingW, 0.94 * wingL / leaves, 0.25);
            }

            // The zero-G workshops above and below in turn, at the ends of their own arms; a mast with none.
            int shops = parts.Where(c => Stations.IsZeroGFacility(c.design)).Sum(c => c.count);
            if (shops > 0)
            {
                double each = VolumeOf(Stations.IsZeroGFacility) / shops;
                double shopR = Math.Max(1.5, Math.Cbrt(each / (4 * Math.PI)));
                for (int i = 0; i < Math.Min(shops, 8); i++)
                {
                    int side = i % 2 == 0 ? 1 : -1;
                    double z = 1.8 * hubR + shopR + i / 2 * (2 * shopR + 1);
                    if (i + 2 >= Math.Min(shops, 8))
                        Arm(up, side, z);
                    Add(SolidForm.Cylinder, ExternalPartKind.Sensor, new Vec3d(armX, 0, side * z), Vec3d.Fore, 4 * shopR, 2 * shopR, 2 * shopR, domed: true, zone: "housing");
                }
            }
            else
                Add(SolidForm.Cylinder, ExternalPartKind.Antenna, new Vec3d(armX, 0, 2.2 * hubR), up, 2.4 * hubR, 0.3 * hubR, 0.3 * hubR);

            // An open cradle ahead for each drydock: four rails and a row of frames, open on top.
            var slips = parts.Where(c => IsYard(c.design)).SelectMany(c => Enumerable.Repeat(Stations.SlipKg(c.design), c.count)).OrderByDescending(kg => kg).Take(3).ToList();
            double dockY = 0;
            for (int i = 0; i < slips.Count; i++)
            {
                double w = Math.Max(5, Math.Cbrt(slips[i] / CradleDensity / 4)), l = 4 * w, rail = Math.Max(0.4, 0.07 * w);
                // The first straight ahead, the next two beside it.
                if (i > 0)
                    dockY = (i == 1 ? 1 : -1) * (Math.Max(5, Math.Cbrt(slips[0] / CradleDensity / 4)) / 2 + w / 2 + 2 * rail);
                double x0 = hubL / 2 + 0.6 * hubR;
                foreach (int y in new[] { 1, -1 })
                    foreach (int z in new[] { 1, -1 })
                        Box(ExternalPartKind.Weapon, x0 + l / 2, dockY + y * w / 2, z * w / 2, l, rail, rail);
                const int frames = 6;
                for (int f = 0; f < frames; f++)
                {
                    double x = x0 + l * f / (frames - 1.0);
                    Box(ExternalPartKind.Truss, x, dockY, -w / 2, rail, w, rail);
                    foreach (int y in new[] { 1, -1 })
                        Box(ExternalPartKind.Truss, x, dockY + y * w / 2, 0, rail, rail, w);
                }
                // What it hangs from: a plate against the hub.
                Box(ExternalPartKind.Weapon, x0 - 0.3 * hubR, dockY / 2, 0, 0.4 * hubR, Math.Abs(dockY) + w, 0.5 * w);
            }
            if (slips.Count == 0)
                Add(SolidForm.Cylinder, ExternalPartKind.Truss, new Vec3d(hubL / 2 + 0.7 * hubR, 0, 0), Vec3d.Fore, 1.4 * hubR, 1.1 * hubR, 1.1 * hubR);

            // Astern: the tanks on the axis, then the reactor out on its boom.
            double aft = -hubL / 2 - 0.3 * hubR;
            if (tanks > 0)
            {
                double tankR = Math.Max(1.5, Math.Cbrt(tanks / (4 * Math.PI)));
                Add(SolidForm.Cylinder, ExternalPartKind.Tank, new Vec3d(aft - 2 * tankR, 0, 0), Vec3d.Fore, 4 * tankR, 2 * tankR, 2 * tankR, domed: true, zone: "tank-shell");
                aft -= 4 * tankR;
            }
            if (reactors > 0)
            {
                double reactorR = Math.Max(1.5, Math.Cbrt(reactors / (3 * Math.PI))), boom = 3 * hubR;
                foreach (int y in new[] { 1, -1 })
                    foreach (int z in new[] { 1, -1 })
                        Box(ExternalPartKind.Truss, aft - boom / 2, y * armW / 2, z * armW / 2, boom, bar, bar);
                Add(SolidForm.Cylinder, ExternalPartKind.Reactor, new Vec3d(aft - boom - 1.5 * reactorR, 0, 0), Vec3d.Fore, 3 * reactorR, 2 * reactorR, 2 * reactorR, domed: true, zone: "shield");
            }

            var (r, g, b) = ShipMapModels.HullColourOf(design);
            return new ShipMapModel(ShipMapModels.FarMeshOf(solids), ShipMapModels.NearMeshOf(near), r, g, b)
            {
                Mid = ShipMapModels.NearMeshOf(near, false),
                ShuttleBays = CargoShuttles.BaysOf(design),
                // A visiting shuttle hovers beside the drums.
                DockingPoints = new[] { 1, -1 }.Select(side => new DockingPoint(-hubL / 4, side * (hubR + 2 * drumR + 4), 0, side, false)).ToArray(),
            };

            // A square truss out from the hub: four rails, and a frame at every other width.
            void Arm(Vec3d axis, int side, double to)
            {
                bool level = axis.Z == 0;
                Vec3d At(double along, double x, double across) => level ? new Vec3d(armX + x, side * along, across) : new Vec3d(armX + x, across, side * along);
                double from = 0.9 * hubR, middle = (from + to) / 2;
                foreach (int x in new[] { 1, -1 })
                    foreach (int across in new[] { 1, -1 })
                        Add(SolidForm.Cuboid, ExternalPartKind.Truss, At(middle, x * armW / 2, across * armW / 2), axis, to - from, bar, bar);
                int frames = Math.Clamp((int)((to - from) / (1.6 * armW)), 1, 16);
                for (int i = 1; i <= frames; i++)
                {
                    double along = from + (to - from) * i / frames;
                    foreach (int end in new[] { 1, -1 })
                    {
                        Add(SolidForm.Cuboid, ExternalPartKind.Truss, At(along, 0, end * armW / 2), Vec3d.Fore, armW, bar, bar);
                        Add(SolidForm.Cuboid, ExternalPartKind.Truss, At(along, end * armW / 2, 0), level ? up : port, armW, bar, bar);
                    }
                }
            }
        }

        /// <summary>The designers' category of a station's piece.</summary>
        static string CategoryOf(ExternalPartKind kind) => kind switch
        {
            ExternalPartKind.Habitat => "Bridge",
            ExternalPartKind.Cargo => "Cargo",
            ExternalPartKind.Tank => "FuelTank",
            ExternalPartKind.Reactor or ExternalPartKind.Solar => "Reactor",
            ExternalPartKind.Sensor or ExternalPartKind.Antenna => "Sensor",
            ExternalPartKind.Radiator => "Engine",
            _ => "Other",
        };
    }
}

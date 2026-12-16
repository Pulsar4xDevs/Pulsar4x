using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// A design's damage scene (<see cref="Pulsar4X.Damage.ShipSceneBuilder.BuildForDesign"/>) as the X-ray renderer's 3D model, for
    /// the view-only 3D views of the designers: the hull lofted through the scene's hull stations (<see cref="ShipScene.Hull"/>,
    /// an ellipse at each station, half-width by half-height), and each component as its zones' solids.
    /// </summary>
    public static class DesignModel3D
    {
        /// <summary>Sides of each hull station's ellipse, for the designers' views and the map's fine ship model.</summary>
        public const int Segments = 16;

        /// <summary>The zone id of a warp ring's beads in a ship's scene (ShipSceneBuilder.AddWarpRings).</summary>
        const string WarpRingZone = "warp-ring";

        /// <summary>A replay holding only the model: nothing is hit, every module at full health.</summary>
        public static DamageReplay ReplayOf(ReplayModel3D model) =>
            new(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>()) { Model = model };

        /// <summary>The design's model, each hull station an ellipse of <paramref name="segments"/> sides.</summary>
        public static ReplayModel3D From(ShipScene scene, int segments = Segments)
        {
            var vertices = new List<Vec3d>();
            var plates = new List<ReplayPlate3D>();
            double thicknessM = scene.Geometry3D?.Plates.FirstOrDefault()?.ThicknessM ?? 0;
            string armourKey = scene.Geometry3D?.Plates.FirstOrDefault()?.MaterialKey ?? "";
            if (scene.Hull is { Stations.Count: >= 2 } hull)
                Loft(hull, segments, thicknessM, armourKey, vertices, plates);

            var modules = Modules(scene.Geometry3D?.Modules ?? Array.Empty<ModuleVolume3D>(), scene.Modules ?? Array.Empty<SceneModule>());

            double length = scene.Hull?.LengthM ?? 0, beam = scene.Hull?.BeamM ?? 0, height = scene.Hull?.DiameterM ?? 0;
            return new ReplayModel3D(vertices, plates, modules, length, beam, height);
        }

        /// <summary>
        /// One part alone (<see cref="Pulsar4X.Damage.ShipSceneBuilder.BuildForComponent"/>) as a model with no hull: its zones'
        /// solids, named and coloured as <paramref name="module"/> says. For the Component Designer's 3D view.
        /// </summary>
        public static ReplayModel3D FromPart(IReadOnlyList<ModuleVolume3D> volumes, SceneModule module)
        {
            var modules = Modules(volumes, new[] { module });
            double Extent(Func<ModuleVolume3D, double> centre, Func<ModuleVolume3D, double> half)
                => volumes.Count > 0 ? volumes.Max(v => centre(v) + half(v)) - volumes.Min(v => centre(v) - half(v)) : 0;
            return new ReplayModel3D(new List<Vec3d>(), new List<ReplayPlate3D>(), modules,
                Extent(v => v.CenterM.X, v => v.HalfExtentsM.X), Extent(v => v.CenterM.Y, v => v.HalfExtentsM.Y), Extent(v => v.CenterM.Z, v => v.HalfExtentsM.Z));
        }

        /// <summary>Each slot's solids as one module of the model, named and coloured by its <see cref="SceneModule"/>.</summary>
        static List<ReplayModule3D> Modules(IReadOnlyList<ModuleVolume3D> volumes, IReadOnlyList<SceneModule> sceneModules)
        {
            var names = sceneModules.ToDictionary(m => m.SlotId, StringComparer.Ordinal);
            var modules = new List<ReplayModule3D>();
            foreach (var group in volumes.GroupBy(m => m.SlotId, StringComparer.Ordinal))
            {
                var min = new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue);
                var max = new Vec3d(double.MinValue, double.MinValue, double.MinValue);
                var solids = new List<ReplaySolid3D>();
                var ringBeads = new List<ModuleVolume3D>();
                foreach (var block in group)
                {
                    var c = block.CenterM;
                    var h = block.HalfExtentsM;
                    min = new Vec3d(Math.Min(min.X, c.X - h.X), Math.Min(min.Y, c.Y - h.Y), Math.Min(min.Z, c.Z - h.Z));
                    max = new Vec3d(Math.Max(max.X, c.X + h.X), Math.Max(max.Y, c.Y + h.Y), Math.Max(max.Z, c.Z + h.Z));
                    if (block.ZoneId == WarpRingZone)
                        ringBeads.Add(block);
                    else if (block.Solid != null)
                        solids.Add(new ReplaySolid3D(block.Solid, block.SpanFrom, block.SpanTo, block.MaterialKey,
                            block.Contents is BlockContents.Fuel or BlockContents.Cargo or BlockContents.Coolant or BlockContents.Empty));
                }
                // A warp drive's ring: the scene gives the engine a loop of beads (it has no torus); drawn as the torus they stand for.
                foreach (var ring in ringBeads.GroupBy(b => Math.Round(b.CenterM.X, 3)))
                {
                    var bead = ring.First();
                    double tube = bead.HalfExtentsM.X, radius = Math.Sqrt(bead.CenterM.Y * bead.CenterM.Y + bead.CenterM.Z * bead.CenterM.Z);
                    var torus = new ZoneSolid3D(SolidForm.Torus, new Vec3d(bead.CenterM.X, 0, 0), new Vec3d(1, 0, 0), 2 * tube,
                        2 * (radius + tube), 2 * (radius + tube), ring.Sum(b => b.Solid?.VolumeM3 ?? 0));
                    solids.Add(new ReplaySolid3D(torus, 0, 1, bead.MaterialKey, false));
                }
                names.TryGetValue(group.Key, out var module);
                modules.Add(new ReplayModule3D(group.Key, module?.Name ?? group.Key, CategoryOf(module?.Role ?? ModuleRole.Other), min, max, 1)
                {
                    Solids = solids.Count > 0 ? solids : null,
                });
            }
            return modules;
        }

        /// <summary>The X-ray renderer's category word for a module role (its colours).</summary>
        public static string CategoryOf(ModuleRole role) => role switch
        {
            ModuleRole.Reactor or ModuleRole.Battery or ModuleRole.Solar => "Reactor",
            ModuleRole.Engine or ModuleRole.WarpDrive or ModuleRole.JumpDrive => "Engine",
            ModuleRole.FuelTank => "FuelTank",
            ModuleRole.Magazine => "Magazine",
            ModuleRole.Bridge or ModuleRole.Crew => "Bridge",
            ModuleRole.Sensor or ModuleRole.FireControl => "Sensor",
            ModuleRole.Weapon or ModuleRole.Launcher or ModuleRole.PointDefence => "Weapon",
            ModuleRole.Cargo => "Cargo",
            ModuleRole.Structure => "Structure",
            _ => "Other",
        };

        /// <summary>An ellipse at each station, joined to the next by quads (two triangles), and a fan at each end.</summary>
        static void Loft(HullBody3D hull, int segments, double thicknessM, string armourKey, List<Vec3d> vertices, List<ReplayPlate3D> plates)
        {
            var stations = hull.Stations;
            double minX = stations[0].XM, lengthM = Math.Max(stations[^1].XM - minX, 1e-9);
            double mm = thicknessM * 1000;
            int Ring(HullStation s)
            {
                int first = vertices.Count;
                for (int k = 0; k < segments; k++)
                {
                    double a = 2 * Math.PI * k / segments;
                    vertices.Add(new Vec3d(s.XM, s.HalfWidthM * Math.Cos(a), s.HalfHeightM * Math.Sin(a)));
                }
                return first;
            }
            void Tri(int a, int b, int c, string zone)
            {
                var pa = vertices[a];
                var pb = vertices[b];
                var pc = vertices[c];
                var u = new Vec3d(pb.X - pa.X, pb.Y - pa.Y, pb.Z - pa.Z);
                var v = new Vec3d(pc.X - pa.X, pc.Y - pa.Y, pc.Z - pa.Z);
                var n = new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
                double len = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
                if (len < 1e-12)
                    return;
                plates.Add(new ReplayPlate3D(a, b, c, new Vec3d(n.X / len, n.Y / len, n.Z / len), "hull", zone, false, 0, armourKey, mm, mm, null, 0));
            }
            string ZoneAt(double x, double z)
            {
                double frac = (x - minX) / lengthM;
                if (frac < 0.08)
                    return "Stern";
                if (frac > 0.8)
                    return "Bow";
                return z > 0.7 ? "Dorsal" : z < -0.7 ? "Ventral" : "Broadside";
            }

            int previous = Ring(stations[0]);
            for (int i = 1; i < stations.Count; i++)
            {
                int ring = Ring(stations[i]);
                double x = (stations[i - 1].XM + stations[i].XM) / 2;
                for (int k = 0; k < segments; k++)
                {
                    int k1 = (k + 1) % segments;
                    string zone = ZoneAt(x, Math.Sin(2 * Math.PI * (k + 0.5) / segments));
                    // Counter-clockwise seen from outside: the normal points out.
                    Tri(previous + k, ring + k1, ring + k, zone);
                    Tri(previous + k, previous + k1, ring + k1, zone);
                }
                previous = ring;
            }
            // End caps, where a station is not a point.
            var aft = stations[0];
            if (aft.HalfWidthM > 1e-6 && aft.HalfHeightM > 1e-6)
            {
                int centre = vertices.Count;
                vertices.Add(new Vec3d(aft.XM, 0, 0));
                for (int k = 0; k < segments; k++)
                    Tri(centre, (k + 1) % segments, k, "Stern");
            }
            var fore = stations[^1];
            if (fore.HalfWidthM > 1e-6 && fore.HalfHeightM > 1e-6)
            {
                int first = previous;
                int centre = vertices.Count;
                vertices.Add(new Vec3d(fore.XM, 0, 0));
                for (int k = 0; k < segments; k++)
                    Tri(centre, first + k, first + (k + 1) % segments, "Bow");
            }
        }
    }
}

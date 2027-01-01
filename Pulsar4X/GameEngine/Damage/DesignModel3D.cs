using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// A design's damage scene (<see cref="Pulsar4X.Damage.ShipSceneBuilder.BuildForDesign"/>) as the X-ray renderer's 3D model, for
    /// the view-only 3D views of the designers: the hull lofted through the scene's hull stations (<see cref="ShipScene.Hull"/>,
    /// an ellipse at each station, half-width by half-height), and each component as its zones' solids. A ship with no armour has no
    /// hull there: its parts stand bare on a truss (<see cref="SpineTruss"/>).
    /// </summary>
    public static class DesignModel3D
    {
        /// <summary>Sides of each hull station's ellipse, for the designers' views and the map's fine ship model.</summary>
        public const int Segments = 16;

        /// <summary>The zone id of a warp ring's beads in a ship's scene (ShipSceneBuilder.AddWarpRings).</summary>
        const string WarpRingZone = "warp-ring";

        /// <summary>The zone id of its spokes.</summary>
        const string WarpSpokeZone = "warp-spoke";

        /// <summary>A replay holding only the model: nothing is hit, every module at full health.</summary>
        public static DamageReplay ReplayOf(ReplayModel3D model) =>
            new(Array.Empty<ReplayMoment>(), Array.Empty<ReplayKeyframe>(), Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>()) { Model = model };

        /// <summary>The design's model, each hull station its section (<see cref="HullSection"/>) drawn with <paramref name="segments"/> sides.</summary>
        public static ReplayModel3D From(ShipScene scene, int segments = Segments)
        {
            var vertices = new List<Vec3d>();
            var plates = new List<ReplayPlate3D>();
            // The sides' armour, and the top and bottom's where the scene says it apart (a ship's).
            double sideMm = (scene.Geometry3D?.Plates.FirstOrDefault()?.ThicknessM ?? 0) * 1000;
            double topBottomMm = scene.Geometry3D?.Plates.FirstOrDefault(p => p.Zone == HullZone.Dorsal)?.ThicknessM * 1000 ?? sideMm;
            string armourKey = scene.Geometry3D?.Plates.FirstOrDefault()?.MaterialKey ?? "";
            // With no armour there is no hull to draw, nor to mount a part on: the parts stand bare on the ship's truss (ADA-410).
            // A ground vehicle always has its faces.
            bool unarmoured = scene.Hull?.Faces == null && scene.Geometry3D is { Plates.Count: 0 };
            var drawn = unarmoured ? null : scene.Hull;
            if (scene.Hull?.Faces is { } faces)
            {
                // A ground vehicle: its own flat faces.
                foreach (var face in faces)
                {
                    int first = vertices.Count;
                    vertices.AddRange(face.CornersM);
                    var u = face.CornersM[1] - face.CornersM[0];
                    var v = face.CornersM[2] - face.CornersM[0];
                    var n = new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
                    n *= 1 / Math.Sqrt(n.Dot(n));
                    for (int i = 2; i < face.CornersM.Count; i++)
                        plates.Add(new ReplayPlate3D(first, first + i - 1, first + i, n, face.Name, face.Zone.ToString(), false, 0, armourKey, sideMm, sideMm, null, 0));
                }
            }
            else if (drawn is { Stations.Count: >= 2 } hull)
                Loft(hull, segments, sideMm, topBottomMm, armourKey, vertices, plates);

            var modules = Modules(scene.Geometry3D?.Modules ?? Array.Empty<ModuleVolume3D>(), scene.Modules ?? Array.Empty<SceneModule>(), drawn);
            if (scene.Hull is { Stations.Count: >= 2 } body && scene.Modules != null)
            {
                var mounts = scene.Modules.ToDictionary(m => m.SlotId, m => m.Mount, StringComparer.Ordinal);
                for (int i = 0; i < modules.Count; i++)
                {
                    // Bare, the spine truss is the bracing between them.
                    if (!unarmoured && ShipSupports.IsSupportSlot(modules[i].SlotId) && modules[i].Solids is { } struts)
                    {
                        modules[i] = modules[i] with { Solids = struts.Concat(Truss(struts)).ToList() };
                        continue;
                    }
                    if (unarmoured || mounts.GetValueOrDefault(modules[i].SlotId) is not (ModuleMount.Surface or ModuleMount.Straddle))
                        continue;
                    var plate = MountPlate(body, modules[i].Min, modules[i].Max, armourKey);
                    if (plate == null)
                        continue;
                    var m = modules[i];
                    var s = plate.Solid;
                    modules[i] = m with
                    {
                        Min = new Vec3d(m.Min.X, Math.Min(m.Min.Y, s.CenterM.Y - s.WidthM / 2), m.Min.Z),
                        Max = new Vec3d(m.Max.X, Math.Max(m.Max.Y, s.CenterM.Y + s.WidthM / 2), m.Max.Z),
                        Solids = (m.Solids ?? Array.Empty<ReplaySolid3D>()).Append(plate).ToList(),
                    };
                }
                // A ship built from hull sections has those for its frame.
                bool mounted = scene.Modules.Any(m => m.Role == ModuleRole.Structure && !ShipSupports.IsSupportSlot(m.SlotId));
                if (unarmoured && !mounted && SpineTruss.Of(modules, slot => mounts.GetValueOrDefault(slot) == ModuleMount.Internal,
                        modules.Find(m => ShipSupports.IsSupportSlot(m.SlotId))?.Solids?[0].MaterialKey) is { } truss)
                    modules.Add(truss);
            }

            double length = scene.Hull?.LengthM ?? 0, beam = scene.Hull?.BeamM ?? 0, height = scene.Hull?.DiameterM ?? 0;
            return new ReplayModel3D(vertices, plates, modules, length, beam, height);
        }

        /// <summary>
        /// One part alone (<see cref="Pulsar4X.Damage.ShipSceneBuilder.BuildForComponent"/>) as a model with no hull: its zones'
        /// solids, named and coloured as <paramref name="module"/> says. For the Component Designer's 3D view.
        /// </summary>
        public static ReplayModel3D FromPart(IReadOnlyList<ModuleVolume3D> volumes, SceneModule module)
            => FromParts(volumes, new[] { module });

        /// <summary>As <see cref="FromPart"/>, its solids in several groups (one module each, by slot): a shuttlebay's bay, shuttles and doors.</summary>
        public static ReplayModel3D FromParts(IReadOnlyList<ModuleVolume3D> volumes, IReadOnlyList<SceneModule> sceneModules)
        {
            var modules = Modules(volumes, sceneModules);
            double Extent(Func<ModuleVolume3D, double> centre, Func<ModuleVolume3D, double> half)
                => volumes.Count > 0 ? volumes.Max(v => centre(v) + half(v)) - volumes.Min(v => centre(v) - half(v)) : 0;
            return new ReplayModel3D(new List<Vec3d>(), new List<ReplayPlate3D>(), modules,
                Extent(v => v.CenterM.X, v => v.HalfExtentsM.X), Extent(v => v.CenterM.Y, v => v.HalfExtentsM.Y), Extent(v => v.CenterM.Z, v => v.HalfExtentsM.Z));
        }

        /// <summary>Each slot's solids as one module of the model, named and coloured by its <see cref="SceneModule"/>.</summary>
        static List<ReplayModule3D> Modules(IReadOnlyList<ModuleVolume3D> volumes, IReadOnlyList<SceneModule> sceneModules, HullBody3D? hull = null)
        {
            var names = sceneModules.ToDictionary(m => m.SlotId, StringComparer.Ordinal);
            var modules = new List<ReplayModule3D>();
            foreach (var group in volumes.GroupBy(m => m.SlotId, StringComparer.Ordinal))
            {
                var min = new Vec3d(double.MaxValue, double.MaxValue, double.MaxValue);
                var max = new Vec3d(double.MinValue, double.MinValue, double.MinValue);
                var solids = new List<ReplaySolid3D>();
                var ringBeads = new List<ModuleVolume3D>();
                var ringSpokes = new List<ModuleVolume3D>();
                foreach (var block in group)
                {
                    var c = block.CenterM;
                    var h = block.HalfExtentsM;
                    min = new Vec3d(Math.Min(min.X, c.X - h.X), Math.Min(min.Y, c.Y - h.Y), Math.Min(min.Z, c.Z - h.Z));
                    max = new Vec3d(Math.Max(max.X, c.X + h.X), Math.Max(max.Y, c.Y + h.Y), Math.Max(max.Z, c.Z + h.Z));
                    if (block.ZoneId == WarpRingZone)
                        ringBeads.Add(block);
                    else if (block.ZoneId == WarpSpokeZone)
                        ringSpokes.Add(block);
                    else if (block.Solid != null)
                        solids.Add(new ReplaySolid3D(block.Solid, block.SpanFrom, block.SpanTo, block.MaterialKey,
                            block.Contents is BlockContents.Fuel or BlockContents.Cargo or BlockContents.Coolant or BlockContents.Empty));
                }
                // A warp drive's ring: the scene gives the engine a loop of beads (it has no torus) and thin spokes; drawn as the
                // heavy ring and pylons they stand for.
                foreach (var ring in ringBeads.GroupBy(b => Math.Round(b.CenterM.X, 3)))
                    solids.AddRange(WarpRingModel.Solids(ring.ToList(), ringSpokes.Where(sp => Math.Abs(sp.CenterM.X - ring.First().CenterM.X) < 1e-3), hull));
                names.TryGetValue(group.Key, out var module);
                modules.Add(new ReplayModule3D(group.Key, module?.Name ?? group.Key, CategoryOf(module?.Role ?? ModuleRole.Other), min, max, 1)
                {
                    Solids = solids.Count > 0 ? solids : null,
                });
            }
            return modules;
        }

        /// <summary>How far a mount plate reaches in under the hull's skin, metres, so no seam shows.</summary>
        const double PlateSinkM = 0.05;

        /// <summary>
        /// The attachment plate under a part mounted on the hull (designer overhaul Q7), for the view only: a slab the size of the
        /// part's inner face (its box from <paramref name="min"/> to <paramref name="max"/>, seen from the way it faces), reaching
        /// from that face in to the hull's skin. On the side of the hull it reaches to where the skin falls furthest away under the
        /// part (the hull is round, the part's back flat); off the nose or the stern it reaches back along the ship until the hull
        /// is as broad as the part's face (a pointed nose meets the part in a point), at most a quarter of the hull's length. Null
        /// where the part's back already lies in the skin, or the part sits across the centre line inside the hull's ends. The
        /// damage model has no plate: it adds no mass and stops nothing.
        /// </summary>
        internal static ReplaySolid3D? MountPlate(HullBody3D hull, Vec3d min, Vec3d max, string armourKey)
        {
            var st = hull.Stations;
            double length = max.X - min.X, width = max.Y - min.Y, height = max.Z - min.Z;
            ReplaySolid3D Slab(Vec3d centre, double l, double w)
                => new(new ZoneSolid3D(SolidForm.Cuboid, centre, new Vec3d(1, 0, 0), l, w, height, l * w * height) { ZoneId = ShipPartFigures.MountPlate }, 0, 1, armourKey, false);

            int end = min.X >= st[^1].XM - 1e-6 ? 1 : max.X <= st[0].XM + 1e-6 ? -1 : 0;
            if (end != 0)
            {
                // Back along the ship from the part's inner face until the hull holds the face's four corners.
                double face = end > 0 ? min.X : max.X;
                double reach = Math.Max(1, hull.LengthM / 4), step = 0.05;
                double depth = 0;
                bool Holds(double x) => new[] { min.Y, max.Y }.All(y => new[] { min.Z, max.Z }.All(z => HullPokeThrough.Outside(hull, new Vec3d(x, y, z)) == 0));
                while (depth < reach && !Holds(face - end * depth))
                    depth += step;
                if (depth <= step)
                    return null;
                depth += PlateSinkM;
                return Slab(new Vec3d(face - end * depth / 2, (min.Y + max.Y) / 2, (min.Z + max.Z) / 2), depth, width);
            }

            double cy = (min.Y + max.Y) / 2;
            if (min.Y < 0 && max.Y > 0)
                return null;
            int side = Math.Sign(cy);
            double inner = side > 0 ? min.Y : -max.Y;
            double skin = double.MaxValue;
            foreach (double x in new[] { Math.Max(min.X, st[0].XM), (min.X + max.X) / 2, Math.Min(max.X, st[^1].XM) })
                foreach (double z in new[] { min.Z, max.Z })
                {
                    if (hull.Mould is { Count: > 0 })
                    {
                        // A moulded hull (lateral moulding): its section there as drawn, on the part's side.
                        skin = Math.Min(skin, HullSection.SideReach(HullSection.Ring(hull, x), z, side));
                        continue;
                    }
                    var (hw, hh) = ShipSceneBuilder.HullHalvesAt(hull, x);
                    double f = hh > 1e-9 ? z / hh : 1;
                    double across = hull.Section == HullSectionShape.Oval ? Math.Sqrt(1 - f * f) * Math.Cos(Math.PI / Segments) : HullSection.Across(hull, f, 1);
                    skin = Math.Min(skin, f >= 1 || f <= -1 ? 0 : hw * Math.Max(0, across));
                }
            double from = skin - PlateSinkM;
            if (inner <= skin)
                return null;
            double thick = inner - from;
            return Slab(new Vec3d((min.X + max.X) / 2, side * (from + inner) / 2, (min.Z + max.Z) / 2), length, thick);
        }

        /// <summary>Most bays in one support's truss, so a long support stays cheap to draw.</summary>
        public const int MaxTrussBays = 8;

        /// <summary>
        /// The bays of a truss <paramref name="lengthM"/> long whose struts stand <paramref name="halfSpreadM"/> either side of its
        /// middle: bays about as long as the truss is wide, 1 to <see cref="MaxTrussBays"/>. The 3D truss (<see cref="Truss"/>) and
        /// the ship designer's plan draw the same bays.
        /// </summary>
        public static int TrussBays(double lengthM, double halfSpreadM)
            => halfSpreadM <= 1e-9 ? 1 : (int)Math.Clamp(Math.Round(lengthM / (2 * halfSpreadM)), 1, MaxTrussBays);

        /// <summary>
        /// A support drawn as a truss (designer overhaul Q8), for the view only: round its four struts (<paramref name="struts"/>,
        /// cylinders along the support at the corners of its section), a rung across the top and the bottom and a post up each side
        /// at the end of each bay (bays about as long as the truss is wide), a diagonal across the top and the bottom of each bay,
        /// turned the other way each bay; down the middle a crew tube, and either side of it a thin power line and a thin fuel line.
        /// Nothing where the struts stand too close to leave room. The support's mass and damage stay its four struts'.
        /// </summary>
        internal static List<ReplaySolid3D> Truss(IReadOnlyList<ReplaySolid3D> struts)
        {
            var result = new List<ReplaySolid3D>();
            var rods = struts.Where(s => s.Solid.Form == SolidForm.Cylinder).ToList();
            if (rods.Count < ShipSupports.StrutsPerSupport)
                return result;
            var first = rods[0].Solid;
            double ax = first.AxisM.X, ay = first.AxisM.Y, alen = Math.Sqrt(ax * ax + ay * ay);
            // A ring's spoke (ShipSupports, ship designer 1222b) runs out of the plan, up or down to its member: no truss round it.
            if (alen < 1e-9 || Math.Abs(first.AxisM.Z) > 1e-6)
                return result;
            (ax, ay) = (ax / alen, ay / alen);
            double ux = -ay, uy = ax;
            double cx = rods.Average(r => r.Solid.CenterM.X), cy = rods.Average(r => r.Solid.CenterM.Y), cz = rods.Average(r => r.Solid.CenterM.Z);
            double su = rods.Max(r => Math.Abs((r.Solid.CenterM.X - cx) * ux + (r.Solid.CenterM.Y - cy) * uy));
            double sz = rods.Max(r => Math.Abs(r.Solid.CenterM.Z - cz));
            double length = first.LengthM, d = first.WidthM;
            if (su < d || sz < d || length < d)
                return result;
            string? material = rods[0].MaterialKey;
            Vec3d At(double along, double across, double up) => new(cx + ax * along + ux * across, cy + ay * along + uy * across, cz + up);
            void Bar(SolidForm form, Vec3d centre, double dx, double dy, double l, double w, double h)
                => result.Add(new ReplaySolid3D(new ZoneSolid3D(form, centre, new Vec3d(dx, dy, 0), l, w, h, l * w * h), 0, 1, material, false));

            double m = d / 2;
            int bays = TrussBays(length, su);
            double bay = length / bays;
            for (int k = 0; k <= bays; k++)
            {
                double along = -length / 2 + k * bay;
                foreach (int up in new[] { 1, -1 })
                    Bar(SolidForm.Cuboid, At(along, 0, up * sz), ux, uy, 2 * su, m, m);
                foreach (int side in new[] { 1, -1 })
                    Bar(SolidForm.Cuboid, At(along, side * su, 0), ax, ay, m, m, 2 * sz);
                if (k == bays)
                    continue;
                // The diagonal runs from one side's strut to the other's across the bay, the other way in the next bay.
                int turn = k % 2 == 0 ? 1 : -1;
                double dx = ax * bay + ux * 2 * su * turn, dy = ay * bay + uy * 2 * su * turn, dl = Math.Sqrt(dx * dx + dy * dy);
                foreach (int up in new[] { 1, -1 })
                    Bar(SolidForm.Cuboid, At(along + bay / 2, 0, up * sz), dx / dl, dy / dl, dl, m, m);
            }
            double tube = Math.Min(1.0, 0.35 * Math.Min(su, sz));
            if (tube > 0.15)
                Bar(SolidForm.Cylinder, At(0, 0, 0), ax, ay, length, 2 * tube, 2 * tube);
            double line = Math.Min(0.15, m), offset = (Math.Max(tube, 0) + su) / 2;
            foreach (int side in new[] { 1, -1 })
                Bar(SolidForm.Cylinder, At(0, side * offset, 0), ax, ay, length, line, line);
            return result;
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

        /// <summary>
        /// The section at each station (<see cref="HullSection"/>: an ellipse, or the style's blocky or chamfered shape), joined to the next by quads (two triangles), and a fan at each end. Each ring has
        /// <paramref name="segments"/> even sides, and a corner more at each edge of each opening (<see cref="HullBody3D.Openings"/>:
        /// a bay door through the armour, job bay-doors-1218), so the skin is left out cleanly over the door, between those edges and
        /// over its span, round the oval section.
        /// </summary>
        /// <summary>
        /// Item 47 R3: the drawn hull only. Where the hull falls in between a hardened Command Room and the nose and out again,
        /// each station's section is raised to the smaller of the fullest sections before and after it, so the nose runs smooth.
        /// The pointed tip stays. The damage scene's hull is not changed.
        /// </summary>
        internal static HullBody3D? SmoothNose(HullBody3D? hull)
        {
            if (hull is not { Stations.Count: >= 3 } || hull.Faces != null)
                return hull;
            var stations = hull.Stations.ToArray();
            int n = stations.Length;
            double Size(int i) => Math.Max(stations[i].HalfWidthM, stations[i].HalfHeightM);
            // Only the fore part of the ship, where the nose narrows.
            double foreFrom = stations[0].XM + 0.7 * (stations[^1].XM - stations[0].XM);
            var changed = false;
            for (int i = 1; i < n - 1; i++)
            {
                if (stations[i].XM < foreFrom || Size(i) <= 1e-6)
                    continue;
                double before = 0, after = 0;
                for (int j = 0; j < i; j++) before = Math.Max(before, Size(j));
                for (int j = i + 1; j < n; j++) after = Math.Max(after, Size(j));
                double want = Math.Min(before, after);
                if (Size(i) + 1e-6 < want)
                {
                    double scale = want / Size(i);
                    stations[i] = stations[i] with { HalfWidthM = stations[i].HalfWidthM * scale, HalfHeightM = stations[i].HalfHeightM * scale };
                    changed = true;
                }
            }
            IReadOnlyList<IReadOnlyList<double>>? mould = hull.Mould;
            if (hull.Mould is { Count: > 0 } m && m.Count == n)
            {
                var copy = m.Select(row => row.ToArray()).ToArray();
                int angles = copy[0].Length;
                for (int k = 0; k < angles; k++)
                {
                    for (int i = 1; i < n - 1; i++)
                    {
                        if (stations[i].XM < foreFrom)
                            continue;
                        double before = 0, after = 0;
                        for (int j = 0; j < i; j++) before = Math.Max(before, Radius(j, k));
                        for (int j = i + 1; j < n; j++) after = Math.Max(after, Radius(j, k));
                        double want = Math.Min(before, after);
                        double have = Radius(i, k);
                        if (have > 1e-6 && have + 1e-6 < want)
                        {
                            // Raise this angle's factor so the drawn radius reaches the smaller neighbour envelope.
                            double baseR = Math.Max(stations[i].HalfWidthM, 1e-9);
                            copy[i][k] = Math.Min(1, copy[i][k] * want / have);
                            changed = true;
                        }
                    }
                }
                mould = copy;
                double Radius(int i, int k) => Math.Max(stations[i].HalfWidthM, stations[i].HalfHeightM) * (k < m[i].Count ? m[i][k] : 1);
            }
            if (!changed)
                return hull;
            return hull with { Stations = stations, Mould = mould };
        }

        static void Loft(HullBody3D hull, int segments, double sideMm, double topBottomMm, string armourKey, List<Vec3d> vertices, List<ReplayPlate3D> plates)
        {
            var stations = hull.Stations;
            double minX = stations[0].XM, lengthM = Math.Max(stations[^1].XM - minX, 1e-9);
            double MmOf(Vec3d normal) => ArmorFaces.IsTopOrBottom(normal) ? topBottomMm : sideMm;
            // A moulded hull (lateral moulding) is drawn at its mould's own angles.
            int sides = HullSection.Sides(hull, segments);
            var angles = Enumerable.Range(0, sides).Select(k => 2 * Math.PI * k / sides).ToList();
            var cuts = Cuts(hull);
            foreach (var cut in cuts)
            {
                angles.Add(Turn(cut.From));
                angles.Add(Turn(cut.To));
            }
            angles.Sort();
            for (int k = angles.Count - 1; k > 0; k--)
                if (angles[k] - angles[k - 1] < 1e-6)
                    angles.RemoveAt(k);
            int n = angles.Count;
            int Ring(int station)
            {
                int first = vertices.Count;
                foreach (double a in angles)
                {
                    var (y, z) = HullSection.Point(hull, station, a);
                    vertices.Add(new Vec3d(stations[station].XM, y, z));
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
                double mm = MmOf(n);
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

            int previous = Ring(0);
            for (int i = 1; i < stations.Count; i++)
            {
                int ring = Ring(i);
                double x0 = stations[i - 1].XM, x1 = stations[i].XM, x = (x0 + x1) / 2;
                for (int k = 0; k < n; k++)
                {
                    int k1 = (k + 1) % n;
                    double mid = (angles[k] + (k1 == 0 ? angles[0] + 2 * Math.PI : angles[k1])) / 2;
                    // Over a bay door: no skin.
                    if (cuts.Any(c => x0 >= c.MinX - 1e-9 && x1 <= c.MaxX + 1e-9 && x1 > x0 && Turn(mid - c.From) < c.To - c.From))
                        continue;
                    string zone = ZoneAt(x, Math.Sin(mid));
                    // Counter-clockwise seen from outside: the normal points out.
                    Tri(previous + k, ring + k1, ring + k, zone);
                    Tri(previous + k, previous + k1, ring + k1, zone);
                }
                previous = ring;
            }

            // Shuttlebay rework 1219: each door closed, an armour plate set a little in from the skin over its opening.
            foreach (var (a, b, c) in DoorTriangles(hull, open: false))
            {
                int first = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                var u = new Vec3d(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
                var v = new Vec3d(c.X - a.X, c.Y - a.Y, c.Z - a.Z);
                var nn = new Vec3d(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
                double len = Math.Sqrt(nn.X * nn.X + nn.Y * nn.Y + nn.Z * nn.Z);
                if (len < 1e-12)
                    continue;
                double mm = MmOf(nn);
                plates.Add(new ReplayPlate3D(first, first + 1, first + 2, new Vec3d(nn.X / len, nn.Y / len, nn.Z / len), DoorPlateName, "Door", false, 0,
                    armourKey, mm, mm, null, 0));
            }
            // End caps, where a station is not a point.
            var aft = stations[0];
            if (aft.HalfWidthM > 1e-6 && aft.HalfHeightM > 1e-6)
            {
                int centre = vertices.Count;
                vertices.Add(new Vec3d(aft.XM, 0, 0));
                for (int k = 0; k < n; k++)
                    Tri(centre, (k + 1) % n, k, "Stern");
            }
            var fore = stations[^1];
            if (fore.HalfWidthM > 1e-6 && fore.HalfHeightM > 1e-6)
            {
                int first = previous;
                int centre = vertices.Count;
                vertices.Add(new Vec3d(fore.XM, 0, 0));
                for (int k = 0; k < n; k++)
                    Tri(centre, first + k, first + (k + 1) % n, "Bow");
            }
        }

        /// <summary>The <see cref="ReplayPlate3D.Name"/> of a closed bay door's plates in the model (shuttlebay rework 1219).</summary>
        public const string DoorPlateName = "door";

        /// <summary>How far in from the skin a closed door sits, metres: it reads as a hatch in the hull.</summary>
        public const double DoorInsetM = 0.12;

        /// <summary>The slit left round each door leaf, metres.</summary>
        public const double DoorSeamM = 0.06;

        /// <summary>Facets across one door piece (round the hull's curve).</summary>
        const int DoorFacets = 3;

        /// <summary>How far past level a cargo hatch swings when open, degrees: it hangs a little down, like a ramp.</summary>
        public const double RampDroopDeg = 10;

        /// <summary>
        /// The bay doors of <paramref name="hull"/> (<see cref="HullBody3D.Openings"/>) as triangles, ship frame, wound counter-clockwise
        /// seen from outside (an open leaf has both faces). Closed: each leaf follows the hull's curve over its opening,
        /// <see cref="DoorInsetM"/> in from the skin, a <see cref="DoorSeamM"/> slit round it. A shuttlebay's door (<see cref="HullOpening.SplitDoor"/>)
        /// has a leaf per deck (<see cref="HullOpening.Leaves"/>), each split across its middle: open, the upper half swings up about its
        /// top edge and the lower half down about its foot, each standing straight out from the hull. A cargo hold's hatch is one
        /// plate hinged at its foot; open, it swings down and out, <see cref="RampDroopDeg"/> past level, like a ramp.
        /// </summary>
        public static List<(Vec3d A, Vec3d B, Vec3d C)> DoorTriangles(HullBody3D hull, bool open)
        {
            var tris = new List<(Vec3d, Vec3d, Vec3d)>();
            foreach (var o in hull.Openings ?? Array.Empty<HullOpening>())
            {
                if (CutOf(hull, o) is not { } cut)
                    continue;
                // The opening's angles at its lower and upper edge (Cuts runs them from the lower edge to port, from the upper to starboard).
                double lowerAngle = o.Side > 0 ? cut.From : cut.To, upperAngle = o.Side > 0 ? cut.To : cut.From;
                double zLow = o.Lower.Y, zHigh = o.Upper.Y;
                if (!(zHigh > zLow))
                    continue;
                double AngleAt(double z) => lowerAngle + (upperAngle - lowerAngle) * (z - zLow) / (zHigh - zLow);
                double x0 = o.MinXM + DoorSeamM / 2, x1 = o.MaxXM - DoorSeamM / 2;
                if (!(x1 > x0))
                    continue;
                Vec3d Skin(double x, double angle, double inset)
                {
                    var (hw, hh) = ShipSceneBuilder.HullHalvesAt(hull, x);
                    double sw = Math.Max(0, hw - inset), sh = Math.Max(0, hh - inset);
                    var (u, v) = HullSection.Unit(hull, angle);
                    return new Vec3d(x, sw * u, sh * v);
                }
                // The pieces bottom to top: (lower z, upper z, hinged at the top).
                var pieces = new List<(double Za, double Zb, bool TopHinge)>();
                if (o.SplitDoor)
                {
                    int leaves = Math.Max(1, o.Leaves);
                    double deck = (zHigh - zLow) / leaves;
                    for (int k = 0; k < leaves; k++)
                    {
                        double za = zLow + k * deck, zm = za + deck / 2, zb = za + deck;
                        pieces.Add((za, zm, false));
                        pieces.Add((zm, zb, true));
                    }
                }
                else
                    pieces.Add((zLow, zHigh, false));
                foreach (var (za, zb, topHinge) in pieces)
                {
                    double a = za + DoorSeamM / 2, b = zb - DoorSeamM / 2;
                    if (!(b > a))
                        continue;
                    if (!open)
                    {
                        for (int f = 0; f < DoorFacets; f++)
                        {
                            double z0 = a + (b - a) * f / DoorFacets, z1 = a + (b - a) * (f + 1) / DoorFacets;
                            Vec3d p00 = Skin(x0, AngleAt(z0), DoorInsetM), p10 = Skin(x1, AngleAt(z0), DoorInsetM);
                            Vec3d p01 = Skin(x0, AngleAt(z1), DoorInsetM), p11 = Skin(x1, AngleAt(z1), DoorInsetM);
                            Quad(tris, p00, p10, p11, p01, new Vec3d(0, o.Side, 0), false);
                        }
                        continue;
                    }
                    // Open: the leaf turned about its hinge, out from the hull. The hinge is at the skin (no inset).
                    double hingeZ = topHinge ? b : a, h = b - a;
                    double tilt = o.SplitDoor ? 0 : RampDroopDeg * Math.PI / 180;
                    double outY = o.Side * h * Math.Cos(tilt), outZ = -h * Math.Sin(tilt);
                    Vec3d h0 = Skin(x0, AngleAt(hingeZ), DoorInsetM), h1 = Skin(x1, AngleAt(hingeZ), DoorInsetM);
                    Vec3d e0 = new(h0.X, h0.Y + outY, h0.Z + outZ), e1 = new(h1.X, h1.Y + outY, h1.Z + outZ);
                    Quad(tris, h0, h1, e1, e0, new Vec3d(0, 0, topHinge ? 1 : -1), true);
                }
            }
            return tris;
        }

        /// <summary>A quad p0 p1 p2 p3 as two triangles facing <paramref name="outward"/> (and the other way too when <paramref name="twoSided"/>).</summary>
        static void Quad(List<(Vec3d, Vec3d, Vec3d)> tris, Vec3d p0, Vec3d p1, Vec3d p2, Vec3d p3, Vec3d outward, bool twoSided)
        {
            void Tri(Vec3d a, Vec3d b, Vec3d c)
            {
                var u = new Vec3d(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
                var v = new Vec3d(c.X - a.X, c.Y - a.Y, c.Z - a.Z);
                double dot = (u.Y * v.Z - u.Z * v.Y) * outward.X + (u.Z * v.X - u.X * v.Z) * outward.Y + (u.X * v.Y - u.Y * v.X) * outward.Z;
                tris.Add(dot >= 0 ? (a, b, c) : (a, c, b));
                if (twoSided)
                    tris.Add(dot >= 0 ? (a, c, b) : (a, b, c));
            }
            Tri(p0, p1, p2);
            Tri(p0, p2, p3);
        }

        /// <summary>An angle turned into 0..2π.</summary>
        static double Turn(double a)
        {
            a %= 2 * Math.PI;
            return a < 0 ? a + 2 * Math.PI : a;
        }

        /// <summary>
        /// Each opening of the hull (<see cref="HullBody3D.Openings"/>) as its span along the ship and the angles round the section
        /// (as the loft's rings run, <see cref="HullSection.Unit(HullBody3D, double)"/>) between its lower and upper edge, through its side;
        /// the section's size at the opening's middle sets the angles.
        /// </summary>
        internal static List<(double MinX, double MaxX, double From, double To)> Cuts(HullBody3D hull)
        {
            var cuts = new List<(double, double, double, double)>();
            foreach (var o in hull.Openings ?? Array.Empty<HullOpening>())
                if (CutOf(hull, o) is { } cut)
                    cuts.Add(cut);
            return cuts;
        }

        /// <summary>One opening's cut (see <see cref="Cuts"/>), or null where it cuts nothing.</summary>
        static (double MinX, double MaxX, double From, double To)? CutOf(HullBody3D hull, HullOpening o)
        {
            var (hw, hh) = ShipSceneBuilder.HullHalvesAt(hull, (o.MinXM + o.MaxXM) / 2);
            if (!(hw > 1e-9) || !(hh > 1e-9) || !(o.MaxXM > o.MinXM))
                return null;
            double lower = HullSection.AngleOf(hull, o.Lower.X / hw, o.Lower.Y / hh), upper = HullSection.AngleOf(hull, o.Upper.X / hw, o.Upper.Y / hh);
            // To port the opening runs up from its lower edge through 0; to starboard down from its upper edge through π.
            double from = o.Side > 0 ? lower : upper, to = o.Side > 0 ? upper : lower;
            double span = Turn(to - from);
            if (span > 1e-9 && span < 2 * Math.PI - 1e-9)
                return (o.MinXM, o.MaxXM, Turn(from), Turn(from) + span);
            return null;
        }
    }
}

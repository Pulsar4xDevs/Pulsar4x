using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Damage
{
    /// <summary>
    /// A ship design as the system map's 3D model (<see cref="ShipMapModel"/>): the hull lofted as the designers' 3D view lofts
    /// it (<see cref="DesignModel3D"/>) and the solids of every part that shows outside the hull (the same parts as
    /// <see cref="ShipExternalParts"/>), tessellated as the X-ray renderer does (<see cref="SolidMeshes"/>). Internal parts are
    /// left out: the map draws the hull opaque. A warp drive is always internal, but its ring and the ends of its spokes stand
    /// outside the hull, so its module is taken too (what lies inside the hull is dropped like any straddling part's).
    /// A ship with no armour (<see cref="ShipDesign.IsUnarmoured"/>, ADA-410) has no hull: every part is in its model, and its truss.
    /// A station has a model of its own (<see cref="StationModel"/>).
    /// </summary>
    public static class ShipMapModels
    {
        /// <summary>Sides of each hull station's ellipse in the coarse model (the fine one has <see cref="DesignModel3D.Segments"/>).</summary>
        public const int CoarseSegments = 8;

        /// <summary>Sides round a part's round sections: a part is a few pixels across on the map, so half the X-ray view's.</summary>
        public const int PartSegments = 8;

        /// <summary>
        /// The model of a ship with no armour is cut across in slices, this many to its length: its long parts pass in front of and
        /// behind one another, and only short pieces can be sorted by depth.
        /// </summary>
        const int Slices = 48;

        // One model per design layout, shared by every ship of the design; with no armour apart, as adding some need not change the layout.
        static readonly ConditionalWeakTable<ShipLayout, ShipMapModel> Cache = new(), UnarmouredCache = new(), StationCache = new();

        /// <summary>The design's model, built once per layout. Null when the design has no layout (one is never built here).</summary>
        public static ShipMapModel? Of(ShipDesign design, ModDataStore data)
        {
            var layout = design.Layout;
            if (layout == null)
                return null;
            if (layout.Slots.Any(s => s.Pose != null))
                return (design.IsUnarmoured ? UnarmouredCache : Cache).GetValue(layout, _ => Pulsar4X.Ships.Hulls.HullShipModel.MapModel(design, layout, data) ?? Build(design, data));
            if (design.Station)
                return StationCache.GetValue(layout, _ => StationModel.Build(design));
            return (design.IsUnarmoured ? UnarmouredCache : Cache).GetValue(layout, _ => Build(design, data));
        }

        static ShipMapModel Build(ShipDesign design, ModDataStore data)
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            var kinds = new Dictionary<string, ExternalPartKind>(StringComparer.Ordinal);
            var internalSlots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var input in ShipDesignLayout.SlotInputs(design, data))
            {
                kinds[input.SlotId] = design.IsUnarmoured ? BareKindOf(input.Category) : ShipExternalParts.KindOf(input.Category);
                if (LayoutRules.ClassifyKind(input) == LayoutMountKind.Internal)
                    internalSlots.Add(input.SlotId);
            }
            // A shuttlebay is as much a cargo bay to look at, though it stores nothing.
            if (design.IsUnarmoured)
                for (int row = 0; row < design.Components.Count; row++)
                    if (design.Components[row].design.HasAttribute<Pulsar4X.Storage.CargoTransferAtb>())
                        for (int n = 0; n < design.Components[row].count; n++)
                            kinds[ShipFactory.SlotIdFor(design.Components, row, n)] = ExternalPartKind.Cargo;
            var (r, g, b) = HullColourOf(design);
            var coarse = design.IsUnarmoured ? BareMeshOf(scene, true, kinds) : MeshOf(scene, CoarseSegments, true, kinds, internalSlots);
            var fine = design.IsUnarmoured ? BareMeshOf(scene, false, kinds) : MeshOf(scene, DesignModel3D.Segments, false, kinds, internalSlots);
            return new ShipMapModel(coarse, fine, r, g, b)
            {
                // Plumes job: where each engine's exhaust leaves, for the map's plume while the engines fire.
                Nozzles = EngineNozzles.Of(DesignModel3D.From(scene, CoarseSegments)),
                // Shuttle job: where the cargo shuttles leave and come back.
                ShuttleBays = Pulsar4X.Storage.CargoShuttles.BaysOf(design),
                DockingPoints = Pulsar4X.Storage.CargoShuttles.DockingPointsOf(design, scene, data),
            };
        }

        /// <summary>
        /// The hull at <paramref name="segments"/> sides and the parts outside it: as their solids, or each as one box round what
        /// shows outside when <paramref name="coarse"/>.
        /// </summary>
        static Mesh3D MeshOf(ShipScene scene, int segments, bool coarse, Dictionary<string, ExternalPartKind> kinds, HashSet<string> internalSlots)
        {
            var model = DesignModel3D.From(scene, segments);
            var points = new List<float>(model.Vertices.Count * 3);
            var triangles = new List<int>();
            var normals = new List<float>();
            var parts = new List<byte>();
            foreach (var v in model.Vertices)
            {
                points.Add((float)v.X);
                points.Add((float)v.Y);
                points.Add((float)v.Z);
            }
            foreach (var p in model.Plates)
            {
                triangles.Add(p.A);
                triangles.Add(p.B);
                triangles.Add(p.C);
                normals.Add((float)p.Normal.X);
                normals.Add((float)p.Normal.Y);
                normals.Add((float)p.Normal.Z);
                parts.Add(p.Name == DesignModel3D.DoorPlateName ? ShipMapModel.DoorClosed : ShipMapModel.Hull);
            }
            // Shuttlebay rework 1219: the doors open too, drawn instead of the closed ones while the ship's shuttles fly.
            if (scene.Hull is { Stations.Count: >= 2 } body)
                foreach (var (a, b, c) in DesignModel3D.DoorTriangles(body, open: true))
                {
                    var va = new Vector3((float)a.X, (float)a.Y, (float)a.Z);
                    var vb = new Vector3((float)b.X, (float)b.Y, (float)b.Z);
                    var vc = new Vector3((float)c.X, (float)c.Y, (float)c.Z);
                    var normal = Vector3.Cross(vb - va, vc - va);
                    if (normal.LengthSquared() < 1e-12f)
                        continue;
                    AddTriangle(va, vb, vc, Vector3.Normalize(normal), ShipMapModel.DoorOpen, points, triangles, normals, parts);
                }

            var solidTris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            var outside = new List<SolidMeshes.SolidTri>();
            foreach (var module in model.Modules)
            {
                if (!kinds.TryGetValue(module.SlotId, out var kind) || module.Solids == null)
                    continue;
                // An internal part is hidden by the hull, except a warp drive's ring (the torus DesignModel3D draws its beads as).
                if (internalSlots.Contains(module.SlotId) && !module.Solids.Any(s => s.Solid.Form == SolidForm.Torus))
                    continue;
                solidTris.Clear();
                // A warp ring's box would be a slab across the ship: the coarse model has the ring too, with fewer sides.
                bool ring = module.Solids.Any(s => s.Solid.Form == SolidForm.Torus);
                foreach (var solid in coarse ? module.Solids : Figured(module.Solids, kind, solidTris))
                    if (!solid.IsContents)
                        SolidMeshes.Tessellate(solid, 0, solidTris, rims, coarse && ring ? PartSegments / 2 : PartSegments);
                // The part of a straddling component inside the hull is hidden by it: only what reaches outside is kept.
                outside.Clear();
                foreach (var t in solidTris)
                    if (!(Inside(scene.Hull, t.A) && Inside(scene.Hull, t.B) && Inside(scene.Hull, t.C)))
                        outside.Add(t);
                if (outside.Count == 0)
                    continue;
                if (coarse && !ring)
                    AddBox(outside, kind, points, triangles, normals, parts);
                else
                    foreach (var t in outside)
                        AddTriangle(t.A, t.B, t.C, t.Normal, (byte)kind, points, triangles, normals, parts);
            }
            return new Mesh3D(points.ToArray(), triangles.ToArray(), normals.ToArray(), parts.ToArray());
        }

        /// <summary>
        /// The figure of an engine, a weapon or a sensor (<see cref="ShipPartFigures"/>, without its small detail) into <paramref name="tris"/>,
        /// for the fine model: they are what stands outside the hull. The solids still to be drawn are returned. The big bodies of a ship with
        /// no armour keep theirs: the map paints plating, windows and markings on them.
        /// </summary>
        internal static IReadOnlyList<ReplaySolid3D> Figured(IReadOnlyList<ReplaySolid3D> solids, ExternalPartKind kind, List<SolidMeshes.SolidTri> tris)
        {
            var rest = new List<ReplaySolid3D>();
            if (kind is not (ExternalPartKind.Engine or ExternalPartKind.Weapon or ExternalPartKind.Sensor or ExternalPartKind.Antenna or ExternalPartKind.Other)
                || ShipPartFigures.Of(solids, false, rest) is not { } placed)
                return solids;
            for (int i = 0; i < placed.Figure.Triangles.Length; i++)
            {
                var (a, b, c) = placed.Figure.Triangles[i];
                tris.Add(new SolidMeshes.SolidTri(placed.Point(a), placed.Point(b), placed.Point(c), placed.Normal(i), 0));
            }
            return rest;
        }

        /// <summary>What a part is on a ship with no armour, where the parts a hull would hide show too.</summary>
        internal static ExternalPartKind BareKindOf(CoreCategory category) => category switch
        {
            CoreCategory.Fuel => ExternalPartKind.Tank,
            CoreCategory.Cargo => ExternalPartKind.Cargo,
            CoreCategory.Crew or CoreCategory.Bridge => ExternalPartKind.Habitat,
            CoreCategory.Reactor => ExternalPartKind.Reactor,
            _ => ShipExternalParts.KindOf(category),
        };

        /// <summary>A ship with no armour: every part's solids and its spine truss (<see cref="SpineTruss"/>), in <see cref="Slices"/>.</summary>
        static Mesh3D BareMeshOf(ShipScene scene, bool coarse, Dictionary<string, ExternalPartKind> kinds)
        {
            var model = DesignModel3D.From(scene, CoarseSegments);
            var points = new List<float>();
            var triangles = new List<int>();
            var normals = new List<float>();
            var parts = new List<byte>();
            float slice = (float)Math.Max(0.25, (scene.Hull?.LengthM ?? 0) / Slices);
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            // The truss runs through the bigger parts, and a bay's doors are set into it: what is inside a solid cannot be seen, and would
            // be sorted in front of it here and there.
            var bodies = model.Modules.Where(m => kinds.ContainsKey(m.SlotId) && m.Solids != null).SelectMany(m => m.Solids!)
                .Where(s => !s.IsContents && s.Solid.Form is SolidForm.Column or SolidForm.Cylinder && !s.Solid.Dish).Select(s => s.Solid).ToList();
            foreach (var module in model.Modules)
            {
                // Not the supports: they are sized to the parts' boxes, and those between round tanks would hang in space.
                bool spine = module.SlotId == SpineTruss.SlotId;
                var kind = ExternalPartKind.Truss;
                if (!spine && !kinds.TryGetValue(module.SlotId, out kind) || module.Solids == null)
                    continue;
                bool ring = module.Solids.Any(s => s.Solid.Form == SolidForm.Torus);
                // The big round bodies a hull would hide are seen close up.
                bool body = kind is ExternalPartKind.Tank or ExternalPartKind.Cargo or ExternalPartKind.Habitat;
                int segments = coarse ? ring ? PartSegments / 2 : PartSegments : body ? SolidMeshes.RingSegments : PartSegments;
                tris.Clear();
                var solids = coarse ? module.Solids : Figured(module.Solids, kind, tris);
                var figured = tris.Count > 0 ? bodies.Where(b => !module.Solids.Any(s => ReferenceEquals(s.Solid, b))).ToList() : bodies;
                foreach (var t in tris)
                    AddSliced(t, slice, (byte)kind, figured, 0.01f, points, triangles, normals, parts);
                // Far off only the truss's longerons are thick enough to see.
                foreach (var solid in solids.Take(spine && coarse ? 4 : int.MaxValue))
                {
                    if (solid.IsContents)
                        continue;
                    tris.Clear();
                    SolidMeshes.Tessellate(solid, 0, tris, rims, segments);
                    var others = bodies.Where(b => !ReferenceEquals(b, solid.Solid)).ToList();
                    var axis = new Vector3((float)solid.Solid.AxisM.X, (float)solid.Solid.AxisM.Y, (float)solid.Solid.AxisM.Z);
                    // A bar is hidden where its middle is, so one lying in a part's skin does not show through it in patches.
                    float reach = spine ? -(float)solid.Solid.WidthM / 2 : 0.01f;
                    foreach (var t in tris)
                        // The ends of the truss's bars are inside its joints.
                        if (!spine || Math.Abs(Vector3.Dot(t.Normal, axis)) < 0.9f)
                            AddSliced(t, slice, (byte)kind, others, reach, points, triangles, normals, parts);
                }
            }
            return new Mesh3D(points.ToArray(), triangles.ToArray(), normals.ToArray(), parts.ToArray());
        }

        /// <summary>A station's solids (<see cref="StationModel"/>) as a mesh, in slices as a ship's with no armour.</summary>
        /// <param name="figures">What some of the parts are drawn as, instead of the solids that they have (<see cref="Figured"/>).</param>
        internal static Mesh3D MeshOf(List<(ZoneSolid3D Solid, ExternalPartKind Kind)> solids, bool coarse,
            List<(List<SolidMeshes.SolidTri> Tris, HashSet<ZoneSolid3D> Solids, ExternalPartKind Kind)>? figures = null)
        {
            var points = new List<float>();
            var triangles = new List<int>();
            var normals = new List<float>();
            var parts = new List<byte>();
            float slice = (float)Math.Max(0.25, solids.Max(s => Math.Abs(s.Solid.CenterM.X) + s.Solid.LengthM * Math.Abs(s.Solid.AxisM.X) / 2) * 4 / Slices);
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            var bodies = solids.Where(s => s.Solid.Form == SolidForm.Cylinder && s.Solid.BendM == null).Select(s => s.Solid).ToList();
            foreach (var (figure, own, kind) in figures ?? new())
            {
                var others = bodies.Where(b => !own.Contains(b)).ToList();
                foreach (var t in figure)
                    AddSliced(t, slice, (byte)kind, others, 0.01f, points, triangles, normals, parts);
            }
            foreach (var (solid, kind) in solids)
            {
                if (figures != null && figures.Any(f => f.Solids.Contains(solid)))
                    continue;
                tris.Clear();
                SolidMeshes.Tessellate(new ReplaySolid3D(solid, 0, 1, null, false), 0, tris, rims, coarse ? PartSegments : SolidMeshes.RingSegments);
                var others = bodies.Where(b => !ReferenceEquals(b, solid)).ToList();
                foreach (var t in tris)
                    AddSliced(t, slice, (byte)kind, others, 0.01f, points, triangles, normals, parts);
            }
            return new Mesh3D(points.ToArray(), triangles.ToArray(), normals.ToArray(), parts.ToArray());
        }

        /// <summary>Whether a point is inside a box or cylinder; not said of the rounded ends of a tank.</summary>
        static bool Inside(ZoneSolid3D solid, Vector3 p)
        {
            var (axis, across, up) = ZoneSolids.Frame(solid);
            double dx = p.X - solid.CenterM.X, dy = p.Y - solid.CenterM.Y, dz = p.Z - solid.CenterM.Z;
            double Along(Vec3d v) => dx * v.X + dy * v.Y + dz * v.Z;
            double halfW = solid.WidthM / 2, halfH = solid.HeightM / 2, u = Along(across), v = Along(up);
            if (Math.Abs(Along(axis)) > solid.LengthM / 2 - (solid.Domed ? Math.Min(halfW, halfH) / 2 : 0))
                return false;
            if (solid.Section is { Count: >= 3 } section)
            {
                // Counter-clockwise: inside is to the left of every side.
                for (int i = 0; i < section.Count; i++)
                {
                    Vec2d a = section[i], b = section[(i + 1) % section.Count];
                    if ((b.X - a.X) * (v - a.Y) - (b.Y - a.Y) * (u - a.X) < 0)
                        return false;
                }
                return true;
            }
            u /= halfW;
            v /= halfH;
            return solid.Form == SolidForm.Column && !solid.Elliptic ? Math.Abs(u) < 1 && Math.Abs(v) < 1 : u * u + v * v < 0.97;
        }

        /// <summary>
        /// A triangle cut where X is a multiple of <paramref name="slice"/>. Every triangle is cut at the same places, so a part's
        /// neighbouring faces still share their corners. A piece is left out when the space
        /// <paramref name="reach"/> metres in front of it is wholly inside one of <paramref name="bodies"/>.
        /// </summary>
        static void AddSliced(SolidMeshes.SolidTri t, float slice, byte part, List<ZoneSolid3D> bodies, float reach, List<float> points, List<int> triangles, List<float> normals, List<byte> parts)
        {
            float min = Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)), max = Math.Max(t.A.X, Math.Max(t.B.X, t.C.X));
            // A corner a hair past a cut does not start another slice.
            float eps = 0.01f * slice;
            int first = (int)MathF.Floor((min + eps) / slice), last = Math.Max(first, (int)MathF.Ceiling((max - eps) / slice) - 1);
            var rest = new List<Vector3> { t.A, t.B, t.C };
            for (int i = first; i <= last; i++)
            {
                var piece = i == last ? rest : Side(rest, (i + 1) * slice, -1);
                // Asked a little in from the piece's corners: they may lie right on the body's own skin.
                var middle = piece.Count == 0 ? Vector3.Zero : piece.Aggregate(Vector3.Add) / piece.Count;
                bool seen = !bodies.Any(s => piece.All(p => Inside(s, p + 0.05f * (middle - p) + reach * t.Normal)));
                for (int k = 2; seen && k < piece.Count; k++)
                    if (Vector3.Cross(piece[k - 1] - piece[0], piece[k] - piece[0]).LengthSquared() > 1e-14f)
                        AddTriangle(piece[0], piece[k - 1], piece[k], t.Normal, part, points, triangles, normals, parts);
                if (i < last)
                    rest = Side(rest, (i + 1) * slice, 1);
            }

            // The part of a convex polygon aft (-1) or fore (1) of a plane across the ship.
            static List<Vector3> Side(List<Vector3> polygon, float x, int way)
            {
                var kept = new List<Vector3>();
                for (int i = 0; i < polygon.Count; i++)
                {
                    Vector3 p = polygon[i], q = polygon[(i + 1) % polygon.Count];
                    float dp = way * (p.X - x), dq = way * (q.X - x);
                    if (dp >= 0)
                        kept.Add(p);
                    if (dp * dq < 0)
                        kept.Add((p + dp / (dp - dq) * (q - p)) with { X = x });
                }
                return kept;
            }
        }

        /// <summary>A triangle wound counter-clockwise seen from the side its normal points to (Tessellate's face either way).</summary>
        static void AddTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, byte part,
            List<float> points, List<int> triangles, List<float> normals, List<byte> parts)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0)
                (b, c) = (c, b);
            int first = points.Count / 3;
            foreach (var p in new[] { a, b, c })
            {
                points.Add(p.X);
                points.Add(p.Y);
                points.Add(p.Z);
            }
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            normals.Add(normal.X);
            normals.Add(normal.Y);
            normals.Add(normal.Z);
            parts.Add(part);
        }

        /// <summary>One box round <paramref name="tris"/>' corners, twelve triangles facing out.</summary>
        static void AddBox(List<SolidMeshes.SolidTri> tris, ExternalPartKind kind,
            List<float> points, List<int> triangles, List<float> normals, List<byte> parts)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var t in tris)
                foreach (var p in new[] { t.A, t.B, t.C })
                {
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
            Vector3 Corner(int i) => new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
            // Each face as its four corners (bits of the corner index) and its outward normal.
            var faces = new (int a, int b, int c, int d, Vector3 n)[]
            {
                (0, 2, 6, 4, -Vector3.UnitX), (1, 3, 7, 5, Vector3.UnitX),
                (0, 1, 5, 4, -Vector3.UnitY), (2, 3, 7, 6, Vector3.UnitY),
                (0, 1, 3, 2, -Vector3.UnitZ), (4, 5, 7, 6, Vector3.UnitZ),
            };
            foreach (var (a, b, c, d, n) in faces)
            {
                AddTriangle(Corner(a), Corner(b), Corner(c), n, (byte)kind, points, triangles, normals, parts);
                AddTriangle(Corner(a), Corner(c), Corner(d), n, (byte)kind, points, triangles, normals, parts);
            }
        }

        /// <summary>Whether a ship-frame point is inside the hull body (a little in from its skin).</summary>
        static bool Inside(HullBody3D? hull, Vector3 p)
        {
            if (hull is not { Stations.Count: >= 2 })
                return false;
            var stations = hull.Stations;
            if (p.X < stations[0].XM || p.X > stations[^1].XM)
                return false;
            // A moulded hull (lateral moulding): its section at p's X as drawn.
            if (hull.Mould is { Count: > 0 })
                return HullSection.Gauge(HullSection.Ring(hull, p.X), p.Y, p.Z) < 0.97;
            int i = 1;
            while (i < stations.Count - 1 && stations[i].XM < p.X)
                i++;
            var s0 = stations[i - 1];
            var s1 = stations[i];
            double f = s1.XM > s0.XM ? (p.X - s0.XM) / (s1.XM - s0.XM) : 0;
            double halfW = s0.HalfWidthM + (s1.HalfWidthM - s0.HalfWidthM) * f;
            double halfH = s0.HalfHeightM + (s1.HalfHeightM - s0.HalfHeightM) * f;
            if (halfW <= 0 || halfH <= 0)
                return false;
            double u = p.Y / halfW, v = p.Z / halfH;
            if (hull.Section != HullSectionShape.Oval)
                return HullSection.Gauge(hull, u, v) < 0.97;
            return u * u + v * v < 0.97 * 0.97;
        }

        /// <summary>A design's colour before its livery: its armour's, or with no armour the off-white its tanks and cargo bays are painted.</summary>
        public static (byte R, byte G, byte B) HullColourOf(ShipDesign design)
            => design.IsUnarmoured ? ((byte)206, (byte)208, (byte)204) : HullColourOf(design.Armor.type);

        /// <summary>The armour's <see cref="ArmorBlueprint.MapColour"/>, or a grey as light as its albedo.</summary>
        public static (byte R, byte G, byte B) HullColourOf(ArmorBlueprint? armour)
        {
            string hex = armour?.MapColour ?? "";
            if (hex.Length == 7 && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                return ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            byte grey = (byte)Math.Clamp(60 + 170 * (armour?.Albedo ?? 0.5f), 0, 255);
            return (grey, grey, grey);
        }
    }
}

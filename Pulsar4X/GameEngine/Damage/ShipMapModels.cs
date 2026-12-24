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
    /// </summary>
    public static class ShipMapModels
    {
        /// <summary>Sides of each hull station's ellipse in the coarse model (the fine one has <see cref="DesignModel3D.Segments"/>).</summary>
        public const int CoarseSegments = 8;

        /// <summary>Sides round a part's round sections: a part is a few pixels across on the map, so half the X-ray view's.</summary>
        public const int PartSegments = 8;

        // One model per design layout, shared by every ship of the design.
        static readonly ConditionalWeakTable<ShipLayout, ShipMapModel> Cache = new();

        /// <summary>The design's model, built once per layout. Null when the design has no layout (one is never built here).</summary>
        public static ShipMapModel? Of(ShipDesign design, ModDataStore data)
        {
            var layout = design.Layout;
            if (layout == null)
                return null;
            return Cache.GetValue(layout, _ => Build(design, data));
        }

        static ShipMapModel Build(ShipDesign design, ModDataStore data)
        {
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            var kinds = new Dictionary<string, ExternalPartKind>(StringComparer.Ordinal);
            var internalSlots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var input in ShipDesignLayout.SlotInputs(design, data))
            {
                kinds[input.SlotId] = ShipExternalParts.KindOf(input.Category);
                if (LayoutRules.ClassifyKind(input) == LayoutMountKind.Internal)
                    internalSlots.Add(input.SlotId);
            }
            var (r, g, b) = HullColourOf(design.Armor.type);
            return new ShipMapModel(MeshOf(scene, CoarseSegments, true, kinds, internalSlots), MeshOf(scene, DesignModel3D.Segments, false, kinds, internalSlots), r, g, b)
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
                foreach (var solid in module.Solids)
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

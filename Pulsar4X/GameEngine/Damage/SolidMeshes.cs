// Ported from DamageSim3D (src/DamageSim3D.Viewer/XRayRenderer.cs and OrbitCamera.cs at commit 46a0bce).
// DamageSim3D is free software: you can redistribute it and/or modify it under the terms of the GNU Lesser General Public
// License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version
// (see DamageSim3D's COPYING.LESSER, and COPYING for the GNU General Public License v3 it builds on). This port is part of
// Pulsar4X and is distributed under Pulsar4X's licence, the GNU General Public License version 3 or later.
// Lifted out of XRayRenderer (Pulsar4X.Client.Host/DevTools) so the designers' 3D views and the system map's ship models share it.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage
{
    /// <summary>A placed solid (<see cref="ReplaySolid3D"/>) as triangles, for the X-ray renderer and the map's ship models.</summary>
    public static class SolidMeshes
    {
        /// <summary>A triangle of a placed module's solid, world frame, with its outward normal and whether it is a contents block (and which).</summary>
        public readonly record struct SolidTri(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, int Contents);

        /// <summary>Segments round a round section, and rings along a sphere.</summary>
        public const int RingSegments = 16, SphereRings = 8;

        /// <summary>
        /// One solid (<see cref="ZoneSolid3D"/>, the part between its span's cuts) as triangles with outward normals, and the rims
        /// of its two ends as lines. A Column is a box (an elliptic prism when <see cref="ZoneSolid3D.Elliptic"/>), a Cylinder a
        /// prism of <see cref="RingSegments"/> sides (with <see cref="DomeRings"/> rings in each rounded end when domed), a Sphere <see cref="SphereRings"/> rings, a Bell a ring at each profile
        /// station; <paramref name="segments"/> sides round a round section (fewer for the map). A hollow is not drawn: the X-ray sees the outside, and a tank's contents are solids of their own.
        /// </summary>
        public static void Tessellate(ReplaySolid3D solid, int contents, List<SolidTri> tris, List<(Vector3, Vector3)> rims,
            int segments = RingSegments)
        {
            // Fewer sides (the map's ship models) take the rings along a sphere, a dome and a torus down in step.
            int sphereRings = SphereRings * segments / RingSegments, domeRings = Math.Max(2, DomeRings * segments / RingSegments);
            var z = solid.Solid;
            var centre = V(z.CenterM);
            // The solid's own frame (ZoneSolids.Frame): its axis may point up or down (a part mounted dorsal or ventral).
            var (ax, ac, upd) = ZoneSolids.Frame(z);
            var axis = V(ax);
            var across = V(ac);
            var up = V(upd);
            float length = (float)z.LengthM, halfW = (float)z.WidthM / 2, halfH = (float)z.HeightM / 2;
            float from = (float)Math.Clamp(solid.SpanFrom, 0, 1), to = (float)Math.Clamp(solid.SpanTo, from, 1);
            if (z.Form == SolidForm.Cylinder && z.Dish && length > 0)
            {
                TessellateDish(centre, axis, across, up, length, halfW, halfH, from, to, contents, tris, rims, segments);
                return;
            }
            if (z.Form == SolidForm.Cylinder && z.BendM is { Length: > 1e-6 } bend && length > 0)
            {
                TessellateBend(centre, axis, V(bend), length, halfW, from, to, contents, tris, rims, segments);
                return;
            }
            if (z.Section is { Count: >= 3 } section && z.Form is SolidForm.Column or SolidForm.Cylinder && length > 0)
            {
                TessellateSection(centre, axis, across, up, length, section, from, to, contents, tris, rims);
                return;
            }
            if (z.Form == SolidForm.Torus && z.Section is { Count: >= 3 } band)
            {
                // A big hoop: too few sides show long before they do on a part.
                TessellateBand(centre, axis, across, up, halfW - (float)band.Max(p => p.X), band, contents, tris,
                    segments >= PartBandSegments ? Math.Max(36, TorusSegments * segments / RingSegments) : 16);
                return;
            }
            if (z.Form == SolidForm.Torus)
            {
                TessellateTorus(centre, axis, across, up, length / 2, halfW - length / 2, contents, tris,
                    TorusSegments * segments / RingSegments, TorusTubeSegments * segments / RingSegments);
                return;
            }

            // Stations along the axis (0 aft end .. 1 fore end) and the section's scale there.
            var stations = new List<(float S, float Scale)>();
            if (z.Form == SolidForm.Sphere)
            {
                for (int k = 0; k <= sphereRings; k++)
                {
                    float s = from + (to - from) * k / sphereRings, u = 2 * s - 1;
                    stations.Add((s, MathF.Sqrt(MathF.Max(0, 1 - u * u))));
                }
            }
            else if (z.Form == SolidForm.Bell)
            {
                var profile = z.Profile is { Count: >= 2 } p
                    ? p.Select(q => ((float)q.X, (float)q.Y)).ToList()
                    : new List<(float, float)> { (0f, 1f), (1f, 0f) };
                stations.Add((from, BellWidth(profile, from)));
                foreach (var (t, w) in profile)
                    if (t > from && t < to)
                        stations.Add((t, w));
                stations.Add((to, BellWidth(profile, to)));
            }
            else if (z.Form == SolidForm.Cylinder && z.Domed && length > 0)
            {
                // Each end a 2:1 elliptical head: as deep (along the axis, as a share of the length) as a quarter of the smaller of
                // the width and height, at most a quarter of the length.
                float depth = MathF.Min(MathF.Min(halfW, halfH) / 2, length / 4) / length;
                float Head(float s)
                {
                    float t = MathF.Min(s, 1 - s);
                    if (t >= depth)
                        return 1f;
                    float u = (depth - t) / depth;
                    return MathF.Sqrt(MathF.Max(0, 1 - u * u));
                }
                stations.Add((from, Head(from)));
                for (int k = 0; k < domeRings; k++)
                    foreach (float s in new[] { depth * k / domeRings, 1 - depth * (domeRings - k) / domeRings })
                        if (s > from && s < to)
                            stations.Add((s, Head(s)));
                stations.Add((to, Head(to)));
                stations.Sort((a, b) => a.S.CompareTo(b.S));
            }
            else
            {
                stations.Add((from, 1f));
                stations.Add((to, 1f));
            }

            bool box = z.Form == SolidForm.Column && !z.Elliptic;
            int n = box ? 4 : segments;
            Vector3 Point(float s, float scale, int k)
            {
                float a, b;
                if (box)
                {
                    a = k is 0 or 3 ? 1 : -1;
                    b = k is 0 or 1 ? 1 : -1;
                }
                else
                {
                    float th = 2 * MathF.PI * k / n;
                    a = MathF.Cos(th);
                    b = MathF.Sin(th);
                }
                return centre + axis * ((s - 0.5f) * length) + across * (a * halfW * scale) + up * (b * halfH * scale);
            }
            void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                    return;
                normal = Vector3.Normalize(normal);
                tris.Add(new SolidTri(a, b, c, Vector3.Dot(normal, outward) < 0 ? -normal : normal, contents));
            }

            for (int i = 0; i + 1 < stations.Count; i++)
            {
                var (s0, k0) = stations[i];
                var (s1, k1) = stations[i + 1];
                var mid = centre + axis * (((s0 + s1) / 2 - 0.5f) * length);
                for (int k = 0; k < n; k++)
                {
                    Vector3 p00 = Point(s0, k0, k), p01 = Point(s0, k0, (k + 1) % n), p10 = Point(s1, k1, k), p11 = Point(s1, k1, (k + 1) % n);
                    var outward = (p00 + p01 + p10 + p11) / 4 - mid;
                    Add(p00, p01, p11, outward);
                    Add(p00, p11, p10, outward);
                }
            }
            foreach (var (s, scale, sign) in new[] { (stations[0].S, stations[0].Scale, -1f), (stations[^1].S, stations[^1].Scale, 1f) })
            {
                if (scale <= 0)
                    continue;
                var hub = centre + axis * ((s - 0.5f) * length);
                for (int k = 0; k < n; k++)
                {
                    Vector3 a = Point(s, scale, k), b = Point(s, scale, (k + 1) % n);
                    Add(hub, a, b, axis * sign);
                    rims.Add((a, b));
                }
            }
        }

        /// <summary>A round tube bent along a circle (<see cref="ZoneSolid3D.BendM"/>), flat across at both ends: a ring about every 8 degrees of it.</summary>
        static void TessellateBend(Vector3 centre, Vector3 axis, Vector3 toCircle, float length, float radius, float from, float to,
            int contents, List<SolidTri> tris, List<(Vector3, Vector3)> rims, int segments)
        {
            float circle = toCircle.Length(), turn = length / circle;
            var inward = toCircle / circle;
            var side = Vector3.Cross(inward, axis);
            int rings = Math.Max(1, (int)MathF.Ceiling(turn * (to - from) / 0.14f * Math.Min(1f, segments / (float)RingSegments)));
            // The middle of the tube at a share of the way along, the way it runs there, and the way to the circle's middle.
            (Vector3 At, Vector3 Along, Vector3 In) Frame(float s)
            {
                float a = (s - 0.5f) * turn, c = MathF.Cos(a), n = MathF.Sin(a);
                var towards = inward * c - axis * n;
                return (centre + toCircle - towards * circle, axis * c + inward * n, towards);
            }
            Vector3 Point((Vector3 At, Vector3 Along, Vector3 In) f, int k)
            {
                float th = 2 * MathF.PI * k / segments;
                return f.At + (side * MathF.Cos(th) + f.In * MathF.Sin(th)) * radius;
            }
            void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                    return;
                normal = Vector3.Normalize(normal);
                tris.Add(new SolidTri(a, b, c, Vector3.Dot(normal, outward) < 0 ? -normal : normal, contents));
            }
            var last = Frame(from);
            for (int i = 1; i <= rings; i++)
            {
                var next = Frame(from + (to - from) * i / rings);
                for (int k = 0; k < segments; k++)
                {
                    Vector3 p00 = Point(last, k), p01 = Point(last, k + 1), p10 = Point(next, k), p11 = Point(next, k + 1);
                    var outward = (p00 + p01 + p10 + p11) / 4 - (last.At + next.At) / 2;
                    Add(p00, p01, p11, outward);
                    Add(p00, p11, p10, outward);
                }
                last = next;
            }
            foreach (var (end, sign) in new[] { (Frame(from), -1f), (Frame(to), 1f) })
                for (int k = 0; k < segments; k++)
                {
                    Vector3 a = Point(end, k), b = Point(end, k + 1);
                    Add(end.At, a, b, end.Along * sign);
                    rims.Add((a, b));
                }
        }

        /// <summary>
        /// A prism of its own section (<see cref="ZoneSolid3D.Section"/>: a bay's lozenge, a door's band) between <paramref name="from"/>
        /// and <paramref name="to"/> along its axis: a wall per side of the section, each facing out of it, and each end the section
        /// cut into triangles (it need not be convex).
        /// </summary>
        static void TessellateSection(Vector3 centre, Vector3 axis, Vector3 across, Vector3 up, float length, IReadOnlyList<Vec2d> section, float from, float to,
            int contents, List<SolidTri> tris, List<(Vector3, Vector3)> rims)
        {
            int n = section.Count;
            Vector3 Point(float s, int k) => centre + axis * ((s - 0.5f) * length) + across * (float)section[k].X + up * (float)section[k].Y;
            void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                    return;
                normal = Vector3.Normalize(normal);
                tris.Add(new SolidTri(a, b, c, Vector3.Dot(normal, outward) < 0 ? -normal : normal, contents));
            }
            for (int k = 0; k < n; k++)
            {
                int k1 = (k + 1) % n;
                // Counter-clockwise: out of the section is to the right of each side.
                float du = (float)(section[k1].X - section[k].X), dv = (float)(section[k1].Y - section[k].Y);
                var outward = across * dv - up * du;
                Vector3 p00 = Point(from, k), p01 = Point(from, k1), p10 = Point(to, k), p11 = Point(to, k1);
                Add(p00, p01, p11, outward);
                Add(p00, p11, p10, outward);
                rims.Add((p00, p01));
                rims.Add((p10, p11));
            }
            foreach (var (a, b, c) in EarClip(section))
            {
                Add(Point(from, a), Point(from, b), Point(from, c), -axis);
                Add(Point(to, a), Point(to, b), Point(to, c), axis);
            }
        }

        /// <summary>A simple counter-clockwise polygon cut into triangles (ear clipping), as index triples.</summary>
        internal static List<(int A, int B, int C)> EarClip(IReadOnlyList<Vec2d> polygon)
        {
            var result = new List<(int, int, int)>();
            var left = Enumerable.Range(0, polygon.Count).ToList();
            double Cross(Vec2d o, Vec2d a, Vec2d b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            int guard = polygon.Count * polygon.Count;
            while (left.Count > 3 && guard-- > 0)
            {
                bool cut = false;
                for (int i = 0; i < left.Count; i++)
                {
                    int ia = left[(i + left.Count - 1) % left.Count], ib = left[i], ic = left[(i + 1) % left.Count];
                    var a = polygon[ia];
                    var b = polygon[ib];
                    var c = polygon[ic];
                    if (Cross(a, b, c) <= 1e-12)
                        continue; // a reflex corner is no ear
                    bool inside = left.Any(j => j != ia && j != ib && j != ic
                                                && Cross(a, b, polygon[j]) >= 0 && Cross(b, c, polygon[j]) >= 0 && Cross(c, a, polygon[j]) >= 0);
                    if (inside)
                        continue;
                    result.Add((ia, ib, ic));
                    left.RemoveAt(i);
                    cut = true;
                    break;
                }
                if (!cut)
                    break;
            }
            if (left.Count == 3)
                result.Add((left[0], left[1], left[2]));
            return result;
        }

        /// <summary>Rings along a dish (<see cref="ZoneSolid3D.Dish"/>), vertex to rim.</summary>
        public const int DishRings = 6;

        /// <summary>
        /// A parabolic dish in a cylinder's box: its vertex at the aft end, its rim (<paramref name="halfW"/> by <paramref name="halfH"/>)
        /// at the fore end, the radius growing as the square root of the distance from the vertex. Two faces, so the bowl shows from
        /// in front and behind: the back, and the reflector a little in front of it (a twentieth of the length), joined at the rim.
        /// Only the part between <paramref name="from"/> and <paramref name="to"/> along the axis is drawn (a dish of two materials).
        /// </summary>
        static void TessellateDish(Vector3 centre, Vector3 axis, Vector3 across, Vector3 up, float length, float halfW, float halfH, float from, float to,
            int contents, List<SolidTri> tris, List<(Vector3, Vector3)> rims, int segments)
        {
            float skin = 0.05f;
            int rings = Math.Max(2, DishRings * segments / RingSegments);
            var aft = centre - axis * (length / 2);
            Vector3 Point(float s, int k, bool front)
            {
                // The reflector is the back moved forward along the axis by the skin, cut off at the rim.
                float along = front ? MathF.Min(1, s + skin) : s;
                float r = MathF.Sqrt(Math.Clamp(s, 0, 1));
                float th = 2 * MathF.PI * k / segments;
                return aft + axis * (along * length) + across * (MathF.Cos(th) * halfW * r) + up * (MathF.Sin(th) * halfH * r);
            }
            void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
            {
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f)
                    return;
                normal = Vector3.Normalize(normal);
                tris.Add(new SolidTri(a, b, c, Vector3.Dot(normal, outward) < 0 ? -normal : normal, contents));
            }
            for (int i = 0; i < rings; i++)
            {
                float s0 = from + (to - from) * i / rings, s1 = from + (to - from) * (i + 1) / rings;
                for (int k = 0; k < segments; k++)
                {
                    float th = 2 * MathF.PI * (k + 0.5f) / segments;
                    var radial = across * MathF.Cos(th) + up * MathF.Sin(th);
                    foreach (bool front in new[] { false, true })
                    {
                        // The back faces away from the axis and aft; the reflector toward the axis and fore.
                        var outward = front ? axis - radial : radial - axis;
                        Vector3 p00 = Point(s0, k, front), p01 = Point(s0, k + 1, front), p10 = Point(s1, k, front), p11 = Point(s1, k + 1, front);
                        Add(p00, p01, p11, outward);
                        Add(p00, p11, p10, outward);
                    }
                }
            }
            // The rim: the back's edge joined to the reflector's, and drawn as a line.
            for (int k = 0; k < segments; k++)
            {
                Vector3 b0 = Point(to, k, false), b1 = Point(to, k + 1, false), f0 = Point(to, k, true), f1 = Point(to, k + 1, true);
                float th = 2 * MathF.PI * (k + 0.5f) / segments;
                var radial = across * MathF.Cos(th) + up * MathF.Sin(th);
                Add(b0, b1, f1, radial + axis);
                Add(b0, f1, f0, radial + axis);
                rims.Add((f0, f1));
            }
        }

        /// <summary>Rings in each rounded end of a domed cylinder (<see cref="ZoneSolid3D.Domed"/>).</summary>
        public const int DomeRings = 6;

        /// <summary>Segments round a torus, and round its tube.</summary>
        public const int TorusSegments = 48, TorusTubeSegments = 12;

        /// <summary>
        /// A ring round <paramref name="axis"/> through <paramref name="centre"/>, its tube <paramref name="tube"/> in radius and its
        /// middle <paramref name="radius"/> from the axis, as triangles facing out of the tube.
        /// </summary>
        static void TessellateTorus(Vector3 centre, Vector3 axis, Vector3 across, Vector3 up, float tube, float radius, int contents, List<SolidTri> tris,
            int around, int roundTube)
        {
            Vector3 Point(int i, int j, out Vector3 middle)
            {
                float th = 2 * MathF.PI * i / around, ph = 2 * MathF.PI * j / roundTube;
                var outward = across * MathF.Cos(th) + up * MathF.Sin(th);
                middle = centre + outward * radius;
                return middle + outward * (tube * MathF.Cos(ph)) + axis * (tube * MathF.Sin(ph));
            }
            for (int i = 0; i < around; i++)
                for (int j = 0; j < roundTube; j++)
                {
                    var p00 = Point(i, j, out var m0);
                    var p01 = Point(i, j + 1, out _);
                    var p10 = Point(i + 1, j, out var m1);
                    var p11 = Point(i + 1, j + 1, out _);
                    var mid = (m0 + m1) / 2;
                    foreach (var (a, b, c) in new[] { (p00, p01, p11), (p00, p11, p10) })
                    {
                        var normal = Vector3.Cross(b - a, c - a);
                        if (normal.LengthSquared() < 1e-12f)
                            continue;
                        normal = Vector3.Normalize(normal);
                        tris.Add(new SolidTri(a, b, c, Vector3.Dot(normal, (a + b + c) / 3 - mid) < 0 ? -normal : normal, contents));
                    }
                }
        }

        /// <summary>Under this many sides round a part (the map's coarse model) a machined band has 16 sides round the ship, else at least 36.</summary>
        const int PartBandSegments = 8;

        /// <summary>
        /// A ring of its own section round <paramref name="axis"/> (a warp ring's machined band): <paramref name="section"/> is
        /// counter-clockwise, X out from the axis and Y along it, metres from the ring's middle circle, <paramref name="radius"/> from the
        /// axis. Each face looks out of its side of the section, so a groove's walls face into the groove.
        /// </summary>
        static void TessellateBand(Vector3 centre, Vector3 axis, Vector3 across, Vector3 up, float radius, IReadOnlyList<Vec2d> section, int contents,
            List<SolidTri> tris, int around)
        {
            for (int i = 0; i < around; i++)
            {
                float th0 = 2 * MathF.PI * i / around, th1 = 2 * MathF.PI * ((i + 1) % around) / around, mid = 2 * MathF.PI * (i + 0.5f) / around;
                Vector3 r0 = across * MathF.Cos(th0) + up * MathF.Sin(th0), r1 = across * MathF.Cos(th1) + up * MathF.Sin(th1);
                var outward = across * MathF.Cos(mid) + up * MathF.Sin(mid);
                for (int j = 0; j < section.Count; j++)
                {
                    Vec2d p = section[j], q = section[(j + 1) % section.Count];
                    var facing = outward * (float)(q.Y - p.Y) - axis * (float)(q.X - p.X);
                    Vector3 At(Vector3 r, Vec2d s) => centre + r * (radius + (float)s.X) + axis * (float)s.Y;
                    Vector3 p0 = At(r0, p), q0 = At(r0, q), p1 = At(r1, p), q1 = At(r1, q);
                    foreach (var (a, b, c) in new[] { (p0, q0, q1), (p0, q1, p1) })
                    {
                        var normal = Vector3.Cross(b - a, c - a);
                        if (normal.LengthSquared() < 1e-12f)
                            continue;
                        normal = Vector3.Normalize(normal);
                        tris.Add(new SolidTri(a, b, c, Vector3.Dot(normal, facing) < 0 ? -normal : normal, contents));
                    }
                }
            }
        }

        /// <summary>A bell's width share at <paramref name="t"/> (0 lip .. 1 inlet), straight between profile stations.</summary>
        static float BellWidth(List<(float T, float W)> profile, float t)
        {
            if (t <= profile[0].T)
                return profile[0].W;
            for (int i = 1; i < profile.Count; i++)
                if (t <= profile[i].T)
                {
                    var (t0, w0) = profile[i - 1];
                    var (t1, w1) = profile[i];
                    return t1 > t0 ? w0 + (w1 - w0) * (t - t0) / (t1 - t0) : w1;
                }
            return profile[^1].W;
        }

        static Vector3 V(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
    }
}

// Ported from DamageSim3D (src/DamageSim3D.Viewer/XRayRenderer.cs and OrbitCamera.cs at commit 46a0bce).
// DamageSim3D is free software: you can redistribute it and/or modify it under the terms of the GNU Lesser General Public
// License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version
// (see DamageSim3D's COPYING.LESSER, and COPYING for the GNU General Public License v3 it builds on). This port is part of
// Pulsar4X and is distributed under Pulsar4X's licence, the GNU General Public License version 3 or later.
// Changes from the original: it reads Pulsar's engine-neutral replay records (DamageReplay.Model, Shots, Modules, ray kinds)
// instead of DamageSim3D's types; module health at the playhead comes from the replay's frames; the geometry is built into
// lists first (Build) and drawn after (Draw), so it can be checked without ImGui; hull colouring by zone; no aim preview; a placed
// module is drawn as its own solids (contract 1.7.0, ReplayModule3D.Solids), not its box.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>Orbit camera around a target point; Z is up. A port of DamageSim3D's viewer camera.</summary>
    public sealed class XRayCamera
    {
        public Vector3 Target;
        public float Yaw = MathF.PI * 0.75f;   // radians around Z
        public float Pitch = 0.45f;            // radians above the XY plane
        public float Distance = 70f;
        public float FovDeg = 45f;

        Matrix4x4 _viewProj;
        Vector2 _vpMin, _vpSize;

        public Vector3 Eye => Target + Distance * new Vector3(MathF.Cos(Pitch) * MathF.Cos(Yaw), MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch));
        public Vector3 Forward => Vector3.Normalize(Target - Eye);
        public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitZ));
        public Vector3 Up => Vector3.Cross(Right, Forward);

        public void SetView(float yawDeg, float pitchDeg)
        {
            Yaw = yawDeg * MathF.PI / 180f;
            Pitch = pitchDeg * MathF.PI / 180f;
        }

        public void Orbit(float dx, float dy)
        {
            Yaw -= dx * 0.008f;
            Pitch = Math.Clamp(Pitch + dy * 0.008f, -1.5f, 1.5f);
        }

        public void Pan(float dx, float dy)
        {
            float k = Distance * 0.0015f;
            Target += (-Right * dx + Up * dy) * k;
        }

        public void Zoom(float wheel) => Distance = Math.Clamp(Distance * MathF.Pow(0.88f, wheel), 2f, 50000f);

        public void Update(Vector2 viewportMin, Vector2 viewportSize)
        {
            _vpMin = viewportMin;
            _vpSize = new Vector2(MathF.Max(viewportSize.X, 1), MathF.Max(viewportSize.Y, 1));
            var view = Matrix4x4.CreateLookAt(Eye, Target, MathF.Abs(MathF.Sin(Pitch)) > 0.999f ? Vector3.UnitX : Vector3.UnitZ);
            // A colony site is kilometres across: the far plane follows the camera out.
            var proj = Matrix4x4.CreatePerspectiveFieldOfView(FovDeg * MathF.PI / 180f, _vpSize.X / _vpSize.Y, MathF.Max(0.1f, Distance * 1e-4f), MathF.Max(5000f, Distance * 6f));
            _viewProj = view * proj;
        }

        /// <summary>World → screen. Returns false when the point is behind the camera. Depth grows with distance.</summary>
        public bool Project(Vector3 p, out Vector2 screen, out float depth)
        {
            var c = Vector4.Transform(new Vector4(p, 1f), _viewProj);
            depth = c.W;
            if (c.W < 0.1f)
            {
                screen = default;
                return false;
            }
            float x = c.X / c.W, y = c.Y / c.W;
            screen = new Vector2(_vpMin.X + (x * 0.5f + 0.5f) * _vpSize.X, _vpMin.Y + (1f - (y * 0.5f + 0.5f)) * _vpSize.Y);
            return true;
        }

        /// <summary>Looks at the middle of <paramref name="model"/> from the viewer's opening angle, far enough to see all of it.</summary>
        public void Frame(ReplayModel3D model)
        {
            var (min, max) = XRayRenderer.Bounds(model);
            Target = (min + max) * 0.5f;
            Distance = MathF.Max(MathF.Max((float)model.LengthM, (max - min).Length()) * 1.35f, 5f);
            SetView(135f, 25f);
        }
    }

    public enum XRayHullColour
    {
        /// <summary>RHA-equivalent thickness: blue (thin) → green → yellow → red (80 mm and up).</summary>
        Thickness,
        /// <summary>One colour per facing zone (bow, broadside, dorsal, ventral, stern).</summary>
        Zone,
        Plain,
    }

    public sealed class XRayOptions
    {
        public XRayHullColour HullColour = XRayHullColour.Thickness;
        public bool ShowBulkheads = true;
        public bool ShowCallouts = true;
        public bool ShowHullWire = true;
        public float HullAlpha = 0.10f;
        public float ModuleAlpha = 0.55f;
    }

    /// <summary>
    /// X-ray hit-camera render of an engine's 3D ship (<see cref="DamageReplay.Model"/>) and its shots, as painter-sorted
    /// triangles into an ImGui draw list (no GPU pipeline). <see cref="Build"/> works out every primitive for one frame (the
    /// triangles sorted far to near, then lines, dots and labels in drawing order); <see cref="Draw"/> puts them in a draw list.
    /// </summary>
    public sealed class XRayRenderer
    {
        public readonly record struct DrawTri(Vector2 A, Vector2 B, Vector2 C, float Depth, uint Col);

        public enum PrimKind
        {
            Line,
            Dot,
            Text,
        }

        /// <summary>A line (<see cref="A"/> to <see cref="B"/>, <see cref="Size"/> wide), a filled dot (at A, radius Size) or a label (at A).</summary>
        public readonly record struct DrawPrim(PrimKind Kind, Vector2 A, Vector2 B, float Size, uint Col, string? Text = null);

        readonly List<DrawTri> _tris = new(4096);
        readonly List<DrawPrim> _prims = new(1024);
        readonly List<Vector2> _labels = new();
        ReplayModel3D? _edgeModel;
        readonly List<(Vector3, Vector3)> _featureEdges = new();

        /// <summary>A triangle of a placed module's solid, world frame, with its outward normal and whether it is a contents block (and which).</summary>
        public readonly record struct SolidTri(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, int Contents);

        /// <summary>Segments round a round section, and rings along a sphere.</summary>
        public const int RingSegments = 16, SphereRings = 8;

        /// <summary>
        /// A module's solids, indexed: each corner once (<see cref="Points"/>), so a frame projects a corner once however many
        /// triangles share it; each triangle's corners, outward normal, centre, light and contents; the end rims as corner pairs.
        /// </summary>
        sealed class SolidMesh
        {
            public Vector3[] Points = Array.Empty<Vector3>();
            public (int A, int B, int C)[] Tris = Array.Empty<(int, int, int)>();
            public Vector3[] Normals = Array.Empty<Vector3>();
            public Vector3[] Centres = Array.Empty<Vector3>();
            public float[] Shades = Array.Empty<float>();
            public int[] Contents = Array.Empty<int>();
            public (int A, int B)[] Rims = Array.Empty<(int, int)>();
            /// <summary>A structural module's struts as lines end to end, so a strut a few centimetres thick still shows.</summary>
            public (Vector3 A, Vector3 B)[] Struts = Array.Empty<(Vector3, Vector3)>();
        }

        ReplayModel3D? _solidModel;
        readonly List<SolidMesh?> _solidMeshes = new();
        // One frame's projection of a mesh's corners (reused).
        Vector2[] _screen = Array.Empty<Vector2>();
        float[] _depth = Array.Empty<float>();
        bool[] _inFront = Array.Empty<bool>();
        static readonly Vector3 Light = Vector3.Normalize(new Vector3(0.3f, 0.4f, 0.85f));

        /// <summary>The last <see cref="Build"/>'s triangles, far to near.</summary>
        public IReadOnlyList<DrawTri> Triangles => _tris;

        /// <summary>The last <see cref="Build"/>'s lines, dots and labels, in drawing order (after the triangles).</summary>
        public IReadOnlyList<DrawPrim> Prims => _prims;

        /// <summary>ImGui's packed colour (IM_COL32: alpha in the top byte, red in the bottom).</summary>
        public static uint Rgba(float r, float g, float b, float a) =>
            ((uint)(Math.Clamp(a, 0, 1) * 255) << 24) | ((uint)(Math.Clamp(b, 0, 1) * 255) << 16) |
            ((uint)(Math.Clamp(g, 0, 1) * 255) << 8) | (uint)(Math.Clamp(r, 0, 1) * 255);

        static Vector3 V(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

        public static (Vector3 Min, Vector3 Max) Bounds(ReplayModel3D model)
        {
            // A part alone (the Component Designer's 3D view) has modules and no hull.
            if (model.Vertices.Count == 0 && model.Modules.Count == 0)
                return (Vector3.Zero, Vector3.Zero);
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var v in model.Vertices)
            {
                min = Vector3.Min(min, V(v));
                max = Vector3.Max(max, V(v));
            }
            foreach (var m in model.Modules)
            {
                min = Vector3.Min(min, V(m.Min));
                max = Vector3.Max(max, V(m.Max));
            }
            return (min, max);
        }

        public static Vector3 CategoryColour(string category) => category switch
        {
            "Reactor" => new(0.30f, 0.80f, 1.00f),
            "Engine" => new(0.62f, 0.48f, 1.00f),
            "FuelTank" => new(0.25f, 0.80f, 0.35f),
            "Magazine" => new(0.95f, 0.30f, 0.80f),
            "Bridge" => new(0.30f, 0.55f, 1.00f),
            "Sensor" => new(0.45f, 0.92f, 0.90f),
            "Weapon" => new(0.82f, 0.82f, 0.82f),
            "Cargo" => new(0.62f, 0.45f, 0.28f),
            // Structural supports: bright, as they are thin.
            "Structure" => new(1.00f, 0.62f, 0.15f),
            // A colony site's facility kinds (ColonyImpact.ReplayModel).
            "habitat" => new(0.95f, 0.95f, 0.85f),
            "mine" => new(0.70f, 0.55f, 0.35f),
            "fuel" => new(0.25f, 0.80f, 0.35f),
            "power" => new(0.30f, 0.80f, 1.00f),
            "storage" or "logistics" => new(0.62f, 0.45f, 0.28f),
            "industry" or "refinery" => new(0.82f, 0.82f, 0.82f),
            "admin" or "research" or "academy" => new(0.30f, 0.55f, 1.00f),
            "spaceport" or "launch" or "shipyard" => new(0.62f, 0.48f, 1.00f),
            "farm" => new(0.55f, 0.85f, 0.30f),
            _ => new(0.50f, 0.55f, 0.62f),
        };

        /// <summary>Intact → category colour; damaged → yellow → orange → red with remaining HP; destroyed → dark red.</summary>
        public static Vector3 DamageColour(string category, float healthFrac, bool destroyed)
        {
            if (destroyed)
                return new Vector3(0.28f, 0.04f, 0.04f);
            if (healthFrac >= 0.999f)
                return CategoryColour(category);
            var yellow = new Vector3(1f, 0.9f, 0.1f);
            var orange = new Vector3(1f, 0.55f, 0.05f);
            var red = new Vector3(0.9f, 0.12f, 0.08f);
            return healthFrac > 0.5f ? Vector3.Lerp(orange, yellow, (healthFrac - 0.5f) * 2f) : Vector3.Lerp(red, orange, healthFrac * 2f);
        }

        public static Vector3 ThicknessColour(float rhaMm)
        {
            float t = Math.Clamp(rhaMm / 80f, 0f, 1f);
            // blue (thin) → green → yellow → red (thick)
            if (t < 0.33f)
                return Vector3.Lerp(new(0.2f, 0.4f, 1f), new(0.2f, 0.9f, 0.4f), t / 0.33f);
            if (t < 0.66f)
                return Vector3.Lerp(new(0.2f, 0.9f, 0.4f), new(1f, 0.9f, 0.2f), (t - 0.33f) / 0.33f);
            return Vector3.Lerp(new(1f, 0.9f, 0.2f), new(1f, 0.25f, 0.15f), (t - 0.66f) / 0.34f);
        }

        public static Vector3 ZoneColour(string zone) => zone switch
        {
            "Bow" => new(1f, 0.45f, 0.35f),
            "Broadside" => new(0.35f, 0.6f, 1f),
            "Dorsal" => new(0.35f, 0.9f, 0.45f),
            "Ventral" => new(0.95f, 0.85f, 0.3f),
            "Stern" => new(0.75f, 0.45f, 1f),
            _ => new(0.55f, 0.65f, 0.78f),
        };

        /// <summary>
        /// Each module's health (0..1) at replay time <paramref name="t"/>, and how bright its hit flash is (1 just hit, 0 after
        /// <paramref name="flashWindow"/> s). It starts at the module's HP before the batch (<see cref="DamageReplay.Modules"/>;
        /// full when not sent) and follows the frames' health up to <paramref name="t"/>.
        /// </summary>
        public static Dictionary<string, (float Health, float Flash)> ModuleStateAt(DamageReplay replay, double t, double flashWindow)
        {
            var state = new Dictionary<string, (float Health, float Flash)>(StringComparer.Ordinal);
            foreach (var m in replay.Model?.Modules ?? Array.Empty<ReplayModule3D>())
                state[m.SlotId] = (1f, 0f);
            foreach (var s in replay.Modules ?? Array.Empty<ReplayModuleStatus>())
                state[s.SlotId] = (s.MaxHp > 0 ? (float)Math.Clamp(s.HpBefore / s.MaxHp, 0, 1) : 0f, 0f);
            foreach (var f in replay.Frames)
            {
                if (f.TimeS > t)
                    break;
                foreach (var (slot, health) in f.HealthBySlot)
                {
                    float before = state.TryGetValue(slot, out var was) ? was.Health : 1f;
                    float flash = was.Flash;
                    if (health < before && flashWindow > 0 && t - f.TimeS < flashWindow)
                        flash = MathF.Max(flash, (float)(1 - (t - f.TimeS) / flashWindow));
                    state[slot] = (health, flash);
                }
            }
            // The engine's last frame can come before its last change (a module it reports destroyed by fire or blast after it):
            // from the last frame on, each module is where the batch left it, so the last step agrees with "After".
            if (replay.Frames.Count > 0 && t >= replay.Frames[^1].TimeS)
                foreach (var s in replay.Modules ?? Array.Empty<ReplayModuleStatus>())
                    state[s.SlotId] = (s.MaxHp > 0 ? (float)Math.Clamp(s.HpAfter / s.MaxHp, 0, 1) : 0f, state[s.SlotId].Flash);
            return state;
        }

        /// <summary>The replay's span: the latest ray end, event or frame, s.</summary>
        public static double EndTime(DamageReplay replay)
        {
            double end = 0;
            foreach (var f in replay.Frames)
            {
                end = Math.Max(end, f.TimeS);
                foreach (var r in f.Rays ?? Array.Empty<ReplayRay>())
                    end = Math.Max(end, r.EndS ?? r.StartS ?? f.TimeS);
            }
            foreach (var s in replay.Shots ?? Array.Empty<ReplayShot>())
                end = Math.Max(end, s.StartS + s.DurationS);
            return end;
        }

        void EnsureEdges(ReplayModel3D model)
        {
            if (ReferenceEquals(_edgeModel, model))
                return;
            _edgeModel = model;
            _featureEdges.Clear();
            var faces = new Dictionary<(int, int), List<Vector3>>();
            foreach (var p in model.Plates)
            {
                if (p.Bulkhead)
                    continue;
                foreach (var (u, v) in new[] { (p.A, p.B), (p.B, p.C), (p.C, p.A) })
                {
                    var key = u < v ? (u, v) : (v, u);
                    if (!faces.TryGetValue(key, out var l))
                        faces[key] = l = new List<Vector3>();
                    l.Add(V(p.Normal));
                }
            }
            foreach (var (key, normals) in faces)
                if (normals.Count != 2 || Vector3.Dot(normals[0], normals[1]) < 0.999f)
                    _featureEdges.Add((V(model.Vertices[key.Item1]), V(model.Vertices[key.Item2])));
        }

        /// <summary>Each module's solids as triangles and end rims (null for a module drawn as its box), worked out once per model.</summary>
        void EnsureSolids(ReplayModel3D model)
        {
            if (ReferenceEquals(_solidModel, model))
                return;
            _solidModel = model;
            _solidMeshes.Clear();
            foreach (var m in model.Modules)
            {
                if (m.Solids is not { Count: > 0 } solids)
                {
                    _solidMeshes.Add(null);
                    continue;
                }
                var tris = new List<SolidTri>();
                var rims = new List<(Vector3, Vector3)>();
                int contents = 0;
                foreach (var s in solids)
                    Tessellate(s, s.IsContents ? ++contents : 0, tris, rims);
                var mesh = Index(tris, rims);
                if (m.Category == "Structure")
                    mesh.Struts = solids.Select(x =>
                    {
                        var axis = Vector3.Normalize(new Vector3((float)x.Solid.AxisM.X, (float)x.Solid.AxisM.Y, 0));
                        var half = axis * (float)(x.Solid.LengthM / 2);
                        return (V(x.Solid.CenterM) - half, V(x.Solid.CenterM) + half);
                    }).ToArray();
                _solidMeshes.Add(mesh);
            }
        }

        /// <summary>The triangles and rims of <see cref="Tessellate"/> as one indexed mesh: corners at the same place are one corner.</summary>
        static SolidMesh Index(List<SolidTri> tris, List<(Vector3, Vector3)> rims)
        {
            var points = new List<Vector3>();
            var at = new Dictionary<Vector3, int>();
            int Corner(Vector3 p)
            {
                if (!at.TryGetValue(p, out int i))
                {
                    at[p] = i = points.Count;
                    points.Add(p);
                }
                return i;
            }
            var mesh = new SolidMesh
            {
                Tris = new (int, int, int)[tris.Count],
                Normals = new Vector3[tris.Count],
                Centres = new Vector3[tris.Count],
                Shades = new float[tris.Count],
                Contents = new int[tris.Count],
                Rims = new (int, int)[rims.Count],
            };
            for (int i = 0; i < tris.Count; i++)
            {
                var t = tris[i];
                mesh.Tris[i] = (Corner(t.A), Corner(t.B), Corner(t.C));
                mesh.Normals[i] = t.Normal;
                mesh.Centres[i] = (t.A + t.B + t.C) / 3f;
                mesh.Shades[i] = 0.6f + 0.4f * MathF.Abs(Vector3.Dot(t.Normal, Light));
                mesh.Contents[i] = t.Contents;
            }
            for (int i = 0; i < rims.Count; i++)
                mesh.Rims[i] = (Corner(rims[i].Item1), Corner(rims[i].Item2));
            mesh.Points = points.ToArray();
            return mesh;
        }

        /// <summary>Projects every corner of <paramref name="mesh"/> once into the frame's scratch arrays.</summary>
        void Project(XRayCamera cam, SolidMesh mesh)
        {
            int n = mesh.Points.Length;
            if (_screen.Length < n)
            {
                _screen = new Vector2[n];
                _depth = new float[n];
                _inFront = new bool[n];
            }
            for (int i = 0; i < n; i++)
                _inFront[i] = cam.Project(mesh.Points[i], out _screen[i], out _depth[i]);
        }

        /// <summary>
        /// One solid (<see cref="ZoneSolid3D"/>, the part between its span's cuts) as triangles with outward normals, and the rims
        /// of its two ends as lines. A Column is a box (an elliptic prism when <see cref="ZoneSolid3D.Elliptic"/>), a Cylinder a
        /// prism of <see cref="RingSegments"/> sides (with <see cref="DomeRings"/> rings in each rounded end when domed), a Sphere <see cref="SphereRings"/> rings, a Bell a ring at each profile
        /// station. A hollow is not drawn: the X-ray sees the outside, and a tank's contents are solids of their own.
        /// </summary>
        public static void Tessellate(ReplaySolid3D solid, int contents, List<SolidTri> tris, List<(Vector3, Vector3)> rims)
        {
            var z = solid.Solid;
            var centre = V(z.CenterM);
            var axis = new Vector3((float)z.AxisM.X, (float)z.AxisM.Y, 0);
            axis = axis.LengthSquared() > 0 ? Vector3.Normalize(axis) : Vector3.UnitX;
            var across = new Vector3(-axis.Y, axis.X, 0);
            float length = (float)z.LengthM, halfW = (float)z.WidthM / 2, halfH = (float)z.HeightM / 2;
            float from = (float)Math.Clamp(solid.SpanFrom, 0, 1), to = (float)Math.Clamp(solid.SpanTo, from, 1);
            if (z.Form == SolidForm.Torus)
            {
                TessellateTorus(centre, axis, across, length / 2, halfW - length / 2, contents, tris);
                return;
            }

            // Stations along the axis (0 aft end .. 1 fore end) and the section's scale there.
            var stations = new List<(float S, float Scale)>();
            if (z.Form == SolidForm.Sphere)
            {
                for (int k = 0; k <= SphereRings; k++)
                {
                    float s = from + (to - from) * k / SphereRings, u = 2 * s - 1;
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
                for (int k = 0; k < DomeRings; k++)
                    foreach (float s in new[] { depth * k / DomeRings, 1 - depth * (DomeRings - k) / DomeRings })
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
            int n = box ? 4 : RingSegments;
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
                return centre + axis * ((s - 0.5f) * length) + across * (a * halfW * scale) + Vector3.UnitZ * (b * halfH * scale);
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

        /// <summary>Rings in each rounded end of a domed cylinder (<see cref="ZoneSolid3D.Domed"/>).</summary>
        public const int DomeRings = 6;

        /// <summary>Segments round a torus, and round its tube.</summary>
        public const int TorusSegments = 48, TorusTubeSegments = 12;

        /// <summary>
        /// A ring round <paramref name="axis"/> through <paramref name="centre"/>, its tube <paramref name="tube"/> in radius and its
        /// middle <paramref name="radius"/> from the axis, as triangles facing out of the tube.
        /// </summary>
        static void TessellateTorus(Vector3 centre, Vector3 axis, Vector3 across, float tube, float radius, int contents, List<SolidTri> tris)
        {
            var up = Vector3.Cross(axis, across);
            Vector3 Point(int i, int j, out Vector3 middle)
            {
                float th = 2 * MathF.PI * i / TorusSegments, ph = 2 * MathF.PI * j / TorusTubeSegments;
                var outward = across * MathF.Cos(th) + up * MathF.Sin(th);
                middle = centre + outward * radius;
                return middle + outward * (tube * MathF.Cos(ph)) + axis * (tube * MathF.Sin(ph));
            }
            for (int i = 0; i < TorusSegments; i++)
                for (int j = 0; j < TorusTubeSegments; j++)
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

        /// <summary>A contents block's colour: the module's category colour, its first block paler, its second towards blue (a bipropellant tank's fuel and oxidiser).</summary>
        public static Vector3 ContentsColour(Vector3 category, int contents) =>
            contents % 2 == 1 ? Vector3.Lerp(category, Vector3.One, 0.35f) : Vector3.Lerp(category, new Vector3(0.3f, 0.6f, 1f), 0.65f);

        /// <summary>Feature edges of the hull (creases and open edges), worked out once per model.</summary>
        public IReadOnlyList<(Vector3 A, Vector3 B)> FeatureEdges(ReplayModel3D model)
        {
            EnsureEdges(model);
            return _featureEdges;
        }

        /// <summary>
        /// Works out one frame of <paramref name="replay"/> (which must have a <see cref="DamageReplay.Model"/>) at replay time
        /// <paramref name="t"/> for the camera <paramref name="cam"/> (already <see cref="XRayCamera.Update"/>d): hull plates,
        /// module boxes coloured by health at <paramref name="t"/>, the wireframes, the rays up to <paramref name="t"/> and the
        /// events that have happened.
        /// </summary>
        public void Build(XRayCamera cam, DamageReplay replay, double t, XRayOptions opt)
        {
            _tris.Clear();
            _prims.Clear();
            _labels.Clear();
            var model = replay.Model;
            if (model == null)
                return;
            EnsureEdges(model);
            EnsureSolids(model);
            var eye = cam.Eye;
            double end = EndTime(replay);
            var modules = ModuleStateAt(replay, t, Math.Max(end * 0.15, 1e-5));
            var light = Light;

            // ---- hull plates ----
            foreach (var p in model.Plates)
            {
                if (p.Bulkhead && !opt.ShowBulkheads)
                    continue;
                Vector3 a3 = V(model.Vertices[p.A]), b3 = V(model.Vertices[p.B]), c3 = V(model.Vertices[p.C]);
                if (!cam.Project(a3, out var a, out float da) || !cam.Project(b3, out var b, out float db) || !cam.Project(c3, out var c, out float dc))
                    continue;
                var normal = V(p.Normal);
                bool front = Vector3.Dot(normal, eye - (a3 + b3 + c3) / 3f) > 0f;
                Vector3 col = p.Bulkhead ? new Vector3(0.75f, 0.75f, 0.8f)
                    : opt.HullColour switch
                    {
                        XRayHullColour.Thickness => ThicknessColour((float)p.RhaMm),
                        XRayHullColour.Zone => ZoneColour(p.Zone),
                        _ => new Vector3(0.55f, 0.65f, 0.78f),
                    };
                float alpha = p.Bulkhead ? opt.HullAlpha * 0.6f : front ? opt.HullAlpha : opt.HullAlpha * 0.5f;
                if (!p.Bulkhead && p.Hits > 0)
                {
                    col = Vector3.Lerp(col, new Vector3(1f, 0.3f, 0.1f), 0.5f);
                    alpha = MathF.Max(alpha, 0.25f);
                }
                // simple lambert so facets read as 3D
                float shade = 0.65f + 0.35f * MathF.Abs(Vector3.Dot(normal, light));
                _tris.Add(new DrawTri(a, b, c, (da + db + dc) / 3f, Rgba(col.X * shade, col.Y * shade, col.Z * shade, alpha)));
            }

            // ---- modules (camera-facing faces only) ----
            Span<Vector3> corners = stackalloc Vector3[8];
            Span<Vector2> sc = stackalloc Vector2[8];
            Span<float> sd = stackalloc float[8];
            var edgeColours = new uint[model.Modules.Count];
            for (int i = 0; i < model.Modules.Count; i++)
            {
                var m = model.Modules[i];
                var (health, flash) = modules.TryGetValue(m.SlotId, out var st) ? st : (1f, 0f);
                bool destroyed = health <= 0f;
                var col = DamageColour(m.Category, health, destroyed);
                edgeColours[i] = Rgba(col.X, col.Y, col.Z, 0.9f);
                if (flash > 0f)
                    col = Vector3.Lerp(col, new Vector3(1f, 1f, 0.75f), flash);
                float alpha = destroyed ? 0.8f : opt.ModuleAlpha + (health < 0.999f ? 0.15f : 0f);
                if (_solidMeshes[i] is { } mesh)
                {
                    // A placed module: its own solids, camera-facing triangles only; contents blocks in their own colour.
                    Project(cam, mesh);
                    var contentsBase = health < 0.999f ? col : CategoryColour(m.Category);
                    for (int k = 0; k < mesh.Tris.Length; k++)
                    {
                        if (Vector3.Dot(mesh.Normals[k], eye - mesh.Centres[k]) <= 0f)
                            continue;
                        var (ia, ib, ic) = mesh.Tris[k];
                        if (!_inFront[ia] || !_inFront[ib] || !_inFront[ic])
                            continue;
                        var tc = mesh.Contents[k] > 0 && !destroyed ? ContentsColour(contentsBase, mesh.Contents[k]) : col;
                        float sh = mesh.Shades[k];
                        _tris.Add(new DrawTri(_screen[ia], _screen[ib], _screen[ic], (_depth[ia] + _depth[ib] + _depth[ic]) / 3f,
                            Rgba(tc.X * sh, tc.Y * sh, tc.Z * sh, alpha)));
                    }
                    continue;
                }
                Corners(m, corners);
                bool ok = true;
                for (int k = 0; k < 8; k++)
                    ok &= cam.Project(corners[k], out sc[k], out sd[k]);
                if (!ok)
                    continue;
                AddFace(corners, sc, sd, 0, 2, 6, 4, -Vector3.UnitX, eye, col, alpha, light);
                AddFace(corners, sc, sd, 1, 5, 7, 3, Vector3.UnitX, eye, col, alpha, light);
                AddFace(corners, sc, sd, 0, 4, 5, 1, -Vector3.UnitY, eye, col, alpha, light);
                AddFace(corners, sc, sd, 2, 3, 7, 6, Vector3.UnitY, eye, col, alpha, light);
                AddFace(corners, sc, sd, 0, 1, 3, 2, -Vector3.UnitZ, eye, col, alpha, light);
                AddFace(corners, sc, sd, 4, 6, 7, 5, Vector3.UnitZ, eye, col, alpha, light);
            }

            SortFarToNear();

            // ---- wireframes ----
            if (opt.ShowHullWire)
            {
                uint wc = Rgba(0.75f, 0.85f, 1f, 0.35f);
                foreach (var (a3, b3) in _featureEdges)
                    Line(cam, a3, b3, wc, 1f);
            }
            ReadOnlySpan<(int, int)> edges = [(0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)];
            for (int i = 0; i < model.Modules.Count; i++)
            {
                if (_solidMeshes[i] is { } mesh)
                {
                    foreach (var (a3, b3) in mesh.Rims)
                        Line(cam, mesh.Points[a3], mesh.Points[b3], edgeColours[i], 1f);
                    foreach (var (a3, b3) in mesh.Struts)
                        Line(cam, a3, b3, edgeColours[i], 2.5f);
                    continue;
                }
                Corners(model.Modules[i], corners);
                foreach (var (u, v) in edges)
                    Line(cam, corners[u], corners[v], edgeColours[i], 1f);
            }

            // ---- replay: rays up to t, then the events that have happened ----
            foreach (var f in replay.Frames)
            {
                foreach (var r in f.Rays ?? Array.Empty<ReplayRay>())
                {
                    double t0 = r.StartS ?? f.TimeS, t1 = r.EndS ?? t0;
                    if (t0 > t)
                        continue;
                    float k = t1 > t0 ? (float)Math.Clamp((t - t0) / (t1 - t0), 0, 1) : 1f;
                    var start = V(r.OriginM);
                    var tip = Vector3.Lerp(start, V(r.EndM), k);
                    var (col, w) = RayStyle(r.Kind);
                    Line(cam, start, tip, col, w);
                    if (k < 1f && cam.Project(tip, out var head, out _))
                        _prims.Add(new DrawPrim(PrimKind.Dot, head, default, r.Kind is "shell" or "ricochet" ? 4f : 2f, Rgba(1f, 1f, 0.9f, 1f)));
                }
            }
            foreach (var shot in replay.Shots ?? Array.Empty<ReplayShot>())
            {
                double dur = Math.Max(shot.DurationS, 1e-4);
                foreach (var e in shot.Events)
                {
                    if (e.TimeS > t || !cam.Project(V(e.PositionM), out var p, out _))
                        continue;
                    float age = (float)((t - e.TimeS) / dur);
                    if (age < 0.12f)
                    {
                        float k = age / 0.12f;
                        float rad = e.Kind is "AmmoDetonation" or "ApheBurst" or "HeBlast" ? 10f + 40f * k : 6f + 18f * k;
                        _prims.Add(new DrawPrim(PrimKind.Dot, p, default, rad, Rgba(1f, 0.85f, 0.4f, 0.7f * (1f - k))));
                    }
                    _prims.Add(new DrawPrim(PrimKind.Dot, p, default, 3f, EventColour(e.Kind)));
                    if (!opt.ShowCallouts)
                        continue;
                    string label = Callout(e);
                    if (label.Length == 0)
                        continue;
                    var tp = p + new Vector2(8, -16);
                    // Stack callouts that would land on top of each other.
                    for (int guard = 0; guard < 12 && _labels.Exists(l => MathF.Abs(l.Y - tp.Y) < 14f && MathF.Abs(l.X - tp.X) < 120f); guard++)
                        tp.Y += 15f;
                    _labels.Add(tp);
                    // Pushed down to clear another: a thin line back to its point.
                    if (tp.Y > p.Y - 16f + 1f)
                        _prims.Add(new DrawPrim(PrimKind.Line, p, tp + new Vector2(0, 7), 1f, EventColour(e.Kind) & 0x80FFFFFFu));
                    _prims.Add(new DrawPrim(PrimKind.Text, tp + new Vector2(1, 1), default, 0, Rgba(0, 0, 0, 0.9f), label));
                    _prims.Add(new DrawPrim(PrimKind.Text, tp, default, 0, EventColour(e.Kind), label));
                }
            }
        }

        ulong[] _sortKeys = Array.Empty<ulong>();
        DrawTri[] _sortTris = Array.Empty<DrawTri>();

        /// <summary>
        /// Painter's order: farthest first, and equal depths keep their build order. Each triangle's key is its depth's bits made to
        /// sort far first, then its build index, so a plain array sort of the keys gives the order (a LINQ sort was most of a frame).
        /// </summary>
        void SortFarToNear()
        {
            int n = _tris.Count;
            if (_sortKeys.Length < n)
            {
                _sortKeys = new ulong[n];
                _sortTris = new DrawTri[n];
            }
            for (int i = 0; i < n; i++)
            {
                // A float's bits as an unsigned number that grows with the float (sign bit set for positives, all flipped for
                // negatives), then flipped again so the farthest comes first.
                uint bits = BitConverter.SingleToUInt32Bits(_tris[i].Depth);
                bits = (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
                _sortKeys[i] = ((ulong)~bits << 32) | (uint)i;
                _sortTris[i] = _tris[i];
            }
            Array.Sort(_sortKeys, _sortTris, 0, n);
            _tris.Clear();
            _tris.AddRange(new ArraySegment<DrawTri>(_sortTris, 0, n));
        }

        /// <summary>Puts the last <see cref="Build"/> into <paramref name="dl"/>.</summary>
        public void Draw(ImDrawListPtr dl)
        {
            foreach (var t in _tris)
                dl.AddTriangleFilled(t.A, t.B, t.C, t.Col);
            foreach (var p in _prims)
            {
                switch (p.Kind)
                {
                    case PrimKind.Line:
                        dl.AddLine(p.A, p.B, p.Col, p.Size);
                        break;
                    case PrimKind.Dot:
                        dl.AddCircleFilled(p.A, p.Size, p.Col, p.Size > 5 ? 24 : 0);
                        break;
                    case PrimKind.Text:
                        dl.AddText(p.A, p.Col, p.Text);
                        break;
                }
            }
        }

        static void Corners(ReplayModule3D m, Span<Vector3> corners)
        {
            Vector3 min = V(m.Min), max = V(m.Max);
            for (int k = 0; k < 8; k++)
                corners[k] = new Vector3((k & 1) == 0 ? min.X : max.X, (k & 2) == 0 ? min.Y : max.Y, (k & 4) == 0 ? min.Z : max.Z);
        }

        void AddFace(ReadOnlySpan<Vector3> corners, ReadOnlySpan<Vector2> sc, ReadOnlySpan<float> sd, int i0, int i1, int i2, int i3,
            Vector3 n, Vector3 eye, Vector3 col, float alpha, Vector3 light)
        {
            var fc = (corners[i0] + corners[i2]) * 0.5f;
            if (Vector3.Dot(n, eye - fc) <= 0f)
                return;
            float sh = 0.6f + 0.4f * MathF.Abs(Vector3.Dot(n, light));
            uint c = Rgba(col.X * sh, col.Y * sh, col.Z * sh, alpha);
            float d = (sd[i0] + sd[i1] + sd[i2] + sd[i3]) * 0.25f;
            _tris.Add(new DrawTri(sc[i0], sc[i1], sc[i2], d, c));
            _tris.Add(new DrawTri(sc[i0], sc[i2], sc[i3], d, c));
        }

        void Line(XRayCamera cam, Vector3 a, Vector3 b, uint col, float w)
        {
            if (cam.Project(a, out var sa, out _) && cam.Project(b, out var sb, out _))
                _prims.Add(new DrawPrim(PrimKind.Line, sa, sb, w, col));
        }

        /// <summary>A ray's colour and width by its kind (<see cref="ReplayRay.Kind"/>, DamageSim3D's words).</summary>
        public static (uint Col, float Width) RayStyle(string? kind) => kind switch
        {
            "shell" => (Rgba(1f, 0.95f, 0.6f, 1f), 3f),
            "ricochet" => (Rgba(0.3f, 0.95f, 1f, 1f), 2.5f),
            "spall" => (Rgba(1f, 0.6f, 0.15f, 0.9f), 1.4f),
            "fragment" => (Rgba(1f, 0.3f, 0.1f, 0.85f), 1.3f),
            "jet" => (Rgba(0.6f, 0.85f, 1f, 1f), 4f),
            "hesh-spall" => (Rgba(1f, 0.45f, 0.6f, 0.9f), 1.4f),
            "he-fragment" => (Rgba(1f, 0.8f, 0.3f, 0.7f), 1.2f),
            "debris" => (Rgba(0.85f, 0.5f, 1f, 0.85f), 1.3f),
            _ => (Rgba(1f, 0.15f, 0.05f, 0.9f), 2f),
        };

        public static uint EventColour(string kind) => kind switch
        {
            "Perforation" or "Exit" => Rgba(0.4f, 1f, 0.4f, 1f),
            "Ricochet" => Rgba(0.3f, 0.95f, 1f, 1f),
            "NonPenetration" or "Shatter" => Rgba(1f, 0.35f, 0.3f, 1f),
            "AmmoDetonation" or "ReactorBreach" => Rgba(1f, 0.2f, 0.1f, 1f),
            "FuelFire" or "MetalFire" => Rgba(1f, 0.55f, 0.1f, 1f),
            "ContentsLost" => Rgba(0.55f, 0.8f, 1f, 1f),
            "DebrisCloud" => Rgba(0.85f, 0.5f, 1f, 1f),
            _ => Rgba(1f, 0.9f, 0.5f, 1f),
        };

        public static string Callout(ReplayShotEvent e) => e.Kind switch
        {
            "Perforation" => FormattableString.Invariant($"PEN {e.EffectiveMm:F0}mm @{e.AngleDeg:F0}°"),
            "Exit" => "EXIT",
            "Ricochet" => FormattableString.Invariant($"RICOCHET @{e.AngleDeg:F0}°"),
            "NonPenetration" => FormattableString.Invariant($"NO PEN {e.EffectiveMm:F0} > {e.PenetrationMm:F0}mm"),
            "Shatter" => "SHATTERED",
            "FuseArmed" => "FUSE ARMED",
            "ApheBurst" => "APHE BURST",
            "HeatJet" => FormattableString.Invariant($"JET {e.PenetrationMm:F0}mm"),
            "HeshSpall" => e.Penetrated ? "HESH SCAB SPALL" : "HESH DEFEATED",
            "HeBlast" => e.Penetrated ? "HE BREACH" : "HE BLAST",
            "AmmoDetonation" => "AMMO RACK DETONATION!",
            "FuelFire" => "FIRE",
            "FuelLeak" => "FUEL LEAK",
            "MetalFire" => "METAL FIRE",
            "ContentsLost" => e.Note != null ? "LOST " + e.Note : "CONTENTS LOST",
            "ReactorBreach" => "REACTOR BREACH",
            "ShellStopped" => "STOPPED",
            "DebrisCloud" => FormattableString.Invariant($"DEBRIS CLOUD {e.VelocityBeforeMs / 1000:F1} km/s"),
            "PlateFractured" => "PLATE CRACKED",
            "Impact" => e.Note ?? "IMPACT",
            _ => "",
        };
    }
}

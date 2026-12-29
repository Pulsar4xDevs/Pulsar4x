// Ported from DamageSim3D (src/DamageSim3D.Viewer/XRayRenderer.cs and OrbitCamera.cs at commit 46a0bce).
// DamageSim3D is free software: you can redistribute it and/or modify it under the terms of the GNU Lesser General Public
// License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version
// (see DamageSim3D's COPYING.LESSER, and COPYING for the GNU General Public License v3 it builds on). This port is part of
// Pulsar4X and is distributed under Pulsar4X's licence, the GNU General Public License version 3 or later.
// Changes from the original: it reads Pulsar's engine-neutral replay records (DamageReplay.Model, Shots, Modules, ray kinds)
// instead of DamageSim3D's types; module health at the playhead comes from the replay's frames; the geometry is built into
// lists first (Build) and drawn after (Draw), so it can be checked without ImGui; hull colouring by zone; no aim preview; a placed
// module is drawn as its own solids (contract 1.7.0, ReplayModule3D.Solids), not its box, or as a figure the caller has (ModuleMesh).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Damage;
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

        /// <summary>
        /// For a model that lies on its back along X, as a person does in a damage scene: its X is up in the picture and its Z ahead.
        /// <see cref="Target"/> and <see cref="Eye"/> stay in the model's frame.
        /// </summary>
        public bool Standing;
        /// <summary>The nearest that <see cref="Zoom"/> goes, metres.</summary>
        public float NearestM = 2f;

        /// <summary>From the model's frame to that of the picture, and back.</summary>
        Vector3 Upright(Vector3 v) => Standing ? new Vector3(v.Z, v.Y, v.X) : v;

        Vector3 ToEye => new(MathF.Cos(Pitch) * MathF.Cos(Yaw), MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch));
        public Vector3 Eye => Target + Distance * Upright(ToEye);
        /// <summary>The way the camera looks, and the picture's right and up, in the model's frame.</summary>
        public Vector3 Forward => Upright(-ToEye);
        public Vector3 Right => Upright(PictureRight);
        public Vector3 Up => Upright(PictureUp);
        // The picture's own directions, with up at Z.
        Vector3 PictureRight => Vector3.Normalize(Vector3.Cross(-ToEye, Vector3.UnitZ));
        Vector3 PictureUp => Vector3.Cross(PictureRight, -ToEye);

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

        public void Zoom(float wheel) => Distance = Math.Clamp(Distance * MathF.Pow(0.88f, wheel), NearestM, 50000f);

        public void Update(Vector2 viewportMin, Vector2 viewportSize)
        {
            _vpMin = viewportMin;
            _vpSize = new Vector2(MathF.Max(viewportSize.X, 1), MathF.Max(viewportSize.Y, 1));
            var view = Matrix4x4.CreateLookAt(Upright(Eye), Upright(Target),MathF.Abs(MathF.Sin(Pitch)) > 0.999f ? Vector3.UnitX : Vector3.UnitZ);
            // A colony site is kilometres across: the far plane follows the camera out.
            var proj = Matrix4x4.CreatePerspectiveFieldOfView(FovDeg * MathF.PI / 180f, _vpSize.X / _vpSize.Y, MathF.Max(0.1f, Distance * 1e-4f), MathF.Max(5000f, Distance * 6f));
            _viewProj = view * proj;
        }

        /// <summary>Whether a screen point is in the view, as of the last <see cref="Update"/>.</summary>
        public bool Contains(Vector2 screen) => screen.X >= _vpMin.X && screen.Y >= _vpMin.Y && screen.X < _vpMin.X + _vpSize.X && screen.Y < _vpMin.Y + _vpSize.Y;

        /// <summary>World → screen. Returns false when the point is behind the camera. Depth grows with distance.</summary>
        public bool Project(Vector3 p, out Vector2 screen, out float depth)
        {
            var c = Vector4.Transform(new Vector4(Upright(p), 1f), _viewProj);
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

        /// <summary>Screen → world: the unit direction from <see cref="Eye"/> through a screen point, as of the last <see cref="Update"/>.</summary>
        public Vector3 RayThrough(Vector2 screen)
        {
            float tan = MathF.Tan(FovDeg * MathF.PI / 360f);
            float x = ((screen.X - _vpMin.X) / _vpSize.X * 2f - 1f) * tan * _vpSize.X / _vpSize.Y;
            float y = (1f - (screen.Y - _vpMin.Y) / _vpSize.Y * 2f) * tan;
            return Vector3.Normalize(Forward + Right * x + Up * y);
        }

        /// <summary>Looks at the middle of <paramref name="model"/> from the viewer's opening angle, far enough to see all of it.</summary>
        public void Frame(ReplayModel3D model)
        {
            var (min, max) = XRayRenderer.Bounds(model);
            Target = (min + max) * 0.5f;
            Distance = MathF.Max(MathF.Max((float)model.LengthM, (max - min).Length()) * 1.35f, 2.5f);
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
        /// <summary>For the hull sections of a ship put together from them, which its parts are seen through. Null: as the other parts.</summary>
        public float? SectionAlpha;
        /// <summary>Plumes job: how hard the engines fire, share of full thrust; above 0 a plume leaves each engine nozzle
        /// (<see cref="EngineNozzles"/>), as long and bright as the thrust (<see cref="Pulsar4X.Client.Rendering.EnginePlume"/>). 0: none.</summary>
        public float EngineThrottle;
        /// <summary>Shuttle job: cargo shuttles to draw with the model (<see cref="Pulsar4X.Client.Rendering.CargoShuttle"/>), in its
        /// frame; null: none.</summary>
        public Pulsar4X.Api.Mesh3D? Shuttles;
        /// <summary>A plate's colour by its place in the model's list, instead of <see cref="HullColour"/>'s; null: none.</summary>
        public Func<int, Vector3>? PlateColour;
        /// <summary>A module's own colour by its slot, instead of that of its category; null, or null for a slot: none.</summary>
        public Func<string, Vector3?>? ModuleColour;
        /// <summary>
        /// The triangles that a module is drawn as instead of its solids or box, each in its own colour while it is whole, by its slot; none at all for one
        /// that is not to be drawn. Null, or null for a slot: as the model has it. Asked once for a model.
        /// </summary>
        public Func<string, IReadOnlyList<XRayRenderer.ModuleTri>?>? ModuleMesh;
        /// <summary>Which plates, by their place in the model's list, are left out; null: none.</summary>
        public Func<int, bool>? PlateHidden;
        /// <summary>
        /// A cutaway: the hull on the far side of this plane, where its normal points, is not drawn, and each plate that it cuts shows its
        /// true thickness there (<see cref="SectionColour"/>). The modules stay whole. Null: nothing cut.
        /// </summary>
        public Plane? Cut;
        /// <summary>The colour of a cut plate's section, by its place in the model's list; null: white.</summary>
        public Func<int, Vector3>? SectionColour;
        /// <summary>How strong the lines are that show the hull that <see cref="Cut"/> takes away, see-through; 0: it is not shown at all.</summary>
        public float CutAwayAlpha;
    }

    /// <summary>
    /// X-ray hit-camera render of an engine's 3D ship (<see cref="DamageReplay.Model"/>) and its shots, as painter-sorted
    /// triangles into an ImGui draw list (no GPU pipeline). <see cref="Build"/> works out every primitive for one frame (the
    /// triangles sorted far to near, then lines, dots and labels in drawing order); <see cref="Draw"/> puts them in a draw list.
    /// </summary>
    public sealed class XRayRenderer
    {
        /// <summary>A filled triangle: its screen corners, its mean depth (the painter's sort key), colour and each corner's depth.</summary>
        public readonly record struct DrawTri(Vector2 A, Vector2 B, Vector2 C, float Depth, uint Col, float DA = 0, float DB = 0, float DC = 0);

        /// <summary>
        /// A line on the model (a hull crease, a solid's rim, a strut, a box edge): its screen ends, each end's depth, width and colour.
        /// Sorted with the triangles by depth, so a surface in front hides it. One that is <paramref name="Over"/> comes after all of them
        /// and is hidden by its depth alone: a long line in front of small parts would else be painted over by those nearer than its middle.
        /// </summary>
        public readonly record struct DrawEdge(Vector2 A, Vector2 B, float DA, float DB, float Width, uint Col, bool Over = false)
        {
            public float Depth => Over ? 0 : (DA + DB) * 0.5f;
        }

        public enum PrimKind
        {
            Line,
            Dot,
            Text,
        }

        /// <summary>A line (<see cref="A"/> to <see cref="B"/>, <see cref="Size"/> wide), a filled dot (at A, radius Size) or a label (at A).</summary>
        public readonly record struct DrawPrim(PrimKind Kind, Vector2 A, Vector2 B, float Size, uint Col, string? Text = null);

        /// <summary>A triangle of a module with a figure of its own (<see cref="XRayOptions.ModuleMesh"/>), in the frame of the model.</summary>
        public readonly record struct ModuleTri(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, Vector3 Colour);

        readonly List<DrawTri> _tris = new(4096);
        readonly List<DrawPrim> _prims = new(1024);
        readonly List<DrawEdge> _edges = new(4096);
        readonly List<Vector2> _labels = new();
        ReplayModel3D? _edgeModel;
        readonly List<(Vector3, Vector3)> _featureEdges = new();
        /// <summary>Which of <see cref="_featureEdges"/> are of the outermost layer: the layers under it would only double its lines.</summary>
        readonly List<bool> _outerEdges = new();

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
            /// <summary>Of a module with a figure of its own: the colour of each triangle.</summary>
            public Vector3[]? Colours;
            /// <summary>Of a ship part with a figure (<see cref="ShipPartFigures"/>): what each triangle is made of.</summary>
            public ShipPartPaint[]? Paints;
            public (int A, int B)[] Rims = Array.Empty<(int, int)>();
            /// <summary>The (up to) two triangles each rim edge borders, -1 for none: a rim between two faces turned away is hidden.</summary>
            public (int A, int B)[] RimFaces = Array.Empty<(int, int)>();
            /// <summary>A structural module's struts as lines end to end, so a strut a few centimetres thick still shows.</summary>
            public (Vector3 A, Vector3 B)[] Struts = Array.Empty<(Vector3, Vector3)>();
        }

        ReplayModel3D? _solidModel;
        readonly List<SolidMesh?> _solidMeshes = new();
        // Scratch of EnsureSolids and Index, kept because a design that is dragged about is a new model in every frame.
        readonly List<SolidMeshes.SolidTri> _figureTris = new();
        readonly List<ReplaySolid3D> _besideFigure = new();
        readonly List<ShipPartPaint> _besidePaints = new();
        readonly List<Vector3> _indexPoints = new();
        readonly Dictionary<Vector3, int> _indexAt = new();
        /// <summary>The line along a cut (<see cref="XRayOptions.CutAwayAlpha"/>): that of the hull's wire, but strong.</summary>
        internal static readonly uint CutOutline = Rgba(0.75f, 0.85f, 1f, 0.85f);
        static readonly Vector3 Light = Vector3.Normalize(new Vector3(0.3f, 0.4f, 0.85f));

        /// <summary>The last <see cref="Build"/>'s triangles, far to near.</summary>
        public IReadOnlyList<DrawTri> Triangles => _tris;

        /// <summary>The last <see cref="Build"/>'s lines, dots and labels, in drawing order (after the triangles).</summary>
        public IReadOnlyList<DrawPrim> Prims => _prims;

        /// <summary>The last <see cref="Build"/>'s model lines (hull wire, rims, struts, box edges), far to near.</summary>
        public IReadOnlyList<DrawEdge> Edges => _edges;

        /// <summary>The triangles and model lines themselves, for the CPU painter (<see cref="XRayRaster"/>), which reads them as spans.</summary>
        internal List<DrawTri> TriangleList => _tris;
        internal List<DrawEdge> EdgeList => _edges;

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

        /// <summary>A module's colour by its category: a ship part's from the palette the ship designer's plan shares
        /// (<see cref="PartColours"/>, designer-fixes-1218 item 2); a colony site's facility kinds their own.</summary>
        public static Vector3 CategoryColour(string category) => PartColours.Of(category) ?? category switch
        {
            // A colony site's facility kinds (ColonyImpact.ReplayModel).
            "habitat" => new(0.95f, 0.95f, 0.85f),
            "mine" => new(0.70f, 0.55f, 0.35f),
            "fuel" => new(0.25f, 0.80f, 0.35f),
            "power" => new(0.30f, 0.80f, 1.00f),
            "storage" or "logistics" => new(0.62f, 0.45f, 0.28f),
            "industry" or "refinery" => new(0.82f, 0.82f, 0.82f),
            "admin" or "research" or "academy" => new(0.30f, 0.55f, 1.00f),
            "spaceport" or "shipyard" => new(0.62f, 0.48f, 1.00f),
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
            _outerEdges.Clear();
            var faces = new Dictionary<(int, int), List<Vector3>>();
            var outer = new HashSet<(int, int)>();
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
                    if (p.Layer == 0)
                        outer.Add(key);
                }
            }
            foreach (var (key, normals) in faces)
                if (normals.Count != 2 || Vector3.Dot(normals[0], normals[1]) < 0.999f)
                {
                    _featureEdges.Add((V(model.Vertices[key.Item1]), V(model.Vertices[key.Item2])));
                    _outerEdges.Add(outer.Contains(key));
                }
        }

        /// <summary>Each module's solids as triangles and end rims (null for a module drawn as its box), worked out once per model.</summary>
        void EnsureSolids(ReplayModel3D model, XRayOptions opt)
        {
            if (ReferenceEquals(_solidModel, model))
                return;
            _solidModel = model;
            _solidMeshes.Clear();
            foreach (var m in model.Modules)
            {
                if (opt.ModuleMesh?.Invoke(m.SlotId) is { } figure)
                {
                    var colours = new Vector3[figure.Count];
                    _figureTris.Clear();
                    for (int i = 0; i < figure.Count; i++)
                    {
                        var t = figure[i];
                        _figureTris.Add(new SolidMeshes.SolidTri(t.A, t.B, t.C, t.Normal, 0));
                        colours[i] = t.Colour;
                    }
                    var own = Index(_figureTris, new());
                    own.Colours = colours;
                    _solidMeshes.Add(own);
                    continue;
                }
                if (m.Solids is not { Count: > 0 } solids)
                {
                    _solidMeshes.Add(null);
                    continue;
                }
                var part = ShipPartFigures.Of(solids, true, _besideFigure);
                var tris = new List<SolidMeshes.SolidTri>();
                var rims = new List<(Vector3, Vector3)>();
                int contents = 0;
                _besidePaints.Clear();
                bool painted = part != null;
                foreach (var s in part == null ? solids : _besideFigure)
                {
                    SolidMeshes.Tessellate(s, s.IsContents ? ++contents : 0, tris, rims);
                    var paint = ShipPartFigures.PaintOf(s.Solid);
                    painted |= paint != null;
                    while (_besidePaints.Count < tris.Count)
                        _besidePaints.Add(paint ?? ShipPartPaint.Side);
                }
                var mesh = Index(tris, rims);
                if (painted)
                    mesh.Paints = _besidePaints.ToArray();
                if (part is { } placed)
                    AddFigure(mesh, placed);
                if (m.Category == "Structure")
                    mesh.Struts = solids.Select(x =>
                    {
                        var axis = Vector3.Normalize(V(x.Solid.AxisM));
                        var half = axis * (float)(x.Solid.LengthM / 2);
                        return (V(x.Solid.CenterM) - half, V(x.Solid.CenterM) + half);
                    }).ToArray();
                _solidMeshes.Add(mesh);
            }
        }

        /// <summary>
        /// The triangles module <paramref name="index"/> of <paramref name="model"/> is drawn as, in the model's frame, and their rims; null
        /// for a module drawn as its box. For picking a part (<see cref="Model3DPicking"/>).
        /// </summary>
        internal (Vector3[] Points, (int A, int B, int C)[] Tris, (int A, int B)[] Rims)? MeshOf(ReplayModel3D model, int index, XRayOptions opt)
        {
            EnsureSolids(model, opt);
            return _solidMeshes[index] is { } mesh ? (mesh.Points, mesh.Tris, mesh.Rims) : null;
        }

        /// <summary>A ship part's figure where the part stands, after what <paramref name="mesh"/> has: the solids that it does not stand for.</summary>
        static void AddFigure(SolidMesh mesh, ShipPartFigures.Placed placed)
        {
            var figure = placed.Figure;
            int points = mesh.Points.Length, tris = mesh.Tris.Length, count = figure.Triangles.Length;
            Array.Resize(ref mesh.Points, points + figure.Points.Length);
            for (int i = 0; i < figure.Points.Length; i++)
                mesh.Points[points + i] = placed.Point(i);
            Array.Resize(ref mesh.Tris, tris + count);
            Array.Resize(ref mesh.Normals, tris + count);
            Array.Resize(ref mesh.Centres, tris + count);
            Array.Resize(ref mesh.Shades, tris + count);
            Array.Resize(ref mesh.Contents, tris + count);
            Array.Resize(ref mesh.Paints, tris + count);
            for (int i = 0; i < count; i++)
            {
                var (a, b, c) = figure.Triangles[i];
                int k = tris + i;
                mesh.Tris[k] = (points + a, points + b, points + c);
                mesh.Normals[k] = placed.Normal(i);
                mesh.Centres[k] = (mesh.Points[points + a] + mesh.Points[points + b] + mesh.Points[points + c]) / 3f;
                // Lit from one side, so its small shapes stand out; its faces turned away still show.
                float light = Vector3.Dot(mesh.Normals[k], Light);
                mesh.Shades[k] = 0.68f + (light > 0 ? 0.38f : 0.26f) * light;
                mesh.Paints[k] = figure.Paints[i];
            }
        }

        /// <summary>A ship part's face: its paint's colour, near to the module's one colour where that says something of it (damage, a part that does not fit, a choice).</summary>
        static Vector3 PaintColour(ShipPartPaint paint, Vector3 side, bool marked)
            => marked ? Vector3.Lerp(ShipPartFigures.Colour(paint, side), side, 0.6f) : ShipPartFigures.Colour(paint, side);

        /// <summary>The triangles and rims of <see cref="SolidMeshes.Tessellate"/> as one indexed mesh: corners at the same place are one corner.</summary>
        SolidMesh Index(List<SolidMeshes.SolidTri> tris, List<(Vector3, Vector3)> rims)
        {
            var (points, at) = (_indexPoints, _indexAt);
            points.Clear();
            at.Clear();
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
            // A figure has none.
            if (rims.Count == 0)
                return mesh;
            // Which triangles each rim edge borders.
            var faces = new Dictionary<(int, int), (int A, int B)>();
            foreach (var (u, v) in mesh.Rims)
                faces[u < v ? (u, v) : (v, u)] = (-1, -1);
            void Border(int u, int v, int tri)
            {
                var key = u < v ? (u, v) : (v, u);
                if (faces.TryGetValue(key, out var f))
                    faces[key] = f.A < 0 ? (tri, -1) : f.B < 0 ? (f.A, tri) : f;
            }
            for (int i = 0; i < mesh.Tris.Length; i++)
            {
                var (a, b, c) = mesh.Tris[i];
                Border(a, b, i);
                Border(b, c, i);
                Border(c, a, i);
            }
            mesh.RimFaces = new (int, int)[mesh.Rims.Length];
            for (int i = 0; i < mesh.Rims.Length; i++)
            {
                var (u, v) = mesh.Rims[i];
                mesh.RimFaces[i] = faces[u < v ? (u, v) : (v, u)];
            }
            return mesh;
        }

        /// <summary>A contents block's colour: the module's category colour, its first block paler, its second towards blue (a bipropellant tank's fuel and oxidiser).</summary>
        public static Vector3 ContentsColour(Vector3 category, int contents) =>
            contents % 2 == 1 ? PartColours.Contents(category) : Vector3.Lerp(category, new Vector3(0.3f, 0.6f, 1f), 0.65f);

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
            _edges.Clear();
            _labels.Clear();
            var model = replay.Model;
            if (model == null)
                return;
            long stage = System.Diagnostics.Stopwatch.GetTimestamp();
            EnsureEdges(model);
            EnsureSolids(model, opt);
            FrameStages.Add("xray.ensure-meshes", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();
            var eye = cam.Eye;
            double end = EndTime(replay);
            var modules = ModuleStateAt(replay, t, Math.Max(end * 0.15, 1e-5));
            var light = Light;
            FrameStages.Add("xray.module-state", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();

            // ---- hull plates ----
            for (int i = 0; i < model.Plates.Count; i++)
            {
                var p = model.Plates[i];
                if (p.Bulkhead && !opt.ShowBulkheads || opt.PlateHidden?.Invoke(i) == true)
                    continue;
                Vector3 a3 = V(model.Vertices[p.A]), b3 = V(model.Vertices[p.B]), c3 = V(model.Vertices[p.C]);
                var normal = V(p.Normal);
                if (opt.Cut is { } cut)
                {
                    AddCutPlate(cam, cut, a3, b3, c3, normal, (float)p.ThicknessMm / 1000, (float)model.LengthM,
                        opt.PlateColour?.Invoke(i) ?? ZoneColour(p.Zone), opt.SectionColour?.Invoke(i) ?? Vector3.One, opt.CutAwayAlpha > 0 && p.Layer == 0 && !p.Bulkhead);
                    continue;
                }
                if (!cam.Project(a3, out var a, out float da) || !cam.Project(b3, out var b, out float db) || !cam.Project(c3, out var c, out float dc))
                    continue;
                bool front = Vector3.Dot(normal, eye - (a3 + b3 + c3) / 3f) > 0f;
                Vector3 col = p.Bulkhead ? new Vector3(0.75f, 0.75f, 0.8f)
                    : opt.PlateColour != null ? opt.PlateColour(i)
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
                _tris.Add(new DrawTri(a, b, c, (da + db + dc) / 3f, Rgba(col.X * shade, col.Y * shade, col.Z * shade, alpha), da, db, dc));
            }

            FrameStages.Add("xray.hull", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();
            // ---- modules (camera-facing faces only) ----
            // In chunks of modules on all cores, each into its own lists, joined in module order: the same triangles and lines,
            // in the same order, as one pass would give.
            int moduleCount = model.Modules.Count;
            int chunks = Math.Clamp(Math.Min(Math.Min(Environment.ProcessorCount, MaxChunks), moduleCount / 4), 1, MaxChunks);
            while (_chunks.Count < chunks)
                _chunks.Add(new ModuleChunk());
            int perChunk = (moduleCount + chunks - 1) / chunks;
            if (chunks == 1)
                AddModules(_chunks[0], 0, moduleCount, model, modules, cam, eye, opt);
            else
                System.Threading.Tasks.Parallel.For(0, chunks, c =>
                    AddModules(_chunks[c], c * perChunk, Math.Min(moduleCount, (c + 1) * perChunk), model, modules, cam, eye, opt));
            for (int c = 0; c < chunks; c++)
            {
                _tris.AddRange(_chunks[c].Tris);
                _edges.AddRange(_chunks[c].Edges);
            }

            FrameStages.Add("xray.modules", stage);
            AddPlumes(model, cam, opt.EngineThrottle);
            AddShuttles(opt.Shuttles, cam);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();
            SortFarToNear();
            FrameStages.Add("xray.sort", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();

            // ---- wireframes ----
            if (opt.ShowHullWire)
            {
                uint wc = Rgba(0.75f, 0.85f, 1f, 0.35f);
                for (int i = 0; i < _featureEdges.Count; i++)
                {
                    var (a3, b3) = _featureEdges[i];
                    float fa = opt.Cut is { } cut ? Plane.DotCoordinate(cut, a3) : -1, fb = opt.Cut is { } same ? Plane.DotCoordinate(same, b3) : -1;
                    var at = fa * fb < 0 ? Vector3.Lerp(a3, b3, fa / (fa - fb)) : fa > 0 ? b3 : a3;
                    if (opt.CutAwayAlpha > 0 && _outerEdges[i] && (fa > 0 || fb > 0))
                        Edge(cam, fa > 0 ? a3 : at, fb > 0 ? b3 : at, Rgba(0.75f, 0.85f, 1f, opt.CutAwayAlpha), 1f, true);
                    if (fa > 0 && fb > 0)
                        continue;
                    Edge(cam, fa > 0 ? at : a3, fb > 0 ? at : b3, wc, 1f);
                }
            }
            SortEdgesFarToNear();
            FrameStages.Add("xray.lines", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();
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
            FrameStages.Add("xray.replay", stage);
        }

        /// <summary>
        /// A plate in a cutaway: the part of it behind <paramref name="cut"/>, solid whichever side of it shows, and where the plane goes
        /// through it a strip as wide as the plate is thick there, which is more where it is met at a slant. A strip is never narrower
        /// than a six-hundredth of the model, or thin sheet would not show at all.
        /// </summary>
        /// <param name="outline">A line along the cut, between what is solid and the lines of what is taken away.</param>
        void AddCutPlate(XRayCamera cam, Plane cut, Vector3 a, Vector3 b, Vector3 c, Vector3 normal, float thicknessM, float lengthM, Vector3 colour, Vector3 section, bool outline)
        {
            Span<Vector3> corners = [a, b, c];
            Span<Vector3> kept = stackalloc Vector3[4], cross = stackalloc Vector3[2];
            int keep = 0, crossings = 0;
            for (int i = 0; i < 3; i++)
            {
                Vector3 from = corners[i], to = corners[(i + 1) % 3];
                float f = Plane.DotCoordinate(cut, from), t = Plane.DotCoordinate(cut, to);
                if (f <= 0)
                    kept[keep++] = from;
                if (f <= 0 != t <= 0)
                    kept[keep++] = cross[crossings++] = Vector3.Lerp(from, to, f / (f - t));
            }
            float shade = 0.55f + 0.45f * MathF.Abs(Vector3.Dot(normal, Light));
            uint col = Rgba(colour.X * shade, colour.Y * shade, colour.Z * shade, 1f);
            for (int i = 2; i < keep; i++)
                AddTri(cam, kept[0], kept[i - 1], kept[i], col);
            if (outline && crossings == 2)
                Edge(cam, cross[0], cross[1], CutOutline, 1f, true);
            var inPlane = normal - cut.Normal * Vector3.Dot(normal, cut.Normal);
            float share = inPlane.Length();
            if (crossings < 2 || share < 0.05f)
                return;
            var inward = -inPlane / share * MathF.Max(thicknessM / share, lengthM / 600f);
            uint strip = Rgba(section.X, section.Y, section.Z, 1f);
            AddTri(cam, cross[0], cross[1], cross[1] + inward, strip);
            AddTri(cam, cross[0], cross[1] + inward, cross[0] + inward, strip);
        }

        void AddTri(XRayCamera cam, Vector3 a3, Vector3 b3, Vector3 c3, uint col)
        {
            if (cam.Project(a3, out var a, out float da) && cam.Project(b3, out var b, out float db) && cam.Project(c3, out var c, out float dc))
                _tris.Add(new DrawTri(a, b, c, (da + db + dc) / 3f, col, da, db, dc));
        }

        /// <summary>One chunk's output (triangles and model lines) and its scratch projection of a mesh's corners.</summary>
        sealed class ModuleChunk
        {
            public readonly List<DrawTri> Tris = new();
            public readonly List<DrawEdge> Edges = new();
            public Vector2[] Screen = Array.Empty<Vector2>();
            public float[] Depth = Array.Empty<float>();
            public bool[] InFront = Array.Empty<bool>();
            public bool[] Facing = Array.Empty<bool>();
        }

        readonly List<ModuleChunk> _chunks = new();
        /// <summary>At most this many threads share a frame's work: more were slower on a 16-thread laptop (its efficiency cores).</summary>
        const int MaxChunks = 8;

        /// <summary>Modules [<paramref name="from"/>, <paramref name="to"/>) as triangles and lines into <paramref name="chunk"/>.</summary>
        void AddModules(ModuleChunk chunk, int from, int to, ReplayModel3D model, Dictionary<string, (float Health, float Flash)> modules,
            XRayCamera cam, Vector3 eye, XRayOptions opt)
        {
            var tris = chunk.Tris;
            var lines = chunk.Edges;
            tris.Clear();
            lines.Clear();
            Span<Vector3> corners = stackalloc Vector3[8];
            Span<Vector2> sc = stackalloc Vector2[8];
            Span<float> sd = stackalloc float[8];
            ReadOnlySpan<(int, int)> boxEdges = [(0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)];
            for (int i = from; i < to; i++)
            {
                var m = model.Modules[i];
                var (health, flash) = modules.TryGetValue(m.SlotId, out var st) ? st : (1f, 0f);
                bool destroyed = health <= 0f;
                var own = opt.ModuleColour?.Invoke(m.SlotId);
                var col = own ?? DamageColour(m.Category, health, destroyed);
                uint edgeColour = Rgba(col.X, col.Y, col.Z, 0.9f);
                if (flash > 0f)
                    col = Vector3.Lerp(col, new Vector3(1f, 1f, 0.75f), flash);
                float alpha = destroyed ? 0.8f : (m.Category.StartsWith("HullSection", StringComparison.Ordinal) && opt.SectionAlpha is { } thin ? thin : opt.ModuleAlpha) + (health < 0.999f ? 0.15f : 0f);
                if (_solidMeshes[i] is { } mesh)
                {
                    // A placed module: its own solids, camera-facing triangles only; contents blocks in their own colour. Each
                    // corner is projected once, however many triangles share it.
                    int n = mesh.Points.Length;
                    if (chunk.Screen.Length < n)
                    {
                        chunk.Screen = new Vector2[n];
                        chunk.Depth = new float[n];
                        chunk.InFront = new bool[n];
                    }
                    var screen = chunk.Screen;
                    var depth = chunk.Depth;
                    var inFront = chunk.InFront;
                    for (int k = 0; k < n; k++)
                        inFront[k] = cam.Project(mesh.Points[k], out screen[k], out depth[k]);
                    if (chunk.Facing.Length < mesh.Tris.Length)
                        chunk.Facing = new bool[mesh.Tris.Length];
                    var facing = chunk.Facing;
                    bool marked = own != null || health < 0.999f || flash > 0f || m.Category.StartsWith("Ghost", StringComparison.Ordinal);
                    var contentsBase = own != null || health < 0.999f ? col : CategoryColour(m.Category);
                    for (int k = 0; k < mesh.Tris.Length; k++)
                    {
                        facing[k] = Vector3.Dot(mesh.Normals[k], eye - mesh.Centres[k]) > 0f;
                        if (!facing[k])
                            continue;
                        var (ia, ib, ic) = mesh.Tris[k];
                        if (!inFront[ia] || !inFront[ib] || !inFront[ic])
                            continue;
                        var tc = mesh.Colours is { } colours && own == null && health >= 0.999f ? Vector3.Lerp(colours[k], new Vector3(1f, 1f, 0.75f), flash) : mesh.Contents[k] > 0 && !destroyed ? ContentsColour(contentsBase, mesh.Contents[k]) : col;
                        if (mesh.Paints is { } paints)
                            tc = PaintColour(paints[k], col, marked);
                        float sh = mesh.Shades[k];
                        tris.Add(new DrawTri(screen[ia], screen[ib], screen[ic], (depth[ia] + depth[ib] + depth[ic]) / 3f,
                            Rgba(tc.X * sh, tc.Y * sh, tc.Z * sh, alpha), depth[ia], depth[ib], depth[ic]));
                    }
                    // Its rims, from the corners just projected; a rim between two faces turned away is behind the part itself.
                    for (int r = 0; r < mesh.Rims.Length; r++)
                    {
                        var (ra, rb) = mesh.Rims[r];
                        var (fa, fb) = mesh.RimFaces[r];
                        bool seen = fa < 0 || facing[fa] || fb >= 0 && facing[fb];
                        if (seen && inFront[ra] && inFront[rb])
                            lines.Add(new DrawEdge(screen[ra], screen[rb], depth[ra], depth[rb], 1f, edgeColour));
                    }
                    foreach (var (a3, b3) in mesh.Struts)
                        if (cam.Project(a3, out var sa, out float da) && cam.Project(b3, out var sb, out float db))
                            lines.Add(new DrawEdge(sa, sb, da, db, 2.5f, edgeColour));
                    continue;
                }
                Corners(m, corners);
                bool ok = true;
                for (int k = 0; k < 8; k++)
                    ok &= cam.Project(corners[k], out sc[k], out sd[k]);
                if (!ok)
                    continue;
                AddFace(tris, corners, sc, sd, 0, 2, 6, 4, -Vector3.UnitX, eye, col, alpha);
                AddFace(tris, corners, sc, sd, 1, 5, 7, 3, Vector3.UnitX, eye, col, alpha);
                AddFace(tris, corners, sc, sd, 0, 4, 5, 1, -Vector3.UnitY, eye, col, alpha);
                AddFace(tris, corners, sc, sd, 2, 3, 7, 6, Vector3.UnitY, eye, col, alpha);
                AddFace(tris, corners, sc, sd, 0, 1, 3, 2, -Vector3.UnitZ, eye, col, alpha);
                AddFace(tris, corners, sc, sd, 4, 6, 7, 5, Vector3.UnitZ, eye, col, alpha);
                foreach (var (u, v) in boxEdges)
                    lines.Add(new DrawEdge(sc[u], sc[v], sd[u], sd[v], 1f, edgeColour));
            }
        }

        uint[] _sortKeys = Array.Empty<uint>();
        int[] _sortOrder = Array.Empty<int>();
        DrawTri[] _sortTris = Array.Empty<DrawTri>();

        /// <summary>
        /// Painter's order: farthest first, and equal depths keep their build order (a LINQ sort was most of a frame; a keyed
        /// Array.Sort still 2 ms for the Truman).
        /// </summary>
        // The engines' plumes of the last model and throttle (Build is called every frame the view changes).
        ReplayModel3D? _plumeModel;
        float _plumeThrottle;
        Pulsar4X.Api.Mesh3D? _plumes;

        /// <summary>The engine plumes for <paramref name="throttle"/> (none at 0): self-lit, see-through, both faces drawn.</summary>
        void AddPlumes(ReplayModel3D model, XRayCamera cam, float throttle)
        {
            if (!(throttle > 0))
                return;
            if (!ReferenceEquals(_plumeModel, model) || _plumeThrottle != throttle)
            {
                _plumeModel = model;
                _plumeThrottle = throttle;
                _plumes = Pulsar4X.Client.Rendering.EnginePlume.PlumesOnly(EngineNozzles.Of(model), throttle);
            }
            if (_plumes == null)
                return;
            float glow = (float)Pulsar4X.Client.Rendering.EnginePlume.Glow(throttle);
            // Plume upgrade 1222: each vacuum layer band its own colour and opacity, shimmering with the wall clock.
            double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            var colours = new uint[Pulsar4X.Client.Rendering.EnginePlume.Layers * Pulsar4X.Client.Rendering.EnginePlume.Bands];
            for (int q = 0; q < colours.Length; q++)
            {
                var (cr, cg, cb, ca) = Pulsar4X.Client.Rendering.EnginePlume.VacuumColour((byte)(Pulsar4X.Client.Rendering.EnginePlume.VacuumBandFirst + q), glow, now,
                    Pulsar4X.Client.Rendering.EnginePlume.Propellant.Default);
                colours[q] = Rgba(cr, cg, cb, ca);
            }
            uint core = Rgba(1f, 0.93f, 0.72f, 0.75f * glow), outer = Rgba(1f, 0.55f, 0.18f, 0.45f * glow);
            uint ColourOf(byte part) => Pulsar4X.Client.Rendering.EnginePlume.IsVacuumBand(part) ? colours[part - Pulsar4X.Client.Rendering.EnginePlume.VacuumBandFirst]
                : part == Pulsar4X.Client.Rendering.EnginePlume.PlumeCore ? core : outer;
            var p = _plumes.Points;
            var t = _plumes.Triangles;
            for (int k = 0; k < _plumes.TriangleCount; k++)
            {
                int i = t[3 * k], j = t[3 * k + 1], l = t[3 * k + 2];
                if (!cam.Project(new Vector3(p[3 * i], p[3 * i + 1], p[3 * i + 2]), out var a, out float da)
                    || !cam.Project(new Vector3(p[3 * j], p[3 * j + 1], p[3 * j + 2]), out var b, out float db)
                    || !cam.Project(new Vector3(p[3 * l], p[3 * l + 1], p[3 * l + 2]), out var c, out float dc))
                    continue;
                _tris.Add(new DrawTri(a, b, c, (da + db + dc) / 3f, ColourOf(_plumes.Parts[k]), da, db, dc));
            }
        }

        /// <summary>The cargo shuttles in <paramref name="shuttles"/>: opaque, lit like the modules; their engines' glow self-lit.</summary>
        void AddShuttles(Pulsar4X.Api.Mesh3D? shuttles, XRayCamera cam)
        {
            if (shuttles == null)
                return;
            var p = shuttles.Points;
            var t = shuttles.Triangles;
            var n = shuttles.Normals;
            for (int k = 0; k < shuttles.TriangleCount; k++)
            {
                int i = t[3 * k], j = t[3 * k + 1], l = t[3 * k + 2];
                if (!cam.Project(new Vector3(p[3 * i], p[3 * i + 1], p[3 * i + 2]), out var a, out float da)
                    || !cam.Project(new Vector3(p[3 * j], p[3 * j + 1], p[3 * j + 2]), out var b, out float db)
                    || !cam.Project(new Vector3(p[3 * l], p[3 * l + 1], p[3 * l + 2]), out var c, out float dc))
                    continue;
                byte part = shuttles.Parts[k];
                uint col;
                if (part == Pulsar4X.Client.Rendering.CargoShuttle.Glow)
                    col = Rgba(0.75f, 0.9f, 1f, 0.8f);
                else if (part == ShuttleClearance.ZonePart)
                    col = Rgba(0.3f, 0.85f, 1f, 0.16f);
                else
                {
                    var (r, g, bl) = Pulsar4X.Client.Rendering.CargoShuttle.Colour(part);
                    float sh = 0.45f + 0.55f * MathF.Max(0, Vector3.Dot(new Vector3(n[3 * k], n[3 * k + 1], n[3 * k + 2]), Light));
                    col = Rgba(r * sh, g * sh, bl * sh, 1f);
                }
                _tris.Add(new DrawTri(a, b, c, (da + db + dc) / 3f, col, da, db, dc));
            }
        }

        void SortFarToNear()
        {
            int n = _tris.Count;
            if (_sortTris.Length < n)
                _sortTris = new DrawTri[n];
            SortByKeys(_tris, ref _sortKeys, ref _sortOrder, _sortTris, static t => t.Depth);
        }

        /// <summary>
        /// Sorts <paramref name="items"/> far to near by <paramref name="depth"/>, equal depths in their build order: a stable radix
        /// sort of 32-bit keys with the items' indices (three passes of 11 bits), then the items gathered in that order.
        /// </summary>
        static void SortByKeys<T>(List<T> items, ref uint[] keys, ref int[] order, T[] scratch, Func<T, float> depth)
        {
            int n = items.Count;
            if (keys.Length < 2 * n)
            {
                keys = new uint[2 * n];
                order = new int[2 * n];
            }
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(items);
            for (int i = 0; i < n; i++)
            {
                keys[i] = FarFirstKey(depth(span[i]));
                order[i] = i;
            }
            Span<int> counts = stackalloc int[2048];
            int from = 0, to = n;
            for (int shift = 0; shift < 32; shift += 11)
            {
                counts.Clear();
                for (int i = 0; i < n; i++)
                    counts[(int)((keys[from + i] >> shift) & 2047)]++;
                int sum = 0;
                for (int b = 0; b < 2048; b++)
                {
                    int c = counts[b];
                    counts[b] = sum;
                    sum += c;
                }
                for (int i = 0; i < n; i++)
                {
                    uint k = keys[from + i];
                    int at = to + counts[(int)((k >> shift) & 2047)]++;
                    keys[at] = k;
                    order[at] = order[from + i];
                }
                (from, to) = (to, from);
            }
            for (int i = 0; i < n; i++)
                scratch[i] = span[order[from + i]];
            scratch.AsSpan(0, n).CopyTo(span);
        }

        /// <summary>Puts the last <see cref="Build"/> into <paramref name="dl"/>.</summary>
        public void Draw(ImDrawListPtr dl)
        {
            long stage = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (var t in _tris)
                dl.AddTriangleFilled(t.A, t.B, t.C, t.Col);
            foreach (var e in _edges)
                dl.AddLine(e.A, e.B, e.Col, e.Width);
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
            FrameStages.Add("xray.draw", stage);
        }

        static void Corners(ReplayModule3D m, Span<Vector3> corners)
        {
            Vector3 min = V(m.Min), max = V(m.Max);
            for (int k = 0; k < 8; k++)
                corners[k] = new Vector3((k & 1) == 0 ? min.X : max.X, (k & 2) == 0 ? min.Y : max.Y, (k & 4) == 0 ? min.Z : max.Z);
        }

        static void AddFace(List<DrawTri> tris, ReadOnlySpan<Vector3> corners, ReadOnlySpan<Vector2> sc, ReadOnlySpan<float> sd, int i0, int i1, int i2, int i3,
            Vector3 n, Vector3 eye, Vector3 col, float alpha)
        {
            var fc = (corners[i0] + corners[i2]) * 0.5f;
            if (Vector3.Dot(n, eye - fc) <= 0f)
                return;
            float sh = 0.6f + 0.4f * MathF.Abs(Vector3.Dot(n, Light));
            uint c = Rgba(col.X * sh, col.Y * sh, col.Z * sh, alpha);
            float d = (sd[i0] + sd[i1] + sd[i2] + sd[i3]) * 0.25f;
            tris.Add(new DrawTri(sc[i0], sc[i1], sc[i2], d, c, sd[i0], sd[i1], sd[i2]));
            tris.Add(new DrawTri(sc[i0], sc[i2], sc[i3], d, c, sd[i0], sd[i2], sd[i3]));
        }

        void Edge(XRayCamera cam, Vector3 a, Vector3 b, uint col, float w, bool over = false)
        {
            if (cam.Project(a, out var sa, out float da) && cam.Project(b, out var sb, out float db))
                _edges.Add(new DrawEdge(sa, sb, da, db, w, col, over));
        }

        /// <summary>The model lines far to near; equal depths keep their build order.</summary>
        void SortEdgesFarToNear()
        {
            int n = _edges.Count;
            if (_edgeSort.Length < n)
                _edgeSort = new DrawEdge[n];
            SortByKeys(_edges, ref _edgeKeys, ref _edgeOrder, _edgeSort, static e => e.Depth);
        }

        uint[] _edgeKeys = Array.Empty<uint>();
        int[] _edgeOrder = Array.Empty<int>();
        DrawEdge[] _edgeSort = Array.Empty<DrawEdge>();

        /// <summary>
        /// A sort key that puts the farthest first: the depth's bits as an unsigned number that grows with the float (sign bit set for
        /// positives, all flipped for negatives), flipped again.
        /// </summary>
        static uint FarFirstKey(float depth)
        {
            uint bits = BitConverter.SingleToUInt32Bits(depth);
            bits = (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
            return ~bits;
        }

        /// <summary>A line, as far as it is in front of the camera: a shot often comes from behind it.</summary>
        void Line(XRayCamera cam, Vector3 a, Vector3 b, uint col, float w)
        {
            const float near = 0.11f;
            cam.Project(a, out _, out float da);
            cam.Project(b, out _, out float db);
            if (da < near && db >= near)
                a = Vector3.Lerp(a, b, (near - da) / (db - da) * 1.0001f);
            else if (db < near && da >= near)
                b = Vector3.Lerp(b, a, (near - db) / (da - db) * 1.0001f);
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

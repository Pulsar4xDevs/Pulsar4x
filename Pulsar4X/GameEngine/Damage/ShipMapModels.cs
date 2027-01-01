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
    /// it (<see cref="DesignModel3D"/>) and every part that shows outside the hull (the same parts as
    /// <see cref="ShipExternalParts"/>), drawn near as the X-ray renderer draws it (<see cref="ShipPartFigures.LookOf"/>). Internal parts are
    /// left out: the map draws the hull opaque. A warp drive is always internal, but its ring and the ends of its spokes stand
    /// outside the hull, so its module is taken too (what lies inside the hull is dropped like any straddling part's).
    /// A ship with no armour (<see cref="ShipDesign.IsUnarmoured"/>, ADA-410) has no hull: every part is in its model, and its truss.
    /// A station has a model of its own (<see cref="StationModel"/>).
    /// </summary>
    public static class ShipMapModels
    {
        /// <summary>Sides of each hull station's ellipse in the coarse model (the fine one has <see cref="DesignModel3D.Segments"/>).</summary>
        public const int CoarseSegments = 8;

        /// <summary>Sides round a part's round sections in the far and middle models: a part is a few pixels across there, so half the X-ray view's.</summary>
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
            var mid = design.IsUnarmoured ? BareMeshOf(scene, false, kinds, false) : MeshOf(scene, DesignModel3D.Segments, false, kinds, internalSlots, false);
            return new ShipMapModel(coarse, fine, r, g, b)
            {
                Mid = mid,
                // Plumes job: where each engine's exhaust leaves, for the map's plume while the engines fire.
                Nozzles = EngineNozzles.Of(DesignModel3D.From(scene, CoarseSegments)),
                // Shuttle job: where the cargo shuttles leave and come back.
                ShuttleBays = Pulsar4X.Storage.CargoShuttles.BaysOf(design),
                DockingPoints = Pulsar4X.Storage.CargoShuttles.DockingPointsOf(design, scene, data),
            };
        }

        /// <summary>
        /// The hull at <paramref name="segments"/> sides and the parts outside it: as the designers draw them (<see cref="ShipPartFigures.LookOf"/>),
        /// or each as one box round what shows outside when <paramref name="coarse"/>.
        /// </summary>
        static Mesh3D MeshOf(ShipScene scene, int segments, bool coarse, Dictionary<string, ExternalPartKind> kinds, HashSet<string> internalSlots, bool fine = true)
        {
            var model = DesignModel3D.From(scene, segments);
            var mesh = new Builder(!coarse);
            foreach (var v in model.Vertices)
            {
                mesh.Points.Add((float)v.X);
                mesh.Points.Add((float)v.Y);
                mesh.Points.Add((float)v.Z);
            }
            // Item 47 R4: an exposed Command Room is drawn whole on the map, and the hull is clipped cleanly around it by exact
            // plane clipping (never jagged midpoint subdivision), then stitched to the room's own walls with a watertight collar/bezel.
            var shown = new HashSet<string>(StringComparer.Ordinal);
            var exposedRooms = new List<ReplayModule3D>();
            foreach (var module in model.Modules)
                if (kinds.ContainsKey(module.SlotId) && !internalSlots.Contains(module.SlotId) && module.Solids != null && module.Solids.Any(s => ShipPartFigures.IsOutInTheOpen(s.Solid)))
                {
                    shown.Add(module.SlotId);
                    exposedRooms.Add(module);
                }
            var foreCuts = new List<(ReplayModule3D Room, float CutX)>();
            var boxCuts = new List<(Vector3 CutMin, Vector3 CutMax, Vector3 RoomMin, Vector3 RoomMax)>();
            double hullForeX = scene.Hull is { Stations.Count: >= 2 } hb ? hb.Stations[^1].XM : double.NegativeInfinity;
            foreach (var room in exposedRooms)
            {
                double cy = (room.Min.Y + room.Max.Y) / 2, cz = (room.Min.Z + room.Max.Z) / 2;
                double hy = (room.Max.Y - room.Min.Y) / 2, hz = (room.Max.Z - room.Min.Z) / 2;
                bool isDorsal = cz > 0.6 * hz + 0.5;
                bool isNoseTip = !isDorsal && room.Max.X >= hullForeX - 1.5 && Math.Abs(cy) < 0.5 * hy + 0.5 && Math.Abs(cz) < 0.6 * hz + 0.5;
                if (isNoseTip)
                {
                    // Item 47 R5: keep the hull over the bridge's internal block. Cut only from the observation deck forward,
                    // so the skin wraps the internal block and only the deck (and the raised cab, if it stands above) is open.
                    float cutX = (float)room.Min.X;
                    var deck = room.Solids?.Select(z => z.Solid).Where(ShipPartFigures.IsOutInTheOpen).ToList();
                    if (deck is { Count: > 0 })
                        cutX = (float)deck.Min(z => z.CenterM.X - z.LengthM / 2);
                    foreCuts.Add((room, cutX));
                }
                else
                {
                    var rMin = new Vector3((float)room.Min.X, (float)room.Min.Y, (float)room.Min.Z);
                    var rMax = new Vector3((float)room.Max.X, (float)room.Max.Y, (float)room.Max.Z);
                    // Dorsal sits half-sunk on top of the hull: clip strictly to its own footprint so the roof meets its walls flush.
                    // Side/embedded rooms may sit behind a thin armour standoff: expand only toward the room's exposed outward side.
                    float stand = isDorsal ? 0f : (float)Math.Max(1.5, 0.75 * Math.Min(hy, hz));
                    var cMin = rMin;
                    var cMax = rMax;
                    if (isDorsal)
                    {
                        // Item 47 R5: the shared hull now rises round the dorsal internal block. Do not cut that blister away.
                        continue;
                    }
                    else
                    {
                        if (cy > 0.25) cMax.Y += stand;
                        else if (cy < -0.25) cMin.Y -= stand;
                        if (room.Max.X >= hullForeX - 4.0) cMax.X += stand;
                        cMax.Z += stand;
                    }
                    boxCuts.Add((cMin, cMax, rMin, rMax));
                }
            }
            var bezelEdges = new List<(Vector3 P0, Vector3 P1, Vector3 RoomMin, Vector3 RoomMax)>();
            foreach (var p in model.Plates)
            {
                Vec3d va = model.Vertices[p.A], vb = model.Vertices[p.B], vc = model.Vertices[p.C];
                var a = new Vector3((float)va.X, (float)va.Y, (float)va.Z);
                var b = new Vector3((float)vb.X, (float)vb.Y, (float)vb.Z);
                var c = new Vector3((float)vc.X, (float)vc.Y, (float)vc.Z);
                var normal = new Vector3((float)p.Normal.X, (float)p.Normal.Y, (float)p.Normal.Z);
                byte part = p.Name == DesignModel3D.DoorPlateName ? ShipMapModel.DoorClosed : ShipMapModel.Hull;
                if (exposedRooms.Count == 0 || p.Name == DesignModel3D.DoorPlateName)
                {
                    mesh.Add(a, b, c, normal, part);
                    continue;
                }
                var tris = new List<(Vector3 A, Vector3 B, Vector3 C)> { (a, b, c) };
                foreach (var (_, cutX) in foreCuts)
                    tris = ClipTrisBelowX(tris, cutX);
                foreach (var (cMin, cMax, rMin, rMax) in boxCuts)
                    tris = SubtractBoxFromTris(tris, cMin, cMax, rMin, rMax, bezelEdges);
                foreach (var t in tris)
                    mesh.Add(t.A, t.B, t.C, normal, part);
            }
            if (foreCuts.Count > 0)
                AddBridgeCollar(mesh, scene.Hull, foreCuts, segments);
            foreach (var (p0, p1, rMin, rMax) in bezelEdges)
            {
                var q0 = Vector3.Clamp(p0, rMin, rMax);
                var q1 = Vector3.Clamp(p1, rMin, rMax);
                if ((p0 - q0).LengthSquared() + (p1 - q1).LengthSquared() < 1e-4f)
                    continue;
                var n = Vector3.Cross(p1 - p0, q0 - p0);
                if (n.LengthSquared() < 1e-10f) n = Vector3.Cross(p1 - p0, q1 - p0);
                if (n.LengthSquared() < 1e-10f) continue;
                n = Vector3.Normalize(n);
                mesh.Add(p0, p1, q1, n, ShipMapModel.Hull);
                mesh.Add(p0, q1, q0, n, ShipMapModel.Hull);
                mesh.Add(p0, q1, p1, -n, ShipMapModel.Hull);
                mesh.Add(p0, q0, q1, -n, ShipMapModel.Hull);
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
                    mesh.Add(va, vb, vc, Vector3.Normalize(normal), ShipMapModel.DoorOpen);
                }

            var solidTris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            var outside = new List<SolidMeshes.SolidTri>();
            var faces = new List<Face>();
            var hull = new HullInside(scene.Hull);
            foreach (var module in model.Modules)
            {
                if (!kinds.TryGetValue(module.SlotId, out var kind) || module.Solids == null)
                    continue;
                // An internal part is hidden by the hull, except a warp drive's ring (the torus DesignModel3D draws its beads as).
                if (internalSlots.Contains(module.SlotId) && !module.Solids.Any(s => s.Solid.Form == SolidForm.Torus))
                    continue;
                // The part of a straddling component inside the hull is hidden by it: only what reaches outside is kept.
                // Not so a room out in the open, whose hull plates are left out instead.
                bool open = shown.Contains(module.SlotId);
                bool Hidden(SolidMeshes.SolidTri t) => !open && hull.Inside(t.A) && hull.Inside(t.B) && hull.Inside(t.C);
                if (!coarse)
                {
                    Faces(module.Solids, module.Category, faces, fine);
                    mesh.NextModule();
                    foreach (var f in faces)
                        if (!Hidden(f.Tri))
                            mesh.Add(f.Tri.A, f.Tri.B, f.Tri.C, f.Tri.Normal, (byte)kind, f.Colour);
                    continue;
                }
                solidTris.Clear();
                // A warp ring's box would be a slab across the ship: the coarse model has the ring too, with fewer sides.
                bool ring = module.Solids.Any(s => s.Solid.Form == SolidForm.Torus);
                foreach (var solid in module.Solids)
                    if (!solid.IsContents)
                        SolidMeshes.Tessellate(solid, 0, solidTris, rims, ring ? PartSegments / 2 : PartSegments);
                outside.Clear();
                foreach (var t in solidTris)
                    if (!Hidden(t))
                        outside.Add(t);
                if (outside.Count == 0)
                    continue;
                if (!ring)
                    AddBox(outside, kind, mesh);
                else
                    foreach (var t in outside)
                        mesh.Add(t.A, t.B, t.C, t.Normal, (byte)kind);
            }
            return mesh.ToMesh();
        }

        /// <summary>A triangle of a part in the near model, and its colour.</summary>
        internal readonly record struct Face(SolidMeshes.SolidTri Tri, uint Colour);

        /// <summary>
        /// A part as the designers' 3D view draws it (<see cref="ShipPartFigures.LookOf"/>), with all its detail and in its colours, into
        /// <paramref name="faces"/>. Whether it has a figure.
        /// </summary>
        internal static bool Faces(IReadOnlyList<ReplaySolid3D> solids, string category, List<Face> faces, bool fine = true)
        {
            faces.Clear();
            var look = ShipPartFigures.LookOf(solids, fine, new List<ReplaySolid3D>());
            var side = ShipPartFigures.CategoryColour(category) ?? ShipPartFigures.CategoryColour("Other")!.Value;
            // Item 47 R2: a figure's main skin has its windows, hatches and gauges standing on it; the map sorts it behind them (MeshColour.Backed).
            // Not an engine's: its nozzle is no detail on its body, and stands well out from the hull behind it.
            uint backed = look.Figure != null && category != "Engine" ? MeshColour.Backed : 0;
            uint ColourOf(ShipPartPaint paint)
            {
                var c = look.Painted ? ShipPartFigures.Colour(paint, side) : side;
                uint face = paint switch
                {
                    ShipPartPaint.Side => MeshColour.Body | backed,
                    // A tank's second liquid is a darker band of the hull's colour on the map.
                    ShipPartPaint.Oxidiser => MeshColour.Body | MeshColour.Dark | backed,
                    ShipPartPaint.SideDark => MeshColour.Body | MeshColour.Dark,
                    ShipPartPaint.SidePale => MeshColour.Body | MeshColour.Pale,
                    _ => MeshColour.Plain,
                };
                return MeshColour.Of(c.X, c.Y, c.Z, face);
            }
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            foreach (var solid in look.Solids)
            {
                if (solid.IsContents)
                    continue;
                tris.Clear();
                rims.Clear();
                SolidMeshes.Tessellate(solid, 0, tris, rims, fine ? SolidMeshes.RingSegments : PartSegments);
                uint colour = ColourOf(ShipPartFigures.Look.PaintOf(solid));
                foreach (var t in tris)
                    faces.Add(new Face(t, colour));
            }
            if (look.Figure is not { } placed)
                return false;
            var figure = placed.Figure;
            var points = new Vector3[figure.Points.Length];
            for (int i = 0; i < points.Length; i++)
                points[i] = placed.Point(i);
            var colours = new uint[Enum.GetValues<ShipPartPaint>().Length];
            for (int i = 0; i < colours.Length; i++)
                colours[i] = ColourOf((ShipPartPaint)i);
            for (int i = 0; i < figure.Triangles.Length; i++)
            {
                var (a, b, c) = figure.Triangles[i];
                Vector3 pa = points[a], pb = points[b], pc = points[c];
                var normal = placed.Normal(i);
                // A sliver with no width, as at a tank's pole, is not drawn.
                if (Math.Abs(Vector3.Dot(pb - pa, normal)) > 1e-3f || Math.Abs(Vector3.Dot(pc - pa, normal)) > 1e-3f)
                    continue;
                faces.Add(new Face(new SolidMeshes.SolidTri(pa, pb, pc, normal, 0), colours[(int)figure.Paints[i]]));
            }
            return true;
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

        /// <summary>
        /// The core of a solid whose part is drawn as a figure: the figure stands a little in from the solid's skin, so only what is
        /// well inside it is surely hidden.
        /// </summary>
        static ZoneSolid3D Core(ZoneSolid3D s)
        {
            const double k = 0.75;
            return s with
            {
                LengthM = s.LengthM * 0.9, WidthM = s.WidthM * k, HeightM = s.HeightM * k,
                Section = s.Section?.Select(p => new Vec2d(p.X * k, p.Y * k)).ToList(),
            };
        }

        /// <summary>A ship with no armour: every part and its spine truss (<see cref="SpineTruss"/>), in <see cref="Slices"/>.</summary>
        static Mesh3D BareMeshOf(ShipScene scene, bool coarse, Dictionary<string, ExternalPartKind> kinds, bool fine = true)
        {
            var model = DesignModel3D.From(scene, CoarseSegments);
            var mesh = new Builder(!coarse);
            float slice = (float)Math.Max(0.25, (scene.Hull?.LengthM ?? 0) / Slices);
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            // The truss runs through the bigger parts, and a bay's doors are set into it: what is inside a solid cannot be seen, and would
            // be sorted in front of it here and there.
            var bodies = new List<(ZoneSolid3D Solid, ZoneSolid3D Hides)>();
            var looks = new Dictionary<string, List<Face>>(StringComparer.Ordinal);
            foreach (var module in model.Modules)
            {
                if (module.Solids == null)
                    continue;
                bool figured = false;
                if (!coarse)
                {
                    var faces = new List<Face>();
                    figured = Faces(module.Solids, module.Category, faces, fine);
                    looks[module.SlotId] = faces;
                }
                if (!kinds.ContainsKey(module.SlotId))
                    continue;
                foreach (var s in module.Solids)
                    if (!s.IsContents && s.Solid.Form is SolidForm.Cuboid or SolidForm.Cylinder && !s.Solid.Dish)
                        bodies.Add((s.Solid, figured ? Core(s.Solid) : s.Solid));
            }
            foreach (var module in model.Modules)
            {
                bool spine = module.SlotId == SpineTruss.SlotId;
                var kind = ExternalPartKind.Truss;
                // Far off, not the supports: they are sized to the parts' boxes, and those between round tanks would hang in space.
                if (!spine && !kinds.TryGetValue(module.SlotId, out kind))
                {
                    if (coarse || !ShipSupports.IsSupportSlot(module.SlotId))
                        continue;
                    kind = ExternalPartKind.Truss;
                }
                if (module.Solids == null)
                    continue;
                if (!coarse && !spine)
                {
                    var own = module.Solids.Select(s => s.Solid).ToHashSet();
                    bool support = ShipSupports.IsSupportSlot(module.SlotId);
                    var others = Near(bodies.Where(b => !own.Contains(b.Solid)).Select(b => support ? b.Solid : b.Hides).ToList(), looks[module.SlotId]);
                    mesh.NextModule();
                    foreach (var f in looks[module.SlotId])
                        AddSliced(f.Tri, slice, (byte)kind, others, 0.01f, mesh, f.Colour);
                    continue;
                }
                bool ring = module.Solids.Any(s => s.Solid.Form == SolidForm.Torus);
                int segments = coarse ? ring ? PartSegments / 2 : PartSegments : fine ? SolidMeshes.RingSegments : PartSegments;
                uint colour = 0;
                if (!coarse)
                {
                    mesh.NextModule();
                    colour = looks[module.SlotId].Count > 0 ? looks[module.SlotId][0].Colour : 0;
                }
                // Far off only the truss's longerons, its thickest bars, are thick enough to see.
                double thickest = spine ? module.Solids.Max(s => s.Solid.WidthM) : 0;
                foreach (var solid in module.Solids)
                {
                    if (spine && coarse && solid.Solid.WidthM < 0.99 * thickest)
                        continue;
                    if (solid.IsContents)
                        continue;
                    tris.Clear();
                    SolidMeshes.Tessellate(solid, 0, tris, rims, segments);
                    // The truss runs into the parts: it is hidden wherever it is inside a part's solid.
                    var others = bodies.Where(b => !ReferenceEquals(b.Solid, solid.Solid)).Select(b => new Hider(b.Solid)).ToList();
                    var axis = new Vector3((float)solid.Solid.AxisM.X, (float)solid.Solid.AxisM.Y, (float)solid.Solid.AxisM.Z);
                    // A bar is hidden where its middle is, so one lying in a part's skin does not show through it in patches.
                    float reach = spine ? -(float)solid.Solid.WidthM / 2 : 0.01f;
                    foreach (var t in tris)
                        // The ends of the truss's bars are inside its joints.
                        if (!spine || Math.Abs(Vector3.Dot(t.Normal, axis)) < 0.9f)
                            AddSliced(t, slice, (byte)kind, others, reach, mesh, colour);
                }
            }
            return mesh.ToMesh();
        }

        /// <summary>A part of a station or of a ship built from hull sections, for the near model.</summary>
        internal sealed record Part(IReadOnlyList<ReplaySolid3D> Solids, string Category, ExternalPartKind Kind);

        /// <summary>A station's or a hull-built ship's solids as a plain mesh, in slices as a ship's with no armour.</summary>
        internal static Mesh3D FarMeshOf(List<(ZoneSolid3D Solid, ExternalPartKind Kind)> solids)
        {
            var mesh = new Builder(false);
            float slice = SliceOf(solids.Select(s => s.Solid));
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            var bodies = solids.Where(s => s.Solid.Form == SolidForm.Cylinder && s.Solid.BendM == null).Select(s => s.Solid).ToList();
            foreach (var (solid, kind) in solids)
            {
                tris.Clear();
                SolidMeshes.Tessellate(new ReplaySolid3D(solid, 0, 1, null, false), 0, tris, rims, PartSegments);
                var others = bodies.Where(b => !ReferenceEquals(b, solid)).Select(b => new Hider(b)).ToList();
                foreach (var t in tris)
                    AddSliced(t, slice, (byte)kind, others, 0.01f, mesh);
            }
            return mesh.ToMesh();
        }

        /// <summary>
        /// The near model of a station or a ship built from hull sections: each part as the designers draw it. Hull sections are the hull,
        /// in its colour and livery.
        /// </summary>
        internal static Mesh3D NearMeshOf(List<Part> parts, bool fine = true)
        {
            var mesh = new Builder(true);
            float slice = SliceOf(parts.SelectMany(p => p.Solids).Select(s => s.Solid));
            var tris = new List<SolidMeshes.SolidTri>();
            var rims = new List<(Vector3, Vector3)>();
            var looks = new List<Face>?[parts.Count];
            var bodies = new List<(int Part, ZoneSolid3D Solid, ZoneSolid3D Hides)>();
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                bool figured = false;
                if ((byte)part.Kind != ShipMapModel.Hull)
                {
                    looks[i] = new List<Face>();
                    figured = Faces(part.Solids, part.Category, looks[i]!, fine);
                }
                foreach (var s in part.Solids.Select(s => s.Solid).Distinct())
                    if (s.Form == SolidForm.Cylinder && s.BendM == null)
                        bodies.Add((i, s, figured ? Core(s) : s));
            }
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                mesh.NextModule();
                if (looks[i] is { } faces)
                {
                    int own = i;
                    var others = Near(bodies.Where(b => b.Part != own).Select(b => b.Hides).ToList(), faces);
                    foreach (var f in faces)
                        AddSliced(f.Tri, slice, (byte)part.Kind, others, 0.01f, mesh, f.Colour);
                    continue;
                }
                foreach (var solid in part.Solids.Select(s => s.Solid).Distinct())
                {
                    tris.Clear();
                    SolidMeshes.Tessellate(new ReplaySolid3D(solid, 0, 1, null, false), 0, tris, rims, fine ? SolidMeshes.RingSegments : PartSegments);
                    var others = bodies.Where(b => !ReferenceEquals(b.Solid, solid)).Select(b => new Hider(b.Hides)).ToList();
                    foreach (var t in tris)
                        AddSliced(t, slice, (byte)part.Kind, others, 0.01f, mesh);
                }
            }
            return mesh.ToMesh();
        }

        static float SliceOf(IEnumerable<ZoneSolid3D> solids)
            => (float)Math.Max(0.25, solids.Max(s => Math.Abs(s.CenterM.X) + s.LengthM * Math.Abs(s.AxisM.X) / 2) * 4 / Slices);

        /// <summary>The bodies of <paramref name="bodies"/> that reach into the box round <paramref name="faces"/>.</summary>
        static List<Hider> Near(List<ZoneSolid3D> bodies, List<Face> faces)
        {
            if (faces.Count == 0)
                return new List<Hider>();
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var f in faces)
            {
                min = Vector3.Min(min, Vector3.Min(f.Tri.A, Vector3.Min(f.Tri.B, f.Tri.C)));
                max = Vector3.Max(max, Vector3.Max(f.Tri.A, Vector3.Max(f.Tri.B, f.Tri.C)));
            }
            return bodies.Where(s =>
            {
                var c = new Vector3((float)s.CenterM.X, (float)s.CenterM.Y, (float)s.CenterM.Z);
                float r = (float)(0.5 * Math.Sqrt(s.LengthM * s.LengthM + s.WidthM * s.WidthM + s.HeightM * s.HeightM)) + 0.1f;
                return c.X + r >= min.X && c.X - r <= max.X && c.Y + r >= min.Y && c.Y - r <= max.Y && c.Z + r >= min.Z && c.Z - r <= max.Z;
            }).Select(s => new Hider(s)).ToList();
        }

        /// <summary>
        /// Item 47 R3: the hull is cut round an exposed Command Room rather than having whole plates dropped, and a fairing of hull
        /// joins the hull behind the room to the room's aft face, so the armour meets the bridge with no open gap. Map only.
        /// A dorsal room sits on the hull, so it needs no fairing behind it.
        /// </summary>
        static void AddBridgeCollar(Builder mesh, HullBody3D? hull, List<(ReplayModule3D Room, float CutX)> foreCuts, int segments)
        {
            if (hull is not { Stations.Count: >= 2 })
                return;
            int sides = HullSection.Sides(hull, segments);
            foreach (var (room, cutX) in foreCuts)
            {
                double cy = (room.Min.Y + room.Max.Y) / 2, cz = (room.Min.Z + room.Max.Z) / 2;
                double hy = (room.Max.Y - room.Min.Y) / 2, hz = (room.Max.Z - room.Min.Z) / 2;
                if (hy < 1e-3 || hz < 1e-3)
                    continue;
                var ring = HullSection.Ring(hull, cutX, sides);
                int n = ring.Length;
                Vector3 OnAft(double y, double z)
                {
                    double dy = y - cy, dz = z - cz;
                    double sy = Math.Abs(dy) > 1e-9 ? hy / Math.Abs(dy) : double.MaxValue;
                    double sz = Math.Abs(dz) > 1e-9 ? hz / Math.Abs(dz) : double.MaxValue;
                    double s = Math.Min(1.0, Math.Min(sy, sz));
                    if (double.IsInfinity(s) || s > 1e6) s = 0;
                    // Tuck slightly into the room's aft face so the seam is watertight with zero gap.
                    return new Vector3(cutX + 0.08f, (float)(cy + dy * s), (float)(cz + dz * s));
                }
                for (int k = 0; k < n; k++)
                {
                    var (y0, z0) = ring[k];
                    var (y1, z1) = ring[(k + 1) % n];
                    var a = new Vector3(cutX, (float)y0, (float)z0);
                    var b = new Vector3(cutX, (float)y1, (float)z1);
                    var ca = OnAft(y0, z0);
                    var cb = OnAft(y1, z1);
                    var normal = Vector3.Cross(b - a, ca - a);
                    if (normal.LengthSquared() < 1e-10f)
                        normal = Vector3.Cross(b - a, cb - a);
                    if (normal.LengthSquared() < 1e-10f)
                        continue;
                    normal = Vector3.Normalize(normal);
                    // Ensure outward-facing normal (pointing away from the ship's centreline or forward).
                    var mid = (a + b + ca + cb) * 0.25f;
                    if (Vector3.Dot(normal, new Vector3(0.5f, mid.Y - (float)cy, mid.Z - (float)cz)) < 0)
                        normal = -normal;
                    mesh.Add(a, b, cb, normal, ShipMapModel.Hull);
                    mesh.Add(a, cb, ca, normal, ShipMapModel.Hull);
                }
            }
        }

        /// <summary>Exact analytic clip of triangles to the half-space X &lt;= cutX (no sawtooth subdivision).</summary>
        static List<(Vector3 A, Vector3 B, Vector3 C)> ClipTrisBelowX(List<(Vector3 A, Vector3 B, Vector3 C)> tris, float cutX)
        {
            var result = new List<(Vector3, Vector3, Vector3)>(tris.Count);
            foreach (var (a, b, c) in tris)
            {
                if (a.X <= cutX && b.X <= cutX && c.X <= cutX) { result.Add((a, b, c)); continue; }
                if (a.X >= cutX && b.X >= cutX && c.X >= cutX) continue;
                var poly = ClipPolyHalfSpace(new[] { a, b, c }, p => cutX - p.X);
                for (int i = 1; i + 1 < poly.Count; i++)
                    result.Add((poly[0], poly[i], poly[i + 1]));
            }
            return result;
        }

        /// <summary>
        /// Exact analytic subtraction of an axis-aligned box [cMin, cMax] from a list of triangles: keeps only the exact
        /// outside pieces (straight plane-clipped edges) and records every boundary rim segment for watertight bezelling.
        /// </summary>
        static List<(Vector3 A, Vector3 B, Vector3 C)> SubtractBoxFromTris(
            List<(Vector3 A, Vector3 B, Vector3 C)> tris, Vector3 cMin, Vector3 cMax, Vector3 rMin, Vector3 rMax,
            List<(Vector3 P0, Vector3 P1, Vector3 RoomMin, Vector3 RoomMax)> bezelEdges)
        {
            var kept = new List<(Vector3, Vector3, Vector3)>(tris.Count);
            Func<Vector3, float>[] outPlanes =
            {
                p => cMin.X - p.X, p => p.X - cMax.X,
                p => cMin.Y - p.Y, p => p.Y - cMax.Y,
                p => cMin.Z - p.Z, p => p.Z - cMax.Z,
            };
            foreach (var (a, b, c) in tris)
            {
                // Fast reject when triangle AABB does not overlap the cut box.
                var tMin = Vector3.Min(a, Vector3.Min(b, c));
                var tMax = Vector3.Max(a, Vector3.Max(b, c));
                if (tMax.X <= cMin.X || tMin.X >= cMax.X || tMax.Y <= cMin.Y || tMin.Y >= cMax.Y || tMax.Z <= cMin.Z || tMin.Z >= cMax.Z)
                {
                    kept.Add((a, b, c));
                    continue;
                }
                var inside = new List<Vector3> { a, b, c };
                for (int plane = 0; plane < 6 && inside.Count >= 3; plane++)
                {
                    var fn = outPlanes[plane];
                    var outside = ClipPolyHalfSpace(inside, fn);
                    for (int i = 1; i + 1 < outside.Count; i++)
                        kept.Add((outside[0], outside[i], outside[i + 1]));
                    // Record any edge lying on the clipping plane (fn(p) == 0) as a rim edge of the opening.
                    var rem = ClipPolyHalfSpace(inside, p => -fn(p));
                    if (outside.Count >= 3 && rem.Count >= 3)
                    {
                        var onPlane = new List<Vector3>(2);
                        for (int i = 0; i < rem.Count; i++)
                            if (MathF.Abs(fn(rem[i])) < 1e-4f)
                                onPlane.Add(rem[i]);
                        if (onPlane.Count >= 2)
                            bezelEdges.Add((onPlane[0], onPlane[1], rMin, rMax));
                    }
                    inside = rem;
                }
            }
            return kept;
        }

        static List<Vector3> ClipPolyHalfSpace(IReadOnlyList<Vector3> poly, Func<Vector3, float> signedDist)
        {
            var outPoly = new List<Vector3>(poly.Count + 1);
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                var p0 = poly[i];
                var p1 = poly[(i + 1) % n];
                float d0 = signedDist(p0), d1 = signedDist(p1);
                if (d0 >= 0) outPoly.Add(p0);
                if ((d0 >= 0) != (d1 >= 0))
                {
                    float t = d0 / (d0 - d1);
                    outPoly.Add(p0 + (p1 - p0) * t);
                }
            }
            return outPoly;
        }

        /// <summary>A box or cylinder that hides what is inside it, its frame worked out once. Also what a truss is routed round (<see cref="SpineTruss"/>).</summary>
        internal sealed class Hider
        {
            readonly ZoneSolid3D _solid;
            readonly Vec3d _axis, _across, _up;
            readonly double _halfL, _halfW, _halfH, _reach2;
            readonly Vec2d[]? _section;

            public Hider(ZoneSolid3D solid)
            {
                _solid = solid;
                (_axis, _across, _up) = ZoneSolids.Frame(solid);
                _halfW = solid.WidthM / 2;
                _halfH = solid.HeightM / 2;
                _halfL = solid.LengthM / 2 - (solid.Domed ? Math.Min(_halfW, _halfH) / 2 : 0);
                double w = Math.Abs(_halfW), h = Math.Abs(_halfH);
                if (solid.Section is { Count: >= 3 } section)
                {
                    _section = section.ToArray();
                    w = h = 0;
                    foreach (var s in _section)
                        (w, h) = (Math.Max(w, Math.Abs(s.X)), Math.Max(h, Math.Abs(s.Y)));
                }
                // Nothing inside is further from the centre than this.
                double reach = Math.Sqrt(_halfL * _halfL + w * w + h * h) * 1.001 + 1e-3;
                _reach2 = reach * reach;
            }

            /// <summary>Whether a point is inside; not said of the rounded ends of a tank.</summary>
            public bool Inside(Vector3 p)
            {
                var c = _solid.CenterM;
                double dx = p.X - c.X, dy = p.Y - c.Y, dz = p.Z - c.Z;
                if (dx * dx + dy * dy + dz * dz > _reach2)
                    return false;
                if (Math.Abs(dx * _axis.X + dy * _axis.Y + dz * _axis.Z) > _halfL)
                    return false;
                double u = dx * _across.X + dy * _across.Y + dz * _across.Z, v = dx * _up.X + dy * _up.Y + dz * _up.Z;
                if (_section is { } section)
                {
                    // Counter-clockwise: inside is to the left of every side.
                    for (int i = 0; i < section.Length; i++)
                    {
                        Vec2d a = section[i], b = section[(i + 1) % section.Length];
                        if ((b.X - a.X) * (v - a.Y) - (b.Y - a.Y) * (u - a.X) < 0)
                            return false;
                    }
                    return true;
                }
                u /= _halfW;
                v /= _halfH;
                return _solid.Form == SolidForm.Cuboid && !_solid.Elliptic ? Math.Abs(u) < 1 && Math.Abs(v) < 1 : u * u + v * v < 0.97;
            }
        }

        /// <summary>
        /// A triangle cut where X is a multiple of <paramref name="slice"/>. Every triangle is cut at the same places, so a part's
        /// neighbouring faces still share their corners. A piece is left out when the space
        /// <paramref name="reach"/> metres in front of it is wholly inside one of <paramref name="bodies"/>.
        /// </summary>
        static void AddSliced(SolidMeshes.SolidTri t, float slice, byte part, List<Hider> bodies, float reach, Builder mesh, uint colour = 0)
        {
            var ahead = reach * t.Normal;
            float min = Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)), max = Math.Max(t.A.X, Math.Max(t.B.X, t.C.X));
            // A corner a hair past a cut does not start another slice.
            float eps = 0.01f * slice;
            int first = (int)MathF.Floor((min + eps) / slice), last = Math.Max(first, (int)MathF.Ceiling((max - eps) / slice) - 1);
            // A short piece of a part's figure that only crosses a cut stays whole.
            if (first == last || colour != 0 && max - min <= slice)
            {
                var centre = (t.A + t.B + t.C) / 3;
                if (bodies.Count > 0)
                {
                    var a = In(t.A, centre, ahead);
                    foreach (var s in bodies)
                        if (s.Inside(a) && s.Inside(In(t.B, centre, ahead)) && s.Inside(In(t.C, centre, ahead)))
                            return;
                }
                if (Vector3.Cross(t.B - t.A, t.C - t.A).LengthSquared() > 1e-14f)
                    mesh.Add(t.A, t.B, t.C, t.Normal, part, colour);
                return;
            }
            var rest = new List<Vector3> { t.A, t.B, t.C };
            for (int i = first; i <= last; i++)
            {
                var piece = i == last ? rest : Side(rest, (i + 1) * slice, -1);
                var middle = piece.Count == 0 ? Vector3.Zero : piece.Aggregate(Vector3.Add) / piece.Count;
                bool seen = true;
                foreach (var s in bodies)
                {
                    bool hidden = true;
                    foreach (var p in piece)
                        if (!s.Inside(In(p, middle, ahead)))
                        {
                            hidden = false;
                            break;
                        }
                    if (hidden)
                    {
                        seen = false;
                        break;
                    }
                }
                for (int k = 2; seen && k < piece.Count; k++)
                    if (Vector3.Cross(piece[k - 1] - piece[0], piece[k] - piece[0]).LengthSquared() > 1e-14f)
                        mesh.Add(piece[0], piece[k - 1], piece[k], t.Normal, part, colour);
                if (i < last)
                    rest = Side(rest, (i + 1) * slice, 1);
            }

            // Asked a little in from the piece's corners: they may lie right on the body's own skin.
            static Vector3 In(Vector3 p, Vector3 middle, Vector3 ahead) => p + 0.05f * (middle - p) + ahead;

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

        /// <summary>A model's mesh as it is put together; with <paramref name="coloured"/>, each triangle's colour too.</summary>
        sealed class Builder(bool coloured)
        {
            public readonly List<float> Points = new(), Normals = new();
            public readonly List<int> Triangles = new();
            public readonly List<byte> Parts = new();
            readonly List<uint> _colours = new();
            readonly List<ushort> _modules = new();
            ushort _module;

            public void NextModule() => _module++;

            /// <summary>A triangle wound counter-clockwise seen from the side its normal points to (Tessellate's face either way).</summary>
            public void Add(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, byte part, uint colour = 0)
            {
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0)
                    (b, c) = (c, b);
                int first = Points.Count / 3;
                Point(a);
                Point(b);
                Point(c);
                Triangles.Add(first);
                Triangles.Add(first + 1);
                Triangles.Add(first + 2);
                Normals.Add(normal.X);
                Normals.Add(normal.Y);
                Normals.Add(normal.Z);
                if (coloured)
                {
                    Pad();
                    _colours.Add(colour);
                    _modules.Add(colour == 0 ? (ushort)0 : _module);
                }
                Parts.Add(part);
            }

            void Point(Vector3 p)
            {
                Points.Add(p.X);
                Points.Add(p.Y);
                Points.Add(p.Z);
            }

            /// <summary>Corners at one place are one corner, so the map turns each once.</summary>
            void Weld()
            {
                var at = new Dictionary<Vector3, int>(Points.Count / 6);
                var map = new int[Points.Count / 3];
                var kept = new List<float>(Points.Count / 2);
                for (int i = 0; i < map.Length; i++)
                {
                    var p = new Vector3(Points[3 * i], Points[3 * i + 1], Points[3 * i + 2]);
                    if (!at.TryGetValue(p, out int k))
                    {
                        at[p] = k = kept.Count / 3;
                        kept.Add(p.X);
                        kept.Add(p.Y);
                        kept.Add(p.Z);
                    }
                    map[i] = k;
                }
                for (int i = 0; i < Triangles.Count; i++)
                    Triangles[i] = map[Triangles[i]];
                Points.Clear();
                Points.AddRange(kept);
            }

            void Pad()
            {
                while (_colours.Count < Parts.Count)
                {
                    _colours.Add(0);
                    _modules.Add(0);
                }
            }

            public Mesh3D ToMesh()
            {
                if (coloured)
                {
                    Pad();
                    Weld();
                }
                return new Mesh3D(Points.ToArray(), Triangles.ToArray(), Normals.ToArray(), Parts.ToArray())
                {
                    Colours = coloured ? _colours.ToArray() : null,
                    Modules = coloured ? _modules.ToArray() : null,
                };
            }
        }

        /// <summary>One box round <paramref name="tris"/>' corners, twelve triangles facing out.</summary>
        static void AddBox(List<SolidMeshes.SolidTri> tris, ExternalPartKind kind, Builder mesh)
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
                mesh.Add(Corner(a), Corner(b), Corner(c), n, (byte)kind);
                mesh.Add(Corner(a), Corner(c), Corner(d), n, (byte)kind);
            }
        }

        /// <summary>
        /// Whether ship-frame points are inside one hull body (a little in from its skin). A moulded hull's section at each station is
        /// worked out once, and each corner's answer is kept, as the corners of neighbouring triangles are asked again.
        /// </summary>
        sealed class HullInside(HullBody3D? hull)
        {
            readonly Dictionary<Vector3, bool> _known = new();
            (double Y, double Z)[]?[]? _stations;
            (double Y, double Z)[]? _ring;

            public bool Inside(Vector3 p)
            {
                if (hull is not { Stations.Count: >= 2 })
                    return false;
                if (hull.Mould is not { Count: > 0 })
                    return ShipMapModels.Inside(hull, p);
                if (!_known.TryGetValue(p, out bool inside))
                    _known[p] = inside = Moulded(hull, p);
                return inside;
            }

            // A moulded hull (lateral moulding): its section at p's X as drawn, as HullSection.Ring makes it.
            bool Moulded(HullBody3D hull, Vector3 p)
            {
                var stations = hull.Stations;
                double x = p.X;
                if (x < stations[0].XM || x > stations[^1].XM)
                    return false;
                int n = HullSection.Sides(hull, DesignModel3D.Segments);
                _stations ??= new (double, double)[]?[stations.Count];
                _ring ??= new (double, double)[n];
                int a = 0, b = 0;
                double f = 0;
                if (x >= stations[^1].XM)
                    a = b = stations.Count - 1;
                else if (x > stations[0].XM)
                {
                    b = 1;
                    while (b < stations.Count - 1 && stations[b].XM < x)
                        b++;
                    a = b - 1;
                    f = stations[b].XM > stations[a].XM ? (x - stations[a].XM) / (stations[b].XM - stations[a].XM) : 1;
                }
                var ra = Station(hull, a, n);
                var rb = Station(hull, b, n);
                for (int k = 0; k < n; k++)
                {
                    var (ya, za) = ra[k];
                    var (yb, zb) = rb[k];
                    _ring[k] = (ya + (yb - ya) * f, za + (zb - za) * f);
                }
                return HullSection.Gauge(_ring, p.Y, p.Z) < 0.97;
            }

            (double Y, double Z)[] Station(HullBody3D hull, int i, int n)
            {
                if (_stations![i] is { } ring)
                    return ring;
                ring = new (double, double)[n];
                for (int k = 0; k < n; k++)
                    ring[k] = HullSection.Point(hull, i, 2 * Math.PI * k / n);
                return _stations[i] = ring;
            }
        }

        /// <summary>Whether a ship-frame point is inside a hull body with no mould (a little in from its skin).</summary>
        static bool Inside(HullBody3D hull, Vector3 p)
        {
            var stations = hull.Stations;
            if (p.X < stations[0].XM || p.X > stations[^1].XM)
                return false;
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

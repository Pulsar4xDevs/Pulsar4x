using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Modding;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Damage;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The read-only component detail preview in the Component Designer: the part being designed drawn nose left and port down,
    /// cut into its Shape zones and shaded as in the Ship Designer's layout view, with the armour line of a straddling part, its
    /// hardpoints, a metre grid and a scale bar. It is redrawn from the live designer every frame, so it follows the sliders, and
    /// it uses a stepped reference scale so the part visibly grows and shrinks instead of being fitted to the canvas each frame.
    /// When the reference scale steps, the view zooms to it over a fraction of a second (<see cref="PreviewZoomAnimator"/>)
    /// and the grid fades between its old and new spacing, so the step reads as a zoom rather than a jump. Opening another
    /// component snaps straight to its scale. Nothing here edits anything.
    /// </summary>
    internal static class ComponentDetailPreview
    {
        static readonly Vector4 Background = new(0.07f, 0.08f, 0.10f, 1f);
        static readonly Vector4 ArmorColour = new(0.5f, 0.75f, 1f, 1f);
        static readonly Vector4 HardpointColour = new(0.3f, 0.9f, 1f, 1f);

        static readonly PreviewZoomAnimator Zoom = new();

        /// <summary>A facility is shown side-on (its elevation standing on the ground) instead of in plan.</summary>
        static bool _side;

        /// <summary>A ship part is shown in 3D (its zones' solids, as a ship's damage scene builds them) instead of in plan.</summary>
        static bool _show3D;
        static readonly Model3DView View3D = new();

        /// <summary>Dev autotest: shows the 3D view (true) or the 2D plan.</summary>
        internal static bool AutotestShow3D { set => _show3D = value; }

        /// <summary>Dev autotest: the 3D view, for its camera.</summary>
        internal static Model3DView AutotestView3D => View3D;
        static ReplayModel3D? _model3D;
        static (ComponentDesigner Designer, double Volume, double Length, double Width, double Depth, long Mass, ComponentShapeSpec Spec)? _model3DKey;

        /// <param name="data">The game's mod data, for the 3D view; without it there is none.</param>
        public static void Draw(ComponentDesigner designer, ComponentTemplateBlueprint template, ModDataStore? data)
        {
            DisplayHelpers.Header("Component Detail",
                "A read-only preview of the part being designed, drawn nose to the left and port down like the Ship Designer.\n\n" +
                "It follows the sliders: the size shown is the part's own size in metres from its current volume, on a stepped\n" +
                "reference scale with a metre grid, so dragging a size slider visibly grows or shrinks it; when the part\n" +
                "outgrows the scale, the view zooms out to the next step (and in again as it shrinks).\n\n" +
                "Hover over a zone to see its material and its share of the current mass.");

            ComponentDetailPreviewMath.EnsureSized(designer);
            var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out bool ownShape);
            var footprint = ComponentDetailPreviewMath.FootprintOf(designer, template);

            ImGui.Text(spec.Site != null ? ComponentDetailPreviewMath.SiteDimensionText(footprint) : ComponentDetailPreviewMath.DimensionText(footprint));
            ImGui.SameLine();
            ImGui.TextColored(Styles.DescriptiveColor, "   " + ComponentDetailPreviewMath.ExposureLabel(spec, ownShape));
            if (!ownShape)
            {
                ImGui.TextColored(Styles.DescriptiveColor, spec.Site != null
                    ? "No shape spec: showing the default facility building the colony layout uses."
                    : "No shape spec: showing the default the Ship Designer uses.");
            }

            // A facility is Plan / Side / 3D, a ship part 2D / 3D (ComponentDetailPreviewMath.ViewModes).
            var modes = ComponentDetailPreviewMath.ViewModes(spec, data != null);
            bool show3D = _show3D && modes.Contains("3D");
            for (int i = 0; i < modes.Count; i++)
            {
                string mode = modes[i];
                if (i > 0)
                    ImGui.SameLine();
                bool on = mode == "3D" ? show3D : !show3D && (mode == "Side") == (_side && spec.Site != null);
                if (ImGui.RadioButton(mode, on))
                {
                    _show3D = mode == "3D";
                    if (mode is "Plan" or "Side")
                        _side = mode == "Side";
                }
            }
            if (_show3D && modes.Contains("3D") && data != null)
            {
                Draw3D(designer, template, spec, footprint, data);
                return;
            }

            var avail = ImGui.GetContentRegionAvail();
            float height = Math.Max(90f, avail.Y - 2f);
            var size = new Vector2(Math.Max(60f, avail.X), height);
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##component-detail-canvas", size);
            bool hovered = ImGui.IsItemHovered();

            if (spec.Site != null && _side)
                DrawSide(designer, spec, footprint, origin, size, hovered);
            else
                DrawCanvas(designer, spec, footprint, origin, size, hovered, ComponentDetailPreviewMath.PackOf(designer, template));
        }

        /// <summary>
        /// The part in 3D, view only: its zones' solids as a ship's damage scene builds them, alone at its own footprint
        /// (<see cref="ShipSceneBuilder.BuildForComponent"/>); a colony facility on its patch of ground (<see cref="FacilityModel3D"/>).
        /// Rebuilt when its size, height, mass or shape changes.
        /// </summary>
        static void Draw3D(ComponentDesigner designer, ComponentTemplateBlueprint template, ComponentShapeSpec spec, ComponentFootprint footprint, ModDataStore data)
        {
            var draft = designer.Draft;
            // A shuttlebay's shape is made afresh each frame from its pack, and a solar array's from its panels; its template's stands in for it in the key.
            var key = (designer, designer.VolumeM3Value, footprint.LengthM, footprint.WidthM, footprint.DepthM, draft.MassPerUnit,
                ComponentDetailPreviewMath.PackOf(designer, template) != null || ComponentDetailPreviewMath.ArrayOf(designer) != null ? template.Shape ?? spec : spec);
            bool reframe = _model3DKey?.Designer != designer;
            if (_model3D == null || _model3DKey != key)
            {
                string name = !string.IsNullOrEmpty(draft.Name) ? draft.Name : template.Name;
                // A colony facility stands on its patch of ground as the colony's 3D layout view builds it (job facility-3d-view-1219).
                if (spec.Site != null)
                {
                    _model3D = FacilityModel3D.Build(draft, spec, footprint, data);
                }
                // Spaceport rework 1219: a shuttlebay is its own model (bay, shuttles and doors from its pack), not its zones' solids.
                else if (ComponentDetailPreviewMath.PackOf(designer, template) is { } pack)
                {
                    var (bayVolumes, bayModules) = ShuttlebayModel3D.Build(pack, name);
                    _model3D = DesignModel3D.FromParts(bayVolumes, bayModules);
                }
                // A hull section or solar array is drawn as it is on a ship built from hull sections.
                else if (Pulsar4X.Ships.Hulls.HullShipModel.Alone(draft, name, data) is { } alone)
                {
                    _model3D = alone;
                }
                else
                {
                    var volumes = ShipSceneBuilder.BuildForComponent(draft, spec, footprint.LengthM, footprint.WidthM, data);
                    var module = new SceneModule("preview", draft.UniqueID, name, DamageRoles.Of(draft), Math.Max(0, draft.MassPerUnit),
                        Math.Max(0, draft.VolumePerUnit), Math.Max(0, draft.CrewReq), ModuleMount.Internal, Array.Empty<ModuleRole>());
                    _model3D = DesignModel3D.FromPart(volumes, module);
                }
                _model3DKey = key;
            }
            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(Math.Max(60f, avail.X), Math.Max(90f, avail.Y - ImGui.GetFrameHeightWithSpacing() - 2f));
            string caption = spec.Site != null
                ? FormattableString.Invariant($"{footprint.LengthM:0.##} x {footprint.WidthM:0.##} x {footprint.DepthM:0.##} m, {_model3D.Modules.Count} pieces (east +X, north +Y)")
                : FormattableString.Invariant($"{_model3D.LengthM:0.##} x {_model3D.BeamM:0.##} x {_model3D.HeightM:0.##} m, {_model3D.Modules.Sum(m => m.Solids?.Count ?? 0)} solids");
            View3D.Display("component-3d", _model3D, size, caption, reframe);
        }

        /// <summary>
        /// A facility side-on, looking north with east to the right: its <see cref="FacilityElevation"/> standing on a band of
        /// ground, pits dug into it, as the colony's side cut and its damage scene have it. Fitted to the canvas.
        /// </summary>
        static void DrawSide(ComponentDesigner designer, ComponentShapeSpec spec, ComponentFootprint footprint, Vector2 origin, Vector2 size, bool hovered)
        {
            var elevation = FacilityElevation.Of(spec, new FacilityFootprint(footprint.LengthM, footprint.WidthM, footprint.DepthM));
            double groundM = Math.Max(-elevation.BottomM, 0) + Math.Max(0.15 * footprint.DepthM, 1);
            double spanX = Math.Max(footprint.LengthM, 1e-3) * 1.1, spanY = Math.Max(elevation.TopM + groundM, 1e-3) * 1.1;
            float top = ImGui.GetTextLineHeight() + 8f, bottom = 22f;
            float usableH = Math.Max(20f, size.Y - top - bottom);
            double ppm = Math.Min(size.X / spanX, usableH / spanY);
            // The ground's surface sits so the roof and the dug ground both fit, centred.
            float groundY = (float)(origin.Y + top + usableH / 2 + (elevation.TopM - groundM) / 2 * ppm);
            float midX = origin.X + size.X / 2;
            Vector2 S(double x, double y) => new((float)(midX + x * ppm), (float)(groundY - y * ppm));

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, U32(Background));
            draw.AddRectFilled(new Vector2(origin.X, groundY), new Vector2(origin.X + size.X, S(0, -groundM).Y), U32(new Vector4(0.33f, 0.27f, 0.21f, 1f)));
            foreach (var dig in elevation.Cuts)
                draw.AddRectFilled(S(dig.X, dig.MaxY), Vector2.Max(S(dig.MaxX, dig.Y), S(dig.X, dig.MaxY) + Vector2.One), U32(Background));
            draw.AddLine(new Vector2(origin.X, groundY), new Vector2(origin.X + size.X, groundY), U32(new Vector4(0.8f, 0.7f, 0.55f, 0.8f)));

            var category = ShipLayoutView.ColourOf(ShipLayoutView.GroupOf(ComponentDetailPreviewMath.CategoryOf(designer)));
            var pieces = elevation.Pieces.Select(p => new ColonyPieceView(p.Zone, p.RectM.X, p.RectM.Y, p.RectM.MaxX, p.RectM.MaxY, p.Shell, p.WallM)).ToList();
            foreach (var piece in pieces)
            {
                var rgb = ShipLayoutShapes.ZoneColour(spec.Zones[piece.Zone], category);
                var min = S(piece.MinX, piece.MaxY);
                var max = Vector2.Max(S(piece.MaxX, piece.MinY), min + Vector2.One);
                uint fill = U32(rgb with { W = 0.85f });
                uint edge = U32(new Vector4(rgb.X * 0.4f, rgb.Y * 0.4f, rgb.Z * 0.4f, 0.9f));
                if (piece.Shell)
                {
                    float wall = Math.Min(Math.Max((float)(piece.WallM * ppm), 1f), Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                    draw.AddRectFilled(min, max, U32(rgb with { W = 0.15f }));
                    draw.AddRectFilled(min, new Vector2(max.X, min.Y + wall), fill);
                    draw.AddRectFilled(new Vector2(min.X, max.Y - wall), max, fill);
                    draw.AddRectFilled(new Vector2(min.X, min.Y + wall), new Vector2(min.X + wall, max.Y - wall), fill);
                    draw.AddRectFilled(new Vector2(max.X - wall, min.Y + wall), new Vector2(max.X, max.Y - wall), fill);
                }
                else
                {
                    draw.AddRectFilled(min, max, fill);
                }
                draw.AddRect(min, max, edge);
            }

            draw.AddText(origin + new Vector2(6, 4), U32(new Vector4(0.85f, 0.85f, 0.85f, 1)), "side, looking north: east ->   up ^");
            ScaleBar(draw, origin, size, ppm, size.X / ppm);
            draw.PopClipRect();

            if (!hovered)
                return;
            var mouse = ImGui.GetMousePos();
            int index = ColonyLayoutMath.PieceAt(pieces, (mouse.X - midX) / ppm, (groundY - mouse.Y) / ppm);
            if (index >= 0)
            {
                var masses = ComponentDetailPreviewMath.ZoneMasses(spec, designer.ResourceCostValues, designer.MassValue);
                ImGui.SetTooltip(ComponentDetailPreviewMath.ZoneTooltip(spec, index, masses, footprint) + $"\nSide: {FacilityElevations.RiseOf(spec.Zones[index]).Form}");
            }
        }

        static void DrawCanvas(ComponentDesigner designer, ComponentShapeSpec spec, ComponentFootprint footprint, Vector2 origin, Vector2 size, bool hovered,
            ShuttlebayPack? pack = null)
        {
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, U32(Background));

            // Leave room for the orientation label on top and the scale bar at the bottom.
            float top = ImGui.GetTextLineHeight() + 8f, bottom = 22f;
            float usableH = Math.Max(20f, size.Y - top - bottom);
            // The designer is the key: a different component (a new designer) snaps to its own scale instead of zooming.
            double targetSpan = ComponentDetailPreviewMath.ReferenceSpanM(footprint, size.X, usableH);
            double span = Zoom.Update(designer, targetSpan, ImGui.GetIO().DeltaTime, ImGui.GetFrameCount());
            var scale = new PreviewScale(span, Math.Max(size.X, 1) / span);
            double ppm = scale.PxPerM;
            var centre = new Vector2(origin.X + size.X / 2, origin.Y + top + usableH / 2);
            Vector2 S(double x, double y)
            {
                var (px, py) = ComponentDetailPreviewMath.ToScreen(x, y, centre.X, centre.Y, ppm);
                return new Vector2((float)px, (float)py);
            }

            DrawGrid(draw, origin, size, centre, scale);

            var placement = ComponentDetailPreviewMath.PlacementFor(footprint);
            var category = ShipLayoutView.ColourOf(ShipLayoutView.GroupOf(ComponentDetailPreviewMath.CategoryOf(designer)));

            // The envelope faintly behind the zones.
            var envA = S(footprint.LengthM / 2, -footprint.WidthM / 2);
            var envB = S(-footprint.LengthM / 2, footprint.WidthM / 2);
            draw.AddRectFilled(envA, envB, U32(category with { W = 0.22f }));

            var pieces = ShipLayoutShapes.Project(placement, spec);
            float minSidePx = (float)(Math.Min(footprint.LengthM, footprint.WidthM) * ppm);
            // A shuttlebay's shuttles and doors say what its zones are; their names would only print over the shuttles.
            bool names = minSidePx >= 40f && pack == null;
            foreach (var piece in pieces)
            {
                var rgb = ShipLayoutShapes.ZoneColour(piece.Zone, category);
                DrawZone(draw, S, piece, rgb, 0.82f);
                if (names)
                    ZoneName(draw, S, piece);
            }
            if (pack != null)
                DrawShuttlesAndDoors(draw, S, pieces, ppm);
            draw.AddRect(envA, envB, U32(new Vector4(0.75f, 0.8f, 0.9f, 0.95f)), 0, ImDrawFlags.None, 1.5f);

            if (ComponentDetailPreviewMath.ArmorLineOf(spec) is double line)
                DrawArmorLine(draw, spec, footprint, line, S, envA, envB, origin, size);

            var hardpoints = ShipLayoutShapes.Hardpoints(placement, spec);
            var mouse = ImGui.GetMousePos();
            ShapeHardpoint? hoveredHardpoint = null;
            foreach (var hp in hardpoints)
            {
                var p = S(hp.Point.X, hp.Point.Y);
                draw.AddQuadFilled(p + new Vector2(0, -5), p + new Vector2(5, 0), p + new Vector2(0, 5), p + new Vector2(-5, 0), U32(HardpointColour));
                draw.AddQuad(p + new Vector2(0, -5), p + new Vector2(5, 0), p + new Vector2(0, 5), p + new Vector2(-5, 0), U32(new Vector4(0, 0, 0, 0.8f)));
                if (minSidePx >= 60f && hp.Hardpoint.Id.Length > 0)
                    draw.AddText(p + new Vector2(7, -7), U32(HardpointColour with { W = 0.85f }), hp.Hardpoint.Id);
                if (hovered && Math.Abs(mouse.X - p.X) + Math.Abs(mouse.Y - p.Y) <= 6f)
                    hoveredHardpoint = hp.Hardpoint;
            }

            // Labels and scale bar.
            // A ground installation is a plan of its lot: the shape's fore is east, its port north.
            draw.AddText(origin + new Vector2(6, 4), U32(new Vector4(0.85f, 0.85f, 0.85f, 1)), spec.Site != null ? "<- east   north v" : "<- nose   port v");
            if (pack != null)
                draw.AddText(origin + new Vector2(6, 4 + ImGui.GetTextLineHeightWithSpacing()), U32(Styles.DescriptiveColor), ShuttlebayCaption(pack));
            string gridText = $"grid {ComponentDetailPreviewMath.Metres(ComponentDetailPreviewMath.GridFadeFor(scale.SpanM).LabelStepM)}";
            var gs = ImGui.CalcTextSize(gridText);
            draw.AddText(new Vector2(origin.X + size.X - gs.X - 6, origin.Y + 4), U32(Styles.DescriptiveColor), gridText);
            ScaleBar(draw, origin, size, ppm, scale.SpanM);
            draw.PopClipRect();

            if (!hovered)
                return;
            if (hoveredHardpoint != null)
            {
                ImGui.SetTooltip($"Hardpoint: {hoveredHardpoint.Id} ({hoveredHardpoint.Kind})");
                return;
            }
            var plan = ComponentDetailPreviewMath.ToPlan(mouse.X, mouse.Y, centre.X, centre.Y, ppm);
            var hit = ShipLayoutShapes.ZoneAt(pieces, plan);
            if (hit != null)
            {
                int index = spec.Zones.IndexOf(hit.Zone);
                if (index >= 0)
                {
                    var masses = ComponentDetailPreviewMath.ZoneMasses(spec, designer.ResourceCostValues, designer.MassValue);
                    ImGui.SetTooltip(ComponentDetailPreviewMath.ZoneTooltip(spec, index, masses, footprint));
                }
            }
        }

        /// <summary>"6 shuttles, 2 rows x 2 x 2 decks (top shown)": short enough for the narrow detail panel.</summary>
        internal static string ShuttlebayCaption(ShuttlebayPack pack)
        {
            string decks = pack.Decks == 1 ? "1 deck" : pack.Decks + " decks (top shown)";
            string rows = pack.Rows == 1 ? "1 row" : pack.Rows + " rows";
            string shuttles = pack.Count == 1 ? "1 shuttle" : pack.Count + " shuttles";
            return $"{shuttles}, {rows} x {pack.SideBySide} x {decks}";
        }

        /// <summary>
        /// Over a shuttlebay's zones: each shuttle as a shuttle seen from above (body, nose inboard, wings at the tail by its door)
        /// and each door zone as a split door (a heavy edge and its split), so the count and the doors read at a glance.
        /// </summary>
        static void DrawShuttlesAndDoors(ImDrawListPtr draw, Func<double, double, Vector2> s, IReadOnlyList<ZonePiece> pieces, double ppm)
        {
            uint hull = U32(new Vector4(0.92f, 0.94f, 0.98f, 0.95f));
            uint edge = U32(new Vector4(0.1f, 0.12f, 0.16f, 0.9f));
            uint doorColour = U32(new Vector4(1.0f, 0.72f, 0.25f, 0.95f));
            foreach (var piece in pieces)
            {
                var b = piece.Bounds;
                if (piece.Zone.Id == "shuttle")
                {
                    // Across the ship (Y) is its length; it points inboard: a port row to starboard, the single row to port.
                    double dir = b.Centre.Y > 1e-6 ? -1 : 1;
                    double tail = dir > 0 ? b.Centre.Y - b.Width / 2 : b.Centre.Y + b.Width / 2;
                    double len = b.Width * 0.92, half = b.Length * 0.22, cx = b.Centre.X;
                    double t0 = tail + dir * b.Width * 0.04, noseStart = t0 + dir * len * 0.72, tip = t0 + dir * len;
                    var body = new[] { s(cx - half, t0), s(cx + half, t0), s(cx + half, noseStart), s(cx, tip), s(cx - half, noseStart) };
                    draw.AddConvexPolyFilled(ref body[0], body.Length, hull);
                    draw.AddPolyline(ref body[0], body.Length, edge, ImDrawFlags.Closed, 1f);
                    foreach (int side in new[] { -1, 1 })
                    {
                        var wing = new[] { s(cx + side * half, t0 + dir * len * 0.05), s(cx + side * b.Length * 0.46, t0 + dir * len * 0.05),
                            s(cx + side * half, t0 + dir * len * 0.45) };
                        draw.AddTriangleFilled(wing[0], wing[1], wing[2], hull);
                        draw.AddTriangle(wing[0], wing[1], wing[2], edge);
                    }
                }
                else if (Pulsar4X.Ships.Layout.BayDoorSpans.IsDoorZone(piece.Zone.Id))
                {
                    var a = s(b.MinX, b.Centre.Y);
                    var c = s(b.MaxX, b.Centre.Y);
                    float thick = Math.Max(3f, (float)(b.Width * ppm));
                    draw.AddLine(a, c, doorColour, thick);
                    var mid = s(b.Centre.X, b.Centre.Y);
                    draw.AddLine(mid - new Vector2(0, thick), mid + new Vector2(0, thick), edge, 1.5f);
                }
            }
        }

        /// <summary>The metre grid: the finer and coarser spacings faded by <see cref="ComponentDetailPreviewMath.GridFadeFor"/>, then the axes.</summary>
        static void DrawGrid(ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 centre, PreviewScale scale)
        {
            var fade = ComponentDetailPreviewMath.GridFadeFor(scale.SpanM);
            GridLines(draw, origin, size, centre, (float)(fade.FineStepM * scale.PxPerM), (float)(0.07 * fade.FineAlpha));
            GridLines(draw, origin, size, centre, (float)(fade.CoarseStepM * scale.PxPerM), (float)(0.07 * fade.CoarseAlpha));
            uint axis = U32(new Vector4(1, 1, 1, 0.18f));
            draw.AddLine(new Vector2(centre.X, origin.Y), new Vector2(centre.X, origin.Y + size.Y), axis);
            draw.AddLine(new Vector2(origin.X, centre.Y), new Vector2(origin.X + size.X, centre.Y), axis);
        }

        /// <summary>One grid spacing of <paramref name="px"/> pixels out from the centre, skipping the axes; nothing when too fine or faded out.</summary>
        static void GridLines(ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 centre, float px, float alpha)
        {
            if (px < 4f || alpha <= 0.002f)
                return;
            uint minor = U32(new Vector4(1, 1, 1, alpha));
            for (int i = 1; ; i++)
            {
                float dx = i * px;
                if (dx > size.X / 2 + px)
                    break;
                draw.AddLine(new Vector2(centre.X + dx, origin.Y), new Vector2(centre.X + dx, origin.Y + size.Y), minor);
                draw.AddLine(new Vector2(centre.X - dx, origin.Y), new Vector2(centre.X - dx, origin.Y + size.Y), minor);
            }
            for (int i = 1; ; i++)
            {
                float dy = i * px;
                if (dy > size.Y / 2 + px)
                    break;
                draw.AddLine(new Vector2(origin.X, centre.Y + dy), new Vector2(origin.X + size.X, centre.Y + dy), minor);
                draw.AddLine(new Vector2(origin.X, centre.Y - dy), new Vector2(origin.X + size.X, centre.Y - dy), minor);
            }
        }

        internal static void DrawZone(ImDrawListPtr draw, Func<double, double, Vector2> s, ZonePiece piece, Vector4 rgb, float alpha)
        {
            var r = piece.Bounds;
            var a = s(r.MaxX, r.MinY);
            var b = s(r.MinX, r.MaxY);
            var min = Vector2.Min(a, b);
            var max = Vector2.Max(a, b);
            uint fill = U32(rgb with { W = alpha });
            uint edge = U32(new Vector4(rgb.X * 0.45f, rgb.Y * 0.45f, rgb.Z * 0.45f, 0.9f));
            if (piece.OutlineM is { } outline)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i + 1 < outline.Length; i += 2)
                        draw.PathLineTo(s(outline[i], outline[i + 1]));
                    if (pass == 0)
                        draw.PathFillConcave(fill);
                    else
                        draw.PathStroke(edge, ImDrawFlags.Closed, 1f);
                }
                return;
            }
            switch (piece.Zone.Op)
            {
                case ZoneOp.Disc:
                {
                    var c = (min + max) / 2;
                    var radius = (max - min) / 2;
                    int segments = (int)Math.Clamp(Math.Max(radius.X, radius.Y) * 1.2f, 12f, 96f);
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int i = 0; i < segments; i++)
                        {
                            double angle = i * Math.PI * 2 / segments;
                            draw.PathLineTo(c + new Vector2(radius.X * (float)Math.Cos(angle), radius.Y * (float)Math.Sin(angle)));
                        }
                        if (pass == 0)
                            draw.PathFillConvex(fill);
                        else
                            draw.PathStroke(edge, ImDrawFlags.Closed, 1f);
                    }
                    break;
                }
                case ZoneOp.Shell:
                {
                    float scale = max.X - min.X > 0 && r.Length > 0 ? (float)((max.X - min.X) / r.Length) : 1f;
                    float rim = Math.Min(Math.Max((float)piece.RimM * scale, 1f), Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                    draw.AddRectFilled(min, new Vector2(max.X, min.Y + rim), fill);
                    draw.AddRectFilled(new Vector2(min.X, max.Y - rim), max, fill);
                    draw.AddRectFilled(new Vector2(min.X, min.Y + rim), new Vector2(min.X + rim, max.Y - rim), fill);
                    draw.AddRectFilled(new Vector2(max.X - rim, min.Y + rim), new Vector2(max.X, max.Y - rim), fill);
                    draw.AddRect(min, max, edge);
                    if (rim >= 2f)
                        draw.AddRect(min + new Vector2(rim, rim), max - new Vector2(rim, rim), edge);
                    break;
                }
                default:
                    draw.AddRectFilled(min, max, fill);
                    draw.AddRect(min, max, edge);
                    break;
            }
        }

        static void ZoneName(ImDrawListPtr draw, Func<double, double, Vector2> s, ZonePiece piece)
        {
            string text = piece.Zone.Id;
            if (text.Length == 0)
                return;
            var r = piece.Bounds;
            var min = Vector2.Min(s(r.MaxX, r.MinY), s(r.MinX, r.MaxY));
            var max = Vector2.Max(s(r.MaxX, r.MinY), s(r.MinX, r.MaxY));
            var textSize = ImGui.CalcTextSize(text);
            if (textSize.X + 4f > max.X - min.X || textSize.Y + 2f > max.Y - min.Y)
                return;
            var at = (min + max) / 2 - textSize / 2;
            draw.AddText(at + new Vector2(1f, 1f), U32(new Vector4(0f, 0f, 0f, 0.9f)), text);
            draw.AddText(at, U32(new Vector4(1f, 1f, 1f, 0.95f)), text);
        }

        /// <summary>The hull armour line across the part, with the exposed outside portion tinted and labelled.</summary>
        static void DrawArmorLine(ImDrawListPtr draw, ComponentShapeSpec spec, ComponentFootprint footprint, double line,
            Func<double, double, Vector2> s, Vector2 envA, Vector2 envB, Vector2 origin, Vector2 size)
        {
            float x = s((line - 0.5) * footprint.LengthM, 0).X;
            bool aft = ComponentDetailPreviewMath.ExposedAft(spec);
            // Nose left: the aft side is to the right of the line, the fore side to the left.
            float outA = aft ? x : envA.X;
            float outB = aft ? envB.X : x;
            if (outB > outA)
                draw.AddRectFilled(new Vector2(outA, envA.Y), new Vector2(outB, envB.Y), U32(ArmorColour with { W = 0.16f }));
            float top = Math.Max(origin.Y + ImGui.GetTextLineHeight() + 6f, envA.Y - 10f);
            float bottom = Math.Min(origin.Y + size.Y - 20f, envB.Y + 10f);
            uint c = U32(ArmorColour);
            for (float y = top; y < bottom; y += 8f)
                draw.AddLine(new Vector2(x, y), new Vector2(x, Math.Min(y + 5f, bottom)), c, 2f);
            var label = ImGui.CalcTextSize("armour");
            draw.AddText(new Vector2(x - label.X / 2, top - label.Y), c, "armour");
            var outLabel = "outside";
            var os = ImGui.CalcTextSize(outLabel);
            float ox = aft ? (x + envB.X) / 2 : (envA.X + x) / 2;
            if (Math.Abs(outB - outA) > os.X + 4f)
                draw.AddText(new Vector2(ox - os.X / 2, envB.Y + 2f), U32(ArmorColour with { W = 0.9f }), outLabel);
        }

        static void ScaleBar(ImDrawListPtr draw, Vector2 origin, Vector2 size, double ppm, double spanM)
        {
            double m = ComponentDetailPreviewMath.ScaleBarM(spanM);
            float px = (float)(m * ppm);
            var a = origin + new Vector2(8f, size.Y - 10f);
            uint colour = U32(new Vector4(0.85f, 0.85f, 0.85f, 0.9f));
            draw.AddLine(a, a + new Vector2(px, 0), colour, 2f);
            draw.AddLine(a + new Vector2(0, -4f), a + new Vector2(0, 2f), colour, 1f);
            draw.AddLine(a + new Vector2(px, -4f), a + new Vector2(px, 2f), colour, 1f);
            draw.AddText(a + new Vector2(px + 4f, -8f), colour, ComponentDetailPreviewMath.Metres(m));
        }

        static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    }
}


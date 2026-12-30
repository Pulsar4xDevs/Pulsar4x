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
    /// The read-only component detail preview in the Component Designer: the part or facility being designed, its size in metres
    /// over a 3D view of it. It follows the sliders. Where there is no 3D view to show, a short note says so. Nothing here edits anything.
    /// </summary>
    internal static class ComponentDetailPreview
    {
        static readonly Model3DView View3D = new();

        /// <summary>Dev autotest: the 3D view, for its camera.</summary>
        internal static Model3DView AutotestView3D => View3D;
        static ReplayModel3D? _model3D;
        static ComponentDesigner? _framed;
        static (ComponentDesigner Designer, double Volume, double Length, double Width, double Depth, long Mass, ComponentShapeSpec Spec)? _model3DKey;

        /// <param name="data">The game's mod data, for the 3D view; without it there is none.</param>
        public static void Draw(ComponentDesigner designer, ComponentTemplateBlueprint template, ModDataStore? data)
        {
            DisplayHelpers.Header("Component Detail",
                "A read-only 3D preview of the part being designed.\n\n" +
                "It follows the sliders: the size shown is the part's own size in metres from its current volume.");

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

            if (data == null)
            {
                Note(ComponentDetailPreviewMath.NoPreviewNote(false, false)!);
                return;
            }
            Draw3D(designer, template, spec, footprint, data);
        }

        static void Note(string text)
        {
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            PlainText.Wrapped(text);
            ImGui.PopStyleColor();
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
            if (_model3DKey != key)
            {
                try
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
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // A shape that cannot be built is noted in place of the view, and tried again once it changes.
                    _model3D = null;
                }
                _model3DKey = key;
            }
            if (ComponentDetailPreviewMath.NoPreviewNote(true, _model3D != null && (_model3D.Modules.Count > 0 || _model3D.Plates.Count > 0)) is { } note)
            {
                Note(note);
                return;
            }
            var model = _model3D!;
            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(Math.Max(60f, avail.X), Math.Max(90f, avail.Y - 2f));
            string caption = spec.Site != null
                ? FormattableString.Invariant($"{footprint.LengthM:0.##} x {footprint.WidthM:0.##} x {footprint.DepthM:0.##} m, {model.Modules.Count} pieces (east +X, north +Y)")
                : FormattableString.Invariant($"{model.LengthM:0.##} x {model.BeamM:0.##} x {model.HeightM:0.##} m, {model.Modules.Sum(m => m.Solids?.Count ?? 0)} solids");
            View3D.Display("component-3d", model, size, caption, _framed != designer);
            _framed = designer;
        }

        /// <summary>One zone of a shape in plan, for the missile stack.</summary>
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

        static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    }
}

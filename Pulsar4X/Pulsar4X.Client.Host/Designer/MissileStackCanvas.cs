using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The missile designer's axial side view, to scale: nose left, like the ship layout canvas (<see cref="PlanTransform"/>), a
    /// finless casing with its rounded nose, every section coloured like the ship layout canvas and cut into its component's Shape
    /// zones (as the Component Designer's detail preview draws them, curving in with the nose), the fuel tank as propellant
    /// inside its walls, dimensions, a scale bar, a legend and a tooltip per section. A payload bay that carries other
    /// ordnance draws the child missile inside it. When the stack's size changes while the same draft is shown (the fuel, a
    /// part), the view zooms to the new fit over a fraction of a second (<see cref="PreviewZoomAnimator"/>) instead of popping;
    /// another draft, or reopening the window, snaps to its fit. Read only.
    /// </summary>
    public static class MissileStackCanvas
    {
        const float Margin = 30f;

        static readonly Vector4 Background = new(0.06f, 0.07f, 0.09f, 1f);
        static readonly Vector4 Casing = new(0.80f, 0.84f, 0.90f, 1f);
        static readonly Vector4 Skin = new(0.30f, 0.33f, 0.38f, 1f);

        /// <summary>Fuel tank wall thickness as a share of the body radius.</summary>
        const double TankWall = 0.08;

        static readonly PreviewZoomAnimator Zoom = new();

        /// <summary>Draws the stack. <paramref name="zoomKey"/> is the draft shown: the zoom eases while it stays the same object and snaps when it changes.</summary>
        public static void Display(string id, MissileStackGeometry geometry, Vector2 size, object zoomKey)
        {
            var draw = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton(id, size);
            bool hovered = ImGui.IsItemHovered();

            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, ImGui.GetColorU32(Background));
            if (geometry.Length_m <= 0 || geometry.Diameter_m <= 0 || geometry.Sections.Count == 0)
            {
                draw.AddText(origin + new Vector2(10f, 10f), ImGui.GetColorU32(Styles.DescriptiveColor), "Add missile parts to see the stack.");
                draw.PopClipRect();
                return;
            }

            var fit = ShipLayoutView.Fit(geometry.Bounds, origin, size, Margin);
            double scale = Zoom.Update(zoomKey, fit.Scale, ImGui.GetIO().DeltaTime, ImGui.GetFrameCount());
            var t = ShipLayoutView.Centre(geometry.Bounds, origin, size, (float)scale);
            var plan = t.ToPlan(ImGui.GetMousePos());
            var hit = hovered ? MissileStackView.SectionAt(geometry, plan) : null;

            draw.AddLine(t.ToScreen(-1000, 0), t.ToScreen(geometry.Length_m + 1000, 0), ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.08f)), 1f);
            DrawStack(draw, t, geometry, hit, labels: true);
            Dimensions(draw, t, geometry);
            ShipLayoutEditor.ScaleBar(draw, t, origin, size);
            var nose = t.ToScreen(geometry.Length_m, 0) - new Vector2(ImGui.CalcTextSize("NOSE").X + 8f, ImGui.GetTextLineHeight() / 2);
            draw.AddText(nose, ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.3f, 1f)), "NOSE");
            Legend(draw, origin, size, geometry);
            draw.PopClipRect();

            if (hit != null)
                Tooltip(hit);
        }

        /// <summary>Draws one stack (sections, their zones, casing). Called again, shifted and smaller, for a payload bay's child.</summary>
        static void DrawStack(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry geometry, PlacedSection? hit, bool labels)
        {
            foreach (var placed in geometry.Sections)
            {
                bool isHover = ReferenceEquals(placed, hit);
                var colour = ShipLayoutView.ColourOf(MissileStackView.ColourGroupOf(placed.Section.Kind));
                var points = geometry.SliceOutline(placed.TailX_m, placed.NoseX_m).Select(t.ToScreen).ToArray();
                if (points.Length < 3)
                    continue;

                if (placed.Section.Kind == MissileSectionKind.Fuel)
                    DrawFuelTank(draw, t, geometry, placed, colour, points);
                else if (placed.Section.Shape is { } shape && shape.Zones.Count > 0)
                    DrawZones(draw, t, geometry, placed, shape, colour, points);
                else
                    draw.AddConvexPolyFilled(ref points[0], points.Length, ImGui.GetColorU32(colour with { W = 0.70f }));

                if (isHover)
                    draw.AddConvexPolyFilled(ref points[0], points.Length, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.15f)));
                draw.AddPolyline(ref points[0], points.Length,
                    ImGui.GetColorU32(isHover ? new Vector4(1f, 1f, 1f, 1f) : new Vector4(0f, 0f, 0f, 0.6f)), ImDrawFlags.Closed, isHover ? 2f : 1f);

                foreach (var child in placed.Section.Children)
                    DrawChild(draw, t, geometry, placed, child);

                if (!labels)
                    continue;
                string label = placed.Section.Count > 1 ? $"{placed.Section.Label} x{placed.Section.Count}" : placed.Section.Label;
                if (placed.Section.Children.Count > 0)
                    label = $"x{placed.Section.ChildCount}";
                var (a, b) = t.ToScreen(RectM.FromMinMax(placed.TailX_m, -geometry.Radius_m, placed.NoseX_m, geometry.Radius_m));
                var textSize = ImGui.CalcTextSize(label);
                if (textSize.X + 6f < b.X - a.X && textSize.Y + 4f < b.Y - a.Y)
                {
                    var at = placed.Section.Children.Count > 0 ? new Vector2((a.X + b.X) / 2 - textSize.X / 2, b.Y - textSize.Y - 2f) : (a + b) / 2 - textSize / 2;
                    draw.AddRectFilled(at - new Vector2(2f, 1f), at + textSize + new Vector2(2f, 1f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)));
                    draw.AddText(at, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.95f)), label);
                }
            }

            var outline = geometry.SliceOutline(0, geometry.Length_m).Select(t.ToScreen).ToArray();
            if (outline.Length >= 3)
                draw.AddPolyline(ref outline[0], outline.Length, ImGui.GetColorU32(Casing), ImDrawFlags.Closed, 2f);
        }

        /// <summary>
        /// The section's Shape zones, projected into its length and designed diameter as the detail preview projects them. Zones
        /// wholly in the cylinder keep their own look; in the nose each is clipped to the casing so it follows the curve.
        /// </summary>
        static void DrawZones(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry geometry, PlacedSection placed, ComponentShapeSpec shape,
            Vector4 colour, Vector2[] slice)
        {
            // The casing skin behind a part narrower than the body.
            draw.AddConvexPolyFilled(ref slice[0], slice.Length, ImGui.GetColorU32(Skin with { W = 0.9f }));

            double scale = placed.Section.Length_m > 0 ? placed.Length_m / placed.Section.Length_m : 1;
            double width = placed.Section.Diameter_m > 0 ? Math.Min(placed.Section.Diameter_m * scale, geometry.Diameter_m) : geometry.Diameter_m;
            var placement = new SlotPlacement
            {
                SlotId = "missile-section",
                ComponentDesignId = placed.Section.ComponentDesignId ?? "",
                RectM = RectM.FromMinMax(placed.TailX_m, -width / 2, placed.NoseX_m, width / 2),
                RotationDeg = 0,
            };
            bool inNose = placed.NoseX_m > geometry.Length_m - geometry.NoseLength_m + 1e-9;
            foreach (var piece in ShipLayoutShapes.Project(placement, shape))
            {
                var rgb = ShipLayoutShapes.ZoneColour(piece.Zone, colour);
                if (!inNose)
                {
                    ComponentDetailPreview.DrawZone(draw, t.ToScreen, piece, rgb, 0.85f);
                    continue;
                }
                var clipped = geometry.ClipToCasing(piece.Bounds).Select(t.ToScreen).ToArray();
                if (clipped.Length < 3)
                    continue;
                draw.AddConvexPolyFilled(ref clipped[0], clipped.Length, ImGui.GetColorU32(rgb with { W = 0.85f }));
                draw.AddPolyline(ref clipped[0], clipped.Length, ImGui.GetColorU32(new Vector4(rgb.X * 0.45f, rgb.Y * 0.45f, rgb.Z * 0.45f, 0.9f)), ImDrawFlags.Closed, 1f);
            }
        }

        /// <summary>The fuel tank: its walls in the tank colour and the propellant filling the inside.</summary>
        static void DrawFuelTank(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry geometry, PlacedSection placed, Vector4 colour, Vector2[] slice)
        {
            draw.AddConvexPolyFilled(ref slice[0], slice.Length, ImGui.GetColorU32(colour with { W = 0.45f }));
            double wall = Math.Min(TankWall * geometry.Radius_m, placed.Length_m / 4);
            var inside = RectM.FromMinMax(placed.TailX_m + wall, -geometry.Radius_m + wall, placed.NoseX_m - wall, geometry.Radius_m - wall);
            var propellant = geometry.ClipToCasing(inside).Select(t.ToScreen).ToArray();
            if (propellant.Length >= 3)
                draw.AddConvexPolyFilled(ref propellant[0], propellant.Length, ImGui.GetColorU32(colour with { W = 0.9f }));
        }

        /// <summary>
        /// The child ordnance of a payload bay, at true size (shrunk only when it would not fit in 80% of the bay's length and
        /// diameter), centred in the bay.
        /// </summary>
        static void DrawChild(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry parent, PlacedSection bay, MissileStack child)
        {
            if (child.Length_m <= 0 || child.Diameter_m <= 0)
                return;
            double bayScale = bay.Section.Length_m > 0 ? bay.Length_m / bay.Section.Length_m : 1;
            double scale = Math.Min(bayScale, Math.Min(bay.Length_m * 0.8 / child.Length_m, parent.Diameter_m * 0.8 / child.Diameter_m));
            var childGeometry = MissileStackView.Layout(child, scale);
            double offsetX = bay.TailX_m + (bay.Length_m - childGeometry.Length_m) / 2;
            var shifted = t with { MaxX = t.MaxX - offsetX };
            DrawStack(draw, shifted, childGeometry, null, labels: false);
        }

        static void Dimensions(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry geometry)
        {
            uint colour = ImGui.GetColorU32(Styles.NeutralColor);
            // Below the stack: +Y is down the screen (see PlanTransform).
            double y = geometry.Radius_m;
            var a = t.ToScreen(0, y) + new Vector2(0, 8f);
            var b = t.ToScreen(geometry.Length_m, y) + new Vector2(0, 8f);
            draw.AddLine(a, b, colour, 1f);
            draw.AddLine(a + new Vector2(0, -4f), a + new Vector2(0, 4f), colour, 1f);
            draw.AddLine(b + new Vector2(0, -4f), b + new Vector2(0, 4f), colour, 1f);
            string len = $"L {geometry.Length_m:0.###} m";
            var lenSize = ImGui.CalcTextSize(len);
            draw.AddText(new Vector2((a.X + b.X) / 2 - lenSize.X / 2, a.Y + 2f), colour, len);

            var (top, bottom) = t.ToScreen(RectM.FromMinMax(geometry.Length_m * 0.5, -geometry.Radius_m, geometry.Length_m * 0.5, geometry.Radius_m));
            draw.AddLine(top, bottom, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.25f)), 1f);
            string dia = $"Ø {geometry.Diameter_m * 1000:0} mm";
            draw.AddText(top + new Vector2(4f, -ImGui.GetTextLineHeight() - 2f), colour, dia);
        }

        static void Legend(ImDrawListPtr draw, Vector2 origin, Vector2 size, MissileStackGeometry geometry)
        {
            var kinds = geometry.Sections.Select(s => s.Section.Kind).Distinct().OrderBy(k => (int)k).ToList();
            float lineHeight = ImGui.GetTextLineHeight();
            if (size.X < 320f || size.Y < kinds.Count * (lineHeight + 1f) + 30f)
                return;
            var at = origin + new Vector2(size.X - 128f, 4f);
            foreach (var kind in kinds)
            {
                draw.AddRectFilled(at + new Vector2(0, 3f), at + new Vector2(9f, lineHeight - 2f),
                    ImGui.GetColorU32(ShipLayoutView.ColourOf(MissileStackView.ColourGroupOf(kind))));
                draw.AddText(at + new Vector2(13f, 0), ImGui.GetColorU32(Styles.NeutralColor), MissileStackView.LabelOf(kind));
                at.Y += lineHeight + 1f;
            }
        }

        static void Tooltip(PlacedSection placed)
        {
            var s = placed.Section;
            ImGui.BeginTooltip();
            ImGui.Text(s.Count > 1 ? $"{s.Label} x{s.Count}" : s.Label);
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.Text($"Section: {MissileStackView.LabelOf(s.Kind)}");
            ImGui.Text($"Mass: {s.Mass_kg:0.##} kg");
            ImGui.Text($"From {placed.TailX_m:0.###} m to {placed.NoseX_m:0.###} m from the tail ({placed.Length_m:0.###} m)");
            if (s.Kind == MissileSectionKind.PayloadBay)
            {
                if (s.Children.Count == 0)
                    ImGui.Text(s.ChildCount > 0 ? $"Carries {s.ChildCount} x (unknown design)" : "Empty bay");
                foreach (var child in s.Children)
                    ImGui.Text($"Carries {s.ChildCount} x {child.Name} ({child.Mass_kg:0.#} kg each)");
            }
            ImGui.PopStyleColor();
            ImGui.EndTooltip();
        }
    }
}

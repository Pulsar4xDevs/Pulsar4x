using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Weapons;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The missile designer's axial side view: nose left, like the ship layout canvas (<see cref="PlanTransform"/>), the casing with its nose cone and tail fins, every section
    /// coloured like the ship layout canvas, dimensions, a scale bar, a legend and a tooltip per section. A payload bay that
    /// carries other ordnance draws the child missile inside it. Read only.
    /// </summary>
    public static class MissileStackCanvas
    {
        const float Margin = 30f;

        static readonly Vector4 Background = new(0.06f, 0.07f, 0.09f, 1f);
        static readonly Vector4 Casing = new(0.80f, 0.84f, 0.90f, 1f);
        static readonly Vector4 FinFill = new(0.45f, 0.48f, 0.55f, 0.85f);

        public static void Display(string id, MissileStackGeometry geometry, Vector2 size)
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

            var t = ShipLayoutView.Fit(geometry.Bounds, origin, size, Margin);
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

        /// <summary>Draws one stack (sections, casing, fins). Called again, shifted and smaller, for a payload bay's child.</summary>
        static void DrawStack(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry geometry, PlacedSection? hit, bool labels)
        {
            foreach (var fin in geometry.Fins())
            {
                draw.AddTriangleFilled(t.ToScreen(fin.A), t.ToScreen(fin.B), t.ToScreen(fin.C), ImGui.GetColorU32(FinFill));
                draw.AddTriangle(t.ToScreen(fin.A), t.ToScreen(fin.B), t.ToScreen(fin.C), ImGui.GetColorU32(Casing), 1f);
            }

            foreach (var placed in geometry.Sections)
            {
                bool isHover = ReferenceEquals(placed, hit);
                var colour = ShipLayoutView.ColourOf(MissileStackView.ColourGroupOf(placed.Section.Kind));
                var points = geometry.SliceOutline(placed.TailX_m, placed.NoseX_m).Select(t.ToScreen).ToArray();
                if (points.Length >= 3)
                {
                    draw.AddConvexPolyFilled(ref points[0], points.Length, ImGui.GetColorU32(colour with { W = isHover ? 0.95f : 0.70f }));
                    draw.AddPolyline(ref points[0], points.Length,
                        ImGui.GetColorU32(isHover ? new Vector4(1f, 1f, 1f, 1f) : new Vector4(0f, 0f, 0f, 0.6f)), ImDrawFlags.Closed, isHover ? 2f : 1f);
                }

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
                    draw.AddText(at, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.9f)), label);
                }
            }

            var outline = geometry.SliceOutline(0, geometry.Length_m).Select(t.ToScreen).ToArray();
            if (outline.Length >= 3)
                draw.AddPolyline(ref outline[0], outline.Length, ImGui.GetColorU32(Casing), ImDrawFlags.Closed, 2f);
        }

        /// <summary>The child ordnance of a payload bay, drawn at 80% of the bay's length and inside its diameter.</summary>
        static void DrawChild(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry parent, PlacedSection bay, MissileStack child)
        {
            double length = bay.Length_m * 0.8;
            double diameter = Math.Min(length / MissileBody.LengthToDiameter, parent.Diameter_m * 0.5);
            var childGeometry = MissileStackView.Layout(child, length, diameter);
            double offsetX = bay.TailX_m + bay.Length_m * 0.1;
            var shifted = t with { MaxX = t.MaxX - offsetX };
            DrawStack(draw, shifted, childGeometry, null, labels: false);
        }

        static void Dimensions(ImDrawListPtr draw, PlanTransform t, MissileStackGeometry geometry)
        {
            uint colour = ImGui.GetColorU32(Styles.NeutralColor);
            // Below the stack: +Y is down the screen (see PlanTransform).
            double y = geometry.Radius_m + geometry.FinSpan_m;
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

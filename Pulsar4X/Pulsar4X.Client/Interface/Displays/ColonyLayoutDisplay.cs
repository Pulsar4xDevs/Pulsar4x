using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The colony window's Layout tab: the colony's installations on their surface strip, top-down with north up. Each lot is a
    /// grid of copies of its facility drawn with the facility's shape zones in its kind's colour. Wheel zooms about the mouse,
    /// dragging pans, Fit shows the whole strip; hover a facility for its name and stats and the zone under the mouse.
    /// Far out, cells and then whole lots are drawn as plain rectangles, so a colony with many installations stays cheap.
    /// </summary>
    public sealed class ColonyLayoutDisplay
    {
        static readonly Vector4 Ground = new(0.10f, 0.09f, 0.08f, 1f);

        int _colonyId = -1;
        bool _fit = true;
        ColonyLayoutCamera _camera;

        public void Display(int colonyId, ColonyLayoutView view)
        {
            if (colonyId != _colonyId)
            {
                _colonyId = colonyId;
                _fit = true;
            }
            int installed = view.Lots.Sum(l => l.Count);
            if (view.Lots.Count == 0)
            {
                ImGui.TextColored(Styles.DescriptiveColor, "No installations.");
                return;
            }
            ImGui.Text($"{installed:N0} installations of {view.Lots.Count} designs on a strip {ColonyLayoutMath.Metres(view.LengthM)} x {ColonyLayoutMath.Metres(view.WidthM)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Fit"))
                _fit = true;
            ImGui.SameLine();
            ImGui.TextColored(Styles.DescriptiveColor, "(wheel: zoom, drag: pan, hover: details)");

            var avail = ImGui.GetContentRegionAvail();
            var size = new Vector2(Math.Max(100f, avail.X), Math.Max(120f, avail.Y - 2f));
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##colony-layout-canvas", size);
            bool hovered = ImGui.IsItemHovered();
            float cx = origin.X + size.X / 2, cy = origin.Y + size.Y / 2;

            if (_fit)
            {
                _camera = ColonyLayoutMath.Fit(view, size.X, size.Y);
                _fit = false;
            }
            var io = ImGui.GetIO();
            if (hovered && io.MouseWheel != 0)
            {
                var (wx, wy) = _camera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                _camera = ColonyLayoutMath.ZoomAbout(_camera, Math.Pow(1.2, io.MouseWheel), wx, wy);
            }
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                var d = io.MouseDelta;
                _camera = _camera with { CentreX = _camera.CentreX - d.X / _camera.PxPerM, CentreY = _camera.CentreY + d.Y / _camera.PxPerM };
            }

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, U32(Ground));
            DrawGrid(draw, origin, size, cx, cy);

            var strip0 = _camera.ToScreen(-view.LengthM / 2, view.WidthM / 2, cx, cy);
            var strip1 = _camera.ToScreen(view.LengthM / 2, -view.WidthM / 2, cx, cy);
            draw.AddRect(strip0, strip1, U32(new Vector4(1, 1, 1, 0.25f)));

            foreach (var lot in view.Lots)
                DrawLot(draw, lot, origin, size, cx, cy);

            ScaleBar(draw, origin, size);
            draw.PopClipRect();

            if (hovered)
            {
                var (wx, wy) = _camera.ToWorld(io.MousePos.X, io.MousePos.Y, cx, cy);
                if (ColonyLayoutMath.HitTest(view, wx, wy) is { } hit)
                    ImGui.SetTooltip(ColonyLayoutMath.Tooltip(hit));
            }
        }

        void DrawLot(ImDrawListPtr draw, ColonyLotView lot, Vector2 origin, Vector2 size, float cx, float cy)
        {
            var a = _camera.ToScreen(lot.MinX, lot.MinY + lot.WidthM, cx, cy);
            var b = _camera.ToScreen(lot.MinX + lot.LengthM, lot.MinY, cx, cy);
            if (b.X < origin.X || a.X > origin.X + size.X || b.Y < origin.Y || a.Y > origin.Y + size.Y)
                return; // off the canvas
            var kind = ColonyLayoutMath.KindColour(lot.Kind);
            float cellPx = (float)(Math.Min(lot.CellLengthM, lot.CellWidthM) * _camera.PxPerM);
            draw.AddRectFilled(a, b, U32(kind with { W = cellPx < ColonyLayoutMath.CellDetailPx ? 0.7f : 0.10f }));
            draw.AddRect(a, b, U32(kind with { W = 0.6f }));

            if (cellPx >= ColonyLayoutMath.CellDetailPx)
            {
                foreach (var cell in lot.Cells)
                {
                    if (cellPx < ColonyLayoutMath.ZoneDetailPx)
                    {
                        var c0 = _camera.ToScreen(cell.CentreX - lot.CellLengthM / 2, cell.CentreY + lot.CellWidthM / 2, cx, cy);
                        var c1 = _camera.ToScreen(cell.CentreX + lot.CellLengthM / 2, cell.CentreY - lot.CellWidthM / 2, cx, cy);
                        draw.AddRectFilled(c0, c1, U32(kind with { W = 0.8f }));
                        continue;
                    }
                    for (int i = 0; i < lot.Zones.Count; i++)
                        DrawZone(draw, lot.Zones[i], ColonyLayoutMath.ZoneColour(lot.Zones[i], i, kind), cell.CentreX, cell.CentreY, cx, cy);
                }
            }

            string label = ColonyLayoutMath.LotLabel(lot);
            var textSize = ImGui.CalcTextSize(label);
            if (textSize.X + 4f <= b.X - a.X && textSize.Y + 2f <= b.Y - a.Y)
            {
                var at = new Vector2(a.X + 2f, a.Y - textSize.Y - 1f);
                if (at.Y < origin.Y)
                    at.Y = a.Y + 1f;
                draw.AddText(at + new Vector2(1, 1), U32(new Vector4(0, 0, 0, 0.9f)), label);
                draw.AddText(at, U32(new Vector4(1, 1, 1, 0.95f)), label);
            }
        }

        void DrawZone(ImDrawListPtr draw, ColonyZoneView zone, Vector4 rgb, double cellX, double cellY, float cx, float cy)
        {
            var min = _camera.ToScreen(cellX + zone.MinX, cellY + zone.MaxY, cx, cy);
            var max = _camera.ToScreen(cellX + zone.MaxX, cellY + zone.MinY, cx, cy);
            uint fill = U32(rgb with { W = 0.85f });
            uint edge = U32(new Vector4(rgb.X * 0.4f, rgb.Y * 0.4f, rgb.Z * 0.4f, 0.9f));
            switch (zone.Op)
            {
                case "disc":
                case "bell":
                {
                    var c = (min + max) / 2;
                    var r = (max - min) / 2;
                    int segments = (int)Math.Clamp(Math.Max(r.X, r.Y) * 1.2f, 10f, 64f);
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int i = 0; i < segments; i++)
                        {
                            double angle = i * Math.PI * 2 / segments;
                            draw.PathLineTo(c + new Vector2(r.X * (float)Math.Cos(angle), r.Y * (float)Math.Sin(angle)));
                        }
                        if (pass == 0)
                            draw.PathFillConvex(fill);
                        else
                            draw.PathStroke(edge, ImDrawFlags.Closed, 1f);
                    }
                    break;
                }
                case "shell":
                {
                    float rim = Math.Min(Math.Max((float)(zone.RimM * _camera.PxPerM), 1f), Math.Min(max.X - min.X, max.Y - min.Y) / 2);
                    draw.AddRectFilled(min, new Vector2(max.X, min.Y + rim), fill);
                    draw.AddRectFilled(new Vector2(min.X, max.Y - rim), max, fill);
                    draw.AddRectFilled(new Vector2(min.X, min.Y + rim), new Vector2(min.X + rim, max.Y - rim), fill);
                    draw.AddRectFilled(new Vector2(max.X - rim, min.Y + rim), new Vector2(max.X, max.Y - rim), fill);
                    draw.AddRect(min, max, edge);
                    break;
                }
                default:
                    draw.AddRectFilled(min, max, fill);
                    draw.AddRect(min, max, edge);
                    break;
            }
        }

        void DrawGrid(ImDrawListPtr draw, Vector2 origin, Vector2 size, float cx, float cy)
        {
            double step = ColonyLayoutMath.GridStepM(_camera.PxPerM);
            uint colour = U32(new Vector4(1, 1, 1, 0.05f));
            var (x0, y1) = _camera.ToWorld(origin.X, origin.Y, cx, cy);
            var (x1, y0) = _camera.ToWorld(origin.X + size.X, origin.Y + size.Y, cx, cy);
            for (double x = Math.Floor(x0 / step) * step; x <= x1; x += step)
            {
                float px = _camera.ToScreen(x, 0, cx, cy).X;
                draw.AddLine(new Vector2(px, origin.Y), new Vector2(px, origin.Y + size.Y), colour);
            }
            for (double y = Math.Floor(y0 / step) * step; y <= y1; y += step)
            {
                float py = _camera.ToScreen(0, y, cx, cy).Y;
                draw.AddLine(new Vector2(origin.X, py), new Vector2(origin.X + size.X, py), colour);
            }
        }

        void ScaleBar(ImDrawListPtr draw, Vector2 origin, Vector2 size)
        {
            double m = ColonyLayoutMath.GridStepM(_camera.PxPerM, 60);
            float px = (float)(m * _camera.PxPerM);
            var a = origin + new Vector2(8f, size.Y - 10f);
            uint colour = U32(new Vector4(0.85f, 0.85f, 0.85f, 0.9f));
            draw.AddLine(a, a + new Vector2(px, 0), colour, 2f);
            draw.AddLine(a + new Vector2(0, -4f), a + new Vector2(0, 2f), colour, 1f);
            draw.AddLine(a + new Vector2(px, -4f), a + new Vector2(px, 2f), colour, 1f);
            draw.AddText(a + new Vector2(px + 4f, -8f), colour, ColonyLayoutMath.Metres(m));
            draw.AddText(origin + new Vector2(6, 4), U32(new Vector4(0.85f, 0.85f, 0.85f, 1)), "N ^");
        }

        static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    }
}

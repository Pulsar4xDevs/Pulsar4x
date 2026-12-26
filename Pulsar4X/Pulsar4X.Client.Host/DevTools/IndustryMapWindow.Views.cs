using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Windows;

/// <summary>The Industry Map's views other than the flow map.</summary>
public sealed partial class IndustryMapWindow
{
    internal enum RecipeStyle { Bars, Squares, Numbers }

    const float LabelWidth = 250f;
    const float RowHeight = 26f;
    const float HeadHeight = 150f;

    int _rowsOf;
    int _inputs;
    int _style;
    int _costsOf;
    int _sort = 1;
    readonly HashSet<string> _open = new(StringComparer.Ordinal) { "Engines" };

    // ---- recipes ----

    internal void Compare(RecipeStyle style, bool goods, bool raw)
    {
        _style = (int)style;
        _rowsOf = goods ? 1 : 0;
        _inputs = raw ? 1 : 0;
    }

    void DrawRecipes(IndustryMapGraph graph)
    {
        Kit.Segmented("##industry-map-rows", ref _rowsOf, new[] { "Products", "Materials and parts" });
        ImGui.SameLine(0, 8);
        Kit.Segmented("##industry-map-inputs", ref _inputs, new[] { "Direct inputs", "Down to raw materials" });
        ImGui.SameLine(0, 8);
        Kit.Segmented("##industry-map-style", ref _style, new[] { "Bars", "Squares", "Numbers" });
        DrawKey(FamilyLabels, FamilyColours);

        bool raw = _inputs == 1;
        var rows = _rowsOf == 1 ? graph.GoodRows(raw) : graph.ProductRows(raw, _open);
        var columns = graph.ColumnsOf(rows);
        if (_style == (int)RecipeStyle.Bars)
        {
            if (ImGui.BeginChild("##industry-map-bars", ImGui.GetContentRegionAvail()))
                foreach (var row in rows)
                    DrawBarRow(graph, row, columns);
            ImGui.EndChild();
        }
        else
            DrawGrid(graph, rows, columns);
    }

    /// <summary>The row's name: a group opens and closes, anything else is picked. True with the row on screen.</summary>
    bool RowLabel(IndustryMapRow row, out Vector2 at)
    {
        at = ImGui.GetCursorScreenPos();
        float indent = row.Header || _rowsOf == 1 ? 0 : 18;
        bool group = row.Header && _graph!.Use(row.Id) == null;
        if (!ImGui.IsRectVisible(new Vector2(ImGui.GetContentRegionAvail().X, RowHeight)))
        {
            ImGui.Dummy(new Vector2(1, RowHeight));
            return false;
        }
        if (ImGui.InvisibleButton("##row-" + row.Id, new Vector2(LabelWidth - 8, RowHeight)))
        {
            Select(row.Id);
            if (group && !_open.Remove(row.Label))
                _open.Add(row.Label);
        }
        bool hover = ImGui.IsItemHovered();
        if (hover && row.Alike.Count > 0)
            Tip("The same recipe: " + string.Join(", ", row.Alike));
        var draw = ImGui.GetWindowDrawList();
        if (row.Id == _selected)
            draw.AddRectFilled(at, at + new Vector2(LabelWidth - 8, RowHeight), Kit.U32(Kit.Surface), 4f);
        if (group)
            Kit.DrawGlyph(draw, row.Open ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, at + new Vector2(7, RowHeight * 0.5f), 9f, Kit.U32(Kit.Muted));
        float text = indent + (group ? 18 : row.Header ? 18 : 4);
        Kit.TextFit(at + new Vector2(text, 5), row.Label, LabelWidth - 12 - text, hover || row.Header ? Kit.Text : Vector4.Lerp(Kit.Muted, Kit.Text, 0.5f));
        return true;
    }

    string ShareTip(IndustryMapGraph graph, IndustryMapRow row, string id, double share)
        => row.PickOne ? $"{graph.NameOf(id)}: one of the choices for {row.Label}"
            : $"{graph.NameOf(id)} is {Percent(share)} of " + (row.Header && graph.Use(row.Id) == null ? "an average item in " : "") + row.Label;

    void DrawBarRow(IndustryMapGraph graph, IndustryMapRow row, List<string> columns)
    {
        if (row.Header)
            ImGui.Dummy(new Vector2(0, 1));
        if (!RowLabel(row, out var at))
            return;
        float full = ImGui.GetContentRegionAvail().X - LabelWidth - 4;
        float x = at.X + LabelWidth;
        var draw = ImGui.GetWindowDrawList();
        foreach (var id in columns)
        {
            if (!row.Shares.TryGetValue(id, out double share))
                continue;
            float width = (float)share * full;
            Vector2 min = new(x, at.Y + 2), max = new(x + Math.Max(1f, width - 2), at.Y + RowHeight - 2);
            x += width;
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton("##part-" + row.Id + id, max - min))
                Select(id);
            bool hover = ImGui.IsItemHovered();
            if (hover)
                Tip(ShareTip(graph, row, id, share));
            var colour = FamilyColours[(int)graph.FamilyOf(id)];
            if (row.PickOne)
                draw.AddRect(min, max, Kit.U32(colour), 2f, ImDrawFlags.None, hover ? 2.5f : 1.5f);
            else
                draw.AddRectFilled(min, max, Kit.U32(Vector4.Lerp(Kit.Canvas, colour, hover ? 0.85f : 0.6f)), 2f);
            if (width > 44)
                Kit.TextFit(new Vector2(min.X + 6, min.Y + 4), graph.NameOf(id), width - 12, Kit.Text, Kit.SmallPx);
        }
        ImGui.SetCursorScreenPos(at + new Vector2(0, RowHeight));
        ImGui.Dummy(Vector2.Zero);
    }

    void DrawGrid(IndustryMapGraph graph, List<IndustryMapRow> rows, List<string> columns)
    {
        Vector2 head = ImGui.GetCursorScreenPos();
        float room = ImGui.GetContentRegionAvail().X - LabelWidth - ImGui.GetStyle().ScrollbarSize;
        float step = Math.Clamp(room / Math.Max(1, columns.Count), 14f, 34f);
        float left = head.X + LabelWidth;
        var mouse = ImGui.GetIO().MousePos;
        int over = mouse.X >= left && mouse.X < left + step * columns.Count && mouse.Y >= head.Y ? (int)((mouse.X - left) / step) : -1;
        if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows))
            over = -1;

        // The column heads stay put above the scrolling rows: a band in the family's colour, and the names on their sides.
        var draw = ImGui.GetWindowDrawList();
        for (int c = 0; c < columns.Count; c++)
        {
            float x = left + c * step;
            draw.AddRectFilled(new Vector2(x, head.Y + 2), new Vector2(x + step, head.Y + 7), Kit.U32(FamilyColours[(int)graph.FamilyOf(columns[c])]));
            ImGui.SetCursorScreenPos(new Vector2(x, head.Y));
            if (ImGui.InvisibleButton("##head-" + columns[c], new Vector2(step, HeadHeight)))
                Select(columns[c]);
            if (ImGui.IsItemHovered())
                Tip(graph.NameOf(columns[c]));
            bool lit = c == over || columns[c] == _selected;
            DrawSideways(draw, new Vector2(x + (step - Kit.BodyPx) * 0.5f, head.Y + HeadHeight - 4), graph.NameOf(columns[c]), lit ? Kit.Text : Kit.Muted, HeadHeight - 16);
        }
        ImGui.SetCursorScreenPos(head + new Vector2(0, HeadHeight));

        if (ImGui.BeginChild("##industry-map-grid", ImGui.GetContentRegionAvail()))
        {
            draw = ImGui.GetWindowDrawList();
            foreach (var row in rows)
            {
                if (!RowLabel(row, out var at))
                    continue;
                ImGui.SetCursorScreenPos(new Vector2(left, at.Y));
                ImGui.InvisibleButton("##cells-" + row.Id, new Vector2(step * columns.Count, RowHeight));
                bool hover = ImGui.IsItemHovered();
                if (ImGui.IsItemClicked() && over >= 0 && row.Shares.ContainsKey(columns[over]))
                    Select(columns[over]);
                if (hover || row.Id == _selected)
                    draw.AddRectFilled(new Vector2(left, at.Y), new Vector2(left + step * columns.Count, at.Y + RowHeight), Kit.U32(Kit.Surface));
                draw.AddLine(new Vector2(at.X, at.Y + RowHeight), new Vector2(left + step * columns.Count, at.Y + RowHeight), Kit.U32(Kit.Alpha(Kit.Line, 0.4f)));
                for (int c = 0; c < columns.Count; c++)
                {
                    Vector2 min = new(left + c * step, at.Y), max = min + new Vector2(step, RowHeight);
                    if (c == over)
                        draw.AddRectFilled(min, max, Kit.U32(Kit.Alpha(Kit.Muted, 0.1f)));
                    if (!row.Shares.TryGetValue(columns[c], out double share))
                        continue;
                    var colour = FamilyColours[(int)graph.FamilyOf(columns[c])];
                    if (hover && c == over)
                        Tip(ShareTip(graph, row, columns[c], share));
                    if (_style == (int)RecipeStyle.Squares || row.PickOne)
                    {
                        // Area, not width, is the share.
                        float side = row.PickOne ? 11f : Math.Max(3f, MathF.Sqrt((float)share) * (Math.Min(step, RowHeight) - 2));
                        Vector2 corner = (min + max - new Vector2(side)) * 0.5f;
                        if (row.PickOne)
                            draw.AddRect(corner, corner + new Vector2(side), Kit.U32(colour), 2f, ImDrawFlags.None, 2f);
                        else
                            draw.AddRectFilled(corner, corner + new Vector2(side), Kit.U32(colour), 2f);
                        continue;
                    }
                    draw.AddRectFilled(min + Vector2.One, max - Vector2.One, Kit.U32(Vector4.Lerp(Kit.Canvas, colour, 0.15f + 0.5f * MathF.Sqrt((float)share))), 2f);
                    string text = share >= 0.01 ? Math.Round(share * 100).ToString() : "<1";
                    var size = Kit.Measure(text, Kit.SmallPx);
                    Kit.TextAt((min + max - size) * 0.5f, text, Kit.Text, Kit.SmallPx);
                }
                ImGui.SetCursorScreenPos(at + new Vector2(0, RowHeight));
                ImGui.Dummy(Vector2.Zero);
            }
        }
        ImGui.EndChild();
    }

    /// <summary>Text reading upward from <paramref name="foot"/>, cut to <paramref name="length"/>.</summary>
    static void DrawSideways(ImDrawListPtr draw, Vector2 foot, string text, Vector4 colour, float length)
    {
        int first = draw.VtxBuffer.Size;
        // Laid out flat at the clip corner, where no letter is clipped away, then turned a quarter about it.
        Vector2 flat = draw.GetClipRectMin();
        Kit.TextFit(flat, text, length, colour);
        for (int i = first; i < draw.VtxBuffer.Size; i++)
        {
            var vertex = draw.VtxBuffer[i];
            Vector2 from = vertex.pos - flat;
            vertex.pos = foot + new Vector2(from.Y, -from.X);
        }
    }

    // ---- breakdown ----

    void DrawBreakdown(IndustryMapGraph graph)
    {
        var item = graph.Find(_selected) ?? (IndustryMapGraph.EndName(_selected) is { } end ? graph.InGroup(end).FirstOrDefault() : null);
        if (item == null || item.IsLeaf)
        {
            Kit.Title(item == null ? "Nothing to take apart" : item.IsProcess ? item.Name + " makes nothing of its own" : item.Name + " is a raw input");
            Kit.Small("Pick a material, a part or a product.");
            return;
        }
        Kit.Title("What goes into " + item.Name);
        Kit.Small("Left to right, each column splits the one before it by mass, until only raw inputs are left.");

        var blocks = graph.Breakdown(item.Id);
        Vector2 origin = ImGui.GetCursorScreenPos(), avail = ImGui.GetContentRegionAvail();
        float height = Math.Clamp(avail.Y * 0.55f, 160f, 520f);
        float width = avail.X / (blocks.Max(b => b.Level) + 1);
        var draw = ImGui.GetWindowDrawList();
        for (int i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            float tall = (float)block.Share * height;
            if (tall < 1.5f)
                continue;
            Vector2 min = origin + new Vector2(block.Level * width, (float)block.Top * height);
            Vector2 max = min + new Vector2(width - 2, Math.Max(1f, tall - 1.5f));
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton("##block-" + i, max - min))
                Select(block.Id);
            bool hover = ImGui.IsItemHovered();
            string name = graph.NameOf(block.Id);
            if (hover)
                Tip($"{name}: {Percent(block.Share)} of the whole");
            var colour = ColourOf(graph, block.Id);
            draw.AddRectFilled(min, max, Kit.U32(Vector4.Lerp(Kit.Canvas, colour, hover ? 0.6f : 0.4f)));
            draw.AddRectFilled(min, new Vector2(min.X + 4, max.Y), Kit.U32(colour));
            if (tall >= 16)
                Kit.TextFit(new Vector2(min.X + 10, min.Y + Math.Min(6, (tall - 14) * 0.5f)), block.Level == 0 ? name : name + "  " + Percent(block.Share), width - 18, Kit.Text, Kit.SmallPx);
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(0, height + 8));
        ImGui.Dummy(Vector2.Zero);

        var cost = graph.Cost(item.Id);
        if (ImGui.BeginChild("##industry-map-shares", ImGui.GetContentRegionAvail()) && ImGui.BeginTable("##industry-map-share-table", 3, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.PadOuterX))
        {
            foreach (var (title, parts, unit) in new[] { ("Raw inputs, a kg", cost.Raw, "kg"), ("Where the energy goes, a kg", cost.EnergyBy, "kWh"), ("Where the points go, a kg", cost.PointsBy, "pts") })
            {
                ImGui.TableNextColumn();
                Kit.Label(title);
                DrawShares(graph, parts, unit);
            }
            ImGui.EndTable();
        }
        ImGui.EndChild();
    }

    void DrawShares(IndustryMapGraph graph, IReadOnlyDictionary<string, double> parts, string unit)
    {
        var sorted = parts.Where(p => p.Value > 0).OrderByDescending(p => p.Value).ToList();
        foreach (var (id, value) in sorted.Take(8))
        {
            Vector2 at = ImGui.GetCursorScreenPos();
            float room = ImGui.GetContentRegionAvail().X - 8;
            string amount = Num(value) + " " + unit;
            if (Kit.Link(graph.NameOf(id) + "##" + unit + id, Kit.Text, Kit.SmallPx))
                Select(id);
            Kit.TextAt(at + new Vector2(room - Kit.Measure(amount, Kit.SmallPx).X, 0), amount, Kit.Muted, Kit.SmallPx);
            Kit.Bar((float)(value / sorted[0].Value), ColourOf(graph, id), room);
        }
        if (sorted.Count > 8)
            Kit.Small($"{sorted.Count - 8} more: {Num(sorted.Skip(8).Sum(p => p.Value))} {unit}");
    }

    // ---- costs ----

    void DrawCosts(IndustryMapGraph graph)
    {
        Kit.Segmented("##industry-map-costs-of", ref _costsOf, new[] { "Materials and parts", "Products" });
        ImGui.SameLine(0, 12);
        Kit.Small("A kg of each, over its whole chain. The first three scales are logarithmic. A hollow dot is the value before your changes.");
        bool goods = _costsOf == 0;
        var measures = new List<(string Name, Func<IndustryMapCost, double> Of)>
        {
            ("Raw inputs, kg", c => c.RawKg), ("Energy, kWh", c => c.EnergyKWh), ("Industry points", c => c.Points),
        };
        if (goods)
            measures.Add(("Products that need it", c => c.Reach));
        _sort = Math.Min(_sort, measures.Count - 1);
        var items = (goods ? graph.Goods.Where(g => !g.IsLeaf) : graph.Products).OrderByDescending(i => measures[_sort].Of(graph.Cost(i.Id))).ToList();
        var ranges = measures.Select(m =>
        {
            var values = items.SelectMany(i => new[] { m.Of(graph.Cost(i.Id)), m.Of(graph.OriginalCost(i.Id)) }).Where(v => v > 0).DefaultIfEmpty(1).ToList();
            return (Min: values.Min(), Max: values.Max());
        }).ToList();

        if (!ImGui.BeginTable("##industry-map-costs", measures.Count + 1, ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchSame, ImGui.GetContentRegionAvail()))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        for (int m = 0; m < measures.Count; m++)
        {
            ImGui.TableNextColumn();
            if (Kit.Link(measures[m].Name, m == _sort ? Kit.Text : Kit.Muted))
                _sort = m;
            if (m == _sort)
            {
                ImGui.SameLine(0, 6);
                Kit.Icon(Kit.Glyph.Down, Kit.Text, 10f);
            }
        }
        foreach (var item in items)
        {
            ImGui.TableNextRow();
            if (item.Id == _selected)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, Kit.U32(Kit.SurfaceHover));
            ImGui.TableNextColumn();
            if (Kit.Link(item.Name + "##cost-" + item.Id, Kit.Text))
                Select(item.Id);
            for (int m = 0; m < measures.Count; m++)
            {
                ImGui.TableNextColumn();
                double now = measures[m].Of(graph.Cost(item.Id)), was = measures[m].Of(graph.OriginalCost(item.Id));
                bool count = m == 3;
                Vector2 at = ImGui.GetCursorScreenPos();
                float room = ImGui.GetContentRegionAvail().X, track = Math.Max(20f, room - 62);
                float X(double v) => at.X + 5 + (track - 10) * (count ? (float)(v / Math.Max(1, graph.Products.Count))
                    : v <= 0 || ranges[m].Max <= ranges[m].Min ? 0 : (float)(Math.Log(v / ranges[m].Min) / Math.Log(ranges[m].Max / ranges[m].Min)));
                float y = at.Y + 9;
                var draw = ImGui.GetWindowDrawList();
                draw.AddLine(new Vector2(at.X, y), new Vector2(at.X + track, y), Kit.U32(Kit.Line));
                if (was > 0 && Math.Abs(now / was - 1) > 0.0005)
                    draw.AddCircle(new Vector2(X(was), y), 5f, Kit.U32(Kit.Muted), 0, 1.5f);
                draw.AddCircleFilled(new Vector2(X(now), y), 5f, Kit.U32(KindColours[(int)item.Kind]));
                string text = Num(now);
                Kit.TextAt(new Vector2(at.X + room - Kit.Measure(text, Kit.BodyPx).X - 4, at.Y + 1), text, Kit.Text);
                ImGui.Dummy(new Vector2(room, 18));
            }
        }
        ImGui.EndTable();
    }

    // ---- worth a look ----

    void DrawChecks(IndustryMapGraph graph)
    {
        Kit.Small("Found by rule, from the data. Some will be deliberate.");
        if (ImGui.BeginChild("##industry-map-checks", ImGui.GetContentRegionAvail()) && ImGui.BeginTable("##industry-map-check-table", 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.PadOuterX))
        {
            foreach (var check in graph.Checks())
            {
                ImGui.TableNextColumn();
                Kit.Title(check.Title, Kit.BodyPx + 1);
                if (check.Lines.Count == 0)
                    Kit.Small("None");
                foreach (var (id, text) in check.Lines)
                {
                    Kit.Wrapped(text, Kit.Muted);
                    if (id.Length > 0 && ImGui.IsItemHovered())
                    {
                        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                            Select(id);
                    }
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.TableNextColumn();
            Kit.Title("Side processes", Kit.BodyPx + 1);
            Kit.Small("They make nothing of their own, so the flow map leaves them out.");
            foreach (var p in graph.Processes)
            {
                string gives = p.Returns.Length > 0 ? p.Returns : string.Join(", ", p.ByProducts.Select(b => Num(b.Value) + " " + graph.NameOf(b.Key)));
                Kit.Wrapped($"{p.Name}: {string.Join(" + ", p.Inputs.Select(i => Num(i.Value) + " " + graph.NameOf(i.Key)))} gives {gives}", Kit.Muted);
                if (ImGui.IsItemClicked())
                    Select(p.Id);
            }
            ImGui.EndTable();
        }
        ImGui.EndChild();
    }

    /// <summary>A tooltip whose text is not a format string.</summary>
    static void Tip(string text)
    {
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}

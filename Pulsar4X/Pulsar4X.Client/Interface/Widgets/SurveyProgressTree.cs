using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Left-to-right forking survey tree: one root ("Unsurveyed", or "Surface" once surveyed), then up
/// to Crust and down to Colonize → Infra, then Infra up-right to Seabed and further right to Mantle.
/// Sizes follow the current ImGui font so the graphic tracks UI scale.
/// </summary>
public static class SurveyProgressTree
{
    public readonly struct PlacedNode
    {
        public PlacedNode(string id, Vector2 center, Vector2 labelPos, Vector2 labelSize,
            Vector2 statusPos, Vector2 statusSize, float radius)
        {
            Id = id;
            Center = center;
            LabelPos = labelPos;
            LabelSize = labelSize;
            StatusPos = statusPos;
            StatusSize = statusSize;
            Radius = radius;
        }

        public string Id { get; }
        public Vector2 Center { get; }
        public Vector2 LabelPos { get; }
        public Vector2 LabelSize { get; }
        public Vector2 StatusPos { get; }
        public Vector2 StatusSize { get; }
        public float Radius { get; }

        public Vector2 HitMin => new(
            MathF.Min(Center.X - Radius, MathF.Min(LabelPos.X, StatusSize.X > 0 ? StatusPos.X : LabelPos.X)),
            MathF.Min(Center.Y - Radius, MathF.Min(LabelPos.Y, StatusSize.Y > 0 ? StatusPos.Y : LabelPos.Y)));

        public Vector2 HitMax => new(
            MathF.Max(Center.X + Radius, MathF.Max(LabelPos.X + LabelSize.X,
                StatusSize.X > 0 ? StatusPos.X + StatusSize.X : LabelPos.X + LabelSize.X)),
            MathF.Max(Center.Y + Radius, MathF.Max(LabelPos.Y + LabelSize.Y,
                StatusSize.Y > 0 ? StatusPos.Y + StatusSize.Y : LabelPos.Y + LabelSize.Y)));
    }

    public sealed class Layout
    {
        public Layout(float width, float height, float radius, IReadOnlyList<PlacedNode> nodes)
        {
            Width = width;
            Height = height;
            Radius = radius;
            Nodes = nodes;
        }

        public float Width { get; }
        public float Height { get; }
        public float Radius { get; }
        public IReadOnlyList<PlacedNode> Nodes { get; }

        public PlacedNode? Node(string id)
        {
            foreach (var n in Nodes)
            {
                if (n.Id == id) return n;
            }
            return null;
        }
    }

    // Column, row: row 0 top (Crust, Seabed), 1 mid (root: Unsurveyed/Surface), 2 bottom (Colonize, Infra, Mantle).
    // Mantle sits one column further right than Seabed, so it reads as the deeper stage.
    private const int ColumnCount = 5;
    private static readonly (string Id, int Col, int Row)[] Slots =
    {
        (SurveyTreeIds.Surface, 0, 1),
        (SurveyTreeIds.Crust, 1, 0),
        (SurveyTreeIds.Colonize, 1, 2),
        (SurveyTreeIds.Infra, 2, 2),
        (SurveyTreeIds.Seabed, 3, 0),
        (SurveyTreeIds.Mantle, 4, 2),
    };

    /// <summary>Horizontal frame padding the entity card's SmallButton label adds on each side.</summary>
    public const float ColonizeButtonPadX = 4f;

    /// <summary>
    /// Places every node so labels sit off the lines: top-row labels above the circles,
    /// mid and bottom labels below. Shrinks horizontal gaps to fit <paramref name="availableWidth"/>.
    /// </summary>
    public static Layout Arrange(
        SurveyTreeModel model,
        Func<string, Vector2> measure,
        float availableWidth,
        float fontSize)
    {
        float scale = fontSize > 0 ? fontSize / UiScale.BaseFontPx : 1f;
        if (scale < 0.5f) scale = 0.5f;
        float radius = 8f * scale;
        float pad = 4f * scale;
        float minGap = 10f * scale;
        float comfortableGap = 28f * scale;

        var byId = new Dictionary<string, SurveyTreeNode>(model.Nodes.Count);
        foreach (var n in model.Nodes)
            byId[n.Id] = n;

        var labelSize = new Dictionary<string, Vector2>(Slots.Length);
        var statusSize = new Dictionary<string, Vector2>(Slots.Length);
        var statusText = new Dictionary<string, string>(Slots.Length);
        foreach (var slot in Slots)
        {
            if (!byId.TryGetValue(slot.Id, out var node))
            {
                labelSize[slot.Id] = Vector2.Zero;
                statusSize[slot.Id] = Vector2.Zero;
                statusText[slot.Id] = "";
                continue;
            }
            labelSize[slot.Id] = measure(node.Label);
            string extra = StatusLine(node);
            statusText[slot.Id] = extra;
            statusSize[slot.Id] = extra.Length > 0 ? measure(extra) : Vector2.Zero;
        }

        // Drop unused preferred columns (a missing Seabed, for example) so the remaining
        // nodes pack tightly, while keeping their left-to-right order. Mantle stays to
        // the right of Seabed when both are present.
        var pack = new Dictionary<int, int>();
        int packedCount = 0;
        for (int c = 0; c < ColumnCount; c++)
        {
            bool used = false;
            foreach (var slot in Slots)
            {
                if (slot.Col == c && byId.ContainsKey(slot.Id))
                {
                    used = true;
                    break;
                }
            }
            if (used)
                pack[c] = packedCount++;
        }
        if (packedCount == 0)
            packedCount = 1;

        float[] colWidth = new float[packedCount];
        for (int c = 0; c < packedCount; c++)
            colWidth[c] = radius * 2f;
        foreach (var slot in Slots)
        {
            if (!byId.ContainsKey(slot.Id) || !pack.TryGetValue(slot.Col, out int packed))
                continue;
            float w = MathF.Max(labelSize[slot.Id].X, statusSize[slot.Id].X);
            // The Colonize label can be replaced by a SmallButton, which is wider by its frame padding.
            if (slot.Id == SurveyTreeIds.Colonize)
                w = MathF.Max(w, measure("Colonize").X + ColonizeButtonPadX * 2f * scale + pad);
            w = MathF.Max(w, radius * 2f);
            if (w > colWidth[packed]) colWidth[packed] = w;
        }

        float topBlock = 0f, midBlock = 0f, botBlock = 0f;
        bool hasTop = false, hasBot = false;
        foreach (var slot in Slots)
        {
            if (!byId.ContainsKey(slot.Id)) continue;
            float block = labelSize[slot.Id].Y + (statusSize[slot.Id].Y > 0 ? pad * 0.25f + statusSize[slot.Id].Y : 0f);
            if (slot.Row == 0) { topBlock = MathF.Max(topBlock, block); hasTop = true; }
            else if (slot.Row == 1) midBlock = MathF.Max(midBlock, block);
            else { botBlock = MathF.Max(botBlock, block); hasBot = true; }
        }

        int gapCount = Math.Max(0, packedCount - 1);
        float gap = comfortableGap;
        float ContentWidth(float g)
        {
            float w = 0f;
            for (int c = 0; c < packedCount; c++)
                w += colWidth[c];
            // Inset so the first and last labels are not clipped.
            w += g * gapCount + pad * 2f;
            return w;
        }

        float width = ContentWidth(gap);
        if (availableWidth > 0 && width > availableWidth)
        {
            float extra = width - availableWidth;
            float shrinkable = (comfortableGap - minGap) * Math.Max(1, gapCount);
            float shrink = MathF.Min(extra, shrinkable);
            if (gapCount > 0)
                gap = comfortableGap - shrink / gapCount;
            if (gap < minGap) gap = minGap;
            width = ContentWidth(gap);
            if (width > availableWidth)
                width = availableWidth;
        }

        float inner = MathF.Max(0, width - pad * 2f);
        float natural = 0f;
        for (int c = 0; c < packedCount; c++)
            natural += colWidth[c];
        natural += gap * gapCount;
        float xScale = natural > 0 && inner < natural ? inner / natural : 1f;

        float[] colCenter = new float[packedCount];
        float x = pad;
        for (int c = 0; c < packedCount; c++)
        {
            float w = colWidth[c] * xScale;
            float g = c < gapCount ? gap * xScale : 0f;
            colCenter[c] = x + w * 0.5f;
            x += w + g;
        }

        float midY;
        float topY = 0f;
        if (hasTop)
        {
            topY = pad + topBlock + pad + radius;
            midY = topY + radius + pad + radius;
        }
        else
        {
            midY = pad + radius;
        }
        float botY = midY;
        float height;
        if (hasBot)
        {
            botY = midY + radius + pad + midBlock + pad + radius;
            height = botY + radius + pad + botBlock + pad;
        }
        else
        {
            height = midY + radius + pad + midBlock + pad;
        }
        float[] rowY = { topY, midY, botY };

        var placed = new List<PlacedNode>(Slots.Length);
        foreach (var slot in Slots)
        {
            if (!byId.ContainsKey(slot.Id) || !pack.TryGetValue(slot.Col, out int packedCol))
                continue;
            var center = new Vector2(colCenter[packedCol], rowY[slot.Row]);
            var ls = labelSize[slot.Id];
            var ss = statusSize[slot.Id];
            Vector2 labelPos, statusPos;
            if (slot.Row == 0)
            {
                // Labels above the circle, status above the name.
                float stack = ls.Y + (ss.Y > 0 ? pad * 0.25f + ss.Y : 0f);
                float top = center.Y - radius - pad - stack;
                if (ss.Y > 0)
                {
                    statusPos = new Vector2(center.X - ss.X * 0.5f, top);
                    labelPos = new Vector2(center.X - ls.X * 0.5f, top + ss.Y + pad * 0.25f);
                }
                else
                {
                    labelPos = new Vector2(center.X - ls.X * 0.5f, top);
                    statusPos = labelPos;
                }
            }
            else
            {
                labelPos = new Vector2(center.X - ls.X * 0.5f, center.Y + radius + pad);
                statusPos = ss.Y > 0
                    ? new Vector2(center.X - ss.X * 0.5f, labelPos.Y + ls.Y + pad * 0.25f)
                    : labelPos;
            }
            placed.Add(new PlacedNode(slot.Id, center, labelPos, ls, statusPos, ss, radius));
        }

        return new Layout(width, height, radius, placed);
    }

    public static void Draw(string id, SurveyTreeModel model, Vector4? accentColor = null, string? hideLabelFor = null)
    {
        if (model == null || model.Nodes.Count == 0)
            return;

        float fontSize = ImGui.GetFontSize();
        float available = ImGui.GetContentRegionAvail().X;
        var layout = Arrange(model, ImGui.CalcTextSize, available, fontSize);

        var origin = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        Vector4 accent = accentColor ?? new Vector4(0.35f, 0.80f, 0.45f, 1.0f);
        uint fillColor = ImGui.ColorConvertFloat4ToU32(accent);
        uint emptyColor = ImGui.ColorConvertFloat4ToU32(new Vector4(accent.X * 0.22f, accent.Y * 0.22f, accent.Z * 0.22f, 0.55f));
        uint doneOutline = ImGui.ColorConvertFloat4ToU32(new Vector4(accent.X * 0.85f, accent.Y * 0.85f, accent.Z * 0.85f, 0.95f));
        uint dimOutline = ImGui.ColorConvertFloat4ToU32(new Vector4(0.45f, 0.45f, 0.48f, 0.55f));
        uint availableOutline = ImGui.ColorConvertFloat4ToU32(new Vector4(0.75f, 0.75f, 0.78f, 0.9f));
        uint labelColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.78f, 0.78f, 0.82f, 0.95f));
        uint dimLabel = ImGui.ColorConvertFloat4ToU32(new Vector4(0.50f, 0.50f, 0.54f, 0.75f));
        uint travelled = ImGui.ColorConvertFloat4ToU32(new Vector4(0.08f, 0.08f, 0.10f, 0.95f));
        uint openLine = ImGui.ColorConvertFloat4ToU32(new Vector4(0.18f, 0.18f, 0.20f, 0.80f));
        uint closedLine = ImGui.ColorConvertFloat4ToU32(new Vector4(0.40f, 0.40f, 0.44f, 0.40f));

        float scale = fontSize > 0 ? fontSize / UiScale.BaseFontPx : 1f;
        if (scale < 0.5f) scale = 0.5f;
        float lineThick = MathF.Max(2f, 3.5f * scale);
        float outlineThick = MathF.Max(1.2f, 1.6f * scale);

        var placed = new Dictionary<string, PlacedNode>(layout.Nodes.Count);
        foreach (var n in layout.Nodes)
            placed[n.Id] = Offset(n, origin);

        foreach (var edge in model.Edges)
        {
            if (!placed.TryGetValue(edge.FromId, out var from)) continue;
            if (!placed.TryGetValue(edge.ToId, out var to)) continue;
            uint color = edge.Kind switch
            {
                SurveyTreeEdgeKind.Travelled => travelled,
                SurveyTreeEdgeKind.Open => openLine,
                _ => closedLine,
            };
            float thick = edge.Kind == SurveyTreeEdgeKind.Closed ? MathF.Max(1.5f, lineThick * 0.7f) : lineThick;
            DrawEdge(drawList, from.Center, to.Center, from.Radius, to.Radius, color, thick);
        }

        var byId = new Dictionary<string, SurveyTreeNode>(model.Nodes.Count);
        foreach (var n in model.Nodes)
            byId[n.Id] = n;

        foreach (var p in layout.Nodes)
        {
            var node = Offset(p, origin);
            if (!byId.TryGetValue(p.Id, out var data)) continue;
            bool dim = data.State is SurveyTreeNodeState.Locked or SurveyTreeNodeState.NotApplicable;
            uint outline = data.State switch
            {
                SurveyTreeNodeState.Done or SurveyTreeNodeState.InProgress => doneOutline,
                SurveyTreeNodeState.Available => availableOutline,
                _ => dimOutline,
            };

            drawList.AddCircleFilled(node.Center, node.Radius - 1f, emptyColor);
            if (data.Fill >= 1f)
                drawList.AddCircleFilled(node.Center, node.Radius - 1f, fillColor);
            else if (data.Fill > 0f)
                DrawPie(drawList, node.Center, node.Radius - 1f, data.Fill, fillColor);
            drawList.AddCircle(node.Center, node.Radius, outline, 24, outlineThick);

            uint text = dim ? dimLabel : labelColor;
            // The entity card draws its Colonize button in place of this node's label.
            if (hideLabelFor == null || p.Id != hideLabelFor)
                drawList.AddText(node.LabelPos, text, data.Label);
            string extra = StatusLine(data);
            if (extra.Length > 0)
                drawList.AddText(node.StatusPos, text, extra);

            if (!string.IsNullOrEmpty(data.Tooltip) && ImGui.IsMouseHoveringRect(node.HitMin, node.HitMax))
            {
                // The entity card sits on the bottom edge, so pin the tooltip above the node
                // rather than letting ImGui place it under the cursor and clip off-screen.
                ImGui.SetNextWindowPos(
                    new Vector2(node.Center.X, node.HitMin.Y - 6f),
                    ImGuiCond.Always,
                    new Vector2(0.5f, 1f));
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(data.Tooltip);
                ImGui.EndTooltip();
            }
        }

        ImGui.Dummy(new Vector2(available, layout.Height));
        _ = id;
    }

    public static string StatusLine(SurveyTreeNode node)
    {
        if (node.State == SurveyTreeNodeState.InProgress)
        {
            // "In progress 40%" → "40%" so the tree stays compact.
            const string prefix = "In progress ";
            return node.Status.StartsWith(prefix, StringComparison.Ordinal)
                ? node.Status.Substring(prefix.Length)
                : node.Status;
        }
        if (node.State == SurveyTreeNodeState.NotApplicable)
            return "N/A";
        return "";
    }

    private static PlacedNode Offset(PlacedNode n, Vector2 origin)
        => new(n.Id,
            n.Center + origin,
            n.LabelPos + origin,
            n.LabelSize,
            n.StatusPos + origin,
            n.StatusSize,
            n.Radius);

    private static void DrawEdge(ImDrawListPtr draw, Vector2 from, Vector2 to, float fromR, float toR, uint color, float thick)
    {
        var delta = to - from;
        float len = delta.Length();
        if (len < 1f) return;
        var dir = delta / len;
        var a = from + dir * fromR;
        var b = to - dir * toR;
        draw.AddLine(a, b, color, thick);
    }

    private static void DrawPie(ImDrawListPtr draw, Vector2 center, float radius, float fill, uint color)
    {
        fill = Math.Clamp(fill, 0f, 1f);
        if (fill <= 0f) return;
        if (fill >= 1f)
        {
            draw.AddCircleFilled(center, radius, color);
            return;
        }
        int segments = Math.Max(3, (int)MathF.Ceiling(fill * 32f));
        const float tau = MathF.PI * 2f;
        float start = -MathF.PI / 2f;
        float end = start + fill * tau;
        draw.PathClear();
        draw.PathLineTo(center);
        draw.PathArcTo(center, radius, start, end, segments);
        draw.PathFillConvex(color);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Windows;

/// <summary>
/// Dev window on the whole of industry: what goes into what (Flow), recipes side by side (Recipes), one item taken apart
/// (Breakdown), costs per kg (Costs) and oddities (Worth a look). The side panel's numbers can be changed to see what
/// follows from it; that is a what-if on this window's own copy (<see cref="IndustryMapGraph"/>), never the game's data.
/// </summary>
public sealed partial class IndustryMapWindow : UniquePulsarGuiWindow<IndustryMapWindow>
{
    internal enum View { Flow, Recipes, Breakdown, Costs, Checks }

    const float MinZoom = 0.3f;
    const float MaxZoom = 2f;
    const float PanelWidth = 330f;
    const float DragThreshold = 4f;
    const float ColumnHeadHeight = 26f;

    static readonly string[] ViewLabels = { "Flow", "Recipes", "Breakdown", "Costs", "Worth a look" };
    static readonly string[] StageLabels = { "Raw", "First stage", "Second stage", "Third stage", "Fourth stage", "Fifth stage" };

    // Colour-blind-safe sets for a dark surface, checked in this order: the four kinds, and the six input families.
    static readonly Vector4[] KindColours = { Hex(0x96969a), Hex(0x338ced), Hex(0xe76624), Hex(0x00a888) };
    static readonly Vector4[] FamilyColours = { Hex(0x338ced), Hex(0xe76624), Hex(0x00a888), Hex(0xd28e05), Hex(0xe24d8b), Hex(0x0aac23) };
    static readonly string[] KindLabels = { "Mined or collected", "Refinery or farm", "Factory", "Products" };
    static readonly string[] FamilyLabels = { "Metals", "Carbon and fuel", "Rock, water, air", "Structure", "Machinery", "Electrical" };

    IndustryMapGraph? _graph;
    string _source = "";
    string? _selected;
    readonly Stack<string?> _back = new();
    int _view;
    string _search = "";
    Vector2 _origin;
    Vector2 _pan;
    float _zoom = 1f;
    bool _fit = true;
    Vector2 _dragStart;
    bool _dragging;

    internal IndustryMapWindow()
    {
    }

    internal static IndustryMapWindow GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<IndustryMapWindow>(out var window))
            return window;
        return _uiState.WindowManager.AddUniqueWindow(new IndustryMapWindow());
    }

    internal override void Display()
    {
        if (!IsActive)
            return;

        ImGui.SetNextWindowSize(new Vector2(1400, 860), ImGuiCond.FirstUseEver);
        using (var w = Window.Scope("Industry Map", ref IsActive, _flags))
        {
            if (!w.Visible)
                return;
            if (_graph == null)
                Load();
            DrawContents();
        }
    }

    void Load()
    {
        var (input, source) = IndustryMapData.Load();
        _source = source;
        Show(input == null ? null : new IndustryMapGraph(input));
    }

    /// <summary>Puts <paramref name="graph"/> in the window, opening on the good most products need.</summary>
    internal void Show(IndustryMapGraph? graph)
    {
        _graph = graph;
        _back.Clear();
        _fit = true;
        if (graph != null && graph.Find(_selected) == null)
            _selected = graph.Goods.Where(g => g.Kind == IndustryMapKind.Made).OrderByDescending(g => graph.Cost(g.Id).Reach).FirstOrDefault()?.Id;
    }

    internal void Open(View view) => _view = (int)view;

    internal void Select(string? id)
    {
        if (id == _selected)
            return;
        _back.Push(_selected);
        _selected = id;
    }

    internal void DrawContents()
    {
        DrawToolbar();
        if (_graph == null)
        {
            Kit.Label("No industry data loaded. Start a game or enable a mod that has some.", Kit.Muted);
            return;
        }

        Vector2 avail = ImGui.GetContentRegionAvail();
        float mainWidth = Math.Max(200f, avail.X - PanelWidth - ImGui.GetStyle().ItemSpacing.X);
        // The views scroll themselves where they need to.
        if (ImGui.BeginChild("##industry-map-view", new Vector2(mainWidth, avail.Y), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            switch ((View)_view)
            {
                case View.Flow: DrawFlow(_graph); break;
                case View.Recipes: DrawRecipes(_graph); break;
                case View.Breakdown: DrawBreakdown(_graph); break;
                case View.Costs: DrawCosts(_graph); break;
                case View.Checks: DrawChecks(_graph); break;
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##industry-map-panel", new Vector2(PanelWidth, avail.Y), ImGuiChildFlags.Borders))
            DrawPanel(_graph);
        ImGui.EndChild();
    }

    void DrawToolbar()
    {
        Kit.Segmented("##industry-map-views", ref _view, ViewLabels);
        ImGui.SameLine(0, 14);
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##industry-map-search", "Find anything...", ref _search, 64);
        if (_graph != null && _search.Trim().Length > 0)
        {
            var hits = _graph.Items.Where(i => i.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Name.Length).Take(5).ToList();
            foreach (var hit in hits)
            {
                ImGui.SameLine(0, 6);
                if (!Kit.Chip(hit.Name + "###found-" + hit.Id, false))
                    continue;
                Select(hit.Id);
                _search = "";
            }
            if (hits.Count == 0)
            {
                ImGui.SameLine(0, 8);
                Kit.Small("Nothing by that name");
            }
            return;
        }
        ImGui.SameLine(0, 8);
        if (Kit.Button("Reload##industry-map", Kit.Tone.Ghost))
            Load();
        Kit.Tip("Read the data again. Clears any what-if changes.");
        ImGui.SameLine(0, 8);
        Kit.Small("From the " + _source);
    }

    // ---- flow ----

    void DrawFlow(IndustryMapGraph graph)
    {
        DrawKey(KindLabels, KindColours);
        ImGui.SameLine(0, 14);
        Kit.Small("Dashed: used by the game, not a recipe");
        ImGui.SameLine(0, 14);
        if (Kit.Link("Fit to window"))
            _fit = true;

        Vector2 origin = ImGui.GetCursorScreenPos();
        Vector2 size = ImGui.GetContentRegionAvail();
        if (size.X < 8 || size.Y < 8)
            return;
        if (_fit)
        {
            var world = new Vector2((graph.Columns - 1) * IndustryMapGraph.ColumnStep + IndustryMapGraph.NodeWidth, graph.Height + ColumnHeadHeight);
            _zoom = Math.Clamp(Math.Min((size.X - 16) / world.X, (size.Y - 16) / world.Y), MinZoom, MaxZoom);
            _pan = (size / _zoom - world) * 0.5f + new Vector2(0, ColumnHeadHeight);
            _fit = false;
        }

        ImGui.InvisibleButton("##industry-map-canvas", size);
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        if (hovered && Math.Abs(io.MouseWheel) > 0.01f)
        {
            Vector2 under = (io.MousePos - origin) / _zoom - _pan;
            _zoom = Math.Clamp(_zoom * (io.MouseWheel > 0 ? 1.1f : 1f / 1.1f), MinZoom, MaxZoom);
            _pan = (io.MousePos - origin) / _zoom - under;
        }
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _dragStart = io.MousePos;
            _dragging = false;
        }
        if (ImGui.IsItemActive())
        {
            if (!_dragging && (io.MousePos - _dragStart).LengthSquared() > DragThreshold * DragThreshold)
            {
                _dragging = true;
                _pan += (io.MousePos - _dragStart) / _zoom;
            }
            else if (_dragging)
                _pan += io.MouseDelta / _zoom;
        }

        _origin = origin;
        var over = hovered ? graph.Nodes.FirstOrDefault(n =>
        {
            Vector2 min = At(n.X, n.Y), max = At(n.X + IndustryMapGraph.NodeWidth, n.Y + IndustryMapGraph.NodeHeight);
            return io.MousePos.X >= min.X && io.MousePos.X <= max.X && io.MousePos.Y >= min.Y && io.MousePos.Y <= max.Y;
        }) : null;
        if (ImGui.IsItemDeactivated() && !_dragging)
            Select(over?.Id);

        string? focus = graph.NodeIdOf(_selected);
        var up = focus == null ? null : graph.Trace(focus, true);
        var down = focus == null ? null : graph.Trace(focus, false);

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        draw.AddRectFilled(origin, origin + size, Kit.U32(Kit.Sunken), 6f);

        // The unlit lines first, under the traced ones.
        foreach (bool lit in new[] { false, true })
            foreach (var edge in graph.Edges)
            {
                if (graph.Node(edge.From) is not { } from || graph.Node(edge.To) is not { } to)
                    continue;
                bool into = up != null && up.Contains(edge.To), outOf = down != null && down.Contains(edge.From);
                if ((into || outOf) != lit)
                    continue;
                var colour = into ? Kit.Alpha(KindColours[1], 0.85f) : outOf ? Kit.Alpha(KindColours[3], 0.85f) : Kit.Alpha(Kit.Muted, focus == null ? 0.3f : 0.09f);
                var a = At(from.X + IndustryMapGraph.NodeWidth, from.Y + IndustryMapGraph.NodeHeight * 0.5f);
                var b = At(to.X, to.Y + IndustryMapGraph.NodeHeight * 0.5f);
                DrawFlowLine(draw, a, b, Kit.U32(colour), Math.Max(1f, (1f + (float)edge.Share * 8f) * _zoom), edge.Use);
            }

        float px = MathF.Round(Kit.BodyPx * _zoom); // whole sizes at whole places read sharper
        for (int c = 0; c < graph.Columns; c++)
            Kit.TextAt(At(c * IndustryMapGraph.ColumnStep, -ColumnHeadHeight), c == graph.Columns - 1 ? "Ends up in" : c < StageLabels.Length ? StageLabels[c] : "Stage " + c, Kit.Muted, px);
        foreach (var node in graph.Nodes)
        {
            bool lit = focus == null || up!.Contains(node.Id) || down!.Contains(node.Id);
            Vector2 min = At(node.X, node.Y), max = At(node.X + IndustryMapGraph.NodeWidth, node.Y + IndustryMapGraph.NodeHeight);
            float alpha = lit ? 1f : 0.3f;
            draw.AddRectFilled(min, max, Kit.U32(over == node ? Kit.SurfaceHover : Kit.Surface), 4f * _zoom);
            draw.AddRectFilled(min, new Vector2(min.X + 6f * _zoom, max.Y), Kit.U32(Kit.Alpha(ColourOf(graph, node.Id), alpha)), 4f * _zoom, ImDrawFlags.RoundCornersLeft);
            draw.AddRect(min, max, Kit.U32(node.Id == focus ? Kit.Text : Kit.Alpha(Kit.Line, alpha)), 4f * _zoom, ImDrawFlags.None, node.Id == focus ? 2f : 1f);
            Kit.TextFit(Vector2.Round(new Vector2(min.X + 12f * _zoom, (min.Y + max.Y - px) * 0.5f - _zoom)), node.Name, max.X - min.X - 16f * _zoom, Kit.Alpha(Kit.Text, alpha), px);
        }
        draw.PopClipRect();
        if (over != null && Kit.Measure(over.Name, px).X > (IndustryMapGraph.NodeWidth - 16f) * _zoom)
            Tip(over.Name);
    }

    static void DrawFlowLine(ImDrawListPtr draw, Vector2 a, Vector2 b, uint colour, float width, bool dashed)
    {
        float pull = Math.Max(24f, (b.X - a.X) * 0.5f);
        Vector2 c1 = a + new Vector2(pull, 0), c2 = b - new Vector2(pull, 0);
        if (!dashed)
        {
            draw.AddBezierCubic(a, c1, c2, b, colour, width);
            return;
        }
        int steps = Math.Clamp((int)(Vector2.Distance(a, b) / 6f), 8, 160);
        Vector2 last = a;
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps, u = 1 - t;
            Vector2 p = u * u * u * a + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * b;
            if (i % 2 == 1)
                draw.AddLine(last, p, colour, Math.Min(width, 1.6f));
            last = p;
        }
    }

    Vector2 At(float x, float y) => _origin + (new Vector2(x, y) + _pan) * _zoom;

    /// <summary>Where the flow map last drew the middle of a box, for the autotest to click.</summary>
    internal Vector2 CentreOf(string id)
        => _graph?.Node(id) is { } node ? At(node.X + IndustryMapGraph.NodeWidth * 0.5f, node.Y + IndustryMapGraph.NodeHeight * 0.5f) : Vector2.Zero;

    // ---- side panel ----

    void DrawPanel(IndustryMapGraph graph)
    {
        if (_back.Count > 0 && Kit.Button("Back##industry-map", Kit.Tone.Ghost, Kit.Glyph.ChevronLeft))
            _selected = _back.Pop();

        if (graph.Find(_selected) is { } item)
            DrawItem(graph, item);
        else if (IndustryMapGraph.EndName(_selected) is { } end)
            DrawEnd(graph, end);
        else
            Kit.Wrapped("Pick anything to see what goes into it and where it ends up.", Kit.Muted);

        if (graph.Edited)
            DrawEffects(graph);
        else if (graph.Find(_selected) != null)
        {
            Kit.Rule();
            Kit.Wrapped("Change a number to see what follows from it. The game's data stays as it is.", Kit.Muted, Kit.SmallPx);
        }

        if (graph.Find(_selected) is { } taken)
            DrawTakers(graph, taken);
    }

    void DrawItem(IndustryMapGraph graph, IndustryMapItem item)
    {
        Kit.Dot(KindColours[(int)item.Kind], 5f);
        ImGui.SameLine(0, 6);
        Kit.Title(item.Name);
        Kit.Wrapped(item.IsProduct ? $"{item.Detail}. {Num(item.Mass)} kg at its default design" : item.Detail, Kit.Muted, Kit.SmallPx);

        if (!item.IsProcess)
        {
            var cost = graph.Cost(item.Id);
            var was = graph.OriginalCost(item.Id);
            ImGui.Dummy(new Vector2(0, 2));
            if (ImGui.BeginTable("##industry-map-stats", 2, ImGuiTableFlags.SizingStretchSame))
            {
                Stat("kWh a kg, whole chain", cost.EnergyKWh, was.EnergyKWh);
                Stat("industry points a kg", cost.Points, was.Points);
                Stat("kg of raw input a kg", cost.RawKg, was.RawKg);
                if (!item.IsProduct)
                {
                    ImGui.TableNextColumn();
                    Kit.Title(cost.Reach + " of " + graph.Products.Count);
                    Kit.Small("products need it");
                }
                ImGui.EndTable();
            }
        }

        bool recipe = item.Inputs.Count > 0;
        if (!recipe && !item.Mined)
            return;
        Kit.Eyebrow(item.IsProduct ? "Inputs, % of its mass" : recipe ? "Recipe, a batch" : "Mining");
        foreach (var (inputId, amount) in item.Inputs)
        {
            double scale = item.IsProduct ? 100 / item.Mass : 1;
            if (Field(graph.NameOf(inputId), inputId, amount * scale, graph.Original(item.Id)!.Inputs[inputId] != amount, true) is { } typed)
                graph.SetInput(item.Id, inputId, typed / scale);
        }
        var original = graph.Original(item.Id)!;
        if (recipe && !item.IsProduct && !item.IsProcess && Field("Output", "output", item.Output, item.Output != original.Output) is { } output)
            graph.SetOutput(item.Id, output);
        if (recipe && Field("Industry points", "points", item.Points, item.Points != original.Points) is { } points)
            graph.SetPoints(item.Id, points);
        if (!item.IsProduct && Field(recipe ? "Energy, kWh" : "kWh a kg", "energy", item.Energy, item.Energy != original.Energy) is { } energy)
            graph.SetEnergy(item.Id, energy);
        foreach (var (id, amount) in item.ByProducts)
            Kit.Small($"Also gives {Num(amount)} {graph.NameOf(id)}");
        if (item.Returns.Length > 0)
            Kit.Wrapped("Gives back " + item.Returns, Kit.Muted, Kit.SmallPx);
        if (graph.IsEdited(item.Id) && Kit.Button("Reset this##industry-map"))
            graph.Reset(item.Id);
    }

    static void Stat(string label, double value, double was)
    {
        ImGui.TableNextColumn();
        Kit.Title(Num(value));
        if (was > 0 && Math.Abs(value / was - 1) > 0.0005)
        {
            ImGui.SameLine(0, 6);
            Kit.Small(Change(value / was - 1), Kit.Warning);
        }
        Kit.Small(label);
    }

    /// <summary>A labelled number to type in; the new value while it is being changed, else null.</summary>
    double? Field(string label, string key, double value, bool changed, bool link = false)
    {
        ImGui.PushID(key);
        float width = 96f;
        float room = ImGui.GetContentRegionAvail().X - width;
        ImGui.AlignTextToFramePadding();
        if (link)
        {
            if (Kit.Link(label))
                Select(key);
        }
        else
            Kit.Label(label);
        ImGui.SameLine(room);
        ImGui.SetNextItemWidth(width);
        if (changed)
            ImGui.PushStyleColor(ImGuiCol.Text, Kit.Warning);
        bool typed = ImGui.InputDouble("##value", ref value, 0, 0, "%.6g");
        if (changed)
            ImGui.PopStyleColor();
        ImGui.PopID();
        return typed ? value : null;
    }

    void DrawEnd(IndustryMapGraph graph, string name)
    {
        Kit.Title(name);
        if (graph.Use(_selected) is not { } use)
        {
            var members = graph.InGroup(name).ToList();
            Kit.Small(members.Count + " products");
            ImGui.Dummy(new Vector2(0, 4));
            Chips(graph, members.Select(m => m.Id), int.MaxValue);
            return;
        }
        Kit.Wrapped(use.Note, Kit.Muted);
        ImGui.Dummy(new Vector2(0, 4));
        Chips(graph, use.Goods, int.MaxValue);
        if (!use.PickOne || graph.Plates.Count == 0)
            return;
        Kit.Eyebrow("The choices");
        if (ImGui.BeginTable("##industry-map-plates", 4, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
        {
            foreach (var head in new[] { "", "kg/m³", "MPa", "MPa/(t/m³)" })
            {
                ImGui.TableNextColumn();
                Kit.Small(head);
            }
            foreach (var plate in graph.Plates)
            {
                ImGui.TableNextColumn();
                Kit.Label(plate.Name, null, Kit.SmallPx);
                ImGui.TableNextColumn();
                Kit.Label(Num(plate.DensityKgM3), null, Kit.SmallPx);
                ImGui.TableNextColumn();
                Kit.Label(Num(plate.YieldMPa), null, Kit.SmallPx);
                ImGui.TableNextColumn();
                Kit.Label(plate.DensityKgM3 > 0 ? Num(plate.YieldMPa / plate.DensityKgM3 * 1000) : "-", null, Kit.SmallPx);
            }
            ImGui.EndTable();
        }
        Kit.Wrapped("MPa is yield strength. The last column is strength for weight: higher makes lighter supports, until the struts are long enough to buckle.", Kit.Muted, Kit.SmallPx);
    }

    void DrawEffects(IndustryMapGraph graph)
    {
        Kit.Rule();
        int edits = graph.EditedItems.Count();
        Kit.Title(edits == 1 ? "Effect of your change" : $"Effect of your {edits} changes", Kit.BodyPx);
        var moved = graph.Products.Select(p =>
        {
            var now = graph.Cost(p.Id);
            var was = graph.OriginalCost(p.Id);
            static double Ratio(double a, double b) => b > 0 ? a / b - 1 : 0;
            return (p.Id, Energy: Ratio(now.EnergyKWh, was.EnergyKWh), Points: Ratio(now.Points, was.Points), Raw: Ratio(now.RawKg, was.RawKg));
        }).Select(p => (p.Id, p.Energy, p.Points, p.Raw, Most: Math.Max(Math.Abs(p.Energy), Math.Max(Math.Abs(p.Points), Math.Abs(p.Raw)))))
            .Where(p => p.Most > 0.0005).OrderByDescending(p => p.Most).ToList();
        Kit.Small($"{moved.Count} of {graph.Products.Count} products move. The most:");
        if (moved.Count > 0 && ImGui.BeginTable("##industry-map-effects", 4, ImGuiTableFlags.SizingStretchProp))
        {
            foreach (var head in new[] { "", "kWh", "Points", "Raw" })
            {
                ImGui.TableNextColumn();
                Kit.Small(head);
            }
            foreach (var p in moved.Take(8))
            {
                ImGui.TableNextColumn();
                if (Kit.Link(graph.NameOf(p.Id) + "##moved-" + p.Id, Kit.Text, Kit.SmallPx))
                    Select(p.Id);
                foreach (double change in new[] { p.Energy, p.Points, p.Raw })
                {
                    ImGui.TableNextColumn();
                    Kit.Label(Math.Abs(change) > 0.0005 ? Change(change) : "-", null, Kit.SmallPx);
                }
            }
            ImGui.EndTable();
        }
        if (Kit.Button("Copy changes##industry-map"))
            ImGui.SetClipboardText(graph.EditsJson());
        Kit.Tip("The changed values as JSON, named as in the mod files");
        ImGui.SameLine();
        if (Kit.Button("Reset all##industry-map", Kit.Tone.Ghost))
            graph.ResetAll();
    }

    void DrawTakers(IndustryMapGraph graph, IndustryMapItem item)
    {
        var takers = graph.Consumers(item.Id).ToList();
        var goods = takers.Where(t => !t.IsProduct).Select(t => t.Id).ToList();
        var products = takers.Where(t => t.IsProduct).Select(t => t.Id).ToList();
        var uses = graph.Uses.Where(u => u.Goods.Contains(item.Id)).Select(u => IndustryMapGraph.EndId(u.Name)).ToList();
        if (goods.Count + uses.Count > 0)
        {
            Kit.Eyebrow("Goes straight into");
            Chips(graph, goods.Concat(uses), int.MaxValue);
        }
        if (products.Count > 0)
        {
            Kit.Eyebrow($"{products.Count} products use it directly");
            Chips(graph, products, 14);
        }
    }

    void Chips(IndustryMapGraph graph, IEnumerable<string> ids, int most)
    {
        var all = ids.ToList();
        bool first = true;
        foreach (var id in all.Take(most))
        {
            string name = graph.NameOf(id);
            if (!first)
                Kit.SameLineIfFits(Kit.Measure(name, Kit.SmallPx).X + 22);
            first = false;
            if (Kit.Chip(name + "###chip-" + id, false))
                Select(id);
        }
        if (all.Count > most)
            Kit.Small($"and {all.Count - most} more");
    }

    // ---- shared ----

    static void DrawKey(IReadOnlyList<string> labels, IReadOnlyList<Vector4> colours)
    {
        for (int i = 0; i < labels.Count; i++)
        {
            if (i > 0)
                ImGui.SameLine(0, 14);
            Kit.Dot(colours[i]);
            ImGui.SameLine(0, 5);
            Kit.Small(labels[i]);
        }
    }

    static Vector4 ColourOf(IndustryMapGraph graph, string id)
        => graph.Find(id) is { } item ? KindColours[(int)item.Kind] : graph.Use(id) != null ? Kit.Text : KindColours[(int)IndustryMapKind.Product];

    static Vector4 Hex(uint rgb) => new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1f);

    static string Change(double share) => (share > 0 ? "+" : "-") + Percent(Math.Abs(share));

    static string Percent(double share) => (share * 100).ToString(share >= 0.0995 ? "N0" : "0.0", CultureInfo.InvariantCulture) + "%";

    static string Num(double v) => v switch
    {
        0 => "0",
        >= 1e6 => (v / 1e6).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1e4 => (v / 1e3).ToString("0", CultureInfo.InvariantCulture) + "k",
        >= 100 => v.ToString("N0", CultureInfo.InvariantCulture),
        >= 10 => v.ToString("0.#", CultureInfo.InvariantCulture),
        >= 0.1 => v.ToString("0.##", CultureInfo.InvariantCulture),
        _ => v.ToString("0.####", CultureInfo.InvariantCulture),
    };
}

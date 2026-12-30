using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One line of a power card: a coloured dot, a name over a sentence, and on the right a figure over a bar. Hovering shows the
/// sentence in full, <paramref name="Parts"/> with their bars, and <paramref name="Note"/>.
/// </summary>
public sealed record PowerLine(string Id, Vector4 Colour, string Name, string Sentence, string Value, float Fill)
{
    /// <summary>The sentence's colour when it is something to look at.</summary>
    public Vector4? Alert { get; init; }
    public IReadOnlyList<(string Name, string Value, float Fraction)> Parts { get; init; } = Array.Empty<(string, string, float)>();
    public string Note { get; init; } = "";
    /// <summary>What it made or used at each time of the card's graph, kW. Empty: it has no line there.</summary>
    public IReadOnlyList<double> Past { get; init; } = Array.Empty<double>();
}

/// <summary>What the colony and ship power pages share: the used-against-spare bar, and the lines of the cards (docs/design/ui-power-window.md).</summary>
public static class PowerCards
{
    const float LineHeight = 44f;
    const int PartsShown = 8;

    public static Vector4 Colour(PowerState state) => state switch
    {
        PowerState.Enough => Kit.Success,
        PowerState.Short or PowerState.None => Kit.Danger,
        _ => Kit.Warning,
    };

    /// <summary>
    /// How the place stands: what it can make against what it uses. The larger is the whole bar and the smaller fills it; when it uses
    /// more than it can make, the gap is striped.
    /// </summary>
    public static void Overview(PowerPicture p, string barTip)
    {
        const float barHeight = 28f, height = barHeight + 22f;
        float width = ImGui.GetContentRegionAvail().X;
        var at = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var end = at + new Vector2(width, barHeight);
        double whole = Math.Max(p.Usable_kW, p.Need_kW);
        bool missing = p.Missing_kW > 1e-6;
        var gapColour = !missing ? Kit.Success : p.State == PowerState.OnBatteries ? Kit.Warning : Kit.Danger;

        float filled = whole > 0 ? width * (float)(Math.Min(p.Usable_kW, p.Need_kW) / whole) : 0;
        // However small the gap, it can be seen.
        if (missing)
            filled = MathF.Min(filled, width - 14);
        dl.AddRectFilled(at, end, Kit.U32(Kit.Alpha(gapColour, missing ? 0.26f : 0.16f)), 6f);
        if (missing)
            Kit.Hatch(dl, at + new Vector2(filled + 1, 1), end - new Vector2(1, 1), Kit.U32(Kit.Alpha(gapColour, 0.95f)), 9f);
        if (filled >= 1)
            dl.AddRectFilled(at, new Vector2(at.X + filled, end.Y), Kit.U32(Kit.Accent), 6f,
                filled > width - 6 ? ImDrawFlags.RoundCornersAll : ImDrawFlags.RoundCornersLeft);
        dl.AddRect(at, end, Kit.U32(missing ? gapColour : Kit.Line), 6f);

        // The gap's size stands in the gap, or in the filled part beside it when the gap is too narrow.
        string gap = missing ? $"{PowerWords.Kw(p.Missing_kW)} {(p.State == PowerState.OnBatteries ? "from batteries" : "missing")}"
            : p.Spare_kW <= 1e-6 ? ""
            : p.State == PowerState.Charging ? "filling the batteries"
            : $"{PowerWords.Kw(p.Spare_kW)} to spare{(p.State == PowerState.ShortAtNight ? " by day" : "")}";
        if (gap.Length > 0)
        {
            var size = Kit.Measure(gap, Kit.BodyPx);
            bool fits = width - filled >= size.X + 28;
            var text = new Vector2(at.X + (fits ? filled + (width - filled - size.X) / 2 : MathF.Max(12, filled - size.X - 16)), at.Y + (barHeight - size.Y) / 2);
            if (missing || !fits)
                dl.AddRectFilled(text - new Vector2(8, 2), text + size + new Vector2(8, 2), Kit.U32(Kit.Surface), 5f);
            Kit.TextAt(text, gap, gapColour);
        }

        string uses = $"{(missing ? "Needs" : "Uses")} {PowerWords.Kw(p.Need_kW)}", makes = $"{(missing ? "Makes" : "Can make")} {PowerWords.Kw(p.Usable_kW)}";
        var (left, right) = missing ? (makes, uses) : (uses, makes);
        var under = at + new Vector2(0, barHeight + 5);
        Kit.TextAt(under, left, Kit.Text, Kit.SmallPx + 1);
        Kit.TextAt(under + new Vector2(width - Kit.Measure(right, Kit.SmallPx + 1).X, 0), right, Kit.Text, Kit.SmallPx + 1);
        ImGui.InvisibleButton("##power-meter", new Vector2(width, height));
        string flatOut = PowerWords.FlatOut(p);
        Kit.Tip(barTip + (flatOut.Length > 0 ? "\n" + flatOut : ""));
    }

    /// <summary>The line of a card the pointer is on, by card: its graph draws it out. Of the frame before, as the graph is above the lines.</summary>
    static (string Card, string Line)? _hovered;

    /// <summary>The graph of a card's lines over time, and the lines. A line's <see cref="PowerLine.Past"/> is what the graph shows of it.</summary>
    public static void GraphAndLines(string id, IReadOnlyList<DateTime> times, List<PowerLine> lines, Func<int, (string Name, string Value)?>? alert = null)
    {
        Tell(lines);
        Graph(id, times, lines, alert);
        Lines(id, lines);
    }

    /// <summary>Gives lines of one colour (two plants of a kind) a colour each, so that they can be told apart in the graph.</summary>
    static void Tell(List<PowerLine> lines)
    {
        for (int i = 1; i < lines.Count; i++)
        {
            var others = lines.Where((_, j) => j != i).Select(l => l.Colour).ToList();
            if (lines.Take(i).Any(l => l.Colour == lines[i].Colour))
                lines[i] = lines[i] with { Colour = PowerBars.UnusedColour(others) };
        }
    }

    public static void Lines(string id, IReadOnlyList<PowerLine> lines)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 2));
        string? on = null;
        foreach (var line in lines)
            if (Line(id, line))
                on = line.Id;
        ImGui.PopStyleVar();
        Hover(id, on);
    }

    static void Hover(string id, string? line)
    {
        if (line != null)
            _hovered = (id, line);
        else if (_hovered?.Card == id)
            _hovered = null;
    }

    /// <summary>One line for each of <paramref name="lines"/>; with one time only, level ones, and with none an empty graph. Hovering the graph shows a day's figures, with <paramref name="alert"/> as the last row.</summary>
    public static void Graph(string id, IReadOnlyList<DateTime> times, IReadOnlyList<PowerLine> lines, Func<int, (string Name, string Value)?>? alert = null)
    {
        int n = times.Count;
        var drawn = lines.Where(l => l.Past.Count == n).ToList();
        if (n == 0)
            drawn.Clear();
        const float height = 112f, below = 18f, left = 56f;
        var at = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        ImGui.InvisibleButton($"##graph-{id}", new Vector2(width, height + below));
        var dl = ImGui.GetWindowDrawList();
        float x0 = at.X + left, x1 = at.X + width - 2, y0 = at.Y + 6, y1 = at.Y + height;
        double top = drawn.Count > 0 ? drawn.Max(l => l.Past.Max()) : 0;
        bool empty = top <= 0;
        if (empty)
            top = 1;
        double span = n > 1 ? Math.Max(1, (times[n - 1] - times[0]).TotalSeconds) : 0;
        // One time is drawn as two points of the same height.
        int count = Math.Max(n, 2);
        int Time(int point) => Math.Min(point, n - 1);
        float X(int point) => n < 2 ? (point == 0 ? x0 : x1) : x0 + (x1 - x0) * (float)((times[point] - times[0]).TotalSeconds / span);
        float Y(double kW) => y1 - (float)(Math.Max(0, kW) / top) * (y1 - y0);

        foreach (double level in new[] { 0, top / 2, top })
        {
            dl.AddLine(new Vector2(x0, Y(level)), new Vector2(x1, Y(level)), Kit.U32(Kit.Alpha(Kit.Line, 0.7f)));
            if (empty && level > 0)
                continue;
            string label = PowerWords.Kw(level);
            Kit.TextAt(new Vector2(x0 - 6 - Kit.Measure(label, Kit.SmallPx - 1).X, Y(level) - 7), label, Kit.Faint, Kit.SmallPx - 1);
        }
        bool days = n < 2 || span >= 2 * 86400;
        string When(DateTime t) => days ? DateDisplay.FormatDate(t) : DateDisplay.FormatDateTime(t);
        if (n > 0 && times[0] != default)
            Kit.TextAt(new Vector2(x0, y1 + 4), When(times[0]), Kit.Faint, Kit.SmallPx - 1);
        if (n > 1)
        {
            string last = When(times[n - 1]);
            Kit.TextAt(new Vector2(x1 - Kit.Measure(last, Kit.SmallPx - 1).X, y1 + 4), last, Kit.Faint, Kit.SmallPx - 1);
        }

        string? picked = _hovered is { } hovered && hovered.Card == id && drawn.Any(l => l.Id == hovered.Line) ? hovered.Line : null;
        void Draw(PowerLine line)
        {
            bool on = line.Id == picked;
            var points = new Vector2[count];
            for (int i = 0; i < count; i++)
                points[i] = new Vector2(X(i), Y(line.Past[Time(i)]));
            uint colour = Kit.U32(picked == null || on ? line.Colour : Kit.Alpha(line.Colour, 0.2f));
            if (on)
            {
                // One shape a day would show seams between them, so a column for each pixel.
                uint fill = Kit.U32(Kit.Alpha(line.Colour, 0.18f));
                for (int i = 0; i < count - 1; i++)
                    for (float x = MathF.Round(points[i].X); x < MathF.Round(points[i + 1].X); x++)
                    {
                        float t = Math.Clamp((x - points[i].X) / (points[i + 1].X - points[i].X), 0, 1);
                        dl.AddRectFilled(new Vector2(x, points[i].Y + (points[i + 1].Y - points[i].Y) * t), new Vector2(x + 1, y1), fill);
                    }
            }
            dl.AddPolyline(ref points[0], count, colour, ImDrawFlags.None, on ? 3.2f : 1.8f);
        }
        // The one picked out goes over the others.
        foreach (var line in drawn.OrderBy(l => l.Id == picked))
            Draw(line);

        if (n == 0 || !ImGui.IsItemHovered())
            return;
        float mouse = ImGui.GetIO().MousePos.X;
        int near = Enumerable.Range(0, n).MinBy(i => MathF.Abs(X(i) - mouse));
        if (n > 1)
            dl.AddLine(new Vector2(X(near), y0), new Vector2(X(near), y1), Kit.U32(Kit.Faint));
        if (!Kit.BeginBarTip(times[near] == default ? "Now" : When(times[near]), PowerWords.Kw(drawn.Sum(l => l.Past[near])), figurePx: Kit.TitlePx))
            return;
        foreach (var line in drawn.OrderByDescending(l => l.Past[near]))
            Kit.TipRow(line.Name, PowerWords.Kw(line.Past[near]), line.Colour, Kit.Text);
        if (alert?.Invoke(near) is { } row)
            Kit.TipRow(row.Name, row.Value, Kit.Danger, Kit.Danger);
        Kit.EndBarTip("", "");
    }

    /// <summary>Draws one line; true when the pointer is on it.</summary>
    static bool Line(string id, PowerLine line)
    {
        float width = ImGui.GetContentRegionAvail().X;
        var at = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        ImGui.InvisibleButton($"##{id}-{line.Id}", new Vector2(width, LineHeight));
        bool hovered = ImGui.IsItemHovered();
        if (hovered)
            dl.AddRectFilled(at - new Vector2(6, 0), at + new Vector2(width + 6, LineHeight), Kit.U32(Kit.SurfaceHover), 8f);
        Tip(line);

        float right = Math.Clamp(width * 0.32f, 130f, 260f);
        float textWidth = width - right - 34;
        dl.AddCircleFilled(at + new Vector2(6, 14), 4.5f, Kit.U32(line.Colour));
        Kit.TextFit(at + new Vector2(20, 5), line.Name, textWidth, Kit.Text);
        Kit.TextFit(at + new Vector2(20, 24), line.Sentence, textWidth, line.Alert ?? Kit.Muted, Kit.SmallPx);
        Kit.TextAt(at + new Vector2(width - Kit.Measure(line.Value, Kit.BodyPx).X, 5), line.Value, Kit.Text);
        Kit.DrawBar(dl, at + new Vector2(width - right, 28), new Vector2(right, 6), line.Fill, line.Colour);
        return hovered;
    }

    static void Tip(PowerLine line)
    {
        if (!Kit.BeginBarTip(line.Name, line.Value, about: line.Parts.Count > 0 && line.Alert == null ? "" : line.Sentence))
            return;
        foreach (var part in line.Parts.Take(PartsShown))
            Kit.BarTipRow(part.Name, part.Value, part.Fraction);
        if (line.Parts.Count > PartsShown)
            Kit.Small($"and {line.Parts.Count - PartsShown} more", Kit.Faint);
        Kit.EndBarTip("", line.Note);
    }

    /// <summary>The batteries' line. Its bar is how full they are.</summary>
    public static PowerLine Batteries(string words, double storedFraction, double storeMax_kJ)
    {
        double level = Math.Clamp(storedFraction, 0, 1);
        return new PowerLine("batteries", Kit.Teal, "Batteries", words, $"{level * 100:0}% full", (float)level)
        {
            Note = $"{Api.Stringify.Energy(level * storeMax_kJ, "0.#")} of {Api.Stringify.Energy(storeMax_kJ, "0.#")}",
        };
    }

    static readonly HashSet<int> Ordering = new();

    /// <summary>The heading of the card of what uses power, with the button that turns its lines into the order to drag. True while ordering.</summary>
    public static bool UsesHeading(int entityId, bool canOrder, bool usualOrder, out bool reset)
    {
        reset = false;
        bool ordering = canOrder && Ordering.Contains(entityId);
        float top = ImGui.GetCursorPosY();
        if (canOrder)
        {
            const float gap = 8f;
            string label = ordering ? "Done" : "Change order";
            float width = Kit.Measure(label, Kit.SmallPx).X + 26;
            float resetWidth = Kit.Measure("Usual order", Kit.SmallPx).X + 26;
            bool showReset = ordering && !usualOrder;
            float buttons = width + (showReset ? resetWidth + gap : 0);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - buttons);
            if (showReset)
            {
                reset = Kit.Button("Usual order##power-order-reset", height: 26, width: resetWidth, px: Kit.SmallPx);
                Kit.Tip("Puts the order back to the one it started with.");
                ImGui.SameLine(0, gap);
            }
            if (Kit.Button(label + "##power-order", ordering ? Kit.Tone.Primary : Kit.Tone.Secondary, height: 26, width: width, px: Kit.SmallPx)
                && !Ordering.Remove(entityId))
                Ordering.Add(entityId);
            Kit.Tip(ordering ? "" : "What keeps its power when there is not enough.");
            ImGui.SetCursorPosY(top);
        }
        Kit.Title("Consumption", Kit.BodyPx + 1);
        // Clear of the button, which is taller than the title.
        if (canOrder)
            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), top + 34));
        return ordering;
    }

    /// <summary>The lines of the order, with room between them to take hold of one and to see where it lands.</summary>
    public static void OrderRows(string card, string id, IReadOnlyList<PowerRow> rows, Action<int, int> reorder)
    {
        const float padding = 8f;
        // A row's hover and drop area grows by the item spacing: as much as the padding, so that there is no gap between two rows.
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(ImGui.GetStyle().CellPadding.X, padding));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, padding * 2));
        string? on = null;
        PowerBars.Rows(id, rows, reorder: reorder, hovered: row => on = row);
        ImGui.PopStyleVar(2);
        Hover(card, on);
    }

    /// <summary>One line of the order to drag.</summary>
    public static PowerRow OrderRow(string id, int position, Vector4 colour, string name, string trailing, string tooltip)
        => new() { Id = id, Chip = colour, Name = $"{position}.  {name}", Trailing = trailing.Length > 0 ? trailing + "   " : "", Tooltip = tooltip }; // the spaces keep it off the edge
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The figures of a ground unit on the Stats tab of its designer: a short value for each, and all the rest in a popup that a click on the row opens. The engine says
/// which is which (<see cref="GroundStatView.Brief"/>, <see cref="GroundStatView.Under"/>).
/// </summary>
internal static class GroundStatSheet
{
    /// <param name="Lines">What its popup says, by name; with <paramref name="Note"/> all that the engine told of it.</param>
    internal sealed record Row(string Section, string Title, string Value, bool Warns, string Note, IReadOnlyList<GroundStatView> Lines)
    {
        public bool HasMore => Lines.Count > 0 || Note.Length > 0;
    }

    /// <summary>The rows of the tab. A stat whose main one is not there gets a row under the name of that one, together with others that lack the same.</summary>
    internal static List<Row> Arrange(IReadOnlyList<GroundStatView> stats)
    {
        static string TitleOf(GroundStatView s) => (s.Title.Length > 0 ? s.Title : s.Name).Trim();
        static string PlaceOf(GroundStatView s) => s.Place.Length > 0 ? s.Place : s.Section;
        var mains = new List<(GroundStatView? Main, string Title, string Place, List<GroundStatView> More)>();
        foreach (var s in stats.Where(s => s.Under.Length == 0))
            mains.Add((s, TitleOf(s), PlaceOf(s), new()));
        GroundStatView? last = null;
        foreach (var s in stats)
        {
            if (s.Under.Length == 0)
            {
                last = s;
                continue;
            }
            // Of two guns of one name each has its own rounds.
            int at = mains.FindIndex(m => m.Main != null && m.Main == last && m.Title == s.Under);
            if (at < 0)
                at = mains.FindIndex(m => m.Title == s.Under);
            if (at < 0)
            {
                at = mains.Count;
                mains.Add((null, s.Under, PlaceOf(s), new()));
            }
            if (!s.Repeats || mains[at].Main == null)
                mains[at].More.Add(s);
        }
        return Alike(mains.Select(m =>
        {
            if (m.Main is not { } main)
                return new Row(m.Place, m.Title, string.Join(", ", m.More.Select(s => s.Brief.Length > 0 ? s.Brief : s.Value).Distinct()), m.More.Any(s => s.Warns), "", m.More);
            bool cut = main.Brief.Length > 0 && main.Brief != main.Value;
            return new Row(m.Place, m.Title, cut ? main.Brief : main.Value, main.Warns, main.Tip, (cut ? m.More.Prepend(main) : m.More).ToList());
        }).ToList());
    }

    /// <summary>Areas with the same armour share a row.</summary>
    static List<Row> Alike(List<Row> rows)
    {
        var armour = rows.Where(r => r.Section == "Armour").ToList();
        string between = armour.Any(r => r.Title.Contains(',')) ? "; " : ", ";
        var joined = armour.GroupBy(r => r.Value).Select(g => g.First() with { Title = string.Join(between, g.Select((r, i) => i == 0 ? r.Title : char.ToLowerInvariant(r.Title[0]) + r.Title[1..])) }).ToList();
        int first = rows.FindIndex(r => r.Section == "Armour");
        if (first < 0)
            return rows;
        rows.RemoveAll(r => r.Section == "Armour");
        rows.InsertRange(first, joined);
        return rows;
    }

    public static void Draw(GroundDesignStats stats)
    {
        bool first = true;
        foreach (var section in Arrange(stats.Stats).GroupBy(r => r.Section))
        {
            DisplayHelpers.Header(section.Key, first ? "Click a row with an arrow for more about it." : null);
            first = false;
            Table(section.Key, section);
            ImGui.Spacing();
            if (section.Key == "Unit" && stats is { Mobility: { } mobility, SpeedMs: > 0 })
            {
                Terrain(mobility, stats.SpeedMs);
                ImGui.Spacing();
            }
        }
    }

    static void Table(string id, IEnumerable<Row> rows)
    {
        if (!ImGui.BeginTable("GroundUnitStats-" + id, 3, Styles.TableFlags))
            return;
        ImGui.TableSetupColumn("Attribute", ImGuiTableColumnFlags.WidthStretch, 0.42f);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.58f);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 12);
        int n = 0;
        foreach (var row in rows)
        {
            ImGui.PushID(n++);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var from = ImGui.GetCursorPos();
            PlainText.Wrapped(row.Title);
            float to = ImGui.GetCursorPosY();
            ImGui.TableNextColumn();
            if (row.Warns)
                ImGui.PushStyleColor(ImGuiCol.Text, Kit.Warning);
            PlainText.Wrapped(row.Value);
            if (row.Warns)
                ImGui.PopStyleColor();
            to = MathF.Max(to, ImGui.GetCursorPosY());
            ImGui.TableNextColumn();
            if (row.HasMore)
            {
                var arrow = ImGui.GetCursorScreenPos() + new Vector2(5, ImGui.GetTextLineHeight() / 2);
                // Over all of the row, however many lines it has.
                ImGui.TableSetColumnIndex(0);
                ImGui.SetCursorPos(from);
                foreach (var colour in new[] { ImGuiCol.Header, ImGuiCol.HeaderHovered, ImGuiCol.HeaderActive })
                    ImGui.PushStyleColor(colour, Vector4.Zero);
                if (ImGui.Selectable("##more", false, ImGuiSelectableFlags.SpanAllColumns, new Vector2(0, to - from.Y - ImGui.GetStyle().ItemSpacing.Y)))
                    ImGui.OpenPopup("about");
                ImGui.PopStyleColor(3);
                GroundUnitDesigner.ItemDrawn?.Invoke("stat-" + row.Title);
                bool hover = ImGui.IsItemHovered();
                if (hover)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Kit.U32(Kit.SurfaceHover));
                }
                ImGui.TableSetColumnIndex(2);
                Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.ChevronRight, arrow, 9, Kit.U32(hover ? Kit.Text : Kit.Muted));
                About(row);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    static void About(Row row)
    {
        var screen = ImGui.GetMainViewport().WorkSize;
        float width = MathF.Min(380, screen.X - 40);
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(width + 40, screen.Y * 0.8f));
        ImGui.SetNextWindowBgAlpha(1);
        if (!ImGui.BeginPopup("about"))
            return;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        DisplayHelpers.Header(row.Title);
        GroundUnitDesigner.ItemDrawn?.Invoke("about-" + row.Title);
        foreach (var line in row.Lines)
        {
            string name = line.Name.Trim();
            // The main one is under its own name already.
            if (name != row.Title)
                Kit.Small(name);
            PlainText.Wrapped(line.Value);
            if (line.Tip.Length > 0 && line.Tip != row.Note)
                Muted(line.Tip);
            ImGui.Spacing();
        }
        if (row.Note.Length > 0)
            Muted(row.Note);
        ImGui.PopTextWrapPos();
        ImGui.EndPopup();

        static void Muted(string text)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Kit.Muted);
            PlainText.Wrapped(text);
            ImGui.PopStyleColor();
        }
    }

    /// <summary>A bar for each kind of ground, as long as the unit is fast there.</summary>
    static void Terrain(GroundMobilityView mobility, double speedMs)
    {
        DisplayHelpers.Header("Speed over the ground, km/h", "How fast it goes in a fight on each kind of ground.");
        var style = ImGui.GetStyle();
        float width = ImGui.GetContentRegionAvail().X, line = ImGui.GetTextLineHeight(), high = line + 4;
        float names = MathF.Min(width * 0.45f, mobility.Going.Max(g => ImGui.CalcTextSize(g.Ground).X)) + style.ItemSpacing.X, values = ImGui.CalcTextSize("000.0 km/h").X + 6;
        double most = mobility.Going.Max(g => g.Share);
        var dl = ImGui.GetWindowDrawList();
        foreach (var ground in mobility.Going)
        {
            var p = ImGui.GetCursorScreenPos();
            string speed = $"{speedMs * ground.Share * 3.6:0.0} km/h";
            Kit.TextFit(p + new Vector2(0, 2), ground.Ground, names - style.ItemSpacing.X, Kit.Text);
            float bar = MathF.Max(1, (width - names - values) * (float)(ground.Share / most));
            var from = p + new Vector2(names, (high - 10) / 2);
            dl.AddRectFilled(from, from + new Vector2(bar, 10), Kit.U32(Kit.Accent), 4, ImDrawFlags.RoundCornersRight);
            Kit.TextAt(p + new Vector2(names + bar + 6, 2), speed, Kit.Text);
            ImGui.Dummy(new Vector2(width, high - style.ItemSpacing.Y + 2));
            Kit.Tip($"{ground.Ground}: {speed}, {100 * ground.Share:0} % of its full speed");
        }
        ImGui.Spacing();
        GroundUnitDesigner.ItemDrawn?.Invoke("terrain-speeds");
    }
}

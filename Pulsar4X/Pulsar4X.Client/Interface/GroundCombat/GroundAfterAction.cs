using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The after-action report of a battle, an assault or a boarding: a row for each group with what it did and what that cost, by side. The
/// particulars of a row are under the pointer.
/// </summary>
internal static class GroundAfterAction
{
    static readonly (string Name, float Width, string Means)[] _columns =
    {
        ("Group", 1.7f, "Those who put the most enemies out come first."),
        ("Strength", 0.9f, "People and vehicles that could fight at the start, and those left at the end. Prisoners are not counted as left."),
        ("Losses", 2.1f, "Out: dead, down or knocked out. Carried off: wounded who were taken to the rear between clashes. Captured: taken prisoner, or a vehicle whose crew was. Hurt: wounded or damaged at the end, but still there."),
        ("Fired", 0.6f, "Rounds, without smoke. For strikes from orbit, how many came down."),
        ("Most effective", 2.5f, "Of all it fired, what put the most enemies out; if nothing did, what hit most, or what it fired most."),
        ("Hits", 0.5f, "Hits on the enemy, also those that did nothing."),
        ("Enemy out", 1.1f, "Enemies that a hit of this group put out of the fight: people, and vehicles and guns (veh.)."),
        ("Enemy hurt", 1f, "Enemies that this group was the first to wound or damage, without putting them out."),
        ("Notes", 2.5f, "What became of the group, and what else it did."),
    };

    /// <summary>Draws the report.</summary>
    /// <param name="titles">What to call the two sides.</param>
    /// <param name="seenBy">The side whose eyes it is seen with: groups of the other that it never saw are left out. Null shows all.</param>
    /// <param name="picked">The id of the group that is picked, or -1.</param>
    /// <returns>The id of a group that was clicked, or null.</returns>
    internal static int? Display(IReadOnlyList<GroundSideReport> sides, IReadOnlyList<string> titles, int? yourSide, int? seenBy, int picked)
    {
        int? clicked = null;
        for (int side = 0; side < sides.Count; side++)
        {
            var rows = Shown(sides[side], side, seenBy);
            var colour = GroundSymbols.Side(side, yourSide);
            ImGui.PushID(side);
            Kit.BeginCard("after-action", colour, padding: 10);
            Kit.Label(titles[side] + (side == yourSide ? " (you)" : ""), colour);
            if (sides[side].Groups.Count - rows.Count is > 0 and var unseen)
            {
                ImGui.SameLine(0, 12);
                Kit.Small($"{unseen} {(unseen == 1 ? "group" : "groups")} that your side never saw left out");
            }
            if (Air(sides[side]) is { Length: > 0 } air)
                Kit.Small(air);
            if (ImGui.BeginTable("##after-action", _columns.Length, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg))
            {
                foreach (var column in _columns)
                    ImGui.TableSetupColumn(column.Name, ImGuiTableColumnFlags.WidthStretch, column.Width);
                ImGui.TableNextRow();
                foreach (var column in _columns)
                {
                    ImGui.TableNextColumn();
                    Kit.Small(column.Name, Kit.Faint);
                    Kit.Tip(column.Means);
                }
                for (int i = 0; i < rows.Count; i++)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"##row{i}", rows[i].Id >= 0 && rows[i].Id == picked, ImGuiSelectableFlags.SpanAllColumns) && rows[i].Id >= 0)
                        clicked = rows[i].Id;
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip(Tip(rows[i]));
                    ImGui.SameLine(0, 0);
                    Row(rows[i], Kit.Text);
                }
                if (rows.Count > 1)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    Row(Total(rows), colour);
                }
                ImGui.EndTable();
            }
            Kit.EndCard();
            ImGui.PopID();
        }
        return clicked;
    }

    /// <summary>How a side did in the air; empty when there is nothing to tell.</summary>
    internal static string Air(GroundSideReport side)
        => string.Join("; ", new[]
        {
            side.MinutesOfAirSuperiority is { } minutes ? minutes > 0 ? $"Air superiority for {TimeSpan.FromMinutes(minutes):h\\:mm} h" : "Never had air superiority" : "",
            side.AircraftShotDown > 0 ? $"{side.AircraftShotDown} enemy aircraft shot down" : "",
        }.Where(t => t != ""));

    /// <summary>The cells of a row, from the column that the cursor is in.</summary>
    static void Row(GroundGroupReport row, Vector4 colour)
    {
        var cells = Cells(row);
        for (int i = 0; i < cells.Length; i++)
        {
            if (i > 0)
                ImGui.TableNextColumn();
            // What it did stands out.
            Kit.Wrapped(cells[i], cells[i] == "-" ? Kit.Faint : i == 2 ? Kit.Warning : i == 6 ? Kit.Success : i is 4 or 8 ? Kit.Muted : colour, Kit.SmallPx);
        }
    }

    internal static List<GroundGroupReport> Shown(GroundSideReport side, int number, int? seenBy) => side.Groups.Where(g => seenBy == null || seenBy == number || g.Seen).ToList();

    /// <summary>What the rows come to together.</summary>
    internal static GroundGroupReport Total(IReadOnlyList<GroundGroupReport> rows)
        => new(-1, "All together", "", rows.Sum(r => r.Id < 0 ? 0 : r.Fired), rows.Sum(r => r.Hits), rows.Sum(r => r.PeopleOut), rows.Sum(r => r.VehiclesOut), rows.Sum(r => r.EnemyHurt), "")
        {
            Started = rows.Sum(r => r.Started), Left = rows.Sum(r => r.Left), Out = rows.Sum(r => r.Out), CarriedOff = rows.Sum(r => r.CarriedOff), Captured = rows.Sum(r => r.Captured), Hurt = rows.Sum(r => r.Hurt),
        };

    static string Listed(params (int Count, string What)[] of) => string.Join(", ", of.Where(o => o.Count > 0).Select(o => $"{o.Count:N0} {o.What}")) is { Length: > 0 } text ? text : "-";

    /// <summary>A row in words, one for each column; "-" where there is nothing to tell.</summary>
    internal static string[] Cells(GroundGroupReport row)
    {
        static string Number(int n) => n == 0 ? "-" : n.ToString("N0");
        return new[]
        {
            row.Name, row.Started == 0 ? "-" : $"{row.Started} -> {row.Left}", Listed((row.Out, "out"), (row.CarriedOff, "carried off"), (row.Captured, "captured"), (row.Hurt, "hurt")),
            Number(row.Fired), row.Weapons.Count == 0 ? "-" : row.Weapons[0].Name, Number(row.Hits), Out(row), Number(row.EnemyHurt), row.Note,
        };
    }

    static string Out(GroundGroupReport row) => row.VehiclesOut == 0 ? Listed((row.PeopleOut, "")).TrimEnd() : row.PeopleOut == 0 ? $"{row.VehiclesOut:N0} veh." : $"{row.PeopleOut:N0} + {row.VehiclesOut:N0} veh.";

    /// <summary>All that is known of a row, for the pointer over it.</summary>
    internal static string Tip(GroundGroupReport row)
    {
        var lines = new List<string> { row.Name + (row.Force == "" ? "" : ", " + row.Force) };
        if (row.Started > 0)
            lines.Add($"{row.Left} of {row.Started} left: " + Listed((row.Out, "out"), (row.CarriedOff, "carried off wounded between clashes"), (row.Captured, "captured"), (row.Hurt, "hurt at the end")));
        if (row.LostTo.Count > 0)
            lines.Add("Put out by " + string.Join(", ", row.LostTo.Select(l => $"{l.Name}: {l.Count}")));
        foreach (var weapon in row.Weapons)
            lines.Add($"{weapon.Name}: {(weapon.Rounds > 0 ? $"{weapon.Rounds:N0} fired, " : "")}{weapon.Hits:N0} {(weapon.Hits == 1 ? "hit" : "hits")}, {weapon.Out:N0} out");
        if (row.Note != "")
            lines.Add(row.Note + ".");
        return string.Join("\n", lines);
    }
}

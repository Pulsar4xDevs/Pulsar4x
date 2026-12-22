using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// One place a window can show: a colony, a ship, a market office. <paramref name="Group"/> sorts it in the list
/// ("Colonies", "Ships", "Trading partners"); <paramref name="Where"/> says where it is in a word or two. A
/// <paramref name="Colour"/> marks a place that needs the player, and then <paramref name="Count"/> and
/// <paramref name="Note"/> say how much and what ("3 goods under target"). <paramref name="Info"/> marks good news in colour
/// (candidates to hire) that is not a problem.
/// </summary>
public sealed record PlaceOption(int Id, string Name, string Group, string? Where = null, int Count = 0, Vector4? Colour = null,
    string? Note = null, Kit.Glyph Glyph = Kit.Glyph.Globe, bool Info = false)
{
    /// <summary>Coloured and not just <see cref="Info"/> (candidates to hire, say): it is listed first and counted as needing you.</summary>
    public bool NeedsYou => Colour != null && !Info;
}

/// <summary>
/// The place switcher (docs/design/ui-scale-testing.md): the one control a window uses to choose which colony, ship or
/// office it shows. It is the same size with two places or two hundred: a button naming the current place, arrows that
/// step through the others, and a line saying how many need you. The button opens a list with search, the places that
/// need you first, then the rest in their groups.
/// </summary>
public static class PlaceSwitcher
{
    const float Height = 36f;
    const float ButtonWidth = 340f;
    const float RowHeight = 30f;

    static string _search = "";
    static bool _focus;
    static string? _openId;
    static string? _openRequest;

    /// <summary>
    /// Draws the switcher on its own line. Returns true when the player chose a place (the arrows, or a row in the list),
    /// even the one already shown, so a window can go back to its first page. <paramref name="tutorialKey"/> is the
    /// tutorial target prefix: a step that names a place outlines the button, then the place's row.
    /// </summary>
    public static bool Draw(string id, IReadOnlyList<PlaceOption> places, int selectedId, out int chosenId,
        string noun = "place", string nounPlural = "places", string? tutorialKey = null)
    {
        chosenId = selectedId;
        if (places.Count == 0)
            return false;
        int index = Math.Max(0, IndexOf(places, selectedId));
        var current = places[index];
        bool chosen = false;
        string popupId = $"##{id}-list";
        bool open = ImGui.IsPopupOpen(popupId);
        bool requested = _openRequest == id;
        if (requested)
            _openRequest = null;

        // The arrows step through the places in the order given; with one place they are greyed.
        bool many = places.Count > 1;
        if (Square($"##{id}-prev", Kit.Glyph.ChevronLeft, many, $"The {noun} before this one"))
        {
            chosenId = places[(index - 1 + places.Count) % places.Count].Id;
            chosen = true;
        }
        ImGui.SameLine(0, 6);

        float width = MathF.Min(ButtonWidth, MathF.Max(180f, ImGui.GetContentRegionAvail().X - 2 * (Height + 6) - 120));
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, Height);
        // A tutorial step that names a place outlines the button: for another place it opens the list (whose row is
        // outlined next); for the place already shown, the click itself is the step's click.
        PlaceOption? target = null;
        if (TutorialHighlight.On && tutorialKey != null && !open)
            target = places.FirstOrDefault(p => p.Id != selectedId && TutorialHighlight.Targets($"{tutorialKey}:{p.Id}"))
                     ?? places.FirstOrDefault(p => p.Id == selectedId && TutorialHighlight.Targets($"{tutorialKey}:{p.Id}"));
        if (ImGui.InvisibleButton($"##{id}-open", size))
        {
            if (target != null && target.Id == selectedId)
                chosen = true;
            else
            {
                ImGui.OpenPopup(popupId);
                _search = "";
                _focus = true;
                _openId = id;
            }
        }
        bool hover = ImGui.IsItemHovered();
        if (requested && !open)
        {
            ImGui.OpenPopup(popupId);
            _search = "";
            _focus = true;
            _openId = id;
        }
        if (target != null)
            TutorialHighlight.Item(tutorialKey!, target.Id);
        Kit.Tip($"Choose another {noun}: search them, those that need you first.");
        DrawButton(min, size, current, hover || open, places.Count);

        ImGui.SameLine(0, 6);
        if (Square($"##{id}-next", Kit.Glyph.ChevronRight, many, $"The next {noun}"))
        {
            chosenId = places[(index + 1) % places.Count].Id;
            chosen = true;
        }

        // How many need you, in words, after the arrows.
        int needs = places.Count(p => p.NeedsYou);
        ImGui.SameLine(0, 14);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (Height - Kit.SmallPx) * 0.5f - 1);
        string all = places.Count == 1 ? $"1 {noun}" : $"{places.Count:N0} {nounPlural}";
        if (needs > 0)
            Kit.Label(needs == places.Count ? $"{all}, all need you" : $"{needs} of {all} need you", Kit.Warning, Kit.SmallPx);
        else
            Kit.Label(all, Kit.Faint, Kit.SmallPx);

        if (List(id, popupId, places, selectedId, min + new Vector2(0, Height + 4), width, nounPlural, tutorialKey, out int picked))
        {
            chosenId = picked;
            chosen = true;
        }
        return chosen;
    }

    /// <summary>
    /// The places that need you, as one row of at most four tiles of fixed size: name, what is wrong, where. With more
    /// than four, the last tile says how many more and opens the switcher <paramref name="switcherId"/>'s list (which puts
    /// them first). Nothing is drawn when no place needs you. Returns true when a tile chose a place.
    /// </summary>
    public static bool Problems(string switcherId, string title, IReadOnlyList<PlaceOption> places, int selectedId, out int chosenId)
    {
        chosenId = selectedId;
        var needs = places.Where(p => p.NeedsYou).ToList();
        if (needs.Count == 0)
            return false;
        const int columns = 4;
        const float height = 58f;
        Kit.Label($"{title.ToUpperInvariant()} · {needs.Count}", Kit.Muted, Kit.SmallPx - 1);
        float avail = ImGui.GetContentRegionAvail().X;
        float width = (avail - (columns - 1) * 10) / columns;
        int shown = needs.Count > columns ? columns - 1 : needs.Count;
        bool chosen = false;
        for (int i = 0; i < shown; i++)
        {
            var place = needs[i];
            if (i > 0) ImGui.SameLine(0, 10);
            var size = new Vector2(width, height);
            bool selected = place.Id == selectedId;
            if (Kit.BeginTile($"##{switcherId}-problem-{place.Id}", size, out var min, out _, selected, place.Colour, Kit.Surface))
            {
                chosenId = place.Id;
                chosen = true;
            }
            var dl = ImGui.GetWindowDrawList();
            Kit.DrawGlyph(dl, place.Glyph, min + new Vector2(20, height * 0.5f), 14f, Kit.U32(place.Colour ?? Kit.Muted));
            float right = min.X + size.X - 12;
            if (place.Count > 0 && place.Colour is { } colour)
                right -= Badge(dl, new Vector2(right, min.Y + 18), place.Count, colour) + 6;
            float textW = right - (min.X + 38);
            Kit.TextFit(min + new Vector2(38, 9), place.Name, textW, Kit.Text, Kit.BodyPx);
            string sub = place.Note ?? "";
            Kit.TextFit(min + new Vector2(38, 31), sub, size.X - 50, place.Colour ?? Kit.Muted, Kit.SmallPx);
            Kit.EndTile(min, size);
            Kit.Tip((place.Where is { Length: > 0 } w ? $"{place.Name}, {w}" : place.Name) + (place.Note != null ? $": {place.Note}" : ""));
        }
        if (needs.Count > shown)
        {
            ImGui.SameLine(0, 10);
            var size = new Vector2(width, height);
            if (Kit.BeginTile($"##{switcherId}-problem-more", size, out var min, out _, false, null, Kit.Surface))
                _openRequest = switcherId;
            int more = needs.Count - shown;
            Kit.TextAt(min + new Vector2(16, 9), $"{more} more", Kit.Text, Kit.BodyPx);
            Kit.TextAt(min + new Vector2(16, 31), "see them all in the list", Kit.Faint, Kit.SmallPx);
            Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.ChevronRight, min + new Vector2(size.X - 20, height * 0.5f), 12f, Kit.U32(Kit.Muted));
            Kit.EndTile(min, size);
            Kit.Tip("Open the list: the places that need you come first.");
        }
        return chosen;
    }

    /// <summary>Where a colony or ship is, in a word: the body it is on or orbits, and the system when there are several.</summary>
    public static string? Where(IClientGalaxy galaxy, string systemId, EntitySnapshot entity, string? systemName, bool manySystems)
    {
        int? parentId = entity.GetView<OrbitView>()?.ParentId ?? entity.GetView<PositionView>()?.ParentId;
        string? body = parentId is { } pid ? galaxy.GetSystem(systemId)?.GetEntity(pid)?.GetView<NameView>()?.Name : null;
        if (!manySystems)
            return body;
        return body == null ? systemName : $"{body} · {systemName}";
    }

    static int IndexOf(IReadOnlyList<PlaceOption> places, int id)
    {
        for (int i = 0; i < places.Count; i++)
            if (places[i].Id == id)
                return i;
        return -1;
    }

    static bool Square(string id, Kit.Glyph glyph, bool enabled, string tip)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(Height);
        bool clicked = ImGui.InvisibleButton(id, size) && enabled;
        bool hover = enabled && ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, Kit.U32(hover ? Kit.SurfaceHover : Kit.Surface), 10f);
        dl.AddRect(p, p + size, Kit.U32(Kit.Line), 10f, ImDrawFlags.None, 1f);
        Kit.DrawGlyph(dl, glyph, p + size * 0.5f, 14f, Kit.U32(enabled ? hover ? Kit.Text : Kit.Muted : Kit.Alpha(Kit.Muted, 0.3f)));
        if (enabled)
            Kit.Tip(tip);
        return clicked;
    }

    static void DrawButton(Vector2 min, Vector2 size, PlaceOption current, bool lit, int count)
    {
        var dl = ImGui.GetWindowDrawList();
        var max = min + size;
        dl.AddRectFilled(min, max, Kit.U32(lit ? Kit.SurfaceHover : Kit.Surface), 10f);
        dl.AddRect(min, max, Kit.U32(lit ? Kit.Alpha(Kit.Accent, 0.6f) : Kit.Line), 10f, ImDrawFlags.None, 1f);
        float mid = min.Y + size.Y * 0.5f;
        Kit.DrawGlyph(dl, current.Glyph, new Vector2(min.X + 18, mid), 14f, Kit.U32(current.Colour ?? Kit.Muted));

        // Right to left: the chevron, then the count badge, then the name and where it is in the room that is left.
        float right = max.X - 14;
        Kit.DrawGlyph(dl, Kit.Glyph.Down, new Vector2(right - 4, mid), 11f, Kit.U32(Kit.Muted));
        right -= 18;
        if (current.Count > 0 && current.Colour is { } colour)
        {
            right -= Badge(dl, new Vector2(right, mid), current.Count, colour) + 6;
        }
        float x = min.X + 34;
        var nameSize = Kit.Measure(current.Name, Kit.BodyPx);
        float room = right - x - 4;
        Kit.TextFit(new Vector2(x, mid - nameSize.Y * 0.5f), current.Name, room, Kit.Text, Kit.BodyPx);
        if (current.Where is { Length: > 0 } where && nameSize.X + 16 < room)
        {
            float wx = x + nameSize.X + 8;
            Kit.TextFit(new Vector2(wx, mid - Kit.SmallPx * 0.5f - 1), where, right - wx - 4, Kit.Faint, Kit.SmallPx);
        }
    }

    /// <summary>A count in a small round badge, right edge at <paramref name="rightMid"/>. Returns its width.</summary>
    static float Badge(ImDrawListPtr dl, Vector2 rightMid, int count, Vector4 colour)
    {
        string text = count.ToString("N0");
        var ts = Kit.Measure(text, Kit.SmallPx);
        var size = new Vector2(MathF.Max(ts.X + 12, 22), 20);
        var p = new Vector2(rightMid.X - size.X, rightMid.Y - size.Y * 0.5f);
        dl.AddRectFilled(p, p + size, Kit.U32(Kit.Alpha(colour, 0.18f)), size.Y * 0.5f);
        dl.AddText(Styles.MediumFont, Kit.SmallPx, p + (size - ts) * 0.5f, Kit.U32(colour), text);
        return size.X;
    }

    static bool List(string id, string popupId, IReadOnlyList<PlaceOption> places, int selectedId, Vector2 at, float buttonWidth,
        string nounPlural, string? tutorialKey, out int picked)
    {
        picked = selectedId;
        bool chosen = false;
        ImGui.SetNextWindowPos(at, ImGuiCond.Appearing);
        float width = MathF.Max(buttonWidth, 400f);
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, 480));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 10));
        if (ImGui.BeginPopup(popupId))
        {
            if (_focus && _openId == id)
            {
                ImGui.SetKeyboardFocusHere();
                _focus = false;
            }
            ImGui.SetNextItemWidth(-1);
            bool enter = ImGui.InputTextWithHint($"##{id}-search", $"Search {nounPlural}", ref _search, 64, ImGuiInputTextFlags.EnterReturnsTrue);
            string search = _search.Trim();
            // Escape closes the list even while the search box has the keyboard.
            if (ImGui.IsKeyPressed(ImGuiKey.Escape))
                ImGui.CloseCurrentPopup();

            // With no search: those that need you, then each group in the order the places came. With a search: the matches, in their groups.
            var sections = new List<(string Title, List<PlaceOption> Rows)>();
            if (search.Length == 0)
            {
                var needs = places.Where(p => p.NeedsYou).ToList();
                if (needs.Count > 0 && needs.Count < places.Count)
                    sections.Add(("Needs you", needs));
                var rest = needs.Count > 0 && needs.Count < places.Count ? places.Where(p => !p.NeedsYou) : places;
                foreach (var group in rest.GroupBy(p => p.Group))
                    sections.Add((group.Key, group.ToList()));
            }
            else
            {
                foreach (var group in places.Where(p => Matches(p, search)).GroupBy(p => p.Group))
                    sections.Add((group.Key, group.ToList()));
            }

            if (sections.Count == 0)
                Kit.Small("Nothing matches.", Kit.Faint);
            else
            {
                if (enter)
                {
                    picked = sections[0].Rows[0].Id;
                    chosen = true;
                    ImGui.CloseCurrentPopup();
                }
                int rows = sections.Sum(s => s.Rows.Count);
                float listH = MathF.Min(rows * RowHeight + sections.Count * 26f + 4, 400f);
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                if (ImGui.BeginChild($"##{id}-rows", new Vector2(0, listH)))
                {
                    foreach (var (title, list) in sections)
                    {
                        ImGui.Dummy(new Vector2(0, 2));
                        Kit.Label($"{title.ToUpperInvariant()} · {list.Count}", title == "Needs you" ? Kit.Warning : Kit.Faint, Kit.SmallPx - 1);
                        foreach (var place in list)
                        {
                            if (Row(id, place, place.Id == selectedId))
                            {
                                picked = place.Id;
                                chosen = true;
                                ImGui.CloseCurrentPopup();
                            }
                            if (tutorialKey != null)
                                TutorialHighlight.Item(tutorialKey, place.Id);
                        }
                    }
                }
                ImGui.EndChild();
                ImGui.PopStyleColor();
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
        return chosen;
    }

    static bool Matches(PlaceOption place, string search)
        => place.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
           || (place.Where?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false)
           || place.Group.Contains(search, StringComparison.CurrentCultureIgnoreCase);

    static bool Row(string id, PlaceOption place, bool selected)
    {
        var p = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;
        bool clicked = ImGui.Selectable($"##{id}-row-{place.Id}", selected, ImGuiSelectableFlags.None, new Vector2(w, RowHeight - 4));
        if (place.Note != null)
            Kit.Tip(place.Note);
        var dl = ImGui.GetWindowDrawList();
        float mid = p.Y + (RowHeight - 4) * 0.5f;
        Kit.DrawGlyph(dl, place.Glyph, new Vector2(p.X + 12, mid), 12f, Kit.U32(place.Colour ?? Kit.Faint));

        float right = p.X + w - 6;
        if (place.Count > 0 && place.Colour is { } colour)
            right -= Badge(dl, new Vector2(right, mid), place.Count, colour) + 8;
        else if (place.Note != null && place.Colour is { } noteColour)
        {
            float nw = Kit.Measure(place.Note, Kit.SmallPx).X;
            if (nw < w * 0.4f)
            {
                Kit.TextAt(new Vector2(right - nw, mid - Kit.SmallPx * 0.5f - 1), place.Note, noteColour, Kit.SmallPx);
                right -= nw + 8;
            }
        }
        if (place.Where is { Length: > 0 } where)
        {
            float ww = MathF.Min(Kit.Measure(where, Kit.SmallPx).X, w * 0.35f);
            Kit.TextFit(new Vector2(right - ww, mid - Kit.SmallPx * 0.5f - 1), where, ww, Kit.Faint, Kit.SmallPx);
            right -= ww + 10;
        }
        float x = p.X + 26;
        Kit.TextFit(new Vector2(x, mid - Kit.BodyPx * 0.5f - 1), place.Name, right - x, selected ? Kit.Accent : Kit.Text, Kit.BodyPx);
        return clicked;
    }
}

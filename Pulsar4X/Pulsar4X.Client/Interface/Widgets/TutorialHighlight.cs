using System.Linq;
using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client;

/// <summary>
/// The running tutorial step's UI targets, as a path: levels split by <c>&gt;</c>, each level's alternatives split by
/// <c>|</c>. A level is what opens the next one (a toolbar button, then a tab, then the button the step is about);
/// alternatives lead to the same place (the toolbar's Colony Management button and the one on the planet's card).
/// No ImGui here, so it can be tested.
/// </summary>
public static class TutorialTargets
{
    public static List<string[]> Parse(string? path)
    {
        var levels = new List<string[]>();
        if (string.IsNullOrWhiteSpace(path))
            return levels;
        foreach (var level in path.Split('>'))
        {
            var alternatives = new List<string>();
            foreach (var alternative in level.Split('|'))
            {
                string id = alternative.Trim();
                if (id.Length > 0)
                    alternatives.Add(id);
            }
            if (alternatives.Count > 0)
                levels.Add(alternatives.ToArray());
        }
        return levels;
    }

    /// <summary>
    /// The targets to outline: the alternatives that were drawn on the deepest level that has any drawn. When the step's own
    /// button is inside a window or tab that is not open, that is whatever opens it. Empty when nothing on the path was drawn.
    /// </summary>
    public static HashSet<string> Lit(IReadOnlyList<string[]> levels, IReadOnlySet<string> drawn)
    {
        var lit = new HashSet<string>();
        for (int i = levels.Count - 1; i >= 0; i--)
        {
            foreach (var id in levels[i])
            {
                if (drawn.Contains(id))
                    lit.Add(id);
            }
            if (lit.Count > 0)
                break;
        }
        return lit;
    }

    /// <summary>True when <paramref name="id"/> is one of the alternatives on the last level: clicking it finishes the step.</summary>
    public static bool IsFinal(IReadOnlyList<string[]> levels, string id)
        => levels.Count > 0 && Array.IndexOf(levels[^1], id) >= 0;
}

/// <summary>
/// Draws a pulsing outline around the running tutorial step's targets. A button reports itself by calling
/// <see cref="Item(string)"/> just after it is drawn; what was drawn in one frame decides what is outlined in the next
/// (see <see cref="TutorialTargets.Lit"/>). A click on any final target sets <see cref="FinalClicked"/>.
/// <see cref="OfficerCommsWindow"/> sets the targets every frame.
/// </summary>
public static class TutorialHighlight
{
    static string? _stepId;
    static string? _path;
    static List<string[]> _levels = new();
    static HashSet<string> _drawn = new();
    static HashSet<string> _drawnLast = new();
    static HashSet<string> _lit = new();
    static readonly HashSet<string> _scrolledTo = new();
    static Dictionary<string, Vector2> _litCentres = new();
    static Dictionary<string, Vector2> _litCentresLast = new();
    static int _frame = -1;
    static float? _pendingScrollY;

    /// <summary>True when the running step has targets; buttons skip building their ids otherwise.</summary>
    public static bool On => _levels.Count > 0;

    /// <summary>True when <paramref name="id"/> is on the running step's path: a list that hides rows can show this one.</summary>
    public static bool Targets(string id) => _levels.Any(level => Array.IndexOf(level, id) >= 0);

    /// <summary>A final target was clicked since this step's targets were set.</summary>
    public static bool FinalClicked { get; private set; }

    /// <summary>The step's targets (<see cref="TutorialTargets"/> path), or null to outline nothing.</summary>
    public static void SetTargets(string? stepId, string? path)
    {
        NewFrame();
        if (stepId == _stepId && path == _path)
            return;
        // The same step with other targets (edited, or its line or ship changed) keeps a click already made.
        if (stepId != _stepId)
            FinalClicked = false;
        _stepId = stepId;
        _path = path;
        _levels = TutorialTargets.Parse(path);
        _scrolledTo.Clear();
        _drawn.Clear();
        _drawnLast.Clear();
        _lit.Clear();
    }

    public static void Item(string key, int entityId)
    {
        if (On)
            Item(key + ":" + entityId);
    }

    /// <summary>Call just after drawing a button (or tab, header, selectable) that a step may name.</summary>
    public static void Item(string id)
    {
        if (!On)
            return;
        NewFrame();
        _drawn.Add(id);
        if (!_lit.Contains(id))
            return;
        // A target scrolled out of its list (the selector under an entity card, a long job form), or cut by its edge, is
        // brought into view once.
        var viewport = ImGui.GetMainViewport();
        var winMin = Vector2.Max(ImGui.GetWindowPos(), viewport.WorkPos);
        var winMax = Vector2.Min(ImGui.GetWindowPos() + ImGui.GetWindowSize(), viewport.WorkPos + viewport.WorkSize);
        bool cut = ImGui.GetItemRectMin().Y < winMin.Y || ImGui.GetItemRectMax().Y > winMax.Y;
        if ((!ImGui.IsItemVisible() || cut) && _scrolledTo.Add(id))
        {
            ImGui.SetScrollHereY(0.5f);
            // A card does not scroll: the window it sits in does, when the card ends (Kit.EndCard).
            _pendingScrollY = (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) * 0.5f;
        }

        var min = ImGui.GetItemRectMin() - new Vector2(3f, 3f);
        var max = ImGui.GetItemRectMax() + new Vector2(3f, 3f);
        _litCentres[id] = (min + max) * 0.5f;
        float pulse = 0.55f + 0.45f * MathF.Sin((float)ImGui.GetTime() * 6f);
        uint colour = ImGui.GetColorU32(new Vector4(1f, 0.78f, 0.1f, pulse));
        // Drawn in the item's own window, so a window on top hides it; clipped to that window, a little past its edge.
        var drawList = ImGui.GetWindowDrawList();
        var windowPos = ImGui.GetWindowPos();
        drawList.PushClipRect(windowPos - new Vector2(4f, 4f), windowPos + ImGui.GetWindowSize() + new Vector2(4f, 4f), false);
        drawList.AddRect(min, max, colour, 4f, ImDrawFlags.None, 2.5f);
        drawList.PopClipRect();

        // On the release, not the press: the next briefing takes focus, and a button pressed but not yet released would
        // lose its click.
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && TutorialTargets.IsFinal(_levels, id))
            FinalClicked = true;
    }

    /// <summary>
    /// Call after <see cref="Item(string)"/> for a target that is open now (a folded list shown unfolded). An outlined final
    /// target that is open counts as clicked: the step wants it open, and it is, whether opened now or before.
    /// </summary>
    public static void Opened(string id)
    {
        if (On && _lit.Contains(id) && TutorialTargets.IsFinal(_levels, id))
            FinalClicked = true;
    }

    /// <summary>
    /// Called as a card (a child that does not scroll) ends: when a target inside it asked to be brought into view, the
    /// window the card sits in scrolls to put it in the middle.
    /// </summary>
    public static void ApplyPendingScroll()
    {
        if (_pendingScrollY is not { } y || ImGui.GetScrollMaxY() <= 0)
            return;
        _pendingScrollY = null;
        float middle = ImGui.GetWindowPos().Y + ImGui.GetWindowSize().Y * 0.5f;
        ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY() + y - middle, 0, ImGui.GetScrollMaxY()));
    }

    /// <summary>
    /// Dev autotest: the centre of an outlined target drawn last frame whose id starts with <paramref name="prefix"/>,
    /// so a script can click it. False when none is outlined.
    /// </summary>
    internal static bool TryGetLit(string prefix, out string id, out Vector2 centre)
    {
        foreach (var (litId, litCentre) in _litCentresLast)
        {
            if (litId.StartsWith(prefix, StringComparison.Ordinal))
            {
                (id, centre) = (litId, litCentre);
                return true;
            }
        }
        (id, centre) = ("", default);
        return false;
    }

    internal static IEnumerable<string> LitIds => _litCentresLast.Keys;

    static void NewFrame()
    {
        int frame = ImGui.GetFrameCount();
        if (frame == _frame)
            return;
        _frame = frame;
        (_drawnLast, _drawn) = (_drawn, _drawnLast);
        _drawn.Clear();
        (_litCentresLast, _litCentres) = (_litCentres, _litCentresLast);
        _litCentres.Clear();
        _lit = TutorialTargets.Lit(_levels, _drawnLast);
    }
}

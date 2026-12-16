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
    static List<string[]> _levels = new();
    static HashSet<string> _drawn = new();
    static HashSet<string> _drawnLast = new();
    static HashSet<string> _lit = new();
    static int _frame = -1;

    /// <summary>True when the running step has targets; buttons skip building their ids otherwise.</summary>
    public static bool On => _levels.Count > 0;

    /// <summary>A final target was clicked since this step's targets were set.</summary>
    public static bool FinalClicked { get; private set; }

    /// <summary>The step's targets (<see cref="TutorialTargets"/> path), or null to outline nothing.</summary>
    public static void SetTargets(string? stepId, string? path)
    {
        NewFrame();
        if (stepId == _stepId)
            return;
        _stepId = stepId;
        _levels = TutorialTargets.Parse(path);
        FinalClicked = false;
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

        var min = ImGui.GetItemRectMin() - new Vector2(3f, 3f);
        var max = ImGui.GetItemRectMax() + new Vector2(3f, 3f);
        float pulse = 0.55f + 0.45f * MathF.Sin((float)ImGui.GetTime() * 6f);
        uint colour = ImGui.GetColorU32(new Vector4(1f, 0.78f, 0.1f, pulse));
        ImGui.GetForegroundDrawList().AddRect(min, max, colour, 4f, ImDrawFlags.None, 2.5f);

        if (ImGui.IsItemClicked() && TutorialTargets.IsFinal(_levels, id))
            FinalClicked = true;
    }

    static void NewFrame()
    {
        int frame = ImGui.GetFrameCount();
        if (frame == _frame)
            return;
        _frame = frame;
        (_drawnLast, _drawn) = (_drawn, _drawnLast);
        _drawn.Clear();
        _lit = TutorialTargets.Lit(_levels, _drawnLast);
    }
}

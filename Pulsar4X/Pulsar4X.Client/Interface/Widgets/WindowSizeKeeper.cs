using System;
using System.Numerics;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Keeps a resizable window at the size the player chose (or its first-use size) while the app window changes size, and keeps
/// it from shrinking while the app is minimised.
/// <para>
/// Why it is needed: Dear ImGui clamps a window to its size constraints every frame, and while the SDL window is minimised the
/// display size is 0x0 (ImGuiSDL3.NewFrame). Constraints taken from the viewport then have a maximum of 0x0, and ImGui clamps
/// the window down to its smallest size; on restore nothing grows it back. This class leaves the constraints out while the
/// viewport is degenerate (no usable size), remembers the size the player wants, and sets it back once the viewport allows it.
/// A smaller, real viewport still clamps the window (and moves it back on screen), and a larger one later lets it grow back.
/// </para>
/// Use: <see cref="Before"/> ahead of ImGui.Begin (apply the plan with SetNextWindow*), and <see cref="After"/> inside the
/// window when it is drawn and not collapsed (a collapsed window reports only its title bar).
/// </summary>
public sealed class WindowSizeKeeper
{
    /// <summary>A viewport smaller than this in either direction is taken as minimised: no constraints, nothing remembered.</summary>
    public const float MinUsableViewport = 64f;

    /// <summary>What to tell ImGui before Begin this frame.</summary>
    /// <param name="Constrain">Whether to call SetNextWindowSizeConstraints with <paramref name="Min"/> and <paramref name="Max"/>.</param>
    /// <param name="Size">When set, SetNextWindowSize(Size, Always): the wanted size again, clamped to this viewport.</param>
    /// <param name="Pos">When set, SetNextWindowPos(Pos, Always): the window moved back on screen after the viewport changed.</param>
    public readonly record struct Plan(bool Constrain, Vector2 Min, Vector2 Max, Vector2? Size, Vector2? Pos);

    Vector2? _wanted;
    Vector2? _lastSize;
    Vector2? _lastPos;
    Vector2? _lastWork;
    // The size this frame's constraints give the wanted size; null when nothing is wanted yet or the viewport is degenerate.
    Vector2? _target;
    bool _degenerate;

    /// <summary>The size the player chose (or the first size seen); null before the window has been drawn.</summary>
    public Vector2? Wanted => _wanted;

    public static bool IsDegenerate(Vector2 workSize) => !(workSize.X >= MinUsableViewport && workSize.Y >= MinUsableViewport);

    /// <summary>
    /// The plan for this frame in a viewport of <paramref name="workSize"/> at <paramref name="workPos"/>. The window may be no
    /// smaller than <paramref name="minSize"/> (or the viewport, when that is smaller) and no larger than the viewport.
    /// </summary>
    public Plan Before(Vector2 workPos, Vector2 workSize, Vector2 minSize)
    {
        bool wasDegenerate = _degenerate;
        _degenerate = IsDegenerate(workSize);
        if (_degenerate)
        {
            _target = null;
            return new Plan(false, Vector2.Zero, Vector2.Zero, null, null);
        }

        var min = Vector2.Min(minSize, workSize);
        var max = workSize;
        Vector2? size = null;
        _target = null;
        if (_wanted is { } wanted)
        {
            var target = Vector2.Clamp(wanted, min, max);
            _target = target;
            // Back from a minimise, the size is set again whatever it was last seen at: nothing was seen while minimised.
            if (wasDegenerate || _lastSize is not { } last || !Near(last, target))
                size = target;
        }

        // The viewport changed size since the last usable frame: keep the whole window on it.
        Vector2? pos = null;
        if (_lastPos is { } p && _lastWork is { } lastWork && !Near(lastWork, workSize))
        {
            var extent = _target ?? _lastSize ?? Vector2.Zero;
            var clamped = Vector2.Max(workPos, Vector2.Min(p, workPos + workSize - extent));
            if (!Near(clamped, p))
                pos = clamped;
        }
        _lastWork = workSize;
        return new Plan(true, min, max, size, pos);
    }

    /// <summary>
    /// The window's position and size after Begin, when it was drawn and is not collapsed. A size other than the one this frame
    /// asked for is the player's own (a resize, or the size from imgui.ini on the first frame): it becomes the wanted size.
    /// </summary>
    public void After(Vector2 pos, Vector2 size)
    {
        if (_degenerate)
            return;
        if (_target is not { } target || !Near(size, target))
            _wanted = size;
        _lastSize = size;
        _lastPos = pos;
    }

    static bool Near(Vector2 a, Vector2 b) => Math.Abs(a.X - b.X) < 0.5f && Math.Abs(a.Y - b.Y) < 0.5f;
}

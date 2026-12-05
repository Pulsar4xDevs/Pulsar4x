using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface;

/// <summary>
/// A non-blocking "autosave failed" toast. Polls <see cref="IGameLifecycle.PeekAutosaveLastResult"/> on the UI
/// thread; the engine's <c>Completed</c> event fires on a worker and must not touch ImGui.
/// </summary>
public static class AutosaveFailedNotice
{
    const double ToastSeconds = 8;
    static AutosaveNoticeState? _shown;
    static string? _toast;
    static DateTime _untilUtc;

    /// <summary>Call from the main render path each frame.</summary>
    public static void DrawOverlay(IGameLifecycle? lifecycle)
    {
        var latest = lifecycle?.PeekAutosaveLastResult();
        if (latest is { Success: false } failed && !Same(failed, _shown))
        {
            _shown = failed;
            string detail = string.IsNullOrWhiteSpace(failed.Error) ? "The autosave could not be written." : failed.Error!;
            _toast = "Autosave failed: " + detail;
            _untilUtc = DateTime.UtcNow.AddSeconds(ToastSeconds);
        }

        if (_toast == null || DateTime.UtcNow > _untilUtc)
        {
            if (DateTime.UtcNow > _untilUtc)
                _toast = null;
            return;
        }

        var text = _toast;
        var size = ImGui.CalcTextSize(text);
        var pad = ImGui.GetStyle().WindowPadding;
        var win = new Vector2(size.X + pad.X * 2 + 8, size.Y + pad.Y * 2 + 8);
        var vp = ImGui.GetMainViewport();
        // Sit above the feedback toast if both are up.
        ImGui.SetNextWindowPos(new Vector2(vp.WorkPos.X + (vp.WorkSize.X - win.X) * 0.5f, vp.WorkPos.Y + vp.WorkSize.Y - win.Y - 72));
        ImGui.SetNextWindowSize(win);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav;
        if (ImGui.Begin("##autosave-failed-toast", flags))
            ImGui.TextUnformatted(text);
        ImGui.End();
    }

    static bool Same(AutosaveNoticeState a, AutosaveNoticeState? b)
        => b != null
           && a.Success == b.Success
           && a.Slot == b.Slot
           && a.GameDate == b.GameDate
           && a.Path == b.Path
           && a.Error == b.Error;
}

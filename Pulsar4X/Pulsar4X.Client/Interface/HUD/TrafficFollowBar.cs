using System;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client;

/// <summary>
/// Camera follow 1222: a small pill at the bottom middle of the map. While a drop pod, Spaceport launch or cargo shuttle of a transfer
/// the player is watching (the pinned or selected ship, colony or planet) is in flight it offers "Follow Drop Pod" (or "Follow
/// Launch", "Follow Shuttle"); while following it reads "Following Drop Pod  [Next] [Back to Ship] [Stop]"
/// (<see cref="TrafficFollowController"/>), with the vehicle's cargo manifest (<see cref="TrafficManifest"/>) above it. Hidden otherwise. Kept left of the entity card on the bottom right.
/// </summary>
internal static class TrafficFollowBar
{
    // The entity card's width and margin on the bottom right (EntityCard), and a guess at half this pill's width.
    const float CardWidth = 480, CardMargin = 24, HalfWidth = 200;

    static IntPtr _pillWindow;

    const ImGuiWindowFlags Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.AlwaysAutoResize
        | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav
        | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse
        // Clicking the pill must not lift it back over the windows it sits under.
        | ImGuiWindowFlags.NoBringToFrontOnFocus;

    internal static void Display(GlobalUIState state)
    {
        if (!state.IsGameLoaded || state.SelectedSysMapRender is not { } map)
            return;
        var follow = state.TrafficFollow;
        TrafficVehicle? offer = follow.Active ? null : map.FollowOffer();
        if (!follow.Active && offer == null)
            return;

        var work = ImGui.GetMainViewport();
        float x = Math.Min(work.WorkPos.X + work.WorkSize.X * 0.5f, work.WorkPos.X + work.WorkSize.X - CardWidth - CardMargin - HalfWidth);
        float y = work.WorkPos.Y + work.WorkSize.Y - 12;
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always, new Vector2(0.5f, 1f));
        ImGui.SetNextWindowBgAlpha(0.7f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Kit.WindowRounding);
        float top = y;
        try
        {
            using var w = Window.Scope("###traffic-follow-bar", Flags);
            _pillWindow = igGetCurrentWindow();
            SendCurrentWindowToBack();
            if (!w.Visible)
                return;
            top = y - ImGui.GetWindowSize().Y;
            if (offer is { } vehicle)
            {
                if (ImGui.Button(TrafficFollowController.FollowLabel(vehicle.Key.Kind)))
                    map.FollowStart(vehicle);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Ride the camera with it. Esc, Stop or dragging the map lets go.");
                return;
            }

            bool returning = follow.Mode == TrafficFollowController.FollowMode.Returning;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(returning ? "Returning" : follow.Target is { } target
                ? "Following " + TrafficFollowController.Name(target.Kind)
                : "Following");
            ImGui.SameLine();
            if (returning)
                ImGui.BeginDisabled();
            if (ImGui.Button("Next"))
                map.FollowNext();
            ImGui.SameLine();
            if (ImGui.Button(BackLabel(state, follow.OriginPin)))
                map.FollowBack();
            if (returning)
                ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Stop"))
                follow.Release();
        }
        finally
        {
            ImGui.PopStyleVar();
        }
        if (follow.Active && map.FollowManifest() is { } manifest)
            DisplayManifest(manifest, new Vector2(x, top - 8));
    }

    // The cargo manifest of the vehicle followed, a card standing on the pill (bottom middle at `at`).
    static void DisplayManifest(TrafficManifest manifest, Vector2 at)
    {
        ImGui.SetNextWindowPos(at, ImGuiCond.Always, new Vector2(0.5f, 1f));
        ImGui.SetNextWindowBgAlpha(0.7f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Kit.WindowRounding);
        try
        {
            using var w = Window.Scope("###traffic-manifest", Flags | ImGuiWindowFlags.NoInputs);
            // Behind the regular windows, but still over the pill it stands on: send it to the back, then the pill
            // behind it again.
            SendCurrentWindowToBack();
            if (_pillWindow != IntPtr.Zero)
                igBringWindowToDisplayBack(_pillWindow);
            if (!w.Visible)
                return;
            ImGui.TextUnformatted(manifest.Route);
            PlainText.Disabled(manifest.Status);
            ImGui.Separator();
            foreach (var line in manifest.Goods)
                ImGui.TextUnformatted(line);
            if (manifest.Total.Length > 0)
                PlainText.Disabled(manifest.Total);
        }
        finally
        {
            ImGui.PopStyleVar();
        }
    }

    // "Back to Ship", "Back to Colony" or "Back to Planet" by what the camera was pinned to; "Back" when it was free.
    static string BackLabel(GlobalUIState state, int? originPin)
    {
        if (originPin is not { } id || state.GameClient?.Galaxy.GetSystem(state.SelectedStarSystemId)?.GetEntity(id) is not { } entity)
            return "Back";
        if (entity.HasView<ShipView>())
            return "Back to Ship";
        if (entity.HasView<ColonyView>())
            return "Back to Colony";
        return entity.HasView<BodyView>() ? "Back to Planet" : "Back";
    }

    // ImGui draws windows in its display order and keeps a window where it was unless it is focused, so a pill submitted
    // after the regular windows stays on top of them (it covered the Fleets & Orders Execute button). ImGui.NET does not
    // expose the ordering calls, so these go to cimgui directly.
    const string Cimgui = "cimgui";

    [DllImport(Cimgui, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr igGetCurrentWindow();

    [DllImport(Cimgui, CallingConvention = CallingConvention.Cdecl)]
    static extern void igBringWindowToDisplayBack(IntPtr window);

    /// <summary>Puts the window being drawn behind every other window. Call right after its Begin.</summary>
    internal static void SendCurrentWindowToBack()
    {
        var window = igGetCurrentWindow();
        if (window != IntPtr.Zero)
            igBringWindowToDisplayBack(window);
    }
}

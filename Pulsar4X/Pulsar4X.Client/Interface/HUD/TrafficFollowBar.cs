using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client;

/// <summary>
/// Camera follow 1222: a small pill at the bottom middle of the map. While a drop pod, Spaceport launch or cargo shuttle of a transfer
/// the player is watching (the pinned or selected ship, colony or planet) is in flight it offers "Follow Drop Pod" (or "Follow
/// Launch", "Follow Shuttle"); while following it reads "Following Drop Pod  [Next] [Back to Ship] [Stop]"
/// (<see cref="TrafficFollowController"/>). Hidden otherwise. Kept left of the entity card on the bottom right.
/// </summary>
internal static class TrafficFollowBar
{
    // The entity card's width and margin on the bottom right (EntityCard), and a guess at half this pill's width.
    const float CardWidth = 480, CardMargin = 24, HalfWidth = 200;

    const ImGuiWindowFlags Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.AlwaysAutoResize
        | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav
        | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse;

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
        try
        {
            using var w = Window.Scope("###traffic-follow-bar", Flags);
            if (!w.Visible)
                return;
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
}

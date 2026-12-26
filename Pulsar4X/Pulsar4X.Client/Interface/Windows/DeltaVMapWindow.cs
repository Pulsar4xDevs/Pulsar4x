using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// ADA-284: the current system's delta-v map, KSP subway style. The hub's ground climbs to its low orbit; a trunk runs down from that
/// low orbit, and each planet (and each moon of the hub) is a line off it: transfer burn, intercept, capture into low orbit, landing.
/// A moon of another planet hangs off that planet's intercept: the arrival is braked at the moon's orbit. An orange AB marks where the air can do the braking (aerocapture, and
/// the aerobraked landing the Spaceport pays only the deorbit burn for). Figures are m/s from the engine (<see cref="IGameClient.PreviewDeltaVMap"/>).
/// </summary>
public class DeltaVMapWindow : UniquePulsarGuiWindow<DeltaVMapWindow>
{
    const float Segment = 120f;
    const float RowHeight = 34f;
    const float Node = 5f;

    static readonly uint Trunk = ImGui.ColorConvertFloat4ToU32(new Vector4(0.85f, 0.85f, 0.85f, 1f));
    static readonly uint Aero = ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 0.6f, 0.15f, 1f));
    static readonly uint Label = ImGui.ColorConvertFloat4ToU32(new Vector4(0.95f, 0.95f, 0.95f, 1f));
    static readonly uint Dim = ImGui.ColorConvertFloat4ToU32(new Vector4(0.65f, 0.65f, 0.65f, 1f));

    DeltaVMapView? _map;
    string? _mapSystemId;
    bool _showTotals;

    internal static DeltaVMapWindow GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<DeltaVMapWindow>(out var window))
            return window;
        return _uiState.WindowManager.AddUniqueWindow(new DeltaVMapWindow());
    }

    internal override void Display()
    {
        if (!IsActive)
            return;
        ImGui.SetNextWindowSize(new Vector2(900, 600), ImGuiCond.FirstUseEver);
        using var w = Window.Scope("Delta-v Map", ref IsActive, _flags);
        if (!w.Visible)
            return;

        string systemId = _uiState.SelectedStarSystemId;
        bool refresh = ImGui.Button("Refresh");
        ImGui.SameLine();
        ImGui.Checkbox("Totals from the hub's low orbit", ref _showTotals);
        if (_uiState.GameClient != null && (refresh || _map == null || _mapSystemId != systemId))
        {
            _map = _uiState.GameClient.PreviewDeltaVMap(systemId);
            _mapSystemId = systemId;
        }
        if (_map == null || _map.Reason.Length > 0 || _map.Bodies.Count == 0)
        {
            PlainText.Disabled(_map?.Reason is { Length: > 0 } reason ? reason : "No delta-v map for this system.");
            return;
        }
        ImGui.TextDisabled("km/s. Transfer leaves the low orbit it hangs from; capture brakes into the body's low orbit; then landing.");
        ImGui.TextColored(new Vector4(1f, 0.6f, 0.15f, 1f), "AB");
        ImGui.SameLine();
        ImGui.TextDisabled("aerobraking: the air can capture, and landing costs only the deorbit burn.");

        ImGui.BeginChild("##dvmap", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar);
        Draw(_map);
        ImGui.EndChild();
    }

    /// <summary>The map, one row a body; reserves its size so the child scrolls.</summary>
    void Draw(DeltaVMapView map)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos() + new Vector2(10, 20);
        var hub = map.Bodies[0];
        float trunkX = origin.X + Segment;
        var lowOrbitAt = new Dictionary<int, Vector2>();
        var interceptAt = new Dictionary<int, Vector2>();

        // The hub: its ground, the climb, its low orbit at the top of the trunk.
        var hubGround = new Vector2(origin.X, origin.Y);
        var hubLow = new Vector2(trunkX, origin.Y);
        lowOrbitAt[hub.BodyId] = hubLow;
        Leg(draw, hubGround, hubLow, hub.LaunchDv_mps, Trunk, false, "launch");
        NodeAt(draw, hubGround, Trunk, hub.Name + " surface", map.OriginId == hub.BodyId ? "you are here" : "");
        NodeAt(draw, hubLow, Trunk, "", $"Low {hub.Name} orbit, {hub.LowOrbitAltitude_m / 1000:N0} km up");
        draw.AddText(hubLow + new Vector2(8, -18), Label, "Low " + hub.Name + " orbit");

        float y = origin.Y + RowHeight * 1.5f;
        float right = hubLow.X + 200;
        for (int i = 1; i < map.Bodies.Count; i++)
        {
            var body = map.Bodies[i];
            // A moon of another planet leaves that planet's intercept; anything else a low orbit.
            if (!(body.FromIntercept ? interceptAt : lowOrbitAt).TryGetValue(body.FromBodyId, out var start))
                start = hubLow;
            uint colour = Colour(body.BodyId);
            var junction = new Vector2(start.X, y);
            draw.AddLine(new Vector2(start.X, start.Y + Node), junction, body.FromBodyId == hub.BodyId ? Trunk : Dim, 2f);
            var intercept = junction + new Vector2(Segment, 0);
            var low = intercept + new Vector2(Segment, 0);
            Leg(draw, junction, intercept, body.TransferDv_mps, colour, false, "transfer");
            Leg(draw, intercept, low, body.CaptureDv_mps, colour, body.Atmosphere, "capture");
            NodeAt(draw, junction, colour, "", body.FromIntercept
                ? $"Arriving at {Name(map, body.FromBodyId)}: brake at {body.Name}'s orbit"
                : $"Leave low {Name(map, body.FromBodyId)} orbit for {body.Name}");
            NodeAt(draw, intercept, colour, "", $"{body.Name} intercept");
            string lowTip = $"Low {body.Name} orbit, {body.LowOrbitAltitude_m / 1000:N0} km up; {body.FromHubDv_mps / 1000:0.00} km/s from low {hub.Name} orbit";
            NodeAt(draw, low, colour, "", lowTip);
            lowOrbitAt[body.BodyId] = low;
            interceptAt[body.BodyId] = intercept;
            var end = low;
            if (body.Landable)
            {
                var ground = low + new Vector2(Segment, 0);
                Leg(draw, low, ground, body.LandingDv_mps, colour, body.Atmosphere, "landing");
                NodeAt(draw, ground, colour, "", $"{body.Name} surface; {body.LaunchDv_mps / 1000:0.00} km/s back up to low orbit");
                end = ground;
            }
            string name = body.Name + (map.OriginId == body.BodyId ? " (you are here)" : "");
            if (_showTotals)
                name += $"   {body.FromHubDv_mps / 1000:0.00} km/s to orbit"
                        + (body.Landable ? $", {(body.FromHubDv_mps + body.LandingDv_mps) / 1000:0.00} to land" : "");
            draw.AddText(end + new Vector2(10, -8), Label, name);
            right = Math.Max(right, end.X + 10 + ImGui.CalcTextSize(name).X);
            y += RowHeight;
        }
        ImGui.Dummy(new Vector2(right - origin.X + 20, y - origin.Y + 10));
    }

    static string Name(DeltaVMapView map, int bodyId)
    {
        foreach (var body in map.Bodies)
            if (body.BodyId == bodyId)
                return body.Name;
        return "?";
    }

    /// <summary>One leg: a line from <paramref name="a"/> to <paramref name="b"/>, its km/s above it, an AB marker where air brakes it.</summary>
    static void Leg(ImDrawListPtr draw, Vector2 a, Vector2 b, double dv_mps, uint colour, bool aerobrake, string what)
    {
        draw.AddLine(a, b, colour, 3f);
        string text = (dv_mps / 1000).ToString("0.00");
        var size = ImGui.CalcTextSize(text);
        var mid = (a + b) / 2;
        draw.AddText(mid - new Vector2(size.X / 2, size.Y + 3), Label, text);
        if (aerobrake)
        {
            draw.AddTriangleFilled(mid + new Vector2(-5, 4), mid + new Vector2(5, 4), mid + new Vector2(0, 12), Aero);
            draw.AddText(mid + new Vector2(8, 2), Aero, "AB");
        }
        if (ImGui.IsMouseHoveringRect(Vector2.Min(a, b) - new Vector2(0, 8), Vector2.Max(a, b) + new Vector2(0, 8)))
            PlainText.Tooltip($"{what}: {dv_mps:N0} m/s" + (aerobrake ? (what == "landing" ? " (aerobraking: the deorbit burn only)" : " (aerocapture possible)") : ""));
    }

    static void NodeAt(ImDrawListPtr draw, Vector2 at, uint colour, string label, string tooltip)
    {
        draw.AddCircleFilled(at, Node, colour);
        draw.AddCircle(at, Node, Trunk);
        if (label.Length > 0)
            draw.AddText(at + new Vector2(-10, 8), Label, label);
        if (tooltip.Length > 0 && ImGui.IsMouseHoveringRect(at - new Vector2(Node + 2, Node + 2), at + new Vector2(Node + 2, Node + 2)))
            PlainText.Tooltip(tooltip);
    }

    /// <summary>A steady line colour for a body, from its id.</summary>
    static uint Colour(int bodyId)
    {
        float hue = (bodyId * 0.61803398875f) % 1f;
        ImGui.ColorConvertHSVtoRGB(hue, 0.55f, 0.95f, out float r, out float g, out float b);
        return ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, 1f));
    }
}

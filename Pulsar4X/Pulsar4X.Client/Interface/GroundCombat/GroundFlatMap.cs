using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client;

/// <summary>
/// The whole surface of a planet unfolded (equirectangular), with the colonies on it, the armies, their ways and what they are about: the Map view
/// of the Ground Forces window. Its picture of the ground is the one that the globe on the system map is drawn with.
/// </summary>
internal sealed class GroundFlatMap
{
    const float MostZoom = 12, ColonyPx = 9, NamesFromPx = 900;

    readonly ArmyMarks _marks = new();
    readonly List<Orbital.Vector3> _way = new();
    int _body = -1;
    /// <summary>The army picked, or -1.</summary>
    int _army = -1;
    float _zoom = 1;
    /// <summary>What is in the middle of the picture, as shares of the map's width and height.</summary>
    Vector2 _middle = new(0.5f);

    /// <summary>Shows an army from near, and picks it.</summary>
    internal void Show(GroundArmyView army)
    {
        (_body, _army, _zoom) = (army.BodyId, army.Id, 4);
        var (u, v) = SurfaceLines.Unfold(army.LatitudeDeg, army.LongitudeDeg);
        _middle = new Vector2((float)u, (float)v);
    }

    internal void Draw(IGameClient client, GlobalUIState state, GroundForcesView forces)
    {
        var tracks = GroundForcesSource.Tracks(client);
        // Those with armies first.
        var bodies = forces.Armies.Select(a => (a.BodyId, a.BodyName)).Concat(forces.Sites.Select(s => (s.BodyId, s.BodyName))).DistinctBy(b => b.BodyId).ToList();
        if (bodies.Count == 0)
        {
            Kit.Empty("ground-no-map", Kit.Glyph.Globe, "No planet to show", "There is a map of every planet with a colony or an army of yours.");
            return;
        }
        int body = GroundForcesWindow.Pick("##map-body", bodies, _body, 190);
        if (body != _body)
        {
            (_body, _zoom) = (body, 1);
            _middle = new Vector2(0.5f);
        }
        var system = client.Galaxy.KnownSystems.FirstOrDefault(s => client.Galaxy.GetSystem(s.SystemId)?.GetEntity(body) != null);
        if (system != null)
        {
            Kit.SameLineIfFits(170);
            if (Kit.Button("Show on the globe", Kit.Tone.Secondary, Kit.Glyph.Globe, height: 28, px: Kit.SmallPx))
                MapZoomTo.ZoomAndPin(state, body, system.SystemId);
            Kit.Tip("Goes to the planet on the system map, where the same armies are on the globe.");
        }
        // Always there, so that the map does not move under the pointer.
        Kit.SameLineIfFits(115);
        if (Kit.Button("Whole planet", Kit.Tone.Ghost, Kit.Glyph.Contract, height: 28, enabled: _zoom > 1, px: Kit.SmallPx))
            _zoom = 1;

        var room = ImGui.GetContentRegionAvail();
        float width = Math.Clamp(2 * (room.Y - 150), 320, Math.Max(320, room.X));
        Map(client, state, forces, tracks, system == null ? null : client.Galaxy.GetSystem(system.SystemId)?.GetEntity(body), new Vector2(width, width / 2));

        Kit.Small("Wheel: closer. Drag: move the map. Click an army for more.", Kit.Faint);
        Legend();
        if (forces.Armies.FirstOrDefault(a => a.Id == _army && a.BodyId == _body) is { } army)
            Card(army);
        else if (forces.Armies.All(a => a.BodyId != _body))
            Kit.Small("No army of yours is here.");
    }

    void Map(IGameClient client, GlobalUIState state, GroundForcesView forces, IReadOnlyList<ArmyTrack> tracks, EntitySnapshot? planet, Vector2 size)
    {
        var origin = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        ImGui.InvisibleButton("##ground-flat-map", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        bool hovered = ImGui.IsItemHovered();
        ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
        var io = ImGui.GetIO();
        if (hovered && io.MouseWheel != 0)
        {
            // What is under the mouse stays under it.
            Vector2 off = (io.MousePos - origin - size / 2) / size, under = _middle + off / _zoom;
            _zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, io.MouseWheel), 1, MostZoom);
            _middle = under - off / _zoom;
        }
        if (ImGui.IsItemActive() && (ImGui.IsMouseDragging(ImGuiMouseButton.Left) || ImGui.IsMouseDragging(ImGuiMouseButton.Right)))
            _middle -= io.MouseDelta / size / _zoom;
        var seen = new Vector2(0.5f / _zoom);
        _middle = Vector2.Clamp(_middle, seen, Vector2.One - seen);
        Vector2 At((double U, double V) p) => origin + size / 2 + (new Vector2((float)p.U, (float)p.V) - _middle) * size * _zoom;

        dl.AddRectFilled(origin, origin + size, Kit.U32(Kit.Sunken));
        dl.PushClipRect(origin, origin + size, true);
        if (planet?.GetView<BodySurfaceView>() is { } surface)
        {
            var cache = BodySurfaceCache.Shared;
            var renderer = state.ViewPort.Renderer;
            var picture = surface.TexturePath != null && state.GameSettings.MapPhotoTextures && !cache.FileFailed(surface.TexturePath)
                ? cache.TryTexture(new BodySurfaceCache.Key(surface.Params, MapLod.FineTextureWidth, surface.TexturePath), renderer)
                : cache.TryTexture(new BodySurfaceCache.Key(surface.Params, MapLod.FineTextureWidth, Mask: surface.MaskPath), renderer);
            if (picture != IntPtr.Zero)
                dl.AddImage(picture.ToTextureRef(), At((0, 0)), At((1, 1)));
            else
                Kit.TextAt(origin + size / 2 - new Vector2(60, 8), "Drawing the map...", Kit.Muted);
        }
        // Every 30 degrees, the equator and the prime meridian stronger.
        for (int degrees = -150; degrees <= 150; degrees += 30)
        {
            uint line = Kit.U32(new Vector4(1, 1, 1, degrees == 0 ? 0.22f : 0.09f));
            dl.AddLine(At(SurfaceLines.Unfold(90, degrees)), At(SurfaceLines.Unfold(-90, degrees)), line, 1);
            if (Math.Abs(degrees) < 90)
                dl.AddLine(At((0, SurfaceLines.Unfold(degrees, 0).V)), At((1, SurfaceLines.Unfold(degrees, 0).V)), line, 1);
        }

        // On a small map they would lie over one another; the pointer tells them there.
        bool names = size.X * _zoom >= NamesFromPx;
        string tip = "";
        foreach (var site in forces.Sites.Where(s => s.BodyId == _body))
        {
            var c = At(SurfaceLines.Unfold(site.LatitudeDeg, site.LongitudeDeg));
            var half = new Vector2(ColonyPx / 2);
            dl.AddRectFilled(c - half - Vector2.One, c + half + Vector2.One, Kit.U32(new Vector4(0, 0, 0, 0.8f)));
            dl.AddRectFilled(c - half, c + half, Kit.U32(site.Yours ? new Vector4(1, 0.9f, 0.3f, 1) : Kit.Danger));
            if (names)
            {
                // Under the square; the armies there stand above it.
                var name = c + new Vector2(-Kit.Measure(site.Name, Kit.SmallPx).X / 2, ColonyPx / 2 + 2);
                Kit.TextAt(name + Vector2.One, site.Name, new Vector4(0, 0, 0, 0.9f), Kit.SmallPx);
                Kit.TextAt(name, site.Name, Kit.Text, Kit.SmallPx);
            }
            if (hovered && Vector2.Distance(io.MousePos, c) < ColonyPx)
                tip = $"{site.Name}\n{(site.Yours ? "Your colony" : "A colony of others")}";
        }

        var now = client.Galaxy.Time is { } time ? MapDisplayClock.Shared.Now(time) : default;
        _marks.Clear();
        foreach (var track in tracks)
        {
            if (track.Army.BodyId != _body)
                continue;
            track.WayFrom(now, _way);
            if (track.Goes)
            {
                foreach (var piece in SurfaceLines.Unfold(_way))
                {
                    foreach (var point in piece)
                        _marks.LineTo(At(point));
                    _marks.EndLine(dl, track, 1, track.Army.Id == _army);
                }
                _marks.AddGoal(track, At(SurfaceLines.Unfold(track.Goal)));
            }
            _marks.AddArmy(track, At(SurfaceLines.Unfold(_way[0])));
        }
        var over = _marks.Draw(dl, 1, hovered ? io.MousePos : null, _army, names);
        dl.PopClipRect();
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line));

        if (over != null)
            tip = ArmyMarks.Tip(over);
        if (tip.Length > 0)
            PlainText.Tooltip(tip);
        // A click, and not the end of a drag.
        if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Length() == 0)
            _army = over?.Army.Id ?? -1;
    }

    static void Legend()
    {
        foreach (var mission in Enum.GetValues<GroundMission>())
        {
            string name = ArmyMarks.MissionName(mission);
            float width = 24 + Kit.Measure(name, Kit.SmallPx).X;
            if (mission > 0)
                Kit.SameLineIfFits(width, 12);
            var at = ImGui.GetCursorScreenPos();
            ArmyMarks.Badge(ImGui.GetWindowDrawList(), at + new Vector2(11, 11), mission, 1, false);
            Kit.TextAt(at + new Vector2(24, 4), name, Kit.Muted, Kit.SmallPx);
            ImGui.Dummy(new Vector2(width, 22));
        }
    }

    static void Card(GroundArmyView army)
    {
        Kit.BeginCard("map-army", ArmyMarks.Side(army.Yours), padding: 12);
        Kit.Label(army.Name, px: Kit.TitlePx);
        Kit.SameLineIfFits(140, 10);
        Kit.Pill(ArmyMarks.MissionName(army.Mission), ArmyMarks.MissionColour(army.Mission));
        ArmyMarks.StationPill(army);
        if (army.Ferry.Length > 0)
        {
            Kit.SameLineIfFits(180, 6);
            Kit.Pill(army.Ferry, Kit.Teal);
        }
        Kit.Wrapped($"It {(army.BattleId >= 0 ? "is " : "")}{army.Doing}.", Kit.Text, Kit.SmallPx);
        Kit.Small($"{army.Fit} of {army.Strength} fit. Marches {army.KmPerDay:0} km a day over open, level ground.");
        if (army.Going.Length > 0)
            Kit.Wrapped(army.Going, Kit.Text, Kit.SmallPx);
        Kit.Wrapped(string.Join(", ", army.Groups.Select(g => $"{g.Count} x {g.Name}")), Kit.Muted, Kit.SmallPx);
        if (army.Defence.Length > 0)
            Kit.Wrapped(army.Defence, Kit.Text, Kit.SmallPx);
        Kit.EndCard();
    }
}

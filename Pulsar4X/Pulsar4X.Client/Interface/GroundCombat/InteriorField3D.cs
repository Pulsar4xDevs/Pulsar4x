using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>The 3D view of a fight inside a ship or colony: shows an <see cref="InteriorScene3D"/>, with the mouse on it and words over it.</summary>
internal sealed class InteriorField3D : IDisposable
{
    InteriorScene3D _scene;
    readonly GroundRasterTexture _texture = new("InteriorField3D");
    bool _bars = true, _names = true;
    int _picked = -1, _followed = -1;
    float _dragged;

    public InteriorScene3D Scene => _scene;
    /// <summary>Where on the screen the picture was last drawn.</summary>
    internal Vector2 Origin { get; private set; }

    public InteriorField3D(GroundInteriorView view) => _scene = new InteriorScene3D(view);

    /// <summary>Goes with the fight that is shown: with its next beats, or to another one.</summary>
    public void Show(GroundInteriorView view)
    {
        if (_scene.IsOf(view))
            _scene.Update(view);
        else
            (_scene, _picked, _followed) = (new InteriorScene3D(view), -1, -1);
    }

    /// <summary>The buttons for the camera and the words, beside the switch to 3D.</summary>
    public void Controls(InteriorPlayer player, bool now)
    {
        var camera = _scene.Camera;
        ImGui.SameLine(0, 12);
        if (Kit.Chip("Overview", false))
            Free(_scene.Overview);
        Kit.Tip("All rooms from high up, as on the plan.");
        ImGui.SameLine();
        if (Kit.Chip("Reset", false))
            Free(_scene.Reset);
        if (now)
            _followed = -1;
        else
        {
            ImGui.SameLine();
            if (Kit.Chip("Close Up", false))
                Free(() => _scene.Closer(_scene.Groups.TryGetValue(_picked, out var g) ? new Vector2(g.Foot.X, g.Foot.Y) : _scene.Action(player)));
            Kit.Tip("Close to the group picked, or to where the fighting is.");
            ImGui.SameLine();
            if (Kit.Chip("Follow", _followed >= 0))
                _followed = _followed >= 0 ? -1 : _picked;
            Kit.Tip(_picked < 0 && _followed < 0 ? "Click a group first: the camera then goes with it." : "The camera goes with the group picked.");
            ImGui.SameLine(0, 12);
            if (Kit.Chip("Bars", _bars))
                _bars = !_bars;
            Kit.Tip("How many of each group are fit, and how hard it is pressed.");
        }
        ImGui.SameLine();
        if (Kit.Chip("Names", _names))
            _names = !_names;
        Kit.Tip("What each room is.");
    }

    void Free(Action view)
    {
        _followed = -1;
        view();
    }

    /// <summary>Draws the rooms.</summary>
    /// <param name="now">The place as it is now, without the fight, instead.</param>
    public void Display(InteriorPlayer player, InteriorFrame? now, Vector2 size)
    {
        var origin = Origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##siege-field", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool hovered = ImGui.IsItemHovered();
        var camera = _scene.Camera;
        if (GroundField3D.Steer(camera, ref _dragged))
            _followed = -1;
        if (_followed >= 0 && _scene.Groups.TryGetValue(_followed, out var followed))
            camera.Look(new Vector2(followed.Foot.X, followed.Foot.Y), camera.Yaw * 180 / MathF.PI, camera.Pitch * 180 / MathF.PI, camera.Distance);

        _scene.Paint(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y), player, now, ImGui.GetTime(), _picked);
        _texture.Upload(_scene.Picture);

        var view = player.View;
        var frame = now ?? (player.Share < InteriorScene3D.FallsAt ? player.Before : player.After);
        var mouse = ImGui.GetIO().MousePos - origin;
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        _texture.Draw(dl, origin);
        int over = hovered ? _scene.GroupAt(mouse) : -1, room = hovered && over < 0 ? _scene.RoomUnder(mouse) : -1;
        foreach (var r in view.Rooms)
            if (_names || r.Id == room)
                RoomName(dl, origin, r, frame.Rooms[r.Id], r.Id == room);
        if (view.IsShip)
            foreach (var (at, text) in _scene.Ends)
                if (camera.Project(at, out var p, out _))
                    GroundField3D.Words(dl, origin + p, text, Kit.Muted);
        foreach (var (index, group) in _scene.Groups)
            if (_bars || index == _picked || index == over)
                Label(dl, view, origin, group, frame.Groups[index]);
        string note = "Rooms are not to scale; people are drawn larger.";
        dl.AddRectFilled(origin, origin + new Vector2(Kit.Measure(note, Kit.SmallPx).X + 20, 52), Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.6f)), 4);
        Kit.TextAt(origin + new Vector2(10, 8), now != null ? "As it is now" : $"{player.TimeText(player.At)} of {player.TimeText(view.Beats)}", Kit.Text, 20);
        Kit.TextAt(origin + new Vector2(10, 32), note, Kit.Muted, Kit.SmallPx);
        Kit.TextAt(origin + new Vector2(10, size.Y - 20), $"Outside: {GroundSiegeWindow.AirName(view.OutsideAir)}, {view.OutsideKPa:0} kPa", Kit.Text, Kit.SmallPx);
        if (!view.IsShip)
            GroundField3D.Compass(dl, camera, origin + new Vector2(size.X - 34, 34));
        dl.PopClipRect();
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line));

        if (!hovered || ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && _dragged < 4)
            _picked = over;
        if (over >= 0)
            PlainText.Tooltip(GroundSiegeWindow.GroupTip(view, over, frame));
        else if (_scene.PassageAt(mouse) is >= 0 and var passage)
            PlainText.Tooltip(GroundSiegeWindow.PassageTip(view, passage, frame));
        else if (room >= 0)
            PlainText.Tooltip(GroundSiegeWindow.RoomTip(view, room, _scene.DeckOf(room), frame));
    }

    /// <summary>On the edge of the floor that is nearest to who looks, as far as it fits there.</summary>
    void RoomName(ImDrawListPtr dl, Vector2 origin, InteriorRoomView room, InteriorRoomFrame frame, bool whole)
    {
        var (from, to) = _scene.NearEdge(room.Id);
        if (!_scene.Camera.Project(from, out var a, out _) || !_scene.Camera.Project(to, out var b, out _))
            return;
        float wide = MathF.Abs(a.X - b.X);
        string name = char.ToUpperInvariant(room.Name[0]) + room.Name[1..];
        // As many words of it as there is room for, and at least the first one that says something.
        if (!whole && Kit.Measure(name, Kit.SmallPx).X > wide && name.Split(' ', 2) is ["Prefab" or "Starter" or "Outpost" or "Ship", var rest])
            name = rest;
        while (!whole && name.LastIndexOf(' ') is > 0 and var end && Kit.Measure(name, Kit.SmallPx).X > wide)
            name = name[..end];
        if (!whole && Kit.Measure(name, Kit.SmallPx).X > wide + 24)
            return;
        GroundField3D.Words(dl, origin + (a + b) / 2, name, whole ? Kit.Accent : frame.Air == InteriorAir.Good ? Kit.Text : Kit.Warning);
    }

    void Label(ImDrawListPtr dl, GroundInteriorView view, Vector2 origin, InteriorScene3D.Placed group, InteriorGroupFrame frame)
    {
        if (!_scene.Camera.Project(group.Top, out var at, out _))
            return;
        at += origin;
        var colour = GroundSymbols.Side(view.Groups[group.Index].Side, view.YourSide);
        bool gave = frame.Status == "surrendered";
        float alpha = frame.InFight || gave ? 1 : 0.45f;
        string fit = frame.Fit + (gave ? " gave up" : frame.InFight && frame.Mood is "routing" or "broken" ? " !" : "");
        var half = new Vector2(Kit.Measure(fit, Kit.SmallPx).X / 2 + 5, 9);
        at.Y -= half.Y;
        dl.AddRectFilled(at - half, at + half, Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.8f * alpha)), 3);
        dl.AddRect(at - half, at + half, Kit.U32(Kit.Alpha(colour, alpha)), 3, ImDrawFlags.None, group.Index == _picked ? 2.5f : 1.2f);
        Kit.TextAt(at - new Vector2(half.X - 5, 7), fit, Kit.Alpha(Kit.Text, alpha), Kit.SmallPx);
        if (frame.InFight)
            dl.AddRectFilled(new Vector2(at.X - half.X + 1, at.Y + half.Y - 3), new Vector2(at.X - half.X + 1 + (2 * half.X - 2) * (float)Math.Clamp(frame.Suppression / 100, 0, 1), at.Y + half.Y - 1), Kit.U32(Kit.Warning));
    }

    public void Dispose() => _texture.Dispose();
}

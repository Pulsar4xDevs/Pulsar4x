using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>The 3D view of the ground battle playback: shows a <see cref="GroundScene3D"/>, with the mouse on it and words over it.</summary>
internal sealed class GroundField3D : IDisposable
{
    /// <summary>Beats a second at which the shots of a beat are shown over and over while the playhead rests on it.</summary>
    const double RestingBeats = 0.4;

    readonly GroundScene3D _scene;
    IntPtr _texture;
    (int, int) _textureSize;
    bool _bars = true, _names;
    int _followed = -1;
    /// <summary>How far the mouse has gone since its button went down: a click is one that stayed.</summary>
    float _dragged;

    public GroundScene3D Scene => _scene;
    /// <summary>Where on the screen the picture was last drawn.</summary>
    internal Vector2 Origin { get; private set; }
    /// <summary>The clock in seconds, for a picture that is always the same; null for the time that passes.</summary>
    internal double? Clock { get; set; }

    public GroundField3D(GroundClashPlayer player) => _scene = new GroundScene3D(player);

    /// <summary>The buttons for the camera and the words, beside the switch to 3D.</summary>
    public void Controls(GroundClashPlayer player, int group)
    {
        var camera = _scene.Camera;
        ImGui.SameLine(0, 12);
        if (Kit.Chip("Overview", false))
            Free(camera.Overview);
        Kit.Tip("The whole field from high up, north at the top.");
        ImGui.SameLine();
        if (Kit.Chip("Low Angle", false))
            Free(() => camera.LowAngle(_scene.Groups.TryGetValue(group, out var g) ? new Vector2(g.Foot.X, g.Foot.Y) : _scene.Action(player.Beat)));
        Kit.Tip("Close over the ground, at the group picked or where the fighting is.");
        ImGui.SameLine();
        if (Kit.Chip("Reset", false))
            Free(camera.Reset);
        ImGui.SameLine();
        if (Kit.Chip("Follow", _followed >= 0))
            _followed = _followed >= 0 ? -1 : group;
        Kit.Tip(group < 0 && _followed < 0 ? "Pick a group first: the camera then goes with it." : "The camera goes with the group picked.");
        Kit.SameLineIfFits(130, 12);
        if (Kit.Chip("Bars", _bars))
            _bars = !_bars;
        Kit.Tip("Strength and morale over each group, and letters for trouble, as on the map.");
        ImGui.SameLine();
        if (Kit.Chip("Names", _names))
            _names = !_names;
    }

    void Free(Action view)
    {
        _followed = -1;
        view();
    }

    /// <summary>Draws the field.</summary>
    /// <param name="picked">The group picked, or -1; a click changes it.</param>
    /// <returns>A hit that was clicked: its line in the log, and its place in that.</returns>
    public (int Line, int Hit)? Display(GroundClashPlayer player, GroundBattleView battle, Vector2 size, ref int picked)
    {
        var origin = Origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##ground-field", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool hovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();
        var camera = _scene.Camera;
        if (ImGui.IsItemActivated())
            _dragged = 0;
        if (ImGui.IsItemActive())
        {
            _dragged += io.MouseDelta.Length();
            if (_dragged >= 4 && io.MouseDelta != Vector2.Zero)
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    camera.Orbit(io.MouseDelta);
                else
                    Free(() => camera.Pan(io.MouseDelta));
        }
        if (hovered && io.MouseWheel != 0)
        {
            ImGui.SetItemKeyOwner(ImGuiKey.MouseWheelY);
            camera.Zoom(io.MouseWheel);
        }
        if (_followed >= 0 && _scene.Groups.TryGetValue(_followed, out var followed))
            camera.Look(new Vector2(followed.Foot.X, followed.Foot.Y), camera.Yaw * 180 / MathF.PI, camera.Pitch * 180 / MathF.PI, camera.Distance);

        double seconds = Clock ?? ImGui.GetTime(), into = player.At - Math.Floor(player.At);
        // Between two beats the shots are where they are at that moment, also when it is paused there.
        float shots = (float)(player.Playing || into > 0 ? into : seconds * RestingBeats % 1);
        _scene.Paint(Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y), shots, seconds, battle.YourSide, picked);
        Upload();

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        if (_texture != IntPtr.Zero)
            dl.AddImage(_texture.ToTextureRef(), origin, origin + new Vector2(_textureSize.Item1, _textureSize.Item2));
        foreach (var (at, text) in _scene.Notes)
            if (camera.Project(at, out var p, out _))
                Words(dl, origin + p, text, Kit.Text);
        int over = hovered ? _scene.GroupAt(io.MousePos - origin) : -1;
        foreach (var (index, group) in _scene.Groups)
            Label(dl, player, battle, origin, group, index == picked, index == over);
        var hit = Hits(dl, player, origin, hovered);
        string sizes = $"Heights {GroundRelief.Steeper:0} times as steep, units {GroundScene3D.Larger(camera.Distance):0} times as large. Grid 1 km.";
        dl.AddRectFilled(origin, origin + new Vector2(Kit.Measure(sizes, Kit.SmallPx).X + 20, 52), Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.6f)), 4);
        Kit.TextAt(origin + new Vector2(10, 8), player.Clock, Kit.Text, 20);
        Kit.TextAt(origin + new Vector2(10, 32), sizes, Kit.Muted, Kit.SmallPx);
        Compass(dl, origin + new Vector2(size.X - 34, 34));
        dl.PopClipRect();
        dl.AddRect(origin, origin + size, Kit.U32(Kit.Line));

        bool clicked = hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && _dragged < 4;
        if (hit is { } found)
        {
            PlainText.Tooltip(player.Clash.Log[found.Line].Hits[found.Hit].Text + "\nClick: fire this very shot again, and see it in 3D.");
            return clicked ? found : null;
        }
        if (over >= 0 && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            PlainText.Tooltip(GroundBattleWindow.Tip(player, _scene.Groups[over].Shown));
        if (clicked)
            picked = over;
        return null;
    }

    static void Words(ImDrawListPtr dl, Vector2 at, string text, Vector4 colour)
    {
        var half = Kit.Measure(text, Kit.SmallPx) / 2;
        dl.AddRectFilled(at - half - new Vector2(4, 2), at + half + new Vector2(4, 2), Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.72f)), 3);
        Kit.TextAt(at - half, text, colour, Kit.SmallPx);
    }

    void Label(ImDrawListPtr dl, GroundClashPlayer player, GroundBattleView battle, Vector2 origin, GroundScene3D.Placed group, bool picked, bool over)
    {
        if (!_scene.Camera.Project(group.Top, out var at, out _))
            return;
        at = origin + at;
        var view = player.Clash.Groups[group.Shown.Index];
        var frame = group.Shown.Frame;
        float alpha = group.Shown.Alpha;
        if (_bars || picked || over)
        {
            // Smaller from afar, where the groups are close together on the screen, and then without the letters.
            _scene.Camera.Project(group.Foot, out _, out float depth);
            float wide = picked || over ? 26 : Math.Clamp(group.RadiusM * _scene.Camera.Focal / depth, 12, 26);
            var bar = at + new Vector2(-wide / 2, -8);
            foreach (var (share, colour) in new[] { ((float)frame.Fit / Math.Max(1, view.Members), Kit.Success), ((float)frame.Morale / 100, Kit.Accent) })
            {
                dl.AddRectFilled(bar - new Vector2(1, 1), bar + new Vector2(wide + 1, 3), Kit.U32(new Vector4(0, 0, 0, 0.6f * alpha)));
                dl.AddRectFilled(bar, bar + new Vector2(wide * Math.Clamp(share, 0, 1), 2), Kit.U32(Kit.Alpha(colour, alpha)));
                bar.Y += 4;
            }
            var badge = at + new Vector2(wide / 2 + 3, -13);
            if (wide >= 18)
                foreach (var (letter, _, colour) in GroundSymbols.Badges(frame, player.Clash))
                {
                    dl.AddRectFilled(badge, badge + new Vector2(12, 13), Kit.U32(Kit.Alpha(colour, alpha)), 3);
                    Kit.TextAt(badge + new Vector2(2.5f, 0.5f), letter, Kit.Alpha(Kit.Canvas, alpha), 11);
                    badge.X += 13;
                }
            if (view.Observer && wide >= 18)
                GroundSymbols.DrawObserver(dl, at + new Vector2(0, GroundSymbols.Half.Y - 9), GroundSymbols.Side(view.Side, battle.YourSide), alpha);
            if (player.Passengers(group.Shown.Index) > 0)
                GroundSymbols.DrawPassengers(dl, at + new Vector2(0, GroundSymbols.Half.Y - 9), GroundSymbols.Side(view.Side, battle.YourSide), alpha);
        }
        if (_names || picked || over)
            Words(dl, at - new Vector2(0, view.Observer || player.Passengers(group.Shown.Index) > 0 ? 32 : 22), view.Name, Kit.Alpha(GroundSymbols.Side(view.Side, battle.YourSide), alpha));
    }

    /// <summary>A mark over each group that was hit in this beat, for every hit that can be looked at.</summary>
    /// <returns>The one under the mouse.</returns>
    (int Line, int Hit)? Hits(ImDrawListPtr dl, GroundClashPlayer player, Vector2 origin, bool hovered)
    {
        (int Line, int Hit)? under = null;
        if (player.AtEnd)
            return under;
        var mouse = ImGui.GetIO().MousePos;
        foreach (var (group, hits) in HitsNow(player))
        {
            if (!_scene.Groups.TryGetValue(group, out var placed) || !_scene.Camera.Project(placed.Foot, out var at, out _))
                continue;
            int shown = Math.Min(6, hits.Count);
            for (int i = 0; i < shown; i++)
            {
                var c = origin + at + new Vector2(14 * (i - (shown - 1) / 2f), 15);
                bool over = hovered && Vector2.Distance(mouse, c) < 7;
                if (over)
                    under = hits[i];
                bool harm = player.Clash.Log[hits[i].Line].Hits[hits[i].Hit].DidHarm;
                dl.AddCircleFilled(c, over ? 8 : 6, Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.85f)), 16);
                dl.AddCircle(c, over ? 8 : 6, Kit.U32(harm ? Kit.Warning : Kit.Muted), 16, 1.4f);
                Kit.DrawGlyph(dl, Kit.Glyph.Play, c, 7, Kit.U32(over ? Kit.Text : harm ? Kit.Warning : Kit.Muted));
            }
            if (hits.Count > shown)
                Kit.TextAt(origin + at + new Vector2(7 * shown + 4, 8), $"+{hits.Count - shown} in the log", Kit.Muted, 11);
        }
        return under;
    }

    /// <summary>The hits of the beat under the playhead that can be fired again, by the group that was hit.</summary>
    internal static Dictionary<int, List<(int Line, int Hit)>> HitsNow(GroundClashPlayer player)
    {
        var hits = new Dictionary<int, List<(int, int)>>();
        for (int i = 0; i < player.Clash.Log.Count; i++)
        {
            var line = player.Clash.Log[i];
            if (line.Beat != player.Beat || line.Target < 0 || player.LineText(line) == null)
                continue;
            for (int hit = 0; hit < line.Hits.Count; hit++)
                if (line.Hits[hit].CanReplay)
                {
                    if (!hits.TryGetValue(line.Target, out var list))
                        hits[line.Target] = list = new();
                    list.Add((i, hit));
                }
        }
        return hits;
    }

    /// <summary>Which way north is.</summary>
    void Compass(ImDrawListPtr dl, Vector2 c)
    {
        var camera = _scene.Camera;
        // North on the screen, as flat as the ground is seen.
        var north = new Vector2(camera.Right.Y, camera.Ahead.Y >= 0 ? -MathF.Sqrt(MathF.Max(0, 1 - camera.Right.Y * camera.Right.Y)) : MathF.Sqrt(MathF.Max(0, 1 - camera.Right.Y * camera.Right.Y)));
        var across = new Vector2(-north.Y, north.X);
        dl.AddCircleFilled(c, 22, Kit.U32(new Vector4(0.05f, 0.06f, 0.08f, 0.6f)), 28);
        dl.AddTriangleFilled(c + north * 13, c + across * 4.5f, c - across * 4.5f, Kit.U32(Kit.Danger));
        dl.AddTriangleFilled(c - north * 13, c + across * 4.5f, c - across * 4.5f, Kit.U32(Kit.Muted));
        Kit.TextAt(c + north * 17 - Kit.Measure("N", 11) / 2, "N", Kit.Text, 11);
    }

    void Upload()
    {
        var picture = _scene.Picture;
        if (_textureSize != (picture.Width, picture.Height))
        {
            Free();
            _texture = SDL.CreateTexture(SDL3Window.MainRenderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Streaming, picture.Width, picture.Height);
            if (_texture == IntPtr.Zero)
                return;
            SdlTextureTracker.TrackCreate(_texture, "GroundField3D", picture.Width, picture.Height);
            SDL.SetTextureBlendMode(_texture, SDL.BlendMode.None);
            _textureSize = (picture.Width, picture.Height);
        }
        var pixels = GCHandle.Alloc(picture.Pixels, GCHandleType.Pinned);
        try
        {
            Textures.UpdateTexture(_texture, pixels.AddrOfPinnedObject(), picture.Width * 4);
        }
        finally
        {
            pixels.Free();
        }
    }

    void Free()
    {
        if (_texture != IntPtr.Zero)
            Textures.DeleteTexture(_texture);
        _texture = IntPtr.Zero;
        _textureSize = default;
    }

    public void Dispose() => Free();
}

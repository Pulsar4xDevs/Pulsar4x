using System;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// The kit title bar on an AlwaysAutoResize <see cref="Window"/> (Settings, Send Feedback), drawn with a real ImGui frame loop
/// on a dummy window. Its close button sits at the window's right edge and counted as content, so each frame the window was
/// fitted to it plus the padding and crept wider to the right.
/// </summary>
[TestFixture]
public class TitleBarAutoResizeTests
{
    const float BodyWidth = 300;

    ImGuiIOPtr _io;
    ImGuiSDL3Renderer _imgui = null!;
    bool _open;
    float _bodyWidth;
    Vector2 _pos;
    float _width;

    /// <summary>The wider padding is the style at a 200% UI scale, where the window crept faster.</summary>
    [TestCase(8f)]
    [TestCase(16f)]
    public void AnAutoResizeWindow_KeepsItsContentsWidth(float padding) => Run(() =>
    {
        ImGui.GetStyle().WindowPadding = new Vector2(padding);
        Frames(5);
        for (int i = 0; i < 30; i++)
        {
            Frames(1);
            Assert.That(_width, Is.EqualTo(BodyWidth + padding * 2).Within(1f), "frame " + i);
        }

        // Contents that get narrower, like another settings tab, take the window with them.
        _bodyWidth = 200;
        Frames(3);
        Assert.That(_width, Is.EqualTo(200 + padding * 2).Within(1f), "narrower contents");
    });

    [Test]
    public void TheCloseButtonCloses_AndTheRestOfTheBarDragsTheWindow() => Run(() =>
    {
        Frames(5);
        var start = _pos;
        var grab = start + new Vector2(_width * 0.5f, TitleBar.Height * 0.5f);
        MoveMouse(grab);
        Press(true);
        MoveMouse(grab + new Vector2(40, 30));
        Press(false);
        Assert.That(_pos, Is.EqualTo(start + new Vector2(40, 30)), "dragged by the bar");
        Assert.That(_open, Is.True);

        // The button is 24 px across, 6 px in from the window's right edge.
        MoveMouse(_pos + new Vector2(_width - 18, TitleBar.Height * 0.5f));
        Press(true);
        Assert.That(_open, Is.True, "it closes on release");
        Press(false);
        Assert.That(_open, Is.False);
    });

    void MoveMouse(Vector2 to)
    {
        _io.AddMousePosEvent(to.X, to.Y);
        Frames(2);
    }

    void Press(bool down)
    {
        _io.AddMouseButtonEvent(0, down);
        Frames(2);
    }

    void Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _imgui.NewFrame();
            ImGui.NewFrame();
            if (_open)
            {
                ImGui.SetNextWindowPos(new Vector2(50, 50), ImGuiCond.Appearing);
                using var w = Window.Scope("Auto", ref _open, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings);
                _pos = ImGui.GetWindowPos();
                _width = ImGui.GetWindowWidth();
                if (w.Visible)
                    ImGui.Dummy(new Vector2(_bodyWidth, 100));
            }
            ImGui.Render();
            _imgui.RenderDrawData(ImGui.GetDrawData());
        }
    }

    /// <summary>Runs <paramref name="body"/> with an ImGui context on a dummy window.</summary>
    void Run(Action body)
    {
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("title-bar", 1000, 600, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            _io = ImGui.GetIO();
            _io.DisplaySize = new Vector2(1000, 600);
            _io.DeltaTime = 1f / 60;
            _imgui = new ImGuiSDL3Renderer(renderer);
            _open = true;
            _bodyWidth = BodyWidth;
            body();
        }
        finally
        {
            if (context != IntPtr.Zero)
                ImGui.DestroyContext(context);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
        }
    }
}

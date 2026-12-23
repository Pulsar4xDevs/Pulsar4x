using System;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Buttons drawn on a hovered <see cref="Kit"/> tile (a factory job's "Cancel this job", a design's "Mark obsolete" and "Delete"),
/// clicked with a real ImGui frame loop on a dummy window. Pressing one made it ImGui's active item, the tile then read as not
/// hovered, the button was no longer drawn, and its click never came.
/// </summary>
[TestFixture]
public class KitTileButtonTests
{
    [Test]
    public void AButtonShownOnlyOnAHoveredTile_TakesItsClick()
    {
        var size = new Vector2(214, 148);
        int tileClicks = 0, buttonClicks = 0;
        Run((io, frame) =>
        {
            void Frame() => frame(() =>
            {
                if (Kit.BeginTile("##tile", size, out var min, out bool hovered))
                    tileClicks++;
                if (hovered)
                {
                    ImGui.SetCursorScreenPos(min + new Vector2(size.X - 30, size.Y - 30));
                    if (Kit.IconButton("##corner", Kit.Glyph.Cross, "", Kit.Danger, 22))
                        buttonClicks++;
                }
                Kit.EndTile(min, size);
            });

            Frame();
            // The window's padding is zero, so the tile starts at (0, 0).
            Click(io, Frame, size.X - 19, size.Y - 19);
            Assert.That(buttonClicks, Is.EqualTo(1), "the corner button took its click");
            Assert.That(tileClicks, Is.EqualTo(0), "and the tile did not");

            Click(io, Frame, 40, 40);
            Assert.That(tileClicks, Is.EqualTo(1), "elsewhere the tile takes it");
            Assert.That(buttonClicks, Is.EqualTo(1));
        });
    }

    /// <summary>A good's name in a Stock or Market row opens the inspector; the rest of the row still opens the good's page there.</summary>
    [Test]
    public void ALinkInATableRow_TakesItsClick_AndTheRestOfTheRowStaysTheRows()
    {
        int rowClicks = 0, linkClicks = 0;
        Run((io, frame) =>
        {
            void Frame() => frame(() =>
            {
                if (!ImGui.BeginTable("##table", 2, ImGuiTableFlags.None))
                    return;
                ImGui.TableNextRow(ImGuiTableRowFlags.None, 40);
                ImGui.TableSetColumnIndex(0);
                var start = ImGui.GetCursorScreenPos();
                if (ImGui.Selectable("##row", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap, new Vector2(0, 40)))
                    rowClicks++;
                ImGui.SetCursorScreenPos(start + new Vector2(16, 12));
                if (Kit.Link("Methalox##good", width: 200))
                    linkClicks++;
                ImGui.EndTable();
            });

            Frame();
            Click(io, Frame, 30, 20);
            Assert.That(linkClicks, Is.EqualTo(1), "the name");
            Assert.That(rowClicks, Is.EqualTo(0));

            Click(io, Frame, 250, 20);
            Assert.That(rowClicks, Is.EqualTo(1), "past the name's text is the row");
            Assert.That(linkClicks, Is.EqualTo(1));
        });
    }

    static void Click(ImGuiIOPtr io, Action frame, float x, float y)
    {
        io.AddMousePosEvent(x, y);
        frame();
        frame();
        io.AddMouseButtonEvent(0, true);
        frame();
        frame();
        io.AddMouseButtonEvent(0, false);
        frame();
        frame();
    }

    /// <summary>Runs <paramref name="body"/> with an ImGui context on a dummy window; its second argument draws one frame.</summary>
    static void Run(Action<ImGuiIOPtr, Action<Action>> body)
    {
        SDL.SetHint("SDL_VIDEO_DRIVER", "dummy");
        SDL.SetHint("SDL_RENDER_DRIVER", "software");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, "no dummy video: " + SDL.GetError());
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, context = IntPtr.Zero;
        try
        {
            Assert.That(SDL.CreateWindowAndRenderer("kit", 600, 400, 0, out window, out renderer), Is.True, SDL.GetError());
            context = ImGui.CreateContext();
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.DisplaySize = new Vector2(600, 400);
            io.DeltaTime = 1f / 60;
            var imgui = new ImGuiSDL3Renderer(renderer);
            body(io, draw =>
            {
                imgui.NewFrame();
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(Vector2.Zero);
                ImGui.SetNextWindowSize(io.DisplaySize);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
                ImGui.Begin("kit", ImGuiWindowFlags.NoDecoration);
                ImGui.PopStyleVar();
                draw();
                ImGui.End();
                ImGui.Render();
                imgui.RenderDrawData(ImGui.GetDrawData());
            });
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

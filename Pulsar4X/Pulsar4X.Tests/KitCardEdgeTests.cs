using System;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>
/// Discord #game-feedback "Red bars go out of the UI": a card's coloured edge (<see cref="Kit.EndCard"/>) is cut off with the
/// card when its panel scrolls, and does not run up over what is above the panel.
/// </summary>
[TestFixture, NonParallelizable]
public class KitCardEdgeTests
{
    static readonly Vector4 Edge = new(1f, 0f, 1f, 1f);
    static readonly Vector4 InnerEdge = new(0f, 1f, 1f, 1f);
    IntPtr _previous, _context;

    [SetUp]
    public void SetUp()
    {
        _previous = ImGui.GetCurrentContext();
        _context = ImGui.CreateContext();
        ImGui.SetCurrentContext(_context);
        var io = ImGui.GetIO();
        io.DisplaySize = new Vector2(800, 600);
        io.DeltaTime = 1f / 60f;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
    }

    [TearDown]
    public void TearDown()
    {
        ImGui.DestroyContext(_context);
        ImGui.SetCurrentContext(_previous);
    }

    [TestCase(0f)]
    [TestCase(60f)]
    [TestCase(150f)]
    [TestCase(400f)]
    public void AScrolledCardsEdgeStaysInsideItsPanel(float scroll)
    {
        Vector2 min = default, max = default;
        // A card grows to its height while it shows, so scroll once it has.
        for (int frame = 0; frame < 8; frame++)
            Draw(frame < 4 ? 0 : scroll, out min, out max);

        foreach (var colour in new[] { Edge, InnerEdge })
        {
            if (Seen(colour) is { } seen)
            {
                Assert.That(seen.Top, Is.GreaterThanOrEqualTo(min.Y - 0.5f), "above the panel");
                Assert.That(seen.Bottom, Is.LessThanOrEqualTo(max.Y + 0.5f), "below the panel");
            }
        }
    }

    [Test]
    public void AnUnscrolledCardShowsItsEdgeAtItsLeftBorder()
    {
        Vector2 min = default, max = default;
        for (int frame = 0; frame < 4; frame++)
            Draw(0, out min, out max);

        var seen = Seen(Edge);
        Assert.That(seen, Is.Not.Null);
        Assert.That(seen!.Value.Left, Is.EqualTo(min.X).Within(1f));
        Assert.That(seen.Value.Right - seen.Value.Left, Is.InRange(1.5f, 4f));
    }

    /// <summary>A header, and under it a scrolling panel with a tall edged card that holds another.</summary>
    static void Draw(float scroll, out Vector2 min, out Vector2 max)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(new Vector2(50, 40));
        ImGui.SetNextWindowSize(new Vector2(400, 400));
        ImGui.Begin("card-edge-test", ImGuiWindowFlags.NoSavedSettings);
        ImGui.Dummy(new Vector2(10, 120));
        ImGui.BeginChild("panel", new Vector2(0, 200));
        min = ImGui.GetWindowPos();
        max = min + ImGui.GetWindowSize();
        ImGui.SetScrollY(scroll);
        if (Kit.BeginCard("outer", Edge))
        {
            ImGui.Dummy(new Vector2(10, 40));
            if (Kit.BeginCard("inner", InnerEdge))
                ImGui.Dummy(new Vector2(10, 100));
            Kit.EndCard();
            ImGui.Dummy(new Vector2(10, 40));
        }
        Kit.EndCard();
        ImGui.Dummy(new Vector2(10, 600));
        ImGui.EndChild();
        ImGui.End();
        ImGui.Render();
    }

    /// <summary>Where a colour reaches the screen in the drawn frame: its triangles' bounds cut to their clip rectangles.</summary>
    static (float Left, float Top, float Right, float Bottom)? Seen(Vector4 colour)
    {
        uint wanted = Kit.U32(colour) & 0x00FFFFFF;
        (float Left, float Top, float Right, float Bottom)? all = null;
        var data = ImGui.GetDrawData();
        for (int n = 0; n < data.CmdListsCount; n++)
        {
            var list = data.CmdLists[n];
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
                for (uint i = 0; i < cmd.ElemCount; i++)
                {
                    var v = list.VtxBuffer[(int)(cmd.VtxOffset + list.IdxBuffer[(int)(cmd.IdxOffset + i)])];
                    if ((v.col & 0x00FFFFFF) != wanted || v.col >> 24 < 200)
                        continue;
                    l = MathF.Min(l, v.pos.X); t = MathF.Min(t, v.pos.Y); r = MathF.Max(r, v.pos.X); b = MathF.Max(b, v.pos.Y);
                }
                l = MathF.Max(l, cmd.ClipRect.X); t = MathF.Max(t, cmd.ClipRect.Y);
                r = MathF.Min(r, cmd.ClipRect.Z); b = MathF.Min(b, cmd.ClipRect.W);
                if (r <= l || b <= t)
                    continue;
                all = all is { } a ? (MathF.Min(a.Left, l), MathF.Min(a.Top, t), MathF.Max(a.Right, r), MathF.Max(a.Bottom, b)) : (l, t, r, b);
            }
        }
        return all;
    }
}

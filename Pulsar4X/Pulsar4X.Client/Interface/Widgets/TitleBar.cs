using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The title bar <see cref="Window"/> draws in place of ImGui's: the kit surface with a hairline under it, the title in the
/// kit font (bright while the window has focus), and icon buttons on the right: close, and for a window in the function panel a
/// width toggle beside it. It is drawn in the window's menu bar strip, so the content scrolls under it.
/// </summary>
internal static class TitleBar
{
    internal const float Height = 34f;
    const float ButtonSize = 24f;
    const float ButtonGap = 4f;
    const float TitlePx = 15f;

    /// <summary>Draws the bar for the window just begun. <paramref name="title"/> is the caller's title, <paramref name="imguiTitle"/>
    /// the one ImGui knows it by (with the debug source prefix).</summary>
    internal static void Draw(string title, string imguiTitle, ref bool isActive, bool closable)
    {
        if (!ImGui.BeginMenuBar())
            return;

        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetWindowPos();
        float width = ImGui.GetWindowWidth();
        var min = pos;
        var max = pos + new Vector2(width, Height);
        float rounding = ImGui.GetStyle().WindowRounding;
        bool focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);

        // The buttons hang off the window's right edge, so they must not count as content: ImGui fits an AlwaysAutoResize
        // window to its menu bar's items plus the padding, and the window would grow every frame. Items in columns do not
        // widen the window's content, so the bar is drawn inside a pair of them; nothing is laid out by the columns.
        ImGui.Columns(2, "##title-bar", false);

        // The whole strip, past the clip of the column and the menu bar, which stop short of the window's edges.
        ImGui.PushClipRect(min, max, false);
        dl.AddRectFilled(min, max, Kit.U32(Kit.Surface), rounding, ImDrawFlags.RoundCornersTop);
        dl.AddLine(new Vector2(min.X, max.Y - 0.5f), new Vector2(max.X, max.Y - 0.5f), Kit.U32(Kit.Line), 1f);
        if (focused)
            dl.AddLine(new Vector2(min.X + rounding, min.Y + 1), new Vector2(max.X - rounding, min.Y + 1), Kit.U32(Kit.Alpha(Kit.Accent, 0.55f)), 2f);

        // Buttons from the right edge in: close, then the width toggle.
        float right = max.X - 6f;
        float buttonY = min.Y + (Height - ButtonSize) * 0.5f;
        if (closable)
        {
            right -= ButtonSize;
            if (Button("##title-close", Kit.Glyph.Cross, new Vector2(right, buttonY), danger: true, lit: false))
                isActive = false;
            Kit.Tip("Close");
            right -= ButtonGap;
        }
        if (DockLayout.IsPanel(title))
        {
            bool wide = DockLayout.Wide;
            right -= ButtonSize;
            if (Button("##title-wide", wide ? Kit.Glyph.Contract : Kit.Glyph.Expand, new Vector2(right, buttonY), danger: false, lit: wide))
                DockLayout.Wide = !wide;
            Kit.Tip(wide ? "Back to the panel beside the map (Esc)" : "Stretch over the map, for long tables");
            right -= ButtonGap;
        }

        // The title, clipped short of the buttons.
        string shown = Shown(title);
        var textSize = MeasureTitle(shown);
        var textPos = new Vector2(min.X + 12f, min.Y + (Height - textSize.Y) * 0.5f);
        var textClipMax = new Vector2(right - 6f, max.Y);
        ImGui.PushClipRect(min, textClipMax, true);
        dl.AddText(Styles.MediumFont, TitlePx, textPos, Kit.U32(focused ? Kit.Text : Kit.Muted), shown);
        ImGui.PopClipRect();
#if DEBUG
        // Which source file draws the window: the debug prefix ImGui's own bar used to show.
        if (imguiTitle != title && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
            && ImGui.IsMouseHoveringRect(textPos, new Vector2(MathF.Min(textPos.X + textSize.X, textClipMax.X), textPos.Y + textSize.Y)))
            DisplayHelpers.SetTooltipUnformatted(imguiTitle);
#endif

        ImGui.PopClipRect();
        ImGui.Columns(1);
        ImGui.EndMenuBar();
    }

    /// <summary>The title as shown: without an ImGui id ("Name###id" or "Name##id" shows "Name").</summary>
    internal static string Shown(string title)
    {
        int hashes = title.IndexOf("##", StringComparison.Ordinal);
        return hashes >= 0 ? title[..hashes] : title;
    }

    static Vector2 MeasureTitle(string text) => Kit.Measure(text, TitlePx);

    /// <summary>A square icon button in the bar. Hovered it fills (red for close); lit, it is tinted with the accent.</summary>
    static bool Button(string id, Kit.Glyph glyph, Vector2 at, bool danger, bool lit)
    {
        ImGui.SetCursorScreenPos(at);
        var size = new Vector2(ButtonSize);
        bool clicked = ImGui.InvisibleButton(id, size);
        bool hover = ImGui.IsItemHovered();
        bool held = ImGui.IsItemActive();

        var dl = ImGui.GetWindowDrawList();
        if (hover && danger)
            dl.AddRectFilled(at, at + size, Kit.U32(Kit.Alpha(Kit.Danger, held ? 0.4f : 0.26f)), 6f);
        else if (lit)
            dl.AddRectFilled(at, at + size, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.26f : 0.16f)), 6f);
        else if (hover)
            dl.AddRectFilled(at, at + size, Kit.U32(held ? Kit.Line : Kit.SurfaceHover), 6f);

        var ink = danger && hover ? Kit.Danger : lit ? Kit.Accent : hover ? Kit.Text : Kit.Muted;
        Kit.DrawGlyph(dl, glyph, at + size * 0.5f, danger ? 12f : 15f, Kit.U32(ink));
        return clicked;
    }
}

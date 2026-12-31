using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Drawn controls for a window laid out as cards rather than as rows of ImGui widgets (docs/design/ui-production-window.md,
/// "The kit"): a palette, type sizes in the proportional font, cards, pills, rings, bars, switches, segmented controls,
/// steppers, chips and vector glyphs. Everything is drawn with the window's draw list and laid out with Dummy, so it
/// mixes with ordinary ImGui items.
/// </summary>
public static class Kit
{
    // ---- Palette ------------------------------------------------------------------------------------------------

    public static readonly Vector4 Canvas = new(0.062f, 0.068f, 0.082f, 1f);
    public static readonly Vector4 Surface = new(0.105f, 0.116f, 0.140f, 1f);
    public static readonly Vector4 SurfaceHover = new(0.135f, 0.150f, 0.182f, 1f);
    public static readonly Vector4 Sunken = new(0.078f, 0.086f, 0.104f, 1f);
    public static readonly Vector4 Line = new(0.200f, 0.222f, 0.262f, 1f);
    public static readonly Vector4 Text = new(0.925f, 0.935f, 0.955f, 1f);
    public static readonly Vector4 Muted = new(0.600f, 0.636f, 0.698f, 1f);
    public static readonly Vector4 Faint = new(0.420f, 0.452f, 0.505f, 1f);
    public static readonly Vector4 Accent = new(0.384f, 0.612f, 1.000f, 1f);
    public static readonly Vector4 Success = new(0.298f, 0.820f, 0.553f, 1f);
    public static readonly Vector4 Warning = new(0.980f, 0.733f, 0.290f, 1f);
    public static readonly Vector4 Danger = new(0.973f, 0.420f, 0.420f, 1f);
    public static readonly Vector4 Violet = new(0.690f, 0.565f, 1.000f, 1f);
    public static readonly Vector4 Teal = new(0.282f, 0.788f, 0.808f, 1f);

    public static uint U32(Vector4 colour) => ImGui.ColorConvertFloat4ToU32(colour);
    public static Vector4 Alpha(Vector4 colour, float alpha) => new(colour.X, colour.Y, colour.Z, colour.W * alpha);

    // ---- Type -------------------------------------------------------------------------------------------------------

    /// <summary>Corner radius of every window and of the function bar; set on the ImGui style after the theme loads.</summary>
    public const float WindowRounding = 10f;

    public const float BodyPx = 14f;
    public const float SmallPx = 12f;
    public const float TitlePx = 17f;
    public const float HeroPx = 24f;
    public const float DisplayPx = 34f;

    /// <summary>The window's body font (Roboto Medium at <see cref="BodyPx"/>). Pair with <see cref="PopFont"/>.</summary>
    public static void PushBody() => ImGui.PushFont(Styles.MediumFont, BodyPx);
    public static void PopFont() => ImGui.PopFont();

    /// <summary>
    /// Styles for a display not yet rebuilt on the kit, drawn inside a kit panel: sunken fields, quiet buttons, accent
    /// selection, kit tabs and tables. Pop with <see cref="PopInherited"/>.
    /// </summary>
    public static void PushInherited()
    {
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Sunken);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, SurfaceHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Line);
        ImGui.PushStyleColor(ImGuiCol.Button, SurfaceHover);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Line);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Alpha(Accent, 0.35f));
        ImGui.PushStyleColor(ImGuiCol.Header, Alpha(Accent, 0.16f));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, SurfaceHover);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Alpha(Accent, 0.26f));
        ImGui.PushStyleColor(ImGuiCol.Separator, Line);
        ImGui.PushStyleColor(ImGuiCol.Tab, Surface);
        ImGui.PushStyleColor(ImGuiCol.TabHovered, SurfaceHover);
        ImGui.PushStyleColor(ImGuiCol.TabSelected, Alpha(Accent, 0.20f));
        ImGui.PushStyleColor(ImGuiCol.TabSelectedOverline, Accent);
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, Sunken);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, Alpha(Sunken, 0.5f));
        ImGui.PushStyleColor(ImGuiCol.TableBorderLight, Line);
        ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, Line);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Accent);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6));
    }

    public static void PopInherited()
    {
        ImGui.PopStyleVar(5);
        ImGui.PopStyleColor(20);
    }

    public static Vector2 Measure(string text, float px)
    {
        ImGui.PushFont(Styles.MediumFont, px);
        var size = ImGui.CalcTextSize(text);
        ImGui.PopFont();
        return size;
    }

    /// <summary>One line of text in the kit font, at <paramref name="px"/> (the body size when 0).</summary>
    public static void Label(string text, Vector4? colour = null, float px = 0)
    {
        ImGui.PushFont(Styles.MediumFont, px > 0 ? px : BodyPx);
        ImGui.PushStyleColor(ImGuiCol.Text, colour ?? Text);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        ImGui.PopFont();
    }

    public static void Small(string text, Vector4? colour = null) => Label(text, colour ?? Muted, SmallPx);

    public static void Title(string text, float px = TitlePx, Vector4? colour = null) => Label(text, colour, px);

    /// <summary>Wrapped text that is not a format string ("50%" stays "50%"), in <paramref name="width"/> or, at 0, up to the window's edge.</summary>
    public static void Wrapped(string text, Vector4? colour = null, float px = 0, float width = 0)
    {
        ImGui.PushFont(Styles.MediumFont, px > 0 ? px : BodyPx);
        ImGui.PushStyleColor(ImGuiCol.Text, colour ?? Text);
        ImGui.PushTextWrapPos(width > 0 ? ImGui.GetCursorPosX() + width : 0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
        ImGui.PopFont();
    }

    /// <summary>
    /// Wrapped text of at most <paramref name="lines"/> lines: longer text is cut at a word with "...", and whole on hover.
    /// </summary>
    public static void WrappedFit(string text, float width, int lines, Vector4? colour = null, float px = BodyPx)
    {
        ImGui.PushFont(Styles.MediumFont, px);
        float most = ImGui.GetTextLineHeight() * (lines + 0.5f);
        bool Fits(string t) => ImGui.CalcTextSize(t, false, width).Y <= most;
        string shown = text;
        if (!Fits(text))
        {
            int fits = 0, over = text.Length;
            while (over - fits > 1)
            {
                int middle = (fits + over) / 2;
                if (Fits(text[..middle] + "..."))
                    fits = middle;
                else
                    over = middle;
            }
            int word = text.LastIndexOf(' ', fits);
            shown = text[..(word > 0 ? word : fits)].TrimEnd(' ', ',', '.', ';', ':') + "...";
        }
        ImGui.PopFont();
        Wrapped(shown, colour, px, width);
        if (shown != text && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort) && ImGui.BeginTooltip())
        {
            Wrapped(text, Text, SmallPx + 1, BarTipWidth * 1.4f);
            ImGui.EndTooltip();
        }
    }

    /// <summary>A small upper-case section label, the way dashboards head a group ("LINES", "NEEDS").</summary>
    public static void Eyebrow(string text)
    {
        ImGui.Dummy(new Vector2(0, 4));
        Label(text.ToUpperInvariant(), Faint, SmallPx);
    }

    /// <summary>Text drawn at a point, not laid out.</summary>
    public static void TextAt(Vector2 pos, string text, Vector4 colour, float px = BodyPx)
        => ImGui.GetWindowDrawList().AddText(Styles.MediumFont, px, pos, U32(colour), text);

    /// <summary>Text cut to <paramref name="width"/> with "..." when it does not fit, drawn at a point.</summary>
    public static void TextFit(Vector2 pos, string text, float width, Vector4 colour, float px = BodyPx)
        => TextAt(pos, Fit(text, width, px), colour, px);

    /// <summary>The text, cut with "..." when it is wider than <paramref name="width"/>.</summary>
    public static string Fit(string text, float width, float px = BodyPx)
    {
        if (Measure(text, px).X <= width)
            return text;
        while (text.Length > 1 && Measure(text + "...", px).X > width)
            text = text[..^1];
        return text.TrimEnd() + "...";
    }

    /// <summary>A small line of at most <paramref name="width"/>: longer text is cut with "...", and whole on hover.</summary>
    public static void SmallFit(string text, float width, Vector4? colour = null)
    {
        var size = Measure(text, SmallPx);
        TextFit(ImGui.GetCursorScreenPos(), text, width, colour ?? Muted, SmallPx);
        ImGui.Dummy(new Vector2(MathF.Min(size.X, width), size.Y));
        if (size.X > width)
            Tip(text);
    }

    public static void Tip(string text)
    {
        if (text.Length > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            DisplayHelpers.SetTooltipUnformatted(text);
    }

    /// <summary>How wide the content of a <see cref="BeginBarTip"/> tooltip is.</summary>
    const float BarTipWidth = 300f;

    /// <summary>
    /// A drawn tooltip for the item before it: a small heading over the figure, then <see cref="BarTipRow"/>s and
    /// <see cref="EndBarTip"/>. False, with nothing to end, when the pointer is not on the item. A <paramref name="figure"/> that is
    /// a name wraps; <paramref name="about"/> is a line or two under it.
    /// </summary>
    public static bool BeginBarTip(string heading, string figure, Vector4? figureColour = null, float figurePx = HeroPx, string about = "")
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            return false;
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Line);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6));
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + BarTipWidth);
        Small(heading);
        Title(figure, figurePx, figureColour);
        if (about.Length > 0)
            Small(about);
        ImGui.PopTextWrapPos();
        return true;
    }

    /// <summary>A name and its value over a thin bar. With a <paramref name="mark"/> all of it is in that colour: the row to look at.</summary>
    public static void BarTipRow(string name, string value, float fraction, Vector4? mark = null, bool faint = false)
    {
        var p = ImGui.GetCursorScreenPos();
        float valueW = Measure(value, SmallPx + 1).X;
        TextFit(p, name, BarTipWidth - valueW - 10, mark ?? (faint ? Faint : Muted), SmallPx + 1);
        TextAt(p + new Vector2(BarTipWidth - valueW, 0), value, mark ?? (faint ? Faint : Text), SmallPx + 1);
        ImGui.Dummy(new Vector2(BarTipWidth, SmallPx + 2));
        Bar(fraction, mark ?? (faint ? Faint : Teal), BarTipWidth, 5f);
    }

    /// <summary>A name and its value in a <see cref="BeginBarTip"/> tooltip, with no bar.</summary>
    public static void TipRow(string name, string value, Vector4 nameColour, Vector4 valueColour)
    {
        var p = ImGui.GetCursorScreenPos();
        float valueW = Measure(value, SmallPx + 1).X;
        TextFit(p, name, BarTipWidth - valueW - 10, nameColour, SmallPx + 1);
        TextAt(p + new Vector2(BarTipWidth - valueW, 0), value, valueColour, SmallPx + 1);
        ImGui.Dummy(new Vector2(BarTipWidth, SmallPx + 2));
    }

    /// <summary>Closes the tooltip with a line on what to make of it and a fainter one under it.</summary>
    public static void EndBarTip(string advice, string note)
    {
        ImGui.Dummy(new Vector2(BarTipWidth, 0));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + BarTipWidth);
        if (advice.Length > 0)
            Label(advice, Text, SmallPx + 1);
        if (note.Length > 0)
            Small(note, Faint);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
    }

    // ---- Glyphs -----------------------------------------------------------------------------------------------------

    public enum Glyph { Plus, Minus, Check, Cross, Warning, Clock, Play, Pause, ChevronRight, ChevronLeft, Up, Down, Top, Gear, Bolt, Box, Person, Wrench, Recycle, Rocket, Layers, Grid, Timeline, Pick, Scan, Globe, Menu, Step, Search, Chat, Flask, Ruler, Sun, Galaxy, Flag, List, Coins, Bell, Shield, Chart, Factory, Expand, Contract, Army, Launch }

    /// <summary>A vector glyph centred on <paramref name="c"/>, <paramref name="s"/> pixels across.</summary>
    public static void DrawGlyph(ImDrawListPtr dl, Glyph glyph, Vector2 c, float s, uint col)
    {
        float h = s * 0.5f;
        float t = MathF.Max(1.5f, s * 0.12f);
        switch (glyph)
        {
            case Glyph.Plus:
                dl.AddLine(c - new Vector2(h * 0.8f, 0), c + new Vector2(h * 0.8f, 0), col, t);
                dl.AddLine(c - new Vector2(0, h * 0.8f), c + new Vector2(0, h * 0.8f), col, t);
                break;
            case Glyph.Minus:
                dl.AddLine(c - new Vector2(h * 0.8f, 0), c + new Vector2(h * 0.8f, 0), col, t);
                break;
            case Glyph.Check:
                dl.PathLineTo(c + new Vector2(-h * 0.75f, 0));
                dl.PathLineTo(c + new Vector2(-h * 0.2f, h * 0.55f));
                dl.PathLineTo(c + new Vector2(h * 0.8f, -h * 0.6f));
                dl.PathStroke(col, ImDrawFlags.None, t);
                break;
            case Glyph.Cross:
                dl.AddLine(c + new Vector2(-h * 0.65f, -h * 0.65f), c + new Vector2(h * 0.65f, h * 0.65f), col, t);
                dl.AddLine(c + new Vector2(h * 0.65f, -h * 0.65f), c + new Vector2(-h * 0.65f, h * 0.65f), col, t);
                break;
            case Glyph.Warning:
                dl.AddTriangle(c + new Vector2(0, -h * 0.9f), c + new Vector2(h * 0.95f, h * 0.8f), c + new Vector2(-h * 0.95f, h * 0.8f), col, t);
                dl.AddLine(c + new Vector2(0, -h * 0.3f), c + new Vector2(0, h * 0.25f), col, t);
                dl.AddCircleFilled(c + new Vector2(0, h * 0.52f), t * 0.6f, col);
                break;
            case Glyph.Clock:
                dl.AddCircle(c, h * 0.85f, col, 20, t);
                dl.AddLine(c, c + new Vector2(0, -h * 0.5f), col, t);
                dl.AddLine(c, c + new Vector2(h * 0.4f, 0), col, t);
                break;
            case Glyph.Play:
                dl.AddTriangleFilled(c + new Vector2(-h * 0.5f, -h * 0.7f), c + new Vector2(h * 0.7f, 0), c + new Vector2(-h * 0.5f, h * 0.7f), col);
                break;
            case Glyph.Pause:
                dl.AddRectFilled(c + new Vector2(-h * 0.6f, -h * 0.7f), c + new Vector2(-h * 0.15f, h * 0.7f), col, 1f);
                dl.AddRectFilled(c + new Vector2(h * 0.15f, -h * 0.7f), c + new Vector2(h * 0.6f, h * 0.7f), col, 1f);
                break;
            case Glyph.ChevronRight:
            case Glyph.ChevronLeft:
            {
                float d = glyph == Glyph.ChevronRight ? 1 : -1;
                dl.PathLineTo(c + new Vector2(-h * 0.3f * d, -h * 0.6f));
                dl.PathLineTo(c + new Vector2(h * 0.3f * d, 0));
                dl.PathLineTo(c + new Vector2(-h * 0.3f * d, h * 0.6f));
                dl.PathStroke(col, ImDrawFlags.None, t);
                break;
            }
            case Glyph.Up:
            case Glyph.Down:
            {
                float d = glyph == Glyph.Up ? -1 : 1;
                dl.PathLineTo(c + new Vector2(-h * 0.6f, -h * 0.25f * d));
                dl.PathLineTo(c + new Vector2(0, h * 0.35f * d));
                dl.PathLineTo(c + new Vector2(h * 0.6f, -h * 0.25f * d));
                dl.PathStroke(col, ImDrawFlags.None, t);
                break;
            }
            case Glyph.Top:
                dl.AddLine(c + new Vector2(-h * 0.7f, -h * 0.7f), c + new Vector2(h * 0.7f, -h * 0.7f), col, t);
                dl.PathLineTo(c + new Vector2(-h * 0.55f, h * 0.15f));
                dl.PathLineTo(c + new Vector2(0, -h * 0.35f));
                dl.PathLineTo(c + new Vector2(h * 0.55f, h * 0.15f));
                dl.PathStroke(col, ImDrawFlags.None, t);
                dl.AddLine(c + new Vector2(0, -h * 0.3f), c + new Vector2(0, h * 0.8f), col, t);
                break;
            case Glyph.Gear:
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathF.PI / 4;
                    var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    dl.AddLine(c + dir * h * 0.55f, c + dir * h * 0.92f, col, t * 1.4f);
                }
                dl.AddCircle(c, h * 0.55f, col, 16, t);
                dl.AddCircleFilled(c, h * 0.2f, col);
                break;
            case Glyph.Bolt:
                dl.AddTriangleFilled(c + new Vector2(h * 0.15f, -h), c + new Vector2(-h * 0.55f, h * 0.15f), c + new Vector2(h * 0.05f, h * 0.1f), col);
                dl.AddTriangleFilled(c + new Vector2(-h * 0.15f, h), c + new Vector2(h * 0.55f, -h * 0.15f), c + new Vector2(-h * 0.05f, -h * 0.1f), col);
                break;
            case Glyph.Box:
                dl.AddRect(c + new Vector2(-h * 0.75f, -h * 0.55f), c + new Vector2(h * 0.75f, h * 0.75f), col, 2f, ImDrawFlags.None, t);
                dl.AddLine(c + new Vector2(-h * 0.75f, -h * 0.1f), c + new Vector2(h * 0.75f, -h * 0.1f), col, t);
                dl.AddLine(c + new Vector2(-h * 0.2f, -h * 0.1f), c + new Vector2(h * 0.2f, -h * 0.1f), col, t * 2);
                break;
            case Glyph.Person:
                dl.AddCircleFilled(c + new Vector2(0, -h * 0.35f), h * 0.33f, col);
                dl.PathArcTo(c + new Vector2(0, h * 0.75f), h * 0.65f, MathF.PI, MathF.PI * 2, 16);
                dl.PathFillConvex(col);
                break;
            case Glyph.Wrench:
                dl.AddLine(c + new Vector2(-h * 0.7f, h * 0.7f), c + new Vector2(h * 0.25f, -h * 0.25f), col, t * 1.6f);
                dl.AddCircle(c + new Vector2(h * 0.42f, -h * 0.42f), h * 0.36f, col, 12, t * 1.3f);
                break;
            case Glyph.Recycle:
                for (int i = 0; i < 3; i++)
                {
                    float a0 = i * MathF.PI * 2 / 3 - MathF.PI / 2 + 0.25f;
                    float a1 = a0 + MathF.PI * 2 / 3 - 0.55f;
                    dl.PathArcTo(c, h * 0.72f, a0, a1, 8);
                    dl.PathStroke(col, ImDrawFlags.None, t);
                    var tip = c + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * h * 0.72f;
                    var tangent = new Vector2(-MathF.Sin(a1), MathF.Cos(a1));
                    var normal = new Vector2(MathF.Cos(a1), MathF.Sin(a1));
                    dl.AddTriangleFilled(tip + tangent * h * 0.32f, tip + normal * h * 0.22f, tip - normal * h * 0.22f, col);
                }
                break;
            case Glyph.Rocket:
                dl.AddTriangleFilled(c + new Vector2(0, -h), c + new Vector2(h * 0.4f, -h * 0.3f), c + new Vector2(-h * 0.4f, -h * 0.3f), col);
                dl.AddRectFilled(c + new Vector2(-h * 0.4f, -h * 0.3f), c + new Vector2(h * 0.4f, h * 0.5f), col);
                dl.AddTriangleFilled(c + new Vector2(-h * 0.4f, h * 0.05f), c + new Vector2(-h * 0.4f, h * 0.7f), c + new Vector2(-h * 0.8f, h * 0.7f), col);
                dl.AddTriangleFilled(c + new Vector2(h * 0.4f, h * 0.05f), c + new Vector2(h * 0.8f, h * 0.7f), c + new Vector2(h * 0.4f, h * 0.7f), col);
                break;
            case Glyph.Layers:
                for (int i = 0; i < 3; i++)
                {
                    float y = (i - 1) * h * 0.45f;
                    dl.PathLineTo(c + new Vector2(-h * 0.8f, y));
                    dl.PathLineTo(c + new Vector2(0, y - h * 0.35f));
                    dl.PathLineTo(c + new Vector2(h * 0.8f, y));
                    dl.PathLineTo(c + new Vector2(0, y + h * 0.35f));
                    dl.PathStroke(col, ImDrawFlags.Closed, t * 0.9f);
                }
                break;
            case Glyph.Grid:
                for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                {
                    var o = c + new Vector2(i == 0 ? -h * 0.8f : h * 0.1f, j == 0 ? -h * 0.8f : h * 0.1f);
                    dl.AddRectFilled(o, o + new Vector2(h * 0.7f, h * 0.7f), col, 1.5f);
                }
                break;
            case Glyph.Pick:
                // A pickaxe: a curved head across the top of a diagonal handle.
            {
                var top = c + new Vector2(h * 0.3f, -h * 0.3f);
                var along = Vector2.Normalize(new Vector2(1, -1));
                var across = new Vector2(-along.Y, along.X);
                dl.AddLine(c + new Vector2(-h * 0.75f, h * 0.75f), top, col, t * 1.3f);
                dl.AddBezierQuadratic(top - across * h * 0.85f, top + along * h * 0.45f, top + across * h * 0.85f, col, t * 1.5f, 12);
                break;
            }
            case Glyph.Scan:
                // A survey sweep: two arcs and a beam from the corner.
                dl.AddCircleFilled(c + new Vector2(-h * 0.6f, h * 0.6f), t * 1.1f, col);
                for (int i = 1; i <= 2; i++)
                {
                    dl.PathArcTo(c + new Vector2(-h * 0.6f, h * 0.6f), h * 0.7f * i, -MathF.PI * 0.5f, 0, 12);
                    dl.PathStroke(col, ImDrawFlags.None, t);
                }
                dl.AddLine(c + new Vector2(-h * 0.6f, h * 0.6f), c + new Vector2(h * 0.45f, -h * 0.45f), col, t);
                break;
            case Glyph.Globe:
                dl.AddCircle(c, h * 0.85f, col, 24, t);
                dl.AddEllipse(c, new Vector2(h * 0.38f, h * 0.85f), col, 0f, 20, t);
                dl.AddLine(c - new Vector2(h * 0.85f, 0), c + new Vector2(h * 0.85f, 0), col, t);
                break;
            case Glyph.Menu:
                for (int i = -1; i <= 1; i++)
                    dl.AddLine(c + new Vector2(-h * 0.75f, i * h * 0.5f), c + new Vector2(h * 0.75f, i * h * 0.5f), col, t);
                break;
            case Glyph.Step:
                dl.AddTriangleFilled(c + new Vector2(-h * 0.7f, -h * 0.65f), c + new Vector2(h * 0.3f, 0), c + new Vector2(-h * 0.7f, h * 0.65f), col);
                dl.AddRectFilled(c + new Vector2(h * 0.4f, -h * 0.65f), c + new Vector2(h * 0.72f, h * 0.65f), col, 1f);
                break;
            case Glyph.Search:
                dl.AddCircle(c + new Vector2(-h * 0.15f, -h * 0.15f), h * 0.5f, col, 16, t);
                dl.AddLine(c + new Vector2(h * 0.22f, h * 0.22f), c + new Vector2(h * 0.75f, h * 0.75f), col, t * 1.3f);
                break;
            case Glyph.Chat:
                dl.AddRect(c + new Vector2(-h * 0.8f, -h * 0.7f), c + new Vector2(h * 0.8f, h * 0.35f), col, h * 0.25f, ImDrawFlags.None, t);
                dl.AddTriangleFilled(c + new Vector2(-h * 0.45f, h * 0.3f), c + new Vector2(-h * 0.05f, h * 0.3f), c + new Vector2(-h * 0.5f, h * 0.8f), col);
                break;
            case Glyph.Flask:
                dl.PathLineTo(c + new Vector2(-h * 0.22f, -h * 0.8f));
                dl.PathLineTo(c + new Vector2(-h * 0.22f, -h * 0.2f));
                dl.PathLineTo(c + new Vector2(-h * 0.75f, h * 0.75f));
                dl.PathLineTo(c + new Vector2(h * 0.75f, h * 0.75f));
                dl.PathLineTo(c + new Vector2(h * 0.22f, -h * 0.2f));
                dl.PathLineTo(c + new Vector2(h * 0.22f, -h * 0.8f));
                dl.PathStroke(col, ImDrawFlags.None, t);
                dl.AddLine(c + new Vector2(-h * 0.38f, -h * 0.8f), c + new Vector2(h * 0.38f, -h * 0.8f), col, t);
                dl.AddTriangleFilled(c + new Vector2(-h * 0.45f, h * 0.25f), c + new Vector2(h * 0.45f, h * 0.25f), c + new Vector2(h * 0.62f, h * 0.62f), col);
                dl.AddTriangleFilled(c + new Vector2(-h * 0.45f, h * 0.25f), c + new Vector2(h * 0.62f, h * 0.62f), c + new Vector2(-h * 0.62f, h * 0.62f), col);
                break;
            case Glyph.Ruler:
            {
                var a = Vector2.Normalize(new Vector2(1, -1));
                var n = new Vector2(-a.Y, a.X);
                var p0 = c - a * h * 0.95f - n * h * 0.32f;
                var p1 = c + a * h * 0.95f - n * h * 0.32f;
                var p2 = c + a * h * 0.95f + n * h * 0.32f;
                var p3 = c - a * h * 0.95f + n * h * 0.32f;
                dl.AddQuad(p0, p1, p2, p3, col, t);
                for (int i = 1; i < 5; i++)
                {
                    var b = p0 + (p1 - p0) * (i / 5f);
                    dl.AddLine(b, b + n * h * (i % 2 == 0 ? 0.35f : 0.22f), col, t * 0.8f);
                }
                break;
            }
            case Glyph.Sun:
                dl.AddCircleFilled(c, h * 0.38f, col, 16);
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathF.PI / 4;
                    var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    dl.AddLine(c + dir * h * 0.6f, c + dir * h * 0.92f, col, t);
                }
                break;
            case Glyph.Galaxy:
                for (int arm = 0; arm < 2; arm++)
                {
                    float a0 = arm * MathF.PI;
                    for (int i = 0; i <= 14; i++)
                    {
                        float f = i / 14f;
                        float a = a0 + f * MathF.PI * 1.25f;
                        dl.PathLineTo(c + new Vector2(MathF.Cos(a), MathF.Sin(a) * 0.8f) * h * (0.18f + f * 0.75f));
                    }
                    dl.PathStroke(col, ImDrawFlags.None, t);
                }
                dl.AddCircleFilled(c, t * 1.3f, col);
                break;
            case Glyph.Flag:
                dl.AddLine(c + new Vector2(-h * 0.6f, -h * 0.85f), c + new Vector2(-h * 0.6f, h * 0.9f), col, t);
                dl.AddQuadFilled(c + new Vector2(-h * 0.6f, -h * 0.8f), c + new Vector2(h * 0.75f, -h * 0.55f), c + new Vector2(h * 0.75f, h * 0.15f), c + new Vector2(-h * 0.6f, -h * 0.05f), col);
                break;
            case Glyph.List:
                for (int i = -1; i <= 1; i++)
                {
                    dl.AddCircleFilled(c + new Vector2(-h * 0.7f, i * h * 0.55f), t * 0.8f, col);
                    dl.AddLine(c + new Vector2(-h * 0.35f, i * h * 0.55f), c + new Vector2(h * 0.8f, i * h * 0.55f), col, t);
                }
                break;
            case Glyph.Coins:
                // Two coins, the front one filled with a rim.
                dl.AddCircle(c + new Vector2(-h * 0.28f, -h * 0.28f), h * 0.55f, col, 18, t);
                dl.AddCircleFilled(c + new Vector2(h * 0.2f, h * 0.2f), h * 0.62f, col, 18);
                dl.AddCircle(c + new Vector2(h * 0.2f, h * 0.2f), h * 0.36f, U32(Canvas), 16, t * 0.8f);
                break;
            case Glyph.Bell:
                dl.PathArcTo(c + new Vector2(0, -h * 0.15f), h * 0.5f, MathF.PI, MathF.PI * 2, 12);
                dl.PathLineTo(c + new Vector2(h * 0.5f, h * 0.35f));
                dl.PathLineTo(c + new Vector2(h * 0.78f, h * 0.55f));
                dl.PathLineTo(c + new Vector2(-h * 0.78f, h * 0.55f));
                dl.PathLineTo(c + new Vector2(-h * 0.5f, h * 0.35f));
                dl.PathFillConcave(col);
                dl.AddCircleFilled(c + new Vector2(0, h * 0.78f), t * 1.1f, col);
                dl.AddCircleFilled(c + new Vector2(0, -h * 0.7f), t * 0.7f, col);
                break;
            case Glyph.Army:
                // The map symbol of infantry.
                dl.AddRect(c - new Vector2(h * 0.9f, h * 0.6f), c + new Vector2(h * 0.9f, h * 0.6f), col, 0, ImDrawFlags.None, t);
                dl.AddLine(c - new Vector2(h * 0.9f, h * 0.6f), c + new Vector2(h * 0.9f, h * 0.6f), col, t);
                dl.AddLine(c + new Vector2(-h * 0.9f, h * 0.6f), c + new Vector2(h * 0.9f, -h * 0.6f), col, t);
                break;
            case Glyph.Launch:
            {
                // A rocket standing on its pad beside the tower.
                Vector2 P(float x, float y) => c + new Vector2(x * h, y * h);
                dl.AddLine(P(-0.95f, 0.88f), P(0.95f, 0.88f), col, t);
                dl.AddLine(P(-0.6f, 0.88f), P(-0.6f, -0.75f), col, t);
                dl.AddLine(P(-0.6f, -0.2f), P(-0.1f, -0.2f), col, t);
                dl.AddTriangleFilled(P(0.25f, -0.98f), P(0.58f, -0.4f), P(-0.08f, -0.4f), col);
                dl.AddRectFilled(P(-0.08f, -0.4f), P(0.58f, 0.6f), col);
                break;
            }
            case Glyph.Shield:
            {
                // A heater shield: flat shoulders, sides curving in to a point.
                Vector2 P(float x, float y) => c + new Vector2(x * h, y * h);
                dl.PathLineTo(P(-0.75f, -0.62f));
                dl.PathLineTo(P(0f, -0.92f));
                dl.PathLineTo(P(0.75f, -0.62f));
                dl.PathBezierCubicCurveTo(P(0.75f, 0.1f), P(0.45f, 0.6f), P(0f, 0.92f), 10);
                dl.PathBezierCubicCurveTo(P(-0.45f, 0.6f), P(-0.75f, 0.1f), P(-0.75f, -0.62f), 10);
                dl.PathStroke(col, ImDrawFlags.Closed, t);
                dl.AddLine(P(0f, -0.55f), P(0f, 0.5f), col, t * 0.8f);
                break;
            }
            case Glyph.Chart:
            {
                // Axes and a line rising to the right, a price chart.
                Vector2 P(float x, float y) => c + new Vector2(x * h, y * h);
                dl.AddLine(P(-0.85f, -0.85f), P(-0.85f, 0.85f), col, t * 0.8f);
                dl.AddLine(P(-0.85f, 0.85f), P(0.9f, 0.85f), col, t * 0.8f);
                dl.PathLineTo(P(-0.55f, 0.4f));
                dl.PathLineTo(P(-0.15f, -0.05f));
                dl.PathLineTo(P(0.15f, 0.22f));
                dl.PathLineTo(P(0.7f, -0.55f));
                dl.PathStroke(col, ImDrawFlags.None, t);
                dl.AddCircleFilled(P(0.7f, -0.55f), t * 1.1f, col);
                break;
            }
            case Glyph.Factory:
            {
                // Saw-tooth roof and a chimney.
                Vector2 P(float x, float y) => c + new Vector2(x * h, y * h);
                dl.PathLineTo(P(-0.9f, 0.85f));
                dl.PathLineTo(P(-0.9f, -0.1f));
                dl.PathLineTo(P(-0.42f, 0.25f));
                dl.PathLineTo(P(-0.42f, -0.1f));
                dl.PathLineTo(P(0.08f, 0.25f));
                dl.PathLineTo(P(0.35f, 0.25f));
                dl.PathLineTo(P(0.35f, -0.85f));
                dl.PathLineTo(P(0.75f, -0.85f));
                dl.PathLineTo(P(0.75f, 0.85f));
                dl.PathStroke(col, ImDrawFlags.Closed, t);
                dl.AddRectFilled(P(-0.6f, 0.45f), P(-0.3f, 0.65f), col, 1f);
                dl.AddRectFilled(P(-0.1f, 0.45f), P(0.2f, 0.65f), col, 1f);
                break;
            }
            case Glyph.Expand:
            {
                // Arrows out to two bars: stretch sideways.
                Vector2 P(float x, float y) => c + new Vector2(x * h, y * h);
                dl.AddLine(P(-0.95f, -0.75f), P(-0.95f, 0.75f), col, t);
                dl.AddLine(P(0.95f, -0.75f), P(0.95f, 0.75f), col, t);
                dl.AddLine(P(-0.6f, 0f), P(0.6f, 0f), col, t);
                dl.AddLine(P(-0.6f, 0f), P(-0.25f, -0.35f), col, t);
                dl.AddLine(P(-0.6f, 0f), P(-0.25f, 0.35f), col, t);
                dl.AddLine(P(0.6f, 0f), P(0.25f, -0.35f), col, t);
                dl.AddLine(P(0.6f, 0f), P(0.25f, 0.35f), col, t);
                break;
            }
            case Glyph.Contract:
            {
                // Arrows in to a centre bar: draw back in, the opposite of Expand.
                Vector2 P(float x, float y) => c + new Vector2(x * h, y * h);
                dl.AddLine(P(0f, -0.75f), P(0f, 0.75f), col, t);
                dl.AddLine(P(-0.95f, 0f), P(-0.3f, 0f), col, t);
                dl.AddLine(P(-0.3f, 0f), P(-0.62f, -0.32f), col, t);
                dl.AddLine(P(-0.3f, 0f), P(-0.62f, 0.32f), col, t);
                dl.AddLine(P(0.95f, 0f), P(0.3f, 0f), col, t);
                dl.AddLine(P(0.3f, 0f), P(0.62f, -0.32f), col, t);
                dl.AddLine(P(0.3f, 0f), P(0.62f, 0.32f), col, t);
                break;
            }
            case Glyph.Timeline:
                dl.AddRectFilled(c + new Vector2(-h * 0.8f, -h * 0.7f), c + new Vector2(h * 0.2f, -h * 0.3f), col, 1.5f);
                dl.AddRectFilled(c + new Vector2(-h * 0.4f, -h * 0.2f), c + new Vector2(h * 0.8f, h * 0.2f), col, 1.5f);
                dl.AddRectFilled(c + new Vector2(-h * 0.1f, h * 0.3f), c + new Vector2(h * 0.5f, h * 0.7f), col, 1.5f);
                break;
        }
    }

    /// <summary>A glyph laid out inline, as tall as a line of body text.</summary>
    public static void Icon(Glyph glyph, Vector4 colour, float size = 14f)
    {
        var p = ImGui.GetCursorScreenPos();
        float line = MathF.Max(size, ImGui.GetTextLineHeight());
        DrawGlyph(ImGui.GetWindowDrawList(), glyph, p + new Vector2(size * 0.5f, line * 0.5f), size, U32(colour));
        ImGui.Dummy(new Vector2(size, line));
    }

    /// <summary>A rounded square with a glyph in it, the "app icon" at the head of a card.</summary>
    public static void IconTile(Glyph glyph, Vector4 colour, float size = 34f)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + new Vector2(size), U32(Alpha(colour, 0.16f)), size * 0.28f);
        dl.AddRect(p, p + new Vector2(size), U32(Alpha(colour, 0.35f)), size * 0.28f, ImDrawFlags.None, 1f);
        DrawGlyph(dl, glyph, p + new Vector2(size * 0.5f), size * 0.5f, U32(colour));
        ImGui.Dummy(new Vector2(size));
    }

    // ---- Pills, dots, avatars -----------------------------------------------------------------------------------------

    /// <summary>A rounded badge: tinted fill with coloured text, or solid fill with dark text.</summary>
    public static void Pill(string text, Vector4 colour, bool solid = false, Glyph? glyph = null)
    {
        var textSize = Measure(text, SmallPx);
        float icon = glyph != null ? SmallPx + 4 : 0;
        var size = new Vector2(textSize.X + 16 + icon, textSize.Y + 6);
        var p = ImGui.GetCursorScreenPos();
        float line = ImGui.GetTextLineHeight();
        if (size.Y < line)
            p.Y += (line - size.Y) * 0.5f;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, U32(solid ? colour : Alpha(colour, 0.15f)), size.Y * 0.5f);
        if (!solid)
            dl.AddRect(p, p + size, U32(Alpha(colour, 0.30f)), size.Y * 0.5f, ImDrawFlags.None, 1f);
        var ink = solid ? Canvas : colour;
        if (glyph is { } g)
            DrawGlyph(dl, g, p + new Vector2(8 + SmallPx * 0.45f, size.Y * 0.5f), SmallPx * 0.85f, U32(ink));
        dl.AddText(Styles.MediumFont, SmallPx, p + new Vector2(8 + icon, 3), U32(ink), text);
        ImGui.Dummy(new Vector2(size.X, MathF.Max(size.Y, line)));
    }

    /// <summary>A status dot with a soft halo, inline.</summary>
    public static void Dot(Vector4 colour, float radius = 4f)
    {
        var p = ImGui.GetCursorScreenPos();
        float line = ImGui.GetTextLineHeight();
        var c = p + new Vector2(radius + 2, line * 0.5f);
        var dl = ImGui.GetWindowDrawList();
        dl.AddCircleFilled(c, radius + 3, U32(Alpha(colour, 0.22f)));
        dl.AddCircleFilled(c, radius, U32(colour));
        ImGui.Dummy(new Vector2(radius * 2 + 4, line));
    }

    /// <summary>A circle with initials, for a person with no portrait or an empty seat.</summary>
    public static void Avatar(string name, Vector4 colour, float size, bool empty = false)
    {
        var p = ImGui.GetCursorScreenPos();
        var c = p + new Vector2(size * 0.5f);
        var dl = ImGui.GetWindowDrawList();
        if (empty)
        {
            DashedCircle(dl, c, size * 0.5f - 1, U32(Alpha(colour, 0.8f)), 2f);
            DrawGlyph(dl, Glyph.Person, c, size * 0.42f, U32(Alpha(colour, 0.8f)));
        }
        else
        {
            dl.AddCircleFilled(c, size * 0.5f, U32(Alpha(colour, 0.22f)));
            dl.AddCircle(c, size * 0.5f, U32(Alpha(colour, 0.6f)), 32, 1.5f);
            string initials = "";
            foreach (var part in name.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (initials.Length < 2)
                    initials += char.ToUpperInvariant(part[0]);
            float px = size * 0.38f;
            var ts = Measure(initials, px);
            dl.AddText(Styles.MediumFont, px, c - ts * 0.5f, U32(colour), initials);
        }
        ImGui.Dummy(new Vector2(size));
    }

    static void DashedCircle(ImDrawListPtr dl, Vector2 c, float r, uint col, float thickness)
    {
        const int dashes = 16;
        for (int i = 0; i < dashes; i++)
        {
            float a0 = i * MathF.PI * 2 / dashes;
            dl.PathArcTo(c, r, a0, a0 + MathF.PI / dashes, 4);
            dl.PathStroke(col, ImDrawFlags.None, thickness);
        }
    }

    public static void DashedRect(ImDrawListPtr dl, Vector2 min, Vector2 max, uint col, float dash = 6f, float thickness = 1.2f)
    {
        void Edge(Vector2 a, Vector2 b)
        {
            float len = Vector2.Distance(a, b);
            var dir = (b - a) / len;
            for (float d = 0; d < len; d += dash * 2)
                dl.AddLine(a + dir * d, a + dir * MathF.Min(len, d + dash), col, thickness);
        }
        Edge(min, new Vector2(max.X, min.Y));
        Edge(new Vector2(max.X, min.Y), max);
        Edge(max, new Vector2(min.X, max.Y));
        Edge(new Vector2(min.X, max.Y), min);
    }

    // ---- Progress -----------------------------------------------------------------------------------------------------

    /// <summary>A progress ring laid out inline, with optional text in its middle.</summary>
    public static void Ring(float fraction, float radius, float thickness, Vector4 colour, string? centre = null, float centrePx = SmallPx)
    {
        var p = ImGui.GetCursorScreenPos();
        DrawRing(ImGui.GetWindowDrawList(), p + new Vector2(radius), fraction, radius, thickness, colour, centre, centrePx);
        ImGui.Dummy(new Vector2(radius * 2));
    }

    public static void DrawRing(ImDrawListPtr dl, Vector2 c, float fraction, float radius, float thickness, Vector4 colour, string? centre = null, float centrePx = SmallPx)
    {
        float r = radius - thickness * 0.5f;
        dl.AddCircle(c, r, U32(Alpha(Line, 0.9f)), 48, thickness);
        fraction = Math.Clamp(fraction, 0f, 1f);
        if (fraction > 0.001f)
        {
            float start = -MathF.PI / 2;
            dl.PathArcTo(c, r, start, start + fraction * MathF.PI * 2, Math.Max(8, (int)(48 * fraction)));
            dl.PathStroke(U32(colour), ImDrawFlags.None, thickness);
        }
        if (centre != null)
        {
            var size = Measure(centre, centrePx);
            dl.AddText(Styles.MediumFont, centrePx, c - size * 0.5f, U32(Text), centre);
        }
    }

    /// <summary>A rounded bar; hatched draws diagonal stripes, for "waiting" rather than "progress".</summary>
    public static void Bar(float fraction, Vector4 colour, float width = -1, float height = 6f, bool hatched = false)
    {
        var p = ImGui.GetCursorScreenPos();
        if (width <= 0)
            width = ImGui.GetContentRegionAvail().X;
        DrawBar(ImGui.GetWindowDrawList(), p, new Vector2(width, height), fraction, colour, hatched);
        ImGui.Dummy(new Vector2(width, height));
    }

    public static void DrawBar(ImDrawListPtr dl, Vector2 p, Vector2 size, float fraction, Vector4 colour, bool hatched = false)
    {
        float round = size.Y * 0.5f;
        dl.AddRectFilled(p, p + size, U32(Sunken), round);
        dl.AddRect(p, p + size, U32(Alpha(Line, 0.6f)), round);
        fraction = Math.Clamp(fraction, 0f, 1f);
        if (hatched)
        {
            Hatch(dl, p, p + size, U32(Alpha(colour, 0.55f)), 7f);
            return;
        }
        if (fraction > 0)
            dl.AddRectFilled(p, p + new Vector2(MathF.Max(size.Y, size.X * fraction), size.Y), U32(colour), round);
    }

    /// <summary>Diagonal stripes across a rectangle, clipped to it.</summary>
    public static void Hatch(ImDrawListPtr dl, Vector2 min, Vector2 max, uint col, float step = 8f, float thickness = 2f)
    {
        dl.PushClipRect(min, max, true);
        float h = max.Y - min.Y;
        for (float x = min.X - h; x < max.X; x += step)
            dl.AddLine(new Vector2(x, max.Y), new Vector2(x + h, min.Y), col, thickness);
        dl.PopClipRect();
    }

    // ---- Buttons and inputs -------------------------------------------------------------------------------------------

    public enum Tone { Primary, Secondary, Ghost, Danger, Success }

    static string Visible(string label)
    {
        int hash = label.IndexOf("##", StringComparison.Ordinal);
        return hash < 0 ? label : label[..hash];
    }

    /// <summary>
    /// A drawn button: rounded, with an optional glyph before the label. A disabled one is faded and still shows its
    /// tooltip. Returns true when clicked and enabled.
    /// </summary>
    public static bool Button(string label, Tone tone = Tone.Secondary, Glyph? glyph = null, float width = 0, float height = 0, bool enabled = true, float px = BodyPx)
    {
        string text = Visible(label);
        var textSize = Measure(text, px);
        float icon = glyph != null ? px + (text.Length > 0 ? 6 : 0) : 0;
        var size = new Vector2(width > 0 ? width : textSize.X + icon + 26, height > 0 ? height : textSize.Y + 14);
        var p = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(label, size) && enabled;
        bool hover = ImGui.IsItemHovered() && enabled;
        bool active = ImGui.IsItemActive() && enabled;

        Vector4 fill, ink, border;
        switch (tone)
        {
            case Tone.Primary: fill = Accent; ink = new Vector4(0.03f, 0.06f, 0.14f, 1f); border = Accent; break;
            case Tone.Danger: fill = Alpha(Danger, 0.16f); ink = Danger; border = Alpha(Danger, 0.45f); break;
            case Tone.Success: fill = Success; ink = new Vector4(0.02f, 0.12f, 0.06f, 1f); border = Success; break;
            case Tone.Ghost: fill = Alpha(Surface, 0f); ink = Muted; border = Alpha(Line, 0f); break;
            default: fill = SurfaceHover; ink = Text; border = Line; break;
        }
        if (hover)
        {
            fill = tone is Tone.Primary or Tone.Success ? Vector4.Lerp(fill, Vector4.One, 0.15f) : Vector4.Lerp(SurfaceHover, Line, 0.6f);
            if (tone == Tone.Ghost) ink = Text;
            if (tone == Tone.Danger) fill = Alpha(Danger, 0.28f);
        }
        if (active)
            fill = Vector4.Lerp(fill, Canvas, 0.2f);
        if (!enabled)
        {
            fill = Alpha(fill, 0.35f);
            ink = Alpha(ink, 0.45f);
            border = Alpha(border, 0.35f);
        }

        var dl = ImGui.GetWindowDrawList();
        float round = MathF.Min(8f, size.Y * 0.5f);
        dl.AddRectFilled(p, p + size, U32(fill), round);
        if (border.W > 0)
            dl.AddRect(p, p + size, U32(border), round, ImDrawFlags.None, 1f);
        float x = p.X + (size.X - textSize.X - icon) * 0.5f;
        if (glyph is { } g)
            DrawGlyph(dl, g, new Vector2(x + px * 0.5f, p.Y + size.Y * 0.5f), px * 0.85f, U32(ink));
        dl.AddText(Styles.MediumFont, px, new Vector2(x + icon, p.Y + (size.Y - textSize.Y) * 0.5f), U32(ink), text);
        return clicked;
    }

    /// <summary>
    /// A name that opens its own page: text with a faint underline, blue under the pointer, cut to <paramref name="width"/> when
    /// given. Returns true when clicked.
    /// </summary>
    public static bool Link(string label, Vector4? colour = null, float px = BodyPx, float width = 0)
    {
        string text = Visible(label);
        var size = Measure(text, px);
        if (width > 0)
            size.X = MathF.Min(size.X, width);
        var p = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(label, Vector2.Max(size, Vector2.One));
        bool hover = ImGui.IsItemHovered();
        if (hover)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var ink = hover ? Accent : colour ?? Text;
        TextFit(p, text, size.X, ink, px);
        ImGui.GetWindowDrawList().AddLine(p + new Vector2(0, size.Y), p + size, U32(Alpha(ink, hover ? 1f : 0.3f)), 1f);
        return clicked;
    }

    /// <summary>A small square button holding only a glyph, with a tooltip naming the action.</summary>
    public static bool IconButton(string id, Glyph glyph, string tooltip, Vector4? colour = null, float size = 24f, bool enabled = true)
    {
        var p = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, new Vector2(size)) && enabled;
        bool hover = ImGui.IsItemHovered() && enabled;
        var dl = ImGui.GetWindowDrawList();
        if (hover)
            dl.AddRectFilled(p, p + new Vector2(size), U32(SurfaceHover), 6f);
        var ink = colour ?? Muted;
        if (hover) ink = colour ?? Text;
        if (!enabled) ink = Alpha(ink, 0.3f);
        DrawGlyph(dl, glyph, p + new Vector2(size * 0.5f), size * 0.55f, U32(ink));
        Tip(tooltip);
        return clicked;
    }

    /// <summary>An on/off switch with its label after it. Returns true when it changed.</summary>
    public static bool Toggle(string id, string label, ref bool value, bool enabled = true)
    {
        var p = ImGui.GetCursorScreenPos();
        var track = new Vector2(34, 20);
        var labelSize = Measure(label, BodyPx);
        bool clicked = ImGui.InvisibleButton(id, new Vector2(track.X + 10 + labelSize.X, track.Y)) && enabled;
        if (clicked)
            value = !value;
        bool hover = ImGui.IsItemHovered() && enabled;
        var dl = ImGui.GetWindowDrawList();
        var on = value ? Accent : Line;
        if (!enabled) on = Alpha(on, 0.4f);
        dl.AddRectFilled(p, p + track, U32(hover && !value ? Vector4.Lerp(Line, Muted, 0.3f) : on), track.Y * 0.5f);
        float knobX = value ? p.X + track.X - track.Y * 0.5f : p.X + track.Y * 0.5f;
        dl.AddCircleFilled(new Vector2(knobX, p.Y + track.Y * 0.5f), track.Y * 0.5f - 3, U32(enabled ? Text : Faint));
        dl.AddText(Styles.MediumFont, BodyPx, new Vector2(p.X + track.X + 10, p.Y + (track.Y - labelSize.Y) * 0.5f), U32(enabled ? Text : Faint), label);
        return clicked;
    }

    /// <summary>
    /// A row of joined buttons, one of them chosen. Returns true when the choice changed. A button with a line in
    /// <paramref name="refusals"/> is greyed and says that line on hover.
    /// </summary>
    public static bool Segmented(string id, ref int index, string[] labels, Glyph[]? glyphs = null, string?[]? refusals = null)
    {
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float h = 30f;
        var widths = new float[labels.Length];
        float total = 6;
        for (int i = 0; i < labels.Length; i++)
        {
            widths[i] = Measure(labels[i], BodyPx).X + 28 + (glyphs != null ? BodyPx + 6 : 0);
            total += widths[i];
        }
        dl.AddRectFilled(p, p + new Vector2(total, h), U32(Sunken), 9f);
        dl.AddRect(p, p + new Vector2(total, h), U32(Line), 9f);
        bool changed = false;
        float x = p.X + 3;
        for (int i = 0; i < labels.Length; i++)
        {
            ImGui.SetCursorScreenPos(new Vector2(x, p.Y + 3));
            string? refusal = refusals?[i];
            if (ImGui.InvisibleButton($"{id}-{i}", new Vector2(widths[i], h - 6)) && index != i && refusal == null)
            {
                index = i;
                changed = true;
            }
            if (TutorialHighlight.On)
                TutorialHighlight.Item($"{id}:{labels[i]}");
            Tip(refusal ?? "");
            bool hover = ImGui.IsItemHovered() && refusal == null;
            bool on = index == i;
            if (on)
                dl.AddRectFilled(new Vector2(x, p.Y + 3), new Vector2(x + widths[i], p.Y + h - 3), U32(SurfaceHover), 7f);
            var ink = on ? Text : hover ? Text : refusal != null ? Alpha(Faint, 0.6f) : Muted;
            float tx = x + 14;
            if (glyphs != null)
            {
                DrawGlyph(dl, glyphs[i], new Vector2(tx + BodyPx * 0.5f, p.Y + h * 0.5f), BodyPx * 0.85f, U32(on ? Accent : ink));
                tx += BodyPx + 6;
            }
            dl.AddText(Styles.MediumFont, BodyPx, new Vector2(tx, p.Y + (h - Measure(labels[i], BodyPx).Y) * 0.5f), U32(ink), labels[i]);
            x += widths[i];
        }
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(total, h));
        return changed;
    }

    /// <summary>A rounded filter chip with an optional count. Returns true when clicked.</summary>
    public static bool Chip(string label, bool selected, int? count = null, Vector4? colour = null)
    {
        string text = Visible(label);
        string countText = count?.ToString("N0") ?? "";
        var ts = Measure(text, SmallPx);
        float countW = countText.Length > 0 ? Measure(countText, SmallPx).X + 12 : 0;
        var size = new Vector2(ts.X + 22 + countW, 26);
        var p = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(label, size);
        bool hover = ImGui.IsItemHovered();
        var tone = colour ?? Accent;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, U32(selected ? Alpha(tone, 0.18f) : hover ? SurfaceHover : Surface), size.Y * 0.5f);
        dl.AddRect(p, p + size, U32(selected ? Alpha(tone, 0.6f) : Line), size.Y * 0.5f, ImDrawFlags.None, 1f);
        dl.AddText(Styles.MediumFont, SmallPx, p + new Vector2(11, (size.Y - ts.Y) * 0.5f), U32(selected ? tone : Text), text);
        if (countText.Length > 0)
        {
            var cp = p + new Vector2(11 + ts.X + 6, 5);
            var cs = new Vector2(countW - 2, size.Y - 10);
            dl.AddRectFilled(cp, cp + cs, U32(selected ? Alpha(tone, 0.3f) : Line), cs.Y * 0.5f);
            dl.AddText(Styles.MediumFont, SmallPx, cp + new Vector2(5, (cs.Y - Measure(countText, SmallPx).Y) * 0.5f), U32(selected ? tone : Muted), countText);
        }
        return clicked;
    }

    /// <summary>A number between a minus and a plus button, with typing in the middle. Returns true when it changed.</summary>
    public static bool Stepper(string id, ref int value, int min = 1, int max = 1_000_000)
    {
        int before = value;
        float h = 30f;
        if (Button($"##{id}-minus", Tone.Secondary, Glyph.Minus, h, h, value > min))
            value--;
        ImGui.SameLine(0, 4);
        ImGui.PushFont(Styles.MediumFont, TitlePx);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, (h - ImGui.GetTextLineHeight()) * 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Sunken);
        ImGui.SetNextItemWidth(84f);
        ImGui.InputInt($"##{id}", ref value, 0, 0);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        ImGui.PopFont();
        ImGui.SameLine(0, 4);
        if (Button($"##{id}-plus", Tone.Secondary, Glyph.Plus, h, h, value < max))
            value++;
        value = Math.Clamp(value, min, max);
        return value != before;
    }

    // ---- Cards --------------------------------------------------------------------------------------------------------

    /// <summary>The open cards' edge colours, each with the clip of what the card sits in: a scrolled panel cuts the edge with the card.</summary>
    static readonly System.Collections.Generic.Stack<(Vector4? Accent, Vector2 ClipMin, Vector2 ClipMax)> CardEdges = new();

    /// <summary>
    /// A card: a rounded surface that grows to fit what is drawn in it, with an optional coloured edge on its left.
    /// Pair with <see cref="EndCard"/>.
    /// </summary>
    public static bool BeginCard(string id, Vector4? accent = null, float width = 0, float padding = 16f, Vector4? fill = null)
    {
        var outer = ImGui.GetWindowDrawList();
        CardEdges.Push((accent, outer.GetClipRectMin(), outer.GetClipRectMax()));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, fill ?? Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, accent is { } a ? Alpha(a, 0.35f) : Line);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding, padding - 2));
        bool open = ImGui.BeginChild(id, new Vector2(width > 0 ? width : -1, 0),
            ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.AlwaysUseWindowPadding,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
        return open;
    }

    public static void EndCard()
    {
        var (accent, clipMin, clipMax) = CardEdges.Pop();
        if (accent is { } a)
        {
            var pos = ImGui.GetWindowPos();
            var size = ImGui.GetWindowSize();
            // The card's own clip leaves out its border, where the edge is. So the edge takes the whole card, but no more of it
            // than what the card sits in shows.
            clipMin = Vector2.Max(clipMin, pos);
            clipMax = Vector2.Min(clipMax, pos + size);
            if (clipMin.X < clipMax.X && clipMin.Y < clipMax.Y)
            {
                var dl = ImGui.GetWindowDrawList();
                dl.PushClipRect(clipMin, clipMax, false);
                dl.AddRectFilled(pos + new Vector2(0, 10), pos + new Vector2(3, size.Y - 10), U32(a), 2f);
                dl.PopClipRect();
            }
        }
        ImGui.EndChild();
        TutorialHighlight.ApplyPendingScroll();
    }

    /// <summary>
    /// The clickable surface of a fixed-size tile. Draw the tile's content after it (it is on top) and finish with
    /// <see cref="EndTile"/>. Buttons drawn on the tile take their own clicks.
    /// </summary>
    public static bool BeginTile(string id, Vector2 size, out Vector2 min, out bool hovered, bool selected = false, Vector4? accent = null, Vector4? fill = null)
    {
        min = ImGui.GetCursorScreenPos();
        ImGui.SetNextItemAllowOverlap();
        bool clicked = ImGui.InvisibleButton(id, size);
        // Still hovered while a button on the tile is held: tiles that draw their buttons only when hovered would otherwise drop
        // the button between press and release, and lose its click.
        hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenOverlappedByItem | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        var dl = ImGui.GetWindowDrawList();
        var max = min + size;
        var bg = fill ?? (hovered ? SurfaceHover : Surface);
        dl.AddRectFilled(min, max, U32(bg), 12f);
        var border = selected ? Accent : accent is { } a ? Alpha(a, hovered ? 0.7f : 0.4f) : hovered ? Vector4.Lerp(Line, Muted, 0.35f) : Line;
        dl.AddRect(min, max, U32(border), 12f, ImDrawFlags.None, selected ? 2f : 1f);
        if (accent is { } edge)
            dl.AddRectFilled(min + new Vector2(0, 12), new Vector2(min.X + 3, max.Y - 12), U32(edge), 2f);
        return clicked;
    }

    public static void EndTile(Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min);
        ImGui.Dummy(size);
    }

    /// <summary>A tile for a number that matters: a small label over a large value, with a line under it (no line, and a shorter tile, when the note is empty).</summary>
    public static bool StatTile(string id, string label, string value, string note, Vector4 colour, Glyph glyph, float width, bool clickable = false, Vector4? valueColour = null)
    {
        var size = new Vector2(width, note.Length == 0 ? 70 : 92);
        bool clicked = BeginTile(id, size, out var min, out bool hovered, fill: clickable ? null : Surface);
        var dl = ImGui.GetWindowDrawList();
        // The soft colour wash in the corner says which tile is which before reading it.
        dl.AddCircleFilled(min + new Vector2(width - 26, 26), 15, U32(Alpha(colour, 0.14f)));
        DrawGlyph(dl, glyph, min + new Vector2(width - 26, 26), 15, U32(colour));
        TextAt(min + new Vector2(16, 13), label.ToUpperInvariant(), Faint, SmallPx);
        TextFit(min + new Vector2(16, 31), value, width - 56, valueColour ?? Text, HeroPx);
        if (note.Length > 0)
            TextFit(min + new Vector2(16, 64), note, width - 30, colour, SmallPx);
        EndTile(min, size);
        return clicked && clickable;

    }

    /// <summary>
    /// A wide card with a glyph, a title, a sentence and one action, for something the player should know about now.
    /// Returns true when the action was pressed.
    /// </summary>
    public static bool Callout(string id, Glyph glyph, Vector4 colour, string title, string body, string? action, string? actionTutorialId = null)
    {
        bool pressed = false;
        if (BeginCard(id, colour, fill: Vector4.Lerp(Surface, colour, 0.07f)))
        {
            IconTile(glyph, colour, 36f);
            ImGui.SameLine(0, 14);
            float actionW = action != null ? Measure(action, BodyPx).X + 40 : 0;
            ImGui.BeginGroup();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + MathF.Max(120, ImGui.GetContentRegionAvail().X - actionW - 16));
            ImGui.PushFont(Styles.MediumFont, BodyPx + 1);
            ImGui.PushStyleColor(ImGuiCol.Text, Text);
            ImGui.TextUnformatted(title);
            ImGui.PopStyleColor();
            ImGui.PopFont();
            ImGui.PushFont(Styles.MediumFont, SmallPx);
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            ImGui.TextUnformatted(body);
            ImGui.PopStyleColor();
            ImGui.PopFont();
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
            if (action != null)
            {
                ImGui.SameLine(ImGui.GetWindowWidth() - actionW - 16);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
                pressed = Button(action + "##" + id, Tone.Primary);
                if (actionTutorialId != null)
                    TutorialHighlight.Item(actionTutorialId);
            }
        }
        EndCard();
        return pressed;
    }

    /// <summary>A dashed placeholder with a glyph, a line and an optional action, for an empty list.</summary>
    public static bool Empty(string id, Glyph glyph, string title, string body, string? action = null, float height = 120f)
    {
        var p = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        var dl = ImGui.GetWindowDrawList();
        DashedRect(dl, p, p + new Vector2(width, height), U32(Line), 7f, 1.2f);
        DrawGlyph(dl, glyph, p + new Vector2(width * 0.5f, 30), 22, U32(Faint));
        var ts = Measure(title, BodyPx);
        TextAt(p + new Vector2((width - ts.X) * 0.5f, 50), title, Text);
        var bs = Measure(body, SmallPx);
        TextFit(p + new Vector2(MathF.Max(12, (width - bs.X) * 0.5f), 70), body, width - 24, Muted, SmallPx);
        bool pressed = false;
        if (action != null)
        {
            float bw = Measure(action, SmallPx + 1).X + 40;
            ImGui.SetCursorScreenPos(p + new Vector2((width - bw) * 0.5f, height - 34));
            pressed = Button(action + "##" + id, Tone.Secondary, Glyph.Plus, bw, 26, px: SmallPx + 1);
        }
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(width, height));
        return pressed;
    }

    /// <summary>A thin rule across the content width.</summary>
    public static void Rule(float gap = 8f)
    {
        ImGui.Dummy(new Vector2(0, gap * 0.5f));
        var p = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(p, p + new Vector2(ImGui.GetContentRegionAvail().X, 0), U32(Line), 1f);
        ImGui.Dummy(new Vector2(0, gap * 0.5f));
    }

    /// <summary>
    /// For a row that wraps (chips, tags): keeps the next item on the last one's line when <paramref name="width"/> still fits
    /// there, else lets it start a new line.
    /// </summary>
    public static void SameLineIfFits(float width, float gap = 6f)
    {
        // After an item the cursor waits at the start of the next line, so the room from there is the content's right edge.
        float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + gap + width <= right)
            ImGui.SameLine(0, gap);
    }

    // ---- Settings rows ------------------------------------------------------------------------------------------------

    /// <summary>Height of a control in a settings row, so a row of them lines up.</summary>
    public const float ControlH = 30f;

    /// <summary>A card's title, with a glyph before it on a card of settings, and a short figure against the right edge.</summary>
    public static void CardHead(string title, Glyph? glyph = null, string right = "", Vector4? rightColour = null)
    {
        var p = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;
        float x = 0;
        if (glyph is { } g)
        {
            DrawGlyph(ImGui.GetWindowDrawList(), g, p + new Vector2(8, 9), 14, U32(Accent));
            x = 24;
        }
        float rw = right.Length > 0 ? Measure(right, SmallPx + 1).X : 0;
        TextFit(p + new Vector2(x, 0), title, w - x - rw - 12, Text, BodyPx + 1);
        if (right.Length > 0)
            TextAt(p + new Vector2(w - rw, 2), right, rightColour ?? Muted, SmallPx + 1);
        ImGui.Dummy(new Vector2(w, BodyPx + 4));
    }

    /// <summary>
    /// A setting's name and how it stands now, with the cursor left where its controls go: beside it against the right edge,
    /// or on the next line when the card is too narrow for both. Returns the controls' top, for each control after a SameLine.
    /// </summary>
    public static float SettingHead(string label, string value, string note, float controlsW, float valuePx = HeroPx)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        bool beside = avail - controlsW >= 200;
        float width = beside ? avail - controlsW - 16 : avail;
        ImGui.BeginGroup();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 2));
        if (label.Length > 0)
            Label(label.ToUpperInvariant(), Faint, SmallPx);
        Label(Fit(value, width, valuePx), Text, valuePx);
        if (note.Length > 0)
            SmallFit(note, width, Muted);
        ImGui.PopStyleVar();
        ImGui.EndGroup();
        if (!beside)
            return ImGui.GetCursorPosY();
        float height = ImGui.GetItemRectSize().Y;
        RightAlign(controlsW);
        float y = ImGui.GetCursorPosY() + MathF.Max(0, (height - ControlH) * 0.5f);
        ImGui.SetCursorPosY(y);
        return y;
    }

    /// <summary>A number box drawn like the kit's controls. Returns true when it changed.</summary>
    public static bool NumberBox(string id, ref int value, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Sunken);
        ImGui.PushStyleColor(ImGuiCol.Border, Line);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, (ControlH - ImGui.GetTextLineHeight()) * 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.SetNextItemWidth(width);
        bool changed = ImGui.InputInt(id, ref value, 0, 0);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor(2);
        return changed;
    }

    /// <summary>A name on the left and a figure against the right edge, on one line.</summary>
    public static void Row(string left, string right, Vector4 leftColour, Vector4 rightColour, float px = BodyPx)
    {
        var p = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X;
        float rw = Measure(right, px).X;
        TextFit(p, left, w - rw - 12, leftColour, px);
        TextAt(p + new Vector2(w - rw, 0), right, rightColour, px);
        ImGui.Dummy(new Vector2(w, px + 2));
    }

    /// <summary>Puts the next item against the right edge of the content area, given its width.</summary>
    public static void RightAlign(float width)
    {
        float x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), x));
    }
}

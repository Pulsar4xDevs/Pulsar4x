using System;
using System.Diagnostics;
using System.Numerics;
using ImGuiNET;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// Applies the UI scale setting to ImGui and the map labels.
/// ImGui 1.92 rasterises each font at its final pixel size (base size x <c>FontScaleMain</c>), so text is sharp rather than a
/// stretched bitmap. The style sizes (padding, spacing, rounding) are scaled once from a saved copy of the unscaled style, so
/// changing the scale many times never compounds. Call <see cref="Apply"/> at the start of a frame (before ImGui.NewFrame),
/// not mid-draw: every distinct scale makes ImGui bake new glyphs into the font atlas.
/// </summary>
public static unsafe class UiScaler
{
    static ImGuiStyle _baseStyle;
    static bool _haveBase;
    static float _applied = -1f;
    static bool _haveFont;
    static bool _appliedPixel;

    /// <summary>The largest texture the renderer supports, 0 if unknown. Caps the scale so the font atlas fits.</summary>
    public static int MaxTextureSize { get; private set; }

    /// <summary>The scale currently in effect after clamping, snapping and the texture cap.</summary>
    public static float EffectiveScale => _applied > 0 ? _applied : UiScale.Default;

    /// <summary>Reads the renderer's texture limit and tells ImGui so the atlas never grows past it.</summary>
    public static void Initialize(IntPtr renderer)
    {
        MaxTextureSize = 0;
        try
        {
            if (renderer != IntPtr.Zero)
            {
                uint props = SDL.GetRendererProperties(renderer);
                MaxTextureSize = (int)SDL.GetNumberProperty(props, SDL.Props.RendererMaxTextureSizeNumber, 0);
            }
        }
        catch (Exception e)
        {
            Trace.WriteLine("UiScaler: could not read the renderer's max texture size: " + e.Message);
        }

        if (MaxTextureSize > 0)
        {
            var pio = ImGui.GetPlatformIO();
            pio.Renderer_TextureMaxWidth = MaxTextureSize;
            pio.Renderer_TextureMaxHeight = MaxTextureSize;
            var atlas = ImGui.GetIO().Fonts;
            atlas.TexMaxWidth = Math.Min(atlas.TexMaxWidth, MaxTextureSize);
            atlas.TexMaxHeight = Math.Min(atlas.TexMaxHeight, MaxTextureSize);
        }
    }

    /// <summary>Saves the unscaled style. Call after the theme has been applied, before the first <see cref="Apply"/>.</summary>
    public static void CaptureBaseStyle()
    {
        _baseStyle = *ImGui.GetStyle().NativePtr;
        _haveBase = true;
        _applied = -1f;
        _haveFont = false;
    }

    /// <summary>
    /// Applies a scale (clamped, snapped to whole font pixels and capped to the texture limit) and
    /// selects the default ImGui font. Call before <c>ImGui.NewFrame</c>. Returns the scale used.
    /// </summary>
    public static float Apply(float requested, UiScale.UiFontMode font = UiScale.UiFontMode.ProggyClean)
    {
        float scale = UiScale.Effective(requested, MaxTextureSize);
        bool pixel = UiScale.UsePixelFont(font, scale);
        if (scale == _applied && _haveFont && pixel == _appliedPixel)
            return scale;

        if (scale != _applied)
        {
            var style = ImGui.GetStyle();
            if (_haveBase)
            {
                // Restore the unscaled sizes, but keep the values ImGui manages itself.
                float fontSizeBase = style.FontSizeBase;
                float nextFontSizeBase = style._NextFrameFontSizeBase;
                float dpi = style.FontScaleDpi;
                *style.NativePtr = _baseStyle;
                style.FontSizeBase = fontSizeBase;
                style._NextFrameFontSizeBase = nextFontSizeBase;
                style.FontScaleDpi = dpi;
                style.ScaleAllSizes(scale);

                // ScaleAllSizes truncates, so a 1 px line becomes 0 px below scale 1. A zero-thickness separator trips an
                // ImGui assert, and borders would vanish. Keep every visible line at least 1 px.
                var b = _baseStyle;
                style.SeparatorSize = UiScale.ScaleThickness(b.SeparatorSize, scale);
                style.SeparatorTextBorderSize = UiScale.ScaleThickness(b.SeparatorTextBorderSize, scale);
                style.WindowBorderSize = UiScale.ScaleThickness(b.WindowBorderSize, scale);
                style.ChildBorderSize = UiScale.ScaleThickness(b.ChildBorderSize, scale);
                style.PopupBorderSize = UiScale.ScaleThickness(b.PopupBorderSize, scale);
                style.FrameBorderSize = UiScale.ScaleThickness(b.FrameBorderSize, scale);
                style.TabBorderSize = UiScale.ScaleThickness(b.TabBorderSize, scale);
                style.TabBarBorderSize = UiScale.ScaleThickness(b.TabBarBorderSize, scale);
                style.TabBarOverlineSize = UiScale.ScaleThickness(b.TabBarOverlineSize, scale);
                style.ImageBorderSize = UiScale.ScaleThickness(b.ImageBorderSize, scale);
                style.DragDropTargetBorderSize = UiScale.ScaleThickness(b.DragDropTargetBorderSize, scale);
                style.GrabMinSize = UiScale.ScaleThickness(b.GrabMinSize, scale);
                style.ScrollbarSize = UiScale.ScaleThickness(b.ScrollbarSize, scale);
            }
            style.FontScaleMain = scale;
            if (_haveBase)
                ApplyLabelFont(scale);
            _applied = scale;
        }

        ApplyUiFont(pixel);
        return scale;
    }

    static void ApplyUiFont(bool pixel)
    {
        var font = pixel ? Styles.PixelFont : Styles.VectorFont;
        if (font.NativePtr == null)
            return;
        // ImGui.NET exposes FontDefault as a read-only wrapper; set the underlying ImGuiIO field.
        ImGui.GetIO().NativePtr->FontDefault = font.NativePtr;
        Styles.DefaultFont = font;
        _appliedPixel = pixel;
        _haveFont = true;
    }

    static void ApplyLabelFont(float scale)
    {
        if (Styles.SDLLabelFont == IntPtr.Zero)
            return;
        if (!SDL3.TTF.SetFontSize(Styles.SDLLabelFont, UiScale.ScaledPx(UiScale.BaseLabelPx, scale)))
            Trace.WriteLine("UiScaler: TTF.SetFontSize failed: " + SDL.GetError());
        Styles.LabelFontGeneration++;
    }

    /// <summary>
    /// Keeps a movable window reachable: shrinks it to the viewport and pulls its title bar back on screen.
    /// Call right after a successful Begin. Does nothing while the mouse is down so it never fights a drag or resize.
    /// </summary>
    public static void KeepWindowOnScreen(ImGuiWindowFlags flags)
    {
        const ImGuiWindowFlags skip = ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoInputs;
        if ((flags & skip) != 0 || ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;

        Vector2 viewport = ImGui.GetMainViewport().Size;
        Vector2 size = ImGui.GetWindowSize();
        Vector2 pos = ImGui.GetWindowPos();

        if ((flags & (ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoResize)) == 0)
        {
            var fitted = UiScale.ClampWindowSize(size, viewport);
            if (fitted != size)
            {
                ImGui.SetWindowSize(fitted);
                size = fitted;
            }
        }

        var clamped = UiScale.ClampWindowPos(pos, size, viewport);
        if (clamped != pos)
            ImGui.SetWindowPos(clamped);
    }
}

using System;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// Pure maths for the UI scale setting and for keeping windows on screen. No ImGui, so it is unit tested.
/// <see cref="UiScaler"/> applies the results to ImGui and the map label font.
/// </summary>
public static class UiScale
{
    public const float Min = 0.5f;
    public const float Max = 3.0f;
    public const float Default = 1.0f;

    /// <summary>Pixel size of the default ImGui fonts (ProggyClean and ProggyForever are both authored at 13 px).</summary>
    public const float BaseFontPx = 13f;

    /// <summary>Pixel size of the map label font at scale 1.</summary>
    public const float BaseLabelPx = 16f;

    /// <summary>
    /// Saved UI font setting. Auto picks ProggyClean when the rasterised size is an exact multiple
    /// of <see cref="BaseFontPx"/> (100%, 200%, 300%) and ProggyForever otherwise.
    /// </summary>
    public enum UiFontMode
    {
        ProggyClean,
        ProggyForever,
        Auto,
    }

    public static readonly string[] FontModeLabels =
    {
        "ProggyClean (pixel)",
        "ProggyForever (vector)",
        "Auto",
    };

    /// <summary>Unknown or out-of-range values become the default (ProggyClean).</summary>
    public static UiFontMode SanitizeFont(UiFontMode mode)
        => Enum.IsDefined(typeof(UiFontMode), mode) ? mode : UiFontMode.ProggyClean;

    /// <summary>
    /// True when the effective font size is a whole multiple of 13 px (100%, 200%, 300%).
    /// Those sizes are where the pixel font stays crisp.
    /// </summary>
    public static bool IsMultipleOfBaseFontPx(float effectiveScale)
    {
        float px = BaseFontPx * effectiveScale;
        int rounded = (int)MathF.Round(px);
        return MathF.Abs(px - rounded) < 1e-3f && rounded > 0 && rounded % (int)BaseFontPx == 0;
    }

    /// <summary>Which of the two default fonts should be active for this setting and effective scale.</summary>
    public static bool UsePixelFont(UiFontMode mode, float effectiveScale)
    {
        return SanitizeFont(mode) switch
        {
            UiFontMode.ProggyForever => false,
            UiFontMode.Auto => IsMultipleOfBaseFontPx(effectiveScale),
            _ => true,
        };
    }

    /// <summary>The largest font we ask for (Roboto/Medium headings are pushed at 16 px) is rasterised at this many
    /// times its pixel size per row of the atlas; keep that many rows free so the atlas can always hold the glyphs.</summary>
    const int AtlasRowsNeeded = 24;
    const float LargestBaseFontPx = 16f;

    /// <summary>NaN, infinity and out-of-range values become something drawable.</summary>
    public static float Sanitize(float scale)
    {
        if (float.IsNaN(scale) || float.IsInfinity(scale))
            return Default;
        return Math.Clamp(scale, Min, Max);
    }

    /// <summary>
    /// Rounds so the default font lands on a whole number of pixels. Fractional sizes still look softer
    /// after rasterisation, even with a vector font and PixelSnapH.
    /// </summary>
    public static float SnapToWholeFontPixels(float scale)
    {
        scale = Sanitize(scale);
        float px = MathF.Round(BaseFontPx * scale);
        // Keep the result inside the range on a whole pixel too (0.5 x 13 = 6.5 px has no whole-pixel neighbour inside it).
        float minPx = MathF.Ceiling(BaseFontPx * Min);
        float maxPx = MathF.Floor(BaseFontPx * Max);
        return Math.Clamp(px, minPx, maxPx) / BaseFontPx;
    }

    /// <summary>The largest scale whose biggest font still fits a texture of this size. 0 or less means unknown (no cap).</summary>
    public static float MaxScaleForTexture(int maxTextureSize)
    {
        if (maxTextureSize <= 0)
            return Max;
        float maxPx = maxTextureSize / (float)AtlasRowsNeeded;
        return Math.Clamp(maxPx / LargestBaseFontPx, Min, Max);
    }

    /// <summary>What actually gets applied: sanitized, capped to the texture limit, then snapped to whole font pixels.</summary>
    public static float Effective(float requested, int maxTextureSize)
    {
        float s = MathF.Min(Sanitize(requested), MaxScaleForTexture(maxTextureSize));
        s = SnapToWholeFontPixels(s);
        // Snapping can round up past the cap by a fraction of a pixel; step back down if so.
        float cap = MaxScaleForTexture(maxTextureSize);
        while (s > cap && s > Min)
            s = Sanitize(s - 1f / BaseFontPx);
        return s;
    }

    /// <summary>One font-pixel of scale (1/13). The +/− buttons move by this after snapping.</summary>
    public const float FontPixelStep = 1f / BaseFontPx;

    /// <summary>The next lower whole-font-pixel scale, or the minimum if already there.</summary>
    public static float StepDown(float requested, int maxTextureSize)
    {
        float current = Effective(requested, maxTextureSize);
        float min = Effective(Min, maxTextureSize);
        if (current <= min)
            return min;
        return Effective(current - FontPixelStep, maxTextureSize);
    }

    /// <summary>The next higher whole-font-pixel scale, or the maximum (texture-capped) if already there.</summary>
    public static float StepUp(float requested, int maxTextureSize)
    {
        float current = Effective(requested, maxTextureSize);
        float max = Effective(Max, maxTextureSize);
        if (current >= max)
            return max;
        return Effective(current + FontPixelStep, maxTextureSize);
    }

    public static bool CanStepDown(float requested, int maxTextureSize)
        => Effective(requested, maxTextureSize) > Effective(Min, maxTextureSize);

    public static bool CanStepUp(float requested, int maxTextureSize)
        => Effective(requested, maxTextureSize) < Effective(Max, maxTextureSize);

    /// <summary>The applied scale as a whole percentage, e.g. 100 for 1.0, 154 for 20/13.</summary>
    public static int Percent(float requested, int maxTextureSize)
        => (int)MathF.Round(Effective(requested, maxTextureSize) * 100f);

    /// <summary>Font pixel size for a base size at a scale (at least 1).</summary>
    public static float ScaledPx(float basePx, float scale)
        => MathF.Max(1f, MathF.Round(basePx * Sanitize(scale)));

    /// <summary>
    /// A line or border thickness at a scale: truncated like ImGui does, but never below one pixel when the unscaled
    /// value was visible. ImGuiStyle.ScaleAllSizes truncates 1 px at scale 0.5 to 0, and ImGui asserts on a zero-thickness
    /// separator.
    /// </summary>
    public static float ScaleThickness(float baseValue, float scale)
    {
        if (baseValue <= 0f)
            return 0f;
        return MathF.Max(1f, MathF.Truncate(baseValue * Sanitize(scale)));
    }

    /// <summary>Size for a child region, image or bar: finite and at least one pixel on each axis.</summary>
    public static Vector2 SafeSize(Vector2 size)
        => new(SafeAxis(size.X), SafeAxis(size.Y));

    static float SafeAxis(float v) => float.IsNaN(v) || float.IsInfinity(v) ? 1f : MathF.Max(1f, v);

    /// <summary>Shrinks a window size to fit the viewport. Axes already small enough are left alone.</summary>
    public static Vector2 ClampWindowSize(Vector2 size, Vector2 viewport)
    {
        float w = SafeAxis(size.X);
        float h = SafeAxis(size.Y);
        if (viewport.X >= 1f) w = MathF.Min(w, viewport.X);
        if (viewport.Y >= 1f) h = MathF.Min(h, viewport.Y);
        return new Vector2(w, h);
    }

    /// <summary>
    /// Moves a window so its title bar can still be reached: the top edge stays on screen and at least
    /// <paramref name="minVisible"/> pixels of its width stay inside the viewport. Windows already in a reachable place are untouched.
    /// </summary>
    public static Vector2 ClampWindowPos(Vector2 pos, Vector2 size, Vector2 viewport, float minVisible = 48f)
    {
        if (float.IsNaN(pos.X) || float.IsInfinity(pos.X)) pos.X = 0;
        if (float.IsNaN(pos.Y) || float.IsInfinity(pos.Y)) pos.Y = 0;
        if (viewport.X < 1f || viewport.Y < 1f)
            return pos;

        float vis = MathF.Min(minVisible, MathF.Min(size.X, viewport.X));
        float minX = vis - size.X;
        float maxX = viewport.X - vis;
        float maxY = MathF.Max(0f, viewport.Y - MathF.Min(minVisible, viewport.Y));
        return new Vector2(Math.Clamp(pos.X, minX, MathF.Max(minX, maxX)), Math.Clamp(pos.Y, 0f, maxY));
    }
}

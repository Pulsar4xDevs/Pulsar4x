using SDL3;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System;
using System.Drawing;

namespace Pulsar4X.Client;

public static class Utils
{
    public static int EnumEntries<T>() where T : struct, System.Enum =>
        Enum.GetNames(typeof(T)).Length;

    /// <summary>
    /// Copies <paramref name="str"/> into a new ImGui-style byte buffer of <paramref name="sizeMax"/>
    /// bytes. At most <c>sizeMax - 1</c> UTF-8 bytes are copied, never splitting a multi-byte
    /// sequence, and the buffer always ends with a trailing NUL.
    /// </summary>
    public static byte[] BytesFromString(string str, int sizeMax = 128)
    {
        if (sizeMax < 1)
            throw new ArgumentOutOfRangeException(nameof(sizeMax), sizeMax, "Buffer must have room for a trailing NUL.");

        byte[] dst = new byte[sizeMax];
        byte[] src = System.Text.Encoding.UTF8.GetBytes(str ?? "");
        int n = Math.Min(src.Length, sizeMax - 1);
        // If the cut falls inside a multi-byte character, the first excluded byte is a
        // continuation (10xxxxxx). Step back to drop the incomplete character.
        while (n > 0 && n < src.Length && (src[n] & 0xC0) == 0x80)
            n--;
        if (n > 0)
            Buffer.BlockCopy(src, 0, dst, 0, n);
        return dst;
    }

    public static string StringFromBytes(byte[] byteArray)
    {
        // Get the string and trim off any trailing null characters
        string result = System.Text.Encoding.UTF8.GetString(byteArray);
        int nullIndex = result.IndexOf('\0');
        if(nullIndex >= 0)
        {
            result = result.Substring(0, nullIndex);
        }
        return result;
    }

    public static (IntPtr, uint) GuidToIntPtr(Guid guid)
    {
        byte[] bytes = guid.ToByteArray();
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return (ptr, (uint)bytes.Length);
    }

    public static uint GetColor(byte r, byte g, byte b, byte a)
    {
        return (uint)((r << 0) | (g << 8) | (b << 16) | (a << 24));
    }

    public static (float, float, float) AdjustSaturation(float r, float g, float b, float saturation)
    {
        float max = Math.Max(r, Math.Max(g, b));
        float min = Math.Min(r, Math.Min(g, b));
        float l = (max + min) / 2f;

        if (max == min)
            return (r, g, b); // No saturation for grayscale colors

        float s = l < 0.5f ? (max - min) / (max + min) : (max - min) / (2f - max - min);
        s *= saturation;

        float v1 = l + s * (l < 0.5f ? l : (1f - l)); // v1 = v + s * v
        float v2 = 2f * l - v1; // v2 = v - s * v

        r = HueToRGB(v2, v1, r + 1f / 3f);
        g = HueToRGB(v2, v1, g);
        b = HueToRGB(v2, v1, b - 1f / 3f);

        return (r, g, b);
    }


    public static (float, float, float) AdjustLightness(float r, float g, float b, float lightness)
    {
        return (r * lightness, g * lightness, b * lightness);
    }

    // Helper method for saturation adjustment
    public static float HueToRGB(float v1, float v2, float vH)
    {
        if (vH < 0) vH += 1;
        if (vH > 1) vH -= 1;
        if (6 * vH < 1) return v1 + (v2 - v1) * 6 * vH;
        if (2 * vH < 1) return v2;
        if (3 * vH < 2) return v1 + (v2 - v1) * ((2f / 3f) - vH) * 6;
        return v1;
    }

    public static uint BlackWhiteFromValue(
        float value, int max, int min,
        float alphaValue = 255, int alphaMin = 0, int alphaMax = 255
    )
    {
        // Normalize RGB based on the value range [min, max]
        float normalizedValue = (float)(value - min) / (max - min);

        // Scale RGB
        byte r = (byte)(normalizedValue * 255);
        byte g = (byte)(normalizedValue * 255);
        byte b = (byte)(normalizedValue * 255);

        // Handle Alpha, either fixed or normalized based on separate alpha range
        float normalizedAlpha = (float)(alphaValue - alphaMin) / (alphaMax - alphaMin);
        byte a = (byte)(normalizedAlpha * 255);
        return GetColor(r, g, b, a);
    }
    public static uint ColourFromValue(
        float value, int max, int min,
        float alphaValue = 255, int alphaMin = 0, int alphaMax = 255
    )
    {
        // Normalize the value range [min, max]
        float normalizedValue = (float)(value - min) / (max - min);
        normalizedValue = Math.Clamp(normalizedValue, 0.0f, 1.0f); // Ensure it's within [0, 1] for safety

        // Map normalizedValue to a hue-based RGB color
        byte r = 0, g = 0, b = 0;
        if (normalizedValue < 0.5)
        {
            // Interpolate between red (255, 0, 0) and green (0, 255, 0)
            r = (byte)(255 * (1 - 2 * normalizedValue));
            g = (byte)(255 * (2 * normalizedValue));
            b = 0;
        }
        else
        {
            // Interpolate between green (0, 255, 0) and blue (0, 0, 255)
            r = 0;
            g = (byte)(255 * (2 * (1 - normalizedValue)));
            b = (byte)(255 * (2 * (normalizedValue - 0.5)));
        }

        // Handle Alpha, normalized based on alphaMin and alphaMax
        float normalizedAlpha = (float)(alphaValue - alphaMin) / (alphaMax - alphaMin);
        byte a = (byte)(Math.Clamp(normalizedAlpha, 0.0f, 1.0f) * 255);

        // Convert to RGBA uint
        return GetColor(r, g, b, a);
    }

    public static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Length <= maxLength ? value : value.Substring(0, maxLength) + "...";
    }

    enum ColourOrder
    {
        ARGB,
        RGBA
    }
    static uint ColourFromRGBA(byte r, byte g, byte b, byte a, ColourOrder order = ColourOrder.RGBA)
    {
        if(order == ColourOrder.RGBA)
            return (uint)((r << 24) | (g << 16) | (b << 8) | a);
        else if(order == ColourOrder.ARGB)
            return (uint)((a << 24) | (r << 16) | (g << 8) | b);
        else throw new Exception("Invalid ColourOrder");
    }

    internal static IEnumerable<SDL.DisplayMode> GetDisplayModes()
    {
        foreach (var i in SDL.GetDisplays(out _) ?? [])
            foreach (var j in SDL.GetFullscreenDisplayModes(i, out _) ?? [])
                yield return j;
    }
}

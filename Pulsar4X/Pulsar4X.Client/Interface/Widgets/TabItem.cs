using System;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

public static class TabItem
{
    /// <summary>
    /// ImGui.NET has no flags-only BeginTabItem, only a (label, ref p_open, flags) overload that draws a close button.
    /// This calls the native function with a null p_open so the tab can be selected (<see cref="ImGuiTabItemFlags.SetSelected"/>)
    /// without a close button.
    /// </summary>
    public static unsafe bool Begin(string label, ImGuiTabItemFlags flags)
    {
        int len = System.Text.Encoding.UTF8.GetByteCount(label);
        Span<byte> bytes = stackalloc byte[len + 1];
        System.Text.Encoding.UTF8.GetBytes(label, bytes);
        bytes[len] = 0;
        fixed (byte* ptr = bytes)
            return ImGuiNative.igBeginTabItem(ptr, null, flags) != 0;
    }
}

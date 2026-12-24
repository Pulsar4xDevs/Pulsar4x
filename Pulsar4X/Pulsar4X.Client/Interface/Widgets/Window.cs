using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// The Window widget acts as a wrapper for the underlying GUI library (In this case ImGui).
/// The reasoning was to provide an easier way to handle any debugging code like GetWindowTitle.
/// You don't have to worry about remembering to call it anywhere else in the UI.
/// </summary>
public static class Window
{
#if DEBUG
    private static ConcurrentDictionary<string, string> _cachedPrefixs = new();

    // Track whether we're inside a Begin/End block
    private static int _beginCount = 0;
    private static string _currentWindowTitle = "";
#endif

    /// <summary>
    /// A disposable Begin/End pair. End always runs, even when Begin returns false
    /// (collapsed or clipped), the body returns early, or the body throws.
    /// </summary>
    public readonly struct Handle : IDisposable
    {
        public bool Visible { get; }

        internal Handle(bool visible)
        {
            Visible = visible;
        }

        public void Dispose() => End();
    }

    public static Handle Scope(string title, [CallerFilePath] string callerFilePath = "")
        => new Handle(Begin(title, callerFilePath));

    public static Handle Scope(string title, ref bool isActive, [CallerFilePath] string callerFilePath = "")
        => new Handle(Begin(title, ref isActive, callerFilePath));

    public static Handle Scope(string title, ref bool isActive, ImGuiWindowFlags flags, [CallerFilePath] string callerFilePath = "")
        => new Handle(Begin(title, ref isActive, flags, callerFilePath));

    public static Handle Scope(string title, ImGuiWindowFlags flags, [CallerFilePath] string callerFilePath = "")
        => new Handle(Begin(title, flags, callerFilePath));

#if DEBUG
    /// <summary>
    /// Test entry to Scope that does not mention ImGui types, so Pulsar4X.Tests
    /// can call it without referencing ImGui.NET.
    /// </summary>
    internal static Handle DebugScope(string title, ref bool isActive)
        => Scope(title, ref isActive);
#endif

    public static bool Begin(string title, [CallerFilePath] string callerFilePath = "")
    {
        bool unused = true;
        return BeginCore(title, ref unused, closable: false, ImGuiWindowFlags.None, callerFilePath);
    }

    public static bool Begin(string title, ref bool isActive, [CallerFilePath] string callerFilePath = "")
        => BeginCore(title, ref isActive, closable: true, ImGuiWindowFlags.None, callerFilePath);

    public static bool Begin(string title, ref bool isActive, ImGuiWindowFlags flags, [CallerFilePath] string callerFilePath = "")
        => BeginCore(title, ref isActive, closable: true, flags, callerFilePath);

    public static bool Begin(string title, ImGuiWindowFlags flags, [CallerFilePath] string callerFilePath = "")
    {
        bool unused = true;
        return BeginCore(title, ref unused, closable: false, flags, callerFilePath);
    }

    private static bool BeginCore(string title, ref bool isActive, bool closable, ImGuiWindowFlags flags, string callerFilePath)
    {
#if DEBUG
        ValidateBeginCall(title);
        if (DebugSuppressImGui)
            return DebugBeginVisible;
#endif
        var dock = DockLayout.Place(title);
        flags |= dock;
        string imguiTitle = GetWindowTitle(title, callerFilePath);

        // A window that hides its title bar, or has its own menu bar, keeps ImGui's way; every other gets the kit title bar.
        bool custom = (flags & (ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.MenuBar)) == 0;
        bool visible;
        if (custom)
        {
            // The title bar lives in ImGui's menu bar: a strip along the top that the content scrolls under, not with.
            // Its height is the font size plus twice the frame padding, set here for this Begin only.
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,
                new Vector2(ImGui.GetStyle().FramePadding.X, MathF.Max(0f, (TitleBar.Height - ImGui.GetFontSize()) * 0.5f)));
            var withBar = flags | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.MenuBar;
            visible = closable ? ImGui.Begin(imguiTitle, ref isActive, withBar) : ImGui.Begin(imguiTitle, withBar);
            ImGui.PopStyleVar();
            if (visible)
                TitleBar.Draw(title, imguiTitle, ref isActive, closable);
        }
        else
        {
            visible = closable ? ImGui.Begin(imguiTitle, ref isActive, flags) : ImGui.Begin(imguiTitle, flags);
        }
        return Docked(Guard(visible, flags), title, dock);
    }

    /// <summary>After a successful Begin, keep the window reachable (not bigger than the screen, title bar on screen).</summary>
    private static bool Guard(bool visible, ImGuiWindowFlags flags)
    {
        if (visible)
            UiScaler.KeepWindowOnScreen(flags);
        return visible;
    }

    /// <summary>After a docked window's Begin, let the layout read back what the player resized.</summary>
    private static bool Docked(bool visible, string title, ImGuiWindowFlags dock)
    {
        if (dock != ImGuiWindowFlags.None)
            DockLayout.Placed(title, dock);
        return visible;
    }

    public static void End()
    {
#if DEBUG
        LeaveBegin();
        if (DebugSuppressImGui)
            return;
#endif
        ImGui.End();
    }

#if DEBUG
    private static void ValidateBeginCall(string title)
    {
        if (_beginCount > 0)
        {
            throw new InvalidOperationException(
                $"Begin(\"{title}\") called while already inside window \"{_currentWindowTitle}\". " +
                "Must call End() before starting a new window.");
        }
        _beginCount++;
        _currentWindowTitle = title;
    }

    static void LeaveBegin()
    {
        if (_beginCount == 0)
        {
            throw new InvalidOperationException("End() called without a matching Begin()");
        }
        _beginCount--;
        if (_beginCount == 0)
        {
            _currentWindowTitle = "";
        }
    }

    /// <summary>The wrapper's nest count. For tests; does not open an ImGui window.</summary>
    internal static int DebugBeginCount => _beginCount;

    /// <summary>Enter the nest check without ImGui, matching a collapsed Begin that still must End.</summary>
    internal static void DebugEnterBegin(string title) => ValidateBeginCall(title);

    internal static void DebugLeaveEnd() => LeaveBegin();

    /// <summary>
    /// When true, Begin/End skip ImGui so tests can drive Scope through the wrapper state.
    /// </summary>
    internal static bool DebugSuppressImGui;

    /// <summary>The value Begin returns while DebugSuppressImGui is set (e.g. a collapsed window).</summary>
    internal static bool DebugBeginVisible = true;

    internal static void DebugReset()
    {
        _beginCount = 0;
        _currentWindowTitle = "";
        DebugSuppressImGui = false;
        DebugBeginVisible = true;
    }
#endif

    /// <summary>
    /// Prepends the calling class path and name to the provided title string when in debug mode.
    /// </summary>
    /// <param name="title">The original window title</param>
    /// <param name="callerFilePath">Automatically populated with caller's file path</param>
    /// <returns>Modified title string with class path in debug mode, original string in release mode</returns>
    private static string GetWindowTitle(string title, string callerFilePath)
    {
        if(string.IsNullOrEmpty(title))
            throw new NullReferenceException("Title cannot be null");

#if DEBUG
        if (!_cachedPrefixs.ContainsKey(callerFilePath))
        {
            // Get the full path and convert to project relative path
            string projectPath = GetProjectPath();
            string relativePath = "";

            if (!string.IsNullOrEmpty(projectPath) && callerFilePath.StartsWith(projectPath))
            {
                // Remove project path and leading slash to get relative path
                relativePath = callerFilePath.Substring(projectPath.Length).TrimStart('\\', '/');
                // Remove the file extension
                relativePath = Path.ChangeExtension(relativePath, null);
                _cachedPrefixs.TryAdd(callerFilePath, relativePath);
            }
            else
            {
                // Fallback to just filename if we can't get relative path
                string className = Path.GetFileNameWithoutExtension(callerFilePath);
                _cachedPrefixs.TryAdd(callerFilePath, className);
            }
        }

        return $"[{_cachedPrefixs[callerFilePath]}] {title}";
#else
        return title;
#endif
    }

    /// <summary>
    /// Attempts to find the project root directory by looking for the .csproj file
    /// </summary>
    private static string GetProjectPath()
    {
        try
        {
            string? currentDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            while (!string.IsNullOrEmpty(currentDirectory))
            {
                if (Directory.GetFiles(currentDirectory, "*.csproj").Length > 0)
                {
                    return currentDirectory;
                }
                currentDirectory = Path.GetDirectoryName(currentDirectory);
            }
        }
        catch
        {
            // Silently fail and let the calling method handle the empty result
        }
        return string.Empty;
    }
}
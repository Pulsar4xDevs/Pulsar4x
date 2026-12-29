using System;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Where the docked windows go. The window that holds a function sits in the function panel, right of the function
    /// bar and under the status strip; in wide mode it stretches over the map to the Navigator. The designers always open
    /// wide. The game log sits along the bottom. <see cref="Interface.Widgets.Window"/> asks <see cref="Place"/> before
    /// each Begin.
    /// </summary>
    internal static class DockLayout
    {
        internal const string LogTitle = "GameLog";

        static readonly string[] _panelTitles =
        {
            "Production", LaunchPanel.Title, "Mining & Survey", "Stock & Logistics", "Market", "People", "Power", "Defence", "Fleets and Ships", "Research", "Design", LedgerWindow.Title, GroundForcesWindow.Title,
        };

        /// <summary>Ship plotting tools: they open in the detail pane's place, wider, and the card waits under them.</summary>
        static readonly string[] _toolTitlePrefixes =
        {
            "Nav Control: ", "Change Orbit: ",
        };

        static readonly string[] _wideTitles =
        {
            "Ship Design", "Component Designer", "Missile Designer", "Colony Layout",
        };

        /// <summary>Space between the docked windows, the function bar, the status strip and the screen's edge.</summary>
        internal const float Gap = 4f;

        /// <summary>Gap between the status strip and the detail pane.</summary>
        internal const float DetailTopOffset = 4f;
        const float MinPanelWidth = 420f;

        /// <summary>The function panel covers the map up to the Navigator.</summary>
        internal static bool Wide;

        /// <summary>Screen x of the function bar's right edge, set by <see cref="FunctionBar"/> each frame.</summary>
        internal static float BarRight;

        /// <summary>The function panel's width out of wide mode; the player can drag its right edge.</summary>
        static float _panelWidth;

        static float Top
        {
            get
            {
                var work = ImGui.GetMainViewport();
                return Math.Max(work.WorkPos.Y, StatusStrip.Bottom);
            }
        }

        /// <summary>Screen x of the Navigator's left edge, however far it is slid out: the right edge of the map area.</summary>
        internal static float RightEdge
        {
            get
            {
                var work = ImGui.GetMainViewport();
                return work.WorkPos.X + work.WorkSize.X - Navigator.ShownWidth;
            }
        }

        internal static float LogWidth => Math.Min(ImGui.GetMainViewport().WorkSize.X, 1920f);

        static float LogHeight => Math.Max(160f, ImGui.GetMainViewport().WorkSize.Y * 0.24f);

        /// <summary>The y the docked windows stop at: the top of the log when it is open, else the bottom of the screen.</summary>
        internal static float Bottom
        {
            get
            {
                var work = ImGui.GetMainViewport();
                float bottom = work.WorkPos.Y + work.WorkSize.Y;
                return GameLogWindow.GetInstance().GetActive() ? bottom - LogHeight : bottom;
            }
        }

        /// <summary>
        /// For a docked window: sets its position and size for the coming Begin and returns the flags it needs.
        /// Anything else gets no change.
        /// </summary>
        internal static ImGuiWindowFlags Place(string title)
        {
            // Docked windows stay under the floating ones (Officer Comms, popups, the tutorial).
            const ImGuiWindowFlags docked = ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing;
            var work = ImGui.GetMainViewport();

            if (title == LogTitle)
            {
                // The full screen width, at most a 1080p screen's, centred on a wider screen.
                float height = LogHeight;
                float width = LogWidth;
                float x = work.WorkPos.X + (work.WorkSize.X - width) / 2;
                ImGui.SetNextWindowPos(new Vector2(x, work.WorkPos.Y + work.WorkSize.Y - height), ImGuiCond.Always);
                ImGui.SetNextWindowSize(new Vector2(width, height), ImGuiCond.Always);
                return docked | ImGuiWindowFlags.NoResize;
            }

            if (Array.Exists(_toolTitlePrefixes, p => title.StartsWith(p, StringComparison.Ordinal)))
            {
                float toolTop = Top + DetailTopOffset;
                float toolWidth = Math.Clamp(work.WorkSize.X * 0.3f, 520f, 860f);
                float maxHeight = Math.Max(120f, Bottom - toolTop - Gap);
                ImGui.SetNextWindowPos(new Vector2(RightEdge - toolWidth - Gap, toolTop), ImGuiCond.Always);
                ImGui.SetNextWindowSizeConstraints(new Vector2(toolWidth, 0), new Vector2(toolWidth, maxHeight));
                return docked;
            }

            bool wideOnly = Array.IndexOf(_wideTitles, title) >= 0 || DesignerIn(title);
            if (!wideOnly && Array.IndexOf(_panelTitles, title) < 0)
                return ImGuiWindowFlags.None;

            float left = Math.Max(work.WorkPos.X, BarRight) + Gap;
            float top = Top + Gap;
            float panelHeight = Math.Max(120f, Bottom - top - Gap);
            float wideWidth = Math.Max(MinPanelWidth, RightEdge - left - Gap);

            ImGui.SetNextWindowPos(new Vector2(left, top), ImGuiCond.Always);
            if (wideOnly)
                _wideOnlyFrame = ImGui.GetFrameCount();
            if (Wide || wideOnly)
            {
                ImGui.SetNextWindowSizeConstraints(new Vector2(wideWidth, panelHeight), new Vector2(wideWidth, panelHeight));
                ImGui.SetNextWindowSize(new Vector2(wideWidth, panelHeight), ImGuiCond.Always);
                return docked | ImGuiWindowFlags.NoResize;
            }

            if (_panelWidth <= 0)
                _panelWidth = Math.Clamp(wideWidth * 0.45f, MinPanelWidth, 900f);
            _panelWidth = Math.Clamp(_panelWidth, MinPanelWidth, wideWidth);
            ImGui.SetNextWindowSizeConstraints(new Vector2(MinPanelWidth, panelHeight), new Vector2(wideWidth, panelHeight));
            ImGui.SetNextWindowSize(new Vector2(_panelWidth, panelHeight), ImGuiCond.Always);
            return docked;
        }

        /// <summary>A window that sits in the function panel and can go wide or back (not one that is always wide).</summary>
        internal static bool IsPanel(string title)
            => Array.IndexOf(_panelTitles, title) >= 0 && !DesignerIn(title);

        /// <summary>A panel that shows a designer now.</summary>
        static bool DesignerIn(string title)
            => (title == DesignPanel.Title && DesignPanel.GetInstance().DesignerShown)
               || (title == GroundForcesWindow.Title && GroundForcesWindow.GetInstance().DesignerShown);

        static int _wideOnlyFrame = -10;

        /// <summary>A designer was drawn this frame or the last, over the map and the detail pane's place.</summary>
        internal static bool DesignerOpen => _wideOnlyFrame >= ImGui.GetFrameCount() - 1;

        /// <summary>A ship plotting tool is open in the detail pane's place.</summary>
        internal static bool ToolOpen
        {
            get
            {
                var ui = UniquePulsarGuiWindow._uiState;
                return (ui.WindowManager.TryGetUniqueWindow<NavWindow>(out var nav) && nav.GetActive())
                    || (ui.WindowManager.TryGetUniqueWindow<ChangeCurrentOrbitWindow>(out var orbit) && orbit.GetActive());
            }
        }

        /// <summary>After Begin: keep the width the player dragged the function panel to.</summary>
        internal static void Placed(string title, ImGuiWindowFlags dockFlags)
        {
            // Wide placements (wide mode, the wide-only windows, the Design panel with a designer open) and the log come with
            // NoResize: their width is not the panel width the player dragged.
            if (dockFlags == ImGuiWindowFlags.None || (dockFlags & ImGuiWindowFlags.NoResize) != 0
                || Array.Exists(_toolTitlePrefixes, p => title.StartsWith(p, StringComparison.Ordinal)))
                return;
            _panelWidth = ImGui.GetWindowWidth();
        }
    }
}

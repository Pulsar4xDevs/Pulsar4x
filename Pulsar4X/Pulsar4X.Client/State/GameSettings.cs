using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SDL3;

namespace Pulsar4X.Client
{
    public class GameSettings
    {
        public static string SettingsFileName = "game-settings.json";

        /// <summary>
        /// True for a developer autotest run: its changes (the tutorial switched off, filters set) are for the run only and never
        /// reach the player's settings file on exit.
        /// </summary>
        public static bool SaveDisabled { get; set; }

        // Display Settings
        public int WindowWidth { get; set; } = -1;
        public int WindowHeight { get; set; } = -1;
        public DisplayModeType DisplayMode { get; set; } = DisplayModeType.Windowed;
        public bool VSync { get; set; } = true;

        // Audio Settings
        public float MasterVolume { get; set; } = 1.0f;
        public float MusicVolume { get; set; } = 0.8f;
        public float SoundEffectsVolume { get; set; } = 0.9f;
        public bool AudioEnabled { get; set; } = true;

        // UI Settings
        public float UIScale { get; set; } = 1.0f;
        /// <summary>Default ImGui UI font. See <see cref="UiScale.UiFontMode"/>.</summary>
        public UiScale.UiFontMode UIFont { get; set; } = UiScale.UiFontMode.ProggyClean;

        public bool ShowTooltips { get; set; } = true;

        /// <summary>The function bar down the left edge slid in to its icons (true) or out with its labels.</summary>
        public bool FunctionBarCollapsed { get; set; } = false;

        /// <summary>The Navigator at the right edge slid in to its icons (true) or out with its list.</summary>
        public bool NavigatorCollapsed { get; set; } = false;
        public bool ShowFPS { get; set; } = false;

        /// <summary>Officer comms tutorial: offered at the start of a new game when on. Turning it off ends a running tutorial.</summary>
        public bool ShowTutorial { get; set; } = true;

        /// <summary>
        /// Power widget inner-ring style: the v5 cyan headroom ring, or the two half-rings
        /// scaled by time to full or empty. Clicking the widget toggles this.
        /// See <see cref="Interface.Widgets.PowerRingStyle"/>.
        /// </summary>
        public Interface.Widgets.PowerRingStyle PowerRingStyle { get; set; } = Interface.Widgets.PowerRingStyle.Headroom;
        /// <summary>Retired: replaced by <see cref="TimeStyle"/>. Still read so old settings files load; not used.</summary>
        public bool EuropeClock { get; set; } = false;

        /// <summary>How game dates are shown (default "15 Nov 2026"). See <see cref="DateDisplay"/>.</summary>
        public DateStyle DateStyle { get; set; } = DateStyle.DayMonthName;

        /// <summary>How game times are shown (default 24-hour). See <see cref="DateDisplay"/>.</summary>
        public TimeStyle TimeStyle { get; set; } = TimeStyle.TwentyFourHour;

        /// <summary>The game log's filters; the window works on this instance. Hidden categories and search are saved, the entity is not.</summary>
        public LogFilter GameLogFilter { get; set; } = new();

        /// <summary>The Log tab's filters, shared by every ship, fleet and colony log; the tab works on this instance.</summary>
        public LogFilter ShipLogFilter { get; set; } = new();

        /// <summary>Hit Replay viewer: what the camera does when a combined replay moves on to its next hit (Free, Follow target or Auto-frame each hit).</summary>
        public ReplayCameraMode ReplayCameraMode { get; set; } = ReplayCameraMode.Free;

        /// <summary>Hit Replay viewer: real seconds a camera move between hits takes (eased); 0 cuts.</summary>
        public float ReplayCameraTransitionS { get; set; } = 0.75f;

        /// <summary>Hit Replay viewer: real seconds one hit of a frame replay plays in, on screen and in a video; 0 keeps 0.6 s per engine frame.</summary>
        public float ReplayHitSeconds { get; set; } = 4f;

        /// <summary>System map: tilt the camera smoothly as it zooms in close (a view effect only; see <c>Camera.TiltRad</c>). Off keeps
        /// the map straight top-down at every zoom.</summary>
        public bool MapAutoTilt { get; set; } = true;

        /// <summary>System map: draw a known body (Sol's) with its premade picture when the data gives one and the file is there.
        /// Off draws every body with the generated surface.</summary>
        public bool MapPhotoTextures { get; set; } = true;

        /// <summary>
        /// Shows the multiplayer parts of the client, which are still experimental: hosting and joining, the Host Console, the cards
        /// of running servers and their browser UI, the multiplayer scenarios and hosting options of a new game, and the autosave
        /// that came with them. Off leaves the single-player client, and local games do not autosave.
        /// </summary>
        public bool ShowMultiplayer { get; set; } = false;

        // Input Settings
        public bool MouseInvertY { get; set; } = false;
        public float MouseSensitivity { get; set; } = 1.0f;

        // Available display modes
        public enum DisplayModeType
        {
            Windowed,
            Fullscreen,
            BorderlessFullscreen
        }

        // Available display modes
        public static readonly SDL.DisplayMode[] DisplayModes = Utils.GetDisplayModes().ToArray();

        public void Save()
        {
            if (SaveDisabled)
                return;
            try
            {
                string? appDataPath = PulsarMainWindow.GetAppDataPath();
                if (string.IsNullOrEmpty(appDataPath))
                    return;

                string settingsPath = Path.Combine(appDataPath, SettingsFileName);
                string json = JsonConvert.SerializeObject(this, Formatting.Indented);
                File.WriteAllText(settingsPath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to save game settings: {ex.Message}");
            }
        }

        public static GameSettings Load()
        {
            try
            {
                string? appDataPath = PulsarMainWindow.GetAppDataPath();
                if (string.IsNullOrEmpty(appDataPath))
                    return new GameSettings();

                string settingsPath = Path.Combine(appDataPath, SettingsFileName);
                if (!File.Exists(settingsPath))
                    return new GameSettings();

                string json = File.ReadAllText(settingsPath);

                var settings = JsonConvert.DeserializeObject<GameSettings>(json) ?? new GameSettings();

                settings.UIFont = UiScale.SanitizeFont(settings.UIFont);
                settings.ApplyDateDisplay();
                // A hand-edited file may null these; the log windows expect a filter with a search string.
                settings.GameLogFilter ??= new LogFilter();
                settings.GameLogFilter.Search ??= "";
                settings.ShipLogFilter ??= new LogFilter();
                settings.ShipLogFilter.Search ??= "";

                return settings;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to load game settings: {ex.Message}");
                return new GameSettings();
            }
        }

        public void ApplyDisplaySettings(SDL3Window window)
        {
            try
            {
                // Apply display mode
                SDL.SetWindowFullscreen(window.Window, DisplayMode == DisplayModeType.Fullscreen);
                if (DisplayMode == DisplayModeType.Windowed)
                {
                    SDL.SetWindowBordered(window.Window, true);

                    if (WindowWidth > 0 && WindowHeight > 0)
                        window.Size = new (WindowWidth, WindowHeight);
                }
                else if (DisplayMode == DisplayModeType.BorderlessFullscreen)
                {
                    SDL.SetWindowBordered(window.Window, false);

                    // This won't work with wayland: https://wiki.libsdl.org/SDL3/README-wayland
                    // Get desktop resolution for borderless fullscreen
                    var mode = SDL.GetCurrentDisplayMode(SDL.GetPrimaryDisplay());
                    if (mode != null)
                    {
                        window.Size = new (mode.Value.W, mode.Value.H);
                        SDL.SetWindowPosition(window.Window, 0, 0);
                    }
                }

                // Apply VSync
                SDL.SetRenderVSync(window.Renderer, VSync ? 1 : 0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Failed to apply display settings: {ex.Message}");
            }
        }

        /// <summary>Points the shared <see cref="DateDisplay"/> formatter at these settings.</summary>
        public void ApplyDateDisplay()
        {
            DateDisplay.Date = Enum.IsDefined(typeof(DateStyle), DateStyle) ? DateStyle : DateStyle.DayMonthName;
            DateDisplay.Time = Enum.IsDefined(typeof(TimeStyle), TimeStyle) ? TimeStyle : TimeStyle.TwentyFourHour;
        }

        // Format strings for callers that need one; display code should call DateDisplay directly.
        public string GetTimeFormat() => DateDisplay.TimeFormat(TimeStyle, seconds: true);
        public string GetDateFormat() => DateDisplay.DateFormat(DateStyle);
        public string GetDateTimeFormat() => GetDateFormat() + " " + GetTimeFormat();
    }

    /// <summary>What the Hit Replay viewer's camera does when a combined replay moves on to its next hit or segment.</summary>
    public enum ReplayCameraMode
    {
        /// <summary>The camera stays where the player left it.</summary>
        Free,
        /// <summary>The camera moves with the hit, keeping the player's angles, zoom and offset from it.</summary>
        FollowTarget,
        /// <summary>The camera moves to frame each new hit.</summary>
        AutoFrame,
    }
}

#if TRACE
#define DEBUG
#endif

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Diagnostics;
using ImGuiNET;
using SDL3;
using Microsoft.Extensions.Configuration;
using Pulsar4X.Client.Interface.Themes;
using Pulsar4X.Client.Feedback;
using Newtonsoft.Json;
using System.Collections.Generic;

namespace Pulsar4X.Client
{
    public enum MouseButtons
    {
        Primary,
        Alt,
        Middle
    }

    public class PulsarMainWindow : SDL3Window
    {
        public const string PreferencesFile = "preferences.ini";
        public const string UserOrbitSettingsFile = "orbit-settings.json";
        public const string SavesPath = "Saves";
        public static string ModsPath = "Mods";
        public static string ResourcesPath = "Resources";
        private readonly GlobalUIState _state;
        private ITheme _theme = null!;
        // Sound: closed (silent, no-op) when there is no audio device. See docs/design/audio.md.
        private readonly Audio.AudioManager _audio;
        private readonly Audio.ThrusterAudio _thrusterAudio;
        private readonly Audio.AnimationAudio _animationAudio;

        /// <summary>The UI state, exposed so the composition root can register its dev tools.</summary>
        internal GlobalUIState State => _state;

        float mouseX;
        float mouseY;

        int _debugSDLFontHeight;

        ulong _fpsFrames = 0;
        ulong _fpsLastMeasurementTime = 0;
        float _fpsLastMeasurement = 0;
        float _fpsTextValue;
        string? _fpsText;
        string[]? _debugVersionLines;

        /// <summary>Debug overlay text rendered to a texture, kept until its line's text changes.</summary>
        record struct CachedText(string Text, IntPtr Texture, int Width, int Height);
        static readonly Dictionary<int, CachedText> s_debugTextCache = new();

        public PulsarMainWindow(string[] args)
            : base(AppName)
        {
            _state = new GlobalUIState(this);
            _state.GalacticMap = new GalacticMapRender(this, _state);
            _audio = Audio.AudioManager.TryOpen();
            _state.AudioDeviceOpen = _audio.IsOpen;
            _thrusterAudio = new Audio.ThrusterAudio(_audio);
            _animationAudio = new Audio.AnimationAudio(_audio);

            try
            {
                string? appDataDirectory = GetAppDataPath();

                if(string.IsNullOrEmpty(appDataDirectory)) throw new NullReferenceException("App data directory cannot be null");

                // Set the deafault mods path
                ModsPath = Path.Combine(appDataDirectory, ModsPath);

                // Set the default resources path
                {
                    var exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                    var exeDiretory = Path.GetDirectoryName(exePath);

                    if(string.IsNullOrEmpty(exeDiretory)) throw new NullReferenceException("exe path cannot be null");

                    ResourcesPath = Path.Combine(exeDiretory, ResourcesPath);
                }

                // Parse optional command line arguments
                ParseCommandLineArguments(args);

                // Create directories we need if they don't exist
                TryCreateDirectory(appDataDirectory, SavesPath);
                TryCreateDirectory(appDataDirectory, ModsPath);

                // Make sure the base game mod is copied over to the mod directory
                // string sourceData = "Data";
                // string modsDirectory = Path.Combine(appDataDirectory, ModsPath);
                // DeleteThenCopyToDirectory(sourceData, modsDirectory);

                // Load the available mods

                // Read and apply any window preferences
                LoadPreferences();

                // Apply game settings (resolution, display mode, etc.) - this should override old preferences
                _state.GameSettings.ApplyDisplaySettings(this);

                // Apply any saved user orbit settings
                LoadUserOrbitSettings();

                PopulateStyles();

                // Apply UI scaling once the theme is in place: the unscaled style is saved, then scaled from that copy.
                UiScaler.Initialize(this.Renderer);
                UiScaler.CaptureBaseStyle();
                UiScaler.Apply(_state.GameSettings.UIScale, _state.GameSettings.UIFont);

            }
            catch(Exception e)
            {
                Console.WriteLine($"Error setting up game data: {e.Message}");
                Trace.WriteLine($"Error setting up game data: {e}");
            }

            _debugSDLFontHeight = SDL3.TTF.GetFontHeight(Styles.SDLDefaultFont);
        }

        private void PopulateStyles()
        {
            // Map labels still use ProggyClean through SDL_ttf (SetFontSize already rebakes at the scaled size).
            // Both ImGui default fonts are loaded into the atlas; UiScaler switches io.FontDefault before NewFrame.
            // DejaVu special glyphs are merged into each. https://github.com/ocornut/imgui/blob/master/docs/FONTS.md
            var defaultFont = "ProggyClean.ttf";
            var defaultFontPath = Path.Combine(ResourcesPath, defaultFont);
            const string dejaVuGlyphs = "ΩωΝνΔδθΘϖ⚙⚖⚡•️";

            Trace.WriteLine("loading font: " + defaultFontPath);
            if (!File.Exists(defaultFontPath))
                Trace.WriteLine("WARNING: font file does not exist: " + defaultFontPath);
            Styles.SDLDefaultFont = SDL3.TTF.OpenFont(defaultFontPath, 16f); // FIXME: set this and imgui font to same size. 13f looks terrible.
            if (Styles.SDLDefaultFont == IntPtr.Zero)
                Trace.WriteLine("WARNING: TTF.OpenFont failed: " + SDL.GetError());
            Styles.SDLLabelFont = SDL3.TTF.OpenFont(defaultFontPath, UiScale.BaseLabelPx);
            if (Styles.SDLLabelFont == IntPtr.Zero)
                Trace.WriteLine("WARNING: TTF.OpenFont (label font) failed: " + SDL.GetError());

            Styles.PixelFont = PlatformBackend.LoadDefaultBitmapFont(UiScale.BaseFontPx);
            PlatformBackend.LoadFont(ResourcesPath, "DejaVuSans.ttf", 13f, dejaVuGlyphs, true);
            Styles.VectorFont = PlatformBackend.LoadDefaultVectorFont(UiScale.BaseFontPx);
            PlatformBackend.LoadFont(ResourcesPath, "DejaVuSans.ttf", 13f, dejaVuGlyphs, true);
            Styles.DefaultFont = Styles.PixelFont;

            Styles.MonospaceFont = PlatformBackend.LoadFont(ResourcesPath, "JetBrainsMono-Regular.ttf", 14f);
            Styles.MediumFont = PlatformBackend.LoadFont(ResourcesPath, "Roboto-Medium.ttf", 14f);

            // Theme
            Styles.Theme = _theme;
            _theme.Apply();
            // One corner style across themes: windows round like the function bar and the kit cards inside them.
            ImGui.GetStyle().WindowRounding = Interface.Widgets.Kit.WindowRounding;
        }

        internal event EventHandler<SDL.Event>? MouseMoveOccured;
        internal event EventHandler<SDL.Event>? MouseButtonDownOccured;
        internal event EventHandler<SDL.Event>? MouseButtonUpOccured;
        internal event EventHandler<SDL.Event>? MouseWheelOccured;

        public override void HandleEvent(SDL.Event e)
        {
            if (e.Type == (uint)SDL.EventType.KeyUp
                && e.Key.Key == SDL.Keycode.F8
                && !ImGui.GetIO().WantTextInput)
            {
                FeedbackWindow.GetInstance().RequestOpenInGame();
                return;
            }

            // The hotkeys open the menu on Escape's release, so the feedback screenshot preview takes that same event.
            if (e.Type == (uint)SDL.EventType.KeyUp
                && e.Key.Key == SDL.Keycode.Escape
                && FeedbackWindow.TryClosePreview())
                return;

            (float mX, float mY, SDL.MouseButtonFlags mouseFlags) = GetMouseState();

            if (mX != mouseX || mY != mouseY)
                MouseMoveOccured?.Invoke(this, e);

            mouseX = mX;
            mouseY = mY;

            if(!_state.IsGameLoaded)
            {
                var compare = 0;
#if DEBUG
                // Debug builds have the git hash displayed in the bottom left corner
                compare = 1;
#endif
                // Settings is a single window with no child windows, so its rendered count matches the fallback below.
                // Keep the title screen closed until Settings closes and brings it back itself.
                bool settingsOpen = _state.WindowManager.TryGetUniqueWindow<SettingsWindow>(out var settingsWindow) && settingsWindow.GetActive();

                // Open the main menu if no other windows are open
                if(!settingsOpen && ImGui.GetIO().MetricsRenderWindows == compare)
                    MainMenuItems.GetInstance().SetActive(true);
                return;
            }

            if (!PlatformBackend.WantsMouseCapture())
            {
                switch (e.Type)
                {
                    case (uint)SDL.EventType.MouseButtonDown:
                        MouseButtonDownOccured?.Invoke(this, e);
                        break;
                    case (uint)SDL.EventType.MouseButtonUp:
                        MouseButtonUpOccured?.Invoke(this, e);
                        break;
                    case (uint)SDL.EventType.MouseWheel:
                        MouseWheelOccured?.Invoke(this, e);
                        break;
                }
            }

            // The top of the hotkey stack should list for hotkeys
            _state.HotKeys.Peek().HandleEvent(e);
        }

        public override void PollEvents()
        {
            base.PollEvents();
            if (!IsAlive && FeedbackWindow.TryHoldQuit())
                IsAlive = true;
        }

        /// <summary>
        /// The host's dev autotest (<c>--dev-autotest</c>), null otherwise: <see cref="DevAutotestUpdate"/> runs at the start of each
        /// frame's update, <see cref="DevAutotestBeforePresent"/> with the renderer once the frame is drawn (for screenshots).
        /// </summary>
        internal Action? DevAutotestUpdate;
        internal Action<IntPtr>? DevAutotestBeforePresent;

        protected override void OnBeforePresent()
        {
            FeedbackWindow.CaptureIfPending(Renderer);
            DevAutotestBeforePresent?.Invoke(Renderer);
        }

        public override void Update()
        {
            // One drawn game time for the whole frame (update, map and UI), so the pinned camera and what it is pinned to agree.
            Rendering.MapDisplayClock.Shared.BeginFrame();
            base.Update();
            DevAutotestUpdate?.Invoke();
            // Apply a scale or UI-font change from Settings here, before ImGui.NewFrame,
            // so the font atlas is not rebuilt mid-draw.
            UiScaler.Apply(_state.GameSettings.UIScale, _state.GameSettings.UIFont);
            _state.Update();
            _thrusterAudio.Update(_state);
            _animationAudio.Update(_state);
        }

        public override void Render()
        {
            base.Render();

            // Render the game
            _state.GalacticMap?.Draw();

            // Render the UI
            RenderUI();

            // If in DEBUG render the build version in the corner of the screen.
            // This file #defines DEBUG when TRACE is set, so Release builds show it too.
#if DEBUG
            // These never change, and GetDisplayVersion reads assembly attributes: build them once.
            _debugVersionLines ??= new[]
            {
                "Version: " + AssemblyInfo.GetDisplayVersion(),
                "ImGui version: " + ImGui.GetVersion(),
                "SDL version: " + SDL.GetRevision(),
            };
            for (int i = 0; i < _debugVersionLines.Length; i++)
                RenderDebugText(this.Renderer, _debugVersionLines[i], 50 + _debugSDLFontHeight * i);
#endif

            // Show FPS counter if enabled
            if (_state.GameSettings.ShowFPS)
            {
                _fpsFrames += 1;

                var currentTime = SDL.GetTicks();
                var elapsedTime = currentTime - _fpsLastMeasurementTime;

                if (elapsedTime >= 1000)
                {
                    _fpsLastMeasurement = _fpsFrames / (elapsedTime / 1000f);
                    _fpsFrames = 0;
                    _fpsLastMeasurementTime = currentTime;
                }

                if (_fpsText == null || _fpsTextValue != _fpsLastMeasurement)
                {
                    _fpsTextValue = _fpsLastMeasurement;
                    _fpsText = "FPS: " + _fpsLastMeasurement.ToString();
                }
                var fps = _fpsText;
                RenderDebugText(this.Renderer, fps, 50 + _debugSDLFontHeight * 4);
            }
        }

        /// <summary>
        /// Render the UI
        /// </summary>
        public void RenderUI()
        {
            // ImGui helper windows
            if (_state.ShowMetrixWindow)
                ImGui.ShowMetricsWindow(ref _state.ShowMetrixWindow);

            if (_state.ShowDemoWindow)
            {
                ImGui.ShowDemoWindow();
                ImGui.ShowUserGuide();
            }

            // Render name icons
            _state.GalacticMap?.DrawNameIcons();

            // Render any windows that have registered themselves
            _state.WindowManager.RenderActiveWindows();
            TrafficFollowBar.Display(_state);
            _state.DisplayMapContextMenu();
            FeedbackWindow.GetInstance().DrawOverlay();
            Pulsar4X.Client.Interface.AutosaveFailedNotice.DrawOverlay(_state.Lifecycle);
            DisplaySimulationFault();

            // Render the maneuver node panel overlay (if active)
            _state.DisplayManeuverNodePanel();

            // Over everything while a game is built or read.
            LoadingScreen.Draw(_state);
        }

        private void DisplaySimulationFault()
        {
            var report = _state.SimulationFaultReport;
            if (string.IsNullOrEmpty(report))
                return;

            const string popup = "Simulation stopped";
            ImGui.SetNextWindowSize(new Vector2(640, 420), ImGuiCond.Appearing);
            if (!ImGui.IsPopupOpen(popup))
                ImGui.OpenPopup(popup);
            if (!ImGui.BeginPopupModal(popup))
                return;

            ImGui.TextWrapped("The simulation hit an error and the clock stopped.");
            if (ImGui.BeginChild("fault-text", new Vector2(0, 300), ImGuiChildFlags.Borders))
                ImGui.TextWrapped(report);
            ImGui.EndChild();
            if (ImGui.Button("Ok"))
            {
                _state.SimulationFaultReport = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        public override void Exit()
        {
            // save the user orbit settings on exit
            SaveOrbitSettings();

            // save the game settings on exit
            _state.GameSettings.Save();

            _audio.Dispose();

            ClearDebugTextCache();

            // Cleanup SDL TTF
            SDL3.TTF.CloseFont(Styles.SDLDefaultFont);
            if (Styles.SDLLabelFont != IntPtr.Zero)
                SDL3.TTF.CloseFont(Styles.SDLLabelFont);
        }

        /// <summary>
        /// If the given path & name don't exist create it
        /// </summary>
        /// <param name="path">A path to where to create the given name folder</param>
        /// <param name="name">The name of the folder to create</param>
        private void TryCreateDirectory(string path, string name)
        {
            string directory = Path.Combine(path, name);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        /// <summary>
        /// Parse command line arguments to setup the data and
        /// resource paths
        /// </summary>
        /// <param name="args"></param>
        private void ParseCommandLineArguments(string[] args)
        {
            for(int i = 0; i < args.Length; i++)
            {
                switch(args[i].ToLower())
                {
                    case "--data":
                    case "-d":
                        if(i + 1 < args.Length)
                        {
                            Console.WriteLine($"Using {args[i].ToLower()} = {ModsPath}");
                            ModsPath = args[i + 1];
                            i++;
                        }
                        break;
                    case "--resources":
                    case "-r":
                        if(i + 1 < args.Length)
                        {
                            Console.WriteLine($"Using {args[i].ToLower()} = {ResourcesPath}");
                            ResourcesPath = args[i + 1];
                            i++;
                        }
                        break;
                }
            }
        }

        /// <summary>
        /// Load the players preferences
        /// </summary>
        private void LoadPreferences()
        {
            string? appDataDirectory = GetAppDataPath();

            // If the app data path is bad here, just return its only the preferences
            if(string.IsNullOrEmpty(appDataDirectory)) return;

            string preferencesPath = Path.Combine(appDataDirectory, PreferencesFile);
            if(!File.Exists(preferencesPath))
            {
                File.Create(preferencesPath).Close();
            }

            IConfiguration preferences = new ConfigurationBuilder().AddIniFile(preferencesPath).Build();
            IConfigurationSection windowSection = preferences.GetSection("Window Settings");
            string? xPosition = windowSection["X"];
            string? yPosition = windowSection["Y"];
            string? width = windowSection["Width"];
            string? height = windowSection["Height"];
            string? maximized = windowSection["Maximized"];
            string? themeEnabled = windowSection["Theme"];

            if(xPosition != null) X = int.Parse(xPosition);
            if(yPosition != null) Y = int.Parse(yPosition);
            if(width != null) Width = int.Parse(width);
            if(height != null) Height = int.Parse(height);

            // if maximized is set to true it will override the other preferences
            if(maximized != null)
            {
                if(bool.Parse(maximized))
                    Maximize();
            }

            // TODO: more themes
            switch (themeEnabled)
            {
                case null:
                case "Default":
                    _theme = new DefaultTheme();
                    break;
                case "Futuristic":
                    _theme = new FuturisticTheme();
                    break;
                default:
                    Trace.WriteLine("WARNING: Unrecognized theme '" + themeEnabled + "', falling back to default");
                    _theme = new DefaultTheme();
                    break;
            }
        }

        /// <summary>
        /// Load the UserOrbitSettingsFile
        /// </summary>
        private void LoadUserOrbitSettings()
        {
            string? appDataDirectory = GetAppDataPath();

            if(string.IsNullOrEmpty(appDataDirectory))
                return;

            // Give up if the file doesn't exist
            string filePath = Path.Combine(appDataDirectory, UserOrbitSettingsFile);
            if(!File.Exists(filePath))
                return;

            string text = File.ReadAllText(filePath);
            var result = JsonConvert.DeserializeObject<List<List<UserOrbitSettings>>>(text);

            if(result != null)
            {
                UserOrbitSettings.ApplyMissingIconSizes(result);
                _state.UserOrbitSettingsMtx = result;
            }
        }

        public void SaveOrbitSettings()
        {
            string? appDataDirectory = GetAppDataPath();
            if(appDataDirectory == null)
                return;

            string filePath = Path.Combine(appDataDirectory, UserOrbitSettingsFile);
            string output = JsonConvert.SerializeObject(_state.UserOrbitSettingsMtx);

            File.WriteAllText(filePath, output);
        }

        /// <summary>
        /// Deletes the contents of the destination directory and then copies the
        /// contents of the source directory to the destination directory.
        /// </summary>
        /// <param name="sourceDir">The directory to copy from</param>
        /// <param name="destinationDir">The directory to delete and then receive a copy of the source directory</param>
        public static void DeleteThenCopyToDirectory(string sourceDir, string destinationDir)
        {
            // Check if destination exists, if so delete it and all its contents
            if (Directory.Exists(destinationDir))
            {
                Directory.Delete(destinationDir, recursive: true);
            }

            // Create the destination directory fresh
            Directory.CreateDirectory(destinationDir);

            // Get all files and copy them
            foreach (string filePath in Directory.GetFiles(sourceDir))
            {
                string fileName = Path.GetFileName(filePath);
                string destFile = Path.Combine(destinationDir, fileName);
                File.Copy(filePath, destFile, true);
            }

            // Recursively copy all subdirectories
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string subDirName = Path.GetFileName(subDir);
                string destSubDir = Path.Combine(destinationDir, subDirName);
                DeleteThenCopyToDirectory(subDir, destSubDir);
            }
        }

        /// <summary>
        /// Draws a line of SDL_ttf text at (5, y). The texture is cached per line (keyed by y) and
        /// only re-rendered when that line's text changes, instead of a surface and texture each frame.
        /// </summary>
        private static void RenderDebugText(IntPtr renderer, string text, int y)
        {
            if (renderer == IntPtr.Zero)
                return;

            if (!s_debugTextCache.TryGetValue(y, out var cached) || cached.Text != text)
            {
                if (cached.Texture != IntPtr.Zero)
                {
                    Rendering.SdlTextureTracker.TrackDestroy(cached.Texture);
                    SDL.DestroyTexture(cached.Texture);
                }
                s_debugTextCache.Remove(y);

                SDL.Color white = new () {
                    R = 255,
                    G = 255,
                    B = 255,
                    A = 255
                };

                IntPtr surface = SDL3.TTF.RenderTextSolid(
                        Styles.SDLDefaultFont,
                        text,
                        0,
                        white);
                Rendering.SdlTextureTracker.TrackSurfaceCreate(surface, "DebugText");

                if (surface == IntPtr.Zero) {
                    Trace.WriteLine("RenderDebugText: failed to create surface");
                    return;
                }

                IntPtr texture = SDL.CreateTextureFromSurface(renderer, surface);
                Rendering.SdlTextureTracker.TrackCreate(texture, "DebugText");
                Rendering.SdlTextureTracker.TrackSurfaceDestroy(surface);
                SDL.DestroySurface(surface);

                if (texture == IntPtr.Zero) {
                    Trace.WriteLine("RenderDebugText: failed to create texture from surface");
                    return;
                }

                SDL3.TTF.GetStringSize(Styles.SDLDefaultFont, text, 0, out int w, out int h);
                cached = new CachedText(text, texture, w, h);
                s_debugTextCache[y] = cached;
            }

            SDL.FRect frect = new () {
                X = 5,
                Y = y,
                W = cached.Width,
                H = cached.Height
            };

            SDL.RenderTexture(renderer, cached.Texture, IntPtr.Zero, in frect);
        }

        private static void ClearDebugTextCache()
        {
            foreach (var cached in s_debugTextCache.Values)
                if (cached.Texture != IntPtr.Zero)
                {
                    Rendering.SdlTextureTracker.TrackDestroy(cached.Texture);
                    SDL.DestroyTexture(cached.Texture);
                }
            s_debugTextCache.Clear();
        }
    }
}

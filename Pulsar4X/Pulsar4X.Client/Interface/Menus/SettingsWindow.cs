using ImGuiNET;
using Pulsar4X.Api;
using System.Collections.Generic;
using System.Linq;
using System;
using Newtonsoft.Json;
using Vector3 = System.Numerics.Vector3;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Interface.Menus;

namespace Pulsar4X.Client
{
    public class SettingsWindow : UniquePulsarGuiWindow<SettingsWindow>
    {
        ImGuiTreeNodeFlags _xpanderFlags = ImGuiTreeNodeFlags.CollapsingHeader;
        List<List<UserOrbitSettings>> _userOrbitSettingsMtx;
        //UserOrbitSettings _userOrbitSettings;
        private bool _showSizesDemo = false;
        /// <summary>The running or last damage auto-tune (off the UI thread), and whether its result was applied.</summary>
        private System.Threading.Tasks.Task<string>? _damageAutoTune;
        private bool _damageAutoTuneApplied;
        private bool _showNavigatorWindow = true;
        private GameLogWindow _logWindow;
        private int _currentResolutionIndex = 0;
        private bool _selectMapTab = false;
        private readonly SettingsAutoSave _autoSave;

        /// <summary>Opened from the title screen: the title screen comes back when this closes, unless a game is loaded by then.</summary>
        private bool _returnToTitle;

        internal void OpenFromTitle()
        {
            _returnToTitle = true;
            SetActive(true);
        }

        internal void OpenOnMapTab()
        {
            _selectMapTab = true;
            SetActive(true);
        }

        private SettingsWindow()
        {
            _userOrbitSettingsMtx = _uiState.UserOrbitSettingsMtx;

            _flags = ImGuiWindowFlags.AlwaysAutoResize;
            _logWindow = GameLogWindow.GetInstance();

            var settings = _uiState.GameSettings;

            if (settings != null)
            {
                var curRes = Array.FindIndex(
                        GameSettings.DisplayModes,
                        r => r.W == settings.WindowWidth && r.H == settings.WindowHeight);
                if (curRes >= 0)
                    _currentResolutionIndex = curRes + 1;
            }
            _autoSave = new SettingsAutoSave(Snapshot());
        }

        /// <summary>Everything <see cref="SaveSettings"/> writes, as text, to see whether a control changed any of it.</summary>
        private static string Snapshot()
            => JsonConvert.SerializeObject(_uiState.GameSettings) + JsonConvert.SerializeObject(_uiState.UserOrbitSettingsMtx);

        internal static SettingsWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<SettingsWindow>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new SettingsWindow());
        }

        internal override void Display()
        {
            if (IsActive)
            {
                System.Numerics.Vector2 size = new System.Numerics.Vector2(600, 700);
                System.Numerics.Vector2 pos = new System.Numerics.Vector2(
                        _uiState.ViewPort.Size.Width / 2 - size.X / 2,
                        _uiState.ViewPort.Size.Height / 2 - size.Y / 2);

                ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
                ImGui.SetNextWindowPos(pos, ImGuiCond.Appearing);

                using (var w = Window.Scope("Game Settings", ref IsActive, _flags))
                {
                    if (w.Visible)
                    {
                        if (ImGui.BeginTabBar("SettingsTabs"))
                        {
                            if (ImGui.BeginTabItem("Display & Interface"))
                            {
                                DisplayVideoSettings();
                                ImGui.Spacing();
                                DisplayInterfaceSettings();
                                ImGui.EndTabItem();
                            }

                            var mapFlags = _selectMapTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                            if (TabItem.Begin("Map", mapFlags))
                            {
                                DisplayMapSettings();
                                ImGui.EndTabItem();
                            }
                            _selectMapTab = false;

                            if (_uiState.IsGameLoaded && ImGui.BeginTabItem("Game"))
                            {
                                DisplayGameSettings();
                                ImGui.EndTabItem();
                            }

                            if (ImGui.BeginTabItem("Audio"))
                            {
                                DisplayAudioSettings();
                                ImGui.EndTabItem();
                            }

                            if (ImGui.BeginTabItem("Debug"))
                            {
                                DisplayDebugSettings();
                                ImGui.EndTabItem();
                            }

                            ImGui.EndTabBar();
                        }

                        ImGui.Separator();
                    
                        if (ImGui.Button("Apply Settings"))
                        {
                            ApplySettings();
                        }
                    
                        ImGui.SameLine();
                    
                        if (ImGui.Button("Save Settings"))
                        {
                            SaveSettings();
                        }
                    
                        ImGui.SameLine();
                    
                        if (ImGui.Button("Reset to Defaults"))
                        {
                            ResetToDefaults();
                        }
                
                    }
                }
            }

            if (!IsActive && _returnToTitle)
            {
                _returnToTitle = false;
                if (!_uiState.IsGameLoaded)
                    MainMenuItems.GetInstance().SetActive(true);
            }

            // Also when the window was just closed with a control still held. A dev autotest saves nothing.
            if (_autoSave.ShouldSave(IsActive && ImGui.IsAnyItemActive(), Snapshot) && !GameSettings.SaveDisabled)
                SaveSettings();
        }

        private void DisplayVideoSettings()
        {
            ImGui.Text("Display Settings");
            ImGui.Separator();

            var settings = _uiState.GameSettings;
            
            // Debug info
            var currentWindowSize = _uiState.ViewPort.Size;
            ImGui.TextUnformatted($"Current Window Size: {(int)currentWindowSize.Width}x{(int)currentWindowSize.Height}");
            ImGui.TextUnformatted("GameSettings Size: " + ((settings.WindowWidth > 0 && settings.WindowHeight > 0) ?
                        $"{settings.WindowWidth}x{settings.WindowHeight}" :
                        "Automatic"));
            ImGui.Separator();
            
            // Display Mode
            ImGui.Text("Display Mode:");
            int displayModeIndex = (int)settings.DisplayMode;
            string[] displayModes = { "Windowed", "Fullscreen", "Borderless Fullscreen" };
            if (ImGui.Combo("##DisplayMode", ref displayModeIndex, displayModes, displayModes.Length))
            {
                settings.DisplayMode = (Pulsar4X.Client.GameSettings.DisplayModeType)displayModeIndex;
            }

            // Resolution
            string[] autoStr = { "Automatic" };
            var dispModesStr = GameSettings.DisplayModes.Select(r => $"{r.W}x{r.H}");
            var resolutionStr = autoStr.Union(dispModesStr).ToArray();

            var isWindowed = displayModeIndex == (int)GameSettings.DisplayModeType.Windowed;
            if (!isWindowed)
                ImGui.BeginDisabled();

            ImGui.Text("Resolution:");
            if (ImGui.Combo("##Resolution", ref _currentResolutionIndex, resolutionStr, resolutionStr.Length))
            {
                if (_currentResolutionIndex > 0)
                {
                    var selectedRes = GameSettings.DisplayModes[_currentResolutionIndex - 1];
                    settings.WindowWidth = selectedRes.W;
                    settings.WindowHeight = selectedRes.H;
                }
                else
                {
                    settings.WindowWidth = settings.WindowHeight = -1;
                }
            }

            if (!isWindowed)
                ImGui.EndDisabled();

            // VSync
            bool vsync = settings.VSync;
            if (ImGui.Checkbox("VSync", ref vsync))
            {
                settings.VSync = vsync;
            }
        }

        private void DisplayAudioSettings()
        {
            ImGui.Text("Audio Settings");
            ImGui.Separator();

            var settings = _uiState.GameSettings;

            if (!_uiState.AudioDeviceOpen)
                ImGui.TextDisabled("No audio device: the game is silent.");

            // Audio Enabled: off mutes every sound at once; the volumes are kept.
            bool audioEnabled = settings.AudioEnabled;
            if (ImGui.Checkbox("Enable Audio", ref audioEnabled))
            {
                settings.AudioEnabled = audioEnabled;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Off mutes all sound. Engines are heard for the selected or followed ship,\nzoomed in close, at up to 1 game minute per second.");

            if (settings.AudioEnabled)
            {
                // Master Volume
                float masterVolume = settings.MasterVolume;
                if (DotSlider.SliderFloat("Master Volume", ref masterVolume, 0.0f, 1.0f, "%.2f"))
                {
                    settings.MasterVolume = masterVolume;
                }

                // Music Volume
                float musicVolume = settings.MusicVolume;
                if (DotSlider.SliderFloat("Music Volume", ref musicVolume, 0.0f, 1.0f, "%.2f"))
                {
                    settings.MusicVolume = musicVolume;
                }

                // Sound Effects Volume
                float sfxVolume = settings.SoundEffectsVolume;
                if (DotSlider.SliderFloat("Sound Effects Volume", ref sfxVolume, 0.0f, 1.0f, "%.2f"))
                {
                    settings.SoundEffectsVolume = sfxVolume;
                }
            }
        }

        private void DisplayInterfaceSettings()
        {
            ImGui.Text("Interface Settings");
            ImGui.Separator();

            var settings = _uiState.GameSettings;

            // UI Scale: − and + step through whole-font-pixel sizes. The new value is stored now
            // and applied at the start of the next frame, so the font atlas is not rebuilt mid-draw.
            int texCap = UiScaler.MaxTextureSize;
            float uiScale = settings.UIScale;
            ImGui.AlignTextToFramePadding();
            ImGui.Text("UI Scale");
            ImGui.SameLine();
            ImGui.BeginDisabled(!UiScale.CanStepDown(uiScale, texCap));
            if (ImGui.Button("-"))
                settings.UIScale = UiScale.StepDown(uiScale, texCap);
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{UiScale.Percent(uiScale, texCap)}%");
            if (ImGui.IsItemHovered())
            {
                float inUse = UiScale.Effective(uiScale, texCap);
                SetTooltipUnformatted($"{UiScale.ScaledPx(UiScale.BaseFontPx, inUse):0} px text. Each step is one pixel of the default font, capped to what the graphics card can hold.");
            }
            ImGui.SameLine();
            ImGui.BeginDisabled(!UiScale.CanStepUp(uiScale, texCap));
            if (ImGui.Button("+"))
                settings.UIScale = UiScale.StepUp(uiScale, texCap);
            ImGui.EndDisabled();

            // UI Font: stored now, applied at the start of the next frame (same path as scale).
            int fontMode = (int)UiScale.SanitizeFont(settings.UIFont);
            ImGui.AlignTextToFramePadding();
            ImGui.Text("UI Font");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 16f);
            if (ImGui.Combo("##ui-font", ref fontMode, UiScale.FontModeLabels, UiScale.FontModeLabels.Length))
                settings.UIFont = (UiScale.UiFontMode)fontMode;
            if (ImGui.IsItemHovered())
            {
                bool pixel = UiScale.UsePixelFont(settings.UIFont, UiScale.Effective(uiScale, texCap));
                string active = pixel ? "ProggyClean" : "ProggyForever";
                SetTooltipUnformatted("ProggyClean (pixel font) is sharp at 100%, 200% and 300%; ProggyForever scales evenly. Auto picks by scale.\nCurrently using " + active + ".");
            }

            // Show Tooltips
            bool showTooltips = settings.ShowTooltips;
            if (ImGui.Checkbox("Show Tooltips", ref showTooltips))
            {
                settings.ShowTooltips = showTooltips;
            }

            // Show FPS
            bool showFPS = settings.ShowFPS;
            if (ImGui.Checkbox("Show FPS Counter", ref showFPS))
            {
                settings.ShowFPS = showFPS;
            }

            // System map camera tilt when zoomed in close.
            bool mapAutoTilt = settings.MapAutoTilt;
            if (ImGui.Checkbox("Tilt the Map When Zoomed In", ref mapAutoTilt))
            {
                settings.MapAutoTilt = mapAutoTilt;
            }
            if (ImGui.IsItemHovered())
                SetTooltipUnformatted("Zoomed in close, the map camera tilts to show the sides of planets and ships. View only. Off keeps it top-down.");

            // Premade pictures of known bodies on the system map.
            bool mapPhotoTextures = settings.MapPhotoTextures;
            if (ImGui.Checkbox("Photo Textures for Known Bodies", ref mapPhotoTextures))
            {
                settings.MapPhotoTextures = mapPhotoTextures;
            }
            if (ImGui.IsItemHovered())
                SetTooltipUnformatted("Draw Sol bodies with their premade maps where the game data has them. Off uses generated surfaces.");

            // Tutorial briefings from the faction's officers (OfficerCommsWindow).
            bool showTutorial = settings.ShowTutorial;
            if (ImGui.Checkbox("Show Tutorial Briefings", ref showTutorial))
            {
                settings.ShowTutorial = showTutorial;
            }
            if (ImGui.IsItemHovered())
                SetTooltipUnformatted("Your colony administrator and a captain walk you through a new game. Off ends a running tutorial.");

            // Date and time format: every game date in the UI goes through DateDisplay. Applies at once.
            int dateStyle = (int)settings.DateStyle;
            if (ImGui.Combo("Date format", ref dateStyle, DateDisplay.DateStyleLabels, DateDisplay.DateStyleLabels.Length))
            {
                settings.DateStyle = (DateStyle)dateStyle;
                settings.ApplyDateDisplay();
            }
            int timeStyle = (int)settings.TimeStyle;
            if (ImGui.Combo("Time format", ref timeStyle, DateDisplay.TimeStyleLabels, DateDisplay.TimeStyleLabels.Length))
            {
                settings.TimeStyle = (TimeStyle)timeStyle;
                settings.ApplyDateDisplay();
            }
            ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            ImGui.TextUnformatted("Example: " + DateDisplay.FormatDateTime(new DateTime(2050, 1, 15, 14, 5, 9), seconds: true));
            ImGui.PopStyleColor();

            ImGui.Spacing();
            if (ImGui.CollapsingHeader("Experimental"))
            {
                bool showMultiplayer = settings.ShowMultiplayer;
                if (ImGui.Checkbox("Multiplayer", ref showMultiplayer))
                {
                    settings.ShowMultiplayer = showMultiplayer;
                }
                if (ImGui.IsItemHovered())
                    SetTooltipUnformatted("Adds hosting and joining servers to the menus and to New Game, with the Host Console, the browser UI and autosaves.\nUnfinished. A server that is already running goes on when this is switched off.");
            }
        }

        private void DisplayDebugSettings()
        {
            ImGui.Text("Debug Settings");
            ImGui.Separator();

            // The engine-backed debug/SM tools live in the host executable; render a toggle for
            // whatever the composition root registered.
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Placement != DevToolPlacement.SettingsList)
                    continue;
                if (tool.IsAvailable != null && !tool.IsAvailable())
                    continue;

                bool active = tool.IsActive();
                if (ImGui.Checkbox(tool.Label, ref active))
                {
                    tool.Toggle();
                }
            }

            bool logActive = _logWindow.GetActive();
            if (ImGui.Checkbox("Show Log", ref logActive))
            {
                _logWindow.ToggleActive();
            }

            ImGui.Checkbox("Show ImguiMetrix", ref _uiState.ShowMetrixWindow);
            ImGui.Checkbox("Show ImgDebug", ref _uiState.ShowImgDbg);
            ImGui.Checkbox("DemoWindow", ref _uiState.ShowDemoWindow);

            ImGui.Checkbox("Show Sizes Demo", ref _showSizesDemo);
            if(_showSizesDemo)
            {
                SizesDemo.Display();
            }

            if(ImGui.Checkbox("Show Navigator", ref _showNavigatorWindow))
            {
                Navigator.GetInstance().SetActive(_showNavigatorWindow);
            }
        }

        private void DisplayGameSettings()
        {
            if (_uiState.Lifecycle?.GetGameRules() is not { } rules) return;

            ImGui.Text("Game Process Settings");
            ImGui.Separator();

            bool isThreaded = rules.EnableMultiThreading;
            if (ImGui.Checkbox("MultiThreaded", ref isThreaded))
            {
                _uiState.Lifecycle.ApplyGameRules(rules with { EnableMultiThreading = isThreaded });
            }

            bool enforceSingleThread = rules.EnforceSingleThread;
            if (ImGui.Checkbox("EnforceSingleThread", ref enforceSingleThread))
            {
                _uiState.Lifecycle.ApplyGameRules(rules with
                {
                    EnforceSingleThread = enforceSingleThread,
                    EnableMultiThreading = enforceSingleThread ? false : rules.EnableMultiThreading
                });
            }

            bool relativeOrbitVelocity = rules.UseRelativeVelocity;
            if (ImGui.Checkbox("Translate Uses relative Velocity", ref relativeOrbitVelocity))
            {
                _uiState.Lifecycle.ApplyGameRules(rules with { UseRelativeVelocity = relativeOrbitVelocity });
            }
            if (ImGui.IsItemHovered())
            {
                if (relativeOrbitVelocity)
                    SetTooltipUnformatted("Leaving warp, a ship's orbit uses its velocity relative to its origin's parent.");
                else
                    SetTooltipUnformatted("Leaving warp, a ship's orbit uses its absolute velocity (relative to the root star).");
            }

            bool strictNewtonion = rules.StrictNewtonion;
            if (ImGui.Checkbox("Translate Uses Strict Newtonion", ref strictNewtonion))
            {
                _uiState.Lifecycle.ApplyGameRules(rules with { StrictNewtonion = strictNewtonion });
            }
            if (ImGui.IsItemHovered())
            {
                if (strictNewtonion)
                    SetTooltipUnformatted("Leaving warp, a ship's orbit keeps the velocity it had before.");
                else
                    SetTooltipUnformatted("Leaving warp, a ship enters a circular orbit, ignoring its earlier velocity.");
            }

            ImGui.Spacing();
            ImGui.Text("Damage Engine");
            ImGui.Separator();

            var current = rules.DamageEngines.FirstOrDefault(e => e.Id == rules.DamageEngineId);
            string preview = current != null
                ? $"{current.DisplayName} ({current.Id})"
                : $"{rules.DamageEngineId} (not registered, uses simple)";
            if (ImGui.BeginCombo("Engine##damage-engine", preview))
            {
                foreach (var engine in rules.DamageEngines)
                {
                    bool selected = engine.Id == rules.DamageEngineId;
                    if (ImGui.Selectable($"{engine.DisplayName} ({engine.Id})##{engine.Id}", selected))
                        _uiState.Lifecycle.ApplyGameRules(rules with { DamageEngineId = engine.Id });
                    if (!string.IsNullOrEmpty(engine.Details) && ImGui.IsItemHovered())
                        SetTooltipUnformatted(engine.Details);
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                SetTooltipUnformatted("What works out a hit's damage. Hits it cannot handle, or past its budget in a big fight, use a fast simple model.");

            int maxThreads = Math.Max(1, Environment.ProcessorCount);
            int chosenThreads = Math.Clamp(rules.DamageEngineThreads, 0, maxThreads);
            bool forcedSingle = rules.EnforceSingleThread;
            string threadsPreview = forcedSingle ? "1 (single-thread mode)" : chosenThreads == 0 ? "Auto" : chosenThreads.ToString();
            if (forcedSingle)
                ImGui.BeginDisabled();
            if (ImGui.BeginCombo("Damage Engine Threads##damage-engine-threads", threadsPreview))
            {
                if (ImGui.Selectable("Auto", chosenThreads == 0))
                    _uiState.Lifecycle.ApplyGameRules(rules with { DamageEngineThreads = 0 });
                if (chosenThreads == 0)
                    ImGui.SetItemDefaultFocus();
                for (int n = 1; n <= maxThreads; n++)
                {
                    bool selected = chosenThreads == n;
                    if (ImGui.Selectable(n.ToString(), selected))
                        _uiState.Lifecycle.ApplyGameRules(rules with { DamageEngineThreads = n });
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            if (forcedSingle)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                SetTooltipUnformatted(forcedSingle
                    ? "EnforceSingleThread is on, so the damage engine uses 1 thread."
                    : "Threads the damage engine may use on one hit.\nAuto uses this CPU's auto-tuned value, or 1 when it has none; 1 to " + maxThreads + " asks for that many.");

            int chosenShips = Math.Clamp(rules.MaxConcurrentShipResolves, 0, maxThreads);
            string shipsPreview = forcedSingle ? "1 (single-thread mode)" : chosenShips == 0 ? "Auto" : chosenShips.ToString();
            if (forcedSingle)
                ImGui.BeginDisabled();
            if (ImGui.BeginCombo("Parallel Ship Resolves##damage-engine-ships", shipsPreview))
            {
                if (ImGui.Selectable("Auto", chosenShips == 0))
                    _uiState.Lifecycle.ApplyGameRules(rules with { MaxConcurrentShipResolves = 0 });
                if (chosenShips == 0)
                    ImGui.SetItemDefaultFocus();
                for (int n = 1; n <= maxThreads; n++)
                {
                    bool selected = chosenShips == n;
                    if (ImGui.Selectable(n.ToString(), selected))
                        _uiState.Lifecycle.ApplyGameRules(rules with { MaxConcurrentShipResolves = n });
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            if (forcedSingle)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                SetTooltipUnformatted(forcedSingle
                    ? "EnforceSingleThread is on, so ships are resolved one at a time."
                    : "How many different ships' hits are resolved at once in one step.\nAuto uses this CPU's auto-tuned value, or half the cores (1 to 6) when it has none.\nThe damage is the same either way; only the time it takes changes.");

            PlainText.Disabled($"In use: {rules.EffectiveThreadsPerHit} thread{(rules.EffectiveThreadsPerHit == 1 ? "" : "s")} per hit, {rules.EffectiveConcurrentShips} ship{(rules.EffectiveConcurrentShips == 1 ? "" : "s")} at once");
            PlainText.Disabled(rules.DamageTuningSummary ?? "Not auto-tuned on this CPU yet.");

            bool tuning = _damageAutoTune is { IsCompleted: false };
            if (tuning)
                ImGui.BeginDisabled();
            if (ImGui.Button(tuning ? "Benchmarking...##damage-autotune" : "Auto-Tune for This CPU##damage-autotune"))
            {
                _damageAutoTune = _uiState.Lifecycle.AutoTuneDamageEngine();
                _damageAutoTuneApplied = false;
            }
            if (tuning)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                SetTooltipUnformatted("Times the damage engine on this CPU for a few seconds, saves the result and sets both settings above to Auto.");
            if (_damageAutoTune is { IsCompleted: true } done)
            {
                if (done.IsCompletedSuccessfully)
                {
                    // Applied once, here on the UI thread: Auto is what uses the new profile.
                    if (!_damageAutoTuneApplied)
                    {
                        _damageAutoTuneApplied = true;
                        _uiState.Lifecycle.ApplyGameRules(rules with { DamageEngineThreads = 0, MaxConcurrentShipResolves = 0 });
                    }
                }
                else
                {
                    PlainText.Colored(new System.Numerics.Vector4(1f, 0.4f, 0.4f, 1f),
                        "Auto-tune failed: " + (done.Exception?.GetBaseException().Message ?? "cancelled"));
                }
            }

            bool gasInNpcOnly = rules.GasAndFireInNpcOnlyCombat;
            if (ImGui.Checkbox("Gas and fire in NPC-only combat", ref gasInNpcOnly))
            {
                _uiState.Lifecycle.ApplyGameRules(rules with { GasAndFireInNpcOnlyCombat = gasInNpcOnly });
            }
            if (ImGui.IsItemHovered())
                SetTooltipUnformatted("On (default): every fight simulates gas and fire.\nOff: fights with no player ship skip it, which is faster.");

            if (!_uiState.GameSettings.ShowMultiplayer && _uiState.Lifecycle?.IsRemote != true)
                return;
            ImGui.Spacing();
            ImGui.Text("Autosave");
            ImGui.Separator();
            if (_uiState.Lifecycle?.IsRemote == true)
            {
                ImGui.TextWrapped("Autosave for a hosted game is set on the server; it cannot be changed from this client.");
            }
            else if (_uiState.Lifecycle?.GetAutosaveSettings() is { } autosave)
            {
                bool enabled = autosave.Enabled;
                int days = autosave.IntervalDays;
                int count = autosave.Count;
                if (AutosaveSettingsPanel.Draw(ref enabled, ref days, ref count, "game-autosave") == null
                    && (enabled != autosave.Enabled || days != autosave.IntervalDays || count != autosave.Count))
                {
                    _uiState.Lifecycle.ApplyAutosaveSettings(new AutosaveSettings
                    {
                        Enabled = enabled,
                        IntervalDays = days,
                        Count = count,
                    });
                }
            }
        }

        private void DisplayMapSettings()
        {
            ImGui.Text("System Views");
            ImGui.Separator();
            SystemViewPreferences.GetInstance().DisplayEditor();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Text("Orbit Appearance");
            ImGui.Separator();

            for (int i = 0; i < Utils.EnumEntries<UserOrbitSettings.OrbitBodyType>(); i++)
            {
                UserOrbitSettings.OrbitBodyType otype = (UserOrbitSettings.OrbitBodyType)i;
                string typeStr = otype.ToString();
                if (ImGui.TreeNode($"{typeStr}##orbit-body-{i}"))
                {
                    float _nameZoomLevel = _uiState.DrawNameZoomLvl[otype];
                    DotSlider.SliderFloat("Draw Names at Zoom: ", ref _nameZoomLevel, 0.01f, 10000f);
                    _uiState.DrawNameZoomLvl[otype] = _nameZoomLevel;

                    float iconSize = _userOrbitSettingsMtx[i][0].IconMinPixels;
                    if (DotSlider.SliderFloat("Icon Size ##" + i, ref iconSize, 1f, 32f, "%.0f px"))
                    {
                        foreach (var settings in _userOrbitSettingsMtx[i])
                            settings.IconMinPixels = iconSize;
                    }
                    if (ImGui.IsItemHovered())
                        SetTooltipUnformatted("Minimum on-screen size of this body's icon, in pixels.\nZooming in still grows the icon up to the body's real radius.");

                    for (int j = 0; j < Utils.EnumEntries<UserOrbitSettings.OrbitTrajectoryType>(); j++)
                    {
                        UserOrbitSettings.OrbitTrajectoryType trtype = (UserOrbitSettings.OrbitTrajectoryType)j;
                        string trtypeStr = trtype.ToString();
                        if (ImGui.TreeNode($"{trtypeStr}##orbit-traj-{i}-{j}"))
                        {
                            UserOrbitSettings _userOrbitSettings = _userOrbitSettingsMtx[i][j];
                            int _arcSegments = _userOrbitSettings.NumberOfArcSegments;
                            Vector3 _colour = Helpers.Color(_userOrbitSettings.Red, _userOrbitSettings.Grn, _userOrbitSettings.Blu);
                            int _maxAlpha = _userOrbitSettings.MaxAlpha;
                            int _minAlpha = _userOrbitSettings.MinAlpha;

                            //TODO: make this a knob/dial? need to create a custom control: https://github.com/ocornut/imgui/issues/942
                            if (ImGui.SliderAngle("Sweep Angle ##" + i + j, ref _userOrbitSettings.EllipseSweepRadians, 1f, 360f))
                            {
                                _uiState.SelectedSysMapRender?.UpdateUserOrbitSettings();
                            }

                            if (DotSlider.SliderInt("Number Of Segments ##" + i + j, ref _arcSegments, 1, 255, _userOrbitSettings.NumberOfArcSegments.ToString()))
                            {
                                _userOrbitSettings.NumberOfArcSegments = (byte)_arcSegments;
                                _uiState.SelectedSysMapRender?.UpdateUserOrbitSettings();
                            }

                            if (ImGui.ColorEdit3("Orbit Ring Colour ##" + i + j, ref _colour))
                            {
                                _userOrbitSettings.Red = Helpers.Color(_colour.X);
                                _userOrbitSettings.Grn = Helpers.Color(_colour.Y);
                                _userOrbitSettings.Blu = Helpers.Color(_colour.Z);
                            }
                            
                            if (DotSlider.SliderInt("Max Alpha ##" + i + j, ref _maxAlpha, _minAlpha, 255, ""))
                            {
                                _userOrbitSettings.MaxAlpha = (byte)_maxAlpha;
                                _uiState.SelectedSysMapRender?.UpdateUserOrbitSettings();
                            }

                            if (DotSlider.SliderInt("Min Alpha  ##" + i + j, ref _minAlpha, 0, _maxAlpha, ""))
                            {
                                _userOrbitSettings.MinAlpha = (byte)_minAlpha;
                                _uiState.SelectedSysMapRender?.UpdateUserOrbitSettings();
                            }
                            ImGui.TreePop();
                        }
                    }
                    ImGui.TreePop();
                }
            }

            if(ImGui.Button("Save Map Changes"))
            {
                ((PulsarMainWindow)_uiState.ViewPort).SaveOrbitSettings();
            }
        }

        /// <summary>
        /// ImGui.SetTooltip treats its argument as a printf format string, so a literal '%'
        /// (or any user/runtime text that happens to contain one) garbles the tooltip.
        /// </summary>
        static void SetTooltipUnformatted(string text)
        {
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(text);
            ImGui.EndTooltip();
        }

        private void ApplySettings()
        {
            _uiState.GameSettings.ApplyDateDisplay();
            _uiState.GameSettings.ApplyDisplaySettings(_uiState.ViewPort);
        }

        private void SaveSettings()
        {
            _uiState.GameSettings.Save();
            ((PulsarMainWindow)_uiState.ViewPort).SaveOrbitSettings();
        }

        private void ResetToDefaults()
        {
            _uiState.GameSettings = new GameSettings();
            _uiState.GameSettings.ApplyDateDisplay();
            PowerRingStyleState.SyncFrom(_uiState.GameSettings);
            // Scale and UI font are applied at the start of the next frame (see PulsarMainWindow.Update).
        }
    }
}

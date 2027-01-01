using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Interface.Menus;

namespace Pulsar4X.Client;

static class Helper
{
    public static byte[] ToByteArray(this string str)
    {
        return System.Text.Encoding.UTF8.GetBytes(str);
    }
}

public class NewGameMenu : UniquePulsarGuiWindow<NewGameMenu>
{
    private const int NAME_BUFFER_SIZE = 32;
    private const int SHORTNAME_BUFFER_SIZE = 6;

    // The mod list, the scenario list and the option catalog come from the lifecycle seam
    // (composition-root work); this window only holds the player's selections.
    IReadOnlyList<ModOption> _availableMods = Array.Empty<ModOption>();
    IReadOnlyList<ScenarioOption> _availableScenarios = Array.Empty<ScenarioOption>();
    Dictionary<string, bool> _modEnabled = new ();
    string _selectedScenarioId = "";
    bool _scenariosLoaded;
    bool _listedMultiplayer;   // whether the list was made with the multiplayer scenarios in it
    bool _scenarioListFailed;
    // Selected once after the next scenario list reload (see RefreshScenarios).
    string? _pendingSelectId;

    /// <summary>Dev autotest only: scroll the scenario list to the selected scenario on the next frame.</summary>
    internal bool AutotestScrollToSelected { get; set; }

    /// <summary>Dev autotest only: the selected scenario id and the game seed shown.</summary>
    internal string AutotestSelection => (_selectedScenarioId ?? "") + " seed " + _masterSeed;
    NewGameCatalog? _catalog;

    // Scenario id and enabled mod paths the current _catalog was loaded for. Reloaded when either
    // differs; a failed load leaves _catalog null so Create stays disabled.
    string? _catalogScenarioId;
    List<string>? _catalogModPaths;

    // The last failure from loading mods or creating the game, shown on the page so the wizard
    // never fails silently or takes the whole client down.
    readonly Pulsar4X.Client.Hosting.NewGameErrorState _errors = new();
    /// <summary>The scenario/mod catalog error. Hosting failures are kept apart (<see cref="_errors"/>.Host) so a
    /// catalog reload on a rebuilt screen cannot wipe them.</summary>
    string _errorMessage { get => _errors.Catalog; set => _errors.Catalog = value; }

    byte[] _corporationNameBuffer = Utils.BytesFromString("", NAME_BUFFER_SIZE);
    byte[] _corporationAbbreviationBuffer = Utils.BytesFromString("", SHORTNAME_BUFFER_SIZE);

    List<FactionProfileSummary> _profiles = new();
    bool _profilesLoaded;
    string? _selectedProfileFolder;
    bool _profileLibraryEnabled = true;

    // The galaxy seed, shared by this screen and its quickstart button: it starts on the default and keeps what the
    // player typed or rerolled, so quickstart uses whatever this screen shows.
    int _masterSeed = NewGameRequests.DefaultMasterSeed;

    // Galaxy options, shared with quickstart like the seed. Galaxy size 0 means the scenario's own size.
    NewGameGalaxyOptions _galaxy = new();
    int _galaxySize = 0;

    Vector2 _contentRegion = new Vector2();
    Vector2 _windowPos = new Vector2();
    Vector2 _windowSize = new Vector2();
    float _footerHeight = 0f;
    float _contentHeight = 0f;
    float _buttonWidth = 100f;
    private NewGameMenu()
    {
    }

    internal static NewGameMenu GetInstance()
    {
        if(_uiState.WindowManager.TryGetUniqueWindow<NewGameMenu>(out var window))
        {
            return window;
        }

        return _uiState.WindowManager.AddUniqueWindow(new NewGameMenu());
    }

    internal override void Display()
    {
        if(!IsActive) return;

        // Without an explicit size ImGui auto-fits the first frame around the empty child regions
        // (their height is derived from the window height) and saves a tiny window to imgui.ini.
        // Open at a usable size, and never allow a window smaller than the wizard needs.
        var viewport = new Vector2(_uiState.ViewPort.Size.Width, _uiState.ViewPort.Size.Height);
        var openSize = new Vector2(Math.Min(720f, viewport.X - 40f), Math.Min(560f, viewport.Y - 40f));
        ImGui.SetNextWindowSize(openSize, ImGuiCond.Appearing);
        ImGui.SetNextWindowPos((viewport - openSize) / 2f, ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new Vector2(Math.Min(480f, openSize.X), Math.Min(360f, openSize.Y)),
            new Vector2(float.MaxValue, float.MaxValue));
        using (var w = Window.Scope("New Game Setup", _flags | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse))
        {
            if (w.Visible)
            {
                _contentRegion = ImGui.GetContentRegionAvail();
                // Get window dimensions
                _windowPos = ImGui.GetWindowPos();
                _windowSize = ImGui.GetContentRegionAvail();
                _footerHeight = ImGui.GetFrameHeightWithSpacing();
                // A hosting failure is shown beside the Create and Host button (the catalog error is at the top of the
                // scrolled page, out of sight from the footer), so give the footer room for it.
                if (_errors.Host.Length > 0)
                    _footerHeight += ImGui.GetTextLineHeightWithSpacing() * 4f;

                // Calculate content area height (window height minus footer)
                _contentHeight = _windowSize.Y - _footerHeight;// - ImGui.GetFrameHeightWithSpacing();

                DisplayPage();
        
            }
        }
    }

    private void DisplayError()
    {
        if (string.IsNullOrEmpty(_errors.Catalog))
            return;

        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
        PlainText.Wrapped(_errorMessage);
        ImGui.PopStyleColor();
    }

    private void RefreshAvailableMods()
    {
        _availableMods = _uiState.Lifecycle?.GetAvailableMods() ?? Array.Empty<ModOption>();
        foreach (var mod in _availableMods)
        {
            if (!_modEnabled.ContainsKey(mod.Namespace))
                _modEnabled[mod.Namespace] = mod.EnabledByDefault;
        }
    }

    private void EnsureNewGameOptions()
    {
        if (_availableMods.Count == 0)
            RefreshAvailableMods();

        bool multiplayer = _uiState.GameSettings.ShowMultiplayer;
        if (_scenariosLoaded && _listedMultiplayer == multiplayer || _uiState.Lifecycle == null)
            return;
        _listedMultiplayer = multiplayer;

        try
        {
            _availableScenarios = _uiState.Lifecycle.GetAvailableScenarios().Where(s => multiplayer || !s.IsMultiplayer).ToList();
            _scenarioListFailed = false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"New game: failed to list scenarios: {ex}");
            _errorMessage = $"Could not list scenarios: {ex.Message}";
            _availableScenarios = Array.Empty<ScenarioOption>();
            _scenarioListFailed = true;
        }

        _scenariosLoaded = true;
        if (_pendingSelectId != null)
        {
            var saved = _availableScenarios.FirstOrDefault(s => s.Id == _pendingSelectId);
            _pendingSelectId = null;
            if (saved != null)
                SelectScenario(saved);
        }
        if (_scenarioListFailed || SelectedScenario() != null)
            return;

        ScenarioOption? firstSelectable = null;
        ScenarioOption? firstDefault = null;
        foreach (var scenario in _availableScenarios)
        {
            if (ScenarioCompatibility.NotInstalledMods(scenario, _availableMods).Count > 0)
                continue;
            if (firstSelectable == null)
                firstSelectable = scenario;
            if (scenario.DefaultEnabled)
            {
                firstDefault = scenario;
                break;
            }
        }

        var pick = firstDefault ?? firstSelectable;
        if (pick != null)
            SelectScenario(pick);
    }

    /// <summary>Reloads the scenario list on the next frame and selects <paramref name="selectId"/>
    /// when it is listed. The catalog reloads too, so a re-saved scenario shows its new start.</summary>
    internal void RefreshScenarios(string selectId)
    {
        _scenariosLoaded = false;
        _pendingSelectId = selectId;
        _catalogScenarioId = null;
    }

    private ScenarioOption? SelectedScenario()
        => _availableScenarios.FirstOrDefault(s => s.Id == _selectedScenarioId);

    private void SelectScenario(ScenarioOption next)
    {
        var previous = SelectedScenario();
        if (previous != null && previous.Id == next.Id)
            return;
        ScenarioCompatibility.ApplySelection(previous, next, _modEnabled, _availableMods);
        _selectedScenarioId = next.Id;
    }

    /// <summary>
    /// The red error for the scenario list. A load or create failure does not use these
    /// messages, so a valid selection leaves that failure on screen.
    /// </summary>
    private void UpdateScenarioGate()
    {
        if (_scenarioListFailed)
            return;

        if (_availableScenarios.Count == 0)
        {
            _errorMessage = "No scenarios are installed. Add a folder with a scenarioInfo.json in a scenarios directory next to the mods.";
            return;
        }

        var scenario = SelectedScenario();
        if (scenario == null
            || ScenarioCompatibility.NotInstalledMods(scenario, _availableMods).Count > 0)
        {
            _errorMessage = "Select a scenario to continue.";
            return;
        }

        if (_errorMessage.StartsWith("No scenarios are installed.")
            || _errorMessage == "Select a scenario to continue.")
            _errorMessage = "";
    }

    /// <summary>
    /// Reloads the catalog when the selected scenario or the enabled mod set is not what the
    /// current catalog was loaded for. A scenario change (including the first selection) refills
    /// the corporation name and abbreviation from DefaultStart; a mod toggle does not.
    /// </summary>
    private void EnsureCatalogCurrent()
    {
        var selected = SelectedScenario();
        if (selected == null
            || _scenarioListFailed
            || ScenarioCompatibility.NotInstalledMods(selected, _availableMods).Count > 0)
        {
            return;
        }

        foreach (var mod in _availableMods)
        {
            if (ScenarioCompatibility.IsRequired(selected, mod.Namespace))
                _modEnabled[mod.Namespace] = true;
        }

        var enabledPaths = EnabledModPaths();
        bool scenarioChanged = _catalogScenarioId != _selectedScenarioId;
        bool modsChanged = _catalogModPaths == null || !enabledPaths.SequenceEqual(_catalogModPaths);
        if (!scenarioChanged && !modsChanged)
            return;

        _catalogScenarioId = _selectedScenarioId;
        _catalogModPaths = new List<string>(enabledPaths);

        NewGameCatalog? catalog = null;
        if (enabledPaths.Count == 0)
        {
            _errorMessage = "Select at least one mod to continue.";
        }
        else if (_uiState.Lifecycle != null)
        {
            try
            {
                // The manifest path too: a user scenario is not in the discovered set, so its id alone does not load.
                catalog = _uiState.Lifecycle.LoadMods(enabledPaths, _selectedScenarioId, selected.ManifestPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"New game: failed to load mods: {ex}");
                _errorMessage = $"Could not load the selected mods: {ex.Message}";
            }
        }

        _catalog = catalog;
        if (catalog == null)
            return;

        _errorMessage = "";
        if (!scenarioChanged)
            return;

        var start = catalog.DefaultStart;
        _corporationNameBuffer = Utils.BytesFromString(start?.FactionName ?? "", NAME_BUFFER_SIZE);
        _corporationAbbreviationBuffer = Utils.BytesFromString(start?.FactionAbbreviation ?? "", SHORTNAME_BUFFER_SIZE);
        // A scenario that pins its game seed starts with it; the seed box is locked while it is selected.
        if (start?.MasterSeed is int pinnedSeed)
            _masterSeed = pinnedSeed;
    }

    private void DisplayPage()
    {
        EnsureNewGameOptions();
        UpdateScenarioGate();
        EnsureCatalogCurrent();

        ImGui.BeginChild("ScrollingRegion", new Vector2(0, _contentHeight), ImGuiChildFlags.None);

        DisplayHelpers.Header("Select Scenario");
        DisplayError();

        foreach (var scenario in _availableScenarios)
        {
            var missing = ScenarioCompatibility.NotInstalledMods(scenario, _availableMods);
            bool selectable = missing.Count == 0;
            if (!selectable)
                ImGui.BeginDisabled();

            string label = scenario.IsUser ? scenario.Name + " (yours)" : scenario.Name;
            if (AutotestScrollToSelected && scenario.Id == _selectedScenarioId)
            {
                ImGui.SetScrollHereY(0.3f);
                AutotestScrollToSelected = false;
            }
            if (ImGui.Selectable(label + "###" + scenario.Id, scenario.Id == _selectedScenarioId))
                SelectScenario(scenario);

            ImGui.Indent();
            ImGui.TextUnformatted(scenario.Id);
            if (scenario.IsUser)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Edit###edit-" + scenario.Id))
                {
                    string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(scenario.ManifestPath) ?? "");
                    ScenarioCreatorWindow.GetInstance().OpenForEdit(folder);
                }
            }
            if (!string.IsNullOrEmpty(scenario.Description))
                PlainText.Wrapped(scenario.Description);
            if (scenario.RequiredMods.Count == 0)
                ImGui.Text("Required mods: none");
            else
                PlainText.Wrapped("Required mods: " + string.Join(", ", scenario.RequiredMods));
            if (!selectable)
                ImGui.TextUnformatted("Missing mod: " + string.Join(", ", missing) + " (not installed)");
            ImGui.Unindent();

            if (!selectable)
                ImGui.EndDisabled();
            ImGui.Separator();
        }

        var selected = SelectedScenario();
        var enabledNames = new List<string>();
        foreach (var mod in _availableMods)
        {
            if (ScenarioCompatibility.IsRequired(selected, mod.Namespace))
                _modEnabled[mod.Namespace] = true;
            if (_modEnabled.TryGetValue(mod.Namespace, out bool on) && on)
                enabledNames.Add(mod.Name);
        }

        string modsHeader = "Mods (" + enabledNames.Count + " enabled";
        if (enabledNames.Count > 0)
            modsHeader += ": " + string.Join(", ", enabledNames);
        modsHeader += ")###mods-header";

        if (ImGui.CollapsingHeader(modsHeader))
        {
            if (ImGui.BeginTable("ModsList", 4, Styles.TableFlags))
            {
                ImGui.TableNextColumn();
                ImGui.TableHeader("Mod Name");
                ImGui.TableNextColumn();
                ImGui.TableHeader("Version");
                ImGui.TableNextColumn();
                ImGui.TableHeader("Hash");
                ImGui.TableNextColumn();
                ImGui.TableHeader("Enable?");

                string requiredBy = selected == null ? "" : selected.Name;
                foreach (var mod in _availableMods)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(mod.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(mod.Version);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(mod.ManifestHash);
                    bool required = ScenarioCompatibility.IsRequired(selected, mod.Namespace);
                    _modEnabled.TryGetValue(mod.Namespace, out bool isEnabled);
                    if (required)
                        isEnabled = true;
                    ImGui.TableNextColumn();
                    if (required)
                        ImGui.BeginDisabled();
                    if (ImGui.Checkbox("###" + mod.Namespace + "-checkbox", ref isEnabled) && !required)
                        _modEnabled[mod.Namespace] = isEnabled;
                    if (required)
                    {
                        ImGui.EndDisabled();
                        ImGui.SameLine();
                        ImGui.TextUnformatted("(required by " + requiredBy + ")");
                    }
                }

                ImGui.EndTable();
            }
        }

        EnsureCatalogCurrent();

        DisplayFactionProfileSection();
        ImGui.NewLine();
        DisplayHelpers.Header("CORPORATION");
        ImGui.InputText("Corporation Name", _corporationNameBuffer, NAME_BUFFER_SIZE);
        ImGui.InputText("Corporation Abbreviation", _corporationAbbreviationBuffer, SHORTNAME_BUFFER_SIZE);

        ImGui.NewLine();
        DisplayHelpers.Header("GAME OPTIONS");
        int? scenarioSeed = _catalog?.DefaultStart?.MasterSeed;
        if (scenarioSeed is int lockedSeed)
            _masterSeed = lockedSeed;
        ImGui.BeginDisabled(scenarioSeed != null);
        ImGui.InputInt("Game Seed", ref _masterSeed);
        ImGui.SameLine();
        if (ImGui.Button("Reroll"))
            _masterSeed = RandomNumberGenerator.GetInt32(999999999);
        ImGui.EndDisabled();
        if (scenarioSeed != null)
        {
            ImGui.TextDisabled("This scenario pins its game seed.");
        }

        DisplayGalaxyOptions();

        string? autosaveError = null;
        if (_uiState.GameSettings.ShowMultiplayer)
        {
            ImGui.NewLine();
            DisplayHelpers.Header("AUTOSAVE");
            autosaveError = AutosaveSettingsPanel.Draw(ref _autosaveEnabled, ref _autosaveDays, ref _autosaveCount);
            ImGui.NewLine();
            DisplayHelpers.Header("MULTIPLAYER");
            ImGui.Checkbox("Host as a multiplayer server", ref _host);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The game runs in a separate server process on this computer; you join it like the other players.");
            if (_host)
                _hostProblems = HostSettingsPanel.Draw(_hostDraft, null);
        }
        else
            _host = false;

        ImGui.EndChild();
        ImGui.BeginChild("Footer", new Vector2(0, _footerHeight), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (_errors.Host.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
            ImGui.PushTextWrapPos(0f);
            ImGui.TextUnformatted(_errors.Host);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
        }

        CancelButton();
        ImGui.SameLine();
        if (_uiState.Scenarios == null)
            ImGui.BeginDisabled();
        if (ImGui.Button("Scenario creator..."))
            ScenarioCreatorWindow.GetInstance().OpenNew();
        if (_uiState.Scenarios == null)
            ImGui.EndDisabled();
        ImGui.SameLine();

        float buttonX = _windowSize.X - _buttonWidth - ImGui.GetStyle().WindowPadding.X;
        ImGui.SetCursorPosX(buttonX);
        bool canCreate = selected != null
            && !_scenarioListFailed
            && ScenarioCompatibility.NotInstalledMods(selected, _availableMods).Count == 0
            && _catalog != null
            && (!_host || _hostProblems.Count == 0)
            && autosaveError == null;
        if (!canCreate)
            ImGui.BeginDisabled();
        bool create = ImGui.Button(_host ? "Create and Host" : "Create", new Vector2(_buttonWidth, 0));
        if (!canCreate)
            ImGui.EndDisabled();
        if ((create || _uiState.debugnewgame) && canCreate)
        {
            _uiState.debugnewgame = false;
            if (_host)
                CreateAndHost();
            else
                CreateNewGame();
        }
        ImGui.EndChild();
    }

    /// <summary>Galaxy size, shape, links per star and the starting-system band (see docs/design/determinism.md).</summary>
    void DisplayGalaxyOptions()
    {
        ImGui.NewLine();
        DisplayHelpers.Header("GALAXY");
        int scenarioSize = _catalog?.DefaultStart?.MaxSystems ?? 0;
        int size = _galaxySize > 0 ? _galaxySize : scenarioSize;
        if (ImGui.InputInt("Galaxy Size (systems)", ref size))
            _galaxySize = Math.Clamp(size, 2, NewGameGalaxyOptions.MaxGalaxySize);
        if (ImGui.IsItemHovered())
            PlainText.Tooltip($"Star systems in the galaxy, pre-made ones included. Up to {NewGameGalaxyOptions.MaxGalaxySize}.");

        int shape = Math.Max(0, Array.IndexOf(NewGameGalaxyOptions.Shapes, _galaxy.Shape));
        if (ImGui.Combo("Galaxy Shape", ref shape, NewGameGalaxyOptions.Shapes, NewGameGalaxyOptions.Shapes.Length))
            _galaxy.Shape = NewGameGalaxyOptions.Shapes[shape];
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Layout of the galaxy map. Does not change which systems link up.");

        int minLinks = _galaxy.MinLinks, maxLinks = _galaxy.MaxLinks;
        float average = (float)_galaxy.AverageLinks;
        if (ImGui.InputInt("Fewest Jump Points per System", ref minLinks))
            _galaxy.MinLinks = Math.Clamp(minLinks, 1, _galaxy.MaxLinks);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("1 allows dead-end systems.");
        if (ImGui.InputInt("Most Jump Points per System", ref maxLinks))
            _galaxy.MaxLinks = Math.Clamp(maxLinks, _galaxy.MinLinks, 12);
        if (DotSlider.SliderFloat("Average Jump Points per System", ref average, _galaxy.MinLinks, _galaxy.MaxLinks, "%.1f"))
            _galaxy.AverageLinks = average;
        _galaxy.AverageLinks = Math.Clamp(_galaxy.AverageLinks, _galaxy.MinLinks, _galaxy.MaxLinks);

        int bandMin = _galaxy.MinStartSeparationJumps, bandMax = _galaxy.MaxStartSeparationJumps, startLinks = _galaxy.StartingSystemLinks;
        if (ImGui.InputInt("Starting Systems at Least (jumps apart)", ref bandMin))
            _galaxy.MinStartSeparationJumps = Math.Clamp(bandMin, 0, _galaxy.MaxStartSeparationJumps);
        if (ImGui.InputInt("Starting Systems at Most (jumps apart)", ref bandMax))
            _galaxy.MaxStartSeparationJumps = Math.Max(bandMax, _galaxy.MinStartSeparationJumps);
        if (ImGui.InputInt("Jump Points from a Starting System", ref startLinks))
            _galaxy.StartingSystemLinks = Math.Clamp(startLinks, 1, 6);
    }

    private List<string> EnabledModPaths()
    {
        List<string> enabledMods = new ();

        foreach(var mod in _availableMods)
        {
            if(_modEnabled.TryGetValue(mod.Namespace, out bool enabled) && enabled)
            {
                enabledMods.Add(mod.ManifestPath);
            }
        }

        return enabledMods;
    }

    // Multiplayer hosting (docs/plans/in-client-hosting.md).
    bool _host;
    readonly Pulsar4X.Client.Hosting.HostSettingsDraft _hostDraft = new() { NewEmpiresOverride = true };
    System.Collections.Generic.IReadOnlyList<string> _hostProblems = System.Array.Empty<string>();
    bool _autosaveEnabled = true;
    int _autosaveDays = AutosaveSettings.DefaultIntervalDays;
    int _autosaveCount = AutosaveSettings.DefaultCount;

    NewGameRequest BuildRequest()
    {
        var selectedScenario = SelectedScenario();
        var request = NewGameRequests.FromDefaultStart(
            _catalog!,
            EnabledModPaths(),
            Utils.StringFromBytes(_corporationNameBuffer),
            Utils.StringFromBytes(_corporationAbbreviationBuffer),
            _masterSeed,
            selectedScenario?.ManifestPath);
        return request with
        {
            Galaxy = _galaxy.Clone(),
            MaxSystems = _galaxySize > 0 ? _galaxySize : request.MaxSystems,
            ProfileFolder = _selectedProfileFolder,
            ProfileLibraryEnabled = _selectedProfileFolder != null ? _profileLibraryEnabled : null,
            Autosave = new AutosaveSettings { Enabled = _autosaveEnabled, IntervalDays = _autosaveDays, Count = _autosaveCount },
        };
    }

    /// <summary>Creates the game as a save for a server child process, starts the server and opens the host console.
    /// The game never runs (or shows) in this client; with auto-join on, the client joins it once it is up.</summary>
    void CreateAndHost()
    {
        if (_uiState.Lifecycle == null || _catalog == null)
            return;
        _errors.Host = "";
        _hostDraft.AutosaveOverride = true;
        _hostDraft.AutosaveEnabled = _autosaveEnabled;
        _hostDraft.AutosaveIntervalDays = _autosaveDays;
        _hostDraft.AutosaveCount = _autosaveCount;
        var settings = _hostDraft.TryBuild(null, out var problems);
        if (settings == null)
        {
            _errors.Host = string.Join(" ", problems);
            return;
        }

        Pulsar4X.Client.Hosting.HostNewGameResult result;
        try
        {
            var request = BuildRequest();
            string corp = string.IsNullOrWhiteSpace(request.FactionName) ? "Hosted" : request.FactionName;
            string name = $"{corp} - hosted - {DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
            name = string.Join("_", name.Split(System.IO.Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            string savePath = System.IO.Path.Combine(PulsarMainWindow.GetAppDataPath() ?? "", PulsarMainWindow.SavesPath, name + FileDialogLocations.SaveExtension);

            // Checks for an existing server, the port and Server.Host BEFORE writing the save, so a refusal leaves no
            // file behind. Once past those, creating the game leaves any open game behind and unloads every window,
            // this one included.
            result = Pulsar4X.Client.Hosting.HostNewGameFlow.Run(_uiState.Lifecycle,
                Pulsar4X.Client.Hosting.HostingUi.Session(_uiState), request, settings, savePath, PulsarMainWindow.ModsPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"New game: failed to create the hosted game: {ex}");
            ReopenWithError($"Could not create the game: {ex.Message}");
            return;
        }

        switch (result.Outcome)
        {
            case Pulsar4X.Client.Hosting.HostNewGameOutcome.ExistingServer:
                // Nothing was created and no window was unloaded: say so here and offer reattach / stop / cancel.
                _errors.Host = result.Error ?? "";
                ExistingServerWindow.GetInstance().Show(result.Existing!, result.Error ?? "");
                return;
            case Pulsar4X.Client.Hosting.HostNewGameOutcome.Blocked:
                _errors.Host = result.Error ?? "The server could not be started.";
                return;
            case Pulsar4X.Client.Hosting.HostNewGameOutcome.CreateFailed:
            case Pulsar4X.Client.Hosting.HostNewGameOutcome.StartFailed:
                ReopenWithError(result.Error ?? "The server could not be started.");
                return;
        }

        IsActive = false;
        _catalog = null;
        _catalogScenarioId = null;
        _catalogModPaths = null;
        HostConsole.GetInstance().SetActive(true);
        if (!settings.AutoJoin)
            MainMenuItems.GetInstance().SetActive(true);
    }

    /// <summary>After the lifecycle reset the windows, show the error on a fresh new-game screen (or this one).</summary>
    void ReopenWithError(string error)
    {
        var screen = GetInstance();
        screen._errors.Host = error;
        screen.SetActive(true);
        if (screen != this) IsActive = false;
    }

    void CreateNewGame()
    {
        if (_uiState.Lifecycle == null || _catalog == null)
            return;

        try
        {
            var request = BuildRequest();

            try
            {
                FactionProfileStore.SetLastPlayedProfileFolder(FactionProfileModal.GetProfilesRootPath(), _selectedProfileFolder);
            }
            catch { }

            var lifecycle = _uiState.Lifecycle;
            string company = Utils.StringFromBytes(_corporationNameBuffer);
            LoadingScreen.Start("Creating your game", company,
                () => lifecycle.PrepareNewGame(request),
                onShown: () =>
                {
                    _errorMessage = "";
                    IsActive = false;
                    // Reload and refill the corporation fields the next time the window opens.
                    _catalog = null;
                    _catalogScenarioId = null;
                    _catalogModPaths = null;
                    _profilesLoaded = false;
                },
                onFailed: message => _errorMessage = message,
                nullMessage: "Could not create the game: the chosen system and starting location were not found.",
                messageFor: ex => $"Could not create the game: {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"New game: failed to create the game: {ex}");
            _errorMessage = $"Could not create the game: {ex.Message}";
        }
    }

    private void CancelButton()
    {
        if(ImGui.Button("Cancel", new Vector2(_buttonWidth, 0)))
        {
            IsActive = false;
            _errors.Host = "";
            MainMenuItems.GetInstance().SetActive(true);
        }
    }

    private void EnsureProfilesLoaded()
    {
        if (_profilesLoaded)
            return;
        string root = FactionProfileModal.GetProfilesRootPath();
        _profiles = FactionProfileStore.ListProfiles(root);
        _profilesLoaded = true;
        if (_selectedProfileFolder != null && !_profiles.Any(p => p.FolderName == _selectedProfileFolder))
            _selectedProfileFolder = null;
        if (_selectedProfileFolder == null
            && FactionProfileStore.TryGetLastPlayedProfileChoice(root, out var lastFolder, out bool explicitNone)
            && !explicitNone && lastFolder != null)
        {
            var match = _profiles.FirstOrDefault(p => p.FolderName == lastFolder);
            if (match != null)
                SelectProfile(match);
        }
    }

    private void SelectProfile(FactionProfileSummary? profile)
    {
        if (profile == null)
        {
            _selectedProfileFolder = null;
            return;
        }
        _selectedProfileFolder = profile.FolderName;
        _profileLibraryEnabled = profile.LibraryEnabled;
        if (!string.IsNullOrWhiteSpace(profile.Name))
            _corporationNameBuffer = Utils.BytesFromString(profile.Name, NAME_BUFFER_SIZE);
        if (!string.IsNullOrWhiteSpace(profile.Abbreviation))
            _corporationAbbreviationBuffer = Utils.BytesFromString(profile.Abbreviation, SHORTNAME_BUFFER_SIZE);
    }

    private void DisplayFactionProfileSection()
    {
        EnsureProfilesLoaded();
        DisplayHelpers.Header("FACTION PROFILE");

        var selected = _selectedProfileFolder != null
            ? _profiles.FirstOrDefault(p => p.FolderName == _selectedProfileFolder)
            : null;
        string preview = selected != null
            ? $"{selected.Name} ({selected.DesignCount} {(selected.DesignCount == 1 ? "design" : "designs")})"
            : "None";

        ImGui.SetNextItemWidth(280f);
        if (ImGui.BeginCombo("##faction-profile-combo", preview))
        {
            if (ImGui.Selectable("None", selected == null))
                SelectProfile(null);
            foreach (var profile in _profiles)
            {
                string itemLabel = $"{profile.Name} ({profile.DesignCount} {(profile.DesignCount == 1 ? "design" : "designs")})###prof-{profile.FolderName}";
                if (ImGui.Selectable(itemLabel, selected != null && selected.FolderName == profile.FolderName))
                    SelectProfile(profile);
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("New##new-faction-profile"))
        {
            string currentName = Utils.StringFromBytes(_corporationNameBuffer);
            string currentAbbr = Utils.StringFromBytes(_corporationAbbreviationBuffer);
            FactionProfileModal.GetInstance().OpenForNewProfile(currentName, currentAbbr, (folder, created) =>
            {
                _profilesLoaded = false;
                EnsureProfilesLoaded();
                var match = _profiles.FirstOrDefault(p => p.FolderName == folder);
                if (match != null)
                    SelectProfile(match);
            });
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Create a reusable user-space faction profile (livery, ship design rules, and design library).");

        if (selected != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Edit##edit-faction-profile"))
            {
                var data = FactionProfileStore.Load(FactionProfileModal.GetProfilesRootPath(), selected.FolderName);
                if (data != null)
                {
                    FactionProfileModal.GetInstance().OpenForEditProfile(selected.FolderName, data, (folder, _) =>
                    {
                        _profilesLoaded = false;
                        EnsureProfilesLoaded();
                        var match = _profiles.FirstOrDefault(p => p.FolderName == folder);
                        if (match != null)
                            SelectProfile(match);
                    });
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Edit this profile's name, livery, specular sheen, or default ship design rules.");
        }

        if (selected != null)
        {
            ImGui.Checkbox("Include & auto-save profile designs", ref _profileLibraryEnabled);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Saved designs unlock automatically as you research their prerequisite techs; edits with the same name update the profile.");
        }
    }

    /// <summary>
    /// Creates a new game with default settings, bypassing the wizard, under the loading screen. <paramref name="onShown"/>
    /// runs once the game is up; <paramref name="onFailed"/> gets a player-facing line when it cannot start.
    /// </summary>
    public static void QuickstartGame(Action? onShown = null, Action<string>? onFailed = null,
        string? explicitProfileFolder = null, bool useExplicitProfile = false)
    {
        string root = FactionProfileModal.GetProfilesRootPath();
        var profiles = FactionProfileStore.ListProfiles(root);
        if (profiles.Count == 0 && !useExplicitProfile)
        {
            FactionProfileModal.GetInstance().OpenForFirstRunQuickstart(
                "Terran Corporation",
                "TC",
                onCreated: (folder, created) => LaunchQuickstart(onShown, onFailed, folder, created.LibraryEnabled),
                onSkipped: () => LaunchQuickstart(onShown, onFailed, null, null));
            return;
        }

        string? profileFolder = null;
        bool? libraryEnabled = null;
        if (useExplicitProfile)
        {
            if (explicitProfileFolder != null)
            {
                var match = profiles.FirstOrDefault(p => p.FolderName == explicitProfileFolder);
                if (match != null)
                {
                    profileFolder = match.FolderName;
                    libraryEnabled = match.LibraryEnabled;
                }
            }
        }
        else if (FactionProfileStore.TryGetLastPlayedProfileChoice(root, out var lastFolder, out bool explicitNone))
        {
            if (!explicitNone && lastFolder != null)
            {
                var match = profiles.FirstOrDefault(p => p.FolderName == lastFolder);
                if (match != null)
                {
                    profileFolder = match.FolderName;
                    libraryEnabled = match.LibraryEnabled;
                }
            }
        }
        else if (_uiState.WindowManager.TryGetUniqueWindow<NewGameMenu>(out var existing) && existing._selectedProfileFolder != null)
        {
            profileFolder = existing._selectedProfileFolder;
            libraryEnabled = existing._profileLibraryEnabled;
        }
        else if (profiles.Count > 0)
        {
            profileFolder = profiles[0].FolderName;
            libraryEnabled = profiles[0].LibraryEnabled;
        }

        LaunchQuickstart(onShown, onFailed, profileFolder, libraryEnabled);
    }

    private static void LaunchQuickstart(Action? onShown, Action<string>? onFailed, string? profileFolder, bool? profileLibraryEnabled)
    {
        var lifecycle = _uiState.Lifecycle;
        if (lifecycle == null)
        {
            onFailed?.Invoke("Quickstart: could not create the game.");
            return;
        }
        try
        {
            FactionProfileStore.SetLastPlayedProfileFolder(FactionProfileModal.GetProfilesRootPath(), profileFolder);
        }
        catch { }
        // The seed this screen shows (typed or rerolled), or the default if the screen was never opened.
        int seed = _uiState.WindowManager.TryGetUniqueWindow<NewGameMenu>(out var screen) ? screen._masterSeed : NewGameRequests.DefaultMasterSeed;
        var galaxy = screen?._galaxy.Clone();
        int? galaxySize = screen != null && screen._galaxySize > 0 ? screen._galaxySize : null;
        LoadingScreen.Start("Quickstart", $"Default start  ·  seed {seed}",
            () => lifecycle.PrepareQuickstart(seed, galaxy, galaxySize, profileFolder, profileLibraryEnabled),
            onShown, onFailed, "Quickstart: could not create the game.");
    }
}

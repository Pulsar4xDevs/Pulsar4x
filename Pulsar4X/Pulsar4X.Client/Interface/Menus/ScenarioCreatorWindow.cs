using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// The scenario creator, opened from New game. It edits a <see cref="ScenarioDraft"/> on top of a
/// shipped base scenario and saves it through <see cref="GlobalUIState.Scenarios"/>. This window
/// holds only the edit buffers; reading and writing scenarios is the store's work.
/// </summary>
public class ScenarioCreatorWindow : UniquePulsarGuiWindow<ScenarioCreatorWindow>
{
    private const uint NAME_LENGTH = 64;
    private const uint DESCRIPTION_LENGTH = 1024;
    private const uint FACTION_NAME_LENGTH = ScenarioRandomiser.FactionNameBytes;
    private const uint FACTION_ABBREVIATION_LENGTH = ScenarioRandomiser.FactionAbbreviationBytes;
    private const string RandomSystem = ScenarioRandomiser.RandomSystem;

    ScenarioDraft? _draft;
    NewGameCatalog? _catalog;
    /// <summary>The base scenario's start species, which the stat roll spreads around.</summary>
    RaceDraft _baseRace = new ();
    /// <summary>How many times each part's button was pressed since the seed last changed.</summary>
    readonly Dictionary<ScenarioRandomPart, int> _rolls = new ();
    IReadOnlyList<ScenarioOption> _shippedScenarios = Array.Empty<ScenarioOption>();
    IReadOnlyList<ScenarioOption> _userScenarios = Array.Empty<ScenarioOption>();

    string _name = "";
    string _description = "";
    string _author = "";
    string _factionName = "";
    string _factionAbbreviation = "";
    string _raceName = "";
    ScenarioPortraitOptions? _portraits;
    int _portraitPreviewIndex;

    string _status = "";
    string _errorMessage = "";

    private ScenarioCreatorWindow()
    {
    }

    internal static ScenarioCreatorWindow GetInstance()
    {
        if (_uiState.TryGetUniqueWindow<ScenarioCreatorWindow>(out var window))
            return window;

        return _uiState.AddUniqueWindow(new ScenarioCreatorWindow());
    }

    /// <summary>Opens the window on a new draft over the default shipped scenario.</summary>
    internal void OpenNew()
    {
        SetActive(true);
        RefreshLists();
        _status = "";
        _errorMessage = "";
        var pick = _shippedScenarios.FirstOrDefault(s => s.DefaultEnabled) ?? _shippedScenarios.FirstOrDefault();
        if (pick == null)
        {
            _draft = null;
            _catalog = null;
            _errorMessage = "No shipped scenario is installed to build on.";
            return;
        }
        StartDraft(pick.Id, null);
    }

    /// <summary>Opens the window on the user scenario saved in <paramref name="folderName"/>.</summary>
    internal void OpenForEdit(string folderName)
    {
        SetActive(true);
        RefreshLists();
        _status = "";
        _errorMessage = "";
        LoadDraft(folderName);
    }

    internal override void Display()
    {
        if (!IsActive) return;

        var viewport = new Vector2(_uiState.ViewPort.Size.Width, _uiState.ViewPort.Size.Height);
        var openSize = new Vector2(Math.Min(640f, viewport.X - 40f), Math.Min(600f, viewport.Y - 40f));
        ImGui.SetNextWindowSize(openSize, ImGuiCond.Appearing);
        ImGui.SetNextWindowPos((viewport - openSize) / 2f, ImGuiCond.Appearing);
        using (var w = Window.Scope("Scenario Creator", ref IsActive, _flags | ImGuiWindowFlags.NoCollapse))
        {
            if (w.Visible)
                DisplayContent();
        }
    }

    private void DisplayContent()
    {
        if (_uiState.Scenarios == null)
        {
            ImGui.TextWrapped("The scenario creator is not available in this build.");
            return;
        }

        if (!string.IsNullOrEmpty(_errorMessage))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
            ImGui.TextWrapped(_errorMessage);
            ImGui.PopStyleColor();
        }
        if (!string.IsNullOrEmpty(_status))
            ImGui.TextWrapped(_status);

        if (_draft != null)
            DisplayDraft(_draft);

        ImGui.NewLine();
        DisplayHelpers.Header("LOAD");
        if (ImGui.Button("New scenario"))
            OpenNew();
        if (_userScenarios.Count == 0)
            ImGui.TextDisabled("No saved scenarios yet.");
        foreach (var scenario in _userScenarios)
        {
            string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(scenario.ManifestPath) ?? "");
            if (ImGui.Selectable(scenario.Name + " (" + folder + ")###load-" + scenario.Id, _draft?.Namespace == scenario.Id))
            {
                _status = "";
                _errorMessage = "";
                LoadDraft(folder);
            }
        }
    }

    private void DisplayDraft(ScenarioDraft draft)
    {
        DisplayHelpers.Header("SCENARIO");
        ImGui.InputText("Name", ref _name, NAME_LENGTH);
        ImGui.InputText("Author", ref _author, NAME_LENGTH);
        ImGui.InputTextMultiline("Description", ref _description, DESCRIPTION_LENGTH, new Vector2(0, 60));
        if (!string.IsNullOrEmpty(draft.FolderName))
            ImGui.TextDisabled("Folder: " + draft.FolderName + "   Id: " + draft.Namespace);

        var baseScenario = _shippedScenarios.FirstOrDefault(s => s.Id == draft.BaseScenarioId);
        if (ImGui.BeginCombo("Base scenario", baseScenario?.Name ?? draft.BaseScenarioId))
        {
            foreach (var scenario in _shippedScenarios)
            {
                if (ImGui.Selectable(scenario.Name + "###base-" + scenario.Id, scenario.Id == draft.BaseScenarioId)
                    && scenario.Id != draft.BaseScenarioId)
                {
                    StartDraft(scenario.Id, draft);
                }
            }
            ImGui.EndCombo();
        }

        _portraits ??= ScenarioPortraitOptions.From(PortraitRenderer.Catalog);

        ImGui.NewLine();
        DisplayHelpers.Header("RANDOMISE");
        int seed = draft.RandomSeed;
        if (ImGui.InputInt("Random seed", ref seed))
        {
            draft.RandomSeed = seed;
            _rolls.Clear();
        }
        if (ImGui.Button("New seed"))
        {
            draft.RandomSeed = ScenarioRandomiser.NextSeed(draft.RandomSeed);
            _rolls.Clear();
        }
        ImGui.SameLine();
        if (ImGui.Button("Roll from seed"))
            Randomise(draft, () => ScenarioRandomiser.RollAll(draft, _baseRace, _catalog, _portraits.PackIds));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Every part from this seed; the same seed always gives the same scenario.");
        ImGui.SameLine();
        if (ImGui.Button("Randomise all"))
        {
            Randomise(draft, () => ScenarioRandomiser.RandomiseAll(draft, _baseRace, _catalog, _portraits.PackIds));
            _rolls.Clear();
        }

        ImGui.NewLine();
        DisplayHelpers.Header("START");
        if (_catalog == null)
        {
            ImGui.TextWrapped("The base scenario could not be loaded, so the start cannot be edited.");
        }
        else
        {
            DisplayStart(draft, _catalog);
            var catalog = _catalog;
            if (ImGui.Button("Start###random-start"))
                Randomise(draft, () => ScenarioRandomiser.RandomiseStart(draft, catalog, NextRoll(ScenarioRandomPart.Start)));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A random start system, body and colony.");
        }

        ImGui.NewLine();
        DisplayHelpers.Header("RACE");
        bool raceValid = DisplayRace(draft.Race);

        ImGui.NewLine();
        DisplayHelpers.Header("CORPORATION");
        ImGui.InputText("Corporation Name", ref _factionName, FACTION_NAME_LENGTH);
        ImGui.InputText("Corporation Abbreviation", ref _factionAbbreviation, FACTION_ABBREVIATION_LENGTH);

        ImGui.NewLine();
        if (!raceValid)
            ImGui.BeginDisabled();
        if (ImGui.Button("Save"))
            Save(draft, RefreshNewGame);
        ImGui.SameLine();
        if (ImGui.Button("Save and play"))
            Save(draft, OpenNewGameOn);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Save, close the creator and open New game with this scenario selected.");
        if (!raceValid)
        {
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.TextDisabled("Fix the race to save.");
        }
    }

    /// <summary>The race fields and their problems; true when the race can be saved.</summary>
    private bool DisplayRace(RaceDraft race)
    {
        if (ImGui.InputText("Race name", ref _raceName, RaceDraftRules.NameBytes))
            race.Name = _raceName;
        ImGui.SameLine();
        if (ImGui.Button("Name###random-name"))
            Randomise(_draft!, () => ScenarioRandomiser.RandomiseName(_draft!, NextRoll(ScenarioRandomPart.Name)));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A random race name, corporation name and abbreviation.");

        _portraits ??= ScenarioPortraitOptions.From(PortraitRenderer.Catalog);
        DisplayPortraitPicker(race, _portraits, _draft?.RandomSeed ?? 0);
        if (_portraits.Available)
        {
            var packIds = _portraits.PackIds;
            ImGui.SameLine();
            if (ImGui.Button("Portrait###random-portrait"))
                Randomise(_draft!, () => ScenarioRandomiser.RandomisePortrait(_draft!, packIds, NextRoll(ScenarioRandomPart.Portrait)));
        }

        var gases = _catalog?.Gases ?? Array.Empty<CatalogOption>();
        string gasPreview = gases.FirstOrDefault(g => g.Id == race.BreathableGasSymbol) is { } gas
            ? gas.Name + " (" + gas.Id + ")"
            : race.BreathableGasSymbol;
        if (ImGui.BeginCombo("Breathes", gasPreview))
        {
            foreach (var option in gases)
            {
                if (ImGui.Selectable(option.Name + " (" + option.Id + ")###gas-" + option.Id, option.Id == race.BreathableGasSymbol))
                    race.BreathableGasSymbol = option.Id;
            }
            ImGui.EndCombo();
        }
        if (_catalog != null)
        {
            var catalog = _catalog;
            ImGui.SameLine();
            if (ImGui.Button("Gas###random-gas"))
                Randomise(_draft!, () => ScenarioRandomiser.RandomiseGas(_draft!, catalog, NextRoll(ScenarioRandomPart.Gas)));
        }

        double min = race.GravityMinimum, ideal = race.GravityIdeal, max = race.GravityMaximum;
        if (RangeDrags("Gravity", "m/s²", 0.05f, ref min, ref ideal, ref max, RaceDraftRules.GravityLower, RaceDraftRules.GravityUpper))
        {
            race.GravityMinimum = min;
            race.GravityIdeal = ideal;
            race.GravityMaximum = max;
        }

        min = race.PressureMinimum; ideal = race.PressureIdeal; max = race.PressureMaximum;
        if (RangeDrags("Pressure", "atm", 0.01f, ref min, ref ideal, ref max, RaceDraftRules.PressureLower, RaceDraftRules.PressureUpper))
        {
            race.PressureMinimum = min;
            race.PressureIdeal = ideal;
            race.PressureMaximum = max;
        }

        min = race.TemperatureMinimum; ideal = race.TemperatureIdeal; max = race.TemperatureMaximum;
        if (RangeDrags("Temperature", "°C", 0.5f, ref min, ref ideal, ref max, RaceDraftRules.TemperatureLower, RaceDraftRules.TemperatureUpper))
        {
            race.TemperatureMinimum = min;
            race.TemperatureIdeal = ideal;
            race.TemperatureMaximum = max;
        }
        if (ImGui.Button("Stats###random-stats"))
            Randomise(_draft!, () => ScenarioRandomiser.RandomiseStats(_draft!, _baseRace, NextRoll(ScenarioRandomPart.Stats)));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Random gravity, pressure and temperature around the base species. The base start body stays livable.");

        // Without a catalog there is no gas list to check against; the store still checks it on save.
        // An unknown portrait pack is a problem, so the player picks one. With no packs loaded
        // there is nothing to pick from and the check is skipped (the game shows human faces).
        var problems = RaceDraftRules.Validate(race, _catalog?.Gases.Select(g => g.Id), _portraits.PackIds);
        if (problems.Count > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
            foreach (var problem in problems)
                ImGui.TextWrapped(problem);
            ImGui.PopStyleColor();
        }
        return problems.Count == 0;
    }

    /// <summary>The portrait pack combo, its author and licence, and three preview faces.
    /// Only the pack id is kept; "Other faces" changes the preview seeds and nothing else.</summary>
    private void DisplayPortraitPicker(RaceDraft race, ScenarioPortraitOptions portraits, int randomSeed)
    {
        if (!portraits.Available)
        {
            ImGui.BeginDisabled();
            if (ImGui.BeginCombo("Portraits", race.PortraitPack))
                ImGui.EndCombo();
            ImGui.EndDisabled();
            ImGui.TextDisabled("No portrait packs were found in Resources/Portraits; the pack stays '" + race.PortraitPack + "'.");
            return;
        }

        var (shown, known) = portraits.Resolve(race.PortraitPack);
        string preview = known ? shown!.Name : "Unknown '" + race.PortraitPack + "'";
        if (ImGui.BeginCombo("Portraits", preview))
        {
            foreach (var option in portraits.Packs)
            {
                bool selected = known && option.Id == shown!.Id;
                if (ImGui.Selectable(option.Name + "###portrait-" + option.Id, selected))
                    race.PortraitPack = option.Id;
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if (!known)
            ImGui.TextDisabled("This pack is not installed, so the game would show " + shown!.Name + " faces. Pick a pack to save.");
        else if (!string.IsNullOrEmpty(shown!.Author) || !string.IsNullOrEmpty(shown.License))
            ImGui.TextDisabled("By " + (string.IsNullOrEmpty(shown.Author) ? "unknown" : shown.Author)
                + (string.IsNullOrEmpty(shown.License) ? "" : "   Licence: " + shown.License));

        var renderer = PortraitRenderer.For(_uiState);
        var seeds = ScenarioPortraitOptions.PreviewSeeds(randomSeed, _portraitPreviewIndex);
        for (int i = 0; i < seeds.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            renderer.Draw(seeds[i], PortraitRoles.Civilian, PortraitIdentity.DefaultFactionColour, PortraitRenderer.LargeSize, shown!.Id);
        }
        if (ImGui.Button("Other faces"))
            _portraitPreviewIndex++;
    }

    /// <summary>Ideal, Min and Max drags on one row. A changed value is kept and the other two
    /// move to keep Min ≤ Ideal ≤ Max inside lower…upper. True when any value changed.</summary>
    private static bool RangeDrags(string label, string unit, float speed,
        ref double min, ref double ideal, ref double max, double lower, double upper)
    {
        string format = "%.2f " + unit;
        float width = Math.Max(60f, (ImGui.CalcItemWidth() - 2 * ImGui.GetStyle().ItemInnerSpacing.X) / 3f);
        bool changed = false;
        RangeEdge edge = RangeEdge.Ideal;

        float idealBuffer = (float)ideal;
        ImGui.SetNextItemWidth(width);
        if (ImGui.DragFloat("##" + label + "-ideal", ref idealBuffer, speed, (float)lower, (float)upper, "Ideal " + format))
        {
            ideal = idealBuffer;
            edge = RangeEdge.Ideal;
            changed = true;
        }
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        float minBuffer = (float)min;
        ImGui.SetNextItemWidth(width);
        if (ImGui.DragFloat("##" + label + "-min", ref minBuffer, speed, (float)lower, (float)upper, "Min " + format))
        {
            min = minBuffer;
            edge = RangeEdge.Minimum;
            changed = true;
        }
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        float maxBuffer = (float)max;
        ImGui.SetNextItemWidth(width);
        if (ImGui.DragFloat("##" + label + "-max", ref maxBuffer, speed, (float)lower, (float)upper, "Max " + format))
        {
            max = maxBuffer;
            edge = RangeEdge.Maximum;
            changed = true;
        }
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        ImGui.Text(label);

        if (changed)
            RaceDraftRules.Normalize(ref min, ref ideal, ref max, edge, lower, upper);
        return changed;
    }

    private void DisplayStart(ScenarioDraft draft, NewGameCatalog catalog)
    {
        var system = catalog.Systems.FirstOrDefault(s => s.Id == draft.System);
        string systemPreview = draft.System == RandomSystem ? "Random system" : system?.Name ?? draft.System;
        if (ImGui.BeginCombo("System", systemPreview))
        {
            if (ImGui.Selectable("Random system", draft.System == RandomSystem))
            {
                draft.System = RandomSystem;
                draft.Body = "";
            }
            foreach (var option in catalog.Systems.Where(s => s.StartingBodies.Count > 0))
            {
                if (ImGui.Selectable(option.Name + "###system-" + option.Id, option.Id == draft.System))
                {
                    draft.System = option.Id;
                    if (option.StartingBodies.All(b => b.Id != draft.Body))
                        draft.Body = option.StartingBodies[0].Id;
                }
            }
            ImGui.EndCombo();
        }

        if (draft.System != RandomSystem)
        {
            var bodies = system?.StartingBodies ?? Array.Empty<CatalogOption>();
            string bodyPreview = bodies.FirstOrDefault(b => b.Id == draft.Body)?.Name ?? draft.Body;
            if (ImGui.BeginCombo("Body", bodyPreview))
            {
                foreach (var body in bodies)
                {
                    if (ImGui.Selectable(body.Name + "###body-" + body.Id, body.Id == draft.Body))
                        draft.Body = body.Id;
                }
                ImGui.EndCombo();
            }
        }

        string colony = draft.Colony;
        if (OptionCombo("Colony", catalog.Colonies, ref colony))
            draft.Colony = colony;
        string theme = draft.Theme;
        if (OptionCombo("Theme", catalog.Themes, ref theme))
            draft.Theme = theme;

        int funds = draft.StartingFunds;
        if (ImGui.InputInt("Starting funds", ref funds, 100_000, 1_000_000))
            draft.StartingFunds = Math.Max(0, funds);
        int maxSystems = draft.MaxSystems;
        if (ImGui.InputInt("Max systems", ref maxSystems))
            draft.MaxSystems = Math.Max(1, maxSystems);
        bool eleStart = draft.EleStart;
        if (ImGui.Checkbox("End-of-life start", ref eleStart))
            draft.EleStart = eleStart;
    }

    private static bool OptionCombo(string label, IReadOnlyList<CatalogOption> options, ref string selectedId)
    {
        string current = selectedId;
        bool changed = false;
        string preview = options.FirstOrDefault(o => o.Id == current)?.Name ?? current;
        if (ImGui.BeginCombo(label, preview))
        {
            foreach (var option in options)
            {
                if (ImGui.Selectable(option.Name + "###" + label + "-" + option.Id, option.Id == selectedId))
                {
                    selectedId = option.Id;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    private void RefreshLists()
    {
        try
        {
            _shippedScenarios = (_uiState.Lifecycle?.GetAvailableScenarios() ?? Array.Empty<ScenarioOption>())
                .Where(s => !s.IsUser).ToList();
            _userScenarios = _uiState.Scenarios?.List() ?? Array.Empty<ScenarioOption>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to list scenarios: {ex}");
            _errorMessage = $"Could not list scenarios: {ex.Message}";
        }
    }

    /// <summary>The installed mods a base scenario requires; the store pulls in their dependencies.</summary>
    private List<string> RequiredModPaths(string baseScenarioId)
    {
        var baseScenario = _shippedScenarios.FirstOrDefault(s => s.Id == baseScenarioId);
        if (baseScenario == null || _uiState.Lifecycle == null)
            return new List<string>();
        return _uiState.Lifecycle.GetAvailableMods()
            .Where(m => baseScenario.RequiredMods.Contains(m.Namespace))
            .Select(m => m.ManifestPath)
            .ToList();
    }

    /// <summary>A new draft on <paramref name="baseScenarioId"/>. When <paramref name="keep"/> is
    /// given (the base was changed), its name, text, seed and folder carry over.</summary>
    private void StartDraft(string baseScenarioId, ScenarioDraft? keep)
    {
        if (_uiState.Scenarios == null)
            return;

        try
        {
            var (draft, catalog) = _uiState.Scenarios.NewDraft(RequiredModPaths(baseScenarioId), baseScenarioId);
            if (keep != null)
            {
                CopyBuffersTo(keep);
                draft.Name = keep.Name;
                draft.Description = keep.Description;
                draft.Author = keep.Author;
                draft.Version = keep.Version;
                draft.FolderName = keep.FolderName;
                draft.Namespace = keep.Namespace;
                draft.RandomSeed = keep.RandomSeed;
            }
            SetDraft(draft, catalog, draft.Race.Copy());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to load the base scenario: {ex}");
            _errorMessage = $"Could not load the base scenario: {ex.Message}";
        }
    }

    private void LoadDraft(string folderName)
    {
        if (_uiState.Scenarios == null)
            return;

        ScenarioDraft draft;
        try
        {
            draft = _uiState.Scenarios.Load(folderName);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to load {folderName}: {ex}");
            _errorMessage = $"Could not load the scenario: {ex.Message}";
            return;
        }

        NewGameCatalog? catalog = null;
        RaceDraft baseRace = draft.Race.Copy();
        try
        {
            var baseDraft = _uiState.Scenarios.NewDraft(RequiredModPaths(draft.BaseScenarioId), draft.BaseScenarioId);
            catalog = baseDraft.Catalog;
            baseRace = baseDraft.Draft.Race;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to load the base of {folderName}: {ex}");
            _errorMessage = $"Could not load the base scenario '{draft.BaseScenarioId}': {ex.Message}";
        }
        SetDraft(draft, catalog, baseRace);
    }

    private void SetDraft(ScenarioDraft draft, NewGameCatalog? catalog, RaceDraft baseRace)
    {
        _draft = draft;
        _catalog = catalog;
        _baseRace = baseRace;
        _rolls.Clear();
        _name = draft.Name;
        _description = draft.Description;
        _author = draft.Author;
        _factionName = draft.FactionName;
        _factionAbbreviation = draft.FactionAbbreviation;
        _raceName = draft.Race.Name;
    }

    /// <summary>The next roll of <paramref name="part"/>'s button since the seed last changed
    /// (roll 0 is the one "Randomise all" and "Roll from seed" use).</summary>
    private int NextRoll(ScenarioRandomPart part)
    {
        _rolls.TryGetValue(part, out int roll);
        roll++;
        _rolls[part] = roll;
        return roll;
    }

    /// <summary>Runs a randomise step on the draft, keeping what was typed into the buffers and
    /// showing the names the step may have changed.</summary>
    private void Randomise(ScenarioDraft draft, Action roll)
    {
        CopyBuffersTo(draft);
        roll();
        _factionName = draft.FactionName;
        _factionAbbreviation = draft.FactionAbbreviation;
        _raceName = draft.Race.Name;
    }

    private void CopyBuffersTo(ScenarioDraft draft)
    {
        draft.Name = _name;
        draft.Description = _description;
        draft.Author = _author;
        draft.FactionName = _factionName;
        draft.FactionAbbreviation = _factionAbbreviation;
        draft.Race.Name = _raceName;
    }

    /// <summary>Saves the draft; on success <paramref name="afterSave"/> gets its namespace.
    /// A failed save shows its error here and does nothing else.</summary>
    private void Save(ScenarioDraft draft, Action<string> afterSave)
    {
        if (_uiState.Scenarios == null)
            return;

        CopyBuffersTo(draft);
        var result = ScenarioSaveAndPlay.Save(_uiState.Scenarios, draft, afterSave);
        if (!result.Saved)
        {
            _errorMessage = result.Error!;
            return;
        }

        _errorMessage = "";
        _status = "Saved to " + result.ManifestPath;
        RefreshLists();
    }

    /// <summary>After Save: New game, if it was ever opened, reloads its list and selects the
    /// saved scenario (when hidden, it does so the next time it shows, so its list is not stale).</summary>
    private void RefreshNewGame(string scenarioId)
    {
        if (_uiState.TryGetUniqueWindow<NewGameMenu>(out var newGame))
            newGame.RefreshScenarios(scenarioId);
    }

    /// <summary>After Save and play: New game opens (or stays open) with the saved scenario
    /// selected, and the creator closes. When New game was closed meanwhile, the main menu
    /// hides, as it does when New game opens from it.</summary>
    private void OpenNewGameOn(string scenarioId)
    {
        var newGame = NewGameMenu.GetInstance();
        newGame.RefreshScenarios(scenarioId);
        if (!newGame.GetActive())
        {
            newGame.SetActive(true);
            MainMenuItems.GetInstance().SetActive(false);
        }
        IsActive = false;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Newtonsoft.Json;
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

    private const uint DESIGN_ID_LENGTH = 64;
    /// <summary>The base scenario's templates, designs, armor, colonies and factions; null when
    /// they could not be loaded (designs are then checked only on save).</summary>
    ScenarioDesignCatalog? _designCatalog;
    string _designCatalogError = "";
    string _newTemplateId = "";
    string _copyBaseShipId = "";

    string _status = "";
    string _errorMessage = "";
    /// <summary>The start score, rescored in the background a moment after each change to the draft.</summary>
    readonly ScenarioScoreScheduler _scorer = new();

    private ScenarioCreatorWindow()
    {
    }

    internal static ScenarioCreatorWindow GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<ScenarioCreatorWindow>(out var window))
            return window;

        return _uiState.WindowManager.AddUniqueWindow(new ScenarioCreatorWindow());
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

    /// <summary>Dev autotest only: the draft being edited.</summary>
    internal ScenarioDraft? AutotestDraft => _draft;

    /// <summary>Dev autotest only: a scroll position (0 top, 1 bottom) applied on the next frame; null leaves scrolling alone.</summary>
    internal float? AutotestScroll { get; set; }

    /// <summary>Dev autotest only: types the scenario name and description, as the text boxes would.</summary>
    internal void AutotestSetName(string name, string description)
    {
        _name = name;
        _description = description;
    }

    /// <summary>Dev autotest only: the same as pressing Randomise all.</summary>
    internal void AutotestRandomiseAll()
    {
        if (_draft == null)
            return;
        Randomise(_draft, () => ScenarioRandomiser.RandomiseAll(_draft, _baseRace, _catalog, _portraits?.PackIds ?? Array.Empty<string>()));
        _rolls.Clear();
    }

    /// <summary>Dev autotest only: the same as pressing Save and play.</summary>
    internal void AutotestSaveAndPlay()
    {
        if (_draft != null)
            Save(_draft, OpenNewGameOn);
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
            if (AutotestScroll is float scroll)
            {
                ImGui.SetScrollY(scroll * ImGui.GetScrollMaxY());
                AutotestScroll = null;
            }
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
            PlainText.Wrapped(_errorMessage);
            ImGui.PopStyleColor();
        }
        if (!string.IsNullOrEmpty(_status))
            PlainText.Wrapped(_status);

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
            PlainText.Disabled("Folder: " + draft.FolderName + "   Id: " + draft.Namespace);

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
        DisplayHelpers.Header("DESIGNS");
        bool designsValid = DisplayDesigns(draft.Designs);

        ImGui.NewLine();
        DisplayHelpers.Header(ScenarioScore.Heading.ToUpperInvariant());
        DisplayScore(draft);

        ImGui.NewLine();
        bool canSave = raceValid && designsValid;
        if (!canSave)
            ImGui.BeginDisabled();
        if (ImGui.Button("Save"))
            Save(draft, RefreshNewGame);
        ImGui.SameLine();
        if (ImGui.Button("Save and play"))
            Save(draft, OpenNewGameOn);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Save, close the creator and open New game with this scenario selected.");
        if (!canSave)
        {
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (!raceValid && !designsValid)
                ImGui.TextDisabled("Fix the race and the designs to save.");
            else if (!raceValid)
                ImGui.TextDisabled("Fix the race to save.");
            else
                ImGui.TextDisabled("Fix the designs to save.");
        }
    }

    /// <summary>Backlog 23: the start score, rescored on a background thread a moment after each change
    /// (<see cref="ScenarioScoreScheduler"/>), with "Score the start" as a manual fallback. While it
    /// rescores, the previous score shows greyed. Not while a game is loaded: building a start clears the
    /// engine's process-wide event singletons the running game uses. A score only: it never disables Save.</summary>
    private void DisplayScore(ScenarioDraft draft)
    {
        PlainText.Disabled(ScenarioScore.NotCapNote);
        var scenarios = _uiState.Scenarios;
        bool gameLoaded = _uiState.IsGameLoaded;
        double now = ImGui.GetTime();
        // The draft as text: a change to it restarts the debounce, and the copy scored is made from it here,
        // on the UI thread, so the background build never reads the draft while it is edited.
        string draftText = JsonConvert.SerializeObject(draft);
        _scorer.Observe(now, draftText, scenarios != null && !gameLoaded, () =>
        {
            var copy = JsonConvert.DeserializeObject<ScenarioDraft>(draftText)!;
            copy.FactionName = _factionName;
            copy.FactionAbbreviation = _factionAbbreviation;
            var modPaths = RequiredModPaths(copy.BaseScenarioId);
            return () => ScenarioScore.Compute(scenarios!, modPaths, copy);
        });

        if (gameLoaded)
            ImGui.BeginDisabled();
        if (ImGui.Button("Score the start"))
            _scorer.ScoreNow(now);
        if (gameLoaded)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            PlainText.Tooltip(gameLoaded ? ScenarioScore.GameLoadedNote : ScenarioScore.ButtonTooltip);

        var score = _scorer.Score;
        bool computing = _scorer.IsComputing;
        if (gameLoaded)
            PlainText.Disabled(ScenarioScore.GameLoadedNote);
        else if (computing)
            PlainText.Disabled(score == null ? ScenarioScore.Scoring : ScenarioScore.Rescoring);

        if (score == null)
        {
            if (!gameLoaded && !computing)
                PlainText.Disabled(ScenarioScore.NotScoredYet);
            return;
        }
        if (computing)
            ImGui.BeginDisabled();
        if (score.Valuation == null)
            PlainText.Wrapped(score.Error ?? ScenarioScore.Fallback);
        else
            LedgerWindow.DrawAssetsValuation(score.Valuation, "scenario-score");
        if (computing)
            ImGui.EndDisabled();
    }

    /// <summary>Component designs, ship designs, and what each base colony and faction starts
    /// with, then every problem <see cref="ScenarioDesignRules.Validate"/> finds. True when the
    /// designs can be saved (or cannot be checked here; the store checks them on save).</summary>
    private bool DisplayDesigns(ScenarioDesignsDraft designs)
    {
        if (_designCatalog == null)
        {
            PlainText.Wrapped("The base scenario's designs could not be loaded" +
                (string.IsNullOrEmpty(_designCatalogError) ? "" : " (" + _designCatalogError + ")") +
                ", so they cannot be edited here. Designs already in this scenario are kept and checked when it is saved.");
            return true;
        }

        var catalog = _designCatalog;
        ImGui.TextDisabled("Designs with a base id replace that base design. Unticked colonies and factions keep their base designs.");
        if (ImGui.CollapsingHeader("Component designs (" + designs.ComponentDesigns.Count + ")###component-designs"))
            DisplayComponentDesigns(designs, catalog);
        if (ImGui.CollapsingHeader("Ship designs (" + designs.ShipDesigns.Count + ")###ship-designs"))
            DisplayShipDesigns(designs, catalog);
        if (ImGui.CollapsingHeader("Starting colonies and factions (" + designs.Owners.Count + " changed)###owners"))
            DisplayOwners(designs, catalog);

        var problems = ScenarioDesignRules.Validate(designs, catalog);
        if (problems.Count > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
            foreach (var problem in problems)
                PlainText.Wrapped(problem);
            ImGui.PopStyleColor();
        }
        return problems.Count == 0;
    }

    private void DisplayComponentDesigns(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
    {
        if (ImGui.BeginCombo("Template###new-component-template", _newTemplateId == "" ? "Pick a template" : _newTemplateId))
        {
            foreach (var templateId in catalog.Templates.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (ImGui.Selectable(templateId + "###new-template-" + templateId, templateId == _newTemplateId))
                    _newTemplateId = templateId;
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (_newTemplateId == "")
            ImGui.BeginDisabled();
        if (ImGui.Button("Add component design"))
            ScenarioDesignEditor.AddComponentDesign(designs, catalog, _newTemplateId);
        if (_newTemplateId == "")
            ImGui.EndDisabled();

        ComponentDesignDraft? removeDesign = null;
        for (int i = 0; i < designs.ComponentDesigns.Count; i++)
        {
            var design = designs.ComponentDesigns[i];
            ImGui.PushID("component-design-" + i);
            ImGui.Separator();

            string id = design.Id;
            if (ImGui.InputText("Id", ref id, DESIGN_ID_LENGTH))
                design.Id = id;
            if (catalog.ComponentDesignIds.Contains(design.Id))
                PlainText.Disabled("Replaces the base design '" + design.Id + "'.");
            string name = design.Name;
            if (ImGui.InputText("Name", ref name, DESIGN_ID_LENGTH))
                design.Name = name;

            string templatePreview = catalog.Templates.ContainsKey(design.TemplateId)
                ? design.TemplateId
                : "Unknown '" + design.TemplateId + "'";
            if (ImGui.BeginCombo("Template", templatePreview))
            {
                foreach (var templateId in catalog.Templates.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    if (ImGui.Selectable(templateId + "###template-" + templateId, templateId == design.TemplateId))
                        ScenarioDesignEditor.SetTemplate(design, templateId, catalog);
                }
                ImGui.EndCombo();
            }

            DesignPropertyDraft? removeProperty = null;
            for (int j = 0; j < design.Properties.Count; j++)
            {
                var property = design.Properties[j];
                ImGui.PushID("property-" + j);
                double value = property.Value;
                if (ImGui.InputDouble(property.Key, ref value))
                    property.Value = value;
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                    removeProperty = property;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Use the template's default for this property.");
                ImGui.PopID();
            }
            if (removeProperty != null)
                design.Properties.Remove(removeProperty);

            var unset = ScenarioDesignEditor.UnsetProperties(design, catalog);
            if (unset.Count > 0 && ImGui.BeginCombo("Set property", "Pick a property"))
            {
                foreach (var key in unset)
                {
                    if (ImGui.Selectable(key + "###set-" + key))
                        design.Properties.Add(new DesignPropertyDraft { Key = key });
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A property that is not set keeps the template's default.");

            if (ImGui.Button("Remove component design"))
                removeDesign = design;
            ImGui.PopID();
        }
        if (removeDesign != null)
            designs.ComponentDesigns.Remove(removeDesign);
    }

    private void DisplayShipDesigns(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
    {
        if (ImGui.Button("New ship design"))
            ScenarioDesignEditor.AddShipDesign(designs, catalog);

        string copyPreview = catalog.BaseShipDesigns.TryGetValue(_copyBaseShipId, out var copySource)
            ? copySource.Name + " (" + _copyBaseShipId + ")"
            : "Pick a base design";
        if (ImGui.BeginCombo("Base design###copy-base-ship", copyPreview))
        {
            foreach (var (baseId, baseShip) in catalog.BaseShipDesigns.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                if (ImGui.Selectable(baseShip.Name + " (" + baseId + ")###copy-" + baseId, baseId == _copyBaseShipId))
                    _copyBaseShipId = baseId;
            }
            ImGui.EndCombo();
        }
        bool hasCopySource = copySource != null;
        bool alreadyTweaked = designs.ShipDesigns.Any(s => s.Id == _copyBaseShipId);
        if (!hasCopySource || alreadyTweaked)
            ImGui.BeginDisabled();
        if (ImGui.Button("Tweak"))
            ScenarioDesignEditor.CopyBaseShipDesign(designs, catalog, _copyBaseShipId, keepId: true);
        if (!hasCopySource || alreadyTweaked)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Edit this base design in place: every colony, faction and ship using it gets the change.");
        ImGui.SameLine();
        if (!hasCopySource)
            ImGui.BeginDisabled();
        if (ImGui.Button("Copy as a new design"))
            ScenarioDesignEditor.CopyBaseShipDesign(designs, catalog, _copyBaseShipId, keepId: false);
        if (!hasCopySource)
            ImGui.EndDisabled();

        var componentIds = ScenarioDesignEditor.ComponentDesignIds(designs, catalog);
        var armorIds = catalog.ArmorIds.OrderBy(a => a, StringComparer.Ordinal).ToList();
        ShipDesignDraft? removeShip = null;
        for (int i = 0; i < designs.ShipDesigns.Count; i++)
        {
            var ship = designs.ShipDesigns[i];
            ImGui.PushID("ship-design-" + i);
            ImGui.Separator();

            string id = ship.Id;
            if (ImGui.InputText("Id", ref id, DESIGN_ID_LENGTH))
                ship.Id = id;
            if (catalog.ShipDesignIds.Contains(ship.Id))
                PlainText.Disabled("Replaces the base design '" + ship.Id + "'.");
            string name = ship.Name;
            if (ImGui.InputText("Name", ref name, DESIGN_ID_LENGTH))
                ship.Name = name;

            if (ImGui.BeginCombo("Armor", catalog.ArmorIds.Contains(ship.ArmorId) ? ship.ArmorId : "Unknown '" + ship.ArmorId + "'"))
            {
                foreach (var armorId in armorIds)
                {
                    if (ImGui.Selectable(armorId + "###armor-" + armorId, armorId == ship.ArmorId))
                        ship.ArmorId = armorId;
                }
                ImGui.EndCombo();
            }
            int thickness = ship.ArmorThickness;
            if (ImGui.InputInt("Side armor thickness", ref thickness))
                ship.ArmorThickness = Math.Max(0, thickness);
            int topBottom = ship.ArmorTopBottomThickness ?? ship.ArmorThickness;
            if (ImGui.InputInt("Top/bottom armor thickness", ref topBottom))
                ship.ArmorTopBottomThickness = Math.Max(0, topBottom);
            bool tanker = ship.Tanker;
            if (ImGui.Checkbox("Tanker", ref tanker))
                ship.Tanker = tanker;

            DesignAmountDraft? removeComponent = null;
            for (int j = 0; j < ship.Components.Count; j++)
            {
                var component = ship.Components[j];
                ImGui.PushID("component-" + j);
                int amount = component.Amount;
                ImGui.SetNextItemWidth(100f);
                if (ImGui.InputInt(component.Id, ref amount))
                    component.Amount = Math.Max(1, amount);
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                    removeComponent = component;
                ImGui.PopID();
            }
            if (removeComponent != null)
                ship.Components.Remove(removeComponent);

            if (ImGui.BeginCombo("Add component", "Pick a component design"))
            {
                foreach (var componentId in componentIds)
                {
                    if (ImGui.Selectable(componentId + "###add-" + componentId))
                        ScenarioDesignEditor.AddComponent(ship, componentId);
                }
                ImGui.EndCombo();
            }

            if (ImGui.Button("Remove ship design"))
                removeShip = ship;
            ImGui.PopID();
        }
        if (removeShip != null)
            designs.ShipDesigns.Remove(removeShip);
    }

    /// <summary>Each base colony and faction: ticked ones get the design lists and starting ships
    /// set here, unticked ones keep the base. Owners the base no longer has can be removed.</summary>
    private void DisplayOwners(ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
    {
        foreach (var (kind, known) in new[] { (StartingOwnerKind.Colony, catalog.Colonies), (StartingOwnerKind.Faction, catalog.Factions) })
        {
            ImGui.TextUnformatted(kind == StartingOwnerKind.Colony ? "Colonies" : "Factions");
            foreach (var ownerId in known.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                ImGui.PushID(kind + "-" + ownerId);
                var owner = ScenarioDesignEditor.FindOwner(designs, kind, ownerId);
                bool customised = owner != null;
                if (ImGui.Checkbox(ownerId, ref customised))
                {
                    if (customised)
                        owner = ScenarioDesignEditor.CustomiseOwner(designs, catalog, kind, ownerId);
                    else
                    {
                        designs.Owners.Remove(owner!);
                        owner = null;
                    }
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Tick to choose the designs this one starts with and to add starting ships. Unticked keeps the base.");
                if (owner != null && ImGui.TreeNode("Designs and starting ships"))
                {
                    DisplayOwner(owner, designs, catalog);
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
        }

        var stale = designs.Owners.Where(o => !(o.Kind == StartingOwnerKind.Colony ? catalog.Colonies : catalog.Factions).ContainsKey(o.Id)).ToList();
        foreach (var owner in stale)
        {
            ImGui.PushID("stale-" + owner.Kind + "-" + owner.Id);
            PlainText.Disabled(owner.Kind + " '" + owner.Id + "' is not in the base scenario.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove"))
                designs.Owners.Remove(owner);
            ImGui.PopID();
        }
    }

    private void DisplayOwner(StartingOwnerDraft owner, ScenarioDesignsDraft designs, ScenarioDesignCatalog catalog)
    {
        // An id the owner names that is no longer loaded still shows, so it can be unticked.
        var componentIds = ScenarioDesignEditor.ComponentDesignIds(designs, catalog).Union(owner.ComponentDesigns).ToList();
        var shipIds = ScenarioDesignEditor.ShipDesignIds(designs, catalog).Union(owner.ShipDesigns).ToList();

        ImGui.TextUnformatted("Component designs (" + owner.ComponentDesigns.Count + " known)");
        if (ImGui.BeginChild("component-ticks", new Vector2(0, 150f), ImGuiChildFlags.Borders))
        {
            foreach (var componentId in componentIds)
            {
                bool knows = owner.ComponentDesigns.Contains(componentId);
                if (ImGui.Checkbox(componentId + "###c-" + componentId, ref knows))
                    ScenarioDesignEditor.SetKnown(owner.ComponentDesigns, componentId, knows);
            }
        }
        ImGui.EndChild();

        ImGui.TextUnformatted("Ship designs (" + owner.ShipDesigns.Count + " known)");
        if (ImGui.BeginChild("ship-ticks", new Vector2(0, 100f), ImGuiChildFlags.Borders))
        {
            foreach (var shipId in shipIds)
            {
                bool knows = owner.ShipDesigns.Contains(shipId);
                if (ImGui.Checkbox(shipId + "###s-" + shipId, ref knows))
                    ScenarioDesignEditor.SetShipDesignKnown(owner, designs, catalog, shipId, knows);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Ticking a ship design also ticks the component designs it uses.");
            }
        }
        ImGui.EndChild();

        ImGui.Text("Starting ships added to its fleets");
        StartingShipDraft? removeShip = null;
        for (int i = 0; i < owner.Ships.Count; i++)
        {
            var ship = owner.Ships[i];
            ImGui.PushID("starting-ship-" + i);
            string name = ship.Name;
            if (ImGui.InputText("Ship name", ref name, DESIGN_ID_LENGTH))
                ship.Name = name;
            string fleet = ship.FleetName;
            if (ImGui.InputText("Fleet", ref fleet, DESIGN_ID_LENGTH))
                ship.FleetName = fleet;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The fleet with this name, made when there is none.");
            if (ImGui.BeginCombo("Design", ship.DesignId == "" ? "Pick a known ship design" : ship.DesignId))
            {
                foreach (var shipId in owner.ShipDesigns)
                {
                    if (ImGui.Selectable(shipId + "###design-" + shipId, shipId == ship.DesignId))
                        ship.DesignId = shipId;
                }
                ImGui.EndCombo();
            }
            if (ImGui.SmallButton("Remove ship"))
                removeShip = ship;
            ImGui.Separator();
            ImGui.PopID();
        }
        if (removeShip != null)
            owner.Ships.Remove(removeShip);
        if (ImGui.Button("Add starting ship"))
            owner.Ships.Add(new StartingShipDraft { FleetName = "Starting Fleet", DesignId = owner.ShipDesigns.FirstOrDefault() ?? "", Name = "New ship" });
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

        // Gravity is kept in m/s² (as species.json stores it) and shown in g.
        const double g = RaceDraftRules.StandardGravity;
        double min = race.GravityMinimum / g, ideal = race.GravityIdeal / g, max = race.GravityMaximum / g;
        if (RangeDrags("Gravity", "g", 0.005f, ref min, ref ideal, ref max, RaceDraftRules.GravityLower / g, RaceDraftRules.GravityUpper / g))
        {
            race.GravityMinimum = Math.Clamp(min * g, RaceDraftRules.GravityLower, RaceDraftRules.GravityUpper);
            race.GravityIdeal = Math.Clamp(ideal * g, RaceDraftRules.GravityLower, RaceDraftRules.GravityUpper);
            race.GravityMaximum = Math.Clamp(max * g, RaceDraftRules.GravityLower, RaceDraftRules.GravityUpper);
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
                PlainText.Wrapped(problem);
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
            PlainText.Disabled("No portrait packs were found in Resources/Portraits; the pack stays '" + race.PortraitPack + "'.");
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
            PlainText.Disabled("This pack is not installed, so the game would show " + shown!.Name + " faces. Pick a pack to save.");
        else if (!string.IsNullOrEmpty(shown!.Author) || !string.IsNullOrEmpty(shown.License))
            PlainText.Disabled("By " + (string.IsNullOrEmpty(shown.Author) ? "unknown" : shown.Author)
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
        ImGui.TextUnformatted(label);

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

        bool pinned = draft.PinnedMasterSeed != null;
        if (ImGui.Checkbox("Pin the game seed", ref pinned))
            draft.PinnedMasterSeed = pinned ? draft.RandomSeed : null;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("When pinned, a new game of this scenario always starts with this game seed, so it always makes the same galaxy. New game shows the seed and keeps it.");
        if (draft.PinnedMasterSeed is int pinnedSeed)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputInt("##pinned-game-seed", ref pinnedSeed))
                draft.PinnedMasterSeed = pinnedSeed;
        }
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
                .Where(s => !s.IsUser && (_uiState.GameSettings.ShowMultiplayer || !s.IsMultiplayer)).ToList();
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
                // The designs carry over too; any the new base lacks show as problems.
                draft.Designs = keep.Designs;
            }
            SetDraft(draft, catalog, draft.Race.Copy());
            LoadDesignCatalog(baseScenarioId);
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
        LoadDesignCatalog(draft.BaseScenarioId);
    }

    /// <summary>The base scenario's design catalog for the Designs section; on failure it is null
    /// and the error is shown there.</summary>
    private void LoadDesignCatalog(string baseScenarioId)
    {
        _designCatalog = null;
        _designCatalogError = "";
        _copyBaseShipId = "";
        if (_uiState.Scenarios == null)
            return;

        try
        {
            _designCatalog = _uiState.Scenarios.DesignCatalog(RequiredModPaths(baseScenarioId), baseScenarioId);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to load the designs of {baseScenarioId}: {ex}");
            _designCatalogError = ex.Message;
        }
    }

    private void SetDraft(ScenarioDraft draft, NewGameCatalog? catalog, RaceDraft baseRace)
    {
        _draft = draft;
        _catalog = catalog;
        _baseRace = baseRace;
        _rolls.Clear();
        _scorer.Reset(ImGui.GetTime());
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
        if (_uiState.WindowManager.TryGetUniqueWindow<NewGameMenu>(out var newGame))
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

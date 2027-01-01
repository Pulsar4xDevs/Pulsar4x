using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Extensions;
using Pulsar4X.Industry;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Technology;
using Pulsar4X.Weapons;

using Pulsar4X.Client.Host;

namespace Pulsar4X.Client
{

    /// <summary>
    /// If no component template is selected what should we show?
    /// </summary>
    public enum NoTemplateState
    {
        PleaseSelect,
        Created
    }

    /// <summary>
    /// The interactive designer runs CLIENT-side — per-input formula evaluation is far too chatty
    /// for a server round-trip — against the design-time data exposed by
    /// <see cref="IDesignDataProvider"/>. The server is only involved at the single write: Save
    /// submits a <c>CreateComponentDesignCommand</c> carrying the designer's player-set inputs
    /// (via <see cref="DesignerInputs.Extract"/>), which the server replays and validates.
    /// </summary>
    public sealed class ComponentDesignDisplay
    {
        private static ComponentDesignDisplay? instance = null;
        private static readonly object padlock = new object();

        private NoTemplateState NoTemplateState = NoTemplateState.PleaseSelect;
        private ComponentDesigner? _componentDesigner;

        /// <summary>Dev autotest: the part being designed, or null.</summary>
        internal ComponentDesigner? AutotestDesigner => _componentDesigner;
        public ComponentTemplateBlueprint? Template { get; private set;}
        // Set when the server rejects a submitted design; shown so a failed save isn't silent.
        private string? _saveError;
        // The saved design currently loaded into the sliders; used to color improved/worsened stats.
        private ComponentDesignSummary? _baselineDesign;
        private byte[] _nameInputBuffer = new byte[128];
        // The Name field follows the faction's naming rule for a new design until the player types a name.
        private readonly AutoNameField _autoName = new();
        private readonly NameRulePopup _nameRule = new(ship: false);
        private static Tech[]? _techSDs;
        private static string[]? _techNames;
        private int _techSelectedIndex = -1;
        private static string[]? _listNames;
        // Solar panel stats, the same figures the ship designer shows. Rebuilt when the designer makes a new
        // solar attribute (every input change) or the reference system changes.
        private EnergySolarGenerationAtb? _solarPanel;
        private (ComponentDesign design, int count)[] _solarPanelAsInstalled = Array.Empty<(ComponentDesign, int)>();
        private double _solarArea;
        private readonly SolarAt1AU _solar = new();
        /// <summary>The solar graph's curves, and the panel, light and preset they were worked out for.</summary>
        private SolarSpectrum? _solarSpectrum;
        private (object? Panel, object? Light, int Preset) _solarSpectrumKey;
        private readonly SolarCellsView _solarCells = new();
        // Per-option stats of each dropdown, by property name, with the inputs they were built for. Rebuilt when the
        // inputs change, not every frame (each option builds its own designer).
        private readonly Dictionary<string, (List<DesignerInput> Inputs, List<DesignerOptionStats> Options)> _optionStats = new();
        // Each dropdown's value in the saved design being edited, by property name, so its own option stays listed
        // even when new designs hide it (a material the faction has not unlocked). Empty for a new design.
        private readonly Dictionary<string, string> _keptOptionValues = new();
        // "Preview at": the world the body-dependent rows (solar, cargo transfer, drop pods) are worked out for. A design-time preview,
        // never part of the design except in an auto name whose rule has {Body} or {Star}; kept across templates. Null until the first body-dependent template picks the default.
        private Entity? _previewBody;
        private bool _previewAllBodies;
        private List<PreviewRow> _previewRows = new();
        /// <summary>The light a sensor or solar design is previewed under: 0 the previewed body's star, else a <see cref="SensorDesignPreview.Presets"/> entry + 1.</summary>
        private int _lightPreset;
        private PreviewStar? PresetStar => _lightPreset > 0 ? SensorDesignPreview.Presets[_lightPreset - 1] : null;
        /// <summary>Range, m, the sensor triangle view puts its reference targets at.</summary>
        private double _sensorPlotRange_m = 1e8;
        /// <summary>The preview row under the mouse last frame, whose triangle is lit, and the triangle under the mouse, whose row is.</summary>
        private string? _hoveredPreviewRow, _pointedTriangle;
        private (Entity? Body, object? Solar, object? Transfer, object? Pod, long Mass, object? Sensor, int Light) _previewKey;
        /// <summary>Dev autotest: screen points of the "Preview at" dropdown and its "All bodies" checkbox, last drawn.</summary>
        internal static Vector2 AutotestPreviewComboAt, AutotestAllBodiesAt;

        /// <summary>Dev autotest: where the last-drawn dropdown of an enum property (by its name, "Shuttle Class") is, to click it open.</summary>
        internal static readonly Dictionary<string, Vector2> AutotestEnumComboAt = new();
        /// <summary>Dev autotest: the "All bodies" checkbox.</summary>
        internal bool AutotestPreviewAllBodies { get => _previewAllBodies; set => _previewAllBodies = value; }
        /// <summary>Dev autotest: the previewed world.</summary>
        internal Entity? AutotestPreviewBody { get => _previewBody; set => _previewBody = value; }


        /// <summary>Each instance holds its own draft: the Design panel's Ship Kit and Facilities tabs have one each.</summary>
        internal ComponentDesignDisplay() { }

        /// <summary>The saved design being edited, or null for a new one.</summary>
        internal string? EditedDesignId => _baselineDesign?.Id;

        /// <summary>The Component Designer window's own display.</summary>
        internal static ComponentDesignDisplay GetInstance() {
            lock(padlock)
            {
                if(instance == null)
                {
                    instance = new ComponentDesignDisplay();
                }
            }

            return instance;
        }

        private static bool TryGetDesignData(GlobalUIState state, out FactionInfoDB info, out FactionTechDB techs)
        {
            if (state.Lifecycle is IDesignDataProvider provider)
                return provider.TryGetDesignData(out info, out techs);

            info = null!;
            techs = null!;
            return false;
        }

        public void SetTemplate(ComponentTemplateSummary template, GlobalUIState state)
        {
            if (!TryGetDesignData(state, out var info, out var techs)
                || !info.Data.ComponentTemplates.TryGetValue(template.Id, out var blueprint))
                return;

            Template = blueprint;
            _saveError = null;
            _baselineDesign = null;
            _componentDesigner = new ComponentDesigner(blueprint, info.Data, techs);
            _optionStats.Clear();
            _keptOptionValues.Clear();
            _autoName.StartNew();

            NoTemplateState = NoTemplateState.Created;
        }

        public void SetFromComponent(ComponentDesignSummary component, GlobalUIState state)
        {
            if (!TryGetDesignData(state, out var info, out var techs)
                || !info.Data.ComponentTemplates.TryGetValue(component.TemplateId, out var blueprint))
                return;

            Template = blueprint;
            _saveError = null;
            _baselineDesign = component;
            _componentDesigner = new ComponentDesigner(blueprint, info.Data, techs);
            _optionStats.Clear();
            _keptOptionValues.Clear();

            NoTemplateState = NoTemplateState.Created;

            // An existing design keeps its name; the Auto button renames it by the rule.
            _autoName.KeepName();
            _nameInputBuffer = Utils.BytesFromString(component.Name);

            // Replay the design's saved inputs, then restore the fuel combos' selection state
            // (the only list selection the designer doesn't recover from a value).
            DesignerInputs.Apply(_componentDesigner, component.PropertyValues);
            foreach (var property in _componentDesigner.ComponentDesignProperties.Values)
            {
                if (property.GuiHint == GuiHint.GuiFuelTypeSelection)
                {
                    var cargoTypesToDisplay = GetFuelTypes(property, info);
                    property.ListSelection = cargoTypesToDisplay.FindIndex(item => item.UniqueID == property.ValueString);
                }
                else if (property.GuiHint == GuiHint.GuiTextSelectionFormula)
                {
                    property.SyncListSelectionFromFormula();
                    _keptOptionValues[property.Name] = property.ResultAsString;
                }
            }
        }

        internal void Display(GlobalUIState uiState)
        {
            if(Template == null)
            {
                switch (NoTemplateState)
                {
                    case NoTemplateState.PleaseSelect:
                        DisplayPleaseSelectTemplate();
                        break;
                    case NoTemplateState.Created:
                        DisplayCreatedTemplate();
                        break;
                }
                return;
            }

            if (!TryGetDesignData(uiState, out var designInfo, out var designTechs))
                return;

            var windowContentSize = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("ComponentDesignChildWindow", new Vector2(windowContentSize.X * 0.5f, windowContentSize.Y), ImGuiChildFlags.Borders))
            {
                DisplayHelpers.Header("Specifications",
                    "Configure the specifications for the component below.\n\n" +
                    "Different settings will determine the statistics and capabilities\n" +
                    "of the component.");

                if (_componentDesigner != null && SolarAt1AU.LivePanel(_componentDesigner) is { } solar)
                    GuiSolarDesignUI(solar, uiState, designInfo, designTechs);
                else
                    GuiDesignUI(uiState, designInfo, designTechs); //Part design
            }
            ImGui.EndChild();
            ImGui.SameLine();
            //ImGui.SetCursorPosY(27f);

            // Right column: statistics and costs on top, the read-only component detail preview in the middle, finalize at the bottom.
            var position = ImGui.GetCursorPos();
            if (ImGui.BeginChild("ComponentDesignChildWindow2", new Vector2(windowContentSize.X * 0.49f, windowContentSize.Y * 0.36f), ImGuiChildFlags.Borders))
            {
                GuiCostText(designInfo); //Print cost
            }
            ImGui.EndChild();

            ImGui.SetCursorPos(new Vector2(position.X, position.Y + windowContentSize.Y * 0.368f));
            if (ImGui.BeginChild("ComponentDesignChildWindow4", new Vector2(windowContentSize.X * 0.49f, windowContentSize.Y * 0.37f), ImGuiChildFlags.Borders))
            {
                if (_componentDesigner != null && Template != null)
                    ComponentDetailPreview.Draw(_componentDesigner, Template, ShipDesignLayout.DataFor(designInfo));
            }
            ImGui.EndChild();

            ImGui.SetCursorPos(new Vector2(position.X, position.Y + windowContentSize.Y * 0.746f));
            if (ImGui.BeginChild("ComponentDesignChildWindow3", new Vector2(windowContentSize.X * 0.49f, windowContentSize.Y * 0.254f), ImGuiChildFlags.Borders))
            {
                DisplayHelpers.Header("Finalize the Design");
                ImGui.Text("Name");
                DisplayNameField(uiState, designInfo);
                // Beside the name, or under it where there is no room.
                Kit.SameLineIfFits(SaveWidth, ImGui.GetStyle().ItemSpacing.X);
                bool save = ImGui.Button("Save", new Vector2(SaveWidth, 0));
                DesignerUiHooks.Item("component-save");
                TutorialHighlight.Item("componentdesign-save");
                if (_saveError != null)
                    Kit.Wrapped(_saveError, Styles.BadColor);
                if (save)
                {
                    if(!_nameInputBuffer.All(b => b == 0)
                       && _componentDesigner != null
                       && uiState.GameClient != null)
                    {
                        // The design itself is created server-side: submit the designer's player-set
                        // inputs and let the server replay and validate them.
                        string name = Utils.StringFromBytes(_nameInputBuffer);
                        uiState.GameClient.SubmitCommandAsync(new CreateComponentDesignCommand(
                                uiState.GameClient.Session.FactionId,
                                Template!.UniqueID,
                                name,
                                DesignerInputs.Extract(_componentDesigner)))
                            .ContinueWith(task =>
                            {
                                if (task.IsCompletedSuccessfully && !task.Result.Accepted)
                                    _saveError = task.Result.RejectionReason ?? "The server rejected the design.";
                            });

                        //we reset the designer here, so we don't end up trying to edit the previous design.
                        NoTemplateState = NoTemplateState.Created;
                        Template = null;
                        _componentDesigner = null;
                        _baselineDesign = null;
                        _optionStats.Clear();
                        _keptOptionValues.Clear();
                        _nameInputBuffer = new byte[128];
                    }
                }
            }
            ImGui.EndChild();
        }

        const float SaveWidth = 100f;

        /// <summary>
        /// The Name field, the naming rule button and the Auto button. While auto-naming, the name follows the faction's rule
        /// for this template as the sliders move (and as the "Preview at" world changes, for a rule with {Body} or {Star}); typing a name pauses that, Auto resumes it.
        /// </summary>
        private void DisplayNameField(GlobalUIState uiState, FactionInfoDB designInfo)
        {
            if (_componentDesigner == null || Template == null)
                return;
            var rules = designInfo.NamingRules;
            var places = TargetBodyPreview.NamePlaces(_componentDesigner, _previewBody, GameLifecycle.Instance?.Faction?.Id ?? -1, PresetStar);
            var facts = Pulsar4X.Naming.DesignNaming.ComponentFacts(_componentDesigner) with { Body = places.Body, Star = places.Star };
            var existing = designInfo.ComponentDesigns.Values.Where(d => !d.IsDeleted).Select(d => d.Name).ToList();
            string AutoName(string pattern) => Pulsar4X.Naming.AutoNaming.ComponentName(pattern, facts, existing);

            string current = Utils.StringFromBytes(_nameInputBuffer);
            if (_autoName.NameToShow(current, AutoName(rules.ComponentRuleFor(Template.UniqueID))) is { } name)
                _nameInputBuffer = Utils.BytesFromString(name, Math.Max(128, name.Length * 2));

            float buttons = ImGui.CalcTextSize("Aa").X + ImGui.CalcTextSize("Auto").X + ImGui.GetStyle().FramePadding.X * 4
                            + ImGui.GetStyle().ItemSpacing.X * 2;
            float room = ImGui.GetContentRegionAvail().X - buttons, besideSave = room - SaveWidth - ImGui.GetStyle().ItemSpacing.X;
            ImGui.SetNextItemWidth(besideSave >= 80f ? besideSave : Math.Max(80f, room));
            if (ImGui.InputText("###designname", _nameInputBuffer, (uint)_nameInputBuffer.Length))
                _autoName.Typed();
            DesignerUiHooks.Item("component-name");
            ImGui.SameLine();
            Action<GameCommand, Action<CommandResult>>? submit = uiState.GameClient is { } client
                ? (command, onResult) => client.SubmitCommandAsync(command).ContinueWith(task =>
                {
                    if (task.IsCompletedSuccessfully)
                        onResult(task.Result);
                }, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously)
                : null;
            _nameRule.Draw(rules, Template.UniqueID, Template.Name, Pulsar4X.Naming.AutoNaming.NamedAttributeTokens(facts), AutoName, places,
                uiState.GameClient?.Session.FactionId ?? 0, submit, _autoName.Resume);
            ImGui.SameLine();
            bool auto = _autoName.Auto;
            if (auto)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.Button("Auto###component-auto-name"))
                _autoName.Resume();
            if (auto)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(auto
                    ? "Auto-naming: the name follows the naming rule as the design changes. Type a name to stop."
                    : "Name this design by the naming rule again, and keep following it.");
        }

        // Heights measured on the previous frame, so wrapped legends and the controls take the room they need.
        private float _solarControlsHeight;
        private float _solarFooterHeight;
        private bool _solarGraphPinned;
        private bool _solarCompact;

        /// <summary>
        /// A solar design keeps its graph in view under the specifications. The specifications scroll above it; the graph shrinks
        /// to the room left. If even the smallest graph and its legend do not fit, the graph's own area scrolls.
        /// </summary>
        private void GuiSolarDesignUI(EnergySolarGenerationAtb panel, GlobalUIState uiState, FactionInfoDB designInfo, FactionTechDB designTechs)
        {
            var style = ImGui.GetStyle();
            float available = MathF.Max(1, ImGui.GetContentRegionAvail().Y);
            // Base this on the whole specifications panel, so shrinking or growing the split cannot switch it back and forth.
            _solarCompact = available < ImGui.GetTextLineHeight() * 62 || ImGui.GetContentRegionAvail().X < ImGui.GetFontSize() * 38;
            float spacing = style.ItemSpacing.Y;
            float footer = _solarFooterHeight > 0 ? _solarFooterHeight
                : ImGui.GetTextLineHeightWithSpacing() * (5 + 2 * panel.Cells.Layers.Count);
            float fullGraph = 220 + footer;
            float controls;
            if (_solarControlsHeight > 0 && _solarControlsHeight + spacing + fullGraph <= available)
                controls = _solarControlsHeight;
            else
            {
                // Give the graph and its legend what a readable chart needs, while leaving a usable part for the controls.
                float wanted = MathF.Min(fullGraph, footer + ImGui.GetTextLineHeight() * 13);
                float graph = MathF.Max(wanted, available * 0.5f);
                graph = MathF.Min(graph, fullGraph);
                graph = MathF.Min(graph, available * 0.7f);
                controls = available - graph - spacing;
                if (_solarControlsHeight > 0)
                    controls = MathF.Min(controls, _solarControlsHeight);
            }
            controls = MathF.Floor(Math.Clamp(controls, 1, available));

            if (ImGui.BeginChild("##solarControls", new Vector2(0, controls), ImGuiChildFlags.None))
            {
                float start = ImGui.GetCursorPosY();
                _solarGraphPinned = true;
                try
                {
                    GuiDesignUI(uiState, designInfo, designTechs);
                }
                finally
                {
                    _solarGraphPinned = false;
                }
                _solarControlsHeight = MathF.Max(1, MathF.Ceiling(ImGui.GetCursorPosY() - start));
            }
            ImGui.EndChild();

            if (ImGui.BeginChild("##solarGraphArea", new Vector2(0, 0), ImGuiChildFlags.None))
            {
                if (_componentDesigner != null && SolarAt1AU.LivePanel(_componentDesigner) is { } live)
                    GuiSolarGraph(live, designInfo, fit: true);
            }
            ImGui.EndChild();
        }

        internal void GuiDesignUI(GlobalUIState uiState, FactionInfoDB designInfo, FactionTechDB designTechs) //Creates all UI elements need for designing the Component
        {
            // FIXME: compact mode should be an option in the game settings?
            // if (ImGui.Button("Compact"))
            // {
            //     compactmod = !compactmod;
            // }

            //ImGui.NewLine();

            if (_componentDesigner != null) //Make sure comp is selected
            {
                // Build the set of properties consumed as "partners" by a range slider — don't render them on their own.
                var pairedPartners = new HashSet<string>();
                foreach (var p in _componentDesigner.ComponentDesignProperties.Values)
                {
                    if (p.GuiHint == GuiHint.GuiSelectionMinMaxRange && !string.IsNullOrEmpty(p.PairedPropertyName))
                        pairedPartners.Add(p.PairedPropertyName);
                }
                // The second of a linked pair (a fuel tank's radius) is drawn with the first.
                pairedPartners.UnionWith(DesignerWidgetHelper.LinkedPartnersDrawnEarlier(_componentDesigner));
                bool solarCells = SolarPanelInputs.Has(_componentDesigner);

                foreach (ComponentDesignProperty attribute in _componentDesigner.ComponentDesignProperties.Values) //For each property of the comp type
                {
                    if (pairedPartners.Contains(attribute.Name)) continue;
                    if (solarCells && SolarCellsView.Properties.Contains(attribute.Name))
                    {
                        if (attribute.Name == SolarPanelInputs.LayerName(1))
                            _solarCells.Draw(_componentDesigner, designInfo, designTechs, Template!, _solarSpectrum);
                        continue;
                    }

                    ImGui.PushID(attribute.Name);

                    if (attribute.IsEnabled)
                    {
                        switch (attribute.GuiHint) //Either
                        {
                            case 0:
                                break;
                            case GuiHint.None:
                                break;
                            case GuiHint.GuiTechSelectionList: //Let the user pick a type from a list
                                GuiHintTechSelection(attribute, designInfo);
                                break;
                            case GuiHint.GuiSelectionMaxMin: //Set a value
                                if (DesignerWidgetHelper.TryGetLinkedPartner(_componentDesigner, attribute, out var linkedPartner))
                                    GuiHintLinkedMaxMin(attribute, linkedPartner);
                                else
                                    GuiHintMaxMin(attribute);
                                break;
                            case GuiHint.GuiSelectionMaxMinInt:
                                GuiHintMaxMinInt(attribute);
                                break;
                            case GuiHint.GuiCheckbox:
                                GuiHintCheckbox(attribute);
                                break;
                            case GuiHint.GuiSelectionMinMaxRange:
                                GuiHintMinMaxRange(attribute);
                                break;
                            case GuiHint.GuiTextDisplay: //Display a stat
                                //GuiHintText(attribute);
                                break;
                            case GuiHint.GuiEnumSelectionList: //Let the user pick a type from a hard coded list
                                GuiHintEnumSelection(attribute);
                                break;
                            case GuiHint.GuiOrdnanceSelectionList:
                                GuiHintOrdnanceSelection(attribute, designInfo);
                                break;
                            case GuiHint.GuiTextSelectionFormula:
                                GuiHintTextSelectionFormula(attribute, designInfo, designTechs);
                                break;
                            case GuiHint.GuiFuelTypeSelection:
                                GuiHintFuelTypeSelection(attribute, designInfo);
                                break;
                            case GuiHint.GuiTechCategorySelection:
                                GuiHintTechCategorySelection(attribute, uiState);
                                break;
                            default:
                                throw new ArgumentOutOfRangeException();
                        }
                    }

                    ImGui.PopID();
                }

                if (!_solarGraphPinned)
                {
                    ImGui.NewLine();
                    if (SolarAt1AU.LivePanel(_componentDesigner) is { } panel)
                        GuiSolarGraph(panel, designInfo);
                }
            }
            else //Tell the user they don't have a comp type selected
            {
                ImGui.NewLine();
                ImGui.Text("No component type selected");
                ImGui.NewLine();
            }
        }

        private void GuiCostText(FactionInfoDB designInfo) //Prints a 2 col table with the costs of the part
        {
            if (_componentDesigner != null) //If a part time is selected
            {
                if (TargetBodyPreview.IsBodyDependent(_componentDesigner) && GuiPreviewAt(designInfo) is { } previewBody)
                    GuiPreviewRows(previewBody);
                var panel = SolarAt1AU.LivePanel(_componentDesigner);
                DisplayHelpers.Header("Statistics");

                if(ImGui.BeginTable("DesignStatsTables", 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Attribute", ImGuiTableColumnFlags.WidthStretch, 0.55f);
                    ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 0.45f);
                    ImGui.TableHeadersRow();

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Type");
                    ImGui.TableNextColumn();
                    ImGui.Text(_componentDesigner.ComponentType);

                    var activeMountTypes = _componentDesigner.GetActiveMountTypes();
                    if(activeMountTypes.Count > 0)
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text("");
                        ImGui.SameLine();
                        ImGui.Text("Installs On or In");
                        ImGui.TableNextColumn();
                        for(int i = 0; i < activeMountTypes.Count; i++)
                        {
                            if(i < activeMountTypes.Count - 1)
                            {
                                ImGui.Text(activeMountTypes[i].ToDescription() +  ",");
                                ImGui.SameLine();
                            }
                            else
                            {
                                ImGui.Text(activeMountTypes[i].ToDescription());
                            }
                        }
                    }

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Mass");
                    ImGui.TableNextColumn();
                    RenderValueWithDelta(
                        ComponentUpgradeHelper.FormatValue(_componentDesigner.MassValue, "kg"),
                        _baselineDesign?.MassPerUnit,
                        _componentDesigner.MassValue,
                        "kg",
                        "Mass");

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Volume");
                    ImGui.TableNextColumn();
                    RenderValueWithDelta(
                        ComponentUpgradeHelper.FormatValue(_componentDesigner.VolumeM3Value, "m^3"),
                        _baselineDesign?.VolumePerUnit,
                        _componentDesigner.VolumeM3Value,
                        "m^3",
                        "Volume");

                    if (DesignerWidgetHelper.TryGetFuelCapacity(_componentDesigner, out double fuelCapacity))
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text("");
                        ImGui.SameLine();
                        ImGui.Text("Fuel Capacity");
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("The fuel this part holds once built.");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(ComponentUpgradeHelper.FormatValue(fuelCapacity, "m^3"));
                    }

                    if(_componentDesigner.CrewReqValue > 0)
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text("");
                        ImGui.SameLine();
                        ImGui.Text("Crew Required");
                        ImGui.TableNextColumn();
                        RenderValueWithDelta(
                            _componentDesigner.CrewReqValue.ToString(Styles.IntFormat),
                            _baselineDesign?.CrewRequired,
                            _componentDesigner.CrewReqValue,
                            null,
                            "Crew Required");
                    }

                    foreach (ComponentDesignProperty attribute in _componentDesigner.ComponentDesignProperties.Values) //For each property of the comp type
                    {
                        if(attribute.IsEnabled && attribute.GuiHint == GuiHint.GuiTextDisplay)
                        {
                            ImGui.TableNextColumn();
                            ImGui.Text("");
                            ImGui.SameLine();
                            ImGui.Text(attribute.Name);
                            if(ImGui.IsItemHovered())
                                PlainText.Tooltip(attribute.Description);
                            ImGui.TableNextColumn();

                            double value;
                            try { value = attribute.Value; }
                            catch { continue; }

                            string displayStr = ComponentUpgradeHelper.FormatValue(value, attribute.Unit);

                            string fallbackTooltip = attribute.Unit.IsNotNullOrEmpty()
                                ? ThrustToMassFormat.Format(value) + " " + attribute.Unit
                                : ThrustToMassFormat.Format(value);

                            double? oldVal = null;
                            if (_baselineDesign?.DisplayStats != null
                                && _baselineDesign.DisplayStats.TryGetValue(attribute.Name, out var baselineStat))
                            {
                                oldVal = baselineStat;
                            }

                            RenderValueWithDelta(displayStr, oldVal, value, attribute.Unit, attribute.Name, fallbackTooltip);
                        }
                        else if(attribute.IsEnabled && attribute.GuiHint == GuiHint.GuiFuelTypeSelection)
                        {
                            // The fuel may still be locked; show its name, or the id when the faction does not know it.
                            var cargo = DesignerWidgetHelper.FindGood(designInfo, attribute.ValueString);
                            ImGui.TableNextColumn();
                            ImGui.Text("");
                            ImGui.SameLine();
                            ImGui.Text(attribute.Name); // "Fuel Type" on engines, "Launch Fuel" on a Spaceport
                            ImGui.TableNextColumn();
                            ImGui.Text(cargo?.Name ?? attribute.ValueString);
                            if(cargo is ProcessedMaterial fuel && ImGui.IsItemHovered())
                                PlainText.Tooltip(fuel.Description);
                        }
                    }

                    if (panel != null)
                        GuiSolarRows();
                    // The template's rows give max jump mass and energy per tonne; this adds a jump at max hull.
                    foreach (var row in JumpDriveStats.ForComponent(JumpDriveStats.LiveDrive(_componentDesigner)))
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text("");
                        ImGui.SameLine();
                        ImGui.Text(row.Label);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(row.Tooltip);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(row.Value);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(row.Tooltip);
                    }
                    ImGui.EndTable();
                }

                ImGui.NewLine();
                DisplayHelpers.Header("Costs");

                if(ImGui.BeginTable("DesignCostsTables", 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.None);
                    ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.None);
                    ImGui.TableHeadersRow();

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Cost");
                    ImGui.TableNextColumn();
                    RenderValueWithDelta(
                        _componentDesigner.CreditCostValue.ToString(Styles.IntFormat),
                        _baselineDesign?.CreditCost,
                        _componentDesigner.CreditCostValue,
                        null,
                        "Cost");

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Research");
                    ImGui.TableNextColumn();
                    RenderValueWithDelta(
                        _componentDesigner.ResearchCostValue.ToString(Styles.IntFormat) + " RP",
                        _baselineDesign?.ResearchCost,
                        _componentDesigner.ResearchCostValue,
                        "RP",
                        "Research");

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Production");
                    ImGui.TableNextColumn();
                    RenderValueWithDelta(
                        _componentDesigner.IndustryPointCostsValue.ToString(Styles.IntFormat) + " IP",
                        _baselineDesign?.IndustryPoints,
                        _componentDesigner.IndustryPointCostsValue,
                        "IP",
                        "Production");

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.Text("Build energy");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Drawn from the colony grid while the job runs, not stockpiled.\nNot refunded when the item is scrapped.");
                    ImGui.TableNextColumn();
                    RenderValueWithDelta(
                        Stringify.EnergyKwh(_componentDesigner.EnergyCostValue),
                        _baselineDesign?.EnergyCost,
                        _componentDesigner.EnergyCostValue,
                        "kWh",
                        "Build energy");

                    ImGui.EndTable();
                }

                ImGui.NewLine();
                DisplayHelpers.Header("Resources Required");

                if(ImGui.BeginTable("DesignResourceCostsTables", 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Resource", ImGuiTableColumnFlags.None);
                    ImGui.TableSetupColumn("Quantity Needed", ImGuiTableColumnFlags.None);
                    ImGui.TableHeadersRow();

                    foreach (var kvp in _componentDesigner.ResourceCostValues)
                    {
                        // A locked good (carbon-fibre before Composite Materials) or an unknown id still gets a row.
                        string resourceName = DesignerWidgetHelper.GoodName(designInfo, kvp.Key);

                        ImGui.TableNextColumn();
                        ImGui.Text("");
                        ImGui.SameLine();
                        GoodInspectorWindow.Link(kvp.Key, resourceName, px: ImGui.GetFontSize());
                        ImGui.TableNextColumn();

                        double? oldAmount = null;
                        if (_baselineDesign?.ResourceCosts != null)
                        {
                            foreach (var line in _baselineDesign.ResourceCosts)
                            {
                                if (line.CargoId == kvp.Key)
                                {
                                    oldAmount = line.Amount;
                                    break;
                                }
                            }
                        }

                        RenderValueWithDelta(
                            kvp.Value.ToString(Styles.IntFormat),
                            oldAmount,
                            kvp.Value,
                            null,
                            resourceName,
                            isResourceCost: true);
                    }
                    ImGui.EndTable();
                }
            }
        }

        /// <summary>
        /// Works out a solar panel's collector area and its output 1 AU from the reference star, the way the ship designer does
        /// for its fitted collectors, here for one panel. Draws the star's light there (or the picked preset's), what each layer of the
        /// panel makes of it, and how well the panel does under other stars.
        /// </summary>
        private void GuiSolarGraph(EnergySolarGenerationAtb panel, FactionInfoDB designInfo, bool fit = false)
        {
            bool changed = !ReferenceEquals(panel, _solarPanel);
            if (changed)
            {
                _solarPanel = panel;
                var design = new ComponentDesign();
                design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
                _solarPanelAsInstalled = new[] { (design, 1) };
                _solarArea = ShipDesign.GetSolarCollectionArea(_solarPanelAsInstalled);
            }
            var lifecycle = GameLifecycle.Instance;
            _solar.Refresh(lifecycle?.SelectedSystem, designInfo, lifecycle?.Faction?.Id ?? -1, _solarPanelAsInstalled, changed);

            var key = ((object?)panel, (object?)_solar.Light, _lightPreset);
            if (_solarSpectrum == null || key != _solarSpectrumKey)
            {
                _solarSpectrumKey = key;
                _solarSpectrum = _solar.Spectrum(panel, PresetStar);
            }
            float height = 220;
            float footer = _solarFooterHeight > 0 ? _solarFooterHeight
                : ImGui.GetTextLineHeightWithSpacing() * (5 + 2 * panel.Cells.Layers.Count);
            if (fit)
                height = MathF.Floor(Math.Clamp(ImGui.GetContentRegionAvail().Y - footer - 1, ImGui.GetTextLineHeight() * 6, 220f));
            float start = ImGui.GetCursorPosY();
            bool compact = fit && _solarCompact;
            SolarSpectrumView.Draw("##solarSpectrum", _solarSpectrum, designInfo.Data.GetName, height, compact);
            string Efficiency(double kelvin) => (panel.Cells.Efficiency(kelvin) * 100).ToString("0.#") + " %";
            string efficiency = $"Efficiency: red dwarf {Efficiency(SolarCellTuning.RedDwarf_K)}, Sun-like {Efficiency(SolarCellTuning.SunLike_K)}, blue star {Efficiency(SolarCellTuning.BlueStar_K)}";
            if (compact)
            {
                PlainText.Wrapped($"Red dwarf {Efficiency(SolarCellTuning.RedDwarf_K)} | Sun-like {Efficiency(SolarCellTuning.SunLike_K)} | Blue {Efficiency(SolarCellTuning.BlueStar_K)}");
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(efficiency);
            }
            else
                PlainText.Wrapped(efficiency);
            if (fit)
                _solarFooterHeight = MathF.Max(1, ImGui.GetCursorPosY() - start - height);
        }

        /// <summary>The collector area and the output 1 AU from the reference star, as <see cref="GuiSolarGraph"/> worked them out.</summary>
        private void GuiSolarRows()
        {
            string areaTip = double.IsNaN(_solarArea)
                ? "Invalid collector data or area overflow."
                : "Area that converts sunlight. Zero when the panel has no cells that work.";
            ImGui.TableNextColumn();
            ImGui.Text("");
            ImGui.SameLine();
            ImGui.Text("Collector Area");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(areaTip);
            ImGui.TableNextColumn();
            ImGui.Text(double.IsNaN(_solarArea) ? "invalid" : Stringify.Quantity(_solarArea) + " m²");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(areaTip);

            string outputTip = double.IsFinite(_solar.Output)
                ? _solar.Tooltip("What one panel absorbs")
                : "Solar output depends on local illumination and spectrum (no star to measure against).";
            ImGui.TableNextColumn();
            ImGui.Text("");
            ImGui.SameLine();
            ImGui.Text(_solar.Label);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(outputTip);
            ImGui.TableNextColumn();
            ImGui.Text(double.IsFinite(_solar.Output) ? Stringify.Power(_solar.Output) : "unknown");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(outputTip);
        }

        /// <summary>
        /// The "Preview at" dropdown (the player's colonies, or every body with "All bodies") over the statistics. Returns the world
        /// to preview, or null when there is none (no colonies and no Earth in view).
        /// </summary>
        private Entity? GuiPreviewAt(FactionInfoDB designInfo)
        {
            var lifecycle = GameLifecycle.Instance;
            int factionId = lifecycle?.Faction?.Id ?? -1;
            var viewed = lifecycle?.SelectedSystem;
            if (_previewBody is { IsValid: false })
                _previewBody = null;
            _previewBody ??= TargetBodyPreview.DefaultBody(designInfo, viewed);
            bool noColonies = !designInfo.Colonies.Any(c => c is { IsValid: true });

            const string previewTip = "Pick a world to see how this part would do there: solar output, whether shuttles and\n"
                                      + "spaceports reach orbit, whether drop pods can land. A preview only; it does not change the design\n"
                                      + "(but a naming rule with {Body} or {Star} names the part by it).";
            ImGui.AlignTextToFramePadding();
            ImGui.Text("Preview at:");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(previewTip);
            ImGui.SameLine();
            var style = ImGui.GetStyle();
            float checkboxWidth = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize("All bodies").X + style.ItemSpacing.X;
            ImGui.SetNextItemWidth(Math.Max(100f, ImGui.GetContentRegionAvail().X - checkboxWidth));
            AutotestPreviewComboAt = ImGui.GetCursorScreenPos() + new Vector2(30f, ImGui.GetFrameHeight() * 0.5f);
            bool isColony = _previewBody != null && designInfo.Colonies.Any(c => c is { IsValid: true }
                && c.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colony) && colony.PlanetEntity == _previewBody);
            string current = _previewBody == null ? "(none: 1 AU figures only)" : _previewBody.GetName(factionId) + (isColony ? "" : " (no colony)");
            if (ImGui.BeginCombo("##previewAt", current, ImGuiComboFlags.HeightLarge))
            {
                var options = TargetBodyPreview.Options(designInfo, factionId, viewed, _previewAllBodies);
                if (options.Count == 0)
                    ImGui.TextDisabled("No colonies: tick All bodies");
                bool grouped = options.Select(o => o.SystemName).Distinct().Count() > 1;
                string? system = null;
                for (int i = 0; i < options.Count; i++)
                {
                    var option = options[i];
                    if (grouped && option.SystemName != system)
                    {
                        system = option.SystemName;
                        ImGui.SeparatorText(system);
                    }
                    ImGui.PushID(i);
                    bool selected = option.Body == _previewBody;
                    if (ImGui.Selectable(option.Label, selected))
                        _previewBody = option.Body;
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                    ImGui.PopID();
                }
                ImGui.EndCombo();
            }
            else if (ImGui.IsItemHovered())
                ImGui.SetTooltip(previewTip);
            ImGui.SameLine();
            AutotestAllBodiesAt = ImGui.GetCursorScreenPos() + new Vector2(ImGui.GetFrameHeight() * 0.5f, ImGui.GetFrameHeight() * 0.5f);
            ImGui.Checkbox("All bodies", ref _previewAllBodies);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("List every planet, moon and large asteroid of your systems, not only your colonies,\nto preview a world before founding a colony there.");
            if (noColonies)
                ImGui.TextDisabled(_previewBody == null ? "No colonies: showing the 1 AU figures only." : "No colonies: previewing " + _previewBody.GetName(factionId) + ".");
            return _previewBody;
        }

        /// <summary>The preview rows for <paramref name="body"/>, rebuilt when the world or the design's attributes or mass change.</summary>
        private void GuiPreviewRows(Entity body)
        {
            if (_componentDesigner == null)
                return;
            var receiver = TargetBodyPreview.Live<Pulsar4X.Sensors.SensorReceiverAtb>(_componentDesigner);
            var key = (body, (object?)TargetBodyPreview.Live<EnergySolarGenerationAtb>(_componentDesigner),
                (object?)TargetBodyPreview.Live<CargoTransferAtb>(_componentDesigner),
                (object?)TargetBodyPreview.Live<DropPodAtb>(_componentDesigner), _componentDesigner.MassValue,
                (object?)receiver, _lightPreset);
            PreviewStar? presetStar = PresetStar;
            if (key != _previewKey)
            {
                _previewKey = key;
                _previewRows = TargetBodyPreview.Rows(_componentDesigner, body, GameLifecycle.Instance?.Faction?.Id ?? -1, presetStar);
            }
            _pointedTriangle = null;
            if (receiver is { IsEnergyGen: false })
                GuiSensorPreview(body, receiver, presetStar);
            else if (key.Item2 != null)
                LightCombo(body, "The star lighting the panels in the graph and the rows below: the \"Preview at\" body's own star at its distance, or a spectral-class preset at the Sun's 1 AU flux. The design does not change with it: \"Tuned For\" is what fits it to a star.");
            if (!ImGui.BeginTable("DesignPreviewAtTable", 2, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
                return;
            ImGui.TableSetupColumn("At " + body.GetName(GameLifecycle.Instance?.Faction?.Id ?? -1) + "###previewAtWorld", ImGuiTableColumnFlags.WidthStretch, 0.45f);
            ImGui.TableSetupColumn("###previewAtValue", ImGuiTableColumnFlags.WidthStretch, 0.55f);
            ImGui.TableHeadersRow();
            _hoveredPreviewRow = null;
            foreach (var row in _previewRows)
            {
                ImGui.TableNextColumn();
                if (row.Label == _pointedTriangle)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(ImGuiCol.HeaderHovered));
                ImGui.Text("");
                ImGui.SameLine();
                ImGui.TextUnformatted(row.Label);
                if (ImGui.IsItemHovered())
                {
                    _hoveredPreviewRow = row.Label;
                    ImGui.SetTooltip(row.Tooltip);
                }
                ImGui.TableNextColumn();
                if (row.Verdict != PreviewVerdict.None)
                    ImGui.PushStyleColor(ImGuiCol.Text, row.Verdict == PreviewVerdict.Yes ? Styles.GoodColor : Styles.BadColor);
                ImGui.TextWrapped(row.Value);
                if (row.Verdict != PreviewVerdict.None)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                {
                    _hoveredPreviewRow = row.Label;
                    ImGui.SetTooltip(row.Tooltip);
                }
            }
            ImGui.EndTable();
        }

        /// <summary>
        /// The sensor designer's star hook (docs/plans/sensor-rework.md): which light the reference targets are under (the
        /// "Preview at" body's star or a preset), "Tune to star" and "Tune to thermal", and the triangle view of the
        /// receiver's V over the reference targets at a chosen range. The numbers are in the preview rows below.
        /// </summary>
        private void GuiSensorPreview(Entity body, Pulsar4X.Sensors.SensorReceiverAtb receiver, PreviewStar? presetStar)
        {
            int factionId = GameLifecycle.Instance?.Faction?.Id ?? -1;
            var star = presetStar ?? SensorDesignPreview.StarFor(body, factionId);
            LightCombo(body, "The star lighting the reference targets in the rows below: the \"Preview at\" body's own star at its distance, or a spectral-class preset at the Sun's 1 AU flux. The design does not change with it.");

            if (_componentDesigner != null
                && _componentDesigner.ComponentDesignProperties.TryGetValue("Min Detection Wavelength", out var low)
                && low.PairedPropertyName is { Length: > 0 } pair
                && _componentDesigner.ComponentDesignProperties.TryGetValue(pair, out var high))
            {
                if (star != null)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Tune to star"))
                        Tune(low, high, star.Peak_nm);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"Centre the band on {star.Name}'s peak ({star.Peak_nm:0} nm) at the widest band your Antenna Bandwidth allows there. Narrow it afterwards for sensitivity.");
                }
                ImGui.SameLine();
                double thermal = SensorDesignPreview.ThermalPeak_nm(body);
                if (ImGui.SmallButton("Tune to thermal"))
                    Tune(low, high, thermal);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Centre the band on {body.GetName(factionId)}'s thermal peak ({thermal:0} nm, Wien's law from its temperature) at the widest band allowed. Ships' hulls at 300 K peak near 9,700 nm.");
            }

            if (star != null)
            {
                double km = _sensorPlotRange_m / 1000;
                ImGui.SetNextItemWidth(220);
                if (ImGui.InputDouble("Plot range (km)##sensorPlotRange", ref km, 0, 0, "%.0f"))
                    _sensorPlotRange_m = Math.Clamp(km, 1, 1e13) * 1000;
                var (signals, names) = SensorDesignPreview.TrianglesAt(star, _sensorPlotRange_m);
                _pointedTriangle = SensorTriangleView.Draw("##sensorTriangles", SensorDesignPreview.VOf(receiver, "This design"), signals, names, highlight: _hoveredPreviewRow);
            }
        }

        /// <summary>The "Light" picker: the previewed body's own star, or a spectral-class preset.</summary>
        private void LightCombo(Entity body, string tip)
        {
            var labels = new List<string> { "Star of " + body.GetName(GameLifecycle.Instance?.Faction?.Id ?? -1) };
            labels.AddRange(SensorDesignPreview.Presets.Select(p => p.Name + " (1 AU)"));
            ImGui.Text("Light");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(220);
            if (ImGui.BeginCombo("##previewLight", labels[Math.Clamp(_lightPreset, 0, labels.Count - 1)]))
            {
                for (int i = 0; i < labels.Count; i++)
                    if (ImGui.Selectable(labels[i], i == _lightPreset))
                        _lightPreset = i;
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(tip);
        }

        /// <summary>Sets the band to <see cref="SensorDesignPreview.TuneBand"/> round <paramref name="peak_nm"/>.</summary>
        private void Tune(ComponentDesignProperty low, ComponentDesignProperty high, double peak_nm)
        {
            low.SetMin(); low.SetMax(); low.SetMaxRange(); high.SetMin(); high.SetMax();
            double ideal = (low.Value + high.Value) / 2;
            double fraction = ideal > 0 && low.MaxRangeValue > 0 ? low.MaxRangeValue / ideal : 1;
            double trackMin = Math.Min(low.MinValue, high.MinValue);
            double trackMax = Math.Max(low.MaxValue, high.MaxValue);
            var (min, max) = SensorDesignPreview.TuneBand(peak_nm, fraction, trackMin, trackMax);
            // Widen first so neither handle passes the other on the way.
            high.SetValueFromInput(Math.Max(max, low.Value));
            low.SetValueFromInput(min);
            high.SetValueFromInput(max);
        }

        /// <summary>
        /// Colors a statistic when it has improved (green) or worsened (amber) versus the loaded
        /// baseline design, and shows a signed delta tooltip. Neutral changes keep the default
        /// color but still note the delta. Tooltips always use TextUnformatted so '%' units are safe.
        /// </summary>
        private void RenderValueWithDelta(
            string display,
            double? oldValue,
            double newValue,
            string? unit,
            string statName,
            string? fallbackTooltip = null,
            bool isResourceCost = false)
        {
            var change = StatChange.Unchanged;
            if (oldValue is double old)
                change = ComponentUpgradeHelper.ClassifyChange(old, newValue, ComponentUpgradeHelper.ClassifyStat(_componentDesigner, statName, isResourceCost));

            if (change == StatChange.Better)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
            else if (change == StatChange.Worse)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);

            ImGui.TextUnformatted(display);

            if (ImGui.IsItemHovered())
            {
                string? tip = null;
                if (change != StatChange.Unchanged && oldValue is double baseline)
                    tip = ComponentUpgradeHelper.FormatSignedDelta(newValue - baseline, unit);
                else if (!string.IsNullOrEmpty(fallbackTooltip))
                    tip = fallbackTooltip;

                if (!string.IsNullOrEmpty(tip))
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(tip);
                    ImGui.EndTooltip();
                }
            }

            if (change == StatChange.Better || change == StatChange.Worse)
                ImGui.PopStyleColor();
        }

        private void GuiHintText(ComponentDesignProperty property)
        {
            var value = property.Value;
            var strUnit = property.Unit;
            var displayStr = "";
            switch (strUnit)
            {
                case "KJ":
                {
                    displayStr = Stringify.Energy(value);
                    break;
                }
                default:
                {
                    displayStr = property.Value.ToString() + " " + property.Unit;
                    break;
                }


            }

            Title(property.Name, displayStr);
        }

        private void GuiHintMaxMin(ComponentDesignProperty property)
        {
            Title(property.Name, property.Description);
            MaxMinSliders(property);
            ImGui.NewLine();
        }

        /// <summary>
        /// A linked pair (a fuel tank's volume and radius) as one widget. Either slider sets its own value and becomes
        /// the input; the other follows and is greyed as the computed one, but stays editable so it can be made the
        /// input instead.
        /// </summary>
        private void GuiHintLinkedMaxMin(ComponentDesignProperty first, ComponentDesignProperty second)
        {
            Title(first.Name + " ↔ " + second.Name, "Set either one; the other follows.");

            foreach (var property in new[] { first, second })
            {
                if (property.IsLinkDerived)
                    ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                Title(DesignerWidgetHelper.LinkedLabel(property), property.Description);
                if (property.IsLinkDerived)
                    ImGui.PopStyleColor();
                MaxMinSliders(property);
            }
            ImGui.NewLine();
        }

        private void MaxMinSliders(ComponentDesignProperty property)
        {
            property.SetMax();
            property.SetMin();
            //attribute.SetValue();
            property.SetStep();
            // A fire control's torch wavelength: the stretch no researched detector covers is greyed and refused.
            property.SetGap();
            double gapMin = property.GapMinValue;
            double gapMax = property.GapMaxValue;

            var max = property.MaxValue;
            var min = property.MinValue;
            double val = property.Value;
            var io = ImGui.GetIO();
            double step = DesignerModifierStep.Amount(property.StepValue, io.KeyShift, io.KeyCtrl);
            double fstep = DesignerModifierStep.Amount(property.StepValue, false, true);
            IntPtr valPtr;
            IntPtr stepPtr;
            IntPtr fstepPtr;

            unsafe
            {
                valPtr = new IntPtr(&val);
                stepPtr = new IntPtr(&step);
                fstepPtr = new IntPtr(&fstep);
            }

            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            if (RangeGap.IsOpen(gapMin, gapMax))
                DotSlider.SetNextGap(gapMin, gapMax, $"{ThrustToMassFormat.Format(gapMin)} to {ThrustToMassFormat.Format(gapMax)}: "
                    + "nothing researched covers this. The value may not lie in it.");
            bool slid = property.LogScale
                ? DotSlider.SliderDoubleLog("##scaler" + property.Name, ref val, min, max, property.StepValue)
                : DotSlider.SliderDouble("##scaler" + property.Name, ref val, min, max);
            if (slid)
            {
                property.SetValueFromInput(RangeGap.SnapOutOfGap(val, gapMin, gapMax, property.LogScale));
            }
            ImGui.SetNextItemWidth(sizeAvailable.X);
            if (ImGui.InputScalar("##input" + property.Name, ImGuiDataType.Double, valPtr, stepPtr, fstepPtr))
                property.SetValueFromInput(RangeGap.SnapOutOfGap(val, gapMin, gapMax, property.LogScale));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(DesignerModifierStep.Tooltip);
            if (RangeGap.IsOpen(gapMin, gapMax) && property.Value > gapMin && property.Value < gapMax)
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f),
                    $"{property.Name} lies in a stretch nothing researched covers; move it out to save the design.");
        }

        /// <summary>An on/off option (<see cref="GuiHint.GuiCheckbox"/>): the value is 1 when ticked, 0 when not.</summary>
        private void GuiHintCheckbox(ComponentDesignProperty property)
        {
            bool on = property.Value > 0.5;
            if (ImGui.Checkbox(property.Name + "##check" + property.Name, ref on))
                property.SetValueFromInput(on ? 1 : 0);
            if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(property.Description))
                PlainText.Tooltip(property.Description);
        }

        private void GuiHintMaxMinInt(ComponentDesignProperty property)
        {
            Title(property.Name, property.Description);

            property.SetMax();
            property.SetMin();
            //attribute.SetValue();
            property.SetStep();

            var max = property.MaxValue;
            var min = property.MinValue;
            int val = (int)property.Value;
            var io = ImGui.GetIO();
            double step = DesignerModifierStep.Amount(property.StepValue, io.KeyShift, io.KeyCtrl);
            double fstep = DesignerModifierStep.Amount(property.StepValue, false, true);

            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            bool slid = property.LogScale
                ? DotSlider.SliderIntLog("##scaler" + property.Name, ref val, (int)min, (int)max, property.StepValue)
                : DotSlider.SliderInt("##scaler" + property.Name, ref val, (int)min, (int)max);
            if(slid)
            {
                property.SetValueFromInput(val);
            }

            ImGui.SetNextItemWidth(sizeAvailable.X);
            if(ImGui.InputInt("##input" + property.Name, ref val, (int)step, (int)fstep))
            {
                property.SetValueFromInput(val);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(DesignerModifierStep.Tooltip);
            ImGui.NewLine();
        }

        private void GuiHintMinMaxRange(ComponentDesignProperty lowProperty)
        {
            // Resolve the paired (upper-bound) property.
            if (string.IsNullOrEmpty(lowProperty.PairedPropertyName)
                || !_componentDesigner!.ComponentDesignProperties.TryGetValue(
                    lowProperty.PairedPropertyName, out var highProperty))
            {
                ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f),
                    $"[range slider misconfigured: '{lowProperty.Name}' has no PairedPropertyName]");
                return;
            }

            lowProperty.SetMin(); lowProperty.SetMax(); lowProperty.SetStep();
            lowProperty.SetMaxRange();
            lowProperty.SetGap();
            highProperty.SetMin(); highProperty.SetMax();

            // The two properties share the same allowed band — the wider of the two ends wins.
            double axisMin = Math.Min(lowProperty.MinValue, highProperty.MinValue);
            double axisMax = Math.Max(lowProperty.MaxValue, highProperty.MaxValue);
            double maxGap = lowProperty.MaxRangeValue;
            if (axisMax <= axisMin)
            {
                ImGui.Text(lowProperty.Name + " / " + highProperty.Name + ": no range available");
                return;
            }

            double lowVal = lowProperty.Value;
            double highVal = highProperty.Value;

            // Anchor X / width come from window state, not the cursor — cursor-based reads
            // can drift between two consecutive widgets when something upstream leaves the
            // cursor at a slightly different X, producing visibly misaligned tracks between
            // the paired gravity and pressure sliders. Window pos/size are frame-stable.
            float padX = ImGui.GetStyle().WindowPadding.X;
            float widgetLeftAnchorX = ImGui.GetWindowPos().X + padX;
            float widgetAvailWidth = ImGui.GetWindowSize().X - padX * 2f;

            Title(lowProperty.Name + " ↔ " + highProperty.Name, lowProperty.Description);

            float width = widgetAvailWidth;
            const float TrackHeight = 8f;
            const float HandleRadius = 8f;
            // Inset so a handle at the end of the track is not flush with the row edge.
            // Labels hang off the outer side of their handle and can use this inset.
            const float Padding = 28f;
            float trackY = ImGui.GetCursorScreenPos().Y + HandleRadius + 4f;
            float trackLeftX = widgetLeftAnchorX + Padding;
            float trackRightX = widgetLeftAnchorX + width - Padding;
            float trackWidth = trackRightX - trackLeftX;
            if (trackWidth < 1f) { ImGui.Dummy(new Vector2(width, 1f)); return; }

            // A LogScale pair (a sensor's wavelength band) runs on a log track; drags move a handle to the value under
            // its new pixel, so one code path serves both tracks.
            bool logTrack = lowProperty.LogScale && axisMin > 0;
            double ValueToPx(double v) => logTrack
                ? DotSliderMath.LogValueToPx(v, axisMin, axisMax, trackLeftX, trackWidth)
                : DotSliderMath.ValueToPx(v, axisMin, axisMax, trackLeftX, trackWidth);
            double PxToValue(float x) => logTrack
                ? DotSliderMath.LogPxToValue(x, axisMin, axisMax, trackLeftX, trackWidth)
                : DotSliderMath.PxToValue(x, axisMin, axisMax, trackLeftX, trackWidth);

            float lowPx = (float)ValueToPx(lowVal);
            float highPx = (float)ValueToPx(highVal);

            // An uncovered stretch (a sensor's wavelengths no researched detector reaches) is greyed out; the
            // handles stay out of it and the band may not span it (RangeGap).
            double gapMin = lowProperty.GapMinValue;
            double gapMax = lowProperty.GapMaxValue;
            bool gapOpen = RangeGap.IsOpen(gapMin, gapMax) && gapMax > axisMin && gapMin < axisMax;

            var drawList = ImGui.GetWindowDrawList();
            uint colTrack = ImGui.ColorConvertFloat4ToU32(new Vector4(0.20f, 0.20f, 0.24f, 1.0f));
            uint colFill = ImGui.ColorConvertFloat4ToU32(new Vector4(0.30f, 0.65f, 1.00f, 0.85f));
            uint colHandle = ImGui.ColorConvertFloat4ToU32(new Vector4(0.85f, 0.90f, 1.00f, 1.00f));
            uint colHandleHover = ImGui.ColorConvertFloat4ToU32(new Vector4(1.00f, 1.00f, 1.00f, 1.00f));
            uint colHandleOutline = ImGui.ColorConvertFloat4ToU32(new Vector4(0.10f, 0.15f, 0.25f, 1.00f));

            drawList.AddRectFilled(
                new Vector2(trackLeftX, trackY - TrackHeight * 0.5f),
                new Vector2(trackRightX, trackY + TrackHeight * 0.5f),
                colTrack, 2f);

            drawList.AddRectFilled(
                new Vector2(lowPx, trackY - TrackHeight * 0.5f),
                new Vector2(highPx, trackY + TrackHeight * 0.5f),
                colFill, 2f);

            if (gapOpen)
            {
                var gapTopLeft = new Vector2((float)ValueToPx(gapMin), trackY - TrackHeight * 0.5f - 2f);
                var gapBottomRight = new Vector2((float)ValueToPx(gapMax), trackY + TrackHeight * 0.5f + 2f);
                drawList.AddRectFilled(gapTopLeft, gapBottomRight,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.42f, 0.42f, 0.42f, 0.95f)), 2f);
                drawList.AddRect(gapTopLeft, gapBottomRight,
                    ImGui.ColorConvertFloat4ToU32(new Vector4(0.60f, 0.60f, 0.60f, 1.00f)), 2f);
                if (ImGui.IsMouseHoveringRect(gapTopLeft, gapBottomRight))
                    ImGui.SetTooltip($"{ThrustToMassFormat.Format(gapMin)} to {ThrustToMassFormat.Format(gapMax)}: "
                        + "nothing researched covers this. A band may not lie in it or span it.");
            }

            // Label boxes are known before the hit targets so a drag on the number
            // moves the same handle as the dot.
            uint colLabelBg = ImGui.ColorConvertFloat4ToU32(new Vector4(0.10f, 0.14f, 0.22f, 0.95f));
            uint colLabelBgHot = ImGui.ColorConvertFloat4ToU32(new Vector4(0.16f, 0.24f, 0.38f, 0.98f));
            uint colLabelBorder = ImGui.ColorConvertFloat4ToU32(new Vector4(0.55f, 0.75f, 1.00f, 1.00f));
            uint colLabelText = ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.96f, 1.00f, 1.00f));
            float labelGap = 6f;
            float labelTopY = trackY + HandleRadius + labelGap;
            float peakOverhang = 7f;
            float labelPadX = 6f;
            float labelPadY = 3f;

            string lowText = ThrustToMassFormat.Format(lowVal);
            string highText = ThrustToMassFormat.Format(highVal);
            var lowBox = PeakedLabelDraw.Measure(lowText, labelPadX, labelPadY);
            var highBox = PeakedLabelDraw.Measure(highText, labelPadX, labelPadY);
            float lowBoxW = lowBox.Width;
            float lowBoxH = lowBox.Height;
            float highBoxW = highBox.Width;
            float highBoxH = highBox.Height;

            // Left-handed min: peak on the right edge of the box. Right-handed max: peak on the left.
            // A narrow band still overlaps after that hang, so push the min left and the max right.
            float widgetLeftX = widgetLeftAnchorX;
            float widgetRightX = widgetLeftAnchorX + width;
            float lowLeft = PeakedLabelUi.ClampLeft(
                PeakedLabelUi.PreferredLeft(lowPx, lowBox, PeakedLabelHang.HangLeft),
                lowBoxW, widgetLeftX, widgetRightX);
            float highLeft = PeakedLabelUi.ClampLeft(
                PeakedLabelUi.PreferredLeft(highPx, highBox, PeakedLabelHang.HangRight),
                highBoxW, widgetLeftX, widgetRightX);

            // The slot between the labels is the center triangle plus a hair of air on each side.
            const float midTriW = 8f;
            const float midTriH = 6f;
            const float labelGapX = midTriW + 4f;
            PeakedLabelUi.PushPairApart(
                ref lowLeft, lowBoxW, ref highLeft, highBoxW,
                widgetLeftX, widgetRightX, labelGapX);

            float gapLeft = lowLeft + lowBoxW;
            float gapRight = highLeft;
            float gapW = gapRight - gapLeft;
            float triW = MathF.Min(midTriW, gapW - 4f);
            bool showMidTri = triW >= 4f;
            float midTriX = (gapLeft + gapRight) * 0.5f;
            float midTriTop = labelTopY - midTriH;
            bool midActive = false;
            bool midHot = false;

            // Hit targets: the track between the dots, each dot, each value label,
            // and the center triangle. The track rect is inset by a handle radius
            // so it does not cover the dots. The triangle is submitted after the
            // labels so a label keeps the click where they meet.
            var startCursor = ImGui.GetCursorPos();
            var startScreen = ImGui.GetCursorScreenPos();

            float midLeft = lowPx + HandleRadius;
            float midRight = highPx - HandleRadius;
            if (midRight > midLeft)
            {
                ImGui.SetCursorScreenPos(new Vector2(midLeft, trackY - TrackHeight));
                ImGui.InvisibleButton("##midDrag" + lowProperty.Name,
                    new Vector2(midRight - midLeft, TrackHeight * 2f));
                midActive = ImGui.IsItemActive();
                midHot = midActive || ImGui.IsItemHovered();
            }

            ImGui.SetCursorScreenPos(new Vector2(lowPx - HandleRadius, trackY - HandleRadius));
            ImGui.InvisibleButton("##lowHandle" + lowProperty.Name,
                new Vector2(HandleRadius * 2f, HandleRadius * 2f));
            bool lowActive = ImGui.IsItemActive();
            bool lowHot = lowActive || ImGui.IsItemHovered();
            ImGui.SetCursorScreenPos(new Vector2(lowLeft, labelTopY - peakOverhang));
            ImGui.InvisibleButton("##lowLabel" + lowProperty.Name,
                new Vector2(lowBoxW, lowBoxH + peakOverhang));
            lowActive |= ImGui.IsItemActive();
            lowHot |= lowActive || ImGui.IsItemHovered();
            if (lowActive)
            {
                float dx = ImGui.GetIO().MouseDelta.X;
                if (dx != 0)
                {
                    // low must stay >= highVal - maxGap (gap constraint) AND >= axisMin AND <= highVal
                    double lowFloor = Math.Max(axisMin, highVal - maxGap);
                    double newLow = Math.Clamp(PxToValue(lowPx + dx), lowFloor, highVal);
                    newLow = Math.Min(RangeGap.ClampLow(newLow, highVal, gapMin, gapMax, logTrack), highVal);
                    lowProperty.SetValueFromInput(newLow);
                }
            }

            ImGui.SetCursorScreenPos(new Vector2(highPx - HandleRadius, trackY - HandleRadius));
            ImGui.InvisibleButton("##highHandle" + lowProperty.Name,
                new Vector2(HandleRadius * 2f, HandleRadius * 2f));
            bool highActive = ImGui.IsItemActive();
            bool highHot = highActive || ImGui.IsItemHovered();
            ImGui.SetCursorScreenPos(new Vector2(highLeft, labelTopY - peakOverhang));
            ImGui.InvisibleButton("##highLabel" + lowProperty.Name,
                new Vector2(highBoxW, highBoxH + peakOverhang));
            highActive |= ImGui.IsItemActive();
            highHot |= highActive || ImGui.IsItemHovered();
            if (highActive)
            {
                float dx = ImGui.GetIO().MouseDelta.X;
                if (dx != 0)
                {
                    // high must stay <= lowVal + maxGap (gap constraint) AND >= lowVal AND <= axisMax
                    double highCeil = Math.Min(axisMax, lowVal + maxGap);
                    double newHigh = Math.Clamp(PxToValue(highPx + dx), lowVal, highCeil);
                    newHigh = Math.Max(RangeGap.ClampHigh(newHigh, lowVal, gapMin, gapMax, logTrack), lowVal);
                    highProperty.SetValueFromInput(newHigh);
                }
            }

            if (showMidTri)
            {
                float hitW = MathF.Min(gapW, triW + 6f);
                ImGui.SetCursorScreenPos(new Vector2(midTriX - hitW * 0.5f, midTriTop));
                ImGui.InvisibleButton("##midTri" + lowProperty.Name,
                    new Vector2(hitW, midTriH + 8f));
                midActive |= ImGui.IsItemActive();
                midHot |= midActive || ImGui.IsItemHovered();
            }

            if (midActive)
            {
                float dx = ImGui.GetIO().MouseDelta.X;
                if (dx != 0)
                {
                    // The low handle leads; on a log track the band keeps its width in value, not in pixels.
                    double delta = PxToValue(lowPx + dx) - lowVal;
                    // A band dragged into the uncovered stretch jumps to whichever side its middle has reached.
                    delta = RangeGap.ShiftDelta(lowVal, highVal, delta, gapMin, gapMax, logTrack);
                    // Clamp so neither bound crosses the shared axis limits.
                    double maxUp = axisMax - highVal;
                    double maxDown = axisMin - lowVal;
                    delta = Math.Clamp(delta, maxDown, maxUp);
                    if (Math.Abs(delta) > 0)
                    {
                        lowProperty.SetValueFromInput(lowVal + delta);
                        highProperty.SetValueFromInput(highVal + delta);
                    }
                }
            }
            else if (midHot)
            {
                ImGui.SetTooltip("Drag to shift the whole range");
            }

            if (lowHot || highHot || midHot)
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);

            // Draw handles last so they sit on top of the fill.
            drawList.AddCircleFilled(new Vector2(lowPx, trackY), HandleRadius,
                lowHot ? colHandleHover : colHandle);
            drawList.AddCircle(new Vector2(lowPx, trackY), HandleRadius, colHandleOutline, 16, 1.5f);
            drawList.AddCircleFilled(new Vector2(highPx, trackY), HandleRadius,
                highHot ? colHandleHover : colHandle);
            drawList.AddCircle(new Vector2(highPx, trackY), HandleRadius, colHandleOutline, 16, 1.5f);

            float lowLabelBottomY = PeakedLabelDraw.Draw(
                drawList, lowPx, labelTopY, peakOverhang, labelPadX, labelPadY,
                lowLeft, lowText, lowHot ? colLabelBgHot : colLabelBg, lowHot ? colHandleHover : colLabelBorder,
                colLabelText);
            float highLabelBottomY = PeakedLabelDraw.Draw(
                drawList, highPx, labelTopY, peakOverhang, labelPadX, labelPadY,
                highLeft, highText, highHot ? colLabelBgHot : colLabelBg, highHot ? colHandleHover : colLabelBorder,
                colLabelText);

            if (showMidTri)
            {
                var triTip = new Vector2(midTriX, midTriTop);
                var triL = new Vector2(midTriX - triW * 0.5f, labelTopY);
                var triR = new Vector2(midTriX + triW * 0.5f, labelTopY);
                uint triFill = midHot ? colLabelBgHot : colLabelBg;
                uint triBorder = midHot ? colHandleHover : colLabelBorder;
                drawList.AddTriangleFilled(triTip, triL, triR, triFill);
                drawList.AddLine(triTip, triL, triBorder, 1.2f);
                drawList.AddLine(triL, triR, triBorder, 1.2f);
                drawList.AddLine(triR, triTip, triBorder, 1.2f);
            }

            float labelsBottomY = Math.Max(lowLabelBottomY, highLabelBottomY);
            // Height is from the reserved start of the widget, not the cursor left by the last
            // InvisibleButton (which sits in the label band and made this Dummy too short, so the
            // typed inputs overlapped the peaked labels).
            float widgetHeight = MathF.Max(1f, labelsBottomY - startScreen.Y + 8f);
            ImGui.SetCursorPos(startCursor);
            ImGui.Dummy(new Vector2(width, widgetHeight));
            ImGui.Spacing();

            // Typed and stepped fields so a value can be entered precisely, not only dragged.
            float gap = ImGui.GetStyle().ItemSpacing.X;
            float rowW = ImGui.GetContentRegionAvail().X;
            float inputW = MathF.Max(40f, (rowW - gap) * 0.5f);
            double baseStep = lowProperty.StepValue != 0 ? lowProperty.StepValue : (axisMax - axisMin) / 100.0;
            var rangeIo = ImGui.GetIO();
            double rangeStep = DesignerModifierStep.Amount(baseStep, rangeIo.KeyShift, rangeIo.KeyCtrl);
            double rangeFast = DesignerModifierStep.Amount(baseStep, false, true);
            double lowEdit = lowVal;
            double highEdit = highVal;
            unsafe
            {
                double* lowPtr = &lowEdit;
                double* highPtr = &highEdit;
                double* stepPtr = &rangeStep;
                double* fastPtr = &rangeFast;
                ImGui.SetNextItemWidth(inputW);
                if (ImGui.InputScalar("##range-low" + lowProperty.Name, ImGuiDataType.Double,
                        new IntPtr(lowPtr), new IntPtr(stepPtr), new IntPtr(fastPtr)))
                {
                    double lowFloor = Math.Max(axisMin, highVal - maxGap);
                    double newLow = Math.Clamp(lowEdit, lowFloor, highVal);
                    lowProperty.SetValueFromInput(Math.Min(RangeGap.ClampLow(newLow, highVal, gapMin, gapMax, logTrack), highVal));
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Minimum. " + DesignerModifierStep.Tooltip);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(inputW);
                if (ImGui.InputScalar("##range-high" + lowProperty.Name, ImGuiDataType.Double,
                        new IntPtr(highPtr), new IntPtr(stepPtr), new IntPtr(fastPtr)))
                {
                    double highCeil = Math.Min(axisMax, lowVal + maxGap);
                    double newHigh = Math.Clamp(highEdit, lowVal, highCeil);
                    highProperty.SetValueFromInput(Math.Max(RangeGap.ClampHigh(newHigh, lowVal, gapMin, gapMax, logTrack), lowVal));
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Maximum. " + DesignerModifierStep.Tooltip);
            }
            string? gapProblem = RangeGap.Problem(lowProperty.Value, highProperty.Value, gapMin, gapMax);
            if (gapProblem != null)
                ImGui.TextColored(Styles.BadColor, $"The band is refused: {gapProblem} "
                    + $"({ThrustToMassFormat.Format(gapMin)} to {ThrustToMassFormat.Format(gapMax)}). Move it to one side.");
            ImGui.NewLine();
        }

        private void GuiHintTechSelection(ComponentDesignProperty property, FactionInfoDB designInfo)
        {
            Title(property.Name, property.Description);

            int i = 0;
            _techSDs = new Tech[property.GuidDictionary.Count];
            _techNames = new string[property.GuidDictionary.Count];
            foreach (var kvp in property.GuidDictionary)
            {
                Tech sd = designInfo.Data.Techs[(string)kvp.Key];
                _techSDs[i] = sd;
                _techNames[i] = sd.Name;
                i++;
            }

            ImGui.TextWrapped(property.Value.ToString());

            if (ImGui.Combo("Select Tech", ref _techSelectedIndex, _techNames, _techNames.Length))
            {
                property.SetValueFromString(_techSDs[_techSelectedIndex].UniqueID);
            }

            ImGui.NewLine();
        }

        private void GuiHintEnumSelection(ComponentDesignProperty property)
        {
            // Every value from the property's min to its max, both ends included, that the enum names (a Flag Deck's Sector,
            // a shuttlebay's Standard without Composite Materials); each shown by its [Description] if it has one.
            int minValue = Math.Max((int)property.MinValue, 0);
            int maxValue = (int)property.MaxValue;
            var values = new List<int>();
            var labels = new List<string>();
            for (int v = minValue; v <= maxValue; v++)
            {
                if (!Enum.IsDefined(property.EnumType, v))
                    continue;
                values.Add(v);
                labels.Add(EnumLabel(property.EnumType, v));
            }
            _listNames = labels.ToArray();
            int selection = values.IndexOf((int)Math.Round(property.Value));

            Title(property.Name, property.Description);

            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            AutotestEnumComboAt[property.Name] = ImGui.GetCursorScreenPos() + new Vector2(30f, ImGui.GetFrameHeight() * 0.5f);
            if (ImGui.Combo("###Select", ref selection, _listNames, _listNames.Length) && selection >= 0)
            {
                property.ListSelection = values[selection] - minValue;
                property.SetValueFromInput(values[selection]);
                // A seat set back to None closes up, so one empty dropdown follows the filled ones.
                if (property.EnumType == typeof(GameEngine.People.OfficerSeatRole) && _componentDesigner != null)
                    GameEngine.People.OfficerSeatsAtb.CloseGaps(_componentDesigner);
            }

            ImGui.NewLine();
        }

        /// <summary>An enum value's label: its [Description], else its name with spaces before inner capitals ("LongRange" "Long Range").</summary>
        internal static string EnumLabel(Type enumType, int value)
        {
            string name = Enum.GetName(enumType, value) ?? value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var field = enumType.GetField(name);
            if (field?.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).FirstOrDefault() is System.ComponentModel.DescriptionAttribute described)
                return described.Description;
            return System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        }

        private void GuiHintOrdnanceSelection(ComponentDesignProperty property, FactionInfoDB designInfo)
        {
            var (names, ordnances) = OrdnanceSelectionList.Build(designInfo.MissileDesigns);
            _listNames = names;

            Title(property.Name, property.Description);

            string selectedId = property.ResultAsString;
            int match = Array.FindIndex(ordnances, o => o.UniqueID == selectedId);
            property.ListSelection = match;

            string display = match >= 0
                ? ordnances[match].Name
                : (string.IsNullOrEmpty(selectedId) ? "(none)" : selectedId);
            ImGui.TextWrapped(display);

            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            if (ImGui.Combo("###Select", ref property.ListSelection, _listNames, _listNames.Length)
                && property.ListSelection >= 0 && property.ListSelection < ordnances.Length)
            {
                property.SetValueFromString(ordnances[property.ListSelection].UniqueID);
            }

            ImGui.NewLine();
        }

        private void GuiHintFuelTypeSelection(ComponentDesignProperty property, FactionInfoDB designInfo)
        {

            var cargoTypesToDisplay = GetFuelTypes(property, designInfo);
            var names = new List<string>();
            foreach (var cargoType in cargoTypesToDisplay)
            {
                names.Add(cargoType.Name);
            }

            string[] arrayNames = names.ToArray();

            Title(property.Name, property.Description);

            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            if(ImGui.Combo("###cargotypeselection", ref property.ListSelection, arrayNames, arrayNames.Length))
            {
                property.SetValueFromString(cargoTypesToDisplay[property.ListSelection].UniqueID);
            }
        }

        List<ICargoable> GetFuelTypes(ComponentDesignProperty property, FactionInfoDB designInfo)
        {
            var cargoTypesToDisplay = new List<ICargoable>();

            foreach(string cargoType in property.GuidDictionary.Keys)
            {
                var fuelType = property.GuidDictionary[cargoType].StrResult;
                string cargoTypeID = cargoType.ToString();
                var cargos = designInfo.Data.CargoGoods.GetAll().Where(c => c.Value.CargoTypeID.Equals(cargoTypeID));
                foreach(var cargo in cargos)
                {
                    if(cargo.Value is ProcessedMaterial
                       && ((ProcessedMaterial)cargo.Value).Formulas != null
                       && ((ProcessedMaterial)cargo.Value).Formulas.ContainsKey("ExhaustVelocity")
                       && ((ProcessedMaterial)cargo.Value).Formulas["ExhaustVelocity"].IsNotNullOrEmpty()
                       && ((ProcessedMaterial)cargo.Value).Formulas.ContainsKey("FuelType")
                       && ((ProcessedMaterial)cargo.Value).Formulas["FuelType"] == fuelType)
                    {
                        cargoTypesToDisplay.Add(cargo.Value);
                    }
                }
            }
            return cargoTypesToDisplay;
        }

        /// <summary>
        /// Reads whatever the designer UI would read for this property's GuiHint,
        /// without drawing. Headless tests call this to cover the same getters as a frame,
        /// including the Mineral Type path that used to call <c>Value</c> / <c>DResult</c>
        /// on a string and crash.
        /// </summary>
        internal static void ReadGuiHintValues(ComponentDesignProperty property)
        {
            _ = property.IsEnabled;
            _ = property.Description;
            switch (property.GuiHint)
            {
                case 0:
                case GuiHint.None:
                    break;
                case GuiHint.GuiTextDisplay:
                    // The stats table reads Value inside a try/catch so non-numeric
                    // display text is skipped rather than crashing the designer.
                    try { _ = property.Value; }
                    catch { }
                    break;
                case GuiHint.GuiSelectionMaxMin:
                case GuiHint.GuiSelectionMaxMinInt:
                case GuiHint.GuiSelectionMinMaxRange:
                case GuiHint.GuiEnumSelectionList:
                case GuiHint.GuiTechSelectionList:
                case GuiHint.GuiCheckbox:
                    _ = property.Value;
                    break;
                case GuiHint.GuiOrdnanceSelectionList:
                    _ = property.ResultAsString;
                    break;
                case GuiHint.GuiTextSelectionFormula:
                    _ = property.ResultAsString;
                    property.SyncListSelectionFromFormula();
                    break;
                case GuiHint.GuiFuelTypeSelection:
                    _ = property.ValueString;
                    break;
                case GuiHint.GuiTechCategorySelection:
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private void GuiHintTextSelectionFormula(ComponentDesignProperty property, FactionInfoDB designInfo, FactionTechDB designTechs)
        {
            // Options the faction has not unlocked are not listed, unless the edited design uses one.
            _keptOptionValues.TryGetValue(property.Name, out var keepValue);
            var visible = DesignerWidgetHelper.VisibleOptions(designInfo.Data, property, keepValue);
            var fallback = DesignerWidgetHelper.FallbackOption(Template!, property, visible);
            if (fallback != null)
                property.SetValueFromDictionaryExpression(fallback);
            _listNames = visible.ToArray();

            property.SyncListSelectionFromFormula();
            int selection = visible.IndexOf(property.SelectedDictionaryKey ?? "");

            Title(property.Name, property.Description);

            ImGui.TextWrapped(property.ResultAsString);

            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            if (ImGui.Combo("###Select", ref selection, _listNames, _listNames.Length))
            {
                property.SetValueFromDictionaryExpression(_listNames[selection]);
                property.SyncListSelectionFromFormula();
            }

            // A dropdown whose options change the cost (a fuel tank's shell material) gets a comparison table;
            // one whose options all cost the same (a mine's mineral) does not.
            var options = OptionStatsFor(property, designInfo, designTechs).Where(o => visible.Contains(o.Label)).ToList();
            if (DesignerWidgetHelper.OptionsDiffer(options))
                GuiOptionComparison(property, options, designInfo);
        }

        private List<DesignerOptionStats> OptionStatsFor(ComponentDesignProperty property, FactionInfoDB designInfo, FactionTechDB designTechs)
        {
            var inputs = DesignerInputs.Extract(_componentDesigner!);
            if (_optionStats.TryGetValue(property.Name, out var cached) && cached.Inputs.SequenceEqual(inputs))
                return cached.Options;
            var options = DesignerInputs.OptionStats(designInfo.Data, designTechs, Template!, inputs, property.Name);
            _optionStats[property.Name] = (inputs, options);
            return options;
        }

        private void GuiOptionComparison(ComponentDesignProperty property, List<DesignerOptionStats> options, FactionInfoDB designInfo)
        {
            var rows = DesignerWidgetHelper.OptionRows(options, property.SelectedDictionaryKey,
                ComponentUpgradeHelper.DisplayUnits(_componentDesigner!),
                id => DesignerWidgetHelper.GoodName(designInfo, id));

            if (ImGui.BeginTable("OptionComparison", 4, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn(property.Name, ImGuiTableColumnFlags.WidthStretch, 0.4f);
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.WidthStretch, 0.2f);
                ImGui.TableSetupColumn("Cost", ImGuiTableColumnFlags.WidthStretch, 0.2f);
                ImGui.TableSetupColumn("Build Points", ImGuiTableColumnFlags.WidthStretch, 0.2f);
                ImGui.TableHeadersRow();

                foreach (var row in rows)
                {
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable(row.Label, row.Selected, ImGuiSelectableFlags.SpanAllColumns))
                    {
                        property.SetValueFromDictionaryExpression(row.Label);
                        property.SyncListSelectionFromFormula();
                    }
                    if (ImGui.IsItemHovered() && row.Details.Length > 0)
                    {
                        ImGui.BeginTooltip();
                        ImGui.TextUnformatted(row.Details);
                        ImGui.EndTooltip();
                    }
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Mass);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.Cost);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(row.BuildPoints);
                }
                ImGui.EndTable();
            }
            ImGui.NewLine();
        }

        private void GuiHintTechCategorySelection(ComponentDesignProperty property, GlobalUIState uiState)
        {
            // Only categories that hold a tech, plus Designs (the scientist roll's list).
            var categoryIds = Pulsar4X.People.CommanderFactory.TechCategoryRollWeights(GameLifecycle.Instance!.Game!);
            _listNames = new string[categoryIds.Count];

            int i = 0;
            foreach (var (id, _) in categoryIds)
            {
                _listNames[i] = GameLifecycle.Instance!.Game!.TechCategories[id].Name;
                i++;
            }

            Title(property.Name, property.Description);
            var sizeAvailable = ImGui.GetContentRegionAvail();
            ImGui.SetNextItemWidth(sizeAvailable.X);
            if (ImGui.Combo("###Select", ref property.ListSelection, _listNames, _listNames.Length))
            {
                var name = _listNames[property.ListSelection];
                var value = GameLifecycle.Instance!.Game!.TechCategories.Where(c => c.Value.Name.Equals(name)).First();
                property.SetValueFromString(value.Key);
            }
        }

        private void DisplayPleaseSelectTemplate()
        {
            var windowContentSize = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("ComponentDesignSelectTemplate", windowContentSize, ImGuiChildFlags.None))
            {
                string message = "Please select a template on the left.";
                var size = ImGui.GetContentRegionAvail();
                var textSize = ImGui.CalcTextSize(message);
                ImGui.SetCursorPos(new Vector2(size.X / 2 - textSize.X / 2, size.Y / 2 - textSize.Y / 2));
                ImGui.Text(message);
            }
            ImGui.EndChild();
        }

        private void DisplayCreatedTemplate()
        {
            var windowContentSize = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("ComponentDesignCreated", windowContentSize, ImGuiChildFlags.None))
            {
                string message = "Design has been created, it will now be availble to Research.";
                var size = ImGui.GetContentRegionAvail();
                var textSize = ImGui.CalcTextSize(message);
                ImGui.SetCursorPos(new Vector2(size.X / 2 - textSize.X / 2, size.Y / 2 - textSize.Y / 2));
                ImGui.Text(message);
            }
            ImGui.EndChild();
        }

        private void Title(string title, string tooltip)
        {
            ImGui.Text(title);

            if(tooltip.IsNullOrEmpty()) return;

            ImGui.SameLine();
            ImGui.Text("[?]");
            if(ImGui.IsItemHovered())
                PlainText.Tooltip(tooltip);
        }
    }
}

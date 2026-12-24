using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;

namespace Pulsar4X.Client
{
    public class ComponentDesignWindow : UniquePulsarGuiWindow<ComponentDesignWindow>
    {
        // Derived lookups, rebuilt only when a new ComponentDesignsSnapshot is pushed (reference
        // change) — the server pushes one on connect, whenever a design is created, and when
        // research completes (tech can change what a saved design would evaluate to).
        private static ComponentDesignsSnapshot? designs;
        private static List<ComponentTemplateSummary> filteredTemplates = new();
        private static readonly DesignFilterWidget _templateFilter = new();
        private static ComponentTemplateSummary? selectedTemplate;
        private static Dictionary<string, List<StatDelta>> _upgradeDeltas = new();
        private static bool _hideObsolete = true;

        private ComponentDesignWindow() { }

        internal static ComponentDesignWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<ComponentDesignWindow>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new ComponentDesignWindow());
        }

        /// <summary>Dev autotest: selects the template <paramref name="templateId"/> as a click on it does. False when the faction has no such template.</summary>
        internal static bool SelectTemplate(string templateId)
        {
            var template = _uiState.GameClient?.Galaxy?.ComponentDesigns?.Templates.FirstOrDefault(t => t.Id == templateId);
            if (template == null)
                return false;
            selectedTemplate = template;
            ComponentDesignDisplay.GetInstance().SetTemplate(template, _uiState);
            return true;
        }

        /// <summary>Opens the designer on the component design <paramref name="designId"/>, with its template picked, or as it was when the id is null.</summary>
        // Opened with no design: the embedded designer shows the template list to start from.
        bool _newComponent;

        internal void Open(string? designId)
        {
            _newComponent = designId == null;
            var snapshot = _uiState.GameClient?.Galaxy?.ComponentDesigns;
            var design = designId == null ? null : snapshot?.Designs.FirstOrDefault(d => d.Id == designId);
            var template = design == null ? null : snapshot!.Templates.FirstOrDefault(t => t.Id == design.TemplateId);
            if (design == null || template == null)
                return;
            selectedTemplate = template;
            ComponentDesignDisplay.GetInstance().SetFromComponent(design, _uiState);
        }

        private static void RefreshDerivedData(ComponentDesignsSnapshot snapshot)
        {
            designs = snapshot;
            _upgradeDeltas = ComputeUpgradeDeltas(snapshot);
        }

        /// <summary>
        /// Replay each saved design at current tech and cache improved-stat deltas. This is
        /// expensive, so it runs once per snapshot reference change — never in the 60fps list loop.
        /// </summary>
        private static Dictionary<string, List<StatDelta>> ComputeUpgradeDeltas(ComponentDesignsSnapshot snapshot)
        {
            var result = new Dictionary<string, List<StatDelta>>();
            if (_uiState.Lifecycle is not IDesignDataProvider provider
                || !provider.TryGetDesignData(out var info, out var techs))
                return result;

            foreach (var design in snapshot.Designs)
            {
                if (design.PropertyValues == null || design.PropertyValues.Count == 0)
                    continue;
                if (!info.Data.ComponentTemplates.TryGetValue(design.TemplateId, out var blueprint))
                    continue;

                try
                {
                    var designer = DesignerInputs.Build(info.Data, techs, blueprint, design.PropertyValues);
                    var improved = ComponentUpgradeHelper.ImprovedDeltas(
                        ComponentUpgradeHelper.Compare(design, designer));
                    if (improved.Count > 0)
                        result[design.Id] = improved;
                }
                catch
                {
                    // A design that cannot be replayed (missing property, bad formula) is simply not flagged.
                }
            }

            return result;
        }

        internal override void Display()
        {
            if(!IsActive) return;

            ImGui.SetNextWindowSize(new Vector2(1200, 780), ImGuiCond.FirstUseEver);

            using (var w = Window.Scope("Component Designer", ref IsActive, _flags))
            {
                if (w.Visible)
                    DrawContent(true);
            }
        }

        /// <summary>
        /// The designer inside another window (the Design panel), without its list of saved designs. The template list
        /// shows only for a new component, which starts from one.
        /// </summary>
        internal void DrawEmbedded() => DrawContent(false);

        void DrawContent(bool withList)
        {
            var snapshot = _uiState.GameClient?.Galaxy?.ComponentDesigns;
            if (snapshot != null && !ReferenceEquals(snapshot, designs))
                RefreshDerivedData(snapshot);

            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            bool templates = withList || _newComponent;
            float designShare = withList ? 0.7f : templates ? 0.85f : 1f;
            if (templates)
            {
                if (ImGui.BeginChild("ComponentDesignSelection", new Vector2(windowContentSize.X * 0.15f, windowContentSize.Y), ImGuiChildFlags.Borders))
                    DisplayTemplateSelection();
                ImGui.EndChild();
                ImGui.SameLine();
            }
            if (withList)
            {
                if (ImGui.BeginChild("ComponentSelection", new Vector2(windowContentSize.X * 0.15f, windowContentSize.Y), ImGuiChildFlags.Borders))
                    DisplayComponentList();
                ImGui.EndChild();
                ImGui.SameLine();
            }
            if (ImGui.BeginChild("ComponentDesign", new Vector2(windowContentSize.X * designShare - (windowContentSize.X * 0.01f), windowContentSize.Y), ImGuiChildFlags.None))
            {
                if (selectedTemplate != null)
                    ComponentDesignDisplay.GetInstance().Display(_uiState);
                else
                    ImGui.TextDisabled("Pick a template to start from.");
            }
            ImGui.EndChild();
        }

        void DisplayTemplateSelection()
        {
            DisplayHelpers.Header("Select a Template",
                                  "Component Templates act as a framework for designing components.\n\n" +
                                  "Select a template and then design the attributes of the component to your specification.\n" +
                                  "Once the design is created it will be available to produce on the colonies with the appropriate\n" +
                                  "installations.");

            if (designs != null)
            {
                _templateFilter.Draw("##template-filter", designs.Templates, DesignFilterWidget.DescribeTemplate, out filteredTemplates);
            }
            else
            {
                filteredTemplates = new List<ComponentTemplateSummary>();
            }

            // selectedTemplate is kept by template Id / value equality, not by filtered index, so
            // changing the Category/Type/search filter cannot point at the wrong template or
            // throw if the previous selection is hidden.
            foreach(var template in filteredTemplates)
            {
                bool isSelected = selectedTemplate != null && selectedTemplate.Id == template.Id;
                if (ImGui.Selectable(template.Name + "###component-" + template.Id, isSelected))
                {
                    selectedTemplate = template;
                    ComponentDesignDisplay.GetInstance().SetTemplate(selectedTemplate, _uiState);
                }
                TutorialHighlight.Item("componentdesign-template:" + template.Id);
                DisplayHelpers.DescriptiveTooltip(template.Name, template.ComponentType, template.Description);
            }
        }

        void DisplayComponentList()
        {
            DisplayHelpers.Header("Current Component Designs of this type",
                                  "Right-click a design to mark it obsolete or current.\n" +
                                  "An obsolete design is not offered for new production; parts already built keep working.");

            if (designs != null && selectedTemplate != null)
            {
                var ofTemplate = designs.Designs.Where(d => d.TemplateId == selectedTemplate.Id).ToList();
                if (ObsoleteDesignUi.AnyObsolete(ofTemplate, d => d.IsObsolete))
                    ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-components", ref _hideObsolete);

                // Prototypes are read from the local design data; the summary snapshot does not carry it.
                FactionInfoDB? designInfo = null;
                if (_uiState.Lifecycle is IDesignDataProvider provider && provider.TryGetDesignData(out var found, out _))
                    designInfo = found;

                foreach (var design in ObsoleteDesignUi.Visible(ofTemplate, d => d.IsObsolete, _hideObsolete))
                {
                    bool prototype = designInfo != null && designInfo.ComponentDesigns.TryGetValue(design.Id, out var local)
                        && DesignerWidgetHelper.IsPrototype(designInfo.Data, local);
                    bool upgradeable = _upgradeDeltas.TryGetValue(design.Id, out var improved) && improved.Count > 0;
                    bool plusHovered = false;
                    if (upgradeable)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
                        ImGui.TextUnformatted("[+]");
                        ImGui.PopStyleColor();
                        plusHovered = ImGui.IsItemHovered();
                        ImGui.SameLine();
                    }

                    bool tint = prototype || design.IsObsolete;
                    if (tint)
                        ImGui.PushStyleColor(ImGuiCol.Text, prototype ? PrototypeDesignUi.Colour : Styles.DescriptiveColor);
                    string label = ObsoleteDesignUi.Label(PrototypeDesignUi.Label(design.Name, prototype), design.IsObsolete);
                    if (ImGui.Selectable(label + "###component-" + design.Id, false))
                    {
                        ComponentDesignDisplay.GetInstance().SetFromComponent(design, _uiState);
                    }
                    if (tint)
                        ImGui.PopStyleColor();
                    if (prototype && !upgradeable && ImGui.IsItemHovered())
                        ImGui.SetTooltip(PrototypeDesignUi.Tooltip);

                    // The server pushes a fresh ComponentDesignsSnapshot after the command, which redraws the list.
                    if (ImGui.BeginPopupContextItem())
                    {
                        if (ImGui.MenuItem(ObsoleteDesignUi.ToggleLabel(design.IsObsolete) + "###obsolete-" + design.Id)
                            && _uiState.GameClient is { } client)
                        {
                            client.SubmitCommandAsync(ObsoleteDesignUi.ToggleComponent(client.Session.FactionId, design.Id, design.IsObsolete));
                        }
                        ImGui.EndPopup();
                    }

                    if (upgradeable && (plusHovered || ImGui.IsItemHovered()))
                    {
                        var tooltip = FormatUpgradeTooltip(improved!);
                        ImGui.BeginTooltip();
                        if (prototype)
                            ImGui.TextColored(PrototypeDesignUi.Colour, PrototypeDesignUi.Tooltip);
                        ImGui.TextUnformatted(tooltip);
                        ImGui.EndTooltip();
                    }
                }
            }

            ImGui.BeginDisabled();
            if(ImGui.Button("Create Template", new Vector2(204f, 0f)))
            {

            }
            ImGui.EndDisabled();

        }

        static string FormatUpgradeTooltip(List<StatDelta> improved)
        {
            var sb = new StringBuilder("Upgrade available:");
            foreach (var delta in improved)
            {
                sb.Append('\n');
                sb.Append(delta.Name);
                sb.Append(": ");
                sb.Append(delta.FormatSignedDelta());
            }
            return sb.ToString();
        }
    }
}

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
        private static Dictionary<string, List<StatDelta>> _upgradeDeltas = new();

        /// <summary>One working draft: the template picked, the design on the sliders and the template list's filter.</summary>
        private sealed class Draft
        {
            public required ComponentDesignDisplay Display;
            public ComponentTemplateSummary? Template;
            /// <summary>The one filter over the templates and the saved designs, and the template the designs are narrowed to.</summary>
            public readonly DesignerLists Lists = new();
            /// <summary>The saved design loaded on the sliders, kept while it is looked at; null for a new one.</summary>
            public string? Loaded;
            // Opened with no design: the embedded designer shows the template list to start from.
            public bool New = true;
        }

        // The window's own draft, over every template, and one for each of the Design panel's tabs, so going from tab to tab
        // changes nothing in them.
        private readonly Draft _windowDraft = new() { Display = ComponentDesignDisplay.GetInstance() };
        private readonly Draft _componentDraft = new() { Display = new ComponentDesignDisplay() };
        private readonly Draft _facilityDraft = new() { Display = new ComponentDesignDisplay() };

        private ComponentDesignWindow() { }

        /// <summary>Test hook: what the Design panel's Ship Kit or Facilities tab has on its sliders.</summary>
        internal ComponentDesignDisplay DisplayForTest(bool facility) => (facility ? _facilityDraft : _componentDraft).Display;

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
            var draft = GetInstance()._windowDraft;
            draft.Template = template;
            draft.Lists.PickTemplate(template.Id);
            draft.Display.SetTemplate(template, _uiState);
            return true;
        }

        /// <summary>Opens the Design panel's component or facility designer on the design <paramref name="designId"/>, with its template
        /// picked, or as it was, beside the template list, when the id is null.</summary>
        internal void Open(string? designId, bool facility)
        {
            var draft = facility ? _facilityDraft : _componentDraft;
            draft.New = designId == null;
            // Already open: its unsaved changes stay, as in the ship designer.
            if (designId != null && designId == draft.Display.EditedDesignId)
                return;
            var snapshot = _uiState.GameClient?.Galaxy?.ComponentDesigns;
            var design = designId == null ? null : snapshot?.Designs.FirstOrDefault(d => d.Id == designId);
            var template = design == null ? null : snapshot!.Templates.FirstOrDefault(t => t.Id == design.TemplateId);
            if (design == null || template == null)
                return;
            draft.Template = template;
            draft.Lists.Reveal(template.Id);
            draft.Loaded = design.Id;
            draft.Display.SetFromComponent(design, _uiState);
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
                    DrawContent(_windowDraft, true, designs => designs.Templates);
            }
        }

        /// <summary>
        /// The designer inside another window (the Design panel), without its list of saved designs, on the colony facilities or on
        /// every other part. The template list shows only for a new one, which starts from a template, and once a design is saved.
        /// </summary>
        internal void DrawEmbedded(bool facility)
        {
            // The two tabs draw the same widgets: their own ids keep each one's scrolling and text fields apart.
            ImGui.PushID(facility ? "facility" : "component");
            DrawContent(facility ? _facilityDraft : _componentDraft, false,
                designs => designs.Templates.Where(t => DesignTabs.IsFacility(t) == facility).ToList());
            ImGui.PopID();
        }

        void DrawContent(Draft draft, bool withList, Func<ComponentDesignsSnapshot, IReadOnlyList<ComponentTemplateSummary>> offered)
        {
            var snapshot = _uiState.GameClient?.Galaxy?.ComponentDesigns;
            if (snapshot != null && !ReferenceEquals(snapshot, designs))
                RefreshDerivedData(snapshot);

            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            // The Ground Kit Designer's sidebar: templates on top, every saved design of this kind under them, always in view.
            var sidebar = new Vector2(DesignerSidebar.Width(windowContentSize.X), windowContentSize.Y);
            bool facility = ReferenceEquals(draft, _facilityDraft);
            IReadOnlyList<ComponentTemplateSummary> templates = designs != null ? offered(designs) : Array.Empty<ComponentTemplateSummary>();
            IReadOnlyList<ComponentDesignSummary> ofKind = designs != null
                ? designs.Designs.Where(d => withList || IsFacilityDesign(d) == facility).ToList()
                : Array.Empty<ComponentDesignSummary>();
            DesignerSidebar.Draw(facility ? "facility-sidebar" : "component-sidebar", sidebar,
                () =>
                {
                    if (designs != null)
                        draft.Lists.DrawFilter("##design-filter", DesignerLists.Entries(templates, DesignFilterWidget.DescribeTemplate, ofKind, DescribeDesign));
                },
                () => DisplayTemplateSelection(draft, templates),
                () => DisplayDesignList(draft, facility, withList, ofKind));
            ImGui.SameLine();
            if (ImGui.BeginChild("ComponentDesign", new Vector2(0, windowContentSize.Y), ImGuiChildFlags.None))
            {
                if (draft.Template != null)
                    draft.Display.Display(_uiState);
                else
                    ImGui.TextDisabled("Pick a template to start from.");
            }
            ImGui.EndChild();
        }

        void DisplayTemplateSelection(Draft draft, IReadOnlyList<ComponentTemplateSummary> templates)
        {
            DisplayHelpers.Header("Select a Template",
                                  "Component Templates act as a framework for designing components.\n\n" +
                                  "Select a template and then design the attributes of the component to your specification.\n" +
                                  "Once the design is created it will be available to produce on the colonies with the appropriate\n" +
                                  "installations.");

            filteredTemplates = draft.Lists.Templates(templates, DesignFilterWidget.DescribeTemplate);

            // The picked template is kept by template Id / value equality, not by filtered index, so
            // changing the Category/Type/search filter cannot point at the wrong template or
            // throw if the previous selection is hidden.
            foreach(var template in filteredTemplates)
            {
                bool isSelected = draft.Template != null && draft.Template.Id == template.Id;
                if (ImGui.Selectable(template.Name + "###component-" + template.Id, isSelected))
                {
                    draft.Template = template;
                    draft.Lists.PickTemplate(template.Id);
                    draft.Loaded = null;
                    draft.Display.SetTemplate(template, _uiState);
                }
                TutorialHighlight.Item("componentdesign-template:" + template.Id);
                DisplayHelpers.DescriptiveTooltip(template.Name, template.ComponentType, template.Description);
            }
        }

        /// <summary>Whether a saved design is a colony facility, by its template's mounts (<see cref="DesignTabs.IsFacility"/>).</summary>
        static bool IsFacilityDesign(ComponentDesignSummary design)
            => designs?.Templates.FirstOrDefault(t => t.Id == design.TemplateId) is { } template && DesignTabs.IsFacility(template);

        static ComponentTemplateSummary? TemplateOf(ComponentDesignSummary design)
            => designs?.Templates.FirstOrDefault(t => t.Id == design.TemplateId);

        /// <summary>A saved design's filter entry: its template's categories and type, plus whether it is one's own or from the game data.</summary>
        static DesignFilterEntry DescribeDesign(ComponentDesignSummary design)
        {
            var template = TemplateOf(design);
            var categories = (template != null ? DesignFilterWidget.TemplateCategories(template) : Array.Empty<string>())
                .Append(DesignerSidebar.IsCustomDesign(design.Id) ? "Your own" : "Stock design").ToList();
            // The template's name is searched too, so a search for a template finds its designs.
            return new DesignFilterEntry(design.Name, categories, template?.ComponentType ?? "", $"{template?.Name ?? design.TemplateName} {template?.Description}") { IsObsolete = design.IsObsolete };
        }

        /// <summary>
        /// The lower panel: every saved design of this kind (Ship Kit, Facilities, or all of them in the standalone window).
        /// A click loads it on the sliders, as a click in the old list of designs of the picked template did.
        /// </summary>
        void DisplayDesignList(Draft draft, bool facility, bool standalone, IReadOnlyList<ComponentDesignSummary> ofKind)
        {
            bool tab = !standalone;
            string title = !tab ? "All Component Designs" : facility ? "All Facilities" : "All Ship Parts";
            if (draft.Lists.NarrowedTo is { } only)
            {
                if (designs?.Templates.FirstOrDefault(t => t.Id == only) is { } narrowed)
                    title = narrowed.Name;
                else if (designs != null)
                    draft.Lists.ShowAll();
            }
            DisplayHelpers.Header(title,
                                  "Click a design to put it on the sliders, to look at it or to make another from it.\n" +
                                  "Designs of your own are green; designs that came with the game data are white.\n" +
                                  "Right-click a design to mark it obsolete or current.\n" +
                                  "An obsolete design is not offered for new production; parts already built keep working.");

            if (designs != null)
            {
                draft.Lists.DrawNarrowing(draft.Template?.Id, draft.Template?.Name);
                var filtered = draft.Lists.Designs(ofKind, DescribeDesign, d => d.TemplateId);
                if (filtered.Count == 0)
                    ImGui.TextDisabled(draft.Lists.NarrowedTo != null ? "No designs of this template." : "No designs match.");

                // Prototypes are read from the local design data; the summary snapshot does not carry it.
                FactionInfoDB? designInfo = null;
                if (_uiState.Lifecycle is IDesignDataProvider provider && provider.TryGetDesignData(out var found, out _))
                    designInfo = found;

                string? loaded = draft.Display.EditedDesignId ?? draft.Loaded;
                foreach (var design in filtered
                             .OrderByDescending(d => DesignerSidebar.IsCustomDesign(d.Id))
                             .ThenBy(d => TemplateOf(d)?.ComponentType ?? "", StringComparer.CurrentCulture)
                             .ThenBy(d => d.Name, StringComparer.CurrentCulture))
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

                    bool custom = DesignerSidebar.IsCustomDesign(design.Id);
                    bool tint = prototype || design.IsObsolete || custom;
                    if (tint)
                        ImGui.PushStyleColor(ImGuiCol.Text, prototype ? PrototypeDesignUi.Colour : design.IsObsolete ? Styles.DescriptiveColor : Styles.GoodColor);
                    string label = ObsoleteDesignUi.Label(PrototypeDesignUi.Label(design.Name, prototype), design.IsObsolete);
                    if (ImGui.Selectable(label + "###design-" + design.Id, design.Id == loaded))
                    {
                        if (TemplateOf(design) is { } template)
                            draft.Template = template;
                        draft.Loaded = design.Id;
                        draft.New = false;
                        draft.Display.SetFromComponent(design, _uiState);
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

            if (standalone)
            {
                ImGui.BeginDisabled();
                ImGui.Button("Create Template", new Vector2(204f, 0f));
                ImGui.EndDisabled();
            }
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

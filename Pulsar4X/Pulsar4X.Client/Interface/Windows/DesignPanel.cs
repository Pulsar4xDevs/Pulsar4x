using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Design function: every ship, component and missile design of the faction in one table, grouped by kind
    /// (components by type). A row opens its designer on that design, to the right of the list in this window, and the
    /// panel goes wide; New buttons open a designer on a fresh one.
    /// </summary>
    public class DesignPanel : UniquePulsarGuiWindow<DesignPanel>
    {
        internal const string Title = "Design";

        string _filter = "";
        bool _hideObsolete;
        string? _confirmDelete;
        // The dev tool key of the designer shown beside the list, or null for the list alone.
        string? _designerKey;

        private DesignPanel() { }

        internal static DesignPanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<DesignPanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new DesignPanel());
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            using (var w = Window.Scope(Title, ref IsActive))
            {
                if (!w.Visible) return;

                var designs = galaxy.ComponentDesigns;
                if (designs == null)
                {
                    ImGui.TextDisabled("No designs yet (start or load a game).");
                    return;
                }

                if (ImGui.Button("New ship"))
                    OpenDesigner("ship-design", null);
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("design-new:ship-design");
                ImGui.SameLine();
                if (ImGui.Button("New component"))
                    OpenDesigner("component-design", null);
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("design-new:component-design");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Pick a template in the component designer.");
                ImGui.SameLine();
                if (ImGui.Button("New missile"))
                    OpenDesigner("missile-design", null);

                var designer = _designerKey == null ? null : _uiState.DevTools.FirstOrDefault(t => t.Key == _designerKey && t.DrawDesigner != null);
                if (designer == null)
                {
                    _designerKey = null;
                    DisplayList(galaxy, designs);
                    return;
                }

                ImGui.SameLine();
                if (ImGui.Button("Close designer"))
                    _designerKey = null;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Back to the list alone. Unsaved changes stay in the designer until you open another design.");

                var avail = ImGui.GetContentRegionAvail();
                float listWidth = Math.Clamp(avail.X * 0.22f, 280f, 460f);
                if (ImGui.BeginChild("##design-list", new Vector2(listWidth, avail.Y)))
                    DisplayList(galaxy, designs);
                ImGui.EndChild();
                ImGui.SameLine();
                if (ImGui.BeginChild("##designer", new Vector2(0, avail.Y)))
                    designer.DrawDesigner!();
                ImGui.EndChild();
            }
        }

        private void DisplayList(IClientGalaxy galaxy, ComponentDesignsSnapshot designs)
        {
            ImGui.SetNextItemWidth(Math.Min(240f, ImGui.GetContentRegionAvail().X * 0.5f));
            ImGui.InputTextWithHint("##design-filter", "Filter by name or type", ref _filter, 64);
            ImGui.SameLine();
            ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##design-hide-obsolete", ref _hideObsolete);
            DisplayTable(galaxy, designs);
        }

        private void DisplayTable(IClientGalaxy galaxy, ComponentDesignsSnapshot designs)
        {
            var inService = InService(galaxy);
            bool wide = ImGui.GetContentRegionAvail().X >= 700f;

            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable("##designs", wide ? 5 : 3, flags))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.42f);
            ImGui.TableSetupColumn("Version", ImGuiTableColumnFlags.None, 0.12f);
            ImGui.TableSetupColumn("In service", ImGuiTableColumnFlags.None, 0.14f);
            if (wide)
            {
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.None, 0.18f);
            }
            ImGui.TableHeadersRow();

            var ships = designs.ShipDesigns.Where(d => Shown(d.Name, "ship", d.IsObsolete)).ToList();
            if (Group($"Ships ({ships.Count})", "ships"))
            {
                foreach (var ship in ships)
                {
                    int count = inService.TryGetValue(ship.Id, out int n) ? n : 0;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.Indent();
                    Name(ship.Name, ship.Id, ship.IsObsolete, ship.IsValid ? null : "Cannot fly as drawn: open it to see why.");
                    if (ImGui.IsItemClicked())
                        OpenDesigner("ship-design", ship.Id);
                    if (ImGui.IsItemHovered() && ship.IsValid)
                        ImGui.SetTooltip($"{ship.ComponentCount} components, crew {ship.CrewRequired}, {ship.IndustryPoints:N0} industry points.\nClick to open it in the ship designer.");
                    ImGui.Unindent();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(ship.Version > 0 ? ship.Version.ToString() : "P");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(ship.Version > 0 ? "Design version" : "Prototype: never built");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(count.ToString("N0"));
                    if (!wide) continue;
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(Stringify.Mass(ship.MassPerUnit));
                    ImGui.TableNextColumn();
                    ShipActions(ship, count);
                }
            }

            var components = designs.Designs
                .Where(d => Shown(d.Name, TypeOf(designs, d), d.IsObsolete))
                .GroupBy(d => TypeOf(designs, d))
                .OrderBy(g => g.Key, StringComparer.CurrentCulture)
                .ToList();
            if (Group($"Components ({components.Sum(g => g.Count())})", "components"))
            {
                ImGui.Indent();
                foreach (var type in components)
                {
                    if (!Group($"{type.Key} ({type.Count()})", "type-" + type.Key, defaultOpen: false))
                        continue;
                    foreach (var part in type.OrderBy(d => d.Name, StringComparer.CurrentCulture))
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.Indent();
                        Name(part.Name, part.Id, part.IsObsolete, null);
                        if (ImGui.IsItemClicked())
                            OpenDesigner("component-design", part.Id);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"{part.TemplateName}\nClick to open it in the component designer.");
                        ImGui.Unindent();
                        ImGui.TableNextColumn();
                        ImGui.TableNextColumn();
                        if (!wide) continue;
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(Stringify.Mass(part.MassPerUnit));
                        ImGui.TableNextColumn();
                        if (ImGui.SmallButton(ObsoleteDesignUi.ToggleLabel(part.IsObsolete) + "##component-obsolete-" + part.Id)
                            && _uiState.GameClient is { } client)
                            client.SubmitCommandAsync(ObsoleteDesignUi.ToggleComponent(client.Session.FactionId, part.Id, part.IsObsolete));
                    }
                }
                ImGui.Unindent();
            }

            var missiles = designs.MissileDesigns.Where(d => Shown(d.Name, "missile", d.IsObsolete)).ToList();
            if (Group($"Missiles ({missiles.Count})", "missiles"))
            {
                foreach (var missile in missiles)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.Indent();
                    Name(missile.Name, missile.Id, missile.IsObsolete, null);
                    if (ImGui.IsItemClicked())
                        OpenDesigner("missile-design", missile.Id);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Click to open it in the missile designer.");
                    ImGui.Unindent();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(missile.Version > 0 ? missile.Version.ToString() : "P");
                    ImGui.TableNextColumn();
                    if (!wide) continue;
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(Stringify.Mass(missile.MassPerUnit));
                    ImGui.TableNextColumn();
                }
            }

            ImGui.EndTable();
        }

        /// <summary>A group row spanning the table; true while it is open.</summary>
        private static bool Group(string label, string id, bool defaultOpen = true)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var flags = ImGuiTreeNodeFlags.SpanAllColumns | ImGuiTreeNodeFlags.NoTreePushOnOpen;
            if (defaultOpen)
                flags |= ImGuiTreeNodeFlags.DefaultOpen;
            return ImGui.TreeNodeEx(label + "###design-group-" + id, flags);
        }

        private static void Name(string name, string id, bool obsolete, string? problem)
        {
            string label = ObsoleteDesignUi.Label(name, obsolete);
            if (problem != null)
                label += " (invalid)";
            if (obsolete || problem != null)
                ImGui.PushStyleColor(ImGuiCol.Text, problem != null ? Styles.BadColor : Styles.DescriptiveColor);
            ImGui.Selectable(label + "###design-" + id);
            if (obsolete || problem != null)
                ImGui.PopStyleColor();
            if (problem != null && ImGui.IsItemHovered())
                ImGui.SetTooltip(problem);
        }

        private void ShipActions(ShipDesignSummary ship, int inService)
        {
            if (_uiState.GameClient is not { } client)
                return;
            if (ImGui.SmallButton(ObsoleteDesignUi.ToggleLabel(ship.IsObsolete) + "##ship-obsolete-" + ship.Id))
                client.SubmitCommandAsync(ObsoleteDesignUi.ToggleShip(client.Session.FactionId, ship.Id, ship.IsObsolete));
            ImGui.SameLine();
            if (_confirmDelete != ship.Id)
            {
                if (ImGui.SmallButton("Delete##ship-delete-" + ship.Id))
                    _confirmDelete = ship.Id;
                return;
            }
            ImGui.PushStyleColor(ImGuiCol.Button, Styles.BadColor);
            if (ImGui.SmallButton("Yes, delete##ship-delete-yes-" + ship.Id))
            {
                client.SubmitCommandAsync(new DeleteShipDesignCommand(client.Session.FactionId, ship.Id));
                _confirmDelete = null;
            }
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(inService > 0
                    ? $"Delete {ship.Name}? The {inService:N0} ships built from it keep flying."
                    : $"Delete {ship.Name}?");
            ImGui.SameLine();
            if (ImGui.SmallButton("No##ship-delete-no-" + ship.Id))
                _confirmDelete = null;
        }

        private bool Shown(string name, string type, bool obsolete)
        {
            if (_hideObsolete && obsolete)
                return false;
            if (_filter.Length == 0)
                return true;
            return name.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)
                || type.Contains(_filter, StringComparison.CurrentCultureIgnoreCase);
        }

        private static string TypeOf(ComponentDesignsSnapshot designs, ComponentDesignSummary design)
        {
            var template = designs.Templates.FirstOrDefault(t => t.Id == design.TemplateId);
            return string.IsNullOrEmpty(template?.ComponentType) ? "Other" : template.ComponentType;
        }

        /// <summary>Ships of the faction, by design id, across every known system.</summary>
        private static Dictionary<string, int> InService(IClientGalaxy galaxy)
        {
            var counts = new Dictionary<string, int>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned || e.GetView<ShipView>() is not { DesignId.Length: > 0 } ship)
                        continue;
                    counts[ship.DesignId] = counts.TryGetValue(ship.DesignId, out int n) ? n + 1 : 1;
                }
            }
            return counts;
        }

        /// <summary>Opens this panel with a designer to the right of the list, on a design or on a new one when the id is null.</summary>
        internal void OpenDesigner(string key, string? designId)
        {
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Key == key && tool.OpenDesign != null)
                {
                    tool.OpenDesign(designId);
                    _designerKey = key;
                }
            }
            SetActive(true);
        }

        internal void CloseDesigner() => _designerKey = null;

        /// <summary>A designer is showing beside the list: the panel opens wide, over the map.</summary>
        internal bool DesignerShown => IsActive && _designerKey != null;
    }
}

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
    /// The Defence function: every armed colony and ship of the faction, each fire control's target and whether it is firing,
    /// in one table, with the selected one's fire control (targets, weapons, point defence) beside it.
    /// </summary>
    public class DefencePanel : UniquePulsarGuiWindow<DefencePanel>
    {
        internal const string Title = "Defence";

        sealed record Armed(string SystemId, EntitySnapshot Entity, FireControlView View)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
        }

        int? _entityId;
        readonly Dictionary<int, ShipFireControlDisplay> _displays = new();

        private DefencePanel() { }

        internal static DefencePanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<DefencePanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new DefencePanel());
        }

        internal void Open(int? entityId)
        {
            if (entityId is { } id)
                _entityId = id;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            using (var w = Window.Scope(Title, ref IsActive))
            {
                if (!w.Visible) return;

                var armed = ArmedList(galaxy);
                if (armed.Count == 0)
                {
                    ImGui.TextDisabled("Nothing of yours has a fire control yet.");
                    return;
                }
                var selected = armed.FirstOrDefault(a => a.Entity.Id == _entityId) ?? armed[0];
                _entityId = selected.Entity.Id;

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 1100f;
                int rows = armed.Sum(a => 1 + a.View.FireControls.Count);
                float rowsHeight = (rows + 2) * ImGui.GetFrameHeightWithSpacing();
                var tableSize = sideBySide
                    ? new Vector2(avail.X * 0.4f, avail.Y)
                    : new Vector2(avail.X, Math.Clamp(rowsHeight, avail.Y * 0.15f, avail.Y * 0.4f));
                if (ImGui.BeginChild("##defence-table", tableSize))
                    DisplayTable(armed);
                ImGui.EndChild();
                if (sideBySide)
                    ImGui.SameLine();
                if (ImGui.BeginChild("##defence-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                {
                    DisplayHelpers.Header(selected.Name);
                    if (selected.Entity.Kind == BodyKind.Colony)
                        ImGui.TextColored(Styles.DescriptiveColor,
                            "The colony's fire controls engage hostile ships in reach on their own; a target set here is kept while it stays in reach.");
                    if (!_displays.TryGetValue(selected.Entity.Id, out var display))
                        _displays[selected.Entity.Id] = display = new ShipFireControlDisplay();
                    display.Display(galaxy.GetSystem(selected.SystemId), selected.Entity, selected.View,
                        command => _uiState.GameClient?.SubmitCommandAsync(command));
                }
                ImGui.EndChild();
            }
        }

        private static List<Armed> ArmedList(IClientGalaxy galaxy)
        {
            var list = new List<Armed>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation == OwnerRelation.Owned && e.GetView<FireControlView>() is { FireControls.Count: > 0 } view)
                        list.Add(new Armed(summary.SystemId, e, view));
                }
            }
            // Engaging first, then the rest by name.
            return list.OrderByDescending(a => a.View.FireControls.Any(f => f.IsEngaging))
                .ThenBy(a => a.Name, StringComparer.CurrentCulture).ToList();
        }

        private void DisplayTable(List<Armed> armed)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable("##defence", 4, flags))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Where / fire control", ImGuiTableColumnFlags.None, 0.36f);
            ImGui.TableSetupColumn("Target", ImGuiTableColumnFlags.None, 0.32f);
            ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.None, 0.16f);
            ImGui.TableSetupColumn("Weapons", ImGuiTableColumnFlags.None, 0.16f);
            ImGui.TableHeadersRow();
            foreach (var a in armed)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var nodeFlags = ImGuiTreeNodeFlags.SpanAllColumns | ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.OpenOnArrow;
                if (a.Entity.Id == _entityId)
                    nodeFlags |= ImGuiTreeNodeFlags.Selected;
                bool open = ImGui.TreeNodeEx($"{a.Name}###def-{a.Entity.Id}", nodeFlags);
                if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                    _entityId = a.Entity.Id;
                if (!open) continue;
                foreach (var fc in a.View.FireControls)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TreeNodeEx($"{fc.Name}###def-{a.Entity.Id}-{fc.Id}",
                        ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth);
                    if (ImGui.IsItemClicked())
                        _entityId = a.Entity.Id;
                    ImGui.TableNextColumn();
                    if (fc.TargetName is { } target)
                        ImGui.TextUnformatted(target);
                    else
                        ImGui.TextDisabled("no target");
                    ImGui.TableNextColumn();
                    if (fc.IsEngaging)
                        Finances.ColouredText(Styles.BadColor, "firing");
                    else
                        ImGui.TextDisabled("holding");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(fc.AssignedWeaponIds.Count.ToString());
                }
                ImGui.TreePop();
            }
            ImGui.EndTable();
        }
    }
}

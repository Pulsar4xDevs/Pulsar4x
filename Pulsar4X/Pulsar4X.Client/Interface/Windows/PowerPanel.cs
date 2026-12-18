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
    /// The Power function: generation against demand for every colony and ship of the faction in one table, worst first,
    /// with the selected one's power display (history, plants, storage, priority order) beside it.
    /// </summary>
    public class PowerPanel : UniquePulsarGuiWindow<PowerPanel>
    {
        internal const string Title = "Power";

        sealed record Grid(string SystemId, EntitySnapshot Entity, double Generation_kW, double Demand_kW, double Stored_kJ, double StoreMax_kJ)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public double Balance_kW => Generation_kW - Demand_kW;
        }

        int? _entityId;

        private PowerPanel() { }

        internal static PowerPanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<PowerPanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new PowerPanel());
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

                var grids = Grids(galaxy);
                if (grids.Count == 0)
                {
                    ImGui.TextDisabled("Nothing of yours draws or makes power yet.");
                    return;
                }
                var selected = grids.FirstOrDefault(g => g.Entity.Id == _entityId) ?? grids[0];
                _entityId = selected.Entity.Id;

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 1000f;
                float rowsHeight = (grids.Count + 2) * ImGui.GetFrameHeightWithSpacing();
                var tableSize = sideBySide
                    ? new Vector2(avail.X * 0.45f, avail.Y)
                    : new Vector2(avail.X, Math.Clamp(rowsHeight, avail.Y * 0.15f, avail.Y * 0.4f));
                if (ImGui.BeginChild("##power-table", tableSize))
                    DisplayTable(grids);
                ImGui.EndChild();
                if (sideBySide)
                    ImGui.SameLine();
                if (ImGui.BeginChild("##power-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                {
                    DisplayHelpers.Header(selected.Name);
                    Action<GameCommand> submit = command => _uiState.GameClient?.SubmitCommandAsync(command);
                    if (selected.Entity.GetView<ColonyPowerView>() is { } colonyPower)
                        ColonyPowerDisplay.Display(colonyPower, selected.Entity.Id, submit);
                    else if (selected.Entity.GetView<ShipPowerView>() is { } shipPower)
                        ShipPowerDisplay.Display(shipPower, selected.Entity.GetView<EnergyView>(), Styles.NeutralColor, selected.Entity.Id, submit);
                }
                ImGui.EndChild();
            }
        }

        private static List<Grid> Grids(IClientGalaxy galaxy)
        {
            var list = new List<Grid>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    if (e.GetView<ColonyPowerView>() is { } colony)
                        list.Add(new Grid(summary.SystemId, e, colony.Generation_kW, colony.Demand_kW, 0, colony.StoreMax_kJ));
                    else if (e.GetView<ShipPowerView>() is { } ship)
                        list.Add(new Grid(summary.SystemId, e, ship.Generation_kW, ship.Demand_kW, ship.Stored_kJ, ship.StoreMax_kJ));
                }
            }
            // Short first: the most negative balance at the top.
            return list.OrderBy(g => g.Balance_kW).ThenBy(g => g.Name, StringComparer.CurrentCulture).ToList();
        }

        private void DisplayTable(List<Grid> grids)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable("##power", 4, flags))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Colony / ship", ImGuiTableColumnFlags.None, 0.34f);
            ImGui.TableSetupColumn("Generation", ImGuiTableColumnFlags.None, 0.22f);
            ImGui.TableSetupColumn("Demand", ImGuiTableColumnFlags.None, 0.22f);
            ImGui.TableSetupColumn("Balance", ImGuiTableColumnFlags.None, 0.22f);
            ImGui.TableHeadersRow();
            foreach (var grid in grids)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                string kind = grid.Entity.Kind == BodyKind.Ship ? "ship" : "colony";
                if (ImGui.Selectable($"{grid.Name}##power-{grid.Entity.Id}", grid.Entity.Id == _entityId, ImGuiSelectableFlags.SpanAllColumns))
                    _entityId = grid.Entity.Id;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{grid.Name} ({kind})");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Stringify.Power(grid.Generation_kW));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Stringify.Power(grid.Demand_kW));
                ImGui.TableNextColumn();
                string balance = (grid.Balance_kW >= 0 ? "+" : "") + Stringify.Power(grid.Balance_kW);
                if (grid.Balance_kW < 0)
                    Finances.ColouredText(Styles.BadColor, balance);
                else
                    ImGui.TextUnformatted(balance);
            }
            ImGui.EndTable();
        }
    }
}

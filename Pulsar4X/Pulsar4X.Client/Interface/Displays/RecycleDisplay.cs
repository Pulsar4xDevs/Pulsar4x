using System;
using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Colony Production right pane in recycle mode, opened by a line's Recycle button: the ships (shipyard) or
/// warehouse items (factory) that line can take apart.
/// </summary>
public static class RecycleDisplay
{
    static readonly Dictionary<string, int> Quantities = new(StringComparer.Ordinal);
    static string? _pendingRefusal;
    static volatile bool _pendingReady;

    public static void TakePendingRefusal(ref string? refusal)
    {
        if (!_pendingReady)
            return;
        refusal = _pendingRefusal;
        _pendingRefusal = null;
        _pendingReady = false;
    }

    public static void Draw(int colonyId, IndustryView industry, ProductionLineView line, GlobalUIState uiState, ref string? refusal)
    {
        TakePendingRefusal(ref refusal);

        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextWrapped("Ships go to a shipyard, warehouse items to a factory. Returns are "
            + RecycleUi.ReturnFractionText() + " of the build resources.");
        ImGui.PopStyleColor();

        var ships = RecycleUi.ShipsFor(industry, line);
        var items = RecycleUi.ItemsFor(industry, line);
        if (ships.Count == 0 && items.Count == 0)
            ImGui.TextDisabled("Nothing here for this line to recycle.");

        if (ships.Count > 0)
        {
            ImGui.TextUnformatted("Ships");
            foreach (var ship in ships)
                DrawShipRow(colonyId, ship, uiState, ref refusal);
        }

        if (items.Count > 0)
        {
            ImGui.TextUnformatted("Warehouse items");
            foreach (var item in items)
                DrawItemRow(colonyId, item, uiState, ref refusal);
        }

        DrawRefusal(refusal);
    }

    static void DrawShipRow(int colonyId, RecycleCandidateView ship, GlobalUIState uiState, ref string? refusal)
    {
        ImGui.PushID("recycle-ship-" + ship.ShipEntityId);
        ImGui.TextUnformatted(ship.Name);
        ImGui.SameLine();
        ImGui.TextUnformatted(RecycleUi.ReturnsText(ship.Returns));
        ImGui.SameLine();
        ImGui.TextUnformatted(RecycleUi.PointCostText(ship.PointCost));
        ImGui.SameLine();
        RecycleButton(colonyId, ship, 1, uiState, ref refusal);
        ImGui.PopID();
    }

    static void DrawItemRow(int colonyId, RecycleCandidateView item, GlobalUIState uiState, ref string? refusal)
    {
        ImGui.PushID("recycle-item-" + item.DesignId);
        if (!Quantities.TryGetValue(item.DesignId, out int quantity))
            quantity = 1;
        quantity = RecycleUi.ClampQuantity(quantity, item.Available);

        ImGui.TextUnformatted(item.Name);
        ImGui.SameLine();
        ImGui.TextUnformatted(item.Available.ToString("N0") + " available");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80f);
        if (ImGui.InputInt("##qty", ref quantity))
            quantity = RecycleUi.ClampQuantity(quantity, item.Available);
        Quantities[item.DesignId] = quantity;
        ImGui.SameLine();
        ImGui.TextUnformatted(RecycleUi.ReturnsText(RecycleUi.ReturnsForQuantity(item.Returns, quantity)));
        ImGui.SameLine();
        ImGui.TextUnformatted(RecycleUi.PointCostText(item.PointCost, quantity));
        ImGui.SameLine();
        RecycleButton(colonyId, item, quantity, uiState, ref refusal);
        ImGui.PopID();
    }

    static void RecycleButton(
        int colonyId,
        RecycleCandidateView candidate,
        int quantity,
        GlobalUIState uiState,
        ref string? refusal)
    {
        bool can = RecycleUi.CanQueue(candidate);
        if (!can)
            ImGui.BeginDisabled();
        if (ImGui.Button("Recycle") && can)
        {
            var command = RecycleUi.Command(colonyId, candidate, quantity);
            if (command != null)
            {
                Submit(uiState, command);
                TakePendingRefusal(ref refusal);
            }
        }
        if (!can)
            ImGui.EndDisabled();
        if (!can && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(candidate.Refusal);
    }

    static void DrawRefusal(string? refusal)
    {
        if (string.IsNullOrEmpty(refusal))
            return;
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
        ImGui.TextUnformatted(refusal);
        ImGui.PopStyleColor();
    }

    static void Submit(GlobalUIState uiState, GameCommand command)
    {
        var task = uiState.GameClient?.SubmitCommandAsync(command);
        if (task == null)
            return;
        if (task.IsCompleted)
        {
            _pendingRefusal = RecycleUi.RefusalMessage(task.Result);
            _pendingReady = true;
            return;
        }
        task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
                return;
            _pendingRefusal = RecycleUi.RefusalMessage(t.Result);
            _pendingReady = true;
        });
    }
}

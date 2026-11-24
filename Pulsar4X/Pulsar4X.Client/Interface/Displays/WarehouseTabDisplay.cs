using System;
using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// Warehouse tab: per-item four-handle range slider (industry min / market max bound today).
/// </summary>
public static class WarehouseTabDisplay
{
    static string? _pendingRefusal;
    static volatile bool _pendingReady;
    static readonly Dictionary<string, WarehouseRangeState> _edits = new();

    public static void TakePendingRefusal(ref string? refusal)
    {
        if (!_pendingReady)
            return;
        refusal = _pendingRefusal;
        _pendingRefusal = null;
        _pendingReady = false;
    }

    public static void Display(
        int colonyId,
        CargoStorageView? storage,
        IReadOnlyList<MarketGoodChoice>? addable,
        GlobalUIState uiState,
        ref string? refusal)
    {
        TakePendingRefusal(ref refusal);

        if (storage == null)
        {
            ImGui.TextUnformatted("This colony has no warehouse.");
            DrawRefusal(refusal);
            return;
        }

        bool showMin = WarehouseStockUi.ShowMin(storage.IndustrySeatFilled);
        bool showMax = WarehouseStockUi.ShowMax(storage.MarketSeatFilled);
        if (WarehouseStockUi.MinHint(storage.IndustrySeatFilled) is { } minHint)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(minHint);
            ImGui.PopStyleColor();
        }
        if (WarehouseStockUi.MaxHint(storage.MarketSeatFilled) is { } maxHint)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(maxHint);
            ImGui.PopStyleColor();
        }

        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextUnformatted("One slider per item: buy and recycle handles need engine support. Make and sell follow the industry and market seats. The yellow mark is current stock.");
        ImGui.PopStyleColor();

        var rows = WarehouseStockUi.Rows(storage, addable);
        if (rows.Count == 0)
        {
            ImGui.TextUnformatted("No warehouse items yet. Cargo and stock rules will appear here.");
            DrawRefusal(refusal);
            return;
        }

        if (ImGui.BeginChild("##warehouse-stock-rows"))
        {
            foreach (var row in rows)
                DrawRow(colonyId, row, showMin, showMax, uiState, ref refusal);
        }
        ImGui.EndChild();
        DrawRefusal(refusal);
    }

    static void DrawRow(
        int colonyId,
        WarehouseStockRow row,
        bool showMin,
        bool showMax,
        GlobalUIState uiState,
        ref string? refusal)
    {
        ImGui.PushID(row.CargoId);
        ImGui.TextUnformatted(row.Name);
        ImGui.SameLine();
        ImGui.TextUnformatted(WarehouseStockUi.StockQueuedText(row.Stock, row.Queued));

        var state = WarehouseRangeUi.Layout(
            row.Min, row.Max, row.Stock, row.Queued, showMin, showMax);
        if (_edits.TryGetValue(row.CargoId, out var edit))
            state = edit;

        bool moved = WarehouseRangeSlider.Draw("range", ref state);
        if (moved)
            _edits[row.CargoId] = state;

        long? min = row.Min;
        long? max = row.Max;
        bool changed = false;
        if (ImGui.IsItemDeactivated() && _edits.Remove(row.CargoId, out var finished))
        {
            (min, max) = WarehouseRangeUi.BoundValues(finished);
            changed = min != row.Min || max != row.Max;
        }

        if (showMin && min != null && ClearButton("Clear Min###clear-min"))
        {
            (min, max) = WarehouseRangeUi.ClearIndustryMin(state);
            _edits.Remove(row.CargoId);
            changed = true;
        }
        if (showMax && max != null && ClearButton("Clear Max###clear-max"))
        {
            (min, max) = WarehouseRangeUi.ClearMarketMax(state);
            _edits.Remove(row.CargoId);
            changed = true;
        }
        if (row.HasRule && ClearButton("Clear rule###clear-rule"))
        {
            min = null;
            max = null;
            _edits.Remove(row.CargoId);
            changed = true;
        }

        if (changed)
        {
            Submit(uiState, WarehouseStockUi.Command(colonyId, row.CargoId, min, max));
            TakePendingRefusal(ref refusal);
        }

        ImGui.PopID();
        ImGui.Separator();
    }

    static bool ClearButton(string label)
    {
        ImGui.SameLine();
        return ImGui.SmallButton(label);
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
            _pendingRefusal = WarehouseStockUi.RefusalMessage(task.Result);
            _pendingReady = true;
            return;
        }
        task.ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
                return;
            _pendingRefusal = WarehouseStockUi.RefusalMessage(t.Result);
            _pendingReady = true;
        });
    }
}

using System;
using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// Warehouse tab: per-item four-handle range slider bound to SetStockRangeCommand.
/// </summary>
public static class WarehouseTabDisplay
{
    static string? _pendingRefusal;
    static volatile bool _pendingReady;
    static readonly Dictionary<string, WarehouseRangeState> _edits = new();
    static readonly HashSet<string> _playerEdited = new();
    static int _badgeColonyId;
    static string _search = "";
    static string _category = "";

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
        ImGui.TextUnformatted("One slider per item: buy and sell follow the market seat, make and recycle follow the industry seat. Recycle is only for components and installations. The yellow mark is current stock.");
        ImGui.PopStyleColor();

        if (_badgeColonyId != colonyId)
        {
            _playerEdited.Clear();
            _badgeColonyId = colonyId;
        }

        ImGui.TextUnformatted(WarehouseStockUi.MarketSlotsText(storage.MarketSlotsUsed, storage.MarketSlotsMax));
        bool adminManages = WarehousePhase2.ReadAdminManagesWarehouse(storage);
        if (ImGui.Checkbox("Administrator manages warehouse", ref adminManages))
        {
            if (WarehousePhase2.CreateSetAdminManagesWarehouse(colonyId, adminManages) is { } adminCmd)
                Submit(uiState, adminCmd);
        }

        var rows = WarehouseStockUi.Rows(storage, addable);
        DrawFill(storage, rows);
        if (rows.Count == 0)
        {
            ImGui.TextUnformatted("No warehouse items yet. Cargo and stock rules will appear here.");
            DrawRefusal(refusal);
            return;
        }

        ImGui.SetNextItemWidth(220f);
        ImGui.InputTextWithHint("##warehouse-search", "Search items...", ref _search, 64);
        ImGui.SameLine();
        var categories = WarehouseStockFilter.Categories(rows);
        string preview = string.IsNullOrEmpty(_category) ? "All categories" : _category;
        ImGui.SetNextItemWidth(200f);
        if (ImGui.BeginCombo("##warehouse-category", preview))
        {
            if (ImGui.Selectable("All categories", string.IsNullOrEmpty(_category)))
                _category = "";
            foreach (var category in categories)
            {
                if (ImGui.Selectable(category, string.Equals(_category, category, StringComparison.OrdinalIgnoreCase)))
                    _category = category;
            }
            ImGui.EndCombo();
        }

        var visible = WarehouseStockFilter.Apply(rows, _search, _category);
        if (visible.Count == 0)
        {
            ImGui.TextUnformatted("No items match the search or category.");
            DrawRefusal(refusal);
            return;
        }

        if (ImGui.BeginChild("##warehouse-stock-rows"))
        {
            foreach (var row in visible)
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
        ImGui.SameLine();
        DrawListingMarker(row.ListingState);
        if (!row.AdminSet)
            _playerEdited.Remove(row.CargoId);
        if (WarehouseStockUi.ShowAdminBadge(row.AdminSet, _playerEdited.Contains(row.CargoId)))
        {
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
            ImGui.TextUnformatted("admin");
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("This stock rule was set by the administrator. Editing it makes it a player rule.");
        }

        var state = WarehouseRangeUi.Layout(
            row.MarketMin, row.Min, row.IndustryMax, row.Max,
            row.Stock, row.Queued, showMin, showMax,
            row.IsRecyclable, row.MaxAllowedMin);
        if (_edits.TryGetValue(row.CargoId, out var edit))
            state = edit with { MaxAllowedMin = row.MaxAllowedMin, CanRecycle = row.IsRecyclable };

        bool moved = WarehouseRangeSlider.Draw(row.CargoId, ref state);
        if (moved)
            _edits[row.CargoId] = state;

        var bounds = new WarehouseBounds(row.MarketMin, row.Min, row.IndustryMax, row.Max);
        bool changed = false;
        WarehouseRangeState? pending = _edits.TryGetValue(row.CargoId, out var held) ? held : null;
        var release = WarehouseRangeUi.ReleaseCommand(
            WarehouseRangeSlider.FinishedId, colonyId, row.CargoId, bounds, pending);
        if (release != null)
        {
            _edits.Remove(row.CargoId);
            bounds = WarehouseRangeUi.BoundValues(pending!.Value);
            changed = true;
        }

        if (showMax && bounds.MarketMin != null && ClearButton("Clear Buy###clear-buy"))
        {
            bounds = WarehouseRangeUi.ClearMarketMin(state);
            _edits.Remove(row.CargoId);
            changed = true;
        }
        if (showMin && bounds.IndustryMin != null && ClearButton("Clear Min###clear-min"))
        {
            bounds = WarehouseRangeUi.ClearIndustryMin(state);
            _edits.Remove(row.CargoId);
            changed = true;
        }
        if (row.IsRecyclable && bounds.IndustryMax != null && ClearButton("Clear Recycle###clear-recycle"))
        {
            bounds = WarehouseRangeUi.ClearIndustryMax(state);
            _edits.Remove(row.CargoId);
            changed = true;
        }
        if (showMax && bounds.MarketMax != null && ClearButton("Clear Max###clear-max"))
        {
            bounds = WarehouseRangeUi.ClearMarketMax(state);
            _edits.Remove(row.CargoId);
            changed = true;
        }
        if (row.HasRule && ClearButton("Clear rule###clear-rule"))
        {
            bounds = default;
            _edits.Remove(row.CargoId);
            changed = true;
        }

        if (changed)
        {
            _playerEdited.Add(row.CargoId);
            Submit(uiState, WarehouseRangeUi.Command(colonyId, row.CargoId, bounds));
            TakePendingRefusal(ref refusal);
        }

        ImGui.PopID();
        ImGui.Separator();
    }

    static void DrawFill(CargoStorageView storage, IReadOnlyList<WarehouseStockRow> rows)
    {
        Dictionary<string, WarehouseBounds>? edits = null;
        if (_edits.Count > 0)
        {
            edits = new Dictionary<string, WarehouseBounds>(_edits.Count);
            foreach (var pair in _edits)
                edits[pair.Key] = WarehouseRangeUi.BoundValues(pair.Value);
        }
        var report = WarehouseFillUi.Project(storage, rows, edits);
        foreach (var store in report.Stores)
        {
            ImGui.TextUnformatted(store.TypeName + "  cap " + Stringify.VolumeLtr(store.MaxVolume));
            ImGui.SameLine(0, 16f);
            FillNumber("now", store.StoredNow, store.StoredNowOver);
            ImGui.SameLine(0, 12f);
            FillNumber("after buy/make", store.AfterBuyMake, store.AfterBuyMakeOver);
            ImGui.SameLine(0, 12f);
            FillNumber("after sell/recycle", store.AfterSellRecycle, store.AfterSellRecycleOver);
        }
        if (report.Partial)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(
                "Buy/make and sell/recycle figures skip items with no stock (volume for those rules is not available yet).");
            ImGui.PopStyleColor();
        }
    }

    static void FillNumber(string label, double volume, bool over)
    {
        if (over)
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
        ImGui.TextUnformatted(label + " " + Stringify.VolumeLtr(volume));
        if (over)
            ImGui.PopStyleColor();
    }

    static bool ClearButton(string label)
    {
        ImGui.SameLine();
        return ImGui.SmallButton(label);
    }

    static void DrawListingMarker(StockListingState state)
    {
        var color = state switch
        {
            StockListingState.Listed => Styles.GoodColor,
            StockListingState.NoSlot => Styles.MediocreColor,
            StockListingState.NoHead => Styles.OkColor,
            _ => Styles.DescriptiveColor,
        };
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(WarehouseStockUi.ListingMarker(state));
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(WarehouseStockUi.ListingTooltip(state));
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

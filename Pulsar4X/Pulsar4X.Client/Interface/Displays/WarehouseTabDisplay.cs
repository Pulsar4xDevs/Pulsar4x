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
    /// <summary>
    /// Scales a gesture extended on release or by a typed figure, per row (cleared when the
    /// colony changes). Layout takes the wider of this and its own axis, so the extension
    /// survives until the next gesture refits the row.
    /// </summary>
    static readonly Dictionary<string, int> _axes = new();
    static int _badgeColonyId;
    static string _search = "";

    /// <summary>Set the item search, so the tab opens on one good.</summary>
    internal static void Search(string text) => _search = text;
    static string _category = "";
    static bool _onlyInStock;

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
        IEnumerable<IndustryView?> industries,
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
        if (WarehouseStockUi.ProducedHint(storage.IndustrySeatFilled) is { } producedHint)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(producedHint);
            ImGui.PopStyleColor();
        }
        if (WarehouseStockUi.MaxHint(storage.MarketSeatFilled) is { } maxHint)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(maxHint);
            ImGui.PopStyleColor();
        }

        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextUnformatted("One slider per item: Buy and Sell follow the market seat, Make and Recycle follow the industry seat. Make is a production target, not a purchase: use Buy to buy goods you cannot produce. Sell is a sell-above threshold, not a cap on stock. Recycle is only for components and installations. The yellow mark is current stock.");
        ImGui.PopStyleColor();

        if (_badgeColonyId != colonyId)
        {
            _playerEdited.Clear();
            _axes.Clear();
            _edits.Clear();
            _badgeColonyId = colonyId;
        }

        ImGui.TextUnformatted(WarehouseStockUi.MarketSlotsText(storage.MarketSlotsUsed, storage.MarketSlotsMax));
        bool adminManages = storage.AdminManagesWarehouse;
        if (ImGui.Checkbox("Administrator manages warehouse", ref adminManages))
            Submit(uiState, new SetAdminManagesWarehouse(colonyId, adminManages));

        var rows = WarehouseStockUi.Rows(storage, addable);
        DrawFill(storage, rows);
        foreach (var store in storage.Stores)
            FluidTankSelectorUi.Draw(store, colonyId, uiState, readOnly: false);
        if (rows.Count == 0)
        {
            ImGui.TextUnformatted("No warehouse items yet. Cargo and stock rules will appear here.");
            DrawRefusal(refusal);
            return;
        }

        ImGui.SetNextItemWidth(220f);
        ImGui.InputTextWithHint("##warehouse-search", "Search items...", ref _search, 64);
        ImGui.SameLine();
        var producers = WarehouseSectors.Producers(industries);
        var categories = WarehouseStockFilter.Sectors(rows, producers);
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
        ImGui.SameLine();
        ImGui.Checkbox("Only show in stock", ref _onlyInStock);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide items with zero stock");

        var visible = WarehouseStockFilter.ApplySector(rows, _search, _category, producers, _onlyInStock);
        if (visible.Count == 0)
        {
            if (_onlyInStock && WarehouseStockFilter.ApplySector(rows, _search, _category, producers).Count > 0)
                ImGui.TextUnformatted("Nothing matching is in stock. Untick \"Only show in stock\" to see the rest.");
            else
                ImGui.TextUnformatted("No items match the search or category.");
            DrawRefusal(refusal);
            return;
        }

        if (ImGui.BeginChild("##warehouse-stock-rows"))
        {
            foreach (var row in visible)
                DrawRow(colonyId, row, showMin, showMax, storage.IndustrySeatFilled, uiState, ref refusal);
        }
        ImGui.EndChild();
        DrawRefusal(refusal);
    }

    /// <summary>
    /// One good's slider and its Clear buttons, without the name line: for the Stock panel's page on one good, which says
    /// the name, stock and listing itself. All four handles are live whether or not their heads are seated.
    /// </summary>
    internal static void DrawOne(int colonyId, CargoStorageView storage, WarehouseStockRow row, GlobalUIState uiState, ref string? refusal)
    {
        TakePendingRefusal(ref refusal);
        if (_badgeColonyId != colonyId)
        {
            _playerEdited.Clear();
            _axes.Clear();
            _edits.Clear();
            _badgeColonyId = colonyId;
        }
        // Every handle drags here, seated head or not: the engine keeps a bound without its head, and the page says in
        // words which bounds sit idle until one is seated. (The old tab hid them, which read as a slider that did nothing.)
        DrawRow(colonyId, row, showMin: true, showMax: true, storage.IndustrySeatFilled, uiState, ref refusal, header: false);
        DrawRefusal(refusal);
    }

    /// <summary>The rule was handed back to the administrator: drop the optimistic player edit and any held slider state.</summary>
    internal static void HandedBack(string cargoId)
    {
        _playerEdited.Remove(cargoId);
        _edits.Remove(cargoId);
        _axes.Remove(cargoId);
    }

    /// <summary>The rule was set by the administrator and the player has not edited it this session.</summary>
    internal static bool AdminBadge(WarehouseStockRow row) => WarehouseStockUi.ShowAdminBadge(row.AdminSet, _playerEdited.Contains(row.CargoId));

    static void DrawRow(
        int colonyId,
        WarehouseStockRow row,
        bool showMin,
        bool showMax,
        bool industrySeatFilled,
        GlobalUIState uiState,
        ref string? refusal,
        bool header = true)
    {
        ImGui.PushID(row.CargoId);
        if (header)
            DrawRowHeader(row, industrySeatFilled);
        else if (!row.AdminSet)
            _playerEdited.Remove(row.CargoId);
        DrawRowSlider(colonyId, row, showMin, showMax, uiState, ref refusal, ghosts: !header && row.CanResetToAdmin ? row.Recommended : null);
        ImGui.PopID();
        if (header)
            ImGui.Separator();
    }

    static void DrawRowHeader(WarehouseStockRow row, bool industrySeatFilled)
    {
        ImGui.TextUnformatted(row.Name);
        ImGui.SameLine();
        ImGui.TextUnformatted(WarehouseStockUi.StockQueuedText(row.Stock, row.Queued));
        if (WarehouseStockUi.ProducedLastMonthText(industrySeatFilled, row.ProducedLastMonth) is { } produced)
        {
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(produced);
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(WarehouseStockUi.ProducedTooltip);
        }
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
    }

    static void DrawRowSlider(int colonyId, WarehouseStockRow row, bool showMin, bool showMax, GlobalUIState uiState, ref string? refusal,
        StockRecommendationView? ghosts = null)
    {
        int? floor = _axes.TryGetValue(row.CargoId, out int axisFloor) ? axisFloor : null;
        if (StockRuleOwnerUi.GhostAxis(ghosts) is int ghostFloor && ghostFloor > (floor ?? 0))
            floor = ghostFloor;
        var state = WarehouseRangeUi.Layout(
            row.MarketMin, row.Min, row.IndustryMax, row.Max,
            row.Stock, row.Queued, showMin, showMax,
            row.IsRecyclable, row.MaxAllowedMin, row.MassPerUnitKg, floor) with { Passive = row.IsPassive };
        if (_edits.TryGetValue(row.CargoId, out var edit))
            state = edit with { MaxAllowedMin = row.MaxAllowedMin, CanRecycle = row.IsRecyclable, MassPerUnitKg = row.MassPerUnitKg, Passive = row.IsPassive };

        bool moved = WarehouseRangeSlider.Draw(row.CargoId, ref state, ghosts != null ? StockRuleOwnerUi.Ghosts(ghosts) : null);
        if (TutorialHighlight.On)
            TutorialHighlight.Item("warehouse-slider:" + row.CargoId);
        if (moved)
            _edits[row.CargoId] = state;

        var bounds = new WarehouseBounds(row.MarketMin, row.Min, row.IndustryMax, row.Max);
        bool changed = false;
        WarehouseRangeState? pending = _edits.TryGetValue(row.CargoId, out var held) ? held : null;
        var release = WarehouseRangeUi.ReleaseCommand(
            WarehouseRangeSlider.FinishedId, colonyId, row.CargoId, bounds, pending);
        if (WarehouseRangeSlider.FinishedId == row.CargoId && pending is { } finished)
        {
            // The gesture is over: the axis was fitted once at release (or by a typed figure).
            // Remember an extension, or let the scale fall back to Layout's, and drop the edit.
            if (WarehouseRangeUi.AxisToKeep(finished) is int keep)
                _axes[row.CargoId] = keep;
            else
                _axes.Remove(row.CargoId);
            _edits.Remove(row.CargoId);
        }
        if (release != null)
        {
            bounds = WarehouseRangeUi.BoundValues(pending!.Value);
            changed = true;
        }

        if (showMax && bounds.MarketMin != null && ClearButton("Clear Buy###clear-buy"))
        {
            bounds = WarehouseRangeUi.ClearMarketMin(state);
            _edits.Remove(row.CargoId);
            _axes.Remove(row.CargoId);
            changed = true;
        }
        if (showMin && bounds.IndustryMin != null && ClearButton("Clear Min###clear-min"))
        {
            bounds = WarehouseRangeUi.ClearIndustryMin(state);
            _edits.Remove(row.CargoId);
            _axes.Remove(row.CargoId);
            changed = true;
        }
        if (row.IsRecyclable && bounds.IndustryMax != null && ClearButton("Clear Recycle###clear-recycle"))
        {
            bounds = WarehouseRangeUi.ClearIndustryMax(state);
            _edits.Remove(row.CargoId);
            _axes.Remove(row.CargoId);
            changed = true;
        }
        if (showMax && bounds.MarketMax != null && ClearButton("Clear Max###clear-max"))
        {
            bounds = WarehouseRangeUi.ClearMarketMax(state);
            _edits.Remove(row.CargoId);
            _axes.Remove(row.CargoId);
            changed = true;
        }
        if (row.HasRule && ClearButton("Clear rule###clear-rule"))
        {
            bounds = default;
            _edits.Remove(row.CargoId);
            _axes.Remove(row.CargoId);
            changed = true;
        }

        if (changed)
        {
            _playerEdited.Add(row.CargoId);
            Submit(uiState, WarehouseRangeUi.Command(colonyId, row.CargoId, bounds));
            TakePendingRefusal(ref refusal);
        }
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
            PlainText.Tooltip(WarehouseStockUi.ListingTooltip(state));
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

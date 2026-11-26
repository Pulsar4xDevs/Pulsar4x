using System;
using System.Collections.Generic;

namespace Pulsar4X.Client;

/// <summary>
/// Pure layout for the warehouse market (above) and industry (below) tag bands. No ImGui.
/// </summary>
public static class WarehouseTagLayout
{
    public static readonly WarehouseHandle[] Handles =
    {
        WarehouseHandle.MarketMin,
        WarehouseHandle.IndustryMin,
        WarehouseHandle.IndustryMax,
        WarehouseHandle.MarketMax,
    };

    public readonly record struct PlacedTag(
        WarehouseHandle Handle,
        string Text,
        int Value,
        bool IsMarket,
        bool Enabled,
        PeakedLabelPlacement Placement);

    public static string NameOf(WarehouseHandle handle)
        => handle switch
        {
            WarehouseHandle.MarketMin => "Buy",
            WarehouseHandle.IndustryMin => "Make",
            WarehouseHandle.IndustryMax => "Recycle",
            WarehouseHandle.MarketMax => "Sell",
            _ => "",
        };

    public static bool IsMarket(WarehouseHandle handle)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.MarketMax;

    public static PeakedLabelHang HangOf(WarehouseHandle handle)
        => handle is WarehouseHandle.MarketMin or WarehouseHandle.IndustryMin
            ? PeakedLabelHang.HangLeft
            : PeakedLabelHang.HangRight;

    public static string Caption(WarehouseHandle handle, int value)
        => WarehouseRangeUi.FormatBoundLabel(new[] { NameOf(handle) }, value);

    /// <summary>
    /// Place the market pair (Buy, Sell) and the industry pair (Make, Recycle) as two independent
    /// bands. Each tag keeps its handle identity, caption, value, and market/industry colour key
    /// even though each band's list is only two items long.
    /// </summary>
    public static (IReadOnlyList<PlacedTag> market, IReadOnlyList<PlacedTag> industry) PlaceBands(
        WarehouseRangeState state,
        Func<string, PeakedLabelBoxSize> measure,
        float trackLeft,
        float trackWidth,
        float clipLeft,
        float clipRight,
        float gap = 4f)
    {
        var marketSpecs = new List<PeakedLabelSpec>();
        var industrySpecs = new List<PeakedLabelSpec>();
        var byId = new Dictionary<int, (WarehouseHandle Handle, string Text, int Value, bool IsMarket, bool Enabled)>();

        foreach (var handle in Handles)
        {
            int value = WarehouseRangeUi.ValueOf(state, handle);
            string text = Caption(handle, value);
            var box = measure(text);
            float peakX = (float)WarehouseRangeUi.ValueToPx(
                value, state.AxisMin, state.AxisMax, trackLeft, trackWidth);
            int id = (int)handle;
            var spec = new PeakedLabelSpec(peakX, box, HangOf(handle), id);
            if (IsMarket(handle))
                marketSpecs.Add(spec);
            else
                industrySpecs.Add(spec);
            byId[id] = (handle, text, value, IsMarket(handle), WarehouseRangeUi.HandleEnabled(state, handle));
        }

        return (
            Bind(PeakedLabelUi.Place(marketSpecs, clipLeft, clipRight, gap), byId),
            Bind(PeakedLabelUi.Place(industrySpecs, clipLeft, clipRight, gap), byId));
    }

    static IReadOnlyList<PlacedTag> Bind(
        IReadOnlyList<PeakedLabelPlacement> placements,
        Dictionary<int, (WarehouseHandle Handle, string Text, int Value, bool IsMarket, bool Enabled)> byId)
    {
        var result = new List<PlacedTag>(placements.Count);
        foreach (var placed in placements)
        {
            if (!byId.TryGetValue(placed.Index, out var tag))
                continue;
            result.Add(new PlacedTag(tag.Handle, tag.Text, tag.Value, tag.IsMarket, tag.Enabled, placed));
        }
        return result;
    }
}

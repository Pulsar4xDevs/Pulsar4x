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

    static readonly WarehouseHandle[] HandlesWithoutRecycle =
    {
        WarehouseHandle.MarketMin,
        WarehouseHandle.IndustryMin,
        WarehouseHandle.MarketMax,
    };

    /// <summary>
    /// Handles to draw and lay out for a row. Recycle is omitted for raw minerals
    /// and processed/refined materials.
    /// </summary>
    public static IReadOnlyList<WarehouseHandle> HandlesFor(bool canRecycle)
        => canRecycle ? Handles : HandlesWithoutRecycle;

    public static IReadOnlyList<WarehouseHandle> HandlesFor(WarehouseRangeState state)
        => HandlesFor(state.CanRecycle);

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

    /// <summary>Compact caption: "Sell 50k", or "Sell 2.5 T" on a kilogram row. The tooltip keeps the exact figure.</summary>
    public static string Caption(WarehouseHandle handle, int value, long massPerUnitKg = 0)
        => WarehouseRangeUi.FormatBoundLabel(new[] { NameOf(handle) }, value, massPerUnitKg);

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

        foreach (var handle in HandlesFor(state))
        {
            int value = WarehouseRangeUi.ValueOf(state, handle);
            string text = Caption(handle, value, state.MassPerUnitKg);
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

    /// <summary>
    /// Screen rectangle of a placed tag, including the peak overhang toward the track.
    /// <paramref name="boxEdgeY"/> is the track-facing edge of line 0 (market above, industry below).
    /// </summary>
    public static (float left, float top, float right, float bottom) TagRect(
        PlacedTag tag,
        float boxEdgeY,
        float tagBoxH,
        PeakedLabelPointing pointing,
        float wrapGap = PeakedLabelUi.WrapGap,
        float peakOverhang = PeakedLabelUi.PeakOverhang)
    {
        var placed = tag.Placement;
        float edge = pointing == PeakedLabelPointing.Down
            ? boxEdgeY - placed.Line * (tagBoxH + wrapGap)
            : boxEdgeY + placed.Line * (tagBoxH + wrapGap);
        float top = pointing == PeakedLabelPointing.Down
            ? edge - tagBoxH
            : edge - peakOverhang;
        float bottom = pointing == PeakedLabelPointing.Down
            ? edge + peakOverhang
            : edge + tagBoxH;
        return (placed.Left, top, placed.Left + placed.Width, bottom);
    }

    public static bool TagContains(
        PlacedTag tag,
        float mouseX,
        float mouseY,
        float boxEdgeY,
        float tagBoxH,
        PeakedLabelPointing pointing,
        float wrapGap = PeakedLabelUi.WrapGap,
        float peakOverhang = PeakedLabelUi.PeakOverhang)
    {
        var (left, top, right, bottom) = TagRect(tag, boxEdgeY, tagBoxH, pointing, wrapGap, peakOverhang);
        return mouseX >= left && mouseX <= right && mouseY >= top && mouseY <= bottom;
    }

    /// <summary>
    /// The tag under the pointer, if any. Market (above) and industry (below) are both tested.
    /// When <paramref name="enabledOnly"/> is true, disabled tags (e.g. Recycle when not
    /// applicable) are not returned. Overlapping tags prefer the closer peak.
    /// </summary>
    public static PlacedTag? HitTag(
        IReadOnlyList<PlacedTag> market,
        IReadOnlyList<PlacedTag> industry,
        float mouseX,
        float mouseY,
        float marketEdgeY,
        float industryEdgeY,
        float tagBoxH,
        float wrapGap = PeakedLabelUi.WrapGap,
        bool enabledOnly = true)
    {
        PlacedTag? best = null;
        float bestDist = float.MaxValue;
        Consider(market, marketEdgeY, PeakedLabelPointing.Down);
        Consider(industry, industryEdgeY, PeakedLabelPointing.Up);
        return best;

        void Consider(IReadOnlyList<PlacedTag> tags, float edgeY, PeakedLabelPointing pointing)
        {
            foreach (var tag in tags)
            {
                if (enabledOnly && !tag.Enabled)
                    continue;
                if (!TagContains(tag, mouseX, mouseY, edgeY, tagBoxH, pointing, wrapGap))
                    continue;
                float dist = Math.Abs(mouseX - tag.Placement.PeakX);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = tag;
                }
            }
        }
    }
}

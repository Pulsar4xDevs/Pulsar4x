using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>
/// Which edge of the box the pointer sits on. Matches the component-designer range tags:
/// a min hangs left of its handle (peak on the right edge), a max hangs right (peak on the left).
/// </summary>
public enum PeakedLabelHang
{
    HangLeft,
    HangRight,
}

/// <summary>
/// Which way the pointer aims. The designer and warehouse industry tags sit below the track
/// and point up; warehouse market tags sit above the track and point down.
/// </summary>
public enum PeakedLabelPointing
{
    Up,
    Down,
}

public readonly record struct PeakedLabelBoxSize(float Width, float Height, float PeakInset);

/// <summary>
/// One tag to place: the handle's pixel X, box size, and how the box hangs off the peak.
/// <see cref="Order"/> is the caller's identity (e.g. a handle index) and is copied to
/// <see cref="PeakedLabelPlacement.Index"/>; it is not the index in the list passed to Place.
/// </summary>
public readonly record struct PeakedLabelSpec(
    float PeakX,
    PeakedLabelBoxSize Box,
    PeakedLabelHang Hang,
    int Order = 0);

/// <summary>
/// A placed tag. <see cref="Line"/> is 0 for the first row, 1+ if tags had to wrap.
/// <see cref="Index"/> is the spec's <see cref="PeakedLabelSpec.Order"/>, not a local list index.
/// </summary>
public readonly record struct PeakedLabelPlacement(
    float Left,
    int Line,
    float Width,
    float PeakX,
    int Index);

/// <summary>
/// Pure layout for the peaked value tags used by the component-designer min/max slider and
/// the warehouse four-handle slider. No ImGui.
/// </summary>
public static class PeakedLabelUi
{
    public const float DefaultPadX = 6f;
    public const float DefaultPadY = 3f;
    public const float MinBoxWidth = 26f;
    public const float PeakInsetCap = 8f;
    public const float PeakOverhang = 7f;
    public const float BorderThickness = 1.2f;

    /// <summary>The designer's reserved gap between the min and max tags (mid triangle plus air).</summary>
    public const float DesignerPairGap = 12f;

    /// <summary>Air between the handle and the tag box; the peak overhang sits in this gap.</summary>
    public const float DefaultLabelGap = 6f;

    /// <summary>Gap between wrapped tag rows on the same side of the track.</summary>
    public const float WrapGap = 2f;

    public static PeakedLabelBoxSize Measure(float textWidth, float textHeight, float padX = DefaultPadX, float padY = DefaultPadY)
    {
        float boxW = MathF.Max(textWidth + padX * 2f, MinBoxWidth);
        float boxH = textHeight + padY * 2f;
        float peakInset = MathF.Min(PeakInsetCap, boxW * 0.5f - 2f);
        return new PeakedLabelBoxSize(boxW, boxH, peakInset);
    }

    /// <summary>Unclamped left edge so the peak sits on the hanging edge of the box.</summary>
    public static float PreferredLeft(float peakX, PeakedLabelBoxSize box, PeakedLabelHang hang)
        => hang == PeakedLabelHang.HangLeft
            ? peakX - box.Width + box.PeakInset
            : peakX - box.PeakInset;

    /// <summary>How far a hanging tag extends past its peak, toward the outside of the track.</summary>
    public static float HangOverhang(PeakedLabelBoxSize box)
        => MathF.Max(0f, box.Width - box.PeakInset);

    /// <summary>
    /// Horizontal margin to reserve beside the track so a min tag at 0 (or a max at the ceiling)
    /// can keep its true hang without being clamped over to the other hand.
    /// </summary>
    public static float SideMargin(PeakedLabelBoxSize a, PeakedLabelBoxSize b, float pad = 2f)
        => MathF.Max(HangOverhang(a), HangOverhang(b)) + pad;

    /// <summary>
    /// Inset the track inside <paramref name="clipLeft"/>..<paramref name="clipRight"/> by the
    /// hanging overhang of the end tags, shrinking the margins only if the track would be narrower
    /// than <paramref name="minTrack"/>.
    /// </summary>
    public static (float trackLeft, float trackRight) InsetTrack(
        float clipLeft, float clipRight,
        float leftOverhang, float rightOverhang,
        float minTrack = 40f,
        float pad = 2f)
    {
        float left = MathF.Max(0f, leftOverhang) + pad;
        float right = MathF.Max(0f, rightOverhang) + pad;
        float width = clipRight - clipLeft;
        if (left + right + minTrack > width && left + right > 0f)
        {
            float budget = MathF.Max(0f, width - minTrack);
            float scale = budget / (left + right);
            left *= scale;
            right *= scale;
        }
        return (clipLeft + left, clipRight - right);
    }

    public static float ClampedPeakX(float boxLeft, PeakedLabelBoxSize box, float peakX)
    {
        float lo = boxLeft + box.PeakInset;
        float hi = boxLeft + box.Width - box.PeakInset;
        if (peakX < lo)
            return lo;
        if (peakX > hi)
            return hi;
        return peakX;
    }

    /// <summary>
    /// True when the peak still sits on the hanging edge: right edge for a min (HangLeft),
    /// left edge for a max (HangRight). False if clamping flipped the tag's hand.
    /// </summary>
    public static bool KeepsHang(float boxLeft, PeakedLabelBoxSize box, PeakedLabelHang hang, float peakX, float slop = 1.5f)
    {
        float clamped = ClampedPeakX(boxLeft, box, peakX);
        float expected = hang == PeakedLabelHang.HangLeft
            ? boxLeft + box.Width - box.PeakInset
            : boxLeft + box.PeakInset;
        return MathF.Abs(clamped - expected) <= slop;
    }

    /// <summary>Height of the tag band on one side of the track, including the handle gap.</summary>
    public static float BandHeight(int lines, float boxHeight, float labelGap = DefaultLabelGap, float wrapGap = WrapGap)
    {
        if (lines < 1)
            lines = 1;
        return lines * boxHeight + (lines - 1) * wrapGap + labelGap;
    }

    /// <summary>Total widget height: tag band above + handle diameter + tag band below.</summary>
    public static float RowHeight(int topLines, int bottomLines, float boxHeight, float handleDiameter)
        => BandHeight(topLines, boxHeight) + handleDiameter + BandHeight(bottomLines, boxHeight);

    public static float ClampLeft(float left, float boxWidth, float clipLeft, float clipRight)
    {
        float limit = MathF.Max(clipLeft, clipRight - boxWidth);
        if (left < clipLeft)
            return clipLeft;
        if (left > limit)
            return limit;
        return left;
    }

    /// <summary>
    /// The designer's two-tag de-overlap: push the min left and the max right until they are
    /// <paramref name="gap"/> apart, staying inside the clip. Inputs should already be clamped.
    /// </summary>
    public static void PushPairApart(
        ref float lowLeft, float lowBoxW,
        ref float highLeft, float highBoxW,
        float clipLeft, float clipRight,
        float gap)
    {
        float overlap = lowLeft + lowBoxW + gap - highLeft;
        if (overlap <= 0f)
            return;

        float highLimit = MathF.Max(clipLeft, clipRight - highBoxW);
        float half = overlap * 0.5f;
        float minCanMoveLeft = MathF.Max(0f, lowLeft - clipLeft);
        float maxCanMoveRight = MathF.Max(0f, highLimit - highLeft);
        float pushLeft = MathF.Min(half, minCanMoveLeft);
        float pushRight = MathF.Min(overlap - pushLeft, maxCanMoveRight);
        float still = overlap - pushLeft - pushRight;
        if (still > 0f)
            pushLeft += MathF.Min(still, minCanMoveLeft - pushLeft);
        lowLeft -= pushLeft;
        highLeft += pushRight;
    }

    /// <summary>
    /// Place any number of tags so they do not overlap: preferred hang off each peak, clamped
    /// into the clip, then pushed apart (and onto a further line if they cannot fit on one row).
    /// </summary>
    public static IReadOnlyList<PeakedLabelPlacement> Place(
        IReadOnlyList<PeakedLabelSpec> specs,
        float clipLeft,
        float clipRight,
        float gap = 4f)
    {
        var result = new List<PeakedLabelPlacement>();
        if (specs == null || specs.Count == 0)
            return result;

        var items = specs
            .Select((s, i) => new Item(
                PreferredLeft(s.PeakX, s.Box, s.Hang),
                s.Box.Width,
                s.PeakX,
                s.Order,
                i))
            .OrderBy(it => it.PeakX)
            .ThenBy(it => it.Order)
            .ThenBy(it => it.Index)
            .ToList();

        foreach (var it in items)
            it.Left = ClampLeft(it.Left, it.Width, clipLeft, clipRight);

        if (ResolveRow(items, clipLeft, clipRight, gap))
        {
            foreach (var it in items)
                result.Add(new PeakedLabelPlacement(it.Left, 0, it.Width, it.PeakX, it.Order));
            return result;
        }

        var lines = PackIntoLines(items, clipLeft, clipRight, gap);
        for (int line = 0; line < lines.Count; line++)
        {
            foreach (var it in lines[line])
            {
                var spec = specs[it.Index];
                it.Left = ClampLeft(PreferredLeft(spec.PeakX, spec.Box, spec.Hang), it.Width, clipLeft, clipRight);
            }
            ResolveRow(lines[line], clipLeft, clipRight, gap);
            foreach (var it in lines[line])
                result.Add(new PeakedLabelPlacement(it.Left, line, it.Width, it.PeakX, it.Order));
        }

        return result;
    }

    static List<List<Item>> PackIntoLines(List<Item> items, float clipLeft, float clipRight, float gap)
    {
        var lines = new List<List<Item>>();
        float span = clipRight - clipLeft;
        foreach (var it in items.OrderBy(i => i.PeakX).ThenBy(i => i.Order).ThenBy(i => i.Index))
        {
            if (lines.Count == 0)
            {
                lines.Add(new List<Item> { it });
                continue;
            }
            var row = lines[lines.Count - 1];
            float used = row.Sum(i => i.Width) + gap * (row.Count - 1);
            if (used + gap + it.Width <= span)
                row.Add(it);
            else
                lines.Add(new List<Item> { it });
        }
        return lines;
    }

    static bool ResolveRow(List<Item> row, float clipLeft, float clipRight, float gap)
    {
        int guard = Math.Max(8, row.Count * 6);
        for (int iter = 0; iter < guard; iter++)
        {
            bool changed = false;
            for (int i = 0; i < row.Count - 1; i++)
            {
                float aLeft = row[i].Left;
                float bLeft = row[i + 1].Left;
                float overlap = aLeft + row[i].Width + gap - bLeft;
                if (overlap <= 0f)
                    continue;
                PushPairApart(ref aLeft, row[i].Width, ref bLeft, row[i + 1].Width, clipLeft, clipRight, gap);
                if (aLeft != row[i].Left || bLeft != row[i + 1].Left)
                {
                    row[i].Left = aLeft;
                    row[i + 1].Left = bLeft;
                    changed = true;
                }
            }
            if (!changed)
                break;
        }

        for (int i = 0; i < row.Count - 1; i++)
        {
            if (row[i].Left + row[i].Width + gap > row[i + 1].Left + 0.01f)
                return false;
        }
        return true;
    }

    sealed class Item
    {
        public float Left;
        public readonly float Width;
        public readonly float PeakX;
        public readonly int Order;
        public readonly int Index;

        public Item(float left, float width, float peakX, int order, int index)
        {
            Left = left;
            Width = width;
            PeakX = peakX;
            Order = order;
            Index = index;
        }
    }
}

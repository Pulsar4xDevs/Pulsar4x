using System;

namespace Pulsar4X.Client;

/// <summary>
/// Where the Orders tab's two panes go. The queue always gets <see cref="QueueWidth"/>; stacked, it is as tall as its rows
/// need, up to <see cref="QueueMaxHeight"/>, and the work pane (the list of orders, or one order's editor) gets the rest.
/// </summary>
public readonly record struct OrdersPanes(bool SideBySide, float QueueWidth, float QueueMaxHeight, float WorkWidth);

/// <summary>
/// Layout state of the Fleet window's Orders tab. No ImGui.
/// Two panes: the queue, and beside it (or under it, in a narrow panel) the work pane. The work pane shows every order there is
/// to give; picking one opens its editor in the same place, and Back returns to the list. What the work pane shows never
/// changes the queue's size, and nothing here touches the queued orders.
/// </summary>
public sealed class OrdersLayoutUi
{
    /// <summary>A tab this wide shows the queue beside the work pane; a narrower one stacks them.</summary>
    public const float SideBySideWidth = 860f;
    /// <summary>Share of the width the queue takes beside the work pane, within its limits.</summary>
    public const float QueueShare = 0.34f;
    public const float QueueMinWidth = 290f;
    public const float QueueLimitWidth = 440f;
    /// <summary>Share of the height the queue may take when stacked; a longer queue scrolls.</summary>
    public const float QueueHeightShare = 0.36f;
    /// <summary>Stacked, the queue may always be this tall: its heading and a row or two.</summary>
    public const float QueueMinHeight = 96f;

    int? subjectId;

    /// <summary>An order's editor is open; otherwise the list of orders is.</summary>
    public bool Editing { get; private set; }

    /// <summary>The player picked an order to give.</summary>
    public void BeginEditing() => Editing = true;

    /// <summary>Back: the list of orders again.</summary>
    public void Reset() => Editing = false;

    /// <summary>The order being edited was sent: back to the list, for the next one.</summary>
    public void OnOrderExecuted() => Reset();

    /// <summary>The ship or fleet the tab shows this frame. A different one starts at the list.</summary>
    public void Follow(int? subject)
    {
        if (subject != subjectId)
            Reset();
        subjectId = subject;
    }

    /// <summary>The panes for a tab of this size; <paramref name="spacing"/> is the gap between them.</summary>
    public OrdersPanes Panes(float width, float height, float spacing)
    {
        width = Math.Max(0f, width);
        height = Math.Max(0f, height);
        if (width < SideBySideWidth)
            return new OrdersPanes(false, width, Math.Max(QueueMinHeight, height * QueueHeightShare), width);
        float queue = Math.Clamp(width * QueueShare, QueueMinWidth, QueueLimitWidth);
        return new OrdersPanes(true, queue, height, width - queue - spacing);
    }
}

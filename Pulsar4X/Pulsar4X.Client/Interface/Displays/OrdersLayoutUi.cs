using System;

namespace Pulsar4X.Client;

/// <summary>How the Orders tab shows the ship's or fleet's order queue (the left column).</summary>
public enum OrdersDrawerMode
{
    /// <summary>Not editing: three columns of about a third each.</summary>
    Open,
    /// <summary>Editing an order: the queue is a slim strip with a toggle, so the editor gets the room.</summary>
    Collapsed,
    /// <summary>Editing, with the drawer pulled open to look at the queue.</summary>
    Peek,
}

/// <summary>Widths of the Orders tab's three children. <see cref="Queue"/> is the strip width when collapsed.</summary>
public readonly record struct OrdersColumns(OrdersDrawerMode Mode, float Queue, float Choices, float Editor);

/// <summary>
/// Layout state of the Fleet window's Orders tab. No ImGui.
/// Picking an order type in the middle list starts editing, and the queue on the left collapses into a drawer.
/// The drawer toggle opens it to peek and closes it again; Back ends editing and restores the three columns.
/// The middle list stays while editing, narrower, so another order type can be picked and the tutorial
/// highlights on its rows still show. Nothing here touches the ship's queued orders.
/// </summary>
public sealed class OrdersLayoutUi
{
    /// <summary>Share of the width for each column in the normal layout (as before the drawer).</summary>
    public const float ThirdShare = 0.33f;
    /// <summary>Normal layout: the editor gives up this share so the three borders fit.</summary>
    public const float EditorGap = 0.01f;
    /// <summary>Share of the middle list while editing.</summary>
    public const float EditingChoicesShare = 0.25f;
    /// <summary>Share of the queue when the drawer is pulled open while editing.</summary>
    public const float PeekQueueShare = 0.30f;

    int? subjectId;

    public bool Editing { get; private set; }
    public bool DrawerOpen { get; private set; }

    public OrdersDrawerMode Mode => !Editing ? OrdersDrawerMode.Open
        : DrawerOpen ? OrdersDrawerMode.Peek
        : OrdersDrawerMode.Collapsed;

    /// <summary>The player picked an order type (or a plot) for the editor. The drawer closes.</summary>
    public void BeginEditing()
    {
        Editing = true;
        DrawerOpen = false;
    }

    /// <summary>The drawer toggle: open to peek at the queue, or close again. Does nothing when not editing.</summary>
    public void ToggleDrawer()
    {
        if (Editing)
            DrawerOpen = !DrawerOpen;
    }

    /// <summary>Back, or the subject or tab changed: stop editing and show the three columns. Queued orders are not touched.</summary>
    public void Reset()
    {
        Editing = false;
        DrawerOpen = false;
    }

    /// <summary>Execute queued the order being edited: stop editing and show the three columns again, like Back.</summary>
    public void OnOrderExecuted() => Reset();

    /// <summary>The ship or fleet the tab shows this frame. A different one resets the layout.</summary>
    public void Follow(int? subject)
    {
        if (subject != subjectId)
            Reset();
        subjectId = subject;
    }

    /// <summary>
    /// Column widths for a tab <paramref name="width"/> wide. <paramref name="stripWidth"/> is the collapsed drawer's width and
    /// <paramref name="spacing"/> the gap ImGui leaves between children on one line.
    /// </summary>
    public OrdersColumns Columns(float width, float stripWidth, float spacing)
    {
        width = Math.Max(0f, width);
        switch (Mode)
        {
            case OrdersDrawerMode.Collapsed:
            {
                float choices = width * EditingChoicesShare;
                return new OrdersColumns(Mode, stripWidth, choices, Math.Max(0f, width - stripWidth - choices - 2 * spacing));
            }
            case OrdersDrawerMode.Peek:
            {
                float queue = width * PeekQueueShare;
                float choices = width * EditingChoicesShare;
                return new OrdersColumns(Mode, queue, choices, Math.Max(0f, width - queue - choices - 2 * spacing));
            }
            default:
                return new OrdersColumns(Mode, width * ThirdShare, width * ThirdShare, width * (ThirdShare - EditorGap));
        }
    }
}

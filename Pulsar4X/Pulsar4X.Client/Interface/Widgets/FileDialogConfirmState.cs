using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// Pending delete/overwrite confirm state for <see cref="FileDialog"/>, plus the
/// Enter guard that stops a held Enter from confirming a destructive popup.
/// No ImGui, so it can be tested.
/// </summary>
public sealed class FileDialogConfirmState
{
    public IReadOnlyList<string> PendingDeleteNames { get; private set; } = Array.Empty<string>();
    public string? PendingDeleteName => PendingDeleteNames.Count == 0 ? null : PendingDeleteNames[0];
    public string? PendingOverwriteName { get; private set; }
    public bool OpenDeleteRequested { get; private set; }
    public bool OpenOverwriteRequested { get; private set; }

    /// <summary>True from the frame a popup opens until Enter has been seen released.</summary>
    public bool EnterLatched { get; private set; }

    /// <summary>A Save that waits for the overwrite confirm must not close the dialog.</summary>
    public bool HoldsDialogOpen => PendingOverwriteName != null;

    public void RequestDelete(string name) => RequestDelete(new[] { name });

    public void RequestDelete(IReadOnlyList<string> names)
    {
        PendingDeleteNames = names.ToArray();
        OpenDeleteRequested = true;
        EnterLatched = true;
    }

    public void RequestOverwrite(string name)
    {
        PendingOverwriteName = name;
        OpenOverwriteRequested = true;
        EnterLatched = true;
    }

    /// <summary>Returns true once, when the popup should be opened this frame.</summary>
    public bool TakeOpenDelete()
    {
        bool open = OpenDeleteRequested;
        OpenDeleteRequested = false;
        return open;
    }

    public bool TakeOpenOverwrite()
    {
        bool open = OpenOverwriteRequested;
        OpenOverwriteRequested = false;
        return open;
    }

    /// <summary>
    /// Call once per frame while a confirm popup is showing. Returns true when the
    /// destructive button may react. The opening frame never does; afterwards it
    /// waits until Enter/KeypadEnter is no longer held.
    /// </summary>
    public bool AllowDestructive(bool openedThisFrame, bool enterHeld)
    {
        if (openedThisFrame)
        {
            EnterLatched = true;
            return false;
        }
        if (EnterLatched && !enterHeld)
            EnterLatched = false;
        return !EnterLatched;
    }

    public void ClearDelete()
    {
        PendingDeleteNames = Array.Empty<string>();
        OpenDeleteRequested = false;
    }

    public void ClearOverwrite()
    {
        PendingOverwriteName = null;
        OpenOverwriteRequested = false;
    }

    /// <summary>Drop every pending and open flag (dialog opened or closed by any path).</summary>
    public void Reset()
    {
        PendingDeleteNames = Array.Empty<string>();
        PendingOverwriteName = null;
        OpenDeleteRequested = false;
        OpenOverwriteRequested = false;
        EnterLatched = false;
    }
}

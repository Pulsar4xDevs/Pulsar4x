using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>One autosave file, as the load dialog lists it (the engine's <c>GameAutosaver.List</c> mapped across).</summary>
public sealed record AutosaveListEntry(string Path, string BaseName, int Slot, DateTime WrittenUtc);

/// <summary>The last autosave attempt, polled from the UI thread (the engine event fires on a worker).</summary>
public sealed record AutosaveNoticeState(bool Success, string? Path, int Slot, DateTime GameDate, string? Error);

/// <summary>
/// Labels and grouping for autosave files next to a save: <c>My Game.autosave1</c> is shown as "Autosave 1"
/// under <c>My Game.sav</c>, newest first in the group. A file with no matching <c>.sav</c> is
/// "<c>BaseName</c> — Autosave N".
/// </summary>
public static class AutosaveListing
{
    public static string SlotLabel(int slot) => "Autosave " + slot.ToString(CultureInfo.InvariantCulture);

    public static string UnderSaveLabel(int slot) => "    " + SlotLabel(slot);

    public static string OrphanLabel(string baseName, int slot)
        => (string.IsNullOrEmpty(baseName) ? "game" : baseName) + " — " + SlotLabel(slot);

    /// <summary>Dialog extras for <paramref name="autosaves"/> (already newest-first from the engine).
    /// When <paramref name="listedFileNames"/> is the folder's visible names, a <c>BaseName.sav</c> in that
    /// set means the row is indented under that save; otherwise the orphan label is used.</summary>
    public static IReadOnlyList<FileDialogLogic.ExtraEntry> ToDialogExtras(
        IReadOnlyList<AutosaveListEntry> autosaves,
        IReadOnlyCollection<string>? listedFileNames = null)
    {
        var hasSav = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (listedFileNames != null)
        {
            foreach (var name in listedFileNames)
            {
                if (name.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))
                    hasSav.Add(Path.GetFileNameWithoutExtension(name));
            }
        }

        // Newest first within each base: GroupOrder 1 is the newest autosave (the base save is 0).
        var byBase = autosaves
            .GroupBy(a => a.BaseName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.WrittenUtc).ThenBy(a => a.Slot).ToList(), StringComparer.OrdinalIgnoreCase);

        var extras = new List<FileDialogLogic.ExtraEntry>();
        foreach (var a in autosaves)
        {
            var group = byBase[a.BaseName];
            int order = group.FindIndex(x => ReferenceEquals(x, a) || (x.Slot == a.Slot && string.Equals(x.Path, a.Path, StringComparison.OrdinalIgnoreCase))) + 1;
            if (order < 1) order = a.Slot;
            bool under = listedFileNames != null && hasSav.Contains(a.BaseName);
            extras.Add(new FileDialogLogic.ExtraEntry(
                Path.GetFileName(a.Path),
                under ? UnderSaveLabel(a.Slot) : OrphanLabel(a.BaseName, a.Slot),
                a.WrittenUtc.Kind == DateTimeKind.Utc ? a.WrittenUtc.ToLocalTime() : a.WrittenUtc,
                null,
                a.BaseName,
                order));
        }
        return extras;
    }
}

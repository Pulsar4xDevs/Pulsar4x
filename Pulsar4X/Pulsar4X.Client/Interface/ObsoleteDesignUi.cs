using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Pure helpers for obsolete component and ship designs in the design lists and build pickers:
/// the hide filter, the row label, and the mark obsolete / mark current command.
/// See docs/plans/obsolete-designs.md. No ImGui.
/// </summary>
public static class ObsoleteDesignUi
{
    public const string HideLabel = "Hide obsolete";
    public const string Tag = " (obsolete)";
    public const string QueueRefusal = "That design is obsolete.";

    /// <summary>The items to list: every item, or only the current ones when <paramref name="hideObsolete"/> is set.</summary>
    public static List<T> Visible<T>(IEnumerable<T> items, Func<T, bool> isObsolete, bool hideObsolete)
    {
        var result = new List<T>();
        foreach (var item in items)
        {
            if (hideObsolete && isObsolete(item))
                continue;
            result.Add(item);
        }
        return result;
    }

    /// <summary>True when any item is obsolete, so the "Hide obsolete" checkbox is worth showing.</summary>
    public static bool AnyObsolete<T>(IEnumerable<T> items, Func<T, bool> isObsolete)
    {
        foreach (var item in items)
        {
            if (isObsolete(item))
                return true;
        }
        return false;
    }

    public static string Label(string name, bool obsolete)
        => obsolete ? name + Tag : name;

    public static string ToggleLabel(bool obsolete)
        => obsolete ? "Mark current" : "Mark obsolete";

    /// <summary>Flips a component design's flag. The commanded entity is the faction itself.</summary>
    public static SetComponentDesignObsoleteCommand ToggleComponent(int factionId, string designId, bool obsolete)
        => new(factionId, designId, !obsolete);

    public static SetShipDesignObsoleteCommand ToggleShip(int factionId, string designId, bool obsolete)
        => new(factionId, designId, !obsolete);
}

using System;
using System.Collections.Generic;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>
/// Pure helpers for prototype component designs (Jon, playtest 10 Dec 2026): a part that is designed but whose
/// design research is not done, so its DesignVersion is still 0 (DesignerWidgetHelper.IsPrototype; the same
/// rule as a ship design). It can go on a ship design, but cannot be built yet. The designers show its name
/// in <see cref="Colour"/> with <see cref="Tag"/> and <see cref="Tooltip"/>, and the ship designer adds
/// <see cref="PartsWarning{T}"/>. Display only: it does not make a design invalid. No ImGui.
/// </summary>
public static class PrototypeDesignUi
{
    public const string Tag = " (P)";

    /// <summary>Soft violet: reads on the dark theme, and is apart from the grey obsolete rows and the
    /// green / yellow / orange / red status colours.</summary>
    public static readonly Vector4 Colour = new(0.78f, 0.62f, 1f, 1f);

    public const string Tooltip = "Prototype: designed but not researched yet.\n"
        + "It can go on a ship design, but cannot be built until its design research is done.";

    public static string Label(string name, bool prototype)
        => prototype ? name + Tag : name;

    /// <summary>
    /// The ship designer's line when the design uses prototypes: "Uses 2 prototype components that are not
    /// researched yet." Each design counted once. Null when there are none. Advisory: validity is unchanged.
    /// </summary>
    public static string? PartsWarning<T>(IEnumerable<T> parts, Func<T, string> id, Func<T, bool> isPrototype)
    {
        var ids = new HashSet<string>();
        foreach (var part in parts)
        {
            if (isPrototype(part))
                ids.Add(id(part));
        }
        if (ids.Count == 0)
            return null;
        return ids.Count == 1
            ? "Uses 1 prototype component that is not researched yet."
            : "Uses " + ids.Count + " prototype components that are not researched yet.";
    }
}

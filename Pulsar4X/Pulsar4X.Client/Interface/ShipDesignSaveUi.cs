using System.Collections.Generic;

namespace Pulsar4X.Client;

/// <summary>
/// Pure helpers for the ship designer's save button (Jon, 11 Dec 2026): a design that is not a prototype is kept,
/// and an edit to it saves as a new design. The engine decides (<c>ShipDesignEdit.SavesAsCopy</c>); the designer
/// only shows it. No ImGui.
/// </summary>
public static class ShipDesignSaveUi
{
    public const string SaveLabel = "Save Design";
    public const string CopyLabel = "Save as Copy";

    public const string CopyTooltip = "The original design is kept because it is not a prototype.\n"
        + "Saving makes a new design from these changes.";

    public static string Label(bool savesAsCopy) => savesAsCopy ? CopyLabel : SaveLabel;

    /// <summary>
    /// The design to select after an accepted save: the design id that was not there before (a new design, or the copy
    /// of a design that is not a prototype), else <paramref name="editedId"/> (saved in place). Found by id, not by
    /// name, because the server may rename a copy.
    /// </summary>
    public static string? SelectAfterSave(string? editedId, ICollection<string> idsBefore, IEnumerable<string> idsAfter)
    {
        foreach (var id in idsAfter)
        {
            if (!idsBefore.Contains(id))
                return id;
        }
        return editedId;
    }
}

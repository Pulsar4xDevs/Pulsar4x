using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>How both ground designers show settings that wait for research: below one stands which tech opens it. It can be set when that tech is in the research list, for a design that is built later, and otherwise not.</summary>
internal static class GroundLocks
{
    /// <summary>A switch that is on can always be put off.</summary>
    public static bool Toggle(string label, GroundKitPropertyView property, ref bool on)
    {
        ImGui.BeginDisabled(!on && property.OutOfSightAt(1));
        bool changed = ImGui.Checkbox(label, ref on);
        ImGui.EndDisabled();
        return changed;
    }

    public static bool Choice(string label, GroundKitPropertyView property, ref int chosen)
    {
        if (!ImGui.BeginCombo(label, property.Options.ElementAtOrDefault(chosen) ?? ""))
            return false;
        bool changed = false;
        for (int i = 0; i < property.Options.Count; i++)
        {
            bool locked = property.OutOfSightAt(i);
            if (ImGui.Selectable(property.Options[i] + (property.LockedAt(i) != "" ? GroundDesignUi.NeedsResearchTag : "") + "###option-" + i, i == chosen, locked ? ImGuiSelectableFlags.Disabled : ImGuiSelectableFlags.None) && i != chosen)
                (chosen, changed) = (i, true);
            GroundUnitDesigner.ItemDrawn?.Invoke("option-" + i);
        }
        ImGui.EndCombo();
        return changed;
    }

    /// <summary>What of a property is locked, and by which tech. A value that is locked itself stands out.</summary>
    public static void Note(GroundKitPropertyView property, double value)
    {
        string now = property.LockedAt(value);
        foreach (var locked in property.Locks.Reverse())
            Kit.Wrapped(locked.Reason, locked.Reason == now ? Kit.Warning : Kit.Muted, Kit.SmallPx);
    }
}

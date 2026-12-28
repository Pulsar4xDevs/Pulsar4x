using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>What a player can mark obsolete or delete in the ground designers and the Design panel.</summary>
internal enum GroundDesignKind { Unit, Part, Group }

/// <summary>
/// What the lists of ground units, parts and groups have in common: which are shown, how they are marked, and marking obsolete and deleting one's own.
/// The filter, the labels and the texts need no ImGui. See docs/design/ground-kit-templates.md, "Obsolete, deleted, hidden, and waiting for research".
/// </summary>
internal static class GroundDesignUi
{
    public const string HideStockLabel = "Hide stock";
    public const string HideStockTip = "Leaves out what came with the game data, in all lists of ground units, parts and groups.";
    public const string NeedsResearchTag = " (needs research)";

    /// <summary>One switch for all lists of ground designs, until the program is closed.</summary>
    public static bool HideStock;

    /// <summary>Whether a list has it. One that is deleted, or waits for a tech that cannot be seen yet, never is.</summary>
    public static bool Shown(bool yours, bool deleted, bool outOfSight) => !deleted && !outOfSight && (yours || !HideStock);

    public static bool Shown(GroundDesignView d) => Shown(d.Yours, d.Deleted, d.OutOfSight);
    public static bool Shown(GroundComponentView c) => Shown(c.Yours, c.Deleted, c.OutOfSight);
    public static bool Shown(GroundGroupDesignView g) => Shown(g.Yours, g.Deleted, g.OutOfSight);
    public static bool Shown(GroundFormationView f, GroundForcesView forces)
        => Shown(f.Yours, false, !f.Yours && forces.GroupDesigns.Any(g => g.OutOfSight && f.AllGroups.ContainsKey(g.Id)));

    public static string Label(string name, bool obsolete, string locked) => ObsoleteDesignUi.Label(name, obsolete) + (locked == "" ? "" : NeedsResearchTag);

    /// <summary>The colour of a name in a list, or null for the usual one: one's own stand out, and what is obsolete or waits for research stands back.</summary>
    public static Vector4? Colour(bool yours, bool obsolete, string locked)
        => obsolete || !yours && locked != "" ? Styles.DescriptiveColor : yours ? Styles.GoodColor : null;

    /// <summary>Only the tech, where there is no room for the part that needs it.</summary>
    public static string TechOf(string locked) => locked[Math.Max(0, locked.IndexOf("Requires ", StringComparison.Ordinal))..];

    public static GameCommand ToggleObsolete(GroundDesignKind kind, int factionId, string id, bool obsolete) => kind switch
    {
        GroundDesignKind.Unit => new SetGroundDesignObsoleteCommand(factionId, id, !obsolete),
        GroundDesignKind.Part => new SetGroundKitDesignObsoleteCommand(factionId, id, !obsolete),
        _ => new SetGroundGroupObsoleteCommand(factionId, id, !obsolete),
    };

    public static GameCommand Delete(GroundDesignKind kind, int factionId, string id) => kind switch
    {
        GroundDesignKind.Unit => new DeleteGroundDesignCommand(factionId, id),
        GroundDesignKind.Part => new DeleteGroundKitDesignCommand(factionId, id),
        _ => new DeleteGroundFormationCommand(factionId, id),
    };

    public static string ObsoleteTip(GroundDesignKind kind, bool obsolete)
        => obsolete ? "Bring back into use." : (kind == GroundDesignKind.Part ? "Hidden from the lists of parts. Units that have it are raised as before."
            : "Hidden from the lists, and no more of it is raised. What there is of it stays.") + " It can be brought back at any time, and stays in the saved profile.";

    /// <summary>The game saves designs to a profile, which one that is deleted leaves too.</summary>
    public static bool InProfile(ComponentDesignsSnapshot? designs) => designs is { ProfileLibraryEnabled: true, ActiveProfileName.Length: > 0 };

    /// <summary>The question before one of one's own is deleted: what goes on without it, that its copy in the profile goes too, and which saved designs will miss it.</summary>
    /// <param name="designs">Says which profile the game saves to.</param>
    public static string DeleteQuestion(GroundDesignKind kind, string id, string name, GroundForcesView forces, ComponentDesignsSnapshot? designs)
    {
        string keeps = kind switch
        {
            GroundDesignKind.Unit => "Units already raised from it, and groups that have it, keep it.",
            GroundDesignKind.Part => "Unit designs that have it, and the units raised from them, keep it.",
            _ => "Armies that have it keep it. It cannot be deleted while a formation has it.",
        };
        string text = $"Delete {name}? {keeps}";
        if (designs?.ActiveProfileName is not { Length: > 0 } profile)
            return text;
        if (!designs.ProfileLibraryEnabled)
            return $"{text}\nThe profile library is switched off, so the copy that is saved in the profile {profile} stays, and comes back in new games.";
        text += $"\nIt is also removed from the saved profile {profile}, and will not come back in new games.";
        var users = kind switch
        {
            GroundDesignKind.Part => forces.Designs.Where(d => d.Yours && !d.Deleted && d.Components.Contains(id)).Select(d => d.Name).ToList(),
            // The group that was saved with a unit goes with it.
            GroundDesignKind.Unit => forces.GroupDesigns.Where(g => g.Yours && !g.Deleted && g.Units.ContainsKey(id) && !(g.Id == id && g.Units.Count == 1)).Select(g => g.Name).ToList(),
            _ => new List<string>(),
        };
        return users.Count == 0 ? text : $"{text}\nNew games will not have what is made with it either: {string.Join(", ", users)}.";
    }

    /// <summary>The Hide stock box of a designer's list.</summary>
    public static void HideStockBox(string id, string tip = HideStockTip)
    {
        ImGui.Checkbox($"{HideStockLabel}##{id}", ref HideStock);
        GroundUnitDesigner.ItemDrawn?.Invoke(id);
        Kit.Tip(tip);
    }
}

/// <summary>The buttons under a designer's list that mark one's own design obsolete and delete it, and the question before it is deleted.</summary>
internal sealed class GroundDesignButtons
{
    const string Popup = "ground-design-delete";

    readonly GroundDesignKind _kind;
    /// <summary>What the player is asked about; empty for nothing.</summary>
    string _asked = "";
    bool _open;

    public GroundDesignButtons(GroundDesignKind kind) => _kind = kind;

    /// <summary>Asks whether a design is to be deleted, the next time that <see cref="Question"/> is drawn.</summary>
    public void Ask(string id) => (_asked, _open) = (id, true);

    /// <summary>The two buttons, for the design that is picked. They do nothing for a stock one, or for none.</summary>
    /// <param name="yours">Null when nothing is picked.</param>
    public void Draw(IGameClient client, string id, bool? yours, bool obsolete, Action<Task<CommandResult>> order)
    {
        string why = yours == null ? "Pick a saved design first." : yours == false ? $"A stock design cannot be changed or deleted. {GroundDesignUi.HideStockLabel} leaves them out of the lists." : "";
        ImGui.BeginDisabled(why != "");
        if (ImGui.Button(ObsoleteDesignUi.ToggleLabel(obsolete) + "###ground-design-obsolete"))
            order(client.SubmitCommandAsync(GroundDesignUi.ToggleObsolete(_kind, client.Session.FactionId, id, obsolete)));
        GroundUnitDesigner.ItemDrawn?.Invoke("mark-obsolete");
        Kit.Tip(why != "" ? why : GroundDesignUi.ObsoleteTip(_kind, obsolete));
        ImGui.SameLine();
        if (ImGui.Button("Delete...###ground-design-delete"))
            Ask(id);
        GroundUnitDesigner.ItemDrawn?.Invoke("delete-design");
        Kit.Tip(why != "" ? why : "Deletes this design, also from the saved profile. You are asked first.");
        ImGui.EndDisabled();
    }

    /// <summary>The question, once it was asked. <paramref name="deleted"/> is told the id when the answer is yes.</summary>
    public void Question(IGameClient client, GroundForcesView forces, Func<string, string> nameOf, Action<Task<CommandResult>> order, Action<string> deleted)
    {
        if (_open)
            ImGui.OpenPopup(Popup);
        _open = false;
        if (!ImGui.BeginPopup(Popup))
            return;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 380);
        ImGui.TextUnformatted(GroundDesignUi.DeleteQuestion(_kind, _asked, nameOf(_asked), forces, client.Galaxy?.ComponentDesigns));
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
        if (ImGui.Button("Keep"))
            ImGui.CloseCurrentPopup();
        GroundUnitDesigner.ItemDrawn?.Invoke("delete-keep");
        ImGui.SameLine();
        if (Kit.Button("Yes, delete##ground-design-delete-yes", Kit.Tone.Danger))
        {
            order(client.SubmitCommandAsync(GroundDesignUi.Delete(_kind, client.Session.FactionId, _asked)));
            deleted(_asked);
            ImGui.CloseCurrentPopup();
        }
        GroundUnitDesigner.ItemDrawn?.Invoke("delete-yes");
        ImGui.EndPopup();
    }
}

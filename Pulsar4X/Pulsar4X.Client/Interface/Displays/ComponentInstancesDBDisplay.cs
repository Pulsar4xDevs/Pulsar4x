using System.Linq;
using ImGuiNET;

namespace Pulsar4X.Client
{
    public static class ComponentInstancesDBDisplay
    {
        /// <summary>Snapshot-based installations display for UI ported to the API galaxy model.
        /// <paramref name="holderId"/> is the colony/ship the installations belong to (the command target).
        /// <paramref name="readOnly"/> skips the command menu.</summary>
        public static void Display(this Pulsar4X.Api.InstallationsView view, int holderId, GlobalUIState uiState, bool readOnly = false)
        {
            if(ImGui.BeginTable("InstallationTable", 3, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.None, 0.45f);
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.None, 0.1f);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.None, 0.45f);
                ImGui.TableHeadersRow();

                foreach(var group in view.Installations)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(group.Name);
                    if(!readOnly)
                        AddContextMenu(group, holderId, uiState);
                    string limit = LaunchLimitUi.Row(group, view.LaunchLimit);
                    bool both = limit.Length > 0 && !group.Orbital && view.LaunchLimit is { OnSurface: true };
                    string description = limit.Length == 0 ? group.Description
                        : "At this colony: " + limit + ".\n" + (both ? LaunchLimitUi.SideBySide(view.LaunchLimit!) + "\n" : "") + "\n" +LaunchLimitUi.Explain(view.LaunchLimit!) + "\n\n" + group.Description;
                    DisplayHelpers.DescriptiveTooltip(group.Name, group.TemplateName, description, null, true);
                    if(limit.Length > 0)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                        PlainText.Wrapped(limit);
                        ImGui.PopStyleColor();
                        DisplayHelpers.DescriptiveTooltip(group.Name, group.TemplateName, description, null, true);
                        if(both)
                            LaunchLimitUi.Draw(view.LaunchLimit!);
                    }
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(group.Count.ToString());
                    ImGui.TableNextColumn();

                    if(group.OperationalCount > 0 && group.OperationalCount < group.Count)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                        ImGui.Text("Degraded");
                        ImGui.PopStyleColor();
                    }
                    else if(group.OperationalCount == 0)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                        ImGui.Text("Disabled");
                        ImGui.PopStyleColor();
                    }
                    else
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                        ImGui.Text("Operational");
                        ImGui.PopStyleColor();
                    }
                }
                ImGui.EndTable();
            }
        }

        private static void AddContextMenu(Pulsar4X.Api.InstallationGroup group, int holderId, GlobalUIState uiState)
        {
            ImGui.PushID(group.DesignId);
            if(ImGui.BeginPopupContextItem("###" + group.DesignId))
            {
                ImGui.TextUnformatted(group.Name);
                ImGui.Separator();
                if(group.CanStore && ImGui.MenuItem("Move to Storage"))
                {
                    uiState.GameClient?.SubmitCommandAsync(
                        new Pulsar4X.Api.UninstallComponentCommand(holderId, group.DesignId));
                }
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                if(ImGui.MenuItem("Destroy"))
                {

                }
                ImGui.PopStyleColor();
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }

    }
}

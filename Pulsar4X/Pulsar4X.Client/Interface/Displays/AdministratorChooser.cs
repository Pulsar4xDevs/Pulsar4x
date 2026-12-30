using System;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A colony's administrator: the portrait and name button that opens the chooser, and the chooser (civilians, or a
    /// candidate to hire). Drawn by the detail pane and the People panel; the chooser draws once a frame whoever asks.
    /// </summary>
    public static class AdministratorChooser
    {
        private static int? _colonyId;
        private static string? _systemId;
        private static int _drawnFrame = -1;

        public static void Present(int colonyId, string systemId)
        {
            _colonyId = colonyId;
            _systemId = systemId;
        }

        public static void Button(ColonyView? colonyView, int colonyId, string systemId, GlobalUIState uiState)
        {
            bool hasPost = colonyView?.HasAdministrativePost == true;
            string label = string.IsNullOrEmpty(colonyView?.AdministratorName) ? "None" : colonyView!.AdministratorName!;
            if (colonyView != null)
            {
                PortraitRenderer.For(uiState).Draw(PortraitIdentity.Administrator(colonyView), PortraitRenderer.SmallSize);
                HeadCardWindow.PortraitClick(colonyId, colonyView.AdministratorId, HeadSeat.Administrator);
                ImGui.SameLine();
            }
            if (!hasPost)
                ImGui.BeginDisabled();
            if (ImGui.SmallButton(label + "###admin-" + colonyId) && hasPost)
                Present(colonyId, systemId);
            if (!hasPost)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(hasPost ? ImGuiHoveredFlags.None : ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(hasPost
                    ? "Seats a civilian as this colony's administrator."
                    : "This colony has no administrative post.");
        }

        public static void Draw(IClientGalaxy galaxy, GlobalUIState uiState)
        {
            if (_drawnFrame == ImGui.GetFrameCount())
                return;
            _drawnFrame = ImGui.GetFrameCount();
            if (_colonyId is not int colonyId)
                return;

            var system = _systemId == null ? null : galaxy.GetSystem(_systemId);
            var colony = system?.GetEntity(colonyId);
            var view = colony?.GetView<ColonyView>();
            if (colony == null || view is not { HasAdministrativePost: true })
            {
                _colonyId = null;
                return;
            }

            var civilians = galaxy.Commanders
                .Where(commander => commander.Kind == CommanderKind.Civilian)
                .OrderBy(commander => commander.Name, StringComparer.Ordinal)
                .ToList();
            int current = view.AdministratorId;
            PersonAssignmentWindow.GetInstance().Present(
                "Assign Administrator",
                "City-hall chair",
                () => civilians,
                current,
                selected => uiState.GameClient?.SubmitCommandAsync(new AssignAdministratorCommand(colonyId, selected)),
                () => uiState.GameClient?.SubmitCommandAsync(new AssignAdministratorCommand(colonyId, -1)),
                () => _colonyId = null,
                CivilianRow,
                () =>
                {
                    var candidates = colony.GetView<RecruitmentView>()?.FactionCandidates;
                    if (candidates == null)
                        return;
                    ImGui.SeparatorText("Or hire a candidate");
                    if (candidates.Count == 0)
                    {
                        ImGui.TextDisabled("No candidates anywhere right now.");
                        return;
                    }
                    if (!ImGui.BeginTable("##admin-candidates", 5, Styles.TableFlags))
                        return;
                    ImGui.TableSetupColumn("##portrait", ImGuiTableColumnFlags.WidthFixed, PortraitRenderer.SmallSize);
                    ImGui.TableSetupColumn("Candidate", ImGuiTableColumnFlags.WidthStretch, 1.2f);
                    ImGui.TableSetupColumn("Location", ImGuiTableColumnFlags.WidthStretch, 1f);
                    ImGui.TableSetupColumn("Wage", ImGuiTableColumnFlags.WidthStretch, 0.8f);
                    ImGui.TableSetupColumn("##hire", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Hire").X + ImGui.GetStyle().FramePadding.X * 2);
                    ImGui.TableHeadersRow();
                    foreach (var candidate in candidates)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        PortraitRenderer.For(uiState).DrawCandidate(candidate, PortraitRenderer.SmallSize);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(ColonyStaffingUi.CandidateNameText(candidate));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(candidate.Foreign ? candidate.Location + " (" + candidate.HomeFaction + ")" : candidate.Location);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(ColonyStaffingDisplay.CandidateWageText(candidate));
                        if (candidate.Foreign)
                            ImGui.TextUnformatted("Fee " + candidate.Fee.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " cr");
                        ImGui.TableNextColumn();
                        bool blocked = candidate.HireRefusal.Length > 0;
                        if (blocked)
                            ImGui.BeginDisabled();
                        if (ImGui.Button("Hire###hire-admin-" + candidate.Id))
                        {
                            uiState.GameClient?.SubmitCommandAsync(new HireCandidateCommand(
                                candidate.ColonyId, candidate.Id, HireRole.Administrator, colonyId));
                            PersonAssignmentWindow.GetInstance().Dismiss();
                        }
                        if (blocked)
                            ImGui.EndDisabled();
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            PlainText.Tooltip(blocked ? candidate.HireRefusal
                                : "Hire " + candidate.Name + " and seat them as this colony's administrator."
                                  + (candidate.Foreign ? " " + ColonyStaffingUi.ForeignText(candidate) : ""));
                    }
                    ImGui.EndTable();
                });
        }

        private static string CivilianRow(CommanderSnapshot person)
        {
            string post = string.IsNullOrEmpty(person.AssignmentName) ? "" : ", " + person.AssignmentName;
            return person.Name + post;
        }
    }
}

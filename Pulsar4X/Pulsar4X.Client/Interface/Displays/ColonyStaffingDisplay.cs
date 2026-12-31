using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The People window's Crew &amp; training page under the colony switcher (docs/design/ui-people-window.md): the crew pool,
    /// each naval academy's officer class, command courses and crew course, candidates to hire, and the crew market. Every card
    /// holds something to set, so each has the blue edge. Drawn with <see cref="Kit"/>; reasons are in the hovers.
    /// </summary>
    public class ColonyStaffingDisplay
    {
        private readonly GlobalUIState _uiState;
        private readonly Dictionary<int, int> _academyRecruits = new();
        private readonly Dictionary<int, int> _academyCrewCount = new();
        private readonly Dictionary<int, int> _dischargeCounts = new();

        public ColonyStaffingDisplay(GlobalUIState uiState)
        {
            _uiState = uiState;
        }

        public void Display(EntitySnapshot colony)
        {
            if (colony.GetView<ColonyView>() is { } colonyView)
                PoolCard(colony.Id, colonyView);

            var academy = colony.GetView<NavalAcademyView>();
            if (academy == null || academy.Academies.Count == 0)
                Kit.Empty("crew-no-academy", Kit.Glyph.Flag, "No naval academy", "Build one here to train officers and crew.", height: 90);
            else
            {
                var enrolled = academy.Academies.SelectMany(a => a.Cohorts)
                    .Where(c => c.Course == AcademyCourseKind.Command && c.OfficerId >= 0).Select(c => c.OfficerId).ToHashSet();
                for (int i = 0; i < academy.Academies.Count; i++)
                    AcademyCard(colony.Id, academy, academy.Academies[i], i, enrolled);
            }

            if (colony.GetView<RecruitmentView>() is { } recruitment)
                CandidatesCard(colony.Id, recruitment);

            if (colony.GetView<CrewMarketView>() is { } crewMarket)
                ColonyCrewMarketDisplay.Display(colony.Id, crewMarket, _uiState);
        }

        /// <summary>"3,000 a month" (the month's wage); falls back to "100 a day" from an older server.</summary>
        public static string CandidateWageText(CandidateView candidate)
            => candidate.WagePerMonth > 0
                ? candidate.WagePerMonth.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " a month"
                : candidate.Wage.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " a day";

        /// <summary>Trained crew waiting here, by species, with Discharge.</summary>
        private void PoolCard(int colonyId, ColonyView colonyView)
        {
            if (!Kit.BeginCard("crew-pool", Kit.Accent, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.CardHead("Crew pool", Kit.Glyph.Gear);
            long pool = colonyView.CrewPool;
            string species = string.Join(" · ", colonyView.CrewPoolBySpecies.OrderByDescending(r => r.Trained).Select(r => $"{r.SpeciesName} {r.Trained:N0}"));
            if (!_dischargeCounts.TryGetValue(colonyId, out int count))
                count = 1;
            float oneW = Kit.Measure("Discharge", Kit.BodyPx).X + 26, allW = Kit.Measure("Discharge all", Kit.BodyPx).X + 26;
            float y = Kit.SettingHead("Trained crew", $"{pool:N0}", species, 100 + 8 + oneW + 8 + allW);
            if (Kit.NumberBox("##discharge-count", ref count, 100))
                count = Math.Max(1, count);
            count = (int)Math.Clamp(count, 1, Math.Max(1, Math.Min(pool, int.MaxValue)));
            _dischargeCounts[colonyId] = count;
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(y);
            if (Kit.Button("Discharge##crew-discharge", Kit.Tone.Secondary, height: Kit.ControlH, enabled: pool > 0))
                _uiState.GameClient?.SubmitCommandAsync(new DischargeCrewCommand(colonyId, count));
            Kit.Tip("They rejoin the population and stop costing crew wages.");
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(y);
            if (Kit.Button("Discharge all##crew-discharge-all", Kit.Tone.Secondary, height: Kit.ControlH, enabled: pool > 0))
                _uiState.GameClient?.SubmitCommandAsync(new DischargeCrewCommand(colonyId, -1));
            Kit.EndCard();
        }

        /// <summary>One academy: the officer class, command courses for officers who can take one, and the crew course.</summary>
        private void AcademyCard(int colonyId, NavalAcademyView academy, NavalAcademyClassView row, int index, HashSet<int> enrolled)
        {
            if (!Kit.BeginCard("crew-academy-" + row.ComponentId, Kit.Accent, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.CardHead(academy.Academies.Count > 1 ? $"Naval academy {index + 1}" : "Naval academy", Kit.Glyph.Gear);
            ImGui.PushID(row.ComponentId);

            // Officer class.
            int free = Math.Max(0, row.ClassSize - row.SeatsInUse);
            int max = academy.PeoplePerEnsign <= 0 ? 0 : (int)Math.Min(free, academy.Population / academy.PeoplePerEnsign);
            if (!_academyRecruits.TryGetValue(row.ComponentId, out int recruits))
                recruits = max >= 1 ? 1 : 0;
            recruits = Math.Clamp(recruits, 0, max);
            float runW = Kit.Measure("Run class", Kit.BodyPx).X + 26;
            float y = Kit.SettingHead("Officer class", $"{row.SeatsInUse} / {row.ClassSize} seats",
                $"{row.TrainingPeriodMonths} months · {academy.PeoplePerEnsign:N0} people a recruit", 80 + 8 + runW);
            if (Kit.NumberBox("##recruits", ref recruits, 80))
                recruits = Math.Clamp(recruits, 0, max);
            Kit.Tip($"Recruits, up to {max:N0}.");
            _academyRecruits[row.ComponentId] = recruits;
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(y);
            string? classRefusal = CrewActions.RunCourseRefusal(free, recruits, false, row.FundsReason, academy.Population, academy.PeoplePerEnsign);
            if (Kit.Button("Run class", Kit.Tone.Primary, height: Kit.ControlH, enabled: classRefusal == null))
                _uiState.GameClient?.SubmitCommandAsync(new TrainAcademyClassCommand(colonyId, row.ComponentId, recruits));
            Kit.Tip(classRefusal ?? $"They graduate as ensigns with experience cap {row.MeanCap}.");
            var galaxy = _uiState.GameClient?.Galaxy;
            foreach (var cohort in row.Cohorts.Where(c => c.Course != AcademyCourseKind.Crew))
            {
                string what = cohort.Course == AcademyCourseKind.Class
                    ? $"{cohort.Count:N0} recruit{(cohort.Count == 1 ? "" : "s")}"
                    : "Command course: " + (galaxy?.Commanders.FirstOrDefault(o => o.Id == cohort.OfficerId) is { } person ? OfficerLine(person) : "an officer");
                CohortRow(colonyId, row, cohort, what);
            }

            // Command courses: one button per officer who can take one.
            var ready = galaxy?.Commanders.Where(o => o.Kind == CommanderKind.Navy && CommandCourseRefusal(o, row.MeanCap, enrolled) == null).ToList()
                        ?? new List<CommanderSnapshot>();
            if (ready.Count > 0)
            {
                Kit.Rule(6);
                Kit.Label("COMMAND COURSE", Kit.Faint, Kit.SmallPx);
                string? commandRefusal = CrewActions.RunCourseRefusal(free, 0, true, row.FundsReason, academy.Population, academy.PeoplePerEnsign);
                float startW = Kit.Measure("Start", Kit.BodyPx).X + 26;
                foreach (var officer in ready)
                {
                    ImGui.PushID(officer.Id);
                    float oy = Kit.SettingHead("", OfficerLine(officer), CommandCourseLabel(officer, row.MeanCap), startW, Kit.BodyPx);
                    ImGui.SetCursorPosY(oy);
                    if (Kit.Button("Start", Kit.Tone.Secondary, height: Kit.ControlH, enabled: commandRefusal == null))
                        _uiState.GameClient?.SubmitCommandAsync(new AcademyCommandCourseCommand(colonyId, row.ComponentId, officer.Id));
                    Kit.Tip(commandRefusal ?? "");
                    ImGui.PopID();
                }
            }

            // Crew course.
            Kit.Rule(6);
            string? trainRefusal = CrewActions.TrainRefusal(row, academy.Population);
            int trainMax = trainRefusal == null ? CrewActions.TrainMax(row, academy.Population) : 0;
            if (trainMax <= 0)
                trainRefusal ??= "This academy has no free crew seats.";
            int trainees = CrewActions.ClampTrain(_academyCrewCount.TryGetValue(row.ComponentId, out int kept) ? kept : null, trainMax);
            float trainW = Kit.Measure("Train crew", Kit.BodyPx).X + 26;
            string next = row.NextCrewGraduation is { } date ? $" · next {DateDisplay.FormatDate(date)}" : "";
            y = Kit.SettingHead("Crew course", $"{row.CrewSeatsInUse:N0} / {row.CrewSeats:N0} seats", $"{row.CrewCourseLengthMonths} months{next}", 100 + 8 + trainW);
            if (Kit.NumberBox("##trainees", ref trainees, 100) && trainRefusal == null)
                _academyCrewCount[row.ComponentId] = CrewActions.ClampTrain(trainees, trainMax);
            Kit.Tip(trainRefusal ?? $"Trainees, up to {trainMax:N0}.");
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(y);
            if (Kit.Button("Train crew", Kit.Tone.Primary, height: Kit.ControlH, enabled: trainRefusal == null))
            {
                _uiState.GameClient?.SubmitCommandAsync(new TrainAcademyCrewCommand(colonyId, row.ComponentId, trainees));
                _academyCrewCount.Remove(row.ComponentId);
            }
            Kit.Tip(trainRefusal ?? "They graduate into the crew pool.");
            foreach (var cohort in row.Cohorts.Where(c => c.Course == AcademyCourseKind.Crew))
                CohortRow(colonyId, row, cohort, $"{cohort.Count:N0} crew");

            ImGui.PopID();
            Kit.EndCard();
        }

        /// <summary>A course under way: who, when they graduate, and Cancel.</summary>
        private void CohortRow(int colonyId, NavalAcademyClassView row, AcademyCohortView cohort, string what)
        {
            ImGui.PushID("cohort-" + cohort.CohortId);
            float cancelW = Kit.Measure("Cancel", Kit.SmallPx + 1).X + 26;
            float y = ImGui.GetCursorPosY();
            ImGui.SetCursorPosY(y + 5);
            Kit.SmallFit($"{what} · graduates {DateDisplay.FormatDate(cohort.Graduation)}", ImGui.GetContentRegionAvail().X - cancelW - 10, Kit.Muted);
            Kit.RightAlign(cancelW);
            ImGui.SetCursorPosY(y);
            if (Kit.Button("Cancel", Kit.Tone.Ghost, width: cancelW, height: 24, px: Kit.SmallPx + 1))
                _uiState.GameClient?.SubmitCommandAsync(new CancelAcademyCourseCommand(colonyId, row.ComponentId, cohort.CohortId));
            Kit.Tip("The trainees go back to the colony.");
            ImGui.PopID();
        }

        /// <summary>Candidates here, then other factions' candidates, each with Hire as admin and Hire as lab tech.</summary>
        private void CandidatesCard(int colonyId, RecruitmentView view)
        {
            var candidates = view.Candidates.Select(c => (ColonyId: colonyId, Candidate: c))
                .Concat(view.FactionCandidates.Where(c => c.Foreign).Select(c => (c.ColonyId, Candidate: c))).ToList();
            if (candidates.Count == 0)
                return;
            if (!Kit.BeginCard("crew-candidates", Kit.Accent, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.CardHead("Candidates", Kit.Glyph.Gear, right: $"{candidates.Count}");
            float adminW = Kit.Measure("Hire as admin", Kit.BodyPx).X + 26, labW = Kit.Measure("Hire as lab tech", Kit.BodyPx).X + 26;
            for (int i = 0; i < candidates.Count; i++)
            {
                var (hireAt, candidate) = candidates[i];
                ImGui.PushID(candidate.Id);
                if (i > 0)
                    Kit.Rule(6);
                PortraitRenderer.For(_uiState).DrawCandidate(candidate, 40);
                ImGui.SameLine(0, 10);
                string note = $"{candidate.LabCategory}, up to {candidate.MaxLabs} labs · {CandidateWageText(candidate)}"
                              + (candidate.Foreign ? $" · {candidate.HomeFaction}, fee {candidate.Fee:N0} cr" : "");
                float y = Kit.SettingHead("", $"{candidate.Name}, {candidate.Age}", note, adminW + 8 + labW, Kit.BodyPx);
                bool blocked = candidate.HireRefusal.Length > 0;
                ImGui.SetCursorPosY(y);
                if (Kit.Button("Hire as admin", Kit.Tone.Secondary, height: Kit.ControlH, enabled: !blocked))
                    _uiState.GameClient?.SubmitCommandAsync(new HireCandidateCommand(hireAt, candidate.Id, HireRole.Administrator));
                Kit.Tip(candidate.HireRefusal);
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(y);
                if (Kit.Button("Hire as lab tech", Kit.Tone.Secondary, height: Kit.ControlH, enabled: !blocked))
                    _uiState.GameClient?.SubmitCommandAsync(new HireCandidateCommand(hireAt, candidate.Id, HireRole.LabTechnician));
                Kit.Tip(candidate.HireRefusal);
                ImGui.PopID();
            }
            Kit.EndCard();
        }

        private static string OfficerLine(CommanderSnapshot officer)
        {
            string rank = string.IsNullOrEmpty(officer.RankName) ? "Rank " + officer.Rank : officer.RankName;
            return rank + " " + officer.Name;
        }

        /// <summary>Null when the button may order the course. The sentence matches the server refusal.</summary>
        private static string? CommandCourseRefusal(CommanderSnapshot officer, int mean, HashSet<int> enrolled)
        {
            if (officer.IsAssigned)
                return "This officer is assigned.";
            if (enrolled.Contains(officer.Id))
                return "This officer is already on a course.";
            if (officer.ExperienceCap < mean)
                return null;
            if (officer.Rank < 4)
                return officer.Experience >= 8 ? null : "Experience " + officer.Experience + ". This course needs 8.";
            if (officer.Rank <= 5)
                return officer.Experience >= 16 ? null : "Experience " + officer.Experience + ". This course needs 16.";
            return "Rank is already 6. This course cannot raise it further.";
        }

        private static string CommandCourseLabel(CommanderSnapshot officer, int mean)
        {
            if (officer.ExperienceCap < mean)
                return "Raise cap to " + mean;
            if (officer.Rank < 4)
                return "Promote to rank 4";
            return "Promote to rank 6";
        }
    }
}

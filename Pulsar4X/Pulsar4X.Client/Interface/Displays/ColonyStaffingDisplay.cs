using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A colony's crew and training: its crew pool, recruitment, naval academy (class, command and crew courses) and crew market.
    /// </summary>
    public class ColonyStaffingDisplay
    {
        private readonly GlobalUIState _uiState;
        private readonly Dictionary<int, int> _academyRecruits = new();
        private readonly Dictionary<int, int> _academyCrewCount = new();
        private readonly Dictionary<int, int> _academyOfficer = new();
        private readonly Dictionary<int, int> _dischargeCounts = new();

        public ColonyStaffingDisplay(GlobalUIState uiState)
        {
            _uiState = uiState;
        }

        public void Display(EntitySnapshot colony)
        {
            if (colony.GetView<ColonyView>() is { } colonyView && ImGui.CollapsingHeader("Crew pool", ImGuiTreeNodeFlags.DefaultOpen))
                DisplayCrewPool(colony.Id, colonyView);

            if (ImGui.CollapsingHeader("Recruitment", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (colony.GetView<RecruitmentView>() is { } recruitment)
                    DisplayRecruitment(colony.Id, recruitment);
                else
                    ImGui.TextDisabled("Recruitment is not available at this colony.");
            }

            if (ImGui.CollapsingHeader("Naval Academy", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (colony.GetView<NavalAcademyView>() is { } academy)
                    DisplayNavalAcademy(colony.Id, academy);
                else
                    ImGui.TextDisabled("This colony has no naval academy.");
            }

            if (ImGui.CollapsingHeader("Crew market", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (colony.GetView<CrewMarketView>() is { } crewMarket)
                    ColonyCrewMarketDisplay.Display(colony.Id, crewMarket, _uiState);
                else
                    ImGui.TextDisabled("No crew market at this colony.");
            }
        }

        /// <summary>"3,000 a month" (the month's wage); falls back to "100 a day" from an older server.</summary>
        public static string CandidateWageText(CandidateView candidate)
            => candidate.WagePerMonth > 0
                ? candidate.WagePerMonth.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " a month"
                : candidate.Wage.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " a day";

        private void DisplayRecruitment(int colonyId, RecruitmentView view)
        {
            if (view.Candidates.Count == 0)
                PlainText.Disabled(view.EmptyReason ?? "No candidates right now.");
            foreach (var candidate in view.Candidates)
                DisplayCandidate(colonyId, candidate);

            // Candidates of other factions, after our own: hired from the colony that holds them, for a fee.
            var foreign = view.FactionCandidates.Where(c => c.Foreign).ToList();
            if (foreign.Count == 0)
                return;
            ImGui.SeparatorText("From other factions");
            foreach (var candidate in foreign)
                DisplayCandidate(candidate.ColonyId, candidate);
        }

        private void DisplayCandidate(int colonyId, CandidateView candidate)
        {
            PortraitRenderer.For(_uiState).DrawCandidate(candidate, PortraitRenderer.SmallSize);
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextUnformatted(candidate.Name + ", age " + candidate.Age);
            ImGui.TextUnformatted("Lab: " + candidate.LabCategory + ", up to " + candidate.MaxLabs + " labs. Wage " + CandidateWageText(candidate) + ".");
            if (candidate.Foreign)
                ImGui.TextUnformatted(ColonyStaffingUi.ForeignText(candidate) + " At " + candidate.Location + ".");
            bool blocked = candidate.HireRefusal.Length > 0;
            if (blocked)
                ImGui.BeginDisabled();
            if (ImGui.Button("Hire as administrator###recruit-admin-" + candidate.Id))
                _uiState.GameClient?.SubmitCommandAsync(
                    new HireCandidateCommand(colonyId, candidate.Id, HireRole.Administrator));
            if (blocked)
                ImGui.EndDisabled();
            if (blocked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(candidate.HireRefusal);
            ImGui.SameLine();
            if (blocked)
                ImGui.BeginDisabled();
            if (ImGui.Button("Hire as lab technician###recruit-lab-" + candidate.Id))
                _uiState.GameClient?.SubmitCommandAsync(
                    new HireCandidateCommand(colonyId, candidate.Id, HireRole.LabTechnician));
            if (blocked)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                if (blocked)
                    PlainText.Tooltip(candidate.HireRefusal);
                else if (candidate.Foreign)
                    PlainText.Tooltip("Lives at one of our colonies with an empty lab, else at our largest colony.");
            }
            ImGui.EndGroup();
            ImGui.Separator();
        }

        /// <summary>Trained crew waiting at this colony: a stacked bar by species, then one row per species.</summary>
        private void DisplayCrewPool(int colonyId, ColonyView colonyView)
        {
            ImGui.TextUnformatted(colonyView.CrewPool.ToString("N0") + " trained crew");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Academy crew courses graduate into this pool. Launches here draw crew from it,\nand ships scrapped here return theirs.");
            if (colonyView.CrewPool <= 0 || colonyView.CrewPoolBySpecies.Count == 0)
            {
                ImGui.TextDisabled("Train crew at a naval academy.");
                return;
            }
            PowerBars.StackedBar("##crewPoolBar", CrewBars.PoolSegments(colonyView.CrewPoolBySpecies), colonyView.CrewPool, 12f);
            CrewBars.CompactRows("##crewPoolRows", CrewBars.PoolRows(colonyView.CrewPoolBySpecies));

            const string tip = "Discharged crew return to this colony's population and stop costing daily crew wages.";
            if (!_dischargeCounts.TryGetValue(colonyId, out int count))
                count = 1;
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Styles.DescriptiveColor, "Discharge idle crew");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(120f);
            ImGui.InputInt("##crewPoolDischargeCount", ref count);
            if (count < 1)
                count = 1;
            if (count > colonyView.CrewPool)
                count = (int)Math.Min(colonyView.CrewPool, int.MaxValue);
            _dischargeCounts[colonyId] = count;
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(tip);
            ImGui.SameLine();
            if (ImGui.Button("Discharge##crewPoolDischarge"))
                _uiState.GameClient?.SubmitCommandAsync(new DischargeCrewCommand(colonyId, count));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(tip);
            ImGui.SameLine();
            if (ImGui.Button("Discharge all##crewPoolDischargeAll"))
                _uiState.GameClient?.SubmitCommandAsync(new DischargeCrewCommand(colonyId, -1));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip("Discharge every idle crew in this colony's pool. " + tip);
        }

        private void DisplayNavalAcademy(int colonyId, NavalAcademyView academy)
        {
            ImGui.TextUnformatted("The colony has " + Stringify.Quantity(academy.Population) + " people.");

            var enrolled = new HashSet<int>();
            foreach (var row in academy.Academies)
            {
                foreach (var cohort in row.Cohorts)
                {
                    if (cohort.Course == AcademyCourseKind.Command && cohort.OfficerId >= 0)
                        enrolled.Add(cohort.OfficerId);
                }
            }

            var galaxy = _uiState.GameClient?.Galaxy;
            if (academy.Academies.Count == 0)
            {
                ImGui.Separator();
                CrewBars.Warning(CrewActions.NoAcademies);
                return;
            }
            for (int i = 0; i < academy.Academies.Count; i++)
                DisplayAcademy(colonyId, academy, academy.Academies[i], i, galaxy, enrolled);
        }

        private void DisplayAcademy(int colonyId, NavalAcademyView academy, NavalAcademyClassView row, int index, IClientGalaxy? galaxy, HashSet<int> enrolled)
        {
            ImGui.Separator();
            ImGui.TextUnformatted("Academy " + (index + 1));
            ImGui.SameLine();
            PlainText.Colored(Styles.DescriptiveColor,
                row.SeatsInUse + " of " + row.ClassSize + " seats in use. "
                + row.TrainingPeriodMonths + " months. Mean cap " + row.MeanCap + ".");

            foreach (var cohort in row.Cohorts)
            {
                string date = DateDisplay.FormatDate(cohort.Graduation);
                if (cohort.Course == AcademyCourseKind.Crew)
                    continue; // Listed under the crew course below.
                if (cohort.Course == AcademyCourseKind.Class)
                {
                    string word = cohort.Count == 1 ? "recruit" : "recruits";
                    ImGui.TextUnformatted(cohort.Count + " " + word + ". Finishes " + date + ".");
                }
                else
                {
                    string who = "An officer";
                    var person = galaxy?.Commanders.FirstOrDefault(officer => officer.Id == cohort.OfficerId);
                    if (person != null)
                        who = OfficerLine(person);
                    ImGui.TextUnformatted("Command course for " + who + ". Finishes " + date + ".");
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel###cancel-" + row.ComponentId + "-" + cohort.CohortId))
                    _uiState.GameClient?.SubmitCommandAsync(
                        new CancelAcademyCourseCommand(colonyId, row.ComponentId, cohort.CohortId));
            }

            int free = row.ClassSize - row.SeatsInUse;
            if (free < 0)
                free = 0;
            int max = academy.PeoplePerEnsign <= 0
                ? 0
                : (int)Math.Min((long)free, academy.Population / academy.PeoplePerEnsign);

            if (!_academyRecruits.TryGetValue(row.ComponentId, out int recruits))
                recruits = max >= 1 ? 1 : 0;
            if (recruits > max)
                recruits = max;
            if (recruits < 0)
                recruits = 0;

            if (!_academyOfficer.TryGetValue(row.ComponentId, out int selected))
                selected = -1;
            var ready = new List<CommanderSnapshot>();
            if (galaxy != null)
            {
                foreach (var officer in galaxy.Commanders)
                {
                    if (officer.Kind != CommanderKind.Navy)
                        continue;
                    if (CommandCourseRefusal(officer, row.MeanCap, enrolled) != null)
                        continue;
                    ready.Add(officer);
                }
            }
            if (selected >= 0 && ready.All(officer => officer.Id != selected))
                selected = -1;

            ImGui.SeparatorText("Officer training");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A class of recruits graduates as ensigns; a command course raises one officer's cap.\nPick recruits or an officer, then press Run class / Run command course.");
            if (max == 0)
                ImGui.BeginDisabled();
            if (DotSlider.SliderInt("Recruits###recruits-" + row.ComponentId, ref recruits, 0, Math.Max(max, 0)) && recruits > 0)
                selected = -1;
            if (max == 0)
            {
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    string why = free <= 0
                        ? "This academy has no free seats."
                        : "The colony has " + Stringify.Quantity(academy.Population) + " people. A recruit needs " + Stringify.Quantity(academy.PeoplePerEnsign) + ".";
                    PlainText.Tooltip(why);
                }
            }

            long need = (long)recruits * academy.PeoplePerEnsign;
            PlainText.Colored(Styles.DescriptiveColor,
                "Uses " + Stringify.Quantity(academy.PeoplePerEnsign) + " people per recruit. This run needs " + Stringify.Quantity(need) + ".");

            if (ready.Count == 0)
                ImGui.TextColored(Styles.DescriptiveColor, "No officers are ready for a command course.");
            foreach (var officer in ready)
            {
                bool isSelected = selected == officer.Id;
                string label = OfficerLine(officer) + ". " + CommandCourseLabel(officer, row.MeanCap)
                    + "###officer-" + row.ComponentId + "-" + officer.Id;
                if (ImGui.Selectable(label, isSelected))
                {
                    if (isSelected)
                        selected = -1;
                    else
                    {
                        selected = officer.Id;
                        recruits = 0;
                    }
                }
            }

            bool command = selected >= 0 && recruits == 0;
            // Always shown as an ordinary auto-sized button (not full width, so it no longer reads as a header);
            // disabled with the reason inline and on hover when it can't run (item 10).
            string? runRefusal = CrewActions.RunCourseRefusal(free, recruits, command, row.FundsReason, academy.Population, academy.PeoplePerEnsign);
            string caption = command ? "Run command course" : "Run class (" + recruits.ToString("N0") + " recruits)";
            string runTip = command
                ? "Start a command course for the picked officer."
                : "Enrol " + recruits.ToString("N0") + " recruits. They graduate as ensigns in " + row.TrainingPeriodMonths + " months.";
            if (CrewBars.GatedButton(caption + "###run-" + row.ComponentId, runRefusal, runTip))
            {
                if (command)
                    _uiState.GameClient?.SubmitCommandAsync(
                        new AcademyCommandCourseCommand(colonyId, row.ComponentId, selected));
                else
                    _uiState.GameClient?.SubmitCommandAsync(
                        new TrainAcademyClassCommand(colonyId, row.ComponentId, recruits));
            }
            if (runRefusal != null)
                CrewBars.Warning(runRefusal);

            ImGui.Spacing();
            ImGui.SeparatorText("Crew training");
            DisplayCrewCourse(colonyId, row, academy.Population);

            _academyRecruits[row.ComponentId] = recruits;
            _academyOfficer[row.ComponentId] = selected;
        }

        /// <summary>
        /// The crew (ratings) course of one academy: a seats row in the Power tab look, the running crew cohorts
        /// with Cancel (the shared cancel command takes any cohort), then a trainee count (free crew seats by default)
        /// and Train crew, which sends TrainAcademyCrewCommand. Both are disabled with the reason when no course fits.
        /// </summary>
        private void DisplayCrewCourse(int colonyId, NavalAcademyClassView row, long population)
        {
            PowerBars.Rows("##crewCourse-" + row.ComponentId, new[] { CrewBars.CourseRow(row) }, 56f);

            foreach (var cohort in row.Cohorts)
            {
                if (cohort.Course != AcademyCourseKind.Crew)
                    continue;
                // Button first so the buttons line up whatever the counts and dates.
                if (ImGui.SmallButton("Cancel###cancel-crew-" + row.ComponentId + "-" + cohort.CohortId))
                    _uiState.GameClient?.SubmitCommandAsync(
                        new CancelAcademyCourseCommand(colonyId, row.ComponentId, cohort.CohortId));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Stop this course. The trainees go back to the colony.");
                ImGui.SameLine();
                ImGui.TextUnformatted(cohort.Count.ToString("N0") + " crew in training, graduating " + DateDisplay.FormatDate(cohort.Graduation) + " into the pool.");
            }

            if (row.FundsReason.Length > 0)
                CrewBars.Warning(row.FundsReason);
            else if (row.CrewCourseReason.Length > 0)
                CrewBars.Warning(row.CrewCourseReason);

            string? refusal = CrewActions.TrainRefusal(row, population);
            int max = refusal == null ? CrewActions.TrainMax(row, population) : 0;
            if (max <= 0)
                refusal ??= "This academy has no free crew seats.";
            int count = CrewActions.ClampTrain(_academyCrewCount.TryGetValue(row.ComponentId, out int kept) ? kept : null, max);

            if (refusal != null)
                ImGui.BeginDisabled();
            ImGui.SetNextItemWidth(Math.Min(110f, ImGui.GetContentRegionAvail().X * 0.35f));
            if (ImGui.InputInt("###train-crew-count-" + row.ComponentId, ref count, 1, 10) && refusal == null)
            {
                count = CrewActions.ClampTrain(count, max);
                _academyCrewCount[row.ComponentId] = count;
            }
            if (refusal != null)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(refusal ?? "Trainees, 1 to " + max.ToString("N0") + ". One colonist per seat.");
            ImGui.SameLine();
            string tip = "Enrol " + count.ToString("N0") + " colonists. They graduate into the crew pool in "
                + row.CrewCourseLengthMonths.ToString("N0") + " months.";
            if (CrewBars.GatedButton("Train crew###train-crew-" + row.ComponentId, refusal, tip))
            {
                _uiState.GameClient?.SubmitCommandAsync(new TrainAcademyCrewCommand(colonyId, row.ComponentId, count));
                _academyCrewCount.Remove(row.ComponentId);
            }
            // The funds / course reasons are already shown above; any other refusal goes inline too.
            if (refusal != null && row.FundsReason.Length == 0 && row.CrewCourseReason.Length == 0)
                CrewBars.Warning(refusal);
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
                return "Raise the experience cap to " + mean + ".";
            if (officer.Rank < 4)
                return "Promote to rank 4.";
            return "Promote to rank 6.";
        }
    }
}

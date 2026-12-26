using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public partial class PeoplePanel
    {
        enum Who { All, Free, Navy, Scientist, Civilian }

        Who _who = Who.All;
        int? _personId;
        string _rosterSearch = "";

        // ---- Roster --------------------------------------------------------------------------------------------------

        private void RosterPage(IClientGalaxy galaxy)
        {
            var people = galaxy.Commanders;
            if (people.Count == 0)
            {
                if (Kit.Empty("roster-none", Kit.Glyph.Person, "Nobody in your service yet",
                        "Hire a candidate at a colony: they arrive with the population updates.", "Open Crew & training"))
                    _section = Section.Crew;
                FreeAgentsCard(galaxy);
                return;
            }

            // Filter chips, and Recruit on the right.
            int Count(Who who) => people.Count(p => Matches(p, who));
            var whos = new[] { (Who.All, "All"), (Who.Free, "Free"), (Who.Navy, "Officers"), (Who.Scientist, "Scientists"), (Who.Civilian, "Civilians") };
            bool first = true;
            foreach (var (who, label) in whos)
            {
                int n = Count(who);
                if (n == 0 && who != Who.All) continue;
                if (!first) ImGui.SameLine(0, 6);
                first = false;
                if (Kit.Chip($"{label}##who-{who}", _who == who, n, who == Who.Free && n > 0 ? Kit.Accent : null))
                    _who = who;
            }
            // Search by name or post, then Recruit, on the right.
            float recruitW = Kit.Measure("Recruit", Kit.BodyPx).X + Kit.BodyPx + 32;
            const float searchW = 220f;
            Kit.RightAlign(searchW + 8 + recruitW);
            ImGui.SetNextItemWidth(searchW);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 6));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.InputTextWithHint("##roster-search", "Search names or posts", ref _rosterSearch, 64);
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
            ImGui.SameLine(0, 8);
            if (Kit.Button("Recruit##roster-recruit", Kit.Tone.Secondary, Kit.Glyph.Plus))
                _section = Section.Crew;
            Kit.Tip("Hire candidates at a colony, under Crew & training.");

            string search = _rosterSearch.Trim();
            var shown = people.Where(p => Matches(p, _who)).ToList();
            if (shown.Count == 0)
            {
                _who = Who.All;
                shown = people.ToList();
            }
            if (search.Length > 0)
                shown = shown.Where(p => p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                         || (p.AssignmentName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToList();
            if (shown.Count == 0)
            {
                Kit.Small("Nobody matches. Clear the search or pick All.", Kit.Faint);
                return;
            }
            var selected = shown.FirstOrDefault(p => p.Id == _personId) ?? shown[0];
            _personId = selected.Id;
            DateTime now = galaxy.Time.GameDateTime;

            // The list keeps a fixed height and scrolls: beside the card on a wide window, above it on a narrow one.
            float avail = ImGui.GetContentRegionAvail().X;
            bool side = avail >= 900;
            if (side)
            {
                float listW = avail * 0.56f;
                float listH = MathF.Max(320f, ImGui.GetContentRegionAvail().Y - 40);
                ImGui.BeginGroup();
                PeopleCard(shown, now, listW, listH);
                ImGui.EndGroup();
                ImGui.SameLine(0, 10);
                ImGui.BeginGroup();
                PersonCard(selected, now);
                ImGui.EndGroup();
            }
            else
            {
                PeopleCard(shown, now, 0, 320f);
                PersonCard(selected, now);
            }
            FreeAgentsCard(galaxy);
        }

        int? _confirmDismissId;

        /// <summary>Dismiss the chosen person, with a second click to confirm.</summary>
        private void DismissControls(CommanderSnapshot person)
        {
            var client = _uiState.GameClient;
            if (client == null)
                return;
            ImGui.Dummy(new Vector2(0, 6));
            if (_confirmDismissId == person.Id)
            {
                if (Kit.Button($"Confirm dismissal##dismiss-yes-{person.Id}", Kit.Tone.Danger, Kit.Glyph.Check))
                {
                    _notice.Watch(0, client.SubmitCommandAsync(new DismissCommanderCommand(person.Id)));
                    _confirmDismissId = null;
                    _personId = null;
                }
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Keep##dismiss-no-{person.Id}", Kit.Tone.Ghost))
                    _confirmDismissId = null;
                Kit.Small($"{person.Name} leaves every post and your service, and waits two years as a free agent for a new employer.", Kit.Muted);
            }
            else if (Kit.Button($"Dismiss##dismiss-{person.Id}", Kit.Tone.Ghost))
            {
                _confirmDismissId = person.Id;
            }
            if (_confirmDismissId != person.Id)
                Kit.Tip("Dismiss this person. They vacate their post and can be hired by you or a friendly faction later.");
        }

        /// <summary>Dismissed named leaders waiting for an employer, with a Hire button for each.</summary>
        private void FreeAgentsCard(IClientGalaxy galaxy)
        {
            var agents = galaxy.FreeAgents;
            if (agents.Count == 0)
                return;
            ImGui.Dummy(new Vector2(0, 8));
            if (!Kit.BeginCard("roster-free-agents", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label($"Free agents ({agents.Count})", Kit.Text, Kit.BodyPx + 1);
            Kit.Small("Dismissed leaders looking for a new employer. Hiring one brings them into your service, free to seat.", Kit.Muted);
            var client = _uiState.GameClient;
            DateTime now = galaxy.Time.GameDateTime;
            foreach (var agent in agents)
            {
                ImGui.PushID(agent.Id);
                ImGui.Dummy(new Vector2(0, 4));
                PortraitRenderer.For(_uiState).DrawPerson(agent.Person, 36);
                ImGui.SameLine(0, 10);
                ImGui.BeginGroup();
                Kit.Label(agent.Name, Kit.Text);
                string from = string.IsNullOrEmpty(agent.FormerFactionName) ? "" : $" · left {agent.FormerFactionName}";
                Kit.Small($"{agent.RankName ?? $"Rank {agent.Rank}"}" + $" · {KindWord(agent.Kind)}{from} · available until {DateDisplay.FormatDate(agent.AvailableUntil)}", Kit.Muted);
                ImGui.EndGroup();
                if (client != null)
                {
                    Kit.RightAlign(Kit.Measure("Hire", Kit.BodyPx).X + 32);
                    if (Kit.Button("Hire##hire-free-agent", Kit.Tone.Primary, Kit.Glyph.Plus))
                        _notice.Watch(0, client.SubmitCommandAsync(new HireFreeAgentCommand(client.Session.FactionId, agent.Id)));
                }
                ImGui.PopID();
            }
            Kit.EndCard();
        }

        static bool Matches(CommanderSnapshot person, Who who) => who switch
        {
            Who.Free => !person.IsAssigned,
            Who.Navy => person.Kind is CommanderKind.Navy or CommanderKind.Ground,
            Who.Scientist => person.Kind == CommanderKind.Scientist,
            Who.Civilian => person.Kind == CommanderKind.Civilian,
            _ => true,
        };

        static string KindWord(CommanderKind kind) => kind switch
        {
            CommanderKind.Navy => "Officer",
            CommanderKind.Ground => "Ground officer",
            CommanderKind.Scientist => "Scientist",
            _ => "Civilian",
        };

        private void PeopleCard(List<CommanderSnapshot> people, DateTime now, float width, float height)
        {
            if (!Kit.BeginCard("roster-list", width: width, padding: 10))
            {
                Kit.EndCard();
                return;
            }
            const float rowH = 52f;
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 0));
            if (ImGui.BeginTable("##roster", 3, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoBordersInBody
                    | ImGuiTableFlags.ScrollY, new Vector2(0, height)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Person", ImGuiTableColumnFlags.None, 0.48f);
                ImGui.TableSetupColumn("Post", ImGuiTableColumnFlags.None, 0.36f);
                ImGui.TableSetupColumn("Service", ImGuiTableColumnFlags.None, 0.16f);
                ImGui.TableNextRow(ImGuiTableRowFlags.None, 26);
                HeadCell("PERSON");
                HeadCell("POST");
                HeadCell("SERVICE", right: true);
                foreach (var person in people)
                {
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
                    ImGui.TableSetColumnIndex(0);
                    var cell = ImGui.GetCursorScreenPos();
                    bool on = person.Id == _personId;
                    ImGui.PushStyleColor(ImGuiCol.Header, Kit.Alpha(Kit.Accent, 0.14f));
                    ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Kit.SurfaceHover);
                    ImGui.PushStyleColor(ImGuiCol.HeaderActive, Kit.Line);
                    if (ImGui.Selectable($"##person-{person.Id}", on, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap, new Vector2(0, rowH)))
                        _personId = person.Id;
                    ImGui.PopStyleColor(3);
                    ImGui.SetCursorScreenPos(cell + new Vector2(0, 6));
                    ImGui.SetNextItemAllowOverlap();
                    PortraitRenderer.For(_uiState).DrawPerson(person, 40);
                    Kit.TextFit(cell + new Vector2(50, 9), person.Name, ImGui.GetContentRegionAvail().X - 50, Kit.Text, Kit.BodyPx);
                    Kit.TextFit(cell + new Vector2(50, 28), $"{person.RankName ?? $"Rank {person.Rank}"} · {KindWord(person.Kind)}",
                        ImGui.GetContentRegionAvail().X - 50, Kit.Muted, Kit.SmallPx);

                    ImGui.TableNextColumn();
                    var p = ImGui.GetCursorScreenPos();
                    if (person.AssignmentName != null)
                        Kit.TextFit(p + new Vector2(0, 17), person.AssignmentName, ImGui.GetContentRegionAvail().X, Kit.Muted, Kit.SmallPx + 1);
                    else
                        Kit.TextAt(p + new Vector2(0, 17), "Free to seat", Kit.Accent, Kit.SmallPx + 1);

                    ImGui.TableNextColumn();
                    p = ImGui.GetCursorScreenPos();
                    string years = CommanderWindow.YearsText(person.CommissionedOn, now);
                    string text = years == "-" ? "—" : $"{years} yrs";
                    float tw = Kit.Measure(text, Kit.SmallPx + 1).X;
                    Kit.TextAt(p + new Vector2(ImGui.GetContentRegionAvail().X - tw, 17), text, Kit.Muted, Kit.SmallPx + 1);
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
            Kit.EndCard();
        }

        /// <summary>The chosen person: portrait, name, rank and post, then experience, skills and bonuses.</summary>
        private void PersonCard(CommanderSnapshot person, DateTime now)
        {
            if (!Kit.BeginCard("roster-person", person.IsAssigned ? null : Kit.Accent, padding: 18))
            {
                Kit.EndCard();
                return;
            }
            PortraitRenderer.For(_uiState).DrawPerson(person, 88);
            ImGui.SameLine(0, 16);
            ImGui.BeginGroup();
            Kit.Title(person.Name, Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"{person.RankName ?? $"Rank {person.Rank}"} · {KindWord(person.Kind)}");
            if (person.AssignmentName != null)
                Kit.Pill(person.AssignmentName, Kit.Muted, glyph: Kit.Glyph.Flag);
            else
                Kit.Pill("Free to seat", Kit.Accent, glyph: Kit.Glyph.Check);
            ImGui.EndGroup();

            // Experience, service, time in rank.
            float avail = ImGui.GetContentRegionAvail().X;
            float tw = (avail - 20) / 3f;
            Kit.StatTile("person-xp", "Experience", $"{person.Experience}", person.ExperienceCap > 0 ? $"of {person.ExperienceCap}, the cap" : "no cap",
                Kit.Accent, Kit.Glyph.Up, tw);
            ImGui.SameLine(0, 10);
            string service = CommanderWindow.YearsText(person.CommissionedOn, now);
            Kit.StatTile("person-service", "Service", service == "-" ? "—" : $"{service} yrs",
                person.CommissionedOn == default ? "not recorded" : $"since {DateDisplay.FormatDate(person.CommissionedOn)}", Kit.Faint, Kit.Glyph.Clock, tw);
            ImGui.SameLine(0, 10);
            string rank = CommanderWindow.YearsText(person.RankedOn, now);
            Kit.StatTile("person-rank", "In rank", rank == "-" ? "—" : $"{rank} yrs",
                person.RankedOn == default ? "not recorded" : $"since {DateDisplay.FormatDate(person.RankedOn)}", Kit.Faint, Kit.Glyph.Top, tw);

            // Domains: points towards the cap, as bars.
            if (person.Domains.Count > 0)
            {
                Kit.Eyebrow("Skill domains");
                foreach (var domain in person.Domains)
                {
                    Kit.Label(domain.Name, Kit.Text);
                    ImGui.SameLine(0, 8);
                    Kit.Small($"{domain.Points} of {domain.Cap} · quality {domain.Quality.ToString("0.00", CultureInfo.CurrentCulture)}", Kit.Faint);
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                    Kit.Bar(domain.Cap > 0 ? (float)domain.Points / domain.Cap : 0, domain.Points > 0 ? Kit.Accent : Kit.Faint, -1, 5);
                    if (!string.IsNullOrEmpty(domain.Line))
                        Kit.Tip(domain.Line);
                }
            }
            if (person.Doctrine.Count > 0)
            {
                Kit.Eyebrow("Doctrine");
                foreach (var axis in person.Doctrine)
                {
                    Kit.Label(axis.Axis, Kit.Text);
                    ImGui.SameLine(0, 8);
                    Kit.Small(axis.Label, Kit.Accent);
                    Kit.Tip(axis.Line);
                }
            }
            if (person.Skills.Count > 0)
            {
                Kit.Eyebrow("Skills");
                foreach (var skill in person.Skills)
                {
                    Kit.Icon(Kit.Glyph.Check, Kit.Success, 12);
                    ImGui.SameLine(0, 8);
                    Kit.Label(skill.Name, Kit.Text);
                    if (!string.IsNullOrEmpty(skill.Line))
                    {
                        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
                        ImGui.Indent(20);
                        Kit.Wrapped(skill.Line, Kit.Muted, Kit.SmallPx);
                        ImGui.Unindent(20);
                    }
                }
            }
            if (person.Bonuses.Count > 0)
            {
                Kit.Eyebrow("Bonuses");
                foreach (var bonus in person.Bonuses)
                {
                    string value = bonus.IsPercentage ? $"{bonus.Value * 100:+0.#;-0.#}%" : $"{bonus.Value:+0.#;-0.#}";
                    Kit.Label(value, bonus.Value >= 0 ? Kit.Success : Kit.Danger);
                    ImGui.SameLine(0, 8);
                    Kit.Label(bonus.Name + (string.IsNullOrEmpty(bonus.FilterName) ? "" : $" ({bonus.FilterName})"), Kit.Text);
                }
            }
            if (person.Domains.Count == 0 && person.Skills.Count == 0 && person.Bonuses.Count == 0)
                Kit.Small("No skills or bonuses yet. Experience comes with the work of a post.", Kit.Faint);
            DismissControls(person);
            Kit.EndCard();
        }

        // ---- Colonies: shared chips --------------------------------------------------------------------------------

        /// <summary>The colony switcher; <paramref name="mark"/> says what a colony's badge shows. Returns the chosen colony.</summary>
        private static (string SystemId, EntitySnapshot Entity) ColonyChips(IClientGalaxy galaxy, List<(string SystemId, EntitySnapshot Entity)> colonies,
            ref int? chosenId, Func<EntitySnapshot, (Vector4? Colour, int Count, string? Note, bool Info)> mark, string id)
        {
            var current = chosenId;
            var chosen = colonies.FirstOrDefault(c => c.Entity.Id == current);
            if (chosen.Entity == null)
                chosen = colonies[0];
            chosenId = chosen.Entity.Id;
            bool manySystems = colonies.Select(c => c.SystemId).Distinct().Count() > 1;
            var options = colonies.Select(c =>
            {
                var (colour, count, note, info) = mark(c.Entity);
                string systemName = galaxy.KnownSystems.FirstOrDefault(k => k.SystemId == c.SystemId)?.Name ?? "";
                return new PlaceOption(c.Entity.Id, NameOf(c.Entity), "Colonies",
                    PlaceSwitcher.Where(galaxy, c.SystemId, c.Entity, systemName, manySystems), count, colour, note, Kit.Glyph.Globe, info);
            }).ToList();
            if (PlaceSwitcher.Draw(id, options, chosen.Entity.Id, out int picked, "colony", "colonies", $"{id}-place"))
            {
                chosenId = picked;
                chosen = colonies.First(c => c.Entity.Id == picked);
            }
            ImGui.Dummy(new Vector2(0, 2));
            return chosen;
        }

        // ---- Workforce -------------------------------------------------------------------------------------------

        private void WorkforcePage(IClientGalaxy galaxy)
        {
            var colonies = Owned(galaxy, e => e.Kind == BodyKind.Colony && e.GetView<WorkforceView>() != null).ToList();
            if (colonies.Count == 0)
            {
                Kit.Empty("workforce-none", Kit.Glyph.Layers, "No colony has a workforce yet",
                    "A colony with facilities that need staff shows its jobs, wages, food and water here.");
                return;
            }
            var chosen = ColonyChips(galaxy, colonies, ref _workforceColonyId, e =>
            {
                var w = e.GetView<WorkforceView>()!;
                var n = e.GetView<ColonyNeedsView>();
                var problems = new List<string>();
                if (w.Required > w.Employed + w.Commuters)
                    problems.Add("short of workers");
                if (n is { FoodShort: true })
                    problems.Add("short of food");
                if (n is { WaterShort: true })
                    problems.Add("short of water");
                return problems.Count == 0 ? (null, 0, null, false)
                    : (Kit.Warning, 0, char.ToUpper(problems[0][0]) + string.Join(", ", problems)[1..], false);
            }, "wf");
            var colony = chosen.Entity;
            var work = colony.GetView<WorkforceView>()!;
            var needs = colony.GetView<ColonyNeedsView>();

            // The colony's figures, in words.
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;
            long staffed = work.Employed + work.Commuters;
            bool shortStaff = work.Required > staffed;
            Kit.StatTile("wf-staffed", "Staffed", work.Required > 0 ? $"{Math.Min(1, (double)staffed / work.Required) * 100:0}%" : "no jobs",
                work.Required > 0 ? $"{Num(staffed)} at work of {Num(work.Required)}" + (work.Commuters > 0 ? $", {Num(work.Commuters)} commuting" : "") : "nothing here needs staff",
                shortStaff ? Kit.Warning : work.Required > 0 ? Kit.Success : Kit.Faint, Kit.Glyph.Layers, width);
            Kit.Tip("Facilities short of staff run slower. Raise the wage below to draw more people in.");
            ImGui.SameLine(0, 10);
            Kit.StatTile("wf-civilians", "Civilians", Num(work.Civilians), work.StaffWagesPerMonth > 0
                    ? $"wages {Stringify.Money(work.StaffWagesPerMonth, 0, CultureInfo.CurrentCulture)} a month" : "no wages paid",
                Kit.Faint, Kit.Glyph.Person, width);
            if (columns == 4) ImGui.SameLine(0, 10);
            SupplyTile("wf-food", "Food", needs?.FoodDaysOfStock, needs?.FoodShort == true, needs?.FoodPerDay ?? 0, width);
            ImGui.SameLine(0, 10);
            SupplyTile("wf-water", "Water", needs?.WaterDaysOfStock, needs?.WaterShort == true, needs?.WaterPerDay ?? 0, width);

            if (needs != null && (needs.FoodShort || needs.WaterShort || needs.ShortageState != "Supplied"))
                if (Kit.Callout("wf-shortage", Kit.Glyph.Warning, Kit.Danger, $"{NameOf(colony)} is {needs.ShortageState.ToLowerInvariant()}",
                    $"Short of {(needs.FoodShort && needs.WaterShort ? "food and water" : needs.FoodShort ? "food" : "water")}: the colony does not grow, "
                    + $"and the longer it lasts the more people leave or die ({Num(needs.LeftTotal)} left and {Num(needs.DeathsTotal)} died so far). "
                    + "Make or buy more in Stock & Logistics.", "Open Stock & Logistics"))
                    StockPanel.GetInstance().Open(colony.Id);
            if (needs != null)
            {
                Kit.Small($"Satisfaction {needs.Satisfaction:0} of 100, heading for {needs.SatisfactionTarget:0}.", Kit.Muted);
            }

            if (Kit.BeginCard("wf-detail", padding: 14))
            {
                Kit.Label($"Jobs and wages at {NameOf(colony)}", Kit.Text, Kit.BodyPx + 1);
                var system = galaxy.GetSystem(chosen.SystemId);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4));
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
                ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
                ColonyWorkforceDisplay.Display(colony.Id, work, _uiState, needs, system?.DateTime, colony.GetView<MigrationView>());
                ImGui.PopStyleColor();
                ImGui.PopStyleVar(2);
            }
            Kit.EndCard();
        }

        static void SupplyTile(string id, string what, double? days, bool shortNow, double perDay, float width)
        {
            // No days of stock and nothing drawn from store: the world supplies it itself.
            bool own = days is null && perDay <= 0 && !shortNow;
            string value = own ? "Self-supplied" : days is { } d ? (d >= 9999 ? "Plenty" : $"{d:0} days") : "—";
            string note = shortNow ? $"short now: {perDay:N0} a day is not met"
                : own ? $"the world provides its people's {what.ToLowerInvariant()}" : perDay > 0 ? $"in store, using {perDay:N0} a day" : "nobody needs it here";
            Vector4 colour = shortNow ? Kit.Danger : days is { } dd && dd < 30 ? Kit.Warning : Kit.Success;
            Kit.StatTile(id, what, shortNow ? "Short" : value, note, colour, Kit.Glyph.Clock, width);
            Kit.Tip($"{what} in store at the colony, in days at today's use.");
        }

        // ---- Crew & training ------------------------------------------------------------------------------------

        private void CrewPage(IClientGalaxy galaxy)
        {
            var colonies = Owned(galaxy, e => e.Kind == BodyKind.Colony).ToList();
            if (colonies.Count == 0)
            {
                Kit.Empty("crew-none", Kit.Glyph.Rocket, "No colonies yet", "A colony trains crew and officers and offers candidates to hire.");
                return;
            }
            var chosen = ColonyChips(galaxy, colonies, ref _crewColonyId, e =>
            {
                int candidates = e.GetView<RecruitmentView>()?.Candidates.Count ?? 0;
                return candidates > 0 ? (Kit.Accent, candidates, $"{candidates} candidate{(candidates == 1 ? "" : "s")} to hire", true) : (null, 0, null, false);
            }, "crew");
            var colony = chosen.Entity;

            float avail = ImGui.GetContentRegionAvail().X;
            float width = (avail - 20) / 3f;
            long pool = colony.GetView<ColonyView>()?.CrewPool ?? 0;
            Kit.StatTile("crew-pool", "Crew pool", Num(pool), pool > 0 ? "trained crew waiting for a ship" : "none trained here yet",
                pool > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Person, width);
            Kit.Tip("Crew a new ship draws on when it is built or refitted here.");
            ImGui.SameLine(0, 10);
            var academy = colony.GetView<NavalAcademyView>();
            int academies = academy?.Academies.Count ?? 0;
            int seats = academy?.Academies.Sum(a => a.ClassSize) ?? 0, used = academy?.Academies.Sum(a => a.SeatsInUse) ?? 0;
            Kit.StatTile("crew-academy", "Naval academy", academies == 0 ? "none" : $"{used} of {seats} seats",
                academies == 0 ? "build one to train officers" : academies == 1 ? "1 academy · officers in training" : $"{academies} academies",
                academies > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Flag, width);
            ImGui.SameLine(0, 10);
            var recruitment = colony.GetView<RecruitmentView>();
            int candidates = recruitment?.Candidates.Count ?? 0;
            Kit.StatTile("crew-candidates", "Candidates", candidates == 0 ? "none" : $"{candidates} to hire",
                candidates == 0 ? "more come with population updates" : "civilians you can bring into service",
                candidates > 0 ? Kit.Success : Kit.Faint, Kit.Glyph.Plus, width);
            if (candidates == 0 && recruitment?.EmptyReason is { Length: > 0 } why)
                Kit.Tip(why);

            if (Kit.BeginCard("crew-detail", padding: 14))
            {
                Kit.Label($"Crew, recruitment and training at {NameOf(colony)}", Kit.Text, Kit.BodyPx + 1);
                _staffing ??= new ColonyStaffingDisplay(_uiState);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4));
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
                ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
                ImGui.PushStyleColor(ImGuiCol.Header, Kit.Surface);
                ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Kit.SurfaceHover);
                _staffing.Display(colony);
                ImGui.PopStyleColor(3);
                ImGui.PopStyleVar(2);
            }
            Kit.EndCard();
        }

        // ---- Table heads ---------------------------------------------------------------------------------------------

        static void HeadCell(string text, bool right = false)
        {
            ImGui.TableNextColumn();
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            float tw = Kit.Measure(text, Kit.SmallPx).X;
            Kit.TextAt(new Vector2(right ? p.X + w - tw : p.X, p.Y + 6), text, Kit.Faint, Kit.SmallPx);
            ImGui.Dummy(new Vector2(MathF.Max(1, w), 24));
            ImGui.GetWindowDrawList().AddLine(new Vector2(p.X - 8, p.Y + 25), new Vector2(p.X + w + 8, p.Y + 25), Kit.U32(Kit.Line), 1f);
        }
    }
}

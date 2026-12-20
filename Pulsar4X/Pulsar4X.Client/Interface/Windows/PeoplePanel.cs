using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The People function. Posts: every seat the faction has (administrators, industry and market heads, captains, lab
    /// scientists), empty ones first, each with a link to where it is filled. Roster: everyone in service. Workforce: each
    /// colony's staffing and its food and water. Crew &amp; training: each colony's crew pool, academy, recruitment and crew
    /// market.
    /// </summary>
    public class PeoplePanel : UniquePulsarGuiWindow<PeoplePanel>
    {
        internal const string Title = "People";

        enum Section { Posts, Roster, Workforce, Crew }

        /// <summary>One seat: what it is, where, who holds it (null when empty), and what Fill or Change does.</summary>
        sealed record Post(string Kind, string Place, string? Holder, Action Open, string Tip);

        const string Industry = "Industry head";
        const string MarketHead = "Market head";

        Section _section = Section.Posts;
        int? _workforceColonyId;
        int? _crewColonyId;
        // The industry or market head post shown under the table: its kind and colony.
        (string Kind, int ColonyId, string SystemId)? _seat;
        string? _industrySeatRefusal;
        string? _marketSeatRefusal;
        ColonyStaffingDisplay? _staffing;

        private PeoplePanel() { }

        internal static PeoplePanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<PeoplePanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new PeoplePanel());
        }

        internal void Open()
        {
            SetActive(true);
        }

        /// <summary>Open on Crew &amp; training for a colony.</summary>
        internal void OpenCrew(int colonyId)
        {
            _section = Section.Crew;
            _crewColonyId = colonyId;
            SetActive(true);
        }

        /// <summary>Open on Posts or on Workforce &amp; welfare.</summary>
        internal void Open(bool workforce)
        {
            _section = workforce ? Section.Workforce : Section.Posts;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            using (var w = Window.Scope(Title, ref IsActive))
            {
                if (!w.Visible) return;

                var posts = Posts(galaxy);
                int empty = posts.Count(p => p.Holder == null);
                SectionButton(Section.Posts, empty > 0 ? $"Posts ({empty} empty)" : "Posts");
                ImGui.SameLine();
                SectionButton(Section.Roster, $"Roster ({galaxy.Commanders.Count})");
                ImGui.SameLine();
                SectionButton(Section.Workforce, "Workforce & welfare");
                ImGui.SameLine();
                SectionButton(Section.Crew, "Crew & training");
                ImGui.Spacing();

                switch (_section)
                {
                    case Section.Posts: DisplayPosts(galaxy, posts); break;
                    case Section.Roster: CommanderWindow.GetInstance().DrawContent(galaxy); break;
                    case Section.Workforce: DisplayWorkforce(galaxy); break;
                    case Section.Crew: DisplayCrew(galaxy); break;
                }

                AdministratorChooser.Draw(galaxy, _uiState);
                IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _industrySeatRefusal);
                MarketSeatDisplay.DrawChooser(galaxy, _uiState, ref _marketSeatRefusal);
            }
        }

        private void SectionButton(Section section, string label)
        {
            bool on = _section == section;
            if (on)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.Button(label + "##people-section"))
                _section = section;
            if (on)
                ImGui.PopStyleColor();
        }

        private static IEnumerable<(string SystemId, EntitySnapshot Entity)> Owned(IClientGalaxy galaxy, Func<EntitySnapshot, bool> pick)
        {
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                    if (e.Relation == OwnerRelation.Owned && pick(e))
                        yield return (summary.SystemId, e);
            }
        }

        private static string NameOf(EntitySnapshot e) => e.GetView<NameView>()?.Name ?? "?";

        private List<Post> Posts(IClientGalaxy galaxy)
        {
            var posts = new List<Post>();
            foreach (var (systemId, colony) in Owned(galaxy, e => e.Kind == BodyKind.Colony))
            {
                var view = colony.GetView<ColonyView>();
                if (view == null) continue;
                int id = colony.Id;
                string place = NameOf(colony);
                if (view.HasAdministrativePost)
                    posts.Add(new Post("Administrator", place, view.AdministratorId >= 0 ? view.AdministratorName : null,
                        () => AdministratorChooser.Present(id, systemId), "Choose a civilian, or hire a candidate"));
                if (colony.GetView<IndustryView>() is { } industry)
                    posts.Add(new Post(Industry, place, industry.IndustryHeadId >= 0 ? industry.IndustryHeadName : null,
                        () => _seat = (Industry, id, systemId), "Show the seat below the table"));
                if (colony.GetView<MarketView>() != null)
                    posts.Add(new Post(MarketHead, place, view.MarketHeadId >= 0 ? view.MarketHeadName : null,
                        () => _seat = (MarketHead, id, systemId), "Show the seat below the table"));
            }
            foreach (var fleet in galaxy.Fleets)
                AddCaptains(posts, fleet);
            foreach (var ship in galaxy.UnattachedShips)
                AddCaptain(posts, ship);
            foreach (var (_, lab) in Owned(galaxy, e => e.HasView<ResearcherView>()))
            {
                var researcher = lab.GetView<ResearcherView>()!;
                posts.Add(new Post("Scientist", $"{researcher.DesignName} at {researcher.LocationName}", researcher.ScientistName,
                    () => ResearchWindow.GetInstance().SetActive(true), "Open Research, where labs are staffed"));
            }
            return posts;
        }

        private static void AddCaptains(List<Post> posts, FleetSnapshot fleet)
        {
            foreach (var ship in fleet.Ships)
                AddCaptain(posts, ship);
            foreach (var sub in fleet.SubFleets)
                AddCaptains(posts, sub);
        }

        private static void AddCaptain(List<Post> posts, ShipSnapshot ship)
        {
            if (ship.Automated) return;
            int id = ship.Id;
            posts.Add(new Post("Captain", ship.Name, ship.NoCaptain ? null : ship.CommanderName,
                () => FleetWindow.GetInstance().OrderShip(id), "Open the ship in Fleets & Orders, where its captain is chosen"));
        }

        private void DisplayPosts(IClientGalaxy galaxy, List<Post> posts)
        {
            if (posts.Count == 0)
            {
                ImGui.TextDisabled("No posts yet.");
                return;
            }
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
            float seatHeight = _seat == null ? 0 : ImGui.GetContentRegionAvail().Y * 0.4f;
            if (!ImGui.BeginTable("##posts", 4, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y - seatHeight)))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Post", ImGuiTableColumnFlags.None, 0.22f);
            ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.None, 0.33f);
            ImGui.TableSetupColumn("Held by", ImGuiTableColumnFlags.None, 0.33f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 64f);
            ImGui.TableHeadersRow();
            int row = 0;
            foreach (var post in posts.OrderBy(p => p.Holder != null).ThenBy(p => p.Kind).ThenBy(p => p.Place))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(post.Kind);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(post.Place);
                ImGui.TableNextColumn();
                if (post.Holder == null)
                    Finances.ColouredText(Styles.BadColor, "empty");
                else
                    ImGui.TextUnformatted(post.Holder);
                ImGui.TableNextColumn();
                if (ImGui.SmallButton((post.Holder == null ? "Fill" : "Change") + "##post-" + row++))
                    post.Open();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(post.Tip);
            }
            ImGui.EndTable();

            if (_seat is not { } seat)
                return;
            var colony = galaxy.GetSystem(seat.SystemId)?.GetEntity(seat.ColonyId);
            if (colony?.GetView<ColonyView>() is not { } colonyView)
            {
                _seat = null;
                return;
            }
            ImGui.SeparatorText($"{seat.Kind}, {NameOf(colony)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("x##seat-close"))
                _seat = null;
            if (ImGui.BeginChild("##seat", new Vector2(0, 0)))
            {
                if (seat.Kind == Industry)
                    IndustrySeatDisplay.DrawStaffing(seat.ColonyId, colonyView, galaxy, _uiState, ref _industrySeatRefusal);
                else
                    MarketSeatDisplay.DrawStaffing(seat.ColonyId, colonyView, galaxy, _uiState, ref _marketSeatRefusal);
            }
            ImGui.EndChild();
        }

        private void DisplayWorkforce(IClientGalaxy galaxy)
        {
            var colonies = Owned(galaxy, e => e.Kind == BodyKind.Colony && e.GetView<WorkforceView>() != null).ToList();
            if (colonies.Count == 0)
            {
                ImGui.TextDisabled("No colony has a workforce yet.");
                return;
            }
            var chosen = colonies.FirstOrDefault(c => c.Entity.Id == _workforceColonyId);
            if (chosen.Entity == null)
                chosen = colonies[0];
            _workforceColonyId = chosen.Entity.Id;

            float tableHeight = Math.Min((colonies.Count + 2) * ImGui.GetFrameHeightWithSpacing(), ImGui.GetContentRegionAvail().Y * 0.35f);
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
            if (ImGui.BeginTable("##workforce", 6, flags, new Vector2(0, tableHeight)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Colony", ImGuiTableColumnFlags.None, 0.28f);
                ImGui.TableSetupColumn("Staffed", ImGuiTableColumnFlags.None, 0.16f);
                ImGui.TableSetupColumn("Civilians", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Food", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Water", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableSetupColumn("Supply", ImGuiTableColumnFlags.None, 0.14f);
                ImGui.TableHeadersRow();
                foreach (var (_, colony) in colonies)
                {
                    var work = colony.GetView<WorkforceView>()!;
                    var needs = colony.GetView<ColonyNeedsView>();
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"{NameOf(colony)}##wf-{colony.Id}", colony.Id == _workforceColonyId, ImGuiSelectableFlags.SpanAllColumns))
                        _workforceColonyId = colony.Id;
                    ImGui.TableNextColumn();
                    long staffed = work.Employed + work.Commuters;
                    string staffedText = work.Required > 0 ? $"{(double)staffed / work.Required * 100:0}%" : "-";
                    if (work.Required > 0 && staffed < work.Required)
                        Finances.ColouredText(Styles.BadColor, staffedText);
                    else
                        ImGui.TextUnformatted(staffedText);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{staffed:N0} at work of {work.Required:N0} required");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(work.Civilians.ToString("N0"));
                    ImGui.TableNextColumn();
                    Days(needs?.FoodDaysOfStock, needs?.FoodShort == true);
                    ImGui.TableNextColumn();
                    Days(needs?.WaterDaysOfStock, needs?.WaterShort == true);
                    ImGui.TableNextColumn();
                    string state = needs?.ShortageState ?? "";
                    if (needs is { FoodShort: true } or { WaterShort: true })
                        Finances.ColouredText(Styles.BadColor, state);
                    else
                        Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], state);
                }
                ImGui.EndTable();
            }

            ImGui.SeparatorText(NameOf(chosen.Entity));
            if (ImGui.BeginChild("##workforce-detail", new Vector2(0, 0)))
            {
                var system = galaxy.GetSystem(chosen.SystemId);
                ColonyWorkforceDisplay.Display(chosen.Entity.Id, chosen.Entity.GetView<WorkforceView>()!, _uiState,
                    chosen.Entity.GetView<ColonyNeedsView>(), system?.DateTime, chosen.Entity.GetView<MigrationView>());
            }
            ImGui.EndChild();
        }

        private static void Days(double? days, bool shortNow)
        {
            string text = days is { } d ? (d >= 9999 ? "plenty" : $"{d:0} days") : "-";
            if (shortNow)
                Finances.ColouredText(Styles.BadColor, text);
            else
                ImGui.TextUnformatted(text);
        }

        private void DisplayCrew(IClientGalaxy galaxy)
        {
            var colonies = Owned(galaxy, e => e.Kind == BodyKind.Colony).ToList();
            if (colonies.Count == 0)
            {
                ImGui.TextDisabled("No colonies yet.");
                return;
            }
            var chosen = colonies.FirstOrDefault(c => c.Entity.Id == _crewColonyId);
            if (chosen.Entity == null)
                chosen = colonies[0];
            _crewColonyId = chosen.Entity.Id;

            var avail = ImGui.GetContentRegionAvail();
            bool sideBySide = avail.X >= 900f;
            float rowsHeight = (colonies.Count + 2) * ImGui.GetFrameHeightWithSpacing();
            var tableSize = sideBySide
                ? new Vector2(avail.X * 0.35f, avail.Y)
                : new Vector2(avail.X, Math.Clamp(rowsHeight, avail.Y * 0.15f, avail.Y * 0.35f));
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
            if (ImGui.BeginTable("##crew", 4, flags, tableSize))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Colony", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Crew pool", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Academies", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("To recruit", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableHeadersRow();
                foreach (var (_, colony) in colonies)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"{NameOf(colony)}##crew-{colony.Id}", colony.Id == _crewColonyId, ImGuiSelectableFlags.SpanAllColumns))
                        _crewColonyId = colony.Id;
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((colony.GetView<ColonyView>()?.CrewPool ?? 0).ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((colony.GetView<NavalAcademyView>()?.Academies.Count ?? 0).ToString());
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((colony.GetView<RecruitmentView>()?.Candidates.Count ?? 0).ToString());
                }
                ImGui.EndTable();
            }
            if (sideBySide)
                ImGui.SameLine();
            if (ImGui.BeginChild("##crew-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
            {
                DisplayHelpers.Header(NameOf(chosen.Entity));
                _staffing ??= new ColonyStaffingDisplay(_uiState);
                _staffing.Display(chosen.Entity);
            }
            ImGui.EndChild();
        }
    }
}

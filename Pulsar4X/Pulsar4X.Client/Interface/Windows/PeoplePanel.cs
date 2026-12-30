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
    /// <summary>
    /// The People function (docs/design/ui-people-window.md). Leadership: every seat the faction has (administrators, industry
    /// and market heads, captains, lab scientists), listed by kind, filled from here with the chooser. Roster:
    /// everyone in service with the chosen person's card. Workforce: each colony's staffing, food, water and satisfaction.
    /// Crew &amp; training: each colony's crew pool, academy, recruitment and crew market. Drawn with <see cref="Kit"/>.
    /// </summary>
    public partial class PeoplePanel : UniquePulsarGuiWindow<PeoplePanel>
    {
        internal const string Title = "People";

        enum Section { Leadership, Roster, Workforce, Crew }

        enum PostKind { Administrator, IndustryHead, MarketHead, Captain, Scientist }

        /// <summary>One seat: what it is, where, who holds it (null when empty), its portrait, and the id it is filled on.</summary>
        sealed record Post(PostKind Kind, string Place, string SystemId, int TargetId, string? Holder, int HolderId, PortraitRef Portrait, string? Refusal)
        {
            public bool Empty => Holder == null;
        }

        Section _section = Section.Leadership;
        int? _workforceColonyId;
        int? _crewColonyId;
        string? _industrySeatRefusal;
        string? _marketSeatRefusal;
        /// <summary>The captain or scientist post whose chooser is open: presented again each frame until it closes.</summary>
        (PostKind Kind, int TargetId)? _chooser;
        ColonyStaffingDisplay? _staffing;
        readonly CommandRefusalNotice _notice = new();

        private PeoplePanel() { }

        internal static PeoplePanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<PeoplePanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new PeoplePanel());
        }

        internal void Open()
        {
            SetActive(true);
        }

        /// <summary>Open on Crew &amp; training, at the colony last shown there (or the first colony).</summary>
        internal void OpenCrew()
        {
            _section = Section.Crew;
            SetActive(true);
        }

        /// <summary>Open on Crew &amp; training for a colony.</summary>
        internal void OpenCrew(int colonyId)
        {
            _section = Section.Crew;
            _crewColonyId = colonyId;
            SetActive(true);
        }

        /// <summary>Open on Leadership or on Workforce &amp; welfare.</summary>
        internal void Open(bool workforce)
        {
            _section = workforce ? Section.Workforce : Section.Leadership;
            SetActive(true);
        }

        /// <summary>Open on Workforce &amp; welfare at one colony.</summary>
        internal void OpenWorkforce(int colonyId)
        {
            _section = Section.Workforce;
            _workforceColonyId = colonyId;
            SetActive(true);
        }

        /// <summary>Open on the Roster (for the dev autotest).</summary>
        internal void OpenRoster()
        {
            _section = Section.Roster;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive))
            {
                ImGui.PopStyleColor();
                if (!w.Visible) return;

                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                Content(galaxy);
                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
            AdministratorChooser.Draw(galaxy, _uiState);
            IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _industrySeatRefusal);
            MarketSeatDisplay.DrawChooser(galaxy, _uiState, ref _marketSeatRefusal);
            PresentChooser(galaxy);
        }

        private void Content(IClientGalaxy galaxy)
        {
            var posts = Posts(galaxy);
            Header(posts.Count(p => p.Empty));
            _notice.Draw(0);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##people-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                switch (_section)
                {
                    case Section.Leadership: LeadershipPage(posts); break;
                    case Section.Roster: RosterPage(galaxy); break;
                    case Section.Workforce: WorkforcePage(galaxy); break;
                    case Section.Crew: CrewPage(galaxy); break;
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Header ---------------------------------------------------------------------------------------------------

        /// <summary>The Leadership tab: its name alone when every seat is held, else with how many are empty.</summary>
        internal static string LeadershipTab(int empty) => empty > 0 ? $"Leadership · {empty} empty" : "Leadership";

        private void Header(int empty)
        {
            Kit.Title(Title, Kit.HeroPx);
            var labels = new[] { LeadershipTab(empty), "Roster", "Workforce", "Crew & training" };
            var glyphs = new[] { Kit.Glyph.Person, Kit.Glyph.List, Kit.Glyph.Layers, Kit.Glyph.Rocket };
            float width = 6 + labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            Kit.RightAlign(width);
            int view = (int)_section;
            if (Kit.Segmented("people-view", ref view, labels, glyphs))
                _section = (Section)view;
        }

        // ---- Leadership ----------------------------------------------------------------------------------------------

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
                    posts.Add(new Post(PostKind.Administrator, place, systemId, id, view.AdministratorId >= 0 ? view.AdministratorName : null,
                        view.AdministratorId, PortraitIdentity.Administrator(view), null));
                if (colony.GetView<IndustryView>() is { } industry)
                    posts.Add(new Post(PostKind.IndustryHead, place, systemId, id, industry.IndustryHeadId >= 0 ? industry.IndustryHeadName : null,
                        industry.IndustryHeadId, PortraitIdentity.IndustryHead(industry), view.IndustrySeatRefusal));
                if (colony.GetView<MarketView>() != null)
                    posts.Add(new Post(PostKind.MarketHead, place, systemId, id, view.MarketHeadId >= 0 ? view.MarketHeadName : null,
                        view.MarketHeadId, PortraitIdentity.MarketHead(view), view.MarketSeatRefusal));
            }
            foreach (var fleet in galaxy.Fleets)
                AddCaptains(posts, fleet);
            foreach (var ship in galaxy.UnattachedShips)
                AddCaptain(posts, ship);
            foreach (var (systemId, lab) in Owned(galaxy, e => e.HasView<ResearcherView>()))
            {
                var researcher = lab.GetView<ResearcherView>()!;
                posts.Add(new Post(PostKind.Scientist, $"{researcher.DesignName} at {researcher.LocationName}", systemId, lab.Id,
                    researcher.ScientistName, researcher.ScientistId ?? -1, PortraitIdentity.Scientist(researcher), null));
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
            posts.Add(new Post(PostKind.Captain, ship.Name, "", ship.Id, ship.NoCaptain ? null : ship.CommanderName,
                ship.CommanderId ?? -1, PortraitIdentity.Commander(ship), CrewRules.AssignCaptainRefusal(ship)));
        }

        static string KindName(PostKind kind) => kind switch
        {
            PostKind.Administrator => "Administrator",
            PostKind.IndustryHead => "Industry head",
            PostKind.MarketHead => "Market head",
            PostKind.Captain => "Captain",
            _ => "Scientist",
        };

        static string PostName(Post post) => post.Kind switch
        {
            PostKind.Captain => $"Captain of {post.Place}",
            PostKind.Scientist => $"Scientist, {post.Place}",
            _ => $"{KindName(post.Kind)} of {post.Place}",
        };

        /// <summary>What an empty seat leaves undone, in a few words.</summary>
        static string Undone(PostKind kind) => kind switch
        {
            PostKind.Administrator => "The colony runs without an administrator's skills.",
            PostKind.IndustryHead => "Nobody queues short inputs or works the Make rules.",
            PostKind.MarketHead => "Listings keep typed prices; Buy and Sell rules do nothing.",
            PostKind.Captain => "The ship sails without an officer's skills.",
            _ => "The lab researches without a scientist's bonus.",
        };

        static Kit.Glyph KindGlyph(PostKind kind) => kind switch
        {
            PostKind.Administrator => Kit.Glyph.Flag,
            PostKind.IndustryHead => Kit.Glyph.Gear,
            PostKind.MarketHead => Kit.Glyph.Coins,
            PostKind.Captain => Kit.Glyph.Rocket,
            _ => Kit.Glyph.Flask,
        };

        // A card per kind of post with its jobs listed under the name, each always in the same place with the person who
        // holds it or that its seat is empty. Past a handful the list scrolls, with a search and the empty seats first.
        readonly Dictionary<PostKind, string> _seatSearch = new();

        private void LeadershipPage(List<Post> posts)
        {
            if (posts.Count == 0)
            {
                Kit.Empty("posts-none", Kit.Glyph.Person, "No leadership seats yet",
                    "A colony's administrator, an industry or market head, a crewed ship's captain and a lab's scientist each show here.");
                return;
            }
            foreach (var group in posts.GroupBy(p => p.Kind).OrderBy(g => g.Key))
            {
                bool empty = group.Any(p => p.Empty);
                if (Kit.BeginCard($"job-{group.Key}", empty ? Kit.Warning : null, padding: 14))
                {
                    const float tile = 32f;
                    float y = ImGui.GetCursorPosY();
                    Kit.IconTile(KindGlyph(group.Key), empty ? Kit.Warning : Kit.Muted, tile);
                    ImGui.SameLine(0, 12);
                    ImGui.SetCursorPosY(y + (tile - Kit.Measure("A", Kit.BodyPx + 2).Y) / 2);
                    Kit.Label(KindPlural(group.Key), Kit.Text, Kit.BodyPx + 2);
                    ImGui.SetCursorPosY(y + tile + 8);
                    SeatList(group.Key, group.ToList());
                }
                Kit.EndCard();
            }
        }

        static string KindPlural(PostKind kind) => kind switch
        {
            PostKind.Administrator => "Administrators",
            PostKind.IndustryHead => "Industry heads",
            PostKind.MarketHead => "Market heads",
            PostKind.Captain => "Captains",
            _ => "Scientists",
        };

        static string Seats(PostKind kind) => kind switch
        {
            PostKind.Captain => "ships",
            PostKind.Scientist => "labs",
            _ => "colonies",
        };

        /// <summary>The seats of one kind by place; more than six scroll in a box of fixed height, empty first, with a search.</summary>
        private void SeatList(PostKind kind, List<Post> posts)
        {
            const float rowH = 60f;
            const int visible = 6;
            bool many = posts.Count > visible;
            string search = "";
            if (many)
            {
                string typed = _seatSearch.GetValueOrDefault(kind, "");
                ImGui.SetNextItemWidth(MathF.Min(320, ImGui.GetContentRegionAvail().X));
                ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
                ImGui.InputTextWithHint($"##seat-search-{kind}", $"Search {Seats(kind)} or people", ref typed, 64);
                ImGui.PopStyleColor();
                _seatSearch[kind] = typed;
                search = typed.Trim();
            }
            var shown = posts
                .Where(p => search.Length == 0 || p.Place.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                            || (p.Holder?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false))
                .OrderByDescending(p => many && p.Empty).ThenBy(p => p.Place, StringComparer.CurrentCulture).ToList();
            if (shown.Count == 0)
            {
                Kit.Small("Nothing matches.", Kit.Faint);
                return;
            }
            float height = MathF.Min(shown.Count, visible) * rowH;
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild($"##seats-{kind}", new Vector2(0, height)))
            {
                for (int i = 0; i < shown.Count; i++)
                {
                    // Every row stands at its own fixed place, so the box holds whole rows.
                    ImGui.SetCursorPosY(i * rowH + 8);
                    var line = ImGui.GetCursorScreenPos() - new Vector2(0, 8);
                    ImGui.GetWindowDrawList().AddLine(line, line + new Vector2(ImGui.GetContentRegionAvail().X, 0), ImGui.GetColorU32(Kit.Line));
                    PostRow(shown[i]);
                }
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        /// <summary>One job: where it is, over the person who holds it or that its seat is empty; and Fill / Change.</summary>
        private void PostRow(Post post)
        {
            ImGui.PushID($"post-{post.Kind}-{post.TargetId}");
            float rowStart = ImGui.GetCursorPosY();
            if (!post.Empty && !post.Portrait.IsEmpty)
            {
                PortraitRenderer.For(_uiState).Draw(post.Portrait, 44f);
                if (post.Kind is PostKind.Administrator or PostKind.IndustryHead or PostKind.MarketHead)
                    HeadCardWindow.PortraitClick(post.TargetId, post.HolderId, post.Kind switch
                    {
                        PostKind.Administrator => HeadSeat.Administrator,
                        PostKind.IndustryHead => HeadSeat.IndustryHead,
                        _ => HeadSeat.MarketHead,
                    });
            }
            else
                Kit.Avatar("", post.Empty ? Kit.Warning : Kit.Faint, 44, empty: true);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            ImGui.SetCursorPosY(rowStart + 2);
            Kit.Label(post.Place, Kit.Text, Kit.BodyPx + 1);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            Kit.Small(post.Holder ?? "Seat is empty", post.Empty ? Kit.Warning : Kit.Muted);
            if (post.Empty)
                Kit.Tip(Undone(post.Kind));
            ImGui.EndGroup();

            // Actions, right: Fill or Change, then go to where the post's work is.
            string verb = post.Empty ? "Fill" : "Change";
            float bw = Kit.Measure(verb, Kit.BodyPx).X + Kit.BodyPx + 32 + 8 + 28;
            ImGui.SameLine();
            Kit.RightAlign(bw);
            ImGui.SetCursorPosY(rowStart + 8);
            bool enabled = post.Refusal == null;
            if (Kit.Button(verb, post.Empty ? Kit.Tone.Primary : Kit.Tone.Secondary, Kit.Glyph.Person, enabled: enabled))
                Fill(post);
            Kit.Tip(post.Refusal ?? (post.Empty ? $"Choose who takes the seat: {PostName(post)}." : $"Put someone else in the seat, or empty it."));
            ImGui.SameLine(0, 8);
            ImGui.SetCursorPosY(rowStart + 11);
            if (Kit.IconButton("go", Kit.Glyph.ChevronRight, WhereTip(post.Kind)))
                GoTo(post);
            // Every row the same height: pad with an item, not a bare cursor move.
            float pad = rowStart + 50 - ImGui.GetCursorPosY();
            if (pad > 0)
                ImGui.Dummy(new Vector2(1, pad));
            ImGui.PopID();
        }

        static string WhereTip(PostKind kind) => kind switch
        {
            PostKind.Captain => "Open the ship in Fleets & Orders.",
            PostKind.Scientist => "Open Research.",
            PostKind.MarketHead => "Open the colony's market.",
            _ => "Open the colony's production.",
        };

        private void GoTo(Post post)
        {
            switch (post.Kind)
            {
                case PostKind.Captain: FleetWindow.GetInstance().OrderShip(post.TargetId); break;
                case PostKind.Scientist: ResearchWindow.GetInstance().Open(post.TargetId); break;
                case PostKind.MarketHead: MarketPanel.GetInstance().Open(post.TargetId); break;
                default: ProductionPanel.GetInstance().Open(post.TargetId, post.SystemId); break;
            }
        }

        private void Fill(Post post)
        {
            switch (post.Kind)
            {
                case PostKind.Administrator: AdministratorChooser.Present(post.TargetId, post.SystemId); break;
                case PostKind.IndustryHead: IndustrySeatDisplay.OpenChooser(post.TargetId); break;
                case PostKind.MarketHead: MarketSeatDisplay.OpenChooser(post.TargetId); break;
                default: _chooser = (post.Kind, post.TargetId); break;
            }
        }

        /// <summary>The captain or scientist chooser, presented each frame while it is open (as the fleet window and Research do).</summary>
        private void PresentChooser(IClientGalaxy galaxy)
        {
            if (_chooser is not { } chooser)
                return;
            var client = _uiState.GameClient;
            if (chooser.Kind == PostKind.Captain)
            {
                var ship = FindShip(galaxy, chooser.TargetId);
                if (ship == null || CrewRules.AssignCaptainRefusal(ship) != null || client == null)
                {
                    _chooser = null;
                    return;
                }
                int shipId = ship.Id;
                var navy = galaxy.Commanders.Where(c => c.Kind == CommanderKind.Navy).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
                PersonAssignmentWindow.GetInstance().Present("Assign Captain", "Captain of " + ship.Name, () => navy, ship.CommanderId ?? -1,
                    selected => _notice.Watch(0, client.SubmitCommandAsync(new AssignCaptainCommand(shipId, selected))),
                    () => _notice.Watch(0, client.SubmitCommandAsync(new AssignCaptainCommand(shipId, -1))),
                    () => _chooser = null);
            }
            else
            {
                var lab = Owned(galaxy, e => e.Id == chooser.TargetId && e.HasView<ResearcherView>()).FirstOrDefault().Entity;
                var researcher = lab?.GetView<ResearcherView>();
                if (lab == null || researcher == null || client == null)
                {
                    _chooser = null;
                    return;
                }
                int labId = lab.Id;
                int current = researcher.ScientistId ?? -1;
                var scientists = galaxy.Research?.Scientists ?? Array.Empty<CommanderSnapshot>();
                PersonAssignmentWindow.GetInstance().Present("Assign Scientist",
                    string.IsNullOrEmpty(researcher.DesignName) ? "Research lab" : researcher.DesignName, () => scientists, current,
                    selected => _notice.Watch(0, client.SubmitCommandAsync(new AssignScientistCommand(labId, selected))),
                    current >= 0 ? () => _notice.Watch(0, client.SubmitCommandAsync(new UnassignScientistCommand(labId, current))) : null,
                    () => _chooser = null);
            }
        }

        static ShipSnapshot? FindShip(IClientGalaxy galaxy, int shipId)
        {
            ShipSnapshot? Find(FleetSnapshot fleet)
                => fleet.Ships.FirstOrDefault(s => s.Id == shipId) ?? fleet.SubFleets.Select(Find).FirstOrDefault(s => s != null);
            return galaxy.UnattachedShips.FirstOrDefault(s => s.Id == shipId) ?? galaxy.Fleets.Select(Find).FirstOrDefault(s => s != null);
        }

        // ---- Data and formatting ---------------------------------------------------------------------------------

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

        static string Num(long n) => n.ToString("N0", CultureInfo.CurrentCulture);
    }
}

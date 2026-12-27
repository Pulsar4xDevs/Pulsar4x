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
    /// The People function (docs/design/ui-people-window.md). Posts: every seat the faction has (administrators, industry
    /// and market heads, captains, lab scientists), empty ones first, each filled from here with the chooser. Roster:
    /// everyone in service with the chosen person's card. Workforce: each colony's staffing, food, water and satisfaction.
    /// Crew &amp; training: each colony's crew pool, academy, recruitment and crew market. Drawn with <see cref="Kit"/>.
    /// </summary>
    public partial class PeoplePanel : UniquePulsarGuiWindow<PeoplePanel>
    {
        internal const string Title = "People";

        enum Section { Posts, Roster, Workforce, Crew }

        enum PostKind { Administrator, IndustryHead, MarketHead, Captain, Scientist }

        /// <summary>One seat: what it is, where, who holds it (null when empty), its portrait, and the id it is filled on.</summary>
        sealed record Post(PostKind Kind, string Place, string SystemId, int TargetId, string? Holder, int HolderId, PortraitRef Portrait, string? Refusal)
        {
            public bool Empty => Holder == null;
        }

        Section _section = Section.Posts;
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

        /// <summary>Open on Posts or on Workforce &amp; welfare.</summary>
        internal void Open(bool workforce)
        {
            _section = workforce ? Section.Workforce : Section.Posts;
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
            Header(posts.Count(p => p.Empty), galaxy.Commanders.Count);
            Headlines(galaxy, posts);
            _notice.Draw(0);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##people-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                switch (_section)
                {
                    case Section.Posts: PostsPage(posts); break;
                    case Section.Roster: RosterPage(galaxy); break;
                    case Section.Workforce: WorkforcePage(galaxy); break;
                    case Section.Crew: CrewPage(galaxy); break;
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Header and headlines ------------------------------------------------------------------------------------

        private void Header(int empty, int people)
        {
            Kit.Title(Title, Kit.HeroPx);
            var labels = new[] { empty > 0 ? $"Posts · {empty} empty" : "Posts", $"Roster · {people}", "Workforce", "Crew & training" };
            var glyphs = new[] { Kit.Glyph.Person, Kit.Glyph.List, Kit.Glyph.Layers, Kit.Glyph.Rocket };
            float width = 6 + labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            Kit.RightAlign(width);
            int view = (int)_section;
            if (Kit.Segmented("people-view", ref view, labels, glyphs))
                _section = (Section)view;
        }

        private void Headlines(IClientGalaxy galaxy, List<Post> posts)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            // Empty posts.
            var empty = posts.Where(p => p.Empty).OrderBy(p => p.Kind).ToList();
            if (Kit.StatTile("kpi-posts", "Empty posts", posts.Count == 0 ? "none" : $"{empty.Count} of {posts.Count}",
                    empty.Count == 0 ? (posts.Count == 0 ? "no seats yet" : "every seat is filled")
                        : $"{PostName(empty[0])}" + (empty.Count > 1 ? $" and {empty.Count - 1} more" : ""),
                    empty.Count > 0 ? Kit.Warning : posts.Count > 0 ? Kit.Success : Kit.Faint, Kit.Glyph.Person, width, clickable: true))
                _section = Section.Posts;
            Kit.Tip("Seats with nobody in them. An empty seat's work is not done: a ship without a captain, a lab without a scientist, a colony's industry or market left to you.");
            ImGui.SameLine(0, 10);

            // People in service, and how many are free to seat.
            var people = galaxy.Commanders;
            int free = people.Count(p => !p.IsAssigned);
            if (Kit.StatTile("kpi-roster", "In service", people.Count == 1 ? "1 person" : $"{people.Count} people",
                    free == 0 ? (people.Count == 0 ? "hire from a colony's candidates" : "everyone has a post") : $"{free} free to seat",
                    free > 0 && empty.Count > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.List, width, clickable: true))
                _section = Section.Roster;
            Kit.Tip("Officers, scientists and civilians in your service. Someone free can fill an empty post.");
            if (columns == 4) ImGui.SameLine(0, 10);

            // Staffing across the colonies.
            var colonies = Owned(galaxy, e => e.Kind == BodyKind.Colony && e.GetView<WorkforceView>() != null).ToList();
            long required = colonies.Sum(c => c.Entity.GetView<WorkforceView>()!.Required);
            long working = colonies.Sum(c => c.Entity.GetView<WorkforceView>()!.Employed + c.Entity.GetView<WorkforceView>()!.Commuters);
            long civilians = colonies.Sum(c => c.Entity.GetView<WorkforceView>()!.Civilians);
            var under = colonies.Select(c => (c.Entity, Work: c.Entity.GetView<WorkforceView>()!))
                .Where(x => x.Work.Required > x.Work.Employed + x.Work.Commuters)
                .OrderByDescending(x => x.Work.Required - x.Work.Employed - x.Work.Commuters).FirstOrDefault();
            double staffed = required > 0 ? Math.Min(1, (double)working / required) : 1;
            if (Kit.StatTile("kpi-staffed", "Workforce", required > 0 ? $"{staffed * 100:0}% staffed" : "no jobs",
                    under.Entity != null ? $"{NameOf(under.Entity)} is {Num(under.Work.Required - under.Work.Employed - under.Work.Commuters)} short"
                        : $"{Num(civilians)} civilians",
                    under.Entity != null ? Kit.Warning : required > 0 ? Kit.Success : Kit.Faint, Kit.Glyph.Layers, width, clickable: true))
            {
                _section = Section.Workforce;
                if (under.Entity != null) _workforceColonyId = under.Entity.Id;
            }
            Kit.Tip("Jobs filled across your colonies. A colony short of staff runs its facilities slower.");
            ImGui.SameLine(0, 10);

            // Food and water: the shortest supply anywhere.
            var needs = colonies.Select(c => (c.Entity, Needs: c.Entity.GetView<ColonyNeedsView>())).Where(x => x.Needs != null).ToList();
            var shortNow = needs.FirstOrDefault(x => x.Needs!.FoodShort || x.Needs.WaterShort);
            var lowest = needs.Select(x => (x.Entity, Days: Math.Min(x.Needs!.FoodDaysOfStock ?? double.MaxValue, x.Needs.WaterDaysOfStock ?? double.MaxValue),
                    What: (x.Needs.FoodDaysOfStock ?? double.MaxValue) <= (x.Needs.WaterDaysOfStock ?? double.MaxValue) ? "food" : "water"))
                .OrderBy(x => x.Days).FirstOrDefault();
            string value, note;
            Vector4 colour;
            if (shortNow.Entity != null)
            {
                value = "Short";
                note = $"{(shortNow.Needs!.FoodShort ? "food" : "water")} at {NameOf(shortNow.Entity)}: {shortNow.Needs.ShortageState.ToLowerInvariant()}";
                colour = Kit.Danger;
            }
            else if (lowest.Entity != null && lowest.Days < 9999)
            {
                value = $"{lowest.Days:0} days";
                note = $"of {lowest.What} at {NameOf(lowest.Entity)}, the least anywhere";
                colour = lowest.Days < 30 ? Kit.Warning : Kit.Success;
            }
            else
            {
                value = needs.Count == 0 ? "—" : "Plenty";
                note = needs.Count == 0 ? "no colony eats yet" : "every colony is supplied";
                colour = needs.Count == 0 ? Kit.Faint : Kit.Success;
            }
            if (Kit.StatTile("kpi-food", "Food and water", value, note, colour, Kit.Glyph.Clock, width, clickable: needs.Count > 0))
            {
                _section = Section.Workforce;
                var at = shortNow.Entity ?? lowest.Entity;
                if (at != null) _workforceColonyId = at.Id;
            }
            Kit.Tip("Days of food and water in store at the colony with the least. A colony short of either stops growing, then loses people.");
        }

        // ---- Posts ---------------------------------------------------------------------------------------------------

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

        // Posts grow with the empire, jobs do not: one row per kind of post, saying how many seats are empty, with
        // "Fill next"; the open row lists its seats in a box of fixed height, empty first, with a search past a handful.
        PostKind? _openKind;
        bool _openChosen;
        string _postSearch = "";

        private void PostsPage(List<Post> posts)
        {
            if (posts.Count == 0)
            {
                Kit.Empty("posts-none", Kit.Glyph.Person, "No posts yet",
                    "A colony's administrator, an industry or market head, a crewed ship's captain and a lab's scientist each show here.");
                return;
            }
            var kinds = posts.GroupBy(p => p.Kind).OrderBy(g => g.Key).ToList();
            if (!_openChosen || (_openKind is { } k && kinds.All(g => g.Key != k)))
            {
                _openKind = kinds.FirstOrDefault(g => g.Any(p => p.Empty))?.Key;
                _openChosen = true;
            }
            foreach (var group in kinds)
                JobRow(group.Key, group.ToList());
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

        /// <summary>One kind of post: how many of its seats are empty, Fill next, and (open) its seats.</summary>
        private void JobRow(PostKind kind, List<Post> posts)
        {
            var empty = posts.Where(p => p.Empty).OrderBy(p => p.Place, StringComparer.CurrentCulture).ToList();
            bool open = _openKind == kind;
            if (!Kit.BeginCard($"job-{kind}", empty.Count > 0 ? Kit.Warning : null, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            float rowY = ImGui.GetCursorPosY();
            Kit.IconTile(KindGlyph(kind), empty.Count > 0 ? Kit.Warning : Kit.Muted, 40);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Label(KindPlural(kind), Kit.Text, Kit.BodyPx + 1);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            string summary = empty.Count == 0
                ? posts.Count == 1 ? "the seat is held" : $"all {posts.Count} seats held"
                : posts.Count == 1 ? "the seat is empty"
                : empty.Count == posts.Count ? $"every seat empty, at {posts.Count} {Seats(kind)}" : $"{empty.Count} of {posts.Count} seats empty";
            Kit.Small(summary + (empty.Count > 0 ? $" · {Undone(kind)}" : ""), empty.Count > 0 ? Kit.Warning : Kit.Muted);
            ImGui.EndGroup();

            // Right: Fill next (the first empty seat by place) and the toggle for the seats.
            var next = empty.FirstOrDefault(p => p.Refusal == null);
            string toggle = open ? "Hide seats" : "Show seats";
            float fillW = next != null ? Kit.Measure("Fill next", Kit.BodyPx).X + Kit.BodyPx + 32 + 8 : 0;
            float toggleW = Kit.Measure(toggle, Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine();
            Kit.RightAlign(fillW + toggleW);
            ImGui.SetCursorPosY(rowY + 4);
            if (next != null)
            {
                if (Kit.Button($"Fill next##fill-{kind}", Kit.Tone.Primary, Kit.Glyph.Person))
                    Fill(next);
                Kit.Tip($"Choose who takes the seat: {PostName(next)}.");
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(rowY + 4);
            }
            if (Kit.Button($"{toggle}##toggle-{kind}", Kit.Tone.Ghost, open ? Kit.Glyph.Up : Kit.Glyph.Down))
            {
                _openKind = open ? null : kind;
                _postSearch = "";
            }
            Kit.Tip(open ? "Close the list." : $"Every {KindName(kind).ToLowerInvariant()} seat, empty ones first.");

            if (open)
                SeatList(kind, posts);
            Kit.EndCard();
        }

        /// <summary>The open kind's seats, empty first, in a box of fixed height; a search when there are more than six.</summary>
        private void SeatList(PostKind kind, List<Post> posts)
        {
            const float rowH = 54f;
            const int visible = 6;
            Kit.Rule(4);
            if (posts.Count > visible)
            {
                ImGui.SetNextItemWidth(MathF.Min(320, ImGui.GetContentRegionAvail().X));
                ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
                ImGui.InputTextWithHint($"##seat-search-{kind}", $"Search {Seats(kind)} or people", ref _postSearch, 64);
                ImGui.PopStyleColor();
            }
            string search = _postSearch.Trim();
            var shown = posts
                .Where(p => search.Length == 0 || p.Place.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                            || (p.Holder?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false))
                .OrderByDescending(p => p.Empty).ThenBy(p => p.Place, StringComparer.CurrentCulture).ToList();
            if (shown.Count == 0)
            {
                Kit.Small("Nothing matches.", Kit.Faint);
                return;
            }
            float height = MathF.Min(shown.Count, visible) * rowH + 4;
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild($"##seats-{kind}", new Vector2(0, height)))
            {
                for (int i = 0; i < shown.Count; i++)
                {
                    if (i > 0)
                        Kit.Rule(2);
                    PostRow(shown[i]);
                }
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        /// <summary>One seat: portrait or an empty seat, the holder (or "Nobody") over the post and place, and Fill / Change.</summary>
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
            // An empty seat leads with the post, so it reads as the job to fill; a filled one leads with the person.
            Kit.Label(post.Empty ? KindName(post.Kind) : post.Holder!, post.Empty ? Kit.Warning : Kit.Text, Kit.BodyPx + 1);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            Kit.Icon(KindGlyph(post.Kind), Kit.Muted, 12);
            ImGui.SameLine(0, 6);
            Kit.Small(post.Empty ? $"{post.Place} · empty · {(post.Kind is PostKind.IndustryHead or PostKind.MarketHead ? post.Refusal : null) ?? Undone(post.Kind)}" : PostName(post), Kit.Muted);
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

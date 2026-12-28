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
    /// At the right edge of the screen, under the status strip: a rail of icons that is always there, and the list it slides
    /// out over the map. The list holds every known system as a tree of its bodies, with colonies and ships under the body
    /// they are at. The rail's icons choose what it holds and search narrows it; a click selects, a right-click gives the
    /// map's entity menu. See docs/design/ui-navigator.md.
    /// </summary>
    public class Navigator : UniquePulsarGuiWindow<Navigator>
    {
        enum Show { All, Mine, Colonies, Ships, Fleets, Asteroids, Contacts }

        static readonly (Show Show, Kit.Glyph Glyph, string Title, string Tip, string? TutorialId)[] _filters =
        {
            (Show.All, Kit.Glyph.Layers, "Everything", "Every body, colony and ship you know of", "selector-section:Celestial Bodies"),
            (Show.Mine, Kit.Glyph.Person, "Mine", "Your colonies and ships, and the bodies they are at", null),
            (Show.Colonies, Kit.Glyph.Grid, "Colonies", "Every known colony, yours and others'", null),
            (Show.Ships, Kit.Glyph.Rocket, "Ships", "Every known ship, yours and others'", null),
            (Show.Fleets, Kit.Glyph.Flag, "Fleets", "Your fleets and the ships in them", "selector-section:Fleets"),
            (Show.Asteroids, Kit.Glyph.Pick, "Asteroids", "Every known asteroid, by how far you have surveyed it", null),
            (Show.Contacts, Kit.Glyph.Scan, "Contacts", "What your sensors have picked up that is not yours, and what they have lost", null),
        };

        // The rail: the function bar's icon column, mirrored and a little tighter, as the entity card has to fit under it.
        const float RailButton = 30f;
        const float RailColumn = 40f;
        const float RailPad = 6f;
        const float RailWidth = RailColumn + RailPad * 2f;
        const float RailTop = 8f;
        const float RailGap = 2f;
        const float RailDivider = 10f;

        /// <summary>The rail's height, which the window never goes under: the filters, a divider and the slide button.</summary>
        internal static readonly float RailHeight = RailTop * 2f + _filters.Length * (RailButton + RailGap) + RailDivider + RailButton;

        // The list beside it.
        const float ListWidth = 272f;
        const float ListPad = 10f;
        const float HeadHeight = 78f;
        const float RowHeight = 22f;
        const float IndentStep = 14f;
        const float ArrowColumn = 14f;
        const float GlyphColumn = 20f;
        const float SlideSeconds = 0.14f;

        /// <summary>How much of the screen's right edge it covers now, the gaps around it included; 0 when it is not shown.</summary>
        internal static float ShownWidth { get; private set; }

        static readonly BodyKind[] _bodyKinds =
        {
            BodyKind.Star, BodyKind.Planet, BodyKind.DwarfPlanet, BodyKind.Moon, BodyKind.Asteroid, BodyKind.Comet,
        };

        Show _show = Show.All;
        string _search = "";

        /// <summary>How far the list is slid out: 0 the rail only, 1 all of it. Eased toward the setting each frame.</summary>
        float _slide = -1f;

        /// <summary>The height of all the tree's rows, measured last frame.</summary>
        float _treeHeight;

        /// <summary>The rows the player folded (false) or opened (true) by hand; the others follow what they hold.</summary>
        readonly Dictionary<string, bool> _folds = new();

        /// <summary>Rows drawn this frame, to say so when there are none.</summary>
        int _rows;

        /// <summary>The selection the tree last scrolled to, so one made on the map is brought into view once.</summary>
        int? _scrolledTo;

        private Navigator()
        {
            _flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
                | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground;
        }

        /// <summary>Test hook: the fleets (true) or everything (false).</summary>
        internal void ShowFleets(bool fleets) => _show = fleets ? Show.Fleets : Show.All;

        internal static Navigator GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<Navigator>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new Navigator());
        }

        /// <summary>Slides the list out, or back in to the rail. Remembered with the settings.</summary>
        internal static void ToggleSlide()
            => _uiState.GameSettings.NavigatorCollapsed = !_uiState.GameSettings.NavigatorCollapsed;

        internal override void Display()
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            if (!IsActive || !_uiState.IsGameLoaded || galaxy == null)
            {
                ShownWidth = 0;
                return;
            }

            float target = _uiState.GameSettings.NavigatorCollapsed ? 0f : 1f;
            if (_slide < 0f)
                _slide = target;
            float step = ImGui.GetIO().DeltaTime / SlideSeconds;
            _slide = _slide < target ? MathF.Min(target, _slide + step) : MathF.Max(target, _slide - step);
            float ease = _slide * _slide * (3f - 2f * _slide);
            float listShown = MathF.Round(ListWidth * ease);
            float width = RailWidth + listShown;
            ShownWidth = width + DockLayout.Gap;

            var work = ImGui.GetMainViewport();
            // Stops at the log's top when the centred log reaches under it.
            bool logUnder = GameLogWindow.GetInstance().GetActive() && (work.WorkSize.X + DockLayout.LogWidth) / 2 > work.WorkSize.X - ShownWidth;
            // Under the status strip, which spans the whole width.
            float top = Math.Max(work.WorkPos.Y, StatusStrip.Bottom) + DockLayout.Gap;
            float bottom = (logUnder ? DockLayout.Bottom : work.WorkPos.Y + work.WorkSize.Y) - DockLayout.Gap;
            // The entity card shares the right edge under it: stop above the card (the tree scrolls).
            if (EntityCard.ScreenTop is { } cardTop)
                bottom = Math.Min(bottom, cardTop - 8f);
            float listHeight = Math.Clamp(HeadHeight + _treeHeight + ListPad, RailHeight, Math.Max(RailHeight, bottom - top));
            float height = MathF.Round(RailHeight + (listHeight - RailHeight) * ease);

            ImGui.SetNextWindowPos(new Vector2(work.WorkPos.X + work.WorkSize.X - ShownWidth, top));
            ImGui.SetNextWindowSize(new Vector2(width, height));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            using (var w = Window.Scope("###navigator", _flags))
            {
                ImGui.PopStyleVar(2);
                if (!w.Visible) return;

                var dl = ImGui.GetWindowDrawList();
                var min = ImGui.GetWindowPos();
                var max = min + ImGui.GetWindowSize();
                dl.AddRectFilled(min, max, Kit.U32(Kit.Alpha(Kit.Surface, 0.97f)), Kit.WindowRounding);
                dl.AddRect(min, max, Kit.U32(Kit.Line), Kit.WindowRounding, ImDrawFlags.None, 1f);

                if (listShown >= 1f)
                {
                    dl.AddLine(new Vector2(max.X - RailWidth, min.Y + RailTop), new Vector2(max.X - RailWidth, max.Y - RailTop),
                        Kit.U32(Kit.Alpha(Kit.Line, ease)), 1f);
                    // The list keeps its full width and comes out from under the rail, cut at the rail's edge.
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                    if (ImGui.BeginChild("##nav-list", new Vector2(listShown, height), ImGuiChildFlags.None,
                            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                        DisplayList(galaxy, height);
                    ImGui.EndChild();
                    ImGui.PopStyleColor();
                }
                DisplayRail(galaxy, new Vector2(max.X - RailWidth + RailPad, min.Y + RailTop));
            }
        }

        // ---- The rail --------------------------------------------------------------------------------

        private void DisplayRail(IClientGalaxy galaxy, Vector2 at)
        {
            bool collapsed = _uiState.GameSettings.NavigatorCollapsed;
            foreach (var (show, glyph, title, tip, tutorialId) in _filters)
            {
                bool shown = !collapsed && _show == show;
                if (RailIcon($"##nav-{show}", at, glyph, shown))
                {
                    _show = show;
                    _uiState.GameSettings.NavigatorCollapsed = shown;
                }
                // Only while a click on it would bring that list up: on the list already up, a click puts it away.
                if (tutorialId != null && !shown)
                    TutorialHighlight.Item(tutorialId);

                string? alarm = show switch { Show.Mine => Troubled(galaxy), Show.Contacts => Threats(galaxy), _ => null };
                if (alarm != null)
                    ImGui.GetWindowDrawList().AddCircleFilled(at + new Vector2(RailColumn * 0.5f + 9f, 7f), 3.5f, Kit.U32(Kit.Danger));
                if (ImGui.IsItemHovered())
                    RailTooltip(at, $"{title}\n{tip}" + (alarm != null ? "\n" + alarm : "") + (shown ? "\nClick again to slide the list away." : ""));
                at.Y += RailButton + RailGap;
            }

            at.Y += RailDivider * 0.5f - RailGap * 0.5f;
            ImGui.GetWindowDrawList().AddLine(at + new Vector2(8, 0), at + new Vector2(RailColumn - 8, 0), Kit.U32(Kit.Line), 1f);
            at.Y += RailDivider * 0.5f + RailGap * 0.5f;
            if (RailIcon("##nav-slide", at, collapsed ? Kit.Glyph.ChevronLeft : Kit.Glyph.ChevronRight, false))
                ToggleSlide();
            if (ImGui.IsItemHovered())
                RailTooltip(at, (collapsed ? "Slide the Navigator out" : "Slide the Navigator away, for more map") + "\nKey: N");
        }

        /// <summary>A tooltip to the left of the icon at <paramref name="icon"/>, where it covers none of the others.</summary>
        private static void RailTooltip(Vector2 icon, string text)
        {
            ImGui.SetNextWindowPos(icon - new Vector2(RailPad + 4f, 0f), ImGuiCond.Always, new Vector2(1f, 0f));
            PlainText.Tooltip(text);
        }

        /// <summary>One icon of the rail; lit, it is tinted with an accent edge on the screen's side, as the function bar's are on theirs.</summary>
        private static bool RailIcon(string id, Vector2 p, Kit.Glyph glyph, bool lit)
        {
            var size = new Vector2(RailColumn, RailButton);
            ImGui.SetCursorScreenPos(p);
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (lit)
            {
                dl.AddRectFilled(p, p + size, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.24f : 0.16f)), 8f);
                dl.AddRectFilled(p + new Vector2(RailColumn - 3, 8), p + new Vector2(RailColumn, RailButton - 8), Kit.U32(Kit.Accent), 1.5f);
            }
            else if (hover)
                dl.AddRectFilled(p, p + size, Kit.U32(ImGui.IsItemActive() ? Kit.Line : Kit.SurfaceHover), 8f);
            Kit.DrawGlyph(dl, glyph, p + size * 0.5f, 17f, Kit.U32(lit ? Kit.Accent : hover ? Kit.Text : Kit.Muted));
            return clicked;
        }

        /// <summary>How many of your colonies and ships are short of something, in every known system; null when none is.</summary>
        private static string? Troubled(IClientGalaxy galaxy)
        {
            int count = Trees(galaxy).Sum(tree => tree.Trouble.Count);
            return count == 0 ? null : $"{count} short of food, water or power";
        }

        /// <summary>Hostile ships in sight and contacts painting you, in every known system; null when there are none.</summary>
        private static string? Threats(IClientGalaxy galaxy)
        {
            int hostile = 0, painting = 0;
            foreach (var tree in Trees(galaxy))
                foreach (var (e, contact) in tree.Contacts)
                {
                    if (contact.PaintingUs) painting++;
                    if (SectionOf(e, contact) == ContactSection.Hostile || contact is { Tracked: true, IsGhost: false } && e.Relation == OwnerRelation.Hostile) hostile++;
                }
            var words = new List<string>();
            if (hostile > 0) words.Add($"{hostile} hostile in sight");
            if (painting > 0) words.Add($"{painting} painting you with active sensors");
            return words.Count == 0 ? null : string.Join("\n", words);
        }

        private static IEnumerable<SystemTree> Trees(IClientGalaxy galaxy)
        {
            foreach (var summary in galaxy.KnownSystems)
                if (galaxy.GetSystem(summary.SystemId) is { } system)
                    yield return TreeFor(system);
        }

        // ---- The list --------------------------------------------------------------------------------

        /// <summary>What the list holds and the search over the tree. Laid out at the full width, however far it is slid out.</summary>
        private void DisplayList(IClientGalaxy galaxy, float height)
        {
            var origin = ImGui.GetCursorScreenPos();
            const float inner = ListWidth - ListPad * 2f;
            var filter = Array.Find(_filters, f => f.Show == _show);
            Kit.TextAt(origin + new Vector2(ListPad + 2f, 11f), filter.Title, Kit.Text, Kit.TitlePx);
            if (_folds.Count > 0)
            {
                ImGui.SetCursorScreenPos(origin + new Vector2(ListPad + inner - 24f, 9f));
                if (Kit.IconButton("##nav-refold", Kit.Glyph.Contract, "Fold the list back to where your colonies and ships are"))
                    _folds.Clear();
            }
            if (_show == Show.Asteroids)
            {
                string sort = _rockSort switch { RockSort.Size => "Largest first", RockSort.Name => "By name", _ => "Nearest the star first" };
                ImGui.SetCursorScreenPos(origin + new Vector2(ListPad + inner - Kit.Measure(sort, Kit.SmallPx).X - (_folds.Count > 0 ? 32f : 4f), 14f));
                if (Kit.Link(sort + "##nav-rock-sort", Kit.Accent, Kit.SmallPx))
                    _rockSort = (RockSort)(((int)_rockSort + 1) % 3);
                Kit.Tip("Click to sort by distance, size or name");
            }

            ImGui.SetCursorScreenPos(origin + new Vector2(ListPad, 40f));
            Kit.PushBody();
            Kit.PushInherited();
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(28f, 5f));
            ImGui.SetNextItemWidth(_search.Length > 0 ? inner - 28f : inner);
            ImGui.InputTextWithHint("##nav-search", "Search by name", ref _search, 64);
            ImGui.PopStyleVar();
            var box = ImGui.GetItemRectMin();
            float boxHeight = ImGui.GetItemRectSize().Y;
            Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.Search, box + new Vector2(15f, boxHeight * 0.5f), 12f, Kit.U32(Kit.Faint));
            if (_search.Length > 0)
            {
                ImGui.SetCursorScreenPos(new Vector2(origin.X + ListPad + inner - 24f, box.Y + (boxHeight - 24f) * 0.5f));
                if (Kit.IconButton("##nav-search-clear", Kit.Glyph.Cross, "Clear the search"))
                    _search = "";
            }

            ImGui.SetCursorScreenPos(origin + new Vector2(ListPad - 4f, HeadHeight));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 8f);
            if (ImGui.BeginChild("##nav-tree", new Vector2(inner + 8f, height - HeadHeight - 6f)))
            {
                _rows = 0;
                switch (_show)
                {
                    case Show.Fleets: DisplayFleets(galaxy); break;
                    case Show.Asteroids: DisplayAsteroids(galaxy); break;
                    case Show.Contacts: DisplayContacts(galaxy); break;
                    default: DisplaySystems(galaxy); break;
                }
                if (_rows == 0)
                {
                    ImGui.SetCursorPos(new Vector2(6f, 4f));
                    Kit.Small(_search.Trim().Length > 0 ? "Nothing by that name here."
                        : _show == Show.Contacts ? "Your sensors have picked up nothing." : $"No {filter.Title.ToLowerInvariant()} known yet.");
                }
                _treeHeight = ImGui.GetCursorPosY();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            Kit.PopInherited();
            Kit.PopFont();
        }

        enum RowClick { None, Select, Toggle, Menu }

        /// <summary>
        /// One row of the tree: a fold arrow when <paramref name="open"/> is not null, its glyph (a section's heading has none, and
        /// is small), its name and at the right end a note and a warning mark. A click on the arrow or a double click folds; anywhere else selects.
        /// </summary>
        private RowClick Row(string id, int depth, Kit.Glyph? glyph, float glyphPx, Vector4 colour, string name, Vector4 ink,
            bool selected, bool? open, string? note = null, Vector4? noteColour = null, Vector4? warning = null)
        {
            _rows++;
            var p = ImGui.GetCursorScreenPos();
            var size = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), RowHeight);
            ImGui.InvisibleButton(id, size);
            float x = p.X + depth * IndentStep;

            var click = RowClick.None;
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                bool fold = open != null && (ImGui.GetIO().MousePos.X < x + ArrowColumn || ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left));
                click = fold ? RowClick.Toggle : RowClick.Select;
            }
            else if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                click = RowClick.Menu;
            if (!ImGui.IsItemVisible())
                return click;

            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (selected)
                dl.AddRectFilled(p, p + size, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.26f : 0.18f)), 5f);
            else if (hover)
                dl.AddRectFilled(p, p + size, Kit.U32(Kit.SurfaceHover), 5f);

            // A line down from each row this one is under.
            for (int i = 0; i < depth; i++)
            {
                float guide = MathF.Floor(p.X + i * IndentStep + ArrowColumn * 0.5f) + 0.5f;
                dl.AddLine(new Vector2(guide, p.Y), new Vector2(guide, p.Y + RowHeight), Kit.U32(Kit.Alpha(Kit.Line, 0.7f)), 1f);
            }

            float mid = p.Y + RowHeight * 0.5f;
            if (open is { } isOpen)
                Kit.DrawGlyph(dl, isOpen ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, new Vector2(x + ArrowColumn * 0.5f, mid), 8f, Kit.U32(hover ? Kit.Text : Kit.Faint));
            if (glyph is { } kind)
                Kit.DrawGlyph(dl, kind, new Vector2(x + ArrowColumn + GlyphColumn * 0.5f - 1f, mid), glyphPx, Kit.U32(colour));

            float right = p.X + size.X - 6f;
            if (warning is { } mark)
            {
                Kit.DrawGlyph(dl, Kit.Glyph.Warning, new Vector2(right - 6f, mid), 12f, Kit.U32(mark));
                right -= 18f;
            }
            if (note != null)
            {
                var noteSize = Kit.Measure(note, Kit.SmallPx);
                Kit.TextAt(new Vector2(right - noteSize.X, mid - noteSize.Y * 0.5f), note, noteColour ?? Kit.Faint, Kit.SmallPx);
                right -= noteSize.X + 6f;
            }
            float left = x + ArrowColumn + (glyph == null ? 4f : GlyphColumn);
            float px = glyph == null ? Kit.SmallPx : Kit.BodyPx;
            Kit.TextFit(new Vector2(left, mid - Kit.Measure(name, px).Y * 0.5f), name, right - left, selected || hover ? Kit.Text : ink, px);
            return click;
        }

        /// <summary>Whether a row is unfolded: as the player left it, else <paramref name="startsOpen"/>; always while the list is narrowed.</summary>
        private bool IsOpen(string key, bool startsOpen, bool narrowed)
            => narrowed || (_folds.TryGetValue(key, out bool open) ? open : startsOpen);

        /// <summary>Brings a selection made elsewhere (the map, the breadcrumb) into view once. Call after its row is drawn.</summary>
        private void ScrollToSelected(int id)
        {
            if (_scrolledTo == id)
                return;
            _scrolledTo = id;
            if (!ImGui.IsItemVisible())
                ImGui.SetScrollHereY(0.5f);
        }

        // ---- Systems and bodies ----------------------------------------------------------------------

        /// <summary>One system's entities arranged by what they orbit or sit on. Built again when the system's version changes.</summary>
        sealed class SystemTree
        {
            public int Version;
            public readonly Dictionary<int, EntitySnapshot> Nodes = new();
            public readonly List<int> Roots = new();
            public readonly Dictionary<int, List<int>> Children = new();

            /// <summary>Nodes with an owned colony or ship at or below them; these start open.</summary>
            public readonly HashSet<int> HoldsOwned = new();

            /// <summary>What is wrong with each colony or ship of yours that is short of something.</summary>
            public readonly Dictionary<int, string> Trouble = new();

            /// <summary>Nodes with one of those at or below them: folded, they carry its mark.</summary>
            public readonly HashSet<int> HoldsTrouble = new();

            /// <summary>What the faction's sensors hold here that is not a body: ships and missiles, live or lost, and others' colonies.</summary>
            public readonly List<(EntitySnapshot Entity, ContactView Contact)> Contacts = new();

            /// <summary>The asteroids by section, in the order of <see cref="RocksSort"/>; made when the list first asks.</summary>
            public Dictionary<RockSection, List<Rock>>? Rocks;
            public RockSort RocksSort;
        }

        static readonly Dictionary<string, SystemTree> s_trees = new();

        /// <summary>Systems that have been on the map; their trees start open.</summary>
        readonly HashSet<string> _seen = new();

        private void DisplaySystems(IClientGalaxy galaxy)
        {
            string search = _search.Trim();
            bool narrowed = _show != Show.All || search.Length > 0;

            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                var tree = TreeFor(system);

                HashSet<int>? keep = null;
                if (narrowed)
                {
                    keep = new HashSet<int>();
                    foreach (var root in tree.Roots)
                        Keep(tree, root, search, keep);
                    if (keep.Count == 0 && !Matches(summary.Name, search))
                        continue;
                    if (keep.Count == 0)
                        keep = null;
                }

                if (SystemRow(summary, narrowed, tree.Trouble.Count > 0))
                    DisplayGroup(tree, tree.Roots, -1, summary.SystemId, keep, narrowed, 1);
            }
        }

        /// <summary>A system's row, over whatever the list holds of it. Returns whether it is unfolded.</summary>
        private bool SystemRow(SystemSummary summary, bool narrowed, bool alarming, bool startsOpen = false)
        {
            bool viewed = _uiState.SelectedStarSystemId == summary.SystemId;
            string key = "sys-" + summary.SystemId;
            // A system stays open once it has been on the map, so the rows do not jump when another is clicked.
            if (viewed)
                _seen.Add(summary.SystemId);
            bool open = IsOpen(key, startsOpen || _seen.Contains(summary.SystemId), narrowed);

            var click = Row("##nav-" + key, 0, Kit.Glyph.Galaxy, 13f, viewed ? Kit.Accent : Kit.Muted, summary.Name, Kit.Text, false, open,
                viewed ? "on the map" : null, Kit.Accent, !open && alarming ? Kit.Danger : null);
            if (_show is not (Show.Asteroids or Show.Contacts))
                TutorialHighlight.Item("selector-section:Celestial Bodies");
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(viewed ? $"{summary.Name}: the map is showing this system" : $"{summary.Name}: click to show it on the map");
            if (click == RowClick.Select)
                _uiState.SetActiveSystem(summary.SystemId);
            else if (click == RowClick.Toggle && !narrowed)
                _folds[key] = !open;
            return open;
        }

        /// <summary>A heading over some of a system's rows, with how many. The whole of it folds. Returns whether it is unfolded.</summary>
        private bool SectionRow(string key, string title, int count, bool startsOpen, bool narrowed, Vector4? ink = null)
        {
            bool open = IsOpen(key, startsOpen, narrowed);
            if (Row("##nav-" + key, 1, null, 0f, Kit.Muted, title, ink ?? Kit.Muted, false, open, count.ToString("N0")) is RowClick.Select or RowClick.Toggle && !narrowed)
                _folds[key] = !open;
            return open;
        }

        private static SystemTree TreeFor(IClientSystem system)
        {
            if (s_trees.TryGetValue(system.SystemId, out var cached) && cached.Version == system.Version)
                return cached;

            var tree = new SystemTree { Version = system.Version };
            foreach (var e in system.Entities)
            {
                if (Array.IndexOf(_bodyKinds, e.Kind) >= 0 || e.Kind == BodyKind.Colony || e.Kind == BodyKind.Ship)
                    tree.Nodes[e.Id] = e;
                if (Array.IndexOf(_bodyKinds, e.Kind) < 0 && e.GetView<ContactView>() is { } contact)
                    tree.Contacts.Add((e, contact));
            }
            tree.Contacts.Sort((a, b) => a.Contact.PaintingUs != b.Contact.PaintingUs ? b.Contact.PaintingUs.CompareTo(a.Contact.PaintingUs)
                : string.Compare(NameOf(a.Entity), NameOf(b.Entity), StringComparison.CurrentCulture));

            var parents = new Dictionary<int, int>();
            foreach (var e in tree.Nodes.Values)
            {
                int? parentId = Navigation.ParentOf(e);
                if (parentId is { } pid && pid != e.Id && tree.Nodes.ContainsKey(pid))
                {
                    parents[e.Id] = pid;
                    if (!tree.Children.TryGetValue(pid, out var list))
                        tree.Children[pid] = list = new List<int>();
                    list.Add(e.Id);
                }
                else
                {
                    tree.Roots.Add(e.Id);
                }
            }

            Sort(tree, tree.Roots);
            foreach (var list in tree.Children.Values)
                Sort(tree, list);

            foreach (var e in tree.Nodes.Values)
            {
                if (e.Relation != OwnerRelation.Owned || (e.Kind != BodyKind.Colony && e.Kind != BodyKind.Ship))
                    continue;
                MarkUp(tree.HoldsOwned, e.Id);
                if (TroubleOf(e) is { } trouble)
                {
                    tree.Trouble[e.Id] = trouble;
                    MarkUp(tree.HoldsTrouble, e.Id);
                }
            }

            s_trees[system.SystemId] = tree;
            return tree;

            void MarkUp(HashSet<int> marked, int id)
            {
                int guard = 0;
                while (marked.Add(id) && parents.TryGetValue(id, out var up) && guard++ < 64)
                    id = up;
            }
        }

        /// <summary>Colonies first, then ships by name, then bodies inner to outer.</summary>
        private static void Sort(SystemTree tree, List<int> ids)
        {
            ids.Sort((a, b) =>
            {
                var ea = tree.Nodes[a];
                var eb = tree.Nodes[b];
                int ra = Rank(ea.Kind), rb = Rank(eb.Kind);
                if (ra != rb) return ra.CompareTo(rb);
                if (ra == 2)
                {
                    double da = ea.GetView<OrbitView>()?.SemiMajorAxisKm ?? double.MaxValue;
                    double db = eb.GetView<OrbitView>()?.SemiMajorAxisKm ?? double.MaxValue;
                    if (da != db) return da.CompareTo(db);
                }
                return string.Compare(NameOf(ea), NameOf(eb), StringComparison.CurrentCulture);
            });

            static int Rank(BodyKind kind) => kind switch
            {
                BodyKind.Colony => 0,
                BodyKind.Ship => 1,
                _ => 2,
            };
        }

        /// <summary>Adds <paramref name="id"/> to <paramref name="keep"/> when it or anything below it passes the chip and the search.</summary>
        private bool Keep(SystemTree tree, int id, string search, HashSet<int> keep)
        {
            bool any = false;
            if (tree.Children.TryGetValue(id, out var children))
            {
                foreach (var child in children)
                    any |= Keep(tree, child, search, keep);
            }

            var e = tree.Nodes[id];
            bool chip = _show switch
            {
                Show.Mine => e.Relation == OwnerRelation.Owned && (e.Kind == BodyKind.Colony || e.Kind == BodyKind.Ship),
                Show.Colonies => e.Kind == BodyKind.Colony,
                Show.Ships => e.Kind == BodyKind.Ship,
                _ => true,
            };
            if (chip && Matches(NameOf(e), search))
                any = true;

            if (any)
                keep.Add(id);
            return any;
        }

        private static bool Matches(string name, string search)
            => search.Length == 0 || name.Contains(search, StringComparison.CurrentCultureIgnoreCase);

        /// <summary>
        /// Draws a sibling list. Two or more shown asteroids fold into one "Asteroids (N)" node after the other siblings.
        /// A body the map's filter hides is skipped and its children take its place.
        /// </summary>
        private void DisplayGroup(SystemTree tree, List<int> ids, int parentId, string systemId, HashSet<int>? keep, bool narrowed, int depth)
        {
            var prefs = SystemViewPreferences.GetInstance();
            int rockCount = 0;
            if (prefs.ShouldDisplay("map", UserOrbitSettings.OrbitBodyType.Asteroid))
            {
                foreach (var id in ids)
                    if (tree.Nodes[id].Kind == BodyKind.Asteroid && (keep == null || keep.Contains(id)))
                        rockCount++;
            }
            bool fold = rockCount >= 2;

            foreach (var id in ids)
            {
                if (fold && tree.Nodes[id].Kind == BodyKind.Asteroid)
                    continue;
                DisplayNode(tree, id, systemId, keep, narrowed, prefs, depth);
            }

            if (!fold)
                return;
            string key = $"rocks-{systemId}-{parentId}";
            bool open = IsOpen(key, false, narrowed);
            // The whole row folds it: there is nothing to select.
            if (Row("##nav-" + key, depth, Kit.Glyph.Pick, 12f, EntityCard.ColourOf(UserOrbitSettings.OrbitBodyType.Asteroid), "Asteroids", BodyInk,
                    false, open, rockCount.ToString()) is RowClick.Select or RowClick.Toggle && !narrowed)
                _folds[key] = !open;
            if (open)
            {
                foreach (var id in ids)
                    if (tree.Nodes[id].Kind == BodyKind.Asteroid)
                        DisplayNode(tree, id, systemId, keep, narrowed, prefs, depth + 1);
            }
        }

        /// <summary>A row's name when it is neither selected nor yours.</summary>
        static readonly Vector4 BodyInk = Vector4.Lerp(Kit.Muted, Kit.Text, 0.55f);

        private void DisplayNode(SystemTree tree, int id, string systemId, HashSet<int>? keep, bool narrowed, SystemViewPreferences prefs, int depth)
        {
            if (keep != null && !keep.Contains(id))
                return;

            var e = tree.Nodes[id];
            tree.Children.TryGetValue(id, out var children);
            bool hasChildren = children != null && (keep == null || children.Any(keep.Contains));

            bool isBody = Array.IndexOf(_bodyKinds, e.Kind) >= 0;
            if (isBody && !prefs.ShouldDisplay("map", UserOrbitSettings.FromBodyKind(e.Kind)))
            {
                if (hasChildren)
                    DisplayGroup(tree, children!, id, systemId, keep, narrowed, depth);
                return;
            }

            string key = $"{systemId}-{id}";
            bool owned = e.Relation == OwnerRelation.Owned;
            bool open = hasChildren && IsOpen(key, e.Kind == BodyKind.Star || tree.HoldsOwned.Contains(id), narrowed);
            tree.Trouble.TryGetValue(id, out var trouble);
            bool marked = trouble != null || (!open && tree.HoldsTrouble.Contains(id));
            var contact = e.GetView<ContactView>();
            string? note = contact is { IsGhost: true } ? "ghost" : contact is { Tracked: true } ? "tracked"
                : hasChildren && !open ? children!.Count.ToString() : null;

            var type = UserOrbitSettings.FromBodyKind(e.Kind);
            float glyphPx = e.Kind switch
            {
                BodyKind.Star => 15f,
                BodyKind.Planet => 14f,
                BodyKind.Moon => 9f,
                BodyKind.DwarfPlanet => 11f,
                _ => 12f,
            };
            // What is not yours is dimmed; an enemy is red.
            var colour = isBody || owned ? EntityCard.ColourOf(type) : e.Relation == OwnerRelation.Hostile ? Kit.Danger : Kit.Faint;
            var ink = isBody ? BodyInk : owned ? Kit.Text : Kit.Muted;
            bool selected = IsSelected(e);
            var click = Row("##nav-" + key, depth, EntityCard.GlyphOf(type), glyphPx, colour, NameOf(e), ink, selected, hasChildren ? open : null,
                note, null, marked ? Kit.Danger : null);
            if (selected)
                ScrollToSelected(id);

            switch (e.Kind)
            {
                case BodyKind.Colony: TutorialHighlight.Item("selector-colony", id); break;
                case BodyKind.Ship: TutorialHighlight.Item("selector-ship", id); break;
                default: TutorialHighlight.Item("selector-body", id); break;
            }
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(trouble != null ? Tooltip(e) + "\n" + trouble
                    : marked ? Tooltip(e) + "\nSomething of yours here is short of food, water or power." : Tooltip(e));

            if (click == RowClick.Toggle && !narrowed)
                _folds[key] = !open;
            else
                SelectOrMenu(click, e, systemId);

            if (open)
                DisplayGroup(tree, children!, id, systemId, keep, narrowed, depth + 1);
        }

        /// <summary>A row's click on something in space: select it, or open the map's menu for it.</summary>
        private void SelectOrMenu(RowClick click, EntitySnapshot e, string systemId)
        {
            if (click == RowClick.Select)
            {
                _scrolledTo = e.Id;
                Navigation.Select(e, systemId);
            }
            else if (click == RowClick.Menu)
            {
                if (_uiState.SelectedStarSystemId != systemId)
                    _uiState.SetActiveSystem(systemId);
                _uiState.RequestMapContextMenu(e.Id);
            }
        }

        private static bool IsSelected(EntitySnapshot e) => _uiState.LastClickedEntity?.Id == e.Id;

        /// <summary>What is wrong with a colony or ship of yours, one line each, or null when nothing is: short of food, water or power.</summary>
        private static string? TroubleOf(EntitySnapshot e)
        {
            var lines = new List<string>();
            if (e.GetView<ColonyNeedsView>() is { } needs)
            {
                if (needs.FoodShort) lines.Add("Short of food");
                if (needs.WaterShort) lines.Add("Short of water");
            }
            if (e.GetView<ColonyPowerView>() is { } colonyPower && colonyPower.Demand_kW > colonyPower.Generation_kW)
                lines.Add("Short of power");
            if (e.GetView<ShipPowerView>() is { } shipPower && shipPower.Demand_kW > shipPower.Generation_kW)
                lines.Add("Short of power");
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        private static string Tooltip(EntitySnapshot e)
        {
            string kind = UserOrbitSettings.OrbitBodyTypeTooltips[(int)UserOrbitSettings.FromBodyKind(e.Kind)].TrimEnd('s');
            string owner = e.Kind is BodyKind.Colony or BodyKind.Ship
                ? e.Relation == OwnerRelation.Owned ? ", yours" : $", {e.Relation.ToString().ToLowerInvariant()}"
                : "";
            string fleet = e.Kind == BodyKind.Ship && FleetOf(e.Id) is { } name ? $"\nFleet: {name}" : "";
            string action = "Click to select it and open its details.";
            string ghost = e.GetView<ContactView>() is { IsGhost: true } lost && _uiState.GameClient?.Galaxy?.Time is { } time
                ? $"\n{SensorContactPanel.GhostTag(lost, time.GameDateTime)}: where it should be by now" : "";
            return $"{NameOf(e)} ({kind}{owner}){fleet}{ghost}\n{action} Right-click for actions.";
        }

        private static string? FleetOf(int shipId)
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return null;
            foreach (var fleet in galaxy.Fleets)
                if (FleetOf(fleet, shipId) is { } name)
                    return name;
            return null;
        }

        private static string? FleetOf(FleetSnapshot fleet, int shipId)
        {
            foreach (var ship in fleet.Ships)
                if (ship.Id == shipId)
                    return fleet.Name;
            foreach (var sub in fleet.SubFleets)
                if (FleetOf(sub, shipId) is { } name)
                    return name;
            return null;
        }

        private static string NameOf(EntitySnapshot e) => e.GetView<NameView>()?.Name ?? "";

        // ---- Asteroids -------------------------------------------------------------------------------

        enum RockSort { Distance, Size, Name }
        enum RockSection { Threat, Yours, Surveyed, Unsurveyed }

        /// <summary>One asteroid of the list: how far from its star, how wide, and what stands at the end of its row.</summary>
        sealed record Rock(EntitySnapshot Entity, double DistanceM, double DiameterM, string? State);

        RockSort _rockSort = RockSort.Distance;

        /// <summary>
        /// Every system's asteroids, whether or not the map's filter shows them: any that is being tracked as a threat, those your
        /// colonies and ships are at, then by survey. There are hundreds, so a row out of view is only a gap of its height.
        /// </summary>
        private void DisplayAsteroids(IClientGalaxy galaxy)
        {
            string search = _search.Trim();
            bool narrowed = search.Length > 0;
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                if (galaxy.GetSystem(summary.SystemId) is not { } system)
                    continue;
                var tree = TreeFor(system);
                var sections = RocksOf(tree);
                if (!sections.Values.Any(rocks => rocks.Any(r => Matches(NameOf(r.Entity), search))))
                    continue;
                if (!SystemRow(summary, narrowed, sections.ContainsKey(RockSection.Threat)))
                    continue;

                foreach (var section in Enum.GetValues<RockSection>())
                {
                    if (!sections.TryGetValue(section, out var all))
                        continue;
                    var rocks = narrowed ? all.Where(r => Matches(NameOf(r.Entity), search)).ToList() : all;
                    if (rocks.Count == 0)
                        continue;
                    string title = section switch
                    {
                        RockSection.Threat => "Tracked as a threat",
                        RockSection.Yours => "Where you are",
                        RockSection.Surveyed => "Surveyed",
                        _ => "Not surveyed",
                    };
                    if (!SectionRow($"rocks-{summary.SystemId}-{section}", title, rocks.Count, true, narrowed, section == RockSection.Threat ? Kit.Danger : null))
                        continue;
                    foreach (var rock in rocks)
                        DisplayRock(tree, rock, section, summary.SystemId);
                }
            }
        }

        private Dictionary<RockSection, List<Rock>> RocksOf(SystemTree tree)
        {
            if (tree.Rocks != null && tree.RocksSort == _rockSort)
                return tree.Rocks;
            var sections = new Dictionary<RockSection, List<Rock>>();
            foreach (var e in tree.Nodes.Values)
            {
                if (e.Kind != BodyKind.Asteroid)
                    continue;
                var survey = e.GetView<GeoSurveyView>();
                var doom = e.GetView<DoomBodyView>();
                var section = doom != null ? RockSection.Threat : tree.HoldsOwned.Contains(e.Id) ? RockSection.Yours
                    : GeoSurveyUi.HasRecon(survey) ? RockSection.Surveyed : RockSection.Unsurveyed;
                string under = GeoSurveyUi.StageProgressText(survey);
                string? state = doom != null ? doom.OutcomeText : under.Length > 0 ? "survey " + under : null;
                if (!sections.TryGetValue(section, out var rocks))
                    sections[section] = rocks = new List<Rock>();
                rocks.Add(new Rock(e, e.GetView<OrbitView>()?.SemiMajorAxisM ?? double.MaxValue, (e.GetView<MassVolumeView>()?.RadiusMetres ?? 0) * 2, state));
            }
            foreach (var rocks in sections.Values)
                rocks.Sort((a, b) =>
                {
                    int order = _rockSort switch
                    {
                        RockSort.Distance => a.DistanceM.CompareTo(b.DistanceM),
                        RockSort.Size => b.DiameterM.CompareTo(a.DiameterM),
                        _ => 0,
                    };
                    return order != 0 ? order : string.Compare(NameOf(a.Entity), NameOf(b.Entity), StringComparison.CurrentCulture);
                });
            tree.Rocks = sections;
            tree.RocksSort = _rockSort;
            return sections;
        }

        private void DisplayRock(SystemTree tree, Rock rock, RockSection section, string systemId)
        {
            var e = rock.Entity;
            _rows++;
            bool selected = IsSelected(e);
            if (!selected && !ImGui.IsRectVisible(new Vector2(1f, RowHeight)))
            {
                ImGui.Dummy(new Vector2(1f, RowHeight));
                return;
            }

            string distance = rock.DistanceM < double.MaxValue ? Stringify.Distance(rock.DistanceM, "#,0.00") : "";
            string size = rock.DiameterM > 0 ? Stringify.Distance(rock.DiameterM, "#,0.#") : "";
            var click = Row($"##nav-rock-{systemId}-{e.Id}", 2, Kit.Glyph.Pick, 11f,
                section == RockSection.Threat ? Kit.Danger : EntityCard.ColourOf(UserOrbitSettings.OrbitBodyType.Asteroid), NameOf(e), BodyInk, selected, null,
                rock.State ?? (_rockSort == RockSort.Size ? size : distance), section == RockSection.Threat ? Kit.Danger : rock.State != null ? Kit.Accent : null,
                tree.HoldsTrouble.Contains(e.Id) ? Kit.Danger : null);
            if (selected)
                ScrollToSelected(e.Id);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(RockTooltip(tree, rock, distance, size));
            SelectOrMenu(click, e, systemId);
        }

        private static string RockTooltip(SystemTree tree, Rock rock, string distance, string size)
        {
            var e = rock.Entity;
            var survey = e.GetView<GeoSurveyView>();
            var lines = new List<string> { NameOf(e) };
            if (size.Length > 0 || distance.Length > 0)
                lines.Add(string.Join(", ", new[] { size.Length > 0 ? size + " across" : "", distance.Length > 0 ? distance + " from its star" : "" }.Where(t => t.Length > 0)));
            if (e.GetView<DoomBodyView>() is { } doom)
                lines.Add($"Chance of hitting {doom.TargetName}: {doom.ChanceText}");
            lines.Add("Survey: " + GeoSurveyUi.Summary(survey));
            if (GeoSurveyUi.ShowMinerals(survey) && e.GetView<MineralDepositsView>() is { } found && found.Deposits.Count > 0)
                lines.Add("Minerals: " + string.Join(", ", found.Deposits.OrderByDescending(d => d.Amount).Select(d => d.Name).Distinct().Take(4)));
            if (tree.Children.TryGetValue(e.Id, out var here))
                lines.Add("Here: " + string.Join(", ", here.Take(4).Select(id => NameOf(tree.Nodes[id]))) + (here.Count > 4 ? $" and {here.Count - 4} more" : ""));
            lines.Add("Click to select it and open its details. Right-click for actions.");
            return string.Join("\n", lines);
        }

        // ---- Sensor contacts -------------------------------------------------------------------------

        enum ContactSection { Tracked, Hostile, Others, Lost, Colonies }

        private static ContactSection SectionOf(EntitySnapshot e, ContactView contact)
            => contact.Tracked ? ContactSection.Tracked
                : contact.IsGhost ? ContactSection.Lost
                : e.Kind == BodyKind.Colony ? ContactSection.Colonies
                : e.Relation == OwnerRelation.Hostile ? ContactSection.Hostile
                : ContactSection.Others;

        /// <summary>What the sensors hold in every system: the contacts you track, hostile ones, the others, those lost, and others' colonies.</summary>
        private void DisplayContacts(IClientGalaxy galaxy)
        {
            string search = _search.Trim();
            bool narrowed = search.Length > 0;
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                if (galaxy.GetSystem(summary.SystemId) is not { } system)
                    continue;
                var tree = TreeFor(system);
                var sections = tree.Contacts.Where(c => Matches(NameOf(c.Entity), search)).ToLookup(c => SectionOf(c.Entity, c.Contact));
                if (sections.Count == 0)
                    continue;
                if (!SystemRow(summary, narrowed, sections.Contains(ContactSection.Hostile), startsOpen: true))
                    continue;

                foreach (var section in Enum.GetValues<ContactSection>())
                {
                    int count = sections[section].Count();
                    if (count == 0)
                        continue;
                    string title = section switch
                    {
                        ContactSection.Tracked => "Tracked",
                        ContactSection.Hostile => "Hostile",
                        ContactSection.Others => "Others in sight",
                        ContactSection.Lost => "Lost, place predicted",
                        _ => "Colonies",
                    };
                    if (!SectionRow($"contacts-{summary.SystemId}-{section}", title, count, section != ContactSection.Colonies, narrowed,
                            section == ContactSection.Hostile ? Kit.Danger : null))
                        continue;
                    foreach (var (e, contact) in sections[section])
                        DisplayContact(tree, e, contact, summary.SystemId, system.DateTime);
                }
            }
        }

        private void DisplayContact(SystemTree tree, EntitySnapshot e, ContactView contact, string systemId, DateTime now)
        {
            // The most pressing thing about it: that it lights us up, how long it has been gone, that only its bearing is known,
            // else the body it is at.
            string? note = contact.PaintingUs ? "painting you"
                : contact.IsGhost ? SensorContactPanel.Age(now - contact.LastDetection)
                : !contact.RangeKnown ? "bearing only"
                : Navigation.ParentOf(e) is { } at && tree.Nodes.TryGetValue(at, out var body) && body.Kind != BodyKind.Star ? "at " + NameOf(body) : null;
            var colour = e.Relation switch
            {
                OwnerRelation.Hostile => Kit.Danger,
                OwnerRelation.Friendly => Kit.Success,
                _ => Kit.Muted,
            };
            if (contact.IsGhost)
                colour = Kit.Alpha(colour, 0.5f);
            var glyph = e.Kind == BodyKind.Unknown ? Kit.Glyph.Scan : EntityCard.GlyphOf(UserOrbitSettings.FromBodyKind(e.Kind));
            bool selected = IsSelected(e);
            var click = Row($"##nav-contact-{systemId}-{e.Id}", 2, glyph, 12f, colour, NameOf(e), contact.IsGhost ? Kit.Muted : BodyInk, selected, null,
                note, contact.PaintingUs ? Kit.Danger : null);
            if (selected)
                ScrollToSelected(e.Id);
            TutorialHighlight.Item("selector-ship", e.Id);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip($"{NameOf(e)} ({e.Relation.ToString().ToLowerInvariant()})\n{string.Join("\n", SensorContactPanel.Lines(contact, now))}\n"
                    + "Click to select it and open its details. Right-click for actions.");
            SelectOrMenu(click, e, systemId);
        }

        // ---- Fleets ----------------------------------------------------------------------------------

        private void DisplayFleets(IClientGalaxy galaxy)
        {
            string search = _search.Trim();
            foreach (var fleet in galaxy.Fleets)
            {
                if (search.Length == 0 || FleetMatches(fleet, search))
                    DisplayFleetNode(fleet, search, 0);
            }

            var loose = galaxy.UnattachedShips.Where(s => Matches(s.Name, search)).OrderBy(s => s.Name).ToList();
            if (loose.Count == 0)
                return;
            const string key = "unattached";
            bool open = IsOpen(key, true, search.Length > 0);
            if (Row("##nav-" + key, 0, Kit.Glyph.Box, 12f, Kit.Muted, "Not in a fleet", BodyInk, false, open, open ? null : loose.Count.ToString())
                is RowClick.Select or RowClick.Toggle && search.Length == 0)
                _folds[key] = !open;
            if (open)
            {
                foreach (var ship in loose)
                    DisplayShipNode(ship, isFlagship: false, 1);
            }
        }

        private static bool FleetMatches(FleetSnapshot fleet, string search)
            => Matches(fleet.Name, search)
               || fleet.Ships.Any(s => Matches(s.Name, search))
               || fleet.SubFleets.Any(f => FleetMatches(f, search));

        private void DisplayFleetNode(FleetSnapshot fleet, string search, int depth)
        {
            bool selected = FleetWindow.GetInstance().GetActive() && FleetWindow.GetInstance().SelectedFleetId == fleet.Id;
            string key = "fleet-" + fleet.Id;
            bool? open = fleet.Ships.Count + fleet.SubFleets.Count == 0 ? null : IsOpen(key, true, search.Length > 0);
            var click = Row("##nav-" + key, depth, Kit.Glyph.Flag, 13f, Kit.Accent, fleet.Name, Kit.Text, selected, open,
                open == true ? null : $"{fleet.Ships.Count + fleet.SubFleets.Count}");
            if (click == RowClick.Toggle && search.Length == 0)
                _folds[key] = open != true;
            else if (click == RowClick.Select)
            {
                var ship = fleet.Ships.FirstOrDefault(s => s.Id == fleet.FlagshipId) ?? fleet.Ships.OrderBy(s => s.Name).FirstOrDefault();
                if (ship != null && !string.IsNullOrEmpty(ship.SystemId))
                    Navigation.Focus(ship.Id, ship.SystemId);
                FleetWindow.GetInstance().SelectFleet(fleet.Id);
                FleetWindow.GetInstance().SetActive(true);
            }
            if (ImGui.IsItemHovered())
            {
                void Callback()
                {
                    if (fleet.Orders.Count > 0)
                    {
                        ImGui.Text("Orders:");
                        foreach (var order in fleet.Orders)
                            ImGui.TextUnformatted(order.Name);
                    }
                    else
                    {
                        ImGui.Text("No orders");
                    }
                }

                DisplayHelpers.DescriptiveTooltip(fleet.Name, fleet.OrbitingName ?? "Unknown", "", Callback);
            }

            if (open != true)
                return;

            foreach (var sub in fleet.SubFleets)
            {
                if (search.Length == 0 || FleetMatches(sub, search))
                    DisplayFleetNode(sub, search, depth + 1);
            }

            bool fleetHit = Matches(fleet.Name, search);
            foreach (var ship in fleet.Ships.OrderByDescending(s => s.Id == fleet.FlagshipId).ThenBy(s => s.Name))
            {
                if (fleetHit || Matches(ship.Name, search))
                    DisplayShipNode(ship, ship.Id == fleet.FlagshipId, depth + 1);
            }
        }

        private void DisplayShipNode(ShipSnapshot ship, bool isFlagship, int depth)
        {
            bool selected = _uiState.LastClickedEntity?.Id == ship.Id;
            var click = Row($"##nav-ship-{ship.Id}", depth, Kit.Glyph.Rocket, 12f, EntityCard.ColourOf(UserOrbitSettings.OrbitBodyType.Ship), ship.Name,
                BodyInk, selected, null, isFlagship ? "flagship" : null);
            if (selected)
                ScrollToSelected(ship.Id);
            TutorialHighlight.Item("selector-ship", ship.Id);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip((isFlagship ? $"{ship.Name} (Flagship)" : ship.Name) + "\nClick to select it. Right-click for actions.");
            if (string.IsNullOrEmpty(ship.SystemId))
                return;

            if (click == RowClick.Select)
            {
                _scrolledTo = ship.Id;
                Navigation.Focus(ship.Id, ship.SystemId);
            }
            else if (click == RowClick.Menu)
            {
                if (_uiState.SelectedStarSystemId != ship.SystemId)
                    _uiState.SetActiveSystem(ship.SystemId);
                _uiState.RequestMapContextMenu(ship.Id);
            }
        }
    }
}

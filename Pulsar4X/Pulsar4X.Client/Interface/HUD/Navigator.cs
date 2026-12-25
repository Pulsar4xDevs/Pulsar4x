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
    /// The list at the right edge of the screen, under the status strip: every known system as a tree of its bodies, with colonies and ships
    /// under the body they are at. Search and filter chips narrow it; a click selects, a right-click gives the map's
    /// entity menu.
    /// </summary>
    public class Navigator : UniquePulsarGuiWindow<Navigator>
    {
        enum Show { All, Mine, Colonies, Ships, Fleets }

        static readonly (Show Show, string Label, string Tip)[] _chips =
        {
            (Show.All, "All", "Every body, colony and ship you know of"),
            (Show.Mine, "Mine", "Your colonies and ships, and the bodies they are at"),
            (Show.Colonies, "Colonies", "Every known colony, yours and others'"),
            (Show.Ships, "Ships", "Every known ship, yours and others'"),
            (Show.Fleets, "Fleets", "Your fleets and the ships in them"),
        };

        internal const float Width = 256f;
        const float IndentStep = 12f;

        static readonly BodyKind[] _bodyKinds =
        {
            BodyKind.Star, BodyKind.Planet, BodyKind.DwarfPlanet, BodyKind.Moon, BodyKind.Asteroid, BodyKind.Comet,
        };

        Show _show = Show.All;
        string _search = "";

        private Navigator()
        {
            _flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar
                | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoBackground;
        }

        /// <summary>Test hook: the Fleets chip (true) or All (false).</summary>
        internal void ShowFleets(bool fleets) => _show = fleets ? Show.Fleets : Show.All;

        internal static Navigator GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<Navigator>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new Navigator());
        }

        internal override void Display()
        {
            if (!IsActive || !_uiState.IsGameLoaded) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            var work = ImGui.GetMainViewport();
            // Stops at the log's top when the centred log reaches under it.
            bool logUnder = GameLogWindow.GetInstance().GetActive() && (work.WorkSize.X + DockLayout.LogWidth) / 2 > work.WorkSize.X - Width;
            // Under the status strip, which spans the whole width.
            float top = Math.Max(work.WorkPos.Y, StatusStrip.Bottom);
            float bottom = logUnder ? DockLayout.Bottom : work.WorkPos.Y + work.WorkSize.Y;
            // The entity card shares the right edge under it: stop above the card (its tree scrolls).
            if (EntityCard.ScreenTop is { } cardTop)
                bottom = Math.Min(bottom, cardTop - 8f);
            float maxHeight = Math.Max(120f, bottom - top);

            ImGui.SetNextWindowSize(new Vector2(Width, 0));
            ImGui.SetNextWindowSizeConstraints(new Vector2(Width, 0), new Vector2(Width, maxHeight));
            ImGui.SetNextWindowPos(new Vector2(work.WorkPos.X + work.WorkSize.X - Width, top));
            ImGui.SetNextWindowBgAlpha(0);
            using (var w = Window.Scope("###navigator", _flags))
            {
                if (!w.Visible) return;

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##nav-search", "Search", ref _search, 64);
                DisplayChips();

                float treeMax = maxHeight - ImGui.GetCursorPosY() - ImGui.GetStyle().WindowPadding.Y;
                ImGui.SetNextWindowSizeConstraints(new Vector2(0, 0), new Vector2(float.MaxValue, Math.Max(40f, treeMax)));
                if (ImGui.BeginChild("##nav-tree", new Vector2(-1, 0), ImGuiChildFlags.AutoResizeY))
                {
                    ImGui.PushStyleVar(ImGuiStyleVar.IndentSpacing, IndentStep);
                    if (_show == Show.Fleets)
                        DisplayFleets(galaxy);
                    else
                        DisplaySystems(galaxy);
                    ImGui.PopStyleVar();
                }
                ImGui.EndChild();
            }
        }

        private void DisplayChips()
        {
            var style = ImGui.GetStyle();
            for (int i = 0; i < _chips.Length; i++)
            {
                var (show, label, tip) = _chips[i];
                float width = ImGui.CalcTextSize(label).X + style.FramePadding.X * 2f;
                if (i > 0)
                {
                    ImGui.SameLine(0, 3);
                    if (ImGui.GetContentRegionAvail().X < width)
                        ImGui.NewLine();
                }

                bool on = _show == show;
                if (on)
                    ImGui.PushStyleColor(ImGuiCol.Button, style.Colors[(int)ImGuiCol.ButtonActive]);
                if (ImGui.SmallButton($"{label}##nav-chip"))
                    _show = show;
                if (on)
                    ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(tip);
                if (show == Show.Fleets)
                    TutorialHighlight.Item("selector-section:Fleets");
            }
        }

        // ---- Systems and bodies ----------------------------------------------------------------------

        /// <summary>One system's entities arranged by what they orbit or sit on. Built again when the system's version changes.</summary>
        sealed class SystemTree
        {
            public int Version;
            public readonly Dictionary<int, EntitySnapshot> Nodes = new();
            public readonly List<int> Roots = new();
            public readonly Dictionary<int, List<int>> Children = new();
            public readonly Dictionary<int, string> Labels = new();

            /// <summary>Nodes with an owned colony or ship at or below them; these start open.</summary>
            public readonly HashSet<int> HoldsOwned = new();
        }

        static readonly Dictionary<string, SystemTree> s_trees = new();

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

                bool viewed = _uiState.SelectedStarSystemId == summary.SystemId;
                var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth;
                if (viewed)
                    flags |= ImGuiTreeNodeFlags.Selected;
                if (narrowed)
                    ImGui.SetNextItemOpen(true);
                else if (viewed)
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);

                bool open = ImGui.TreeNodeEx($"{summary.Name}###nav-sys-{summary.SystemId}", flags);
                TutorialHighlight.Item("selector-section:Celestial Bodies");
                TutorialHighlight.Item("selector-section:Fleets");
                if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && !ImGui.IsItemToggledOpen())
                    _uiState.SetActiveSystem(summary.SystemId);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(viewed ? $"{summary.Name}: the map is showing this system" : $"{summary.Name}: click to show it on the map");

                if (open)
                {
                    DisplayGroup(tree, tree.Roots, -1, summary.SystemId, keep, narrowed);
                    ImGui.TreePop();
                }
            }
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
            }

            var parents = new Dictionary<int, int>();
            foreach (var e in tree.Nodes.Values)
            {
                var shortName = UserOrbitSettings.OrbitBodyTypeShortNames[(int)UserOrbitSettings.FromBodyKind(e.Kind)];
                var contact = e.GetView<ContactView>();
                tree.Labels[e.Id] = $"{shortName}  {NameOf(e)}{(contact is { IsGhost: true } ? " (ghost)" : "")}{(contact is { Tracked: true } ? " (tracked)" : "")}";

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
                int id = e.Id;
                int guard = 0;
                while (tree.HoldsOwned.Add(id) && parents.TryGetValue(id, out var up) && guard++ < 64)
                    id = up;
            }

            s_trees[system.SystemId] = tree;
            return tree;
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
        private void DisplayGroup(SystemTree tree, List<int> ids, int parentId, string systemId, HashSet<int>? keep, bool narrowed)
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
                DisplayNode(tree, id, systemId, keep, narrowed, prefs);
            }

            if (!fold)
                return;
            if (narrowed)
                ImGui.SetNextItemOpen(true);
            if (ImGui.TreeNodeEx($"Asteroids ({rockCount})###nav-rocks-{systemId}-{parentId}", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                foreach (var id in ids)
                    if (tree.Nodes[id].Kind == BodyKind.Asteroid)
                        DisplayNode(tree, id, systemId, keep, narrowed, prefs);
                ImGui.TreePop();
            }
        }

        private void DisplayNode(SystemTree tree, int id, string systemId, HashSet<int>? keep, bool narrowed, SystemViewPreferences prefs)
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
                    DisplayGroup(tree, children!, id, systemId, keep, narrowed);
                return;
            }

            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (!hasChildren)
                flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
            if (IsSelected(e))
                flags |= ImGuiTreeNodeFlags.Selected;
            if (narrowed)
                ImGui.SetNextItemOpen(true);
            else if (e.Kind == BodyKind.Star || tree.HoldsOwned.Contains(id))
                ImGui.SetNextItemOpen(true, ImGuiCond.Once);

            bool owned = e.Relation == OwnerRelation.Owned;
            bool dim = !isBody && !owned;
            if (dim)
                ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            if (!tree.Labels.TryGetValue(id, out var label))
                label = NameOf(e);
            bool open = ImGui.TreeNodeEx($"{label}###nav-{systemId}-{id}", flags);
            if (dim)
                ImGui.PopStyleColor();
            string? trouble = owned ? Trouble(e) : null;
            if (trouble != null)
            {
                // A red "!" at the row's right edge; hovering the row says what is wrong.
                var max = ImGui.GetItemRectMax();
                var min = ImGui.GetItemRectMin();
                float width = ImGui.CalcTextSize("!").X;
                ImGui.GetWindowDrawList().AddText(new System.Numerics.Vector2(max.X - width - 4f, min.Y + (max.Y - min.Y - ImGui.GetTextLineHeight()) * 0.5f),
                    ImGui.ColorConvertFloat4ToU32(Styles.BadColor), "!");
            }

            switch (e.Kind)
            {
                case BodyKind.Colony: TutorialHighlight.Item("selector-colony", id); break;
                case BodyKind.Ship: TutorialHighlight.Item("selector-ship", id); break;
                default: TutorialHighlight.Item("selector-body", id); break;
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && !ImGui.IsItemToggledOpen())
                Navigation.Select(e, systemId);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                if (_uiState.SelectedStarSystemId != systemId)
                    _uiState.SetActiveSystem(systemId);
                _uiState.RequestMapContextMenu(id);
            }
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(trouble == null ? Tooltip(e) : Tooltip(e) + "\n" + trouble);

            if (open && hasChildren)
            {
                DisplayGroup(tree, children!, id, systemId, keep, narrowed);
                ImGui.TreePop();
            }
        }

        private static bool IsSelected(EntitySnapshot e) => _uiState.LastClickedEntity?.Id == e.Id;

        /// <summary>What is wrong with a colony or ship of yours, one line each, or null when nothing is: short of food, water or power.</summary>
        private static string? Trouble(EntitySnapshot e)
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

        // ---- Fleets ----------------------------------------------------------------------------------

        private void DisplayFleets(IClientGalaxy galaxy)
        {
            string search = _search.Trim();
            foreach (var fleet in galaxy.Fleets)
            {
                if (search.Length == 0 || FleetMatches(fleet, search))
                    DisplayFleetNode(fleet, search);
            }

            var loose = galaxy.UnattachedShips.Where(s => Matches(s.Name, search)).OrderBy(s => s.Name).ToList();
            if (loose.Count == 0)
                return;
            ImGui.SetNextItemOpen(true, ImGuiCond.Once);
            if (ImGui.TreeNodeEx("Not in a fleet###nav-unattached", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                foreach (var ship in loose)
                    DisplayShipNode(ship, isFlagship: false);
                ImGui.TreePop();
            }
        }

        private static bool FleetMatches(FleetSnapshot fleet, string search)
            => Matches(fleet.Name, search)
               || fleet.Ships.Any(s => Matches(s.Name, search))
               || fleet.SubFleets.Any(f => FleetMatches(f, search));

        private void DisplayFleetNode(FleetSnapshot fleet, string search)
        {
            bool selected = FleetWindow.GetInstance().GetActive() && FleetWindow.GetInstance().SelectedFleetId == fleet.Id;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (selected)
                flags |= ImGuiTreeNodeFlags.Selected;
            if (search.Length > 0)
                ImGui.SetNextItemOpen(true);
            else
                ImGui.SetNextItemOpen(true, ImGuiCond.Once);

            bool open = ImGui.TreeNodeEx($"{fleet.Name}###nav-fleet-{fleet.Id}", flags);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && !ImGui.IsItemToggledOpen())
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

            if (!open)
                return;

            foreach (var sub in fleet.SubFleets)
            {
                if (search.Length == 0 || FleetMatches(sub, search))
                    DisplayFleetNode(sub, search);
            }

            bool fleetHit = Matches(fleet.Name, search);
            foreach (var ship in fleet.Ships.OrderByDescending(s => s.Id == fleet.FlagshipId).ThenBy(s => s.Name))
            {
                if (fleetHit || Matches(ship.Name, search))
                    DisplayShipNode(ship, ship.Id == fleet.FlagshipId);
            }
            ImGui.TreePop();
        }

        private static void DisplayShipNode(ShipSnapshot ship, bool isFlagship)
        {
            string label = isFlagship ? $"⚑ {ship.Name}" : ship.Name;
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (_uiState.LastClickedEntity?.Id == ship.Id)
                flags |= ImGuiTreeNodeFlags.Selected;

            ImGui.TreeNodeEx($"{label}###nav-ship-{ship.Id}", flags);
            TutorialHighlight.Item("selector-ship", ship.Id);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && !string.IsNullOrEmpty(ship.SystemId))
                Navigation.Focus(ship.Id, ship.SystemId);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && !string.IsNullOrEmpty(ship.SystemId))
            {
                if (_uiState.SelectedStarSystemId != ship.SystemId)
                    _uiState.SetActiveSystem(ship.SystemId);
                _uiState.RequestMapContextMenu(ship.Id);
            }
            if (ImGui.IsItemHovered())
                PlainText.Tooltip((isFlagship ? $"{ship.Name} (Flagship)" : ship.Name) + "\nClick to select it. Right-click for actions.");
        }
    }
}

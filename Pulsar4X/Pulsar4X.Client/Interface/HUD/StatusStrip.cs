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
    /// The strip across the top of the screen: the game menu, funds, Officer Comms, back and forward through what was
    /// selected, the breadcrumb of the selection, the clock, and the map tools at the right.
    /// </summary>
    public class StatusStrip : UniquePulsarGuiWindow<StatusStrip>
    {
        /// <summary>Screen y of the strip's bottom edge, for the windows laid out under it.</summary>
        internal static float Bottom { get; private set; }

        const int HistoryLimit = 50;

        readonly List<(string SystemId, int? EntityId)> _back = new();
        readonly List<(string SystemId, int? EntityId)> _forward = new();
        (string SystemId, int? EntityId)? _current;
        bool _jumping;
        string _crumbFilter = "";

        private StatusStrip()
        {
            _flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings
                | ImGuiWindowFlags.AlwaysAutoResize;
        }

        internal static StatusStrip GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<StatusStrip>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new StatusStrip());
        }

        internal override void Display()
        {
            if (!IsActive || !_uiState.IsGameLoaded)
            {
                Bottom = 0;
                return;
            }
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            TrackHistory();

            var work = ImGui.GetMainViewport();
            float width = Math.Max(200f, work.WorkSize.X - Navigator.Width);
            ImGui.SetNextWindowPos(work.WorkPos);
            ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, work.WorkSize.Y * 0.5f));
            using (var w = Window.Scope("###status-strip", _flags))
            {
                if (!w.Visible) return;

                if (ImGui.Button("="))
                    MainMenuItems.GetInstance().ToggleActive();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Game menu: save, load, settings, quit (Esc)");

                ImGui.SameLine();
                DisplayFunds(galaxy);

                ImGui.SameLine();
                DisplayResearch(galaxy);

                ImGui.SameLine();
                DisplayComms(galaxy);

                ImGui.SameLine();
                DisplayLogButton();

                ImGui.SameLine();
                DisplayAlerts(galaxy);

                ImGui.SameLine();
                if (ImGui.SmallButton("Go to...###palette"))
                    CommandPalette.GetInstance().Open();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Find a function, window, system, planet, colony or ship by name (Ctrl+K)");

                ImGui.SameLine();
                ImGui.TextDisabled("|");
                ImGui.SameLine();
                DisplayHistoryButtons();
                ImGui.SameLine();
                DisplayBreadcrumb(galaxy);

                ImGui.SameLine();
                ImGui.TextDisabled("|");
                ImGui.SameLine();
                TimeControl.GetInstance().DrawContent();

                // The map tools, flush right.
                var style = ImGui.GetStyle();
                string[] tools = { "System", "Galaxy", "Factions", "Ruler" };
                float toolsWidth = 0;
                foreach (var tool in tools)
                    toolsWidth += ImGui.CalcTextSize(tool).X + style.FramePadding.X * 2;
                toolsWidth += style.ItemSpacing.X * (tools.Length - 1);
                ImGui.SameLine();
                float right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - toolsWidth;
                if (right > ImGui.GetCursorPosX())
                    ImGui.SetCursorPosX(right);
                MapTool("System", "View objects in the system", SystemWindow.GetInstance().GetActive(), SystemWindow.GetInstance().ToggleActive);
                ImGui.SameLine();
                MapTool("Galaxy", "Galaxy Browser", GalaxyWindow.GetInstance().GetActive(), GalaxyWindow.GetInstance().ToggleActive);
                ImGui.SameLine();
                MapTool("Factions", "Factions: stance and grants", FactionStanceWindow.GetInstance().GetActive(), FactionStanceWindow.GetInstance().ToggleActive);
                ImGui.SameLine();
                MapTool("Ruler", "Measure distance", DistanceRuler.GetInstance().GetActive(), DistanceRuler.GetInstance().ToggleActive);

                Bottom = ImGui.GetWindowPos().Y + ImGui.GetWindowHeight();
            }
        }

        private static void MapTool(string label, string tip, bool open, Action toggle)
        {
            if (open)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.SmallButton($"{label}##map-tool"))
                toggle();
            if (open)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(tip);
        }

        private static void DisplayFunds(IClientGalaxy galaxy)
        {
            var faction = galaxy.Faction;
            if (faction == null) return;

            string text = Stringify.Money(faction.Funds, 0, CultureInfo.CurrentCulture);
            bool negative = faction.Funds < 0;
            if (negative)
                ImGui.PushStyleColor(ImGuiCol.Text, Finances.BannerColour);
            if (ImGui.Selectable($"{text}###corp-funds", false, ImGuiSelectableFlags.None, ImGui.CalcTextSize(text)))
                LedgerWindow.GetInstance().SetActive(true);
            if (negative)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted($"{faction.Name} [{faction.Abbreviation}]");
                if (Finances.BannerText(faction) is { Length: > 0 } banner)
                    Finances.ColouredText(Finances.BannerColour, banner);
                if (Stringify.MoneyExactTip(faction.Funds, 0, CultureInfo.CurrentCulture) is { Length: > 0 } exact)
                    ImGui.TextUnformatted("Funds " + exact);
                ImGui.TextUnformatted("Running costs " + Finances.RunningCostsText(faction));
                ImGui.TextUnformatted("Days until broke: " + Finances.DaysUntilBrokeText(faction.DaysUntilBroke));
                ImGui.TextUnformatted("Click for the transaction history");
                ImGui.EndTooltip();
            }
        }

        /// <summary>"Labs 2/3": labs with something queued of all labs, amber when one is idle; hover lists what each is on, click opens Research.</summary>
        private static void DisplayResearch(IClientGalaxy galaxy)
        {
            var labs = new List<ResearcherView>();
            foreach (var summary in galaxy.KnownSystems)
                foreach (var e in galaxy.GetSystem(summary.SystemId)?.Entities ?? Enumerable.Empty<EntitySnapshot>())
                    if (e.Relation == OwnerRelation.Owned && e.GetView<ResearcherView>() is { } lab)
                        labs.Add(lab);
            if (labs.Count == 0) return;

            int busy = labs.Count(l => l.TechQueue.Count > 0);
            bool idle = busy < labs.Count;
            if (idle)
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
            if (ImGui.SmallButton($"Labs {busy}/{labs.Count}###strip-research"))
                ResearchWindow.GetInstance().SetActive(true);
            if (idle)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                foreach (var lab in labs)
                {
                    string now = "idle";
                    if (lab.TechQueue.Count > 0)
                    {
                        var tech = galaxy.Research?.Techs.FirstOrDefault(t => t.Id == lab.TechQueue[0]);
                        now = tech == null ? lab.TechQueue[0]
                            : tech.ResearchCost > 0 ? $"{tech.DisplayName} {tech.ResearchProgress * 100 / tech.ResearchCost}%" : tech.DisplayName;
                    }
                    ImGui.TextUnformatted($"{lab.DesignName} at {lab.LocationName}: {now}");
                }
                ImGui.TextUnformatted("Click for Research");
                ImGui.EndTooltip();
            }
        }

        private static void DisplayComms(IClientGalaxy galaxy)
        {
            int unread = galaxy.Comms.UnreadCount;
            var window = OfficerCommsWindow.GetInstance();
            bool open = window.GetActive();
            if (open)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.SmallButton(unread > 0 ? $"Comms ({unread})###comms" : "Comms###comms"))
                window.ToggleActive();
            if (open)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Officer Comms: briefings and reports from your administrators and captains");
        }

        private static void DisplayLogButton()
        {
            var log = GameLogWindow.GetInstance();
            bool open = log.GetActive();
            if (open)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.SmallButton("Log###log"))
                log.ToggleActive();
            if (open)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The game log, along the bottom of the screen (F3)");
        }

        /// <summary>A problem the player can act on, and where it is fixed.</summary>
        sealed record Alert(string Text, Action Go);

        private static void DisplayAlerts(IClientGalaxy galaxy)
        {
            var alerts = Alerts(galaxy);
            bool any = alerts.Count > 0;
            if (any)
                ImGui.PushStyleColor(ImGuiCol.Button, Styles.BadColor * new System.Numerics.Vector4(0.7f, 0.7f, 0.7f, 1f));
            if (ImGui.SmallButton(any ? $"Alerts ({alerts.Count})###alerts" : "No alerts###alerts") && any)
                ImGui.OpenPopup("##alerts");
            if (any)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(any ? "Things that need you; each opens where it is fixed" : "Nothing needs you right now");
            if (ImGui.BeginPopup("##alerts"))
            {
                foreach (var alert in alerts)
                {
                    if (ImGui.Selectable(alert.Text))
                        alert.Go();
                }
                ImGui.EndPopup();
            }
        }

        /// <summary>
        /// Only conditions the player can act on: jobs short of an input, empty posts, colonies or ships short of power,
        /// colonies short of food or water, idle labs, ships without a captain, funds below zero.
        /// </summary>
        private static List<Alert> Alerts(IClientGalaxy galaxy)
        {
            int shortJobs = 0, emptyPosts = 0, powerShort = 0, hungry = 0, idleLabs = 0, noCaptain = 0;
            int? powerFirst = null;
            int? captainFirst = null;
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    if (e.GetView<IndustryView>() is { } industry)
                        shortJobs += industry.ProductionLines.Sum(l => l.Jobs.Count(j => j.MissingResources || j.MissingInputs.Count > 0));
                    if (e.Kind == BodyKind.Colony && e.GetView<ColonyView>() is { } colony)
                    {
                        if (colony.HasAdministrativePost && colony.AdministratorId < 0) emptyPosts++;
                        if (e.GetView<IndustryView>() is { IndustryHeadId: < 0 }) emptyPosts++;
                        if (e.GetView<MarketView>() != null && colony.MarketHeadId < 0) emptyPosts++;
                        if (e.GetView<ColonyNeedsView>() is { FoodShort: true } or { WaterShort: true }) hungry++;
                    }
                    if (e.GetView<ColonyPowerView>() is { } cp && cp.Generation_kW < cp.Demand_kW
                        || e.GetView<ShipPowerView>() is { } sp && sp.Generation_kW < sp.Demand_kW)
                    {
                        powerShort++;
                        powerFirst ??= e.Id;
                    }
                    if (e.GetView<ResearcherView>() is { TechQueue.Count: 0 }) idleLabs++;
                    if (e.Kind == BodyKind.Ship && e.GetView<ShipView>() is { NoCaptain: true })
                    {
                        noCaptain++;
                        captainFirst ??= e.Id;
                    }
                }
            }

            var alerts = new List<Alert>();
            if (galaxy.Faction is { Funds: < 0 })
                alerts.Add(new Alert("Funds are below zero", () => LedgerWindow.GetInstance().SetActive(true)));
            if (hungry > 0)
                alerts.Add(new Alert(Count(hungry, "colony", "colonies") + " short of food or water", () => PeoplePanel.GetInstance().Open(workforce: true)));
            if (powerShort > 0)
                alerts.Add(new Alert(Count(powerShort, "colony or ship", "colonies or ships") + " short of power", () => PowerPanel.GetInstance().Open(powerFirst)));
            if (shortJobs > 0)
                alerts.Add(new Alert(Count(shortJobs, "job", "jobs") + " short of an input", () => ProductionPanel.GetInstance().OpenShort()));
            if (emptyPosts > 0)
                alerts.Add(new Alert(Count(emptyPosts, "colony post", "colony posts") + " empty", () => PeoplePanel.GetInstance().Open(workforce: false)));
            if (noCaptain > 0)
                alerts.Add(new Alert(Count(noCaptain, "ship", "ships") + " without a captain", () => FleetWindow.GetInstance().OrderShip(captainFirst!.Value)));
            if (idleLabs > 0)
                alerts.Add(new Alert(Count(idleLabs, "lab", "labs") + " with nothing queued", () => ResearchWindow.GetInstance().SetActive(true)));
            return alerts;

            static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";
        }

        // ---- History ---------------------------------------------------------------------------------

        private void TrackHistory()
        {
            var now = CurrentPlace();
            if (_current == null)
            {
                _current = now;
                return;
            }
            if (now == _current.Value)
                return;
            if (!_jumping)
            {
                _back.Add(_current.Value);
                if (_back.Count > HistoryLimit)
                    _back.RemoveAt(0);
                _forward.Clear();
            }
            _current = now;
            _jumping = false;
        }

        private static (string SystemId, int? EntityId) CurrentPlace()
        {
            string systemId = _uiState.SelectedStarSystemId;
            var selected = _uiState.LastClickedEntity;
            int? id = selected != null && selected.StarSystemId == systemId ? selected.Id : null;
            return (systemId, id);
        }

        private void DisplayHistoryButtons()
        {
            bool canBack = _back.Count > 0;
            if (!canBack) ImGui.BeginDisabled();
            if (ImGui.ArrowButton("##nav-back", ImGuiDir.Left))
                Jump(_back, _forward);
            if (!canBack) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Back to the previous selection");

            ImGui.SameLine(0, 2);
            bool canForward = _forward.Count > 0;
            if (!canForward) ImGui.BeginDisabled();
            if (ImGui.ArrowButton("##nav-forward", ImGuiDir.Right))
                Jump(_forward, _back);
            if (!canForward) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Forward again");
        }

        private void Jump(List<(string SystemId, int? EntityId)> from, List<(string SystemId, int? EntityId)> to)
        {
            var target = from[^1];
            from.RemoveAt(from.Count - 1);
            if (_current is { } current)
                to.Add(current);
            _jumping = true;

            if (target.EntityId is { } id)
                Navigation.Focus(id, target.SystemId);
            else
                _uiState.SetActiveSystem(target.SystemId);
        }

        // ---- Breadcrumb ------------------------------------------------------------------------------

        private void DisplayBreadcrumb(IClientGalaxy galaxy)
        {
            string systemId = _uiState.SelectedStarSystemId;
            var system = galaxy.GetSystem(systemId);
            string systemName = galaxy.KnownSystems.FirstOrDefault(s => s.SystemId == systemId)?.Name ?? system?.Name ?? "?";

            if (ImGui.SmallButton($"{systemName}###crumb-system"))
            {
                _crumbFilter = "";
                ImGui.OpenPopup("##crumb-systems");
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The system on the map. Click to pick another.");
            if (ImGui.BeginPopup("##crumb-systems"))
            {
                var systems = galaxy.KnownSystems.OrderBy(s => s.Name).ToList();
                FilterBox(systems.Count);
                foreach (var summary in systems)
                {
                    if (!Matches(summary.Name)) continue;
                    if (ImGui.Selectable(summary.Name, summary.SystemId == systemId))
                        _uiState.SetActiveSystem(summary.SystemId);
                }
                ImGui.EndPopup();
            }

            if (system == null) return;
            var selected = _uiState.LastClickedEntity;
            if (selected == null || selected.StarSystemId != systemId) return;
            var entity = system.GetEntity(selected.Id);
            if (entity == null) return;

            var chain = new List<EntitySnapshot> { entity };
            for (int guard = 0; guard < 32; guard++)
            {
                if (Navigation.ParentOf(chain[0]) is not { } parentId || parentId == chain[0].Id) break;
                if (system.GetEntity(parentId) is not { } parent) break;
                chain.Insert(0, parent);
            }

            for (int i = 0; i < chain.Count; i++)
            {
                var node = chain[i];
                ImGui.SameLine(0, 3);
                ImGui.TextDisabled(">");
                ImGui.SameLine(0, 3);
                string popup = $"##crumb-{i}";
                if (ImGui.SmallButton($"{NameOf(node)}###crumb-{i}"))
                {
                    _crumbFilter = "";
                    ImGui.OpenPopup(popup);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(i == 0
                        ? $"{NameOf(node)}. Click for the others at this level."
                        : $"{NameOf(node)}, under {NameOf(chain[i - 1])}. Click for the others there.");
                if (ImGui.BeginPopup(popup))
                {
                    int? parentId = i == 0 ? null : chain[i - 1].Id;
                    var siblings = Siblings(system, parentId);
                    FilterBox(siblings.Count);
                    foreach (var sibling in siblings)
                    {
                        string name = NameOf(sibling);
                        if (!Matches(name)) continue;
                        string kind = UserOrbitSettings.OrbitBodyTypeShortNames[(int)UserOrbitSettings.FromBodyKind(sibling.Kind)];
                        if (ImGui.Selectable($"{kind}  {name}###crumb-pick-{sibling.Id}", sibling.Id == node.Id))
                            Navigation.Select(sibling, systemId);
                    }
                    ImGui.EndPopup();
                }
            }
        }

        /// <summary>The bodies, colonies and ships directly under <paramref name="parentId"/>, or at the top of the system when it is null.</summary>
        private static List<EntitySnapshot> Siblings(IClientSystem system, int? parentId)
        {
            var list = new List<EntitySnapshot>();
            foreach (var e in system.Entities)
            {
                if (e.Kind == BodyKind.Unknown) continue;
                int? p = Navigation.ParentOf(e);
                bool underParent = parentId is { } pid
                    ? p == pid
                    : p == null || p == e.Id || system.GetEntity(p.Value) == null;
                if (underParent)
                    list.Add(e);
            }
            return list
                .OrderBy(e => e.Kind == BodyKind.Colony ? 0 : e.Kind == BodyKind.Ship ? 1 : 2)
                .ThenBy(e => e.GetView<OrbitView>()?.SemiMajorAxisKm ?? double.MaxValue)
                .ThenBy(NameOf)
                .ToList();
        }

        private void FilterBox(int count)
        {
            if (count <= 12) return;
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("##crumb-filter", "Filter", ref _crumbFilter, 64);
        }

        private bool Matches(string name)
            => _crumbFilter.Length == 0 || name.Contains(_crumbFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);

        private static string NameOf(EntitySnapshot e) => e.GetView<NameView>()?.Name ?? "?";
    }
}

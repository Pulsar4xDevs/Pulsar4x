using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public class  GalaxyWindow : UniquePulsarGuiWindow<GalaxyWindow>
    {
        // SM galaxy browser state. Nothing here writes to the game: the list reads a snapshot and a preview is a
        // throwaway made by the host in a detached copy.
        private int? _selectedStar;
        private int? _referenceStar;
        private SmStarFilter _filter = SmStarFilter.All;
        private string _search = "";
        private int? _previewStar;
        private Task<SmSystemPreview>? _previewTask;
        private SmSystemPreview? _preview;
        private string? _previewError;

        private GalaxyWindow()
        {

            //_flags = ImGuiWindowFlags.NoCollapse;
        }



        internal static GalaxyWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<GalaxyWindow>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new GalaxyWindow());
        }

        internal override void Display()
        {
            if (!IsActive) return;
            ImGui.SetNextWindowSize(new Vector2(900, 600), ImGuiCond.FirstUseEver);
            using (var w = Window.Scope("Galaxy Browser", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                    var snapshot = _uiState.SMenabled ? _uiState.SmGalaxySource?.Snapshot() : null;
                    if (snapshot != null)
                    {
                        DisplaySmBrowser(snapshot);
                        return;
                    }
                    if (!_uiState.SMenabled)
                        ClosePreview();

                    // The faction's known systems, kept current by the adapter's event stream.
                    var galaxy = _uiState.GameClient?.Galaxy;
                    if (galaxy != null && ImGui.BeginTabBar("##galaxy-tabs"))
                    {
                        if (ImGui.BeginTabItem("Map"))
                        {
                            DisplayMap(galaxy);
                            ImGui.EndTabItem();
                        }
                        if (ImGui.BeginTabItem("List"))
                        {
                            DisplaySystemList(galaxy);
                            ImGui.EndTabItem();
                        }
                        ImGui.EndTabBar();
                    }
                }
            }
        }

        private void DisplaySystemList(Pulsar4X.Api.IClientGalaxy galaxy)
        {
            foreach (var system in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                ImGui.PushID(system.SystemId);
                if (ImGui.SmallButton(system.Name))
                {
                    _uiState.SetActiveSystem(system.SystemId);
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("Rename"))
                    SystemNamingWindow.GetInstance().Rename(system.SystemId);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip("Our own name for this system. Other factions keep theirs.");
                ImGui.PopID();
            }
        }

        // ---- Galaxy map (known systems only) ----------------------------------------------

        private GalaxyMapView? _mapView;
        private bool _mapDragged;

        private void DisplayMap(Pulsar4X.Api.IClientGalaxy galaxy)
        {
            var layout = GalaxyMapModel.Build(galaxy.KnownSystems, id => galaxy.GetSystem(id)?.Entities);
            bool fit = ImGui.SmallButton("Fit");
            if (ImGui.IsItemHovered())
                PlainText.Tooltip("Show every known system. Drag to pan, mouse wheel to zoom.");
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("Known systems only. Short lines are jump points we have not been through.");
            ImGui.PopStyleColor();

            var size = ImGui.GetContentRegionAvail();
            if (size.X < 50 || size.Y < 50) return;
            var origin = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##galaxy-map", size, ImGuiButtonFlags.MouseButtonLeft);
            bool hovered = ImGui.IsItemHovered();
            if (ImGui.IsItemActivated())
                _mapDragged = false;
            bool clicked = ImGui.IsItemDeactivated() && !_mapDragged;
            double w = size.X, h = size.Y;

            if (fit || _mapView == null)
                _mapView = GalaxyMapModel.Fit(layout.Nodes, w, h);
            var view = _mapView.Value;
            var mouse = ImGui.GetMousePos() - origin;
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                _mapDragged = true;
                var delta = ImGui.GetIO().MouseDelta;
                view = GalaxyMapModel.Pan(view, delta.X, delta.Y);
            }
            if (hovered && ImGui.GetIO().MouseWheel != 0)
                view = GalaxyMapModel.ZoomAt(view, w, h, Math.Pow(1.2, ImGui.GetIO().MouseWheel), mouse.X, mouse.Y);
            _mapView = view;

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(origin, origin + size, true);
            draw.AddRectFilled(origin, origin + size, ImGui.GetColorU32(new Vector4(0.03f, 0.03f, 0.06f, 1f)));
            Vector2 Screen(double x, double y)
            {
                var (sx, sy) = GalaxyMapModel.ToScreen(view, w, h, x, y);
                return origin + new Vector2((float)sx, (float)sy);
            }

            var byId = layout.Nodes.ToDictionary(n => n.SystemId);
            uint linkColour = ImGui.GetColorU32(new Vector4(0.55f, 0.6f, 0.75f, 0.8f));
            foreach (var link in layout.Links)
                draw.AddLine(Screen(byId[link.A].X, byId[link.A].Y), Screen(byId[link.B].X, byId[link.B].Y), linkColour, 1.5f);

            uint stubColour = ImGui.GetColorU32(new Vector4(0.9f, 0.7f, 0.3f, 0.8f));
            foreach (var stub in layout.Stubs)
            {
                var from = Screen(byId[stub.SystemId].X, byId[stub.SystemId].Y);
                var dir = new Vector2((float)Math.Cos(stub.Angle), -(float)Math.Sin(stub.Angle));
                draw.AddLine(from + dir * 8, from + dir * 22, stubColour, 1.5f);
                draw.AddCircleFilled(from + dir * 22, 2.5f, stubColour);
            }

            string? hover = hovered ? GalaxyMapModel.HitTest(layout.Nodes, view, w, h, mouse.X, mouse.Y, 10) : null;
            string current = _uiState.SelectedStarSystemId;
            uint starColour = ImGui.GetColorU32(new Vector4(0.95f, 0.95f, 0.85f, 1f));
            uint colonyColour = ImGui.GetColorU32(Styles.GoodColor);
            uint currentColour = ImGui.GetColorU32(new Vector4(0.4f, 0.8f, 1f, 1f));
            uint textColour = ImGui.GetColorU32(ImGuiCol.Text);
            foreach (var node in layout.Nodes)
            {
                var p = Screen(node.X, node.Y);
                draw.AddCircleFilled(p, node.SystemId == hover ? 6f : 4.5f, starColour);
                if (node.OwnColonies > 0)
                    draw.AddRect(p - new Vector2(7, 7), p + new Vector2(7, 7), colonyColour, 0, ImDrawFlags.None, 1.5f);
                if (node.SystemId == current)
                    draw.AddCircle(p, 11f, currentColour, 0, 2f);
                draw.AddText(p + new Vector2(9, -7), textColour, node.Name);
            }
            draw.PopClipRect();

            if (hover != null)
            {
                var names = layout.Nodes.ToDictionary(n => n.SystemId, n => n.Name);
                PlainText.Tooltip(GalaxyMapModel.Describe(byId[hover], names)
                    + (hover == current ? "\nShown on the main map" : "\nClick to show on the main map"));
                if (clicked)
                    _uiState.SetActiveSystem(hover);
            }
        }

        // ---- SM galaxy browser -------------------------------------------------------------

        private void DisplaySmBrowser(SmGalaxySnapshot snapshot)
        {
            var byId = SmGalaxyBrowserModel.ById(snapshot);
            if (_referenceStar is not { } reference || !byId.ContainsKey(reference))
                _referenceStar = SmGalaxyBrowserModel.DefaultReference(snapshot);
            if (_selectedStar is { } selectedId && !byId.ContainsKey(selectedId))
                _selectedStar = null;
            var distances = _referenceStar is { } from
                ? SmGalaxyBrowserModel.JumpDistances(snapshot, from)
                : new Dictionary<int, int>();

            ImGui.TextUnformatted("SM: whole galaxy graph. " + SmGalaxyBrowserModel.Summary(snapshot));
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("Seed " + snapshot.MasterSeed.ToString(CultureInfo.InvariantCulture) + "  ·  " + snapshot.SettingsText);
            ImGui.TextUnformatted("Read-only. Unbuilt names are what the star will be called once something builds it.");
            ImGui.PopStyleColor();

            ImGui.SetNextItemWidth(110);
            if (ImGui.BeginCombo("##sm-galaxy-filter", _filter.ToString()))
            {
                foreach (SmStarFilter option in Enum.GetValues(typeof(SmStarFilter)))
                    if (ImGui.Selectable(option.ToString(), option == _filter))
                        _filter = option;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(180);
            ImGui.InputTextWithHint("##sm-galaxy-search", "name or id", ref _search, 64);
            ImGui.SameLine();
            string referenceName = _referenceStar is { } r && byId.TryGetValue(r, out var refStar) ? refStar.Name : "-";
            ImGui.TextUnformatted("Jumps from: " + referenceName);
            if (snapshot.HomeId is { } home && _referenceStar != home)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("From Sol"))
                    _referenceStar = home;
            }

            var available = ImGui.GetContentRegionAvail();
            float listWidth = Math.Max(320f, available.X * 0.5f);
            if (ImGui.BeginChild("##sm-galaxy-list", new Vector2(listWidth, 0), ImGuiChildFlags.Borders))
                DisplayStarTable(snapshot);
            ImGui.EndChild();
            ImGui.SameLine();
            if (ImGui.BeginChild("##sm-galaxy-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
            {
                if (_selectedStar is { } id && byId.TryGetValue(id, out var star))
                    DisplayStarDetail(snapshot, star, distances);
                else
                    ImGui.TextUnformatted("Select a star to see its links.");
            }
            ImGui.EndChild();
        }

        private void DisplayStarTable(SmGalaxySnapshot snapshot)
        {
            var rows = SmGalaxyBrowserModel.Rows(snapshot, _referenceStar, _filter, _search);
            if (!ImGui.BeginTable("##sm-galaxy-stars", 5,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Id", ImGuiTableColumnFlags.None, 0.12f);
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.38f);
            ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.None, 0.18f);
            ImGui.TableSetupColumn("Jumps", ImGuiTableColumnFlags.None, 0.12f);
            ImGui.TableSetupColumn("Links", ImGuiTableColumnFlags.None, 0.2f);
            ImGui.TableHeadersRow();

            foreach (var row in rows)
            {
                var star = row.Star;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.PushID(star.Id);
                if (ImGui.Selectable(star.Id.ToString(CultureInfo.InvariantCulture), _selectedStar == star.Id, ImGuiSelectableFlags.SpanAllColumns))
                    _selectedStar = star.Id;
                ImGui.PopID();
                ImGui.TableNextColumn();
                if (star.IsBuilt) ImGui.TextUnformatted(star.Name);
                else PlainText.Disabled(star.Name);
                ImGui.TableNextColumn();
                ImGui.PushStyleColor(ImGuiCol.Text, star.IsBuilt ? Styles.GoodColor : star.IsPending ? Styles.OkColor : Styles.NeutralColor);
                ImGui.TextUnformatted(SmGalaxyBrowserModel.StateLabel(star) + (star.IsAnchor ? " (anchored)" : ""));
                ImGui.PopStyleColor();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(SmGalaxyBrowserModel.DistanceText(row.Distance));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(SmGalaxyBrowserModel.LinksText(snapshot, star) + (row.IsDeadEnd ? "  dead end" : ""));
            }
            ImGui.EndTable();
        }

        private void DisplayStarDetail(SmGalaxySnapshot snapshot, SmGalaxyStar star, IReadOnlyDictionary<int, int> distances)
        {
            ImGui.TextUnformatted(star.Name);
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            string facts = "Graph id " + star.Id.ToString(CultureInfo.InvariantCulture)
                + "  ·  " + SmGalaxyBrowserModel.StateLabel(star)
                + (star.IsAnchor ? "  ·  anchored" : "")
                + (star.IsStartingSystem ? "  ·  starting system" : "")
                + "  ·  " + SmGalaxyBrowserModel.DistanceText(distances.TryGetValue(star.Id, out int d) ? d : null) + " jumps";
            ImGui.TextUnformatted(facts);
            if (!star.IsAnchor)
                ImGui.TextUnformatted("Target links " + star.TargetLinks.ToString(CultureInfo.InvariantCulture)
                    + ", actual " + star.Links.Count.ToString(CultureInfo.InvariantCulture)
                    + (SmGalaxyBrowserModel.IsDeadEnd(star) ? " (dead end)" : ""));
            ImGui.PopStyleColor();

            if (_referenceStar != star.Id && ImGui.SmallButton("Count jumps from here"))
                _referenceStar = star.Id;
            if (star.IsBuilt && star.SystemId != null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Open system"))
                    _uiState.SetActiveSystem(star.SystemId);
            }

            ImGui.Separator();
            ImGui.TextUnformatted("Links");
            if (ImGui.BeginTable("##sm-galaxy-links", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("To", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Jump point", ImGuiTableColumnFlags.None, 0.35f);
                ImGui.TableSetupColumn("Jumps", ImGuiTableColumnFlags.None, 0.1f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.None, 0.15f);
                ImGui.TableHeadersRow();
                foreach (var link in SmGalaxyBrowserModel.LinkRows(snapshot, star.Id, distances))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.PushID("link" + link.OtherId.ToString(CultureInfo.InvariantCulture));
                    if (ImGui.Selectable(link.OtherName + " (" + link.OtherId.ToString(CultureInfo.InvariantCulture) + ")", false))
                        _selectedStar = link.OtherId;
                    ImGui.PopID();
                    ImGui.TableNextColumn();
                    ImGui.PushStyleColor(ImGuiCol.Text, link.State == SmLinkState.Linked ? Styles.GoodColor
                        : link.State == SmLinkState.GraphOnly ? Styles.NeutralColor : Styles.OkColor);
                    ImGui.TextUnformatted(SmGalaxyBrowserModel.LinkStateLabel(link.State));
                    ImGui.PopStyleColor();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(SmGalaxyBrowserModel.DistanceText(link.Distance));
                    ImGui.TableNextColumn();
                    if (link.OtherIsDeadEnd) ImGui.TextUnformatted("dead end");
                }
                ImGui.EndTable();
            }

            ImGui.Separator();
            DisplayPreview(star);
        }

        private void DisplayPreview(SmGalaxyStar star)
        {
            var state = SmGalaxyBrowserModel.PreviewState(star);
            bool showingThis = _previewStar == star.Id;
            if (!showingThis)
            {
                if (!state.CanPreview) ImGui.BeginDisabled();
                if (ImGui.Button("Preview (detached)"))
                    StartPreview(star.Id);
                if (!state.CanPreview) ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip(state.Reason);
                if (_previewError != null && _previewStar == null)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextUnformatted(_previewError);
                    ImGui.PopTextWrapPos();
                    ImGui.PopStyleColor();
                }
                return;
            }

            PollPreview();
            if (ImGui.Button("Close preview"))
            {
                ClosePreview();
                return;
            }
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("Throwaway: not part of the game, never saved.");
            ImGui.PopStyleColor();

            if (_previewError != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.TerribleColor);
                ImGui.PushTextWrapPos(0f);
                ImGui.TextUnformatted(_previewError);
                ImGui.PopTextWrapPos();
                ImGui.PopStyleColor();
                return;
            }
            if (_preview == null)
            {
                ImGui.TextUnformatted("Generating a detached copy...");
                return;
            }
            DisplayPreviewResult(_preview);
        }

        private void DisplayPreviewResult(SmSystemPreview preview)
        {
            if (preview.Map.Count > 0)
            {
                var mapWindow = SmSystemPreviewMapWindow.GetInstance();
                if (ImGui.Button(mapWindow.IsShowing(preview.StarId) ? "Map open" : "Open map"))
                    mapWindow.Show(preview);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Show this preview as a system map in its own window. The main screen keeps showing the live game.");
                ImGui.SameLine();
            }
            ImGui.TextUnformatted(preview.Name + "  ·  " + preview.Stars.Count.ToString(CultureInfo.InvariantCulture) + " star(s), "
                + preview.Bodies.Count.ToString(CultureInfo.InvariantCulture) + " bodies, "
                + preview.JumpPoints.Count.ToString(CultureInfo.InvariantCulture) + " jump points");
            foreach (var s in preview.Stars)
                ImGui.TextUnformatted("Star " + s.Name + " (" + s.Kind + "), " + (s.MassKg / 1.989e30).ToString("0.###", CultureInfo.InvariantCulture) + " solar masses");

            if (ImGui.BeginTable("##sm-preview-bodies", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Body");
                ImGui.TableSetupColumn("Kind");
                ImGui.TableSetupColumn("Orbits");
                ImGui.TableSetupColumn("a (AU)");
                ImGui.TableSetupColumn("Radius (km)");
                ImGui.TableHeadersRow();
                foreach (var body in preview.Bodies)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(body.Name + (body.SupportsPopulations ? " *" : ""));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(body.Kind);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(body.ParentName);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(body.SemiMajorAxisAu.ToString("0.###", CultureInfo.InvariantCulture));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(body.RadiusKm.ToString("N0", CultureInfo.InvariantCulture));
                }
                ImGui.EndTable();
            }
            ImGui.TextUnformatted("Jump points: " + string.Join(", ", preview.JumpPoints.Select(j =>
                j.TargetStarId.ToString(CultureInfo.InvariantCulture) + (j.Linked ? " (linked)" : " (stub)"))));
        }

        private void StartPreview(int starId)
        {
            ClosePreview();
            var source = _uiState.SmGalaxySource;
            if (source == null) return;
            var task = source.BeginPreview(starId, out var refusal);
            if (task == null)
            {
                _previewError = refusal ?? "The preview could not be started.";
                return;
            }
            _previewStar = starId;
            _previewTask = task;
        }

        private void PollPreview()
        {
            if (_previewTask is not { IsCompleted: true } task) return;
            if (task.IsCompletedSuccessfully)
                _preview = task.Result;
            else
                _previewError = task.Exception?.GetBaseException().Message ?? "The preview failed.";
            _previewTask = null;
        }

        /// <summary>Drops the preview. It is plain data with no tie to the game, so dropping it is all there is.</summary>
        private void ClosePreview()
        {
            _previewStar = null;
            _previewTask = null;
            _preview = null;
            _previewError = null;
        }
    }
}

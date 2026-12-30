using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Snapshot-based local-construction UI (the API-layer port of the old engine-backed ConstructionDisplay):
    /// renders an entity's <see cref="ConstructionView"/> and submits construction-queue commands.
    /// A ship uses the same section and picks one colony in transfer range. The cargo menu reads that pick.
    /// </summary>
    public sealed class ColonyConstructionDisplay
    {
        private int _selectedCrateId = -1;
        private string _selectedSiteId = "";
        private bool _hideObsoleteSites = true;
        // Why the last "Add to Queue" was refused (e.g. a seabed mine on a body with no ocean).
        private readonly CommandRefusalNotice _queueNotice = new();
        // A refused Build Queue move or remove (the queue changed under the click), shown under the Build Queue header.
        private readonly CommandRefusalNotice _queueEditNotice = new();
        static readonly Dictionary<int, int> PickedColonies = new();
        // The Build Queue row being dragged, and whose queue it is: a drop only lands in the same queue.
        const string QueueRowPayload = "BUILD_QUEUE_ROW";
        private int _dragJob = -1;
        private int _dragEntity;

        internal ColonyConstructionDisplay() { }

        /// <summary>The colony the ship window last picked. Defaults to the first colony in range.</summary>
        public static int PickedColony(int shipId, IReadOnlyList<int> colonyIds)
        {
            if (colonyIds.Count == 0)
                return 0;
            if (PickedColonies.TryGetValue(shipId, out int picked))
            {
                for (int i = 0; i < colonyIds.Count; i++)
                {
                    if (colonyIds[i] == picked)
                        return picked;
                }
            }
            PickedColonies[shipId] = colonyIds[0];
            return colonyIds[0];
        }

        public static void PickColony(int shipId, int colonyId)
        {
            PickedColonies[shipId] = colonyId;
        }

        /// <summary>Where a ship's Construction Bay can build: the colonies in range, and for a station itself first.</summary>
        public static List<ConstructionColonyView> Targets(int shipId, ConstructionView construction)
        {
            var targets = new List<ConstructionColonyView>(construction.ColoniesInRange);
            if (construction.IsStation)
                targets.Insert(0, new ConstructionColonyView(shipId, "This station"));
            return targets;
        }

        /// <summary>The view for the picked target. A station building onto itself queues as a colony does: no target to name.</summary>
        public static ConstructionView AtTarget(int shipId, ConstructionView construction)
            => construction.IsStation && PickedColony(shipId, Targets(shipId, construction).ConvertAll(t => t.EntityId)) == shipId
                ? construction with { IsShip = false, Crates = construction.OwnParts, SiteDesigns = construction.OwnDesigns }
                : construction;

        public void Display(int entityId, ConstructionView? construction, GlobalUIState uiState)
        {
            if (construction == null)
            {
                Vector2 topSize = ImGui.GetContentRegionAvail();
                if (ImGui.BeginChild("NoConstructionAvailable", new Vector2(topSize.X, 72f), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                    PlainText.Wrapped("This colony needs a Construction Office.\n\nDrop a Prefab Construction Office (it sets itself up where it lands) "
                        + "or mount one, then bring colonists to work it.");
                    ImGui.PopStyleColor();
                }
                ImGui.EndChild();
                return;
            }

            Vector2 windowContentSize = ImGui.GetContentRegionAvail();

            if (construction.IsShip)
                DisplayColonyPicker(entityId, construction);
            construction = AtTarget(entityId, construction);

            // Header with construction points
            DisplayConstructionHeader(construction);
            if (!construction.IsShip && construction.RateNote != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, construction.EffectivePointsPerDay <= 0 ? Styles.BadColor : Styles.MediocreColor);
                PlainText.Wrapped(construction.RateNote);
                ImGui.PopStyleColor();
            }

            // Two column layout: Queue on left, Available designs on right, in what is left of the window.
            float columnsHeight = System.Math.Max(120f, ImGui.GetContentRegionAvail().Y - 8f);
            if (ImGui.BeginChild("ConstructionQueue", new Vector2(windowContentSize.X * 0.5f, columnsHeight), ImGuiChildFlags.Borders))
            {
                DisplayQueue(entityId, construction, uiState);
            }
            ImGui.EndChild();

            ImGui.SameLine();

            if (ImGui.BeginChild("AvailableDesigns", new Vector2(windowContentSize.X * 0.5f - 8f, columnsHeight), ImGuiChildFlags.Borders))
            {
                DisplayAvailableDesigns(entityId, construction, uiState);
            }
            ImGui.EndChild();
        }

        private static void DisplayColonyPicker(int entityId, ConstructionView construction)
        {
            var targets = Targets(entityId, construction);
            var ids = targets.ConvertAll(t => t.EntityId);

            int picked = PickedColony(entityId, ids);
            string label = "No colony in transfer range";
            foreach (var colony in targets)
            {
                if (colony.EntityId == picked)
                    label = colony.Name;
            }

            if (ids.Count == 0)
                ImGui.BeginDisabled();
            if (ImGui.BeginCombo((construction.IsStation ? "Build at" : "Colony") + "##construction-target", label))
            {
                foreach (var colony in targets)
                {
                    if (ImGui.Selectable(colony.Name + "##colony" + colony.EntityId, colony.EntityId == picked))
                        PickColony(entityId, colony.EntityId);
                }
                ImGui.EndCombo();
            }
            if (ids.Count == 0)
            {
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("No colony in transfer range.");
            }

            // Construction bay seeding 1219: colonies below the bay cannot reach, and why (the team shuttles down and back up).
            if (construction.ColoniesBlocked.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.MediocreColor);
                foreach (var colony in construction.ColoniesBlocked)
                    PlainText.Wrapped((colony.Name + ": " + colony.Blocked));
                ImGui.PopStyleColor();
            }
        }

        private void DisplayConstructionHeader(ConstructionView construction)
        {
            Vector2 topSize = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("ConstructionHeader", new Vector2(topSize.X, 35f), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                ImGui.Indent(8);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6);

                ImGui.Text("Installation points per day:");
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                ImGui.TextUnformatted(construction.PointsPerDay.ToString(Styles.IntFormat));
                ImGui.PopStyleColor();

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("Installation points applied to the build queue each day.");
                }

                if (!construction.IsShip && construction.EffectivePointsPerDay < construction.PointsPerDay)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, construction.EffectivePointsPerDay <= 0 ? Styles.BadColor : Styles.MediocreColor);
                    ImGui.TextUnformatted($"(working: {construction.EffectivePointsPerDay.ToString(Styles.IntFormat)})");
                    ImGui.PopStyleColor();
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip(construction.IsStation ? "What the crew builds today: fewer aboard than needed build less." : "What the offices build today: their points times the colony's Industry staffing and power shares.");
                }

                ImGui.SameLine(ImGui.GetWindowWidth() - 200);

                int queueCount = construction.BuildQueue.Count;
                ImGui.Text("Items in Queue:");
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Text, queueCount > 0 ? Styles.GoodColor : Styles.DescriptiveColor);
                ImGui.TextUnformatted(queueCount.ToString());
                ImGui.PopStyleColor();

                ImGui.Unindent(8);
            }
            ImGui.EndChild();
        }

        private void DisplayQueue(int entityId, ConstructionView construction, GlobalUIState uiState)
        {
            DisplayHelpers.Header("Build Queue");
            _queueEditNotice.Draw(entityId);

            if (construction.BuildQueue.Count == 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextWrapped("\nQueue is empty. Select a crate or a site-only design from the right panel.");
                ImGui.PopStyleColor();
                return;
            }

            int queueCount = construction.BuildQueue.Count;
            long pointsAccumulatedBefore = 0;

            for (int i = 0; i < queueCount; i++)
            {
                var job = construction.BuildQueue[i];
                ImGui.PushID(i);

                // Layout: arrows | content | remove button
                if (ImGui.BeginTable($"QueueItem{i}", 3, ImGuiTableFlags.None))
                {
                    ImGui.TableSetupColumn("Arrows", ImGuiTableColumnFlags.WidthFixed, 26f);
                    ImGui.TableSetupColumn("Content", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Remove", ImGuiTableColumnFlags.WidthFixed, 24f);

                    ImGui.TableNextRow();

                    // Arrow buttons column
                    ImGui.TableNextColumn();

                    bool canMoveUp = i > 0;
                    bool canMoveDown = i < queueCount - 1;

                    if (!canMoveUp) ImGui.BeginDisabled();
                    if (ImGui.ArrowButton("up", ImGuiDir.Up))
                    {
                        // Shift-click moves the job to the top.
                        if (ImGui.GetIO().KeyShift)
                            _queueEditNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(new MoveConstructionJobToIndexCommand(
                                entityId, i, 0, job.DesignId, job.ComponentId)));
                        else
                            _queueEditNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(
                                new MoveConstructionJobCommand(entityId, i, MoveUp: true, job.DesignId, job.ComponentId)));
                    }
                    if (!canMoveUp) ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(canMoveUp ? "Move up in queue\nShift-click: move to top" : "Already at top");

                    if (!canMoveDown) ImGui.BeginDisabled();
                    if (ImGui.ArrowButton("down", ImGuiDir.Down))
                    {
                        // Shift-click moves the job to the bottom.
                        if (ImGui.GetIO().KeyShift)
                            _queueEditNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(new MoveConstructionJobToIndexCommand(
                                entityId, i, queueCount - 1, job.DesignId, job.ComponentId)));
                        else
                            _queueEditNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(
                                new MoveConstructionJobCommand(entityId, i, MoveUp: false, job.DesignId, job.ComponentId)));
                    }
                    if (!canMoveDown) ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(canMoveDown ? "Move down in queue\nShift-click: move to bottom" : "Already at bottom");

                    // Content column
                    ImGui.TableNextColumn();

                    // A row-high selectable under the content is the drag handle and the drop target.
                    // A line in the gap shows where the job lands.
                    var contentPos = ImGui.GetCursorScreenPos();
                    float rowHeight = ImGui.GetTextLineHeightWithSpacing() + ImGui.GetFrameHeight();
                    if (construction.PointsPerDay > 0)
                        rowHeight += ImGui.GetStyle().ItemSpacing.Y + ImGui.GetTextLineHeight();
                    ImGui.SetNextItemAllowOverlap();
                    ImGui.Selectable("##row", false, ImGuiSelectableFlags.None, new Vector2(0, rowHeight));
                    if (ImGui.BeginDragDropSource())
                    {
                        _dragJob = i;
                        _dragEntity = entityId;
                        ImGui.SetDragDropPayload(QueueRowPayload, System.IntPtr.Zero, 0);
                        ImGui.TextUnformatted(job.Name);
                        ImGui.EndDragDropSource();
                    }
                    int dropTo = ReorderDrop.Target(QueueRowPayload, _dragEntity == entityId ? _dragJob : -1, i);
                    if (dropTo >= 0)
                    {
                        // The dragged job's design and crate let the engine refuse the move if the queue changed.
                        // The queue may also have shrunk under the drag; then nothing is sent.
                        if (_dragJob < queueCount)
                        {
                            var dragged = construction.BuildQueue[_dragJob];
                            _queueEditNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(new MoveConstructionJobToIndexCommand(
                                entityId, _dragJob, dropTo, dragged.DesignId, dragged.ComponentId)));
                        }
                        _dragJob = -1;
                    }
                    ImGui.SetCursorScreenPos(contentPos);

                    // Item name and whether this row mounts a crate or assembles a design.
                    ImGui.TextUnformatted(job.Name);
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextUnformatted(job.TargetName.Length > 0 ? job.Kind + " on " + job.TargetName : job.Kind);
                    ImGui.PopStyleColor();

                    // Progress bar. The denominator is the cost copied onto the job.
                    float progress = (float)job.Progress;
                    string progressText = $"{job.PointsAccumulated:N0} / {job.PointCost:N0}";

                    ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(0.4f, 0.8f, 0.4f, 0.8f));
                    ImGui.ProgressBar(progress, new Vector2(-1, 0), progressText);
                    ImGui.PopStyleColor();

                    if (ImGui.IsItemHovered())
                    {
                        PlainText.Tooltip($"Progress: {progress * 100:F1}%\n{job.PointsAccumulated:N0} of {job.PointCost:N0} installation points");
                    }

                    // Estimated completion time, at what the offices build today (staff and power)
                    if (construction.PointsPerDay > 0)
                    {
                        long pointsRemaining = job.PointCost - job.PointsAccumulated;
                        double totalDays = (double)(pointsAccumulatedBefore + pointsRemaining) / System.Math.Max(1, construction.EffectivePointsPerDay);

                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                        ImGui.Text("Est:");
                        ImGui.PopStyleColor();
                        ImGui.SameLine();

                        if (construction.EffectivePointsPerDay <= 0)
                        {
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.BadColor);
                            ImGui.Text("not building");
                            ImGui.PopStyleColor();
                        }
                        else if (totalDays < 1)
                        {
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.GoodColor);
                            ImGui.Text("< 1 day");
                            ImGui.PopStyleColor();
                        }
                        else if (totalDays < 365)
                        {
                            ImGui.TextUnformatted($"{totalDays:F1} days");
                        }
                        else
                        {
                            double years = totalDays / 365.0;
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                            ImGui.TextUnformatted($"{years:F1} years");
                            ImGui.PopStyleColor();
                        }
                    }

                    // Remove button column
                    ImGui.TableNextColumn();
                    ImGui.PushStyleColor(ImGuiCol.Button, Styles.BadColor);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1f, 0.35f, 0.35f, 1f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.9f, 0.15f, 0.15f, 1f));
                    if (ImGui.Button("X"))
                    {
                        _queueEditNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(
                            new RemoveConstructionJobCommand(entityId, i, job.DesignId, job.ComponentId)));
                    }
                    ImGui.PopStyleColor(3);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Remove from queue");

                    ImGui.EndTable();
                }

                // Add separator between items
                ImGui.Spacing();
                if (i < queueCount - 1)
                {
                    ImGui.Separator();
                    ImGui.Spacing();
                }

                ImGui.PopID();

                pointsAccumulatedBefore += job.PointCost - job.PointsAccumulated;
            }
            // A drag released outside every row drops nothing.
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                _dragJob = -1;
        }

        private void DisplayAvailableDesigns(int entityId, ConstructionView construction, GlobalUIState uiState)
        {
            DisplayHelpers.Header("Installations");

            string where = construction.IsShip || construction.IsStation ? "hold" : "warehouse";
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            PlainText.Wrapped($"Mount a {where} crate, or assemble a design that cannot be cargo.");
            ImGui.PopStyleColor();
            ImGui.Spacing();

            ConstructionCrateView? selectedCrate = null;
            foreach (var crate in construction.Crates)
            {
                if (crate.ComponentId == _selectedCrateId)
                    selectedCrate = crate;
            }
            ConstructionSiteView? selectedSite = null;
            if (selectedCrate == null)
            {
                foreach (var site in construction.SiteDesigns)
                {
                    // An obsolete design cannot be assembled anew, so it never counts as the selection.
                    if (site.DesignId == _selectedSiteId && !site.IsObsolete)
                        selectedSite = site;
                }
            }

            var colonyIds = new List<int>(construction.ColoniesInRange.Count);
            foreach (var colony in construction.ColoniesInRange)
                colonyIds.Add(colony.EntityId);
            int colonyId = construction.IsShip ? PickedColony(entityId, colonyIds) : 0;
            bool hasColony = !construction.IsShip || colonyId != 0;
            var installed = InstalledCounts.At(construction.IsShip ? colonyId : entityId, uiState.GameClient?.Galaxy);
            int extra = installed != null ? 1 : 0;
            string? selectedId = selectedCrate?.DesignId ?? selectedSite?.DesignId;

            float buttonAreaHeight = installed != null && selectedId != null ? 72f : 50f;
            Vector2 tableSize = new Vector2(-1, ImGui.GetContentRegionAvail().Y - buttonAreaHeight);

            if (ImGui.BeginChild("DesignsTableArea", tableSize, ImGuiChildFlags.None))
            {
                DisplayHelpers.Header(where == "hold" ? "Hold" : "Warehouse Crates");
                if (construction.Crates.Count == 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    PlainText.Wrapped(where == "hold"
                        ? "Nothing to mount in the hold."
                        : "No installation crates in the warehouse.");
                    ImGui.PopStyleColor();
                }
                else if (ImGui.BeginTable("CratesTable", 2 + extra, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, new Vector2(-1, 140)))
                {
                    ImGui.TableSetupColumn("Crate", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Mount cost", ImGuiTableColumnFlags.WidthFixed, 90);
                    if (installed != null)
                        ImGui.TableSetupColumn("Installed", ImGuiTableColumnFlags.WidthFixed, 90);
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableHeadersRow();

                    foreach (var crate in construction.Crates)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        bool isSelected = selectedCrate != null && selectedCrate.ComponentId == crate.ComponentId;
                        if (ImGui.Selectable($"{crate.Name}###crate{crate.ComponentId}", isSelected, ImGuiSelectableFlags.SpanAllColumns))
                        {
                            _selectedCrateId = crate.ComponentId;
                            _selectedSiteId = "";
                        }
                        if (ImGui.IsItemHovered())
                            PlainText.Tooltip($"{crate.Name}\nMount cost: {crate.MountCost:N0} installation points"
                                + (installed != null ? "\n" + installed.Tip(crate.DesignId) : ""));

                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{crate.MountCost:N0}");
                        if (installed != null)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(installed.Text(crate.DesignId));
                        }
                    }
                    ImGui.EndTable();
                }

                ImGui.Spacing();
                DisplayHelpers.Header(construction.IsStation && !construction.IsShip ? "Parts to build" : "Site-only Designs");
                if (ObsoleteDesignUi.AnyObsolete(construction.SiteDesigns, s => s.IsObsolete))
                    ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-sites", ref _hideObsoleteSites);
                var siteDesigns = ObsoleteDesignUi.Visible(construction.SiteDesigns, s => s.IsObsolete, _hideObsoleteSites);
                if (siteDesigns.Count == 0)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextWrapped("No site-only designs.");
                    ImGui.PopStyleColor();
                }
                else if (ImGui.BeginTable("SitesTable", 3 + extra, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY))
                {
                    ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("Cost", ImGuiTableColumnFlags.WidthFixed, 70);
                    if (installed != null)
                        ImGui.TableSetupColumn("Installed", ImGuiTableColumnFlags.WidthFixed, 90);
                    ImGui.TableSetupColumn("Missing", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableHeadersRow();

                    foreach (var site in siteDesigns)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        bool isSelected = selectedSite != null && selectedSite.DesignId == site.DesignId;
                        if (site.IsObsolete)
                            ImGui.BeginDisabled();
                        if (ImGui.Selectable($"{ObsoleteDesignUi.Label(site.Name, site.IsObsolete)}###site{site.DesignId}", isSelected, ImGuiSelectableFlags.SpanAllColumns))
                        {
                            _selectedSiteId = site.DesignId;
                            _selectedCrateId = -1;
                        }
                        if (site.IsObsolete)
                            ImGui.EndDisabled();

                        string missing = site.MissingResources.Count == 0
                            ? ""
                            : string.Join(", ", site.MissingResources);
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            string tip = $"{site.Name}\nAssemble cost: {site.IndustryPointCosts:N0} installation points";
                            if (installed != null)
                                tip += "\n" + installed.Tip(site.DesignId);
                            if (missing.Length > 0)
                                tip += $"\nMissing: {missing}";
                            if (site.IsObsolete)
                                tip += "\n" + ObsoleteDesignUi.QueueRefusal;
                            PlainText.Tooltip(tip);
                        }

                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted($"{site.IndustryPointCosts:N0}");
                        if (installed != null)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(installed.Text(site.DesignId));
                        }

                        ImGui.TableNextColumn();
                        ImGui.PushStyleColor(ImGuiCol.Text, missing.Length > 0 ? Styles.BadColor : Styles.DescriptiveColor);
                        ImGui.TextUnformatted(missing.Length > 0 ? missing : "—");
                        ImGui.PopStyleColor();
                    }
                    ImGui.EndTable();
                }
            }
            ImGui.EndChild();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            if (installed != null && selectedId != null)
            {
                ImGui.TextUnformatted($"{installed.Text(selectedId)} at {installed.PlaceName}");
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip(installed.Tip(selectedId));
            }
            bool hasSelection = (selectedCrate != null || selectedSite != null) && hasColony;
            if (!hasSelection)
                ImGui.BeginDisabled();

            var buttonSize = new Vector2(ImGui.GetContentRegionAvail().X, 30);
            ImGui.PushStyleColor(ImGuiCol.Button, Styles.GoodColor * new Vector4(0.6f, 0.6f, 0.6f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Styles.GoodColor * new Vector4(0.8f, 0.8f, 0.8f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Styles.GoodColor * new Vector4(0.5f, 0.5f, 0.5f, 1f));

            if (ImGui.Button("Add to Queue", buttonSize) && hasSelection)
            {
                if (selectedCrate != null)
                {
                    _queueNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                        ? new AddToConstructionQueueCommand(entityId, selectedCrate.DesignId, selectedCrate.ComponentId, colonyId)
                        : new AddToConstructionQueueCommand(entityId, selectedCrate.DesignId, selectedCrate.ComponentId)));
                }
                else if (selectedSite != null)
                {
                    _queueNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(construction.IsShip
                        ? new AddToConstructionQueueCommand(entityId, selectedSite.DesignId, null, colonyId)
                        : new AddToConstructionQueueCommand(entityId, selectedSite.DesignId)));
                }
            }

            ImGui.PopStyleColor(3);
            _queueNotice.Draw(entityId);

            if (!hasSelection)
            {
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    PlainText.Tooltip(hasColony
                        ? "Select a crate or a site-only design"
                        : "No colony in transfer range.");
            }
            else if (ImGui.IsItemHovered())
            {
                string name = selectedCrate != null ? selectedCrate.Name : selectedSite!.Name;
                PlainText.Tooltip($"Add {name} to the build queue");
            }
        }
    }
}

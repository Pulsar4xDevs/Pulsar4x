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
    /// Snapshot-based production-lines UI (the API-layer port of the old engine-backed IndustryDisplay):
    /// renders an entity's <see cref="IndustryView"/> and submits industry commands.
    /// </summary>
    public sealed class ColonyProductionDisplay
    {
        private string? _selectedProdLine;
        private string? _newJobDesignId;
        private int _newJobBatchCount = 1;
        private bool _newJobRepeat = false;
        private bool _newJobAutoInstall = QueueConstructionOnCompletion.Default;
        private bool _rightPaneIsRefit;
        private bool _rightPaneIsUpgrade;
        private bool _rightPaneIsRecycle;
        private string? _upgradeDesignId;
        // Why the last facility upgrade was refused (the selection clears on click, so this draws above it).
        private readonly CommandRefusalNotice _upgradeNotice = new();
        private string? _refitLineId;
        private int _refitShipIndex;
        private int _refitShipId;
        private int _refitTargetIndex = -1;
        private string? _refitAppliedKey;
        private readonly HashSet<int> _refitRemove = new();
        private readonly HashSet<int> _refitMount = new();
        private bool _hideObsoleteRefitTargets = true;
        private bool _hideObsoleteUpgrades = true;
        private readonly Dictionary<string, DesignFilterWidget> _lineFilters = new();
        private readonly MissingInputsPin _missingInputsPins = new();
        private string? _missingInputsRefusal;
        private string? _queueRefusal;
        private string? _recycleRefusal;
        // The job row being dragged, and whose line it is: a drop only lands in the same line.
        const string JobRowPayload = "PRODUCTION_JOB_ROW";
        private int _dragJob = -1;
        private int _dragEntity;
        private string? _dragLineId;

        internal ColonyProductionDisplay() { }

        /// <summary>"Have 5, need 12" for a missing-resource tooltip.</summary>
        public static string HaveNeedText(long have, long need)
            => "Have " + have.ToString("N0") + ", need " + need.ToString("N0");

        /// <summary>How well stock covers a need: enough, some but short, or none at all.</summary>
        public enum HaveNeedStatus { Enough, Partial, Missing }

        /// <summary>A need of 0 or less is always enough; a negative stock counts as none.</summary>
        public static HaveNeedStatus ClassifyHaveNeed(long have, long need)
        {
            if (need <= 0 || have >= need)
                return HaveNeedStatus.Enough;
            if (have > 0)
                return HaveNeedStatus.Partial;
            return HaveNeedStatus.Missing;
        }

        /// <summary>Green for enough, amber for short, red for none.</summary>
        private static Vector4 HaveNeedColor(HaveNeedStatus status)
        {
            switch (status)
            {
                case HaveNeedStatus.Enough: return Styles.GoodColor;
                case HaveNeedStatus.Partial: return Styles.MediocreColor;
                default: return Styles.BadColor;
            }
        }

        /// <summary>Units on hand matching <paramref name="name"/>, or 0 when there is no store.</summary>
        public static long StockOnHand(CargoStorageView? storage, string name)
        {
            if (storage == null || string.IsNullOrEmpty(name))
                return 0;
            long units = 0;
            foreach (var store in storage.Stores)
            {
                if (store.Items == null)
                    continue;
                foreach (var item in store.Items)
                {
                    if (item.Name == name)
                        units += item.Units;
                }
            }
            return units;
        }

        public void Display(int entityId, IndustryView? industry, GlobalUIState uiState, CargoStorageView? cargo, IClientGalaxy? galaxy, ref string? industrySeatRefusal)
        {
            if (industry == null)
            {
                Vector2 topSize = ImGui.GetContentRegionAvail();
                if (ImGui.BeginChild("NoProductionAvailable", new Vector2(topSize.X, 56f), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                    ImGui.Text("You need an installation capable of production. Consider importing one.\n\nExamples: Factory, Shipyard or Refinery");
                    ImGui.PopStyleColor();
                }
                ImGui.EndChild();
                return;
            }

            IndustrySeatDisplay.DrawProduction(entityId, industry, galaxy, uiState, ref industrySeatRefusal);

            _missingInputsPins.Prune(entityId, industry);
            var pinnedJobs = MissingInputsUi.Enabled
                ? _missingInputsPins.PinnedJobs(entityId, industry)
                : Array.Empty<IndustryJobView>();

            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            float footerHeight = MissingInputsUi.Enabled && pinnedJobs.Count > 0
                ? MissingInputsPanel.ReservedHeight(pinnedJobs, windowContentSize.Y)
                : 0f;
            float gap = footerHeight > 0f ? ImGui.GetStyle().ItemSpacing.Y : 0f;
            float columnsHeight = Math.Max(ImGui.GetTextLineHeightWithSpacing() * 4f, windowContentSize.Y - footerHeight - gap);

            ProductionLineDisplay(entityId, industry, uiState, cargo, columnsHeight);

            var selectedLine = industry.ProductionLines.FirstOrDefault(l => l.Id == _selectedProdLine);
            if (selectedLine != null)
            {
                ImGui.SameLine();
                if (ImGui.BeginChild("JobDescriptionPane", new Vector2(windowContentSize.X * 0.5f - 8f, columnsHeight), ImGuiChildFlags.Borders))
                {
                    if (_rightPaneIsUpgrade)
                    {
                        DisplayHelpers.Header("Upgrade " + selectedLine.Name);
                        UpgradeSection(entityId, selectedLine, uiState);
                    }
                    else if (_rightPaneIsRecycle)
                    {
                        DisplayHelpers.Header("Recycle with: " + selectedLine.Name);
                        RecycleDisplay.Draw(entityId, industry, selectedLine, uiState, ref _recycleRefusal);
                    }
                    else if (_rightPaneIsRefit && selectedLine.IsShipyard)
                    {
                        DisplayHelpers.Header("New refit for: " + selectedLine.Name);
                        RefitSection(entityId, industry, selectedLine, uiState);
                    }
                    else
                    {
                        DisplayHelpers.Header("Create a new job for: " + selectedLine.Name);
                        NewJobDisplay(entityId, selectedLine, uiState);
                    }
                }
                ImGui.EndChild();
            }

            if (MissingInputsUi.Enabled && pinnedJobs.Count > 0)
            {
                MissingInputsPanel.Draw(
                    entityId, industry, pinnedJobs, _missingInputsPins, uiState,
                    ref _missingInputsRefusal, footerHeight);
            }
        }

        private void ProductionLineDisplay(int entityId, IndustryView industry, GlobalUIState uiState, CargoStorageView? cargo, float paneHeight)
        {
            if (industry.ProductionLines.Count == 0)
            {
                ImGui.Text("No capacity for construction at this colony.");
                return;
            }

            Vector2 windowContentSize = ImGui.GetContentRegionAvail();
            if (ImGui.BeginChild("ColonyProductionLines", new Vector2(windowContentSize.X * 0.5f, paneHeight), ImGuiChildFlags.Borders))
            {
                DisplayHelpers.Header("Production Lines");

                foreach (var line in industry.ProductionLines)
                {
                    string headerTitle = line.Name;
                    if (line.Jobs.Count == 0)
                        headerTitle += " (Idle)";
                    ImGui.PushID(line.Id);

                    var pop = false;
                    if (_selectedProdLine == line.Id)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Header, Styles.DescriptiveColor);
                        pop = true;
                    }
                    if (ImGui.CollapsingHeader(headerTitle, ImGuiTreeNodeFlags.DefaultOpen))
                    {
                        bool newJob = ImGui.Button("+ New Job");
                        if (TutorialHighlight.On)
                            TutorialHighlight.Item("production-new-job:" + line.Id);
                        if (newJob)
                        {
                            _selectedProdLine = line.Id;
                            _rightPaneIsRefit = false;
                            _rightPaneIsUpgrade = false;
                            _rightPaneIsRecycle = false;
                            _newJobDesignId = null;
                            _newJobBatchCount = 1;
                        }

                        if (line.IsShipyard)
                        {
                            ImGui.SameLine();
                            bool newRefit = ImGui.Button("+ New Refit");
                            if (TutorialHighlight.On)
                                TutorialHighlight.Item("production-new-refit:" + line.Id);
                            if (newRefit)
                            {
                                _selectedProdLine = line.Id;
                                _rightPaneIsRefit = true;
                                _rightPaneIsUpgrade = false;
                                _rightPaneIsRecycle = false;
                            }
                        }

                        if (RecycleUi.HasRecycleButton(industry, line))
                        {
                            ImGui.SameLine();
                            if (ImGui.Button("Recycle"))
                            {
                                _selectedProdLine = line.Id;
                                _rightPaneIsRefit = false;
                                _rightPaneIsUpgrade = false;
                                _rightPaneIsRecycle = true;
                                _recycleRefusal = null;
                            }
                        }

                        ImGui.SameLine();

                        bool noUpgrade = line.UpgradeReason.Length > 0;
                        if (noUpgrade)
                            ImGui.BeginDisabled();
                        if (ImGui.Button("Upgrade " + line.Name))
                        {
                            _selectedProdLine = line.Id;
                            _rightPaneIsRefit = false;
                            _rightPaneIsUpgrade = true;
                            _rightPaneIsRecycle = false;
                            _upgradeDesignId = null;
                        }
                        if (noUpgrade)
                            ImGui.EndDisabled();
                        if (noUpgrade && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            PlainText.Tooltip(line.UpgradeReason);

                        if (line.Jobs.Count > 0)
                        {
                            ImGui.SameLine();
                            ImGui.Text("Progress per day:");
                            ImGui.SameLine();
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                            ImGui.TextUnformatted(RefitJobDisplay.ProgressPerDay(line).ToString());
                            ImGui.PopStyleColor();
                            if (ImGui.IsItemHovered())
                                ImGui.SetTooltip("Assuming all resources needed are available.");
                        }

                        if (line.RepeatBonus > 0)
                        {
                            PlainText.Disabled("Practised: " + line.RepeatItemName + " +" + (line.RepeatBonus * 100).ToString("0.#") + "%");
                            if (ImGui.IsItemHovered())
                                ImGui.SetTooltip("Repeat-job efficiency: each batch of the same recipe in a row adds 2.5% throughput on this line, up to 25%.\nFinishing another recipe retools the line; each idle day loses one batch of practice.");
                        }

                        if (line.Jobs.Count > 0)
                        {
                            JobsTable(entityId, line, uiState, cargo);
                        }

                        if (line.IsShipyard)
                            YardList(line);
                    }
                    if (pop)
                    {
                        ImGui.PopStyleColor();
                    }
                    ImGui.PopID();
                }

                LaunchPads(industry.Pads);
                SpaceportFuel(entityId, industry.SpaceportFuel, uiState);
            }
            ImGui.EndChild();
        }

        /// <summary>
        /// ADA-352: the Spaceport's launch fuel picker, and what it burns per tonne of cargo to and from low orbit.
        /// </summary>
        private static void SpaceportFuel(int colonyId, SpaceportFuelView? fuel, GlobalUIState uiState)
        {
            if (fuel == null || !ImGui.CollapsingHeader("Spaceport launch fuel", ImGuiTreeNodeFlags.DefaultOpen))
                return;
            ImGui.SetNextItemWidth(160);
            if (ImGui.BeginCombo("Launch fuel##spaceportFuel", fuel.FuelName))
            {
                foreach (var option in fuel.Options)
                {
                    string label = option.Name + "  (" + option.ExhaustVelocity_mps.ToString("N0") + " m/s, "
                                   + (option.UpKgPerKg * 1000).ToString("N0") + " kg/t up)";
                    if (ImGui.Selectable(label, option.FuelId == fuel.FuelId) && option.FuelId != fuel.FuelId)
                        uiState.GameClient?.SubmitCommandAsync(new SetSpaceportFuelCommand(colonyId, option.FuelId));
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("What the Spaceport burns to lift and land cargo. Higher exhaust velocity burns less per tonne.");
            ImGui.TextUnformatted("Up to low orbit: " + fuel.UpDv_mps.ToString("N0") + " m/s, " + (fuel.UpKgPerKg * 1000).ToString("N0") + " kg " + fuel.FuelName + " per t of cargo");
            ImGui.TextUnformatted("Down from low orbit: " + fuel.DownDv_mps.ToString("N0") + " m/s, " + (fuel.DownKgPerKg * 1000).ToString("N0") + " kg per t"
                       + (fuel.Aerobraking ? " (aerobraking)" : " (powered landing)"));
            ImGui.TextUnformatted("On hand: " + (fuel.Available_kg / 1000).ToString("N0") + " t " + fuel.FuelName);
        }

        /// <summary>
        /// One compact row per Spaceport launch pad: the heaviest ship it lifts, what holds it and, for a ship that will go short of
        /// crew, the boarding share as a thin amber bar plus the crew warning under the rows.
        /// </summary>
        private static void LaunchPads(IReadOnlyList<LaunchPadStateView> pads)
        {
            if (pads.Count == 0 || !ImGui.CollapsingHeader("Spaceport pads", ImGuiTreeNodeFlags.DefaultOpen))
                return;
            var rows = new List<PowerRow>();
            for (int i = 0; i < pads.Count; i++)
            {
                var pad = pads[i];
                // CrewToBoard is 0 until crew plan phase 3; show a boarding bar only once the engine says something.
                bool crewKnown = pad.CrewShort || pad.CrewToBoard > 0;
                string note = pad.Free ? "free" : pad.FundsReason.Length > 0 ? pad.FundsReason : pad.Reason.Length > 0 ? pad.Reason : pad.CrewShort ? "crew short" : "ready";
                bool held = !pad.Free && (pad.CrewShort || pad.Reason.Length > 0 || pad.FundsReason.Length > 0);
                var detail = new List<(string, string)> { ("Fuel", pad.LaunchFuel.Length > 0 ? pad.LaunchFuel : "-") };
                if (!pad.Free)
                {
                    detail.Add(("Crew needed", pad.CrewRequired.ToString("N0")));
                    if (crewKnown)
                        detail.Add(("Crew to board", pad.CrewToBoard.ToString("N0")));
                }
                rows.Add(new PowerRow
                {
                    Id = "pad-" + i,
                    Chip = pad.Free ? PowerBars.UnservedColour : held ? CrewBars.ShortColour : PowerRing.FullColour,
                    Name = "Pad " + (i + 1) + "  " + (pad.MaxTonnage / 1000.0).ToString("N0") + " t",
                    Value = pad.Free ? "" : crewKnown
                        ? pad.CrewToBoard.ToString("N0") + "/" + pad.CrewRequired.ToString("N0") + " crew"
                        : pad.CrewRequired.ToString("N0") + " crew",
                    Fill = !pad.Free && crewKnown ? CrewBars.Fill(pad.CrewToBoard, pad.CrewRequired) : null,
                    FillColour = pad.CrewShort ? CrewBars.ShortColour : PowerRing.FullColour,
                    Trailing = note,
                    TrailingColour = held ? CrewBars.ShortColour : null,
                    Tooltip = string.Join("\n", new[] { pad.FundsReason, pad.CrewWarning }.Where(t => t.Length > 0)) is { Length: > 0 } padTip ? padTip : null,
                    Detail = detail,
                });
            }
            PowerBars.Rows("##launchPads", rows, 48f);
            foreach (var pad in pads)
            {
                if (!pad.Free && pad.FundsReason.Length > 0)
                    CrewBars.Warning(pad.FundsReason);
                if (!pad.Free && pad.CrewWarning.Length > 0)
                    CrewBars.Warning(pad.CrewWarning);
            }
        }

        private void JobsTable(int entityId, ProductionLineView line, GlobalUIState uiState, CargoStorageView? cargo)
        {
            if (ImGui.BeginTable(line.Name, 4, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("Batch", ImGuiTableColumnFlags.None, 0.1f);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableHeadersRow();

                for (int jobIndex = 0; jobIndex < line.Jobs.Count; jobIndex++)
                {
                    var job = line.Jobs[jobIndex];

                    ImGui.TableNextColumn();
                    bool pinned = MissingInputsUi.Enabled && _missingInputsPins.Contains(entityId, job.JobId);
                    if (pinned)
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.HighlightColor);
                    // The name is the drag handle and the drop target; a line in the gap shows where the job lands.
                    if (ImGui.Selectable(RecycleUi.Name(job) + "##job" + job.JobId))
                        ToggleMissingInputsPin(entityId, job.JobId);
                    if (pinned)
                        ImGui.PopStyleColor();
                    bool nameHovered = ImGui.IsItemHovered();
                    if (ImGui.BeginDragDropSource())
                    {
                        _dragJob = jobIndex;
                        _dragEntity = entityId;
                        _dragLineId = line.Id;
                        ImGui.SetDragDropPayload(JobRowPayload, IntPtr.Zero, 0);
                        ImGui.TextUnformatted(RecycleUi.Name(job));
                        ImGui.EndDragDropSource();
                    }
                    bool sameLine = _dragEntity == entityId && _dragLineId == line.Id && _dragJob < line.Jobs.Count;
                    int dropTo = ReorderDrop.Target(JobRowPayload, sameLine ? _dragJob : -1, jobIndex);
                    if (dropTo >= 0)
                    {
                        if (dropTo != _dragJob)
                            uiState.GameClient?.SubmitCommandAsync(
                                new ChangeIndustryJobPriorityCommand(entityId, line.Id, line.Jobs[_dragJob].JobId, dropTo - _dragJob));
                        _dragJob = -1;
                    }

                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(RefitJobDisplay.Batch(job));
                    if (ImGui.IsItemClicked())
                        ToggleMissingInputsPin(entityId, job.JobId);

                    if (job.Repeat)
                    {
                        ImGui.SameLine();
                        ImGui.Image(uiState.Img_Repeat().ToTextureRef(), new Vector2(16, 16));
                    }

                    ImGui.TableNextColumn();
                    bool stalled = job.MissingResources
                        || job.Refit is { WaitReason.Length: > 0 }
                        || job.Recycle is { WaitReason.Length: > 0 };
                    ImGui.PushStyleColor(ImGuiCol.Text, stalled ? Styles.BadColor : Styles.GoodColor);
                    if (job.Refit is { WaitReason.Length: > 0 } stalledRefit)
                        ImGui.TextUnformatted(RefitJobDisplay.WaitReasonText(stalledRefit.WaitReason));
                    else if (job.Recycle is { WaitReason.Length: > 0 } stalledRecycle)
                        ImGui.TextUnformatted(RecycleUi.WaitReasonText(stalledRecycle.WaitReason));
                    else if (job.Status == "Processing")
                        ImGui.TextUnformatted("Processing (" + job.PercentComplete.ToString("0.#") + "%)");
                    else
                        ImGui.TextUnformatted(job.Status);
                    ImGui.PopStyleColor();
                    if (ImGui.IsItemClicked())
                        ToggleMissingInputsPin(entityId, job.JobId);
                    bool statusHovered = ImGui.IsItemHovered();
                    if (job.IsRefit && RefitJobDisplay.Eta(job) is { } eta)
                    {
                        ImGui.SameLine();
                        PlainText.Disabled(eta);
                    }
                    if (job.FundsReason.Length > 0)
                    {
                        ImGui.SameLine();
                        CrewBars.Badge("funds", CrewBars.ShortColour, job.FundsReason);
                    }
                    if (job.CrewWarning.Length > 0)
                    {
                        ImGui.SameLine();
                        CrewBars.Badge("crew", CrewBars.ShortColour, job.CrewWarning);
                    }

                    if (job.IsRefit && (nameHovered || statusHovered))
                    {
                        ImGui.BeginTooltip();
                        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
                        ImGui.TextUnformatted(RefitJobDisplay.Tooltip(job));
                        ImGui.PopTextWrapPos();
                        ImGui.EndTooltip();
                    }
                    else if (job.IsRecycle && (nameHovered || statusHovered))
                    {
                        ImGui.BeginTooltip();
                        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
                        ImGui.TextUnformatted(RecycleUi.Tooltip(job));
                        ImGui.PopTextWrapPos();
                        ImGui.EndTooltip();
                    }
                    else if (statusHovered)
                    {
                        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 0f);
                        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 0f);
                        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.1f, 0.1f, 0.1f, 1f));
                        ImGui.BeginTooltip();
                        if (ImGui.BeginTable(job.JobId, 2, ImGuiTableFlags.Borders))
                        {
                            ImGui.TableSetupColumn("Resource Required");
                            ImGui.TableSetupColumn("Have / Need");
                            ImGui.TableHeadersRow();
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted("Industry Points");
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(job.ProductionPointsLeft.ToString());

                            foreach (var requirement in job.RemainingRequirements)
                            {
                                long have = StockOnHand(cargo, requirement.Name);
                                var color = HaveNeedColor(ClassifyHaveNeed(have, requirement.Amount));
                                ImGui.PushStyleColor(ImGuiCol.Text, color);
                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(requirement.Name);
                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(HaveNeedText(have, requirement.Amount));
                                ImGui.PopStyleColor();
                            }
                            if (job.CrewRequired > 0)
                            {
                                ImGui.TableNextColumn();
                                ImGui.Text("Crew per ship (from the pool)");
                                ImGui.TableNextColumn();
                                ImGui.TextUnformatted(job.CrewRequired.ToString("N0"));
                            }
                            ImGui.EndTable();
                        }
                        // Bottleneck text (plan v1 item 6): the shortage, and making, spare stock and buying side by side.
                        if (job.MissingResources)
                        {
                            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
                            foreach (var input in job.MissingInputs)
                                if (input.Bottleneck.Length > 0)
                                    ImGui.TextUnformatted(input.Bottleneck);
                            ImGui.PopTextWrapPos();
                        }
                        ImGui.EndTooltip();
                        ImGui.PopStyleColor();
                        ImGui.PopStyleVar(2);
                    }
                    ImGui.TableNextColumn();
                    ActionButtons(entityId, line, job.JobId, jobIndex, uiState);
                    ImGui.TableNextRow();
                }
                // A drag released outside every row drops nothing. Only the dragged line clears it:
                // a line drawn before it would clear it ahead of the drop.
                if (_dragLineId == line.Id && _dragEntity == entityId && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    _dragJob = -1;
                ImGui.EndTable();
            }
        }

        void ToggleMissingInputsPin(int colonyId, string jobId)
        {
            if (MissingInputsUi.Enabled)
                _missingInputsPins.Toggle(colonyId, jobId);
        }

        private void ActionButtons(int entityId, ProductionLineView line, string jobId, int jobIndex, GlobalUIState uiState)
        {
            var invisButtonSize = new Vector2(15, 15);
            ImGui.PushID(jobId);
            if (jobIndex > 0)
            {
                if (ImGui.SmallButton("^"))
                {
                    // Shift-click moves the job to the top: the exact delta to index 0.
                    int delta = ImGui.GetIO().KeyShift ? -jobIndex : -1;
                    uiState.GameClient?.SubmitCommandAsync(
                        new ChangeIndustryJobPriorityCommand(entityId, line.Id, jobId, delta));
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Move up in the production queue.\nShift-click: move to top.");
            }
            else
            {
                ImGui.InvisibleButton("invis1", invisButtonSize);
            }
            ImGui.SameLine();

            if (jobIndex < line.Jobs.Count - 1)
            {
                if (ImGui.SmallButton("v"))
                {
                    // Shift-click moves the job to the bottom: the exact delta to the last index.
                    int delta = ImGui.GetIO().KeyShift ? line.Jobs.Count - 1 - jobIndex : 1;
                    uiState.GameClient?.SubmitCommandAsync(
                        new ChangeIndustryJobPriorityCommand(entityId, line.Id, jobId, delta));
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Move down in the production queue.\nShift-click: move to bottom.");
            }
            else
            {
                ImGui.InvisibleButton("invis2", invisButtonSize);
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("x"))
            {
                uiState.GameClient?.SubmitCommandAsync(
                    new CancelIndustryJobCommand(entityId, line.Id, jobId));
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Cancel the job.");

            ImGui.PopID();
        }

        private void NewJobDisplay(int entityId, ProductionLineView line, GlobalUIState uiState)
        {
            if (line.Constructibles.Count == 0)
            {
                _newJobDesignId = null;
                ImGui.Text("This production line can't build anything the faction knows how to make.");
                return;
            }

            // Snapshots are sorted by name: an insertion or rename must not silently
            // switch the queued design. If the selected design disappears, require a new pick.
            // Look the selection up in the full Constructibles list (not the filtered view) so
            // tightening the filter cannot drop an already-chosen design.
            var selectedDesign = line.Constructibles.FirstOrDefault(d => d.DesignId == _newJobDesignId);
            if (selectedDesign == null)
                _newJobDesignId = null;

            if (!_lineFilters.TryGetValue(line.Id, out var filter))
            {
                filter = new DesignFilterWidget();
                _lineFilters[line.Id] = filter;
            }

            ImGui.NewLine();
            filter.Draw("##jobfilter-" + line.Id, line.Constructibles, DesignFilterWidget.DescribeConstructible, out var filtered);

            ImGui.Text("Select a design:");
            bool designsOpen = ImGui.BeginCombo("###newjobselection", selectedDesign?.Name ?? "Select a design");
            // An open combo has begun its popup, so the combo's own rect is gone: it reports itself only when shut.
            if (!designsOpen)
                TutorialHighlight.Item("production-design-combo");
            if (designsOpen)
            {
                if (filtered.Count == 0)
                {
                    ImGui.BeginDisabled();
                    ImGui.Selectable("No matching designs");
                    ImGui.EndDisabled();
                }
                else
                {
                    foreach (var item in filtered)
                    {
                        // An obsolete design shown with "Hide obsolete" off is greyed: the server refuses a new job for it.
                        bool disabled = item.OverSlip || item.IsObsolete;
                        if (disabled)
                            ImGui.BeginDisabled();
                        if (ImGui.Selectable(ObsoleteDesignUi.Label(item.Name, item.IsObsolete) + "##" + item.DesignId, item.DesignId == _newJobDesignId))
                            _newJobDesignId = item.DesignId;
                        if (TutorialHighlight.On)
                            TutorialHighlight.Item("production-design:" + item.DesignId);
                        if (item.IsObsolete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                            PlainText.Tooltip(ObsoleteDesignUi.QueueRefusal);
                        else if (item.OverSlip && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && item.SlipReason.Length > 0)
                            PlainText.Tooltip(item.SlipReason);
                        if (disabled)
                            ImGui.EndDisabled();
                    }
                }
                ImGui.EndCombo();
            }
            selectedDesign = line.Constructibles.FirstOrDefault(d => d.DesignId == _newJobDesignId);
            if (selectedDesign == null)
                return;

            if (selectedDesign.TemplateName.Length > 0)
                PlainText.Disabled("Template: " + selectedDesign.TemplateName);
            if (selectedDesign.Description.Length > 0)
                PlainText.Wrapped(selectedDesign.Description);

            ImGui.NewLine();
            ImGui.Text("Enter the quantity:");
            if (ImGui.InputInt("##batchcount", ref _newJobBatchCount))
            {
                if (_newJobBatchCount < 1)
                    _newJobBatchCount = 1;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("After this many, the line moves to the next job in the queue.");

            CostsDisplay(selectedDesign);

            if (selectedDesign.Automated)
            {
                ImGui.TextUnformatted(CrewRules.AutomatedState);
            }
            else if (selectedDesign.CrewRequired > 0 || selectedDesign.CrewBerths > 0 || selectedDesign.OfficerSlots > 0)
            {
                bool ship = selectedDesign.CrewBerths > 0 || selectedDesign.OfficerSlots > 0 || selectedDesign.CrewWarning.Length > 0;
                string crewLine = ship
                    ? CrewBars.RequiredVsBerths(selectedDesign.CrewRequired, selectedDesign.CrewBerths)
                    : selectedDesign.CrewRequired.ToString("N0") + " crew";
                if (selectedDesign.OfficerSlots > 0)
                    crewLine += ", " + selectedDesign.OfficerSlots.ToString("N0") + " officer slots";
                ImGui.TextUnformatted(crewLine);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Crew come from this colony's trained-crew pool at launch. The captain is not taken from the pool.");
                CrewBars.Warning(selectedDesign.CrewWarning);
            }

            ImGui.Columns(1);
            ImGui.NewLine();
            ImGui.Checkbox("##repeat", ref _newJobRepeat);
            ImGui.SameLine();
            ImGui.Text("Repeat this job?");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A repeat job will run until cancelled.");

            bool queueDisabled = QueueConstructionOnCompletion.IsDisabled(selectedDesign);
            bool queueConstruction = QueueConstructionOnCompletion.DisplayedValue(_newJobAutoInstall, selectedDesign);
            if (queueDisabled)
                ImGui.BeginDisabled();
            if (ImGui.Checkbox("##queueconstruction", ref queueConstruction) && !QueueConstructionOnCompletion.IsForced(selectedDesign))
                _newJobAutoInstall = queueConstruction;
            bool queueHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
            ImGui.SameLine();
            ImGui.Text("Queue construction on completion?");
            queueHovered |= ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
            if (queueDisabled)
                ImGui.EndDisabled();
            if (queueHovered && QueueConstructionOnCompletion.Tooltip(selectedDesign) is { Length: > 0 } queueTip)
                PlainText.Tooltip(queueTip);

            ImGui.NewLine();

            // A design chosen before it was marked obsolete stays selected but cannot be queued.
            bool queueBlocked = selectedDesign.OverSlip || selectedDesign.IsObsolete;
            if (queueBlocked)
                ImGui.BeginDisabled();
            bool queue = ImGui.Button("Queue the job to " + line.Name);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-queue:" + selectedDesign.DesignId);
            if (queue)
            {
                JobQueueRefusal.Submit(uiState, new QueueIndustryJobCommand(
                    entityId, line.Id, selectedDesign.DesignId, _newJobBatchCount,
                    _newJobRepeat, QueueConstructionOnCompletion.CommandAutoInstall(_newJobAutoInstall, selectedDesign)),
                    ref _queueRefusal);
            }
            JobQueueRefusal.DrawRefusal(ref _queueRefusal);
            if (selectedDesign.IsObsolete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(ObsoleteDesignUi.QueueRefusal);
            else if (selectedDesign.OverSlip && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && selectedDesign.SlipReason.Length > 0)
                PlainText.Tooltip(selectedDesign.SlipReason);
            if (queueBlocked)
                ImGui.EndDisabled();
        }

        private void UpgradeSection(int entityId, ProductionLineView line, GlobalUIState uiState)
        {
            if (line.FacilityDesignName.Length > 0)
                ImGui.TextUnformatted("Current design: " + line.FacilityDesignName);
            _upgradeNotice.Draw(entityId);
            if (line.UpgradeInProgress)
            {
                ImGui.TextUnformatted(line.UpgradeReason);
                return;
            }
            if (line.UpgradeTargets.Count == 0)
            {
                _upgradeDesignId = null;
                ImGui.TextUnformatted(line.UpgradeReason);
                return;
            }

            // Pick by design id so a rename or a new design does not switch the selection.
            var selected = line.UpgradeTargets.FirstOrDefault(t => t.DesignId == _upgradeDesignId);
            if (selected == null)
                _upgradeDesignId = null;

            ImGui.NewLine();
            ImGui.Text("Upgrade to:");
            if (ImGui.BeginCombo("###upgradeselection", selected == null ? "Select a design" : ObsoleteDesignUi.Label(selected.Name, selected.IsObsolete)))
            {
                foreach (var target in ObsoleteDesignUi.Visible(line.UpgradeTargets, t => t.IsObsolete, _hideObsoleteUpgrades))
                {
                    // An obsolete design shown with "Hide obsolete" off is greyed: the server refuses an upgrade to it.
                    if (target.IsObsolete)
                        ImGui.BeginDisabled();
                    if (ImGui.Selectable(ObsoleteDesignUi.Label(target.Name, target.IsObsolete) + "##" + target.DesignId, target.DesignId == _upgradeDesignId))
                        _upgradeDesignId = target.DesignId;
                    if (target.Reason.Length > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(target.Reason);
                    if (target.IsObsolete)
                        ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            if (ObsoleteDesignUi.AnyObsolete(line.UpgradeTargets, t => t.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-upgrades", ref _hideObsoleteUpgrades);
            selected = line.UpgradeTargets.FirstOrDefault(t => t.DesignId == _upgradeDesignId);
            if (selected == null)
                return;

            if (selected.Changes.Count == 0)
            {
                ImGui.TextDisabled("No differences");
            }
            else if (ImGui.BeginTable("##upgrade-changes", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
            {
                foreach (var change in selected.Changes)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(change.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(StatText(change.Old, change.Unit));
                    ImGui.TableNextColumn();
                    ImGui.TextDisabled("->");
                    ImGui.TableNextColumn();
                    // BetterDirection 0: no colour, the stat has no clear better side.
                    int better = Math.Sign(change.New - change.Old) * change.BetterDirection;
                    if (better != 0)
                        ImGui.PushStyleColor(ImGuiCol.Text, better > 0 ? Styles.GoodColor : Styles.BadColor);
                    ImGui.TextUnformatted(StatText(change.New, change.Unit));
                    if (better != 0)
                        ImGui.PopStyleColor();
                }
                ImGui.EndTable();
            }

            ImGui.NewLine();
            ImGui.TextUnformatted(selected.Kind + "  " + selected.PointCost + " installation points");
            foreach (var cost in selected.Costs)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, cost.Available >= cost.PerUnit ? Styles.GoodColor : Styles.BadColor);
                PlainText.Bullet(cost.Name + "  " + cost.PerUnit + " (" + cost.Available + " on hand)");
                ImGui.PopStyleColor();
            }
            ImGui.Text("The line keeps working until the upgrade finishes. Its jobs move to the new design.");

            bool blocked = selected.Reason.Length > 0;
            if (blocked)
                ImGui.BeginDisabled();
            if (ImGui.Button("Queue upgrade to " + selected.Name))
            {
                _upgradeNotice.Watch(entityId, uiState.GameClient?.SubmitCommandAsync(new UpgradeFacilityCommand(entityId, line.Id, selected.DesignId)));
                _upgradeDesignId = null;
            }
            if (blocked)
                ImGui.EndDisabled();
            if (blocked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                PlainText.Tooltip(selected.Reason);
        }

        static string StatText(double value, string unit) => unit switch
        {
            "kg" => Stringify.Mass(value),
            "m³" => Stringify.Volume(value),
            "kWh" => Stringify.EnergyKwh(value),
            "" => Stringify.Quantity(value),
            _ => Stringify.Quantity(value) + " " + unit,
        };

        private void RefitSection(int entityId, IndustryView industry, ProductionLineView line, GlobalUIState uiState)
        {
            if (_refitLineId != line.Id)
            {
                _refitLineId = line.Id;
                _refitShipIndex = 0;
                _refitShipId = 0;
                _refitTargetIndex = -1;
                _refitAppliedKey = null;
                _refitRemove.Clear();
                _refitMount.Clear();
            }

            if (line.RefitPointsPerDay <= 0)
            {
                ImGui.Text("This yard has no refit rate.");
                return;
            }

            if (line.RefitShips.Count == 0)
            {
                ImGui.Text("Ships in range");
                ImGui.BulletText("None");
                return;
            }

            if (_refitShipIndex >= line.RefitShips.Count)
                _refitShipIndex = 0;
            var selected = line.RefitShips[_refitShipIndex];
            if (_refitShipId != selected.EntityId)
            {
                _refitShipId = selected.EntityId;
                _refitTargetIndex = -1;
                _refitAppliedKey = null;
                _refitRemove.Clear();
                _refitMount.Clear();
            }
            if (_refitTargetIndex >= line.RefitTargets.Count)
            {
                _refitTargetIndex = -1;
                _refitAppliedKey = null;
            }

            ImGui.Text("Ship");
            if (ImGui.BeginCombo("###refit-ship", selected.Name + "  " + selected.Mass))
            {
                for (int i = 0; i < line.RefitShips.Count; i++)
                {
                    var ship = line.RefitShips[i];
                    if (ship.OverSlip)
                        ImGui.BeginDisabled();
                    if (ImGui.Selectable(ship.Name + "  " + ship.Mass + "##refit" + ship.EntityId, i == _refitShipIndex))
                        _refitShipIndex = i;
                    if (ship.OverSlip && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && ship.SlipReason.Length > 0)
                        PlainText.Tooltip(ship.SlipReason);
                    if (ship.OverSlip)
                        ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            selected = line.RefitShips[_refitShipIndex];

            string designLabel = _refitTargetIndex >= 0
                ? ObsoleteDesignUi.Label(line.RefitTargets[_refitTargetIndex].Name, line.RefitTargets[_refitTargetIndex].IsObsolete)
                : "None";
            ImGui.Text("Refit to");
            if (ImGui.BeginCombo("###refit-design", designLabel))
            {
                if (ImGui.Selectable("None##refit-design-none", _refitTargetIndex < 0))
                {
                    _refitTargetIndex = -1;
                    _refitAppliedKey = null;
                    _refitRemove.Clear();
                    _refitMount.Clear();
                }
                for (int i = 0; i < line.RefitTargets.Count; i++)
                {
                    var design = line.RefitTargets[i];
                    // Skipped rather than filtered so the index still points into RefitTargets.
                    if (_hideObsoleteRefitTargets && design.IsObsolete)
                        continue;
                    // An obsolete design shown with "Hide obsolete" off is greyed: the server refuses a new refit to it.
                    if (design.IsObsolete)
                        ImGui.BeginDisabled();
                    if (ImGui.Selectable(ObsoleteDesignUi.Label(design.Name, design.IsObsolete) + "##refit-design" + design.DesignId, i == _refitTargetIndex))
                        _refitTargetIndex = i;
                    if (design.IsObsolete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        PlainText.Tooltip(ObsoleteDesignUi.QueueRefusal);
                    if (design.IsObsolete)
                        ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            if (ObsoleteDesignUi.AnyObsolete(line.RefitTargets, t => t.IsObsolete))
                ImGui.Checkbox(ObsoleteDesignUi.HideLabel + "##hide-obsolete-refit", ref _hideObsoleteRefitTargets);

            RefitTargetView? target = _refitTargetIndex >= 0 ? line.RefitTargets[_refitTargetIndex] : null;
            RefitDesignDiffResult? diff = target == null
                ? null
                : RefitDesignDiff.Compute(target, selected.Parts, line.RefitCargo);
            if (target != null && diff != null)
            {
                string key = selected.EntityId + "|" + target.DesignId + "|"
                    + string.Join(",", selected.Parts.Select(part => part.ComponentId)) + "|"
                    + string.Join(",", line.RefitCargo.Select(part => part.ComponentId));
                if (_refitAppliedKey != key)
                {
                    _refitRemove.Clear();
                    _refitMount.Clear();
                    foreach (var id in diff.RemoveInstanceIds)
                        _refitRemove.Add(id);
                    foreach (var id in diff.MountInstanceIds)
                        _refitMount.Add(id);
                    _refitAppliedKey = key;
                }
            }

            // Keep Cost and Queue refit sticky under the lists: a long parts list used to
            // push the button past the child's scroll limit so it could not be reached.
            float reserve = ImGui.GetTextLineHeightWithSpacing()
                + ImGui.GetFrameHeightWithSpacing() * 2
                + ImGui.GetStyle().WindowPadding.Y;
            float listHeight = Math.Max(0f, ImGui.GetContentRegionAvail().Y - reserve);
            if (ImGui.BeginChild("##refit-parts", new Vector2(0, listHeight)))
            {
            ImGui.Text("On the ship");
            if (selected.Parts.Count == 0)
                ImGui.BulletText("None");
            foreach (var part in selected.Parts)
            {
                bool on = _refitRemove.Contains(part.ComponentId);
                if (ImGui.Checkbox(part.Name + "  " + part.Mass + "##rem" + part.ComponentId, ref on))
                {
                    if (on)
                        _refitRemove.Add(part.ComponentId);
                    else
                        _refitRemove.Remove(part.ComponentId);
                }
            }

            ImGui.Text("In the warehouse");
            if (line.RefitCargo.Count == 0)
                ImGui.BulletText("None");
            foreach (var part in line.RefitCargo)
            {
                bool on = _refitMount.Contains(part.ComponentId);
                if (ImGui.Checkbox(part.Name + "  " + part.Mass + "##mnt" + part.ComponentId, ref on))
                {
                    if (on)
                        _refitMount.Add(part.ComponentId);
                    else
                        _refitMount.Remove(part.ComponentId);
                }
            }

            if (diff != null && diff.Missing.Count > 0)
            {
                // Missing parts do not block the refit: the job is queued and waits until a factory produces them.
                ImGui.Text("Not in the warehouse yet (the refit will wait)");
                // A shipyard line builds only ships and refits, so parts go to the colony's fastest line that makes them.
                // Jobs already queued on the colony count as supply, so the button queues only what is still short.
                var buildable = new List<(RefitMissingPartView Part, string LineId, int Batches)>();
                foreach (var missing in diff.Missing)
                {
                    var maker = industry.ProductionLines
                        .Where(l => !l.IsShipyard && l.Constructibles.Any(item => item.DesignId == missing.DesignId))
                        .OrderByDescending(l => l.CurrentRatePerDay)
                        .FirstOrDefault();
                    if (maker != null)
                    {
                        industry.QueuedOutput.TryGetValue(missing.DesignId, out var queued);
                        int output = maker.Constructibles.First(item => item.DesignId == missing.DesignId).OutputAmount;
                        int batches = RefitDesignDiff.BatchesToQueue(missing.Count, queued, output);
                        if (batches > 0)
                            buildable.Add((missing, maker.Id, batches));
                        PlainText.Bullet(missing.Name + "  x" + missing.Count + "  (" + maker.Name + ")"
                            + (queued > 0 ? "  " + queued + " already queued" : ""));
                    }
                    else
                        PlainText.Bullet(missing.Name + "  x" + missing.Count + "  no line here can produce it");
                }
                if (buildable.Count == 0)
                    ImGui.BeginDisabled();
                if (ImGui.Button("Queue production of missing parts"))
                {
                    foreach (var (missing, makerLineId, batches) in buildable)
                    {
                        uiState.GameClient?.SubmitCommandAsync(new QueueIndustryJobCommand(
                            entityId, makerLineId, missing.DesignId, batches, false, false));
                    }
                }
                if (buildable.Count == 0)
                    ImGui.EndDisabled();
            }
            }
            ImGui.EndChild();

            // Same sum as ShipRefitJob.RefitCost: setup once, then each part off, on, or still to be built.
            long cost = line.RefitSetupCost;
            var removeIds = new List<int>();
            var mountIds = new List<int>();
            foreach (var part in selected.Parts)
            {
                if (!_refitRemove.Contains(part.ComponentId))
                    continue;
                cost += part.Cost;
                removeIds.Add(part.ComponentId);
            }
            foreach (var part in line.RefitCargo)
            {
                if (!_refitMount.Contains(part.ComponentId))
                    continue;
                cost += part.Cost;
                mountIds.Add(part.ComponentId);
            }

            var missingParts = diff?.Missing;
            foreach (var part in missingParts ?? Array.Empty<RefitMissingPartView>())
                cost += part.Cost * Math.Max(0, part.Count);
            string? eta = RefitJobDisplay.Eta(cost, line.RefitPointsPerDay);
            ImGui.TextUnformatted("Cost " + cost + (eta == null ? "" : "  (" + eta.ToLowerInvariant() + ")"));
            bool targetObsolete = target != null && target.IsObsolete;
            bool blocked = selected.OverSlip || targetObsolete || !RefitJobDisplay.HasWork(removeIds, mountIds, missingParts);
            if (blocked)
                ImGui.BeginDisabled();
            bool queueRefit = ImGui.Button("Queue refit");
            if (TutorialHighlight.On)
                TutorialHighlight.Item("refit-queue");
            if (queueRefit)
            {
                uiState.GameClient?.SubmitCommandAsync(new QueueShipRefitCommand(
                    entityId, line.Id, selected.EntityId, removeIds, mountIds, target?.DesignId,
                    MountDesignIds: RefitJobDisplay.MountDesignIds(missingParts)));
                _refitRemove.Clear();
                _refitMount.Clear();
            }
            if (blocked)
                ImGui.EndDisabled();
            if (blocked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                string reason = "";
                if (selected.OverSlip)
                {
                    reason = selected.SlipReason.Length > 0
                        ? selected.SlipReason
                        : "That ship is over this slip.";
                    reason += " Ship " + selected.Mass + " kg, slip " + line.SlipSize.ToString("0") + " kg.";
                }
                if (targetObsolete)
                    reason = reason.Length == 0 ? ObsoleteDesignUi.QueueRefusal : reason + "\n" + ObsoleteDesignUi.QueueRefusal;
                if (!RefitJobDisplay.HasWork(removeIds, mountIds, missingParts))
                    reason = reason.Length == 0 ? "Nothing to refit." : reason + "\nNothing to refit.";
                PlainText.Tooltip(reason);
            }
        }

        private static void YardList(ProductionLineView line)
        {
            if (!double.IsPositiveInfinity(line.SlipSize))
                ImGui.TextUnformatted("Slip " + line.SlipSize.ToString("0"));
            ImGui.TextUnformatted("Refit " + line.RefitPointsPerDay.ToString("0") + " / day");

            ImGui.Text("In yard");
            if (line.Hulls.Count == 0)
            {
                ImGui.BulletText("None");
                return;
            }

            foreach (var hull in line.Hulls)
            {
                string row = hull.DesignName + "  " + hull.Name + "  " + hull.Mass;
                if (hull.Reason.Length > 0)
                    row += "  " + hull.Reason;
                PlainText.Bullet(row);
            }
        }

        private void CostsDisplay(ConstructibleItemView design)
        {
            int quantity = _newJobBatchCount;

            ImGui.NewLine();
            ImGui.Text("Inputs Needed:");
            if (ImGui.BeginTable("JobCostsTables", 4, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Cost Per Quantity", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Total Cost", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Available", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableHeadersRow();

                ImGui.TableNextColumn();
                ImGui.Text("");
                ImGui.SameLine();
                ImGui.Text("Industry Points");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(design.IndustryPointsPerUnit.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted((design.IndustryPointsPerUnit * quantity).ToString());
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Total Cost = Cost Per Quantity * Quantity Ordered");
                ImGui.TableNextColumn();
                ImGui.Text("-");
                ImGui.TableNextRow();

                foreach (var cost in design.Costs)
                {
                    var totalCost = quantity * cost.PerUnit;

                    ImGui.TableNextColumn();
                    ImGui.Text("");
                    ImGui.SameLine();
                    ImGui.TextUnformatted(cost.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cost.PerUnit.ToString());
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(totalCost.ToString());
                    if (ImGui.IsItemHovered())
                        PlainText.Tooltip("Total Cost = Cost Per Output * Quantity Ordered\n" + totalCost + " = " + cost.PerUnit + " * " + quantity);
                    ImGui.TableNextColumn();

                    bool short_ = cost.Available < totalCost;
                    if (short_)
                        ImGui.PushStyleColor(ImGuiCol.Text, cost.CanProduce ? Styles.BadColor : Styles.TerribleColor);

                    ImGui.TextUnformatted(Stringify.Quantity(cost.Available));

                    if (short_)
                    {
                        ImGui.PopStyleColor();

                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            PlainText.Colored(HaveNeedColor(ClassifyHaveNeed(cost.Available, totalCost)), HaveNeedText(cost.Available, totalCost));
                            ImGui.SameLine(0, 0);
                            ImGui.TextUnformatted(cost.CanProduce ? ". Import or produce some!" : ". This colony cannot produce it.");
                            ImGui.EndTooltip();
                        }
                    }
                    ImGui.TableNextRow();
                }

                ImGui.EndTable();
            }

            ImGui.NewLine();
            ImGui.Text("Outputs:");

            if (ImGui.BeginTable("JobOutputsTables", 3, Styles.TableFlags | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.None, 0.4f);
                ImGui.TableSetupColumn("Amount Per Quantity", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableHeadersRow();

                ImGui.TableNextColumn();
                ImGui.Text("");
                ImGui.SameLine();
                ImGui.TextUnformatted(design.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(design.OutputAmount.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted((design.OutputAmount * quantity).ToString());

                ImGui.EndTable();
            }
        }
    }
}

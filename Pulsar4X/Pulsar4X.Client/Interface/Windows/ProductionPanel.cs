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
    /// The Production function: every production line and construction queue the faction has, grouped by system and
    /// location, in one table, with the selected line's job form (or the location's head, recycling and pads, or its
    /// construction queue) beside it.
    /// </summary>
    public class ProductionPanel : UniquePulsarGuiWindow<ProductionPanel>
    {
        internal const string Title = "Production";

        enum Pick { Location, Line, Construction }
        enum LineMode { NewJob, Refit, Upgrade }

        /// <summary>One colony or ship with industry or a construction queue.</summary>
        sealed record Location(string SystemId, string SystemName, EntitySnapshot Entity, IndustryView? Industry, ConstructionView? Construction)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
        }

        // Selection and form state; the data is read again every frame.
        int? _entityId;
        string? _systemId;
        Pick _pick = Pick.Line;
        string? _lineId;
        LineMode _lineMode = LineMode.NewJob;
        string _filter = "";
        bool _shortOnly;
        string _designSearch = "";
        bool _hideObsolete = true;
        string? _designId;
        int _quantity = 1;
        bool _repeat;
        bool _autoInstall = QueueConstructionOnCompletion.Default;
        string? _queueRefusal;
        int? _confirmCancel;
        string? _confirmJobId;
        string? _confirmLineId;

        readonly Dictionary<int, ColonyProductionDisplay> _forms = new();
        readonly Dictionary<int, ColonyConstructionDisplay> _construction = new();
        string? _seatRefusal;
        readonly Dictionary<int, string?> _recycleRefusals = new();

        private ProductionPanel() { }

        internal static ProductionPanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<ProductionPanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new ProductionPanel());
        }

        /// <summary>Open the panel showing only jobs short of an input.</summary>
        internal void OpenShort()
        {
            _shortOnly = true;
            _filter = "";
            SetActive(true);
        }

        /// <summary>Open the panel on a location's first line, or keep the last selection when none is given.</summary>
        internal void Open(int? entityId, string? systemId)
        {
            if (entityId is { } id && systemId != null && id != _entityId)
            {
                _entityId = id;
                _systemId = systemId;
                _pick = Pick.Line;
                _lineId = null;
                _lineMode = LineMode.NewJob;
            }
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

                var locations = Locations(galaxy);
                if (locations.Count == 0)
                {
                    ImGui.TextWrapped("Nothing of yours can produce or build. A colony needs a factory, refinery or shipyard; a construction office builds installations.");
                    return;
                }
                var selected = Resolve(locations);

                ImGui.SetNextItemWidth(Math.Min(260f, ImGui.GetContentRegionAvail().X * 0.5f));
                ImGui.InputTextWithHint("##prod-filter", "Filter locations, lines, jobs", ref _filter, 64);
                ImGui.SameLine();
                ImGui.Checkbox("Short only", ref _shortOnly);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Only jobs waiting on an input the location does not hold");

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 900f;
                float rowsHeight = (RowCount(locations) + 1) * ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y;
                var tableSize = sideBySide
                    ? new Vector2(avail.X * 0.55f, avail.Y)
                    : new Vector2(avail.X, Math.Clamp(rowsHeight, avail.Y * 0.2f, avail.Y * 0.6f));
                if (ImGui.BeginChild("##prod-table", tableSize))
                    DisplayTable(locations, galaxy, sideBySide);
                ImGui.EndChild();

                if (sideBySide)
                    ImGui.SameLine();
                if (ImGui.BeginChild("##prod-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                {
                    if (selected != null)
                        DisplayDetail(selected, galaxy);
                }
                ImGui.EndChild();

                // The seat chooser and the appraisal are top-level windows drawn from inside this one.
                IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
                MarketAppraisalDisplay.DrawWindow();
            }
        }

        /// <summary>About how many rows the table draws, so a short table does not take half the panel.</summary>
        private static int RowCount(List<Location> locations)
        {
            int rows = locations.Select(l => l.SystemId).Distinct().Count();
            foreach (var location in locations)
            {
                rows += 1;
                foreach (var line in location.Industry?.ProductionLines ?? Array.Empty<ProductionLineView>())
                    rows += 1 + line.Jobs.Count;
                if (location.Construction is { } construction)
                    rows += 1 + construction.BuildQueue.Count;
            }
            return rows;
        }

        private static List<Location> Locations(IClientGalaxy galaxy)
        {
            var list = new List<Location>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    var industry = e.GetView<IndustryView>();
                    var construction = e.GetView<ConstructionView>();
                    if ((industry == null || industry.ProductionLines.Count == 0) && construction == null) continue;
                    list.Add(new Location(summary.SystemId, summary.Name, e, industry, construction));
                }
            }
            list.Sort((a, b) =>
            {
                int bySystem = string.Compare(a.SystemName, b.SystemName, StringComparison.CurrentCulture);
                if (bySystem != 0) return bySystem;
                int byKind = (a.Entity.Kind == BodyKind.Ship).CompareTo(b.Entity.Kind == BodyKind.Ship);
                return byKind != 0 ? byKind : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            return list;
        }

        /// <summary>The selected location, falling back to the first line anywhere when the selection is gone.</summary>
        private Location? Resolve(List<Location> locations)
        {
            var location = locations.FirstOrDefault(l => l.Entity.Id == _entityId);
            if (location == null)
            {
                location = locations[0];
                _entityId = location.Entity.Id;
                _systemId = location.SystemId;
                _pick = Pick.Line;
                _lineId = null;
            }
            if (_pick == Pick.Line && location.Industry?.ProductionLines.FirstOrDefault(l => l.Id == _lineId) == null)
            {
                var first = location.Industry?.ProductionLines.FirstOrDefault();
                if (first != null)
                    _lineId = first.Id;
                else
                    _pick = location.Construction != null ? Pick.Construction : Pick.Location;
            }
            if (_pick == Pick.Construction && location.Construction == null)
                _pick = Pick.Location;
            return location;
        }

        // ---- Table -----------------------------------------------------------------------------------

        private void DisplayTable(List<Location> locations, IClientGalaxy galaxy, bool roomy)
        {
            bool wide = ImGui.GetContentRegionAvail().X >= 760f;
            int columns = wide ? 6 : 4;
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable("##prod", columns, flags))
                return;

            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Line / job", ImGuiTableColumnFlags.NoHide, 0.34f);
            if (wide)
                ImGui.TableSetupColumn("Batch", ImGuiTableColumnFlags.None, 0.09f);
            ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.None, 0.22f);
            ImGui.TableSetupColumn("Short of", ImGuiTableColumnFlags.None, 0.22f);
            if (wide)
                ImGui.TableSetupColumn("Points left", ImGuiTableColumnFlags.None, 0.1f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, 64f);
            ImGui.TableHeadersRow();

            string filter = _filter.Trim();
            bool manySystems = locations.Select(l => l.SystemId).Distinct().Count() > 1;
            bool groupLocations = locations.Count > 1;
            string? openSystem = null;
            bool systemOpen = true;

            foreach (var location in locations)
            {
                if (!LocationShows(location, filter))
                    continue;

                if (manySystems && location.SystemId != openSystem)
                {
                    if (openSystem != null && systemOpen)
                        ImGui.TreePop();
                    openSystem = location.SystemId;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                    systemOpen = ImGui.TreeNodeEx($"{location.SystemName}###prod-sys-{location.SystemId}",
                        ImGuiTreeNodeFlags.SpanAllColumns);
                }
                if (!systemOpen)
                    continue;

                bool locationOpen = true;
                if (groupLocations)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (filter.Length > 0 || _shortOnly)
                        ImGui.SetNextItemOpen(true);
                    else
                        ImGui.SetNextItemOpen(locations.Count <= 6, ImGuiCond.Once);
                    var nodeFlags = ImGuiTreeNodeFlags.SpanAllColumns | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick;
                    if (_entityId == location.Entity.Id && _pick == Pick.Location)
                        nodeFlags |= ImGuiTreeNodeFlags.Selected;
                    locationOpen = ImGui.TreeNodeEx($"{location.Name}###prod-loc-{location.Entity.Id}", nodeFlags);
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-location", location.Entity.Id);
                    if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                        SelectLocation(location);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Click for the industry head, recycling and launch pads");
                    LocationSummary(location, wide);
                }

                if (locationOpen)
                {
                    if (!groupLocations)
                        LocationHeaderRow(location, wide);
                    foreach (var line in location.Industry?.ProductionLines ?? Array.Empty<ProductionLineView>())
                    {
                        if (LineShows(location, line, filter))
                            LineRows(location, line, wide);
                    }
                    if (location.Construction is { } construction && ConstructionShows(location, construction, filter))
                        ConstructionRows(location, construction, wide);
                    if (groupLocations)
                        ImGui.TreePop();
                }
            }
            if (manySystems && openSystem != null && systemOpen)
                ImGui.TreePop();

            ImGui.EndTable();
        }

        private bool LocationShows(Location location, string filter)
        {
            if (Matches(location.Name, filter)) return !_shortOnly || AnyShort(location);
            foreach (var line in location.Industry?.ProductionLines ?? Array.Empty<ProductionLineView>())
                if (LineShows(location, line, filter)) return true;
            return location.Construction is { } c && ConstructionShows(location, c, filter);
        }

        private bool LineShows(Location location, ProductionLineView line, string filter)
        {
            bool nameHit = filter.Length == 0 || Matches(location.Name, filter) || Matches(line.Name, filter);
            if (!_shortOnly)
                return nameHit || line.Jobs.Any(j => Matches(j.Name, filter));
            return line.Jobs.Any(j => IsShort(j) && (nameHit || Matches(j.Name, filter)));
        }

        private bool ConstructionShows(Location location, ConstructionView construction, string filter)
        {
            if (_shortOnly) return false;
            return filter.Length == 0 || Matches(location.Name, filter) || Matches("Construction", filter)
                || construction.BuildQueue.Any(j => Matches(j.Name, filter));
        }

        private static bool AnyShort(Location location)
            => location.Industry?.ProductionLines.Any(l => l.Jobs.Any(IsShort)) ?? false;

        private static bool IsShort(IndustryJobView job) => job.MissingResources || job.MissingInputs.Count > 0;

        private static bool Matches(string text, string filter)
            => filter.Length == 0 || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        private static void LocationSummary(Location location, bool wide)
        {
            var lines = location.Industry?.ProductionLines ?? Array.Empty<ProductionLineView>();
            int idle = lines.Count(l => l.Jobs.Count == 0);
            int shortJobs = lines.Sum(l => l.Jobs.Count(IsShort));
            if (wide)
                ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            var parts = new List<string>();
            if (location.Industry is { } industry && location.Entity.Kind == BodyKind.Colony)
                parts.Add(industry.IndustryHeadName is { Length: > 0 } name ? "Head " + name : "No industry head");
            if (idle > 0)
                parts.Add(idle == lines.Count ? "all lines idle" : idle == 1 ? "1 line idle" : $"{idle} lines idle");
            if (parts.Count > 0)
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], string.Join(" · ", parts));
            ImGui.TableNextColumn();
            if (shortJobs > 0)
                Finances.ColouredText(Styles.BadColor, shortJobs == 1 ? "1 job short" : $"{shortJobs} jobs short");
            if (wide)
                ImGui.TableNextColumn();
            ImGui.TableNextColumn();
        }

        /// <summary>With one location there are no group rows; its head and summary go in one plain row instead.</summary>
        private void LocationHeaderRow(Location location, bool wide)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == location.Entity.Id && _pick == Pick.Location;
            if (ImGui.Selectable($"{location.Name}###prod-loc-{location.Entity.Id}", selected, ImGuiSelectableFlags.SpanAllColumns))
                SelectLocation(location);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-location", location.Entity.Id);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Click for the industry head, recycling and launch pads");
            LocationSummary(location, wide);
        }

        private void SelectLocation(Location location)
        {
            _entityId = location.Entity.Id;
            _systemId = location.SystemId;
            _pick = Pick.Location;
        }

        private void LineRows(Location location, ProductionLineView line, bool wide)
        {
            int entityId = location.Entity.Id;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == entityId && _pick == Pick.Line && _lineId == line.Id;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen;
            if (line.Jobs.Count == 0)
                flags |= ImGuiTreeNodeFlags.Leaf;
            if (selected)
                flags |= ImGuiTreeNodeFlags.Selected;
            string label = line.Jobs.Count == 0 ? line.Name + " (idle)" : line.Name;
            bool open = ImGui.TreeNodeEx($"{label}###prod-line-{entityId}-{line.Id}", flags);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                SelectLine(location, line, LineMode.NewJob);

            if (wide)
                ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            if (line.CurrentRatePerDay > 0)
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], $"{RefitJobDisplay.ProgressPerDay(line)} points/day");
            ImGui.TableNextColumn();
            if (wide)
                ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            bool newJob = ImGui.SmallButton($"+ Job##{entityId}-{line.Id}");
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-new-job:" + line.Id);
            if (newJob)
                SelectLine(location, line, LineMode.NewJob);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Queue a new job on " + line.Name);

            if (open)
            {
                for (int i = 0; i < line.Jobs.Count; i++)
                {
                    if (_shortOnly && !IsShort(line.Jobs[i]))
                        continue;
                    JobRow(location, line, i, wide);
                }
                ImGui.TreePop();
            }
        }

        private void SelectLine(Location location, ProductionLineView line, LineMode mode)
        {
            _entityId = location.Entity.Id;
            _systemId = location.SystemId;
            _pick = Pick.Line;
            if (_lineId != line.Id || _lineMode != mode)
                _designId = null;
            _lineId = line.Id;
            _lineMode = mode;
        }

        private void JobRow(Location location, ProductionLineView line, int index, bool wide)
        {
            int entityId = location.Entity.Id;
            var job = line.Jobs[index];
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TreeNodeEx($"{RecycleUi.Name(job)}###prod-job-{entityId}-{job.JobId}",
                ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth);
            if (ImGui.IsItemHovered() && (job.IsRefit || job.IsRecycle))
                ImGui.SetTooltip(job.IsRefit ? RefitJobDisplay.Tooltip(job) : RecycleUi.Tooltip(job));

            if (wide)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(RefitJobDisplay.Batch(job) + (job.Repeat ? " (repeat)" : ""));
            }

            ImGui.TableNextColumn();
            bool stalled = IsShort(job) || job.Refit is { WaitReason.Length: > 0 } || job.Recycle is { WaitReason.Length: > 0 };
            string status = job.Refit is { WaitReason.Length: > 0 } refit ? RefitJobDisplay.WaitReasonText(refit.WaitReason)
                : job.Recycle is { WaitReason.Length: > 0 } recycle ? RecycleUi.WaitReasonText(recycle.WaitReason)
                : job.Status == "Processing" ? $"Processing {job.PercentComplete:0.#}%"
                : job.Status;
            if (stalled)
                Finances.ColouredText(Styles.BadColor, status);
            else
                ImGui.TextUnformatted(status);
            if (job.IsRefit && RefitJobDisplay.Eta(job) is { } eta)
            {
                ImGui.SameLine();
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], eta);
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

            ImGui.TableNextColumn();
            ShortOf(job, location);

            if (wide)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(job.ProductionPointsLeft.ToString("N0"));
            }

            ImGui.TableNextColumn();
            JobButtons(entityId, line, job, index);
        }

        private static void ShortOf(IndustryJobView job, Location location)
        {
            if (job.MissingInputs.Count > 0)
            {
                string text = string.Join(", ", job.MissingInputs.Select(m => $"{m.Name} {m.Short:N0}"));
                Finances.ColouredText(Styles.BadColor, text);
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    if (ImGui.BeginTable("##short-tip", 3, Styles.TableFlags))
                    {
                        ImGui.TableSetupColumn("Input");
                        ImGui.TableSetupColumn("Have");
                        ImGui.TableSetupColumn("Need");
                        ImGui.TableHeadersRow();
                        foreach (var m in job.MissingInputs)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(m.Name);
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(m.InStock.ToString("N0"));
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(m.Required.ToString("N0"));
                        }
                        ImGui.EndTable();
                    }
                    foreach (var m in job.MissingInputs)
                    {
                        if (m.CanBuild)
                            Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], $"{m.Name}: {location.Name}'s {m.LineName} can make it");
                    }
                    ImGui.EndTooltip();
                }
            }
            else if (job.MissingResources)
            {
                Finances.ColouredText(Styles.BadColor, "inputs");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    foreach (var r in job.RemainingRequirements)
                        ImGui.TextUnformatted($"{r.Name}: need {r.Amount:N0}");
                    ImGui.EndTooltip();
                }
            }
        }

        private void JobButtons(int entityId, ProductionLineView line, IndustryJobView job, int index)
        {
            ImGui.PushID($"{entityId}-{job.JobId}");
            if (index > 0)
            {
                if (ImGui.SmallButton("^"))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(
                        entityId, line.Id, job.JobId, ImGui.GetIO().KeyShift ? -index : -1));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Move up. Shift-click: to the top.");
            }
            else
            {
                ImGui.InvisibleButton("##up", ImGui.CalcTextSize("^") + ImGui.GetStyle().FramePadding * 2);
            }
            ImGui.SameLine(0, 2);
            if (index < line.Jobs.Count - 1)
            {
                if (ImGui.SmallButton("v"))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(
                        entityId, line.Id, job.JobId, ImGui.GetIO().KeyShift ? line.Jobs.Count - 1 - index : 1));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Move down. Shift-click: to the bottom.");
            }
            else
            {
                ImGui.InvisibleButton("##down", ImGui.CalcTextSize("v") + ImGui.GetStyle().FramePadding * 2);
            }
            ImGui.SameLine(0, 2);
            if (ImGui.SmallButton("x"))
            {
                _confirmCancel = entityId;
                _confirmLineId = line.Id;
                _confirmJobId = job.JobId;
                ImGui.OpenPopup("##cancel-job");
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Cancel the job");
            if (ImGui.BeginPopup("##cancel-job"))
            {
                ImGui.TextUnformatted($"Cancel {RecycleUi.Name(job)}?");
                if (ImGui.Button("Cancel the job") && _confirmCancel is { } colony && _confirmLineId != null && _confirmJobId != null)
                {
                    _uiState.GameClient?.SubmitCommandAsync(new CancelIndustryJobCommand(colony, _confirmLineId, _confirmJobId));
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Keep it"))
                    ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }

        private void ConstructionRows(Location location, ConstructionView construction, bool wide)
        {
            int entityId = location.Entity.Id;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == entityId && _pick == Pick.Construction;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen;
            if (construction.BuildQueue.Count == 0)
                flags |= ImGuiTreeNodeFlags.Leaf;
            if (selected)
                flags |= ImGuiTreeNodeFlags.Selected;
            string label = construction.BuildQueue.Count == 0 ? "Construction (idle)" : $"Construction ({construction.BuildQueue.Count})";
            bool open = ImGui.TreeNodeEx($"{label}###prod-cons-{entityId}", flags);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
            {
                _entityId = entityId;
                _systemId = location.SystemId;
                _pick = Pick.Construction;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Installations being mounted or assembled. Click to add to or reorder the queue.");

            if (wide)
                ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            if (construction.PointsPerDay > 0)
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], $"{construction.PointsPerDay:N0} points/day");
            ImGui.TableNextColumn();
            if (wide)
                ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"+ Add##cons-{entityId}"))
            {
                _entityId = entityId;
                _systemId = location.SystemId;
                _pick = Pick.Construction;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Add an installation to the queue");

            if (!open)
                return;

            long before = 0;
            foreach (var job in construction.BuildQueue)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TreeNodeEx($"{job.Name}###prod-cjob-{entityId}-{before}-{job.DesignId}",
                    ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(job.TargetName.Length > 0 ? $"{job.Kind} on {job.TargetName}" : job.Kind);
                if (wide)
                {
                    ImGui.TableNextColumn();
                    Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], job.Kind);
                }
                ImGui.TableNextColumn();
                long remaining = job.PointCost - job.PointsAccumulated;
                string eta = construction.PointsPerDay > 0 ? " · " + Days((double)(before + remaining) / construction.PointsPerDay) : "";
                ImGui.TextUnformatted($"{job.Progress * 100:0.#}%{eta}");
                before += remaining;
                ImGui.TableNextColumn();
                if (wide)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(remaining.ToString("N0"));
                }
                ImGui.TableNextColumn();
            }
            ImGui.TreePop();
        }

        private static string Days(double days)
            => days < 1 ? "< 1 day" : days < 365 ? $"{days:0.#} days" : $"{days / 365.0:0.#} years";

        // ---- Detail ----------------------------------------------------------------------------------

        private void DisplayDetail(Location location, IClientGalaxy galaxy)
        {
            int entityId = location.Entity.Id;
            switch (_pick)
            {
                case Pick.Location:
                    DisplayHelpers.Header(location.Name);
                    LocationDetail(location, galaxy);
                    break;
                case Pick.Construction:
                    DisplayHelpers.Header("Construction at " + location.Name);
                    if (!_construction.TryGetValue(entityId, out var display))
                        _construction[entityId] = display = new ColonyConstructionDisplay();
                    display.Display(entityId, location.Construction, _uiState);
                    break;
                case Pick.Line:
                    var line = location.Industry?.ProductionLines.FirstOrDefault(l => l.Id == _lineId);
                    if (line != null && location.Industry != null)
                        LineDetail(location, location.Industry, line);
                    break;
            }
        }

        private void LocationDetail(Location location, IClientGalaxy galaxy)
        {
            int entityId = location.Entity.Id;
            if (location.Industry is not { } industry)
            {
                ImGui.TextDisabled("No production lines here; see its construction queue.");
                return;
            }

            if (location.Entity.Kind == BodyKind.Colony)
            {
                IndustrySeatDisplay.DrawProduction(entityId, industry, galaxy, _uiState, ref _seatRefusal);
            }

            if (RecycleDisplay.HasRows(industry))
            {
                _recycleRefusals.TryGetValue(entityId, out var recycleRefusal);
                RecycleDisplay.Draw(entityId, industry, _uiState, ref recycleRefusal);
                _recycleRefusals[entityId] = recycleRefusal;
            }

            ColonyProductionDisplay.LaunchPads(industry.Pads);

            foreach (var line in industry.ProductionLines)
            {
                if (!line.IsShipyard) continue;
                ImGui.SeparatorText(line.Name);
                ColonyProductionDisplay.YardList(line);
            }
        }

        private void LineDetail(Location location, IndustryView industry, ProductionLineView line)
        {
            int entityId = location.Entity.Id;
            DisplayHelpers.Header($"{line.Name} at {location.Name}");

            Mode(LineMode.NewJob, "New job", null);
            if (line.IsShipyard)
            {
                ImGui.SameLine();
                Mode(LineMode.Refit, "Refit", null);
            }
            ImGui.SameLine();
            Mode(LineMode.Upgrade, "Upgrade", line.UpgradeReason.Length > 0 ? line.UpgradeReason : null);
            ImGui.Spacing();

            if (!_forms.TryGetValue(entityId, out var form))
                _forms[entityId] = form = new ColonyProductionDisplay();

            switch (_lineMode)
            {
                case LineMode.Refit when line.IsShipyard:
                    form.RefitSection(entityId, industry, line, _uiState);
                    break;
                case LineMode.Upgrade when line.UpgradeReason.Length == 0:
                    form.UpgradeSection(entityId, line, _uiState);
                    break;
                default:
                    NewJob(entityId, line);
                    break;
            }
        }

        private void Mode(LineMode mode, string label, string? disabledReason)
        {
            bool on = _lineMode == mode;
            if (disabledReason != null)
                ImGui.BeginDisabled();
            if (on)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.SmallButton(label + "##mode"))
            {
                _lineMode = mode;
                _designId = null;
            }
            if (on)
                ImGui.PopStyleColor();
            if (disabledReason != null)
            {
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(disabledReason);
            }
        }

        private void NewJob(int entityId, ProductionLineView line)
        {
            if (line.Constructibles.Count == 0)
            {
                ImGui.TextWrapped("This line can't build anything the faction knows how to make.");
                return;
            }

            ImGui.SetNextItemWidth(90f);
            if (ImGui.InputInt("Quantity##prod-qty", ref _quantity) && _quantity < 1)
                _quantity = 1;
            ImGui.SameLine();
            ImGui.Checkbox("Repeat", ref _repeat);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("A repeat job runs until cancelled.");
            ImGui.SameLine();
            ImGui.Checkbox("Install when done", ref _autoInstall);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Queue construction of the finished installation. Some designs force it on or off; the row says so.");

            ImGui.SetNextItemWidth(Math.Min(240f, ImGui.GetContentRegionAvail().X * 0.6f));
            ImGui.InputTextWithHint("##prod-design-search", "Search designs", ref _designSearch, 64);
            if (ObsoleteDesignUi.AnyObsolete(line.Constructibles, d => d.IsObsolete))
            {
                ImGui.SameLine();
                ImGui.Checkbox("Hide obsolete", ref _hideObsolete);
            }

            JobQueueRefusal.DrawRefusal(ref _queueRefusal);

            var designs = ObsoleteDesignUi.Visible(line.Constructibles, d => d.IsObsolete, _hideObsolete)
                .Where(d => Matches(d.Name, _designSearch.Trim()) || Matches(d.TemplateName, _designSearch.Trim()))
                .ToList();
            var chosen = line.Constructibles.FirstOrDefault(d => d.DesignId == _designId);
            float listHeight = chosen != null ? ImGui.GetContentRegionAvail().Y * 0.5f : 0f;

            if (ImGui.BeginTable("##prod-designs", 3,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV,
                    new Vector2(0, listHeight)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.6f);
                ImGui.TableSetupColumn("Points", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 56f);
                ImGui.TableHeadersRow();
                foreach (var design in designs)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    bool blocked = design.OverSlip || design.IsObsolete;
                    bool short_ = design.Costs.Any(c => c.Available < c.PerUnit * _quantity);
                    if (short_ && !blocked)
                        ImGui.PushStyleColor(ImGuiCol.Text, Styles.OkColor);
                    if (ImGui.Selectable(ObsoleteDesignUi.Label(design.Name, design.IsObsolete) + "##d" + design.DesignId,
                            design.DesignId == _designId, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap))
                        _designId = design.DesignId;
                    if (short_ && !blocked)
                        ImGui.PopStyleColor();
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-design:" + design.DesignId);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(design.IsObsolete ? ObsoleteDesignUi.QueueRefusal
                            : design.OverSlip && design.SlipReason.Length > 0 ? design.SlipReason
                            : short_ ? "Some inputs are short for this quantity; select it to see which."
                            : design.Description.Length > 0 ? design.Description : design.Name);

                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted((design.IndustryPointsPerUnit * _quantity).ToString("N0"));

                    ImGui.TableNextColumn();
                    if (blocked)
                        ImGui.BeginDisabled();
                    bool queue = ImGui.SmallButton("Queue##q" + design.DesignId);
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-queue:" + design.DesignId);
                    if (blocked)
                        ImGui.EndDisabled();
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(blocked
                            ? design.IsObsolete ? ObsoleteDesignUi.QueueRefusal : design.SlipReason
                            : $"Queue {_quantity} {design.Name} on {line.Name}{(_repeat ? ", repeating" : "")}");
                    if (queue)
                    {
                        _designId = design.DesignId;
                        JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(
                            entityId, line.Id, design.DesignId, _quantity, _repeat,
                            QueueConstructionOnCompletion.CommandAutoInstall(_autoInstall, design)), ref _queueRefusal);
                    }
                }
                ImGui.EndTable();
            }

            if (chosen != null)
                DesignDetail(chosen, entityId);
        }

        private void DesignDetail(ConstructibleItemView design, int entityId)
        {
            ImGui.SeparatorText(design.Name);
            if (!design.IsShipDesign)
            {
                if (ImGui.SmallButton("Appraise##prod-appraise"))
                    MarketAppraisalDisplay.Open(entityId, design.DesignId, design.Name, _uiState.GameClient);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Open the appraisal for this design, per 1, 100 and 1,000");
            }
            if (design.TemplateName.Length > 0)
                ImGui.TextDisabled("Template: " + design.TemplateName);
            if (design.Description.Length > 0)
                ImGui.TextWrapped(design.Description);

            if (ImGui.BeginTable("##prod-costs", 4, Styles.TableFlags))
            {
                ImGui.TableSetupColumn("Input");
                ImGui.TableSetupColumn("Each");
                ImGui.TableSetupColumn($"For {_quantity}");
                ImGui.TableSetupColumn("Have");
                ImGui.TableHeadersRow();

                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Industry points");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(design.IndustryPointsPerUnit.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted((design.IndustryPointsPerUnit * _quantity).ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextDisabled("-");

                foreach (var cost in design.Costs)
                {
                    long total = cost.PerUnit * _quantity;
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cost.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cost.PerUnit.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(total.ToString("N0"));
                    ImGui.TableNextColumn();
                    bool short_ = cost.Available < total;
                    if (short_)
                        Finances.ColouredText(cost.CanProduce ? Styles.BadColor : Styles.TerribleColor, Stringify.Quantity(cost.Available));
                    else
                        ImGui.TextUnformatted(Stringify.Quantity(cost.Available));
                    if (short_ && ImGui.IsItemHovered())
                        ImGui.SetTooltip(ColonyProductionDisplay.HaveNeedText(cost.Available, total)
                            + (cost.CanProduce ? ". Import or produce some." : ". This colony cannot produce it."));
                }
                ImGui.EndTable();
            }

            ImGui.TextUnformatted($"Makes {design.OutputAmount * _quantity:N0} {design.Name}");

            if (design.Automated)
            {
                ImGui.TextUnformatted(CrewRules.AutomatedState);
            }
            else if (design.CrewRequired > 0 || design.CrewBerths > 0 || design.OfficerSlots > 0)
            {
                bool ship = design.CrewBerths > 0 || design.OfficerSlots > 0 || design.CrewWarning.Length > 0;
                string crew = ship
                    ? CrewBars.RequiredVsBerths(design.CrewRequired, design.CrewBerths)
                    : design.CrewRequired.ToString("N0") + " crew";
                if (design.OfficerSlots > 0)
                    crew += ", " + design.OfficerSlots.ToString("N0") + " officer slots";
                ImGui.TextUnformatted(crew);
                CrewBars.Warning(design.CrewWarning);
            }

            if (QueueConstructionOnCompletion.Tooltip(design) is { Length: > 0 } installNote)
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], installNote);
        }
    }
}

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
    /// The Production function (docs/design/ui-production-window.md): a summary line, an overview of every place's lines
    /// and queues saying what each is doing and when it finishes, with the fix beside any job that waits, and a detail
    /// pane for the one line, job, place or installation queue picked.
    /// </summary>
    public class ProductionPanel : UniquePulsarGuiWindow<ProductionPanel>
    {
        internal const string Title = "Production";

        enum Pick { Place, Line, Job, Installations }
        enum LineTab { AddJob, Refit, Upgrade }

        /// <summary>One colony or ship with production lines or an installation queue.</summary>
        sealed record Place(string SystemId, string SystemName, EntitySnapshot Entity, IndustryView? Industry, ConstructionView? Construction)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public IReadOnlyList<ProductionLineView> Lines => Industry?.ProductionLines ?? Array.Empty<ProductionLineView>();
        }

        const string PointsHelp = "Industry points are a line's work per day. Each item needs a set number of them, and its inputs. "
            + "Power, workers and infrastructure scale the rate shown, so times are estimates.";

        // Selection and form state; the data is read again every frame.
        int? _entityId;
        string? _systemId;
        Pick _pick = Pick.Line;
        string? _lineId;
        string? _jobId;
        LineTab? _selectTab;
        string _filter = "";
        bool _waitingOnly;
        string _designSearch = "";
        bool _hideObsolete = true;
        string? _designId;
        int _quantity = 1;
        bool _repeat;
        bool _autoInstall = QueueConstructionOnCompletion.Default;
        string? _queueRefusal;
        string? _fixRefusal;
        (int EntityId, string LineId, string JobId, string Name)? _confirmCancel;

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

        /// <summary>Open the panel showing only jobs waiting for an input.</summary>
        internal void OpenShort()
        {
            _waitingOnly = true;
            _filter = "";
            SetActive(true);
        }

        /// <summary>Open the panel on a place's first line, or keep the last selection when none is given.</summary>
        internal void Open(int? entityId, string? systemId)
        {
            if (entityId is { } id && systemId != null && id != _entityId)
            {
                _entityId = id;
                _systemId = systemId;
                _pick = Pick.Line;
                _lineId = null;
                _selectTab = LineTab.AddJob;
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

                var places = Places(galaxy);
                if (places.Count == 0)
                {
                    ImGui.TextWrapped("Nothing of yours can make anything yet. A colony needs a factory, refinery or shipyard to have "
                        + "production lines, or a construction office to assemble installations.");
                    return;
                }
                var selected = Resolve(places);

                Summary(places);
                JobQueueRefusal.DrawRefusal(ref _fixRefusal);

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 1000f;
                float rowsHeight = (RowCount(places) + 1) * ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().WindowPadding.Y * 2;
                var overviewSize = sideBySide
                    ? new Vector2(avail.X * 0.5f, avail.Y)
                    : new Vector2(avail.X, Math.Clamp(rowsHeight, Math.Min(6 * ImGui.GetFrameHeightWithSpacing(), avail.Y * 0.5f), avail.Y * 0.5f));
                if (ImGui.BeginChild("##prod-table", overviewSize))
                    Overview(places);
                ImGui.EndChild();

                if (sideBySide)
                    ImGui.SameLine();
                else
                    ImGui.Spacing();
                if (ImGui.BeginChild("##prod-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                {
                    if (selected != null)
                        Detail(selected, galaxy);
                }
                ImGui.EndChild();

                // The seat chooser and the appraisal are top-level windows drawn from inside this one.
                IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
                MarketAppraisalDisplay.DrawWindow();
            }
        }

        // ---- What the rows say ------------------------------------------------------------------------

        static bool Waiting(IndustryJobView job)
            => job.MissingResources || job.MissingInputs.Count > 0 || job.WaitReason.Length > 0
               || job.Refit is { WaitReason.Length: > 0 } || job.Recycle is { WaitReason.Length: > 0 };

        static bool Working(IndustryJobView job) => job.Status == "Processing" && !Waiting(job);

        static string JobName(IndustryJobView job) => job.IsRefit ? RefitJobDisplay.Name(job) : RecycleUi.Name(job);

        /// <summary>"1 of 2 made", or for a repeat job "repeating, 1 of 2 in this batch". Refits and recycling are one item.</summary>
        static string Count(IndustryJobView job)
        {
            if (job.IsRefit || job.IsRecycle) return "";
            if (job.Repeat)
                return job.NumberOrdered == 1 ? "repeating" : $"repeating, {job.NumberCompleted} of {job.NumberOrdered} in this batch";
            return $"{job.NumberCompleted} of {job.NumberOrdered} made";
        }

        /// <summary>What a waiting job is waiting for, in a few words.</summary>
        static string WaitText(IndustryJobView job)
        {
            if (job.Refit is { WaitReason.Length: > 0 } refit)
                return RefitJobDisplay.WaitReasonText(refit.WaitReason).Replace("\n", "; ");
            if (job.Recycle is { WaitReason.Length: > 0 } recycle)
                return RecycleUi.WaitReasonText(recycle.WaitReason).Replace("\n", "; ");
            if (job.WaitReason.Length > 0)
                return job.WaitReason;
            if (job.MissingInputs.Count > 0)
                return "Needs " + string.Join(", ", job.MissingInputs.Select(m => m.Name));
            if (job.RemainingRequirements.Count > 0)
                return "Needs " + string.Join(", ", job.RemainingRequirements.Select(r => r.Name));
            return "Waiting for inputs";
        }

        /// <summary>The line's state in a word, and its colour (null for the normal text colour).</summary>
        static (string Text, Vector4? Colour) LineState(ProductionLineView line)
        {
            if (line.Jobs.Count == 0)
                return ("Idle: nothing queued", Dim);
            if (line.Jobs.Any(j => j.FundsReason.Length > 0))
                return ("Paused: funds negative", Styles.BadColor);
            if (line.Jobs.Any(Working))
                return line.Jobs.Any(Waiting) ? ("Working, a job waits", null) : ("Working", null);
            if (line.Jobs.All(Waiting))
                return ("Waiting for inputs", Styles.BadColor);
            return ("Starting", null);
        }

        static Vector4 Dim => ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];

        /// <summary>The line's rate: what it is spending now, else its best rate for anything it makes.</summary>
        static double LineRate(ProductionLineView line)
            => line.CurrentRatePerDay > 0 ? line.CurrentRatePerDay
                : line.Constructibles.Count > 0 ? line.Constructibles.Max(d => d.LinePointsPerDay) : 0;

        /// <summary>
        /// When each job on the line finishes, counted down the queue: the line's points go to the first job that can use
        /// them, so a waiting job takes none and a repeating job takes them all.
        /// </summary>
        static string[] Finishes(ProductionLineView line)
        {
            var result = new string[line.Jobs.Count];
            double points = 0;
            bool behindRepeat = false;
            for (int i = 0; i < line.Jobs.Count; i++)
            {
                var job = line.Jobs[i];
                if (job.IsRefit)
                {
                    result[i] = Waiting(job) ? "when ready" : RefitJobDisplay.Eta(job) is { } eta ? eta.Replace("About", "about") : "";
                    continue;
                }
                if (job.IsRecycle)
                {
                    result[i] = Waiting(job) ? "when ready" : "";
                    continue;
                }
                var design = line.Constructibles.FirstOrDefault(d => d.DesignId == job.DesignId);
                double rate = design != null && design.LinePointsPerDay > 0 ? design.LinePointsPerDay : line.CurrentRatePerDay;
                if (behindRepeat)
                    result[i] = "after the repeat";
                else if (Waiting(job))
                    result[i] = "when inputs come";
                else if (rate <= 0)
                    result[i] = "";
                else
                {
                    long perItem = design?.IndustryPointsPerUnit ?? 0;
                    int itemsLeft = Math.Max(1, job.NumberOrdered - job.NumberCompleted);
                    points += job.ProductionPointsLeft + (itemsLeft - 1) * perItem;
                    result[i] = (job.Repeat ? "batch " : "") + Days(points / rate);
                }
                if (job.Repeat && !Waiting(job))
                    behindRepeat = true;
            }
            return result;
        }

        static string Days(double days)
        {
            if (days < 1)
                return "under a day";
            if (days < 365)
                return Math.Round(days, 1) == 1 ? "about 1 day" : $"about {days:0.#} days";
            return Math.Round(days / 365.0, 1) == 1 ? "about 1 year" : $"about {days / 365.0:0.#} years";
        }

        static void Hint(string text)
        {
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                DisplayHelpers.SetTooltipUnformatted(text);
        }

        static void DimText(string text) => Finances.ColouredText(Dim, text);

        static void Coloured(string text, Vector4? colour)
        {
            if (colour is { } c)
                Finances.ColouredText(c, text);
            else
                ImGui.TextUnformatted(text);
        }

        // ---- Places ------------------------------------------------------------------------------------

        private static List<Place> Places(IClientGalaxy galaxy)
        {
            var list = new List<Place>();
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
                    list.Add(new Place(summary.SystemId, summary.Name, e, industry, construction));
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

        /// <summary>The selected place, falling back to the first line anywhere when the selection is gone.</summary>
        private Place? Resolve(List<Place> places)
        {
            var place = places.FirstOrDefault(l => l.Entity.Id == _entityId);
            if (place == null)
            {
                place = places[0];
                _entityId = place.Entity.Id;
                _systemId = place.SystemId;
                _pick = Pick.Line;
                _lineId = null;
            }
            if (_pick == Pick.Job)
            {
                var line = place.Lines.FirstOrDefault(l => l.Id == _lineId);
                if (line == null || line.Jobs.All(j => j.JobId != _jobId))
                    _pick = Pick.Line;
            }
            if (_pick == Pick.Line && place.Lines.FirstOrDefault(l => l.Id == _lineId) == null)
            {
                var first = place.Lines.FirstOrDefault();
                if (first != null)
                    _lineId = first.Id;
                else
                    _pick = place.Construction != null ? Pick.Installations : Pick.Place;
            }
            if (_pick == Pick.Installations && place.Construction == null)
                _pick = Pick.Place;
            return place;
        }

        /// <summary>About how many rows the overview draws, so a short one does not take half the panel.</summary>
        private static int RowCount(List<Place> places)
        {
            int rows = places.Select(l => l.SystemId).Distinct().Count();
            foreach (var place in places)
            {
                rows += 1;
                foreach (var line in place.Lines)
                {
                    rows += 1 + line.Jobs.Count;
                    rows += line.Jobs.Where(Waiting).Sum(j => Math.Max(1, j.MissingInputs.Count));
                }
                if (place.Construction is { } construction)
                    rows += 1 + construction.BuildQueue.Count;
            }
            return rows;
        }

        // ---- Summary line ------------------------------------------------------------------------------

        private void Summary(List<Place> places)
        {
            var lines = places.SelectMany(p => p.Lines).ToList();
            int working = lines.Count(l => l.Jobs.Any(Working));
            int idle = lines.Count(l => l.Jobs.Count == 0);
            int waiting = lines.Sum(l => l.Jobs.Count(Waiting));

            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(lines.Count == 1 ? (working == 1 ? "The line is working" : "The line is not working")
                : $"{working} of {lines.Count} lines working");
            if (idle > 0)
            {
                ImGui.SameLine();
                DimText(idle == 1 ? "· 1 idle" : $"· {idle} idle");
            }
            if (waiting > 0)
            {
                ImGui.SameLine();
                Finances.ColouredText(Styles.BadColor, waiting == 1 ? "· 1 job waiting for inputs" : $"· {waiting} jobs waiting for inputs");
            }
            if (waiting > 0 || _waitingOnly)
            {
                ImGui.SameLine();
                ImGui.Checkbox("Waiting only", ref _waitingOnly);
                Hint("Show only the jobs that are waiting for an input, and their lines.");
            }
            if (places.Count > 1)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(Math.Max(120f, Math.Min(240f, ImGui.GetContentRegionAvail().X)));
                ImGui.InputTextWithHint("##prod-filter", "Find a place, line or job", ref _filter, 64);
            }
        }

        // ---- Overview ----------------------------------------------------------------------------------

        private void Overview(List<Place> places)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX;
            if (!ImGui.BeginTable("##prod", 4, flags))
                return;

            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Line / job", ImGuiTableColumnFlags.NoHide, 0.5f);
            ImGui.TableSetupColumn("Progress", ImGuiTableColumnFlags.None, 0.32f);
            ImGui.TableSetupColumn("Done in", ImGuiTableColumnFlags.None, 0.18f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Add job").X + ImGui.GetStyle().FramePadding.X * 2 + 6);
            ImGui.TableHeadersRow();

            string filter = _filter.Trim();
            bool manySystems = places.Select(l => l.SystemId).Distinct().Count() > 1;
            bool groupPlaces = places.Count > 1;
            string? openSystem = null;
            bool systemOpen = true;

            foreach (var place in places)
            {
                if (!PlaceShows(place, filter))
                    continue;

                if (manySystems && place.SystemId != openSystem)
                {
                    if (openSystem != null && systemOpen)
                        ImGui.TreePop();
                    openSystem = place.SystemId;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                    systemOpen = ImGui.TreeNodeEx($"{place.SystemName}###prod-sys-{place.SystemId}", ImGuiTreeNodeFlags.SpanAllColumns);
                }
                if (!systemOpen)
                    continue;

                bool placeOpen = PlaceRow(place, groupPlaces, filter);
                if (!placeOpen)
                    continue;

                foreach (var line in place.Lines)
                {
                    if (LineShows(place, line, filter))
                        LineRows(place, line);
                }
                if (place.Construction is { } construction && InstallationsShow(place, construction, filter))
                    InstallationRows(place, construction);
                if (groupPlaces)
                    ImGui.TreePop();
            }
            if (manySystems && openSystem != null && systemOpen)
                ImGui.TreePop();

            ImGui.EndTable();
        }

        private bool PlaceShows(Place place, string filter)
        {
            if (Matches(place.Name, filter)) return !_waitingOnly || place.Lines.Any(l => l.Jobs.Any(Waiting));
            foreach (var line in place.Lines)
                if (LineShows(place, line, filter)) return true;
            return place.Construction is { } c && InstallationsShow(place, c, filter);
        }

        private bool LineShows(Place place, ProductionLineView line, string filter)
        {
            bool nameHit = filter.Length == 0 || Matches(place.Name, filter) || Matches(line.Name, filter);
            if (!_waitingOnly)
                return nameHit || line.Jobs.Any(j => Matches(JobName(j), filter));
            return line.Jobs.Any(j => Waiting(j) && (nameHit || Matches(JobName(j), filter)));
        }

        private bool InstallationsShow(Place place, ConstructionView construction, string filter)
        {
            if (_waitingOnly) return false;
            return filter.Length == 0 || Matches(place.Name, filter) || Matches("Installations", filter)
                || construction.BuildQueue.Any(j => Matches(j.Name, filter));
        }

        private static bool Matches(string text, string filter)
            => filter.Length == 0 || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        /// <summary>The place's own row: a tree node when there are several places, a plain row otherwise. Returns whether its lines show.</summary>
        private bool PlaceRow(Place place, bool grouped, string filter)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == place.Entity.Id && _pick == Pick.Place;
            bool open = true;
            if (grouped)
            {
                if (filter.Length > 0 || _waitingOnly)
                    ImGui.SetNextItemOpen(true);
                else
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                var nodeFlags = ImGuiTreeNodeFlags.SpanAllColumns | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick;
                if (selected)
                    nodeFlags |= ImGuiTreeNodeFlags.Selected;
                open = ImGui.TreeNodeEx($"{place.Name}###prod-loc-{place.Entity.Id}", nodeFlags);
                if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                    PickPlace(place);
            }
            else if (ImGui.Selectable($"{place.Name}###prod-loc-{place.Entity.Id}", selected, ImGuiSelectableFlags.SpanAllColumns))
            {
                PickPlace(place);
            }
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-location", place.Entity.Id);
            Hint(place.Entity.Kind == BodyKind.Colony
                ? $"{place.Name}: its industry head, shipyards, launch pads and recycling."
                : $"{place.Name}: what it can recycle and its shipyards.");

            // With one place the summary line above already counts its lines; the row then only says who runs it.
            ImGui.TableNextColumn();
            var lines = place.Lines;
            int working = lines.Count(l => l.Jobs.Any(Working));
            int waiting = lines.Sum(l => l.Jobs.Count(Waiting));
            if (grouped && lines.Count > 0)
            {
                DimText($"{working} of {lines.Count} lines working");
                if (waiting > 0)
                {
                    ImGui.SameLine();
                    Finances.ColouredText(Styles.BadColor, waiting == 1 ? "· 1 waits" : $"· {waiting} wait");
                }
                ImGui.SameLine();
            }
            if (place.Entity.Kind == BodyKind.Colony && place.Industry is { } industry)
            {
                if (industry.IndustryHeadName is { Length: > 0 } head)
                    DimText((grouped ? "· " : "") + "head: " + head);
                else
                    DimText((grouped ? "· " : "") + "no industry head");
                Hint(industry.IndustryHeadName is { Length: > 0 }
                    ? "The industry head queues missing inputs and works the Make stock targets. Click the place for more."
                    : "Nobody runs industry here, so missing inputs are not queued for you. Click the place to seat someone.");
            }
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            return open;
        }

        private void PickPlace(Place place)
        {
            _entityId = place.Entity.Id;
            _systemId = place.SystemId;
            _pick = Pick.Place;
        }

        private void PickLine(Place place, ProductionLineView line, LineTab? tab)
        {
            _entityId = place.Entity.Id;
            _systemId = place.SystemId;
            _pick = Pick.Line;
            if (_lineId != line.Id)
                _designId = null;
            _lineId = line.Id;
            if (tab != null)
                _selectTab = tab;
        }

        private void PickJob(Place place, ProductionLineView line, IndustryJobView job)
        {
            _entityId = place.Entity.Id;
            _systemId = place.SystemId;
            _pick = Pick.Job;
            _lineId = line.Id;
            _jobId = job.JobId;
        }

        private void LineRows(Place place, ProductionLineView line)
        {
            int entityId = place.Entity.Id;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == entityId && _pick == Pick.Line && _lineId == line.Id;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen;
            if (line.Jobs.Count == 0)
                flags |= ImGuiTreeNodeFlags.Leaf;
            if (selected)
                flags |= ImGuiTreeNodeFlags.Selected;
            bool open = ImGui.TreeNodeEx($"{line.Name}###prod-line-{entityId}-{line.Id}", flags);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                PickLine(place, line, null);
            Hint($"{line.Name}: its rate, and the form to add a job" + (line.IsShipyard ? ", refit a ship" : "") + " or upgrade it.");

            ImGui.TableNextColumn();
            var (state, colour) = LineState(line);
            Coloured(state, colour);
            double rate = LineRate(line);
            if (rate > 0)
            {
                ImGui.SameLine();
                DimText($"· {rate:N0} pts/day");
                Hint(PointsHelp);
            }

            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            bool add = ImGui.SmallButton($"Add job##{entityId}-{line.Id}");
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-new-job:" + line.Id);
            if (add)
                PickLine(place, line, LineTab.AddJob);
            Hint($"Choose something for {line.Name} to make.");

            if (!open)
                return;
            var finishes = Finishes(line);
            for (int i = 0; i < line.Jobs.Count; i++)
            {
                var job = line.Jobs[i];
                if (_waitingOnly && !Waiting(job))
                    continue;
                JobRow(place, line, i, finishes[i]);
                if (Waiting(job))
                    FixRows(place, line, job);
            }
            ImGui.TreePop();
        }

        private void JobRow(Place place, ProductionLineView line, int index, string finishes)
        {
            int entityId = place.Entity.Id;
            var job = line.Jobs[index];
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == entityId && _pick == Pick.Job && _jobId == job.JobId;
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (selected)
                flags |= ImGuiTreeNodeFlags.Selected;
            ImGui.TreeNodeEx($"{JobName(job)}###prod-job-{entityId}-{job.JobId}", flags);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-job:" + job.JobId);
            if (ImGui.IsItemClicked())
                PickJob(place, line, job);
            Hint("Click for everything about this job.");
            if (Count(job) is { Length: > 0 } count)
            {
                ImGui.SameLine();
                DimText(count);
            }

            ImGui.TableNextColumn();
            JobProgress(job);

            ImGui.TableNextColumn();
            if (finishes.Length > 0)
                Coloured(finishes, Waiting(job) || finishes.StartsWith("after", StringComparison.Ordinal) ? Dim : null);

            ImGui.TableNextColumn();
            JobButtons(entityId, line, job, index);
        }

        /// <summary>The job's progress bar, or what it waits for, or that it has not been reached.</summary>
        private static void JobProgress(IndustryJobView job)
        {
            if (job.FundsReason.Length > 0)
            {
                Finances.ColouredText(Styles.BadColor, "Paused: funds negative");
                Hint(job.FundsReason);
                return;
            }
            if (Waiting(job))
            {
                Finances.ColouredText(Styles.BadColor, WaitText(job));
                Hint(job.MissingInputs.Count > 0 ? "The rows under the job say how short, and how to get it." : WaitText(job));
                return;
            }
            if (job.Status == "Processing" || job.PercentComplete > 0)
            {
                float fraction = (float)Math.Clamp(job.PercentComplete / 100.0, 0, 1);
                ImGui.ProgressBar(fraction, new Vector2(-1, ImGui.GetTextLineHeight()), $"{job.PercentComplete:0}%");
                Hint(job.IsRefit ? RefitJobDisplay.Tooltip(job)
                    : job.IsRecycle ? RecycleUi.Tooltip(job)
                    : $"{job.PercentComplete:0.#}% of the current item. {job.ProductionPointsLeft:N0} industry points left on it.");
                if (job.CrewWarning.Length > 0)
                {
                    ImGui.SameLine();
                    CrewBars.Badge("crew", CrewBars.ShortColour, job.CrewWarning);
                }
                return;
            }
            DimText("In line");
            Hint("The line's points go to the jobs above first; this one starts when they leave some over.");
        }

        /// <summary>One row per short input under a waiting job: how short, and the one thing that fixes it here.</summary>
        private void FixRows(Place place, ProductionLineView line, IndustryJobView job)
        {
            foreach (var input in job.MissingInputs)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Indent();
                Finances.ColouredText(Styles.BadColor, $"{input.Name}: {input.Short:N0} short");
                Hint($"The current item needs {input.Required:N0}; {input.InStock:N0} are free here"
                    + (input.Stored > input.InStock ? $" ({input.Stored:N0} stored, the rest kept for jobs ahead of it)." : "."));
                ImGui.Unindent();
                ImGui.TableNextColumn();
                Fix(place, input, $"{job.JobId}-{input.ItemId}");
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
            }
            if (job.MissingInputs.Count == 0 && job.MissingResources && job.RemainingRequirements.Count > 0)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Indent();
                Finances.ColouredText(Styles.BadColor, "Still needs " + string.Join(", ", job.RemainingRequirements.Select(r => $"{r.Name} {r.Amount:N0}")));
                ImGui.Unindent();
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
            }
        }

        /// <summary>The fix for one short input: queue it here, say it is coming, or point at Stock and Market.</summary>
        private void Fix(Place place, MissingInputView input, string id)
        {
            int entityId = place.Entity.Id;
            if (input.CanBuild && input.QueueQuantity > 0)
            {
                var maker = place.Lines.FirstOrDefault(l => l.Id == input.LineId)?.Constructibles.FirstOrDefault(d => d.DesignId == input.DesignId);
                long units = input.QueueQuantity * (long)Math.Max(1, maker?.OutputAmount ?? 1);
                if (ImGui.SmallButton($"Make {units:N0} {input.Name}##fix-{id}"))
                    JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(entityId, input.LineId, input.DesignId, input.QueueQuantity, false, false), ref _fixRefusal);
                Hint($"Queue {input.Name} on {input.LineName} here, enough to cover the shortfall.");
            }
            else if (input.CanBuild)
            {
                DimText($"coming: {input.Queued:N0} queued here");
                Hint($"Jobs already queued here will make {input.Queued:N0} {input.Name}; this job takes it as it arrives.");
            }
            else
            {
                if (ImGui.SmallButton($"Bring in##fix-stock-{id}"))
                    StockPanel.GetInstance().Open(entityId);
                Hint($"No line here can make {input.Name}. Stock & Logistics moves goods between your colonies and ships.");
                ImGui.SameLine();
                if (ImGui.SmallButton($"Buy##fix-buy-{id}"))
                    MarketPanel.GetInstance().Open(entityId);
                Hint($"No line here can make {input.Name}. Market buys goods from offices you can trade with.");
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
                Hint("Move up: the line works on higher jobs first. Shift-click: to the top.");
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
                Hint("Move down. Shift-click: to the bottom.");
            }
            else
            {
                ImGui.InvisibleButton("##down", ImGui.CalcTextSize("v") + ImGui.GetStyle().FramePadding * 2);
            }
            ImGui.SameLine(0, 2);
            if (ImGui.SmallButton("x"))
                AskCancel(entityId, line, job);
            Hint("Cancel this job (asks first).");
            CancelPopup();
            ImGui.PopID();
        }

        private void AskCancel(int entityId, ProductionLineView line, IndustryJobView job)
        {
            _confirmCancel = (entityId, line.Id, job.JobId, JobName(job));
            ImGui.OpenPopup("##cancel-job");
        }

        private void CancelPopup()
        {
            if (!ImGui.BeginPopup("##cancel-job"))
                return;
            if (_confirmCancel is { } c)
            {
                ImGui.TextUnformatted($"Cancel {c.Name}? Work done on the current item is lost.");
                if (ImGui.Button("Cancel the job"))
                {
                    _uiState.GameClient?.SubmitCommandAsync(new CancelIndustryJobCommand(c.EntityId, c.LineId, c.JobId));
                    _confirmCancel = null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
            }
            if (ImGui.Button("Keep it"))
            {
                _confirmCancel = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        private void InstallationRows(Place place, ConstructionView construction)
        {
            int entityId = place.Entity.Id;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected = _entityId == entityId && _pick == Pick.Installations;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen;
            if (construction.BuildQueue.Count == 0)
                flags |= ImGuiTreeNodeFlags.Leaf;
            if (selected)
                flags |= ImGuiTreeNodeFlags.Selected;
            bool open = ImGui.TreeNodeEx($"Installations###prod-cons-{entityId}", flags);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                PickInstallations(place);
            Hint("Installations and parts being assembled or mounted here, in order. Click to add, reorder or remove.");

            ImGui.TableNextColumn();
            if (construction.BuildQueue.Count == 0)
                DimText("Idle: nothing queued");
            else
                ImGui.TextUnformatted("Working");
            if (construction.PointsPerDay > 0)
            {
                ImGui.SameLine();
                DimText($"· {construction.PointsPerDay:N0} pts/day");
                Hint("Construction points: the assembly work done here each day.");
            }
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"Add##cons-{entityId}"))
                PickInstallations(place);
            Hint("Mount or assemble an installation here.");

            if (!open)
                return;

            long before = 0;
            foreach (var job in construction.BuildQueue)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TreeNodeEx($"{job.Name}###prod-cjob-{entityId}-{before}-{job.DesignId}",
                    ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth);
                if (ImGui.IsItemClicked())
                    PickInstallations(place);
                ImGui.SameLine();
                DimText(job.TargetName.Length > 0 ? $"{job.Kind.ToLowerInvariant()} on {job.TargetName}" : job.Kind.ToLowerInvariant());
                ImGui.TableNextColumn();
                ImGui.ProgressBar((float)Math.Clamp(job.Progress, 0, 1), new Vector2(-1, ImGui.GetTextLineHeight()), $"{job.Progress * 100:0}%");
                long remaining = job.PointCost - job.PointsAccumulated;
                before += remaining;
                ImGui.TableNextColumn();
                if (construction.PointsPerDay > 0)
                    ImGui.TextUnformatted(Days((double)before / construction.PointsPerDay));
                ImGui.TableNextColumn();
            }
            ImGui.TreePop();
        }

        private void PickInstallations(Place place)
        {
            _entityId = place.Entity.Id;
            _systemId = place.SystemId;
            _pick = Pick.Installations;
        }

        // ---- Detail ------------------------------------------------------------------------------------

        static void Heading(string text)
        {
            ImGui.PushFont(Styles.MediumFont, 16f);
            ImGui.TextUnformatted(text);
            ImGui.PopFont();
        }

        private void Detail(Place place, IClientGalaxy galaxy)
        {
            int entityId = place.Entity.Id;
            switch (_pick)
            {
                case Pick.Place:
                    Heading(place.Name);
                    PlaceDetail(place, galaxy);
                    break;
                case Pick.Installations:
                    Heading("Installations at " + place.Name);
                    ImGui.TextWrapped("Finished installations, and parts brought here, are assembled or mounted in this order, "
                        + "using the place's construction points.");
                    ImGui.Spacing();
                    if (!_construction.TryGetValue(entityId, out var display))
                        _construction[entityId] = display = new ColonyConstructionDisplay();
                    display.Display(entityId, place.Construction, _uiState);
                    break;
                case Pick.Line:
                    if (place.Lines.FirstOrDefault(l => l.Id == _lineId) is { } line && place.Industry != null)
                        LineDetail(place, place.Industry, line);
                    break;
                case Pick.Job:
                    if (place.Lines.FirstOrDefault(l => l.Id == _lineId) is { } jobLine
                        && jobLine.Jobs.FirstOrDefault(j => j.JobId == _jobId) is { } job)
                        JobDetail(place, jobLine, job);
                    break;
            }
        }

        private void PlaceDetail(Place place, IClientGalaxy galaxy)
        {
            int entityId = place.Entity.Id;
            if (place.Industry is not { } industry)
            {
                ImGui.TextDisabled("No production lines here; its installation queue is in the list.");
                return;
            }

            if (place.Entity.Kind == BodyKind.Colony)
            {
                ImGui.SeparatorText("Industry head");
                IndustrySeatDisplay.DrawProduction(entityId, industry, galaxy, _uiState, ref _seatRefusal);
                if (industry.IndustryHeadName is { Length: > 0 } head)
                    ImGui.TextWrapped($"{head} queues the inputs a job is short of on the fastest line here, queues the parts waiting "
                        + "refits need, and works this colony's Make stock targets (Stock & Logistics).");
                else
                    ImGui.TextWrapped("Nobody runs industry here. Until someone is seated, a job short of an input just waits: queue "
                        + "the input yourself (the Make buttons under a waiting job), and Make stock targets do nothing.");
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

        private void LineDetail(Place place, IndustryView industry, ProductionLineView line)
        {
            int entityId = place.Entity.Id;
            Heading($"{line.Name} at {place.Name}");
            var facts = new List<string>();
            double rate = LineRate(line);
            if (rate > 0)
                facts.Add($"{rate:N0} industry points a day");
            if (line.FacilityDesignName.Length > 0)
                facts.Add("facility: " + line.FacilityDesignName);
            if (line.IsShipyard)
            {
                facts.Add($"slip {line.SlipSize:N0} t");
                if (line.RefitPointsPerDay > 0)
                    facts.Add($"refits {line.RefitPointsPerDay:N0} pts/day");
            }
            DimText(string.Join(" · ", facts));
            Hint(PointsHelp + (line.IsShipyard ? " The slip is the heaviest hull this yard can build." : ""));
            ImGui.Spacing();

            if (!_forms.TryGetValue(entityId, out var form))
                _forms[entityId] = form = new ColonyProductionDisplay();

            if (!ImGui.BeginTabBar("##line-tabs"))
                return;
            if (Tab("Add a job", LineTab.AddJob, null))
            {
                AddJob(place, line);
                ImGui.EndTabItem();
            }
            if (line.IsShipyard && Tab("Refit a ship", LineTab.Refit, null))
            {
                ImGui.TextWrapped("Change a ship in range to another design: its parts are removed or mounted here, using the yard's refit points.");
                ImGui.Spacing();
                form.RefitSection(entityId, industry, line, _uiState);
                ImGui.EndTabItem();
            }
            if (Tab("Upgrade facility", LineTab.Upgrade, line.UpgradeReason.Length > 0 ? line.UpgradeReason : null))
            {
                ImGui.TextWrapped("Replace this line's facility with a newer design of the same kind. The line keeps working meanwhile.");
                ImGui.Spacing();
                form.UpgradeSection(entityId, line, _uiState);
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
            _selectTab = null;
        }

        private bool Tab(string label, LineTab tab, string? disabledReason)
        {
            var flags = _selectTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (disabledReason != null)
                ImGui.BeginDisabled();
            bool open = TabItem.Begin(label + "##" + tab, flags);
            if (disabledReason != null)
            {
                ImGui.EndDisabled();
                Hint(disabledReason);
            }
            return open;
        }

        // ---- Add a job ---------------------------------------------------------------------------------

        private void AddJob(Place place, ProductionLineView line)
        {
            int entityId = place.Entity.Id;
            if (line.Constructibles.Count == 0)
            {
                ImGui.TextWrapped("This line can't make anything the faction knows how to build yet.");
                return;
            }

            ImGui.SeparatorText("1. What to make");
            ImGui.SetNextItemWidth(Math.Min(240f, ImGui.GetContentRegionAvail().X * 0.6f));
            ImGui.InputTextWithHint("##prod-design-search", "Search designs", ref _designSearch, 64);
            if (ObsoleteDesignUi.AnyObsolete(line.Constructibles, d => d.IsObsolete))
            {
                ImGui.SameLine();
                ImGui.Checkbox("Hide obsolete", ref _hideObsolete);
            }

            string search = _designSearch.Trim();
            var designs = ObsoleteDesignUi.Visible(line.Constructibles, d => d.IsObsolete, _hideObsolete)
                .Where(d => Matches(d.Name, search) || Matches(d.TemplateName, search) || Matches(d.ComponentType, search))
                .ToList();
            var chosen = line.Constructibles.FirstOrDefault(d => d.DesignId == _designId);
            float rowHeight = ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().CellPadding.Y * 2;
            float listHeight = Math.Min((designs.Count + 1.5f) * rowHeight, ImGui.GetContentRegionAvail().Y * (chosen != null ? 0.35f : 0.9f));

            if (ImGui.BeginTable("##prod-designs", 3,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                    new Vector2(0, Math.Max(listHeight, rowHeight * 3))))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Design", ImGuiTableColumnFlags.None, 0.5f);
                ImGui.TableSetupColumn("One takes", ImGuiTableColumnFlags.None, 0.2f);
                ImGui.TableSetupColumn("Inputs here", ImGuiTableColumnFlags.None, 0.3f);
                ImGui.TableHeadersRow();
                foreach (var design in designs)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable(ObsoleteDesignUi.Label(design.Name, design.IsObsolete) + "##d" + design.DesignId,
                            design.DesignId == _designId, ImGuiSelectableFlags.SpanAllColumns))
                        _designId = design.DesignId;
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("production-design:" + design.DesignId);
                    Hint(design.Description.Length > 0 ? design.Description : design.Name);

                    ImGui.TableNextColumn();
                    if (design.LinePointsPerDay > 0)
                        ImGui.TextUnformatted(Days(design.IndustryPointsPerUnit / design.LinePointsPerDay).Replace("about ", ""));
                    else
                        DimText("-");
                    Hint($"{design.IndustryPointsPerUnit:N0} industry points for one, at {design.LinePointsPerDay:N0} a day. " + PointsHelp);

                    ImGui.TableNextColumn();
                    if (design.IsObsolete)
                        DimText("obsolete");
                    else if (design.OverSlip)
                    {
                        DimText("too big for the slip");
                        Hint(design.SlipReason);
                    }
                    else
                    {
                        var shortOf = design.Costs.Where(c => c.Available < c.PerUnit).Select(c => c.Name).ToList();
                        // Not an alarm until it is queued: plain text, so it stands out from "on hand" without red.
                        if (shortOf.Count == 0)
                            DimText("on hand for one");
                        else
                            ImGui.TextUnformatted("short of " + string.Join(", ", shortOf));
                        Hint(shortOf.Count == 0 ? "Every input for one is here now." : "A job waits for these, taking them as they arrive.");
                    }
                }
                ImGui.EndTable();
            }

            if (chosen == null)
            {
                ImGui.Spacing();
                ImGui.TextDisabled("Pick a design to see what it needs and queue it.");
                return;
            }
            Composer(place, line, chosen);
        }

        private void Composer(Place place, ProductionLineView line, ConstructibleItemView design)
        {
            int entityId = place.Entity.Id;

            ImGui.SeparatorText("2. How many");
            ImGui.SetNextItemWidth(110f);
            if (ImGui.InputInt("##prod-qty", ref _quantity) && _quantity < 1)
                _quantity = 1;
            ImGui.SameLine();
            ImGui.TextUnformatted(design.OutputAmount > 1 ? $"jobs (each makes {design.OutputAmount})" : "");
            ImGui.Checkbox("Keep making (repeat)", ref _repeat);
            Hint("A repeating job starts again each time it finishes, until you cancel it. The jobs below it on the line wait.");
            bool forced = QueueConstructionOnCompletion.IsForced(design);
            bool installDisabled = QueueConstructionOnCompletion.IsDisabled(design);
            bool install = QueueConstructionOnCompletion.DisplayedValue(_autoInstall, design);
            if (installDisabled)
                ImGui.BeginDisabled();
            if (ImGui.Checkbox("Install when done", ref install) && !installDisabled)
                _autoInstall = install;
            if (installDisabled)
                ImGui.EndDisabled();
            Hint(forced ? QueueConstructionOnCompletion.SiteOnlyTooltip
                : installDisabled ? QueueConstructionOnCompletion.Tooltip(design)
                : "When each one is made, put it on this place's installation queue to be mounted.");

            ImGui.SeparatorText("3. What it needs");
            long items = (long)_quantity * Math.Max(1, design.OutputAmount);
            bool anyShort = false;
            if (ImGui.BeginTable("##prod-costs", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Input", ImGuiTableColumnFlags.None, 0.5f);
                ImGui.TableSetupColumn($"For {_quantity:N0}", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableSetupColumn("Here now", ImGuiTableColumnFlags.None, 0.25f);
                ImGui.TableHeadersRow();

                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Work");
                Hint(PointsHelp);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{design.IndustryPointsPerUnit * _quantity:N0} pts");
                ImGui.TableNextColumn();
                DimText(design.LinePointsPerDay > 0 ? $"{design.LinePointsPerDay:N0} a day" : "-");

                foreach (var cost in design.Costs)
                {
                    long total = cost.PerUnit * _quantity;
                    bool isShort = cost.Available < total;
                    anyShort |= isShort;
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cost.Name);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(total.ToString("N0"));
                    ImGui.TableNextColumn();
                    if (isShort)
                    {
                        Finances.ColouredText(Styles.BadColor, $"{Stringify.Quantity(cost.Available)}, {total - cost.Available:N0} short");
                        Hint(cost.CanProduce ? "Make it here, bring it in, or buy it. The job waits for it, taking it as it arrives."
                            : "Nothing here can make it: bring it in or buy it. The job waits for it.");
                    }
                    else
                    {
                        ImGui.TextUnformatted(Stringify.Quantity(cost.Available));
                    }
                }
                ImGui.EndTable();
            }
            DimText($"Makes {items:N0} {design.Name}.");
            if (design.Automated)
                DimText(CrewRules.AutomatedState);
            else if (design.CrewRequired > 0 || design.CrewBerths > 0 || design.OfficerSlots > 0)
            {
                bool ship = design.CrewBerths > 0 || design.OfficerSlots > 0 || design.CrewWarning.Length > 0;
                string crew = ship ? CrewBars.RequiredVsBerths(design.CrewRequired, design.CrewBerths) : design.CrewRequired.ToString("N0") + " crew";
                if (design.OfficerSlots > 0)
                    crew += ", " + design.OfficerSlots.ToString("N0") + " officer slots";
                DimText(crew);
                CrewBars.Warning(design.CrewWarning);
            }

            ImGui.Spacing();
            bool blocked = design.OverSlip || design.IsObsolete;
            string time = design.LinePointsPerDay > 0 && !_repeat ? $" ({Days(design.IndustryPointsPerUnit * (double)_quantity / design.LinePointsPerDay)})" : "";
            if (blocked)
                ImGui.BeginDisabled();
            bool queue = ImGui.Button($"Queue {_quantity:N0} x {design.Name}{(_repeat ? ", repeating" : "")}{time}##prod-queue");
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-queue:" + design.DesignId);
            if (blocked)
                ImGui.EndDisabled();
            Hint(blocked ? design.IsObsolete ? ObsoleteDesignUi.QueueRefusal : design.SlipReason
                : $"Adds the job to the bottom of {line.Name}'s queue. The time assumes nothing above it and every input on hand.");
            if (queue && !blocked)
                JobQueueRefusal.Submit(_uiState, new QueueIndustryJobCommand(
                    entityId, line.Id, design.DesignId, _quantity, _repeat,
                    QueueConstructionOnCompletion.CommandAutoInstall(_autoInstall, design)), ref _queueRefusal);
            if (!design.IsShipDesign)
            {
                ImGui.SameLine();
                if (ImGui.Button("Appraise##prod-appraise"))
                    MarketAppraisalDisplay.Open(entityId, design.DesignId, design.Name, _uiState.GameClient);
                Hint("What it would sell for here, per 1, 100 and 1,000.");
            }
            JobQueueRefusal.DrawRefusal(ref _queueRefusal);

            if (anyShort && place.Entity.Kind == BodyKind.Colony)
            {
                bool head = place.Industry?.IndustryHeadName is { Length: > 0 };
                ImGui.TextWrapped(head
                    ? "Some inputs are short: the industry head will queue them on the fastest line here when you queue this."
                    : "Some inputs are short, and nobody runs industry here, so they will not be queued for you. "
                      + "Queue them yourself, or seat an industry head (click the place in the list).");
            }
        }

        // ---- Job ---------------------------------------------------------------------------------------

        private void JobDetail(Place place, ProductionLineView line, IndustryJobView job)
        {
            int entityId = place.Entity.Id;
            int index = line.Jobs.ToList().FindIndex(j => j.JobId == job.JobId);
            Heading($"{JobName(job)} on {line.Name}");
            DimText(place.Name + (Count(job) is { Length: > 0 } count ? " · " + count : ""));
            ImGui.Spacing();

            string finishes = index >= 0 ? Finishes(line)[index] : "";
            if (job.FundsReason.Length > 0)
                Finances.ColouredText(Styles.BadColor, "Paused: " + job.FundsReason);
            else if (Waiting(job))
                Finances.ColouredText(Styles.BadColor, "Waiting. " + WaitText(job) + ".");
            else if (job.Status == "Processing" || job.PercentComplete > 0)
            {
                ImGui.TextUnformatted("Working" + (finishes.Length > 0 ? $": done {finishes}." : "."));
                ImGui.ProgressBar((float)Math.Clamp(job.PercentComplete / 100.0, 0, 1), new Vector2(-1, 0),
                    $"current item {job.PercentComplete:0}%, {job.ProductionPointsLeft:N0} pts left");
            }
            else
            {
                ImGui.TextWrapped("In line: the jobs above take the line's points first." + (finishes.Length > 0 ? $" Done {finishes}." : ""));
            }
            if (job.CrewWarning.Length > 0)
                CrewBars.Warning(job.CrewWarning);

            if (job.IsRefit)
            {
                ImGui.SeparatorText("Refit");
                ImGui.TextWrapped(RefitJobDisplay.Tooltip(job));
            }
            else if (job.IsRecycle)
            {
                ImGui.SeparatorText("Recycling");
                ImGui.TextWrapped(RecycleUi.Tooltip(job));
            }
            else if (job.RemainingRequirements.Count > 0)
            {
                ImGui.SeparatorText("Still needed for the current item");
                if (ImGui.BeginTable("##job-needs", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Input", ImGuiTableColumnFlags.None, 0.5f);
                    ImGui.TableSetupColumn("Needed", ImGuiTableColumnFlags.None, 0.25f);
                    ImGui.TableSetupColumn("Free here", ImGuiTableColumnFlags.None, 0.25f);
                    ImGui.TableHeadersRow();
                    foreach (var r in job.RemainingRequirements)
                    {
                        var missing = job.MissingInputs.FirstOrDefault(m => m.Name == r.Name);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(r.Name);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(r.Amount.ToString("N0"));
                        ImGui.TableNextColumn();
                        if (missing != null)
                            Finances.ColouredText(Styles.BadColor, $"{missing.InStock:N0}, {missing.Short:N0} short");
                        else
                            DimText("enough");
                    }
                    ImGui.EndTable();
                }
                foreach (var input in job.MissingInputs)
                {
                    ImGui.TextUnformatted(input.Name + ":");
                    ImGui.SameLine();
                    Fix(place, input, "detail-" + input.ItemId);
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            if (index > 0)
            {
                if (ImGui.Button("Move up"))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, job.JobId, -1));
                ImGui.SameLine();
                if (ImGui.Button("To the top"))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, job.JobId, -index));
                ImGui.SameLine();
            }
            if (index >= 0 && index < line.Jobs.Count - 1)
            {
                if (ImGui.Button("Move down"))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, job.JobId, 1));
                ImGui.SameLine();
            }
            ImGui.PushID("job-detail");
            if (ImGui.Button("Cancel job"))
                AskCancel(entityId, line, job);
            CancelPopup();
            ImGui.PopID();
            DimText("The line works on the top job first; points it can't use pass down the queue.");
        }
    }
}

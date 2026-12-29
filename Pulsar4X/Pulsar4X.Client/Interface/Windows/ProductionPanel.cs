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
    /// The Production function (docs/design/ui-production-window.md): one place at a time, its lines as lanes of job cards
    /// (or as a schedule), headline tiles over them, and full pages for adding a job, a job, the place's facilities, its
    /// installation queue, and a yard's refits and upgrades. Drawn with <see cref="Kit"/>.
    /// </summary>
    public partial class ProductionPanel : UniquePulsarGuiWindow<ProductionPanel>
    {
        internal const string Title = "Production";

        enum Page { Board, Schedule, Catalog, Job, Facilities, Installations, Refit, Upgrade }

        /// <summary>One colony or ship with production lines or an installation queue.</summary>
        sealed record Place(string SystemId, string SystemName, EntitySnapshot Entity, IndustryView? Industry, ConstructionView? Construction)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public IReadOnlyList<ProductionLineView> Lines => Industry?.ProductionLines ?? Array.Empty<ProductionLineView>();
            public bool IsColony => Entity.Kind == BodyKind.Colony;
        }

        /// <summary>
        /// When a job runs on its line, in days from now. The line's points go to the first job that can use them: a
        /// waiting job takes none (it starts when its inputs come), and a repeating job takes them all (the jobs under it
        /// never start). Start is infinite for a job that will not start; End for one with no end in sight.
        /// </summary>
        sealed record Slot(IndustryJobView Job, double Start, double End, bool Waits, bool Repeats);

        const string PointsHelp = "Industry points are a line's work per day. Each item needs a set number of them, and its inputs. "
            + "Practice, power, workers and infrastructure change how fast it goes: each item in Add a job shows its efficiency.";

        // Selection and form state; the data is read again every frame.
        int? _entityId;
        string? _systemId;
        Page _page = Page.Board;
        string? _lineId;
        string? _jobId;
        bool _waitingOnly;
        string? _seatRefusal;
        string? _fixRefusal;
        (int EntityId, string LineId, string JobId, string Name)? _confirmCancel;

        private ProductionPanel() { }

        internal static ProductionPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<ProductionPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new ProductionPanel());
        }

        /// <summary>Open the panel showing only jobs waiting for an input.</summary>
        internal void OpenShort()
        {
            _waitingOnly = true;
            _page = Page.Board;
            SetActive(true);
        }

        /// <summary>Open the panel on a place's lines, or keep the last view when none is given.</summary>
        internal void Open(int? entityId, string? systemId)
        {
            if (entityId is { } id && systemId != null && id != _entityId)
            {
                _entityId = id;
                _systemId = systemId;
                _page = Page.Board;
            }
            SetActive(true);
        }

        /// <summary>
        /// Open Add a job on the first line at a place that makes <paramref name="designId"/>, with that design picked.
        /// False (and the panel left as it was) when no line there makes it.
        /// </summary>
        internal bool OpenAddJob(int entityId, string systemId, string designId)
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            var line = galaxy?.GetSystem(systemId)?.GetEntity(entityId)?.GetView<IndustryView>()?.ProductionLines
                .FirstOrDefault(l => l.Constructibles.Any(d => d.DesignId == designId));
            if (line == null)
                return false;
            _entityId = entityId;
            _systemId = systemId;
            ResetForms();
            _lineId = line.Id;
            _designId = designId;
            _scrollToDesign = true;
            _page = Page.Catalog;
            SetActive(true);
            return true;
        }

        /// <summary>The name of the first line at a place that makes <paramref name="designId"/>, or null.</summary>
        internal static string? LineThatMakes(EntitySnapshot? place, string designId)
            => place?.GetView<IndustryView>()?.ProductionLines.FirstOrDefault(l => l.Constructibles.Any(d => d.DesignId == designId))?.Name;

        /// <summary>Open the panel on a place's installation queue.</summary>
        internal void OpenInstallations(int entityId, string systemId)
        {
            _entityId = entityId;
            _systemId = systemId;
            _page = Page.Installations;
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

                // The seat chooser and the appraisal are top-level windows drawn from inside this one.
                IndustrySeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
                MarketAppraisalDisplay.DrawWindow();
            }
        }

        private void Content(IClientGalaxy galaxy)
        {
            var places = Places(galaxy);
            if (places.Count == 0)
            {
                Kit.Title("Production", Kit.HeroPx);
                Kit.Empty("prod-none", Kit.Glyph.Gear, "Nothing of yours can make anything yet",
                    "A colony needs a factory, refinery or shipyard for production lines, or a construction office for installations.", height: 140);
                return;
            }
            var place = Resolve(places);

            Header(places, place, galaxy);
            if (_page is Page.Board or Page.Schedule)
                Headlines(place);
            else
                Crumbs(place);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##prod-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                switch (_page)
                {
                    case Page.Board: Board(place, galaxy); break;
                    case Page.Schedule: ScheduleView(place); break;
                    case Page.Catalog: Catalog(place); break;
                    case Page.Job: JobPage(place); break;
                    case Page.Facilities: Facilities(place, galaxy); break;
                    case Page.Installations: Installations(place); break;
                    case Page.Refit: RefitPage(place); break;
                    case Page.Upgrade: UpgradePage(place); break;
                }
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
            CancelPopup();
        }

        // ---- Header ------------------------------------------------------------------------------------------------

        private void Header(List<Place> places, Place place, IClientGalaxy galaxy)
        {
            var labels = new[] { "Lines", "Schedule" };
            var glyphs = new[] { Kit.Glyph.Layers, Kit.Glyph.Timeline };
            Kit.Title("Production", Kit.HeroPx);
            if (_page is Page.Board or Page.Schedule)
            {
                float width = 6 + labels.Sum(l => Kit.Measure(l, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
                Kit.RightAlign(width);
                int view = _page == Page.Schedule ? 1 : 0;
                if (Kit.Segmented("prod-view", ref view, labels, glyphs))
                    _page = view == 1 ? Page.Schedule : Page.Board;
            }

            // The place switcher: every place that makes anything; a place with jobs waiting, or no industry head, needs you.
            bool manySystems = places.Select(o => o.SystemId).Distinct().Count() > 1;
            var options = places.Select(p => Option(p, galaxy, manySystems)).ToList();
            if (PlaceSwitcher.Draw("prod-place", options, place.Entity.Id, out int chosen, "place", "places", "production-location"))
            {
                if (places.FirstOrDefault(p => p.Entity.Id == chosen) is { } next)
                    Select(next);
                _page = Page.Board;
            }
            ImGui.Dummy(new Vector2(0, 2));
        }

        private static PlaceOption Option(Place p, IClientGalaxy galaxy, bool manySystems)
        {
            int waiting = p.Lines.Sum(l => l.Jobs.Count(Waiting));
            bool headless = p.IsColony && p.Industry != null && !IndustrySeatUi.IsSeated(p.Industry.IndustryHeadId);
            string where = PlaceSwitcher.Where(galaxy, p.SystemId, p.Entity, p.SystemName, manySystems) ?? "";
            if (waiting > 0)
                return new PlaceOption(p.Entity.Id, p.Name, p.IsColony ? "Colonies" : "Ships", where, waiting, Kit.Danger,
                    $"{waiting} job{(waiting == 1 ? "" : "s")} waiting for inputs", p.IsColony ? Kit.Glyph.Globe : Kit.Glyph.Rocket);
            return new PlaceOption(p.Entity.Id, p.Name, p.IsColony ? "Colonies" : "Ships", where, 0, headless ? Kit.Warning : null,
                headless ? "No industry head" : null, p.IsColony ? Kit.Glyph.Globe : Kit.Glyph.Rocket);
        }

        private void Crumbs(Place place)
        {
            if (Kit.Button("Lines##crumb-back", Kit.Tone.Ghost, Kit.Glyph.ChevronLeft))
                _page = Page.Board;
            if (TutorialHighlight.On)
                TutorialHighlight.Item("prod-view:Lines");
            Kit.Tip("Back to the lines at " + place.Name + ".");
            var line = place.Lines.FirstOrDefault(l => l.Id == _lineId);
            string here = _page switch
            {
                Page.Catalog => $"{line?.Name} / Add a job",
                Page.Job => $"{line?.Name} / Job",
                Page.Facilities => "Facilities",
                Page.Installations => "Installation queue",
                Page.Refit => $"{line?.Name} / Refit a ship",
                Page.Upgrade => $"{line?.Name} / Upgrade facility",
                _ => "",
            };
            ImGui.SameLine(0, 4);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7);
            Kit.Small($"/  {place.Name}  /  {here}", Kit.Faint);
            Kit.Rule(4);
        }

        private void Headlines(Place place)
        {
            var lines = place.Lines;
            // Farms take no jobs: they are neither working one nor idle.
            var jobLines = lines.Where(l => l.Farm == null).ToList();
            int working = jobLines.Count(l => l.Jobs.Any(Working));
            int idle = jobLines.Count(l => l.Jobs.Count == 0);
            var waitingJobs = lines.SelectMany(l => l.Jobs.Where(Waiting)).ToList();
            var next = lines.SelectMany(l => Schedule(l).Select(s => (Line: l, Slot: s)))
                .Where(x => !x.Slot.Waits && double.IsFinite(x.Slot.End) && x.Slot.Start <= 0.0001)
                .OrderBy(x => x.Slot.End)
                .FirstOrDefault();

            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            Kit.StatTile("kpi-lines", "Lines", jobLines.Count == 0 ? "none" : $"{working} of {jobLines.Count} working",
                idle > 0 ? $"{idle} idle" : jobLines.Count > 0 ? "all busy" : lines.Count > 0 ? "only farms here" : "no production lines", working > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Bolt, width);
            Kit.Tip(PointsHelp);
            ImGui.SameLine(0, 10);

            if (Kit.StatTile("kpi-waiting", "Waiting", waitingJobs.Count == 0 ? "nothing" : waitingJobs.Count == 1 ? "1 job" : $"{waitingJobs.Count} jobs",
                    waitingJobs.Count == 0 ? "every job has its inputs" : _waitingOnly ? "showing only these - click for all" : WaitText(waitingJobs[0]),
                    waitingJobs.Count == 0 ? Kit.Success : Kit.Danger, Kit.Glyph.Warning, width, clickable: waitingJobs.Count > 0 || _waitingOnly))
                _waitingOnly = !_waitingOnly;
            Kit.Tip(waitingJobs.Count > 0 ? "Click to show only the waiting jobs, or all again." : "");
            if (columns == 4) ImGui.SameLine(0, 10);

            Kit.StatTile("kpi-next", "Next done", next.Slot != null ? JobName(next.Slot.Job) : "nothing soon",
                next.Slot != null ? $"{Days(next.Slot.End)} on {next.Line.Name}" : "no job is running", next.Slot != null ? Kit.Success : Kit.Faint,
                Kit.Glyph.Clock, width);
            ImGui.SameLine(0, 10);

            bool colony = place.IsColony && place.Industry != null;
            string? head = place.Industry?.IndustryHeadName is { Length: > 0 } h ? h : null;
            if (Kit.StatTile("kpi-head", colony ? "Industry head" : "Facilities", colony ? head ?? "Nobody" : place.Name,
                    colony ? head != null ? "queues short inputs for you" : "short inputs wait for you" : "yards, recycling",
                    colony && head == null ? Kit.Warning : Kit.Violet, Kit.Glyph.Person, width, clickable: place.Industry != null))
                _page = Page.Facilities;
            if (TutorialHighlight.On)
                TutorialHighlight.Item("production-facilities", place.Entity.Id);
            Kit.Tip("The industry head, shipyards and recycling here.");
        }

        // ---- What a job and a line are doing --------------------------------------------------------------------------

        static bool Waiting(IndustryJobView job)
            => job.MissingResources || job.MissingInputs.Count > 0 || job.WaitReason.Length > 0
               || job.Refit is { WaitReason.Length: > 0 } || job.Recycle is { WaitReason.Length: > 0 };

        static bool Working(IndustryJobView job) => job.Status == "Processing" && !Waiting(job);

        static string JobName(IndustryJobView job) => job.IsRefit ? RefitJobDisplay.Name(job) : RecycleUi.Name(job);

        /// <summary>"1 of 2 made", or for a repeat job "repeating · 1 of 2". Refits and recycling are one item.</summary>
        static string Count(IndustryJobView job)
        {
            if (job.IsRefit || job.IsRecycle) return "";
            if (job.Repeat)
                return job.NumberOrdered == 1 ? "repeating" : $"repeating · {job.NumberCompleted} of {job.NumberOrdered}";
            return $"{job.NumberCompleted} of {job.NumberOrdered} made";
        }

        /// <summary>What a waiting job is waiting for, in a few words.</summary>
        static string WaitText(IndustryJobView job)
        {
            if (job.FundsReason.Length > 0)
                return "Paused: funds negative";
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

        /// <summary>A job's state in a word and its colour.</summary>
        static (string Word, Vector4 Colour) JobState(IndustryJobView job)
        {
            if (job.FundsReason.Length > 0) return ("Paused", Kit.Danger);
            if (Waiting(job)) return ("Waiting", Kit.Danger);
            if (job.Status == "Processing" || job.PercentComplete > 0) return ("Working", Kit.Success);
            return ("In line", Kit.Muted);
        }

        /// <summary>The line's state in a word and its colour.</summary>
        static (string Word, Vector4 Colour) LineState(ProductionLineView line)
        {
            if (line.Jobs.Count == 0) return ("Idle", Kit.Faint);
            if (line.Jobs.Any(j => j.FundsReason.Length > 0)) return ("Paused: funds negative", Kit.Danger);
            if (line.Jobs.Any(Working)) return line.Jobs.Any(Waiting) ? ("Working · a job waits", Kit.Warning) : ("Working", Kit.Success);
            if (line.Jobs.All(Waiting)) return ("Stuck: waiting for inputs", Kit.Danger);
            return ("Starting", Kit.Accent);
        }

        /// <summary>The line's rate: what it is spending now, else its best rate for anything it makes.</summary>
        static double LineRate(ProductionLineView line)
            => line.CurrentRatePerDay > 0 ? line.CurrentRatePerDay
                : line.Constructibles.Count > 0 ? line.Constructibles.Max(d => d.LinePointsPerDay) : 0;

        /// <summary>Job points a day the line does for the design at today's efficiency. 0 when it has no rate for it, or is at a standstill.</summary>
        static double DesignRate(ConstructibleItemView design) => design.LinePointsPerDay * design.Efficiency;

        /// <summary>The line's colour and glyph: shipyards violet with a rocket, refineries teal with layers, factories blue.</summary>
        static (Vector4 Colour, Kit.Glyph Glyph) LineLook(ProductionLineView line)
        {
            if (line.IsShipyard) return (Kit.Violet, Kit.Glyph.Rocket);
            if (line.Constructibles.Count > 0 && line.Constructibles.All(d => d.IsMaterial)) return (Kit.Teal, Kit.Glyph.Layers);
            return (Kit.Accent, Kit.Glyph.Gear);
        }

        static List<Slot> Schedule(ProductionLineView line)
        {
            var slots = new List<Slot>(line.Jobs.Count);
            double days = 0;
            bool behindRepeat = false;
            foreach (var job in line.Jobs)
            {
                bool waits = Waiting(job);
                if (job.Refit is { } refit)
                {
                    // Refits share the yard's own refit points, so they run beside the line's other jobs.
                    double end = refit.PointsPerDay > 0 && !waits ? job.ProductionPointsLeft / (double)refit.PointsPerDay : double.PositiveInfinity;
                    slots.Add(new Slot(job, 0, end, waits, false));
                    continue;
                }
                var design = line.Constructibles.FirstOrDefault(d => d.DesignId == job.DesignId);
                double rate = design is { LinePointsPerDay: > 0 } ? DesignRate(design) : line.CurrentRatePerDay;
                if (behindRepeat)
                    slots.Add(new Slot(job, double.PositiveInfinity, double.PositiveInfinity, waits, job.Repeat));
                else if (waits || rate <= 0)
                    slots.Add(new Slot(job, rate > 0 ? days : 0, double.PositiveInfinity, waits, job.Repeat));
                else
                {
                    double start = days;
                    long perItem = design?.IndustryPointsPerUnit ?? 0;
                    int itemsLeft = Math.Max(1, job.NumberOrdered - job.NumberCompleted);
                    days += (job.ProductionPointsLeft + (itemsLeft - 1) * perItem) / rate;
                    slots.Add(new Slot(job, start, days, false, job.Repeat));
                }
                if (job.Repeat && !waits)
                    behindRepeat = true;
            }
            return slots;
        }

        /// <summary>When the job is done, in a few words.</summary>
        static string Eta(Slot slot)
        {
            if (slot.Job.FundsReason.Length > 0) return "paused";
            if (slot.Waits) return "when inputs come";
            if (double.IsPositiveInfinity(slot.Start)) return "after the repeat";
            if (double.IsPositiveInfinity(slot.End)) return "no rate";
            return (slot.Repeats ? "batch " : "") + Days(slot.End);
        }

        static string Days(double days)
        {
            if (days < 1)
                return "under a day";
            if (days < 365)
                return Math.Round(days, 1) == 1 ? "about 1 day" : $"about {days:0.#} days";
            return Math.Round(days / 365.0, 1) == 1 ? "about 1 year" : $"about {days / 365.0:0.#} years";
        }

        /// <summary>A duration in the fewest characters, for a card: "18h", "3.2d", "1.4y".</summary>
        static string Short(double days)
        {
            if (!double.IsFinite(days)) return "-";
            if (days < 1) return $"{Math.Max(1, days * 24):0}h";
            if (days < 365) return $"{days:0.#}d";
            return $"{days / 365:0.#}y";
        }

        static string Mass(double kg) => Stringify.Mass(kg, "0.#");

        // ---- Places ------------------------------------------------------------------------------------------------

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

        /// <summary>The selected place, falling back to the first; a page whose line or job is gone falls back to the lines.</summary>
        private Place Resolve(List<Place> places)
        {
            var place = places.FirstOrDefault(l => l.Entity.Id == _entityId);
            if (place == null)
            {
                place = places[0];
                Select(place);
                _page = Page.Board;
            }
            var line = place.Lines.FirstOrDefault(l => l.Id == _lineId);
            if (_page is Page.Catalog or Page.Refit or Page.Upgrade && line == null)
                _page = Page.Board;
            if (_page == Page.Job && line?.Jobs.Any(j => j.JobId == _jobId) != true)
                _page = Page.Board;
            if (_page == Page.Installations && place.Construction == null)
                _page = Page.Board;
            if (_page == Page.Facilities && place.Industry == null)
                _page = Page.Board;
            return place;
        }

        private void Select(Place place)
        {
            _entityId = place.Entity.Id;
            _systemId = place.SystemId;
        }

        private void Go(Page page, ProductionLineView? line = null, IndustryJobView? job = null)
        {
            if (line != null && line.Id != _lineId)
                ResetForms();
            if (line != null)
                _lineId = line.Id;
            if (job != null)
                _jobId = job.JobId;
            _page = page;
        }

        // ---- Cancelling a job ---------------------------------------------------------------------------------------

        private void AskCancel(int entityId, ProductionLineView line, IndustryJobView job)
            => _confirmCancel = (entityId, line.Id, job.JobId, JobName(job));

        private void CancelPopup()
        {
            if (_confirmCancel != null && !ImGui.IsPopupOpen("##cancel-job"))
                ImGui.OpenPopup("##cancel-job");
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(18, 16));
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 12f);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            if (ImGui.BeginPopup("##cancel-job"))
            {
                if (_confirmCancel is { } c)
                {
                    Kit.Title($"Cancel {c.Name}?");
                    Kit.Small("Work done on the current item is lost.");
                    ImGui.Dummy(new Vector2(0, 4));
                    if (Kit.Button("Cancel the job", Kit.Tone.Danger, Kit.Glyph.Cross))
                    {
                        _uiState.GameClient?.SubmitCommandAsync(new CancelIndustryJobCommand(c.EntityId, c.LineId, c.JobId));
                        _confirmCancel = null;
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.SameLine();
                }
                if (Kit.Button("Keep it", Kit.Tone.Secondary))
                {
                    _confirmCancel = null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            else
                _confirmCancel = null;
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }
    }
}

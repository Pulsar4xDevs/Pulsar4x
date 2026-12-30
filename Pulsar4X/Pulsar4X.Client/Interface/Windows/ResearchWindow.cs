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
    /// Research, drawn with <see cref="Kit"/>. The headlines say what every lab together is doing; the lab switcher (with
    /// the labs that need you first) picks one lab; its card holds the scientist, funding and what the lab costs; then what it
    /// researches now and when it finishes, and its queue beside the techs it can take on, each with how long it would take here.
    /// </summary>
    public partial class ResearchWindow : UniquePulsarGuiWindow<ResearchWindow>
    {
        internal const string Title = "Research";

        // The lab is selected by entity id and re-resolved each frame: labs are entities in the snapshots, replaced
        // wholesale by server pushes.
        private int? _selectedLabId;
        private int _showAssignmentModal = -1;

        // Derived lookups, rebuilt only when a new ResearchSnapshot is pushed (reference change).
        private ResearchSnapshot? _research;
        private Dictionary<string, TechSnapshot> _techsById = new();
        private string _techSearch = "";
        private string _categoryId = "";

        enum View { Labs, Tree }
        View _view = View.Labs;
        /// <summary>Whether the panel was wide before the tree widened it, to put back on leaving the tree.</summary>
        bool? _wideBeforeTree;

        /// <summary>The tree needs room: it opens wide over the map, and the Labs page goes back to the width it had.</summary>
        void SetView(View view)
        {
            if (view == _view) return;
            if (view == View.Tree)
            {
                _wideBeforeTree = DockLayout.Wide;
                DockLayout.Wide = true;
            }
            else if (_wideBeforeTree is { } before)
            {
                DockLayout.Wide = before;
                _wideBeforeTree = null;
            }
            _view = view;
        }

        /// <summary>Opens Research on the tech tree, with a tech chosen when one is named.</summary>
        internal void OpenTree(string? techId = null)
        {
            SetView(View.Tree);
            if (techId != null)
            {
                _treeSelected = techId;
                _centerOn = techId;
            }
            SetActive(true);
        }

        static readonly string[] FundingWords = { "None", "Standard", "Enhanced", "Robust", "Generous", "No expense spared" };

        /// <summary>One lab and where it is.</summary>
        sealed record Lab(EntitySnapshot Entity, ResearcherView View, string SystemId, string? SystemName, string Name);

        private ResearchWindow()
        {
        }

        internal static ResearchWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<ResearchWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow<ResearchWindow>(new ResearchWindow());
        }

        /// <summary>Opens Research on one lab.</summary>
        internal void Open(int labId)
        {
            _selectedLabId = labId;
            SetActive(true);
        }

        /// <summary>The research and lab events that open Research at their lab.</summary>
        internal static bool IsLabEvent(string eventType) => eventType is
            "ResearchCompleted" or "TechnologyQueued" or "TechnologyRemovedFromQueue" or "TechnologyMovedInQueue"
            or "TechnologyFundingChanged" or "TechnologyLabScientistAssigned" or "TechnologyLabScientistUnassigned"
            or "ScientistAssignedToLab" or "ScientistUnassignedFromLab";

        /// <summary>The lab an event names, if the Research screen still has that lab.</summary>
        internal static int? LabOfEvent(IClientGalaxy? galaxy, string eventType, int? entityId, DateTime date, LogEvent? entry = null)
        {
            if (galaxy == null || entityId == null)
                return null;

            int? labId = entityId;
            // The scientist's own events name the scientist. Each follows the lab's event for the same change.
            if (eventType is "ScientistAssignedToLab" or "ScientistUnassignedFromLab")
            {
                string labEvent = eventType == "ScientistAssignedToLab"
                    ? "TechnologyLabScientistAssigned"
                    : "TechnologyLabScientistUnassigned";
                labId = null;
                int? precedingLab = null;
                foreach (var e in galaxy.EventLog)
                {
                    if (e.StarDate != date)
                        continue;
                    if (e.EventType == labEvent)
                        precedingLab = e.EntityId;
                    else if (e.EventType == eventType)
                    {
                        if (e.EntityId == entityId && (entry == null || entry.Equals(e)))
                        {
                            labId = precedingLab;
                            break;
                        }
                        precedingLab = null;
                    }
                }
            }

            if (labId is { } id)
            {
                foreach (var known in galaxy.KnownSystems)
                {
                    var e = galaxy.GetSystem(known.SystemId)?.GetEntity(id);
                    if (e != null && e.HasView<ResearcherView>())
                        return id;
                }
            }
            return null;
        }

        /// <summary>Opens Research on its Labs page at the event's lab, or just opens Research when that lab is gone.</summary>
        internal void OpenFromEvent(string eventType, int? entityId, DateTime date, LogEvent? entry = null)
        {
            int? labId = LabOfEvent(_uiState.GameClient?.Galaxy, eventType, entityId, date, entry);
            SetView(View.Labs);
            if (labId is { } id)
                _selectedLabId = id;
            SetActive(true);
        }

        private void RefreshDerivedData(ResearchSnapshot research)
        {
            _research = research;
            _techsById = research.Techs.ToDictionary(t => t.Id);
            if (_categoryId.Length > 0 && research.Categories.All(c => c.Id != _categoryId))
                _categoryId = "";
        }

        internal override void Display()
        {
            if (!IsActive)
            {
                // Closed from the tree: the panel goes back to its width, and Research opens on its labs next time.
                if (_view == View.Tree)
                    SetView(View.Labs);
                return;
            }
            var galaxy = _uiState.GameClient?.Galaxy;
            var research = galaxy?.Research;

            ImGui.SetNextWindowSize(new Vector2(1050, 760), ImGuiCond.FirstUseEver);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive, _flags))
            {
                ImGui.PopStyleColor();
                if (!w.Visible || galaxy == null || research == null)
                    return;
                if (!ReferenceEquals(research, _research))
                    RefreshDerivedData(research);

                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                Content(galaxy, research);
                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
        }

        private void Content(IClientGalaxy galaxy, ResearchSnapshot research)
        {
            var labs = Labs(galaxy);
            Kit.Title(Title, Kit.HeroPx);
            // Labs, or the whole tech tree: a segmented switch on the title's line.
            string[] views = { "Labs", "Tech tree" };
            var viewGlyphs = new[] { Kit.Glyph.Flask, Kit.Glyph.Timeline };
            float segW = 6 + views.Sum(v => Kit.Measure(v, Kit.BodyPx).X + 28 + Kit.BodyPx + 6);
            ImGui.SameLine();
            Kit.RightAlign(segW);
            int view = (int)_view;
            if (Kit.Segmented("research-view", ref view, views, viewGlyphs))
                SetView((View)view);
            Headlines(labs);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##research-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                if (labs.Count == 0)
                {
                    if (Kit.Empty("research-none", Kit.Glyph.Flask, "No research labs yet",
                            "A Research Lab built at a colony works through a queue of techs. Build one under Production.", "Open Production"))
                        ProductionPanel.GetInstance().SetActive(true);
                }
                else if (_view == View.Tree)
                    TreeView(research, labs);
                else
                    Body(galaxy, research, labs);
                if (_view == View.Labs)
                    ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        /// <summary>The faction's labs in every known system, named by design, numbered where a colony has more than one.</summary>
        private static List<Lab> Labs(IClientGalaxy galaxy)
        {
            var labs = new List<Lab>();
            foreach (var known in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(known.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                    if (e.GetView<ResearcherView>() is { } view)
                        labs.Add(new Lab(e, view, known.SystemId, known.Name, view.DesignName.Length > 0 ? view.DesignName : "Research lab"));
            }
            // Two labs of one design at one colony: "Research Lab 1", "Research Lab 2".
            foreach (var same in labs.GroupBy(l => (l.View.LocationId, l.Name)).Where(g => g.Count() > 1))
            {
                int n = 1;
                foreach (var lab in same.OrderBy(l => l.Entity.Id))
                {
                    int i = labs.IndexOf(lab);
                    labs[i] = lab with { Name = $"{lab.Name} {n++}" };
                }
            }
            return labs.OrderBy(l => l.View.LocationName, StringComparer.CurrentCulture).ThenBy(l => l.Name, StringComparer.CurrentCulture).ToList();
        }

        TechSnapshot? Current(ResearcherView lab)
        {
            foreach (var id in lab.TechQueue)
                if (_techsById.TryGetValue(id, out var tech) && tech.IsResearchable)
                    return tech;
            return null;
        }

        static double? DaysFor(TechSnapshot tech, double pointsPerDay)
            => pointsPerDay > 0 ? Math.Max(0, tech.ResearchCost - tech.ResearchProgress) / pointsPerDay : null;

        /// <summary>A span of days in words: "under a day", "12 days", "about 4 months", "about 3 years".</summary>
        internal static string DaysText(double? days)
        {
            if (days is not { } d) return "never, at no points a day";
            if (d < 1) return "under a day";
            if (d < 60) return $"{Math.Ceiling(d):0} days";
            if (d < 730) return $"about {d / 30.4:0} months";
            return $"about {d / 365.25:0.#} years";
        }

        // ---- Headlines -----------------------------------------------------------------------------------------------

        private void Headlines(List<Lab> labs)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            var idle = labs.Where(l => Current(l.View) == null).ToList();
            if (Kit.StatTile("kpi-labs", "Labs", labs.Count == 0 ? "none" : labs.Count == 1 ? "1 lab" : $"{labs.Count} labs",
                    labs.Count == 0 ? "build one under Production" : idle.Count == 0 ? "every lab is researching" : $"{idle.Count} idle: {idle[0].Name} at {idle[0].View.LocationName}",
                    labs.Count == 0 ? Kit.Faint : idle.Count > 0 ? Kit.Warning : Kit.Success, Kit.Glyph.Flask, width, clickable: idle.Count > 0))
                _selectedLabId = idle[0].Entity.Id;
            Kit.Tip(idle.Count > 0 ? "An idle lab still costs its upkeep. Click for the first idle lab." : "Labs researching now, of all you have.");
            ImGui.SameLine(0, 10);

            // The next tech to finish, anywhere.
            var next = labs.Select(l => (Lab: l, Tech: Current(l.View)))
                .Where(x => x.Tech != null)
                .Select(x => (x.Lab, Tech: x.Tech!, Days: DaysFor(x.Tech!, x.Lab.View.PointsPerDay.Value)))
                .OrderBy(x => x.Days ?? double.MaxValue).FirstOrDefault();
            if (Kit.StatTile("kpi-next", "Next to finish", next.Tech?.DisplayName ?? "nothing",
                    next.Tech != null ? $"in {DaysText(next.Days)}, at {next.Lab.View.LocationName}" : "no lab is researching",
                    next.Tech != null ? Kit.Accent : Kit.Faint, Kit.Glyph.Clock, width, clickable: next.Tech != null))
                _selectedLabId = next.Lab.Entity.Id;
            Kit.Tip("The tech closest to done across every lab. Click for its lab.");
            if (columns == 4) ImGui.SameLine(0, 10);

            double points = labs.Sum(l => l.View.PointsPerDay.Value);
            Kit.StatTile("kpi-points", "Points a day", $"{points:N0}", labs.Count == 1 ? "from your lab" : $"across {labs.Count} labs",
                points > 0 ? Kit.Teal : Kit.Faint, Kit.Glyph.Up, width);
            Kit.Tip("Research points made a day by every lab together. Funding and a scientist's skills raise a lab's share.");
            ImGui.SameLine(0, 10);

            decimal bill = labs.Sum(l => l.View.CostPerMonth);
            Kit.StatTile("kpi-bill", "Research bill", Stringify.Money(bill, 0, CultureInfo.CurrentCulture), "this month, billed on the 1st",
                Kit.Faint, Kit.Glyph.Coins, width);
            Kit.Tip("What the labs cost this month. A lab accrues its cost only on the days it researches.");
        }

        // ---- Body: the switcher, the chosen lab -----------------------------------------------------------------------

        private void Body(IClientGalaxy galaxy, ResearchSnapshot research, List<Lab> labs)
        {
            bool manySystems = labs.Select(l => l.SystemId).Distinct().Count() > 1;
            var selected = labs.FirstOrDefault(l => l.Entity.Id == _selectedLabId) ?? labs.FirstOrDefault(l => Current(l.View) == null) ?? labs[0];
            _selectedLabId = selected.Entity.Id;

            var options = labs.Select(l => Option(l, manySystems)).ToList();
            if (PlaceSwitcher.Draw("research-lab", options, selected.Entity.Id, out int chosen, "lab", "labs"))
                _selectedLabId = chosen;
            var needs = options.Where(o => o.NeedsYou).OrderBy(o => o.Colour == Kit.Warning ? 0 : 1).ToList();
            if (PlaceSwitcher.Problems("research-lab", "Labs that need you", needs, selected.Entity.Id, out int picked))
                _selectedLabId = picked;
            ImGui.Dummy(new Vector2(0, 2));
            selected = labs.FirstOrDefault(l => l.Entity.Id == _selectedLabId) ?? selected;

            LabCard(research, selected);
            NowCard(selected);
            QueueAndTechs(research, selected);
        }

        private PlaceOption Option(Lab lab, bool manySystems)
        {
            var view = lab.View;
            string where = manySystems && lab.SystemName != null ? $"{view.LocationName}, {lab.SystemName}" : view.LocationName;
            Vector4? colour = null;
            string? note = null;
            if (Current(view) == null)
            {
                colour = Kit.Warning;
                note = "Idle: nothing queued";
            }
            else if (view.ScientistId == null)
            {
                colour = Kit.Muted;
                note = "No scientist";
            }
            return new PlaceOption(lab.Entity.Id, lab.Name, view.LocationName, where, 0, colour, note, Kit.Glyph.Flask);
        }

        // ---- The lab: scientist, funding, cost ------------------------------------------------------------------------

        private void LabCard(ResearchSnapshot research, Lab lab)
        {
            var view = lab.View;
            if (!Kit.BeginCard("lab-card", padding: 16))
            {
                Kit.EndCard();
                return;
            }
            float top = ImGui.GetCursorPosY();
            Kit.IconTile(Kit.Glyph.Flask, Kit.Accent, 44);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title(lab.Name, Kit.TitlePx + 3);
            if (view.DesignTemplateName.Length > 0 && view.DesignDescription.Length > 0)
                Kit.Tip(view.DesignDescription);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small($"Lab at {(view.LocationName.Length > 0 ? view.LocationName : "an unknown place")}"
                      + (lab.SystemName != null ? $" · {lab.SystemName}" : ""), Kit.Muted);
            ImGui.EndGroup();

            // The scientist, right: portrait and the button that seats or changes them.
            string label = view.ScientistName ?? "Seat a scientist";
            float bw = Kit.Measure(label, Kit.BodyPx).X + Kit.BodyPx + 32;
            ImGui.SameLine();
            Kit.RightAlign(44 + 10 + bw);
            ImGui.SetCursorPosY(top);
            if (view.ScientistId != null)
                PortraitRenderer.For(_uiState).Draw(PortraitIdentity.Scientist(view), 44f);
            else
                Kit.Avatar("", Kit.Faint, 44, empty: true);
            ImGui.SameLine(0, 10);
            ImGui.SetCursorPosY(top + 7);
            if (Kit.Button($"{label}##lab-scientist", view.ScientistId == null ? Kit.Tone.Primary : Kit.Tone.Secondary, Kit.Glyph.Person))
                _showAssignmentModal = lab.Entity.Id;
            Kit.Tip(view.ScientistId == null
                ? "A scientist's skills add to the lab's points a day. Choose one from your scientists."
                : "Put another scientist in the lab, or take this one out.");
            if (_showAssignmentModal == lab.Entity.Id)
            {
                int current = view.ScientistId ?? -1;
                int labId = lab.Entity.Id;
                PersonAssignmentWindow.GetInstance().Present(
                    "Seat a scientist",
                    lab.Name,
                    () => research.Scientists,
                    current,
                    selectedId => SubmitCommand(new AssignScientistCommand(labId, selectedId)),
                    current >= 0 ? () => SubmitCommand(new UnassignScientistCommand(labId, current)) : null,
                    () => _showAssignmentModal = -1);
            }

            // Points, cost and funding.
            float avail = ImGui.GetContentRegionAvail().X;
            float tw = (avail - 10) / 2f;
            Kit.StatTile("lab-points", "Points a day", view.PointsPerDay.Value.ToString("N1", CultureInfo.CurrentCulture),
                view.PointsPerDay.Modifiers.Count > 0 ? $"{view.PointsPerDay.BaseValue:N1} base, raised by funding and skills" : "the lab's base rate",
                Kit.Teal, Kit.Glyph.Up, tw);
            if (ImGui.IsItemHovered())
                ModifierTip("Points a day", $"{view.PointsPerDay.BaseValue:0.##} base", view.PointsPerDay, m => $"{m.Delta:+0.##;-0.##}");
            ImGui.SameLine(0, 10);
            Kit.StatTile("lab-cost", "Cost this month", Stringify.Money(view.CostPerMonth, 0, CultureInfo.CurrentCulture),
                $"{Stringify.Money(view.CostPerDay.Value, 0, CultureInfo.CurrentCulture)} a day it researches", Kit.Faint, Kit.Glyph.Coins, tw);
            if (ImGui.IsItemHovered())
                ModifierTip("Cost this month", LabCostTooltip(view), view.CostPerDay,
                    m => Stringify.Money(m.Delta, 0, CultureInfo.CurrentCulture));

            Kit.Eyebrow("Funding");
            int funding = Math.Clamp(view.FundingLevel, 0, FundingWords.Length - 1);
            if (Kit.Segmented($"lab-funding-{lab.Entity.Id}", ref funding, FundingWords))
                SubmitCommand(new SetResearchFundingCommand(lab.Entity.Id, funding));
            ImGui.SameLine(0, 12);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6);
            Kit.Small(funding == 0 ? "No funding: the lab works at its slowest and cheapest." : "More funding: more points a day, at a higher cost.",
                funding == 0 ? Kit.Warning : Kit.Faint);
            Kit.EndCard();
        }

        static void ModifierTip(string title, string line, ModifiedValue value, Func<ValueModifier, string> delta)
        {
            ImGui.BeginTooltip();
            Kit.Label(title, Kit.Text);
            Kit.Small(line, Kit.Muted);
            foreach (var modifier in value.Modifiers)
                Kit.Small($"{delta(modifier)}  {modifier.Name}", Kit.Text);
            ImGui.EndTooltip();
        }

        // ---- Now researching --------------------------------------------------------------------------------------------

        private void NowCard(Lab lab)
        {
            var tech = Current(lab.View);
            if (tech == null)
            {
                Kit.Callout("lab-idle", Kit.Glyph.Warning, Kit.Warning, "Idle: nothing queued",
                    "The lab researches its queue from the top. Queue a tech from the list below; it starts at once.", null);
                return;
            }
            if (!Kit.BeginCard("lab-now", Kit.Accent, padding: 16))
            {
                Kit.EndCard();
                return;
            }
            Kit.Eyebrow("Researching now");
            Kit.Title(tech.DisplayName, Kit.TitlePx + 2);
            DisplayHelpers.TechTooltip(tech);
            ImGui.SameLine(0, 10);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4);
            Kit.Small(tech.CategoryName, Kit.Faint);
            float frac = tech.ResearchCost > 0 ? (float)tech.ResearchProgress / tech.ResearchCost : 0;
            Kit.Bar(frac, Kit.Accent, -1, 8);
            double? days = DaysFor(tech, lab.View.PointsPerDay.Value);
            Kit.Small($"{tech.ResearchProgress:N0} of {tech.ResearchCost:N0} points · {frac * 100:0}% · done in {DaysText(days)}",
                days == null ? Kit.Warning : Kit.Muted);
            if (tech.NextLevelUnlocks.Count > 0)
                Kit.Small("Unlocks " + string.Join(", ", tech.NextLevelUnlocks.Take(4)) + (tech.NextLevelUnlocks.Count > 4 ? $" and {tech.NextLevelUnlocks.Count - 4} more" : ""), Kit.Faint);
            Kit.EndCard();
        }

        // ---- The queue beside the techs -------------------------------------------------------------------------------

        private void QueueAndTechs(ResearchSnapshot research, Lab lab)
        {
            // Both cards keep a fixed height and scroll: the window looks the same with three techs or three hundred.
            float avail = ImGui.GetContentRegionAvail().X;
            float height = MathF.Max(340f, ImGui.GetContentRegionAvail().Y - 12);
            bool side = avail >= 820;
            float queueW = side ? avail * 0.42f : avail;
            QueueCard(lab, queueW, side ? height : 260f);
            if (side) ImGui.SameLine(0, 10);
            TechsCard(research, lab, side ? avail - queueW - 10 : avail, side ? height : 420f);
        }

        private void QueueCard(Lab lab, float width, float height)
        {
            var view = lab.View;
            var queue = view.TechQueue.Where(id => _techsById.ContainsKey(id)).Select(id => _techsById[id]).ToList();
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
            if (ImGui.BeginChild("##lab-queue", new Vector2(width, height), ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                Kit.Label(queue.Count == 0 ? "Queue" : $"Queue · {queue.Count}", Kit.Text, Kit.BodyPx + 1);
                ImGui.SameLine(0, 10);
                Kit.Small("top to bottom; each finishes before the next starts", Kit.Faint);
                if (queue.Count == 0)
                    Kit.Small("Empty. Queue a tech from the list beside it.", Kit.Faint);
                double rate = view.PointsPerDay.Value;
                double total = 0;
                for (int i = 0; i < queue.Count; i++)
                {
                    var tech = queue[i];
                    ImGui.PushID($"q-{tech.Id}-{i}");
                    if (i > 0) Kit.Rule(2);
                    float rowY = ImGui.GetCursorPosY();
                    var p = ImGui.GetCursorScreenPos();
                    float w = ImGui.GetContentRegionAvail().X;
                    string number = $"{i + 1}";
                    Kit.TextAt(p + new Vector2(0, 4), number, i == 0 ? Kit.Accent : Kit.Faint, Kit.BodyPx);
                    Kit.TextFit(p + new Vector2(24, 0), tech.DisplayName, w - 24 - 96, Kit.Text, Kit.BodyPx);
                    string when;
                    if (!tech.IsResearchable)
                        when = "done";
                    else if (rate > 0)
                    {
                        total += Math.Max(0, tech.ResearchCost - tech.ResearchProgress) / rate;
                        when = "done in " + DaysText(total);
                    }
                    else
                        when = "waits: no points a day";
                    Kit.TextFit(p + new Vector2(24, 20), $"{tech.CategoryName} · {when}", w - 24 - 96, Kit.Faint, Kit.SmallPx);
                    ImGui.Dummy(new Vector2(w - 96, 38));
                    if (ImGui.IsItemHovered())
                        DisplayHelpers.TechTooltip(tech);

                    // Up, down, remove: icon buttons right.
                    ImGui.SameLine();
                    Kit.RightAlign(3 * 28 + 4);
                    ImGui.SetCursorPosY(rowY + 7);
                    if (Kit.IconButton("up", Kit.Glyph.Up, "Move up the queue", enabled: i > 0))
                        SubmitCommand(new MoveTechInQueueCommand(lab.Entity.Id, tech.Id, MoveUp: true));
                    ImGui.SameLine(0, 4);
                    if (Kit.IconButton("down", Kit.Glyph.Down, "Move down the queue", enabled: i < queue.Count - 1))
                        SubmitCommand(new MoveTechInQueueCommand(lab.Entity.Id, tech.Id, MoveUp: false));
                    ImGui.SameLine(0, 4);
                    if (Kit.IconButton("remove", Kit.Glyph.Cross, "Take it off the queue (its points so far are kept)"))
                        SubmitCommand(new RemoveTechFromQueueCommand(lab.Entity.Id, tech.Id));
                    ImGui.PopID();
                }
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        private void TechsCard(ResearchSnapshot research, Lab lab, float width, float height)
        {
            var view = lab.View;
            var queued = new HashSet<string>(view.TechQueue);
            string search = _techSearch.Trim();
            var techs = research.Techs.Where(t => t.IsResearchable && t.ResearchCost > 0).ToList();
            var shown = techs
                .Where(t => _categoryId.Length == 0 || t.CategoryId == _categoryId)
                .Where(t => search.Length == 0 || t.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                            || t.CategoryName.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(t => t.ResearchProgress > 0)
                .ThenBy(t => t.ResearchCost)
                .ThenBy(t => t.DisplayName, StringComparer.CurrentCulture)
                .ToList();

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
            if (ImGui.BeginChild("##lab-techs", new Vector2(width, height), ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                Kit.Label($"Techs to research · {techs.Count}", Kit.Text, Kit.BodyPx + 1);
                ImGui.SameLine(0, 10);
                Kit.Small("started ones first, then the quickest", Kit.Faint);

                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 6));
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
                ImGui.InputTextWithHint("##tech-search", "Search techs or fields", ref _techSearch, 64);
                ImGui.PopStyleVar(2);
                ImGui.PopStyleColor();

                // Fields as chips, wrapping to the width.
                var fields = new List<(string Id, string Name, int Count)> { ("", "All", techs.Count) };
                fields.AddRange(research.Categories.Select(c => (c.Id, c.Name, techs.Count(t => t.CategoryId == c.Id))).Where(c => c.Item3 > 0));
                float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                for (int i = 0; i < fields.Count; i++)
                {
                    var (id, name, count) = fields[i];
                    if (i > 0)
                    {
                        float need = Kit.Measure(name, Kit.BodyPx).X + 60;
                        ImGui.SameLine(0, 6);
                        if (ImGui.GetCursorScreenPos().X + need > right)
                            ImGui.NewLine();
                    }
                    if (Kit.Chip($"{name}##field-{id}", _categoryId == id, count))
                        _categoryId = id;
                }

                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                if (ImGui.BeginChild("##tech-rows", Vector2.Zero))
                {
                    if (shown.Count == 0)
                        Kit.Small(techs.Count == 0 ? "Nothing left to research." : "Nothing matches. Clear the search or pick All.", Kit.Faint);
                    double rate = view.PointsPerDay.Value;
                    foreach (var tech in shown)
                        TechRow(lab, tech, queued.Contains(tech.Id), rate);
                }
                ImGui.EndChild();
                ImGui.PopStyleColor();
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        /// <summary>One tech: name and field, its cost and how long it takes at this lab, a bar when started, and Queue.</summary>
        private void TechRow(Lab lab, TechSnapshot tech, bool queued, double rate)
        {
            ImGui.PushID(tech.Id);
            var size = new Vector2(ImGui.GetContentRegionAvail().X, 48);
            if (Kit.BeginTile($"tech-{tech.Id}", size, out var min, out _, false, null, Kit.Surface) && !queued)
                SubmitCommand(new AddTechToQueueCommand(lab.Entity.Id, tech.Id));
            bool hovered = ImGui.IsItemHovered();
            float actionW = 96;
            float textW = size.X - 14 - actionW;
            Kit.TextFit(min + new Vector2(12, 6), tech.DisplayName, textW, Kit.Text, Kit.BodyPx);
            string when = DaysText(DaysFor(tech, rate));
            Kit.TextFit(min + new Vector2(12, 26), $"{tech.CategoryName} · {tech.ResearchCost:N0} points · {when} here", textW, Kit.Faint, Kit.SmallPx);
            if (tech.ResearchProgress > 0)
            {
                var dl = ImGui.GetWindowDrawList();
                float frac = Math.Clamp((float)tech.ResearchProgress / tech.ResearchCost, 0, 1);
                var a = min + new Vector2(12, size.Y - 4);
                dl.AddRectFilled(a, a + new Vector2(textW, 2), Kit.U32(Kit.Line));
                dl.AddRectFilled(a, a + new Vector2(textW * frac, 2), Kit.U32(Kit.Accent));
            }
            string action = queued ? "Queued" : "Queue";
            var colour = queued ? Kit.Faint : hovered ? Kit.Accent : Kit.Muted;
            float aw = Kit.Measure(action, Kit.SmallPx + 1).X;
            Kit.DrawGlyph(ImGui.GetWindowDrawList(), queued ? Kit.Glyph.Check : Kit.Glyph.Plus,
                min + new Vector2(size.X - 14 - aw - 12, size.Y / 2), 12, Kit.U32(colour));
            Kit.TextAt(min + new Vector2(size.X - 10 - aw, size.Y / 2 - 8), action, colour, Kit.SmallPx + 1);
            Kit.EndTile(min, size);
            if (hovered)
            {
                string meta = tech.NextLevelUnlocks.Count > 0 ? "Unlocks:\n" + string.Join("\n", tech.NextLevelUnlocks) : "";
                if (tech.MaxLevel > 1)
                    meta += (meta.Length > 0 ? "\n\n" : "") + "Maximum: " + tech.MaxLevelName;
                DisplayHelpers.DescriptiveTooltip(tech.DisplayName, tech.CategoryName,
                    tech.Description + (queued ? "\n\nIn this lab's queue." : "\n\nClick to add it to the end of this lab's queue."),
                    () => ImGui.TextUnformatted(meta));
            }
            ImGui.PopID();
        }

        private void SubmitCommand(GameCommand command) => _uiState.GameClient?.SubmitCommandAsync(command);

        public const string Ellipsis = "...";

        /// <summary>
        /// <paramref name="text"/> if it fits <paramref name="width"/> (as measured), else the longest prefix that fits
        /// with "..." after it. Never returns more than the original text.
        /// </summary>
        public static string FitText(string text, float width, Func<string, float> measure)
        {
            if (string.IsNullOrEmpty(text) || measure(text) <= width)
                return text ?? "";
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (measure(text.Substring(0, mid).TrimEnd() + Ellipsis) <= width)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return lo == 0 ? Ellipsis : text.Substring(0, lo).TrimEnd() + Ellipsis;
        }

        /// <summary>The full name as the tooltip's first line when the list shows it cut; empty otherwise. Kept as it is: the tooltip shows '%' (<see cref="PlainText"/>).</summary>
        public static string FullNameLine(string fullName, string shownName)
            => shownName == fullName ? "" : fullName + "\n\n";

        /// <summary>The lab cost tooltip: the daily rate, this month's days, and when the bill is booked.</summary>
        public static string LabCostTooltip(ResearcherView researcher)
        {
            string text = Stringify.Money(researcher.CostPerDay.Value, 0, CultureInfo.CurrentCulture) + " a day x "
                + researcher.DaysInMonth + " days this month. Accrues each day the lab researches";
            text += researcher.NextPayday is { } payday
                ? " and is billed on " + DateDisplay.FormatDate(payday) + "."
                : " and is billed on the 1st of next month.";
            return text + " A lab only runs when funds, less what is already owed this month, cover its day.";
        }
    }
}

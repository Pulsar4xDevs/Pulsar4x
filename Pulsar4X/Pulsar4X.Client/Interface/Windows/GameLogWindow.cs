using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public class GameLogWindow : UniquePulsarGuiWindow<GameLogWindow>
    {
        public HashSet<string> HidenEvents = new HashSet<string>();

        /// <summary>The player's filters on the log, kept in <see cref="GameSettings.GameLogFilter"/> so they survive a restart.</summary>
        internal LogFilter Filter => _uiState.GameSettings.GameLogFilter;

        /// <summary>The pause-on options shown in the log, as (group, event type, label).</summary>
        public static IEnumerable<(string Group, string Type, string Label)> PauseOptions()
        {
            foreach (var (group, items) in PauseGroups)
                foreach (var (type, label) in items)
                    yield return (group, type, label);
        }

        private static readonly (string Group, (string Type, string Label)[] Items)[] PauseGroups =
        {
            ("Research", new[]
            {
                ("ResearchCompleted", "Research completed"),
            }),
            ("Surveys and exploration", new[]
            {
                ("GeoSurveyCompleted", "Geological survey completed"),
                ("SensorScanCompleted", "Sensor scan of a body completed"),
                ("JumpPointSurveyCompleted", "Jump point survey completed"),
                ("JumpPointFound", "Jump point found"),
                ("NewSystemDiscovered", "New system discovered"),
            }),
            ("Orders and movement", new[]
            {
                ("WarpExited", "Warp exited"),
                ("OrdersCompleted", "Orders completed"),
            }),
            ("Economy", new[]
            {
                ("ProductionCompleted", "Production completed"),
                ("ShipRefitCompleted", "Ship refit completed"),
                ("ShipRefitUnloaded", "Refit unloaded cargo"),
                ("FuelExhausted", "Fuel exhausted"),
                ("PlantOutOfFuel", "Power plant out of fuel"),
                ("PowerShortage", "Power shortage"),
                ("BudgetDay", "Budget day"),
                ("CrewTransferred", "Crew transferred"),
                ("NpcCompanySpawned", "Company founded"),
                ("NpcCompanyFolded", "Company folded"),
            }),
            ("Combat", new[]
            {
                ("ShipDestroyed", "Ship destroyed"),
                ("ContactGained", "New contact"),
                ("MissileShotDown", "Missile shot down"),
                ("BeingPainted", "Being painted"),
            }),
        };

        // Rows to highlight after the player clicks the pause reason in TimeControl.
        private PauseReasonSnapshot? _highlight;
        private bool _followSelection = true;
        private int _followedId = -1;
        private bool _scrollToHighlight;

        private GameLogWindow()
        {
        }

        /// <summary>The curated label for an engine event type, or the type name when it has none.</summary>
        internal static string FriendlyLabel(string eventType)
        {
            foreach (var (_, items) in PauseGroups)
                foreach (var (type, label) in items)
                    if (type == eventType)
                        return label;
            return eventType == "OrdersHalt" ? "Order halt" : eventType;
        }

        /// <summary>
        /// Open the log with the rows behind <paramref name="reason"/> highlighted. The filters are kept: a highlighted row
        /// they would hide is shown anyway, marked, until the player dismisses it or closes the log.
        /// </summary>
        internal void ShowPauseReason(PauseReasonSnapshot reason)
        {
            _highlight = reason;
            _scrollToHighlight = true;
            SetActive(true);
        }

        // The pause reason's own row, plus the other pausing rows at that instant (its "and N more").
        private bool IsHighlighted(LogEvent e)
        {
            if (_highlight == null || e.StarDate != _highlight.StarDate)
                return false;
            if (e.EventType == _highlight.EventType || e.EventType == "OrdersHalt")
                return true;
            var settings = _uiState.GameClient?.Galaxy.Faction?.EventHaltSettings;
            return settings != null && settings.TryGetValue(e.EventType, out var on) && on;
        }

        internal static GameLogWindow GetInstance()
        {
            if(_uiState.TryGetUniqueWindow<GameLogWindow>(out var window))
            {
                return window;
            }

            return _uiState.AddUniqueWindow(new GameLogWindow());
        }

        internal override void Display()
        {
            if (!IsActive)
            {
                // Closing the log ends the pause-reason highlight, and with it the rows it kept past the filters.
                _highlight = null;
                return;
            }

            // Set window size and position
            System.Numerics.Vector2 size = new System.Numerics.Vector2(800, 600);
            System.Numerics.Vector2 pos = new System.Numerics.Vector2(0, 0);
            ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowPos(pos, ImGuiCond.Appearing);

            // ImGui.Begin must always be paired with End, even when it returns false
            // (the window is collapsed or clipped). Window.Scope Ends in Dispose, so a
            // collapsed Begin, an early return, or a throw cannot skip End. That used
            // to leave the next Window.Begin (e.g. an EntityCard) throwing
            // InvalidOperationException.
            using (var w = Window.Scope("GameLog", ref IsActive))
            {
                if (!w.Visible)
                    return;

                DisplayPauseSettings();

                // The host registers the Hit Replay viewer (it reads the engine); the log only offers it.
                if (_uiState.DevTools.Exists(t => t.Key == "damage-replay"))
                {
                    if (ImGui.SmallButton("Hit replays..."))
                        _uiState.ToggleDevTool("damage-replay");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Recent hits on ships you own or can see, replayed top-down.");
                }

                var events = _uiState.GameClient?.Galaxy.EventLog;
                if (events == null || events.Count == 0)
                {
                    ImGui.Text("No events available.");
                    return;
                }

                int viewer = _uiState.FactionId;
                var unhidden = new List<LogEvent>(events.Count);
                var entities = new SortedSet<string>();
                foreach (var e in events)
                {
                    if (HidenEvents.Contains(e.EventType) && !IsHighlighted(e))
                        continue;
                    unhidden.Add(e);
                    if (!string.IsNullOrEmpty(e.EntityName))
                        entities.Add(e.EntityName);
                }
                // Following the selection: a newly selected entity with rows in the log becomes the entity filter; one without clears it.
                ImGui.Checkbox("Follow selection", ref _followSelection);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Show only the selected colony's or ship's events when something is selected.\nThe entity filter below can still be changed or cleared.");
                int selectedId = _uiState.LastClickedEntity?.Id ?? -1;
                if (_followSelection && selectedId != _followedId)
                {
                    string? name = _uiState.LastClickedEntity?.Name;
                    Filter.Entity = name != null && entities.Contains(name) ? name : null;
                }
                _followedId = selectedId;
                // An entity chosen in an earlier game this session, or one whose rows have aged out, would hide every row.
                if (Filter.Entity != null && !entities.Contains(Filter.Entity))
                    Filter.Entity = null;
                // Filters only hide rows; folding below runs on what is left, so hidden rows no longer split a run.
                // The rows behind the pause reason stay in, even when the filters would hide them.
                var shown = Filter.Apply(unhidden, viewer, IsHighlighted);
                LogFilterBar.Draw(Filter, "gamelog", new List<string>(entities), shown.Count, unhidden.Count);
                DisplayForcedNote(shown, viewer);

                // Display the event count
                ImGui.Text($"Number of events: {events.Count}");

                ImGui.Columns(5, "Events", true);
                // Wide enough for the longest date/time format the player can pick (e.g. "28 Dec 2050 11:59:59 PM").
                ImGui.SetColumnWidth(0, System.Math.Max(164f, ImGui.CalcTextSize(DateDisplay.WidestDateTimeSample(seconds: true)).X + 2 * ImGui.GetStyle().ItemSpacing.X + 4f));
                ImGui.SetColumnWidth(1, 128);
                ImGui.SetColumnWidth(2, 128);
                ImGui.SetColumnWidth(3, 128);
                ImGui.SetColumnWidth(4, 240);

                ImGui.Text("DateTime");
                ImGui.NextColumn();
                ImGui.Text("Type");
                ImGui.NextColumn();
                ImGui.Text("Faction");
                ImGui.NextColumn();
                ImGui.Text("Entity");
                ImGui.NextColumn();
                ImGui.Text("Event Message");
                ImGui.NextColumn();

                // A run of shoot-downs or new contacts in a row folds into one row; the order is kept.
                foreach (var run in LogRuns.Split(shown, e => FoldedTypes.Contains(e.EventType) ? e.EventType : null))
                {
                    if (run.Group == null)
                    {
                        DrawRow(shown[run.Start]);
                        continue;
                    }

                    var first = shown[run.Start];
                    var last = shown[run.Start + run.Count - 1];
                    bool highlighted = false;
                    for (int i = run.Start; i < run.Start + run.Count && !highlighted; i++)
                        highlighted = IsHighlighted(shown[i]);
                    if (highlighted && _scrollToHighlight)
                        ImGui.SetNextItemOpen(true);

                    ImGui.Separator();
                    bool open = ImGui.TreeNodeEx(DateDisplay.FormatDateTime(first.StarDate, seconds: true) + "###run-" + run.Group + first.StarDate.Ticks,
                        ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.NoTreePushOnOpen);
                    ImGui.NextColumn();
                    ImGui.Text(FriendlyLabel(run.Group));
                    ImGui.NextColumn();
                    ImGui.Text(first.FactionName ?? "");
                    ImGui.NextColumn();
                    ImGui.Text("");
                    ImGui.NextColumn();
                    ImGui.TextWrapped(RunSummary(run.Group, run.Count) + " to " + DateDisplay.FormatDateTime(last.StarDate, seconds: true));
                    ImGui.NextColumn();
                    // NoTreePushOnOpen: the rows below keep the table's columns, so there is no TreePop.
                    if (open)
                    {
                        for (int i = run.Start; i < run.Start + run.Count; i++)
                            DrawRow(shown[i]);
                    }
                }

                ImGui.Separator();
            }
        }

        /// <summary>Event types whose runs fold into one row (<see cref="LogRuns"/>).</summary>
        internal static readonly HashSet<string> FoldedTypes = new() { "MissileShotDown", "ContactGained" };

        /// <summary>The folded row's text: "12 missile shoot-downs", "8 new contacts".</summary>
        internal static string RunSummary(string eventType, int count) => eventType switch
        {
            "MissileShotDown" => $"{count} missile shoot-downs",
            "ContactGained" => $"{count} new contacts",
            _ => $"{count} entries",
        };

        /// <summary>A line under the filter bar when the pause reason keeps rows the filters hide, with a way to let them go.</summary>
        private void DisplayForcedNote(List<LogEvent> shown, int viewer)
        {
            if (_highlight == null)
                return;
            int forced = 0;
            foreach (var e in shown)
            {
                if (IsHighlighted(e) && !Filter.Shows(e, viewer))
                    forced++;
            }
            if (forced == 0)
                return;
            ImGui.TextColored(ForcedColour, forced == 1
                ? "The pause reason's entry is shown although the filters hide it (marked [pause])."
                : $"The pause reason's {forced} entries are shown although the filters hide them (marked [pause]).");
            ImGui.SameLine();
            if (ImGui.SmallButton("Dismiss##pause-forced"))
                _highlight = null;
        }

        private static readonly System.Numerics.Vector4 ForcedColour = new(1f, 0.6f, 0.2f, 1f);

        private void DrawRow(LogEvent e)
        {
            bool highlighted = IsHighlighted(e);
            // Shown only because it is behind the pause reason: the filters would hide it.
            bool forced = highlighted && !Filter.Shows(e, _uiState.FactionId);
            ImGui.Separator();
            if (highlighted)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, new System.Numerics.Vector4(1f, 0.85f, 0.3f, 1f));
                if (_scrollToHighlight)
                {
                    ImGui.SetScrollHereY();
                    _scrollToHighlight = false;
                }
            }
            try
            {
                ImGui.Text(DateDisplay.FormatDateTime(e.StarDate, seconds: true));
                ImGui.NextColumn();
                ImGui.Text(e.EventType);
                if (forced)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(ForcedColour, "[pause]");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("The entry behind the pause. Your filters hide it; it is shown until you dismiss it or close the log.");
                }
                ImGui.NextColumn();
                ImGui.Text(e.FactionName ?? "");
                ImGui.NextColumn();
                ImGui.Text(e.EntityName ?? "N/A");
                ImGui.NextColumn();
                ImGui.TextWrapped(e.Message);
                ImGui.NextColumn();
            }
            finally
            {
                if (highlighted)
                    ImGui.PopStyleColor();
            }
        }

        private void DisplayPauseSettings()
        {
            // CollapsingHeader does not use TreePop. Returning when it is closed is correct.
            if (!ImGui.CollapsingHeader("Pause on"))
                return;

            var settings = _uiState.GameClient?.Galaxy.Faction?.EventHaltSettings;
            int factionId = _uiState.FactionId;

            foreach (var (group, items) in PauseGroups)
            {
                ImGui.TextDisabled(group);
                foreach (var (type, label) in items)
                {
                    bool halt = settings != null && settings.TryGetValue(type, out var on) && on;
                    if (ImGui.Checkbox($"{label}###halt-{type}", ref halt))
                    {
                        _uiState.GameClient?.SubmitCommandAsync(
                            new SetEventHaltCommand(factionId, type, halt));
                    }
                }
            }
        }
    }
}

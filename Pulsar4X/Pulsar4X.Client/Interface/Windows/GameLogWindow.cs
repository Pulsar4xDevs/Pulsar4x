using System.Collections.Generic;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public class GameLogWindow : UniquePulsarGuiWindow<GameLogWindow>
    {
        public HashSet<string> HidenEvents = new HashSet<string>();

        /// <summary>The player's filters on the log; kept while the client runs.</summary>
        internal readonly LogFilter Filter = new();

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
            }),
        };

        // Rows to highlight after the player clicks the pause reason in TimeControl.
        private PauseReasonSnapshot? _highlight;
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

        /// <summary>Open the log with the rows behind <paramref name="reason"/> highlighted.</summary>
        internal void ShowPauseReason(PauseReasonSnapshot reason)
        {
            _highlight = reason;
            // The rows behind the pause must be on screen, whatever the filters were.
            Filter.Clear();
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

                var unhidden = new List<LogEvent>(events.Count);
                var entities = new SortedSet<string>();
                foreach (var e in events)
                {
                    if (HidenEvents.Contains(e.EventType))
                        continue;
                    unhidden.Add(e);
                    if (!string.IsNullOrEmpty(e.EntityName))
                        entities.Add(e.EntityName);
                }
                // Filters only hide rows; folding below runs on what is left, so hidden rows no longer split a run.
                var shown = Filter.Apply(unhidden);
                LogFilterBar.Draw(Filter, "gamelog", new List<string>(entities), shown.Count, unhidden.Count);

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

        private void DrawRow(LogEvent e)
        {
            bool highlighted = IsHighlighted(e);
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

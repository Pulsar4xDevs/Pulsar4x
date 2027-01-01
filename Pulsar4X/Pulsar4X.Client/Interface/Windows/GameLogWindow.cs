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
    /// The game log, along the bottom of the screen, drawn with <see cref="Kit"/>. Newest first under day headers; each row
    /// says what happened in words, where, and offers the one thing to do about it ("Open production", "Show on map"), so a
    /// row is one click from the fix. Topic chips (Needs you first) narrow it; a bell on a row pauses the game on that kind
    /// of event; the selected ship or colony can narrow it to its own rows with one chip.
    /// </summary>
    public class GameLogWindow : UniquePulsarGuiWindow<GameLogWindow>
    {
        public HashSet<string> HidenEvents = new HashSet<string>();

        /// <summary>The player's filters on the log, kept in <see cref="GameSettings.GameLogFilter"/> so they survive a restart.</summary>
        internal LogFilter Filter => _uiState.GameSettings.GameLogFilter;

        /// <summary>The pause-on options, as (group, event type, label).</summary>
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
                ("JumpExited", "Jump gate exited"),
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
                ("TrackedContactAlert", "Tracked contact alert"),
                ("ContactTrackLost", "Hostile track lost"),
                ("MissileShotDown", "Missile shot down"),
                ("BeingPainted", "Being painted"),
                ("GroundBattle", "Ground battle"),
                ("ColonyAssault", "Colony assault"),
                ("ShipBoarding", "Ship boarding"),
                ("Planetfall", "Planetfall"),
                ("SeaTransport", "Sea transport"),
                ("ArmyReinforcement", "Army reinforced"),
                ("ArmyHomeless", "Army homeless"),
            }),
        };

        /// <summary>What a row is about: the chips across the top.</summary>
        public enum Topic { All, NeedsYou, Research, Surveys, Ships, Economy, Combat, People, Other }

        static readonly (Topic Topic, string Label, Kit.Glyph Glyph)[] Topics =
        {
            (Topic.All, "All", Kit.Glyph.List),
            (Topic.NeedsYou, "Needs you", Kit.Glyph.Warning),
            (Topic.Research, "Research", Kit.Glyph.Flask),
            (Topic.Surveys, "Surveys", Kit.Glyph.Scan),
            (Topic.Ships, "Ships", Kit.Glyph.Rocket),
            (Topic.Economy, "Economy", Kit.Glyph.Coins),
            (Topic.Combat, "Combat", Kit.Glyph.Bolt),
            (Topic.People, "People", Kit.Glyph.Person),
            (Topic.Other, "Other", Kit.Glyph.Menu),
        };

        // Rows to highlight after the player clicks the pause reason in TimeControl.
        private PauseReasonSnapshot? _highlight;
        private bool _scrollToHighlight;
        private Topic _topic = Topic.All;

        private GameLogWindow()
        {
        }

        internal static GameLogWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<GameLogWindow>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new GameLogWindow());
        }

        /// <summary>The curated label for an engine event type, else the type name in words ("SupplyShortage" → "Supply shortage").</summary>
        internal static string FriendlyLabel(string eventType)
        {
            foreach (var (_, items) in PauseGroups)
                foreach (var (type, label) in items)
                    if (type == eventType)
                        return label;
            return eventType switch
            {
                "OrdersHalt" => "Order halt",
                "SOIChanged" => "Changed sphere of influence",
                "ShipUnderCrewed" => "Ship under-crewed",
                "ContactGained" => "New contact",
                _ => Words(eventType),
            };
        }

        /// <summary>"PopulationStarved" → "Population starved".</summary>
        internal static string Words(string camel)
        {
            if (string.IsNullOrEmpty(camel)) return "";
            var sb = new System.Text.StringBuilder(camel.Length + 8);
            for (int i = 0; i < camel.Length; i++)
            {
                char c = camel[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(camel[i - 1]))
                    sb.Append(' ').Append(char.ToLowerInvariant(c));
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>The topic of an event type.</summary>
        internal static Topic TopicOf(string type) => type switch
        {
            "ResearchCompleted" or "AlienTechDiscovered" => Topic.Research,
            _ when type.StartsWith("Technology", StringComparison.Ordinal) || type.StartsWith("Scientist", StringComparison.Ordinal) => Topic.Research,
            "GeoSurveyCompleted" or "JumpPointSurveyCompleted" or "JumpPointFound" or "NewSystemDiscovered" or "MineralsLocated"
                or "SensorScanCompleted" or "DoomAsteroidDetected" or "SpiceFound" => Topic.Surveys,
            "OrdersHalt" or "OrdersCompleted" or "WarpExited" or "JumpExited" or "FuelExhausted" or "ShipRefitBegan" or "ShipRefitCompleted"
                or "ShipRefitUnloaded" or "ShipUnderCrewed" or "LifeSupportFailing" or "SOIChanged" or "CrewTransferred"
                or "ObsoleteDesignRemoved" or "ShipWrecked" or "WreckBrokenUp" or "SalvageReport" or "TowReport" => Topic.Ships,
            "ProductionCompleted" or "PopulationChanged" or "ColonyCreated" or "PowerShortage" or "PlantOutOfFuel" or "PowerRestored"
                or "MarketTradeSettled" or "MarketTradesSummary" or "SupplyWarning" or "SupplyShortage" or "PopulationStarved"
                or "PopulationLeft" or "BudgetDay" or "NpcCompanySpawned" or "NpcCompanyFolded" or "ThrumbroodHarvest" => Topic.Economy,
            "TargetHit" or "TargetMissed" or "TargetDestroyed" or "ShipDestroyed" or "CrewLosses" or "ContactGained" or "MissileShotDown"
                or "TrackedContactAlert" or "ContactTrackLost" or "BeingPainted" or "PirateSighted" or "DoomAsteroidAverted" or "DoomAsteroidImpact" or "DoomAsteroidSplit"
                or "DoomMeteorShower" or "GroundBattle" or "ColonyAssault" or "ShipBoarding" or "Planetfall" or "SeaTransport" or "ArmyReinforcement" or "ArmyHomeless" => Topic.Combat,
            "OfficerPromoted" or "CrewGraduated" => Topic.People,
            _ when type.Contains("Administrator", StringComparison.Ordinal) => Topic.People,
            _ => Topic.Other,
        };

        /// <summary>How much a kind of event needs the player: null when it is news, else Warning or Danger.</summary>
        internal static Vector4? Severity(string type) => type switch
        {
            "PowerShortage" or "PlantOutOfFuel" or "FuelExhausted" or "ShipUnderCrewed" or "OrdersHalt" or "SupplyWarning"
                or "BeingPainted" or "TrackedContactAlert" or "PirateSighted" or "ArmyHomeless" or "EngineError" => Kit.Warning,
            "LifeSupportFailing" or "SupplyShortage" or "PopulationStarved" or "PopulationLeft" or "ShipDestroyed" or "CrewLosses"
                or "DoomAsteroidImpact" or "DoomMeteorShower" or "ShipWrecked" => Kit.Danger,
            _ => null,
        };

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
            // A contact the player's contact options let pass did not pause the game.
            if (e.ContactTraits.HasFlag(ContactTraits.Known) || (e.ContactTraits & ~ContactPauses) != 0)
                return false;
            if (e.EventType == _highlight.EventType || e.EventType == "OrdersHalt")
                return true;
            return PausesOn(e.EventType);
        }

        /// <summary>Test hook: the Needs you topic on or off.</summary>
        internal void SetTopicForTest(bool needsYou) => _topic = needsYou ? Topic.NeedsYou : Topic.All;

        bool PausesOn(string type)
        {
            var settings = _uiState.GameClient?.Galaxy.Faction?.EventHaltSettings;
            return settings != null && settings.TryGetValue(type, out var on) && on;
        }

        ContactTraits ContactPauses => _uiState.GameClient?.Galaxy.Faction?.ContactPauses ?? ContactTraits.None;

        static readonly HashSet<string> Pausable = new(PauseOptions().Select(o => o.Type));

        internal override void Display()
        {
            if (!IsActive)
            {
                // Closing the log ends the pause-reason highlight, and with it the rows it kept past the filters.
                _highlight = null;
                return;
            }

            ImGui.SetNextWindowSize(new Vector2(800, 300), ImGuiCond.FirstUseEver);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope("GameLog", ref IsActive))
            {
                ImGui.PopStyleColor();
                if (!w.Visible)
                    return;
                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                Content();
                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
        }

        private void Content()
        {
            var galaxy = _uiState.GameClient?.Galaxy;
            var events = galaxy?.EventLog;
            int viewer = _uiState.FactionId;

            var unhidden = new List<LogEvent>(events?.Count ?? 0);
            if (events != null)
                foreach (var e in events)
                    if (!HidenEvents.Contains(e.EventType) || IsHighlighted(e))
                        unhidden.Add(e);

            // The selection narrows the log only when asked: its chip shows when it has rows here.
            var selected = _uiState.LastClickedEntity;
            int selectedRows = selected == null ? 0 : unhidden.Count(e => e.EntityId == selected.Id || (e.EntityName != null && e.EntityName == selected.Name));
            if (Filter.Entity != null && unhidden.All(e => e.EntityName != Filter.Entity))
                Filter.Entity = null;

            Toolbar(unhidden, selected, selectedRows, viewer);

            // Topic first, then the filter's search, entity and combat categories; rows behind the pause reason stay in.
            var topical = _topic switch
            {
                Topic.All => unhidden,
                Topic.NeedsYou => unhidden.Where(e => Severity(e.EventType) != null || IsHighlighted(e)).ToList(),
                _ => unhidden.Where(e => TopicOf(e.EventType) == _topic || IsHighlighted(e)).ToList(),
            };
            if (_topic != Topic.Combat)
            {
                // The combat categories only narrow the Combat topic.
                var keep = new HashSet<LogCategory>(Filter.Hidden);
                Filter.Hidden.Clear();
                var shownAll = Filter.Apply(topical, viewer, IsHighlighted);
                Filter.Hidden.UnionWith(keep);
                topical = shownAll;
            }
            else
                topical = Filter.Apply(topical, viewer, IsHighlighted);

            ForcedNote(topical, viewer);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8));
            if (ImGui.BeginChild("##log-rows", Vector2.Zero, ImGuiChildFlags.AlwaysUseWindowPadding))
            {
                if (events == null || events.Count == 0)
                    Kit.Small("Nothing has happened yet. Surveys, research, production and the like report here as the clock runs.", Kit.Faint);
                else if (topical.Count == 0)
                {
                    Kit.Small(_topic == Topic.NeedsYou ? "Nothing needs you: no shortage, failure or loss in the log." : "Nothing here matches.", Kit.Faint);
                    if (_topic != Topic.All || Filter.IsActive)
                    {
                        ImGui.SameLine(0, 10);
                        if (Kit.Button("Show everything##log-clear", Kit.Tone.Ghost))
                        {
                            _topic = Topic.All;
                            Filter.Clear();
                        }
                    }
                }
                else
                    Rows(topical, galaxy!);
            }
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        // ---- Toolbar -------------------------------------------------------------------------------------------------

        private void Toolbar(List<LogEvent> all, EntityState? selected, int selectedRows, int viewer)
        {
            Kit.Label("Log", Kit.Text, Kit.BodyPx + 2);
            ImGui.SameLine(0, 12);
            ImGui.SetNextItemWidth(200);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.InputTextWithHint("##log-search", "Search the log", ref Filter.Search, 128);
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();

            foreach (var (topic, label, _) in Topics)
            {
                int n = topic switch
                {
                    Topic.All => all.Count,
                    Topic.NeedsYou => all.Count(e => Severity(e.EventType) != null),
                    _ => all.Count(e => TopicOf(e.EventType) == topic),
                };
                if (n == 0 && topic is not (Topic.All or Topic.NeedsYou) && _topic != topic)
                    continue;
                ImGui.SameLine(0, 6);
                Vector4? colour = topic == Topic.NeedsYou && n > 0 ? Kit.Warning : null;
                if (Kit.Chip($"{label}##log-topic-{topic}", _topic == topic, n, colour))
                    _topic = _topic == topic && topic != Topic.All ? Topic.All : topic;
            }

            // The selection, one chip away.
            if (Filter.Entity != null || (selected != null && selectedRows > 0))
            {
                ImGui.SameLine(0, 14);
                string name = Filter.Entity ?? selected!.Name;
                bool on = Filter.Entity != null;
                if (Kit.Chip($"Only {name}##log-only", on, on ? all.Count(e => e.EntityName == Filter.Entity) : selectedRows, Kit.Accent))
                    Filter.Entity = on ? null : selected!.Name;
                Kit.Tip(on ? "Show every row again." : $"Only the rows about {name}, the selection.");
            }

            // Right: hit replays (a dev tool, when present) and what pauses the game.
            float pauseW = Kit.Measure("Pause on", Kit.BodyPx).X + Kit.BodyPx + 32;
            bool replays = _uiState.DevTools.Exists(t => t.Key == "damage-replay");
            float replayW = replays ? Kit.Measure("Hit replays", Kit.BodyPx).X + 32 + 8 : 0;
            ImGui.SameLine();
            Kit.RightAlign(pauseW + replayW);
            if (replays)
            {
                if (Kit.Button("Hit replays##log-replays", Kit.Tone.Ghost))
                    _uiState.ToggleDevTool("damage-replay");
                Kit.Tip("Recent hits on ships you own or can see, replayed top-down.");
                ImGui.SameLine(0, 8);
            }
            if (Kit.Button("Pause on##log-pause", Kit.Tone.Secondary, Kit.Glyph.Bell))
                ImGui.OpenPopup("##log-pause-popup");
            Kit.Tip("What stops the clock when it happens. A row's bell sets its own kind too.");
            PausePopup();

            // Under Combat: its own narrower chips (detections, point defence, fire in and out).
            if (_topic == Topic.Combat)
            {
                Kit.Small("Show", Kit.Faint);
                foreach (var category in LogFilter.Categories)
                {
                    ImGui.SameLine(0, 6);
                    bool shown = !Filter.Hidden.Contains(category);
                    int n = all.Count(e => TopicOf(e.EventType) == Topic.Combat && LogFilter.CategoryOf(e, viewer) == category);
                    if (Kit.Chip($"{LogFilter.Label(category)}##log-cat-{category}", shown, n))
                    {
                        if (shown) Filter.Hidden.Add(category);
                        else Filter.Hidden.Remove(category);
                    }
                    Kit.Tip(LogFilter.Tooltip(category));
                }
            }
        }

        private void PausePopup()
        {
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 12));
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            if (ImGui.BeginPopup("##log-pause-popup"))
            {
                Kit.Label("Pause the game when", Kit.Text, Kit.BodyPx + 1);
                foreach (var (group, items) in PauseGroups)
                {
                    Kit.Eyebrow(group);
                    foreach (var (type, label) in items)
                    {
                        bool halt = PausesOn(type);
                        if (ImGui.Checkbox($"{label}###halt-{type}", ref halt))
                            SetPause(type, halt);
                        if (type == "ContactGained")
                        {
                            Kit.Tip("A contact never seen before that is not a friend's: hostile, neutral or unowned.");
                            ImGui.BeginDisabled(!PausesOn(type));
                            ImGui.Indent(24);
                            ContactPauseOption(ContactTraits.Friendly, "Also friendly and allied contacts", "Contacts of factions you are Friendly or Allied with. One that shares its ship positions with you is never logged as a new contact.");
                            ImGui.Unindent(24);
                            ImGui.EndDisabled();
                        }
                    }
                }
                ImGui.EndPopup();
            }
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        void ContactPauseOption(ContactTraits trait, string label, string tip)
        {
            bool pause = ContactPauses.HasFlag(trait);
            if (ImGui.Checkbox($"{label}###halt-contact-{trait}", ref pause))
                _uiState.GameClient?.SubmitCommandAsync(new SetContactPauseCommand(_uiState.FactionId, trait, pause));
            Kit.Tip(tip);
        }

        void SetPause(string type, bool halt)
            => _uiState.GameClient?.SubmitCommandAsync(new SetEventHaltCommand(_uiState.FactionId, type, halt));

        /// <summary>A line over the rows when the pause reason keeps rows the filters hide, with a way to let them go.</summary>
        private void ForcedNote(List<LogEvent> shown, int viewer)
        {
            if (_highlight == null)
                return;
            int forced = shown.Count(e => IsHighlighted(e) && (!Filter.Shows(e, viewer) || (_topic != Topic.All && TopicOf(e.EventType) != _topic)));
            if (forced == 0)
                return;
            Kit.Small(forced == 1
                ? "The row behind the pause is shown although your filters hide it."
                : $"The {forced} rows behind the pause are shown although your filters hide them.", Kit.Accent);
            ImGui.SameLine(0, 8);
            if (Kit.Button("Dismiss##pause-forced", Kit.Tone.Ghost))
                _highlight = null;
        }

        // ---- Rows ----------------------------------------------------------------------------------------------------

        /// <summary>Event types whose runs fold into one row (<see cref="LogRuns"/>).</summary>
        internal static readonly HashSet<string> FoldedTypes = new() { "MissileShotDown", "ContactGained", "SOIChanged" };

        /// <summary>The folded row's text: "12 missile shoot-downs", "8 new contacts".</summary>
        internal static string RunSummary(string eventType, int count) => eventType switch
        {
            "MissileShotDown" => $"{count} missile shoot-downs",
            "ContactGained" => $"{count} new contacts",
            SeenAgainGroup => $"{count} contacts seen again",
            "SOIChanged" => $"{count} crossings from one body's pull to another's",
            _ => $"{count} entries",
        };

        const string SeenAgainGroup = "ContactSeenAgain";
        readonly HashSet<string> _openRuns = new();
        float _whereW;

        /// <summary>Newest first, a header for each day; a run of shoot-downs or contacts folds into one row.</summary>
        private void Rows(List<LogEvent> shown, IClientGalaxy galaxy)
        {
            var newestFirst = Enumerable.Reverse(shown).ToList();
            // The where column: as wide as the longest name shown, within limits.
            float longest = 0;
            foreach (var name in newestFirst.Select(e => e.EntityName).Where(n => !string.IsNullOrEmpty(n)).Distinct())
                longest = MathF.Max(longest, Kit.Measure(name!, Kit.SmallPx + 1).X);
            _whereW = longest > 0 ? Math.Clamp(longest + 18, 60, 200) : 0;
            DateTime? day = null;
            foreach (var run in LogRuns.Split(newestFirst, e => FoldedTypes.Contains(e.EventType)
                ? (e.EventType == "ContactGained" && e.ContactTraits.HasFlag(Pulsar4X.Api.ContactTraits.Known) ? SeenAgainGroup : e.EventType)
                : null))
            {
                var first = newestFirst[run.Start];
                if (day != first.StarDate.Date)
                {
                    day = first.StarDate.Date;
                    if (run.Start > 0) ImGui.Dummy(new Vector2(0, 2));
                    Kit.Eyebrow(DateDisplay.FormatDate(first.StarDate));
                }
                if (run.Group == null)
                {
                    Row(first, galaxy);
                    continue;
                }
                string key = run.Group + first.StarDate.Ticks;
                bool highlighted = false;
                for (int i = run.Start; i < run.Start + run.Count && !highlighted; i++)
                    highlighted = IsHighlighted(newestFirst[i]);
                if (highlighted && _scrollToHighlight)
                    _openRuns.Add(key);
                bool open = _openRuns.Contains(key);
                var last = newestFirst[run.Start + run.Count - 1];
                if (FoldRow(key, run.Group, run.Count, last.StarDate, first.StarDate, open))
                {
                    if (!_openRuns.Remove(key))
                        _openRuns.Add(key);
                }
                if (open)
                {
                    ImGui.Indent(24);
                    for (int i = run.Start; i < run.Start + run.Count; i++)
                        Row(newestFirst[i], galaxy);
                    ImGui.Unindent(24);
                }
            }
        }

        static string Time(DateTime t) => t.ToString("HH:mm");

        /// <summary>The row's text: a contact seen more than once also says how many times and when it was last seen.</summary>
        internal static string DisplayMessage(LogEvent e)
            => e.EventType == "ContactGained" && e.SightingCount > 1
                ? $"{e.Message} Seen {e.SightingCount} times. Last seen {DateDisplay.FormatDateTime(e.StarDate)}."
                : e.Message;

        private bool FoldRow(string key, string type, int count, DateTime from, DateTime to, bool open)
        {
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            bool clicked = ImGui.InvisibleButton($"##fold-{key}", new Vector2(w, 26));
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (hovered)
                dl.AddRectFilled(p - new Vector2(6, 0), p + new Vector2(w + 6, 26), Kit.U32(Kit.SurfaceHover), 6);
            Kit.TextAt(p + new Vector2(0, 5), Time(to), Kit.Faint, Kit.SmallPx + 1);
            Kit.DrawGlyph(dl, open ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, p + new Vector2(62, 13), 10, Kit.U32(Kit.Muted));
            string span = Time(from) == Time(to) ? "" : $", {Time(from)} to {Time(to)}";
            Kit.TextAt(p + new Vector2(78, 4), RunSummary(type, count) + span, Kit.Text, Kit.BodyPx);
            Kit.TextAt(p + new Vector2(78 + Kit.Measure(RunSummary(type, count) + span, Kit.BodyPx).X + 10, 6), open ? "click to fold" : "click to list them", Kit.Faint, Kit.SmallPx);
            return clicked;
        }

        /// <summary>One event: time, a topic glyph (in colour when it needs you), where, what happened, the bell, and the fix.</summary>
        private void Row(LogEvent e, IClientGalaxy galaxy)
        {
            ImGui.PushID($"{e.StarDate.Ticks}-{e.EventType}-{e.EntityId}-{e.Message.GetHashCode()}");
            bool highlighted = IsHighlighted(e);
            var severity = Severity(e.EventType);
            var topic = TopicOf(e.EventType);
            var action = ActionFor(e, galaxy);
            bool pausable = Pausable.Contains(e.EventType);

            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            float actionW = action is { } a ? Kit.Measure(a.Label, Kit.SmallPx + 1).X + 34 : 0;
            float rightW = actionW + (pausable ? 30 : 0) + 8;
            const float timeW = 50, glyphW = 28;
            float textX = timeW + glyphW;
            string where = e.EntityName ?? "";
            // A fixed column for where, so every message starts at one x; the message drops the name when it leads with it.
            float whereW = _whereW;
            string message = DisplayMessage(e);
            if (where.Length > 0 && message.StartsWith(where + " ", StringComparison.Ordinal))
                message = message.Substring(where.Length + 1);
            float msgW = MathF.Max(80, w - textX - whereW - rightW);

            // Height: the message wraps in its column.
            ImGui.PushFont(Styles.MediumFont, Kit.BodyPx);
            float msgH = ImGui.CalcTextSize(message, false, msgW).Y;
            ImGui.PopFont();
            float h = MathF.Max(30, msgH + 10);

            var dl = ImGui.GetWindowDrawList();
            bool hovered = ImGui.IsMouseHoveringRect(p - new Vector2(6, 0), p + new Vector2(w + 6, h));
            if (highlighted)
                dl.AddRectFilled(p - new Vector2(6, 0), p + new Vector2(w + 6, h), Kit.U32(Kit.Alpha(Kit.Accent, 0.12f)), 6);
            else if (hovered)
                dl.AddRectFilled(p - new Vector2(6, 0), p + new Vector2(w + 6, h), Kit.U32(Kit.SurfaceHover), 6);
            if (severity is { } sev)
                dl.AddRectFilled(p + new Vector2(-6, 4), p + new Vector2(-3, h - 4), Kit.U32(sev), 2);

            Kit.TextAt(p + new Vector2(0, 7), Time(e.StarDate), Kit.Faint, Kit.SmallPx + 1);
            var glyph = Topics.First(t => t.Topic == topic).Glyph;
            if (topic == Topic.All || topic == Topic.Other) glyph = Kit.Glyph.Menu;
            Kit.DrawGlyph(dl, severity != null ? Kit.Glyph.Warning : glyph, p + new Vector2(timeW + 8, 14), 13, Kit.U32(severity ?? Kit.Muted));
            if (ImGui.IsMouseHoveringRect(p + new Vector2(timeW, 0), p + new Vector2(timeW + glyphW, h)))
                PlainText.Tooltip(FriendlyLabel(e.EventType) + (e.FactionName != null ? $" · {e.FactionName}" : ""));

            bool research = ResearchWindow.IsLabEvent(e.EventType);
            // Where: the entity, one click to it on the map, or to the lab for research.
            if (where.Length > 0)
            {
                ImGui.SetCursorScreenPos(p + new Vector2(textX, 4));
                bool canGo = research || (e.EntityId != null && e.SystemId != null && galaxy.GetSystem(e.SystemId)?.GetEntity(e.EntityId.Value) != null);
                ImGui.InvisibleButton("##where", new Vector2(whereW - 10, 20));
                bool whereHover = ImGui.IsItemHovered();
                if (ImGui.IsItemClicked() && canGo)
                {
                    if (research)
                        ResearchWindow.GetInstance().OpenFromEvent(e.EventType, e.EntityId, e.StarDate, e);
                    else
                        Navigation.Focus(e.EntityId!.Value, e.SystemId!);
                }
                if (whereHover && canGo)
                    PlainText.Tooltip(research ? "Open Research at this lab." : $"Show {where} on the map.");
                Kit.TextFit(p + new Vector2(textX, 6), where, whereW - 10, canGo && whereHover ? Kit.Accent : Kit.Muted, Kit.SmallPx + 1);
            }

            // What happened, wrapped.
            if (research)
            {
                ImGui.SetCursorScreenPos(p + new Vector2(textX + whereW, 0));
                if (ImGui.InvisibleButton("##research-entry", new Vector2(msgW, h)))
                    ResearchWindow.GetInstance().OpenFromEvent(e.EventType, e.EntityId, e.StarDate, e);
                if (ImGui.IsItemHovered())
                    PlainText.Tooltip("Open Research at this lab.");
            }
            ImGui.PushFont(Styles.MediumFont, Kit.BodyPx);
            dl.AddText(Styles.MediumFont, Kit.BodyPx, p + new Vector2(textX + whereW, 5), Kit.U32(severity ?? Kit.Text), message, msgW);
            ImGui.PopFont();

            // Right: the bell, then the fix.
            float x = p.X + w - rightW + 8;
            if (pausable)
            {
                ImGui.SetCursorScreenPos(new Vector2(x, p.Y + 3));
                bool on = PausesOn(e.EventType);
                if (Kit.IconButton("bell", Kit.Glyph.Bell, on ? $"The game pauses on {FriendlyLabel(e.EventType).ToLowerInvariant()}. Click to stop." : $"Pause the game whenever: {FriendlyLabel(e.EventType).ToLowerInvariant()}.",
                        on ? Kit.Accent : (hovered ? Kit.Muted : Kit.Alpha(Kit.Faint, 0.6f)), 24))
                    SetPause(e.EventType, !on);
                x += 30;
            }
            if (action is { } act)
            {
                ImGui.SetCursorScreenPos(new Vector2(x, p.Y + 2));
                if (ActionButton(act.Label, hovered))
                    act.Go();
            }

            if (highlighted && _scrollToHighlight)
            {
                ImGui.SetCursorScreenPos(p);
                ImGui.SetScrollHereY(0.3f);
                _scrollToHighlight = false;
            }
            ImGui.SetCursorScreenPos(p);
            ImGui.Dummy(new Vector2(w, h));
            ImGui.PopID();
        }

        /// <summary>A small text button with a chevron: quiet until the row is hovered.</summary>
        static bool ActionButton(string label, bool rowHovered)
        {
            float tw = Kit.Measure(label, Kit.SmallPx + 1).X;
            var size = new Vector2(tw + 30, 24);
            var p = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton("##act", size);
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (hovered || rowHovered)
                dl.AddRectFilled(p, p + size, Kit.U32(hovered ? Kit.Alpha(Kit.Accent, 0.22f) : Kit.Sunken), 7);
            var colour = hovered ? Kit.Text : rowHovered ? Kit.Accent : Kit.Muted;
            Kit.TextAt(p + new Vector2(10, 4), label, colour, Kit.SmallPx + 1);
            Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, p + new Vector2(tw + 20, 12), 9, Kit.U32(colour));
            return clicked;
        }

        // ---- What a row offers -----------------------------------------------------------------------------------------

        /// <summary>
        /// The one thing to do about an event, named by its verb: the window that holds the fix, at the place it happened,
        /// else the thing on the map. Null when there is nothing to go to.
        /// </summary>
        private (string Label, Action Go)? ActionFor(LogEvent e, IClientGalaxy galaxy)
        {
            var entity = e.EntityId is { } id && e.SystemId != null ? galaxy.GetSystem(e.SystemId)?.GetEntity(id) : null;
            string? systemId = e.SystemId;
            int? entityId = entity?.Id;
            bool ship = entity?.Kind == BodyKind.Ship;
            bool colony = entity?.Kind == BodyKind.Colony;

            switch (e.EventType)
            {
                case "ResearchCompleted" or "TechnologyQueued" or "TechnologyRemovedFromQueue" or "TechnologyMovedInQueue" or "TechnologyFundingChanged"
                    or "TechnologyLabScientistAssigned" or "TechnologyLabScientistUnassigned" or "ScientistAssignedToLab" or "ScientistUnassignedFromLab":
                {
                    string label = ResearchWindow.LabOfEvent(galaxy, e.EventType, e.EntityId, e.StarDate, e) != null ? "Open the lab" : "Open research";
                    return (label, () => ResearchWindow.GetInstance().OpenFromEvent(e.EventType, e.EntityId, e.StarDate, e));
                }
                case "ProductionCompleted" when colony || entity?.HasView<IndustryView>() == true:
                    return ("Open production", () => ProductionPanel.GetInstance().Open(entityId, systemId));
                case "PowerShortage" or "PlantOutOfFuel" or "PowerRestored":
                    return entityId != null ? ("Open power", () => PowerPanel.GetInstance().Open(entityId)) : null;
                case "SupplyWarning" or "SupplyShortage" when colony:
                    return ("Open stock", () => StockPanel.GetInstance().Open(entityId));
                case "PopulationStarved" or "PopulationLeft" or "PopulationChanged" when colony:
                    return ("Open workforce", () => PeoplePanel.GetInstance().OpenWorkforce(entityId!.Value));
                case "MarketTradeSettled" or "MarketTradesSummary" when colony:
                    return ("Open market", () => MarketPanel.GetInstance().Open(entityId));
                case "BudgetDay":
                    return ("Open finance", () => LedgerWindow.GetInstance().SetActive(true));
                case "GeoSurveyCompleted" or "MineralsLocated":
                    return entityId != null && !ship ? ("Open mining", () => MiningPanel.GetInstance().Open(entityId)) : ("Open surveys", () => MiningPanel.GetInstance().OpenSurvey());
                case "OfficerPromoted" or "CrewGraduated":
                    return ("Open people", () => PeoplePanel.GetInstance().OpenRoster());
                case "ColonyAdministratorAssigned" or "ColonyAdministratorUnassigned" or "AdministratorAssignedToColony" or "AdministratorUnassignedFromColony":
                    return ("Open leadership", () => PeoplePanel.GetInstance().Open(workforce: false));
                case "ShipUnderCrewed" or "LifeSupportFailing" or "CrewTransferred" when ship:
                    return ("Open the ship", () => FleetWindow.GetInstance().OrderShip(entityId!.Value));
            }
            if (ship)
                return ("Open the ship", () => FleetWindow.GetInstance().OrderShip(entityId!.Value));
            if (colony && TopicOf(e.EventType) == Topic.Economy)
                return ("Open production", () => ProductionPanel.GetInstance().Open(entityId, systemId));
            if (entity != null)
                return ("Show on map", () => Navigation.Focus(entityId!.Value, systemId!));
            return null;
        }
    }
}

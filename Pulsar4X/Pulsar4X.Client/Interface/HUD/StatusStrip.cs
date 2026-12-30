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
    /// The bar across the whole top of the screen, the Navigator under it on the right. Left: the game menu, back and
    /// forward, and where the map is (the breadcrumb). Centre: the clock, the one thing every player watches. Right: the
    /// four numbers that say whether anything needs you (funds, labs, alerts, comms), Go to, and the log and map tools.
    /// Normal state is grey; a colour always comes with words that say what is wrong. See docs/design/ui-status-strip.md.
    /// </summary>
    public class StatusStrip : UniquePulsarGuiWindow<StatusStrip>
    {
        /// <summary>Screen y of the strip's bottom edge, for the windows laid out under it.</summary>
        internal static float Bottom { get; private set; }

        internal const float Height = 56f;
        const float Pad = 12f;
        const float Gap = 20f;
        const int HistoryLimit = 50;

        readonly List<(string SystemId, int? EntityId)> _back = new();
        readonly List<(string SystemId, int? EntityId)> _forward = new();
        (string SystemId, int? EntityId)? _current;
        bool _jumping;
        string _crumbFilter = "";

        private StatusStrip()
        {
            _flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
                | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
                | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground;
        }

        internal static StatusStrip GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<StatusStrip>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new StatusStrip());
        }

        /// <summary>One of the four numbers on the right: what it is, its value, and how it is drawn.</summary>
        sealed record Metric(string Id, Kit.Glyph Glyph, string Label, string Value, Vector4 Tone, bool Abnormal, string Tip, Action Click, bool Open = false);

        internal override void Display()
        {
            if (!IsActive || !_uiState.IsGameLoaded)
            {
                Bottom = 0;
                return;
            }
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            TrackHistory();

            var work = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(work.WorkPos);
            ImGui.SetNextWindowSize(new Vector2(work.WorkSize.X, Height));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            using (var w = Window.Scope("###status-strip", _flags))
            {
                ImGui.PopStyleVar(2);
                if (!w.Visible) return;
                Kit.PushBody();
                Draw(galaxy, work.WorkPos, work.WorkSize.X);
                Kit.PopFont();
                Bottom = work.WorkPos.Y + Height;
            }
        }

        private void Draw(IClientGalaxy galaxy, Vector2 origin, float width)
        {
            var dl = ImGui.GetWindowDrawList();
            var max = origin + new Vector2(width, Height);
            // A faint lift at the top, a hairline at the bottom: it reads as the frame, not as one more window.
            dl.AddRectFilledMultiColor(origin, max, Kit.U32(Kit.Surface), Kit.U32(Kit.Surface), Kit.U32(Kit.Canvas), Kit.U32(Kit.Canvas));
            dl.AddLine(new Vector2(origin.X, max.Y - 1), new Vector2(max.X, max.Y - 1), Kit.U32(Kit.Line), 1f);

            float cy = origin.Y + Height * 0.5f;
            var metrics = Metrics(galaxy);

            // Right group first, so the clock and breadcrumb know the room left. It gives up its labels, then the
            // search field's text, before it squeezes the clock.
            var clock = TimeControl.GetInstance();
            clock.SyncFromGame(); // a loaded save's step length, once the galaxy has it
            float clockW = ClockWidth(clock);
            float leftFixed = Pad + 36 + 10 + 30 * 2 + 4 + 12;
            bool labels = true, searchText = true;
            float RightWidth() => metrics.Sum(m => MetricWidth(m, labels)) + Gap + SearchWidth(searchText) + 12 + ToolsWidth + Pad;
            if (leftFixed + 220 + clockW + Gap * 2 + RightWidth() > width) labels = false;
            if (leftFixed + 220 + clockW + Gap * 2 + RightWidth() > width) searchText = false;
            float rightStart = origin.X + width - RightWidth();

            // Left: menu, history, breadcrumb.
            float x = origin.X + Pad;
            if (StripButton("strip-menu", new Vector2(x, cy - 18), new Vector2(36, 36), Kit.Glyph.Menu, "Game menu: save, load, settings, quit (Esc)", MainMenuItems.GetInstance().GetActive()))
                MainMenuItems.GetInstance().ToggleActive();
            x += 36 + 10;
            DisplayHistoryButtons(new Vector2(x, cy - 15));
            x += 30 * 2 + 4 + 12;

            // Centre: the clock, centred on the screen unless the breadcrumb's minimum or the right group pushes it.
            float clockX = origin.X + (width - clockW) * 0.5f;
            clockX = MathF.Min(clockX, rightStart - Gap - clockW);
            clockX = MathF.Max(clockX, x + 220);
            DisplayBreadcrumb(galaxy, new Vector2(x, cy - 15), clockX - Gap - x);
            DisplayClock(clock, galaxy, new Vector2(clockX, origin.Y + 6), clockW);

            // Right: the numbers, Go to, the tools.
            float rx = rightStart;
            for (int i = 0; i < metrics.Count; i++)
            {
                float mw = MetricWidth(metrics[i], labels);
                if (i > 0)
                    dl.AddLine(new Vector2(rx, cy - 12), new Vector2(rx, cy + 12), Kit.U32(Kit.Line), 1f);
                DrawMetric(metrics[i], new Vector2(rx, origin.Y + 6), new Vector2(mw, Height - 12), labels, galaxy);
                rx += mw;
            }
            rx += Gap;
            DisplaySearch(new Vector2(rx, cy - 16), SearchWidth(searchText), searchText);
            rx += SearchWidth(searchText) + 12;
            DisplayTools(new Vector2(rx, cy - 18));
        }

        // ---- Buttons ------------------------------------------------------------------------------------------------

        /// <summary>A square glyph button for the strip: quiet until hovered, tinted with the accent while its window is open.</summary>
        private static bool StripButton(string id, Vector2 pos, Vector2 size, Kit.Glyph glyph, string tip, bool open = false, bool enabled = true, float glyphSize = 16f)
        {
            ImGui.SetCursorScreenPos(pos);
            bool clicked = ImGui.InvisibleButton(id, size) && enabled;
            bool hover = ImGui.IsItemHovered() && enabled;
            bool held = ImGui.IsItemActive() && enabled;
            var dl = ImGui.GetWindowDrawList();
            if (open)
            {
                dl.AddRectFilled(pos, pos + size, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.24f : 0.16f)), 8f);
                dl.AddRect(pos, pos + size, Kit.U32(Kit.Alpha(Kit.Accent, 0.45f)), 8f, ImDrawFlags.None, 1f);
            }
            else if (hover)
                dl.AddRectFilled(pos, pos + size, Kit.U32(held ? Kit.Line : Kit.SurfaceHover), 8f);
            var ink = !enabled ? Kit.Alpha(Kit.Faint, 0.5f) : open ? Kit.Accent : hover ? Kit.Text : Kit.Muted;
            Kit.DrawGlyph(dl, glyph, pos + size * 0.5f, glyphSize, Kit.U32(ink));
            Kit.Tip(tip);
            return clicked;
        }

        // ---- The clock ----------------------------------------------------------------------------------------------

        const float StatusWidth = 200f;

        private static float ClockWidth(TimeControl clock)
            => 6 + 34 + 12 + StatusWidth + 8 + 30 + 6 + StepChipWidth(clock) + 6;

        private static float StepChipWidth(TimeControl clock) => Kit.Measure(clock.StepLengthText, Kit.SmallPx + 1).X + 16 + 14 + 22;

        /// <summary>
        /// Play or pause (the call to action while paused), the date, a line that says what time is doing and why it
        /// stopped, step once, and the step length, whose chip opens the speed settings.
        /// </summary>
        private void DisplayClock(TimeControl clock, IClientGalaxy galaxy, Vector2 pos, float width)
        {
            var time = galaxy.Time;
            bool running = time?.IsRunning ?? false;
            bool stopping = time?.IsStopping ?? false;
            var date = time?.GameDateTime ?? default;
            var size = new Vector2(width, Height - 12);
            var dl = ImGui.GetWindowDrawList();
            var reason = running ? null : galaxy.Faction?.PauseReason;
            bool busy = clock.StepProgress(out float fraction, out string progress);

            dl.AddRectFilled(pos, pos + size, Kit.U32(Kit.Sunken), 12f);
            dl.AddRect(pos, pos + size, Kit.U32(running ? Kit.Alpha(Kit.Success, 0.45f) : reason != null ? Kit.Alpha(Kit.Warning, 0.45f) : Kit.Line), 12f, ImDrawFlags.None, 1f);

            // Play / pause: a filled accent disc while paused (the thing to press), a quiet one with a turning arc while running.
            var centre = pos + new Vector2(6 + 17, size.Y * 0.5f);
            ImGui.SetCursorScreenPos(centre - new Vector2(17));
            bool pressed = ImGui.InvisibleButton("clock-play", new Vector2(34)) && !stopping;
            bool hover = ImGui.IsItemHovered();
            if (running)
            {
                dl.AddCircleFilled(centre, 17, Kit.U32(hover ? Kit.Line : Kit.SurfaceHover), 32);
                float a = (float)(ImGui.GetTime() * 2.4 % (Math.PI * 2));
                dl.PathArcTo(centre, 16, a, a + MathF.PI * 0.6f, 16);
                dl.PathStroke(Kit.U32(Kit.Success), ImDrawFlags.None, 2.2f);
                Kit.DrawGlyph(dl, Kit.Glyph.Pause, centre, 14, Kit.U32(stopping ? Kit.Faint : Kit.Text));
            }
            else
            {
                var fill = hover ? Vector4.Lerp(Kit.Accent, Vector4.One, 0.15f) : Kit.Accent;
                dl.AddCircleFilled(centre, 17, Kit.U32(fill), 32);
                Kit.DrawGlyph(dl, Kit.Glyph.Play, centre + new Vector2(1.5f, 0), 15, Kit.U32(new Vector4(0.03f, 0.06f, 0.14f, 1f)));
            }
            Kit.Tip(stopping ? "Pausing when this step ends" : running ? "Pause time" : "Start time");
            if (pressed)
                clock.PausePlayPressed();

            // The date, and the line under it.
            float tx = pos.X + 6 + 34 + 12;
            string dateText = DateDisplay.FormatDate(date);
            Kit.TextAt(new Vector2(tx, pos.Y + 4), dateText, Kit.Text, Kit.TitlePx);
            if (clock.ShowsTimeOfDay)
                Kit.TextAt(new Vector2(tx + Kit.Measure(dateText, Kit.TitlePx).X + 8, pos.Y + 6), DateDisplay.FormatTime(date), Kit.Muted, Kit.BodyPx);

            string status;
            Vector4 tone;
            string statusTip;
            if (busy)
            {
                status = progress;
                tone = Kit.Muted;
                statusTip = TimeControl.StepProgressTip;
            }
            else if (stopping)
            {
                status = "Pausing when this step ends";
                tone = Kit.Muted;
                statusTip = "Time stops at the end of the step it is taking.";
            }
            else if (running)
            {
                status = $"Running · {clock.StepLengthText} a step";
                tone = Kit.Success;
                statusTip = $"Time runs: each step moves the clock {clock.StepLengthText}. The chip on the right changes it.";
            }
            else if (reason != null)
            {
                status = "Stopped: " + TimeControl.PauseReasonText(reason);
                tone = Kit.Warning;
                statusTip = "Time stopped by itself: " + TimeControl.PauseReasonText(reason)
                    + (ResearchWindow.IsLabEvent(reason.EventType)
                        ? "\nClick to open Research at this lab."
                        : "\nClick to show it on the map and in the game log.");
            }
            else
            {
                status = "Paused";
                tone = Kit.Muted;
                statusTip = "Time is paused. Press play, or step once.";
            }
            var statusPos = new Vector2(tx, pos.Y + 25);
            ImGui.SetCursorScreenPos(statusPos - new Vector2(0, 2));
            if (ImGui.InvisibleButton("clock-status", new Vector2(StatusWidth, 18)) && reason != null)
                clock.PauseReasonClicked(reason);
            bool statusHover = ImGui.IsItemHovered();
            Kit.Tip(statusTip);
            if (reason != null && !running)
                Kit.DrawGlyph(dl, Kit.Glyph.Warning, statusPos + new Vector2(6, 7), 12, Kit.U32(tone));
            float indent = reason != null && !running ? 16 : 0;
            Kit.TextFit(statusPos + new Vector2(indent, 0), status, StatusWidth - indent, statusHover && reason != null ? Kit.Text : tone, Kit.SmallPx);
            if (busy)
            {
                // A thin bar along the capsule's foot: how far through the step, or a sliding piece when that is unknown.
                var a = new Vector2(pos.X + 14, pos.Y + size.Y - 4);
                float bw = size.X - 28;
                dl.AddRectFilled(a, a + new Vector2(bw, 2), Kit.U32(Kit.Line), 1f);
                if (fraction > 0)
                    dl.AddRectFilled(a, a + new Vector2(bw * fraction, 2), Kit.U32(Kit.Accent), 1f);
                else
                {
                    float t = (float)(ImGui.GetTime() * 0.6 % 1.0);
                    dl.AddRectFilled(a + new Vector2(bw * t * 0.8f, 0), a + new Vector2(bw * (t * 0.8f + 0.2f), 2), Kit.U32(Kit.Accent), 1f);
                }
            }

            // Step once: only while paused, shown faded while running so nothing moves.
            float bx = tx + StatusWidth + 8;
            if (StripButton("clock-step", new Vector2(bx, pos.Y + size.Y * 0.5f - 15), new Vector2(30, 30), Kit.Glyph.Step,
                    running ? "Step once: pause first" : $"Step once: move the clock {clock.StepLengthText}, then stop", enabled: !running && !stopping, glyphSize: 14))
                clock.OneStepPressed();

            // The step length chip.
            float cx = bx + 30 + 6;
            float cw = StepChipWidth(clock);
            var chipPos = new Vector2(cx, pos.Y + size.Y * 0.5f - 14);
            var chipSize = new Vector2(cw, 28);
            ImGui.SetCursorScreenPos(chipPos);
            if (ImGui.InvisibleButton("clock-speed", chipSize))
                ImGui.OpenPopup("##step-settings");
            if (TutorialHighlight.On)
                TutorialHighlight.Item("strip-steps");
            bool chipHover = ImGui.IsItemHovered();
            bool chipOpen = ImGui.IsPopupOpen("##step-settings");
            dl.AddRectFilled(chipPos, chipPos + chipSize, Kit.U32(chipHover || chipOpen ? Kit.SurfaceHover : Kit.Surface), 8f);
            dl.AddRect(chipPos, chipPos + chipSize, Kit.U32(chipOpen ? Kit.Alpha(Kit.Accent, 0.6f) : Kit.Line), 8f, ImDrawFlags.None, 1f);
            Kit.DrawGlyph(dl, Kit.Glyph.Clock, chipPos + new Vector2(14, 14), 12, Kit.U32(Kit.Muted));
            Kit.TextAt(chipPos + new Vector2(26, (28 - Kit.Measure("1", Kit.SmallPx + 1).Y) * 0.5f), clock.StepLengthText, Kit.Text, Kit.SmallPx + 1);
            Kit.DrawGlyph(dl, Kit.Glyph.Down, chipPos + new Vector2(cw - 12, 14), 9, Kit.U32(Kit.Muted));
            Kit.Tip($"Each step moves the clock {clock.StepLengthText}" + (time != null ? $", one every {RealTime(time.TickFrequency)} of real time" : "") + ". Click to change.");

            ImGui.SetNextWindowPos(new Vector2(chipPos.X + cw, pos.Y + size.Y + 8), ImGuiCond.Always, new Vector2(1, 0));
            PushPopupStyle();
            if (ImGui.BeginPopup("##step-settings"))
            {
                Kit.Small("TIME STEPS", Kit.Faint);
                ImGui.Dummy(new Vector2(0, 2));
                clock.DrawStepSettings();
                ImGui.EndPopup();
            }
            PopPopupStyle();
        }

        /// <summary>"250 ms", "1.5 seconds", "1 second".</summary>
        private static string RealTime(TimeSpan span)
        {
            if (span.TotalSeconds < 1)
                return $"{Math.Max(1, Math.Round(span.TotalMilliseconds)):0} ms";
            if (span.TotalSeconds < 60)
                return span.TotalSeconds == 1 ? "1 second" : $"{span.TotalSeconds:0.##} seconds";
            return TransferWindowUi.FormatDuration(span);
        }

        private static void PushPopupStyle()
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
        }

        private static void PopPopupStyle()
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(3);
        }

        // ---- The numbers on the right ----------------------------------------------------------------------------------

        const float LabelPx = 10.5f;
        const float ValuePx = 15f;

        private static float MetricWidth(Metric m, bool labels)
        {
            float text = Kit.Measure(m.Value, ValuePx).X;
            if (labels)
                text = MathF.Max(text, Kit.Measure(m.Label, LabelPx).X);
            return 10 + 28 + 10 + text + 14;
        }

        /// <summary>
        /// Funds, labs, alerts and comms. Each says in words when it is off normal ("lasts 20 days", "1 idle"), and
        /// only then takes a colour.
        /// </summary>
        private static List<Metric> Metrics(IClientGalaxy galaxy)
        {
            var list = new List<Metric>();
            if (galaxy.Faction is { } faction)
            {
                string money = Stringify.Money(faction.Funds, 0, CultureInfo.CurrentCulture);
                double? days = faction.DaysUntilBroke;
                bool negative = faction.Funds < 0;
                var tone = negative || days is < 30 ? Kit.Danger : days is < 120 ? Kit.Warning : Kit.Muted;
                string label = negative ? "FUNDS · BELOW ZERO"
                    : days is < 120 ? $"FUNDS · LAST {Finances.DaysUntilBrokeText(days).ToUpperInvariant()}"
                    : "FUNDS";
                string tip = $"{faction.Name} [{faction.Abbreviation}]";
                if (Finances.BannerText(faction) is { Length: > 0 } banner)
                    tip += "\n" + banner;
                if (Stringify.MoneyExactTip(faction.Funds, 0, CultureInfo.CurrentCulture) is { Length: > 0 } exact)
                    tip += "\nFunds " + exact;
                tip += "\nRunning costs " + Finances.RunningCostsText(faction)
                    + "\nAt that rate, with no income, the funds last " + Finances.DaysUntilBrokeText(days)
                    + "\nClick for finance";
                list.Add(new Metric("corp-funds", Kit.Glyph.Coins, label, money, tone, tone != Kit.Muted, tip,
                    () => LedgerWindow.GetInstance().SetActive(true), LedgerWindow.GetInstance().GetActive()));
            }

            var labs = Labs(galaxy);
            if (labs.Count > 0)
            {
                int busy = labs.Count(l => l.TechQueue.Count > 0);
                int idle = labs.Count - busy;
                var lines = labs.Select(lab =>
                {
                    string now = "nothing queued";
                    if (lab.TechQueue.Count > 0)
                    {
                        var tech = galaxy.Research?.Techs.FirstOrDefault(t => t.Id == lab.TechQueue[0]);
                        now = tech == null ? lab.TechQueue[0]
                            : tech.ResearchCost > 0 ? $"{tech.DisplayName} {tech.ResearchProgress * 100 / tech.ResearchCost}%" : tech.DisplayName;
                    }
                    return $"{lab.DesignName} at {lab.LocationName}: {now}";
                });
                list.Add(new Metric("research", Kit.Glyph.Flask, idle > 0 ? $"LABS · {idle} IDLE" : "LABS",
                    $"{busy} of {labs.Count} busy", idle > 0 ? Kit.Warning : Kit.Muted, idle > 0,
                    string.Join("\n", lines) + "\nClick for Research",
                    () => ResearchWindow.GetInstance().SetActive(true), ResearchWindow.GetInstance().GetActive()));
            }

            var alerts = Alerts(galaxy);
            list.Add(new Metric("alerts", Kit.Glyph.Bell, "NEEDS YOU",
                alerts.Count == 0 ? "All clear" : alerts.Count == 1 ? "1 thing" : $"{alerts.Count} things",
                alerts.Count == 0 ? Kit.Muted : Kit.Danger, alerts.Count > 0,
                alerts.Count == 0 ? "Nothing needs you right now" : string.Join("\n", alerts.Select(a => a.Text)) + "\nClick for the list; each opens where it is fixed",
                () => ImGui.OpenPopup("##alerts")));

            int unread = galaxy.Comms.UnreadCount;
            var comms = OfficerCommsWindow.GetInstance();
            list.Add(new Metric("comms", Kit.Glyph.Chat, "COMMS", unread > 0 ? $"{unread} unread" : "All read",
                unread > 0 ? Kit.Accent : Kit.Muted, unread > 0,
                "Officer Comms: briefings and reports from your administrators and captains",
                comms.ToggleActive, comms.GetActive()));
            return list;
        }

        private static List<ResearcherView> Labs(IClientGalaxy galaxy)
        {
            var labs = new List<ResearcherView>();
            foreach (var summary in galaxy.KnownSystems)
                foreach (var e in galaxy.GetSystem(summary.SystemId)?.Entities ?? Enumerable.Empty<EntitySnapshot>())
                    if (e.Relation == OwnerRelation.Owned && e.GetView<ResearcherView>() is { } lab)
                        labs.Add(lab);
            return labs;
        }

        private static void DrawMetric(Metric m, Vector2 pos, Vector2 size, bool labels, IClientGalaxy galaxy)
        {
            var dl = ImGui.GetWindowDrawList();
            ImGui.SetCursorScreenPos(pos);
            bool clicked = ImGui.InvisibleButton(m.Id, size);
            if (TutorialHighlight.On)
                TutorialHighlight.Item("strip-" + m.Id);
            bool hover = ImGui.IsItemHovered();
            var tilePos = pos + new Vector2(3, 0);
            var tileSize = size - new Vector2(6, 0);
            if (m.Open)
                dl.AddRectFilled(tilePos, tilePos + tileSize, Kit.U32(Kit.Alpha(Kit.Accent, hover ? 0.2f : 0.12f)), 10f);
            else if (hover)
                dl.AddRectFilled(tilePos, tilePos + tileSize, Kit.U32(Kit.SurfaceHover), 10f);

            // The glyph in a soft disc of its colour; a pulsing ring when something needs the player.
            var gc = pos + new Vector2(10 + 14, size.Y * 0.5f);
            var tone = m.Abnormal ? m.Tone : Kit.Faint;
            dl.AddCircleFilled(gc, 14, Kit.U32(Kit.Alpha(m.Abnormal ? m.Tone : Kit.Line, m.Abnormal ? 0.18f : 0.6f)), 24);
            if (m.Abnormal && m.Tone == Kit.Danger)
            {
                float t = (float)(ImGui.GetTime() * 0.8 % 1.0);
                dl.AddCircle(gc, 14 + t * 6, Kit.U32(Kit.Alpha(Kit.Danger, 0.5f * (1 - t))), 24, 1.5f);
            }
            Kit.DrawGlyph(dl, m.Glyph, gc, 14, Kit.U32(m.Abnormal ? m.Tone : Kit.Muted));

            float tx = pos.X + 10 + 28 + 10;
            var valueColour = m.Abnormal ? m.Tone : Kit.Text;
            if (labels)
            {
                Kit.TextAt(new Vector2(tx, pos.Y + 5), m.Label, m.Abnormal ? Kit.Alpha(m.Tone, 0.85f) : Kit.Faint, LabelPx);
                Kit.TextAt(new Vector2(tx, pos.Y + 19), m.Value, valueColour, ValuePx);
            }
            else
                Kit.TextAt(new Vector2(tx, pos.Y + (size.Y - Kit.Measure(m.Value, ValuePx).Y) * 0.5f), m.Value, valueColour, ValuePx);
            Kit.Tip(m.Tip);
            if (clicked)
                m.Click();

            if (m.Id == "alerts")
            {
                ImGui.SetNextWindowPos(new Vector2(pos.X + size.X, pos.Y + size.Y + 8), ImGuiCond.Always, new Vector2(1, 0));
                PushPopupStyle();
                if (ImGui.BeginPopup("##alerts"))
                {
                    DisplayAlertList(Alerts(galaxy));
                    ImGui.EndPopup();
                }
                PopPopupStyle();
            }
        }

        /// <summary>A problem the player can act on, where it is fixed, and how it is drawn.</summary>
        sealed record Alert(Kit.Glyph Glyph, Vector4 Tone, string Text, string Where, Action Go);

        private static void DisplayAlertList(List<Alert> alerts)
        {
            const float w = 380;
            Kit.Small("NEEDS YOU", Kit.Faint);
            ImGui.Dummy(new Vector2(0, 2));
            if (alerts.Count == 0)
            {
                Kit.Small("Nothing needs you right now.", Kit.Muted);
                return;
            }
            var dl = ImGui.GetWindowDrawList();
            foreach (var alert in alerts)
            {
                var p = ImGui.GetCursorScreenPos();
                if (ImGui.InvisibleButton("alert-" + alert.Text, new Vector2(w, 44)))
                {
                    alert.Go();
                    ImGui.CloseCurrentPopup();
                }
                bool hover = ImGui.IsItemHovered();
                if (hover)
                    dl.AddRectFilled(p, p + new Vector2(w, 44), Kit.U32(Kit.SurfaceHover), 8f);
                var gc = p + new Vector2(20, 22);
                dl.AddCircleFilled(gc, 14, Kit.U32(Kit.Alpha(alert.Tone, 0.16f)), 24);
                Kit.DrawGlyph(dl, alert.Glyph, gc, 14, Kit.U32(alert.Tone));
                Kit.TextFit(p + new Vector2(44, 5), alert.Text, w - 80, Kit.Text);
                Kit.TextFit(p + new Vector2(44, 24), "Fix in " + alert.Where, w - 80, Kit.Muted, Kit.SmallPx);
                Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, p + new Vector2(w - 18, 22), 12, Kit.U32(hover ? Kit.Text : Kit.Faint));
            }
        }

        /// <summary>
        /// Only conditions the player can act on: jobs short of an input, empty posts, colonies or ships short of power,
        /// colonies short of food or water, idle labs, ships without a captain, funds below zero, and officers' messages
        /// marked NeedsYou that are not yet acknowledged.
        /// </summary>
        private static List<Alert> Alerts(IClientGalaxy galaxy)
        {
            int shortJobs = 0, emptyPosts = 0, powerShort = 0, hungry = 0, idleLabs = 0, noCaptain = 0;
            int? powerFirst = null;
            int? captainFirst = null;
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    if (e.GetView<IndustryView>() is { } industry)
                        shortJobs += industry.ProductionLines.Sum(l => l.Jobs.Count(j => j.MissingResources || j.MissingInputs.Count > 0));
                    if (e.Kind == BodyKind.Colony && e.GetView<ColonyView>() is { } colony)
                    {
                        if (colony.HasAdministrativePost && colony.AdministratorId < 0) emptyPosts++;
                        if (colony.IndustrySeatRefusal == null && e.GetView<IndustryView>() is { IndustryHeadId: < 0 }) emptyPosts++;
                        if (colony.MarketSeatRefusal == null && e.GetView<MarketView>() != null && colony.MarketHeadId < 0) emptyPosts++;
                        if (e.GetView<ColonyNeedsView>() is { FoodShort: true } or { WaterShort: true }) hungry++;
                    }
                    if (e.GetView<ColonyPowerView>() is { } cp && cp.Generation_kW < cp.Demand_kW
                        || e.GetView<ShipPowerView>() is { } sp && sp.Generation_kW < sp.Demand_kW)
                    {
                        powerShort++;
                        powerFirst ??= e.Id;
                    }
                    if (e.GetView<ResearcherView>() is { TechQueue.Count: 0 }) idleLabs++;
                    if (e.Kind == BodyKind.Ship && e.GetView<ShipView>() is { NoCaptain: true })
                    {
                        noCaptain++;
                        captainFirst ??= e.Id;
                    }
                }
            }

            var alerts = new List<Alert>();
            if (galaxy.Faction is { Funds: < 0 })
                alerts.Add(new Alert(Kit.Glyph.Coins, Kit.Danger, "Funds are below zero", "Open finance", () => LedgerWindow.GetInstance().SetActive(true)));
            if (hungry > 0)
                alerts.Add(new Alert(Kit.Glyph.Person, Kit.Danger, Count(hungry, "colony", "colonies") + " short of food or water", "People", () => PeoplePanel.GetInstance().Open(workforce: true)));
            if (powerShort > 0)
                alerts.Add(new Alert(Kit.Glyph.Bolt, Kit.Warning, Count(powerShort, "colony or ship", "colonies or ships") + " short of power", "Power", () => PowerPanel.GetInstance().Open(powerFirst)));
            if (shortJobs > 0)
                alerts.Add(new Alert(Kit.Glyph.Gear, Kit.Warning, Count(shortJobs, "job", "jobs") + " short of an input", "Production", () => ProductionPanel.GetInstance().OpenShort()));
            if (emptyPosts > 0)
                alerts.Add(new Alert(Kit.Glyph.Person, Kit.Warning, Count(emptyPosts, "colony post", "colony posts") + " empty", "People", () => PeoplePanel.GetInstance().Open(workforce: false)));
            if (noCaptain > 0)
                alerts.Add(new Alert(Kit.Glyph.Rocket, Kit.Warning, Count(noCaptain, "ship", "ships") + " without a captain", "Fleets", () => FleetWindow.GetInstance().OrderShip(captainFirst!.Value)));
            if (idleLabs > 0)
                alerts.Add(new Alert(Kit.Glyph.Flask, Kit.Warning, Count(idleLabs, "lab", "labs") + " with nothing queued", "Research", () => ResearchWindow.GetInstance().SetActive(true)));
            // An officer's message that needs the player (a storage warning) stays here until it is acknowledged.
            foreach (var message in galaxy.Comms.Messages)
            {
                if (!message.NeedsYou || message.Dismissed)
                    continue;
                int id = message.Id;
                alerts.Add(new Alert(Kit.Glyph.Warning, Kit.Warning, message.Title, "Officer Comms", () => OfficerCommsWindow.GetInstance().OpenMessage(id)));
            }
            return alerts;

            static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";
        }

        // ---- Go to and the tools --------------------------------------------------------------------------------------

        private static float SearchWidth(bool text) => text ? 210f : 36f;

        /// <summary>Looks like a search field, opens the Ctrl+K palette.</summary>
        private static void DisplaySearch(Vector2 pos, float width, bool text)
        {
            var size = new Vector2(width, 32);
            ImGui.SetCursorScreenPos(pos);
            if (ImGui.InvisibleButton("strip-goto", size))
                CommandPalette.GetInstance().Open();
            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(pos, pos + size, Kit.U32(hover ? Kit.Surface : Kit.Sunken), 9f);
            dl.AddRect(pos, pos + size, Kit.U32(hover ? Vector4.Lerp(Kit.Line, Kit.Muted, 0.4f) : Kit.Line), 9f, ImDrawFlags.None, 1f);
            Kit.DrawGlyph(dl, Kit.Glyph.Search, pos + new Vector2(text ? 17 : width * 0.5f, 16), 14, Kit.U32(hover ? Kit.Text : Kit.Muted));
            if (text)
            {
                Kit.TextAt(pos + new Vector2(32, (32 - Kit.Measure("G", Kit.BodyPx).Y) * 0.5f), "Go to...", Kit.Faint);
                // The shortcut as a key cap.
                string key = "Ctrl K";
                var ks = Kit.Measure(key, LabelPx);
                var kp = pos + new Vector2(width - ks.X - 18, 8);
                dl.AddRectFilled(kp, kp + new Vector2(ks.X + 10, 16), Kit.U32(Kit.Surface), 4f);
                dl.AddRect(kp, kp + new Vector2(ks.X + 10, 16), Kit.U32(Kit.Line), 4f);
                Kit.TextAt(kp + new Vector2(5, (16 - ks.Y) * 0.5f), key, Kit.Muted, LabelPx);
            }
            Kit.Tip("Go to: find a function, window, system, planet, colony or ship by name (Ctrl+K)");
        }

        static readonly (string Id, Kit.Glyph Glyph, string Tip)[] _tools =
        {
            ("Log", Kit.Glyph.List, "Game log, along the bottom of the screen (F3)"),
            ("System", Kit.Glyph.Sun, "System: the objects in the system on the map"),
            ("Galaxy", Kit.Glyph.Galaxy, "Galaxy browser"),
            ("Factions", Kit.Glyph.Flag, "Factions: stance and grants"),
            ("Ruler", Kit.Glyph.Ruler, "Ruler: measure a distance on the map"),
            ("DeltaV", Kit.Glyph.Rocket, "Delta-v map: what it takes to reach each body in this system"),
        };

        static float ToolsWidth => 4 + _tools.Length * 36 + 9 + 4;

        /// <summary>The log and the map tools: toggles in one sunken tray, the log set apart by a divider.</summary>
        private static void DisplayTools(Vector2 pos)
        {
            var dl = ImGui.GetWindowDrawList();
            var size = new Vector2(ToolsWidth, 36);
            dl.AddRectFilled(pos, pos + size, Kit.U32(Kit.Sunken), 10f);
            dl.AddRect(pos, pos + size, Kit.U32(Kit.Line), 10f, ImDrawFlags.None, 1f);
            float x = pos.X + 4;
            foreach (var (id, glyph, tip) in _tools)
            {
                var (open, toggle) = Tool(id);
                bool shown = open;
                if (StripButton("tool-" + id, new Vector2(x, pos.Y + 2), new Vector2(32, 32), glyph, tip + (shown ? " (open; click to close)" : ""), shown))
                    toggle();
                x += 36;
                if (id == "Log")
                {
                    dl.AddLine(new Vector2(x + 1, pos.Y + 8), new Vector2(x + 1, pos.Y + 28), Kit.U32(Kit.Line), 1f);
                    x += 9 - 4 + 4;
                }
            }
        }

        private static (bool Open, Action Toggle) Tool(string id) => id switch
        {
            "Log" => (GameLogWindow.GetInstance().GetActive(), GameLogWindow.GetInstance().ToggleActive),
            "System" => (SystemWindow.GetInstance().GetActive(), SystemWindow.GetInstance().ToggleActive),
            "Galaxy" => (GalaxyWindow.GetInstance().GetActive(), GalaxyWindow.GetInstance().ToggleActive),
            "Factions" => (FactionStanceWindow.GetInstance().GetActive(), FactionStanceWindow.GetInstance().ToggleActive),
            "DeltaV" => (DeltaVMapWindow.GetInstance().GetActive(), DeltaVMapWindow.GetInstance().ToggleActive),
            _ => (DistanceRuler.GetInstance().GetActive(), DistanceRuler.GetInstance().ToggleActive),
        };

        // ---- History ---------------------------------------------------------------------------------

        private void TrackHistory()
        {
            var now = CurrentPlace();
            if (_current == null)
            {
                _current = now;
                return;
            }
            if (now == _current.Value)
                return;
            if (!_jumping)
            {
                _back.Add(_current.Value);
                if (_back.Count > HistoryLimit)
                    _back.RemoveAt(0);
                _forward.Clear();
            }
            _current = now;
            _jumping = false;
        }

        private static (string SystemId, int? EntityId) CurrentPlace()
        {
            string systemId = _uiState.SelectedStarSystemId;
            var selected = _uiState.LastClickedEntity;
            int? id = selected != null && selected.StarSystemId == systemId ? selected.Id : null;
            return (systemId, id);
        }

        private void DisplayHistoryButtons(Vector2 pos)
        {
            if (StripButton("nav-back", pos, new Vector2(30, 30), Kit.Glyph.ChevronLeft,
                    _back.Count > 0 ? "Back to the previous selection" : "Back: nothing before this yet", enabled: _back.Count > 0, glyphSize: 15))
                Jump(_back, _forward);
            if (StripButton("nav-forward", pos + new Vector2(34, 0), new Vector2(30, 30), Kit.Glyph.ChevronRight,
                    _forward.Count > 0 ? "Forward again" : "Forward: nothing after this", enabled: _forward.Count > 0, glyphSize: 15))
                Jump(_forward, _back);
        }

        private void Jump(List<(string SystemId, int? EntityId)> from, List<(string SystemId, int? EntityId)> to)
        {
            var target = from[^1];
            from.RemoveAt(from.Count - 1);
            if (_current is { } current)
                to.Add(current);
            _jumping = true;

            if (target.EntityId is { } id)
                Navigation.Focus(id, target.SystemId);
            else
                _uiState.SetActiveSystem(target.SystemId);
        }

        // ---- Breadcrumb ------------------------------------------------------------------------------

        /// <summary>
        /// Where the map is: the system, then the chain down to the selection. Each segment opens the others at its
        /// level. When it does not fit, the middle segments fold into "...".
        /// </summary>
        private void DisplayBreadcrumb(IClientGalaxy galaxy, Vector2 pos, float width)
        {
            string systemId = _uiState.SelectedStarSystemId;
            var system = galaxy.GetSystem(systemId);
            string systemName = galaxy.KnownSystems.FirstOrDefault(s => s.SystemId == systemId)?.Name ?? system?.Name ?? "?";

            var chain = new List<EntitySnapshot>();
            var selected = _uiState.LastClickedEntity;
            if (system != null && selected != null && selected.StarSystemId == systemId && system.GetEntity(selected.Id) is { } entity)
            {
                chain.Add(entity);
                for (int guard = 0; guard < 32; guard++)
                {
                    if (Navigation.ParentOf(chain[0]) is not { } parentId || parentId == chain[0].Id) break;
                    if (system.GetEntity(parentId) is not { } parent) break;
                    chain.Insert(0, parent);
                }
            }

            // Segment widths; fold from the second segment on until it fits.
            const float sep = 18f;
            float SegWidth(string text, bool first) => Kit.Measure(text, Kit.BodyPx).X + 16 + (first ? 20 : 0);
            var names = chain.Select(NameOf).ToList();
            float total = SegWidth(systemName, true) + names.Sum(n => SegWidth(n, false) + sep);
            int fold = 0;
            float foldWidth = SegWidth("...", false) + sep;
            while (fold < chain.Count - 1 && total > width)
            {
                total -= SegWidth(names[fold], false) + sep;
                if (fold == 0) total += foldWidth;
                fold++;
            }

            var dl = ImGui.GetWindowDrawList();
            float x = pos.X;
            float right = pos.X + width;
            if (Segment("crumb-system", systemName, true, chain.Count == 0, x, pos.Y, Kit.Glyph.Sun, right))
            {
                _crumbFilter = "";
                ImGui.OpenPopup("##crumb-systems");
            }
            Kit.Tip($"{systemName}: the system on the map. Click to pick another.");
            x += SegWidth(systemName, true);
            ImGui.SetNextWindowPos(new Vector2(pos.X, pos.Y + 38), ImGuiCond.Appearing);
            PushPopupStyle();
            if (ImGui.BeginPopup("##crumb-systems"))
            {
                var systems = galaxy.KnownSystems.OrderBy(s => s.Name).ToList();
                Kit.Small("SYSTEMS", Kit.Faint);
                FilterBox(systems.Count);
                foreach (var summary in systems)
                {
                    if (!Matches(summary.Name)) continue;
                    if (ImGui.Selectable(summary.Name, summary.SystemId == systemId))
                        _uiState.SetActiveSystem(summary.SystemId);
                }
                ImGui.EndPopup();
            }
            PopPopupStyle();

            if (system == null) return;
            for (int i = 0; i < chain.Count; i++)
            {
                if (x >= right) break;
                if (i < fold)
                {
                    if (i == 0)
                    {
                        Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, new Vector2(x + sep * 0.5f, pos.Y + 15), 10, Kit.U32(Kit.Faint));
                        x += sep;
                        Kit.TextAt(new Vector2(x + 8, pos.Y + (30 - Kit.Measure("...", Kit.BodyPx).Y) * 0.5f), "...", Kit.Faint);
                        ImGui.SetCursorScreenPos(new Vector2(x, pos.Y));
                        ImGui.Dummy(new Vector2(SegWidth("...", false), 30));
                        Kit.Tip(string.Join(" > ", names.Take(fold)));
                        x += SegWidth("...", false);
                    }
                    continue;
                }
                var node = chain[i];
                Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, new Vector2(x + sep * 0.5f, pos.Y + 15), 10, Kit.U32(Kit.Faint));
                x += sep;
                string popup = $"##crumb-{i}";
                bool last = i == chain.Count - 1;
                if (Segment($"crumb-{i}", names[i], false, last, x, pos.Y, null, right))
                {
                    _crumbFilter = "";
                    ImGui.OpenPopup(popup);
                }
                Kit.Tip(i == 0
                    ? $"{names[i]}. Click for the others at this level."
                    : $"{names[i]}, under {names[i - 1]}. Click for the others there.");
                ImGui.SetNextWindowPos(new Vector2(x, pos.Y + 38), ImGuiCond.Appearing);
                x += SegWidth(names[i], false);
                PushPopupStyle();
                if (ImGui.BeginPopup(popup))
                {
                    int? parentId = i == 0 ? null : chain[i - 1].Id;
                    var siblings = Siblings(system, parentId);
                    Kit.Small(i == 0 ? $"IN {systemName.ToUpperInvariant()}" : $"AT {names[i - 1].ToUpperInvariant()}", Kit.Faint);
                    FilterBox(siblings.Count);
                    foreach (var sibling in siblings)
                    {
                        string name = NameOf(sibling);
                        if (!Matches(name)) continue;
                        string kind = UserOrbitSettings.OrbitBodyTypeShortNames[(int)UserOrbitSettings.FromBodyKind(sibling.Kind)];
                        if (ImGui.Selectable($"{kind}  {name}###crumb-pick-{sibling.Id}", sibling.Id == node.Id))
                            Navigation.Select(sibling, systemId);
                    }
                    ImGui.EndPopup();
                }
                PopPopupStyle();
            }
        }

        /// <summary>One breadcrumb segment: a quiet text button, the current one in full white.</summary>
        private static bool Segment(string id, string text, bool first, bool current, float x, float y, Kit.Glyph? glyph, float right)
        {
            float w = Kit.Measure(text, Kit.BodyPx).X + 16 + (first ? 20 : 0);
            w = MathF.Min(w, MathF.Max(24, right - x));
            var p = new Vector2(x, y);
            ImGui.SetCursorScreenPos(p);
            bool clicked = ImGui.InvisibleButton(id, new Vector2(w, 30));
            bool hover = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            if (hover)
                dl.AddRectFilled(p, p + new Vector2(w, 30), Kit.U32(Kit.SurfaceHover), 7f);
            float tx = x + 8;
            if (glyph is { } g)
            {
                Kit.DrawGlyph(dl, g, new Vector2(tx + 7, y + 15), 14, Kit.U32(Kit.Warning));
                tx += 20;
            }
            Kit.TextFit(new Vector2(tx, y + (30 - Kit.Measure(text, Kit.BodyPx).Y) * 0.5f), text, w - (tx - x) - 6,
                current || hover ? Kit.Text : Kit.Muted);
            return clicked;
        }

        /// <summary>The bodies, colonies and ships directly under <paramref name="parentId"/>, or at the top of the system when it is null.</summary>
        private static List<EntitySnapshot> Siblings(IClientSystem system, int? parentId)
        {
            var list = new List<EntitySnapshot>();
            foreach (var e in system.Entities)
            {
                if (e.Kind == BodyKind.Unknown) continue;
                int? p = Navigation.ParentOf(e);
                bool underParent = parentId is { } pid
                    ? p == pid
                    : p == null || p == e.Id || system.GetEntity(p.Value) == null;
                if (underParent)
                    list.Add(e);
            }
            return list
                .OrderBy(e => e.Kind == BodyKind.Colony ? 0 : e.Kind == BodyKind.Ship ? 1 : 2)
                .ThenBy(e => e.GetView<OrbitView>()?.SemiMajorAxisKm ?? double.MaxValue)
                .ThenBy(NameOf)
                .ToList();
        }

        private void FilterBox(int count)
        {
            if (count <= 12) return;
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("##crumb-filter", "Filter", ref _crumbFilter, 64);
        }

        private bool Matches(string name)
            => _crumbFilter.Length == 0 || name.Contains(_crumbFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);

        private static string NameOf(EntitySnapshot e) => e.GetView<NameView>()?.Name ?? "?";
    }
}

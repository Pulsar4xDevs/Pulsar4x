using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using System.Numerics;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    public class TimeControl : UniquePulsarGuiWindow<TimeControl>
    {
        // The client reads the clock from the galaxy model and submits changes as commands; it no
        // longer touches the engine's MasterTimePulse directly.
        private TimeState? Time => _uiState.GameClient?.Galaxy.Time;

        int _timeSpanValue = 1;
        int _timeSpanType = 3;
        new ImGuiWindowFlags _flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar;

        string[] _timespanTypeSelection = new string[8]
        {
            "Milliseconds",
            "Seconds",
            "Minutes",
            "Hours",
            "Days",
            "Weeks",
            "Months",
            "Years"
        };

        bool _expanded;

        float _freqTimeSpanValue = 1f;
        int _freqSpanType = 1;

        Vector2 _iconSize = new Vector2(16, 16);
        Vector2 _windowSize = new Vector2(200, 100);
        Vector2 _windowPosition = new Vector2(0, 0);

        private TimeControl()
        {
            IsActive = true;
            ReadTimeSpan();
            ReadFreqency();
        }

        internal static TimeControl GetInstance()
        {
            if(_uiState.TryGetUniqueWindow<TimeControl>(out var window))
            {
                return window;
            }

            return _uiState.AddUniqueWindow(new TimeControl());
        }

        private void Submit(TimeControlRequest request) => _uiState.GameClient?.SetTimeControlAsync(request);

        internal override void Display()
        {
            var time = Time;
            bool isPaused = !(time?.IsRunning ?? false);
            bool isStopping = time?.IsStopping ?? false;
            var buttonTexture = isPaused ? _uiState.Img_Play() : _uiState.Img_Pause();

            ImGui.SetNextWindowSize(_windowSize, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowPos(_windowPosition, ImGuiCond.Appearing);

            using (var w = Window.Scope("TimeControl", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                ImGui.PushItemWidth(100);

                DateTime currenttime = time?.GameDateTime ?? default;

                // Small arrow button for expanding time frequency menu
                if (ImGui.ArrowButton("##expand", _expanded ? ImGuiDir.Down : ImGuiDir.Right))
                    _expanded = !_expanded;

                // Date display
                ImGui.SameLine();
                ImGui.Text(DateDisplay.FormatDate(currenttime));

                // Time span slider. Safe to change while running: SetTickLength is applied
                // at the next pulse boundary, and PeriodicTimer cannot overlap ticks.
                ImGui.SameLine();
                if (DotSlider.SliderInt("##spnSldr", ref _timeSpanValue, 1, 60, _timeSpanValue.ToString()))
                    AdjustTimeSpan();

                // Time duration combo
                ImGui.SameLine();
                if (ImGui.Combo("##spnCmbo", ref _timeSpanType, _timespanTypeSelection, _timespanTypeSelection.Length))
                    AdjustTimeSpan();

                ImGui.SameLine();

                // Simultaneous turns: the clock is the schedule's, not the player's.
                bool chunkMode = _uiState.GameClient?.Galaxy.PauseStatus?.Chunk != null;
                bool lockPlay = isStopping || chunkMode;
                if (lockPlay) ImGui.BeginDisabled();
            
                if (ImGui.ImageButton("playpause", buttonTexture.ToTextureRef(), _iconSize))
                {
                    PausePlayPressed();
                }

                if (lockPlay) ImGui.EndDisabled();

                // Step button only shown when paused; the invisible placeholder keeps the layout
                // from jumping while time runs.
                if (isPaused)
                {
                    ImGui.SameLine();
                    if (ImGui.ImageButton("onestep", _uiState.Img_OneStep().ToTextureRef(), _iconSize))
                    {
                        OneStepPressed();
                    }
                }
                else
                {
                    ImGui.SameLine();
                    ImGui.InvisibleButton("##onestep_invisbtn", _iconSize);
                }

                // Pause reason goes last on the row so a long reason only widens the window to the
                // right and never covers or displaces the play/pause and step buttons.
                if (isPaused)
                    DisplayPauseReason();

                // Shared-clock status, only when it says something a single player wouldn't know.
                DisplayMultiplayerPause();

                DisplayStepProgress(time, currenttime, isPaused, isStopping);

                //When the submenu is expanded allow the user to adjust time frequency
                if (_expanded)
                {
                    ImGui.PushItemWidth(100);
                    ImGui.Indent();
                    ImGui.Text(DateDisplay.FormatTime(currenttime, seconds: true));

                    ImGui.SameLine();
                    float freqSliderMin = _freqSpanType == 0 ? 1 : 0.001f;
                    float freqSliderMax = _freqSpanType == 0 ? 1000 : 60;
                    if (_freqTimeSpanValue > freqSliderMax)
                        freqSliderMax = _freqTimeSpanValue;
                    if (_freqTimeSpanValue > 0 && _freqTimeSpanValue < freqSliderMin)
                        freqSliderMin = _freqTimeSpanValue;

                    string freqFormat = _freqSpanType == 0 ? "%.0f" : "%.3g";
                    if (DotSlider.SliderFloatLadder("##freqSldr", ref _freqTimeSpanValue, freqSliderMin, freqSliderMax, _freqSpanType == 0, freqFormat))
                    {
                        _freqTimeSpanValue = _freqSpanType == 0
                            ? (float)Math.Round(_freqTimeSpanValue)
                            : (float)Math.Round(_freqTimeSpanValue, 3);
                        AdjustFreqency();
                    }

                    ImGui.SameLine();
                    if (ImGui.Combo("##freqCmbo", ref _freqSpanType, _timespanTypeSelection, _timespanTypeSelection.Length))
                        ReadFreqency();

                    if (_uiState.Lifecycle?.IsRemote == true)
                        DisplayTimePolicy();
                }
            
                }
            }
        }

        // Converts a (value, unit-index) pair from the combo boxes into a TimeSpan.
        private static TimeSpan ToTimeSpan(double value, int unitType) => unitType switch
        {
            0 => TimeSpan.FromMilliseconds(value),
            1 => TimeSpan.FromSeconds(value),
            2 => TimeSpan.FromMinutes(value),
            3 => TimeSpan.FromHours(value),
            4 => TimeSpan.FromDays(value),
            5 => TimeSpan.FromDays(value * 7),
            6 => TimeSpan.FromDays(value * 30),
            7 => TimeSpan.FromDays(value * 365),
            _ => TimeSpan.FromHours(value),
        };

        void AdjustTimeSpan()
        {
            Submit(new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: ToTimeSpan(_timeSpanValue, _timeSpanType)));
        }

        void ReadTimeSpan()
        {
            if (Time is not { } time) return;

            _timeSpanValue = _timeSpanType switch
            {
                0 => (int)time.TickLength.TotalMilliseconds,
                1 => (int)time.TickLength.TotalSeconds,
                2 => (int)time.TickLength.TotalMinutes,
                3 => (int)time.TickLength.TotalHours,
                4 => (int)time.TickLength.TotalDays,
                5 => (int)time.TickLength.TotalDays / 7,
                6 => (int)time.TickLength.TotalDays / 30,
                7 => (int)time.TickLength.TotalDays / 365,
                _ => _timeSpanValue,
            };
        }

        void AdjustFreqency()
        {
            Submit(new TimeControlRequest(TimeControlAction.SetTickFrequency, TickFrequency: ToTimeSpan(_freqTimeSpanValue, _freqSpanType)));
        }

        void ReadFreqency()
        {
            if (Time is not { } time) return;

            _freqTimeSpanValue = _freqSpanType switch
            {
                0 => (float)time.TickFrequency.TotalMilliseconds,
                1 => (float)time.TickFrequency.TotalSeconds,
                2 => (float)time.TickFrequency.TotalMinutes,
                3 => (float)time.TickFrequency.TotalHours,
                4 => (float)time.TickFrequency.TotalDays,
                5 => (float)time.TickFrequency.TotalDays / 7,
                6 => (float)time.TickFrequency.TotalDays / 30,
                7 => (float)time.TickFrequency.TotalDays / 365,
                _ => _freqTimeSpanValue,
            };
        }

        // A long step (an hour of a big fight) moves the date only when the whole step is done, so
        // without this the clock looks frozen. Once the date has not moved for StepBusyAfter while
        // time runs, a second row shows how far the focused system has got through the step (its own
        // sub-step clock, pushed by the server) and how long the step has taken so far.
        void DisplayStepProgress(TimeState? time, DateTime globalDate, bool isPaused, bool isStopping)
        {
            if (isPaused || time == null)
            {
                _stepClock.Reset();
                return;
            }
            if (globalDate != _stepStartDate || !_stepClock.IsRunning)
            {
                _stepStartDate = globalDate;
                _stepClock.Restart();
            }
            if (_stepClock.Elapsed < StepBusyAfter)
                return;

            string waited = TransferWindowUi.FormatDuration(_stepClock.Elapsed);
            var systemDate = _uiState.SelectedSystemTime;
            string text;
            float fraction;
            if (systemDate > globalDate && time.TickLength > TimeSpan.Zero)
            {
                var done = systemDate - globalDate;
                fraction = (float)Math.Clamp(done / time.TickLength, 0, 1);
                text = $"Processing: {TransferWindowUi.FormatDuration(done)} of {TransferWindowUi.FormatDuration(time.TickLength)} ({waited})";
            }
            else if (_stepClock.Elapsed >= time.TickFrequency + StepBusyAfter)
            {
                // The focused system is not ahead of the date (another system is still working, or none is focused): busy,
                // amount unknown. Before the tick interval has passed, the clock may just be waiting for its next tick.
                fraction = 0;
                text = $"Processing a {TransferWindowUi.FormatDuration(time.TickLength)} step ({waited})";
            }
            else
                return;
            if (isStopping)
                text += ", pausing when it ends";
            ImGui.ProgressBar(fraction, new Vector2(Math.Max(ImGui.CalcTextSize(text).X + 16, 260), 0), text);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The date moves when the whole step is done. A big fight takes longer to process;\na shorter step shows the date moving more often.");
        }

        static readonly TimeSpan StepBusyAfter = TimeSpan.FromSeconds(0.5);
        readonly System.Diagnostics.Stopwatch _stepClock = new();
        DateTime _stepStartDate;

        // "Paused: Warp exited — Endeavour arrived at Mars (and 2 more)". A plain player pause has
        // no reason and shows just "Paused". Clicking selects the entity and opens the log.
        void DisplayPauseReason()
        {
            ImGui.SameLine();
            var reason = _uiState.GameClient?.Galaxy.Faction?.PauseReason;
            if (reason == null)
            {
                ImGui.TextDisabled("Paused");
                return;
            }

            string label = reason.OrderName != null
                ? $"Order: {reason.OrderName}"
                : GameLogWindow.FriendlyLabel(reason.EventType);
            string text = $"Paused: {label} — {reason.Message}";
            if (reason.OthersCount > 0)
                text += $" (and {reason.OthersCount} more)";

            if (ImGui.Selectable($"{text}###pausereason", false, ImGuiSelectableFlags.None, ImGui.CalcTextSize(text)))
                PauseReasonClicked(reason);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show on the map and in the game log");
        }

        /// <summary>
        /// The text for the shared pause row, or null when it adds nothing (single-player, or a clock that is
        /// running). Names only who stopped the clock and who is ready: never why (that stays with the faction
        /// it happened to). Shown only with another human involved, so a lone player sees no change.
        /// </summary>
        internal static string? MultiplayerPauseText(PauseStatus? status, int myFactionId, TimeSpan? autoResumeIn = null)
        {
            if (status is not { } || !(status.IsPaused || status.Slowed)) return null;
            bool others = status.Slowed || status.Ready.Count + status.WaitingOn.Count > 1
                          || status.PausedBy.Any(p => p.FactionId != myFactionId);
            if (!others && autoResumeIn == null) return null;

            string by = status.PausedBy.Count == 0 ? "" : "stopped by " + string.Join(", ", status.PausedBy.Select(p => p.Name));
            string ready = status.ByEvent && status.WaitingOn.Count > 0
                ? "waiting on " + string.Join(", ", status.WaitingOn.Select(p => p.Name))
                : "";
            string vote = status.VotesFor is { } yes && status.VotesOf is { } of ? $"{yes} of {of} voted" : "";
            string resume = autoResumeIn is { } left
                ? (status.Slowed ? "back to full speed in " : "resumes in ") + $"{(int)Math.Max(0, left.TotalMinutes)}:{Math.Max(0, left.Seconds):00}"
                : "";
            string slowed = status.Slowed ? "slowed" : "";
            return string.Join(" — ", new[] { slowed, by, vote, ready, resume }.Where(s => s.Length > 0)) is { Length: > 0 } text ? text : "paused";
        }

        /// <summary>Time left to the server's auto-resume, from the deadline and the server's own clock reading, so a
        /// player whose clock is off still sees the right countdown. Null when there is no limit.</summary>
        internal static TimeSpan? AutoResumeIn(PauseStatus? status, DateTime localNowUtc, DateTime localAtReceiptUtc)
        {
            if (status is not { ServerNowUtc: { } serverNow } || (status.AutoResumeAtUtc ?? status.SlowedUntilUtc) is not { } at) return null;
            // Time left when the status arrived, minus what has passed here since.
            return (at - serverNow) - (localNowUtc - localAtReceiptUtc);
        }

        /// <summary>Time to the next scheduled chunk from the deadline and the server's own clock reading, corrected for the
        /// time passed here since it arrived. Null with no chunks or no scheduled time.</summary>
        internal static TimeSpan? NextChunkIn(PauseStatus? status, DateTime localNowUtc, DateTime localAtReceiptUtc)
        {
            if (status is not { Chunk.NextChunkUtc: { } at, ServerNowUtc: { } serverNow }) return null;
            return (at - serverNow) - (localNowUtc - localAtReceiptUtc);
        }

        /// <summary>The scheduled-chunk line: who has locked in (names only) and the countdown.</summary>
        internal static string ChunkText(ChunkStatus chunk, TimeSpan? nextIn)
        {
            if (chunk.Running) return "chunk running" + (chunk.CatchUpPending > 0 ? $" ({chunk.CatchUpPending} more to catch up)" : "");
            var parts = new List<string>();
            string days = chunk.GameTime.TotalDays >= 1 ? $"{chunk.GameTime.TotalDays:0.#} d" : $"{chunk.GameTime.TotalHours:0.#} h";
            if (nextIn is { } left)
            {
                var t = left < TimeSpan.Zero ? TimeSpan.Zero : left;
                parts.Add($"next {days} chunk in {(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}");
            }
            else parts.Add($"{days} chunks");
            if (chunk.Locked.Count > 0) parts.Add("locked in: " + string.Join(", ", chunk.Locked.Select(p => p.Name)));
            if (chunk.NotLocked.Count > 0) parts.Add("not yet: " + string.Join(", ", chunk.NotLocked.Select(p => p.Name)));
            return string.Join(" — ", parts);
        }

        // True when this faction can click Ready: the stop was an event halt and we haven't said so yet.
        internal static bool CanMarkReady(PauseStatus? status, int myFactionId)
            => status is { ByEvent: true } && (status.IsPaused || status.Slowed) && status.WaitingOn.Any(p => p.FactionId == myFactionId);

        // Host-only in effect: the server refuses anyone else's change and says so, which is shown here.
        string? _policyError;
        PauseStatus? _seenStatus;
        DateTime _seenAtUtc;
        int _maxPauseInput = -1, _slowPercent = -1, _slowSeconds;
        bool _chunkInit, _chunkOn, _chunkEarly;
        int _chunkDays = 30, _chunkOnEvent, _chunkCatchUp, _chunkMaxCatchUp = 5;
        string _chunkAt = "00:00", _chunkZone = TimeZoneInfo.Local.Id;
        static readonly string[] _chunkEventNames = { "ignore it", "pause until ready or timeout", "slow the clock" };
        static readonly string[] _chunkCatchUpNames = { "run all missed (capped)", "run one", "skip missed" };
        static readonly string[] _responseNames = { "stop the clock", "slow the clock" };
        static readonly string[] _triggerNames = { "Any player", "Majority", "Host only" };

        void DisplayTimePolicy()
        {
            var policy = _uiState.GameClient?.Galaxy.TimePolicy;
            if (policy == null) return;
            ImGui.Separator();
            ImGui.TextUnformatted(Pulsar4X.Client.Hosting.SmPromptModel.PolicyLine(_uiState.GameClient!.Galaxy.SmConsentPolicy));
            if (ImGui.SmallButton("SM log..."))
                Pulsar4X.Client.Interface.Menus.SmConsentWindow.GetInstance().ToggleLog();
            ImGui.Separator();
            ImGui.Text("Time policy (host)");
            bool guests = policy.GuestsMayPause;
            if (ImGui.Checkbox("Guests may pause", ref guests))
                SubmitPolicy(policy with { GuestsMayPause = guests });
            int trigger = (int)policy.Trigger;
            ImGui.SetNextItemWidth(120);
            if (ImGui.Combo("Event halts stop the clock", ref trigger, _triggerNames, _triggerNames.Length))
                SubmitPolicy(policy with { Trigger = (HaltTrigger)trigger });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Any: any player's halt. Majority: when most players have that event type set to halt. Host: only the host's.");
            int response = (int)policy.Response;
            ImGui.SetNextItemWidth(120);
            if (ImGui.Combo("An allowed halt will", ref response, _responseNames, _responseNames.Length))
                SubmitPolicy(policy with { Response = (HaltResponse)response });
            if (policy.Response == HaltResponse.Slowdown)
            {
                if (_slowPercent < 0) { _slowPercent = (int)Math.Round(policy.SlowdownFactor * 100); _slowSeconds = policy.SlowdownRealSeconds; }
                ImGui.SetNextItemWidth(100);
                ImGui.InputInt("Slowed speed (% of normal)", ref _slowPercent);
                ImGui.SetNextItemWidth(100);
                ImGui.InputInt("Slowdown lasts (real s)", ref _slowSeconds);
                if (ImGui.Button("Apply##slow"))
                    SubmitPolicy(policy with { SlowdownFactor = _slowPercent / 100.0, SlowdownRealSeconds = _slowSeconds });
            }
            DisplayChunkPolicy(policy);
            if (_maxPauseInput < 0) _maxPauseInput = policy.MaxPauseRealMinutes ?? 0;
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Max pause (real min, 0 = none)", ref _maxPauseInput);
            ImGui.SameLine();
            if (ImGui.Button("Apply##maxpause"))
                SubmitPolicy(policy with { MaxPauseRealMinutes = _maxPauseInput <= 0 ? null : _maxPauseInput });
            if (_policyError != null) ImGui.TextWrapped(_policyError);
        }

        void DisplayChunkPolicy(TimePolicy policy)
        {
            if (!_chunkInit)
            {
                _chunkInit = true;
                if (policy.Chunks is { } c)
                {
                    _chunkOn = true; _chunkDays = (int)Math.Max(1, Math.Round(c.GameTime.TotalDays)); _chunkAt = c.DailyAt;
                    _chunkZone = c.TimeZoneId; _chunkOnEvent = (int)c.OnEvent; _chunkCatchUp = (int)c.CatchUp;
                    _chunkMaxCatchUp = c.MaxCatchUpChunks; _chunkEarly = c.StartEarlyWhenAllLocked;
                }
            }
            ImGui.Checkbox("Scheduled chunks (simultaneous turns)", ref _chunkOn);
            if (!_chunkOn)
            {
                if (policy.Chunks != null && ImGui.Button("Apply##chunkoff"))
                    SubmitPolicy(policy with { Chunks = null });
                return;
            }
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Game days per chunk", ref _chunkDays);
            ImGui.SetNextItemWidth(100);
            ImGui.InputText("Daily at (HH:mm)", ref _chunkAt, 5);
            ImGui.SetNextItemWidth(200);
            ImGui.InputText("Time zone (host's)", ref _chunkZone, 64);
            ImGui.SetNextItemWidth(220);
            ImGui.Combo("An event mid-chunk", ref _chunkOnEvent, _chunkEventNames, _chunkEventNames.Length);
            ImGui.SetNextItemWidth(220);
            ImGui.Combo("If the host was down", ref _chunkCatchUp, _chunkCatchUpNames, _chunkCatchUpNames.Length);
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("Max catch-up chunks", ref _chunkMaxCatchUp);
            ImGui.Checkbox("Run early when everyone has locked in", ref _chunkEarly);
            if (ImGui.Button("Apply##chunks"))
                SubmitPolicy(policy with
                {
                    Chunks = new ChunkSchedule
                    {
                        GameTime = TimeSpan.FromDays(Math.Max(1, _chunkDays)), DailyAt = _chunkAt, TimeZoneId = _chunkZone,
                        OnEvent = (ChunkEventBehaviour)_chunkOnEvent, CatchUp = (ChunkCatchUp)_chunkCatchUp,
                        MaxCatchUpChunks = _chunkMaxCatchUp, StartEarlyWhenAllLocked = _chunkEarly,
                    },
                });
            if (policy.Chunks != null)
            {
                ImGui.SameLine();
                if (ImGui.Button("Run chunk now"))
                    Submit(new TimeControlRequest(TimeControlAction.RunChunkNow));
            }
        }

        void SubmitPolicy(TimePolicy policy)
        {
            _policyError = null;
            var client = _uiState.GameClient;
            if (client == null) return;
            var task = client.SubmitCommandAsync(new SetTimePolicyCommand(_uiState.FactionId, policy));
            task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && !t.Result.Accepted) _policyError = t.Result.RejectionReason;
            });
        }

        void DisplayMultiplayerPause()
        {
            var status = _uiState.GameClient?.Galaxy.PauseStatus;
            int me = _uiState.FactionId;
            // The first frame this status is seen stands in for its arrival.
            if (!ReferenceEquals(status, _seenStatus)) { _seenStatus = status; _seenAtUtc = DateTime.UtcNow; }
            if (status?.Chunk is { } chunk)
            {
                ImGui.SameLine();
                ImGui.TextDisabled(ChunkText(chunk, NextChunkIn(status, DateTime.UtcNow, _seenAtUtc)));
                if (!chunk.Running)
                {
                    ImGui.SameLine();
                    bool locked = chunk.Locked.Any(p => p.FactionId == me);
                    if (ImGui.Button(locked ? "Unlock" : "Lock in"))
                        Submit(new TimeControlRequest(locked ? TimeControlAction.Unlock : TimeControlAction.LockIn));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Lock in when you have finished queueing orders. The chunk runs at its time regardless.");
                }
            }
            var text = MultiplayerPauseText(status, me, AutoResumeIn(status, DateTime.UtcNow, _seenAtUtc));
            if (text == null) return;

            ImGui.SameLine();
            ImGui.TextDisabled(text);
            if (CanMarkReady(status, me))
            {
                ImGui.SameLine();
                if (ImGui.Button("Ready"))
                    Submit(new TimeControlRequest(TimeControlAction.ReadyToResume));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The clock resumes when every player is ready");
            }
            else if (status!.Ready.Any(p => p.FactionId == me))
            {
                ImGui.SameLine();
                ImGui.TextDisabled("(you are ready)");
            }
        }

        void PauseReasonClicked(PauseReasonSnapshot reason)
        {
            // Select and centre only an entity this faction can see: its system must be in the
            // client's galaxy model and the entity in that system's snapshot.
            if (reason.EntityId is { } entityId && reason.SystemId is { } systemId)
            {
                var snapshot = _uiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(entityId);
                if (snapshot != null)
                {
                    if (_uiState.SelectedStarSystemId != systemId)
                        _uiState.SetActiveSystem(systemId);
                    _uiState.EntityClicked(entityId, systemId, MouseButtons.Primary);
                    if (snapshot.GetView<PositionView>() is { } pos)
                        _uiState.Camera.CenterOnPosition(pos.AbsolutePosition.X, pos.AbsolutePosition.Y, pos.AbsolutePosition.Z);
                }
            }

            GameLogWindow.GetInstance().ShowPauseReason(reason);
        }

        internal void PausePlayPressed()
        {
            bool isRunning = Time?.IsRunning ?? false;
            Submit(new TimeControlRequest(isRunning ? TimeControlAction.Pause : TimeControlAction.Start));
        }

        internal void OneStepPressed()
        {
            // Advances by the current tick length (set via the time-span controls).
            Submit(new TimeControlRequest(TimeControlAction.StepOnce));
        }
    }
}

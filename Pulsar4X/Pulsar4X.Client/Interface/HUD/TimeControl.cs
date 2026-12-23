using System;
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
            if(_uiState.WindowManager.TryGetUniqueWindow<TimeControl>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new TimeControl());
        }

        private void Submit(TimeControlRequest request) => _uiState.GameClient?.SetTimeControlAsync(request);

        internal override void Display()
        {
            ImGui.SetNextWindowSize(_windowSize, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowPos(_windowPosition, ImGuiCond.Appearing);

            using (var w = Window.Scope("TimeControl", ref IsActive, _flags))
            {
                if (w.Visible)
                    DrawContent();
            }
        }

        /// <summary>The date, tick length, play and step buttons and the pause reason, drawn into the current window.</summary>
        internal void DrawContent()
        {
            var time = Time;
            bool isPaused = !(time?.IsRunning ?? false);
            bool isStopping = time?.IsStopping ?? false;
            var buttonTexture = isPaused ? _uiState.Img_Play() : _uiState.Img_Pause();

            ImGui.PushItemWidth(100);

            DateTime currenttime = time?.GameDateTime ?? default;

            // Small arrow button for expanding time frequency menu
            if (ImGui.ArrowButton("##expand", _expanded ? ImGuiDir.Down : ImGuiDir.Right))
                _expanded = !_expanded;

            // Date display
            ImGui.SameLine();
            ImGui.TextUnformatted(DateDisplay.FormatDate(currenttime));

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

            if (isStopping) ImGui.BeginDisabled();
            
            if (ImGui.ImageButton("playpause", buttonTexture.ToTextureRef(), _iconSize))
            {
                PausePlayPressed();
            }

            if (isStopping) ImGui.EndDisabled();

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

            DisplayStepProgress(time, currenttime, isPaused, isStopping);

            //When the submenu is expanded allow the user to adjust time frequency
            if (_expanded)
            {
                ImGui.PushItemWidth(100);
                ImGui.Indent();
                ImGui.TextUnformatted(DateDisplay.FormatTime(currenttime, seconds: true));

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
                ImGui.Unindent();
                ImGui.PopItemWidth();
            }
            ImGui.PopItemWidth();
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
            if (!StepProgress(out float fraction, out string text))
                return;
            ImGui.ProgressBar(fraction, new Vector2(Math.Max(ImGui.CalcTextSize(text).X + 16, 260), 0), text);
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(StepProgressTip);
        }

        internal const string StepProgressTip = "The date moves when a whole step is done; a shorter step updates it more often.";

        /// <summary>
        /// While time runs and the date has not moved for a moment: how far the focused system is through the step (0 when
        /// unknown) and a line saying so. Call once a frame.
        /// </summary>
        internal bool StepProgress(out float fraction, out string text)
        {
            fraction = 0;
            text = "";
            var time = Time;
            bool isPaused = !(time?.IsRunning ?? false);
            DateTime globalDate = time?.GameDateTime ?? default;
            if (isPaused || time == null)
            {
                _stepClock.Reset();
                return false;
            }
            if (globalDate != _stepStartDate || !_stepClock.IsRunning)
            {
                _stepStartDate = globalDate;
                _stepClock.Restart();
            }
            if (_stepClock.Elapsed < StepBusyAfter)
                return false;

            string waited = TransferWindowUi.FormatDuration(_stepClock.Elapsed);
            var systemDate = _uiState.SelectedSystemTime;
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
                text = $"Processing a {TransferWindowUi.FormatDuration(time.TickLength)} step ({waited})";
            }
            else
                return false;
            if (time.IsStopping)
                text += ", pausing when it ends";
            return true;
        }

        static readonly string[] _unitNames = { "millisecond", "second", "minute", "hour", "day", "week", "month", "year" };

        /// <summary>The step length in words: "1 hour", "5 days".</summary>
        internal string StepLengthText => _timeSpanValue == 1
            ? "1 " + _unitNames[Math.Clamp(_timeSpanType, 0, 7)]
            : $"{_timeSpanValue} {_unitNames[Math.Clamp(_timeSpanType, 0, 7)]}s";

        /// <summary>Steps shorter than a day: the clock shows the time of day as well as the date.</summary>
        internal bool ShowsTimeOfDay => _timeSpanType <= 3;

        /// <summary>The settings behind the clock's step chip: how long a step is, and how often one is taken.</summary>
        internal void DrawStepSettings()
        {
            var time = Time;
            ImGui.PushItemWidth(150);
            ImGui.TextDisabled("Each step moves the clock by");
            if (DotSlider.SliderInt("##spnSldr", ref _timeSpanValue, 1, 60, _timeSpanValue.ToString()))
                AdjustTimeSpan();
            ImGui.SameLine();
            ImGui.SetNextItemWidth(120);
            if (ImGui.Combo("##spnCmbo", ref _timeSpanType, _timespanTypeSelection, _timespanTypeSelection.Length))
                AdjustTimeSpan();

            ImGui.Spacing();
            ImGui.TextDisabled("Take a step every (real time)");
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
            ImGui.SetNextItemWidth(120);
            if (ImGui.Combo("##freqCmbo", ref _freqSpanType, _timespanTypeSelection, _timespanTypeSelection.Length))
                ReadFreqency();
            ImGui.PopItemWidth();

            if (time != null)
            {
                ImGui.Spacing();
                PlainText.Disabled("Game time " + DateDisplay.FormatDateTime(time.GameDateTime, seconds: true));
            }
        }

        /// <summary>"Order: Move to Mars: Endeavour arrived (and 2 more)", the words after "Paused".</summary>
        internal static string PauseReasonText(PauseReasonSnapshot reason)
        {
            string label = reason.OrderName != null
                ? $"Order: {reason.OrderName}"
                : GameLogWindow.FriendlyLabel(reason.EventType);
            string text = $"{label}: {reason.Message}";
            if (reason.OthersCount > 0)
                text += $" (and {reason.OthersCount} more)";
            return text;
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

        internal void PauseReasonClicked(PauseReasonSnapshot reason)
        {
            // Select, zoom to and pin only an entity this faction can see: its system must be in the
            // client's galaxy model and the entity in that system's snapshot. Like the entity list's click: centring
            // with Camera.CenterOnPosition left an earlier pin in place, so the view landed on a blank bit of map.
            if (reason.EntityId is { } entityId && reason.SystemId is { } systemId)
            {
                var snapshot = _uiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(entityId);
                if (snapshot != null)
                {
                    if (_uiState.SelectedStarSystemId != systemId)
                        _uiState.SetActiveSystem(systemId);
                    _uiState.EntityClicked(entityId, systemId, MouseButtons.Primary);
                    MapZoomTo.ZoomAndPin(_uiState, entityId, systemId);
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

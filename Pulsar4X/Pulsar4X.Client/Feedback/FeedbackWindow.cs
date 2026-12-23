using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client;
using Pulsar4X.Client.Interface.Widgets;
using SDL3;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// The tester feedback form, used both in game (menu / F8) and once on quit.
/// Screenshot capture is requested first and taken at the end of the current frame,
/// before this window is shown, so the grab does not include the form itself.
/// </summary>
public sealed class FeedbackWindow : UniquePulsarGuiWindow<FeedbackWindow>
{
    const float ThumbMaxWidth = 160f;
    const double ToastSeconds = 4;

    FeedbackReport _report = new();
    string _contact = "";
    bool _includeScreenshot = true;
    bool _wantSave;
    byte[]? _capturedPng;
    IntPtr _thumbnail;
    int _thumbW;
    int _thumbH;
    FeedbackWindowMode _mode = FeedbackWindowMode.InGame;
    bool _pendingCapture;
    FeedbackWindowMode _pendingMode;
    bool _quitOffered;
    bool _quitConfirmed;
    bool _saveSubmitInFlight;
    string? _toast;
    DateTime _toastUntil;
    FeedbackSendResult? _resultAtSend;
    bool _awaitingResult;

    FeedbackWindow()
    {
        _flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse;
    }

    internal static FeedbackWindow GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<FeedbackWindow>(out var window))
            return window;
        return _uiState.WindowManager.AddUniqueWindow(new FeedbackWindow());
    }

    /// <summary>True while a feedback submit that attached a save is still packing.</summary>
    public static bool BlocksCommands
    {
        get
        {
            if (!_uiState.WindowManager.TryGetUniqueWindow<FeedbackWindow>(out var window))
                return false;
            if (!FeedbackService.IsBusy)
            {
                window._saveSubmitInFlight = false;
                return false;
            }
            return FeedbackWindowLogic.ShouldBlockCommands(true, window._saveSubmitInFlight);
        }
    }

    public void RequestOpenInGame()
    {
        _pendingMode = FeedbackWindowMode.InGame;
        _pendingCapture = true;
    }

    /// <summary>
    /// Start the exit prompt (unless it is disabled). Returns true when the quit should be held
    /// so the prompt can appear; false when the caller should exit immediately.
    /// </summary>
    public static bool TryHoldQuit()
    {
        var window = GetInstance();
        if (window._quitConfirmed)
            return false;
        if (!FeedbackWindowLogic.ShouldHoldQuit(FeedbackService.ExitPromptDisabled, window._quitOffered))
            return false;
        window._quitOffered = true;
        window._pendingMode = FeedbackWindowMode.Exit;
        window._pendingCapture = true;
        return true;
    }

    /// <summary>Called from <see cref="SDL3Window.OnBeforePresent"/> so the grab has this frame's pixels and not this window.</summary>
    public static void CaptureIfPending(IntPtr renderer)
    {
        if (!_uiState.WindowManager.TryGetUniqueWindow<FeedbackWindow>(out var window) || !window._pendingCapture)
            return;
        window._pendingCapture = false;
        FeedbackWindowCapture.DestroyThumbnail(ref window._thumbnail);
        try
        {
            window._capturedPng = FeedbackWindowCapture.CapturePng(renderer, out window._thumbnail, out window._thumbW, out window._thumbH);
        }
        catch (Exception ex)
        {
            // CapturePng has already freed the thumbnail; open the form without a screenshot.
            window._capturedPng = null;
            window._thumbnail = IntPtr.Zero;
            Console.WriteLine($"Feedback: screenshot capture failed: {ex.Message}");
        }
        window.Open(window._pendingMode);
    }

    void Open(FeedbackWindowMode mode)
    {
        _mode = mode;
        _report = new FeedbackReport
        {
            Source = mode == FeedbackWindowMode.Exit ? FeedbackReport.SourceExit : FeedbackReport.SourceInGame,
        };
        _contact = "";
        _includeScreenshot = true;
        _wantSave = false;
        IsActive = true;
    }

    void CloseForm()
    {
        IsActive = false;
        FeedbackWindowCapture.DestroyThumbnail(ref _thumbnail);
        _capturedPng = null;
        _saveSubmitInFlight = false;
    }

    /// <param name="exitReportWritten">From <see cref="FeedbackService.SubmitForExit"/>; null when nothing was sent (Skip).
    /// A false return is logged and the quit goes ahead.</param>
    void ConfirmQuit(bool? exitReportWritten = null)
    {
        if (exitReportWritten is bool written && FeedbackWindowLogic.ExitSubmitLogMessage(written, FeedbackService.LastResult) is { } message)
            Console.WriteLine(message);
        _quitConfirmed = true;
        CloseForm();
        if (_uiState.ViewPort != null)
            _uiState.ViewPort.IsAlive = false;
    }

    void PollToast()
    {
        if (!FeedbackService.IsBusy && _saveSubmitInFlight)
            _saveSubmitInFlight = false;

        if (!_awaitingResult)
            return;
        var latest = FeedbackService.LastResult;
        if (latest == null || ReferenceEquals(latest, _resultAtSend))
        {
            if (!FeedbackService.IsBusy && latest == null)
                _awaitingResult = false;
            return;
        }
        _awaitingResult = false;
        _toast = FeedbackWindowLogic.ToastMessage(latest);
        _toastUntil = DateTime.UtcNow.AddSeconds(ToastSeconds);
        if (_mode == FeedbackWindowMode.InGame
            && !FeedbackWindowLogic.ShouldKeepWindowOpenForSave(FeedbackService.IsBusy, _saveSubmitInFlight))
            CloseForm();
    }

    void SubmitInGame(IFeedbackGame? game)
    {
        _contact = _contact.Trim();
        _report.Contact = _contact;
        _report.Text = _report.Text ?? "";
        FeedbackWindowLogic.BuildReport(
            _report,
            FeedbackReport.SourceInGame,
            _includeScreenshot,
            _capturedPng,
            _wantSave,
            game);
        _resultAtSend = FeedbackService.LastResult;
        _awaitingResult = true;
        if (_report.IncludeSave)
            _saveSubmitInFlight = true;
        FeedbackService.Submit(_report, game);
        if (!_report.IncludeSave)
            CloseForm();
    }

    void SubmitAndExit(IFeedbackGame? game)
    {
        _contact = _contact.Trim();
        _report.Contact = _contact;
        _report.Text = _report.Text ?? "";
        FeedbackWindowLogic.BuildReport(
            _report,
            FeedbackReport.SourceExit,
            _includeScreenshot,
            _capturedPng,
            _wantSave,
            game);
        bool written = FeedbackService.SubmitForExit(_report, game);
        ConfirmQuit(written);
    }

    internal override void Display()
    {
        PollToast();

        if (IsActive)
            DrawForm();
    }

    /// <summary>Toast overlay, drawn even when the form is closed. Call from the main render path.</summary>
    public void DrawOverlay()
    {
        PollToast();
        if (_toast == null || DateTime.UtcNow > _toastUntil)
        {
            if (_toast != null && DateTime.UtcNow > _toastUntil)
                _toast = null;
            return;
        }

        var text = _toast;
        var size = ImGui.CalcTextSize(text);
        var pad = ImGui.GetStyle().WindowPadding;
        var win = new Vector2(size.X + pad.X * 2 + 8, size.Y + pad.Y * 2 + 8);
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new Vector2(vp.WorkPos.X + (vp.WorkSize.X - win.X) * 0.5f, vp.WorkPos.Y + vp.WorkSize.Y - win.Y - 24));
        ImGui.SetNextWindowSize(win);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav;
        if (ImGui.Begin("##feedback-toast", flags))
            ImGui.TextUnformatted(text);
        ImGui.End();
    }

    void DrawForm()
    {
        var game = FeedbackGame.FromUiState(_uiState);
        bool canSave = FeedbackWindowLogic.CanAttachSave(game);
        bool waiting = FeedbackWindowLogic.ShouldKeepWindowOpenForSave(FeedbackService.IsBusy, _saveSubmitInFlight);
        bool wasActive = IsActive;

        string title = _mode == FeedbackWindowMode.Exit ? "Send feedback before leaving?" : "Send Feedback";
        var flags = _flags;
        if (waiting)
            flags |= ImGuiWindowFlags.NoCollapse;

        using (var w = Window.Scope(title, ref IsActive, flags))
        {
            if (w.Visible)
            {
                if (waiting)
                    ImGui.BeginDisabled();

                ImGui.SetNextItemWidth(440);
                ImGui.InputTextMultiline("##feedback-text", ref _report.Text, 8000, new Vector2(440, 140));
                ImGui.SetNextItemWidth(440);
                ImGui.InputTextWithHint("##feedback-contact", "Contact (optional)", ref _contact, 200);

                ImGui.Checkbox("Screenshot", ref _includeScreenshot);
                if (_includeScreenshot && _thumbnail != IntPtr.Zero && _thumbW > 0 && _thumbH > 0)
                {
                    float scale = Math.Min(1f, ThumbMaxWidth / _thumbW);
                    ImGui.Image(_thumbnail.ToTextureRef(), new Vector2(_thumbW * scale, _thumbH * scale));
                }
                else if (_includeScreenshot && _capturedPng == null)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("(none captured)");
                }

                bool save = _wantSave && canSave;
                if (!canSave)
                    ImGui.BeginDisabled();
                ImGui.Checkbox("Attach savegame", ref save);
                if (!canSave)
                    ImGui.EndDisabled();
                _wantSave = canSave && save;

                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextWrapped(FeedbackWindowLogic.IncludeNote);
                ImGui.PopStyleColor();

                if (waiting)
                {
                    ImGui.EndDisabled();
                    ImGui.TextUnformatted("Saving the game for feedback…");
                }

                if (_mode == FeedbackWindowMode.Exit)
                {
                    if (ImGui.Button("Send") && !waiting)
                        SubmitAndExit(game);
                    ImGui.SameLine();
                    if (ImGui.Button("Skip") && !waiting)
                        ConfirmQuit();
                    ImGui.SameLine();
                    bool dontAsk = FeedbackService.ExitPromptDisabled;
                    if (ImGui.Checkbox("Don't ask again", ref dontAsk))
                        FeedbackService.ExitPromptDisabled = dontAsk;
                }
                else
                {
                    if (ImGui.Button("Send") && !waiting)
                        SubmitInGame(game);
                    ImGui.SameLine();
                    if (ImGui.Button("Cancel") && !waiting)
                        CloseForm();
                }
            }
        }

        if (_mode == FeedbackWindowMode.Exit && wasActive && !IsActive && !_quitConfirmed && !waiting)
            ConfirmQuit();

        if (waiting && !IsActive)
            IsActive = true;
    }
}

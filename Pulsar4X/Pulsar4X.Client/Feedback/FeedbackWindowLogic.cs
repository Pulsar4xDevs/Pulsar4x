namespace Pulsar4X.Client.Feedback;

/// <summary>How the feedback window was opened.</summary>
public enum FeedbackWindowMode
{
    InGame,
    Exit,
}

/// <summary>
/// Pure rules for the feedback window: save checkbox, exit prompt, report assembly,
/// toast wording, and the command-block flag. No ImGui.
/// </summary>
public static class FeedbackWindowLogic
{
    public const string ToastSent = "Feedback sent";
    public const string ToastSavedOffline = "Feedback saved, will upload when online";
    public const string ToastRejected = "Feedback was rejected.";
    public const string ToastFailed = "Feedback could not be saved.";

    public const string IncludeNote =
        "The report includes your text, the contact you give (optional), your OS, the game version and the last 500 "
        + "log lines. If ticked, it also includes a screenshot and a savegame.";

    public const string ScreenshotNote = "Screenshot is captured automatically when you press F8 or click Send Feedback.";

    /// <summary>
    /// What to log when the exit report was not on disk within the exit wait (null when it was). The quit still goes
    /// ahead: the package may still finish during the exit flush, and holding the player in the app would be worse.
    /// </summary>
    public static string? ExitSubmitLogMessage(bool written, FeedbackSendResult? last)
    {
        if (written)
            return null;
        if (last is { Status: FeedbackSendStatus.Failed } failed)
            return "Feedback: the exit report could not be written: " + failed.Message;
        return "Feedback: the exit report was not written within the exit wait; it may still finish while the game closes"
            + " (it is retried from the outbox next launch if it does).";
    }

    /// <summary>The attach-save checkbox is enabled only when a game is loaded.</summary>
    public static bool CanAttachSave(IFeedbackGame? game) => game != null;

    /// <summary>The live checkbox value: on only when the player asked and a game is loaded.</summary>
    public static bool IncludeSaveOnSubmit(bool checkboxWanted, IFeedbackGame? game)
        => checkboxWanted && game != null;

    public static byte[]? ScreenshotForSubmit(bool includeScreenshot, byte[]? captured)
        => includeScreenshot ? captured : null;

    /// <summary>Fill source, screenshot, and include-save on <paramref name="report"/> (ImGui already bound text/contact).</summary>
    public static void BuildReport(
        FeedbackReport report,
        string source,
        bool includeScreenshot,
        byte[]? capturedPng,
        bool saveCheckboxWanted,
        IFeedbackGame? game)
    {
        report.Source = source;
        report.ScreenshotPng = ScreenshotForSubmit(includeScreenshot, capturedPng);
        report.IncludeSave = IncludeSaveOnSubmit(saveCheckboxWanted, game);
        if (string.IsNullOrWhiteSpace(report.Contact))
            report.Contact = null;
    }

    /// <summary>Show the exit prompt unless the tester turned it off.</summary>
    public static bool ShouldShowExitPrompt(bool exitPromptDisabled) => !exitPromptDisabled;

    /// <summary>
    /// Hold the first quit so the exit prompt can appear. A second quit, or a disabled prompt, exits immediately.
    /// </summary>
    public static bool ShouldHoldQuit(bool exitPromptDisabled, bool alreadyOffered)
        => !exitPromptDisabled && !alreadyOffered;

    /// <summary>
    /// Map a backend result to the short toast. Uploaded is "sent"; Queued, or UploadFailed
    /// with the zip on disk, is "saved, will upload when online"; Rejected, or Failed
    /// without a zip, is a short failure.
    /// </summary>
    public static string? ToastMessage(FeedbackSendResult? result)
    {
        if (result == null)
            return null;
        switch (result.Status)
        {
            case FeedbackSendStatus.Uploaded:
                return ToastSent;
            case FeedbackSendStatus.Queued:
                return ToastSavedOffline;
            case FeedbackSendStatus.UploadFailed:
                return result.Saved ? ToastSavedOffline : Failure(result, ToastFailed);
            case FeedbackSendStatus.Rejected:
                return Failure(result, ToastRejected);
            case FeedbackSendStatus.Failed:
                return Failure(result, ToastFailed);
            default:
                return Failure(result, ToastFailed);
        }
    }

    static string Failure(FeedbackSendResult result, string fallback)
    {
        if (string.IsNullOrWhiteSpace(result.Message))
            return fallback;
        string msg = result.Message.Trim();
        if (msg.Length > 80)
            msg = msg.Substring(0, 77) + "...";
        if (msg.StartsWith("Feedback", System.StringComparison.OrdinalIgnoreCase))
            return msg;
        return "Feedback failed: " + msg;
    }

    /// <summary>
    /// After a submit that attached a save, block game commands for as long as the backend is busy.
    /// Outbox retries or a text-only submit do not set <paramref name="saveSubmitInFlight"/>.
    /// When <paramref name="isBusy"/> is false the in-flight flag should be cleared by the caller.
    /// </summary>
    public static bool ShouldBlockCommands(bool isBusy, bool saveSubmitInFlight)
        => isBusy && saveSubmitInFlight;

    public static bool ShouldKeepWindowOpenForSave(bool isBusy, bool saveSubmitInFlight)
        => isBusy && saveSubmitInFlight;
}

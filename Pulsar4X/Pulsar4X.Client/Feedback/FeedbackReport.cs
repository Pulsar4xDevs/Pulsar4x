namespace Pulsar4X.Client.Feedback;

/// <summary>
/// One tester feedback report, filled in by the feedback window and handed to <see cref="FeedbackService.Submit"/>.
/// Public fields (not properties) so ImGui inputs can bind to them by <c>ref</c>.
/// </summary>
public class FeedbackReport
{
    /// <summary>The tester's text.</summary>
    public string Text = "";

    /// <summary>Optional contact (name, email, Discord handle); null or empty for anonymous.</summary>
    public string? Contact;

    /// <summary>Attach the running game, saved through the normal save path and gzipped (size-capped).</summary>
    public bool IncludeSave;

    /// <summary>Optional screenshot, PNG bytes.</summary>
    public byte[]? ScreenshotPng;

    /// <summary>Where the report came from: <see cref="SourceExit"/> or <see cref="SourceInGame"/>.</summary>
    public string Source = SourceInGame;

    public const string SourceExit = "exit";
    public const string SourceInGame = "ingame";
}

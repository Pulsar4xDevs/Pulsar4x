using NUnit.Framework;
using Pulsar4X.Client.Feedback;

namespace Pulsar4X.Tests;

/// <summary>Pure feedback-window rules. No ImGui and no game.</summary>
[TestFixture]
public class FeedbackWindowTests
{
    [Test]
    public void CanAttachSave_IsTrueOnlyWhenAGameIsLoaded()
    {
        Assert.That(FeedbackWindowLogic.CanAttachSave(null), Is.False);
        Assert.That(FeedbackWindowLogic.IncludeSaveOnSubmit(true, null), Is.False, "the checkbox is ignored without a game");
        Assert.That(FeedbackWindowLogic.IncludeSaveOnSubmit(false, null), Is.False);
    }

    [Test]
    public void IncludeSaveOnSubmit_RequiresBothTheCheckboxAndAGame()
    {
        var game = new StubGame();
        Assert.That(FeedbackWindowLogic.IncludeSaveOnSubmit(true, game), Is.True);
        Assert.That(FeedbackWindowLogic.IncludeSaveOnSubmit(false, game), Is.False);
    }

    [Test]
    public void ScreenshotForSubmit_IsOmittedWhenTheCheckboxIsOff()
    {
        byte[] png = { 1, 2, 3 };
        Assert.That(FeedbackWindowLogic.ScreenshotForSubmit(true, png), Is.SameAs(png));
        Assert.That(FeedbackWindowLogic.ScreenshotForSubmit(false, png), Is.Null);
        Assert.That(FeedbackWindowLogic.ScreenshotForSubmit(true, null), Is.Null);
    }

    [Test]
    public void BuildReport_SetsSourceScreenshotAndSave_AndClearsBlankContact()
    {
        var report = new FeedbackReport { Text = "hello", Contact = "  " };
        var png = new byte[] { 9 };
        FeedbackWindowLogic.BuildReport(report, FeedbackReport.SourceInGame, true, png, true, new StubGame());
        Assert.That(report.Source, Is.EqualTo(FeedbackReport.SourceInGame));
        Assert.That(report.ScreenshotPng, Is.SameAs(png));
        Assert.That(report.IncludeSave, Is.True);
        Assert.That(report.Contact, Is.Null, "blank contact is sent as anonymous");
        Assert.That(report.Text, Is.EqualTo("hello"));

        var exit = new FeedbackReport { Contact = "ada" };
        FeedbackWindowLogic.BuildReport(exit, FeedbackReport.SourceExit, false, png, true, null);
        Assert.That(exit.Source, Is.EqualTo(FeedbackReport.SourceExit));
        Assert.That(exit.ScreenshotPng, Is.Null);
        Assert.That(exit.IncludeSave, Is.False, "no game: save stays off");
        Assert.That(exit.Contact, Is.EqualTo("ada"));
    }

    [Test]
    public void ShouldShowExitPrompt_IsFalseWhenTheTesterTurnedItOff()
    {
        Assert.That(FeedbackWindowLogic.ShouldShowExitPrompt(exitPromptDisabled: false), Is.True);
        Assert.That(FeedbackWindowLogic.ShouldShowExitPrompt(exitPromptDisabled: true), Is.False);
    }

    [Test]
    public void ShouldHoldQuit_OnlyOnTheFirstQuitWhileThePromptIsEnabled()
    {
        Assert.That(FeedbackWindowLogic.ShouldHoldQuit(exitPromptDisabled: false, alreadyOffered: false), Is.True);
        Assert.That(FeedbackWindowLogic.ShouldHoldQuit(exitPromptDisabled: false, alreadyOffered: true), Is.False,
            "a second close or Skip must exit, not reopen the prompt");
        Assert.That(FeedbackWindowLogic.ShouldHoldQuit(exitPromptDisabled: true, alreadyOffered: false), Is.False);
    }

    [Test]
    public void ToastMessage_MapsStatusAndSavedToTheShortPhrases()
    {
        Assert.That(FeedbackWindowLogic.ToastMessage(null), Is.Null);
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.Uploaded, "z", "ok")),
            Is.EqualTo(FeedbackWindowLogic.ToastSent));
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.Queued, "z", "saved in the outbox")),
            Is.EqualTo(FeedbackWindowLogic.ToastSavedOffline));
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.UploadFailed, "z", "network")),
            Is.EqualTo(FeedbackWindowLogic.ToastSavedOffline), "zip is on disk (Saved) so it will be retried");
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.Rejected, "z", "relay said no")),
            Is.EqualTo("Feedback failed: relay said no"));
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.Failed, null, "could not write the feedback package: disk full")),
            Is.EqualTo("Feedback failed: could not write the feedback package: disk full"));
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.Failed, null, "")),
            Is.EqualTo(FeedbackWindowLogic.ToastFailed));
        Assert.That(FeedbackWindowLogic.ToastMessage(new FeedbackSendResult(FeedbackSendStatus.Rejected, "z", "")),
            Is.EqualTo(FeedbackWindowLogic.ToastRejected));
    }

    [Test]
    public void ShouldBlockCommands_OnlyWhileASaveSubmitIsInFlight()
    {
        Assert.That(FeedbackWindowLogic.ShouldBlockCommands(isBusy: true, saveSubmitInFlight: true), Is.True);
        Assert.That(FeedbackWindowLogic.ShouldBlockCommands(isBusy: true, saveSubmitInFlight: false), Is.False,
            "a text-only submit or an outbox retry does not block commands");
        Assert.That(FeedbackWindowLogic.ShouldBlockCommands(isBusy: false, saveSubmitInFlight: true), Is.False,
            "the flag is ignored once the backend is idle");
        Assert.That(FeedbackWindowLogic.ShouldKeepWindowOpenForSave(true, true), Is.True);
        Assert.That(FeedbackWindowLogic.ShouldKeepWindowOpenForSave(false, true), Is.False);
        Assert.That(FeedbackWindowLogic.ShouldKeepWindowOpenForSave(true, false), Is.False);
    }

    [Test]
    public void IncludeNote_ListsEverythingTheReportCarries()
    {
        string note = FeedbackWindowLogic.IncludeNote;
        foreach (var part in new[] { "text", "contact", "optional", "OS", "game version", "last 500 log lines", "screenshot", "save" })
            StringAssert.Contains(part, note);
    }

    [Test]
    public void ExitSubmitLogMessage_LogsOnlyAFalseReturn()
    {
        Assert.That(FeedbackWindowLogic.ExitSubmitLogMessage(true, null), Is.Null);
        StringAssert.Contains("not written within the exit wait", FeedbackWindowLogic.ExitSubmitLogMessage(false, null));
        StringAssert.Contains("disk full", FeedbackWindowLogic.ExitSubmitLogMessage(false,
            new FeedbackSendResult(FeedbackSendStatus.Failed, null, "could not write the feedback package: disk full")));
    }

    sealed class StubGame : IFeedbackGame
    {
        public System.DateTime? GameDate => null;
        public string? Faction => "Test";
        public void SaveTo(string path, bool forExit) { }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// The tester feedback backend. The UI fills a <see cref="FeedbackReport"/> and calls <see cref="Submit"/> (in game) or
/// <see cref="SubmitForExit"/> (the exit prompt). Packages are built on a background worker, one at a time, into the
/// outbox (<see cref="OutboxDirectory"/>); with a <see cref="FeedbackEndpoint"/> set they are uploaded and removed on a
/// 2xx (4xx other than 429 moves them to <c>feedback-outbox/failed</c>; 429, 5xx and network errors keep them for the
/// next launch), else they wait there. <see cref="Initialize"/> once at startup: it loads the settings, starts the log capture and
/// retries the outbox in the background.
/// <para>Results: <see cref="LastResult"/> (poll it from the UI each frame) and <see cref="SendCompleted"/> (raised on the
/// worker thread, never the UI thread: marshal before touching UI state). <see cref="IsBusy"/> is true while a package
/// is being built or uploaded.</para>
/// </summary>
public static class FeedbackService
{
    /// <summary>The outbox folder name, inside the client's settings folder.</summary>
    public const string OutboxFolderName = "feedback-outbox";

    /// <summary>How long <see cref="SubmitForExit"/> waits for the zip by default.</summary>
    public static readonly TimeSpan DefaultExitWait = TimeSpan.FromSeconds(2);

    static readonly object Gate = new();
    static string? _settingsDir;
    static FeedbackSettings _settings = new();
    static HttpClient? _http;
    static Task _tail = Task.CompletedTask;
    static int _busy;
    static long _saveCapBytes = FeedbackPackager.DefaultSaveCapBytes;
    static FeedbackSendResult? _last;

    /// <summary>Raised on a background thread after each package is written, uploaded or fails.</summary>
    public static event Action<FeedbackSendResult>? SendCompleted;

    /// <summary>The latest result (null until the first submit or retry). Safe to read from any thread.</summary>
    public static FeedbackSendResult? LastResult
    {
        get { lock (Gate) return _last; }
    }

    /// <summary>
    /// True while a package is being built or uploaded (including the outbox retry at launch). While it is true the
    /// feedback window stays modal and game commands are blocked (Uxie's UI does this): an included save serializes
    /// the engine on the worker thread, and UI commands have no lock, so a command issued mid-save could change engine
    /// state under the serializer.
    /// </summary>
    public static bool IsBusy => Volatile.Read(ref _busy) > 0;

    /// <summary>The client settings folder used (null before <see cref="Initialize"/>).</summary>
    public static string? SettingsDirectory
    {
        get { lock (Gate) return _settingsDir; }
    }

    /// <summary>Where packages wait: <c>&lt;settings folder&gt;/feedback-outbox</c>.</summary>
    public static string OutboxDirectory
    {
        get
        {
            lock (Gate)
                return Path.Combine(_settingsDir ?? Path.GetTempPath(), OutboxFolderName);
        }
    }

    /// <summary>Persisted: the tester turned the exit prompt off. Setting it saves the settings file at once.</summary>
    public static bool ExitPromptDisabled
    {
        get { lock (Gate) return _settings.ExitPromptDisabled; }
        set
        {
            lock (Gate)
            {
                _settings.ExitPromptDisabled = value;
                SaveSettingsLocked();
            }
        }
    }

    /// <summary>Persisted: the relay URL (empty = keep packages in the outbox). Setting it saves the settings file.</summary>
    public static string FeedbackEndpoint
    {
        get { lock (Gate) return _settings.FeedbackEndpoint; }
        set
        {
            lock (Gate)
            {
                _settings.FeedbackEndpoint = value?.Trim() ?? "";
                SaveSettingsLocked();
            }
        }
    }

    /// <summary>
    /// Call once at startup (after any console trace listener is added). Loads the settings from
    /// <paramref name="settingsDirectory"/> (default: the client's app-data folder, as game-settings.json), starts
    /// the log capture, and, with an endpoint set, retries the outbox in the background. Tests pass their own folder,
    /// an <paramref name="httpHandler"/>, and <paramref name="captureLog"/>/<paramref name="retryOutbox"/> false.
    /// </summary>
    public static void Initialize(string? settingsDirectory = null, HttpMessageHandler? httpHandler = null,
        bool captureLog = true, bool retryOutbox = true, long saveCapBytes = FeedbackPackager.DefaultSaveCapBytes)
    {
        string? dir = settingsDirectory ?? SafeAppDataPath();
        lock (Gate)
        {
            _settingsDir = dir;
            _settings = dir == null ? new FeedbackSettings() : FeedbackSettings.Load(dir);
            _http?.Dispose();
            _http = httpHandler == null ? new HttpClient() : new HttpClient(httpHandler, disposeHandler: false);
            _http.Timeout = TimeSpan.FromSeconds(60);
            _saveCapBytes = saveCapBytes;
            _last = null;
        }
        if (captureLog)
            FeedbackLog.Install();
        if (retryOutbox)
            _ = RetryOutboxAsync();
    }

    /// <summary>
    /// Queues the report: the package is built (and uploaded, with an endpoint) on a background worker. Returns at
    /// once. <paramref name="game"/> is the loaded game (<see cref="FeedbackGame.FromUiState"/>), or null.
    /// </summary>
    public static void Submit(FeedbackReport report, IFeedbackGame? game)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        var copy = Copy(report);
        var log = FeedbackLog.Snapshot();
        Enqueue(() => Process(copy, game, log, upload: true, saveDeadline: null));
    }

    /// <summary>
    /// The exit prompt's submit: writes the zip to the outbox and waits up to <paramref name="wait"/> (default 2 s) for
    /// it. No upload now (the next launch retries the outbox). A save that is not done within the wait is left out
    /// (noted in report.json). Returns true when the zip is on disk.
    /// </summary>
    public static bool SubmitForExit(FeedbackReport report, IFeedbackGame? game, TimeSpan? wait = null)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        var budget = wait ?? DefaultExitWait;
        var copy = Copy(report);
        copy.Source = FeedbackReport.SourceExit;
        var log = FeedbackLog.Snapshot();
        // Leave a little of the budget for the zip itself after the save.
        var saveDeadline = DateTime.UtcNow + TimeSpan.FromTicks((long)(budget.Ticks * 0.75));
        FeedbackSendResult? result = null;
        var job = Enqueue(() => result = Process(copy, game, log, upload: false, saveDeadline));
        return job.Wait(budget) && result?.Saved == true;
    }

    /// <summary>Waits up to <paramref name="timeout"/> for queued packages (call before the process exits). True when idle.</summary>
    public static bool Flush(TimeSpan timeout)
    {
        Task tail;
        lock (Gate)
            tail = _tail;
        try { return tail.Wait(timeout); }
        catch { return true; }
    }

    /// <summary>
    /// Uploads every package in the outbox (a 2xx deletes it, anything else keeps it). Nothing without an endpoint.
    /// Runs after any queued submit. Returns the number uploaded.
    /// </summary>
    public static Task<int> RetryOutboxAsync(CancellationToken ct = default)
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try
            {
                string endpoint = FeedbackEndpoint;
                if (string.IsNullOrEmpty(endpoint))
                {
                    done.TrySetResult(0);
                    return;
                }
                var results = Uploader().RetryOutboxAsync(OutboxDirectory, endpoint, ct).GetAwaiter().GetResult();
                foreach (var r in results)
                    Publish(r);
                done.TrySetResult(results.Count(r => r.Status == FeedbackSendStatus.Uploaded));
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task;
    }

    static FeedbackSendResult Process(FeedbackReport report, IFeedbackGame? game, IReadOnlyList<string> log, bool upload, DateTime? saveDeadline)
    {
        FeedbackSendResult result;
        try
        {
            long cap;
            lock (Gate)
                cap = _saveCapBytes;
            string zip = FeedbackPackager.Build(report, game, OutboxDirectory, log, cap, saveDeadline);
            string endpoint = FeedbackEndpoint;
            result = upload && !string.IsNullOrEmpty(endpoint)
                ? Uploader().UploadAsync(zip, endpoint).GetAwaiter().GetResult()
                : new FeedbackSendResult(FeedbackSendStatus.Queued, zip, "saved in the outbox");
        }
        catch (Exception ex)
        {
            result = new FeedbackSendResult(FeedbackSendStatus.Failed, null, "could not write the feedback package: " + ex.Message);
        }
        Publish(result);
        return result;
    }

    static Task Enqueue(Action work)
    {
        lock (Gate)
        {
            Interlocked.Increment(ref _busy);
            _tail = _tail.ContinueWith(_ =>
            {
                try { work(); }
                finally { Interlocked.Decrement(ref _busy); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return _tail;
        }
    }

    static void Publish(FeedbackSendResult result)
    {
        lock (Gate)
            _last = result;
        try { SendCompleted?.Invoke(result); }
        catch (Exception ex) { Console.WriteLine($"Feedback result handler failed: {ex.Message}"); }
    }

    static FeedbackUploader Uploader()
    {
        lock (Gate)
            return new FeedbackUploader(_http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(60) });
    }

    static void SaveSettingsLocked()
    {
        if (_settingsDir != null)
            _settings.Save(_settingsDir);
    }

    static FeedbackReport Copy(FeedbackReport r) => new()
    {
        Text = r.Text ?? "",
        Contact = r.Contact,
        IncludeSave = r.IncludeSave,
        ScreenshotPng = r.ScreenshotPng,
        Source = string.IsNullOrEmpty(r.Source) ? FeedbackReport.SourceInGame : r.Source,
    };

    static string? SafeAppDataPath()
    {
        try { return PulsarMainWindow.GetAppDataPath(); }
        catch { return null; }
    }
}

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
/// 2xx (4xx other than 403 and 429 moves them to <c>feedback-outbox/failed</c>; 403, 429, 5xx and network errors keep
/// them for the next launch), else they wait there. The endpoint defaults to the live relay
/// (<see cref="FeedbackSettings.DefaultEndpoint"/>); tests must inject a handler and their own endpoint. <see cref="Initialize"/> once at startup: it loads the settings, starts the log capture and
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
    static CancellationTokenSource _uploadCts = new();
    static readonly List<Task> _exitJobs = new();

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

    /// <summary>
    /// Persisted: the relay URL uploads go to. Defaults to <see cref="FeedbackSettings.DefaultEndpoint"/> when the
    /// settings file does not set it. Set "" to turn uploads off (packages stay in the outbox; kept across restarts),
    /// a URL to override, or null to go back to the default. Setting it saves the settings file.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public static string FeedbackEndpoint
    {
        get { lock (Gate) return _settings.EffectiveEndpoint; }
        set
        {
            lock (Gate)
            {
                _settings.FeedbackEndpoint = value?.Trim();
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
            _http = CreateHttpClient(httpHandler);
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
    /// (noted in report.json). Returns true when the zip is on disk; on false the zip may still be written during the
    /// exit <see cref="Flush"/>.
    /// <para>This does not queue behind the worker: any in-flight upload is cancelled (its zip stays in the outbox for
    /// the next launch) and the exit package is built on its own task, so a hanging relay cannot starve it. Only the
    /// save step waits for a feedback save already running (bounded by the same deadline).</para>
    /// </summary>
    public static bool SubmitForExit(FeedbackReport report, IFeedbackGame? game, TimeSpan? wait = null)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        var budget = wait ?? DefaultExitWait;
        var started = DateTime.UtcNow;
        var copy = Copy(report);
        copy.Source = FeedbackReport.SourceExit;
        var log = FeedbackLog.Snapshot();
        CancelUploads();
        // Leave a little of the budget for the zip itself after the save.
        var saveDeadline = started + TimeSpan.FromTicks((long)(budget.Ticks * 0.75));
        Interlocked.Increment(ref _busy);
        var job = Task.Run(() =>
        {
            try { return Process(copy, game, log, upload: false, saveDeadline); }
            finally { Interlocked.Decrement(ref _busy); }
        });
        lock (Gate)
        {
            _exitJobs.RemoveAll(t => t.IsCompleted);
            _exitJobs.Add(job);
        }
        var left = budget - (DateTime.UtcNow - started);
        return left > TimeSpan.Zero && job.Wait(left) && job.Result.Saved;
    }

    /// <summary>
    /// Cancels in-flight uploads (their zips stay in the outbox and are retried next launch). Later uploads are not
    /// affected. <see cref="SubmitForExit"/> calls this.
    /// </summary>
    public static void CancelUploads()
    {
        CancellationTokenSource old;
        lock (Gate)
        {
            old = _uploadCts;
            _uploadCts = new CancellationTokenSource();
        }
        try { old.Cancel(); } catch { }
    }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> for queued packages and exit packages (call before the process exits).
    /// True when idle.
    /// </summary>
    public static bool Flush(TimeSpan timeout)
    {
        var tasks = new List<Task>();
        lock (Gate)
        {
            tasks.Add(_tail);
            tasks.AddRange(_exitJobs);
        }
        try { return Task.WaitAll(tasks.ToArray(), timeout); }
        catch { return tasks.TrueForAll(t => t.IsCompleted); }
    }

    /// <summary>
    /// Uploads every package in the outbox (2xx deletes it; 4xx other than 429, or an oversized package, moves it to
    /// <c>failed/</c>; anything else keeps it). Nothing without an endpoint. Runs after any queued submit, under the
    /// outbox lock (skipped when another launch holds it); also prunes <c>failed/</c> to the newest
    /// <see cref="FeedbackOutbox.FailedKeep"/> and removes stale work. Returns the number uploaded.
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
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, UploadToken());
                var results = Uploader().RetryOutboxAsync(OutboxDirectory, endpoint, linked.Token).GetAwaiter().GetResult();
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
            if (!upload || string.IsNullOrEmpty(endpoint))
                result = new FeedbackSendResult(FeedbackSendStatus.Queued, zip, "saved in the outbox");
            else
            {
                using var outboxLock = FeedbackOutbox.TryLock(OutboxDirectory);
                result = outboxLock == null
                    ? new FeedbackSendResult(FeedbackSendStatus.Queued, zip, "saved in the outbox; another Pulsar4X is uploading it")
                    : Uploader().UploadAsync(zip, endpoint, UploadToken()).GetAwaiter().GetResult();
            }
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

    static CancellationToken UploadToken()
    {
        lock (Gate)
            return _uploadCts.Token;
    }

    static FeedbackUploader Uploader()
    {
        lock (Gate)
            return new FeedbackUploader(_http ??= CreateHttpClient(null));
    }

    static HttpClient CreateHttpClient(HttpMessageHandler? handler)
    {
        var http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(60);
        // The uploader also sets it per request; set here too so every request from this client carries it.
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", FeedbackUploader.UserAgent());
        return http;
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

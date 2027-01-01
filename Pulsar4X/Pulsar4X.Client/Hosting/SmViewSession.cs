using System;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// The console's side of an SM session once the server has it in one: the latest snapshot (a fresh <see cref="IClientGalaxy"/> each
/// time), refreshing it, and edits. Reveal and Edit are paused on the server, so the host refreshes by hand and after each edit;
/// Observe refreshes on a timer (2 s or more), honouring the server's <c>RetryAfterMs</c>, with never two requests at once.
/// The SM window draws what this holds; this class draws nothing and owns no UI. It is also the <see cref="ISmViewOpener"/> the
/// reveal flow uses, so the first snapshot is pulled right after the server accepted the entry.
/// </summary>
public sealed class SmViewSession : ISmViewOpener
{
    private readonly IHostAdminChannel _admin;
    private readonly Func<DateTime> _now;
    private readonly SmSnapshotPacing _pacing = new();
    private readonly object _gate = new();
    private SmActionKind _kind = SmActionKind.Reveal;
    private bool _open;
    private bool _editBusy;
    private HostSmSnapshot? _snapshot;
    private SmSnapshotModel? _model;
    private string? _error;
    private string? _editMessage;
    private bool _editOk;
    private string? _endedReason;
    private int _snapshotCount;
    private int _requestCount;
    private int _version;
    private CancellationTokenSource _cts = new();

    public SmViewSession(IHostAdminChannel admin, Func<DateTime>? now = null)
    {
        _admin = admin;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public bool CanOpen => _admin.IsSupported;
    public string? MissingReason => _admin.IsSupported ? null : "The admin channel is not connected: " + _admin.UnsupportedReason;
    public string? OpenError { get { lock (_gate) return _error; } }

    public SmActionKind Kind { get { lock (_gate) return _kind; } }
    public bool IsOpen { get { lock (_gate) return _open; } }
    public HostSmSnapshot? Snapshot { get { lock (_gate) return _snapshot; } }
    public SmSnapshotModel? Model { get { lock (_gate) return _model; } }
    /// <summary>The last refresh problem (cleared by the next good snapshot).</summary>
    public string? Error { get { lock (_gate) return _error; } }
    public string? EditMessage { get { lock (_gate) return _editMessage; } }
    public bool EditSucceeded { get { lock (_gate) return _editOk; } }
    /// <summary>Set when the server said the session is gone (it ended on its side).</summary>
    public string? EndedReason { get { lock (_gate) return _endedReason; } }
    public bool Busy { get { lock (_gate) return _pacing.InFlight || _editBusy; } }
    /// <summary>How many snapshots were pulled this session.</summary>
    public int SnapshotCount { get { lock (_gate) return _snapshotCount; } }
    /// <summary>How many snapshot requests were sent (successful or not). Observe never has two in flight.</summary>
    public int RequestCount { get { lock (_gate) return _requestCount; } }
    /// <summary>Bumped whenever the snapshot changes (the window rebuilds what it caches from it).</summary>
    public int Version { get { lock (_gate) return _version; } }
    public bool CanEdit { get { lock (_gate) return _open && SmSessionRules.AllowsEdits(_kind) && _endedReason == null; } }

    /// <summary>Observe only: whether the timer refreshes on its own (the host can turn it off and refresh by hand).</summary>
    public bool AutoRefresh { get; set; } = true;

    public TimeSpan Interval
    {
        get { lock (_gate) return _pacing.Interval; }
        set { lock (_gate) _pacing.Interval = value; }
    }

    /// <summary>The earliest the next refresh may start (for the window's "next in N s").</summary>
    public DateTime NotBeforeUtc { get { lock (_gate) return _pacing.NotBeforeUtc; } }

    // ---- ISmViewOpener ----

    /// <summary>Pulls the first snapshot. Retries a throttled one after the time the server asks, a few times.</summary>
    public async Task<bool> OpenAsync(string accessKind, CancellationToken ct = default)
    {
        if (!SmSessionRules.TryParse(accessKind, out var kind)) { lock (_gate) _error = $"Unknown SM kind \"{accessKind}\"."; return false; }
        CancellationToken token;
        lock (_gate)
        {
            _cts.Cancel(); _cts.Dispose(); _cts = new CancellationTokenSource();
            token = _cts.Token;
            _kind = kind; _open = true; _snapshot = null; _model = null; _error = null; _editMessage = null; _editOk = false;
            _endedReason = null; _snapshotCount = 0; _requestCount = 0; _pacing.Reset(); _version++;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, ct);
        var result = await PullAsync(honourInterval: false, attempts: 4, linked.Token).ConfigureAwait(false);
        if (result is { Success: true }) return true;
        lock (_gate) { _open = false; _error ??= result?.Reason ?? "No snapshot."; }
        return false;
    }

    /// <summary>Drops the snapshot and its galaxy and cancels anything in flight. The server is told by the flow (LeaveSmAsync).</summary>
    public void Close()
    {
        lock (_gate)
        {
            _cts.Cancel();
            _open = false; _snapshot = null; _model = null; _editMessage = null; _editOk = false; _version++;
            _pacing.Reset();
        }
    }

    // ---- refresh ----

    /// <summary>Refresh now (the Refresh button, or the timer's turn). Null when it could not start: another request is in flight,
    /// the server asked us to wait, or (Observe) the interval has not passed.</summary>
    public async Task<HostSmSnapshotResult?> RefreshAsync()
    {
        CancellationToken token;
        lock (_gate) { if (!_open) return null; token = _cts.Token; }
        return await PullAsync(honourInterval: SmSessionRules.RefreshesOnTimer(Kind), attempts: 1, token).ConfigureAwait(false);
    }

    /// <summary>Call every frame in an Observe session: starts a refresh when one is due. True when one was started.</summary>
    public bool Tick()
    {
        lock (_gate)
        {
            if (!_open || !AutoRefresh || _endedReason != null || !SmSessionRules.RefreshesOnTimer(_kind)) return false;
            if (!_pacing.IsDue(_now())) return false;
        }
        _ = RefreshAsync();
        return true;
    }

    private async Task<HostSmSnapshotResult?> PullAsync(bool honourInterval, int attempts, CancellationToken ct)
    {
        HostSmSnapshotResult? last = null;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            lock (_gate)
            {
                if (!_pacing.TryBegin(_now(), honourInterval)) return last;
                _requestCount++;
            }
            HostSmSnapshotResult result;
            try { result = await _admin.GetSmSnapshotAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { lock (_gate) _pacing.Complete(_now(), false); return last; }
            catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException)
            { result = HostSmSnapshotResult.Fail("The admin connection was lost."); }
            lock (_gate)
            {
                _pacing.Complete(_now(), result.Success, result.RetryAfterMs);
                if (!_open || ct.IsCancellationRequested) return result;   // closed meanwhile: drop it
                if (result is { Success: true, Snapshot: { } snap })
                {
                    _snapshot = snap;
                    _model = SmSnapshotModel.Build(snap.Galaxy);
                    _snapshotCount++; _version++; _error = null;
                    return result;
                }
                _error = result.Reason;
                if (result.SessionEnded || result.ConnectionLost) _endedReason = result.SessionEnded
                    ? "The server ended the SM session." : "The admin connection was lost, so the SM session has ended.";
            }
            last = result;
            if (result.RetryAfterMs is not { } wait || attempt + 1 >= attempts || last.SessionEnded) return last;
            try { await Task.Delay(Math.Clamp(wait, 1, 5000) + 20, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return last; }
        }
        return last;
    }

    // ---- edits ----

    /// <summary>Checks the draft, sends the edit, and on success pulls a fresh snapshot. The result text is kept in
    /// <see cref="EditMessage"/>. Edit sessions only.</summary>
    public async Task<HostSmEditResult> EditAsync(SmEditDraft draft)
    {
        lock (_gate)
        {
            if (!_open || !SmSessionRules.AllowsEdits(_kind)) return Fail("Edits need an Edit session.");
            if (_endedReason != null) return Fail(_endedReason);
            if (_editBusy) return Fail("An edit is already being applied.");
            _editBusy = true; _editMessage = null;
        }
        try
        {
            var edit = draft.TryBuild(out var errors);
            if (edit == null) return Fail(string.Join(" ", errors));
            var result = await _admin.SmEditAsync(edit, _cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                _editOk = result.Success;
                _editMessage = SmEditDraft.Describe(edit.Kind, result);
            }
            if (result.Success)
                await PullAsync(honourInterval: false, attempts: 6, _cts.Token).ConfigureAwait(false);   // paused: a refresh is allowed at once
            return result;
        }
        finally { lock (_gate) _editBusy = false; }

        HostSmEditResult Fail(string reason)
        {
            lock (_gate) { _editOk = false; _editMessage = reason; }
            return HostSmEditResult.Fail(reason);
        }
    }
}

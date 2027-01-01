using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// The client's one hosted server: starts it, remembers it on disk (for reattach), polls its lobby in the background
/// and builds the console's view. It never subscribes to a faction session, so the console cannot show game content.
/// Survives the UI's window resets (joining a game unloads every window).
/// </summary>
public sealed class HostingSession
{
    private readonly HostedServerRecordStore _store;
    private readonly Func<string, int, Task<LobbyInfo?>> _probeLobby;
    private readonly object _gate = new();
    private CancellationTokenSource? _poll;
    private LobbyInfo? _lobby;
    private DateTime? _lastLobbyUtc;
    private bool _alive;
    private IReadOnlyList<System.Net.IPAddress>? _lan;
    private IHostAdminChannel _admin = new UnsupportedHostAdminChannel();
    private HostAdminSnapshot _snapshot = HostAdminSnapshot.Empty;
    private SmViewSession _smView;

    public HostingSession(string hostingDirectory, Func<string, int, Task<LobbyInfo?>> probeLobby)
    {
        HostingDirectory = hostingDirectory;
        _store = new HostedServerRecordStore(Path.Combine(hostingDirectory, "running-server.json"));
        _probeLobby = probeLobby;
        _smView = new SmViewSession(_admin);
    }

    public string HostingDirectory { get; }

    /// <summary>The running (or last started) server; null when none.</summary>
    public HostedServerRecord? Record { get; private set; }

    /// <summary>Set when a just-started server should be joined as soon as it answers.</summary>
    public bool AutoJoinPending { get; set; }

    /// <summary>The last join attempt's error, for the console.</summary>
    public string? JoinError { get; set; }

    public IHostAdminChannel Admin => _admin;

    /// <summary>The SM view of the hosted game on this computer: the latest snapshot, its refresh timer and the edit panel's work.
    /// Open only while the console is in an SM session.</summary>
    public SmViewSession SmView => _smView;

    /// <summary>The consent, confirm and open gate for an SM session (Reveal, Edit or Observe) on the attached server.</summary>
    public SmRevealFlow? Reveal { get; private set; }

    /// <summary>What the last admin poll learned (clock, SM threshold, SM log).</summary>
    public HostAdminSnapshot AdminSnapshot { get { lock (_gate) return _snapshot; } }

    /// <summary>The state of a Stop server in progress, or its failure.</summary>
    public HostStopStatus StopStatus { get; private set; } = HostStopStatus.Idle;

    /// <summary>Where a save's tokens live: one file per save name, so hosting the same save again keeps the players'
    /// tokens.</summary>
    public string TokensPathFor(string savePath)
        => Path.Combine(HostingDirectory, Path.GetFileNameWithoutExtension(savePath) + ".tokens.json");

    public string LogPath => Path.Combine(HostingDirectory, "server.log");

    /// <summary>The program <see cref="Start"/> runs; replaced in tests so no real server is spawned.</summary>
    internal Func<ServerHostExecutable, HostLaunch, int?, HostedServerRecord> StartProcess { get; set; } = ServerProcessManager.Start;

    /// <summary>Whether a TCP port is free on a bind address; replaced in tests.</summary>
    internal Func<string, int, bool> PortIsFree { get; set; } = ServerProcessManager.IsPortFree;

    /// <summary>Finds Server.Host; replaced in tests.</summary>
    internal Func<ServerHostExecutable?> LocateServer { get; set; } = ServerProcessManager.LocateServer;

    /// <summary>A record left by an earlier client run whose server is still up; null otherwise. A record whose
    /// server is gone is stale: it is removed, together with the admin handoff file that server left behind.</summary>
    public HostedServerRecord? FindRunning()
    {
        var record = _store.Load();
        if (record == null) return null;
        if (ServerProcessManager.IsRunning(record)) return record;
        ClearStale(record);
        return null;
    }

    private void ClearStale(HostedServerRecord record)
    {
        _store.Clear();
        // The handoff file is only the dead server's own: leave one that names a different process.
        try
        {
            if (!string.IsNullOrEmpty(record.AdminFilePath)
                && AdminChannelClient.ReadHandoff(record.AdminFilePath) is { } handoff && handoff.ProcessId == record.Pid)
                File.Delete(record.AdminFilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Record != null && Record.Pid == record.Pid) Record = null;
    }

    /// <summary>The server this client already has running (this run's, or an earlier run's found through the record
    /// file); null when there is none. A stale record is cleared on the way.</summary>
    public HostedServerRecord? ExistingServer()
    {
        if (Record is { } mine && ServerProcessManager.IsRunning(mine)) return mine;
        return FindRunning();
    }

    /// <summary>Everything that can stop a server starting, checked before anything is written: an existing server,
    /// the bind address and port, and Server.Host itself. <paramref name="newGame"/> only changes the wording
    /// (a new game is not created when this says no).</summary>
    public HostPreflight Preflight(HostSettings settings, bool newGame)
    {
        string nothing = newGame ? "No game was created." : "Nothing was started.";
        bool hadRecord = _store.Load() != null;
        if (ExistingServer() is { } existing)
            return new HostPreflight(HostBlock.ExistingServer, HostStartMessages.ExistingServer(existing, nothing), existing);
        string bind = settings.Bind.Trim();
        if (!System.Net.IPAddress.TryParse(bind, out _))
            return new HostPreflight(HostBlock.InvalidSettings, $"The bind address \"{HostDisplayText.Safe(bind)}\" is not an IP address. {nothing}", null);
        if (!PortIsFree(bind, settings.Port))
            return new HostPreflight(HostBlock.PortInUse, HostStartMessages.PortInUse(settings.Port, nothing), null);
        if (settings.WebEnabled && !PortIsFree(settings.WebBind.Trim(), settings.WebPort))
            return new HostPreflight(HostBlock.PortInUse, HostStartMessages.PortInUse(settings.WebPort, nothing), null);
        if (LocateServer() == null)
            return new HostPreflight(HostBlock.ServerNotFound, HostStartMessages.ServerNotFound(nothing), null);
        return new HostPreflight(HostBlock.None, null, null);
    }

    /// <summary>Starts hosting <paramref name="savePath"/>. Returns a player-facing error, or null when started.</summary>
    public string? Start(string savePath, string modsPath, HostSettings settings, SaveHumanFactions? factions)
    {
        var errors = settings.Validate(factions?.AllHumanFactionIds as IReadOnlyCollection<int>);
        if (errors.Count > 0) return string.Join(" ", errors);
        if (!File.Exists(savePath)) return "That save does not exist.";
        var pre = Preflight(settings, newGame: false);
        if (!pre.Ok) return pre.Message;
        var exe = LocateServer()!;

        var tokensPath = TokensPathFor(savePath);
        var launch = new HostLaunch(Path.GetFullPath(savePath), Path.GetFullPath(modsPath), tokensPath, LogPath, settings,
            HostedServerRecord.DefaultAdminFile(tokensPath));
        HostedServerRecord record;
        try { record = StartProcess(exe, launch, factions?.StartingFactionId); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return "Could not start the server: " + e.Message;
        }
        _store.Save(record);
        Attach(record);
        AutoJoinPending = settings.AutoJoin;
        return null;
    }

    /// <summary>Makes <paramref name="record"/> this client's hosted server (remembered on disk for reattach) and attaches to
    /// it: used when the main menu restarts the server this client was hosting.</summary>
    public void Adopt(HostedServerRecord record)
    {
        _store.Save(record);
        Attach(record);
    }

    /// <summary>Takes over a running server (this run's or an earlier client's) and starts polling it.</summary>
    public void Attach(HostedServerRecord record)
    {
        StopPolling();
        _admin.Dispose();
        _admin = HostingSeams.AdminChannelFactory(record);
        Record = record;
        JoinError = null;
        _view = null;
        StopStatus = HostStopStatus.Idle;
        _smView.Close();
        _smView = new SmViewSession(_admin);
        Reveal = new SmRevealFlow(_admin, _smView);
        lock (_gate) { _lobby = null; _lastLobbyUtc = null; _alive = true; _snapshot = HostAdminSnapshot.Empty; }
        var cts = new CancellationTokenSource();
        _poll = cts;
        _ = Task.Run(() => PollLoop(record, cts.Token));
    }

    /// <summary>Starts Stop server without blocking the UI; progress is in <see cref="StopStatus"/>.</summary>
    public void BeginStop(bool force = false)
    {
        if (StopStatus.InProgress || Record == null) return;
        StopStatus = force ? HostStopStatus.Stopping with { Message = "Stopping without saving..." } : HostStopStatus.Saving();
        _ = Task.Run(async () => { StopStatus = await StopAsync(force).ConfigureAwait(false); });
    }

    /// <summary>
    /// Stops the server. Normally through the admin channel: Shutdown saves the game (progress frames become "Saving...")
    /// and the server then exits; after a successful save we wait up to 15 s for the process to go, then kill it if it
    /// hangs. A client-side timeout is not treated as dead: the process is left running (it may still be saving). The
    /// process fallback is only when there was never an admin channel, or after a successful save when the process does
    /// not exit. On Unix a no-admin Stop sends SIGTERM first (Server.Host saves on SIGTERM) and waits, and kills only
    /// after that grace; on Windows it kills immediately (no SIGTERM-save path). If the server answers that it could not
    /// save it is left running unless <paramref name="force"/> ("Stop without saving"). Signals only the recorded pid.
    /// </summary>
    public async Task<HostStopStatus> StopAsync(bool force = false)
    {
        if (Record is not { } record) return HostStopStatus.Idle;
        string saveName = Path.GetFileName(record.SavePath);
        await LeaveSmBeforeStopAsync().ConfigureAwait(false);
        var shutdown = HostSaveResult.NotReachable("The admin channel is not connected.");
        var step = HostStopStep.KillFallback;
        if (!force)
        {
            StopStatus = HostStopStatus.Saving();
            shutdown = await _admin.ShutdownAsync(onProgress: stage => StopStatus = HostStopStatus.Saving(stage)).ConfigureAwait(false);
            bool alive = ServerProcessManager.IsRunning(record);
            step = HostStopPlan.Decide(shutdown, alive);
            if (step is HostStopStep.SaveFailedKeepRunning or HostStopStep.StillSaving or HostStopStep.ConnectionLostStillRunning)
                return HostStopStatus.Failed(HostStopPlan.Message(step, shutdown, saveName, exited: !alive, killed: false), canForce: true);
            if (step == HostStopStep.ProcessGone)
            {
                ForgetStopped();
                return HostStopStatus.Stopped(HostStopPlan.Message(step, shutdown, saveName, exited: true, killed: false), saved: false);
            }
        }

        bool killed = false;
        if (step == HostStopStep.WaitForExit)
        {
            var deadline = DateTime.UtcNow + HostStopPlan.ExitGrace;
            while (ServerProcessManager.IsRunning(record) && DateTime.UtcNow < deadline)
                await Task.Delay(200).ConfigureAwait(false);
        }
        if (ServerProcessManager.IsRunning(record) && (force || step is HostStopStep.WaitForExit or HostStopStep.KillFallback))
        {
            // Force, and a hung process after a successful Shutdown, kill now. KillFallback (no admin channel): SIGTERM
            // then wait then Kill on Unix; Kill now on Windows.
            bool killNow = force || step == HostStopStep.WaitForExit;
            var signalled = ServerProcessManager.StopDetailed(record, force: killNow);
            if (!signalled.Exited)
                return HostStopStatus.Failed(signalled.Error ?? "Could not stop the server.", canForce: false);
            killed = signalled.Killed;
        }
        bool exited = !ServerProcessManager.IsRunning(record);
        string message = force
            ? "Server stopped without saving."
            : HostStopPlan.Message(step, shutdown, saveName, exited, killed, windows: OperatingSystem.IsWindows());
        if (!exited) return HostStopStatus.Failed(message, canForce: false);

        ForgetStopped();
        return HostStopStatus.Stopped(message, saved: step == HostStopStep.WaitForExit && shutdown.Success);
    }

    /// <summary>Leave an SM session (the server resumes a held clock) before the server is stopped. Best effort, a few seconds at most.</summary>
    private async Task LeaveSmBeforeStopAsync()
    {
        if (Reveal is not { Stage: SmRevealStage.Entered } flow) return;
        try { await Task.WhenAny(flow.LeaveAsync(), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    private void ForgetStopped()
    {
        _smView.Close();
        StopPolling();
        _store.Clear();
        _admin.Dispose();
        _admin = new UnsupportedHostAdminChannel();
        Record = null;
        Reveal = null;
        _view = null;
        AutoJoinPending = false;
        lock (_gate) { _lobby = null; _alive = false; _snapshot = HostAdminSnapshot.Empty; }
    }

    /// <summary>Read the time rules and the browser UI again now, after the console changed them (the poll would in two seconds).</summary>
    public async Task RefreshAdminAsync()
    {
        var admin = _admin;
        if (!admin.IsSupported) return;
        try
        {
            var policy = await admin.GetTimePolicyAsync().ConfigureAwait(false);
            var web = await admin.GetWebStatusAsync().ConfigureAwait(false);
            lock (_gate) _snapshot = _snapshot with { TimePolicy = policy ?? _snapshot.TimePolicy, Web = web ?? _snapshot.Web };
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    /// <summary>Forget a server that has exited.</summary>
    public void Dismiss()
    {
        _smView.Close();
        StopPolling();
        _store.Clear();
        _admin.Dispose();
        _admin = new UnsupportedHostAdminChannel();
        Record = null;
        Reveal = null;
        AutoJoinPending = false;
    }

    /// <summary>The console's view right now (cheap: reads the tokens file and, when the server is not answering, its log).</summary>
    public HostConsoleView? BuildView()
    {
        if (Record is not { } record) return null;
        // The UI asks every frame; the files are read at most twice a second.
        if (_view is { } cached && cached.Record == record && DateTime.UtcNow - cached.At < TimeSpan.FromMilliseconds(500))
            return cached.View;
        LobbyInfo? lobby; DateTime? last; bool alive;
        lock (_gate) { lobby = _lobby; last = _lastLobbyUtc; alive = _alive; }
        var tokens = HostTokens.Read(record.TokensPath, out _) ?? new Dictionary<int, string>();
        _lan ??= HostAddresses.SelectLan(HostAddresses.Detect());
        var log = lobby == null ? ServerHostLog.Summarize(ServerHostLog.ReadTail(record.LogPath)) : null;
        var view = HostConsoleModel.Build(record, alive, lobby, last, tokens, _lan, log, _admin, DateTime.UtcNow, AdminSnapshot, _smView, Reveal?.EnteredKind);
        _view = (record, DateTime.UtcNow, view);
        return view;
    }

    private (HostedServerRecord Record, DateTime At, HostConsoleView View)? _view;

    private async Task PollLoop(HostedServerRecord record, CancellationToken ct)
    {
        string address = HostAddresses.JoinAddress(record.Bind);
        var admin = _admin;
        int round = 0;
        while (!ct.IsCancellationRequested)
        {
            bool alive = ServerProcessManager.IsRunning(record);
            LobbyInfo? lobby = null;
            // The lobby and SM log every other round; the clock every round (the admin channel has no clock push).
            if (alive && round % 2 == 0)
            {
                try { lobby = await _probeLobby(address, record.Port).ConfigureAwait(false); }
                catch (Exception) { lobby = null; }   // not up yet, or not answering: the view says which
                lock (_gate) { _lobby = lobby; if (lobby != null) _lastLobbyUtc = DateTime.UtcNow; }
            }
            lock (_gate) _alive = alive;
            if (alive && admin.IsSupported) await PollAdminAsync(admin, refreshSlow: round % 2 == 0).ConfigureAwait(false);
            if (alive) CheckSmSessionEnded();
            round++;
            if (!alive) return;
            try { await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false); }
            catch (TaskCanceledException) { return; }
        }
    }

    private async Task PollAdminAsync(IHostAdminChannel admin, bool refreshSlow)
    {
        try
        {
            var clock = await admin.GetClockAsync().ConfigureAwait(false);
            var smSession = await admin.GetSmSessionAsync().ConfigureAwait(false);
            // Every round: a request waiting to be placed has a deadline.
            var empires = await admin.GetNewEmpiresAsync().ConfigureAwait(false);
            var threshold = _snapshot.SmThreshold;
            var log = _snapshot.SmLog;
            var policy = _snapshot.TimePolicy;
            var web = _snapshot.Web;
            if (refreshSlow)
            {
                threshold = await admin.GetSmConsentThresholdAsync().ConfigureAwait(false) ?? threshold;
                var entries = await admin.GetSmLogAsync().ConfigureAwait(false);
                if (entries.Count > 0 || log.Count == 0) log = entries;
                policy = await admin.GetTimePolicyAsync().ConfigureAwait(false) ?? policy;
                web = await admin.GetWebStatusAsync().ConfigureAwait(false) ?? web;
            }
            lock (_gate)
                _snapshot = new HostAdminSnapshot(clock ?? _snapshot.Clock, threshold, log, clock != null ? DateTime.UtcNow : _snapshot.ClockAtUtc)
                {
                    SmSession = smSession ?? _snapshot.SmSession, SmSessionAtUtc = smSession != null ? DateTime.UtcNow : _snapshot.SmSessionAtUtc,
                    TimePolicy = policy, Web = web, NewEmpires = empires ?? _snapshot.NewEmpires,
                };
        }
        catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException) { }
    }

    /// <summary>If the server no longer has the session the console thinks it is in (it ended on the server, or the connection
    /// dropped), close the SM view. A status read taken before (or just after) the entry does not count.</summary>
    internal void CheckSmSessionEnded()
    {
        if (Reveal is not { Stage: SmRevealStage.Entered, EnteredAtUtc: { } entered } flow) return;
        if (_smView.EndedReason is { } why) { flow.MarkEnded(why); return; }
        var snap = AdminSnapshot;
        if (snap.SmSession is { } session && snap.SmSessionAtUtc is { } at && at > entered.AddSeconds(2)
            && SmSessionRules.ServerSessionEnded(session, locallyEntered: true))
            flow.MarkEnded("The server no longer has an SM session open.");
    }

    private void StopPolling()
    {
        _poll?.Cancel();
        _poll = null;
    }
}

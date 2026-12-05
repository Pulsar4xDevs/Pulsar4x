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

    public HostingSession(string hostingDirectory, Func<string, int, Task<LobbyInfo?>> probeLobby)
    {
        HostingDirectory = hostingDirectory;
        _store = new HostedServerRecordStore(Path.Combine(hostingDirectory, "running-server.json"));
        _probeLobby = probeLobby;
    }

    public string HostingDirectory { get; }

    /// <summary>The running (or last started) server; null when none.</summary>
    public HostedServerRecord? Record { get; private set; }

    /// <summary>Set when a just-started server should be joined as soon as it answers.</summary>
    public bool AutoJoinPending { get; set; }

    /// <summary>The last join attempt's error, for the console.</summary>
    public string? JoinError { get; set; }

    public IHostAdminChannel Admin => _admin;

    /// <summary>Where a save's tokens live: one file per save name, so hosting the same save again keeps the players'
    /// tokens.</summary>
    public string TokensPathFor(string savePath)
        => Path.Combine(HostingDirectory, Path.GetFileNameWithoutExtension(savePath) + ".tokens.json");

    public string LogPath => Path.Combine(HostingDirectory, "server.log");

    /// <summary>A record left by an earlier client run whose server is still up; null (and the stale record removed)
    /// otherwise.</summary>
    public HostedServerRecord? FindRunning()
    {
        var record = _store.Load();
        if (record == null) return null;
        if (ServerProcessManager.IsRunning(record)) return record;
        _store.Clear();
        return null;
    }

    /// <summary>Starts hosting <paramref name="savePath"/>. Returns a player-facing error, or null when started.</summary>
    public string? Start(string savePath, string modsPath, HostSettings settings, SaveHumanFactions? factions)
    {
        if ((Record != null && ServerProcessManager.IsRunning(Record)) || FindRunning() != null)
            return "A server is already running. Stop it from the host console first.";
        var errors = settings.Validate(factions?.AllHumanFactionIds as IReadOnlyCollection<int>);
        if (errors.Count > 0) return string.Join(" ", errors);
        if (!File.Exists(savePath)) return "That save does not exist.";
        if (!ServerProcessManager.IsPortFree(settings.Bind.Trim(), settings.Port))
            return $"Port {settings.Port} is already in use on this computer. Pick another port.";
        var exe = ServerProcessManager.LocateServer();
        if (exe == null)
            return $"Could not find {ServerHostCommand.ProgramName} next to the game. Set {ServerHostCommand.OverrideVariable} to its path.";

        var launch = new HostLaunch(Path.GetFullPath(savePath), Path.GetFullPath(modsPath), TokensPathFor(savePath), LogPath, settings);
        HostedServerRecord record;
        try { record = ServerProcessManager.Start(exe, launch, factions?.StartingFactionId); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return "Could not start the server: " + e.Message;
        }
        _store.Save(record);
        Attach(record);
        AutoJoinPending = settings.AutoJoin;
        return null;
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
        lock (_gate) { _lobby = null; _lastLobbyUtc = null; _alive = true; }
        var cts = new CancellationTokenSource();
        _poll = cts;
        _ = Task.Run(() => PollLoop(record, cts.Token));
    }

    /// <summary>Stops the server: a clean shutdown through the admin channel when the server has one, else kills
    /// exactly the recorded pid. Returns a player-facing error, or null.</summary>
    public string? Stop()
    {
        if (Record is not { } record) return null;
        bool clean = false;
        try { clean = _admin.IsSupported && _admin.ShutdownAsync().Wait(TimeSpan.FromSeconds(15)); }
        catch (AggregateException) { }
        if (!ServerProcessManager.Stop(record, out var error) && !clean) return error ?? "Could not stop the server.";
        StopPolling();
        _store.Clear();
        Record = null;
        _view = null;
        AutoJoinPending = false;
        lock (_gate) { _lobby = null; _alive = false; }
        return null;
    }

    /// <summary>Forget a server that has exited.</summary>
    public void Dismiss()
    {
        StopPolling();
        _store.Clear();
        Record = null;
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
        var view = HostConsoleModel.Build(record, alive, lobby, last, tokens, _lan, log, _admin, DateTime.UtcNow);
        _view = (record, DateTime.UtcNow, view);
        return view;
    }

    private (HostedServerRecord Record, DateTime At, HostConsoleView View)? _view;

    private async Task PollLoop(HostedServerRecord record, CancellationToken ct)
    {
        string address = HostAddresses.JoinAddress(record.Bind);
        while (!ct.IsCancellationRequested)
        {
            bool alive = ServerProcessManager.IsRunning(record);
            LobbyInfo? lobby = null;
            if (alive)
            {
                try { lobby = await _probeLobby(address, record.Port).ConfigureAwait(false); }
                catch (Exception) { lobby = null; }   // not up yet, or not answering: the view says which
            }
            lock (_gate)
            {
                _alive = alive;
                _lobby = lobby;
                if (lobby != null) _lastLobbyUtc = DateTime.UtcNow;
            }
            if (!alive) return;
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
            catch (TaskCanceledException) { return; }
        }
    }

    private void StopPolling()
    {
        _poll?.Cancel();
        _poll = null;
    }
}

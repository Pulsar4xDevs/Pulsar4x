using System;
using System.IO;
using System.Threading.Tasks;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>The client's single <see cref="HostingSession"/>, created on first use (it outlives window resets).</summary>
internal static class HostingUi
{
    private static HostingSession? _session;
    private static DateTime _lastRunningCheck = DateTime.MinValue;
    private static bool _runningCached;

    public static HostingSession Session(GlobalUIState state)
    {
        if (_session != null) return _session;
        string dir = Path.Combine(PulsarMainWindow.GetAppDataPath() ?? AppContext.BaseDirectory, "Hosting");
        Func<string, int, Task<LobbyInfo?>> probe = (host, port) =>
            state.Lifecycle?.GetLobbyAsync(host, port) ?? Task.FromResult<LobbyInfo?>(null);
        _session = new HostingSession(dir, probe);
        return _session;
    }

    /// <summary>True when this client has (or can reattach to) a hosted server. Rechecked at most every 2 s, since the
    /// main menu asks every frame.</summary>
    public static bool HasServer(GlobalUIState state)
    {
        var session = Session(state);
        if (session.Record != null) return true;
        if (DateTime.UtcNow - _lastRunningCheck > TimeSpan.FromSeconds(2))
        {
            _lastRunningCheck = DateTime.UtcNow;
            _runningCached = session.FindRunning() != null;
        }
        return _runningCached;
    }

    private static RunningServerList? _running;

    /// <summary>The Pulsar4X servers running on this computer, for the main menu's cards (rescanned in the background).</summary>
    public static RunningServerList RunningServers
        => _running ??= new RunningServerList(() => RunningServerScan.Scan(RunningServerScan.Directories(PulsarMainWindow.GetAppDataPath())));

    private static bool _startupChecked;

    /// <summary>Once per run: the server an earlier client run left running, or null. A stale record is cleared by the check.</summary>
    public static HostedServerRecord? TakeStartupExisting(GlobalUIState state)
    {
        if (_startupChecked) return null;
        _startupChecked = true;
        return Session(state).ExistingServer();
    }

    /// <summary>Attach to the recorded server if this run is not attached yet. False when there is none.</summary>
    public static bool EnsureAttached(GlobalUIState state)
    {
        var session = Session(state);
        if (session.Record != null) return true;
        var running = session.FindRunning();
        if (running == null) { _runningCached = false; return false; }
        session.Attach(running);
        return true;
    }
}

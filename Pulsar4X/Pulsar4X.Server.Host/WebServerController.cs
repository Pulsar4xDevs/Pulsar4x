using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;
using Pulsar4X.Server.Web;

namespace Pulsar4X.Server.Host;

/// <summary>The server's most recent output lines, for the host console (admin.webStatus). Thread-safe.</summary>
public sealed class RecentLog
{
    public const int Capacity = 300;
    private readonly Queue<AdminLogLine> _lines = new();
    private long _seq;

    public void Add(string text, bool isError = false)
    {
        lock (_lines)
        {
            _lines.Enqueue(new AdminLogLine(++_seq, DateTime.UtcNow, text, isError));
            while (_lines.Count > Capacity) _lines.Dequeue();
        }
    }

    /// <summary>The last <paramref name="max"/> lines, oldest first.</summary>
    public IReadOnlyList<AdminLogLine> Lines(int max = 200)
    {
        lock (_lines) return _lines.Skip(Math.Max(0, _lines.Count - max)).ToList();
    }
}

/// <summary>
/// The browser UI of a running server, which the host console can start, stop and restart (admin.webControl) while the game and
/// the faction port carry on. It remembers the settings it was last asked for, so a start after a stop uses them again.
/// </summary>
public sealed class WebServerController : IDisposable
{
    private readonly NetworkGameHost _host;
    private readonly EngineGameServer _server;
    private readonly FactionTokenStore _tokens;
    private readonly Action<string, bool> _log;
    private readonly RecentLog _recent;
    private readonly object _control = new();   // one start, stop or restart at a time
    private readonly object _gate = new();      // the state, read by every status request
    private WebGameHost? _web;
    private AdminWebState _state = AdminWebState.Stopped;
    private string? _error;
    private AdminWebSettings _settings;

    /// <param name="log">Writes a line to the server's output (and so to <paramref name="recent"/>); true = an error.</param>
    public WebServerController(NetworkGameHost host, EngineGameServer server, FactionTokenStore tokens, AdminWebSettings settings,
        RecentLog recent, Action<string, bool> log)
    {
        (_host, _server, _tokens, _settings, _recent, _log) = (host, server, tokens, settings, recent, log);
    }

    /// <summary>Raised after the browser UI started, stopped or failed to start (outside the state lock).</summary>
    public event Action? StateChanged;

    public AdminWebState State { get { lock (_gate) return _state; } }
    public AdminWebSettings Settings { get { lock (_gate) return _settings; } }

    /// <summary>The running web host's port; null when it is not running.</summary>
    public int? Port { get { lock (_gate) return _state == AdminWebState.Running ? _web?.Port : null; } }

    /// <summary>Player-facing problems with <paramref name="s"/>; null when it can be used.</summary>
    public static string? Validate(AdminWebSettings s)
    {
        if (s.Port is < 0 or > 65535) return "The web port must be between 1 and 65535 (0 lets the system pick).";
        if (!IPAddress.TryParse(s.Bind ?? "", out var address)) return "The web bind address must be an IP address, such as 127.0.0.1 or 0.0.0.0.";
        if (s.LocalJoin && !IPAddress.IsLoopback(address)) return "Joining without a token is only for a browser UI bound to 127.0.0.1.";
        return null;
    }

    public AdminResult Control(AdminWebControlRequest request) => request.Action switch
    {
        AdminWebAction.Start => Start(request.Settings),
        AdminWebAction.Stop => Stop(),
        AdminWebAction.Restart => Restart(request.Settings),
        _ => AdminResult.Fail("Unknown web action."),
    };

    /// <summary>Starts with <paramref name="settings"/> (null: the last ones). Already running: nothing changes; restart to change them.</summary>
    public AdminResult Start(AdminWebSettings? settings = null)
    {
        lock (_control)
        {
            if (State == AdminWebState.Running)
                return settings == null || settings == Settings ? AdminResult.Ok() : AdminResult.Fail("The browser UI is running: restart it to change its settings.");
            return StartLocked(settings ?? Settings);
        }
    }

    public AdminResult Stop()
    {
        lock (_control)
        {
            StopLocked();
            return AdminResult.Ok();
        }
    }

    /// <summary>Stops (if running) and starts again, with <paramref name="settings"/> when given. Bad settings change nothing.</summary>
    public AdminResult Restart(AdminWebSettings? settings = null)
    {
        lock (_control)
        {
            if (settings != null && Validate(settings) is { } bad) return AdminResult.Fail(bad);
            StopLocked();
            return StartLocked(settings ?? Settings);
        }
    }

    private AdminResult StartLocked(AdminWebSettings settings)
    {
        if (Validate(settings) is { } bad) return AdminResult.Fail(bad);
        lock (_gate) { _settings = settings; _state = AdminWebState.Starting; _error = null; }
        var address = IPAddress.Parse(settings.Bind);
        WebGameHost? web = null;
        try
        {
            web = new WebGameHost(_host, _server, _tokens, address, settings.Port, settings.LocalJoin, settings.Newcomers);
            web.Log += line => _log(line, false);
            web.Start();
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidOperationException or ArgumentException)
        {
            try { web?.Dispose(); } catch (Exception) { }
            string why = $"could not start the browser UI on {settings.Bind}:{settings.Port}: {e.Message}";
            lock (_gate) { _state = AdminWebState.Error; _error = why; _web = null; }
            _log(why, true);
            StateChanged?.Invoke();
            return AdminResult.Fail(why);
        }
        lock (_gate) { _web = web; _state = AdminWebState.Running; }
        bool local = IPAddress.IsLoopback(address);
        _log($"browser UI: http://{(local || address.Equals(IPAddress.Any) ? "localhost" : settings.Bind)}:{web.Port}/  "
            + (settings.LocalJoin ? "(a browser on this machine joins without a token)" : "(join with a faction's token)")
            + (settings.Newcomers ? ", newcomers may found a faction" : ""), false);
        if (!local) _log("the browser UI is plain HTTP: keep it on a trusted network, or put a VPN or a TLS proxy in front of it", false);
        StateChanged?.Invoke();
        return AdminResult.Ok();
    }

    private void StopLocked()
    {
        WebGameHost? web;
        lock (_gate) { web = _web; _web = null; _state = AdminWebState.Stopped; _error = null; }
        if (web == null) return;
        web.Dispose();
        _log("browser UI: stopped", false);
        StateChanged?.Invoke();
    }

    /// <summary>What the console shows: state, settings, the browsers connected and the server's recent output.</summary>
    public AdminWebStatus Status()
    {
        WebGameHost? web; AdminWebState state; string? error; AdminWebSettings settings;
        lock (_gate) { web = _web; state = _state; error = _error; settings = _settings; }
        var browsers = web?.Connections.Select(c => new AdminWebSession(c.FactionId, c.PlayerName, c.ConnectedUtc)).ToList()
                       ?? new List<AdminWebSession>();
        return new AdminWebStatus(state, settings, state == AdminWebState.Running ? web?.Port : null, error, browsers, _recent.Lines());
    }

    /// <summary>A one-time browser join code for <paramref name="factionId"/>; needs the browser UI running.</summary>
    public AdminJoinTicketResult JoinTicket(int factionId)
    {
        WebGameHost? web;
        lock (_gate) web = _state == AdminWebState.Running ? _web : null;
        if (web == null) return new AdminJoinTicketResult(false, "Start the browser UI first.");
        return web.IssueJoinTicket(factionId) is { } t
            ? new AdminJoinTicketResult(true, null, t.Ticket, t.ExpiresUtc)
            : new AdminJoinTicketResult(false, $"Faction {factionId} is not a player slot.");
    }

    public void Dispose()
    {
        lock (_control)
        {
            WebGameHost? web;
            lock (_gate) { web = _web; _web = null; _state = AdminWebState.Stopped; }
            web?.Dispose();
        }
    }
}

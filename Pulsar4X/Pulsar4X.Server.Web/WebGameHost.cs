using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Server.Web;

/// <summary>What the browser's join screen shows. <paramref name="LocalJoin"/>: this visitor may join without typing a token.
/// <paramref name="Newcomers"/>: anyone may found a faction. <paramref name="NewEmpires"/>: the game's own rules for that (species, pre-made
/// starts, whether it is allowed now), when the game takes new empires.</summary>
public sealed record WebLobby(string GameName, IReadOnlyList<LobbySlot> Slots, bool LocalJoin, bool Newcomers = false, NewEmpireOffer? NewEmpires = null);

/// <summary>Ask for a ticket to join as this faction from the server's own machine.</summary>
public sealed record LocalJoinRequest(int FactionId);
public sealed record LocalJoinTicket(string Ticket);

/// <summary>Found a faction of one's own. The answer is the only time its token is sent; a refusal says why instead. The abbreviation,
/// species and pre-made start count only in a game that takes new empires (<see cref="NewEmpirePolicy"/>).</summary>
public sealed record NewcomerRequest(string Name, string? Abbreviation = null, string? SpeciesId = null, string? PremadeSystemId = null, string? PlayerName = null);
public sealed record NewcomerSeat(int? FactionId, string? Token, string? Refusal, string? SystemName = null);

/// <summary>An open browser connection: the faction and name its connect asked for (null before it asked), and when it opened.</summary>
public sealed record WebBrowserConnection(int? FactionId, string? PlayerName, DateTime ConnectedUtc);

/// <summary>
/// The browser bridge: serves the browser UI over HTTP and carries its WebSocket into a <see cref="NetworkGameHost"/>, which binds
/// it to a session by the faction's token exactly as it does a TCP client. There is no second auth or visibility path here.
/// <list type="bullet">
/// <item><c>GET /</c> and its assets: the UI, built into this assembly.</item>
/// <item><c>GET /api/lobby</c>: the claimable slots, as the TCP lobby gives them.</item>
/// <item><c>POST /api/local-join</c>: a one-time join ticket, only with <c>localJoin</c> on and only from this machine.</item>
/// <item><c>POST /api/newcomer</c>: a faction and its token for a new player, with <c>newcomers</c> on or when the game takes new empires
/// (then by its <see cref="NewEmpirePolicy"/>: species, spawn mode, mid-game).</item>
/// <item><c>GET /api/codex</c>: the read-only codex of mod data and rules (<see cref="CodexView"/>).</item>
/// <item><c>GET /api/mp/players</c>, <c>GET</c>/<c>POST /api/mp/chat</c>: the multiplayer HUD (<see cref="MultiplayerChatHub"/>).</item>
/// <item><c>/api/admin/...</c>: the Host / Admin drawer (<see cref="AdminAndSaveView"/>).</item>
/// <item><c>GET /ws</c>: the game connection, one JSON <see cref="WireFrame"/> per message.</item>
/// </list>
/// Plain HTTP: behind a TLS proxy when it leaves the machine or a trusted network. See docs/design/browser-ui.md.
/// </summary>
public sealed class WebGameHost : IDisposable
{
    public const string DefaultBindAddress = "127.0.0.1";

    private static readonly Dictionary<string, (byte[] Bytes, string ContentType)> Assets = LoadAssets();

    private readonly NetworkGameHost _host;
    private readonly EngineGameServer _server;
    private readonly FactionTokenStore _tokens;
    private readonly bool _localJoin, _newcomers;
    private readonly object _newcomerLock = new();
    private DateTime _nextNewcomer;
    private readonly JoinTickets _tickets = new(TimeProvider.System);
    private readonly WebApplication _app;
    private readonly List<OpenSocket> _open = new();
    private readonly MultiplayerChatHub _chat;
    private readonly AdminAndSaveView _admin;
    private CodexPayload? _codex;

    /// <summary>The browser players' chat and the session HUD's player list.</summary>
    public MultiplayerChatHub Chat => _chat;

    /// <summary>Where the Host / Admin drawer keeps named snapshots of the game. Null: it keeps none.</summary>
    public SnapshotStore? Snapshots { get; init; }

    /// <summary>How long a join code handed out by the host (<see cref="IssueJoinTicket"/>) lasts: long enough to send to someone.</summary>
    public static readonly TimeSpan HostTicketLifetime = TimeSpan.FromMinutes(15);

    /// <summary>One line for the server's log: a browser came or went, a join code or a newcomer's faction was given out or refused.
    /// Never a token or a ticket. Raised on the request's thread.</summary>
    public event Action<string>? Log;

    /// <param name="localJoin">Let a browser on this machine join any slot without its token. Needs a loopback <paramref name="bind"/>.</param>
    /// <param name="newcomers">Let any visitor found a faction, up to the server's player limit.</param>
    /// <param name="port">0 lets the system pick; see <see cref="Port"/>.</param>
    public WebGameHost(NetworkGameHost host, EngineGameServer server, FactionTokenStore tokens, IPAddress bind, int port, bool localJoin = false, bool newcomers = false)
    {
        if (localJoin && !IPAddress.IsLoopback(bind))
            throw new ArgumentException("Joining without a token is only for a server bound to this machine (127.0.0.1).");
        (_host, _server, _tokens, _localJoin, _newcomers) = (host, server, tokens, localJoin, newcomers);
        Bind = bind;
        _chat = new MultiplayerChatHub(host.GetLobby);
        _admin = new AdminAndSaveView(server, host.GetLobby, _chat, IssueJoinTicket, () => Snapshots);

        // The empty builder reads no appsettings or environment, so nothing outside the arguments changes what is served or where.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxConcurrentConnections = 256;
            k.Limits.MaxRequestBodySize = 16 * 1024;
            k.Listen(bind, port);
        });
        // The server program handles Ctrl+C and SIGTERM itself (it saves the game first).
        builder.Services.AddSingleton<IHostLifetime, NoSignals>();
        _app = builder.Build();
        _app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
        _app.Run(Handle);
    }

    public int Port { get; private set; }
    public IPAddress Bind { get; }

    /// <summary>The browsers connected now, oldest first.</summary>
    public IReadOnlyList<WebBrowserConnection> Connections
    {
        get { lock (_open) return _open.Select(o => new WebBrowserConnection(o.FactionId, o.PlayerName, o.ConnectedUtc)).ToList(); }
    }

    /// <summary>A one-time join code for a player slot, for the host to hand to a browser player: typed in place of the faction's
    /// token, it works once, within <see cref="HostTicketLifetime"/>. Null when the faction is not a slot of this game.</summary>
    public (string Ticket, DateTime ExpiresUtc)? IssueJoinTicket(int factionId)
    {
        if (_host.GetLobby().Slots.All(s => s.FactionId != factionId)) return null;
        var ticket = _tickets.Issue(factionId, HostTicketLifetime);
        Log?.Invoke($"browser UI: the host made a join code for faction {factionId}");
        return (ticket, DateTime.UtcNow + HostTicketLifetime);
    }

    /// <summary>Starts listening. Throws <see cref="IOException"/> when the port is taken.</summary>
    public void Start()
    {
        _app.StartAsync().GetAwaiter().GetResult();
        Port = new Uri(_app.Urls.First()).Port;
    }

    /// <summary>Stops listening and drops every browser (they come back by themselves when it is started again).</summary>
    public void Dispose()
    {
        OpenSocket[] open;
        lock (_open) open = _open.ToArray();
        foreach (var o in open)
        {
            try { o.Socket.Abort(); } catch (ObjectDisposedException) { }
        }
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { _app.StopAsync(soon.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        ((IDisposable)_app).Dispose();
    }

    private async Task Handle(HttpContext http)
    {
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; "
            + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        headers.CacheControl = "no-cache";

        string path = http.Request.Path.Value ?? "/";
        switch (path)
        {
            case "/ws": await ServeSocket(http).ConfigureAwait(false); return;
            case "/api/lobby" when HttpMethods.IsGet(http.Request.Method):
                var lobby = _host.GetLobby();
                var empires = _server.NewEmpirePolicy.Enabled ? lobby.NewEmpires : null;
                await Json(http, new WebLobby(lobby.GameName, lobby.Slots, MayJoinLocally(http.Request), empires?.Allowed ?? _newcomers, empires)).ConfigureAwait(false);
                return;
            case "/api/local-join" when HttpMethods.IsPost(http.Request.Method): await LocalJoin(http).ConfigureAwait(false); return;
            case "/api/mp/players" or "/api/mp/chat": await MultiplayerHttp.Handle(http, _chat, IsOwnOrigin(http.Request)).ConfigureAwait(false); return;
            // The Host / Admin drawer (AdminAndSaveView.cs): the host's browser only may act; anyone may read the status.
            case not null when path.StartsWith("/api/admin/", StringComparison.Ordinal): await _admin.Handle(http, IsOwnOrigin(http.Request)).ConfigureAwait(false); return;
            case "/api/newcomer" when (_newcomers || _server.NewEmpirePolicy.Enabled) && HttpMethods.IsPost(http.Request.Method): await TakeInNewcomer(http).ConfigureAwait(false); return;
            // Quick fleet orders (CombatAndStandingOrdersView): no game state is read, the commands go back over the player's socket.
            case "/api/quick-orders" when HttpMethods.IsGet(http.Request.Method): await Json(http, CombatAndStandingOrdersView.Templates).ConfigureAwait(false); return;
            case "/api/quick-orders/plan" when HttpMethods.IsPost(http.Request.Method): await PlanQuickOrder(http).ConfigureAwait(false); return;
            // The Logistics & Refit window's calculators: pure sums over what the browser posts, no game state (LogisticsAndRefitView.cs).
            case "/api/logistics/forecast" when HttpMethods.IsPost(http.Request.Method): await Calculate<ForecastRequest, ForecastPayload>(http, LogisticsAndRefitView.Forecast).ConfigureAwait(false); return;
            case "/api/logistics/routes" when HttpMethods.IsPost(http.Request.Method): await Calculate<RouteRequest, RouteResult>(http, LogisticsAndRefitView.Routes).ConfigureAwait(false); return;
            case "/api/logistics/refit" when HttpMethods.IsPost(http.Request.Method): await Calculate<RefitRequest, RefitEstimate>(http, LogisticsAndRefitView.Refit).ConfigureAwait(false); return;
            // The Codex: the game's static mod data and the rules glossary, read-only (CodexView.cs).
            case "/api/codex" when HttpMethods.IsGet(http.Request.Method): await Json(http, _codex ??= CodexView.Build(_host.StaticData)).ConfigureAwait(false); return;
        }
        if ((HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            && Assets.TryGetValue(path == "/" ? "/index.html" : path, out var asset))
        {
            http.Response.ContentType = asset.ContentType;
            http.Response.ContentLength = asset.Bytes.Length;
            if (HttpMethods.IsGet(http.Request.Method)) await http.Response.Body.WriteAsync(asset.Bytes).ConfigureAwait(false);
            return;
        }
        http.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    private async Task ServeSocket(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        // Browsers let any page open a socket to any address, and say which page it was: only ours may.
        if (!IsOwnOrigin(http.Request)) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
        var socket = await http.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var open = new OpenSocket(socket, DateTime.UtcNow);
        lock (_open) _open.Add(open);
        string from = http.Connection.RemoteIpAddress?.ToString() ?? "an unknown address";
        Log?.Invoke($"browser UI: a browser connected from {from}");
        WebSocketWireChannel? channel = null;
        var member = _chat.Join(frame => channel!.Send(frame, CancellationToken.None));
        channel = new WebSocketWireChannel(socket, frame => OnConnect(frame, open, member), _chat, member);
        try
        {
            await _host.ServeAsync(new Web3dPreviewChannel(channel, _host.Game)).ConfigureAwait(false);
        }
        finally
        {
            _chat.Leave(member);
            lock (_open) _open.Remove(open);
            Log?.Invoke($"browser UI: a browser from {from} left" + (open.FactionId is { } id ? $" (faction {id})" : ""));
        }
    }

    private sealed class OpenSocket
    {
        public OpenSocket(System.Net.WebSockets.WebSocket socket, DateTime connectedUtc) => (Socket, ConnectedUtc) = (socket, connectedUtc);
        public System.Net.WebSockets.WebSocket Socket { get; }
        public DateTime ConnectedUtc { get; }
        public int? FactionId { get; set; }
        public string? PlayerName { get; set; }
    }

    /// <summary>
    /// The browser's connect request as the game server takes it: a join ticket becomes the faction's token, and the mod hash is
    /// this server's own, because the browser holds no mods (it draws what this server sends).
    /// </summary>
    private WireFrame OnConnect(WireFrame frame, OpenSocket open, MultiplayerChatHub.Member member)
    {
        ConnectRequest? request;
        try { request = frame.Body is { } body ? WireJson.Deserialize<ConnectRequest>(body) : null; }
        catch (JsonException) { request = null; }
        if (request == null) return frame;   // refused by the game server, as any malformed connect is

        lock (_open) { open.FactionId = request.FactionId; open.PlayerName = NetworkGameHost.CleanPlayerName(request.PlayerName); }
        _chat.Connecting(member, frame.Id, request.FactionId, open.PlayerName);
        Log?.Invoke($"browser UI: a browser asks to play faction {request.FactionId?.ToString() ?? "(none)"}"
            + (open.PlayerName is { } who ? $" as {who}" : ""));

        if (request.Credential is { } c && c.StartsWith(JoinTickets.Prefix, StringComparison.Ordinal))
            request = request with { Credential = request.FactionId is { } id && _tickets.Redeem(c, id) ? _tokens.GetOrCreate(id) : null };
        request = request with { ModManifestHash = _server.ExpectedModManifestHash };
        return new WireFrame { Op = frame.Op, Id = frame.Id, Body = JsonSerializer.SerializeToElement(request, WireJson.Options) };
    }

    private async Task LocalJoin(HttpContext http)
    {
        // The JSON content type makes a browser ask before another site's page may send this; the origin check refuses it anyway.
        if (!MayJoinLocally(http.Request) || !IsOwnOrigin(http.Request) || !http.Request.HasJsonContentType())
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        var request = await Read<LocalJoinRequest>(http).ConfigureAwait(false);
        if (request == null || _host.GetLobby().Slots.All(s => s.FactionId != request.FactionId))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        await Json(http, new LocalJoinTicket(_tickets.Issue(request.FactionId))).ConfigureAwait(false);
        Log?.Invoke($"browser UI: a browser on this machine joins faction {request.FactionId} without a token");
    }

    private async Task PlanQuickOrder(HttpContext http)
    {
        if (!IsOwnOrigin(http.Request) || !http.Request.HasJsonContentType())
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (await Read<QuickOrderRequest>(http).ConfigureAwait(false) is not { } request)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        await Json(http, CombatAndStandingOrdersView.Plan(request)).ConfigureAwait(false);
    }

    /// <summary>How long after one newcomer the next may come: each takes a faction slot for good.</summary>
    public static readonly TimeSpan NewcomerInterval = TimeSpan.FromSeconds(10);

    private async Task TakeInNewcomer(HttpContext http)
    {
        if (!IsOwnOrigin(http.Request) || !http.Request.HasJsonContentType())
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (await Read<NewcomerRequest>(http).ConfigureAwait(false) is not { } request)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        NewcomerSeat seat;
        if (_server.NewEmpirePolicy.Enabled)
        {
            // The game's own rules (NetworkGameHost spaces them out). The host may be placing it: this can wait that long.
            var r = await _host.StartNewEmpireAsync(new NewEmpireRequest(request.Name ?? "", request.Abbreviation, request.SpeciesId,
                request.PremadeSystemId, request.PlayerName)).ConfigureAwait(false);
            seat = new NewcomerSeat(r.FactionId, r.Token, r.Refusal, r.SystemName);
        }
        else lock (_newcomerLock)
        {
            if (DateTime.UtcNow < _nextNewcomer) seat = new NewcomerSeat(null, null, "Someone has only just arrived. Try again in a few seconds.");
            else
            {
                var (id, token, refusal) = _host.AddNewcomer(request.Name);
                seat = new NewcomerSeat(id, token, refusal);
                if (id != null) _nextNewcomer = DateTime.UtcNow + NewcomerInterval;
            }
        }
        Log?.Invoke(seat.FactionId is { } founded
            ? $"browser UI: a newcomer founded faction {founded}"
            : $"browser UI: a newcomer was turned away: {seat.Refusal}");
        await Json(http, seat).ConfigureAwait(false);
    }

    private static async Task Calculate<TRequest, TResult>(HttpContext http, Func<TRequest, TResult> sum) where TRequest : class
    {
        if (!IsOwnOrigin(http.Request) || !http.Request.HasJsonContentType())
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        TRequest? request;
        try { request = await Read<TRequest>(http).ConfigureAwait(false); }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException) { request = null; }   // over the body limit
        if (request == null) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        await Json(http, sum(request)).ConfigureAwait(false);
    }

    /// <summary>
    /// The visitor is a browser on this machine, looking at this machine by name. The name keeps out a page whose own domain was
    /// pointed at 127.0.0.1, and a forwarding header means a proxy is passing on somebody else.
    /// </summary>
    private bool MayJoinLocally(HttpRequest request)
        => _localJoin
           && request.HttpContext.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote)
           && request.Host.Host is "localhost" or "127.0.0.1" or "[::1]"
           && !request.Headers.ContainsKey("X-Forwarded-For") && !request.Headers.ContainsKey("Forwarded");

    /// <summary>No Origin (not a browser) or this very server's.</summary>
    private static bool IsOwnOrigin(HttpRequest request)
    {
        string origin = request.Headers.Origin.ToString();
        return origin.Length == 0
            || Uri.TryCreate(origin, UriKind.Absolute, out var uri) && string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<T?> Read<T>(HttpContext http) where T : class
    {
        try { return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, WireJson.Options).ConfigureAwait(false); }
        catch (JsonException) { return null; }
    }

    private static Task Json<T>(HttpContext http, T body)
    {
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.Body.WriteAsync(WireJson.SerializeToUtf8(body)).AsTask();
    }

    private static Dictionary<string, (byte[], string)> LoadAssets()
    {
        const string root = "wwwroot";
        var assembly = typeof(WebGameHost).Assembly;
        var assets = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(root + "/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            assets[name[root.Length..].Replace('\\', '/')] = (copy.ToArray(), Path.GetExtension(name) switch
            {
                ".html" => "text/html; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".svg" => "image/svg+xml",
                _ => "application/octet-stream",
            });
        }
        return assets;
    }

    private sealed class NoSignals : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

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
/// <paramref name="Newcomers"/>: anyone may found a faction.</summary>
public sealed record WebLobby(string GameName, IReadOnlyList<LobbySlot> Slots, bool LocalJoin, bool Newcomers = false);

/// <summary>Ask for a ticket to join as this faction from the server's own machine.</summary>
public sealed record LocalJoinRequest(int FactionId);
public sealed record LocalJoinTicket(string Ticket);

/// <summary>Found a faction of one's own. The answer is the only time its token is sent; a refusal says why instead.</summary>
public sealed record NewcomerRequest(string Name);
public sealed record NewcomerSeat(int? FactionId, string? Token, string? Refusal);

/// <summary>
/// The browser bridge: serves the browser UI over HTTP and carries its WebSocket into a <see cref="NetworkGameHost"/>, which binds
/// it to a session by the faction's token exactly as it does a TCP client. There is no second auth or visibility path here.
/// <list type="bullet">
/// <item><c>GET /</c> and its assets: the UI, built into this assembly.</item>
/// <item><c>GET /api/lobby</c>: the claimable slots, as the TCP lobby gives them.</item>
/// <item><c>POST /api/local-join</c>: a one-time join ticket, only with <c>localJoin</c> on and only from this machine.</item>
/// <item><c>POST /api/newcomer</c>: a faction and its token for a new player, only with <c>newcomers</c> on.</item>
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

    /// <param name="localJoin">Let a browser on this machine join any slot without its token. Needs a loopback <paramref name="bind"/>.</param>
    /// <param name="newcomers">Let any visitor found a faction, up to the server's player limit.</param>
    /// <param name="port">0 lets the system pick; see <see cref="Port"/>.</param>
    public WebGameHost(NetworkGameHost host, EngineGameServer server, FactionTokenStore tokens, IPAddress bind, int port, bool localJoin = false, bool newcomers = false)
    {
        if (localJoin && !IPAddress.IsLoopback(bind))
            throw new ArgumentException("Joining without a token is only for a server bound to this machine (127.0.0.1).");
        (_host, _server, _tokens, _localJoin, _newcomers) = (host, server, tokens, localJoin, newcomers);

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

    /// <summary>Starts listening. Throws <see cref="IOException"/> when the port is taken.</summary>
    public void Start()
    {
        _app.StartAsync().GetAwaiter().GetResult();
        Port = new Uri(_app.Urls.First()).Port;
    }

    public void Dispose()
    {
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
                await Json(http, new WebLobby(lobby.GameName, lobby.Slots, MayJoinLocally(http.Request), _newcomers)).ConfigureAwait(false);
                return;
            case "/api/local-join" when HttpMethods.IsPost(http.Request.Method): await LocalJoin(http).ConfigureAwait(false); return;
            case "/api/newcomer" when _newcomers && HttpMethods.IsPost(http.Request.Method): await TakeInNewcomer(http).ConfigureAwait(false); return;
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
        await _host.ServeAsync(new WebSocketWireChannel(socket, OnConnect)).ConfigureAwait(false);
    }

    /// <summary>
    /// The browser's connect request as the game server takes it: a join ticket becomes the faction's token, and the mod hash is
    /// this server's own, because the browser holds no mods (it draws what this server sends).
    /// </summary>
    private WireFrame OnConnect(WireFrame frame)
    {
        ConnectRequest? request;
        try { request = frame.Body is { } body ? WireJson.Deserialize<ConnectRequest>(body) : null; }
        catch (JsonException) { request = null; }
        if (request == null) return frame;   // refused by the game server, as any malformed connect is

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
        lock (_newcomerLock)
        {
            if (DateTime.UtcNow < _nextNewcomer) seat = new NewcomerSeat(null, null, "Someone has only just arrived. Try again in a few seconds.");
            else
            {
                var (id, token, refusal) = _host.AddNewcomer(request.Name);
                seat = new NewcomerSeat(id, token, refusal);
                if (id != null) _nextNewcomer = DateTime.UtcNow + NewcomerInterval;
            }
        }
        await Json(http, seat).ConfigureAwait(false);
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

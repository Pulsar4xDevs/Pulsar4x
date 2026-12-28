using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Server.Web;

/// <summary>One chat line. <paramref name="Seq"/> rises by one per line, so a browser asks for what came after the last it has.</summary>
public sealed record ChatMessage(long Seq, DateTime SentUtc, int FactionId, string FactionName, string PlayerName, string Text);

/// <summary>A player in the session HUD: desktop (TCP) or browser, and whether its browser socket has joined a faction yet.</summary>
public sealed record MultiplayerPlayer(int FactionId, string FactionName, string? PlayerName, string Client, string Status, DateTime? ConnectedUtc);

public sealed record MultiplayerPlayers(string GameName, IReadOnlyList<MultiplayerPlayer> Players);

/// <summary>Sent to a browser once its connect succeeds: the key that proves who it is to the chat endpoints.</summary>
public sealed record ChatHello(string Key, int FactionId, string FactionName, string? PlayerName, long LastSeq);

public sealed record ChatSendRequest(string? Key, string? Text);
public sealed record ChatHistory(IReadOnlyList<ChatMessage> Messages, long LastSeq);

/// <summary>
/// The browser players' chat and the session summary the multiplayer HUD shows. History is kept in memory only, the newest
/// <see cref="MaxHistory"/> lines; nothing is saved with the game. A browser may chat once its own connect succeeded: the hub
/// watches the connect answer go out on that socket and then hands it a key over the same socket (<c>mp-hello</c>). New lines
/// are pushed to every joined browser as <c>mp-chat</c> frames.
/// </summary>
public sealed class MultiplayerChatHub
{
    public const int MaxHistory = 200;
    public const int MaxTextLength = 500;
    public const string HelloOp = "mp-hello", ChatOp = "mp-chat";

    private readonly Func<LobbyInfo> _lobby;
    private readonly List<ChatMessage> _history = new();
    private readonly List<Member> _members = new();
    private long _seq;

    public MultiplayerChatHub(Func<LobbyInfo> lobby) => _lobby = lobby;

    /// <summary>One browser socket. Its key is null until its connect succeeded.</summary>
    public sealed class Member
    {
        private readonly SemaphoreSlim _sending = new(1, 1);
        internal Member(Func<WireFrame, Task> send, DateTime connectedUtc) => (Send, ConnectedUtc) = (send, connectedUtc);
        internal Func<WireFrame, Task> Send { get; }
        public DateTime ConnectedUtc { get; }
        public int? FactionId { get; internal set; }
        public string? PlayerName { get; internal set; }
        public string? Key { get; internal set; }
        internal int ConnectId { get; set; } = -1;

        /// <summary>One message at a time on the socket: the game server's writer and a chat broadcast may come together.</summary>
        internal async Task Write(WireFrame frame)
        {
            await _sending.WaitAsync().ConfigureAwait(false);
            try { await Send(frame).ConfigureAwait(false); }
            finally { _sending.Release(); }
        }
    }

    public Member Join(Func<WireFrame, Task> send)
    {
        var m = new Member(send, DateTime.UtcNow);
        lock (_members) _members.Add(m);
        return m;
    }

    public void Leave(Member m) { lock (_members) _members.Remove(m); }

    /// <summary>The browser asked to connect as this faction and name, in the frame with this id.</summary>
    public void Connecting(Member m, int frameId, int? factionId, string? playerName)
    {
        lock (_members) { m.ConnectId = frameId; m.FactionId = factionId; m.PlayerName = playerName; m.Key = null; }
    }

    /// <summary>A frame on its way to the browser. Called by the channel, after the frame went out.</summary>
    internal async Task Sent(Member m, WireFrame frame)
    {
        if (frame.Op != WireOp.Response || frame.Id != m.ConnectId || frame.Body is not { } body) return;
        bool success = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("Success", out var s) && s.ValueKind == JsonValueKind.True;
        ChatHello hello;
        lock (_members)
        {
            m.ConnectId = -1;
            if (!success) m.FactionId = null;   // refused: it holds no faction, and must not show as joining one
            if (!success || m.FactionId is not { } id) return;
            m.Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
            hello = new ChatHello(m.Key, id, FactionName(id), m.PlayerName, Interlocked.Read(ref _seq));
        }
        await m.Write(Frame(HelloOp, hello)).ConfigureAwait(false);
    }

    /// <summary>A frame from the browser for the hub rather than the game server. True when it was ours.</summary>
    internal bool Received(Member m, WireFrame frame)
    {
        if (frame.Op != ChatOp) return false;
        string? text = null;
        if (frame.Body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty("Text", out var t) && t.ValueKind == JsonValueKind.String) text = t.GetString();
        _ = Post(m.Key, text);
        return true;
    }

    /// <summary>The joined browser with this key, or null.</summary>
    public Member? ByKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_members) return _members.FirstOrDefault(m => m.Key != null && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(m.Key), System.Text.Encoding.ASCII.GetBytes(key)));
    }

    /// <summary>Cleans the text to one trimmed line of at most <see cref="MaxTextLength"/>; null when nothing is left.</summary>
    public static string? CleanText(string? raw)
    {
        if (raw == null) return null;
        var kept = new string(raw.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return kept.Length == 0 || kept.Length > MaxTextLength ? null : kept;
    }

    /// <summary>Adds a line from the browser with this key and sends it to every joined browser. Null with the reason when refused.</summary>
    public async Task<(ChatMessage? Message, string? Refusal)> Post(string? key, string? text)
    {
        var from = ByKey(key);
        if (from?.FactionId is not { } faction) return (null, "not joined");
        if (CleanText(text) is not { } clean) return (null, $"a message is 1 to {MaxTextLength} characters");
        ChatMessage message;
        Member[] to;
        lock (_members)
        {
            message = new ChatMessage(++_seq, DateTime.UtcNow, faction, FactionName(faction), from.PlayerName ?? "Player", clean);
            _history.Add(message);
            if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            to = _members.Where(m => m.Key != null).ToArray();
        }
        var frame = Frame(ChatOp, message);
        foreach (var m in to)
        {
            try { await m.Write(frame).ConfigureAwait(false); }
            catch (Exception e) when (e is not OutOfMemoryException) { }   // that browser is going; its socket's own loop ends it
        }
        return (message, null);
    }

    /// <summary>The lines after <paramref name="since"/>, oldest first.</summary>
    public ChatHistory History(long since)
    {
        lock (_members) return new ChatHistory(_history.Where(m => m.Seq > since).ToList(), _seq);
    }

    /// <summary>Who plays: each claimed slot, as a browser when one of our sockets holds it, else as a desktop client.</summary>
    public MultiplayerPlayers Players()
    {
        var lobby = _lobby();
        Member[] joined;
        lock (_members) joined = _members.Where(m => m.FactionId != null).ToArray();
        var players = new List<MultiplayerPlayer>();
        foreach (var slot in lobby.Slots)
        {
            var browser = joined.FirstOrDefault(m => m.FactionId == slot.FactionId && m.Key != null);
            if (browser != null) players.Add(new MultiplayerPlayer(slot.FactionId, slot.Name, browser.PlayerName, "browser", "connected", browser.ConnectedUtc));
            else if (slot.Claimed) players.Add(new MultiplayerPlayer(slot.FactionId, slot.Name, slot.PlayerName, "desktop", "connected", null));
            else if (joined.FirstOrDefault(m => m.FactionId == slot.FactionId) is { } joining)
                players.Add(new MultiplayerPlayer(slot.FactionId, slot.Name, joining.PlayerName, "browser", "joining", joining.ConnectedUtc));
            else players.Add(new MultiplayerPlayer(slot.FactionId, slot.Name, null, "none", "free", null));
        }
        return new MultiplayerPlayers(lobby.GameName, players);
    }

    private string FactionName(int id) => _lobby().Slots.FirstOrDefault(s => s.FactionId == id)?.Name ?? $"Faction {id}";

    private static WireFrame Frame(string op, object body)
        => new() { Op = op, Id = 0, Body = JsonSerializer.SerializeToElement(body, body.GetType(), WireJson.Options) };
}

/// <summary>
/// The HUD's HTTP endpoints. <c>GET /api/mp/players</c> says no more than the lobby already does, so it is open.
/// <c>GET /api/mp/chat?since=N</c> wants the socket's key in <c>X-Chat-Key</c>; <c>POST /api/mp/chat</c> takes
/// <c>{Key, Text}</c> as JSON from this server's own page only.
/// </summary>
internal static class MultiplayerHttp
{
    public const string KeyHeader = "X-Chat-Key";

    public static async Task Handle(HttpContext http, MultiplayerChatHub hub, bool ownOrigin)
    {
        var request = http.Request;
        string path = request.Path.Value ?? "";
        if (path == "/api/mp/players" && HttpMethods.IsGet(request.Method)) { await Json(http, hub.Players()).ConfigureAwait(false); return; }
        if (path != "/api/mp/chat") { http.Response.StatusCode = StatusCodes.Status404NotFound; return; }

        if (HttpMethods.IsGet(request.Method))
        {
            if (hub.ByKey(request.Headers[KeyHeader].ToString()) == null) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            long.TryParse(request.Query["since"].ToString(), out long since);
            await Json(http, hub.History(since)).ConfigureAwait(false);
            return;
        }
        if (!HttpMethods.IsPost(request.Method)) { http.Response.StatusCode = StatusCodes.Status405MethodNotAllowed; return; }
        if (!ownOrigin || !request.HasJsonContentType()) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
        ChatSendRequest? send;
        try { send = await JsonSerializer.DeserializeAsync<ChatSendRequest>(request.Body, WireJson.Options).ConfigureAwait(false); }
        catch (JsonException) { send = null; }
        if (send == null) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        if (hub.ByKey(send.Key) == null) { http.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
        var (message, refusal) = await hub.Post(send.Key, send.Text).ConfigureAwait(false);
        if (message == null) { http.Response.StatusCode = StatusCodes.Status400BadRequest; await Json(http, new { Refusal = refusal }).ConfigureAwait(false); return; }
        await Json(http, message).ConfigureAwait(false);
    }

    private static Task Json<T>(HttpContext http, T body)
    {
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.Body.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(body, body!.GetType(), WireJson.Options)).AsTask();
    }
}

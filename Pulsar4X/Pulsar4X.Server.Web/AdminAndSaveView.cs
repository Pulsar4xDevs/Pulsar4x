using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Server.Web;

/// <summary>A seat as the Host / Admin drawer lists it: the session HUD's player row, and whether it is the host's.</summary>
public sealed record AdminSeat(int FactionId, string FactionName, string? PlayerName, string Client, string Status, bool IsHost, DateTime? ConnectedUtc);

/// <summary>What the drawer shows. Anyone may read it (it says no more than the lobby and the clock bar); only the host may act.
/// <paramref name="CanKick"/> is false: the server has no way to drop a seat yet.</summary>
public sealed record AdminDrawerStatus(
    bool IsHost, string Role, string GameName, DateTime GameDate, bool IsRunning, TimePolicy TimePolicy, PauseStatus? Pause,
    IReadOnlyList<AdminSeat> Seats, bool SnapshotsEnabled, bool CanKick, DateTime ServerNowUtc);

/// <summary>Pause, Resume or StepOnce (the host console's clock actions); <paramref name="StepSeconds"/> is an optional one-off step.</summary>
public sealed record AdminTimeRequest(AdminClockAction Action, double? StepSeconds = null);

public sealed record AdminJoinCodeRequest(int FactionId);

/// <summary>A one-time join code, typed in place of the faction's token at <paramref name="JoinUrl"/>.</summary>
public sealed record AdminJoinCode(int FactionId, string Code, DateTime ExpiresUtc, string JoinUrl);

public sealed record AdminActionResult(bool Success, string? Reason = null);

public sealed record SnapshotCreateRequest(string? Name);
public sealed record SnapshotInfo(string Name, DateTime CreatedUtc, long SizeBytes);
public sealed record SnapshotList(bool Enabled, int MaxCount, IReadOnlyList<SnapshotInfo> Snapshots);

/// <summary>
/// Named saves of the running game in one directory of the server's: <c>&lt;name&gt;.sav</c>, the name only letters, digits,
/// dash and underscore (so it can never leave the directory), at most <see cref="MaxCount"/> of them and each under
/// <see cref="MaxBytes"/>. The save itself is the server's own (<see cref="HostedGameSaver"/>).
/// </summary>
public sealed class SnapshotStore
{
    public const int MaxCount = 20;
    public const int MaxNameLength = 48;
    public const long MaxBytes = 512L * 1024 * 1024;
    private const string Extension = ".sav";
    private static readonly Regex ValidName = new("^[A-Za-z0-9_-]{1," + MaxNameLength + "}$", RegexOptions.CultureInvariant);

    private readonly Func<string, HostedGameSaver.Result> _save;
    private readonly object _lock = new();

    public SnapshotStore(string directory, Func<string, HostedGameSaver.Result> save)
    {
        Directory = Path.GetFullPath(directory);
        _save = save;
    }

    public string Directory { get; }

    public static bool IsValidName(string? name) => name != null && ValidName.IsMatch(name);

    public IReadOnlyList<SnapshotInfo> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return Array.Empty<SnapshotInfo>();
        return new DirectoryInfo(Directory).GetFiles("*" + Extension)
            .Where(f => IsValidName(Path.GetFileNameWithoutExtension(f.Name)))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new SnapshotInfo(Path.GetFileNameWithoutExtension(f.Name), f.LastWriteTimeUtc, f.Length))
            .ToList();
    }

    /// <summary>Saves the game as this name, over an older snapshot of the same name. The reason when refused.</summary>
    public (SnapshotInfo? Snapshot, string? Refusal) Create(string? name)
    {
        if (!IsValidName(name)) return (null, $"A snapshot name is 1 to {MaxNameLength} letters, digits, dashes or underscores.");
        lock (_lock)
        {
            string path = PathOf(name!);
            if (!File.Exists(path) && List().Count >= MaxCount) return (null, $"There are already {MaxCount} snapshots; delete one first.");
            System.IO.Directory.CreateDirectory(Directory);
            var r = _save(path);
            if (!r.Success) return (null, r.Error ?? "The save failed.");
            var file = new FileInfo(path);
            if (file.Length > MaxBytes)
            {
                file.Delete();
                return (null, "The snapshot was too large and was not kept.");
            }
            return (new SnapshotInfo(name!, file.LastWriteTimeUtc, file.Length), null);
        }
    }

    public bool Delete(string? name)
    {
        if (!IsValidName(name)) return false;
        lock (_lock)
        {
            string path = PathOf(name!);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    private string PathOf(string name)
    {
        string path = Path.GetFullPath(Path.Combine(Directory, name + Extension));
        // The name's characters already keep it inside; this is the second lock on the same door.
        if (!string.Equals(Path.GetDirectoryName(path), Directory, StringComparison.Ordinal)) throw new ArgumentException("bad snapshot name");
        return path;
    }
}

/// <summary>
/// The browser's Host / Admin drawer, under <c>/api/admin/</c>. The host is the browser whose chat key (<c>X-Chat-Key</c>, handed
/// over its game socket once its connect succeeded) belongs to the host faction; every other visitor reads the status only.
/// Each action goes through the same server calls as the host console's admin channel.
/// <list type="bullet">
/// <item><c>GET status</c>: the clock, the time rules, the seats, and whether this browser is the host.</item>
/// <item><c>POST time</c> (<see cref="AdminTimeRequest"/>), <c>POST time-rules</c> (<see cref="TimePolicy"/>).</item>
/// <item><c>POST join-code</c>: a one-time code for a slot, good for <see cref="WebGameHost.HostTicketLifetime"/>.</item>
/// <item><c>GET snapshots</c>, <c>POST snapshots</c> (create), <c>POST snapshots/delete</c>.</item>
/// </list>
/// A refused action is 403; a malformed one 400.
/// </summary>
internal sealed class AdminAndSaveView
{
    private readonly EngineGameServer _server;
    private readonly Func<LobbyInfo> _lobby;
    private readonly MultiplayerChatHub _chat;
    private readonly Func<int, (string Ticket, DateTime ExpiresUtc)?> _issueTicket;
    private readonly Func<SnapshotStore?> _snapshots;

    public AdminAndSaveView(EngineGameServer server, Func<LobbyInfo> lobby, MultiplayerChatHub chat,
        Func<int, (string Ticket, DateTime ExpiresUtc)?> issueTicket, Func<SnapshotStore?> snapshots)
        => (_server, _lobby, _chat, _issueTicket, _snapshots) = (server, lobby, chat, issueTicket, snapshots);

    public async Task Handle(HttpContext http, bool ownOrigin)
    {
        var request = http.Request;
        string path = request.Path.Value ?? "";
        bool get = HttpMethods.IsGet(request.Method), post = HttpMethods.IsPost(request.Method);
        var status = _server.GetAdminStatus(_lobby());
        bool isHost = IsHost(request, status);

        if (path == "/api/admin/status" && get) { await Json(http, Status(status, isHost)).ConfigureAwait(false); return; }
        if (path == "/api/admin/snapshots" && get)
        {
            var store = _snapshots();
            await Json(http, new SnapshotList(store != null, SnapshotStore.MaxCount, store?.List() ?? Array.Empty<SnapshotInfo>())).ConfigureAwait(false);
            return;
        }
        if (!post || path is not ("/api/admin/time" or "/api/admin/time-rules" or "/api/admin/join-code" or "/api/admin/snapshots" or "/api/admin/snapshots/delete"))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        // The JSON content type makes a browser ask before another site's page may send this; the origin check refuses it anyway.
        if (!isHost || !ownOrigin || !request.HasJsonContentType())
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            await Json(http, new AdminActionResult(false, "Only the host may do this.")).ConfigureAwait(false);
            return;
        }

        switch (path)
        {
            case "/api/admin/time":
                if (await Read<AdminTimeRequest>(http).ConfigureAwait(false) is not { } time
                    || time.Action is not (AdminClockAction.Pause or AdminClockAction.Resume or AdminClockAction.StepOnce)
                    || time.StepSeconds is { } s && !(s > 0 && s <= 365 * 86400))
                {
                    await Fail(http, "Pause, Resume or StepOnce, with an optional step of up to a year.").ConfigureAwait(false);
                    return;
                }
                if (_server.SmHoldsClock && time.Action != AdminClockAction.Pause)
                {
                    await Json(http, new AdminActionResult(false, "The clock is held while the console is in a Reveal or Edit SM session.")).ConfigureAwait(false);
                    return;
                }
                var step = time.StepSeconds is { } sec ? TimeSpan.FromSeconds(sec) : (TimeSpan?)null;
                await Json(http, _server.AdminControlClock(new AdminClockRequest(time.Action, step))
                    ? new AdminActionResult(true) : new AdminActionResult(false, "Bad clock request.")).ConfigureAwait(false);
                return;

            case "/api/admin/time-rules":
                if (await Read<TimePolicy>(http).ConfigureAwait(false) is not { } policy) { await Fail(http, "No time rules given.").ConfigureAwait(false); return; }
                var changed = _server.AdminSetTimePolicy(policy);
                await Json(http, new AdminActionResult(changed.Accepted, changed.RejectionReason)).ConfigureAwait(false);
                return;

            case "/api/admin/join-code":
                if (await Read<AdminJoinCodeRequest>(http).ConfigureAwait(false) is not { } want) { await Fail(http, "Which faction?").ConfigureAwait(false); return; }
                if (_issueTicket(want.FactionId) is not { } ticket) { await Fail(http, $"Faction {want.FactionId} is not a player slot of this game.").ConfigureAwait(false); return; }
                string url = $"{request.Scheme}://{request.Host.Value}/";
                await Json(http, new AdminJoinCode(want.FactionId, ticket.Ticket, ticket.ExpiresUtc, url)).ConfigureAwait(false);
                return;

            case "/api/admin/snapshots":
            case "/api/admin/snapshots/delete":
                if (_snapshots() is not { } store) { await Json(http, new AdminActionResult(false, "This server keeps no snapshots.")).ConfigureAwait(false); return; }
                if (await Read<SnapshotCreateRequest>(http).ConfigureAwait(false) is not { } named || !SnapshotStore.IsValidName(named.Name))
                {
                    await Fail(http, $"A snapshot name is 1 to {SnapshotStore.MaxNameLength} letters, digits, dashes or underscores.").ConfigureAwait(false);
                    return;
                }
                if (path.EndsWith("/delete", StringComparison.Ordinal))
                {
                    await Json(http, store.Delete(named.Name) ? new AdminActionResult(true) : new AdminActionResult(false, "No snapshot of that name.")).ConfigureAwait(false);
                    return;
                }
                // The save stops the clock and waits for it; off the request thread, the way the admin channel runs it.
                var (made, refusal) = await Task.Run(() => store.Create(named.Name)).ConfigureAwait(false);
                if (made == null) await Json(http, new AdminActionResult(false, refusal)).ConfigureAwait(false);
                else await Json(http, made).ConfigureAwait(false);
                return;
        }
    }

    private bool IsHost(HttpRequest request, AdminStatus status)
        => _chat.ByKey(request.Headers[MultiplayerHttp.KeyHeader].ToString())?.FactionId is { } id
           && status.Slots.Any(s => s.FactionId == id && s.IsHostFaction);

    private AdminDrawerStatus Status(AdminStatus status, bool isHost)
    {
        var hostIds = status.Slots.Where(s => s.IsHostFaction).Select(s => s.FactionId).ToHashSet();
        var seats = _chat.Players().Players
            .Select(p => new AdminSeat(p.FactionId, p.FactionName, p.PlayerName, p.Client, p.Status, hostIds.Contains(p.FactionId), p.ConnectedUtc))
            .ToList();
        return new AdminDrawerStatus(isHost, isHost ? "host" : "guest", status.GameName, status.GameDate, status.IsRunning, status.TimePolicy,
            status.Pause, seats, _snapshots() != null, CanKick: false, status.ServerNowUtc);
    }

    private static async Task<T?> Read<T>(HttpContext http) where T : class
    {
        try { return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, WireJson.Options).ConfigureAwait(false); }
        catch (JsonException) { return null; }
        catch (BadHttpRequestException) { return null; }   // over the body limit
    }

    private static Task Fail(HttpContext http, string reason)
    {
        http.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Json(http, new AdminActionResult(false, reason));
    }

    private static Task Json<T>(HttpContext http, T body)
    {
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.Body.WriteAsync(WireJson.SerializeToUtf8(body)).AsTask();
    }
}

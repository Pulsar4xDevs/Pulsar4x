using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;

namespace Pulsar4X.Api.Net;

/// <summary>
/// Client side of the host console's admin channel (<see cref="AdminOp"/>). Connects to 127.0.0.1 only. Typical use:
/// <c>var h = AdminChannelClient.ReadHandoff(path); var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token);</c>.
/// Pushed events (after <see cref="SubscribeAsync"/>) arrive on <see cref="EventReceived"/> on the reader thread.
/// The token is kept only for the hello and is never logged.
/// </summary>
public sealed class AdminChannelClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, Pending> _pending = new();
    private int _ended;
    private readonly CancellationTokenSource _cts = new();
    private int _nextId;

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public event Action<GameEventEnvelope>? EventReceived;
    /// <summary>Raised on the reader thread when the server closes the connection or it drops.</summary>
    public event Action? ConnectionLost;

    private AdminChannelClient(TcpClient tcp)
    {
        _tcp = tcp; _stream = tcp.GetStream();
        _ = Task.Run(ReadLoop);
    }

    /// <summary>Read the server's launch handoff file. Null while it does not exist yet (the server is still starting).</summary>
    public static AdminHandoff? ReadHandoff(string path)
    {
        try { return File.Exists(path) ? WireJson.Deserialize<AdminHandoff>(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Connect to 127.0.0.1:<paramref name="port"/> and say hello. Throws <see cref="UnauthorizedAccessException"/> when the token is refused.</summary>
    public static async Task<AdminChannelClient> ConnectAsync(int port, string token, CancellationToken ct = default)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Loopback, port, ct).ConfigureAwait(false);
        var c = new AdminChannelClient(tcp);
        var r = await c.RequestAsync<AdminResult>(AdminOp.Hello, new AdminHello(token)).ConfigureAwait(false);
        if (r is not { Success: true })
        {
            c.Dispose();
            throw new UnauthorizedAccessException(r?.Reason ?? "Admin channel refused the connection.");
        }
        return c;
    }

    // Replies that are result records never come back null: a missing reply is a Success=false result with TimedOut or
    // ConnectionLost set (and a Reason). The getters (status, clock, policy, log) still return null when there is no reply; use
    // CallAsync to tell a timeout from a lost connection.
    public Task<AdminStatus?> GetStatusAsync() => RequestAsync<AdminStatus>(AdminOp.Status, null);
    public Task<AdminClock?> GetClockAsync() => RequestAsync<AdminClock>(AdminOp.GetClock, null);
    public Task<AdminResult?> ControlClockAsync(AdminClockRequest request) => ResultAsync(AdminOp.Clock, request);

    /// <summary>Save. The server acknowledges at once with an <see cref="AdminProgress"/> frame (<paramref name="onProgress"/>) and keeps
    /// sending them while it works; the timeout is inactivity (no frame at all for that long), default <see cref="SaveTimeout"/>.</summary>
    public async Task<AdminSaveResult?> SaveAsync(string? path = null, TimeSpan? timeout = null, Action<AdminProgress>? onProgress = null)
        => SaveReply(await CallAsync<AdminSaveResult>(AdminOp.Save, new AdminSaveRequest(path), timeout ?? SaveTimeout, onProgress).ConfigureAwait(false));

    /// <summary>Save, then the server exits. Success false = it did not save and keeps running. A TimedOut result means the server was
    /// silent for the whole window, not that the save failed: do not kill it on that alone. Same ack and timeout rules as <see cref="SaveAsync"/>.</summary>
    public async Task<AdminSaveResult?> ShutdownAsync(TimeSpan? timeout = null, Action<AdminProgress>? onProgress = null)
        => SaveReply(await CallAsync<AdminSaveResult>(AdminOp.Shutdown, null, timeout ?? SaveTimeout, onProgress).ConfigureAwait(false));

    /// <summary>Default inactivity window for save and shutdown: 5 minutes (the server's heartbeat is every 5 s).</summary>
    public static readonly TimeSpan SaveTimeout = TimeSpan.FromMinutes(5);

    public Task<AdminResult?> SubscribeAsync() => ResultAsync(AdminOp.Subscribe, null);
    public Task<AdminResult?> TimeControlAsync(TimeControlRequest request) => ResultAsync(AdminOp.Time, request);
    public Task<AdminResult?> SetTimePolicyAsync(TimePolicy policy) => ResultAsync(AdminOp.SetTimePolicy, policy);

    /// <summary>Founds a new player's faction. Null when there was no reply. Building star systems can take a while.</summary>
    public async Task<AdminNewcomerResult?> AddNewcomerAsync(string name)
        => (await CallAsync<AdminNewcomerResult>(AdminOp.AddNewcomer, new AdminNewcomerRequest(name), SaveTimeout).ConfigureAwait(false)).Value;

    public Task<AdminResult?> PlaceNewEmpireAsync(string requestId, string? systemId) => ResultAsync(AdminOp.PlaceNewEmpire, new AdminPlaceNewEmpire(requestId, systemId));

    public Task<AdminWebStatus?> GetWebStatusAsync() => RequestAsync<AdminWebStatus>(AdminOp.WebStatus, null);

    /// <summary>Starting the browser UI binds a port and may wait for its old connections to close: allow it longer than a status read.</summary>
    public async Task<AdminResult?> ControlWebAsync(AdminWebControlRequest request)
    {
        var r = await CallAsync<AdminResult>(AdminOp.WebControl, request, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        return r.Status switch
        {
            AdminCallStatus.TimedOut => new AdminResult(false, "No reply from the server in time.", TimedOut: true),
            AdminCallStatus.ConnectionLost => new AdminResult(false, "The admin connection was lost.", ConnectionLost: true),
            _ => r.Value,
        };
    }

    public async Task<AdminJoinTicketResult?> GetJoinTicketAsync(int factionId)
    {
        var r = await CallAsync<AdminJoinTicketResult>(AdminOp.JoinTicket, new AdminJoinTicketRequest(factionId)).ConfigureAwait(false);
        return r.Status switch
        {
            AdminCallStatus.TimedOut => new AdminJoinTicketResult(false, "No reply from the server in time.", TimedOut: true),
            AdminCallStatus.ConnectionLost => new AdminJoinTicketResult(false, "The admin connection was lost.", ConnectionLost: true),
            _ => r.Value,
        };
    }

    public Task<SmConsentPolicy?> GetSmPolicyAsync() => RequestAsync<SmConsentPolicy>(AdminOp.GetSmPolicy, null);
    public Task<AdminResult?> SetSmPolicyAsync(SmConsentPolicy policy) => ResultAsync(AdminOp.SetSmPolicy, policy);

    /// <summary>Resolves when the request is decided. That can be a long time (the empty-server wait defaults to 1 hour, up to 7 days),
    /// so by default there is no client-side timeout: end it by disposing the client or <see cref="CancelSmAsync"/>. Pass
    /// <paramref name="wait"/> to cap it (then a missed deadline is <c>Success=false, TimedOut=true</c>). Prefer
    /// <see cref="RequestSmPendingAsync"/> for a console UI.</summary>
    public async Task<AdminSmRequestResult?> RequestSmAsync(SmActionKind action, TimeSpan? wait = null)
        => SmReply(await CallAsync<AdminSmRequestResult>(AdminOp.SmRequest, new AdminSmRequest(action), wait ?? Timeout.InfiniteTimeSpan).ConfigureAwait(false));

    /// <summary>Starts the request and returns at once (Outcome Pending, or the final outcome if already decided). Follow it with
    /// <see cref="SubscribeAsync"/> + <see cref="EventReceived"/> (SmConsentVote with the same RequestId) or <see cref="GetStatusAsync"/>.</summary>
    public async Task<AdminSmRequestResult?> RequestSmPendingAsync(SmActionKind action)
        => SmReply(await CallAsync<AdminSmRequestResult>(AdminOp.SmRequest, new AdminSmRequest(action, WaitForOutcome: false)).ConfigureAwait(false));

    public Task<AdminResult?> CancelSmAsync() => ResultAsync(AdminOp.SmCancel, null);
    public Task<AdminResult?> EnterSmAsync() => ResultAsync(AdminOp.SmEnter, null);
    public Task<AdminResult?> LeaveSmAsync() => ResultAsync(AdminOp.SmLeave, null);
    public Task<AdminSmLog?> GetSmLogAsync() => RequestAsync<AdminSmLog>(AdminOp.SmLog, null);

    /// <summary>Build a fresh full-visibility snapshot on the server (in SM only) and describe it. Usually use <see cref="GetSmSnapshotAsync"/>.</summary>
    public async Task<AdminSmSnapshotInfo?> RequestSmSnapshotAsync(TimeSpan? timeout = null)
    {
        var r = await CallAsync<AdminSmSnapshotInfo>(AdminOp.SmSnapshot, null, timeout ?? SnapshotTimeout).ConfigureAwait(false);
        return r.Status switch
        {
            AdminCallStatus.TimedOut => new AdminSmSnapshotInfo(false, "No reply from the server in time.", TimedOut: true),
            AdminCallStatus.ConnectionLost => new AdminSmSnapshotInfo(false, "The admin connection was lost.", ConnectionLost: true),
            _ => r.Value,
        };
    }

    public async Task<AdminSmSnapshotChunk?> GetSmSnapshotChunkAsync(Guid snapshotId, int index)
    {
        var r = await CallAsync<AdminSmSnapshotChunk>(AdminOp.SmSnapshotChunk, new AdminSmSnapshotChunkRequest(snapshotId, index), SnapshotTimeout).ConfigureAwait(false);
        return r.Status switch
        {
            AdminCallStatus.TimedOut => new AdminSmSnapshotChunk(false, "No reply from the server in time.", snapshotId, index, null, TimedOut: true),
            AdminCallStatus.ConnectionLost => new AdminSmSnapshotChunk(false, "The admin connection was lost.", snapshotId, index, null, ConnectionLost: true),
            _ => r.Value,
        };
    }

    /// <summary>Request a snapshot, fetch every chunk, check the hash, and decode it. On failure <see cref="AdminSmSnapshot.Events"/>
    /// is empty and <see cref="AdminSmSnapshot.Reason"/> says why (Info.RetryAfterMs set = throttled, try again later).</summary>
    public async Task<AdminSmSnapshot> GetSmSnapshotAsync(Action<int, int>? onChunk = null)
    {
        var info = await RequestSmSnapshotAsync().ConfigureAwait(false);
        if (info is not { Success: true }) return AdminSmSnapshot.Failed(info, info?.Reason ?? "No snapshot.");
        using var buffer = new MemoryStream((int)Math.Min(info.CompressedBytes, int.MaxValue));
        for (int i = 0; i < info.ChunkCount; i++)
        {
            var chunk = await GetSmSnapshotChunkAsync(info.SnapshotId, i).ConfigureAwait(false);
            if (chunk is not { Success: true, Data: { } data }) return AdminSmSnapshot.Failed(info, chunk?.Reason ?? "A snapshot chunk is missing.");
            buffer.Write(data, 0, data.Length);
            onChunk?.Invoke(i + 1, info.ChunkCount);
        }
        var bytes = buffer.ToArray();
        if (info.Sha256 != null && !string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), info.Sha256, StringComparison.OrdinalIgnoreCase))
            return AdminSmSnapshot.Failed(info, "The snapshot did not arrive intact.");
        return new AdminSmSnapshot(info, AdminSmSnapshot.Decode(bytes), null);
    }

    /// <summary>Snapshot requests can wait for the engine thread while time runs (Observe), and a big galaxy takes a moment.</summary>
    public static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(60);

    public async Task<AdminSmEditResult?> SmEditAsync(AdminSmEdit edit)
    {
        var r = await CallAsync<AdminSmEditResult>(AdminOp.SmEdit, edit).ConfigureAwait(false);
        return r.Status switch
        {
            AdminCallStatus.TimedOut => new AdminSmEditResult(false, "No reply from the server in time.", TimedOut: true),
            AdminCallStatus.ConnectionLost => new AdminSmEditResult(false, "The admin connection was lost.", ConnectionLost: true),
            _ => r.Value,
        };
    }

    private async Task<AdminResult?> ResultAsync(string op, object? body)
    {
        var r = await CallAsync<AdminResult>(op, body).ConfigureAwait(false);
        return r.Status switch
        {
            AdminCallStatus.TimedOut => new AdminResult(false, "No reply from the server in time.", TimedOut: true),
            AdminCallStatus.ConnectionLost => new AdminResult(false, "The admin connection was lost.", ConnectionLost: true),
            _ => r.Value,
        };
    }

    private static AdminSaveResult? SaveReply(AdminReply<AdminSaveResult> r) => r.Status switch
    {
        AdminCallStatus.TimedOut => new AdminSaveResult(false, null, "The server did not answer in time (it may still be saving).", TimedOut: true),
        AdminCallStatus.ConnectionLost => new AdminSaveResult(false, null, "The admin connection was lost.", ConnectionLost: true),
        _ => r.Value,
    };

    private static AdminSmRequestResult? SmReply(AdminReply<AdminSmRequestResult> r) => r.Status switch
    {
        AdminCallStatus.TimedOut => new AdminSmRequestResult(false, "No reply from the server in time.", null, SmAccessOutcome.Failed, TimedOut: true),
        AdminCallStatus.ConnectionLost => new AdminSmRequestResult(false, "The admin connection was lost.", null, SmAccessOutcome.Failed, ConnectionLost: true),
        _ => r.Value,
    };

    /// <summary>The value, or null on a timeout or a lost connection. Use <see cref="CallAsync{T}"/> to tell which.</summary>
    public async Task<T?> RequestAsync<T>(string op, object? body, TimeSpan? timeout = null) where T : class
        => (await CallAsync<T>(op, body, timeout).ConfigureAwait(false)).Value;

    private sealed class Pending
    {
        public readonly TaskCompletionSource<JsonElement?> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<AdminProgress>? OnProgress;
        public long LastActivityTicks = Environment.TickCount64;
    }

    /// <summary>One request, with the reason a reply is missing. The timeout is inactivity: any reply or progress frame for this request
    /// restarts it. <see cref="Timeout.InfiniteTimeSpan"/> never times out (it still ends with the connection). Default
    /// <see cref="RequestTimeout"/>.</summary>
    public async Task<AdminReply<T>> CallAsync<T>(string op, object? body, TimeSpan? timeout = null, Action<AdminProgress>? onProgress = null) where T : class
    {
        if (Volatile.Read(ref _ended) == 1) return new AdminReply<T>(AdminCallStatus.ConnectionLost, null);
        int id = Interlocked.Increment(ref _nextId);
        var pending = new Pending { OnProgress = onProgress };
        _pending[id] = pending;
        var frame = new WireFrame { Op = op, Id = id, Body = body == null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), WireJson.Options) };
        try
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try { await WireFraming.WriteAsync(_stream, frame, _cts.Token).ConfigureAwait(false); }
            finally { _writeLock.Release(); }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException)
        {
            _pending.TryRemove(id, out _);
            return new AdminReply<T>(AdminCallStatus.ConnectionLost, null);
        }
        var limit = timeout ?? RequestTimeout;
        try
        {
            while (!pending.Tcs.Task.IsCompleted)
            {
                if (limit == Timeout.InfiniteTimeSpan) { await pending.Tcs.Task.ConfigureAwait(false); break; }
                var left = limit - TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref pending.LastActivityTicks));
                if (left <= TimeSpan.Zero) return new AdminReply<T>(AdminCallStatus.TimedOut, null);
                await Task.WhenAny(pending.Tcs.Task, Task.Delay(left)).ConfigureAwait(false);
            }
        }
        finally { _pending.TryRemove(id, out _); }
        var body2 = pending.Tcs.Task.Result;
        if (body2 is not { } el) return new AdminReply<T>(Volatile.Read(ref _ended) == 1 ? AdminCallStatus.ConnectionLost : AdminCallStatus.Ok, null);
        return new AdminReply<T>(AdminCallStatus.Ok, WireJson.Deserialize<T>(el));
    }

    private async Task ReadLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var f = await WireFraming.ReadAsync(_stream, WireFraming.MaxServerFrameBytes, _cts.Token).ConfigureAwait(false);
                if (f == null) break;
                if (f.Op == WireOp.Response && _pending.TryGetValue(f.Id, out var p)) { Interlocked.Exchange(ref p.LastActivityTicks, Environment.TickCount64); p.Tcs.TrySetResult(f.Body); }
                else if (f.Op == AdminOp.Progress && _pending.TryGetValue(f.Id, out var q))
                {
                    Interlocked.Exchange(ref q.LastActivityTicks, Environment.TickCount64);
                    if (f.Body is { } pb && WireJson.Deserialize<AdminProgress>(pb) is { } prog) { try { q.OnProgress?.Invoke(prog); } catch (Exception) { /* a UI callback must not stop the reader */ } }
                }
                else if (f.Op == WireOp.Event && f.Body is { } b && WireJson.Deserialize<GameEventEnvelope>(b) is { } evt) EventReceived?.Invoke(evt);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException or InvalidDataException or JsonException) { }
        Volatile.Write(ref _ended, 1);
        foreach (var kv in _pending) kv.Value.Tcs.TrySetResult(null);
        if (!_cts.IsCancellationRequested) ConnectionLost?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _stream.Dispose(); } catch { }
        try { _tcp.Dispose(); } catch { }
    }
}

public enum AdminCallStatus { Ok = 0, TimedOut = 1, ConnectionLost = 2 }

/// <summary>A reply, or why there is none. <see cref="Value"/> is null unless <see cref="Status"/> is Ok (and null if the body was empty).</summary>
public sealed record AdminReply<T>(AdminCallStatus Status, T? Value) where T : class;

/// <summary>A decoded SM snapshot: the GameMaster's initial-state events. <see cref="ToGalaxy"/> replays them through the same
/// mapping a live session uses, so a console can render it with the normal client views.</summary>
public sealed record AdminSmSnapshot(AdminSmSnapshotInfo? Info, IReadOnlyList<GameEventEnvelope> Events, string? Reason)
{
    public bool Success => Reason == null && Info is { Success: true };

    internal static AdminSmSnapshot Failed(AdminSmSnapshotInfo? info, string reason) => new(info, Array.Empty<GameEventEnvelope>(), reason);

    /// <summary>gunzip + parse the payload (<see cref="AdminSmSnapshotInfo.GzipJsonEnvelopes"/>).</summary>
    public static IReadOnlyList<GameEventEnvelope> Decode(byte[] compressed)
    {
        using var gz = new System.IO.Compression.GZipStream(new MemoryStream(compressed), System.IO.Compression.CompressionMode.Decompress);
        return JsonSerializer.Deserialize<List<GameEventEnvelope>>(gz, WireJson.Options) ?? new List<GameEventEnvelope>();
    }

    /// <summary>A fresh client galaxy built from the snapshot (a new one per snapshot; it does not update itself).</summary>
    public IClientGalaxy ToGalaxy()
    {
        var galaxy = new Clients.ClientGalaxy();
        foreach (var e in Events) Clients.InProcessAdapter.Apply(galaxy, e);
        return galaxy;
    }
}

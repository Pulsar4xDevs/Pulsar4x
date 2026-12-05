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
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement?>> _pending = new();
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

    public Task<AdminStatus?> GetStatusAsync() => RequestAsync<AdminStatus>(AdminOp.Status, null);
    public Task<AdminClock?> GetClockAsync() => RequestAsync<AdminClock>(AdminOp.GetClock, null);
    public Task<AdminResult?> ControlClockAsync(AdminClockRequest request) => RequestAsync<AdminResult>(AdminOp.Clock, request);
    /// <summary>Waits for the stop and the write (the clock is stopped first), so allow up to a minute.</summary>
    public Task<AdminSaveResult?> SaveAsync(string? path = null) => RequestAsync<AdminSaveResult>(AdminOp.Save, new AdminSaveRequest(path), TimeSpan.FromSeconds(90));
    /// <summary>Save, then the server exits. Success false = it did not save, and keeps running.</summary>
    public Task<AdminSaveResult?> ShutdownAsync() => RequestAsync<AdminSaveResult>(AdminOp.Shutdown, null, TimeSpan.FromSeconds(90));
    public Task<AdminResult?> SubscribeAsync() => RequestAsync<AdminResult>(AdminOp.Subscribe, null);
    public Task<AdminResult?> TimeControlAsync(TimeControlRequest request) => RequestAsync<AdminResult>(AdminOp.Time, request);
    public Task<AdminResult?> SetTimePolicyAsync(TimePolicy policy) => RequestAsync<AdminResult>(AdminOp.SetTimePolicy, policy);
    public Task<SmConsentPolicy?> GetSmPolicyAsync() => RequestAsync<SmConsentPolicy>(AdminOp.GetSmPolicy, null);
    public Task<AdminResult?> SetSmPolicyAsync(SmConsentPolicy policy) => RequestAsync<AdminResult>(AdminOp.SetSmPolicy, policy);
    /// <summary>Resolves when the vote is decided: allow the policy's TimeoutSeconds plus a margin (default 11 minutes, the longest allowed).</summary>
    public Task<AdminSmRequestResult?> RequestSmAsync(SmActionKind action, TimeSpan? wait = null)
        => RequestAsync<AdminSmRequestResult>(AdminOp.SmRequest, new AdminSmRequest(action), wait ?? TimeSpan.FromSeconds(SmConsentPolicy.MaxTimeoutSeconds + 60));
    public Task<AdminResult?> CancelSmAsync() => RequestAsync<AdminResult>(AdminOp.SmCancel, null);
    public Task<AdminResult?> EnterSmAsync() => RequestAsync<AdminResult>(AdminOp.SmEnter, null);
    public Task<AdminResult?> LeaveSmAsync() => RequestAsync<AdminResult>(AdminOp.SmLeave, null);
    public Task<AdminSmLog?> GetSmLogAsync() => RequestAsync<AdminSmLog>(AdminOp.SmLog, null);

    public async Task<T?> RequestAsync<T>(string op, object? body, TimeSpan? timeout = null) where T : class
    {
        int id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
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
            return null;
        }
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout ?? RequestTimeout)).ConfigureAwait(false);
        _pending.TryRemove(id, out _);
        if (done != tcs.Task) return null;
        return tcs.Task.Result is { } el ? WireJson.Deserialize<T>(el) : null;
    }

    private async Task ReadLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var f = await WireFraming.ReadAsync(_stream, WireFraming.MaxServerFrameBytes, _cts.Token).ConfigureAwait(false);
                if (f == null) break;
                if (f.Op == WireOp.Response && _pending.TryRemove(f.Id, out var tcs)) tcs.TrySetResult(f.Body);
                else if (f.Op == WireOp.Event && f.Body is { } b && WireJson.Deserialize<GameEventEnvelope>(b) is { } evt) EventReceived?.Invoke(evt);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException or InvalidDataException or JsonException) { }
        foreach (var kv in _pending) kv.Value.TrySetResult(null);
        if (!_cts.IsCancellationRequested) ConnectionLost?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _stream.Dispose(); } catch { }
        try { _tcp.Dispose(); } catch { }
    }
}

using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Api.Clients;

/// <summary>
/// An <see cref="IGameServer"/> that forwards over a TCP connection to a <c>Pulsar4X.Server.Host</c>.
/// The session is bound by the server at connect; the <see cref="PlayerSession"/> arguments are only
/// checked locally, and are never what the server trusts (rule 1).
///
/// Reads (<see cref="PreviewMove"/> etc.) block for the reply, up to <see cref="RequestTimeout"/>; they run
/// on the UI thread today, and the server answers from already-known data.
/// </summary>
public sealed class RemoteGameServer : IGameServer, IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement?>> _pending = new();
    private Action<GameEventEnvelope>? _handler;
    private int _nextId;
    private CancellationTokenSource? _cts;
    private PlayerSession _session = PlayerSession.None;

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Raised (on the reader thread) when the connection drops without a Disconnect.</summary>
    public event Action? ConnectionLost;

    /// <summary>
    /// Why the reader loop stopped on an error other than the connection closing (a frame or event this build could not
    /// read, or a subscriber that threw), or null. Set before <see cref="ConnectionLost"/> is raised.
    /// </summary>
    public string? LastReadError { get; private set; }

    public RemoteGameServer(string host, int port) { _host = host; _port = port; }

    // ----- lobby (before connecting) -----

    /// <summary>Lists the claimable faction slots. Opens a short-lived connection.</summary>
    public async Task<LobbyInfo?> GetLobbyAsync(CancellationToken ct = default)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(_host, _port, ct).ConfigureAwait(false);
        var s = tcp.GetStream();
        await WireFraming.WriteAsync(s, new WireFrame { Op = WireOp.ListLobby, Id = 1 }, ct).ConfigureAwait(false);
        var reply = await WireFraming.ReadAsync(s, WireFraming.MaxServerFrameBytes, ct).ConfigureAwait(false);
        return reply?.Body is { } b ? WireJson.Deserialize<LobbyInfo>(b) : null;
    }

    /// <summary>Founds a new empire (<see cref="WireOp.StartNewEmpire"/>) on a short-lived connection. The answer may take as long as the
    /// host has to place it: bound it with <paramref name="ct"/>.</summary>
    public async Task<NewEmpireResult?> StartNewEmpireAsync(NewEmpireRequest request, CancellationToken ct = default)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(_host, _port, ct).ConfigureAwait(false);
        var s = tcp.GetStream();
        await WireFraming.WriteAsync(s, new WireFrame { Op = WireOp.StartNewEmpire, Id = 1, Body = JsonSerializer.SerializeToElement(request, WireJson.Options) }, ct).ConfigureAwait(false);
        var reply = await WireFraming.ReadAsync(s, WireFraming.MaxServerFrameBytes, ct).ConfigureAwait(false);
        return reply?.Body is { } b ? WireJson.Deserialize<NewEmpireResult>(b) : null;
    }

    // ----- connection -----

    public ConnectResult Connect(ConnectRequest request)
    {
        CloseSocket();
        try
        {
            _tcp = new TcpClient();
            _tcp.Connect(_host, _port);
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            CloseSocket();
            return ConnectResult.Fail("Could not reach server: " + e.Message);
        }
        _stream = _tcp.GetStream();
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ReadLoop(_stream, _cts.Token));

        var body = Request(WireOp.Connect, request);
        var result = body is { } b ? WireJson.Deserialize<ConnectResult>(b) : null;
        if (result is not { Success: true })
        {
            CloseSocket();
            return result ?? ConnectResult.Fail("No reply from server.");
        }
        _session = result.Session;
        return result;
    }

    public void Disconnect(PlayerSession session)
    {
        if (_stream != null) Send(WireOp.Disconnect, null);
        CloseSocket();
    }

    public void Dispose() => CloseSocket();

    private void CloseSocket()
    {
        _cts?.Cancel();
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null; _tcp = null; _cts = null;
        _session = PlayerSession.None;
        foreach (var p in _pending.Values) p.TrySetResult(null);
        _pending.Clear();
    }

    // ----- IGameServer -----

    public void SetTimeControl(PlayerSession session, TimeControlRequest request) => Send(WireOp.TimeControl, request);

    public CommandResult SubmitCommand(PlayerSession session, GameCommand command)
        => Reply<CommandResult>(Request(WireOp.Command, command, typeof(GameCommand))) ?? CommandResult.Reject("No reply from server.");

    public TripPreview PreviewMove(PlayerSession session, int shipId, int bodyId, MoveOrderOptions? options = null)
        => Reply<TripPreview>(Request(WireOp.PreviewMove, new PreviewMoveBody(shipId, bodyId, options))) ?? TripPreview.None("No reply from server.");

    public GoodAppraisal AppraiseGood(PlayerSession session, int colonyId, string cargoId, long quantity = 1)
        => Reply<GoodAppraisal>(Request(WireOp.AppraiseGood, new AppraiseBody(colonyId, cargoId, quantity)))
           ?? GoodAppraisal.None(cargoId ?? "", cargoId ?? "", quantity, "No reply from server.");

    public PriceIntelView GetPriceIntel(PlayerSession session, int colonyId)
        => Reply<PriceIntelView>(Request(WireOp.PriceIntel, new ColonyBody(colonyId))) ?? PriceIntelView.Locked(colonyId, "No reply from server.");

    public ProfitHintsView GetProfitHints(PlayerSession session, int colonyId)
        => Reply<ProfitHintsView>(Request(WireOp.ProfitHints, new ColonyBody(colonyId))) ?? ProfitHintsView.Locked(colonyId, "No reply from server.");

    public ShipMapModel? GetShipModel(PlayerSession session, int shipId)
        => Reply<ShipMapModel>(Request(WireOp.ShipModel, new ShipBody(shipId)));

    public ShipMapModel? GetDesignModel(PlayerSession session, string designId)
        => Reply<ShipMapModel>(Request(WireOp.DesignModel, new DesignBody(designId)));

    public TransferWindowTable PreviewTransferWindows(PlayerSession session, string systemId, int? originBodyId = null)
        => Reply<TransferWindowTable>(Request(WireOp.TransferWindows, new TransferBody(systemId, originBodyId)))
           ?? TransferWindowTable.None(systemId ?? "", originBodyId ?? -1, "No reply from server.");

    public DeltaVMapView PreviewDeltaVMap(PlayerSession session, string systemId)
        => Reply<DeltaVMapView>(Request(WireOp.DeltaVMap, new SystemBody(systemId)))
           ?? DeltaVMapView.None(systemId ?? "", "No reply from server.");

    /// <summary>The faction's designer data (projected on the server; see <see cref="DesignDataSnapshot"/>). Null if refused.</summary>
    public GoodInfoView? GetGoodInfo(PlayerSession session, string goodId, int? placeId)
        => Reply<GoodInfoView>(Request(WireOp.GoodInfo, new GoodInfoBody(goodId, placeId)));

    public GroundForcesView GetGroundForces(PlayerSession session)
        => Reply<GroundForcesView>(Request(WireOp.GroundForces, null)) ?? GroundForcesView.None("No reply from server.");

    public GroundMarchForecast PreviewMarch(PlayerSession session, int armyId, int colonyId)
        => Reply<GroundMarchForecast>(Request(WireOp.PreviewMarch, new PreviewMarchBody(armyId, colonyId))) ?? new GroundMarchForecast { Refusal = "No reply from server." };

    public GroundDesignStats PreviewGroundDesign(PlayerSession session, GroundDesignSpec design)
        => Reply<GroundDesignStats>(Request(WireOp.PreviewGroundDesign, new GroundDesignBody(design))) ?? GroundDesignStats.None("No reply from server.");

    public GroundKitStats PreviewGroundKit(PlayerSession session, GroundKitSpec kit)
        => Reply<GroundKitStats>(Request(WireOp.PreviewGroundKit, new GroundKitBody(kit))) ?? GroundKitStats.None("No reply from server.");

    public GroundClashView GetGroundClash(PlayerSession session, int battleId, int clash)
        => Reply<GroundClashView>(Request(WireOp.GroundClash, new GroundClashBody(battleId, clash))) ?? GroundClashView.None(battleId, clash, "No reply from server.");

    public GroundInteriorView GetGroundInterior(PlayerSession session, int colonyId)
        => Reply<GroundInteriorView>(Request(WireOp.GroundInterior, new GroundInteriorBody(colonyId))) ?? GroundInteriorView.None(colonyId, "No reply from server.");

    public GroundHitView ReplayGroundHit(PlayerSession session, int battleId, int clash, int hitEvent)
        => Reply<GroundHitView>(Request(WireOp.ReplayGroundHit, new ReplayGroundHitBody(battleId, clash, hitEvent))) ?? GroundHitView.None(battleId, clash, hitEvent, "No reply from server.");

    public DesignDataSnapshot? GetDesignDataSnapshot(PlayerSession session)
        => Reply<DesignDataSnapshot>(Request(WireOp.DesignData, null));

    public void SetSystemFocus(PlayerSession session, string? systemId) => Send(WireOp.Focus, new FocusBody(systemId));

    public IDisposable Subscribe(PlayerSession session, Action<GameEventEnvelope> handler)
    {
        _handler = handler;
        Send(WireOp.Subscribe, null);
        return new Unsubscribe(this, handler);
    }

    private sealed class Unsubscribe(RemoteGameServer owner, Action<GameEventEnvelope> handler) : IDisposable
    {
        public void Dispose() { if (owner._handler == handler) owner._handler = null; }
    }

    // ----- plumbing -----

    private static T? Reply<T>(JsonElement? body) where T : class
        => body is { } b ? WireJson.Deserialize<T>(b) : null;

    private void Send(string op, object? body)
    {
        if (_stream is not { } s) return;
        var frame = new WireFrame { Op = op, Body = body == null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), WireJson.Options) };
        _writeLock.Wait();
        try { WireFraming.WriteAsync(s, frame).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { }
        finally { _writeLock.Release(); }
    }

    private JsonElement? Request(string op, object? body, Type? bodyType = null)
    {
        if (_stream is not { } s) return null;
        int id = Interlocked.Increment(ref _nextId);
        bodyType ??= body?.GetType();
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var frame = new WireFrame { Op = op, Id = id, Body = body == null ? null : JsonSerializer.SerializeToElement(body, bodyType!, WireJson.Options) };
        _writeLock.Wait();
        try { WireFraming.WriteAsync(s, frame).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
        {
            _pending.TryRemove(id, out _);
            return null;
        }
        finally { _writeLock.Release(); }

        if (!tcs.Task.Wait(RequestTimeout)) { _pending.TryRemove(id, out _); return null; }
        return tcs.Task.Result;
    }

    // The grounds of colony sites by their key: the server sends each once on a connection, and after that only its key.
    private readonly ConcurrentDictionary<string, GroundMapView> _grounds = new();

    private GameEventEnvelope WithGrounds(GameEventEnvelope e) => e with
    {
        Entity = e.Entity is { } entity ? WithGround(entity) : null,
        System = e.System is { } s
            ? s with { Entities = s.Entities.Select(WithGround).ToList() }
            : null,
    };

    private EntitySnapshot WithGround(EntitySnapshot entity)
    {
        if (entity.GetView<ColonyGroundView>() is not { } ground) return entity;
        if (ground.Map.Columns > 0) _grounds[ground.Key] = ground.Map;
        // Its key can overtake the ground itself, which is then with the next event: until then the colony has none.
        return _grounds.TryGetValue(ground.Key, out var map) ? entity.With(ground with { Map = map })
            : new EntitySnapshot { Id = entity.Id, FactionId = entity.FactionId, Relation = entity.Relation, Kind = entity.Kind, Views = entity.Views.Where(v => v is not ColonyGroundView).ToArray() };
    }

    private async Task ReadLoop(NetworkStream stream, CancellationToken ct)
    {
        LastReadError = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await WireFraming.ReadAsync(stream, WireFraming.MaxServerFrameBytes, ct).ConfigureAwait(false);
                if (frame == null) break;
                if (frame.Op == WireOp.Event && frame.Body is { } b)
                {
                    GameEventEnvelope? env;
                    try
                    {
                        env = WireJson.Deserialize<GameEventEnvelope>(b);
                    }
                    catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
                    {
                        // One event this build cannot read (a payload type it does not know how to deserialize) is skipped,
                        // so the replies and later events still arrive instead of the loop dying unobserved.
                        LastReadError = $"Skipped a {frame.Op} frame that could not be read: {e.GetType().Name}: {e.Message}";
                        System.Diagnostics.Trace.TraceError("RemoteGameServer: " + LastReadError);
                        continue;
                    }
                    if (env != null) _handler?.Invoke(WithGrounds(env));
                }
                else if (frame.Op == WireOp.Response && _pending.TryRemove(frame.Id, out var tcs))
                    tcs.TrySetResult(frame.Body);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidDataException or OperationCanceledException or SocketException) { }
        catch (Exception e)
        {
            // Anything else (a subscriber throwing, a malformed frame) ends the connection cleanly below rather than
            // leaving an unobserved task exception and callers waiting out their timeouts with no notice.
            if (!ct.IsCancellationRequested)
                LastReadError = $"The connection reader stopped: {e.GetType().Name}: {e.Message}";
            System.Diagnostics.Trace.TraceError("RemoteGameServer: " + LastReadError);
        }

        bool lost = !ct.IsCancellationRequested;
        foreach (var p in _pending.Values) p.TrySetResult(null);
        _pending.Clear();
        if (lost)
        {
            try { stream.Dispose(); } catch { }
            try { ConnectionLost?.Invoke(); } catch { }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Extensions;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Serves one <see cref="EngineGameServer"/> over TCP. Each connection is bound to the single session
    /// the server issues at connect; frames carry no session, so a client cannot speak for another
    /// faction (rule 1). Binding needs the faction's token (<see cref="FactionTokenStore"/>); the in-process
    /// space-master credential is disabled here. Reconnecting with the token replaces the old connection.
    /// Another transport (the browser bridge's WebSockets) hands its clients to <see cref="ServeAsync"/>, so they get the same
    /// sessions, tokens, lobby and limits.
    /// </summary>
    public sealed class NetworkGameHost : IDisposable
    {
        private readonly Game _game;
        private readonly EngineGameServer _server;
        private readonly FactionTokenStore _tokens;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly object _lock = new();
        private readonly Dictionary<int, Connection> _byFaction = new();
        private readonly List<Connection> _all = new();

        public const int MaxConnections = 32;
        /// <summary>The faction port's default bind: every interface (LAN and internet), decided 5 Dec 2026. A server
        /// started with <c>--bind 127.0.0.1</c> stays local. The admin channel (<see cref="AdminControlHost"/>) is always loopback.</summary>
        public const string DefaultBindAddress = "0.0.0.0";
        public const int DefaultPort = 4200;
        /// <summary>A client that falls this far behind is dropped rather than buffered without bound.</summary>
        public const int MaxQueuedFrames = 20_000;
        public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);

        /// <summary>Longest player name kept, in UTF-16 units.</summary>
        public const int MaxPlayerNameLength = 32;

        /// <summary>
        /// A player's chosen name as the server keeps and shows it (the lobby shows it before anyone authenticates): control and
        /// invisible formatting characters (bells, escapes, bidi overrides, zero-width marks) removed, whitespace (newlines and tabs
        /// included) collapsed to one space, trimmed, and cut to <see cref="MaxPlayerNameLength"/> without splitting a surrogate pair.
        /// Null when nothing is left.
        /// </summary>
        public static string? CleanPlayerName(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var b = new System.Text.StringBuilder(Math.Min(raw.Length, 64));
            bool space = false;
            foreach (char c in raw)
            {
                if (char.IsWhiteSpace(c)) { space = b.Length > 0; continue; }   // tabs and newlines become one space
                var cat = char.GetUnicodeCategory(c);
                if (cat is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format) continue;
                if (space) { b.Append(' '); space = false; }
                b.Append(c);
            }
            if (b.Length == 0) return null;
            int len = Math.Min(b.Length, MaxPlayerNameLength);
            if (len < b.Length && char.IsHighSurrogate(b[len - 1])) len--;
            return b.ToString(0, len);
        }


        /// <summary>The game it serves, for a bridge that works something out from it. Never handed to a client.</summary>
        public Game Game => _game;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>The game's mod reference data (minerals, techs, component templates), for the browser's read-only codex.</summary>
        public Pulsar4X.Modding.ModDataStore StaticData => _game.StartingGameData;

        public NetworkGameHost(Game game, EngineGameServer server, FactionTokenStore tokens, IPAddress address, int port)
        {
            (_game, _server, _tokens) = (game, server, tokens);
            _server.AllowSpaceMasterCredential = false;
            _server.FactionBindingAuthorizer = (id, token) => _tokens.Validate(id, token);
            _listener = new TcpListener(address, port);
        }

        public void Start()
        {
            _listener.Start();
            _ = Task.Run(AcceptLoop);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            Connection[] all;
            lock (_lock) all = _all.ToArray();
            foreach (var c in all) c.Close();
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }

                _ = Task.Run(() => ServeAsync(new TcpChannel(tcp)));
            }
        }

        /// <summary>Serves one client over its channel until either side closes it, then disposes the channel. A client over
        /// <see cref="MaxConnections"/> is closed at once.</summary>
        public Task ServeAsync(IWireChannel channel)
        {
            var conn = new Connection(this, channel);
            lock (_lock)
            {
                if (_all.Count >= MaxConnections || _cts.IsCancellationRequested) { channel.Dispose(); return Task.CompletedTask; }
                _all.Add(conn);
            }
            return conn.Run();
        }

        /// <summary>The TCP transport: length-prefixed frames (<see cref="WireFraming"/>).</summary>
        private sealed class TcpChannel : IWireChannel
        {
            private readonly TcpClient _tcp;
            private readonly NetworkStream _stream;

            public TcpChannel(TcpClient tcp)
            {
                _tcp = tcp; _stream = tcp.GetStream();
                tcp.NoDelay = true;
            }

            public Task<WireFrame?> ReadAsync(int maxBytes, CancellationToken ct) => WireFraming.ReadAsync(_stream, maxBytes, ct);
            public Task WriteAsync(WireFrame frame, CancellationToken ct) => WireFraming.WriteAsync(_stream, frame, ct);

            // The grounds (ColonyGroundView.Key) that this client has. One is some hundred kilobytes and never changes, and its colony is
            // pushed again on every clock advance: it goes once, and after that by its key alone (RemoteGameServer puts it back).
            private readonly HashSet<string> _groundsSent = new();

            public GameEventEnvelope? Trim(GameEventEnvelope e) => e with
            {
                Entity = e.Entity is { } entity ? WithGroundOnce(entity) : null,
                System = e.System is { } s
                    ? s with { Entities = s.Entities.Select(WithGroundOnce).ToList() }
                    : null,
            };

            private EntitySnapshot WithGroundOnce(EntitySnapshot entity)
            {
                if (entity.GetView<ColonyGroundView>() is not { } ground) return entity;
                lock (_groundsSent)
                    if (_groundsSent.Add(ground.Key)) return entity;
                return entity.With(ground with { Map = GroundMapView.Empty });
            }

            public void Dispose()
            {
                try { _stream.Dispose(); } catch { }
                try { _tcp.Dispose(); } catch { }
            }
        }

        /// <summary>Founds a new player's faction (<see cref="EngineGameServer.AddNewcomer"/>) and mints its token, which opens its slot.</summary>
        public (int? FactionId, string? Token, string? Refusal) AddNewcomer(string? name)
        {
            var (id, refusal) = _server.AddNewcomer(name);
            return (id, id is { } faction ? _tokens.GetOrCreate(faction) : null, refusal);
        }

        /// <summary>Founds a player's new empire as the game's <see cref="Pulsar4X.Api.NewEmpirePolicy"/> says
        /// (<see cref="EngineGameServer.StartNewEmpireAsync"/>) and mints its token, which opens its slot.</summary>
        public async Task<Pulsar4X.Api.NewEmpireResult> StartNewEmpireAsync(Pulsar4X.Api.NewEmpireRequest? request)
        {
            lock (_lock)
                if (DateTime.UtcNow < _nextNewEmpire)
                    return new Pulsar4X.Api.NewEmpireResult(null, null, "Someone has only just founded an empire. Try again in a few seconds.");
            var (id, refusal, system) = await _server.StartNewEmpireAsync(request).ConfigureAwait(false);
            if (id != null) lock (_lock) _nextNewEmpire = DateTime.UtcNow + NewEmpireInterval;
            return new Pulsar4X.Api.NewEmpireResult(id, id is { } faction ? _tokens.GetOrCreate(faction) : null, refusal, system);
        }

        /// <summary>How long after one new empire the next may be founded: each takes a faction for good.</summary>
        public static readonly TimeSpan NewEmpireInterval = TimeSpan.FromSeconds(10);
        private DateTime _nextNewEmpire;

        /// <summary>What the lobby tells anyone: game name, slots, claimed. Also feeds the admin console's status.</summary>
        public LobbyInfo GetLobby() => Lobby();

        private LobbyInfo Lobby()
        {
            Dictionary<int, string?> claimed;
            lock (_lock) claimed = _byFaction.ToDictionary(kv => kv.Key, kv => kv.Value.PlayerName);
            var slots = _tokens.Slots
                .Where(id => _game.Factions.ContainsKey(id) && id != _game.GameMasterFaction.Id)
                .Select(id => new LobbySlot(id, _game.Factions[id].GetName(id), claimed.ContainsKey(id), claimed.GetValueOrDefault(id)))
                .ToList();
            return new LobbyInfo(_game.Name ?? "Pulsar4X", slots, _server.GetNewEmpireOffer());
        }

        private sealed class Connection
        {
            private readonly NetworkGameHost _host;
            private readonly IWireChannel _channel;
            private readonly Channel<WireFrame> _out = Channel.CreateUnbounded<WireFrame>();
            private int _queued;
            private PlayerSession _session = PlayerSession.None;
            private IDisposable? _subscription;
            private int _closed;
            public string? PlayerName { get; private set; }

            public Connection(NetworkGameHost host, IWireChannel channel) => (_host, _channel) = (host, channel);

            public void Close()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 1) return;
                _out.Writer.TryComplete();
                try { _subscription?.Dispose(); } catch { }
                if (_session.SessionId != Guid.Empty) _host._server.Disconnect(_session);
                lock (_host._lock)
                {
                    _host._all.Remove(this);
                    if (_session.SessionId != Guid.Empty
                        && _host._byFaction.TryGetValue(_session.FactionId, out var c) && c == this)
                        _host._byFaction.Remove(_session.FactionId);
                }
                try { _channel.Dispose(); } catch { }
            }

            private void Post(WireFrame f)
            {
                if (Volatile.Read(ref _closed) == 1) return;
                if (Interlocked.Increment(ref _queued) > MaxQueuedFrames) { Close(); return; }
                _out.Writer.TryWrite(f);
            }

            private void Respond(int id, object? body)
            {
                if (id == 0) return;
                Post(new WireFrame
                {
                    Op = WireOp.Response, Id = id,
                    Body = body == null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), WireJson.Options),
                });
            }

            public async Task Run()
            {
                var ct = _host._cts.Token;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await foreach (var f in _out.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                        {
                            Interlocked.Decrement(ref _queued);
                            await _channel.WriteAsync(f, ct).ConfigureAwait(false);
                        }
                    }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException or WebSocketException) { }
                    Close();
                });

                // One deadline for the whole pre-auth phase: lobby polls and junk frames don't extend it (a new empire the host is
                // placing does, see StartNewEmpire).
                _preAuthDeadline = DateTime.UtcNow + HandshakeTimeout;
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        // Until a session is bound, small frames and a deadline: an unauthenticated peer can't hold resources.
                        bool bound = _session.SessionId != Guid.Empty;
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        if (!bound)
                        {
                            var left = _preAuthDeadline - DateTime.UtcNow;
                            if (left <= TimeSpan.Zero) break;
                            timeout.CancelAfter(left);
                        }
                        var frame = await _channel.ReadAsync(bound ? WireFraming.MaxClientFrameBytes : 64 * 1024, timeout.Token).ConfigureAwait(false);
                        if (frame == null) break;
                        Handle(frame);
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException or InvalidDataException) { }
                catch (JsonException) { }
                // Anything else is a fault in handling this one connection's frame. It must end that connection (below), not
                // leave a read loop dead behind a socket that is still open, with the faction slot claimed and the client
                // waiting on replies that never come. The server and every other connection carry on.
                catch (Exception e) when (e is not OutOfMemoryException) { }
                Close();
            }

            private DateTime _preAuthDeadline;
            private int _foundingEmpire;

            // One at a time on a connection. The answer may wait for the host to place the empire, so the pre-auth deadline is put
            // off for as long as that may take; the connection's reads go on meanwhile.
            private void StartNewEmpire(WireFrame f)
            {
                int id = f.Id;
                if (_session.SessionId != Guid.Empty || Interlocked.Exchange(ref _foundingEmpire, 1) == 1)
                {
                    Respond(id, new Pulsar4X.Api.NewEmpireResult(null, null, "Not now."));
                    return;
                }
                _preAuthDeadline = DateTime.UtcNow + HandshakeTimeout + TimeSpan.FromSeconds(_host._game.NewEmpires.HostTimeoutSeconds + 60);
                var request = Body<Pulsar4X.Api.NewEmpireRequest>(f);
                _ = _host.StartNewEmpireAsync(request).ContinueWith(t =>
                {
                    Respond(id, t.IsCompletedSuccessfully ? t.Result : new Pulsar4X.Api.NewEmpireResult(null, null, "The empire could not be founded."));
                    _preAuthDeadline = DateTime.UtcNow + HandshakeTimeout;
                    Volatile.Write(ref _foundingEmpire, 0);
                }, TaskScheduler.Default);
            }

            private T? Body<T>(WireFrame f) where T : class
            {
                try { return f.Body is { } b ? WireJson.Deserialize<T>(b) : null; }
                catch (JsonException) { return null; }
            }

            private void Handle(WireFrame f)
            {
                var server = _host._server;
                bool bound = _session.SessionId != Guid.Empty;

                // Pre-session operations.
                if (f.Op == WireOp.ListLobby) { Respond(f.Id, _host.Lobby()); return; }
                if (f.Op == WireOp.StartNewEmpire) { StartNewEmpire(f); return; }
                if (f.Op == WireOp.Connect)
                {
                    if (bound) { Respond(f.Id, ConnectResult.Fail("Already connected.")); return; }
                    var req = Body<ConnectRequest>(f);
                    if (req?.FactionId is not int wanted)
                    {
                        Respond(f.Id, ConnectResult.Fail("Faction binding refused."));
                        return;
                    }
                    var result = server.Connect(req);
                    if (result.Success)
                    {
                        Connection? old;
                        lock (_host._lock)
                        {
                            _host._byFaction.TryGetValue(result.Session.FactionId, out old);
                            _host._byFaction[result.Session.FactionId] = this;
                        }
                        _session = result.Session;
                        PlayerName = CleanPlayerName(req.PlayerName);
                        old?.Close();   // reconnect: the token holder replaces any earlier connection
                    }
                    Respond(f.Id, result);
                    return;
                }
                if (!bound) return;   // everything else needs the session the server issued

                switch (f.Op)
                {
                    case WireOp.Subscribe:
                    {
                        _subscription ??= server.Subscribe(_session, e =>
                        {
                            if (_channel.Trim(e) is not { } sent) return;
                            Post(new WireFrame { Op = WireOp.Event, Body = JsonSerializer.SerializeToElement(sent, WireJson.Options) });
                        });
                        // The connection may have closed while the subscription was being built (the client dropped straight
                        // after connecting), when Close() had nothing to dispose yet: do not leave it registered.
                        if (Volatile.Read(ref _closed) == 1) { try { _subscription.Dispose(); } catch { } }
                        break;
                    }
                    case WireOp.Command:
                    {
                        var cmd = Body<GameCommand>(f);
                        Respond(f.Id, cmd == null ? CommandResult.Reject("Malformed command.") : server.SubmitCommand(_session, cmd));
                        break;
                    }
                    case WireOp.TimeControl:
                        if (Body<TimeControlRequest>(f) is { } tc) server.SetTimeControl(_session, tc);
                        break;
                    case WireOp.Focus:
                        if (Body<FocusBody>(f) is { } fb) server.SetSystemFocus(_session, fb.SystemId);
                        break;
                    case WireOp.PreviewMove:
                        if (Body<PreviewMoveBody>(f) is { } pm)
                            Respond(f.Id, server.PreviewMove(_session, pm.ShipId, pm.BodyId, pm.Options));
                        break;
                    case WireOp.AppraiseGood:
                        if (Body<AppraiseBody>(f) is { } ap)
                            Respond(f.Id, server.AppraiseGood(_session, ap.ColonyId, ap.CargoId, ap.Quantity));
                        break;
                    case WireOp.PriceIntel:
                        if (Body<ColonyBody>(f) is { } pi)
                            Respond(f.Id, server.GetPriceIntel(_session, pi.ColonyId));
                        break;
                    case WireOp.ProfitHints:
                        if (Body<ColonyBody>(f) is { } ph)
                            Respond(f.Id, server.GetProfitHints(_session, ph.ColonyId));
                        break;
                    case WireOp.ShipModel:
                        if (Body<ShipBody>(f) is { } sm)
                            Respond(f.Id, server.GetShipModel(_session, sm.ShipId));
                        break;
                    case WireOp.DesignModel:
                        if (Body<DesignBody>(f) is { } dm)
                            Respond(f.Id, server.GetDesignModel(_session, dm.DesignId));
                        break;
                    case WireOp.TransferWindows:
                        if (Body<TransferBody>(f) is { } tw)
                            Respond(f.Id, server.PreviewTransferWindows(_session, tw.SystemId, tw.OriginBodyId));
                        break;
                    case WireOp.DeltaVMap:
                        if (Body<SystemBody>(f) is { } dv)
                            Respond(f.Id, server.PreviewDeltaVMap(_session, dv.SystemId));
                        break;
                    case WireOp.DesignData:
                        Respond(f.Id, server.GetDesignDataSnapshot(_session));
                        break;
                    case WireOp.GoodInfo:
                        if (Body<GoodInfoBody>(f) is { } gi)
                            Respond(f.Id, server.GetGoodInfo(_session, gi.GoodId, gi.PlaceId));
                        break;
                    case WireOp.GroundForces:
                        Respond(f.Id, server.GetGroundForces(_session));
                        break;
                    case WireOp.PreviewMarch:
                        if (Body<PreviewMarchBody>(f) is { } march)
                            Respond(f.Id, server.PreviewMarch(_session, march.ArmyId, march.ColonyId));
                        break;
                    case WireOp.PreviewGroundDesign:
                        if (Body<GroundDesignBody>(f) is { } gd)
                            Respond(f.Id, server.PreviewGroundDesign(_session, gd.Design));
                        break;
                    case WireOp.PreviewGroundKit:
                        if (Body<GroundKitBody>(f) is { } gk)
                            Respond(f.Id, server.PreviewGroundKit(_session, gk.Kit));
                        break;
                    case WireOp.GroundClash:
                        if (Body<GroundClashBody>(f) is { } gc)
                            Respond(f.Id, server.GetGroundClash(_session, gc.BattleId, gc.Clash));
                        break;
                    case WireOp.GroundInterior:
                        if (Body<GroundInteriorBody>(f) is { } gin)
                            Respond(f.Id, server.GetGroundInterior(_session, gin.ColonyId));
                        break;
                    case WireOp.ReplayGroundHit:
                        if (Body<ReplayGroundHitBody>(f) is { } rh)
                            Respond(f.Id, server.ReplayGroundHit(_session, rh.BattleId, rh.Clash, rh.HitEvent));
                        break;
                    case WireOp.PreviewComponentDesign:
                        if (server is IComponentDesignPreviewer previewer && Body<ComponentDesignPreviewBody>(f) is { } cp)
                            Respond(f.Id, previewer.PreviewComponentDesign(_session, cp.TemplateId, cp.Inputs ?? Array.Empty<DesignerInput>()));
                        break;
                    case WireOp.PreviewShipDesign:
                        if (server is IShipDesignPreviewer shipPreviewer && Body<ShipDesignPreviewBody>(f) is { } sp)
                            Respond(f.Id, shipPreviewer.PreviewShipDesign(_session, sp.Components ?? Array.Empty<ShipComponentCount>(), sp.ArmorId ?? "", sp.ArmorThickness, sp.ArmorTopBottom, sp.Station));
                        break;
                    case WireOp.Disconnect:
                        Close();
                        break;
                    // Unknown ops are ignored.
                }
            }
        }
    }
}

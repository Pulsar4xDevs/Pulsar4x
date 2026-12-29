using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// The host console's private control channel (in-client hosting, docs/plans/in-client-hosting.md section 8): a TCP
    /// listener on 127.0.0.1 only, separate from the faction port and its sessions. A connection must come from loopback and
    /// open with <see cref="AdminOp.Hello"/> carrying the per-run admin token (minted here at start, handed to the parent in
    /// the <see cref="AdminHandoff"/> file, compared in constant time, never logged). It drives the clock with host authority,
    /// the time and SM consent policies, and SM requests. One console at a time: a new authenticated connection replaces the
    /// old one. When the console drops, an open SM vote is cancelled and SM ends; the game and the faction port carry on, and
    /// the console can reconnect with the same token.
    /// </summary>
    public sealed class AdminControlHost : IDisposable
    {
        private readonly EngineGameServer _server;
        private readonly Func<LobbyInfo?> _lobby;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly object _lock = new();
        private readonly List<Connection> _all = new();
        private readonly byte[] _token;
        private Connection? _current;

        /// <summary>admin.save: write the game (null path = the server's own save file). Unset = not offered.</summary>
        public Func<string?, HostedGameSaver.Result>? SaveHandler { get; init; }

        /// <summary>Founds a new player's faction by name: its id, or why not.</summary>
        public Func<string, (int? FactionId, string? Refusal)>? NewcomerHandler { get; init; }
        /// <summary>admin.webStatus: the browser UI's state and the server's recent output. Unset = this server has no browser UI.</summary>
        public Func<AdminWebStatus>? WebStatusHandler { get; init; }

        /// <summary>admin.webControl: start, stop or restart the browser UI, the game running on. Unset = not offered.</summary>
        public Func<AdminWebControlRequest, AdminResult>? WebControlHandler { get; init; }

        /// <summary>admin.joinTicket: a one-time browser join code for a faction. Unset = not offered.</summary>
        public Func<int, AdminJoinTicketResult>? JoinTicketHandler { get; init; }

        /// <summary>admin.shutdown: save, then make the server exit (only when the save worked). Unset = not offered.</summary>
        public Func<HostedGameSaver.Result>? ShutdownHandler { get; init; }

        /// <summary>How often a running save or shutdown sends an <see cref="AdminProgress"/> heartbeat.</summary>
        public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromSeconds(5);

        public const int MaxConnections = 4;
        public const int MaxFrameBytes = 256 * 1024;
        public const int PreAuthFrameBytes = 4 * 1024;
        public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

        /// <summary>The admin token for this run. Hand it to the parent through <see cref="WriteHandoffFile"/>; never print it.</summary>
        public string Token { get; }
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public IPAddress Address => ((IPEndPoint)_listener.LocalEndpoint).Address;

        /// <param name="address">Must be a loopback address (default 127.0.0.1); anything else throws.</param>
        /// <param name="port">0 lets the OS pick; the handoff file reports it.</param>
        /// <param name="token">Tests only: a fixed token. Null mints 32 random bytes.</param>
        public AdminControlHost(EngineGameServer server, Func<LobbyInfo?>? lobby = null, int port = 0, IPAddress? address = null, string? token = null)
        {
            address ??= IPAddress.Loopback;
            if (!IPAddress.IsLoopback(address))
                throw new ArgumentException("The admin channel binds to loopback only.", nameof(address));
            _server = server;
            _lobby = lobby ?? (() => null);
            Token = token ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            _token = Encoding.UTF8.GetBytes(Token);
            _listener = new TcpListener(address, port);
        }

        /// <summary>True only for a peer on this machine's loopback.</summary>
        public static bool IsAllowedRemote(EndPoint? remote)
            => remote is IPEndPoint ip && IPAddress.IsLoopback(ip.Address.IsIPv4MappedToIPv6 ? ip.Address.MapToIPv4() : ip.Address);

        public bool CheckToken(string? presented)
            => presented != null && CryptographicOperations.FixedTimeEquals(_token, Encoding.UTF8.GetBytes(presented));

        public void Start()
        {
            _listener.Start();
            _ = Task.Run(AcceptLoop);
        }

        /// <summary>Write the launch handoff (port + token) where the parent asked, owner read/write only on Unix, atomically.</summary>
        public void WriteHandoffFile(string path, int gamePort)
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.SerializeToUtf8Bytes(new AdminHandoff(1, Address.ToString(), Port, Token, Environment.ProcessId, gamePort), WireJson.Options);
            var tmp = full + ".tmp-" + Environment.ProcessId;
            var opts = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var fs = new FileStream(tmp, opts)) fs.Write(json);
            File.Move(tmp, full, overwrite: true);
        }

        /// <summary>A host console is connected and signed in now.</summary>
        public bool ConsoleConnected { get { lock (_lock) return _current != null; } }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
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

                bool refuse;
                lock (_lock) refuse = _all.Count >= MaxConnections;
                if (refuse || !IsAllowedRemote(tcp.Client.RemoteEndPoint)) { tcp.Dispose(); continue; }
                var conn = new Connection(this, tcp);
                lock (_lock) _all.Add(conn);
                _ = Task.Run(conn.Run);
            }
        }

        private sealed class Connection
        {
            private readonly AdminControlHost _host;
            private readonly TcpClient _tcp;
            private readonly NetworkStream _stream;
            private readonly Channel<WireFrame> _out = Channel.CreateBounded<WireFrame>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropWrite });
            private bool _authed;
            private IDisposable? _subscription;
            private int _closed;

            public Connection(AdminControlHost host, TcpClient tcp)
            {
                _host = host; _tcp = tcp; _stream = tcp.GetStream();
                tcp.NoDelay = true;
            }

            public void Close()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 1) return;
                _out.Writer.TryComplete();
                try { _subscription?.Dispose(); } catch { }
                bool wasCurrent;
                lock (_host._lock)
                {
                    _host._all.Remove(this);
                    wasCurrent = _host._current == this;
                    if (wasCurrent) _host._current = null;
                }
                if (wasCurrent && !_host._cts.IsCancellationRequested) _host._server.AdminConnectionLost();
                try { _stream.Dispose(); } catch { }
                try { _tcp.Dispose(); } catch { }
            }

            private void Post(WireFrame f)
            {
                if (Volatile.Read(ref _closed) == 1) return;
                _out.Writer.TryWrite(f);
            }

            private void Respond(int id, object body)
                => Post(new WireFrame { Op = WireOp.Response, Id = id, Body = JsonSerializer.SerializeToElement(body, body.GetType(), WireJson.Options) });

            public async Task Run()
            {
                var ct = _host._cts.Token;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await foreach (var f in _out.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                            await WireFraming.WriteAsync(_stream, f, ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException) { }
                    Close();
                });

                var deadline = DateTime.UtcNow + HandshakeTimeout;
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        if (!_authed)
                        {
                            var left = deadline - DateTime.UtcNow;
                            if (left <= TimeSpan.Zero) break;
                            timeout.CancelAfter(left);
                        }
                        var frame = await WireFraming.ReadAsync(_stream, _authed ? MaxFrameBytes : PreAuthFrameBytes, timeout.Token).ConfigureAwait(false);
                        if (frame == null) break;
                        bool keep;
                        try { keep = Handle(frame); }
                        catch (Exception e) when (e is not (IOException or ObjectDisposedException or SocketException or OperationCanceledException or OutOfMemoryException))
                        {
                            // A fault in one op must not silently kill the read loop (the console would hang with the socket open).
                            Respond(frame.Id, AdminResult.Fail("The server could not handle that request."));
                            keep = true;
                        }
                        if (!keep) break;
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or OperationCanceledException or InvalidDataException or JsonException) { }
                // Let a final refusal reach the peer before the socket goes.
                _out.Writer.TryComplete();
                try { await Task.Delay(50).ConfigureAwait(false); } catch { }
                Close();
            }

            private T? Body<T>(WireFrame f) where T : class
            {
                try { return f.Body is { } b ? WireJson.Deserialize<T>(b) : null; }
                catch (JsonException) { return null; }
            }

            private static AdminResult FromCommand(CommandResult r) => r.Accepted ? AdminResult.Ok() : AdminResult.Fail(r.RejectionReason ?? "Refused.");

            // False closes the connection.
            private bool Handle(WireFrame f)
            {
                var server = _host._server;
                if (!_authed)
                {
                    if (f.Op != AdminOp.Hello) return false;   // nothing but hello before auth, not even a refusal
                    var hello = Body<AdminHello>(f);
                    if (hello == null || !_host.CheckToken(hello.Token))
                    {
                        Respond(f.Id, AdminResult.Fail("Admin token refused."));
                        return false;
                    }
                    if (hello.ProtocolVersion != AdminOp.ProtocolVersion)
                    {
                        Respond(f.Id, AdminResult.Fail($"Admin protocol {AdminOp.ProtocolVersion} required."));
                        return false;
                    }
                    _authed = true;
                    Connection? old;
                    lock (_host._lock) { old = _host._current; _host._current = this; }
                    if (old != null && old != this)
                    {
                        // Hand over without counting it as the console going away.
                        lock (_host._lock) _host._all.Remove(old);
                        old.CloseQuietly();
                    }
                    Respond(f.Id, AdminResult.Ok());
                    return true;
                }

                switch (f.Op)
                {
                    case AdminOp.Status:
                        Respond(f.Id, server.GetAdminStatus(_host._lobby()));
                        break;
                    case AdminOp.GetClock:
                        Respond(f.Id, server.GetAdminClock());
                        break;
                    case AdminOp.Clock:
                        if (Body<AdminClockRequest>(f) is { } held && server.SmHoldsClock && held.Action is AdminClockAction.Resume or AdminClockAction.StepOnce)
                            Respond(f.Id, AdminResult.Fail("The clock is held while the console is in a Reveal or Edit SM session; leave SM to resume."));
                        else
                            Respond(f.Id, Body<AdminClockRequest>(f) is { } cr && server.AdminControlClock(cr) ? AdminResult.Ok() : AdminResult.Fail("Bad clock request."));
                        break;
                    case AdminOp.Save:
                    case AdminOp.Shutdown:
                    {
                        bool isShutdown = f.Op == AdminOp.Shutdown;
                        var saveHandler = _host.SaveHandler; var shutdownHandler = _host.ShutdownHandler;
                        if (isShutdown ? shutdownHandler == null : saveHandler == null)
                        {
                            Respond(f.Id, new AdminSaveResult(false, null, isShutdown ? "This server cannot shut down from the console." : "This server cannot save."));
                            break;
                        }
                        int id = f.Id; string op = f.Op; string? path = isShutdown ? null : Body<AdminSaveRequest>(f)?.Path;
                        void Progress() => Post(new WireFrame { Op = AdminOp.Progress, Id = id,
                            Body = JsonSerializer.SerializeToElement(new AdminProgress(op, "Saving", DateTime.UtcNow), WireJson.Options) });
                        Progress();   // the immediate ack: the server is alive and has started the save
                        // Off the read loop, so the channel keeps answering (status, clock) while the save runs; heartbeats until the reply.
                        _ = Task.Run(() =>
                        {
                            using var beat = new Timer(_ => Progress(), null, _host.ProgressInterval, _host.ProgressInterval);
                            AdminSaveResult reply;
                            try
                            {
                                var r = isShutdown ? shutdownHandler!() : saveHandler!(path);
                                reply = new AdminSaveResult(r.Success, r.Path, r.Error);
                            }
                            catch (Exception e) { reply = new AdminSaveResult(false, null, "Save failed: " + e.Message); }
                            Respond(id, reply);
                        });
                        break;
                    }
                    case AdminOp.Subscribe:
                        _subscription ??= server.SubscribeAdmin(e => Post(new WireFrame { Op = WireOp.Event, Body = JsonSerializer.SerializeToElement(e, WireJson.Options) }));
                        Respond(f.Id, AdminResult.Ok());
                        break;
                    case AdminOp.Time:
                        if (Body<TimeControlRequest>(f) is { } tc && server.SmHoldsClock && tc.Action is TimeControlAction.Start or TimeControlAction.StepOnce or TimeControlAction.RunChunkNow)
                            Respond(f.Id, AdminResult.Fail("The clock is held while the console is in a Reveal or Edit SM session; leave SM to resume."));
                        else if (Body<TimeControlRequest>(f) is { } tc2) { server.AdminSetTimeControl(tc2); Respond(f.Id, AdminResult.Ok()); }
                        else Respond(f.Id, AdminResult.Fail("Malformed time request."));
                        break;
                    case AdminOp.SetTimePolicy:
                        Respond(f.Id, Body<TimePolicy>(f) is { } tp ? FromCommand(server.AdminSetTimePolicy(tp)) : AdminResult.Fail("No policy given."));
                        break;
                    case AdminOp.AddNewcomer:
                    {
                        int nid = f.Id;
                        if (Body<AdminNewcomerRequest>(f) is not { } nr || _host.NewcomerHandler is not { } found)
                        {
                            Respond(nid, new AdminNewcomerResult(false, "This server cannot take in a newcomer.", null));
                            break;
                        }
                        // Off the read loop: it may build star systems.
                        _ = Task.Run(() => found(nr.Name)).ContinueWith(t => Respond(nid, t.IsCompletedSuccessfully
                            ? new AdminNewcomerResult(t.Result.FactionId != null, t.Result.Refusal, t.Result.FactionId)
                            : new AdminNewcomerResult(false, "The faction could not be founded.", null)), TaskScheduler.Default);
                        break;
                    }
                    case AdminOp.PlaceNewEmpire:
                        Respond(f.Id, Body<AdminPlaceNewEmpire>(f) is { } place
                            ? server.AdminPlaceNewEmpire(place.RequestId, place.SystemId) is { } refused ? AdminResult.Fail(refused) : AdminResult.Ok()
                            : AdminResult.Fail("Malformed request."));
                        break;
                    case AdminOp.WebStatus:
                        if (_host.WebStatusHandler is { } webStatus) Respond(f.Id, webStatus());
                        else Respond(f.Id, new AdminWebStatus(AdminWebState.Stopped, new AdminWebSettings(0, "", false), null,
                            "This server has no browser UI.", Array.Empty<AdminWebSession>(), Array.Empty<AdminLogLine>()));
                        break;
                    case AdminOp.WebControl:
                    {
                        int wid = f.Id;
                        if (Body<AdminWebControlRequest>(f) is not { } wr || !Enum.IsDefined(wr.Action)) { Respond(wid, AdminResult.Fail("Malformed web request.")); break; }
                        if (_host.WebControlHandler is not { } control) { Respond(wid, AdminResult.Fail("This server cannot start or stop its browser UI.")); break; }
                        // Off the read loop: stopping waits for the browsers' connections to close, starting binds a port.
                        _ = Task.Run(() => control(wr)).ContinueWith(t => Respond(wid, t.IsCompletedSuccessfully
                            ? t.Result
                            : AdminResult.Fail("The browser UI could not be changed.")), TaskScheduler.Default);
                        break;
                    }
                    case AdminOp.JoinTicket:
                        if (Body<AdminJoinTicketRequest>(f) is not { } jr) Respond(f.Id, new AdminJoinTicketResult(false, "Malformed ticket request."));
                        else if (_host.JoinTicketHandler is not { } ticket) Respond(f.Id, new AdminJoinTicketResult(false, "This server has no browser UI."));
                        else Respond(f.Id, ticket(jr.FactionId));
                        break;
                    case AdminOp.GetSmPolicy:
                        Respond(f.Id, server.SmConsentPolicy);
                        break;
                    case AdminOp.SetSmPolicy:
                        Respond(f.Id, Body<SmConsentPolicy>(f) is { } sp ? FromCommand(server.AdminSetSmConsentPolicy(sp)) : AdminResult.Fail("No policy given."));
                        break;
                    case AdminOp.SmRequest:
                    {
                        // Answered when the vote is decided (up to the policy's timeout); other ops keep flowing meanwhile.
                        int id = f.Id;
                        if (Body<AdminSmRequest>(f) is not { } rq) { Respond(id, new AdminSmRequestResult(false, "Malformed SM request.", null)); break; }
                        if (!rq.WaitForOutcome) { Respond(id, server.AdminRequestSm(rq.Action)); break; }   // Pending now, the outcome as an event
                        _ = server.AdminRequestSmAsync(rq.Action).ContinueWith(t =>
                            Respond(id, t.IsCompletedSuccessfully ? t.Result : new AdminSmRequestResult(false, "SM request failed.", null)), TaskScheduler.Default);
                        break;
                    }
                    case AdminOp.SmCancel:
                        Respond(f.Id, FromCommand(server.AdminCancelSm()));
                        break;
                    case AdminOp.SmEnter:
                        Respond(f.Id, FromCommand(server.AdminEnterSm()));
                        break;
                    case AdminOp.SmLeave:
                        Respond(f.Id, FromCommand(server.AdminLeaveSm()));
                        break;
                    case AdminOp.SmLog:
                        Respond(f.Id, new AdminSmLog(server.SmLogEntries()));
                        break;
                    case AdminOp.SmSnapshot:
                    {
                        int sid = f.Id;
                        _ = Task.Run(server.AdminSmSnapshotAsync).ContinueWith(t =>
                            Respond(sid, t.IsCompletedSuccessfully ? t.Result : new AdminSmSnapshotInfo(false, "The snapshot could not be built.")), TaskScheduler.Default);
                        break;
                    }
                    case AdminOp.SmSnapshotChunk:
                        Respond(f.Id, Body<AdminSmSnapshotChunkRequest>(f) is { } cq
                            ? server.AdminSmSnapshotChunk(cq)
                            : new AdminSmSnapshotChunk(false, "Malformed chunk request.", Guid.Empty, -1, null));
                        break;
                    case AdminOp.SmEdit:
                        Respond(f.Id, server.AdminSmEdit(Body<AdminSmEdit>(f)));
                        break;
                    // Unknown ops are ignored, as on the faction port.
                }
                return true;
            }

            // Replaced by a newer console connection: close without AdminConnectionLost.
            public void CloseQuietly()
            {
                if (Interlocked.Exchange(ref _closed, 1) == 1) return;
                _out.Writer.TryComplete();
                try { _subscription?.Dispose(); } catch { }
                try { _stream.Dispose(); } catch { }
                try { _tcp.Dispose(); } catch { }
            }
        }
    }
}

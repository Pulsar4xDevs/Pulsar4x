using System;
using System.IO;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Server.Web;

/// <summary>
/// A browser's WebSocket as a game client: one <see cref="WireFrame"/> of JSON per text message, the same frames TCP carries
/// after their length prefix. Events are cut down by <see cref="BrowserView"/>.
/// </summary>
internal sealed class WebSocketWireChannel : IWireChannel
{
    private readonly WebSocket _socket;
    private readonly Func<WireFrame, WireFrame> _onConnect;
    private readonly MultiplayerChatHub? _hub;
    private readonly MultiplayerChatHub.Member? _member;

    /// <param name="onConnect">Rewrites the connect frame before the server sees it (a join ticket becomes the faction's token).</param>
    public WebSocketWireChannel(WebSocket socket, Func<WireFrame, WireFrame> onConnect) => (_socket, _onConnect) = (socket, onConnect);

    /// <param name="hub">Takes this socket's chat frames (<c>mp-*</c>) and watches its connect answer; see <see cref="MultiplayerChatHub"/>.</param>
    public WebSocketWireChannel(WebSocket socket, Func<WireFrame, WireFrame> onConnect, MultiplayerChatHub hub, MultiplayerChatHub.Member member)
        : this(socket, onConnect) => (_hub, _member) = (hub, member);

    public async Task<WireFrame?> ReadAsync(int maxBytes, CancellationToken ct)
    {
        while (true)
        {
            var frame = await ReadOneAsync(maxBytes, ct).ConfigureAwait(false);
            if (frame == null || _hub == null || !_hub.Received(_member!, frame)) return frame;
        }
    }

    private async Task<WireFrame?> ReadOneAsync(int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();
        ValueWebSocketReceiveResult got;
        do
        {
            try { got = await _socket.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false); }
            catch (WebSocketException) { return null; }   // the browser went away without a close
            if (got.MessageType == WebSocketMessageType.Close) return null;
            if (got.MessageType != WebSocketMessageType.Text) throw new InvalidDataException("Only text messages are accepted.");
            if (message.Length + got.Count > maxBytes) throw new InvalidDataException("Message too long.");
            message.Write(buffer, 0, got.Count);
        }
        while (!got.EndOfMessage);

        WireFrame? frame;
        try { frame = WireJson.Deserialize<WireFrame>(message.GetBuffer().AsSpan(0, (int)message.Length)); }
        catch (JsonException e) { throw new InvalidDataException("Malformed frame.", e); }
        if (frame == null) throw new InvalidDataException("Empty frame.");
        return frame.Op == WireOp.Connect ? _onConnect(frame) : frame;
    }

    public async Task WriteAsync(WireFrame frame, CancellationToken ct)
    {
        if (_hub == null) { await Send(frame, ct).ConfigureAwait(false); return; }
        await _member!.Write(frame).ConfigureAwait(false);
        await _hub.Sent(_member, frame).ConfigureAwait(false);
    }

    internal Task Send(WireFrame frame, CancellationToken ct)
        => _socket.SendAsync(WireJson.SerializeToUtf8(frame), WebSocketMessageType.Text, endOfMessage: true, ct);

    public GameEventEnvelope? Trim(GameEventEnvelope e) => BrowserView.Trim(e);

    // Abort, not a polite close: the server drops clients that fall behind, and must not wait for them.
    public void Dispose()
    {
        _socket.Abort();
        _socket.Dispose();
    }
}

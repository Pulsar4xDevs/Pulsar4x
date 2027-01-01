namespace Pulsar4X.Api.Net;

/// <summary>
/// One remote client's frames, whatever carries them (a TCP socket, a browser's WebSocket). The server binds a session to the
/// channel, so the transport never has a say in who the client is (rule 1).
/// </summary>
public interface IWireChannel : IDisposable
{
    /// <summary>The next frame; null when the client closed. Throws <see cref="InvalidDataException"/> on an oversize or malformed frame.</summary>
    Task<WireFrame?> ReadAsync(int maxBytes, CancellationToken ct);

    Task WriteAsync(WireFrame frame, CancellationToken ct);

    /// <summary>
    /// Cuts an event this client is about to be sent down to what it uses; null drops it. It can only take away: the event is
    /// already the faction's own projection. The default sends everything.
    /// </summary>
    GameEventEnvelope? Trim(GameEventEnvelope e) => e;
}

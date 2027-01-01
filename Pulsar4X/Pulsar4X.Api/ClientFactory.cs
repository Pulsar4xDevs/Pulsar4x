using Pulsar4X.Api.Clients;

namespace Pulsar4X.Api;

/// <summary>
/// A factory class for creating game clients that facilitate communication with the game servers.
/// </summary>
public static class ClientFactory
{
    /// <summary>
    /// Creates a local client that connects to the given server instance.
    /// 
    /// This is beneficial for single-player games, where the client and server are in the same process.
    /// </summary>
    /// <param name="server">The server instance to connect to.</param>
    /// <returns>A game client that communicates with the given server instance.</returns>
    public static IGameClient CreateLocalClient(IGameServer server)
    {
        return new InProcessAdapter(server);
    }

    /// <summary>Creates a network client for a <c>Pulsar4X.Server.Host</c> at the given address.
    /// Connect it with a <see cref="ConnectRequest"/> carrying the faction and its token.</summary>
    public static IGameClient CreateNetworkClient(string host, int port) => new MultiplayerAdapter(host, port);
}

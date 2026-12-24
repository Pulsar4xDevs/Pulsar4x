using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The faction's ground forces for the ground windows, asked for at most once a second, and again after an order.</summary>
internal static class GroundForcesSource
{
    static IGameClient? _client;
    static GroundForcesView? _forces;
    static long _asked;

    public static GroundForcesView Get(IGameClient client)
    {
        if (_forces == null || client != _client || Environment.TickCount64 - _asked > 1000)
        {
            _client = client;
            _forces = client.GetGroundForces();
            _asked = Environment.TickCount64;
        }
        return _forces;
    }

    public static void Refresh() => _forces = null;
}

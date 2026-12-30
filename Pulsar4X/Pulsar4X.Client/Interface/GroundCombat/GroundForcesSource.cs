using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client;

/// <summary>The faction's ground forces for the ground windows and the armies on the map, asked for at most once a second, and again after an order.</summary>
internal static class GroundForcesSource
{
    static IGameClient? _client;
    static GroundForcesView? _forces;
    static bool _stale;
    static long _asked;
    static GroundForcesView? _tracked;
    static IReadOnlyList<ArmyTrack> _tracks = Array.Empty<ArmyTrack>();

    public static GroundForcesView Get(IGameClient client)
    {
        if (client != _client)
            (_client, _forces) = (client, null);
        if (_forces == null || _stale || Environment.TickCount64 - _asked > 1000)
        {
            try
            {
                _forces = client.GetGroundForces();
            }
            catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                // The game goes on while it is read, and something changed under the reader. What there was a second ago does until the next time.
                _forces ??= GroundForcesView.None("They could not be read just now: " + e.Message);
            }
            _asked = Environment.TickCount64;
            _stale = false;
        }
        return _forces;
    }

    /// <summary>The armies among them, to be drawn on a map.</summary>
    public static IReadOnlyList<ArmyTrack> Tracks(IGameClient client)
    {
        var forces = Get(client);
        if (forces != _tracked)
            (_tracked, _tracks) = (forces, forces.Armies.Select(a => new ArmyTrack(a)).ToList());
        return _tracks;
    }

    /// <summary>Goes up when what there is on the ground was changed, as by an order: what was worked out from it is out of date then.</summary>
    public static int Changes { get; private set; }

    public static void Refresh()
    {
        _stale = true;
        Changes++;
    }

    /// <summary>Goes up with each weapon that is saved. One can be another under the id that it had, so what was worked out for a list of parts is out of date then.</summary>
    public static int KitSaves { get; private set; }

    public static void KitSaved()
    {
        KitSaves++;
        Refresh();
    }
}

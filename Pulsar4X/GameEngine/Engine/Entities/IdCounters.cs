using System;

namespace Pulsar4X.Engine;

/// <summary>
/// The two id counters of one game (<see cref="Game.Ids"/>): entity ids (<see cref="EntityIDGenerator"/>) and cargoable
/// ids (<see cref="Game.GetEntityID"/>). A mod store has its own while it loads (<see cref="Pulsar4X.Modding.ModDataStore"/>),
/// for the minerals and materials it reads. Each takes a lock, so the main thread and a system thread can draw at once.
/// </summary>
public sealed class IdCounters
{
    readonly object _lock = new();
    int _nextEntity;
    // Cargoable id 0 means "no item" to the goods lines (MoveGoodsLine.ItemId and the clamps that skip it). With one
    // counter per store every store's first material would get 0, so cargoable ids start at 1.
    int _nextCargo = 1;

    internal int NextEntity
    {
        get { lock (_lock) return _nextEntity; }
        set { lock (_lock) _nextEntity = value; }
    }

    internal int NextCargo
    {
        get { lock (_lock) return _nextCargo; }
        set { lock (_lock) _nextCargo = value; }
    }

    internal int TakeEntityId()
    {
        lock (_lock)
        {
            if (_nextEntity == int.MaxValue)
                throw new OverflowException("The entity id counter overflowed.");
            return _nextEntity++;
        }
    }

    internal int TakeCargoId()
    {
        lock (_lock)
        {
            if (_nextCargo == int.MaxValue)
                throw new OverflowException("The cargoable id counter overflowed.");
            return _nextCargo++;
        }
    }

    /// <summary>Reserves <paramref name="count"/> consecutive entity ids and returns the first.</summary>
    internal int ReserveEntityBlock(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        lock (_lock)
        {
            if (count > 0 && _nextEntity > int.MaxValue - count)
                throw new OverflowException($"The entity id counter would overflow (next={_nextEntity}, count={count}).");
            int first = _nextEntity;
            _nextEntity += count;
            return first;
        }
    }

    /// <summary>Reserves <paramref name="count"/> consecutive cargoable ids and returns the first.</summary>
    internal int ReserveCargoBlock(int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        lock (_lock)
        {
            if (count > 0 && _nextCargo > int.MaxValue - count)
                throw new OverflowException($"The cargoable id counter would overflow (next={_nextCargo}, count={count}).");
            int first = _nextCargo;
            _nextCargo += count;
            return first;
        }
    }
}

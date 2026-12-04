using Newtonsoft.Json;

namespace Pulsar4X.Engine;

/// <summary>
/// Entity ids. On a system's processing thread (<see cref="EntityManager.Current"/>) an id comes from that system's own
/// block, so systems running in parallel never race on the counter and a threaded run hands out the same ids as a
/// single-threaded one. Anywhere else it comes from the game-wide counter, under a lock. The counter is saved with the
/// game (<see cref="Game.NextEntityID"/>) and the blocks with each system.
/// </summary>
public static class EntityIDGenerator
{
    static readonly object s_lock = new();
    static int s_nextId;

    internal static int NextId
    {
        get { lock (s_lock) return s_nextId; }
        set { lock (s_lock) s_nextId = value; }
    }

    public static int GenerateUniqueID()
    {
        if (EntityManager.Current is { } system && system.TryTakeEntityId(out int id))
            return id;
        lock (s_lock)
            return NextLocked();
    }

    /// <summary>Reserves <paramref name="count"/> consecutive ids and returns the first.</summary>
    internal static int ReserveBlock(int count)
    {
        if (count < 0)
            throw new System.ArgumentOutOfRangeException(nameof(count));
        lock (s_lock)
        {
            if (count > 0 && s_nextId > int.MaxValue - count)
                throw new System.OverflowException($"The entity id counter would overflow (next={s_nextId}, count={count}).");
            int first = s_nextId;
            s_nextId += count;
            return first;
        }
    }

    static int NextLocked()
    {
        if (s_nextId == int.MaxValue)
            throw new System.OverflowException("The entity id counter overflowed.");
        return s_nextId++;
    }
}

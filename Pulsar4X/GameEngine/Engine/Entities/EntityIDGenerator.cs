using System;

namespace Pulsar4X.Engine;

/// <summary>
/// Entity ids. On a system's processing thread (<see cref="EntityManager.Current"/>) an id comes from that system's own
/// block, so systems running in parallel never race on the counter and a threaded run hands out the same ids as a
/// single-threaded one. Anywhere else it comes from the counter of the game current on this thread
/// (<see cref="Game.Current"/>, <see cref="Game.Ids"/>). There is no process-wide counter: two games in one process
/// count apart. The counter is saved with its game (<see cref="Game.NextEntityID"/>) and the blocks with each system.
/// </summary>
public static class EntityIDGenerator
{
    /// <summary>The counters of a mod store being loaded on this thread (see <see cref="EnterModStore"/>), else null.</summary>
    [ThreadStatic] static IdCounters? t_modStore;

    internal static IdCounters? ModStoreIds => t_modStore;

    public static int GenerateUniqueID()
    {
        if (EntityManager.Current is { } system && system.TryTakeEntityId(out int id))
            return id;
        return Game.RequireCurrent("an entity id").Ids.TakeEntityId();
    }

    /// <summary>
    /// While the returned scope is open, cargoable ids drawn on this thread (the minerals and materials a mod store
    /// reads) come from <paramref name="ids"/>, the store's own counters, and not from any game.
    /// </summary>
    internal static ModStoreScope EnterModStore(IdCounters ids) => new(ids);

    /// <summary>
    /// As <see cref="EnterModStore"/> with counters that are thrown away: for a tool that makes component designs only to
    /// read them, with a game running or none.
    /// </summary>
    public static ModStoreScope EnterScratch() => new(new IdCounters());

    public readonly struct ModStoreScope : IDisposable
    {
        readonly IdCounters? _previous;
        internal ModStoreScope(IdCounters ids)
        {
            _previous = t_modStore;
            t_modStore = ids;
        }
        public void Dispose() => t_modStore = _previous;
    }
}

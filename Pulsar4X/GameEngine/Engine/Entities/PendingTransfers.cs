using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Engine
{
    /// <summary>
    /// Moves entities between managers so that no system thread writes into another system's manager. A transfer asked
    /// for while a system is processing (<see cref="EntityManager.Current"/> set, threaded or not) is queued, and
    /// <see cref="MasterTimePulse"/> applies the queue on the main thread once every system has run the step, in
    /// ascending entity-id order. The enqueue order across threads is not deterministic, so it is never used; the sort is
    /// stable, and two transfers of the same entity normally come from one thread, so they keep the order they were
    /// asked in. A transfer from another thread (a UI or API command) while a step is in progress is queued too, so it cannot
    /// write into a manager a system thread is using; between steps (paused, setup, tests) a transfer applies at once.
    /// See docs/design/determinism.md.
    /// </summary>
    internal sealed class PendingTransfers
    {
        readonly object _lock = new();
        readonly List<(Entity Entity, EntityManager To, Action? After)> _pending = new();
        bool _inStep;

        /// <summary>Transfers waiting for the end of the step.</summary>
        internal int Count
        {
            get { lock (_lock) return _pending.Count; }
        }

        /// <summary>
        /// Moves <paramref name="entity"/> into <paramref name="to"/> (<see cref="EntityManager.Transfer"/>), then runs
        /// <paramref name="after"/>, which is where anything that touches the destination side belongs. On a system
        /// thread both wait for <see cref="ApplyPending"/>. Safe from any thread.
        /// </summary>
        internal void Transfer(Entity entity, EntityManager to, Action? after = null)
        {
            lock (_lock)
            {
                if (EntityManager.Current != null || _inStep)
                {
                    _pending.Add((entity, to, after));
                    return;
                }
                // Between steps: at once. Under the lock, so a step cannot begin halfway through.
                to.Transfer(entity);
                after?.Invoke();
            }
        }

        /// <summary>A step begins (main thread): from now until <see cref="ApplyPending"/> every transfer is queued.</summary>
        internal void BeginStep()
        {
            lock (_lock) _inStep = true;
        }

        /// <summary>True from <see cref="BeginStep"/> until <see cref="ApplyPending"/>.</summary>
        internal bool InStep
        {
            get { lock (_lock) return _inStep; }
        }

        /// <summary>
        /// Applies the queued transfers in ascending entity-id order, each followed by its callback. An entity removed
        /// since its transfer was asked for (destroyed later in the step) is skipped, callback and all. Main thread only,
        /// at the end of a step (also a step that faulted); a transfer a callback asks for applies at once. Ends the step for
        /// <see cref="Transfer"/>. The lock is held throughout, so a transfer from another thread waits rather than racing.
        /// </summary>
        internal void ApplyPending()
        {
            lock (_lock)
            {
                _inStep = false;
                if (_pending.Count == 0) return;
                // OrderBy is a stable sort (List.Sort is not).
                var pending = _pending.OrderBy(t => t.Entity.Id).ToList();
                _pending.Clear();
                foreach (var (entity, to, after) in pending)
                {
                    if (!entity.IsValid)
                        continue;
                    to.Transfer(entity);
                    after?.Invoke();
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        /// <summary>One transfer and what goes with it. See <see cref="Transfer"/>.</summary>
        sealed record Request(Entity Entity, EntityManager To, Action? Arrived, Func<bool>? StillWanted, Action<string>? Failed, Action? Wake);

        readonly object _lock = new();
        readonly List<Request> _pending = new();
        bool _inStep;

        /// <summary>Transfers waiting for the end of the step.</summary>
        internal int Count
        {
            get { lock (_lock) return _pending.Count; }
        }

        /// <summary>
        /// Moves <paramref name="entity"/> into <paramref name="to"/> (<see cref="EntityManager.Transfer"/>), then runs
        /// <paramref name="arrived"/>, which is where anything that touches the destination side belongs. On a system
        /// thread (or during a step) both wait for <see cref="ApplyPending"/>. Safe from any thread.
        /// <para>Queued only: <paramref name="stillWanted"/> is asked first, and a transfer no longer wanted (its order was
        /// cancelled meanwhile) is dropped without a word. <paramref name="wake"/> runs after every queued transfer of the
        /// step has applied, in the same order, so the mover can carry on at once (its action queue, its agent).</para>
        /// <para>Always: <paramref name="failed"/> is told when the transfer cannot happen (the entity was removed) or when
        /// <paramref name="arrived"/> throws, so the order that asked does not wait for ever.</para>
        /// </summary>
        internal void Transfer(Entity entity, EntityManager to, Action? arrived = null, Func<bool>? stillWanted = null,
            Action<string>? failed = null, Action? wake = null)
        {
            var request = new Request(entity, to, arrived, stillWanted, failed, wake);
            lock (_lock)
            {
                if (EntityManager.Current != null || _inStep)
                {
                    _pending.Add(request);
                    return;
                }
                // Between steps: at once, under the lock, so a step cannot begin halfway through. The caller is still
                // running (it asked just now), so there is nothing to check or wake; a failure still reaches it.
                var error = Apply(request);
                if (error != null)
                    throw error;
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
        /// Applies the queued transfers in ascending entity-id order, each followed by its callback, then runs the wakes in
        /// the same order. Main thread only, at the end of a step (also a step that faulted). A transfer asked for from
        /// here on (a callback, a wake) applies at once. Ends the step for <see cref="Transfer"/>. The lock is held
        /// throughout, so a transfer from another thread waits rather than racing.
        /// <para>Every queued transfer ends one of three ways: dropped (no longer wanted), applied (callback run), or
        /// failed (failure callback run). A callback that throws fails only its own transfer; the rest still apply, and the
        /// first such exception is rethrown at the end, so the step faults as it did before.</para>
        /// </summary>
        internal void ApplyPending()
        {
            lock (_lock)
            {
                _inStep = false;
                if (_pending.Count == 0) return;
                // OrderBy is a stable sort (List.Sort is not).
                var pending = _pending.OrderBy(r => r.Entity.Id).ToList();
                _pending.Clear();
                var wakes = new List<Action>();
                Exception? first = null;
                foreach (var request in pending)
                {
                    // A removed entity is reported (Apply), not taken for a cancelled order.
                    if (request.Entity.IsValid && request.StillWanted != null && !request.StillWanted())
                        continue;
                    var error = Apply(request);
                    if (error != null)
                        first ??= error;
                    else if (request.Wake != null)
                        wakes.Add(request.Wake);
                }
                foreach (var wake in wakes)
                {
                    try { wake(); }
                    catch (Exception e) { first ??= e; }
                }
                if (first != null)
                    throw first;
            }
        }

        /// <summary>One transfer and its callback. Returns what went wrong, after telling the requester, or null.</summary>
        static Exception? Apply(Request request)
        {
            if (!request.Entity.IsValid)
            {
                // Removed since it was asked for (destroyed later in the step). Not an error of the step.
                Report(request, "It was removed before it could move to the other system.");
                return null;
            }
            try
            {
                request.To.Transfer(request.Entity);
            }
            catch (Exception e)
            {
                Report(request, "It could not move to the other system: " + e.Message);
                return e;
            }
            try
            {
                request.Arrived?.Invoke();
                return null;
            }
            catch (Exception e)
            {
                Report(request, "It moved to the other system, but arriving there failed: " + e.Message);
                return e;
            }
        }

        static void Report(Request request, string message)
        {
            try { request.Failed?.Invoke(message); }
            catch (Exception e) { Trace.WriteLine("Transfer failure listener failed: " + e.Message); }
        }
    }
}

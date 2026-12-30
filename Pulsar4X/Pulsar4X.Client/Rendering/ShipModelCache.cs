using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The map's ship models, asked of the game (<see cref="IGameClient.GetShipModel"/>) on a background task the first time a
    /// ship of a design needs one: when it is close enough to be drawn in 3D, when "Zoom to this" heads for it
    /// (<see cref="Prefetch"/>), or ahead of time for the designs in the system on screen (<see cref="Prewarm"/>). Keyed by the ship
    /// view's hull outline array, which the game shares by every ship of a design layout (<see cref="ShipView.HullOutlineM"/>), so a
    /// refit or a new game asks again and nothing is kept for a layout no ship uses. Until the model comes, the ship keeps its flat hull.
    /// </summary>
    public sealed class ShipModelCache
    {
        public static readonly ShipModelCache Shared = new();

        readonly ConditionalWeakTable<double[], Task<ShipMapModel?>> _models = new();

        // Designs waiting to be fetched ahead of time, one at a time on a single background worker.
        readonly object _queueLock = new();
        readonly Queue<(IGameClient Client, int ShipId, double[] Outline)> _queue = new();
        readonly HashSet<double[]> _queued = new(ReferenceEqualityComparer.Instance);
        bool _workerRunning;

        /// <summary>The model of the design whose outline is <paramref name="hullOutline"/> (asked of ship <paramref name="shipId"/>), or null until it has come.</summary>
        public ShipMapModel? TryGet(IGameClient? client, int shipId, double[] hullOutline)
        {
            if (client == null)
                return null;
            var task = Start(client, shipId, hullOutline);
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        /// <summary>
        /// Starts fetching the model of the design whose outline is <paramref name="hullOutline"/> in the background, unless it has
        /// been asked for already (by any ship of the design), so it is there by the time the ship is drawn in 3D.
        /// </summary>
        public void Prefetch(IGameClient? client, int shipId, double[]? hullOutline)
        {
            if (client == null || hullOutline == null)
                return;
            _ = Start(client, shipId, hullOutline);
        }

        /// <summary>Whether the design whose outline is <paramref name="hullOutline"/> has been asked for (fetched, being fetched, or queued).</summary>
        public bool IsAsked(double[] hullOutline)
        {
            if (_models.TryGetValue(hullOutline, out _))
                return true;
            lock (_queueLock)
                return _queued.Contains(hullOutline);
        }

        /// <summary>
        /// Queues the designs in <paramref name="designs"/> (one ship id and its outline each) to be fetched ahead of time, one after
        /// another on a single background worker, so opening a busy system never sets off many model builds at once. Designs already
        /// asked for or queued are skipped. Returns how many were newly queued.
        /// </summary>
        public int Prewarm(IGameClient? client, IEnumerable<(int ShipId, double[] Outline)> designs)
        {
            if (client == null)
                return 0;
            int added = 0;
            lock (_queueLock)
            {
                foreach (var (shipId, outline) in designs)
                {
                    if (outline == null || _models.TryGetValue(outline, out _) || !_queued.Add(outline))
                        continue;
                    _queue.Enqueue((client, shipId, outline));
                    added++;
                }
                if (added > 0 && !_workerRunning)
                {
                    _workerRunning = true;
                    _ = Task.Run(Work);
                }
            }
            return added;
        }

        /// <summary>Drops the designs still waiting to be fetched ahead of time (asked of <paramref name="client"/>, or of any client when null).</summary>
        public void CancelPrewarm(IGameClient? client = null)
        {
            lock (_queueLock)
            {
                if (_queue.Count == 0)
                    return;
                var keep = new Queue<(IGameClient, int, double[])>();
                while (_queue.Count > 0)
                {
                    var item = _queue.Dequeue();
                    if (client == null || ReferenceEquals(item.Client, client))
                        _queued.Remove(item.Outline);
                    else
                        keep.Enqueue(item);
                }
                while (keep.Count > 0)
                    _queue.Enqueue(keep.Dequeue());
            }
        }

        /// <summary>Waits until no design is waiting or being fetched ahead of time (for tests).</summary>
        internal bool WaitForPrewarm(TimeSpan timeout)
        {
            var end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end)
            {
                lock (_queueLock)
                {
                    if (!_workerRunning && _queue.Count == 0)
                        return true;
                }
                Thread.Sleep(5);
            }
            return false;
        }

        void Work()
        {
            while (true)
            {
                (IGameClient Client, int ShipId, double[] Outline) next;
                lock (_queueLock)
                {
                    if (_queue.Count == 0)
                    {
                        _workerRunning = false;
                        return;
                    }
                    next = _queue.Dequeue();
                    _queued.Remove(next.Outline);
                }
                try
                {
                    // Already asked for meanwhile (drawn, or zoomed to): nothing to do.
                    if (_models.TryGetValue(next.Outline, out var running))
                    {
                        running.Wait();
                        continue;
                    }
                    Start(next.Client, next.ShipId, next.Outline).Wait();
                }
                catch (Exception e)
                {
                    Console.WriteLine($"Ship model of ship {next.ShipId}: {e.GetBaseException().Message}; drawing the flat hull instead.");
                }
            }
        }

        Task<ShipMapModel?> Start(IGameClient client, int shipId, double[] hullOutline)
            => _models.GetValue(hullOutline, _ => Task.Run(() =>
            {
                ShipMapModel? model;
                try
                {
                    model = client.GetShipModel(shipId);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"Ship model of ship {shipId}: {e.Message}; drawing the flat hull instead.");
                    return null;
                }
                if (model != null)
                {
                    // The texture coordinates of each mesh are worked out once, the first time it is drawn; do it here, off the UI thread.
                    try
                    {
                        // The meshes as the map draws them, with their refuelling nodes.
                        ShipSkin.For(RefuelHose.WithNodes(model.Coarse, model.DockingPoints));
                        ShipSkin.For(RefuelHose.WithNodes(model.Fine, model.DockingPoints));
                        if (model.Mid != null)
                            ShipSkin.For(RefuelHose.WithNodes(model.Mid, model.DockingPoints));
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"Ship skin of ship {shipId}: {e.Message}; worked out when drawn.");
                    }
                }
                return model;
            }));
    }
}

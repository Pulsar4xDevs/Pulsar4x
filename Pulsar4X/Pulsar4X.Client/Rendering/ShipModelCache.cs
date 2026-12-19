using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The map's ship models, asked of the game (<see cref="IGameClient.GetShipModel"/>) on a background task the first time a
    /// ship of a design is close enough to need one. Keyed by the ship view's hull outline array, which the game shares by every
    /// ship of a design layout (<see cref="ShipView.HullOutlineM"/>), so a refit or a new game asks again and nothing is kept
    /// for a layout no ship uses. Until the model comes, the ship keeps its flat hull.
    /// </summary>
    public sealed class ShipModelCache
    {
        public static readonly ShipModelCache Shared = new();

        readonly ConditionalWeakTable<double[], Task<ShipMapModel?>> _models = new();

        /// <summary>The model of the design whose outline is <paramref name="hullOutline"/> (asked of ship <paramref name="shipId"/>), or null until it has come.</summary>
        public ShipMapModel? TryGet(IGameClient? client, int shipId, double[] hullOutline)
        {
            if (client == null)
                return null;
            var task = _models.GetValue(hullOutline, _ => Task.Run(() =>
            {
                try
                {
                    return client.GetShipModel(shipId);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"Ship model of ship {shipId}: {e.Message}; drawing the flat hull instead.");
                    return null;
                }
            }));
            return task.IsCompletedSuccessfully ? task.Result : null;
        }
    }
}

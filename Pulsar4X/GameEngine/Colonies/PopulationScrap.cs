using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// Population scrap (industry progression plan v3): people throw their durable goods away as they replace them.
    /// <see cref="Share"/> of the consumer and luxury goods a colony draws comes back as blended scrap made of what the goods
    /// were made of. It goes through the scrap cap and the dumps like any other scrap (<see cref="Dumps"/>).
    /// </summary>
    public static class PopulationScrap
    {
        /// <summary>Share of the drawn goods' mass that is collected as scrap; the rest is worn away or lost.</summary>
        public const double Share = 0.8;

        /// <summary>Adds the scrap of <paramref name="drawnKg"/> of a good (its cargo id) people used up. Returns kg added.</summary>
        internal static long Discard(Entity colony, string cargoId, double drawnKg)
        {
            var game = colony.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || !colony.TryGetDataBlob<CargoStorageDB>(out var storage)
                || info.Data.CargoGoods.GetAny(cargoId) is not ProcessedMaterial { ResourceCosts.Count: > 0 } good
                || info.Data.CargoGoods.GetAny(BlendMath.ScrapId) is not { MassPerUnit: > 0 } scrap)
                return 0;
            long units = (long)Math.Floor(drawnKg * Share / scrap.MassPerUnit);
            if (units <= 0)
                return 0;
            var inputs = good.ResourceCosts.ToDictionary(kv => kv.Key, kv => kv.Value * (double)Math.Max(1, info.Data.CargoGoods.GetAny(kv.Key)?.MassPerUnit ?? 1));
            return Blends.Add(storage, scrap, units, BlendMath.Cap(ScrapRecycling.MeltParts(info, inputs))) * scrap.MassPerUnit;
        }
    }
}

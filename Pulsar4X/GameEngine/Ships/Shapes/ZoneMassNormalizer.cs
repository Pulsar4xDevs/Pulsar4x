using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>Mass of each resource in one zone, kg.</summary>
    public class ZoneMass
    {
        public ShapeZone Zone { get; }
        public SortedDictionary<string, long> Masses { get; } = new(StringComparer.Ordinal);
        public long Total => Masses.Values.Sum();

        public ZoneMass(ShapeZone zone)
        {
            Zone = zone;
        }
    }

    public class ZoneMassResult
    {
        /// <summary>One entry per zone of the spec, same order.</summary>
        public List<ZoneMass> Zones { get; } = new();

        /// <summary>Resources of the cost that no zone named; they went to the fallback zone.</summary>
        public List<string> Unclaimed { get; } = new();
    }

    /// <summary>
    /// Shares the component's ResourceCost out over the zones of its shape so that, for every resource, the zone
    /// masses add up to exactly the cost amount.
    /// </summary>
    public static class ZoneMassNormalizer
    {
        /// <summary>
        /// For each resource (in ordinal id order), the amount is split by the zones' shares: each zone gets the floor
        /// of amount x share / sum of shares, and the kilograms left by rounding go one each to the zones with the
        /// largest dropped fractions (lower zone index first on a tie). A resource no zone names goes whole to the
        /// first zone without Contents, or the first zone if all have Contents, and is listed in Unclaimed.
        /// Zone shares for resources not in the cost are ignored. Amounts of 0 are left out.
        /// </summary>
        public static ZoneMassResult Normalize(ComponentShapeSpec spec, IReadOnlyDictionary<string, long> resourceCost)
        {
            if (spec.Zones.Count == 0)
                throw new ArgumentException("shape has no zones", nameof(spec));

            var result = new ZoneMassResult();
            foreach (var zone in spec.Zones)
                result.Zones.Add(new ZoneMass(zone));

            foreach (var (resourceId, amount) in resourceCost.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                if (amount < 0)
                    throw new ArgumentException($"negative cost {amount} for '{resourceId}'", nameof(resourceCost));
                if (amount == 0)
                    continue;

                decimal shareSum = 0;
                var shares = new decimal[spec.Zones.Count];
                for (int i = 0; i < spec.Zones.Count; i++)
                {
                    if (spec.Zones[i].Resources.TryGetValue(resourceId, out double share) && share > 0)
                    {
                        shares[i] = (decimal)share;
                        shareSum += shares[i];
                    }
                }

                if (shareSum == 0)
                {
                    int fallback = spec.Zones.FindIndex(z => z.Contents == null);
                    if (fallback < 0)
                        fallback = 0;
                    result.Zones[fallback].Masses[resourceId] = amount;
                    result.Unclaimed.Add(resourceId);
                    continue;
                }

                var given = new long[spec.Zones.Count];
                var dropped = new decimal[spec.Zones.Count];
                long left = amount;
                for (int i = 0; i < spec.Zones.Count; i++)
                {
                    if (shares[i] == 0)
                        continue;
                    decimal exact = amount * shares[i] / shareSum;
                    given[i] = (long)decimal.Floor(exact);
                    dropped[i] = exact - given[i];
                    left -= given[i];
                }

                var byDropped = Enumerable.Range(0, spec.Zones.Count)
                    .Where(i => shares[i] > 0)
                    .OrderByDescending(i => dropped[i])
                    .ThenBy(i => i)
                    .ToList();
                for (int n = 0; left > 0; n++, left--)
                    given[byDropped[n % byDropped.Count]]++;

                for (int i = 0; i < spec.Zones.Count; i++)
                {
                    if (given[i] > 0)
                        result.Zones[i].Masses[resourceId] = given[i];
                }
            }
            return result;
        }
    }
}

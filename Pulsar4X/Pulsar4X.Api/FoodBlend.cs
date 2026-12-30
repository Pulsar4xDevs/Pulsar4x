namespace Pulsar4X.Api;

/// <summary>
/// Food blends (docs/plans/tiered-civilian-goods.md): each entry of a food pile's share map names a kind of food and where
/// it grew, as "Fish from Earth HQ". Staple Rations, the default of starting stock, counts as Crops.
/// </summary>
public static class FoodBlend
{
    public const string Crops = "Crops", Greens = "Greens", Fish = "Fish", LabProtein = "Lab Protein";
    public const string StapleRations = "Staple Rations";
    public static readonly string[] Kinds = { Crops, Greens, Fish, LabProtein };
    const string From = " from ";

    /// <summary>The entry for a kind grown at an origin; with no origin, the bare kind (Crops is Staple Rations).</summary>
    public static string Tag(string kind, string? origin)
        => string.IsNullOrEmpty(origin) ? (kind == Crops ? StapleRations : kind) : kind + From + origin;

    /// <summary>The kind of food an entry holds; null for <see cref="BlendMath.Other"/>. Older origin tags are Crops, or Greens for Hydroponics.</summary>
    public static string? KindOf(string tag)
    {
        if (tag == BlendMath.Other)
            return null;
        foreach (var kind in Kinds)
            if (tag == kind || tag.StartsWith(kind + From, StringComparison.Ordinal))
                return kind;
        return tag.EndsWith(" Hydroponics", StringComparison.Ordinal) ? Greens : Crops;
    }

    /// <summary>The share of each kind in a food blend, whatever its origin.</summary>
    public static Dictionary<string, double> KindShares(IReadOnlyDictionary<string, double> mix)
    {
        var kinds = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (tag, share) in BlendMath.Normalise(mix))
            if (KindOf(tag) is { } kind)
                kinds[kind] = kinds.GetValueOrDefault(kind) + share;
        return kinds;
    }

    /// <summary>Mass-weighted blend of two food piles, capped by <see cref="Cap"/>.</summary>
    public static Dictionary<string, double> Mix(IReadOnlyDictionary<string, double>? a, double massA, IReadOnlyDictionary<string, double>? b, double massB)
    {
        var result = new Dictionary<string, double>();
        void Take(IReadOnlyDictionary<string, double>? mix, double mass)
        {
            if (mix == null || mass <= 0)
                return;
            foreach (var (key, share) in BlendMath.Normalise(mix))
                result[key] = result.GetValueOrDefault(key) + mass * share;
        }
        Take(a, massA);
        Take(b, massB);
        return Cap(result.Count > 0 ? result : b ?? a ?? result);
    }

    /// <summary>
    /// Keeps at most <see cref="BlendMath.MaxEntries"/> entries. Each kind keeps its largest entry, however small, so a new
    /// farm's trickle builds up; the other places go to the largest entries. An entry left out joins its kind's largest
    /// entry, so no kind is lost.
    /// </summary>
    public static Dictionary<string, double> Cap(IReadOnlyDictionary<string, double> mix)
    {
        var norm = BlendMath.Normalise(mix);
        var order = norm.Where(kv => kv.Key != BlendMath.Other).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        var kept = new Dictionary<string, double>();
        var home = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (tag, share) in order)
        {
            string kind = KindOf(tag)!;
            if (home.TryAdd(kind, tag))
                kept[tag] = share;
        }
        foreach (var (tag, share) in order)
        {
            if (kept.ContainsKey(tag))
                continue;
            if (kept.Count < BlendMath.MaxEntries)
                kept[tag] = share;
            else
                kept[home[KindOf(tag)!]] += share;
        }
        if (norm.GetValueOrDefault(BlendMath.Other) is double other && other > 0)
            kept[BlendMath.Other] = other;
        return BlendMath.Normalise(kept);
    }
}

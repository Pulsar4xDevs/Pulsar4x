namespace Pulsar4X.Api;

/// <summary>
/// Blended goods (industry-water plan §6, §6A): one fungible good (scrap, food, luxury goods) whose pile in each store keeps
/// a small map of shares (constituent materials for scrap, origin tags for food and luxuries), normalised to 1. This is
/// the one shared helper for that map: blend on add, the cap, grades, melt value, food variety and luxury value. Pure
/// functions, used by the engine and the client alike.
/// </summary>
public static class BlendMath
{
    /// <summary>Entries kept in a blend (by share; exotic scrap constituents are kept on top); the rest fold into <see cref="Other"/>.</summary>
    public const int MaxEntries = 8;
    /// <summary>A share below this folds into <see cref="Other"/>.</summary>
    public const double MinShare = 0.015;
    public const string Other = "Other";

    public const string ScrapId = "scrap";
    /// <summary>Recycler residue: what an early recycler cannot recover, a blended good like scrap.</summary>
    public const string ResidueId = "residue";
    public const string FoodId = "food";
    public const string LuxuryId = "luxury-goods";

    /// <summary>
    /// Mass-weighted blend of two piles: share of c = (m1 x s1[c] + m2 x s2[c]) / (m1 + m2), then <see cref="Cap"/>.
    /// An empty or null side with mass counts as "no information" only when its mass is 0.
    /// </summary>
    public static Dictionary<string, double> Mix(IReadOnlyDictionary<string, double>? a, double massA, IReadOnlyDictionary<string, double>? b, double massB)
    {
        massA = Math.Max(0, massA);
        massB = Math.Max(0, massB);
        var result = new Dictionary<string, double>();
        double total = massA + massB;
        if (total <= 0)
            return Cap(b ?? a ?? result);
        void Take(IReadOnlyDictionary<string, double>? mix, double mass)
        {
            if (mix == null || mass <= 0)
                return;
            double sum = mix.Values.Where(v => v > 0).Sum();
            if (sum <= 0)
                return;
            foreach (var (key, share) in mix)
                if (share > 0)
                    result[key] = result.GetValueOrDefault(key) + mass * share / sum;
        }
        Take(a, massA);
        Take(b, massB);
        return Cap(result);
    }

    /// <summary>Shares scaled to add up to 1 (zero and negative shares dropped).</summary>
    public static Dictionary<string, double> Normalise(IReadOnlyDictionary<string, double> mix)
    {
        double sum = mix.Values.Where(v => v > 0).Sum();
        var result = new Dictionary<string, double>();
        if (sum <= 0)
            return result;
        foreach (var (key, share) in mix)
            if (share > 0)
                result[key] = share / sum;
        return result;
    }

    /// <summary>
    /// Keeps the <see cref="MaxEntries"/> largest shares (ties by key) of at least <see cref="MinShare"/>; everything else
    /// folds into <see cref="Other"/>. Exotic scrap constituents (<see cref="ExoticConstituents"/>) are always kept, however
    /// small their share and on top of the eight, so trace electronics or rare earths survive mixing for a later recycler.
    /// Renormalised.
    /// </summary>
    public static Dictionary<string, double> Cap(IReadOnlyDictionary<string, double> mix)
    {
        var norm = Normalise(mix);
        double other = norm.GetValueOrDefault(Other);
        var kept = new Dictionary<string, double>();
        int counted = 0;
        foreach (var (key, share) in norm.Where(kv => kv.Key != Other).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (ExoticConstituents.Contains(key))
                kept[key] = share;
            else if (counted < MaxEntries && share >= MinShare)
            {
                kept[key] = share;
                counted++;
            }
            else
                other += share;
        }
        if (other > 1e-12)
            kept[Other] = other;
        return Normalise(kept);
    }

    /// <summary>Shares in a pile split off by mass: a proportional slice keeps the same shares (no cherry-picking).</summary>
    public static Dictionary<string, double> Slice(IReadOnlyDictionary<string, double> mix) => new(mix);

    /// <summary>Largest shares first, as "28% Ti, 19% Elecs"; <paramref name="shortName"/> maps a key to its short label.</summary>
    public static string Summary(IReadOnlyDictionary<string, double> mix, Func<string, string> shortName, int count = 2)
        => string.Join(", ", mix.OrderByDescending(kv => kv.Value).Take(count).Select(kv => $"{kv.Value * 100:0}% {shortName(kv.Key)}"));

    // ---- scrap ----

    /// <summary>Scrap constituents that make a pile Exotic: electronics, rare alloys, carbon fibre.</summary>
    public static readonly HashSet<string> ExoticConstituents = new(StringComparer.Ordinal)
        { "electronics", "rare-earth-elements", "carbon-fibre", "tungsten", "cobalt", "lithium", "fissionables", "graphite" };
    /// <summary>Scrap constituents that make a pile High-Grade: titanium and alloying metals.</summary>
    public static readonly HashSet<string> HighConstituents = new(StringComparer.Ordinal)
        { "titanium", "chromium", "nickel", "copper" };
    /// <summary>Scrap constituents that make a pile Bulk: iron, steel and construction materials.</summary>
    public static readonly HashSet<string> BulkConstituents = new(StringComparer.Ordinal)
        { "iron", "stainless-steel", "space-crete", "regolith" };

    /// <summary>
    /// Constituents an early recycler (a recipe with ScrapLeavesResidue) cannot recover: the exotic ones plus titanium. They go
    /// to residue at full mass for a specialist recycler.
    /// </summary>
    public static readonly HashSet<string> HardConstituents = new(ExoticConstituents.Append("titanium"), StringComparer.Ordinal);

    public static readonly string[] ScrapGrades = { "Bulk", "Industrial", "High-Grade", "Exotic" };
    public static readonly string[] FoodGrades = { "Basic", "Fresh", "Gourmet" };
    public static readonly string[] LuxuryGrades = { "Common", "Fine", "Rare" };

    /// <summary>
    /// Scrap grade from its composition: Exotic when electronics and rare materials are 25 % or more; High-Grade when
    /// those plus titanium and alloying metals are 30 % or more; Bulk when iron, steel and Concrete are 70 % or more;
    /// else Industrial.
    /// </summary>
    public static string ScrapGrade(IReadOnlyDictionary<string, double> mix)
    {
        double exotic = mix.Where(kv => ExoticConstituents.Contains(kv.Key)).Sum(kv => kv.Value);
        double high = mix.Where(kv => HighConstituents.Contains(kv.Key)).Sum(kv => kv.Value);
        double bulk = mix.Where(kv => BulkConstituents.Contains(kv.Key)).Sum(kv => kv.Value);
        if (exotic >= 0.25) return "Exotic";
        if (exotic + high >= 0.30) return "High-Grade";
        if (bulk >= 0.70) return "Bulk";
        return "Industrial";
    }

    /// <summary>
    /// Estimated melt value per kg of scrap: sum of each constituent's share x its price x the recycler's yield.
    /// <see cref="Other"/> and constituents with no price add nothing.
    /// </summary>
    public static double MeltValue(IReadOnlyDictionary<string, double> mix, Func<string, double?> price, double yield)
    {
        double value = 0;
        foreach (var (key, share) in mix)
            if (key != Other && price(key) is double p && p > 0)
                value += share * p;
        return value * yield;
    }

    /// <summary>Kilograms of each constituent a recycler gets from <paramref name="scrapKg"/>: mass x share x yield, rounded down. "Other" is slag.</summary>
    public static Dictionary<string, long> Recover(IReadOnlyDictionary<string, double> mix, long scrapKg, double yield)
    {
        var result = new Dictionary<string, long>();
        foreach (var (key, share) in mix)
        {
            if (key == Other)
                continue;
            long kg = (long)Math.Floor(scrapKg * share * yield + 1e-9);
            if (kg > 0)
                result[key] = kg;
        }
        return result;
    }

    // ---- food ----

    /// <summary>Morale bonus at full variety, satisfaction points (about +10 %).</summary>
    public const double MaxVarietyBonus = 10;
    /// <summary>Scale of the diminishing return: most of the bonus by 3-5 balanced types.</summary>
    public const double VarietyScale = 1.5;
    /// <summary>A food type counts toward variety from this share.</summary>
    public const double VarietyMinShare = 0.02;

    /// <summary>Distinct types in a mix (shares of 2 % or more, "Other" not counted).</summary>
    public static int DistinctTypes(IReadOnlyDictionary<string, double> mix)
        => mix.Count(kv => kv.Key != Other && kv.Value >= VarietyMinShare);

    /// <summary>
    /// Effective number of types: exp of the Shannon entropy of the shares, so a balanced mix counts more than a lopsided
    /// one (two types at 50/50 give 2.0; at 90/10 about 1.38). 0 for an empty mix.
    /// </summary>
    public static double EffectiveTypes(IReadOnlyDictionary<string, double> mix)
    {
        var norm = Normalise(mix.Where(kv => kv.Key != Other && kv.Value >= VarietyMinShare).ToDictionary(kv => kv.Key, kv => kv.Value));
        if (norm.Count == 0)
            return 0;
        double h = -norm.Values.Sum(p => p * Math.Log(p));
        return Math.Exp(h);
    }

    /// <summary>
    /// Food variety morale bonus, satisfaction points: 10 x (1 - exp(-(E - 1) / 1.5)) with E the effective number of
    /// types. One type gives 0; two balanced types about +4.9; three +7.4; four +8.6; five +9.3. Diminishing returns.
    /// </summary>
    public static double VarietyBonus(IReadOnlyDictionary<string, double> mix)
    {
        double e = EffectiveTypes(mix);
        if (e <= 1)
            return 0;
        return MaxVarietyBonus * (1 - Math.Exp(-(e - 1) / VarietyScale));
    }

    /// <summary>
    /// Food grade: Gourmet with 4 or more types and no type above half; Basic with one type or a staple at 75 % or more;
    /// else Fresh.
    /// </summary>
    public static string FoodGrade(IReadOnlyDictionary<string, double> mix, ISet<string> staples)
    {
        int types = DistinctTypes(mix);
        double staple = mix.Where(kv => staples.Contains(kv.Key) || kv.Key == Other).Sum(kv => kv.Value);
        double top = mix.Count == 0 ? 1 : mix.Values.Max();
        if (types >= 4 && top <= 0.5)
            return "Gourmet";
        if (types <= 1 || staple >= 0.75)
            return "Basic";
        return "Fresh";
    }

    // ---- luxury goods ----

    /// <summary>Distance factor per AU from the origin, capped at <see cref="MaxDistanceFactor"/>.</summary>
    public const double DistanceFactorPerAu = 0.15;
    public const double MaxDistanceFactor = 2.5;

    /// <summary>
    /// What a luxury lot is worth at a destination, per kg: base price x local rarity x distance factor.
    /// Rarity = 1 for a local origin, else 1 + (1 - the origin's share in the destination's own luxuries) (1..2), times
    /// <paramref name="originBonus"/> for a rare-trait origin (spice). Distance factor = 1 + 0.15 per AU, at most 2.5.
    /// The same Earth Wine is ordinary on Earth and a premium import far out.
    /// </summary>
    public static double LuxuryValue(double basePrice, bool local, double destinationShare, double distanceAu, double originBonus = 1)
        => basePrice * LuxuryRarity(local, destinationShare, originBonus) * DistanceFactor(local ? 0 : distanceAu);

    public static double LuxuryRarity(bool local, double destinationShare, double originBonus = 1)
        => (local ? 1.0 : 1.0 + (1.0 - Math.Clamp(destinationShare, 0, 1))) * Math.Max(1, originBonus);

    public static double DistanceFactor(double distanceAu)
        => Math.Min(MaxDistanceFactor, 1 + DistanceFactorPerAu * Math.Max(0, distanceAu));

    /// <summary>Luxury grade from its value multiplier at the destination: Common under x1.3, Fine under x2, else Rare.</summary>
    /// <summary>A luxury origin tag with this word is spice-bearing (optional spice, slice 3).</summary>
    public const string SpiceTag = "Spice";

    /// <summary>Extra rarity a spice-bearing origin carries away from home.</summary>
    public const double SpiceOriginBonus = 1.25;

    /// <summary>The origin bonus a luxury tag carries: <see cref="SpiceOriginBonus"/> for a spice origin, else 1.</summary>
    public static double OriginBonus(string tag) => tag.Contains(SpiceTag, StringComparison.Ordinal) ? SpiceOriginBonus : 1;

    public static string LuxuryGrade(double multiplier) => multiplier >= 2.0 ? "Rare" : multiplier >= 1.3 ? "Fine" : "Common";

    /// <summary>The grade names of a blended good, in order; empty for any other good.</summary>
    public static IReadOnlyList<string> GradesOf(string cargoId) => cargoId switch
    {
        ScrapId or ResidueId => ScrapGrades,
        FoodId => FoodGrades,
        LuxuryId => LuxuryGrades,
        _ => Array.Empty<string>(),
    };
}

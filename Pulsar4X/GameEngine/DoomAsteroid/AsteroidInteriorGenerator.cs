using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.DoomAsteroid.Fracture;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.Modding;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Pulsar's asteroid interior generator (the splitting doom asteroid plan, decision 6): rolls an <see cref="AsteroidInteriorDB"/>
/// from <c>asteroidInterior.json</c> (<see cref="AsteroidInteriorBlueprint"/>) and a seed, turns it into the minerals a survey
/// reads (<see cref="MineralsOf"/>), and hands the fracture its tunables (<see cref="Options"/>). Random each game, repeatable
/// from the game seed and the body id (<see cref="SeedFor"/>).
/// </summary>
public static class AsteroidInteriorGenerator
{
    /// <summary>The game's asteroid interior data: <see cref="CoreIds.AsteroidInterior"/>, else the only entry, else the defaults.</summary>
    public static AsteroidInteriorBlueprint Settings(Game? game) => Settings(game?.StartingGameData);

    /// <inheritdoc cref="Settings(Game?)"/>
    public static AsteroidInteriorBlueprint Settings(ModDataStore? store)
    {
        var all = store?.AsteroidInteriors;
        if (all != null && all.TryGetValue(CoreIds.AsteroidInterior, out var s))
            return s;
        return all?.Values.FirstOrDefault() ?? new AsteroidInteriorBlueprint();
    }

    /// <summary>The seed of body <paramref name="bodyId"/>'s interior, from the game seed.</summary>
    public static int SeedFor(Game game, int bodyId)
        => SeedTree.ToInt(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "asteroid-interior", bodyId));

    /// <summary>Rolls the interior of a body of <paramref name="radiusM"/> from <paramref name="seed"/>. Fractions sum to 1;
    /// every feature lies inside the body.</summary>
    public static AsteroidInteriorDB Generate(AsteroidInteriorBlueprint s, int seed, double radiusM)
    {
        var rng = new Pcg32Random(unchecked((ulong)(uint)seed));
        var classes = s.Classes.Where(c => c.Weight > 0 && c.Shares.Count > 0).ToList();
        var structure = rng.NextDouble() < s.RubblePileChance ? BodyStructure.RubblePile : BodyStructure.Monolith;
        var db = new AsteroidInteriorDB { Seed = seed, Structure = structure };

        if (classes.Count == 0)
        {
            // No data: an all-stony rock.
            db.DominantClass = InteriorMaterial.Stony;
            db.Fractions.Add(new MaterialFraction(structure == BodyStructure.RubblePile ? InteriorMaterial.Rubble : InteriorMaterial.Stony, 1));
            return db;
        }

        double pick = rng.NextDouble() * classes.Sum(c => c.Weight);
        var chosen = classes[^1];
        foreach (var c in classes)
        {
            if (pick < c.Weight)
            {
                chosen = c;
                break;
            }
            pick -= c.Weight;
        }
        db.DominantClass = ClassOf(ParseMaterial(chosen.Class));

        // Shares in a fixed order (by material) so the same seed gives the same interior whatever the file's order.
        var shares = new List<(InteriorMaterial Material, double Share)>();
        foreach (var (name, range) in chosen.Shares.OrderBy(kv => ParseMaterial(kv.Key)))
        {
            double share = range.Min + rng.NextDouble() * Math.Max(0, range.Max - range.Min);
            var material = ParseMaterial(name);
            if (material == InteriorMaterial.Stony && structure == BodyStructure.RubblePile)
                material = InteriorMaterial.Rubble;
            if (share > 0)
                shares.Add((material, share));
        }
        double total = shares.Sum(x => x.Share);
        if (total <= 0)
            shares = new() { (db.DominantClass, 1) };
        total = shares.Sum(x => x.Share);
        foreach (var (material, share) in shares)
            db.Fractions.Add(new MaterialFraction(material, share / total));

        var host = db.Fractions.OrderByDescending(f => f.Fraction).First().Material;
        AddFeatures(db, rng, s.Veins, FeatureKind.Vein, InteriorMaterial.Iron, radiusM, db.ShareOf(InteriorMaterial.Iron) > 0);
        AddFeatures(db, rng, s.IcePockets, FeatureKind.IcePocket, InteriorMaterial.Ice, radiusM, db.ShareOf(InteriorMaterial.Ice) > 0);
        AddFeatures(db, rng, s.Voids, FeatureKind.Void, InteriorMaterial.Void, radiusM, db.ShareOf(InteriorMaterial.Void) > 0);
        AddFeatures(db, rng, s.Seams, FeatureKind.Seam, host, radiusM, true);
        return db;
    }

    static void AddFeatures(AsteroidInteriorDB db, Random rng, AsteroidInteriorBlueprint.FeatureBlueprint f, FeatureKind kind,
        InteriorMaterial material, double radiusM, bool allowed)
    {
        // Always draw the count, so a missing material does not shift the later rolls.
        int count = f.MaxCount > f.MinCount ? rng.Next(f.MinCount, f.MaxCount + 1) : f.MinCount;
        for (int i = 0; i < count; i++)
        {
            double size = (f.MinSize + rng.NextDouble() * Math.Max(0, f.MaxSize - f.MinSize)) * radiusM;
            double strength = f.MinStrength + rng.NextDouble() * Math.Max(0, f.MaxStrength - f.MinStrength);
            var dir = RandomUnit(rng);
            var at = RandomUnit(rng);
            // A seam runs through the body near its middle; anything else sits wholly inside.
            double reach = kind == FeatureKind.Seam ? 0.3 * radiusM : Math.Max(0, radiusM - size);
            double r = reach * Math.Cbrt(rng.NextDouble());
            if (!allowed)
                continue;
            db.Features.Add(new InteriorFeature
            {
                Kind = kind, Material = material, X = at.X * r, Y = at.Y * r, Z = at.Z * r, SizeM = Math.Min(size, radiusM),
                DirX = kind is FeatureKind.Seam or FeatureKind.Vein ? dir.X : 0,
                DirY = kind is FeatureKind.Seam or FeatureKind.Vein ? dir.Y : 0,
                DirZ = kind is FeatureKind.Seam or FeatureKind.Vein ? dir.Z : 0,
                Strength = strength,
            });
        }
    }

    static (double X, double Y, double Z) RandomUnit(Random rng)
    {
        double z = 2 * rng.NextDouble() - 1, a = 2 * Math.PI * rng.NextDouble(), s = Math.Sqrt(1 - z * z);
        return (s * Math.Cos(a), s * Math.Sin(a), z);
    }

    /// <summary>"Stony", "ice", "Iron" ... as a material; anything else is stony.</summary>
    public static InteriorMaterial ParseMaterial(string name)
        => Enum.TryParse<InteriorMaterial>(name, true, out var m) ? m : name.Equals("Icy", StringComparison.OrdinalIgnoreCase) ? InteriorMaterial.Ice : InteriorMaterial.Stony;

    /// <summary>The class a material breaks and falls as: rubble and voids count as stony.</summary>
    public static InteriorMaterial ClassOf(InteriorMaterial material) => material switch
    {
        InteriorMaterial.Ice => InteriorMaterial.Ice,
        InteriorMaterial.Iron => InteriorMaterial.Iron,
        _ => InteriorMaterial.Stony,
    };

    /// <summary>The fracture's tunables from the data file.</summary>
    public static SplitOptions Options(AsteroidInteriorBlueprint s) => new()
    {
        QStarDStonyJKg = s.QStarDStonyJKg,
        QStarDIcyJKg = s.QStarDIcyJKg,
        QStarDIronJKg = s.QStarDIronJKg,
        RubbleFactor = s.RubbleFactor,
        SeamFactor = s.SeamFactor,
        MonolithFactor = s.MonolithFactor,
        PowerLawExponent = s.PowerLawExponent,
        LargestPieceFloor = s.LargestPieceFloor,
        CutoffStonyM = s.CutoffStonyM,
        CutoffIcyM = s.CutoffIcyM,
        CutoffIronM = s.CutoffIronM,
        MaxFragments = s.MaxFragmentsPerSplit,
        DispersalCapMS = s.DispersalCapMS,
        ReaccumulateBelowEscape = s.ReaccumulateBelowEscape,
    };

    /// <summary>
    /// The crust deposits a survey reads from <paramref name="interior"/>: each material's mineral (by
    /// <see cref="AsteroidInteriorBlueprint.Materials"/>) with its mass share of <paramref name="massKg"/> (1 unit a kilogram) and the
    /// material's accessibility. Materials that share a mineral (stony and rubble) add up; voids give nothing. The existing
    /// survey rules then reveal them: a surface survey reads the accessible ones roughly, a crust survey all of them exactly.
    /// </summary>
    public static MineralsDB MineralsOf(AsteroidInteriorDB interior, double massKg, AsteroidInteriorBlueprint s, ModDataStore? store)
    {
        var db = new MineralsDB { LayersGenerated = true };
        if (store == null)
            return db;
        foreach (var f in interior.Fractions)
        {
            var material = s.Materials.FirstOrDefault(m => ParseMaterial(m.Material) == f.Material);
            if (material == null || string.IsNullOrEmpty(material.MineralId) || !store.Minerals.TryGetValue(material.MineralId, out var mineral))
                continue;
            long amount = (long)Math.Round(f.Fraction * massKg / Math.Max(mineral.MassPerUnit, 1e-9));
            if (amount <= 0)
                continue;
            if (db.Minerals.TryGetValue(mineral.ID, out var existing))
            {
                long sum = existing.Amount.Actual + amount;
                existing.Amount = new Masked<long>(sum, AccessLevel.None);
                existing.HalfOriginalAmount = sum / 2;
                existing.Accessibility = Math.Max(existing.Accessibility, material.Accessibility);
                continue;
            }
            db.Minerals.Add(mineral.ID, new MineralDeposit
            {
                Amount = new Masked<long>(amount, AccessLevel.None),
                HalfOriginalAmount = amount / 2,
                Accessibility = Math.Clamp(material.Accessibility, 0, 1),
            });
        }
        return db;
    }

    /// <summary>The diameter below which a piece of <paramref name="material"/> goes to the debris cloud, m.</summary>
    public static double CutoffDiameterM(SplitOptions o, InteriorMaterial material) => ClassOf(material) switch
    {
        InteriorMaterial.Ice => o.CutoffIcyM,
        InteriorMaterial.Iron => o.CutoffIronM,
        _ => o.CutoffStonyM,
    };

    /// <summary>Q*D of a class before the rubble and seam factors, J/kg.</summary>
    public static double QStarD(SplitOptions o, InteriorMaterial material) => ClassOf(material) switch
    {
        InteriorMaterial.Ice => o.QStarDIcyJKg,
        InteriorMaterial.Iron => o.QStarDIronJKg,
        _ => o.QStarDStonyJKg,
    };

    /// <summary>
    /// Q*D,eff = Q*D(class) × (rubble factor for a rubble pile, else monolith factor) × (seam factor when a weak seam, strength
    /// under 1, crosses it), J/kg.
    /// </summary>
    public static double EffectiveQStarD(SplitOptions o, AsteroidInterior interior)
    {
        double q = QStarD(o, interior.DominantClass) * (interior.Structure == BodyStructure.RubblePile ? o.RubbleFactor : o.MonolithFactor);
        if (interior.Features.Any(f => f.Kind == FeatureKind.Seam && f.Strength < 1))
            q *= o.SeamFactor;
        return q;
    }
}

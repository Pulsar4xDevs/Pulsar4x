using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;

namespace Pulsar4X.Industry;

public class MineralDepositFactory
{
    /// <summary>Mantle and seabed amounts are this many times the crust amount formula.</summary>
    public const double LayerAmountMultiplier = 3.0;
    public const double MantleMinAccessibility = 0.1;
    public const double MantleMaxAccessibility = 0.4;
    public const double SeabedMinAccessibility = 0.1;
    public const double SeabedMaxAccessibility = 0.35;

    public static MineralsDB? GenerateRandom(SystemGenSettingsBlueprint settings, List<Mineral> minerals, StarSystem system, SystemBodyInfoDB bodyInfoDB, MassVolumeDB massVolumeDB, bool forceGeneration = false)
    {
        double baseChance = settings.BaseMineralChance * 10;
        var typeMass = settings.SystemBodyMassByType[bodyInfoDB.BodyType];
        var avgMass = (typeMass.Max + typeMass.Min) * .5;

        double massRatio = massVolumeDB.MassDry / avgMass;//UniversalConstants.Units.EarthMassInKG;
        double genChance = baseChance * massRatio * system.RNGNextDouble();
        double genChanceThreshold = settings.MineralGenerationChanceByBodyType[bodyInfoDB.BodyType];

        var mineralInfo = new MineralsDB();

        // this body has at least some minerals, lets generate them:
        foreach (var min in minerals)
        {
            // A mineral with no abundance for this body type (spice) is never rolled; skipped before the RNG draw so
            // every other deposit comes out as before.
            if (!min.Abundance.TryGetValue(bodyInfoDB.BodyType, out var abundance))
                continue;

            // create a MineralDepositInfo
            MineralDeposit mdi = new MineralDeposit();

            // get a genChance:
            genChance = baseChance * massRatio * system.RNGNextDouble() * abundance;

            if (genChance >= genChanceThreshold)
            {
                mdi.Accessibility = GeneralMath.Clamp(settings.MinMineralAccessibility + genChance, 0, 1);
                mdi.Amount = new Masked<long>((long)Math.Round(settings.MaxMineralAmmountByBodyType[bodyInfoDB.BodyType] * genChance), AccessLevel.None);
                mdi.HalfOriginalAmount = mdi.Amount.Actual / 2;

                if (!mineralInfo.Minerals.ContainsKey(min.ID))
                {
                    mineralInfo.Minerals.Add(min.ID, mdi);
                }
            }
        }

        return mineralInfo.Minerals.Count > 0 ? mineralInfo : null;
    }

    public static MineralsDB? GenerateRandomHW(SystemGenSettingsBlueprint settings, List<Mineral> minerals, StarSystem system, SystemBodyInfoDB bodyInfoDB, MassVolumeDB massVolumeDB, bool forceGeneration = false)
    {
        var mineralInfo = new MineralsDB();
        foreach (var min in minerals)
        {
            // No abundance for this body type (spice): not on a homeworld either, and no RNG draw.
            if (!min.Abundance.TryGetValue(bodyInfoDB.BodyType, out var abundance))
                continue;

            // create a MineralDepositInfo
            MineralDeposit mdi = new MineralDeposit();
            mdi.Accessibility = GeneralMath.Clamp(settings.MinHomeworldMineralAccessibility + system.RNGNextDouble() * abundance, 0, 1);
            mdi.Amount = new Masked<long>((long)Math.Round(settings.MinHomeworldMineralAmmount + settings.HomeworldMineralAmmount * system.RNGNextDouble() * abundance), AccessLevel.None);
            mdi.HalfOriginalAmount = mdi.Amount.Actual / 2;
            if (!mineralInfo.Minerals.ContainsKey(min.ID))
            {
                mineralInfo.Minerals.Add(min.ID, mdi);
            }
        }
        return mineralInfo.Minerals.Count > 0 ? mineralInfo : null;
    }

    public static MineralsDB Generate(Game game, List<(int, double, double)> mineralsToGenerate, BodyType bodyType)
    {
        var mineralsDb = new MineralsDB();

        foreach((int id, double abundance, double accessibility) in mineralsToGenerate)
        {
            mineralsDb.Minerals.Add(id, FromAbundance(game, bodyType, abundance, accessibility));
        }

        return mineralsDb;
    }

    /// <summary>
    /// Missing LayerAbundance means 1.0 for mantle and 0 for seabed. Crust is always 1.0.
    /// </summary>
    public static double LayerAbundanceFor(MineralBlueprint mineral, DepositLayer layer)
    {
        if (layer == DepositLayer.Crust)
            return 1.0;
        double missing = layer == DepositLayer.Mantle ? 1.0 : 0.0;
        var map = mineral.LayerAbundance;
        if (map == null || map.Count == 0)
            return missing;
        if (map.TryGetValue(layer.ToString(), out var value))
            return value;
        foreach (var kv in map)
        {
            if (string.Equals(kv.Key, layer.ToString(), StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return missing;
    }

    /// <summary>
    /// Layer RNG is independent of the system's stream, so the crust rolls stay the same.
    /// It is a child of the body's system node in the seed tree (<see cref="SeedTree"/>), keyed by the body's dry mass
    /// and orbit (semi-major axis and eccentricity), which generation fixes before the layers are built, and by the layer.
    /// The name cannot be used: the layers are built while every generated body is still called "ProtoBody". Entity
    /// ids cannot be used either: they depend on what was made before. A body with neither mass nor orbit falls back to its name.
    /// </summary>
    public static Random LayerRng(Game game, Entity body, DepositLayer layer)
    {
        ulong node = body.Manager?.SeedNode ?? SeedTree.Root(game.Settings.MasterSeed);
        bool keyed = false;
        if (body.TryGetDataBlob<MassVolumeDB>(out var massVolume))
        {
            node = SeedTree.Derive(node, "mineral-layer-mass", BitConverter.DoubleToInt64Bits(massVolume.MassDry));
            keyed = true;
        }
        if (body.TryGetDataBlob<Pulsar4X.Orbits.OrbitDB>(out var orbit))
        {
            node = SeedTree.Derive(node, "mineral-layer-sma", BitConverter.DoubleToInt64Bits(orbit.SemiMajorAxis));
            node = SeedTree.Derive(node, "mineral-layer-ecc", BitConverter.DoubleToInt64Bits(orbit.Eccentricity));
            keyed = true;
        }
        if (!keyed)
        {
            string name = body.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB) ? nameDB.DefaultName : "";
            node = SeedTree.Derive(node, "mineral-layer-name", name);
        }
        return new Pcg32Random(SeedTree.Derive(node, "mineral-layer", (int)layer));
    }

    /// <summary>FNV-1a over the UTF-8 bytes of <paramref name="text"/>. Unlike <c>string.GetHashCode</c>, it is the same in every process.</summary>
    internal static int StableHash(string text)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(text))
                hash = (hash ^ b) * 16777619;
            return (int)hash;
        }
    }

    /// <summary>
    /// One-time generation of mantle and seabed for new bodies and old saves.
    /// A non-null override list (even empty) replaces random generation for that layer.
    /// Idempotent once <see cref="MineralsDB.LayersGenerated"/> is set.
    /// </summary>
    public static void EnsureLayers(
        Entity body,
        List<SystemBodyBlueprint.StartingMineralBlueprint>? mantleOverride = null,
        List<SystemBodyBlueprint.StartingMineralBlueprint>? seabedOverride = null)
    {
        var game = body.Manager?.Game;
        if (game == null)
            return;

        if (!body.TryGetDataBlob<MineralsDB>(out var minerals))
        {
            if (!MiningHelper.HasMantle(body) && !MiningHelper.HasOcean(body))
                return;
            minerals = new MineralsDB();
            body.SetDataBlob(minerals);
        }

        minerals.EnsureLayerDicts();
        if (minerals.LayersGenerated)
            return;

        if (MiningHelper.HasMantle(body))
            FillLayer(game, body, minerals, DepositLayer.Mantle, mantleOverride, MantleMinAccessibility, MantleMaxAccessibility);
        if (MiningHelper.HasOcean(body))
            FillLayer(game, body, minerals, DepositLayer.Seabed, seabedOverride, SeabedMinAccessibility, SeabedMaxAccessibility);

        minerals.LayersGenerated = true;
    }

    static void FillLayer(
        Game game,
        Entity body,
        MineralsDB minerals,
        DepositLayer layer,
        List<SystemBodyBlueprint.StartingMineralBlueprint>? blueprintOverride,
        double minAccess,
        double maxAccess)
    {
        var dest = minerals.For(layer);
        dest.Clear();
        if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        var bodyType = systemBodyInfoDB.BodyType;

        if (blueprintOverride != null)
        {
            foreach (var entry in blueprintOverride)
            {
                if (!game.StartingGameData.Minerals.TryGetValue(entry.Id, out var mineral))
                    continue;
                dest[mineral.ID] = FromAbundance(game, bodyType, entry.Abundance, entry.Accessibility);
            }
            return;
        }

        if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolume))
            return;

        var settings = game.GalaxyGen.Settings;
        double baseChance = settings.BaseMineralChance * 10;
        var typeMass = settings.SystemBodyMassByType[bodyType];
        double avgMass = (typeMass.Max + typeMass.Min) * 0.5;
        double massRatio = massVolume.MassDry / avgMass;
        double threshold = settings.MineralGenerationChanceByBodyType[bodyType];
        var rng = LayerRng(game, body, layer);

        foreach (var mineral in game.StartingGameData.Minerals.Values)
        {
            if (!mineral.Abundance.TryGetValue(bodyType, out var bodyAbundance))
                continue;
            double abundance = bodyAbundance * LayerAbundanceFor(mineral, layer);
            if (abundance <= 0)
                continue;

            double genChance = baseChance * massRatio * rng.NextDouble() * abundance;
            if (genChance < threshold)
                continue;

            double accessibility = minAccess + rng.NextDouble() * (maxAccess - minAccess);
            long amount = (long)Math.Round(settings.MaxMineralAmmountByBodyType[bodyType] * genChance * LayerAmountMultiplier);
            dest[mineral.ID] = new MineralDeposit
            {
                Accessibility = GeneralMath.Clamp(accessibility, minAccess, maxAccess),
                Amount = new Masked<long>(amount, AccessLevel.None),
                HalfOriginalAmount = amount / 2,
            };
        }
    }

    static MineralDeposit FromAbundance(Game game, BodyType bodyType, double abundance, double accessibility)
    {
        var mdi = new MineralDeposit
        {
            Accessibility = GeneralMath.Clamp(accessibility, 0, 1),
            Amount = new Masked<long>((long)Math.Round(game.GalaxyGen.Settings.MaxMineralAmmountByBodyType[bodyType] * abundance), AccessLevel.None),
        };
        mdi.HalfOriginalAmount = mdi.Amount.Actual / 2;
        return mdi;
    }
}

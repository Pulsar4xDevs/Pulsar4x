using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Technology;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// Survey levels 1 (Surface) and 2 (Crust). Higher levels are later phases.
/// Level costs and the L1 rich-and-accessible mineral cutoffs live here so tests and
/// the processor share one implementation.
/// </summary>
public static class GeoSurveyLevels
{
    public const string CrustSurveyTechId = CoreIds.CrustSurveyTech;
    public const string MantleSurveyTechId = CoreIds.MantleSurveyTech;
    public const string SeabedSurveyTechId = CoreIds.SeabedSurveyTech;

    /// <summary>The tech that opens survey stations and mines for <paramref name="layer"/>.</summary>
    public static string SurveyTechId(DepositLayer layer) => layer switch
    {
        DepositLayer.Mantle => MantleSurveyTechId,
        DepositLayer.Seabed => SeabedSurveyTechId,
        _ => CrustSurveyTechId,
    };

    /// <summary>True when any deposit on the layer is readable by the mask (access is not None).</summary>
    public static bool LayerKnownTo(MineralsDB? minerals, DepositLayer layer, int factionMask)
    {
        if (minerals == null)
            return false;
        foreach (var deposit in minerals.For(layer).Values)
        {
            if (deposit.Amount.GetAccess(factionMask) != AccessLevel.None)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The sponsor/company hand-over: every layer <paramref name="fromMask"/> can read is granted to
    /// <paramref name="toMask"/> as full (exact) readings. Returns the layers handed over.
    /// </summary>
    public static List<DepositLayer> HandOverReadings(MineralsDB? minerals, int fromMask, int toMask)
    {
        var handed = new List<DepositLayer>();
        if (minerals == null)
            return handed;
        foreach (var layer in MiningHelper.Layers)
        {
            if (!LayerKnownTo(minerals, layer, fromMask))
                continue;
            minerals.GrantLayerAccess(layer, toMask);
            handed.Add(layer);
        }
        return handed;
    }
    /// <summary>L1: Surface survey. Founds a colony and reveals the large, easy-to-reach crust deposits.</summary>
    public const byte SurfaceLevel = 1;
    /// <summary>Old name for <see cref="SurfaceLevel"/>.</summary>
    public const byte ReconLevel = SurfaceLevel;
    public const byte CrustLevel = 2;

    /// <summary>L1 is 20% of P, at least 10 points. L2 is P (the old full survey). Bodies with no P default to 1000.</summary>
    public static uint LevelCost(uint pointsRequired, int level)
    {
        uint p = pointsRequired > 0 ? pointsRequired : 1000u;
        return level switch
        {
            1 => Math.Max(10u, (uint)Math.Ceiling(p * 0.2)),
            2 => p,
            3 => 3 * p,
            4 => 4 * p,
            _ => p
        };
    }

    /// <summary>
    /// Highest completed level for this faction. An old save with
    /// <c>GeoSurveyStatus[f] == 0</c> and no stored level is treated as level 2.
    /// </summary>
    public static byte GetLevel(GeoSurveyableDB db, int factionId)
    {
        // Status 0 is the old complete marker and wins over a stored lower SurveyLevel
        // (a later writer may set 0 after EnsureDerived has already recorded L1).
        if (db.GeoSurveyStatus.TryGetValue(factionId, out var left) && left == 0)
            return CrustLevel;
        if (db.SurveyLevel.TryGetValue(factionId, out var level))
            return level;
        return 0;
    }

    public static bool HasLevel(GeoSurveyableDB db, int factionId, byte level)
        => GetLevel(db, factionId) >= level;

    /// <summary>True when the ship's survey tier can still raise this body's level.</summary>
    public static bool NeedsSurvey(GeoSurveyableDB db, int factionId, int shipTier)
        => GetLevel(db, factionId) < shipTier;

    /// <summary>
    /// The deepest survey level a ship (or a fleet, the best of its ships) can reach, from the survey
    /// scanners it carries: a Surface Surveyor reaches L1, a Crust Surveyor L2. Researching
    /// <see cref="CrustSurveyTechId"/> does not raise it; the faction has to fit a Crust Surveyor.
    /// A ship with no survey scanner reads as 1 (it cannot survey at all).
    /// </summary>
    public static int ShipSurveyTier(Entity? ship)
    {
        if (ship == null || !ship.IsValid)
            return SurfaceLevel;
        int tier = SurfaceLevel;
        if (ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var ability))
            tier = Math.Max(tier, ability.Tier);
        if (ship.TryGetDataBlob<FleetDB>(out var fleetDB))
        {
            foreach (var child in fleetDB.Children)
                tier = Math.Max(tier, ShipSurveyTier(child));
        }
        return tier;
    }

    /// <summary>
    /// The deepest survey level this faction can field a ship for: 2 once <see cref="CrustSurveyTechId"/>
    /// is researched (it unlocks the Crust Surveyor), otherwise 1. This is a capability for display only;
    /// an individual ship's tier comes from <see cref="ShipSurveyTier(Entity?)"/>.
    /// </summary>
    public static int FactionSurveyTierCap(FactionInfoDB? faction)
    {
        if (faction?.Data?.Techs != null
            && faction.Data.Techs.TryGetValue(CrustSurveyTechId, out var tech)
            && tech.Level >= 1)
            return CrustLevel;
        return SurfaceLevel;
    }

    public static int FactionSurveyTierCap(Game? game, int factionId)
    {
        if (game?.Factions != null
            && game.Factions.TryGetValue(factionId, out var entity)
            && entity.TryGetDataBlob<FactionInfoDB>(out var info))
            return FactionSurveyTierCap(info);
        return SurfaceLevel;
    }

    public static string LevelName(int level) => level switch
    {
        1 => "Surface",
        2 => "Crust",
        3 => "Mantle",
        4 => "Seabed",
        _ => "Unsurveyed"
    };

    /// <summary>
    /// Maps an old in-progress <see cref="GeoSurveyableDB.GeoSurveyStatus"/> (points left of P)
    /// onto L1 then L2. Completed old surveys (left == 0) are left unwritten and read as level 2.
    /// </summary>
    public static void EnsureDerived(GeoSurveyableDB db, int factionId)
    {
        if (db.SurveyLevel.ContainsKey(factionId) || db.LevelPointsLeft.ContainsKey(factionId))
            return;
        if (!db.GeoSurveyStatus.TryGetValue(factionId, out var left))
            return;
        if (left == 0)
            return;

        uint p = db.PointsRequired > 0 ? db.PointsRequired : 1000u;
        uint done = p > left ? p - left : 0u;
        uint l1 = LevelCost(p, 1);
        if (done < l1)
        {
            db.LevelPointsLeft[factionId] = l1 - done;
        }
        else
        {
            db.SurveyLevel[factionId] = ReconLevel;
            uint l2 = LevelCost(p, 2);
            uint intoL2 = done - l1;
            if (intoL2 >= l2)
            {
                db.SurveyLevel[factionId] = CrustLevel;
                db.GeoSurveyStatus[factionId] = 0;
                return;
            }
            db.LevelPointsLeft[factionId] = l2 - intoL2;
        }

        if (db.LevelPointsLeft.TryGetValue(factionId, out var stageLeft))
            db.GeoSurveyStatus[factionId] = stageLeft;
    }

    public static bool HasSurveyStarted(GeoSurveyableDB db, int factionId)
        => GetLevel(db, factionId) > 0
           || db.LevelPointsLeft.ContainsKey(factionId)
           || db.GeoSurveyStatus.ContainsKey(factionId);

    public static uint CurrentStageCost(GeoSurveyableDB db, int factionId, int shipTier)
    {
        EnsureDerived(db, factionId);
        int next = GetLevel(db, factionId) + 1;
        if (next > 4)
            return LevelCost(db.PointsRequired, 4);
        if (next > shipTier && GetLevel(db, factionId) >= 1)
            return LevelCost(db.PointsRequired, GetLevel(db, factionId));
        if (next > shipTier)
            return LevelCost(db.PointsRequired, Math.Max(1, shipTier));
        return LevelCost(db.PointsRequired, next);
    }

    public static uint CurrentStageRemaining(GeoSurveyableDB db, int factionId, int shipTier)
    {
        EnsureDerived(db, factionId);
        if (!NeedsSurvey(db, factionId, shipTier))
            return 0;
        if (db.LevelPointsLeft.TryGetValue(factionId, out var left))
            return left;
        return LevelCost(db.PointsRequired, GetLevel(db, factionId) + 1);
    }

    /// <summary>
    /// Points already applied toward this body's levels (completed level costs plus
    /// banked progress on the next unpaid level).
    /// </summary>
    public static uint PointsApplied(GeoSurveyableDB db, int factionId)
    {
        EnsureDerived(db, factionId);
        byte level = GetLevel(db, factionId);
        uint applied = 0;
        for (int i = 1; i <= level; i++)
            applied += LevelCost(db.PointsRequired, i);
        int next = level + 1;
        if (next <= 4 && db.LevelPointsLeft.TryGetValue(factionId, out var left))
        {
            uint cost = LevelCost(db.PointsRequired, next);
            if (cost > left)
                applied += cost - left;
        }
        return applied;
    }

    /// <summary>
    /// Bank leftover survey points into the next unpaid level without completing it.
    /// <see cref="GeoSurveyableDB.GeoSurveyStatus"/> is written as P minus total points
    /// applied (the pre-tier remaining the existing CommanderSkills test asserts).
    /// <see cref="GeoSurveyableDB.LevelPointsLeft"/> holds the next stage's remaining cost.
    /// </summary>
    public static void BankTowardNextLevel(GeoSurveyableDB db, int factionId, int next, uint points)
    {
        if (db == null || points == 0 || next < 1 || next > 4)
            return;
        uint cost = db.LevelPointsLeft.TryGetValue(factionId, out var left)
            ? left
            : LevelCost(db.PointsRequired, next);
        uint remaining = points < cost ? cost - points : 0;
        db.LevelPointsLeft[factionId] = remaining;
        uint applied = PointsApplied(db, factionId);
        // GeoSurveyStatus is P minus points applied so CommanderSkillsTests keeps
        // 150 remaining after a 100-point tick on P=250. 0 is reserved for L2 complete,
        // so if applied reaches P before L2 is marked, write the stage remaining instead.
        if (db.PointsRequired > applied)
            db.GeoSurveyStatus[factionId] = db.PointsRequired - applied;
        else
            db.GeoSurveyStatus[factionId] = remaining > 0 ? remaining : 1;
    }

    /// <summary>
    /// Apply survey points to crust levels, banking leftover at the ship/station
    /// tier cap the same way for both. Returns each level completed in this call.
    /// </summary>
    public static List<byte> ApplyCrustSurveyPoints(GeoSurveyableDB db, int factionId, uint points, int tier)
    {
        var completed = new List<byte>();
        if (db == null || points == 0)
            return completed;
        EnsureDerived(db, factionId);
        while (points > 0)
        {
            int next = GetLevel(db, factionId) + 1;
            if (next > 4)
                break;
            if (next > tier)
            {
                BankTowardNextLevel(db, factionId, next, points);
                break;
            }
            if (!NeedsSurvey(db, factionId, tier))
                break;
            if (!db.LevelPointsLeft.TryGetValue(factionId, out var left))
            {
                left = LevelCost(db.PointsRequired, next);
                db.LevelPointsLeft[factionId] = left;
                db.GeoSurveyStatus[factionId] = left;
            }

            if (points >= left)
            {
                points -= left;
                MarkComplete(db, factionId, (byte)next);
                completed.Add((byte)next);
            }
            else
            {
                left -= points;
                db.LevelPointsLeft[factionId] = left;
                db.GeoSurveyStatus[factionId] = left;
                points = 0;
            }
        }
        return completed;
    }

    /// <summary>
    /// True when this faction may found a colony on the body: bodies with a survey
    /// record need at least L1 recon, or a passive-sensor scan (<see cref="IsSensorScanned"/>). Earth (no record, or an on-demand record marked
    /// <see cref="GeoSurveyableDB.ReconExempt"/>) is exempt for every faction.
    /// </summary>
    public static bool CanFoundColony(Entity body, int factionId)
    {
        if (body == null)
            return false;
        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo))
            return true;
        // Earth gets a record on demand (a survey station); that must not impose the gate on later factions.
        if (geo.ReconExempt)
            return true;
        // The first planet scan by passive sensor (docs/plans/sensor-rework.md) opens a body as the Surface survey does.
        return HasLevel(geo, factionId, ReconLevel) || IsSensorScanned(geo, factionId);
    }

    /// <summary>
    /// True when one of the faction's passive sensors has resolved the body to <see cref="Pulsar4X.Sensors.PlanetScan.GateElements"/>
    /// elements (<see cref="Pulsar4X.Sensors.PlanetScan"/>). Sensor-scanned is the founding half of L1; the large-deposit reveal
    /// stays with the Surface (or Crust) survey.
    /// </summary>
    public static bool IsSensorScanned(GeoSurveyableDB? geo, int factionId) => Pulsar4X.Sensors.PlanetScan.IsScanned(geo, factionId);

    /// <summary>
    /// The crust level a faction should be shown for a body. The stored level, raised for start knowledge that never ran a
    /// survey: the owner of a colony on a recon-exempt body (Earth, no record or an on-demand
    /// <see cref="GeoSurveyableDB.ReconExempt"/> one) reads as crust L2, and any other faction on such a body as at least L1.
    /// A body with no minerals (a gas giant) has no crust to project.
    /// </summary>
    public static int ProjectedCrustLevel(Entity body, GeoSurveyableDB? geo, int factionId)
    {
        int level = geo != null ? GetLevel(geo, factionId) : 0;
        bool exempt = geo != null ? geo.ReconExempt : body.HasDataBlob<MineralsDB>();
        if (!exempt)
            return level;
        if (level >= CrustLevel)
            return level;
        bool owns = body.ColoniesOnBody().Any(c => c.FactionOwnerID == factionId);
        return owns ? CrustLevel : Math.Max(level, (int)ReconLevel);
    }

    /// <summary>Give this faction formal L1 recon without running a survey.</summary>
    public static void GrantRecon(Entity body, int factionId)
    {
        if (body != null && body.TryGetDataBlob<GeoSurveyableDB>(out var geo))
            MarkComplete(geo, factionId, ReconLevel);
    }

    public static float StagePercent(GeoSurveyableDB db, int factionId, int shipTier)
    {
        EnsureDerived(db, factionId);
        int level = GetLevel(db, factionId);
        if (level >= CrustLevel)
            return 100f;
        if (!HasSurveyStarted(db, factionId) && NeedsSurvey(db, factionId, shipTier))
            return 0f;
        // Capped at a completed level: do not read as 100% done. Report work already
        // applied (including banked leftover) toward the body's PointsRequired, so an
        // old in-progress status of 75 on P=100 shows 25% instead of 100% (or 5% of L2).
        if (!NeedsSurvey(db, factionId, shipTier))
        {
            uint p = db.PointsRequired;
            if (p == 0)
                return 100f;
            float percent = (float)PointsApplied(db, factionId) / p * 100f;
            return percent > 100f ? 100f : percent;
        }
        uint cost = LevelCost(db.PointsRequired, GetLevel(db, factionId) + 1);
        if (cost == 0)
            return 100f;
        uint left = CurrentStageRemaining(db, factionId, shipTier);
        return (1f - (float)left / cost) * 100f;
    }

    public static void MarkComplete(GeoSurveyableDB db, int factionId, byte level)
    {
        if (GetLevel(db, factionId) < level)
            db.SurveyLevel[factionId] = level;
        db.LevelPointsLeft.Remove(factionId);
        if (level >= CrustLevel)
            db.GeoSurveyStatus[factionId] = 0;
        else
            db.GeoSurveyStatus[factionId] = LevelCost(db.PointsRequired, level + 1);
    }

    /// <summary>
    /// Unlock and research <see cref="CrustSurveyTechId"/> so a test faction surveys at L2.
    /// If Tweaker's JSON is not loaded yet, a level-1 stand-in is installed in memory.
    /// </summary>
    public static void EnsureCrustSurveyTech(FactionDataStore data)
    {
        if (data == null)
            return;
        if (data.Techs.TryGetValue(CrustSurveyTechId, out var tech))
        {
            if (tech.Level < 1)
                data.IncrementTechLevel(tech);
            return;
        }
        if (data.LockedTechs != null && data.LockedTechs.ContainsKey(CrustSurveyTechId))
        {
            data.Unlock(CrustSurveyTechId);
            if (data.Techs.TryGetValue(CrustSurveyTechId, out tech) && tech.Level < 1)
                data.IncrementTechLevel(tech);
            return;
        }

        var standIn = new Tech(new TechBlueprint
        {
            UniqueID = CrustSurveyTechId,
            Name = "Crust Survey",
            Description = "Stand-in used until Tweaker's tech-crust-survey JSON is loaded.",
            MaxLevel = 1,
            CostFormula = "(1 + [Level]) * 500",
            DataFormula = "1",
        })
        {
            Level = 1
        };
        data.Techs.Add(CrustSurveyTechId, standIn);
    }

    public static double ReconMinAccessibility(Game? game)
        => game?.Settings?.ReconSurveyMinAccessibility ?? GameSettings.DefaultReconSurveyMinAccessibility;

    /// <summary>
    /// Minimum actual deposit size that L1 recon will reveal. Default is
    /// <see cref="GameSettings.ReconSurveyMinAmountMultiplier"/> times the smallest amount
    /// the generator emits for this body type (MaxMineralAmmount × MineralGenerationChance).
    /// That generation floor is the only existing amount band; there is no named median in data.
    /// </summary>
    public static long ReconMinAmount(Game? game, Entity? body)
    {
        double multiplier = game?.Settings?.ReconSurveyMinAmountMultiplier ?? GameSettings.DefaultReconSurveyMinAmountMultiplier;
        var type = BodyType.Asteroid;
        if (body != null && body.TryGetDataBlob<SystemBodyInfoDB>(out var info))
            type = info.BodyType;

        var gen = game?.GalaxyGen?.Settings;
        if (gen?.MaxMineralAmmountByBodyType != null
            && gen.MaxMineralAmmountByBodyType.TryGetValue(type, out int max) && max > 0)
        {
            double threshold = 0.1;
            if (gen.MineralGenerationChanceByBodyType != null
                && gen.MineralGenerationChanceByBodyType.TryGetValue(type, out var t))
                threshold = t;
            return (long)Math.Ceiling(multiplier * max * threshold);
        }

        return MedianFallback(body, multiplier);
    }

    static long MedianFallback(Entity? body, double multiplier)
    {
        if (body == null || !body.TryGetDataBlob<MineralsDB>(out var minerals) || minerals.Minerals.Count == 0)
            return long.MaxValue;
        var amounts = minerals.Minerals.Values.Select(d => d.Amount.Actual).OrderBy(a => a).ToList();
        long median = amounts[amounts.Count / 2];
        if (amounts.Count % 2 == 0)
            median = (amounts[amounts.Count / 2 - 1] + amounts[amounts.Count / 2]) / 2;
        return (long)Math.Ceiling(multiplier * median);
    }

    public static bool IsReconVisible(MineralDeposit deposit, double minAccess, long minAmount)
    {
        if (deposit == null || deposit.Accessibility < minAccess)
            return false;
        return deposit.Amount.Actual >= minAmount;
    }

    public static void GrantReconAccess(MineralsDB minerals, int factionMask, double minAccess, long minAmount)
    {
        if (minerals?.Minerals == null)
            return;
        foreach (var deposit in minerals.Minerals.Values)
        {
            if (!IsReconVisible(deposit, minAccess, minAmount))
                continue;
            var amount = deposit.Amount;
            amount.GrantPartial(factionMask);
            deposit.Amount = amount;
        }
    }

    public static void GrantReconAccess(MineralsDB minerals, Entity body, int factionMask, Game? game)
        => GrantReconAccess(minerals, factionMask, ReconMinAccessibility(game), ReconMinAmount(game, body));

    /// <summary>
    /// L2 and above grant full (exact) crust readings; L1 grants recon (partial, rich and accessible only).
    /// Ship surveys, ground stations, founding, charts and the Earth start all use this. L2 of a body with spice also
    /// unlocks the Spice Harvesting tech (<see cref="Spice.RevealTech"/>).
    /// </summary>
    public static void GrantCrustAccess(MineralsDB? minerals, Entity body, FactionInfoDB? info, Game? game, byte level)
    {
        if (info == null || minerals == null)
            return;
        if (level >= CrustLevel)
        {
            minerals.GrantFactionAccess(info.FactionMask);
            // Spice on Arrakis: the faction's own full crust reading puts Spice Harvesting on its tech tree.
            if (game != null)
                Spice.RevealTech(minerals, info, game);
        }
        else if (level == ReconLevel)
            GrantReconAccess(minerals, body, info.FactionMask, game);
        MiningHelper.RefreshBodyMiningRates(body);
    }

    /// <summary>
    /// A body whose blueprint sets <c>KnownCrust</c> (Earth in the shipped Sol) has its crust known at L2 (full, exact
    /// amounts) to every faction present at game start. The scenario / Earth exemption grants this, not Crust Survey.
    /// If the body has a survey record, starting factions are marked L2 there. A blueprint that leaves the flag unset
    /// counts only if it is <see cref="CoreIds.EarthBody"/>, so older data still grants Earth.
    /// </summary>
    public static void GrantEarthCrustToStartingFactions(Game? game)
    {
        if (game == null)
            return;
        // Bodies are matched to their blueprint by the blueprint's name, as the starting body is in GameSetup.Create.
        var knownCrustNames = game.StartingGameData.SystemBodies.Values
            .Where(b => b.KnownCrust ?? b.UniqueID == CoreIds.EarthBody)
            .Select(b => b.Name)
            .ToHashSet();
        if (knownCrustNames.Count == 0)
            return;

        foreach (var system in game.Systems)
        {
            foreach (var bodyInfo in system.GetAllDataBlobsOfType<SystemBodyInfoDB>())
            {
                var body = bodyInfo.OwningEntity;
                if (body == null || !knownCrustNames.Contains(body.GetDefaultName() ?? ""))
                    continue;
                if (!body.TryGetDataBlob<MineralsDB>(out var minerals))
                    continue;
                foreach (var faction in game.Factions.Values)
                {
                    if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                        continue;
                    minerals.GrantFactionAccess(info.FactionMask);
                    if (body.TryGetDataBlob<GeoSurveyableDB>(out var geo))
                        MarkComplete(geo, faction.Id, CrustLevel);
                }
            }
        }
    }

    public const string LayerCrust = "crust";
    public const string LayerMantle = "mantle";
    public const string LayerSeabed = "seabed";

    /// <summary>
    /// Used when a body has no <c>GeoSurveyPointsRequired</c> (Earth, or a
    /// <see cref="GeoSurveyableDB"/> with <c>PointsRequired == 0</c>).
    /// </summary>
    public const uint DefaultPointsRequired = 250;

    public static string NormalizeLayer(string? layer)
        => (layer ?? "").Trim().ToLowerInvariant();

    public static bool TryParseLayer(string? layer, out DepositLayer result)
    {
        switch (NormalizeLayer(layer))
        {
            case LayerCrust: result = DepositLayer.Crust; return true;
            case LayerMantle: result = DepositLayer.Mantle; return true;
            case LayerSeabed: result = DepositLayer.Seabed; return true;
            default:
                result = default;
                return false;
        }
    }

    public static string LayerKey(DepositLayer layer) => layer switch
    {
        DepositLayer.Crust => LayerCrust,
        DepositLayer.Mantle => LayerMantle,
        DepositLayer.Seabed => LayerSeabed,
        _ => LayerCrust
    };

    public static uint EffectivePointsRequired(GeoSurveyableDB? db)
        => db != null && db.PointsRequired > 0 ? db.PointsRequired : DefaultPointsRequired;

    public static uint LayerCost(uint pointsRequired, DepositLayer layer)
    {
        uint p = pointsRequired > 0 ? pointsRequired : DefaultPointsRequired;
        return layer switch
        {
            DepositLayer.Seabed => 3 * p,
            DepositLayer.Mantle => 4 * p,
            _ => LevelCost(p, CrustLevel)
        };
    }

    public static uint LayerCost(GeoSurveyableDB? db, DepositLayer layer)
        => LayerCost(EffectivePointsRequired(db), layer);

    public static SafeDictionary<int, uint>? LayerPointsDict(GeoSurveyableDB db, DepositLayer layer)
        => layer switch
        {
            DepositLayer.Mantle => db.MantlePointsLeft,
            DepositLayer.Seabed => db.SeabedPointsLeft,
            _ => null
        };

    /// <summary>
    /// Crust uses <see cref="HasLevel"/> at L2. Mantle and seabed are complete when
    /// their per-faction remaining is 0.
    /// </summary>
    public static bool HasLayer(GeoSurveyableDB? db, int factionId, DepositLayer layer)
    {
        if (layer == DepositLayer.Crust)
            return db != null && HasLevel(db, factionId, CrustLevel);
        if (db == null)
            return false;
        var dict = LayerPointsDict(db, layer);
        return dict != null && dict.TryGetValue(factionId, out var left) && left == 0;
    }

    public static bool HasLayerStarted(GeoSurveyableDB? db, int factionId, DepositLayer layer)
    {
        if (layer == DepositLayer.Crust)
            return db != null && HasSurveyStarted(db, factionId);
        if (db == null)
            return false;
        var dict = LayerPointsDict(db, layer);
        return dict != null && dict.ContainsKey(factionId);
    }

    public static uint LayerPointsRemaining(GeoSurveyableDB? db, int factionId, DepositLayer layer)
    {
        uint cost = LayerCost(db, layer);
        if (layer == DepositLayer.Crust)
            return 0; // crust remaining is stage-based; use CurrentStageRemaining
        if (db == null)
            return cost;
        var dict = LayerPointsDict(db, layer);
        if (dict == null)
            return cost;
        if (!dict.TryGetValue(factionId, out var left))
            return cost;
        return left;
    }

    public static bool CanSurveyLayer(Entity body, DepositLayer layer)
    {
        if (body == null)
            return false;
        return layer switch
        {
            DepositLayer.Crust => true,
            DepositLayer.Mantle => MiningHelper.HasMantle(body),
            DepositLayer.Seabed => MiningHelper.HasOcean(body),
            _ => false
        };
    }

    /// <summary>
    /// Why <paramref name="design"/> cannot be built or installed at <paramref name="colony"/>: a survey
    /// station or mine for a layer the colony's body does not have (mantle needs a Terrestrial, Moon or
    /// DwarfPlanet; seabed needs <see cref="MiningHelper.HasOcean"/>). Null when it can.
    /// Run-time stays guarded too (GroundSurveyProcessor), but a dead facility must not be built.
    /// </summary>
    public static string? InstallRefusal(Pulsar4X.Components.ComponentDesign? design, Entity? colony)
    {
        if (design == null || colony == null)
            return null;
        // A station builds onto itself: other rules, and nothing to lift.
        if (Pulsar4X.Ships.Stations.IsStation(colony))
            return Pulsar4X.Ships.Stations.InPlaceRefusal(design);
        if (Pulsar4X.Industry.OrbitalAtb.InstallRefusal(design, colony) is { } orbital)
            return orbital;
        string? layerKey = null;
        string noun = "facility";
        if (design.AttributesByType.TryGetValue(typeof(GroundSurveyAtb), out var survey) && survey is GroundSurveyAtb station)
        {
            layerKey = station.Layer;
            noun = "survey station";
        }
        else if (design.AttributesByType.TryGetValue(typeof(MineResourcesAtbDB), out var mine) && mine is MineResourcesAtbDB atb)
        {
            layerKey = atb.Layer;
            noun = "mine";
        }
        if (layerKey == null || !TryParseLayer(layerKey, out var layer) || layer == DepositLayer.Crust)
            return null;
        if (!colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfo) || !colonyInfo.PlanetEntity.IsValid)
            return null;
        if (CanSurveyLayer(colonyInfo.PlanetEntity, layer))
            return null;
        return layer == DepositLayer.Seabed
            ? $"A seabed {noun} needs a body with an ocean."
            : $"A mantle {noun} needs a terrestrial planet, moon or dwarf planet.";
    }

    /// <summary>True when this faction still has work a station of this layer can do.</summary>
    public static bool LayerNeedsSurvey(GeoSurveyableDB db, int factionId, DepositLayer layer, Game? game)
    {
        if (layer == DepositLayer.Crust)
        {
            int tier = 1;
            if (game != null)
                tier = FactionSurveyTierCap(game, factionId);
            return NeedsSurvey(db, factionId, tier);
        }
        return !HasLayer(db, factionId, layer);
    }

    public static float LayerPercent(GeoSurveyableDB? db, int factionId, DepositLayer layer)
    {
        if (HasLayer(db, factionId, layer))
            return 100f;
        uint cost = LayerCost(db, layer);
        if (cost == 0)
            return 100f;
        if (!HasLayerStarted(db, factionId, layer))
            return 0f;
        uint left = LayerPointsRemaining(db, factionId, layer);
        return (1f - (float)left / cost) * 100f;
    }

    public static GeoSurveyLayerView LayerView(GeoSurveyableDB? db, int factionId, DepositLayer layer)
    {
        uint cost = LayerCost(db, layer);
        bool complete = HasLayer(db, factionId, layer);
        bool started = HasLayerStarted(db, factionId, layer);
        uint left = complete ? 0 : LayerPointsRemaining(db, factionId, layer);
        long completed = complete ? cost : (started ? (long)cost - left : 0);
        if (completed < 0)
            completed = 0;
        return new GeoSurveyLayerView(layer, complete, started, LayerPercent(db, factionId, layer), cost, completed);
    }

    /// <summary>
    /// Attach a <see cref="GeoSurveyableDB"/> with <see cref="DefaultPointsRequired"/> when
    /// the body has none (Earth). Factions that already have a colony on the body, or
    /// already know its crust, are marked L2 so adding the record does not suddenly
    /// impose the L1 founding gate on them.
    /// </summary>
    public static GeoSurveyableDB EnsureSurveyRecord(Entity body, Game? game = null)
    {
        if (body.TryGetDataBlob<GeoSurveyableDB>(out var existing))
            return existing;

        var geo = new GeoSurveyableDB { PointsRequired = DefaultPointsRequired, ReconExempt = true };
        body.SetDataBlob(geo);
        if (game == null)
            return geo;

        var owners = new HashSet<int>();
        var manager = body.Manager;
        if (manager != null)
        {
            foreach (var colony in manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (colony.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity == body)
                    owners.Add(colony.FactionOwnerID);
            }
        }
        if (body.TryGetDataBlob<MineralsDB>(out var minerals) && minerals.Minerals != null)
        {
            foreach (var kv in game.Factions)
            {
                if (!kv.Value.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                    continue;
                foreach (var deposit in minerals.Minerals.Values)
                {
                    if (deposit.Amount.GetAccess(factionInfo.FactionMask) != AccessLevel.None)
                    {
                        owners.Add(kv.Key);
                        break;
                    }
                }
            }
        }
        foreach (var id in owners)
            MarkComplete(geo, id, CrustLevel);
        return geo;
    }
}

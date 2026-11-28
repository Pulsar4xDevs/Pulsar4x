using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Technology;

namespace Pulsar4X.GeoSurveys;

/// <summary>
/// Survey levels 1 (Reconnaissance) and 2 (Crust). Higher levels are later phases.
/// Level costs and the L1 rich-and-accessible mineral cutoffs live here so tests and
/// the processor share one implementation.
/// </summary>
public static class GeoSurveyLevels
{
    public const string CrustSurveyTechId = "tech-crust-survey";
    public const byte ReconLevel = 1;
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
    /// Runtime ship survey cap: 2 if the faction has researched <see cref="CrustSurveyTechId"/>
    /// to at least level 1, otherwise 1. No new component.
    /// </summary>
    public static int ShipSurveyTier(FactionInfoDB? faction)
    {
        if (faction?.Data?.Techs != null
            && faction.Data.Techs.TryGetValue(CrustSurveyTechId, out var tech)
            && tech.Level >= 1)
            return 2;
        return 1;
    }

    public static int ShipSurveyTier(Game? game, int factionId)
    {
        if (game?.Factions != null
            && game.Factions.TryGetValue(factionId, out var entity)
            && entity.TryGetDataBlob<FactionInfoDB>(out var info))
            return ShipSurveyTier(info);
        return 1;
    }

    public static string LevelName(int level) => level switch
    {
        1 => "Reconnaissance",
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
    /// True when this faction may found a colony on the body: bodies with a survey
    /// record need at least L1 recon. Earth (no GeoSurveyableDB) is exempt.
    /// </summary>
    public static bool CanFoundColony(Entity body, int factionId)
    {
        if (body == null)
            return false;
        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo))
            return true;
        return HasLevel(geo, factionId, ReconLevel);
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
    /// Earth's crust is known at least at L2 (partial, all deposits) to every faction present at
    /// game start. The scenario / Earth exemption grants this, not Crust Survey. Factions that
    /// already have full (exact) start-colony knowledge keep it: GrantPartial does not downgrade Full.
    /// If Earth later has a survey record, starting factions are marked L2 there.
    /// </summary>
    public static void GrantEarthCrustToStartingFactions(Game? game)
    {
        if (game == null)
            return;
        Entity? earth = null;
        foreach (var system in game.Systems)
        {
            if (NameLookup.TryGetFirstEntityWithName(system, "Earth", out var body))
            {
                earth = body;
                break;
            }
        }
        if (earth == null || !earth.TryGetDataBlob<MineralsDB>(out var minerals))
            return;

        foreach (var faction in game.Factions.Values)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                continue;
            minerals.GrantFactionPartialAccess(info.FactionMask);
            if (earth.TryGetDataBlob<GeoSurveyableDB>(out var geo))
                MarkComplete(geo, faction.Id, CrustLevel);
        }
    }
}

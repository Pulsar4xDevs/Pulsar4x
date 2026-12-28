using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// New-queen growth (thrumbrood.md section 3, slice G; Jon, 9 Dec 2026, with the defaults of Q15-Q21). In a system with Thrumbrood
/// but no queen:
/// <list type="bullet">
/// <item>two or more creatures of the top stage that can fight are rival candidates: they hunt each other with ordinary combat, and
/// the winner eats the dead (the wreck is a sibling's, so it feeds at <see cref="ThrumbroodSettings.SiblingGrowthYield"/>);</item>
/// <item>otherwise one creature is the candidate (the top stage, then the most growth, then the lowest id). The others bring her
/// <see cref="ThrumbroodSettings.CandidateShare"/> of what they eat, the richest food they can reach first (wrecks before rock), and
/// grow from the rest;</item>
/// <item>she is crowned when she reaches the last stage by growth (Q15). Alone, she grows by eating on her own (Q20). As a fallback,
/// after <see cref="ThrumbroodSettings.NewQueenGrowth_days"/> she is grown to the last stage at once and crowned.</item>
/// </list>
/// </summary>
public static class ThrumbroodQueens
{
    /// <summary>The daily step for a faction's creatures in a system with no queen (<paramref name="mine"/>, the living ones).</summary>
    public static void GrowQueen(List<Entity> mine, DateTime at)
    {
        if (mine.Count == 0)
            return;
        var settings = ThrumbroodFactory.FactionDBOf(mine[0]).Settings;
        int top = mine.Max(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Stage);
        var rivals = mine.Where(c => (c.TryGetDataBlob<ThrumbroodDB>(out var cThrumbroodDB) ? cThrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Stage == top && CanFight(c)).OrderBy(c => c.Id).ToList();
        foreach (var creature in mine)
        {
            if (!creature.TryGetDataBlob<ThrumbroodDB>(out var creatureThrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            creatureThrumbroodDB.RivalCandidate = rivals.Count >= 2 && rivals.Contains(creature);
        }
        if (rivals.Count >= 2)
        {
            // No candidate while they fight it out.
            foreach (var creature in mine)
            {
                if (!creature.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB2)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
                thrumbroodDB2.QueenGrowthStartedAt = null;
            }
            return;
        }

        var candidate = mine.FirstOrDefault(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB3) ? thrumbroodDB3 : throw new KeyNotFoundException(nameof(ThrumbroodDB))).QueenGrowthStartedAt != null);
        if (candidate == null)
        {
            candidate = mine
                .OrderByDescending(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB4) ? thrumbroodDB4 : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Stage)
                .ThenByDescending(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB5) ? thrumbroodDB5 : throw new KeyNotFoundException(nameof(ThrumbroodDB))).GrowthMass_kg)
                .ThenBy(c => c.Id)
                .First();
            if (!candidate.TryGetDataBlob<ThrumbroodDB>(out var candidateThrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            candidateThrumbroodDB.QueenGrowthStartedAt = at;
        }
        if (!candidate.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        if (db.Stage >= settings.StageCount)
            ThrumbroodFactory.TryMakeQueen(candidate, at);
        else if ((at - db.QueenGrowthStartedAt!.Value).TotalDays >= settings.NewQueenGrowth_days)
        {
            ThrumbroodFactory.GrowToFullSize(candidate);
            ThrumbroodFactory.TryMakeQueen(candidate, at);
        }
    }

    /// <summary>The candidate of a queenless system that <paramref name="creature"/> could feed: not itself, and not while rivals fight.</summary>
    public static Entity? CandidateFor(Entity creature, List<Entity> mine)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        if (thrumbroodDB.QueenGrowthStartedAt != null || !(creature.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB2) ? thrumbroodDB2 : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Organs.Any(o => !o.Lost && o.Id == "mandibles"))
            return null;
        return mine.FirstOrDefault(c => c.IsValid && c.Id != creature.Id && (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB3) ? thrumbroodDB3 : throw new KeyNotFoundException(nameof(ThrumbroodDB))).QueenGrowthStartedAt != null);
    }

    /// <summary>The nearest other rival candidate, or null.</summary>
    public static Entity? RivalOf(Entity creature, List<Entity> mine)
        => mine.Where(c => c.IsValid && c.Id != creature.Id && (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).RivalCandidate)
            .OrderBy(c => ThrumbroodAI.Distance(creature, c)).ThenBy(c => c.Id)
            .FirstOrDefault();

    /// <summary>True when both are rival candidates of one faction: they may fight each other, which siblings never do otherwise.</summary>
    public static bool AreRivals(Entity a, Entity b)
        => a.Id != b.Id && a.FactionOwnerID == b.FactionOwnerID
           && a.TryGetDataBlob<ThrumbroodDB>(out var da) && da.RivalCandidate
           && b.TryGetDataBlob<ThrumbroodDB>(out var db) && db.RivalCandidate;

    /// <summary>
    /// A meal of <paramref name="kg"/> for a creature that ate it: one feeding the candidate sets <see cref="ThrumbroodSettings.CandidateShare"/>
    /// aside for her (Q19) and grows from the rest (Q21); any other creature is fed all of it.
    /// </summary>
    public static void Eaten(Entity creature, double kg, ThrumbroodSettings settings)
    {
        if (!(kg > 0))
            return;
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        if (db.Mode == ThrumbroodMode.FeedCandidate)
        {
            double carried = kg * Math.Clamp(settings.CandidateShare, 0, 1);
            db.CarriedFood_kg += carried;
            kg -= carried;
        }
        ThrumbroodGrowth.Feed(creature, kg);
    }

    /// <summary>
    /// The daily move of a creature feeding the candidate: within <see cref="ThrumbroodSettings.FeedRange_km"/> of her it hands over what
    /// it carries; with a full load (<see cref="ThrumbroodSettings.CarryLoad_kg"/>) it goes to her; otherwise it goes to the richest food
    /// it can reach, a wreck no armed enemy watches before rock.
    /// </summary>
    internal static void Bring(Entity creature, ThrumbroodDB db, Entity candidate, ThrumbroodSettings settings)
    {
        if (db.CarriedFood_kg > 0 && ThrumbroodAI.Distance(creature, candidate) <= settings.FeedRange_km * 1000)
        {
            double kg = db.CarriedFood_kg;
            db.CarriedFood_kg = 0;
            ThrumbroodGrowth.Feed(candidate, kg);
            return;
        }
        if (db.CarriedFood_kg >= settings.CarryLoad_kg)
        {
            if (!candidate.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
            ThrumbroodAI.MoveToBody(creature, db, positionDB.Parent);
            return;
        }
        if (ThrumbroodProcessor.WreckFor(creature, settings, settings.WreckReach_km * 1000) is { } wreck && !ThrumbroodHealing.InCombat(creature, settings))
        {
            if (ThrumbroodAI.Distance(creature, wreck) > settings.BiteRange_m)
                ThrumbroodAI.Intercept(creature, db, wreck);
            return;
        }
        if (ThrumbroodProcessor.FoodFor(creature, settings) == null)
            ThrumbroodAI.MoveToBody(creature, db, ThrumbroodAI.BestRock(creature, settings));
    }

    /// <summary>Living mandibles or a ranged organ: a creature that can take part in a rivals' fight.</summary>
    static bool CanFight(Entity creature)
        => (creature.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).Organs.Any(o => !o.Lost && o.Id == "mandibles") || ThrumbroodAI.Reach(creature) > 0;
}

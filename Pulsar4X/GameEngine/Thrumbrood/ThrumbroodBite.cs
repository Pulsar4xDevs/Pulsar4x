using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The bite (Jon's Q6, docs/plans/thrumbrood-combat-plan.md slice C): a contact hit within <see cref="ThrumbroodSettings.BiteRange_m"/>,
/// outside the fire-control chain. Each living mandible organ strikes as one chitin slug, through the damage engine like any hit.
/// </summary>
public static class ThrumbroodBite
{
    /// <summary>The chitin PartMat's density (basemod), for the size of the jaw's tip.</summary>
    const double ChitinDensity_kgm3 = 1_400;

    /// <summary>
    /// Queues a bite on <paramref name="target"/> and stamps <see cref="ThrumbroodDB.LastBiteAt"/>; the caller runs
    /// <see cref="DamageQueue.ResolveAll"/>. Refused (false) when the target is not a ship or is a colony (Q13), is out of range,
    /// when the last bite was less than <see cref="ThrumbroodSettings.BiteCycle_s"/> ago, or when no mandibles are left.
    /// </summary>
    public static bool TryBite(Entity creature, Entity target, DamageQueue queue)
    {
        if (!target.IsValid || !target.HasDataBlob<ShipInfoDB>() || target.HasDataBlob<ColonyInfoDB>() || target.Manager != creature.Manager)
            return false;
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        var now = creature.StarSysDateTime;
        if (db.LastBiteAt != default && (now - db.LastBiteAt).TotalSeconds < settings.BiteCycle_s)
            return false;
        var mandibles = db.Organs.Where(o => !o.Lost && o.Id == "mandibles" && ThrumbroodOrgans.ComponentOf(creature, o) != null).ToList();
        if (mandibles.Count == 0)
            return false;
        var line = MoveMath.GetAbsolutePosition(target) - MoveMath.GetAbsolutePosition(creature);
        double distance = line.Length();
        if (distance > settings.BiteRange_m)
            return false;

        var along = distance > 0 ? line / distance : new Vector3(1, 0, 0);
        var velocity = MoveMath.GetAbsoluteFutureVelocity(creature, now) - MoveMath.GetAbsoluteFutureVelocity(target, now)
                       + along * settings.BiteJawSpeed_ms;
        var facing = ShipFacing.GetFacing(target, now);
        var impact = facing.ImpactFrom(along);
        var shipFrame = facing.ToShipFrame(velocity) with { Z = velocity.Z };
        var hits = new List<DamageEvent>();
        foreach (var organ in mandibles)
        {
            double mass = organ.Mass_kg * settings.BiteSlugShare;
            double radius = Math.Cbrt(3 * mass / (4 * Math.PI * ChitinDensity_kgm3)); // the jaw's tip as a ball of chitin
            hits.Add(new KineticHit(impact, mass, shipFrame, settings.ChitinId, radius, creature.Id.ToString()));
        }
        queue.Add(target, hits, creature, "Bite", null);
        db.LastBiteAt = now;
        return true;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Weapons;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Healing (Jon's rule, docs/plans/thrumbrood-combat-plan.md slice F). Healing is part of growth: while a creature is injured, its
/// food (after the stores) goes into <see cref="ThrumbroodDB.RepairPool_kg"/>, not growth. Each daily pass, out of combat, the pool
/// pays for repair: a damaged organ heals slowly, a lost organ grows back more slowly still, and the time scales with the damage.
/// Once nothing is owed, the rest of the pool is growth.
/// </summary>
public static class ThrumbroodHealing
{
    /// <summary>
    /// Food (kg) the creature still needs to be whole: each damaged living organ (1 − health) × mass × heal cost, each lost organ
    /// (mass − regrown) × <see cref="ThrumbroodSettings.RegrowCostFactor"/>, and the carapace's plates (1 − health) × plate mass.
    /// </summary>
    public static double Debt_kg(Entity creature, ThrumbroodDB db)
    {
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        double debt = 0;
        foreach (var organ in db.Organs)
        {
            if (organ.Lost)
                debt += Math.Max(0, organ.Mass_kg - organ.Regrown_kg) * settings.RegrowCostFactor;
            else if (ThrumbroodOrgans.ComponentOf(creature, organ) is { } part)
                debt += (1 - part.HealthPercent) * organ.Mass_kg * settings.HealCost_kgPerKg;
        }
        if (ShipArmor.DamagedPlates(creature).Count > 0)
            debt += ThrumbroodBody.Plates(creature).Sum(p => (1 - ShipArmor.GetArmorPlateHealth(creature, p.Id)) * p.MassKg) * settings.HealCost_kgPerKg;
        return debt;
    }

    /// <summary>
    /// Q15: a hostile armed ship (an enemy by <see cref="MissileTargeting.IsHostileShip"/>, firing or with a weapon part) is within
    /// <see cref="ThrumbroodSettings.WreckSafeRange_km"/>.
    /// </summary>
    public static bool InCombat(Entity creature, ThrumbroodSettings settings)
    {
        var game = creature.Manager!.Game;
        var here = Pulsar4X.Movement.MoveMath.GetAbsolutePosition(creature);
        double range_m = settings.WreckSafeRange_km * 1000;
        foreach (var ship in creature.Manager.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>())
        {
            if (!MissileTargeting.IsHostileShip(game, creature.FactionOwnerID, ship))
                continue;
            bool armed = ship.HasDataBlob<GenericFiringWeaponsDB>()
                         || (ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetComponentsByAttribute<GenericWeaponAtb>(out var weapons) && weapons.Count > 0);
            if (armed && (Pulsar4X.Movement.MoveMath.GetAbsolutePosition(ship) - here).Length() <= range_m)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Food the creature has eaten while injured goes into the pool (after the stores). Returns the kg it took: all of
    /// <paramref name="kg"/> while anything is owed, else none.
    /// </summary>
    internal static double TakeIntoPool(Entity creature, ThrumbroodDB db, double kg)
    {
        if (!(kg > 0) || db.IsQueen || !(Debt_kg(creature, db) > 0))
            return 0;
        db.RepairPool_kg += kg;
        return kg;
    }

    /// <summary>
    /// Spends the pool on <paramref name="days"/> of healing, out of combat only. In order: the damaged living organs, lowest health
    /// first, each by at most <see cref="ThrumbroodSettings.HealFraction_perDay"/> of full health a day; then the carapace's plates,
    /// lowest first, by at most that share of the carapace's mass; then the lost organs, largest first, each by at most
    /// <see cref="ThrumbroodSettings.RegrowFraction_perDay"/> of its mass a day. A queen spends her spawn reserve once her pool is
    /// gone. A lost organ paid off in full comes back whole, at its recorded mass: returns true, and the caller runs a growth step.
    /// With nothing owed, the pool's rest is growth.
    /// </summary>
    public static bool Heal(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings, double days)
    {
        if (!(days > 0))
            return false;
        if (!(Debt_kg(creature, db) > 0))
        {
            GrowFromPool(creature, db);
            return false;
        }
        if (InCombat(creature, settings))
            return false;

        bool healed = false;
        // Damaged living organs, the most damaged first; ties by organ order.
        var wounded = db.Organs
            .Select((organ, index) => (organ, index, part: organ.Lost ? null : ThrumbroodOrgans.ComponentOf(creature, organ)))
            .Where(w => w.part != null && w.part.HealthPercent < 1f && w.organ.Id != ThrumbroodBody.Carapace)
            .OrderBy(w => w.part!.HealthPercent).ThenBy(w => w.index)
            .ToList();
        foreach (var (organ, _, part) in wounded)
        {
            double cost = settings.HealCost_kgPerKg * organ.Mass_kg;
            double gain = Math.Min(1 - part!.HealthPercent, settings.HealFraction_perDay * days);
            if (cost > 0)
                gain = Math.Min(gain, Available(db) / cost);
            if (!(gain > 0))
                break;
            Spend(db, gain * cost);
            part.HealthPercent = (float)Math.Min(1, part.HealthPercent + gain);
            healed = true;
        }

        // The carapace, plate by plate, the weakest first.
        if (ShipArmor.DamagedPlates(creature).Count > 0)
        {
            double budget_kg = settings.HealFraction_perDay * days * (db.Organs.FirstOrDefault(o => o.Id == ThrumbroodBody.Carapace)?.Mass_kg ?? 0);
            foreach (var (id, mass) in ThrumbroodBody.Plates(creature).OrderBy(p => ShipArmor.GetArmorPlateHealth(creature, p.Id)).ThenBy(p => p.Id, StringComparer.Ordinal))
            {
                float health = ShipArmor.GetArmorPlateHealth(creature, id);
                if (health >= 1f || !(mass > 0))
                    continue;
                double kg = Math.Min(Math.Min((1 - health) * mass, budget_kg), Available(db) / settings.HealCost_kgPerKg);
                if (!(kg > 0))
                    break;
                Spend(db, kg * settings.HealCost_kgPerKg);
                budget_kg -= kg;
                ShipArmor.SetArmorPlateHealth(creature, id, (float)Math.Min(1, health + kg / mass));
            }
        }

        // Lost organs, the largest first; ties by organ order.
        bool cameBack = false;
        var lost = db.Organs.Select((organ, index) => (organ, index)).Where(l => l.organ.Lost)
            .OrderByDescending(l => l.organ.Mass_kg).ThenBy(l => l.index).Select(l => l.organ).ToList();
        foreach (var organ in lost)
        {
            double kg = Math.Min(organ.Mass_kg - organ.Regrown_kg, settings.RegrowFraction_perDay * days * organ.Mass_kg);
            if (settings.RegrowCostFactor > 0)
                kg = Math.Min(kg, Available(db) / settings.RegrowCostFactor);
            if (!(kg > 0))
                break;
            Spend(db, kg * settings.RegrowCostFactor);
            organ.Regrown_kg += kg;
            if (organ.Regrown_kg >= organ.Mass_kg - 1e-9)
            {
                organ.Lost = false; // back whole: the next sync installs it at its recorded mass
                organ.ComponentId = "";
                organ.Regrown_kg = 0;
                cameBack = true;
            }
        }

        if (healed)
            ReCalcProcessor.ReCalcAbilities(creature); // a part back over its working threshold works again
        if (!(Debt_kg(creature, db) > 0) && !cameBack)
            GrowFromPool(creature, db);
        return cameBack;
    }

    /// <summary>Food the healing can spend: the pool, and for a queen her spawn reserve as well.</summary>
    static double Available(ThrumbroodDB db) => db.RepairPool_kg + (db.IsQueen ? db.SpawnReserve_kg : 0);

    /// <summary>Takes <paramref name="kg"/> from the pool first, then (a queen) from her reserve.</summary>
    static void Spend(ThrumbroodDB db, double kg)
    {
        double fromPool = Math.Min(kg, db.RepairPool_kg);
        db.RepairPool_kg -= fromPool;
        if (db.IsQueen)
            db.SpawnReserve_kg = Math.Max(0, db.SpawnReserve_kg - (kg - fromPool));
    }

    /// <summary>Once nothing is owed, what is left in the pool is fed to growth as an ordinary meal.</summary>
    static void GrowFromPool(Entity creature, ThrumbroodDB db)
    {
        if (!(db.RepairPool_kg > 0))
            return;
        double kg = db.RepairPool_kg;
        db.RepairPool_kg = 0;
        ThrumbroodGrowth.Grow(creature, kg);
    }
}

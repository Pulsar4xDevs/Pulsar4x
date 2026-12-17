using System;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Growth and the evolution triggers (docs/plans/thrumbrood.md, section 2). A meal is split into chunks. Each chunk
/// enlarges one existing living organ, chosen from the system's random stream. When the growth mass reaches the next stage's
/// threshold, that stage's trigger fires once and adds its organ. Between triggers the organ count never changes.
/// </summary>
public static class ThrumbroodGrowth
{
    /// <summary>
    /// A meal of <paramref name="kg"/>: eating (asteroids, wrecks) calls this. It first tops up the biomass stores (the skin's and
    /// the gut's holds) as <see cref="ThrumbroodSettings.BiomassId"/> cargo, up to their free room, so a creature that eats can
    /// always move and reload. While the creature is injured the rest goes into its repair pool (slice F,
    /// <see cref="ThrumbroodHealing"/>); otherwise it is growth (<see cref="Grow"/>), or a queen's spawn reserve. Returns the kg stored.
    /// </summary>
    public static double Feed(Entity creature, double kg)
    {
        if (!(kg > 0) || !double.IsFinite(kg))
            return 0;
        double stored = Store(creature, kg);
        double pooled = ThrumbroodHealing.TakeIntoPool(creature, creature.GetDataBlob<ThrumbroodDB>(), kg - stored);
        Grow(creature, kg - stored - pooled);
        return stored;
    }

    /// <summary>Puts up to <paramref name="kg"/> of biomass into the creature's stores; returns the kg that went in.</summary>
    static double Store(Entity creature, double kg)
    {
        if (!creature.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return 0;
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        var biomass = creature.GetFactionOwner.GetDataBlob<FactionInfoDB>().Data.CargoGoods.GetAny(settings.BiomassId);
        if (biomass == null || !(biomass.MassPerUnit > 0))
            return 0;
        long units = (long)Math.Floor(kg / biomass.MassPerUnit + 1e-9);
        return units > 0 ? cargo.AddCargoByUnit(biomass, units) * biomass.MassPerUnit : 0;
    }

    /// <summary>
    /// Grows a creature by <paramref name="kg"/>, chunk by chunk into random living organs, firing the evolution triggers it
    /// reaches. A queen's growth goes to her spawn reserve instead.
    /// </summary>
    public static void Grow(Entity creature, double kg)
    {
        if (!(kg > 0) || !double.IsFinite(kg))
            return;
        var db = creature.GetDataBlob<ThrumbroodDB>();
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        if (db.IsQueen)
        {
            db.SpawnReserve_kg += kg;
            return;
        }

        var rng = creature.Manager!.RNG;
        bool triggered = false;
        double left = kg;
        while (left > 0)
        {
            double chunk = settings.EnlargeChunk_kg > 0 ? Math.Min(left, settings.EnlargeChunk_kg) : left;
            left -= chunk;
            db.GrowthMass_kg += chunk;
            var living = db.Organs.Where(o => !o.Lost).ToList(); // a lost organ is never enlarged
            if (living.Count > 0)
                living[rng.Next(0, living.Count)].Mass_kg += chunk;
            while (db.Stage < settings.StageCount && db.GrowthMass_kg >= settings.StageThresholds_kg[db.Stage])
            {
                db.Stage++;
                triggered |= FireTrigger(db, settings, db.Stage);
            }
        }
        ThrumbroodOrgans.Sync(creature, db, settings); // new organs get their components
        // Q2, step growth: the body is laid out again (and the organs resized) at a trigger or after enough growth, not every meal.
        if (triggered || db.OrganMass_kg >= db.OrganMassAtLastStep_kg * (1 + settings.RelayoutGrowth_pct / 100))
            ThrumbroodBody.Step(creature, db, settings);
        else
            UpdateMass(creature, db, settings);
    }

    /// <summary>Adds the stage's organ, once. False when that stage's trigger has already fired.</summary>
    internal static bool FireTrigger(ThrumbroodDB db, ThrumbroodSettings settings, int stage)
    {
        if (db.TriggersFired.Contains(stage))
            return false;
        db.TriggersFired.Add(stage);
        db.Organs.Add(new ThrumbroodOrgan(settings.EvolutionOrgans[stage - 1], settings.NewOrganMass_kg));
        return true;
    }

    /// <summary>
    /// Dry mass = the body's structural supports plus the living organs (the carapace, the body's armour, is one of them), so nothing
    /// counts twice; before the first growth step the design's own mass. Volume from the body density.
    /// </summary>
    internal static void UpdateMass(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)
    {
        var body = ThrumbroodBody.BodyOf(creature);
        double mass = (body != null ? body.SupportMassKg : creature.GetDataBlob<ShipInfoDB>().Design.MassPerUnit) + db.OrganMass_kg;
        creature.SetDataBlob(MassVolumeDB.NewFromMassAndVolume(mass, mass / settings.Density_kgm3));
    }
}

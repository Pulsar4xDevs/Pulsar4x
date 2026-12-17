using System;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Ships;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Growth and the evolution triggers (docs/plans/thrumbrood.md, section 2). A meal is split into chunks. Each chunk
/// enlarges one existing living organ, chosen from the system's random stream. When the growth mass reaches the next stage's
/// threshold, that stage's trigger fires once and adds its organ. Between triggers the organ count never changes.
/// </summary>
public static class ThrumbroodGrowth
{
    /// <summary>
    /// Feeds a creature <paramref name="kg"/> of growth. Eating (asteroids, wrecks) will call this. A queen's meal goes
    /// to her spawn reserve instead.
    /// </summary>
    public static void Feed(Entity creature, double kg)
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

using System;
using System.Linq;
using System.Collections.Generic;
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
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        double pooled = ThrumbroodHealing.TakeIntoPool(creature, thrumbroodDB, kg - stored);
        Grow(creature, kg - stored - pooled);
        return stored;
    }

    /// <summary>Puts up to <paramref name="kg"/> of biomass into the creature's stores; returns the kg that went in.</summary>
    static double Store(Entity creature, double kg)
    {
        if (!creature.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return 0;
        var settings = ThrumbroodFactory.FactionDBOf(creature).Settings;
        if (!creature.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var biomass = factionInfoDB.Data.CargoGoods.GetAny(settings.BiomassId);
        if (biomass == null || !(biomass.MassPerUnit > 0))
            return 0;
        long units = (long)Math.Floor(kg / biomass.MassPerUnit + 1e-9);
        if (units <= 0)
            return 0;
        long added = cargo.AddCargoByUnit(biomass, units);
        if (added > 0 && creature.TryGetDataBlob<MassVolumeDB>(out var mass))
            mass.UpdateMassTotal(cargo); // the stores' biomass is mass the drive has to push
        return added * biomass.MassPerUnit;
    }

    /// <summary>
    /// Grows a creature by <paramref name="kg"/>, chunk by chunk into random living organs, firing the evolution triggers it
    /// reaches. A queen's growth goes to her spawn reserve instead.
    /// </summary>
    public static void Grow(Entity creature, double kg)
    {
        if (!(kg > 0) || !double.IsFinite(kg))
            return;
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        var factionDB = ThrumbroodFactory.FactionDBOf(creature);
        var settings = factionDB.Settings;
        if (db.IsQueen)
        {
            AddToReserve(db, kg, settings);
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
                EnlargeChunk(db, living, living[rng.Next(0, living.Count)], chunk, settings);
            while (db.Stage < settings.StageCount && db.GrowthMass_kg >= settings.StageThresholds_kg[db.Stage])
            {
                db.Stage++;
                triggered |= FireTrigger(factionDB, db, db.Stage);
            }
        }
        ThrumbroodOrgans.Sync(creature, db, settings); // new organs get their components
        // Q2, step growth: the body is laid out again (and the organs resized) at a trigger or after enough growth, not every meal.
        if (triggered || db.OrganMass_kg >= db.OrganMassAtLastStep_kg * (1 + settings.RelayoutGrowth_pct / 100))
            ThrumbroodBody.Step(creature, db, settings);
        else
            UpdateMass(creature, db, settings);
    }

    /// <summary>
    /// Adds the stage's organ, once. False when that stage's trigger has already fired. Slice D: once the faction has learned to (it
    /// ate a jump drive or a reactor), a trigger at or above <see cref="ThrumbroodSettings.JumpOrganMinStage"/>
    /// (<see cref="ThrumbroodSettings.ReactorOrganMinStage"/>) also adds a jump organ (a reactor organ), if the creature has none yet.
    /// A queen never grows a jump organ: she never jumps.
    /// </summary>
    /// <summary>
    /// Item 72: grows one chunk while keeping solar wings or a reactor organ in proportion to the drive's power draw.
    /// If the drive currently needs more power than the creature's 1 AU solar + reactor design capacity, the chunk goes to the
    /// primary power organ (reactor if present, else solar wings, else solar skin). When a random roll lands on a drive organ,
    /// the chunk is split between the drive and its primary power organ in their exact kW/kg ratio so wings or reactor keep pace.
    /// </summary>
    static void EnlargeChunk(ThrumbroodDB db, List<ThrumbroodOrgan> living, ThrumbroodOrgan picked, double chunk, ThrumbroodSettings settings)
    {
        var powerOrgan = PrimaryPowerOrgan(living);
        if (powerOrgan != null)
        {
            double driveKW = ThrumbroodOrgans.DrivePowerKW(db, settings);
            double powerCapKW = ThrumbroodOrgans.DesignPowerCapKW(db, settings);
            if (driveKW > powerCapKW)
            {
                powerOrgan.Mass_kg += chunk;
                return;
            }
            if (picked.Id == IonDrive || picked.Id == PlasmaDrive)
            {
                double driveKWPerKg = ThrumbroodOrgans.DrivePowerKWPerKg(picked.Id, settings);
                double powerKWPerKg = powerOrgan.Id == ReactorOrgan ? settings.ReactorOrgan_kWPerKg : settings.SolarTargetOutput_kWPerKg;
                if (driveKWPerKg > 0 && powerKWPerKg > 0)
                {
                    double driveShare = powerKWPerKg / (powerKWPerKg + driveKWPerKg);
                    double driveAdd = chunk * driveShare;
                    picked.Mass_kg += driveAdd;
                    powerOrgan.Mass_kg += chunk - driveAdd;
                    return;
                }
            }
        }
        picked.Mass_kg += chunk;
    }

    static ThrumbroodOrgan? PrimaryPowerOrgan(List<ThrumbroodOrgan> living)
        => living.FirstOrDefault(o => o.Id == ReactorOrgan)
           ?? living.FirstOrDefault(o => o.Id == SolarWings)
           ?? living.FirstOrDefault(o => o.Id == SolarSkin);

    internal static bool FireTrigger(ThrumbroodFactionDB faction, ThrumbroodDB db, int stage)
    {
        var settings = faction.Settings;
        if (db.TriggersFired.Contains(stage))
            return false;
        db.TriggersFired.Add(stage);
        string organId = settings.EvolutionOrgans[stage - 1];
        if (organId == IonDrive)
        {
            // Item 72: larvae sprout solar wings alongside the ion drive, and the drive starts small so wings power it near 1 AU.
            db.Organs.Add(new ThrumbroodOrgan(IonDrive, settings.DriveInitialMass_kg));
            if (db.Organs.All(o => o.Id != SolarWings))
                db.Organs.Add(new ThrumbroodOrgan(SolarWings, settings.NewOrganMass_kg));
        }
        else if (organId == PlasmaDrive)
        {
            // Item 72: at the grown stage, the ion drive metamorphoses into a plasma drive, carrying over its living mass.
            double mass = settings.DriveInitialMass_kg;
            var ion = db.Organs.FirstOrDefault(o => o.Id == IonDrive);
            if (ion != null)
            {
                if (!ion.Lost)
                    mass = Math.Max(mass, ion.Mass_kg);
                db.Organs.Remove(ion);
            }
            db.Organs.Add(new ThrumbroodOrgan(PlasmaDrive, mass));
        }
        else
        {
            db.Organs.Add(new ThrumbroodOrgan(organId, settings.NewOrganMass_kg));
        }
        if (faction.CanGrowJumpDrive && !db.IsQueen && stage >= settings.JumpOrganMinStage && db.Organs.All(o => o.Id != JumpOrgan))
            db.Organs.Add(new ThrumbroodOrgan(JumpOrgan, settings.NewOrganMass_kg));
        if (faction.CanGrowReactor && stage >= settings.ReactorOrganMinStage && db.Organs.All(o => o.Id != ReactorOrgan))
            db.Organs.Add(new ThrumbroodOrgan(ReactorOrgan, settings.NewOrganMass_kg));
        return true;
    }

    /// <summary>The organ that holds a queen's spawn reserve.</summary>
    public const string BroodSac = "brood-sac";

    /// <summary>
    /// The most spawn reserve (kg) the creature can hold: its living brood sac's mass × <see cref="ThrumbroodSettings.BroodSacReserve_kgPerKg"/>.
    /// 0 with no living brood sac.
    /// </summary>
    public static double ReserveCap_kg(ThrumbroodDB db, ThrumbroodSettings settings)
        => db.Organs.Where(o => !o.Lost && o.Id == BroodSac).Sum(o => o.Mass_kg) * settings.BroodSacReserve_kgPerKg;

    /// <summary>
    /// Adds <paramref name="kg"/> to a queen's spawn reserve, up to what her brood sac holds; the rest is lost. A reserve above what
    /// the sac holds now (the sac was hurt or lost) spills down to it.
    /// </summary>
    internal static void AddToReserve(ThrumbroodDB db, double kg, ThrumbroodSettings settings)
    {
        db.SpawnReserve_kg = Math.Min(ReserveCap_kg(db, settings), db.SpawnReserve_kg + Math.Max(0, kg));
    }

    /// <summary>Well-known power and drive organ ids (item 72).</summary>
    public const string SolarSkin = "solar-skin";
    public const string SolarWings = "solar-fins";
    public const string IonDrive = "ion-drive";
    public const string PlasmaDrive = "plasma-drive";

    /// <summary>The organs grown from what the creatures ate (slice D).</summary>
    public const string JumpOrgan = "jump-organ";
    public const string ReactorOrgan = "reactor-organ";

    /// <summary>
    /// Dry mass = the body's structural supports plus the living organs (the carapace, the body's armour, is one of them), so nothing
    /// counts twice; before the first growth step the design's own mass. Volume from the body density. The total mass adds what
    /// the stores hold (item 18, 1 Jan 2027: before this the new blob's total was the dry mass alone, so the drive's Δv was worked
    /// out as if the biomass weighed nothing, and came out NaN once the stores outweighed the body).
    /// </summary>
    internal static void UpdateMass(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings)
    {
        var body = ThrumbroodBody.BodyOf(creature);
        double mass = (body != null ? body.SupportMassKg : (creature.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.MassPerUnit) + db.OrganMass_kg;
        var massVolume = MassVolumeDB.NewFromMassAndVolume(mass, mass / settings.Density_kgm3);
        creature.SetDataBlob(massVolume);
        if (creature.TryGetDataBlob<CargoStorageDB>(out var cargo))
            massVolume.UpdateMassTotal(cargo);
    }
}

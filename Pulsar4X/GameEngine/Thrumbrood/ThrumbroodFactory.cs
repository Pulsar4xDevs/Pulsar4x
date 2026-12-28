using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Ships;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// Makes the Thrumbrood faction, its larvae and its queens (docs/plans/thrumbrood.md). A scenario start seeds them through
/// <see cref="ThrumbroodStart"/>.
/// </summary>
public static class ThrumbroodFactory
{
    /// <summary>
    /// A basic NPC faction (no player, no funds) with <see cref="ThrumbroodFactionDB"/> and the larva design: no
    /// components, the settings' armour.
    /// </summary>
    public static Entity CreateFaction(Game game, ThrumbroodSettings? settings = null)
    {
        settings ??= new ThrumbroodSettings();
        var faction = FactionFactory.CreateBasicFaction(game, settings.FactionName, settings.Abbreviation, 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock(settings.ArmorId);
        var armor = info.Data.Armor[settings.ArmorId];
        info.Data.Unlock(armor.ResourceID); // the design looks up the armour's material for its mass
        info.Data.Unlock(settings.ChitinId); // what the organs are made of, for cargo and reloads
        info.Data.Unlock(settings.TissueId);
        info.Data.Unlock(settings.BiomassId); // what the stores hold and the drive burns
        var larva = new ShipDesign(info, settings.LarvaDesignName, new List<(ComponentDesign design, int count)>(),
            (armor, settings.ArmorThickness));
        larva.Initialise(info);
        faction.SetDataBlob(new ThrumbroodFactionDB { Settings = settings, LarvaDesignId = larva.UniqueID });
        return faction;
    }

    /// <summary>The faction blob of a creature's owner.</summary>
    public static ThrumbroodFactionDB FactionDBOf(Entity creature)
        => creature.Manager!.Game.Factions[creature.FactionOwnerID].TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB) ? thrumbroodFactionDB : throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));

    /// <summary>
    /// A stage-1 larva in a circular orbit around <paramref name="parentBody"/>. Its stage-1 evolution trigger fires
    /// at birth.
    /// </summary>
    public static Entity SpawnLarva(Entity faction, Entity parentBody)
    {
        if (!faction.TryGetDataBlob<ThrumbroodFactionDB>(out var factionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var design = factionInfoDB.ShipDesigns[factionDB.LarvaDesignId];
        var system = parentBody.Manager!;
        string place = (system as StarSystem)?.NameDB?.DefaultName ?? system.ManagerID;
        int born = factionDB.NextBorn(system.ManagerID);
        var larva = ShipFactory.CreateShip(design, faction, parentBody, $"{factionDB.Settings.LarvaDesignName} {place}-{born}");
        var db = new ThrumbroodDB { LastStepAt = larva.StarSysDateTime };
        larva.SetDataBlob(db);
        ThrumbroodGrowth.FireTrigger(factionDB, db, 1);
        ThrumbroodOrgans.Sync(larva, db, factionDB.Settings);
        ThrumbroodBody.Step(larva, db, factionDB.Settings); // its own body, from birth
        return larva;
    }

    /// <summary>Grows the creature to the start of the last stage, firing every trigger on the way (a queen is always full size).</summary>
    public static void GrowToFullSize(Entity creature)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        var settings = FactionDBOf(creature).Settings;
        double need = settings.StageThresholds_kg[settings.StageCount - 1] - db.GrowthMass_kg;
        if (need > 0)
            ThrumbroodGrowth.Grow(creature, need);
    }

    /// <summary>
    /// A new queen around <paramref name="parentBody"/>, grown to the last stage first (Q15). Refused (an exception) when the faction already has a queen in
    /// that system.
    /// </summary>
    public static Entity SeedQueen(Entity faction, Entity parentBody)
    {
        if (QueenIn(parentBody.Manager!, faction.Id) != null)
            throw new InvalidOperationException("This system already has a Thrumbrood queen.");
        var queen = SpawnLarva(faction, parentBody);
        GrowToFullSize(queen); // Q15: a placed queen is full size, every trigger fired
        TryMakeQueen(queen, queen.StarSysDateTime);
        return queen;
    }

    /// <summary>The faction's living queen in this system, or null. A destroyed one stays in the manager until the step ends, so IsValid is checked.</summary>
    public static Entity? QueenIn(EntityManager system, int factionId)
        => system.GetAllEntitiesWithDataBlob<ThrumbroodDB>()
            .Where(e => e.IsValid && e.FactionOwnerID == factionId && (e.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).IsQueen)
            .OrderBy(e => e.Id)
            .FirstOrDefault();

    /// <summary>
    /// Crowns the creature, unless its faction already has a queen in this system. A queen never jumps, so any jump
    /// drive ability goes. Her first spawn is one interval away.
    /// </summary>
    public static bool TryMakeQueen(Entity creature, DateTime at)
    {
        if (!creature.TryGetDataBlob<ThrumbroodDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
        if (db.IsQueen)
            return true;
        if (QueenIn(creature.Manager!, creature.FactionOwnerID) != null)
            return false;
        var settings = FactionDBOf(creature).Settings;
        db.IsQueen = true;
        db.QueenGrowthStartedAt = null;
        db.LastStepAt = at;
        db.NextSpawnAt = at + TimeSpan.FromDays(settings.SpawnInterval_days);
        // A jump organ (slice D) goes with the ability: she never jumps.
        var jumpOrgan = db.Organs.FirstOrDefault(o => o.Id == ThrumbroodGrowth.JumpOrgan);
        if (jumpOrgan != null)
        {
            if (ThrumbroodOrgans.ComponentOf(creature, jumpOrgan) is { } part)
                creature.RemoveComponent(part);
            db.Organs.Remove(jumpOrgan);
        }
        if (creature.HasDataBlob<JumpDriveAbilityDB>())
            creature.RemoveDataBlob<JumpDriveAbilityDB>();
        return true;
    }
}

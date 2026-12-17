using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Thrumbrood;

/// <summary>One organ of a creature: its id from <see cref="ThrumbroodSettings.EvolutionOrgans"/> and its mass.</summary>
public class ThrumbroodOrgan
{
    public string Id = "";
    public double Mass_kg;

    /// <summary>
    /// The <see cref="Pulsar4X.Components.ComponentInstance.UniqueID"/> of the organ's component on the creature (slice 2).
    /// Empty until it is installed; a slice-1 save has none, and the next pass installs it.
    /// </summary>
    public string ComponentId = "";

    /// <summary>
    /// The organ was shot off (its component is gone). It stays lost: it is never reinstalled, fed or counted in the living
    /// mass. <see cref="Mass_kg"/> keeps the mass it had, which the kill rule and regrowth read.
    /// </summary>
    public bool Lost;

    [JsonConstructor]
    public ThrumbroodOrgan() { }

    public ThrumbroodOrgan(string id, double mass_kg, string componentId = "", bool lost = false)
    {
        Id = id;
        Mass_kg = mass_kg;
        ComponentId = componentId;
        Lost = lost;
    }
}

/// <summary>
/// A Thrumbrood creature (a ship of the Thrumbrood faction): its stage, growth, organs and, for a queen, her spawning
/// state. See docs/plans/thrumbrood.md.
/// </summary>
public class ThrumbroodDB : BaseDataBlob
{
    /// <summary>1 to the number of stages.</summary>
    public int Stage = 1;

    /// <summary>Everything the creature has grown by, kg. The stage follows from it.</summary>
    public double GrowthMass_kg;

    /// <summary>Stages whose evolution trigger has fired. Each fires once.</summary>
    public List<int> TriggersFired = new();

    public List<ThrumbroodOrgan> Organs = new();

    public bool IsQueen;

    /// <summary>A queen's store for spawning, kg.</summary>
    public double SpawnReserve_kg;

    /// <summary>A queen spawns no sooner than this.</summary>
    public DateTime NextSpawnAt;

    /// <summary>When the processor last ran this creature (the queen's reserve accrues from here).</summary>
    public DateTime LastStepAt;

    /// <summary>Set on the creature that is growing into a queen in a system with none.</summary>
    public DateTime? QueenGrowthStartedAt;

    /// <summary>Mass of the living organs (not <see cref="ThrumbroodOrgan.Lost"/>), kg.</summary>
    [JsonIgnore]
    public double OrganMass_kg => Organs.Where(o => !o.Lost).Sum(o => o.Mass_kg);

    /// <summary>Mass of the lost organs as they were when lost, kg.</summary>
    [JsonIgnore]
    public double LostOrganMass_kg => Organs.Where(o => o.Lost).Sum(o => o.Mass_kg);

    /// <summary>Mass of every organ, living or lost, kg.</summary>
    [JsonIgnore]
    public double RecordedOrganMass_kg => Organs.Sum(o => o.Mass_kg);

    [JsonConstructor]
    public ThrumbroodDB() { }

    public ThrumbroodDB(ThrumbroodDB db)
    {
        Stage = db.Stage;
        GrowthMass_kg = db.GrowthMass_kg;
        TriggersFired = new List<int>(db.TriggersFired);
        Organs = db.Organs.Select(o => new ThrumbroodOrgan(o.Id, o.Mass_kg, o.ComponentId, o.Lost)).ToList();
        IsQueen = db.IsQueen;
        SpawnReserve_kg = db.SpawnReserve_kg;
        NextSpawnAt = db.NextSpawnAt;
        LastStepAt = db.LastStepAt;
        QueenGrowthStartedAt = db.QueenGrowthStartedAt;
    }

    public override object Clone()
    {
        return new ThrumbroodDB(this);
    }
}

/// <summary>On the Thrumbrood faction entity: its settings and the design every larva is born from.</summary>
public class ThrumbroodFactionDB : BaseDataBlob
{
    public ThrumbroodSettings Settings = new();

    public string LarvaDesignId = "";

    /// <summary>Larvae born so far; it numbers their names, so the same seed gives the same names.</summary>
    public int Born;

    [JsonConstructor]
    public ThrumbroodFactionDB() { }

    public ThrumbroodFactionDB(ThrumbroodFactionDB db)
    {
        Settings = db.Settings;
        LarvaDesignId = db.LarvaDesignId;
        Born = db.Born;
    }

    public override object Clone()
    {
        return new ThrumbroodFactionDB(this);
    }
}

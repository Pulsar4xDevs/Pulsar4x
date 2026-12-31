using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Thrumbrood;

/// <summary>What a creature is doing (slice E, the daily pass; proposal section 5).</summary>
public enum ThrumbroodMode
{
    /// <summary>Eating rock: at a rock, or going to the best one in reach.</summary>
    Graze,
    /// <summary>After prey the pack can take (it shares the target).</summary>
    Hunt,
    /// <summary>Going to, or eating, a wreck no armed enemy watches.</summary>
    Eat,
    /// <summary>The queen is threatened: back to her, and fight.</summary>
    Guard,
    /// <summary>Hurt or outmassed: back to the queen to heal.</summary>
    Flee,
    /// <summary>No queen: bringing food to the candidate (slice G).</summary>
    FeedCandidate,
    /// <summary>Leaving through a jump point: the system is full or its food is short.</summary>
    Migrate,
}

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

    /// <summary>A lost organ's regrowth so far, kg of organ (slice F); it comes back when this reaches <see cref="Mass_kg"/>.</summary>
    public double Regrown_kg;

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

    /// <summary>The living organ mass at the last growth step (slice B): a meal that grows it by <see cref="ThrumbroodSettings.RelayoutGrowth_pct"/> is a step.</summary>
    public double OrganMassAtLastStep_kg;

    /// <summary>When the creature last bit (slice C): it bites again no sooner than <see cref="ThrumbroodSettings.BiteCycle_s"/> later.</summary>
    public DateTime LastBiteAt;

    /// <summary>Food (kg) set aside for healing while the creature is injured (slice F). Once it is whole, what is left is growth.</summary>
    public double RepairPool_kg;

    /// <summary>Growth steps taken (the body laid out again), for the logs and tests.</summary>
    public int StepsTaken;

    /// <summary>What it is doing (slice E).</summary>
    public ThrumbroodMode Mode = ThrumbroodMode.Graze;

    /// <summary>The entity it is after for its mode (prey, a wreck, a rock, the queen, a jump point), or -1.</summary>
    public int TargetId = -1;

    /// <summary>Why its last move could not be ordered (movement it lacks), or empty.</summary>
    public string MoveNote = "";

    /// <summary>The daily pass that first saw <see cref="MoveNote"/>; the move is tried again <see cref="ThrumbroodSettings.MoveRetry_days"/> later.</summary>
    public DateTime? MoveNoteAt;

    /// <summary>The body a refused move to a body was for (-1: none); a move to another body is tried at once.</summary>
    public int MoveNoteBodyId = -1;

    /// <summary>
    /// Slice G (Q16): in a system with no queen, one of two or more top-stage creatures that can fight. Rival candidates hunt each other
    /// (Q17, ordinary combat) and the winner eats the dead (Q18); then the survivor is the candidate.
    /// </summary>
    public bool RivalCandidate;

    /// <summary>Slice G (Q19): food (kg) a creature feeding the candidate has set aside from its meals, handed to her when it reaches her.</summary>
    public double CarriedFood_kg;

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
        Organs = db.Organs.Select(o => new ThrumbroodOrgan(o.Id, o.Mass_kg, o.ComponentId, o.Lost) { Regrown_kg = o.Regrown_kg }).ToList();
        IsQueen = db.IsQueen;
        SpawnReserve_kg = db.SpawnReserve_kg;
        NextSpawnAt = db.NextSpawnAt;
        LastStepAt = db.LastStepAt;
        QueenGrowthStartedAt = db.QueenGrowthStartedAt;
        OrganMassAtLastStep_kg = db.OrganMassAtLastStep_kg;
        StepsTaken = db.StepsTaken;
        LastBiteAt = db.LastBiteAt;
        RepairPool_kg = db.RepairPool_kg;
        Mode = db.Mode;
        TargetId = db.TargetId;
        MoveNote = db.MoveNote;
        MoveNoteAt = db.MoveNoteAt;
        MoveNoteBodyId = db.MoveNoteBodyId;
        RivalCandidate = db.RivalCandidate;
        CarriedFood_kg = db.CarriedFood_kg;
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

    /// <summary>
    /// Larvae born so far in each system (by system id); it numbers their names ("Thrumbrood Larva Sol-3"), so the same seed gives the
    /// same names. One count per system (thrumbrood.md section 9): systems step on their own threads, and each touches only its own
    /// count, so the names do not depend on the threading.
    /// </summary>
    public Dictionary<string, int> BornIn = new();

    /// <summary>Larvae born so far, in every system.</summary>
    [JsonIgnore]
    public int Born
    {
        get
        {
            lock (BornIn)
                return BornIn.Values.Sum();
        }
    }

    /// <summary>Counts one more larva born in <paramref name="systemId"/> and returns its number there.</summary>
    internal int NextBorn(string systemId)
    {
        lock (BornIn)
        {
            int n = BornIn.GetValueOrDefault(systemId) + 1;
            BornIn[systemId] = n;
            return n;
        }
    }

    /// <summary>
    /// Each living creature's own body design, by creature entity id (slice B, Jon's Q1). A body is never initialised, so it is on no
    /// design list (<see cref="Pulsar4X.Factions.FactionInfoDB.ShipDesigns"/>, IndustryDesigns): nobody can build, refit to or
    /// pick it. It is the creature's <see cref="ShipInfoDB.Design"/>, changed in place at each growth step.
    /// </summary>
    public Dictionary<int, ShipDesign> Bodies = new();

    /// <summary>
    /// Slice D (thrumbrood.md section 6): a creature ate a whole jump drive (a fuelled reactor) and the roll came up. Faction-wide: from
    /// then on a creature's trigger at or above <see cref="ThrumbroodSettings.JumpOrganMinStage"/> (<see cref="ThrumbroodSettings.ReactorOrganMinStage"/>)
    /// also adds a jump organ (a reactor organ).
    /// </summary>
    public bool CanGrowJumpDrive;
    public bool CanGrowReactor;

    /// <summary>
    /// The procedural star (graph id) whose system gets this faction's scenario nest when it is first built (<see cref="ThrumbroodStart"/>);
    /// null once seeded, or when there is none.
    /// </summary>
    public int? NestStar;

    /// <summary>Stage-1 larvae seeded beside the nest's queen.</summary>
    public int NestLarvae;

    [JsonConstructor]
    public ThrumbroodFactionDB() { }

    public ThrumbroodFactionDB(ThrumbroodFactionDB db)
    {
        Settings = db.Settings;
        LarvaDesignId = db.LarvaDesignId;
        BornIn = new Dictionary<string, int>(db.BornIn);
        Bodies = new Dictionary<int, ShipDesign>(db.Bodies);
        NestStar = db.NestStar;
        NestLarvae = db.NestLarvae;
        CanGrowJumpDrive = db.CanGrowJumpDrive;
        CanGrowReactor = db.CanGrowReactor;
    }

    public override object Clone()
    {
        return new ThrumbroodFactionDB(this);
    }

    /// <summary>
    /// After a load (<see cref="Game"/>'s after-load steps), points each body back at the faction, as <see cref="FactionInfoDB"/> does
    /// for its listed designs, so the body finds its support material and lays out as before.
    /// </summary>
    internal void LinkBodies()
    {
        if (OwningEntity == null || !OwningEntity.TryGetDataBlob<FactionInfoDB>(out var info))
            return;
        foreach (var body in Bodies.Values)
            body.LayoutFaction ??= info;
    }
}

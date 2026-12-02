using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Industry;

/// <summary>
/// A warehouse market-minimum the NPC asked for so a construction assemble can run, recorded so it can
/// be lowered again through the same <c>SetStockRange</c> command once the site no longer needs the input.
/// </summary>
public class ConstructionMaterialHold
{
    public long Units { get; set; }
    public long? PreviousMarketMin { get; set; }
    public long? AppliedMarketMin { get; set; }

    /// <summary>Set during this month's build step when the planner still wants the input. Not saved.</summary>
    [JsonIgnore]
    public bool Touched { get; set; }

    /// <summary>True once a construction job on this site needed the input, so the hold can be cleared when that job finishes.</summary>
    public bool SeenInQueue { get; set; }

    public ConstructionMaterialHold Clone()
        => new() { Units = Units, PreviousMarketMin = PreviousMarketMin, AppliedMarketMin = AppliedMarketMin, SeenInQueue = SeenInQueue };
}

public class LocalConstructionDB : BaseDataBlob
{
    /// <summary>
    /// Installation points per day from mounted ConstructionAtb components.
    /// </summary>
    public long PointsPerDay { get; set; }

    /// <summary>
    /// Ship-refit points per day. Spent only on refit jobs (normal jobs on a shipyard line), never on installation work.
    /// </summary>
    public long RefitPointsPerDay { get; set; }

    /// <summary>
    /// Queue of construction jobs to be processed in FIFO order.
    /// </summary>
    public Queue<LocalConstructionJob> BuildQueue { get; set; } = new Queue<LocalConstructionJob>();

    /// <summary>
    /// Construction-input holds this site placed (cargo id → hold). Used to raise or clear the player's
    /// stock-range command when the queue no longer needs the input.
    /// </summary>
    public Dictionary<string, ConstructionMaterialHold> MaterialHolds { get; set; } = new();

    public LocalConstructionDB()
    {
    }

    public LocalConstructionDB(LocalConstructionDB other)
    {
        PointsPerDay = other.PointsPerDay;
        RefitPointsPerDay = other.RefitPointsPerDay;
        BuildQueue = new Queue<LocalConstructionJob>(other.BuildQueue);
        MaterialHolds = other.MaterialHolds.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), System.StringComparer.Ordinal);
    }

    public override object Clone()
    {
        return new LocalConstructionDB(this);
    }
}

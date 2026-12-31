using System;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Salvage;

/// <summary>A ship's salvage job: the wreck it strips with its salvage modules, daily (<see cref="SalvageOps.Work"/>).</summary>
public class SalvageJobDB : BaseDataBlob
{
    [JsonProperty] public int WreckId { get; set; }

    /// <summary>ADA-354: <see cref="WreckId"/> is a body whose precursor ruins the ship digs out (<see cref="Artefacts.Work"/>).</summary>
    [JsonProperty] public bool Artefact { get; set; }

    /// <summary>Cutting done towards the next part, kg: a part heavier than a day's rate takes several days.</summary>
    [JsonProperty] public double CarryKg { get; set; }

    /// <summary>Why the job is not working now (out of range, hold full); empty while it works.</summary>
    [JsonProperty] public string WaitReason { get; set; } = "";

    [JsonConstructor]
    public SalvageJobDB() { }

    public SalvageJobDB(SalvageJobDB other)
    {
        WreckId = other.WreckId;
        Artefact = other.Artefact;
        CarryKg = other.CarryKg;
        WaitReason = other.WaitReason;
    }

    public override object Clone() => new SalvageJobDB(this);
}

/// <summary>Runs every ship's salvage job once a day (<see cref="SalvageOps.Work"/>).</summary>
public class SalvageProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromDays(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromHours(6);
    public Type GetParameterType { get; } = typeof(SalvageJobDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && entity.HasDataBlob<SalvageJobDB>())
            SalvageOps.Work(entity, RunFrequency.TotalDays);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var ships = manager.GetAllEntitiesWithDataBlob<SalvageJobDB>().ToList();
        foreach (var ship in ships)
            ProcessEntity(ship, deltaSeconds);
        return ships.Count;
    }
}

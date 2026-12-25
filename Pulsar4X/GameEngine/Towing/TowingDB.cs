using System;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Towing;

/// <summary>On a ship that has another hull in tow (<see cref="Tow"/>).</summary>
public class TowingDB : BaseDataBlob
{
    [JsonProperty] public int TowedId { get; private set; }

    [JsonConstructor]
    private TowingDB() { }

    public TowingDB(int towedId)
    {
        TowedId = towedId;
    }

    public override object Clone() => new TowingDB(TowedId);
}

/// <summary>On a hull in tow: its position hangs off its tug's, and it takes no move orders (<see cref="Tow"/>).</summary>
public class TowedDB : BaseDataBlob
{
    [JsonProperty] public int TugId { get; private set; }

    [JsonConstructor]
    private TowedDB() { }

    public TowedDB(int tugId)
    {
        TugId = tugId;
    }

    public override object Clone() => new TowedDB(TugId);
}

/// <summary>
/// Keeps each tow honest: the tug's mass follows what it tows (cargo loaded, a wreck stripped), and the tow parts when the tug's
/// working rigs no longer hold it (<see cref="Tow.Check"/>). The towed hull's position needs no work here: it hangs off the tug's.
/// </summary>
public class TowProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromMinutes(5);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromMinutes(2);
    public Type GetParameterType { get; } = typeof(TowingDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && entity.HasDataBlob<TowingDB>())
            Tow.Check(entity, entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds));
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var tugs = manager.GetAllEntitiesWithDataBlob<TowingDB>().ToList();
        foreach (var tug in tugs)
            ProcessEntity(tug, deltaSeconds);
        return tugs.Count;
    }
}

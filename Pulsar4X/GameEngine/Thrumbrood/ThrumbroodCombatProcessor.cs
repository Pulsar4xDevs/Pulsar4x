using System;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The combat pass (slice E, proposal section 5, modelled on the colony defences): every
/// <see cref="ThrumbroodSettings.CombatPassFrequency"/>, each creature in a fight (<see cref="ThrumbroodCombatDB"/>) keeps or picks its
/// target, fires, bites and closes (<see cref="ThrumbroodAI.Fight"/>). It runs only while some creature in the system is in a fight:
/// with none, the pass counts nothing and the scheduler stops it until a fight starts again. Like the other combat passes it keeps its
/// cadence in a background system (<see cref="IFullRateHotloopProcessor"/>), so a bite cycle is the same out of view.
/// </summary>
public class ThrumbroodCombatProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency => ThrumbroodSettings.CombatPassFrequency;

    public TimeSpan FirstRunOffset => ThrumbroodSettings.CombatPassFirstRunOffset;

    public Type GetParameterType => typeof(ThrumbroodCombatDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && entity.HasDataBlob<ThrumbroodCombatDB>() && entity.HasDataBlob<ThrumbroodDB>())
            ThrumbroodAI.Fight(entity);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var fighters = manager.GetAllEntitiesWithDataBlob<ThrumbroodCombatDB>().Where(e => e.IsValid && e.HasDataBlob<ThrumbroodDB>()).OrderBy(e => e.Id).ToList();
        foreach (var creature in fighters)
            if (creature.IsValid && creature.HasDataBlob<ThrumbroodCombatDB>())
                ThrumbroodAI.Fight(creature);
        return manager.GetAllEntitiesWithDataBlob<ThrumbroodCombatDB>().Count(e => e.IsValid);
    }
}

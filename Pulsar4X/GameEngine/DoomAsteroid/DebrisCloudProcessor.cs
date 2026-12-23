using System;
using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Watches debris clouds each hour (the splitting doom asteroid plan, phase 6). At a cloud's passage of its target the target sweeps up
/// its share (<see cref="DebrisCloudDB.EarthShare"/>) as a meteor shower: the mass that falls × ½v², its damage capped at one airburst
/// of a <see cref="Blueprints.AsteroidInteriorBlueprint.ShowerCapDiameterM"/> stony rock at the same speed (<see cref="Shower"/>). The
/// shower is logged (<see cref="EventType.DoomMeteorShower"/>) and does no damage beyond that cap; the cloud is then removed.
/// </summary>
public class DebrisCloudProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromHours(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromMinutes(35);
    public Type GetParameterType { get; } = typeof(DebrisCloudDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (!entity.TryGetDataBlob<DebrisCloudDB>(out var cloud) || cloud.State != DebrisCloudState.Drifting || entity.StarSysDateTime < cloud.PassageDate)
            return;
        Pass(entity);
        entity.Destroy();
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var dbs = manager.GetAllDataBlobsOfType<DebrisCloudDB>();
        foreach (var db in dbs)
            ProcessEntity(db.OwningEntity!, deltaSeconds);
        return dbs.Count;
    }

    /// <summary>
    /// The shower's energy, J: <paramref name="fallenKg"/> × ½v², capped at one airburst of a <paramref name="capDiameterM"/> rock of
    /// <paramref name="capDensityKgM3"/> at the same speed.
    /// </summary>
    public static double Shower(double fallenKg, double speedMs, double capDiameterM, double capDensityKgM3)
    {
        double cap = 0.5 * (Math.PI / 6 * capDiameterM * capDiameterM * capDiameterM * capDensityKgM3) * speedMs * speedMs;
        return Math.Min(0.5 * fallenKg * speedMs * speedMs, cap);
    }

    /// <summary>The cloud passes its target now: works out the share that falls and the capped shower, marks it passed and logs it.</summary>
    public static void Pass(Entity entity)
    {
        if (!entity.TryGetDataBlob<DebrisCloudDB>(out var cloud)) throw new KeyNotFoundException(nameof(DebrisCloudDB));
        var s = AsteroidInteriorGenerator.Settings(entity.Manager?.Game);
        double share = cloud.EarthShare;
        cloud.FallenMassKg = share * cloud.TotalMassKg;
        cloud.ShowerEnergyJ = Shower(cloud.FallenMassKg, cloud.ImpactSpeedMs, s.ShowerCapDiameterM, s.ShowerCapDensityKgM3);
        cloud.State = DebrisCloudState.Passed;
        double widthKm = 2 * cloud.RadiusAt(cloud.PassageDate) / 1000;
        string text = cloud.FallenMassKg > 0
            ? FormattableString.Invariant(
                $"{entity.GetDefaultName()} passed {cloud.TargetName}: {share:P1} of it, about {cloud.FallenMassKg / 1000:N0} t, fell as a meteor shower (the cloud was {widthKm:N0} km wide); {cloud.ShowerEnergyJ / 4.184e12:N2} kt, no worse than one {s.ShowerCapDiameterM:0} m airburst")
            : FormattableString.Invariant($"{entity.GetDefaultName()} passed {cloud.TargetName} without touching it (the cloud was {widthKm:N0} km wide)");
        entity.Manager!.Game.Events.Publish(Event.Create(EventType.DoomMeteorShower, entity.StarSysDateTime, text, null, entity.Manager.ManagerID, entity.Id));
    }
}

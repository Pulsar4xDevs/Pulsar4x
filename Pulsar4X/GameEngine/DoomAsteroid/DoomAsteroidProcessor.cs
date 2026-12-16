using System;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Watches doom asteroids each hour: factions that can now see an inbound one are told (<see cref="DoomAsteroidComms"/>), and
/// one that has reached its impact date, or come within its target's radius, hits (<see cref="Impact"/>). A deflected or
/// shattered one passes by.
/// </summary>
public class DoomAsteroidProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromHours(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromMinutes(30);
    public Type GetParameterType { get; } = typeof(DoomsdayAsteroidDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (!entity.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom) || !doom.IsThreat)
            return;
        var now = entity.StarSysDateTime;
        DoomAsteroidComms.CheckDetection(entity, doom, now);
        DoomAsteroidComms.CheckCountdown(entity, doom, now);
        if (now >= doom.PredictedImpactDate || WithinTarget(entity, doom))
            Impact(entity);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var dbs = manager.GetAllDataBlobsOfType<DoomsdayAsteroidDB>();
        foreach (var db in dbs)
            ProcessEntity(db.OwningEntity!, deltaSeconds);
        return dbs.Count;
    }

    static bool WithinTarget(Entity asteroid, DoomsdayAsteroidDB doom)
    {
        if (!asteroid.Manager.TryGetEntityById(doom.TargetBodyId, out var target) || !target.TryGetDataBlob<MassVolumeDB>(out var mv))
            return false;
        return MoveMath.GetDistanceBetween(asteroid, target) <= mv.RadiusInM + doom.RadiusM;
    }

    /// <summary>
    /// The asteroid hits its target now, whatever its date (also the dev trigger). Marks it <see cref="DoomAsteroidState.Impacted"/>,
    /// strikes every colony on the target and applies the global effects
    /// (<see cref="DoomAsteroidStrike"/>), resolves the Earth impact slice (<see cref="EarthImpactSlice"/>) with a Hit Replay that carries
    /// the strike's cinematic, and publishes <see cref="EventType.DoomAsteroidImpact"/>.
    /// False when the asteroid was not a threat.
    /// </summary>
    public static bool Impact(Entity asteroid)
    {
        var doom = asteroid.GetDataBlob<DoomsdayAsteroidDB>();
        if (!doom.IsThreat)
            return false;
        doom.State = DoomAsteroidState.Impacted;
        var game = asteroid.Manager.Game;
        var at = asteroid.StarSysDateTime;
        // The strike first, so the slice's Hit Replay carries its cinematic; neither depends on the other.
        var strike = DoomAsteroidStrike.Run(asteroid);
        // The slice's sea is the target's generated surface at the impact point (the strike's), when there is one.
        double ocean = strike != null && asteroid.Manager.TryGetEntityById(doom.TargetBodyId, out var target)
            ? EarthImpactSlice.OceanAt(Pulsar4X.Colonies.Impact.ColonyImpact.SurfaceOf(target), strike.ImpactUp)
            : EarthImpactSlice.OceanRealM;
        var outcome = EarthImpactSlice.Resolve(game.Damage, game.StartingGameData, doom, doom.TargetBodyId, doom.TargetName, at, capture: true,
            unchecked((ulong)asteroid.Manager.RNG.NextInt64()), cinematic: strike?.Cinematic, oceanRealM: ocean);
        double energyMt = 0.5 * doom.MassKg * doom.ImpactSpeedMs * doom.ImpactSpeedMs / 4.184e15;
        // The briefed factions get the event too, so a faction log that halts on it (the player's, in the client) stops the clock.
        var briefed = DoomAsteroidComms.Outcome(asteroid, null, at);
        game.Events.Publish(Event.Create(EventType.DoomAsteroidImpact, at,
            $"{asteroid.GetDefaultName()} hit {doom.TargetName} at {doom.ImpactSpeedMs / 1000:N1} km/s: about {energyMt:N0} megatons "
            + $"(impact replay #{outcome.ReplaySequence})"
            + (strike == null ? "" : $". {strike.KilledDirect:N0} killed outright and {strike.KilledFamine:N0} by the impact winter; "
                + $"{strike.SurvivorShare:P1} of {doom.TargetName}'s {strike.PeopleBefore:N0} people survive"), null, asteroid.Manager.ManagerID, asteroid.Id, briefed));
        return true;
    }
}

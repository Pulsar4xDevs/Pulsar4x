using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Watches doom asteroids each hour: factions that can now see an inbound one are told (<see cref="DoomAsteroidComms"/>), an NPC colony
/// whose sensors saw it makes it public a few days later, an NPC belt miner that sights one on its confirming pass makes it public (as a fallback late in a campaign, an NPC comes across it), the factions that know keep it on their maps, and
/// one that has reached its impact date, or come within its target's radius, hits (<see cref="Impact"/>). A deflected one passes
/// by. The pieces of a split rock (<see cref="DoomFragmentDB"/>) are processed the same way, each with its own impact date; one that
/// missed is removed <see cref="Blueprints.AsteroidInteriorBlueprint.MissedPieceRemovalYears"/> after its closest approach, one that
/// hit an hour after.
/// </summary>
public class DoomAsteroidProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromHours(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromMinutes(30);
    public Type GetParameterType { get; } = typeof(DoomsdayAsteroidDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (!entity.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom))
            return;
        var now = entity.StarSysDateTime;
        // A piece that missed (or hit) is removed a while later (the splitting doom asteroid plan, phase 8).
        if (entity.TryGetDataBlob<DoomFragmentDB>(out var piece))
        {
            if (!doom.IsThreat && now >= piece.RemoveAfter)
            {
                entity.Destroy();
                return;
            }
        }
        if (!doom.IsThreat)
            return;
        // The pieces of a split rock inherit who knows about it; they do not raise their own alerts.
        if (piece == null)
        {
            DoomAsteroidComms.CheckDetection(entity, doom, now);
            DoomAsteroidComms.CheckNpcSighting(entity, doom, now);
            DoomAsteroidComms.CheckBeltSighting(entity, doom, now);
            DoomAsteroidComms.CheckLateDiscovery(entity, doom, now);
            DoomAsteroidComms.CheckCountdown(entity, doom, now);
        }
        DoomAsteroidComms.KeepTracked(entity, doom, now);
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
    /// (<see cref="DoomAsteroidStrike"/>), keeps a Hit Replay with the strike's cinematic and the cut through its crater
    /// (<see cref="EarthImpactSlice"/>), and publishes <see cref="EventType.DoomAsteroidImpact"/>.
    /// False when the asteroid was not a threat.
    /// </summary>
    public static bool Impact(Entity asteroid)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        if (!doom.IsThreat)
            return false;
        doom.State = DoomAsteroidState.Impacted;
        var game = asteroid.Manager.Game;
        var at = asteroid.StarSysDateTime;
        // A piece is removed on the next hourly run after it hits.
        if (asteroid.TryGetDataBlob<DoomFragmentDB>(out var piece))
            piece.RemoveAfter = at;
        // The strike first: its cinematic carries the cut through the crater (EarthImpactSlice), which the replay shows.
        var strike = DoomAsteroidStrike.Run(asteroid);
        long replay = EarthImpactSlice.Record(game.Damage, doom, doom.TargetBodyId, doom.TargetName, at, strike?.Cinematic);
        double energyMt = 0.5 * doom.MassKg * doom.ImpactSpeedMs * doom.ImpactSpeedMs / 4.184e15;
        // The briefed factions get the event too, so a faction log that halts on it (the player's, in the client) stops the clock.
        var briefed = DoomAsteroidComms.Outcome(asteroid, null, at);
        game.Events.Publish(Event.Create(EventType.DoomAsteroidImpact, at,
            $"{asteroid.GetDefaultName()} hit {doom.TargetName} at {doom.ImpactSpeedMs / 1000:N1} km/s: about {energyMt:N0} megatons "
            + $"(impact replay #{replay})"
            + (strike == null ? "" : $". {strike.KilledDirect:N0} killed outright and {strike.KilledFamine:N0} by the impact winter; "
                + $"{strike.SurvivorShare:P1} of {doom.TargetName}'s {strike.PeopleBefore:N0} people survive"), null, asteroid.Manager.ManagerID, asteroid.Id, briefed));
        return true;
    }
}

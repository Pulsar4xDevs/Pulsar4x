using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Weapon hits on a doom asteroid. The hits are resolved through <see cref="DamageService.ResolveBody"/> (SandSim when it
/// is the selected engine) on the asteroid's impact-site scene (<see cref="AsteroidSceneBuilder"/>), which gives the crater
/// and the Hit Replay. The whole rock then takes three things from the result:
/// <list type="bullet">
/// <item>mass: what the engine carved out of the site (slot mass × health lost) leaves the rock;</item>
/// <item>integrity: the energy the rock absorbed counts against Q*D × mass (<see cref="DoomsdayAsteroidDB.Integrity"/>); at 0 it is shattered;</item>
/// <item>deflection: the slugs' momentum, enhanced by the ejecta thrown back (<see cref="MomentumEnhancement"/>), plus the
/// ejecta push of a blast, change its speed; enough of it, early enough, makes it miss (<see cref="PredictedMissDistanceM"/>).</item>
/// </list>
/// </summary>
public static class DoomAsteroidDamage
{
    /// <summary>Momentum enhancement β of a kinetic impact (DART on Dimorphos measured about 3.6).</summary>
    public const double MomentumEnhancement = 3.6;

    /// <summary>Share of absorbed energy that leaves as ejecta kinetic energy, for the ejecta push.</summary>
    public const double EjectaEnergyFraction = 0.1;

    /// <summary>
    /// A speed change along the track grows into a miss of about 3 Δv t by impact (the along-track drift of a changed
    /// period; e.g. Ahrens &amp; Harris 1992). A miss needs <see cref="MissRadiusFactor"/> target radii.
    /// </summary>
    public const double AlongTrackFactor = 3;

    /// <summary>Target radii a miss needs, gravitational focusing included.</summary>
    public const double MissRadiusFactor = 1.5;

    /// <summary>
    /// Resolves <paramref name="events"/> (ship frame of the asteroid, as weapons build them) on <paramref name="asteroid"/>
    /// and updates its <see cref="DoomsdayAsteroidDB"/>. <see cref="DamageApplication.ShipDestroyed"/> is true when it shattered.
    /// A rock that already hit or shattered takes nothing.
    /// </summary>
    public static DamageApplication Apply(Entity asteroid, IReadOnlyList<DamageEvent> events, Entity? attacker = null, string? source = null)
    {
        var doom = asteroid.GetDataBlob<DoomsdayAsteroidDB>();
        if (events.Count == 0 || doom.State is DoomAsteroidState.Shattered or DoomAsteroidState.Impacted)
            return new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, doom.State == DoomAsteroidState.Shattered);

        var game = asteroid.Manager.Game;
        var scene = AsteroidSceneBuilder.Build(game.StartingGameData);
        var siteEvents = events.Select(AsteroidSceneBuilder.ToSiteFrame).ToList();
        bool capture = game.Damage.ShouldCaptureReplay(asteroid) || (attacker != null && attacker.IsValid && game.Damage.ShouldCaptureReplay(attacker));
        string name = asteroid.GetDefaultName();
        string what = source ?? "weapons";
        string? from = attacker != null && attacker.IsValid ? attacker.GetDefaultName() : null;
        var saved = doom.EngineBlob == null
            ? null
            : new ShipDamageState(doom.BlobEngineId, doom.BlobEngineVersion, doom.BlobSceneHash, doom.BlobEngineId, doom.SceneHealth, doom.EngineBlob, doom.BlobSchema);

        var outcome = game.Damage.ResolveBody(new BodyDamageRequest(scene, new Dictionary<string, float>(doom.SceneHealth), saved, siteEvents,
            unchecked((ulong)asteroid.Manager.RNG.NextInt64()), asteroid.StarSysDateTime, asteroid.Id, name, asteroid.FactionOwnerID, capture,
            from == null ? $"Hit by {what}" : $"Hit by {what} from {from}", AsteroidSceneBuilder.SlotName));

        var stateBefore = doom.State;
        bool coreBefore = doom.AlienCoreDestroyed;
        var applied = ApplyResult(doom, scene, events, siteEvents, outcome, asteroid.StarSysDateTime);
        Announce(asteroid, doom, attacker, stateBefore, coreBefore);
        return applied;
    }

    /// <summary>
    /// Takes <paramref name="outcome"/> into <paramref name="doom"/>: the site's health and engine blob, the mass carved out,
    /// the energy absorbed, the speed change, and the new state. Touches no entity. <paramref name="events"/> are the hits as
    /// fired (their whole energy and momentum count against the rock); <paramref name="siteEvents"/> are what the engine was
    /// given (turned onto the face and capped, <see cref="AsteroidSceneBuilder.ToSiteFrame"/>), whose result only says how much
    /// of the energy the rock kept.
    /// </summary>
    public static DamageApplication ApplyResult(DoomsdayAsteroidDB doom, ShipScene scene, IReadOnlyList<DamageEvent> events,
        IReadOnlyList<DamageEvent> siteEvents, BodyDamageOutcome outcome, DateTime at)
    {
        var result = outcome.Result;
        var slotMass = scene.Slices.SelectMany(s => s.Blocks).GroupBy(b => b.SlotId).ToDictionary(g => g.Key, g => g.Sum(b => b.MassKg));

        double excavatedKg = 0;
        int damaged = 0, destroyed = 0;
        foreach (var c in result.Components)
        {
            float before = doom.SceneHealth.TryGetValue(c.SlotId, out float h) ? h : 1f;
            float after = c.Destroyed ? 0f : Math.Clamp(c.NewHealth, 0f, 1f);
            if (after >= before)
                continue;
            damaged++;
            if (after <= 0f)
                destroyed++;
            excavatedKg += (slotMass.TryGetValue(c.SlotId, out double m) ? m : 0) * (before - after);
            doom.SceneHealth[c.SlotId] = after;
            if (c.SlotId == AsteroidSceneBuilder.AlienCoreSlot && after <= 0f)
                doom.AlienCoreDestroyed = true;
        }

        if (outcome.State?.EngineBlob is { } blob)
        {
            doom.BlobEngineId = outcome.State.EngineId;
            doom.BlobEngineVersion = outcome.State.EngineVersion;
            doom.BlobSceneHash = outcome.State.SceneHash;
            doom.EngineBlob = blob;
            doom.BlobSchema = outcome.State.BlobSchema;
        }
        else
        {
            doom.EngineBlob = null;
        }

        if (result.Status is DamageStatus.Completed or DamageStatus.Partial)
        {
            double incoming = events.Sum(e => e.IncomingEnergyJ);
            double siteIncoming = siteEvents.Sum(e => e.IncomingEnergyJ);
            double kept = result.Energy is { } en && siteIncoming > 0
                ? Math.Clamp((en.DeliveredJ - en.ReflectedJ - en.EscapedJ) / siteIncoming, 0, 1)
                : 1;
            double absorbed = incoming * kept;
            double slugMomentum = events.OfType<KineticHit>().Sum(k => k.MassKg * k.RelativeVelocityMs.Length);
            double momentum = slugMomentum * MomentumEnhancement + Math.Sqrt(2 * EjectaEnergyFraction * absorbed * excavatedKg);

            doom.MassKg = Math.Max(0, doom.MassKg - excavatedKg);
            doom.DeliveredEnergyJ += absorbed;
            if (doom.MassKg > 0)
                doom.DeflectionDeltaVMs += momentum / doom.MassKg;
            doom.HitCount++;
            UpdateState(doom, at);
        }

        return new DamageApplication(result, damaged, 0, destroyed, doom.State == DoomAsteroidState.Shattered);
    }

    /// <summary>How far the rock now passes from the target's centre, m: 3 Δv × the time left (0 at or after impact).</summary>
    public static double PredictedMissDistanceM(DoomsdayAsteroidDB doom, DateTime at)
    {
        double secondsLeft = Math.Max(0, (doom.PredictedImpactDate - at).TotalSeconds);
        return AlongTrackFactor * doom.DeflectionDeltaVMs * secondsLeft;
    }

    /// <summary>Shattered at no integrity, else deflected once the predicted miss clears the target.</summary>
    static void UpdateState(DoomsdayAsteroidDB doom, DateTime at)
    {
        if (doom.State is DoomAsteroidState.Shattered or DoomAsteroidState.Impacted)
            return;
        if (doom.Integrity <= DoomsdayAsteroidDB.ShatterIntegrity)
        {
            doom.State = DoomAsteroidState.Shattered;
            return;
        }
        double needM = MissRadiusFactor * TargetRadiusM(doom);
        if (doom.State == DoomAsteroidState.Inbound && needM > 0 && PredictedMissDistanceM(doom, at) >= needM)
            doom.State = DoomAsteroidState.Deflected;
    }

    static double TargetRadiusM(DoomsdayAsteroidDB doom)
    {
        var owner = doom.OwningEntity;
        if (owner != null && owner.IsValid && owner.Manager.TryGetEntityById(doom.TargetBodyId, out var target)
            && target.TryGetDataBlob<MassVolumeDB>(out var mv) && mv.RadiusInM > 0)
            return mv.RadiusInM;
        return 6.371e6;
    }

    /// <summary>Tells the game log what this batch changed: the alien core gone, the rock shattered or deflected.</summary>
    static void Announce(Entity asteroid, DoomsdayAsteroidDB doom, Entity? attacker, DoomAsteroidState stateBefore, bool coreBefore)
    {
        int? faction = attacker != null && attacker.IsValid ? attacker.FactionOwnerID : null;
        var at = asteroid.StarSysDateTime;
        string name = asteroid.GetDefaultName();
        string system = asteroid.Manager.ManagerID;
        var events = asteroid.Manager.Game.Events;
        if (doom.AlienCoreDestroyed && !coreBefore)
            events.Publish(Event.Create(EventType.AlienTechDiscovered, at, $"{doom.AlienDeviceName} inside {name} destroyed", faction, system, asteroid.Id));
        if (doom.State == stateBefore)
            return;
        if (doom.State == DoomAsteroidState.Shattered)
            events.Publish(Event.Create(EventType.DoomAsteroidAverted, at, $"{name} shattered: {doom.TargetName} is safe", faction, system, asteroid.Id));
        else if (doom.State == DoomAsteroidState.Deflected)
            events.Publish(Event.Create(EventType.DoomAsteroidAverted, at,
                $"{name} deflected: it will miss {doom.TargetName} by {PredictedMissDistanceM(doom, at) / 1000:N0} km", faction, system, asteroid.Id));
        DoomAsteroidComms.Outcome(asteroid, faction, at);
    }
}

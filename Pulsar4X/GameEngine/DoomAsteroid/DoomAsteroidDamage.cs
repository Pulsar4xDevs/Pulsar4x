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
using Pulsar4X.DoomAsteroid.Fracture;
using Pulsar4X.Orbits;
using DamageSim3D.Core.Bodies;
using BodySpec = DamageSim3D.Core.Bodies.BodySpec;
using BodyStructure = DamageSim3D.Core.Bodies.BodyStructure;

namespace Pulsar4X.DoomAsteroid;

/// <summary>
/// Weapon hits on a doom asteroid. Each hit is resolved twice:
/// <list type="bullet">
/// <item>the whole rock (<see cref="ApplyToRock"/>): each kinetic or nuclear hit as it was fired goes through the fracture
/// (<see cref="AsteroidSplit"/>, the stub until DamageSim3D's is vendored) with the rock's interior; its coupling is DamageSim3D's
/// <see cref="AsteroidHit"/> unchanged (stand-off nukes couple about 1%). Below Q*D,eff it craters: the mass lost, the speed change
/// (enough of it, early enough, makes it miss: <see cref="PredictedMissDistanceM"/>). At or above it the rock splits into tracked
/// pieces and a debris cloud (<see cref="DoomSplit"/>); there is no "shattered = safe". Chemical blasts and beams only crater
/// (<see cref="HitOf"/>);</item>
/// <item>the impact site: <see cref="DamageService.ResolveBody"/> (the settings engine, DamageSim3D) on the asteroid's impact-site scene
/// (<see cref="AsteroidSceneBuilder"/>), which gives the crater picture, the Hit Replay (its summary carries the whole rock's line) and
/// the alien core's slot. Its damage does not change the rock (the site is a 32 m cut of a 1 km rock).</item>
/// </list>
/// </summary>
public static class DoomAsteroidDamage
{
    /// <summary>
    /// The rock as DamageSim3D's <see cref="BodySpec"/>: a rubble pile (Pulsar's choice) of <see cref="Porosity"/> and
    /// <see cref="CohesionPa"/>. Its bulk density comes from its first mass and radius; its radius from the mass it has left.
    /// </summary>
    public const double Porosity = 0.3, CohesionPa = 100;

    /// <summary>
    /// A <see cref="BlastHit"/> of at least this yield is nuclear (a stand-off burst then blows off the X-ray and neutron heated
    /// layer); a smaller one is chemical. No chemical warhead in Pulsar comes near a kiloton (Pulsar's choice).
    /// </summary>
    public const double NuclearFromJ = 4.184e12;

    /// <summary>Density of a kinetic round that gives no radius: steel, as <see cref="Pulsar4X.Colonies.Impact.ColonyImpact.RoundSpec"/>.</summary>
    public const double SteelKgM3 = 7850;

    /// <summary>TNT, J/kg (DamageSim3D's <see cref="AsteroidHitOptions.DefaultTntJoulesPerKg"/>).</summary>
    const double TntJPerKg = AsteroidHitOptions.DefaultTntJoulesPerKg;

    /// <summary>
    /// A speed change along the track grows into a miss of about 3 Δv t by impact (the along-track drift of a changed
    /// period; e.g. Ahrens &amp; Harris 1992). A miss needs <see cref="MissRadiusFactor"/> target radii.
    /// </summary>
    public const double AlongTrackFactor = 3;

    /// <summary>Target radii a miss needs, gravitational focusing included.</summary>
    public const double MissRadiusFactor = 1.5;

    /// <summary>
    /// Resolves <paramref name="events"/> (ship frame of the asteroid, as weapons build them) on <paramref name="asteroid"/>
    /// and updates its <see cref="DoomsdayAsteroidDB"/>. A hit at or above its Q*D,eff splits it (<see cref="DoomSplit"/>): its
    /// pieces and debris cloud take over, the rest of the batch falls on the largest piece, the asteroid entity is removed and
    /// <see cref="DamageApplication.ShipDestroyed"/> is true. The original rock's hits also go to its impact-site scene (the crater
    /// picture, the Hit Replay, the alien core); a piece has no site. A rock that already hit or split takes nothing.
    /// </summary>
    public static DamageApplication Apply(Entity asteroid, IReadOnlyList<DamageEvent> events, Entity? attacker = null, string? source = null)
    {
        if (!asteroid.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        if (events.Count == 0 || doom.State is DoomAsteroidState.Split or DoomAsteroidState.Impacted)
            return new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, doom.State == DoomAsteroidState.Split);

        var game = asteroid.Manager.Game;
        var stateBefore = doom.State;
        bool coreBefore = doom.AlienCoreDestroyed;
        // The whole rock first: its line goes into the site's Hit Replay.
        var rockHit = ApplyToRock(asteroid, doom, events, asteroid.StarSysDateTime);
        DamageApplication applied;
        if (asteroid.HasDataBlob<DoomFragmentDB>())
            applied = new DamageApplication(DamageResult.Empty(SimpleDamageEngine.EngineId), 0, 0, 0, doom.State == DoomAsteroidState.Split);
        else
        {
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
                from == null ? $"Hit by {what}" : $"Hit by {what} from {from}", AsteroidSceneBuilder.SlotName)
            {
                DecorateReplay = record => record with { Summary = $"{record.Summary}. {rockHit.Line}" },
            });
            applied = ApplyResult(doom, outcome);
        }
        Announce(asteroid, doom, attacker, stateBefore, coreBefore, rockHit.Split);
        if (rockHit.Split != null)
        {
            // The rest of the batch lands on the largest piece; the split rock itself is gone.
            var largest = rockHit.Split.Pieces.FirstOrDefault();
            if (largest != null && rockHit.Rest.Count > 0)
                Apply(largest, rockHit.Rest, attacker, source);
            asteroid.Destroy();
        }
        return applied;
    }

    /// <summary>What <see cref="ApplyToRock"/> did: the Hit Replay line, the split (null when it held) and the hits after the split.</summary>
    public sealed record RockHit(string Line, DoomSplitOutcome? Split, IReadOnlyList<DamageEvent> Rest);

    /// <summary>
    /// Each of <paramref name="events"/> (the hits as fired) on the whole rock as it now is. A kinetic or nuclear hit goes through the
    /// fracture (<see cref="AsteroidSplit"/>, with the rock's interior, <see cref="ImpulseOf"/>); a chemical blast or a beam through
    /// DamageSim3D's <see cref="AsteroidHit"/> directly (<see cref="HitOf"/>), which only craters and pushes. A crater takes the mass lost,
    /// adds the energy and the push (enough of it, early enough, makes it miss: <see cref="PredictedMissDistanceM"/>) and resets its
    /// tracking. A split hit splits it (<see cref="DoomSplit.Spawn"/>) and stops: the events after it come back in <see cref="RockHit.Rest"/>.
    /// Returns a line for the Hit Replay ("Whole rock: Cratered, 386 t lost, ...").
    /// </summary>
    public static RockHit ApplyToRock(Entity asteroid, DoomsdayAsteroidDB doom, IReadOnlyList<DamageEvent> events, DateTime at)
    {
        var game = asteroid.Manager?.Game;
        var settings = AsteroidInteriorGenerator.Settings(game);
        var interior = asteroid.TryGetDataBlob<AsteroidInteriorDB>(out var inside) ? inside.ToSplitInterior() : new AsteroidInterior();
        double lost = 0, dv = 0, ratio = 0;
        DoomSplitOutcome? split = null;
        var rest = new List<DamageEvent>();
        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            if (split != null)
            {
                rest.Add(e);
                continue;
            }
            if (doom.MassKg <= 0)
                continue;
            double hitDv, hitLost;
            if (ImpulseOf(e, doom) is { } impulse)
            {
                var body = BodyOf(doom);
                ulong root = game != null ? SeedTree.Root(game.Settings.MasterSeed) : 0;
                var result = AsteroidSplit.Split(new AsteroidSplitInput
                {
                    Body = new Fracture.BodySpec { MassKg = doom.MassKg, RadiusM = body.EquivalentRadiusM, BulkDensityKgM3 = body.BulkDensityKgM3 },
                    Interior = interior,
                    Impulse = impulse,
                    Options = AsteroidInteriorGenerator.Options(settings),
                    Seed = SeedTree.ToInt(SeedTree.Derive(SeedTree.Derive(root, "asteroid-split", asteroid.Id), "hit", doom.HitCount * 1024L + i)),
                });
                doom.DeliveredEnergyJ += result.CoupledEnergyJ;
                doom.LastHitOutcome = result.Outcome.ToString();
                ratio = Math.Max(ratio, result.QStarEffJKg > 0 ? result.QJKg / result.QStarEffJKg : 0);
                if (result.Outcome == SplitOutcome.Split && asteroid.HasDataBlob<OrbitDB>())
                {
                    split = DoomSplit.Spawn(asteroid, result, at);
                    lost += doom.MassKg;
                    continue;
                }
                hitDv = Math.Sqrt(result.DeltaVX * result.DeltaVX + result.DeltaVY * result.DeltaVY + result.DeltaVZ * result.DeltaVZ);
                hitLost = result.Debris.TotalMassKg;
            }
            else if (HitOf(e) is { } hit)
            {
                var r = AsteroidHit.Resolve(BodyOf(doom), hit);
                doom.DeliveredEnergyJ += r.CoupledEnergyJ;
                doom.LastHitOutcome = r.Outcome.ToString();
                ratio = Math.Max(ratio, r.DisruptionRatio);
                hitDv = r.DeltaVMagnitudeMs;
                hitLost = r.MassLostKg;
            }
            else
                continue;
            doom.DeflectionDeltaVMs += hitDv;
            doom.MassKg = Math.Max(0, doom.MassKg - hitLost);
            lost += hitLost;
            dv += hitDv;
            DoomTracking.Reset(doom, hitDv, at, settings);
        }
        doom.HitCount++;
        UpdateState(doom, at);
        string state = split != null
            ? $"split into {split.Pieces.Count} tracked pieces" + (split.Cloud != null ? " and a debris cloud" : "")
            : doom.State.ToString();
        return new RockHit(FormattableString.Invariant(
            $"Whole rock ({AsteroidSplit.Engine.GetType().Name}, DamageSim3D AsteroidHit coupling): {doom.LastHitOutcome}, {lost / 1000:G3} t lost, Δv {dv * 1000:G3} mm/s, Q/Q*D {ratio:G3}; integrity {doom.Integrity:P2}, {state}"),
            split, rest);
    }

    /// <summary>
    /// <paramref name="e"/> as the fracture's impulse, head-on (the push counts along the track, as the miss distance assumes): a
    /// round as a kinetic impactor (a missile's filler as <see cref="ImpulseSpec.YieldJ"/>), a nuclear blast (<see cref="NuclearFromJ"/>)
    /// at its stand-off, at contact, or buried (a negative stand-off). Null for a chemical blast, a beam, or a hit that brings nothing:
    /// those go through <see cref="HitOf"/>.
    /// </summary>
    public static ImpulseSpec? ImpulseOf(DamageEvent e, DoomsdayAsteroidDB doom)
    {
        double radius = BodyOf(doom).EquivalentRadiusM;
        switch (e)
        {
            case KineticHit k:
            {
                double speed = k.RelativeVelocityMs.Length;
                if (!(k.MassKg > 0) || !(speed > 0))
                    return null;
                return new ImpulseSpec
                {
                    Kind = ImpulseKind.Kinetic, ImpactorMassKg = k.MassKg, ImpactorSpeedMS = speed,
                    YieldJ = k.InternalBurst is { } burst && burst.EnergyJ > 0 ? burst.EnergyJ : 0,
                    HitX = radius, DirX = -1,
                };
            }
            case BlastHit b when b.YieldJ >= NuclearFromJ:
                return new ImpulseSpec
                {
                    Kind = b.StandoffM > 0 ? ImpulseKind.NuclearStandOff : b.StandoffM < 0 ? ImpulseKind.NuclearBuried : ImpulseKind.NuclearContact,
                    YieldJ = b.YieldJ, BurstDistanceM = b.StandoffM, HitX = radius + Math.Max(0, b.StandoffM), DirX = -1,
                };
            default:
                return null;
        }
    }

    /// <summary>
    /// Takes the site's <paramref name="outcome"/> into <paramref name="doom"/>: the site's health (the crater picture, the alien core)
    /// and engine blob. The whole rock is <see cref="ApplyToRock"/>'s. Touches no entity.
    /// </summary>
    public static DamageApplication ApplyResult(DoomsdayAsteroidDB doom, BodyDamageOutcome outcome)
    {
        var result = outcome.Result;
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

        return new DamageApplication(result, damaged, 0, destroyed, doom.State == DoomAsteroidState.Split);
    }

    /// <summary>
    /// The rock as it now is: a sphere of the mass it has left at the bulk density of its first mass and radius, a rubble pile
    /// (<see cref="Porosity"/>, <see cref="CohesionPa"/>), with the rock's own Q*D (<see cref="DoomsdayAsteroidDB.DisruptionEnergyJPerKg"/>).
    /// </summary>
    public static BodySpec BodyOf(DoomsdayAsteroidDB doom)
    {
        double r0 = doom.RadiusM > 0 ? doom.RadiusM : 500;
        double m0 = doom.InitialMassKg > 0 ? doom.InitialMassKg : doom.MassKg;
        double density = m0 / (4.0 / 3.0 * Math.PI * r0 * r0 * r0);
        double radius = r0 * Math.Cbrt(Math.Clamp(doom.MassKg / m0, 1e-9, 1));
        return new BodySpec(radius, density, Porosity, CohesionPa, BodyStructure.RubblePile)
        {
            CatastrophicDisruptionJPerKg = doom.DisruptionEnergyJPerKg,
        };
    }

    /// <summary>
    /// <paramref name="e"/> as a hit on the rock, head-on (every hit's push counts along the track, as the miss distance assumes):
    /// a round as a kinetic impactor (a round with a filler as a missile, its burst at contact); a blast as a nuclear
    /// (<see cref="NuclearFromJ"/>) or chemical burst at its stand-off; a beam as a contact charge of its energy (Pulsar's choice: the
    /// heated rock flashes off the spot; rock reflects little). Null for a hit that brings nothing.
    /// </summary>
    public static BodyHitSpec? HitOf(DamageEvent e)
    {
        switch (e)
        {
            case KineticHit k:
            {
                double speed = k.RelativeVelocityMs.Length;
                if (!(k.MassKg > 0) || !(speed > 0))
                    return null;
                double density = k.ProjectileRadiusM > 0 ? k.MassKg / (4.0 / 3.0 * Math.PI * Math.Pow(k.ProjectileRadiusM, 3)) : SteelKgM3;
                var hit = BodyHitSpec.Kinetic(k.MassKg, speed, density);
                return k.InternalBurst is { } burst && burst.EnergyJ > 0 ? hit with { ExplosiveYieldJ = burst.EnergyJ } : hit;
            }
            case BlastHit b when b.YieldJ > 0:
                return b.YieldJ >= NuclearFromJ
                    ? BodyHitSpec.Nuclear(b.YieldJ / 4.184e12, Math.Max(0, b.StandoffM))
                    : BodyHitSpec.Chemical(b.YieldJ / TntJPerKg, Math.Max(0, b.StandoffM));
            case BeamHit beam when beam.EnergyJ > 0:
                return BodyHitSpec.Chemical(beam.EnergyJ / TntJPerKg, 0);
            default:
                return null;
        }
    }

    /// <summary>
    /// How far the rock now passes from the target's centre, m: its orbit's own miss (<see cref="DoomsdayAsteroidDB.BaseMissM"/>: 0 for
    /// the rock aimed at the target, a piece's closest approach) plus 3 Δv × the time left for the pushes since (none at or after impact).
    /// </summary>
    public static double PredictedMissDistanceM(DoomsdayAsteroidDB doom, DateTime at)
    {
        double secondsLeft = Math.Max(0, (doom.PredictedImpactDate - at).TotalSeconds);
        return doom.BaseMissM + AlongTrackFactor * doom.DeflectionDeltaVMs * secondsLeft;
    }

    /// <summary>Deflected once the predicted miss clears the target (a split is <see cref="DoomSplit"/>'s).</summary>
    static void UpdateState(DoomsdayAsteroidDB doom, DateTime at)
    {
        if (doom.State != DoomAsteroidState.Inbound)
            return;
        double needM = MissRadiusFactor * TargetRadiusM(doom);
        if (needM > 0 && PredictedMissDistanceM(doom, at) >= needM)
            doom.State = DoomAsteroidState.Deflected;
    }

    /// <summary>The radius of <paramref name="doom"/>'s target, m; Earth's when the target cannot be found.</summary>
    public static double TargetRadiusM(DoomsdayAsteroidDB doom)
    {
        var owner = doom.OwningEntity;
        if (owner != null && owner.IsValid && owner.Manager.TryGetEntityById(doom.TargetBodyId, out var target)
            && target.TryGetDataBlob<MassVolumeDB>(out var mv) && mv.RadiusInM > 0)
            return mv.RadiusInM;
        return 6.371e6;
    }

    /// <summary>Tells the game log what this batch changed: the alien core gone, the rock split or deflected.</summary>
    static void Announce(Entity asteroid, DoomsdayAsteroidDB doom, Entity? attacker, DoomAsteroidState stateBefore, bool coreBefore, DoomSplitOutcome? split)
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
        if (doom.State == DoomAsteroidState.Split && split != null)
            events.Publish(Event.Create(EventType.DoomAsteroidSplit, at, DoomAsteroidComms.SplitText(asteroid, doom, split, at), faction, system, asteroid.Id));
        else if (doom.State == DoomAsteroidState.Deflected)
            events.Publish(Event.Create(EventType.DoomAsteroidAverted, at,
                $"{name} deflected: it will miss {doom.TargetName} by {PredictedMissDistanceM(doom, at) / 1000:N0} km", faction, system, asteroid.Id));
        DoomAsteroidComms.Outcome(asteroid, faction, at);
    }
}

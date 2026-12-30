using System;
using System.Collections.Generic;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

/// <summary>
/// Flies kinetic salvos (<see cref="KineticSalvoDB"/>) and lands them. At arrival each round's miss distance is rolled
/// from one seed drawn from the target system's stream; the rounds that land on the target (a sphere of
/// <see cref="TargetRadiusM"/>) become <see cref="KineticHit"/>s resolved through <see cref="Game.Damage"/>, as
/// <see cref="BeamWeaponProcessor"/> does for a beam.
/// </summary>
public class KineticSalvoProcessor : IFullRateHotloopProcessor
{
    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && entity.TryGetDataBlob<KineticSalvoDB>(out var db))
            UpdateSalvo(db, deltaSeconds);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var dbs = manager.GetAllDataBlobsOfType<KineticSalvoDB>();
        // Every salvo landing this step is resolved together, so hits on different ships resolve at once.
        var hits = manager.Game.Damage.BeginQueue();
        foreach (KineticSalvoDB db in dbs)
        {
            if (db.OwningEntity.IsValid)
                UpdateSalvo(db, deltaSeconds, hits);
        }
        hits.ResolveAll();
        return dbs.Count;
    }

    public TimeSpan RunFrequency { get; } = TimeSpan.FromSeconds(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromSeconds(0);
    public Type GetParameterType { get; } = typeof(KineticSalvoDB);

    /// <summary>
    /// Moves the salvo, or lands it when it arrives within the next <paramref name="seconds"/>. A landing's hits go into
    /// <paramref name="hits"/> when given (the caller resolves them), else they are resolved at once.
    /// </summary>
    public static void UpdateSalvo(KineticSalvoDB salvo, int seconds, DamageQueue? hits = null)
    {
        if (!salvo.TargetEntity.IsValid)
        {
            salvo.OwningEntity.Destroy();
            return;
        }

        var now = salvo.OwningEntity.StarSysDateTime;
        if (now + TimeSpan.FromSeconds(seconds) >= salvo.ArrivalTime)
        {
            var queue = hits ?? salvo.OwningEntity.Manager.Game.Damage.BeginQueue();
            Land(salvo, salvo.ArrivalTime > now ? salvo.ArrivalTime : now, queue);
            salvo.OwningEntity.Destroy();
            if (hits == null)
                queue.ResolveAll();
            return;
        }
        salvo.PosDB.AbsolutePosition += salvo.VelocityVector * seconds;
    }

    /// <summary>Puts a salvo in flight from <paramref name="shooter"/>.</summary>
    public static Entity FireSalvo(Entity shooter, Entity target, KineticWeaponAtb gun, int rounds, Vector3 launchPosition,
        Vector3 velocity, Vector3 impactVelocity, DateTime arrival, double spreadSigmaM, string weaponName)
    {
        if (!shooter.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var startPos = (PositionDB)positionDB.Clone();
        var salvo = new KineticSalvoDB
        {
            FiredBy = shooter.Id,
            TargetEntity = target,
            Rounds = rounds,
            SlugMassKg = gun.SlugMassKg,
            ProjectileRadiusM = gun.ProjectileRadiusM,
            MaterialId = gun.MaterialId,
            DragCoefficient = gun.DragCoefficient,
            ImpactVelocity = impactVelocity,
            VelocityVector = velocity,
            LaunchPosition = launchPosition,
            FiredAt = shooter.StarSysDateTime,
            ArrivalTime = arrival,
            SpreadSigmaM = spreadSigmaM,
            WeaponName = weaponName,
        };
        var entity = Entity.Create(shooter.FactionOwnerID);
        shooter.Manager.AddEntity(entity, new List<BaseDataBlob> { salvo, startPos });
        return entity;
    }

    /// <summary>
    /// Rolls the salvo's rounds at <paramref name="at"/> and queues the hits on the target in <paramref name="queue"/>; the
    /// outcome is logged when the queue resolves them. Nothing is logged when an earlier hit in the queue destroyed the target.
    /// </summary>
    static void Land(KineticSalvoDB salvo, DateTime at, DamageQueue queue)
    {
        var target = salvo.TargetEntity;
        if (GroundStrike.IsGroundTarget(target))
        {
            LandOnGround(salvo, target, at);
            return;
        }
        var rng = new Pcg32Random(unchecked((ulong)target.Manager.RNG.NextInt64()));
        var offsets = KineticBallistics.RollRounds(rng, salvo.Rounds, salvo.SpreadSigmaM);
        double radius = TargetRadiusM(target);
        var landed = offsets.FindAll(o => KineticBallistics.Hits(o, radius));

        var game = target.Manager.Game;
        // Read now: the salvo entity is destroyed before the queue resolves.
        int firedByFaction = salvo.OwningEntity.FactionOwnerID;
        string systemId = salvo.OwningEntity.Manager.ManagerID;
        string weapon = salvo.WeaponName;
        int rounds = salvo.Rounds;
        int targetFaction = target.FactionOwnerID;
        var parties = new List<int> { firedByFaction, targetFaction };
        if (landed.Count == 0)
        {
            game.Events.Publish(Event.Create(EventType.TargetMissed, at, $"{weapon}: {rounds} rounds missed",
                firedByFaction, systemId, target.Id, parties, targetFaction));
            return;
        }

        var hits = ToDamageEvents(salvo, ShipFacing.GetFacing(target, at), landed);
        var attacker = target.Manager.TryGetEntityById(salvo.FiredBy, out var firedBy) ? firedBy : null;
        queue.Add(target, hits, attacker, weapon, applied =>
        {
            if (applied.ShipDestroyed)
                game.Events.Publish(Event.Create(EventType.TargetDestroyed, at, "Target has been destroyed",
                    firedByFaction, systemId, target.Id, parties, targetFaction));
            else
                game.Events.Publish(Event.Create(EventType.TargetHit, at,
                    $"{weapon}: {landed.Count} of {rounds} rounds hit, {applied.ComponentsDamaged} components damaged, {applied.ComponentsDestroyed} destroyed",
                    firedByFaction, systemId, target.Id, parties, targetFaction));
        });
    }

    /// <summary>
    /// A salvo fired at a colony from orbit (see <see cref="GroundStrike"/>): every round reaches the ground, coming down
    /// along the salvo's <see cref="KineticSalvoDB.ImpactVelocity"/> taken into the colony's up and along; where each lands
    /// is rolled by <see cref="GroundStrike.Land"/>, and the strike is resolved at once.
    /// </summary>
    static void LandOnGround(KineticSalvoDB salvo, Entity colony, DateTime at)
    {
        var body = GroundStrike.BodyOf(colony);
        if (!colony.TryGetDataBlob<PositionDB>(out var colonyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var colonyPos = colonyPositionDB.AbsolutePosition;
        var up = body != null && body.TryGetDataBlob<PositionDB>(out var bodyPos) && (colonyPos - bodyPos.AbsolutePosition).Length() > 0
            ? Vector3.Normalise(colonyPos - bodyPos.AbsolutePosition)
            : new Vector3(1, 0, 0);
        // The round's velocity at the top of the air, relative to the ground (GroundStrike.Ballistic): down, along, and the side it comes from.
        var v = salvo.ImpactVelocity;
        double vertical = Vector3.Dot(v, up);
        var flat = v - up * vertical;
        var patch = Pulsar4X.Colonies.Impact.ColonySurfacePatch.At(body?.Id ?? -1, "", 1, 1, new Vec3d(up.X, up.Y, up.Z));
        var (angle, from) = patch.Incoming(new Vec3d(v.X, v.Y, v.Z));
        // In the colony's east-west side cut: along +X when it moves east.
        double along = flat.Length() * (Vector3.Dot(flat, new Vector3(patch.East.X, patch.East.Y, patch.East.Z)) < 0 ? -1 : 1);
        string source = salvo.FiredBy.ToString();
        if (GroundStrike.IsBattle(colony))
        {
            var round = GroundStrike.KineticRound(salvo.SlugMassKg, -vertical, flat.Length(), salvo.MaterialId, salvo.ProjectileRadiusM, source) with { DragCoefficient = salvo.DragCoefficient };
            Pulsar4X.GroundCombat.BattleStrikes.Land(colony, salvo.OwningEntity.FactionOwnerID, salvo.WeaponName, round, salvo.Rounds, salvo.SpreadSigmaM, new GroundApproach(from, angle), at);
            return;
        }
        var hits = new List<DamageEvent>(salvo.Rounds);
        for (int i = 0; i < salvo.Rounds; i++)
            hits.Add(GroundStrike.KineticRound(salvo.SlugMassKg, -vertical, along, salvo.MaterialId, salvo.ProjectileRadiusM, source) with { DragCoefficient = salvo.DragCoefficient });
        var attacker = colony.Manager.TryGetEntityById(salvo.FiredBy, out var firedBy) ? firedBy : null;
        GroundStrike.Land(colony, hits, salvo.AimSlotId, salvo.SpreadSigmaM, attacker, salvo.WeaponName, at, new GroundApproach(from, angle));
    }

    /// <summary>
    /// One <see cref="KineticHit"/> per landed round, ship frame of <paramref name="facing"/>. Each comes in along the
    /// salvo's relative velocity; its entry point is moved sideways by the round's in-plane miss distance, so a burst
    /// spreads across the hull. Velocity keeps its Z so the energy is whole (the map is 2D).
    /// </summary>
    public static List<DamageEvent> ToDamageEvents(KineticSalvoDB salvo, ShipFacing facing, IReadOnlyList<(double InPlaneM, double OutOfPlaneM)> landed)
    {
        var v = salvo.ImpactVelocity;
        var velocity = facing.ToShipFrame(v) with { Z = v.Z };
        var centre = facing.ImpactFrom(v);
        var across = new Vec3d(-centre.Direction.Y, centre.Direction.X, 0);
        string source = salvo.FiredBy.ToString();

        var hits = new List<DamageEvent>(landed.Count);
        foreach (var offset in landed)
        {
            var impact = new ImpactGeometry(null, centre.EntryM + across * offset.InPlaneM, centre.Direction);
            hits.Add(new KineticHit(impact, salvo.SlugMassKg, velocity, salvo.MaterialId, salvo.ProjectileRadiusM, source));
        }
        return hits;
    }

    /// <summary>The target's size as a sphere, m: its radius, else the sphere of its volume.</summary>
    public static double TargetRadiusM(Entity target)
    {
        if (!target.TryGetDataBlob<MassVolumeDB>(out var mv))
            return 0;
        if (mv.RadiusInM > 0)
            return mv.RadiusInM;
        return Math.Cbrt(3 * Math.Max(0, mv.Volume_m3) / (4 * Math.PI));
    }

    /// <summary>The target's thrust acceleration while it burns, m/s²; 0 when it coasts or has no engines.</summary>
    public static double TargetAccelerationMs2(Entity target)
    {
        if (!target.TryGetDataBlob<NewtonMoveDB>(out var move) || !(move.ManuverDeltaVLen > 0))
            return 0;
        if (!target.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || !target.TryGetDataBlob<MassVolumeDB>(out var mv)
            || !(mv.MassTotal > 0))
            return 0;
        return thrust.ThrustInNewtons / mv.MassTotal;
    }
}

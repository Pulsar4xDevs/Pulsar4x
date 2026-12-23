using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Interfaces;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Events;
using Pulsar4X.Movement;

namespace Pulsar4X.Weapons;

public class BeamWeaponProcessor : IFullRateHotloopProcessor
{
    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if(entity.IsValid)
        {
            if (!entity.TryGetDataBlob<BeamInfoDB>(out var entityBeamInfoDB)) throw new KeyNotFoundException(nameof(BeamInfoDB));
            UpdateBeam(entityBeamInfoDB, deltaSeconds);
        }
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var dbs = manager.GetAllDataBlobsOfType<BeamInfoDB>();
        // Every beam arriving this step is resolved together, so hits on different ships resolve at once.
        var hits = manager.Game.Damage.BeginQueue();
        foreach (BeamInfoDB db in dbs)
        {
            if(db.OwningEntity.IsValid)
                UpdateBeam(db, deltaSeconds, hits);
        }
        hits.ResolveAll();

        return dbs.Count;
    }

    public TimeSpan RunFrequency { get; } = TimeSpan.FromSeconds(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromSeconds(0);
    public Type GetParameterType { get; } = typeof(BeamInfoDB);



    /// <summary>
    /// Moves the beam, or hits or misses its target. A hit goes into <paramref name="hits"/> when given (the caller resolves
    /// it), else it is resolved at once.
    /// </summary>
    public static void UpdateBeam(BeamInfoDB beamInfo, int seconds, DamageQueue? hits = null)
    {
        if(!beamInfo.TargetEntity.IsValid)
        {
            // FIXME: beam should probably continue on for a bit and dissipate instead of abrupting removing itself from the game
            beamInfo.OwningEntity.Destroy();
            return;
        }

        var nowTime = beamInfo.OwningEntity.StarSysDateTime;
        var state = (beamInfo.PosDB.AbsolutePosition, beamInfo.VelocityVector);
        (Vector3 pos, double seconds) futurePosTime;

        switch(beamInfo.BeamState)
        {
            case BeamInfoDB.BeamStates.Fired:

                if (!beamInfo.TargetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var tgtPos = positionDB.AbsolutePosition;
                var vectorToTarget = state.AbsolutePosition - tgtPos;
                var timeToTarget = WeaponUtils.TimeToTarget(vectorToTarget, beamInfo.VelocityVector.Length());

                // we don't really need this, visuals are close enough for most things
                // beamInfo.VelocityVector = absVector;

                // TODO: we should update the physics and check for a collision?
                // If the beam hits this update
                if (timeToTarget <= seconds)
                {
                    futurePosTime = WeaponUtils.PredictTargetPositionAndTime(timeToTarget, nowTime, beamInfo.TargetEntity);
                    beamInfo.HitsTarget = CalculateHit(beamInfo, futurePosTime);

                    if(beamInfo.HitsTarget)
                    {
                        beamInfo.BeamState = BeamInfoDB.BeamStates.AtTarget;
                        beamInfo.Positions.Item1 = beamInfo.Positions.Item2;
                        beamInfo.Positions.Item2 = futurePosTime.pos;
                    }
                    else
                    {
                        OnMiss(beamInfo, nowTime);
                        beamInfo.BeamState = BeamInfoDB.BeamStates.MissedTarget;
                        UpdatePhysics(beamInfo, seconds);
                    }
                }
                else
                {
                    UpdatePhysics(beamInfo, seconds);
                }
                break;
            case BeamInfoDB.BeamStates.AtTarget:
                    futurePosTime = WeaponUtils.PredictTargetPositionAndTime(0.0, nowTime, beamInfo.TargetEntity);
                    var queue = hits ?? beamInfo.OwningEntity.Manager.Game.Damage.BeginQueue();
                    OnHit(beamInfo, state, nowTime, futurePosTime, queue);
                    if (hits == null)
                        queue.ResolveAll();
                break;
            case BeamInfoDB.BeamStates.MissedTarget:
                UpdatePhysics(beamInfo, seconds);

                beamInfo.Energy = Math.Max(0, beamInfo.Energy - beamInfo.StartingEnergy * 0.1);

                if(beamInfo.Energy == 0)
                {
                    // Remove the beam when out of energy
                    beamInfo.OwningEntity.Destroy();
                }
                break;
        }
    }

    private static bool CalculateHit(BeamInfoDB beamInfo, (Vector3 pos, double seconds) futurePosTime)
    {
        // FIXME: fix the base 95% chance to hit
        var tohit = WeaponUtils.ToHitChance(beamInfo.LaunchPosition, futurePosTime.pos, beamInfo.VelocityVector.Length(), 0.95);
        return (beamInfo.OwningEntity.Manager as StarSystem).RNGNextBool(tohit);
    }

    /// <summary>
    /// Queues the beam's pulse on the target in <paramref name="queue"/> and removes the beam; the outcome is published when
    /// the queue resolves it. Nothing is published when an earlier hit in the queue destroyed the target.
    /// </summary>
    private static void OnHit(BeamInfoDB beamInfo, (Vector3 AbsolutePosition, Vector3 VelocityVector) state, DateTime nowTime, (Vector3 pos, double seconds) futurePosTime, DamageQueue queue)
    {
        if (GroundStrike.IsGroundTarget(beamInfo.TargetEntity))
        {
            OnGround(beamInfo, nowTime);
            beamInfo.OwningEntity.Destroy();
            return;
        }
        // The beam's travel direction, turned into the target's ship frame. Its whole energy arrives as one pulse.
        var target = beamInfo.TargetEntity;
        var facing = ShipFacing.GetFacing(target, nowTime);
        var attacker = target.Manager.TryGetEntityById(beamInfo.FiredBy, out var firedBy) ? firedBy : null;
        // The spot has spread over the range from the firer to the target now; with no firer to measure from, the waist.
        double rangeM = attacker != null && attacker.IsValid && attacker.TryGetDataBlob<PositionDB>(out var firerPos)
            ? (firerPos.AbsolutePosition - futurePosTime.pos).Length()
            : 0;
        var hit = new BeamHit(
            facing.ImpactFrom(beamInfo.VelocityVector),
            beamInfo.Energy,
            DurationS: 1,
            WavelengthNm: beamInfo.WavelengthNm,
            BeamRadiusM: BeamOptics.SpotRadiusM(beamInfo.ApertureM, beamInfo.WavelengthNm, beamInfo.BeamQualityM2, rangeM),
            SourceId: beamInfo.FiredBy.ToString());
        // Read now: the beam entity is destroyed before the queue resolves.
        var game = beamInfo.OwningEntity.Manager.Game;
        int firedByFaction = beamInfo.OwningEntity.FactionOwnerID;
        string systemId = beamInfo.OwningEntity.Manager.ManagerID;
        int targetFaction = target.FactionOwnerID;
        var parties = new List<int>() { firedByFaction, targetFaction };
        queue.Add(target, new DamageEvent[] { hit }, attacker, null, damageResult =>
        {
            if(damageResult.ShipDestroyed)
            {
                // Target was destroyed
                game.Events.Publish(
                    Event.Create(
                        EventType.TargetDestroyed,
                        nowTime,
                        "Target has been destroyed",
                        firedByFaction,
                        systemId,
                        target.Id,
                        parties,
                        targetFaction));
            }
            else if(damageResult.ComponentsDamaged > 0)
            {
                // Target took damage
                game.Events.Publish(
                    Event.Create(
                        EventType.TargetHit,
                        nowTime,
                        $"Target hit: {damageResult.ComponentsDamaged} components damaged, {damageResult.ComponentsDestroyed} destroyed",
                        firedByFaction,
                        systemId,
                        target.Id,
                        parties,
                        targetFaction));
            }
        });

        // Remove the beam from the game
        beamInfo.OwningEntity.Destroy();
    }

    /// <summary>
    /// A pulse reaching a colony from orbit (see <see cref="GroundStrike"/>): what the atmosphere lets through comes straight
    /// down, its spot spread over the firer's altitude (else the beam's path); the spot is its aim error on the ground.
    /// </summary>
    static void OnGround(BeamInfoDB beamInfo, DateTime nowTime)
    {
        var colony = beamInfo.TargetEntity;
        var attacker = colony.Manager.TryGetEntityById(beamInfo.FiredBy, out var firedBy) && firedBy.IsValid ? firedBy : null;
        // Along its own line from where it was fired: the slant range spreads the spot, the slant path through the air takes its share.
        if (!colony.TryGetDataBlob<PositionDB>(out var colonyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var site = colonyPositionDB.AbsolutePosition;
        var line = site - beamInfo.LaunchPosition;
        double rangeM = line.Length();
        double elevation = GroundStrike.ElevationDeg(beamInfo.LaunchPosition, colony);
        var body = GroundStrike.BodyOf(colony);
        double energy = beamInfo.Energy * (body != null ? GroundStrike.BeamTransmission(body, elevation) : 1);
        double spot = BeamOptics.SpotRadiusM(beamInfo.ApertureM, beamInfo.WavelengthNm, beamInfo.BeamQualityM2, rangeM);
        var pulse = GroundStrike.BeamPulse(energy, beamInfo.WavelengthNm, spot, beamInfo.FiredBy.ToString());
        var up = body != null && body.TryGetDataBlob<PositionDB>(out var bodyPos) ? site - bodyPos.AbsolutePosition : new Vector3(0, 0, 1);
        var patch = Pulsar4X.Colonies.Impact.ColonySurfacePatch.At(body?.Id ?? -1, "", 1, 1, new Vec3d(up.X, up.Y, up.Z));
        var (_, from) = patch.Incoming(new Vec3d(line.X, line.Y, line.Z));
        var approach = new GroundApproach(from, elevation) { CameThroughTheAir = true, BeamRangeM = Math.Max(rangeM, 1) };
        GroundStrike.Land(colony, new DamageEvent[] { pulse }, beamInfo.AimSlotId, Math.Max(1, spot), attacker, "a beam", nowTime, approach);
    }

    private static void OnMiss(BeamInfoDB beamInfoDB, DateTime nowTime)
    {
        beamInfoDB.OwningEntity.Manager.Game.Events.Publish(
            Event.Create(
                EventType.TargetMissed,
                nowTime,
                $"Missed target",
                beamInfoDB.OwningEntity.FactionOwnerID,
                beamInfoDB.OwningEntity.Manager.ManagerID,
                beamInfoDB.TargetEntity.Id,
                new List<int>()
                {
                    beamInfoDB.OwningEntity.FactionOwnerID,
                    beamInfoDB.TargetEntity.FactionOwnerID
                },
                beamInfoDB.TargetEntity.FactionOwnerID));
    }

    private static void UpdatePhysics(BeamInfoDB beamInfo, int seconds)
    {
        beamInfo.PosDB.AbsolutePosition += beamInfo.VelocityVector * seconds;
        beamInfo.Positions.Item1 = beamInfo.Positions.Item2;
        beamInfo.Positions.Item2 = beamInfo.PosDB.AbsolutePosition;
    }

    /// <param name="wavelen">Wavelength, nm.</param>
    /// <param name="apertureM">Diameter of the firing optic, metres.</param>
    /// <param name="beamQualityM2">Beam quality factor M².</param>
    public static Entity FireBeamWeapon(Entity launchingEntity, Entity targetEntity, bool hitsTarget, double energy, double wavelen, double beamVelocity, double beamLenInSeconds,
        double apertureM = BeamOptics.DefaultApertureM, double beamQualityM2 = BeamOptics.DefaultBeamQualityM2)
    {
        var nowTime = launchingEntity.StarSysDateTime;
        if (!launchingEntity.TryGetDataBlob<PositionDB>(out var launchingEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var ourAbsPos = launchingEntityPositionDB.AbsolutePosition;
        var targetFuturePosTime =WeaponUtils.PredictTargetPositionAndTime(ourAbsPos, nowTime, targetEntity, beamVelocity);

        var normVector = Vector3.Normalise(targetFuturePosTime.pos - ourAbsPos);
        var absVector =  normVector * beamVelocity;
        if (!launchingEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var startPos = (PositionDB)positionDB.Clone();
        var beamlenInMeters = beamLenInSeconds * UniversalConstants.Units.SpeedOfLightInMetresPerSecond;

        // Setup the beam entity
        var beamInfo = new BeamInfoDB(launchingEntity.Id, targetEntity, hitsTarget, energy)
        {
            Positions = (startPos.AbsolutePosition, startPos.AbsolutePosition),
            LaunchPosition = startPos.AbsolutePosition,
            VelocityVector = absVector,
            WavelengthNm = wavelen,
            ApertureM = apertureM,
            BeamQualityM2 = beamQualityM2
        };

        var dataBlobs = new List<BaseDataBlob>()
        {
            beamInfo,
            startPos
        };

        var newbeam = Entity.Create(launchingEntity.FactionOwnerID);

        // Add the beam to the game
        launchingEntity.Manager.AddEntity(newbeam, dataBlobs);
        return newbeam;
    }
}
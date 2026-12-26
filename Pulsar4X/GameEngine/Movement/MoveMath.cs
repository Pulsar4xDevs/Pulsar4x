using System;
using System.Collections.Generic;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Towing;

namespace Pulsar4X.Movement;

/// <summary>
/// Databolob/movetype agnostic position and movement math for entites
/// </summary>
public static class MoveMath
{

    /// <summary>
    /// Gets future velocity for this entity, datablob agnostic.
    /// </summary>
    /// <param name="entity"></param>
    /// <param name="atDateTime"></param>
    /// <returns>Velocity in m/s relative to SOI parent</returns>
    /// <exception cref="Exception"></exception>
    public static Vector3 GetRelativeFutureVelocity(Entity entity, DateTime atDateTime)
    {

        if (entity.TryGetDataBlob<OrbitDB>(out var entityOrbitDB))
        {
            return entityOrbitDB.InstantaneousOrbitalVelocityVector_m(atDateTime);
        }
        if (entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbitUpdateOftenDB))
        {
            return orbitUpdateOftenDB.InstantaneousOrbitalVelocityVector_m(atDateTime);
        }
        else if (entity.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB))
        {
            return NewtonionMovementProcessor.GetRelativeState(entity, newtonMoveDB, atDateTime).vel;
        }
        else if (entity.HasDataBlob<NewtonSimpleMoveDB>())
        {
            return NewtonSimpleProcessor.GetRelativeState(entity, atDateTime).vel;
        }
        else if (entity.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB))
        {
            return warpMovingDB.SavedNewtonionVector;
        }
        else if (ParkedVelocity(entity, out var parkedVel))
        {
            return parkedVel;
        }
        else
        {
            throw new Exception("Entity has no velocity");
        }
    }

    /// <summary>
    /// A jump point or grav anomaly, and a ship ParkOnTarget left on one, have no
    /// orbit or newton blob. The residual sits on PositionDB.Velocity.
    /// </summary>
    static bool ParkedVelocity(Entity entity, out Vector3 velocity)
    {
        velocity = default;
        if (!entity.TryGetDataBlob<PositionDB>(out var parked)
            || parked.MoveType != PositionDB.MoveTypes.None)
            return false;
        velocity = new Vector3(parked.Velocity.X, parked.Velocity.Y, 0);
        return true;
    }

    /// <summary>
    /// Gets future velocity for this entity, datablob agnostic.
    /// </summary>
    /// <param name="entity"></param>
    /// <param name="atDateTime"></param>
    /// <returns></returns>
    /// <exception cref="Exception"></exception>
    public static Vector3 GetAbsoluteFutureVelocity(Entity entity, DateTime atDateTime)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var posDB)) throw new KeyNotFoundException(nameof(PositionDB));


        if (entity.TryGetDataBlob<OrbitDB>(out var orbitDB))
        {
            return OrbitMath.InstantaneousOrbitalVelocityVector_m(orbitDB, atDateTime);
        }
        if (entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var entityOrbitUpdateOftenDB))
        {
            return OrbitMath.InstantaneousOrbitalVelocityVector_m(entityOrbitUpdateOftenDB, atDateTime);
        }
        else if (entity.TryGetDataBlob<NewtonMoveDB>(out var entityNewtonMoveDB))
        {
            var vel = NewtonionMovementProcessor.GetRelativeState(entity, entityNewtonMoveDB, atDateTime).vel;
            var parentEntity = posDB.Parent;
            if(parentEntity == null) throw new NullReferenceException("parentEntity cannot be null");
            //recurse
            return GetAbsoluteFutureVelocity(parentEntity, atDateTime) + vel;
        }
        else if (entity.HasDataBlob<NewtonSimpleMoveDB>())
        {
            return NewtonSimpleProcessor.GetAbsoluteState(entity, atDateTime).vel;
        }
        else if (entity.TryGetDataBlob<WarpMovingDB>(out var entityWarpMovingDB))
        {
            return entityWarpMovingDB.SavedNewtonionVector;
        }
        else if (ParkedVelocity(entity, out var parkedVel))
        {
            if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var parent = positionDB.Parent;
            if (parent != null && parent != entity)
                parkedVel += GetAbsoluteFutureVelocity(parent, atDateTime);
            return parkedVel;
        }
        else
        {
            throw new Exception("Entity has no velocity");
        }
    }

    public static Vector2 GetAbsoluteFuturePosition(Entity entity, DateTime atDateTime)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        Vector2 pos = new Vector2(0,0);
        switch (position.MoveType)
        {
            case PositionDB.MoveTypes.None:
            {
                // A colony: its body's place then, plus its site as the body has turned by then (map-zoom item 9).
                if (ColonySites.RelativePositionAt(entity, atDateTime) is { } site && (entity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity is { } body
                    && body.HasDataBlob<PositionDB>())
                    pos = GetAbsoluteFuturePosition(body, atDateTime) + (Vector2)site;
                // A hull in tow: where its tug is by then.
                else if (Tow.TugOf(entity) is { } tug)
                    pos = GetAbsoluteFuturePosition(tug, atDateTime) + position.RelativePosition2;
                else
                    pos = position.AbsolutePosition2;
                break;
            }
            case PositionDB.MoveTypes.Orbit:
            {
                if(entity.TryGetDataBlob<OrbitDB>(out var orbitDB))
                {
                    pos = (Vector2)OrbitMath.GetAbsolutePosition(orbitDB, atDateTime);
                }
                else if (entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbitDB2))
                {
                    pos = (Vector2)OrbitMath.GetAbsolutePosition(orbitDB2, atDateTime);
                }
                else
                {
                    // WarpMovingDB.OnSetToEntity strips OrbitDB before TryStartWarp
                    // recomputes the intercept, and MoveType is still Orbit until
                    // MoveStateProcessor runs. Leaving pos at (0,0) aims the warp
                    // from the system origin.
                    pos = position.AbsolutePosition2;
                }
            }
                break;
            case PositionDB.MoveTypes.NewtonSimple:
            {
                pos = (Vector2)NewtonSimpleProcessor.GetAbsoluteState(entity, atDateTime).pos;
            }
                break;

            case PositionDB.MoveTypes.NewtonComplex:
            {
                if (!entity.TryGetDataBlob<NewtonMoveDB>(out var db)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                pos = (Vector2)NewtonionMovementProcessor.GetAbsoluteState(entity, db, atDateTime).pos;
            }
                break;
            case PositionDB.MoveTypes.Warp:
            {
                if (!entity.TryGetDataBlob<WarpMovingDB>(out var db)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                if (atDateTime < db.PredictedExitTime)
                {
                    var t = (atDateTime - db.LastProcessDateTime).TotalSeconds;
                    pos = db._position + (Vector2)(db.CurrentNonNewtonionVectorMS * t);
                }
                else
                {
                    var endOrbit = db.EndpointTargetOrbit;
                    var rpos = (Vector2)OrbitalMath.GetPosition(endOrbit, atDateTime);
                    pos = GetAbsoluteFuturePosition(db.TargetEntity!, atDateTime);
                    if (rpos.X is not double.NaN)
                        pos += rpos;
                }

            }
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }

        return pos;
    }

    public static Vector2 GetRelativeFuturePosition(Entity entity, DateTime atDateTime)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        Vector2 pos = new Vector2(0,0);
        switch (position.MoveType)
        {
            case PositionDB.MoveTypes.None:
            {
                pos = ColonySites.RelativePositionAt(entity, atDateTime) is { } site ? (Vector2)site : position.RelativePosition2;
                break;
            }
            case PositionDB.MoveTypes.Orbit:
            {
                if(entity.TryGetDataBlob<OrbitDB>(out var orbitDB))
                {
                    pos = (Vector2)OrbitMath.GetPosition(orbitDB, OrbitMath.GetTrueAnomaly(orbitDB, atDateTime));
                }
                else if (entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbitDB2))
                {
                    pos = (Vector2)OrbitMath.GetPosition(orbitDB2, OrbitMath.GetTrueAnomaly(orbitDB2, atDateTime));
                }
            }
                break;
            case PositionDB.MoveTypes.NewtonSimple:
            {
                pos = (Vector2)NewtonSimpleProcessor.GetRelativeState(entity, atDateTime).pos;
            }
                break;

            case PositionDB.MoveTypes.NewtonComplex:
            {
                if (!entity.TryGetDataBlob<NewtonMoveDB>(out var db)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                pos = (Vector2)NewtonionMovementProcessor.GetRelativeState(entity, db, atDateTime).pos;
            }
                break;
            case PositionDB.MoveTypes.Warp:
            {
                if (!entity.TryGetDataBlob<WarpMovingDB>(out var db)) throw new KeyNotFoundException(nameof(WarpMovingDB));
                if (atDateTime < db.PredictedExitTime)
                {
                    var t = (atDateTime - db.LastProcessDateTime).TotalSeconds;
                    pos = db._position + (Vector2)(db.CurrentNonNewtonionVectorMS * t);
                }
                else
                {
                    var endOrbit = db.EndpointTargetOrbit;
                    pos = (Vector2)OrbitMath.GetPosition(endOrbit, atDateTime);
                }
            }
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
        return pos;
    }

    public static (Vector3 pos, Vector3 Velocity) GetRelativeFutureState(Entity entity, DateTime atDateTime)
    {
        var fvel = MoveMath.GetRelativeFutureVelocity(entity, atDateTime);
        var fpos = (Vector3)MoveMath.GetRelativeFuturePosition(entity, atDateTime);

        return (fpos, fvel);
    }


    public static (Vector3 pos, Vector3 Velocity) GetRelativeState(Entity entity)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var entityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var pos = entityPositionDB.RelativePosition;
        var datetime = entity.StarSysDateTime;
        if (entity.HasDataBlob<OrbitDB>())
        {
            datetime = entity.StarSysDateTime;
            if (!entity.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));

            var vel = orbit.InstantaneousOrbitalVelocityVector_m(datetime);
            return (pos, vel);
        }
        if (entity.HasDataBlob<OrbitUpdateOftenDB>())
        {
            datetime = entity.StarSysDateTime;
            if (!entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitUpdateOftenDB));
            var vel = orbit.InstantaneousOrbitalVelocityVector_m(datetime);
            return (pos, vel);
        }

        if (entity.TryGetDataBlob<NewtonMoveDB>(out var move))
        {

            var vel = move.CurrentVector_ms;
            return (pos, vel);
        }

        if (entity.HasDataBlob<NewtonSimpleMoveDB>())
        {
            NewtonSimpleProcessor.GetRelativeState(entity, datetime);
        }

        if (entity.HasDataBlob<ColonyInfoDB>() && Pulsar4X.Colonies.ColonySites.RelativePositionAt(entity, datetime) is { } site)
        {
            // The site as the body has turned now, moving with the ground about the body's pole (map-zoom item 9).
            if (!entity.TryGetDataBlob<ColonyInfoDB>(out var entityColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            return (site, Pulsar4X.Colonies.ColonySites.GroundVelocity(entityColonyInfoDB.PlanetEntity, site));
        }
        if (entity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB))
        {
            if (!colonyInfoDB.PlanetEntity.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            var daylen = systemBodyInfoDB.LengthOfDay.TotalSeconds;
            // The ground turns about the system's Z axis: a colony at a latitude circles at its distance from that axis.
            var radius = Math.Sqrt(pos.X * pos.X + pos.Y * pos.Y);
            var d = 2 * Math.PI * radius;
            double speed = 0;
            if(daylen !=0)
               speed = d / daylen;

            Vector3 vel = new Vector3(0, speed, 0);

            var posAngle = Math.Atan2(pos.Y, pos.X);
            var mtx = Matrix3d.IDRotateZ(posAngle + (Math.PI * 0.5));

            Vector3 transformedVector = mtx.Transform(vel);
            return (pos, transformedVector);
        }
        if (entity.TryGetDataBlob<WarpMovingDB>(out var warpdb))
        {
            return (pos, warpdb.CurrentNonNewtonionVectorMS);
        }
        else
        {
            return(pos, Vector3.Zero);
        }
    }

    public static (Vector3 pos, Vector3 velocity) GetAbsoluteState(Entity entity, DateTime atDateTime)
    {
        var pos = (Vector3)GetAbsoluteFuturePosition(entity, atDateTime);
        var vel = GetAbsoluteFutureVelocity(entity, atDateTime);
        return (pos, vel);
    }

    public static (Vector3 pos, Vector3 velocity) GetAbsoluteState(Entity entity)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var posdb)) throw new KeyNotFoundException(nameof(PositionDB));
        var pos = posdb.AbsolutePosition;
        if (entity.HasDataBlob<OrbitDB>())
        {
            var atDatetime = entity.StarSysDateTime;
            if (!entity.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            var vel = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, atDatetime);
            if (posdb.Parent != null)
            {
                vel += GetAbsoluteFutureVelocity(posdb.Parent, atDatetime);
            }

            return (pos, vel);
        }
        if (entity.HasDataBlob<OrbitUpdateOftenDB>())
        {
            var atDatetime = entity.StarSysDateTime;
            if (!entity.TryGetDataBlob<OrbitUpdateOftenDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitUpdateOftenDB));
            var vel = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, atDatetime);
            if (posdb.Parent != null)
            {
                vel += GetAbsoluteFutureVelocity(posdb.Parent, atDatetime);
            }
            return (pos, vel);
        }

        if (entity.TryGetDataBlob<NewtonMoveDB>(out var move))
        {
            var vel = move.CurrentVector_ms;
            return (pos, vel);
        }

        if (entity.HasDataBlob<NewtonSimpleMoveDB>())
        {
            return  NewtonSimpleProcessor.GetAbsoluteState(entity, entity.StarSysDateTime);
        }

        if (entity.TryGetDataBlob<WarpMovingDB>(out var warpMovingDB))
        {
            var vel = warpMovingDB.CurrentNonNewtonionVectorMS;
            return(pos,vel);
        }
        // A hull in tow moves as its tug does.
        if (Tow.TugOf(entity) is { } tug)
            return (pos, GetAbsoluteState(tug).velocity);
        else
        {
            return(pos, Vector3.Zero);
        }
    }

    /// <summary>
    /// This is mostly syntatic sugar.
    /// For more efficent, get and store a reference to PositionDB.
    /// </summary>
    /// <param name="entity"></param>
    /// <returns></returns>
    public static Vector3 GetAbsolutePosition(Entity entity)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        return positionDB.AbsolutePosition;
    }

    public static PositionDB? GetSOIParentPositionDB(Entity entity)
    {
        if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        return (PositionDB?)positionDB.ParentDB;
    }

    public static double GetDistanceBetween(Entity a, Entity b)
    {
        if (!a.TryGetDataBlob<PositionDB>(out var dba)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!b.TryGetDataBlob<PositionDB>(out var dbb)) throw new KeyNotFoundException(nameof(PositionDB));
        return (dba.AbsolutePosition - dbb.AbsolutePosition).Length();
    }
    public static double GetDistanceBetween(Entity a, Vector3 absolutePositon)
    {
        if (!a.TryGetDataBlob<PositionDB>(out var dba)) throw new KeyNotFoundException(nameof(PositionDB));
        return (dba.AbsolutePosition - absolutePositon).Length();
    }

    public static Vector3 GetRalitivePosition(Entity a, Entity b)
    {
        if (!a.TryGetDataBlob<PositionDB>(out var dba)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!b.TryGetDataBlob<PositionDB>(out var dbb)) throw new KeyNotFoundException(nameof(PositionDB));
        return (dba.AbsolutePosition - dbb.AbsolutePosition);
    }
    public static Vector3 GetRalitivePosition(Entity a, Vector3 absolutePositon)
    {
        if (!a.TryGetDataBlob<PositionDB>(out var dba)) throw new KeyNotFoundException(nameof(PositionDB));
        return (dba.AbsolutePosition - absolutePositon);
    }
    public static Vector3 GetRalitivePosition(Vector3 absolutePositon, Entity b)
    {
        if (!b.TryGetDataBlob<PositionDB>(out var dbb)) throw new KeyNotFoundException(nameof(PositionDB));
        return (absolutePositon - dbb.AbsolutePosition);
    }
}
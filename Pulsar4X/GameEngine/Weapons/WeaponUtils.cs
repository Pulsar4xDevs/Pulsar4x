using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

public class WeaponUtils
{
    /// <summary>
    /// Returns seconds to target
    /// </summary>
    /// <param name="distanceToTarget">Distance to target (in meters)</param>
    /// <param name="ourVelocity">Source velocity</param>
    /// <param name="targetVelocity">Target velocity</param>
    /// <returns></returns>
    public static double TimeToTarget(double distanceToTarget, Vector3 ourVelocity, Vector3 targetVelocity)
    {
        return distanceToTarget / (targetVelocity - ourVelocity).Length();
    }

    public static double TimeToTarget(Vector3 vectorToTarget, double weaponVelocity)
    {
        return vectorToTarget.Length() / weaponVelocity;
    }

    public static (Vector3 pos, double seconds) PredictTargetPositionAndTime(Vector3 ourPos, DateTime atTime, Entity targetEntity, double weaponVelocity)
    {
        if (!targetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var tgtPos = positionDB.AbsolutePosition;
        var vectorToTarget = ourPos - tgtPos;
        var timeToTarget = TimeToTarget(vectorToTarget, weaponVelocity);
        return PredictTargetPositionAndTime(timeToTarget, atTime, targetEntity);
    }

    /// <summary>
    /// The target's position <paramref name="timeToTarget"/> seconds after <paramref name="atTime"/>: where it is now plus
    /// how far the move maths says it goes in that time. Only the displacement is taken from the prediction: for an
    /// orbiting ship the Kepler position can sit a kilometre or more off its PositionDB, which at 10 km aimed a laser
    /// several degrees wide.
    /// </summary>
    public static (Vector3 pos, double seconds) PredictTargetPositionAndTime(double timeToTarget, DateTime atTime, Entity targetEntity)
    {
        if (!targetEntity.TryGetDataBlob<PositionDB>(out var targetEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var now = targetEntityPositionDB.AbsolutePosition;
        if (!(timeToTarget > 0))
            return (now, timeToTarget);
        var futureDate = atTime + TimeSpan.FromSeconds(timeToTarget);
        var predictedNow = (Vector3)MoveMath.GetAbsoluteFuturePosition(targetEntity, atTime);
        var predictedThen = (Vector3)MoveMath.GetAbsoluteFuturePosition(targetEntity, futureDate);
        return (now + (predictedThen - predictedNow), timeToTarget);
    }

    public static double ToHitChance(Vector3 launchPosition, Vector3 targetPosition, double projectileSpeed, double baseHitChance)
    {
        double range = launchPosition.GetDistanceTo_m(targetPosition);

        //var ttt = BeamWeapnProcessor.TimeToTarget(range, launchingEntity.))
        //tempory timetotarget
        double ttt = range / projectileSpeed; //this should be the closing speed (ie the velocity of the two, the beam speed and the range)
        double missChance = ttt * ( 1 - baseHitChance);
        return Math.Max(0, 1 - missChance); // avoid negative hit chances
    }

    Vector3 LeadVector(
        double dvToUse,
        double burnTime,
        Entity targetEntity,
        (Vector3 pos, Vector3 Velocity) ourState,
        (Vector3 pos, Vector3 Velocity) tgtState,
        DateTime atDateTime )
    {
        var distanceToTgt = (ourState.pos - tgtState.pos).Length();
        var tgtBearing = tgtState.pos - ourState.pos;

        Vector3 leadToTgt = tgtState.Velocity - ourState.Velocity;
        var closingSpeed = leadToTgt.Length() ;
        double newttt = distanceToTgt / closingSpeed;
        double oldttt = 0;
        int itterations = 0;

        while (Math.Abs(newttt - oldttt) > 1) //itterate till we get a solution that's less than a second difference from last.
        {
            oldttt = newttt;

            TimeSpan timespanToIntercept = TimeSpan.MaxValue;
            if (newttt * 10000000 <= long.MaxValue)
            {
                timespanToIntercept = TimeSpan.FromSeconds(newttt);
            }
            DateTime futureDate = atDateTime + timespanToIntercept;
            var futurePosition = (Vector3)MoveMath.GetRelativeFuturePosition(targetEntity, futureDate);

            tgtBearing = futurePosition - ourState.pos;
            distanceToTgt = (tgtBearing).Length();

            leadToTgt = tgtState.Velocity - ourState.Velocity;
            closingSpeed = leadToTgt.Length() ;
            newttt = distanceToTgt / closingSpeed;

            itterations++;

        }

        var vectorToTgt = Vector3.Normalise(tgtBearing);
        var deltaVVector = vectorToTgt * dvToUse;

        return vectorToTgt * dvToUse;
    }
}
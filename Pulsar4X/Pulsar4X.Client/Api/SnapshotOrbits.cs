using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client;

/// <summary>
/// Client-side orbit propagation: positions between server pushes are computed each frame from the
/// <see cref="OrbitView"/>'s Keplerian elements via the shared orbital-math library. Entities that
/// move non-Keplerian (warp, newtonian thrust) are re-pushed by the server every clock advance, so
/// their <see cref="PositionView"/> is at most a tick old.
/// </summary>
public static class SnapshotOrbits
{
    public static KeplerElements ToKeplerElements(this OrbitView orbit)
    {
        double a = orbit.SemiMajorAxisM;
        double e = orbit.Eccentricity;
        return new KeplerElements
        {
            StandardGravParameter = orbit.StandardGravParameter,
            SemiMajorAxis = a,
            SemiMinorAxis = EllipseMath.SemiMinorAxis(a, e),
            Eccentricity = e,
            LinearEccentricity = EllipseMath.LinearEccentricityFromEccentricity(a, e),
            Periapsis = EllipseMath.Periapsis(e, a),
            Apoapsis = EllipseMath.Apoapsis(e, a),
            LoAN = orbit.LongitudeOfAscendingNodeRad,
            AoP = orbit.ArgumentOfPeriapsisRad,
            Inclination = orbit.InclinationRad,
            MeanMotion = orbit.MeanMotionRadPerSec,
            Period = orbit.OrbitalPeriodSeconds,
            MeanAnomalyAtEpoch = orbit.MeanAnomalyAtEpochRad,
            Epoch = orbit.Epoch,
        };
    }

    /// <summary>The position relative to the orbit parent at the given time, in metres.</summary>
    public static Vector3 RelativePositionM(this OrbitView orbit, DateTime atTime)
    {
        return OrbitalMath.GetPosition(orbit.ToKeplerElements(), atTime);
    }

    /// <summary>Where a ghost on a straight line should be at the given time, relative to its parent, in metres.</summary>
    public static Vector3 RelativePositionM(this LinearMotionView line, DateTime atTime)
    {
        double seconds = (atTime - line.Epoch).TotalSeconds;
        return new Vector3(line.RelativePosition.X + line.Velocity.X * seconds, line.RelativePosition.Y + line.Velocity.Y * seconds,
            line.RelativePosition.Z + line.Velocity.Z * seconds);
    }

    /// <summary>The entity's absolute position at the given time, propagated up the orbit-parent
    /// chain; entities without an orbit use their last pushed position.</summary>
    public static Vector3 AbsolutePositionM(this EntitySnapshot entity, IClientSystem system, DateTime atTime)
    {
        var orbit = entity.ResolveOrbit();
        if (orbit != null && orbit.StandardGravParameter > 0)
        {
            var relative = orbit.RelativePositionM(atTime);
            if (orbit.ParentId is int parentId && system.GetEntity(parentId) is { } parent)
                return parent.AbsolutePositionM(system, atTime) + relative;
            return relative;
        }

        if (entity.GetView<LinearMotionView>() is { } line)
            return line.RelativePositionM(atTime)
                + (line.ParentId is int lineParentId && system.GetEntity(lineParentId) is { } lineParent ? lineParent.AbsolutePositionM(system, atTime) : Vector3.Zero);

        var position = entity.GetView<PositionView>();
        // A hull in tow hangs off its tug, which moves between the snapshots.
        if (position?.ParentId is int tugId && system.GetEntity(tugId) is { Kind: BodyKind.Ship } tug)
            return tug.AbsolutePositionM(system, atTime)
                + new Vector3(position.RelativePosition.X, position.RelativePosition.Y, position.RelativePosition.Z);
        return position != null
            ? new Vector3(position.AbsolutePosition.X, position.AbsolutePosition.Y, position.AbsolutePosition.Z)
            : Vector3.Zero;
    }
}

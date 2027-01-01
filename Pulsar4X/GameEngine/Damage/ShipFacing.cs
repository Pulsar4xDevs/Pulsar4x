using System;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Damage;

/// <summary>
/// Which way a ship or missile's nose points on the map, and the conversion of world directions into the ship frame
/// (+X nose, +Y port, Z 0 on the 2D map). Ships store their last heading in <see cref="ShipInfoDB.HeadingRadians"/> across
/// burns, warps, intercepts and aerobraking passes so coasting keeps the last heading and survives save/load; damage and
/// the map both read the same heading. Missiles keep their own 3D facing in <see cref="MissileGuidanceDB.Facing"/>, read
/// through this same helper.
/// </summary>
public readonly struct ShipFacing
{
    public enum FacingSource
    {
        Burn,
        Warp,
        Stored,
        Prograde,
        Default,
    }

    /// <summary>How far up the incoming line <see cref="ImpactFrom"/> puts the entry point, metres (outside any hull).</summary>
    public const double DefaultStandoffM = 1000;

    /// <summary>How long before a scheduled burn (game seconds) the nose already points along it.</summary>
    public const double BurnLeadSeconds = 10;

    /// <summary>The nose direction, world frame, unit length in the XY plane.</summary>
    public Vector3 Forward { get; }

    public FacingSource Source { get; }

    /// <summary>The port direction, world frame: <see cref="Forward"/> turned 90° anticlockwise seen from +Z.</summary>
    public Vector3 Port => new(-Forward.Y, Forward.X, 0);

    /// <summary>The nose heading in radians (world frame, from +X, anticlockwise).</summary>
    public double HeadingRadians => Math.Atan2(Forward.Y, Forward.X);

    public ShipFacing(Vector3 forward, FacingSource source)
    {
        var flat = new Vector3(forward.X, forward.Y, 0);
        double len = flat.Length();
        Forward = len > 0 ? flat / len : new Vector3(1, 0, 0);
        Source = len > 0 ? source : FacingSource.Default;
    }

    /// <summary>Records a ship's nose heading on its <see cref="ShipInfoDB"/> (no-op for non-ships or non-finite values).</summary>
    public static void SetHeading(Entity entity, double headingRadians)
    {
        if (double.IsFinite(headingRadians) && entity.TryGetDataBlob<ShipInfoDB>(out var info))
            info.HeadingRadians = Math.IEEERemainder(headingRadians, 2 * Math.PI);
    }

    /// <summary>Records a ship's nose heading from a world-frame direction vector (no-op for zero/vertical vectors or non-ships).</summary>
    public static void SetHeading(Entity entity, Vector3 worldDirection)
    {
        if (FlatLength(worldDirection) > 0)
            SetHeading(entity, Math.Atan2(worldDirection.Y, worldDirection.X));
    }

    /// <summary>The facing of <paramref name="ship"/> (or missile) at <paramref name="atTime"/>.</summary>
    public static ShipFacing GetFacing(Entity ship, DateTime atTime)
    {
        // Missiles keep their own 3D facing (burn while thrusting, velocity while coasting), read through the same helper.
        if (ship.TryGetDataBlob<MissileGuidanceDB>(out var missile))
            return FlatLength(missile.Facing) > 0
                ? new ShipFacing(missile.Facing, FacingSource.Burn)
                : new ShipFacing(Vector3.UnitX, FacingSource.Default);

        if (ship.TryGetDataBlob<NewtonMoveDB>(out var newton)
            && FlatLength(newton.ManuverDeltaV) > 0
            && (newton.ActionOnDateTime == default || (newton.ActionOnDateTime - atTime).TotalSeconds <= BurnLeadSeconds))
            return new ShipFacing(newton.ManuverDeltaV, FacingSource.Burn);

        if (ship.TryGetDataBlob<NewtonSimpleMoveDB>(out var simple)
            && !simple.IsComplete && !simple.IsFailed
            && (simple.ActionOnDateTime == default || (simple.ActionOnDateTime - atTime).TotalSeconds <= BurnLeadSeconds))
        {
            var burnDir = NewtonSimpleProcessor.BurnDirection(simple, atTime);
            if (FlatLength(burnDir) > 0)
                return new ShipFacing(burnDir, FacingSource.Burn);
        }

        if (ship.TryGetDataBlob<WarpMovingDB>(out var warp))
        {
            var warpDelta = warp.ExitPointAbsolute - warp.EntryPointAbsolute;
            if (FlatLength(warpDelta) > 0)
                return new ShipFacing(warpDelta, FacingSource.Warp);
            return new ShipFacing(new Vector3(Math.Cos(warp.Heading_Radians), Math.Sin(warp.Heading_Radians), 0), FacingSource.Warp);
        }

        if (ship.TryGetDataBlob<AerobrakeDB>(out var pass) && pass.HeatShareAt(atTime) > 0)
        {
            var vel = MoveMath.GetRelativeFutureVelocity(ship, atTime);
            if (FlatLength(vel) > 0)
                return new ShipFacing(vel, FacingSource.Prograde);
        }

        if (ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo) && shipInfo.HeadingRadians is { } stored && double.IsFinite(stored))
            return new ShipFacing(new Vector3(Math.Cos(stored), Math.Sin(stored), 0), FacingSource.Stored);

        Vector3 velocity = Vector3.Zero;
        if (newton != null)
            velocity = NewtonionMovementProcessor.GetRelativeState(ship, newton, atTime).vel;
        else if (simple != null)
            velocity = NewtonSimpleProcessor.GetRelativeState(ship, atTime).vel;
        else if (ship.TryGetDataBlob<OrbitDB>(out var orbit))
            velocity = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, atTime);
        if (FlatLength(velocity) > 0)
            return new ShipFacing(velocity, FacingSource.Prograde);

        return new ShipFacing(new Vector3(1, 0, 0), FacingSource.Default);
    }

    /// <summary>A world direction (or vector) in the ship frame. Z is dropped: the map is 2D.</summary>
    public Vec3d ToShipFrame(Vector3 world)
        => new(world.X * Forward.X + world.Y * Forward.Y, world.X * Port.X + world.Y * Port.Y, 0);

    /// <summary>A ship-frame direction (or vector) in the world frame.</summary>
    public Vector3 ToWorld(Vec3d ship)
        => new(Forward.X * ship.X + Port.X * ship.Y, Forward.Y * ship.X + Port.Y * ship.Y, ship.Z);

    /// <summary>
    /// The impact of something travelling along <paramref name="worldTravelDirection"/> aimed at the ship's centre:
    /// the entry point sits <paramref name="standoffM"/> back up the line, and the engine finds the hull from there.
    /// </summary>
    public ImpactGeometry ImpactFrom(Vector3 worldTravelDirection, double standoffM = DefaultStandoffM)
    {
        var direction = ToShipFrame(worldTravelDirection).Normalized();
        if (direction == Vec3d.Zero)
            direction = -Vec3d.Fore; // no direction: a hit on the nose
        return new ImpactGeometry(null, direction * -standoffM, direction);
    }

    static double FlatLength(Vector3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);
}

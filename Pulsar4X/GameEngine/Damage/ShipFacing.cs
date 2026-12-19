using System;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Damage;

/// <summary>
/// Which way a ship's nose points on the map, and the conversion of world directions into the ship frame
/// (+X nose, +Y port, Z 0 on the 2D map). Ships have no attitude of their own yet, so the nose is taken from what the
/// ship is doing: the burn direction while burning, the warp heading while in warp, else prograde, else world +X.
/// </summary>
public readonly struct ShipFacing
{
    public enum FacingSource
    {
        Burn,
        Warp,
        Prograde,
        Default,
    }

    /// <summary>How far up the incoming line <see cref="ImpactFrom"/> puts the entry point, metres (outside any hull).</summary>
    public const double DefaultStandoffM = 1000;

    /// <summary>The nose direction, world frame, unit length in the XY plane.</summary>
    public Vector3 Forward { get; }

    public FacingSource Source { get; }

    /// <summary>The port direction, world frame: <see cref="Forward"/> turned 90° anticlockwise seen from +Z.</summary>
    public Vector3 Port => new(-Forward.Y, Forward.X, 0);

    public ShipFacing(Vector3 forward, FacingSource source)
    {
        var flat = new Vector3(forward.X, forward.Y, 0);
        double len = flat.Length();
        Forward = len > 0 ? flat / len : new Vector3(1, 0, 0);
        Source = len > 0 ? source : FacingSource.Default;
    }

    /// <summary>The facing of <paramref name="ship"/> at <paramref name="atTime"/>.</summary>
    public static ShipFacing GetFacing(Entity ship, DateTime atTime)
    {
        if (ship.TryGetDataBlob<NewtonMoveDB>(out var newton) && FlatLength(newton.ManuverDeltaV) > 0)
            return new ShipFacing(newton.ManuverDeltaV, FacingSource.Burn);

        if (ship.TryGetDataBlob<WarpMovingDB>(out var warp))
            return new ShipFacing(new Vector3(Math.Cos(warp.Heading_Radians), Math.Sin(warp.Heading_Radians), 0), FacingSource.Warp);

        Vector3 velocity = Vector3.Zero;
        if (newton != null)
            velocity = NewtonionMovementProcessor.GetRelativeState(ship, newton, atTime).vel;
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

using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using Pulsar4X.Interfaces;
using Pulsar4X.Datablobs;
using Pulsar4X.Factions;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement;

public class NewtonSimpleProcessor : IHotloopProcessor
{
    public TimeSpan RunFrequency => TimeSpan.FromSeconds(1);
    public TimeSpan FirstRunOffset => TimeSpan.FromSeconds(0);
    public Type GetParameterType => typeof(NewtonSimpleMoveDB);

    public void Init(Game game)
    {
    }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        DateTime todateTime = entity.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
        ProcessEntity(entity, todateTime);
    }

    public static void ProcessEntity(Entity entity, DateTime toDateTime)
    {
        if (!entity.TryGetDataBlob<NewtonSimpleMoveDB>(out var db))
            return;
        NewtonMove(db, toDateTime);
        RefreshMoveState(entity, db, toDateTime);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var nmdb = manager.GetAllDataBlobsOfType<NewtonSimpleMoveDB>();
        DateTime toDate = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
        foreach (var db in nmdb)
        {
            NewtonMove(db, toDate);
            if (db.OwningEntity != null)
                RefreshMoveState(db.OwningEntity, db, toDate);
        }
        return nmdb.Count;
    }

    static void RefreshMoveState(Entity entity, NewtonSimpleMoveDB db, DateTime at)
    {
        if (entity.TryGetDataBlob<NewtonSimpleMoveDB>(out var still) && !still.IsComplete && !still.IsFailed)
            MoveStateProcessor.ProcessForType(still, at);
        else if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
            MoveStateProcessor.ProcessForType(orbit, at);
    }


    public static void NewtonMove(NewtonSimpleMoveDB db, DateTime toDateTime)
    {
        if (db.IsComplete || db.IsFailed)
            return;

        Entity entity = db.OwningEntity!;
        if (!entity.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrustdb)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!entity.TryGetDataBlob<MassVolumeDB>(out var massdb)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!entity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        CargoDefinitionsLibrary cargoLib = factionInfoDB.Data.CargoGoods;
        var fuelType = cargoLib.GetAny(thrustdb.FuelType);
        if (!entity.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double fuelOnBoard = storage.GetMassStored(fuelType!, false);
        double mass = massdb.MassTotal;
        double ve = thrustdb.ExhaustVelocity;
        double sgp = GeneralMath.StandardGravitationalParameter(mass + db.ParentMass);

        if (thrustdb.ThrustInNewtons <= 0 || thrustdb.FuelBurnRate <= 0 || ve <= 0)
        {
            Fail(db, entity, mass, toDateTime);
            return;
        }

        if (db.FuelTotal < 0)
        {
            var startState = OrbitalMath.GetStateVectors3D(db.StartTrajectory, db.ActionOnDateTime);
            var targetState = OrbitalMath.GetStateVectors3D(db.TargetTrajectory, db.ActionOnDateTime);
            double dvTotal = (targetState.velocity - startState.velocity).Length();
            if (!double.IsFinite(dvTotal) || dvTotal < 0.01)
            {
                Complete(db, entity, mass, toDateTime);
                return;
            }

            db.FuelTotal = OrbitMath.TsiolkovskyFuelUse(mass, ve, dvTotal);
        }

        double fuelFromTank = thrustdb.DeltaV > 0
            ? OrbitMath.TsiolkovskyFuelUse(mass, ve, thrustdb.DeltaV)
            : 0;
        double fuelAvailable = Math.Min(fuelOnBoard, fuelFromTank);
        double fuelRemaining = db.FuelTotal - db.FuelBurned;
        if (fuelAvailable + 1e-6 < fuelRemaining)
        {
            Fail(db, entity, mass, toDateTime);
            return;
        }

        double dt = (toDateTime - db.LastProcessDateTime).TotalSeconds;
        if (dt < 0)
            dt = 0;
        double burnRate = thrustdb.FuelBurnRate;
        if (thrustdb.PowerDraw_kW > 0)
            burnRate *= NewtonionMovementProcessor.PowerThrottle(entity);
        double fuelThisTick = Math.Min(burnRate * dt, Math.Min(fuelAvailable, fuelRemaining));
        if (fuelThisTick <= 0)
        {
            db.LastProcessDateTime = toDateTime;
            return;
        }

        db.FuelBurned += fuelThisTick;
        CargoTransferProcessor.AddRemoveCargoMass(entity, fuelType!, -fuelThisTick);
        db.LastProcessDateTime = toDateTime;
        Pulsar4X.Damage.ShipFacing.SetHeading(entity, BurnDirection(db, toDateTime));

        double f = db.FuelBurned / db.FuelTotal;
        if (f >= 1 - 1e-6)
        {
            Complete(db, entity, mass, toDateTime);
            return;
        }

        db.CurrentTrajectory = InterpolateOrbit(
            db.StartTrajectory, db.TargetTrajectory, db.ActionOnDateTime, f, sgp);
    }

    /// <summary>
    /// Which way a simple (orbit-to-orbit) burn thrusts now: the velocity change from the start trajectory to the target
    /// one at the burn's node, kept in the ship's radial/along-track frame and turned to where the ship is now on its
    /// current trajectory (the node can lie a while back). Zero once the burn is over, or when it has no usable direction.
    /// SOI-parent frame, world axes, m/s.
    /// </summary>
    public static Vector3 BurnDirection(NewtonSimpleMoveDB n, DateTime now)
    {
        if (n.IsComplete || n.IsFailed)
            return Vector3.Zero;
        var start = OrbitalMath.GetStateVectors3D(n.StartTrajectory, n.ActionOnDateTime);
        var target = OrbitalMath.GetStateVectors3D(n.TargetTrajectory, n.ActionOnDateTime);
        var dv = target.velocity - start.velocity;
        double r0 = Math.Sqrt(start.position.X * start.position.X + start.position.Y * start.position.Y);
        var at = now > n.ActionOnDateTime ? now : n.ActionOnDateTime;
        var position = OrbitalMath.GetStateVectors(n.CurrentTrajectory, at).position;
        double r1 = Math.Sqrt(position.X * position.X + position.Y * position.Y);
        if (!double.IsFinite(dv.X) || !double.IsFinite(dv.Y) || !(r0 > 0))
            return Vector3.Zero;
        if (!double.IsFinite(r1) || !(r1 > 0))
            return dv;
        double ux = start.position.X / r0, uy = start.position.Y / r0;
        double radial = dv.X * ux + dv.Y * uy, along = -dv.X * uy + dv.Y * ux;
        double nx = position.X / r1, ny = position.Y / r1;
        return new Vector3(radial * nx - along * ny, radial * ny + along * nx, dv.Z);
    }

    static void Complete(NewtonSimpleMoveDB db, Entity entity, double mass, DateTime at)
    {
        entity.SetDataBlob(OrbitDB.FromKeplerElements(db.SOIParent, mass, db.TargetTrajectory, at));
        db.CurrentTrajectory = db.TargetTrajectory;
        db.IsComplete = true;
        db.LastProcessDateTime = at;
    }

    static void Fail(NewtonSimpleMoveDB db, Entity entity, double mass, DateTime at)
    {
        entity.SetDataBlob(OrbitDB.FromKeplerElements(db.SOIParent, mass, db.CurrentTrajectory, at));
        db.IsFailed = true;
        db.LastProcessDateTime = at;
    }

    internal static void Abort(Entity entity, DateTime at)
    {
        if (!entity.TryGetDataBlob<NewtonSimpleMoveDB>(out var db) || db.SOIParent == null)
            return;
        if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double mass = massVolumeDB.MassTotal;
        Fail(db, entity, mass, at);
    }

    /// <summary>
    /// Blend start→target at the burn node, not at "now". Evaluating both Kepler
    /// states at the current time then lerping r,v is a chord between two drifted
    /// orbits and goes hyperbolic even when both ends are elliptical.
    /// Epoch stays the node so GetStateVectors(ke, now) coasts the intermediate orbit.
    /// </summary>
    static KeplerElements InterpolateOrbit(
        KeplerElements start, KeplerElements target, DateTime nodeTime, double f, double sgp)
    {
        var a = OrbitalMath.GetStateVectors3D(start, nodeTime);
        var b = OrbitalMath.GetStateVectors3D(target, nodeTime);
        var r = a.position + f * (b.position - a.position);
        var v = a.velocity + f * (b.velocity - a.velocity);
        return OrbitMath.KeplerFromPositionAndVelocity(sgp, r, v, nodeTime);
    }

    public static (Vector3 pos, Vector3 vel) GetRelativeState(Entity entity, DateTime atDateTime)
    {
        if (!entity.TryGetDataBlob<NewtonSimpleMoveDB>(out var db))
        {
            if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
            {
                var os = OrbitMath.GetStateVectors3D(orbit.GetElements(), atDateTime);
                return (os.position, os.velocity);
            }
            return (Vector3.Zero, Vector3.Zero);
        }
        var state = OrbitMath.GetStateVectors3D(db.CurrentTrajectory, atDateTime);
        if (!IsFiniteState(state) && db.ActionOnDateTime != atDateTime)
            state = OrbitMath.GetStateVectors3D(db.CurrentTrajectory, db.ActionOnDateTime);
        return (state.position, state.velocity);
    }
    public static (Vector3 pos, Vector3 vel) GetAbsoluteState(Entity entity, DateTime atDateTime)
    {
        var (pos, vel) = GetRelativeState(entity, atDateTime);
        if (entity.TryGetDataBlob<PositionDB>(out var posdb) && posdb.Parent != null)
        {
            pos += MoveMath.GetAbsoluteFuturePosition(posdb.Parent, atDateTime);
            vel += MoveMath.GetAbsoluteFutureVelocity(posdb.Parent, atDateTime);
        }
        return (pos, vel);
    }

    static bool IsFiniteState((Vector3 position, Vector3 velocity) state)
    {
        var r = state.position;
        if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Z)
            || !double.IsFinite(state.velocity.X) || !double.IsFinite(state.velocity.Y) || !double.IsFinite(state.velocity.Z))
            return false;
        double len = r.Length();
        return len >= 1 && len <= 1e14;
    }
}
using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;

namespace Pulsar4X.Movement;

/// <summary>
/// Flies a pass through the air (<see cref="AerobrakeDB"/>). Every point of it is an interrupt at its own instant, kept in the save with
/// the rest of the queue, so the pass is the same at any time step and nothing polls between passes.
/// </summary>
public class AerobrakeProcessor : IInstanceProcessor
{
    /// <summary>Points a pass is moved along by.</summary>
    const int Points = 16;

    /// <summary>
    /// Starts the pass of <paramref name="ship"/>, on its way down at the top of the air of <paramref name="body"/>, with a burn of
    /// <paramref name="burnMs"/> at its lowest point. False when it would not come out of the air again or would leave its limits: then
    /// nothing is changed.
    /// </summary>
    internal static bool Begin(Entity ship, Entity body, double burnMs, DateTime at)
    {
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent != body)
            return false;
        var state = OrbitMath.GetStateVectors(orbit, at);
        if (ArrivalCase.Of(ship, body, state.pos, state.Velocity) is not { } c)
            return false;
        var start = new ArcPoint(0, c.RadiusM, 0, c.UpMs, c.AlongMs, 0);
        var whole = DragArc.Fly(c.Air, c.Craft.BallisticKgM2, start, burnMs);
        if (!whole.Exits || !DragArc.Within(whole, c.Craft))
            return false;

        var flown = new List<ArcPoint>();
        DragArc.Fly(c.Air, c.Craft.BallisticKgM2, start, 0, flown, stopAtLowest: burnMs > 0);
        var ahead = Vector3.Normalise(state.Velocity - state.pos * (Vector3.Dot(state.pos, state.Velocity) / Vector3.Dot(state.pos, state.pos)));
        var outward = Vector3.Normalise(state.pos);
        var db = new AerobrakeDB { Body = body, EndsAtLowest = burnMs > 0, BurnMs = burnMs, HeatLimitWm2 = c.Craft.HeatFluxCapWm2 };
        for (int i = 0; i <= Points; i++)
        {
            var p = flown[(flown.Count - 1) * i / Points];
            var up = outward * Math.Cos(p.AngleRad) + ahead * Math.Sin(p.AngleRad);
            var along = ahead * Math.Cos(p.AngleRad) - outward * Math.Sin(p.AngleRad);
            db.Points.Add(new AerobrakePoint
            {
                At = at.AddSeconds(p.TimeS), Position = up * p.RadiusM, Velocity = up * p.UpMs + along * p.AlongMs, HeatFluxWm2 = p.HeatFluxWm2,
            });
        }
        ship.SetDataBlob(db);
        ship.Manager.ManagerSubpulses.AddEntityInterupt(db.Points[1].At, nameof(AerobrakeProcessor), ship);
        return true;
    }

    internal override void ProcessEntity(Entity ship, DateTime atDateTime)
    {
        if (!ship.TryGetDataBlob<AerobrakeDB>(out var db) || atDateTime < db.Points[db.Next].At)
            return;
        // A burn, a warp or a tow took the ship over: the pass is off.
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent != db.Body)
        {
            ship.RemoveDataBlob<AerobrakeDB>();
            return;
        }

        while (db.Next < db.Points.Count - 1 && db.Points[db.Next + 1].At <= atDateTime)
            db.Next++;
        var point = db.Points[db.Next];
        bool last = db.Next == db.Points.Count - 1;
        MoveTo(ship, db.Body, point.Position, point.Velocity, point.At);
        if (point.HeatFluxWm2 > 0)
            Pulsar4X.Damage.ShipFacing.SetHeading(ship, point.Velocity);
        if (!last)
        {
            db.Next++;
            ship.Manager.ManagerSubpulses.AddEntityInterupt(db.Points[db.Next].At, nameof(AerobrakeProcessor), ship);
            return;
        }

        if (db.EndsAtLowest)
        {
            // The lowest point: burn (unless it was called off), then fly the rest of the pass from here.
            if (db.BurnMs > 0)
                MoveTo(ship, db.Body, point.Position, point.Velocity - Vector3.Normalise(point.Velocity) * Pay(ship, db.BurnMs, atDateTime), point.At);
            if (Begin(ship, db.Body, 0, point.At))
                return;
        }
        ship.RemoveDataBlob<AerobrakeDB>();
        if (ship.HasDataBlob<ActionQueueDB>())
            ship.Manager.Game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor)).ProcessEntity(ship, atDateTime);
    }

    static void MoveTo(Entity ship, Entity body, Vector3 position, Vector3 velocity, DateTime at)
    {
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!body.TryGetDataBlob<MassVolumeDB>(out var bodyMass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        var orbit = OrbitDB.FromVector(body, mass.MassTotal, bodyMass.MassTotal, position, velocity, at);
        ship.SetDataBlob(orbit);
        MoveStateProcessor.ProcessForType(orbit, at);
    }

    // Takes the fuel of a burn of deltaV from the tank and returns the burn it bought.
    static double Pay(Entity ship, double deltaV, DateTime at)
    {
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust) || !ship.TryGetDataBlob<MassVolumeDB>(out var mass)
            || !ship.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var faction))
            return 0;
        deltaV = Math.Min(deltaV, thrust.DeltaV);
        double fuel = OrbitMath.TsiolkovskyFuelUse(mass.MassTotal, thrust.ExhaustVelocity, deltaV);
        CargoTransferProcessor.AddRemoveCargoMass(ship, faction.Data.CargoGoods.GetAny(thrust.FuelType)!, -fuel);
        ShipLogBook.Append(ship, at, ShipLogKind.Action, "Burn in the air, " + Stringify.Velocity(deltaV) + ".");
        return deltaV;
    }
}

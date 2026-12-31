using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Towing;

/// <summary>
/// One ship towing another hull (docs/design/towing.md): a ship or station of its own faction, or a wreck.
/// <list type="bullet">
/// <item>The towed hull has no orbit of its own. Its position's parent is the tug, so it goes where the tug goes, whatever moves it.</item>
/// <item>Its mass is on the tug (<see cref="MassVolumeDB.TowedMass"/>), so every burn, Δv and warp of the tug pays for both.</item>
/// <item>Let go, it is left on the tug's path: the same orbit, or parked where the tug is parked.</item>
/// </list>
/// Each refusal is null when the action can go ahead, else why not.
/// </summary>
public static class Tow
{
    public const string NoRig = "The ship has no working towing rig.";
    public const string AlreadyTowing = "The ship already has a hull in tow.";
    public const string NotTowable = "Only our own ships and stations, and wrecks, can be towed.";
    public const string NotHere = "That is not in this system.";
    public const string Self = "A ship cannot tow itself.";
    public const string TargetTows = "It has a hull in tow itself: let that go first.";
    public const string TargetUnderWay = "It is under way: it has to hold an orbit to be taken in tow.";
    public const string TugUnderWay = "The ship is under way: it has to hold an orbit to take a hull in tow.";
    public const string NotAlongside = "The ship is not alongside: move it there first.";
    public const string NothingInTow = "Nothing is in tow.";
    public const string InWarp = "Wait for the warp to end before letting go.";
    public const string CannotJump = "it has a hull in tow";

    /// <summary>Docked coupler gap between the pushing tug's nose and the towed hull's stern, m.</summary>
    public const double LineLength_m = 2;

    // ---------------- who tows whom ----------------

    /// <summary>The ship towing <paramref name="entity"/>, or null.</summary>
    public static Entity? TugOf(Entity? entity)
        => entity?.Manager != null && entity.TryGetDataBlob<TowedDB>(out var towed) && entity.Manager.TryGetEntityById(towed.TugId, out var tug) && tug.IsValid ? tug : null;

    /// <summary>The hull <paramref name="entity"/> has in tow, or null.</summary>
    public static Entity? TowedBy(Entity entity)
        => entity.TryGetDataBlob<TowingDB>(out var towing) && entity.Manager.TryGetEntityById(towing.TowedId, out var towed) && towed.IsValid ? towed : null;

    /// <summary>What the ship's working rigs hold together, kg, scaled by their health; 0 without one.</summary>
    public static double RatingOf(Entity ship)
        => ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            ? instances.AllComponents.Values
                .Where(p => p.Design != null && p.IsWorking && p.IsEnabled && p.Design.HasAttribute<TowAtb>())
                .Sum(p => p.Design.GetAttribute<TowAtb>().MaxMass_kg * p.HealthPercent)
            : 0;

    /// <summary>Mass of a hull with everything aboard, kg. Read from its stores: a hull with no engine does not keep its MassTotal up.</summary>
    public static double MassOf(Entity hull)
    {
        if (!hull.TryGetDataBlob<MassVolumeDB>(out var mass))
            return 0;
        return hull.TryGetDataBlob<CargoStorageDB>(out var cargo) ? mass.MassDry + cargo.TotalStoredMass : mass.MassTotal;
    }

    // ---------------- taking in tow ----------------

    /// <summary>Why <paramref name="tug"/> could not tow <paramref name="target"/> even alongside it, or null.</summary>
    public static string? Refusal(Entity tug, Entity target)
    {
        if (tug == target)
            return Self;
        if (TugOf(tug) is { } itsTug)
            return $"The ship is in tow behind {itsTug.GetName(tug.FactionOwnerID)}.";
        if (tug.HasDataBlob<TowingDB>())
            return AlreadyTowing;
        double rating = RatingOf(tug);
        if (rating <= 0)
            return NoRig;
        if (target.Manager != tug.Manager)
            return NotHere;
        if (!Wrecks.IsWreck(target) && !(target.HasDataBlob<ShipInfoDB>() && target.FactionOwnerID == tug.FactionOwnerID))
            return NotTowable;
        if (TugOf(target) is { } otherTug)
            return $"It is already in tow behind {otherTug.GetName(tug.FactionOwnerID)}.";
        if (target.HasDataBlob<TowingDB>())
            return TargetTows;
        double mass = MassOf(target);
        if (mass > rating)
            return $"It is too heavy: {Stringify.Mass(mass)}, and the ship's towing rig holds {Stringify.Mass(rating)}.";
        return null;
    }

    /// <summary>
    /// True when the ship is where a trip to the target would have brought it (<see cref="MovePlanner"/>'s own test), both of them
    /// round the same body or both parked at the same place.
    /// </summary>
    public static bool Alongside(Entity tug, Entity target, DateTime at)
        => !UnderWay(tug) && !UnderWay(target) && MovePlanner.EvaluateAlreadyThere(tug, target, at).Feasible;

    static bool UnderWay(Entity ship)
        => ship.HasDataBlob<NewtonMoveDB>() || ship.HasDataBlob<NewtonSimpleMoveDB>() || ship.HasDataBlob<WarpMovingDB>()
           || ship.HasDataBlob<LowThrustSpiralDB>();

    /// <summary>
    /// Takes <paramref name="target"/> in tow. The tug closes the last stretch of the rendezvous onto the target's own orbit (a
    /// station does not move), then the target gives up its orbit and its move orders. Returns why not when refused.
    /// </summary>
    public static string? Attach(Entity tug, Entity target, DateTime at)
    {
        if (Refusal(tug, target) is { } refusal)
            return refusal;
        if (UnderWay(target))
            return TargetUnderWay;
        if (UnderWay(tug))
            return TugUnderWay;
        if (!Alongside(tug, target, at))
            return NotAlongside;

        if (target.TryGetDataBlob<ActionQueueDB>(out var queue))
            foreach (var line in queue.ActionList.Where(l => !l.IsFinished && Stations.IsMovement(l)).ToList())
                GoalCancel.CancelLine(target, line, at);

        if (!tug.TryGetDataBlob<PositionDB>(out var tugPosition)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!target.TryGetDataBlob<PositionDB>(out var targetPosition)) throw new KeyNotFoundException(nameof(PositionDB));
        if (target.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent != null)
        {
            SetOrbit(tug, orbit.Parent, orbit.GetElements(), at);
            target.RemoveDataBlob<OrbitDB>();
        }
        else
        {
            if (tug.HasDataBlob<OrbitDB>())
                tug.RemoveDataBlob<OrbitDB>();
            Park(tugPosition, targetPosition.Parent, targetPosition.RelativePosition);
        }

        double line_m = LineLength_m + RadiusOf(tug) + RadiusOf(target);
        Park(targetPosition, tug, new Vector3(line_m, 0, 0));
        tug.SetDataBlob(new TowingDB(target.Id));
        target.SetDataBlob(new TowedDB(tug.Id));
        SetTowedMass(tug, MassOf(target));
        Report(tug, at, $"{tug.GetName(tug.FactionOwnerID)} has {target.GetName(tug.FactionOwnerID)} in tow.");
        return null;
    }

    // ---------------- letting go ----------------

    /// <summary>Why the owner cannot let the tow go now, or null. <paramref name="either"/> is the tug or the towed hull.</summary>
    public static string? ReleaseRefusal(Entity either)
    {
        var tug = TugOf(either) ?? either;
        if (!tug.HasDataBlob<TowingDB>())
            return NothingInTow;
        return tug.HasDataBlob<WarpMovingDB>() ? InWarp : null;
    }

    /// <summary>
    /// Parts the tow <paramref name="either"/> end is in, if any, and leaves the towed hull on the tug's path. Also called before
    /// either end leaves the system or the game, while the tug can still say where it is (<see cref="EntityManager"/>).
    /// </summary>
    public static void Release(Entity either, DateTime at, string? reason = null)
    {
        var tug = TugOf(either) ?? either;
        if (TowedBy(tug) is not { } towed)
            return;
        tug.RemoveDataBlob<TowingDB>();
        towed.RemoveDataBlob<TowedDB>();
        SetTowedMass(tug, 0);

        if (!tug.TryGetDataBlob<PositionDB>(out var tugPosition)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!towed.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        Park(position, tugPosition.Parent, tugPosition.RelativePosition);
        if (tug.TryGetDataBlob<OrbitDB>(out var orbit) && orbit.Parent != null)
            SetOrbit(towed, orbit.Parent, orbit.GetElements(), at);
        else if (tug.TryGetDataBlob<OrbitUpdateOftenDB>(out var often) && often.Parent != null)
            SetOrbit(towed, often.Parent, often.GetElements(), at);
        else if (tug.TryGetDataBlob<NewtonSimpleMoveDB>(out var burn))
            SetOrbit(towed, burn.SOIParent, burn.CurrentTrajectory, at);
        else if (tug.TryGetDataBlob<NewtonMoveDB>(out var thrust))
        {
            double sgp = GeneralMath.StandardGravitationalParameter(MassOf(towed) + thrust.ParentMass);
            SetOrbit(towed, thrust.SOIParent, OrbitMath.KeplerFromPositionAndVelocity(sgp, position.RelativePosition, thrust.CurrentVector_ms, at), at);
        }
        else if (tug.TryGetDataBlob<WarpMovingDB>(out var bubble))
            WarpMoveProcessor.DropFromBubble(towed, position.AbsolutePosition, bubble.SavedNewtonionVector, at);

        Report(tug, at, $"{tug.GetName(tug.FactionOwnerID)} let {towed.GetName(tug.FactionOwnerID)} go" + (reason == null ? "." : ": " + reason));
    }

    /// <summary>The tug's mass follows what it tows; the tow parts when its working rigs no longer hold that.</summary>
    internal static void Check(Entity tug, DateTime at)
    {
        if (TowedBy(tug) is not { } towed)
        {
            tug.RemoveDataBlob<TowingDB>();
            SetTowedMass(tug, 0);
            return;
        }
        double mass = MassOf(towed);
        double rating = RatingOf(tug);
        if (mass > rating)
            Release(tug, at, $"the towing rig holds {Stringify.Mass(rating)} and it is {Stringify.Mass(mass)}.");
        else if (tug.TryGetDataBlob<MassVolumeDB>(out var tugMass) && Math.Abs(tugMass.TowedMass - mass) > 0.5)
            SetTowedMass(tug, mass);
    }

    // ---------------- parts of the above ----------------

    static void SetTowedMass(Entity tug, double mass_kg)
    {
        if (!tug.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        mass.SetTowed(mass_kg);
        CargoTransferProcessor.UpdateMassFuelAndDeltaV(tug);
    }

    static void SetOrbit(Entity hull, Entity parent, KeplerElements elements, DateTime at)
    {
        hull.SetDataBlob(OrbitDB.FromKeplerElements(parent, MassOf(hull), elements, at));
        OrbitProcessor.ProcessEntity(hull, at);
    }

    static void Park(PositionDB position, Entity? parent, Vector3 relative)
    {
        position.SetParent(parent);
        position.RelativePosition = relative;
        position.MoveType = PositionDB.MoveTypes.None;
        position.Velocity = Vector2.Zero;
    }

    static double RadiusOf(Entity hull) => hull.TryGetDataBlob<MassVolumeDB>(out var mass) ? mass.RadiusInM : 0;

    static void Report(Entity tug, DateTime at, string text)
        => tug.Manager.Game.Events.Publish(Event.Create(EventType.TowReport, at, text, tug.FactionOwnerID, tug.Manager.ManagerID, tug.Id));
}

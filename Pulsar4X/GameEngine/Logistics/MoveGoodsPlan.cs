using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// One ship, one trip. Own warehouse to own warehouse. No market and no logistics office.
/// </summary>
public class MoveGoodsPlan : IGoalPlanner
{
    public GoalType Type => GoalType.MoveGoods;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        if (managedEntity.HasDataBlob<FleetDB>())
            return PlanResult.Fail("Move goods is one ship");
        if (!managedEntity.HasDataBlob<ShipInfoDB>())
            return PlanResult.Fail("Non supported entity");
        if (!managedEntity.HasDataBlob<CargoStorageDB>())
            return PlanResult.Fail("The ship has no cargo storage.", FailCause.Unit);

        if (managedEntity.TryGetDataBlob<GoalsDB>(out var goals)
            && GoalWeighting.ShouldInterruptForRefuel(goals, goal))
            return PlanResult.Fail("low on fuel");

        // A direct second plan while the transfer is queued must not complete the trip.
        if (TransferQueued(managedEntity, goal))
            return PlanResult.Continue(new List<EntityAction>());

        if (goal.MoveGoodsUnloaded)
            return PlanResult.Done(Leftover(goal));

        if (!TryColony(managedEntity, goal.SourceEntityId, out var source, out var reason)
            || !TryColony(managedEntity, goal.DestEntityId, out var dest, out reason))
            return PlanResult.Fail(reason);

        // The wake that sees a load must also hand the destination flight. An empty
        // continue would complete the goal on the next non-boundary wake.
        if (goal.MoveGoodsLeg == MoveGoodsLeg.Load && goal.MoveGoodsLines.Exists(line => line.Loaded > 0))
            goal.MoveGoodsLeg = MoveGoodsLeg.Unload;

        if (goal.MoveGoodsLeg == MoveGoodsLeg.Load)
            return PlanLoad(managedEntity, goal, source, dest);
        return PlanUnload(managedEntity, goal, dest);
    }

    static PlanResult PlanLoad(Entity ship, Goal goal, Entity source, Entity dest)
    {
        if (SurfaceLaunch.NoSpaceportReason(source, ship, ship.FactionOwnerID) is { } noLift)
            return PlanResult.Fail(noLift);
        if (!MarketExchangeAction.InRange(ship, source))
        {
            if (!TryMoveIntoRange(ship, source, out var moves, out var reason, goal))
                return PlanResult.Fail(string.IsNullOrEmpty(reason) ? "out of range" : reason, FailCause.Unreachable);
            return PlanResult.Continue(moves);
        }

        // Cargo drop pods 1222: goods for a colony they cannot otherwise land on go packed, asked or not.
        var clamped = ClampLines(source, ship, goal.MoveGoodsLines, useLoaded: false, pack: goal.PackInDropPods || DropPods.PacksFor(ship, dest));
        if (clamped.Count == 0)
            return PlanResult.Fail("nothing to load");

        var (primary, secondary) = CargoTransferOrder.CreateLoadPair(ship.FactionOwnerID, ship, source, clamped);
        if (ship.Manager?.Game == null || !ship.Manager.Game.OrderHandler.HandleOrder(secondary))
        {
            primary.Stop(ship.StarSysDateTime);
            return PlanResult.Fail("nothing to load");
        }

        NoteMoved(primary, goal.MoveGoodsLines, loading: true);
        if (!goal.MoveGoodsLines.Exists(line => line.Loaded > 0))
        {
            primary.Stop(ship.StarSysDateTime);
            return PlanResult.Fail("nothing to load");
        }

        // Concurrent transfers 1222: top the tank off beside the load; the trip waits for both.
        var plan = new List<EntityAction> { primary };
        if (FuelTopOff.Start(ship, source, FuelTopOff.ItemsOf(clamped)) is { } fuel)
            plan.Add(fuel);
        return PlanResult.Continue(plan, "Loading");
    }

    static PlanResult PlanUnload(Entity ship, Goal goal, Entity dest)
    {
        // Prefab drop pods 1219: drop pods alone need no Spaceport or shuttles that reach, only a low enough orbit.
        bool podsOnly = AboardAreDropPods(ship, goal.MoveGoodsLines);
        if (!podsOnly && SurfaceLaunch.NoSpaceportReason(ship, dest, ship.FactionOwnerID) is { } noLanding)
            return PlanResult.Fail(noLanding);
        if (!MarketExchangeAction.InRange(ship, dest) && !(podsOnly && DropPods.CanDrop(ship, dest)))
        {
            if (!TryMoveIntoRange(ship, dest, out var moves, out var reason, goal))
                return PlanResult.Fail(podsOnly && DropPods.WhyNot(ship, dest, ship.FactionOwnerID) is { } podReason ? podReason
                    : string.IsNullOrEmpty(reason) ? "out of range" : reason, FailCause.Unreachable);
            return PlanResult.Continue(moves);
        }

        var clamped = ClampLines(ship, dest, goal.MoveGoodsLines, useLoaded: true);
        if (clamped.Count == 0)
            return PlanResult.Fail("no place to unload");

        var signed = new List<(ICargoable item, long amount)>(clamped.Count);
        foreach (var (item, amount) in clamped)
            signed.Add((item, -amount));

        var (primary, secondary) = CargoTransferOrder.CreateUnloadPair(ship.FactionOwnerID, ship, dest, signed);
        if (ship.Manager?.Game == null || !ship.Manager.Game.OrderHandler.HandleOrder(secondary))
        {
            primary.Stop(ship.StarSysDateTime);
            return PlanResult.Fail("no place to unload");
        }

        NoteMoved(primary, goal.MoveGoodsLines, loading: false);
        if (!goal.MoveGoodsLines.Exists(line => line.Delivered > 0))
        {
            primary.Stop(ship.StarSysDateTime);
            return PlanResult.Fail("no place to unload");
        }

        goal.MoveGoodsUnloaded = true;
        // Concurrent transfers 1222: top the tank off beside the unload.
        var plan = new List<EntityAction> { primary };
        if (FuelTopOff.Start(ship, dest, FuelTopOff.ItemsOf(clamped)) is { } fuel)
            plan.Add(fuel);
        return PlanResult.Continue(plan, "Unloading");
    }

    /// <summary>
    /// True when every line still to deliver is a drop pod (a prefab facility, or goods packed in drop pods), and there is at least one.
    /// <paramref name="useLoaded"/>: what is aboard of what was loaded, as in <see cref="ClampLines"/>; else what is requested.
    /// </summary>
    internal static bool AboardAreDropPods(Entity ship, IReadOnlyList<MoveGoodsLine> lines, bool useLoaded = true)
    {
        bool any = false;
        foreach (var line in lines)
        {
            long left = useLoaded ? line.Loaded - line.Delivered : line.Requested;
            if (left <= 0 || line.ItemId == 0)
                continue;
            if (!line.Packed && (!TryCargo(ship, line.ItemId, out var cargo) || !DropPods.IsDropPod(cargo)))
                return false;
            any = true;
        }
        return any;
    }

    static bool TransferQueued(Entity ship, Goal goal)
    {
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return false;
        foreach (var action in queue.ActionsFor(goal))
        {
            if (action is CargoTransferOrder
                && action.Status is not (ActionStatus.Succeeded or ActionStatus.Failed))
                return true;
        }
        return false;
    }

    internal static string Leftover(Goal goal)
    {
        long leftSource = 0;
        long leftAboard = 0;
        foreach (var line in goal.MoveGoodsLines)
        {
            leftSource += Math.Max(0, line.Requested - line.Loaded);
            leftAboard += Math.Max(0, line.Loaded - line.Delivered);
        }
        return $"{leftSource} left at the source, {leftAboard} left aboard";
    }

    /// <summary>
    /// Same approach as a fuel buy. Spawn orbit sits just outside cargo range, so drop to low orbit
    /// when movement has nothing left to fly. Another system takes one jump leg.
    /// </summary>
    internal static bool TryMoveIntoRange(Entity ship, Entity colony, out List<EntityAction> moves, out string reason, Goal goal = null)
    {
        moves = new List<EntityAction>();
        reason = "";

        if (colony.Manager != null && ship.Manager != null && colony.Manager != ship.Manager)
        {
            var leg = JumpRoute.LegToward(ship, colony, goal);
            if (leg.Status == GoalStatus.Failed || leg.Actions == null || leg.Actions.Count == 0)
            {
                reason = string.IsNullOrEmpty(leg.Message) ? "no path" : leg.Message;
                return false;
            }
            moves = new List<EntityAction>(leg.Actions);
            return true;
        }

        if (!MovePlanner.TryBuildMoveActions(ship, colony, out moves, out reason, goal))
            return false;
        if (moves.Count > 0)
            return true;

        var body = colony;
        if (colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            body = info.PlanetEntity;
        if (ship.GetSOIParentEntity() != body)
        {
            reason = string.IsNullOrEmpty(reason) ? "out of range" : reason;
            return false;
        }

        double parking = OrbitMath.LowOrbitRadius(body);
        if (!ChangeOrbitalAltitudeAction.TryPlanBurns(ship, parking, ship.StarSysDateTime, out var burns, out var burnReason)
            || burns.Count == 0)
        {
            reason = string.IsNullOrEmpty(burnReason) ? "out of range" : burnReason;
            return false;
        }

        moves = new List<EntityAction>
        {
            ChangeOrbitalAltitudeAction.CreateCommand(ship, parking, ship.StarSysDateTime),
        };
        return true;
    }

    internal static bool TryColony(Entity ship, int id, out Entity colony, out string reason)
    {
        colony = null!;
        reason = "";
        if (ship.Manager == null || !ship.Manager.TryGetGlobalEntityById(id, out colony))
        {
            reason = "the colony is gone.";
            return false;
        }
        if (!colony.HasDataBlob<ColonyInfoDB>() || !colony.HasDataBlob<CargoStorageDB>())
        {
            reason = "The colony has no warehouse.";
            return false;
        }
        if (colony.FactionOwnerID != ship.FactionOwnerID)
        {
            reason = "The colony is not yours.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Earlier lines get the hold first. Free volume does not shrink inside one constructor call,
    /// so this clamps the batch before escrow. A zero volume per unit takes nothing.
    /// <para>Cargo drop pods 1219: the lines count goods' units. A <see cref="MoveGoodsLine.Packed"/> line is taken from the source's
    /// packed goods in whole packs (rounded up), and unpacks at a colony whatever its room. With <paramref name="pack"/>, goods that can
    /// be packed (<see cref="PackedCargo.CanPack"/>) going aboard a ship are picked as packs, whole packs within the stock, as the
    /// Create Transfer box packs them.</para>
    /// </summary>
    internal static List<(ICargoable item, long amount)> ClampLines(
        Entity source, Entity receiver, IReadOnlyList<MoveGoodsLine> lines, bool useLoaded, bool pack = false)
    {
        var picked = new List<(ICargoable item, long amount)>();
        if (!source.TryGetDataBlob<CargoStorageDB>(out var fromStore)
            || !receiver.TryGetDataBlob<CargoStorageDB>(out var toStore))
            return picked;

        var room = new Dictionary<string, double>();
        foreach (var line in lines)
        {
            long cap = useLoaded ? Math.Max(0, line.Loaded - line.Delivered) : line.Requested;
            if (cap <= 0 || line.ItemId == 0)
                continue;
            if (line.Packed && PackedCargo.In(fromStore, line.ItemId) is { } aboard)
            {
                long packs = Math.Min((cap + aboard.UnitsPerPack - 1) / aboard.UnitsPerPack, Math.Max(0, fromStore.GetUnitsStored(aboard, false)));
                long packsOut = DropPods.UnpacksOn(aboard, receiver) ? packs : Fit(toStore, aboard, room, packs);
                if (packsOut > 0)
                    picked.Add((aboard, packsOut));
                continue;
            }
            if (!TryCargo(source, line.ItemId, out var cargo) || cargo.VolumePerUnit <= 0)
                continue;
            long stock = fromStore.GetUnitsStored(cargo, false);
            // Prefab drop pods 1219: a drop-pod facility a colony has no room for sets itself up there or lands packed beside it.
            long want = Math.Min(cap, Math.Max(0, stock));
            if (pack && PackedCargo.CanPack(cargo) && !receiver.HasDataBlob<ColonyInfoDB>())
            {
                var packed = PackedCargo.In(toStore, cargo) ?? new PackedCargo(cargo);
                var (packs, _) = DropPodPacking.Packed(want, stock, cargo.MassPerUnit);
                long fit = Fit(toStore, packed, room, packs);
                if (fit > 0)
                    picked.Add((packed, fit));
                continue;
            }
            long take = DropPods.DeploysOn(cargo, receiver) ? Math.Max(Fit(toStore, cargo, room, want), want) : Fit(toStore, cargo, room, want);
            if (take > 0)
                picked.Add((cargo, take));
        }
        return picked;
    }

    static long Fit(CargoStorageDB receiver, ICargoable cargo, Dictionary<string, double> room, long want)
    {
        if (want <= 0 || cargo.VolumePerUnit <= 0)
            return 0;
        if (!receiver.TypeStores.ContainsKey(cargo.CargoTypeID))
            return 0;
        if (!room.TryGetValue(cargo.CargoTypeID, out var left))
        {
            left = receiver.GetFreeVolume(cargo);
            room[cargo.CargoTypeID] = left;
        }
        long byVolume = left <= 0 ? 0 : (long)Math.Floor(left / cargo.VolumePerUnit);
        long byStore = Math.Max(0, receiver.GetFreeUnitSpace(cargo));
        long take = Math.Min(want, Math.Min(byVolume, byStore));
        room[cargo.CargoTypeID] = left - take * cargo.VolumePerUnit;
        return take;
    }

    internal static bool TryCargo(Entity entity, int itemId, out ICargoable cargo)
    {
        cargo = null!;
        if (!entity.TryGetDataBlob<CargoStorageDB>(out var storage))
            return false;
        foreach (var store in storage.TypeStores.Values)
        {
            if (store.GetCargoables().TryGetValue(itemId, out var found))
            {
                cargo = found;
                return true;
            }
        }
        return false;
    }

    /// <summary>Cargo drop pods 1219: packs are counted as the goods they hold, and a load that packed marks the line <see cref="MoveGoodsLine.Packed"/>.</summary>
    internal static void NoteMoved(CargoTransferOrder order, List<MoveGoodsLine> lines, bool loading)
    {
        foreach (var line in lines)
        {
            long moved = order.TakenGoods(line.ItemId, out bool packed);
            if (loading)
            {
                line.Loaded = moved;
                line.Packed = packed;
            }
            else
                line.Delivered = moved;
        }
    }

    internal static List<MoveGoodsLine> CopyLines(IReadOnlyList<MoveGoodsLine> lines)
    {
        var copy = new List<MoveGoodsLine>(lines.Count);
        foreach (var line in lines)
        {
            copy.Add(new MoveGoodsLine
            {
                ItemId = line.ItemId,
                Requested = line.Requested,
                Loaded = line.Loaded,
                Delivered = line.Delivered,
                Packed = line.Packed,
            });
        }
        return copy;
    }
}

/// <summary>
/// The fleet does not fly. One free captained cargo ship takes the whole list.
/// </summary>
public class FleetMoveGoodsPlan : IGoalPlanner
{
    public GoalType Type => GoalType.FleetMoveGoods;

    public PlanResult Plan(Entity managedEntity, Goal goal, DateTime atDateTime)
    {
        if (!managedEntity.TryGetDataBlob<FleetDB>(out var fleet))
            return PlanResult.Fail("We have no subordinates to manage");

        if (managedEntity.TryGetDataBlob<GoalsDB>(out var goals)
            && GoalWeighting.ShouldInterruptForRefuel(goals, goal))
            return PlanResult.Fail("low on fuel");

        Goal done = null;
        foreach (var child in fleet.Children)
        {
            if (!child.TryGetDataBlob<GoalsDB>(out var childGoals) || childGoals.ActiveGoal == null)
                continue;
            var active = childGoals.ActiveGoal;
            if (active.ParentGoalId != goal.Id)
                continue;
            if (active.Status == GoalStatus.Failed)
                return PlanResult.Continue(new List<(Entity, Goal)>());
            if (active.Status != GoalStatus.Completed)
                return PlanResult.Continue(new List<(Entity, Goal)>());
            done = active;
        }
        if (done != null)
            return PlanResult.Done(string.IsNullOrEmpty(done.Message) ? MoveGoodsPlan.Leftover(done) : done.Message);

        if (!MoveGoodsPlan.TryColony(managedEntity, goal.SourceEntityId, out var source, out var reason)
            || !MoveGoodsPlan.TryColony(managedEntity, goal.DestEntityId, out var dest, out reason))
            return PlanResult.Fail(reason);

        bool anyShip = false;
        bool anyCargoHull = false;
        Entity best = null;
        double bestDistance = double.MaxValue;
        foreach (var child in fleet.Children)
        {
            if (!child.HasDataBlob<ShipInfoDB>())
                continue;
            anyShip = true;
            bool drive = child.HasDataBlob<WarpAbilityDB>() || child.HasDataBlob<NewtonThrustAbilityDB>();
            if (!child.HasDataBlob<CargoStorageDB>() || !drive)
                continue;
            anyCargoHull = true;
            if (!CommandGate.TakesLogisticsHandDown(child, managedEntity))
                continue;
            if (FleetChildDuty.WorkingThisGoal(child, goal) || FleetChildDuty.BusyWithOwnWork(child, goal))
                continue;
            if (!JumpRoute.CanReach(child, source) || !JumpRoute.CanReach(child, dest))
                continue;

            double distance = MarketRun.DistanceMeters(child, source);
            if (best != null && (distance > bestDistance || (distance == bestDistance && child.Id > best.Id)))
                continue;
            best = child;
            bestDistance = distance;
        }

        if (!anyShip || !anyCargoHull)
            return PlanResult.Fail("We have no subordinates to manage");
        if (best == null)
            return PlanResult.Fail("no ship");

        var childGoal = new Goal(GoalType.MoveGoods)
        {
            Name = "Move goods",
            ParentGoalId = goal.Id,
            SourceEntityId = source.Id,
            DestEntityId = dest.Id,
            MoveGoodsLines = MoveGoodsPlan.CopyLines(goal.MoveGoodsLines),
            PackInDropPods = goal.PackInDropPods,
        };
        return PlanResult.Continue(new List<(Entity, Goal)> { (best, childGoal) });
    }
}

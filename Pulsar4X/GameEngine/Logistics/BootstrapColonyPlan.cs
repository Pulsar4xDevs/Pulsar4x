using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Logistics;

/// <summary>
/// One captained ship carries finished crates from one colony to another and its Construction Bay
/// mounts them there from its own hold. Nothing is unloaded. Every plan reads the world, so a re-plan
/// after any finished leg picks up where the ship is: load, fly, mount, done.
/// </summary>
public class BootstrapColonyPlan : IGoalPlanner
{
    public GoalType Type => GoalType.BootstrapColony;

    public PlanResult Plan(Entity ship, Goal goal, DateTime atDateTime)
    {
        if (ship.HasDataBlob<FleetDB>())
            return PlanResult.Fail("Bootstrap colony is one ship");
        if (!ship.HasDataBlob<ShipInfoDB>())
            return PlanResult.Fail("Non supported entity");
        if (!ship.TryGetDataBlob<LocalConstructionDB>(out var bay) || bay.PointsPerDay <= 0)
            return PlanResult.Fail("The ship has no Construction Bay.");
        if (!ship.HasDataBlob<CargoStorageDB>())
            return PlanResult.Fail("The ship has no cargo storage.");
        if (!ship.HasDataBlob<WarpAbilityDB>() && !ship.HasDataBlob<NewtonThrustAbilityDB>())
            return PlanResult.Fail("The ship has no drive.");

        // A direct second plan while a leg is queued must not finish the goal or double a load.
        // This runs before the fuel check so a ship that is mounting holds station.
        if (LegQueued(ship, goal))
            return PlanResult.Continue(new List<EntityAction>());

        if (ship.TryGetDataBlob<GoalsDB>(out var goals)
            && GoalWeighting.ShouldInterruptForRefuel(goals, goal))
            return PlanResult.Fail("low on fuel");

        if (!MoveGoodsPlan.TryColony(ship, goal.SourceEntityId, out var source, out var reason)
            || !MoveGoodsPlan.TryColony(ship, goal.DestEntityId, out var dest, out reason))
            return PlanResult.Fail(reason);
        if (source.Id == dest.Id)
            return PlanResult.Fail("Pick two different colonies.");
        if (NeverReaches(dest))
            return PlanResult.Fail(LocalConstructionProcessor.BayNeedsSpaceport(dest.GetName(ship.FactionOwnerID)));

        // A fleet Bootstrap trip names one sealed package instead of picking crates itself.
        if (!string.IsNullOrEmpty(goal.CargoId))
            return PlanPackage(ship, goal, source, dest);

        if (goal.BootstrapCrateIds.Count == 0 && !TryPick(ship, source, goal, out reason))
            return PlanResult.Fail(reason);

        var atSource = new List<MoveGoodsLine>();
        var aboard = new List<int>();
        int mounted = 0;
        foreach (int id in goal.BootstrapCrateIds)
        {
            if (MountFromHoldAction.Mounted(dest, id))
                mounted++;
            else if (MountFromHoldAction.TryAboard(ship, id, out _))
                aboard.Add(id);
            else if (MountFromHoldAction.TryAboard(source, id, out _))
                atSource.Add(new MoveGoodsLine { ItemId = id, Requested = 1 });
            else
                return PlanResult.Fail("A crate is gone from the source and the hold.");
        }

        if (mounted == goal.BootstrapCrateIds.Count)
            return PlanResult.Done($"Mounted {mounted} {(mounted == 1 ? "crate" : "crates")}");

        if (atSource.Count > 0)
            return PlanLoad(ship, source, atSource, goal);

        if (!MountFromHoldAction.InRange(ship, dest))
            return MoveIntoMountRange(ship, dest, goal);

        return PlanResult.Continue(
            new List<EntityAction> { MountFromHoldAction.Create(ship, dest.Id, aboard) },
            "Mounting crates");
    }

    /// <summary>
    /// A trip for one sealed crate package (decisions 15 and 16). The ship loads whole crate lines, flies to the
    /// destination and its own Construction Bay mounts them from the hold. A mounted crate counts as delivered on the line.
    /// Reads the world on every plan, like the single-ship order.
    /// </summary>
    static PlanResult PlanPackage(Entity ship, Goal goal, Entity source, Entity dest)
    {
        if (!ShipmentBook.TryFind(source, goal.CargoId, out var shipment))
            return PlanResult.Done("package closed");

        // A crate the bay has mounted counts as arrived.
        ShipmentBook.Unpack(dest, shipment);

        var aboard = new List<int>();
        bool carried = false;
        foreach (var line in shipment.Lines)
        {
            if (!line.Released || line.CarrierId != ship.Id)
                continue;
            carried = true;
            if (line.Arrived)
                continue;
            if (line.Held is ComponentInstance crate && MountFromHoldAction.TryAboard(ship, crate.ID, out _))
                aboard.Add(crate.ID);
            else
                return PlanResult.Fail("A crate is gone from the hold.");
        }

        if (aboard.Count > 0)
        {
            if (!MountFromHoldAction.InRange(ship, dest))
                return MoveIntoMountRange(ship, dest, goal);
            return PlanResult.Continue(
                new List<EntityAction> { MountFromHoldAction.Create(ship, dest.Id, aboard) },
                "Mounting crates");
        }

        // One trip: what this ship carried is mounted, so the fleet hands the rest to a free ship.
        if (carried)
            return PlanResult.Done("Mounted the crates");
        if (!shipment.Lines.Any(line => !line.Released))
            return PlanResult.Done("nothing left to load");
        return DeliverShipmentPlan.PlanLoad(ship, goal, source, shipment);
    }

    /// <summary>
    /// Construction bay seeding 1219: the bay's team must get down to the colony and back up. The ship moves closer, and fails with
    /// why when it cannot get close enough.
    /// </summary>
    static PlanResult MoveIntoMountRange(Entity ship, Entity dest, Goal goal)
    {
        string? blocked = LocalConstructionProcessor.MountBlockedReason(ship, dest, ship.FactionOwnerID);
        if (MoveGoodsPlan.TryMoveIntoRange(ship, dest, out var moves, out var why, goal) && moves.Count > 0)
            return PlanResult.Continue(moves);
        // Over the colony's own body the bay's reason says what to change; on the way there, the move's own reason does.
        bool over = SurfaceLaunch.SurfaceBodyOf(dest) is { } body && ship.GetSOIParentEntity() == body;
        if (blocked != null && (over || string.IsNullOrEmpty(why)))
            return PlanResult.Fail(blocked);
        return PlanResult.Fail(string.IsNullOrEmpty(why) ? "The colony is out of transfer range." : why);
    }

    /// <summary>
    /// True when <paramref name="dest"/> is on a body that only a Spaceport lifts off, and nothing on the colony lifts even to the lowest
    /// orbit (the climb, <see cref="SurfaceLaunch.LaunchDv_mps"/>): no orbit helps a Construction Bay's team get back up.
    /// </summary>
    internal static bool NeverReaches(Entity dest)
    {
        if (SurfaceLaunch.SurfaceBodyOf(dest) is not { } body || !SurfaceLaunch.NeedsSpaceport(body))
            return false;
        return !(dest.TryGetDataBlob<CargoStorageDB>(out var ground) && ground.RateAt(SurfaceLaunch.LaunchDv_mps(body)) > 0);
    }

    static PlanResult PlanLoad(Entity ship, Entity source, List<MoveGoodsLine> lines, Goal goal)
    {
        if (!MarketExchangeAction.InRange(ship, source))
        {
            if (!MoveGoodsPlan.TryMoveIntoRange(ship, source, out var moves, out var reason, goal))
                return PlanResult.Fail(string.IsNullOrEmpty(reason) ? "out of range" : reason, FailCause.Unreachable);
            return PlanResult.Continue(moves);
        }

        // One trip. Crates that do not all fit the hold fail the goal and are not split.
        if (MoveGoodsPlan.ClampLines(source, ship, lines, useLoaded: false).Count < lines.Count)
            return PlanResult.Fail("doesn't fit hold");

        return PlanResult.Continue(
            new List<EntityAction> { LoadGoodsAction.Create(ship, source.Id, 0, lines, plotDestination: false) },
            "Loading crates");
    }

    /// <summary>
    /// Choose crate instances once, ship's hold first, then the source warehouse. Later plans follow
    /// these ids, so Done counts only what this goal picked.
    /// </summary>
    static bool TryPick(Entity ship, Entity source, Goal goal, out string reason)
    {
        reason = "";
        if (goal.BootstrapCrates.Count == 0)
        {
            reason = "Nothing to build.";
            return false;
        }
        if (!ship.Manager.Game.Factions.TryGetValue(ship.FactionOwnerID, out var faction)
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
        {
            reason = "The ship has no faction.";
            return false;
        }

        var picked = new List<int>();
        foreach (var line in goal.BootstrapCrates)
        {
            if (!info.ComponentDesigns.TryGetValue(line.DesignId, out var design))
            {
                reason = $"Unknown design {line.DesignId}.";
                return false;
            }
            if (!LocalConstructionJob.IsCrate(design))
            {
                reason = $"{design.Name} is not a crate-able facility.";
                return false;
            }

            int found = 0;
            foreach (var holder in new[] { ship, source })
            {
                foreach (var crate in CratesOf(holder, line.DesignId))
                {
                    if (found >= line.Count)
                        break;
                    if (picked.Contains(crate.ID))
                        continue;
                    picked.Add(crate.ID);
                    found++;
                }
            }
            if (found < line.Count)
            {
                reason = $"no finished crates of {design.Name} at source";
                return false;
            }
        }

        goal.BootstrapCrateIds = picked;
        return true;
    }

    internal static List<ComponentInstance> CratesOf(Entity holder, string designId)
    {
        var found = new List<ComponentInstance>();
        if (!holder.TryGetDataBlob<CargoStorageDB>(out var storage))
            return found;
        foreach (var store in storage.TypeStores.Values)
        {
            foreach (var cargo in store.GetCargoables().Values)
            {
                if (cargo is ComponentInstance crate
                    && crate.Design.UniqueID == designId
                    && storage.GetUnitsStored(crate, false) >= 1)
                    found.Add(crate);
            }
        }
        return found;
    }

    static bool LegQueued(Entity ship, Goal goal)
    {
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var queue))
            return false;
        foreach (var action in queue.ActionsFor(goal))
        {
            if ((action is LoadGoodsAction or MountFromHoldAction or CargoTransferOrder)
                && action.Status is not (ActionStatus.Succeeded or ActionStatus.Failed))
                return true;
        }
        return false;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Names;
using Pulsar4X.Extensions;
using Pulsar4X.Logistics;

namespace Pulsar4X.Storage;

/// <summary>
/// Releases a cargo transfer whose other half is gone, or whose supplier half started long
/// before the ship could be there.
///
/// A transfer is two orders sharing one <see cref="CargoTransferDataDB"/>: escrow is taken at
/// creation and is given back only by a finish or by <see cref="CargoTransferOrder.Stop"/>. An
/// entity has a single <see cref="CargoTransferDB"/> and a blocking transfer lane, so a half that
/// never finishes also stops every later transfer on that entity (a colony then loads a second
/// ship only at the ship's own rate, because the colony's half never starts).
///
/// Two ways a half is left behind:
/// <list type="bullet">
/// <item>The other half was removed without Stop (a goal cleared, an entity destroyed, an older
/// build). <see cref="ReleaseOnDrop"/> stops that at the source; <see cref="Sweep"/> recovers
/// what older saves already hold.</item>
/// <item>The refuel planner used to submit the supplier's half at planning time, so a colony held
/// a running transfer, its escrow and its lane for the length of the ship's trip. The planner
/// no longer does; <see cref="Sweep"/> frees the slot in a save that has one, and the ship's goal
/// builds a fresh pair when it arrives.</item>
/// </list>
/// Nothing here is saved state. A case must be seen on two sweeps at least
/// <see cref="Confirm"/> apart before anything is released, so an order being enqueued on the
/// other thread is never taken for an orphan.
/// </summary>
static class CargoTransferOrphans
{
    internal static readonly TimeSpan Confirm = TimeSpan.FromMinutes(5);

    /// <summary>When each entity first saw this transfer as releasable. Both halves share one data
    /// object, so one side's healthy verdict must not wipe the other side's sighting.</summary>
    sealed class Seen
    {
        public readonly Dictionary<int, DateTime> At = new();
    }

    static readonly ConditionalWeakTable<CargoTransferDataDB, Seen> Pending = new();

    /// <summary>
    /// A goal's lines are being dropped from the queue. Cargo lines that are not finished give
    /// their escrow back and take the other half with them first.
    /// </summary>
    internal static void ReleaseOnDrop(EntityAction action, DateTime at)
    {
        if (action.Status == ActionStatus.Succeeded)
            return;
        if (action is CargoTransferOrder or LoadGoodsAction or UnloadGoodsAction)
            action.Stop(at);
    }

    /// <summary>Sweep one entity's own transfers. Runs from the action queue pass.</summary>
    internal static void Sweep(Entity entity, DateTime at)
    {
        if (!entity.TryGetDataBlob<CargoStorageDB>(out var store) || store.EscroItems.Count == 0)
            return;
        entity.TryGetDataBlob<ActionQueueDB>(out var queue);

        foreach (var data in store.EscroItems.ToArray())
        {
            Pending.TryGetValue(data, out var seen);
            if (!Judge(entity, queue, data, at, out var mine, out var why))
            {
                seen?.At.Remove(entity.Id);
                continue;
            }

            if (seen == null)
            {
                seen = new Seen();
                Pending.Add(data, seen);
            }
            if (!seen.At.TryGetValue(entity.Id, out var first))
            {
                seen.At[entity.Id] = at;
                continue;
            }
            if (at - first < Confirm)
                continue;

            seen.At.Remove(entity.Id);
            Release(entity, queue, data, mine, why, at);
        }
    }

    /// <summary>True when this transfer should be released.</summary>
    static bool Judge(Entity entity, ActionQueueDB? queue, CargoTransferDataDB data, DateTime at,
        out CargoTransferOrder? mine, out string why)
    {
        mine = null;
        why = "";
        if (data.EscrowReturned)
            return false;

        var partner = data.PrimaryEntity?.Id == entity.Id ? data.SecondaryEntity : data.PrimaryEntity;
        mine = queue == null ? null : Direct(queue, data);
        bool mineHeld = mine != null || (queue != null && HasGoodsAction(queue));

        bool partnerAlive = partner != null && partner.IsValid && partner.Manager != null;
        ActionQueueDB? partnerQueue = null;
        if (partnerAlive)
            partner!.TryGetDataBlob(out partnerQueue);
        var theirs = partnerQueue == null ? null : Direct(partnerQueue, data);
        bool theirsHeld = theirs != null || (partnerQueue != null && HasGoodsAction(partnerQueue));

        // Neither side holds it: only the escrow is left.
        if (!mineHeld && !theirsHeld)
        {
            why = "nobody holds it";
            return true;
        }

        // The other half is gone. Only a plain transfer order is cancelled here; a load or
        // unload action owns its ship order and ends itself.
        if (mine != null && !theirsHeld)
        {
            why = "the other side is gone";
            return true;
        }

        // The supplier's half is running, the ship's half is still queued and the ship cannot
        // be in range: the supplier has been holding its slot for a trip. The ship's goal builds
        // the pair again at arrival, so only a goal-driven half is dropped.
        if (mine is { IsRunning: true, IsPrimaryEntity: false }
            && theirs is { IsRunning: false } && theirs.ParentGoalId.Length > 0
            && !InRange(data, entity, partner))
        {
            why = "queued before the ship could arrive";
            return true;
        }

        return false;
    }

    static void Release(Entity entity, ActionQueueDB? queue, CargoTransferDataDB data,
        CargoTransferOrder? mine, string why, DateTime at)
    {
        var partner = data.PrimaryEntity?.Id == entity.Id ? data.SecondaryEntity : data.PrimaryEntity;
        if (mine != null && queue != null)
        {
            mine.Stop(at);              // escrow back, partner's order removed
            queue.ActionList.Remove(mine);
        }
        else
        {
            data.ReturnEscrow();
        }

        if (partner is { IsValid: true } && partner.TryGetDataBlob<Pulsar4X.Ships.ShipInfoDB>(out _))
        {
            string place = entity.GetName(partner.FactionOwnerID);
            ShipLogBook.Append(partner, at, ShipLogKind.Action,
                $"Released the cargo transfer with {place} ({why}).");
        }
    }

    static bool InRange(CargoTransferDataDB data, Entity a, Entity? b)
    {
        if (b == null)
            return false;
        double dv = CargoTransferProcessor.CalcDVDifference_m(a, b);
        double range = 0;
        if (a.TryGetDataBlob<CargoStorageDB>(out var sa))
            range = Math.Max(range, sa.TransferRangeDv_mps);
        if (b.TryGetDataBlob<CargoStorageDB>(out var sb))
            range = Math.Max(range, sb.TransferRangeDv_mps);
        return dv <= range;
    }

    static CargoTransferOrder? Direct(ActionQueueDB queue, CargoTransferDataDB data)
    {
        foreach (var action in queue.ActionList)
        {
            if (action is CargoTransferOrder order && order.HasData(data))
                return order;
        }
        return null;
    }

    static bool HasGoodsAction(ActionQueueDB queue)
    {
        foreach (var action in queue.ActionList)
        {
            if (action is LoadGoodsAction or UnloadGoodsAction
                && action.Status is not (ActionStatus.Succeeded or ActionStatus.Failed))
                return true;
        }
        return false;
    }
}

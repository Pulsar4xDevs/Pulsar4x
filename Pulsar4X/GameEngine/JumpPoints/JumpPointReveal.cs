using System;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Messaging;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// Gives one faction a jump that already exists. A grav hit and an intel sale both call this.
/// Does not roll, does not hide survey pins, and does not move the gate.
/// <para>Finding a point does not reveal the system it leads to: the faction's first ship through does
/// (<see cref="Transited"/>). Until then the point "leads to an unexplored star". A far system the faction already
/// knows (it went there another way, or came from there) is shown at once.</para>
/// </summary>
public static class JumpPointReveal
{
    public static void Grant(Game game, int factionId, Entity jumpEntity, DateTime at)
    {
        if (game == null || jumpEntity == null || !jumpEntity.IsValid)
            return;
        if (!jumpEntity.TryGetDataBlob<JumpPointDB>(out var jump))
            return;
        if (!game.Factions.TryGetValue(factionId, out var factionEntity))
            return;
        if (!factionEntity.TryGetDataBlob<FactionInfoDB>(out var info))
            return;

        jump.IsDiscovered.Add(factionId);
        info.RememberJumpPoint(jumpEntity);
        jumpEntity.Manager?.ShowNeutralEntityToFaction(factionId, jumpEntity.Id);

        game.Events.Publish(
            Event.Create(
                EventType.JumpPointFound,
                at,
                "Jump Point discovered",
                factionId,
                jumpEntity.Manager?.ManagerID,
                jumpEntity.Id));

        RevealOtherSide(game, jump, factionId, info, at, entered: false);
    }

    /// <summary>
    /// The far side of a jump point the faction already found, once its target system exists. Called by the lazy galaxy
    /// after it built the target of a stub that was found earlier. Shows it only when the faction already knows the
    /// system there: building it does not make it known.
    /// </summary>
    internal static void RevealFarSide(Game game, int factionId, Entity jumpEntity, DateTime at)
    {
        if (!jumpEntity.TryGetDataBlob<JumpPointDB>(out var jump) || jump.IsStub)
            return;
        if (!game.Factions.TryGetValue(factionId, out var factionEntity) || !factionEntity.TryGetDataBlob<FactionInfoDB>(out var info))
            return;
        RevealOtherSide(game, jump, factionId, info, at, entered: false);
    }

    /// <summary>
    /// A ship of <paramref name="factionId"/> came out at <paramref name="nearGate"/>'s far side: the faction now knows
    /// both ends and the system it arrived in. Main thread (the transit's arrival). Does nothing on a later transit.
    /// </summary>
    internal static void Transited(Game game, int factionId, Entity nearGate, DateTime at)
    {
        if (!nearGate.IsValid || !nearGate.TryGetDataBlob<JumpPointDB>(out var jump) || jump.IsStub)
            return;
        if (!game.Factions.TryGetValue(factionId, out var factionEntity) || !factionEntity.TryGetDataBlob<FactionInfoDB>(out var info))
            return;
        // A ship can go through a point its faction never found (a captured ship's old order): it knows it now.
        if (jump.IsDiscovered.Add(factionId))
        {
            info.RememberJumpPoint(nearGate);
            nearGate.Manager?.ShowNeutralEntityToFaction(factionId, nearGate.Id);
        }
        RevealOtherSide(game, jump, factionId, info, at, entered: true);
    }

    /// <summary>
    /// The far end of <paramref name="jump"/> for the faction. With <paramref name="entered"/> false (found, not
    /// travelled) it is shown only when the faction already knows the system there.
    /// </summary>
    static void RevealOtherSide(Game game, JumpPointDB jump, int factionId, FactionInfoDB info, DateTime at, bool entered)
    {
        // A stub: its target system is not built yet. The galaxy builds it between steps, so the galaxy grows in the same
        // order as before, and shows the far side then only if the faction knows that system by then.
        if (jump.IsStub && game.Galaxy != null && jump.OwningEntity != null)
        {
            if (!entered)
                game.Galaxy.RequestReveal(factionId, jump.OwningEntity, jump.TargetStarId!.Value, at);
            return;
        }
        if (jump.DestinationId <= 0)
            return;
        if (!game.GlobalManager.TryGetGlobalEntityById(jump.DestinationId, out var destination))
            return;
        if (!destination.TryGetDataBlob<JumpPointDB>(out var farSide))
            return;

        bool known = info.KnownSystems.Contains(destination.Manager.ManagerID);
        if (!known && !entered)
            return;
        // A later transit (or one whose far side was already shown): nothing new to tell.
        if (entered && known && farSide.IsDiscovered.Contains(factionId))
            return;

        if (!known)
        {
            info.KnownSystems.Add(destination.Manager.ManagerID);
            // Our first ship came out here: a player is asked to name a generated system (before the events, which
            // pause the clock and so let the prompt show at once).
            if (destination.Manager is StarSystem arrivedIn && game.Factions.TryGetValue(factionId, out var faction))
                Pulsar4X.Galaxy.SystemNames.Entered(game, faction, info, arrivedIn);
            game.Events.Publish(
                Event.Create(
                    EventType.NewSystemDiscovered,
                    at,
                    "New system discovered",
                    factionId,
                    destination.Manager.ManagerID,
                    destination.Id));
            _ = game.Messages.Publish(
                Message.Create(
                    MessageTypes.StarSystemRevealed,
                    destination.Id,
                    destination.Manager.ManagerID,
                    factionId));
        }

        farSide.IsDiscovered.Add(factionId);
        info.RememberJumpPoint(destination);
        destination.Manager.ShowNeutralEntityToFaction(factionId, destination.Id);
        // Each end is named after the other's system (an intel buyer may not know the near one: the far end then stays plain).
        if (jump.OwningEntity != null)
            JumpPointNames.NameForFaction(game, factionId, jump.OwningEntity);
        JumpPointNames.NameForFaction(game, factionId, destination);
        // The near end was shown before its destination was known, and a rename message carries no system id, so clients
        // drop it: send the near end again.
        if (jump.OwningEntity != null)
            _ = game.Messages.Publish(
                Message.Create(
                    MessageTypes.EntityChanged,
                    jump.OwningEntity.Id,
                    jump.OwningEntity.Manager.ManagerID,
                    factionId));
        game.Events.Publish(
            Event.Create(
                EventType.JumpPointFound,
                at,
                "Jump Point discovered",
                factionId,
                destination.Manager.ManagerID,
                destination.Id));
    }
}

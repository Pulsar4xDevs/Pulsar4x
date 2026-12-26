using System;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Messaging;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// Gives one faction a jump that already exists. A grav hit and an intel sale both call this.
/// Does not roll, does not hide survey pins, and does not move the gate.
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

        RevealOtherSide(game, jump, factionId, info, at);
    }

    /// <summary>
    /// The far side of a jump point the faction already found, once its target system exists. Called by the lazy galaxy
    /// after it built the target of a stub that was found earlier.
    /// </summary>
    internal static void RevealFarSide(Game game, int factionId, Entity jumpEntity, DateTime at)
    {
        if (!jumpEntity.TryGetDataBlob<JumpPointDB>(out var jump) || jump.IsStub)
            return;
        if (!game.Factions.TryGetValue(factionId, out var factionEntity) || !factionEntity.TryGetDataBlob<FactionInfoDB>(out var info))
            return;
        RevealOtherSide(game, jump, factionId, info, at);
    }

    static void RevealOtherSide(Game game, JumpPointDB jump, int factionId, FactionInfoDB info, DateTime at)
    {
        // A stub: its target system is not built yet. The galaxy builds it between steps and reveals the far side then.
        if (jump.IsStub && game.Galaxy != null && jump.OwningEntity != null)
        {
            game.Galaxy.RequestReveal(factionId, jump.OwningEntity, jump.TargetStarId!.Value, at);
            return;
        }
        if (jump.DestinationId <= 0)
            return;
        if (!game.GlobalManager.TryGetGlobalEntityById(jump.DestinationId, out var destination))
            return;
        if (!destination.TryGetDataBlob<JumpPointDB>(out var farSide))
            return;

        if (!info.KnownSystems.Contains(destination.Manager.ManagerID))
        {
            info.KnownSystems.Add(destination.Manager.ManagerID);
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

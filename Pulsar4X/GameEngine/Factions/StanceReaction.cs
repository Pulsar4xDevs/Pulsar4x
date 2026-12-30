using System;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Factions;

/// <summary>
/// Delayed NPC reaction when another faction sets its stance toward the NPC to Hostile:
/// waits 1 second of game time (so a paused player can undo an accidental click), then flips
/// the NPC's stance to Hostile, revokes its Trade grant, re-plans armies on affected bodies,
/// and triggers an immediate NPC ground-combat defence pass.
/// </summary>
public static class StanceReaction
{
    public static readonly TimeSpan ReactionDelay = TimeSpan.FromSeconds(1);

    /// <summary>Called when <paramref name="callerId"/> changes its stance toward <paramref name="targetId"/>.</summary>
    public static void OnStanceChanged(Game game, int callerId, int targetId, FactionStance newStance)
    {
        if (game == null || callerId == targetId)
            return;
        if (targetId == game.LocalHumanFactionId || targetId == game.GameMasterFaction?.Id || targetId == Game.NeutralFactionId)
            return;
        if (!game.Factions.TryGetValue(targetId, out var target) || !target.IsValid || !target.TryGetDataBlob<FactionInfoDB>(out var targetInfo))
            return;

        targetInfo.PendingHostileReactions ??= new();
        if (newStance == FactionStance.Hostile)
        {
            bool alreadyHostile = targetInfo.Stances != null
                && targetInfo.Stances.TryGetValue(callerId, out var current)
                && current == FactionStance.Hostile;
            bool hasTrade = FactionStanceRules.Granted(game, targetId, callerId, FactionGrants.Trade);
            if (!alreadyHostile || hasTrade)
                targetInfo.PendingHostileReactions[callerId] = game.TimePulse.GameGlobalDateTime + ReactionDelay;
        }
        else
        {
            targetInfo.PendingHostileReactions.Remove(callerId);
        }
    }

    /// <summary>Processes any pending Hostile stance reactions whose 1-second game-time delay has elapsed.</summary>
    public static void Tick(Game game, DateTime now)
    {
        if (game == null)
            return;
        foreach (int targetId in game.Factions.Keys.OrderBy(k => k).ToList())
        {
            if (!game.Factions.TryGetValue(targetId, out var target) || !target.IsValid
                || !target.TryGetDataBlob<FactionInfoDB>(out var targetInfo)
                || targetInfo.PendingHostileReactions == null || targetInfo.PendingHostileReactions.Count == 0)
                continue;

            var due = targetInfo.PendingHostileReactions
                .Where(kv => kv.Value <= now)
                .OrderBy(kv => kv.Key)
                .Select(kv => kv.Key)
                .ToList();
            if (due.Count == 0)
                continue;

            foreach (int callerId in due)
            {
                targetInfo.PendingHostileReactions.Remove(callerId);
                if (!game.Factions.TryGetValue(callerId, out var caller) || !caller.IsValid
                    || !caller.TryGetDataBlob<FactionInfoDB>(out var callerInfo))
                    continue;
                // Only fire if the caller is still Hostile.
                if (callerInfo.Stances == null || !callerInfo.Stances.TryGetValue(targetId, out var callerStance)
                    || callerStance != FactionStance.Hostile)
                    continue;

                targetInfo.Stances ??= new();
                targetInfo.Stances[callerId] = FactionStance.Hostile;
                FactionStanceRules.SetGrant(targetInfo, callerId, FactionGrants.Trade, false);

                GroundArmies.ReplanFactions(game, callerId, targetId, now);
                if (game.Settings.FactionAiEnabled)
                    NpcGroundCombatAi.OnThreatDetected(game, target, now);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// What the brain remembers of raids, lost ships, shortages and buildings it gave up, and how that bends its priorities
    /// (docs/design/goals-memory-and-convenience.md, "Faction memory"). The raids, ships and shortages come from the faction's
    /// own event log, read at the start of each pass, so nothing between two passes is missed.
    /// </summary>
    internal static class FactionMemory
    {
        /// <summary>A memory this strong still changes what is done: a guard is kept, a scarce material is avoided.</summary>
        internal const double Fresh = 0.25;

        const double DangerWeight = 0.8;
        const double ShortageWeight = 0.5;

        /// <summary>
        /// Reads the events since the last look. Each kind, place and attacker counts once however many events there are, so a
        /// burst of fire is one raid. Systems publish from their own threads, so the memories are written in key order.
        /// </summary>
        internal static void Look(Entity faction, FactionInfoDB info, FactionAiDB db, DateTime now)
        {
            var colonies = info.Colonies.Where(c => c != null && c.IsValid).Select(c => c.Id).ToHashSet();
            var seen = new HashSet<(MemoryKind Kind, int Subject, int Other, string Text)>();
            foreach (var e in info.EventLog.GetEvents())
            {
                if (e.StarDate <= db.LastLook || e.StarDate > now)
                    continue;
                switch (e.EventType)
                {
                    case EventType.TargetHit or EventType.TargetDestroyed
                        when e.TargetFactionId == faction.Id && e.EntityId is { } target && colonies.Contains(target):
                        // A strike from an unknown ship is logged under the colony's own faction.
                        seen.Add((MemoryKind.Raided, target, e.FactionId == faction.Id ? -1 : e.FactionId ?? -1, ""));
                        break;
                    case EventType.ShipWrecked when e.FactionId == faction.Id:
                        seen.Add(BodyOfWreck(faction, e.EntityId) is { } body
                            ? (MemoryKind.ShipLost, body.Id, -1, "")
                            : (MemoryKind.ShipLost, -1, -1, e.SystemId ?? ""));
                        break;
                    case EventType.SupplyShortage or EventType.PopulationStarved
                        when e.FactionId == faction.Id && e.EntityId is { } colony:
                        seen.Add((MemoryKind.Shortage, colony, -1, ""));
                        break;
                }
            }
            db.LastLook = now;

            foreach (var (kind, subject, other, text) in seen
                         .OrderBy(s => s.Kind).ThenBy(s => s.Subject).ThenBy(s => s.Other).ThenBy(s => s.Text, StringComparer.Ordinal))
                db.Remember(kind, now, subject, other, text);
        }

        /// <summary>The body the wreck goes round, or null when the wreck is gone or goes round the star.</summary>
        static Entity? BodyOfWreck(Entity faction, int? wreckId)
        {
            if (wreckId is not { } id || !faction.Manager.TryGetGlobalEntityById(id, out var wreck))
                return null;
            var body = wreck.GetSOIParentEntity();
            return body == null || body.HasDataBlob<StarInfoDB>() ? null : body;
        }

        /// <summary>
        /// 0 to 1: how lately and how often there was trouble at one of our colonies: it was hit, or a ship of ours was wrecked
        /// at its body, or somewhere in its system away from any body.
        /// </summary>
        internal static double Danger(FactionAiContext ctx, Entity colony)
        {
            if (ctx.Db.Memory is not { } book)
                return 0;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            return Math.Max(
                StrongestRaid(book, colony.Id, ctx.Now),
                Math.Max(
                    book.Strength(MemoryKind.ShipLost, ctx.Now, colonyInfoDB.PlanetEntity.Id),
                    book.Strength(MemoryKind.ShipLost, ctx.Now, -1, text: colony.Manager?.ManagerID ?? "")));
        }

        /// <summary>1 for a body with no bad memories, down to 0.2: a factor on how much a planner wants to send something there.</summary>
        internal static double Appeal(FactionAiContext ctx, Entity body)
        {
            if (ctx.Db.Memory is not { } book)
                return 1;
            double danger = book.Strength(MemoryKind.ShipLost, ctx.Now, body.Id);
            foreach (var cs in ctx.Situation.Colonies)
            {
                if (!cs.Colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                if (colonyInfoDB.PlanetEntity?.Id == body.Id)
                    danger = Math.Max(danger, StrongestRaid(book, cs.Colony.Id, ctx.Now));
            }
            return 1 - DangerWeight * danger;
        }

        static double StrongestRaid(MemoryBook book, int colonyId, DateTime now)
            => book.Strongest(MemoryKind.Raided, now, colonyId) is { } raid ? MemoryBook.StrengthOf(raid, now) : 0;

        /// <summary>The days of food and water a colony should have: the profile's, up to half as much again after a shortage there.</summary>
        internal static double FoodWaterDays(FactionAiContext ctx, Entity colony)
            => ctx.Profile.FoodWaterDays * (1 + ShortageWeight * (ctx.Db.Memory?.Strength(MemoryKind.Shortage, ctx.Now, colony.Id) ?? 0));

        /// <summary>The design needs a material this colony lately gave up a building for.</summary>
        internal static bool Starved(FactionAiContext ctx, Entity colony, ComponentDesign design)
            => ctx.Db.Memory is { } book && design.ResourceCosts != null
               && design.ResourceCosts.Any(cost => cost.Value > 0
                   && book.Strength(MemoryKind.BuildStarved, ctx.Now, colony.Id, text: cost.Key) >= Fresh);
    }
}

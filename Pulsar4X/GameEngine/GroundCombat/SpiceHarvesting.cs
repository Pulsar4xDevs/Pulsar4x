using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Ground-unit spice harvesting and sandworm attacks on Arrakis (backlog item 17, slice 4).
/// Each day, armies on a body with a spice deposit that are out of battle and carry fit
/// <see cref="HarvesterDesignId"/> crawlers harvest spice into their home colony's stockpile.
/// Harvesting draws sandworms (<see cref="Spice.WormsStrike"/>), which attack a harvesting army
/// (never the colony): escorts drive the worm off at the cost of one escort member; without escorts,
/// one harvester crawler is lost.
/// </summary>
public static class SpiceHarvesting
{
    public const string HarvesterDesignId = "spice-harvester";
    public const string HarvesterGroupId = "spice-harvester-crew";
    public const double DefaultKgPerHarvesterPerDay = 1000.0;

    /// <summary>True when <paramref name="colony"/> is on a body with spice and its faction has researched Spice Harvesting.</summary>
    public static bool CanRaiseHarvester(Entity colony)
    {
        if (colony == null || !colony.IsValid || colony.Manager?.Game is not { } game)
            return false;
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colInfo) || colInfo.PlanetEntity == null || !colInfo.PlanetEntity.IsValid)
            return false;
        if (!game.StartingGameData.Minerals.TryGetValue(Spice.MineralId, out var spice))
            return false;
        if (!colInfo.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals) || !minerals.Minerals.ContainsKey(spice.ID))
            return false;
        if (!game.Factions.TryGetValue(colony.FactionOwnerID, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var fInfo))
            return false;
        return fInfo.Data.Techs.TryGetValue(Spice.TechId, out var tech) && tech.Level > 0;
    }

    /// <summary>Runs one day of ground-unit spice harvesting and sandworm checks across all star systems.</summary>
    public static void TickDay(Game game, DateTime now)
    {
        if (game == null || !game.StartingGameData.Minerals.TryGetValue(Spice.MineralId, out var spiceMineral))
            return;

        double wormChance = Math.Clamp(game.Settings?.SpiceWormChancePerDay ?? GameSettings.DefaultSpiceWormChancePerDay, 0, 1);

        foreach (var system in game.Systems)
        {
            // Group harvesting armies by body so each body with harvesting gets one worm roll per day.
            var harvestersByBody = new Dictionary<int, (Entity Body, List<Entity> Armies)>();

            foreach (var armyEntity in system.GetAllEntitiesWithDataBlob<ArmyDB>().OrderBy(e => e.Id))
            {
                if (!armyEntity.IsValid || !armyEntity.TryGetDataBlob<ArmyDB>(out var army) || army.Aboard)
                    continue;
                if (army.BattleId >= 0)
                    continue;
                if (!armyEntity.TryGetDataBlob<PositionDB>(out var pos) || pos.Parent is not { IsValid: true } body)
                    continue;
                if (!body.TryGetDataBlob<MineralsDB>(out var minerals) || !minerals.Minerals.TryGetValue(spiceMineral.ID, out var deposit))
                    continue;
                if (deposit.Amount.Actual <= 0)
                    continue;

                int fitHarvesters = CountFitMembers(army, HarvesterDesignId);
                if (fitHarvesters <= 0)
                    continue;

                // Resolve home colony (or any colony of the same faction on this body) to deposit spice into.
                Entity? colony = ResolveDepositColony(system, armyEntity.FactionOwnerID, army.HomeColonyId, body.Id);
                if (colony == null || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                    continue;
                if (!storage.TypeStores.ContainsKey(spiceMineral.CargoTypeID))
                    continue;

                long harvested = (long)Math.Min(Math.Floor(fitHarvesters * DefaultKgPerHarvesterPerDay * deposit.Accessibility), deposit.Amount.Actual);
                if (harvested <= 0)
                    continue;

                deposit.Amount = deposit.Amount with { Actual = deposit.Amount.Actual - harvested };
                CargoTransferProcessor.AddRemoveCargoMass(colony, spiceMineral, harvested);

                if (!harvestersByBody.TryGetValue(body.Id, out var bucket))
                    harvestersByBody[body.Id] = bucket = (body, new List<Entity>());
                bucket.Armies.Add(armyEntity);
            }

            foreach (var (_, (body, armies)) in harvestersByBody.OrderBy(kv => kv.Key))
            {
                if (armies.Count == 0 || !Spice.WormsStrike(body, now, wormChance))
                    continue;

                // Pick one harvesting army deterministically.
                ulong seed = SeedTree.Derive(SeedTree.Derive(body.Manager?.SeedNode ?? 0, "spice-worm-target", body.Id), "day", now.Ticks / TimeSpan.TicksPerDay);
                int idx = (int)(new Pcg32Random(seed).NextDouble() * armies.Count);
                var victim = armies[Math.Clamp(idx, 0, armies.Count - 1)];
                ApplyWormStrike(game, body, victim, now);
            }
        }
    }

    static Entity? ResolveDepositColony(StarSystem system, int factionId, int homeColonyId, int bodyId)
    {
        if (homeColonyId > 0 && system.TryGetEntityById(homeColonyId, out var home) && home.IsValid
            && home.FactionOwnerID == factionId
            && home.TryGetDataBlob<ColonyInfoDB>(out var homeCol) && homeCol.PlanetEntity?.Id == bodyId)
            return home;
        return system.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .FirstOrDefault(c => c.IsValid && c.FactionOwnerID == factionId && c.Need<ColonyInfoDB>().PlanetEntity?.Id == bodyId);
    }

    static int CountFitMembers(ArmyDB army, string designId)
    {
        int total = 0;
        foreach (var group in army.Groups)
        {
            foreach (var member in group.Members)
            {
                if (member.DesignId == designId && !member.Condition.HasFlag(GroundCondition.Out))
                    total += member.Count;
            }
        }
        return total;
    }

    static void ApplyWormStrike(Game game, Entity body, Entity armyEntity, DateTime now)
    {
        var army = armyEntity.Need<ArmyDB>();
        string armyName = armyEntity.GetDefaultName();
        string bodyName = body.GetDefaultName();

        // Escorts: any fit non-harvester member in the harvesting army drives the worm off at the cost of 1 escort.
        if (TryLoseOneFitMember(army, designId => designId != HarvesterDesignId))
        {
            game.Events.Publish(Event.Create(
                EventType.SpiceWormAttack,
                now,
                $"Sandworm attacked {armyName} on {bodyName}; escorts drove it off with 1 casualty.",
                armyEntity.FactionOwnerID,
                body.Manager?.ManagerID,
                armyEntity.Id));
            return;
        }

        // No escorts: a spice harvester crawler is lost.
        if (TryLoseOneFitMember(army, designId => designId == HarvesterDesignId))
        {
            game.Events.Publish(Event.Create(
                EventType.SpiceWormAttack,
                now,
                $"Sandworm attacked {armyName} on {bodyName} and destroyed a spice harvester.",
                armyEntity.FactionOwnerID,
                body.Manager?.ManagerID,
                armyEntity.Id));
        }
    }

    static bool TryLoseOneFitMember(ArmyDB army, Func<string, bool> predicate)
    {
        for (int gi = 0; gi < army.Groups.Count; gi++)
        {
            var group = army.Groups[gi];
            for (int mi = 0; mi < group.Members.Count; mi++)
            {
                var member = group.Members[mi];
                if (member.Count <= 0 || member.Condition.HasFlag(GroundCondition.Out) || !predicate(member.DesignId))
                    continue;
                var updatedMembers = new List<GroupMembers>(group.Members);
                if (member.Count == 1)
                    updatedMembers[mi] = member with { Condition = member.Condition | GroundCondition.Out };
                else
                {
                    updatedMembers[mi] = member with { Count = member.Count - 1 };
                    updatedMembers.Add(member with { Count = 1, Condition = member.Condition | GroundCondition.Out });
                }
                army.Groups[gi] = group with { Members = updatedMembers };
                return true;
            }
        }
        return false;
    }
}

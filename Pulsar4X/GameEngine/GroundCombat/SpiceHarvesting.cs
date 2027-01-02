using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Ground-unit spice harvesting and real sandworm ground combat encounters on Arrakis (backlog item 17).
/// Each day, armies on a body with a spice deposit that are out of battle harvest spice into their home colony's stockpile:
/// each member that is not out, and whose harvester head is not wrecked, harvests the <see cref="Blueprints.GroundComponentBlueprint.HarvestKgPerDay"/> of its design's parts
/// (the Spice Harvester Rig of the stock <see cref="HarvesterDesignId"/> crawler, or of a design of one's own). What its spice processor has no capacity for
/// (<see cref="Blueprints.GroundComponentBlueprint.ProcessKgPerDay"/>), which is all of it without a whole processor, gives only <see cref="RawYieldShare"/> of that.
/// Harvesting draws sandworms (<see cref="Spice.WormsStrike"/>), which spawn as real ground combat
/// armies under the <see cref="WormFactionName"/> creature faction at the harvesting army's site
/// and fight through the normal ground combat battle rules (escorts fight them off).
/// </summary>
public static class SpiceHarvesting
{
    /// <summary>What raw sand gives, against what a processor gets out of it.</summary>
    public const double RawYieldShare = 0.5;

    public const string HarvesterDesignId = "spice-harvester";
    public const string HarvesterGroupId = "spice-harvester-crew";
    public const string WormDesignId = "sandworm";
    public const string WormGroupId = "sandworm-brood";
    public const string WormFactionName = "Arrakis Sandworms";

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

    /// <summary>Finds or creates the hostile creature faction that owns Arrakis sandworms.</summary>
    public static Entity EnsureWormFaction(Game game)
    {
        foreach (var existing in game.Factions.Values)
        {
            if (existing.IsValid
                && existing.TryGetDataBlob<NameDB>(out var name)
                && name.DefaultName == WormFactionName)
                return existing;
        }

        var wormFaction = FactionFactory.CreateBasicFaction(game, WormFactionName, "WRM", 0);
        wormFaction.SetDataBlob(new FactionAiDB { Kind = FactionAiProfileKind.Creature });
        return wormFaction;
    }

    /// <summary>Runs one day of ground-unit spice harvesting and sandworm spawning across all star systems.</summary>
    public static void TickDay(Game game, DateTime now)
    {
        if (game == null || !game.StartingGameData.Minerals.TryGetValue(Spice.MineralId, out var spiceMineral))
            return;

        double wormChance = Math.Clamp(game.Settings?.SpiceWormChancePerDay ?? GameSettings.DefaultSpiceWormChancePerDay, 0, 1);

        foreach (var system in game.Systems)
        {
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

                double kgPerDay = HarvestKgPerDay(army, game.StartingGameData);
                if (kgPerDay <= 0)
                    continue;

                Entity? colony = ResolveDepositColony(system, armyEntity.FactionOwnerID, army.HomeColonyId, body.Id);
                if (colony == null || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                    continue;
                if (!storage.TypeStores.ContainsKey(spiceMineral.CargoTypeID))
                    continue;

                long harvested = (long)Math.Min(Math.Floor(kgPerDay * deposit.Accessibility), deposit.Amount.Actual);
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

                ulong seed = SeedTree.Derive(SeedTree.Derive(body.Manager?.SeedNode ?? 0, "spice-worm-target", body.Id), "day", now.Ticks / TimeSpan.TicksPerDay);
                // They live in the sand, and come for somebody elsewhere only when nobody stands on it.
                var surface = BodySurfaces.SurfaceFor(body);
                var burrows = GroundArmies.RulesOf(game) is var rules && game.GroundCombat.Rules.Clash is { } clash ? clash.Burrow.Grounds : Array.Empty<Api.Surfaces.SurfaceKind>();
                var inReach = armies.Where(a => a.Need<ArmyDB>().PlaceAt(now, rules, GroundArmies.RadiusM(body)) is var site && burrows.Contains(surface.Sample(site.LatitudeDeg, site.LongitudeDeg).Kind)).ToList();
                if (inReach.Count == 0)
                    inReach = armies;
                int idx = (int)(new Pcg32Random(seed).NextDouble() * inReach.Count);
                var victim = inReach[Math.Clamp(idx, 0, inReach.Count - 1)];
                SpawnSandwormNear(game, body, victim, now);
            }
        }
    }

    /// <summary>Spawns a real sandworm ground combat army at <paramref name="targetArmy"/>'s site on <paramref name="body"/>.</summary>
    public static Entity SpawnSandwormNear(Game game, Entity body, Entity targetArmy, DateTime now)
    {
        var wormFaction = EnsureWormFaction(game);
        if (wormFaction.TryGetDataBlob<FactionInfoDB>(out var wormInfo))
        {
            wormInfo.Stances[targetArmy.FactionOwnerID] = FactionStance.Hostile;
            FactionStanceRules.SeedFromStance(wormInfo, targetArmy.FactionOwnerID, FactionStance.Hostile);
        }
        if (game.Factions.TryGetValue(targetArmy.FactionOwnerID, out var targetFaction)
            && targetFaction.TryGetDataBlob<FactionInfoDB>(out var targetInfo))
        {
            targetInfo.Stances[wormFaction.Id] = FactionStance.Hostile;
            FactionStanceRules.SeedFromStance(targetInfo, wormFaction.Id, FactionStance.Hostile);
        }

        var site = targetArmy.Need<ArmyDB>().PlaceAt(now, GroundArmies.RulesOf(game), GroundArmies.RadiusM(body));
        var wormArmy = GroundArmies.Place(
            wormFaction.Id,
            body,
            site,
            "Arrakis Sandworm",
            GroundArmies.Fresh(game, new Dictionary<string, int> { [WormGroupId] = 1 }),
            ArmyPosture.Attack,
            homeColonyId: -1,
            at: now);

        string armyName = targetArmy.GetDefaultName();
        string bodyName = body.GetDefaultName();
        game.Events.Publish(Event.Create(
            EventType.SpiceWormAttack,
            now,
            $"A sandworm surfaced near {armyName} on {bodyName}!",
            targetArmy.FactionOwnerID,
            body.Manager?.ManagerID,
            wormArmy.Id));

        return wormArmy;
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

    /// <summary>Kilograms of spice a day that the members of <paramref name="army"/> deliver, by the harvester rigs and processors of their designs.</summary>
    static double HarvestKgPerDay(ArmyDB army, ModDataStore data)
    {
        double total = 0;
        foreach (var group in army.Groups)
        {
            foreach (var member in group.Members)
            {
                if (data.GroundDesigns.TryGetValue(member.DesignId, out var design))
                    total += member.Count * KgPerDay(design.PartsIn(data).ToList(), member.Condition);
            }
        }
        return total;
    }

    /// <summary>Kilograms of spice a day that a unit of these parts delivers, before the accessibility of the deposit.</summary>
    internal static double KgPerDay(IReadOnlyCollection<Blueprints.GroundComponentBlueprint> parts, GroundCondition condition)
    {
        if ((condition & (GroundCondition.Out | GroundCondition.HarvesterOut)) != 0)
            return 0;
        double dug = parts.Sum(p => p.HarvestKgPerDay), processed = (condition & GroundCondition.ProcessorOut) != 0 ? 0 : Math.Min(dug, parts.Sum(p => p.ProcessKgPerDay));
        return processed + RawYieldShare * (dug - processed);
    }
}

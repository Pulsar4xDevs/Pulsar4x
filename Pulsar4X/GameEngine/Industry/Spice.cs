using System;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Names;
using Pulsar4X.Api;

namespace Pulsar4X.Industry;

/// <summary>
/// Spice (backlog item 17, docs/plans/canopus-spice.md): a mineral only Arrakis has. A faction's own Crust (L2) survey
/// of a body with spice puts Spice Harvesting on its tech tree; worms now and then cost a planet a day's harvest; a
/// colony that gets its spice gains a little satisfaction. Every number is a <see cref="GameSettings"/> value.
/// </summary>
public static class Spice
{
    public const string MineralId = CoreIds.Spice;
    public const string TechId = CoreIds.SpiceHarvestingTech;
    public const string HarvesterTemplateId = CoreIds.SpiceHarvester;

    /// <summary>
    /// Called when a faction gets full crust readings of a body (<see cref="GeoSurveys.GeoSurveyLevels.GrantCrustAccess"/>
    /// at L2). If the crust has spice, Spice Harvesting moves from the faction's locked techs onto its tech tree.
    /// True when it was unlocked now; then a <see cref="EventType.SpiceFound"/> event goes to the faction's log, once.
    /// </summary>
    public static bool RevealTech(MineralsDB minerals, FactionInfoDB info, Game game)
    {
        if (!game.StartingGameData.Minerals.TryGetValue(MineralId, out var spice) || !minerals.Minerals.ContainsKey(spice.ID))
            return false;
        if (!info.Data.Unlock(TechId))
            return false;
        var body = minerals.OwningEntity;
        if (body != null && body.IsValid)
            game.Events.Publish(Event.Create(EventType.SpiceFound, body.StarSysDateTime,
                $"Spice found on {body.GetDefaultName()}: Spice Harvesting can now be researched.",
                info.OwningEntity?.Id, body.Manager?.ManagerID, body.Id));
        return true;
    }

    /// <summary>
    /// The share of a day's spice harvest that is kept on <paramref name="body"/>: 1, or 1 - <see cref="GameSettings.SpiceWormOutputLoss"/>
    /// on a day the worms strike (chance <see cref="GameSettings.SpiceWormChancePerDay"/>). The roll is a pure function of the
    /// body's system seed node, its name and the day, so it does not depend on query order and needs no saved state.
    /// </summary>
    public static double WormFactor(Entity body, DateTime date)
    {
        var game = body.Manager?.Game;
        double chance = Math.Clamp(game?.Settings?.SpiceWormChancePerDay ?? GameSettings.DefaultSpiceWormChancePerDay, 0, 1);
        double loss = Math.Clamp(game?.Settings?.SpiceWormOutputLoss ?? GameSettings.DefaultSpiceWormOutputLoss, 0, 1);
        return WormsStrike(body, date, chance) ? 1 - loss : 1;
    }

    /// <summary>Whether the worms strike <paramref name="body"/> on the day of <paramref name="date"/>.</summary>
    public static bool WormsStrike(Entity body, DateTime date, double chance)
    {
        if (chance <= 0)
            return false;
        ulong node = body.Manager?.SeedNode ?? 0;
        string name = body.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB.DefaultName : "";
        node = SeedTree.Derive(node, "spice-worms", name);
        var roll = new Pcg32Random(SeedTree.Derive(node, "day", date.Ticks / TimeSpan.TicksPerDay));
        return roll.NextDouble() < chance;
    }

    /// <summary>Spice a colony wants a month, kg per 1,000 people.</summary>
    public static double WantPer1000(Game? game)
        => Math.Max(0, game?.Settings?.SpicePer1000PerMonth ?? GameSettings.DefaultSpicePer1000PerMonth);

    /// <summary>The satisfaction target bonus while spice is met: the setting, clamped to 0..the luxury goods bonus.</summary>
    public static double SatisfactionBonus(Game? game)
        => Math.Clamp(game?.Settings?.SpiceSatisfactionBonus ?? GameSettings.DefaultSpiceSatisfactionBonus, 0, ColonyNeeds.LuxuryMetBonus);
}

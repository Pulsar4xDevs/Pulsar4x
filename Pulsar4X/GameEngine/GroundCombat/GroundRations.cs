using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Food and water of armies away from a colony of their faction. They come out of the supply points of the army, a point for a kilogram, and those who walk on the march need twice as much.
/// Without any left everybody lives on carried rations for some days, and then morale goes down day by day, to a floor: hunger wears an army out and does not stop it.
/// At a colony its stock feeds them (<see cref="GroundArmyUpkeep.ConsumeSupplies"/>).
/// </summary>
internal static class GroundRations
{
    public const double KgPerPersonPerDay = ColonyNeeds.FoodPerPersonPerDay + ColonyNeeds.WaterPerPersonPerDay;

    /// <summary>Soldiers and the crews of vehicles.</summary>
    public static int PeopleIn(GroupState g, ModDataStore data) => GroundArmyUpkeep.SoldiersIn(new[] { g }, data);

    /// <summary>What an army needs in a day: twice as much for each soldier who walks while it marches.</summary>
    public static double KgPerDay(ArmyDB army, ModDataStore data)
    {
        double people = GroundArmyUpkeep.SoldiersIn(army.Groups, data);
        if (army.Marching && !army.Aboard)
        {
            var march = army.Groups.Select(g => GroundTransports.MarchOf(g, data)).ToList();
            var riding = GroundMarch.Pairs(march);
            people += march.Where(g => !g.RidesItself && !riding.ContainsKey(g.Id)).Sum(g => g.OnFoot + g.SoldiersAmongVehicles);
        }
        return people * KgPerPersonPerDay;
    }

    /// <summary>The groups of an army after some days: fed by the colony that it is at, or from its own supply points as far as they go.</summary>
    public static List<GroupState> Feed(ArmyDB army, bool atColony, double days, Game game)
    {
        var data = game.StartingGameData;
        var rules = GroundArmies.RulesOf(game);
        double needs = atColony ? 0 : KgPerDay(army, data) * days, has = army.Groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies));
        double fed = needs <= 0 ? 1 : Math.Min(1, has / needs), left = has <= 0 ? 0 : Math.Max(0, 1 - needs / has);
        return army.Groups.Select(g =>
        {
            if (needs > 0 && g.Ammo.GetValueOrDefault(ClashRunner.Supplies) is > 0 and var points)
                g = g with { Ammo = new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal) { [ClashRunner.Supplies] = (int)(points * left) } };
            return Eat(g, fed, days, rules, game.GroundCombat.Rules.Clash!, data);
        }).ToList();
    }

    /// <summary>What hunger has taken of the morale of a group that has been without food for so many days, those on carried rations with them.</summary>
    static double MoraleLost(double days, GroundBattleRulesBlueprint rules) => Math.Max(0, days - rules.RationDays) * rules.HungerMoralePerDay;

    /// <summary>A group that gets a share of its food for some days. With all of it the rations fill up again and the morale that hunger took comes back, twice as fast as it went.</summary>
    public static GroupState Eat(GroupState g, double fed, double days, GroundBattleRulesBlueprint rules, GroundClashRulesBlueprint clash, ModDataStore data)
    {
        if (fed >= 1 && g.HungryDays <= 0 || PeopleIn(g, data) == 0)
            return g;
        double most = rules.RationDays + (rules.HungerMoralePerDay > 0 ? (100 - rules.HungerMoraleFloor) / rules.HungerMoralePerDay : 0);
        double hungry = fed >= 1 ? Math.Max(0, g.HungryDays - 2 * days) : Math.Min(most, g.HungryDays + days * (1 - fed));
        double change = MoraleLost(g.HungryDays, rules) - MoraleLost(hungry, rules);
        double morale = change < 0 ? Math.Max(Math.Min(g.Morale, rules.HungerMoraleFloor), g.Morale + change) : Math.Min(100, g.Morale + change);
        var mood = g.Mood == GroupMood.Steady && change < 0 && morale < clash.ShakenBelow ? GroupMood.Shaken : g.Mood == GroupMood.Shaken && change > 0 && morale >= clash.ShakenBelow ? GroupMood.Steady : g.Mood;
        return g with { HungryDays = hungry, Morale = morale, Mood = mood };
    }
}

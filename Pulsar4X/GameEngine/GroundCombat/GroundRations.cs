using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Food and water of armies away from a colony of their faction. They come out of the ration packs and boxes of the army first (<see cref="ClashRunner.Rations"/>), which are for nothing else, and then out of its
/// supply points, a point for a kilogram. All share what there is, and those who walk on the march need twice as much. Without any left everybody lives on what each has in the pockets for some days, and then morale goes down day by day, to a floor: hunger wears an army out and does not stop it.
/// At a colony its stock feeds them, as long as it has any (<see cref="GroundArmyUpkeep.ConsumeSupplies"/>).
/// </summary>
internal static class GroundRations
{
    /// <summary>Water for a soldier, at a colony too. Less than the comfort of its people (<see cref="ColonyNeeds.WaterPerPersonPerDay"/>).</summary>
    public const double WaterPerPersonPerDay = 1.5;
    public const double KgPerPersonPerDay = ColonyNeeds.FoodPerPersonPerDay + WaterPerPersonPerDay;

    /// <summary>What a kilogram in a ration pack or box is, by cargo good: what an army eats at a colony, in the same mix.</summary>
    internal static readonly IReadOnlyDictionary<string, double> GoodsPerKg = new Dictionary<string, double>
    {
        [ColonyNeeds.FoodId] = ColonyNeeds.FoodPerPersonPerDay / KgPerPersonPerDay, [ColonyNeeds.WaterId] = WaterPerPersonPerDay / KgPerPersonPerDay,
    };

    /// <summary>What is left in the ration packs and boxes of some groups, in kilograms.</summary>
    public static int In(IEnumerable<GroupState> groups) => groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Rations));

    /// <summary>The groups after they have eaten so much out of their ration packs and boxes, each the same share of what it has. Together they lose no more to rounding than half a kilogram.</summary>
    public static List<GroupState> Eaten(IReadOnlyCollection<GroupState> groups, double kg)
    {
        double had = In(groups), left = had <= 0 ? 0 : Math.Max(0, 1 - kg / had);
        int before = 0, kept = 0;
        return groups.Select(g =>
        {
            if (kg <= 0 || g.Ammo.GetValueOrDefault(ClashRunner.Rations) is not (> 0 and var has))
                return g;
            before += has;
            int upTo = (int)Math.Round(before * left), its = upTo - kept;
            kept = upTo;
            return GroundFuel.With(g, ClashRunner.Rations, its);
        }).ToList();
    }

    /// <summary>A group that has lost some of its people and vehicles leaves the rations behind that the others have no room for.</summary>
    public static GroupState Carried(GroupState g, ClashRunner runner)
        => g.Ammo.GetValueOrDefault(ClashRunner.Rations) is > 0 and var has && (int)GroundFuel.Holds(g, runner, p => p.RationsKg) is var room && room < has ? GroundFuel.With(g, ClashRunner.Rations, room) : g;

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

    /// <summary>Whether a colony has so many kilograms of food and water for an army in stock.</summary>
    public static bool Feeds(Entity colony, double kg) => colony.Manager.Game.Settings.FreeArmies || GoodsPerKg.All(g => ArmyRaising.StockKg(colony, g.Key) >= kg * g.Value);

    /// <summary>The groups of an army after some days: fed by the colony that it is at when that has the food, or from its own rations and then its supply points as far as they go.</summary>
    public static List<GroupState> Feed(ArmyDB army, Entity? colony, double days, Game game)
    {
        var data = game.StartingGameData;
        var rules = GroundArmies.RulesOf(game);
        double needs = KgPerDay(army, data) * days;
        if (colony != null && Feeds(colony, needs))
            needs = 0;
        double has = army.Groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies));
        double rations = Math.Min(needs, In(army.Groups)), rest = needs - rations;
        double fed = needs <= 0 ? 1 : Math.Min(1, (rations + has) / needs), left = has <= 0 ? 0 : Math.Max(0, 1 - rest / has);
        return Eaten(army.Groups, rations).Select(g =>
        {
            if (rest > 0 && g.Ammo.GetValueOrDefault(ClashRunner.Supplies) is > 0 and var points)
                g = g with { Ammo = new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal) { [ClashRunner.Supplies] = (int)(points * left) } };
            return Eat(g, fed, days, rules, game.GroundCombat.Rules.Clash!, data);
        }).ToList();
    }

    /// <summary>What hunger has taken of the morale of a group that has been without food for so many days, those on what everybody has in the pockets with them.</summary>
    static double MoraleLost(double days, GroundBattleRulesBlueprint rules) => Math.Max(0, days - rules.RationDays) * rules.HungerMoralePerDay;

    /// <summary>What everybody has in the pockets is gone too.</summary>
    public static bool IsStarving(double hungryDays, GroundBattleRulesBlueprint rules) => hungryDays > rules.RationDays;

    /// <summary>The morale of a group that rest would bring to <paramref name="rested"/>: one that starves gets none back above the floor of hunger.</summary>
    public static double AfterRest(double morale, double rested, double hungryDays, GroundBattleRulesBlueprint? rules)
        => rules != null && rested > morale && IsStarving(hungryDays, rules) ? Math.Max(morale, Math.Min(rested, rules.HungerMoraleFloor)) : rested;

    /// <summary>The morale of a group after a beat of a clash, in the open or inside, that changes it by <paramref name="change"/>.</summary>
    public static double AfterBeat(double morale, double change, double hungryDays, GroundBattleRulesBlueprint? rules)
        => AfterRest(morale, Math.Clamp(morale + change, 0, 100), hungryDays, rules);

    /// <summary>After so many days without food hunger takes no more, and they are not counted any further.</summary>
    static double MostHungryDays(GroundBattleRulesBlueprint rules) => rules.RationDays + (rules.HungerMoralePerDay > 0 ? (100 - rules.HungerMoraleFloor) / rules.HungerMoralePerDay : 0);

    /// <summary>A group that gets a share of its food for some days. With all of it the rations fill up again and the morale that hunger took comes back, twice as fast as it went.</summary>
    public static GroupState Eat(GroupState g, double fed, double days, GroundBattleRulesBlueprint rules, GroundClashRulesBlueprint clash, ModDataStore data)
    {
        if (fed >= 1 && g.HungryDays <= 0 || PeopleIn(g, data) == 0)
            return g;
        double most = MostHungryDays(rules);
        double hungry = fed >= 1 ? Math.Max(0, g.HungryDays - 2 * days) : Math.Min(most, g.HungryDays + days * (1 - fed));
        double change = MoraleLost(g.HungryDays, rules) - MoraleLost(hungry, rules);
        double morale = change < 0 ? Math.Max(Math.Min(g.Morale, rules.HungerMoraleFloor), g.Morale + change) : Math.Min(100, g.Morale + change);
        var mood = g.Mood == GroupMood.Steady && change < 0 && morale < clash.ShakenBelow ? GroupMood.Shaken : g.Mood == GroupMood.Shaken && change > 0 && morale >= clash.ShakenBelow ? GroupMood.Steady : g.Mood;
        return g with { HungryDays = hungry, Morale = morale, Mood = mood };
    }

    /// <summary>What days of rest at a colony give a group that is not hungry: as much morale as the nights of a battle to those who have food and ammunition, and no more than its losses allow.</summary>
    public static GroupState Rest(GroupState g, double days, GroundBattleRulesBlueprint rules, GroundClashRulesBlueprint clash)
    {
        double morale = Math.Min(MostMorale(g, rules), g.Morale + rules.MoralePerNight * days);
        if (g.HungryDays > 0 || morale <= g.Morale)
            return g;
        var mood = g.Mood is not (GroupMood.Shaken or GroupMood.Routing) ? g.Mood : morale >= clash.ShakenBelow ? GroupMood.Steady : morale >= clash.RalliesAt ? GroupMood.Shaken : g.Mood;
        return g with { Morale = morale, Mood = mood };
    }

    /// <summary>The morale that a group can get back to with the losses it has had.</summary>
    public static double MostMorale(GroupState g, GroundBattleRulesBlueprint rules)
        => 100 - rules.MoraleCapPerLoss * g.CountWithAny(GroundCondition.Out) / Math.Max(1, g.Members.Sum(m => m.Count));

    /// <summary>The floor in the data until 30 December 2026. It was below the morale at which an army gives up a battle, so a starving one never fought.</summary>
    const double OldFloor = 25;

    /// <summary>
    /// A save with the old floor gets the one that its mods have now, and its hungry groups the morale that hunger has taken past it. What fighting took stays gone: a group whose morale hunger
    /// alone does not explain comes out below the floor, and one that is above it already gets nothing.
    /// </summary>
    /// <param name="current">The rules of its mods as they are now.</param>
    internal static void AfterLoad(Game game, GroundBattleRulesBlueprint? current)
    {
        if (game.StartingGameData.GroundCombatRules.GetValueOrDefault(CoreIds.GroundCombatRules)?.Battle is not { HungerMoraleFloor: OldFloor } rules || current is not { HungerMoraleFloor: > OldFloor })
            return;
        rules.HungerMoraleFloor = current.HungerMoraleFloor;
        GroupState Lifted(GroupState g)
        {
            double days = Math.Min(g.HungryDays, MostHungryDays(rules)), back = MoraleLost(g.HungryDays, rules) - MoraleLost(days, rules);
            return back <= 0 ? g : g with { HungryDays = days, Morale = Math.Max(g.Morale, Math.Min(rules.HungerMoraleFloor, g.Morale + back)) };
        }
        foreach (var system in game.Systems)
        {
            foreach (var army in system.GetAllEntitiesWithDataBlob<ArmyDB>().Select(a => a.Need<ArmyDB>()))
                army.Groups = army.Groups.Select(Lifted).ToList();
            // Those of an army in a battle are there.
            foreach (var army in system.GetAllEntitiesWithDataBlob<GroundBattleDB>().Select(b => b.Need<GroundBattleDB>().Battle).Where(b => !b.Over).SelectMany(b => b.Armies))
                army.Groups = army.Groups.Select(Lifted).ToList();
        }
    }
}

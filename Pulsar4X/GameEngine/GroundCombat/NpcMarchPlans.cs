using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// How a computer faction sees to the food, water and fuel of an army before it marches (<see cref="NpcGroundCombatAi"/>). An army goes to an enemy colony with enough for the way there, some days
/// of battle before it, and the way back, since nothing is brought up to it; or without the way back when the colony has the stock to feed it. To a place of its own, or to meet an enemy near one, only the way there counts.
/// </summary>
internal static class NpcMarchPlans
{
    /// <summary>This share of all the food and fuel that a trip takes is carried on top.</summary>
    public const double Margin = 0.15;
    /// <summary>And this share when trucks are raised for it, so that a day more or less on the way does not keep the army at home once it is ready.</summary>
    public const double RaisingMargin = 0.2;
    /// <summary>Days that an army can stay before an enemy colony.</summary>
    public const double DaysThere = 3;
    /// <summary>An enemy colony can feed an army that takes it when its stock lasts for so many days.</summary>
    public const double DaysOfLoot = 30;
    /// <summary>So often trucks are added for what a trip still lacks. Each lot eats and drives too, but soon there are enough, or there never will be.</summary>
    const int MostTries = 12;

    public const string SupplyGroup = "supply-column", FuelGroup = "fuel-column";

    /// <summary>Whether an army has what it needs to go there now, with what it would be filled up with at a colony of its own where it stands.</summary>
    /// <param name="enemy">The colony it is to attack; null when it only has to get there.</param>
    public static bool Lasts(Entity body, int factionId, ArmyDB army, List<RoutePoint> route, DateTime at, Entity? enemy)
    {
        if (enemy == null)
            return MarchForecast.Trip(body, factionId, army, route, at, 0, back: false, Margin).Lasts;
        return MarchForecast.Trip(body, factionId, army, route, at, DaysThere, back: true, Margin).Lasts
            || Feeds(enemy, army.Groups) && MarchForecast.Trip(body, factionId, army, route, at, DaysThere, back: false, Margin).Lasts;
    }

    /// <summary>Whether the stock of a colony would keep these groups alive and fill their tanks, once they have taken it.</summary>
    public static bool Feeds(Entity colony, IReadOnlyCollection<GroupState> groups)
    {
        var game = colony.Manager.Game;
        double personDays = DaysOfLoot * GroundArmyUpkeep.SoldiersIn(groups, game.StartingGameData);
        return ArmyRaising.StockKg(colony, ColonyNeeds.FoodId) >= personDays * ColonyNeeds.FoodPerPersonPerDay
            && ArmyRaising.StockKg(colony, ColonyNeeds.WaterId) >= personDays * GroundRations.WaterPerPersonPerDay
            && ArmyRaising.StockKg(colony, GroundArmyUpkeep.CampaignFuelId) >= groups.Sum(g => GroundFuel.Holds(g, game.GroundCombat.Runner, p => p.FuelKg));
    }

    /// <summary>
    /// The supply and fuel columns that groups need with them for a trip to an enemy colony, counting what the columns eat and burn themselves. None when they need none; null when it cannot be done:
    /// a truck would use up all it carries on the way, the faction cannot build it, or it cannot pay for so many.
    /// </summary>
    /// <param name="army">Those who go. It need not be in the game.</param>
    /// <param name="canBuild">Whether the faction can build a group of this design.</param>
    /// <param name="canPay">Whether the colony can pay for these columns, on top of the rest when that is new too.</param>
    public static Dictionary<string, int>? Trucks(Entity body, int factionId, ArmyDB army, List<RoutePoint> route, DateTime at, bool back, Func<string, bool> canBuild, Func<Dictionary<string, int>, bool> canPay)
    {
        var game = body.Manager.Game;
        var rules = GroundArmies.RulesOf(game);
        var trucks = new Dictionary<string, int>();
        double km = LandRoutes.LengthKm(route, GroundArmies.RadiusM(body)) * (back ? 2 : 1) * (1 + RaisingMargin) * rules.MarchFuelShare;
        for (int i = 0; i < MostTries; i++)
        {
            if (!canPay(trucks))
                return null;
            var all = (ArmyDB)army.Clone();
            all.Groups = army.Groups.Concat(GroundArmies.Fresh(game, trucks)).Select((g, n) => g with { Id = n + 1 }).ToList();
            var trip = MarchForecast.Trip(body, factionId, all, route, at, DaysThere, back, RaisingMargin);
            if (trip.Lasts)
                return trucks;

            bool Add(string group, double shortKg, Func<GroupState, double> brings)
            {
                if (shortKg <= 0)
                    return true;
                if (!canBuild(group) || brings(GroundArmies.Fresh(game, new Dictionary<string, int> { [group] = 1 })[0]) is not (> 0 and var each))
                    return false;
                trucks[group] = trucks.GetValueOrDefault(group) + (int)Math.Ceiling(shortKg / each);
                return true;
            }
            if (!Add(SupplyGroup, trip.FoodShortKg, g => g.Ammo.GetValueOrDefault(ClashRunner.Rations) + g.Ammo.GetValueOrDefault(ClashRunner.Supplies) - (1 + RaisingMargin) * trip.Time.TotalDays * GroundRations.KgPerPersonPerDay * GroundRations.PeopleIn(g, game.StartingGameData))
                || !Add(FuelGroup, trip.FuelShortKg, g => g.Ammo.GetValueOrDefault(ClashRunner.Fuel) + g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel) - km * GroundFuel.KgPerKm(g, game.GroundCombat.Runner)
                    - (1 + RaisingMargin) * DaysThere * rules.FuelShareADay * GroundFuel.Holds(g, game.GroundCombat.Runner, p => p.FuelKg)))
                return null;
        }
        return null;
    }
}

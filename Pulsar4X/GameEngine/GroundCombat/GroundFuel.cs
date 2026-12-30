using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The fuel of armies on the map. Every vehicle burns what its engine takes for each km that it marches; the vehicles of a group share what is in their tanks, and tankers fill those
/// that get the least far. When a group has run dry its army goes on at the pace on foot. At a colony of its faction the tanks are filled from the stock there.
/// Vessels and hovercraft burn none on the map: only ground vehicles do.
/// </summary>
internal static class GroundFuel
{
    /// <summary>What a group burns for a km on the march, with those of its vehicles that can drive.</summary>
    internal static double KgPerKm(GroupState g, ClashRunner runner)
        => GroundTransports.Living(g).Where(m => (m.Condition & GroundCondition.MobilityOut) == 0).Select(m => (Piece: runner.PieceOf(m.DesignId), m.Count))
            .Where(m => m.Piece.Driven && m.Piece.Mobility is not (GroundMobility.Boat or GroundMobility.Hover)).Sum(m => m.Count * m.Piece.FuelKgPerKm);

    internal static double Holds(GroupState g, ClashRunner runner, Func<ClashRunner.Piece, double> tanks) => GroundTransports.Living(g).Sum(m => m.Count * tanks(runner.PieceOf(m.DesignId)));

    static int Has(GroupState g, string what) => g.Ammo.GetValueOrDefault(what);

    /// <summary>It has vehicles that need fuel and has none, so that they are dragged along at the pace on foot.</summary>
    public static bool IsDry(GroupState g) => g.Ammo.TryGetValue(ClashRunner.Fuel, out int fuel) && fuel <= 0;

    /// <summary>How far an army gets until the first of its groups runs dry; infinite when nothing in it burns fuel, or when one is dry already and nothing can get worse.</summary>
    public static double KmLeft(IReadOnlyCollection<GroupState> groups, ClashRunner runner)
        => groups.Any(g => IsDry(g) && KgPerKm(g, runner) > 0) ? double.PositiveInfinity
            : GroundMarch.SharedRangeKm(groups.Select(g => ((double)Has(g, ClashRunner.Fuel), KgPerKm(g, runner))), groups.Sum(g => Has(g, ClashRunner.CargoFuel)));

    internal static GroupState With(GroupState g, string what, int kg) => g with { Ammo = new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal) { [what] = kg } };

    /// <summary>The groups after so many km. What a group lacks for them comes from the tankers, which then fill those that would get the least far.</summary>
    public static List<GroupState> Burn(IReadOnlyCollection<GroupState> groups, ClashRunner runner, double km)
    {
        var burns = groups.Select(g => KgPerKm(g, runner)).ToList();
        var left = groups.Select((g, i) => Has(g, ClashRunner.Fuel) - km * burns[i]).ToList();
        double had = groups.Sum(g => Has(g, ClashRunner.CargoFuel)), cargo = had;
        if (cargo > 0)
        {
            // Up to the same range for all, as far as the fuel goes and the tanks hold it.
            var holds = groups.Select(g => Holds(g, runner, p => p.FuelKg)).ToList();
            double Filled(int i, double range) => Math.Max(left[i], Math.Min(holds[i], range * burns[i]));
            double low = 0, high = Enumerable.Range(0, left.Count).Where(i => burns[i] > 0).Select(i => holds[i] / burns[i]).DefaultIfEmpty(0).Max();
            for (int step = 0; step < 50; step++)
            {
                double middle = (low + high) / 2;
                (low, high) = Enumerable.Range(0, left.Count).Sum(i => Filled(i, middle) - left[i]) <= cargo ? (middle, high) : (low, middle);
            }
            for (int i = 0; i < left.Count; i++)
            {
                double given = Math.Min(cargo, Filled(i, low) - left[i]);
                cargo -= given;
                left[i] += given;
            }
        }
        return groups.Select((g, i) =>
        {
            if (Has(g, ClashRunner.CargoFuel) is > 0 and var carried)
                g = With(g, ClashRunner.CargoFuel, (int)Math.Round(carried * cargo / had));
            int now = (int)Math.Max(0, Math.Round(left[i]));
            return burns[i] > 0 && now != Has(g, ClashRunner.Fuel) ? With(g, ClashRunner.Fuel, now) : g;
        }).ToList();
    }

    /// <summary>An army pays with fuel for the way that it has marched since it last did.</summary>
    public static void Settle(ArmyDB army, DateTime at, Entity body)
    {
        var rules = GroundArmies.RulesOf(body.Manager.Game);
        if (!army.Marching || army.Aboard || army.Groups.Count == 0)
            return;
        double gone = Math.Min(army.MarchedKm(at, rules), LandRoutes.LengthKm(army.Route, GroundArmies.RadiusM(body)));
        // One of a save from before marches took fuel begins to pay where it is.
        double km = gone - (army.FuelPaidKm ?? gone);
        army.FuelPaidKm = gone;
        if (km > 0 && rules.MarchFuelShare > 0)
            army.Groups = Burn(army.Groups, body.Manager.Game.GroundCombat.Runner, km * rules.MarchFuelShare);
    }

    /// <summary>When a marching army runs out of fuel for the first of its groups, or null when it gets there before.</summary>
    public static DateTime? RunsDry(ArmyDB army, Entity body)
    {
        var rules = GroundArmies.RulesOf(body.Manager.Game);
        if (!army.Marching || army.Aboard || rules.MarchFuelShare <= 0)
            return null;
        double km = (army.FuelPaidKm ?? 0) + KmLeft(army.Groups, body.Manager.Game.GroundCombat.Runner) / rules.MarchFuelShare;
        return km < LandRoutes.LengthKm(army.Route, GroundArmies.RadiusM(body)) ? army.RouteStarted.AddSeconds(Math.Ceiling(army.DaysTo(km, rules) * 86400)) : null;
    }

    /// <summary>A marching army whose groups have run dry, or have fuel again, goes on along its way at the pace that it can keep now.</summary>
    public static void ChangePace(ArmyDB army, DateTime at, Entity body)
    {
        var rules = GroundArmies.RulesOf(body.Manager.Game);
        if (!army.Marching || army.Aboard || Math.Abs(GroundTransports.KmPerDay(army.Groups, body.Manager.Game.StartingGameData, rules) - army.Pace(rules)) < 1e-6)
            return;
        if (army.RouteLeft(at, rules, GroundArmies.RadiusM(body)) is { Count: > 1 } left)
            GroundArmies.SetOut(army, left, at, body);
    }

    /// <summary>The colony of its faction that an army is at or next to, or null.</summary>
    public static Entity? ColonyAt(Entity entity, DateTime at)
        => entity.TryGetDataBlob<ArmyDB>(out var army) && !army.Aboard && GroundArmies.BodyOf(entity) is { } body ? ColonyAt(army, entity.FactionOwnerID, at, body) : null;

    /// <summary>The same for an army that need not be in the game (<see cref="MarchForecast"/>).</summary>
    internal static Entity? ColonyAt(ArmyDB army, int factionId, DateTime at, Entity body)
    {
        if (army.Aboard || body.Manager.Game.GroundCombat.Rules.Battle is not { } rules)
            return null;
        double radius = GroundArmies.RadiusM(body);
        var here = army.PlaceAt(at, rules, radius);
        return body.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => c.IsValid && c.FactionOwnerID == factionId && c.Need<ColonyInfoDB>().PlanetEntity == body)
            .Select(c => (Colony: c, Km: GroundArmies.SiteOf(c) is { } site ? LandRoutes.DistanceKm(here, site, radius) : double.PositiveInfinity))
            .Where(c => c.Km <= rules.ColonyReachKm).OrderBy(c => c.Km).ThenBy(c => c.Colony.Id).Select(c => c.Colony).FirstOrDefault();
    }

    /// <summary>
    /// Fills what an army lacks from the stock of a colony: fuel with its hydrocarbons, the tanks of its vehicles first and then the tankers, its magazines and then its supply points with the goods that
    /// ammunition is made of, and rations with its food and water. As much as there is of each.
    /// </summary>
    /// <param name="drawn">For a look ahead: the colony keeps its stock, and what would be taken of it is added up here, by colony and good.</param>
    public static void Restock(ArmyDB army, Entity colony, Dictionary<(int Colony, string Good), double>? drawn = null) => army.Groups = Restock(army.Groups, colony, drawn);

    /// <summary>The same for the groups of an army in a battle.</summary>
    internal static List<GroupState> Restock(List<GroupState> groups, Entity colony, Dictionary<(int Colony, string Good), double>? drawn = null)
    {
        var game = colony.Manager.Game;
        var runner = game.GroundCombat.Runner;
        // Takes so many kilograms from the colony, or the share of them that it has the goods for, and says which that is.
        double Take(double wanted, IReadOnlyDictionary<string, double> goodsPerKg)
        {
            double Stock(string good) => Math.Max(0, ArmyRaising.StockKg(colony, good) - (drawn?.GetValueOrDefault((colony.Id, good)) ?? 0));
            double share = game.Settings.FreeArmies ? 1 : goodsPerKg.Where(g => g.Value > 0).Select(g => Stock(g.Key) / (wanted * g.Value)).Append(1).Min();
            if (!game.Settings.FreeArmies)
                foreach (var (good, perKg) in goodsPerKg)
                    if (drawn != null)
                        drawn[(colony.Id, good)] = drawn.GetValueOrDefault((colony.Id, good)) + share * wanted * perKg;
                    else
                        GroundArmyUpkeep.DrawByGoodId(colony, good, share * wanted * perKg);
            return share;
        }
        void Fill(string what, Func<ClashRunner.Piece, double> tanks, IReadOnlyDictionary<string, double> goodsPerKg)
        {
            var lacks = groups.Select(g => Math.Max(0, (int)Holds(g, runner, tanks) - Has(g, what))).ToList();
            if (lacks.Sum() <= 0)
                return;
            double share = Take(lacks.Sum(), goodsPerKg);
            groups = groups.Select((g, i) => (int)(share * lacks[i]) is > 0 and var given ? With(g, what, Has(g, what) + given) : g).ToList();
        }
        void FillMagazines(IReadOnlyDictionary<string, double> goodsPerKg)
        {
            var lacks = groups.Select(g => GroundRefit.MissingRounds(g, runner)).ToList();
            if (lacks.All(l => l.Values.All(n => n == 0)))
                return;
            double share = Take(lacks.Sum(l => GroundRefit.KgOf(l, runner)), goodsPerKg);
            groups = groups.Select((g, i) => lacks[i].Aggregate(g, (filled, round) => (int)(share * round.Value) is > 0 and var given ? With(filled, round.Key, Has(filled, round.Key) + given) : filled)).ToList();
        }
        var fuel = new Dictionary<string, double> { [GroundArmyUpkeep.CampaignFuelId] = 1 };
        Fill(ClashRunner.Fuel, p => p.FuelKg, fuel);
        Fill(ClashRunner.CargoFuel, p => p.CargoFuelKg, fuel);
        var ammunition = game.GroundCombat.Rules.Raising?.GoodsPerKg.GetValueOrDefault(GroundComponentKind.Ammunition) ?? new();
        FillMagazines(ammunition);
        Fill(ClashRunner.Supplies, p => p.SuppliesKg, ammunition);
        Fill(ClashRunner.Rations, p => p.RationsKg, GroundRations.GoodsPerKg);
        return groups;
    }

    /// <summary>What a day brings an army on the map besides its food: it pays for its march, is filled up at a colony, and goes on at the pace that it can keep now. Returns the colony that it is at, or null.</summary>
    internal static Entity? Tend(ArmyDB army, int factionId, DateTime at, Entity body, Dictionary<(int Colony, string Good), double>? drawn = null)
    {
        Settle(army, at, body);
        var colony = ColonyAt(army, factionId, at, body);
        // While it musters it gets its kit as it was paid for.
        if (colony != null && army.ReadyAt == null)
            Restock(army, colony, drawn);
        ChangePace(army, at, body);
        return colony;
    }

    /// <summary>One day of an army on the map: it pays for its march, is filled up at a colony, eats for the time since it last did, and refits from its own trucks (<see cref="GroundRefit"/>). One that stands at a colony rests there, and the people of a homeless one that starves desert (<see cref="ArmyHomes"/>).</summary>
    public static void Day(Entity entity, DateTime at)
    {
        if (!entity.IsValid || !entity.TryGetDataBlob<ArmyDB>(out var army))
            return;
        double days = (at - (army.FedAt ?? at)).TotalDays;
        // In a battle its nights see to its food and fuel. An assault is over within the hour, and its people eat after it.
        if (army.AssaultId >= 0)
            return;
        army.FedAt = at;
        if (army.BattleId >= 0 || army.Groups.Count == 0 || GroundArmies.BodyOf(entity) is not { } body)
            return;
        var game = entity.Manager.Game;
        ArmyHomes.Look(entity, at);
        Garrisons.GoesOutAgain(entity, at);
        var colony = Tend(army, entity.FactionOwnerID, at, body);
        if (army.Marching && !army.Aboard)
            Reinforcements.GoesOn(entity, at);
        army.Groups = ArmyHomes.Desert(entity, GroundRations.Feed(army, colony, days, game), days, at);
        GroundRefit.Day(army, at, body);
        if (ArmyHomes.Scatters(entity, at))
            return;
        if (colony != null && !army.Marching && army.ReadyAt == null)
            army.Groups = army.Groups.Select(g => GroundRations.Rest(g, days, GroundArmies.RulesOf(game), game.GroundCombat.Rules.Clash!)).ToList();
        // One that came to a hostile colony too worn to go in does when it has rested, or fights those who are in positions before it by then.
        if (army.NextEvent == null && army.ReadyAt == null && !army.Aboard && (ColonyAssaults.Target(entity, at) != null || GroundArmies.Meetings(entity, at).Any()))
            GroundArmies.Plan(entity, at);
    }
}

/// <summary>Once a day, for every army (<see cref="GroundFuel.Day"/>), also in a system that nobody looks at: an army there gets its fuel and its food on the same day.</summary>
public class GroundArmyDayProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency => TimeSpan.FromDays(1);

    public TimeSpan FirstRunOffset => TimeSpan.FromHours(0.45);

    public Type GetParameterType => typeof(ArmyDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.Manager?.Game is { } game && game.GroundCombat.Rules.Battle != null)
            // The clock of the system is still at the step before.
            GroundFuel.Day(entity, entity.Manager.ManagerSubpulses.NextSafeInterruptTime);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var armies = manager.GetAllEntitiesWithDataBlob<ArmyDB>().OrderBy(e => e.Id).ToList();
        foreach (var army in armies)
            ProcessEntity(army, deltaSeconds);
        return armies.Count;
    }
}

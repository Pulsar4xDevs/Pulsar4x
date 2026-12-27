using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.GroundCombat;

/// <summary>What some ground units take from the colony that raises them.</summary>
/// <param name="Goods">Kilograms by cargo id.</param>
/// <param name="KitKg">The weight of everything but the people.</param>
public sealed record ArmyCost(int People, IReadOnlyDictionary<string, double> Goods, double KitKg)
{
    /// <summary>From the order until the army stands ready.</summary>
    internal TimeSpan MusterTime(GroundRaisingRulesBlueprint rules) => TimeSpan.FromHours(Math.Round(24 * (rules.BaseDays + KitKg / 1000 / rules.KitTonnesPerDay)));
}

/// <summary>The price of an army: people and goods of the colony that raises it, and time (<see cref="GroundRaisingRulesBlueprint"/>).</summary>
public static class ArmyRaising
{
    /// <summary>What one of a design costs; no goods when the data have no rules for it.</summary>
    public static ArmyCost CostOf(GroundDesignBlueprint design, ModDataStore data)
    {
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules].Raising;
        var parts = design.Components.Select(id => data.GroundComponents[id]).ToList();
        var goods = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var part in parts)
            foreach (var (good, kg) in GoodsOf(part, rules))
                goods[good] = goods.GetValueOrDefault(good) + kg;
        return new ArmyCost(design.Species != "" ? 1 : parts.Count(p => p.Kind == GroundComponentKind.Crew), goods, parts.Where(p => p.Kind != GroundComponentKind.Crew).Sum(p => p.MassKg));
    }

    /// <summary>Kilograms of each cargo good that a component takes; none when the data have no rules for it.</summary>
    internal static Dictionary<string, double> GoodsOf(GroundComponentBlueprint part, GroundRaisingRulesBlueprint? rules)
    {
        var goods = new Dictionary<string, double>();
        // Supplies are mostly ammunition, whatever they are packed in.
        if (rules == null || !rules.GoodsPerKg.TryGetValue(ClashRunner.SuppliesOf(part) > 0 ? GroundComponentKind.Ammunition : part.Kind, out var perKg))
            return goods;
        foreach (var (good, share) in perKg)
            goods[good] = share * part.MassKg;
        foreach (var (good, kg) in part.ExtraGoods)
            goods[good] = goods.GetValueOrDefault(good) + kg;
        return goods;
    }

    public static ArmyCost CostOf(GroundGroupBlueprint group, ModDataStore data) => Sum(group.Members.Select(m => (CostOf(data.GroundDesigns[m.Key], data), m.Value)));

    public static ArmyCost CostOf(IReadOnlyDictionary<string, int> groups, ModDataStore data) => Sum(groups.Select(g => (CostOf(data.GroundGroups[g.Key], data), g.Value)));

    static ArmyCost Sum(IEnumerable<(ArmyCost Cost, int Count)> of)
    {
        var goods = new SortedDictionary<string, double>(StringComparer.Ordinal);
        int people = 0;
        double kit = 0;
        foreach (var (cost, count) in of)
        {
            people += count * cost.People;
            kit += count * cost.KitKg;
            foreach (var (good, kg) in cost.Goods)
                goods[good] = goods.GetValueOrDefault(good) + count * kg;
        }
        return new ArmyCost(people, goods, kit);
    }

    /// <summary>The people a colony can give one army now: those not at work, and never more than a share of all.</summary>
    public static int PeopleToSpare(Entity colony, GroundRaisingRulesBlueprint rules)
        => (int)Math.Min(int.MaxValue, Math.Min(Workforce.Civilians(colony), Workforce.PopulationOf(colony) * rules.MostShareOfPeople));

    /// <summary>What a colony has of a good, kilograms.</summary>
    public static double StockKg(Entity colony, string good)
        => GoodOf(colony, good) is { } item && colony.TryGetDataBlob<CargoStorageDB>(out var store) ? store.GetUnitsStored(item, false) * (double)item.MassPerUnit : 0;

    static ICargoable? GoodOf(Entity colony, string good)
        => colony.Manager.Game.Factions.TryGetValue(colony.FactionOwnerID, out var faction) ? faction.Need<FactionInfoDB>().Data.CargoGoods.GetAny(good) : null;

    /// <summary>Why a colony cannot pay, naming all that is short, or null when it can.</summary>
    public static string? Refusal(Entity colony, ArmyCost cost, GroundRaisingRulesBlueprint rules)
    {
        var missing = new List<string>();
        if (cost.People > 0)
        {
            int trained = GroundTraining.TrainedSoldiers(colony);
            if (cost.People > trained)
            {
                if (!GroundTraining.HasBase(colony))
                    missing.Add($"{cost.People:N0} trained soldiers (needs a Ground Training Base; {trained:N0} ready)");
                else
                    missing.Add($"{cost.People:N0} trained soldiers, and only {trained:N0} are ready");
            }
        }
        foreach (var (good, kg) in cost.Goods)
            if (StockKg(colony, good) is var stock && stock < kg)
                missing.Add($"{kg / 1000:N1} t of {GoodOf(colony, good)?.Name ?? good}, and it has {stock / 1000:N1} t");
        return missing.Count == 0 ? null : $"The army needs {string.Join("; ", missing)}.";
    }

    /// <summary>Takes the price from the colony (<see cref="Refusal"/> was null).</summary>
    internal static void Pay(Entity colony, ArmyCost cost)
    {
        GroundTraining.TakeTrained(colony, cost.People);
        foreach (var (good, kg) in cost.Goods)
            if (GoodOf(colony, good) is { } item)
                colony.Need<CargoStorageDB>().RemoveCargoByUnit(item, (long)Math.Ceiling(kg / item.MassPerUnit));
    }
}

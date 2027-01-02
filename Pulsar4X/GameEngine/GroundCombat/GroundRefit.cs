using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What an army does with the supplies that it has with it, by the same rules each day on the map (<see cref="Day"/>) and in each night of a battle (<see cref="GroundBattle"/>): its trucks fill
/// magazines and give spares for repairs, and its tankers fill tanks. Nothing comes from afar. The stock itself grows only at a colony of its faction (<see cref="GroundFuel.Restock(ArmyDB, Entity, Dictionary{ValueTuple{int, string}, double}?)"/>)
/// and when armies join. Whatever else is to bring supplies one day has to add to the stock of the groups there, and nothing here changes.
/// </summary>
internal static class GroundRefit
{
    static double CartridgeKg(string round, ClashRunner runner) => runner.Data.GroundRounds[round].CartridgeKg;

    /// <summary>What the living members of a group carry when they are full.</summary>
    internal static IReadOnlyDictionary<string, int> Full(GroupState g, ClashRunner runner)
        => runner.FullAmmo(GroundTransports.Living(g).GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count)));

    /// <summary>The rounds that a group lacks, by round id.</summary>
    internal static Dictionary<string, int> MissingRounds(GroupState g, ClashRunner runner)
        => Full(g, runner).Where(a => !ClashRunner.IsStock(a.Key)).ToDictionary(a => a.Key, a => Math.Max(0, a.Value - g.Ammo.GetValueOrDefault(a.Key)));

    internal static double KgOf(Dictionary<string, int> rounds, ClashRunner runner) => rounds.Sum(r => r.Value * CartridgeKg(r.Key, runner));

    /// <summary>What a group has of all the rounds for its guns together, by their weight, 0 to 1. 1 for one without such guns.</summary>
    internal static double AmmoShare(GroupState g, ClashRunner runner)
    {
        double has = 0, full = 0;
        foreach (var round in GroundTransports.Living(g).SelectMany(m => runner.PieceOf(m.DesignId).Magazine.Select(r => (Id: r.Key, Rounds: m.Count * r.Value))).GroupBy(r => r.Id))
        {
            int rounds = round.Sum(r => r.Rounds);
            double kg = Math.Max(1e-3, CartridgeKg(round.Key, runner));
            full += rounds * kg;
            has += Math.Min(rounds, g.Ammo.GetValueOrDefault(round.Key)) * kg;
        }
        return full <= 0 ? 1 : has / full;
    }

    /// <summary>The chance that something broken is put right in a day, and the supply points it takes, with the mechanics that some groups have.</summary>
    internal static (double Chance, double Kg) RepairOf(IReadOnlyCollection<GroupState> groups, ClashRunner runner)
    {
        var rules = runner.Rules.Battle!;
        double mechanics = GroundCare.Coverage(GroundCare.Of(groups, people: false, runner), groups.Sum(g => g.Members.Where(m => GroundBattle.IsBroken(m, runner)).Sum(m => m.Count)));
        return (rules.RepairChance + Math.Max(0, rules.MostRepairChance - rules.RepairChance) * mechanics, rules.RepairKg * (1 - rules.MostRepairKgSaved * mechanics));
    }

    /// <summary>The groups after their trucks and tankers have handed out what they can: everyone gets the same share of what is missing. The trucks keep the rest, as far as those that still drive can carry it.</summary>
    /// <param name="points">The supply points that there are for it.</param>
    /// <param name="fuel">The fuel on the tankers.</param>
    /// <param name="repair">As <see cref="RepairOf"/>. With no chance there are no repairs.</param>
    /// <returns>With them how many repairs were made.</returns>
    internal static (List<GroupState> Groups, int Repaired) Refit(IReadOnlyList<GroupState> groups, double points, double fuel, (double Chance, double Kg) repair, Random random, ClashRunner runner)
    {
        double had = groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies)), hadFuel = groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel));
        double KgOfOne(string what) => CartridgeKg(what, runner);
        double TruckKg(GroupState g) => GroundTransports.Living(g).Where(m => (m.Condition & GroundCondition.MobilityOut) == 0).Sum(m => m.Count * runner.PieceOf(m.DesignId).SuppliesKg);
        int Broken(GroupState g, GroundCondition what) => GroundTransports.Living(g).Where(m => (m.Condition & what) != 0 && !runner.PieceOf(m.DesignId).IsPerson).Sum(m => m.Count);

        double load = groups.Where(g => g.Ammo.ContainsKey(ClashRunner.Supplies)).Sum(TruckKg);
        var full = groups.Select(g => Full(g, runner)).ToList();
        var missing = groups.Select(g => MissingRounds(g, runner)).ToList();
        double wanted = missing.Sum(m => KgOf(m, runner));
        if (repair.Chance > 0)
            wanted += repair.Kg * groups.Sum(g => Broken(g, GroundCondition.MobilityOut) + Broken(g, GroundCondition.WeaponOut) + Broken(g, GroundCondition.TankOut) + Broken(g, GroundCondition.TrackOut) + Broken(g, GroundCondition.HarvesterOut) + Broken(g, GroundCondition.ProcessorOut));
        double share = wanted <= 0 ? 0 : Math.Min(1, points / wanted);
        var dry = groups.Zip(full, (g, f) => Math.Max(0, f.GetValueOrDefault(ClashRunner.Fuel) - g.Ammo.GetValueOrDefault(ClashRunner.Fuel))).ToList();
        double fuelShare = dry.Sum() <= 0 ? 0 : Math.Min(1, fuel / dry.Sum());
        var after = new List<GroupState>();
        int repaired = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            // What was with those who are gone is gone too. What trucks and tankers have for others is seen to below.
            var ammo = new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => a.Key is ClashRunner.Supplies or ClashRunner.CargoFuel ? a.Value : Math.Min(a.Value, full[i].GetValueOrDefault(a.Key))), StringComparer.Ordinal);
            foreach (var (what, lacking) in missing[i])
            {
                double kg = KgOfOne(what);
                int given = Math.Min((int)Math.Ceiling(lacking * share), kg <= 0 ? lacking : (int)(points / kg));
                ammo[what] = ammo.GetValueOrDefault(what) + given;
                points -= given * kg;
            }
            if (dry[i] > 0 && (int)(dry[i] * fuelShare) is > 0 and var filled)
            {
                ammo[ClashRunner.Fuel] = ammo.GetValueOrDefault(ClashRunner.Fuel) + filled;
                fuel -= filled;
            }
            var members = new List<GroupMembers>();
            foreach (var m in g.Members)
                for (int n = 0; n < m.Count; n++)
                {
                    var condition = m.Condition;
                    if (repair.Chance > 0 && (condition & GroundCondition.Out) == 0 && !runner.PieceOf(m.DesignId).IsPerson)
                        foreach (var flag in new[] { GroundCondition.WeaponOut, GroundCondition.MobilityOut, GroundCondition.TankOut, GroundCondition.TrackOut, GroundCondition.HarvesterOut, GroundCondition.ProcessorOut })
                            if ((condition & flag) != 0 && points >= repair.Kg && random.NextDouble() < repair.Chance)
                            {
                                condition &= ~flag;
                                points -= repair.Kg;
                                repaired++;
                            }
                    members.Add(new GroupMembers(m.DesignId, condition, 1));
                }
            after.Add(g with
            {
                Ammo = ammo,
                Members = members.GroupBy(m => (m.DesignId, m.Condition)).OrderBy(m => m.Key.DesignId, StringComparer.Ordinal).ThenBy(m => m.Key.Condition)
                    .Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Count())).ToList(),
            });
        }

        // Trucks that are full or have given nothing keep exactly what they had.
        double cargo = full.Sum(f => f.GetValueOrDefault(ClashRunner.CargoFuel));
        double kept = load <= 0 ? 0 : Math.Min(1, points / load), keptFuel = cargo <= 0 ? 0 : Math.Min(1, fuel / cargo);
        for (int i = 0; i < after.Count; i++)
        {
            var ammo = (SortedDictionary<string, int>)after[i].Ammo;
            if (ammo.ContainsKey(ClashRunner.Supplies) && (points != had || load < had))
                ammo[ClashRunner.Supplies] = (int)(kept * TruckKg(groups[i]) + 1e-6);
            if (ammo.ContainsKey(ClashRunner.CargoFuel) && (fuel != hadFuel || cargo < hadFuel))
                ammo[ClashRunner.CargoFuel] = (int)(keptFuel * full[i].GetValueOrDefault(ClashRunner.CargoFuel) + 1e-6);
        }
        return (after, repaired);
    }

    /// <summary>A day of an army on the map: its magazines and tanks are filled from its own trucks and tankers, and while it stands its vehicles are repaired.</summary>
    internal static void Day(ArmyDB army, DateTime at, Entity body)
    {
        var game = body.Manager.Game;
        var runner = game.GroundCombat.Runner;
        double points = army.Groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies)), fuel = army.Groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel));
        if (army.ReadyAt != null || points <= 0 && fuel <= 0)
            return;
        bool repairs = !army.Marching && army.Groups.SelectMany(g => g.Members).Any(m => GroundBattle.IsBroken(m, runner));
        if (!repairs && !army.Groups.Any(g => GroundFuel.IsDry(g) || MissingRounds(g, runner).Values.Any(n => n > 0)))
            return;
        // By the time and the place, so that a forecast of the same march comes to the same.
        var place = army.PlaceAt(at, GroundArmies.RulesOf(game), GroundArmies.RadiusM(body));
        ulong seed = SeedTree.Derive(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "ground-refit", at.Ticks), "latitude", BitConverter.DoubleToInt64Bits(place.LatitudeDeg));
        var random = new Pcg32Random(SeedTree.Derive(seed, "longitude", BitConverter.DoubleToInt64Bits(place.LongitudeDeg)));
        army.Groups = Refit(army.Groups, points, fuel, repairs ? RepairOf(army.Groups, runner) : (0, 0), random, runner).Groups;
    }
}

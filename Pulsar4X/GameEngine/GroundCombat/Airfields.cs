using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Air groups in the game. They are raised at a colony with an airfield (<see cref="AirfieldAtb"/>), which pays for them and keeps fuel and
/// munitions for some sorties of each. Whenever the window of a battle opens, those in reach of it that are ready fly there
/// (<see cref="SendTo"/>); when it closes they are home (<see cref="BringHome"/>), and are rearmed over night.
/// </summary>
public static class Airfields
{
    /// <summary>How many aircraft there is room for at a colony.</summary>
    public static int StandsOf(Entity colony)
        => colony.TryGetDataBlob<ComponentInstancesDB>(out var instances) && instances.TryGetComponentsByAttribute<AirfieldAtb>(out var fields)
            ? fields.Sum(f => f.Design.GetAttribute<AirfieldAtb>().Stands) : 0;

    /// <summary>The air groups at a colony that are its owner's, the first there first.</summary>
    public static IReadOnlyList<AirGroup> GroupsAt(Entity colony)
        => colony.TryGetDataBlob<AirfieldDB>(out var airfield) ? airfield.Groups.Where(g => g.FactionId == colony.FactionOwnerID).ToList() : Array.Empty<AirGroup>();

    public static int StandsLeft(Entity colony) => StandsOf(colony) - GroupsAt(colony).Sum(g => g.Aircraft);

    /// <summary>What a group can do from the body that its base is on.</summary>
    public static FlightRating Rate(Entity colony, IEnumerable<string> designs)
        => GroundFlight.Rate(designs, colony.Manager.Game.StartingGameData, FlightWorld.Of(colony.Need<ColonyInfoDB>().PlanetEntity));

    static bool IsFree(Entity colony)
    {
        var game = colony.Manager.Game;
        return game.GroundCombat.Rules.Raising == null || game.Settings.FreeArmies || colony.FactionOwnerID == game.GameMasterFaction.Id;
    }

    // ----- orders -----

    /// <summary>Why a group cannot be raised at a colony, or null.</summary>
    internal static string? WhyNotRaise(Entity colony, GroundGroupBlueprint group)
    {
        var game = colony.Manager.Game;
        var data = game.StartingGameData;
        if (game.GroundCombat.Rules.Air == null)
            return "The game data have no rules for aircraft.";
        if (group.Members.Keys.Any(m => !GroundFlight.IsAircraft(data.GroundDesigns[m], data)))
            return "An air group has aircraft and nothing else.";
        if (GroundDesigner.NotResearched(group, game, colony.FactionOwnerID) is { } locked)
            return locked;
        if (GroundArmies.SiteOf(colony) == null || StandsOf(colony) == 0)
            return "Aircraft are raised at a colony that has an airfield.";
        if (Rate(colony, group.Members.Keys) is { Problem.Length: > 0 } rating)
            return rating.Problem;
        int aircraft = group.Members.Values.Sum(), left = StandsLeft(colony);
        if (aircraft > left)
            return $"It has {aircraft} aircraft, and the airfield has room for {Math.Max(0, left)} more.";
        return IsFree(colony) ? null : ArmyRaising.Refusal(colony, ArmyRaising.CostOf(group, data), game.GroundCombat.Rules.Raising!);
    }

    /// <summary>A new group at a colony that can have it (<see cref="WhyNotRaise"/>) and pays for it.</summary>
    internal static AirGroup Raise(Entity colony, string name, GroundGroupBlueprint group)
    {
        var game = colony.Manager.Game;
        var at = colony.Manager.ManagerSubpulses.NextSafeInterruptTime;
        TimeSpan muster = default;
        if (!IsFree(colony))
        {
            var cost = ArmyRaising.CostOf(group, game.StartingGameData);
            ArmyRaising.Pay(colony, cost);
            muster = cost.MusterTime(game.GroundCombat.Rules.Raising!);
        }
        var airfield = colony.Need<AirfieldDB>();
        airfield.Groups.RemoveAll(g => g.FactionId != colony.FactionOwnerID);
        int number = ++airfield.LastNumber;
        var fresh = GroupState.Fresh(number, group, 1, default, 0, 0, game.GroundCombat.Runner);
        // Its first load comes with it; the fuel is the base's.
        var ammo = fresh.Ammo.Where(a => a.Key is not (ClashRunner.Fuel or ClashRunner.CargoFuel)).ToDictionary(a => a.Key, a => a.Value);
        var raised = new AirGroup { Number = number, FactionId = colony.FactionOwnerID, Name = name, Group = fresh with { Ammo = ammo } };
        airfield.Groups.Add(raised);
        if (muster > TimeSpan.Zero)
            raised.ReadyAt = at + muster;
        else
            Rearm(colony, raised);
        Schedule(colony, at);
        return raised;
    }

    /// <summary>Why a group cannot fly to another base, or null.</summary>
    internal static string? WhyNotMove(Entity from, AirGroup group, Entity to)
    {
        if (group.BattleId >= 0 || group.ReadyAt != null)
            return "It is not ready to fly.";
        if (to == from || !to.TryGetDataBlob<ColonyInfoDB>(out var there) || there.PlanetEntity != from.Need<ColonyInfoDB>().PlanetEntity || to.FactionOwnerID != group.FactionId
            || GroundArmies.SiteOf(to) is not { } site || StandsOf(to) == 0)
            return "It can move to another colony of yours on the same body that has an airfield.";
        if (group.Aircraft > StandsLeft(to))
            return $"The airfield there has room for {Math.Max(0, StandsLeft(to))} more.";
        var rating = Rate(from, group.Group.Members.Select(m => m.DesignId));
        double km = LandRoutes.DistanceKm(GroundArmies.SiteOf(from)!.Value, site, GroundArmies.RadiusM(there.PlanetEntity));
        return rating.Problem != "" ? rating.Problem : km > 2 * rating.RadiusKm ? $"It is {km:N0} km away, and the group can fly {2 * rating.RadiusKm:N0} km one way." : null;
    }

    /// <summary>Sends a group to stay at another base (<see cref="WhyNotMove"/> was null). What was stored for it stays, and it is rearmed there.</summary>
    internal static AirGroup Move(Entity from, AirGroup group, Entity to)
    {
        var game = from.Manager.Game;
        var at = from.Manager.ManagerSubpulses.NextSafeInterruptTime;
        var rating = Rate(from, group.Group.Members.Select(m => m.DesignId));
        double km = LandRoutes.DistanceKm(GroundArmies.SiteOf(from)!.Value, GroundArmies.SiteOf(to)!.Value, GroundArmies.RadiusM(from.Need<ColonyInfoDB>().PlanetEntity));
        var full = game.GroundCombat.Runner.FullAmmo(group.Group.Members.GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count)));
        var airfield = to.Need<AirfieldDB>();
        int number = ++airfield.LastNumber;
        var moved = new AirGroup
        {
            Number = number, FactionId = group.FactionId, Name = group.Name, StandsBy = group.StandsBy,
            ReadyAt = at.AddSeconds(Math.Ceiling(km * 1000 / rating.SpeedMs)).AddHours(game.GroundCombat.Rules.Air!.HoursToRearm),
            Group = group.Group with { Id = number, Ammo = group.Group.Ammo.Where(a => a.Key is not (ClashRunner.Fuel or ClashRunner.CargoFuel)).ToDictionary(a => a.Key, a => Math.Min(a.Value, full.GetValueOrDefault(a.Key))) },
        };
        from.Need<AirfieldDB>().Groups.Remove(group);
        airfield.Groups.Add(moved);
        Schedule(to, at);
        return moved;
    }

    // ----- what happens next -----

    static void Schedule(Entity colony, DateTime at)
    {
        var airfield = colony.Need<AirfieldDB>();
        airfield.NextEvent = airfield.Groups.Where(g => g.BattleId < 0).Min(g => g.ReadyAt);
        if (airfield.NextEvent is not { } then)
            return;
        // Not in the second that is under way: the queue has passed it.
        var soonest = (at > colony.Manager.StarSysDateTime ? at : colony.Manager.StarSysDateTime).AddSeconds(1);
        airfield.NextEvent = then > soonest ? then : soonest;
        colony.Manager.ManagerSubpulses.AddEntityInterupt(airfield.NextEvent.Value, nameof(AirfieldProcessor), colony);
    }

    /// <summary>The groups whose time has come are ready.</summary>
    internal static void Goes(Entity colony, DateTime at)
    {
        if (!colony.IsValid || !colony.TryGetDataBlob<AirfieldDB>(out var airfield) || airfield.NextEvent != at)
            return;
        airfield.Groups.RemoveAll(g => g.FactionId != colony.FactionOwnerID && g.BattleId < 0);
        foreach (var group in airfield.Groups.Where(g => g.ReadyAt <= at).ToList())
        {
            group.ReadyAt = null;
            Rearm(colony, group);
        }
        Schedule(colony, at);
    }

    /// <summary>
    /// Damaged aircraft are put right, and what the base holds for a group is filled up from the colony's stores: munitions as an army pays for
    /// them, and fuel. When there is not enough of something, all munitions, or the fuel, come up short by the same share.
    /// </summary>
    static void Rearm(Entity colony, AirGroup group)
    {
        var game = colony.Manager.Game;
        var rules = game.GroundCombat.Rules;
        var members = group.Group.Members.GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count));
        var ammo = new SortedDictionary<string, int>(group.Group.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal);
        var missing = game.GroundCombat.Runner.FullAmmo(members).Where(a => a.Key is not (ClashRunner.Supplies or ClashRunner.CargoFuel))
            .ToDictionary(a => a.Key, a => Math.Max(0, a.Value * rules.Air!.StoredSorties - ammo.GetValueOrDefault(a.Key)));

        double munitionsKg = missing.Where(m => m.Key != ClashRunner.Fuel).Sum(m => m.Value * game.StartingGameData.GroundRounds[m.Key].CartridgeKg);
        double munitions = 1, fuel = 1;
        if (!IsFree(colony))
        {
            double Pay(IReadOnlyDictionary<string, double> goods)
            {
                double share = goods.Where(g => g.Value > 0).Select(g => ArmyRaising.StockKg(colony, g.Key) / g.Value).Append(1).Min();
                ArmyRaising.Pay(colony, new ArmyCost(0, goods.ToDictionary(g => g.Key, g => g.Value * share), 0));
                return share;
            }
            munitions = Pay(rules.Raising!.GoodsPerKg.GetValueOrDefault(GroundComponentKind.Ammunition)?.ToDictionary(g => g.Key, g => g.Value * munitionsKg) ?? new());
            fuel = Pay(new Dictionary<string, double> { [rules.Air!.FuelGood] = missing.GetValueOrDefault(ClashRunner.Fuel) });
        }
        foreach (var (what, lacking) in missing)
            ammo[what] = ammo.GetValueOrDefault(what) + (int)(lacking * (what == ClashRunner.Fuel ? fuel : munitions));
        group.Group = group.Group with { Members = members.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => new GroupMembers(m.Key, GroundCondition.NoEffect, m.Value)).ToList(), Ammo = ammo };
    }

    /// <summary>How many times a base can fill its aircraft up, with everything that they take.</summary>
    internal static int LoadsOf(AirGroup group, ClashRunner runner)
        => runner.FullAmmo(group.Group.Members.GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count))).Where(a => a.Value > 0 && a.Key != ClashRunner.CargoFuel)
            .Select(a => group.Group.Ammo.GetValueOrDefault(a.Key) / a.Value).DefaultIfEmpty(0).Min();

    // ----- battles -----

    /// <summary>
    /// The window of a battle has opened. Every air group in reach that is ready and stands by flies there, with a take-off timed so that its
    /// first sortie is over the field when the fighting starts, and as many more as time, fuel and munitions allow.
    /// </summary>
    internal static void SendTo(Entity place, DateTime at)
    {
        var game = place.Manager.Game;
        if (game.GroundCombat.Rules.Air is not { } rules)
            return;
        var db = place.Need<GroundBattleDB>();
        var body = GroundArmies.BodyOf(place);
        var colonies = place.Manager.GetAllEntitiesWithDataBlob<AirfieldDB>().Where(c => c.IsValid && c.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity == body).OrderBy(c => c.Id).ToList();
        foreach (var colony in colonies)
        {
            if (GroundArmies.SideOf(game, db, colony.FactionOwnerID) is not { } side || GroundArmies.SiteOf(colony) is not { } site)
                continue;
            double km = LandRoutes.DistanceKm(site, db.Site, GroundArmies.RadiusM(body));
            int stands = StandsOf(colony);
            foreach (var group in GroupsAt(colony))
            {
                stands -= group.Aircraft;
                if (stands < 0 || !group.StandsBy || group.ReadyAt != null || group.BattleId >= 0
                    || Rate(colony, group.Group.Members.Select(m => m.DesignId)) is not { Problem: "" } rating || km > rating.RadiusKm)
                    continue;
                double minutes = km * 1000 / rating.SpeedMs / 60, beat = game.GroundCombat.Rules.Clash!.BeatMinutes;
                db.Battle.Air.Add(new ClashAir(db.Battle.AirNumber($"{colony.Id}:{group.Number}"), side, group.Name, group.Group.Equipped(game, colony.FactionOwnerID), LandRoutes.DirectionDeg(db.Site, site))
                {
                    ArrivesAtBeat = rules.ArrivesAtBeat, TurnaroundBeats = (int)Math.Ceiling((2 * minutes + rules.TurnaroundMinutes) / beat), MostSorties = rules.MostSortiesPerClash,
                    Load = rating.Load, FuelKgPerAircraft = 2 * km * rating.FuelKgPerKm, SpeedMs = rating.SpeedMs,
                });
                group.BattleId = place.Id;
            }
        }
    }

    /// <summary>The window has closed: the aircraft that are left are back at their bases. Those that flew are rearmed.</summary>
    internal static void BringHome(Entity place, ClashReport report, DateTime at)
    {
        var battle = place.Need<GroundBattleDB>().Battle;
        foreach (var colony in place.Manager.GetAllEntitiesWithDataBlob<AirfieldDB>().Where(c => c.IsValid).OrderBy(c => c.Id).ToList())
        {
            var airfield = colony.Need<AirfieldDB>();
            var back = airfield.Groups.Where(g => g.BattleId == place.Id).ToList();
            foreach (var group in back)
            {
                group.BattleId = -1;
                int id = battle.AirNumber($"{colony.Id}:{group.Number}");
                if (report.Air.FirstOrDefault(a => a.Id == id) is not { Sorties: > 0 } flew)
                    continue;
                group.Group = flew.End with { Members = flew.End.Members.Where(m => (m.Condition & GroundCondition.Out) == 0).ToList() };
                group.ReadyAt = at.AddHours(place.Manager.Game.GroundCombat.Rules.Air!.HoursToRearm);
            }
            if (back.Count == 0)
                continue;
            // The base may have been taken meanwhile.
            airfield.Groups.RemoveAll(g => g.Aircraft == 0 || g.FactionId != colony.FactionOwnerID && g.BattleId < 0);
            Schedule(colony, at);
        }
    }
}

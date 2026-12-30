using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Salvage;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.GroundCombat;

/// <summary>Ground troops aboard a ship. They defend it, and can be sent across to board another (<see cref="ShipBoarding"/>).</summary>
public class ShipTroopsDB : BaseDataBlob
{
    /// <summary>Those aboard. Whoever is in a fight is not here but there, until it is over; the vehicles of their groups are (<see cref="GroupState.SplitId"/>).</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<GroupState> Groups { get; internal set; } = new();
    /// <summary>When they came aboard, or back from a fight.</summary>
    [JsonProperty] public DateTime Since { get; internal set; }
    /// <summary>The name of the army that came aboard first, which it has again when it lands; empty for troops that never were one.</summary>
    [JsonProperty] public string ArmyName { get; internal set; } = "";

    /// <summary>The ship that a boarding party from here is on its way to, or -1.</summary>
    [JsonProperty] public int TargetId { get; internal set; } = -1;
    /// <summary>When it gets there; null without one. An interrupt of any other time is out of date.</summary>
    [JsonProperty] public DateTime? NextEvent { get; internal set; }

    internal override void OnSetToEntity()
    {
        if (NextEvent is { } next)
            NextEvent = ShipBoarding.Book(OwningEntity!, next);
    }

    public ShipTroopsDB() { }

    public override object Clone() => new ShipTroopsDB { Groups = new(Groups), Since = Since, ArmyName = ArmyName, TargetId = TargetId, NextEvent = NextEvent };
}

/// <summary>
/// Boarding of ships. Troops aboard a ship go across to a hostile one that is near and fight from room to room for it
/// (<see cref="InteriorClash"/>), against the troops there and a part of the crew. The fight is in the live ship: before each step the rooms
/// are brought up to date with what the ship has suffered since (<see cref="InteriorMaps.Refreshed"/>), charges go off in the ship itself
/// (<see cref="InteriorMaps.BlastsOn"/>), and fires burn its components. Whoever holds the bridge in the end has the ship
/// (<see cref="ShipCapture"/>).
/// </summary>
public static class ShipBoarding
{
    static GroundBoardingRulesBlueprint RulesOf(Game game) => game.GroundCombat.Rules.Boarding!;

    /// <summary>Puts troops aboard a ship at full strength, of so many of each group design. It asks for nothing in return.</summary>
    internal static void Embark(Entity ship, IReadOnlyDictionary<string, int> groups)
    {
        var game = ship.Manager.Game;
        var troops = TroopsOf(ship);
        foreach (var (design, count) in groups)
            for (int i = 0; i < count; i++)
                troops.Groups.Add(GroupState.Fresh(troops.Groups.Count + 1, game.StartingGameData.GroundGroups[design], 1, default, 0, 0, game.GroundCombat.Runner));
        troops.Since = ship.StarSysDateTime;
    }

    internal static ShipTroopsDB TroopsOf(Entity ship)
    {
        if (!ship.TryGetDataBlob<ShipTroopsDB>(out var troops))
            ship.SetDataBlob(troops = new ShipTroopsDB());
        return troops;
    }

    /// <summary>Whether people are fighting in the ship.</summary>
    public static bool IsFoughtOver(Entity ship) => ship.TryGetDataBlob<InteriorFightDB>(out var fight) && fight.IsShip && fight.NextEvent != null;

    /// <summary>The able-bodied troops in a ship, those of a fight there on either side too, without its crew.</summary>
    public static int TroopsAboard(Entity ship)
    {
        int aboard = ship.TryGetDataBlob<ShipTroopsDB>(out var troops) ? ColonyAssaults.Living(troops.Groups) : 0;
        if (IsFoughtOver(ship))
        {
            var db = ship.Need<InteriorFightDB>();
            aboard += ColonyAssaults.Living(db.Fight!.Groups.Where(g => g.Room != InteriorMap.Outside && !g.State.Withdrawn && PartyOf(db, g).ArmyId >= 0).Select(g => g.State));
        }
        return aboard;
    }

    static AssaultParty PartyOf(InteriorFightDB db, InteriorGroup group) => db.Parties.First(p => p.Number == group.State.Id / 1000);

    // ----- the way across -----

    /// <summary>Why troops of a ship cannot be sent to board another, or null when they can. It does not look for a way in (<see cref="MapOf"/>).</summary>
    public static string? Refusal(Entity ship, Entity target)
    {
        var game = ship.Manager.Game;
        if (game.GroundCombat.Rules.Boarding == null || game.GroundCombat.Rules.Interior == null)
            return "The rules of this game have no boarding.";
        if (!ship.HasDataBlob<ShipInfoDB>() || !target.HasDataBlob<ShipInfoDB>())
            return "Only a ship can board, and only another ship.";
        if (target.HasDataBlob<ThrumbroodDB>())
            return "A living creature cannot be boarded.";
        if (!GroundArmies.Hostile(game, ship.FactionOwnerID, target.FactionOwnerID))
            return "That ship is not hostile.";
        if (target.Manager != ship.Manager || !ship.Manager.IsEntityVisibleToFaction(target, ship.FactionOwnerID))
            return "That ship is not in sight.";
        if (!ship.TryGetDataBlob<ShipTroopsDB>(out var troops) || troops.Groups.Count == 0)
            return "The ship has no troops aboard.";
        if (troops.NextEvent != null)
            return "The ship's boarding party is on its way already.";
        if (ColonyAssaults.Fit(game, troops.Groups, troops.Since, ship.StarSysDateTime).Count == 0)
            return "None of the troops aboard are fit to go.";
        return Obstacle(ship, target);
    }

    /// <summary>What would turn a boarding party back that arrives now, or null.</summary>
    static string? Obstacle(Entity ship, Entity target)
    {
        var rules = RulesOf(ship.Manager.Game);
        if (!GroundArmies.Hostile(ship.Manager.Game, ship.FactionOwnerID, target.FactionOwnerID))
            return "That ship is not hostile any more.";
        if (IsFoughtOver(ship))
            return "The ship is fought over itself.";
        if (IsFoughtOver(target))
            return "That ship is being boarded already.";
        if (ship.HasDataBlob<WarpMovingDB>() || target.HasDataBlob<WarpMovingDB>())
            return "Nobody can cross to or from a ship in warp.";
        return DistanceKm(ship, target) <= rules.MostRangeKm && SalvageOps.InRange(ship, target, rules.MostDeltaVMs) ? null
            : $"That ship is out of range: boarding craft reach {rules.MostRangeKm:N0} km and {rules.MostDeltaVMs:N0} m/s.";
    }

    public static double DistanceKm(Entity ship, Entity target)
        => (ship.Need<PositionDB>().AbsolutePosition - target.Need<PositionDB>().AbsolutePosition).Length() / 1000;

    /// <summary>The ship's rooms now, or null when it has none that people could fight in.</summary>
    internal static InteriorMap? MapOf(Entity ship)
    {
        try
        {
            return InteriorMaps.Of(ship);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The troops of a ship set out for another.</summary>
    internal static void Launch(Entity ship, Entity target)
    {
        var at = ship.Manager.ManagerSubpulses.NextSafeInterruptTime;
        var troops = ship.Need<ShipTroopsDB>();
        troops.TargetId = target.Id;
        troops.NextEvent = Book(ship, at.AddMinutes(RulesOf(ship.Manager.Game).TransitMinutes));
        int count = ColonyAssaults.Living(ColonyAssaults.Fit(ship.Manager.Game, troops.Groups, troops.Since, at));
        Tell(ship, at, $"{NameOf(ship)} has sent {count} people to board {NameOf(target)}.", ship.FactionOwnerID, target.FactionOwnerID);
    }

    /// <summary>Has the processor look at a ship then, or as soon as it can.</summary>
    internal static DateTime Book(Entity ship, DateTime when)
    {
        var next = ship.Manager.ManagerSubpulses.NextSafeInterruptTime;
        if (when < next)
            when = next;
        ship.Manager.ManagerSubpulses.AddEntityInterupt(when, nameof(ShipBoardingProcessor), ship);
        return when;
    }

    /// <summary>A boarding party gets to where it was sent. When it cannot board there any more, it turns back.</summary>
    internal static void Arrive(Entity ship, DateTime at)
    {
        if (!ship.IsValid || !ship.TryGetDataBlob<ShipTroopsDB>(out var troops) || troops.NextEvent != at)
            return;
        int targetId = troops.TargetId;
        (troops.TargetId, troops.NextEvent) = (-1, null);
        if (ship.Manager.TryGetEntityById(targetId, out var target) && target.IsValid)
            // What has burned aboard until now.
            ship.Manager.Game.Damage.BringUpToDate(target);
        InteriorMap? map = null;
        string? why = !target.IsValid ? "The ship is gone." : Obstacle(ship, target) ?? ((map = MapOf(target)) == null ? "There is no way into it." : null);
        if (why != null)
            Tell(ship, at, $"The boarding party of {NameOf(ship)} has turned back. {why}", ship.FactionOwnerID, target.IsValid ? target.FactionOwnerID : ship.FactionOwnerID);
        else
            Begin(target, ship, map!, at);
    }

    // ----- the fight -----

    /// <summary>All fit troops of a ship go into another. In that are its own troops and a part of its crew; those hold the objectives first.</summary>
    static void Begin(Entity ship, Entity from, InteriorMap map, DateTime at)
    {
        var game = ship.Manager.Game;
        var rules = RulesOf(game);
        var runner = game.GroundCombat.Runner;
        var clash = new InteriorClash(runner);
        int attacker = from.FactionOwnerID, defender = ship.FactionOwnerID;

        var parties = new List<AssaultParty>();
        var groups = new List<InteriorGroup>();
        var stayedAboard = new List<AssaultBystander>();
        var posts = ColonyAssaults.Posts(map);
        int posted = 0;
        void GoesIn(int side, int shipId, string name, bool suited, IEnumerable<GroupState> fit)
        {
            int number = parties.Count + 1;
            parties.Add(new AssaultParty(number, side, shipId, name));
            foreach (var g in fit)
            {
                var group = clash.Group(side, side == 0 ? InteriorMap.Outside : posts[posted++ % posts.Count], (g with { Id = number * 1000 + g.Id }).Equipped(game, side == 0 ? attacker : defender));
                groups.Add(group with
                {
                    Suited = suited,
                    Charges = side == 0 && group.Charges == 0 ? game.GroundCombat.Rules.Assault?.FieldCharge?.Count ?? 0 : group.Charges,
                });
            }
        }
        // They are in the fight now and no longer with the others of their ship. Their vehicles stay aboard it.
        List<GroupState> TakeFit(ShipTroopsDB troops)
        {
            troops.Groups = troops.Groups.Select((g, i) => g with { Id = i + 1 }).ToList();
            var fit = ColonyAssaults.Fit(game, troops.Groups, troops.Since, at);
            // Theirs is the next party.
            stayedAboard.AddRange(ColonyAssaults.StayOutside(parties.Count + 1, troops.Groups, fit, runner));
            for (int i = 0; i < fit.Count; i++)
            {
                int aboard = troops.Groups.FindIndex(g => g.Id == fit[i].Id);
                if (ColonyAssaults.Parked(troops.Groups[aboard], runner) is { } parked)
                {
                    string split = FormattableString.Invariant($"{troops.OwningEntity!.Id}-{at.Ticks}-{parked.Id}");
                    troops.Groups[aboard] = parked with { SplitId = split };
                    fit[i] = fit[i] with { SplitId = split };
                }
                else
                    troops.Groups.RemoveAt(aboard);
            }
            return fit;
        }
        GoesIn(0, from.Id, NameOf(from), rules.BoardersHaveSuits, TakeFit(from.Need<ShipTroopsDB>()));
        if (ship.TryGetDataBlob<ShipTroopsDB>(out var garrison) && garrison.NextEvent == null)
            GoesIn(1, ship.Id, "Troops", rules.TroopsHaveSuits, TakeFit(garrison));
        if (game.StartingGameData.GroundGroups.TryGetValue(rules.MilitiaGroup, out var militia))
            GoesIn(1, -1, "Crew", rules.CrewHasSuits, Militia((int)(ShipCrew.CrewAboard(ship) * rules.CrewMilitiaShare), militia, rules.MostMilitiaGroups, runner));

        ulong seed = SeedTree.Derive(SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "ship-boarding", at.Ticks), "ship", NameOf(ship));
        var fight = clash.Start(seed, map, groups);
        var db = new InteriorFightDB
        {
            Fight = fight, Started = at, Factions = new[] { attacker, defender }, Parties = parties, Frames = { fight }, StayedOutside = stayedAboard, KnownHealth = InteriorMaps.HealthOf(ship, map),
        };
        ship.SetDataBlob(db);
        Tell(ship, at, $"{ColonyAssaults.Living(groups.Where(g => g.Side == 0).Select(g => g.State))} people of {FactionName(game, attacker)} from {NameOf(from)} board {NameOf(ship)}. "
            + $"{ColonyAssaults.Living(groups.Where(g => g.Side == 1).Select(g => g.State))} people of {FactionName(game, defender)} defend it.", attacker, defender);
        Schedule(ship, db, at);
    }

    /// <summary>So many people of a crew or barracks in groups like this one. The last takes who is left.</summary>
    internal static IEnumerable<GroupState> Militia(int people, GroundGroupBlueprint like, int mostGroups, ClashRunner runner)
    {
        for (int i = 1; i <= mostGroups && people > 0; i++)
        {
            var group = GroupState.Fresh(i, like, 1, default, 0, 0, runner);
            var members = new List<GroupMembers>();
            foreach (var m in group.Members)
            {
                int count = Math.Min(m.Count, people);
                people -= count;
                if (count > 0)
                    members.Add(m with { Count = count });
            }
            yield return group with { Members = members, Ammo = runner.FullAmmo(members.ToDictionary(m => m.DesignId, m => m.Count)) };
        }
    }

    static void Schedule(Entity ship, InteriorFightDB db, DateTime at)
    {
        var rules = ship.Manager.Game.GroundCombat.Rules;
        db.NextEvent = Book(ship, at.AddSeconds(Math.Max(1, Math.Ceiling(rules.Boarding!.BeatsPerStep * rules.Interior!.BeatSeconds))));
    }

    /// <summary>The next beats of a fight in a ship. The ship can be lost in any of them, which ends it at once (<see cref="ShipLost"/>).</summary>
    internal static void Goes(Entity ship, DateTime at)
    {
        if (!ship.IsValid || !ship.TryGetDataBlob<InteriorFightDB>(out var db) || !db.IsShip || db.NextEvent != at)
            return;
        var game = ship.Manager.Game;
        var clash = new InteriorClash(game.GroundCombat.Runner);
        var blasts = InteriorMaps.BlastsOn(ship, HomeOf(ship, db));
        game.Damage.BringUpToDate(ship);
        if (db.NextEvent == null)
            return;
        db.Fight = InteriorMaps.Refreshed(db.Fight!, ship, db.KnownHealth);
        for (int i = 0; i < Math.Max(1, RulesOf(game).BeatsPerStep) && !db.Over; i++)
        {
            var fight = clash.Run(db.Fight, 1, blasts);
            if (db.NextEvent == null)
                return;
            var before = db.Fight.Map;
            db.Fight = fight;
            db.Frames.Add(fight with { Events = Array.Empty<ClashEvent>() });
            Burn(ship, before, fight.Map);
            if (db.NextEvent == null)
                return;
        }
        db.KnownHealth = InteriorMaps.HealthOf(ship, db.Fight.Map);
        if (db.Over)
            End(ship, db, db.Fight, at);
        else
            Schedule(ship, db, at);
    }

    /// <summary>What the fires in its rooms have wrecked in a beat, one that went out in it too, the ship's components suffer.</summary>
    static void Burn(Entity ship, InteriorMap before, InteriorMap after)
    {
        var parts = ship.Need<ComponentInstancesDB>().BySlot;
        var burned = new List<ComponentDamage>();
        foreach (var room in after.Rooms.Where(r => r.Burnt > before.Rooms[r.Id].Burnt && parts.ContainsKey(r.SlotId)))
        {
            float health = parts[room.SlotId].HealthPercent;
            float left = Math.Max(0, health - (float)((room.Burnt - before.Rooms[room.Id].Burnt) / 100));
            burned.Add(new ComponentDamage(room.SlotId, health, left, left <= 0));
        }
        if (burned.Count > 0)
            DamageResultApplier.Apply(ship, new DamageResult(DamageStatus.Completed, "", burned, Array.Empty<Breach>(), Array.Empty<DebrisBody>()));
    }

    /// <summary>The ship that the boarders came from, or null when they cannot go back to it.</summary>
    static Entity? HomeOf(Entity ship, InteriorFightDB db)
        => ship.Manager.TryGetEntityById(db.Parties.First(p => p.Side == 0).ArmyId, out var home) && home.IsValid && home.FactionOwnerID == db.Factions[0] ? home : null;

    /// <summary>A group from a fight with its vehicles, which are taken out of those aboard; without any there, only the soldiers.</summary>
    internal static GroupState WithVehicles(List<GroupState> aboard, GroupState back)
    {
        int parked = back.SplitId == null ? -1 : aboard.FindIndex(g => g.SplitId == back.SplitId);
        if (parked < 0)
            return back with { SplitId = null };
        var whole = ColonyAssaults.Rejoined(aboard[parked], back);
        aboard.RemoveAt(parked);
        return whole;
    }

    /// <summary>Troops come aboard from a fight. The hurt are carried, and some of them get well.</summary>
    static void ComeAboard(Entity ship, IEnumerable<InteriorGroup> groups, DateTime at)
    {
        var wounded = new Dictionary<string, int>();
        var coming = groups.Select(g => ColonyAssaults.CarryOff(g.State, wounded)).ToList();
        if (coming.Count == 0)
            return;
        var troops = TroopsOf(ship);
        coming = coming.Select(g => WithVehicles(troops.Groups, g)).ToList();
        troops.Groups.AddRange(GroundBattle.TakeHome(coming, wounded, ship.Manager.Game.GroundCombat.Runner));
        troops.Groups = troops.Groups.Select((g, i) => g with { Id = i + 1 }).ToList();
        troops.Since = at;
    }

    /// <summary>
    /// It is decided. When the boarders have won, the ship is theirs, whoever is left of the others is their prisoner, and they stay aboard.
    /// When they have not, they go back to where they came from; those who surrendered, and all when there is no way back, are prisoners.
    /// </summary>
    static void End(Entity ship, InteriorFightDB db, InteriorFight fight, DateTime at)
    {
        db.NextEvent = null;
        var game = ship.Manager.Game;
        bool captured = fight.Outcome == InteriorOutcome.Captured;
        int attacker = db.Factions[0], defender = db.Factions[1];
        int Lost(int side) => fight.Groups.Where(g => g.Side == side).Sum(g => g.State.CountWithAny(GroundCondition.Out))
            - db.Frames[0].Groups.Where(g => g.Side == side).Sum(g => g.State.CountWithAny(GroundCondition.Out));
        var home = HomeOf(ship, db);
        var boarders = fight.Groups.Where(g => g.Side == 0).ToList();
        var garrison = fight.Groups.Where(g => g.Side == 1 && PartyOf(db, g).ArmyId >= 0).ToList();

        if (ship.TryGetDataBlob<ShipCrewDB>(out var crew))
            crew.Aboard -= Math.Min(ShipCrew.CrewAboard(ship), fight.Groups.Where(g => g.Side == 1 && PartyOf(db, g).ArmyId < 0).SelectMany(g => g.State.Members).Where(m => GroundConditions.IsLost(m.Condition)).Sum(m => m.Count));

        int prisoners;
        string name = NameOf(ship);
        if (captured)
        {
            prisoners = ColonyAssaults.Living(garrison.Select(g => g.State)) + ShipCrew.Aboard(ship);
            if (ship.TryGetDataBlob<ShipTroopsDB>(out var unfit))
            {
                prisoners += ColonyAssaults.LivingPeople(unfit.Groups, game.GroundCombat.Runner);
                ship.RemoveDataBlob<ShipTroopsDB>();
            }
            ComeAboard(ship, boarders.Where(g => home == null || !g.State.Withdrawn), at);
            if (home != null)
                ComeAboard(home, boarders.Where(g => g.State.Withdrawn), at);
            ShipCapture.Take(ship, attacker, home, at);
        }
        else
        {
            prisoners = ColonyAssaults.Living(boarders.Where(g => home == null || g.Surrendered).Select(g => g.State));
            if (home != null)
                ComeAboard(home, boarders.Where(g => !g.Surrendered), at);
            ComeAboard(ship, garrison, at);
        }
        if (prisoners > 0)
        {
            var held = SalvageFactionDB.Of(game.Factions[captured ? attacker : defender]).Prisoners;
            int from = captured ? defender : attacker;
            held[from] = held.GetValueOrDefault(from) + prisoners;
        }

        string attackers = FactionName(game, attacker), defenders = FactionName(game, defender);
        Tell(ship, at, (captured ? $"{attackers} has taken {name} from {defenders}." : $"{defenders} has held {name} against {attackers}.")
            + $" {attackers} lost {Lost(0)} people and {defenders} {Lost(1)}" + (prisoners > 0 ? $"; {prisoners} were taken prisoner." : "."), attacker, defender);
    }

    /// <summary>A ship that is fought over is about to be destroyed. Those of the boarders who are outside get away; the others go down with it.</summary>
    internal static void ShipLost(Entity ship)
    {
        if (!IsFoughtOver(ship))
            return;
        var db = ship.Need<InteriorFightDB>();
        var at = ship.StarSysDateTime;
        db.NextEvent = null;
        db.Fight = db.Fight! with { Outcome = InteriorOutcome.Destroyed };
        var boarders = db.Fight.Groups.Where(g => g.Side == 0).ToList();
        bool GetsAway(InteriorGroup g) => g.State.Withdrawn || g.Room == InteriorMap.Outside;
        var home = HomeOf(ship, db);
        if (home != null)
            ComeAboard(home, boarders.Where(GetsAway), at);
        int lost = ColonyAssaults.Living(boarders.Where(g => home == null || !GetsAway(g)).Select(g => g.State));
        Tell(ship, at, $"{NameOf(ship)} was destroyed while it was fought over. {lost} people of {FactionName(ship.Manager.Game, db.Factions[0])} were lost with it.", db.Factions[0], db.Factions[1]);
    }

    static string NameOf(Entity ship) => ship.Need<NameDB>().DefaultName;
    static string FactionName(Game game, int id) => game.Factions[id].Need<NameDB>().DefaultName;

    static void Tell(Entity ship, DateTime at, string what, int factionId, int otherId)
        => ship.Manager.Game.Events.Publish(Event.Create(EventType.ShipBoarding, at, what, factionId, ship.Manager.ManagerID, ship.Id, new List<int> { factionId, otherId }, otherId));
}

/// <summary>Has a boarding party arrive (<see cref="ShipTroopsDB.NextEvent"/>), and fights the next beats in a ship (<see cref="InteriorFightDB.NextEvent"/>).</summary>
public class ShipBoardingProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime)
    {
        ShipBoarding.Goes(entity, atDateTime);
        ShipBoarding.Arrive(entity, atDateTime);
    }
}

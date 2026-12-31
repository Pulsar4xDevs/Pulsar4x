using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Salvage;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Assaults on colonies. An army with orders to attack that stands at a hostile colony, with no hostile army left in its way, goes in: its
/// people, while its vehicles wait outside, fight from room to room (<see cref="InteriorClash"/>) through the colony's facilities as they are laid out, against the armies
/// there, those that muster there, the trained soldiers in its barracks and a militia of its people. Whoever holds them in the end has the colony (<see cref="ColonyCapture"/>). An instance
/// processor fights a few beats at a time, at the times that the clock would have them fought.
/// </summary>
public static class ColonyAssaults
{
    static GroundAssaultRulesBlueprint RulesOf(Game game) => game.GroundCombat.Rules.Assault!;

    static bool IsLiving(GroupMembers m) => (m.Condition & GroundCondition.Out) == 0;
    internal static int Living(IEnumerable<GroupState> groups) => groups.Sum(g => g.Members.Where(IsLiving).Sum(m => m.Count));

    /// <summary>
    /// The building that a colony without facilities is fought over in: the first of the rules that fits what it has and the air it is in. Data without one that
    /// fits give the first building there is.
    /// </summary>
    public static GroundStructureBlueprint StructureOf(Entity colony)
    {
        var game = colony.Manager.Game;
        var data = game.StartingGameData;
        var interior = game.GroundCombat.Rules.Interior!;
        bool breathable = InteriorAtmosphere.Danger(InteriorAtmosphere.Of(colony.Need<ColonyInfoDB>().PlanetEntity, data), interior) < interior.BadAirOutChance;
        var has = colony.TryGetDataBlob<ComponentInstancesDB>(out var parts) ? parts.AllComponents.Values.Select(c => c.Design.TemplateID).ToHashSet() : new();
        var choice = RulesOf(game).Structures.FirstOrDefault(c => data.GroundStructures.ContainsKey(c.Structure) && (c.Breathable ?? breathable) == breathable
            && (c.Installations.Count == 0 || c.Installations.Any(has.Contains)));
        return choice != null ? data.GroundStructures[choice.Structure] : data.GroundStructures.Values.OrderBy(s => s.UniqueID, StringComparer.Ordinal).First();
    }

    /// <summary>What is fought over (<see cref="InteriorFightDB.StructureId"/>), in words.</summary>
    internal static string NameOf(Game game, string structureId) => structureId == InteriorMaps.ColonyLayoutId ? "Facilities"
        : game.StartingGameData.GroundStructures.TryGetValue(structureId, out var structure) ? structure.Name : structureId;

    // ----- who goes in -----

    /// <summary>A group as it is after some time in quiet at a place, or aboard a ship: rested, with the ammunition that it had.</summary>
    internal static GroupState Rested(GroupState g, DateTime since, DateTime at, ClashRunner runner)
    {
        var battle = runner.Rules.Battle!;
        int all = g.Members.Sum(m => m.Count), lost = g.CountWithAny(GroundCondition.Out);
        double morale = Math.Max(g.Morale, Math.Min(100 - battle.MoraleCapPerLoss * lost / all, g.Morale + battle.MoralePerNight * Math.Max(0, (at - since).TotalDays)));
        return g with
        {
            Morale = morale, Mood = ClashState.MoodOf(GroupMood.Steady, morale, lost, all, runner.Clash), Suppression = 0, DugIn = 0, Withdrawn = false, Action = GroupAction.Hold,
        };
    }

    /// <summary>A group with all its ammunition, supplies and fuel drawn from the ship that it is aboard. Of rations it has what it had: only a colony has more.</summary>
    internal static GroupState Rearmed(GroupState g, ClashRunner runner)
        => g with { Ammo = GroundRefit.Full(g, runner).ToDictionary(a => a.Key, a => a.Key == ClashRunner.Rations ? Math.Min(a.Value, g.Ammo.GetValueOrDefault(a.Key)) : a.Value) };

    static bool IsPerson(GroupMembers m, ClashRunner runner) => runner.PieceOf(m.DesignId).IsPerson;
    internal static int LivingPeople(IEnumerable<GroupState> groups, ClashRunner runner)
        => groups.Sum(g => g.Members.Where(m => IsLiving(m) && IsPerson(m, runner)).Sum(m => m.Count));

    /// <summary>
    /// The groups that can fight in a building or ship: people who are neither broken nor running, as they are now. Of a group with vehicles only
    /// the living soldiers are in it (<see cref="Parked"/> has the rest); one without any cannot go.
    /// </summary>
    internal static List<GroupState> Fit(Game game, IEnumerable<GroupState> groups, DateTime since, DateTime at)
    {
        var runner = game.GroundCombat.Runner;
        var fit = new List<GroupState>();
        foreach (var g in groups.Where(g => g.Members.Any(m => IsLiving(m) && IsPerson(m, runner))))
        {
            // The dead soldiers count for how the others feel, the vehicles do not.
            var parked = Parked(g, runner);
            var people = Rested(g with
            {
                Members = g.Members.Where(m => IsPerson(m, runner)).ToList(),
                Ammo = parked == null ? g.Ammo : g.Ammo.Select(a => (a.Key, Left: a.Value - parked.Ammo.GetValueOrDefault(a.Key))).Where(a => a.Left > 0 || !ClashRunner.IsStock(a.Key)).ToDictionary(a => a.Key, a => a.Left),
            }, since, at, runner);
            if (people.Mood < GroupMood.Routing)
                fit.Add(parked == null ? people : people with { Members = people.Members.Where(IsLiving).ToList() });
        }
        return fit;
    }

    /// <summary>
    /// What stays outside of a group when its soldiers go in: the vehicles, with their fuel, supplies and share of the ammunition, and whoever is
    /// dead. Null for a group without vehicles, which goes in whole.
    /// </summary>
    internal static GroupState? Parked(GroupState g, ClashRunner runner)
    {
        if (g.Members.All(m => IsPerson(m, runner)))
            return null;
        IReadOnlyDictionary<string, int> Full(bool people) => runner.FullAmmo(g.Members.Where(m => IsLiving(m) && IsPerson(m, runner) == people)
            .GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count)));
        var (go, stay) = (Full(true), Full(false));
        return g with
        {
            Members = g.Members.Where(m => !IsLiving(m) || !IsPerson(m, runner)).ToList(),
            Ammo = g.Ammo.ToDictionary(a => a.Key, a => go.GetValueOrDefault(a.Key) is > 0 and var theirs
                ? (int)((long)a.Value * stay.GetValueOrDefault(a.Key) / (theirs + stay.GetValueOrDefault(a.Key))) : a.Value),
        };
    }

    /// <summary>What of a party's groups does not go in with those who are fit to.</summary>
    /// <param name="number">The party's (<see cref="AssaultParty.Number"/>).</param>
    internal static IEnumerable<AssaultBystander> StayOutside(int number, IEnumerable<GroupState> groups, IReadOnlyCollection<GroupState> fit, ClashRunner runner)
        => groups.Select(g => fit.Any(f => f.Id == g.Id) ? Parked(g, runner) : g).OfType<GroupState>().Where(g => g.Members.Any(IsLiving))
            .Select(g => new AssaultBystander(number * 1000 + g.Id, g.GroupDesignId, Living(new[] { g }), g.Members.Where(IsLiving).All(m => !IsPerson(m, runner))));

    /// <summary>The soldiers of a group are back with what stayed outside of it: their morale is the group's.</summary>
    internal static GroupState Rejoined(GroupState parked, GroupState back)
        => back with
        {
            Id = parked.Id, SplitId = null, Members = back.Members.Concat(parked.Members).ToList(),
            Ammo = back.Ammo.Concat(parked.Ammo).GroupBy(a => a.Key).ToDictionary(a => a.Key, a => a.Sum(x => x.Value)),
        };

    static bool IsAt(Entity army, RoutePoint site, DateTime at)
    {
        var rules = GroundArmies.RulesOf(army.Manager.Game);
        double radius = GroundArmies.RadiusM(GroundArmies.BodyOf(army));
        return LandRoutes.DistanceKm(army.Need<ArmyDB>().PlaceAt(at, rules, radius), site, radius) <= rules.ContactKm;
    }

    /// <summary>The colony that a free army would now assault, or null.</summary>
    internal static Entity? Target(Entity entity, DateTime at)
    {
        var army = entity.Need<ArmyDB>();
        var game = entity.Manager.Game;
        var rules = game.GroundCombat.Rules;
        if (army.Posture != ArmyPosture.Attack || army.Marching || rules.Assault == null || rules.Interior == null || game.StartingGameData.GroundStructures.Count == 0)
            return null;
        var colony = GroundArmies.BodyOf(entity).ColoniesOnBody().Where(c => c.IsValid && GroundArmies.Hostile(game, entity.FactionOwnerID, c.FactionOwnerID)
            && !(c.TryGetDataBlob<InteriorFightDB>(out var fight) && !fight.Over) && GroundArmies.SiteOf(c) is { } site && IsAt(entity, site, at)).OrderBy(c => c.Id).FirstOrDefault();
        return colony != null && Fit(game, army.Groups, army.RouteStarted, at).Count > 0 && !Garrisons.Bars(colony, entity, at) ? colony : null;
    }

    // ----- the fight -----

    /// <summary>
    /// The army goes in, with every other one of its faction there that has orders to attack. In the building are the armies of the colony's
    /// faction that are there, those just beaten outside and those still mustering among them, the trained soldiers who are in no army, and the militia; those hold the objectives first.
    /// </summary>
    internal static void Begin(Entity colony, Entity army, DateTime at)
    {
        var game = colony.Manager.Game;
        var rules = RulesOf(game);
        var interior = game.GroundCombat.Rules.Interior!;
        var runner = game.GroundCombat.Runner;
        var clash = new InteriorClash(runner);
        var body = GroundArmies.BodyOf(army);
        var site = GroundArmies.SiteOf(colony)!.Value;
        int attacker = army.FactionOwnerID, defender = colony.FactionOwnerID;
        string FactionName(int id) => game.Factions[id].Need<NameDB>().DefaultName;

        // The siege is fought on the colony's saved layout: made now if founding left it pending.
        Pulsar4X.Colonies.Layout.ColonyLayouts.Saved(colony);
        // A building of the data that lies in ruins is fought over again until it is repaired.
        string structureId = colony.TryGetDataBlob<ColonyRuinsDB>(out var ruins) && game.StartingGameData.GroundStructures.ContainsKey(ruins.StructureId) ? ruins.StructureId
            : InteriorMaps.HasLayout(colony) ? InteriorMaps.ColonyLayoutId : StructureOf(colony).UniqueID;
        var outside = InteriorAtmosphere.Of(body, game.StartingGameData);
        var map = ColonyRuins.MapOf(colony, structureId, outside, at);
        bool badAir = map.Rooms.Select(r => r.Air).Append(outside).Any(air => InteriorAtmosphere.Danger(air, interior) >= interior.BadAirOutChance);

        var parties = new List<AssaultParty>();
        var groups = new List<InteriorGroup>();
        var stayedOutside = new List<AssaultBystander>();
        var posts = Posts(map);
        int posted = 0;
        void GoesIn(int side, int armyId, string name, IEnumerable<GroupState> fit)
        {
            int number = parties.Count + 1;
            parties.Add(new AssaultParty(number, side, armyId, name));
            foreach (var g in fit)
            {
                var group = clash.Group(side, side == 0 ? InteriorMap.Outside : posts[posted++ % posts.Count], (g with { Id = number * 1000 + g.Id }).Equipped(game, side == 0 ? attacker : defender));
                groups.Add(group with
                {
                    Suited = badAir && (side == 0 ? rules.AttackersHaveSuits : rules.GarrisonHasSuits),
                    Charges = side == 0 && group.Charges == 0 ? rules.FieldCharge?.Count ?? 0 : group.Charges,
                });
            }
        }
        void ArmiesGoIn(int side, IEnumerable<(Entity Entity, ArmyDB Army)> armies)
        {
            foreach (var (entity, its) in armies.Where(a => IsAt(a.Entity, site, at)).ToList())
            {
                SeaTransports.GivesUp(entity, at);
                GroundFuel.Settle(its, at, body);
                its.Groups = its.Groups.Select((g, i) => g with { Id = i + 1 }).ToList();
                var fit = Fit(game, its.Groups, its.RouteStarted, at);
                if (side == 0 && fit.Count == 0)
                    continue;
                GoesIn(side, entity.Id, entity.Need<NameDB>().DefaultName, fit);
                stayedOutside.AddRange(StayOutside(parties.Count, its.Groups, fit, runner));
                (its.AssaultId, its.NextEvent) = (colony.Id, null);
                // Those who muster to reinforce an army still do when the colony has been held.
                if (its.ReadyAt == null)
                    its.ReinforcesId = -1;
                // Whoever was still on the road to it is in it now.
                its.StandAt(site, at);
            }
        }
        // Whoever is aboard a flotilla there comes off it, to attack or defend the place.
        foreach (var (entity, _) in GroundArmies.FreeArmies(body).Where(a => (a.Entity.FactionOwnerID == defender || a.Entity.FactionOwnerID == attacker && !a.Army.Marching) && IsAt(a.Entity, site, at)).ToList())
            if (SeaTransports.CargoOf(entity) is { } cargo)
                SeaTransports.Land(cargo, entity, site, at);
        ArmiesGoIn(0, GroundArmies.FreeArmies(body).Where(a => a.Entity.FactionOwnerID == attacker && a.Army.Posture == ArmyPosture.Attack && !a.Army.Marching));
        ArmiesGoIn(1, GroundArmies.FreeArmies(body).Concat(Mustering(body)).Where(a => a.Entity.FactionOwnerID == defender));
        int room = game.GroundCombat.Rules.Clash!.MostGroupsPerSide - groups.Count(g => g.Side == 1);
        if (GroundTraining.TrainedSoldiers(colony) is > 0 and var trained && room > 0 && game.StartingGameData.GroundGroups.TryGetValue(rules.MilitiaGroup, out var section))
            GoesIn(1, AssaultParty.Barracks, "Barracks", ShipBoarding.Militia(trained, section, room, runner));
        // Nobody takes up arms for those who have only just taken the place.
        double people = Workforce.PopulationOf(colony);
        if (people > 0 && !colony.HasDataBlob<ColonyOccupationDB>() && game.StartingGameData.GroundGroups.TryGetValue(rules.MilitiaGroup, out var militia))
            GoesIn(1, -1, "Militia", Enumerable.Range(1, (int)Math.Clamp(people / rules.PeoplePerMilitiaGroup, rules.LeastMilitiaGroups, rules.MostMilitiaGroups))
                .Select(i => GroupState.Fresh(i, militia, 1, default, 0, 0, runner)));

        ulong seed = SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "colony-assault", at.Ticks);
        seed = SeedTree.Derive(SeedTree.Derive(seed, "latitude", BitConverter.DoubleToInt64Bits(site.LatitudeDeg)), "longitude", BitConverter.DoubleToInt64Bits(site.LongitudeDeg));
        var fight = clash.Start(seed, map, groups);
        var db = new InteriorFightDB { Fight = fight, StructureId = structureId, Started = at, Factions = new[] { attacker, defender }, Parties = parties, Frames = { fight }, StayedOutside = stayedOutside };
        colony.SetDataBlob(db);
        Tell(colony, at, $"{string.Join(" and ", parties.Where(p => p.Side == 0).Select(p => p.Name))} of {FactionName(attacker)} assaults the {NameOf(game, structureId).ToLowerInvariant()} of "
            + $"{colony.Need<NameDB>().DefaultName}. {Living(groups.Where(g => g.Side == 1).Select(g => g.State))} people of {FactionName(defender)} defend it.", attacker, defender);
        Schedule(colony, db, at);
    }

    static IEnumerable<(Entity Entity, ArmyDB Army)> Mustering(Entity body)
        => body.Manager.GetAllEntitiesWithDataBlob<ArmyDB>().Where(e => e.IsValid && GroundArmies.BodyOf(e) == body).OrderBy(e => e.Id).Select(e => (e, e.Need<ArmyDB>()))
            .Where(a => a.Item2.ReadyAt != null && a.Item2.AssaultId < 0);

    /// <summary>The people who went into a fight from the barracks.</summary>
    static int WentFromBarracks(InteriorFightDB db)
        => db.Parties.Where(p => p.ArmyId == AssaultParty.Barracks).Sum(p => db.Frames[0].Groups.Where(g => g.State.Id / 1000 == p.Number).Sum(g => g.State.Members.Sum(m => m.Count)));

    /// <summary>How many of a colony's trained soldiers are now fighting inside it. They are still in its pool until that is over.</summary>
    internal static int BarracksInFight(Entity? colony)
        => colony != null && colony.IsValid && colony.TryGetDataBlob<InteriorFightDB>(out var db) && !db.Over ? WentFromBarracks(db) : 0;

    /// <summary>The rooms in the order that defenders are posted in: the objectives, then the others, the furthest from the outside first.</summary>
    internal static List<int> Posts(InteriorMap map)
    {
        var depth = new Dictionary<int, int> { [InteriorMap.Outside] = 0 };
        var next = new Queue<int>(depth.Keys);
        while (next.TryDequeue(out int room))
            foreach (int beyond in map.Around(room).Where(p => p.Kind == PassageKind.Door).Select(p => p.Beyond(room)))
                if (depth.TryAdd(beyond, depth[room] + 1))
                    next.Enqueue(beyond);
        return map.Rooms.OrderByDescending(r => r.Objective).ThenByDescending(r => depth.GetValueOrDefault(r.Id)).ThenBy(r => r.Id).Select(r => r.Id).ToList();
    }

    static void Schedule(Entity colony, InteriorFightDB db, DateTime at)
    {
        var rules = colony.Manager.Game.GroundCombat.Rules;
        db.NextEvent = at.AddSeconds(Math.Max(1, Math.Ceiling(rules.Assault!.BeatsPerStep * rules.Interior!.BeatSeconds)));
        colony.Manager.ManagerSubpulses.AddEntityInterupt(db.NextEvent.Value, nameof(ColonyAssaultProcessor), colony);
    }

    /// <summary>The next beats of an assault.</summary>
    internal static void Goes(Entity colony, DateTime at)
    {
        if (!colony.IsValid || !colony.TryGetDataBlob<InteriorFightDB>(out var db) || db.NextEvent != at || db.Fight is not { } fight)
            return;
        var game = colony.Manager.Game;
        var clash = new InteriorClash(game.GroundCombat.Runner);
        for (int i = 0; i < Math.Max(1, RulesOf(game).BeatsPerStep) && fight.Outcome == InteriorOutcome.Undecided; i++)
        {
            fight = clash.Run(fight, 1);
            db.Frames.Add(fight with { Events = Array.Empty<ClashEvent>() });
        }
        db.Fight = fight;
        if (db.Over)
            End(colony, db, fight, at);
        else
            Schedule(colony, db, at);
    }

    /// <summary>The hurt of a group are carried off, as in the night after a clash.</summary>
    /// <param name="wounded">Counts them, by design.</param>
    internal static GroupState CarryOff(GroupState group, Dictionary<string, int> wounded)
    {
        var members = new List<GroupMembers>();
        foreach (var m in group.Members)
        {
            bool hurt = IsLiving(m) && m.Condition != GroundCondition.NoEffect;
            if (hurt)
                wounded[m.DesignId] = wounded.GetValueOrDefault(m.DesignId) + m.Count;
            members.Add(hurt ? m with { Condition = m.Condition | GroundCondition.Out | GroundCondition.CarriedOff } : m);
        }
        return group with { Members = members };
    }

    /// <summary>
    /// It is decided. Everybody goes back to their army; those of the beaten side who gave themselves up stay prisoners. A beaten garrison goes
    /// to the nearest colony of its faction that land leads to, or lays down its arms, as beaten attackers without a home do (<see cref="ArmyHomes"/>). The soldiers of the barracks are back in the pool, as many as would be back in an
    /// army, or prisoners when the colony is lost. All prisoners are the victor's (<see cref="SalvageFactionDB.Prisoners"/>).
    /// </summary>
    static void End(Entity colony, InteriorFightDB db, InteriorFight fight, DateTime at)
    {
        db.NextEvent = null;
        var game = colony.Manager.Game;
        var runner = game.GroundCombat.Runner;
        var body = colony.Need<ColonyInfoDB>().PlanetEntity;
        var site = GroundArmies.SiteOf(colony)!.Value;
        bool captured = fight.Outcome == InteriorOutcome.Captured;
        int beaten = captured ? 1 : 0;
        int Lost(int side) => fight.Groups.Where(g => g.Side == side).Sum(g => g.State.CountWithAny(GroundCondition.Out))
            - db.Frames[0].Groups.Where(g => g.Side == side).Sum(g => g.State.CountWithAny(GroundCondition.Out));
        int prisoners = Living(fight.Groups.Where(g => g.Side == beaten && g.Surrendered).Select(g => g.State));

        ColonyRuins.Leave(colony, db.StructureId, fight.Map, at);
        foreach (var party in db.Parties.Where(p => p.ArmyId == -1))
        {
            var militia = fight.Groups.Where(g => g.State.Id / 1000 == party.Number).ToList();
            // Its dead were people of the colony, and so are those whom the attackers lead away.
            NavalAcademyCourse.TakePeople(colony.Need<ColonyInfoDB>(), militia.SelectMany(g => g.State.Members).Where(m => GroundConditions.IsLost(m.Condition)).Sum(m => m.Count)
                + (captured ? Living(militia.Where(g => g.Surrendered).Select(g => g.State)) : 0));
        }
        foreach (var party in db.Parties.Where(p => p.ArmyId == AssaultParty.Barracks))
        {
            var soldiers = fight.Groups.Where(g => g.State.Id / 1000 == party.Number).ToList();
            var wounded = new Dictionary<string, int>();
            int back = captured ? 0 : Living(GroundBattle.TakeHome(soldiers.Select(g => CarryOff(g.State, wounded)).ToList(), wounded, runner));
            if (captured)
                prisoners += Living(soldiers.Where(g => !g.Surrendered).Select(g => g.State));
            GroundTraining.TakeTrained(colony, WentFromBarracks(db) - back);
        }
        if (captured)
            ColonyCapture.Take(colony, db.Factions[0], at);

        foreach (var party in db.Parties)
        {
            if (!colony.Manager.TryGetEntityById(party.ArmyId, out var entity) || !entity.TryGetDataBlob<ArmyDB>(out var army) || army.AssaultId != colony.Id)
                continue;
            army.AssaultId = -1;
            army.StandAt(site, at);
            var went = fight.Groups.Where(g => g.State.Id / 1000 == party.Number).ToDictionary(g => g.State.Id % 1000);
            var wounded = new Dictionary<string, int>();
            var home = new List<GroupState>();
            foreach (var g in army.Groups)
            {
                if (!went.TryGetValue(g.Id, out var end))
                {
                    home.Add(g);
                    continue;
                }
                // Of those who gave themselves up the army still has the vehicles.
                var parked = Parked(g, runner);
                if (!(end.Surrendered && end.Side == beaten))
                {
                    var back = CarryOff(end.State with { Id = g.Id }, wounded);
                    home.Add(parked == null ? back : Rejoined(parked, back));
                }
                else if (parked != null)
                    home.Add(parked);
            }
            army.Groups = GroundBattle.TakeHome(home, wounded, runner);
            if (army.Groups.Count == 0)
            {
                entity.Destroy();
                continue;
            }
            // Who still mustered goes as he is.
            if (captured && party.Side == 1)
                (army.ReadyAt, army.GoesOnTo, army.ReinforcesId) = (null, null, -1);
            if (party.Side == 0 && beaten == 0 && ArmyHomes.MustSurrender(entity, at))
            {
                prisoners += GroundArmyUpkeep.SoldiersIn(army.Groups, runner.Data);
                entity.Destroy();
                continue;
            }
            if (party.Side == beaten)
                army.NoContactBefore = at.AddHours(GroundArmies.RulesOf(game).HoursToBreakAway);
            if (party.Side == 0)
            {
                bool goes = army.Posture == ArmyPosture.Withdraw;
                // Neither goes on by itself: a garrison stays, and another try needs an order.
                army.Posture = ArmyPosture.Defend;
                if (captured && !(colony.Manager.TryGetEntityById(army.HomeColonyId, out var homeColony) && homeColony.FactionOwnerID == entity.FactionOwnerID))
                    army.HomeColonyId = colony.Id;
                if (goes && ArmyHomes.HomeOf(entity) is { } back && GroundArmies.SiteOf(back) is { } backSite && GroundArmies.March(entity, backSite, at))
                    army.Posture = ArmyPosture.Withdraw;
            }
            else if (captured && !Retreats(entity, army, site, at))
            {
                prisoners += GroundArmyUpkeep.SoldiersIn(army.Groups, runner.Data);
                entity.Destroy();
            }
        }

        SalvageFactionDB.TakePrisoners(game, db.Factions[1 - beaten], db.Factions[beaten], prisoners);
        string Name(int side) => game.Factions.TryGetValue(db.Factions[side], out var faction) ? faction.Need<NameDB>().DefaultName : "nobody";
        Tell(colony, at, (captured ? $"{Name(0)} has taken {colony.Need<NameDB>().DefaultName} from {Name(1)}." : $"{Name(1)} has held {colony.Need<NameDB>().DefaultName} against {Name(0)}.")
            + $" {Name(0)} lost {Lost(0)} people and {Name(1)} {Lost(1)}" + (prisoners > 0 ? $"; {prisoners} were taken prisoner." : "."), db.Factions[0], db.Factions[1]);
        foreach (var (army, _) in GroundArmies.FreeArmies(body).Concat(Mustering(body)).ToList())
            GroundArmies.Plan(army, at);
    }

    /// <summary>A garrison that has lost its colony sets out for the nearest one that its faction still has on the body. False when no land leads to any.</summary>
    static bool Retreats(Entity entity, ArmyDB army, RoutePoint from, DateTime at)
    {
        var body = GroundArmies.BodyOf(entity);
        double radius = GroundArmies.RadiusM(body);
        foreach (var (colony, site) in body.ColoniesOnBody().Where(c => c.FactionOwnerID == entity.FactionOwnerID).Select(c => (Colony: c, Site: GroundArmies.SiteOf(c)))
                     .Where(c => c.Site != null).OrderBy(c => LandRoutes.DistanceKm(from, c.Site!.Value, radius)).ThenBy(c => c.Colony.Id))
            if (GroundArmies.March(entity, site!.Value, at))
            {
                (army.HomeColonyId, army.Posture) = (colony.Id, ArmyPosture.Withdraw);
                return true;
            }
        return false;
    }

    internal static void Tell(Entity colony, DateTime at, string what, int factionId, int otherId)
        => colony.Manager.Game.Events.Publish(Event.Create(EventType.ColonyAssault, at, what, factionId, colony.Manager.ManagerID, colony.Id, new List<int> { factionId, otherId }, otherId));
}

/// <summary>Fights the next beats of the assault on a colony (<see cref="InteriorFightDB.NextEvent"/>).</summary>
public class ColonyAssaultProcessor : IInstanceProcessor
{
    internal override void ProcessEntity(Entity entity, DateTime atDateTime) => ColonyAssaults.Goes(entity, atDateTime);
}

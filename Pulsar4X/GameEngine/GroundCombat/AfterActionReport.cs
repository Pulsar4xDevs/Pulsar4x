using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What each group of a fight did and what it cost, added up from the fight's own log. It needs nothing that logs have not always had, so
/// it is there for fights of older saves too. A hit counts for the group that the log names as its shooter and for nobody else: what air, fire,
/// a wrecked transport or a group's own side did is told with those who suffered it.
/// </summary>
public static class AfterActionReport
{
    /// <summary>What the log has of one group, or of a side's strikes from orbit.</summary>
    sealed class Tally
    {
        public int Fired, Hits, PeopleOut, VehiclesOut, Hurt, OwnSideOut;
        /// <summary>By round: fired, hits, and those put out.</summary>
        public readonly SortedDictionary<string, int[]> Rounds = new(StringComparer.Ordinal);
        /// <summary>Who of it went out, by what did it.</summary>
        public readonly SortedDictionary<string, int> LostTo = new(StringComparer.Ordinal);

        public int[] Round(string id) => Rounds.TryGetValue(id, out var its) ? its : Rounds[id] = new int[3];
        public void Lost(string to, int count = 1) => LostTo[to] = LostTo.GetValueOrDefault(to) + count;
    }

    const string EnemyFire = "enemy fire";

    static bool Falls(GroundCondition before, GroundCondition after) => (after & ~before & GroundCondition.Out) != 0;
    static int Living(GroupState g) => g.Members.Sum(m => m.Count) - g.CountWithAny(GroundCondition.Out);
    static int Hurt(GroupState g) => g.Members.Where(m => m.Condition != GroundCondition.NoEffect && (m.Condition & GroundCondition.Out) == 0).Sum(m => m.Count);
    static string Many(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    /// <param name="sides">The side of each group, by its id, and of each air group, by minus its id.</param>
    /// <param name="inside">A fight in a building or ship: there a hit without a round is of a charge, and in the open of a wrecked transport.</param>
    /// <returns>By the same ids, and by -1 minus the side for its strikes from orbit.</returns>
    static Dictionary<int, Tally> Count(IEnumerable<ClashEvent> events, IReadOnlyDictionary<int, int> sides, ModDataStore data, bool inside)
    {
        var tallies = sides.Keys.Concat(new[] { -1, -2 }).ToDictionary(id => id, _ => new Tally());
        void Fired(int group, string round, int count)
        {
            tallies[group].Fired += count;
            tallies[group].Round(round)[0] += count;
        }
        foreach (var e in events)
            switch (e)
            {
                case GroupFired x:
                    Fired(x.GroupId, x.RoundId, x.Rounds);
                    break;
                case GroupShelled x when !(data.GroundRounds.TryGetValue(x.RoundId, out var shell) && shell.Smoke > 0):
                    Fired(x.GroupId, x.RoundId, x.Rounds);
                    break;
                case StrikeLanded x:
                    tallies[-1 - x.Landing.BySide].Fired++;
                    break;
                case AirFired x:
                    Fired(x.GroupId, x.RoundId, x.Rounds);
                    break;
                case SortieAttacked x:
                    Fired(-x.AirId, x.RoundId, x.Rounds);
                    break;
                case SortieFired x:
                    Fired(-x.AirId, x.RoundId, x.Rounds);
                    break;
                case SortieHit x:
                    bool down = Falls(x.Before, x.After);
                    tallies[x.ByGroupId].Hits++;
                    tallies[x.ByGroupId].Round(x.Shot.RoundId)[1]++;
                    if (!down)
                        break;
                    tallies[x.ByGroupId].VehiclesOut++;
                    tallies[x.ByGroupId].Round(x.Shot.RoundId)[2]++;
                    tallies[-x.AirId].Lost(EnemyFire);
                    break;
                case MemberStricken x when Falls(x.Before, x.After):
                    tallies[x.GroupId].Lost(x.ByFire ? "fire" : "bad air");
                    break;
                case MemberHit x:
                    Hit(x);
                    break;
            }
        return tallies;

        void Hit(MemberHit x)
        {
            var (by, target) = (tallies[x.ByGroupId], tallies[x.GroupId]);
            bool falls = Falls(x.Before, x.After), fromOrbit = x.ByGroupId < 0 && !ClashAir.IsAir(x.ByGroupId);
            if ((fromOrbit ? -1 - x.ByGroupId : sides[x.ByGroupId]) == sides[x.GroupId])
            {
                bool wreck = !inside && !fromOrbit && x.RoundId == "";
                if (falls)
                    target.Lost(wreck ? "a knocked-out transport" : "its own side's fire");
                if (falls && !wreck)
                    by.OwnSideOut++;
                return;
            }
            by.Hits++;
            if (!fromOrbit)
                by.Round(x.RoundId)[1]++;
            if (falls)
            {
                if (IsPerson(x.DesignId, data))
                    by.PeopleOut++;
                else
                    by.VehiclesOut++;
                if (!fromOrbit)
                    by.Round(x.RoundId)[2]++;
                target.Lost(fromOrbit ? "strikes from orbit" : EnemyFire);
            }
            // Only the first wound: a member who is hit again is not one more.
            else if (x.Before == GroundCondition.NoEffect && x.After != x.Before)
                by.Hurt++;
        }
    }

    // One of a design that is no more counts as a person.
    static bool IsPerson(string design, ModDataStore data) => !data.GroundDesigns.TryGetValue(design, out var known) || known.Species != "";

    static string DesignName(string group, ModDataStore data) => data.GroundGroups.TryGetValue(group, out var known) ? known.Name : group;

    /// <summary>A row of the report, all but its strength and losses.</summary>
    static GroundGroupReport Row(int id, string name, string force, Tally tally, IEnumerable<string> notes, ModDataStore data)
    {
        var all = notes.Concat(tally.LostTo.Where(l => l.Key != EnemyFire).Select(l => $"{l.Value} lost to {l.Key}")).ToList();
        if (tally.OwnSideOut > 0)
            all.Add($"put {tally.OwnSideOut} of its own side out");
        string note = string.Join(", ", all);
        return new GroundGroupReport(id, name, force, tally.Fired, tally.Hits, tally.PeopleOut, tally.VehiclesOut, tally.Hurt, note == "" ? "" : char.ToUpperInvariant(note[0]) + note[1..])
        {
            Weapons = tally.Rounds.Select(r => new GroundWeaponReport(r.Key == "" ? "Breaching charges" : data.GroundRounds.TryGetValue(r.Key, out var round) ? round.Name : r.Key, r.Value[0], r.Value[1], r.Value[2]))
                .OrderByDescending(w => w.Out).ThenByDescending(w => w.Hits).ThenByDescending(w => w.Rounds).ToList(),
            LostTo = tally.LostTo.Select(l => new GroundCountView(l.Key, l.Value)).ToList(),
        };
    }

    /// <summary>Those who did the most first.</summary>
    static IEnumerable<GroundGroupReport> InOrder(IEnumerable<GroundGroupReport> rows)
        => rows.OrderByDescending(r => r.PeopleOut + r.VehiclesOut).ThenByDescending(r => r.Hits).ThenBy(r => r.Id);

    /// <summary>The two sides of a battle, over one clash or all that have been fought.</summary>
    /// <param name="armies">The armies' names, by their number in the battle.</param>
    /// <param name="laidDown">The numbers of the armies that surrendered as a whole when the last of these clashes was over (<see cref="BattleArmy.LaidDownArms"/>).</param>
    /// <param name="winner">Of the battle, when it is over. Those of its side who surrendered were freed; until then they count as captured, as the others do.</param>
    public static IReadOnlyList<GroundSideReport> OfBattle(IReadOnlyList<ClashReport> clashes, IReadOnlyList<string> sideNames, IReadOnlyDictionary<int, string> armies, ModDataStore data, int? winner = null, IReadOnlySet<int>? laidDown = null)
    {
        var sides = clashes.SelectMany(c => c.Sides.SelectMany((s, side) => s.Start.Select(g => (g.Id, Side: side))).Concat(c.Air.Select(a => (Id: -a.Id, a.Side)))).Distinct().ToDictionary(g => g.Id, g => g.Side);
        var events = clashes.SelectMany(c => c.Events).ToList();
        var tallies = Count(events, sides, data, false);
        var told = events.OfType<GroupEvent>().ToLookup(e => e.GroupId);
        var carriers = events.OfType<GroupMounted>().Select(e => e.TransportId).ToHashSet();
        var suppliers = events.OfType<GroupResupplied>().Where(e => e.FromGroupId != e.GroupId).Select(e => e.FromGroupId)
            .Concat(events.OfType<GroupRefilled>().Select(e => e.FromGroupId)).Concat(events.OfType<GroupRefuelled>().Where(e => e.FromGroupId != e.GroupId).Select(e => e.FromGroupId)).ToHashSet();
        var takers = events.OfType<ObjectiveTaken>().Select(e => e.ByGroupId).ToHashSet();
        var observers = events.OfType<GroupShelled>().Select(e => e.ObserverId).Concat(events.OfType<StrikeLanded>().Select(e => e.Landing.ObserverId))
            .Concat(events.OfType<SortieAttacked>().Select(e => e.ObserverId)).OfType<int>().ToHashSet();
        int beats = data.GroundCombatRules[CoreIds.GroundCombatRules].Clash!.Beats;

        GroundGroupReport Group(int id, int side)
        {
            var was = clashes.Where(c => c.Sides[side].Start.Any(g => g.Id == id))
                .Select(c => (Clash: c, Start: c.Sides[side].Start.First(g => g.Id == id), End: c.Sides[side].End.First(g => g.Id == id))).ToList();
            var (first, last) = (was[0].Start, was[^1].End);
            int started = Living(first), left = Living(last), fell = was.Sum(c => Living(c.Start) - Living(c.End));
            var notes = new List<string>();
            if (takers.Contains(id))
                notes.Add("took the objective");
            bool gaveUp = last.Surrendered || laidDown?.Contains(id / 1000) == true, caught = gaveUp && winner != side;
            if (left == 0)
                notes.Add("wiped out");
            else if (gaveUp)
            {
                // Of a vehicle the strength does not say how many people are in it.
                int people = GroundArmyUpkeep.SoldiersIn(new[] { last }, data);
                notes.Add((caught ? "surrendered" : "surrendered, then freed") + (people == left ? "" : $" ({people} people)"));
            }
            else if (last.Mood == GroupMood.Broken)
                notes.Add("broke");
            else if (last.Withdrawn)
                notes.Add("withdrew" + Why(told[id]));
            else if (last.Mood == GroupMood.Routing)
                notes.Add("ran");
            else if (told[id].OfType<GroupPressed>().Any(e => e.Mood == GroupMood.Routing))
                notes.Add("ran, then rallied");
            if (observers.Contains(id))
                notes.Add("directed fire");
            if (carriers.Contains(id))
                notes.Add("carried soldiers");
            if (suppliers.Contains(id))
                notes.Add("handed out supplies");
            var did = told[id].OfType<GroupActed>().Select(e => e.Action).ToHashSet();
            if (did.Contains(GroupAction.FetchSupplies))
                notes.Add("fell back to resupply");
            else if (did.Contains(GroupAction.GoToSupplies))
                notes.Add("went to a truck for ammunition");
            if (did.Contains(GroupAction.Refill))
                notes.Add("went back to be refilled");
            if (did.Contains(GroupAction.FallBack))
                notes.Add("fell back out of the enemy's reach");
            else if (did.Contains(GroupAction.HoldBack))
                notes.Add("held back behind the line");
            if (told[id].OfType<GroupBailedOut>().Any())
                notes.Add("bailed out");
            if (was.All(c => c.Clash.OffMapAtStart.Contains(id)) && !told[id].Any(e => e is GroupEntered or GroupMounted))
                notes.Add("never got onto the field");
            else if (tallies[id].Fired == 0 && notes.Count == 0)
                notes.Add("fired nothing");
            return Row(id, SupportTrucks.NameOf(first, DesignName(first.GroupDesignId, data)), armies.GetValueOrDefault(id / 1000, ""), tallies[id], notes, data) with
            {
                Started = started, Left = caught ? 0 : left, Out = fell, CarriedOff = started - left - fell, Captured = caught ? left : 0, Hurt = Hurt(last), Seen = told[id].Any(e => e is GroupSpotted { Seen: true }),
            };
        }
        // Those that could have come and did not are left out.
        GroundGroupReport? Flight(int id)
        {
            var flew = clashes.SelectMany(c => c.Air).Where(a => a.Id == id && a.Sorties > 0).ToList();
            if (flew.Count == 0)
                return null;
            int left = Living(flew[^1].End), away = events.Count(e => e is SortieDrivenOff off && off.AirId == id);
            var notes = new List<string> { Many(flew.Sum(a => a.Sorties), "sortie") };
            if (away > 0)
                notes.Add($"{away} driven off");
            if (events.Count(e => e is SortieShotDown down && down.ByGroupId == -id) is > 0 and var downed)
                notes.Add($"shot {downed} aircraft down");
            if (events.Count(e => e is GroupSpotted spotted && spotted.ByAirId == id) is > 0 and var found)
                notes.Add("found the enemy " + Many(found, "time"));
            if (observers.Contains(-id))
                notes.Add("directed fire");
            if (left == 0)
                notes.Add("wiped out");
            return Row(-1, flew[0].Name, "Air group", tallies[-id], notes, data) with { Started = Living(flew[0].Start), Left = left, Out = flew.Sum(a => a.Lost), Hurt = Hurt(flew[^1].End), Seen = true };
        }
        return sideNames.Select((name, side) =>
        {
            var rows = InOrder(sides.Where(s => s.Value == side && s.Key >= 0).Select(s => Group(s.Key, side))).ToList();
            rows.AddRange(InOrder(sides.Where(s => s.Value == side && s.Key < 0).Select(s => Flight(-s.Key)).OfType<GroundGroupReport>()));
            if (tallies[-1 - side].Fired > 0)
                rows.Add(Row(-1, "Strikes from orbit", "", tallies[-1 - side], Array.Empty<string>(), data));
            // Only when there were fighters at all.
            return new GroundSideReport(name, rows)
            {
                MinutesOfAirSuperiority = events.OfType<AirSuperiority>().Any() ? clashes.Sum(c => AirSuperiority.BeatsHeld(c, side, beats) * c.BeatMinutes) : null,
                AircraftShotDown = events.OfType<SortieShotDown>().Count(e => sides[-e.AirId] != side),
            };
        }).ToList();
    }

    static string Why(IEnumerable<GroupEvent> told) => told.OfType<GroupWithdrew>().LastOrDefault() is { } gave ? $" ({gave.Reason})" : "";

    /// <summary>The attackers and the defenders of a colony or ship, as far as it has been fought.</summary>
    /// <param name="names">What the window calls each group and whom it is of, by its id.</param>
    internal static IReadOnlyList<GroundSideReport> OfInterior(InteriorFightDB db, IReadOnlyList<string> sideNames, IReadOnlyDictionary<int, InteriorGroupView> names, ModDataStore data)
    {
        var fight = db.Fight!;
        var start = db.Frames[0].Groups.ToDictionary(g => g.State.Id, g => g.State);
        var tallies = Count(fight.Events, fight.Groups.ToDictionary(g => g.State.Id, g => g.Side), data, true);
        var told = fight.Events.OfType<GroupEvent>().ToLookup(e => e.GroupId);
        string waited = db.IsShip ? "aboard their ship" : "outside";
        int? winner = fight.Outcome switch { InteriorOutcome.Captured => 0, InteriorOutcome.Held => 1, _ => null };

        // Before fights kept who stayed outside, only its design tells that a group has vehicles.
        bool LeftVehicles(GroupState g) => g.SplitId != null || (db.StayedOutside is { } outside ? outside.Any(o => o.Id == g.Id)
            : data.GroundGroups.TryGetValue(g.GroupDesignId, out var design) && design.Members.Keys.Any(d => !IsPerson(d, data)));

        GroundGroupReport Group(InteriorGroup g)
        {
            var (id, tally) = (g.State.Id, tallies[g.State.Id]);
            int started = Living(start[id]), left = Living(g.State), fell = started - left;
            if (fell - tally.LostTo.Values.Sum() is > 0 and var untold)
                tally.Lost(fight.Events.Any(e => e is RoomDestroyed) ? "the loss of a room" : "unknown causes", untold);
            // Whoever is left in a ship that is taken is a prisoner, too.
            bool gaveUp = g.Surrendered && winner != g.Side, caught = gaveUp || db.IsShip && winner == 0 && g.Side == 1;
            var notes = new List<string>();
            if (left == 0)
                notes.Add("wiped out");
            else if (g.Surrendered)
                notes.Add(gaveUp ? "surrendered" : "surrendered, then freed");
            else if (caught)
                notes.Add("taken with the ship");
            else if (g.State.Mood == GroupMood.Broken)
                notes.Add(g.State.Withdrawn ? "broke and left" : "broke");
            else if (g.State.Withdrawn)
                notes.Add("withdrew" + Why(told[id]));
            var charges = told[id].OfType<ChargesWentOff>().ToList();
            var blown = charges.Where(c => c.Breached).GroupBy(c => fight.Map.Passages[c.PassageId].Kind).OrderBy(c => c.Key).ToList();
            if (blown.Count > 0)
                notes.Add("breached " + string.Join(" and ", blown.Select(b => Many(b.Count(), b.Key == PassageKind.Door ? "door" : "wall"))));
            if (charges.Count(c => c.PassageId < 0) is > 0 and var thrown)
                notes.Add("threw " + Many(thrown, "charge"));
            if (LeftVehicles(g.State))
                notes.Add("vehicles stayed " + waited);
            if (tally.Fired == 0 && notes.Count == 0)
                notes.Add("fired nothing");
            return Row(id, names[id].Name, names[id].Party, tally, notes, data) with { Started = started, Left = caught ? 0 : left, Out = fell, Captured = caught ? left : 0, Hurt = Hurt(g.State) };
        }

        IEnumerable<GroundGroupReport> Outside(int side)
            => from o in db.StayedOutside ?? new()
               where !start.ContainsKey(o.Id)
               let party = db.Parties.First(p => p.Number == o.Id / 1000)
               where party.Side == side
               group o by (party.Name, o.GroupDesignId, o.OnlyVehicles) into same
               select Row(-1, $"{same.Count()} x {DesignName(same.Key.GroupDesignId, data)}", same.Key.Name, new Tally(), new[] { same.Key.OnlyVehicles ? "vehicles only, stayed " + waited : "not fit to go in" }, data)
                   with { Started = same.Sum(o => o.Strength), Left = same.Sum(o => o.Strength) };

        return sideNames.Select((name, side) => new GroundSideReport(name, InOrder(fight.Groups.Where(g => g.Side == side).Select(Group)).Concat(Outside(side)).ToList())).ToList();
    }
}

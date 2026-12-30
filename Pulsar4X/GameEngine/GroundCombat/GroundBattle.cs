using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>What an army has been told to do.</summary>
public enum ArmyPosture
{
    Attack,
    Defend,
    Withdraw,
}

/// <summary>An army in a battle: its groups are here until the battle is over or it leaves.</summary>
public sealed class BattleArmy
{
    /// <summary>Its number in the battle, from 1. Its groups' ids are this times 1000, plus theirs in the army.</summary>
    public int Number { get; init; }
    /// <summary>The army's entity, or -1. Never used for a random draw.</summary>
    public int EntityId { get; init; } = -1;
    public string Name { get; init; } = "";
    /// <summary>0 or 1.</summary>
    public int Side { get; init; }
    /// <summary>Where it comes from as seen from the battlefield, and so the edge of the map it enters over: 0 is east, 90 north. Not the way it marched when that is too near to the enemy.</summary>
    public double FromDeg { get; set; }
    public DateTime Arrives { get; init; }
    /// <summary>Groups with guns that it brought. Its morale is counted over them.</summary>
    public int Brought { get; init; }

    public ArmyPosture Posture { get; set; }
    /// <summary>What it does in the clash whose window is open, or null while none is. Orders are locked when it opens.</summary>
    public ClashPlan? Plan { get; set; }
    /// <summary>Whether supplies can come up its route, and how long that is.</summary>
    public bool RouteOpen { get; set; } = true;
    public double RouteKm { get; set; }
    public List<GroupState> Groups { get; set; } = new();
    /// <summary>Wounded taken from the field, by design.</summary>
    public SortedDictionary<string, int> Wounded { get; init; } = new(StringComparer.Ordinal);
    /// <summary>It has given up the battle. The enemy can still pursue it in the clash after that.</summary>
    public bool Leaving { get; set; }
    public bool Gone { get; set; }
    /// <summary>It is the flotilla that brings an army to a landing.</summary>
    public bool Flotilla { get; init; }
    /// <summary>The <see cref="Number"/> of the flotilla that it is still aboard, or 0. They stay or leave together until it is ashore.</summary>
    public int CarriedBy { get; set; }
    /// <summary>In a pursuit, the one that was caught: it begins in the middle of the field.</summary>
    public bool Caught { get; init; }
    /// <summary>It has no home to go to, and surrenders when it is beaten (<see cref="ArmyHomes"/>).</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Homeless { get; set; }
    /// <summary>It has done so: all of it that was left.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool LaidDownArms { get; set; }
}

/// <summary>A battle in which an army is landed from the sea.</summary>
/// <param name="Side">Who lands.</param>
/// <param name="SeaDeg">Where the sea is as seen from the objective: 0 is east, 90 north.</param>
public sealed record BattleLanding(int Side, double SeaDeg);

/// <summary>Something fired from orbit that has come down at the battle, and waits for the clash of its time to be fought.</summary>
/// <param name="Weapon">What it was, for the log.</param>
/// <param name="EnergyJ">What it still had where it landed, <paramref name="SpeedMs"/> being how fast it was.</param>
/// <param name="AngleDeg">Above the horizon it came in at, from <paramref name="FromBearingDeg"/>, 0 being north and 90 east.</param>
/// <param name="ScatterM">How far it landed from the point it was aimed at, wherever the spotters will turn out to have had that.</param>
/// <param name="BlastKg">The part of the energy that acts as blast, in kilograms of TNT.</param>
public sealed record StrikeEntry(DateTime At, int Side, string Weapon, double EnergyJ, double SpeedMs, double AngleDeg, double FromBearingDeg, Vec2d ScatterM, double BlastKg)
{
    /// <summary>What a missile was aimed at.</summary>
    public AttackProfile Profile { get; init; }
}

/// <summary>Something the battle's log tells beside its clashes.</summary>
public sealed record BattleNote(DateTime At, string Text);

/// <summary>
/// A battle over several days: a clash each day (<see cref="ClashRunner"/>), fought when its window closes, and the night between them.
/// It knows nothing of the game round it: who arrives when, whose route is open and what comes down from orbit are told to it.
/// <para>The same calls with the same data give the same battle. All its chances come from <see cref="Seed"/>.</para>
/// </summary>
public sealed class GroundBattle
{
    /// <summary>Settled when it began, and never changed. A battle in a save from before there were types is for an objective.</summary>
    public GroundBattleType Type { get; init; }
    /// <summary>In a pursuit, the side whose first army was caught.</summary>
    public int? CaughtSide { get; init; }
    [JsonIgnore] public bool HasObjective => BattleTypes.Of(Type).HasObjective;

    public ulong Seed { get; init; }
    public double AirDensityKgM3 { get; init; }
    /// <summary>As <see cref="ClashSetup.OxygenKPa"/>.</summary>
    public double? OxygenKPa { get; init; }
    public BattleTerrain Terrain { get; init; } = new();
    /// <summary>What both sides want, or in a battle without an objective only the middle of the field.</summary>
    public Vec2d ObjectiveM { get; init; }
    public IReadOnlyList<string> SideNames { get; init; } = Array.Empty<string>();
    /// <summary>Null for a battle in which nobody comes from the sea, as all in older saves.</summary>
    public BattleLanding? Landing { get; init; }

    public int ClashIndex { get; set; }
    /// <summary>When the window of clash <see cref="ClashIndex"/> opens, or opened.</summary>
    public DateTime WindowOpens { get; set; }
    public bool WindowOpen { get; set; }
    public List<BattleArmy> Armies { get; init; } = new();
    /// <summary>Strikes that no clash has used yet, in order of time.</summary>
    public List<StrikeEntry> StrikeLedger { get; set; } = new();
    /// <summary>The air groups that fly to the clash whose window is open.</summary>
    public List<ClashAir> Air { get; set; } = new();
    /// <summary>Every air group that has flown to it, by a name of its base's: its place here gives it its number.</summary>
    public List<string> AirGroups { get; init; } = new();
    /// <summary>By side, the last point its spotters called for.</summary>
    public Vec2d?[] Marks { get; init; } = new Vec2d?[2];
    public int QuietClashes { get; set; }
    /// <summary>By side, who last held the objective.</summary>
    public int? Holder { get; set; }
    public bool Over { get; set; }
    /// <summary>The side left on the field, or null while the battle lasts and when nobody won it.</summary>
    public int? Winner { get; set; }

    /// <summary>The duel tables it has drawn from: it goes on with these when the mod data are read again.</summary>
    public List<DuelTable> Tables { get; set; } = new();
    public List<ClashReport> Reports { get; init; } = new();
    public List<BattleNote> Notes { get; init; } = new();

    public IEnumerable<BattleArmy> Present(int side) => Armies.Where(a => a.Side == side && !a.Gone);

    /// <summary>The number that an air group has in all the clashes of the battle (<see cref="ClashAir.Id"/>).</summary>
    internal int AirNumber(string airGroup)
    {
        if (!AirGroups.Contains(airGroup))
            AirGroups.Add(airGroup);
        return ClashAir.FirstId + AirGroups.IndexOf(airGroup);
    }

    /// <summary>Where an army leaves the map: over the edge that it came from, or at the nearest place to that where one can stand.</summary>
    public Vec2d HomeOf(BattleArmy army, GroundClashRulesBlueprint rules)
        => Terrain.Edge(ObjectiveM, army.FromDeg) is var edge && army.Flotilla ? edge : Terrain.NearestOpen(edge, rules);

    /// <summary>Somebody is still to be put ashore, so whoever holds the shore keeps to the positions there.</summary>
    bool ComesAshore => Landing != null && (ClashIndex == 0 || Armies.Any(a => a.CarriedBy > 0 && !a.Gone));

    BattleArmy CarrierOf(BattleArmy army) => Armies.First(a => a.Number == army.CarriedBy);

    /// <summary>It cannot go through the water by itself: somebody in it neither floats, hovers nor swims, or no longer does. A vessel that cannot move still floats.</summary>
    static bool NeedsCraft(GroupState g, ClashRunner runner)
        => Living(g).Any(m => runner.PieceOf(m.DesignId) is var piece && (!piece.OnWater || piece.Mobility is not (GroundMobility.Boat or GroundMobility.Hover) && (m.Condition & GroundCondition.MobilityOut) != 0));

    public DateTime WindowCloses(ClashRunner runner) => WindowOpens.AddMinutes(runner.Clash.Beats * runner.Clash.BeatMinutes);

    /// <summary>When the window of a clash that has been fought opened: so many days before the one that comes next.</summary>
    public DateTime Opened(int clash, GroundBattleRulesBlueprint rules) => WindowOpens.AddHours(-(Reports.Count - clash) * rules.HoursBetweenClashes);

    static GroundBattleRulesBlueprint RulesOf(ClashRunner runner)
        => runner.Rules.Battle ?? throw new InvalidOperationException($"the ground combat rules have no {nameof(GroundCombatRulesBlueprint.Battle)}, so there are no battles");

    /// <summary>It fights: somebody in it has a gun, and not only a support vehicle to defend itself.</summary>
    static bool Armed(GroupState g, ClashRunner runner) => g.Members.Any(m => runner.PieceOf(m.DesignId) is { Weapons.Count: > 0, Supports: false });
    static double LossShare(GroupState g) => (double)g.CountWithAny(GroundCondition.Out) / g.Members.Sum(m => m.Count);
    /// <summary>The people of a side who are prisoners now that the battle is over, the crews of vehicles with them.</summary>
    public int Prisoners(int side, ClashRunner runner)
        => !Over || Winner == side ? 0 : GroundArmyUpkeep.SoldiersIn(Armies.Where(a => a.Side == side).SelectMany(a => a.Groups).Where(g => g.Surrendered), runner.Data);

    static IEnumerable<GroupMembers> Living(GroupState g) => g.Members.Where(m => (m.Condition & GroundCondition.Out) == 0);

    // ----- arrivals -----

    /// <summary>
    /// An army comes to the battle at <paramref name="at"/>. Before the window it stands on its start line; during it, it enters on the beat
    /// of its time, over the edge that it comes from. When that is too near to the enemy it gets another one (<see cref="Deploy"/>).
    /// </summary>
    /// <param name="dugIn">For a defender who was here first and has had time to dig: it holds the objective, or in a landing the shore.</param>
    /// <param name="flotilla">It brings the army that lands.</param>
    /// <param name="carriedBy">The number of the flotilla that the army is aboard of.</param>
    public BattleArmy Join(ClashRunner runner, int side, string name, IReadOnlyList<GroupState> groups, ArmyPosture posture, double fromDeg, DateTime at,
        double routeKm, double dugIn = 0, int entityId = -1, bool flotilla = false, int carriedBy = 0)
    {
        int number = Armies.Count + 1;
        var army = new BattleArmy
        {
            Flotilla = flotilla, CarriedBy = carriedBy, Number = number, EntityId = entityId, Name = name, Side = side, FromDeg = fromDeg, Arrives = at, Posture = posture, RouteKm = routeKm,
            Brought = groups.Count(g => Armed(g, runner)), Caught = CaughtSide == side && Armies.All(a => a.Side != side),
            Groups = groups.Select((g, i) => g with { Id = number * 1000 + i + 1, DugIn = dugIn, Withdrawn = false, Action = GroupAction.Hold }).ToList(),
        };
        Deploy(army, runner);
        Face(army);
        // Those who were placed before their first enemy was did not know yet where he would stand.
        if (ClashIndex == 0 && !WindowOpen && !Present(side).Any())
            foreach (var enemy in Present(1 - side))
                Face(enemy, army.Groups.Select(g => g.PositionM).ToList());
        Armies.Add(army);
        Notes.Add(new BattleNote(at, army.Caught ? FormattableString.Invariant($"{name} of {SideNames[side]} is caught on its way with {groups.Count} groups. The far edge, where it can get away, is to the {Api.GroundCompass.Name(army.FromDeg)}.")
            : FormattableString.Invariant($"{name} of {SideNames[side]} arrives from the {Api.GroundCompass.Name(army.FromDeg)} with {groups.Count} groups.")));
        if (WindowOpen)
            army.Plan = !HasObjective ? posture == ArmyPosture.Attack ? ClashPlan.Sweep : ClashPlan.Hold
                : ComesAshore && side != Landing!.Side ? ClashPlan.Hold : ClashPlan.Frontal;
        return army;
    }

    /// <summary>Where the enemies of a side are, but for those who are out of it or have left the field.</summary>
    List<Vec2d> EnemiesOf(int side) => Present(1 - side).SelectMany(a => a.Groups).Where(g => !g.Withdrawn && Living(g).Any()).Select(g => g.PositionM).ToList();

    /// <summary>From an army to the enemy, between the two groups that are nearest to each other.</summary>
    internal double GapM(BattleArmy army)
    {
        var enemies = EnemiesOf(army.Side);
        return army.Groups.Where(g => !g.Surrendered && Living(g).Any()).SelectMany(g => enemies.Select(e => (e - g.PositionM).Length)).DefaultIfEmpty(double.PositiveInfinity).Min();
    }

    /// <summary>
    /// Places an army that has not fought here yet, no nearer to the enemy than <see cref="GroundBattleRulesBlueprint.LeastDeploymentGapM"/>. When that is too near on the way it
    /// comes, it stands on its start line instead of at the objective, or comes over a side, a corner or the other edge: the first of them that is far enough. Groups for which none
    /// is go to the nearest place that is. In a landing the sea and the shore are where they are, so there only the last is done.
    /// </summary>
    void Deploy(BattleArmy army, ClashRunner runner)
    {
        double leastM = RulesOf(runner).LeastDeploymentGapM, from = army.FromDeg;
        var fresh = army.Groups.ToList();
        var all = fresh.Select(g => g.Id).ToHashSet();
        bool late = army.Arrives > WindowOpens;
        double Try(double fromDeg, bool mayPost)
        {
            army.FromDeg = fromDeg;
            army.Groups = fresh.ToList();
            FormUp(army, all, runner, mayPost);
            for (int i = 0; late && i < army.Groups.Count; i++)
                if (army.CarriedBy == 0 || !NeedsCraft(army.Groups[i], runner))
                    army.Groups[i] = army.Groups[i] with { PositionM = EntryPlace(army, army.Groups[i], i, army.Groups.Count, runner) };
            return GapM(army);
        }

        double gap = Try(from, true);
        if (gap < leastM && !ComesAshore)
        {
            var best = (Gap: gap, FromDeg: from, MayPost: true);
            foreach (double turn in new[] { 0.0, 90, 135, 180 })
            {
                foreach (double way in new[] { from + turn, from - turn })
                    if (Try(way, false) is var here && here > best.Gap)
                        best = (here, way, false);
                if (best.Gap >= leastM)
                    break;
            }
            gap = Try(best.FromDeg, best.MayPost);
        }
        // Those who come during the clash get their place when they do, since the enemy will have moved (ClashSetup.EntryGapM).
        if (gap >= leastM || late)
            return;
        var enemies = EnemiesOf(army.Side);
        for (int i = 0; i < army.Groups.Count; i++)
        {
            var g = army.Groups[i];
            var open = ComesAshore && army.Side == Landing!.Side && NeedsCraft(g, runner) ? Terrain.NavigableCells(0)
                : GroundGoing.OpenTo(Living(g).Select(m => runner.PieceOf(m.DesignId)), Terrain, runner.Clash) is { } own && own.Contains(true) ? own : Terrain.OpenCells(runner.Clash);
            army.Groups[i] = g with { PositionM = Terrain.Apart(g.PositionM, open, enemies, leastM) };
        }
    }

    /// <summary>Turns an army that has just been placed towards the enemy, when he is not in front of it.</summary>
    /// <param name="enemies">Where he is, when not all of him has joined yet.</param>
    void Face(BattleArmy army, List<Vec2d>? enemies = null)
    {
        const double inFrontDeg = 30;
        enemies ??= EnemiesOf(army.Side);
        if (ComesAshore || enemies.Count == 0 || army.Groups.Count == 0)
            return;
        Vec2d Middle(IReadOnlyCollection<Vec2d> of) => of.Aggregate(Vec2d.Zero, (sum, p) => sum + p) * (1.0 / of.Count);
        double Towards(Vec2d from, Vec2d to) => Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI;
        var enemy = Middle(enemies);
        double off = Towards(Middle(army.Groups.Select(g => g.PositionM).ToList()), enemy) - army.Groups[0].FacingDeg;
        if (Math.Abs(Math.IEEERemainder(off, 360)) > inFrontDeg)
            army.Groups = army.Groups.Select(g => g with { FacingDeg = Towards(g.PositionM, enemy) }).ToList();
    }

    /// <summary>Where a group of an army that comes during a clash enters: in a row along the edge that the army comes over.</summary>
    /// <param name="i">Its number in the row, of <paramref name="count"/>.</param>
    Vec2d EntryPlace(BattleArmy army, GroupState g, int i, int count, ClashRunner runner)
    {
        var home = HomeOf(army, runner.Clash);
        var ahead = ObjectiveM - home;
        var aside = new Vec2d(-ahead.Y, ahead.X) * (1 / Math.Max(1, ahead.Length));
        return PlaceFor(g, home + aside * ((i - (count - 1) / 2.0) * 100), ahead * (-1 / Math.Max(1, ahead.Length)), army, runner);
    }

    static bool IsBoat(GroupState g, ClashRunner runner) => g.Members.Any(m => runner.PieceOf(m.DesignId).Mobility == GroundMobility.Boat);

    /// <summary>
    /// The place nearest to a point where a group can stand. A vessel gets one on water that it can float on: on its army's side of the objective when
    /// there is any, clear of the enemy and of the vessels that have theirs, and rather on water from which its guns reach the objective. Where there is
    /// none it is ashore, and cannot move.
    /// </summary>
    Vec2d PlaceFor(GroupState g, Vec2d at, Vec2d home, BattleArmy army, ClashRunner runner)
    {
        var pieces = Living(g).Select(m => runner.PieceOf(m.DesignId)).ToList();
        if (GroundGoing.OpenTo(pieces, Terrain, runner.Clash) is not { } open || !open.Contains(true))
            return Terrain.NearestOpen(at, runner.Clash);
        if (pieces.All(p => p.Mobility != GroundMobility.Boat))
            return Terrain.NearestOpen(at, open);

        const double fromEnemyM = 1000, apartM = 100;
        double reach = pieces.SelectMany(p => p.Weapons).Select(w => w.Gun.RangeM).DefaultIfEmpty(0).Max();
        var enemies = Present(1 - army.Side).SelectMany(a => a.Groups).Select(o => o.PositionM).ToList();
        var others = army.Groups.Where(o => o.Id < g.Id && IsBoat(o, runner)).Select(o => o.PositionM).ToList();
        var (best, least) = (at, double.PositiveInfinity);
        var left = (bool[])open.Clone();
        for (int cell = 0; cell < left.Length; cell++)
        {
            if (!left[cell])
                continue;
            var water = Terrain.JoinedTo(cell, left);
            foreach (int c in water)
                left[c] = false;
            double useless = water.Any(c => (Terrain.MiddleOf(c) - ObjectiveM).Length < reach) ? 0 : 2000;
            foreach (var place in water.Select(Terrain.MiddleOf))
            {
                var off = place - ObjectiveM;
                double cost = (place - at).Length + useless + 2 * Math.Max(0, -(off.X * home.X + off.Y * home.Y))
                    + 3 * Math.Max(0, fromEnemyM - enemies.Select(e => (e - place).Length).DefaultIfEmpty(fromEnemyM).Min()) + 10 * Math.Max(0, apartM - others.Select(o => (o - place).Length).DefaultIfEmpty(apartM).Min());
                if (cost < least)
                    (best, least) = (place, cost);
            }
        }
        return best;
    }

    /// <summary>
    /// Puts some of an army's groups in line across its way to the objective: guns and people in front, vehicles 100 m behind them, trucks
    /// and artillery at the back. A defender stands in front of the objective, towards the enemy; when that comes from the sea, behind the beach. Those who are
    /// still aboard have their place in the line at sea, whatever craft they are in.
    /// </summary>
    /// <param name="mayPost">False for a defender who cannot get to the objective, and stands on the start line.</param>
    void FormUp(BattleArmy army, IReadOnlySet<int> which, ClashRunner runner, bool mayPost = true)
    {
        var rules = RulesOf(runner);
        bool posted = HasObjective && mayPost && army.Posture == ArmyPosture.Defend && army.Groups.Any(g => g.DugIn > 0);
        double towardsHome = army.FromDeg;
        if (posted)
        {
            var enemy = Present(1 - army.Side).Select(a => (double?)a.FromDeg).FirstOrDefault();
            towardsHome = (enemy ?? army.FromDeg + 180) + 180;
        }
        bool landing = ComesAshore && army.Side == Landing!.Side, atShore = ComesAshore && army.Side != Landing!.Side && army.Posture != ArmyPosture.Withdraw;
        if (atShore)
            towardsHome = Landing!.SeaDeg + 180;
        var home = new Vec2d(Math.Cos(towardsHome * Math.PI / 180), Math.Sin(towardsHome * Math.PI / 180));
        var aside = new Vec2d(-home.Y, home.X);
        double behindWater = runner.Clash.Terrain.BeachWidthM + rules.ShorePostM;
        Vec2d Shore(Vec2d from) => Terrain.Waterline(from, Landing!.SeaDeg) + home * behindWater;
        double ahead = atShore ? -(Shore(ObjectiveM) - ObjectiveM).Length : posted ? -rules.PostedM : Type == GroundBattleType.Pursuit && ClashIndex == 0 ? AheadInPursuit(army, rules) : rules.StartLineM;
        var line = ObjectiveM + home * ahead;
        // Nobody stands further back than where the army leaves the map: the way home would lead towards the enemy.
        double room = (Terrain.Edge(ObjectiveM, towardsHome) - ObjectiveM).Length - Terrain.CellM - ahead;

        int Row(GroupState g) => !Armed(g, runner) ? 2 : ClashState.IsArtillery(Living(g).Select(m => (runner.PieceOf(m.DesignId), m.Count))) ? 3 : g.Members.Any(m => runner.PieceOf(m.DesignId).Driven) ? 1 : 0;
        var levels = SupportTrucks.Levels(army.Groups, runner);
        const int most = 9;
        var taken = new HashSet<int>();
        foreach (var row in army.Groups.Where(g => which.Contains(g.Id)).GroupBy(Row))
            foreach (var (g, i) in row.Select((g, i) => (g, i)).ToList())
            {
                int inRank = Math.Min(most, row.Count() - i / most * most);
                double behind = row.Key switch { 0 => 0, 1 => 100, 2 => SupportTrucks.BehindM(levels[g.Id].Level, runner.Clash.Supply), _ => runner.Clash.IndirectFire.BehindLineM } + i / most * 200;
                var along = aside * ((i % most - (inRank - 1) / 2.0) * rules.GroupSpacingM * (row.Key == 1 ? 1.8 : 1));
                var at = (atShore ? Shore(ObjectiveM + along) : line + along) + home * Math.Min(behind, Math.Max(0, room));
                var place = landing && NeedsCraft(g, runner) ? Terrain.OnMap(at) : PlaceFor(g, atShore && row.Key < 2 ? Overlooking(g, at, home, taken, runner) : at, home, army, runner);
                taken.Add(Terrain.CellAt(place));
                double dugIn = Terrain.Afloat(place, IsBoat(g, runner)) ? 0 : g.DugIn;
                if (atShore)
                    Terrain.Trench[Terrain.CellAt(place)] = Math.Max(Terrain.Trench[Terrain.CellAt(place)], (int)dugIn);
                army.Groups[army.Groups.FindIndex(x => x.Id == g.Id)] = g with { PositionM = place, FacingDeg = towardsHome + 180, DugIn = dugIn };
            }
    }

    /// <summary>How far from the middle of the field an army begins a pursuit: at it when it was caught, and near its own edge when it comes after that one.</summary>
    double AheadInPursuit(BattleArmy army, GroundBattleRulesBlueprint rules)
        => army.Caught ? 0 : army.Side == CaughtSide ? rules.StartLineM : Math.Max(rules.StartLineM, (Terrain.Edge(ObjectiveM, army.FromDeg) - ObjectiveM).Length - rules.Types.PursuerFromEdgeM);

    /// <summary>
    /// Before the first clash, those who wait for the enemy go into the best cover near their place in the line, not nearer to him than anybody is deployed and not all into the same.
    /// </summary>
    void TakeCover(BattleArmy army, ClashRunner runner)
    {
        const double worthIt = 0.05, apartM = 100;
        var rules = RulesOf(runner);
        var enemies = EnemiesOf(army.Side);
        var taken = new List<Vec2d>();
        for (int i = 0; i < army.Groups.Count; i++)
        {
            var g = army.Groups[i];
            if (!Living(g).Any() || !Armed(g, runner) || IsBoat(g, runner))
                continue;
            var open = GroundGoing.OpenTo(Living(g).Select(m => runner.PieceOf(m.DesignId)), Terrain, runner.Clash) ?? Terrain.OpenCells(runner.Clash);
            double CoverAt(Vec2d p) => Terrain.Cover[Terrain.CellAt(p)];
            var best = Enumerable.Range(0, open.Length).Where(c => open[c]).Select(Terrain.MiddleOf)
                .Where(p => (p - g.PositionM).Length <= rules.Types.AmbushWithinM && CoverAt(p) >= CoverAt(g.PositionM) + worthIt
                    && taken.All(t => (t - p).Length >= apartM) && enemies.All(e => (e - p).Length >= rules.LeastDeploymentGapM))
                .OrderByDescending(CoverAt).ThenBy(p => (p - g.PositionM).Length).Select(p => (Vec2d?)p).FirstOrDefault() ?? g.PositionM;
            taken.Add(best);
            army.Groups[i] = g with { PositionM = best };
        }
    }

    /// <summary>The place near a defender's in the line behind the beach from which it sees most of the water's edge before it, no nearer to that and where nobody else is.</summary>
    Vec2d Overlooking(GroupState g, Vec2d at, Vec2d home, IReadOnlySet<int> taken, ClashRunner runner)
    {
        const double lookM = 200, farPerShare = 500;
        var aside = new Vec2d(-home.Y, home.X);
        double tall = Living(g).Max(m => runner.PieceOf(m.DesignId).TallM);
        var water = Enumerable.Range(-2, 5).Select(i => Terrain.Waterline(at + aside * (i * lookM), Landing!.SeaDeg) - home * Terrain.CellM).ToList();
        return (from back in Enumerable.Range(0, 5) from side in Enumerable.Range(-2, 5) select at + (home * back + aside * side) * Terrain.CellM)
            .Where(p => p == Terrain.OnMap(p) && !taken.Contains(Terrain.CellAt(p))).DefaultIfEmpty(at)
            .MaxBy(p => water.Sum(w => Terrain.Shown(p, tall, w, tall).OfB) - (p - at).Length / farPerShare);
    }

    // ----- the window -----

    /// <summary>The window opens: the night is over, and every army's plan for the day is fixed.</summary>
    public void OpenWindow(ClashRunner runner)
    {
        if (ClashIndex > 0)
            foreach (var army in Armies.Where(a => !a.Gone))
            {
                // Those who have surrendered stay in the enemy's hands as they are.
                var taken = army.Groups.Where(g => g.Surrendered).ToList();
                if (taken.Count == army.Groups.Count)
                    continue;
                army.Groups = army.Groups.Where(g => !g.Surrendered).ToList();
                Night(army, runner);
                army.Groups.AddRange(taken);
            }
        // The enemy has moved in the night: those who came before it and have not fought yet keep clear of him again.
        foreach (var army in Armies.Where(a => ClashIndex > 0 && !a.Gone && a.CarriedBy == 0 && !Reports.Any(r => r.Sides[a.Side].Start.Any(g => g.Id / 1000 == a.Number))))
            if (GapM(army) < RulesOf(runner).LeastDeploymentGapM)
            {
                army.Groups = army.Groups.Select(g => g with { DugIn = 0 }).ToList();
                Deploy(army, runner);
                Face(army);
            }

        foreach (var army in Armies.Where(a => !a.Gone && !a.Leaving))
        {
            string? why = army.Posture == ArmyPosture.Withdraw ? "it has orders to go"
                : army.Groups.Where(g => Armed(g, runner)).Sum(g => g.Mood == GroupMood.Broken || g.Surrendered ? 0 : g.Morale) < RulesOf(runner).GivesUpBelowMorale * army.Brought ? "its will to fight is gone"
                : army.CarriedBy > 0 && ClashIndex > 0 && Strength(army.Side, runner) < RulesOf(runner).AttackAtStrength * Strength(1 - army.Side, runner) ? "it is too weak to force its way ashore"
                : null;
            if (why == null)
                continue;
            army.Leaving = true;
            Notes.Add(new BattleNote(WindowOpens, $"{army.Name} of {SideNames[army.Side]} gives up the battle: {why}."));
        }
        // An army that is still aboard goes where its flotilla goes.
        foreach (var army in Armies.Where(a => a.CarriedBy > 0 && !a.Gone))
            army.Leaving = CarrierOf(army).Leaving = army.Leaving || CarrierOf(army).Leaving;
        // One that has nobody the enemy could still catch is gone.
        foreach (var army in Armies.Where(a => a.Leaving && !a.Gone && a.Groups.All(g => g.Mood == GroupMood.Broken || g.Surrendered)))
            army.Gone = true;
        foreach (var army in Armies.Where(a => a.CarriedBy > 0))
            army.Gone = CarrierOf(army).Gone;
        LayDownArms(WindowOpens, runner);
        if (EndIfOneSideIsLeft(WindowOpens, runner))
            return;

        double[] strength = { Strength(0, runner), Strength(1, runner) };
        double[] might = { Might(Present(0), runner), Might(Present(1), runner) };
        foreach (var army in Armies.Where(a => !a.Gone))
            army.Plan = army.Leaving ? ClashPlan.Withdraw
                : !HasObjective ? OpenPlan(army, might, runner)
                : ComesAshore ? army.Side == Landing!.Side ? ClashPlan.Frontal : ClashPlan.Hold
                // Whoever has landed goes for the high ground behind the shore, also to defend what they have won.
                : army.Posture == ArmyPosture.Defend && !(Landing?.Side == army.Side && Holder != army.Side) || strength[army.Side] < RulesOf(runner).AttackAtStrength * strength[1 - army.Side] ? ClashPlan.Hold
                : ClashIndex > 0 && Holder == 1 - army.Side ? ClashPlan.PinAndFlank : ClashPlan.Frontal;
        foreach (var army in Armies.Where(a => !HasObjective && ClashIndex == 0 && a.Plan == ClashPlan.Hold))
            TakeCover(army, runner);
        WindowOpen = true;
    }

    /// <summary>
    /// What an army does where there is no objective. Orders to defend are to wait for the enemy. With orders to attack it goes to look for him, or after him when all of him leaves; the weaker
    /// side waits when it is much weaker and the other one comes anyway.
    /// </summary>
    ClashPlan OpenPlan(BattleArmy army, double[] might, ClashRunner runner)
    {
        if (army.Posture != ArmyPosture.Attack)
            return ClashPlan.Hold;
        var enemies = Present(1 - army.Side).ToList();
        if (enemies.All(e => e.Leaving))
            return ClashPlan.Pursue;
        bool strong = might[army.Side] >= RulesOf(runner).AttackAtStrength * might[1 - army.Side];
        return strong || !enemies.Any(e => !e.Leaving && e.Posture == ArmyPosture.Attack) ? ClashPlan.Sweep : ClashPlan.Hold;
    }

    /// <summary>What armies are worth in the open, by the people and the kit of their groups with guns and by their morale, and not by how many groups that is as <see cref="Strength"/> has it. Those who leave count for nothing.</summary>
    internal static double Might(IEnumerable<BattleArmy> armies, ClashRunner runner)
        => NpcGroundCombatAi.EstimateStrength(armies.Where(a => !a.Leaving).SelectMany(a => a.Groups).Where(g => !g.Surrendered && Armed(g, runner)), runner.Data);

    /// <summary>What a side has to fight with: its groups with guns, each by the share of it that is left and by its morale.</summary>
    double Strength(int side, ClashRunner runner)
        => Present(side).Where(a => !a.Leaving).SelectMany(a => a.Groups).Where(g => g.Mood != GroupMood.Broken && !g.Surrendered && Armed(g, runner)).Sum(g => (1 - LossShare(g)) * g.Morale);

    /// <summary>The window closes: everything that came in it is known, and the clash is fought.</summary>
    public ClashReport CloseWindow(ClashRunner runner)
    {
        var closes = WindowCloses(runner);
        int BeatOf(DateTime at) => (int)Math.Floor((at - WindowOpens).TotalMinutes / runner.Clash.BeatMinutes);

        var sides = new ClashSide[2];
        for (int side = 0; side < 2; side++)
        {
            var enters = new Dictionary<int, int>();
            var forces = new List<ClashForce>();
            var groups = new List<GroupState>();
            var aboard = new List<(int GroupId, int CraftId)>();
            var loads = new Dictionary<int, SeaLift>();
            foreach (var army in Present(side))
            {
                // Those still broken stay in the rear.
                var fit = army.Groups.Where(g => g.Mood != GroupMood.Broken && !g.Surrendered).ToList();
                var home = HomeOf(army, runner.Clash);
                if (army.CarriedBy > 0 || army.Flotilla && Armies.Any(a => a.CarriedBy == army.Number))
                {
                    var carrier = army.CarriedBy > 0 ? CarrierOf(army) : army;
                    var riders = Load(fit.Where(g => NeedsCraft(g, runner)), carrier.Groups.Where(g => g.Mood != GroupMood.Broken && !g.Surrendered), loads, runner);
                    aboard.AddRange(riders);
                    // Without a craft to take them in they stay out at sea.
                    fit.RemoveAll(g => NeedsCraft(g, runner) && riders.All(r => r.GroupId != g.Id));
                }
                if (army.Arrives > WindowOpens)
                {
                    int beat = Math.Clamp(BeatOf(army.Arrives), 1, runner.Clash.Beats - 1);
                    for (int i = 0; i < fit.Count; i++)
                    {
                        // They come in with their craft.
                        if (aboard.Any(r => r.GroupId == fit[i].Id))
                            continue;
                        fit[i] = fit[i] with { PositionM = EntryPlace(army, fit[i], i, fit.Count, runner) };
                        enters[fit[i].Id] = beat;
                    }
                }
                // Support vehicles do not go into the fight with their group, but behind it.
                for (int i = 0, count = fit.Count; i < count; i++)
                {
                    if (SupportTrucks.Split(fit[i], runner) is not { } parts)
                        continue;
                    fit[i] = parts.Fighters;
                    if (aboard.FindIndex(r => r.GroupId == parts.Fighters.Id) is >= 0 and var ride)
                        aboard.Add((parts.Trucks.Id, aboard[ride].CraftId));
                    else
                        parts.Trucks = parts.Trucks with { PositionM = PlaceBehind(parts.Trucks, home, army, runner) };
                    if (enters.TryGetValue(parts.Fighters.Id, out int beat))
                        enters[parts.Trucks.Id] = beat;
                    fit.Add(parts.Trucks);
                }
                groups.AddRange(fit);
                forces.Add(new ClashForce(home, army.Plan ?? ClashPlan.Frontal, fit.Select(g => g.Id).ToHashSet()) { CutOff = !army.RouteOpen && army.RouteKm > 0 });
            }
            var main = forces.Count == 0 ? new ClashForce(ObjectiveM, ClashPlan.Hold, Array.Empty<int>()) : forces.MaxBy(f => f.Plan is ClashPlan.Hold or ClashPlan.Withdraw ? 0 : 1)!;
            sides[side] = new ClashSide(SideNames[side], main.Plan, main.HomeM, groups) { EntersAtBeat = enters, Forces = forces, Aboard = aboard };
        }

        // Whoever has the objective already goes for the enemy where he stands, or after him when he leaves.
        var objective = ObjectiveM;
        if (Holder is { } holder && sides[holder].Plan is ClashPlan.Frontal or ClashPlan.PinAndFlank && sides[1 - holder].Plan is ClashPlan.Hold or ClashPlan.Withdraw
            && sides[1 - holder].Groups.Where(g => Armed(g, runner)).ToList() is { Count: > 0 } camp)
            objective = Terrain.NearestOpen(camp.Aggregate(Vec2d.Zero, (sum, g) => sum + g.PositionM) * (1.0 / camp.Count), runner.Clash);

        // Strikes from before the window find the enemy at rest, where he was last seen.
        var strikes = StrikeLedger.Where(s => s.At < closes).ToList();
        StrikeLedger = StrikeLedger.Where(s => s.At >= closes).ToList();
        var restingMarks = new Vec2d?[2];
        for (int side = 0; side < 2; side++)
            if (Marks[side] is { } last && sides[1 - side].Groups.Count > 0)
                restingMarks[side] = sides[1 - side].Groups.MinBy(g => ((g.PositionM - last).Length, g.Id))!.PositionM;
        IEnumerable<StrikeLanding> Landings(int beat, IReadOnlyList<FireCall?> calledFor)
        {
            for (int side = 0; side < 2; side++)
                Marks[side] = calledFor[side]?.AtM ?? Marks[side];
            foreach (var strike in strikes)
            {
                int at = BeatOf(strike.At);
                if (Math.Max(0, at) != beat)
                    continue;
                // Before anything was ever seen, spotters call for fire between the objective and where the enemy comes from.
                var mark = (at < 0 ? restingMarks[strike.Side] : null) ?? Marks[strike.Side] ?? (ObjectiveM + sides[1 - strike.Side].HomeM) * 0.5;
                yield return LandingOf(strike, mark, at < 0 ? null : calledFor[strike.Side]?.ObserverId, runner.Clash);
            }
        }

        var report = runner.Run(new ClashSetup(Seed, ClashIndex, Terrain, AirDensityKgM3, objective, sides) { Strikes = strikes.Count == 0 ? null : Landings, OxygenKPa = OxygenKPa, Air = Air, EntryGapM = RulesOf(runner).LeastDeploymentGapM, HasObjective = HasObjective });
        Air = new();
        Reports.Add(report);
        foreach (var end in report.Sides.SelectMany(s => s.End).OrderBy(g => g.TrucksOf != null))
        {
            var army = Armies.First(a => a.Number == end.Id / 1000);
            int at = army.Groups.FindIndex(g => g.Id == (end.TrucksOf ?? end.Id));
            if (end.TrucksOf == null)
                army.Groups[at] = end;
            else if (SupportTrucks.Parted(army.Groups[at], end))
                army.Groups.Add(end with { TrucksOf = null });
            else
                army.Groups[at] = SupportTrucks.Rejoin(army.Groups[at], end);
        }
        GoneAshore(report, closes, runner);
        MarkTheGround(report, runner);
        // With those it had already: after a load the runner knows only what has been used since.
        Tables = runner.TablesAgainst(Armies.SelectMany(a => a.Groups).Concat(report.Air.Select(a => a.Start)).SelectMany(g => g.Members).Select(m => m.DesignId).ToHashSet())
            .Concat(Tables).DistinctBy(t => t.Key).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        for (int side = 0; side < 2; side++)
            if (report.Sides[side].ObjectiveBeat != null && report.Sides[side].WithdrewBeat == null)
                Holder = side;
            else if (report.Sides[side].WithdrewBeat != null && Holder == side)
                Holder = null;
        if (HasObjective && objective == ObjectiveM && sides.Count(s => s.Plan == ClashPlan.Hold) == 1)
        {
            int defender = sides[0].Plan == ClashPlan.Hold ? 0 : 1;
            if (report.Sides[defender].WithdrewBeat == null && report.Sides[1 - defender].ObjectiveBeat == null)
                Holder = defender;
        }

        foreach (var army in Armies)
        {
            army.Plan = null;
            army.Gone |= army.Leaving;
        }
        LayDownArms(closes, runner);
        WindowOpen = false;
        ClashIndex++;
        // A strike that hurts nobody does not keep a battle going.
        QuietClashes = report.Events.Any(e => e is GroupFired or GroupShelled or MemberHit) ? 0 : QuietClashes + 1;
        bool ended = EndIfOneSideIsLeft(closes, runner);
        if (!ended && !HasObjective)
            EndInTheOpen(sides, closes, runner);
        else if (!ended && QuietClashes >= RulesOf(runner).QuietClashesToEnd)
        {
            // The other had its days to take the objective back, and goes home.
            End(Holder, closes, $"Nobody has fired for {QuietClashes} clashes. The battle is over{(Holder is { } w ? $", and {SideNames[w]} holds the field" : "")}.", runner);
        }
        WindowOpens = WindowOpens.AddHours(RulesOf(runner).HoursBetweenClashes);
        return report;
    }

    /// <summary>Where the support vehicles of a group begin a clash: as far behind it as they stay, or beside it when there are enemies there.</summary>
    Vec2d PlaceBehind(GroupState trucks, Vec2d home, BattleArmy army, ClashRunner runner)
    {
        var way = home - trucks.PositionM;
        var at = PlaceFor(trucks, trucks.PositionM + way * Math.Min(1, SupportTrucks.BehindM(0, runner.Clash.Supply) / Math.Max(1, way.Length)), way * (1 / Math.Max(1, way.Length)), army, runner);
        return EnemiesOf(army.Side).Any(e => (e - at).Length < RulesOf(runner).LeastDeploymentGapM) ? trucks.PositionM : at;
    }

    /// <summary>
    /// Whether a battle without an objective is over though both sides are there: nobody has found the enemy, or it has gone on for long enough. The field is held by the side that looked for the
    /// other; when both did or neither, by the stronger one, and among equals by the one that was there first.
    /// </summary>
    void EndInTheOpen(ClashSide[] sides, DateTime at, ClashRunner runner)
    {
        var rules = RulesOf(runner);
        bool[] looked = sides.Select(s => s.Forces.Any(f => f.Plan is ClashPlan.Sweep or ClashPlan.Pursue)).ToArray();
        bool searched = looked[0] || looked[1], quiet = QuietClashes >= (searched ? rules.QuietClashesToEnd : rules.Types.QuietClashesWithoutSearch);
        if (!quiet && ClashIndex < rules.Types.MostClashes)
            return;
        int winner = quiet && looked[0] != looked[1] ? looked[0] ? 0 : 1 : Might(Present(0), runner) > Might(Present(1), runner) ? 0 : 1;
        string why = !quiet ? $"Nobody has won it in {ClashIndex} clashes." : searched ? $"The enemy was not found in {QuietClashes} clashes." : "Neither side went to look for the other.";
        End(winner, at, $"{why} The battle is over, and {SideNames[winner]} holds the field.", runner);
    }

    /// <summary>
    /// Homeless armies that have left the field to an enemy who is still there surrender, all that is left of them; once the battle is lost so do those who are still on it. When both sides leave nobody is there to take them.
    /// </summary>
    void LayDownArms(DateTime at, ClashRunner runner)
    {
        foreach (var army in Armies.Where(a => a.Homeless && !a.LaidDownArms && (Over ? Winner == 1 - a.Side : a.Gone && Present(1 - a.Side).Any())))
        {
            int people = GroundArmyUpkeep.SoldiersIn(army.Groups, runner.Data);
            if (people == 0)
                continue;
            army.LaidDownArms = true;
            army.Groups = army.Groups.Select(g => g with { Surrendered = true, Withdrawn = true }).ToList();
            Notes.Add(new BattleNote(at, $"{army.Name} of {SideNames[army.Side]} has no home to go to and lays down its arms: {people} people."));
        }
    }

    /// <summary>
    /// The battle is over. Those of the winner who had surrendered are free, and back with their army, or with one that is still there when theirs has left. All others are prisoners: they stay
    /// marked as such in the battle, and do not go home with their army (<see cref="TakeHome(BattleArmy, ClashRunner)"/>).
    /// </summary>
    void End(int? winner, DateTime at, string what, ClashRunner runner)
    {
        (Over, Winner) = (true, winner);
        LayDownArms(at, runner);
        for (int side = 0; side < 2; side++)
        {
            if (Prisoners(side, runner) is > 0 and var caught)
                what += $" {caught} of {SideNames[side]} were taken prisoner.";
            if (side != winner)
                continue;
            int freed = 0;
            var there = Present(side).OrderBy(a => a.Flotilla || a.CarriedBy > 0).First();
            foreach (var army in Armies.Where(a => a.Side == side))
            {
                var back = army.Groups.Where(g => g.Surrendered).Select(g => g with { Surrendered = false }).ToList();
                freed += GroundArmyUpkeep.SoldiersIn(back, runner.Data);
                if (army.Gone)
                    // The wounded whom it had carried off before went home with it.
                    there.Groups.AddRange(SupportTrucks.Reunited(back).Select(g => g with { Members = g.Members.Where(m => (m.Condition & GroundCondition.CarriedOff) == 0).ToList() }));
                else
                    army.Groups = SupportTrucks.Reunited(army.Groups.Where(g => !g.Surrendered).Concat(back));
            }
            if (freed > 0)
                what += $" {freed} of {SideNames[side]} who had surrendered are free again.";
        }
        Notes.Add(new BattleNote(at, what));
    }

    /// <summary>
    /// Shares groups out over landing craft: fighting groups first, those with guns that lob their shells and those without any last, each to the craft that
    /// have the most room left for it. As everywhere, only the sums have to fit (<see cref="SeaTransports"/>), so one can be somewhat overloaded.
    /// </summary>
    /// <param name="loads">What each group of craft has aboard already.</param>
    static List<(int GroupId, int CraftId)> Load(IEnumerable<GroupState> groups, IEnumerable<GroupState> craft, Dictionary<int, SeaLift> loads, ClashRunner runner)
    {
        var aboard = new List<(int, int)>();
        var rooms = craft.Select(c => (c.Id, Room: SeaTransports.RoomOf(new[] { c }, runner.Data))).Where(c => c.Room.Seats > 0 || c.Room.DeckKg > 0).ToList();
        int Turn(GroupState g) => !Armed(g, runner) ? 2 : ClashState.IsArtillery(Living(g).Select(m => (runner.PieceOf(m.DesignId), m.Count))) ? 1 : 0;
        foreach (var g in groups.Where(g => Living(g).Any()).OrderBy(Turn).ThenBy(g => g.Id))
        {
            var needs = SeaTransports.NeedsOf(new[] { g }, runner.Data);
            double Full((int Id, SeaLift Room) c)
            {
                var load = loads.GetValueOrDefault(c.Id);
                return Math.Max(needs.Seats > 0 ? (double)(load.Seats + needs.Seats) / c.Room.Seats : 0, needs.DeckKg > 0 ? (load.DeckKg + needs.DeckKg) / c.Room.DeckKg : 0);
            }
            var fit = rooms.Where(c => (needs.Seats == 0 || c.Room.Seats > 0) && (needs.DeckKg <= 0 || c.Room.DeckKg > 0)).ToList();
            if (fit.Count == 0)
                continue;
            int by = fit.MinBy(c => (Full(c), c.Id)).Id;
            var had = loads.GetValueOrDefault(by);
            loads[by] = new SeaLift(had.Seats + needs.Seats, had.DeckKg + needs.DeckKg);
            aboard.Add((g.Id, by));
        }
        return aboard;
    }

    /// <summary>
    /// After a clash an army is ashore when any group of it has a foothold there, and its side has not given up: the rest are put ashore in the night. Else all
    /// of it is aboard its flotilla again, with those who had to run from the beach.
    /// </summary>
    void GoneAshore(ClashReport report, DateTime at, ClashRunner runner)
    {
        foreach (var army in Armies.Where(a => a.CarriedBy > 0 && !a.Gone).ToList())
        {
            var side = report.Sides[army.Side];
            var fought = side.End.Select(g => g.Id).ToHashSet();
            if (side.WithdrewBeat != null || !army.Groups.Any(g => fought.Contains(g.Id) && !g.Withdrawn && g.Mood < GroupMood.Routing && Living(g).Any() && !Terrain.Afloat(g.PositionM)))
            {
                Notes.Add(new BattleNote(at, $"{army.Name} of {SideNames[army.Side]} has not got ashore, and is aboard {CarrierOf(army).Name}."));
                continue;
            }
            foreach (var its in new[] { army, CarrierOf(army) })
                its.Groups = its.Groups.Select(g => NeedsCraft(g, runner) && Terrain.Afloat(g.PositionM) ? g with { PositionM = Terrain.NearestOpen(g.PositionM, runner.Clash) } : g).ToList();
            army.CarriedBy = 0;
            Notes.Add(new BattleNote(at, $"{army.Name} of {SideNames[army.Side]} is ashore."));
        }
    }

    /// <param name="observer">The forward observers who correct its fall, or null.</param>
    static StrikeLanding LandingOf(StrikeEntry strike, Vec2d mark, int? observer, GroundClashRulesBlueprint rules)
    {
        double size = Math.Cbrt(strike.BlastKg * strike.Profile switch
        {
            AttackProfile.TopAttack => rules.Strike.TopAttackBlastShare, AttackProfile.BunkerBuster => rules.Strike.BunkerBusterBlastShare, _ => 1,
        });
        return new StrikeLanding(strike.Side, mark + strike.ScatterM * (observer != null ? rules.IndirectFire.ObservedScatterShare : 1), strike.Weapon,
            rules.Strike.LethalMPerCubeRootKg * size, rules.Strike.SuppressionMPerCubeRootKg * size) { ObserverId = observer, Profile = strike.Profile };
    }

    bool EndIfOneSideIsLeft(DateTime at, ClashRunner runner)
    {
        bool[] left = { Present(0).Any(), Present(1).Any() };
        if (left[0] && left[1])
            return false;
        int? winner = left[0] ? 0 : left[1] ? 1 : null;
        End(winner, at, winner is { } w ? $"{SideNames[w]} holds the field. The battle is over." : "Both sides have left. The battle is over.", runner);
        return true;
    }

    /// <summary>What the clash leaves on the map: trenches where groups dug, wrecks where vehicles died, craters.</summary>
    void MarkTheGround(ClashReport report, ClashRunner runner)
    {
        var rules = RulesOf(runner);
        // What sinks is gone, and leaves nothing to hide behind.
        bool Sinks(int cell) => Terrain.Afloat(Terrain.MiddleOf(cell));
        void Hide(int cell, double cover) => Terrain.Cover[cell] = Sinks(cell) ? 0 : (float)Math.Max(Terrain.Cover[cell], Math.Min(rules.MostMadeCover, Terrain.Cover[cell] + cover));
        var at = report.Sides.SelectMany(s => s.Start).ToDictionary(g => g.Id, g => g.PositionM);
        foreach (var e in report.Events)
            switch (e)
            {
                case GroupEntered x: at[x.GroupId] = x.AtM; break;
                case GroupMoved x: at[x.GroupId] = x.ToM; break;
                case GroupDismounted x: at[x.GroupId] = x.AtM; break;
                case GroupBailedOut x: at[x.GroupId] = x.AtM; break;
                case GroupPressed x when x.DugIn >= 1:
                    int here = Terrain.CellAt(at[x.GroupId]);
                    Terrain.Trench[here] = Math.Max(Terrain.Trench[here], (int)(x.DugIn + 1e-6));
                    break;
                case MemberHit x when GroundConditions.IsLost(x.After) && !GroundConditions.IsLost(x.Before) && !runner.PieceOf(x.DesignId).IsPerson:
                    int wreck = Terrain.CellAt(at[x.GroupId]);
                    if (Terrain.Afloat(at[x.GroupId], runner.PieceOf(x.DesignId).Mobility == GroundMobility.Boat))
                        break;
                    Terrain.Wrecks[wreck]++;
                    Hide(wreck, rules.WreckCover);
                    break;
                // Rockets hardly scratch the ground.
                case SortieAttacked x when runner.Data.GroundRounds.TryGetValue(x.RoundId, out var bomb) && bomb.Burst?.BlastKg >= runner.Rules.Air?.CraterFromKg:
                    foreach (var hole in x.LandedM.Where(l => l == Terrain.OnMap(l)).Select(Terrain.CellAt))
                    {
                        Terrain.Craters[hole]++;
                        Hide(hole, rules.CraterCover);
                    }
                    break;
                case StrikeLanded { Landing: var landing } when landing.AtM == Terrain.OnMap(landing.AtM):
                    int crater = Terrain.CellAt(landing.AtM);
                    Terrain.Craters[crater]++;
                    if (landing.Profile == AttackProfile.BunkerBuster)
                        Terrain.Trench[crater] = 0;
                    Hide(crater, rules.CraterCover);
                    break;
            }
    }

    // ----- the night -----

    /// <summary>
    /// What happens to an army between two clashes: the wounded are taken away, supplies come up as far as its trucks and its route allow,
    /// vehicles are put right, morale comes back, and those who ran form up again. Medics get some of the wounded back by the morning, and
    /// mechanics put more vehicles right.
    /// </summary>
    void Night(BattleArmy army, ClashRunner runner)
    {
        var rules = RulesOf(runner);
        var random = new Pcg32Random(SeedTree.Derive(SeedTree.Derive(Seed, "night", ClashIndex), "army", army.Number));
        var last = Reports[^1];
        bool WasIn(ClashReport clash) => clash.Sides[army.Side].Start.Any(g => g.Id / 1000 == army.Number);
        bool fought = WasIn(last);
        int clashes = Reports.Count(WasIn);
        var driven = last.Events.OfType<GroupMoved>().GroupBy(m => m.GroupId).ToDictionary(m => m.Key, m => m.Sum(x => (x.ToM - x.FromM).Length) / 1000);
        var enemies = last.Sides[1 - army.Side].End.Where(g => !g.Withdrawn && g.Mood < GroupMood.Routing).Select(g => g.PositionM).ToList();

        int wounded = 0;
        var groups = army.Groups.Select(g =>
        {
            var members = new List<GroupMembers>();
            foreach (var m in g.Members)
            {
                bool person = runner.PieceOf(m.DesignId).IsPerson;
                // The wounded who are still up, and those whom a medic kept alive in the clash.
                bool leaves = person && m.Condition != GroundCondition.NoEffect && ((m.Condition & GroundCondition.Out) == 0 || (m.Condition & GroundCondition.Stabilised) != 0);
                // Carried off, and looked after tonight like those the medics kept alive; those carried off on earlier nights are not looked after again.
                members.Add(leaves ? m with { Condition = m.Condition | GroundCondition.Out | GroundCondition.CarriedOff | GroundCondition.Stabilised } : m);
                if (leaves)
                    wounded += m.Count;
            }
            var ammo = new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal);
            if (ammo.TryGetValue(ClashRunner.Fuel, out int fuel))
                ammo[ClashRunner.Fuel] = (int)Math.Max(0, fuel - Living(g).Sum(m => m.Count * (runner.PieceOf(m.DesignId).FuelKg * rules.FuelShareADay
                    + runner.PieceOf(m.DesignId).FuelKgPerKm * driven.GetValueOrDefault(g.Id))));
            return g with { Members = members, Ammo = ammo };
        }).ToList();

        // What the trucks hold and what they can fetch, against what is missing and what repairs take: everyone gets the same share.
        List<(ClashRunner.Piece Piece, int Count)> Carriers() => groups.Where(g => g.Ammo.ContainsKey(ClashRunner.Supplies)).SelectMany(Living)
            .Where(m => (m.Condition & GroundCondition.MobilityOut) == 0).Select(m => (runner.PieceOf(m.DesignId), m.Count)).ToList();
        double carried = groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies));
        // Nobody walks to the depot with a pack, or gets there with an engine that has no air.
        double trucked = Carriers().Where(m => m.Piece.Driven && m.Piece.HasAir(OxygenKPa)).Sum(m => m.Count * m.Piece.SuppliesKg);
        double trips = !army.RouteOpen ? 0 : rules.TruckKmPerDay / Math.Max(1, 2 * army.RouteKm), fetched = trucked * trips, left = carried + fetched;
        // Fuel goes by tankers, and by nothing else.
        double tankers = groups.Where(g => g.Ammo.ContainsKey(ClashRunner.CargoFuel)).SelectMany(Living).Where(m => (m.Condition & GroundCondition.MobilityOut) == 0).Select(m => (Piece: runner.PieceOf(m.DesignId), m.Count))
            .Where(m => m.Piece.Driven && m.Piece.HasAir(OxygenKPa)).Sum(m => m.Count * m.Piece.CargoFuelKg);
        double fuelLeft = groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel)) + tankers * trips;
        // While trucks come up from home so does food. When they do not, the army lives on what it has with it.
        double foodKg = army.RouteOpen ? 0 : groups.Sum(g => GroundRations.PeopleIn(g, runner.Data)) * GroundRations.KgPerPersonPerDay;
        // First what is for nothing else.
        double rations = Math.Min(foodKg, GroundRations.In(groups)), eaten = Math.Min(left, foodKg - rations);
        double fed = foodKg <= 0 ? 1 : Math.Min(1, (rations + eaten) / foodKg);
        left -= eaten;
        groups = GroundRations.Eaten(groups, rations);

        // First the wounded and the vehicles that were knocked out: whoever is back by the morning needs ammunition like the others.
        double mechanics = GroundCare.Coverage(GroundCare.Of(groups, people: false, runner), groups.Sum(g => g.Members.Where(m => IsBroken(m, runner)).Sum(m => m.Count)));
        double repairChance = rules.RepairChance + Math.Max(0, rules.MostRepairChance - rules.RepairChance) * mechanics, repairKg = rules.RepairKg * (1 - rules.MostRepairKgSaved * mechanics);
        double backShare = rules.MostWoundedBackByMorning * GroundCare.AfterClash(GroundCare.Of(groups, people: true, runner), wounded, ref left, rules);
        // A stream of its own, so that nobody else's chances hang on it.
        var care = new Pcg32Random(SeedTree.Derive(SeedTree.Derive(Seed, "care", ClashIndex), "army", army.Number));
        int recovered = 0, repaired = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            var members = new List<GroupMembers>();
            foreach (var m in groups[i].Members)
            {
                if ((m.Condition & GroundCondition.Stabilised) == 0)
                {
                    members.Add(m);
                    continue;
                }
                bool person = runner.PieceOf(m.DesignId).IsPerson;
                for (int n = 0; n < m.Count; n++)
                {
                    var condition = m.Condition;
                    if (person && care.NextDouble() < backShare)
                    {
                        condition = GroundCondition.NoEffect;
                        recovered++;
                    }
                    else if (person)
                    {
                        // Carried off hurt, and known as such until the battle is over.
                        condition = condition & ~GroundCondition.Stabilised | GroundCondition.CrewHurt | GroundCondition.CarriedOff;
                        army.Wounded[m.DesignId] = army.Wounded.GetValueOrDefault(m.DesignId) + 1;
                    }
                    else if (left >= repairKg && care.NextDouble() < repairChance)
                    {
                        // It gets a new crew. A lost gun or track is a repair of its own.
                        condition &= GroundConditions.Repairable;
                        left -= repairKg;
                        repaired++;
                    }
                    members.Add(new GroupMembers(m.DesignId, condition, 1));
                }
            }
            groups[i] = groups[i] with { Members = members };
        }
        double load = Carriers().Sum(m => m.Count * m.Piece.SuppliesKg);
        double KgOf(string what) => what is ClashRunner.Fuel or ClashRunner.CargoFuel ? 1 : runner.Data.GroundRounds[what].CartridgeKg;
        var full = groups.Select(g => runner.FullAmmo(Living(g).GroupBy(m => m.DesignId).ToDictionary(m => m.Key, m => m.Sum(x => x.Count)))).ToList();
        var missing = groups.Zip(full, (g, f) => f.Where(a => !ClashRunner.IsStock(a.Key))
            .ToDictionary(a => a.Key, a => Math.Max(0, a.Value - g.Ammo.GetValueOrDefault(a.Key)))).ToList();
        int Broken(GroupState g, GroundCondition what) => Living(g).Where(m => (m.Condition & what) != 0 && !runner.PieceOf(m.DesignId).IsPerson).Sum(m => m.Count);
        double wanted = missing.Sum(g => g.Sum(m => m.Value * KgOf(m.Key)))
            + repairKg * groups.Sum(g => Broken(g, GroundCondition.MobilityOut) + Broken(g, GroundCondition.WeaponOut) + Broken(g, GroundCondition.TankOut));
        double share = wanted <= 0 ? 0 : Math.Min(1, left / wanted);
        var dry = groups.Zip(full, (g, f) => Math.Max(0, f.GetValueOrDefault(ClashRunner.Fuel) - g.Ammo.GetValueOrDefault(ClashRunner.Fuel))).ToList();
        double fuelShare = dry.Sum() <= 0 ? 0 : Math.Min(1, fuelLeft / dry.Sum());
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            // What was with those who are gone is gone too.
            var ammo = new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => Math.Min(a.Value, full[i].GetValueOrDefault(a.Key))), StringComparer.Ordinal);
            foreach (var (what, lacking) in missing[i])
            {
                int given = Math.Min((int)Math.Ceiling(lacking * share), (int)(left / KgOf(what)));
                ammo[what] += given;
                left -= given * KgOf(what);
            }
            if (dry[i] > 0)
            {
                int given = (int)(dry[i] * fuelShare);
                ammo[ClashRunner.Fuel] = ammo.GetValueOrDefault(ClashRunner.Fuel) + given;
                fuelLeft -= given;
            }
            var members = new List<GroupMembers>();
            foreach (var m in g.Members)
                for (int n = 0; n < m.Count; n++)
                {
                    var condition = m.Condition;
                    if ((condition & GroundCondition.Out) == 0 && !runner.PieceOf(m.DesignId).IsPerson)
                        foreach (var flag in new[] { GroundCondition.WeaponOut, GroundCondition.MobilityOut, GroundCondition.TankOut })
                            if ((condition & flag) != 0 && left >= repairKg && random.NextDouble() < repairChance)
                            {
                                condition &= ~flag;
                                left -= repairKg;
                                repaired++;
                            }
                    members.Add(new GroupMembers(m.DesignId, condition, 1));
                }
            groups[i] = g with
            {
                Ammo = ammo,
                Members = members.GroupBy(m => (m.DesignId, m.Condition)).OrderBy(m => m.Key.DesignId, StringComparer.Ordinal).ThenBy(m => m.Key.Condition)
                    .Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Count())).ToList(),
            };
        }
        // The trucks keep what is left, as far as those that still drive can carry it.
        double kept = load <= 0 ? 0 : Math.Min(1, left / load);
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Ammo.ContainsKey(ClashRunner.Supplies))
                ((SortedDictionary<string, int>)groups[i].Ammo)[ClashRunner.Supplies] = (int)(kept * Living(groups[i]).Where(m => (m.Condition & GroundCondition.MobilityOut) == 0)
                    .Sum(m => m.Count * runner.PieceOf(m.DesignId).SuppliesKg));
        double cargo = full.Sum(f => f.GetValueOrDefault(ClashRunner.CargoFuel)), keptFuel = cargo <= 0 ? 0 : Math.Min(1, fuelLeft / cargo);
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Ammo.ContainsKey(ClashRunner.CargoFuel))
                ((SortedDictionary<string, int>)groups[i].Ammo)[ClashRunner.CargoFuel] = (int)(keptFuel * full[i].GetValueOrDefault(ClashRunner.CargoFuel));

        var back = new HashSet<int>();
        for (int i = 0; i < groups.Count; i++)
        {
            var g = GroundRations.Eat(groups[i], fed, 1, rules, runner.Clash, runner.Data);
            bool wasThere = !g.Withdrawn && g.Mood < GroupMood.Routing;
            double loss = LossShare(g);
            double morale = Math.Max(g.Morale, Math.Min(100 - rules.MoraleCapPerLoss * loss - rules.MoraleCapPerClash * clashes, g.Morale + (army.RouteOpen ? rules.MoralePerNight : rules.MoralePerNightCutOff)));
            if (fed < 1)
                morale = GroundRations.AfterRest(g.Morale, morale, g.HungryDays, rules);
            var mood = loss >= runner.Clash.ShatteredAtLossShare || morale < runner.Clash.RoutsBelow ? GroupMood.Broken : morale < runner.Clash.ShakenBelow ? GroupMood.Shaken : GroupMood.Steady;
            var at = g.PositionM;
            double dugIn = g.DugIn;
            if (wasThere && fought && g.DugIn < 1 && army.CarriedBy == 0 && enemies.Any(e => (e - at).Length < runner.Clash.ContactM))
            {
                var home = HomeOf(army, runner.Clash) - at;
                at = PlaceFor(g, at + home * Math.Min(1, rules.PullBackM / Math.Max(1, home.Length)), home * (1 / Math.Max(1, home.Length)), army, runner);
            }
            if (wasThere && Terrain.Afloat(at, IsBoat(g, runner)))
                dugIn = 0;
            else if (wasThere)
            {
                int cell = Terrain.CellAt(at);
                dugIn = Math.Max(dugIn, Terrain.RegolithM[cell] < runner.Clash.DigDepthM ? rules.DugInByMorning / 2 : rules.DugInByMorning);
                Terrain.Trench[cell] = Math.Max(Terrain.Trench[cell], (int)dugIn);
            }
            else
            {
                dugIn = 0;
                back.Add(g.Id);
            }
            groups[i] = g with
            {
                Morale = morale, Mood = mood, PositionM = at, DugIn = dugIn, Suppression = g.Suppression * rules.SuppressionKept, Action = GroupAction.Hold, Withdrawn = false,
            };
        }
        army.Groups = groups;
        FormUp(army, back, runner);

        double Has(Func<string, bool> what) => groups.Sum(g => g.Ammo.Where(a => what(a.Key)).Sum(a => a.Value * KgOf(a.Key)));
        double Could(Func<string, bool> what) => full.Sum(g => g.Where(a => what(a.Key)).Sum(a => a.Value * KgOf(a.Key)));
        bool IsAmmo(string what) => !ClashRunner.IsStock(what);
        bool IsFuel(string what) => what == ClashRunner.Fuel;
        Notes.Add(new BattleNote(WindowOpens, FormattableString.Invariant($"{army.Name} of {SideNames[army.Side]}, {(army.RouteOpen ? "supply route open" : "SUPPLY ROUTE CUT")}: ")
            + FormattableString.Invariant($"{groups.Count(g => g.Mood != GroupMood.Broken && Armed(g, runner))} of {army.Brought} fighting groups fit, ")
            + FormattableString.Invariant($"ammunition {100 * Has(IsAmmo) / Math.Max(1, Could(IsAmmo)):0} %, fuel {100 * Has(IsFuel) / Math.Max(1, Could(IsFuel)):0} %, ")
            + FormattableString.Invariant($"{kept * load:0} supply points on the trucks, {fetched:0} came up; {(cargo > 0 ? $"{keptFuel * cargo:0} kg of fuel on the tankers; " : "")}{(GroundRations.In(groups) is > 0 and var packed ? $"{packed} kg of rations left; " : "")}{(fed < 1 ? "FOOD IS SHORT; " : "")}{wounded - recovered} wounded taken away, {(recovered > 0 ? $"{recovered} more back in their groups thanks to the medics, " : "")}{repaired} repairs.")));
    }

    /// <summary>A vehicle with something that mechanics can put right.</summary>
    static bool IsBroken(GroupMembers m, ClashRunner runner)
        => !runner.PieceOf(m.DesignId).IsPerson && !GroundConditions.IsLost(m.Condition) && (m.Condition & (GroundCondition.Stabilised | GroundConditions.Repairable)) != 0;

    /// <summary>
    /// What medics and mechanics do when the fighting is over. Those kept alive in the last clash go to the wounded, more of whom come back,
    /// and some of the vehicles that are still broken are put right. Both use up supplies.
    /// </summary>
    /// <returns>The groups after it, all the wounded, and the share of them who come back.</returns>
    static (List<GroupState> Groups, IReadOnlyDictionary<string, int> Wounded, double Share) LookAfter(List<GroupState> groups, IReadOnlyDictionary<string, int> wounded, ClashRunner runner)
    {
        var rules = RulesOf(runner);
        double had = groups.Sum(g => g.Ammo.GetValueOrDefault(ClashRunner.Supplies)), supplies = had;
        var all = wounded.ToDictionary(w => w.Key, w => w.Value);
        foreach (var m in groups.SelectMany(g => g.Members).Where(m => (m.Condition & GroundCondition.Stabilised) != 0 && runner.PieceOf(m.DesignId).IsPerson))
            all[m.DesignId] = all.GetValueOrDefault(m.DesignId) + m.Count;
        double share = rules.WoundedReturnShare + Math.Max(0, rules.MostWoundedReturn - rules.WoundedReturnShare)
            * GroundCare.AfterClash(GroundCare.Of(groups, people: true, runner), all.Values.Sum(), ref supplies, rules);

        int broken = groups.Sum(g => g.Members.Where(m => IsBroken(m, runner)).Sum(m => m.Count));
        double mechanics = GroundCare.Coverage(GroundCare.Of(groups, people: false, runner), broken), repairKg = rules.RepairKg * (1 - rules.MostRepairKgSaved * mechanics);
        int repairs = (int)Math.Round(broken * rules.MostRepairedAfterBattle * mechanics);
        if (repairKg > 0)
            repairs = Math.Min(repairs, (int)(supplies / repairKg));
        supplies -= repairs * repairKg;

        var after = new List<GroupState>();
        foreach (var g in groups)
        {
            var members = new List<GroupMembers>();
            foreach (var m in g.Members)
                for (int n = 0; n < m.Count; n++)
                {
                    var condition = m.Condition;
                    if (IsBroken(m, runner))
                    {
                        // One that was knocked out gets a new crew.
                        if (repairs-- > 0)
                            condition = (condition & GroundCondition.Out) != 0 ? GroundCondition.NoEffect : condition & ~GroundConditions.Repairable;
                    }
                    else if ((condition & GroundCondition.Stabilised) != 0)
                        condition = condition & ~GroundCondition.Stabilised | GroundCondition.CrewHurt | GroundCondition.CarriedOff;
                    members.Add(new GroupMembers(m.DesignId, condition, 1));
                }
            after.Add(g with
            {
                Members = members,
                Ammo = supplies == had ? g.Ammo : new SortedDictionary<string, int>(g.Ammo.ToDictionary(a => a.Key, a => a.Key == ClashRunner.Supplies ? (int)(a.Value * supplies / had) : a.Value), StringComparer.Ordinal),
            });
        }
        return (after, all, share);
    }

    /// <summary>
    /// What an army takes home from a battle that is over, or that it leaves: its groups, with some of its wounded back. Of a group that has surrendered only those are with it who were carried off
    /// wounded on a day before; of an army that had no home to go to and laid down its arms nobody is.
    /// </summary>
    public List<GroupState> TakeHome(BattleArmy army, ClashRunner runner)
        => army.LaidDownArms ? new() : TakeHome(army.Groups.Select(g => !g.Surrendered ? g : g with
        {
            Surrendered = false, Members = g.Members.Where(m => (m.Condition & GroundCondition.CarriedOff) != 0).ToList(), Ammo = g.Ammo.ToDictionary(a => a.Key, _ => 0),
        }).Where(g => g.Members.Count > 0), army.Wounded, runner);

    /// <param name="wounded">How many of each design were carried off hurt.</param>
    internal static List<GroupState> TakeHome(IEnumerable<GroupState> groups, IReadOnlyDictionary<string, int> wounded, ClashRunner runner)
    {
        (groups, wounded, double share) = LookAfter(groups.ToList(), wounded, runner);
        var returning = wounded.ToDictionary(w => w.Key, w => (int)Math.Round(w.Value * share));
        return groups.Select(g => g with
        {
            Withdrawn = false, Action = GroupAction.Hold, Suppression = 0, DugIn = 0, Mood = g.Mood == GroupMood.Broken ? GroupMood.Shaken : g.Mood,
            Members = g.Members.SelectMany(m => Enumerable.Repeat(m, m.Count)).Select(m =>
            {
                bool cameBack = (m.Condition & GroundCondition.CarriedOff) != 0 && returning.GetValueOrDefault(m.DesignId) > 0;
                if (cameBack)
                    returning[m.DesignId]--;
                // Whoever does not come back now never does: the next battle has wounded of its own.
                return new GroupMembers(m.DesignId, cameBack ? GroundCondition.NoEffect : m.Condition & ~GroundCondition.CarriedOff, 1);
            }).GroupBy(m => (m.DesignId, m.Condition)).OrderBy(m => m.Key.DesignId, StringComparer.Ordinal).ThenBy(m => m.Key.Condition)
                .Select(m => new GroupMembers(m.Key.DesignId, m.Key.Condition, m.Count())).ToList(),
        }).Where(g => g.CountWithAny(GroundCondition.Out) < g.Members.Sum(m => m.Count)).Select(g => GroundRations.Carried(g, runner)).ToList();
    }
}

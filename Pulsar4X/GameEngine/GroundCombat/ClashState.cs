using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// One clash being fought. In every step of a beat each group reads what all of them were at the start of the step and writes only its own
/// results, which are then applied together, in order of group id. So the order the groups are gone through cannot matter. Every group has
/// its own random stream for each beat.
/// <para>While the sides are in contact a beat is fought in several steps (<see cref="GroundStepRulesBlueprint"/>). The rules are per beat, so whatever
/// goes on all the time counts for <see cref="_share"/> of a beat in each step.</para>
/// </summary>
internal sealed partial class ClashState
{
    enum Task { Hold, Assault, Flank, Pin, Supply, Artillery, Search }

    sealed class Group
    {
        public required GroupState Start;
        public required int Index, Side;
        public required Task Task;
        /// <summary>The design of each member, and what it has lost.</summary>
        public required ClashRunner.Piece[] Pieces;
        public required GroundCondition[] Conditions;
        /// <summary>Members that are not out, by index.</summary>
        public List<int> Alive = new();
        /// <summary>By round, how many of them those can carry, once somebody has asked (<see cref="ClashState.Room"/>).</summary>
        public readonly Dictionary<string, int> Room = new();
        /// <summary>The designs among them that have a gun, each once.</summary>
        public List<ClashRunner.Piece> Guns = new();
        /// <summary>How far the furthest of their guns reaches that is aimed straight.</summary>
        public double ReachM;
        /// <summary>The members that are not out by design, those there are most of first. Each design is a target of its own.</summary>
        public List<(ClashRunner.Piece Piece, List<int> Members)> Kinds = new();
        /// <summary>The design most of them are, by which the group behaves.</summary>
        public ClashRunner.Piece Looks = null!;
        /// <summary>It moves together: as fast as the slowest, here on good level ground (<see cref="SpeedOf"/> has the rest).</summary>
        public double SpeedMs;
        /// <summary>What fire on it counts for, by how many of them are people.</summary>
        public double SuppressionShare = 1;
        /// <summary>From how far it is spotted, by the member that shows most, and how far it spots, by the one that sees best.</summary>
        public double Visibility, Sight = 1;
        /// <summary>The share of ordinary smoke that it sees through, by the member with the best sights for it.</summary>
        public double SmokeSeeThrough;
        /// <summary>One of its members that are not out is a vehicle or a gun, whose crew may be too small to look all round.</summary>
        public bool Crewed;
        /// <summary>One of its members that are not out has the gear of a forward observer.</summary>
        public bool Observes;
        public int EntersAt;
        public bool Entered;
        /// <summary>The army it came with, and where that leaves the map.</summary>
        public required ClashForce Force;
        /// <summary>By cell, where all in it can go: the land that everybody shares, or what a vessel, a hovercraft or a swimming vehicle has of its own.</summary>
        public required bool[] Open;
        /// <summary>That is everywhere, so there is no water to look out for.</summary>
        public required bool AllOpen;
        /// <summary>Where it leaves the map: where its army does, or for one with ways of its own as near to that as it gets.</summary>
        public required Vec2d HomeM;
        /// <summary>There is a vessel in it, so it stays on the water.</summary>
        public required bool IsBoat;
        /// <summary>The circle its members are spread over.</summary>
        public double FootprintM;

        public Vec2d At, Facing;
        /// <summary>Where its position faces, if it has dug one. Vehicles turn in theirs.</summary>
        public Vec2d DugFacing;
        public Vec2d Front => DugIn > 0 ? DugFacing : Facing;
        /// <summary>There are soldiers in it, who do not turn with a vehicle beside them.</summary>
        public required bool HasSoldiers;
        /// <summary>It has only vehicles, and guns that do not turn all round: it turns to bring them to bear (<see cref="ClashState.TurnToFire"/>).</summary>
        public required bool TurnsToFire;
        /// <summary>Where its artillery fired last, until it has turned there.</summary>
        public Vec2d? LaidOn;
        /// <summary>Its last moves, up to a beat back, the latest last: the way it went in each, and the seconds that took.</summary>
        public readonly List<(Vec2d By, double S)> Trail = new();
        /// <summary>In this step it began to move faster than in an advance; and it has come near an enemy since, and goes no faster any more.</summary>
        public bool Hurries, Wary;
        /// <summary>How fast it goes now, on the ground there.</summary>
        public double PaceMs;
        /// <summary>It moves in dashes in this step, and how: by turns and with what pauses (<see cref="GroundDashRulesBlueprint"/>).</summary>
        public GroundDashShareBlueprint? Dash;
        /// <summary>On the average speed of those dashes, what the threat makes of it (<see cref="ClashState.Progress"/>).</summary>
        public double Progress = 1;
        /// <summary>If it has moved, the share of its members that did: all of them, but for a group in dashes.</summary>
        public double Moving = 1;
        /// <summary>How fast it got on in this step, on average, and what the ground there leaves of a speed.</summary>
        public double WentMs, GroundShare = 1;
        /// <summary>For one that is alone, how much of its next turn to move has come up.</summary>
        public double Turn = 0.5;
        public double Suppression, Morale, DugIn;
        public GroupMood Mood;
        /// <summary>Beats since somebody last shot at it.</summary>
        public double QuietBeats = 1000;
        /// <summary>Beats since it last fired.</summary>
        public double HeldFireBeats = 1000;
        /// <summary>It fired within the last beat.</summary>
        public bool Fired => HeldFireBeats < 1 - Tiny;
        /// <summary>How much its fire of the last beat shows (<see cref="GroundComponentBlueprint.FireSeenShare"/>), by the gun that shows most, and how many beats ago that one fired.</summary>
        public double FireSeen = 1, FireSeenBeats = 1000;
        /// <summary>The same for its fire in this step.</summary>
        public double FireSeenNow;
        /// <summary>By gun, how much it has given itself away in this beat, as minus the logarithm of the chance that nobody saw it; and how much is enough for this beat's roll.</summary>
        public readonly Dictionary<string, double> GivenAway = new();
        public double GivenAwayAt;
        /// <summary>The enemy it fired at in this step who saw where that came from, and when in the step, 0 to 1.</summary>
        public (Group By, double At)? Revealed;
        public SortedDictionary<string, int> Ammo = new(StringComparer.Ordinal);
        public GroupAction Action;
        public bool OnMap, Withdrawn, Surrendered, Moved, Spotted, SpottedChanged;
        /// <summary>The enemy that saw it last, whom it is worth asking first.</summary>
        public Group? SeenBy;
        /// <summary>Where the enemy last saw it, until one of them has looked there again.</summary>
        public Vec2d? SeenAt;
        /// <summary>For one that searches, the enemy's place that it goes to, or null while it only looks.</summary>
        public Vec2d? Hunts;
        /// <summary>Enemies would see it, but for the smoke between them.</summary>
        public bool BehindSmoke;
        /// <summary>The air group that has just found it, when nobody on the ground did.</summary>
        public int? FoundBy;
        /// <summary>In its last move it stopped before an enemy who is close.</summary>
        public bool Blocked;
        /// <summary>The transport it sits in, or null. It is not <see cref="OnMap"/> then: it goes where that goes, and only what that has decides.</summary>
        public Group? Transport;
        /// <summary>While it rides: by member, the vehicle of the transport it sits in.</summary>
        public int[] Seat = Array.Empty<int>();
        /// <summary>Why it gets out in this beat, or empty.</summary>
        public string GetsOut = "";
        /// <summary>For a transport, the groups that rode in it.</summary>
        public readonly List<Group> Brought = new();
        /// <summary>In a landing, the craft it comes ashore from, and for the craft those who do, in their order.</summary>
        public Group? Craft;
        public readonly List<Group> Cargo = new();
        /// <summary>For a craft with cargo, how many beats it has lain at the beach.</summary>
        public double Beached;
        /// <summary>Something has hurt or damaged a member since it last decided what to do.</summary>
        public bool Harmed;
        /// <summary>For support vehicles of a fighting group, that group, and for that one those.</summary>
        public Group? SupportOf, Support;
        /// <summary>For those without a part in the fight, the formation that they support and how many levels behind the fight they are (<see cref="SupportTrucks.Levels"/>).</summary>
        public string Supports = "";
        public int Level = 1;
        /// <summary>All its support vehicles that are not out are armoured, and there are no others in it.</summary>
        public bool Armoured;
        /// <summary>Short of ammunition, the truck it goes back to; for support vehicles that run low, those that refill them. Null when it is not on such a trip.</summary>
        public Group? FetchesFrom;
        /// <summary>Where it was when it left the fight for ammunition, until it is back there.</summary>
        public Vec2d? LeftAt;
        /// <summary>Without guns, the last beat in which it had to go back.</summary>
        public int FellBackAt = -1000;
        /// <summary>Of what it lost in this step, how much does not weigh on it, thanks to medics and mechanics.</summary>
        public double Spared;
        /// <summary>What it has lost in this beat so far, and the suppression that came in: all of it, from its side and from behind. Morale goes by the whole beat.</summary>
        public double LostInBeat, Incoming, Flanking, FromBehind;
        /// <summary>By weapon, the part of a round that is due already. It begins each beat with a chance of its own, so that a gun with one round a beat fires one.</summary>
        public readonly Dictionary<ClashRunner.Weapon, double> Due = new(ReferenceEqualityComparer.Instance);
        /// <summary>The smoke shells it has fired for a screen in this beat, and the last beats in which it gave ammunition and fuel to somebody.</summary>
        public int Screened, GaveAt = -1, RefuelledAt = -1;
        /// <summary>When the guns began to fire in this beat there was enough smoke where it stood: nobody lays more on it in the beat.</summary>
        public bool InSmoke;
        /// <summary>The phase of its contact drill, for how many minutes, and the next one while all decide on theirs.</summary>
        public GroupDrill Drill;
        public double DrillMinutes;
        public (GroupDrill Phase, string Reason) NextDrill;
        /// <summary>It fires fast at the start of this firefight; and it has not done so since it last reorganised.</summary>
        public bool Rapid, Ready = true;
        /// <summary>The enemy that it last fired at with most effect.</summary>
        public Group? Foe;
        /// <summary>How many were fit when the contact began, how often it has broken off, and where to.</summary>
        public int FitAtContact, BreakOffs;
        public Vec2d BreaksOffTo;
        /// <summary>It is a sandworm, or several (<see cref="ClashState.Hunt"/>): now under the sand; and whether its wormsign has been told of since it went down.</summary>
        public required bool Burrows;
        public bool Under, SignTold;
        /// <summary>For how long it has lain on the sand, and how long ago it last came up at somebody.</summary>
        public double UpS = double.PositiveInfinity, SinceBiteS = double.PositiveInfinity;
        /// <summary>Whom it goes for, whether it comes up under him in this step, and how often it has swallowed somebody.</summary>
        public Group? Prey;
        public bool Bursts;
        public int Meals;
        public readonly List<(Group Target, List<int> Took, List<int> Fell, double Suppression)> Bites = new();
        // As the events so far tell it.
        public (Vec2d At, Vec2d Facing) ToldPlace;
        /// <summary>For a worm, its way in this step.</summary>
        public List<WayPoint>? Way;
        public GroupAction ToldAction;
        public (double Suppression, double Morale, double DugIn, GroupMood Mood) ToldMind;

        public Vec2d[] Route = Array.Empty<Vec2d>();
        public int Leg;
        /// <summary>The way round water to <see cref="AroundTo"/>, the next point first. Empty while it can go straight.</summary>
        public readonly Queue<Vec2d> Around = new();
        public Vec2d AroundTo;

        public Pcg32Random Random = null!;
        // This step's decision and fire.
        public Vec2d? GoTo, FaceTo;
        public double ToGoM;
        public readonly List<GroupFired> Shots = new();
        /// <summary>What it lobbed, and the suppression of one shell. The hits are worked out when all have fired.</summary>
        public readonly List<(GroupShelled Fire, double Suppression)> Shells = new();
        public readonly List<(int Target, int Member, string Round, HitShot Shot)> Hits = new();
        /// <summary>For artillery, the enemy before whom it lays a smoke screen now, and who of its own side needs it most.</summary>
        public (Group Enemy, Group Covers)? Screen;

        /// <summary>Whole levels, with room for the rounding of the parts that add up to one.</summary>
        public int DugInLevel => (int)(DugIn + 1e-6);
        public bool InFight => OnMap && !Withdrawn;
        /// <summary>In the fight and not running from it.</summary>
        public bool Holds => InFight && Mood < GroupMood.Routing;
        public Vec2d Goal => Route[Leg];
    }

    readonly ClashRunner _runner;
    readonly GroundClashRulesBlueprint _rules;
    readonly ClashSetup _setup;
    readonly BattleTerrain _terrain;
    /// <summary>The cells that those on land can cross.</summary>
    readonly bool[] _open;
    readonly Group[] _groups;
    /// <summary>The groups by side, and the place of each among <see cref="_groups"/> by its id.</summary>
    readonly Group[][] _bySide;
    readonly Dictionary<int, int> _indexOf;
    /// <summary>[i, j]: how much of group j's height group i can see, 0..1. Kept from beat to beat for pairs that stay where they are. Ask <see cref="Shown"/> for it.</summary>
    readonly float[,] _shown;
    /// <summary>[i, j] with i of side 0: somebody has moved since that was worked out. It is done when somebody asks, by where they stood and how tall they were when all last looked round.</summary>
    readonly bool[,] _toLook;
    readonly (Vec2d At, double TallM)[] _stood;
    readonly List<ClashEvent> _events = new();
    readonly FireCall?[] _calledFor = new FireCall?[2];
    /// <summary>By side, the groups with guns that came to this clash able to fight. The army's morale is theirs.</summary>
    readonly List<Group>[] _fighting = new List<Group>[2];
    readonly int?[] _objectiveBeat = new int?[2], _withdrewBeat = new int?[2];
    /// <summary>What strikes and lobbed shells did to each group in this step, for the end of it.</summary>
    readonly double[] _struckSuppression, _struckLost;
    /// <summary>By side, whether strikes or lobbed shells have landed on it, so that it spreads out.</summary>
    readonly bool[] _shelled = new bool[2];
    /// <summary>By side, whether it came with a medic or a mechanic.</summary>
    readonly bool[] _cared = new bool[2];
    /// <summary>The landing craft, by group and member, that have been damaged since anybody last looked after those aboard them.</summary>
    readonly HashSet<(int Group, int Member)> _damagedCraft = new();
    readonly ClashRunner.Duel?[,] _duels;
    /// <summary>What a missile from orbit hits a roof with.</summary>
    readonly ClashRunner.Shell? _topAttack;
    /// <summary>Smoke by cell, 0 to 100, and the vehicles that burn: where, and for how many beats yet. It changes only between the steps in which groups act.</summary>
    readonly double[] _smoke;
    /// <summary>The same for smoke that hides heat as well. It lies in the same cells as the other kind, and both together count as 100 at most.</summary>
    readonly double[] _thermalSmoke;
    readonly bool _smokeHangs;
    /// <summary>The cells with smoke of either kind, each once.</summary>
    readonly List<int> _smokeIn = new();
    /// <summary>There is smoke somewhere on the field.</summary>
    bool _smoky;
    /// <summary>[i, j] with i before j: the smoke between two groups, and the <see cref="_smokeState"/> that it was worked out in.</summary>
    readonly (int State, double Ordinary, double Thermal)[,] _between;
    /// <summary>Another number after every change of the smoke or of anybody's place.</summary>
    int _smokeState = 1;
    readonly List<(int Cell, double Beats)> _burning = new();
    /// <summary>What a gun can fire at in this step, a design in a group each, with the sum of what they are worth up to there.</summary>
    readonly List<(Group Target, int Kind, double UpTo)> _chances = new();
    /// <summary>The rounds it has left for that gun, without smoke (<see cref="Load"/>).</summary>
    readonly List<ClashRunner.Shell> _loaded = new();
    /// <summary>By speed band, the most <see cref="Aim.Slowing"/> in it: endless for the last, whose share is 0.</summary>
    readonly double[] _bandSlowing;
    readonly double _beatS;
    GroundPaths.Search? _search;
    readonly Dictionary<ClashRunner.Piece, double[]> _levelShares = new();
    readonly double _cosDugIn, _cosFire;
    bool _coarse;
    int _beat;
    /// <summary>The steps of this beat, the one that is fought, and its length: as a share of a beat, and in seconds.</summary>
    int _steps = 1, _step;
    double _share = 1, _stepS;
    /// <summary>The last beat with a shot or with enemies near each other, and how many beats were fought in steps.</summary>
    int _contactAt = -1000, _steppedBeats;
    /// <summary>By shooter, target and round, the last <see cref="GroupFired"/> of this beat among the events, and its step.</summary>
    readonly Dictionary<(int, int, string), (int Event, int Step)> _firedAt = new();

    /// <summary>For the rounding when parts of beats add up.</summary>
    const double Tiny = 1e-6;

    static readonly double CosFront = Math.Cos(Math.PI / 4);
    /// <summary>At sea level, for which lasers have their loss in air.</summary>
    internal const double EarthAirKgM3 = 1.225;

    public ClashState(ClashRunner runner, ClashSetup setup)
    {
        if (setup.Sides.Count != 2)
            throw new ArgumentException($"a clash has two sides, not {setup.Sides.Count}");
        _runner = runner;
        _rules = runner.Clash;
        _setup = setup;
        _terrain = setup.Terrain;
        _open = _terrain.OpenCells(_rules);
        _sand = SandCells();
        _beatS = _rules.BeatMinutes * 60;
        _bandSlowing = runner.Rules.SpeedBands.Select(b => -Math.Log(b.FromShare)).ToArray();
        _cosDugIn = Math.Cos(_rules.DugInArcDeg / 2 * Math.PI / 180);
        _cosFire = Math.Cos(_rules.FireArcDeg / 2 * Math.PI / 180);

        bool allOpen = !_open.Contains(false);
        var whole = setup.Sides.Select(side => new ClashForce(side.HomeM, side.Plan, Array.Empty<int>())).ToArray();
        _groups = setup.Sides.SelectMany((side, i) => side.Groups.Select(g => (Side: i, State: g))).OrderBy(g => g.State.Id).Select((g, index) =>
        {
            var pieces = g.State.Members.SelectMany(m => Enumerable.Repeat((Piece: runner.PieceOf(m.DesignId, g.State.Techs), m.Condition), m.Count)).ToList();
            var force = setup.Sides[g.Side].Forces.FirstOrDefault(f => f.GroupIds.Contains(g.State.Id)) ?? whole[g.Side];
            bool boat = pieces.Any(p => p.Piece.Mobility == GroundMobility.Boat);
            bool burrows = pieces.All(p => p.Piece.Burrows);
            var (open, home) = burrows ? SandOf(g.State.PositionM, force.HomeM) : WaysOf(pieces.Select(p => p.Piece), boat, g.State.PositionM, force.HomeM);
            var group = new Group
            {
                Open = open, AllOpen = ReferenceEquals(open, _open) ? allOpen : !open.Contains(false), HomeM = home, IsBoat = boat, Burrows = burrows,
                Start = g.State, Index = index, Side = g.Side, Task = Task.Hold,
                Pieces = pieces.Select(p => p.Piece).ToArray(), Conditions = pieces.Select(p => p.Condition).ToArray(),
                EntersAt = setup.Sides[g.Side].EntersAtBeat.GetValueOrDefault(g.State.Id), FootprintM = _rules.Strike.FootprintM,
                Force = force, HasSoldiers = pieces.Any(p => p.Piece.IsPerson), TurnsToFire = pieces.Any(p => p.Piece.MountArcDeg < 360) && !pieces.Any(p => p.Piece.IsPerson),
                At = burrows ? _terrain.NearestOpen(g.State.PositionM, open) : g.State.PositionM, Facing = Direction(g.State.FacingDeg), DugFacing = Direction(g.State.FacingDeg), Suppression = g.State.Suppression, Morale = g.State.Morale,
                Mood = g.State.Mood, DugIn = g.State.DugIn, Action = g.State.Action, Withdrawn = g.State.Withdrawn,
            };
            foreach (var (round, count) in g.State.Ammo)
                group.Ammo[round] = count;
            CountMembers(group);
            group.ToldPlace = (g.State.PositionM, group.Facing);
            group.ToldAction = group.Action;
            group.ToldMind = (group.Suppression, group.Morale, group.DugIn, group.Mood);
            return group;
        }).ToArray();
        for (int i = 1; i < _groups.Length; i++)
            if (_groups[i].Start.Id == _groups[i - 1].Start.Id)
                throw new ArgumentException($"two groups have the id {_groups[i].Start.Id}");
        foreach (var g in _groups)
            _cared[g.Side] |= g.Pieces.Any(p => p.MedicalCare > 0 || p.RepairSkill > 0);
        foreach (var army in _groups.GroupBy(g => (g.Side, g.Force)))
        {
            var levels = SupportTrucks.Levels(army.Select(g => g.Start).ToList(), runner);
            foreach (var g in army)
            {
                (g.Supports, g.Level) = levels[g.Start.Id];
                g.SupportOf = army.FirstOrDefault(o => o.Start.Id == g.Start.TrucksOf);
                if (g.SupportOf != null)
                    g.SupportOf.Support = g;
            }
        }
        _bySide = new[] { _groups.Where(g => g.Side == 0).ToArray(), _groups.Where(g => g.Side == 1).ToArray() };
        _indexOf = _groups.ToDictionary(g => g.Start.Id, g => g.Index);
        _shown = new float[_groups.Length, _groups.Length];
        _toLook = new bool[_groups.Length, _groups.Length];
        _stood = new (Vec2d, double)[_groups.Length];
        _struckSuppression = new double[_groups.Length];
        _struckLost = new double[_groups.Length];
        _targetsOf = new int[_groups.Length];
        _smoke = new double[_terrain.Columns * _terrain.Rows];
        _thermalSmoke = new double[_smoke.Length];
        _between = new (int, double, double)[_groups.Length, _groups.Length];
        _smokeHangs = setup.AirDensityKgM3 >= _rules.Smoke.LeastAirKgM3;
        _topAttack = setup.Strikes == null ? null : runner.TopAttackShell();
        _flights = setup.Air.OrderBy(a => a.Id).Select(FlightOf).ToArray();
        _duels = new ClashRunner.Duel?[runner.Shells, _groups.SelectMany(g => g.Pieces).Concat(_flights.SelectMany(f => f.Pieces)).Max(p => p.Index) + 1];
        for (int side = 0; side < 2; side++)
            foreach (var (force, i) in setup.Sides[side].Forces.Append(whole[side]).Select((f, i) => (f, i)))
                Plan(side, i, force);
        foreach (var (id, craft) in setup.Sides.SelectMany(s => s.Aboard))
        {
            Group g = _groups.First(o => o.Start.Id == id), by = _groups.First(o => o.Start.Id == craft);
            g.Craft = by;
            by.Cargo.Add(g);
        }
        foreach (var by in _groups.Where(g => g.Cargo.Count > 0 && g.Force.Plan != ClashPlan.Withdraw))
            by.Route = new[] { BeachFor(by) };
    }

    /// <summary>Where a landing craft goes: straight in to the shore, or as near to it as its water goes.</summary>
    Vec2d BeachFor(Group by)
    {
        var sea = Towards(_setup.ObjectiveM, by.Force.HomeM);
        var aside = new Vec2d(-sea.Y, sea.X);
        return OnMap(by, _terrain.Waterline(_setup.ObjectiveM + aside * Dot(by.At - _setup.ObjectiveM, aside), Degrees(sea)) + sea * _terrain.CellM);
    }

    /// <summary>Where those can go who are in a group, from where they are, and where they leave the map. A vessel does so where its water does, if that reaches the edge.</summary>
    (bool[] Open, Vec2d HomeM) WaysOf(IEnumerable<ClashRunner.Piece> pieces, bool boat, Vec2d at, Vec2d home)
    {
        if (GroundGoing.OpenTo(pieces, _terrain, _rules) is not { } open)
            return (_open, home);
        if (boat)
        {
            var water = _terrain.JoinedTo(_terrain.CellAt(at), open);
            open = new bool[open.Length];
            foreach (int cell in water)
                open[cell] = true;
            var edge = water.Where(c => c % _terrain.Columns is var column && c / _terrain.Columns is var row && (column == 0 || row == 0 || column == _terrain.Columns - 1 || row == _terrain.Rows - 1)).ToList();
            if (edge.Count > 0)
                return (open, _terrain.MiddleOf(edge.MinBy(c => ((_terrain.MiddleOf(c) - home).Length, c))));
        }
        return (open, _terrain.NearestOpen(home, open));
    }

    /// <summary>The groups in the order this run goes through them.</summary>
    Group InTurn(int i) => _groups[_runner.Backwards ? _groups.Length - 1 - i : i];

    ClashRunner.Duel DuelOf(ClashRunner.Shell shell, ClashRunner.Piece defender)
        => _duels[shell.Index, defender.Index] ??= _runner.DuelOf(shell, defender);

    static Vec2d Direction(double deg) => new(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180));
    /// <summary>A facing as a clash gives it back: the same direction, from -180 to 180.</summary>
    internal static double Normal(double deg) => Degrees(Direction(deg));
    static double Degrees(Vec2d direction) => Math.Atan2(direction.Y, direction.X) * 180 / Math.PI;
    static double Dot(Vec2d a, Vec2d b) => a.X * b.X + a.Y * b.Y;
    static Vec2d Towards(Vec2d from, Vec2d to)
    {
        var way = to - from;
        double length = way.Length;
        return length < 1e-6 ? new Vec2d(1, 0) : way * (1 / length);
    }

    bool Suppressed(Group g) => g.Suppression >= _rules.SuppressedAt;
    bool Pinned(Group g) => g.Suppression >= _rules.PinnedAt;
    static bool Usable(GroundCondition c) => (c & (GroundCondition.Out | GroundCondition.WeaponOut)) == 0;
    static bool CanFight(Group g) => g.Alive.Any(m => g.Pieces[m].Weapons.Count > 0 && Usable(g.Conditions[m]));

    void CountMembers(Group g)
    {
        g.Alive = Enumerable.Range(0, g.Pieces.Length).Where(m => (g.Conditions[m] & GroundCondition.Out) == 0).ToList();
        g.Room.Clear();
        g.Guns = g.Alive.Select(m => g.Pieces[m]).Where(p => p.Weapons.Count > 0).Distinct().ToList();
        g.ReachM = g.Guns.SelectMany(p => p.Weapons).Select(w => w.Gun.Indirect ? w.Gun.DirectRangeM : w.Gun.RangeM).DefaultIfEmpty(0).Max();
        g.Observes = g.Alive.Any(m => g.Pieces[m].Observer);
        g.Crewed = g.Alive.Any(m => g.Pieces[m].CrewWork.Crew > 0);
        if (g.Alive.Count == 0)
            return;
        g.Armoured = g.Alive.All(m => g.Pieces[m] is { Supports: true, Armoured: true });
        g.Kinds = g.Alive.GroupBy(m => g.Pieces[m]).OrderByDescending(p => p.Count()).Select(p => (p.Key, p.ToList())).ToList();
        g.Looks = g.Kinds[0].Piece;
        g.SpeedMs = g.Kinds.Min(k => k.Piece.HasAir(_setup.OxygenKPa) ? k.Piece.SpeedMs : 0);
        g.Visibility = g.Kinds.Max(k => k.Piece.Visibility);
        g.Sight = g.Kinds.Max(k => k.Piece.Sight);
        g.SmokeSeeThrough = g.Kinds.Max(k => k.Piece.SmokeSeeThrough);
        // Nothing keeps a beast of that size down.
        g.SuppressionShare = g.Burrows ? 0 : _rules.VehicleSuppressionShare + (1 - _rules.VehicleSuppressionShare) * g.Alive.Count(m => g.Pieces[m].IsPerson) / g.Alive.Count;
    }

    /// <summary>Gives each group of an army its task and the way there.</summary>
    void Plan(int side, int number, ClashForce force)
    {
        var plan = force.Plan;
        var groups = _groups.Where(g => g.Side == side && g.Force == force).ToList();
        // A support vehicle with a gun has it to defend itself.
        foreach (var g in groups.Where(g => g.Guns.All(p => p.Supports)))
            g.Task = Task.Supply;
        foreach (var g in groups.Where(IsArtillery))
        {
            g.Task = Task.Artillery;
            g.Route = new[] { plan == ClashPlan.Hold ? g.At : FirePlace(g) };
        }
        // Launchers that fire at nothing on the ground stay where they are and cover the rest.
        var armed = groups.Where(g => g.Guns.Count > 0 && g.Task is not (Task.Artillery or Task.Supply) && g.Guns.Any(p => p.Weapons.Any(w => w.Gun.RangeM > 0))).ToList();
        if (plan is ClashPlan.Hold or ClashPlan.Withdraw || armed.Count == 0)
            return;

        // Vessels support the others from the water, and have no place in their line.
        foreach (var g in armed.Where(g => g.IsBoat).ToList())
        {
            g.Task = Task.Pin;
            g.Route = new[] { FirePost(g) };
            armed.Remove(g);
        }
        if (armed.Count == 0)
            return;

        if (plan is ClashPlan.Sweep or ClashPlan.Pursue)
        {
            PlanSearch(armed, force);
            return;
        }
        var middle = armed.Aggregate(Vec2d.Zero, (sum, g) => sum + g.At) * (1.0 / armed.Count);
        var objective = _setup.ObjectiveM;
        var ahead = Towards(middle, objective);
        var left = new Vec2d(-ahead.Y, ahead.X);
        double Aside(Group g) => Dot(g.At - middle, left);
        if (plan == ClashPlan.PinAndFlank)
        {
            double way = new Pcg32Random(SeedTree.Derive(ClashSeed, "flank", side + 2 * number)).Next(2) == 0 ? 1 : -1;
            // Those already nearest that side go. Guns without an engine never do.
            var flankers = armed.Where(g => g.SpeedMs > _rules.PushedSpeedMs && !g.Looks.Observer && !g.Looks.IsAntiAir).GroupBy(g => g.Looks.IsPerson)
                .SelectMany(kind => kind.OrderByDescending(g => way * Aside(g)).Take((int)Math.Ceiling(kind.Count() * _rules.FlankShare))).ToHashSet();
            var outside = left * (way * _rules.FlankOutM);
            int marching = 0;
            foreach (var g in armed)
            {
                g.Task = flankers.Contains(g) ? Task.Flank : Task.Pin;
                if (g.Task == Task.Pin)
                {
                    g.Route = new[] { OnMap(g, objective - ahead * PinFrom(g) + left * Aside(g)) };
                    continue;
                }
                // Out to the side, past the objective, and back at it from behind; a hundred metres from one group to the next.
                double place = 100 * (marching++ - (flankers.Count - 1) / 2.0);
                g.Route = new[]
                {
                    OnMap(g, middle + ahead * (300 + place) + outside), OnMap(g, objective - ahead * (300 - place) + outside),
                    OnMap(g, objective + ahead * 600 + outside * 0.5 + left * place), OnMap(g, objective + left * (place * 0.5)),
                };
            }
            return;
        }
        foreach (var g in armed)
        {
            if (g.Looks.IsAntiAir)
            {
                // They cover the attack from behind it.
                g.Task = Task.Pin;
                g.Route = new[] { OnMap(g, objective - ahead * PinFrom(g) + left * Aside(g)) };
                continue;
            }
            // Observers watch, from the first place where they see something.
            g.Task = g.Looks.Observer ? Task.Pin : Task.Assault;
            g.Route = new[] { OnMap(g, objective + left * (g.Looks.Observer ? Aside(g) : 0.3 * Aside(g))) };
        }
    }

    /// <summary>
    /// The ways of an army that looks for the enemy. A pursuer goes straight on to the edge he runs for. In a sweep the groups go side by side along the map, from one end of it to the other; when
    /// they are too few for its width they come back over the next strip, and so on for as long as the clash lasts. It knows no more than where the enemy's edge is.
    /// </summary>
    void PlanSearch(List<Group> armed, ClashForce force)
    {
        var ahead = Towards(force.HomeM, _setup.ObjectiveM);
        foreach (var g in armed)
        {
            g.Task = Task.Search;
            g.Route = new[] { g.At };
        }
        var movers = armed.Where(g => g.SpeedMs > _rules.PushedSpeedMs && !g.Looks.IsAntiAir).ToList();
        if (force.Plan == ClashPlan.Pursue)
        {
            foreach (var g in movers)
                g.Route = new[] { OnMap(g, _terrain.Edge(g.At, Degrees(ahead))) };
            return;
        }
        // Those who cannot keep up cover the others from where they are.
        foreach (var g in armed.Except(movers))
            g.Task = Task.Pin;
        if (movers.Count == 0)
            return;

        const double fromEndM = 200;
        const int passes = 3;
        bool along = Math.Abs(ahead.X) >= Math.Abs(ahead.Y);
        double length = along ? _terrain.LengthM : _terrain.WidthM, width = along ? _terrain.WidthM : _terrain.LengthM;
        double On(Vec2d p) => along ? p.X : p.Y;
        double Across(Vec2d p) => along ? p.Y : p.X;
        Vec2d At(double on, double across) => along ? new(on, across) : new(across, on);
        movers = movers.OrderBy(g => Across(g.At)).ThenBy(g => g.Index).ToList();
        int strips = Math.Max(1, (int)Math.Ceiling(width / (movers.Count * _rules.Search.LaneM) - Tiny));
        double strip = width / strips, lane = strip / movers.Count, on = movers.Average(g => On(g.At)), across = movers.Average(g => Across(g.At));
        // The nearest strip first; on later days it begins with another one.
        var order = Enumerable.Range(0, strips).OrderBy(s => Math.Abs((s + 0.5) * strip - across)).ThenBy(s => s).ToList();
        bool up = _setup.ClashIndex == 0 ? On(ahead) > 0 : on < length / 2;
        for (int i = 0; i < movers.Count; i++)
        {
            var g = movers[i];
            var route = new List<Vec2d>();
            bool onwards = up;
            for (int pass = 0; pass < Math.Max(passes, strips); pass++, onwards = !onwards)
            {
                double at = (order[(pass + _setup.ClashIndex) % strips] * movers.Count + i + 0.5) * lane, end = onwards ? length - fromEndM : fromEndM;
                // They spread out on the way, and only then go straight on.
                double begin = pass > 0 ? length - end : Math.Clamp(On(g.At) + (onwards ? 1 : -1) * Math.Abs(at - Across(g.At)), fromEndM, length - fromEndM);
                route.Add(OnMap(g, At(begin, at)));
                route.Add(OnMap(g, At(end, at)));
            }
            g.Route = route.ToArray();
        }
    }

    /// <summary>
    /// The place a searching group goes to: the nearest enemy that its side sees, or where it last saw one. Those who can no longer fight or are leaving come after the others, but not for a pursuer. That one
    /// does not go to where it saw somebody, who has run on since, but on to the edge.
    /// </summary>
    Vec2d? Quarry(Group g)
    {
        const double lessWorthM = 1000;
        bool pursues = g.Force.Plan == ClashPlan.Pursue;
        Vec2d? found = null;
        double least = double.PositiveInfinity;
        foreach (var e in _bySide[1 - g.Side])
        {
            if ((e.Spotted && e.OnMap ? e.At : e.Spotted || pursues ? (Vec2d?)null : e.SeenAt) is not { } at)
                continue;
            double distance = (at - g.At).Length;
            if (!pursues && distance > _rules.Search.HuntWithinM)
                continue;
            distance += !pursues && (e.Withdrawn || e.Guns.Count == 0) ? lessWorthM : 0;
            if (distance < least)
                (least, found) = (distance, at);
        }
        return found;
    }

    /// <summary>It is well ahead of the others that go for the same enemy, who are on their way: together they are stronger.</summary>
    bool AheadOfOthers(Group g, Vec2d quarry)
    {
        double sum = 0;
        int count = 0;
        foreach (var o in _bySide[g.Side])
            if (o != g && o.Task == Task.Search && o.Holds && o.Mood == GroupMood.Steady && !Pinned(o) && !Stuck(o) && !o.Blocked && o.FetchesFrom == null && o.Hunts is { } theirs && (theirs - quarry).Length <= _rules.Search.LaneM)
            {
                sum += (o.At - quarry).Length;
                count++;
            }
        return count > 0 && (g.At - quarry).Length < sum / count - 2 * _rules.WaitForOthersM;
    }

    /// <summary>
    /// How far before the objective a group stops that fires from the front. The objective is on high ground, and an observer who sees
    /// nothing goes on to it: from below nobody sees what is behind.
    /// </summary>
    double PinFrom(Group g) => g.Looks.Observer ? 0 : g.Looks.IsPerson ? _rules.PinFromM : _rules.VehiclePinFromM;

    static bool IsArtillery(Group g) => IsArtillery(g.Kinds.Select(k => (k.Piece, k.Members.Count)));

    /// <summary>At least half of a group's members with guns have one that lobs its shells for their main gun.</summary>
    internal static bool IsArtillery(IEnumerable<(ClashRunner.Piece Piece, int Count)> members)
    {
        var armed = members.Where(m => m.Piece.Weapons.Count > 0).ToList();
        int guns = armed.Where(m => m.Piece.IsArtillery).Sum(m => m.Count);
        return guns > 0 && 2 * guns >= armed.Sum(m => m.Count);
    }

    /// <summary>Where an attacker's artillery fires from: where it is, or on its own side of the objective, neither too near nor out of range, nor further back than home.</summary>
    Vec2d FirePlace(Group g)
    {
        var objective = _setup.ObjectiveM;
        var home = Towards(objective, g.Force.HomeM);
        var aside = new Vec2d(-home.Y, home.X);
        double from = (g.At - objective).Length, reach = g.Guns.SelectMany(p => p.Weapons).Where(w => w.Gun.Indirect).Min(w => w.Gun.RangeM);
        double wanted = Math.Min(Math.Max(_rules.IndirectFire.StandOffM, Math.Min(from, 0.9 * reach)), (g.Force.HomeM - objective).Length);
        return wanted == from ? g.At : OnMap(g, objective + home * wanted + aside * Dot(g.At - objective, aside));
    }

    /// <summary>
    /// Where a vessel fires on the objective from: a place on its water that is as far off as other vehicles stop, within the reach of its guns, and from
    /// which it sees the objective; rather on its own side, and not where another vessel goes.
    /// </summary>
    Vec2d FirePost(Group g)
    {
        const double unseenM = 500, apartM = 100;
        double reach = 0.9 * g.Guns.SelectMany(p => p.Weapons).Max(w => w.Gun.RangeM), wanted = Math.Min(PinFrom(g), 0.8 * reach);
        var home = Towards(_setup.ObjectiveM, g.Force.HomeM);
        var taken = _groups.Where(o => o != g && o.Side == g.Side && o.IsBoat && o.Route.Length > 0).Select(o => o.Route[^1]).ToList();
        double Cost(Vec2d at)
        {
            double distance = (at - _setup.ObjectiveM).Length;
            return Math.Abs(distance - wanted) + 4 * Math.Max(0, distance - reach) + 0.3 * Math.Max(0, -Dot(at - _setup.ObjectiveM, home))
                + (distance <= reach && _terrain.Shown(at, g.Looks.TallM, _setup.ObjectiveM, g.Looks.TallM).OfB <= 0 ? unseenM : 0)
                + 5 * Math.Max(0, apartM - taken.Select(t => (t - at).Length).DefaultIfEmpty(apartM).Min());
        }
        return Enumerable.Range(0, g.Open.Length).Where(c => g.Open[c]).Select(c => _terrain.MiddleOf(c)).MinBy(Cost);
    }

    /// <summary>The place on the map nearest to a point where a group can stand.</summary>
    Vec2d OnMap(Group g, Vec2d p) => _terrain.NearestOpen(p, g.Open);

    ulong ClashSeed => SeedTree.Derive(_setup.BattleSeed, "clash", _setup.ClashIndex);

    /// <summary>Of streams for what can happen in every step. The first step of a beat has that of the beat.</summary>
    ulong StepSeed => SeedTree.Derive(ClashSeed, "beat", _beat) is var beat && _step == 0 ? beat : SeedTree.Derive(beat, "step", _step);

    public ClashReport Run()
    {
        Enter();
        var offMap = _groups.Where(g => !g.OnMap).Select(g => g.Start.Id).ToList();
        for (int side = 0; side < 2; side++)
            _fighting[side] = _groups.Where(g => g.Side == side && g.Task != Task.Supply && g.Force.Plan != ClashPlan.Withdraw && !g.Withdrawn && g.Alive.Count > 0).ToList();
        Look(everyone: true);
        foreach (var g in _groups)
            if ((g.OnMap || g.Transport != null) && g.Force.Plan == ClashPlan.Withdraw)
                GiveUp(g, "it has orders to leave");

        ulong clash = ClashSeed;
        for (_beat = 0; _beat < _rules.Beats; _beat++)
        {
            ulong beat = SeedTree.Derive(clash, "beat", _beat);
            foreach (var g in _groups)
            {
                g.Random = new Pcg32Random(SeedTree.Derive(beat, "group", g.Start.Id));
                g.LostInBeat = g.Incoming = g.Flanking = g.FromBehind = g.Screened = 0;
                g.Due.Clear();
                if (_rules.FireReveal != null)
                {
                    // One roll for the whole beat, however many volleys there are in it.
                    g.GivenAway.Clear();
                    g.GivenAwayAt = -Math.Log(1 - new Pcg32Random(SeedTree.Derive(beat, "reveal", g.Start.Id)).NextDouble());
                }
            }
            _firedAt.Clear();

            if (_beat > 0)
                Enter();
            _steps = InContact() ? Math.Max(1, _rules.Steps.PerBeat) : 1;
            _share = 1.0 / _steps;
            _stepS = _beatS / _steps;
            if (_steps > 1)
                _steppedBeats++;
            for (_step = 0; _step < _steps; _step++)
                FightStep(beat);
            // Those who left the field on the way are as they were then.
            foreach (var g in _groups)
                if (_steps > 1 && Mind(g) != g.ToldMind)
                    TellMind(g);
            TellSmoke();
        }

        return new ClashReport(_setup.BattleSeed, _setup.ClashIndex, _rules.BeatMinutes, _setup.Sides.Select((s, i) => new ClashSideResult(s.Name,
            _groups.Where(g => g.Side == i).Select(g => g.Start).ToList(), _groups.Where(g => g.Side == i).Select(Closing).ToList(),
            _objectiveBeat[i], _withdrewBeat[i])).ToList(), _events, _coarse) { ObjectiveM = _setup.ObjectiveM, OffMapAtStart = offMap, Air = _flights.Select(ResultOf).ToList(), SteppedBeats = _steppedBeats };
    }

    /// <summary>One step of a beat, or the whole of it. Strikes and aircraft come once a beat, at its start.</summary>
    void FightStep(ulong beatSeed)
    {
        Drift();
        Strike(beatSeed);
        if (_step == 0)
            Fly(beatSeed);
        BailOut(_struckLost);
        PlanTrips();
        Drill();
        GoUnder();
        for (int i = 0; i < _groups.Length; i++)
            Decide(InTurn(i));
        foreach (var g in _groups)
            g.Harmed = false;
        Hide();
        Spot();
        SeeWormsign();
        Move();
        Ride();
        foreach (var g in _groups)
        {
            if (g.Action != g.ToldAction)
                _events.Add(new GroupActed(_beat, g.Start.Id, g.ToldAction = g.Action));
            if ((g.At, g.Facing) != g.ToldPlace)
                _events.Add(new GroupMoved(_beat, g.Start.Id, g.ToldPlace.At, g.At, Degrees(g.Facing)) { Way = g.Moved ? g.Way : null });
            g.ToldPlace = (g.At, g.Facing);
        }
        foreach (var g in _groups)
            Resupply(g);
        foreach (var g in _groups)
            Refill(g);
        Surface();
        Look(everyone: false);
        foreach (var g in _groups)
            TurnToFire(g);
        if (_step == 0)
            foreach (var g in _groups)
                g.InSmoke = SmokeIn(_terrain.CellAt(g.At)) > _rules.Smoke.EnoughSmoke;
        PlanScreens();
        for (int i = 0; i < _groups.Length; i++)
            Fire(InTurn(i));
        Settle();
        foreach (var g in _groups)
        {
            g.DrillMinutes += _stepS / 60;
            g.UpS += _stepS;
            g.SinceBiteS += _stepS;
        }
    }

    /// <summary>
    /// Whether this beat is fought in steps, by all: somebody has fired or was hit, or a side has known of an enemy near one of its groups, now or a few beats ago
    /// (<see cref="GroundStepRulesBlueprint"/>).
    /// </summary>
    bool InContact()
    {
        var rules = _rules.Steps;
        if (_contactAt < _beat && _groups.Any(e => e.InFight && e.Spotted && _groups.Any(g => g.Side != e.Side && g.InFight && (g.At - e.At).Length <= rules.WithinM)
            || e.Holds && e.Burrows))
            _contactAt = _beat;
        return _beat - _contactAt <= rules.HoldBeats;
    }

    double SuppressionScale => _rules.SuppressionScale * (_steps == 1 ? 1 : _rules.Steps.SuppressionShare);

    /// <summary>The chance that something happens in this step that would happen in a whole beat with <paramref name="chance"/>.</summary>
    double InStep(double chance) => _steps == 1 ? chance : 1 - Math.Pow(1 - chance, _share);

    /// <summary>
    /// The part of a beat that counts in this step for what comes with each quiet beat, from the <paramref name="from"/>-th on. In steps it is the time beyond those beats: under fire
    /// that comes now and then, that is on average as much as with whole beats, of which only those count in which none came.
    /// </summary>
    double QuietShare(Group g, int from) => g.QuietBeats >= (_steps == 1 ? from - Tiny : from + Tiny) ? _share : 0;

    static (double Suppression, double Morale, double DugIn, GroupMood Mood) Mind(Group g) => (g.Suppression, g.Morale, g.DugIn, g.Mood);

    void TellMind(Group g)
    {
        _events.Add(new GroupPressed(_beat, g.Start.Id, g.Suppression, g.Morale, g.DugIn, g.Mood));
        g.ToldMind = Mind(g);
    }

    /// <summary>
    /// Fire of a step. When the same guns already fired at the same target in this beat, from the same side, it is told as one: a beat has one line for it. Never past a line
    /// for another side, so that the hits stay in the order of the lines.
    /// </summary>
    void TellFire(GroupFired shot)
    {
        var key = (shot.GroupId, shot.TargetId, shot.RoundId);
        if (_firedAt.TryGetValue(key, out var last) && last.Step < _step && _events[last.Event] is GroupFired told && (told.Aspect, told.Exposure, told.Profile) == (shot.Aspect, shot.Exposure, shot.Profile))
        {
            int rounds = told.Rounds + shot.Rounds;
            double Mean(double before, double now) => (before * told.Rounds + now * shot.Rounds) / rounds;
            _events[last.Event] = told with
            {
                Rounds = rounds, Hits = told.Hits + shot.Hits, RangeM = Mean(told.RangeM, shot.RangeM), ImpactSpeedMs = Mean(told.ImpactSpeedMs, shot.ImpactSpeedMs),
                Suppression = told.Suppression + shot.Suppression, BeamShare = shot.BeamShare is { } share ? Mean(told.BeamShare ?? share, share) : null,
            };
            return;
        }
        _firedAt[key] = (_events.Count, _step);
        _events.Add(shot);
    }

    static GroupState Closing(Group g) => g.Start with
    {
        PositionM = g.At, FacingDeg = Degrees(g.Facing),
        Members = g.Pieces.Zip(g.Conditions).GroupBy(m => (m.First.Id, m.Second)).OrderBy(m => m.Key.Id, StringComparer.Ordinal).ThenBy(m => m.Key.Second)
            .Select(m => new GroupMembers(m.Key.Id, m.Key.Second, m.Count())).ToList(),
        Suppression = g.Suppression, Morale = g.Morale, Mood = g.Mood, DugIn = g.DugIn, Ammo = g.Ammo, Action = g.Action, Withdrawn = g.Withdrawn, Surrendered = g.Surrendered,
    };

    // ----- 1. arrivals and strikes -----

    /// <summary>Those whose time has come, as far as there is room on the map; the rest wait. Those who had to wait come up from home.</summary>
    void Enter()
    {
        var came = new List<Group>();
        for (int side = 0; side < 2; side++)
        {
            // Support columns come with their groups, and take nobody's place.
            int room = _rules.MostGroupsPerSide - _groups.Count(g => g.Side == side && g.SupportOf == null && (g.InFight || g.Transport != null));
            var waiting = _groups.Where(g => g.Side == side && !g.Entered && g.Craft == null && g.EntersAt <= _beat && !g.Withdrawn && g.Alive.Count > 0).ToList();
            var enter = waiting.Where(g => g.SupportOf == null).OrderBy(g => g.EntersAt).ThenByDescending(g => g.Morale).ThenBy(g => g.Index).Take(Math.Max(0, room)).ToHashSet();
            foreach (var g in waiting.Where(g => enter.Contains(g.SupportOf ?? g) || g.SupportOf is { } its && (its.Entered || its.Alive.Count == 0 || its.Withdrawn)))
            {
                g.OnMap = g.Entered = true;
                came.Add(g);
                if (_beat == 0)
                    continue;
                g.Moved = true;
                if (g.EntersAt < _beat)
                    g.At = g.HomeM;
                // The enemy may have come up to that edge since: then further along it.
                g.At = _terrain.Apart(g.At, g.Open, _groups.Where(e => e.Side != side && e.InFight && e.Alive.Count > 0).Select(e => e.At).ToList(), _setup.EntryGapM, onEdge: true);
                g.ToldPlace = (g.At, g.Facing);
                _events.Add(new GroupEntered(_beat, g.Start.Id, g.At));
            }
        }
        foreach (var g in came)
            if (CanDive(g))
                Dive(g);
        foreach (var by in came)
            foreach (var g in by.Cargo)
                GoAboard(g, by);
        Mount(came);
    }

    /// <summary>A group is aboard its landing craft from the start, spread over all of them that have what it needs, seats or a deck.</summary>
    void GoAboard(Group g, Group by)
    {
        var afloat = by.Alive.Where(m => (by.Conditions[m] & GroundCondition.MobilityOut) == 0).ToList();
        List<int> Craft(bool person) => afloat.Where(m => person ? by.Pieces[m].Seats > 0 : by.Pieces[m].DeckKg > 0).ToList() is { Count: > 0 } fit ? fit : by.Alive;
        int before = by.Brought.Sum(b => b.Alive.Count);
        g.Seat = new int[g.Pieces.Length];
        for (int i = 0; i < g.Alive.Count; i++)
        {
            var craft = Craft(g.Pieces[g.Alive[i]].IsPerson);
            g.Seat[g.Alive[i]] = craft[(before + i) % craft.Count];
        }
        by.Brought.Add(g);
        (g.Transport, g.Entered, g.DugIn, g.ToldMind.DugIn) = (by, true, 0, 0);
        (g.At, g.Facing) = (by.At, by.Facing);
        _events.Add(new GroupMounted(_beat, g.Start.Id, by.Start.Id));
    }

    /// <summary>It is still aboard the landing craft that it came with.</summary>
    static bool OnCraft(Group g) => g.Craft != null && g.Transport == g.Craft;

    // ----- transports -----

    /// <summary>
    /// Those who come onto the map to attack or to leave get into the transports of their army that are near them, unless an enemy is close.
    /// The transport takes over their task and their way.
    /// </summary>
    void Mount(List<Group> came)
    {
        var rules = _rules.Transport;
        var inContact = came.Where(g => _groups.Any(e => e.Side != g.Side && e.OnMap && (e.At - g.At).Length < rules.DismountFromEnemyM)).ToHashSet();
        foreach (var force in came.Where(g => g.Force.Plan is ClashPlan.Frontal or ClashPlan.PinAndFlank or ClashPlan.Pursue || g.Force.Plan == ClashPlan.Withdraw && _beat == 0).GroupBy(g => g.Force))
        {
            var groups = force.Where(g => g.Task != Task.Artillery && g.Mood < GroupMood.Routing && !inContact.Contains(g)).ToDictionary(g => g.Start.Id);
            foreach (var (id, transport) in GroundTransports.Pairs(groups.Values.Select(g => g.Start).ToList(), _runner.Data,
                (g, t) => (force.Key.Plan == ClashPlan.Withdraw || groups[g.Id].Route.Length > 0) && (groups[g.Id].At - groups[t.Id].At).Length <= rules.MountWithinM && !Stuck(groups[t.Id])))
            {
                Group g = groups[id], by = groups[transport];
                var seats = Enumerable.Range(0, by.Pieces.Length).Where(m => (by.Conditions[m] & (GroundCondition.Out | GroundCondition.MobilityOut)) == 0)
                    .SelectMany(m => Enumerable.Repeat(m, by.Pieces[m].Seats)).Skip(by.Brought.Sum(b => b.Alive.Count)).ToList();
                g.Seat = new int[g.Pieces.Length];
                for (int i = 0; i < g.Alive.Count; i++)
                    g.Seat[g.Alive[i]] = seats[i];
                by.Brought.Add(g);
                (g.Transport, g.OnMap, g.DugIn, g.ToldMind.DugIn) = (by, false, 0, 0);
                if (by.Brought[0] == g)
                    (by.Task, by.Route, by.Leg) = (by.Task == Task.Supply ? Task.Supply : g.Task, g.Route, g.Leg);
                else if (g.Task != by.Brought[0].Task)
                    (g.Task, g.Route) = (by.Brought[0].Task, by.Brought[0].Route);
                // The same way, as far as it can go.
                if (by.Open != _open)
                    by.Route = by.Route.Select(p => OnMap(by, p)).ToArray();
                (g.At, g.Facing) = (by.At, by.Facing);
                _events.Add(new GroupMounted(_beat, g.Start.Id, by.Start.Id));
            }
        }
    }

    static bool Loaded(Group g) => g.Brought.Any(b => b.Transport == g);

    /// <summary>Why those who sit in a transport get out of it now, or empty. It is the same for all in it, and it stops for them.</summary>
    string WhyOut(Group g)
    {
        var by = g.Transport!;
        var rules = _rules.Transport;
        // Landing craft go in under fire, and put one group after the other ashore. One that turns away takes the rest with it.
        if (OnCraft(g))
            return !by.Withdrawn && by.Mood < GroupMood.Routing && by.Beached >= _rules.Landing.UnloadBeatsPerGroup * (by.Cargo.IndexOf(g) + 1) - Tiny ? "the craft is at the beach" : "";
        if (Stuck(by) || g.Alive.Any(m => (by.Conditions[g.Seat[m]] & GroundCondition.MobilityOut) != 0))
            return "the transport cannot go on";
        // On the water nobody gets out of it, but at the end of a vessel's way.
        if (_terrain.Afloat(by.At, by.IsBoat))
            return by.IsBoat && !by.Withdrawn && Remaining(by) < _terrain.CellM ? "the shore is near" : "";
        // On the way home they stay in it.
        if (g.Withdrawn && by.Withdrawn)
            return "";
        if (by.Withdrawn || by.Mood >= GroupMood.Routing)
            return "the transport gives way";
        if (by.Harmed || by.Suppression >= rules.DismountAtSuppression)
            return "the transport is under fire";
        double nearest = double.PositiveInfinity;
        bool pursues = g.Force.Plan == ClashPlan.Pursue;
        foreach (var e in _groups)
            if (e.Side != g.Side && (e.InFight || pursues && e.OnMap) && e.Spotted)
                // On foot nobody catches one who runs: they stay in until they can hit him.
                nearest = Math.Min(nearest, (e.At - by.At).Length + (e.Withdrawn ? Math.Max(0, rules.DismountFromEnemyM - _rules.PinFromM) : 0));
        return by.Blocked || nearest <= rules.DismountFromEnemyM ? "the enemy is near"
            : !pursues && nearest <= rules.CoverFromEnemyM && _terrain.Cover[_terrain.CellAt(by.At)] >= rules.DismountInCover ? "there is cover here"
            : _setup.HasObjective && (by.At - _setup.ObjectiveM).Length <= rules.DismountFromObjectiveM || Remaining(by) < _terrain.CellM ? _setup.HasObjective ? "the objective is near" : "the way ends here" : "";
    }

    /// <summary>After everyone has moved, those who ride are where their transports are, and those who get out stand beside them.</summary>
    void Ride()
    {
        foreach (var g in _groups)
        {
            if (g.Transport is not { } by)
                continue;
            if (g.GetsOut == "")
            {
                (g.At, g.Facing) = (by.At, by.Facing);
                if (!g.Withdrawn)
                    g.Leg = by.Leg;
                continue;
            }
            GetOut(g);
            _events.Add(new GroupDismounted(_beat, g.Start.Id, by.Start.Id, g.GetsOut, g.At));
        }
        foreach (var by in _groups)
            if (by.Cargo.Count > 0)
                by.Beached = by.InFight && Loaded(by) && by.Mood < GroupMood.Routing && Remaining(by) < _terrain.CellM ? by.Beached + _share : 0;
    }

    /// <summary>Beside the transport, one group to its left and the next to its right.</summary>
    void GetOut(Group g)
    {
        var by = g.Transport!;
        int place = by.Brought.IndexOf(g);
        var at = _terrain.OnMap(by.At + new Vec2d(-by.Facing.Y, by.Facing.X) * (_rules.Transport.DismountGapM * (place / 2 + 1) * (place % 2 == 0 ? 1 : -1)));
        g.At = g.Open[_terrain.CellAt(at)] ? at : OnMap(g, g.Craft == by ? at : by.At);
        g.ToldPlace.At = g.At;
        g.Facing = by.Facing;
        (g.Transport, g.OnMap, g.Moved) = (null, true, true);
        if (Loaded(by) || by.Withdrawn)
            return;
        // Its own way is over: from now on it follows them, or goes back.
        if (by.Guns.Count == 0)
            by.Route = new[] { by.HomeM };
        by.Leg = by.Route.Length - 1;
    }

    /// <summary>Those whose vehicle was knocked out with them in it: some are out with it, and the rest find themselves on the ground, shaken.</summary>
    void BailOut(double[] lost)
    {
        var rules = _rules.Transport;
        GoDown(lost);
        var hurt = _groups.Where(g => g.Transport is { } by && !OnCraft(g) && g.Alive.Any(m => (by.Conditions[g.Seat[m]] & GroundCondition.Out) != 0)).ToList();
        foreach (var g in hurt)
        {
            var by = g.Transport!;
            // A stream of its own, so that nobody else's chances hang on it.
            var random = new Pcg32Random(SeedTree.Derive(StepSeed, "bail-out", g.Start.Id));
            GetOut(g);
            int told = _events.Count;
            _events.Add(new GroupBailedOut(_beat, g.Start.Id, by.Start.Id, 0, g.At));
            foreach (int m in g.Alive)
            {
                var vehicle = by.Conditions[g.Seat[m]];
                if ((vehicle & GroundCondition.Out) == 0)
                    continue;
                double roll = random.NextDouble(), loss = (vehicle & GroundCondition.Catastrophic) != 0 ? rules.BlownUpLossChance : rules.LossChance;
                if (roll < loss + rules.HurtChance)
                    Hurt(g, m, roll < loss ? GroundCondition.Out : GroundCondition.CrewHurt, by.Start.Id, "", lost);
            }
            _events[told] = new GroupBailedOut(_beat, g.Start.Id, by.Start.Id, _events.Count - told - 1, g.At);
            CountMembers(g);
            g.Morale = Math.Max(0, g.Morale - rules.BailOutMorale);
            _struckSuppression[g.Index] += rules.BailOutSuppression;
        }
        if (hurt.Count > 0)
            Look(everyone: false);
    }

    /// <summary>
    /// Those aboard landing craft that were hit. Whoever is in one that goes down is lost with it (<see cref="GroundLandingRulesBlueprint.SunkLossChance"/>),
    /// as the army of a flotilla is at sea; the others of the group stay aboard theirs. In one that is only damaged some are wounded.
    /// </summary>
    void GoDown(double[] lost)
    {
        foreach (var g in _groups.Where(OnCraft))
        {
            var by = g.Craft!;
            bool IsSunk(int craft) => (by.Conditions[craft] & GroundCondition.Out) != 0;
            var inSunk = g.Alive.Where(m => IsSunk(g.Seat[m])).ToList();
            var inDamaged = g.Alive.Where(m => g.Pieces[m].IsPerson && !IsSunk(g.Seat[m]) && _damagedCraft.Contains((by.Index, g.Seat[m]))).ToList();
            if (inSunk.Count + inDamaged.Count == 0)
                continue;
            // A stream of its own, so that nobody else's chances hang on it.
            var random = new Pcg32Random(SeedTree.Derive(StepSeed, "craft-hit", g.Start.Id));
            int told = _events.Count;
            _events.Add(new GroupHitAboard(_beat, g.Start.Id, by.Start.Id, 0, inSunk.Count > 0));
            foreach (int m in inSunk)
                if (random.NextDouble() < _rules.Landing.SunkLossChance)
                    // Nobody puts a vehicle right that lies on the bottom of the sea.
                    Hurt(g, m, g.Pieces[m].IsPerson ? GroundCondition.Out : GroundCondition.Out | GroundCondition.Catastrophic, by.Start.Id, "", lost);
            foreach (int m in inDamaged)
                if (random.NextDouble() < _rules.Landing.DamagedHurtChance)
                    Hurt(g, m, GroundCondition.CrewHurt, by.Start.Id, "", lost);
            int hits = _events.Count - told - 1;
            if (inSunk.Count == 0 && hits == 0)
            {
                _events.RemoveAt(told);
                continue;
            }
            _events[told] = new GroupHitAboard(_beat, g.Start.Id, by.Start.Id, hits, inSunk.Count > 0);
            CountMembers(g);
            if (inSunk.Count == 0)
                continue;
            g.Morale = Math.Max(0, g.Morale - _rules.Transport.BailOutMorale);
            g.ToldMind.Morale = g.Morale;
            _events.Add(new GroupPressed(_beat, g.Start.Id, g.Suppression, g.Morale, g.DugIn, g.Mood));
            var afloat = by.Alive.Where(craft => !IsSunk(craft)).ToList();
            if (g.Alive.Count == 0)
            {
                GiveUp(g, "it went down with its craft");
                g.Transport = null;
                _events.Add(new GroupLeft(_beat, g.Start.Id));
            }
            else if (afloat.Count == 0)
            {
                GetOut(g);
                _events.Add(new GroupDismounted(_beat, g.Start.Id, by.Start.Id, "its craft has gone down", g.At));
            }
            else
                foreach (int m in g.Alive.Where(m => IsSunk(g.Seat[m])))
                    g.Seat[m] = afloat[m % afloat.Count];
        }
        _damagedCraft.Clear();
    }

    /// <summary>What comes down in this beat, on friend and enemy alike, and what the spotters call for in the next.</summary>
    void Strike(ulong beatSeed)
    {
        var rules = _rules.Strike;
        Array.Clear(_struckSuppression);
        Array.Clear(_struckLost);
        foreach (var g in _groups)
            g.FootprintM = _shelled[g.Side] && g.DugInLevel == 0 ? rules.SpreadFootprintM : rules.FootprintM;
        if (_setup.Strikes == null || _step > 0)
            return;
        // Reports are a beat old. A forward observer who still sees the target leads it, and makes up for part of that.
        for (int side = 0; side < 2; side++)
            _calledFor[side] = Call(side, onlyObserved: true) ?? (_calledFor[side] is { } last ? last with { ObserverId = null } : null);
        int number = 0;
        foreach (var landing in _setup.Strikes(_beat, _calledFor))
        {
            var random = new Pcg32Random(SeedTree.Derive(beatSeed, "strike", number++));
            _events.Add(new StrikeLanded(_beat, landing));
            foreach (var g in _groups)
                if (g.OnMap && g.Alive.Count > 0)
                    Struck(g, landing.AtM, landing.LethalRadiusM, landing.SuppressionRadiusM, rules.Suppression, -1 - landing.BySide, "", random, landing.Profile);
            if (landing.Profile == AttackProfile.TopAttack)
                OnTheRoof(landing, random);
            Smoke(landing.AtM, landing.LethalRadiusM / rules.LethalMPerCubeRootKg);
            _shelled[1 - landing.BySide] = true;
        }
        for (int side = 0; side < 2; side++)
            _calledFor[side] = Call(side, onlyObserved: false);
    }

    /// <summary>The enemy that a side wants strikes on: the largest that a forward observer sees, or else the largest that is spotted, and none near its own groups.</summary>
    /// <param name="onlyObserved">For what comes down in this beat: only what an observer sees and leads. Otherwise for the next beat, where the target is now.</param>
    FireCall? Call(int side, bool onlyObserved)
        => _groups.Where(g => g.Side != side && g.InFight && g.Spotted).Select(g => (Group: g, Observer: ObserverOf(side, g), AimM: onlyObserved ? AimPoint(g, _beatS, observed: true) : g.At))
            .Where(t => (!onlyObserved || t.Observer != null) && !DangerClose(side, t.Group.At, 0) && !DangerClose(side, t.AimM, 0))
            .OrderByDescending(t => t.Observer != null).ThenByDescending(t => t.Group.Alive.Count)
            .Select(t => (FireCall?)new FireCall(t.AimM, t.Observer)).FirstOrDefault();

    /// <summary>
    /// Where fire comes down that takes <paramref name="lagS"/> seconds from the report to the target: as far behind a group as it went in that
    /// time, and no further than it went in the last beat. An observer leads it, and makes up for part of the time.
    /// </summary>
    Vec2d AimPoint(Group g, double lagS, bool observed)
        => g.At - Went(g, Math.Min(lagS * (observed ? _rules.IndirectFire.ObservedLeadLagShare : 1), _beatS));

    /// <summary>The way a group has gone in the last <paramref name="forS"/> seconds, up to a beat.</summary>
    static Vec2d Went(Group g, double forS)
    {
        var way = Vec2d.Zero;
        for (int i = g.Trail.Count - 1; i >= 0 && forS > 0; i--)
        {
            var (by, took) = g.Trail[i];
            way += by * Math.Min(1, forS / took);
            forS -= took;
        }
        return way;
    }

    /// <summary>Whether a point is too near a side's own groups to call for fire on it.</summary>
    /// <param name="scatterM">Of the fire that is called for, on top of the distance that is always kept.</param>
    bool DangerClose(int side, Vec2d at, double scatterM)
    {
        foreach (var own in _groups)
            if (own.Side == side && own.OnMap && (own.At - at).Length < _rules.Strike.DangerCloseM + scatterM)
                return true;
        return false;
    }

    /// <summary>
    /// The nearest forward observer of a side that sees a group itself, by its id, or else minus the id of scouts in the air that see it, or null.
    /// On the ground, pinned or running it directs nothing.
    /// </summary>
    int? ObserverOf(int side, Group target)
    {
        int? found = null;
        double nearest = double.PositiveInfinity;
        foreach (var g in _groups)
            if (g.Side == side && g.Observes && g.Holds && !Pinned(g) && Sees(g, target) && SightTo(g, target) > 0 && (g.At - target.At).Length is var distance && distance < nearest)
                (nearest, found) = (distance, g.Start.Id);
        return found ?? -SpottedFromAir(side, target).By?.Air.Id;
    }

    /// <summary>
    /// Members are anywhere in the circle the group is spread over, so each is hit as often as the circle is covered. A blast kills people
    /// and stops vehicles; a vehicle that the round itself falls on is gone.
    /// </summary>
    /// <param name="burst">Of a lobbed shell. When it kills people by its fragments, these do nothing to vehicles, and less to those who are dug in.</param>
    void Struck(Group g, Vec2d at, double lethalM, double suppressionM, double suppression, int by, string round, Pcg32Random random, AttackProfile profile = AttackProfile.Direct, GroundBurstBlueprint? burst = null)
    {
        // Nothing gets down to a worm but what is made to dig.
        if (g.Under && profile != AttackProfile.BunkerBuster)
            return;
        var rules = _rules.Strike;
        int dugIn = DugInAgainst(g, profile);
        double distance = (g.At - at).Length, exposure = dugIn == 0 && Pinned(g) ? rules.PinnedExposure : rules.DugInExposure[dugIn];
        double exposedPeople = burst == null || dugIn == 0 ? exposure : GroundBursts.LobbedExposure(burst, _rules, dugIn);
        double inReach = Covered(distance, suppressionM, g.FootprintM);
        if (inReach <= 0)
            return;
        _struckSuppression[g.Index] += suppression * inReach * g.SuppressionShare * _rules.DugInSuppression[dugIn];
        double onPeople = Covered(distance, lethalM, g.FootprintM) * exposedPeople;
        double onVehicles = Covered(distance, (burst == null ? lethalM : GroundBursts.BlastRadiusM(burst, _rules)) * rules.VehicleRadiusShare, g.FootprintM) * exposure;
        foreach (int m in g.Alive)
        {
            var piece = g.Pieces[m];
            double roll = random.NextDouble();
            if (burst?.BlastKg < piece.LeastBlastKg)
                continue;
            double direct = piece.IsPerson || lethalM <= 0 ? 0 : Covered(distance, Math.Sqrt(piece.TopM2 / Math.PI), g.FootprintM);
            var hit = piece.IsPerson ? roll < onPeople ? GroundCondition.Out : GroundCondition.NoEffect
                : roll < direct ? GroundCondition.Out | GroundCondition.Catastrophic
                : roll < direct + onVehicles ? GroundCondition.MobilityOut : GroundCondition.NoEffect;
            if (hit != GroundCondition.NoEffect)
                Hurt(g, m, hit, by, round, _struckLost);
        }
        if (profile == AttackProfile.BunkerBuster && onPeople > 0)
            g.DugIn = Math.Max(0, g.DugIn - rules.BunkerBusterCollapses);
        CountMembers(g);
    }

    /// <summary>How well what a group has dug helps against something: a bunker buster comes through some of it.</summary>
    int DugInAgainst(Group g, AttackProfile profile) => profile == AttackProfile.BunkerBuster ? Math.Max(0, g.DugInLevel - _rules.Strike.BunkerBusterLevels) : g.DugInLevel;

    /// <summary>The seeker of a missile from orbit looks for a vehicle of the enemy's near where it comes down, and brings it onto the roof.</summary>
    void OnTheRoof(StrikeLanding landing, Pcg32Random random)
    {
        var rules = _rules.Strike;
        bool IsVehicle(Group g, int m) => !g.Pieces[m].IsPerson;
        var target = _groups.Where(g => g.Side != landing.BySide && g.OnMap && !g.Under && (g.At - landing.AtM).Length <= rules.SeekerRadiusM && g.Alive.Any(m => IsVehicle(g, m))).MinBy(g => (g.At - landing.AtM).Length);
        if (_topAttack == null || target == null || random.NextDouble() >= rules.SeekerHitChance * (1 - _terrain.Cover[_terrain.CellAt(target.At)]))
            return;
        var vehicles = target.Alive.Where(m => IsVehicle(target, m)).ToList();
        int member = vehicles[random.Next(vehicles.Count)];
        var duel = DuelOf(_topAttack, target.Pieces[member]);
        _coarse |= duel.Coarse;
        var row = duel.Rows[4, 0];
        var (effect, shot) = row.DrawShot(random.NextDouble());
        string round = _topAttack.Round.UniqueID;
        Hurt(target, member, effect, -1 - landing.BySide, round, _struckLost, new HitShot(round, row.Aspect, row.Exposure, 0, shot, effect));
        CountMembers(target);
    }

    // ----- smoke -----

    /// <summary>
    /// What hangs over the field from before gets thinner, and burning vehicles add to it. In the steps of a beat as much of it is left in the end as after a whole one, and
    /// of what a vehicle adds too, though part of that has thinned out again by then.
    /// </summary>
    void Drift()
    {
        // With less than this in a cell, it is gone from there.
        const double Least = 1e-3;
        double keptInBeat = _rules.Smoke.KeptPerBeat, kept = _steps == 1 ? keptInBeat : Math.Pow(keptInBeat, _share);
        double burns = _rules.Smoke.WreckPerBeat * (_steps == 1 ? 1 : keptInBeat < 1 ? (1 - kept) / (1 - keptInBeat) : _share);
        int left = 0;
        for (int i = 0; i < _smokeIn.Count; i++)
        {
            int cell = _smokeIn[i];
            double ordinary = _smoke[cell] * kept, thermal = _thermalSmoke[cell] * kept;
            _smoke[cell] = ordinary < Least ? 0 : ordinary;
            _thermalSmoke[cell] = thermal < Least ? 0 : thermal;
            if (ordinary >= Least || thermal >= Least)
                _smokeIn[left++] = cell;
        }
        _smokeIn.RemoveRange(left, _smokeIn.Count - left);
        _smoky = _smokeIn.Count > 0 || _burning.Count > 0;
        _smokeState++;
        for (int i = _burning.Count - 1; i >= 0; i--)
        {
            var (cell, beats) = _burning[i];
            AddSmoke(_smoke, cell, burns * Math.Min(1, beats / _share));
            _burning[i] = (cell, beats - _share);
            if (beats <= _share + Tiny)
                _burning.RemoveAt(i);
        }
    }

    /// <summary>The smoke and dust of a burst.</summary>
    /// <param name="size">Cube root of its blast in kilograms of TNT.</param>
    void Smoke(Vec2d at, double size) => Smoke(at, _rules.Smoke.PerCubeRootKg * size, _rules.Smoke.RadiusMPerCubeRootKg * size);

    /// <summary>In the cell it is in, and in every one whose middle it reaches.</summary>
    /// <param name="blocksThermal">It hides heat as well.</param>
    void Smoke(Vec2d at, double amount, double radiusM, bool blocksThermal = false)
    {
        if (!_smokeHangs || amount <= 0 || _terrain.OnMap(at) != at)
            return;
        var kind = blocksThermal ? _thermalSmoke : _smoke;
        _smoky = true;
        _smokeState++;
        int own = _terrain.CellAt(at), reach = (int)(radiusM / _terrain.CellM) + 1, column = own % _terrain.Columns, row = own / _terrain.Columns;
        for (int r = Math.Max(0, row - reach); r <= Math.Min(_terrain.Rows - 1, row + reach); r++)
            for (int c = Math.Max(0, column - reach); c <= Math.Min(_terrain.Columns - 1, column + reach); c++)
            {
                int cell = r * _terrain.Columns + c;
                if (cell == own || (new Vec2d((c + 0.5) * _terrain.CellM, (r + 0.5) * _terrain.CellM) - at).Length <= radiusM)
                    AddSmoke(kind, cell, amount);
            }
    }

    void AddSmoke(double[] kind, int cell, double amount)
    {
        if (amount > 0 && _smoke[cell] <= 0 && _thermalSmoke[cell] <= 0)
            _smokeIn.Add(cell);
        kind[cell] = Math.Min(100, kind[cell] + amount);
    }

    /// <summary>All the smoke in a cell, of both kinds, 0 to 100.</summary>
    double SmokeIn(int cell) => Math.Min(100, _smoke[cell] + _thermalSmoke[cell]);

    /// <summary>
    /// All the smoke on the way between two groups, by its metres: 200 m through smoke of 50 are 10000. The kind that hides heat as well is
    /// counted apart. It is worked out once for each pair, until the smoke or somebody's place changes.
    /// </summary>
    (double Ordinary, double Thermal) SmokeBetween(Group one, Group other)
    {
        if (!_smoky)
            return (0, 0);
        // The same way along the line whoever asks, so that both find the same.
        var (from, to) = one.Index < other.Index ? (one, other) : (other, one);
        ref var known = ref _between[from.Index, to.Index];
        if (known.State != _smokeState)
        {
            var way = to.At - from.At;
            double distance = way.Length, ordinary = 0, thermal = 0;
            int steps = (int)(distance / _terrain.CellM) + 1;
            for (int i = 0; i < steps; i++)
            {
                int cell = _terrain.CellAt(from.At + way * ((i + 0.5) / steps));
                thermal += _thermalSmoke[cell];
                ordinary += Math.Min(_smoke[cell], 100 - _thermalSmoke[cell]);
            }
            known = (_smokeState, ordinary * distance / steps, thermal * distance / steps);
        }
        return (known.Ordinary, known.Thermal);
    }

    /// <summary>The smoke that a group has in its eyes when it looks at another, 0 to 100. Thermal sights see through some of the ordinary kind.</summary>
    double Haze(Group by, Group of)
    {
        var (ordinary, thermal) = SmokeBetween(by, of);
        return Math.Min(100, (ordinary * (1 - by.SmokeSeeThrough) + thermal) / _rules.Smoke.SightDepthM);
    }

    /// <summary>Whether a group can see where another stands: neither the ground nor thick smoke is in the way.</summary>
    bool Sees(Group by, Group of) => !of.Under && !by.Under && Shown(by, of) > 0 && (_rules.Smoke.BlocksSightAt <= 0 || Haze(by, of) < _rules.Smoke.BlocksSightAt);

    /// <summary>
    /// Groups that are spotted and under fire hide themselves in smoke of their own where they stand, when they have to (<see cref="WhyHide"/>),
    /// with as much as it takes and no more. All decide by the smoke there was before any of them did.
    /// </summary>
    void Hide()
    {
        if (!_smokeHangs)
            return;
        var smoked = new List<(Group Group, GroundRoundBlueprint Round, double Each, int Rounds, string Reason)>();
        foreach (var g in _groups)
        {
            if (!g.OnMap || !g.Spotted || g.QuietBeats >= 1 - Tiny || SmokeIn(_terrain.CellAt(g.At)) is var now && now > _rules.Smoke.EnoughSmoke || WhyHide(g) is not { } reason
                || g.Kinds.SelectMany(k => k.Piece.SmokeCharges.Keys).FirstOrDefault(r => g.Ammo.GetValueOrDefault(r) > 0 && _runner.Data.GroundRounds[r].Smoke > 0) is not { } id)
                continue;
            var round = _runner.Data.GroundRounds[id];
            double each = round.Smoke * g.Kinds.Where(k => k.Piece.SmokeCharges.ContainsKey(id)).Max(k => k.Piece.SelfSmokeShare);
            smoked.Add((g, round, each, Math.Min(g.Ammo[id], (int)Math.Ceiling((100 - now) / each)), reason));
        }
        foreach (var (g, round, each, rounds, reason) in smoked)
        {
            g.Ammo[round.UniqueID] -= rounds;
            _events.Add(new GroupSmoked(_beat, g.Start.Id, round.UniqueID, rounds, reason));
            Smoke(g.At, rounds * each, _rules.Smoke.ShellRadiusM, round.BlocksThermal);
        }
    }

    /// <summary>What a group under fire needs smoke of its own for, or null.</summary>
    string? WhyHide(Group g)
        => g.Action is GroupAction.Withdraw or GroupAction.Rout or GroupAction.FetchSupplies or GroupAction.FallBack ? "it is pulling back"
            : g.Brought.Any(b => b.Transport == g && b.GetsOut != "") ? "soldiers get out of it"
            : g.DugInLevel == 0 && _terrain.Cover[_terrain.CellAt(g.At)] < _rules.Smoke.OpenCover && (Pinned(g) || g.Mood == GroupMood.Shaken) ? $"it is {(Pinned(g) ? "pinned" : "shaken")} in the open" : null;

    void TellSmoke()
    {
        if (!_smoky)
            return;
        _smokeIn.Sort();
        var cells = _smokeIn.Where(c => SmokeIn(c) >= 1).ToList();
        if (cells.Count > 0)
            _events.Add(new SmokeOnField(_beat, cells, cells.Select(c => (int)SmokeIn(c)).ToList())
                { BlocksThermal = cells.Any(c => _thermalSmoke[c] >= 1) ? cells.Select(c => (int)_thermalSmoke[c]).ToList() : null });
    }

    /// <summary>The share of a circle of radius <paramref name="footprint"/> that one of radius <paramref name="r"/>, so far from its middle, covers.</summary>
    internal static double Covered(double distance, double r, double footprint)
    {
        if (r <= 0 || distance >= r + footprint)
            return 0;
        double least = Math.Min(r, footprint);
        if (distance <= Math.Abs(r - footprint))
            return least * least / (footprint * footprint);
        double angleR = 2 * Math.Acos((distance * distance + r * r - footprint * footprint) / (2 * distance * r));
        double angleF = 2 * Math.Acos((distance * distance + footprint * footprint - r * r) / (2 * distance * footprint));
        double lens = (r * r * (angleR - Math.Sin(angleR)) + footprint * footprint * (angleF - Math.Sin(angleF))) / 2;
        return lens / (Math.PI * footprint * footprint);
    }

    /// <summary>One more hit on a member, and what it counts for in the losses of the beat.</summary>
    /// <param name="gone">Nobody can save it, and it does not burn: a worm has it.</param>
    void Hurt(Group g, int member, GroundCondition effect, int by, string round, double[] lost, HitShot? shot = null, bool gone = false)
    {
        var before = g.Conditions[member];
        var after = GroundConditions.Add(before, effect);
        bool person = g.Pieces[member].IsPerson;
        double care = !gone && _cared[g.Side] && after != before && (before & GroundCondition.Out) == 0 ? CareFor(g, member) : 0;
        if (care > 0)
            after = Stabilise(after, care, person, SeedTree.Derive(SeedTree.Derive(ClashSeed, "care", g.Start.Id), "member", member), _rules.Care);
        // What was still to be saved blows up after all.
        else if ((after & GroundCondition.Catastrophic) != 0)
            after &= ~GroundCondition.Stabilised;
        g.Conditions[member] = after;
        g.Harmed |= after != before;
        if (g.Cargo.Count > 0 && after != before && (after & GroundCondition.Out) == 0)
            _damagedCraft.Add((g.Index, member));
        bool holed = (effect & GroundCondition.TankOut) != 0 && (before & GroundCondition.Out) == 0;
        _events.Add(new MemberHit(_beat, g.Start.Id, by, round, g.Pieces[member].Id, before, after)
            { Shot = shot, FuelLostKg = holed ? Leak(g, member, ClashRunner.Fuel, p => p.FuelKg) : 0, CargoFuelLostKg = holed ? Leak(g, member, ClashRunner.CargoFuel, p => p.CargoFuelKg) : 0 });
        if (GroundConditions.IsLost(after) && !GroundConditions.IsLost(before) && !person && !gone && _smokeHangs)
            _burning.Add((_terrain.CellAt(g.At), _rules.Smoke.WreckBeats));
        double loss = LossOf(before, after, _rules);
        lost[g.Index] += loss;
        g.Spared += loss * care * (person ? _rules.Care.MostMoraleSavedByMedics : _rules.Care.MostMoraleSavedByMechanics);
    }

    /// <summary>What runs out of one tank of a member: its part of what the group has, and of that as much as is in one of its tanks.</summary>
    static int Leak(Group g, int member, string what, Func<ClashRunner.Piece, double> holds)
    {
        double all = g.Alive.Append(member).Distinct().Sum(m => holds(g.Pieces[m]));
        if (all <= 0 || !g.Ammo.TryGetValue(what, out int kg))
            return 0;
        int lost = (int)(kg * holds(g.Pieces[member]) / all / Math.Max(1, g.Pieces[member].Tanks));
        g.Ammo[what] = kg - lost;
        return lost;
    }

    /// <summary>What a hit counts for in the losses of a beat: 1 for a member that is out, less for one that is only hurt or damaged.</summary>
    internal static double LossOf(GroundCondition before, GroundCondition after, GroundClashRulesBlueprint rules)
        => (after & ~before & GroundCondition.Out) != 0 ? before == GroundCondition.NoEffect ? 1 : 1 - rules.HurtLossShare
            : before == GroundCondition.NoEffect && after != before ? rules.HurtLossShare : 0;

    /// <summary>How well a member that was hit is looked after, 0 to 1: a person by medics, a vehicle by mechanics, and nobody by themselves.</summary>
    double CareFor(Group g, int member)
    {
        bool person = g.Pieces[member].IsPerson;
        double CareOf(Group of) => of.Alive.Where(m => (of != g || m != member) && GroundCare.Able(of.Pieces[m], of.Conditions[m])).Sum(m => person ? of.Pieces[m].MedicalCare : of.Pieces[m].RepairSkill);
        int Kind(Group of) => of.Alive.Count(m => of.Pieces[m].IsPerson == person);
        // Those who run look after nobody but their own.
        var others = _groups.Where(o => o != g && o.Side == g.Side && o.Holds).ToList();
        return GroundCare.InClash(CareOf(g), Kind(g), others.Sum(CareOf), Kind(g) + others.Sum(Kind), _rules.Care);
    }

    /// <summary>
    /// What becomes of a member that was hit, with so much care: some of those that would be lost are not, though they are out of the fight
    /// all the same.
    /// </summary>
    /// <param name="seed">Of a stream for this alone, so that nobody else's chances hang on it.</param>
    internal static GroundCondition Stabilise(GroundCondition after, double care, bool person, ulong seed, GroundCareRulesBlueprint rules)
        => GroundConditions.IsLost(after) && (after & GroundCondition.Catastrophic) == 0
            && new Pcg32Random(seed).NextDouble() < care * (person ? rules.MostPeopleSaved : rules.MostVehiclesSaved)
            ? after | GroundCondition.Stabilised : after;

    // ----- 2. what each group does -----

    void Decide(Group g)
    {
        g.GoTo = g.FaceTo = null;
        g.GetsOut = g.Transport != null ? WhyOut(g) : "";
        if (!g.OnMap)
            return;
        if (g.Withdrawn)
        {
            // Pinned groups cannot get away until fire on those who pin them lets them up.
            Act(g, GroupAction.Withdraw, Pinned(g) ? null : g.Goal);
            return;
        }
        if (g.Mood == GroupMood.Routing)
        {
            // Once it is out of the fire it stops, and may pull itself together.
            Act(g, GroupAction.Rout, Pinned(g) || g.QuietBeats >= _rules.RallyQuietBeats - Tiny ? null : g.HomeM);
            return;
        }
        if (g.Burrows)
        {
            Hunt(g);
            return;
        }
        if (Pinned(g))
        {
            Act(g, GroupAction.Hold, null);
            return;
        }
        if (!Loaded(g) && Refuge(g) is { } rock)
        {
            Act(g, GroupAction.SeekRock, rock);
            return;
        }
        if (g.Drill == GroupDrill.BreakOff)
        {
            Act(g, GroupAction.Withdraw, g.BreaksOffTo);
            return;
        }
        if (Loaded(g))
        {
            bool stops = g.Beached > 0 || g.Brought.Any(b => b.Transport == g && WhyOut(b) != "");
            Act(g, stops ? GroupAction.Hold : g.Leg < g.Route.Length - 1 ? GroupAction.Flank : GroupAction.Advance, stops ? null : g.Force.Plan == ClashPlan.Pursue ? Quarry(g) ?? g.Goal : g.Goal);
            return;
        }
        if (g.Task == Task.Supply)
        {
            if (g.Brought.Count > 0 && (_setup.HasObjective && (g.At - _setup.ObjectiveM).Length < _rules.Transport.PullBackM || _groups.Any(e => e.Side != g.Side && e.InFight && e.Spotted && (e.At - g.At).Length < _rules.Transport.PullBackM)))
                Act(g, GroupAction.Withdraw, g.Goal);
            else if (g.FetchesFrom is { } from)
                GoFor(g, from);
            else
                KeepBack(g);
            return;
        }
        if (g.FetchesFrom is { } truck)
        {
            GoFor(g, truck);
            return;
        }

        // The nearest enemies its side knows of, all round and in front.
        double nearest = double.PositiveInfinity, nearestAhead = double.PositiveInfinity;
        Vec2d? threat = null;
        foreach (var e in _bySide[1 - g.Side])
        {
            if (!e.InFight || !e.Spotted)
                continue;
            var way = e.At - g.At;
            double distance = way.Length;
            if (Dot(way, g.Front) >= _cosDugIn * distance)
                nearestAhead = Math.Min(nearestAhead, distance);
            if (distance < nearest)
                (nearest, threat) = (distance, e.At);
        }

        Vec2d? goTo = null;
        var action = GroupAction.DigIn;
        if (g.Brought.FirstOrDefault(b => b.Holds) is { } brought)
        {
            // It gives fire support from behind those it brought.
            var post = OnMap(g, brought.At + Towards(threat ?? _setup.ObjectiveM, brought.At) * _rules.Transport.SupportBehindM);
            if ((post - g.At).Length > 2 * _terrain.CellM && !Suppressed(g) && g.Mood == GroupMood.Steady)
                (action, goTo) = (GroupAction.Advance, post);
        }
        else if (g.Task == Task.Search)
        {
            bool pursues = g.Force.Plan == ClashPlan.Pursue;
            g.Hunts = Quarry(g);
            while (g.Leg < g.Route.Length - 1 && (g.Goal - g.At).Length < _terrain.CellM)
                g.Leg++;
            double left = Remaining(g);
            bool wait = Suppressed(g) || g.Mood == GroupMood.Shaken || (Drills(g) ? HaltsToFire(g) : (_beat + g.Index) % 2 == 1 && SeesWithin(g, _rules.ContactM))
                || !pursues && (g.Hunts is { } quarry ? AheadOfOthers(g, quarry) : left < MeanRemaining(g) - _rules.WaitForOthersM);
            goTo = wait ? null : g.Hunts ?? (left < _terrain.CellM ? null : g.Goal);
            action = goTo == null ? GroupAction.Hold : GroupAction.Advance;
        }
        else if (g.Task != Task.Hold)
        {
            double left = Remaining(g);
            bool there = g.Task is Task.Assault or Task.Flank ? HasArrived(g)
                : g.Leg == g.Route.Length - 1 && (left < 50 || g.Task == Task.Pin && SeesWithin(g, g.Looks.Observer ? _rules.IndirectFire.ObserveFromM : PinFrom(g)));
            if (!there)
            {
                bool wait = Suppressed(g) || g.Mood == GroupMood.Shaken || (Drills(g) ? HaltsToFire(g) : (_beat + g.Index) % 2 == 1 && SeesWithin(g, _rules.ContactM)) || left < MeanRemaining(g) - _rules.WaitForOthersM;
                action = wait ? GroupAction.Hold : g.Task == Task.Flank && g.Leg < g.Route.Length - 1 ? GroupAction.Flank : GroupAction.Advance;
                goTo = wait ? null : g.Goal;
            }
        }
        else if (g.LeftAt is { } left)
        {
            // A defender goes back to its post with what it fetched.
            bool wait = Suppressed(g) || g.Mood == GroupMood.Shaken;
            (action, goTo) = (wait ? GroupAction.Hold : GroupAction.Advance, wait ? null : left);
        }
        else if (!Suppressed(g) && FlankThreat(g) is { } flanker)
        {
            // It goes to meet them, as far as where it can see them and no further from its post than the reserve may.
            bool seen = Sees(g, flanker);
            g.FaceTo = seen ? flanker.At : null;
            bool near = (g.At + Towards(g.At, flanker.At) * _terrain.CellM - g.Start.PositionM).Length <= _rules.ReserveM;
            Act(g, seen || !near ? GroupAction.DigIn : GroupAction.Advance, seen || !near ? null : flanker.At);
            return;
        }
        if (goTo == null && nearest < nearestAhead && (g.DugInLevel == 0 || nearest < _rules.TurnShare * nearestAhead && !(HoldsShore(g) && Dot(threat!.Value - g.Start.PositionM, Direction(g.Start.FacingDeg)) > 0)))
            g.FaceTo = threat;
        Act(g, action, goTo);
    }

    /// <summary>
    /// It has a position on a shore where the enemy lands. The water is so near that craft beside it are far round to its side, but nobody leaves
    /// a trench over the beach for them, or turns round in it, until they are behind it.
    /// </summary>
    bool HoldsShore(Group g) => g.Task == Task.Hold && g.DugInLevel > 0 && _setup.Sides[1 - g.Side].Aboard.Count > 0;

    /// <summary>Whether a group sees an enemy, whom its side has spotted, no further away than that.</summary>
    bool SeesWithin(Group g, double distance)
    {
        foreach (var e in _bySide[1 - g.Side])
            if (e.InFight && e.Spotted && (e.At - g.At).Length <= distance && Sees(g, e))
                return true;
        return false;
    }

    /// <summary>
    /// The nearest enemy known to be coming round the side or the back of a defender's position, when this group is one of the nearer half
    /// of the defenders, whose business it is. Its position faces the way its groups did at the start.
    /// </summary>
    Group? FlankThreat(Group g)
    {
        Group? found = null;
        double nearest = _rules.ReactM;
        var front = Direction(g.Start.FacingDeg);
        bool shore = HoldsShore(g);
        foreach (var e in _bySide[1 - g.Side])
            if (e.InFight && e.Spotted && (e.At - g.At).Length is var distance && distance < nearest
                && Dot(e.At - g.Start.PositionM, front) < (shore ? 0 : CosFront * (e.At - g.Start.PositionM).Length))
                (nearest, found) = (distance, e);
        if (found == null)
            return null;
        double sum = 0;
        int count = 0;
        foreach (var o in _bySide[g.Side])
            if (o.Holds && o.Task == Task.Hold)
            {
                sum += (found.At - o.At).Length;
                count++;
            }
        return nearest <= sum / count ? found : null;
    }

    // ----- supplies -----

    /// <summary>It goes to those who have what it lacks, and stays beside them until it has it.</summary>
    void GoFor(Group g, Group truck)
    {
        double beside = _rules.ResupplyWithinM / 2;
        bool there = (truck.At - g.At).Length <= beside, behind = Dot(truck.At - g.At, Towards(_setup.ObjectiveM, g.Force.HomeM)) > 0;
        if (g.Task == Task.Supply)
            g.Action = GroupAction.Refill;
        // Beside the truck it is still about what it came for.
        else if (!there || g.Action is not (GroupAction.FetchSupplies or GroupAction.GoToSupplies))
            g.Action = behind ? GroupAction.FetchSupplies : GroupAction.GoToSupplies;
        var place = truck.At + Towards(truck.At, g.At) * beside;
        Act(g, g.Action, there ? null : g.Open[_terrain.CellAt(place)] ? place : truck.At);
    }

    /// <summary>
    /// Who goes back to a truck for ammunition, those with least left first, and who has done so. It is settled for all before anybody decides
    /// what to do. A trip goes on until the group has ammunition, runs, or no truck has any more.
    /// </summary>
    void PlanTrips()
    {
        foreach (var g in _groups)
        {
            if (!g.Holds)
                g.LeftAt = null;
            if (g.Task == Task.Supply)
            {
                // Nobody who comes for supplies finds them gone.
                g.FetchesFrom = !g.Holds || Loaded(g) || Stuck(g) || g.FetchesFrom == null && (Pinned(g) || _groups.Any(o => o.FetchesFrom == g)) ? null : RefillsFrom(g);
                if (g.FetchesFrom != null)
                    g.LeftAt ??= g.At;
                continue;
            }
            if (g.FetchesFrom is { } truck)
                g.FetchesFrom = !g.Holds || AmmoLeft(g) >= _rules.ResupplyBelow ? null : HandsOutTo(truck, g) ? truck : TruckFor(g);
            // One who attacks goes on from there, and one whose post the enemy has taken stays before him.
            if (g.FetchesFrom == null && g.LeftAt is { } left && (g.Blocked || (g.At - left).Length < _terrain.CellM
                || g.Task == Task.Search || g.Task != Task.Hold && Dot(g.At - left, Towards(_setup.ObjectiveM, g.Force.HomeM)) < 4 * _terrain.CellM))
                g.LeftAt = null;
        }
        for (int side = 0; side < 2; side++)
        {
            var fighting = _groups.Where(g => g.Side == side && g.Holds && g.Guns.Count > 0 && g.Task != Task.Supply).ToList();
            int room = Math.Max(1, (int)(fighting.Count * _rules.Supply.MostAwayShare)) - fighting.Count(g => g.FetchesFrom != null);
            if (room <= 0)
                continue;
            foreach (var g in fighting.Where(g => g.FetchesFrom == null && !g.IsBoat && !Pinned(g) && !Loaded(g) && !Stuck(g)).Select(g => (Group: g, Left: AmmoLeft(g)))
                .Where(g => g.Left < _rules.ResupplyBelow && !CanGive(g.Group, g.Group)).OrderBy(g => g.Left).ThenBy(g => g.Group.Index).Select(g => g.Group))
                if (room > 0 && TruckFor(g) is { } truck)
                {
                    g.FetchesFrom = truck;
                    g.LeftAt ??= g.At;
                    room--;
                }
        }
    }

    /// <summary>What support vehicles hold when full, of the supplies or the fuel for others.</summary>
    static double LoadOf(Group g, string what)
    {
        double load = 0;
        foreach (int m in g.Alive)
            if (g.Pieces[m].Supports)
                load += what == ClashRunner.Supplies ? g.Pieces[m].SuppliesKg : g.Pieces[m].CargoFuelKg;
        return load;
    }

    /// <summary>
    /// Who refills a support group that runs low: the nearest one of the next level up that has enough of the same, or of the level after that when nobody there has, and so on up to the
    /// army. Null when it has enough or nobody can.
    /// </summary>
    Group? RefillsFrom(Group g)
    {
        foreach (string what in new[] { ClashRunner.CargoFuel, ClashRunner.Supplies })
        {
            // Not for less than what gets it over that: it would go from one to the next.
            double lacks = _rules.ResupplyBelow * LoadOf(g, what) - g.Ammo.GetValueOrDefault(what);
            if (lacks <= 0)
                continue;
            bool Gives(Group o) => o != g && o.Side == g.Side && o.Force == g.Force && o.Task == Task.Supply && o.SupportOf == null && o.Holds && !Pinned(o) && !Loaded(o) && o.FetchesFrom == null
                && LoadOf(o, what) > 0 && o.Ammo.GetValueOrDefault(what) >= Math.Max(1, lacks);
            // Once under way it stays with the one it chose.
            if (g.FetchesFrom is { } chosen && Gives(chosen))
                return chosen;
            for (string? at = g.SupportOf != null ? g.Supports : SupportTrucks.Above(g.Supports); at != null; at = SupportTrucks.Above(at))
            {
                Group? found = null;
                double nearest = double.PositiveInfinity;
                foreach (var o in _groups)
                    if (o.Supports == at && Gives(o) && (o.At - g.At).Length is var distance && distance < nearest && CanGetTo(g, o))
                        (nearest, found) = (distance, o);
                if (found != null)
                    return found;
            }
        }
        return null;
    }

    /// <summary>Support vehicles that have come to others for it are refilled with all that they lack, as far as those have it.</summary>
    void Refill(Group g)
    {
        if (g.Task != Task.Supply || g.FetchesFrom is not { } from || !g.Holds || !from.Holds || Pinned(from) || (from.At - g.At).Length > _rules.ResupplyWithinM)
            return;
        foreach (string what in new[] { ClashRunner.CargoFuel, ClashRunner.Supplies })
        {
            int kg = Math.Min(from.Ammo.GetValueOrDefault(what), (int)LoadOf(g, what) - g.Ammo.GetValueOrDefault(what));
            if (kg <= 0)
                continue;
            from.Ammo[what] -= kg;
            g.Ammo[what] = g.Ammo.GetValueOrDefault(what) + kg;
            _events.Add(new GroupRefilled(_beat, g.Start.Id, from.Start.Id, what, kg));
        }
    }

    /// <summary>No enemy is in the way to it.</summary>
    bool CanGetTo(Group g, Group to)
    {
        foreach (var e in _bySide[1 - g.Side])
            if (e.Holds && e.Spotted && InTheWayTo(e, g.At, to.At))
                return false;
        return true;
    }

    /// <summary>The support vehicles of the group itself, or else the nearest truck, that has something for it and that it can get to without going nearly into the arms of an enemy, or null.</summary>
    Group? TruckFor(Group g)
    {
        if (g.Support is { } own && HandsOutTo(own, g) && CanGetTo(g, own))
            return own;
        Group? found = null;
        double nearest = double.PositiveInfinity;
        foreach (var truck in _groups)
            if (truck.Side == g.Side && (truck.At - g.At).Length is var distance && distance < nearest && HandsOutTo(truck, g) && CanGetTo(g, truck))
                (nearest, found) = (distance, truck);
        return found;
    }

    /// <summary>The way leads within contact of an enemy, and to less than half as far from him as where it begins.</summary>
    bool InTheWayTo(Group enemy, Vec2d from, Vec2d to)
    {
        var way = to - from;
        double share = way.Length < 1 ? 0 : Math.Clamp(Dot(enemy.At - from, way) / Dot(way, way), 0, 1);
        return (from + way * share - enemy.At).Length < Math.Min(_rules.ContactM, (from - enemy.At).Length / 2);
    }

    bool HandsOutTo(Group truck, Group g) => truck.Task == Task.Supply && truck.Holds && !Pinned(truck) && !Loaded(truck) && truck.FetchesFrom == null && CanGive(truck, g);

    /// <summary>It has supplies enough for at least one round that the other has room for.</summary>
    bool CanGive(Group from, Group to)
    {
        int supplies = from.Ammo.GetValueOrDefault(ClashRunner.Supplies);
        if (supplies > 0)
            foreach (var piece in to.Guns)
                foreach (string round in piece.Magazine.Keys)
                    if (to.Ammo.GetValueOrDefault(round) < Room(to, round) && _runner.Data.GroundRounds[round].CartridgeKg <= supplies)
                        return true;
        return false;
    }

    /// <summary>
    /// What a group has left of all its rounds together, by their weight, as a share of what it can carry: of the design in it that has least. A tank
    /// that is only out of one kind of shell still has others. Endless without a gun.
    /// </summary>
    double AmmoLeft(Group g)
    {
        double least = double.PositiveInfinity;
        foreach (var piece in g.Guns)
        {
            double left = 0, full = 0;
            foreach (var (round, rounds) in piece.Magazine)
            {
                double weight = rounds * Math.Max(1e-3, _runner.Data.GroundRounds[round].CartridgeKg);
                full += weight;
                left += weight * g.Ammo.GetValueOrDefault(round) / Room(g, round);
            }
            if (full > 0)
                least = Math.Min(least, left / full);
        }
        return least;
    }

    /// <summary>What a group has left for all its guns together, by weight, as a share of what it can carry. 1 without a gun. One launcher that is empty leaves the rifles of the others.</summary>
    double AllAmmoLeft(Group g)
    {
        double left = 0, full = 0;
        foreach (string round in g.Guns.SelectMany(p => p.Magazine.Keys).Distinct())
        {
            double kg = Math.Max(1e-3, _runner.Data.GroundRounds[round].CartridgeKg);
            full += kg * Room(g, round);
            left += kg * g.Ammo.GetValueOrDefault(round);
        }
        return full > 0 ? left / full : 1;
    }

    /// <summary>
    /// A group without guns stays behind the line of the formation that it supports and out of the enemy's reach, the further the more levels up it is; the support vehicles of a fighting
    /// group stay behind that one. It goes back when the line does, when an enemy comes near
    /// enough to hit it and when it is fired on. With supplies it also follows a line that goes on, but never past its place behind it. Whoever
    /// needs supplies comes to it.
    /// </summary>
    void KeepBack(Group g)
    {
        var rules = _rules.Supply;
        var back = Towards(_setup.ObjectiveM, g.Force.HomeM);
        double Depth(Vec2d at) => Dot(at - _setup.ObjectiveM, back);
        double here = Depth(g.At), home = Math.Max(here, Depth(g.Force.HomeM));

        // Those away for ammunition, on their way back from it, shaken or broken down are no line, and neither are guns that fire from the rear.
        double Line(string of)
        {
            double line = double.NegativeInfinity;
            foreach (var o in _groups)
                if (o.Side == g.Side && o.Force == g.Force && o.Holds && o.Mood == GroupMood.Steady && o.FetchesFrom == null && o.LeftAt == null && !Stuck(o)
                    && (Loaded(o) || o.Guns.Count > 0 && o.Task is not (Task.Artillery or Task.Supply) && !o.Looks.IsAntiAir) && SupportTrucks.IsIn(o.Start.Formation ?? "", of))
                    line = Math.Max(line, Depth(o.At));
            return line;
        }
        // Its own group, as long as that is there to be followed; it comes back to where it went for ammunition from.
        var lead = g.SupportOf?.Transport ?? g.SupportOf;
        if (lead is not { Holds: true })
            lead = null;
        double front = lead != null ? Depth(g.SupportOf!.LeftAt ?? lead.At) : Line(g.Supports);
        if (double.IsNegativeInfinity(front))
            front = Line("");
        double post = double.IsNegativeInfinity(front) ? here : front + SupportTrucks.BehindM(g.Level, rules);
        // Until an attacker has the objective, there may be somebody on it.
        if (_setup.HasObjective && g.Force.Plan != ClashPlan.Hold && _objectiveBeat[g.Side] == null)
            post = Math.Max(post, _rules.ContactM + MarginM(g));
        post = Math.Min(post, home);

        bool shotAt = g.QuietBeats < 1 - Tiny;
        double clear = Clearance(g, g.At);
        // Back from being refilled it goes all the way to its place again, and those of a group do not let that get far ahead.
        if (here <= post + _terrain.CellM)
            g.LeftAt = null;
        double behind = g.LeftAt != null ? 2 * _terrain.CellM : g.Level == 0 ? rules.BehindGroupM : rules.MoveUpM;
        var aside = new Vec2d(-back.Y, back.X);
        bool astray = lead != null && Math.Abs(Dot(lead.At - g.At, aside)) > rules.MoveUpM;
        if (Stuck(g))
        {
            Act(g, Neediest(g) == null ? GroupAction.HoldBack : GroupAction.Resupply, null);
            return;
        }
        if (shotAt || clear <= 0 || here < post - 2 * _terrain.CellM)
        {
            var (to, there) = RearPlace(g, g.At, back, Math.Min(home, Math.Max(post, here + (shotAt ? rules.FallBackM : clear <= 0 ? 4 * _terrain.CellM : 0))), home);
            if ((to - g.At).Length >= _terrain.CellM && (there > 0 || there > clear + _terrain.CellM))
            {
                g.FellBackAt = _beat;
                g.LeftAt = null;
                Act(g, GroupAction.FallBack, to);
                return;
            }
        }
        else if ((here > post + behind || astray) && Math.Min(g.QuietBeats, _beat - g.FellBackAt) >= rules.MoveUpQuietBeats - Tiny && (g.Ammo.GetValueOrDefault(ClashRunner.Supplies) > 0 || g.Ammo.GetValueOrDefault(ClashRunner.CargoFuel) > 0) && !_groups.Any(o => o.FetchesFrom == g))
        {
            var (to, there) = RearPlace(g, astray ? lead!.At : g.At, back, post, Math.Max(post, here));
            if (there > 0 && (astray ? (to - g.At).Length >= rules.MoveUpM / 2 : Depth(to) <= here - behind / 2))
            {
                Act(g, GroupAction.MoveUp, to);
                return;
            }
        }
        Act(g, Neediest(g) == null ? GroupAction.HoldBack : GroupAction.Resupply, null);
    }

    /// <summary>
    /// The first place from one depth behind the objective back to another that no known enemy can hit, straight back or somewhat to a side; or, when there
    /// is none, the one that is least within their reach. With it, how far it is out of their reach.
    /// </summary>
    /// <param name="abreast">Whose place across the field it looks behind.</param>
    (Vec2d At, double Clear) RearPlace(Group g, Vec2d abreast, Vec2d back, double from, double to)
    {
        var aside = new Vec2d(-back.Y, back.X);
        double own = Dot(abreast - _setup.ObjectiveM, aside), step = 4 * _terrain.CellM;
        var best = (At: g.At, Clear: double.NegativeInfinity);
        for (double depth = from; ; depth = Math.Min(depth + step, to))
        {
            for (int i = 0; i < 5; i++)
            {
                var at = _terrain.OnMap(_setup.ObjectiveM + back * depth + aside * (own + step * ((i + 1) / 2) * (i % 2 == 0 ? 1 : -1)));
                // At the edge of the map, a place to the side can be one further forward.
                if (Dot(at - _setup.ObjectiveM, back) < from - 1 || !g.Open[_terrain.CellAt(at)])
                    continue;
                double clear = Clearance(g, at);
                if (clear > 0)
                    return (at, clear);
                if (clear > best.Clear)
                    best = (at, clear);
            }
            if (depth >= to)
                return best;
        }
    }

    /// <summary>
    /// How far a group would be out of the reach of the nearest known enemy at a place, less than 0 within it. That is the range of guns aimed straight and
    /// a margin; one who could not see it there counts only within contact, and so does everybody for armoured support vehicles.
    /// </summary>
    double Clearance(Group g, Vec2d at)
    {
        double least = double.PositiveInfinity, margin = MarginM(g);
        foreach (var e in _bySide[1 - g.Side])
        {
            if (!e.Holds || !e.Spotted)
                continue;
            double reach = g.Armoured ? Math.Min(e.ReachM, _rules.ContactM) : e.ReachM;
            if (reach <= 0)
                continue;
            double distance = (e.At - at).Length, near = Math.Min(reach, _rules.ContactM);
            reach += margin;
            if (distance - reach >= least)
                continue;
            if (distance < reach && distance >= near && _terrain.Shown(at, g.Looks.TallM, e.At, e.Looks.TallM).OfA <= 0)
                reach = near;
            least = Math.Min(least, distance - reach);
        }
        return least;
    }

    /// <summary>How far beyond the enemy's reach a group without a part in the fight stays: none for armoured support vehicles, and more for each level.</summary>
    double MarginM(Group g) => (g.Armoured ? 0 : _rules.Supply.ReachMarginM) + Math.Max(0, g.Level - 1) * _rules.Supply.LevelM;

    void Act(Group g, GroupAction action, Vec2d? goTo)
    {
        g.GoTo = goTo;
        // Nobody digs in on the water.
        g.Action = action == GroupAction.DigIn && _terrain.Afloat(g.At, g.IsBoat) ? GroupAction.Hold : action;
    }

    static double Remaining(Group g)
    {
        double left = (g.Goal - g.At).Length;
        for (int leg = g.Leg + 1; leg < g.Route.Length; leg++)
            left += (g.Route[leg] - g.Route[leg - 1]).Length;
        return left;
    }

    /// <summary>
    /// How far the others with the same task still have to go. Those who cannot go on, pinned, broken down or stopped before an enemy, are left
    /// out: whoever waited for them would wait for ever. So are those who went for ammunition.
    /// </summary>
    double MeanRemaining(Group g)
    {
        double sum = 0;
        int count = 0;
        foreach (var o in _bySide[g.Side])
            if (o != g && o.Force == g.Force && o.Task == g.Task && o.IsBoat == g.IsBoat && o.InFight && o.FetchesFrom == null && o.LeftAt == null && o.Mood == GroupMood.Steady && !Pinned(o) && !Stuck(o) && !o.Blocked)
            {
                sum += Remaining(o);
                count++;
            }
        return count == 0 ? 0 : sum / count;
    }

    /// <summary>The group beside a truck that has the least left of one of its rounds, if that is little enough and the truck has something for it.</summary>
    Group? Neediest(Group truck)
    {
        if (truck.Ammo.GetValueOrDefault(ClashRunner.Supplies) <= 0)
            return null;
        Group? found = null;
        double least = _rules.ResupplyBelow;
        foreach (var g in _groups)
            if (g.Side == truck.Side && g.Holds && (g.At - truck.At).Length <= _rules.ResupplyWithinM && Least(g) is var share && share < least && CanGive(truck, g))
                (found, least) = (g, share);
        return found;
    }

    /// <summary>What a group has left of the round it has least of, as a share of what it can carry. Endless without a gun.</summary>
    static double Least(Group g)
    {
        double least = double.PositiveInfinity;
        foreach (var piece in g.Guns)
            foreach (string round in piece.Magazine.Keys)
                least = Math.Min(least, (double)g.Ammo.GetValueOrDefault(round) / Room(g, round));
        return least;
    }

    /// <summary>Rounds of a kind that the living members can carry.</summary>
    static int Room(Group g, string round)
    {
        if (g.Room.TryGetValue(round, out int room))
            return room;
        foreach (int m in g.Alive)
            room += g.Pieces[m].Magazine.GetValueOrDefault(round);
        return g.Room[round] = room;
    }

    // ----- 3. spotting -----

    /// <summary>From how far plain eyes find a group as it is now, when nothing is in the way.</summary>
    double SpottedFromM(Group g) => _rules.SpotRangeM * g.Visibility * (g.Moved ? 1 : _rules.StillSpotShare)
        * (g.Fired ? GroundFireReveal.SpotShare(g.FireSeen, _rules) : 1) * (1 - _terrain.Cover[_terrain.CellAt(g.At)]);

    static int CrewHurt(Group g, int member) => (g.Conditions[member] & GroundCondition.CrewHurt) != 0 ? 1 : 0;

    /// <summary>
    /// How far a group spots towards another, against plain eyes, by the member that sees best there; 0 when none looks that way. A vehicle on the
    /// move looks only ahead unless it has a commander.
    /// </summary>
    double SightTo(Group g, Group to)
    {
        if (!g.Crewed)
            return g.Sight;
        double best = 0;
        var way = to.At - g.At;
        foreach (int m in g.Alive)
        {
            var piece = g.Pieces[m];
            double sight = piece.Sight;
            if (piece.CrewWork.Crew > 0)
            {
                int hurt = CrewHurt(g, m);
                // While part of them move, the others look all round.
                if (g.Moved && g.Moving >= 1 && piece.CrewWork.MovingArcDeg(hurt, _runner.Crew) is < 360 and var arc && Dot(way, g.Facing) < Math.Cos(arc / 2 * Math.PI / 180) * way.Length)
                    continue;
                sight = piece.CrewWork.Sight(sight, hurt, _runner.Crew);
            }
            best = Math.Max(best, sight);
        }
        return best;
    }

    void Spot()
    {
        for (int i = 0; i < _groups.Length; i++)
        {
            var g = InTurn(i);
            double roll = g.Random.NextDouble();
            if (!g.OnMap || g.Under)
                continue;
            double range = SpottedFromM(g);
            // The least chance for the beat that is enough for this roll.
            double wanted = (_steps == 1 ? roll : 1 - Math.Pow(1 - roll, _steps)) - Tiny;
            // One that is spotted stays so as long as anybody sees it, whoever that is.
            bool inSight = g.Spotted && g.SeenBy is { OnMap: true } last && Shown(last, g) > 0 && SightTo(last, g) > 0 && Sees(last, g);
            double chance = 0;
            g.BehindSmoke = false;
            foreach (var e in _bySide[1 - g.Side])
            {
                if (g.Spotted && inSight)
                    break;
                if (e.Under)
                    continue;
                // Nobody finds it from so far away that not even the best of eyes would with this roll.
                if (!e.OnMap || !g.Spotted && 1 - (e.At - g.At).Length / (range * (e.Sight * Math.Max(1, _runner.Crew.CommanderSightShare))) is var most && (most <= 0 || most < wanted))
                    continue;
                if (Shown(e, g) <= 0 || SightTo(e, g) is not (> 0 and var sight))
                    continue;
                if (!Sees(e, g))
                {
                    g.BehindSmoke = true;
                    continue;
                }
                inSight = true;
                g.SeenBy = e;
                double clear = GroundBeams.Share(_rules.Smoke.SightShare, Haze(e, g));
                if (clear > 0)
                    chance = Math.Max(chance, 1 - (e.At - g.At).Length / (range * sight * clear));
            }
            var (air, airChance) = SpottedFromAir(1 - g.Side, g);
            (chance, airChance) = (InStep(chance), InStep(airChance));
            bool seen = (inSight || air != null) && (g.Spotted || roll < Math.Max(chance, airChance));
            g.FoundBy = seen && !g.Spotted && roll >= chance ? air?.Air.Id : null;
            g.SpottedChanged = seen != g.Spotted;
            g.Spotted = seen;
        }
        foreach (var g in _groups)
        {
            if (g.SpottedChanged)
                _events.Add(new GroupSpotted(_beat, g.Start.Id, g.Spotted) { BySmoke = !g.Spotted && g.BehindSmoke, ByAirId = g.FoundBy });
            g.SpottedChanged = false;
            if (g.Spotted)
                // One that they saw go, or fall, is looked for no more.
                g.SeenAt = g.OnMap ? g.At : null;
            else if (g.SeenAt is { } last)
                foreach (var e in _bySide[1 - g.Side])
                    if (e.OnMap && (e.At - last).Length <= 2 * _terrain.CellM)
                        g.SeenAt = null;
        }
    }

    // ----- 4. movement -----

    /// <summary>
    /// Everyone moves at once, a cell's length at a time, so that two groups that meet on the way stop there and do not walk through each
    /// other.
    /// </summary>
    void Move()
    {
        var before = _groups.Select(g => g.At).ToArray();
        for (int i = 0; i < _groups.Length; i++)
        {
            var g = InTurn(i);
            g.Moved = g.Blocked = g.Wary = false;
            double haste = g.OnMap && g.GoTo != null ? Haste(g) : 1;
            g.Hurries = haste > 1;
            g.Dash = g.OnMap && g.GoTo != null ? DashOf(g) : null;
            g.Progress = Progress(g);
            (g.Moving, g.WentMs) = (1, 0);
            g.Way = g.Burrows ? new List<WayPoint> { new((double)_step / _steps, g.At) } : null;
            bool rests = false;
            if (g.Dash is { Share: < 1 } dash && ByTurns(g) && !g.Hurries)
            {
                rests = (g.Turn += dash.Share) < 1 - Tiny;
                if (!rests)
                    g.Turn--;
            }
            g.PaceMs = g.OnMap && !rests && g.GoTo is { } goal ? SpeedOf(g, Next(g, goal), haste) : 0;
            g.ToGoM = g.PaceMs * _stepS;
            if (g.OnMap && g.FaceTo is { } threat)
            {
                // What was dug faces the old way.
                g.Facing = Towards(g.At, threat);
                g.DugIn = 0;
            }
        }
        while (_groups.Any(g => g.ToGoM > 0))
        {
            for (int i = 0; i < _groups.Length; i++)
            {
                var g = InTurn(i);
                if (g.Hurries && g.ToGoM > 0)
                {
                    // It goes far in a step: the ground and the enemies are those where it is by now, for the time that it has left.
                    double was = g.PaceMs;
                    g.PaceMs = SpeedOf(g, Next(g, g.GoTo!.Value), Haste(g));
                    g.ToGoM *= g.PaceMs / was;
                }
                g.FaceTo = g.ToGoM > 0 ? InTheWay(g) : null;
            }
            for (int i = 0; i < _groups.Length; i++)
                Step(InTurn(i));
        }
        foreach (var g in _groups)
        {
            g.WentMs /= _stepS;
            g.Trail.Add((g.At - before[g.Index], _stepS));
            for (; g.Trail.Count > 1; g.Trail.RemoveAt(0))
            {
                double since = 0;
                for (int i = 1; i < g.Trail.Count; i++)
                    since += g.Trail[i].S;
                if (since < _beatS - Tiny)
                    break;
            }
        }
    }

    /// <summary>It cannot move: nobody in it can, an engine in it has no air, or it is out of fuel.</summary>
    static bool Stuck(Group g)
    {
        if (g.SpeedMs <= 0 || g.Ammo.TryGetValue(ClashRunner.Fuel, out int fuel) && fuel <= 0)
            return true;
        // Asked for every pair of groups, so without a lambda.
        foreach (int m in g.Alive)
            if ((g.Conditions[m] & GroundCondition.MobilityOut) == 0)
                return false;
        return true;
    }

    /// <summary>
    /// Where a group heads now to get to its goal: straight there, or to the next point of the way round water. A way that was found is kept
    /// until the goal can be reached straight or has moved by more than two cells.
    /// </summary>
    Vec2d Next(Group g, Vec2d goal)
    {
        if (g.AllOpen || _terrain.Clear(g.At, goal, g.Open))
        {
            g.Around.Clear();
            return goal;
        }
        while (g.Around.Count > 0 && (g.Around.Peek() - g.At).Length < 1)
            g.Around.Dequeue();
        if (g.Around.Count == 0 || (goal - g.AroundTo).Length > 2 * _terrain.CellM || !_terrain.Clear(g.At, g.Around.Peek(), g.Open))
        {
            g.Around.Clear();
            g.AroundTo = goal;
            var kinds = g.Kinds;
            var shares = new double[kinds.Count][];
            for (int k = 0; k < shares.Length; k++)
                if (!_levelShares.TryGetValue(kinds[k].Piece, out shares[k]!))
                    _levelShares[kinds[k].Piece] = shares[k] = new double[_terrain.Ground.Length];
            double Slow(int cell)
            {
                double least = double.PositiveInfinity;
                for (int k = 0; k < shares.Length; k++)
                {
                    // The ground stays as it is through a clash.
                    double share = shares[k][cell];
                    if (share == 0)
                        shares[k][cell] = share = GroundGoing.ShareAt(kinds[k].Piece, _terrain, cell, 0, _rules);
                    least = Math.Min(least, share);
                }
                return 1 / Math.Max(0.05, least);
            }
            foreach (var point in GroundPaths.Around(_terrain, g.At, goal, g.Open, Slow, _search ??= new GroundPaths.Search()))
                g.Around.Enqueue(point);
        }
        // Without a way it stays where it is.
        return g.Around.Count > 0 ? g.Around.Peek() : g.At;
    }

    /// <summary>
    /// The pace of the member that is slowest on this very ground and slope: a truck, as fast as the tanks beside it on a plain, holds them
    /// back on sand. One that can no longer move by itself still counts with what it goes on, because the others take it along.
    /// </summary>
    /// <param name="haste">Times the pace of an advance (<see cref="Haste"/>).</param>
    double SpeedOf(Group g, Vec2d goal, double haste)
    {
        int cell = _terrain.CellAt(g.At);
        double climb = (_terrain.HeightM[_terrain.CellAt(g.At + Towards(g.At, goal) * _terrain.CellM)] - _terrain.HeightM[cell]) / _terrain.CellM;
        // Nobody left in it: it stays where it fell (with none alive the share below would be 0 / 0).
        if (g.Alive.Count == 0)
            return 0;
        int stuck = g.Alive.Count(m => (g.Conditions[m] & GroundCondition.MobilityOut) != 0);
        // One that has lost some of its tracks goes at three quarters of its pace, and the others with it.
        bool limps = g.Alive.Any(m => (g.Conditions[m] & (GroundCondition.MobilityOut | GroundCondition.TrackOut)) == GroundCondition.TrackOut);
        g.Moving = haste > 1 || g.Dash == null || ByTurns(g) ? 1 : g.Dash.Share;
        double slowest = Stuck(g) ? 0 : double.PositiveInfinity;
        foreach (var (piece, _) in g.Kinds)
        {
            double share = GroundGoing.ShareAt(piece, _terrain, cell, climb, _rules);
            double pace = share * (piece.OnWater && _terrain.Ground[cell] == Api.Surfaces.SurfaceKind.Ocean ? piece.SpeedMs
                : haste <= 1 && g.Dash != null ? ClashRunner.AdvanceMs(piece.DashMs, piece.IsPerson, g.Moving, g.Dash, _rules, g.Progress) : piece.PaceMs(haste));
            if (pace < slowest)
                (slowest, g.GroundShare) = (pace, share);
        }
        if (g.Burrows && !g.Under)
            slowest *= _rules.Burrow.SurfacePace;
        return slowest * (limps ? 0.75 : 1) * (1 - 0.5 * stuck / g.Alive.Count) * (Suppressed(g) ? _rules.SuppressedMoveShare : 1);
    }

    /// <summary>
    /// How a group crosses the ground now, by how likely it is to be shot at, or null when it does not go in dashes: with a vessel or a gun that is pushed in it, and on water. Those who
    /// leave go all at once.
    /// </summary>
    GroundDashShareBlueprint? DashOf(Group g)
    {
        if (_rules.Dash is not { } rules || g.Burrows || g.Kinds.Any(k => k.Piece.DashMs <= 0 || k.Piece.OnWater && _terrain.Ground[_terrain.CellAt(g.At)] == Api.Surfaces.SurfaceKind.Ocean))
            return null;
        if (g.Hurries || g.Withdrawn || g.Action is GroupAction.Rout or GroupAction.Withdraw)
            return rules.Unlikely;
        if (HasTheUpperHand(g))
            return rules.Possible;
        if (g.QuietBeats < 1 - Tiny)
            return rules.UnderFire;
        if (g.Spotted || g.Force.Plan == ClashPlan.Sweep || g.Force.Plan is ClashPlan.Frontal or ClashPlan.PinAndFlank && (g.At - _setup.ObjectiveM).Length <= rules.PossibleWithinM)
            return rules.Possible;
        foreach (var e in _bySide[1 - g.Side])
            if (e.InFight && e.Spotted && (e.At - g.At).Length <= rules.PossibleWithinM)
                return rules.Possible;
        return rules.Unlikely;
    }

    /// <summary>One that is alone has nobody who covers it: it moves in one step and halts in another. In a whole beat it does both, as a group would.</summary>
    bool ByTurns(Group g) => _steps > 1 && g.Alive.Count == 1;

    /// <summary>How fast a member of a group goes in a dash on the ground there, and the share of its members of that kind who are in one at a moment of this step.</summary>
    static (double Ms, double Share) Dashing(Group g, ClashRunner.Piece piece)
        => piece.DashMs * g.GroundShare is > 0 and var ms ? (ms, Math.Min(1, g.WentMs / ms)) : (0, 0);

    /// <summary>What a group fires in this step, on what it would from a halt, as far as movement goes.</summary>
    double FireMoving(Group g) => !g.Moved ? 1 : 1 - g.Moving + g.Moving * (g.Dash == null ? _rules.MovingFireShare : _rules.Dash!.MovingFireShare);

    /// <summary>The share of that which those fire who are halted and cover the others.</summary>
    double FireFromAHalt(Group g) => !g.Moved ? 1 : g.Moving >= 1 ? 0 : (1 - g.Moving) / FireMoving(g);

    /// <summary>
    /// How many times the pace of an advance the vehicles of a group make now, by what it is doing (<see cref="GroundHasteRulesBlueprint"/>). Near an enemy it goes
    /// slowly, and stays slow for the rest of the step: nobody dashes past him while he cannot fire.
    /// </summary>
    double Haste(Group g)
    {
        var rules = _rules.Haste;
        bool leaves = g.Withdrawn || g.Action is GroupAction.Rout or GroupAction.Withdraw;
        bool fetches = g.FetchesFrom != null || g.LeftAt != null || g.Task == Task.Supply && g.Action is GroupAction.FallBack or GroupAction.MoveUp;
        bool flanks = g.Action == GroupAction.Flank && g.Leg < g.Route.Length - 1 || g.Task == Task.Artillery;
        bool pursues = g.Force.Plan == ClashPlan.Pursue && g.Action == GroupAction.Advance;
        double pace = leaves ? rules.WithdrawPace : fetches ? rules.SupplyPace : flanks || pursues ? rules.FlankPace : 1;
        // Soldiers, vessels and guns that are pushed go at one pace, and so does whoever is in a group with them.
        if (pace <= 1 || g.Wary || g.Burrows || g.Kinds.Any(k => k.Piece.DriveMs <= 0))
            return 1;
        bool allRound = !leaves && !fetches;
        // An enemy who runs sees those behind him, and does not fire.
        g.Wary = allRound && !pursues && g.Spotted;
        var ahead = Towards(g.At, Next(g, g.GoTo!.Value));
        foreach (var e in _groups)
            if (!g.Wary && e.Side != g.Side && e.Holds && !e.Under && (e.At - g.At).Length < rules.WaryWithinM && (allRound || Dot(e.At - g.At, ahead) > 0))
                g.Wary = e.Spotted || _terrain.Shown(g.At, g.Looks.TallM, e.At, e.Looks.TallM).OfB > 0;
        return g.Wary ? 1 : pace;
    }

    /// <summary>Where an enemy stands who is close, in sight and not pinned: nobody attacking walks nearer to one.</summary>
    Vec2d? InTheWay(Group g)
    {
        // Those who fetch ammunition or break off go away from him, and landing craft go in whoever is at the beach.
        if (!g.Holds || g.Burrows || g.FetchesFrom != null || g.Drill == GroupDrill.BreakOff || g.Cargo.Count > 0 && Loaded(g) || g.Task == Task.Supply && !Loaded(g))
            return null;
        double nearest = _rules.StandOffM;
        Vec2d? found = null;
        foreach (var e in _bySide[1 - g.Side])
            if (e.Holds && !e.Under && !Pinned(e) && (e.At - g.At).Length is var distance && distance < nearest
                && _terrain.Shown(g.At, g.Looks.TallM, e.At, e.Looks.TallM).OfB > 0)
                (nearest, found) = (distance, e.At);
        return found;
    }

    void Step(Group g)
    {
        if (g.ToGoM <= 0)
            return;
        if (g.FaceTo is { } enemy)
        {
            g.Facing = Towards(g.At, enemy);
            g.Blocked = true;
            g.ToGoM = 0;
            return;
        }
        var goal = Next(g, g.GoTo!.Value);
        double left = (goal - g.At).Length, step = Math.Min(Math.Min(g.ToGoM, _terrain.CellM), left);
        var to = _terrain.OnMap(g.At + Towards(g.At, goal) * step);
        if (step <= 0 || !g.Open[_terrain.CellAt(to)])
        {
            g.ToGoM = 0;
            return;
        }
        var was = g.Facing;
        (g.Facing, g.At, g.Moved, g.DugIn) = (Towards(g.At, goal), to, true, 0);
        g.WentMs += step;
        if (g.Way != null)
        {
            if (g.Way.Count > 1 && Dot(was, g.Facing) > 1 - 1e-9)
                g.Way.RemoveAt(g.Way.Count - 1);
            g.Way.Add(new WayPoint((_step + Math.Min(1, g.WentMs / (g.PaceMs * _stepS))) / _steps, to));
        }
        g.ToGoM = step < left || g.Around.Count > 1 ? g.ToGoM - step : 0;
        // One that has turned to an enemy goes on to him, also when it crosses its way.
        bool hunts = g.Task == Task.Search && !g.Withdrawn && g.GoTo != g.Goal;
        if (g.Action != GroupAction.Rout && !hunts && g.Leg < g.Route.Length - 1 && (g.Goal - to).Length < _terrain.CellM)
            g.GoTo = g.Route[++g.Leg];
    }

    /// <summary>
    /// A truck hands over what it has to whoever needs it most beside it. A group with guns that has supplies looks after itself first, and then
    /// after whoever is beside it. Each serves one group in a beat. Nobody goes to others with supplies: those who are short come for them (<see cref="PlanTrips"/>).
    /// </summary>
    void Resupply(Group truck)
    {
        if (!truck.Holds || truck.Task == Task.Supply && (Pinned(truck) || Loaded(truck)))
            return;
        if (truck.RefuelledAt < _beat)
            Refuel(truck);
        if (truck.GaveAt == _beat)
            return;
        var needy = Least(truck) < _rules.ResupplyBelow && CanGive(truck, truck) ? truck : Neediest(truck);
        if (needy == null)
            return;
        foreach (var shell in needy.Guns.SelectMany(p => p.Weapons).SelectMany(w => w.Shells).Distinct())
        {
            var round = shell.Round;
            int missing = Room(needy, round.UniqueID) - needy.Ammo.GetValueOrDefault(round.UniqueID);
            int given = Math.Min(missing, (int)(truck.Ammo[ClashRunner.Supplies] / round.CartridgeKg));
            if (given <= 0)
                continue;
            needy.Ammo[round.UniqueID] = needy.Ammo.GetValueOrDefault(round.UniqueID) + given;
            int taken = Math.Min(truck.Ammo[ClashRunner.Supplies], (int)Math.Ceiling(given * round.CartridgeKg));
            truck.Ammo[ClashRunner.Supplies] -= taken;
            truck.GaveAt = _beat;
            _events.Add(new GroupResupplied(_beat, needy.Start.Id, truck.Start.Id, round.UniqueID, given) { SuppliesKg = taken });
        }
    }

    /// <summary>A group with fuel for others fills the tanks of whoever beside it, itself included, has the smallest share of what they hold.</summary>
    void Refuel(Group tanker)
    {
        int has = tanker.Ammo.GetValueOrDefault(ClashRunner.CargoFuel);
        if (has <= 0)
            return;
        Group? driest = null;
        double least = _rules.ResupplyBelow;
        foreach (var g in _groups)
            if (g.Side == tanker.Side && g.Holds && (g.At - tanker.At).Length <= _rules.ResupplyWithinM && Tanks(g) is > 0 and var room && g.Ammo.GetValueOrDefault(ClashRunner.Fuel) / room is var share && share < least)
                (driest, least) = (g, share);
        if (driest == null)
            return;
        int given = Math.Min(has, (int)Tanks(driest) - driest.Ammo.GetValueOrDefault(ClashRunner.Fuel));
        if (given <= 0)
            return;
        tanker.Ammo[ClashRunner.CargoFuel] = has - given;
        tanker.RefuelledAt = _beat;
        driest.Ammo[ClashRunner.Fuel] = driest.Ammo.GetValueOrDefault(ClashRunner.Fuel) + given;
        _events.Add(new GroupRefuelled(_beat, driest.Start.Id, tanker.Start.Id, given));

        static double Tanks(Group g) => g.Alive.Sum(m => g.Pieces[m].FuelKg);
    }

    /// <summary>Who can see whom now. Two groups that both stayed where they were see what they saw.</summary>
    void Look(bool everyone)
    {
        _smokeState++;
        foreach (var a in _bySide[0])
            foreach (var b in _bySide[1])
                if (a.OnMap && b.OnMap && (everyone || a.Moved || b.Moved))
                    _toLook[a.Index, b.Index] = true;
                // Nobody has asked yet, and what it would be worked out from is about to go.
                else if (_toLook[a.Index, b.Index] && (_stood[a.Index] != Stands(a) || _stood[b.Index] != Stands(b)))
                    Look(a, b);
        foreach (var g in _groups)
            _stood[g.Index] = Stands(g);

        // A group that came with nobody left in it looks like nothing.
        static (Vec2d, double) Stands(Group g) => (g.At, g.Alive.Count == 0 && g.Looks == null ? 0 : g.Looks.TallM);
    }

    void Look(Group a, Group b)
    {
        var (ofA, ofB) = _terrain.Shown(_stood[a.Index].At, _stood[a.Index].TallM, _stood[b.Index].At, _stood[b.Index].TallM);
        (_shown[b.Index, a.Index], _shown[a.Index, b.Index]) = ((float)ofA, (float)ofB);
        _toLook[a.Index, b.Index] = false;
    }

    /// <summary>How much of a group's height another could see when all last looked round, 0..1.</summary>
    float Shown(Group by, Group of)
    {
        var (a, b) = by.Side == 0 ? (by, of) : (of, by);
        if (_toLook[a.Index, b.Index])
            Look(a, b);
        return _shown[by.Index, of.Index];
    }

    // ----- 5. fire -----

    void Fire(Group g)
    {
        g.Shots.Clear();
        g.Hits.Clear();
        g.Shells.Clear();
        g.Bites.Clear();
        g.Revealed = null;
        g.FireSeenNow = 0;
        if (g.Burrows)
        {
            if (g.Bursts)
                Engulf(g);
            return;
        }
        // On the march round the flank a group that has not been found keeps quiet.
        if (!g.Holds || (g.Action == GroupAction.Flank && !g.Spotted))
            return;
        foreach (var piece in g.Guns)
            foreach (var weapon in piece.Weapons)
                Fire(g, piece, weapon, RoundsOf(g, piece, weapon) * _share);
    }

    /// <summary>
    /// Within what angle of its front the guns of a kind fire, as its cosine, and what share of their fire goes at enemies outside of that. A gun mount turns
    /// as far as it was built to, and on the move no further than its crew looks. While some of a group halt, those turn to any enemy. Vehicles
    /// that stand among soldiers turn by themselves within the arc of the soldiers.
    /// </summary>
    (double Cos, double Outside) ArcOf(Group g, ClashRunner.Piece piece)
    {
        if (piece.MountArcDeg is not { } arc)
            return (_cosFire, 0);
        double outside = 0;
        if (!g.Moved)
            arc = g.HasSoldiers ? Math.Max(arc, _rules.FireArcDeg) : arc;
        else if (g.Moving < 1)
            outside = FireFromAHalt(g);
        else if (piece.CrewWork.Crew > 0)
        {
            double looks = 0;
            foreach (int m in g.Alive)
                if (g.Pieces[m] == piece)
                    looks = Math.Max(looks, piece.CrewWork.MovingArcDeg(CrewHurt(g, m), _runner.Crew));
            arc = Math.Min(arc, looks);
        }
        // Rounding must not leave out who is straight behind.
        return (arc >= 360 ? -2 : Math.Cos(arc / 2 * Math.PI / 180), outside);
    }

    /// <summary>
    /// Vehicles that stand still turn to the nearest enemy that they could hurt, when none is in the arc of their guns, and artillery to where it fires. In a position
    /// that they have dug they turn only so far as it covers them. Nobody else has a part in it, so the order of the groups does not matter.
    /// </summary>
    void TurnToFire(Group g)
    {
        if (!g.TurnsToFire || g.Moved || !g.Holds)
            return;
        double nearest = double.PositiveInfinity;
        var to = g.LaidOn;
        g.LaidOn = null;
        foreach (var piece in g.Guns)
        {
            double cos = ArcOf(g, piece).Cos;
            foreach (var weapon in piece.Weapons)
            {
                double reach = weapon.Gun.Indirect ? weapon.Gun.DirectRangeM : weapon.Gun.RangeM;
                Load(g, weapon);
                foreach (var e in _bySide[1 - g.Side])
                {
                    if (!e.OnMap || e.Alive.Count == 0 || !e.Spotted)
                        continue;
                    var way = e.At - g.At;
                    double distance = way.Length;
                    if (distance > reach || distance >= nearest && Dot(way, g.Facing) < cos * distance || !InPosition(g, way) || !Sees(g, e))
                        continue;
                    bool hurts = false;
                    for (int kind = 0; kind < e.Kinds.Count && !hurts; kind++)
                        hurts = BestRound(g, e, kind, distance, weapon).Worth > 0;
                    if (!hurts)
                        continue;
                    if (Dot(way, g.Facing) >= cos * distance)
                        return;
                    (nearest, to) = (distance, e.At);
                }
            }
        }
        if (to is not { } enemy || enemy == g.At || !InPosition(g, enemy - g.At))
            return;
        g.Facing = Towards(g.At, enemy);
        if (g.Facing == g.ToldPlace.Facing)
            return;
        _events.Add(new GroupMoved(_beat, g.Start.Id, g.At, g.At, Degrees(g.Facing)));
        g.ToldPlace = (g.At, g.Facing);

        bool InPosition(Group g, Vec2d way) => g.DugIn <= 0 || Dot(way, g.DugFacing) >= _cosDugIn * way.Length;
    }

    /// <summary>The rounds that all guns of a kind in a group get off in a beat, as it is now.</summary>
    double RoundsOf(Group g, ClashRunner.Piece piece, ClashRunner.Weapon weapon)
    {
        double share = (Pinned(g) ? _rules.PinnedFireShare : Suppressed(g) ? _rules.SuppressedFireShare : 1) * FireMoving(g)
            * (g.Mood == GroupMood.Shaken ? _rules.ShakenFireShare : 1) * DrillFireShare(g);
        return Crewed(g, piece, weapon) * weapon.Gun.RoundsPerBeat * share;
    }

    /// <summary>
    /// How many guns of a kind a group fires, by what their crews can do: one whose gunner loads it as well counts for less, and one whose only
    /// crew member is driving for nothing.
    /// </summary>
    double Crewed(Group g, ClashRunner.Piece piece, ClashRunner.Weapon weapon)
    {
        double guns = 0;
        foreach (int m in g.Alive)
        {
            if (g.Pieces[m] != piece || !Usable(g.Conditions[m]))
                continue;
            int hurt = CrewHurt(g, m);
            guns += piece.CrewWork.Crew == 0 ? 1 : g.Moved && piece.CrewWork.IsAlone(hurt) ? FireFromAHalt(g) : piece.CrewWork.HasLoader(hurt) ? 1 : weapon.ShareWithoutLoader;
        }
        return guns;
    }

    /// <summary>
    /// Which enemy each battery with smoke shells hides now, so that those of its side who advance over open ground get near: the
    /// enemies who can hurt them most first, a battery for each. Not one in enough smoke already, nor with friends close to it, nor one whom
    /// the side outguns. It is settled for all before anybody fires.
    /// </summary>
    void PlanScreens()
    {
        foreach (var g in _groups)
            g.Screen = null;
        if (!_smokeHangs || _rules.Smoke.ScreenShells <= 0)
            return;
        for (int side = 0; side < 2; side++)
        {
            var batteries = _groups.Where(g => g.Side == side && g.Holds && !g.Moved && g.Guns.Any(p => p.Weapons.Any(w => w.Gun.Indirect && SmokeShell(g, w) != null))).ToList();
            var advancing = batteries.Count == 0 ? new() : _groups.Where(g => g.Side == side && g.Holds && g.Moved && (g.Task is Task.Assault or Task.Flank or Task.Search || Loaded(g)) && g.Action is GroupAction.Advance or GroupAction.Flank
                && _terrain.Cover[_terrain.CellAt(g.At)] < _rules.Smoke.OpenCover).ToList();
            if (advancing.Count == 0)
                continue;
            var wanted = new List<(Group Enemy, Group Covers, double Threat)>();
            foreach (var e in _groups)
            {
                if (e.Side == side || !e.Holds || !e.Spotted || e.InSmoke || DangerClose(side, e.At, 0))
                    continue;
                var (covers, threat) = advancing.Select(g => (Group: g, Threat: Firepower(e, g))).MaxBy(t => t.Threat);
                if (threat > 0 && _groups.Where(g => g.Side == side).Sum(g => Firepower(g, e)) < _rules.Smoke.OutgunnedAt * threat)
                    wanted.Add((e, covers, threat));
            }
            foreach (var (enemy, covers, _) in wanted.OrderByDescending(w => w.Threat))
                if (batteries.FirstOrDefault(g => g.Guns.Any(p => p.Weapons.Any(w => w.Gun.Indirect && SmokeShell(g, w) != null && InRange(w.Gun, (enemy.At - g.At).Length)))) is { } battery)
                {
                    battery.Screen = (enemy, covers);
                    batteries.Remove(battery);
                }
        }
    }

    static bool InRange(GroundComponentBlueprint gun, double distance) => distance >= gun.MinRangeM && distance <= gun.RangeM;

    /// <summary>The smoke shell that a group has left for a gun, or null.</summary>
    static GroundRoundBlueprint? SmokeShell(Group g, ClashRunner.Weapon weapon) => weapon.Shells.FirstOrDefault(s => s.Round.Smoke > 0 && g.Ammo.GetValueOrDefault(s.Round.UniqueID) > 0)?.Round;

    /// <summary>
    /// The share of a group that another can be expected to take out in a beat with all its guns that are aimed straight, whichever way they
    /// point now. One that comes nearer counts as in range a beat before it is.
    /// </summary>
    double Firepower(Group by, Group at)
    {
        if (!by.Holds || !at.OnMap)
            return 0;
        double distance = (at.At - by.At).Length, sum = 0;
        // One that hurried here goes on slowly once it is near him.
        double nearer = Went(at, _beatS).Length;
        if (at.Hurries)
            nearer = Math.Min(nearer, at.SpeedMs * _beatS);
        if (distance > by.ReachM + nearer || !Sees(by, at))
            return 0;
        foreach (var piece in by.Guns)
            foreach (var weapon in piece.Weapons)
            {
                double reach = weapon.Gun.Indirect ? weapon.Gun.DirectRangeM : weapon.Gun.RangeM;
                if (reach > 0 && distance <= reach + nearer)
                {
                    double worth = 0;
                    Load(by, weapon);
                    for (int kind = 0; kind < at.Kinds.Count; kind++)
                        worth = Math.Max(worth, BestRound(by, at, kind, Math.Min(distance, reach), weapon).Worth);
                    sum += RoundsOf(by, piece, weapon) * worth;
                }
            }
        return sum / at.Alive.Count;
    }

    /// <summary>One kind of gun of a group: a target for the step and the round for it.</summary>
    void Fire(Group g, ClashRunner.Piece shooter, ClashRunner.Weapon weapon, double wanted)
    {
        var gun = weapon.Gun;
        double due = wanted + (g.Due.TryGetValue(weapon, out double left) ? left : g.Random.NextDouble());
        int most = (int)due;
        if (_steps > 1)
            g.Due[weapon] = due - most;
        if (most <= 0)
            return;

        double reach = gun.Indirect ? gun.DirectRangeM : gun.RangeM;
        // The more its best round can be expected to do to a target, the likelier that one.
        double sum = 0;
        _chances.Clear();
        Load(g, weapon);
        var (cos, outside) = ArcOf(g, shooter);
        foreach (var e in _bySide[1 - g.Side])
            if (e.OnMap && e.Alive.Count > 0 && e.Spotted)
            {
                var way = e.At - g.At;
                double distance = way.Length;
                if (distance <= reach && (Dot(way, g.Facing) >= cos * distance ? 1 : outside) is > 0 and var share && Sees(g, e))
                    for (int kind = 0; kind < e.Kinds.Count; kind++)
                        _chances.Add((e, kind, sum += share * BestRound(g, e, kind, distance, weapon).Worth));
            }
        if (sum <= 0)
        {
            if (gun.Indirect)
                Shell(g, weapon, most);
            return;
        }
        double pick = g.Random.NextDouble() * sum;
        var (target, aimedAt, _) = _chances.First(c => c.UpTo > pick);

        double range = (target.At - g.At).Length;
        // Only those who have halted turn to one that is outside the arc.
        if (outside > 0 && Dot(target.At - g.At, g.Facing) < cos * range && (most = (int)(most * outside + g.Random.NextDouble())) == 0)
            return;
        var (shell, at, _) = BestRound(g, target, aimedAt, range, weapon);
        var round = shell!.Round;
        int rounds = Math.Min(most, g.Ammo[round.UniqueID]);
        void Hit(ClashRunner.Shell with, List<int> members, int view, int band, int pellets = 1)
        {
            int member = members[g.Random.Next(members.Count)];
            var duel = DuelOf(with, target.Pieces[member]);
            _coarse |= duel.Coarse;
            var row = duel.Rows[view, band];
            for (int i = 0; i < pellets; i++)
            {
                var (effect, shot) = row.DrawShot(g.Random.NextDouble());
                g.Hits.Add((target.Index, member, round.UniqueID, new HitShot(with.Round.UniqueID, row.Aspect, row.Exposure, band, shot, effect)));
            }
        }
        int struck = Binomial(rounds, at.HitChance, g.Random.NextDouble()), hits = 0;
        for (int i = 0; i < struck; i++)
        {
            int pellets = round.Pellets > 1 ? (int)(at.Pellets + g.Random.NextDouble()) : 1;
            Hit(shell, target.Kinds[aimedAt].Members, at.View, round.Beam == null ? at.Band : GroundBeams.Band(Math.Exp(-at.Slowing), _runner.Rules.SpeedBands, g.Random.NextDouble()), pellets);
            hits += pellets;
        }
        if (shell.Fragment != null)
            // They fly at everyone in the group, whoever the shell was meant for.
            foreach (var (piece, members) in target.Kinds)
            {
                // Fragments come from beside a member as well as from the shooter's side, and are met at their full speed.
                int fragments = Binomial(rounds * members.Count, AimAt(g, target, piece, range, round, gun, at.Profile).FragmentChance, g.Random.NextDouble());
                for (int i = 0; i < fragments; i++)
                    Hit(shell.Fragment, members, at.View == 1 ? 0 : at.View, 0);
                hits += fragments;
            }
        double suppression = rounds * gun.SuppressionPerRound * round.SuppressionShare * SuppressionScale
            * (1 - (1 - _rules.SuppressionShareAtRange) * range / reach) * target.SuppressionShare * at.SuppressionShare;
        g.Shots.Add(new GroupFired(_beat, g.Start.Id, target.Start.Id, round.UniqueID, rounds, hits, range,
            at.View switch { 2 => GroundAspect.Side, 3 => GroundAspect.Rear, 4 => GroundAspect.Roof, _ => GroundAspect.Front }, at.View == 1 ? GroundExposure.HullDown : GroundExposure.Open,
            Math.Exp(-at.Slowing) * round.MuzzleSpeedMs, suppression) { Profile = at.Profile, BeamShare = round.Beam == null ? null : Math.Exp(-at.Slowing) });
        g.Ammo[round.UniqueID] -= rounds;
        g.FireSeenNow = Math.Max(g.FireSeenNow, gun.FireSeenShare);
        GiveAway(g, shooter, weapon, target, range, rounds);
    }

    /// <summary>
    /// Those who are fired at may see where it comes from (<see cref="GroundFireRevealRulesBlueprint"/>), when they look that way and neither ground nor smoke is between. The chance
    /// of a beat goes by the rounds fired in it, against what as many guns fire at their full rate. Of several kinds of gun the one that shows most counts.
    /// </summary>
    void GiveAway(Group g, ClashRunner.Piece shooter, ClashRunner.Weapon weapon, Group target, double range, int rounds)
    {
        if (_rules.FireReveal is not { } rules || g.Spotted || SightTo(target, g) <= 0 || !Sees(target, g))
            return;
        int guns = 0;
        foreach (int m in g.Alive)
            if (g.Pieces[m] == shooter && Usable(g.Conditions[m]))
                guns++;
        double chance = GroundFireReveal.Chance(weapon.SeenMm, weapon.Gun.FireSeenShare, range, rules) * GroundBeams.Share(_rules.Smoke.SightShare, Haze(target, g));
        double before = g.GivenAway.GetValueOrDefault(weapon.Gun.UniqueID), more = -Math.Log(1 - chance) * rounds / (guns * weapon.Gun.RoundsPerBeat);
        g.GivenAway[weapon.Gun.UniqueID] = before + more;
        if (more <= 0 || before + more <= g.GivenAwayAt)
            return;
        double at = Math.Clamp((g.GivenAwayAt - before) / more, 0, 1);
        if (g.Revealed is not { } sooner || at < sooner.At)
            g.Revealed = (target, at);
    }

    /// <summary>
    /// One kind of gun of a group lobs its shells at an enemy whom others have spotted, seen by itself or not: one that a forward observer
    /// sees when there is any, and the larger the likelier. Without an observer the shells fall far apart, and fewer are fired. A target that
    /// moves gets away from where they are aimed (<see cref="AimPoint"/>). Before all that comes the smoke screen it is to lay (<see cref="PlanScreens"/>).
    /// </summary>
    void Shell(Group g, ClashRunner.Weapon weapon, int most)
    {
        // A gun has to stand still for it.
        if (g.Moved)
            return;
        var smoke = SmokeShell(g, weapon);
        if (smoke != null && g.Screen is { } screen && (_steps == 1 || g.Screened < _rules.Smoke.ScreenShells) && InRange(weapon.Gun, (screen.Enemy.At - g.At).Length))
        {
            var (enemy, covers) = screen;
            var directs = ObserverOf(g.Side, enemy);
            most = Math.Min(most, _rules.Smoke.ScreenShells - (_steps == 1 ? 0 : g.Screened));
            g.Screened += most;
            Lob(g, weapon.Gun, smoke, most, enemy, directs, weapon.Gun.ScatterM * (directs != null ? _rules.IndirectFire.ObservedScatterShare : 1),
                enemy.At + Towards(enemy.At, covers.At) * _rules.Smoke.ScreenAheadM, covers);
            return;
        }
        var shells = weapon.Shells.Select(s => s.Round).Where(r => r.Burst is { BlastKg: > 0 } && g.Ammo.GetValueOrDefault(r.UniqueID) > 0).ToList();
        if (shells.Count == 0)
            return;
        var gun = weapon.Gun;
        var targets = new List<(Group Group, int? Observer, double ScatterM, Vec2d AimM)>();
        foreach (var e in _groups)
        {
            double distance = (e.At - g.At).Length;
            if (e.Side == g.Side || !e.InFight || e.Alive.Count == 0 || !e.Spotted || !InRange(gun, distance))
                continue;
            var observer = ObserverOf(g.Side, e);
            double scatter = gun.ScatterM * (observer != null ? _rules.IndirectFire.ObservedScatterShare : 1);
            double flightS = gun.FlightSpeedMs > 0 ? distance / gun.FlightSpeedMs : 0;
            var aim = AimPoint(e, _rules.IndirectFire.FireDirectionDelayS + flightS, observer != null);
            // Friends are near neither where the shells are aimed nor where the target has got to.
            if (!DangerClose(g.Side, aim, scatter) && !DangerClose(g.Side, e.At, scatter))
                targets.Add((e, observer, scatter, aim));
        }
        if (targets.Any(t => t.Observer != null))
            targets.RemoveAll(t => t.Observer == null);
        if (targets.Count == 0)
            return;
        double pick = g.Random.NextDouble() * targets.Sum(t => t.Group.Alive.Count);
        var (target, by, scatterM, aimM) = targets.First(t => (pick -= t.Group.Alive.Count) < 0);
        // Fragments for people in the open, blast for those who are dug in and for vehicles.
        bool people = target.Alive.Any(m => target.Pieces[m].IsPerson);
        double Worth(GroundBurstBlueprint burst)
        {
            double reach = people ? GroundBursts.LobbedRadiusM(burst, _rules) : GroundBursts.BlastRadiusM(burst, _rules);
            return reach * reach * (people ? GroundBursts.LobbedExposure(burst, _rules, target.DugInLevel) : 1);
        }
        var round = shells.MaxBy(r => Worth(r.Burst!))!;
        // Those with lasers are blinded first.
        if (smoke != null && _smokeHangs && !target.InSmoke
            && target.Guns.Any(p => p.Weapons.Any(w => w.Shells.Any(s => s.Round.Beam != null))))
            round = smoke;
        Lob(g, gun, round, most, target, by, scatterM, aimM);
    }

    /// <summary>Its shells of one kind come down round a place, fewer without an observer.</summary>
    /// <param name="covers">For a smoke screen, whom it is for.</param>
    void Lob(Group g, GroundComponentBlueprint gun, GroundRoundBlueprint round, int most, Group target, int? by, double scatterM, Vec2d aimM, Group? covers = null)
    {
        int rounds = Math.Min(by != null ? most : (int)(most * _rules.IndirectFire.UnobservedFireShare + g.Random.NextDouble()), g.Ammo[round.UniqueID]);
        if (rounds <= 0)
            return;
        var landed = new Vec2d[rounds];
        for (int i = 0; i < rounds; i++)
            landed[i] = aimM + Direction(360 * g.Random.NextDouble()) * (scatterM * Math.Sqrt(-2 * Math.Log(1 - g.Random.NextDouble())));
        double size = Math.Cbrt(round.Burst?.BlastKg ?? 0);
        g.Shells.Add((new GroupShelled(_beat, g.Start.Id, target.Start.Id, round.UniqueID, rounds, 0, (target.At - g.At).Length, by, landed,
            round.Burst == null ? 0 : GroundBursts.LobbedRadiusM(round.Burst, _rules), _rules.Strike.SuppressionMPerCubeRootKg * size) { ScreensId = covers?.Start.Id }, gun.SuppressionPerRound * round.SuppressionShare * SuppressionScale));
        g.Ammo[round.UniqueID] -= rounds;
        g.LaidOn = target.At;
        g.FireSeenNow = 1;
    }

    /// <summary>The round of those left (<see cref="Load"/>) that is worth most against one of a group's <see cref="Group.Kinds"/>, and what one of it can be expected to do there: 0 when none does anything.</summary>
    (ClashRunner.Shell? Shell, Aim At, double Worth) BestRound(Group g, Group e, int kind, double range, ClashRunner.Weapon weapon)
    {
        var aimedAt = e.Kinds[kind].Piece;
        (ClashRunner.Shell? Shell, Aim At, double Worth) best = default;
        foreach (var shell in _loaded)
            foreach (var profile in weapon.Gun.Profiles.Count == 0 ? Straight : weapon.Gun.Profiles)
            {
                var at = AimAt(g, e, aimedAt, range, shell.Round, weapon.Gun, profile);
                double worth = at.HitChance * at.Pellets * DuelOf(shell, aimedAt).Worth[at.View, at.Band];
                if (shell.Fragment != null)
                    foreach (var (piece, members) in e.Kinds)
                        worth += AimAt(g, e, piece, range, shell.Round, weapon.Gun, profile).FragmentChance * members.Count * DuelOf(shell.Fragment, piece).Worth[at.View == 1 ? 0 : at.View, 0];
                if (worth > best.Worth)
                    best = (shell, at, worth);
            }
        return best;
    }

    /// <summary>Says for <see cref="BestRound"/> what a group has to fire from a gun.</summary>
    void Load(Group g, ClashRunner.Weapon weapon)
    {
        _loaded.Clear();
        foreach (var shell in weapon.Shells)
            if (shell.Round.Smoke <= 0 && g.Ammo.GetValueOrDefault(shell.Round.UniqueID) > 0)
                _loaded.Add(shell);
    }

    static readonly List<AttackProfile> Straight = new() { AttackProfile.Direct };

    /// <param name="HitChance">Of one round; of buckshot, that any of its pellets hit.</param>
    /// <param name="Pellets">How many pellets then hit the same target, on average: 1 for anything but buckshot.</param>
    /// <param name="FragmentChance">For a shell that bursts, the chance for each member that one round's fragments hit it.</param>
    /// <param name="View">Row of the duel table (<see cref="ClashRunner.Duel"/>).</param>
    /// <param name="Slowing">The speed left is e to minus this, of the muzzle speed; for a laser, the energy left.</param>
    readonly record struct Aim(double HitChance, double FragmentChance, int View, int Band, double Slowing, double SuppressionShare, AttackProfile Profile, double Pellets);

    /// <summary>What one round of a group finds at a member of another: chance to hit, side met, speed left.</summary>
    Aim AimAt(Group g, Group e, ClashRunner.Piece piece, double range, GroundRoundBlueprint round, GroundComponentBlueprint gun, AttackProfile profile)
    {
        double ahead = Dot(g.At - e.At, e.Facing) / Math.Max(1, range);
        int view = ahead >= CosFront ? 0 : ahead <= -CosFront ? 3 : 2;
        bool dugIn = e.DugInLevel > 0 && Dot(g.At - e.At, e.DugFacing) >= _cosDugIn * Math.Max(1, range);
        double shown = Math.Max(0.1, Shown(g, e));
        if (view == 0 && (dugIn || shown <= 0.6))
            view = 1;
        // From above neither the crest nor what they have dug hides anything.
        bool above = profile == AttackProfile.TopAttack;
        if (above)
            view = 4;
        int level = DugInAgainst(e, profile);

        double area = (above ? piece.TopM2 : (view == 2 ? piece.SideM2 : piece.FrontM2) * shown) * (1 - _terrain.Cover[_terrain.CellAt(e.At)]);
        if (e.Cargo.Count > 0 && Loaded(e))
            area *= _rules.Landing.CraftExposure;
        var (dashMs, inDash) = e.Moved && e.Dash != null ? Dashing(e, piece) : (0, 0);
        if (piece.IsPerson)
            area *= PersonExposure(e, inDash);
        // Of the blast as well: a fragment stands for it on one person.
        double fragments = round.Burst == null ? 0 : Math.Min(1, area * GroundBursts.HitsPerM2(round.Burst, _rules) * (dugIn ? round.Burst.DugInShare[level] : 1));
        if (dugIn && !above)
            area *= _rules.DugInExposure[level];
        // Each pellet has the same chance. They fly close together, so that they come as fewer hits of several each.
        double pellets = PelletsOn(round, area, range);
        double halted = FireFromAHalt(g);
        double Hits(double shown, double leadM) => (halted >= 1 ? 0 : (1 - halted) * HitChance(shown, gun, round, range, piece.IsPerson, true, _rules, leadM))
            + (halted <= 0 ? 0 : halted * HitChance(shown, gun, round, range, piece.IsPerson, false, _rules, leadM));
        double hit;
        if (inDash > 0)
        {
            // Those in a dash stand up, and shooters have to guess where they will be. The others are where they are.
            double leadM = round.Beam != null || gun.Profiles.Count > 0 ? 0 : _rules.Dash!.LeadErrorShare * dashMs * range / round.MuzzleSpeedMs, all = piece.IsPerson ? area / PersonExposure(e, inDash) : area;
            hit = inDash * Hits(piece.IsPerson ? all * PersonExposure(e, 1) : all, leadM) + (1 - inDash) * Hits(piece.IsPerson ? all * PersonExposure(e, 0) : all, 0);
        }
        else
            hit = Hits(area, 0);
        hit *= round.Pellets / pellets;

        // As in a room, whoever aims through smoke hits less.
        double aim = 1 - (1 - _rules.Smoke.HitShare) * Haze(g, e) / 100;
        hit *= aim;
        fragments *= aim;

        double slowing;
        if (round.Beam is { } beam)
        {
            var (ordinary, thermal) = SmokeBetween(g, e);
            slowing = beam.ExtinctionPerKm * _setup.AirDensityKgM3 / EarthAirKgM3 * range / 1000 - Math.Log(GroundBeams.Through(Math.Min(100, (ordinary + thermal) / _rules.Smoke.DepthM), _rules.Smoke));
            hit *= GroundBeams.HitShare(Math.Exp(-slowing), _runner.Rules.SpeedBands);
        }
        else
            slowing = SlowingOf(round, _setup.AirDensityKgM3, range);
        int band = 0;
        while (slowing > _bandSlowing[band])
            band++;
        return new Aim(hit, fragments, view, band, slowing, dugIn && !above ? _rules.DugInSuppression[level] : 1, profile, pellets);
    }

    /// <summary>How much of a standing person can be hit in a group as it is now, when this share of them are in a dash at a moment.</summary>
    double PersonExposure(Group g, double inDash)
        => (!g.Moved ? _rules.StillPersonExposure : _rules.Dash is { } dash && g.Dash != null ? inDash * dash.DashingPersonExposure + (1 - inDash) * dash.CoveringPersonExposure : _rules.MovingPersonExposure)
            * (Pinned(g) ? _rules.PinnedPersonExposure : 1);

    /// <summary>The chance that one round, or one pellet of buckshot, hits a target that shows this area, in clear air.</summary>
    /// <param name="moved">The shooters are on the move: scopes and bipods are of no use to them.</param>
    /// <param name="leadM">How far wrong they are, one sigma, about how far the target will have got.</param>
    internal static double HitChance(double areaM2, GroundComponentBlueprint gun, GroundRoundBlueprint round, double range, bool person, bool moved, GroundClashRulesBlueprint rules, double leadM = 0)
    {
        double spread = (moved && gun.MovingSpreadMrad > 0 ? gun.MovingSpreadMrad : gun.SpreadMrad) / 1000 * range, pattern = round.PatternMrad / 1000 * range;
        double place = (person ? PersonPlaceErrorM(range, rules) : rules.VehiclePlaceErrorM) * (moved ? 1 : gun.PlaceErrorShare);
        return 1 - Math.Exp(-areaM2 / (2 * Math.PI * (spread * spread + place * place + pattern * pattern + leadM * leadM)));
    }

    /// <summary>How far wrong shooters with plain sights are, one sigma, about where a person is at this distance.</summary>
    static double PersonPlaceErrorM(double range, GroundClashRulesBlueprint rules)
        => rules.PersonPlaceErrorFullAtM <= 0 ? rules.PersonPlaceErrorM : Math.Max(rules.PersonPlaceErrorLeastM, rules.PersonPlaceErrorM * Math.Min(1, range / rules.PersonPlaceErrorFullAtM));

    /// <summary>How many pellets of a cartridge hit a target that shows this area when it is in the middle of the pattern: at least 1, and all of them close by.</summary>
    internal static double PelletsOn(GroundRoundBlueprint round, double areaM2, double range)
    {
        if (round.Pellets <= 1)
            return 1;
        // The width of the load as it leaves the barrel, and what it opens by.
        double pattern = 0.01 + round.PatternMrad / 1000 * range;
        return Math.Max(1, round.Pellets * (1 - Math.Exp(-areaM2 / (2 * Math.PI * pattern * pattern))));
    }

    /// <summary>What the air does to solid shot over a distance (<see cref="Aim.Slowing"/>).</summary>
    internal static double SlowingOf(GroundRoundBlueprint round, double airKgM3, double range)
    {
        double calibre = round.CalibreMm / 1000;
        return airKgM3 * round.DragCoefficient * Math.PI / 4 * calibre * calibre * range / (2 * round.MassKg);
    }

    /// <summary>How many of <paramref name="n"/> rounds hit, for one roll in [0, 1).</summary>
    internal static int Binomial(int n, double chance, double roll)
    {
        if (chance >= 1)
            return n;
        double exactly = Math.Pow(1 - chance, n), odds = chance / (1 - chance);
        int hits = 0;
        while (hits < n && roll >= exactly)
        {
            roll -= exactly;
            exactly *= odds * (n - hits) / (hits + 1);
            hits++;
        }
        return hits;
    }

    // ----- 6. suppression, then morale, and who gives up -----

    /// <summary>Applies the fire of the step together, in order of group id.</summary>
    void Settle()
    {
        var incoming = new double[_groups.Length];
        var lost = new double[_groups.Length];
        var hit = new bool[_groups.Length];
        // The suppression that came in from a group's side, and from behind it.
        var flanking = new double[_groups.Length];
        var fromBehind = new double[_groups.Length];
        foreach (var g in _groups)
        {
            g.HeldFireBeats = g.Shots.Count > 0 || g.Shells.Count > 0 ? 0 : g.HeldFireBeats + _share;
            g.FireSeenBeats += _share;
            if (g.HeldFireBeats == 0 && (g.FireSeenNow >= g.FireSeen || g.FireSeenBeats >= 1 - Tiny))
                (g.FireSeen, g.FireSeenBeats) = (g.FireSeenNow, 0);
            if (g.HeldFireBeats == 0)
                _contactAt = _beat;
            double most = 0;
            foreach (var shot in g.Shots)
            {
                TellFire(shot);
                int target = _indexOf[shot.TargetId];
                incoming[target] += shot.Suppression;
                if (shot.Suppression > most)
                    (most, g.Foe) = (shot.Suppression, _groups[target]);
                hit[target] = true;
                if (shot.Aspect == GroundAspect.Side)
                    flanking[target] += shot.Suppression;
                else if (shot.Aspect == GroundAspect.Rear)
                    fromBehind[target] += shot.Suppression;
            }
            foreach (var (target, member, round, shot) in g.Hits)
                Hurt(_groups[target], member, shot.Effect, g.Start.Id, round, lost, shot);
            foreach (var (target, took, fell, suppression) in g.Bites)
            {
                string jaws = g.Pieces.First(p => p.EngulfM > 0).Weapons[0].Gun.Round;
                if (took.Count + fell.Count > 0)
                    _events.Add(new GroupEngulfed(_beat, g.Start.Id, target.Start.Id, took.Count, fell.Count));
                foreach (int member in took.Concat(fell))
                    Hurt(target, member, GroundCondition.Out, g.Start.Id, jaws, lost, gone: true);
                incoming[target.Index] += suppression;
                hit[target.Index] = true;
            }
            foreach (var (fire, suppression) in g.Shells)
            {
                // On friend and enemy alike.
                int told = _events.Count;
                _events.Add(fire);
                var round = _runner.Data.GroundRounds[fire.RoundId];
                foreach (var at in fire.LandedM)
                {
                    foreach (var e in _groups)
                        if (e.OnMap && e.Alive.Count > 0)
                            Struck(e, at, fire.LethalRadiusM, fire.SuppressionRadiusM, suppression, g.Start.Id, fire.RoundId, g.Random, burst: round.Burst);
                    Smoke(at, Math.Cbrt(round.Burst?.BlastKg ?? 0));
                    Smoke(at, round.Smoke, _rules.Smoke.ShellRadiusM, round.BlocksThermal);
                }
                _events[told] = fire with { Hits = _events.Count - told - 1 };
                _shelled[1 - g.Side] = true;
            }
        }
        foreach (var g in _groups)
            if (g.Revealed is { } seen)
            {
                (g.Spotted, g.SeenBy) = (true, seen.By);
                _events.Add(new GroupSpotted(_beat, g.Start.Id, true) { ByFire = true, At = (_step + seen.At) / _steps });
            }
        BailOut(_struckLost);
        for (int i = 0; i < _groups.Length; i++)
        {
            incoming[i] += _struckSuppression[i];
            lost[i] += _struckLost[i];
            hit[i] |= _struckSuppression[i] > 0 || _struckLost[i] > 0;
        }

        // Neighbours are read as they were before any of them changes.
        var neighbours = _groups.Select(g => g.OnMap ? MoraleOfNeighbours(g) : 0).ToArray();
        foreach (var g in _groups)
        {
            double weighs = lost[g.Index] > 0 ? 1 - g.Spared / lost[g.Index] : 1;
            g.Spared = 0;
            if (!g.OnMap)
                continue;
            if (hit[g.Index])
                _contactAt = _beat;
            g.QuietBeats = hit[g.Index] ? 0 : g.QuietBeats + _share;
            // A quiet beat is one without a shot at it from end to end, however few came in the beat before.
            g.Suppression = hit[g.Index] ? Math.Min(100, g.Suppression + incoming[g.Index]) : Math.Max(0, g.Suppression - _rules.SuppressionFallPerQuietBeat * QuietShare(g, 1));

            // Losses at once cost more than one by one, and at once means in a beat.
            double before = g.LostInBeat;
            g.LostInBeat += lost[g.Index];
            double losses = MoraleOfLosses(g.LostInBeat / g.Pieces.Length, _rules) - (before > 0 ? MoraleOfLosses(before / g.Pieces.Length, _rules) : 0);
            double morale = (neighbours[g.Index] + _rules.MoralePerDugInLevel * g.DugInLevel) * _share - weighs * losses;
            if (incoming[g.Index] > 0)
            {
                // Where the fire of the beat came from, on the whole, however much it was.
                double From() => g.Incoming > 0 ? (_rules.MoralePerFlankedBeat * g.Flanking + _rules.MoralePerRearBeat * g.FromBehind) / g.Incoming : 0;
                double told = From();
                g.Incoming += incoming[g.Index];
                g.Flanking += flanking[g.Index];
                g.FromBehind += fromBehind[g.Index];
                morale -= From() - told;
            }
            if (Pinned(g))
                morale -= _rules.MoralePerPinnedBeat * _share;
            else if (Suppressed(g))
                morale -= _rules.MoralePerSuppressedBeat * _share;
            else if (g.Mood == GroupMood.Routing)
                morale += _rules.MoralePerRallyBeat * QuietShare(g, _rules.RallyQuietBeats);
            else
                morale += _rules.MoralePerQuietBeat * QuietShare(g, 1);
            if (g.Mood == GroupMood.Steady)
                morale += _rules.MoralePerSteadyBeat * _share;
            g.Morale = GroundRations.AfterBeat(g.Morale, morale, g.Start.HungryDays, _runner.Rules.Battle);

            if (g.Action == GroupAction.DigIn && !Suppressed(g))
            {
                int cell = _terrain.CellAt(g.At);
                if (g.DugIn <= 0)
                    g.DugFacing = g.Facing;
                g.DugIn = Math.Min(3, g.DugIn + _share / _rules.DigBeatsPerLevel * (_terrain.Trench[cell] > g.DugIn ? _rules.TrenchDigFactor : _terrain.RegolithM[cell] < _rules.DigDepthM ? 0.5 : 1));
            }
            if (lost[g.Index] > 0)
                CountMembers(g);
            g.Mood = MoodOf(g.Mood, g.Morale, g.Pieces.Length - g.Alive.Count, g.Pieces.Length, _rules);
            // Once a beat is enough, but for a change of mood: what it does next comes of that.
            if (Mind(g) != g.ToldMind && (_step == _steps - 1 || g.Mood != g.ToldMind.Mood))
                TellMind(g);

            if (g.Alive.Count == 0)
            {
                if (!g.Withdrawn)
                    GiveUp(g, "nobody is left");
                g.OnMap = false;
            }
            else if (g.Withdrawn)
            {
                if ((g.At - g.Route[^1]).Length < _terrain.CellM)
                    Leave(g);
            }
            else if (g.Mood == GroupMood.Broken)
                GiveUp(g, "it is broken");
            else if (g.Burrows && g.Meals >= _rules.Burrow.MostMeals)
                GiveUp(g, "it has fed");
            else if (g.Mood == GroupMood.Routing && (g.At - g.HomeM).Length < _terrain.CellM)
            {
                GiveUp(g, "it has run from the field");
                Leave(g);
            }
            // Craft with troops aboard go in whether their guns fire or not.
            else if (g.Task != Task.Supply && !CanFight(g) && !(g.Cargo.Count > 0 && Loaded(g)))
                GiveUp(g, "it has no weapon left");
        }
        Surrender();

        for (int side = 0; side < 2; side++)
        {
            // Those who run, are broken or are gone count for nothing, and those who still stand for the morale they have.
            var fighting = _fighting[side];
            if (_withdrewBeat[side] == null && fighting.Count > 0
                && fighting.Sum(g => g.Withdrawn || g.Mood >= GroupMood.Routing ? 0 : g.Morale) < _rules.ArmyWithdrawsBelowMorale * fighting.Count)
            {
                _withdrewBeat[side] = _beat;
                _events.Add(new ArmyWithdrew(_beat, side));
                foreach (var g in _groups.Where(g => g.Side == side && !g.Withdrawn))
                    GiveUp(g, "the army withdraws");
            }
        }
        // Whoever has it when the beat is over.
        for (int side = 0; side < 2 && _setup.HasObjective && _step == _steps - 1; side++)
        {
            if (_objectiveBeat[side] != null || _setup.Sides[side].Plan == ClashPlan.Hold)
                continue;
            bool CanHold(Group g) => g.Holds && !g.IsBoat && !g.Burrows && !Pinned(g) && g.Task != Task.Supply && (g.At - _setup.ObjectiveM).Length <= _rules.ObjectiveRadiusM;
            var taker = _groups.FirstOrDefault(g => g.Side == side && CanHold(g));
            if (taker == null || _groups.Any(g => g.Side != side && CanHold(g)))
                continue;
            _objectiveBeat[side] = _beat;
            _events.Add(new ObjectiveTaken(_beat, side, taker.Start.Id));
        }
    }

    /// <summary>
    /// Those who lay down their arms (<see cref="GroundSurrenderRulesBlueprint"/>), all settled before any of them does. From then on nobody moves, sees or shoots at them. Those who ride home in a
    /// transport surrender with it.
    /// </summary>
    void Surrender()
    {
        var gave = new List<(Group Group, Group To, string Reason)>();
        foreach (var g in _groups)
            if (g.OnMap && !g.Burrows && g.Alive.Count > 0 && WhySurrender(g) is { } reason && OverrunBy(g) is { } by)
                gave.Add((g, by, reason));
        foreach (var (g, by, reason) in gave)
        {
            foreach (var b in g.Brought.Where(b => b.Transport == g).Prepend(g).ToList())
            {
                (b.Surrendered, b.Withdrawn, b.OnMap, b.Transport) = (true, true, false, null);
                _events.Add(new GroupLaidDownArms(_beat, b.Start.Id, by.Start.Id, reason));
            }
        }
    }

    /// <summary>What makes a group ready to surrender, or null. One that has not lost heart is never, however it stands with it.</summary>
    string? WhySurrender(Group g)
    {
        var rules = _rules.Surrender;
        // On the water there is nobody to surrender to, and those whom a transport brings into the fight get out first.
        if (g.Mood == GroupMood.Steady || _terrain.Afloat(g.At, g.IsBoat) || g.Brought.Any(b => b.Transport == g && !b.Withdrawn))
            return null;
        if (g.Mood >= GroupMood.Routing)
            return "its will to fight is gone";
        if (g.Start.HungryDays >= rules.HungryDays)
            return "it is starving";
        if (AllAmmoLeft(g) < rules.AmmoShare)
            return "it is out of ammunition";
        var home = Towards(g.At, g.HomeM);
        return _bySide[1 - g.Side].Any(e => e.Holds && (e.At - g.At).Length is > Tiny and var distance && distance <= rules.CutOffWithinM && Dot(e.At - g.At, home) >= CosFront * distance && e.Task != Task.Supply && CanFight(e))
            ? "it is cut off" : null;
    }

    /// <summary>The nearest enemy who is upon a group, has more will to fight than it, and from whom it cannot get away; null when there is none, or help is as near. The gun of a support vehicle is for its own defence, and counts for neither.</summary>
    Group? OverrunBy(Group g)
    {
        double within = _rules.Surrender.WithinM, pace = Stuck(g) || Pinned(g) ? 0 : g.SpeedMs;
        if (within <= 0 || !g.Spotted || _bySide[g.Side].Any(o => o != g && o.OnMap && o.Mood == GroupMood.Steady && (o.At - g.At).Length <= within && !Pinned(o) && o.Task != Task.Supply && CanFight(o)))
            return null;
        return _bySide[1 - g.Side].Where(e => e.Holds && e.Mood < g.Mood && (e.At - g.At).Length <= within && !Pinned(e) && !e.IsBoat && !e.Burrows && e.Task != Task.Supply && e.SpeedMs >= pace && CanFight(e) && Shown(e, g) > 0)
            .MinBy(e => ((e.At - g.At).Length, e.Index));
    }

    /// <summary>
    /// Morale that losing <paramref name="share"/> of the group in one beat costs. It counts with its square as well: three men gone at
    /// once shake a section far more than one now and two later.
    /// </summary>
    internal static double MoraleOfLosses(double share, GroundClashRulesBlueprint rules) => rules.MoralePerLoss * share + rules.MoraleShock * share * share;

    /// <summary>What a group's friends nearby do to its morale in a beat: those who run pull at it, one who stands firm steadies it.</summary>
    double MoraleOfNeighbours(Group g)
    {
        int running = 0;
        bool supported = false;
        foreach (var o in _bySide[g.Side])
            if (o != g && o.OnMap && o.Task != Task.Supply && (o.At - g.At).Length <= _rules.NeighbourM)
            {
                if (o.Mood >= GroupMood.Routing)
                    running++;
                else if (o.Holds && o.Mood == GroupMood.Steady && !Pinned(o))
                    supported = true;
            }
        return (supported ? _rules.MoralePerSupportedBeat : 0) - _rules.MoralePerRoutingNeighbour * Math.Min(running, _rules.MostRoutingNeighbours);
    }

    /// <summary>The state its morale and losses bring a group to. Running, it needs more to rally than it had when it ran.</summary>
    internal static GroupMood MoodOf(GroupMood mood, double morale, int lost, int members, GroundClashRulesBlueprint rules)
    {
        if (mood == GroupMood.Broken || morale < rules.BreaksBelow || lost >= rules.ShatteredAtLossShare * members)
            return GroupMood.Broken;
        if (morale < rules.RoutsBelow || (mood == GroupMood.Routing && morale < rules.RalliesAt))
            return GroupMood.Routing;
        return morale < rules.ShakenBelow ? GroupMood.Shaken : GroupMood.Steady;
    }

    /// <summary>It is off the map, with all who sit in it.</summary>
    void Leave(Group g)
    {
        g.OnMap = false;
        _events.Add(new GroupLeft(_beat, g.Start.Id));
        foreach (var b in g.Brought.Where(b => b.Transport == g))
        {
            if (!b.Withdrawn)
                GiveUp(b, "its transport has left the field");
            b.Transport = null;
            _events.Add(new GroupLeft(_beat, b.Start.Id));
        }
    }

    /// <summary>
    /// The group goes home, back the way it came, but never towards the enemy's edge: points of its way that are further from home than it is
    /// now are left out. One that has gone round the enemy or has already run some of the way would turn back for them.
    /// </summary>
    void GiveUp(Group g, string reason)
    {
        g.Withdrawn = true;
        var outwards = Towards(g.Force.HomeM, _setup.ObjectiveM);
        double reached = Dot(g.At, outwards);
        var back = new List<Vec2d>();
        // Whoever searched has been all over the field, and goes straight home.
        foreach (var point in g.Route.Take(g.Task == Task.Search ? 0 : g.Leg).Reverse())
            if (Dot(point, outwards) < reached)
            {
                back.Add(point);
                reached = Dot(point, outwards);
            }
        g.Route = back.Append(g.HomeM).ToArray();
        g.Leg = 0;
        _events.Add(new GroupWithdrew(_beat, g.Start.Id, reason));
    }
}

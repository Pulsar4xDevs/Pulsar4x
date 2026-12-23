using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// One clash being fought. In every step of a beat each group reads what all of them were at the start of the step and writes only its own
/// results, which are then applied together, in order of group id. So the order the groups are gone through cannot matter. Every group has
/// its own random stream for each beat.
/// </summary>
internal sealed class ClashState
{
    enum Task { Hold, Assault, Flank, Pin, Supply }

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
        /// <summary>The designs among them that have a gun, each once.</summary>
        public List<ClashRunner.Piece> Guns = new();
        /// <summary>The design most of them are: what the group looks like to an enemy.</summary>
        public ClashRunner.Piece Looks = null!;
        public int EntersAt;

        public Vec2d At, Facing;
        public double Suppression, Morale, DugIn;
        public GroupMood Mood;
        /// <summary>Beats since somebody last shot at it.</summary>
        public int QuietBeats = 1000;
        public SortedDictionary<string, int> Ammo = new(StringComparer.Ordinal);
        public GroupAction Action;
        public bool OnMap, Withdrawn, Moved, Fired, Spotted, SpottedChanged;
        // As the events so far tell it.
        public (Vec2d At, Vec2d Facing) ToldPlace;
        public GroupAction ToldAction;
        public (double Suppression, double Morale, double DugIn, GroupMood Mood) ToldMind;

        public Vec2d[] Route = Array.Empty<Vec2d>();
        public int Leg;

        public Pcg32Random Random = null!;
        // This beat's decision and fire.
        public Vec2d? GoTo, FaceTo;
        public double ToGoM;
        public readonly List<GroupFired> Shots = new();
        public readonly List<(int Target, int Member, string Round, GroundCondition Hit)> Hits = new();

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
    readonly Group[] _groups;
    /// <summary>[i, j]: how much of group j's height group i can see, 0..1. Kept from beat to beat for pairs that stay where they are.</summary>
    readonly float[,] _shown;
    readonly List<ClashEvent> _events = new();
    readonly Vec2d?[] _calledFor = new Vec2d?[2];
    /// <summary>By side, the groups with guns that came to this clash able to fight. The army's morale is theirs.</summary>
    readonly List<Group>[] _fighting = new List<Group>[2];
    readonly int?[] _objectiveBeat = new int?[2], _withdrewBeat = new int?[2];
    readonly ClashRunner.Duel?[,] _duels;
    readonly double[] _chances;
    /// <summary>By speed band, the most <see cref="Aim.Slowing"/> in it: endless for the last, whose share is 0.</summary>
    readonly double[] _bandSlowing;
    readonly double _beatS;
    readonly double _cosDugIn, _cosFire;
    bool _coarse;
    int _beat;

    static readonly double CosFront = Math.Cos(Math.PI / 4);

    public ClashState(ClashRunner runner, ClashSetup setup)
    {
        if (setup.Sides.Count != 2)
            throw new ArgumentException($"a clash has two sides, not {setup.Sides.Count}");
        _runner = runner;
        _rules = runner.Clash;
        _setup = setup;
        _terrain = setup.Terrain;
        _beatS = _rules.BeatMinutes * 60;
        _bandSlowing = runner.Rules.SpeedBands.Select(b => -Math.Log(b.FromShare)).ToArray();
        _cosDugIn = Math.Cos(_rules.DugInArcDeg / 2 * Math.PI / 180);
        _cosFire = Math.Cos(_rules.FireArcDeg / 2 * Math.PI / 180);

        _groups = setup.Sides.SelectMany((side, i) => side.Groups.Select(g => (Side: i, State: g))).OrderBy(g => g.State.Id).Select((g, index) =>
        {
            var pieces = g.State.Members.SelectMany(m => Enumerable.Repeat((Piece: runner.PieceOf(m.DesignId), m.Condition), m.Count)).ToList();
            var group = new Group
            {
                Start = g.State, Index = index, Side = g.Side, Task = Task.Hold,
                Pieces = pieces.Select(p => p.Piece).ToArray(), Conditions = pieces.Select(p => p.Condition).ToArray(),
                EntersAt = setup.Sides[g.Side].EntersAtBeat.GetValueOrDefault(g.State.Id),
                At = g.State.PositionM, Facing = Direction(g.State.FacingDeg), Suppression = g.State.Suppression, Morale = g.State.Morale,
                Mood = g.State.Mood, DugIn = g.State.DugIn, Action = g.State.Action, Withdrawn = g.State.Withdrawn,
            };
            foreach (var (round, count) in g.State.Ammo)
                group.Ammo[round] = count;
            CountMembers(group);
            group.ToldPlace = (group.At, group.Facing);
            group.ToldAction = group.Action;
            group.ToldMind = (group.Suppression, group.Morale, group.DugIn, group.Mood);
            return group;
        }).ToArray();
        for (int i = 1; i < _groups.Length; i++)
            if (_groups[i].Start.Id == _groups[i - 1].Start.Id)
                throw new ArgumentException($"two groups have the id {_groups[i].Start.Id}");
        _shown = new float[_groups.Length, _groups.Length];
        _chances = new double[_groups.Length];
        _duels = new ClashRunner.Duel?[runner.Shells, _groups.SelectMany(g => g.Pieces).Max(p => p.Index) + 1];
        for (int side = 0; side < 2; side++)
            Plan(side);
    }

    /// <summary>The groups in the order this run goes through them.</summary>
    Group InTurn(int i) => _groups[_runner.Backwards ? _groups.Length - 1 - i : i];

    ClashRunner.Duel DuelOf(ClashRunner.Shell shell, ClashRunner.Piece defender)
        => _duels[shell.Index, defender.Index] ??= _runner.DuelOf(shell, defender);

    static Vec2d Direction(double deg) => new(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180));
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

    static void CountMembers(Group g)
    {
        g.Alive = Enumerable.Range(0, g.Pieces.Length).Where(m => (g.Conditions[m] & GroundCondition.Out) == 0).ToList();
        g.Guns = g.Alive.Select(m => g.Pieces[m]).Where(p => p.Weapons.Count > 0).Distinct().ToList();
        if (g.Alive.Count > 0)
            g.Looks = g.Alive.GroupBy(m => g.Pieces[m]).OrderByDescending(p => p.Count()).First().Key;
    }

    /// <summary>Gives each group of a side its task and the way there.</summary>
    void Plan(int side)
    {
        var plan = _setup.Sides[side].Plan;
        var groups = _groups.Where(g => g.Side == side).ToList();
        foreach (var g in groups.Where(g => g.Guns.Count == 0))
            g.Task = Task.Supply;
        var armed = groups.Where(g => g.Guns.Count > 0).ToList();
        if (plan == ClashPlan.Hold || armed.Count == 0)
            return;

        var middle = armed.Aggregate(Vec2d.Zero, (sum, g) => sum + g.At) * (1.0 / armed.Count);
        var objective = _setup.ObjectiveM;
        var ahead = Towards(middle, objective);
        var left = new Vec2d(-ahead.Y, ahead.X);
        double Aside(Group g) => Dot(g.At - middle, left);
        if (plan == ClashPlan.PinAndFlank)
        {
            double way = new Pcg32Random(SeedTree.Derive(ClashSeed, "flank", side)).Next(2) == 0 ? 1 : -1;
            // Those already nearest that side go. Guns without an engine never do.
            var flankers = armed.Where(g => g.Looks.SpeedMs > _rules.PushedSpeedMs).GroupBy(g => g.Looks.IsPerson)
                .SelectMany(kind => kind.OrderByDescending(g => way * Aside(g)).Take((int)Math.Ceiling(kind.Count() * _rules.FlankShare))).ToHashSet();
            var outside = left * (way * _rules.FlankOutM);
            int marching = 0;
            foreach (var g in armed)
            {
                g.Task = flankers.Contains(g) ? Task.Flank : Task.Pin;
                if (g.Task == Task.Pin)
                {
                    g.Route = new[] { OnMap(objective - ahead * PinFrom(g) + left * Aside(g)) };
                    continue;
                }
                // Out to the side, past the objective, and back at it from behind; a hundred metres from one group to the next.
                double place = 100 * (marching++ - (flankers.Count - 1) / 2.0);
                g.Route = new[]
                {
                    OnMap(middle + ahead * (300 + place) + outside), OnMap(objective - ahead * (300 - place) + outside),
                    OnMap(objective + ahead * 600 + outside * 0.5 + left * place), OnMap(objective + left * (place * 0.5)),
                };
            }
            return;
        }
        foreach (var g in armed)
        {
            g.Task = Task.Assault;
            g.Route = new[] { OnMap(objective + left * (0.3 * Aside(g))) };
        }
    }

    double PinFrom(Group g) => g.Looks.IsPerson ? _rules.PinFromM : _rules.VehiclePinFromM;

    Vec2d OnMap(Vec2d p) => new(Math.Clamp(p.X, 0, _terrain.LengthM), Math.Clamp(p.Y, 0, _terrain.WidthM));

    ulong ClashSeed => SeedTree.Derive(_setup.BattleSeed, "clash", _setup.ClashIndex);

    public ClashReport Run()
    {
        foreach (var g in _groups)
            g.OnMap = g.EntersAt <= 0 && !g.Withdrawn && g.Alive.Count > 0;
        for (int side = 0; side < 2; side++)
            _fighting[side] = _groups.Where(g => g.Side == side && g.Task != Task.Supply && !g.Withdrawn && g.Alive.Count > 0).ToList();
        Look(everyone: true);

        ulong clash = ClashSeed;
        for (_beat = 0; _beat < _rules.Beats; _beat++)
        {
            ulong beat = SeedTree.Derive(clash, "beat", _beat);
            foreach (var g in _groups)
                g.Random = new Pcg32Random(SeedTree.Derive(beat, "group", g.Start.Id));

            ArriveAndStrike();
            for (int i = 0; i < _groups.Length; i++)
                Decide(InTurn(i));
            Spot();
            Move();
            foreach (var g in _groups)
            {
                if (g.Action != g.ToldAction)
                    _events.Add(new GroupActed(_beat, g.Start.Id, g.ToldAction = g.Action));
                if ((g.At, g.Facing) != g.ToldPlace)
                    _events.Add(new GroupMoved(_beat, g.Start.Id, g.ToldPlace.At, g.At, Degrees(g.Facing)));
                g.ToldPlace = (g.At, g.Facing);
            }
            foreach (var g in _groups)
                Resupply(g);
            Look(everyone: false);
            for (int i = 0; i < _groups.Length; i++)
                Fire(InTurn(i));
            Settle();
        }

        return new ClashReport(_setup.BattleSeed, _setup.ClashIndex, _rules.BeatMinutes, _setup.Sides.Select((s, i) => new ClashSideResult(s.Name,
            _groups.Where(g => g.Side == i).Select(g => g.Start).ToList(), _groups.Where(g => g.Side == i).Select(Closing).ToList(),
            _objectiveBeat[i], _withdrewBeat[i])).ToList(), _events, _coarse);
    }

    static GroupState Closing(Group g) => g.Start with
    {
        PositionM = g.At, FacingDeg = Degrees(g.Facing),
        Members = g.Pieces.Zip(g.Conditions).GroupBy(m => (m.First.Id, m.Second)).OrderBy(m => m.Key.Id, StringComparer.Ordinal).ThenBy(m => m.Key.Second)
            .Select(m => new GroupMembers(m.Key.Id, m.Key.Second, m.Count())).ToList(),
        Suppression = g.Suppression, Morale = g.Morale, Mood = g.Mood, DugIn = g.DugIn, Ammo = g.Ammo, Action = g.Action, Withdrawn = g.Withdrawn,
    };

    // ----- 1. arrivals and strikes -----

    void ArriveAndStrike()
    {
        foreach (var g in _groups)
            if (g.EntersAt == _beat && _beat > 0 && !g.Withdrawn && g.Alive.Count > 0)
            {
                g.OnMap = true;
                g.Moved = true;
                _events.Add(new GroupEntered(_beat, g.Start.Id, g.At));
            }
        if (_setup.Strikes == null)
            return;
        // What a landing does to the groups near it comes with slice 3.
        foreach (var landing in _setup.Strikes(_beat, _calledFor))
            _events.Add(new StrikeLanded(_beat, landing));
        for (int side = 0; side < 2; side++)
            _calledFor[side] = _groups.Where(g => g.Side != side && g.InFight && g.Spotted).OrderByDescending(g => g.Alive.Count).FirstOrDefault()?.At;
    }

    // ----- 2. what each group does -----

    void Decide(Group g)
    {
        g.GoTo = g.FaceTo = null;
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
            Act(g, GroupAction.Rout, Pinned(g) || g.QuietBeats >= _rules.RallyQuietBeats ? null : _setup.Sides[g.Side].HomeM);
            return;
        }
        if (Pinned(g))
        {
            Act(g, GroupAction.Hold, null);
            return;
        }
        if (g.Task == Task.Supply)
        {
            var needy = Neediest(g);
            Act(g, needy == null ? GroupAction.Hold : GroupAction.Resupply, needy != null && (needy.At - g.At).Length > _rules.ResupplyWithinM / 2 ? needy.At : null);
            return;
        }

        // The nearest enemies its side knows of, all round and in front, and the nearest it can see itself.
        double nearest = double.PositiveInfinity, nearestAhead = double.PositiveInfinity, inSight = double.PositiveInfinity;
        Vec2d? threat = null;
        foreach (var e in _groups)
        {
            if (e.Side == g.Side || !e.InFight || !e.Spotted)
                continue;
            var way = e.At - g.At;
            double distance = way.Length;
            if (_shown[g.Index, e.Index] > 0)
                inSight = Math.Min(inSight, distance);
            if (Dot(way, g.Facing) >= _cosDugIn * distance)
                nearestAhead = Math.Min(nearestAhead, distance);
            if (distance < nearest)
                (nearest, threat) = (distance, e.At);
        }

        Vec2d? goTo = null;
        var action = GroupAction.DigIn;
        if (g.Task != Task.Hold)
        {
            double left = Remaining(g);
            bool there = g.Leg == g.Route.Length - 1 && (g.Task == Task.Pin ? left < 50 || inSight <= PinFrom(g) : left < _rules.ObjectiveRadiusM / 2);
            bool wait = Suppressed(g) || g.Mood == GroupMood.Shaken || left < MeanRemaining(g) - _rules.WaitForOthersM || (inSight <= _rules.ContactM && (_beat + g.Index) % 2 == 1);
            if (!there)
            {
                action = wait ? GroupAction.Hold : g.Task == Task.Flank && g.Leg < g.Route.Length - 1 ? GroupAction.Flank : GroupAction.Advance;
                goTo = wait ? null : g.Goal;
            }
        }
        else if (!Suppressed(g) && FlankThreat(g) is { } flanker)
        {
            // It goes to meet them, as far as where it can see them and no further from its post than the reserve may.
            bool seen = _shown[g.Index, flanker.Index] > 0;
            g.FaceTo = seen ? flanker.At : null;
            bool near = (g.At + Towards(g.At, flanker.At) * _terrain.CellM - g.Start.PositionM).Length <= _rules.ReserveM;
            Act(g, seen || !near ? GroupAction.DigIn : GroupAction.Advance, seen || !near ? null : flanker.At);
            return;
        }
        if (goTo == null && nearest < nearestAhead && (g.DugInLevel == 0 || nearest < _rules.TurnShare * nearestAhead))
            g.FaceTo = threat;
        Act(g, action, goTo);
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
        foreach (var e in _groups)
            if (e.Side != g.Side && e.InFight && e.Spotted && (e.At - g.At).Length is var distance && distance < nearest
                && Dot(e.At - g.Start.PositionM, front) < CosFront * (e.At - g.Start.PositionM).Length)
                (nearest, found) = (distance, e);
        if (found == null)
            return null;
        double sum = 0;
        int count = 0;
        foreach (var o in _groups)
            if (o.Side == g.Side && o.Holds && o.Task == Task.Hold)
            {
                sum += (found.At - o.At).Length;
                count++;
            }
        return nearest <= sum / count ? found : null;
    }

    void Act(Group g, GroupAction action, Vec2d? goTo)
    {
        g.GoTo = goTo;
        g.Action = action;
    }

    static double Remaining(Group g)
    {
        double left = (g.Goal - g.At).Length;
        for (int leg = g.Leg + 1; leg < g.Route.Length; leg++)
            left += (g.Route[leg] - g.Route[leg - 1]).Length;
        return left;
    }

    /// <summary>How far the others with the same task still have to go, those who cannot go on left out.</summary>
    double MeanRemaining(Group g)
    {
        double sum = 0;
        int count = 0;
        foreach (var o in _groups)
            if (o != g && o.Side == g.Side && o.Task == g.Task && o.InFight && o.Mood == GroupMood.Steady && !Pinned(o))
            {
                sum += Remaining(o);
                count++;
            }
        return count == 0 ? 0 : sum / count;
    }

    /// <summary>The group on a truck's side that has the least left of one of its rounds, if that is little enough to go there.</summary>
    Group? Neediest(Group truck)
    {
        if (truck.Ammo.GetValueOrDefault(ClashRunner.Supplies) <= 0)
            return null;
        Group? found = null;
        double least = _rules.ResupplyBelow;
        foreach (var g in _groups)
            if (g.Side == truck.Side && g.Holds && g.Guns.Count > 0)
                foreach (var piece in g.Guns)
                    foreach (string round in piece.Magazine.Keys)
                    {
                        double share = (double)g.Ammo.GetValueOrDefault(round) / Room(g, round);
                        if (share < least)
                            (found, least) = (g, share);
                    }
        return found;
    }

    /// <summary>Rounds of a kind that the living members can carry.</summary>
    static int Room(Group g, string round)
    {
        int room = 0;
        foreach (int m in g.Alive)
            room += g.Pieces[m].Magazine.GetValueOrDefault(round);
        return room;
    }

    // ----- 3. spotting -----

    void Spot()
    {
        for (int i = 0; i < _groups.Length; i++)
        {
            var g = InTurn(i);
            double roll = g.Random.NextDouble();
            if (!g.OnMap)
                continue;
            double range = _rules.SpotRangeM * (g.Looks.IsPerson ? 1 : _rules.VehicleSpotShare) * (g.Moved ? 1 : _rules.StillSpotShare)
                * (g.Fired ? _rules.FiringSpotShare : 1) * (1 - _terrain.Cover[_terrain.CellAt(g.At)]);
            bool inSight = false;
            double chance = 0;
            foreach (var e in _groups)
                if (e.Side != g.Side && e.OnMap && _shown[e.Index, g.Index] > 0)
                {
                    inSight = true;
                    chance = Math.Max(chance, 1 - (e.At - g.At).Length / range);
                }
            bool seen = inSight && (g.Spotted || roll < chance);
            g.SpottedChanged = seen != g.Spotted;
            g.Spotted = seen;
        }
        foreach (var g in _groups)
        {
            if (g.SpottedChanged)
                _events.Add(new GroupSpotted(_beat, g.Start.Id, g.Spotted));
            g.SpottedChanged = false;
        }
    }

    // ----- 4. movement -----

    /// <summary>
    /// Everyone moves at once, a cell's length at a time, so that two groups that meet on the way stop there and do not walk through each
    /// other.
    /// </summary>
    void Move()
    {
        for (int i = 0; i < _groups.Length; i++)
        {
            var g = InTurn(i);
            g.Moved = false;
            g.ToGoM = g.OnMap && g.GoTo is { } goal ? SpeedOf(g, goal) * _beatS : 0;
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
                g.FaceTo = g.ToGoM > 0 ? InTheWay(g) : null;
            }
            for (int i = 0; i < _groups.Length; i++)
                Step(InTurn(i));
        }
    }

    double SpeedOf(Group g, Vec2d goal)
    {
        int cell = _terrain.CellAt(g.At);
        double climb = (_terrain.HeightM[_terrain.CellAt(g.At + Towards(g.At, goal) * _terrain.CellM)] - _terrain.HeightM[cell]) / _terrain.CellM;
        int stuck = g.Alive.Count(m => (g.Conditions[m] & GroundCondition.MobilityOut) != 0);
        double speed = stuck == g.Alive.Count ? 0 : g.Alive.Min(m => g.Pieces[m].SpeedMs) * (1 - 0.5 * stuck / g.Alive.Count);
        return speed * _rules.GroundSpeed.GetValueOrDefault(_terrain.Ground[cell], 1) / (1 + _rules.ClimbSlowdown * Math.Max(0, climb))
            * (Suppressed(g) ? _rules.SuppressedMoveShare : 1);
    }

    /// <summary>Where an enemy stands who is close, in sight and not pinned: nobody attacking walks nearer to one.</summary>
    Vec2d? InTheWay(Group g)
    {
        if (!g.Holds || g.Task == Task.Supply)
            return null;
        double nearest = _rules.StandOffM;
        Vec2d? found = null;
        foreach (var e in _groups)
            if (e.Side != g.Side && e.Holds && !Pinned(e) && (e.At - g.At).Length is var distance && distance < nearest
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
            g.ToGoM = 0;
            return;
        }
        var goal = g.GoTo!.Value;
        double left = (goal - g.At).Length, step = Math.Min(Math.Min(g.ToGoM, _terrain.CellM), left);
        var to = OnMap(g.At + Towards(g.At, goal) * step);
        if (step <= 0 || _rules.GroundSpeed.GetValueOrDefault(_terrain.Ground[_terrain.CellAt(to)], 1) <= 0)
        {
            g.ToGoM = 0;
            return;
        }
        (g.Facing, g.At, g.Moved, g.DugIn) = (Towards(g.At, goal), to, true, 0);
        g.ToGoM = step < left ? g.ToGoM - step : 0;
        if (g.Action != GroupAction.Rout && g.Leg < g.Route.Length - 1 && (g.Goal - to).Length < _terrain.CellM)
            g.GoTo = g.Route[++g.Leg];
    }

    /// <summary>A truck beside the group it came for hands over what it has.</summary>
    void Resupply(Group truck)
    {
        if (truck.Task != Task.Supply || truck.Action != GroupAction.Resupply || Neediest(truck) is not { } needy
            || (needy.At - truck.At).Length > _rules.ResupplyWithinM)
            return;
        foreach (var shell in needy.Guns.SelectMany(p => p.Weapons).SelectMany(w => w.Shells).Distinct())
        {
            var round = shell.Round;
            int missing = Room(needy, round.UniqueID) - needy.Ammo.GetValueOrDefault(round.UniqueID);
            int given = Math.Min(missing, (int)(truck.Ammo[ClashRunner.Supplies] / round.CartridgeKg));
            if (given <= 0)
                continue;
            needy.Ammo[round.UniqueID] = needy.Ammo.GetValueOrDefault(round.UniqueID) + given;
            truck.Ammo[ClashRunner.Supplies] = Math.Max(0, truck.Ammo[ClashRunner.Supplies] - (int)Math.Ceiling(given * round.CartridgeKg));
            _events.Add(new GroupResupplied(_beat, needy.Start.Id, truck.Start.Id, round.UniqueID, given));
        }
    }

    /// <summary>Who can see whom now. Two groups that both stayed where they were see what they saw.</summary>
    void Look(bool everyone)
    {
        foreach (var a in _groups)
            foreach (var b in _groups)
            {
                if (a.Side != 0 || b.Side != 1 || !a.OnMap || !b.OnMap || !(everyone || a.Moved || b.Moved))
                    continue;
                var (ofA, ofB) = _terrain.Shown(a.At, a.Looks.TallM, b.At, b.Looks.TallM);
                (_shown[b.Index, a.Index], _shown[a.Index, b.Index]) = ((float)ofA, (float)ofB);
            }
    }

    // ----- 5. fire -----

    void Fire(Group g)
    {
        g.Shots.Clear();
        g.Hits.Clear();
        // On the march round the flank a group that has not been found keeps quiet.
        if (!g.Holds || (g.Action == GroupAction.Flank && !g.Spotted))
            return;
        double share = (Pinned(g) ? _rules.PinnedFireShare : Suppressed(g) ? _rules.SuppressedFireShare : 1) * (g.Moved ? _rules.MovingFireShare : 1)
            * (g.Mood == GroupMood.Shaken ? _rules.ShakenFireShare : 1);
        foreach (var piece in g.Guns)
            foreach (var weapon in piece.Weapons)
                Fire(g, weapon, g.Alive.Count(m => g.Pieces[m] == piece && Usable(g.Conditions[m])) * weapon.Gun.RoundsPerBeat * share);
    }

    /// <summary>One kind of gun of a group: a target for the beat and the round for it.</summary>
    void Fire(Group g, ClashRunner.Weapon weapon, double wanted)
    {
        var gun = weapon.Gun;
        int most = (int)(wanted + g.Random.NextDouble());
        if (most <= 0)
            return;

        // The more its best round can be expected to do to a target, the likelier that one.
        double sum = 0;
        foreach (var e in _groups)
        {
            if (e.Side != g.Side && e.OnMap && e.Spotted && _shown[g.Index, e.Index] > 0)
            {
                var way = e.At - g.At;
                double distance = way.Length;
                if (distance <= gun.RangeM && Dot(way, g.Facing) >= _cosFire * distance)
                    sum += BestRound(g, e, distance, weapon).Worth;
            }
            _chances[e.Index] = sum;
        }
        if (sum <= 0)
            return;
        double pick = g.Random.NextDouble() * sum;
        var target = _groups[0];
        foreach (var e in _groups)
            if (_chances[e.Index] > pick)
            {
                target = e;
                break;
            }

        double range = (target.At - g.At).Length;
        var (shell, at, _) = BestRound(g, target, range, weapon);
        var round = shell!.Round;
        int rounds = Math.Min(most, g.Ammo[round.UniqueID]);
        void Hit(ClashRunner.Shell with, int view, int band)
        {
            int member = target.Alive[g.Random.Next(target.Alive.Count)];
            var duel = DuelOf(with, target.Pieces[member]);
            _coarse |= duel.Coarse;
            g.Hits.Add((target.Index, member, round.UniqueID, duel.Rows[view, band].Draw(g.Random.NextDouble())));
        }
        int hits = Binomial(rounds, at.HitChance, g.Random.NextDouble());
        for (int i = 0; i < hits; i++)
            Hit(shell, at.View, at.Band);
        if (shell.Fragment != null)
        {
            // Fragments come from beside a member as well as from the shooter's side, and are met at their full speed.
            int fragments = Binomial(rounds * target.Alive.Count, at.FragmentChance, g.Random.NextDouble());
            for (int i = 0; i < fragments; i++)
                Hit(shell.Fragment, at.View == 1 ? 0 : at.View, 0);
            hits += fragments;
        }
        double suppression = rounds * gun.SuppressionPerRound * round.SuppressionShare * _rules.SuppressionScale
            * (1 - (1 - _rules.SuppressionShareAtRange) * range / gun.RangeM) * (target.Looks.IsPerson ? 1 : _rules.VehicleSuppressionShare) * at.SuppressionShare;
        g.Shots.Add(new GroupFired(_beat, g.Start.Id, target.Start.Id, round.UniqueID, rounds, hits, range,
            at.View switch { 2 => GroundAspect.Side, 3 => GroundAspect.Rear, _ => GroundAspect.Front }, at.View == 1 ? GroundExposure.HullDown : GroundExposure.Open,
            Math.Exp(-at.Slowing) * round.MuzzleSpeedMs, suppression));
        g.Ammo[round.UniqueID] -= rounds;
    }

    /// <summary>The round of those left that is worth most against a target, and what one of it can be expected to do there: 0 when none does anything.</summary>
    (ClashRunner.Shell? Shell, Aim At, double Worth) BestRound(Group g, Group e, double range, ClashRunner.Weapon weapon)
    {
        (ClashRunner.Shell? Shell, Aim At, double Worth) best = default;
        foreach (var shell in weapon.Shells)
        {
            if (g.Ammo.GetValueOrDefault(shell.Round.UniqueID) <= 0)
                continue;
            var at = AimAt(g, e, range, shell.Round, weapon.Gun);
            double worth = at.HitChance * DuelOf(shell, e.Looks).Worth[at.View, at.Band];
            if (shell.Fragment != null)
                worth += at.FragmentChance * e.Alive.Count * DuelOf(shell.Fragment, e.Looks).Worth[at.View == 1 ? 0 : at.View, 0];
            if (worth > best.Worth)
                best = (shell, at, worth);
        }
        return best;
    }

    /// <param name="FragmentChance">For a shell that bursts, the chance for each member that one round's fragments hit it.</param>
    /// <param name="View">Row of the duel table (<see cref="ClashRunner.Duel"/>).</param>
    /// <param name="Slowing">The speed left is e to minus this, of the muzzle speed.</param>
    readonly record struct Aim(double HitChance, double FragmentChance, int View, int Band, double Slowing, double SuppressionShare);

    /// <summary>What one round of a group finds at another: chance to hit, side met, speed left.</summary>
    Aim AimAt(Group g, Group e, double range, GroundRoundBlueprint round, GroundComponentBlueprint gun)
    {
        double ahead = Dot(g.At - e.At, e.Facing) / Math.Max(1, range);
        int view = ahead >= CosFront ? 0 : ahead <= -CosFront ? 3 : 2;
        bool dugIn = e.DugInLevel > 0 && ahead >= _cosDugIn;
        double shown = Math.Max(0.1, _shown[g.Index, e.Index]);
        if (view == 0 && (dugIn || shown <= 0.6))
            view = 1;

        double area = (view == 2 ? e.Looks.SideM2 : e.Looks.FrontM2) * shown * (1 - _terrain.Cover[_terrain.CellAt(e.At)]);
        if (e.Looks.IsPerson)
            area *= (e.Moved ? _rules.MovingPersonExposure : _rules.StillPersonExposure) * (Pinned(e) ? _rules.PinnedPersonExposure : 1);
        double fragments = round.Burst == null ? 0 : Math.Min(1, area * round.Burst.HitsPerM2 * (dugIn ? round.Burst.DugInShare[e.DugInLevel] : 1));
        if (dugIn)
            area *= _rules.DugInExposure[e.DugInLevel];
        double spread = gun.SpreadMrad / 1000 * range, place = e.Looks.IsPerson ? _rules.PersonPlaceErrorM : _rules.VehiclePlaceErrorM;
        double hit = 1 - Math.Exp(-area / (2 * Math.PI * (spread * spread + place * place)));

        double calibre = round.CalibreMm / 1000;
        double slowing = _setup.AirDensityKgM3 * round.DragCoefficient * Math.PI / 4 * calibre * calibre * range / (2 * round.MassKg);
        int band = 0;
        while (slowing > _bandSlowing[band])
            band++;
        return new Aim(hit, fragments, view, band, slowing, dugIn ? _rules.DugInSuppression[e.DugInLevel] : 1);
    }

    /// <summary>How many of <paramref name="n"/> rounds hit, for one roll in [0, 1).</summary>
    static int Binomial(int n, double chance, double roll)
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

    /// <summary>Applies the beat's fire together, in order of group id.</summary>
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
            g.Fired = g.Shots.Count > 0;
            foreach (var shot in g.Shots)
            {
                _events.Add(shot);
                int target = Array.FindIndex(_groups, e => e.Start.Id == shot.TargetId);
                incoming[target] += shot.Suppression;
                hit[target] = true;
                if (shot.Aspect == GroundAspect.Side)
                    flanking[target] += shot.Suppression;
                else if (shot.Aspect == GroundAspect.Rear)
                    fromBehind[target] += shot.Suppression;
            }
            foreach (var (target, member, round, effect) in g.Hits)
            {
                var e = _groups[target];
                var before = e.Conditions[member];
                var after = GroundConditions.Add(before, effect);
                e.Conditions[member] = after;
                _events.Add(new MemberHit(_beat, e.Start.Id, g.Start.Id, round, e.Pieces[member].Id, before, after));
                if ((after & ~before & GroundCondition.Out) != 0)
                    lost[target] += before == GroundCondition.NoEffect ? 1 : 1 - _rules.HurtLossShare;
                else if (before == GroundCondition.NoEffect && after != before)
                    lost[target] += _rules.HurtLossShare;
            }
        }

        // Neighbours are read as they were before any of them changes.
        var neighbours = _groups.Select(g => g.OnMap ? MoraleOfNeighbours(g) : 0).ToArray();
        foreach (var g in _groups)
        {
            if (!g.OnMap)
                continue;
            g.QuietBeats = hit[g.Index] ? 0 : g.QuietBeats + 1;
            g.Suppression = hit[g.Index] ? Math.Min(100, g.Suppression + incoming[g.Index]) : Math.Max(0, g.Suppression - _rules.SuppressionFallPerQuietBeat);

            double morale = neighbours[g.Index] + _rules.MoralePerDugInLevel * g.DugInLevel - MoraleOfLosses(lost[g.Index] / g.Pieces.Length, _rules);
            if (incoming[g.Index] > 0)
                morale -= (_rules.MoralePerFlankedBeat * flanking[g.Index] + _rules.MoralePerRearBeat * fromBehind[g.Index]) / incoming[g.Index];
            if (Pinned(g))
                morale -= _rules.MoralePerPinnedBeat;
            else if (Suppressed(g))
                morale -= _rules.MoralePerSuppressedBeat;
            else if (g.Mood == GroupMood.Routing)
                morale += g.QuietBeats >= _rules.RallyQuietBeats ? _rules.MoralePerRallyBeat : 0;
            else if (!hit[g.Index])
                morale += _rules.MoralePerQuietBeat;
            if (g.Mood == GroupMood.Steady)
                morale += _rules.MoralePerSteadyBeat;
            g.Morale = Math.Clamp(g.Morale + morale, 0, 100);

            if (g.Action == GroupAction.DigIn && !Suppressed(g))
                g.DugIn = Math.Min(3, g.DugIn + 1 / _rules.DigBeatsPerLevel * (_terrain.RegolithM[_terrain.CellAt(g.At)] < _rules.DigDepthM ? 0.5 : 1));
            if (lost[g.Index] > 0)
                CountMembers(g);
            g.Mood = MoodOf(g);
            if ((g.Suppression, g.Morale, g.DugIn, g.Mood) != g.ToldMind)
                _events.Add(new GroupPressed(_beat, g.Start.Id, g.Suppression, g.Morale, g.DugIn, g.Mood));
            g.ToldMind = (g.Suppression, g.Morale, g.DugIn, g.Mood);

            if (g.Alive.Count == 0)
            {
                if (!g.Withdrawn)
                    GiveUp(g, "nobody is left");
                g.OnMap = false;
            }
            else if (g.Withdrawn)
            {
                if ((g.At - g.Route[^1]).Length < _terrain.CellM)
                {
                    g.OnMap = false;
                    _events.Add(new GroupLeft(_beat, g.Start.Id));
                }
            }
            else if (g.Mood == GroupMood.Broken)
                GiveUp(g, "it is broken");
            else if (g.Mood == GroupMood.Routing && (g.At - _setup.Sides[g.Side].HomeM).Length < _terrain.CellM)
            {
                GiveUp(g, "it has run from the field");
                g.OnMap = false;
                _events.Add(new GroupLeft(_beat, g.Start.Id));
            }
            else if (g.Task != Task.Supply && !CanFight(g))
                GiveUp(g, "it has no weapon left");
        }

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
        for (int side = 0; side < 2; side++)
        {
            if (_objectiveBeat[side] != null || _setup.Sides[side].Plan == ClashPlan.Hold)
                continue;
            bool CanHold(Group g) => g.Holds && !Pinned(g) && g.Task != Task.Supply && (g.At - _setup.ObjectiveM).Length <= _rules.ObjectiveRadiusM;
            var taker = _groups.FirstOrDefault(g => g.Side == side && CanHold(g));
            if (taker == null || _groups.Any(g => g.Side != side && CanHold(g)))
                continue;
            _objectiveBeat[side] = _beat;
            _events.Add(new ObjectiveTaken(_beat, side, taker.Start.Id));
        }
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
        foreach (var o in _groups)
            if (o != g && o.Side == g.Side && o.OnMap && o.Task != Task.Supply && (o.At - g.At).Length <= _rules.NeighbourM)
            {
                if (o.Mood >= GroupMood.Routing)
                    running++;
                else if (o.Holds && o.Mood == GroupMood.Steady && !Pinned(o))
                    supported = true;
            }
        return (supported ? _rules.MoralePerSupportedBeat : 0) - _rules.MoralePerRoutingNeighbour * Math.Min(running, _rules.MostRoutingNeighbours);
    }

    /// <summary>The state its morale and losses bring a group to. Running, it needs more to rally than it had when it ran.</summary>
    GroupMood MoodOf(Group g)
    {
        if (g.Mood == GroupMood.Broken || g.Morale < _rules.BreaksBelow || g.Pieces.Length - g.Alive.Count >= _rules.ShatteredAtLossShare * g.Pieces.Length)
            return GroupMood.Broken;
        if (g.Morale < _rules.RoutsBelow || (g.Mood == GroupMood.Routing && g.Morale < _rules.RalliesAt))
            return GroupMood.Routing;
        return g.Morale < _rules.ShakenBelow ? GroupMood.Shaken : GroupMood.Steady;
    }

    /// <summary>The group goes home, back the way it came.</summary>
    void GiveUp(Group g, string reason)
    {
        g.Withdrawn = true;
        g.Route = g.Route.Take(g.Leg).Reverse().Append(_setup.Sides[g.Side].HomeM).ToArray();
        g.Leg = 0;
        _events.Add(new GroupWithdrew(_beat, g.Start.Id, reason));
    }
}

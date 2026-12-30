using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Fights from room to room inside a ship or building, in beats of half a minute. Attackers go for the objectives by the shortest way,
/// blow in what is locked, throw charges into rooms that enemies hold and storm them; defenders hold their rooms and take back objectives.
/// What a hit does comes from the duel tables, and suppression and morale work as in a clash in the open.
/// <para>In every step of a beat each group reads what all were at the start of the step, so the order the groups are gone through cannot
/// matter. Every group has a random stream of its own for each beat. In the shooting, where one group's fire counts for what the others still
/// have to shoot at, the order is drawn from the seed of the beat.</para>
/// </summary>
public sealed class InteriorClash
{
    readonly ClashRunner _runner;
    readonly GroundInteriorRulesBlueprint _rules;
    readonly GroundClashRulesBlueprint _clash;

    public InteriorClash(ClashRunner runner)
    {
        _runner = runner;
        _clash = runner.Clash;
        _rules = runner.Rules.Interior ?? throw new InvalidOperationException($"'{CoreIds.GroundCombatRules}' has no {nameof(GroundCombatRulesBlueprint.Interior)}, so there are no fights inside");
    }

    /// <summary>A group with all the breaching charges of its members.</summary>
    /// <param name="side">0 the attackers, 1 the defenders.</param>
    public InteriorGroup Group(int side, int room, GroupState state)
        => new(side, room, state.Members.Sum(m => m.Count * PartsOf(m.DesignId).Sum(c => c.Charge?.Count ?? 0)), state);

    IEnumerable<GroundComponentBlueprint> PartsOf(string design, IReadOnlyDictionary<string, int>? techs = null) => _runner.Data.GroundDesigns[design].GearIn(_runner.Data).Select(p => p.With(techs));

    /// <summary>A fight that has not begun. Only people fight inside.</summary>
    public InteriorFight Start(ulong seed, InteriorMap map, IEnumerable<InteriorGroup> groups)
    {
        if (map.Problem() is { } problem)
            throw new ArgumentException($"nobody can fight there: {problem}");
        var all = groups.OrderBy(g => g.State.Id).ToList();
        for (int i = 1; i < all.Count; i++)
            if (all[i].State.Id == all[i - 1].State.Id)
                throw new ArgumentException($"two groups have the id {all[i].State.Id}");
        if (all.SelectMany(g => g.State.Members).FirstOrDefault(m => !_runner.PieceOf(m.DesignId).IsPerson) is { DesignId: { } vehicle })
            throw new ArgumentException($"'{vehicle}' does not fit through a door");
        return new InteriorFight(seed, 0, map, all, Array.Empty<ClashEvent>(), InteriorOutcome.Undecided, false);
    }

    /// <summary>The fight after so many more beats, or when it is decided.</summary>
    /// <param name="blasts">For a ship: what charges do to it. Without it doors and walls give way by Pulsar's own rules alone.</param>
    public InteriorFight Run(InteriorFight fight, int beats = int.MaxValue, InteriorBlasts? blasts = null)
    {
        for (int i = 0; i < beats && fight.Outcome == InteriorOutcome.Undecided; i++)
            fight = new Step(this, fight, blasts).Run();
        return fight;
    }

    /// <summary>One group in one beat.</summary>
    sealed class Unit
    {
        public required InteriorGroup Start;
        public required int Index;
        public required ClashRunner.Piece[] Pieces;
        public required bool[] Sealed;
        public required GroundCondition[] Conditions;
        /// <summary>Its best kind of charge; without a kit, what it made up itself.</summary>
        public required GroundChargeBlueprint? Charge;
        public required SortedDictionary<string, int> Ammo;
        public required Pcg32Random Random;
        public List<int> Alive = new();
        public int Room, Charges, SetsAt = -1, Sets, QuietBeats;
        public double Suppression, Morale;
        public GroupMood Mood;
        public bool Withdrawn, Surrendered, Moved;

        // What it means to do in this beat: a passage to go through, to open and shoot through, or to throw a charge through.
        public int GoesThrough = -1, Opens = -1, Throws = -1;
        public string? GivesUp;
        public bool GivesIn;

        /// <summary>Those of <see cref="Alive"/> whom the fire of this beat has not put out yet: whom others can still shoot at. All who are alive shoot.</summary>
        public List<int> Standing = new();
        /// <summary>Whom it fires at now, or null.</summary>
        public Aim? Aim;
        /// <summary>How many of it shoot, and how many enemies have it as their target.</summary>
        public int Shooters, AimedAtBy;
        public readonly List<Volley> Volleys = new();
        // What came in: suppression, the share of its members lost, and whether anybody meant it.
        public double Incoming, Lost;
        /// <summary>How much of <see cref="Lost"/> does not weigh on it, thanks to medics.</summary>
        public double Spared;
        public bool ShotAt;

        public int Id => Start.State.Id;
        public int Side => Start.Side;
        public bool InFight => !Withdrawn && !Surrendered && Alive.Count > 0;
        public bool AllSealed => Alive.All(m => Sealed[m]);
    }

    /// <summary>What a group's fire at a target goes by, which is the same for the whole beat.</summary>
    /// <param name="Door">The passage it shoots through, or null in one room.</param>
    /// <param name="Chance">That a round hits.</param>
    /// <param name="Through">The share of a laser's energy that gets through the smoke.</param>
    /// <param name="Views">The sides that hits come from, each as likely as the others.</param>
    /// <param name="Crowded">How many times as close together they are as a group in the open.</param>
    /// <param name="Shown">What cover leaves of them for a burst.</param>
    /// <param name="Aspect">What the report has for <paramref name="Views"/>.</param>
    sealed record Aim(Unit Target, InteriorPassage? Door, double RangeM, double Chance, double Through, int[] Views, double Crowded, double Shown, GroundAspect Aspect);

    /// <summary>What the guns of one kind of a group mean to fire in the beat.</summary>
    /// <param name="Phase">When in its turn each round is fired, 0 to 1.</param>
    sealed record Volley(Unit By, ClashRunner.Weapon Weapon, ClashRunner.Shell Shell, int Rounds, double Phase)
    {
        /// <summary>What it has fired, by target.</summary>
        public readonly List<Fired> Fired = new();
    }

    sealed class Fired
    {
        public required Aim At;
        public int Rounds, Hits;
    }

    /// <summary>One beat.</summary>
    sealed class Step
    {
        readonly InteriorClash _of;
        readonly GroundInteriorRulesBlueprint _rules;
        readonly GroundClashRulesBlueprint _clash;
        readonly InteriorFight _fight;
        readonly InteriorBlasts? _blasts;
        readonly InteriorRoom[] _rooms;
        readonly InteriorPassage[] _passages;
        readonly Unit[] _units;
        readonly List<ClashEvent> _events;
        readonly ulong _seed;
        readonly int _beat;
        bool _coarse, _destroyed;

        public Step(InteriorClash of, InteriorFight fight, InteriorBlasts? blasts)
        {
            _of = of;
            (_rules, _clash, _fight, _blasts, _beat) = (of._rules, of._clash, fight, blasts, fight.Beat);
            _rooms = fight.Map.Rooms.ToArray();
            _passages = fight.Map.Passages.ToArray();
            _events = fight.Events.ToList();
            _coarse = fight.Coarse;
            _seed = SeedTree.Derive(fight.Seed, "interior-beat", _beat);
            _units = fight.Groups.Select((g, i) =>
            {
                var members = g.State.Members.SelectMany(m => Enumerable.Repeat(m, m.Count)).ToList();
                var unit = new Unit
                {
                    Start = g, Index = i, Room = g.Room, Charges = g.Charges, QuietBeats = g.QuietBeats, Surrendered = g.Surrendered, Withdrawn = g.State.Withdrawn,
                    Suppression = g.State.Suppression, Morale = g.State.Morale, Mood = g.State.Mood,
                    Pieces = members.Select(m => of._runner.PieceOf(m.DesignId, g.State.Techs)).ToArray(), Conditions = members.Select(m => m.Condition).ToArray(),
                    Sealed = members.Select(m => g.Suited || of.PartsOf(m.DesignId).Any(c => c.Sealed)).ToArray(),
                    Charge = g.State.Members.SelectMany(m => of.PartsOf(m.DesignId, g.State.Techs)).Select(c => c.Charge).OfType<GroundChargeBlueprint>().MaxBy(DamageOf)
                        ?? of._runner.Rules.Assault?.FieldCharge,
                    Ammo = new(g.State.Ammo.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal),
                    Random = new Pcg32Random(SeedTree.Derive(_seed, "group", g.State.Id)),
                };
                CountMembers(unit);
                return unit;
            }).ToArray();
        }

        /// <summary>The groups in the order this run goes through them.</summary>
        Unit InTurn(int i) => _units[_of._runner.Backwards ? _units.Length - 1 - i : i];

        static void CountMembers(Unit u) => u.Alive = Enumerable.Range(0, u.Conditions.Length).Where(m => (u.Conditions[m] & GroundCondition.Out) == 0).ToList();
        bool Suppressed(Unit u) => u.Suppression >= _clash.SuppressedAt;
        bool Pinned(Unit u) => u.Suppression >= _clash.PinnedAt;
        RoomAir AirOf(int room) => room == InteriorMap.Outside ? _fight.Map.OutsideAir : _rooms[room].Air;
        IEnumerable<InteriorPassage> Around(int room) => _passages.Where(p => p.RoomA == room || p.RoomB == room);
        IEnumerable<Unit> EnemiesIn(int room, int side) => _units.Where(e => e.InFight && e.Side != side && e.Room == room);
        bool EnemiesNear(Unit u) => EnemiesIn(u.Room, u.Side).Any() || Around(u.Room).Any(p => p.State != PassageState.Locked && EnemiesIn(p.Beyond(u.Room), u.Side).Any());
        double DamageOf(GroundChargeBlueprint charge) => _rules.DamagePerTntKg * charge.TntKg + _rules.DamagePerJetMm * charge.JetDepthMm;

        public InteriorFight Run()
        {
            foreach (var u in _units)
                if (u.Start.SetsAt >= 0 && u.InFight && u.Mood < GroupMood.Routing)
                    GoOff(u);
            foreach (var u in _units)
                CountMembers(u);

            for (int i = 0; i < _units.Length; i++)
                if (InTurn(i) is { InFight: true } u)
                    Decide(u);
            Act();
            Shoot();
            Breathe();
            foreach (var u in _units)
                Settle(u);
            return Closing();
        }

        /// <summary>One more wound of a member. It is out of the alive ones only from the next step on.</summary>
        ClashEvent Hurt(Unit u, int member, GroundCondition effect, Func<GroundCondition, GroundCondition, ClashEvent> tell)
        {
            var before = u.Conditions[member];
            var after = GroundConditions.Add(before, effect);
            double care = after != before && (before & GroundCondition.Out) == 0 ? CareFor(u, member) : 0;
            // Members change places from beat to beat, so the stream is one of this beat.
            if (care > 0)
                after = ClashState.Stabilise(after, care, true, SeedTree.Derive(SeedTree.Derive(_seed, "care", u.Id), "member", member), _clash.Care);
            u.Conditions[member] = after;
            double loss = ClashState.LossOf(before, after, _clash);
            u.Lost += loss;
            u.Spared += loss * care * _clash.Care.MostMoraleSavedByMedics;
            return tell(before, after);
        }

        /// <summary>As in a clash in the open. Only people fight inside, so mechanics have nothing to do there.</summary>
        double CareFor(Unit u, int member)
        {
            double CareOf(Unit of) => of.Alive.Where(m => (of != u || m != member) && GroundCare.Able(of.Pieces[m], of.Conditions[m])).Sum(m => of.Pieces[m].MedicalCare);
            var others = _units.Where(o => o != u && o.Side == u.Side && o.InFight && o.Mood < GroupMood.Routing).ToList();
            return GroundCare.InClash(CareOf(u), u.Alive.Count, others.Sum(CareOf), u.Alive.Count + others.Sum(o => o.Alive.Count), _clash.Care);
        }

        // ----- 1. charges -----

        /// <summary>The charges that a group has set in the beat before.</summary>
        void GoOff(Unit u)
        {
            var passage = _passages[u.Start.SetsAt];
            int far = passage.Beyond(u.Room), count = u.Start.Sets;
            double tnt = count * u.Charge!.TntKg, left = Math.Max(0, passage.HitPoints - count * DamageOf(u.Charge));
            u.Charges -= count;
            var way = far == InteriorMap.Outside ? passage.AtM - _rooms[u.Room].CentreM : _rooms[far].CentreM - passage.AtM;
            var damage = OnTheShip(new InteriorBlast(passage.AtM, way.Length > 1e-6 ? way.Normalized() : Vec3d.Fore, tnt, u.Charge.JetDepthMm, u.Charge.JetDiameterMm));
            bool breached = left <= 0 || passage.LeadsOutside && damage != null && damage.Breaches.Any(b => b.AreaM2 >= _rules.LeastHoleM2);
            // One that another group's charges have breached just now stays as it is.
            if (passage.State != PassageState.Breached)
                _passages[passage.Id] = !breached ? passage with { HitPoints = left } : passage with
                {
                    HitPoints = 0, State = PassageState.Breached,
                    AreaM2 = passage.Kind == PassageKind.Door ? passage.AreaM2 : Math.Min(passage.AreaM2, Math.Max(_rules.LeastHoleM2, _rules.HoleM2PerTntKg * tnt)),
                };
            _events.Add(new ChargesWentOff(_beat, u.Id, passage.Id, far, tnt, breached));
            Blast(u, far, breached ? tnt : 0);
        }

        /// <summary>What charges do to the ship itself, and the holes they leave in its hull and rooms; null in a building.</summary>
        InteriorBlastDamage? OnTheShip(InteriorBlast blast)
        {
            if (_blasts == null || _destroyed)
                return null;
            var damage = _blasts(blast);
            foreach (var hole in damage.Breaches)
            {
                var room = _rooms.MinBy(r => (new Vec3d(r.CentreM.X, r.CentreM.Y, 0) - new Vec3d(hole.PositionM.X, hole.PositionM.Y, 0)).Length)!;
                _rooms[room.Id] = room with { LeakM2 = room.LeakM2 + hole.AreaM2 };
            }
            // Nothing holds the doors of a component that is gone.
            foreach (var room in _rooms.Where(r => damage.SlotsLost.Contains(r.SlotId)))
                foreach (var door in Around(room.Id).Where(p => p.Kind == PassageKind.Door).ToList())
                    _passages[door.Id] = door with { State = PassageState.Breached, HitPoints = 0 };
            _destroyed |= damage.ShipDestroyed;
            return damage;
        }

        /// <summary>A blast in a room, on friend and enemy alike.</summary>
        /// <param name="tntKg">0 when only the noise and the shock come through the wall.</param>
        void Blast(Unit by, int room, double tntKg)
        {
            foreach (var u in _units.Where(e => e.InFight && e.Room == room))
            {
                // Fire counts at the end of the beat, but this keeps their heads down at once.
                u.Suppression = Math.Min(100, u.Suppression + _rules.ChargeSuppression);
                u.ShotAt = true;
            }
            if (room == InteriorMap.Outside || tntKg <= 0)
                return;
            _rooms[room] = _rooms[room] with { Damage = Math.Min(100, _rooms[room].Damage + _rules.WreckedPerTntKgPerM3 * tntKg / _rooms[room].VolumeM3) };
            double reach = _clash.Strike.LethalMPerCubeRootKg * Math.Cbrt(tntKg), floor = _rooms[room].VolumeM3 / _rules.RoomHeightM;
            double chance = Math.Min(1, Math.PI * reach * reach / floor) * (1 - _rooms[room].Cover);
            foreach (var u in _units.Where(e => e.InFight && e.Room == room))
            {
                foreach (int m in u.Alive)
                    if ((u.Conditions[m] & GroundCondition.Out) == 0 && by.Random.NextDouble() < chance)
                        _events.Add(Hurt(u, m, by.Random.NextDouble() < _rules.ChargeOutShare ? GroundCondition.Out : GroundCondition.CrewHurt,
                            (before, after) => new MemberHit(_beat, u.Id, by.Id, "", u.Pieces[m].Id, before, after)));
            }
            var air = _rooms[room].Air;
            double fireChance = air.OxygenKPa < _rules.FireNeedsOxygenKPa ? 0
                : air.VolatileKPa > 0 ? Math.Max(_rules.ChargeFireChance, _rules.VolatileChargeFireChance)
                : _rules.ChargeFireChance;
            if (by.Random.NextDouble() < fireChance)
                _rooms[room] = _rooms[room] with { Fire = Math.Max(_rooms[room].Fire, _rules.ChargeFire) };
        }

        // ----- 2. what each group does -----

        void Decide(Unit u)
        {
            if (u.Mood >= GroupMood.Routing)
            {
                Flee(u);
                return;
            }
            if (Pinned(u) || EnemiesIn(u.Room, u.Side).Any())
                return;
            if (!u.AllSealed && InteriorAtmosphere.Danger(AirOf(u.Room), _rules) is var danger && danger >= _rules.BadAirOutChance)
            {
                var better = Around(u.Room).Where(p => p.LetsThrough(u.Side) && (u.Side == 0 || !p.LeadsOutside) && !EnemiesIn(p.Beyond(u.Room), u.Side).Any())
                    .MinBy(p => InteriorAtmosphere.Danger(AirOf(p.Beyond(u.Room)), _rules));
                if (better != null && InteriorAtmosphere.Danger(AirOf(better.Beyond(u.Room)), _rules) < danger)
                {
                    u.GoesThrough = better.Id;
                    return;
                }
            }

            var goals = _rooms.Where(r => r.Objective && (u.Side == 0 ? r.HeldBy == 1 : r.HeldBy == 0 || EnemiesIn(r.Id, 1).Any())).Select(r => r.Id).ToHashSet();
            if (goals.Count == 0 || goals.Contains(u.Room))
                return;
            if (Way(u, goals, blow: true) is not { } way)
            {
                if (u.Side == 0 && !EnemiesNear(u))
                    GoHome(u, "it cannot get any further");
                return;
            }
            var next = way.First;
            if (Suppressed(u) || u.Mood != GroupMood.Steady)
                return;
            int beyond = next.Beyond(u.Room);
            if (!next.LetsThrough(u.Side))
            {
                if (u.Charges > 0)
                    (u.SetsAt, u.Sets) = (next.Id, Math.Min(u.Charges, Needed(u, next)));
                return;
            }
            var enemies = EnemiesIn(beyond, u.Side).ToList();
            int friends = _units.Where(f => f.InFight && f.Side == u.Side && f.Room == u.Room && f.Mood == GroupMood.Steady && !Suppressed(f)).Sum(f => f.Alive.Count);
            if (enemies.Count == 0 || enemies.All(Suppressed) || friends >= _rules.StormAtStrength * enemies.Sum(e => e.Alive.Count))
                u.GoesThrough = next.Id;
            // What they came for they want whole.
            else if (u.Charge != null && u.Charges > way.Charges && (beyond == InteriorMap.Outside || !_rooms[beyond].Objective))
                u.Throws = next.Id;
            else
                u.Opens = next.Id;
        }

        int Needed(Unit u, InteriorPassage passage) => Math.Max(1, (int)Math.Ceiling(passage.HitPoints / DamageOf(u.Charge!)));

        /// <summary>
        /// The shortest way of a group to one of these rooms: its first passage, and the charges it takes. A wall or a locked door counts for
        /// more the more charges it takes, of all that the side has, and the wall of an objective for more yet: behind it is what they came
        /// for. Nobody without a suit goes into bad air.
        /// </summary>
        (InteriorPassage First, int Charges)? Way(Unit u, HashSet<int> goals, bool blow)
        {
            var side = _units.Where(f => f.InFight && f.Side == u.Side && f.Mood < GroupMood.Routing && f.Charge != null && f.Charges > 0).ToList();
            var best = new Dictionary<int, (int Cost, int Charges, InteriorPassage? First)> { [u.Room] = (0, 0, null) };
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (var p in _passages)
                    foreach (var (from, to) in new[] { (p.RoomA, p.RoomB), (p.RoomB, p.RoomA) })
                    {
                        if (!best.TryGetValue(from, out var at) || to == InteriorMap.Outside && u.Side == 1)
                            continue;
                        if (!u.AllSealed && InteriorAtmosphere.Danger(AirOf(to), _rules) >= _rules.BadAirOutChance)
                            continue;
                        int charges = 0;
                        if (!p.LetsThrough(u.Side))
                        {
                            if (!blow || u.Side == 1 || side.Count == 0)
                                continue;
                            charges = side.Min(f => Needed(f, p));
                            if (at.Charges + charges > side.Sum(f => f.Charges))
                                continue;
                        }
                        int cost = at.Cost + 1 + 2 * charges + (charges > 0 && p.Kind == PassageKind.Bulkhead && goals.Contains(to) ? _rules.ObjectiveWallCost : 0);
                        if (!best.TryGetValue(to, out var known) || cost < known.Cost)
                        {
                            best[to] = (cost, at.Charges + charges, at.First ?? p);
                            changed = true;
                        }
                    }
            }
            var reached = goals.Where(best.ContainsKey).OrderBy(g => best[g].Cost).ThenBy(g => g).ToList();
            return reached.Count > 0 && best[reached[0]] is { First: { } first } way ? (first, way.Charges) : null;
        }

        /// <summary>Attackers run for the way out; defenders for a room without enemies. Those who are broken, or have an enemy in the room and no way out, surrender.</summary>
        void Flee(Unit u)
        {
            if (u.Side == 0 && (u.Room == InteriorMap.Outside || Way(u, new HashSet<int> { InteriorMap.Outside }, blow: false) != null))
            {
                GoHome(u, u.Mood == GroupMood.Broken ? "it is broken" : null);
                return;
            }
            if (!EnemiesNear(u))
                return;
            var away = Around(u.Room).FirstOrDefault(p => p.LetsThrough(u.Side) && !p.LeadsOutside && !EnemiesIn(p.Beyond(u.Room), u.Side).Any()
                && (u.AllSealed || InteriorAtmosphere.Danger(AirOf(p.Beyond(u.Room)), _rules) < _rules.BadAirOutChance));
            if (u.Mood == GroupMood.Broken || away == null && EnemiesIn(u.Room, u.Side).Any())
                u.GivesIn = true;
            else if (away != null)
                u.GoesThrough = away.Id;
        }

        /// <summary>One room nearer to the outside. Whoever has a <paramref name="reason"/> to give up is gone once there.</summary>
        void GoHome(Unit u, string? reason)
        {
            if (u.Room == InteriorMap.Outside)
                u.GivesUp = reason;
            else if (Way(u, new HashSet<int> { InteriorMap.Outside }, blow: false) is { } way)
                u.GoesThrough = way.First.Id;
        }

        /// <summary>What the groups have decided, all together.</summary>
        void Act()
        {
            var openedBy = new HashSet<int>();
            foreach (var u in _units)
            {
                if (u.GivesIn)
                {
                    u.Surrendered = true;
                    _events.Add(new GroupSurrendered(_beat, u.Id, u.Room));
                }
                if (u.GivesUp != null)
                {
                    u.Withdrawn = true;
                    _events.Add(new GroupWithdrew(_beat, u.Id, u.GivesUp));
                }
                // One group of a side is enough at a door.
                if (u.SetsAt >= 0 && _units.Any(o => o.Index < u.Index && o.Side == u.Side && o.SetsAt == u.SetsAt))
                    u.SetsAt = -1;
                if (u.SetsAt >= 0)
                    _events.Add(new ChargesSet(_beat, u.Id, u.SetsAt, u.Sets));
                foreach (int door in new[] { u.Opens, u.Throws, u.GoesThrough }.Where(d => d >= 0))
                    openedBy.Add(door);
            }
            // Between unequal pressures it shuts again behind whoever went through, before the air gets far.
            foreach (int door in openedBy)
                if (_passages[door].State == PassageState.Closed)
                    _passages[door] = _passages[door] with { State = PassageState.Open };

            foreach (var u in _units.Where(u => u.Throws >= 0))
            {
                int room = _passages[u.Throws].Beyond(u.Room);
                u.Charges--;
                if (room != InteriorMap.Outside)
                    OnTheShip(new InteriorBlast(_rooms[room].CentreM, Vec3d.Fore, u.Charge!.TntKg, 0, 0));    // nobody aims its jet
                _events.Add(new ChargesWentOff(_beat, u.Id, -1, room, u.Charge!.TntKg, false));
                Blast(u, room, u.Charge.TntKg);
            }
            foreach (var u in _units)
                CountMembers(u);

            // Of two sides that go for the same doorway the defenders stay where they are.
            var goes = _units.Where(u => u.GoesThrough >= 0 && u.InFight && !(u.Side == 1 && _units.Any(o => o.Side == 0 && o.GoesThrough == u.GoesThrough))).ToList();
            foreach (var u in goes)
            {
                int from = u.Room;
                u.Room = _passages[u.GoesThrough].Beyond(from);
                u.Moved = true;
                _events.Add(new GroupEnteredRoom(_beat, u.Id, from, u.Room, u.GoesThrough));
            }
        }

        // ----- 3. shooting -----

        /// <summary>
        /// All fire at once: whoever was alive before the first round fires all of theirs, also when they are put out meanwhile. The rounds
        /// of every gun are spread evenly over the beat, and each goes to somebody who still stands when its turn comes. So the kills go to
        /// those whose rounds come first, whatever the ids of their groups.
        /// </summary>
        void Shoot()
        {
            foreach (var u in _units)
                u.Standing = u.Alive.ToList();
            // Who chooses a target after others sees whom they have chosen, so the order is drawn anew for each beat.
            var volleys = new List<Volley>();
            foreach (var u in Enumerable.Range(0, _units.Length).Select(InTurn).OrderBy(u => SeedTree.Derive(_seed, "fire", u.Id)).ThenBy(u => u.Id).ToList())
            {
                TakeAim(u);
                volleys.AddRange(u.Volleys);
            }
            var hits = new List<ClashEvent>();
            foreach (var (volley, _) in volleys.SelectMany(v => Enumerable.Range(0, v.Rounds).Select(i => (Volley: v, At: (i + v.Phase) / v.Rounds))).OrderBy(r => r.At))
            {
                var u = volley.By;
                // The rest is for others in the same room; when nobody stands there any more, it is not fired.
                if (u.Aim is { Target.Standing.Count: 0 } done)
                    AimAt(u, EnemiesIn(done.Target.Room, u.Side).Select(e => (e, done.Door)));
                if (u.Aim != null)
                    FireRound(volley, u.Aim, hits);
            }
            foreach (var u in _units)
                foreach (var volley in u.Volleys)
                {
                    var round = volley.Shell.Round;
                    u.Ammo[round.UniqueID] += volley.Rounds - volley.Fired.Sum(f => f.Rounds);
                    foreach (var fired in volley.Fired)
                    {
                        var at = fired.At;
                        var shot = new GroupFired(_beat, u.Id, at.Target.Id, round.UniqueID, fired.Rounds, fired.Hits, at.RangeM, at.Aspect, GroundExposure.Open,
                            round.MuzzleSpeedMs, fired.Rounds * volley.Weapon.Gun.SuppressionPerRound * round.SuppressionShare * _clash.SuppressionScale) { BeamShare = round.Beam != null ? at.Through : null };
                        _events.Add(shot);
                        at.Target.Incoming += shot.Suppression;
                        at.Target.ShotAt = true;
                    }
                }
            _events.AddRange(hits);
        }

        /// <summary>Of these, the one that the fewest shoot at for each who still stands; of equals one by chance, a large group sooner than a small one.</summary>
        void AimAt(Unit u, IEnumerable<(Unit Unit, InteriorPassage? Door)> targets)
        {
            static double Load(Unit e) => (double)e.AimedAtBy / e.Standing.Count;
            u.Aim = null;
            var standing = targets.Where(t => t.Unit.Standing.Count > 0).ToList();
            if (standing.Count == 0)
                return;
            double least = standing.Min(t => Load(t.Unit));
            standing.RemoveAll(t => Load(t.Unit) > least);
            double pick = u.Random.NextDouble() * standing.Sum(t => t.Unit.Standing.Count);
            var (target, door) = standing.First(t => (pick -= t.Unit.Standing.Count) < 0);
            target.AimedAtBy += u.Shooters;

            double cover = target.Room == InteriorMap.Outside ? 0 : _rooms[target.Room].Cover;
            double smoke = Math.Max(AirOf(u.Room).Smoke, AirOf(target.Room).Smoke) / 100;
            double chance = _rules.HitChance * (target.Moved ? _rules.EnteringExposure : 1 - cover) * (1 - (1 - _rules.SmokeHitShare) * smoke)
                * (Pinned(target) ? _clash.PinnedPersonExposure : 1);
            // In one room they are all among each other, so a hit comes from any side: a quarter from the front, a quarter from behind. Those
            // who fight somebody in their own room have their side to whoever shoots in from another.
            bool turned = EnemiesIn(target.Room, target.Side).Any();
            var views = door == null ? new[] { 0, 3, 2, 2 } : new[] { turned ? 2 : 0 };
            double range = door == null ? 0 : u.Room == InteriorMap.Outside || target.Room == InteriorMap.Outside ? (_rooms[Math.Max(u.Room, target.Room)].CentreM - door.AtM).Length
                : (_rooms[u.Room].CentreM - _rooms[target.Room].CentreM).Length;
            double crowded = target.Room == InteriorMap.Outside ? 1 : Math.Max(1, FootprintM2 * _rules.RoomHeightM / _rooms[target.Room].VolumeM3);
            u.Aim = new Aim(target, door, range, chance, GroundBeams.Through(100 * smoke, _clash.Smoke), views, crowded, target.Moved ? 1 : 1 - cover,
                door == null || turned ? GroundAspect.Side : GroundAspect.Front);
        }

        // A shell that bursts does so among those it is fired at, and only they are hit: whoever shoots takes care where friends are, so
        // nobody blasts their own side, as a thrown charge can. What it does to a group spread over its footprint in the open, it does
        // to one crowded together on the floor of a room, and the walls add to the blast alone (GroundBursts).
        double FootprintM2 => Math.PI * _clash.Strike.FootprintM * _clash.Strike.FootprintM;

        double FragmentChance(GroundBurstBlueprint burst, ClashRunner.Piece piece, Aim aim)
            => Math.Min(1, burst.HitsPerM2 * aim.Crowded * piece.FrontM2 * aim.Shown * (Pinned(aim.Target) ? _clash.PinnedPersonExposure : 1));

        double BlastChance(GroundBurstBlueprint burst, Aim aim)
        {
            double radius = GroundBursts.BlastRadiusM(burst, _clash);
            return Math.Min(1, _clash.Strike.DirectBlastShare * Math.PI * radius * radius / FootprintM2 * aim.Crowded * aim.Shown
                * (aim.Target.Room == InteriorMap.Outside ? 1 : GroundBursts.EnclosedBlast(_rooms[aim.Target.Room].VolumeM3, _rules)));
        }

        /// <summary>What smoke does to a laser comes on top of what it does to whoever aims.</summary>
        double HitChance(ClashRunner.Shell shell, Aim aim) => aim.Chance * (shell.Round.Beam != null ? GroundBeams.HitShare(aim.Through, _of._runner.Rules.SpeedBands) : 1);

        /// <summary>What one round can be expected to do to the target, on the scale of a duel's worth: 1 for each one it takes out. Without a roll.</summary>
        double Worth(ClashRunner.Shell shell, Aim aim)
        {
            double Mean(ClashRunner.Shell with, ClashRunner.Piece piece, int band) => aim.Views.Average(view => _of._runner.DuelOf(with, piece).Worth[view, band]);
            int band = shell.Round.Beam != null ? GroundBeams.Band(aim.Through, _of._runner.Rules.SpeedBands, 0.5) : 0;
            double worth = 0;
            foreach (var members in aim.Target.Standing.GroupBy(m => aim.Target.Pieces[m]))
            {
                var piece = members.Key;
                int count = members.Count();
                worth += HitChance(shell, aim) * count / aim.Target.Standing.Count * Mean(shell, piece, band) * ClashState.PelletsOn(shell.Round, piece.FrontM2 * aim.Shown, aim.RangeM);
                if (shell.Fragment != null)
                    worth += count * (FragmentChance(shell.Round.Burst!, piece, aim) * Mean(shell.Fragment, piece, 0) + BlastChance(shell.Round.Burst!, aim) * (1 + _rules.ChargeOutShare) / 2);
            }
            return worth;
        }

        /// <summary>Whom a group fires at first, and with what. The rounds are taken from its ammunition; what is not fired comes back.</summary>
        void TakeAim(Unit u)
        {
            if (!u.InFight || u.Mood >= GroupMood.Routing || u.SetsAt >= 0 || u.Throws >= 0)
                return;
            var targets = EnemiesIn(u.Room, u.Side).Select(e => (Unit: e, Door: (InteriorPassage?)null)).ToList();
            if (targets.Count == 0)
                foreach (var p in Around(u.Room).Where(p => p.IsOpen).OrderByDescending(p => p.AreaM2))
                    foreach (var e in EnemiesIn(p.Beyond(u.Room), u.Side))
                        if (targets.All(t => t.Unit != e))
                            targets.Add((e, p));
            // Whoever has no rounds does not count as shooting at the target.
            bool Loaded(ClashRunner.Shell s) => s.Round.Smoke <= 0 && u.Ammo.GetValueOrDefault(s.Round.UniqueID) > 0;
            var shooters = u.Alive.Where(m => (u.Conditions[m] & GroundCondition.WeaponOut) == 0 && u.Pieces[m].Weapons.Any(w => !w.Gun.Indirect && w.Shells.Any(Loaded))).ToList();
            if (targets.Count == 0 || shooters.Count == 0)
                return;
            u.Shooters = shooters.Count;
            AimAt(u, targets);
            var aim = u.Aim!;
            if (aim.Door != null)
            {
                shooters = shooters.Take(Math.Max(1, (int)(_rules.ShootersPerM2 * aim.Door.AreaM2))).ToList();
                aim.Target.AimedAtBy += shooters.Count - u.Shooters;
                u.Shooters = shooters.Count;
            }

            double share = (Pinned(u) ? _clash.PinnedFireShare : Suppressed(u) ? _clash.SuppressedFireShare : 1) * (u.Moved ? _clash.MovingFireShare : 1)
                * (u.Mood == GroupMood.Shaken ? _clash.ShakenFireShare : 1);
            foreach (var same in shooters.GroupBy(m => u.Pieces[m]))
                foreach (var weapon in same.Key.Weapons.Where(w => !w.Gun.Indirect))
                {
                    var left = weapon.Shells.Where(Loaded).ToList();
                    if (left.Count == 0)
                        continue;
                    // The one that can be expected to do most here; of equals the first.
                    var shell = left.Count == 1 ? left[0] : left.MaxBy(s => Worth(s, aim))!;
                    double wanted = same.Count() * weapon.Gun.RoundsPerBeat * _rules.FireRateFactor * _rules.BeatSeconds / (_clash.BeatMinutes * 60) * share;
                    int rounds = Math.Min((int)(wanted + u.Random.NextDouble()), u.Ammo[shell.Round.UniqueID]);
                    if (rounds <= 0)
                        continue;
                    u.Ammo[shell.Round.UniqueID] -= rounds;
                    u.Volleys.Add(new Volley(u, weapon, shell, rounds, u.Random.NextDouble()));
                }
        }

        void FireRound(Volley volley, Aim aim, List<ClashEvent> hits)
        {
            var (u, target, shell, round) = (volley.By, aim.Target, volley.Shell, volley.Shell.Round);
            if (volley.Fired.Count == 0 || volley.Fired[^1].At != aim)
                volley.Fired.Add(new Fired { At = aim });
            var fired = volley.Fired[^1];
            fired.Rounds++;

            void Harm(int member, GroundCondition effect, HitShot? shot)
            {
                fired.Hits++;
                hits.Add(Hurt(target, member, effect, (before, after) => new MemberHit(_beat, target.Id, u.Id, round.UniqueID, target.Pieces[member].Id, before, after) { Shot = shot }));
                if ((target.Conditions[member] & GroundCondition.Out) != 0)
                    target.Standing.Remove(member);
            }
            void Hit(ClashRunner.Shell with, int member, int band, bool aimed = false)
            {
                var duel = _of._runner.DuelOf(with, target.Pieces[member]);
                _coarse |= duel.Coarse;
                var row = duel.Rows[aim.Views.Length == 1 ? aim.Views[0] : aim.Views[u.Random.Next(aim.Views.Length)], band];
                // The pellets of a cartridge of buckshot hit the same man.
                int pellets = aimed && round.Pellets > 1 ? (int)(ClashState.PelletsOn(round, target.Pieces[member].FrontM2 * aim.Shown, aim.RangeM) + u.Random.NextDouble()) : 1;
                for (int i = 0; i < pellets; i++)
                {
                    var (effect, shot) = row.DrawShot(u.Random.NextDouble());
                    Harm(member, effect, new HitShot(with.Round.UniqueID, row.Aspect, row.Exposure, band, shot, effect));
                }
            }

            if (u.Random.NextDouble() < HitChance(shell, aim))
                Hit(shell, target.Standing[u.Random.Next(target.Standing.Count)], round.Beam != null ? GroundBeams.Band(aim.Through, _of._runner.Rules.SpeedBands, u.Random.NextDouble()) : 0, aimed: true);
            if (shell.Fragment == null)
                return;
            // The burst can catch everybody who still stands, each by a fragment and by the blast.
            double blast = BlastChance(round.Burst!, aim);
            foreach (int member in target.Standing.ToList())
            {
                if (u.Random.NextDouble() < FragmentChance(round.Burst!, target.Pieces[member], aim))
                    Hit(shell.Fragment, member, 0);
                if ((target.Conditions[member] & GroundCondition.Out) == 0 && u.Random.NextDouble() < blast)
                    Harm(member, u.Random.NextDouble() < _rules.ChargeOutShare ? GroundCondition.Out : GroundCondition.CrewHurt, null);
            }
        }

        // ----- 4. air and fire -----

        void Breathe()
        {
            var before = _rooms.Select(r => r.Air.PressureKPa).ToArray();
            var after = InteriorAtmosphere.After(_fight.Map with { Rooms = _rooms, Passages = _passages }, _rules.BeatSeconds, _rules);
            for (int i = 0; i < _rooms.Length; i++)
            {
                double burnt = _rules.WreckedPerFireMinute * _rooms[i].Fire / 100 * _rules.BeatSeconds / 60;
                _rooms[i] = after.Rooms[i] with { Damage = Math.Min(100, _rooms[i].Damage + burnt), Burnt = _rooms[i].Burnt + burnt };
            }
            after.Passages.ToArray().CopyTo(_passages, 0);
            foreach (var u in _units)
            {
                CountMembers(u);
                if (!u.InFight)
                    continue;
                double danger = InteriorAtmosphere.Danger(AirOf(u.Room), _rules), burns = 0;
                if (u.Room != InteriorMap.Outside)
                {
                    u.Incoming += _rules.WindSuppression * Math.Min(1, Math.Abs(_rooms[u.Room].Air.PressureKPa - before[u.Room]) / 100);
                    burns = _rules.FireHurtChance * _rooms[u.Room].Fire / 100;
                }
                var random = new Pcg32Random(SeedTree.Derive(_seed, "air", u.Id));
                foreach (int m in u.Alive)
                {
                    double chance = !u.Sealed[m] ? danger : (u.Conditions[m] & GroundCondition.CrewHurt) != 0 ? danger * _rules.HoledSuitShare : 0;
                    ClashEvent Tell(bool byFire, GroundCondition was, GroundCondition now) => new MemberStricken(_beat, u.Id, u.Room, u.Pieces[m].Id, byFire, was, now);
                    if (random.NextDouble() < chance)
                        _events.Add(Hurt(u, m, GroundCondition.Out, (was, now) => Tell(false, was, now)));
                    else if (random.NextDouble() < burns)
                        _events.Add(Hurt(u, m, GroundCondition.CrewHurt, (was, now) => Tell(true, was, now)));
                }
            }
        }

        // ----- 5. suppression, morale, and who has what -----

        void Settle(Unit u)
        {
            if (!u.Start.InFight)
                return;
            CountMembers(u);
            u.QuietBeats = u.ShotAt ? 0 : u.QuietBeats + 1;
            u.Suppression = Math.Clamp(u.Suppression + u.Incoming - (u.ShotAt ? 0 : _clash.SuppressionFallPerQuietBeat), 0, 100);
            double morale = u.Lost > 0 ? -(1 - u.Spared / u.Lost) * ClashState.MoraleOfLosses(u.Lost / u.Pieces.Length, _clash) : 0;
            if (Pinned(u))
                morale -= _clash.MoralePerPinnedBeat;
            else if (Suppressed(u))
                morale -= _clash.MoralePerSuppressedBeat;
            else if (u.Mood == GroupMood.Routing)
                morale += u.QuietBeats >= _clash.RallyQuietBeats ? _clash.MoralePerRallyBeat : 0;
            else if (!u.ShotAt)
                morale += _clash.MoralePerQuietBeat;
            u.Morale = GroundRations.AfterRest(u.Morale, Math.Clamp(u.Morale + morale, 0, 100), u.Start.State.HungryDays, _of._runner.Rules.Battle);
            u.Mood = ClashState.MoodOf(u.Mood, u.Morale, u.Pieces.Length - u.Alive.Count, u.Pieces.Length, _clash);
            var state = u.Start.State;
            if ((u.Suppression, u.Morale, u.Mood) != (state.Suppression, state.Morale, state.Mood))
                _events.Add(new GroupPressed(_beat, u.Id, u.Suppression, u.Morale, state.DugIn, u.Mood));
        }

        InteriorFight Closing()
        {
            foreach (var room in _rooms.ToList())
            {
                var there = _units.Where(u => u.InFight && u.Room == room.Id && u.Mood < GroupMood.Routing).ToList();
                if (there.Count == 0 || there.Any(u => u.Side != there[0].Side) || there[0].Side == room.HeldBy)
                    continue;
                _rooms[room.Id] = room with { HeldBy = there[0].Side };
                _events.Add(new RoomTaken(_beat, there[0].Id, there[0].Side, room.Id));
            }
            var outcome = _destroyed ? InteriorOutcome.Destroyed
                : _rooms.Where(r => r.Objective).All(r => r.HeldBy == 0) ? InteriorOutcome.Captured
                : _beat + 1 >= _rules.MostBeats || !_units.Any(u => u.Side == 0 && u.InFight && u.Mood < GroupMood.Broken) ? InteriorOutcome.Held
                : InteriorOutcome.Undecided;
            return _fight with
            {
                Beat = _beat + 1, Map = _fight.Map with { Rooms = _rooms, Passages = _passages }, Events = _events, Outcome = outcome, Coarse = _coarse,
                Groups = _units.Select(u => u.Start with
                {
                    Room = u.Room, Charges = u.Charges, SetsAt = u.SetsAt, Sets = u.SetsAt >= 0 ? u.Sets : 0, QuietBeats = u.QuietBeats, Surrendered = u.Surrendered,
                    State = u.Start.State with
                    {
                        Members = u.Pieces.Zip(u.Conditions).GroupBy(m => (m.First.Id, m.Second)).OrderBy(m => m.Key.Id, StringComparer.Ordinal).ThenBy(m => m.Key.Second)
                            .Select(m => new GroupMembers(m.Key.Id, m.Key.Second, m.Count())).ToList(),
                        Suppression = u.Suppression, Morale = u.Morale, Mood = u.Mood, Ammo = u.Ammo, Withdrawn = u.Withdrawn,
                    },
                }).ToList(),
            };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The aircraft over a clash, each sortie at a place over the map and in a layer of the air. One that attacks the ground waits near by for
/// somebody to call it in, runs in through fighters and the fire of the anti-aircraft guns, attacks once and goes home. Fighters and scouts
/// circle over the battlefield until their time is up: fighters meet the enemy's aircraft, and scouts watch the ground
/// (<see cref="SpottedFromAir"/>). Each air group has random streams of its own for each beat.
/// </summary>
internal sealed partial class ClashState
{
    sealed class Flight
    {
        public required ClashAir Air;
        public required ClashRunner.Piece[] Pieces;
        public required GroundCondition[] Conditions;
        public required GroundAirRole Role;
        public required GroundAirBand Band;
        /// <summary>Where one that circles is, and where it was a beat before.</summary>
        public Vec2d At, From;
        /// <summary>It has met other aircraft in this beat, and meets no more.</summary>
        public bool Fought;
        /// <summary>What its base still holds for it, and what the sortie that is out has aboard.</summary>
        public SortedDictionary<string, int> Store = new(StringComparer.Ordinal), Aboard = new(StringComparer.Ordinal);
        public int Sorties, NextBeat;
        /// <summary>The beat in which the sortie that is out came, or null when none is.</summary>
        public int? Since;

        /// <summary>Those of the sortie that is out: one that has lost its weapons stays at home the next time.</summary>
        public int[]? Out;

        public IEnumerable<int> Flying => (Out ?? Enumerable.Range(0, Pieces.Length)).Where(m => (Conditions[m] & GroundCondition.Out) == 0);
        public IEnumerable<int> Armed => Flying.Where(m => Usable(Conditions[m]));
        /// <summary>It is over the battlefield, and stays there.</summary>
        public bool Circles => Role != GroundAirRole.Strike && Since != null && Flying.Any();
    }

    readonly Flight[] _flights;

    Flight FlightOf(ClashAir air)
    {
        var members = air.Group.Members.SelectMany(m => Enumerable.Repeat((Piece: _runner.PieceOf(m.DesignId, air.Group.Techs), m.Condition), m.Count)).ToList();
        var (role, band) = GroundFlight.TaskOf(air.Group.Members.Select(m => m.DesignId), _runner.Data);
        var flight = new Flight { Air = air, Role = role, Band = band, Pieces = members.Select(m => m.Piece).ToArray(), Conditions = members.Select(m => m.Condition).ToArray(), NextBeat = air.ArrivesAtBeat };
        foreach (var (what, count) in air.Group.Ammo)
            flight.Store[what] = count;
        return flight;
    }

    static ClashAirResult ResultOf(Flight f)
    {
        // The clash ends while the last sortie may still be waiting: it lands with what it has aboard.
        foreach (var (round, rounds) in f.Aboard)
            f.Store[round] = f.Store.GetValueOrDefault(round) + rounds;
        return new(f.Air.Id, f.Air.Side, f.Air.Name, f.Air.Group, f.Air.Group with
        {
            Members = f.Pieces.Zip(f.Conditions).GroupBy(m => (m.First.Id, m.Second)).OrderBy(m => m.Key.Id, StringComparer.Ordinal).ThenBy(m => m.Key.Second)
                .Select(m => new GroupMembers(m.Key.Id, m.Key.Second, m.Count())).ToList(),
            Ammo = f.Store,
        }, f.Sorties) { Role = f.Role };
    }

    /// <summary>What the sorties do in this beat.</summary>
    void Fly(ulong beatSeed)
    {
        if (_flights.Length == 0 || _runner.Rules.Air is not { } rules)
            return;
        foreach (var f in _flights)
        {
            f.Fought = false;
            if (f.Since == null && _beat >= f.NextBeat && f.Sorties < f.Air.MostSorties)
                TakeOff(f);
        }
        foreach (var f in _flights.Where(f => f.Circles))
            Circle(f, rules);
        foreach (var f in _flights)
            if (Hunts(f))
                Patrol(f, rules, new Pcg32Random(SeedTree.Derive(beatSeed, "patrol", f.Air.Id)));
        foreach (var f in _flights.Where(f => f.Circles).ToList())
            Stay(f, rules, new Pcg32Random(SeedTree.Derive(beatSeed, "loiter", f.Air.Id)));
        foreach (var f in _flights)
        {
            if (f.Role != GroundAirRole.Strike || f.Since == null)
                continue;
            if (AirCall(f) is not { } call)
            {
                if (_beat - f.Since >= rules.StationBeats)
                    GoHome(f, attacked: false);
                continue;
            }
            var random = new Pcg32Random(SeedTree.Derive(beatSeed, "air", f.Air.Id));
            var run = Direction(f.Air.FromDeg);
            _events.Add(new SortieMoved(_beat, f.Air.Id, call.Target.At + run * rules.RunM, call.Target.At, f.Band));
            if (MeetsFighters(f, call.Target.At + run * rules.RunM, rules, beatSeed) && Intercept(f, call.Target, run, rules, random))
                Attack(f, call.Target, call.Observer, run, rules, random);
            else
                GoHome(f, attacked: false);
        }
        // Whoever has fighters there now, with something to fire.
        bool Has(int side) => _flights.Any(f => f.Air.Side == side && f.Role == GroundAirRole.Fighter && f.Circles);
        var superiority = Has(0) == Has(1) ? ((int?)null, Has(0)) : (Has(0) ? 0 : 1, false);
        if (superiority != _superiority)
            _events.Add(new AirSuperiority(_beat, superiority.Item1, superiority.Item2));
        _superiority = superiority;
    }

    /// <summary>As the events so far tell it (<see cref="AirSuperiority"/>).</summary>
    (int? Side, bool Contested) _superiority;

    static double HeightM(GroundAirRulesBlueprint rules, GroundAirBand band) => rules.Bands[(int)band].HeightM;

    // ----- over the battlefield -----

    /// <summary>One more beat on its circle round the objective, that of fighters a little on their own side of it. It joins it from where it came.</summary>
    void Circle(Flight f, GroundAirRulesBlueprint rules)
    {
        var from = Direction(f.Air.FromDeg);
        var centre = _setup.ObjectiveM + from * (f.Role == GroundAirRole.Fighter ? rules.PatrolBackM : 0);
        f.From = _beat == f.Since ? centre + from * rules.RunM : f.At;
        f.At = centre + Direction(f.Air.FromDeg + rules.LoiterTurnDeg * (_beat - f.Since!.Value)) * rules.LoiterM;
        _events.Add(new SortieMoved(_beat, f.Air.Id, f.From, f.At, f.Band));
    }

    /// <summary>It is free to fight other aircraft, and has something for it.</summary>
    static bool Hunts(Flight f) => f.Role == GroundAirRole.Fighter && f.Circles && !f.Fought && HasForAir(f);

    static bool HasForAir(Flight f) => f.Armed.Any(m => f.Pieces[m].Weapons.Any(w => w.Gun.AirToAirRangeM > 0 && Aboard(f, w) != null));

    /// <summary>A fighter looks for those that circle for the enemy: for its fighters first, and then for the nearest.</summary>
    void Patrol(Flight f, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        var enemy = _flights.Where(e => e.Air.Side != f.Air.Side && e.Circles && !e.Fought).OrderBy(e => e.Role).ThenBy(e => (e.At - f.At).Length).FirstOrDefault();
        if (enemy != null && random.NextDouble() < rules.Bands[(int)enemy.Band].InterceptChance)
            Dogfight(f, enemy, (f.At + enemy.At) * 0.5, rules, random);
    }

    /// <summary>
    /// The enemy's fighters that have not met anybody in this beat may catch a sortie as it begins its run in. Those that its own side's
    /// fighters keep busy cannot: that is what an escort is for. False when it does not go on.
    /// </summary>
    bool MeetsFighters(Flight f, Vec2d at, GroundAirRulesBlueprint rules, ulong beatSeed)
    {
        foreach (var fighter in _flights)
        {
            if (fighter.Air.Side == f.Air.Side || !Hunts(fighter))
                continue;
            var random = new Pcg32Random(SeedTree.Derive(beatSeed, "intercept", fighter.Air.Id));
            if (random.NextDouble() < rules.Bands[(int)f.Band].InterceptChance && !Dogfight(fighter, f, at, rules, random))
                return false;
        }
        return f.Armed.Any();
    }

    /// <summary>Two sorties meet, and each fires at the other at the same time, if it can. False when the second does not go on with what it was about.</summary>
    bool Dogfight(Flight one, Flight other, Vec2d at, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        one.Fought = other.Fought = true;
        int came = one.Flying.Count(), met = other.Flying.Count();
        var first = Volley(one, other, rules, random);
        var second = Volley(other, one, rules, random);
        double calm = Land(one, other, first, at, random), counter = Land(other, one, second, at, random);
        if (second.Count > 0)
            GoesOn(one, came, counter, -other.Air.Id, at, rules, random);
        return GoesOn(other, met, calm, -one.Air.Id, at, rules, random);
    }

    /// <summary>What the aircraft of a sortie fire at those of another before either is hit.</summary>
    List<(ClashRunner.Weapon Weapon, ClashRunner.Shell Shell, int Planes, int Rounds, int Hits, int View, int Band)> Volley(Flight f, Flight at, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        var fired = new List<(ClashRunner.Weapon, ClashRunner.Shell, int, int, int, int, int)>();
        var target = at.Pieces[at.Flying.First()];
        double faster = Math.Clamp(f.Air.SpeedMs / at.Air.SpeedMs, 1 / rules.MostSpeedAdvantage, rules.MostSpeedAdvantage), fast = at.Air.SpeedMs / rules.TrackingMs;
        foreach (var kind in f.Armed.GroupBy(m => f.Pieces[m]).OrderBy(k => k.Key.Id, StringComparer.Ordinal))
            foreach (var weapon in kind.Key.Weapons.OrderByDescending(w => w.Gun.AirToAirRangeM))
            {
                var gun = weapon.Gun;
                double range = gun.AirToAirRangeM / 2;
                if (range <= 0 || Aboard(f, weapon) == null)
                    continue;
                // Fighters turn about each other; the rest are caught from behind or abeam.
                int view = at.Role == GroundAirRole.Fighter ? new[] { 0, 2, 3, 4 }[random.Next(4)] : random.Next(3) == 0 ? 2 : 3;
                var (shell, band) = weapon.Shells.Where(s => f.Aboard.GetValueOrDefault(s.Round.UniqueID) > 0).Select(s => (Shell: s, Band: BandOf(s.Round, range)))
                    .MaxBy(s => DuelOf(s.Shell, target).Worth[view, s.Band]);
                string round = shell.Round.UniqueID;
                int rounds = Math.Min(kind.Count() * gun.AirRounds, f.Aboard[round]);
                double chance = gun.AirHitChance > 0 ? gun.AirHitChance
                    : HitChance(view == 2 ? target.SideM2 : view == 4 ? target.TopM2 : target.FrontM2, gun, shell.Round, range, person: false, moved: false, _rules) / (1 + fast * fast);
                f.Aboard[round] -= rounds;
                fired.Add((weapon, shell, kind.Count(), rounds, Binomial(rounds, Math.Min(1, chance * faster), random.NextDouble()), view, band));
            }
        return fired;
    }

    /// <summary>What was fired gets there.</summary>
    /// <returns>The chance that those it was fired at do not take fright.</returns>
    double Land(Flight f, Flight at, List<(ClashRunner.Weapon Weapon, ClashRunner.Shell Shell, int Planes, int Rounds, int Hits, int View, int Band)> fired, Vec2d place, Pcg32Random random)
    {
        double calm = 1;
        foreach (var (weapon, shell, planes, rounds, hits, view, band) in fired)
        {
            calm *= Math.Pow(1 - weapon.Gun.AirDeterrence, planes);
            _events.Add(new SortieFired(_beat, f.Air.Id, at.Air.Id, shell.Round.UniqueID, rounds, hits, weapon.Gun.AirToAirRangeM / 2, place));
            HitAircraft(at, at.Flying.ToList(), shell, hits, view, band, -f.Air.Id, place, random);
        }
        return calm;
    }

    /// <summary>
    /// Whether what is left of a sortie after fire at it goes on. If not, that is told when some of it are left, and one that circles goes home.
    /// </summary>
    /// <param name="came">How many of them there were before the fire.</param>
    /// <param name="calm">The chance that the fire alone does not make them turn away.</param>
    /// <param name="by">Whose fire was worst, as <see cref="SortieDrivenOff"/> has it, or null when nobody fired.</param>
    bool GoesOn(Flight f, int came, double calm, int? by, Vec2d at, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        int left = f.Flying.Count();
        bool goesOn = left > 0;
        if (goesOn && by is { } worst && random.NextDouble() < 1 - calm * (1 - rules.BreakOffPerLoss * (came - left) / came))
        {
            _events.Add(new SortieDrivenOff(_beat, f.Air.Id, worst, at));
            goesOn = false;
        }
        if (!goesOn && f.Role != GroundAirRole.Strike)
            GoHome(f, attacked: false);
        return goesOn;
    }

    /// <summary>The guns below fire at one that circles where it came nearest to them in this beat. It goes home when its time or its ammunition is up.</summary>
    void Stay(Flight f, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        var way = f.At - f.From;
        double length = way.Length, high = HeightM(rules, f.Band);
        var heading = Towards(f.From, f.At);
        int came = f.Flying.Count();
        var (calm, worst) = AntiAir(f, g => (f.From + heading * Math.Clamp(Dot(g.At - f.From, heading), 0, length), high), heading, rules.LoiterFireShare, rules, random);
        if (GoesOn(f, came, calm, worst, f.At, rules, random) && (_beat - f.Since >= rules.LoiterBeats || f.Role == GroundAirRole.Fighter && !HasForAir(f)))
            GoHome(f, attacked: false);
    }

    /// <summary>
    /// The scouts of a side in the air that see a group best, and the chance that they find it in a beat; none when nothing that has the gear
    /// for it is near enough, or the ground, or thick smoke over the group, is in the way.
    /// </summary>
    (Flight? By, double Chance) SpottedFromAir(int side, Group g)
    {
        (Flight? By, double Chance) best = default;
        foreach (var f in _flights)
        {
            if (f.Air.Side != side || !f.Circles || _runner.Rules.Air is not { } rules)
                continue;
            var observers = f.Flying.Select(m => f.Pieces[m]).Where(p => p.Observer).ToList();
            if (observers.Count == 0)
                continue;
            double haze = 100 * HazeOver(g, observers.Max(p => p.SmokeSeeThrough));
            if (_rules.Smoke.BlocksSightAt > 0 && haze >= _rules.Smoke.BlocksSightAt)
                continue;
            double high = HeightM(rules, f.Band), level = (g.At - f.At).Length;
            double reach = SpottedFromM(g) * observers.Max(p => p.AirSight) * GroundBeams.Share(_rules.Smoke.SightShare, haze);
            double chance = 1 - Math.Sqrt(level * level + high * high) / reach;
            if (chance > best.Chance && _terrain.Shown(f.At, high, g.At, g.Looks.TallM).OfB > 0)
                best = (f, chance);
        }
        return best;
    }

    // ----- sorties -----

    /// <summary>Loads the aircraft that can fight, and has them there. Not when its base has not the fuel for them, or nothing for them to fire or drop; scouts need nothing.</summary>
    void TakeOff(Flight f)
    {
        int fuel = (int)Math.Ceiling(f.Armed.Count() * f.Air.FuelKgPerAircraft);
        if (!f.Armed.Any() || f.Store.GetValueOrDefault(ClashRunner.Fuel) < fuel)
            return;
        var load = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (round, rounds) in f.Armed.SelectMany(m => f.Pieces[m].Magazine))
            load[round] = load.GetValueOrDefault(round) + rounds;
        foreach (string round in load.Keys.ToList())
            load[round] = Math.Min((int)Math.Round(load[round] * f.Air.Load), f.Store.GetValueOrDefault(round));
        if (load.Values.Sum() == 0 && f.Role != GroundAirRole.Recon)
            return;
        foreach (var (round, rounds) in load)
            f.Store[round] = f.Store.GetValueOrDefault(round) - rounds;
        if (fuel > 0)
            f.Store[ClashRunner.Fuel] -= fuel;
        f.Aboard = load;
        f.Out = f.Armed.ToArray();
        f.Since = _beat;
        f.Sorties++;
        _events.Add(new SortieArrived(_beat, f.Air.Id, f.Sorties, f.Armed.Count(), f.Air.FromDeg));
    }

    /// <summary>What it still has aboard goes back to the base with those who get there.</summary>
    void GoHome(Flight f, bool attacked)
    {
        if (f.Flying.Any())
        {
            foreach (var (round, rounds) in f.Aboard)
                f.Store[round] = f.Store.GetValueOrDefault(round) + rounds;
            _events.Add(new SortieWentHome(_beat, f.Air.Id, attacked));
        }
        f.Aboard.Clear();
        f.Out = null;
        f.Since = null;
        f.NextBeat = _beat + f.Air.TurnaroundBeats;
    }

    /// <summary>
    /// The enemy that it is called in on: one that a forward observer sees when there is any, and then the largest, a vehicle counting as three
    /// people. None near its own side's groups.
    /// </summary>
    (Group Target, int? Observer)? AirCall(Flight f)
        => _groups.Where(g => g.Side != f.Air.Side && g.InFight && g.Spotted && g.Alive.Count > 0 && !DangerClose(f.Air.Side, g.At, 0) && f.Armed.Any(m => HasUse(f, m, g)))
            .Select(g => (Target: g, Observer: ObserverOf(f.Air.Side, g))).OrderByDescending(t => t.Observer != null)
            .ThenByDescending(t => t.Target.Alive.Sum(m => t.Target.Pieces[m].IsPerson ? 1 : 3)).Select(t => ((Group, int?)?)t).FirstOrDefault();

    /// <summary>An aircraft has something aboard that can be used on a group.</summary>
    static bool HasUse(Flight f, int member, Group target)
        => f.Pieces[member].Weapons.Any(w => w.Gun.RangeM > 0 && Aboard(f, w) != null && (!FromAbove(w) || target.Alive.Any(m => !target.Pieces[m].IsPerson)));

    static ClashRunner.Shell? Aboard(Flight f, ClashRunner.Weapon weapon) => weapon.Shells.FirstOrDefault(s => f.Aboard.GetValueOrDefault(s.Round.UniqueID) > 0);

    static bool FromAbove(ClashRunner.Weapon weapon) => weapon.Gun.Profiles.Contains(AttackProfile.TopAttack);

    // ----- the run in -----

    /// <summary>
    /// Every group on the ground with guns or missiles for it fires at the sortie where it comes nearest to them. False when none that can
    /// attack is left, or when the rest turn away.
    /// </summary>
    /// <param name="run">From the target back along the way it comes.</param>
    bool Intercept(Flight f, Group target, Vec2d run, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        int came = f.Flying.Count();
        double dive = rules.DiveDeg * Math.PI / 180, near = rules.AttackRangeM * Math.Cos(dive), low = rules.AttackRangeM * Math.Sin(dive);
        var (calm, worst) = AntiAir(f, g =>
        {
            double along = Math.Clamp(Dot(g.At - target.At, run), near, rules.RunM);
            return (target.At + run * along, low + (HeightM(rules, f.Band) - low) * (along - near) / Math.Max(1, rules.RunM - near));
        }, run * -1, 1, rules, random);
        return GoesOn(f, came, calm, worst, target.At + run * near, rules, random) && f.Armed.Any();
    }

    /// <summary>The fire of all on the ground that have guns or missiles for a sortie, reach as high as it is and see it.</summary>
    /// <param name="nearest">Where on its way it is nearest to a group, and how high it is there.</param>
    /// <param name="fireShare">Of the rounds that their guns get off at a run in.</param>
    /// <returns>The chance that the fire alone does not make it turn away, and the group whose fire was worst, or null when nobody fired.</returns>
    (double Calm, int? Worst) AntiAir(Flight f, Func<Group, (Vec2d At, double HighM)> nearest, Vec2d heading, double fireShare, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        int? worst = null;
        double calm = 1, worstFear = 0;
        foreach (var g in _groups)
        {
            if (g.Side == f.Air.Side || !g.Holds || Pinned(g) || !g.Guns.Any(p => p.IsAntiAir))
                continue;
            var (at, high) = nearest(g);
            double level = (g.At - at).Length, range = Math.Sqrt(level * level + high * high);
            double haze = HazeOver(g, g.SmokeSeeThrough);
            // The lower it is, the sooner a ridge hides it.
            bool shown = _terrain.Shown(g.At, g.Looks.TallM, at, high).OfB > 0;
            foreach (var piece in g.Guns)
                foreach (var weapon in piece.Weapons)
                {
                    var gun = weapon.Gun;
                    var flying = f.Flying.ToList();
                    double bandShare = gun.AirBandShare.Count == 0 ? 1 : gun.AirBandShare[(int)f.Band];
                    if (gun.AirRangeM <= 0 || bandShare <= 0 || !shown || flying.Count == 0)
                        continue;
                    // Seen from as far as its size and their sights allow, and less far through smoke.
                    double seen = rules.SpotRangeM * flying.Max(m => f.Pieces[m].Visibility) * g.Sight * (1 - haze);
                    if (range > Math.Min(gun.AirRangeM, seen))
                        continue;
                    int guns = g.Alive.Count(m => g.Pieces[m] == piece && Usable(g.Conditions[m]));
                    double share = fireShare * (Suppressed(g) ? _rules.SuppressedFireShare : 1) * (g.Moved ? _rules.MovingFireShare : 1) * (g.Mood == GroupMood.Shaken ? _rules.ShakenFireShare : 1);
                    double ahead = Dot(Towards(at, g.At), heading);
                    int view = ahead >= CosFront ? 0 : ahead <= -CosFront ? 3 : 2;
                    var aimedAt = f.Pieces[flying[random.Next(flying.Count)]];
                    var best = weapon.Shells.Where(s => g.Ammo.GetValueOrDefault(s.Round.UniqueID) > 0 && s.Round.Smoke <= 0)
                        .Select(s => (Shell: s, Band: BandOf(s.Round, range))).OrderByDescending(s => DuelOf(s.Shell, aimedAt).Worth[view, s.Band]).FirstOrDefault();
                    if (best.Shell == null)
                        continue;
                    var round = best.Shell.Round;
                    int rounds = Math.Min((int)(guns * gun.AirRounds * share + random.NextDouble()), g.Ammo[round.UniqueID]);
                    if (rounds <= 0)
                        continue;
                    double fast = f.Air.SpeedMs / rules.TrackingMs;
                    double chance = gun.AirHitChance > 0 ? gun.AirHitChance
                        : HitChance(view == 2 ? aimedAt.SideM2 : aimedAt.FrontM2, gun, round, range, person: false, g.Moved, _rules) / (1 + fast * fast);
                    int hits = Binomial(rounds, Math.Min(1, chance * bandShare) * (1 - (1 - _rules.Smoke.HitShare) * haze), random.NextDouble());
                    g.Ammo[round.UniqueID] -= rounds;
                    _events.Add(new AirFired(_beat, g.Start.Id, f.Air.Id, round.UniqueID, rounds, hits, range));
                    double fear = 1 - Math.Pow(1 - gun.AirDeterrence, guns * share);
                    calm *= 1 - fear;
                    if (fear > worstFear)
                        (worstFear, worst) = (fear, g.Start.Id);
                    HitAircraft(f, flying, best.Shell, hits, view, best.Band, g.Start.Id, at, random);
                }
        }
        return (calm, worst);
    }

    /// <summary>Hits on a sortie, drawn from the duel tables. An aircraft that loses its engine, its wings or its crew comes down.</summary>
    /// <param name="by">As for a <see cref="SortieHit"/>.</param>
    void HitAircraft(Flight f, List<int> flying, ClashRunner.Shell shell, int hits, int view, int band, int by, Vec2d at, Pcg32Random random)
    {
        for (int i = 0; i < hits && flying.Count > 0; i++)
        {
            int member = flying[random.Next(flying.Count)];
            var duel = DuelOf(shell, f.Pieces[member]);
            _coarse |= duel.Coarse;
            var row = duel.Rows[view, band];
            var (effect, shot) = row.DrawShot(random.NextDouble());
            var before = f.Conditions[member];
            var after = GroundConditions.Add(before, effect);
            // What cannot stay up is lost with all in it.
            bool down = (after & (GroundCondition.Out | GroundCondition.MobilityOut)) != 0;
            if (down)
                after |= GroundCondition.Out | GroundCondition.Catastrophic;
            f.Conditions[member] = after;
            _events.Add(new SortieHit(_beat, f.Air.Id, by, f.Pieces[member].Id, before, after, new HitShot(shell.Round.UniqueID, row.Aspect, row.Exposure, band, shot, effect)));
            if (!down)
                continue;
            // With all that it had aboard.
            foreach (string what in f.Aboard.Keys.ToList())
                f.Aboard[what] = f.Aboard[what] * (flying.Count - 1) / flying.Count;
            flying.Remove(member);
            _events.Add(new SortieShotDown(_beat, f.Air.Id, by, f.Pieces[member].Id, at));
        }
    }

    /// <summary>The smoke over a group for whoever looks up or down through it, 0 to 1. Thermal sights see through some of the ordinary kind.</summary>
    double HazeOver(Group g, double seeThrough)
    {
        int cell = _terrain.CellAt(g.At);
        return Math.Min(1, (_smoke[cell] * (1 - seeThrough) + _thermalSmoke[cell]) / 100);
    }

    int BandOf(GroundRoundBlueprint round, double range)
    {
        double slowing = SlowingOf(round, _setup.AirDensityKgM3, range);
        int band = 0;
        while (slowing > _bandSlowing[band])
            band++;
        return band;
    }

    // ----- the attack -----

    /// <summary>One pass with all that is of use on the target. Then it goes home.</summary>
    void Attack(Flight f, Group target, int? observer, Vec2d run, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        bool attacked = false;
        foreach (var kind in f.Armed.GroupBy(m => f.Pieces[m]).OrderBy(k => k.Key.Id, StringComparer.Ordinal).ToList())
            foreach (var weapon in kind.Key.Weapons.Where(w => w.Gun.RangeM > 0))
            {
                if (target.Alive.Count == 0)
                    break;
                int most = (int)Math.Round(kind.Count() * weapon.Gun.RoundsPerBeat * Math.Max(1, f.Air.Load));
                attacked |= FromAbove(weapon) ? OnTheRoof(f, target, observer, weapon, most, random)
                    : weapon.Gun.Indirect ? Drop(f, target, observer, weapon, most, rules, random)
                    : Strafe(f, target, observer, weapon, most, run, rules, random);
            }
        _shelled[1 - f.Air.Side] |= attacked;
        GoHome(f, attacked);
    }

    /// <summary>Tells of an attack before the hits that it has just made, those after <paramref name="told"/> events.</summary>
    void Tell(Flight f, Group target, int? observer, ClashRunner.Shell shell, int rounds, int told, Vec2d at, IReadOnlyList<Vec2d> landed, double lethalM, double suppressionM,
        AttackProfile profile = AttackProfile.Direct)
    {
        f.Aboard[shell.Round.UniqueID] -= rounds;
        _events.Insert(told, new SortieAttacked(_beat, f.Air.Id, target.Start.Id, observer, shell.Round.UniqueID, rounds, _events.Count - told, at, landed, lethalM, suppressionM) { Profile = profile });
        CountMembers(target);
    }

    /// <summary>What aiming through the smoke over a target leaves of the hits.</summary>
    double AimThroughSmoke(Group target) => 1 - (1 - _rules.Smoke.HitShare) * SmokeIn(_terrain.CellAt(target.At)) / 100;

    /// <summary>Missiles that look for a vehicle and come down on its roof.</summary>
    bool OnTheRoof(Flight f, Group target, int? observer, ClashRunner.Weapon weapon, int most, Pcg32Random random)
    {
        var vehicles = target.Alive.Where(m => !target.Pieces[m].IsPerson).ToList();
        if (Aboard(f, weapon) is not { } shell || vehicles.Count == 0)
            return false;
        int told = _events.Count, rounds = Math.Min(most, f.Aboard[shell.Round.UniqueID]);
        double chance = _rules.Strike.SeekerHitChance * (1 - _terrain.Cover[_terrain.CellAt(target.At)]) * AimThroughSmoke(target);
        for (int i = 0; i < rounds; i++)
            if (random.NextDouble() < chance)
                HitBy(f, target, vehicles[random.Next(vehicles.Count)], shell, shell, 4, 0, random);
        _struckSuppression[target.Index] += rounds * weapon.Gun.SuppressionPerRound * shell.Round.SuppressionShare * _rules.SuppressionScale * target.SuppressionShare;
        Tell(f, target, observer, shell, rounds, told, target.At, Array.Empty<Vec2d>(), 0, 0, AttackProfile.TopAttack);
        return true;
    }

    /// <summary>
    /// Bombs and rockets come down round where the target was when it was called for, and hit whoever is there, by the rules of lobbed shells. Not
    /// when its own side is so near that their scatter could reach it.
    /// </summary>
    bool Drop(Flight f, Group target, int? observer, ClashRunner.Weapon weapon, int most, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        double scatterM = weapon.Gun.ScatterM * (observer != null ? _rules.IndirectFire.ObservedScatterShare : 1);
        var aim = AimPoint(target, rules.CallLagS, observer != null);
        if (Aboard(f, weapon) is not { Round.Burst: { } burst } shell || DangerClose(f.Air.Side, aim, scatterM) || DangerClose(f.Air.Side, target.At, scatterM))
            return false;
        var round = shell.Round;
        int told = _events.Count, rounds = Math.Min(most, f.Aboard[round.UniqueID]);
        double size = Math.Cbrt(burst.BlastKg), lethalM = GroundBursts.LobbedRadiusM(burst, _rules), suppressionM = _rules.Strike.SuppressionMPerCubeRootKg * size;
        double suppression = weapon.Gun.SuppressionPerRound * round.SuppressionShare * _rules.SuppressionScale;
        var landed = new Vec2d[rounds];
        for (int i = 0; i < rounds; i++)
        {
            landed[i] = aim + Direction(360 * random.NextDouble()) * (scatterM * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())));
            foreach (var g in _groups)
                if (g.OnMap && g.Alive.Count > 0)
                    Struck(g, landed[i], lethalM, suppressionM, suppression, -f.Air.Id, round.UniqueID, random, burst: burst);
            Smoke(landed[i], size);
        }
        Tell(f, target, observer, shell, rounds, told, aim, landed, lethalM, suppressionM);
        return true;
    }

    /// <summary>Cannon fire in a dive: what it meets is the roof, or the side that is towards it, by how much of each it sees.</summary>
    bool Strafe(Flight f, Group target, int? observer, ClashRunner.Weapon weapon, int most, Vec2d run, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        double dive = rules.DiveDeg * Math.PI / 180, range = Math.Min(rules.AttackRangeM, weapon.Gun.RangeM), ahead = Dot(run, target.Facing);
        int dugIn = ahead >= _cosDugIn ? target.DugInLevel : 0, side = ahead >= CosFront ? 0 : ahead <= -CosFront ? 3 : 2;
        double cover = 1 - _terrain.Cover[_terrain.CellAt(target.At)], aim = AimThroughSmoke(target);
        // What has been dug hides them from the side, and not from above.
        (double Roof, double Side) AreaOf(ClashRunner.Piece piece)
        {
            double exposure = cover * (piece.IsPerson ? (target.Moved ? _rules.MovingPersonExposure : _rules.StillPersonExposure) * (Pinned(target) ? _rules.PinnedPersonExposure : 1) : 1);
            return (piece.TopM2 * Math.Sin(dive) * exposure, (side == 2 ? piece.SideM2 : piece.FrontM2) * Math.Cos(dive) * exposure * _rules.DugInExposure[dugIn]);
        }
        double Chance(ClashRunner.Piece piece, GroundRoundBlueprint round)
            => aim * HitChance(AreaOf(piece).Roof + AreaOf(piece).Side, weapon.Gun, round, range, piece.IsPerson, moved: false, _rules);
        double Worth(ClashRunner.Shell shell, ClashRunner.Piece piece)
        {
            var (roof, flank) = AreaOf(piece);
            var worth = DuelOf(shell, piece).Worth;
            int band = BandOf(shell.Round, range);
            return Chance(piece, shell.Round) * (roof * worth[4, band] + flank * worth[side, band]) / (roof + flank);
        }
        var shells = weapon.Shells.Where(s => f.Aboard.GetValueOrDefault(s.Round.UniqueID) > 0).ToList();
        if (shells.Count == 0 || cover <= 0)
            return false;
        var (shell, kind) = shells.SelectMany(s => target.Kinds.Select(k => (Shell: s, Kind: k))).MaxBy(c => Worth(c.Shell, c.Kind.Piece) * c.Kind.Members.Count);
        var fired = shell.Round;
        int told = _events.Count, rounds = Math.Min(most, f.Aboard[fired.UniqueID]), hits = Binomial(rounds, Chance(kind.Piece, fired), random.NextDouble());
        int View(ClashRunner.Piece piece)
        {
            var (roof, flank) = AreaOf(piece);
            return random.NextDouble() * (roof + flank) < roof ? 4 : side;
        }
        for (int i = 0; i < hits; i++)
            HitBy(f, target, kind.Members[random.Next(kind.Members.Count)], shell, shell, View(kind.Piece), BandOf(fired, range), random);
        if (shell.Fragment != null)
            foreach (var (piece, members) in target.Kinds)
            {
                double each = Math.Min(1, (AreaOf(piece).Roof + AreaOf(piece).Side) * GroundBursts.HitsPerM2(fired.Burst!, _rules)) * aim;
                int fragments = Binomial(rounds * members.Count, each, random.NextDouble());
                for (int i = 0; i < fragments; i++)
                    HitBy(f, target, members[random.Next(members.Count)], shell, shell.Fragment, View(piece), 0, random);
            }
        _struckSuppression[target.Index] += rounds * weapon.Gun.SuppressionPerRound * fired.SuppressionShare * _rules.SuppressionScale * target.SuppressionShare * _rules.DugInSuppression[dugIn];
        Tell(f, target, observer, shell, rounds, told, target.At, Array.Empty<Vec2d>(), 0, 0);
        return true;
    }

    /// <summary>A hit from the air, drawn from the duel tables.</summary>
    /// <param name="with">What hits: the round that was fired, or a fragment of it.</param>
    void HitBy(Flight f, Group target, int member, ClashRunner.Shell fired, ClashRunner.Shell with, int view, int band, Pcg32Random random)
    {
        var duel = DuelOf(with, target.Pieces[member]);
        _coarse |= duel.Coarse;
        var row = duel.Rows[view, band];
        var (effect, shot) = row.DrawShot(random.NextDouble());
        Hurt(target, member, effect, -f.Air.Id, fired.Round.UniqueID, _struckLost, new HitShot(with.Round.UniqueID, row.Aspect, row.Exposure, band, shot, effect));
    }
}

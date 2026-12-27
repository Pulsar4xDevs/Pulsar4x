using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The aircraft over a clash. They are no groups on the field: a sortie comes, waits for somebody on the ground to call it in, runs in through
/// the fire of the anti-aircraft guns, attacks once and goes home. Each air group has a random stream of its own for each beat.
/// </summary>
internal sealed partial class ClashState
{
    sealed class Flight
    {
        public required ClashAir Air;
        public required ClashRunner.Piece[] Pieces;
        public required GroundCondition[] Conditions;
        /// <summary>What its base still holds for it, and what the sortie that is out has aboard.</summary>
        public SortedDictionary<string, int> Store = new(StringComparer.Ordinal), Aboard = new(StringComparer.Ordinal);
        public int Sorties, NextBeat;
        /// <summary>The beat in which the sortie that is out came, or null when none is.</summary>
        public int? Since;

        /// <summary>Those of the sortie that is out: one that has lost its weapons stays at home the next time.</summary>
        public int[]? Out;

        public IEnumerable<int> Flying => (Out ?? Enumerable.Range(0, Pieces.Length)).Where(m => (Conditions[m] & GroundCondition.Out) == 0);
        public IEnumerable<int> Armed => Flying.Where(m => Usable(Conditions[m]));
    }

    readonly Flight[] _flights;

    Flight FlightOf(ClashAir air)
    {
        var members = air.Group.Members.SelectMany(m => Enumerable.Repeat((Piece: _runner.PieceOf(m.DesignId), m.Condition), m.Count)).ToList();
        var flight = new Flight { Air = air, Pieces = members.Select(m => m.Piece).ToArray(), Conditions = members.Select(m => m.Condition).ToArray(), NextBeat = air.ArrivesAtBeat };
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
        }, f.Sorties);
    }

    /// <summary>What the sorties do in this beat.</summary>
    void Fly(ulong beatSeed)
    {
        if (_flights.Length == 0 || _runner.Rules.Air is not { } rules)
            return;
        foreach (var f in _flights)
        {
            if (f.Since == null && (_beat < f.NextBeat || f.Sorties >= f.Air.MostSorties || !TakeOff(f)))
                continue;
            if (AirCall(f) is not { } call)
            {
                if (_beat - f.Since >= rules.StationBeats)
                    GoHome(f, attacked: false);
                continue;
            }
            var random = new Pcg32Random(SeedTree.Derive(beatSeed, "air", f.Air.Id));
            var run = Direction(f.Air.FromDeg);
            if (Intercept(f, call.Target, run, rules, random))
                Attack(f, call.Target, call.Observer, run, rules, random);
            else
                GoHome(f, attacked: false);
        }
    }

    /// <summary>Loads the aircraft that can fight, and has them there. False when its base has not the fuel for them, or nothing for them to drop.</summary>
    bool TakeOff(Flight f)
    {
        int fuel = (int)Math.Ceiling(f.Armed.Count() * f.Air.FuelKgPerAircraft);
        if (!f.Armed.Any() || f.Store.GetValueOrDefault(ClashRunner.Fuel) < fuel)
            return false;
        var load = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (round, rounds) in f.Armed.SelectMany(m => f.Pieces[m].Magazine))
            load[round] = load.GetValueOrDefault(round) + rounds;
        foreach (string round in load.Keys.ToList())
            load[round] = Math.Min((int)Math.Round(load[round] * f.Air.Load), f.Store.GetValueOrDefault(round));
        if (load.Values.Sum() == 0)
            return false;
        foreach (var (round, rounds) in load)
            f.Store[round] = f.Store.GetValueOrDefault(round) - rounds;
        if (fuel > 0)
            f.Store[ClashRunner.Fuel] -= fuel;
        f.Aboard = load;
        f.Out = f.Armed.ToArray();
        f.Since = _beat;
        f.Sorties++;
        _events.Add(new SortieArrived(_beat, f.Air.Id, f.Sorties, f.Armed.Count(), f.Air.FromDeg));
        return true;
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
    (Group Target, Group? Observer)? AirCall(Flight f)
        => _groups.Where(g => g.Side != f.Air.Side && g.InFight && g.Spotted && g.Alive.Count > 0 && !DangerClose(f.Air.Side, g.At, 0) && f.Armed.Any(m => HasUse(f, m, g)))
            .Select(g => (Target: g, Observer: ObserverOf(f.Air.Side, g))).OrderByDescending(t => t.Observer != null)
            .ThenByDescending(t => t.Target.Alive.Sum(m => t.Target.Pieces[m].IsPerson ? 1 : 3)).Select(t => ((Group, Group?)?)t).FirstOrDefault();

    /// <summary>An aircraft has something aboard that can be used on a group.</summary>
    static bool HasUse(Flight f, int member, Group target)
        => f.Pieces[member].Weapons.Any(w => Aboard(f, w) != null && (!FromAbove(w) || target.Alive.Any(m => !target.Pieces[m].IsPerson)));

    static ClashRunner.Shell? Aboard(Flight f, ClashRunner.Weapon weapon) => weapon.Shells.FirstOrDefault(s => f.Aboard.GetValueOrDefault(s.Round.UniqueID) > 0);

    static bool FromAbove(ClashRunner.Weapon weapon) => weapon.Gun.Profiles.Contains(AttackProfile.TopAttack);

    // ----- the run in -----

    /// <summary>
    /// Every group on the ground with guns or missiles for it fires at the sortie where it comes nearest to them. An aircraft that loses its
    /// engine, its wings or its crew comes down. False when none that can attack is left, or when the rest turn away.
    /// </summary>
    /// <param name="run">From the target back along the way it comes.</param>
    bool Intercept(Flight f, Group target, Vec2d run, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        int came = f.Flying.Count(), worst = -1;
        double calm = 1, worstFear = 0;
        double dive = rules.DiveDeg * Math.PI / 180, near = rules.AttackRangeM * Math.Cos(dive), low = rules.AttackRangeM * Math.Sin(dive);
        foreach (var g in _groups)
        {
            if (g.Side == f.Air.Side || !g.Holds || Pinned(g))
                continue;
            // Where on its run it is nearest, and how high it is there.
            double along = Math.Clamp(Dot(g.At - target.At, run), near, rules.RunM);
            var at = target.At + run * along;
            double high = low + (rules.HeightM - low) * (along - near) / Math.Max(1, rules.RunM - near);
            double level = (g.At - at).Length, range = Math.Sqrt(level * level + high * high);
            double haze = HazeOver(g);
            foreach (var piece in g.Guns)
                foreach (var weapon in piece.Weapons)
                {
                    var gun = weapon.Gun;
                    var flying = f.Flying.ToList();
                    if (gun.AirRangeM <= 0 || flying.Count == 0)
                        continue;
                    // Seen from as far as its size and their sights allow, and less far through smoke.
                    double seen = rules.SpotRangeM * flying.Max(m => f.Pieces[m].Visibility) * g.Sight * (1 - haze);
                    if (range > Math.Min(gun.AirRangeM, seen))
                        continue;
                    int guns = g.Alive.Count(m => g.Pieces[m] == piece && Usable(g.Conditions[m]));
                    double share = (Suppressed(g) ? _rules.SuppressedFireShare : 1) * (g.Moved ? _rules.MovingFireShare : 1) * (g.Mood == GroupMood.Shaken ? _rules.ShakenFireShare : 1);
                    double ahead = -Dot(Towards(at, g.At), run);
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
                    int hits = Binomial(rounds, chance * (1 - (1 - _rules.Smoke.HitShare) * haze), random.NextDouble());
                    g.Ammo[round.UniqueID] -= rounds;
                    _events.Add(new AirFired(_beat, g.Start.Id, f.Air.Id, round.UniqueID, rounds, hits, range));
                    double fear = 1 - Math.Pow(1 - gun.AirDeterrence, guns * share);
                    calm *= 1 - fear;
                    if (fear > worstFear)
                        (worstFear, worst) = (fear, g.Start.Id);
                    for (int i = 0; i < hits && flying.Count > 0; i++)
                    {
                        int member = flying[random.Next(flying.Count)];
                        var duel = DuelOf(best.Shell, f.Pieces[member]);
                        _coarse |= duel.Coarse;
                        var row = duel.Rows[view, best.Band];
                        var (effect, shot) = row.DrawShot(random.NextDouble());
                        var before = f.Conditions[member];
                        var after = GroundConditions.Add(before, effect);
                        // What cannot stay up is lost with all in it.
                        bool down = (after & (GroundCondition.Out | GroundCondition.MobilityOut)) != 0;
                        if (down)
                            after |= GroundCondition.Out | GroundCondition.Catastrophic;
                        f.Conditions[member] = after;
                        _events.Add(new SortieHit(_beat, f.Air.Id, g.Start.Id, f.Pieces[member].Id, before, after, new HitShot(round.UniqueID, row.Aspect, row.Exposure, best.Band, shot, effect)));
                        if (!down)
                            continue;
                        // With all that it had aboard.
                        foreach (string what in f.Aboard.Keys.ToList())
                            f.Aboard[what] = f.Aboard[what] * (flying.Count - 1) / flying.Count;
                        flying.Remove(member);
                        _events.Add(new SortieShotDown(_beat, f.Air.Id, g.Start.Id, f.Pieces[member].Id, at));
                    }
                }
        }
        int left = f.Flying.Count();
        if (left == 0)
            return false;
        if (worst >= 0 && random.NextDouble() < 1 - calm * (1 - rules.BreakOffPerLoss * (came - left) / came))
        {
            _events.Add(new SortieDrivenOff(_beat, f.Air.Id, worst, target.At + run * near));
            return false;
        }
        return f.Armed.Any();
    }

    /// <summary>The smoke that a group has over itself when it looks up, 0 to 1. Thermal sights see through some of the ordinary kind.</summary>
    double HazeOver(Group g)
    {
        int cell = _terrain.CellAt(g.At);
        return Math.Min(1, (_smoke[cell] * (1 - g.SmokeSeeThrough) + _thermalSmoke[cell]) / 100);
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
    void Attack(Flight f, Group target, Group? observer, Vec2d run, GroundAirRulesBlueprint rules, Pcg32Random random)
    {
        bool attacked = false;
        foreach (var kind in f.Armed.GroupBy(m => f.Pieces[m]).OrderBy(k => k.Key.Id, StringComparer.Ordinal).ToList())
            foreach (var weapon in kind.Key.Weapons)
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
    void Tell(Flight f, Group target, Group? observer, ClashRunner.Shell shell, int rounds, int told, Vec2d at, IReadOnlyList<Vec2d> landed, double lethalM, double suppressionM,
        AttackProfile profile = AttackProfile.Direct)
    {
        f.Aboard[shell.Round.UniqueID] -= rounds;
        _events.Insert(told, new SortieAttacked(_beat, f.Air.Id, target.Start.Id, observer?.Start.Id, shell.Round.UniqueID, rounds, _events.Count - told, at, landed, lethalM, suppressionM) { Profile = profile });
        CountMembers(target);
    }

    /// <summary>What aiming through the smoke over a target leaves of the hits.</summary>
    double AimThroughSmoke(Group target) => 1 - (1 - _rules.Smoke.HitShare) * SmokeIn(_terrain.CellAt(target.At)) / 100;

    /// <summary>Missiles that look for a vehicle and come down on its roof.</summary>
    bool OnTheRoof(Flight f, Group target, Group? observer, ClashRunner.Weapon weapon, int most, Pcg32Random random)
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
    bool Drop(Flight f, Group target, Group? observer, ClashRunner.Weapon weapon, int most, GroundAirRulesBlueprint rules, Pcg32Random random)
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
    bool Strafe(Flight f, Group target, Group? observer, ClashRunner.Weapon weapon, int most, Vec2d run, GroundAirRulesBlueprint rules, Pcg32Random random)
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

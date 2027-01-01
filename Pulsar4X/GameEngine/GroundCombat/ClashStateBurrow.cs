using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Sandworms (<see cref="GroundBurrowRulesBlueprint"/>). Under the sand nobody sees or hits one, but its wormsign, the dust over it, tells where it goes. It hears those on the sand, comes up under one of
/// them, swallows and crushes, lies there for some minutes, and goes down again. It never leaves the sand it is in, so bare rock is safe.
/// </summary>
internal sealed partial class ClashState
{
    /// <summary>By cell, whether the sand there is deep enough for a worm. Patches too small to go anywhere in are left out.</summary>
    readonly bool[] _sand;
    /// <summary>By side, one of its groups has wormsign of a hidden enemy in sight.</summary>
    readonly bool[] _wormsign = new bool[2];

    bool[] SandCells()
    {
        var rules = _rules.Burrow;
        var sand = new bool[_terrain.Ground.Length];
        for (int cell = 0; cell < sand.Length; cell++)
            sand[cell] = rules.Grounds.Contains(_terrain.Ground[cell]) && _terrain.RegolithM[cell] >= rules.LeastDepthM && _terrain.WayAt(cell) == Api.GroundWay.None;
        var seen = new bool[sand.Length];
        for (int cell = 0; cell < sand.Length; cell++)
        {
            if (!sand[cell] || seen[cell])
                continue;
            var patch = _terrain.JoinedTo(cell, sand);
            foreach (int c in patch)
                (seen[c], sand[c]) = (true, patch.Count >= rules.LeastCells);
        }
        return sand;
    }

    /// <summary>The sand nearest to a worm, all that is joined to it, and where that is nearest to its edge. On a field without any it has to crawl over the land that is open to all.</summary>
    (bool[] Open, Vec2d HomeM) SandOf(Vec2d at, Vec2d home)
    {
        if (!_sand.Contains(true))
            return (_open, _terrain.NearestOpen(home, _open));
        var open = new bool[_sand.Length];
        foreach (int cell in _terrain.JoinedTo(_terrain.CellAt(_terrain.NearestOpen(at, _sand)), _sand))
            open[cell] = true;
        return (open, _terrain.NearestOpen(home, open));
    }

    bool CanDive(Group g) => g.Burrows && !g.Under && !Stuck(g) && _sand[_terrain.CellAt(g.At)];

    void Dive(Group g)
    {
        (g.Under, g.DugIn, g.Spotted, g.SignTold) = (true, 0, false, false);
        _events.Add(new GroupDived(_beat, g.Start.Id) { At = (double)_step / _steps });
    }

    /// <summary>Those who have lain on the sand for long enough go under it again.</summary>
    void GoUnder()
    {
        foreach (var g in _groups)
            if (g.OnMap && g.Burrows && g.UpS >= _rules.Burrow.UpMinutes * 60 - Tiny && g.Alive.Count > 0 && CanDive(g))
                Dive(g);
    }

    /// <summary>Where a worm goes: to whoever it hears best, or on its way while it hears nobody. On the sand it stays where it came up, unless there is none to go under.</summary>
    void Hunt(Group g)
    {
        g.Prey = null;
        if (!g.Under && CanDive(g))
        {
            Act(g, GroupAction.Hold, null);
            return;
        }
        double least = double.PositiveInfinity;
        Vec2d? goTo = null;
        foreach (var e in _bySide[1 - g.Side])
            if (e.OnMap && !e.Under && !e.Surrendered && e.Alive.Count > 0 && Heard(g, e) is var distance && distance < least && PlaceUnder(g, e) is { } place)
                (least, g.Prey, goTo) = (distance, e, place);
        if (g.Prey == null && g.Task != Task.Hold)
        {
            while (g.Leg < g.Route.Length - 1 && (g.Goal - g.At).Length < _terrain.CellM)
                g.Leg++;
            goTo = g.Goal;
        }
        Act(g, goTo == null ? GroupAction.Hold : GroupAction.Advance, goTo);
    }

    /// <summary>How far away a worm hears an enemy, as if all were on the move; endless when it does not.</summary>
    double Heard(Group worm, Group e)
    {
        double distance = (e.At - worm.At).Length / (e.Moved || e.Fired ? 1 : _rules.Burrow.StillHeardShare);
        return distance <= _rules.Burrow.HearsM ? distance : double.PositiveInfinity;
    }

    /// <summary>Where a worm can come up at somebody, or null when that is too far from the sand that it is in.</summary>
    Vec2d? PlaceUnder(Group worm, Group e)
        => worm.Open[_terrain.CellAt(e.At)] ? e.At : _terrain.NearestOpen(e.At, worm.Open) is var edge && (edge - e.At).Length <= _rules.Burrow.ReachM ? edge : null;

    /// <summary>Worms that have got to somebody come up under him. All do so before anybody fires, and everybody in the step can fire at them.</summary>
    void Surface()
    {
        foreach (var g in _groups)
        {
            g.Bursts = g.Burrows && g.Holds && g.SinceBiteS >= _rules.Burrow.BetweenMinutes * 60 - Tiny && !Stuck(g) && CanFight(g) && g.Prey is { OnMap: true } prey && (prey.At - g.At).Length <= _rules.Burrow.ReachM;
            if (!g.Bursts)
                continue;
            bool spotted = g.Spotted;
            (g.Under, g.Spotted, g.SeenBy, g.SeenAt, g.UpS, g.SinceBiteS, _contactAt) = (false, true, g.Prey, g.At, 0, 0, _beat);
            // It was on its way there in the first half of the step.
            double at = (_step + 0.5) / _steps;
            _events.Add(new GroupSurfaced(_beat, g.Start.Id, g.Prey!.Start.Id, g.At) { At = at });
            if (!spotted)
                _events.Add(new GroupSpotted(_beat, g.Start.Id, true) { At = at });
        }
    }

    /// <summary>
    /// What a worm does to those where it comes up. Its mouth takes one of its prey and whoever else stands over it, and its body comes down on others. No trench helps. Nothing is
    /// done to them until all have fired.
    /// </summary>
    void Engulf(Group g)
    {
        var rules = _rules.Burrow;
        double mouth = g.Alive.Max(m => g.Pieces[m].EngulfM), body = g.Alive.Max(m => Math.Sqrt(g.Pieces[m].TopM2 / Math.PI));
        foreach (var e in _bySide[1 - g.Side])
        {
            double distance = (e.At - g.At).Length, frightened = Covered(distance, rules.SuppressionM, e.FootprintM);
            if (!e.OnMap || e.Under || e.Alive.Count == 0 || frightened <= 0)
                continue;
            int aimed = e == g.Prey && g.Random.NextDouble() < rules.TakesChance ? e.Alive[g.Random.Next(e.Alive.Count)] : -1;
            double swallowed = Covered(distance, mouth, e.FootprintM), crushed = Covered(distance, body, e.FootprintM) * rules.CrushShare;
            var took = new List<int>();
            var fell = new List<int>();
            foreach (int m in e.Alive)
            {
                double roll = g.Random.NextDouble();
                if (m == aimed || roll < swallowed)
                    took.Add(m);
                else if (roll < swallowed + crushed)
                    fell.Add(m);
            }
            g.Bites.Add((e, took, fell, rules.Suppression * frightened * e.SuppressionShare));
        }
        if (g.Bites.Any(b => b.Took.Count > 0))
            g.Meals++;
    }

    /// <summary>The worm's dust: where an enemy of it sees the ground that it goes under, its side knows where that was, and can shoot at nothing there.</summary>
    void SeeWormsign()
    {
        Array.Fill(_wormsign, false);
        foreach (var g in _groups)
        {
            if (!g.OnMap || !g.Under || !g.Moved)
                continue;
            foreach (var e in _bySide[1 - g.Side])
            {
                if (!e.OnMap || e.Under || e.Alive.Count == 0 || (e.At - g.At).Length > _rules.Burrow.DustSeenM || _terrain.Shown(e.At, e.Looks.TallM, g.At, _rules.Burrow.DustM).OfB <= 0)
                    continue;
                (g.SeenAt, _wormsign[e.Side]) = (g.At, true);
                if (!g.SignTold)
                    _events.Add(new WormsignSeen(_beat, g.Start.Id, e.Start.Id, g.At));
                g.SignTold = true;
                break;
            }
        }
    }

    /// <summary>The ground near a group where no worm reaches it, when it stands within a worm's reach with wormsign in sight, or is on its way there already; null when there is none that near.</summary>
    Vec2d? Refuge(Group g)
    {
        if (g.Burrows || Stuck(g) || !_wormsign[g.Side] && !(g.Action == GroupAction.SeekRock && _bySide[1 - g.Side].Any(e => e.Burrows && e.Holds)))
            return null;
        double within = _rules.Burrow.RefugeM, cellM = _terrain.CellM;
        int around = (int)Math.Ceiling(_rules.Burrow.ReachM / cellM), far = (int)(within / cellM);
        int column = _terrain.CellAt(g.At) % _terrain.Columns, row = _terrain.CellAt(g.At) / _terrain.Columns;
        bool Safe(int c, int r)
        {
            for (int y = Math.Max(0, r - around); y <= Math.Min(_terrain.Rows - 1, r + around); y++)
                for (int x = Math.Max(0, c - around); x <= Math.Min(_terrain.Columns - 1, c + around); x++)
                    if (_sand[y * _terrain.Columns + x])
                        return false;
            return true;
        }
        if (Safe(column, row))
            return null;
        Vec2d? found = null;
        for (int r = Math.Max(0, row - far); r <= Math.Min(_terrain.Rows - 1, row + far); r++)
            for (int c = Math.Max(0, column - far); c <= Math.Min(_terrain.Columns - 1, column + far); c++)
                if (g.Open[r * _terrain.Columns + c] && _terrain.MiddleOf(r * _terrain.Columns + c) is var place && (place - g.At).Length is var distance && distance < within && Safe(c, r))
                    (found, within) = (place, distance);
        return found;
    }
}

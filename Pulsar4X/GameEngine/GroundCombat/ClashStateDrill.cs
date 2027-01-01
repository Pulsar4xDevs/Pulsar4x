using System;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// What a fighting group on land does on contact (<see cref="GroundDrillRulesBlueprint"/>): it wins the firefight, goes over to the assault or breaks off, and then reorganises.
/// Contact is a shot of its own at an enemy whom it sees: one who fires from where it cannot hit him is no reason to halt.
/// </summary>
internal sealed partial class ClashState
{
    /// <summary>By group, how many enemies it can fire at in this step, or -1 when nobody has asked yet.</summary>
    readonly int[] _targetsOf;

    /// <summary>
    /// The next phase of every group's drill. All are settled by what everybody was before any of them changes. It is for those who fight on foot or from vehicles: not for trucks,
    /// artillery, observers, anti-aircraft guns, vessels and whoever is afloat, nor for transports with soldiers in them or behind those they brought.
    /// </summary>
    void Drill()
    {
        if (_rules.Drill is not { } rules)
            return;
        Array.Fill(_targetsOf, -1);
        foreach (var g in _groups)
            g.NextDrill = Drills(g) ? NextDrill(g, rules) : (GroupDrill.None, "");
        foreach (var g in _groups)
        {
            var (phase, reason) = g.NextDrill;
            if (phase == g.Drill)
                continue;
            if (phase == GroupDrill.BreakOff && g.BreakOffs >= rules.MostBreakOffs)
            {
                GiveUp(g, reason);
                (phase, reason) = (GroupDrill.None, "");
            }
            switch (phase)
            {
                case GroupDrill.Firefight:
                    if (g.Drill == GroupDrill.None)
                        g.FitAtContact = g.Alive.Count;
                    g.Rapid = g.Ready && AmmoLeft(g) >= _rules.ResupplyBelow;
                    g.Ready = false;
                    break;
                case GroupDrill.BreakOff:
                    g.BreakOffs++;
                    g.BreaksOffTo = OnMap(g, g.At + Towards(g.At, g.HomeM) * Math.Min(rules.BreakOffM, (g.HomeM - g.At).Length));
                    break;
                case GroupDrill.None:
                    g.Ready |= g.Drill == GroupDrill.Reorganise;
                    break;
            }
            (g.Drill, g.DrillMinutes) = (phase, 0);
            _events.Add(new GroupDrilled(_beat, g.Start.Id, phase, reason));
        }
    }

    bool Drills(Group g) => _rules.Drill != null && g.Holds && g.Task is Task.Hold or Task.Assault or Task.Flank or Task.Pin or Task.Search && !g.IsBoat && !g.Burrows && !g.Looks.Observer && !g.Looks.IsAntiAir
        && g.FetchesFrom == null && !HasBrought(g) && !_terrain.Afloat(g.At);

    /// <summary>It is a transport whose soldiers are in it, or in the fight before it.</summary>
    static bool HasBrought(Group g)
    {
        foreach (var b in g.Brought)
            if (b.Transport == g || b.Holds)
                return true;
        return false;
    }

    (GroupDrill Phase, string Reason) NextDrill(Group g, GroundDrillRulesBlueprint rules)
    {
        // The shots are those of the step before.
        bool fires = g.Shots.Count > 0, over = Math.Min(g.HeldFireBeats, g.QuietBeats) * _rules.BeatMinutes >= rules.ContactLostMinutes - Tiny;
        bool attacks = g.Task == Task.Search || g.Task is Task.Assault or Task.Flank && !HasArrived(g);
        var stays = (g.Drill, "");
        switch (g.Drill)
        {
            case GroupDrill.None:
                return fires ? (GroupDrill.Firefight, attacks || g.Task == Task.Pin ? "halts to win the firefight" : "fires as fast as it can") : stays;
            case GroupDrill.Firefight:
            case GroupDrill.Assault:
                if (g.Drill == GroupDrill.Firefight && g.DrillMinutes < rules.FirefightMinutes - Tiny)
                    return stays;
                if (over)
                    return (GroupDrill.Reorganise, "the enemy is beaten or out of sight");
                if (!attacks)
                    return stays;
                bool late = g.DrillMinutes >= rules.MostFirefightMinutes - Tiny, hurt = g.Mood == GroupMood.Shaken || g.FitAtContact - g.Alive.Count >= rules.LosingLossShare * g.FitAtContact
                    || late && Suppressed(g);
                // Worked out only when something hangs on it.
                double odds = hurt || g.Drill == GroupDrill.Firefight && !Suppressed(g) ? Odds(g) : double.PositiveInfinity;
                if (odds <= rules.LosingOdds && hurt && !Pinned(g) && WayBackIsClear(g))
                    return (GroupDrill.BreakOff, "it is losing the firefight");
                if (g.Drill == GroupDrill.Assault)
                    return Suppressed(g) && g.DrillMinutes >= rules.LeastAssaultMinutes - Tiny ? (GroupDrill.Firefight, "takes up the firefight again") : stays;
                return Suppressed(g) || g.Mood == GroupMood.Shaken ? stays
                    : HasTheUpperHand(g) && odds >= rules.SuppressedEnemyOdds ? (GroupDrill.Assault, "the enemy is suppressed")
                    : odds >= rules.AssaultOdds ? (GroupDrill.Assault, "it has the edge")
                    : late ? (GroupDrill.Assault, "it has fired for long enough") : stays;
            case GroupDrill.BreakOff:
                return (g.At - g.BreaksOffTo).Length < _terrain.CellM || g.DrillMinutes >= rules.MostFirefightMinutes - Tiny ? (GroupDrill.Reorganise, "it has got away") : stays;
            default:
                return g.QuietBeats == 0 && fires ? (GroupDrill.Firefight, "takes up the firefight again") : g.DrillMinutes >= rules.ReorganiseMinutes - Tiny ? (GroupDrill.None, "") : stays;
        }
    }

    /// <summary>
    /// An attacker is on the objective. With the drill it clears it first: until its side has it, it goes on to its very place there, and does not stop short of a crest with the enemy behind it.
    /// </summary>
    bool HasArrived(Group g) => g.Leg == g.Route.Length - 1 && Remaining(g) < (_rules.Drill != null && _objectiveBeat[g.Side] == null ? _terrain.CellM / 2 : _rules.ObjectiveRadiusM / 2);

    /// <summary>
    /// An attacker halts for the whole of its firefight, and one who goes to a place to fire from only while it fires fast. Nobody halts for an enemy who runs from them before they are near.
    /// </summary>
    bool HaltsToFire(Group g) => g.Drill == GroupDrill.Firefight && !(g.Force.Plan == ClashPlan.Pursue && (g.Foe is not { } foe || foe.Withdrawn && (foe.At - g.At).Length > _rules.PinFromM)) && (g.Task != Task.Pin || g.DrillMinutes < _rules.Drill!.FirefightMinutes - Tiny);

    /// <summary>The enemy that it fires at keeps his head down or runs, and it does not.</summary>
    bool HasTheUpperHand(Group g) => _rules.Drill != null && !Suppressed(g) && g.HeldFireBeats < 1 - Tiny && g.Foe is { } foe && (Suppressed(foe) || foe.Mood >= GroupMood.Routing || !foe.InFight);

    /// <summary>What it can do to the enemy it can hurt most, over what all who can fire at it can do to it (<see cref="Firepower"/>). Each of those has others to fire at as well.</summary>
    double Odds(Group g)
    {
        double ours = 0, theirs = 0;
        foreach (var e in _bySide[1 - g.Side])
        {
            if (!e.Holds || !e.Spotted)
                continue;
            ours = Math.Max(ours, Firepower(g, e));
            if (Firepower(e, g) is > 0 and var threat)
                theirs += threat / Math.Max(1, TargetsOf(e));
        }
        return theirs <= 0 ? double.PositiveInfinity : ours / theirs;
    }

    int TargetsOf(Group g)
    {
        ref int count = ref _targetsOf[g.Index];
        if (count < 0)
        {
            count = 0;
            foreach (var e in _bySide[1 - g.Side])
                if (e.InFight && e.Spotted && (e.At - g.At).Length <= g.ReachM && Sees(g, e))
                    count++;
        }
        return count;
    }

    /// <summary>The enemy that it fires at is not between it and its way home. Behind him there is nowhere to go.</summary>
    static bool WayBackIsClear(Group g) => g.Foe == null || Dot(Towards(g.At, g.HomeM), g.Foe.At - g.At) <= 0;

    /// <summary>What it fires in this phase, on its usual rounds.</summary>
    double DrillFireShare(Group g)
        => _rules.Drill is not { } rules ? 1 : g.Drill == GroupDrill.Reorganise ? rules.ReorganiseFireShare
            : g.Drill == GroupDrill.Firefight && g.Rapid && g.DrillMinutes < rules.FirefightMinutes - Tiny ? rules.FirefightFireShare : 1;

    /// <summary>
    /// How fast a group in dashes gets on against the average of them, by the threat: faster when no contact is likely and when the enemy is suppressed, slower under fire.
    /// </summary>
    double Progress(Group g)
        => _rules.Drill is not { } rules || g.Dash == null || g.Hurries || g.Withdrawn || g.Action is GroupAction.Rout or GroupAction.Withdraw ? 1
            : (g.Drill == GroupDrill.Reorganise ? rules.ReorganisePace : 1)
                * (HasTheUpperHand(g) ? rules.SuppressedEnemyPace : g.Dash == _rules.Dash!.Unlikely ? rules.UnlikelyPace : g.Dash == _rules.Dash.UnderFire ? rules.UnderFirePace : 1);
}

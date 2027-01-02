using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Box = Pulsar4X.GroundCombat.GroundCustomHull.Box;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Wraps the blocks of a custom hull (<see cref="GroundBlockBlueprint"/>) round its parts wherever they are:
/// <list type="number">
/// <item>The outside of a plate is as far from a part as the clearance and the plate's own thickness. So thicker armour makes a larger hull.</item>
/// <item>The body is a hull with a sloped front, and a turret on it round the parts that stand higher, where that takes less plate than one tall box.</item>
/// <item>A vehicle with a gun mount has its deck over what is not on the mount, so that the hull stays as it is while a turret moves. A turret is wrapped round what is
/// on the mount and nothing else. A casemate is under the deck, and what of it is higher has a raised part as wide as the hull. Other parts that look out far over the deck
/// have hoods of their own. Without a gun mount, a spice processor that is higher than the deck has a housing of its own.</item>
/// <item>A vessel and a hovercraft have an upright hull with the deck over all but guns and crew, and as many turrets and deckhouses on it as stand apart.
/// A vessel has a bow in front of it, in steps that get narrower.</item>
/// <item>Axles, wings, thrusters, rotors, fan pods and what hangs under wings get blocks of their own against the body, as long as they are clear of it.
/// One that is not is wrapped in with the rest. So do tracks that are under the floor: the hull stands on them, and they are seen.</item>
/// <item>The head of a harvester is in front of all that, or behind it, clear of it and down on the ground. Only thin sheet is round it, and it is seen.</item>
/// <item>Blocks touch and never go into one another.</item>
/// </list>
/// </summary>
internal sealed class GroundHullWrap
{
    /// <summary>How far the turret's front, and its other sides, lean in towards the top; and the hull's lower front towards the bottom.</summary>
    const double TurretFrontDeg = 20, TurretSidesDeg = 12, LowerFrontDeg = 25;
    /// <summary>Where the front is furthest out, as a share of the hull's height.</summary>
    const double NoseShare = 0.35;
    /// <summary>A turret, with its ring and drive, is worth so much plate.</summary>
    const double TurretWorthM2 = 1;
    const double LeastM = 0.2;
    /// <summary>The deck of a vehicle with a gun mount goes up over crew, ammunition and equipment as far as this over its floor, for a crew that sits on it. What is higher has a hood.</summary>
    const double MostDeckM = 1.3;
    /// <summary>Its deck is never lower than this over its lowest part.</summary>
    const double LeastDeckM = 0.35;
    /// <summary>A turret is at least so high, however deep its gun is in the hull, and so are a hood and the raised part of a casemate.</summary>
    const double LeastTurretM = 0.25, LeastHoodM = 0.1;
    /// <summary>The bow of a vessel: how long it is against the width of the hull, and the width of each step against that of the hull.</summary>
    const double BowLong = 0.9;
    static readonly double[] _bowSteps = { 0.8, 0.55, 0.25 };
    /// <summary>The shortest stub wing worth drawing, well over what rounding to the tenth of a millimetre could take away.</summary>
    const double LeastStubM = 0.002;

    /// <summary>The block round the head of a harvester, how thick its sheet is, and how far it is from the hull. Without a gap there would be no plates between the two.</summary>
    public const string HeadBlock = "harvester head", HeadMaterial = "steel";
    public const double HeadSheetMm = 1, HeadGapM = 0.3;

    /// <summary>The housing of a spice processor on the deck.</summary>
    public const string ProcessorBlock = "refinery";

    readonly List<Box> _boxes;
    readonly GroundCustomHullSpec _spec;
    /// <summary>From a part to the outside of an upright plate.</summary>
    readonly double _front, _sides, _rear, _roof, _belly;

    GroundHullWrap(List<Box> boxes, GroundCustomHullSpec spec)
    {
        (_boxes, _spec) = (boxes, spec);
        double Out(double mm) => spec.ClearanceM + mm / 1000;
        (_front, _sides, _rear, _roof, _belly) = (Out(spec.FrontMm), Out(spec.SidesMm), Out(spec.RearMm), Out(spec.RoofMm), Out(spec.BellyMm));
    }

    /// <summary>Of some parts that belong together in a block of their own; no parts, only for the looks and the surface.</summary>
    sealed record Pod(GroundBlockBlueprint Block, List<int> Parts);

    /// <summary>Where the head of a harvester is, and its block: in front of the other blocks, or behind them when the player put it there, and at least clear of them.</summary>
    /// <param name="put">Where the player put it, or null.</param>
    public static (Vec3d At, GroundBlockBlueprint Block) Head(IReadOnlyList<GroundComponentBlueprint> parts, int head, Vec3d? put, List<GroundBlockBlueprint> others)
    {
        double rear = others.Min(b => b.Levels.Min(l => l.RearM)), front = others.Max(b => b.Levels.Max(l => l.FrontM)), floor = others.Min(b => b.Levels[0].ZM), sheet = HeadSheetMm / 1000;
        double Half(int axis) => parts[head].SizeM[axis] / 2;
        // As the unit is drawn: on its feet, on tracks under it, or on wheels and tracks beside it, a little over the ground.
        double ground = floor - (parts.Max(p => p.LegM) is > 0 and var leg ? leg : parts.All(p => p.Kind != GroundComponentKind.RunningGear) || others.Any(b => b.Name.StartsWith("track frame")) ? 0 : GroundDesignPreview.OverGroundM);
        double away = HeadGapM + sheet + Half(0), x = put is { } own && own.X < (rear + front) / 2 ? Math.Min(own.X, rear - away) : Math.Max(put?.X ?? 0, front + away);
        var at = new Vec3d(Math.Round(x, 3), put?.Y ?? Math.Round(others[0].CentreYM, 3), put?.Z ?? Math.Round(ground + Half(2), 3));
        var block = Upright(HeadBlock, at.Z - Half(2) - sheet, at.Z + Half(2) + sheet, at.X - Half(0) - sheet, at.X + Half(0) + sheet, at.Y - Half(1) - sheet, at.Y + Half(1) + sheet);
        block.Open = true;
        return (at, block);
    }

    /// <param name="onMount">Which of them are on the gun mount; null when there is none.</param>
    /// <param name="head">The head of a harvester, which is left out (<see cref="Head"/>); -1 for none.</param>
    public static List<GroundBlockBlueprint> Round(IReadOnlyList<GroundComponentBlueprint> parts, IReadOnlyList<Vec3d> centres, GroundCustomHullSpec spec, HashSet<int>? onMount, bool casemate, int head)
    {
        var wrap = new GroundHullWrap(parts.Select((p, i) => Box.At(centres[i], p)).ToList(), spec);
        var hung = GroundHullLayout.Hung(parts);
        var apart = Enumerable.Range(0, parts.Count).Where(i => hung.Contains(i) || GroundHullLayout.IsAxle(parts[i]) || parts[i].Lift != GroundLiftKind.None || IsUnder(parts[i], centres[i])).ToHashSet();
        if (apart.Count == parts.Count - (head < 0 ? 0 : 1))
            apart.Clear();
        while (true)
        {
            var inside = Enumerable.Range(0, parts.Count).Where(i => i != head && !apart.Contains(i)).ToList();
            var body = GroundFloating.HasDeck(parts) ? wrap.Vessel(parts, apart) : onMount == null ? wrap.Body(parts, inside) : wrap.Mounted(parts, inside, onMount, casemate);
            var pods = wrap.Pods(apart, hung, parts, body, out var stuck);
            // What the body or another block is in the way of goes into the body, until nothing is.
            if (stuck.Count == 0)
            {
                stuck = pods.Where(p => p.Parts.Count > 0 && body.Concat(pods.Where(o => o != p && o.Parts.Count > 0).Select(o => o.Block)).Any(b => Meet(b, p.Block))).SelectMany(p => p.Parts).ToList();
                if (stuck.Count == 0)
                {
                    var blocks = body.Concat(pods.Where(p => p.Parts.Count > 0).Select(p => p.Block)).ToList();
                    foreach (var extra in pods.Where(p => p.Parts.Count == 0))
                        if (Sound(extra.Block) && !blocks.Any(b => Meet(b, extra.Block)))
                            blocks.Add(extra.Block);
                    return blocks;
                }
            }
            apart.ExceptWith(stuck);
        }
    }

    /// <summary>A track that is under the floor, which is at height 0. Beside the hull it stands on that.</summary>
    static bool IsUnder(GroundComponentBlueprint part, Vec3d centre) => GroundHullLayout.IsTrack(part) && centre.Z < 0;

    static double Tan(double degrees) => Math.Tan(degrees * Math.PI / 180);
    static double Cos(double degrees) => Math.Cos(degrees * Math.PI / 180);
    // To the millimetre, outwards, or a plate would touch a part. A hair is no reason to go one further.
    static double Up(double m) => Math.Ceiling(m * 1000 - 1e-6) / 1000;
    static double Down(double m) => Math.Floor(m * 1000 + 1e-6) / 1000;

    static GroundLevelBlueprint Level(double z, double rear, double front, double halfWidth)
        => new() { ZM = Math.Round(z, 4), RearM = Math.Round(rear, 4), FrontM = Math.Round(front, 4), HalfWidthM = Math.Round(halfWidth, 4) };

    static GroundBlockBlueprint Upright(string name, double low, double high, double rear, double front, double right, double left) => new()
    {
        Name = name, CentreYM = Math.Round((right + left) / 2, 4), Levels = { Level(low, rear, front, (left - right) / 2), Level(high, rear, front, (left - right) / 2) },
    };

    // ----- the body -----

    /// <summary>One block, or a hull and a turret: whichever takes the least plate. With a housing for the spice processor wherever there can be one.</summary>
    List<GroundBlockBlueprint> Body(IReadOnlyList<GroundComponentBlueprint> all, List<int> parts)
    {
        double top = parts.Max(i => _boxes[i].High.Z);
        var tops = parts.Select(i => _boxes[i].High.Z).Distinct().Order().ToList();
        var bodies = tops.Select(deck => Body(all, parts, deck, top)).OfType<List<GroundBlockBlueprint>>().ToList();
        var housed = bodies.Where(b => b.Any(block => block.Name == ProcessorBlock)).ToList();
        return (housed.Count > 0 ? housed : bodies).MinBy(b => GroundHullShape.Faces(b).Sum(GroundCustomHull.AreaM2) + (b.Count > 1 ? TurretWorthM2 : 0))!;
    }

    /// <summary>A hull with a flat deck, what stands on the deck, and in front of a boat its bow.</summary>
    List<GroundBlockBlueprint> Vessel(IReadOnlyList<GroundComponentBlueprint> parts, HashSet<int> apart)
    {
        var inside = Enumerable.Range(0, parts.Count).Where(i => !apart.Contains(i)).ToList();
        bool OnDeck(int i) => parts[i].Kind is GroundComponentKind.Gun or GroundComponentKind.Crew;
        var least = GroundHullLayout.LeastVessel(parts);
        double deck = inside.Where(i => !OnDeck(i)).Select(i => _boxes[i].High.Z).Append(inside.Min(i => _boxes[i].Low.Z) + least.HighM).Max(), roof = Up(deck + _roof);
        // What hardly looks out over the deck is under it.
        double low = roof + 0.1 - _roof;
        while (inside.Select(i => _boxes[i].High.Z).Where(z => z > deck && z <= low).DefaultIfEmpty(0).Max() is > 0 and var hidden)
            (deck, roof, low) = (hidden, Up(hidden + _roof), Up(hidden + _roof) + 0.1 - _roof);

        var (rear, front, right, left) = Padded(inside.Where(i => _boxes[i].Low.Z < roof).ToList());
        double belly = Down(inside.Min(i => _boxes[i].Low.Z) - _belly), more = Math.Max(0, least.WideM + 2 * _sides - (left - right)) / 2;
        (right, left) = (Down(right - more), Up(left + more));
        var hull = Upright("hull", belly, roof, rear, front, right, left);
        var blocks = new List<GroundBlockBlueprint> { hull };

        // Those whose walls would go into one another stand in one.
        var groups = Clusters(inside.Where(i => _boxes[i].High.Z > deck).ToList(), together: false);
        List<GroundBlockBlueprint> raised;
        while (true)
        {
            raised = groups.Select(g => Raised(g.Any(i => parts[i].Kind == GroundComponentKind.Gun) ? "turret" : "deckhouse", g.Select(i => _boxes[i]).ToList(), roof)).ToList();
            var meet = Enumerable.Range(0, raised.Count).SelectMany(a => Enumerable.Range(a + 1, raised.Count - a - 1).Select(b => (a, b))).Where(m => Meet(raised[m.a], raised[m.b])).ToList();
            if (meet.Count == 0)
                break;
            groups[meet[0].a].AddRange(groups[meet[0].b]);
            groups.RemoveAt(meet[0].b);
        }
        blocks.AddRange(raised);

        if (GroundFloating.IsBoat(parts))
        {
            double half = hull.Levels[0].HalfWidthM, step = Math.Round(2 * half * BowLong / _bowSteps.Length, 3), rake = 0.45 * (roof - belly) / _bowSteps.Length;
            for (int n = 0; n < _bowSteps.Length; n++)
                blocks.Add(Upright($"bow {n + 1}", belly + n * rake, roof, front + n * step, front + (n + 1) * step, hull.CentreYM - half * _bowSteps[n], hull.CentreYM + half * _bowSteps[n]));
        }
        return blocks;
    }

    /// <summary>With the deck over the parts that reach up to <paramref name="deck"/>; null when that leaves too little of a turret.</summary>
    List<GroundBlockBlueprint>? Body(IReadOnlyList<GroundComponentBlueprint> all, List<int> parts, double deck, double top)
    {
        double belly = Down(parts.Min(i => _boxes[i].Low.Z) - _belly), roof = Up(deck + _roof);
        var upper = parts.Where(i => _boxes[i].High.Z > deck).ToList();
        double turretTop = Up(top + _roof);
        if (upper.Count > 0 && (turretTop - roof < 0.1 || roof - belly < LeastM))
            return null;
        var hull = Hull(parts, belly, roof);
        if (upper.Count == 0)
            return new() { hull };
        List<Box> processor = upper.Where(i => all[i].ProcessKgPerDay > 0).Select(i => _boxes[i]).ToList(), others = upper.Where(i => all[i].ProcessKgPerDay <= 0).Select(i => _boxes[i]).ToList();
        if (processor.Count == 0)
            return new() { hull, Raised("turret", others, roof) };
        var housing = Raised(ProcessorBlock, processor, roof, LeastHoodM);
        if (others.Count == 0)
            return new() { hull, housing };
        var cab = Raised("turret", others, roof, LeastHoodM);
        return Meet(housing, cab) ? new() { hull, Raised("turret", others.Concat(processor).ToList(), roof) } : new() { hull, cab, housing };
    }

    /// <summary>Round all that is under a roof, with a front that leans back.</summary>
    GroundBlockBlueprint Hull(List<int> parts, double belly, double roof)
    {
        var lower = parts.Select(i => _boxes[i]).Where(b => b.Low.Z < roof).ToList();
        double nose = belly + NoseShare * (roof - belly), rear = Down(lower.Min(b => b.Low.X) - _rear);
        double right = Down(lower.Min(b => b.Low.Y) - _sides), left = Up(lower.Max(b => b.High.Y) + _sides);
        // A steep front on a short hull would leave no deck: then it is less steep.
        for (double slope = _spec.FrontSlopeDeg, under = LowerFrontDeg; ; slope *= 0.8, under *= 0.8)
        {
            // At the height of a part's edge the plate must be clear of it, and a leaning plate is further through.
            double Clear(double degrees) => _spec.ClearanceM / Cos(degrees) + _spec.FrontMm / 1000 / Cos(degrees);
            double front = Up(lower.Max(b => Math.Max(b.High.X + _front, Math.Max(
                Math.Min(b.High.Z, roof) > nose ? b.High.X + Clear(slope) + (Math.Min(b.High.Z, roof) - nose) * Tan(slope) : double.NegativeInfinity,
                b.Low.Z < nose ? b.High.X + Clear(under) + (nose - b.Low.Z) * Tan(under) : double.NegativeInfinity))));
            double atRoof = front - (roof - nose) * Tan(slope), atBelly = front - (nose - belly) * Tan(under);
            if (Math.Min(atRoof, atBelly) < rear + LeastM && slope + under > 1)
                continue;
            double half = (left - right) / 2;
            return new GroundBlockBlueprint { Name = "hull", CentreYM = Math.Round((left + right) / 2, 4), Levels = { Level(belly, rear, atBelly, half), Level(nose, rear, front, half), Level(roof, rear, atRoof, half) } };
        }
    }

    /// <summary>The hull of a vehicle with a gun mount, and what stands on it.</summary>
    /// <param name="inside">The parts of the body, those on the mount too.</param>
    List<GroundBlockBlueprint> Mounted(IReadOnlyList<GroundComponentBlueprint> parts, List<int> inside, HashSet<int> onMount, bool casemate)
    {
        var mount = inside.Where(onMount.Contains).ToList();
        var others = inside.Except(mount).ToList();
        bool Loose(int i) => parts[i].Kind is GroundComponentKind.Crew or GroundComponentKind.Ammunition || GroundHullLayout.IsSmall(parts[i]);
        double Top(IEnumerable<int> of) => of.Select(i => _boxes[i].High.Z).DefaultIfEmpty(double.NegativeInfinity).Max();
        double lowest = inside.Min(i => _boxes[i].Low.Z), floor = others.Select(i => _boxes[i].Low.Z).DefaultIfEmpty(lowest).Min();
        // A turret has no say in how high the deck is, or it would jump when the gun is moved.
        double deck = Math.Max(Math.Min(Top(casemate ? inside : others), Math.Max(Top(others.Where(i => !Loose(i))), floor + MostDeckM)), lowest + LeastDeckM), roof = Up(deck + _roof);
        var hull = Hull(inside, Down(lowest - _belly), roof);
        var hoods = Clusters(others.Where(i => _boxes[i].High.Z > deck).ToList(), together: false);
        GroundBlockBlueprint Hood(List<int> of) => Raised("hood", of.Select(i => _boxes[i]).ToList(), roof, LeastHoodM);

        // A hood in the way of the turret goes with it into a low storey, on which the turret stands. One in the way of a casemate becomes part of that.
        var storey = new List<int>();
        while (true)
        {
            var standing = new List<GroundBlockBlueprint>();
            if (casemate)
            {
                var high = mount.Where(i => _boxes[i].High.Z > deck).Concat(storey).Select(i => _boxes[i]).ToList();
                // As wide as the hull, all but what a leaning plate is thicker.
                double half = hull.Levels[^1].HalfWidthM - _sides - 0.02;
                if (high.Count > 0)
                    standing.Add(Raised("casemate", high.Append(new Box(new Vec3d(high.Min(b => b.Low.X), hull.CentreYM - half, deck), new Vec3d(high.Max(b => b.High.X), hull.CentreYM + half, deck))).ToList(), roof, LeastHoodM));
            }
            else
            {
                double under = roof;
                if (storey.Count > 0)
                {
                    under = Up(Math.Max(Top(storey) + _roof, roof + LeastHoodM));
                    standing.Add(Raised("storey", storey.Concat(mount.Where(i => _boxes[i].Low.Z < under)).Select(i => _boxes[i]).Select(b => b with { High = new Vec3d(b.High.X, b.High.Y, Math.Min(b.High.Z, under)) }).ToList(), roof, top: under));
                }
                standing.Add(Raised("turret", mount.Select(i => _boxes[i]).ToList(), under, LeastTurretM));
            }
            int meets = hoods.FindIndex(h => Hood(h) is var hood && standing.Any(s => Meet(s, hood)));
            if (meets >= 0)
            {
                storey.AddRange(hoods[meets]);
                hoods.RemoveAt(meets);
                continue;
            }
            var pairs = Enumerable.Range(0, hoods.Count).SelectMany(a => Enumerable.Range(a + 1, hoods.Count - a - 1).Select(b => (a, b))).Where(p => Meet(Hood(hoods[p.a]), Hood(hoods[p.b]))).ToList();
            if (pairs.Count == 0)
                return hoods.Select(Hood).Prepend(hull).Concat(standing).ToList();
            hoods[pairs[0].a].AddRange(hoods[pairs[0].b]);
            hoods.RemoveAt(pairs[0].b);
        }
    }

    /// <summary>What stands on the deck round some parts, its sides leaning in.</summary>
    /// <param name="least">Its least height.</param>
    /// <param name="top">Where it ends, when that does not follow from the parts.</param>
    GroundBlockBlueprint Raised(string name, List<Box> upper, double roof, double least = 0, double? top = null)
    {
        double turretTop = top ?? Up(Math.Max(upper.Max(b => b.High.Z) + _roof, roof + least)), height = turretTop - roof;
        // The outermost at the turret's top that a leaning side allows, over all the upper edges of the parts. Those under the roof count as if they came up to it.
        double AtTop(Func<Box, double> of, double outside, double degrees) => upper.Max(b => of(b) + outside / Cos(degrees) - (turretTop - Math.Max(b.High.Z, roof)) * Tan(degrees));
        double topFront = AtTop(b => b.High.X, _front, TurretFrontDeg), topRear = -AtTop(b => -b.Low.X, _rear, TurretSidesDeg);
        double topLeft = AtTop(b => b.High.Y, _sides, TurretSidesDeg), topRight = -AtTop(b => -b.Low.Y, _sides, TurretSidesDeg);
        if (topFront - topRear < LeastM)
            (topFront, topRear) = ((topFront + topRear + LeastM) / 2, (topFront + topRear - LeastM) / 2);
        if (topLeft - topRight < LeastM)
            (topLeft, topRight) = ((topLeft + topRight + LeastM) / 2, (topLeft + topRight - LeastM) / 2);
        double out1 = height * Tan(TurretFrontDeg), out2 = height * Tan(TurretSidesDeg), halfTop = Up((topLeft - topRight) / 2);
        return new GroundBlockBlueprint
        {
            Name = name, CentreYM = Math.Round((topLeft + topRight) / 2, 4),
            Levels = { Level(roof, Down(topRear) - out2, Up(topFront) + out1, halfTop + out2), Level(turretTop, Down(topRear), Up(topFront), halfTop) },
        };
    }

    // ----- what stands apart from it -----

    /// <param name="stuck">Those that are not clear of the body, or of what they hang under.</param>
    List<Pod> Pods(HashSet<int> apart, HashSet<int> hung, IReadOnlyList<GroundComponentBlueprint> parts, List<GroundBlockBlueprint> body, out List<int> stuck)
    {
        double belly = body[0].Levels[0].ZM, roof = body[^1].Levels[^1].ZM;
        var pods = new List<Pod>();
        stuck = new();
        // Two rotors or more stand on beams over the roof, unless the player put one lower.
        var rotors = apart.Where(i => parts[i].Lift == GroundLiftKind.Rotors).ToList();
        double onBeams = rotors.Count > 1 && rotors.All(i => _boxes[i].Low.Z - _spec.ClearanceM >= roof + GroundHullLayout.BoomM - 1e-6) ? roof + GroundHullLayout.BoomM : roof;
        double leftSide = body.Max(b => b.CentreYM + b.Levels.Max(l => l.HalfWidthM)), rightSide = body.Min(b => b.CentreYM - b.Levels.Max(l => l.HalfWidthM));
        bool Below(int i, double z) => _boxes[i].High.Z + _spec.ClearanceM <= z + 1e-6;
        foreach (var kind in apart.Where(i => !hung.Contains(i)).GroupBy(i => parts[i].Lift).OrderBy(g => g.Key))
        {
            string name = kind.Key switch { GroundLiftKind.Wings => "wing", GroundLiftKind.Rotors => "mast", GroundLiftKind.Thrusters => "thrusters", GroundLiftKind.FanPods => "fan pod", GroundLiftKind.FlappingWings => "wing root", _ => "frame" };
            if (kind.Key == GroundLiftKind.FanPods)
            {
                var beside = kind.Where(i => _boxes[i].Low.Y - _sides >= leftSide - 1e-6 || _boxes[i].High.Y + _sides <= rightSide + 1e-6).Order().ToList();
                stuck.AddRange(kind.Except(beside));
                pods.AddRange(Clusters(beside, together: false).Select((c, n) => Around($"{name} {n + 1}", c, null, null)));
                continue;
            }
            var under = kind.Where(i => Below(i, belly)).Order().ToList();
            var over = kind.Except(under).Where(i => _boxes[i].Low.Z - _spec.ClearanceM >= roof - 1e-6).Order().ToList();
            stuck.AddRange(kind.Except(under).Except(over));
            // One frame carries all the axles. Each track has its own, or shares it with one close beside it.
            var tracks = under.Where(i => GroundHullLayout.IsTrack(parts[i])).ToList();
            foreach (var (pod, n) in Clusters(tracks, together: false).Select((c, n) => (c, n)))
            {
                pods.Add(Around($"track frame {n + 1}", pod, null, belly));
                pods[^1].Block.Open = true;
            }
            pods.AddRange(Clusters(under.Except(tracks).ToList(), together: kind.Key == GroundLiftKind.None).Select((c, n) => Around($"{name} {n + 1}", c, null, belly)));
            pods.AddRange(Clusters(over, together: false).Select((c, n) => Around($"{name} {n + 1}", c, kind.Key == GroundLiftKind.Rotors ? onBeams : roof, null)));
        }
        var carriers = pods.ToList();
        foreach (var (cluster, n) in Clusters(hung.Where(apart.Contains).Order().ToList(), together: false).Select((c, n) => (c, n)))
        {
            var (rear, front, right, left) = Padded(cluster);
            double under = carriers.Where(c => c.Block.Levels[^1].ZM <= belly + 1e-6 && Reach(c.Block, double.NegativeInfinity, double.PositiveInfinity) is var r && r.Rear < front && r.Front > rear && r.Right < left && r.Left > right)
                .Select(c => c.Block.Levels[0].ZM).Append(belly).Min();
            if (cluster.Any(i => !Below(i, under)))
                stuck.AddRange(cluster);
            else
                pods.Add(Around($"pylon {n + 1}", cluster, null, under));
        }
        if (stuck.Count == 0 && onBeams > roof)
            pods.AddRange(Beams(body, roof, pods.Where(p => p.Block.Name.StartsWith("mast")).Select(p => p.Block).ToList()));
        if (stuck.Count == 0)
            foreach (var (i, n) in apart.Where(i => parts[i].Lift is GroundLiftKind.FanPods or GroundLiftKind.FlappingWings).Order().Select((i, n) => (i, n + 1)).ToList())
                pods.AddRange(parts[i].Lift == GroundLiftKind.FanPods ? Duct(parts[i], _boxes[i], n, leftSide, rightSide) : new[] { Beating(parts[i], _boxes[i], n) });
        if (stuck.Count == 0 && apart.Any(i => parts[i].Lift != GroundLiftKind.None))
            pods.AddRange(Tail(body, roof, belly, apart.Where(i => parts[i].Lift != GroundLiftKind.None).Select(i => parts[i].Lift).ToHashSet(), pods, parts.Max(p => p.BladeM) is > 0 and var blade ? blade : 5, rotors.Count));
        return pods;
    }

    static Pod Bare(GroundBlockBlueprint block) => new(block, new());

    /// <summary>What two rotors or more stand on: a beam along the roof to those in the middle, and booms from it out to those at the sides.</summary>
    static IEnumerable<Pod> Beams(List<GroundBlockBlueprint> body, double roof, List<GroundBlockBlueprint> masts)
    {
        const double half = 0.15;
        double y = body[0].CentreYM, top = roof + GroundHullLayout.BoomM, middle = (body[0].Levels[^1].RearM + body[0].Levels[^1].FrontM) / 2;
        double Along(GroundBlockBlueprint mast) => (mast.Levels[0].RearM + mast.Levels[0].FrontM) / 2;
        bool Beside(GroundBlockBlueprint mast) => Math.Abs(mast.CentreYM - y) > mast.Levels[0].HalfWidthM + half;
        yield return Bare(Upright("rotor beam", roof, top, masts.Select(m => Beside(m) ? Along(m) - half : m.Levels[0].RearM).Append(middle).Min(), masts.Select(m => Beside(m) ? Along(m) + half : m.Levels[0].FrontM).Append(middle).Max(), y - half, y + half));
        foreach (var (mast, n) in masts.Where(Beside).Select((m, n) => (m, n + 1)))
        {
            double outside = Math.Abs(mast.CentreYM - y) + mast.Levels[0].HalfWidthM, x = Along(mast);
            yield return Bare(mast.CentreYM > y ? Upright($"rotor boom {n}", roof, top, x - half, x + half, y + half, y + outside) : Upright($"rotor boom {n}", roof, top, x - half, x + half, y - outside, y - half));
        }
    }

    /// <summary>The duct round the fan of a pod, as four walls, and the stub of a wing that holds it on the body.</summary>
    static IEnumerable<Pod> Duct(GroundComponentBlueprint pod, Box box, int n, double left, double right)
    {
        var at = (box.Low + box.High) * 0.5;
        double round = GroundHullLayout.DuctM(pod) / 2, thick = 0.12 * round, high = GroundHullLayout.DuctHighM(pod) / 2, deep = 0.28 * round;
        GroundBlockBlueprint Wall(double rear, double front, double from, double to) => Upright($"fan duct {n}", Math.Round(at.Z - high, 3), Math.Round(at.Z + high, 3), at.X + rear, at.X + front, at.Y + from, at.Y + to);
        yield return Bare(Wall(round - thick, round, -round, round));
        yield return Bare(Wall(-round, thick - round, -round, round));
        yield return Bare(Wall(thick - round, round - thick, round - thick, round));
        yield return Bare(Wall(thick - round, round - thick, -round, thick - round));
        double z = Math.Round(at.Z, 3);
        // The duct is wider than the pod, so it may reach over the body even while the pod itself stands clear beside it.
        // Then there is no stub to draw: one from the body out to the duct would have no width, or a width below zero.
        if (at.Y > left ? at.Y - round - left > LeastStubM : right - (at.Y + round) > LeastStubM)
            yield return Bare(at.Y > left ? Upright($"stub wing {n}", z - 0.07, z + 0.07, at.X - deep, at.X + deep, left, at.Y - round) : Upright($"stub wing {n}", z - 0.07, z + 0.07, at.X - deep, at.X + deep, at.Y + round, right));
    }

    /// <summary>A beating wing in the middle of its beat, from its root outwards.</summary>
    Pod Beating(GroundComponentBlueprint wing, Box box, int n)
    {
        var at = (box.Low + box.High) * 0.5;
        double deep = GroundHullLayout.BeatingChordM(wing) / 2, z = Math.Round(at.Z, 3), root = at.Y > 0 ? Up(box.High.Y + _sides) : Down(box.Low.Y - _sides), tip = root + (at.Y > 0 ? 1 : -1) * wing.BladeM;
        return Bare(Upright($"wing blade {n}", z - 0.03, z + 0.03, at.X - deep, at.X + deep, Math.Min(root, tip), Math.Max(root, tip)));
    }

    /// <summary>Fin and tailplane, or tail boom and blades. They are light, but they are seen, and stop splinters. Only a rotor alone needs a boom, for a small one at its end.</summary>
    static IEnumerable<Pod> Tail(List<GroundBlockBlueprint> body, double roof, double belly, HashSet<GroundLiftKind> lifts, List<Pod> pods, double bladeM, int rotors)
    {
        double rear = body[0].Levels.Min(l => l.RearM), top = body[0].Levels[^1].ZM, y = body[0].CentreYM;
        if (lifts.Contains(GroundLiftKind.Wings) || lifts.Contains(GroundLiftKind.FanPods))
        {
            yield return Bare(new GroundBlockBlueprint { Name = "fin", CentreYM = y, Levels = { Level(top, rear, rear + 1.4, 0.06), Level(top + 1.4, rear - 0.2, rear + 0.6, 0.05) } });
            yield return Bare(Upright("tailplane", belly - 0.12, belly, rear, rear + 1.2, y - 1.8, y + 1.8));
        }
        if (!lifts.Contains(GroundLiftKind.Rotors) && !lifts.Contains(GroundLiftKind.FlappingWings))
            yield break;
        // On the upper half of the rear, which is upright.
        double middle = body[0].Levels[0].ZM + 0.55 * (top - body[0].Levels[0].ZM);
        if (rotors <= 1)
            yield return Bare(Upright("tail boom", Math.Round(middle, 3), Math.Round(top - 0.05, 3), rear - 0.72 * bladeM, rear, y - 0.2, y + 0.2));
        foreach (var (mast, n) in pods.Where(p => p.Block.Name.StartsWith("mast")).Select((p, n) => (p.Block, n)).ToList())
            if (mast.Levels[^1] is var hub && mast.Levels[0].ZM >= roof - 1e-6)
                yield return Bare(Upright($"rotor blade {n + 1}", hub.ZM, hub.ZM + 0.08, (hub.RearM + hub.FrontM) / 2 - bladeM, (hub.RearM + hub.FrontM) / 2 + bladeM, mast.CentreYM - 0.25, mast.CentreYM + 0.25));
    }

    /// <summary>The outside of upright plates round some parts.</summary>
    (double Rear, double Front, double Right, double Left) Padded(List<int> parts) => (Down(parts.Min(i => _boxes[i].Low.X) - _rear), Up(parts.Max(i => _boxes[i].High.X) + _front),
        Down(parts.Min(i => _boxes[i].Low.Y) - _sides), Up(parts.Max(i => _boxes[i].High.Y) + _sides));

    /// <summary>A box round some parts, from <paramref name="low"/> or as deep as they go, up to <paramref name="high"/> or over them.</summary>
    Pod Around(string name, List<int> parts, double? low, double? high)
    {
        var (rear, front, right, left) = Padded(parts);
        return new Pod(Upright(name, low ?? Down(parts.Min(i => _boxes[i].Low.Z) - _belly), high ?? Up(parts.Max(i => _boxes[i].High.Z) + _roof), rear, front, right, left), parts);
    }

    /// <summary>Parts whose plates would go into one another are wrapped together.</summary>
    List<List<int>> Clusters(List<int> parts, bool together)
    {
        var clusters = together && parts.Count > 0 ? new List<List<int>> { parts } : parts.Select(i => new List<int> { i }).ToList();
        for (int a = 0; a < clusters.Count; a++)
            for (int b = a + 1; b < clusters.Count; b++)
            {
                var (p, q) = (Padded(clusters[a]), Padded(clusters[b]));
                if (Math.Min(p.Front, q.Front) - Math.Max(p.Rear, q.Rear) <= 1e-6 || Math.Min(p.Left, q.Left) - Math.Max(p.Right, q.Right) <= 1e-6)
                    continue;
                clusters[a].AddRange(clusters[b]);
                clusters.RemoveAt(b);
                // The larger one may meet those that the smaller did not.
                (a, b) = (-1, clusters.Count);
            }
        return clusters;
    }

    /// <summary>How far a block goes out between two heights.</summary>
    static (double Rear, double Front, double Right, double Left) Reach(GroundBlockBlueprint block, double low, double high)
    {
        var at = new List<GroundLevelBlueprint>(block.Levels.Where(l => l.ZM >= low && l.ZM <= high));
        for (int i = 1; i < block.Levels.Count; i++)
            foreach (double z in new[] { low, high })
                if (block.Levels[i - 1] is var a && block.Levels[i] is var b && z > a.ZM && z < b.ZM)
                {
                    double t = (z - a.ZM) / (b.ZM - a.ZM);
                    at.Add(new GroundLevelBlueprint { ZM = z, RearM = a.RearM + t * (b.RearM - a.RearM), FrontM = a.FrontM + t * (b.FrontM - a.FrontM), HalfWidthM = a.HalfWidthM + t * (b.HalfWidthM - a.HalfWidthM) });
                }
        return (at.Min(l => l.RearM), at.Max(l => l.FrontM), block.CentreYM - at.Max(l => l.HalfWidthM), block.CentreYM + at.Max(l => l.HalfWidthM));
    }

    /// <summary>Whether a block has the levels that <see cref="GroundHullShape.Faces"/> asks of it, with room to spare for the rounding
    /// that centres the hull afterwards. Blocks round parts always have; this is for those that are only for the looks.</summary>
    static bool Sound(GroundBlockBlueprint block)
    {
        const double least = 0.001;
        return block.Levels.Count >= 2 && block.Levels.All(l => l.FrontM - l.RearM >= least && l.HalfWidthM >= least / 2)
            && Enumerable.Range(1, block.Levels.Count - 1).All(i => block.Levels[i].ZM - block.Levels[i - 1].ZM >= least);
    }

    /// <summary>Whether two blocks may go into one another, by the boxes round them at the heights that both have.</summary>
    internal static bool Meet(GroundBlockBlueprint a, GroundBlockBlueprint b)
    {
        double low = Math.Max(a.Levels[0].ZM, b.Levels[0].ZM), high = Math.Min(a.Levels[^1].ZM, b.Levels[^1].ZM);
        if (high - low <= 1e-6)
            return false;
        var (p, q) = (Reach(a, low, high), Reach(b, low, high));
        return Math.Min(p.Front, q.Front) - Math.Max(p.Rear, q.Rear) > 1e-6 && Math.Min(p.Left, q.Left) - Math.Max(p.Right, q.Right) > 1e-6;
    }
}
